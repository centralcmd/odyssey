using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.Client.Authorization;
using Odyssey.Client.Components;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

public partial class NewsPage
{
    // ── Full-article extraction (issue #606 over backend #605) ─────────────────────────────────────
    //
    // The page holds the ONE open card's extraction state: the view (§3.2), both methods' requests, the automatic
    // request once the card has stayed open 1 s (S#5), one poll loop per running method (§10) and the automatic switch
    // to the reader's own result. Every outcome is inline in the card or the consent dialog — the typed client's result
    // is read directly and never toasted (FE#15). Collapsing the card, opening another or leaving the page cancels the
    // delay, the loops and the reads; the job keeps running and the next expand resumes polling from the detail.

    /// <summary>The automatic request waits for the card to have stayed open this long (S#5).</summary>
    public static readonly TimeSpan AutoExtractDelay = TimeSpan.FromSeconds(1);

    /// <summary>Poll every 2 s for the first 30 s of a loop, then every 5 s (§10).</summary>
    public static readonly TimeSpan FastPoll = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan SlowPoll = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan FastPollWindow = TimeSpan.FromSeconds(30);

    /// <summary>Consecutive failed reads that stop a loop (or a copy read) and show Extraction.ReadError.</summary>
    public const int MaxReadFailures = 3;

    private bool _canExtract;
    private bool _canExtractAi;

    /// <summary>The page-load options read: <c>false</c> only when it said AI is off; a failed read keeps the button (FE#12).</summary>
    private bool? _aiEnabled;

    private NewsArticleExtraction? _extraction;

    /// <summary>Articles this page already sent the automatic request for: never a second one (AC 5).</summary>
    private readonly HashSet<Guid> _autoSent = [];

    private NewsArticleSummary? _aiArticle;
    private Guid _aiKey;
    private bool _aiOpen;
    private string? _aiReturnTo;

    private bool AiAvailable => _aiEnabled != false;

    private void ReadExtractionClaims(ClaimsPrincipal user)
    {
        _canExtract = user.HasPermission(PermissionClaims.NewsExtract);
        _canExtractAi = user.HasPermission(PermissionClaims.NewsExtractAi);
    }

    /// <summary>Once per page load, and only for a <c>news.extract-ai</c> holder (S#4): may Extract with AI… render?</summary>
    private async Task ReadAiOptionsAsync()
    {
        if (!_canExtractAi)
        {
            return;
        }

        var result = await News.GetAiExtractionOptionsAsync();
        if (result is { IsSuccess: true, Value: { } options })
        {
            _aiEnabled = options.Enabled;
        }
    }

    internal NewsArticleExtraction? ExtractionOf(NewsArticleSummary article) =>
        _extraction is { } ex && ex.ArticleId == article.Id && _openId == article.Id ? ex : null;

    internal NewsExtractionBarModel? ExtractionModelOf(NewsArticleSummary article) =>
        ExtractionOf(article) is { } ex ? ModelOf(ex) : null;

    private NewsExtractionBarModel ModelOf(NewsArticleExtraction ex) =>
        NewsExtractionModel.Build(ex, _canExtract, _canExtractAi, AiAvailable, Time.GetUtcNow().UtcDateTime);

    /// <summary>
    /// The card's detail is in: the default view is the full article when a standard copy exists, else the feed text —
    /// an AI copy is never the default (§3.2, S#2). A running method resumes polling; an <c>autoEligible</c> card
    /// sends the automatic request after 1 s open, for a <c>news.extract</c> holder only.
    /// </summary>
    private void BeginExtraction(NewsArticleSummary article, NewsArticleDetail detail)
    {
        if (_extraction?.ArticleId == article.Id)
        {
            return;
        }

        EndExtraction();
        if (detail.Extraction is null)
        {
            detail.Extraction = new NewsArticleExtractionBlock();
        }

        var ex = new NewsArticleExtraction(article.Id, detail.Extraction);
        _extraction = ex;
        if (ex.View == NewsExtractionView.Full)
        {
            _ = LoadCopyAsync(ex, NewsExtractionMethod.Standard);
        }

        foreach (var method in new[] { NewsExtractionMethod.Standard, NewsExtractionMethod.Ai })
        {
            if (NewsExtractionModel.IsRunning(ex.SummaryOf(method)))
            {
                StartPolling(ex, method);
            }
        }

        if (ex.Block.AutoEligible && _canExtract && !_autoSent.Contains(article.Id))
        {
            _ = AutoExtractAsync(ex, article);
        }
    }

