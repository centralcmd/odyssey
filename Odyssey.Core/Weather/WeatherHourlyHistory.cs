using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Odyssey.Dtos.Weather;
using Odyssey.Context;
using Odyssey.Dtos.Journal;
using M = Odyssey.Dtos.Weather.WeatherHistoryMeasures;

namespace Odyssey.Core.Weather;

/// <summary>
/// The <see cref="WeatherHistoryResolution.Hour"/> read (issue #724 §3.3): the envelope, built before the first byte,
/// and the periods, produced as they are written. <see cref="WeatherHistoryResponse.Periods"/> on
/// <see cref="Envelope"/> is empty; <see cref="WeatherHistoryResponse.Status"/> there is <c>NoData</c> or
/// <c>NoPlace</c> until the periods are known.
/// </summary>
public sealed class WeatherHourlyHistoryRead
{
    public required WeatherHistoryResponse Envelope { get; init; }

    /// <summary>Enumerate once. It opens the air-quality reader on the request's context.</summary>
    public required IAsyncEnumerable<WeatherHistoryPeriod> Periods { get; init; }

    /// <summary>The status once <see cref="Periods"/> has been enumerated: <c>Ok</c> when any period was produced.</summary>
    public WeatherStatus StatusAfter(bool anyPeriod) =>
        Envelope.Status == WeatherStatus.NoData && anyPeriod ? WeatherStatus.Ok : Envelope.Status;

    /// <summary>A read that has nothing to stream: no point, no site, or a purge that started.</summary>
    internal static WeatherHourlyHistoryRead Empty(WeatherHistoryResponse envelope) =>
        new() { Envelope = envelope, Periods = AsyncEnumerable.Empty<WeatherHistoryPeriod>() };
}

/// <summary>
/// The two-store hour merge (issue #724 §3.3). Query 1 materializes the owned observed hours as a slim sorted list;
/// query 2 streams the owned air-quality hours; one merge walks both in instant order. Only one reader is open on the
/// context at a time (no MARS on MariaDB), and memory is O(observed hours in range), never O(response).
/// </summary>
internal sealed class WeatherHourlyHistory(OdysseyContext context, WeatherHistoryReadService.Clock clock, Guid pointId, DateOnly from, DateOnly to, DateTime now)
{
    /// <summary>The null sentinel of a scaled value: no stored value reaches it (the CHECKs bound them to −900…5 000 tenths).</summary>
    private const short Null = short.MinValue;

    /// <summary>
    /// One observed hour, 24 bytes: the instant, the four values in tenths, and indexes into the per-read site and
    /// station lookups. Index <c>-1</c> is "no station".
    /// </summary>
    internal readonly record struct Entry(long Ticks, short Temperature, short Precipitation, short Wind, short Gust,
        short Site, short TemperatureStation, short PrecipitationStation, short WindStation);

    private readonly List<int> siteVersions = [];
    private readonly List<string> stationIds = [];
    private List<Entry> entries = [];

    internal IReadOnlyList<Entry> Entries => entries;

    /// <summary>Query 1: the owned observed hours in the range, up to now.</summary>
    public async Task LoadObservedAsync(CancellationToken cancellationToken)
    {
        var (fromUtc, toUtc) = WeatherHistoryPeriods.AirQualitySpanUtc(from, to);
        var rows = context.WeatherObservationHours.AsNoTracking()
            .Where(h => h.WeatherPointId == pointId && h.HourUtc >= fromUtc && h.HourUtc < toUtc && h.HourUtc <= now)
            .OrderBy(h => h.HourUtc).ThenBy(h => h.SiteVersion)
            .Select(h => new
            {
                h.HourUtc,
                h.SiteVersion,
                h.AirTemperatureC,
                h.PrecipitationMm,
                h.WindSpeedMps,
                h.MaxWindGustMps,
                h.TemperatureStationId,
                h.PrecipitationStationId,
                h.WindStationId,
            })
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken);
        var list = new List<Entry>();
        await foreach (var h in rows)
        {
            if (clock.Timeline.SiteForInstant(h.HourUtc).SiteVersion != h.SiteVersion)
            {
                continue;
            }

            var date = clock.LocalDate(h.HourUtc, h.SiteVersion);
            if (date < from || date > to)
            {
                continue;
            }

            list.Add(new Entry(
                h.HourUtc.Ticks,
                Tenths(h.AirTemperatureC), Tenths(h.PrecipitationMm), Tenths(h.WindSpeedMps), Tenths(h.MaxWindGustMps),
                Index(siteVersions, h.SiteVersion),
                StationIndex(h.TemperatureStationId), StationIndex(h.PrecipitationStationId), StationIndex(h.WindStationId)));
        }

