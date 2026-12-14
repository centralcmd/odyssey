using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Odyssey.Dtos.Weather;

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
