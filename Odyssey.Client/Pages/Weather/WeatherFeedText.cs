using System.Globalization;
using Odyssey.Client.Components;
using Odyssey.Dtos.Weather;

namespace Odyssey.Client.Pages.Weather;

/// <summary>
/// Presentation thresholds of the MET feed sections (issue #699 §3.5). Client presentation choices, not server
/// caps: every server cap is named from <see cref="WeatherRules"/> and <see cref="AirQualityBands"/>.
/// </summary>
public static class WeatherFeedUi
{
    /// <summary>The warnings a section lists before "Show {N} more".</summary>
    public const int AlertListPageSize = 50;

    /// <summary>Above this many days the sun-and-moon table sits behind "Show all {N} days".</summary>
    public const int TableCollapseDays = 31;

    /// <summary>Above this many hours the air-quality table starts closed.</summary>
    public const int TableCollapseRows = 48;
}

/// <summary>A pollutant as shown (<see cref="Short"/>, aria-hidden) and as read (<see cref="Spoken"/>, sr-only).</summary>
public sealed record WeatherPollutantText(string Short, string Spoken);

/// <summary>
/// The one wording registry of the MET feeds (issue #699; design system · Weather.jsx <c>WX_FEED_TEXT</c>): colour,
/// phase, band, pollutant, feed and status words, the backfill line and the closed language switch.
/// </summary>
public static class WeatherFeedText
{
    public static string Colour(WeatherAwarenessColour colour) => colour switch
    {
        WeatherAwarenessColour.Green => "Green",
        WeatherAwarenessColour.Yellow => "Yellow",
        WeatherAwarenessColour.Orange => "Orange",
        WeatherAwarenessColour.Red => "Red",
        _ => colour.ToString(),
    };

    /// <summary>The chip tone that repeats a warning's colour word: Yellow and Orange share one on purpose.</summary>
    public static OdsChipTone ColourTone(WeatherAwarenessColour colour) => colour switch
    {
        WeatherAwarenessColour.Red => OdsChipTone.Error,
        WeatherAwarenessColour.Yellow or WeatherAwarenessColour.Orange => OdsChipTone.Warning,
        _ => OdsChipTone.Outline,
    };

    /// <summary>The banner's severity from the highest level: 2–3 warning, 4 error.</summary>
    public static MudBlazor.Severity AlertSeverity(int level) => level >= 4 ? MudBlazor.Severity.Error : MudBlazor.Severity.Warning;

    public static string MoonPhase(MoonPhase phase) => phase switch
    {
        Dtos.Weather.MoonPhase.NewMoon => "New moon",
        Dtos.Weather.MoonPhase.WaxingCrescent => "Waxing crescent",
        Dtos.Weather.MoonPhase.FirstQuarter => "First quarter",
        Dtos.Weather.MoonPhase.WaxingGibbous => "Waxing gibbous",
        Dtos.Weather.MoonPhase.FullMoon => "Full moon",
        Dtos.Weather.MoonPhase.WaningGibbous => "Waning gibbous",
        Dtos.Weather.MoonPhase.LastQuarter => "Last quarter",
        Dtos.Weather.MoonPhase.WaningCrescent => "Waning crescent",
        _ => phase.ToString(),
    };

    public static string Band(AirQualityBand band) => band switch
    {
        AirQualityBand.Low => "Low",
        AirQualityBand.Medium => "Medium",
        AirQualityBand.High => "High",
        AirQualityBand.VeryHigh => "Very high",
        _ => band.ToString(),
    };

    /// <summary>The theme-aware text class of a band (never a -500 step): low, medium, or high for High and Very high.</summary>
    public static string BandClass(AirQualityBand band) => band switch
    {
        AirQualityBand.High or AirQualityBand.VeryHigh => "wx-band wx-band-high",
        AirQualityBand.Medium => "wx-band wx-band-medium",
        _ => "wx-band wx-band-low",
    };

    public static WeatherPollutantText Pollutant(AirQualityPollutant pollutant) => pollutant switch
    {
        AirQualityPollutant.No2 => new("NO₂", "nitrogen dioxide"),
        AirQualityPollutant.Pm10 => new("PM₁₀", "coarse particles PM10"),
        AirQualityPollutant.Pm25 => new("PM₂.₅", "fine particles PM2.5"),
        AirQualityPollutant.O3 => new("O₃", "ozone"),
        _ => new(pollutant.ToString(), pollutant.ToString()),
    };

