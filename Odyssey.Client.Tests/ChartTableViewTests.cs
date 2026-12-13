using System.Globalization;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Pages.Finance.Instruments;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The table view the design system added to its history charts (ChartSettingsDialog View and Subject,
/// TermHistoryChart / StepChart / LineChart <c>view</c> · <c>showPlot</c> · <c>children</c>, the net-worth table):
/// the dialog's new groups and subtitle, the table's rows, columns, dashes, sort and note, the relaxed picker rules,
/// and the finance cards' table caps naming the server's constants.
/// </summary>
public class ChartTableViewTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }

    /// <summary>A sortable header's label, without the sort glyph's ligature.</summary>
    private static string Header(AngleSharp.Dom.IElement th) =>
        (th.QuerySelector("button > span") ?? th).TextContent.Trim();

    private static string One(decimal n) => n.ToString("0.0", CultureInfo.InvariantCulture);

    private static OdsTermHistorySeries S(string key, string label, string group, string? unit, params (int Month, decimal? Value)[] points) => new()
    {
        Key = key,
        Label = label,
        Group = group,
        Unit = unit,
        TableFormat = One,
        Format = n => $"{One(n)} {unit}",
        Points = [.. points.Select(p => new OdsStepPoint(new DateOnly(2026, p.Month, 1), p.Value))],
    };

    private static readonly IReadOnlyList<OdsTermHistorySeries> Weather =
    [
        S("temp", "Mean temperature", "c", "°C", (1, -2m), (2, 1m), (3, 4m)),
        S("high", "High", "c", "°C", (1, 3m), (3, 9m)),
        S("precip", "Precipitation", "mm", "mm", (2, 40m), (3, 12m)),
    ];

    private static IRenderedComponent<OdsTermHistoryChart> Chart(
        BunitContext ctx, OdsChartView view, IReadOnlyList<string> selected, bool anyMix = true) =>
        ctx.Render<OdsTermHistoryChart>(p => p
            .Add(c => c.Series, Weather)
            .Add(c => c.AllowEmpty, true)
            .Add(c => c.View, view)
            .Add(c => c.TableAnyMix, anyMix)
            .Add(c => c.TextEquivalentLabel, "Month")
            .Add(c => c.PeriodFormat, d => d.ToString("MMMM yyyy", CultureInfo.InvariantCulture))
            .Add(c => c.DefaultSelected, selected)
            .Add(c => c.Now, Now));

    // ── OdsTermHistoryChart ──

    [Fact]
    public async Task Table_view_replaces_the_plot_with_a_row_per_period_newest_first_and_a_column_per_pick()
    {
        await using var ctx = NewContext();
        var cut = Chart(ctx, OdsChartView.Table, ["precip", "temp"]);

        Assert.Empty(cut.FindAll(".odc-lc-plot"));
        Assert.Empty(cut.FindAll(".odc-sc-legend"));
        var table = cut.Find(".odc-thc-scroll table.odc-table");
        // Columns follow the series order, not the pick order; the unit keeps its own case in the header.
        var headers = table.QuerySelectorAll("thead th").Select(Header).ToList();
        Assert.Equal("Month", headers[0]);
        Assert.Equal("Mean temperature (°C)", headers[1]);
        Assert.Equal("Precipitation (mm)", headers[2]);
        Assert.NotNull(table.QuerySelector("thead .odc-thc-unit"));
        var rows = table.QuerySelectorAll("tbody tr");
        Assert.Equal(3, rows.Length);
        Assert.Equal("March 2026", rows[0].QuerySelector("th[scope=row]")!.TextContent.Trim());
        Assert.Equal("4.0", rows[0].QuerySelectorAll("td")[0].TextContent.Trim());
        // January has no precipitation: an em dash, never zero — hidden from a screen reader, which hears "No value".
        var missing = rows[2].QuerySelectorAll("td")[1];
        Assert.Equal("—", missing.QuerySelector("[aria-hidden=true]")!.TextContent.Trim());
        Assert.Equal("No value", missing.QuerySelector(".sr-only")!.TextContent.Trim());
        Assert.Null(missing.QuerySelector("[aria-label]"));
        Assert.Equal("Mean temperature, Precipitation by month", table.QuerySelector("caption")!.TextContent.Trim());
        Assert.NotNull(cut.Find("nav.odc-pager[aria-label='Table pages']"));
    }

    [Fact]
    public async Task Chart_and_table_draws_the_first_picks_unit_and_names_the_rest_as_table_only()
    {
        await using var ctx = NewContext();
        var cut = Chart(ctx, OdsChartView.Both, ["temp", "precip", "high"]);

        Assert.NotNull(cut.Find(".odc-lc-plot"));
        Assert.Equal(2, cut.FindAll(".odc-sc-leg").Count);
        Assert.Equal(
            "Precipitation is in the table only: the chart draws one unit at a time, up to 4 lines.",
            cut.Find(".odc-thc-note").TextContent.Trim());
        Assert.Equal(4, cut.FindAll(".odc-thc-scroll thead th").Count);
    }

    [Fact]
    public async Task Back_in_chart_the_kept_picks_read_by_the_chart_rules()
    {
        await using var ctx = NewContext();
        var cut = Chart(ctx, OdsChartView.Chart, ["temp", "precip", "high"]);

        Assert.Empty(cut.FindAll(".odc-thc-table"));
        Assert.Equal(2, cut.FindAll(".odc-sc-leg").Count);
    }

    [Fact]
    public async Task Without_any_mix_a_table_keeps_the_chart_rules()
    {
        await using var ctx = NewContext();
        var cut = Chart(ctx, OdsChartView.Table, ["temp", "precip"], anyMix: false);

        Assert.Equal(2, cut.FindAll(".odc-thc-scroll thead th").Count);
    }

    [Fact]
    public async Task Sorting_a_value_column_puts_the_highest_first_and_the_dashes_last()
    {
        await using var ctx = NewContext();
        var cut = Chart(ctx, OdsChartView.Table, ["temp", "precip"]);

        cut.FindAll(".odc-thc-scroll thead th button")[2].Click();

        var cells = cut.FindAll(".odc-thc-scroll tbody tr").Select(r => Visible(r.QuerySelectorAll("td")[1])).ToList();
        Assert.Equal(["40.0", "12.0", "—"], cells);
    }

    [Fact]
    public void Rows_join_every_line_on_its_period()
    {
        var rows = OdsTermHistoryChart.TableRows(Weather, new OdsTableSort(OdsTermHistoryChart.DateKey, OdsSortDirection.Asc));

        Assert.Equal([new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1), new DateOnly(2026, 3, 1)], rows.Select(r => r.Date));
        Assert.Equal(3, rows[2].Values.Count);
        Assert.False(rows[0].Values.ContainsKey("precip"));
    }

    [Fact]
    public void With_a_table_any_mix_is_picked_up_to_the_table_cap()
    {
        Assert.Equal(["temp", "precip"], OdsTermHistoryChart.NextFreeSelection(["temp"], ["temp", "precip"], tableCap: 32));
        Assert.Equal(["temp", "precip"], OdsTermHistoryChart.NextFreeSelection(["temp", "precip"], ["temp", "precip", "high"], tableCap: 2));
        Assert.Equal(["temp"], OdsTermHistoryChart.NextFreeSelection(["temp"], [], tableCap: 32));
        Assert.Empty(OdsTermHistoryChart.NextFreeSelection(["temp"], [], tableCap: 32, allowEmpty: true));
    }

    // ── OdsStepChart / OdsLineChart ──

    [Fact]
    public void A_step_chart_without_its_plot_keeps_the_head_and_its_child_content()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Title, "Rent")
            .Add(c => c.Series, [new OdsStepPoint(new DateOnly(2026, 1, 1), 10m)])
            .Add(c => c.TextEquivalent, true)
            .Add(c => c.ShowPlot, false)
            .Add(c => c.Now, Now)
            .AddChildContent("<div class=\"host-table\"></div>"));

        Assert.NotNull(cut.Find(".odc-lc-head"));
        Assert.NotNull(cut.Find(".host-table"));
        Assert.Empty(cut.FindAll(".odc-lc-plot"));
        Assert.Empty(cut.FindAll(".odc-sr-only table"));
    }

    [Fact]
    public void A_line_chart_puts_its_child_content_under_the_plot()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsLineChart>(p => p
            .Add(c => c.Title, "Net worth")
            .Add(c => c.Series, [new OdsLinePoint("Jan", 1m, OdsLinePointKind.Normal), new OdsLinePoint("Feb", 2m, OdsLinePointKind.Normal)])
            .AddChildContent("<div class=\"host-table\"></div>"));

        Assert.NotNull(cut.Find(".odc-lc-plot"));
        Assert.NotNull(cut.Find(".host-table"));
    }

    // ── OdsChartSettingsDialog: Subject and View ──

    public sealed class DialogHost : ComponentBase
    {
        [Parameter] public List<string> Calls { get; set; } = [];
        [Parameter] public string? Subject { get; set; }
        [Parameter] public OdsChartView? View { get; set; }
        [Parameter] public string? BaseCurrency { get; set; }
        [Parameter] public ExchangeRateHistoryInterval? Interval { get; set; }
        [Parameter] public OdsStepScale? Scale { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<OdsChartSettingsDialog>(2);
            builder.AddComponentParameter(3, nameof(OdsChartSettingsDialog.Open), true);
            builder.AddComponentParameter(4, nameof(OdsChartSettingsDialog.Title), "Weather history chart");
            builder.AddComponentParameter(5, nameof(OdsChartSettingsDialog.Value), new NetWorthRange(NetWorthRangePreset.TwelveMonths));
            builder.AddComponentParameter(6, nameof(OdsChartSettingsDialog.MaxDate), Now);
            builder.AddComponentParameter(7, nameof(OdsChartSettingsDialog.Subject), Subject);
            builder.AddComponentParameter(8, nameof(OdsChartSettingsDialog.SubjectLabel), "Weather point");
            builder.AddComponentParameter(9, nameof(OdsChartSettingsDialog.SubjectNoun), "weather point");
            builder.AddComponentParameter(10, nameof(OdsChartSettingsDialog.SubjectOptions),
                (IReadOnlyList<OdsOption>)[new OdsOption("a", "Bergen"), new OdsOption("b", "Oslo")]);
            builder.AddComponentParameter(11, nameof(OdsChartSettingsDialog.View), View);
            builder.AddComponentParameter(12, nameof(OdsChartSettingsDialog.BaseCurrency), BaseCurrency);
            builder.AddComponentParameter(13, nameof(OdsChartSettingsDialog.Interval), Interval);
            builder.AddComponentParameter(14, nameof(OdsChartSettingsDialog.Scale), Scale);
            builder.AddComponentParameter(15, nameof(OdsChartSettingsDialog.OnApplySubject),
                EventCallback.Factory.Create<string>(this, s => Calls.Add($"subject:{s}")));
            builder.AddComponentParameter(16, nameof(OdsChartSettingsDialog.OnApplyView),
                EventCallback.Factory.Create<OdsChartView>(this, v => Calls.Add($"view:{v}")));
            builder.AddComponentParameter(17, nameof(OdsChartSettingsDialog.OnApplyInterval),
                EventCallback.Factory.Create<ExchangeRateHistoryInterval>(this, i => Calls.Add($"interval:{i}")));
            builder.AddComponentParameter(18, nameof(OdsChartSettingsDialog.OnApplyScale),
                EventCallback.Factory.Create<OdsStepScale>(this, s => Calls.Add($"scale:{s}")));
            builder.AddComponentParameter(19, nameof(OdsChartSettingsDialog.OnApply),
                EventCallback.Factory.Create<NetWorthRange>(this, _ => Calls.Add("range")));
            builder.CloseComponent();
        }
    }

    [Fact]
    public async Task The_subject_leads_and_the_view_follows_the_resolution_and_apply_hands_both_back_in_order()
    {
        await using var ctx = NewContext();
        var calls = new List<string>();
        var cut = ctx.Render<DialogHost>(p => p
            .Add(h => h.Calls, calls)
            .Add(h => h.Subject, "a")
            .Add(h => h.View, OdsChartView.Chart)
            .Add(h => h.Interval, ExchangeRateHistoryInterval.Weekly));

        Assert.Contains("Choose the weather point, the period, the resolution and what the card shows.", cut.Markup);
        var legends = cut.FindAll("fieldset.odc-radiofield legend").Select(l => l.TextContent.Trim()).ToList();
        Assert.Equal(["Date range", "Resolution", "View"], legends);
        Assert.Contains("Weather point", cut.Markup);

        cut.Find($"input[type=radio][value={nameof(OdsChartView.Both)}]").Change(true);
        cut.FindAll("button").First(b => b.TextContent.Trim().EndsWith("Apply", StringComparison.Ordinal)).Click();

        Assert.Equal(["subject:a", "interval:Weekly", "view:Both", "range"], calls);
    }

    [Fact]
    public async Task A_currency_card_with_a_view_names_every_group_in_its_subtitle()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<DialogHost>(p => p
            .Add(h => h.View, OdsChartView.Table)
            .Add(h => h.BaseCurrency, "NOK")
            .Add(h => h.Interval, ExchangeRateHistoryInterval.Weekly)
            .Add(h => h.Scale, OdsStepScale.Auto));

        Assert.Contains("Choose the currency, the period, the resolution, what the card shows and how the chart reads.", cut.Markup);
    }

    // ── The finance cards' table caps and period labels ──

    [Fact]
    public void A_table_asks_the_exchange_rate_history_for_up_to_the_servers_cap_and_the_chart_for_the_palette()
    {
        var picks = Enumerable.Range(0, 40).Select(i => $"C{i:00}").Prepend("NOK").ToList();

        Assert.Equal(OdsTermHistoryChart.DefaultPalette.Count, ExchangeRateHistoryCard.RequestCodes(picks, "NOK", OdsChartView.Chart).Count);
        var table = ExchangeRateHistoryCard.RequestCodes(picks, "NOK", OdsChartView.Table);
        Assert.Equal(ExchangeRateHistoryQuery.MaxCurrencies, table.Count);
        Assert.DoesNotContain("NOK", table);
    }

    [Fact]
    public void A_table_asks_the_instrument_price_history_for_up_to_the_servers_cap()
    {
        var picks = Enumerable.Range(0, 40).Select(_ => Guid.NewGuid().ToString()).ToList();

        Assert.Equal(OdsTermHistoryChart.DefaultPalette.Count, InstrumentPriceHistoryCard.RequestIds(picks, OdsChartView.Chart).Count);
        Assert.Equal(InstrumentPriceHistoryQuery.MaxInstruments, InstrumentPriceHistoryCard.RequestIds(picks, OdsChartView.Both).Count);
    }

    [Theory]
    [InlineData(ExchangeRateHistoryInterval.Daily, "Date", "Tue, 3 Nov 2026")]
    [InlineData(ExchangeRateHistoryInterval.Weekly, "Week ending", "3 Nov 2026")]
    [InlineData(ExchangeRateHistoryInterval.Monthly, "Month", "November 2026")]
    [InlineData(ExchangeRateHistoryInterval.Yearly, "Year", "2026")]
    public void A_finance_period_is_named_by_its_resolution(ExchangeRateHistoryInterval interval, string label, string text)
    {
        Assert.Equal(label, OdsHistoryChartCard.FinancePeriodLabelFor(interval));
        Assert.Equal(text, OdsHistoryChartCard.PeriodTextFor(new DateOnly(2026, 11, 3), interval));
    }

    // ── NetWorthTable ──

    private static NetWorthHistoryPoint Point(DateOnly date, decimal net, int unconverted = 0) => new()
    {
        Date = date,
        TotalAssets = net + 100m,
        TotalLiabilities = 100m,
        NetWorth = net,
        UnconvertedAccountCount = unconverted,
        RevaluedAccountCount = 0,
        ContributingAccountCount = 1,
    };

    [Theory]
    [InlineData(2026, 9, 1, NetWorthInterval.Monthly, "August 2026")]
    [InlineData(2026, 9, 14, NetWorthInterval.Monthly, "September 2026 (to date)")]
    [InlineData(2026, 7, 1, NetWorthInterval.Quarterly, "Q2 2026")]
    [InlineData(2026, 8, 20, NetWorthInterval.Quarterly, "Q3 2026 (to date)")]
    [InlineData(2026, 1, 1, NetWorthInterval.Yearly, "2025")]
    public void A_net_worth_row_names_the_period_its_point_closes(int y, int m, int d, NetWorthInterval interval, string expected) =>
        Assert.Equal(expected, NetWorthTable.PeriodText(new DateOnly(y, m, d), interval));

    [Fact]
    public async Task The_net_worth_table_renders_a_row_per_point_newest_first_with_the_currency_in_the_headers()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<NetWorthTable>(p => p
            .Add(c => c.Points, [Point(new DateOnly(2026, 8, 1), 1000m), Point(new DateOnly(2026, 9, 1), 1200m, unconverted: 1)])
            .Add(c => c.Interval, NetWorthInterval.Monthly)
            .Add(c => c.Currency, "NOK")
            .Add(c => c.Format, n => n.ToString("0.00", CultureInfo.InvariantCulture)));

        var headers = cut.FindAll("thead th").Select(Header).ToList();
        Assert.Equal(["Month", "Net worth (NOK)", "Assets (NOK)", "Liabilities (NOK)", "State"], headers);
        var rows = cut.FindAll("tbody tr");
        Assert.Equal("August 2026", rows[0].QuerySelector("th")!.TextContent.Trim());
        Assert.Equal("1200.00", rows[0].QuerySelectorAll("td")[0].TextContent.Trim());
        Assert.Equal("Understated", rows[0].QuerySelectorAll("td")[3].TextContent.Trim());
        Assert.NotNull(cut.Find("nav.odc-pager[aria-label='Net worth table pages']"));
    }

    /// <summary>A cell's text as it is seen: a missing value's dash without its screen-reader words.</summary>
    private static string Visible(AngleSharp.Dom.IElement cell) =>
        (cell.QuerySelector("[aria-hidden=true]") ?? cell).TextContent.Trim();
}
