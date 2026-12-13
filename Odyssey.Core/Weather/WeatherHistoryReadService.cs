using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Journal;
using M = Odyssey.Dtos.Journal.WeatherHistoryMeasures;

namespace Odyssey.Core.Weather;

/// <summary>
/// <c>GET /api/weather/history</c> (issue #710): one weather point's stored history — measured days, sun and moon,
/// and air quality — folded into day, week, month or year periods. A pure read: it never fetches, so it cannot spend
/// the Frost or MET budget, and it answers for any resolved point whatever its switches.
/// <para>
/// Exactly one value query per store, each a narrow projection streamed in time order and folded as it passes
/// (<see cref="WeatherHistoryFold"/>), so the work follows the stored rows and nothing is held or iterated over the
/// requested span. The range is deliberately uncapped (§7.9).
/// </para>
/// <para>
/// <see cref="WeatherHistoryResolution.Hour"/> reads the air-quality store alone — the only one that holds hours — and
/// answers each owned stored hour as its own period, unfolded; the observed and astronomy stores are not queried.
/// </para>
/// </summary>
public sealed class WeatherHistoryReadService
{
    private static readonly int MaxDay = DateOnly.MaxValue.DayNumber;

    private readonly OdysseyContext context;
    private readonly WeatherFetchService fetch;
    private readonly TimeProvider time;
    private readonly WeatherPointResolver resolver;

    public WeatherHistoryReadService(OdysseyContext context, WeatherFetchService fetch, IWeatherSettingsLookup settings, TimeProvider? time = null)
    {
        this.context = context;
        this.fetch = fetch;
        this.time = time ?? TimeProvider.System;
        resolver = new WeatherPointResolver(context, settings, this.time);
    }

    public async Task<WeatherHistoryResponse> HistoryAsync(WeatherHistoryQuery query, string userId, CancellationToken cancellationToken)
    {
        // Model validation already ran on the HTTP path; this re-check is for a caller that skipped it.
        if (query.From is not { } from)
        {
            throw new DomainValidationException("from is required.", code: null, field: "from");
        }

        if (query.To is not { } to)
        {
            throw new DomainValidationException("to is required.", code: null, field: "to");
        }

        if (to < from)
        {
            throw new DomainValidationException("to must not be before from.", code: null, field: "to");
        }

        if (query.Resolution is not { } step || !Enum.IsDefined(step))
        {
            throw new DomainValidationException("resolution must be Hour, Day, Week, Month or Year.", code: null, field: "resolution");
        }

        var response = new WeatherHistoryResponse { Status = WeatherStatus.NoPlace, Resolution = step, From = from, To = to };

        // Selectability is not a gate (§3 step 2): a forecast-off point with kept history answers by explicit id.
        var resolution = await resolver.ResolveAsync(query.WeatherPointId, userId, cancellationToken);
        if (resolution.Point is not { } point)
        {
            return response;
        }

        response.Point = point;
        response.ResolvedFrom = resolution.From;
        response.Status = WeatherStatus.NoData;

        var purgeStarted = await context.WeatherPoints.AsNoTracking()
            .Where(p => p.WeatherPointId == point.WeatherPointId)
            .Select(p => p.PurgeStartedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (purgeStarted is not null)
        {
            return response;
        }

        var sites = await context.WeatherPointSites.AsNoTracking()
            .Where(s => s.WeatherPointId == point.WeatherPointId)
            .ToListAsync(cancellationToken);
        var clock = sites.Count == 0 ? null : new Clock(sites);
        var now = time.GetUtcNow().UtcDateTime;
        var today = clock?.DateForInstant(now) ?? DateOnly.FromDateTime(now);

        if (step == WeatherHistoryResolution.Hour)
        {
            response.Periods = clock is null ? [] : await HourlyAirQualityAsync(clock, point.WeatherPointId, from, to, now, cancellationToken);
            response.Status = response.Periods.Count > 0 ? WeatherStatus.Ok : WeatherStatus.NoData;
            response.History = await new WeatherHistoryBoundsReader(context, fetch).ReadAsync(point.WeatherPointId, cancellationToken);
            return response;
        }

        var fold = new WeatherHistoryFold(step, from, to, today);
        await FoldObservedAsync(fold, point.WeatherPointId, from, to, cancellationToken);
        if (clock is not null)
        {
            // Astronomy rows run ahead of today; those are a forecast of the sky, not history.
            if (from <= today)
            {
                await FoldAstronomyAsync(fold, clock, point.WeatherPointId, from, to < today ? to : today, cancellationToken);
            }

            await FoldAirQualityAsync(fold, clock, point.WeatherPointId, from, to, now, cancellationToken);
        }

        response.Periods = fold.Result();
        response.Status = response.Periods.Count > 0 ? WeatherStatus.Ok : WeatherStatus.NoData;
        response.History = await new WeatherHistoryBoundsReader(context, fetch).ReadAsync(point.WeatherPointId, cancellationToken);
        return response;
    }

    private async Task FoldObservedAsync(
        WeatherHistoryFold fold, Guid pointId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var rows = context.WeatherDays.AsNoTracking()
            .Where(d => d.WeatherPointId == pointId && d.LocalDate >= from && d.LocalDate <= to && d.ObservedFetchedAtUtc != null)
            .OrderBy(d => d.LocalDate)
            .Select(d => new
            {
                d.LocalDate,
                d.ObservedMeanTempC,
                d.ObservedMaxTempC,
                d.ObservedMinTempC,
                d.ObservedPrecipitationMm,
                d.ObservedMeanWindSpeedMps,
                d.ObservedMaxWindGustMps,
            })
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken);
        var values = new decimal?[M.SunFirst - M.ObservedFirst];
        await foreach (var d in rows)
        {
            values[M.MeanTempC] = d.ObservedMeanTempC;
            values[M.MaxTempC] = d.ObservedMaxTempC;
            values[M.MinTempC] = d.ObservedMinTempC;
            values[M.PrecipitationMm] = d.ObservedPrecipitationMm;
            values[M.MeanWindSpeedMps] = d.ObservedMeanWindSpeedMps;
            values[M.MaxWindGustMps] = d.ObservedMaxWindGustMps;
            fold.AddObserved(d.LocalDate, values);
        }
    }

