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
/// OdsChartSettingsDialog (Odyssey Design System · ChartSettingsDialog.jsx): the draft is seeded
/// on open, a too-short custom span is refused on Apply, and Apply hands back the stored form.
/// </summary>
public class OdsChartSettingsDialogTests
{
    private static readonly DateTime Today = new(2026, 9, 28);

    public sealed class DialogHost : ComponentBase
    {
        [Parameter] public NetWorthRange Value { get; set; } = NetWorthRange.Default;
        [Parameter] public List<NetWorthRange> Applied { get; set; } = [];
        [Parameter] public List<bool> OpenChanges { get; set; } = [];
        [Parameter] public OdsStepScale? Scale { get; set; }
        [Parameter] public bool Open { get; set; } = true;
        [Parameter] public string? BaseCurrency { get; set; }
        [Parameter] public List<string> AppliedBases { get; set; } = [];
        [Parameter] public string? MainCurrency { get; set; } = "NOK";
        [Parameter] public List<string> Calls { get; set; } = [];
        [Parameter] public List<OdsStepScale> AppliedScales { get; set; } = [];
        [Parameter] public ExchangeRateHistoryInterval? Interval { get; set; }
        [Parameter] public List<ExchangeRateHistoryInterval> AppliedIntervals { get; set; } = [];
        [Parameter] public string? BaseCurrencyHelp { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<OdsChartSettingsDialog>(2);
            builder.AddComponentParameter(3, nameof(OdsChartSettingsDialog.Open), Open);
            builder.AddComponentParameter(4, nameof(OdsChartSettingsDialog.Value), Value);
            builder.AddComponentParameter(5, nameof(OdsChartSettingsDialog.MaxDate), Today);
            builder.AddComponentParameter(6, nameof(OdsChartSettingsDialog.OnApply),
                EventCallback.Factory.Create<NetWorthRange>(this, r =>
                {
                    Applied.Add(r);
                    Calls.Add("range");
                }));
            builder.AddComponentParameter(7, nameof(OdsChartSettingsDialog.OpenChanged),
                EventCallback.Factory.Create<bool>(this, o => OpenChanges.Add(o)));
            builder.AddComponentParameter(8, nameof(OdsChartSettingsDialog.Title), "Exchange rates chart");
            builder.AddComponentParameter(9, nameof(OdsChartSettingsDialog.Scale), Scale);
            builder.AddComponentParameter(10, nameof(OdsChartSettingsDialog.OnApplyScale),
                EventCallback.Factory.Create<OdsStepScale>(this, s =>
                {
                    AppliedScales.Add(s);
                    Calls.Add("scale");
                }));
            builder.AddComponentParameter(11, nameof(OdsChartSettingsDialog.BaseCurrency), BaseCurrency);
            builder.AddComponentParameter(12, nameof(OdsChartSettingsDialog.BaseCurrencyOptions),
                (IReadOnlyList<OdsOption>)[new OdsOption("NOK", "Norwegian krone"), new OdsOption("EUR", "Euro")]);
            builder.AddComponentParameter(13, nameof(OdsChartSettingsDialog.MainCurrencyCode), MainCurrency);
            builder.AddComponentParameter(14, nameof(OdsChartSettingsDialog.OnApplyBaseCurrency),
                EventCallback.Factory.Create<string>(this, b =>
                {
                    AppliedBases.Add(b);
                    Calls.Add("base");
                }));
            builder.AddComponentParameter(15, nameof(OdsChartSettingsDialog.Interval), Interval);
            builder.AddComponentParameter(16, nameof(OdsChartSettingsDialog.OnApplyInterval),
                EventCallback.Factory.Create<ExchangeRateHistoryInterval>(this, i =>
                {
                    AppliedIntervals.Add(i);
                    Calls.Add("interval");
                }));
            if (BaseCurrencyHelp is not null)
            {
                builder.AddComponentParameter(17, nameof(OdsChartSettingsDialog.BaseCurrencyHelp), BaseCurrencyHelp);
            }
            builder.CloseComponent();
        }
    }

