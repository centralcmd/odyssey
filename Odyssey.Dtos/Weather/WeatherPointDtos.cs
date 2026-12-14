using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Odyssey.Dtos.Locations;

namespace Odyssey.Dtos.Weather;

/// <summary>A point's current frozen site, rounded to 3 decimals.</summary>
public sealed record WeatherPointSiteDto
{
    public int Version { get; set; }
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    public int? AltitudeMeters { get; set; }
    public string TimeZoneId { get; set; } = string.Empty;
    public DateTime AppliedAt { get; set; }
}

/// <summary>The Admin row (issue #387 §5 endpoints 1–2).</summary>
public sealed record ExistingWeatherPoint
{
    public Guid WeatherPointId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>The concurrency token a <c>PUT</c> sends back; rotated by Admin writes only.</summary>
    public Guid SettingsVersion { get; set; }

    /// <summary>The forecast half: MET Norway forecasts are fetched, and the point is selectable on the dashboard.</summary>
    public bool ForecastEnabled { get; set; }

    /// <summary>The history half: measured days are fetched from MET Norway's Frost service.</summary>
    public bool HistoryEnabled { get; set; }

    /// <summary>Hourly measured history (issue #724): effective only while <see cref="HistoryEnabled"/> is on.</summary>
    public bool HourlyHistoryEnabled { get; set; }

    /// <summary>Whether any measured hour is stored for the point, whatever its switches say now (issue #724).</summary>
    public bool HasObservedHours { get; set; }

    public bool IsTracked { get; set; }
    public bool TrackingSuspended { get; set; }
    public WeatherTrackingSuspendedReason? TrackingSuspendedReason { get; set; }

    /// <summary>The windows' summary — on the list and the single read (issue #436 §5.2).</summary>
    public WeatherHistoryWindowSummary HistoryWindowSummary { get; set; } = new();

    /// <summary>
    /// The windows themselves, oldest first — on the single-point read only; null (not serialized) on the list, so a
    /// page costs one aggregate query whatever the window counts.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ExistingWeatherHistoryWindow>? HistoryWindows { get; set; }
    public WeatherPointSiteDto Site { get; set; } = new();
    public bool PurgeInProgress { get; set; }
    public bool IsHouseholdDefault { get; set; }

    /// <summary>False only once every measure group was looked up and none found a station; an unresolved position reads as true.</summary>
    public bool HasObservationStation { get; set; }

    /// <summary>
    /// The station per measure group looked up so far (see <see cref="WeatherHistoryBounds.Stations"/>), with its
    /// MET id and, once the station catalogue describes it, its municipality and position (issue #657 §5.1).
    /// </summary>
    public IReadOnlyList<WeatherPointStation> Stations { get; set; } = [];
    public DateTime? LastForecastSuccessUtc { get; set; }
    public WeatherFetchFailureKind? ForecastFailureKind { get; set; }
    public DateTime? LastObservationSuccessUtc { get; set; }
    public WeatherFetchFailureKind? ObservationFailureKind { get; set; }
    public DateTime EnabledAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// The four feeds (issue #696 §5.4), always in the order Alerts, Sun, Moon, AirQuality: the switch, fetch health
    /// and backfill progress.
    /// </summary>
    public IReadOnlyList<WeatherPointFeed> Feeds { get; set; } = [];

    /// <summary>Redacted: the name may be an address, and a record prints its members wherever it is logged.</summary>
    public override string ToString() => nameof(ExistingWeatherPoint) + " { (redacted) }";
}

public sealed class WeatherPointsQueryParams : QueryParams<WeatherPointSortBy>;

/// <summary>
/// <c>POST /api/weather/points</c> (issue #387 §5 endpoint 4). Exactly one source: explicit coordinates, or
/// <see cref="FromLocationId"/> with the <see cref="ExpectedLocationFingerprint"/> the Admin reviewed. The values
/// are copied; no place is linked.
/// </summary>
public sealed record NewWeatherPoint : IValidatableObject
{
    /// <summary>Required with explicit coordinates; with <see cref="FromLocationId"/> it defaults to the place's name.</summary>
    [StringLength(WeatherRules.PointNameMaxLength)]
    public string? Name { get; set; }

