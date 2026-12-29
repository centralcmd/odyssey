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
/// A property's event log (issue #209) — the section's data, paging and writes. The
/// <see cref="ContractEventsSection"/> arrangement, owner-swapped.
/// </summary>
/// <remarks>
/// <para>
/// <b>Paged on the server, not sliced in memory.</b> The pager's window is the query's
/// <c>offset</c>/<c>limit</c>, and each page is a fresh read.
/// </para>
/// <para>
/// <b>An archived property stays writable here.</b> The API accepts every event write on an archived
/// property, so the section takes no <c>Archived</c> parameter and withdraws nothing.
/// </para>
/// </remarks>
public partial class PropertyEventsSection : IAsyncDisposable
{
    private OdsConfirm _confirm = default!;

    /// <summary>Rows per page — the design system's <c>pageSize</c> default.</summary>
    public const int PageSize = 25;

    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    private IJSObjectReference? _focusJs;

    [Parameter, EditorRequired] public ExistingProperty Property { get; set; } = default!;

    /// <summary>Gates every write affordance (<c>properties.update</c>).</summary>
    [Parameter] public bool CanUpdate { get; set; }

    /// <summary>A sentence for the page's single live region, raised after a delete.</summary>
    [Parameter] public EventCallback<string> OnAnnounce { get; set; }

    /// <summary>
    /// Raised after any write, so the host can refresh the record's <c>EventCount</c> — the collapsed
    /// card shows it.
    /// </summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    /// <summary>
    /// An outstanding "New event" request from the record's ⋯ menu — a token that changes per ask, the
    /// <see cref="PropertyEstimatesSection.NewEstimateRequestToken"/> arrangement.
    /// </summary>
    [Parameter] public Guid? NewEventRequestToken { get; set; }

    private List<ExistingPropertyEvent> _events = [];
    private int _total;
    private int _page = 1;

    /// <summary>When the event just before this page occurred — see <see cref="OwnedEventTrack.Build"/>.</summary>
    private DateTime? _newerOccurredAt;
    private bool _isLoading;
    // Latest-request-wins for the list fetch (issue #249): a superseded response touches nothing.
    private readonly ListLoader _listLoader = new();

    private Guid _dialogKey = Guid.Empty;
    private bool _dialogOpen;
    private ExistingPropertyEvent? _editingEvent;

    private Guid? _handledNewEventToken;

    /// <summary>
    /// Which property the loaded log belongs to. The host list renders rows without an <c>@key</c>, so
    /// a re-sort can re-point this instance at another record; tracking the id turns that into a reload.
    /// </summary>
    private Guid _loadedPropertyId;

    /// <summary>
    /// The record's <c>UpdatedAt</c> when the log was read. A property write — an archive, a restore, a
    /// date set or cleared — is exactly when the server may have recorded a system row, and the host
    /// hands a re-read record down afterwards; a moved stamp is what re-reads the log. An event write
    /// does not touch the property, so it never costs a second read.
    /// </summary>
    private DateTime _loadedUpdatedAt;

    /// <summary>Per record, so two open logs could never share a focus target.</summary>
    private string HeadingId => $"prop-events-heading-{Property.PropertyId}";

    private DateTime Today => DateTime.UtcNow.Date;

    private bool IsFirstPage => _page == 1;

    private bool IsLastPage => _page * PageSize >= _total;

    private string Meta => _isLoading
        ? "loading…"
        : _total == 0
            ? "0 entries"
            : $"{_total} {(_total == 1 ? "entry" : "entries")} · newest first";

    private string Examples => Property.Type == PropertyType.Vehicle
        ? "a service, a tyre change, the periodic inspection"
        : "a repair, a renovation, a tenancy";

