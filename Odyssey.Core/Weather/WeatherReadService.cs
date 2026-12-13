using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Preferences;
using Odyssey.Dtos.Journal;
using Expr = System.Linq.Expressions.Expression;

namespace Odyssey.Core.Weather;

/// <summary>
/// The weather reads (issue #348 §5 endpoints 1–5, 11–13; keyed on weather points by issue #387): point
/// resolution, site-aware local dates, the per-instant composition and the on-demand gate. Every response names
/// the point used and carries
/// MET's attribution; none ever reaches Frost (§7.14).
/// </summary>
public sealed class WeatherReadService
{
    /// <summary>How far ahead Locationforecast reaches; a window wholly beyond it is <c>OutOfRange</c>.</summary>
    public static readonly TimeSpan Horizon = TimeSpan.FromDays(10);

    internal const int AllDayMaxDays = WeatherRules.AllDayMaxDays;

    private readonly OdysseyContext context;
    private readonly WeatherFetchService fetch;
    private readonly IWeatherSettingsLookup settings;
    private readonly TimeProvider time;
    private readonly WeatherPointResolver resolver;

    public WeatherReadService(OdysseyContext context, WeatherFetchService fetch, IWeatherSettingsLookup settings, TimeProvider? time = null)
    {
        this.context = context;
        this.fetch = fetch;
        this.settings = settings;
        this.time = time ?? TimeProvider.System;
        resolver = new WeatherPointResolver(context, settings, this.time);
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    // ── Resolution (§3; issue #387 §8) ───────────────────────────────────────────────────────────

    /// <summary>The resolution order lives in <see cref="WeatherPointResolver"/>, shared with the batch reads (issue #430 §3.2).</summary>
    public Task<WeatherResolution> ResolveAsync(Guid? explicitId, string userId, CancellationToken cancellationToken) =>
        resolver.ResolveAsync(explicitId, userId, cancellationToken);

    /// <summary>Selectable: the point exists, its forecast is on and it is not being purged.</summary>
    public Task<bool> IsSelectableAsync(Guid pointId, CancellationToken cancellationToken) =>
        resolver.IsSelectableAsync(pointId, cancellationToken);

    // ── Reads ─────────────────────────────────────────────────────────────────────────────────────

    public async Task<WeatherCurrentResponse> CurrentAsync(Guid? pointId, string userId, CancellationToken cancellationToken)
    {
        var resolution = await ResolveAsync(pointId, userId, cancellationToken);
        if (resolution.Point is not { } point)
        {
            return new WeatherCurrentResponse { Status = WeatherStatus.NoPlace };
        }

        var now = Now;
        await OnDemandAsync(resolution, now, cancellationToken);
        var timeline = await TimelineOrNullAsync(point.WeatherPointId, cancellationToken);

        var steps = await EffectiveStepsAsync(point.WeatherPointId, now.AddHours(-12), now.AddHours(1), cancellationToken);
        var step = WeatherComposer.Covering(steps, now) ?? steps.LastOrDefault(s => s.TimeUtc <= now);
        WeatherDaySummary? today = null;
        if (timeline is not null)
        {
            var date = timeline.DateForInstant(now);
            today = (await DaysAsync(point.WeatherPointId, date, date, cancellationToken)).FirstOrDefault();
        }

        var hasData = step is not null || today is not null;
        return new WeatherCurrentResponse
        {
            Point = point,
            ResolvedFrom = resolution.From,
            Status = await StatusAsync(resolution, hasData, cancellationToken),
            Stale = await StaleAsync(resolution, point.WeatherPointId, cancellationToken),
            Step = step is null ? null : ToStep(step),
            Today = today,
        };
    }

    public async Task<WeatherHourlyResponse> HourlyAsync(WeatherHourlyQuery query, string userId, CancellationToken cancellationToken)
    {
        // Model validation already ran on the HTTP path; this re-check is for a caller that skipped it, so the mode
        // rules hold for every caller and neither branch below can meet a missing value.
        if (query.ModeErrors().FirstOrDefault() is { } invalid)
        {
            var member = invalid.MemberNames.FirstOrDefault() ?? nameof(WeatherHourlyQuery.FromUtc);
            throw new DomainValidationException(
                invalid.ErrorMessage ?? "The hourly query is malformed.", null, char.ToLowerInvariant(member[0]) + member[1..]);
        }

        if (query.Date is not null && query.TryGetDate(out var date))
        {
            return await HourlyDayAsync(date, query.WeatherPointId, userId, cancellationToken);
        }

        var from = AsUtc(query.FromUtc!.Value);
        var to = AsUtc(query.ToUtc!.Value);
        var resolution = await ResolveAsync(query.WeatherPointId, userId, cancellationToken);
        if (resolution.Point is not { } point)
        {
            return new WeatherHourlyResponse { Status = WeatherStatus.NoPlace };
        }

        var now = Now;
        if (from > now + Horizon)
        {
            return new WeatherHourlyResponse { Point = point, ResolvedFrom = resolution.From, Status = WeatherStatus.OutOfRange };
        }

        if (to > now)
        {
            await OnDemandAsync(resolution, now, cancellationToken);
        }

        var steps = await EffectiveStepsAsync(point.WeatherPointId, from, to, cancellationToken);
        return new WeatherHourlyResponse
        {
            Point = point,
            ResolvedFrom = resolution.From,
            Status = await StatusAsync(resolution, steps.Count > 0, cancellationToken),
            Stale = await StaleAsync(resolution, point.WeatherPointId, cancellationToken),
            Steps = steps.Select(ToStep).ToList(),
        };
    }

    /// <summary>
    /// The hourly read's day mode (issue #414): the rows of one point-local date. The date is range-checked against
    /// the point's own today BEFORE any date arithmetic, so an extreme date can never overflow the bounds, and before
    /// the on-demand fetch, so at most the ten dates of the window can trigger one. Today starts at the step covering
    /// now. Every row carries its start and end in the point's clock, each with its own instant's offset.
    /// </summary>
    private async Task<WeatherHourlyResponse> HourlyDayAsync(
        DateOnly date, Guid? pointId, string userId, CancellationToken cancellationToken)
    {
        var resolution = await ResolveAsync(pointId, userId, cancellationToken);
        if (resolution.Point is not { } point)
        {
            return new WeatherHourlyResponse { Status = WeatherStatus.NoPlace };
        }

        var unbounded = new WeatherHourlyDay { Date = date };

        // A point always has a site, but nothing in the schema forces it (CurrentSiteVersion carries no key): with no
        // timeline there is no clock to place the day in, and every date answers the same way.
        var timeline = await TimelineOrNullAsync(point.WeatherPointId, cancellationToken);
        if (timeline is null)
        {
            return new WeatherHourlyResponse { Point = point, ResolvedFrom = resolution.From, Status = WeatherStatus.NoData, Day = unbounded };
        }

        var now = Now;
        var localToday = timeline.DateForInstant(now);
        if (date < localToday || date > localToday.AddDays(WeatherRules.DayModeMaxDaysAhead))
        {
            return new WeatherHourlyResponse { Point = point, ResolvedFrom = resolution.From, Status = WeatherStatus.OutOfRange, Day = unbounded };
        }

        var (fromUtc, toUtc) = timeline.DayBoundsUtc(date);
        var isToday = date == localToday;
        var day = new WeatherHourlyDay
        {
            Date = date,
            IsToday = isToday,
            FromUtc = DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc),
            ToUtc = DateTime.SpecifyKind(toUtc, DateTimeKind.Utc),
            LengthHours = (decimal)(toUtc - fromUtc).TotalHours,
        };

        // localToday follows the instant rule and the bounds the date-ownership rule; after a site moves zone the two
        // can disagree, so today's window starts at the later of now and its own midnight, and may be empty.
        var windowStart = isToday && now > fromUtc ? now : fromUtc;
        if (windowStart >= toUtc)
        {
            return new WeatherHourlyResponse { Point = point, ResolvedFrom = resolution.From, Status = WeatherStatus.Ok, Day = day };
        }

        await OnDemandAsync(resolution, now, cancellationToken);

        var effective = await EffectiveStepsAsync(
            point.WeatherPointId, windowStart.AddHours(-WeatherComposer.LongestPeriodHours), toUtc, cancellationToken);
        var rows = WeatherComposer.DayRows(effective, windowStart, toUtc);
        var zone = WeatherSiteTimeline.Zone(timeline.SiteForDate(date));
        return new WeatherHourlyResponse
        {
            Point = point,
            ResolvedFrom = resolution.From,
            Status = await StatusAsync(resolution, rows.Count > 0, cancellationToken),
            Stale = await StaleAsync(resolution, point.WeatherPointId, cancellationToken),
            Day = day,
            Steps = rows.Select(row => ToStep(row) with
            {
                LocalStart = InZone(row.TimeUtc, zone),
                LocalEnd = InZone(row.TimeUtc.AddHours(row.PeriodHours), zone),
            }).ToList(),
        };
    }

