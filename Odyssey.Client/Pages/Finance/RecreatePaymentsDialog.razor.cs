using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

public partial class RecreatePaymentsDialog
{
    [Parameter, EditorRequired] public Guid ContractId { get; set; }

    [Parameter, EditorRequired] public string ContractName { get; set; } = string.Empty;

    [Parameter] public bool Open { get; set; }
    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    [Parameter] public string? ReturnFocusToId { get; set; }

    /// <summary>Raised with the schedule as saved, before the dialog closes.</summary>
    [Parameter] public EventCallback<ExistingContractTransactionSchedule> OnApplied { get; set; }

    /// <summary>Raised when the contract turned out to be gone, after the dialog has closed.</summary>
    [Parameter] public EventCallback OnContractGone { get; set; }

    private readonly string _prefix = $"con-again-{Guid.NewGuid():N}";
    private string BodyId => $"{_prefix}-body";
    private string DateId => $"{_prefix}-date";
    private string WarningId => $"{_prefix}-warning";

    private bool _loading = true;
    private ExistingContractTransactionSchedule? _saved;
    private DateTime? _date;
    private string? _error;
    private string? _conflict;

    // The UTC day, as the server judges it: never the browser's local date.
    private DateTime Today => Time.GetUtcNow().UtcDateTime.Date;

    // The API accepts "generated through" itself, but nothing is due after it, so that save would do nothing.
    private DateTime? LastDay => _saved?.GeneratedThrough?.AddDays(-1).ToDateTime(TimeOnly.MinValue);

    // A status region that arrives with its text is often not read (WCAG 4.1.3), so the text follows a moment later.
    private bool _regionReady;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            await Task.Delay(100);
            _regionReady = true;
            if (_loading)
            {
                StateHasChanged();
            }
        }
    }

    protected override Task OnInitializedAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        _loading = true;
        StateHasChanged();
        var read = await Contracts.GetTransactionScheduleAsync(ContractId);
        if (read.Status == HttpStatusCode.NotFound)
        {
            await CloseGoneAsync();
            return;
        }

        _saved = read.IsSuccess ? read.Value : null;
        _loading = false;
        StateHasChanged();
        await Js.InvokeVoidAsync("odsFocusFirstIn", BodyId, true, 2);
    }

    private void PickDate(DateTime? date)
    {
        _date = date;
        _error = null;
    }

    private async Task<bool> SaveAsync()
    {
        _error = _date is not { } date ? "Pick the date to start after."
            : date.Date < Today ? "Pick today or a later date."
            : LastDay is { } last && date.Date > last ? $"Pick a date before {OdsDates.Long(_saved!.GeneratedThrough!.Value)}."
            : null;
        if (_error is not null)
        {
            await FocusDateAsync();
            return false;
        }

        var opened = _saved!;
        var after = DateOnly.FromDateTime(_date!.Value);
        var result = await SendAsync(after, opened.Version);
        if (result.Status == HttpStatusCode.Conflict)
        {
            var latest = await Contracts.GetTransactionScheduleAsync(ContractId);
            if (latest is { IsSuccess: true, Value: { } current }
                && ContractScheduleText.SameChoices(opened, current)
                && current.GeneratedThrough >= opened.GeneratedThrough)
            {
                result = await SendAsync(after, current.Version);
                if (result.Status == HttpStatusCode.Conflict)
                {
                    latest = await Contracts.GetTransactionScheduleAsync(ContractId);
                }
            }

            if (result.Status == HttpStatusCode.Conflict)
            {
                if (latest is { IsSuccess: true, Value: { } now })
                {
                    _saved = now;
                    _conflict = ContractScheduleText.Conflict(now, withGeneratedThrough: true);
                }
                else
                {
                    latest.Toast(Snackbar, "Unable to create payments again", requireInteraction: true);
                }

                StateHasChanged();
                return false;
            }
        }

        if (result.Status == HttpStatusCode.NotFound)
        {
            await CloseGoneAsync();
            return false;
        }

        if (!result.ToastOrFields(Snackbar, "Unable to create payments again", Assign,
                $"Payments after {OdsDates.Long(after)} will be created again.", requireInteraction: true))
        {
            await FocusDateAsync();
            return false;
        }

        await OnApplied.InvokeAsync(result.Value!);
        return true;
    }

    private Task<ApiResult<ExistingContractTransactionSchedule>> SendAsync(DateOnly after, Guid? version) =>
        Contracts.UpdateGeneratedThroughAsync(ContractId, new UpdateGeneratedThrough { GeneratedThrough = after, Version = version });

    private bool Assign(string field, string message)
    {
        if (!string.Equals(field, nameof(UpdateGeneratedThrough.GeneratedThrough), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _error = message;
        return true;
    }

    private async Task FocusDateAsync()
    {
        StateHasChanged();
        if (_error is not null)
        {
            await Js.InvokeVoidAsync("odsFocusById", DateId);
        }
    }

    private async Task CloseGoneAsync()
    {
        Snackbar.AddPersistentError("This contract no longer exists.");
        await OpenChanged.InvokeAsync(false);
        await OnContractGone.InvokeAsync();
    }
}
