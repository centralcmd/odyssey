using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Odyssey.Dtos.Journal;

// Weather point feeds (issue #696): MET Norway warnings, sun, moon and air quality per weather point. The shared
// rules live here so the API and the client name one declaration (issue #699 G2–G4).

/// <summary>One feed of a weather point. The ordinal is stored; one is never reused.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherFeedKind>))]
public enum WeatherFeedKind
{
    Alerts = 1,
    Sun = 2,
    Moon = 3,
    AirQuality = 4,
}

/// <summary>
/// The outcome a feed read reports beside its data (issue #696 §4). A separate enum so <see cref="WeatherStatus"/>,
/// and with it the forecast reads' contract, stays unchanged.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherFeedStatus>))]
public enum WeatherFeedStatus
{
    Ok = 1,
    NoPlace = 2,
    PointUnavailable = 3,
    NotConfigured = 4,
    FeedDisabled = 5,
    OutsideCoverage = 6,
    NoData = 7,
}

[JsonConverter(typeof(JsonStringEnumConverter<WeatherAlertMessageType>))]
public enum WeatherAlertMessageType
{
    Alert = 1,
    Update = 2,
    Cancel = 3,
}

[JsonConverter(typeof(JsonStringEnumConverter<WeatherAlertDomain>))]
public enum WeatherAlertDomain
{
    Land = 1,
    Marine = 2,
}

/// <summary>Which MET endpoint an alert was stored from: only <see cref="Recent"/> ones are ever CAP-looked-up.</summary>
public enum WeatherAlertSource
{
    Recent = 1,
    Archive = 2,
}

[JsonConverter(typeof(JsonStringEnumConverter<WeatherAwarenessColour>))]
public enum WeatherAwarenessColour
{
    Green = 1,
    Yellow = 2,
    Orange = 3,
    Red = 4,
}

[JsonConverter(typeof(JsonStringEnumConverter<SunState>))]
public enum SunState
{
    Normal = 1,
    PolarDay = 2,
    PolarNight = 3,
}

[JsonConverter(typeof(JsonStringEnumConverter<MoonPhase>))]
public enum MoonPhase
{
    NewMoon = 1,
    WaxingCrescent = 2,
    FirstQuarter = 3,
    WaxingGibbous = 4,
    FullMoon = 5,
    WaningGibbous = 6,
    LastQuarter = 7,
    WaningCrescent = 8,
}

[JsonConverter(typeof(JsonStringEnumConverter<AirQualityBand>))]
public enum AirQualityBand
{
    Low = 1,
    Medium = 2,
    High = 3,
    VeryHigh = 4,
}

[JsonConverter(typeof(JsonStringEnumConverter<AirQualityPollutant>))]
public enum AirQualityPollutant
{
    No2 = 1,
    Pm10 = 2,
    Pm25 = 3,
    O3 = 4,
}

/// <summary>What an air-quality value is. Only forecasts in v1: MET publishes no measurements.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AirQualityKind>))]
public enum AirQualityKind
{
    Forecast = 1,
}

/// <summary>Where a feed's backfill stands, on the Admin point row (issue #696 §5.4).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherFeedBackfillState>))]
public enum WeatherFeedBackfillState
{
    NotApplicable = 1,
    Pending = 2,
    InProgress = 3,
    Complete = 4,
    WaitingForProvider = 5,
    Paused = 6,
}

public static partial class WeatherRules
{
    /// <summary>The longest alert or astronomy range one read may span, in days.</summary>
    public const int FeedRangeMaxDays = 366;

    /// <summary>The longest air-quality range one read may span, in days.</summary>
    public const int AirQualityRangeMaxDays = 31;

    /// <summary>
    /// How far ahead of the point's today sun and moon are fetched and may be read (issue #696 §3, #699 G2). One
    /// constant bounds both, so the fetch range and the read bound cannot drift.
    /// </summary>
    public const int AstronomyForwardDays = 10;

    /// <summary>An astronomy read with no <c>to</c> covers <c>from</c> and the next six days.</summary>
    public const int AstronomyDefaultDays = 7;

    /// <summary>An air-quality read with no <c>toUtc</c> covers this many hours from <c>fromUtc</c>.</summary>
    public const int AirQualityDefaultHours = 24;

    /// <summary>The most alerts a range read returns, newest first; <c>truncated</c> says when more matched.</summary>
    public const int AlertRangeMaxResults = 500;

