using Odyssey.Client.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.Client.Services;
using Odyssey.ApiClient;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>
/// The contract's event log (issue #138) — the section's data, paging and writes.
/// </summary>
/// <remarks>
/// <para>
/// <b>Paged on the server, not sliced in memory.</b> The endpoint exists precisely because an event
/// log grows without bound, so the pager's window becomes the query's <c>offset</c>/<c>limit</c> and
/// each page is a fresh read. Loading the whole log to page it locally would give back exactly the
/// cost the separate endpoint was created to avoid.
/// </para>
/// <para>
/// <b>No client copy of any server rule.</b> The 256/1024 lengths and the future bound belong to the
/// dialog, which mirrors the server's validation so a user meets a refusal before the round trip; the
/// server still decides. Nothing here holds a cap.
/// </para>
/// <para>
/// <b>The section takes no <c>Archived</c> parameter</b> — and neither does any other section of a
/// contract record now. An archived contract accepts every write the API accepts on a live one, so
/// there is no refusal to explain and no affordance to withdraw; adding the parameter "for symmetry"
/// would invite a guard that contradicts the API.
/// </para>
/// </remarks>
public partial class ContractEventsSection : IAsyncDisposable
{
    private OdsConfirm _confirm = default!;

    /// <summary>
    /// Rows per page. Matches the design system's <c>pageSize</c> default; the endpoint's own default
    /// is not relied on, because the pager has to ask for a window it can then describe.
    /// </summary>
    public const int PageSize = 25;

    /// <summary>
    /// The DOM id of the section heading, and the focus destination for a delete. It is an id rather
    /// than an <c>@ref</c> because the heading belongs to <c>OdsSectionDivider</c>, which only becomes
    /// focusable when it is given one.
    /// </summary>
    private const string HeadingId = "con-events-heading";

    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    private IJSObjectReference? _focusJs;

    [Parameter, EditorRequired] public ExistingContract Contract { get; set; } = default!;

    /// <summary>Gates every write affordance (<c>contracts.update</c>).</summary>
    [Parameter] public bool CanUpdate { get; set; }

    /// <summary>
    /// A sentence for the <b>page's</b> single live region, raised after a delete. The section mounts
    /// no announcer of its own: <c>OdsLiveAnnouncer</c> is mounted once per page in this codebase
    /// (<c>ContractsPage</c>'s), and two live regions on one page race each other.
    /// </summary>
    [Parameter] public EventCallback<string> OnAnnounce { get; set; }

    /// <summary>
    /// An outstanding "New event" request from the record's row action menu — a token that changes
    /// per ask. The section carries no action slot of its own, so the request arrives as DATA rather
    /// than through an <c>@ref</c> the host would have to time correctly; a token only ever reaches
    /// the section of the contract that asked. Same arrangement <see cref="ContractTermsSection"/>
    /// uses, and for the same reason.
    /// </summary>
    [Parameter] public Guid? NewEventRequestToken { get; set; }

    private List<ExistingContractEvent> _events = [];
    private int _total;
    private int _page = 1;

    /// <summary>When the event just before this page occurred — see <see cref="OwnedEventTrack.Build"/>.</summary>
    private DateTime? _newerOccurredAt;
    private bool _isLoading;
    // Latest-request-wins for the list fetch (issue #249): a superseded response touches nothing.
    private readonly ListLoader _listLoader = new();

    private Guid _dialogKey = Guid.Empty;
    private bool _dialogOpen;
    private ExistingContractEvent? _editingEvent;

    /// <summary>Today in UTC, captured once per render so the cap and a year marker cannot disagree.</summary>
    private DateTime Today => DateTime.UtcNow.Date;

    private bool IsFirstPage => _page == 1;

    /// <summary>
    /// Whether this page holds the OLDEST end of the log. It decides whether the rail's line stops
    /// hard at the foot or fades: a paged middle genuinely continues, and a hard stop would say
    /// otherwise.
    /// </summary>
    private bool IsLastPage => _page * PageSize >= _total;