    /// <summary>Collapse, another card, a removed card or leaving the page: every delay, loop and read stops.</summary>
    private void EndExtraction()
    {
        if (_extraction is { } ex)
        {
            _extraction = null;
            ex.Dispose();
        }
    }

    private async Task AutoExtractAsync(NewsArticleExtraction ex, NewsArticleSummary article)
    {
        try
        {
            await Task.Delay(AutoExtractDelay, Time, ex.Life.Token);
        }
        catch (OperationCanceledException)
        {
            return; // collapsed within the second: nothing is sent
        }

        await InvokeAsync(async () =>
        {
            if (_extraction != ex || !_autoSent.Add(article.Id))
            {
                return;
            }

            await RequestStandardAsync(ex, article, NewsExtractionTrigger.Auto);
        });
    }

    /// <summary>Extract full text / Extract again / Try again / the ⋯ item.</summary>
    private async Task ExtractAsync(NewsArticleSummary article, NewsExtractionTrigger trigger)
    {
        if (ExtractionOf(article) is not { } ex || ex.Standard.Starting || NewsExtractionModel.IsRunning(ex.Block.Standard))
        {
            return;
        }

        // Try again lives in a notice that goes away once the request starts: focus moves to the bar's button (A11y#6).
        var fromNotice = ModelOf(ex).Notices.Any(n => n.Action == NewsNoticeAction.TryAgain);
        await RequestStandardAsync(ex, article, trigger);
        if (fromNotice)
        {
            await InvokeJsAsync("odsFocusFirstIn", NewsArticleExtractionBar.StandardHostId(article.Id), false, 2);
        }
    }

    private async Task RequestStandardAsync(NewsArticleExtraction ex, NewsArticleSummary article, NewsExtractionTrigger trigger)
    {
        var state = ex.Standard;
        state.Starting = true;
        state.Notice = null;
        state.Ready = false;
        StateHasChanged();

        var result = await News.RequestStandardExtractionAsync(article.Id, trigger);
        state.Starting = false;
        if (result is { IsSuccess: true, Value: { } summary })
        {
            // Applied to the cached block even when the card has closed: the next expand resumes from it.
            ex.SetSummary(NewsExtractionMethod.Standard, summary);
            if (_extraction == ex)
            {
                state.Own = true;
                state.Fresh = false;
                Say(NewsExtractionTexts.RunningStandard);
                StartPolling(ex, NewsExtractionMethod.Standard);
            }
        }
        else if (_extraction == ex)
        {
            await RequestFailedAsync(ex, article, result, trigger);
        }

        StateHasChanged();
    }

