using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.Client.Authorization;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Authorization;

namespace Odyssey.Client.Pages.Finance;

public partial class TransactionsPage
{
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;
    [Inject] private IJSRuntime Js { get; set; } = default!;

    private List<ExistingTransaction> _transactions = new();
    // Server-computed rollup backing the overview breakdown + header count/totals (issue #372). It
    // covers the whole ledger — unlike the display list, which the server filters — so the page never
    // fetches the full table just to count and sum rows in the browser.
    private TransactionSummary? _summary;
    private List<ExistingAccount> _accounts = new();
    private List<ExistingTransactionTag> _tags = new();
    private List<ExistingContact> _contacts = new();

    private bool _isLoading = true;
    private bool _refetching;
    // Latest-request-wins for the grid fetch (issue #249): a superseded response touches nothing.
    private readonly ListLoader _listLoader = new();
    private bool _loadError;
    private string _announce = "";

    // Server pagination (OdsPager): 1-based page + rows-per-page. The footer pager owns the size;
    // the toolbar OdsPageSizeSelect mirrors it. TotalCount comes from the server's PagedResult.
    private int _page = 1;
    private int _pageSize = OdsPageSizes.Default[0];
    private int _totalCount;
    private bool _canCreate;
    private bool _canUpdate;
    private bool _canDelete;
    private bool _canDownloadFiles;
    private bool _canUploadFiles;
    private bool _canDeleteFiles;
    // The merchant picker reads the contacts list endpoint, which transactions.read alone does not
    // buy. Without the claim the filter is withheld rather than offered empty — the ledger's merchant
    // COLUMN still reads, because the server embeds the resolved name on the transaction itself.
    private bool _canReadContacts;

    private const string PageStateKey = "transactions-page";
    private bool _overviewOpen = true;
    private bool _searchOpen = true;
    private string _search = string.Empty;
    private IReadOnlyCollection<string> _accountFilter = [];
    private IReadOnlyCollection<string> _statusFilter = [];
    private IReadOnlyCollection<string> _tagFilter = [];
    private IReadOnlyCollection<string> _merchantFilter = [];
    private IReadOnlyCollection<string> _directionFilter = [];

    // Sort (§6.2): the curated keys already back the OdsTxnTable columns; one OdsTableSort syncs
    // the toolbar control with the header sort. Default: Date, newest first.
    private static readonly OdsTableSort DefaultSort = new("date", OdsSortDirection.Desc);
    private OdsTableSort _sort = DefaultSort;
    private static readonly IReadOnlyList<OdsSortField<ExistingTransaction>> _sortFields =
    [
        new() { Key = "date", Label = "Date", Type = OdsSortType.Date },
        new() { Key = "amount", Label = "Amount", Type = OdsSortType.Number },
        new() { Key = "desc", Label = "Description", Type = OdsSortType.Text },
        new() { Key = "contact", Label = "Merchant", Type = OdsSortType.Text },
        new() { Key = "account", Label = "Account", Type = OdsSortType.Text },
        new() { Key = "status", Label = "Status", Type = OdsSortType.Status },
    ];

    // OdsMultiSelect filter option projections (the picker keys on string values).
    private IReadOnlyList<OdsOption> _accountOptions =>
        [.. _accounts.Select(AccountOption)];

    /// <summary>An account row: its type's glyph and colour, as on its Accounts card and the Account type filter.</summary>
    internal static OdsOption AccountOption(ExistingAccount account) =>
        new(account.AccountId.ToString(), account.Name)
        {
            Icon = AccountTypeVisuals.MaterialIcon(account.AccountType),
            IconColor = AccountTypeVisuals.FgColor(account.AccountType),
        };
    /// <summary>The Tag filter glyph's ink for a tag with no valid colour of its own (DS Transactions).</summary>
    internal const string TagFilterFallbackInk = "var(--tag-text)";

