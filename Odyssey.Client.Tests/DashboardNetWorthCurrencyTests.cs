using System.Text.Json;
using Bunit;
using Moq;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;
using Xunit;
using static Odyssey.Client.Tests.FinanceDashboardHarness;

namespace Odyssey.Client.Tests;

/// <summary>
/// The net-worth chart's currency and info button (Odyssey Design System · Dashboard · NetWorthChart): the
/// reader picks the currency in the chart's settings, it is kept in the <c>home-page</c> page state, only the
/// chart follows it, and the caption and disclosure notes sit behind an info button left of the settings.
/// The rule is tested in <see cref="DashboardFigures.KeptCurrency"/>; the page's wiring is rendered through
/// <see cref="FinanceDashboardHarness"/>.
/// </summary>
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
    public async Task The_history_is_requested_in_the_chart_currency_while_the_totals_stay_in_the_main_one()
    {
        await using var harness = new Harness();
        harness.Answer("NOK", success: true);
        var page = harness.Render();

        await ApplyChartAsync(page, "EUR", NetWorthRange.Default);
        harness.Accounts.Verify(a => a.GetNetWorthHistoryAsync("EUR", It.IsAny<NetWorthInterval?>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()), Times.Once);

        // Only the chart follows the pick: the header's totals are fetched in the main currency.
        await page.InvokeAsync(() => Call(page.Instance, "LoadTotalsAndAllocationAsync"));
        harness.Accounts.Verify(a => a.GetTotalsAsync("NOK", It.IsAny<CancellationToken>()), Times.Once);
        harness.Accounts.Verify(a => a.GetTotalsAsync("EUR", It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task The_chart_formats_in_the_currency_its_series_was_requested_in()
    {
        await using var harness = new Harness();
        var page = harness.Render();
        Assert.Contains("NOK", Chart(page).Format(1234m), StringComparison.Ordinal);

        await ApplyChartAsync(page, "EUR", NetWorthRange.Default);

        var chart = Chart(page);
        Assert.Contains("EUR", chart.Format(1234m), StringComparison.Ordinal);
        Assert.Contains("EUR", chart.AxisFormat!(52000m), StringComparison.Ordinal);

        // The allocation wells keep their own currency (the main one here), not the chart's.
        var assets = Assert.Single(page.FindComponents<OdsAllocationDonuts>(), d => d.Instance.AssetsFormat is not null).Instance;
        var liabilities = Assert.Single(page.FindComponents<OdsAllocationDonuts>(), d => d.Instance.LiabilitiesFormat is not null).Instance;
        Assert.Contains("NOK", assets.AssetsFormat!(1234m, null), StringComparison.Ordinal);
        Assert.Contains("NOK", liabilities.LiabilitiesFormat!(1234m, null), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_settings_dialog_offers_the_currency_and_the_choice_is_saved_with_the_range()
    {
        await using var harness = new Harness();
        var page = harness.Render();

        page.Find("button[aria-label='Chart settings']").Click();
        var dialog = page.FindComponent<OdsChartSettingsDialog>().Instance;
        Assert.True(dialog.Open);
        Assert.Equal("NOK", dialog.BaseCurrency);
        Assert.Equal("Net worth is shown in this currency.", dialog.BaseCurrencyHelp);
        Assert.Equal(["NOK", "EUR", "SEK"], dialog.BaseCurrencyOptions.Select(o => o.Value));

        var range = NetWorthRange.Default;
        await ApplyChartAsync(page, "EUR", range);

        var saved = Assert.Single(harness.Saved);
        Assert.Equal("EUR", saved.NetWorthCurrencyCode);
        Assert.Equal(range, saved.NetWorthRange);
        Assert.Equal("EUR", page.FindComponent<OdsChartSettingsDialog>().Instance.BaseCurrency);
    }

    [Fact]
    public async Task The_caption_and_notes_sit_behind_an_info_button_left_of_the_settings_that_describes_itself()
    {
        await using var harness = new Harness();
        var page = harness.Render();

        Assert.Null(Chart(page).Sub);

        var info = page.Find("button[aria-label='About this chart']");
        var description = page.Find($"#{info.GetAttribute("aria-describedby")}");
        Assert.Contains("odc-sr-only", description.ClassList);
        Assert.False(string.IsNullOrWhiteSpace(description.TextContent));
        Assert.Equal(description.TextContent, page.FindComponents<OdsTooltip>().Single(t => t.Instance.ShowOnClick && t.Instance.Label == description.TextContent).Instance.Label);

        var buttons = page.FindAll("button").Select(b => b.GetAttribute("aria-label")).ToList();
        Assert.True(buttons.IndexOf("About this chart") < buttons.IndexOf("Chart settings"), "The info button sits left of the settings button.");
    }

    private static OdsLineChart Chart(IRenderedComponent<FinanceDashboard> page) => page.FindComponent<OdsLineChart>().Instance;

    /// <summary>What the chart's settings dialog does on Apply: the currency first, then the range.</summary>
    private static async Task ApplyChartAsync(IRenderedComponent<FinanceDashboard> page, string code, NetWorthRange range)
    {
        var dialog = page.FindComponent<OdsChartSettingsDialog>().Instance;
        await page.InvokeAsync(() => dialog.OnApplyBaseCurrency.InvokeAsync(code));
        await page.InvokeAsync(() => dialog.OnApply.InvokeAsync(range));
    }
}
