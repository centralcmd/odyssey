using System.Globalization;
using Odyssey.Client.Components;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Weather;

/// <summary>
/// A MET symbol as the client shows it: MET Norway's own glyph (<see cref="Image"/>, a path under
/// <c>wwwroot</c>), or, where MET has none (an unknown code, a dry day nobody measured the sky of), the Material
/// Icons glyph <see cref="Icon"/>. <see cref="Icon"/> is drawn only when <see cref="Image"/> is null; for a
/// symbol with an image it is the neutral <c>cloud</c> and means nothing. The words are always rendered beside the
/// glyph or carried as its accessible name.
/// </summary>
public sealed record WeatherSymbolInfo(string? Code, string Label, string Icon, bool Known, string? Image = null);

/// <summary>A <see cref="WeatherFetchFailureKind"/> in words, with its explanation.</summary>
public sealed record WeatherFailureInfo(string Label, string Help);

/// <summary>
/// Display rules for weather (issue #348; design system · <c>weather-data.js</c>, <c>Weather.jsx</c>). Units
/// are metric and fixed. The coordinate rounding and the fingerprint are <see cref="WeatherRules"/>'s, shared
/// with the server — nothing here restates a server rule.
/// </summary>
public static class WeatherVisuals
{
    // ── The caller's own weather point (the dashboard picker and the Preferences row) ─────────────

    /// <summary>The picker value that follows the household default — sent as <c>defaultPointId: null</c>.</summary>
    public const string FollowHouseholdDefault = "";

    /// <summary>The points a user can pick for the dashboard: forecast on (issue #387 §5 endpoint 9).</summary>
    public static IEnumerable<WeatherPointOption> Selectable(WeatherPointOptions options) =>
        options.Points.Where(p => p.ForecastEnabled);

    public static WeatherPointOption? HouseholdDefault(WeatherPointOptions options) =>
        Selectable(options).FirstOrDefault(p => p.WeatherPointId == options.HouseholdDefaultPointId);

    /// <summary>The household default first, labelled as such, then every other selectable point.</summary>
    public static IReadOnlyList<OdsOption> PickerOptions(WeatherPointOptions options)
    {
        var household = HouseholdDefault(options);
        var items = new List<OdsOption>
        {
            new(FollowHouseholdDefault, household is not null ? $"{household.Name} (household default)" : "Household default"),
        };
        items.AddRange(Selectable(options)
            .Where(p => household is null || p.WeatherPointId != household.WeatherPointId)
            .Select(p => new OdsOption(p.WeatherPointId.ToString("D"), p.Name)));
        return items;
    }

    /// <summary>
    /// The dashboard card's picker (design system · Weather.jsx WeatherWidget): the same choices as
    /// <see cref="PickerOptions"/>, but the household default reads as its bare name, with a muted
    /// "Household default" note in the list only — the trigger shows just the place.
    /// </summary>
    public static IReadOnlyList<OdsOption> CardPickerOptions(WeatherPointOptions options)
    {
        var household = HouseholdDefault(options);
        var items = new List<OdsOption>
        {
            household is not null
                ? new(FollowHouseholdDefault, household.Name) { Note = "Household default" }
                : new(FollowHouseholdDefault, "Household default"),
        };
        items.AddRange(Selectable(options)
            .Where(p => household is null || p.WeatherPointId != household.WeatherPointId)
            .Select(p => new OdsOption(p.WeatherPointId.ToString("D"), p.Name)));
        return items;
    }

    /// <summary>
    /// The attribution's address written out for a tooltip, which cannot hold a working link: the served URL
    /// without its scheme or a trailing slash ("api.met.no"). Never a client constant.
    /// </summary>
    public static string AttributionAddress(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        var text = url.Trim();
        foreach (var scheme in new[] { "https://", "http://" })
        {
            if (text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                text = text[scheme.Length..];
                break;
            }
        }
        return text.TrimEnd('/');
    }

    /// <summary>The caller's own point, or the household default when it is unset or no longer selectable.</summary>
    public static string PickerValue(WeatherPointOptions options, WeatherPointRef? own) =>
        own is not null && Selectable(options).Any(p => p.WeatherPointId == own.WeatherPointId)
            ? own.WeatherPointId.ToString("D")
            : FollowHouseholdDefault;

    /// <summary>Where the vendored MET glyphs are served from (<c>wwwroot/images/weather/</c>, see its README).</summary>
    public const string SymbolImageFolder = "images/weather/";

    /// <summary>The Material glyph for a code the registry does not know: a neutral cloud, never a guess.</summary>
    private const string UnknownIcon = "cloud";

