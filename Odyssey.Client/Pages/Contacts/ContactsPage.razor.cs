using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.Client.Authorization;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;

namespace Odyssey.Client.Pages.Contacts;

public partial class ContactsPage
{
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    private OdsConfirm _confirm = default!;

    private List<ExistingContact> _contacts = new();
    private List<ExistingContact> _allContacts = new();
    private bool _isLoading = true;
    private bool _refetching;
    // Latest-request-wins for the list fetch (issue #249): a superseded response touches nothing.
    private readonly ListLoader _listLoader = new();
    private bool _loadError;
    private string _announce = "";

    // Card-list windowing (OdsInfiniteList): the "Load N at a time" batch size. The list itself is
    // the whole filtered set — search, filters and sort stay server-side; only the windowing is local,
    // as on every other record-card page.
    private int _batch = OdsPageSizes.Batch[0];
    private int _totalCount;

    // The list owns ONE open card: expanding a record collapses its siblings, so the page never turns
    // into a wall of open bodies the user has to scroll past.
    private Guid? _openId;

    private bool _canCreate;
    private bool _canUpdate;
    private bool _canDelete;

    // The other halves of the composed detach gate (issue #27 §7 #6, widened by issue #157 §7.3).
    // The server enforces them with a 403 — per blocker class actually present — and these only keep
    // the blocked-delete dialog from offering an action it knows will fail.
    private bool _canUpdateContracts;
    private bool _canImport => _canCreate && _canUpdate; // POST vcard requires BOTH claims (§7.3)

    private bool _exporting;
    private bool _importOpen;

    // The blocked-delete dialog's state. The key forces a fresh component per refusal, so a second
    // blocked delete never reopens on the previous one's result step.
    private bool _blockedOpen;
    private Guid _blockedKey;
    private ExistingContact? _blockedContact;
    private ContactContractBeneficiaryBlockers _blockedContracts = new();
    private Odyssey.Dtos.Books.ContactBookCreditBlockers? _blockedBooks;
    private bool _blockedBooksUnreadable;
    private bool _detachRefused;

    private const string PageStateKey = "contacts-page";
    private bool _overviewOpen = true;
    private bool _searchOpen = true;
    private string _search = string.Empty;

    // Sort (§6.4): Name + Type curated; one OdsTableSort synced with the table headers.
    private static readonly OdsTableSort DefaultSort = new("name", OdsSortDirection.Asc);
    private OdsTableSort _sort = DefaultSort;
    private static readonly IReadOnlyList<OdsSortField<ExistingContact>> _sortFields =
    [
        new() { Key = "name", Label = "Name", Type = OdsSortType.Text },
        new() { Key = "type", Label = "Type", Type = OdsSortType.Status },
    ];

    // Overview/breakdown reflect the whole dataset (issue #277 follow-up): derived from the unfiltered
    // _allContacts, not the server-filtered display list.
    private IReadOnlyList<OdsBreakdownRow> TypeRows => OdsBreakdown.TypeRows(
        _allContacts.Where(c => c.Archived is null), c => c.Type, Enum.GetValues<ContactType>(),
        t => { var m = OdsTypeRegistries.ContactTypeOf(t.ToString()); return (m.Icon, m.Color, m.Label); });

    private IReadOnlyList<OdsBreakdownRow> StatusRows => OdsBreakdown.StatusRows(
        _allContacts, c => c.Archived is not null ? "archived" : "active",
        StatusDefs);

    // One definition for the "By status" tile and the Status filter, so both wear one glyph and tone.
    private static readonly OdsBreakdownDef<string>[] StatusDefs =
    [
        new("active", "Active", "income", "task_alt"),
        new("archived", "Archived", "outline", "inventory_2"),
    ];
    private IReadOnlyCollection<string> _typeFilter = [];
    private IReadOnlyCollection<string> _statusFilter = [];

    internal static readonly IReadOnlyList<OdsOption> _statusOptions =
        OdsBreakdown.Options(StatusDefs);

    private int _activeCount => _allContacts.Count(c => c.Archived is null);
    private int _archivedCount => _allContacts.Count - _activeCount;
    private bool _hasFilters => !string.IsNullOrWhiteSpace(_search) || _typeFilter.Count > 0 || _statusFilter.Count > 0;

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

    // Full refresh: unfiltered overview set + server-filtered display list.
    private async Task RefreshAsync()
    {
        _allContacts = (await Contacts.ListAllAsync()).ItemsOrToast(Snackbar, "contacts");
        await ReloadAsync();
    }