    /// <summary>An instant in <paramref name="zone"/>'s clock, with that zone's offset AT the instant.</summary>
    internal static DateTimeOffset InZone(DateTime instantUtc, TimeZoneInfo zone)
    {
        var utc = new DateTimeOffset(DateTime.SpecifyKind(instantUtc, DateTimeKind.Utc));
        return utc.ToOffset(zone.GetUtcOffset(utc));
    }

    public async Task<WeatherDailyResponse> DailyAsync(WeatherDailyQuery query, string userId, CancellationToken cancellationToken)
    {
        var from = query.From!.Value;
        var to = query.To!.Value;
        var resolution = await ResolveAsync(query.WeatherPointId, userId, cancellationToken);
        if (resolution.Point is not { } point)
        {
            return new WeatherDailyResponse { Status = WeatherStatus.NoPlace };
        }

        var now = Now;
        if (from > DateOnly.FromDateTime(now + Horizon))
        {
            return new WeatherDailyResponse { Point = point, ResolvedFrom = resolution.From, Status = WeatherStatus.OutOfRange };
        }

        // Only a range that reaches the point's own today asks MET for a forecast, as hourly and journal
        // reads only fetch for a future instant. Comparing in the point's zone is what lets a history
        // window ending yesterday stay a pure read; the UTC fallback keeps the margin a west-of-UTC place needs.
        var timeline = await TimelineOrNullAsync(point.WeatherPointId, cancellationToken);
        var localToday = timeline?.DateForInstant(now) ?? DateOnly.FromDateTime(now).AddDays(-1);
        if (to >= localToday)
        {
            await OnDemandAsync(resolution, now, cancellationToken);
        }

        var rows = await DayRowsAsync(point.WeatherPointId, from, to, cancellationToken);
        var days = rows.Select(ToSummary).ToList();
        var (dayStations, observationStations) = await DayStationsAsync(point.WeatherPointId, rows, cancellationToken);
        return new WeatherDailyResponse
        {
            Point = point,
            ResolvedFrom = resolution.From,
            Status = await StatusAsync(resolution, days.Count > 0, cancellationToken),
            Stale = await StaleAsync(resolution, point.WeatherPointId, cancellationToken),
            Days = days,
            History = await HistoryBoundsAsync(point.WeatherPointId, cancellationToken),
            ObservedDayStations = dayStations,
            ObservationStations = observationStations,
        };
    }

