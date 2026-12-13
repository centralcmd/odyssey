namespace Odyssey.Client.Pages.Weather;

/// <summary>One measure a dashboard day tile can show (design system · Weather.jsx <c>WX_FIELDS</c>).</summary>
public sealed record WeatherTileMeasure(string Key, string Label, string Icon, string Help);

/// <summary>
/// Which measures the dashboard card's day tiles show — the forecast measures, then the MET feeds as day values (sun, moon, air quality) — the reader's own choice, from the card's ⚙ (design system ·
/// Weather.jsx <c>WeatherCardSettingsDialog</c>). It holds the measures turned OFF, as persisted, so a measure added
/// later shows until the reader hides it; an unknown key is dropped (<see cref="WeatherHiddenKeys"/>). It never touches the card head's now (glyph,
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

    // The MET feeds as day values (issue #699): they choose what the day tiles show, like the measures.
    public const string Sun = "sun";
    public const string Moon = "moon";
    public const string AirQuality = "airQuality";

    /// <summary>The feed keys among the measures — the ones the retired "Also show" group kept in its own hidden list.</summary>
    public static IReadOnlyList<string> DayFeedKeys { get; } = [Sun, Moon, AirQuality];

    /// <summary>Every measure, in the order the tile and the dialog show them.</summary>
    public static IReadOnlyList<WeatherTileMeasure> All { get; } =
    [
        new(Temperature, "Temperature", "thermostat", "Each day’s high and low"),
        new(Precipitation, "Precipitation", "water_drop", "Each day’s total"),
        new(Wind, "Wind", "air", "Each day’s mean speed and direction"),
        new(Humidity, "Humidity", "water", "Each day’s mean relative humidity"),
        new(Pressure, "Pressure", "speed", "Each day’s mean air pressure at sea level"),
        new(Uv, "UV index", "light_mode", "Clear-sky UV; each day’s highest"),
        new(Sun, "Sun", "wb_twilight", "Each day’s sunrise and sunset"),
        new(Moon, "Moon", "nightlight", "Each day’s moon phase, as how much is lit"),
        new(AirQuality, "Air quality", "air", "Each day’s highest air-quality level — MET forecasts today and tomorrow"),
    ];

    /// <summary>Every measure shown: the default.</summary>
    public static WeatherTileMeasures ShowAll { get; } = new(new WeatherHiddenKeys([.. All.Select(m => m.Key)], null));

    private static readonly IReadOnlyList<string> Keys = [.. All.Select(m => m.Key)];

    private readonly WeatherHiddenKeys hidden;

    private WeatherTileMeasures(WeatherHiddenKeys hidden) => this.hidden = hidden;

    /// <summary>From the persisted list of hidden keys; null or empty shows everything.</summary>
    public static WeatherTileMeasures FromHidden(IEnumerable<string>? hidden) =>
        hidden is null ? ShowAll : new WeatherTileMeasures(new WeatherHiddenKeys(Keys, hidden));

    public bool Shows(string key) => hidden.Shows(key);

    /// <summary>The hidden keys in display order, for persisting.</summary>
    public List<string> Hidden => hidden.Hidden;

    public bool ShowsEverything => hidden.ShowsEverything;

    /// <summary>Whether any of the facts under the precipitation line (wind, humidity, pressure, UV) shows.</summary>
    public bool ShowsAnyFact => Shows(Wind) || Shows(Humidity) || Shows(Pressure) || Shows(Uv);

    /// <summary>Whether any of the MET feed lines (sun, moon, air quality) shows.</summary>
    public bool ShowsAnyFeed => Shows(Sun) || Shows(Moon) || Shows(AirQuality);

    /// <summary>
    /// The kept choice: the hidden measures, plus Sun, Moon or Air quality hidden under the retired "Also show" group
    /// (kept then in <paramref name="hiddenFeeds"/>), which stay hidden. The next Apply rewrites both lists.
    /// </summary>
    public static WeatherTileMeasures FromKept(IEnumerable<string>? hiddenMeasures, IEnumerable<string>? hiddenFeeds) =>
        FromHidden([.. hiddenMeasures ?? [], .. (hiddenFeeds ?? []).Where(k => k is not null && DayFeedKeys.Contains(k))]);

    public WeatherTileMeasures With(string key, bool shown) => new(hidden.With(key, shown));
}