    public static string FeedName(WeatherFeedKind kind) => kind switch
    {
        WeatherFeedKind.Alerts => "Weather warnings",
        WeatherFeedKind.Sun => "Sun",
        WeatherFeedKind.Moon => "Moon",
        WeatherFeedKind.AirQuality => "Air quality",
        _ => kind.ToString(),
    };

    /// <summary>The short word of a point row's feed chip.</summary>
    public static string ChipName(WeatherFeedKind kind) => kind switch
    {
        WeatherFeedKind.Alerts => "Warnings",
        WeatherFeedKind.AirQuality => "Air",
        _ => FeedName(kind),
    };

    public static string FeedIcon(WeatherFeedKind kind) => kind switch
    {
        WeatherFeedKind.Alerts => "warning_amber",
        WeatherFeedKind.Sun => "wb_twilight",
        WeatherFeedKind.Moon => "nightlight",
        _ => "air",
    };

    /// <summary>
    /// The CLOSED language switch (#699 §6.5): only <c>no</c> sets <c>lang="nb"</c>; anything else, <c>en</c> included,
    /// sets nothing. The stored value is never interpolated.
    /// </summary>
    public static string? Lang(string? language) => language == WeatherAlertRules.LanguageNorwegian ? "nb" : null;

    /// <summary>A whole number with en-GB thousands separators: <c>1,240</c>.</summary>
    public static string Number(int n) => n.ToString("N0", CultureInfo.GetCultureInfo("en-GB"));

    /// <summary>A count in the feed's own backfill unit: months for warnings, days for sun and moon, runs for air quality.</summary>
    public static string Units(WeatherFeedKind kind, int n)
    {
        var (one, many) = kind switch
        {
            WeatherFeedKind.Alerts => ("month", "months"),
            WeatherFeedKind.AirQuality => ("run", "runs"),
            _ => ("day", "days"),
        };
        return $"{Number(n)} {(n == 1 ? one : many)}";
    }

    /// <summary>The backfill line of a point's feed tile, by state.</summary>
    public static string Backfill(WeatherPointFeed feed)
    {
        var b = feed.Backfill;
        return b.State switch
        {
            WeatherFeedBackfillState.Pending => $"History queued · {Units(feed.Kind, b.Remaining)} to fetch",
            WeatherFeedBackfillState.InProgress => $"Fetching history · {Units(feed.Kind, b.Remaining)} left · {Number(b.RequestsUsedToday)} requests today",
            WeatherFeedBackfillState.Complete => "History complete",
            WeatherFeedBackfillState.WaitingForProvider => "Up to date with MET’s archive",
            WeatherFeedBackfillState.Paused => b.RequestsUsedToday == 0 && b.Remaining > 0
                ? "Paused: the daily limit is 0"
                : $"Paused until tomorrow · {Number(b.RequestsUsedToday)} requests today",
            _ => "History is off",
        };
    }

    /// <summary>The air-quality feed's own words for <see cref="WeatherFetchFailureKind.OutsideCoverage"/>.</summary>
    public const string OutsideAirQualityArea = "Outside MET’s air-quality area (Norway only)";

    /// <summary>A feed's failure in words: the shared weather wording, except air quality outside its area.</summary>
    public static WeatherFailureInfo? Failure(WeatherFeedKind kind, WeatherFetchFailureKind? failure) =>
        kind == WeatherFeedKind.AirQuality && failure == WeatherFetchFailureKind.OutsideCoverage
            ? new WeatherFailureInfo(OutsideAirQualityArea, "")
            : WeatherVisuals.FailureOf(failure);

    /// <summary>A warning's status word from server fields only, first match wins; the client compares no times.</summary>
    public static string AlertStatus(WeatherAlertDto alert) =>
        alert.MessageType == WeatherAlertMessageType.Cancel ? "Cancelled"
        : alert.IsSuperseded ? "Updated"
        : alert.IsActive ? "Active"
        : alert.IsUpcoming ? "Upcoming"
        : alert.HasEnded ? "Ended"
        : "Scheduled";

