using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.Client.Authorization;
using Odyssey.Client.Components;
using Odyssey.Dtos.Application;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;

namespace Odyssey.Client.Pages.Finance;

public partial class CreateTransactionDialog
{
    [Parameter] public bool Open { get; set; }

    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    /// <summary>Raised after a successful create/update so the host can refresh.</summary>
    [Parameter] public EventCallback OnSaved { get; set; }

    /// <summary>Raised on close, Save or Cancel, with the tags created inline here (issue #613).</summary>
    [Parameter] public EventCallback<IReadOnlyCollection<Guid>> OnTagsCreated { get; set; }

    [Parameter] public Guid? DefaultAccountId { get; set; }
    [Parameter] public bool LockAccount { get; set; }

    /// <summary>When set, the dialog edits this transaction. Null = create mode.</summary>
    [Parameter] public ExistingTransaction? Transaction { get; set; }

    /// <summary>
    /// <i>Mark as paid</i> / <i>Mark as received</i>: an expected payment opened with <b>New</b> already chosen, so that
    /// its amount and date are checked on the way to counting (issue #777).
    /// </summary>
    [Parameter] public bool Settle { get; set; }

    /// <summary>Raised when the save finds the row changed by someone else, so the list behind can refresh.</summary>
    [Parameter] public EventCallback OnStale { get; set; }

    /// <summary>Where focus goes on close (<c>OdsModal.ReturnFocusToId</c>).</summary>
    [Parameter] public string? ReturnFocusToId { get; set; }

    [Inject] private TimeProvider Time { get; set; } = default!;

    [Inject] private IJSRuntime Js { get; set; } = default!;

    private bool IsEdit => Transaction is not null;

    /// <summary>What the form was filled with, and what a save of an expected payment is compared to. Reload replaces it.</summary>
    private ExistingTransaction? _baseline;

    /// <summary>The row being edited is an expected payment: it has no money behind it until a posted status is chosen.</summary>
    private bool ExpectsPayment => _baseline is { } t && TransactionStatusRules.IsUnpaid(t.Status);

    private bool _settling;
    private bool _changed;
    private bool _reloadOpen;

    private readonly string _fieldPrefix = $"atm-{Guid.NewGuid():N}";
    private string AmountFieldId => $"{_fieldPrefix}-amount";
    private string DateFieldId => $"{_fieldPrefix}-date";
    private string DescriptionFieldId => $"{_fieldPrefix}-description";
    private string AccountFieldId => $"{_fieldPrefix}-account";
    private string StatusHelpId => $"{_fieldPrefix}-status-help";
    private string ReloadId => $"{_fieldPrefix}-reload";

    // ── Form state ───────────────────────────────────────────────────────────
    private string? _description;
    private string _amountText = string.Empty;
    private bool _isExpense = true;
    private DateTime? _timeStamp = DateTime.UtcNow;
    private TransactionStatus _status = TransactionStatus.New;

    // Status radio group — the values in display order, plus a ref per chip so arrow-key navigation
    // can move DOM focus in step with selection (WAI-ARIA radiogroup pattern, as OdsSegmentedControl).
    private readonly ElementReference[] _statusRefs = new ElementReference[TransactionStatusRules.Posted.Count + 1];

    /// <summary>
    /// The statuses a user may choose: the posted ones, led by the row's own unpaid status while it can be kept.
    /// <i>Mark as paid</i> is the decision to leave that status, so it does not offer it.
    /// </summary>
    private IReadOnlyList<TransactionStatus> Statuses =>
        ExpectsPayment && !_settling ? [OwnUnpaidStatus, .. TransactionStatusRules.Posted] : TransactionStatusRules.Posted;

    // Scheduled or Overdue follows the date in the form, as the server derives it on save.
    private TransactionStatus OwnUnpaidStatus => TransactionStatusRules.UnpaidStatusFor(
        _timeStamp ?? _baseline!.TimeStamp, Time.GetUtcNow().UtcDateTime.Date);
    private string? _statusComment;
    private string? _externalId;
    private string? _internalId;
    private string? _extraData;
    private string _currencyCode = string.Empty;
    private bool _isSaving;

