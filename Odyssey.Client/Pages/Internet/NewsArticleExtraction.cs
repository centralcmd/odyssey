using MudBlazor;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

/// <summary>Which copy an open card shows (issue #606 §3.2): the feed's own text, the standard copy or the AI copy.</summary>
public enum NewsExtractionView { Feed, Full, Ai }

/// <summary>Where a copy's text stands in the card (§3.4, §7.1).</summary>
public enum NewsCopyPhase { None, Loading, Ready, Unavailable, Error }

/// <summary>A notice the bar shows (§3.4): its text and the sentences and button it may add.</summary>
/// <param name="Key">Unique within the bar.</param>
/// <param name="Method">The method it is about.</param>
/// <param name="Severity">Info, Warning or Error.</param>
/// <param name="Text">The sentence, from the client's own table — never a server message.</param>
/// <param name="Kept">"The earlier full article is still shown." when an older copy survives a failed re-run.</param>
/// <param name="SuggestAi">Adds "You can try Extract with AI." (the bar's button, never a second one).</param>
/// <param name="Action">The notice's one button: <see cref="NewsNoticeAction.TryAgain"/> or <see cref="NewsNoticeAction.Retry"/>.</param>
public sealed record NewsExtractionNotice(
    string Key, NewsExtractionMethod Method, Severity Severity, string Text,
    string? Kept = null, bool SuggestAi = false, NewsNoticeAction Action = NewsNoticeAction.None)
{
    /// <summary>The whole text as read once by the announcer.</summary>
    public string Spoken =>
        string.Join(' ', new[] { Text, Kept, SuggestAi ? NewsExtractionTexts.SuggestAi : null }.Where(s => !string.IsNullOrEmpty(s)));
}

/// <summary>A notice's button: Try again re-sends the standard request; Retry re-reads the copy.</summary>
public enum NewsNoticeAction { None, TryAgain, Retry }

/// <summary>The kind of one status line (§3.3, §3.4).</summary>
public enum NewsExtractionLineKind { FullView, AiView, Starting, Running, Ready, Off }

/// <summary>One status line under the bar's row; at most two (FE#17).</summary>
public sealed record NewsExtractionLine(string Key, NewsExtractionLineKind Kind, NewsExtractionMethod Method, string Text,
    NewsArticleExtractionSummary? Copy = null);

/// <summary>A method's button in the bar: its visible label (also its accessible name) and whether a run is in flight.</summary>
public sealed record NewsExtractionButton(string Label, bool Running);

/// <summary>What the bar renders for one open card — pure, built by <see cref="NewsExtractionModel.Build"/>.</summary>
public sealed record NewsExtractionBarModel(
    IReadOnlyList<(NewsExtractionView View, string Label)> Versions,
    IReadOnlyList<NewsExtractionLine> Lines,
    IReadOnlyList<NewsExtractionNotice> Notices,
    NewsExtractionButton? Standard,
    NewsExtractionButton? Ai)
{
    /// <summary>Nothing would render: one version, no button, no line and no notice — the panel looks as before.</summary>
    public bool IsEmpty => Versions.Count < 2 && Lines.Count == 0 && Notices.Count == 0 && Standard is null && Ai is null;
}

/// <summary>
/// One method's state in an open card (§3.4, §10), beside the served summary in the block: the POST in flight, whether
/// this card's own request is running (the automatic switch, §3.2), the Ready line, a result that arrived while the card
/// was open, a request-time or read notice, the loaded copy and the poll loop.
/// </summary>
public sealed class NewsExtractionMethodState
{
    public bool Starting { get; set; }

    public bool Own { get; set; }

    public bool Ready { get; set; }

    public bool Fresh { get; set; }

    /// <summary>A request-time refusal or a read failure, shown in place of the result's own notice.</summary>
    public NewsExtractionNotice? Notice { get; set; }

    public NewsArticleExtractionDetail? Copy { get; set; }

    public NewsCopyPhase CopyPhase { get; set; }

    internal CancellationTokenSource? Poll { get; set; }

