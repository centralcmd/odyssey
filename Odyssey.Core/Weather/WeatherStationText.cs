using System.Globalization;
using System.Text;

namespace Odyssey.Core.Weather;

/// <summary>
/// Station text from Frost is untrusted provider input (issue #657 §7.9, S#4): a name or municipality is stripped of
/// Unicode control (Cc), format (Cf — bidi overrides included), line-separator (Zl) and paragraph-separator (Zp)
/// characters, then trimmed and cut to its column. Nothing left reads as no value.
/// </summary>
public static class WeatherStationText
{
    public static string? Clean(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                continue;
            }

            builder.Append(rune.ToString());
        }

        var clean = builder.ToString().Trim();
        if (clean.Length == 0)
        {
            return null;
        }

        if (clean.Length <= maxLength)
        {
            return clean;
        }

        // Never cut a surrogate pair in half.
        var cut = char.IsHighSurrogate(clean[maxLength - 1]) ? maxLength - 1 : maxLength;
        return clean[..cut].TrimEnd();
    }
}
