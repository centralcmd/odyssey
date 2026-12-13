using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Odyssey.Dtos.Journal;

/// <summary>Who supplied a stored weather row. <c>0</c> is a permanent hole; an ordinal is never reused.</summary>
public enum WeatherProvider
{
    MetNorway = 1,
}

/// <summary>Why the last fetch of a kind failed (issue #348 §4). Serialized by name on the wire.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherFetchFailureKind>))]
public enum WeatherFetchFailureKind
{
    Timeout = 1,
    ProviderRejected = 2,
    RateLimited = 3,
    ProviderError = 4,
    MalformedPayload = 5,
    NotConfigured = 6,
    ResponseTooLarge = 7,

    /// <summary>The provider does not cover the position (air quality outside Norway, issue #696 §9).</summary>
    OutsideCoverage = 8,
}

/// <summary>The outcome every weather read reports beside its data (§5).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherStatus>))]
public enum WeatherStatus
{
    Ok = 1,
    NoPlace = 2,
    NoData = 3,
    NotConfigured = 4,
    OutOfRange = 5,
    WeatherDisabled = 6,

    /// <summary>
    /// The item's place has coordinates and no eligible weather point is within <c>WeatherNearestMaxDistanceKm</c>
    /// (issue #665 §3.2): no point, no data and no fallback to a default.
    /// </summary>
    NoNearbyPoint = 7,
}

/// <summary>
/// Which step of the resolution order picked the point a weather read used (issue #665 §3.2): an explicit
/// <c>?weatherPointId</c>, the point nearest the event's or entry's place, the caller's preference, or the
/// household default. Absent when nothing resolved. Serialized by name.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherResolvedFrom>))]
public enum WeatherResolvedFrom
{
    Explicit = 1,

    /// <summary>Retired with the manual place→point link (issue #665); never emitted. The ordinal stays reserved.</summary>
    Linked = 2,
    Preferred = 3,
    Household = 4,

    /// <summary>The eligible point nearest the item's place, within the cutoff (issue #665).</summary>
    Nearest = 5,
}

/// <summary>
/// How an item's place matched a weather point (issue #665 §5.2): <c>Nearest</c> when either data kind matched,
/// <c>NoCoordinates</c> when the place has no position, <c>NoneWithinRange</c> when no eligible point is close
/// enough. Serialized by name.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherPlaceMatch>))]
public enum WeatherPlaceMatch
{
    Nearest = 1,
    NoCoordinates = 2,
    NoneWithinRange = 3,
}

/// <summary>
/// What a purge deletes (issue #387 §5 endpoints 7–8). Stored on the point beside its fence
/// (<c>WeatherPoints.PurgeMode</c>), so a resumed purge knows which one it was: an interrupted full delete may
/// only be completed by another full delete. The ordinals are a persistence contract.
/// </summary>
public enum WeatherPurgeMode
{
    /// <summary>Every row of the point, the point itself included.</summary>
    Full = 0,

    /// <summary>
    /// Only the measured data — the observations, the measured half of each day (a day with no forecast half
    /// goes entirely), the resolved stations and the schedule's observation markers. The forecast runs, the
    /// sites, the schedule and the point stay; the final transaction lifts the fence.
    /// </summary>
    HistoryOnly = 1,
}

[JsonConverter(typeof(JsonStringEnumConverter<WeatherTrackingSuspendedReason>))]
public enum WeatherTrackingSuspendedReason
{
    CapReached = 1,
}

public enum WeatherPointSortBy
{
    Name,
    EnabledAt,

    /// <summary>Retired with the manual link (issue #665 §5.5): a request naming it is a <c>400</c> keyed <c>sortBy</c>.</summary>
    LinkedLocationCount,
}

/// <summary>
/// A non-blocking advisory on a weather-point write (issue #387 §8). Computed after the write commits; never
/// changes the status code. Serialized by name.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherAdvisoryCode>))]
public enum WeatherAdvisoryCode
{
    /// <summary>The place and the point's current site keep different time zones; weather days are in the point's.</summary>
    TimeZoneMismatch = 1,

    /// <summary>Retired with the manual link (issue #665); never emitted. The name stays reserved.</summary>
    NoLocationCoordinates = 2,

    /// <summary>Retired with the manual link (issue #665); never emitted. The name stays reserved.</summary>
    PointNotSelectable = 3,

    /// <summary>Retired with the manual link (issue #665 §5.5); never emitted. The name stays reserved.</summary>
    LinkedLocationsFollowMove = 4,
}

