namespace Odyssey.Client.Pages.Weather;

/// <summary>One MET feed the dashboard card can show (design system · Weather.jsx <c>WX_CARD_FEEDS</c>).</summary>
public sealed record WeatherCardFeed(string Key, string Label, string Icon, string Help);

/// <summary>
/// Which MET feeds the dashboard card shows — the reader's own choice, the card settings' "Also show" (issue #699
/// §3.2; design system · Weather.jsx <c>WeatherCardFeedsFieldset</c>). Kept as the feeds turned OFF, by the same rule
/// as the day-tile measures (<see cref="WeatherHiddenKeys"/>). A hidden feed is not requested.
/// </summary>
public sealed class WeatherCardFeeds
{
    public const string Alerts = "alerts";
    public const string Sun = "sun";
    public const string Moon = "moon";
    public const string AirQuality = "airQuality";

    /// <summary>Every feed, in the order the dialog shows them.</summary>
    public static IReadOnlyList<WeatherCardFeed> All { get; } =
    [
        new(Alerts, "Weather warnings", "warning_amber", "Current and upcoming MET warnings for this point"),
        new(Sun, "Sun", "wb_twilight", "Sunrise, sunset and day length today"),
        new(Moon, "Moon", "nightlight", "Phase and how much is lit"),
        new(AirQuality, "Air quality", "air", "The air-quality level now and later today"),
    ];

    private static readonly IReadOnlyList<string> Keys = [.. All.Select(f => f.Key)];

    /// <summary>Every feed shown: the default.</summary>
    public static WeatherCardFeeds ShowAll { get; } = new(new WeatherHiddenKeys(Keys, null));

    private readonly WeatherHiddenKeys hidden;

    private WeatherCardFeeds(WeatherHiddenKeys hidden) => this.hidden = hidden;

    /// <summary>From the persisted list of hidden keys; null or empty shows everything.</summary>
    public static WeatherCardFeeds FromHidden(IEnumerable<string>? hidden) =>
        hidden is null ? ShowAll : new WeatherCardFeeds(new WeatherHiddenKeys(Keys, hidden));

    public bool Shows(string key) => hidden.Shows(key);

    /// <summary>The hidden keys in display order, for persisting.</summary>
    public List<string> Hidden => hidden.Hidden;

    public WeatherCardFeeds With(string key, bool shown) => new(hidden.With(key, shown));
}