    private async Task FoldAstronomyAsync(
        WeatherHistoryFold fold, Clock clock, Guid pointId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var rows = context.WeatherAstronomyDays.AsNoTracking()
            .Where(d => d.WeatherPointId == pointId && d.LocalDate >= from && d.LocalDate <= to
                && (d.SunFetchedAtUtc != null || d.MoonFetchedAtUtc != null))
            .OrderBy(d => d.LocalDate)
            .Select(d => new
            {
                d.LocalDate,
                d.SunSiteVersion,
                d.SunFetchedAtUtc,
                d.SunriseUtc,
                d.SunsetUtc,
                d.SolarNoonUtc,
                d.SolarNoonElevationDeg,
                d.SolarMidnightElevationDeg,
                d.MoonSiteVersion,
                d.MoonFetchedAtUtc,
                d.MoonriseUtc,
                d.MoonsetUtc,
                d.MoonPhaseDeg,
            })
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken);
        var sun = new decimal?[M.MoonFirst - M.SunFirst];
        var moon = new decimal?[M.AirQualityFirst - M.MoonFirst];
        await foreach (var d in rows)
        {
            // A half counts only when its site version owns the date — the /api/weather/astronomy rule.
            var owner = clock.Timeline.SiteForDate(d.LocalDate).SiteVersion;
            if (d.SunFetchedAtUtc is not null && d.SunSiteVersion == owner)
            {
                var state = SunRules.State(d.SunriseUtc, d.SunsetUtc, d.SolarNoonElevationDeg, d.SolarMidnightElevationDeg);
                var (start, end) = clock.DayBoundsUtc(d.LocalDate);
                sun[M.SunriseMinutes - M.SunFirst] = clock.LocalMinutes(d.SunriseUtc, d.LocalDate);
                sun[M.SunsetMinutes - M.SunFirst] = clock.LocalMinutes(d.SunsetUtc, d.LocalDate);
                sun[M.SolarNoonMinutes - M.SunFirst] = clock.LocalMinutes(d.SolarNoonUtc, d.LocalDate);
                sun[M.DaylightMinutes - M.SunFirst] = SunRules.DayLengthMinutes(state, d.SunriseUtc, d.SunsetUtc, start, end);
                fold.AddSun(d.LocalDate, sun);
            }

            if (d.MoonFetchedAtUtc is not null && d.MoonSiteVersion == owner)
            {
                moon[M.MoonriseMinutes - M.MoonFirst] = clock.LocalMinutes(d.MoonriseUtc, d.LocalDate);
                moon[M.MoonsetMinutes - M.MoonFirst] = clock.LocalMinutes(d.MoonsetUtc, d.LocalDate);
                moon[M.MoonIlluminationPct - M.MoonFirst] = d.MoonPhaseDeg is { } deg ? MoonPhaseRules.IlluminationPct(deg) : null;
                fold.AddMoon(d.LocalDate, moon);
            }
        }
    }

    private async Task FoldAirQualityAsync(
        WeatherHistoryFold fold, Clock clock, Guid pointId, DateOnly from, DateOnly to, DateTime now, CancellationToken cancellationToken)
    {
        var (fromUtc, toUtc) = WeatherHistoryPeriods.AirQualitySpanUtc(from, to);

        // Ordered by time, not by the key: a point-local day that straddles a site move stays one contiguous run.
        var rows = context.WeatherAirQualitySteps.AsNoTracking()
            .Where(s => s.WeatherPointId == pointId && s.TimeUtc >= fromUtc && s.TimeUtc < toUtc && s.TimeUtc <= now)
            .OrderBy(s => s.TimeUtc).ThenBy(s => s.SiteVersion)
            .Select(s => new
            {
                s.SiteVersion,
                s.TimeUtc,
                s.Aqi,
                s.AqiNo2,
                s.AqiPm10,
                s.AqiPm25,
                s.AqiO3,
                s.No2,
                s.Pm10,
                s.Pm25,
                s.O3,
            })
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken);
        var day = new WeatherHistoryAirQualityDay();
        var started = false;
        var values = new decimal?[M.Count - M.AirQualityFirst];
        await foreach (var s in rows)
        {
            // A step counts only when its site version owns its instant — the /api/weather/air-quality rule.
            var owner = clock.Timeline.SiteForInstant(s.TimeUtc);
            if (owner.SiteVersion != s.SiteVersion)
            {
                continue;
            }

            var date = clock.LocalDate(s.TimeUtc, owner.SiteVersion);
            if (date < from || date > to)
            {
                continue;
            }

            if (!started || date != day.Date)
            {
                if (started)
                {
                    fold.AddAirQuality(day);
                }

                day.Reset(date);
                started = true;
            }

            values[M.Aqi - M.AirQualityFirst] = s.Aqi;
            values[M.AqiNo2 - M.AirQualityFirst] = s.AqiNo2;
            values[M.AqiPm10 - M.AirQualityFirst] = s.AqiPm10;
            values[M.AqiPm25 - M.AirQualityFirst] = s.AqiPm25;
            values[M.AqiO3 - M.AirQualityFirst] = s.AqiO3;
            values[M.No2UgM3 - M.AirQualityFirst] = s.No2;
            values[M.Pm10UgM3 - M.AirQualityFirst] = s.Pm10;
            values[M.Pm25UgM3 - M.AirQualityFirst] = s.Pm25;
            values[M.O3UgM3 - M.AirQualityFirst] = s.O3;
            day.AddHour(values);
        }

        if (started)
        {
            fold.AddAirQuality(day);
        }
    }

    /// <summary>
    /// The <see cref="WeatherHistoryResolution.Hour"/> read: each air-quality hour its site version owns, up to now and
    /// within the point-local range, as one period stamped with its local start. Values are the stored hour's, rounded
    /// once to each measure's decimals, away from zero; a missing value stays null.
    /// </summary>
    private async Task<List<WeatherHistoryPeriod>> HourlyAirQualityAsync(
        Clock clock, Guid pointId, DateOnly from, DateOnly to, DateTime now, CancellationToken cancellationToken)
    {
        var (fromUtc, toUtc) = WeatherHistoryPeriods.AirQualitySpanUtc(from, to);
        var rows = context.WeatherAirQualitySteps.AsNoTracking()
            .Where(s => s.WeatherPointId == pointId && s.TimeUtc >= fromUtc && s.TimeUtc < toUtc && s.TimeUtc <= now)
            .OrderBy(s => s.TimeUtc).ThenBy(s => s.SiteVersion)
            .Select(s => new
            {
                s.SiteVersion,
                s.TimeUtc,
                s.Aqi,
                s.AqiNo2,
                s.AqiPm10,
                s.AqiPm25,
                s.AqiO3,
                s.No2,
                s.Pm10,
                s.Pm25,
                s.O3,
            })
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken);
        var periods = new List<WeatherHistoryPeriod>();
        await foreach (var s in rows)
        {
            // A step counts only when its site version owns its instant — the /api/weather/air-quality rule.
            if (clock.Timeline.SiteForInstant(s.TimeUtc).SiteVersion != s.SiteVersion)
            {
                continue;
            }

            var at = clock.LocalAt(s.TimeUtc, s.SiteVersion);
            var date = DateOnly.FromDateTime(at.DateTime);
            if (date < from || date > to)
            {
                continue;
            }

            periods.Add(new WeatherHistoryPeriod
            {
                Start = date,
                End = date,
                At = at,
                AirQualityDays = 1,
                AirQualityHours = 1,
                Aqi = Round(s.Aqi, M.Aqi),
                AqiNo2 = Round(s.AqiNo2, M.AqiNo2),
                AqiPm10 = Round(s.AqiPm10, M.AqiPm10),
                AqiPm25 = Round(s.AqiPm25, M.AqiPm25),
                AqiO3 = Round(s.AqiO3, M.AqiO3),
                No2UgM3 = Round(s.No2, M.No2UgM3),
                Pm10UgM3 = Round(s.Pm10, M.Pm10UgM3),
                Pm25UgM3 = Round(s.Pm25, M.Pm25UgM3),
                O3UgM3 = Round(s.O3, M.O3UgM3),
            });
        }

        return periods;
    }

    private static decimal? Round(decimal? value, int measure) =>
        value is { } v ? Math.Round(v, M.All[measure].Decimals, MidpointRounding.AwayFromZero) : null;

    /// <summary>
    /// The point's site timeline with each site's zone resolved once per request (§3 step 4), and the conversions the
    /// fold needs done on ticks, clamped at the calendar's ends, so a stored row on <c>0001-01-01</c> or
    /// <c>9999-12-31</c> never steps past them.
    /// </summary>
    internal sealed class Clock
    {
        private readonly Dictionary<int, TimeZoneInfo> zones;

        public Clock(IReadOnlyCollection<WeatherPointSite> sites)
        {
            Timeline = new WeatherSiteTimeline(sites);
            zones = sites.ToDictionary(s => s.SiteVersion, s => TimeZoneInfo.FindSystemTimeZoneById(s.TimeZoneId));
        }

        public WeatherSiteTimeline Timeline { get; }

        /// <summary>The point-local date of an instant, in the zone of the site that owns it.</summary>
        public DateOnly DateForInstant(DateTime instantUtc) => LocalDate(instantUtc, Timeline.SiteForInstant(instantUtc).SiteVersion);

        /// <summary>An instant as wall-clock time in the zone of <paramref name="siteVersion"/>, with that zone's offset then.</summary>
        public DateTimeOffset LocalAt(DateTime instantUtc, int siteVersion) =>
            TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(instantUtc, DateTimeKind.Utc)), zones[siteVersion]);

        public DateOnly LocalDate(DateTime instantUtc, int siteVersion) =>
            DateOnly.FromDayNumber((int)(LocalTicks(instantUtc, zones[siteVersion]) / TimeSpan.TicksPerDay));

        /// <summary>
        /// Signed wall-clock minutes from the local midnight that starts <paramref name="day"/>, the instant shown in
        /// the zone of the site that owns it (the <c>/api/weather/astronomy</c> conversion). Never wrapped.
        /// </summary>
        public decimal? LocalMinutes(DateTime? instantUtc, DateOnly day)
        {
            if (instantUtc is not { } instant)
            {
                return null;
            }

            var zone = zones[Timeline.SiteForInstant(instant).SiteVersion];
            var midnight = day.DayNumber * TimeSpan.TicksPerDay;
            return (LocalTicks(instant, zone) - midnight) / (decimal)TimeSpan.TicksPerMinute;
        }

        /// <summary>The UTC bounds of a local day in its owning site's zone, as <see cref="WeatherSiteTimeline.DayBoundsUtc"/>, clamped.</summary>
        public (DateTime FromUtc, DateTime ToUtc) DayBoundsUtc(DateOnly date)
        {
            var zone = zones[Timeline.SiteForDate(date).SiteVersion];
            var start = StartOfDayUtc(date.DayNumber, zone);
            var end = date.DayNumber >= MaxDay ? DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc) : StartOfDayUtc(date.DayNumber + 1, zone);
            return (start, end);
        }

        private static DateTime StartOfDayUtc(int dayNumber, TimeZoneInfo zone)
        {
            var local = DateOnly.FromDayNumber(dayNumber).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            while (zone.IsInvalidTime(local))
            {
                local = local.AddMinutes(30);
            }

            return new DateTime(Clamp(local.Ticks - zone.GetUtcOffset(local).Ticks), DateTimeKind.Utc);
        }

        private static long LocalTicks(DateTime instantUtc, TimeZoneInfo zone)
        {
            var utc = DateTime.SpecifyKind(instantUtc, DateTimeKind.Utc);
            return Clamp(utc.Ticks + zone.GetUtcOffset(utc).Ticks);
        }

        private static long Clamp(long ticks) => Math.Clamp(ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
    }
}
