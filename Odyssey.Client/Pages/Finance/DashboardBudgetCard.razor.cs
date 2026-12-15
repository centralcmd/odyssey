using Microsoft.AspNetCore.Components;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>
/// The dashboard budget card (Odyssey Design System · Dashboard.jsx · BudgetCard; docs/components-budgets-page.md
/// "Dashboard budget card"): one budget's total planned income and expenses against the actuals so far.
/// </summary>
public partial class DashboardBudgetCard
{
    /// <summary>The dashboard this card sits on: its settings are kept per dashboard (<see cref="DashboardPageState"/>).</summary>
    [Parameter] public DashboardKind Dashboard { get; set; } = DashboardKind.Finance;

    /// <summary>The card's own page-state key on <see cref="Dashboard"/>, apart from the net-worth chart's.</summary>
    internal string PageStateKey => DashboardPageState.Key(Dashboard, Widget);

    /// <summary>The widget's name in its page-state key.</summary>
    internal const string Widget = "budget";

    [Inject] private IBudgetsApiClient Budgets { get; set; } = default!;
    [Inject] private IPageStateService PageState { get; set; } = default!;
    [Inject] private IReferenceDataCache ReferenceData { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    /// <summary>"Today" for the default budget; a test seam.</summary>
    [Parameter] public DateTime? Today { get; set; }

    private enum Phase { Loading, Error, Ready }

    private Phase _phase = Phase.Loading;
    private List<ExistingBudget> _budgets = [];
    private IReadOnlyList<OdsOption> _currencyOptions = [];
    private Dictionary<string, int> _minorUnits = new(StringComparer.OrdinalIgnoreCase);
    private BudgetTotals? _totals;
    private Guid? _keptBudgetId;
    private string? _keptCurrency;
    private bool _settingsOpen;
    private string _announce = "";
    private int _request;
    private readonly string _aboutId = $"bgd-about-{Guid.NewGuid():N}";

    private DateTime TodayDate => (Today ?? DateTime.Today).Date;

    private ExistingBudget? Fallback => DashboardBudget.Default(_budgets, TodayDate);

    private ExistingBudget? Picked => DashboardBudget.Picked(_budgets, _keptBudgetId);

    private ExistingBudget? Shown => Picked ?? Fallback;

    private IReadOnlyList<OdsOption> PickerOptions => DashboardBudget.Options(_budgets, Fallback, Picked);

    private string PickerValue => Picked is { } picked ? picked.BudgetId.ToString() : DashboardBudget.DefaultValue;

    /// <summary>The kept currency, while it is still an active currency; otherwise the base currency is followed.</summary>
    private string? WantedCurrency =>
        _keptCurrency is { } code && _currencyOptions.Any(o => string.Equals(o.Value, code, StringComparison.OrdinalIgnoreCase))
            ? code
            : null;

    private string SettingsCurrency => WantedCurrency ?? Shown?.BaseCurrencyCode ?? "";

    protected override async Task OnInitializedAsync()
    {
        if (!Interactivity.IsInteractive && Today is null)
        {
            return;
        }

        if (await PageState.LoadWidgetAsync<DashboardBudgetPageState>(Dashboard, Widget) is { } kept)
        {
            _keptBudgetId = kept.BudgetId;
            _keptCurrency = kept.CurrencyCode;
        }

        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _phase = Phase.Loading;
        var currencies = LoadCurrenciesAsync();
        var budgets = await Budgets.ListAllAsync();
        await currencies;
        if (!budgets.IsSuccess)
        {
            _phase = Phase.Error;
            return;
        }

        _budgets = budgets.Value ?? [];
        await LoadTotalsAsync();
    }

    private async Task LoadCurrenciesAsync()
    {
        try
        {
            var all = await ReferenceData.CurrenciesAsync();
            _minorUnits = all.ToDictionary(c => c.CurrencyCode, OdsMoney.MinorUnitsOf, StringComparer.OrdinalIgnoreCase);
            _currencyOptions = await ReferenceData.CurrencyOptionsAsync();
        }
        catch (HttpRequestException)
        {
            _currencyOptions = [];
        }
    }

    // Latest request wins: a pick made while an earlier fetch is in flight is the one drawn.
    private async Task LoadTotalsAsync()
    {
        var request = ++_request;
        if (Shown is not { } budget)
        {
            _totals = null;
            _phase = Phase.Ready;
            return;
        }

        _phase = Phase.Loading;
        var result = await Budgets.GetTotalsAsync(budget.BudgetId, WantedCurrency);
        if (request != _request)
        {
            return;
        }

        _totals = result.IsSuccess ? result.Value : null;
        _phase = _totals is null ? Phase.Error : Phase.Ready;
    }

    // Retry reloads the list too: a picked budget deleted elsewhere then falls back to the default.
    private Task RetryAsync() => LoadAsync();

    private async Task ChooseAsync(string value)
    {
        Guid? next = value != DashboardBudget.DefaultValue && Guid.TryParse(value, out var id) ? id : null;
        if (next == _keptBudgetId)
        {
            return;
        }

        _keptBudgetId = next;
        Save();
        _announce = next is not null && Picked is { } picked
            ? $"Budget card now shows {picked.Name}. This is saved for you only."
            : $"Budget card shows the default budget{(Fallback is { } fallback ? $", {fallback.Name}" : "")}.";
        await LoadTotalsAsync();
    }

    private async Task ApplyCurrencyAsync(string code)
    {
        var baseCode = Shown?.BaseCurrencyCode;
        _keptCurrency = string.Equals(code, baseCode, StringComparison.OrdinalIgnoreCase) ? null : code;
        Save();
        await LoadTotalsAsync();
    }

    private void Save() =>
        PageState.QueueSave(PageStateKey, new DashboardBudgetPageState { BudgetId = _keptBudgetId, CurrencyCode = _keptCurrency });

    private string BudgetHref(ExistingBudget budget) => $"budgets?budget={budget.BudgetId}";

    private void GoToBudgets() => Navigation.NavigateTo("budgets");

    private string Money(decimal value, string currencyCode) =>
        OdsMoney.Format(value, currencyCode, _minorUnits.GetValueOrDefault(currencyCode, OdsMoney.DefaultMinorUnits));
}