    internal void StopPolling()
    {
        Poll?.Cancel();
        Poll?.Dispose();
        Poll = null;
    }
}

/// <summary>
/// The extraction state of the one open card on /news (issue #606 §3.2–§3.4), held by the page: the served block, the
/// view and both methods. Collapsing the card disposes it (the choice is not kept), and its block is written back to the
/// cached detail so the next expand starts from what this one learned.
/// </summary>
public sealed class NewsArticleExtraction : IDisposable
{
    public NewsArticleExtraction(Guid articleId, NewsArticleExtractionBlock block)
    {
        ArticleId = articleId;
        Block = block;
        View = block.Standard?.HasCopy == true ? NewsExtractionView.Full : NewsExtractionView.Feed;
    }

    public Guid ArticleId { get; }

    public NewsArticleExtractionBlock Block { get; }

    public NewsExtractionView View { get; set; }

    public NewsExtractionMethodState Standard { get; } = new();

    public NewsExtractionMethodState Ai { get; } = new();

    /// <summary>Cancelled when the card collapses or the page leaves: the auto delay, every poll and every read.</summary>
    public CancellationTokenSource Life { get; } = new();

    public NewsExtractionMethodState Of(NewsExtractionMethod method) => method == NewsExtractionMethod.Ai ? Ai : Standard;

    public NewsArticleExtractionSummary? SummaryOf(NewsExtractionMethod method) =>
        method == NewsExtractionMethod.Ai ? Block.Ai : Block.Standard;

    public void SetSummary(NewsExtractionMethod method, NewsArticleExtractionSummary? summary)
    {
        if (method == NewsExtractionMethod.Ai)
        {
            Block.Ai = summary;
        }
        else
        {
            Block.Standard = summary;
            Block.AutoEligible = false;
        }
    }

    public static NewsExtractionMethod MethodOf(NewsExtractionView view) =>
        view == NewsExtractionView.Ai ? NewsExtractionMethod.Ai : NewsExtractionMethod.Standard;

    public static NewsExtractionView ViewOf(NewsExtractionMethod method) =>
        method == NewsExtractionMethod.Ai ? NewsExtractionView.Ai : NewsExtractionView.Full;

    /// <summary>The copy behind the current view, once loaded; <c>null</c> for the feed view.</summary>
    public NewsArticleExtractionDetail? ShownCopy => View == NewsExtractionView.Feed ? null : Of(MethodOf(View)).Copy;

    /// <summary>A version that disappeared falls back to the feed text before the switch's options change (A11y#6).</summary>
    public bool FallBackIfGone()
    {
        if (View != NewsExtractionView.Feed && SummaryOf(MethodOf(View))?.HasCopy != true)
        {
            View = NewsExtractionView.Feed;
            return true;
        }

        return false;
    }

    public void Dispose()
    {
        Standard.StopPolling();
        Ai.StopPolling();
        Life.Cancel();
        Life.Dispose();
    }
}

/// <summary>Every sentence the extraction surfaces say (issue #606 §3.3–§3.7, §7.2). No processor or model is named here.</summary>
public static class NewsExtractionTexts
{
    public const string FeedText = "Feed text";
    public const string FullArticle = "Full article";
    public const string AiVersion = "AI version";

    public const string ExtractFullText = "Extract full text";
    public const string ExtractAgain = "Extract again";
    public const string Extracting = "Extracting…";
    public const string ExtractWithAi = "Extract with AI…";
    public const string ExtractingWithAi = "Extracting with AI…";

    public const string Starting = "Starting extraction…";
    public const string RunningStandard = "Extracting the full article…";
    public const string RunningAi = "Extracting with AI…";
    public const string ReadyStandard = "Full article ready.";
    public const string ReadyAi = "AI version ready.";
    public const string SwitchedStandard = "Full article loaded. Now showing the full article.";
    public const string SwitchedAi = "AI version loaded. Now showing the AI-extracted version.";
    public const string ShowingStandard = "Now showing the full article.";
    public const string ShowingAi = "Now showing the AI-extracted version.";
    public const string Off = "Full-text extraction is off for this feed.";