    private string Meta => _isLoading
        ? "loading…"
        : _total == 0
            ? "0 entries"
            : $"{_total} {(_total == 1 ? "entry" : "entries")} · newest first";

    /// <summary>The last request token acted on, so one ask opens exactly one dialog.</summary>
    private Guid? _handledNewEventToken;

    /// <summary>
    /// Which contract the log currently in <see cref="_events"/> belongs to. The host list renders its
    /// rows WITHOUT an <c>@key</c> (see <c>OdsInfiniteList</c>), so re-sorting or re-filtering while a
    /// card is expanded can re-point this instance at a different record without re-initialising it —
    /// and a log showing another contract's history under this one's header is the kind of wrong that
    /// reads as correct. Tracking the id is what turns that into a reload.
    /// </summary>
    private Guid _loadedContractId;

    protected override async Task OnParametersSetAsync()
    {
        if (Interactivity.IsInteractive && _loadedContractId != Contract.ContractId)
        {
            _loadedContractId = Contract.ContractId;
            // A different record means a different log, so nothing about the old one carries over —
            // including which page of it was being read.
            _page = 1;
            await LoadAsync();
        }

        if (NewEventRequestToken is not { } token || token == _handledNewEventToken)
        {
            return;
        }

        _handledNewEventToken = token;
        OpenNew();
    }

    /// <summary>
    /// Opens the create dialog. Public for the same reason <see cref="ReloadAsync"/> is: the section
    /// carries no action slot, so the host — which owns the record — drives it.
    /// </summary>
    public void OpenNew()
    {
        _editingEvent = null;
        _dialogKey = Guid.NewGuid();
        _dialogOpen = true;
    }

    /// <summary>Re-reads the current page. Public so the host can refresh after a change it made.</summary>
    public Task ReloadAsync()
    {
        _loadedContractId = Contract.ContractId;
        return LoadAsync();
    }

    private async Task LoadAsync()
    {
        _isLoading = true;
        StateHasChanged();

        // Paging and a host-driven reload (a different owner, or a write) each start a read; only the
        // newest may land, or a slow earlier page overwrites the one the pager now names.
        var response = await _listLoader.RunAsync(async ct =>
        {
            Task<ApiResult<PagedResult<ExistingContractEvent>>> Read(int page, int pageSize) =>
                Contracts.ListEventsAsync(Contract.ContractId, page: page, pageSize: pageSize, ct: ct);

            var events = Read(_page, PageSize);
            var newer = OwnedEventTrack.ReadNewerThanPageAsync(_page, PageSize, Read, ev => ev.OccurredAt);
            return (Events: await events, NewerOccurredAt: await newer);
        });
        if (response.IsSuperseded)
        {
            return;
        }

        _newerOccurredAt = response.Value.NewerOccurredAt;
        var page = response.Value.Events.PagedOrToast(Snackbar, "events");

        _events = [.. page.Items];
        _total = page.TotalCount;

        // A delete can empty the last page. Stepping back rather than leaving an empty rail under a
        // pager that still offers the page is what keeps the two consistent. The retry is bounded by
        // requiring the new page to be STRICTLY EARLIER than the one that came back empty — without
        // that, a total and a window that disagree (a concurrent write between the count and the
        // read) would re-request the same page forever.
        var lastPage = Math.Max(1, (_total + PageSize - 1) / PageSize);
        if (_events.Count == 0 && _total > 0 && lastPage < _page)
        {
            _page = lastPage;
            await LoadAsync();
            return;
        }

        _isLoading = false;
        StateHasChanged();
    }

    private async Task GoToPageAsync(int page)
    {
        if (page == _page)
        {
            return;
        }

        _page = page;
        await LoadAsync();
    }

