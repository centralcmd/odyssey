namespace Odyssey.Client.Pages.Weather;

/// <summary>
/// The one rule behind every "the reader turned these off" choice on the weather card (issue #699 §3.2): the choice is
/// kept as the keys turned OFF, so a key added later shows until the reader hides it, and a stored key the client no
/// longer knows is dropped. <see cref="WeatherTileMeasures"/> (the day-tile measures) and <see cref="WeatherCardFeeds"/>
/// (the MET feeds) both sit on it, so the rule has one copy.
/// </summary>
public sealed class WeatherHiddenKeys
{
    private readonly IReadOnlyList<string> known;
    private readonly HashSet<string> hidden;

    /// <param name="known">Every key, in display order.</param>
    /// <param name="hidden">The persisted hidden keys; null or empty shows all. Unknown keys are dropped.</param>
    public WeatherHiddenKeys(IReadOnlyList<string> known, IEnumerable<string>? hidden)
    {
        this.known = known;
        this.hidden = new HashSet<string>((hidden ?? []).Where(key => key is not null && known.Contains(key)), StringComparer.Ordinal);
    }

    public bool Shows(string key) => !hidden.Contains(key);

    public bool ShowsEverything => hidden.Count == 0;

    /// <summary>The hidden keys in display order, for persisting.</summary>
    public List<string> Hidden => [.. known.Where(hidden.Contains)];

    public WeatherHiddenKeys With(string key, bool shown)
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

        return new WeatherHiddenKeys(known, next);
    }
}