    public const string ShorterThanFeed = "The full page had no more text than the feed, so the feed text is shown.";
    public const string NoContent = "No article text was found on the page.";
    public const string KeptStandard = "The earlier full article is still shown.";
    public const string KeptAi = "The earlier AI version is still available.";
    public const string SuggestAi = "You can try Extract with AI.";
    public const string CopyUnavailable = "The full article text isn’t available right now.";
    public const string ReadError = "Couldn’t load the full article.";

    public const string NoLongerAllowed = "You can no longer extract articles. Reload the page to update your access.";
    public const string NoLink = "This article has no link to extract from.";
    public const string QueueFull = "You have too many extractions waiting. Try again in a few minutes.";
    public const string RateLimitedSoon = "Too many extraction requests. Try again in a few minutes.";
    public const string CouldNotStart = "Couldn’t start the extraction.";
    public const string AiUnavailable = "AI extraction isn’t available right now.";
    public const string AiDisabled = "AI extraction is turned off by an administrator.";
    public const string AiCapReached = "No AI extractions left today. Try again tomorrow.";
    public const string AiDetailsChanged = "The AI details changed. Please review them again.";
    public const string Generic = "The extraction didn’t work.";

    /// <summary>"Too many extraction requests. Try again in 12 min." from <c>Retry-After</c> (§7.2).</summary>
    public static string RateLimited(TimeSpan? retryAfter) => retryAfter is { } wait && wait > TimeSpan.Zero
        ? $"Too many extraction requests. Try again in {Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes)).ToString(System.Globalization.CultureInfo.CurrentCulture)} min."
        : RateLimitedSoon;

    private static readonly Dictionary<string, string> FailureTexts = new(StringComparer.Ordinal)
    {
        [NewsExtractionFailureCodes.Network] = "Couldn’t reach the article’s site.",
        [NewsExtractionFailureCodes.Timeout] = "Couldn’t reach the article’s site.",
        [NewsExtractionFailureCodes.Tls] = "Couldn’t reach the article’s site.",
        [NewsExtractionFailureCodes.UnsupportedEncoding] = "The site sent the page in a format Odyssey can’t read.",
        [NewsExtractionFailureCodes.HttpStatus] = "The site refused the request.",
        [NewsExtractionFailureCodes.Gone] = "The article is no longer on the site.",
        [NewsExtractionFailureCodes.BlockedAddress] = "The link points to an address Odyssey won’t fetch.",
        [NewsExtractionFailureCodes.TooManyRedirects] = "The link redirected too many times.",
        [NewsExtractionFailureCodes.TooLarge] = "The page is too large to extract.",
        [NewsExtractionFailureCodes.NotHtml] = "The link isn’t a web page.",
        [NewsExtractionFailureCodes.TooComplex] = "The page is too complex to extract.",
        [NewsExtractionFailureCodes.QuotaReached] = "News storage is full.",
        [NewsExtractionFailureCodes.Interrupted] = "The extraction was interrupted.",
        [NewsExtractionFailureCodes.NotStarted] = "The extraction didn’t start in time. Try again.",
        [NewsExtractionFailureCodes.AiDailyCap] = "No AI extractions left today.",
        [NewsExtractionFailureCodes.AiUnavailable] = "AI extraction isn’t available right now.",
        [NewsExtractionFailureCodes.AiProviderError] = "The AI service didn’t respond.",
        [NewsExtractionFailureCodes.AiRefused] = "No article was found on the page.",
        [NewsExtractionFailureCodes.AiMalformed] = "The AI result couldn’t be used.",
        [NewsExtractionFailureCodes.AiTruncated] = "The article is too long to extract with AI.",
        [NewsExtractionFailureCodes.AiDisclosureChanged] = "The AI details changed before sending. Nothing was sent; try again to review them.",
        [NewsExtractionFailureCodes.AiDestinationChanged] = "The AI service address changed before sending. Nothing was sent.",
    };