    // ── Page-state persistence (search section + filters) ─────────────────────
    // Type values are stable ContactType enum names → restored as-is; the
    // static Status filter is sanitised against its options.
    private Task RestorePageStateAsync() =>
        PageState.RestoreOrSeedAsync<ContactsPageState>(PageStateKey, ApplyPageState, BuildPageState);

    private void ApplyPageState(ContactsPageState state)
    {
        _overviewOpen = state.OverviewOpen;
        _searchOpen = state.SearchOpen;
        _search = state.Search ?? string.Empty;
        _typeFilter = state.TypeFilter ?? [];
        _statusFilter = _statusOptions.KnownValues(state.StatusFilter);
        _sort = OdsSortHelpers.Resolve(_sortFields, state.SortField, state.SortDirection, DefaultSort);
        _batch = OdsPageSizes.Restore(state.BatchSize, OdsPageSizes.Batch);
    }

    private ContactsPageState BuildPageState() => new()
    {
        OverviewOpen = _overviewOpen,
        SearchOpen = _searchOpen,
        Search = _search,
        TypeFilter = [.. _typeFilter],
        StatusFilter = [.. _statusFilter],
        SortField = _sort.Key,
        SortDirection = _sort.Dir,
        BatchSize = _batch,
    };

    private void PersistPageState() => PageState.QueueSave(PageStateKey, BuildPageState());

    private void OnOverviewToggled(bool open) { _overviewOpen = open; PersistPageState(); }
    private void OnSearchToggled(bool open) { _searchOpen = open; PersistPageState(); }
    private void OnSearchChanged(string value) { _search = value ?? string.Empty; PersistPageState(); }
    private async Task OnTypeFilterChanged(IReadOnlyCollection<string> values) { _typeFilter = values ?? []; PersistPageState(); await ReloadAsync(); }
    private async Task OnStatusFilterChanged(IReadOnlyCollection<string> values) { _statusFilter = values ?? []; PersistPageState(); await ReloadAsync(); }
    private async Task OnSortChanged(OdsTableSort sort) { _sort = sort; PersistPageState(); await ReloadAsync(); }

    private sealed class ContactsPageState
    {
        public bool OverviewOpen { get; set; } = true;
        public bool SearchOpen { get; set; } = true;
        public string Search { get; set; } = string.Empty;
        public List<string> TypeFilter { get; set; } = [];
        public List<string> StatusFilter { get; set; } = [];
        public string? SortField { get; set; }
        public OdsSortDirection? SortDirection { get; set; }
        public int BatchSize { get; set; } = OdsPageSizes.Batch[0];
    }

    private async Task LoadPermissionsAsync()
    {
        var user = await AuthenticationStateProvider.GetUserAsync();

        _canCreate = user.HasPermission(PermissionClaims.ContactsCreate);
        _canUpdate = user.HasPermission(PermissionClaims.ContactsUpdate);
        _canDelete = user.HasPermission(PermissionClaims.ContactsDelete);
        _canUpdateContracts = user.HasPermission(PermissionClaims.ContractsUpdate);
    }

    // Server-side fetch (issue #277): search/type/status/sort applied by the API.
    private async Task GetContacts()
    {
        // First load blanks the table for a spinner; every later fetch keeps the rows and shows the bar.
        if (!_isLoading)
        {
            _refetching = true;
            StateHasChanged();
        }

        // One window rather than a page: the card list windows on scroll, so the whole filtered set is
        // fetched and the batch size only governs how much of it is mounted at a time.
        var response = await _listLoader.RunAsync(ct => Contacts.ListAsync(
            page: 1, pageSize: OdsPageSizes.All,
            search: _search,
            types: _typeFilter,
            status: _statusFilter,
            sortBy: _sort.Key,
            sortDir: _sort.Dir == OdsSortDirection.Asc ? "asc" : "desc",
            ct: ct));
        if (response.IsSuperseded)
        {
            return;
        }

        var load = response.Value.PagedOrToast(Snackbar, "contacts");
        if (load.IsSuccess)
        {
            _contacts = [.. load.Items];
            _totalCount = load.TotalCount;
            _loadError = false;
            _announce = _totalCount == 0 ? "No contacts match your filters."
                : $"Showing {_totalCount} contact{(_totalCount == 1 ? "" : "s")}.";

            // A card that scrolled out of the filtered set must not stay open behind the filter.
            if (_openId is { } open && _contacts.All(c => c.ContactId != open))
            {
                _openId = null;
            }
        }
        else
        {
            _loadError = true;
            _announce = "Couldn't load contacts.";
        }

        _isLoading = false;
        _refetching = false;
        StateHasChanged();
    }

