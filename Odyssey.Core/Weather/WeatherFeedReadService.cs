using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>
/// The three feed reads (issue #696 §5): alerts, astronomy and air quality. They never fetch. Each resolves its point
/// like the dashboard reads (explicit id, then preference, then household default), and an explicit id is used whatever
/// <c>ForecastEnabled</c> says. The envelope's status follows one precedence: <c>NoPlace</c>, <c>PointUnavailable</c>,
/// then stored data wins, then <c>NotConfigured</c>, <c>FeedDisabled</c>, <c>OutsideCoverage</c>, <c>NoData</c>.
/// </summary>
public sealed class WeatherFeedReadService
{
    private readonly OdysseyContext context;
    private readonly WeatherPointResolver resolver;
    private readonly IWeatherSettingsLookup settings;
    private readonly TimeProvider time;

    public WeatherFeedReadService(OdysseyContext context, IWeatherSettingsLookup settings, TimeProvider? time = null)
    {
        this.context = context;
        this.settings = settings;
        this.time = time ?? TimeProvider.System;
        resolver = new WeatherPointResolver(context, settings, this.time);
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    // ── Alerts ───────────────────────────────────────────────────────────────────────────────────

    public async Task<WeatherAlertsResponse> AlertsAsync(WeatherAlertsQuery query, string userId, CancellationToken cancellationToken)
    {
        var response = new WeatherAlertsResponse();
        if (await ResolveAsync(response, query.WeatherPointId, userId, cancellationToken) is not { } resolved)
        {
            return response;
        }

        var (point, timeline, configured) = resolved;
        var schedule = await ScheduleAsync(point.WeatherPointId, WeatherFeedKind.Alerts, cancellationToken);
        var now = Now;
        bool hasData;
        if (query.From is { } from && query.To is { } to)
        {
            var fromUtc = timeline.DayBoundsUtc(from).FromUtc;
            var toUtc = timeline.DayBoundsUtc(to).ToUtc;
            var rows = await AlertsOfPointAsync(point.WeatherPointId, a => a.StartsAtUtc < toUtc && a.EndsAtUtc > fromUtc, cancellationToken);
            var superseded = await SupersededAsync(point.WeatherPointId, cancellationToken);
            var ordered = Collapse(Newest(rows))
                .OrderByDescending(a => a.StartsAtUtc)
                .ThenByDescending(a => a.ProviderAlertId, StringComparer.Ordinal)
                .ToList();
            response.Truncated = ordered.Count > WeatherRules.AlertRangeMaxResults;
            response.Alerts = ordered.Take(WeatherRules.AlertRangeMaxResults)
                .Select(a => ToDto(a, superseded, point.CurrentSiteVersion, timeline, now))
                .ToList();
            (response.CoveredFrom, response.CoveredTo) = await CoveredAsync(point, schedule, timeline, from, to, now, cancellationToken);
            hasData = response.Alerts.Count > 0 || response.CoveredFrom is not null;
        }
        else
        {
            var horizon = now.AddHours(WeatherAlertRules.UpcomingWindowHours);
            var rows = await AlertsOfPointAsync(
                point.WeatherPointId, a => a.EndsAtUtc > now && a.StartsAtUtc <= horizon, cancellationToken);
            var superseded = await SupersededAsync(point.WeatherPointId, cancellationToken);
            var current = Collapse(Newest(rows))
                .Select(a => ToDto(a, superseded, point.CurrentSiteVersion, timeline, now))
                .Where(a => a.IsActive || a.IsUpcoming)
                .ToList();
            response.Alerts = current.Where(a => a.IsActive)
                .OrderByDescending(a => a.AwarenessLevel).ThenBy(a => a.StartsAt).ThenBy(a => a.ProviderAlertId, StringComparer.Ordinal)
                .Concat(current.Where(a => a.IsUpcoming)
                    .OrderBy(a => a.StartsAt).ThenByDescending(a => a.AwarenessLevel).ThenBy(a => a.ProviderAlertId, StringComparer.Ordinal))
                .ToList();
            // An Ok with [] means "no warnings", so the current read has data once one forward fetch succeeded.
            hasData = response.Alerts.Count > 0 || schedule?.LastSuccessUtc is not null;
        }

        Envelope(response, point, configured, WeatherFeedKind.Alerts, schedule, hasData,
            TimeSpan.FromMinutes(configured.AlertsRefreshIntervalMinutes), now);
        return response;
    }

    private Task<List<WeatherAlert>> AlertsOfPointAsync(
        Guid pointId, System.Linq.Expressions.Expression<Func<WeatherAlert, bool>> filter, CancellationToken cancellationToken) =>
        context.WeatherAlerts.AsNoTracking()
            .Where(a => a.WeatherPointId == pointId)
            .Where(filter)
            .ToListAsync(cancellationToken);

    /// <summary>Every <c>ProviderAlertId</c> another alert of the point references, under any site version.</summary>
    private async Task<HashSet<string>> SupersededAsync(Guid pointId, CancellationToken cancellationToken) =>
        (await context.WeatherAlertReferences.AsNoTracking()
            .Where(r => context.WeatherAlerts.Any(a => a.WeatherAlertId == r.WeatherAlertId && a.WeatherPointId == pointId))
            .Select(r => r.ReferencedProviderAlertId)
            .Distinct()
            .ToListAsync(cancellationToken))
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>One row per <c>ProviderAlertId</c>: the one with the newest <c>LastSeenUtc</c>, across site versions.</summary>
    internal static IEnumerable<WeatherAlert> Newest(IEnumerable<WeatherAlert> rows) =>
        rows.GroupBy(a => a.ProviderAlertId, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(a => a.LastSeenUtc).ThenByDescending(a => a.SiteVersion).First());

    /// <summary>
    /// The fallback while references are unresolved (issue #696 §4): among alerts with identical (<c>Event</c>,
    /// <c>AwarenessType</c>, <c>Area</c>, <c>StartsAtUtc</c>, <c>EndsAtUtc</c>) that include an unresolved
    /// <c>Update</c> or <c>Cancel</c>, only the highest <c>ProviderAlertId</c> (ordinal) shows: MET's ids embed the issue
    /// time, so that is the newest message.
    /// </summary>
    internal static IEnumerable<WeatherAlert> Collapse(IEnumerable<WeatherAlert> rows) =>
        rows.GroupBy(a => (a.Event, a.AwarenessType, a.Area, a.StartsAtUtc, a.EndsAtUtc))
            .SelectMany(g => g.Any(a => !a.ReferencesResolved && a.MessageType != WeatherAlertMessageType.Alert)
                ? [g.MaxBy(a => a.ProviderAlertId, StringComparer.Ordinal)!]
                : g.AsEnumerable());

    private static WeatherAlertDto ToDto(
        WeatherAlert alert, IReadOnlySet<string> superseded, int currentSite, WeatherSiteTimeline timeline, DateTime now)
    {
        var isSuperseded = superseded.Contains(alert.ProviderAlertId);
        var onCurrentSite = alert.SiteVersion == currentSite;
        return new WeatherAlertDto
        {
            ProviderAlertId = alert.ProviderAlertId,
            MessageType = alert.MessageType,
            IsActive = WeatherAlertRules.IsActive(
                alert.MessageType, isSuperseded, alert.AwarenessLevel, alert.StartsAtUtc, alert.EndsAtUtc, onCurrentSite, now),
            IsUpcoming = WeatherAlertRules.IsUpcoming(
                alert.MessageType, isSuperseded, alert.AwarenessLevel, alert.StartsAtUtc, alert.EndsAtUtc, onCurrentSite, now),
            HasEnded = WeatherAlertRules.HasEnded(alert.EndsAtUtc, now),
            IsSuperseded = isSuperseded,
            Event = alert.Event,
            EventName = alert.EventName,
            AwarenessLevel = alert.AwarenessLevel,
            AwarenessColour = WeatherAlertRules.Colour(alert.AwarenessLevel),
            AwarenessType = alert.AwarenessType,
            AwarenessTypeName = alert.AwarenessTypeName,
            Severity = alert.Severity,
            Certainty = alert.Certainty,
            GeographicDomain = alert.GeographicDomain,
            Title = alert.Title,
            Area = alert.Area,
            Description = alert.Description,
            Instruction = alert.Instruction,
            Consequences = alert.Consequences,
            MoreInfoUrl = alert.MoreInfoUrl,
            Language = alert.Language,
            StartsAt = Local(alert.StartsAtUtc, timeline),
            EndsAt = Local(alert.EndsAtUtc, timeline),
        };
    }

    /// <summary>
    /// The part of [<paramref name="from"/>, <paramref name="to"/>] the stored fetches cover: from the earliest fetched
    /// archive month (any site) or, without one, the first forward fetch's date, to today once a forward fetch
    /// succeeded, else the end of the newest fetched archive month. Null when nothing overlaps.
    /// </summary>
    private async Task<(DateOnly?, DateOnly?)> CoveredAsync(
        WeatherPoint point, WeatherFeedSchedule? schedule, WeatherSiteTimeline timeline, DateOnly from, DateOnly to, DateTime now,
        CancellationToken cancellationToken)
    {
        var months = await context.WeatherAlertArchiveMonths.AsNoTracking()
            .Where(m => m.WeatherPointId == point.WeatherPointId && m.FetchedAtUtc != null)
            .GroupBy(m => 1)
            .Select(g => new { First = g.Min(m => m.Period), Last = g.Max(m => m.Period) })
            .FirstOrDefaultAsync(cancellationToken);
        DateOnly? start = months?.First;
        DateOnly? end = months?.Last.AddMonths(1).AddDays(-1);
        if (schedule?.LastSuccessUtc is not null)
        {
            var firstRecent = await context.WeatherAlerts.AsNoTracking()
                .Where(a => a.WeatherPointId == point.WeatherPointId && a.Source == WeatherAlertSource.Recent)
                .MinAsync(a => (DateTime?)a.FirstSeenUtc, cancellationToken);
            var forwardStart = timeline.DateForInstant(firstRecent ?? schedule.LastSuccessUtc.Value);
            start = start is { } s && s < forwardStart ? s : forwardStart;
            end = timeline.DateForInstant(now);
        }

        if (start is not { } coveredFrom || end is not { } coveredTo)
        {
            return (null, null);
        }

        coveredFrom = coveredFrom < from ? from : coveredFrom;
        coveredTo = coveredTo > to ? to : coveredTo;
        return coveredFrom > coveredTo ? (null, null) : (coveredFrom, coveredTo);
    }

    // ── Astronomy ────────────────────────────────────────────────────────────────────────────────

    public async Task<WeatherAstronomyResponse> AstronomyAsync(WeatherAstronomyQuery query, string userId, CancellationToken cancellationToken)
    {
        var response = new WeatherAstronomyResponse();
        if (await ResolveAsync(response, query.WeatherPointId, userId, cancellationToken) is not { } resolved)
        {
            response.SunStatus = response.Status;
            response.MoonStatus = response.Status;
            return response;
        }

        var (point, timeline, configured) = resolved;
        var now = Now;
        var today = timeline.DateForInstant(now);
        var from = query.From ?? today;
        var to = query.To ?? from.AddDays(WeatherRules.AstronomyDefaultDays - 1);
        var last = today.AddDays(WeatherRules.AstronomyForwardDays);
        if (from > last || to > last)
        {
            throw new DomainValidationException(
                $"Sun and moon data reach {last:yyyy-MM-dd} at the latest.", code: null, field: query.To is not null && to > last ? "to" : "from");
        }

        if (to < from)
        {
            throw new DomainValidationException("to must not be before from.", code: null, field: "to");
        }

        if (to.DayNumber - from.DayNumber + 1 > WeatherRules.FeedRangeMaxDays)
        {
            throw new DomainValidationException(WeatherRules.FeedRangeTooLong(WeatherRules.FeedRangeMaxDays), code: null, field: "to");
        }

        var rows = await context.WeatherAstronomyDays.AsNoTracking()
            .Where(d => d.WeatherPointId == point.WeatherPointId && d.LocalDate >= from && d.LocalDate <= to)
            .OrderBy(d => d.LocalDate)
            .ToListAsync(cancellationToken);
        var days = new List<WeatherAstronomyDayDto>(rows.Count);
        foreach (var row in rows)
        {
            var owner = timeline.SiteForDate(row.LocalDate);
            var sun = row.SunFetchedAtUtc is not null && row.SunSiteVersion == owner.SiteVersion ? Sun(row, timeline) : null;
            var moon = row.MoonFetchedAtUtc is not null && row.MoonSiteVersion == owner.SiteVersion ? Moon(row, timeline) : null;
            if (sun is not null || moon is not null)
            {
                days.Add(new WeatherAstronomyDayDto { Date = row.LocalDate, Sun = sun, Moon = moon });
            }
        }

        response.Days = days;
        var sunSchedule = await ScheduleAsync(point.WeatherPointId, WeatherFeedKind.Sun, cancellationToken);
        var moonSchedule = await ScheduleAsync(point.WeatherPointId, WeatherFeedKind.Moon, cancellationToken);
        response.SunStatus = FeedStatus(configured, point.SunEnabled, sunSchedule, days.Any(d => d.Sun is not null));
        response.MoonStatus = FeedStatus(configured, point.MoonEnabled, moonSchedule, days.Any(d => d.Moon is not null));

        // The envelope speaks for both halves: either switch on, the later success, and data in either half is Ok.
        response.FeedEnabled = point.SunEnabled || point.MoonEnabled;
        response.Status = FeedStatus(configured, response.FeedEnabled, null, days.Count > 0);
        response.LastSuccessUtc = Utc(Max(sunSchedule?.LastSuccessUtc, moonSchedule?.LastSuccessUtc));
        return response;
    }

    private static WeatherSunDto Sun(WeatherAstronomyDay day, WeatherSiteTimeline timeline)
    {
        var state = SunRules.State(day.SunriseUtc, day.SunsetUtc, day.SolarNoonElevationDeg, day.SolarMidnightElevationDeg);
        var (start, end) = timeline.DayBoundsUtc(day.LocalDate);
        return new WeatherSunDto
        {
            State = state,
            Sunrise = LocalOrNull(day.SunriseUtc, timeline),
            Sunset = LocalOrNull(day.SunsetUtc, timeline),
            SolarNoon = LocalOrNull(day.SolarNoonUtc, timeline),
            SolarNoonElevationDeg = day.SolarNoonElevationDeg,
            DayLengthMinutes = SunRules.DayLengthMinutes(state, day.SunriseUtc, day.SunsetUtc, start, end),
        };
    }

    private static WeatherMoonDto Moon(WeatherAstronomyDay day, WeatherSiteTimeline timeline) => new()
    {
        Moonrise = LocalOrNull(day.MoonriseUtc, timeline),
        Moonset = LocalOrNull(day.MoonsetUtc, timeline),
        HighMoon = LocalOrNull(day.HighMoonUtc, timeline),
        PhaseDeg = day.MoonPhaseDeg,
        Phase = day.MoonPhaseDeg is { } phase ? MoonPhaseRules.Phase(phase) : null,
        IlluminationPct = day.MoonPhaseDeg is { } deg ? MoonPhaseRules.IlluminationPct(deg) : null,
    };

    // ── Air quality ──────────────────────────────────────────────────────────────────────────────

    public async Task<WeatherAirQualityResponse> AirQualityAsync(WeatherAirQualityQuery query, string userId, CancellationToken cancellationToken)
    {
        var response = new WeatherAirQualityResponse();
        if (await ResolveAsync(response, query.WeatherPointId, userId, cancellationToken) is not { } resolved)
        {
            return response;
        }

        var (point, timeline, configured) = resolved;
        var now = Now;
        var fromUtc = query.FromUtc is { } f ? f.ToUniversalTime() : new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);
        var toUtc = query.ToUtc is { } t ? t.ToUniversalTime() : fromUtc.AddHours(WeatherRules.AirQualityDefaultHours);
        if (toUtc <= fromUtc)
        {
            throw new DomainValidationException("toUtc must be after fromUtc.", code: null, field: "toUtc");
        }

        var rows = await context.WeatherAirQualitySteps.AsNoTracking()
            .Where(s => s.WeatherPointId == point.WeatherPointId && s.TimeUtc >= fromUtc && s.TimeUtc < toUtc)
            .OrderBy(s => s.TimeUtc)
            .ToListAsync(cancellationToken);
        response.Steps = rows
            .Where(s => timeline.SiteForInstant(s.TimeUtc).SiteVersion == s.SiteVersion)
            .Select(s => new WeatherAirQualityStepDto
            {
                TimeUtc = DateTime.SpecifyKind(s.TimeUtc, DateTimeKind.Utc),
                ReferenceTimeUtc = DateTime.SpecifyKind(s.ReferenceTimeUtc, DateTimeKind.Utc),
                Aqi = s.Aqi,
                Band = s.Aqi is { } aqi ? AirQualityBands.Band(aqi) : null,
                DominantPollutant = AirQualityBands.Dominant(s.AqiNo2, s.AqiPm10, s.AqiPm25, s.AqiO3),
                AqiNo2 = s.AqiNo2,
                AqiPm10 = s.AqiPm10,
                AqiPm25 = s.AqiPm25,
                AqiO3 = s.AqiO3,
                No2 = s.No2,
                Pm10 = s.Pm10,
                Pm25 = s.Pm25,
                O3 = s.O3,
            })
            .ToList();

        var schedule = await ScheduleAsync(point.WeatherPointId, WeatherFeedKind.AirQuality, cancellationToken);
        response.AreaName = schedule?.AreaName;
        Envelope(response, point, configured, WeatherFeedKind.AirQuality, schedule, response.Steps.Count > 0,
            TimeSpan.FromMinutes(configured.AirQualityRefreshIntervalMinutes), now);
        return response;
    }

