using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Serialization;
using Odyssey.Dtos.Locations;

namespace Odyssey.Dtos.Weather;

/// <summary>One effective forecast step (§3 Day composition).</summary>
public sealed record WeatherStep
{
    public DateTime TimeUtc { get; set; }
    public int PeriodHours { get; set; }
    public DateTime IssuedAtUtc { get; set; }
    public string? SymbolCode { get; set; }
    public decimal? AirTemperatureC { get; set; }
    public decimal? PrecipitationMm { get; set; }
    public decimal? PrecipitationProbabilityPct { get; set; }
    public decimal? WindSpeedMps { get; set; }
    public decimal? WindGustMps { get; set; }
    public decimal? WindFromDirectionDeg { get; set; }
    public decimal? RelativeHumidityPct { get; set; }
    public decimal? CloudAreaFractionPct { get; set; }
    public decimal? AirPressureHpa { get; set; }
    public decimal? UvIndexClearSky { get; set; }
    public decimal? TempMinC { get; set; }
    public decimal? TempMaxC { get; set; }

    /// <summary>
    /// The step's start in the point's own clock, with its offset at that instant. Filled only by the hourly read's
    /// day mode (issue #414) and omitted from every other response, whose wire shape is unchanged.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LocalStart { get; set; }

    /// <summary>The step's end (<see cref="TimeUtc"/> + <see cref="PeriodHours"/>) in the point's clock; day mode only.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LocalEnd { get; set; }
}

/// <summary>
/// The point-local date a day-mode hourly read answered (issue #414). <see cref="FromUtc"/>, <see cref="ToUtc"/> and
/// <see cref="LengthHours"/> are filled only for a date inside the forecast window; an out-of-range date never has its
/// bounds computed.
/// </summary>
public sealed record WeatherHourlyDay
{
    public DateOnly Date { get; set; }
    public bool IsToday { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }

    /// <summary>23, 24 or 25 on most days; 23.5 or 24.5 where DST shifts by half an hour.</summary>
    public decimal? LengthHours { get; set; }
}

public sealed record WeatherDayForecast
{
    public string? SymbolCode { get; set; }
    public decimal? MinTempC { get; set; }
    public decimal? MaxTempC { get; set; }
    public decimal? PrecipitationMm { get; set; }
    public decimal? MeanWindSpeedMps { get; set; }
    public decimal? MaxWindGustMps { get; set; }

    /// <summary>The day's dominant wind direction, degrees FROM; null when no direction dominates.</summary>
    public decimal? WindFromDirectionDeg { get; set; }
    public decimal? MeanRelativeHumidityPct { get; set; }
    public decimal? MeanAirPressureHpa { get; set; }

    /// <summary>The day's highest clear-sky UV index; null where the forecast carries none.</summary>
    public decimal? MaxUvIndexClearSky { get; set; }
    public int CoverageHours { get; set; }
    public DateTime? IssuedAtUtc { get; set; }
}

public sealed record WeatherDayObserved
{
    public decimal? MinTempC { get; set; }
    public decimal? MaxTempC { get; set; }
    public decimal? MeanTempC { get; set; }
    public decimal? PrecipitationMm { get; set; }
    public decimal? MeanWindSpeedMps { get; set; }
    public decimal? MaxWindGustMps { get; set; }

    /// <summary>
    /// The day's mean cloud cover, 0–100 % (Frost reports oktas; one okta is 12.5 %). Null where no station in
    /// reach measures cloud. The client derives a dry measured day's sky from it.
    /// </summary>
    public decimal? MeanCloudCoverPct { get; set; }
    public DateTime? FetchedAtUtc { get; set; }
}

/// <summary>One local date: the forecast half and the measured half, either of which may be absent.</summary>
public sealed record WeatherDaySummary
{
    public DateOnly Date { get; set; }
    public WeatherDayForecast? Forecast { get; set; }
    public WeatherDayObserved? Observed { get; set; }
}