    // ── Validation flags ───────────────────────────────────────────────────────
    private bool _descError;
    private bool _amountError;
    private bool _accountError;
    private bool _dateError;

    // ── Data ─────────────────────────────────────────────────────────────────
    private List<ExistingAccount> _accounts = [];
    private List<ExistingTransactionTag> _tags = [];
    private List<ExistingContact> _contacts = [];
    private List<ExistingCurrency> _currencies = [];
    private IReadOnlyList<OdsOption> _currencyOptions = [];

    private ExistingAccount? _selectedAccount;
    private IReadOnlyCollection<string> _selectedTagIds = [];
    private IReadOnlyList<OdsOption> _tagOptions = [];
    private IReadOnlyDictionary<string, ExistingTransactionTag> _tagsById = new Dictionary<string, ExistingTransactionTag>();

    // Contact picker — selection is the option value (a contact id string); an inline-created contact
    // carries an optimistic temp id that ContactCreator maps to the real one on save.
    private string? _contactId;
    private List<OdsOption> _cpOptions = [];
    private bool _canCreateContact;
    private bool _canCreateTag;

    private string ContactHelp => _canCreateContact
        ? "Search an existing contact, or type a new name to add it as a company or a person."
        : "Search an existing contact.";

    // The hero's own helper line, which is where the direction affordance is explained — the sign
    // segment is a button, and typing − / + in the amount flips it too.
    private string DirectionHint => _isExpense
        ? "Expense — click the sign, or type + in the amount, for income."
        : "Income — click the sign, or type − in the amount, for expense.";

    // ── Lifecycle ─────────────────────────────────────────────────────────────
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    protected override async Task OnInitializedAsync()
    {
        if (!Interactivity.IsInteractive)
        {
            return;
        }

        // Before the first await: the dialog's name, its description and the focused amount all come from the row.
        if (Transaction is { } row)
        {
            Fill(row);
        }

        var user = await AuthenticationStateProvider.GetUserAsync();
        _canCreateContact = user.HasPermission(PermissionClaims.ContactsCreate);
        _canCreateTag = user.HasPermission(PermissionClaims.TransactionTagsCreate);
        ContactCreator.OnCreateFailed = OnContactCreateFailed;
        TagCreator.OnCreateFailed = OnTagCreateFailed;

        if (!IsEdit)
        {
            _currencyCode = UserPreferences.DefaultCurrency ?? string.Empty;
        }

        await Task.WhenAll(LoadAccounts(), LoadTransactionTags(), LoadContacts(), LoadCurrencies());

        if (Transaction is { } t)
        {
            _selectedAccount ??= _accounts.FirstOrDefault(a => a.AccountId == t.AccountId);
        }
        else if (DefaultAccountId is { } id)
        {
            _selectedAccount = _accounts.FirstOrDefault(a => a.AccountId == id);
            if (_selectedAccount is not null && !string.IsNullOrWhiteSpace(_selectedAccount.CurrencyCode))
            {
                _currencyCode = _selectedAccount.CurrencyCode;
            }
        }

        ResolveCurrencyFallback();
        StateHasChanged();
    }

    private void Fill(ExistingTransaction t)
    {
        _baseline = t;
        _settling = Settle && ExpectsPayment;
        _description = t.Description;
        _isExpense = t.Amount < 0;
        _amountText = Math.Abs(t.Amount).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        _timeStamp = t.TimeStamp;
        _status = ExpectsPayment ? OwnUnpaidStatus : t.Status;
        _statusComment = t.StatusComment;
        _externalId = t.ExternalId;
        _internalId = t.InternalId;
        _extraData = t.ExtraData;
        _currencyCode = t.CurrencyCode;
        _selectedAccount = _accounts.FirstOrDefault(a => a.AccountId == t.AccountId);
        _selectedTagIds = t.TransactionTags.Select(tag => tag.TransactionTagId.ToString()).ToList();
        _contactId = t.ContactId?.ToString() ?? t.Contact?.ContactId.ToString();
        _descError = _amountError = _accountError = _dateError = false;

        if (_settling)
        {
            PickStatus(TransactionStatus.New);
        }
    }