    /// <summary>
    /// A calendar event's weather (§3 Local dates): a timed event gets the non-overlapping rows that overlap
    /// <c>[Start, End)</c> clamped to 24 h (at least 1 h, issue #430 Goal 8); an all-day one the dates <c>Start … End − 1 day</c>, at most 31. Null when the event
    /// does not exist.
    /// </summary>
    public async Task<CalendarEventWeatherResponse?> CalendarEventAsync(
        Guid eventId, Guid? pointId, string userId, CancellationToken cancellationToken)
    {
        var calendarEvent = await context.CalendarEvents.AsNoTracking()
            .Where(e => e.CalendarEventId == eventId)
            .Select(e => new { e.StartDateTime, e.EndDateTime, e.IsAllDay, e.LocationId })
            .FirstOrDefaultAsync(cancellationToken);
        if (calendarEvent is null)
        {
            return null;
        }

        var now = Now;
        var resolution = await resolver.ResolveForPlaceAsync(
            pointId, userId, calendarEvent.LocationId,
            place => EventKind(calendarEvent.StartDateTime, calendarEvent.EndDateTime, calendarEvent.IsAllDay, place, now),
            cancellationToken);
        if (resolution.Point is not { } point)
        {
            return new CalendarEventWeatherResponse
            {
                Status = resolution.EmptyStatus,
                Place = resolution.Place,
                PlaceMatch = resolution.PlaceMatch,
                MaxDistanceKm = resolution.MaxDistanceKm,
                IsAllDay = calendarEvent.IsAllDay,
            };
        }

        var start = AsUtc(calendarEvent.StartDateTime);
        var end = AsUtc(calendarEvent.EndDateTime);
        if (start > now + Horizon && !await HasAnyDataAsync(point.WeatherPointId, cancellationToken))
        {
            return new CalendarEventWeatherResponse
            {
                Point = point,
                ResolvedFrom = resolution.From,
                Place = resolution.Place,
                PlaceMatch = resolution.PlaceMatch,
                DistanceKm = resolution.DistanceKm,
                Status = WeatherStatus.OutOfRange,
                IsAllDay = calendarEvent.IsAllDay,
            };
        }

        if (end > now)
        {
            await OnDemandAsync(resolution, now, cancellationToken);
        }

        IReadOnlyList<WeatherStep> steps = [];
        IReadOnlyList<WeatherDaySummary> days = [];
        if (calendarEvent.IsAllDay)
        {
            var first = DateOnly.FromDateTime(calendarEvent.StartDateTime);
            var last = DateOnly.FromDateTime(calendarEvent.EndDateTime).AddDays(-1);
            if (last < first)
            {
                last = first;
            }

            if (last.DayNumber - first.DayNumber + 1 > AllDayMaxDays)
            {
                last = first.AddDays(AllDayMaxDays - 1);
            }

            days = await DaysAsync(point.WeatherPointId, first, last, cancellationToken);
        }
        else
        {
            // The same window and overlap rule as the calendar batch (issue #430 Goal 8): a step that straddles the
            // start is included, and a coarser block overlapped by finer steps is dropped.
            var (fromUtc, toUtc) = WeatherEventWeather.Window(start, end);
            var effective = await EffectiveStepsAsync(point.WeatherPointId, WeatherEventWeather.ReadFrom(fromUtc), toUtc, cancellationToken);
            steps = WeatherEventWeather.Rows(effective, fromUtc, toUtc).Select(ToStep).ToList();
        }

        return new CalendarEventWeatherResponse
        {
            Point = point,
            ResolvedFrom = resolution.From,
            Place = resolution.Place,
            PlaceMatch = resolution.PlaceMatch,
            DistanceKm = resolution.DistanceKm,
            Status = await StatusAsync(resolution, steps.Count > 0 || days.Count > 0, cancellationToken),
            Stale = await StaleAsync(resolution, point.WeatherPointId, cancellationToken),
            IsAllDay = calendarEvent.IsAllDay,
            Steps = steps,
            Days = days,
        };
    }

