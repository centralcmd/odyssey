using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Authorization;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Components;

public partial class OdsTagAdmin<TRow>
{
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    // ── Configuration (supplied by the route pages) ─────────────────────────────
    [Parameter, EditorRequired] public string Title { get; set; } = "Tags";
    [Parameter, EditorRequired] public string Noun { get; set; } = "tags";
    [Parameter, EditorRequired] public string PageStateKey { get; set; } = default!;
    [Parameter, EditorRequired] public string CreateClaim { get; set; } = default!;
    [Parameter, EditorRequired] public string UpdateClaim { get; set; } = default!;
    [Parameter, EditorRequired] public string DeleteClaim { get; set; } = default!;
    [Parameter] public string SearchPlaceholder { get; set; } = "Search name or description…";
    [Parameter] public string NamePlaceholder { get; set; } = "e.g. Groceries";
    [Parameter] public string ModalSubtitle { get; set; } = "Tags group records by category.";
    [Parameter] public string EmptyDesc { get; set; } = "Create your first tag.";

    // Accessors over the concrete tag DTO (its PK name differs between families).
    [Parameter, EditorRequired] public Func<TRow, Guid> Id { get; set; } = default!;
    [Parameter, EditorRequired] public Func<TRow, string> Name { get; set; } = default!;
    [Parameter, EditorRequired] public Func<TRow, string?> Description { get; set; } = default!;
    [Parameter, EditorRequired] public Func<TRow, DateTime?> Archived { get; set; } = default!;

    /// <summary>
    /// The tag's icon key (issues #279, #345). When present, the leading avatar draws the tag's icon,
    /// the dialog offers the icon picker, and every write carries the icon so nothing resets it.
    /// </summary>
    [Parameter] public Func<TRow, string?>? IconOf { get; set; }

    /// <summary>
    /// The icon field's helper line, naming the records the icon is shown on. Every page that passes
    /// <see cref="IconOf"/> names its own records; the default only avoids naming the wrong ones.
    /// </summary>
    [Parameter] public string IconHelp { get; set; } = "Shown for this tag and on every record carrying it. Default keeps the tag icon.";

    /// <summary>
    /// The tag's colour (issue #394): <c>#RRGGBB</c> or <c>null</c>. Required: every write carries it, an
    /// archive or restore included, because <c>PUT</c> is full replacement and an omitted colour clears it.
    /// </summary>
    [Parameter, EditorRequired] public Func<TRow, string?> ColorOf { get; set; } = default!;

    /// <summary>
    /// Called after every successful write (create, edit, archive, restore, delete), for a family whose tags are cached
    /// elsewhere — the news tag list behind the feed and article pickers.
    /// </summary>
    [Parameter] public Action? OnTagsChanged { get; set; }

    /// <summary>
    /// Reads a delete's <c>409</c> problem into the blocked dialog's clauses, one per blocker class
    /// (<c>3 books carry this tag. …</c>), or <c>null</c> (or none) when the problem is not the family's in-use
    /// refusal. Unset, a refused delete is a toast, as before.
    /// </summary>
    [Parameter] public Func<ApiProblem, IReadOnlyList<string>?>? DeleteBlockedClauses { get; set; }

    /// <summary>The Color field's help line — the same on all four tag pages (issue #394 [PO-1]).</summary>
    public const string ColorHelp = "Shown on this tag's chips and avatar.";

    // ── State ────────────────────────────────────────────────────────────────────
    private List<TRow> _tags = [];
    private List<TRow> _allTags = [];
    private bool _isLoading = true;
    private bool _refetching;
    // Latest-request-wins for the list fetch (issue #249): a superseded response touches nothing.
    private readonly ListLoader _listLoader = new();
    private bool _loadError;
    private string _announce = "";

    // Server pagination (OdsPager): 1-based page + rows-per-page; TotalCount from the PagedResult.
    private int _page = 1;
    private int _pageSize = 25;
    private int _totalCount;
    private bool _canCreate;
    private bool _canUpdate;
    private bool _canDelete;

    // The blocked-delete dialog (DeleteBlockedClauses): the refused tag's name and the clauses it shows.
    private string? _blockedTagName;
    private IReadOnlyList<string> _blockedClauses = [];
    private Guid _blockedKey;
    private bool _blockedOpen;

