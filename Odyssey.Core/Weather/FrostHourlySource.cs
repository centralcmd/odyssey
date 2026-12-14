using System.Globalization;
using System.Net;
using System.Text.Json;
using Odyssey.Dtos.Weather;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>One measured hour of one station (issue #724 §3.2), already range-checked: a value out of range is null.</summary>
/// <param name="HourUtc">The start of the UTC hour the values describe.</param>
public sealed record ObservationHourData(
    string StationId,
    DateTime HourUtc,
    decimal? AirTemperatureC,
    decimal? PrecipitationMm,
    decimal? WindSpeedMps,
    decimal? MaxWindGustMps);

/// <summary>The stations that passed the nearest-station filter for one group; a 404/412 is a success with none.</summary>
public sealed record HourlyCandidatesResult(
    bool Succeeded,
    IReadOnlyList<FoundStation> Candidates,
    WeatherFetchFailureKind? FailureKind = null,
    TimeSpan? RetryAfter = null);

/// <summary>The asked stations that hold a current hourly series of the group's element.</summary>
public sealed record HourlyAvailabilityResult(
    bool Succeeded,
    IReadOnlySet<string> Stations,
    WeatherFetchFailureKind? FailureKind = null,
    TimeSpan? RetryAfter = null);

public sealed record HourlyFetchResult(
    bool Succeeded,
    IReadOnlyList<ObservationHourData> Hours,
    WeatherFetchFailureKind? FailureKind = null,
    TimeSpan? RetryAfter = null);

/// <summary>
/// Frost's hourly observations (issue #724 §3.2): the hourly station lookup in two calls, and the hourly fetch. Called
/// by the worker's hourly step only; every call is one request.
/// </summary>
public interface IWeatherHourlySource
{
    /// <summary>Call 1 of a lookup: the nearest stations reporting the group's hourly element, filtered by the daily rules.</summary>
    Task<HourlyCandidatesResult> FindCandidatesAsync(
        WeatherSiteQuery site, WeatherMeasureGroup group, string contact, string clientId, CancellationToken cancellationToken);

    /// <summary>Call 2 of a lookup: which of <paramref name="stationIds"/> hold a current <c>PT1H</c> series of the group's element.</summary>
    Task<HourlyAvailabilityResult> FindHourlyStationsAsync(
        IReadOnlyCollection<string> stationIds, WeatherMeasureGroup group, string contact, string clientId,
        CancellationToken cancellationToken);

    /// <summary>
    /// The hours <c>[fromUtc, toUtc)</c> of every station in one request, each station asked only for the elements of
    /// the groups it was chosen for. The request reaches one hour past <paramref name="toUtc"/>, because the end of the
    /// last hour is stamped there; nothing outside <c>[fromUtc, toUtc)</c> is returned.
    /// </summary>
    Task<HourlyFetchResult> FetchHourlyAsync(
        IReadOnlyDictionary<string, IReadOnlySet<WeatherMeasureGroup>> stationGroups, DateTime fromUtc, DateTime toUtc,
        string contact, string clientId, CancellationToken cancellationToken);
}

/// <summary>
/// The Frost hourly calls. Element ids and query parameters are Frost's documented ones (<c>swagger.json</c>,
/// <c>concepts2.html</c>). Below a day's resolution Frost's <c>referenceTime</c> is the observation time, which for an
/// hourly value is the end of its hour, so every value is stored at the hour that ends at its stamp.
/// </summary>
public sealed class FrostHourlySource(HttpClient http) : IWeatherHourlySource
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    /// <summary>A series whose <c>validTo</c> is older than this is not current.</summary>
    internal static readonly TimeSpan CurrentSeriesAge = TimeSpan.FromDays(7);

    internal const string Temperature = "air_temperature";
    internal const string Precipitation = "sum(precipitation_amount PT1H)";
    internal const string WindSpeed = "wind_speed";
    internal const string Gust = "max(wind_speed_of_gust PT1H)";

    /// <summary>The element a station must report hourly to serve a group: the one the lookup filters on.</summary>
    public static string LookupElement(WeatherMeasureGroup group) => group switch
    {
        WeatherMeasureGroup.Precipitation => Precipitation,
        WeatherMeasureGroup.Wind => WindSpeed,
        WeatherMeasureGroup.Temperature => Temperature,
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, "Cloud has no hourly series."),
    };

    /// <summary>Every hourly element a group's station is asked for.</summary>
    public static IReadOnlyList<string> Elements(WeatherMeasureGroup group) => group switch
    {
        WeatherMeasureGroup.Precipitation => [Precipitation],
        WeatherMeasureGroup.Wind => [WindSpeed, Gust],
        WeatherMeasureGroup.Temperature => [Temperature],
        _ => [],
    };

    /// <summary>The groups the hourly store holds, in their stored order.</summary>
    public static IReadOnlyList<WeatherMeasureGroup> Groups { get; } =
        [WeatherMeasureGroup.Temperature, WeatherMeasureGroup.Precipitation, WeatherMeasureGroup.Wind];

    private static WeatherMeasureGroup? GroupOf(string element) => element switch
    {
        Temperature => WeatherMeasureGroup.Temperature,
        Precipitation => WeatherMeasureGroup.Precipitation,
        WindSpeed or Gust => WeatherMeasureGroup.Wind,
        _ => null,
    };

    public async Task<HourlyCandidatesResult> FindCandidatesAsync(
        WeatherSiteQuery site, WeatherMeasureGroup group, string contact, string clientId, CancellationToken cancellationToken)
    {
        var uri = string.Create(CultureInfo.InvariantCulture,
            $"sources/v0.jsonld?types=SensorSystem&elements={Uri.EscapeDataString(LookupElement(group))}&geometry={Uri.EscapeDataString($"nearest(POINT({site.Longitude:0.###} {site.Latitude:0.###}))")}&nearestmaxcount={WeatherHourlyRules.LookupCandidates}&fields=id,name,distance,masl");
        using var request = FrostObservationSource.Request(uri, contact, clientId);
        using var response = await WeatherHttp.SendAsync(http, request, FrostObservationSource.MaxResponseBytes, Budget, cancellationToken);

        if (response.Status is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
        {
            return new HourlyCandidatesResult(true, []);
        }

        if (response.FailureKind is { } failure)
        {
            return new HourlyCandidatesResult(false, [], failure, response.RetryAfter);
        }

        return new HourlyCandidatesResult(true, Candidates(response.Body!.RootElement, group, site.AltitudeMeters));
    }

    /// <summary>The answer's stations that pass the daily lookup's rules: id shape, the group's reach, the height rule.</summary>
    internal static IReadOnlyList<FoundStation> Candidates(JsonElement root, WeatherMeasureGroup group, int? siteAltitude)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return WeatherHttp.Array(root, "data")
            .Select(source => new FoundStation(
                WeatherHttp.String(source, "id") ?? "",
                WeatherStationText.Clean(WeatherHttp.String(source, "name"), WeatherRules.StationNameMaxLength),
                WeatherHttp.Number(source, "distance") ?? double.MaxValue,
                WeatherHttp.Number(source, "masl") is { } masl && masl is >= -1000 and <= 10000
                    ? (int)Math.Round(masl, MidpointRounding.AwayFromZero)
                    : null))
            .Where(c => c.DistanceKm >= 0)
            .Where(c => FrostObservationSource.Choose([c], group, siteAltitude) is not null)
            .Where(c => seen.Add(c.Id))
            .OrderBy(c => c.DistanceKm)
            .ThenBy(c => c.Id, StringComparer.Ordinal)
            .Take(WeatherHourlyRules.LookupCandidates)
            .ToList();
    }

    public async Task<HourlyAvailabilityResult> FindHourlyStationsAsync(
        IReadOnlyCollection<string> stationIds, WeatherMeasureGroup group, string contact, string clientId,
        CancellationToken cancellationToken)
    {
        var asked = stationIds.Where(WeatherRules.IsStationId).ToHashSet(StringComparer.Ordinal);
        if (asked.Count == 0)
        {
            return new HourlyAvailabilityResult(true, new HashSet<string>());
        }

        var uri = "observations/availableTimeSeries/v0.jsonld?sources="
            + Uri.EscapeDataString(string.Join(',', asked.Order(StringComparer.Ordinal)))
            + "&elements=" + Uri.EscapeDataString(LookupElement(group))
            + "&timeresolutions=PT1H&fields=sourceId,elementId,timeResolution,validTo";
        using var request = FrostObservationSource.Request(uri, contact, clientId);
        using var response = await WeatherHttp.SendAsync(http, request, FrostObservationSource.MaxResponseBytes, Budget, cancellationToken);

        if (response.Status is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
        {
            return new HourlyAvailabilityResult(true, new HashSet<string>());
        }

        if (response.FailureKind is { } failure)
        {
            return new HourlyAvailabilityResult(false, new HashSet<string>(), failure, response.RetryAfter);
        }

        return new HourlyAvailabilityResult(true, Available(response.Body!.RootElement, asked, LookupElement(group), DateTime.UtcNow));
    }

    /// <summary>The asked stations with a <c>PT1H</c> series of <paramref name="element"/> that is open-ended or ended recently.</summary>
    internal static IReadOnlySet<string> Available(JsonElement root, IReadOnlySet<string> asked, string element, DateTime nowUtc)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var series in WeatherHttp.Array(root, "data"))
        {
            var station = StationOf(WeatherHttp.String(series, "sourceId"));
            if (station is null || !asked.Contains(station)
                || !string.Equals(WeatherHttp.String(series, "elementId"), element, StringComparison.Ordinal)
                || !string.Equals(WeatherHttp.String(series, "timeResolution"), "PT1H", StringComparison.Ordinal))
            {
                continue;
            }

            var validTo = WeatherHttp.String(series, "validTo");
            if (validTo is null || (Instant(validTo) is { } end && end >= nowUtc - CurrentSeriesAge))
            {
                found.Add(station);
            }
        }

        return found;
    }

    public async Task<HourlyFetchResult> FetchHourlyAsync(
        IReadOnlyDictionary<string, IReadOnlySet<WeatherMeasureGroup>> stationGroups, DateTime fromUtc, DateTime toUtc,
        string contact, string clientId, CancellationToken cancellationToken)
    {
        var asked = stationGroups.Where(s => WeatherRules.IsStationId(s.Key) && s.Value.Count > 0)
            .ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
        if (asked.Count == 0 || toUtc <= fromUtc)
        {
            return new HourlyFetchResult(true, []);
        }

        // One request over the union of elements; the parser keeps only the (station, element) pairs a group chose.
        var elements = asked.Values.SelectMany(g => g).Distinct().Order().SelectMany(Elements).Distinct().ToList();
        var uri = string.Create(CultureInfo.InvariantCulture,
            $"observations/v0.jsonld?sources={Uri.EscapeDataString(string.Join(',', asked.Keys.Order(StringComparer.Ordinal)))}&referencetime={fromUtc:yyyy-MM-ddTHH:mm:ss}Z/{toUtc.AddHours(1):yyyy-MM-ddTHH:mm:ss}Z&elements={Uri.EscapeDataString(string.Join(',', elements))}&timeresolutions=PT1H&levels=default&timeoffsets=default");
        using var request = FrostObservationSource.Request(uri, contact, clientId);
        using var response = await WeatherHttp.SendAsync(http, request, FrostObservationSource.MaxResponseBytes, Budget, cancellationToken);

        if (response.Status is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
        {
            return new HourlyFetchResult(true, []);
        }

        if (response.FailureKind is { } failure)
        {
            return new HourlyFetchResult(false, [], failure, response.RetryAfter);
        }

        return new HourlyFetchResult(true, Parse(response.Body!.RootElement, asked, fromUtc, toUtc));
    }

    /// <summary>
    /// The answer as one row per (station, hour). Keeps only stations and elements that were asked for, stamps on the
    /// hour, and hours inside <c>[fromUtc, toUtc)</c>. Where several series answer one (station, element, time), §3.2's
    /// order picks one, whatever order the answer lists them in.
    /// </summary>
    internal static IReadOnlyList<ObservationHourData> Parse(
        JsonElement root, IReadOnlyDictionary<string, IReadOnlySet<WeatherMeasureGroup>> asked, DateTime fromUtc, DateTime toUtc)
    {
        var best = new Dictionary<(string Station, DateTime Hour, string Element), (SeriesRank Rank, double Value)>();
        foreach (var item in WeatherHttp.Array(root, "data"))
        {
            var source = WeatherHttp.String(item, "sourceId");
            var station = StationOf(source);
            if (station is null || !asked.TryGetValue(station, out var groups)
                || Instant(WeatherHttp.String(item, "referenceTime")) is not { } stamp
                || stamp.Minute != 0 || stamp.Second != 0 || stamp.Millisecond != 0)
            {
                continue;
            }

            // The value stamped at the end of the hour belongs to the hour that ends there.
            var hour = stamp.AddHours(-1);
            if (hour < fromUtc || hour >= toUtc)
            {
                continue;
            }

            var sensor = SensorOf(source);
            foreach (var observation in WeatherHttp.Array(item, "observations"))
            {
                var element = WeatherHttp.String(observation, "elementId");
                if (element is null || GroupOf(element) is not { } group || !groups.Contains(group)
                    || WeatherHttp.Number(observation, "value") is not { } value)
                {
                    continue;
                }

                var rank = Rank(observation, element, sensor);
                var key = (station, hour, element);
                if (!best.TryGetValue(key, out var held) || rank.CompareTo(held.Rank) < 0)
                {
                    best[key] = (rank, value);
                }
            }
        }

        return best
            .GroupBy(entry => (entry.Key.Station, entry.Key.Hour))
            .Select(hour =>
            {
                double? Of(string element) => hour.FirstOrDefault(e => e.Key.Element == element) is { Key.Element: not null } e
                    ? e.Value.Value
                    : null;
                return new ObservationHourData(
                    hour.Key.Station,
                    hour.Key.Hour,
                    WeatherHttp.InRange(Of(Temperature), (double)WeatherHourlyRules.MinTemperatureC, (double)WeatherHourlyRules.MaxTemperatureC),
                    WeatherHttp.InRange(Of(Precipitation), 0, (double)WeatherHourlyRules.MaxPrecipitationMm),
                    WeatherHttp.InRange(Of(WindSpeed), 0, (double)WeatherHourlyRules.MaxWindMps),
                    WeatherHttp.InRange(Of(Gust), 0, (double)WeatherHourlyRules.MaxWindMps));
            })
            .Where(h => h.AirTemperatureC is not null || h.PrecipitationMm is not null || h.WindSpeedMps is not null
                || h.MaxWindGustMps is not null)
            .OrderBy(h => h.HourUtc)
            .ThenBy(h => h.StationId, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// §3.2's series order, smaller first: <c>PT1H</c>, the default level (2 m temperature, 10 m wind), offset
    /// <c>PT0H</c>, performance A–C, exposure 1–2, the lowest quality code, then the lowest sensor.
    /// </summary>
    internal readonly record struct SeriesRank(int Resolution, int Level, int Offset, int Performance, int Exposure, int Quality, int Sensor)
        : IComparable<SeriesRank>
    {
        public int CompareTo(SeriesRank other)
        {
            int[] mine = [Resolution, Level, Offset, Performance, Exposure, Quality, Sensor];
            int[] theirs = [other.Resolution, other.Level, other.Offset, other.Performance, other.Exposure, other.Quality, other.Sensor];
            for (var i = 0; i < mine.Length; i++)
            {
                if (mine[i] != theirs[i])
                {
                    return mine[i].CompareTo(theirs[i]);
                }
            }

            return 0;
        }
    }

    private static SeriesRank Rank(JsonElement observation, string element, int sensor)
    {
        var resolution = string.Equals(WeatherHttp.String(observation, "timeResolution"), "PT1H", StringComparison.Ordinal) ? 0 : 1;
        double? defaultLevel = element switch
        {
            Temperature => 2,
            WindSpeed or Gust => 10,
            _ => null,
        };
        var levelValue = WeatherHttp.Number(WeatherHttp.Object(observation, "level"), "value");
        var level = defaultLevel is null || levelValue is null ? 1 : levelValue == defaultLevel ? 0 : 2;
        var offset = WeatherHttp.String(observation, "timeOffset") is null or "PT0H" ? 0 : 1;
        var performance = WeatherHttp.String(observation, "performanceCategory") is [var p] && p is >= 'A' and <= 'Z' ? p - 'A' : 26;
        var exposure = WeatherHttp.String(observation, "exposureCategory") is { } e && int.TryParse(e, NumberStyles.None, CultureInfo.InvariantCulture, out var ex)
            ? ex
            : int.MaxValue;
        var quality = WeatherHttp.Number(observation, "qualityCode") is { } q && q >= 0 && q < int.MaxValue ? (int)q : int.MaxValue;
        return new SeriesRank(resolution, level, offset, performance, exposure, quality, sensor);
    }

    /// <summary>"SN18700:0" → "SN18700"; null when the id is not a Frost station.</summary>
    private static string? StationOf(string? source) =>
        source is { Length: > 0 } && source.Split(':')[0] is var id && WeatherRules.IsStationId(id) ? id : null;

    /// <summary>"SN18700:1" → 1; a source with no sensor index is the main sensor, 0.</summary>
    private static int SensorOf(string? source) =>
        source?.Split(':') is [_, var sensor] && int.TryParse(sensor, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static DateTime? Instant(string? text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var value)
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : null;
}