    [Range(WeatherRules.LatitudeMin, WeatherRules.LatitudeMax)]
    public decimal? Latitude { get; set; }

    [Range(WeatherRules.LongitudeMin, WeatherRules.LongitudeMax)]
    public decimal? Longitude { get; set; }

    /// <summary>Null: no altitude, so MET derives it.</summary>
    [Range(LocationRules.AltitudeMin, LocationRules.AltitudeMax)]
    public int? AltitudeMeters { get; set; }

    [StringLength(64)]
    public string? TimeZoneId { get; set; }

    public Guid? FromLocationId { get; set; }

    /// <summary><c>ExistingLocation.WeatherFingerprint</c> as the Admin reviewed it; required with <see cref="FromLocationId"/>.</summary>
    [StringLength(128)]
    public string? ExpectedLocationFingerprint { get; set; }

    [Required]
    public bool? ForecastEnabled { get; set; }

    [Required]
    public bool? HistoryEnabled { get; set; }

    /// <summary>Scheduled forecast refresh; meaningful only with <see cref="ForecastEnabled"/>.</summary>
    [Required]
    public bool? IsTracked { get; set; }

    /// <summary>The feed switches (issue #696): null means off.</summary>
    public bool? AlertsEnabled { get; set; }
    public bool? SunEnabled { get; set; }
    public bool? MoonEnabled { get; set; }
    public bool? AirQualityEnabled { get; set; }

    /// <summary>Hourly measured history (issue #724): null means off; on needs <see cref="HistoryEnabled"/>.</summary>
    public bool? HourlyHistoryEnabled { get; set; }

    /// <summary>
    /// <see langword="null"/>: one ongoing window from the create date − 1 year, stored whatever
    /// <see cref="HistoryEnabled"/> says. No attribute: every rule is <see cref="WeatherHistoryWindowRules"/>.
    /// </summary>
    public List<WeatherHistoryWindowDto>? HistoryWindows { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var anyCoordinate = Latitude is not null || Longitude is not null || TimeZoneId is not null || AltitudeMeters is not null;
        if (FromLocationId is not null)
        {
            if (anyCoordinate)
            {
                yield return new ValidationResult(
                    "Give coordinates or a place to copy them from, not both.", [nameof(FromLocationId)]);
            }

            if (string.IsNullOrEmpty(ExpectedLocationFingerprint))
            {
                yield return new ValidationResult(
                    "Review the place's position before copying it.", [nameof(ExpectedLocationFingerprint)]);
            }
        }
        else
        {
            if (Latitude is null || Longitude is null || string.IsNullOrWhiteSpace(TimeZoneId))
            {
                yield return new ValidationResult(
                    "Give the latitude, longitude and time zone, or a place to copy them from.", [nameof(Latitude)]);
            }

            if (string.IsNullOrWhiteSpace(Name))
            {
                yield return new ValidationResult("Give the weather point a name.", [nameof(Name)]);
            }
        }

        foreach (var result in WeatherPointValidation.Common(TimeZoneId, HistoryWindows, HistoryEnabled == true, validationContext))
        {
            yield return result;
        }
    }

    /// <summary>Redacted: the name and coordinates may describe a home.</summary>
    public override string ToString() => nameof(NewWeatherPoint) + " { (redacted) }";
}

/// <summary>
/// <c>PUT /api/weather/points/{weatherPointId}</c> (issue #387 §5 endpoint 5). Not an upsert. A changed rounded
/// position, altitude or time zone starts a new site version.
/// </summary>
public sealed record UpdateWeatherPoint : IValidatableObject
{
    [Required]
    [StringLength(WeatherRules.PointNameMaxLength)]
    public string? Name { get; set; }