    private Task ReloadAsync() => GetContacts();

    // The batch size only changes how much of the already-fetched set is mounted, so it never refetches.
    private void OnBatchChanged(int size)
    {
        _batch = size;
        PersistPageState();
        StateHasChanged();
    }

    private void ToggleExpand(Guid contactId, bool open) => _openId = open ? contactId : null;

    private async Task ClearFilters()
    {
        _search = string.Empty;
        _typeFilter = [];
        _statusFilter = [];
        PersistPageState();
        await ReloadAsync();
    }

    // The card header already carries its own expand control, so the menu does not repeat it — unlike
    // the table row it replaced, whose only disclosure was this item.
    private IReadOnlyList<OdsMenuItem> BuildActions(ExistingContact c)
    {
        var items = new List<OdsMenuItem>();

        if (_canUpdate)
        {
            items.Add(new OdsMenuItem { Icon = "edit", Label = "Edit contact", OnClick = EventCallback.Factory.Create(this, () => EditClicked(c)) });

            // Conversion names its TARGET, so the menu only ever offers the one that exists for this
            // contact (issue #335). It lives here, never in the edit dialog, and is offered on an
            // archived contact too — converting leaves the archive state unchanged.
            items.Add(new OdsMenuItem
            {
                Icon = "swap_horiz",
                Label = c.Type == ContactType.Person ? "Convert to organization" : "Convert to person",
                OnClick = EventCallback.Factory.Create(this, () => ConvertClicked(c)),
            });
        }

        // The contact's image lives entirely in this menu (issue #86 §3, Odyssey Design System ·
        // Contacts): there is no image tile in the card body and no image field in the create/edit
        // dialog, so no upload ever rides on the create POST and there is no partial-success state to
        // recover from — a contact is created first and given its picture from here afterwards.
        //
        // Hidden without contacts.update, matching the server's gate exactly, and hidden on an ARCHIVED
        // contact — archival is a display state, so the image keeps rendering, but it stops being
        // editable like everything else on the record.
        if (_canUpdate && c.Archived is null)
        {
            var noun = AvatarNoun(c);
            items.Add(new OdsMenuItem
            {
                Icon = c.AvatarFileId is null ? "add_photo_alternate" : "photo_camera",
                Label = $"{(c.AvatarFileId is null ? "Add" : "Change")} {noun}",
                OnClick = EventCallback.Factory.Create(this, () => OpenAvatarDialog(c)),
            });

            if (c.AvatarFileId is not null)
            {
                items.Add(new OdsMenuItem
                {
                    Icon = "hide_image",
                    Label = $"Remove {noun}",
                    OnClick = EventCallback.Factory.Create(this, () => RequestAvatarRemoval(c)),
                });
            }
        }

        // Per-row vCard export (issue #338 §7.1) — requires only contacts.read, so it's always
        // available to anyone who can see the page.
        items.Add(new OdsMenuItem { Icon = "download", Label = "Export vCard", OnClick = EventCallback.Factory.Create(this, () => ExportRowAsync(c, includeImages: false)) });

        // Only offered when there is a picture to embed; the plain export stays byte-identical.
        if (c.AvatarFileId is not null)
        {
            items.Add(new OdsMenuItem { Icon = "photo", Label = "Export vCard with picture", OnClick = EventCallback.Factory.Create(this, () => ExportRowAsync(c, includeImages: true)) });
        }

        // Add a contact method from the row menu (DS): expands the row and opens the matching form.
        // contacts.update, not .create — the server writes every child collection under it (#287 M3).
        if (_canUpdate && c.Archived is null)
        {
            items.Add(new OdsMenuItem { Divider = true });
            items.Add(new OdsMenuItem { Icon = "badge", Label = "New alias", OnClick = EventCallback.Factory.Create(this, () => RequestAddContact(c, "alias")) });
            items.Add(new OdsMenuItem { Icon = "add_location_alt", Label = "New address", OnClick = EventCallback.Factory.Create(this, () => RequestAddContact(c, "address")) });
            items.Add(new OdsMenuItem { Icon = "alternate_email", Label = "New email", OnClick = EventCallback.Factory.Create(this, () => RequestAddContact(c, "email")) });
            items.Add(new OdsMenuItem { Icon = "add_call", Label = "New phone number", OnClick = EventCallback.Factory.Create(this, () => RequestAddContact(c, "phone")) });
        }

        if (_canUpdate)
        {
            items.Add(new OdsMenuItem { Divider = true });
            items.Add(new OdsMenuItem
            {
                Icon = c.Archived is not null ? "unarchive" : "archive",
                Label = c.Archived is not null ? "Restore" : "Archive",
                OnClick = EventCallback.Factory.Create(this, () => ToggleArchive(c)),
            });
        }

        items.Add(OdsMenuItem.CopyId(EventCallback.Factory.Create(this, () => CopyId(c.ContactId))));

        if (_canDelete)
        {
            items.Add(new OdsMenuItem { Divider = true });
            items.Add(new OdsMenuItem { Icon = "delete", Label = "Delete", Danger = true, OnClick = EventCallback.Factory.Create(this, () => HandleDelete(c)) });
        }

        return items;
    }