    internal static OdsOption TagFilterOption(ExistingTransactionTag tag)
    {
        var option = OdsTransactionTagOptions.From(tag);
        return option with { IconColor = option.IconColor ?? TagFilterFallbackInk };
    }

    private IReadOnlyList<OdsOption> _tagOptions =>
        [.. _tags.Select(TagFilterOption)];
    // The merchant picker lists every contact, not just the ones present on the loaded page: the list
    // is server-paged, so "the contacts on these rows" would shrink as the user pages through.
    private IReadOnlyList<OdsOption> _merchantOptions =>
        // The one contact projection every picker uses: the contact type's glyph and colour (company,
        // person, …) and the deceased / dissolved suffix.
        [.. _contacts.Select(MerchantOption)];

    /// <summary>A merchant row: the shared contact projection — the contact type's glyph and colour, and the
    /// deceased / dissolved suffix every contact picker shows.</summary>
    internal static OdsOption MerchantOption(ExistingContact contact) => OdsContactOptions.From(contact);

    // One definition for each "By …" tile and its filter, so both wear one glyph and tone.
    private static readonly OdsBreakdownDef<TransactionStatus>[] StatusDefs = TransactionStatusVisuals.BreakdownDefs;

    private static readonly OdsBreakdownDef<string>[] DirectionDefs =
    [
        new("income", "Money in", "income", "arrow_downward"),
        new("expense", "Money out", "expense", "arrow_upward"),
    ];

    internal static readonly IReadOnlyList<OdsOption> _statusOptions =
        OdsBreakdown.Options(StatusDefs);

    private IReadOnlyList<OdsBreakdownRow> StatusRows => OdsBreakdown.CountedStatusRows<TransactionStatus>(
        status => _summary?.CountsByStatus is not { } c ? 0 : status switch
        {
            TransactionStatus.Approved => c.Approved,
            TransactionStatus.Flagged => c.Flagged,
            TransactionStatus.Scheduled => c.Scheduled,
            TransactionStatus.Overdue => c.Overdue,
            _ => c.New,
        },
        StatusDefs);

    private IReadOnlyList<OdsBreakdownRow> DirectionRows => OdsBreakdown.CountedStatusRows<string>(
        key => key == "income" ? _summary?.IncomeCount ?? 0 : _summary?.ExpenseCount ?? 0,
        DirectionDefs);
    internal static readonly IReadOnlyList<OdsOption> _directionOptions = OdsBreakdown.Options(DirectionDefs);

    // Header sub totals — the whole ledger's count and its money in / out. Naive cross-currency sums
    // (the app has no FX on this path), so they are written with NO currency code, like the Accounts
    // "combined" figure: naming one would assert a denomination the sum is not in. Mirrors the design
    // system's Transactions sub. Computed server-side (issue #372).
    private int TotalCount => _summary?.TotalTransactions ?? 0;
    private decimal TotalIn => _summary?.TotalIn ?? 0m;
    private decimal TotalOut => _summary?.TotalOut ?? 0m;

    /// <summary>Expected payments are in no figure of the sub-line, so it names them after the figures.</summary>
    private string? UnpaidText => _summary?.CountsByStatus is { } c
        ? TransactionStatusVisuals.UnpaidText(c.Scheduled, c.Overdue)
        : null;

    private static string Money(decimal value) => OdsMoney.Format(value, currencyCode: null);