    protected override async Task OnParametersSetAsync()
    {
        if (Interactivity.IsInteractive
            && (_loadedPropertyId != Property.PropertyId || _loadedUpdatedAt != Property.UpdatedAt))
        {
            // A different record means a different log, read from its first page; the same record
            // re-read after a property write keeps the reader's page.
            if (_loadedPropertyId != Property.PropertyId)
            {
                _page = 1;
            }

            _loadedPropertyId = Property.PropertyId;
            _loadedUpdatedAt = Property.UpdatedAt;
            await LoadAsync();
        }

        if (NewEventRequestToken is not { } token || token == _handledNewEventToken)
        {
            return;
        }

        _handledNewEventToken = token;
        OpenNew();
    }

    /// <summary>Opens the create dialog. Public so the host, which owns the record's menu, can drive it.</summary>
    public void OpenNew()
    {
        _editingEvent = null;
        _dialogKey = Guid.NewGuid();
        _dialogOpen = true;
    }

    /// <summary>Re-reads the current page. Public so a host can force a refresh.</summary>
    public Task ReloadAsync()
    {
        _loadedPropertyId = Property.PropertyId;
        _loadedUpdatedAt = Property.UpdatedAt;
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
            Task<ApiResult<PagedResult<ExistingPropertyEvent>>> Read(int page, int pageSize) =>
                Properties.ListEventsAsync(Property.PropertyId, page: page, pageSize: pageSize, ct: ct);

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

        // A delete can empty the last page; step back, but only to a STRICTLY earlier page so a
        // count and window that disagree cannot loop.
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

    private void OpenEdit(ExistingPropertyEvent ev)
    {
        _editingEvent = ev;
        _dialogKey = Guid.NewGuid();
        _dialogOpen = true;
    }

    private async Task DeleteAsync(ExistingPropertyEvent ev)
    {
        var confirmed = await _confirm.AskAsync("Delete event?", $"Remove “{ev.Title}” from this property's log? This can’t be undone.", "Delete");

        if (!confirmed)
        {
            return;
        }

        var ok = (await Properties.DeleteEventAsync(Property.PropertyId, ev.PropertyEventId))
            .Toast(Snackbar, "Unable to delete event", "Event deleted.");

        if (!ok)
        {
            return;
        }

        await LoadAsync();

        // The focused row is gone: move focus to the heading and say what happened.
        await FocusHeadingAsync();
        await AnnounceCountAsync();
        await NotifyChangedAsync();
    }

    /// <summary>
    /// Moves focus to the section heading, deferred inside the module past the row menu's own focus
    /// restore.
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
            // Focus is an enhancement on a delete that already succeeded.
        }
    }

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

    /// <summary>The sentence a delete raises to the page's announcer.</summary>
    public static string DeletionAnnouncement(int remaining) =>
        OwnedEventTrack.DeletionAnnouncement(remaining);

    private Task AnnounceCountAsync() =>
        OnAnnounce.HasDelegate ? OnAnnounce.InvokeAsync(DeletionAnnouncement(_total)) : Task.CompletedTask;

    private Task NotifyChangedAsync() =>
        OnChanged.HasDelegate ? OnChanged.InvokeAsync() : Task.CompletedTask;

    private async Task OnEventChangedAsync()
    {
        await LoadAsync();
        await NotifyChangedAsync();
    }

    private static bool IsKnownAuthor(ExistingPropertyEvent ev) => OwnedEventTrack.IsKnownAuthor(ev.CreatedBy);

    private static string AuthorLabel(ExistingPropertyEvent ev) => OwnedEventTrack.AuthorLabel(ev.CreatedBy);

    /// <summary>The rail's entries — <see cref="OwnedEventTrack.Build"/>, anchored to when the record was added.</summary>
    private IReadOnlyList<EventTrackEntry<ExistingPropertyEvent>> Track =>
        OwnedEventTrack.Build(_events, ev => ev.OccurredAt, Today, Property.CreatedAt, IsFirstPage, IsLastPage, _newerOccurredAt);

    private static string FormatDate(DateTime value) => OwnedEventTrack.FormatDate(value);

    private static string FormatDateTime(DateTime value) => OwnedEventTrack.FormatDateTime(value);
}
