using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core.Journal;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>Why a forecast fetch was asked for. It decides the time budget and what may bring it forward.</summary>
public enum WeatherFetchMode
{
    /// <summary>The scheduler: retries on 5xx and timeouts, 10 s per attempt, 30 s in all.</summary>
    Scheduled,

    /// <summary>A read for an untracked point: one attempt within 5 s, no retry.</summary>
    OnDemand,

    /// <summary>An Admin's refresh: bypasses the refresh interval, never MET's <c>Expires</c> or a pause.</summary>
    Refresh,
}

/// <summary>Which half of a point's weather a fetch writes — each is switched on and off on its own.</summary>
public enum WeatherHalf
{
    Forecast,
    History,
}

public enum WeatherAttemptStatus
{
    /// <summary>A request was sent and its result stored (a new run, or a 304 / same <c>updated_at</c>).</summary>
    Completed,

    /// <summary>A request was sent and failed; the failure and backoff were recorded.</summary>
    Failed,

    /// <summary>Nothing was sent: not due, paused, leased elsewhere, disabled or purging.</summary>
    Skipped,

    /// <summary>No usable contact address, so nothing may be sent.</summary>
    NotConfigured,

    /// <summary>A request was sent, but the point was disabled, moved or purged meanwhile: nothing stored.</summary>
    Discarded,
}

public sealed record WeatherAttempt(
    WeatherAttemptStatus Status,
    bool StoredNewRun = false,
    DateTime? IssuedAtUtc = null,
    WeatherFetchFailureKind? FailureKind = null);

/// <summary>
/// Fetching and storing weather for one point (issue #348 §3; issue #387): claiming, the request, write fencing,
/// backoff, and the <see cref="WeatherDay"/> rebuild. Shared by the scheduler, the on-demand read and the
/// Admin refresh, so all three spend one backoff.
/// </summary>
/// <remarks>
/// <para>
/// <b>Claiming.</b> Before any outbound call the schedule row's <see cref="WeatherPointSchedule.Version"/>
/// is rotated together with a two-minute lease. A concurrency failure means another replica holds the job.
/// </para>
/// <para>
/// <b>Write fencing.</b> The rows a fetch produces and the schedule update are saved in one
/// <c>SaveChangesAsync</c> under the version it claimed with. Disable, apply and purge each rotate the version,
/// so a fetch in flight when they happen fails its save and stores nothing (AC 43). Before saving it also
/// re-reads the point and discards when weather was turned off, a purge started, or the site changed.
/// </para>
/// </remarks>
public sealed class WeatherFetchService
{
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(6);
    private static readonly TimeSpan BaseBackoff = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ScheduledAttemptBudget = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OnDemandBudget = TimeSpan.FromSeconds(5);
    private const int ScheduledAttempts = 3;

    /// <summary>Observations for a day are fetched once it is past this site-local hour.</summary>
    public const int ObservationLocalHour = 8;

    private readonly OdysseyContext context;
    private readonly IWeatherForecastSource forecasts;
    private readonly IWeatherObservationSource observations;
    private readonly IWeatherSettingsLookup settings;
    private readonly ISecretSettingsReader secrets;
    private readonly TimeProvider time;
    private readonly ILogger<WeatherFetchService> logger;
    private readonly IWeatherStationCatalogue? catalogue;
    private readonly IWeatherFrostPause? pause;