public sealed record WeatherCurrentResponse
{
    public WeatherPointRef? Point { get; set; }
    public WeatherStatus Status { get; set; }

    /// <summary>Where the place came from (issue #380 §5.8); omitted when nothing resolved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom { get; set; }
    public bool Stale { get; set; }
    public WeatherStep? Step { get; set; }
    public WeatherDaySummary? Today { get; set; }
    public WeatherAttribution Attribution { get; set; } = WeatherAttribution.MetNorway;
}

public sealed record WeatherHourlyResponse
{
    public WeatherPointRef? Point { get; set; }
    public WeatherStatus Status { get; set; }

    /// <summary>Where the place came from (issue #380 §5.8); omitted when nothing resolved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom { get; set; }
    public bool Stale { get; set; }

    /// <summary>The day a day-mode read answered; omitted in range mode and when nothing resolved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherHourlyDay? Day { get; set; }

    public IReadOnlyList<WeatherStep> Steps { get; set; } = [];
    public WeatherAttribution Attribution { get; set; } = WeatherAttribution.MetNorway;
}

/// <summary>
/// What measured history is stored for a point, independent of the requested range, so a caller holding
/// only <c>weather.read</c> can page through it without the Admin row.
/// </summary>
public sealed record WeatherHistoryBounds
{
    /// <summary>The oldest stored local date with a measured half; null when none is stored.</summary>
    public DateOnly? MeasuredFrom { get; set; }

    /// <summary>The newest stored local date with a measured half; null when none is stored.</summary>
    public DateOnly? MeasuredThrough { get; set; }

    /// <summary>
    /// False only once every measure group has been looked up and none found a station. A position never
    /// looked up yet — Frost not configured, the Worker not run, a fresh move — reads as true, so it is never
    /// reported as having no station when nobody has asked.
    /// </summary>
    public bool HasObservationStation { get; set; }

    /// <summary>
    /// The station each measure group is measured at, one entry per group looked up so far (none before the
    /// first lookup). An entry with no <see cref="WeatherStationRef.Name"/> is a group with no station in reach.
    /// </summary>
    public IReadOnlyList<WeatherStationRef> Stations { get; set; } = [];

    /// <summary>
    /// Only on a <c>resolution=Hour</c> history read (issue #724 §5): the station each group's returned hours came from,
    /// one entry per distinct (group, station, site). Omitted everywhere else.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WeatherHourlyStationRef>? HourlyStations { get; set; }

    /// <summary>
    /// Whether measured history can be fetched at all: a MET contact address and a Frost client ID are both
    /// set. Lets the client say why nothing is measured instead of promising it will arrive.
    /// </summary>
    public bool ObservationsConfigured { get; set; }
}

/// <summary>The kinds of measured values, each fetched from its own nearest suitable station.</summary>
public enum WeatherMeasureGroup
{
    /// <summary>Daily mean, minimum and maximum air temperature.</summary>
    Temperature = 0,

    /// <summary>Daily precipitation, 06:00 to 06:00 UTC.</summary>
    Precipitation = 1,

    /// <summary>Daily mean wind speed and strongest gust.</summary>
    Wind = 2,

    /// <summary>
    /// Daily mean cloud cover. Only used to tell a dry measured day's sky (clear, fair, partly cloudy, cloudy);
    /// it has no chart of its own.
    /// </summary>
    Cloud = 3,
}

/// <summary>
/// Where one measure group comes from: a public MET Norway station's name and its distance from the weather
/// position, rounded to whole kilometres. No name means no station in reach — <see cref="MaxDistanceKm"/>
/// says how far was searched.
/// </summary>
public sealed record WeatherStationRef
{
    [EnumDataType(typeof(WeatherMeasureGroup))]
    public WeatherMeasureGroup Group { get; set; }

    [StringLength(WeatherRules.StationNameMaxLength)]
    public string? Name { get; set; }

