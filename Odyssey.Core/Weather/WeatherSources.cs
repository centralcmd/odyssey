using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>The position weather sends: always a frozen site, never the live location (§3).</summary>
public sealed record WeatherSiteQuery(decimal Latitude, decimal Longitude, int? AltitudeMeters)
{
    public override string ToString() => nameof(WeatherSiteQuery) + " { (redacted) }";
}

/// <summary>One parsed Locationforecast time step, already range-checked (§8).</summary>
public sealed record ForecastStepData(
    DateTime TimeUtc,
    byte PeriodHours,
    decimal? AirTemperatureC,
    decimal? RelativeHumidityPct,
    decimal? CloudAreaFractionPct,
    decimal? AirPressureHpa,
    decimal? WindSpeedMps,
    decimal? WindGustMps,
    decimal? WindFromDirectionDeg,
    decimal? UvIndexClearSky,
    string? SymbolCode,
    decimal? PrecipitationMm,
    decimal? PrecipitationProbabilityPct,
    decimal? TempMinC,
    decimal? TempMaxC);

public sealed record ForecastPayload(DateTime UpdatedAtUtc, IReadOnlyList<ForecastStepData> Steps);

public enum WeatherFetchOutcome
{
    Ok,
    NotModified,
    Failed,
}

/// <summary>
/// What a forecast request produced. A failure carries only its kind and, for a 429/503, how long the
/// provider asked us to wait — never provider text (§7.12).
/// </summary>
public sealed record ForecastFetchResult(
    WeatherFetchOutcome Outcome,
    ForecastPayload? Payload = null,
    DateTime? ExpiresUtc = null,
    string? LastModified = null,
    WeatherFetchFailureKind? FailureKind = null,
    TimeSpan? RetryAfter = null);

/// <summary>Locationforecast 2.0 <c>/complete</c> (issue #348 §3).</summary>
public interface IWeatherForecastSource
{
    Task<ForecastFetchResult> FetchAsync(
        WeatherSiteQuery site, string contact, string? ifModifiedSince, TimeSpan budget, CancellationToken cancellationToken);
}

public sealed record ObservationDayData(
    DateOnly Date,
    decimal? MeanTempC,
    decimal? MinTempC,
    decimal? MaxTempC,
    decimal? MeanWindSpeedMps,
    decimal? MaxWindGustMps,
    decimal? PrecipitationMm,
    decimal? MeanCloudCoverPct = null)
{
    /// <summary>The station the values were measured at, as the fetch request named it.</summary>
    public string StationId { get; init; } = "";
}

/// <summary>
/// A station a lookup chose: Frost's id and name, its distance from the site and its height, and — for the station
/// catalogue (issue #657) — its municipality and position, each null when Frost gave none or an unusable one.
/// </summary>
public sealed record FoundStation(
    string Id, string? Name, double DistanceKm, int? AltitudeMeters,
    string? Municipality = null, decimal? Latitude = null, decimal? Longitude = null)
{
    /// <summary>The catalogue's description of this station.</summary>
    public DescribedStation Describe() => new(Id, Name, Municipality, Latitude, Longitude, AltitudeMeters);
}

/// <summary>
/// What Frost says about one station (issue #657 §4), already validated: a Frost-shaped id, sanitized text, and a
/// position that is either a pair in range or absent.
/// </summary>
public sealed record DescribedStation(
    string StationId, string? Name, string? Municipality, decimal? Latitude, decimal? Longitude, int? AltitudeMeters);

/// <summary>A by-id description request: a 404/412 is a success with no stations (issue #657 §9).</summary>
public sealed record StationDescribeResult(
    bool Succeeded,
    IReadOnlyList<DescribedStation> Stations,
    WeatherFetchFailureKind? FailureKind = null,
    TimeSpan? RetryAfter = null);

public sealed record StationLookupResult(bool Succeeded, FoundStation? Station, WeatherFetchFailureKind? FailureKind = null, TimeSpan? RetryAfter = null);

public sealed record ObservationFetchResult(
    bool Succeeded,
    IReadOnlyList<ObservationDayData> Days,
    WeatherFetchFailureKind? FailureKind = null,
    TimeSpan? RetryAfter = null);

/// <summary>Frost <c>/sources</c> and <c>/observations</c>. Called by the scheduler only — no read ever reaches it.</summary>
public interface IWeatherObservationSource
{
    /// <summary>The nearest suitable station reporting <paramref name="group"/>, or none when there is none in reach.</summary>
    Task<StationLookupResult> FindStationAsync(
        WeatherSiteQuery site, WeatherMeasureGroup group, string contact, string clientId, CancellationToken cancellationToken);

    /// <summary>
    /// The catalogue's metadata for <paramref name="stationIds"/> (every one a valid Frost id), in one request. Ids
    /// Frost does not know are simply absent from the answer.
    /// </summary>
    Task<StationDescribeResult> DescribeStationsAsync(
        IReadOnlyCollection<string> stationIds, string contact, string clientId, CancellationToken cancellationToken);

    /// <summary>
    /// Daily values of <paramref name="elements"/> for <c>[from, to]</c>, inclusive, from every station in one
    /// request; each day says which station it came from. An empty range is a success with no days.
    /// </summary>
    Task<ObservationFetchResult> FetchDailyAsync(
        IReadOnlyCollection<string> stationIds, IReadOnlyCollection<string> elements, DateOnly from, DateOnly to,
        string contact, string clientId, CancellationToken cancellationToken);
}