    public WeatherFetchService(
        OdysseyContext context,
        IWeatherForecastSource forecasts,
        IWeatherObservationSource observations,
        IWeatherSettingsLookup settings,
        ISecretSettingsReader secrets,
        TimeProvider? time = null,
        ILogger<WeatherFetchService>? logger = null,
        IWeatherStationCatalogue? catalogue = null,
        IWeatherFrostPause? pause = null)
    {
        this.catalogue = catalogue;
        this.pause = pause;
        this.context = context;
        this.forecasts = forecasts;
        this.observations = observations;
        this.settings = settings;
        this.secrets = secrets;
        this.time = time ?? TimeProvider.System;
        this.logger = logger ?? NullLogger<WeatherFetchService>.Instance;
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    // ── Forecast ──────────────────────────────────────────────────────────────────────────────────

    public async Task<WeatherAttempt> FetchForecastAsync(Guid pointId, WeatherFetchMode mode, CancellationToken cancellationToken)
    {
        var configured = await settings.GetAsync(cancellationToken);
        if (configured.Contact is not { } contact)
        {
            return new WeatherAttempt(WeatherAttemptStatus.NotConfigured);
        }

        var weather = await context.WeatherPoints.AsNoTracking()
            .FirstOrDefaultAsync(w => w.WeatherPointId == pointId, cancellationToken);
        if (weather is null || !weather.ForecastEnabled || weather.PurgeStartedAt is not null)
        {
            return new WeatherAttempt(WeatherAttemptStatus.Skipped);
        }

        var schedule = await context.WeatherPointSchedules
            .FirstOrDefaultAsync(s => s.WeatherPointId == pointId, cancellationToken);
        var now = Now;
        if (schedule is null || !ForecastDue(schedule, mode, now) || schedule.LeaseUntilUtc > now)
        {
            return new WeatherAttempt(WeatherAttemptStatus.Skipped, FailureKind: schedule?.ForecastFailureKind);
        }

        if (!await ClaimAsync(schedule, now, cancellationToken))
        {
            return new WeatherAttempt(WeatherAttemptStatus.Skipped);
        }

        var site = await context.WeatherPointSites.AsNoTracking()
            .FirstAsync(s => s.WeatherPointId == pointId && s.SiteVersion == weather.CurrentSiteVersion, cancellationToken);
        var query = new WeatherSiteQuery(site.Latitude, site.Longitude, site.AltitudeMeters);

        var result = await RequestForecastAsync(query, contact, schedule.ForecastLastModified, mode, cancellationToken);
        now = Now;

        WeatherForecastRun? run = null;
        DateTime? issuedAt = null;
        switch (result.Outcome)
        {
            case WeatherFetchOutcome.Ok:
                var payload = result.Payload!;
                issuedAt = payload.UpdatedAtUtc;
                var newest = await context.WeatherForecastRuns.AsNoTracking()
                    .Where(r => r.WeatherPointId == pointId && r.SiteVersion == site.SiteVersion)
                    .MaxAsync(r => (DateTime?)r.ProviderUpdatedAt, cancellationToken);
                if (newest != payload.UpdatedAtUtc)
                {
                    run = BuildRun(pointId, site, payload, result.ExpiresUtc, now);
                    context.WeatherForecastRuns.Add(run);
                }

                RecordForecastSuccess(schedule, result, configured, now);
                break;
            case WeatherFetchOutcome.NotModified:
                RecordForecastSuccess(schedule, result, configured, now);
                break;
            default:
                RecordForecastFailure(schedule, result.FailureKind ?? WeatherFetchFailureKind.ProviderError, result.RetryAfter, now);
                break;
        }

        if (!await FencedSaveAsync(schedule, site.SiteVersion, WeatherHalf.Forecast, cancellationToken))
        {
            return new WeatherAttempt(WeatherAttemptStatus.Discarded);
        }

        if (run is not null)
        {
            var timeline = await TimelineAsync(pointId, cancellationToken);
            // A step's period can reach into the next date, whose coverage it then changes too.
            var dates = run.Steps
                .SelectMany(step => new[] { step.TimeUtc, step.TimeUtc.AddHours(step.PeriodHours).AddTicks(-1) })
                .Select(timeline.DateForInstant).Distinct().ToList();
            await RebuildDaysAsync(pointId, timeline, dates, cancellationToken);
        }

        return result.Outcome == WeatherFetchOutcome.Failed
            ? new WeatherAttempt(WeatherAttemptStatus.Failed, FailureKind: schedule.ForecastFailureKind)
            : new WeatherAttempt(WeatherAttemptStatus.Completed, run is not null, issuedAt);
    }

    /// <summary>
    /// The scheduler and the on-demand read honour <see cref="WeatherPointSchedule.NextForecastFetchAfterUtc"/>,
    /// which carries the interval, MET's <c>Expires</c> and any backoff. A refresh honours <c>Expires</c> and a
    /// pause but not the interval: it may bring a fetch forward, never shorten a pause (§7.14).
    /// </summary>
    private static bool ForecastDue(WeatherPointSchedule schedule, WeatherFetchMode mode, DateTime now)
    {
        if (mode != WeatherFetchMode.Refresh || schedule.ForecastFailureKind is not null)
        {
            return schedule.NextForecastFetchAfterUtc is not { } next || next <= now;
        }

        return schedule.ForecastExpiresAtUtc is not { } expires || expires <= now;
    }

    private async Task<ForecastFetchResult> RequestForecastAsync(
        WeatherSiteQuery query, string contact, string? lastModified, WeatherFetchMode mode, CancellationToken cancellationToken)
    {
        if (mode == WeatherFetchMode.OnDemand)
        {
            return await forecasts.FetchAsync(query, contact, lastModified, OnDemandBudget, cancellationToken);
        }

        var attempts = mode == WeatherFetchMode.Scheduled ? ScheduledAttempts : 1;
        ForecastFetchResult result = null!;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            result = await forecasts.FetchAsync(query, contact, lastModified, ScheduledAttemptBudget, cancellationToken);
            // Only a 5xx, a timeout or a network error is retried — never a 403, a 429 or a bad body.
            if (result.Outcome != WeatherFetchOutcome.Failed
                || result.FailureKind is not (WeatherFetchFailureKind.ProviderError or WeatherFetchFailureKind.Timeout))
            {
                break;
            }
        }

        return result;
    }

    private void RecordForecastSuccess(WeatherPointSchedule schedule, ForecastFetchResult result, WeatherSettings configured, DateTime now)
    {
        var interval = now.AddMinutes(configured.RefreshIntervalMinutes);
        var expires = result.ExpiresUtc ?? now;
        schedule.NextForecastFetchAfterUtc = (expires > interval ? expires : interval).Add(Jitter());
        schedule.ForecastExpiresAtUtc = result.ExpiresUtc;
        schedule.ForecastLastModified = result.LastModified;
        schedule.LastForecastSuccessUtc = now;
        schedule.ForecastFailureKind = null;
        schedule.ForecastConsecutiveFailures = 0;
    }

    private static void RecordForecastFailure(
        WeatherPointSchedule schedule, WeatherFetchFailureKind kind, TimeSpan? retryAfter, DateTime now)
    {
        schedule.ForecastConsecutiveFailures++;
        schedule.ForecastFailureKind = kind;
        schedule.NextForecastFetchAfterUtc = now.Add(Backoff(kind, schedule.ForecastConsecutiveFailures, retryAfter));
    }