    // ── Shared ───────────────────────────────────────────────────────────────────────────────────

    private sealed record Resolved(WeatherPoint Point, WeatherSiteTimeline Timeline, WeatherSettings Configured);

    /// <summary>
    /// Resolves the point and fills the envelope's point fields; null (with <c>NoPlace</c> or <c>PointUnavailable</c>
    /// set) when there is no data to read. An explicit id with no row is a <c>404</c>.
    /// </summary>
    private async Task<Resolved?> ResolveAsync(WeatherFeedResponse response, Guid? explicitId, string userId, CancellationToken cancellationToken)
    {
        var resolution = await resolver.ResolveAsync(explicitId, userId, cancellationToken);
        if (resolution.Point is not { } pointRef)
        {
            response.Status = WeatherFeedStatus.NoPlace;
            return null;
        }

        response.Point = pointRef;
        response.ResolvedFrom = resolution.From;
        var point = await context.WeatherPoints.AsNoTracking().FirstOrDefaultAsync(p => p.WeatherPointId == pointRef.WeatherPointId, cancellationToken);
        if (point is null || point.PurgeStartedAt is not null)
        {
            response.Status = WeatherFeedStatus.PointUnavailable;
            return null;
        }

        var timeline = await new WeatherFetchServiceTimeline(context).LoadAsync(point.WeatherPointId, cancellationToken);
        if (timeline.Sites.Count == 0)
        {
            response.Status = WeatherFeedStatus.PointUnavailable;
            return null;
        }

        response.TimeZoneId = timeline.Sites.FirstOrDefault(s => s.SiteVersion == point.CurrentSiteVersion)?.TimeZoneId ?? timeline.Current.TimeZoneId;
        return new Resolved(point, timeline, await settings.GetAsync(cancellationToken));
    }