    /// <summary>
    /// The alert language setting: <c>en</c> or <c>no</c>. Returns <see langword="null"/> when valid, else the message.
    /// Shared by the server's settings descriptor and the client's settings page.
    /// </summary>
    public static string? ValidateAlertsLanguage(string value) =>
        WeatherAlertRules.IsValidLanguage(value) ? null : "The warning language must be en or no.";

    /// <summary>The 400 every feed range check reports when a range spans too many days.</summary>
    public static string FeedRangeTooLong(int maxDays) => $"The range may span at most {maxDays} days.";
}

/// <summary>
/// The alert rules both the server and the client name (issue #696 §4 and §7.8): active, upcoming and ended, the URL
/// allow-list and the text sanitising.
/// </summary>
/// <summary>Storage limits of the feed schedule (issue #696 §4).</summary>
public static class WeatherFeedRules
{
    public const int AreaNameMaxLength = 200;
}

public static partial class WeatherAlertRules
{
    /// <summary>How far ahead a not-yet-started warning is shown as upcoming. A presentation horizon, not a setting.</summary>
    public const int UpcomingWindowHours = 48;

    public const int ProviderAlertIdMaxLength = 100;
    public const int EventMaxLength = 50;
    public const int EventNameMaxLength = 100;
    public const int AwarenessTypeNameMaxLength = 50;
    public const int SeverityMaxLength = 20;
    public const int TitleMaxLength = 300;
    public const int AreaMaxLength = 500;
    public const int TextMaxLength = 4000;
    public const int UrlMaxLength = 500;
    public const int CapUrlMaxLength = 300;
    public const int LanguageMaxLength = 2;

    /// <summary>The most references one CAP document may give an alert.</summary>
    public const int MaxReferences = 20;

    /// <summary>The lowest awareness level that can be active or upcoming: level 1 is "green, downgraded".</summary>
    public const int MinActiveLevel = 2;

    public const string LanguageEnglish = "en";
    public const string LanguageNorwegian = "no";

    /// <summary>The hosts a <c>moreInfoUrl</c> may name, matched exactly.</summary>
    public static readonly IReadOnlyList<string> MoreInfoHosts = ["www.met.no", "met.no", "www.yr.no", "yr.no"];

    public const string CapHost = "api.met.no";
    public const string CapPathPrefix = "/weatherapi/metalerts/2.0/";

    [GeneratedRegex("^[0-9.]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex ProviderAlertIdPattern();

    public static bool IsValidProviderAlertId(string? id) => id is not null && ProviderAlertIdPattern().IsMatch(id);

    public static bool IsValidLanguage(string? language) => language is LanguageEnglish or LanguageNorwegian;

    /// <summary>Active: not a cancel, not superseded, level ≥ 2, under way now, and of the point's current site.</summary>
    public static bool IsActive(
        WeatherAlertMessageType messageType, bool superseded, int awarenessLevel, DateTime startsAtUtc, DateTime endsAtUtc,
        bool currentSite, DateTime nowUtc) =>
        Eligible(messageType, superseded, awarenessLevel, currentSite) && startsAtUtc <= nowUtc && nowUtc < endsAtUtc;

    /// <summary>Upcoming: every rule of <see cref="IsActive"/> but the time one, which is a start within the next 48 h.</summary>
    public static bool IsUpcoming(
        WeatherAlertMessageType messageType, bool superseded, int awarenessLevel, DateTime startsAtUtc, DateTime endsAtUtc,
        bool currentSite, DateTime nowUtc) =>
        Eligible(messageType, superseded, awarenessLevel, currentSite)
        && nowUtc < startsAtUtc
        && startsAtUtc <= nowUtc.AddHours(UpcomingWindowHours)
        && startsAtUtc < endsAtUtc;

    public static bool HasEnded(DateTime endsAtUtc, DateTime nowUtc) => endsAtUtc <= nowUtc;

    private static bool Eligible(WeatherAlertMessageType messageType, bool superseded, int awarenessLevel, bool currentSite) =>
        messageType != WeatherAlertMessageType.Cancel && !superseded && awarenessLevel >= MinActiveLevel && currentSite;

    public static WeatherAwarenessColour Colour(int awarenessLevel) => awarenessLevel switch
    {
        <= 1 => WeatherAwarenessColour.Green,
        2 => WeatherAwarenessColour.Yellow,
        3 => WeatherAwarenessColour.Orange,
        _ => WeatherAwarenessColour.Red,
    };

    /// <summary>
    /// A <c>moreInfoUrl</c> as stored: https, the default port, no user info, an exact allow-listed host, at most 500
    /// characters and no control characters. Anything else is null.
    /// </summary>
    public static string? TryNormaliseMoreInfoUrl(string? raw)
    {
        if (Normalise(raw) is not { } uri)
        {
            return null;
        }

        var host = uri.IdnHost;
        return MoreInfoHosts.Any(h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase)) ? Fits(uri) : null;
    }

    /// <summary>
    /// The CAP document URL of <paramref name="providerAlertId"/> as it may be requested: <c>api.met.no</c> only, the
    /// metalerts path, and a query of exactly <c>cap=&lt;id&gt;</c>, checked after normalisation; a path or query with
    /// <c>%</c> is refused. Anything else is null, and nothing is requested.
    /// </summary>
    public static string? TryNormaliseCapUrl(string? raw, string providerAlertId)
    {
        if (Normalise(raw) is not { } uri
            || !string.Equals(uri.IdnHost, CapHost, StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.Contains('%') || uri.Query.Contains('%')
            || !uri.AbsolutePath.StartsWith(CapPathPrefix, StringComparison.Ordinal)
            || !IsValidProviderAlertId(providerAlertId)
            || uri.Query != "?cap=" + providerAlertId
            || uri.AbsoluteUri.Length > CapUrlMaxLength)
        {
            return null;
        }

        return Fits(uri);
    }

    private static Uri? Normalise(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > UrlMaxLength || raw.Any(char.IsControl))
        {
            return null;
        }

        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsDefaultPort
            || uri.UserInfo.Length != 0
            || !string.IsNullOrEmpty(uri.Fragment) && uri.Fragment.Any(char.IsControl))
        {
            return null;
        }

        return uri;
    }

