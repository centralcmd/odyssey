using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Authorization;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Client.Theme;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

public partial class NewsFeedsPage
{
    /// <summary>The user-preference key the page's layout and filters persist under (§3.1).</summary>
    public const string PageStateKey = "news-feeds-page";

    public const string RootId = "nf-page";

    /// <summary>The ⋯ menu root's id, which the import dialog returns focus to (issue #509 §3.1, v5 §1).</summary>
    public const string ActionMenuId = "news-feeds-actions";

    /// <summary>The OPML download's media type (§3.2).</summary>
    public const string OpmlContentType = "text/x-opml";

    /// <summary>The hard limit on consecutive list requests for the full set (§3.3, Loading).</summary>
    public const int MaxListRequests = 5;

    [Inject] private INewsApiClient News { get; set; } = default!;

    [Inject] private INewsCatalogueCache Catalogue { get; set; } = default!;

    [Inject] private ISnackbar Snackbar { get; set; } = default!;

    [Inject] private IPageStateService PageState { get; set; } = default!;

    [Inject] private AuthenticationStateProvider Auth { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Inject] private IClaimsRefresher ClaimsRefresher { get; set; } = default!;

    [Inject] private NavigationManager Nav { get; set; } = default!;

    [Inject] private IPodcastsApiClient Podcasts { get; set; } = default!;

    /// <summary><c>?kind=Podcast</c> (the Podcasts page's Manage podcasts) ticks that Type for this visit (#559 §3.3).</summary>
    [SupplyParameterFromQuery(Name = "kind")] public string? KindQuery { get; set; }

    /// <summary><c>?state=All</c> opens the page with the Status filter cleared (§3.1).</summary>
    [SupplyParameterFromQuery(Name = "state")] public string? StateQuery { get; set; }

    /// <summary><c>?reveal=&lt;id&gt;</c> opens that feed, expanded and scrolled to (Review from News' Attention).</summary>
    [SupplyParameterFromQuery(Name = "reveal")] public Guid? RevealQuery { get; set; }

    private static readonly OdsTableSort DefaultSort = new("name", OdsSortDirection.Asc);

    internal static readonly IReadOnlyList<OdsSortField<ExistingNewsFeed>> SortFields =
    [
        new() { Key = "name", Label = "Name", Type = OdsSortType.Text, SortValue = f => f.DisplayTitle.ToLowerInvariant() },
        new() { Key = "unread", Label = "Unread", Type = OdsSortType.Number, SortValue = f => f.UnreadCount },
        new() { Key = "checked", Label = "Last checked", Type = OdsSortType.Date, SortValue = f => f.LastSuccessAtUtc },
    ];

    private OdsLiveAnnouncer? _announcer;

    // ── Data ───────────────────────────────────────────────────────────────────────────────────────
    private List<ExistingNewsFeed> _feeds = [];
    private List<ExistingNewsTag> _tags = [];
    private Dictionary<Guid, ExistingNewsTag> _tagsById = [];
    private bool _loading = true;
    private LoadFailure? _failure;
    private int _failureCount;
    private readonly HashSet<Guid> _busyIds = [];

    private sealed record LoadFailure(bool Busy, TimeSpan? RetryAfter);

    // ── Claims ─────────────────────────────────────────────────────────────────────────────────────
    private bool _canCreate;
    private bool _canUpdate;
    private bool _canDelete;
    private bool _canReadSettings;
    private bool _canReadFileStorage;
    private bool _canCreateTags;
    private bool _canRequestAudio;

    /// <summary>The storage status, for the Attention panel's quota rows (a <c>file-storage.read</c> holder only).</summary>
    private NewsStatus? _status;

