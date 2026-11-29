using Odyssey.Dtos.Internet;

namespace Odyssey.Core.Internet.News.Extraction;

/// <summary>
/// The extraction queue's compile-time timing (issue #605 §3 *Timing*). News-owned: nothing here references the recipe
/// import, whose formula the AI lease follows; a test pins that the two agree (N6).
/// </summary>
public static class NewsExtractionTiming
{
    /// <summary>The worker tick.</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    /// <summary>The whole page fetch: every hop, the body and the decompression.</summary>
    public static readonly TimeSpan PageFetchBudget = TimeSpan.FromSeconds(20);

    /// <summary>A Queued row no worker claimed within this ends <c>Failed / not-started</c> (A5#6).</summary>
    public static readonly TimeSpan UnclaimedTimeout = TimeSpan.FromMinutes(15);

    /// <summary>How many of the oldest claimable Queued rows one tick tries.</summary>
    public const int ClaimCandidates = 5;

    /// <summary>A Standard row whose lease expired is reclaimed once; at the second expiry it fails (A#4).</summary>
    public const int MaxAttempts = 2;

    /// <summary>The upper bound of the per-attempt AI transport timeout (the file-analysis timeout setting).</summary>
    public const int MaxAiTimeoutSeconds = 140;

    /// <summary>The Standard lease: 1.5 × the fetch budget + 2 min (2.5 min).</summary>
    public static readonly TimeSpan StandardLease = (PageFetchBudget * 3 / 2) + TimeSpan.FromMinutes(2);

    /// <summary>The AI provider budget: one attempt plus the transport's one retry.</summary>
    public static TimeSpan AiTotalRequestTimeout(int timeoutSeconds) =>
        TimeSpan.FromSeconds(Math.Min(timeoutSeconds, MaxAiTimeoutSeconds)) * 2;

    /// <summary>The AI lease: the recipe-import lease shape plus the page fetch (8 min 20 s at the default 120 s).</summary>
    public static TimeSpan AiLease(int timeoutSeconds) =>
        (AiTotalRequestTimeout(timeoutSeconds) * 3 / 2) + TimeSpan.FromMinutes(2) + PageFetchBudget;

    public static TimeSpan Lease(NewsExtractionMethod method, int aiTimeoutSeconds) =>
        method == NewsExtractionMethod.Ai ? AiLease(aiTimeoutSeconds) : StandardLease;

    /// <summary>The run log's stale window: the AI lease at the clamp, plus five minutes.</summary>
    public static readonly TimeSpan StaleAfter = AiLease(MaxAiTimeoutSeconds) + TimeSpan.FromMinutes(5);
}