    private bool _overviewOpen = true;
    private bool _searchOpen = true;
    private string _search = string.Empty;
    private IReadOnlyCollection<string> _statusFilter = [];

    // Sort (§6.7): Name is the one meaningful key → the control renders as a direction toggle only.
    private static readonly OdsTableSort DefaultSort = new("name", OdsSortDirection.Asc);
    private OdsTableSort _sort = DefaultSort;
    private static readonly IReadOnlyList<OdsSortField<TRow>> _sortFields =
    [
        new() { Key = "name", Label = "Name", Type = OdsSortType.Text },
    ];

    // One definition for the "By status" tile and the Status filter, so both wear one glyph and tone.
    // Generic over TRow, so each closed type gets its own copy — harmless for two constant rows.
    private static readonly OdsBreakdownDef<string>[] StatusDefs =
    [
        new("active", "Active", "income", "task_alt"),
        new("archived", "Archived", "outline", "inventory_2"),
    ];

    internal static readonly IReadOnlyList<OdsOption> _statusOptions = OdsBreakdown.Options(StatusDefs);

    // Overview/breakdown reflect the whole dataset (issue #277 follow-up): derived from the unfiltered
    // _allTags, not the server-filtered display list.
    private IReadOnlyList<OdsBreakdownRow> StatusRows => OdsBreakdown.StatusRows(
        _allTags, t => Archived(t) is not null ? "archived" : "active", StatusDefs);

    private int _activeCount => _allTags.Count(t => Archived(t) is null);
    private int _archivedCount => _allTags.Count - _activeCount;
    private bool _hasFilters => !string.IsNullOrWhiteSpace(_search) || _statusFilter.Count > 0;

    protected override async Task OnInitializedAsync()
    {
        if (!Interactivity.IsInteractive)
        {
            return;
        }

        await RestorePageStateAsync();
        StateHasChanged();
        await LoadPermissionsAsync();
        await RefreshAsync();
    }

    // Full refresh: unfiltered overview set + server-filtered display list, back to page 1.
    private async Task RefreshAsync()
    {
        await RefreshOverviewAsync();
        await ReloadAsync();
    }

    // The overview set only — for the edits that should leave the reader on the current page.
    private async Task RefreshOverviewAsync() =>
        _allTags = (await Tags.ListAllAsync()).ItemsOrToast(Snackbar, Noun);

    // ── Page-state persistence (search section + filters) ─────────────────────
    private Task RestorePageStateAsync() =>
        PageState.RestoreOrSeedAsync<TagsPageState>(PageStateKey, ApplyPageState, BuildPageState);

    private void ApplyPageState(TagsPageState state)
    {
        _overviewOpen = state.OverviewOpen;
        _searchOpen = state.SearchOpen;
        _search = state.Search ?? string.Empty;
        _statusFilter = _statusOptions.KnownValues(state.StatusFilter);
        _sort = OdsSortHelpers.Resolve(_sortFields, state.SortField, state.SortDirection, DefaultSort);
        _pageSize = state.PageSize == 0 ? 25 : state.PageSize;
    }

    private TagsPageState BuildPageState() => new()
    {
        OverviewOpen = _overviewOpen,
        SearchOpen = _searchOpen,
        Search = _search,
        StatusFilter = [.. _statusFilter],
        SortField = _sort.Key,
        SortDirection = _sort.Dir,
        PageSize = _pageSize,
    };

    private void PersistPageState() => PageState.QueueSave(PageStateKey, BuildPageState());

    private void OnOverviewToggled(bool open) { _overviewOpen = open; PersistPageState(); }
    private void OnSearchToggled(bool open) { _searchOpen = open; PersistPageState(); }
    private void OnSearchChanged(string value) { _search = value ?? string.Empty; PersistPageState(); }
    private async Task OnStatusFilterChanged(IReadOnlyCollection<string> values) { _statusFilter = values ?? []; PersistPageState(); await ReloadAsync(); }
    private async Task OnSortChanged(OdsTableSort sort) { _sort = sort; PersistPageState(); await ReloadAsync(); }

    private sealed class TagsPageState
    {
        public bool OverviewOpen { get; set; } = true;
        public bool SearchOpen { get; set; } = true;
        public string Search { get; set; } = string.Empty;
        public List<string> StatusFilter { get; set; } = [];
        public string? SortField { get; set; }
        public OdsSortDirection? SortDirection { get; set; }
        public int PageSize { get; set; } = 25;
    }

