namespace Odyssey.Client.Pages.Weather;

/// <summary>One measure a dashboard day tile can show (design system · Weather.jsx <c>WX_FIELDS</c>).</summary>
public sealed record WeatherTileMeasure(string Key, string Label, string Icon, string Help);

/// <summary>
/// Which measures the dashboard card's day tiles show — the reader's own choice, from the card's ⚙ (design system ·
/// Weather.jsx <c>WeatherCardSettingsDialog</c>). It holds the measures turned OFF, as persisted, so a measure added
/// later shows until the reader hides it; an unknown key is dropped. It never touches the card head's now (glyph,
/// temperature, wind), the hours panel, a place's Weather section or the event dialog.
/// </summary>
public sealed class WeatherTileMeasures
{
    public const string Temperature = "temperature";
    public const string Precipitation = "precipitation";
    public const string Wind = "wind";
    public const string Humidity = "humidity";
    public const string Pressure = "pressure";
    public const string Uv = "uv";

    /// <summary>Every measure, in the order the tile and the dialog show them.</summary>
    public static IReadOnlyList<WeatherTileMeasure> All { get; } =
    [
        new(Temperature, "Temperature", "thermostat", "Each day’s high and low"),
        new(Precipitation, "Precipitation", "water_drop", "Each day’s total"),
        new(Wind, "Wind", "air", "Each day’s mean speed and direction"),
        new(Humidity, "Humidity", "water", "Each day’s mean relative humidity"),
        new(Pressure, "Pressure", "speed", "Each day’s mean air pressure at sea level"),
        new(Uv, "UV index", "light_mode", "Clear-sky UV; each day’s highest"),
    ];

    /// <summary>Every measure shown: the default.</summary>
    public static WeatherTileMeasures ShowAll { get; } = new([]);

    private readonly HashSet<string> hidden;

    private WeatherTileMeasures(IEnumerable<string> hidden) =>
        this.hidden = new HashSet<string>(hidden.Where(key => All.Any(m => m.Key == key)), StringComparer.Ordinal);

    /// <summary>From the persisted list of hidden keys; null or empty shows everything.</summary>
    public static WeatherTileMeasures FromHidden(IEnumerable<string>? hidden) =>
        hidden is null ? ShowAll : new WeatherTileMeasures(hidden);

    public bool Shows(string key) => !hidden.Contains(key);

    /// <summary>The hidden keys in display order, for persisting.</summary>
    public List<string> Hidden => [.. All.Where(m => hidden.Contains(m.Key)).Select(m => m.Key)];

    public bool ShowsEverything => hidden.Count == 0;

    /// <summary>Whether any of the facts under the precipitation line (wind, humidity, pressure, UV) shows.</summary>
    public bool ShowsAnyFact => Shows(Wind) || Shows(Humidity) || Shows(Pressure) || Shows(Uv);

    public WeatherTileMeasures With(string key, bool shown)
    {
        var next = new HashSet<string>(hidden, StringComparer.Ordinal);
        if (shown)
        {
            next.Remove(key);
        }
        else
        {
            next.Add(key);
        }

        return new WeatherTileMeasures(next);
    }
}
