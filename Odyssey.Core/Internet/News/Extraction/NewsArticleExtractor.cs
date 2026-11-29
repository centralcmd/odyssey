using System.Diagnostics;
using System.Text;
using AngleSharp.Dom;
using Odyssey.Core.Internet.News.Content;
using Odyssey.Core.Internet.News.Html;
using Odyssey.Core.Internet.News.Parsing;
using Odyssey.Dtos;

namespace Odyssey.Core.Internet.News.Extraction;

/// <summary>Why a page yielded no extraction before its text was read.</summary>
public enum NewsPageRefusal
{
    None = 0,

    /// <summary>Over the parse ceiling after the pre-pass.</summary>
    TooLarge = 1,

    /// <summary>Over the nesting cap, the node cap or the deadline.</summary>
    TooComplex = 2,
}

/// <summary>An image candidate inside the chosen article container, in document order.</summary>
public sealed record NewsPageImage(string SourceUrl, string? AltText, int? Width, int? Height);

/// <summary>What the extractor read from one page.</summary>
public sealed record NewsPageExtraction(NewsPageRefusal Refusal, string Text, IReadOnlyList<NewsPageImage> Images, string? Language, string? Title)
{
    public static NewsPageExtraction Refused(NewsPageRefusal refusal) => new(refusal, string.Empty, [], null, null);
}

/// <summary>
/// The in-house main-content extractor (issue #605 §3 component 5, §7.7): no package, no I/O, deadline-bounded. The page
/// goes through the linear pre-pass, the 2 MiB parse ceiling and the nesting pre-scan before AngleSharp sees it (no
/// loader, no scripting); the parsed DOM is scored the way reader views do — paragraph text weighted by length and
/// commas, propagated to its parent and grandparent, discounted by link density — and the winning container is reduced
/// to text by the same walk as a feed body (<see cref="NewsHtmlText.ToPlainText(IElement, Uri?, TimeSpan?)"/>). The page
/// HTML is never stored or re-serialised.
/// </summary>
public static class NewsArticleExtractor
{
    /// <summary>The extraction's whole time budget: the pre-pass, the scoring and the walk share it.</summary>
    public static readonly TimeSpan Deadline = NewsHtmlText.DefaultDeadline;

    private const int MinParagraphChars = 25;

    private static readonly HashSet<string> Boilerplate = new(StringComparer.Ordinal)
    {
        "nav", "header", "footer", "aside", "form", "button", "iframe", "object", "embed", "dialog", "menu", "select",
    };

    private static readonly string[] UnlikelyHints =
    [
        "comment", "share", "social", "related", "sidebar", "footer", "menu", "promo", "advert", "cookie", "banner",
        "subscribe", "newsletter", "breadcrumb", "pagination", "popup", "modal", "signup",
    ];

    private static readonly HashSet<string> ParagraphLike = new(StringComparer.Ordinal) { "p", "pre", "blockquote", "li", "td" };

    /// <summary>Extracts the article of a decoded page; <paramref name="pageUrl"/> is what relative links resolve against.</summary>
    public static NewsPageExtraction Extract(string html, Uri pageUrl) => Run(html, pageUrl, wholePage: false);

    /// <summary>
    /// The page's text for the AI extractor (issue #605 §3 step 7): the same pre-pass, caps and boilerplate removal, then
    /// the WHOLE body's text instead of the scored container, so a page the scorer misreads still reaches the model.
    /// No images: the AI copy carries none.
    /// </summary>
    public static NewsPageExtraction ExtractPageText(string html, Uri pageUrl) => Run(html, pageUrl, wholePage: true);

    private static NewsPageExtraction Run(string html, Uri pageUrl, bool wholePage)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(pageUrl);
        var clock = Stopwatch.StartNew();
        var stripped = NewsPagePrepass.Strip(html, Deadline);
        if (stripped is null)
        {
            return NewsPageExtraction.Refused(NewsPageRefusal.TooComplex);
        }

        // The ceiling is in UTF-8 bytes, measured on the whole stripped page and never cut (R3).
        if (stripped.Length > NewsHtmlPrescan.MaxFragmentBytes || Encoding.UTF8.GetByteCount(stripped) > NewsHtmlPrescan.MaxFragmentBytes)
        {
            return NewsPageExtraction.Refused(NewsPageRefusal.TooLarge);
        }

        if (NewsHtmlPrescan.Check(stripped) != NewsHtmlRefusal.None)
        {
            return NewsPageExtraction.Refused(NewsPageRefusal.TooComplex);
        }

        var document = NewsHtmlText.CreateParser().ParseDocument(stripped);
        var language = NewsFeedParser.FeedLanguage(document.DocumentElement?.GetAttribute("lang"));
        var title = document.Title is { Length: > 0 } t ? NewsText.Clamp(NewsText.CleanLine(t), NewsLimits.MaxArticleTitleLength) : null;
        if (document.Body is not { } body)
        {
            return new NewsPageExtraction(NewsPageRefusal.None, string.Empty, [], language, title);
        }

