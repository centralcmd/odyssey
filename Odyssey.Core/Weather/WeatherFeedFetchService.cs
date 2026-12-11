using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Core.Journal;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

public enum FeedAttemptStatus
{
    /// <summary>Nothing left to fetch for this (point, feed) and step.</summary>
    NothingToDo,

    /// <summary>Something is left, but not yet: the feed is in backoff or its next fetch is not due.</summary>
    NotDue,

    /// <summary>Today's backfill budget is spent, or the daily limit is 0.</summary>
    BudgetSpent,

    /// <summary>Another replica holds the claim.</summary>
    Lost,

    /// <summary>A request was sent and the fenced save lost a check: nothing stored.</summary>
    Discarded,

    Ok,
    Failed,
}

/// <summary>One feed request's outcome, for the tick's tally and budget (issue #696 §3).</summary>
public sealed record FeedAttempt(
    FeedAttemptStatus Status,
    bool Sent = false,
    bool Backfill = false,
    WeatherFetchFailureKind? FailureKind = null,
    TimeSpan? RetryAfter = null,
    int AlertsStored = 0,
    int AstronomyDaysStored = 0,
    int AirQualityStepsStored = 0)
{
    /// <summary>A <c>403</c> or <c>429</c>: the job pauses every feed request of the process (§7.6).</summary>
    public bool Refused => FailureKind is WeatherFetchFailureKind.ProviderRejected or WeatherFetchFailureKind.RateLimited;

    public static readonly FeedAttempt Nothing = new(FeedAttemptStatus.NothingToDo);
    public static readonly FeedAttempt NotYet = new(FeedAttemptStatus.NotDue);
    public static readonly FeedAttempt Spent = new(FeedAttemptStatus.BudgetSpent);
}

/// <summary>
/// The point feeds' fetch path (issue #696 §3): one request per call, claimed on the feed schedule's
/// <see cref="WeatherFeedSchedule.Version"/> with a two-minute lease and saved through a fenced save that re-reads
/// the point's feed switch, purge fence and current site and discards on any change. The job drives it.
/// </summary>
/// <remarks>
/// A backfill request is counted against the day's budget in the CLAIM's save, so a failed, discarded or crashed request
/// still counts (finding A-N5). Only dates the current site owns are fetched, so a fetch never overwrites a date an
/// earlier site owns (finding A4).
/// </remarks>
public sealed class WeatherFeedFetchService
{
    /// <summary>The earliest month MET's alert archive holds.</summary>
    public static readonly DateOnly ArchiveFloor = new(2019, 1, 1);

    /// <summary>A month that failed this many times in a row is skipped for <see cref="ArchiveMonthSkip"/>.</summary>
    public const int ArchiveMonthMaxFailures = 5;

    public static readonly TimeSpan ArchiveMonthSkip = TimeSpan.FromDays(30);

    /// <summary>An <c>OutsideCoverage</c> answer waits this long before the next forward try.</summary>
    public static readonly TimeSpan OutsideCoverageWait = TimeSpan.FromHours(24);

    /// <summary>A CAP lookup is tried at most this many times; after that the read-time collapse applies for good.</summary>
    public const int MaxCapAttempts = 3;

    /// <summary>Only alerts ending after now − this are looked up.</summary>
    public static readonly TimeSpan CapLookupHorizon = TimeSpan.FromDays(30);

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ArchiveBudget = TimeSpan.FromSeconds(20);

    /// <summary>How many past days one backfill planning query inspects at a time, newest first.</summary>
    private const int BackfillScanDays = 1000;

    private readonly OdysseyContext context;
    private readonly MetAlertsSource alerts;
    private readonly MetSunSource sun;
    private readonly MetMoonSource moon;
    private readonly MetAirQualitySource airQuality;
    private readonly IWeatherSettingsLookup settings;
    private readonly WeatherFeedProviderState provider;
    private readonly TimeProvider time;
    private readonly ILogger<WeatherFeedFetchService> logger;
    private readonly WeatherFeedPlanner planner;