    private Task<WeatherFeedSchedule?> ScheduleAsync(Guid pointId, WeatherFeedKind kind, CancellationToken cancellationToken) =>
        context.WeatherFeedSchedules.AsNoTracking().FirstOrDefaultAsync(s => s.WeatherPointId == pointId && s.Kind == kind, cancellationToken);

    /// <summary>The status rule (issue #696 §5): stored data wins; then not configured, switched off, outside coverage, no data.</summary>
    internal static WeatherFeedStatus FeedStatus(WeatherSettings configured, bool enabled, WeatherFeedSchedule? schedule, bool hasData)
    {
        if (hasData)
        {
            return WeatherFeedStatus.Ok;
        }

        if (!configured.IsConfigured)
        {
            return WeatherFeedStatus.NotConfigured;
        }

        if (!enabled)
        {
            return WeatherFeedStatus.FeedDisabled;
        }

        return schedule?.FailureKind == WeatherFetchFailureKind.OutsideCoverage ? WeatherFeedStatus.OutsideCoverage : WeatherFeedStatus.NoData;
    }

    private static void Envelope(
        WeatherFeedResponse response, WeatherPoint point, WeatherSettings configured, WeatherFeedKind kind,
        WeatherFeedSchedule? schedule, bool hasData, TimeSpan interval, DateTime now)
    {
        var enabled = WeatherFeedFetchService.Enabled(point, kind);
        response.FeedEnabled = enabled;
        response.Status = FeedStatus(configured, enabled, schedule, hasData);
        response.LastSuccessUtc = Utc(schedule?.LastSuccessUtc);
        response.Stale = enabled && schedule?.LastSuccessUtc is { } last && now - last > interval * 2;
    }

    private static DateTimeOffset Local(DateTime utc, WeatherSiteTimeline timeline)
    {
        var instant = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        var zone = WeatherSiteTimeline.Zone(timeline.SiteForInstant(instant));
        return new DateTimeOffset(instant).ToOffset(zone.GetUtcOffset(instant));
    }

    private static DateTimeOffset? LocalOrNull(DateTime? utc, WeatherSiteTimeline timeline) => utc is { } u ? Local(u, timeline) : null;

    private static DateTime? Max(DateTime? a, DateTime? b) => a is null ? b : b is null ? a : a > b ? a : b;

    private static DateTime? Utc(DateTime? value) => value is { } v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null;
}