    /// <summary>
    /// A journal entry's day (§3): <c>EntryDate</c> is an instant; the site whose range contains it gives the
    /// zone, and that date's summary is returned. Null when the entry does not exist.
    /// </summary>
    public async Task<JournalEntryWeatherResponse?> JournalEntryAsync(
        Guid entryId, Guid? pointId, string userId, CancellationToken cancellationToken)
    {
        var entry = await context.JournalEntries.AsNoTracking()
            .Where(e => e.JournalEntryId == entryId)
            .Select(e => new { e.EntryDate, e.LocationId })
            .FirstOrDefaultAsync(cancellationToken);
        if (entry is null)
        {
            return null;
        }

        var entryDate = (DateTime?)entry.EntryDate;
        var resolution = await resolver.ResolveForPlaceAsync(
            pointId, userId, entry.LocationId,
            place => NearestWeatherPoint.KindForInstant(AsUtc(entry.EntryDate), place?.TimeZoneId, Now),
            cancellationToken);
        if (resolution.Point is not { } point)
        {
            return new JournalEntryWeatherResponse
            {
                Status = resolution.EmptyStatus,
                Place = resolution.Place,
                PlaceMatch = resolution.PlaceMatch,
                MaxDistanceKm = resolution.MaxDistanceKm,
            };
        }

        var timeline = await TimelineOrNullAsync(point.WeatherPointId, cancellationToken);
        if (timeline is null)
        {
            return new JournalEntryWeatherResponse
            {
                Point = point,
                ResolvedFrom = resolution.From,
                Place = resolution.Place,
                PlaceMatch = resolution.PlaceMatch,
                DistanceKm = resolution.DistanceKm,
                Status = await StatusAsync(resolution, false, cancellationToken),
            };
        }

        var instant = AsUtc(entryDate.Value);
        var date = timeline.DateForInstant(instant);
        var now = Now;
        if (instant > now)
        {
            await OnDemandAsync(resolution, now, cancellationToken);
        }

        var day = (await DaysAsync(point.WeatherPointId, date, date, cancellationToken)).FirstOrDefault();
        return new JournalEntryWeatherResponse
        {
            Point = point,
            ResolvedFrom = resolution.From,
            Place = resolution.Place,
            PlaceMatch = resolution.PlaceMatch,
            DistanceKm = resolution.DistanceKm,
            Status = await StatusAsync(resolution, day is not null, cancellationToken),
            Stale = await StaleAsync(resolution, point.WeatherPointId, cancellationToken),
            Date = date,
            Day = day,
        };
    }

    // ── Picker and preference (endpoints 9, 14) ───────────────────────────────────────────────────

