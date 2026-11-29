using System.Diagnostics;
using System.Text;

namespace Odyssey.Core.Internet.News.Extraction;

/// <summary>
/// The linear pre-pass over a decoded article page (issue #605 §3 step 6, S#3, R3). It drops the content of
/// <c>script</c>, <c>style</c>, <c>noscript</c>, <c>template</c> and <c>svg</c> elements and HTML comments with a
/// hand-written single pass — no regular expression, so no backtracking — and polls a deadline between steps. It never
/// cuts: the caller refuses a result over the parse ceiling, so AngleSharp only ever sees a bounded page. An unclosed
/// raw-text element or comment drops to the end of the input, still in linear time.
/// </summary>
public static class NewsPagePrepass
{
    private static readonly string[] DroppedElements = ["script", "style", "noscript", "template", "svg"];

    /// <summary>The page with the dropped content removed, or <c>null</c> when the deadline passed.</summary>
    public static string? Strip(string html, TimeSpan deadline)
    {
        ArgumentNullException.ThrowIfNull(html);
        var clock = Stopwatch.StartNew();
        var output = new StringBuilder(html.Length);
        var position = 0;
        var steps = 0;
        while (position < html.Length)
        {
            if ((++steps & 0x3FF) == 0 && clock.Elapsed > deadline)
            {
                return null;
            }

            var open = html.IndexOf('<', position);
            if (open < 0)
            {
                output.Append(html, position, html.Length - position);
                break;
            }

            output.Append(html, position, open - position);
            if (string.CompareOrdinal(html, open, "<!--", 0, 4) == 0)
            {
                var close = html.IndexOf("-->", open + 4, StringComparison.Ordinal);
                position = close < 0 ? html.Length : close + 3;
                continue;
            }

            if (DroppedAt(html, open + 1) is { } name)
            {
                position = AfterEndTag(html, open + 1 + name.Length, name);
                continue;
            }

            output.Append('<');
            position = open + 1;
        }

        return output.ToString();
    }

    /// <summary>The dropped element whose start tag begins at <paramref name="index"/> (just after the <c>&lt;</c>), if any.</summary>
    private static string? DroppedAt(string html, int index)
    {
        foreach (var name in DroppedElements)
        {
            var end = index + name.Length;
            if (end <= html.Length
                && string.Compare(html, index, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (end == html.Length || IsTagNameEnd(html[end])))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>The index just past <c>&lt;/name …&gt;</c> at or after <paramref name="from"/>, or the end of the input.</summary>
    private static int AfterEndTag(string html, int from, string name)
    {
        var search = from;
        while (search < html.Length)
        {
            var close = html.IndexOf("</", search, StringComparison.Ordinal);
            if (close < 0)
            {
                return html.Length;
            }

            var nameStart = close + 2;
            var nameEnd = nameStart + name.Length;
            if (nameEnd <= html.Length
                && string.Compare(html, nameStart, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (nameEnd == html.Length || IsTagNameEnd(html[nameEnd])))
            {
                var gt = html.IndexOf('>', nameStart + name.Length);
                return gt < 0 ? html.Length : gt + 1;
            }

            search = nameStart;
        }

        return html.Length;
    }

    /// <summary>What may follow a tag name in HTML: whitespace, <c>/</c> or <c>&gt;</c>; <c>&lt;/scriptx&gt;</c> is not a script end tag.</summary>
    private static bool IsTagNameEnd(char c) => c is '>' or '/' or ' ' or '\t' or '\n' or '\r' or '\f';
}