    /// <summary>A refused POST (§7.2): inline, never a toast; a 429 on the automatic request is silent (S#5).</summary>
    private async Task RequestFailedAsync(NewsArticleExtraction ex, NewsArticleSummary article,
        ApiResult<NewsArticleExtractionSummary> result, NewsExtractionTrigger trigger)
    {
        var problem = result.Problem;
        var status = result.Status;
        if (status == HttpStatusCode.NotFound && !NewsFeedback.Is(problem, NewsErrorCodes.ExtractionNotFound))
        {
            await RemoveCardAsync(article);
            return;
        }

        if (NewsFeedback.Is(problem, NewsErrorCodes.ExtractionAutoNotEligible) || NewsFeedback.Is(problem, NewsErrorCodes.ExtractionOff))
        {
            await RereadDetailAsync(ex, article);
            return;
        }

        if (status == HttpStatusCode.TooManyRequests && trigger == NewsExtractionTrigger.Auto)
        {
            return;
        }

        var notice = status == HttpStatusCode.Forbidden
            ? Notice(NewsExtractionTexts.NoLongerAllowed)
            : NewsFeedback.Is(problem, NewsErrorCodes.ExtractionNoLink) ? Notice(NewsExtractionTexts.NoLink)
            : NewsFeedback.Is(problem, NewsErrorCodes.ExtractionQueueFull) ? Notice(NewsExtractionTexts.QueueFull)
            : status == HttpStatusCode.TooManyRequests ? Notice(NewsExtractionTexts.RateLimited(result.RetryAfter))
            : Notice(NewsExtractionTexts.CouldNotStart, _canExtract ? NewsNoticeAction.TryAgain : NewsNoticeAction.None);
        ex.Standard.Notice = notice;
        Say(notice.Spoken);

        static NewsExtractionNotice Notice(string text, NewsNoticeAction action = NewsNoticeAction.None) =>
            new("request-standard", NewsExtractionMethod.Standard, Severity.Warning, text, Action: action);
    }

    /// <summary>A silent re-read of the detail (auto not eligible, extraction off, a vanished extraction).</summary>
    private async Task RereadDetailAsync(NewsArticleExtraction ex, NewsArticleSummary article)
    {
        var result = await News.GetArticleAsync(article.Id);
        if (result is not { IsSuccess: true, Value: { } detail })
        {
            return;
        }

        var fresh = detail.Extraction ?? new NewsArticleExtractionBlock();
        ex.Block.FeedMode = fresh.FeedMode;
        ex.Block.HasLink = fresh.HasLink;
        ex.Block.AutoEligible = fresh.AutoEligible;
        ex.Block.Standard = fresh.Standard;
        ex.Block.Ai = fresh.Ai;
        detail.Extraction = ex.Block;
        _details[article.Id] = new NewsArticleDetailState(NewsBodyPhase.Ready, detail);
        ex.FallBackIfGone();
        StateHasChanged();
    }

    // ── Polling (§10) ──────────────────────────────────────────────────────────────────────────────

    private void StartPolling(NewsArticleExtraction ex, NewsExtractionMethod method)
    {
        var state = ex.Of(method);
        state.StopPolling();
        var poll = CancellationTokenSource.CreateLinkedTokenSource(ex.Life.Token);
        state.Poll = poll;
        _ = PollAsync(ex, method, poll.Token);
    }

    /// <summary>
    /// One loop per open card and running method, one request in flight: every 2 s for 30 s, then every 5 s; a 429 or
    /// 503 waits its <c>Retry-After</c>; three failed reads in a row stop it with Extraction.ReadError. Nothing is said
    /// per poll. It ends on a terminal status, a collapse or the page leaving.
    /// </summary>
    private async Task PollAsync(NewsArticleExtraction ex, NewsExtractionMethod method, CancellationToken ct)
    {
        var started = Time.GetUtcNow();
        var failures = 0;
        TimeSpan? wait = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var delay = wait ?? (Time.GetUtcNow() - started < FastPollWindow ? FastPoll : SlowPoll);
                wait = null;
                await Task.Delay(delay, Time, ct);
                var result = await News.GetExtractionAsync(ex.ArticleId, method, ct);
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                if (result is { IsSuccess: true, Value: { } value })
                {
                    failures = 0;
                    var done = false;
                    await InvokeAsync(async () => done = await ApplyPolledAsync(ex, method, value));
                    if (done)
                    {
                        return;
                    }

                    continue;
                }

                if (result.Status == HttpStatusCode.NotFound)
                {
                    // The article's extraction is gone (FE#23): Idle for that method, and the detail is re-read.
                    await InvokeAsync(async () =>
                    {
                        ex.SetSummary(method, null);
                        ex.Of(method).Own = false;
                        if (_rows.FirstOrDefault(r => r.Id == ex.ArticleId) is { } article && _extraction == ex)
                        {
                            await RereadDetailAsync(ex, article);
                        }
                    });
                    return;
                }

                if (result.Status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable && result.RetryAfter is { } retryAfter)
                {
                    wait = retryAfter;
                    continue;
                }

                if (++failures >= MaxReadFailures)
                {
                    await InvokeAsync(() =>
                    {
                        ReadFailed(ex, method);
                        StateHasChanged();
                    });
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Collapsed, another card opened, or the page left.
        }
    }

