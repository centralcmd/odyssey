using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.Client.Authorization;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

public partial class TransactionListView
{
    /// <summary>The rows to page through — the host owns the query that produced them.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<ExistingTransaction> Rows { get; set; } = [];

    /// <summary>Drop the Account column, for a surface whose rows all belong to one account.</summary>
    [Parameter] public bool HideAccount { get; set; }

    /// <summary>
    /// Re-run the host's query. Raised after any write this view applies — a status change, a delete,
    /// or a save from the edit dialog — because the host's rows are now stale and only it can refetch.
    /// </summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    /// <summary>
    /// <see cref="Rows"/> is one server page rather than the whole set: the table sorts through
    /// <see cref="SortChanged"/> and the footer pager counts <see cref="TotalCount"/>. Off, the view
    /// pages its rows client-side, as every other host does.
    /// </summary>
    [Parameter] public bool ServerPaged { get; set; }

    /// <summary>Server-paged only: the current sort, echoed by the table header.</summary>
    [Parameter] public OdsTableSort? Sort { get; set; }

    [Parameter] public EventCallback<OdsTableSort> SortChanged { get; set; }

    /// <summary>Server-paged only: 1-based page.</summary>
    [Parameter] public int Page { get; set; } = 1;

    [Parameter] public EventCallback<int> PageChanged { get; set; }

    /// <summary>Server-paged only: rows per page (<see cref="OdsPageSizes.All"/> = every row).</summary>
    [Parameter] public int PageSize { get; set; } = OdsPageSizes.Default[0];

    [Parameter] public EventCallback<int> PageSizeChanged { get; set; }

    /// <summary>Server-paged only: every matching row, not just this page.</summary>
    [Parameter] public int TotalCount { get; set; }

    /// <summary>The host is re-reading its rows; they stay, with any dialog opened from them, and dim.</summary>
    [Parameter] public bool Loading { get; set; }

    /// <summary>Class of the frame around the table, absent while there is no table to frame.</summary>
    [Parameter] public string? FrameClass { get; set; }

    /// <summary>
    /// Shown in place of the table when there are no rows. A host passes it rather than unmounting this view, which
    /// would take the dialog that just resolved the last row down with it.
    /// </summary>
    [Parameter] public RenderFragment? EmptyContent { get; set; }

    private readonly string ListId = $"txn-list-{Guid.NewGuid():N}";

    private bool _canUpdate;
    private bool _canDelete;
    private bool _canDownloadFiles;
    private bool _canUploadFiles;
    private bool _canDeleteFiles;

    private TransactionEditHost _editHost = default!;

    [Inject] private IJSRuntime Js { get; set; } = default!;

    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    protected override async Task OnInitializedAsync()
    {
        if (!Interactivity.IsInteractive)
        {
            return;
        }

        var user = await AuthenticationStateProvider.GetUserAsync();
        _canUpdate = user.HasPermission(PermissionClaims.TransactionsUpdate);
        _canDelete = user.HasPermission(PermissionClaims.TransactionsDelete);
        _canDownloadFiles = user.HasPermission(PermissionClaims.FilesRead);
        _canUploadFiles = user.HasPermission(PermissionClaims.FilesCreate);
        _canDeleteFiles = user.HasPermission(PermissionClaims.FilesDelete);
    }

    private IReadOnlyList<OdsMenuItem> BuildActions(ExistingTransaction t, OdsRecordActionContext ctx) =>
        TransactionRowMenu.Build(this, t, ctx, _canUpdate, _canDelete,
            row => EditAsync(row, ctx.MenuTriggerId), SetStatusAsync, row => SettleAsync(row, ctx.MenuTriggerId), CopyIdAsync,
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

    private Task EditAsync(ExistingTransaction t, string menuTriggerId) =>
        _canUpdate ? _editHost.EditAsync(t, menuTriggerId) : Task.CompletedTask;

    private Task SettleAsync(ExistingTransaction t, string menuTriggerId) =>
        _canUpdate ? _editHost.SettleAsync(t, menuTriggerId) : Task.CompletedTask;

    private async Task SetStatusAsync(ExistingTransaction t, TransactionStatus status)
    {
        if (!_canUpdate || t.Status == status)
        {
            return;
        }

        if ((await Transactions.UpdateAsync(t.TransactionId, TransactionRowMenu.StatusPatch(t, status)))
            .Toast(Snackbar, "Update failed", "Transaction updated.", requireInteraction: true))
        {
            await ChangedAsync();
        }
    }

    private async Task HandleDeleteAsync(object key)
    {
        if (!_canDelete)
        {
            return;
        }

        var transaction = Rows.FirstOrDefault(t => t.TransactionId.Equals(key));
        if (transaction is null)
        {
            return;
        }

        // Reloaded after a failure too: a refused delete (409) means the row changed under it.
        (await Transactions.DeleteAsync(transaction.TransactionId))
            .Toast(Snackbar, "Delete failed", TransactionStatusVisuals.DeletedMessage(transaction), requireInteraction: true);
        await ChangedAsync();
        await Js.InvokeVoidAsync("odsFocusIfNowhere", ListId);
    }

    private Task CopyIdAsync(Guid transactionId) =>
        Clipboard.CopyAsync(transactionId.ToString(), OdsCopied.Id("Transaction"));

    private async Task ChangedAsync()
    {
        await OnChanged.InvokeAsync();
        StateHasChanged();
    }
}