    /// <summary>
    /// The picker (issue #387 §5 endpoint 9): every point not being purged, with its two switches. With
    /// <paramref name="nearLocationId"/> the whole set is sorted by distance from that place FIRST and only then
    /// truncated to <see cref="WeatherRules.OptionsMax"/>, so the nearest point is never cut off; without it, by
    /// name. Null when <paramref name="nearLocationId"/> names no place. No coordinates leave this method.
    /// </summary>
    public async Task<WeatherPointOptions?> OptionsAsync(Guid? nearLocationId, CancellationToken cancellationToken)
    {
        (decimal Latitude, decimal Longitude)? near = null;
        if (nearLocationId is { } pointId)
        {
            var place = await context.Locations.AsNoTracking()
                .Where(l => l.LocationId == pointId)
                .Select(l => new { l.Latitude, l.Longitude })
                .FirstOrDefaultAsync(cancellationToken);
            if (place is null)
            {
                return null;
            }

            if (place is { Latitude: { } lat, Longitude: { } lon })
            {
                near = (lat, lon);
            }
        }

        var live = from point in context.WeatherPoints.AsNoTracking()
                   join site in context.WeatherPointSites.AsNoTracking()
                       on new { point.WeatherPointId, Version = point.CurrentSiteVersion } equals new { site.WeatherPointId, Version = site.SiteVersion }
                   where point.PurgeStartedAt == null
                   select new { point.WeatherPointId, point.Name, point.ForecastEnabled, point.HistoryEnabled, point.AlertsEnabled, point.SunEnabled, point.MoonEnabled, point.AirQualityEnabled, site.Latitude, site.Longitude };

        List<WeatherPointOption> points;
        if (near is { } origin)
        {
            // In memory: a household's points are few, and haversine does not translate.
            points = (await live.ToListAsync(cancellationToken))
                .Select(p => new WeatherPointOption
                {
                    WeatherPointId = p.WeatherPointId,
                    Name = p.Name,
                    ForecastEnabled = p.ForecastEnabled,
                    HistoryEnabled = p.HistoryEnabled,
                    AlertsEnabled = p.AlertsEnabled,
                    SunEnabled = p.SunEnabled,
                    MoonEnabled = p.MoonEnabled,
                    AirQualityEnabled = p.AirQualityEnabled,
                    DistanceKm = WeatherDistance.Km(origin.Latitude, origin.Longitude, p.Latitude, p.Longitude),
                })
                .OrderBy(p => p.DistanceKm).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.WeatherPointId)
                .Take(WeatherRules.OptionsMax)
                .ToList();
        }
        else
        {
            points = await live
                .OrderBy(p => p.Name).ThenBy(p => p.WeatherPointId)
                .Take(WeatherRules.OptionsMax)
                .Select(p => new WeatherPointOption
                {
                    WeatherPointId = p.WeatherPointId,
                    Name = p.Name,
                    ForecastEnabled = p.ForecastEnabled,
                    HistoryEnabled = p.HistoryEnabled,
                    AlertsEnabled = p.AlertsEnabled,
                    SunEnabled = p.SunEnabled,
                    MoonEnabled = p.MoonEnabled,
                    AirQualityEnabled = p.AirQualityEnabled,
                })
                .ToListAsync(cancellationToken);
        }

