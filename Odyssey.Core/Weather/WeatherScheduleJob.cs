using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core.Jobs;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>
/// The weather schedule (issue #348 §3), run by <c>Odyssey.Worker</c> once a minute: the forecasts of the
/// tracked points within the cap, then the observations of every history-enabled point (issue #387: one
/// dataset per point, however many places link to it). Requests go out one
/// at a time, at most one a second. Every worker replica runs it; claiming on
/// <see cref="WeatherPointSchedule.Version"/> is what keeps two from fetching the same point.
/// </summary>
/// <remarks>
/// Nothing registers it in the API or any test host, so no test tier sends a request to MET; the tests
/// drive <see cref="RunOnceAsync"/> directly. A host shutdown cancels the run, and a cancelled fetch
/// records no failure (§3 step 8).
/// </remarks>
public sealed class WeatherScheduleJob(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<WeatherScheduleJob> logger) : IPeriodicJob
{
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(60);
    /// <summary>
    /// The pause between two requests to MET. It is per process: the deployment runs ONE worker, so this is the
    /// instance's rate. Running several workers multiplies it — the rows coordinate who fetches what, not how fast.
    /// </summary>
    public static readonly TimeSpan RequestSpacing = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan UnreadableLogInterval = TimeSpan.FromHours(1);

    private DateTime? lastUnreadableLog;
    private WeatherStationCatalogueFill? fill;

    /// <summary>The catalogue-fill step and its per-process backoff, kept for the job's lifetime.</summary>
    private WeatherStationCatalogueFill Fill => fill ??= new WeatherStationCatalogueFill(time, logger);

    public string Name => "weather";

    public TimeSpan Interval => Tick;

    /// <summary>
    /// One run. The heartbeat comes first, before the not-configured return (issue #409 §3.3 step 1, A-N3). A manual
    /// run the API requested is claimed and executed into its own row; otherwise the tick's work extends this
    /// process's burst, and a tick that sent no request closes it (§3.2).
    /// </summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var recorder = services.GetRequiredService<JobRunRecorder>();
        await recorder.HeartbeatAsync(JobType.Weather, cancellationToken);

        var context = services.GetRequiredService<OdysseyContext>();
        var settings = await services.GetRequiredService<IWeatherSettingsLookup>().GetAsync(cancellationToken);
        if (!settings.IsConfigured)
        {
            await recorder.CloseBurstAsync(JobType.Weather, cancellationToken);
            return;
        }

        if (await recorder.ClaimManualAsync(JobType.Weather, cancellationToken) is { } manualId)
        {
            await RunManualAsync(recorder, context, settings.MaxTrackedPoints, manualId, cancellationToken);
            return;
        }

        var tally = new WeatherTickTally();
        await FetchForecastsAsync(context, settings.MaxTrackedPoints, WeatherFetchMode.Scheduled, tally, cancellationToken);
        // One shared Frost pause (issue #724 §3.1): a 429 on any Frost call holds observations, the hourly step and
        // the catalogue fill alike until it ends. Read once per tick; a 429 inside the tick stops the pass below.
        if (await WeatherFrostPause.UntilAsync(context, time.GetUtcNow().UtcDateTime, cancellationToken) is null)
        {
            await FetchObservationsAsync(context, settings.MaxTrackedPoints, tally, cancellationToken);
            await FillStationCatalogueAsync(services, settings, tally, cancellationToken);
        }

        await FetchFeedsAsync(services, settings, tally, cancellationToken);

