using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

public partial class ContractScheduleDialog
{
    [Parameter, EditorRequired] public Guid ContractId { get; set; }

    [Parameter] public bool Open { get; set; }
    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    [Parameter] public string? ReturnFocusToId { get; set; }

    /// <summary><c>accounts.read</c>. Without it no account can be chosen, so only turning the schedule off is possible.</summary>
    [Parameter] public bool CanReadAccounts { get; set; }

    /// <summary>Raised with the schedule as saved, before the dialog closes.</summary>
    [Parameter] public EventCallback<ExistingContractTransactionSchedule> OnApplied { get; set; }

    /// <summary>Raised when the contract turned out to be gone, after the dialog has closed.</summary>
    [Parameter] public EventCallback OnContractGone { get; set; }

    private readonly string _prefix = $"con-sch-{Guid.NewGuid():N}";
    private string BodyId => $"{_prefix}-body";
    private string EffectId => $"{_prefix}-effect";
    private string AccountId => $"{_prefix}-account";
    private string AheadId => $"{_prefix}-ahead";

    private static string AheadHelp =>
        $"From {ContractScheduleRules.MinAheadDays} to {ContractScheduleRules.MaxAheadDays} days, for every term with a regular payment. Use 365 for a year.";

    private static string AheadMessage =>
        $"Enter a whole number of days from {ContractScheduleRules.MinAheadDays} to {ContractScheduleRules.MaxAheadDays}.";

    private bool _loading = true;

    /// <summary>What is stored as far as this dialog knows: a save sends its version, and a conflict replaces it.</summary>
    private ExistingContractTransactionSchedule? _saved;

    private IReadOnlyList<ExistingAccount> _offered = [];
    private HashSet<string> _archivedCurrencies = [];

    private bool _enabled;
    private ExistingAccount? _account;
    private decimal? _ahead;
    private string? _accountError;
    private string? _aheadError;
    private string? _conflict;

    private Guid? ChosenAccountId => CanReadAccounts ? _account?.AccountId : _saved?.Account?.AccountId;

    private int? AheadDays => _ahead is { } days && days == decimal.Truncate(days)
        && days is >= ContractScheduleRules.MinAheadDays and <= ContractScheduleRules.MaxAheadDays
            ? (int)days
            : null;

    // Off never waits for a usable number: one that cannot be used leaves the stored one alone.
    private bool CanSave => _saved is { } saved
        && (CanReadAccounts || !_enabled)
        && !(_enabled == saved.Enabled
            && ChosenAccountId == saved.Account?.AccountId
            && (_ahead == saved.AheadDays || (!_enabled && AheadDays is null)));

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

        var schedule = Contracts.GetTransactionScheduleAsync(ContractId);
        var accounts = CanReadAccounts ? Accounts.ListAllAsync() : Task.FromResult(ApiResult<List<ExistingAccount>>.Success([], default));
        var currencies = ReferenceData.CurrenciesAsync();
        await Task.WhenAll(schedule, accounts, currencies);

        var read = await schedule;
        if (read.Status == HttpStatusCode.NotFound)
        {
            await CloseGoneAsync();
            return;
        }

        var all = await accounts;
        if (read is { IsSuccess: true, Value: { } saved } && all.IsSuccess)
        {
            _archivedCurrencies = [.. (await currencies).Where(c => c.Archived is not null).Select(c => c.CurrencyCode)];
            var rows = all.ValueOr([]);
            // The stored account stays listed when it can no longer be chosen, and says why.
            _offered = [.. rows.Where(a => OdsAccountPicker.Problem(a, _archivedCurrencies) is null || a.AccountId == saved.Account?.AccountId).OrderBy(a => a.Name)];
            _enabled = saved.Enabled;
            _account = rows.FirstOrDefault(a => a.AccountId == saved.Account?.AccountId);
            _ahead = saved.AheadDays;
            _saved = saved;
        }

        _loading = false;
        StateHasChanged();
        // The dialog placed focus while the body was a skeleton: on the switch now, or on Try again.
        await Js.InvokeVoidAsync("odsFocusFirstIn", BodyId, true, 2);
    }

    private void PickAccount(ExistingAccount account)
    {
        _account = account;
        _accountError = null;
    }

    private void PickAhead(decimal? days)
    {
        _ahead = days;
        _aheadError = null;
    }

    private bool Validate()
    {
        _accountError = !_enabled ? null
            : _account is null ? "Choose which account the payments belong to."
            : OdsAccountPicker.Problem(_account, _archivedCurrencies) switch
            {
                null => null,
                "currency archived" => $"{_account.CurrencyCode} is archived. Choose an account in another currency.",
                var problem => $"{_account.Name} is {problem}. Choose an account that is open.",
            };
        _aheadError = _enabled && AheadDays is null ? AheadMessage : null;
        return _accountError is null && _aheadError is null;
    }

    private async Task<bool> SaveAsync()
    {
        if (!Validate())
        {
            await FocusFirstErrorAsync();
            return false;
        }

        var opened = _saved!;
        var result = await SendAsync(opened.Version);
        if (result.Status == HttpStatusCode.Conflict)
        {
            var latest = await Contracts.GetTransactionScheduleAsync(ContractId);
            if (latest is { IsSuccess: true, Value: { } current } && ContractScheduleText.SameChoices(opened, current))
            {
                result = await SendAsync(current.Version);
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
                    _conflict = ContractScheduleText.Conflict(now);
                }
                else
                {
                    latest.Toast(Snackbar, "Unable to save scheduled transactions", requireInteraction: true);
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

        if (!result.ToastOrFields(Snackbar, "Unable to save scheduled transactions", Assign,
                !opened.Enabled && _enabled ? "Scheduled transactions turned on."
                : opened.Enabled && !_enabled ? "Scheduled transactions turned off."
                : "Scheduled transactions updated.",
                requireInteraction: true))
        {
            await FocusFirstErrorAsync();
            return false;
        }

        await OnApplied.InvokeAsync(result.Value!);
        return true;
    }

    private Task<ApiResult<ExistingContractTransactionSchedule>> SendAsync(Guid? version) =>
        Contracts.UpdateTransactionScheduleAsync(ContractId, new UpdateContractTransactionSchedule
        {
            Enabled = _enabled,
            AccountId = ChosenAccountId,
            AheadDays = AheadDays ?? _saved!.AheadDays,
            Version = version,
        });

    private bool Assign(string field, string message)
    {
        if (string.Equals(field, nameof(UpdateContractTransactionSchedule.AccountId), StringComparison.OrdinalIgnoreCase) && CanReadAccounts)
        {
            _accountError = message;
            return true;
        }

        if (string.Equals(field, nameof(UpdateContractTransactionSchedule.AheadDays), StringComparison.OrdinalIgnoreCase))
        {
            _aheadError = message;
            return true;
        }

        return false;
    }

    private async Task FocusFirstErrorAsync()
    {
        StateHasChanged();
        if ((_accountError is not null ? AccountId : _aheadError is not null ? AheadId : null) is { } id)
        {
            await Js.InvokeVoidAsync("odsFocusById", id);
        }
    }

    private async Task CloseGoneAsync()
    {
        Snackbar.AddPersistentError("This contract no longer exists.");
        await OpenChanged.InvokeAsync(false);
        await OnContractGone.InvokeAsync();
    }
}
