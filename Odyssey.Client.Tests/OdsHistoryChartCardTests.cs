using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// OdsHistoryChartCard (Odyssey Design System · HistoryChartCard.jsx) on its own, without a host card: the three
/// states, the About note as lines and as one description, the picker's search wording, the text equivalent's first
/// column per resolution, and one OnSettingsChange per Apply carrying every group.
/// </summary>
public class OdsHistoryChartCardTests
{
    private static readonly DateOnly Today = new(2026, 11, 9);

    private static readonly IReadOnlyList<OdsTermHistorySeries> Series =
    [
        new()
        {
            Key = "a",
            Label = "AAA · Alpha",
            Group = "price:NOK",
            Points = [new OdsStepPoint(Today.AddDays(-7), 10m), new OdsStepPoint(Today, 11m)],
        },
    ];

    public sealed class Host : ComponentBase
    {
        [Parameter] public OdsHistoryChartState State { get; set; } = OdsHistoryChartState.Ready;
        [Parameter] public IReadOnlyList<string> AboutLines { get; set; } = [];
        [Parameter] public List<OdsHistoryChartSettings> Applied { get; set; } = [];
        [Parameter] public int Opens { get; set; }
        [Parameter] public OdsChartInterval Interval { get; set; } = OdsChartInterval.Weekly;
        [Parameter] public IReadOnlyList<string>? Selected { get; set; }
        [Parameter] public bool ViewToggle { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudDialogProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<OdsHistoryChartCard>(2);
            builder.AddComponentParameter(3, nameof(OdsHistoryChartCard.State), State);
            builder.AddComponentParameter(4, nameof(OdsHistoryChartCard.Title), "Things");
            builder.AddComponentParameter(5, nameof(OdsHistoryChartCard.ErrorText), "Couldn’t load the things.");
            builder.AddComponentParameter(6, nameof(OdsHistoryChartCard.Series), Series);
            builder.AddComponentParameter(7, nameof(OdsHistoryChartCard.PickerLabel), "Things");
            builder.AddComponentParameter(8, nameof(OdsHistoryChartCard.SearchLabel), "Search things");
            builder.AddComponentParameter(9, nameof(OdsHistoryChartCard.EmptyText), "No matching thing");
            builder.AddComponentParameter(10, nameof(OdsHistoryChartCard.AboutLabel), "About these things");
            builder.AddComponentParameter(11, nameof(OdsHistoryChartCard.AboutLines), AboutLines);
            builder.AddComponentParameter(12, nameof(OdsHistoryChartCard.SettingsLabel), "Things chart settings");
            builder.AddComponentParameter(13, nameof(OdsHistoryChartCard.SettingsTitle), "Things chart");
            builder.AddComponentParameter(14, nameof(OdsHistoryChartCard.BaseCurrency), "NOK");
            builder.AddComponentParameter(15, nameof(OdsHistoryChartCard.BaseOptions),
                (IReadOnlyList<OdsOption>)[new OdsOption("NOK", "Norwegian krone"), new OdsOption("USD", "US Dollar")]);
            builder.AddComponentParameter(16, nameof(OdsHistoryChartCard.MainCurrencyCode), "NOK");
            builder.AddComponentParameter(17, nameof(OdsHistoryChartCard.Interval), Interval);
            builder.AddComponentParameter(18, nameof(OdsHistoryChartCard.MaxDate), Today.ToDateTime(TimeOnly.MinValue));
            builder.AddComponentParameter(19, nameof(OdsHistoryChartCard.OnSettingsChange),
                EventCallback.Factory.Create<OdsHistoryChartSettings>(this, s => Applied.Add(s)));
            builder.AddComponentParameter(20, nameof(OdsHistoryChartCard.OnSettingsOpen),
                EventCallback.Factory.Create(this, () => Opens++));
            builder.AddComponentParameter(21, nameof(OdsHistoryChartCard.DefaultSelected), Selected);
            builder.AddComponentParameter(22, nameof(OdsHistoryChartCard.ViewToggle), ViewToggle);
            builder.CloseComponent();
        }
    }

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }

    [Theory]
    [InlineData(false, "Focus the chart and use the arrow keys to read them one by one.")]
    [InlineData(true, "Choose Table in the chart settings to read them page by page.")]
    public async Task A_dense_chart_always_says_where_its_entries_can_be_read(bool viewToggle, string note)
    {
        // A card without a table still points a screen-reader user somewhere: the chart's own keyboard readout.
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p.Add(h => h.ViewToggle, viewToggle));

        Assert.Equal(note, cut.FindComponent<OdsHistoryChartCard>().Instance.DenseNote);
    }

    [Fact]
    public async Task Loading_shows_a_skeleton_and_keeps_the_live_region()
    {
        await using var ctx = NewContext();

        var cut = ctx.Render<Host>(p => p.Add(h => h.State, OdsHistoryChartState.Loading));

        Assert.NotEmpty(cut.FindAll(".odc-skeleton"));
        Assert.Single(cut.FindAll("[role=status]"));
        Assert.Empty(cut.FindAll(".odc-hcc"));
    }

    [Fact]
    public async Task Error_is_a_card_headed_by_the_title_with_the_error_text_and_retry()
    {
        await using var ctx = NewContext();

        var cut = ctx.Render<Host>(p => p.Add(h => h.State, OdsHistoryChartState.Error));

        Assert.Contains("Things", cut.Markup);
        var alert = cut.Find(".odc-hcc-msg[role=alert]");
        Assert.Contains("Couldn’t load the things.", alert.TextContent);
        Assert.Contains("Retry", alert.QuerySelector("button")!.TextContent);
    }

    [Fact]
    public async Task Ready_is_a_named_focusable_region_with_info_then_settings()
    {
        await using var ctx = NewContext();

        var cut = ctx.Render<Host>(p => p.Add(h => h.AboutLines, (IReadOnlyList<string>)["NOK per 1 unit · weekly", "Source A"]));

        var region = cut.Find(".odc-hcc[role=region]");
        Assert.Equal("Things", region.GetAttribute("aria-label"));
        Assert.Equal("-1", region.GetAttribute("tabindex"));
        var labels = cut.FindAll(".odc-thc-end button").Select(b => b.GetAttribute("aria-label")).ToList();
        Assert.Equal(["About these things", "Things chart settings"], labels);
    }

    [Fact]
    public async Task The_about_note_is_one_line_a_fact_and_described_as_sentences()
    {
        await using var ctx = NewContext();

        var cut = ctx.Render<Host>(p => p.Add(h => h.AboutLines, (IReadOnlyList<string>)["NOK per 1 unit · weekly", "", "Source A."]));

        var info = cut.Find("[aria-label='About these things']");
        Assert.Equal("NOK per 1 unit · weekly. Source A.", cut.Find($"#{info.GetAttribute("aria-describedby")}").TextContent);
    }

    [Fact]
    public async Task One_about_line_reads_as_it_is()
    {
        await using var ctx = NewContext();

        var cut = ctx.Render<Host>(p => p.Add(h => h.AboutLines, (IReadOnlyList<string>)["NOK per 1 unit"]));

        Assert.Equal("NOK per 1 unit", cut.Find("[id^='hcc-about-']").TextContent);
    }

    [Fact]
    public async Task No_about_lines_hide_the_info_button_and_keep_the_settings()
    {
        await using var ctx = NewContext();

        var cut = ctx.Render<Host>();

        Assert.Empty(cut.FindAll("[aria-label='About these things']"));
        Assert.Single(cut.FindAll("[aria-label='Things chart settings']"));
    }

    [Fact]
    public async Task The_picker_carries_the_hosts_search_label_and_empty_text()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>();

        var select = cut.FindComponent<OdsMultiSelect>().Instance;

        Assert.Equal("Search things", select.SearchLabel);
        Assert.Equal("No matching thing", select.EmptyText);
    }

    [Theory]
    [InlineData(OdsChartInterval.Daily, "Date")]
    [InlineData(OdsChartInterval.Weekly, "Week ending")]
    [InlineData(OdsChartInterval.Monthly, "Month ending")]
    [InlineData(OdsChartInterval.Yearly, "Year ending")]
    [InlineData(null, "Date")]
    public void The_text_equivalent_names_what_each_point_closes(OdsChartInterval? interval, string expected) =>
        Assert.Equal(expected, OdsHistoryChartCard.TextEquivalentLabelFor(interval));

    [Theory]
    [InlineData(ExchangeRateHistoryInterval.Daily, OdsChartInterval.Daily)]
    [InlineData(ExchangeRateHistoryInterval.Weekly, OdsChartInterval.Weekly)]
    [InlineData(ExchangeRateHistoryInterval.Monthly, OdsChartInterval.Monthly)]
    [InlineData(ExchangeRateHistoryInterval.Yearly, OdsChartInterval.Yearly)]
    public void A_finance_interval_round_trips_through_the_chart_interval_by_the_same_number(
        ExchangeRateHistoryInterval finance, OdsChartInterval chart)
    {
        Assert.Equal(chart, finance.ToChartInterval());
        Assert.Equal(finance, chart.ToExchangeRateInterval());
        // A kept page state is stored by number: the two must agree on every shared value.
        Assert.Equal((int)finance, (int)chart);
    }

    [Fact]
    public void Hourly_is_never_asked_of_a_finance_read() =>
        Assert.Equal(ExchangeRateHistoryInterval.Daily, OdsChartInterval.Hourly.ToExchangeRateInterval());

    [Fact]
    public async Task Apply_raises_one_settings_change_with_every_group_and_opening_tells_the_host_first()
    {
        await using var ctx = NewContext();
        var applied = new List<OdsHistoryChartSettings>();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Applied, applied));

        cut.Find("[aria-label='Things chart settings']").Click();
        Assert.Equal(1, cut.Instance.Opens);
        Assert.Contains("Things chart", cut.Markup);
        var monthly = cut.FindAll("fieldset.odc-radiofield").Single(f => f.QuerySelector("legend")!.TextContent.Trim() == "Resolution")
            .QuerySelectorAll("input[type=radio]").Single(r => r.GetAttribute("value") == nameof(OdsChartInterval.Monthly));
        monthly.Change(nameof(OdsChartInterval.Monthly));
        await cut.InvokeAsync(() => cut.FindComponent<OdsCurrencySelect>().Instance.ValueChanged.InvokeAsync("USD"));
        cut.FindAll("button").First(b => b.TextContent.Trim().EndsWith("Apply", StringComparison.Ordinal)).Click();

        var settings = Assert.Single(applied);
        Assert.Equal("USD", settings.BaseCurrency);
        Assert.Equal(OdsChartInterval.Monthly, settings.Interval);
        Assert.Equal(OdsStepScale.Auto, settings.Scale);
        Assert.Equal(NetWorthRange.Default, settings.Range);
    }

    [Fact]
    public async Task Apply_with_nothing_changed_hands_back_what_was_in_force()
    {
        await using var ctx = NewContext();
        var applied = new List<OdsHistoryChartSettings>();
        var cut = ctx.Render<Host>(p => p
            .Add(h => h.Applied, applied)
            .Add(h => h.Interval, OdsChartInterval.Yearly));

        cut.Find("[aria-label='Things chart settings']").Click();
        cut.FindAll("button").First(b => b.TextContent.Trim().EndsWith("Apply", StringComparison.Ordinal)).Click();

        Assert.Equal([new OdsHistoryChartSettings(NetWorthRange.Default, OdsStepScale.Auto, "NOK", OdsChartInterval.Yearly)], applied);
    }
}