    private bool _hasFilters => !string.IsNullOrWhiteSpace(_search)
        || _accountFilter.Count > 0 || _statusFilter.Count > 0
        || _tagFilter.Count > 0 || _merchantFilter.Count > 0 || _directionFilter.Count > 0;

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
        await LoadOptionsAsync();
    }

    // ── Page-state persistence (search section + filters) ─────────────────────
    // Account/Tag options are data-driven (loaded later) → restored as-is; the
    // static Status/Direction filters are sanitised against their options.
    private Task RestorePageStateAsync() =>
        PageState.RestoreOrSeedAsync<TransactionsPageState>(PageStateKey, ApplyPageState, BuildPageState);

    private void ApplyPageState(TransactionsPageState state)
    {
        _overviewOpen = state.OverviewOpen;
        _searchOpen = state.SearchOpen;
        _search = state.Search ?? string.Empty;
        _accountFilter = state.AccountFilter ?? [];
        _tagFilter = state.TagFilter ?? [];
        _merchantFilter = state.MerchantFilter ?? [];
        _statusFilter = _statusOptions.KnownValues(state.StatusFilter);
        _directionFilter = _directionOptions.KnownValues(state.DirectionFilter);
        _sort = OdsSortHelpers.Resolve(_sortFields, state.SortField, state.SortDirection, DefaultSort);
        _pageSize = OdsPageSizes.Restore(state.PageSize);
    }

    private TransactionsPageState BuildPageState() => new()
    {
        OverviewOpen = _overviewOpen,
        SearchOpen = _searchOpen,
        Search = _search,
        AccountFilter = [.. _accountFilter],
        StatusFilter = [.. _statusFilter],
        TagFilter = [.. _tagFilter],
        MerchantFilter = [.. _merchantFilter],
        DirectionFilter = [.. _directionFilter],
        SortField = _sort.Key,
        SortDirection = _sort.Dir,
        PageSize = _pageSize,
    };

    private void PersistPageState() => PageState.QueueSave(PageStateKey, BuildPageState());

    private void OnOverviewToggled(bool open) { _overviewOpen = open; PersistPageState(); }
    private void OnSearchToggled(bool open) { _searchOpen = open; PersistPageState(); }
    private void OnSearchChanged(string value) { _search = value ?? string.Empty; PersistPageState(); }
    private async Task OnAccountFilterChanged(IReadOnlyCollection<string> values) { _accountFilter = values ?? []; PersistPageState(); await ReloadAsync(); }
    private async Task OnStatusFilterChanged(IReadOnlyCollection<string> values) { _statusFilter = values ?? []; PersistPageState(); await ReloadAsync(); }
    private async Task OnTagFilterChanged(IReadOnlyCollection<string> values) { _tagFilter = values ?? []; PersistPageState(); await ReloadAsync(); }
    private async Task OnMerchantFilterChanged(IReadOnlyCollection<string> values) { _merchantFilter = values ?? []; PersistPageState(); await ReloadAsync(); }
    private async Task OnDirectionFilterChanged(IReadOnlyCollection<string> values) { _directionFilter = values ?? []; PersistPageState(); await ReloadAsync(); }
    private async Task OnSortChanged(OdsTableSort sort) { _sort = sort; PersistPageState(); await ReloadAsync(); }

    private sealed class TransactionsPageState
    {
        public bool OverviewOpen { get; set; } = true;
        public bool SearchOpen { get; set; } = true;
        public string Search { get; set; } = string.Empty;
        public List<string> AccountFilter { get; set; } = [];
        public List<string> StatusFilter { get; set; } = [];
        public List<string> TagFilter { get; set; } = [];
        public List<string> MerchantFilter { get; set; } = [];
        public List<string> DirectionFilter { get; set; } = [];
        public string? SortField { get; set; }
        public OdsSortDirection? SortDirection { get; set; }
        public int PageSize { get; set; } = OdsPageSizes.Default[0];
    }

    // Full refresh: unfiltered header rollup + server-filtered display list. Used on load and after
    // mutations — a create/update/delete moves the totals, so both have to be re-fetched.
    private async Task RefreshAsync()
    {
        await Task.WhenAll(LoadSummary(), ReloadAsync());
    }

    private async Task LoadSummary()
    {
        _summary = await Transactions.GetSummaryAsync();
        StateHasChanged();
    }

    // Reset to the first page, then fetch — for any search / filter / sort / size change (the server
    // list contract). Page navigation calls GetTransactions directly so it keeps the requested page.
    private Task ReloadAsync()
    {
        _page = 1;
        return GetTransactions();
    }

    private Task OnPageChanged(int page)
    {
        _page = page;
        return GetTransactions();
    }

    private Task OnPageSizeChanged(int size)
    {
        _pageSize = size;
        _page = 1;
        PersistPageState();
        return GetTransactions();
    }

    private async Task LoadPermissionsAsync()
    {
        var user = await AuthenticationStateProvider.GetUserAsync();

        _canCreate = user.HasPermission(PermissionClaims.TransactionsCreate);
        _canUpdate = user.HasPermission(PermissionClaims.TransactionsUpdate);
        _canDelete = user.HasPermission(PermissionClaims.TransactionsDelete);
        _canDownloadFiles = user.HasPermission(PermissionClaims.FilesRead);
        _canUploadFiles = user.HasPermission(PermissionClaims.FilesCreate);
        _canDeleteFiles = user.HasPermission(PermissionClaims.FilesDelete);
        _canReadContacts = user.HasPermission(PermissionClaims.ContactsRead);
    }

    // Server-side fetch (issue #277): search + account/status/tag/merchant/direction filters + sort
    // applied by the API.
    private async Task GetTransactions()
    {
        // First load blanks the table for a spinner; every later fetch keeps the rows and shows the bar.
        if (!_isLoading)
        {
            _refetching = true;
            StateHasChanged();
        }

        // Direction is a two-value toggle (income/expense): filter only when exactly one is selected.
        var response = await _listLoader.RunAsync(ct => Transactions.ListAsync(
            _page, _pageSize,
            search: _search,
            accountIds: _accountFilter,
            statuses: _statusFilter,
            tagIds: _tagFilter,
            contactIds: _merchantFilter,
            direction: _directionFilter,
            sortBy: _sort.Key,
            sortDir: _sort.Dir == OdsSortDirection.Asc ? "asc" : "desc",
            ct: ct));
        if (response.IsSuperseded)
        {
            return;
        }

        var load = response.Value.PagedOrToast(Snackbar, "transactions");
        if (load.IsSuccess)
        {
            _transactions = [.. load.Items];
            _totalCount = load.TotalCount;
            _loadError = false;
            _announce = _totalCount == 0 ? "No transactions match your filters."
                : $"Showing {OdsPagerMath.FirstShown(_page, _pageSize, _totalCount)}–{OdsPagerMath.LastShown(_page, _pageSize, _totalCount)} of {_totalCount} transaction{(_totalCount == 1 ? "" : "s")}.";
        }
        else
        {
            _loadError = true;
            _announce = "Couldn't load transactions.";
        }

        _isLoading = false;
        _refetching = false;
        StateHasChanged();
    }

    // Account / tag / contact lists feed the header filters. Loaded after the table so the grid paints first;
    // failures are non-fatal.
    private async Task LoadOptionsAsync()
    {
        _accounts = ((await Accounts.ListAllAsync()).ItemsOrToast(Snackbar, "accounts"))
            .OrderBy(a => a.Name).ToList();

        _tags = [.. (await ReferenceData.TransactionTagsAsync()).OrderBy(t => t.Name)];

        if (_canReadContacts)
        {
            _contacts = [.. (await ReferenceData.ContactsAsync()).OrderBy(c => c.ResolvedDisplayName)];
        }

        StateHasChanged();
    }

    // A dialog's inline tag create POSTs at once, so the tag exists even when the dialog is cancelled (issue #613):
    // the Tag filter needs it now. The creator dropped the session cache, so this re-read is fresh; a failed one
    // keeps the list the page has.
    internal async Task OnTagsCreatedAsync(IReadOnlyCollection<Guid> ids)
    {
        if (!TagQuickCreateHost.NeedsTagReload(ids, _tags, t => t.TransactionTagId))
        {
            return;
        }

        var load = await ReferenceData.TransactionTagsLoadAsync();
        if (!load.Failed)
        {
            _tags = [.. load.Items.OrderBy(t => t.Name)];
            StateHasChanged();
        }
    }

    private async Task ClearFilters()
    {
        _search = string.Empty;
        _accountFilter = [];
        _statusFilter = [];
        _tagFilter = [];
        _merchantFilter = [];
        _directionFilter = [];
        PersistPageState();
        await ReloadAsync();
    }

    // The row menu is shared with the three embedded ledgers (TransactionRowMenu), so a row offers
    // the same actions wherever it is rendered.
    private IReadOnlyList<OdsMenuItem> BuildActions(ExistingTransaction t, OdsRecordActionContext ctx) =>
        TransactionRowMenu.Build(this, t, ctx, _canUpdate, _canDelete,
            row => EditClickedAsync(row, ctx.MenuTriggerId), SetStatus, row => SettleClickedAsync(row, ctx.MenuTriggerId), CopyId,
            _canUploadFiles || _canDownloadFiles ? AttachAsync : null);

    // ── Attach documents (row menu) ──────────────────────────────────────────
    private ExistingTransaction? _attachTransaction;
    private Guid _attachKey;
    private bool _attachOpen;

    private Task AttachAsync(ExistingTransaction t)
    {
        if (!_canUpdate)
        {
            return Task.CompletedTask;
        }

        _attachTransaction = t;
        _attachKey = Guid.NewGuid();
        _attachOpen = true;
        return Task.CompletedTask;
    }

    private bool _createOpen;
    private Guid _createKey;

    private void AddClicked()
    {
        if (!_canCreate)
        {
            return;
        }

        _createKey = Guid.NewGuid();
        _createOpen = true;
    }

    private const string ListId = "transactions-list";

    private TransactionEditHost _editHost = default!;

    private Task EditClickedAsync(ExistingTransaction t, string menuTriggerId) =>
        _canUpdate ? _editHost.EditAsync(t, menuTriggerId) : Task.CompletedTask;

    private Task SettleClickedAsync(ExistingTransaction t, string menuTriggerId) =>
        _canUpdate ? _editHost.SettleAsync(t, menuTriggerId) : Task.CompletedTask;

    private async Task HandleDelete(object key)
    {
        if (!_canDelete)
        {
            return;
        }

        var transaction = _transactions.FirstOrDefault(t => t.TransactionId.Equals(key));
        if (transaction is null)
        {
            return;
        }

        // Refreshed after a failure too: a refused delete (409) means the row changed under it.
        (await Transactions.DeleteAsync(transaction.TransactionId))
            .Toast(Snackbar, "Delete failed", TransactionStatusVisuals.DeletedMessage(transaction), requireInteraction: true);
        // Full refresh, not a local Remove: the delete changes the total, so the pager and the
        // current page have to be re-fetched or the page renders short against a stale count.
        await RefreshAsync();
        await Js.InvokeVoidAsync("odsFocusIfNowhere", ListId);

        StateHasChanged();
    }

    // Change a transaction's status in place — the patch is TransactionRowMenu's, shared with the
    // embedded ledgers, so the quick Approve / Flag / Reset actions write the same thing everywhere.
    private async Task SetStatus(ExistingTransaction t, TransactionStatus status)
    {
        if (!_canUpdate || t.Status == status)
        {
            return;
        }

        if ((await Transactions.UpdateAsync(t.TransactionId, TransactionRowMenu.StatusPatch(t, status)))
            .Toast(Snackbar, "Update failed", "Transaction updated.", requireInteraction: true))
        {
            await RefreshAsync();
        }
    }

    private Task CopyId(Guid transactionId) =>
        Clipboard.CopyAsync(transactionId.ToString(), OdsCopied.Id("Transaction"));

    public void Dispose() => _listLoader.Dispose();
}