    /// <summary>A row the list mutes: an updated or cancelled warning.</summary>
    public static bool IsMuted(WeatherAlertDto alert) => alert.IsSuperseded || alert.MessageType == WeatherAlertMessageType.Cancel;

    // ── Times, in the POINT's zone ────────────────────────────────────────────────────────────────
    // Alert, sun and moon times arrive with the point's own offset, so their wall clock is the value's own.

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string Clock(DateTimeOffset value) => value.ToString("HH:mm", Invariant);

    public static string DayClock(DateTimeOffset value) => value.ToString("ddd HH:mm", Invariant);

    public static string ShortDateClock(DateTimeOffset value) => value.ToString("d MMM HH:mm", Invariant);

    /// <summary>The full date a screen reader hears after a short time: <c>Thursday 12 December 2026</c>.</summary>
    public static string LongDate(DateTimeOffset value) => value.ToString("dddd d MMMM yyyy", Invariant);

    /// <summary>The ISO form for <c>&lt;time datetime&gt;</c>, with its offset.</summary>
    public static string Iso(DateTimeOffset value) => value.ToString("yyyy-MM-dd'T'HH:mm:sszzz", Invariant);

    /// <summary>A UTC instant in the point's zone; the instant's own UTC when the zone is unknown.</summary>
    public static DateTimeOffset InZone(DateTime utc, TimeZoneInfo? zone)
    {
        var instant = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
        return zone is null ? instant : instant.ToOffset(zone.GetUtcOffset(instant));
    }

    /// <summary>The point's zone by IANA id, or null when it cannot be found.</summary>
    public static TimeZoneInfo? Zone(string? timeZoneId) => Journal.LocationVisuals.FindZone(timeZoneId);

    /// <summary>Daylight as <c>5 h 56 min</c>; a full day as <c>24 h</c>.</summary>
    public static string DayLength(int minutes) => minutes >= 1440 ? "24 h" : $"{minutes / 60} h {minutes % 60} min";

    /// <summary>The chart axis form of a day length: <c>5:56</c>.</summary>
    public static string HoursMinutes(int minutes) => $"{minutes / 60}:{minutes % 60:00}";

    /// <summary><c>1 Dec 2026 – 8 Dec 2026</c>.</summary>
    public static string Range(DateOnly from, DateOnly to) => $"{WeatherVisuals.Date(from)} – {WeatherVisuals.Date(to)}";

    /// <summary>The inline range error, naming the effective cap.</summary>
    public static string RangeTooLong(int cap) => $"Choose at most {cap} days.";

    /// <summary>The clock relative times are measured from; a seam for bUnit.</summary>
    internal static Func<DateTime> UtcNow = static () => DateTime.UtcNow;

    /// <summary><see cref="Ago(DateTime, DateTime)"/> from now; "never" when there is no time.</summary>
    public static string Ago(DateTime? utc) => utc is { } t ? Ago(t, UtcNow()) : "never";

    /// <summary>"Checked 12 min ago" style relative time; the kit's wording (just now · N min ago · N h ago · yesterday).</summary>
    public static string Ago(DateTime utc, DateTime nowUtc)
    {
        var minutes = (int)Math.Round((nowUtc - DateTime.SpecifyKind(utc, DateTimeKind.Utc)).TotalMinutes);
        return minutes switch
        {
            < 1 => "just now",
            < 60 => $"{minutes} min ago",
            < 60 * 24 => $"{(int)Math.Round(minutes / 60.0)} h ago",
            < 60 * 48 => "yesterday",
            _ => WeatherVisuals.Date(utc),
        };
    }

    /// <summary>The <c>Try again</c> result announcement for the warnings banner.</summary>
    public static string AlertsLoaded(int count, string pointName) =>
        count == 0 ? $"No weather warnings for {pointName}." : $"{count} weather {(count == 1 ? "warning" : "warnings")} for {pointName}.";
}

/// <summary>Where one feed read on the dashboard card stands.</summary>
public enum WeatherFeedLoad
{
    /// <summary>Not requested, or a quiet outcome (off, no data, outside coverage): nothing shows.</summary>
    Omitted,
    Loading,
    Ok,
    Error,
}