    private void OpenEdit(ExistingContractEvent ev)
    {
        _editingEvent = ev;
        _dialogKey = Guid.NewGuid();
        _dialogOpen = true;
    }

    private async Task DeleteAsync(ExistingContractEvent ev)
    {
        // Named by what the user called it, so a log with several entries says which one is going.
        var confirmed = await _confirm.AskAsync("Delete event?", $"Remove “{ev.Title}” from this contract's log? This can’t be undone.", "Delete");

        if (!confirmed)
        {
            return;
        }

        var ok = (await Contracts.DeleteEventAsync(Contract.ContractId, ev.ContractEventId))
            .Toast(Snackbar, "Unable to delete event", "Event deleted.");

        if (!ok)
        {
            return;
        }

        await LoadAsync();

        // Focus and the announcement are part of the delete, not a nicety after it: the row that held
        // focus is gone, and a keyboard user who is not moved lands nowhere.
        await FocusHeadingAsync();
        await AnnounceCountAsync();
    }

    /// <summary>
    /// Moves focus to the section heading. Deferred past a macrotask inside the module — the row's ⋯
    /// menu restores focus to its own invoker as it closes, and a synchronous focus here is silently
    /// overwritten by it.
    /// </summary>
    private async Task FocusHeadingAsync()
    {
        try
        {
            _focusJs ??= await JS.InvokeAsync<IJSObjectReference>("import", "./js/section-focus.js");
            await _focusJs.InvokeVoidAsync("focusHeading", HeadingId);
        }
        catch (Exception exception) when (exception is JSException or InvalidOperationException)
        {
            // Focus is an enhancement on an operation that already succeeded, so a failed import or a
            // host that cannot take an interop call must never surface as a failed delete. Deliberately
            // NOT guarded by an IRenderInteractivity.IsInteractive early return: this path runs only from a
            // user's click, which is always interactive, and the guard would make the call unassertable
            // on the tier that tests it.
        }
    }

    /// <summary>
    /// Releases the imported focus module. The house pattern for every component that imports one
    /// (<c>TileRemovalFocus</c>, <c>OdsInfiniteList</c>, <c>OdsImageCropDialog</c> and the rest): a
    /// section is torn down every time a contract row collapses, so without this each collapse and
    /// re-expand leaks a module registration.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        _listLoader.Dispose();
        if (_focusJs is not null)
        {
            try
            { await _focusJs.DisposeAsync(); }
            catch (Exception) { /* JS already gone on teardown */ }
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// The sentence a delete raises to the page's announcer. Public and pure, so the copy — including
    /// the "0 entries" case a naive guard drops — is assertable without a dialog provider.
    /// </summary>
    public static string DeletionAnnouncement(int remaining) =>
        OwnedEventTrack.DeletionAnnouncement(remaining);

    private Task AnnounceCountAsync() =>
        OnAnnounce.HasDelegate
            ? OnAnnounce.InvokeAsync(DeletionAnnouncement(_total))
            : Task.CompletedTask;

    private Task OnEventChangedAsync() => LoadAsync();

    private static bool IsKnownAuthor(ExistingContractEvent ev) => OwnedEventTrack.IsKnownAuthor(ev.CreatedBy);

    private static string AuthorLabel(ExistingContractEvent ev) => OwnedEventTrack.AuthorLabel(ev.CreatedBy);

    /// <summary>The rail's entries — <see cref="OwnedEventTrack.Build"/>, anchored to when the record was added.</summary>
    private IReadOnlyList<EventTrackEntry<ExistingContractEvent>> Track =>
        OwnedEventTrack.Build(_events, ev => ev.OccurredAt, Today, Contract.CreatedAtUtc, IsFirstPage, IsLastPage, _newerOccurredAt);

    private static string FormatDate(DateTime value) => OwnedEventTrack.FormatDate(value);

    private static string FormatDateTime(DateTime value) => OwnedEventTrack.FormatDateTime(value);
}
