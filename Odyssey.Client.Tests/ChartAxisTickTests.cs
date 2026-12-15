using System.Text.RegularExpressions;
using Bunit;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Every y-axis tick on a line or step chart renders different text (issue #482). A compact axis format
/// has a fixed resolution, so a domain narrower than it printed "1.61M NOK" on two gridlines. The chart
/// then falls back to a sparser, still evenly spaced, tick set. The tick set does not depend on the
/// plot's width, so what holds here holds at 360 px and 1280 px alike.
/// </summary>
public class ChartAxisTickTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    private static string Compact(double v) => OdsMoney.Compact((decimal)Math.Round(v), "NOK");

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }

    // The y-axis labels are the only end-anchored text in the plot; the x labels are centred.
    private static List<string> YLabels(string markup) =>
        [.. Regex.Matches(markup, "<text[^>]*text-anchor=\"end\"[^>]*>([^<]*)</text>").Select(m => m.Groups[1].Value)];

    // ── The tick picker ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_step_finer_than_one_compact_decimal_falls_back_to_a_sparser_set()
    {
        // 1.6M–1.612M padded by 18 %: a third of the domain is about 5 440, under the 10 000 that one
        // compact decimal of a million resolves, so the four even ticks repeat "1.61M NOK".
        double yMin = 1_597_840, yMax = 1_614_160;
        var sets = OdsLineChart.GridSets(yMin, yMax, straddles: false);
        Assert.NotEqual(sets[0].Length, sets[0].Select(Compact).Distinct().Count());

        var ticks = OdsLineChart.DistinctTicks(sets, Compact);

        Assert.Equal(ticks.Length, ticks.Select(Compact).Distinct().Count());
        Assert.Equal([yMax, yMin], ticks);
    }

    [Fact]
    public void A_domain_the_format_resolves_keeps_the_four_even_ticks()
    {
        var sets = OdsLineChart.GridSets(984_000, 1_746_000, straddles: false);

        Assert.Same(sets[0], OdsLineChart.DistinctTicks(sets, Compact));
    }

    [Fact]
    public void The_three_tick_set_is_used_when_it_is_the_densest_that_reads_distinctly()
    {
        // 0–2.4 in whole numbers: thirds read 2, 2, 1, 0; halves read 2, 1, 0.
        static string Whole(double v) => Math.Round(v).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        var sets = OdsLineChart.GridSets(0, 2.4, straddles: false);

        var ticks = OdsLineChart.DistinctTicks(sets, Whole);

        Assert.Equal([2.4, 1.2, 0], ticks);
    }

    [Fact]
    public void A_straddling_domain_finer_than_the_format_keeps_its_zero()
    {
        // ±400 under a format that resolves thousands: every tick reads "0k", so one tick survives,
        // and it is zero rather than whichever end comes first.
        static string Thousands(double v) => $"{Math.Abs(Math.Round(v / 1000)):0}k";
        var sets = OdsLineChart.GridSets(-400, 400, straddles: true);

        Assert.Equal([0d], OdsLineChart.DistinctTicks(sets, Thousands));
    }

    [Fact]
    public void A_domain_finer_than_the_format_at_both_ends_keeps_one_tick()
    {
        // 1.6M–1.6003M padded: both ends read "1.6M NOK", so only the top tick is kept.
        double yMin = 1_599_946, yMax = 1_600_354;
        var sets = OdsLineChart.GridSets(yMin, yMax, straddles: false);

        Assert.Equal([yMax], OdsLineChart.DistinctTicks(sets, Compact));
    }

    // ── The rendered charts ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_flat_net_worth_renders_no_repeated_y_label()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsLineChart>(p => p
            .Add(c => c.Title, "Net worth")
            .Add(c => c.Series, [new OdsLinePoint("2024", 1_600_000m), new OdsLinePoint("2025", 1_604_000m), new OdsLinePoint("2026", 1_612_000m)])
            .Add(c => c.Format, n => OdsMoney.Format(n, "NOK"))
            .Add(c => c.AxisFormat, n => OdsMoney.Compact(n, "NOK")));

        var labels = YLabels(cut.Markup);

        Assert.True(labels.Count >= 2, string.Join(" | ", labels));
        Assert.Equal(labels.Count, labels.Distinct().Count());
    }

    [Fact]
    public void A_wide_net_worth_still_renders_four_y_labels()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsLineChart>(p => p
            .Add(c => c.Title, "Net worth")
            .Add(c => c.Series, [new OdsLinePoint("2024", 1_200_000m), new OdsLinePoint("2025", 1_350_000m), new OdsLinePoint("2026", 1_481_000m)])
            .Add(c => c.Format, n => OdsMoney.Format(n, "NOK"))
            .Add(c => c.AxisFormat, n => OdsMoney.Compact(n, "NOK")));

        var labels = YLabels(cut.Markup);

        Assert.Equal(4, labels.Count);
        Assert.Equal(4, labels.Distinct().Count());
    }

    [Fact]
    public void A_line_chart_finer_than_its_format_renders_one_y_label()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsLineChart>(p => p
            .Add(c => c.Title, "Net worth")
            .Add(c => c.Series, [new OdsLinePoint("2025", 1_600_000m), new OdsLinePoint("2026", 1_600_300m)])
            .Add(c => c.Format, n => OdsMoney.Format(n, "NOK"))
            .Add(c => c.AxisFormat, n => OdsMoney.Compact(n, "NOK")));

        Assert.Single(YLabels(cut.Markup));
    }

    [Fact]
    public void A_narrow_step_chart_renders_no_repeated_y_label()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series,
            [
                new OdsStepPoint(new DateOnly(2025, 9, 1), 1_600_000m),
                new OdsStepPoint(new DateOnly(2026, 3, 1), 1_612_000m),
            ])
            .Add(c => c.Format, n => OdsMoney.Format(n, "NOK"))
            .Add(c => c.AxisFormat, n => OdsMoney.Compact(n, "NOK"))
            .Add(c => c.Now, Now));

        var labels = YLabels(cut.Markup);

        Assert.True(labels.Count >= 2, string.Join(" | ", labels));
        Assert.Equal(labels.Count, labels.Distinct().Count());
    }
}
