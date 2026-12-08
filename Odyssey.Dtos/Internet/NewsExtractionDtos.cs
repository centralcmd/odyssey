using System.ComponentModel.DataAnnotations;

namespace Odyssey.Dtos.Internet;

// Full-article extraction DTOs (issue #605 §5). The URL fetched is always the article's stored link: no request names
// a URL, a feed or another article.

/// <summary>The article detail's <c>extraction</c> block (§5.2).</summary>
public sealed record NewsArticleExtractionBlock
{
    public NewsExtractionMode FeedMode { get; set; }

    public bool HasLink { get; set; }

    /// <summary>Automatic feed, a link, a feed body shorter than the threshold, and no standard extraction yet.</summary>
    public bool AutoEligible { get; set; }

    public NewsArticleExtractionSummary? Standard { get; set; }

    public NewsArticleExtractionSummary? Ai { get; set; }
}

/// <summary>One method's latest request and its stored copy (§5.2). Never a user id, a lease field or provenance.</summary>
public record NewsArticleExtractionSummary
{
    public NewsExtractionMethod Method { get; set; }

    public NewsExtractionStatus Status { get; set; }

    /// <summary>A curated code from <see cref="NewsExtractionFailureCodes"/>; never a remote or provider message.</summary>
    public string? FailureCode { get; set; }

    public DateTime RequestedAtUtc { get; set; }

    public DateTime? CompletedAtUtc { get; set; }

    public bool HasCopy { get; set; }

    public DateTime? CopyExtractedAtUtc { get; set; }

    public int? CopyTextLength { get; set; }

    /// <summary>The feed revised the article's body, title or link since the copy was made.</summary>
    public bool CopyIsStale { get; set; }
}

/// <summary><c>GET /api/news-articles/{id}/extractions/{method}</c> (§5.3).</summary>
public sealed record NewsArticleExtractionDetail : NewsArticleExtractionSummary
{
    /// <summary>The current copy as plain text, at most <see cref="NewsLimits.MaxBodyLength"/>; <c>null</c> without one.</summary>
    public string? Text { get; set; }

    /// <summary>The store reports the copy's file missing.</summary>
    public bool TextUnavailable { get; set; }

    /// <summary>The standard copy's stored images, in display order; served by the article's image endpoint.</summary>
    public List<NewsArticleImageItem> Images { get; set; } = [];

    /// <summary>True for the AI method: the label every client must show.</summary>
    public bool AiExtracted { get; set; }

    /// <summary>The final host of the fetch that produced the copy; a host only.</summary>
    public string? FetchedHost { get; set; }

    /// <summary>The page's language (BCP 47); <c>null</c> means "use the article's".</summary>
    public string? Language { get; set; }
}

/// <summary>The body of <c>POST …/extractions/standard</c> (§5.4).</summary>
public sealed record NewsStandardExtractionRequest
{
    [Required]
    [EnumDataType(typeof(NewsExtractionTrigger))]
    public NewsExtractionTrigger? Trigger { get; set; }
}

/// <summary>The body of <c>POST …/extractions/ai</c> (§5.5). Consent must be <c>true</c>; the version must be current.</summary>
public sealed record NewsAiExtractionRequest
{
    [Required]
    public bool? Consent { get; set; }

    [Required]
    [StringLength(NewsLimits.MaxDisclosureVersionLength)]
    public string? DisclosureVersion { get; set; }
}

/// <summary>
/// What <c>POST /api/news-feeds/{id}/extractions/{method}</c> did: the articles it queued, and how many more of the feed's
/// articles with a link and no request of that method are still waiting for a free queue place (or, for AI, a free AI
/// extraction today). The client says to run it again while <see cref="RemainingCount"/> is above zero.
/// </summary>
public sealed record NewsFeedExtractionResult
{
    public int QueuedCount { get; set; }

    public int RemainingCount { get; set; }
}

/// <summary><c>GET /api/news-ai-extraction/options</c> (§5.6): every value served, none compiled into a client.</summary>
public sealed record NewsAiExtractionOptions
{
    /// <summary>The setting is on and the credential is readable.</summary>
    public bool Enabled { get; set; }

    public string Processor { get; set; } = string.Empty;

    public string ProcessorRegion { get; set; } = string.Empty;

    public string LawfulBasis { get; set; } = string.Empty;

    public string PrivacyNoticeUrl { get; set; } = string.Empty;

    /// <summary>What is sent, in the server's words; a client renders it verbatim.</summary>
    public string DisclosureText { get; set; } = string.Empty;

    public string DisclosureVersion { get; set; } = string.Empty;

    public int MaxPerDay { get; set; }

    public int RemainingToday { get; set; }

    public int MaxInputChars { get; set; }
}

/// <summary>The curated failure codes a worker outcome carries (§9). A client maps each to its own sentence.</summary>
public static class NewsExtractionFailureCodes
{
    public const string Network = "network";
    public const string Timeout = "timeout";
    public const string Tls = "tls";
    public const string HttpStatus = "http-status";
    public const string Gone = "gone";
    public const string BlockedAddress = "blocked-address";
    public const string TooManyRedirects = "too-many-redirects";
    public const string TooLarge = "too-large";
    public const string UnsupportedEncoding = "unsupported-encoding";
    public const string NotHtml = "not-html";
    public const string TooComplex = "too-complex";
    public const string QuotaReached = "quota-reached";
    public const string Interrupted = "interrupted";
    public const string NotStarted = "not-started";
    public const string AiDailyCap = "ai-daily-cap";
    public const string AiUnavailable = "ai-unavailable";
    public const string AiProviderError = "ai-provider-error";
    public const string AiRefused = "ai-refused";
    public const string AiMalformed = "ai-malformed";
    public const string AiTruncated = "ai-truncated";
    public const string AiDisclosureChanged = "ai-disclosure-changed";
    public const string AiDestinationChanged = "ai-destination-changed";

    /// <summary>The feed's extraction was turned off, or its link removed, after the request was queued.</summary>
    public const string Off = "off";
}
