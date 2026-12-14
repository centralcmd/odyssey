using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

/// <summary>What the dashboard Feed card is showing.</summary>
public enum FeedCardState
{
    Loading,
    Ready,
    Error,

    /// <summary>No article feed chosen in the picker (or every chosen one is gone).</summary>
    NoFeeds,
}

/// <summary>The Feed card's kept choices (page state <see cref="FeedCard.PageStateKey"/>).</summary>
public sealed record FeedCardSettings
{
    public List<string> FeedIds { get; set; } = [];

    /// <summary>Number of articles: how many rows the card shows, 1 to <see cref="FeedCard.MaxItemsLimit"/>.</summary>
    public int MaxItems { get; set; } = FeedCard.DefaultMaxItems;

    /// <summary>Text length: each row's text is cut to this many characters at a word, unless <see cref="FullText"/>.</summary>
    public int TextLength { get; set; } = FeedCard.DefaultTextLength;

    /// <summary>Full article: the whole text; <see cref="TextLength"/> is kept for when it is unticked.</summary>
    public bool FullText { get; set; }

    /// <summary>
    /// Unread articles older than this many hours (1 to <see cref="FeedCard.MaxAgeHoursLimit"/>) are skipped, unless
    /// <see cref="KeepAll"/>. A <c>0</c> kept before Keep all existed means Keep all.
    /// </summary>
    public int MaxAgeHours { get; set; } = FeedCard.DefaultMaxAgeHours;

    /// <summary>Keep all: no age limit; <see cref="MaxAgeHours"/> is kept for when it is unticked.</summary>
    public bool KeepAll { get; set; }
}

public partial class FeedCard
{
    /// <summary>The dashboard this card sits on: its settings are kept per dashboard (<see cref="DashboardPageState"/>).</summary>
    [Parameter] public DashboardKind Dashboard { get; set; } = DashboardKind.Library;

    /// <summary>The card's own page-state key on <see cref="Dashboard"/>.</summary>
    internal string PageStateKey => DashboardPageState.Key(Dashboard, Widget);

    /// <summary>The widget's name in its page-state key.</summary>
    internal const string Widget = "feed";
    internal const int DefaultMaxItems = 5;
    internal const int DefaultTextLength = NewsLimits.MaxExcerptLength;
    internal const int DefaultMaxAgeHours = 72;

    /// <summary>Number of articles' upper bound: the server's page size for a list with text.</summary>
    internal const int MaxItemsLimit = NewsLimits.MaxTextPageSize;

    /// <summary>Skip articles older than's upper bound, one year: the card's own, not a server rule.</summary>
    internal const int MaxAgeHoursLimit = 8_760;

    /// <summary>The <c>textLength</c> the card asks for: the chosen length, or the whole text for Full article.</summary>
    internal int RequestedTextLength => _settings.FullText ? NewsLimits.MaxBodyLength : _settings.TextLength;

    /// <summary>Whether the reader holds <c>news.update</c>: the ✓ per row and ⋮ Mark all read.</summary>
    [Parameter] public bool CanUpdate { get; set; }

    [Inject] private INewsApiClient News { get; set; } = default!;
    [Inject] private INewsCatalogueCache Catalogue { get; set; } = default!;
    [Inject] private IPageStateService PageState { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;
    [Inject] private TimeProvider Time { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    private readonly string _id = $"fd-{Guid.NewGuid():N}";
    private string[]? _focusNext;
    private string? _announcement;

    private FeedCardState _state = FeedCardState.Loading;
    private FeedCardSettings _settings = new();
    private IReadOnlyCollection<string> _feedIds = [];
    private IReadOnlyList<OdsOption> _options = [];
    private bool _catalogueLoading = true;
    private bool _catalogueLoaded;
    private bool _settingsOpen;
    private bool _marking;
    private List<NewsArticleSummary> _articles = [];
    private int _unread;
    private bool _unreadCapped;
    private DateTime _asOfUtc;
    private int _loadVersion;

    private string HeadingId => $"{_id}-head";

    private string TickId(NewsArticleSummary article) => $"{_id}-tick-{article.Id:N}";

    private string UnreadText => _unreadCapped ? $"{_unread}+ unread" : $"{_unread} unread";

    private IReadOnlyList<OdsMenuItem>? _menuItems;

    private IReadOnlyList<OdsMenuItem> MenuItems => _menuItems ??=
    [
        new OdsMenuItem { Icon = "done_all", Label = "Mark all read", OnClick = EventCallback.Factory.Create(this, MarkAllReadAsync) },
    ];

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusNext is not { } ids)
        {
            return;
        }

        _focusNext = null;
        try
        {
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/feed-card.js");
            await module.InvokeVoidAsync("focusFirst", (object)ids);
        }
        catch (JSException)
        {
            // Focus is best-effort: the card may have left the page meanwhile.
        }
        catch (JSDisconnectedException)
        {
        }
    }