    /// <summary>A worker failure code's sentence; an unknown or missing code reads the generic one.</summary>
    public static string Failure(string? code) =>
        code is not null && FailureTexts.TryGetValue(code, out var text) ? text : Generic;
}

/// <summary>
/// Derives the bar from the block and the card's state (issue #606 §3.2–§3.4; Odyssey Design System ·
/// ui_kits/web/News.jsx, <c>nwExtractionModel</c>). Pure, so every state is a unit test.
/// </summary>
public static class NewsExtractionModel
{
    /// <summary>A terminal result older than this shows no notice (FE#13) unless it arrived while the card was open.</summary>
    public static readonly TimeSpan NoticeWindow = TimeSpan.FromHours(24);

    public static bool IsRunning(NewsArticleExtractionSummary? summary) =>
        summary is { Status: NewsExtractionStatus.Queued or NewsExtractionStatus.Running };

    public static bool IsTerminal(NewsArticleExtractionSummary? summary) =>
        summary is
        {
            Status: NewsExtractionStatus.Succeeded or NewsExtractionStatus.Failed
            or NewsExtractionStatus.ShorterThanFeed or NewsExtractionStatus.NoContent
        };

    public static string ViewLabel(NewsExtractionView view) => view switch
    {
        NewsExtractionView.Full => NewsExtractionTexts.FullArticle,
        NewsExtractionView.Ai => NewsExtractionTexts.AiVersion,
        _ => NewsExtractionTexts.FeedText,
    };