    // ── Layout, filters, sort ──────────────────────────────────────────────────────────────────────
    private bool _overviewOpen = true;
    private bool _searchOpen = true;
    private string _search = string.Empty;
    private IReadOnlyCollection<string> _statuses = [NewsVisuals.Key(NewsFeedStatus.Active)];
    private IReadOnlyCollection<string> _tagFilter = [];
    private IReadOnlyCollection<string> _kinds = [];
    private OdsTableSort _sort = DefaultSort;
    private int _batch = OdsPageSizes.Batch[1];
    private Guid? _openId;
    private Guid? _revealId;

    private bool HasFilters => !string.IsNullOrWhiteSpace(_search) || _tagFilter.Count > 0 || _kinds.Count > 0;

    /// <summary>The Type filter (#559 §3.3): Articles · Podcasts, after Status; none ticked = every feed.</summary>
    internal static readonly OdsBreakdownDef<string>[] KindDefs =
    [
        new(nameof(NewsFeedKind.Article), "Articles", "outline", "article"),
        new(nameof(NewsFeedKind.Podcast), "Podcasts", "outline", "podcasts"),
    ];

    internal static readonly IReadOnlyList<OdsOption> KindOptions = OdsBreakdown.Options(KindDefs);

    private static string KindKey(ExistingNewsFeed feed) =>
        feed.Kind == NewsFeedKind.Podcast ? nameof(NewsFeedKind.Podcast) : nameof(NewsFeedKind.Article);

    private IReadOnlyList<OdsBreakdownRow> KindRows =>
    [
        .. KindDefs.Select(d => new OdsBreakdownRow
        {
            Key = d.Key, Label = d.Label, Icon = d.Icon, IconColor = OdsBreakdown.Tone(d.Tone),
            Count = _feeds.Count(f => KindKey(f) == d.Key),
        }),
    ];

    /// <summary>
    /// By feed: what each active feed holds — articles for an article feed, episodes for a podcast — with the
    /// kind's glyph and the unit in text ("5 articles", "12 episodes"). The units differ, so the tile has no total.
    /// </summary>
    private IReadOnlyList<OdsBreakdownRow> ByFeedRows => NewsVisuals.CountByFeedRows(
        _feeds.Where(f => NewsVisuals.StatusOf(f) == NewsFeedStatus.Active).Select(f => f.Kind == NewsFeedKind.Podcast
            ? new FeedCount(f.Id, f.DisplayTitle, f.Podcast?.EpisodeCount ?? 0, "podcasts", ("episode", "episodes"))
            : new FeedCount(f.Id, f.DisplayTitle, f.ArticleCount, "rss_feed", ("article", "articles"))));

    /// <summary>The feed card's mark (issue #648 §5.2): the uploaded image, else a podcast's show artwork, else the glyph.</summary>
    private OdsRecordImage? MarkFor(ExistingNewsFeed feed) =>
        NewsFeedMarks.ForFeed(feed, News.FeedCustomImageUrl, art => Podcasts.ArtworkUrl(art, PodcastArtworkSize.Small));

    private int AttentionCount => _feeds.Count(f => OdsNewsFeedHealth.NeedsAttention(f.Health));

    private string SubLine => _loading || _failure is not null
        ? "Feeds"
        : $"{NewsFeedback.Count(_feeds.Count, "feed", "feeds")} · {AttentionCount.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)} {(AttentionCount == 1 ? "needs" : "need")} attention";

    private IReadOnlyList<OdsOption> TagFilterOptions => NewsVisuals.TagFilterOptions(_tags);

    /// <summary>The full set, filtered and sorted client-side (§3.3): OR within a filter, AND across them.</summary>
    internal IReadOnlyList<ExistingNewsFeed> Filtered => Filter(_feeds);

