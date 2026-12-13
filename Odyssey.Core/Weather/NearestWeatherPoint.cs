using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>Which data a read needs from a place's weather point (issue #665 §3.3): its forecast or its measured history.</summary>
public enum WeatherDataKind
{
    Forecast,
    History,
}

/// <summary>
/// A point a place may use (issue #665 §3.1): a point not being purged, with its current site and the flags that decide
/// which kind it can answer. No coordinates leave the server from here; the matcher only ranks with them.
/// </summary>
public sealed record WeatherCandidate(
    Guid WeatherPointId,
    string Name,
    decimal Latitude,
    decimal Longitude,
    string TimeZoneId,
    bool ForecastEnabled,
    bool HistoryEnabled,
    bool IsTracked,
    bool HasMeasuredHistory,
    bool AlertsEnabled = false,
    bool SunEnabled = false,
    bool MoonEnabled = false,
    bool AirQualityEnabled = false)
{
    /// <summary>Forecast-eligible: the forecast is on (purging points are never loaded).</summary>
    public bool ForecastEligible => ForecastEnabled;

    /// <summary>History-eligible: history is on, or at least one MEASURED day is stored (issue #665 §3.4).</summary>
    public bool HistoryEligible => HistoryEnabled || HasMeasuredHistory;

    public bool Eligible(WeatherDataKind kind) => kind == WeatherDataKind.Forecast ? ForecastEligible : HistoryEligible;
}

/// <summary>A matched point: the candidate, the ranking distance in metres and the displayed whole kilometres.</summary>
public sealed record WeatherMatch(WeatherCandidate Point, int Metres, int Km);

/// <summary>What one place matched, per kind (issue #665 §5.2). Either may be null; both null is <c>NoneWithinRange</c>.</summary>
public sealed record WeatherPlaceMatches(WeatherMatch? Forecast, WeatherMatch? History)
{
    public WeatherMatch? For(WeatherDataKind kind) => kind == WeatherDataKind.Forecast ? Forecast : History;

    public WeatherPlaceMatch PlaceMatch => Forecast is null && History is null ? WeatherPlaceMatch.NoneWithinRange : WeatherPlaceMatch.Nearest;
}

/// <summary>
/// A place as resolution reads it (issue #665 §3.2): the SURVIVOR of a merge (one hop), its name and position. A place
/// has coordinates only when latitude, longitude and time zone are all set — the <c>Location</c> invariant.
/// </summary>
public sealed record WeatherPlace(Guid LocationId, string Name, decimal? Latitude, decimal? Longitude, string? TimeZoneId, bool Archived)
{
    public bool HasCoordinates => Latitude is not null && Longitude is not null && TimeZoneId is not null;

    public WeatherPlaceRef Ref => new() { LocationId = LocationId, Name = Name };
}

/// <summary>
/// The one nearest-point rule (issue #665 §3), shared by the location reads, the event and entry reads (single and
/// batch) and the point's nearby-locations read. Pure ranking over a candidate list loaded once per request.
/// </summary>
public static class NearestWeatherPoint
{
    /// <summary>
    /// The nearest eligible point within <paramref name="cutoffKm"/>, or null. Ranked on whole METRES, then on the id's
    /// canonical lowercase "D" string (ordinal), so the answer never depends on candidate order or the platform. The
    /// cutoff compares the displayed whole kilometres, so the number a user sees and the cutoff agree.
    /// </summary>
    public static WeatherMatch? Nearest(
        decimal latitude, decimal longitude, IEnumerable<WeatherCandidate> candidates, int cutoffKm, WeatherDataKind kind)
    {
        WeatherMatch? best = null;
        foreach (var candidate in candidates)
        {
            if (!candidate.Eligible(kind))
            {
                continue;
            }

            var km = WeatherDistance.Km(latitude, longitude, candidate.Latitude, candidate.Longitude);
            if (km > cutoffKm)
            {
                continue;
            }

            var match = new WeatherMatch(candidate, WeatherDistance.Metres(latitude, longitude, candidate.Latitude, candidate.Longitude), km);
            if (best is null || Precedes(match, best))
            {
                best = match;
            }
        }

        return best;
    }

    /// <summary>Both kinds for one position.</summary>
    public static WeatherPlaceMatches Match(decimal latitude, decimal longitude, IReadOnlyCollection<WeatherCandidate> candidates, int cutoffKm) =>
        new(Nearest(latitude, longitude, candidates, cutoffKm, WeatherDataKind.Forecast),
            Nearest(latitude, longitude, candidates, cutoffKm, WeatherDataKind.History));

    private static bool Precedes(WeatherMatch a, WeatherMatch b) =>
        a.Metres != b.Metres
            ? a.Metres < b.Metres
            : string.CompareOrdinal(a.Point.WeatherPointId.ToString("D"), b.Point.WeatherPointId.ToString("D")) < 0;