    private async Task LoadPermissionsAsync()
    {
        var user = await AuthenticationStateProvider.GetUserAsync();
        _canCreate = user.HasPermission(CreateClaim);
        _canUpdate = user.HasPermission(UpdateClaim);
        _canDelete = user.HasPermission(DeleteClaim);
    }

    // Server-side fetch (issue #277): name search + status filter + name sort applied by the API.
    private async Task GetTags()
    {
        // First load blanks the table for a spinner; every later fetch keeps the rows and shows the bar.
        if (!_isLoading)
        {
            _refetching = true;
            StateHasChanged();
        }

        var response = await _listLoader.RunAsync(ct => Tags.ListAsync(
            _page, _pageSize,
            search: _search,
            status: _statusFilter,
            sortBy: _sort.Key,
            sortDir: _sort.Dir == OdsSortDirection.Asc ? "asc" : "desc",
            ct: ct));
        if (response.IsSuperseded)
        {
            return;
        }

        var load = response.Value.PagedOrToast(Snackbar, Noun);
        if (load.IsSuccess)
        {
            _tags = [.. load.Items];
            _totalCount = load.TotalCount;
            _loadError = false;
            _announce = _totalCount == 0 ? "No tags match your filters."
                : $"Showing {OdsPagerMath.FirstShown(_page, _pageSize, _totalCount)}–{OdsPagerMath.LastShown(_page, _pageSize, _totalCount)} of {_totalCount} tag{(_totalCount == 1 ? "" : "s")}.";
        }
        else
        {
            _loadError = true;
            _announce = "Couldn't load tags.";
        }

        _isLoading = false;
        _refetching = false;
        StateHasChanged();
    }

    // Reset to page 1, then fetch — for any search / filter / sort / size change. Page navigation
    // calls GetTags directly so it keeps the requested page.
    private Task ReloadAsync()
    {
        _page = 1;
        return GetTags();
    }

    private Task OnPageChanged(int page)
    {
        _page = page;
        return GetTags();
    }

    private Task OnPageSizeChanged(int size)
    {
        _pageSize = size;
        _page = 1;
        PersistPageState();
        return GetTags();
    }

    private async Task ClearFilters()
    {
        _search = string.Empty;
        _statusFilter = [];
        PersistPageState();
        await ReloadAsync();
    }

    private IReadOnlyList<OdsMenuItem> BuildActions(TRow t, OdsRecordActionContext ctx)
    {
        // No "View details": the three columns are the whole record, so rows don't expand.
        var items = new List<OdsMenuItem>();

        if (_canUpdate)
        {
            items.Add(new OdsMenuItem { Icon = "edit", Label = "Edit", OnClick = EventCallback.Factory.Create(this, () => EditClicked(t)) });
            items.Add(new OdsMenuItem
            {
                Icon = Archived(t) is not null ? "unarchive" : "archive",
                Label = Archived(t) is not null ? "Restore" : "Archive",
                OnClick = EventCallback.Factory.Create(this, () => ToggleArchive(t)),
            });
        }

        items.Add(OdsMenuItem.CopyId(EventCallback.Factory.Create(this, () => CopyId(Id(t)))));

        if (_canDelete)
        {
            items.Add(new OdsMenuItem { Divider = true });
            items.Add(new OdsMenuItem { Icon = "delete", Label = "Delete", Danger = true, OnClick = EventCallback.Factory.Create(this, ctx.Remove) });
        }

        return items;
    }

    // ── Create / edit ───────────────────────────────────────────────────────────
    // The dialog's draft lives here rather than in the dialog so create and edit can share one
    // instance. _editId is the mode switch: Guid.Empty = create.
    private bool _formOpen;
    private Guid _formKey;
    private Guid _editId;
    private bool _editArchived;
    private string? _draftName;
    private string? _draftDescription;
    private string? _draftNameError;
    private string? _draftIcon;
    private string? _draftIconError;
    private string? _draftColor;
    private bool _draftColorValid = true;
    private bool _draftColorShowErrors;
    private string? _draftColorError;
    private bool _saving;
    private OdsTagColorPicker? _colorPicker;

    private bool _isEditing => _editId != Guid.Empty;

    private void AddClicked()
    {
        if (!_canCreate)
        {
            return;
        }

        _editId = Guid.Empty;
        _editArchived = false;
        _draftName = null;
        _draftDescription = null;
        _draftNameError = null;
        _draftIcon = null;
        _draftIconError = null;
        ResetColorDraft(null);
        _formKey = Guid.NewGuid();
        _formOpen = true;
    }