    [Required]
    [Range(WeatherRules.LatitudeMin, WeatherRules.LatitudeMax)]
    public decimal? Latitude { get; set; }

    [Required]
    [Range(WeatherRules.LongitudeMin, WeatherRules.LongitudeMax)]
    public decimal? Longitude { get; set; }

    /// <summary>Null means no altitude, so MET derives it — the same meaning as on create.</summary>
    [Range(LocationRules.AltitudeMin, LocationRules.AltitudeMax)]
    public int? AltitudeMeters { get; set; }

    [Required]
    [StringLength(64)]
    public string? TimeZoneId { get; set; }

    [Required]
    public bool? ForecastEnabled { get; set; }

    [Required]
    public bool? HistoryEnabled { get; set; }

    [Required]
    public bool? IsTracked { get; set; }

    /// <summary><see langword="null"/> keeps the stored set; an array replaces it whole.</summary>
    public List<WeatherHistoryWindowDto>? HistoryWindows { get; set; }

    /// <summary>
    /// The feed switches (issue #696 §5.4). <see langword="null"/> keeps the stored value: a deliberate exception to
    /// this PUT's full-replacement contract, so a client that predates the feeds keeps working.
    /// </summary>
    public bool? AlertsEnabled { get; set; }
    public bool? SunEnabled { get; set; }
    public bool? MoonEnabled { get; set; }
    public bool? AirQualityEnabled { get; set; }

    /// <summary>
    /// Hourly measured history (issue #724). <see langword="null"/> keeps the stored value, like the feed switches.
    /// Turning it on needs the resulting <see cref="HistoryEnabled"/> and room under the tracked-points cap.
    /// </summary>
    public bool? HourlyHistoryEnabled { get; set; }

    [Required]
    public Guid? SettingsVersion { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Name is not null && string.IsNullOrWhiteSpace(Name))
        {
            yield return new ValidationResult("Give the weather point a name.", [nameof(Name)]);
        }

        foreach (var result in WeatherPointValidation.Common(TimeZoneId, HistoryWindows, HistoryEnabled == true, validationContext))
        {
            yield return result;
        }
    }

    /// <summary>Redacted: the name and coordinates may describe a home.</summary>
    public override string ToString() => nameof(UpdateWeatherPoint) + " { (redacted) }";
}

/// <summary>The rules both point writes share.</summary>
internal static class WeatherPointValidation
{
    public static IEnumerable<ValidationResult> Common(string? timeZoneId, List<WeatherHistoryWindowDto>? windows, bool historyEnabled,
        IServiceProvider? services = null)
    {
        if (!string.IsNullOrWhiteSpace(timeZoneId) && !IanaTimeZones.IsValid(timeZoneId))
        {
            yield return new ValidationResult("The time zone must be an IANA time zone, e.g. Europe/Oslo.", ["TimeZoneId"]);
        }

        // Null keeps the stored set (PUT) or takes the default (POST); only a sent array is checked here. An empty
        // stored set with history turned on is resolved by the service, which stores the default window.
        if (windows is not null)
        {
            // The host's clock where one is registered, so the today + 730 edge can be pinned with a fake one.
            var clock = services?.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System;
            var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            foreach (var violation in WeatherHistoryWindowRules.Validate(windows, today, historyEnabled))
            {
                yield return WeatherHistoryWindowRules.ToValidationResult(violation, today);
            }
        }
    }
}

/// <summary>One advisory on a point or link write (issue #387 §8). The message never names a place or a coordinate.</summary>
public sealed record WeatherAdvisory
{
    public WeatherAdvisoryCode Code { get; set; }
    public string Message { get; set; } = string.Empty;
}

/// <summary>The <c>PUT /api/weather/points/{weatherPointId}</c> response.</summary>
public sealed record WeatherPointUpdateResult
{
    public ExistingWeatherPoint Point { get; set; } = new();
    public IReadOnlyList<WeatherAdvisory> Warnings { get; set; } = [];
}