    public int? DistanceKm { get; set; }

    public int MaxDistanceKm { get; set; }
}

/// <summary>
/// One measure group's station on the Admin point read (issue #657 §5.1): the <see cref="WeatherStationRef"/> fields,
/// plus the MET station id and, from the station catalogue, the municipality and position. <see cref="StationId"/>
/// is null exactly when <see cref="Name"/> is; the position and municipality are null until the catalogue describes
/// the station.
/// </summary>
public sealed record WeatherPointStation
{
    [EnumDataType(typeof(WeatherMeasureGroup))]
    public WeatherMeasureGroup Group { get; set; }

    [StringLength(WeatherRules.StationNameMaxLength)]
    public string? Name { get; set; }

    public int? DistanceKm { get; set; }

    public int MaxDistanceKm { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? StationId { get; set; }

    [StringLength(WeatherRules.StationMunicipalityMaxLength)]
    public string? Municipality { get; set; }

    [Range(-90, 90)]
    public decimal? Latitude { get; set; }

    [Range(-180, 180)]
    public decimal? Longitude { get; set; }

    /// <summary>The height the station was chosen on (the point's station row).</summary>
    public int? AltitudeMeters { get; set; }
}

/// <summary>
/// Which station measured each group on one measured day (issue #657 §5.2). Present for every measured day; a null
/// id means the group had no station that day.
/// </summary>
public sealed record WeatherObservedDayStations
{
    public DateOnly Date { get; set; }