    private static string? Fits(Uri uri)
    {
        var normalised = uri.AbsoluteUri;
        return normalised.Length <= UrlMaxLength && !normalised.Any(char.IsControl) ? normalised : null;
    }

    /// <summary>
    /// Provider text as stored (§7.8): Unicode control characters except <c>\n</c> removed, format characters
    /// (bidi overrides, zero-width marks) removed, then truncated at a grapheme boundary to <paramref name="maxLength"/>.
    /// Blank text is null. The result is plain text, never markup.
    /// </summary>
    public static string? Sanitise(string? raw, int maxLength)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(raw.Length, maxLength + 16));
        foreach (var rune in raw.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category == UnicodeCategory.Format)
            {
                continue;
            }

            if (category == UnicodeCategory.Control)
            {
                if (rune.Value == '\n')
                {
                    builder.Append('\n');
                }

                continue;
            }

            builder.Append(rune.ToString());
        }

        var text = builder.ToString().Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (text.Length <= maxLength)
        {
            return text;
        }

        var cut = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            var end = enumerator.ElementIndex + enumerator.GetTextElement().Length;
            if (end > maxLength)
            {
                break;
            }

            cut = end;
        }

        return text[..cut].TrimEnd();
    }
}

/// <summary>Sun derivations (issue #696 §8): the state and the day length.</summary>
public static class SunRules
{
    /// <summary>The solar elevation of sunrise and sunset, in degrees: refraction plus the sun's radius.</summary>
    public const decimal HorizonElevationDeg = -0.833m;

    /// <summary>
    /// <c>Normal</c> when sunrise or sunset is present; otherwise <c>PolarDay</c> when the sun stays above the horizon
    /// at solar midnight, and <c>PolarNight</c> when it stays below it.
    /// </summary>
    public static SunState State(DateTime? sunriseUtc, DateTime? sunsetUtc, decimal? solarNoonElevationDeg, decimal? solarMidnightElevationDeg)
    {
        if (sunriseUtc is not null || sunsetUtc is not null)
        {
            return SunState.Normal;
        }

        if (solarMidnightElevationDeg is { } midnight && midnight > HorizonElevationDeg)
        {
            return SunState.PolarDay;
        }

        if (solarNoonElevationDeg is { } noon && noon < HorizonElevationDeg)
        {
            return SunState.PolarNight;
        }

        // Neither elevation decides it: the higher of the two (noon) settles which side of the horizon the day is on.
        return solarNoonElevationDeg is { } n && n > HorizonElevationDeg ? SunState.PolarDay : SunState.PolarNight;
    }