    protected override async Task OnInitializedAsync()
    {
        var kept = await PageState.LoadWidgetAsync<FeedCardSettings>(Dashboard, Widget);
        if (kept is not null)
        {
            _settings = Normalise(kept);
        }

        await LoadCatalogueAsync();
    }

    private async Task LoadCatalogueAsync()
    {
        _catalogueLoading = true;
        var catalogue = await Catalogue.GetCatalogueAsync();
        _catalogueLoading = false;
        if (!catalogue.IsSuccess || catalogue.Value is not { } entries)
        {
            _state = FeedCardState.Error;
            return;
        }

        _options =
        [
            .. entries
                .Where(feed => feed.Kind == NewsFeedKind.Article && feed.State != NewsFeedState.Archived)
                .OrderBy(feed => feed.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
                .Select(feed => new OdsOption(feed.Id.ToString(), feed.DisplayTitle) { Icon = "rss_feed" }),
        ];
        _catalogueLoaded = true;
        _feedIds = _options.KnownValues(_settings.FeedIds);
        await LoadAsync();
    }

    internal static FeedCardSettings Normalise(FeedCardSettings kept) => new()
    {
        FeedIds = kept.FeedIds ?? [],
        MaxItems = kept.MaxItems is >= 1 and <= MaxItemsLimit ? kept.MaxItems : DefaultMaxItems,
        TextLength = kept.TextLength is >= 1 and <= NewsLimits.MaxBodyLength ? kept.TextLength : DefaultTextLength,
        FullText = kept.FullText,
        MaxAgeHours = kept.MaxAgeHours is >= 1 and <= MaxAgeHoursLimit ? kept.MaxAgeHours : DefaultMaxAgeHours,
        KeepAll = kept.KeepAll || kept.MaxAgeHours == 0,
    };

    private NewsArticleListFilter Filter() => new()
    {
        FeedIds = [.. _feedIds.Select(Guid.Parse)],
        Statuses = [NewsArticleReadStatus.Unread],
        From = _settings.KeepAll ? null : Time.GetUtcNow().AddHours(-_settings.MaxAgeHours),
    };

    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        if (_feedIds.Count == 0)
        {
            _articles = [];
            _state = FeedCardState.NoFeeds;
            return;
        }

        _state = FeedCardState.Loading;
        var result = await News.ListArticleTextsAsync(Filter(), _settings.MaxItems, RequestedTextLength);
        if (version != _loadVersion)
        {
            return;
        }

        if (!result.IsSuccess || result.Value is not { } page)
        {
            _state = FeedCardState.Error;
            return;
        }

        _articles = [.. page.Items];
        _unread = page.TotalCount ?? page.Items.Count;
        _unreadCapped = page.TotalCountCapped == true;
        _asOfUtc = page.AsOfUtc;
        _state = FeedCardState.Ready;
    }

    private async Task ReloadAsync()
    {
        if (!_catalogueLoaded)
        {
            Catalogue.Invalidate();
            _state = FeedCardState.Loading;
            await LoadCatalogueAsync();
            return;
        }

        await LoadAsync();
    }

    private async Task OnFeedsChanged(IReadOnlyCollection<string> values)
    {
        _feedIds = values;
        _settings = _settings with { FeedIds = [.. values] };
        Save();
        await LoadAsync();
    }

    private async Task ApplySettingsAsync(FeedCardSettings chosen)
    {
        _settings = Normalise(chosen with { FeedIds = _settings.FeedIds });
        Save();
        await LoadAsync();
    }

    private void Save() => PageState.QueueSave(PageStateKey, _settings);