    // The ONE polite live region for the page is OdsLiveAnnouncer, bound to _announce and set today
    // only by list-load outcomes. Alias outcomes — and the two failure paths with neither a dialog to
    // hold open nor a field to focus (a failed delete, and the 404 that closes the dialog) — reach it
    // through this callback.
    //
    // The region is aria-atomic and will NOT re-announce an identical string, so each message carries
    // an invisible zero-width nonce: adding two aliases in succession must produce two announcements.
    private int _announceNonce;

    private void Announce(string message)
    {
        _announceNonce++;
        _announce = message + new string('\u200B', (_announceNonce % 4) + 1);
        StateHasChanged();
    }

    // A pending add-contact request routed to the expanded row's detail panel (DS requestAdd): a fresh
    // nonce each time so re-picking the same kind re-triggers the form. "alias" is the fourth kind;
    // the alias section consumes it and ContactDetailPanel ignores it.
    private (Guid Id, string Kind, Guid Nonce)? _addRequest;

    private void RequestAddContact(ExistingContact c, string kind)
    {
        _openId = c.ContactId;
        _addRequest = (c.ContactId, kind, Guid.NewGuid());
        StateHasChanged();
    }

    private bool _createOpen;
    private Guid _createKey;

    private bool _editOpen;
    private Guid _editKey;
    private ExistingContact? _editTarget;

    private bool _convertOpen;
    private Guid _convertKey;
    private ExistingContact? _convertTarget;

    private void AddClicked()
    {
        if (!_canCreate)
        {
            return;
        }

        _createKey = Guid.NewGuid();
        _createOpen = true;
    }

    // Edit opens the shared contact dialog in edit mode (DS AddContactModal), not an inline
    // row editor. A fresh key each time re-initialises the dialog from the chosen row.
    private void EditClicked(ExistingContact contact)
    {
        if (!_canUpdate)
        {
            return;
        }

        _editTarget = contact;
        _editKey = Guid.NewGuid();
        _editOpen = true;
    }

    private void ConvertClicked(ExistingContact contact)
    {
        if (!_canUpdate)
        {
            return;
        }

        _convertTarget = contact;
        _convertKey = Guid.NewGuid();
        _convertOpen = true;
    }

    private async Task OnConverted(ExistingContact converted)
    {
        await RefreshContactAsync(converted.ContactId);
        _allContacts = (await Contacts.ListAllAsync()).ItemsOrToast(Snackbar, "contacts");
        Announce($"{converted.ResolvedDisplayName} converted to {(converted.Type == ContactType.Person ? "a person" : "an organization")}.");
    }

    private async Task OnEditSaved()
    {
        if (_editTarget is not null)
        {
            await RefreshContactAsync(_editTarget.ContactId);
        }

        _allContacts = (await Contacts.ListAllAsync()).ItemsOrToast(Snackbar, "contacts");
        StateHasChanged();
    }

    // Archive/restore replays the contact through the full PUT contract (it must carry the
    // type-matching details sub-object, §9), flipping only the archival flag.
    private Task ToggleArchive(ExistingContact contact)
    {
        var body = ToNewContact(contact, archived: contact.Archived is null);
        return PutContact(contact, body);
    }