/// <summary>
/// The shared limits and rules of the weather contract — one declaration named by the DTO attributes, the
/// services, the settings descriptors and the client (issue #348).
/// </summary>
public static partial class WeatherRules
{
    public const int StationIdMaxLength = 32;
    public const int StationNameMaxLength = 128;

    /// <summary>A station's municipality as Frost names it (issue #657 §4).</summary>
    public const int StationMunicipalityMaxLength = 100;

    /// <summary>
    /// The shape of a Frost station id, <c>SN</c> and 1–12 digits (issue #657 §8, S#3). The migrations and the
    /// catalogue fill name the same pattern in SQL (<c>REGEXP BINARY</c>), so it stays one literal here.
    /// </summary>
    public const string StationIdPattern = "^SN[0-9]{1,12}$";

    /// <summary>
    /// Whether <paramref name="stationId"/> is a Frost station id. Applied wherever an id enters from Frost, so a
    /// provider-supplied value can never shape an outbound URL or a stored key.
    /// </summary>
    public static bool IsStationId(string? stationId) =>
        stationId is { Length: > 2 and <= StationIdMaxLength } && StationId().IsMatch(stationId);

    // \z rather than $: a .NET $ also matches before a trailing newline.
    [GeneratedRegex(@"\ASN[0-9]{1,12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex StationId();

    /// <summary>
    /// How far a station may be for each measure group. They differ because the measures do: temperature holds
    /// over tens of kilometres on level ground, precipitation is local (showers especially) and MET's gauges are
    /// dense, and wind stations are few — mostly airports and the coast. Cloud cover is a regional measure taken
    /// at fewer stations still, so it reaches farthest.
    /// </summary>
    public static double StationMaxDistanceKm(WeatherMeasureGroup group) => group switch
    {
        WeatherMeasureGroup.Precipitation => 15,
        WeatherMeasureGroup.Wind => 30,
        WeatherMeasureGroup.Cloud => 50,
        _ => 25,
    };

    /// <summary>
    /// A temperature station may differ in height from the place by at most this much: temperature falls about
    /// 0.65 °C per 100 m, so a near station 400 m higher describes the place worse than a farther one level with
    /// it. Applied only when both heights are known.
    /// </summary>
    public const int TemperatureStationMaxHeightDifferenceMeters = 300;
    public const int SymbolCodeMaxLength = 48;
    public const int ContactMaxLength = 254;

    /// <summary>Weather positions are stored and sent to 3 decimal places (≈ 100 m).</summary>
    public const int CoordinateScale = 3;

    public const int HourlyMaxDays = 10;

    /// <summary>
    /// The furthest point-local date the hourly read's day mode answers, counted from the point's today (issue #414):
    /// today plus nine is the tenth calendar day, the last one the 10-day horizon reaches. The server's range check
    /// and the client's day strip both read this one constant.
    /// </summary>
    public const int DayModeMaxDaysAhead = HourlyMaxDays - 1;

    /// <summary>A year, leap day included — what the temperature history's longest window and a custom range need.</summary>
    public const int DailyMaxDays = 366;

    /// <summary>
    /// The most ids one event or entry weather batch read takes (issue #430 §5.2). The API client splits a longer
    /// list into requests of this size, so no caller restates it.
    /// </summary>
    public const int BatchMaxIds = 50;

    /// <summary>A timed event's weather covers at most this many hours from its start (issue #430 §3.2.7).</summary>
    public const int EventMaxHours = 24;

    /// <summary>An all-day event's weather covers at most this many days from its first (issue #430 §5.1).</summary>
    public const int AllDayMaxDays = 31;

    /// <summary>The one message a malformed batch <c>ids</c> list gets, keyed <c>ids</c>; it echoes no value.</summary>
    public const string BatchIdsMessage = "ids must be 1 to 50 GUIDs.";
    public const int OptionsMax = 200;

    /// <summary>A weather point's name (issue #387 §8). Converted points inherit a location name (≤ 100).</summary>
    public const int PointNameMaxLength = 256;

    /// <summary>
    /// The coordinate bounds a weather point's <c>[Range]</c> attributes and the client's coordinate field name
    /// (issue #388 §8), so the two cannot drift.
    /// </summary>
    public const double LatitudeMin = -90;
    public const double LatitudeMax = 90;
    public const double LongitudeMin = -180;
    public const double LongitudeMax = 180;

    /// <summary>
    /// The one coordinate rounding weather uses: 3 decimals (≈ 100 m), away from zero. Here rather than in
    /// <c>Odyssey.Core</c> so the WASM client's position preview and "moved" check name the same symbol the
    /// server's snapshot does — a client copy of the rule is how the two would drift.
    /// </summary>
    public static decimal RoundCoordinate(decimal value) =>
        Math.Round(value, CoordinateScale, MidpointRounding.AwayFromZero);

    /// <summary>
    /// The opaque value enable and apply send back (amendment 2): exactly the fields weather copies — the
    /// rounded position, the altitude and the time zone — so a rename never conflicts, while a coordinate or
    /// time-zone change always does.
    /// </summary>
    /// <summary>
    /// The fingerprint of a place with no coordinates (issue #380). It never matches a reviewed position, so
    /// the server refuses rather than turning weather on for a place it cannot locate.
    /// </summary>
    public const string NoCoordinatesFingerprint = "v1:none";

    public static string Fingerprint(decimal latitude, decimal longitude, int? altitudeMeters, string timeZoneId) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"v1:{RoundCoordinate(latitude):0.000}:{RoundCoordinate(longitude):0.000}:{altitudeMeters?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}:{timeZoneId}");

    /// <summary>True when a live position no longer matches the site weather is using.</summary>
    public static bool Moved(
        decimal latitude, decimal longitude, int? altitudeMeters, string timeZoneId,
        decimal siteLatitude, decimal siteLongitude, int? siteAltitudeMeters, string siteTimeZoneId) =>
        RoundCoordinate(latitude) != siteLatitude
        || RoundCoordinate(longitude) != siteLongitude
        || altitudeMeters != siteAltitudeMeters
        || !string.Equals(timeZoneId, siteTimeZoneId, StringComparison.Ordinal);

    /// <summary>The earliest date measured history may start from.</summary>
    public static readonly DateOnly HistoryFloor = new(1950, 1, 1);

    /// <summary>How far ahead of today a history window may start or end (issue #436 §8 rule 4).</summary>
    public const int HistoryWindowMaxDaysAhead = 730;

    /// <summary>
    /// The <c>WeatherUserAgentContact</c> shape (§11): empty (not configured), or one email address or an
    /// absolute <c>https://</c> URL — printable ASCII only, since it is sent in the <c>User-Agent</c> header,
    /// where a CR/LF would split the header. Returns <see langword="null"/> when valid, else the message.
    /// Shared by the server's settings descriptor and the client's settings page, so the two cannot drift.
    /// </summary>
    public static string? ValidateContact(string value)
    {
        if (value.Length == 0)
        {
            return null;
        }

        if (value.Length > ContactMaxLength)
        {
            return $"Must be {ContactMaxLength} characters or fewer.";
        }

        foreach (var c in value)
        {
            if (c < 0x20 || c > 0x7E)
            {
                return "Use printable ASCII only — no line breaks or accented letters.";
            }
        }

        if (value.Contains(' ', StringComparison.Ordinal))
        {
            return "Enter an email address or a full https:// URL.";
        }

        if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.Host.Contains('.', StringComparison.Ordinal)
            && string.IsNullOrEmpty(uri.UserInfo))
        {
            return null;
        }

        var at = value.IndexOf('@', StringComparison.Ordinal);
        if (at > 0 && at == value.LastIndexOf('@') && value.IndexOf('.', at) > at + 1 && !value.EndsWith('.')
            && value.IndexOfAny([',', '<', '>', '(', ')', ';', ':', '\\', '"', '[', ']']) < 0)
        {
            return null;
        }

        return "Enter an email address or a full https:// URL.";
    }