    /// <param name="extraction">The open card's state.</param>
    /// <param name="canExtract">The caller holds <c>news.extract</c>.</param>
    /// <param name="canExtractAi">The caller holds <c>news.extract-ai</c>.</param>
    /// <param name="aiAvailable">The page-load options read did not report AI off (a failed read keeps the button).</param>
    /// <param name="now">The clock, for the 24 h notice window.</param>
    public static NewsExtractionBarModel Build(NewsArticleExtraction extraction, bool canExtract, bool canExtractAi, bool aiAvailable, DateTime now)
    {
        var block = extraction.Block;
        var std = block.Standard;
        var ai = block.Ai;
        var view = extraction.View;

        var versions = new List<(NewsExtractionView, string)> { (NewsExtractionView.Feed, NewsExtractionTexts.FeedText) };
        if (std?.HasCopy == true)
        {
            versions.Add((NewsExtractionView.Full, NewsExtractionTexts.FullArticle));
        }

        if (ai?.HasCopy == true)
        {
            versions.Add((NewsExtractionView.Ai, NewsExtractionTexts.AiVersion));
        }

        var open = block.HasLink && block.FeedMode != NewsExtractionMode.Off;
        var canStd = canExtract && open;
        var canAi = canExtractAi && open && aiAvailable;

        bool Busy(NewsExtractionMethod m) => extraction.Of(m).Starting || IsRunning(extraction.SummaryOf(m));

        var lines = new List<NewsExtractionLine>();
        if (view == NewsExtractionView.Full && std?.HasCopy == true)
        {
            lines.Add(new("view", NewsExtractionLineKind.FullView, NewsExtractionMethod.Standard, string.Empty, std));
        }
        else if (view == NewsExtractionView.Ai && ai?.HasCopy == true)
        {
            lines.Add(new("view", NewsExtractionLineKind.AiView, NewsExtractionMethod.Ai, string.Empty, ai));
        }

        NewsExtractionMethod[] order = view == NewsExtractionView.Ai
            ? [NewsExtractionMethod.Ai, NewsExtractionMethod.Standard]
            : [NewsExtractionMethod.Standard, NewsExtractionMethod.Ai];
        foreach (var method in order)
        {
            if (lines.Count >= 2)
            {
                break;
            }

            var state = extraction.Of(method);
            var isAi = method == NewsExtractionMethod.Ai;
            if (state.Starting)
            {
                lines.Add(new(method.ToString(), NewsExtractionLineKind.Starting, method, NewsExtractionTexts.Starting));
            }
            else if (IsRunning(extraction.SummaryOf(method)))
            {
                lines.Add(new(method.ToString(), NewsExtractionLineKind.Running, method,
                    isAi ? NewsExtractionTexts.RunningAi : NewsExtractionTexts.RunningStandard));
            }
            else if (state.Ready)
            {
                lines.Add(new(method.ToString(), NewsExtractionLineKind.Ready, method,
                    isAi ? NewsExtractionTexts.ReadyAi : NewsExtractionTexts.ReadyStandard));
            }
        }

        if (lines.Count == 0 && block.FeedMode == NewsExtractionMode.Off && versions.Count > 1)
        {
            lines.Add(new("off", NewsExtractionLineKind.Off, NewsExtractionMethod.Standard, NewsExtractionTexts.Off));
        }

        var notices = new List<NewsExtractionNotice>();
        foreach (var (method, summary) in new[] { (NewsExtractionMethod.Standard, std), (NewsExtractionMethod.Ai, ai) })
        {
            var state = extraction.Of(method);
            if (state.Notice is { } own)
            {
                notices.Add(own);
                continue;
            }

            if (summary is null || Busy(method) || !IsFresh(summary, state.Fresh, now))
            {
                continue;
            }

            var isStd = method == NewsExtractionMethod.Standard;
            var (text, severity) = summary.Status switch
            {
                NewsExtractionStatus.ShorterThanFeed => (NewsExtractionTexts.ShorterThanFeed, Severity.Info),
                NewsExtractionStatus.NoContent => (NewsExtractionTexts.NoContent, Severity.Info),
                NewsExtractionStatus.Failed => (NewsExtractionTexts.Failure(summary.FailureCode), Severity.Warning),
                _ => ((string?)null, Severity.Info),
            };
            if (text is null)
            {
                continue;
            }

            notices.Add(new NewsExtractionNotice(
                method.ToString(), method, severity, text,
                Kept: summary.HasCopy ? (isStd ? NewsExtractionTexts.KeptStandard : NewsExtractionTexts.KeptAi) : null,
                SuggestAi: isStd && canAi,
                Action: isStd && summary.Status == NewsExtractionStatus.Failed && canStd ? NewsNoticeAction.TryAgain : NewsNoticeAction.None));
        }

        var stdButton = canStd
            ? new NewsExtractionButton(
                Busy(NewsExtractionMethod.Standard) ? NewsExtractionTexts.Extracting
                : std is not null ? NewsExtractionTexts.ExtractAgain
                : NewsExtractionTexts.ExtractFullText,
                Busy(NewsExtractionMethod.Standard))
            : null;
        var aiButton = canAi
            ? new NewsExtractionButton(
                Busy(NewsExtractionMethod.Ai) ? NewsExtractionTexts.ExtractingWithAi : NewsExtractionTexts.ExtractWithAi,
                Busy(NewsExtractionMethod.Ai))
            : null;

        return new NewsExtractionBarModel(versions, lines, notices, stdButton, aiButton);
    }

    /// <summary>A terminal result is worth a notice while it is under a day old, or arrived while this card was open.</summary>
    public static bool IsFresh(NewsArticleExtractionSummary summary, bool arrivedWhileOpen, DateTime now) =>
        summary.CompletedAtUtc is { } completed
        && (arrivedWhileOpen || now - DateTime.SpecifyKind(completed, DateTimeKind.Utc) < NoticeWindow);

    /// <summary>The notice text the announcer says once when a run ends without a usable copy; <c>null</c> otherwise.</summary>
    public static string? EndedText(NewsArticleExtractionSummary summary) => summary.Status switch
    {
        NewsExtractionStatus.ShorterThanFeed => NewsExtractionTexts.ShorterThanFeed,
        NewsExtractionStatus.NoContent => NewsExtractionTexts.NoContent,
        NewsExtractionStatus.Failed => NewsExtractionTexts.Failure(summary.FailureCode),
        _ => null,
    };
}