/// <summary>
/// One place a point serves (issue #665 §5.4): the point is that place's nearest forecast or history point within
/// the cutoff. Id, name, whole-km distance and which kinds it serves. Never an address or coordinates.
/// </summary>
public sealed record WeatherPointNearbyLocation
{
    public Guid LocationId { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool Archived { get; set; }
    public int DistanceKm { get; set; }
    public bool ServesForecast { get; set; }
    public bool ServesHistory { get; set; }

    public override string ToString() => nameof(WeatherPointNearbyLocation) + " { (redacted) }";
}

/// <summary><c>GET /api/weather/points/{weatherPointId}/nearby-locations</c> (issue #665 §5.4).</summary>
public sealed record WeatherPointNearbyLocations
{
    public IReadOnlyList<WeatherPointNearbyLocation> Items { get; set; } = [];

    /// <summary>More places matched than <see cref="Limit"/>; the nearest are returned.</summary>
    public bool Truncated { get; set; }

    /// <summary>The server cap, so the client never copies it.</summary>
    public int Limit { get; set; }

    /// <summary>The effective cutoff this read used.</summary>
    public int MaxDistanceKm { get; set; }
}

/// <summary><c>GET /api/weather/points/options</c>'s query.</summary>
public sealed class WeatherPointOptionsQuery
{
    /// <summary>Sort by distance from this place (then truncate); needs <c>locations.read</c>.</summary>
    public Guid? NearLocationId { get; set; }
}

/// <summary>One picker entry (issue #387 §5 endpoint 9). No coordinates, no site, no schedule.</summary>
public sealed record WeatherPointOption
{
    public Guid WeatherPointId { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool ForecastEnabled { get; set; }
    public bool HistoryEnabled { get; set; }
    public bool AlertsEnabled { get; set; }
    public bool SunEnabled { get; set; }
    public bool MoonEnabled { get; set; }
    public bool AirQualityEnabled { get; set; }

    /// <summary>Whole kilometres from <c>nearLocationId</c>; null without it or when that place has no coordinates.</summary>
    public int? DistanceKm { get; set; }

    /// <summary>The oldest stored day with a measured half (issue #710 §5.2); null when none.</summary>
    public DateOnly? MeasuredFrom { get; set; }

    /// <summary>The newest stored day with a measured half; null when none.</summary>
    public DateOnly? MeasuredThrough { get; set; }

    /// <summary>
    /// The oldest stored day in any history store — a measured day, a fetched sun or moon half up to the point's local
    /// today, an air-quality hour up to now — as a row bound (site ownership is not applied); null when none.
    /// </summary>
    public DateOnly? HistoryFrom { get; set; }

    /// <summary>The newest such day; never a forward astronomy row or a future air-quality hour.</summary>
    public DateOnly? HistoryThrough { get; set; }
}

public sealed record WeatherPointOptions
{
    public IReadOnlyList<WeatherPointOption> Points { get; set; } = [];

    /// <summary>The household default, when it is one of the selectable points; else null.</summary>
    public Guid? HouseholdDefaultPointId { get; set; }
}

public sealed record WeatherRefreshResult
{
    /// <summary>Whether the forecast was fetched; it says nothing about the feeds.</summary>
    public bool Fetched { get; set; }

    /// <summary>The enabled alert and air-quality feeds made due for the next tick (issue #696 §5.4).</summary>
    public int FeedsQueued { get; set; }

    public DateTime? IssuedAtUtc { get; set; }
    public WeatherFetchFailureKind? ForecastFailureKind { get; set; }
}

public sealed record WeatherPreferences
{
    public WeatherPointRef? DefaultPoint { get; set; }
    public WeatherPointRef? HouseholdDefaultPoint { get; set; }
}

/// <summary><c>PUT /api/weather/preferences</c>. Takes no user id: the caller's own row only.</summary>
public sealed record UpdateWeatherPreferences
{
    public Guid? DefaultPointId { get; set; }
}