    /// <summary><c>WeatherDefaultPointId</c> shape: empty, or a GUID. Selectability is checked server-side.</summary>
    public static string? ValidateDefaultPointId(string value) =>
        value.Length == 0 || Guid.TryParse(value, out _) ? null : "Choose a weather point from the list.";
}

/// <summary>MET Norway's attribution, carried on every weather response (§5).</summary>
public sealed record WeatherAttribution
{
    public string Text { get; set; } = "Weather data from MET Norway";
    public string License { get; set; } = "NLOD 2.0 / CC BY 4.0";
    public string Url { get; set; } = "https://api.met.no/";

    /// <summary>A fresh copy each time: the properties are settable, so one shared instance could be changed for every response.</summary>
    public static WeatherAttribution MetNorway => new();
}

/// <summary>The only point shape a weather read embeds (issue #387): no coordinates, no site.</summary>
public sealed record WeatherPointRef
{
    public Guid WeatherPointId { get; set; }
    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// The weather a place uses, as <c>ExistingLocation.Weather</c> carries it (issue #665 §5.2): how it matched, the
/// cutoff that applied, and the nearest forecast point and history point (the same point may fill both). Computed at
/// read time; nothing is stored on the place.
/// </summary>
public sealed record LocationWeather
{
    public WeatherPlaceMatch PlaceMatch { get; set; }