    /// <summary>
    /// Every point not being purged, with its current site, in one query; plus one existence query for measured history
    /// restricted to the points whose history is OFF (a point with history on is eligible without it). A day row that
    /// holds only a forecast half does not count (<c>ObservedFetchedAtUtc IS NOT NULL</c>).
    /// </summary>
    public static async Task<IReadOnlyList<WeatherCandidate>> LoadCandidatesAsync(OdysseyContext context, CancellationToken cancellationToken)
    {
        var rows = await (
                from point in context.WeatherPoints.AsNoTracking()
                join site in context.WeatherPointSites.AsNoTracking()
                    on new { point.WeatherPointId, Version = point.CurrentSiteVersion } equals new { site.WeatherPointId, Version = site.SiteVersion }
                where point.PurgeStartedAt == null
                select new
                {
                    point.WeatherPointId,
                    point.Name,
                    site.Latitude,
                    site.Longitude,
                    site.TimeZoneId,
                    point.ForecastEnabled,
                    point.HistoryEnabled,
                    point.IsTracked,
                    point.AlertsEnabled,
                    point.SunEnabled,
                    point.MoonEnabled,
                    point.AirQualityEnabled,
                })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return [];
        }

        var historyOff = rows.Where(r => !r.HistoryEnabled).Select(r => r.WeatherPointId).ToList();
        var measured = historyOff.Count == 0
            ? new HashSet<Guid>()
            : (await MeasuredHistoryAsync(context, historyOff, cancellationToken)).ToHashSet();

        return rows
            .Select(r => new WeatherCandidate(
                r.WeatherPointId, r.Name, r.Latitude, r.Longitude, r.TimeZoneId, r.ForecastEnabled, r.HistoryEnabled, r.IsTracked,
                measured.Contains(r.WeatherPointId), r.AlertsEnabled, r.SunEnabled, r.MoonEnabled, r.AirQualityEnabled))
            .ToList();
    }

    /// <summary>Which of <paramref name="pointIds"/> hold at least one measured day, in one grouped query.</summary>
    public static Task<List<Guid>> MeasuredHistoryAsync(OdysseyContext context, IReadOnlyCollection<Guid> pointIds, CancellationToken cancellationToken) =>
        context.WeatherDays.AsNoTracking()
            .Where(d => pointIds.Contains(d.WeatherPointId) && d.ObservedFetchedAtUtc != null)
            .Select(d => d.WeatherPointId)
            .Distinct()
            .ToListAsync(cancellationToken);

    /// <summary>
    /// The places of <paramref name="locationIds"/>, each forwarded one hop to its survivor (issue #665 §8). Keyed by the
    /// REQUESTED id; an unknown id is absent. Two queries at most.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, WeatherPlace>> LoadPlacesAsync(
        OdysseyContext context, IReadOnlyCollection<Guid> locationIds, CancellationToken cancellationToken)
    {
        if (locationIds.Count == 0)
        {
            return new Dictionary<Guid, WeatherPlace>();
        }

        var rows = await PlaceRowsAsync(context, locationIds, cancellationToken);
        var survivorIds = rows.Values.Where(r => r.MergedIntoLocationId is not null).Select(r => r.MergedIntoLocationId!.Value)
            .Where(id => !rows.ContainsKey(id)).Distinct().ToList();
        var survivors = survivorIds.Count == 0 ? new Dictionary<Guid, PlaceRow>() : await PlaceRowsAsync(context, survivorIds, cancellationToken);

        var result = new Dictionary<Guid, WeatherPlace>();
        foreach (var (id, row) in rows)
        {
            var place = row;
            if (row.MergedIntoLocationId is { } target && (rows.TryGetValue(target, out var t) || survivors.TryGetValue(target, out t)))
            {
                place = t;
            }

            result[id] = new WeatherPlace(place.LocationId, place.Name, place.Latitude, place.Longitude, place.TimeZoneId, place.Archived is not null);
        }

        return result;
    }

    private sealed record PlaceRow(Guid LocationId, string Name, decimal? Latitude, decimal? Longitude, string? TimeZoneId, DateTime? Archived, Guid? MergedIntoLocationId);

    private static Task<Dictionary<Guid, PlaceRow>> PlaceRowsAsync(OdysseyContext context, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        context.Locations.AsNoTracking()
            .Where(l => ids.Contains(l.LocationId))
            .Select(l => new PlaceRow(l.LocationId, l.Name, l.Latitude, l.Longitude, l.TimeZoneId, l.Archived, l.MergedIntoLocationId))
            .ToDictionaryAsync(l => l.LocationId, cancellationToken);

    // ── Which kind a record needs (issue #665 §3.3) ──────────────────────────────────────────────

    /// <summary>
    /// History when the instant's date in the PLACE's zone is before today there; otherwise forecast. The place's zone,
    /// never a point's — the point is what is being chosen. A zone that does not resolve reads as UTC.
    /// </summary>
    public static WeatherDataKind KindForInstant(DateTime instantUtc, string? placeTimeZoneId, DateTime nowUtc)
    {
        var zone = Zone(placeTimeZoneId);
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(AsUtc(instantUtc), zone));
        return date < Today(zone, nowUtc) ? WeatherDataKind.History : WeatherDataKind.Forecast;
    }

    /// <summary>History when an all-day span's LAST date is before today in the place's zone; otherwise forecast.</summary>
    public static WeatherDataKind KindForLastDate(DateOnly lastDate, string? placeTimeZoneId, DateTime nowUtc) =>
        lastDate < Today(Zone(placeTimeZoneId), nowUtc) ? WeatherDataKind.History : WeatherDataKind.Forecast;

    private static DateOnly Today(TimeZoneInfo zone, DateTime nowUtc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(AsUtc(nowUtc), zone));

    private static TimeZoneInfo Zone(string? id) =>
        id is not null && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Utc;

    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
