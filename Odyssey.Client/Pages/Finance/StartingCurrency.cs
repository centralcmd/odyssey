using Odyssey.Client.Components;

namespace Odyssey.Client.Pages.Finance;

/// <summary>
/// The currency a new amount starts in when no owning record supplies one: the user's default currency, as the
/// picker spells it.
/// </summary>
internal static class StartingCurrency
{
    /// <summary>
    /// The option for <paramref name="preferred"/>, or null when it is unset or no longer offered (an archived
    /// currency), so the caller never opens on a code its own picker cannot show.
    /// </summary>
    public static string? From(string? preferred, IEnumerable<OdsOption> options) =>
        string.IsNullOrWhiteSpace(preferred)
            ? null
            : options.FirstOrDefault(o => string.Equals(o.Value, preferred, StringComparison.OrdinalIgnoreCase))?.Value;
}