    /// <summary>The effective <c>WeatherNearestMaxDistanceKm</c> this read used — the client never copies it.</summary>
    public int MaxDistanceKm { get; set; }

    /// <summary>The nearest point with its forecast on, within the cutoff; null when none.</summary>
    public MatchedWeatherPoint? Forecast { get; set; }

    /// <summary>The nearest point with history on or measured days stored, within the cutoff; null when none.</summary>
    public MatchedWeatherPoint? History { get; set; }
}

/// <summary>
/// One point a place matched (issue #665 §5.2): id, name, whole-km distance, the point's two switches, whether a
/// measured day is stored, and whether its current site keeps a different time zone from the place. No coordinates.
/// </summary>
public sealed record MatchedWeatherPoint
{
    public Guid WeatherPointId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int DistanceKm { get; set; }
    public bool ForecastEnabled { get; set; }
    public bool HistoryEnabled { get; set; }
    public bool HasStoredHistory { get; set; }
    public bool TimeZoneMismatch { get; set; }

    /// <summary>The point's feed switches (issue #696 §5.4, #699 G1), read from the row the match already loads.</summary>
    public bool AlertsEnabled { get; set; }
    public bool SunEnabled { get; set; }
    public bool MoonEnabled { get; set; }
    public bool AirQualityEnabled { get; set; }
}

/// <summary>
/// The place of an event or entry weather read (issue #665 §5.3): id and name only, never an address or
/// coordinates. A merged-away place is named by its survivor.
/// </summary>
public sealed record WeatherPlaceRef
{
    public Guid LocationId { get; set; }
    public string Name { get; set; } = string.Empty;
}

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

public sealed record CalendarEventWeatherResponse
{
    public WeatherPointRef? Point { get; set; }
    public WeatherStatus Status { get; set; }

    /// <summary>Where the place came from (issue #380 §5.8); omitted when nothing resolved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom { get; set; }
    public bool Stale { get; set; }

    /// <summary>The item's place (the survivor of a merge), whatever the status; omitted when the item has none (issue #665 §5.3).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceRef? Place { get; set; }

    /// <summary>How the place matched a point; present exactly when <see cref="Place"/> is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceMatch? PlaceMatch { get; set; }

    /// <summary>Whole kilometres from the place to the point's current site; only when <see cref="ResolvedFrom"/> is <c>Nearest</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DistanceKm { get; set; }

    /// <summary>The effective cutoff; only when <see cref="PlaceMatch"/> is <c>NoneWithinRange</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxDistanceKm { get; set; }
    public bool IsAllDay { get; set; }
    public IReadOnlyList<WeatherStep> Steps { get; set; } = [];
    public IReadOnlyList<WeatherDaySummary> Days { get; set; } = [];
    public WeatherAttribution Attribution { get; set; } = WeatherAttribution.MetNorway;
}

public sealed record JournalEntryWeatherResponse
{
    public WeatherPointRef? Point { get; set; }
    public WeatherStatus Status { get; set; }

    /// <summary>Where the place came from (issue #380 §5.8); omitted when nothing resolved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom { get; set; }
    public bool Stale { get; set; }

    /// <summary>The item's place (the survivor of a merge), whatever the status; omitted when the item has none (issue #665 §5.3).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceRef? Place { get; set; }

    /// <summary>How the place matched a point; present exactly when <see cref="Place"/> is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceMatch? PlaceMatch { get; set; }

    /// <summary>Whole kilometres from the place to the point's current site; only when <see cref="ResolvedFrom"/> is <c>Nearest</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DistanceKm { get; set; }