    /// <summary>The point's site version the day was measured for.</summary>
    public int SiteVersion { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? TemperatureStationId { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? PrecipitationStationId { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? WindStationId { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? CloudStationId { get; set; }
}

/// <summary>
/// A station named by <see cref="WeatherDailyResponse.ObservedDayStations"/>, for one site version (issue #657 §5.2):
/// the catalogue's metadata and the whole-km distance from that site version's position. Everything but the id and
/// the version is null while the catalogue has not described the station (the name may still come from the point).
/// </summary>
public sealed record WeatherHistoryStation
{
    [StringLength(WeatherRules.StationIdMaxLength)]
    public string StationId { get; set; } = string.Empty;

    public int SiteVersion { get; set; }

    [StringLength(WeatherRules.StationNameMaxLength)]
    public string? Name { get; set; }

    [StringLength(WeatherRules.StationMunicipalityMaxLength)]
    public string? Municipality { get; set; }

    [Range(-90, 90)]
    public decimal? Latitude { get; set; }

    [Range(-180, 180)]
    public decimal? Longitude { get; set; }

    public int? AltitudeMeters { get; set; }

    public int? DistanceKm { get; set; }
}

public sealed record WeatherDailyResponse
{
    public WeatherPointRef? Point { get; set; }
    public WeatherStatus Status { get; set; }

    /// <summary>Where the place came from (issue #380 §5.8); omitted when nothing resolved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom { get; set; }
    public bool Stale { get; set; }
    public IReadOnlyList<WeatherDaySummary> Days { get; set; } = [];

    /// <summary>Null when no point resolved or the range is out of range; otherwise always filled.</summary>
    public WeatherHistoryBounds? History { get; set; }

    /// <summary>One entry per measured day among <see cref="Days"/>, in date order (issue #657 §5.2).</summary>
    public IReadOnlyList<WeatherObservedDayStations> ObservedDayStations { get; set; } = [];

    /// <summary>One entry per distinct (station id, site version) named by <see cref="ObservedDayStations"/>.</summary>
    public IReadOnlyList<WeatherHistoryStation> ObservationStations { get; set; } = [];

    public WeatherAttribution Attribution { get; set; } = WeatherAttribution.MetNorway;
}

/// <summary>Binding model for the optional <c>weatherPointId</c> every weather read takes.</summary>
public sealed class WeatherPointQuery
{
    public Guid? WeatherPointId { get; set; }
}

/// <summary>
/// <c>GET /api/weather/hourly</c>, in one of two modes. Range mode: <c>fromUtc</c> and <c>toUtc</c>, with
/// <c>toUtc &gt; fromUtc</c> and a span of at most 10 days. Day mode (issue #414): <c>date</c>, a point-local
/// <c>yyyy-MM-dd</c>, alone.
/// </summary>
public sealed class WeatherHourlyQuery : IValidatableObject
{
    private const string DateFormat = "yyyy-MM-dd";

    public Guid? WeatherPointId { get; set; }

    public DateTime? FromUtc { get; set; }

    public DateTime? ToUtc { get; set; }

    /// <summary>
    /// The point-local date for day mode. A string, not a <see cref="DateOnly"/>, so exactly one spelling of a date
    /// is accepted: ASCII digits only and no trailing newline, which the default binder would let through.
    /// </summary>
    [RegularExpression(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}\z", ErrorMessage = "date must be a calendar date written yyyy-MM-dd.")]
    public string? Date { get; set; }

    /// <summary>
    /// The parsed <see cref="Date"/>. A method rather than a property, so model binding never binds it and the
    /// OpenAPI document never lists it — this project references no ASP.NET Core type that could say so.
    /// </summary>
    public bool TryGetDate(out DateOnly date) =>
        DateOnly.TryParseExact(Date, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var result in ModeErrors())
        {
            yield return result;
        }
    }

    /// <summary>
    /// Which mode the query is in, and why it is malformed if it is in neither. Shared by model validation and the
    /// service's own re-check, so a caller that skips the HTTP pipeline meets the same rules.
    /// </summary>
    public IEnumerable<ValidationResult> ModeErrors()
    {
        if (Date is not null)
        {
            if (FromUtc is not null || ToUtc is not null)
            {
                yield return new ValidationResult("Use either date or fromUtc/toUtc, not both.", [nameof(Date)]);
            }
            else if (!TryGetDate(out _))
            {
                yield return new ValidationResult("date must be a calendar date written yyyy-MM-dd.", [nameof(Date)]);
            }

            yield break;
        }

        if (FromUtc is null && ToUtc is null)
        {
            yield return new ValidationResult("fromUtc and toUtc are required unless date is given.", [nameof(FromUtc)]);
            yield break;
        }

        if (FromUtc is null)
        {
            yield return new ValidationResult("fromUtc is required with toUtc.", [nameof(FromUtc)]);
            yield break;
        }

        if (ToUtc is null)
        {
            yield return new ValidationResult("toUtc is required with fromUtc.", [nameof(ToUtc)]);
            yield break;
        }

        if (ToUtc <= FromUtc)
        {
            yield return new ValidationResult("toUtc must be after fromUtc.", [nameof(ToUtc)]);
        }
        else if (ToUtc - FromUtc > TimeSpan.FromDays(WeatherRules.HourlyMaxDays))
        {
            yield return new ValidationResult(
                $"The window may span at most {WeatherRules.HourlyMaxDays} days.", [nameof(ToUtc)]);
        }
    }
}

/// <summary><c>GET /api/weather/daily</c>: <c>to ≥ from</c>, span ≤ <see cref="WeatherRules.DailyMaxDays"/> days.</summary>
public sealed class WeatherDailyQuery : IValidatableObject
{
    public Guid? WeatherPointId { get; set; }

    [Required]
    public DateOnly? From { get; set; }

    [Required]
    public DateOnly? To { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (From is { } from && To is { } to)
        {
            if (to < from)
            {
                yield return new ValidationResult("to must not be before from.", [nameof(To)]);
            }
            else if (to.DayNumber - from.DayNumber + 1 > WeatherRules.DailyMaxDays)
            {
                yield return new ValidationResult(
                    $"The range may span at most {WeatherRules.DailyMaxDays} days.", [nameof(To)]);
            }
        }
    }
}
