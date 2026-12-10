using Microsoft.AspNetCore.Components;
using MudBlazor;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

public partial class RecentTransactionsWidget
{
    /// <summary>How many of the newest transactions the widget shows (the design's eight).</summary>
    internal const int Limit = 8;

    /// <summary>The dashboard this widget sits on. It keeps no settings, so this only names where it is.</summary>
    [Parameter] public DashboardKind Dashboard { get; set; } = DashboardKind.Finance;

    [Inject] private NavigationManager NavigationManager { get; set; } = default!;
    [Inject] private ITransactionsApiClient Transactions { get; set; } = default!;
    [Inject] private IReferenceDataCache ReferenceData { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    private bool _isLoading = true;
    private IReadOnlyList<ExistingTransaction> _recent = [];

    // Every currency's decimals: each row is in its OWN account's currency. Empty on a failed load, which costs
    // the precision of a zero-decimal currency and nothing about the denomination.
    private Dictionary<string, int> _minorUnitsByCode = new(StringComparer.OrdinalIgnoreCase);

    protected override async Task OnInitializedAsync()
    {
        if (!Interactivity.IsInteractive)
        {
            return;
        }

        await Task.WhenAll(LoadTransactionsAsync(), LoadMinorUnitsAsync());
        _isLoading = false;
    }

    private async Task LoadTransactionsAsync()
    {
        var transactions = (await Transactions.ListAllAsync(sortBy: "date", sortDir: "desc"))
            .ItemsOrToast(Snackbar, "transactions");
        _recent = [.. transactions.OrderByDescending(t => t.TimeStamp).Take(Limit)];
    }

    private async Task LoadMinorUnitsAsync()
    {
        try
        {
            var currencies = await ReferenceData.CurrenciesAsync();
            _minorUnitsByCode = currencies
                .GroupBy(c => c.CurrencyCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => DashboardFigures.MinorUnits(g.First()), StringComparer.OrdinalIgnoreCase);
        }
        catch (HttpRequestException)
        {
            _minorUnitsByCode = new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private IReadOnlyList<OdsTableColumn<ExistingTransaction>> Columns =>
    [
        new() { Key = "icon", HeaderText = "", Width = "56px", Cell = IconCell },
        new() { Key = "description", HeaderText = "Description", Cell = DescriptionCell },
        new() { Key = "tag", HeaderText = "Tag", Cell = TagCell },
        new() { Key = "status", HeaderText = "Status", Cell = StatusCell },
        new() { Key = "amount", HeaderText = "Amount", Align = OdsAlign.End, Cell = AmountCell },
        new() { Key = "date", HeaderText = "Date", Align = OdsAlign.End, Cell = DateCell },
    ];

    private static bool IsIncome(ExistingTransaction txn) => txn.Amount >= 0;

    private static OdsChipTone StatusTone(TransactionStatus status) => status switch
    {
        TransactionStatus.Approved => OdsChipTone.Income,
        TransactionStatus.Flagged => OdsChipTone.Expense,
        _ => OdsChipTone.Info,
    };
}
