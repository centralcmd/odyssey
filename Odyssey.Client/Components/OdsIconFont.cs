namespace Odyssey.Client.Components;

/// <summary>
/// Whether an icon name is a Material Icons ligature or a typeset mark the icon font has no glyph for
/// (e.g. "§"), and the class an icon span takes for each.
/// </summary>
public static class OdsIconFont
{
    /// <summary>A Material Icons ligature is all-lowercase ASCII letters, digits and underscores
    /// (e.g. "attach_file"); anything else (e.g. "§") is a literal mark.</summary>
    public static bool IsLigature(string? icon) =>
        !string.IsNullOrEmpty(icon) && icon.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

    /// <summary>
    /// The class for a span that renders <paramref name="icon"/> in an icon's slot. A literal mark adds
    /// <c>glyph</c>, which sets it in the text font and centres it: the icon font's baseline drops it low.
    /// </summary>
    public static string Class(string? icon) =>
        string.IsNullOrEmpty(icon) || IsLigature(icon) ? "material-icons" : "material-icons glyph";
}