    private IReadOnlyList<ExistingNewsFeed> Filter(IEnumerable<ExistingNewsFeed> feeds)
    {
        var term = _search.Trim();
        var tagIds = _tagFilter.Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).ToHashSet();
        var shown = feeds.Where(f =>
            NewsVisuals.MatchesStatus(f, _statuses)
            && (tagIds.Count == 0 || f.TagIds.Any(tagIds.Contains))
            && (_kinds.Count == 0 || _kinds.Contains(KindKey(f)))
            && (term.Length == 0
                || f.DisplayTitle.Contains(term, StringComparison.CurrentCultureIgnoreCase)
                || (NewsFeedCard.SiteHostOf(f.SiteUrl)?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)));
        return OdsSortHelpers.SortRows(shown, SortFields, _sort, f => f.Id.ToString());
    }

    private bool Shows(ExistingNewsFeed feed) => Filter([feed]).Count == 1;

    // ── Overview ───────────────────────────────────────────────────────────────────────────────────

    private IReadOnlyList<OdsBreakdownRow> TagRows =>
    [
        .. _tags.Where(t => t.Archived is null).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Select(t => new OdsBreakdownRow
        {
            Key = t.NewsTagId,
            Label = t.Name,
            Icon = OdsTagChip.GlyphFor(t.Icon),
            IconColor = UserColor.Glyph(t.Color) ?? NewsVisuals.TagRowColor,
            Count = _feeds.Count(f => f.TagIds.Contains(t.NewsTagId)),
        }),
        new OdsBreakdownRow { Key = "none", Label = "No tag", Icon = "label_off", IconColor = OdsBreakdown.Tone("outline"), Count = _feeds.Count(f => f.TagIds.Count == 0) },
    ];

    /// <summary>
    /// By status: the Status filter's own members, so a row's count is what ticking it alone shows. The rows overlap
    /// (a feed is Active AND Healthy), so the tile's total is the feed count, not their sum.
    /// </summary>
    private IReadOnlyList<OdsBreakdownRow> StatusRows =>
        OdsBreakdown.CountedStatusRows(key => _feeds.Count(f => NewsVisuals.MatchesStatus(f, [key])), NewsVisuals.StatusDefs);

    // ── Attention ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The "Attention" problems, as on News (design system NewsFeeds.jsx): one row per feed that needs attention —
    /// Error for Gone and Quarantined, Warning for Failing and QuotaReached — whose Review stays on this page; then,
    /// for a <c>file-storage.read</c> holder, a Warning row per full quota, its Settings action only with
    /// <c>system-settings.read</c>.
    /// </summary>
    internal IReadOnlyCollection<PageHeaderProblem>? Problems
    {
        get
        {
            if (_loading || _failure is not null)
            {
                return null;
            }

            var rows = new List<PageHeaderProblem>();
            foreach (var feed in _feeds.Where(f => OdsNewsFeedHealth.NeedsAttention(f.Health))
                         .OrderBy(f => f.DisplayTitle, StringComparer.CurrentCultureIgnoreCase))
            {
                var id = feed.Id;
                rows.Add(new PageHeaderProblem
                {
                    Severity = feed.Health is NewsFeedHealth.Gone or NewsFeedHealth.Quarantined ? PageHeaderSeverity.Error : PageHeaderSeverity.Warning,
                    Lead = feed.DisplayTitle,
                    Message = $"{OdsNewsFeedHealth.Meta(feed.Health).Label}.",
                    ViewLabel = "Review",
                    ActionAriaLabel = $"Review {feed.DisplayTitle}",
                    OnView = EventCallback.Factory.Create(this, () => ReviewAsync(id)),
                });
            }

            if (_canReadFileStorage && _status is { } status)
            {
                if (status.ImageQuotaReached)
                {
                    rows.Add(QuotaRow("Image storage quota reached.", "image"));
                }

                if (status.TextAndSourceQuotaReached)
                {
                    rows.Add(QuotaRow("Text storage quota reached.", "text"));
                }
            }

            return rows.Count == 0 ? null : rows;
        }
    }

    private PageHeaderProblem QuotaRow(string message, string what)
    {
        var row = new PageHeaderProblem { Severity = PageHeaderSeverity.Warning, Message = message };
        if (_canReadSettings)
        {
            row.ViewLabel = "Settings";
            row.ActionAriaLabel = $"Open Settings for the {what} quota";
            row.OnView = EventCallback.Factory.Create(this, () => Nav.NavigateTo("settings"));
        }

        return row;
    }

    /// <summary>
    /// Review stays on this page: it clears whichever filter hides the feed, expands it, reveals it in the list and
    /// focuses its header.
    /// </summary>
    internal async Task ReviewAsync(Guid id)
    {
        if (_feeds.FirstOrDefault(f => f.Id == id) is not { } feed)
        {
            return;
        }

        if (_statuses.Count > 0 && !NewsVisuals.MatchesStatus(feed, _statuses))
        {
            _statuses = [];
        }

        if (_tagFilter.Count > 0 && !feed.TagIds.Any(t => _tagFilter.Contains(t.ToString())))
        {
            _tagFilter = [];
        }

        if (_kinds.Count > 0 && !_kinds.Contains(KindKey(feed)))
        {
            _kinds = [];
        }

        if (!Shows(feed))
        {
            _search = string.Empty;
        }

        Persist();
        _openId = id;
        _revealId = id;
        StateHasChanged();
        await FocusCardAsync(id);
    }

    // ── Lifecycle ──────────────────────────────────────────────────────────────────────────────────

    protected override async Task OnInitializedAsync()
    {
        ReadClaims(await Auth.GetUserAsync());
        // A claim change (a 403's refresh, §7.3) redraws the menu and the actions without a reload (F6, S1).
        Auth.AuthenticationStateChanged += OnAuthenticationStateChanged;

        await PageState.RestoreOrSeedAsync<NewsFeedsPageState>(PageStateKey, ApplyPageState, BuildPageState);

        // A link overrides the saved state for this visit only (§3.1): Status cleared to All, the feed revealed.
        if (string.Equals(StateQuery, nameof(NewsFeedState.All), StringComparison.OrdinalIgnoreCase) || RevealQuery is not null)
        {
            _statuses = [];
        }

        if (KindQuery is { } kind)
        {
            // Parsed, never trusted (§3.1): exactly Article or Podcast, else ignored.
            _kinds = string.Equals(kind, nameof(NewsFeedKind.Podcast), StringComparison.OrdinalIgnoreCase) ? [nameof(NewsFeedKind.Podcast)]
                : string.Equals(kind, nameof(NewsFeedKind.Article), StringComparison.OrdinalIgnoreCase) ? [nameof(NewsFeedKind.Article)]
                : _kinds;
        }

        await LoadAsync();

        if (RevealQuery is { } reveal && _feeds.Any(f => f.Id == reveal))
        {
            _openId = reveal;
            _revealId = reveal;
            _search = string.Empty;
            _tagFilter = [];
            _kinds = [];
        }
    }

    private void ReadClaims(System.Security.Claims.ClaimsPrincipal user)
    {
        _canCreate = user.HasPermission(PermissionClaims.NewsFeedsCreate);
        _canCreateTags = user.HasPermission(PermissionClaims.NewsTagsCreate);
        _canUpdate = user.HasPermission(PermissionClaims.NewsFeedsUpdate);
        _canDelete = user.HasPermission(PermissionClaims.NewsFeedsDelete);
        _canRequestAudio = user.HasPermission(PermissionClaims.PodcastAudioCreate);
        _canMarkRead = user.HasPermission(PermissionClaims.NewsUpdate);
        _canExtract = user.HasPermission(PermissionClaims.NewsExtract);
        _canExtractAi = user.HasPermission(PermissionClaims.NewsExtractAi);
        _canReadSettings = user.HasPermission(PermissionClaims.SystemSettingsRead);
        _canReadFileStorage = user.HasPermission(PermissionClaims.FileStorageRead);
    }

    private void OnAuthenticationStateChanged(Task<AuthenticationState> state) => _ = InvokeAsync(async () =>
    {
        try
        {
            ReadClaims((await state).User);
        }
        catch (Exception)
        {
            return;
        }

        StateHasChanged();
    });

    // ── Page state ─────────────────────────────────────────────────────────────────────────────────

    internal sealed class NewsFeedsPageState
    {
        public bool OverviewOpen { get; set; } = true;
        public bool SearchOpen { get; set; } = true;
        public string Search { get; set; } = string.Empty;
        public List<string>? Statuses { get; set; }
        public List<string> TagIds { get; set; } = [];
        public List<string> Kinds { get; set; } = [];
        public string? SortField { get; set; }
        public OdsSortDirection? SortDirection { get; set; }
        public int BatchSize { get; set; } = OdsPageSizes.Batch[1];
    }

    private void ApplyPageState(NewsFeedsPageState state)
    {
        _overviewOpen = state.OverviewOpen;
        _searchOpen = state.SearchOpen;
        _search = state.Search ?? string.Empty;
        _statuses = state.Statuses is null ? _statuses : NewsVisuals.StatusOptions.KnownValues(state.Statuses);
        _tagFilter = state.TagIds ?? [];
        _kinds = KindOptions.KnownValues(state.Kinds ?? []);
        _sort = OdsSortHelpers.Resolve(SortFields, state.SortField, state.SortDirection, DefaultSort);
        _batch = OdsPageSizes.Restore(state.BatchSize, OdsPageSizes.Batch);
    }

    private NewsFeedsPageState BuildPageState() => new()
    {
        OverviewOpen = _overviewOpen,
        SearchOpen = _searchOpen,
        Search = _search,
        Statuses = [.. _statuses],
        TagIds = [.. _tagFilter],
        Kinds = [.. _kinds],
        SortField = _sort.Key,
        SortDirection = _sort.Dir,
        BatchSize = _batch,
    };

    private void Persist() => PageState.QueueSave(PageStateKey, BuildPageState());

    private void OnOverviewToggled(bool open) { _overviewOpen = open; Persist(); }

    private void OnSearchToggled(bool open) { _searchOpen = open; Persist(); }

    // A filter, sort or search change leaves focus on its control; only a reset that removed the focused element
    // moves it (§6.6), which the recovery call below does once the list has re-rendered.
    private Task OnSearchChanged(string value) { _search = value ?? string.Empty; return FiltersChangedAsync(); }

    private Task OnStatusesChanged(IReadOnlyCollection<string> values) { _statuses = values ?? []; return FiltersChangedAsync(); }

    private Task OnTagFilterChanged(IReadOnlyCollection<string> values) { _tagFilter = values ?? []; return FiltersChangedAsync(); }

    private Task OnKindsChanged(IReadOnlyCollection<string> values) { _kinds = values ?? []; return FiltersChangedAsync(); }

    private Task OnSortChanged(OdsTableSort sort) { _sort = sort; return FiltersChangedAsync(); }

    private void OnBatchChanged(int size) { _batch = size; Persist(); }

    private Task ClearFilters()
    {
        _search = string.Empty;
        _tagFilter = [];
        _kinds = [];
        return FiltersChangedAsync(focusListStart: true);
    }

    private Task ShowAllFeeds()
    {
        _statuses = [];
        return FiltersChangedAsync(focusListStart: true);
    }

    private async Task FiltersChangedAsync(bool focusListStart = false)
    {
        _revealId = null;
        Persist();
        StateHasChanged();
        await InvokeJsAsync(focusListStart ? "odsNewsFocusListStart" : "odsNewsRecoverFocus", RootId);
    }

    // ── Loading ────────────────────────────────────────────────────────────────────────────────────

    private async Task LoadAsync()
    {
        var tagsTask = Catalogue.GetTagsAsync();
        var statusTask = _canReadFileStorage ? News.GetStatusAsync() : null;
        var loaded = await LoadAllFeedsAsync();
        var tags = await tagsTask;
        SetTags(tags.ItemsOrToast(Snackbar, "news tags"));
        if (statusTask is not null)
        {
            var status = await statusTask;
            _status = status.IsSuccess ? status.Value : null;
        }

        _loading = false;
        if (loaded.Feeds is { } feeds)
        {
            _feeds = feeds;
            _failure = null;
        }
        else
        {
            // The partial set is discarded: the page shows its load error with Retry (§3.3).
            _feeds = [];
            _failure = new LoadFailure(NewsFeedback.IsBusy(loaded.Problem), loaded.RetryAfter);
            _failureCount++;
        }

        StateHasChanged();
    }

    private void SetTags(List<ExistingNewsTag> tags)
    {
        _tags = tags;
        _tagsById = tags.ToDictionary(t => t.NewsTagId);
        // A stored tag filter naming a tag that no longer exists is dropped before it filters anything (§3.1).
        _tagFilter = [.. _tagFilter.Where(v => Guid.TryParse(v, out var id) && _tagsById.ContainsKey(id))];
    }

    private async Task<(List<ExistingNewsFeed>? Feeds, ApiProblem? Problem, TimeSpan? RetryAfter)> LoadAllFeedsAsync()
    {
        var all = new List<ExistingNewsFeed>();
        var seen = new HashSet<Guid>();
        for (var page = 1; page <= MaxListRequests; page++)
        {
            var result = await News.ListFeedsAsync(page, NewsLimits.MaxPageSize, state: NewsFeedState.All);
            if (!result.IsSuccess || result.Value is not { } chunk)
            {
                return (null, result.Problem, result.RetryAfter);
            }

            all.AddRange(chunk.Items.Where(f => seen.Add(f.Id)));
            if (chunk.Items.Count < NewsLimits.MaxPageSize)
            {
                break;
            }
        }

        return (all, null, null);
    }

    private async Task RetryLoadAsync(bool retryHadFocus)
    {
        await LoadAsync();
        if (_failure is null && retryHadFocus)
        {
            await InvokeJsAsync("odsNewsFocusListStart", RootId);
        }
    }

    // ── Cards ──────────────────────────────────────────────────────────────────────────────────────

    private void OnToggle(ExistingNewsFeed feed, bool open)
    {
        _openId = open ? feed.Id : (_openId == feed.Id ? null : _openId);
        if (_revealId == feed.Id && !open)
        {
            _revealId = null;
        }
    }

    internal void Replace(ExistingNewsFeed updated)
    {
        var index = _feeds.FindIndex(f => f.Id == updated.Id);
        if (index >= 0)
        {
            _feeds[index] = updated;
        }
        else
        {
            _feeds.Add(updated);
        }

        StateHasChanged();
    }

    /// <summary>The card after <paramref name="id"/> in the shown order, else the one before it.</summary>
    private Guid? Neighbour(Guid id)
    {
        var shown = Filtered;
        var index = shown.ToList().FindIndex(f => f.Id == id);
        if (index < 0)
        {
            return null;
        }

        return index + 1 < shown.Count ? shown[index + 1].Id : index > 0 ? shown[index - 1].Id : null;
    }

    private Task FocusCardAsync(Guid id) => InvokeJsAsync("odsNewsFocusCard", NewsFeedCard.CardId(id), RootId);

    /// <summary>A card that left the list: focus to the next card's header, else the visible target (§6.6).</summary>
    private Task FocusAfterRemovalAsync(Guid? next) =>
        next is { } id ? FocusCardAsync(id) : InvokeJsAsync("odsNewsFocusListStart", RootId);

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────

    private void Say(string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            _ = _announcer?.Announce(text);
        }
    }

    private async Task InvokeJsAsync(string identifier, params object?[] args)
    {
        try
        {
            await JS.InvokeVoidAsync(identifier, args);
        }
        catch (JSException)
        {
            // Not rendered (a concurrent re-render): only the focus courtesy is lost.
        }
    }

    public void Dispose()
    {
        Auth.AuthenticationStateChanged -= OnAuthenticationStateChanged;
    }
}
