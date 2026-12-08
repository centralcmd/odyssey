using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

public partial class NewsAiExtractionDialog
{
    public const string DisclosureId = "nw-ai-disclosure";
    public const string ConsentId = "nw-ai-consent";
    public const string ConsentErrorId = "nw-ai-consent-err";
    public const string ConfirmId = "nw-ai-confirm";
    public const string RetryId = "nw-ai-retry";

    [Inject] private INewsApiClient News { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    /// <summary>The article to extract. Ignored when <see cref="FeedId"/> is set.</summary>
    [Parameter] public Guid ArticleId { get; set; }

    /// <summary>
    /// The feed variant (a feed's ⋯ Extract full articles with AI…): one consent for the feed's articles not yet
    /// AI-extracted, worded for many pages; the result arrives through <see cref="OnFeedQueued"/>.
    /// </summary>
    [Parameter] public Guid? FeedId { get; set; }

    /// <summary>The feed variant's <c>200</c>: what was queued and what is still waiting.</summary>
    [Parameter] public EventCallback<NewsFeedExtractionResult> OnFeedQueued { get; set; }

    [Parameter] public bool Open { get; set; }

    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    /// <summary>The control that opened the dialog: the bar's Extract with AI… wrapper, or the card's ⋯ wrapper.</summary>
    [Parameter] public string? ReturnFocusToId { get; set; }

    /// <summary>The <c>202</c>: the request is queued (or was already running) and the card starts polling.</summary>
    [Parameter] public EventCallback<NewsArticleExtractionSummary> OnStarted { get; set; }

    /// <summary>Every options read, so the page can hide the button once AI is reported off.</summary>
    [Parameter] public EventCallback<NewsAiExtractionOptions> OnOptions { get; set; }

    internal enum Phase { Loading, Resolved, Degraded }

    private Phase _phase = Phase.Loading;
    private NewsAiExtractionOptions? _options;
    private bool _checked;
    private bool _error;
    private bool _changed;
    private bool _sending;
    private string? _failure;
    private bool _focusConsent;

    private bool Unavailable => _options is { } o && (!o.Enabled || o.RemainingToday <= 0);

    private bool ShowConfirm => _phase == Phase.Resolved && !Unavailable;

    private string RemainingText
    {
        get
        {
            var o = _options!;
            return string.Create(CultureInfo.CurrentCulture, $"{o.RemainingToday:N0} of {o.MaxPerDay:N0} AI extractions left today.");
        }
    }

    protected override Task OnInitializedAsync() => LoadAsync();

    /// <summary>Loads the options; any reload — Retry, a changed disclosure — unchecks the box (S#1).</summary>
    private async Task LoadAsync()
    {
        _phase = Phase.Loading;
        _checked = false;
        _error = false;
        _failure = null;
        StateHasChanged();
        var result = await News.GetAiExtractionOptionsAsync();
        if (result is { IsSuccess: true, Value: { } options })
        {
            _options = options;
            _phase = Phase.Resolved;
            await OnOptions.InvokeAsync(options);
        }
        else
        {
            _phase = Phase.Degraded;
        }

        StateHasChanged();
    }

    private void OnChecked(bool value)
    {
        _checked = value;
        if (value)
        {
            _error = false;
        }
    }

    private Task CloseAsync() => OpenChanged.InvokeAsync(false);

    private async Task ConfirmAsync()
    {
        if (_sending || _options is not { } options || Unavailable)
        {
            return;
        }

        if (!_checked)
        {
            _error = true;
            _focusConsent = true;
            StateHasChanged();
            return;
        }

        _sending = true;
        _failure = null;
        StateHasChanged();
        if (FeedId is { } feedId)
        {
            var queued = await News.RequestFeedAiExtractionAsync(feedId, options.DisclosureVersion);
            _sending = false;
            if (queued is { IsSuccess: true, Value: { } outcome })
            {
                await OnFeedQueued.InvokeAsync(outcome);
                await OpenChanged.InvokeAsync(false);
                return;
            }

            await ShowFailureAsync(queued.Status, queued.Problem, queued.RetryAfter);
            return;
        }

        var result = await News.RequestAiExtractionAsync(ArticleId, options.DisclosureVersion);
        _sending = false;
        if (result is { IsSuccess: true, Value: { } summary })
        {
            await OnStarted.InvokeAsync(summary);
            await OpenChanged.InvokeAsync(false);
            return;
        }

        await ShowFailureAsync(result.Status, result.Problem, result.RetryAfter);
    }

    /// <remarks>
    /// May replace the loaded <c>_options</c> (a disabled or capped answer turns the dialog Unavailable). Safe because the
    /// page renders the dialog <c>@key</c>-ed and opens it fresh on every press, so no state outlives one opening.
    /// </remarks>
    private async Task ShowFailureAsync(HttpStatusCode status, ApiProblem? problem, TimeSpan? retryAfter)
    {
        if (NewsFeedback.Is(problem, NewsErrorCodes.AiExtractionDisclosureChanged))
        {
            _changed = true;
            await LoadAsync();
            return;
        }

        if (NewsFeedback.Is(problem, NewsErrorCodes.AiExtractionDisabled))
        {
            _options!.Enabled = false;
            await OnOptions.InvokeAsync(_options);
        }
        else if (NewsFeedback.Is(problem, NewsErrorCodes.AiExtractionDailyCap))
        {
            _options!.RemainingToday = 0;
        }
        else
        {
            _failure = status switch
            {
                HttpStatusCode.Forbidden => NewsExtractionTexts.NoLongerAllowed,
                _ when NewsFeedback.Is(problem, NewsErrorCodes.AiExtractionUnavailable) => NewsExtractionTexts.AiUnavailable,
                HttpStatusCode.NotFound when FeedId is not null => "This feed no longer exists.",
                _ when NewsFeedback.Is(problem, NewsErrorCodes.ExtractionNoLink) => NewsExtractionTexts.NoLink,
                _ when NewsFeedback.Is(problem, NewsErrorCodes.ExtractionOff) => NewsExtractionTexts.Off,
                _ when NewsFeedback.Is(problem, NewsErrorCodes.ExtractionQueueFull) => NewsExtractionTexts.QueueFull,
                _ when NewsFeedback.IsBusy(problem) => NewsFeedback.BusyText,
                HttpStatusCode.TooManyRequests => NewsExtractionTexts.RateLimited(retryAfter),
                _ => NewsExtractionTexts.CouldNotStart,
            };
        }

        StateHasChanged();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusConsent)
        {
            _focusConsent = false;
            try
            {
                // The body is teleported into the dialog provider: wait two frames before focusing (gotchas).
                await JS.InvokeVoidAsync("odsFocusFirstIn", ConsentId, true, 2);
            }
            catch (JSException)
            {
                // Not rendered any more: only the focus courtesy is lost.
            }
        }
    }
}