    /// <summary>Applies one read; <c>true</c> once the status is terminal and the loop should stop.</summary>
    private async Task<bool> ApplyPolledAsync(NewsArticleExtraction ex, NewsExtractionMethod method, NewsArticleExtractionDetail detail)
    {
        if (_extraction != ex)
        {
            return true;
        }

        ex.SetSummary(method, detail);
        KeepCopy(ex, method, detail);
        var terminal = !NewsExtractionModel.IsRunning(detail);
        if (terminal)
        {
            await EndedAsync(ex, method, detail);
        }

        ex.FallBackIfGone();
        StateHasChanged();
        return terminal;
    }

    private static void KeepCopy(NewsArticleExtraction ex, NewsExtractionMethod method, NewsArticleExtractionDetail detail)
    {
        var state = ex.Of(method);
        if (detail.HasCopy && !detail.TextUnavailable && detail.Text is not null
            && (state.Copy is null || state.Copy.CopyExtractedAtUtc != detail.CopyExtractedAtUtc))
        {
            state.Copy = detail;
            state.CopyPhase = NewsCopyPhase.Ready;
        }
    }

    /// <summary>
    /// A run ended while the card is open. The reader's own success switches the view — unless they are reading, when
    /// the Ready line and its Show button appear instead (A11y#7); focus never moves. A notice is said once.
    /// </summary>
    private async Task EndedAsync(NewsArticleExtraction ex, NewsExtractionMethod method, NewsArticleExtractionDetail detail)
    {
        var state = ex.Of(method);
        var own = state.Own;
        state.Own = false;
        state.Fresh = true;
        var isAi = method == NewsExtractionMethod.Ai;
        if (detail.Status == NewsExtractionStatus.Succeeded && detail.HasCopy)
        {
            if (detail.TextUnavailable)
            {
                CopyUnavailable(ex, method);
                return;
            }

            if (!own)
            {
                return; // someone else's copy: the switch simply gains the option
            }

            if (await ReadingInProgressAsync(ex.ArticleId))
            {
                state.Ready = true;
                Say(isAi ? NewsExtractionTexts.ReadyAi : NewsExtractionTexts.ReadyStandard);
                return;
            }

            ex.View = NewsArticleExtraction.ViewOf(method);
            Say(isAi ? NewsExtractionTexts.SwitchedAi : NewsExtractionTexts.SwitchedStandard);
            await InvokeJsAsync("odsNewsRevealReading", NewsArticleCard.ReadingId(ex.ArticleId));
            return;
        }

        if (ModelOf(ex).Notices.FirstOrDefault(n => n.Method == method) is { } notice)
        {
            Say(notice.Spoken);
        }
    }

    /// <summary>Focus is in the reading text, or the reader scrolled past its first paragraph (§3.2).</summary>
    private async Task<bool> ReadingInProgressAsync(Guid articleId)
    {
        try
        {
            return await JS.InvokeAsync<bool>("odsNewsReadingInProgress", NewsArticleCard.ReadingId(articleId));
        }
        catch (JSException)
        {
            return false;
        }
    }

    private void ReadFailed(NewsArticleExtraction ex, NewsExtractionMethod method)
    {
        var state = ex.Of(method);
        state.Notice = new NewsExtractionNotice($"read-{method}", method, Severity.Error, NewsExtractionTexts.ReadError,
            Action: NewsNoticeAction.Retry);
        if (state.CopyPhase != NewsCopyPhase.Ready)
        {
            state.CopyPhase = NewsCopyPhase.Error;
            if (ex.View == NewsArticleExtraction.ViewOf(method))
            {
                ex.View = NewsExtractionView.Feed;
            }
        }

        Say(state.Notice.Spoken);
    }