    private async Task LoadAccounts()
    {
        var accounts = (await Accounts.ListAllAsync()).ItemsOrToast(Snackbar, "accounts");
        // Edit mode keeps every account selectable — the transaction's own account may already be
        // closed/archived and still needs to appear (and stay pickable) in the list.
        _accounts = (IsEdit ? accounts : accounts.Where(a => a.Closed is null && a.Archived is null))
            .OrderBy(a => a.Name)
            .ToList();
    }

    private Func<string, string?>? _tagNameBlocked;

    private async Task LoadTransactionTags()
    {
        var tags = await ReferenceData.TransactionTagsAsync();
        _tags = tags.Where(t => t.Archived is null).OrderBy(t => t.Name).ToList();
        // Every tag, archived included: a transaction tag name is unique across both.
        _tagNameBlocked = TagNameRule.For(tags.Select(t => new TagNameEntry(t.Name, t.Archived is not null)), TagNameRule.Pages.Transaction);

        // Edit mode: a tag the transaction already carries still needs to render its name even if it
        // has since been archived, so it doesn't collapse to a bare id in the multi-select.
        _tagsById = _tags.ToDictionary(t => t.TransactionTagId.ToString());
        AddOwnTags(Transaction);
    }

    private void AddOwnTags(ExistingTransaction? transaction)
    {
        var byId = new Dictionary<string, ExistingTransactionTag>(_tagsById);
        foreach (var tag in transaction?.TransactionTags ?? [])
        {
            byId[tag.TransactionTagId.ToString()] = tag;
        }

        _tagsById = byId;
        _tagOptions = byId.Values.Select(OdsTransactionTagOptions.From).OrderBy(o => o.Label).ToList();
    }

    private async Task LoadContacts()
    {
        var contacts = await ReferenceData.ContactsAsync();
        _contacts = contacts.Where(c => c.Archived is null).OrderBy(c => c.ResolvedDisplayName).ToList();
        _cpOptions = _contacts.Select(OdsContactOptions.From).ToList();

        AddOwnContact(Transaction);
    }

    // Edit mode: the transaction's own contact still needs an option to display its name
    // even if it has since been archived.
    private void AddOwnContact(ExistingTransaction? transaction)
    {
        if (transaction?.Contact is { } existingCp && _cpOptions.All(o => o.Value != existingCp.ContactId.ToString()))
        {
            _cpOptions.Add(OdsContactOptions.From(existingCp));
        }
    }

    private async Task LoadCurrencies()
    {
        _currencies = [.. await ReferenceData.ActiveCurrenciesAsync()];
        _currencyOptions = await ReferenceData.CurrencyOptionsAsync();
    }

    private void ResolveCurrencyFallback()
    {
        if (!string.IsNullOrEmpty(_currencyCode) && _currencies.Count > 0
            && _currencies.All(c => !string.Equals(c.CurrencyCode, _currencyCode, StringComparison.OrdinalIgnoreCase)))
        {
            _currencyCode = _currencies[0].CurrencyCode;
        }
    }

    // ── Field handlers ──────────────────────────────────────────────────────────
    // OdsMoneyField has already sanitized the text (and AllowNegative="false" keeps the sign out of
    // it — the direction owns that).
    private void OnAmountChanged(string value)
    {
        _amountText = value;
        if (_amountError && TryParseAmount(out _))
        {
            _amountError = false;
        }
    }

    private void OnDateChanged(DateTime? value)
    {
        _timeStamp = value;
        if (value is not null)
        {
            _dateError = false;
        }

        if (TransactionStatusRules.IsUnpaid(_status))
        {
            _status = OwnUnpaidStatus;
        }
    }

    private void OnDirectionChanged(string direction) => _isExpense = direction == "expense";