    private static NewContact ToNewContact(ExistingContact c, bool archived) => new()
    {
        Type = c.Type,
        DisplayName = c.DisplayName,
        Notes = c.Notes,
        Archived = archived,
        PersonDetails = c.Type == ContactType.Person ? c.PersonDetails : null,
        OrganizationDetails = c.Type == ContactType.Organization ? c.OrganizationDetails : null,
    };

    private async Task PutContact(ExistingContact contact, NewContact body)
    {
        if (!_canUpdate)
        {
            return;
        }

        if ((await Contacts.UpdateAsync(contact.ContactId, body)).Toast(Snackbar, "Update failed", "Contact updated."))
        {
            await RefreshContactAsync(contact.ContactId);
            _allContacts = (await Contacts.ListAllAsync()).ItemsOrToast(Snackbar, "contacts");
        }

        StateHasChanged();
    }

    // Re-fetch a single contact and replace it in the display list (after inline edit, archive, or
    // a contact mutation from the detail panel) so the row's resolved name, contact counts and
    // UpdatedAt stay current without a full reload.
    private async Task RefreshContactAsync(Guid contactId)
    {
        // Any write that lands here — inline edit, archive, or a contact-method change from the
        // detail panel — can move a name the pickers show, so drop the session cache (issue #372).
        ReferenceData.InvalidateContacts();

        var fresh = (await Contacts.GetAsync(contactId)).OrToast(Snackbar, "Unable to load contact");
        if (fresh is null)
        {
            return;
        }

        var index = _contacts.FindIndex(c => c.ContactId == contactId);
        if (index >= 0)
        {
            _contacts[index] = fresh;
            StateHasChanged();
        }
    }

    /// <summary>The delete confirmation's body (issue #383 §3.9): the contact goes, its address stays.</summary>
    internal static string DeleteMessage(string name) =>
        $"Permanently delete ‘{name}’? This cannot be undone. {Odyssey.Client.Pages.Journal.LocationVisuals.RecordDeleteSentence}";

    private async Task HandleDelete(ExistingContact contact)
    {
        if (!_canDelete)
        {
            return;
        }

        var confirmed = await _confirm.AskAsync("Delete contact", DeleteMessage(contact.ResolvedDisplayName), "Delete");
        if (!confirmed)
        {
            return;
        }

        // On success, a full refresh rather than a local Remove: the delete changes the header counts
        // and the overview breakdowns, which read the unfiltered set. A refusal may instead be a
        // recoverable blocked-link one — see ShowDeleteBlockers.
        var result = await Contacts.DeleteAsync(contact.ContactId);
        if (!ShowDeleteBlockers(contact, result)
            && result.Toast(Snackbar, "Delete failed", "Contact deleted."))
        {
            ReferenceData.InvalidateContacts();
            await RefreshAsync();
        }

        StateHasChanged();
    }

    /// <summary>
    /// Opens the blocked-delete dialog when the refusal was a link one, and reports whether it did.
    ///
    /// <para>
    /// A 409 here means the contact is named as a <c>Beneficiary</c> party on a contract
    /// (issue #157 §5.4). The payload says how many link ROWS block and — only when the caller holds
    /// <c>contracts.read</c> — which records. It is a recoverable state with a supported route out,
    /// so it opens a dialog rather than becoming a toast the user cannot act on.
    /// </para>
    /// </summary>
    /// <remarks>
    /// Keyed on the payload EXTENSION, never on the status alone: a 409 from any other cause is not
    /// this dialog's, and must keep falling through to the ordinary toast.
    /// </remarks>
    private bool ShowDeleteBlockers(ExistingContact contact, ApiClient.ApiResult result)
    {
        if (result.Status != System.Net.HttpStatusCode.Conflict)
        {
            return false;
        }

        if (BlockersOf(result) is not { } blockers)
        {
            return false;
        }

        _blockedContact = contact;
        _blockedContracts = blockers.Contracts;
        _blockedBooks = blockers.Books;
        _blockedBooksUnreadable = blockers.BooksUnreadable;
        _detachRefused = false;
        _blockedKey = Guid.NewGuid();
        _blockedOpen = true;
        return true;
    }

    /// <summary>What blocked a contact delete: the beneficiary rows, and the book credits (issue #571 §3.10.1).</summary>
    internal sealed record DeleteBlockers(
        ContactContractBeneficiaryBlockers Contracts, Odyssey.Dtos.Books.ContactBookCreditBlockers? Books, bool BooksUnreadable)
    {
        /// <summary>A book credit blocks — read, or present but unreadable (the books state, without numbers).</summary>
        public bool BlockedByBooks => Books is not null || BooksUnreadable;
    }