    public WeatherFeedFetchService(
        OdysseyContext context,
        MetAlertsSource alerts,
        MetSunSource sun,
        MetMoonSource moon,
        MetAirQualitySource airQuality,
        IWeatherSettingsLookup settings,
        WeatherFeedProviderState provider,
        TimeProvider? time = null,
        ILogger<WeatherFeedFetchService>? logger = null)
    {
        this.context = context;
        this.alerts = alerts;
        this.sun = sun;
        this.moon = moon;
        this.airQuality = airQuality;
        this.settings = settings;
        this.provider = provider;
        this.time = time ?? TimeProvider.System;
        this.logger = logger ?? NullLogger<WeatherFeedFetchService>.Instance;
        planner = new WeatherFeedPlanner(context, provider);
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public static bool Enabled(WeatherPoint point, WeatherFeedKind kind) => kind switch
    {
        WeatherFeedKind.Alerts => point.AlertsEnabled,
        WeatherFeedKind.Sun => point.SunEnabled,
        WeatherFeedKind.Moon => point.MoonEnabled,
        WeatherFeedKind.AirQuality => point.AirQualityEnabled,
        _ => false,
    };

    // ── Forward ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// One forward request: the current alerts or air-quality run when due, or the next missing sun or moon date of the
    /// forward range (yesterday to today + <see cref="WeatherRules.AstronomyForwardDays"/>, nearest first).
    /// </summary>
    public async Task<FeedAttempt> ForwardAsync(Guid pointId, WeatherFeedKind kind, CancellationToken cancellationToken)
    {
        var configured = await settings.GetAsync(cancellationToken);
        if (configured.Contact is not { } contact || await LoadAsync(pointId, kind, cancellationToken) is not { } state)
        {
            return FeedAttempt.Nothing;
        }

        var now = Now;
        var schedule = state.Schedule;
        if (schedule.NextFetchAfterUtc is { } next && next > now)
        {
            return FeedAttempt.NotYet;
        }

        var site = state.Site;
        var query = new WeatherSiteQuery(site.Latitude, site.Longitude, site.AltitudeMeters);
        DateOnly? date = null;
        if (kind is WeatherFeedKind.Sun or WeatherFeedKind.Moon)
        {
            date = await NextForwardDateAsync(state, kind, now, cancellationToken);
            if (date is null)
            {
                return FeedAttempt.Nothing;
            }
        }

        if (await ClaimAsync(schedule, now, backfillLimit: null, cancellationToken) != ClaimResult.Claimed)
        {
            return new FeedAttempt(FeedAttemptStatus.Lost);
        }

        switch (kind)
        {
            case WeatherFeedKind.Alerts:
                {
                    var fetched = await alerts.FetchRecentAsync(query, configured.AlertsLanguage, contact, Budget, cancellationToken);
                    now = Now;
                    if (fetched.Payload is not { } payload)
                    {
                        return await ForwardFailedAsync(state, fetched.FailureKind ?? WeatherFetchFailureKind.ProviderError, fetched.RetryAfter, now, cancellationToken);
                    }

                    LogDropped(pointId, payload.Dropped);
                    var stored = await UpsertAlertsAsync(pointId, site.SiteVersion, payload.Alerts, configured.AlertsLanguage, WeatherAlertSource.Recent, now, cancellationToken);
                    ForwardSucceeded(schedule, fetched.ExpiresUtc, TimeSpan.FromMinutes(configured.AlertsRefreshIntervalMinutes), now);
                    return await SavedAsync(state, needsHistory: false, new FeedAttempt(FeedAttemptStatus.Ok, Sent: true, AlertsStored: stored), cancellationToken);
                }

            case WeatherFeedKind.AirQuality:
                {
                    var fetched = await airQuality.FetchAsync(query, null, contact, Budget, cancellationToken);
                    now = Now;
                    if (fetched.Payload is not { } run)
                    {
                        return await ForwardFailedAsync(state, fetched.FailureKind ?? WeatherFetchFailureKind.ProviderError, fetched.RetryAfter, now, cancellationToken);
                    }

                    var stored = await UpsertAirQualityAsync(pointId, site.SiteVersion, run, cancellationToken);
                    schedule.AreaName = run.AreaName;
                    ForwardSucceeded(schedule, fetched.ExpiresUtc, TimeSpan.FromMinutes(configured.AirQualityRefreshIntervalMinutes), now);
                    return await SavedAsync(state, needsHistory: false, new FeedAttempt(FeedAttemptStatus.Ok, Sent: true, AirQualityStepsStored: stored), cancellationToken);
                }

            default:
                {
                    var (ok, failure, retryAfter) = await FetchAstronomyAsync(state, kind, date!.Value, query, contact, cancellationToken);
                    now = Now;
                    if (!ok)
                    {
                        return await ForwardFailedAsync(state, failure!.Value, retryAfter, now, cancellationToken);
                    }

                    schedule.LastSuccessUtc = now;
                    schedule.FailureKind = null;
                    schedule.ConsecutiveFailures = 0;
                    schedule.NextFetchAfterUtc = null;
                    return await SavedAsync(state, needsHistory: false, new FeedAttempt(FeedAttemptStatus.Ok, Sent: true, AstronomyDaysStored: 1), cancellationToken);
                }
        }
    }

    private static void ForwardSucceeded(WeatherFeedSchedule schedule, DateTime? expires, TimeSpan interval, DateTime now)
    {
        schedule.LastSuccessUtc = now;
        schedule.ExpiresAtUtc = expires;
        schedule.FailureKind = null;
        schedule.ConsecutiveFailures = 0;
        var byInterval = now + interval;
        schedule.NextFetchAfterUtc = expires is { } e && e > byInterval ? e : byInterval;
    }

    private async Task<FeedAttempt> ForwardFailedAsync(
        PointState state, WeatherFetchFailureKind kind, TimeSpan? retryAfter, DateTime now, CancellationToken cancellationToken)
    {
        var schedule = state.Schedule;
        schedule.FailureKind = kind;
        schedule.ConsecutiveFailures++;
        schedule.NextFetchAfterUtc = now + Wait(kind, schedule.ConsecutiveFailures, retryAfter);
        await FencedSaveAsync(state, needsHistory: false, cancellationToken);
        return new FeedAttempt(FeedAttemptStatus.Failed, Sent: true, FailureKind: kind, RetryAfter: retryAfter);
    }

    /// <summary>The backoff after a failure: the forecast curve, 24 h for <c>OutsideCoverage</c>, and <c>Retry-After</c> clamped to 24 h.</summary>
    internal static TimeSpan Wait(WeatherFetchFailureKind kind, int consecutiveFailures, TimeSpan? retryAfter)
    {
        if (kind == WeatherFetchFailureKind.OutsideCoverage)
        {
            return OutsideCoverageWait;
        }

        var clamped = retryAfter is { } r && r > WeatherFeedProviderState.MaxPause ? WeatherFeedProviderState.MaxPause : retryAfter;
        return WeatherFetchService.Backoff(kind, consecutiveFailures, clamped);
    }

    /// <summary>The nearest forward date the current site owns with no half of this kind stored for it: today, the next days, then yesterday.</summary>
    private async Task<DateOnly?> NextForwardDateAsync(PointState state, WeatherFeedKind kind, DateTime now, CancellationToken cancellationToken)
    {
        var today = WeatherSiteTimeline.LocalDate(now, state.Site);
        var candidates = Enumerable.Range(0, WeatherRules.AstronomyForwardDays + 1).Select(today.AddDays).Append(today.AddDays(-1))
            .Where(d => d >= WeatherRules.HistoryFloor && state.Timeline.SiteForDate(d).SiteVersion == state.Site.SiteVersion)
            .ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        var stored = await StoredDatesAsync(state.Point.WeatherPointId, kind, state.Site.SiteVersion, candidates.Min(), candidates.Max(), cancellationToken);
        return candidates.Where(d => !stored.Contains(d)).Select(d => (DateOnly?)d).FirstOrDefault();
    }

    private async Task<HashSet<DateOnly>> StoredDatesAsync(
        Guid pointId, WeatherFeedKind kind, int siteVersion, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var days = context.WeatherAstronomyDays.AsNoTracking()
            .Where(d => d.WeatherPointId == pointId && d.LocalDate >= from && d.LocalDate <= to);
        var dates = kind == WeatherFeedKind.Sun
            ? days.Where(d => d.SunFetchedAtUtc != null && d.SunSiteVersion == siteVersion)
            : days.Where(d => d.MoonFetchedAtUtc != null && d.MoonSiteVersion == siteVersion);
        return (await dates.Select(d => d.LocalDate).ToListAsync(cancellationToken)).ToHashSet();
    }

    private async Task<(bool Ok, WeatherFetchFailureKind? Failure, TimeSpan? RetryAfter)> FetchAstronomyAsync(
        PointState state, WeatherFeedKind kind, DateOnly date, WeatherSiteQuery query, string contact, CancellationToken cancellationToken)
    {
        var zone = WeatherSiteTimeline.Zone(state.Site);
        var midnight = WeatherSiteTimeline.StartOfDayUtc(date, zone);
        var offset = zone.GetUtcOffset(midnight);
        var now = Now;
        var row = await context.WeatherAstronomyDays
            .FirstOrDefaultAsync(d => d.WeatherPointId == state.Point.WeatherPointId && d.LocalDate == date, cancellationToken);
        if (kind == WeatherFeedKind.Sun)
        {
            var fetched = await sun.FetchAsync(query, date, offset, contact, Budget, cancellationToken);
            if (fetched.Payload is not { } data)
            {
                return (false, fetched.FailureKind ?? WeatherFetchFailureKind.ProviderError, fetched.RetryAfter);
            }

            row ??= AddDay(state.Point.WeatherPointId, date);
            row.SunSiteVersion = state.Site.SiteVersion;
            row.SunriseUtc = data.SunriseUtc;
            row.SunsetUtc = data.SunsetUtc;
            row.SolarNoonUtc = data.SolarNoonUtc;
            row.SolarNoonElevationDeg = data.SolarNoonElevationDeg;
            row.SolarMidnightElevationDeg = data.SolarMidnightElevationDeg;
            row.SunFetchedAtUtc = now;
        }
        else
        {
            var fetched = await moon.FetchAsync(query, date, offset, contact, Budget, cancellationToken);
            if (fetched.Payload is not { } data)
            {
                return (false, fetched.FailureKind ?? WeatherFetchFailureKind.ProviderError, fetched.RetryAfter);
            }

            row ??= AddDay(state.Point.WeatherPointId, date);
            row.MoonSiteVersion = state.Site.SiteVersion;
            row.MoonriseUtc = data.MoonriseUtc;
            row.MoonsetUtc = data.MoonsetUtc;
            row.HighMoonUtc = data.HighMoonUtc;
            row.MoonPhaseDeg = data.MoonPhaseDeg;
            row.MoonFetchedAtUtc = now;
        }

        return (true, null, null);
    }

    private WeatherAstronomyDay AddDay(Guid pointId, DateOnly date)
    {
        var row = new WeatherAstronomyDay { WeatherPointId = pointId, LocalDate = date };
        context.WeatherAstronomyDays.Add(row);
        return row;
    }

    // ── Backfill ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// One backfill request for a (point, feed): the newest unfetched archive month, the newest missing past sun or
    /// moon date, or the oldest retained air-quality run not yet stored. Alerts, sun and moon need
    /// <see cref="WeatherPoint.HistoryEnabled"/>; the one-time air-quality run backfill does not (finding A-N7).
    /// </summary>
    public async Task<FeedAttempt> BackfillAsync(Guid pointId, WeatherFeedKind kind, CancellationToken cancellationToken)
    {
        var configured = await settings.GetAsync(cancellationToken);
        if (configured.Contact is not { } contact || await LoadAsync(pointId, kind, cancellationToken) is not { } state)
        {
            return FeedAttempt.Nothing;
        }

        var now = Now;
        var schedule = state.Schedule;
        if (kind != WeatherFeedKind.AirQuality && !state.Point.HistoryEnabled)
        {
            return FeedAttempt.Nothing;
        }

        if (schedule.NextBackfillAfterUtc is { } next && next > now)
        {
            return FeedAttempt.NotYet;
        }

        var limit = configured.FeedBackfillDailyLimit;
        if (limit <= 0 || (schedule.BackfillBudgetDateUtc == DateOnly.FromDateTime(now) && schedule.BackfillRequestsUsed >= limit))
        {
            return FeedAttempt.Spent;
        }

        var site = state.Site;
        var query = new WeatherSiteQuery(site.Latitude, site.Longitude, site.AltitudeMeters);
        return kind switch
        {
            WeatherFeedKind.Alerts => await BackfillAlertsAsync(state, query, contact, configured, limit, now, cancellationToken),
            WeatherFeedKind.AirQuality => await BackfillAirQualityAsync(state, query, contact, limit, now, cancellationToken),
            _ => await BackfillAstronomyAsync(state, kind, query, contact, limit, now, cancellationToken),
        };
    }

    private async Task<FeedAttempt> BackfillAstronomyAsync(
        PointState state, WeatherFeedKind kind, WeatherSiteQuery query, string contact, int limit, DateTime now, CancellationToken cancellationToken)
    {
        var plan = await planner.AstronomyPlanAsync(state, kind, now, cancellationToken);
        if (plan.Next is not { } date)
        {
            return FeedAttempt.Nothing;
        }

        var claim = await ClaimAsync(state.Schedule, now, limit, cancellationToken);
        if (claim != ClaimResult.Claimed)
        {
            return claim == ClaimResult.BudgetSpent ? FeedAttempt.Spent : new FeedAttempt(FeedAttemptStatus.Lost);
        }

        var (ok, failure, retryAfter) = await FetchAstronomyAsync(state, kind, date, query, contact, cancellationToken);
        now = Now;
        if (!ok)
        {
            return await BackfillFailedAsync(state, failure!.Value, retryAfter, now, needsHistory: true, cancellationToken);
        }

        BackfillSucceeded(state.Schedule);
        return await SavedAsync(state, needsHistory: true,
            new FeedAttempt(FeedAttemptStatus.Ok, Sent: true, Backfill: true, AstronomyDaysStored: 1), cancellationToken);
    }

    private async Task<FeedAttempt> BackfillAlertsAsync(
        PointState state, WeatherSiteQuery query, string contact, WeatherSettings configured, int limit, DateTime now,
        CancellationToken cancellationToken)
    {
        var plan = await planner.ArchivePlanAsync(state, now, cancellationToken);
        if (plan.Next is not { } period)
        {
            return FeedAttempt.Nothing;
        }

        var claim = await ClaimAsync(state.Schedule, now, limit, cancellationToken);
        if (claim != ClaimResult.Claimed)
        {
            return claim == ClaimResult.BudgetSpent ? FeedAttempt.Spent : new FeedAttempt(FeedAttemptStatus.Lost);
        }

        var pointId = state.Point.WeatherPointId;
        var version = state.Site.SiteVersion;
        var fetched = await alerts.FetchArchiveAsync(query, period, configured.AlertsLanguage, contact, ArchiveBudget, cancellationToken);
        now = Now;
        if (fetched.NotYetArchived)
        {
            // Not a failure: the month is simply not archived yet. Nothing is stored for it; the plan skips it until
            // the cached latest month expires.
            return await SavedAsync(state, needsHistory: true, new FeedAttempt(FeedAttemptStatus.Ok, Sent: true, Backfill: true), cancellationToken);
        }

        var month = await context.WeatherAlertArchiveMonths
            .FirstOrDefaultAsync(m => m.WeatherPointId == pointId && m.SiteVersion == version && m.Period == period, cancellationToken);
        if (month is null)
        {
            month = new WeatherAlertArchiveMonth { WeatherPointId = pointId, SiteVersion = version, Period = period };
            context.WeatherAlertArchiveMonths.Add(month);
        }

        if (fetched.Payload is not { } payload)
        {
            var kind = fetched.FailureKind ?? WeatherFetchFailureKind.ProviderError;
            month.ConsecutiveFailures++;
            if (month.ConsecutiveFailures >= ArchiveMonthMaxFailures)
            {
                month.SkipUntilUtc = now + ArchiveMonthSkip;
                month.ConsecutiveFailures = 0;
            }

            return await BackfillFailedAsync(state, kind, fetched.RetryAfter, now, needsHistory: true, cancellationToken);
        }

        LogDropped(pointId, payload.Dropped);
        var stored = await UpsertAlertsAsync(pointId, version, payload.Alerts, configured.AlertsLanguage, WeatherAlertSource.Archive, now, cancellationToken);
        month.FetchedAtUtc = now;
        month.ConsecutiveFailures = 0;
        month.SkipUntilUtc = null;
        BackfillSucceeded(state.Schedule);
        return await SavedAsync(state, needsHistory: true,
            new FeedAttempt(FeedAttemptStatus.Ok, Sent: true, Backfill: true, AlertsStored: stored), cancellationToken);
    }

    /// <summary>
    /// The one-time run backfill of a site version: <c>/reftimes</c> first (cached for an hour), then each retained run
    /// older than the newest, oldest first, after <see cref="WeatherFeedSchedule.BackfillCursorUtc"/>. A run MET no
    /// longer holds (<c>400</c>) is skipped. When none is left the site version is marked done.
    /// </summary>
    private async Task<FeedAttempt> BackfillAirQualityAsync(
        PointState state, WeatherSiteQuery query, string contact, int limit, DateTime now, CancellationToken cancellationToken)
    {
        var schedule = state.Schedule;
        var version = state.Site.SiteVersion;
        if (schedule.BackfillDoneSiteVersion == version)
        {
            return FeedAttempt.Nothing;
        }

        if (provider.Reftimes(now) is not { } reftimes)
        {
            var claim = await ClaimAsync(schedule, now, limit, cancellationToken);
            if (claim != ClaimResult.Claimed)
            {
                return claim == ClaimResult.BudgetSpent ? FeedAttempt.Spent : new FeedAttempt(FeedAttemptStatus.Lost);
            }

            var list = await airQuality.FetchReftimesAsync(contact, Budget, cancellationToken);
            now = Now;
            if (list.Payload is not { } payload)
            {
                return await BackfillFailedAsync(state, list.FailureKind ?? WeatherFetchFailureKind.ProviderError, list.RetryAfter, now, needsHistory: false, cancellationToken);
            }

            provider.SetReftimes(payload.ReferenceTimesUtc, now);
            BackfillSucceeded(schedule);
            return await SavedAsync(state, needsHistory: false, new FeedAttempt(FeedAttemptStatus.Ok, Sent: true, Backfill: true), cancellationToken);
        }

        var next = NextRun(reftimes, schedule.BackfillCursorUtc);
        if (next is not { } reftime)
        {
            schedule.BackfillDoneSiteVersion = version;
            schedule.BackfillCursorUtc = null;
            await IdleSaveAsync(cancellationToken);
            return FeedAttempt.Nothing;
        }

        var claimed = await ClaimAsync(schedule, now, limit, cancellationToken);
        if (claimed != ClaimResult.Claimed)
        {
            return claimed == ClaimResult.BudgetSpent ? FeedAttempt.Spent : new FeedAttempt(FeedAttemptStatus.Lost);
        }

        var fetched = await airQuality.FetchAsync(query, reftime, contact, Budget, cancellationToken);
        now = Now;
        if (fetched.Payload is not { } run)
        {
            var kind = fetched.FailureKind ?? WeatherFetchFailureKind.ProviderError;
            if (kind == WeatherFetchFailureKind.OutsideCoverage)
            {
                schedule.BackfillDoneSiteVersion = version;
                schedule.BackfillCursorUtc = null;
            }
            else if (fetched.BadRequest)
            {
                // The run has aged out since /reftimes was read: skip it.
                schedule.BackfillCursorUtc = reftime;
                return await SavedAsync(state, needsHistory: false, new FeedAttempt(FeedAttemptStatus.Ok, Sent: true, Backfill: true), cancellationToken);
            }

            return await BackfillFailedAsync(state, kind, fetched.RetryAfter, now, needsHistory: false, cancellationToken);
        }

        var stored = await UpsertAirQualityAsync(state.Point.WeatherPointId, version, run, cancellationToken);
        schedule.BackfillCursorUtc = reftime;
        BackfillSucceeded(schedule);
        return await SavedAsync(state, needsHistory: false,
            new FeedAttempt(FeedAttemptStatus.Ok, Sent: true, Backfill: true, AirQualityStepsStored: stored), cancellationToken);
    }

    /// <summary>The oldest retained run after <paramref name="cursor"/> and older than the newest (which the forward fetch stores).</summary>
    internal static DateTime? NextRun(IReadOnlyList<DateTime> reftimes, DateTime? cursor)
    {
        if (reftimes.Count < 2)
        {
            return null;
        }

        var newest = reftimes.Max();
        return reftimes.Where(r => r < newest && (cursor is null || r > cursor)).Order().Select(r => (DateTime?)r).FirstOrDefault();
    }

    private static void BackfillSucceeded(WeatherFeedSchedule schedule)
    {
        schedule.BackfillFailureKind = null;
        schedule.BackfillConsecutiveFailures = 0;
        schedule.NextBackfillAfterUtc = null;
    }

    private async Task<FeedAttempt> BackfillFailedAsync(
        PointState state, WeatherFetchFailureKind kind, TimeSpan? retryAfter, DateTime now, bool needsHistory, CancellationToken cancellationToken)
    {
        var schedule = state.Schedule;
        schedule.BackfillFailureKind = kind;
        schedule.BackfillConsecutiveFailures++;
        schedule.NextBackfillAfterUtc = now + Wait(kind, schedule.BackfillConsecutiveFailures, retryAfter);
        await FencedSaveAsync(state, needsHistory, cancellationToken);
        return new FeedAttempt(FeedAttemptStatus.Failed, Sent: true, Backfill: true, FailureKind: kind, RetryAfter: retryAfter);
    }

    // ── CAP lookups ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The alerts whose CAP references are due for a lookup (findings S8, A-N2): recent (never archive) updates and
    /// cancels, unresolved, ending after now − 30 days, under 3 attempts and past their retry time, of a point with
    /// alerts on and not purging — still-active ones first.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> CapCandidatesAsync(IReadOnlyCollection<Guid> pointIds, int take, CancellationToken cancellationToken)
    {
        if (take <= 0 || pointIds.Count == 0)
        {
            return [];
        }

        var now = Now;
        var horizon = now - CapLookupHorizon;
        return await context.WeatherAlerts.AsNoTracking()
            .Where(a => pointIds.Contains(a.WeatherPointId)
                && a.MessageType != WeatherAlertMessageType.Alert
                && !a.ReferencesResolved
                && a.Source == WeatherAlertSource.Recent
                && a.CapUrl != null
                && a.EndsAtUtc > horizon
                && a.CapAttempts < MaxCapAttempts
                && (a.NextCapAttemptUtc == null || a.NextCapAttemptUtc <= now))
            .OrderByDescending(a => a.EndsAtUtc)
            .ThenBy(a => a.WeatherAlertId)
            .Select(a => a.WeatherAlertId)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    /// <summary>One CAP lookup, claimed on the point's alert schedule so a purge or switch-off discards it.</summary>
    public async Task<FeedAttempt> CapLookupAsync(Guid alertId, CancellationToken cancellationToken)
    {
        var configured = await settings.GetAsync(cancellationToken);
        if (configured.Contact is not { } contact)
        {
            return FeedAttempt.Nothing;
        }

        var alert = await context.WeatherAlerts.FirstOrDefaultAsync(a => a.WeatherAlertId == alertId, cancellationToken);
        if (alert is null || alert.ReferencesResolved || alert.CapUrl is null || alert.CapAttempts >= MaxCapAttempts
            || await LoadAsync(alert.WeatherPointId, WeatherFeedKind.Alerts, cancellationToken) is not { } state)
        {
            return FeedAttempt.Nothing;
        }

        var now = Now;
        if (await ClaimAsync(state.Schedule, now, backfillLimit: null, cancellationToken) != ClaimResult.Claimed)
        {
            return new FeedAttempt(FeedAttemptStatus.Lost);
        }

        var fetched = await alerts.FetchCapAsync(alert.CapUrl, alert.ProviderAlertId, contact, Budget, cancellationToken);
        now = Now;
        if (fetched.Payload is not { } references)
        {
            var kind = fetched.FailureKind ?? WeatherFetchFailureKind.ProviderError;
            alert.CapAttempts++;
            alert.NextCapAttemptUtc = now + WeatherFetchService.Backoff(WeatherFetchFailureKind.ProviderError, alert.CapAttempts, null);
            await FencedSaveAsync(state, needsHistory: false, cancellationToken);
            return new FeedAttempt(FeedAttemptStatus.Failed, Sent: true, FailureKind: kind, RetryAfter: fetched.RetryAfter);
        }

        var existing = await context.WeatherAlertReferences.AsNoTracking()
            .Where(r => r.WeatherAlertId == alertId)
            .Select(r => r.ReferencedProviderAlertId)
            .ToListAsync(cancellationToken);
        foreach (var id in references.ProviderAlertIds.Where(id => id != alert.ProviderAlertId && !existing.Contains(id))
                     .Take(WeatherAlertRules.MaxReferences - existing.Count))
        {
            context.WeatherAlertReferences.Add(new WeatherAlertReference { WeatherAlertId = alertId, ReferencedProviderAlertId = id });
        }

        alert.ReferencesResolved = true;
        alert.CapUrl = null;
        alert.NextCapAttemptUtc = null;
        return await SavedAsync(state, needsHistory: false, new FeedAttempt(FeedAttemptStatus.Ok, Sent: true), cancellationToken);
    }

    // ── Upserts ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Inserts or updates alerts on (point, site version, provider id); nothing is deleted. A row seen in the recent
    /// feed is marked <c>Recent</c>, so it becomes eligible for a CAP lookup; an archive fetch never demotes it.
    /// Returns the number inserted.
    /// </summary>
    private async Task<int> UpsertAlertsAsync(
        Guid pointId, int siteVersion, IReadOnlyList<AlertData> fetched, string language, WeatherAlertSource source, DateTime now,
        CancellationToken cancellationToken)
    {
        if (fetched.Count == 0)
        {
            return 0;
        }

        var ids = fetched.Select(a => a.ProviderAlertId).ToList();
        var existing = await context.WeatherAlerts
            .Where(a => a.WeatherPointId == pointId && a.SiteVersion == siteVersion && ids.Contains(a.ProviderAlertId))
            .ToDictionaryAsync(a => a.ProviderAlertId, StringComparer.Ordinal, cancellationToken);
        var inserted = 0;
        foreach (var data in fetched)
        {
            if (!existing.TryGetValue(data.ProviderAlertId, out var row))
            {
                row = new WeatherAlert
                {
                    WeatherAlertId = Guid.NewGuid(),
                    WeatherPointId = pointId,
                    SiteVersion = siteVersion,
                    ProviderAlertId = data.ProviderAlertId,
                    Event = data.Event,
                    EventName = data.EventName,
                    Title = data.Title,
                    Area = data.Area,
                    Language = language,
                    Source = source,
                    FirstSeenUtc = now,
                    ReferencesResolved = data.MessageType == WeatherAlertMessageType.Alert,
                };
                context.WeatherAlerts.Add(row);
                inserted++;
            }
            else if (source == WeatherAlertSource.Recent)
            {
                row.Source = WeatherAlertSource.Recent;
            }

            row.MessageType = data.MessageType;
            row.Event = data.Event;
            row.EventName = data.EventName;
            row.AwarenessLevel = data.AwarenessLevel;
            row.AwarenessType = data.AwarenessType;
            row.AwarenessTypeName = data.AwarenessTypeName;
            row.Severity = data.Severity;
            row.Certainty = data.Certainty;
            row.GeographicDomain = data.GeographicDomain;
            row.Title = data.Title;
            row.Area = data.Area;
            row.Description = data.Description;
            row.Instruction = data.Instruction;
            row.Consequences = data.Consequences;
            row.MoreInfoUrl = data.MoreInfoUrl;
            row.StartsAtUtc = data.StartsAtUtc;
            row.EndsAtUtc = data.EndsAtUtc;
            row.Language = language;
            row.LastSeenUtc = now;
            if (!row.ReferencesResolved)
            {
                row.CapUrl = data.CapUrl ?? row.CapUrl;
            }
        }

        return inserted;
    }

    /// <summary>
    /// Upserts a run's hours on (point, site version, hour). A stored hour moves only to a run at least as new, of the
    /// same site version (finding A5): a backfilled older run never overwrites a newer forecast. Returns the hours
    /// written.
    /// </summary>
    private async Task<int> UpsertAirQualityAsync(Guid pointId, int siteVersion, AirQualityRun run, CancellationToken cancellationToken)
    {
        if (run.Steps.Count == 0)
        {
            return 0;
        }

        var from = run.Steps.Min(s => s.TimeUtc);
        var to = run.Steps.Max(s => s.TimeUtc);
        var existing = await context.WeatherAirQualitySteps
            .Where(s => s.WeatherPointId == pointId && s.SiteVersion == siteVersion && s.TimeUtc >= from && s.TimeUtc <= to)
            .ToDictionaryAsync(s => s.TimeUtc, cancellationToken);
        var written = 0;
        foreach (var step in run.Steps)
        {
            if (existing.TryGetValue(step.TimeUtc, out var row))
            {
                if (row.ReferenceTimeUtc > run.ReferenceTimeUtc)
                {
                    continue;
                }
            }
            else
            {
                row = new WeatherAirQualityStep { WeatherPointId = pointId, SiteVersion = siteVersion, TimeUtc = step.TimeUtc };
                context.WeatherAirQualitySteps.Add(row);
            }

            row.ReferenceTimeUtc = run.ReferenceTimeUtc;
            row.Aqi = step.Aqi;
            row.AqiNo2 = step.AqiNo2;
            row.AqiPm10 = step.AqiPm10;
            row.AqiPm25 = step.AqiPm25;
            row.AqiO3 = step.AqiO3;
            row.No2 = step.No2;
            row.Pm10 = step.Pm10;
            row.Pm25 = step.Pm25;
            row.O3 = step.O3;
            written++;
        }

        return written;
    }

    // ── Claim and fence ──────────────────────────────────────────────────────────────────────────

    internal sealed record PointState(WeatherPoint Point, WeatherSiteTimeline Timeline, WeatherPointSite Site, WeatherFeedSchedule Schedule);

    /// <summary>
    /// The point, its timeline and its tracked schedule for <paramref name="kind"/>, or null when the point is gone, being
    /// purged or has the feed off. A missing schedule row is created (the point service normally creates it).
    /// </summary>
    internal async Task<PointState?> LoadAsync(Guid pointId, WeatherFeedKind kind, CancellationToken cancellationToken)
    {
        var point = await context.WeatherPoints.AsNoTracking().FirstOrDefaultAsync(p => p.WeatherPointId == pointId, cancellationToken);
        if (point is null || point.PurgeStartedAt is not null || !Enabled(point, kind))
        {
            return null;
        }

        var timeline = await new WeatherFetchServiceTimeline(context).LoadAsync(pointId, cancellationToken);
        var site = timeline.Sites.FirstOrDefault(s => s.SiteVersion == point.CurrentSiteVersion);
        if (site is null)
        {
            return null;
        }

        var schedule = await context.WeatherFeedSchedules
            .FirstOrDefaultAsync(s => s.WeatherPointId == pointId && s.Kind == kind, cancellationToken);
        if (schedule is null)
        {
            schedule = new WeatherFeedSchedule { WeatherPointId = pointId, Kind = kind, Version = Guid.NewGuid() };
            context.WeatherFeedSchedules.Add(schedule);
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                context.ChangeTracker.Clear();
                return null;
            }
        }

        return new PointState(point, timeline, site, schedule);
    }

    private enum ClaimResult
    {
        Claimed,
        Lost,
        BudgetSpent,
    }

    /// <summary>
    /// Rotates the fence and sets a two-minute lease. A backfill claim (<paramref name="backfillLimit"/> set) also
    /// counts the request against today's budget in the same save, resetting it on a new UTC day.
    /// </summary>
    private async Task<ClaimResult> ClaimAsync(WeatherFeedSchedule schedule, DateTime now, int? backfillLimit, CancellationToken cancellationToken)
    {
        if (backfillLimit is { } limit)
        {
            var today = DateOnly.FromDateTime(now);
            if (schedule.BackfillBudgetDateUtc != today)
            {
                schedule.BackfillBudgetDateUtc = today;
                schedule.BackfillRequestsUsed = 0;
            }

            if (schedule.BackfillRequestsUsed >= limit)
            {
                return ClaimResult.BudgetSpent;
            }

            schedule.BackfillRequestsUsed++;
        }

        schedule.LeaseUntilUtc = now.Add(WeatherFetchService.LeaseDuration);
        schedule.Version = Guid.NewGuid();
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return ClaimResult.Claimed;
        }
        catch (DbUpdateConcurrencyException)
        {
            context.ChangeTracker.Clear();
            return ClaimResult.Lost;
        }
    }