    private void SelectAccount(ExistingAccount account)
    {
        _selectedAccount = account;
        _accountError = false;
        if (!string.IsNullOrWhiteSpace(account.CurrencyCode))
        {
            _currencyCode = account.CurrencyCode;
        }
    }

    /// <summary>
    /// Leaving the unpaid status empties a status comment the user has not touched: <i>Estimated from 9.99 USD</i> must not
    /// follow a corrected amount into the ledger. Going back restores it.
    /// </summary>
    private void PickStatus(TransactionStatus status)
    {
        if (ExpectsPayment && _baseline?.StatusComment is { Length: > 0 } comment)
        {
            if (TransactionStatusRules.IsPosted(status) && _statusComment == comment)
            {
                _statusComment = null;
            }
            else if (TransactionStatusRules.IsUnpaid(status) && string.IsNullOrEmpty(_statusComment))
            {
                _statusComment = comment;
            }
        }

        _status = status;
    }

    // Arrow / Home / End move selection and DOM focus together across the status radio group.
    private async Task OnStatusKeyDown(KeyboardEventArgs e)
    {
        var statuses = Statuses;
        var index = statuses.ToList().IndexOf(_status);
        if (index < 0)
        {
            return;
        }

        var next = e.Key switch
        {
            "ArrowRight" or "ArrowDown" => (index + 1) % statuses.Count,
            "ArrowLeft" or "ArrowUp" => (index - 1 + statuses.Count) % statuses.Count,
            "Home" => 0,
            "End" => statuses.Count - 1,
            _ => -1,
        };
        if (next < 0)
        {
            return;
        }

        PickStatus(statuses[next]);
        await _statusRefs[next].FocusAsync();
    }

    // ── Row-icon preview (issue #279) ───────────────────────────────────────────
    // A live preview of the row icon the server will resolve for the chosen tags — the client copy of
    // the rule is the shared TagIcons, so the two cannot drift. Empty selection keeps the
    // plain hint. A tag created inline here has no icon yet, so it never wins.
    internal (string Glyph, string? From, int Count)? RowIcon
    {
        get
        {
            var chosen = _selectedTagIds
                .Select(id => _tagsById.GetValueOrDefault(id))
                .OfType<ExistingTransactionTag>()
                .ToList();
            if (chosen.Count == 0)
            {
                return null;
            }

            var glyph = TagIcons.Resolve(chosen, tag => tag.AsIconCandidate());
            var from = TagIcons.Order(chosen, tag => tag.AsIconCandidate())
                .FirstOrDefault(tag => TagIcons.IsKnown(tag.Icon) && tag.Icon == glyph);
            return (glyph, from?.Name, chosen.Count);
        }
    }

    // ── Inline create (claim-gated) ─────────────────────────────────────────────
    // Both pickers hand back their option synchronously; the shared creators POST behind them and
    // reconcile the temp id on save. A failed create drops its option so no phantom row lingers.
    private OdsOption? CreateContactOption(string text, string kind)
    {
        var option = ContactCreator.Begin(text, kind);
        if (option is not null)
        {
            _cpOptions = [.. _cpOptions, option];
        }

        return option;
    }

    private OdsOption? CreateTagOption(string text, string? kind)
    {
        var option = TagCreator.Begin(text);
        if (option is not null)
        {
            _tagOptions = [.. _tagOptions, option];
        }

        return option;
    }

    private void OnContactCreateFailed(string tempId)
    {
        _cpOptions = _cpOptions.Where(o => o.Value != tempId).ToList();
        if (_contactId == tempId)
        {
            _contactId = null;
        }

        StateHasChanged();
    }

    private void OnTagCreateFailed(string tempId)
    {
        _tagOptions = _tagOptions.Where(o => o.Value != tempId).ToList();
        _selectedTagIds = _selectedTagIds.Where(id => id != tempId).ToList();
        StateHasChanged();
    }

    private Task OnCurrencyChanged(string value)
    {
        _currencyCode = value;
        return Task.CompletedTask;
    }

