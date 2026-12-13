using System.Text.Json;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The net-worth chart's currency and info button (Odyssey Design System · Dashboard · NetWorthChart): the
/// reader picks the currency in the chart's settings, it is kept in the <c>home-page</c> page state, only the
/// chart follows it, and the caption and disclosure notes sit behind an info button left of the settings.
/// The page returns early off the browser, so its wiring is checked in source and its rule in
/// <see cref="DashboardFigures.KeptCurrency"/>.
/// </summary>
[Trait("Category", "SourceLint")]
public class DashboardNetWorthCurrencyTests
{
    private static readonly IReadOnlyList<OdsOption> Options =
        [new OdsOption("NOK", "Norwegian krone"), new OdsOption("EUR", "Euro"), new OdsOption("USD", "US dollar")];

    [Theory]
    [InlineData("EUR", "EUR")]
    [InlineData("eur", "EUR")]
    [InlineData("NOK", null)]
    [InlineData("nok", null)]
    [InlineData("XAU", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_kept_code_is_an_active_currency_other_than_the_main_one_or_follows_the_main_one(string? kept, string? expected)
    {
        Assert.Equal(expected, DashboardFigures.KeptCurrency(kept, Options, "NOK"));
    }

    [Fact]
    public void With_no_currency_options_every_kept_code_follows_the_main_currency()
    {
        Assert.Null(DashboardFigures.KeptCurrency("EUR", [], "NOK"));
    }

    [Fact]
    public void The_page_state_round_trips_every_currency_and_an_older_state_reads_as_the_main_currency()
    {
        var json = JsonSerializer.Serialize(new HomePageState
        {
            NetWorthRange = NetWorthRange.Default,
            NetWorthCurrencyCode = "EUR",
            AssetAllocationCurrencyCode = "USD",
            LiabilityAllocationCurrencyCode = "SEK",
        });
        var read = JsonSerializer.Deserialize<HomePageState>(json)!;
        Assert.Equal("EUR", read.NetWorthCurrencyCode);
        Assert.Equal("USD", read.AssetAllocationCurrencyCode);
        Assert.Equal("SEK", read.LiabilityAllocationCurrencyCode);

        var older = JsonSerializer.Deserialize<HomePageState>(JsonSerializer.Serialize(new { NetWorthRange = NetWorthRange.Default }))!;
        Assert.Null(older.NetWorthCurrencyCode);
        Assert.Null(older.AssetAllocationCurrencyCode);
        Assert.Null(older.LiabilityAllocationCurrencyCode);
    }

    [Fact]
    public void The_history_is_requested_in_the_chart_currency_while_the_totals_stay_in_the_main_one()
    {
        var source = CodeBehind();

        Assert.Contains("var currency = ChartCurrency;", source, StringComparison.Ordinal);
        Assert.Contains("Accounts.GetNetWorthHistoryAsync(currency, interval, from, to)", source, StringComparison.Ordinal);
        Assert.Contains("_historyCurrencyCode = currency;", source, StringComparison.Ordinal);
        Assert.Contains("Accounts.GetTotalsAsync(_mainCurrencyCode)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void The_chart_formats_in_the_currency_its_series_was_requested_in()
    {
        var markup = Markup();
        var source = CodeBehind();

        Assert.Contains("Format=\"FormatChartMoney\"", markup, StringComparison.Ordinal);
        Assert.Contains("DashboardFigures.AxisLabel(v, HistoryCurrency)", source, StringComparison.Ordinal);
        Assert.Contains("ChartInterval, HistoryCurrency, ChartIsAccountsOnly", source, StringComparison.Ordinal);
        Assert.Contains("CompositionNote(_history, FormatChartMoney)", source, StringComparison.Ordinal);
        // The header keeps the main currency; each allocation well has a currency of its own.
        Assert.Contains("FormatIn(ShownAssetAllocationCurrency, value)", source, StringComparison.Ordinal);
        Assert.Contains("FormatIn(ShownLiabilityAllocationCurrency, value)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void The_settings_dialog_offers_the_currency_and_the_choice_is_saved_with_the_range()
    {
        var markup = Markup();
        var source = CodeBehind();

        Assert.Contains("BaseCurrency=\"@ChartCurrency\"", markup, StringComparison.Ordinal);
        Assert.Contains("OnApplyBaseCurrency=\"ApplyChartCurrency\"", markup, StringComparison.Ordinal);
        Assert.Contains("BaseCurrencyHelp=\"Net worth is shown in this currency.\"", markup, StringComparison.Ordinal);
        var save = source[source.IndexOf("private void SavePageState()", StringComparison.Ordinal)..];
        save = save[..save.IndexOf("});", StringComparison.Ordinal)];
        Assert.Contains("NetWorthCurrencyCode = _chartCurrencyCode", save, StringComparison.Ordinal);
        Assert.Contains("SavePageState();", Between(source, "private async Task ApplyRangeAsync", "private void SavePageState()"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_caption_and_notes_sit_behind_an_info_button_left_of_the_settings_that_describes_itself()
    {
        var markup = Markup();
        var controls = markup[markup.IndexOf("<ControlsEnd>", StringComparison.Ordinal)..markup.IndexOf("</ControlsEnd>", StringComparison.Ordinal)];

        Assert.DoesNotContain("<Sub>", markup, StringComparison.Ordinal);
        Assert.Contains("<OdsTooltip Label=\"@ChartAboutText\" ShowOnClick=\"true\">", controls, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"@ChartAboutId\"", controls, StringComparison.Ordinal);
        Assert.Contains("<span class=\"odc-sr-only\" id=\"@ChartAboutId\">@ChartAboutText</span>", controls, StringComparison.Ordinal);
        Assert.True(
            controls.IndexOf("AriaLabel=\"About this chart\"", StringComparison.Ordinal)
            < controls.IndexOf("AriaLabel=\"Chart settings\"", StringComparison.Ordinal),
            "The info button sits left of the settings button.");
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