    private void CopyUnavailable(NewsArticleExtraction ex, NewsExtractionMethod method)
    {
        var state = ex.Of(method);
        state.CopyPhase = NewsCopyPhase.Unavailable;
        state.Notice = new NewsExtractionNotice($"unavailable-{method}", method, Severity.Info, NewsExtractionTexts.CopyUnavailable);
        if (ex.View == NewsArticleExtraction.ViewOf(method))
        {
            ex.View = NewsExtractionView.Feed;
        }

        Say(state.Notice.Spoken);
    }

    // ── Versions ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>The copy switch or a ⋯ Show item: local, except a copy's first read. Focus stays where it is.</summary>
    private async Task SetViewAsync(NewsArticleSummary article, NewsExtractionView view)
    {
        if (ExtractionOf(article) is not { } ex)
        {
            return;
        }

        ex.View = view;
        ex.Standard.Ready = false;
        ex.Ai.Ready = false;
        StateHasChanged();
        if (view != NewsExtractionView.Feed && ex.Of(NewsArticleExtraction.MethodOf(view)).CopyPhase != NewsCopyPhase.Ready)
        {
            await LoadCopyAsync(ex, NewsArticleExtraction.MethodOf(view));
        }
    }

    /// <summary>Show full article / Show AI version on the Ready line; the button goes, so focus moves to the switch.</summary>
    private async Task ShowReadyAsync(NewsArticleSummary article, NewsExtractionMethod method)
    {
        await SetViewAsync(article, NewsArticleExtraction.ViewOf(method));
        Say(method == NewsExtractionMethod.Ai ? NewsExtractionTexts.ShowingAi : NewsExtractionTexts.ShowingStandard);
        await InvokeJsAsync("odsNewsFocusCheckedVersion", NewsArticleCard.ReadingId(article.Id));
    }

    /// <summary>Retry on Extraction.ReadError: a running method resumes polling, a finished one re-reads its copy.</summary>
    private async Task RetryReadAsync(NewsArticleSummary article, NewsExtractionMethod method)
    {
        if (ExtractionOf(article) is not { } ex)
        {
            return;
        }

        ex.Of(method).Notice = null;
        StateHasChanged();
        await InvokeJsAsync("odsFocusFirstIn", method == NewsExtractionMethod.Ai
            ? NewsArticleExtractionBar.AiHostId(article.Id)
            : NewsArticleExtractionBar.StandardHostId(article.Id), false, 2);
        if (NewsExtractionModel.IsRunning(ex.SummaryOf(method)))
        {
            StartPolling(ex, method);
            return;
        }

        ex.View = NewsArticleExtraction.ViewOf(method);
        await LoadCopyAsync(ex, method);
    }

