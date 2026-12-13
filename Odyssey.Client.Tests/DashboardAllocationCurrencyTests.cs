using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The allocation wells' currencies (Odyssey Design System · Dashboard · AllocationCard): each well — assets and
/// liabilities — has its own settings button, dialog and currency, kept in the <c>home-page</c> page state, so one
/// can read NOK while the other reads SEK. Any currency but the main one fetches the totals again in it, and only
/// that well follows it. The rules live in <see cref="DashboardFigures"/>; the page returns early off the browser,
/// so its wiring is checked in source.
/// </summary>
[Trait("Category", "SourceLint")]
public class DashboardAllocationCurrencyTests
{
    private static AccountTotals Totals(string code) =>
        new() { MainCurrencyCode = code, NetWorth = 0m, TotalAssets = 0m, TotalLiabilities = 0m };

    [Fact]
    public void The_donuts_draw_the_picked_totals_when_they_landed_else_the_headers()
    {
        var header = Totals("NOK");
        var picked = Totals("EUR");

        Assert.Same(picked, DashboardFigures.ShownAllocation(picked, header));
        Assert.Same(header, DashboardFigures.ShownAllocation(null, header));
        Assert.Null(DashboardFigures.ShownAllocation(null, null));
    }

    [Fact]
    public void The_donuts_are_formatted_in_the_drawn_responses_currency_never_the_pick()
    {
        // A failed EUR fetch draws the header's NOK totals: the figures must read NOK.
        Assert.Equal("NOK", DashboardFigures.AllocationCurrency(DashboardFigures.ShownAllocation(null, Totals("NOK")), "NOK"));
        Assert.Equal("EUR", DashboardFigures.AllocationCurrency(Totals("EUR"), "NOK"));
        Assert.Equal("NOK", DashboardFigures.AllocationCurrency(null, "NOK"));
    }

    [Fact]
    public void A_failed_fetch_names_the_well_the_pick_and_the_currency_drawn()
    {
        Assert.Equal("Couldn’t load the asset allocation in EUR. Showing it in NOK.",
            DashboardFigures.AllocationFallbackMessage("asset", "EUR", "NOK"));
        Assert.Equal("Couldn’t load the liability allocation in SEK. Showing it in NOK.",
            DashboardFigures.AllocationFallbackMessage("liability", "SEK", "NOK"));
    }

    [Fact]
    public void Each_well_keeps_its_own_currency_and_an_older_shared_pick_seeds_both()
    {
        Assert.Equal(("NOK", "SEK"), DashboardFigures.KeptAllocationCurrencies(new HomePageState
        {
            AssetAllocationCurrencyCode = "NOK",
            LiabilityAllocationCurrencyCode = "SEK",
        }));

        // Saved before the split: the one shared pick carries over to both wells.
        Assert.Equal(("EUR", "EUR"), DashboardFigures.KeptAllocationCurrencies(new HomePageState { AllocationCurrencyCode = "EUR" }));

        // A well's own pick wins over the old shared one.
        Assert.Equal(("USD", "EUR"), DashboardFigures.KeptAllocationCurrencies(new HomePageState
        {
            AllocationCurrencyCode = "EUR",
            AssetAllocationCurrencyCode = "USD",
        }));

        Assert.Equal((null, null), DashboardFigures.KeptAllocationCurrencies(new HomePageState()));
    }

    [Fact]
    public void A_failed_pick_is_announced_only_once_the_headers_totals_have_landed()
    {
        Assert.Null(DashboardFigures.AllocationFallbackToAnnounce("EUR", null));
        Assert.Equal("EUR", DashboardFigures.AllocationFallbackToAnnounce("EUR", Totals("NOK")));
        Assert.Null(DashboardFigures.AllocationFallbackToAnnounce(null, Totals("NOK")));
    }