    /// <summary>
    /// <c>15 min × 2ⁿ</c>, capped at 6 h; a <c>403</c> or <c>429</c> goes straight to the cap, and a longer
    /// <c>Retry-After</c> wins (§3 step 7).
    /// </summary>
    public static TimeSpan Backoff(WeatherFetchFailureKind kind, int consecutiveFailures, TimeSpan? retryAfter)
    {
        var delay = kind is WeatherFetchFailureKind.ProviderRejected or WeatherFetchFailureKind.RateLimited
            ? MaxBackoff
            : TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, BaseBackoff.Ticks * (1L << Math.Clamp(consecutiveFailures - 1, 0, 10))));
        return retryAfter is { } wait && wait > delay ? wait : delay;
    }

    private static TimeSpan Jitter() => TimeSpan.FromSeconds(Random.Shared.Next(0, 121));

    private static WeatherForecastRun BuildRun(
        Guid pointId, WeatherPointSite site, ForecastPayload payload, DateTime? expires, DateTime now)
    {
        var run = new WeatherForecastRun
        {
            WeatherForecastRunId = Guid.NewGuid(),
            WeatherPointId = pointId,
            SiteVersion = site.SiteVersion,
            Provider = WeatherProvider.MetNorway,
            ProviderUpdatedAt = payload.UpdatedAtUtc,
            FetchedAtUtc = now,
            ExpiresAtUtc = expires,
            Latitude = site.Latitude,
            Longitude = site.Longitude,
            AltitudeMeters = site.AltitudeMeters,
        };

        foreach (var step in payload.Steps)
        {
            run.Steps.Add(new WeatherForecastStep
            {
                WeatherForecastRunId = run.WeatherForecastRunId,
                WeatherPointId = pointId,
                SiteVersion = site.SiteVersion,
                RunProviderUpdatedAt = payload.UpdatedAtUtc,
                RunFetchedAtUtc = now,
                TimeUtc = DateTime.SpecifyKind(step.TimeUtc, DateTimeKind.Utc),
                PeriodHours = step.PeriodHours,
                AirTemperatureC = step.AirTemperatureC,
                RelativeHumidityPct = step.RelativeHumidityPct,
                CloudAreaFractionPct = step.CloudAreaFractionPct,
                AirPressureHpa = step.AirPressureHpa,
                WindSpeedMps = step.WindSpeedMps,
                WindGustMps = step.WindGustMps,
                WindFromDirectionDeg = step.WindFromDirectionDeg,
                UvIndexClearSky = step.UvIndexClearSky,
                SymbolCode = step.SymbolCode,
                PrecipitationMm = step.PrecipitationMm,
                PrecipitationProbabilityPct = step.PrecipitationProbabilityPct,
                TempMinC = step.TempMinC,
                TempMaxC = step.TempMaxC,
            });
        }

        return run;
    }

    // ── Observations ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Whether <see cref="FetchObservationsAsync"/> can run at all: a MET contact and a Frost client ID are both
    /// set. An unreadable client ID counts as set — that is a fault an Admin repairs, not a missing setup.
    /// </summary>
    public async Task<bool> ObservationsConfiguredAsync(CancellationToken cancellationToken)
    {
        if ((await settings.GetAsync(cancellationToken)).Contact is null)
        {
            return false;
        }

        var secret = await secrets.GetAsync(SecretSettingKeys.WeatherFrostClientId, cancellationToken);
        return secret.State != SecretReadState.NotSet;
    }

    /// <summary>
    /// One Frost step for one point (§3 observations): resolve the station, then either the daily fetch
    /// of the last seven days or one year of backfill — one request per call, so the scheduler stays at or
    /// below 1 request/s. Returns the secret's state so the scheduler can log an unreadable one.
    /// </summary>
    public async Task<SecretReadState> FetchObservationsAsync(
        Guid pointId, CancellationToken cancellationToken, WeatherObservationTally? tally = null)
    {
        var configured = await settings.GetAsync(cancellationToken);
        var secret = await secrets.GetAsync(SecretSettingKeys.WeatherFrostClientId, cancellationToken);
        if (configured.Contact is not { } contact || !secret.TryGetValue(out var clientId))
        {
            return secret.State;
        }

        var weather = await context.WeatherPoints
            .FirstOrDefaultAsync(w => w.WeatherPointId == pointId, cancellationToken);
        if (weather is null || !weather.HistoryEnabled || weather.PurgeStartedAt is not null)
        {
            return secret.State;
        }

        var schedule = await context.WeatherPointSchedules
            .FirstOrDefaultAsync(s => s.WeatherPointId == pointId, cancellationToken);
        var now = Now;
        if (schedule is null || (schedule.NextObservationFetchAfterUtc > now && !FirstLookupPending(weather, schedule)) || schedule.LeaseUntilUtc > now)
        {
            return secret.State;
        }

        var timeline = await TimelineAsync(pointId, cancellationToken);
        var site = timeline.Current;
        var localNow = WeatherSiteTimeline.LocalTime(now, site);
        var today = DateOnly.FromDateTime(localNow);
        var yesterday = today.AddDays(-1);
        var firstOwned = site.SiteVersion == 1 ? DateOnly.MinValue : timeline.FirstOwnedDate(site);

        // History windows (issue #436): only days inside a window are fetched, and the coverage rows say which of them
        // were already asked for. A gap is an effective day not yet covered.
        var windows = await context.WeatherPointHistoryWindows.AsNoTracking()
            .Where(w => w.WeatherPointId == pointId)
            .Select(w => new WeatherWindow(w.FromDate, w.ToDate))
            .ToListAsync(cancellationToken);
        var coverage = await context.WeatherObservationCoverages
            .Where(c => c.WeatherPointId == pointId && c.SiteVersion == site.SiteVersion)
            .OrderBy(c => c.FromDate)
            .ToListAsync(cancellationToken);

        // Frost has finished yesterday by ObservationLocalHour; before then the newest complete day is the one before.
        // A place never fetched for its current site does not wait for that hour: it starts at once with the days
        // already complete, and the morning run adds yesterday — so newly turned-on history shows within minutes.
        var morning = localNow.Hour >= ObservationLocalHour;
        var lastComplete = morning ? yesterday : yesterday.AddDays(-1);
        var neverFetched = schedule.ObservationsCheckedThroughDate is null;
        var dailyPending = schedule.ObservationsCheckedThroughDate is not { } checkedThrough || checkedThrough < yesterday;
        var dailyAllowed = dailyPending && (morning || neverFetched);

        // The recent re-check re-asks the last seven complete days for late corrections, clipped to the windows.
        var recheckFrom = Max(firstOwned, lastComplete.AddDays(-6));
        var recheck = recheckFrom <= lastComplete
            ? WeatherHistoryPlan.ClipToWindows(new WeatherDateRange(recheckFrom, lastComplete), windows)
            : [];
        var gaps = WeatherHistoryPlan.Gaps(windows, Ranges(coverage), firstOwned, lastComplete);

        if (dailyAllowed && recheck.Count == 0)
        {
            // No window touches the last seven days: the re-check is satisfied without a request.
            schedule.ObservationsCheckedThroughDate = lastComplete;
            dailyAllowed = false;
            dailyPending = lastComplete < yesterday;
        }

        if (!dailyAllowed && gaps.Count == 0)
        {
            // Nothing to send: only the wake-up time moves. Saved WITHOUT rotating the version, so it can
            // never fence off a forecast fetch another worker holds on the same point.
            schedule.NextObservationFetchAfterUtc = NextIdleWake(site, now, dailyPending, windows, lastComplete);
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                context.ChangeTracker.Clear();
            }

            return secret.State;
        }

        if (!await ClaimAsync(schedule, now, cancellationToken))
        {
            return secret.State;
        }

        // Station resolution, for the current site only (§3 step 1): one measure group per call, so the scheduler
        // stays at one request per call; a group that found nothing is asked again at most once per 24 h.
        var stations = await context.WeatherStations.Where(st => st.WeatherPointId == pointId).ToListAsync(cancellationToken);
        if (WeatherStationGroups.Pending(stations, now) is { } group)
        {
            var lookup = await observations.FindStationAsync(
                new WeatherSiteQuery(site.Latitude, site.Longitude, site.AltitudeMeters), group, contact, clientId, cancellationToken);
            now = Now;
            tally?.Attempt();
            if (!lookup.Succeeded)
            {
                tally?.Fail(lookup.FailureKind ?? WeatherFetchFailureKind.ProviderError);
                RecordObservationFailure(schedule, lookup.FailureKind ?? WeatherFetchFailureKind.ProviderError, lookup.RetryAfter, now);
                await RaisePauseAsync(lookup.FailureKind, lookup.RetryAfter, now, cancellationToken);
                await FencedSaveAsync(schedule, site.SiteVersion, WeatherHalf.History, cancellationToken);
                return secret.State;
            }

            var row = stations.FirstOrDefault(st => st.Group == group);
            if (row is null)
            {
                row = new WeatherStation { WeatherPointId = pointId, Group = group };
                context.WeatherStations.Add(row);
                stations.Add(row);
            }

            var found = lookup.Station;
            if (found is not null)
            {
                await DescribeInCatalogueAsync(found, now, cancellationToken);
            }

            var changed = row.StationId != found?.Id;
            row.StationId = found?.Id;
            row.Name = found?.Name;
            row.DistanceKm = found is null ? null : Math.Round((decimal)found.DistanceKm, 1);
            row.AltitudeMeters = found?.AltitudeMeters;
            row.ResolvedAtUtc = now;
            if (stations.Count == WeatherStationGroups.All.Count)
            {
                weather.StationResolvedAtUtc ??= now;
            }

            // A group that gained a station measures every window again: its days so far are empty. Only the current
            // site's coverage goes, in this same fenced save (issue #436 §3.3 step 2).
            // The hourly match prefers the daily station, so a new daily station re-runs the group's hourly match
            // (issue #724 §9). A group that had an hourly station may get another one: the current site's hourly
            // coverage goes in this same save, so every window is measured again under the merge rule's re-fetch.
            if (changed)
            {
                var hourly = await context.WeatherHourlyStations
                    .Where(h => h.WeatherPointId == pointId && h.Group == group)
                    .ToListAsync(cancellationToken);
                context.WeatherHourlyStations.RemoveRange(hourly);
                context.WeatherHourlyStationCandidates.RemoveRange(await context.WeatherHourlyStationCandidates
                    .Where(h => h.WeatherPointId == pointId && h.Group == group)
                    .ToListAsync(cancellationToken));
                if (hourly.Any(h => h.StationId is not null))
                {
                    context.WeatherObservationHourCoverages.RemoveRange(await context.WeatherObservationHourCoverages
                        .Where(c => c.WeatherPointId == pointId && c.SiteVersion == site.SiteVersion)
                        .ToListAsync(cancellationToken));
                    schedule.HourlyChunkCeilingDays = null;
                }
            }

            if (changed && found is not null && schedule.ObservationsCheckedThroughDate is not null)
            {
                context.WeatherObservationCoverages.RemoveRange(coverage);
                schedule.ObservationsCheckedThroughDate = null;
            }

            // One request per call keeps the scheduler at ≤ 1 request/s: the lookup was this call's request, so
            // the next lookup or the daily fetch waits for the next tick — immediately due unless nothing was found.
            var anyStation = stations.Any(st => st.StationId is not null);
            var morePending = stations.Count < WeatherStationGroups.All.Count;
            schedule.NextObservationFetchAfterUtc = anyStation || morePending ? now : now.AddHours(24);
            await FencedSaveAsync(schedule, site.SiteVersion, WeatherHalf.History, cancellationToken);
            return secret.State;
        }

        var chosen = stations.Where(st => st.StationId is not null).ToDictionary(st => st.Group, st => st.StationId!);
        if (chosen.Count == 0)
        {
            schedule.NextObservationFetchAfterUtc = now.AddHours(24);
            await FencedSaveAsync(schedule, site.SiteVersion, WeatherHalf.History, cancellationToken);
            return secret.State;
        }

        // One request carries every station; a longer backfill chunk per station would outgrow the response cap.
        var stationIds = chosen.Values.Distinct(StringComparer.Ordinal).ToList();
        var chunkDays = BackfillChunkDays / stationIds.Count;

        // The parts this request answers for, and their hull — what is actually sent.
        var daily = dailyAllowed;
        var parts = daily ? recheck : BackfillParts(gaps, chunkDays);
        var from = parts[0].From;
        var to = parts[^1].To;

        var inserted = new List<DateOnly>();
        var elements = chosen.Keys.SelectMany(FrostObservationSource.Elements).Distinct(StringComparer.Ordinal).ToList();
        var fetched = await observations.FetchDailyAsync(stationIds, elements, from, to, contact, clientId, cancellationToken);
        now = Now;
        tally?.Attempt();
        if (!fetched.Succeeded)
        {
            tally?.Fail(fetched.FailureKind ?? WeatherFetchFailureKind.ProviderError);
            RecordObservationFailure(schedule, fetched.FailureKind ?? WeatherFetchFailureKind.ProviderError, fetched.RetryAfter, now);
            await RaisePauseAsync(fetched.FailureKind, fetched.RetryAfter, now, cancellationToken);
            await FencedSaveAsync(schedule, site.SiteVersion, WeatherHalf.History, cancellationToken);
            return secret.State;
        }

        // Only days inside a window are stored: the hull of several short gaps also returns the days between them.
        var wanted = Compose(chosen, fetched.Days).Where(day => parts.Any(part => part.Contains(day.Date))).ToList();
        inserted = await StageObservationsAsync(pointId, site.SiteVersion, chosen, wanted, now, cancellationToken);
        tally?.Store(inserted.Count);

        // Coverage advances even on an empty result, so an empty range is never re-requested (AC 16).
        foreach (var part in parts)
        {
            AddCoverage(coverage, pointId, site.SiteVersion, part);
        }

        if (daily)
        {
            schedule.ObservationsCheckedThroughDate = lastComplete;
        }

        schedule.LastObservationSuccessUtc = now;
        schedule.ObservationFailureKind = null;
        schedule.ObservationConsecutiveFailures = 0;
        var moreBackfill = WeatherHistoryPlan.Gaps(windows, Ranges(coverage), firstOwned, lastComplete).Count > 0;
        // An early first fetch still owes yesterday, so it wakes at this morning's window rather than tomorrow's.
        schedule.NextObservationFetchAfterUtc = moreBackfill
            ? now
            : NextIdleWake(site, now, schedule.ObservationsCheckedThroughDate < yesterday, windows, lastComplete);

        if (await FencedSaveAsync(schedule, site.SiteVersion, WeatherHalf.History, cancellationToken) && inserted.Count > 0)
        {
            await RebuildDaysAsync(pointId, timeline, inserted, cancellationToken);
        }

        return secret.State;
    }

    /// <summary>
    /// One backfill request's parts: the newest <paramref name="chunkDays"/> of the newest gap, then older gaps for as
    /// long as the hull still fits one chunk — so many short windows do not multiply Frost requests (#436 §3.3 step 4).
    /// </summary>
    internal static List<WeatherDateRange> BackfillParts(IReadOnlyList<WeatherDateRange> gapsNewestFirst, int chunkDays)
    {
        var newest = gapsNewestFirst[0];
        var to = newest.To;
        var parts = new List<WeatherDateRange>
        {
            new(newest.Days > chunkDays ? to.AddDays(-(chunkDays - 1)) : newest.From, to),
        };
        var whole = newest.Days <= chunkDays;
        for (var k = 1; whole && k < gapsNewestFirst.Count; k++)
        {
            var older = gapsNewestFirst[k];
            if (to.DayNumber - older.From.DayNumber + 1 > chunkDays)
            {
                break;
            }

            parts.Insert(0, older);
        }

        return parts;
    }

    /// <summary>
    /// Records a covered range, merging with overlapping or adjacent rows. A row keeps its key where it can: an
    /// extension at the upper edge updates <c>ToDate</c> in place; one at the lower edge removes the old row and adds a
    /// row with a different <c>FromDate</c>, so no save ever deletes and inserts one key (issue #436 §4.2).
    /// </summary>
    private void AddCoverage(List<WeatherObservationCoverage> rows, Guid pointId, int siteVersion, WeatherDateRange range)
    {
        var from = range.From;
        var to = range.To;
        var absorbed = rows.Where(r => r.FromDate.DayNumber <= to.DayNumber + 1 && r.ToDate.DayNumber + 1 >= from.DayNumber).ToList();
        foreach (var row in absorbed)
        {
            if (row.FromDate < from)
            {
                from = row.FromDate;
            }

            if (row.ToDate > to)
            {
                to = row.ToDate;
            }
        }

        var keep = absorbed.FirstOrDefault(r => r.FromDate == from);
        foreach (var row in absorbed.Where(r => r != keep))
        {
            context.WeatherObservationCoverages.Remove(row);
            rows.Remove(row);
        }

        if (keep is not null)
        {
            keep.ToDate = to;
        }
        else
        {
            var added = new WeatherObservationCoverage { WeatherPointId = pointId, SiteVersion = siteVersion, FromDate = from, ToDate = to };
            context.WeatherObservationCoverages.Add(added);
            rows.Add(added);
        }

        rows.Sort((a, b) => a.FromDate.CompareTo(b.FromDate));
    }

    /// <summary>
    /// The newest day Frost has finished for <paramref name="site"/>: yesterday from <see cref="ObservationLocalHour"/>
    /// site-local, the day before until then. The fetcher's and the read path's one definition.
    /// </summary>
    internal static DateOnly LastComplete(WeatherPointSite site, DateTime nowUtc)
    {
        var local = WeatherSiteTimeline.LocalTime(nowUtc, site);
        var yesterday = DateOnly.FromDateTime(local).AddDays(-1);
        return local.Hour >= ObservationLocalHour ? yesterday : yesterday.AddDays(-1);
    }

    private static List<WeatherDateRange> Ranges(IEnumerable<WeatherObservationCoverage> rows) =>
        rows.Select(r => new WeatherDateRange(r.FromDate, r.ToDate)).ToList();

    /// <summary>
    /// When an idle point next needs a look: the next morning while a window reaches past the last complete day; with
    /// only future windows, the morning after the earliest one's first day completes; with none left, a database-only
    /// check in 24 h.
    /// </summary>
    private static DateTime NextIdleWake(
        WeatherPointSite site, DateTime now, bool dailyPending, IReadOnlyList<WeatherWindow> windows, DateOnly lastComplete)
    {
        var current = windows.Any(w => w.From <= lastComplete && (w.To is null || w.To > lastComplete));
        if (current)
        {
            return NextObservationWindow(site, now, dailyPending);
        }

        var upcoming = windows.Where(w => w.From > lastComplete).Select(w => (DateOnly?)w.From).Min();
        if (upcoming is { } first)
        {
            var wake = WeatherSiteTimeline.StartOfDayUtc(first.AddDays(1), WeatherSiteTimeline.Zone(site)).AddHours(ObservationLocalHour);
            return wake > now ? wake : NextObservationWindow(site, now, dailyPending);
        }

        return now.AddHours(24);
    }

    /// <summary>The longest backfill request, in station-days: a year from one station, a third of one from three.</summary>
    internal const int BackfillChunkDays = 365;

    /// <summary>
    /// One day per date from the per-station days: each group's values come from that group's own station, so a
    /// station that also reports another group never overrides the station chosen for it.
    /// </summary>
    internal static IReadOnlyList<ObservationDayData> Compose(
        IReadOnlyDictionary<WeatherMeasureGroup, string> chosen, IReadOnlyList<ObservationDayData> days)
    {
        var byKey = days.GroupBy(d => (d.StationId, d.Date)).ToDictionary(g => g.Key, g => g.First());
        ObservationDayData? From(WeatherMeasureGroup group, DateOnly date) =>
            chosen.TryGetValue(group, out var station) && byKey.TryGetValue((station, date), out var day) ? day : null;

        return [.. days.Select(d => d.Date).Distinct().Order()
            .Select(date =>
            {
                var temperature = From(WeatherMeasureGroup.Temperature, date);
                var precipitation = From(WeatherMeasureGroup.Precipitation, date);
                var wind = From(WeatherMeasureGroup.Wind, date);
                var cloud = From(WeatherMeasureGroup.Cloud, date);
                return new ObservationDayData(date,
                    temperature?.MeanTempC, temperature?.MinTempC, temperature?.MaxTempC,
                    wind?.MeanWindSpeedMps, wind?.MaxWindGustMps, precipitation?.PrecipitationMm, cloud?.MeanCloudCoverPct);
            })
            .Where(day => day.MeanTempC is not null || day.MinTempC is not null || day.MaxTempC is not null
                || day.PrecipitationMm is not null || day.MeanWindSpeedMps is not null || day.MaxWindGustMps is not null
                || day.MeanCloudCoverPct is not null)];
    }

    /// <summary>
    /// Insert a row only when none exists for (point, site, date), or when a value or a group's station differs
    /// (§3 step 4).
    /// </summary>
    private async Task<List<DateOnly>> StageObservationsAsync(
        Guid pointId, int siteVersion, IReadOnlyDictionary<WeatherMeasureGroup, string> chosen,
        IReadOnlyList<ObservationDayData> days, DateTime now, CancellationToken cancellationToken)
    {
        if (days.Count == 0)
        {
            return [];
        }

        var temperatureStation = chosen.GetValueOrDefault(WeatherMeasureGroup.Temperature);
        var precipitationStation = chosen.GetValueOrDefault(WeatherMeasureGroup.Precipitation);
        var windStation = chosen.GetValueOrDefault(WeatherMeasureGroup.Wind);
        var cloudStation = chosen.GetValueOrDefault(WeatherMeasureGroup.Cloud);
        var first = days.Min(day => day.Date);
        var last = days.Max(day => day.Date);
        var existing = (await context.WeatherObservations.AsNoTracking()
                .Where(o => o.WeatherPointId == pointId && o.SiteVersion == siteVersion
                    && o.LocalDate >= first && o.LocalDate <= last)
                .ToListAsync(cancellationToken))
            .GroupBy(o => o.LocalDate)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(o => o.FetchedAtUtc).First());

        var inserted = new List<DateOnly>();
        foreach (var day in days)
        {
            if (existing.TryGetValue(day.Date, out var current)
                && current.MeanTempC == day.MeanTempC && current.MinTempC == day.MinTempC && current.MaxTempC == day.MaxTempC
                && current.MeanWindSpeedMps == day.MeanWindSpeedMps && current.MaxWindGustMps == day.MaxWindGustMps
                && current.PrecipitationMm == day.PrecipitationMm && current.MeanCloudCoverPct == day.MeanCloudCoverPct
                && current.TemperatureStationId == temperatureStation && current.PrecipitationStationId == precipitationStation
                && current.WindStationId == windStation && current.CloudStationId == cloudStation)
            {
                continue;
            }

            context.WeatherObservations.Add(new WeatherObservation
            {
                WeatherObservationId = Guid.NewGuid(),
                WeatherPointId = pointId,
                SiteVersion = siteVersion,
                Provider = WeatherProvider.MetNorway,
                TemperatureStationId = temperatureStation,
                PrecipitationStationId = precipitationStation,
                WindStationId = windStation,
                CloudStationId = cloudStation,
                LocalDate = day.Date,
                MeanTempC = day.MeanTempC,
                MinTempC = day.MinTempC,
                MaxTempC = day.MaxTempC,
                MeanWindSpeedMps = day.MeanWindSpeedMps,
                MaxWindGustMps = day.MaxWindGustMps,
                PrecipitationMm = day.PrecipitationMm,
                MeanCloudCoverPct = day.MeanCloudCoverPct,
                FetchedAtUtc = now,
            });
            inserted.Add(day.Date);
        }

        return inserted;
    }

    /// <summary>A rate limit on any Frost call pauses every Frost call of the instance (issue #724 §3.1).</summary>
    private async Task RaisePauseAsync(WeatherFetchFailureKind? kind, TimeSpan? retryAfter, DateTime now, CancellationToken cancellationToken)
    {
        if (kind == WeatherFetchFailureKind.RateLimited && pause is not null)
        {
            await pause.RaiseAsync(retryAfter, now, cancellationToken);
        }
    }

    private static void RecordObservationFailure(
        WeatherPointSchedule schedule, WeatherFetchFailureKind kind, TimeSpan? retryAfter, DateTime now)
    {
        schedule.ObservationConsecutiveFailures++;
        schedule.ObservationFailureKind = kind;
        schedule.NextObservationFetchAfterUtc = now.Add(Backoff(kind, schedule.ObservationConsecutiveFailures, retryAfter));
    }

    /// <summary>
    /// A place whose history has never started — no station looked up, nothing fetched, no failure pause — is due
    /// whatever its wake-up time says. An earlier release parked such a place until the next morning; this lets it
    /// start at once. A failure pause still holds, and after the first lookup the wake-up time governs again.
    /// </summary>
    internal static bool FirstLookupPending(WeatherPoint weather, WeatherPointSchedule schedule) =>
        weather.StationResolvedAtUtc == null && schedule.ObservationsCheckedThroughDate == null && schedule.ObservationFailureKind == null;

    /// <summary>The next 08:00 site-local after <paramref name="now"/> — today's if it is still pending and ahead.</summary>
    private static DateTime NextObservationWindow(WeatherPointSite site, DateTime now, bool dailyPending)
    {
        var zone = WeatherSiteTimeline.Zone(site);
        var local = WeatherSiteTimeline.LocalTime(now, site);
        var date = DateOnly.FromDateTime(local);
        if (!dailyPending || local.Hour >= ObservationLocalHour)
        {
            date = date.AddDays(1);
        }

        return WeatherSiteTimeline.StartOfDayUtc(date, zone).AddHours(ObservationLocalHour);
    }

    // ── Shared ────────────────────────────────────────────────────────────────────────────────────

    private async Task<bool> ClaimAsync(WeatherPointSchedule schedule, DateTime now, CancellationToken cancellationToken)
    {
        schedule.LeaseUntilUtc = now.Add(LeaseDuration);
        schedule.Version = Guid.NewGuid();
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            context.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>
    /// Describes the chosen station in the station catalogue BEFORE the fenced save (issue #657 §3 step 1). The writer
    /// works on its own context, so this call's tracked schedule, point and station rows are never touched. A failure
    /// is logged and passed over: the catalogue fill places a placeholder for the station and describes it later.
    /// </summary>
    private async Task DescribeInCatalogueAsync(FoundStation found, DateTime now, CancellationToken cancellationToken)
    {
        if (catalogue is null)
        {
            return;
        }

        try
        {
            await catalogue.UpsertAsync(found.Describe(), now, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "The station catalogue write after a station lookup failed; the catalogue fill retries it.");
        }
    }

    /// <summary>
    /// Saves the staged rows and the schedule under the claimed version, after re-checking the fence.
    /// Returns false — with nothing stored — when the job was fenced off.
    /// </summary>
    private async Task<bool> FencedSaveAsync(
        WeatherPointSchedule schedule, int claimedSite, WeatherHalf half, CancellationToken cancellationToken)
    {
        var fence = await context.WeatherPoints.AsNoTracking()
            .Where(w => w.WeatherPointId == schedule.WeatherPointId)
            .Select(w => new { w.ForecastEnabled, w.HistoryEnabled, w.PurgeStartedAt, w.CurrentSiteVersion })
            .FirstOrDefaultAsync(cancellationToken);

        // Each half is fenced by its own switch: turning history off must not discard a forecast in flight.
        var on = fence is not null && (half == WeatherHalf.Forecast ? fence.ForecastEnabled : fence.HistoryEnabled);
        if (fence is null || !on || fence.PurgeStartedAt is not null || fence.CurrentSiteVersion != claimedSite)
        {
            Discard(schedule.WeatherPointId);
            return false;
        }

        schedule.Version = Guid.NewGuid();
        schedule.LeaseUntilUtc = null;
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            Discard(schedule.WeatherPointId);
            return false;
        }
        catch (DbUpdateException ex) when (DbErrors.IsDuplicateKey(ex))
        {
            // Another replica stored the same run first; the unique index makes ours a no-op.
            Discard(schedule.WeatherPointId);
            return false;
        }
    }

    private void Discard(Guid pointId)
    {
        context.ChangeTracker.Clear();
        logger.LogDebug("Weather fetch for point {WeatherPointId} was fenced off; nothing stored.", pointId);
    }

    internal async Task<WeatherSiteTimeline> TimelineAsync(Guid pointId, CancellationToken cancellationToken) =>
        new(await context.WeatherPointSites.AsNoTracking()
            .Where(s => s.WeatherPointId == pointId)
            .ToListAsync(cancellationToken));

    /// <summary>
    /// Upserts <see cref="WeatherDay"/> for <paramref name="dates"/> from the append-only tables (§4). A date
    /// with neither half is removed, so the derived table never holds an empty row.
    /// </summary>
    public Task RebuildDaysAsync(
        Guid pointId, WeatherSiteTimeline timeline, IEnumerable<DateOnly> dates, CancellationToken cancellationToken) =>
        RebuildDaysAsync(pointId, timeline, dates, retried: false, cancellationToken);

    private async Task RebuildDaysAsync(
        Guid pointId, WeatherSiteTimeline timeline, IEnumerable<DateOnly> dates, bool retried, CancellationToken cancellationToken)
    {
        var now = Now;
        foreach (var date in dates.Distinct().Order())
        {
            var owning = timeline.SiteForDate(date);
            var (fromUtc, toUtc) = timeline.DayBoundsUtc(date);
            // From one longest period (12 h) before the day: a step that starts earlier can still cover its
            // first hours, which is all it contributes (the coverage); its values belong to its own day.
            var reachFrom = fromUtc.AddHours(-12);
            var candidates = await WeatherComposer
                .EffectiveStepsQuery(context.WeatherForecastSteps.AsNoTracking(), pointId, reachFrom, toUtc)
                .ToListAsync(cancellationToken);
            var effective = WeatherComposer.EffectiveSteps(candidates);
            var half = WeatherComposer.ForecastHalf(
                effective.Where(s => s.TimeUtc >= fromUtc).ToList(), fromUtc, toUtc, timeline.NoonUtc(date),
                effective.Where(s => s.TimeUtc.AddHours(s.PeriodHours) > fromUtc).ToList());

            var observed = await context.WeatherObservations.AsNoTracking()
                .Where(o => o.WeatherPointId == pointId && o.LocalDate == date)
                .OrderByDescending(o => o.SiteVersion).ThenByDescending(o => o.FetchedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);

            var day = await context.WeatherDays.FirstOrDefaultAsync(d => d.WeatherPointId == pointId && d.LocalDate == date, cancellationToken);
            if (half is null && observed is null)
            {
                if (day is not null)
                {
                    context.WeatherDays.Remove(day);
                }

                continue;
            }

            if (day is null)
            {
                day = new WeatherDay { WeatherPointId = pointId, LocalDate = date };
                context.WeatherDays.Add(day);
            }

            day.ForecastSymbolCode = half?.SymbolCode;
            day.ForecastMinTempC = half?.MinTempC;
            day.ForecastMaxTempC = half?.MaxTempC;
            day.ForecastMeanWindSpeedMps = half?.MeanWindSpeedMps;
            day.ForecastMaxWindGustMps = half?.MaxWindGustMps;
            day.ForecastPrecipitationMm = half?.PrecipitationMm;
            day.ForecastWindFromDirectionDeg = half?.WindFromDirectionDeg;
            day.ForecastMeanRelativeHumidityPct = half?.MeanRelativeHumidityPct;
            day.ForecastMeanAirPressureHpa = half?.MeanAirPressureHpa;
            day.ForecastMaxUvIndexClearSky = half?.MaxUvIndexClearSky;
            day.ForecastCoverageHours = half?.CoverageHours;
            day.ForecastIssuedAtUtc = half?.IssuedAtUtc;
            day.ForecastSiteVersion = half is null ? null : owning.SiteVersion;
            day.ObservedMinTempC = observed?.MinTempC;
            day.ObservedMaxTempC = observed?.MaxTempC;
            day.ObservedMeanTempC = observed?.MeanTempC;
            day.ObservedMeanWindSpeedMps = observed?.MeanWindSpeedMps;
            day.ObservedMaxWindGustMps = observed?.MaxWindGustMps;
            day.ObservedPrecipitationMm = observed?.PrecipitationMm;
            day.ObservedMeanCloudCoverPct = observed?.MeanCloudCoverPct;
            day.ObservedFetchedAtUtc = observed?.FetchedAtUtc;
            day.ObservedSiteVersion = observed?.SiteVersion;
            day.ObservedTemperatureStationId = observed?.TemperatureStationId;
            day.ObservedPrecipitationStationId = observed?.PrecipitationStationId;
            day.ObservedWindStationId = observed?.WindStationId;
            day.ObservedCloudStationId = observed?.CloudStationId;
            day.UpdatedAtUtc = now;
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (!retried && DbErrors.IsDuplicateKey(ex))
        {
            // A concurrent rebuild inserted the same (point, date) first: retry ONCE, as an update. A
            // second collision is left to the next fetch's rebuild — the summary is derived, not lost.
            context.ChangeTracker.Clear();
            await RebuildDaysAsync(pointId, timeline, dates, retried: true, cancellationToken);
        }
    }

    private static DateOnly Max(DateOnly left, DateOnly right) => left > right ? left : right;
}

/// <summary>
/// What one observation fetch did, for the run log (issue #409 §4.2): requests sent, requests failed and the days
/// stored. Counts only — never a point, a station or a place.
/// </summary>
public sealed class WeatherObservationTally
{
    public int Attempted { get; private set; }

    public int Failed { get; private set; }

    public int DaysStored { get; private set; }

    public WeatherFetchFailureKind? FailureKind { get; private set; }

    /// <summary>A Frost answer was a 429: the tick's Frost pass stops, as the shared pause now holds.</summary>
    public bool RateLimited => FailureKind == WeatherFetchFailureKind.RateLimited;

    internal void Attempt() => Attempted++;

    internal void Fail(WeatherFetchFailureKind kind)
    {
        Failed++;
        FailureKind = kind;
    }

    internal void Store(int days) => DaysStored += days;
}
