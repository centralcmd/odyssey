using Odyssey.Context;
using Odyssey.Core.Internet.News.Content;
using Odyssey.Core.Internet.News.Fetching;
using Odyssey.Dtos.Internet;

namespace Odyssey.Core.Internet.News.Extraction;

/// <summary>The extraction's derived rules (issue #605 §4.2, §5.2, §9), each written once.</summary>
public static class NewsExtractionRules
{
    /// <summary>The link the worker would fetch, or <c>null</c> when the article has none it may fetch.</summary>
    public static Uri? FetchableLink(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && NewsUrl.IsWebUrl(uri) && NewsUrlKey.CanonicalHost(uri) is not null
            ? uri
            : null;

    /// <summary>The host-throttle key of the link's host: what the claim compares with <c>NewsHostThrottle</c> (R1).</summary>
    public static byte[] HostKeyOf(Uri link) => NewsHostThrottleGate.KeyOf(NewsUrlKey.CanonicalHost(link)!);

    /// <summary>Whether a client acting on <c>autoEligible</c> may start the standard extraction now.</summary>
    public static bool AutoEligible(NewsFeed feed, NewsArticle article, NewsArticleExtraction? standard) =>
        feed.ExtractionMode == NewsExtractionMode.Auto
        && FetchableLink(article.Link) is not null
        && article.BodyLength < feed.ExtractionThresholdChars
        && standard is null;

    /// <summary>
    /// A copy is stale when the feed revised the article since it was made (A#11, R5): the content hash (title, author,
    /// link and body) differs, or the link key differs null-safely.
    /// </summary>
    public static bool IsStale(NewsArticleExtraction row, NewsArticle article) =>
        row.CopyExtractedAtUtc is not null
        && (!Same(row.CopySourceContentHash, article.ContentHash) || !Same(row.CopySourceLinkKeyHash, article.LinkKeyHash));

    public static NewsArticleExtractionBlock Block(NewsFeed feed, NewsArticle article, NewsArticleExtraction? standard, NewsArticleExtraction? ai) => new()
    {
        FeedMode = feed.ExtractionMode,
        HasLink = FetchableLink(article.Link) is not null,
        AutoEligible = AutoEligible(feed, article, standard),
        Standard = standard is null ? null : Summary<NewsArticleExtractionSummary>(standard, article),
        Ai = ai is null ? null : Summary<NewsArticleExtractionSummary>(ai, article),
    };

    public static T Summary<T>(NewsArticleExtraction row, NewsArticle article)
        where T : NewsArticleExtractionSummary, new() => new()
        {
            Method = row.Method,
            Status = row.Status,
            FailureCode = row.FailureCode,
            RequestedAtUtc = row.RequestedAtUtc,
            CompletedAtUtc = row.CompletedAtUtc,
            HasCopy = row.CopyExtractedAtUtc is not null,
            CopyExtractedAtUtc = row.CopyExtractedAtUtc,
            CopyTextLength = row.CopyTextLength,
            CopyIsStale = IsStale(row, article),
        };

    /// <summary>The curated failure code for a page fetch that did not deliver a body (§9, A#10).</summary>
    public static string FailureCodeOf(NewsHttpResult result) => result.ErrorKind switch
    {
        NewsFeedErrorKind.Network => NewsExtractionFailureCodes.Network,
        NewsFeedErrorKind.Timeout => NewsExtractionFailureCodes.Timeout,
        NewsFeedErrorKind.Tls => NewsExtractionFailureCodes.Tls,
        NewsFeedErrorKind.HttpStatus => NewsExtractionFailureCodes.HttpStatus,
        NewsFeedErrorKind.Gone => NewsExtractionFailureCodes.Gone,
        NewsFeedErrorKind.BlockedAddress when result.HttpStatus is >= 300 and < 400 => NewsExtractionFailureCodes.TooManyRedirects,
        NewsFeedErrorKind.BlockedAddress => NewsExtractionFailureCodes.BlockedAddress,
        NewsFeedErrorKind.TooManyRedirects => NewsExtractionFailureCodes.TooManyRedirects,
        NewsFeedErrorKind.TooLarge => NewsExtractionFailureCodes.TooLarge,
        NewsFeedErrorKind.Unsupported => NewsExtractionFailureCodes.UnsupportedEncoding,
        NewsFeedErrorKind.NotAFeed => NewsExtractionFailureCodes.NotHtml,
        NewsFeedErrorKind.ParseError => NewsExtractionFailureCodes.UnsupportedEncoding,
        _ => NewsExtractionFailureCodes.Network,
    };

    private static bool Same(byte[]? left, byte[]? right) =>
        left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);
}