    // OdsMoneyText.Parse, not a local Replace(",", "") — the money editor accepts a lone comma as a
    // DECIMAL separator, so stripping it here read "1234,56" as 123456.
    private bool TryParseAmount(out decimal magnitude)
    {
        magnitude = OdsMoneyText.Parse(_amountText) ?? 0m;
        return magnitude > 0;
    }

    // Map the selected contact id through the creator: a real id passes straight through, an
    // optimistic temp id becomes the id the server issued, and a temp id whose create FAILED becomes
    // null — so a failed create drops the contact rather than posting a bogus id that the FK would
    // reject and sink the whole transaction.
    private Guid? ResolveContactId() =>
        Guid.TryParse(ContactCreator.Resolve(_contactId), out var parsed) ? parsed : null;

    // ── Submit ───────────────────────────────────────────────────────────────────
    private Task CancelClicked() => OnOpenChangedAsync(false);

    private Task OnOpenChangedAsync(bool open) => TagCreator.OpenChangedAsync(open, OpenChanged, OnTagsCreated);

    private NewTransaction BuildPayload(decimal magnitude)
    {
        var signed = _isExpense ? -Math.Abs(magnitude) : Math.Abs(magnitude);
        return new NewTransaction
        {
            Description = _description!.Trim(),
            Amount = decimal.Round(signed, 2),
            TimeStamp = _timeStamp,
            AccountId = _selectedAccount!.AccountId,
            TransactionTagIds = _selectedTagIds
                .Select(id => Guid.TryParse(TagCreator.Resolve(id), out var tagId) ? tagId : (Guid?)null)
                .Where(id => id is not null)
                .Select(id => id!.Value)
                .ToList(),
            ContactId = ResolveContactId(),
            CurrencyCode = _currencyCode.Trim().ToUpperInvariant(),
            ExternalId = string.IsNullOrWhiteSpace(_externalId) ? null : _externalId.Trim(),
            InternalId = string.IsNullOrWhiteSpace(_internalId) ? null : _internalId.Trim(),
            ExtraData = string.IsNullOrWhiteSpace(_extraData) ? null : _extraData.Trim(),
            Status = _status,
            StatusComment = string.IsNullOrWhiteSpace(_statusComment) ? null : _statusComment.Trim(),
        };
    }

    private async Task SaveClicked()
    {
        if (_isSaving)
        {
            return;
        }

        _descError = string.IsNullOrWhiteSpace(_description);
        _amountError = !TryParseAmount(out var magnitude);
        _accountError = _selectedAccount is null;
        // The DTO allows a null TimeStamp; the form does not — it is pre-filled with today and marked
        // required, so clearing it is refused here rather than silently posted.
        _dateError = _timeStamp is null;
        if (FirstInvalidField is { } invalid)
        {
            StateHasChanged();
            await Js.InvokeVoidAsync("odsFocusById", invalid);
            return;
        }

        if (string.IsNullOrWhiteSpace(_currencyCode))
        {
            Snackbar.Add("Currency is required.", Severity.Error);
            return;
        }

        _isSaving = true;
        try
        {
            // Let any in-flight inline creates land so we post real ids, not temp ones.
            await Task.WhenAll(ContactCreator.WhenSettledAsync(), TagCreator.WhenSettledAsync());

            if (IsEdit)
            {
                var update = BuildPayload(magnitude);
                if (!await StillAsFilledAsync())
                {
                    return;
                }

                var result = await Transactions.UpdateAsync(Transaction!.TransactionId, update);
                if (result.Status == HttpStatusCode.Conflict || result.Problem?.Code == TransactionStatusRules.ReservedCode)
                {
                    await EnterChangedAsync();
                    return;
                }

                if (!result.Toast(Snackbar, "Update failed", requireInteraction: true))
                {
                    return;
                }

                Snackbar.Add(_settling ? $"Transaction marked as {(IsOutgoing ? "paid" : "received")}." : "Transaction updated.", Severity.Success);
                await OnSaved.InvokeAsync();
                await OnOpenChangedAsync(false);
                return;
            }

            var newTransaction = BuildPayload(magnitude);
            var created = await Transactions.CreateAsync(newTransaction);
            if (!created.IsSuccess)
            {
                created.Toast(Snackbar, "Unable to add transaction", requireInteraction: true);
                return;
            }

            Snackbar.Add("Transaction added.", Severity.Success);
            await OnSaved.InvokeAsync();
            await OnOpenChangedAsync(false);
        }
        catch (Exception ex)
        {
            Snackbar.Add($"Unable to {(IsEdit ? "update" : "add")} transaction. {ex.Message}", Severity.Error);
        }
        finally
        {
            _isSaving = false;
        }
    }

