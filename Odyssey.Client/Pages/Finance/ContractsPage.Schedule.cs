using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>Scheduled transactions (issue #777): reading a record's schedule, the two dialogs, and waiting for the worker.</summary>
public partial class ContractsPage
{
    [Inject] private TimeProvider Time { get; set; } = default!;
    [Inject] private IJSRuntime Js { get; set; } = default!;

    private bool _canCreateTransactions;
    private bool _canReadExchangeRates;

    private OdsLiveAnnouncer _announcer = default!;
    private ContractScheduleWatcher _schedules = default!;

    /// <summary>The API asks for both claims, so a holder of one of them reads the section and nothing more.</summary>
    private bool CanSchedule => _canUpdate && _canCreateTransactions;

    private DateOnly TodayUtc => DateOnly.FromDateTime(Time.GetUtcNow().UtcDateTime);

    private ExistingAccount? ScheduleAccount(Guid contractId) =>
        _schedules.View(contractId)?.Schedule?.Account is { } account
            ? _accounts.FirstOrDefault(a => a.AccountId == account.AccountId)
            : null;

    private static string MenuId(Guid contractId) => $"con-{contractId}-menu";

    /// <summary>Where a schedule dialog's focus goes on close: what opened it, then the section's heading.</summary>
    private static string ScheduleReturnFocus(string openerId, Guid contractId) =>
        $"{openerId} {ContractScheduleSection.HeadingIdFor(contractId)}";

    private void CreateScheduleWatcher() => _schedules = new ContractScheduleWatcher(
        Contracts,
        Time,
        contractId => _contracts.FirstOrDefault(c => c.ContractId == contractId)?.Status ?? ContractStatus.Active,
        () => InvokeAsync(StateHasChanged),
        // With the contract's name: several of them may have spoken by the time this is heard.
        (contractId, text) => InvokeAsync(() => _announcer.Announce(
            $"{_contracts.FirstOrDefault(c => c.ContractId == contractId)?.Name}. {text}")));

    /// <summary>
    /// Makes this the open record and reads its schedule, beside the detail and not before it: a record never waits for
    /// its schedule. Every way of opening a record comes through here.
    /// </summary>
    private void OpenRecord(Guid contractId)
    {
        if (IsExpanded(contractId))
        {
            return;
        }

        _schedules.StopWaiting();
        _expandedId = contractId;
        _ = _schedules.LoadAsync(contractId);
    }

    /// <summary><i>Try again</i> and <i>Refresh</i>. The button goes away, so focus moves to the heading first.</summary>
    private async Task RetryScheduleAsync(Guid contractId)
    {
        await Js.InvokeVoidAsync("odsFocusById", ContractScheduleSection.HeadingIdFor(contractId));
        await _schedules.RetryAsync(contractId);
    }

    // ── Dialogs ─────────────────────────────────────────────────────────────────
    private ContractListItem? _scheduleContract;
    private Guid _scheduleKey;
    private bool _scheduleOpen;
    private string? _scheduleReturnFocus;

    private ContractListItem? _againContract;
    private Guid _againKey;
    private bool _againOpen;

    private async Task OpenScheduleDialog(ContractListItem c, string openerId)
    {
        if (!CanSchedule)
        {
            return;
        }

        await ExpandAsync(c);
        _scheduleContract = c;
        _scheduleKey = Guid.NewGuid();
        _scheduleReturnFocus = ScheduleReturnFocus(openerId, c.ContractId);
        _scheduleOpen = true;
        StateHasChanged();
    }

    private async Task OpenAgainDialog(ContractListItem c)
    {
        if (!CanSchedule)
        {
            return;
        }

        await ExpandAsync(c);
        _againContract = c;
        _againKey = Guid.NewGuid();
        _againOpen = true;
        StateHasChanged();
    }

    // The record is opened first: the save reports into its section.
    private Task ExpandAsync(ContractListItem c) => IsExpanded(c.ContractId) ? Task.CompletedTask : ToggleExpand(c.ContractId);

    private async Task OnContractGone()
    {
        await LoadContracts();
        await LoadSummary();
    }

    // ── Delete ──────────────────────────────────────────────────────────────────
    private ContractListItem? _deleteContract;
    private Guid _deleteKey;
    private bool _deleteOpen;

    private void ConfirmDelete(ContractListItem c)
    {
        if (!_canDelete)
        {
            return;
        }

        _deleteContract = c;
        _deleteKey = Guid.NewGuid();
        _deleteOpen = true;
    }

    private async Task<bool> DeleteAsync(ContractListItem c)
    {
        if (!(await Contracts.DeleteAsync(c.ContractId)).Toast(Snackbar, "Delete failed", "Contract deleted.", requireInteraction: true))
        {
            return false;
        }

        if (_expandedId == c.ContractId)
        {
            _expandedId = null;
            _schedules.StopWaiting();
        }

        if (_editContract?.ContractId == c.ContractId)
        {
            _editContract = null;
            _editContractOpen = false;
        }

        _contracts.Remove(c);
        _details.Remove(c.ContractId);
        _schedules.Forget(c.ContractId);
        await LoadSummary();
        StateHasChanged();
        return true;
    }
}