    private void EditClicked(TRow tag)
    {
        if (!_canUpdate)
        {
            return;
        }

        _editId = Id(tag);
        _editArchived = Archived(tag) is not null;
        _draftName = Name(tag);
        _draftDescription = Description(tag);
        _draftNameError = null;
        // An unknown stored key opens as Default, as the server projects it.
        _draftIcon = IconOf is null ? null : TagIcons.Normalize(IconOf(tag));
        _draftIconError = null;
        ResetColorDraft(ColorOf(tag));
        _formKey = Guid.NewGuid();
        _formOpen = true;
    }

    private async Task<bool> SaveAsync()
    {
        if (_isEditing ? !_canUpdate : !_canCreate)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_draftName))
        {
            _draftNameError = "Give the tag a name.";
            return false;
        }

        _draftNameError = null;

        // Custom with an empty or invalid hex blocks submit with its own message, focus on the field.
        if (!_draftColorValid)
        {
            _draftColorShowErrors = true;
            StateHasChanged();
            if (_colorPicker is not null)
            {
                await _colorPicker.FocusErrorAsync();
            }

            return false;
        }

        // Archive / restore is a separate row action, so an edit preserves the current state. The icon
        // is always sent where the family has one: Default is null, never the default key.
        var body = WriteFor(
            _draftName!.Trim(),
            string.IsNullOrWhiteSpace(_draftDescription) ? null : _draftDescription!.Trim(),
            archived: _isEditing && _editArchived,
            icon: _draftIcon,
            color: _draftColor);

        Odyssey.ApiClient.ApiResult result;
        _saving = true;
        StateHasChanged();
        try
        {
            result = _isEditing
                ? await Tags.UpdateAsync(_editId, body)
                : await Tags.CreateAsync(body);
        }
        finally
        {
            _saving = false;
        }

        // A duplicate name is a 409 keyed to `name` (issue #75 §5.11). Rendering it at the FIELD is the
        // point: the generic handling below would surface "a tag called X already exists" as an
        // unattributed "Update failed" toast, leaving this page worse at explaining the uniqueness rule
        // than the budget-item dialog that merely consumes it. Everything else still toasts.
        if (result.Problem?.ErrorFor("name") is { } fieldError)
        {
            _draftNameError = fieldError;
            return false;
        }

        // Only reachable with a stale client catalogue: the picker offers nothing the server refuses.
        if (IconOf is not null && result.Problem?.ErrorFor("icon") is { } iconError)
        {
            _draftIconError = iconError;
            return false;
        }

        // The picker only offers what the server accepts, so this is a stale client or a race.
        if (result.Problem?.ErrorFor("color") is { } colorError)
        {
            _draftColorError = colorError;
            StateHasChanged();
            if (_colorPicker is not null)
            {
                await _colorPicker.FocusErrorAsync();
            }

            return false;
        }

        return Invalidated(result.Toast(Snackbar,
            _isEditing ? "Update failed" : "Unable to create tag",
            _isEditing ? "Tag updated." : "Tag created."));
    }

    /// <summary>
    /// The one place a write body is built. A family with icons always carries the tag's icon —
    /// normalised, so Default (and an unknown key) is <c>null</c>, never the default key — and a
    /// family without them never carries one.
    /// </summary>
    private TagWrite WriteFor(string name, string? description, bool archived, string? icon, string? color) =>
        WriteFor(IconOf is not null, name, description, archived, icon, color);

    /// <remarks>
    /// The colour is sent as received or picked, through <see cref="Odyssey.Client.Theme.UserColor.Canonical"/>
    /// — the server already projects an invalid stored value to <c>null</c>, so an archive never invents one.
    /// </remarks>
    internal static TagWrite WriteFor(bool hasIcons, string name, string? description, bool archived, string? icon, string? color) =>
        new(name, description, archived, hasIcons ? TagIcons.Normalize(icon) : null, Odyssey.Client.Theme.UserColor.Canonical(color));

    private void ResetColorDraft(string? color)
    {
        _draftColor = Odyssey.Client.Theme.UserColor.Canonical(color);
        _draftColorValid = true;
        _draftColorShowErrors = false;
        _draftColorError = null;
    }

    private void OnDraftColorChanged(string? value)
    {
        _draftColor = value;
        _draftColorError = null;
    }

    private void OnDraftColorValidChanged(bool valid)
    {
        _draftColorValid = valid;
        if (valid)
        {
            _draftColorShowErrors = false;
        }
    }

    private void OnDraftIconChanged(string? value)
    {
        _draftIcon = value;
        _draftIconError = null;
    }

    // Typing clears the server's verdict — the name it was about is no longer the name in the field.
    private void OnDraftNameChanged(string? value)
    {
        _draftName = value;
        _draftNameError = null;
    }

    // Transaction tags are cached for the whole session so the pickers don't re-fetch them per dialog
    // open (issue #372); a write here has to drop that cache. A host whose tags are cached elsewhere
    // passes OnTagsChanged instead.
    private bool Invalidated(bool saved)
    {
        if (saved && typeof(TRow) == typeof(ExistingTransactionTag))
        {
            ReferenceData.InvalidateTransactionTags();
        }

        if (saved)
        {
            OnTagsChanged?.Invoke();
        }

        return saved;
    }

    // A create can land anywhere in the sort order, so it returns to page 1; an edit leaves the
    // reader where they were — only the overview set and the visible window reload.
    private Task OnFormSaved() => _isEditing ? RefreshCurrentPageAsync() : RefreshAsync();

    // ── Archive / delete ────────────────────────────────────────────────────────
    // Archive/restore replays the tag through the full PUT contract, flipping only the archival flag.
    private async Task ToggleArchive(TRow tag)
    {
        if (!_canUpdate)
        {
            return;
        }

        // The icon rides along: a full-replacement PUT without it would reset the tag to the default.
        var body = WriteFor(Name(tag), Description(tag), archived: Archived(tag) is null, icon: IconOf?.Invoke(tag), color: ColorOf(tag));
        if (Invalidated((await Tags.UpdateAsync(Id(tag), body)).Toast(Snackbar, "Update failed", "Tag updated.")))
        {
            await RefreshCurrentPageAsync();
        }

        StateHasChanged();
    }

    private async Task HandleDelete(object key)
    {
        if (!_canDelete)
        {
            return;
        }

        var tag = _tags.FirstOrDefault(t => Id(t).Equals(key));
        if (tag is null)
        {
            return;
        }

        var result = await Tags.DeleteAsync(Id(tag));
        if (ShowDeleteBlocked(tag, result))
        {
            return;
        }

        if (Invalidated(result.Toast(Snackbar, "Delete failed", "Tag deleted.")))
        {
            // Full refresh, not a local Remove: the delete changes the total, so the pager and the
            // current page have to be re-fetched or the page renders short against a stale count.
            await RefreshAsync();
        }

        StateHasChanged();
    }

    /// <summary>
    /// The blocked dialog's clauses for a delete result: only a <c>409</c> the family's reader recognises, with at least
    /// one clause.
    /// </summary>
    internal static IReadOnlyList<string>? BlockedClausesOf(ApiResult result, Func<ApiProblem, IReadOnlyList<string>?>? reader) =>
        result.Status == HttpStatusCode.Conflict && result.Problem is { } problem && reader is not null
            && reader(problem) is { Count: > 0 } clauses
            ? clauses
            : null;

    /// <summary>A refused delete the family reads as "in use" opens the blocked dialog instead of a toast.</summary>
    private bool ShowDeleteBlocked(TRow tag, ApiResult result)
    {
        if (BlockedClausesOf(result, DeleteBlockedClauses) is not { } clauses)
        {
            return false;
        }

        _blockedTagName = Name(tag);
        _blockedClauses = clauses;
        _blockedKey = Guid.NewGuid();
        _blockedOpen = true;
        StateHasChanged();
        return true;
    }

    // Close only flips Open: the dialog stays mounted so OdsModal sees the open → closed edge and returns focus to
    // the opener (WCAG 2.4.3). The next refusal replaces it under a fresh key.
    private void OnBlockedOpenChanged(bool open) => _blockedOpen = open;

    private async Task RefreshCurrentPageAsync()
    {
        await RefreshOverviewAsync();
        await GetTags();
    }

    private Task CopyId(Guid id) => Clipboard.CopyAsync(id.ToString(), OdsCopied.Id("Tag"));

    public void Dispose() => _listLoader.Dispose();
}