    /// <summary>
    /// The blockers a refused delete carries, or <c>null</c> when it is not a link refusal. Keyed on the payload
    /// EXTENSIONS, never on the status alone: a 409 from any other cause keeps falling through to the ordinary toast.
    /// The server omits a class entirely when it has no rows, so "present" is what decides — a count, not a name list,
    /// since the names are claim-gated. A <c>bookCredits</c> member that is present but unreadable still counts.
    /// </summary>
    internal static DeleteBlockers? BlockersOf(ApiClient.ApiResult result)
    {
        if (result.Status != System.Net.HttpStatusCode.Conflict || result.Problem is not { } problem)
        {
            return null;
        }

        var contracts = problem.Extension<ContactContractBeneficiaryBlockers>("contractBeneficiaries");
        var booksPresent = problem.Extensions?.ContainsKey(BookCreditsKey) == true;
        var books = problem.Extension<Odyssey.Dtos.Books.ContactBookCreditBlockers>(BookCreditsKey);
        if (contracts is not { TotalLinks: > 0 } && !booksPresent)
        {
            return null;
        }

        return new DeleteBlockers(contracts is { TotalLinks: > 0 } ? contracts : new(), books, booksPresent && books is null);
    }

    /// <summary>The contact-delete 409's book-credit member (issue #527).</summary>
    internal const string BookCreditsKey = "bookCredits";

    /// <summary>
    /// The detach path: removes every <c>Beneficiary</c> contract party naming the contact and
    /// deletes it in ONE request and one transaction (issue #157 §5.4). Composed from
    /// <c>contacts.delete</c> plus <c>contracts.update</c>, demanded only when that blocker class is
    /// actually present; a caller missing it gets a 403 rather than a silent downgrade to the
    /// refused delete.
    /// </summary>
    private async Task<DetachedContactLinks?> DetachAndDeleteAsync()
    {
        if (_blockedContact is not { } contact)
        {
            return null;
        }

        var result = await Contacts.DeleteWithDetachAsync(contact.ContactId);
        if (!result.IsSuccess && result.Problem is { } problem && BlockersOf(ApiClient.ApiResult.Failure(result.Status, problem)) is { BlockedByBooks: true } refused)
        {
            // A credit was added in between: the dialog re-renders in its books state, saying nothing was deleted,
            // with focus on Close (the focused Detach button no longer exists, so focus is placed, never lost).
            _blockedBooks = refused.Books;
            _blockedBooksUnreadable = refused.BooksUnreadable;
            _detachRefused = true;
            _blockedKey = Guid.NewGuid();
            StateHasChanged();
            return null;
        }

        if (!result.IsSuccess)
        {
            _ = result.OrToast(Snackbar, "Unable to detach and delete", requireInteraction: true);
            return null;
        }

        ReferenceData.InvalidateContacts();
        // Same reason as the ordinary delete: the total changed, so the pager has to be re-fetched.
        await RefreshAsync();
        StateHasChanged();
        return result.Value;
    }

    // ── Contact image (issue #86) ─────────────────────────────────────────────

    private bool _avatarOpen;
    private bool _avatarRemoveOpen;
    private ExistingContact? _avatarContact;

    /// <summary>
    /// The two contact types share one storage slot and differ only in PRESENTATION: a person's photo
    /// is square-cropped into a circle, an organization's logo is letterboxed on a neutral ground —
    /// logos carry transparency and are rarely square, so cropping one to a circle destroys it.
    /// </summary>
    private static string AvatarNoun(ExistingContact c) =>
        c.Type == ContactType.Organization ? "logo" : "picture";

    private static string AvatarNounTitle(ExistingContact c) =>
        c.Type == ContactType.Organization ? "Logo" : "Profile picture";

    /// <summary>
    /// The record card's image mark, or <c>null</c> when the contact has none — in which case the card
    /// falls back to its type glyph. The URL is built by the typed client, never by hand, and is keyed
    /// on the avatar's file id so a replace re-keys it and revalidation is a guaranteed 304.
    /// </summary>
    private OdsRecordImage? AvatarImage(ExistingContact c) =>
        c.AvatarFileId is { } fileId
            ? new OdsRecordImage(
                Contacts.AvatarUrl(c.ContactId, fileId),
                c.Type == ContactType.Organization ? OdsAvatarFit.Contain : OdsAvatarFit.Cover,
                Round: c.Type != ContactType.Organization)
            : null;