    private static (BunitContext Ctx, IRenderedComponent<DialogHost> Cut, List<NetWorthRange> Applied, List<bool> OpenChanges) Render(NetWorthRange value)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var applied = new List<NetWorthRange>();
        var openChanges = new List<bool>();
        var cut = ctx.Render<DialogHost>(p => p
            .Add(h => h.Value, value)
            .Add(h => h.Applied, applied)
            .Add(h => h.OpenChanges, openChanges));
        return (ctx, cut, applied, openChanges);
    }

    private static void ClickButton(IRenderedComponent<DialogHost> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Trim().EndsWith(text, StringComparison.OrdinalIgnoreCase)).Click();

    [Fact]
    public async Task A_preset_shows_no_date_fields_and_applies_as_itself()
    {
        var (ctx, cut, applied, openChanges) = Render(new NetWorthRange(NetWorthRangePreset.TwelveMonths));
        await using var _ = ctx;

        Assert.Empty(cut.FindAll(".odc-csd-custom"));
        ClickButton(cut, "Apply");

        Assert.Equal([new NetWorthRange(NetWorthRangePreset.TwelveMonths)], applied);
        Assert.Equal([false], openChanges);
    }

    [Fact]
    public async Task A_custom_range_opens_with_its_dates()
    {
        var (ctx, cut, _, _) = Render(new NetWorthRange(NetWorthRangePreset.Custom, new DateOnly(2024, 1, 1), null));
        await using var _ctx = ctx;

        var dates = cut.Find(".odc-csd-custom");
        Assert.Contains("From", dates.TextContent);
        Assert.Contains("To", dates.TextContent);
        Assert.Contains("Empty runs to today", dates.TextContent);
    }

    [Fact]
    public async Task A_custom_span_shorter_than_a_month_is_refused_on_apply_and_nothing_is_saved()
    {
        var (ctx, cut, applied, openChanges) = Render(
            new NetWorthRange(NetWorthRangePreset.Custom, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 20)));
        await using var _ = ctx;

        Assert.DoesNotContain(NetWorthRange.SpanTooShort, cut.Markup);
        ClickButton(cut, "Apply");

        Assert.Contains(NetWorthRange.SpanTooShort, cut.Markup);
        Assert.Empty(applied);
        Assert.Empty(openChanges);
    }

    [Fact]
    public async Task Cancel_closes_without_applying()
    {
        var (ctx, cut, applied, openChanges) = Render(NetWorthRange.Default);
        await using var _ = ctx;

        ClickButton(cut, "Cancel");

        Assert.Empty(applied);
        Assert.Equal([false], openChanges);
    }

    // ── OdsRadioGroup regression (issue #383 §4, AC 19): the rebuilt fieldset/legend group, as this consumer uses it ──

    [Fact]
    public async Task The_date_range_is_a_labelled_fieldset_of_native_radios_with_the_current_preset_checked()
    {
        var (ctx, cut, _, _) = Render(new NetWorthRange(NetWorthRangePreset.TwelveMonths));
        await using var _ctx = ctx;

        var fieldset = cut.Find("fieldset.odc-radiofield");
        Assert.Equal("Date range", fieldset.QuerySelector("legend")!.TextContent.Trim());
        var radios = fieldset.QuerySelectorAll("input[type=radio]");
        Assert.True(radios.Length >= 2);
        Assert.Single(radios, r => r.HasAttribute("checked"));
        Assert.Equal(nameof(NetWorthRangePreset.TwelveMonths), radios.Single(r => r.HasAttribute("checked")).GetAttribute("value"));
    }

    [Fact]
    public async Task Choosing_custom_by_its_radio_opens_the_dates()
    {
        var (ctx, cut, applied, _) = Render(new NetWorthRange(NetWorthRangePreset.TwelveMonths));
        await using var _ctx = ctx;

        cut.Find($"input[type=radio][value={nameof(NetWorthRangePreset.Custom)}]").Change(true);

        Assert.NotNull(cut.Find(".odc-csd-custom"));
        ClickButton(cut, "Apply");
        Assert.Equal(NetWorthRangePreset.Custom, applied.Single().Preset);
    }

    /// <summary>
    /// Keyboard: native radios sharing one name are one tab stop with arrow-key movement in every browser, so
    /// the group needs no key handling of its own — what is asserted is the shape that guarantees it.
    /// </summary>
    [Fact]
    public async Task The_radios_share_one_name_so_the_browser_gives_them_arrow_key_movement()
    {
        var (ctx, cut, _, _) = Render(new NetWorthRange(NetWorthRangePreset.TwelveMonths));
        await using var _ctx = ctx;

        var names = cut.FindAll("fieldset.odc-radiofield input[type=radio]").Select(r => r.GetAttribute("name")).Distinct().ToList();

        Assert.Single(names);
        Assert.False(string.IsNullOrEmpty(names[0]));
        Assert.Empty(cut.FindAll("fieldset.odc-radiofield input[type=radio][tabindex]"));
    }

    [Fact]
    public async Task The_title_names_the_chart_it_sets()
    {
        var (ctx, cut, _, _) = Render(NetWorthRange.Default);
        await using var _ctx = ctx;

        Assert.Contains("Exchange rates chart", cut.Markup);
        Assert.DoesNotContain("Net worth chart", cut.Markup);
    }

    private static (BunitContext Ctx, IRenderedComponent<DialogHost> Cut, List<NetWorthRange> Applied, List<OdsStepScale> Scales) RenderWithScale(OdsStepScale? scale)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var applied = new List<NetWorthRange>();
        var scales = new List<OdsStepScale>();
        var cut = ctx.Render<DialogHost>(p => p
            .Add(h => h.Value, new NetWorthRange(NetWorthRangePreset.TwelveMonths))
            .Add(h => h.Applied, applied)
            .Add(h => h.Scale, scale)
            .Add(h => h.AppliedScales, scales));
        return (ctx, cut, applied, scales);
    }

    [Fact]
    public async Task Without_a_scale_the_dialog_offers_only_the_date_range()
    {
        var (ctx, cut, applied, scales) = RenderWithScale(null);
        await using var _ = ctx;

        Assert.Single(cut.FindAll("fieldset.odc-radiofield"));
        Assert.Contains("Choose the period the chart covers.", cut.Markup);
        ClickButton(cut, "Apply");

        Assert.Single(applied);
        Assert.Empty(scales);
    }

    [Fact]
    public async Task With_a_scale_a_show_group_opens_on_it_and_apply_hands_back_the_new_choice_with_the_range()
    {
        var (ctx, cut, applied, scales) = RenderWithScale(OdsStepScale.Absolute);
        await using var _ = ctx;

        var show = cut.FindAll("fieldset.odc-radiofield").Single(f => f.QuerySelector("legend")!.TextContent.Trim() == "Show");
        Assert.Contains("and how it reads", cut.Markup);
        Assert.Equal(nameof(OdsStepScale.Absolute), show.QuerySelectorAll("input[type=radio]").Single(r => r.HasAttribute("checked")).GetAttribute("value"));
        Assert.Equal(
            [nameof(OdsStepScale.Auto), nameof(OdsStepScale.Absolute), nameof(OdsStepScale.Indexed)],
            show.QuerySelectorAll("input[type=radio]").Select(r => r.GetAttribute("value")));
        Assert.Contains("Automatic", show.TextContent);
        Assert.Contains("Value for one currency, change when comparing several", show.TextContent);

        show.QuerySelectorAll("input[type=radio]").Single(r => r.GetAttribute("value") == nameof(OdsStepScale.Indexed)).Change(nameof(OdsStepScale.Indexed));
        ClickButton(cut, "Apply");

        Assert.Equal([OdsStepScale.Indexed], scales);
        Assert.Single(applied);
    }

    [Fact]
    public async Task Cancel_discards_the_show_choice()
    {
        var (ctx, cut, applied, scales) = RenderWithScale(OdsStepScale.Auto);
        await using var _ = ctx;

        var show = cut.FindAll("fieldset.odc-radiofield").Single(f => f.QuerySelector("legend")!.TextContent.Trim() == "Show");
        show.QuerySelectorAll("input[type=radio]").Single(r => r.GetAttribute("value") == nameof(OdsStepScale.Indexed)).Change(nameof(OdsStepScale.Indexed));
        ClickButton(cut, "Cancel");

        Assert.Empty(scales);
        Assert.Empty(applied);
    }

    private static AngleSharp.Dom.IElement ShowGroup(IRenderedComponent<DialogHost> cut) =>
        cut.FindAll("fieldset.odc-radiofield").Single(f => f.QuerySelector("legend")!.TextContent.Trim() == "Show");

    private static string? CheckedShow(IRenderedComponent<DialogHost> cut) =>
        ShowGroup(cut).QuerySelectorAll("input[type=radio]").Single(r => r.HasAttribute("checked")).GetAttribute("value");

    [Fact]
    public async Task A_refused_custom_range_hands_back_neither_the_range_nor_the_show_choice()
    {
        var (ctx, cut, applied, scales) = RenderWithScale(OdsStepScale.Auto);
        await using var _ = ctx;
        cut.Render(p => p.Add(h => h.Value,
            new NetWorthRange(NetWorthRangePreset.Custom, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 10))));
        cut.Render(p => p.Add(h => h.Open, false));
        cut.Render(p => p.Add(h => h.Open, true));

        ShowGroup(cut).QuerySelectorAll("input[type=radio]").Single(r => r.GetAttribute("value") == nameof(OdsStepScale.Indexed)).Change(nameof(OdsStepScale.Indexed));
        ClickButton(cut, "Apply");

        Assert.Empty(applied);
        Assert.Empty(scales);
    }

    [Fact]
    public async Task Reopening_after_cancel_shows_the_scale_in_force_not_the_discarded_draft()
    {
        var (ctx, cut, _, scales) = RenderWithScale(OdsStepScale.Absolute);
        await using var _ctx = ctx;

        ShowGroup(cut).QuerySelectorAll("input[type=radio]").Single(r => r.GetAttribute("value") == nameof(OdsStepScale.Indexed)).Change(nameof(OdsStepScale.Indexed));
        ClickButton(cut, "Cancel");
        cut.Render(p => p.Add(h => h.Open, false));
        cut.Render(p => p.Add(h => h.Open, true));

        Assert.Equal(nameof(OdsStepScale.Absolute), CheckedShow(cut));
        Assert.Empty(scales);
    }

    private static (BunitContext Ctx, IRenderedComponent<DialogHost> Cut, List<string> Bases, List<NetWorthRange> Applied) RenderWithBase(string? baseCurrency)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var bases = new List<string>();
        var applied = new List<NetWorthRange>();
        var cut = ctx.Render<DialogHost>(p => p
            .Add(h => h.Value, new NetWorthRange(NetWorthRangePreset.TwelveMonths))
            .Add(h => h.Applied, applied)
            .Add(h => h.Scale, OdsStepScale.Auto)
            .Add(h => h.BaseCurrency, baseCurrency)
            .Add(h => h.AppliedBases, bases));
        return (ctx, cut, bases, applied);
    }

    [Fact]
    public async Task Without_a_base_currency_there_is_no_currency_select_and_none_is_handed_back()
    {
        var (ctx, cut, bases, applied) = RenderWithBase(null);
        await using var _ = ctx;

        Assert.Empty(cut.FindComponents<OdsCurrencySelect>());
        ClickButton(cut, "Apply");

        Assert.Single(applied);
        Assert.Empty(bases);
    }

    [Fact]
    public async Task A_base_currency_opens_on_the_one_in_force_names_the_main_currency_and_apply_hands_back_the_new_one()
    {
        var (ctx, cut, bases, applied) = RenderWithBase("NOK");
        await using var _ = ctx;

        var select = cut.FindComponent<OdsCurrencySelect>();
        Assert.Equal("Base currency", select.Instance.Label);
        Assert.Equal("NOK", select.Instance.Value);
        Assert.Contains("Defaults to your main currency (NOK).", select.Instance.Help);
        Assert.Contains("Choose the currency, the period and how the chart reads.", cut.Markup);

        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync("EUR"));
        ClickButton(cut, "Apply");

        Assert.Equal(["EUR"], bases);
        Assert.Single(applied);
    }

    [Fact]
    public async Task Cancel_discards_a_new_base_currency()
    {
        var (ctx, cut, bases, applied) = RenderWithBase("NOK");
        await using var _ = ctx;

        var select = cut.FindComponent<OdsCurrencySelect>();
        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync("EUR"));
        ClickButton(cut, "Cancel");
        cut.Render(p => p.Add(h => h.Open, false));
        cut.Render(p => p.Add(h => h.Open, true));

        Assert.Empty(bases);
        Assert.Empty(applied);
        Assert.Equal("NOK", cut.FindComponent<OdsCurrencySelect>().Instance.Value);
    }

    [Fact]
    public async Task Apply_hands_back_the_base_then_the_show_choice_then_the_range()
    {
        var ctx = new BunitContext();
        await using var _ = ctx;
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var calls = new List<string>();
        var cut = ctx.Render<DialogHost>(p => p
            .Add(h => h.Scale, OdsStepScale.Auto)
            .Add(h => h.BaseCurrency, "NOK")
            .Add(h => h.Calls, calls));

        ClickButton(cut, "Apply");

        // The card saves and fetches on the range, so the base and Show must already be in.
        Assert.Equal(["base", "scale", "range"], calls);
    }

    [Fact]
    public async Task Apply_hands_back_the_base_then_the_resolution_then_the_show_choice_then_the_range()
    {
        var ctx = new BunitContext();
        await using var _ = ctx;
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var calls = new List<string>();
        var cut = ctx.Render<DialogHost>(p => p
            .Add(h => h.Scale, OdsStepScale.Auto)
            .Add(h => h.BaseCurrency, "NOK")
            .Add(h => h.Interval, ExchangeRateHistoryInterval.Weekly)
            .Add(h => h.Calls, calls));

        ClickButton(cut, "Apply");

        Assert.Equal(["base", "interval", "scale", "range"], calls);
    }

    private static (BunitContext Ctx, IRenderedComponent<DialogHost> Cut, List<ExchangeRateHistoryInterval> Intervals) RenderWithInterval(
        ExchangeRateHistoryInterval? interval)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var intervals = new List<ExchangeRateHistoryInterval>();
        var cut = ctx.Render<DialogHost>(p => p
            .Add(h => h.Interval, interval)
            .Add(h => h.AppliedIntervals, intervals));
        return (ctx, cut, intervals);
    }

    private static AngleSharp.Dom.IElement Group(IRenderedComponent<DialogHost> cut, string legend) =>
        cut.FindAll("fieldset.odc-radiofield").Single(f => f.QuerySelector("legend")!.TextContent.Trim() == legend);

    [Fact]
    public async Task Without_an_interval_there_is_no_resolution_group_and_none_is_handed_back()
    {
        var (ctx, cut, intervals) = RenderWithInterval(null);
        await using var _ = ctx;

        Assert.DoesNotContain(cut.FindAll("fieldset.odc-radiofield legend"), l => l.TextContent.Trim() == "Resolution");
        ClickButton(cut, "Apply");

        Assert.Empty(intervals);
    }

    [Fact]
    public async Task A_resolution_group_follows_the_range_opens_on_the_one_in_force_and_apply_hands_back_the_new_one()
    {
        var (ctx, cut, intervals) = RenderWithInterval(ExchangeRateHistoryInterval.Daily);
        await using var _ = ctx;

        Assert.Equal(["Date range", "Resolution"], cut.FindAll("fieldset.odc-radiofield legend").Select(l => l.TextContent.Trim()));
        Assert.Contains("Choose the currency, the period, the resolution and how the chart reads.", cut.Markup);
        var resolution = Group(cut, "Resolution");
        Assert.Equal(
            [nameof(ExchangeRateHistoryInterval.Daily), nameof(ExchangeRateHistoryInterval.Weekly), nameof(ExchangeRateHistoryInterval.Monthly),
             nameof(ExchangeRateHistoryInterval.Yearly)],
            resolution.QuerySelectorAll("input[type=radio]").Select(r => r.GetAttribute("value")));
        Assert.Equal(nameof(ExchangeRateHistoryInterval.Daily),
            resolution.QuerySelectorAll("input[type=radio]").Single(r => r.HasAttribute("checked")).GetAttribute("value"));
        Assert.Contains("A point per business day", resolution.TextContent);
        Assert.Contains("A point per year", resolution.TextContent);

        resolution.QuerySelectorAll("input[type=radio]").Single(r => r.GetAttribute("value") == nameof(ExchangeRateHistoryInterval.Monthly))
            .Change(nameof(ExchangeRateHistoryInterval.Monthly));
        ClickButton(cut, "Apply");

        Assert.Equal([ExchangeRateHistoryInterval.Monthly], intervals);
    }

    [Fact]
    public async Task Cancel_discards_a_new_resolution_and_reopening_shows_the_one_in_force()
    {
        var (ctx, cut, intervals) = RenderWithInterval(ExchangeRateHistoryInterval.Weekly);
        await using var _ = ctx;

        Group(cut, "Resolution").QuerySelectorAll("input[type=radio]").Single(r => r.GetAttribute("value") == nameof(ExchangeRateHistoryInterval.Daily))
            .Change(nameof(ExchangeRateHistoryInterval.Daily));
        ClickButton(cut, "Cancel");
        cut.Render(p => p.Add(h => h.Open, false));
        cut.Render(p => p.Add(h => h.Open, true));

        Assert.Empty(intervals);
        Assert.Equal(nameof(ExchangeRateHistoryInterval.Weekly),
            Group(cut, "Resolution").QuerySelectorAll("input[type=radio]").Single(r => r.HasAttribute("checked")).GetAttribute("value"));
    }

    [Fact]
    public async Task An_empty_base_is_not_handed_back()
    {
        var (ctx, cut, bases, applied) = RenderWithBase("");
        await using var _ = ctx;

        ClickButton(cut, "Apply");

        Assert.Empty(bases);
        Assert.Single(applied);
    }

    [Fact]
    public async Task Without_a_main_currency_the_help_names_no_default()
    {
        var ctx = new BunitContext();
        await using var _ = ctx;
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var cut = ctx.Render<DialogHost>(p => p
            .Add(h => h.BaseCurrency, "EUR")
            .Add(h => h.MainCurrency, null));

        Assert.Equal("Rates are shown in this currency.", cut.FindComponent<OdsCurrencySelect>().Instance.Help);
    }

    // The net-worth chart: a base currency with no Show group, and help that says what the currency denominates.
    [Fact]
    public async Task A_base_without_a_scale_reads_as_currency_and_period_and_takes_the_callers_help()
    {
        var ctx = new BunitContext();
        await using var _ = ctx;
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var bases = new List<string>();
        var calls = new List<string>();
        var cut = ctx.Render<DialogHost>(p => p
            .Add(h => h.BaseCurrency, "NOK")
            .Add(h => h.BaseCurrencyHelp, "Net worth is shown in this currency.")
            .Add(h => h.AppliedBases, bases)
            .Add(h => h.Calls, calls));

        Assert.Contains("Choose the currency and the period the chart covers.", cut.Markup);
        Assert.DoesNotContain(cut.FindComponents<OdsRadioGroup>(), g => g.Instance.Label == "Show");
        var select = cut.FindComponent<OdsCurrencySelect>();
        Assert.Equal("Net worth is shown in this currency. Defaults to your main currency (NOK).", select.Instance.Help);

        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync("EUR"));
        ClickButton(cut, "Apply");

        Assert.Equal(["EUR"], bases);
        // The dashboard saves the page state (range and currency) on the range, so the base must already be in.
        Assert.Equal(["base", "range"], calls);
    }
}