    /// <summary>
    /// Minutes of daylight within the local day [<paramref name="dayStartUtc"/>, <paramref name="dayEndUtc"/>), which
    /// is 1380, 1440 or 1500 minutes long across a DST change.
    /// </summary>
    public static int DayLengthMinutes(SunState state, DateTime? sunriseUtc, DateTime? sunsetUtc, DateTime dayStartUtc, DateTime dayEndUtc)
    {
        var minutes = (state, sunriseUtc, sunsetUtc) switch
        {
            (SunState.PolarNight, _, _) => 0d,
            (SunState.PolarDay, _, _) => (dayEndUtc - dayStartUtc).TotalMinutes,
            (_, { } rise, { } set) when set >= rise => (set - rise).TotalMinutes,
            (_, { } rise, { } set) => (dayEndUtc - rise).TotalMinutes + (set - dayStartUtc).TotalMinutes,
            (_, { } rise, null) => (dayEndUtc - rise).TotalMinutes,
            (_, null, { } set) => (set - dayStartUtc).TotalMinutes,
            _ => 0d,
        };

        var dayMinutes = (dayEndUtc - dayStartUtc).TotalMinutes;
        return (int)Math.Round(Math.Clamp(minutes, 0, dayMinutes), MidpointRounding.AwayFromZero);
    }
}

/// <summary>Moon-phase derivations (issue #696 §8): eight names by 45° sectors, and the lit fraction.</summary>
public static class MoonPhaseRules
{
    /// <summary>Half a sector: each name covers its centre ± 22.5°.</summary>
    public const decimal SectorHalfWidthDeg = 22.5m;

    private static readonly MoonPhase[] Sectors =
    [
        MoonPhase.NewMoon, MoonPhase.WaxingCrescent, MoonPhase.FirstQuarter, MoonPhase.WaxingGibbous,
        MoonPhase.FullMoon, MoonPhase.WaningGibbous, MoonPhase.LastQuarter, MoonPhase.WaningCrescent,
    ];

    public static bool IsValidPhase(decimal degrees) => degrees >= 0 && degrees < 360;

    /// <summary>The phase name: <c>NewMoon</c> for [337.5, 22.5), then one name per 45° sector.</summary>
    public static MoonPhase Phase(decimal degrees)
    {
        var normalised = ((degrees % 360) + 360) % 360;
        var index = (int)Math.Floor((normalised + SectorHalfWidthDeg) / 45m) % 8;
        return Sectors[index];
    }

    /// <summary>The illuminated percentage, <c>(1 − cos φ) / 2 × 100</c>, to 1 decimal.</summary>
    public static decimal IlluminationPct(decimal degrees)
    {
        var radians = (double)degrees * Math.PI / 180d;
        return Math.Round((decimal)((1 - Math.Cos(radians)) / 2 * 100), 1, MidpointRounding.AwayFromZero);
    }
}

/// <summary>
/// MET's air-quality index classes (<c>airqualityforecast/0.1/aqi_description</c>, verified 2026-12-10):
/// <c>Low &lt; 2 ≤ Medium &lt; 3 ≤ High &lt; 4 ≤ VeryHigh</c>. The client's chart reference lines name these edges.
/// </summary>
public static class AirQualityBands
{
    public const decimal MediumFrom = 2m;
    public const decimal HighFrom = 3m;
    public const decimal VeryHighFrom = 4m;

    public static AirQualityBand Band(decimal aqi) => aqi switch
    {
        >= VeryHighFrom => AirQualityBand.VeryHigh,
        >= HighFrom => AirQualityBand.High,
        >= MediumFrom => AirQualityBand.Medium,
        _ => AirQualityBand.Low,
    };

    /// <summary>The pollutant with the highest sub-index; the first in the order NO₂, PM₁₀, PM₂.₅, O₃ on a tie; null with none.</summary>
    public static AirQualityPollutant? Dominant(decimal? no2, decimal? pm10, decimal? pm25, decimal? o3)
    {
        AirQualityPollutant? best = null;
        decimal bestValue = 0;
        foreach (var (pollutant, value) in new[]
                 {
                     (AirQualityPollutant.No2, no2), (AirQualityPollutant.Pm10, pm10),
                     (AirQualityPollutant.Pm25, pm25), (AirQualityPollutant.O3, o3),
                 })
        {
            if (value is { } v && (best is null || v > bestValue))
            {
                best = pollutant;
                bestValue = v;
            }
        }

        return best;
    }
}