    private void OpenAvatarDialog(ExistingContact c)
    {
        // Expanded first, as in the design system: the row the dialog belongs to stays visible behind
        // it, and the refreshed card is the thing the user looks at when it closes.
        _openId = c.ContactId;
        _avatarContact = c;
        _avatarOpen = true;
    }

    private void RequestAvatarRemoval(ExistingContact c)
    {
        _avatarContact = c;
        _avatarRemoveOpen = true;
    }

    /// <summary>
    /// Re-reads the contact so its new <c>AvatarFileId</c> re-keys the image URL, and drops the session
    /// cache so a second open surface showing the same contact picks the change up without a manual
    /// reload.
    /// </summary>
    private async Task AvatarSavedAsync()
    {
        if (_avatarContact is { } contact)
        {
            await RefreshContactAsync(contact.ContactId);
        }
    }

    /// <summary>
    /// The confirmation's submit. Returns true to let the dialog close; false keeps it open, since a
    /// refusal the user has not seen resolved is not a reason to dismiss the thing that explains it.
    /// </summary>
    private async Task<bool> RemoveAvatarConfirmedAsync()
    {
        if (_avatarContact is not { } contact)
        {
            return false;
        }

        var noun = AvatarNoun(contact);
        var result = await Contacts.DeleteAvatarAsync(contact.ContactId);
        if (!result.Toast(Snackbar, $"Unable to remove the {noun}", $"{AvatarNounTitle(contact)} removed."))
        {
            return false;
        }

        Announce($"{AvatarNounTitle(contact)} removed.");
        await RefreshContactAsync(contact.ContactId);
        return true;
    }

    private Task CopyId(Guid contactId) =>
        Clipboard.CopyAsync(contactId.ToString(), OdsCopied.Id("Contact"));

    // ── vCard export/import (issue #338) ──────────────────────────────────────

    // Per-row export (§7.1) — requires only contacts.read; no cap. _exporting guards a
    // re-entrant double-click firing concurrent downloads (mirrors the Calendar ICS export).
    private async Task ExportRowAsync(ExistingContact c, bool includeImages)
    {
        if (_exporting)
        {
            return;
        }

        _exporting = true;
        try
        {
            var result = await VCardApi.ExportOneAsync(c.ContactId, includeImages);
            if (result.OrToast(Snackbar, "Unable to export the contact") is not { } file)
            {
                return;
            }

            await JS.SaveFileAsync(file.Bytes, file.FileName, "text/vcard");
            Snackbar.Add(includeImages ? $"Exported {file.FileName} with pictures" : $"Exported {file.FileName}", Severity.Success);
        }
        finally
        {
            _exporting = false;
        }
    }

    // Page-level export (§7.2): "all" omits filters; "filtered" sends the same search/type/status
    // query the list view is currently using (minus paging — export is unpaginated server-side).
    // includeImages embeds each contact's picture; the server's output cap makes a cut-short file likely
    // for a large set, and the API client turns that into a failure toast naming the delivered count.
    private async Task ExportAsync(bool filtered, bool includeImages = false)
    {
        if (_exporting)
        {
            return;
        }

        _exporting = true;
        try
        {
            var result = filtered
                ? await VCardApi.ExportManyAsync(_search, _typeFilter, _statusFilter, includeImages)
                : await VCardApi.ExportManyAsync(includeImages: includeImages);
            if (result.OrToast(Snackbar, "Unable to export contacts") is not { } file)
            {
                return;
            }

            await JS.SaveFileAsync(file.Bytes, file.FileName, "text/vcard");
            Snackbar.Add(includeImages ? $"Exported {file.FileName} with pictures" : $"Exported {file.FileName}", Severity.Success);
        }
        finally
        {
            _exporting = false;
        }
    }

    private void OpenImportDialog()
    {
        if (!_canImport)
        {
            return;
        }

        _importOpen = true;
    }

    // After an import that created/updated rows, do a full refresh (mirrors RefreshAsync) so both
    // the list and the overview counts reflect the new/changed contacts.
    private Task OnImportedAsync() => RefreshAsync();

    public void Dispose() => _listLoader.Dispose();
}