    // MET codes are a base name plus an optional _day / _night / _polartwilight variant, and MET draws one glyph
    // per code (https://github.com/metno/weathericons), so the file is the code itself. Only the clear-to-partly
    // cloudy and the showers bases have variants.
    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        ["clearsky"] = "Clear sky",
        ["fair"] = "Fair",
        ["partlycloudy"] = "Partly cloudy",
        ["cloudy"] = "Cloudy",
        ["fog"] = "Fog",
        ["lightrainshowers"] = "Light rain showers",
        ["rainshowers"] = "Rain showers",
        ["heavyrainshowers"] = "Heavy rain showers",
        ["lightrain"] = "Light rain",
        ["rain"] = "Rain",
        ["heavyrain"] = "Heavy rain",
        ["lightsleetshowers"] = "Light sleet showers",
        ["sleetshowers"] = "Sleet showers",
        ["heavysleetshowers"] = "Heavy sleet showers",
        ["lightsleet"] = "Light sleet",
        ["sleet"] = "Sleet",
        ["heavysleet"] = "Heavy sleet",
        ["lightsnowshowers"] = "Light snow showers",
        ["snowshowers"] = "Snow showers",
        ["heavysnowshowers"] = "Heavy snow showers",
        ["lightsnow"] = "Light snow",
        ["snow"] = "Snow",
        ["heavysnow"] = "Heavy snow",
    };

    private const string Thunder = "andthunder";

    private static readonly string[] Variants = ["day", "night", "polartwilight"];

    // MET's own legend spells two thunder bases with a doubled "s"; they are real wire codes, and MET's files
    // carry the same spelling.
    private static readonly Dictionary<string, string> BaseAliases = new(StringComparer.Ordinal)
    {
        ["lightssleetshowers"] = "lightsleetshowers",
        ["lightssnowshowers"] = "lightsnowshowers",
    };

    private static readonly Dictionary<string, string> ThunderFileBases =
        BaseAliases.ToDictionary(a => a.Value, a => a.Key, StringComparer.Ordinal);

    private static bool HasVariants(string key) =>
        key is "clearsky" or "fair" or "partlycloudy" || key.EndsWith("showers", StringComparison.Ordinal);

    /// <summary>Thunder only ever comes with rain, sleet or snow in MET's legend.</summary>
    private static bool TakesThunder(string key) =>
        key.Contains("rain", StringComparison.Ordinal) || key.Contains("sleet", StringComparison.Ordinal)
        || key.Contains("snow", StringComparison.Ordinal);

    /// <summary>
    /// The glyph and words for a MET code. An <c>…andthunder</c> code adds the words; a code the registry does not
    /// know is the neutral Material cloud and "Unknown conditions" — never a guess. A variant base without a
    /// variant takes its day glyph; a variant on a base that has none is ignored.
    /// </summary>
    public static WeatherSymbolInfo? SymbolOf(string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        var parts = code.Split('_', 2);
        var raw = parts[0];
        var variant = parts.Length > 1 ? parts[1] : null;
        var thunder = raw.EndsWith(Thunder, StringComparison.Ordinal);
        var key = thunder ? raw[..^Thunder.Length] : raw;
        key = BaseAliases.GetValueOrDefault(key, key);
        if (!Labels.TryGetValue(key, out var label) || (thunder && !TakesThunder(key)))
        {
            return new WeatherSymbolInfo(code, "Unknown conditions", UnknownIcon, false);
        }

        var file = thunder ? ThunderFileBases.GetValueOrDefault(key, key) + Thunder : key;
        if (HasVariants(key))
        {
            file += "_" + (Variants.Contains(variant) ? variant : "day");
        }

        return new WeatherSymbolInfo(code, thunder ? $"{label} and thunder" : label, UnknownIcon, true,
            $"{SymbolImageFolder}{file}.svg");
    }

    /// <summary>The neutral glyph for a dry measured day whose sky nobody measured.</summary>
    private static readonly WeatherSymbolInfo Dry = new(null, "Dry", "format_color_reset", true);

    /// <summary>
    /// The conditions of a measured day, derived from what Frost measured, since measured days carry no MET symbol
    /// (design system · WeatherCalendarJournal.jsx, <c>wxMeasuredConditions</c>). Wet (at least 0.5 mm): snow when the
    /// high is at most 0°, sleet when it is at most 2°, else rain (also when the high is unknown) — light under 2 mm,
    /// heavy from 10 mm. Dry: the
    /// day's mean cloud cover picks clear sky (≤ 12.5 %), fair (≤ 37.5 %), partly cloudy (≤ 75 %) or cloudy; dry
    /// with no cloud measurement is <i>Dry</i>. Null when there is nothing to go on.
    /// </summary>
    public static WeatherSymbolInfo? MeasuredConditions(WeatherDayObserved? observed)
    {
        if (observed is null)
        {
            return null;
        }

        var mm = observed.PrecipitationMm;
        var high = observed.MaxTempC;
        string code;
        if (mm is >= 0.5m)
        {
            var kind = high is <= 0m ? "snow" : high is <= 2m ? "sleet" : "rain";
            code = (mm >= 10m ? "heavy" : mm < 2m ? "light" : "") + kind;
        }
        else if (observed.MeanCloudCoverPct is { } cloud)
        {
            code = cloud switch
            {
                <= 12.5m => "clearsky_day",
                <= 37.5m => "fair_day",
                <= 75m => "partlycloudy_day",
                _ => "cloudy",
            };
        }
        else if (mm is not null)
        {
            return Dry;
        }
        else
        {
            return null;
        }

        return SymbolOf(code);
    }

    /// <summary>
    /// A day's conditions: MET's forecast symbol when the store kept one for the day, else derived from the
    /// measurements (<see cref="MeasuredConditions"/>); null when neither says anything.
    /// </summary>
    public static WeatherSymbolInfo? DayConditions(WeatherDaySummary day)
    {
        var forecast = SymbolOf(day.Forecast?.SymbolCode);
        return forecast is { Known: true } ? forecast : MeasuredConditions(day.Observed) ?? forecast;
    }

    private static readonly Dictionary<WeatherFetchFailureKind, WeatherFailureInfo> Failures = new()
    {
        [WeatherFetchFailureKind.Timeout] = new("Timed out", "MET Norway did not answer in time. Odyssey backs off and retries on its own."),
        [WeatherFetchFailureKind.ProviderRejected] = new("Refused by MET Norway", "MET refused the request (403). Fetching is paused for 6 hours. Check the contact address in System settings."),
        [WeatherFetchFailureKind.RateLimited] = new("Rate limited by MET Norway", "MET asked Odyssey to slow down (429). Fetching is paused for up to 6 hours."),
        [WeatherFetchFailureKind.ProviderError] = new("MET Norway error", "MET returned an error. Odyssey backs off and retries on its own."),
        [WeatherFetchFailureKind.MalformedPayload] = new("Unusable response", "The response held no usable forecast, so nothing was stored."),
        [WeatherFetchFailureKind.NotConfigured] = new("Not set up", "No contact address is set, so nothing is fetched. Add one in System settings → Weather."),
        [WeatherFetchFailureKind.ResponseTooLarge] = new("Response too large", "The response exceeded its size bound, so nothing was stored."),
        [WeatherFetchFailureKind.OutsideCoverage] = new("Outside coverage", "MET Norway has no data for this position. Odyssey asks again once a day."),
    };

    public static WeatherFailureInfo? FailureOf(WeatherFetchFailureKind? kind) =>
        kind is { } k ? Failures.GetValueOrDefault(k, new WeatherFailureInfo(k.ToString(), "")) : null;

    /// <summary>A pause from MET: a refresh cannot shorten it.</summary>
    public static bool IsPause(WeatherFetchFailureKind? kind) =>
        kind is WeatherFetchFailureKind.ProviderRejected or WeatherFetchFailureKind.RateLimited;

    // ── Units ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Whole degrees with a true minus: <c>−3°</c>; <c>—</c> when unknown.</summary>
    public static string Temp(decimal? value)
    {
        if (value is not { } v)
        {
            return "—";
        }

        var rounded = (int)Math.Round(v, MidpointRounding.AwayFromZero);
        return rounded < 0 ? $"−{-rounded}°" : $"{rounded}°";
    }

    /// <summary>Whole degrees Celsius with the unit: <c>12°C</c>, <c>−3°C</c>; <c>—</c> when unknown.</summary>
    public static string TempC(decimal? value) => value is null ? "—" : $"{Temp(value)}C";

    /// <summary>High then low, as the design writes it: <c>12° / 6°</c>.</summary>
    public static string TempRange(decimal? low, decimal? high) => $"{Temp(high)} / {Temp(low)}";

    public static string Mm(decimal? value) =>
        value is { } v ? $"{v.ToString("0.0", CultureInfo.InvariantCulture)} mm" : "—";

    public static string Mps(decimal? value) => value is { } v ? $"{Whole(v)} m/s" : "—";

    public static string Pct(decimal? value) => value is { } v ? $"{Whole(v)} %" : "—";

    public static string Hpa(decimal? value) => value is { } v ? $"{Whole(v)} hPa" : "—";

    /// <summary>A whole UV index, <c>UV 3</c>; <c>UV —</c> when the forecast carries none.</summary>
    public static string Uv(decimal? value) => value is { } v ? $"UV {Whole(v)}" : "UV —";

    /// <summary>A UV index as a whole number, for a sentence: <c>3</c>.</summary>
    public static string UvIndex(decimal value) => Whole(value);

    /// <summary>The CSS that turns the navigation arrow to point where a wind FROM <paramref name="degrees"/> blows to.</summary>
    public static string WindArrowStyle(decimal degrees) =>
        $"transform: rotate({((double)degrees + 180).ToString("0", CultureInfo.InvariantCulture)}deg)";

    private static string Whole(decimal v) => Math.Round(v, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    private static readonly string[] Compass = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];

    private static readonly Dictionary<string, string> CompassWords = new(StringComparer.Ordinal)
    {
        ["N"] = "north",
        ["NE"] = "north-east",
        ["E"] = "east",
        ["SE"] = "south-east",
        ["S"] = "south",
        ["SW"] = "south-west",
        ["W"] = "west",
        ["NW"] = "north-west",
    };

    /// <summary>The compass point a wind blows FROM, or null when unknown.</summary>
    public static string? CompassOf(decimal? degrees)
    {
        if (degrees is not { } d)
        {
            return null;
        }

        var normalized = ((double)d % 360 + 360) % 360;
        return Compass[(int)Math.Round(normalized / 45, MidpointRounding.AwayFromZero) % 8];
    }

    public static string? CompassWordsOf(decimal? degrees) => CompassOf(degrees) is { } point ? CompassWords[point] : null;

    // ── Dates and times ───────────────────────────────────────────────────────────────────────────

    /// <summary>An instant in the viewer's own clock, <c>07:30</c>. Read shapes carry UTC and no zone.</summary>
    public static string Clock(DateTime? utc) =>
        utc is { } t ? AsUtc(t).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) : "—";

    /// <summary><c>2 Mar 2026, 07:30</c> in the viewer's clock.</summary>
    public static string Stamp(DateTime? utc) =>
        utc is { } t ? AsUtc(t).ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture) : "—";

    public static string Date(DateOnly date) => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    public static string Date(DateTime value) => DateOnly.FromDateTime(value).ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary><c>Today</c>, <c>Tomorrow</c>, then the short weekday.</summary>
    public static string DayShort(DateOnly date, DateOnly today) =>
        date == today ? "Today" : date == today.AddDays(1) ? "Tomorrow" : date.ToString("ddd", CultureInfo.InvariantCulture);

    /// <summary><c>Sunday 25 Oct</c> — the full date behind the short name.</summary>
    public static string DayLong(DateOnly date) => date.ToString("dddd d MMM", CultureInfo.InvariantCulture);

    private static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    // ── Positions ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>A position at the weather scale, <c>59.913, 10.750</c>.</summary>
    public static string Pair3(decimal latitude, decimal longitude) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{WeatherRules.RoundCoordinate(latitude):0.000}, {WeatherRules.RoundCoordinate(longitude):0.000}");

    /// <summary>A whole-kilometre distance as text — <i>2 km</i>, <i>less than 1 km</i>; never a bar (issue #388 §6.2).</summary>
    public static string Km(int distanceKm) => distanceKm < 1 ? "less than 1 km" : $"{distanceKm} km";

    /// <summary>A picker option's distance line: <i>2 km away</i>, <i>less than 1 km away</i>, <i>distance unknown</i>.</summary>
    public static string KmAway(int? distanceKm) => distanceKm is { } km ? $"{Km(km)} away" : "distance unknown";

    /// <summary>Where a place's weather comes from: <i>from Oslo · 2 km</i>.</summary>
    public static string SourceLine(string pointName, int? distanceKm) =>
        $"from {pointName} · {(distanceKm is { } km ? Km(km) : "distance unknown")}";

    /// <summary>What a point offers, in words, from its two switches.</summary>
    public static string Offers(bool forecast, bool history) =>
        forecast && history ? "forecast and history" : forecast ? "forecast only" : history ? "history only" : "weather off";

    /// <summary>
    /// The settings change compared at the weather scale, as the server rounds it — a fourth decimal is no move.
    /// </summary>
    public static (bool Coordinates, bool Altitude, bool TimeZone) Changes(
        WeatherPointSiteDto site, decimal? latitude, decimal? longitude, int? altitude, string? timeZoneId) =>
        (latitude is not { } lat || longitude is not { } lng
            || WeatherRules.RoundCoordinate(lat) != site.Latitude || WeatherRules.RoundCoordinate(lng) != site.Longitude,
         altitude != site.AltitudeMeters,
         !string.Equals(timeZoneId ?? "", site.TimeZoneId, StringComparison.Ordinal));

    public static string Fingerprint(ExistingLocation location) =>
        location is { Latitude: { } latitude, Longitude: { } longitude, TimeZoneId: { } zone }
            ? WeatherRules.Fingerprint(latitude, longitude, location.AltitudeMeters, zone)
            : WeatherRules.NoCoordinatesFingerprint;


    /// <summary>A place a weather point can copy its position from: coordinates and a time zone.</summary>
    public static bool HasPosition(ExistingLocation location) =>
        location is { Latitude: not null, Longitude: not null, TimeZoneId: not null };
}