        await AddHistoryBoundsAsync(points, cancellationToken);
        var household = (await settings.GetAsync(cancellationToken)).HouseholdDefaultPointId;
        return new WeatherPointOptions
        {
            Points = points,
            HouseholdDefaultPointId = household is { } id && await IsSelectableAsync(id, cancellationToken) ? id : null,
        };
    }

    /// <summary>
    /// The options' history bounds (issue #710 §5.2): one grouped <c>MIN/MAX</c> query per store for the returned
    /// points only, after the truncation, plus one site query. Row bounds — site ownership is not applied. An astronomy
    /// row counts up to each point's OWN local today, applied per point inside the query (astronomy rows run ahead),
    /// and an air-quality hour up to now, grouped by (point, site version) so each group reads the ends of the key.
    /// </summary>
    private async Task AddHistoryBoundsAsync(List<WeatherPointOption> points, CancellationToken cancellationToken)
    {
        if (points.Count == 0)
        {
            return;
        }

        var ids = points.Select(p => p.WeatherPointId).ToList();
        var measured = await context.WeatherDays.AsNoTracking()
            .Where(d => ids.Contains(d.WeatherPointId) && d.ObservedFetchedAtUtc != null)
            .GroupBy(d => d.WeatherPointId)
            .Select(g => new { Id = g.Key, From = g.Min(d => d.LocalDate), Through = g.Max(d => d.LocalDate) })
            .ToDictionaryAsync(g => g.Id, cancellationToken);

        var now = Now;
        var timelines = (await context.WeatherPointSites.AsNoTracking()
                .Where(s => ids.Contains(s.WeatherPointId))
                .ToListAsync(cancellationToken))
            .GroupBy(s => s.WeatherPointId)
            .ToDictionary(g => g.Key, g => new WeatherSiteTimeline(g));
        var todays = timelines.ToDictionary(t => t.Key, t => t.Value.DateForInstant(now));

        var astronomy = todays.Count == 0
            ? []
            : await context.WeatherAstronomyDays.AsNoTracking()
                .Where(AstronomyUpToToday(todays))
                .GroupBy(d => d.WeatherPointId)
                .Select(g => new { Id = g.Key, From = g.Min(d => d.LocalDate), Through = g.Max(d => d.LocalDate) })
                .ToDictionaryAsync(g => g.Id, cancellationToken);

        var airQuality = (await context.WeatherAirQualitySteps.AsNoTracking()
                .Where(s => ids.Contains(s.WeatherPointId) && s.TimeUtc <= now)
                .GroupBy(s => new { s.WeatherPointId, s.SiteVersion })
                .Select(g => new { g.Key.WeatherPointId, From = g.Min(s => s.TimeUtc), Through = g.Max(s => s.TimeUtc) })
                .ToListAsync(cancellationToken))
            .Where(g => timelines.ContainsKey(g.WeatherPointId))
            .GroupBy(g => g.WeatherPointId)
            .ToDictionary(
                g => g.Key,
                g => (From: g.Min(x => timelines[g.Key].DateForInstant(x.From)), Through: g.Max(x => timelines[g.Key].DateForInstant(x.Through))));

        foreach (var option in points)
        {
            var id = option.WeatherPointId;
            DateOnly? from = null;
            DateOnly? through = null;
            void Widen(DateOnly first, DateOnly last)
            {
                from = from is { } f && f <= first ? f : first;
                through = through is { } t && t >= last ? t : last;
            }

            if (measured.TryGetValue(id, out var m))
            {
                option.MeasuredFrom = m.From;
                option.MeasuredThrough = m.Through;
                Widen(m.From, m.Through);
            }

            if (astronomy.TryGetValue(id, out var a))
            {
                Widen(a.From, a.Through);
            }

            if (airQuality.TryGetValue(id, out var q))
            {
                Widen(q.From, q.Through);
            }

            option.HistoryFrom = from;
            option.HistoryThrough = through;
        }
    }

    /// <summary>
    /// <c>(fetched sun or moon half) AND ((point = a AND date ≤ todayA) OR (point = b AND date ≤ todayB) …)</c>: each
    /// point's own local today, inside the query, so a forward row never decides a bound.
    /// </summary>
    private static Expression<Func<WeatherAstronomyDay, bool>> AstronomyUpToToday(
        IReadOnlyDictionary<Guid, DateOnly> todays)
    {
        var day = Expr.Parameter(typeof(WeatherAstronomyDay), "d");
        var pointId = Expr.Property(day, nameof(WeatherAstronomyDay.WeatherPointId));
        var localDate = Expr.Property(day, nameof(WeatherAstronomyDay.LocalDate));
        Expr? any = null;
        foreach (var (id, today) in todays)
        {
            var term = Expr.AndAlso(
                Expr.Equal(pointId, Parameter(id)),
                Expr.LessThanOrEqual(localDate, Parameter(today)));
            any = any is null ? term : Expr.OrElse(any, term);
        }

        var none = Expr.Constant(null, typeof(DateTime?));
        var fetched = Expr.OrElse(
            Expr.NotEqual(Expr.Property(day, nameof(WeatherAstronomyDay.SunFetchedAtUtc)), none),
            Expr.NotEqual(Expr.Property(day, nameof(WeatherAstronomyDay.MoonFetchedAtUtc)), none));
        var body = Expr.AndAlso(fetched, any!);
        return Expr.Lambda<Func<WeatherAstronomyDay, bool>>(body, day);
    }

    /// <summary>A value EF sends as a query parameter, not a literal: a closure member, as a captured local would be.</summary>
    private static Expr Parameter<T>(T value) =>
        Expr.Property(
            Expr.Constant(new Box<T>(value)), nameof(Box<T>.Value));

    private sealed record Box<T>(T Value);

    public async Task<WeatherPreferences> PreferencesAsync(string userId, CancellationToken cancellationToken)
    {
        var preferred = await resolver.PreferredPointIdAsync(userId, cancellationToken);
        var household = (await settings.GetAsync(cancellationToken)).HouseholdDefaultPointId;
        return new WeatherPreferences
        {
            DefaultPoint = await SelectableRefAsync(preferred, cancellationToken),
            HouseholdDefaultPoint = await SelectableRefAsync(household, cancellationToken),
        };
    }

    /// <summary>Saves the caller's own preference row. A point that is not selectable is a 400 keyed <c>defaultPointId</c>.</summary>
    public async Task SetPreferenceAsync(string userId, UpdateWeatherPreferences request, CancellationToken cancellationToken)
    {
        if (request.DefaultPointId is { } id && !await IsSelectableAsync(id, cancellationToken))
        {
            throw new DomainValidationException(
                "That weather point has no forecast. Choose one from the list.", code: null, field: "defaultPointId");
        }

        var json = WeatherPointResolver.SerializePreference(request.DefaultPointId);
        await new UserPreferencesService(context, time)
            .UpsertServerOwnedAsync(userId, UserPreferencesService.WeatherKey, json, cancellationToken);
    }

    private async Task<WeatherPointRef?> SelectableRefAsync(Guid? id, CancellationToken cancellationToken)
    {
        if (id is not { } pointId || !await IsSelectableAsync(pointId, cancellationToken))
        {
            return null;
        }

        return await context.WeatherPoints.AsNoTracking().Where(p => p.WeatherPointId == pointId)
            .Select(p => new WeatherPointRef { WeatherPointId = p.WeatherPointId, Name = p.Name })
            .FirstOrDefaultAsync(cancellationToken);
    }

    // ── Shared ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The on-demand gate (§3): an enabled, untracked, selectable point whose shared backoff has expired
    /// gets one synchronous fetch. <see cref="WeatherFetchService"/> applies the backoff and the claim; a
    /// tracked point is the scheduler's alone.
    /// </summary>
    /// <summary>
    /// The kind a calendar event needs (issue #665 §3.3), from the PLACE's zone: history when the event ended before
    /// today there (an all-day event's last date, a timed event's end instant); otherwise forecast — including a
    /// multi-day event that started in the past and has not ended.
    /// </summary>
    internal static WeatherDataKind EventKind(DateTime start, DateTime end, bool isAllDay, WeatherPlace? place, DateTime now)
    {
        if (!isAllDay)
        {
            return NearestWeatherPoint.KindForInstant(AsUtc(end), place?.TimeZoneId, now);
        }

        var first = DateOnly.FromDateTime(start);
        var last = DateOnly.FromDateTime(end).AddDays(-1);
        return NearestWeatherPoint.KindForLastDate(last < first ? first : last, place?.TimeZoneId, now);
    }

    private async Task OnDemandAsync(WeatherResolution resolution, DateTime now, CancellationToken cancellationToken)
    {
        if (resolution is { Selectable: true, Tracked: false, Point: { } point })
        {
            await fetch.FetchForecastAsync(point.WeatherPointId, WeatherFetchMode.OnDemand, cancellationToken);
        }
    }

    private Task<WeatherStatus> StatusAsync(WeatherResolution resolution, bool hasData, CancellationToken cancellationToken) =>
        resolver.StatusAsync(resolution, hasData, cancellationToken);

    private Task<bool> StaleAsync(WeatherResolution resolution, Guid pointId, CancellationToken cancellationToken) =>
        resolver.StaleAsync(resolution, pointId, cancellationToken);

    private async Task<List<WeatherForecastStep>> EffectiveStepsAsync(
        Guid pointId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken) =>
        WeatherComposer.EffectiveSteps(await WeatherComposer
            .EffectiveStepsQuery(context.WeatherForecastSteps.AsNoTracking(), pointId, fromUtc, toUtc)
            .ToListAsync(cancellationToken));

    private async Task<List<WeatherDaySummary>> DaysAsync(
        Guid pointId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        (await DayRowsAsync(pointId, from, to, cancellationToken)).Select(ToSummary).ToList();

    private Task<List<WeatherDay>> DayRowsAsync(Guid pointId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        context.WeatherDays.AsNoTracking()
            .Where(d => d.WeatherPointId == pointId && d.LocalDate >= from && d.LocalDate <= to)
            .OrderBy(d => d.LocalDate)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// The daily read's station attribution (issue #657 §5.2): one entry per measured day, then one per distinct
    /// (station id, site version) those days name, with the catalogue's metadata and the whole-km distance from THAT
    /// site version's position. Two queries — the catalogue rows by id set and the named site versions — and a third,
    /// the point's station rows, only when some station has no described name to show.
    /// </summary>
    private async Task<(List<WeatherObservedDayStations> Days, List<WeatherHistoryStation> Stations)> DayStationsAsync(
        Guid pointId, IReadOnlyList<WeatherDay> rows, CancellationToken cancellationToken)
    {
        var dayStations = rows
            .Where(d => d.ObservedFetchedAtUtc is not null && d.ObservedSiteVersion is not null)
            .Select(d => new WeatherObservedDayStations
            {
                Date = d.LocalDate,
                SiteVersion = d.ObservedSiteVersion!.Value,
                TemperatureStationId = d.ObservedTemperatureStationId,
                PrecipitationStationId = d.ObservedPrecipitationStationId,
                WindStationId = d.ObservedWindStationId,
                CloudStationId = d.ObservedCloudStationId,
            })
            .ToList();
        var pairs = dayStations
            .SelectMany(d => new[] { d.TemperatureStationId, d.PrecipitationStationId, d.WindStationId, d.CloudStationId }
                .OfType<string>().Select(id => (StationId: id, d.SiteVersion)))
            .Distinct()
            .OrderBy(p => p.StationId, StringComparer.Ordinal).ThenBy(p => p.SiteVersion)
            .ToList();
        if (pairs.Count == 0)
        {
            return (dayStations, []);
        }

        var ids = pairs.Select(p => p.StationId).Distinct().ToList();
        var versions = pairs.Select(p => p.SiteVersion).Distinct().ToList();
        var catalogue = await context.WeatherObservationStations.AsNoTracking()
            .Where(c => ids.Contains(c.StationId))
            .ToDictionaryAsync(c => c.StationId, StringComparer.Ordinal, cancellationToken);
        var sites = await context.WeatherPointSites.AsNoTracking()
            .Where(s => s.WeatherPointId == pointId && versions.Contains(s.SiteVersion))
            .ToDictionaryAsync(s => s.SiteVersion, cancellationToken);
        WeatherObservationStation? Described(string id) =>
            catalogue.TryGetValue(id, out var row) && row.FetchedAtUtc is not null ? row : null;

        // The name falls back to the point's station row only when that row names the same station.
        var pointNames = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ids.Any(id => Described(id)?.Name is null))
        {
            foreach (var row in await context.WeatherStations.AsNoTracking()
                         .Where(st => st.WeatherPointId == pointId && st.StationId != null && st.Name != null)
                         .ToListAsync(cancellationToken))
            {
                pointNames.TryAdd(row.StationId!, row.Name!);
            }
        }

        var stations = pairs.Select(p =>
        {
            var described = Described(p.StationId);
            var site = sites.GetValueOrDefault(p.SiteVersion);
            var name = described?.Name ?? pointNames.GetValueOrDefault(p.StationId);
            return new WeatherHistoryStation
            {
                StationId = p.StationId,
                SiteVersion = p.SiteVersion,
                Name = name is null ? null : WeatherStationGroups.DisplayName(name),
                Municipality = described?.Municipality is { } municipality ? WeatherStationGroups.DisplayName(municipality) : null,
                Latitude = described?.Latitude,
                Longitude = described?.Longitude,
                AltitudeMeters = described?.AltitudeMeters,
                DistanceKm = site is null ? null : WeatherDistance.KmOrNull(site.Latitude, site.Longitude, described?.Latitude, described?.Longitude),
            };
        }).ToList();
        return (dayStations, stations);
    }

    private Task<WeatherHistoryBounds> HistoryBoundsAsync(Guid pointId, CancellationToken cancellationToken) =>
        new WeatherHistoryBoundsReader(context, fetch).ReadAsync(pointId, cancellationToken);

    private Task<bool> HasAnyDataAsync(Guid pointId, CancellationToken cancellationToken) =>
        context.WeatherDays.AsNoTracking().AnyAsync(d => d.WeatherPointId == pointId, cancellationToken);

    private async Task<WeatherSiteTimeline?> TimelineOrNullAsync(Guid pointId, CancellationToken cancellationToken)
    {
        var sites = await context.WeatherPointSites.AsNoTracking()
            .Where(s => s.WeatherPointId == pointId).ToListAsync(cancellationToken);
        return sites.Count == 0 ? null : new WeatherSiteTimeline(sites);
    }

    internal static WeatherStep ToStep(WeatherForecastStep step) => new()
    {
        TimeUtc = DateTime.SpecifyKind(step.TimeUtc, DateTimeKind.Utc),
        PeriodHours = step.PeriodHours,
        IssuedAtUtc = DateTime.SpecifyKind(step.RunProviderUpdatedAt, DateTimeKind.Utc),
        SymbolCode = step.SymbolCode,
        AirTemperatureC = step.AirTemperatureC,
        PrecipitationMm = step.PrecipitationMm,
        PrecipitationProbabilityPct = step.PrecipitationProbabilityPct,
        WindSpeedMps = step.WindSpeedMps,
        WindGustMps = step.WindGustMps,
        WindFromDirectionDeg = step.WindFromDirectionDeg,
        RelativeHumidityPct = step.RelativeHumidityPct,
        CloudAreaFractionPct = step.CloudAreaFractionPct,
        AirPressureHpa = step.AirPressureHpa,
        UvIndexClearSky = step.UvIndexClearSky,
        TempMinC = step.TempMinC,
        TempMaxC = step.TempMaxC,
    };

    internal static WeatherDaySummary ToSummary(WeatherDay day) => new()
    {
        Date = day.LocalDate,
        Forecast = day.ForecastCoverageHours is { } coverage
            ? new WeatherDayForecast
            {
                SymbolCode = day.ForecastSymbolCode,
                MinTempC = day.ForecastMinTempC,
                MaxTempC = day.ForecastMaxTempC,
                PrecipitationMm = day.ForecastPrecipitationMm,
                MeanWindSpeedMps = day.ForecastMeanWindSpeedMps,
                MaxWindGustMps = day.ForecastMaxWindGustMps,
                WindFromDirectionDeg = day.ForecastWindFromDirectionDeg,
                MeanRelativeHumidityPct = day.ForecastMeanRelativeHumidityPct,
                MeanAirPressureHpa = day.ForecastMeanAirPressureHpa,
                MaxUvIndexClearSky = day.ForecastMaxUvIndexClearSky,
                CoverageHours = coverage,
                IssuedAtUtc = day.ForecastIssuedAtUtc is { } issued ? DateTime.SpecifyKind(issued, DateTimeKind.Utc) : null,
            }
            : null,
        Observed = day.ObservedFetchedAtUtc is { } fetched
            ? new WeatherDayObserved
            {
                MinTempC = day.ObservedMinTempC,
                MaxTempC = day.ObservedMaxTempC,
                MeanTempC = day.ObservedMeanTempC,
                PrecipitationMm = day.ObservedPrecipitationMm,
                MeanWindSpeedMps = day.ObservedMeanWindSpeedMps,
                MaxWindGustMps = day.ObservedMaxWindGustMps,
                MeanCloudCoverPct = day.ObservedMeanCloudCoverPct,
                FetchedAtUtc = DateTime.SpecifyKind(fetched, DateTimeKind.Utc),
            }
            : null,
    };

    internal static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
