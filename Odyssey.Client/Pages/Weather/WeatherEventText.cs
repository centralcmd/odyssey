using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Weather;

/// <summary>
/// The words weather speaks on a journal entry, an agenda row and the event dialog (issue #363 §3.2–§3.4; design
/// system · WeatherCalendarJournal.jsx). Every number goes through <see cref="WeatherVisuals"/>, so the true minus
/// and the units have one source; this class only composes sentences.
/// </summary>
internal static class WeatherEventText
{
    /// <summary>
    /// The half the journal leaf states: the measured one when Frost has the day's high, else the forecast's.
    /// </summary>
    private static (decimal? High, decimal? Low, bool Measured) LeafHalf(WeatherDaySummary day) =>
        day.Observed is { MaxTempC: not null } || day.Forecast?.MaxTempC is null
            ? (day.Observed?.MaxTempC, day.Observed?.MinTempC, day.Observed is not null)
            : (day.Forecast.MaxTempC, day.Forecast.MinTempC, false);

    /// <summary>The figure on the journal leaf: the day's high, <i>12°C</i>.</summary>
    public static string JournalLeafFigure(WeatherDaySummary day) => WeatherVisuals.TempC(LeafHalf(day).High);

    /// <summary>
    /// The journal leaf button's accessible name, which contains its visible figure: <i>Weather: Rain, high 8°C,
    /// measured</i>. The conditions come from <see cref="WeatherVisuals.DayConditions"/>.
    /// </summary>
    public static string JournalLeafName(WeatherDaySummary day)
    {
        var (high, _, measured) = LeafHalf(day);
        var parts = new List<string>();
        if (WeatherVisuals.DayConditions(day) is { } conditions)
        {
            parts.Add(conditions.Label);
        }

        if (high is not null)
        {
            parts.Add($"high {WeatherVisuals.TempC(high)}");
        }

        parts.Add(measured ? "measured" : "forecast");
        return $"Weather: {string.Join(", ", parts)}";
    }

    /// <summary>The popover's line under its title: <i>High 8°C · low 4°C · measured</i>.</summary>
    public static string JournalLeafSummary(WeatherDaySummary day)
    {
        var (high, low, measured) = LeafHalf(day);
        var parts = new List<string>();
        if (high is not null)
        {
            parts.Add($"High {WeatherVisuals.TempC(high)}");
        }

        if (low is not null)
        {
            parts.Add($"low {WeatherVisuals.TempC(low)}");
        }

        parts.Add(measured ? "measured" : "forecast");
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Where the weather comes from, in one sentence (issue #668 §3.4). <paramref name="noun"/> is <i>entry</i> or
    /// <i>event</i>. <c>NoNearbyPoint</c> has a sentence and no point; any other read without a point, or a
    /// <c>NoNearbyPoint</c> that still names one, says nothing (fail closed). <paramref name="maxDistanceKm"/> is always
    /// the response's cutoff.
    /// </summary>
    public static string? Where(
        WeatherStatus status, WeatherResolvedFrom? from, WeatherPointRef? point, WeatherPlaceRef? place,
        WeatherPlaceMatch? placeMatch, int? distanceKm, int? maxDistanceKm, string noun)
    {
        if (status == WeatherStatus.NoNearbyPoint)
        {
            return point is null && place is not null && maxDistanceKm is { } max
                ? $"No weather point is within {max} km of {place.Name}, so this {noun} has no weather."
                : null;
        }

        if (point is null)
        {
            return null;
        }

        var noCoordinates = placeMatch == WeatherPlaceMatch.NoCoordinates && place is not null
            ? $"{place.Name} has no map coordinates."
            : $"This {noun} has no place.";
        return from switch
        {
            WeatherResolvedFrom.Nearest when place is not null => distanceKm is { } km
                ? $"Weather at {point.Name}, the nearest weather point, {WeatherVisuals.Km(km)} from {place.Name}."
                : $"Weather at {point.Name}, the nearest weather point to {place.Name}.",
            WeatherResolvedFrom.Preferred => $"Weather at {point.Name}, your default weather point. {noCoordinates}",
            WeatherResolvedFrom.Household => $"Weather at {point.Name}, the household default. {noCoordinates}",
            _ => $"Weather at {point.Name}.",
        };
    }

    /// <summary>The agenda glyph's name: <i>Weather: partly cloudy</i>, so the summary is not heard as part of the title.</summary>
    public static string? GlyphName(string? symbolCode) =>
        WeatherVisuals.SymbolOf(symbolCode) is { } symbol ? $"Weather: {symbol.Label.ToLowerInvariant()}" : null;

    /// <summary><i>6° to 9°</i>; one figure when both round to the same; never an en-dash, so a negative bound reads.</summary>
    public static string? TemperatureSpan(decimal? min, decimal? max)
    {
        var low = min is null ? null : WeatherVisuals.Temp(min);
        var high = max is null ? null : WeatherVisuals.Temp(max);
        return (low, high) switch
        {
            ({ } l, { } h) when l == h => h,
            ({ } l, { } h) => $"{l} to {h}",
            _ => high ?? low,
        };
    }

    /// <summary>
    /// <i>0.4 mm</i>, or <i>0.8 mm in 6 h</i> when the amount covers more hours than the event lasts — a short event
    /// inside a 6-hour block does not own the block's whole amount. Null when dry or unknown.
    /// </summary>
    public static string? AgendaPrecipitation(Odyssey.Dtos.Journal.WeatherEventSummary summary, double eventHours) =>
        summary.PrecipitationMm is > 0
            ? summary.PrecipitationHours is { } hours && hours > eventHours
                ? $"{WeatherVisuals.Mm(summary.PrecipitationMm)} in {hours} h"
                : WeatherVisuals.Mm(summary.PrecipitationMm)
            : null;

    /// <summary>"Past" is the event's end instant before now, both UTC: no clock or zone is involved.</summary>
    public static bool IsPast(DateTime end, DateTime utcNow) => Utc(end) < utcNow;

    internal static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