// ── Reads ────────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// The envelope every feed read carries (issue #696 §5): the point it used, the status, whether the feed is on,
/// staleness and the zone its times are given in. Never coordinates, site versions or failure kinds.
/// </summary>
public abstract record WeatherFeedResponse
{
    public WeatherPointRef? Point { get; set; }
    public WeatherFeedStatus Status { get; set; }
    public WeatherResolvedFrom? ResolvedFrom { get; set; }
    public bool FeedEnabled { get; set; }
    public bool Stale { get; set; }
    public DateTime? LastSuccessUtc { get; set; }

    /// <summary>The current site's IANA zone; null when no point resolved.</summary>
    public string? TimeZoneId { get; set; }

    public WeatherAttribution Attribution { get; set; } = WeatherAttribution.MetNorway;
}

/// <summary><c>GET /api/weather/alerts</c>: the current alerts (no dates), or every alert overlapping a date range.</summary>
public sealed class WeatherAlertsQuery : IValidatableObject
{
    public Guid? WeatherPointId { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (From is null != To is null)
        {
            yield return new ValidationResult("Give both from and to, or neither.", [From is null ? nameof(From) : nameof(To)]);
        }
        else if (From is { } from && To is { } to)
        {
            if (to < from)
            {
                yield return new ValidationResult("to must not be before from.", [nameof(To)]);
            }
            else if (to.DayNumber - from.DayNumber + 1 > WeatherRules.FeedRangeMaxDays)
            {
                yield return new ValidationResult(WeatherRules.FeedRangeTooLong(WeatherRules.FeedRangeMaxDays), [nameof(To)]);
            }
        }
    }
}

/// <summary>
/// <c>GET /api/weather/astronomy</c>: <c>from</c> defaults to the point's today, <c>to</c> to <c>from + 6</c>. The
/// window [<see cref="WeatherRules.HistoryFloor"/>, today + <see cref="WeatherRules.AstronomyForwardDays"/>] needs the
/// point's today, so the service checks it.
/// </summary>
public sealed class WeatherAstronomyQuery : IValidatableObject
{
    public Guid? WeatherPointId { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (From is { } from && To is { } to)
        {
            if (to < from)
            {
                yield return new ValidationResult("to must not be before from.", [nameof(To)]);
            }
            else if (to.DayNumber - from.DayNumber + 1 > WeatherRules.FeedRangeMaxDays)
            {
                yield return new ValidationResult(WeatherRules.FeedRangeTooLong(WeatherRules.FeedRangeMaxDays), [nameof(To)]);
            }
        }

        if (From is { } f && f < WeatherRules.HistoryFloor || To is { } t && t < WeatherRules.HistoryFloor)
        {
            yield return new ValidationResult(
                $"Dates before {WeatherRules.HistoryFloor:yyyy-MM-dd} are not available.", [From < WeatherRules.HistoryFloor ? nameof(From) : nameof(To)]);
        }
    }
}

/// <summary><c>GET /api/weather/air-quality</c>: <c>fromUtc</c> defaults to the current hour, <c>toUtc</c> to 24 h later.</summary>
public sealed class WeatherAirQualityQuery : IValidatableObject
{
    public Guid? WeatherPointId { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (FromUtc is { } from && ToUtc is { } to)
        {
            if (to.ToUniversalTime() <= from.ToUniversalTime())
            {
                yield return new ValidationResult("toUtc must be after fromUtc.", [nameof(ToUtc)]);
            }
            else if (to.ToUniversalTime() - from.ToUniversalTime() > TimeSpan.FromDays(WeatherRules.AirQualityRangeMaxDays))
            {
                yield return new ValidationResult(WeatherRules.FeedRangeTooLong(WeatherRules.AirQualityRangeMaxDays), [nameof(ToUtc)]);
            }
        }
    }
}

public sealed record WeatherAlertsResponse : WeatherFeedResponse
{
    public IReadOnlyList<WeatherAlertDto> Alerts { get; set; } = [];

    /// <summary>A range read's first and last date; null on the current read.</summary>
    public DateOnly? CoveredFrom { get; set; }
    public DateOnly? CoveredTo { get; set; }

    /// <summary>True when a range read matched more than <see cref="WeatherRules.AlertRangeMaxResults"/> alerts.</summary>
    public bool Truncated { get; set; }
}