    private string? FirstInvalidField =>
        _amountError ? AmountFieldId
        : _dateError ? DateFieldId
        : _descError ? DescriptionFieldId
        : _accountError ? AccountFieldId
        : null;

    // ── A row someone else changed (issue #777 §3.5) ─────────────────────────────
    // The PUT replaces every field and carries no version, so an expected payment, which the worker and other people
    // also write, is read once more before it: a form filled from an older row must not overwrite a corrected amount.
    private async Task<bool> StillAsFilledAsync()
    {
        if (!ExpectsPayment)
        {
            return true;
        }

        if (await Transactions.GetAsync(_baseline!.TransactionId) is not { } latest)
        {
            Snackbar.AddPersistentError(NotLoadedMessage);
            return false;
        }

        if (IsSameRow(_baseline, latest))
        {
            return true;
        }

        await EnterChangedAsync();
        return false;
    }

    internal const string NotLoadedMessage = "Couldn't load this transaction.";

    // Scheduled and Overdue are one status here: the worker switches them as the date passes.
    private static bool IsSameRow(ExistingTransaction a, ExistingTransaction b) =>
        a.Amount == b.Amount
        && a.TimeStamp == b.TimeStamp
        && a.AccountId == b.AccountId
        && string.Equals(a.CurrencyCode, b.CurrencyCode, StringComparison.OrdinalIgnoreCase)
        && (a.Status == b.Status || (TransactionStatusRules.IsUnpaid(a.Status) && TransactionStatusRules.IsUnpaid(b.Status)));

    // The baseline stays as it was, so until Reload every save is compared with it and refused again.
    private async Task EnterChangedAsync()
    {
        _changed = true;
        StateHasChanged();
        await OnStale.InvokeAsync();
        await Js.InvokeVoidAsync("odsFocusById", ReloadId);
    }

    private async Task<bool> ReloadAsync()
    {
        if (await Transactions.GetAsync(_baseline!.TransactionId) is not { } latest)
        {
            Snackbar.AddPersistentError(NotLoadedMessage);
            return false;
        }

        AddOwnTags(latest);
        AddOwnContact(latest);
        Fill(latest);
        _changed = false;
        StateHasChanged();
        return true;
    }

    // ── Wording ──────────────────────────────────────────────────────────────────
    private bool IsOutgoing => _baseline?.Amount < 0;

    private string SettleLabel => TransactionRowMenu.SettleLabel(_baseline!);

    private string SettleIcon => TransactionRowMenu.SettleIcon(_baseline!);

    private string DialogSubtitle =>
        _settling ? $"Check the amount and date against what {(IsOutgoing ? "left" : "reached")} the account."
        : IsEdit ? "Update this transaction's details or tags."
        : "Record money moving in or out of an account.";

    private string DateHelp =>
        _settling ? "Filled in with the due date"
        : ExpectsPayment ? "The due date"
        : "Defaults to today";

    private string StatusHelpText => TransactionStatusRules.IsUnpaid(_status)
        ? "Still expected. It isn't counted until you choose New, Approved or Flagged. Scheduled or Overdue follows the date."
        : "This will count in balances, budgets and reports.";

    private string? ReplacedCommentHelp =>
        ExpectsPayment && TransactionStatusRules.IsPosted(_status)
        && _baseline?.StatusComment is { Length: > 0 } comment && _statusComment != comment
            ? $"Was: {comment}"
            : null;
}
