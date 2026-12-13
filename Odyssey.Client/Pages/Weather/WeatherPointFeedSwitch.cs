using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Weather;

/// <summary>
/// One feed switch of the weather-point dialog (issue #699 §3.3; design system · Weather.jsx <c>WX_DIALOG_FEEDS</c>):
/// its DTO field (the key a capacity 422 names), a short id for the row's elements, the label and the help text
/// with history on and off.
/// </summary>
public sealed record WeatherPointFeedSwitch(WeatherFeedKind Kind, string Field, string Id, string Label, string HistoryOn, string HistoryOff)
{
    /// <summary>The four, in display order. <see cref="Field"/> is the closed allow-list a 422 is matched against.</summary>
    public static IReadOnlyList<WeatherPointFeedSwitch> All { get; } =
    [
        new(WeatherFeedKind.Alerts, "alertsEnabled", "al", "Weather warnings",
            "Checks MET’s warnings for this point. Past warnings are fetched for the history windows.",
            "Checks MET’s warnings for this point. History is off, so only current warnings are fetched."),
        new(WeatherFeedKind.Sun, "sunEnabled", "sn", "Sun",
            "Sunrise, sunset and day length. Past days are fetched for the history windows.",
            "Sunrise, sunset and day length. History is off, so only coming days are fetched."),
        new(WeatherFeedKind.Moon, "moonEnabled", "mn", "Moon",
            "Moonrise, moonset and phase. Past days are fetched for the history windows.",
            "Moonrise, moonset and phase. History is off, so only coming days are fetched."),
        new(WeatherFeedKind.AirQuality, "airQualityEnabled", "aq", "Air quality",
            "Air-quality forecast for points in Norway. Each hour’s forecast is kept.",
            "Air-quality forecast for points in Norway. Each hour’s forecast is kept."),
    ];
}