    /// <summary>A version's first read: under the body skeleton; three failures show Extraction.ReadError.</summary>
    private async Task LoadCopyAsync(NewsArticleExtraction ex, NewsExtractionMethod method)
    {
        var state = ex.Of(method);
        state.CopyPhase = NewsCopyPhase.Loading;
        StateHasChanged();
        for (var attempt = 1; attempt <= MaxReadFailures; attempt++)
        {
            ApiResult<NewsArticleExtractionDetail> result;
            try
            {
                result = await News.GetExtractionAsync(ex.ArticleId, method, ex.Life.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_extraction != ex)
            {
                return;
            }

            if (result is { IsSuccess: true, Value: { } detail })
            {
                ex.SetSummary(method, detail);
                if (detail.TextUnavailable || !detail.HasCopy || detail.Text is null)
                {
                    if (detail.HasCopy)
                    {
                        CopyUnavailable(ex, method);
                    }
                    else
                    {
                        state.CopyPhase = NewsCopyPhase.None;
                        ex.FallBackIfGone();
                    }
                }
                else
                {
                    state.Copy = detail;
                    state.CopyPhase = NewsCopyPhase.Ready;
                }

                if (NewsExtractionModel.IsRunning(detail) && state.Poll is null)
                {
                    StartPolling(ex, method);
                }

                StateHasChanged();
                return;
            }

            if (result.Status == HttpStatusCode.NotFound)
            {
                ex.SetSummary(method, null);
                state.CopyPhase = NewsCopyPhase.None;
                ex.FallBackIfGone();
                if (_rows.FirstOrDefault(r => r.Id == ex.ArticleId) is { } article)
                {
                    await RereadDetailAsync(ex, article);
                }

                StateHasChanged();
                return;
            }

            if (attempt < MaxReadFailures)
            {
                try
                {
                    await Task.Delay(result.RetryAfter ?? FastPoll, Time, ex.Life.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        ReadFailed(ex, method);
        StateHasChanged();
    }

    // ── The ⋯ menu items (§3.1) and the AI consent dialog (§3.7) ───────────────────────────────────

    /// <summary>Extract full text (again), Extract with AI… and Show ‹version› for the versions not on screen.</summary>
    private IEnumerable<OdsMenuItem> ExtractionMenuFor(NewsArticleSummary article)
    {
        if (ExtractionOf(article) is not { } ex)
        {
            yield break;
        }

        var model = ModelOf(ex);
        if (model.Standard is { Running: false })
        {
            yield return new OdsMenuItem
            {
                Icon = "article",
                Label = ex.Block.Standard is not null ? "Extract full text again" : NewsExtractionTexts.ExtractFullText,
                OnClick = EventCallback.Factory.Create(this, () => ExtractAsync(article, NewsExtractionTrigger.User)),
            };
        }

        if (model.Ai is { Running: false })
        {
            yield return new OdsMenuItem
            {
                Icon = "auto_awesome",
                Label = NewsExtractionTexts.ExtractWithAi,
                OnClick = EventCallback.Factory.Create(this, () => OpenAiDialog(article, NewsArticleCard.ActionsId(article.Id))),
            };
        }

        foreach (var (view, _) in model.Versions.Where(v => v.View != ex.View))
        {
            var target = view;
            yield return new OdsMenuItem
            {
                Icon = view == NewsExtractionView.Ai ? "auto_awesome" : "subject",
                Label = view switch
                {
                    NewsExtractionView.Full => "Show full article",
                    NewsExtractionView.Ai => "Show AI version",
                    _ => "Show feed text",
                },
                OnClick = EventCallback.Factory.Create(this, () => SetViewAsync(article, target)),
            };
        }
    }

    /// <summary>Opened fresh on every press, the box never pre-ticked (user decision).</summary>
    private void OpenAiDialog(NewsArticleSummary article, string returnToId)
    {
        _aiArticle = article;
        _aiReturnTo = returnToId;
        _aiKey = Guid.NewGuid();
        _aiOpen = true;
        StateHasChanged();
    }

    private void OnAiOpenChanged(bool open) => _aiOpen = open;

    private void OnAiOptions(NewsAiExtractionOptions options) => _aiEnabled = options.Enabled;

    /// <summary>The AI request was queued: the AI wording of step 2, then polling; success switches to the AI version.</summary>
    private void AiStarted(NewsArticleSummary article, NewsArticleExtractionSummary summary)
    {
        if (ExtractionOf(article) is not { } ex)
        {
            if (_details.GetValueOrDefault(article.Id)?.Detail?.Extraction is { } block)
            {
                block.Ai = summary;
            }

            return;
        }

        ex.SetSummary(NewsExtractionMethod.Ai, summary);
        ex.Ai.Own = true;
        ex.Ai.Fresh = false;
        ex.Ai.Ready = false;
        ex.Ai.Notice = null;
        Say(NewsExtractionTexts.RunningAi);
        StartPolling(ex, NewsExtractionMethod.Ai);
        StateHasChanged();
    }
}