        entries = list;
    }

    /// <summary>
    /// <c>history.hourlyStations</c> (issue #724 §5): one entry per distinct (group, station, site) named by the loaded
    /// hours, with that site's distance and whether the same site's daily observations in the range name the same
    /// station. One bounded envelope query for the daily stations, plus the catalogue and site reads.
    /// </summary>
    public async Task<List<WeatherHourlyStationRef>> StationsAsync(CancellationToken cancellationToken)
    {
        var named = new HashSet<(WeatherMeasureGroup Group, int Station, int Site)>();
        foreach (var e in entries)
        {
            Add(WeatherMeasureGroup.Temperature, e.TemperatureStation, e.Temperature, e.Site);
            Add(WeatherMeasureGroup.Precipitation, e.PrecipitationStation, e.Precipitation, e.Site);
            Add(WeatherMeasureGroup.Wind, e.WindStation, e.Wind != Null ? e.Wind : e.Gust, e.Site);
        }

        void Add(WeatherMeasureGroup group, short station, short value, short site)
        {
            if (station >= 0 && value != Null)
            {
                named.Add((group, station, site));
            }
        }

        if (named.Count == 0)
        {
            return [];
        }

        var daily = await context.WeatherDays.AsNoTracking()
            .Where(d => d.WeatherPointId == pointId && d.LocalDate >= from && d.LocalDate <= to
                && d.ObservedFetchedAtUtc != null && d.ObservedSiteVersion != null)
            .Select(d => new
            {
                SiteVersion = d.ObservedSiteVersion!.Value,
                d.ObservedTemperatureStationId,
                d.ObservedPrecipitationStationId,
                d.ObservedWindStationId,
            })
            .Distinct()
            .ToListAsync(cancellationToken);
        var dailyPairs = daily
            .SelectMany(d => new (WeatherMeasureGroup, string?, int)[]
            {
                (WeatherMeasureGroup.Temperature, d.ObservedTemperatureStationId, d.SiteVersion),
                (WeatherMeasureGroup.Precipitation, d.ObservedPrecipitationStationId, d.SiteVersion),
                (WeatherMeasureGroup.Wind, d.ObservedWindStationId, d.SiteVersion),
            })
            .Where(p => p.Item2 is not null)
            .Select(p => (p.Item1, p.Item2!, p.Item3))
            .ToHashSet();

        var ids = named.Select(n => stationIds[n.Station]).Distinct().ToList();
        var versions = named.Select(n => siteVersions[n.Site]).Distinct().ToList();
        var catalogue = await context.WeatherObservationStations.AsNoTracking()
            .Where(c => ids.Contains(c.StationId))
            .ToDictionaryAsync(c => c.StationId, StringComparer.Ordinal, cancellationToken);
        var sites = await context.WeatherPointSites.AsNoTracking()
            .Where(s => s.WeatherPointId == pointId && versions.Contains(s.SiteVersion))
            .ToDictionaryAsync(s => s.SiteVersion, cancellationToken);
        var matchNames = await context.WeatherHourlyStations.AsNoTracking()
            .Where(s => s.WeatherPointId == pointId && s.StationId != null && s.Name != null)
            .Select(s => new { s.StationId, s.Name })
            .ToListAsync(cancellationToken);
        WeatherObservationStation? Described(string id) =>
            catalogue.TryGetValue(id, out var row) && row.FetchedAtUtc is not null ? row : null;

        return named
            .Select(n =>
            {
                var id = stationIds[n.Station];
                var version = siteVersions[n.Site];
                var described = Described(id);
                var site = sites.GetValueOrDefault(version);
                var name = described?.Name ?? matchNames.FirstOrDefault(m => m.StationId == id)?.Name;
                return (Id: id, Version: version, Ref: new WeatherHourlyStationRef
                {
                    Group = n.Group,
                    Name = name is null ? null : WeatherStationGroups.DisplayName(name),
                    DistanceKm = site is null ? null : WeatherDistance.KmOrNull(site.Latitude, site.Longitude, described?.Latitude, described?.Longitude),
                    MaxDistanceKm = (int)WeatherRules.StationMaxDistanceKm(n.Group),
                    SameAsDaily = dailyPairs.Contains((n.Group, id, version)),
                });
            })
            .OrderBy(s => s.Ref.Group).ThenBy(s => s.Version).ThenBy(s => s.Id, StringComparer.Ordinal)
            .Select(s => s.Ref)
            .ToList();
    }

    /// <summary>Query 2 and the merge: one period per owned instant of either store, in instant order.</summary>
    public async IAsyncEnumerable<WeatherHistoryPeriod> MergeAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var (fromUtc, toUtc) = WeatherHistoryPeriods.AirQualitySpanUtc(from, to);
        var rows = context.WeatherAirQualitySteps.AsNoTracking()
            .Where(s => s.WeatherPointId == pointId && s.TimeUtc >= fromUtc && s.TimeUtc < toUtc && s.TimeUtc <= now)
            .OrderBy(s => s.TimeUtc).ThenBy(s => s.SiteVersion)
            .Select(s => new AirQualityHour(s.SiteVersion, s.TimeUtc, s.Aqi, s.AqiNo2, s.AqiPm10, s.AqiPm25, s.AqiO3, s.No2, s.Pm10, s.Pm25, s.O3))
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken);

        var next = 0;
        await foreach (var s in rows)
        {
            // A step counts only when its site version owns its instant — the /api/weather/air-quality rule.
            if (clock.Timeline.SiteForInstant(s.TimeUtc).SiteVersion != s.SiteVersion)
            {
                continue;
            }

            var date = clock.LocalDate(s.TimeUtc, s.SiteVersion);
            if (date < from || date > to)
            {
                continue;
            }

            var ticks = s.TimeUtc.Ticks;
            while (next < entries.Count && entries[next].Ticks < ticks)
            {
                yield return Observed(entries[next++]);
            }

            var period = AirQuality(s);
            if (next < entries.Count && entries[next].Ticks == ticks)
            {
                AddObserved(period, entries[next++]);
            }

            yield return period;
        }

        while (next < entries.Count)
        {
            yield return Observed(entries[next++]);
        }
    }

    private sealed record AirQualityHour(
        int SiteVersion, DateTime TimeUtc, decimal? Aqi, decimal? AqiNo2, decimal? AqiPm10, decimal? AqiPm25, decimal? AqiO3,
        decimal? No2, decimal? Pm10, decimal? Pm25, decimal? O3);

    private WeatherHistoryPeriod Observed(Entry e)
    {
        var instant = new DateTime(e.Ticks, DateTimeKind.Utc);
        var at = clock.LocalAt(instant, siteVersions[e.Site]);
        var date = DateOnly.FromDateTime(at.DateTime);
        var period = new WeatherHistoryPeriod { Start = date, End = date, At = at };
        AddObserved(period, e);
        return period;
    }

    private static void AddObserved(WeatherHistoryPeriod period, Entry e)
    {
        // One temperature per hour: minTempC and maxTempC stay null (issue #724 §5).
        period.MeanTempC = Value(e.Temperature);
        period.PrecipitationMm = Value(e.Precipitation);
        period.MeanWindSpeedMps = Value(e.Wind);
        period.MaxWindGustMps = Value(e.Gust);
        var any = period.MeanTempC is not null || period.PrecipitationMm is not null
            || period.MeanWindSpeedMps is not null || period.MaxWindGustMps is not null;
        period.ObservedHours = any ? 1 : 0;
        period.ObservedDays = period.ObservedHours;
    }

    private WeatherHistoryPeriod AirQuality(AirQualityHour s)
    {
        var at = clock.LocalAt(s.TimeUtc, s.SiteVersion);
        var date = DateOnly.FromDateTime(at.DateTime);
        return new WeatherHistoryPeriod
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
        };
    }

    internal static decimal? Round(decimal? value, int measure) =>
        value is { } v ? Math.Round(v, M.All[measure].Decimals, MidpointRounding.AwayFromZero) : null;

    /// <summary>The stored value in tenths. The hourly columns hold one decimal, so this is exact.</summary>
    internal static short Tenths(decimal? value) =>
        value is { } v ? (short)Math.Round(v * 10, MidpointRounding.AwayFromZero) : Null;

    internal static decimal? Value(short tenths) => tenths == Null ? null : tenths / 10m;

    private short StationIndex(string? id) => id is null ? (short)-1 : Index(stationIds, id);

    private static short Index<T>(List<T> values, T value)
    {
        var i = values.IndexOf(value);
        if (i < 0)
        {
            values.Add(value);
            i = values.Count - 1;
        }

        return (short)i;
    }
}