        if (!RemoveBoilerplate(body, clock))
        {
            return NewsPageExtraction.Refused(NewsPageRefusal.TooComplex);
        }

        var container = wholePage ? (IElement?)body : Choose(body, clock);
        if (container is null)
        {
            return NewsPageExtraction.Refused(NewsPageRefusal.TooComplex);
        }

        var remaining = Deadline - clock.Elapsed;
        if (remaining <= TimeSpan.Zero)
        {
            return NewsPageExtraction.Refused(NewsPageRefusal.TooComplex);
        }

        var walked = NewsHtmlText.ToPlainText(container, pageUrl, remaining);
        if (walked.IsRefused)
        {
            return NewsPageExtraction.Refused(walked.Refusal == NewsHtmlRefusal.TooLarge ? NewsPageRefusal.TooLarge : NewsPageRefusal.TooComplex);
        }

        if (wholePage)
        {
            return new NewsPageExtraction(NewsPageRefusal.None, walked.Text, [], language, title);
        }

        var images = walked.Images
            .Select(i => new NewsPageImage(i.SourceUrl, i.AltText is { } alt && NewsText.CleanLine(alt) is { Length: > 0 } clean
                ? NewsText.Clamp(clean, NewsLimits.MaxImageAltTextLength) : null, i.Width, i.Height))
            .DistinctBy(i => NewsUrlKey.LinkKey(i.SourceUrl) ?? i.SourceUrl, StringComparer.Ordinal)
            .ToList();
        return new NewsPageExtraction(NewsPageRefusal.None, walked.Text, images, language, title);
    }

    /// <summary>Removes navigation, chrome and elements whose class or id names them as such. False past the caps.</summary>
    private static bool RemoveBoilerplate(IElement body, Stopwatch clock)
    {
        var doomed = new List<IElement>();
        var visited = 0;
        var stack = new Stack<IElement>();
        stack.Push(body);
        while (stack.Count > 0)
        {
            if (++visited > NewsHtmlText.MaxNodes || ((visited & 0xFF) == 0 && clock.Elapsed > Deadline))
            {
                return false;
            }

            var element = stack.Pop();
            if (element != body && (Boilerplate.Contains(element.LocalName) || LooksUnlikely(element)))
            {
                doomed.Add(element);
                continue;
            }

            for (var child = element.LastElementChild; child is not null; child = child.PreviousElementSibling)
            {
                stack.Push(child);
            }
        }

        foreach (var element in doomed)
        {
            element.Remove();
        }

        return true;
    }

    private static bool LooksUnlikely(IElement element)
    {
        if (element.LocalName is "article" or "main" or "body")
        {
            return false;
        }

        var hints = $"{element.ClassName} {element.Id}";
        if (hints.Length < 3)
        {
            return false;
        }

        foreach (var hint in UnlikelyHints)
        {
            if (hints.Contains(hint, StringComparison.OrdinalIgnoreCase)
                && !hints.Contains("article", StringComparison.OrdinalIgnoreCase)
                && !hints.Contains("content", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The article container: one substantial <c>article</c>, else the best-scored block, else <c>main</c> or the body.</summary>
    private static IElement? Choose(IElement body, Stopwatch clock)
    {
        var articles = body.QuerySelectorAll("article").Where(a => TextLength(a) >= NewsLimits.MinExtractedTextChars).ToList();
        if (articles.Count == 1)
        {
            return articles[0];
        }

        var scores = new Dictionary<IElement, double>();
        var visited = 0;
        foreach (var paragraph in body.QuerySelectorAll(string.Join(',', ParagraphLike)))
        {
            if (++visited > NewsHtmlText.MaxNodes || ((visited & 0x3F) == 0 && clock.Elapsed > Deadline))
            {
                return null;
            }

            var text = paragraph.TextContent;
            var length = text.Trim().Length;
            if (length < MinParagraphChars)
            {
                continue;
            }

            var score = 1 + text.Count(c => c is ',' or '،' or '、') + Math.Min(length / 100.0, 3);
            if (paragraph.ParentElement is { } parent)
            {
                scores[parent] = scores.GetValueOrDefault(parent) + score;
                if (parent.ParentElement is { } grandparent)
                {
                    scores[grandparent] = scores.GetValueOrDefault(grandparent) + (score / 2);
                }
            }
        }

        var best = scores
            .Select(kv => (Element: kv.Key, Score: kv.Value * (1 - LinkDensity(kv.Key))))
            .OrderByDescending(s => s.Score)
            .FirstOrDefault();
        if (best.Element is not null && best.Score > 0)
        {
            return best.Element;
        }

        return body.QuerySelector("main") ?? body;
    }

    private static int TextLength(IElement element) => element.TextContent.Trim().Length;

    private static double LinkDensity(IElement element)
    {
        var total = element.TextContent.Length;
        if (total == 0)
        {
            return 0;
        }

        var linked = element.QuerySelectorAll("a").Sum(a => a.TextContent.Length);
        return Math.Min(1, (double)linked / total);
    }
}