    [Fact]
    public void A_failure_that_beats_the_headers_totals_on_the_first_load_is_still_announced()
    {
        var source = CodeBehind();
        var accounts = Between(source, "private async Task LoadAccountsAsync()", "private async Task LoadHistoryAsync()");
        var all = Between(source, "private async Task LoadTotalsAndAllocationAsync()", "// The reconstructed series");
        var announce = Between(source, "private void AnnounceAllocationFallback(AllocationPick pick)", "// Raised by the dialog");

        // The first load fetches the header's totals and both wells' side by side, then announces once all settled.
        Assert.Contains("var totalsTask = LoadTotalsAndAllocationAsync();", accounts, StringComparison.Ordinal);
        Assert.Contains(
            "await Task.WhenAll(LoadTotalsAsync(), LoadAllocationAsync(_assetAllocation), LoadAllocationAsync(_liabilityAllocation));",
            all, StringComparison.Ordinal);
        var settled = all.IndexOf("await Task.WhenAll(", StringComparison.Ordinal);
        Assert.True(all.IndexOf("AnnounceAllocationFallback(_assetAllocation);", StringComparison.Ordinal) > settled,
            "The first load must announce the asset well after all fetches settle.");
        Assert.True(all.IndexOf("AnnounceAllocationFallback(_liabilityAllocation);", StringComparison.Ordinal) > settled,
            "The first load must announce the liability well after all fetches settle.");

        // Said once: the failure is cleared when announced, and names its well.
        Assert.Contains("DashboardFigures.AllocationFallbackToAnnounce(pick.UnannouncedFailure, _totals)", announce, StringComparison.Ordinal);
        Assert.Contains("pick.UnannouncedFailure = null;", announce, StringComparison.Ordinal);
        Assert.Contains("DashboardFigures.AllocationFallbackMessage(pick.Side, code, _mainCurrencyCode)", announce, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_well_is_fetched_in_its_own_currency_and_the_header_keeps_the_main_one()
    {
        var source = CodeBehind();
        var load = Between(source, "private async Task LoadAllocationAsync(AllocationPick pick)", "// The pick is a setting");

        // The main currency needs no second call: the header's totals are already in it.
        Assert.Contains("if (pick.CurrencyCode is not { } code)", load, StringComparison.Ordinal);
        Assert.Contains("Accounts.GetTotalsAsync(code)", load, StringComparison.Ordinal);
        Assert.Contains("version != pick.Request", load, StringComparison.Ordinal);
        Assert.Contains("Accounts.GetTotalsAsync(_mainCurrencyCode)", source, StringComparison.Ordinal);
        Assert.Contains("private decimal? NetWorth => _totals?.NetWorth;", source, StringComparison.Ordinal);
        // A failed fetch is said, and the pick (a setting) stays.
        Assert.Contains("pick.UnannouncedFailure = pick.Totals is null ? code : null;", load, StringComparison.Ordinal);
        Assert.Contains("AnnounceAllocationFallback(pick);", load, StringComparison.Ordinal);
        Assert.DoesNotContain("pick.CurrencyCode =", load, StringComparison.Ordinal);
        // Each well is drawn and formatted from its own totals, through the rules tested above.
        Assert.Contains("DashboardFigures.ShownAllocation(_assetAllocation.Totals, _totals)", source, StringComparison.Ordinal);
        Assert.Contains("DashboardFigures.ShownAllocation(_liabilityAllocation.Totals, _totals)", source, StringComparison.Ordinal);
        Assert.Contains("DashboardFigures.AllocationCurrency(ShownAssetAllocation, _mainCurrencyCode)", source, StringComparison.Ordinal);
        Assert.Contains("DashboardFigures.AllocationCurrency(ShownLiabilityAllocation, _mainCurrencyCode)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Both_currencies_are_kept_with_the_rest_of_the_page_state()
    {
        var source = CodeBehind();
        var save = Between(source, "private void SavePageState()", "});");
        var apply = Between(source, "private async Task ApplyAllocationCurrencyAsync(AllocationPick pick, string code)", "// A well's totals");

        Assert.Contains("AssetAllocationCurrencyCode = _assetAllocation.CurrencyCode", save, StringComparison.Ordinal);
        Assert.Contains("LiabilityAllocationCurrencyCode = _liabilityAllocation.CurrencyCode", save, StringComparison.Ordinal);
        Assert.Contains("NetWorthRange = _range", save, StringComparison.Ordinal);
        // The shared pre-split field is read to migrate, never written again.
        Assert.DoesNotContain(" AllocationCurrencyCode =", save, StringComparison.Ordinal);
        Assert.Contains("pick.CurrencyCode = DashboardFigures.KeptCurrency(code, _currencyOptions, _mainCurrencyCode);", apply, StringComparison.Ordinal);
        Assert.Contains("SavePageState();", apply, StringComparison.Ordinal);
        Assert.Contains("await LoadAllocationAsync(pick);", apply, StringComparison.Ordinal);
        Assert.Contains("DashboardFigures.KeptAllocationCurrencies(kept)", source, StringComparison.Ordinal);
        Assert.Contains(
            "_assetAllocation.CurrencyCode = DashboardFigures.KeptCurrency(keptAsset, _currencyOptions, _mainCurrencyCode);",
            source, StringComparison.Ordinal);
        Assert.Contains(
            "_liabilityAllocation.CurrencyCode = DashboardFigures.KeptCurrency(keptLiability, _currencyOptions, _mainCurrencyCode);",
            source, StringComparison.Ordinal);
        // Only one place writes the page state, so no surface's save can drop another's setting.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(source, @"PageState\.QueueSave\("));
    }

    [Fact]
    public void Each_allocation_well_has_its_own_settings_button_and_currency_dialog()
    {
        var markup = Markup();

        Assert.Contains("AriaLabel=\"Asset allocation settings\"", markup, StringComparison.Ordinal);
        Assert.Contains("AriaLabel=\"Liability allocation settings\"", markup, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(markup, @"_assetAllocation\.DialogOpen = true"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(markup, @"_liabilityAllocation\.DialogOpen = true"));
        Assert.Contains("<CurrencySettingsDialog Title=\"Asset allocation settings\" @bind-Open=\"_assetAllocation.DialogOpen\"", markup, StringComparison.Ordinal);
        Assert.Contains("<CurrencySettingsDialog Title=\"Liability allocation settings\" @bind-Open=\"_liabilityAllocation.DialogOpen\"", markup, StringComparison.Ordinal);
        Assert.Contains("OnApply=\"ApplyAssetAllocationCurrencyAsync\"", markup, StringComparison.Ordinal);
        Assert.Contains("OnApply=\"ApplyLiabilityAllocationCurrencyAsync\"", markup, StringComparison.Ordinal);
        // Each well is formatted and named in its own currency.
        Assert.Contains("AssetsFormat=\"AssetAllocationFormat\"", markup, StringComparison.Ordinal);
        Assert.Contains("LiabilitiesFormat=\"LiabilityAllocationFormat\"", markup, StringComparison.Ordinal);
        Assert.Contains("AssetsAriaLabel=\"@($\"Asset allocation in {ShownAssetAllocationCurrency}\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("LiabilitiesAriaLabel=\"@($\"Liability allocation in {ShownLiabilityAllocationCurrency}\")\"", markup, StringComparison.Ordinal);
    }

    private static string Between(string source, string start, string end)
    {
        var from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"FinanceDashboard.razor.cs no longer contains '{start}'.");
        var to = source.IndexOf(end, from, StringComparison.Ordinal);
        return to < 0 ? source[from..] : source[from..to];
    }

    private static string CodeBehind() =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "FinanceDashboard.razor.cs"));

    private static string Markup() =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "FinanceDashboard.razor"));
}
