using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The allocation donuts' currency (Odyssey Design System · Dashboard · AllocationCard): a settings button in each
/// well opens one currency setting, kept in the <c>home-page</c> page state; any currency but the main one fetches
/// the totals again in it, and only the donuts follow it. The rules live in <see cref="DashboardFigures"/>; the
/// page returns early off the browser, so its wiring is checked in source.
/// </summary>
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
    public void A_failed_fetch_names_both_the_pick_and_the_currency_drawn()
    {
        Assert.Equal("Couldn’t load the allocation in EUR. Showing it in NOK.",
            DashboardFigures.AllocationFallbackMessage("EUR", "NOK"));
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
        var both = Between(source, "private async Task LoadTotalsAndAllocationAsync()", "// The reconstructed series");
        var announce = Between(source, "private void AnnounceAllocationFallback()", "// Raised by the dialog");

        // The first load fetches both side by side, then announces once both have settled.
        Assert.Contains("var totalsTask = LoadTotalsAndAllocationAsync();", accounts, StringComparison.Ordinal);
        Assert.Contains("await Task.WhenAll(LoadTotalsAsync(), LoadAllocationAsync());", both, StringComparison.Ordinal);
        Assert.True(
            both.IndexOf("AnnounceAllocationFallback();", StringComparison.Ordinal) >
            both.IndexOf("await Task.WhenAll(", StringComparison.Ordinal),
            "The first load must announce after both fetches settle.");

        // Said once: the failure is cleared when announced, and a main-currency pick clears it too.
        Assert.Contains("DashboardFigures.AllocationFallbackToAnnounce(_unannouncedAllocationFailure, _totals)", announce, StringComparison.Ordinal);
        Assert.Contains("_unannouncedAllocationFailure = null;", announce, StringComparison.Ordinal);
        Assert.Contains("DashboardFigures.AllocationFallbackMessage(code, _mainCurrencyCode)", announce, StringComparison.Ordinal);
    }

    [Fact]
    public void The_allocation_is_fetched_in_its_own_currency_and_the_header_keeps_the_main_one()
    {
        var source = CodeBehind();
        var load = Between(source, "private async Task LoadAllocationAsync()", "// Raised by the dialog");

        // The main currency needs no second call: the header's totals are already in it.
        Assert.Contains("if (_allocationCurrencyCode is not { } code)", load, StringComparison.Ordinal);
        Assert.Contains("Accounts.GetTotalsAsync(code)", load, StringComparison.Ordinal);
        Assert.Contains("version != _allocationRequest", load, StringComparison.Ordinal);
        Assert.Contains("Accounts.GetTotalsAsync(_mainCurrencyCode)", source, StringComparison.Ordinal);
        Assert.Contains("private decimal? NetWorth => _totals?.NetWorth;", source, StringComparison.Ordinal);
        // A failed fetch is said, and the pick (a setting) stays.
        Assert.Contains("_unannouncedAllocationFailure = _allocationTotals is null ? code : null;", load, StringComparison.Ordinal);
        Assert.Contains("AnnounceAllocationFallback();", load, StringComparison.Ordinal);
        Assert.DoesNotContain("_allocationCurrencyCode =", load, StringComparison.Ordinal);
        // Drawn and formatted through the rules tested below.
        Assert.Contains("DashboardFigures.ShownAllocation(_allocationTotals, _totals)", source, StringComparison.Ordinal);
        Assert.Contains("DashboardFigures.AllocationCurrency(ShownAllocation, _mainCurrencyCode)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void The_allocation_currency_is_kept_with_the_rest_of_the_page_state()
    {
        var source = CodeBehind();
        var save = Between(source, "private void SavePageState()", "});");
        var apply = Between(source, "private async Task ApplyAllocationCurrencyAsync", "// The donuts' totals");

        Assert.Contains("AllocationCurrencyCode = _allocationCurrencyCode", save, StringComparison.Ordinal);
        Assert.Contains("NetWorthRange = _range", save, StringComparison.Ordinal);
        Assert.Contains("DashboardFigures.KeptCurrency(code, _currencyOptions, _mainCurrencyCode)", apply, StringComparison.Ordinal);
        Assert.Contains("SavePageState();", apply, StringComparison.Ordinal);
        Assert.Contains("keptAllocationCurrency = kept.AllocationCurrencyCode;", source, StringComparison.Ordinal);
        Assert.Contains(
            "_allocationCurrencyCode = DashboardFigures.KeptCurrency(keptAllocation, _currencyOptions, _mainCurrencyCode);",
            source, StringComparison.Ordinal);
        // Only one place writes the page state, so no surface's save can drop another's setting.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(source, @"PageState\.QueueSave\("));
    }

    [Fact]
    public void Each_allocation_well_has_a_named_settings_button_that_opens_the_one_currency_dialog()
    {
        var markup = Markup();

        Assert.Contains("AriaLabel=\"Asset allocation settings\"", markup, StringComparison.Ordinal);
        Assert.Contains("AriaLabel=\"Liability allocation settings\"", markup, StringComparison.Ordinal);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(markup, @"_allocationDialogOpen = true").Count);
        Assert.Contains("<CurrencySettingsDialog Title=\"Allocation settings\" @bind-Open=\"_allocationDialogOpen\"", markup, StringComparison.Ordinal);
        Assert.Contains("OnApply=\"ApplyAllocationCurrencyAsync\"", markup, StringComparison.Ordinal);
        Assert.Contains("AssetsAriaLabel=\"@($\"Asset allocation in {ShownAllocationCurrency}\")\"", markup, StringComparison.Ordinal);
    }

    private static string Between(string source, string start, string end)
    {
        var from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"Home.razor.cs no longer contains '{start}'.");
        var to = source.IndexOf(end, from, StringComparison.Ordinal);
        return to < 0 ? source[from..] : source[from..to];
    }

    private static string CodeBehind() =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "Home.razor.cs"));

    private static string Markup() =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "Home.razor"));
}