        if (tally.Attempted > 0 || tally.FeedRequestsAttempted > 0)
        {
            await recorder.ExtendBurstAsync<WeatherJobRun>(JobType.Weather, tally.AddTo, cancellationToken);
        }
        else
        {
            await recorder.CloseBurstAsync(JobType.Weather, cancellationToken);
        }
    }

    /// <summary>
    /// A manual run (§3.5): every tracked point within the cap, through the per-point refresh path — which bypasses
    /// the refresh interval but never MET's <c>Expires</c> or a provider pause — one request at a time, spaced.
    /// </summary>
    private async Task RunManualAsync(
        JobRunRecorder recorder, OdysseyContext context, int maxTrackedPoints, Guid runId, CancellationToken cancellationToken)
    {
        var tally = new WeatherTickTally();
        (JobRunStatus, JobFailureCategory?)? outcome = null;
        try
        {
            await FetchForecastsAsync(context, maxTrackedPoints, WeatherFetchMode.Refresh, tally, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            outcome = (JobRunStatus.Failed, JobFailureCategory.Cancelled);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Manual weather run {RunId} failed unexpectedly.", runId);
            outcome = (JobRunStatus.Failed, JobFailureCategory.Internal);
        }

        await recorder.FinishAsync<WeatherJobRun>(JobType.Weather, runId, tally.AddTo, outcome, CancellationToken.None);
    }

    private async Task FetchForecastsAsync(
        OdysseyContext context, int maxTrackedPoints, WeatherFetchMode mode, WeatherTickTally tally, CancellationToken cancellationToken)
    {
        var tracked = await WeatherPointService.TrackedQueue(context)
            .Select(w => w.WeatherPointId)
            .Take(maxTrackedPoints)
            .ToListAsync(cancellationToken);
        foreach (var pointId in tracked)
        {
            // A fresh scope per point, so one point's tracked entities or failed save cannot leak.
            await using var inner = scopes.CreateAsyncScope();
            WeatherAttempt attempt;
            try
            {
                attempt = await inner.ServiceProvider.GetRequiredService<WeatherFetchService>()
                    .FetchForecastAsync(pointId, mode, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // One point's unexpected failure must not end the run: the queue is ordered, so it would
                // come first again on every tick and starve every place behind it.
                logger.LogError(ex, "Weather forecast fetch for point {WeatherPointId} failed unexpectedly.", pointId);
                tally.Forecast(new WeatherAttempt(WeatherAttemptStatus.Failed, FailureKind: WeatherFetchFailureKind.ProviderError));
                await Task.Delay(RequestSpacing, time, cancellationToken);
                continue;
            }

            tally.Forecast(attempt);
            if (attempt.Status is not (WeatherAttemptStatus.Skipped or WeatherAttemptStatus.NotConfigured))
            {
                await Task.Delay(RequestSpacing, time, cancellationToken);
            }
        }
    }

    private async Task FetchObservationsAsync(OdysseyContext context, int maxTrackedPoints, WeatherTickTally tally, CancellationToken cancellationToken)
    {
        var hourly = (await WeatherHourlyQueue.ServedAsync(context, maxTrackedPoints, cancellationToken)).ToHashSet();
        var enabled = await (
                from weather in context.WeatherPoints.AsNoTracking()
                join schedule in context.WeatherPointSchedules.AsNoTracking() on weather.WeatherPointId equals schedule.WeatherPointId
                where weather.HistoryEnabled && weather.PurgeStartedAt == null
                orderby weather.EnabledAt, weather.WeatherPointId
                select new
                {
                    weather.WeatherPointId,
                    schedule.NextObservationFetchAfterUtc,
                    schedule.NextHourlyFetchAfterUtc,
                    // WeatherFetchService.FirstLookupPending, spelled out so the query translates to SQL.
                    FirstLookupPending = weather.StationResolvedAtUtc == null
                        && schedule.ObservationsCheckedThroughDate == null
                        && schedule.ObservationFailureKind == null,
                })
            .ToListAsync(cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        // A point is due when its daily step or its hourly step is (issue #724 §3.1): the hourly step runs in the same
        // call, and only when the daily step sent no request, so a call still sends at most one.
        foreach (var row in enabled.Where(r => r.FirstLookupPending || r.NextObservationFetchAfterUtc is null || r.NextObservationFetchAfterUtc <= now
                     || (hourly.Contains(r.WeatherPointId) && (r.NextHourlyFetchAfterUtc is null || r.NextHourlyFetchAfterUtc <= now))))
        {
            await using var inner = scopes.CreateAsyncScope();
            SecretReadState state;
            var observations = new WeatherObservationTally();
            try
            {
                state = await inner.ServiceProvider.GetRequiredService<WeatherFetchService>()
                    .FetchObservationsAsync(row.WeatherPointId, cancellationToken, observations);
                if (state == SecretReadState.Found && observations.Attempted == 0 && hourly.Contains(row.WeatherPointId))
                {
                    await inner.ServiceProvider.GetRequiredService<WeatherHourlyFetchService>()
                        .FetchHourlyAsync(row.WeatherPointId, cancellationToken, observations);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // As for forecasts: one point's unexpected failure must not starve the places behind it.
                logger.LogError(ex, "Weather observation fetch for point {WeatherPointId} failed unexpectedly.", row.WeatherPointId);
                tally.Observations(observations, failedUnexpectedly: true);
                await Task.Delay(RequestSpacing, time, cancellationToken);
                continue;
            }

            tally.Observations(observations, failedUnexpectedly: false);
            if (observations.RateLimited)
            {
                break;
            }

            if (state == SecretReadState.Unreadable)
            {
                LogUnreadable();
                break;
            }

            if (state == SecretReadState.NotSet)
            {
                break;
            }

            await Task.Delay(RequestSpacing, time, cancellationToken);
        }
    }

    /// <summary>
    /// The global catalogue fill (issue #657 §3 step 2): once per tick, after both passes, only when Frost is
    /// configured, on its own scope and outside every per-point claim. Its request counts in the tick's tally.
    /// </summary>
    private async Task FillStationCatalogueAsync(
        IServiceProvider services, WeatherSettings settings, WeatherTickTally tally, CancellationToken cancellationToken)
    {
        if (settings.Contact is not { } contact)
        {
            return;
        }

        var secret = await services.GetRequiredService<ISecretSettingsReader>()
            .GetAsync(SecretSettingKeys.WeatherFrostClientId, cancellationToken);
        if (!secret.TryGetValue(out var clientId))
        {
            return;
        }

        await using var inner = scopes.CreateAsyncScope();
        try
        {
            var (sent, failure) = await Fill.RunAsync(
                inner.ServiceProvider.GetRequiredService<OdysseyContext>(),
                inner.ServiceProvider.GetRequiredService<IWeatherObservationSource>(),
                contact, clientId, cancellationToken);
            tally.CatalogueFill(sent, failure);
            if (failure == WeatherFetchFailureKind.RateLimited)
            {
                await inner.ServiceProvider.GetRequiredService<IWeatherFrostPause>()
                    .RaiseAsync(retryAfter: null, time.GetUtcNow().UtcDateTime, cancellationToken);
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "The weather station catalogue fill failed unexpectedly.");
            tally.CatalogueFill(sent: true, WeatherFetchFailureKind.ProviderError);
        }
    }

    /// <summary>Every feed request of one tick: forward, backfill and CAP lookups (issue #696 §3).</summary>
    public const int FeedRequestsPerTick = 30;

    /// <summary>The CAP lookups one tick may send, within <see cref="FeedRequestsPerTick"/>.</summary>
    public const int CapLookupsPerTick = 5;

    /// <summary>
    /// The feed step (issue #696 §3), after forecasts, observations and the catalogue fill: forward work first (feed
    /// order Alerts, AirQuality, Sun, Moon; within a feed by <c>NextFetchAfterUtc</c>, then id), then at most 5 CAP
    /// lookups, then backfill round-robin — one request per (point, feed) per round — until the tick's 30 requests are
    /// spent. A <c>403</c>/<c>429</c> on any feed request pauses every feed request of the process.
    /// </summary>
    private async Task FetchFeedsAsync(
        IServiceProvider services, WeatherSettings settings, WeatherTickTally tally, CancellationToken cancellationToken)
    {
        var provider = services.GetRequiredService<WeatherFeedProviderState>();
        if (provider.IsPaused(time.GetUtcNow().UtcDateTime))
        {
            return;
        }

        var context = services.GetRequiredService<OdysseyContext>();
        var served = await WeatherFeedQueue.ServedAsync(context, settings.MaxTrackedPoints, cancellationToken);
        if (served.Values.All(points => points.Count == 0))
        {
            return;
        }

        var run = new FeedTick(scopes, time, logger, provider, tally, FeedRequestsPerTick);

        // 1. Forward work. Sun and moon fetch one date per request, so a point repeats until its range is complete.
        foreach (var kind in WeatherFeedQueue.Order)
        {
            var due = await context.WeatherFeedSchedules.AsNoTracking()
                .Where(s => s.Kind == kind && served[kind].Contains(s.WeatherPointId))
                .Select(s => new { s.WeatherPointId, s.NextFetchAfterUtc })
                .ToListAsync(cancellationToken);
            var order = served[kind]
                .Select(id => (Id: id, Next: due.FirstOrDefault(d => d.WeatherPointId == id)?.NextFetchAfterUtc))
                .OrderBy(p => p.Next ?? DateTime.MinValue)
                .ThenBy(p => p.Id)
                .Select(p => p.Id);
            foreach (var pointId in order)
            {
                FeedAttempt attempt;
                do
                {
                    attempt = await run.SendAsync(s => s.ForwardAsync(pointId, kind, cancellationToken), pointId, kind, cancellationToken);
                    if (run.Stopped)
                    {
                        return;
                    }
                }
                while (kind is WeatherFeedKind.Sun or WeatherFeedKind.Moon && attempt.Status == FeedAttemptStatus.Ok);
            }
        }

        // 2. CAP lookups for recent alerts only, after every due forward fetch.
        await using (var scope = scopes.CreateAsyncScope())
        {
            var candidates = await scope.ServiceProvider.GetRequiredService<WeatherFeedFetchService>()
                .CapCandidatesAsync(served[WeatherFeedKind.Alerts], Math.Min(CapLookupsPerTick, run.Remaining), cancellationToken);
            foreach (var alertId in candidates)
            {
                await run.SendAsync(s => s.CapLookupAsync(alertId, cancellationToken), null, WeatherFeedKind.Alerts, cancellationToken);
                if (run.Stopped)
                {
                    return;
                }
            }
        }

        // 3. Backfill, round-robin, so a large sun backfill cannot starve the alert archive or another point.
        var active = WeatherFeedQueue.Order.SelectMany(kind => served[kind].Select(id => (Id: id, Kind: kind))).ToList();
        while (active.Count > 0 && !run.Stopped)
        {
            foreach (var (pointId, kind) in active.ToList())
            {
                var attempt = await run.SendAsync(s => s.BackfillAsync(pointId, kind, cancellationToken), pointId, kind, cancellationToken);
                if (run.Stopped)
                {
                    return;
                }

                if (attempt.Status is not (FeedAttemptStatus.Ok or FeedAttemptStatus.Discarded))
                {
                    active.Remove((pointId, kind));
                }
            }
        }
    }

    /// <summary>One tick's feed budget, provider pause and spacing.</summary>
    private sealed class FeedTick(
        IServiceScopeFactory scopes, TimeProvider time, ILogger logger, WeatherFeedProviderState provider, WeatherTickTally tally, int budget)
    {
        public int Remaining { get; private set; } = budget;

        public bool Stopped { get; private set; }

        public async Task<FeedAttempt> SendAsync(
            Func<WeatherFeedFetchService, Task<FeedAttempt>> request, Guid? pointId, WeatherFeedKind kind, CancellationToken cancellationToken)
        {
            if (Remaining <= 0)
            {
                Stopped = true;
                return FeedAttempt.Nothing;
            }

            FeedAttempt attempt;
            await using (var inner = scopes.CreateAsyncScope())
            {
                try
                {
                    attempt = await request(inner.ServiceProvider.GetRequiredService<WeatherFeedFetchService>());
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // Counted as a provider error and as a spent request, so a point that keeps throwing cannot loop.
                    logger.LogError(ex, "Weather feed {Kind} fetch for point {WeatherPointId} failed unexpectedly.", kind, pointId);
                    attempt = new FeedAttempt(FeedAttemptStatus.Failed, Sent: true, FailureKind: WeatherFetchFailureKind.ProviderError);
                }
            }

            if (!attempt.Sent)
            {
                return attempt;
            }

            Remaining--;
            tally.Feed(attempt);
            if (attempt.Refused)
            {
                var until = provider.Pause(time.GetUtcNow().UtcDateTime, attempt.RetryAfter);
                logger.LogWarning("MET refused a weather feed request; every feed request is paused until {PausedUntilUtc:O}.", until);
                Stopped = true;
                return attempt;
            }

            if (Remaining <= 0)
            {
                Stopped = true;
            }

            await Task.Delay(RequestSpacing, time, cancellationToken);
            return attempt;
        }
    }

    private void LogUnreadable()
    {
        var now = time.GetUtcNow().UtcDateTime;
        if (lastUnreadableLog is { } last && now - last < UnreadableLogInterval)
        {
            return;
        }

        lastUnreadableLog = now;
        logger.LogError(
            "The Frost client id cannot be decrypted, so no weather observations are fetched. Re-enter it in System settings → Weather.");
    }
}

/// <summary>One tick's (or one manual run's) weather counts, folded into its run row (issue #409 §4.2).</summary>
internal sealed class WeatherTickTally
{
    public int Attempted { get; private set; }

    public int SkippedNotExpired { get; private set; }

    public int Failed { get; private set; }

    public int ForecastsStored { get; private set; }

    public int ObservationDaysStored { get; private set; }

    public WeatherFetchFailureKind? FailureKind { get; private set; }

    public int FeedRequestsAttempted { get; private set; }

    public int FeedRequestsFailed { get; private set; }

    public int FeedBackfillRequests { get; private set; }

    public int AlertsStored { get; private set; }

    public int AstronomyDaysStored { get; private set; }

    public int AirQualityStepsStored { get; private set; }

    /// <summary>One sent feed request (issue #696 §4).</summary>
    public void Feed(FeedAttempt attempt)
    {
        FeedRequestsAttempted++;
        if (attempt.Backfill)
        {
            FeedBackfillRequests++;
        }

        if (attempt.Status == FeedAttemptStatus.Failed)
        {
            FeedRequestsFailed++;
            FailureKind = attempt.FailureKind ?? WeatherFetchFailureKind.ProviderError;
        }

        AlertsStored += attempt.AlertsStored;
        AstronomyDaysStored += attempt.AstronomyDaysStored;
        AirQualityStepsStored += attempt.AirQualityStepsStored;
    }

    public void Forecast(WeatherAttempt attempt)
    {
        switch (attempt.Status)
        {
            case WeatherAttemptStatus.Skipped:
                SkippedNotExpired++;
                break;
            case WeatherAttemptStatus.NotConfigured:
                break;
            case WeatherAttemptStatus.Failed:
                Attempted++;
                Failed++;
                FailureKind = attempt.FailureKind ?? WeatherFetchFailureKind.ProviderError;
                break;
            default:
                Attempted++;
                if (attempt.StoredNewRun)
                {
                    ForecastsStored++;
                }

                break;
        }
    }

    public void Observations(WeatherObservationTally observations, bool failedUnexpectedly)
    {
        Attempted += Math.Max(observations.Attempted, failedUnexpectedly ? 1 : 0);
        Failed += Math.Max(observations.Failed, failedUnexpectedly ? 1 : 0);
        ObservationDaysStored += observations.DaysStored;
        if (observations.FailureKind is { } kind)
        {
            FailureKind = kind;
        }
        else if (failedUnexpectedly)
        {
            FailureKind = WeatherFetchFailureKind.ProviderError;
        }
    }

    /// <summary>The catalogue fill's one request, counted like any other weather request.</summary>
    public void CatalogueFill(bool sent, WeatherFetchFailureKind? failure)
    {
        if (!sent)
        {
            return;
        }

        Attempted++;
        if (failure is { } kind)
        {
            Failed++;
            FailureKind = kind;
        }
    }

    public void AddTo(WeatherJobRun run)
    {
        run.PointsAttempted += Attempted;
        run.PointsSkippedNotExpired += SkippedNotExpired;
        run.PointsFailed += Failed;
        run.ForecastsStored += ForecastsStored;
        run.ObservationDaysStored += ObservationDaysStored;
        run.FeedRequestsAttempted += FeedRequestsAttempted;
        run.FeedRequestsFailed += FeedRequestsFailed;
        run.FeedBackfillRequests += FeedBackfillRequests;
        run.AlertsStored += AlertsStored;
        run.AstronomyDaysStored += AstronomyDaysStored;
        run.AirQualityStepsStored += AirQualityStepsStored;
        if (FailureKind is { } kind)
        {
            run.FailureKind = kind;
        }
    }
}