    /// <summary>The row's text: the server's cut (the excerpt from an older server), "…" when it was cut short.</summary>
    internal static string? RowText(NewsArticleSummary article)
    {
        var text = article.Text ?? article.Excerpt;
        return string.IsNullOrWhiteSpace(text) ? null : article.TextTruncated == true ? text + "…" : text;
    }

    /// <summary>The row's time: when it was published, else when the reader first saw it.</summary>
    private static DateTimeOffset When(NewsArticleSummary article) =>
        new(DateTime.SpecifyKind(article.PublishedAtUtc ?? article.FirstSeenAtUtc, DateTimeKind.Utc));

    /// <summary>
    /// ✓: the row goes at once and comes back, with a toast, if the server says no. Focus moves to the next row's ✓
    /// (else the previous row's, else the heading), and the outcome is announced.
    /// </summary>
    private async Task MarkReadAsync(NewsArticleSummary article)
    {
        var index = _articles.IndexOf(article);
        if (index < 0)
        {
            return;
        }

        var version = _loadVersion;
        _articles.RemoveAt(index);
        _unread = Math.Max(0, _unread - 1);
        _focusNext = FocusAfterRemoving(index);
        var result = await News.SetReadAsync(article.Id, true);
        if (result.IsSuccess || result.Status == System.Net.HttpStatusCode.NotFound)
        {
            _announcement = $"Marked read: {article.Title}. {UnreadText}.";
            if (version == _loadVersion && _articles.Count < _settings.MaxItems && _unread > _articles.Count)
            {
                await TopUpAsync();
            }

            return;
        }

        // A reload since the click owns the list now: putting the row back into it could duplicate or misplace it.
        if (version == _loadVersion && !_articles.Any(a => a.Id == article.Id))
        {
            _articles.Insert(Math.Min(index, _articles.Count), article);
            _unread++;
            _focusNext = [TickId(article), HeadingId];
        }

        result.Toast(Snackbar, $"Couldn’t mark “{article.Title}” read", requireInteraction: true);
    }

    private string[] FocusAfterRemoving(int index)
    {
        var ids = new List<string>(3);
        if (index < _articles.Count)
        {
            ids.Add(TickId(_articles[index]));
        }

        if (index > 0)
        {
            ids.Add(TickId(_articles[index - 1]));
        }

        ids.Add(HeadingId);
        return [.. ids];
    }

    /// <summary>Refills the list after a ✓ without the skeleton flashing.</summary>
    private async Task TopUpAsync()
    {
        var version = ++_loadVersion;
        var result = await News.ListArticleTextsAsync(Filter(), _settings.MaxItems, RequestedTextLength);
        if (version != _loadVersion || !result.IsSuccess || result.Value is not { } page)
        {
            return;
        }

        _articles = [.. page.Items];
        _unread = page.TotalCount ?? page.Items.Count;
        _unreadCapped = page.TotalCountCapped == true;
        _asOfUtc = page.AsOfUtc;
    }

    internal static string MarkedText(int total) => total == 1 ? "Marked 1 article read." : $"Marked {total} articles read.";

    private async Task MarkAllReadAsync()
    {
        if (_marking)
        {
            return;
        }

        _marking = true;
        try
        {
            var run = new NewsMarkAllRun(News, Time);
            var outcome = await run.RunAsync(Filter(), _asOfUtc, _ => Task.CompletedTask);
            switch (outcome.End)
            {
                case NewsMarkAllEnd.Finished:
                    Snackbar.Add(MarkedText(outcome.Total), Severity.Success);
                    _announcement = MarkedText(outcome.Total);
                    break;
                case NewsMarkAllEnd.OutOfDate:
                    Snackbar.Add("The feed changed. It has been refreshed; try again.", Severity.Warning);
                    break;
                default:
                    Snackbar.Add(outcome.Total > 0
                        ? $"Marked {outcome.Total} read, then stopped: {outcome.Problem?.Message ?? "the server didn’t answer"}."
                        : $"Couldn’t mark the feed read: {outcome.Problem?.Message ?? "the server didn’t answer"}.", Severity.Error);
                    break;
            }

            Catalogue.Invalidate();
            await LoadAsync();

            // The ⋮ trigger that had focus goes with the last row; the heading takes it (WCAG 2.4.3).
            _focusNext = _articles.Count == 0 ? [HeadingId] : null;
        }
        finally
        {
            _marking = false;
        }
    }
}