    private async Task<FeedAttempt> SavedAsync(PointState state, bool needsHistory, FeedAttempt success, CancellationToken cancellationToken) =>
        await FencedSaveAsync(state, needsHistory, cancellationToken)
            ? success
            : success with { Status = FeedAttemptStatus.Discarded, AlertsStored = 0, AstronomyDaysStored = 0, AirQualityStepsStored = 0 };

    /// <summary>
    /// Saves the staged rows and the schedule under the claimed version after re-reading the point: the feed switch,
    /// the purge fence, the current site and (for window backfill) <see cref="WeatherPoint.HistoryEnabled"/>. Returns
    /// false, with nothing stored, when any changed or the version moved (finding A2).
    /// </summary>
    private async Task<bool> FencedSaveAsync(PointState state, bool needsHistory, CancellationToken cancellationToken)
    {
        var schedule = state.Schedule;
        var fence = await context.WeatherPoints.AsNoTracking()
            .Where(p => p.WeatherPointId == schedule.WeatherPointId)
            .FirstOrDefaultAsync(cancellationToken);
        if (fence is null
            || !Enabled(fence, schedule.Kind)
            || fence.PurgeStartedAt is not null
            || fence.CurrentSiteVersion != state.Site.SiteVersion
            || (needsHistory && !fence.HistoryEnabled))
        {
            Discard(schedule);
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
            Discard(schedule);
            return false;
        }
        catch (DbUpdateException ex) when (DbErrors.IsDuplicateKey(ex))
        {
            Discard(schedule);
            return false;
        }
    }

    /// <summary>A save that moves no fence: only progress markers, so it can never discard another replica's fetch.</summary>
    private async Task IdleSaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            context.ChangeTracker.Clear();
        }
    }

    private void Discard(WeatherFeedSchedule schedule)
    {
        context.ChangeTracker.Clear();
        logger.LogDebug("Weather feed {Kind} fetch for point {WeatherPointId} was fenced off; nothing stored.", schedule.Kind, schedule.WeatherPointId);
    }

    private void LogDropped(Guid pointId, int dropped)
    {
        if (dropped > 0)
        {
            logger.LogWarning("MET returned more than {Max} alerts for point {WeatherPointId}; {Dropped} were dropped.",
                MetAlertsSource.MaxAlertsPerResponse, pointId, dropped);
        }
    }
}

/// <summary>Loads a point's site timeline; the one query <see cref="WeatherFetchService"/> uses too.</summary>
internal readonly struct WeatherFetchServiceTimeline(OdysseyContext context)
{
    public async Task<WeatherSiteTimeline> LoadAsync(Guid pointId, CancellationToken cancellationToken) =>
        new(await context.WeatherPointSites.AsNoTracking()
            .Where(s => s.WeatherPointId == pointId)
            .ToListAsync(cancellationToken));
}