    /// <summary>The effective cutoff; only when <see cref="PlaceMatch"/> is <c>NoneWithinRange</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxDistanceKm { get; set; }
    public DateOnly? Date { get; set; }
    public WeatherDaySummary? Day { get; set; }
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

/// <summary>
/// The <c>ids</c> rule of the two event/entry weather batch reads (issue #430 §8), shared by the API and the API
/// client so both agree on what one id is. 1 to <see cref="WeatherRules.BatchMaxIds"/> ids, each in the <c>D</c>
/// format only — so one GUID has one spelling — de-duplicated on the parsed value, first seen wins. A failure has
/// one key, <c>ids</c>, and one fixed message (<see cref="WeatherRules.BatchIdsMessage"/>) that echoes no value.
/// </summary>
public static class WeatherBatchIds
{
    public static bool TryParse(IReadOnlyCollection<string>? ids, out IReadOnlyList<Guid> parsed)
    {
        parsed = [];
        if (ids is null || ids.Count is 0 or > WeatherRules.BatchMaxIds)
        {
            return false;
        }

        var seen = new HashSet<Guid>();
        var list = new List<Guid>(ids.Count);
        foreach (var raw in ids)
        {
            if (!Guid.TryParseExact(raw, "D", out var id))
            {
                return false;
            }

            if (seen.Add(id))
            {
                list.Add(id);
            }
        }

        parsed = list;
        return true;
    }
}

/// <summary>Which kind of window a calendar event's weather summary describes (issue #430 §5.3).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherSummaryBasis>))]
public enum WeatherSummaryBasis
{
    Hourly = 1,
    Daily = 2,
}

/// <summary>
/// The compact weather of one calendar event, as an agenda row shows it (issue #430 §5.3). Timed events: the
/// non-overlapping hourly rows over the event's window. All-day events: the event's first day, the measured half
/// when present. Null on the item unless its status is <c>Ok</c>.
/// </summary>
public sealed record WeatherEventSummary
{
    public WeatherSummaryBasis Basis { get; set; }
    public string? SymbolCode { get; set; }
    public decimal? MinTempC { get; set; }
    public decimal? MaxTempC { get; set; }
    public decimal? PrecipitationMm { get; set; }

    /// <summary>The hours the summed precipitation spans; null for an all-day summary.</summary>
    public int? PrecipitationHours { get; set; }
    public DateTime? IssuedAtUtc { get; set; }
    public bool Measured { get; set; }
}

/// <summary>One item of the journal batch: the single read's shape without attribution, keyed by the entry.</summary>
public sealed record JournalEntryWeatherItem
{
    public Guid JournalEntryId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPointRef? Point { get; set; }
    public WeatherStatus Status { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom { get; set; }
    public bool Stale { get; set; }

    /// <summary>The item's place (the survivor of a merge), whatever the status; omitted when the item has none (issue #665 §5.3).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceRef? Place { get; set; }

    /// <summary>How the place matched a point; present exactly when <see cref="Place"/> is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceMatch? PlaceMatch { get; set; }

    /// <summary>Whole kilometres from the place to the point's current site; only when <see cref="ResolvedFrom"/> is <c>Nearest</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DistanceKm { get; set; }

    /// <summary>The effective cutoff; only when <see cref="PlaceMatch"/> is <c>NoneWithinRange</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxDistanceKm { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? Date { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherDaySummary? Day { get; set; }
}

/// <summary><c>GET /api/journal-entries/weather?ids=…</c> (issue #430 §5.2).</summary>
public sealed record JournalEntryWeatherBatch
{
    public IReadOnlyList<JournalEntryWeatherItem> Items { get; set; } = [];
    public WeatherAttribution Attribution { get; set; } = WeatherAttribution.MetNorway;
}

/// <summary>One item of the calendar batch (issue #430 §5.3).</summary>
public sealed record CalendarEventWeatherItem
{
    public Guid CalendarEventId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPointRef? Point { get; set; }
    public WeatherStatus Status { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom { get; set; }
    public bool Stale { get; set; }
    public bool IsAllDay { get; set; }

    /// <summary>The item's place (the survivor of a merge), whatever the status; omitted when the item has none (issue #665 §5.3).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceRef? Place { get; set; }

    /// <summary>How the place matched a point; present exactly when <see cref="Place"/> is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceMatch? PlaceMatch { get; set; }

    /// <summary>Whole kilometres from the place to the point's current site; only when <see cref="ResolvedFrom"/> is <c>Nearest</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DistanceKm { get; set; }

    /// <summary>The effective cutoff; only when <see cref="PlaceMatch"/> is <c>NoneWithinRange</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxDistanceKm { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherEventSummary? Summary { get; set; }
}

/// <summary><c>GET /api/calendar-events/weather?ids=…</c> (issue #430 §5.3).</summary>
public sealed record CalendarEventWeatherBatch
{
    public IReadOnlyList<CalendarEventWeatherItem> Items { get; set; } = [];
    public WeatherAttribution Attribution { get; set; } = WeatherAttribution.MetNorway;
}