/// <summary>One MET warning. The text is plain text, cleaned of control and format characters; never markup.</summary>
public sealed record WeatherAlertDto
{
    public string ProviderAlertId { get; set; } = string.Empty;
    public WeatherAlertMessageType MessageType { get; set; }
    public bool IsActive { get; set; }
    public bool IsUpcoming { get; set; }
    public bool HasEnded { get; set; }
    public bool IsSuperseded { get; set; }
    public string Event { get; set; } = string.Empty;
    public string EventName { get; set; } = string.Empty;
    public int AwarenessLevel { get; set; }
    public WeatherAwarenessColour AwarenessColour { get; set; }
    public int AwarenessType { get; set; }
    public string? AwarenessTypeName { get; set; }
    public string? Severity { get; set; }
    public string? Certainty { get; set; }
    public WeatherAlertDomain? GeographicDomain { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Area { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Instruction { get; set; }
    public string? Consequences { get; set; }

    /// <summary>A link on <c>met.no</c> or <c>yr.no</c> only; render it as text with <c>rel="noopener noreferrer"</c>.</summary>
    public string? MoreInfoUrl { get; set; }

    /// <summary>The language the text was fetched in: <c>en</c> or <c>no</c>.</summary>
    public string Language { get; set; } = WeatherAlertRules.LanguageEnglish;

    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
}

public sealed record WeatherAstronomyResponse : WeatherFeedResponse
{
    public WeatherFeedStatus SunStatus { get; set; }
    public WeatherFeedStatus MoonStatus { get; set; }

    /// <summary>One entry per day with a stored sun or moon half for its owning site; other days are omitted.</summary>
    public IReadOnlyList<WeatherAstronomyDayDto> Days { get; set; } = [];
}

public sealed record WeatherAstronomyDayDto
{
    public DateOnly Date { get; set; }
    public WeatherSunDto? Sun { get; set; }
    public WeatherMoonDto? Moon { get; set; }
}

public sealed record WeatherSunDto
{
    public SunState State { get; set; }
    public DateTimeOffset? Sunrise { get; set; }
    public DateTimeOffset? Sunset { get; set; }
    public DateTimeOffset? SolarNoon { get; set; }
    public decimal? SolarNoonElevationDeg { get; set; }
    public int DayLengthMinutes { get; set; }
}

public sealed record WeatherMoonDto
{
    public DateTimeOffset? Moonrise { get; set; }
    public DateTimeOffset? Moonset { get; set; }
    public DateTimeOffset? HighMoon { get; set; }
    public decimal? PhaseDeg { get; set; }
    public MoonPhase? Phase { get; set; }
    public decimal? IlluminationPct { get; set; }
}

public sealed record WeatherAirQualityResponse : WeatherFeedResponse
{
    /// <summary>MET's statistical area for the current site; public geography, but location-revealing.</summary>
    public string? AreaName { get; set; }

    public AirQualityKind Kind { get; set; } = AirQualityKind.Forecast;
    public IReadOnlyList<WeatherAirQualityStepDto> Steps { get; set; } = [];
}

/// <summary>One hour. A past hour is the latest forecast made for it, not a measurement.</summary>
public sealed record WeatherAirQualityStepDto
{
    public DateTime TimeUtc { get; set; }
    public DateTime ReferenceTimeUtc { get; set; }
    public decimal? Aqi { get; set; }
    public AirQualityBand? Band { get; set; }
    public AirQualityPollutant? DominantPollutant { get; set; }
    public decimal? AqiNo2 { get; set; }
    public decimal? AqiPm10 { get; set; }
    public decimal? AqiPm25 { get; set; }
    public decimal? AqiO3 { get; set; }
    public decimal? No2 { get; set; }
    public decimal? Pm10 { get; set; }
    public decimal? Pm25 { get; set; }
    public decimal? O3 { get; set; }
}

// ── Admin ────────────────────────────────────────────────────────────────────────────────────────

/// <summary>One feed's health and backfill progress on the Admin point row (issue #696 §5.4).</summary>
public sealed record WeatherPointFeed
{
    public WeatherFeedKind Kind { get; set; }
    public bool Enabled { get; set; }
    public bool TrackingSuspended { get; set; }
    public DateTime? LastSuccessUtc { get; set; }
    public WeatherFetchFailureKind? FailureKind { get; set; }
    public WeatherPointFeedBackfill Backfill { get; set; } = new();
}

public sealed record WeatherPointFeedBackfill
{
    public WeatherFeedBackfillState State { get; set; } = WeatherFeedBackfillState.NotApplicable;

    /// <summary>Requests (days, months or runs) still to fetch in the effective range; 0 when not applicable.</summary>
    public int Remaining { get; set; }

    public int RequestsUsedToday { get; set; }
    public WeatherFetchFailureKind? FailureKind { get; set; }
}
