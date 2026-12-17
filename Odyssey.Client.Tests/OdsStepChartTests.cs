using System.Globalization;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// OdsStepChart and OdsTermHistoryChart (Odyssey Design System · components/StepChart,
/// components/TermHistoryChart): the in-force figure, the previous-entry delta, the indexed
/// comparison and the picker's comparison rules. The present is pinned through <c>Now</c>, so a
/// scheduled entry stays scheduled however long after today these run.
/// </summary>
public class OdsStepChartTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }

    private static string Whole(decimal n) => n.ToString("#,##0", CultureInfo.InvariantCulture);

    private static OdsStepPoint P(int year, int month, decimal value) => new(new DateOnly(year, month, 1), value);

    // ── Bands ────────────────────────────────────────────────────────────────────────────────

    private static OdsStepPoint B(int month, decimal value, decimal? low, decimal? high) =>
        new(new DateOnly(2026, month, 1), value) { Low = low, High = high };

    [Fact]
    public void A_line_without_bounds_draws_no_band()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p.Add(c => c.Series, [P(2026, 1, 1), P(2026, 2, 2)]).Add(c => c.TextEquivalent, true).Add(c => c.Now, Now));

        Assert.Empty(cut.FindAll("path.odc-sc-band"));
        Assert.DoesNotContain("Range", cut.Find(".odc-sr-only thead").TextContent);
    }

    [Fact]
    public void A_band_breaks_where_an_entry_has_no_range_and_the_readout_and_table_state_it()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [B(1, 2, -1, 5), B(2, 3, 0, 6), B(3, 4, null, null), B(4, 5, 1, 8)])
            .Add(c => c.Curve, OdsStepCurve.Linear)
            .Add(c => c.Format, Whole)
            .Add(c => c.TextEquivalent, true)
            .Add(c => c.Now, Now));

        // One shape for January–February, a lone bar for April: two closed sub-paths, none across March.
        var band = cut.Find("path.odc-sc-band").GetAttribute("d")!;
        Assert.Equal(2, band.Split('Z', StringSplitOptions.RemoveEmptyEntries).Length);

        var rows = cut.FindAll(".odc-sr-only tbody tr").Select(r => r.TextContent).ToList();
        Assert.Contains("-1 to 5", rows[0]);
        Assert.Contains("—", rows[2]);

        cut.FindAll("circle.odc-lc-hit")[0].TriggerEvent("onmouseenter", new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.Contains("Range -1 to 5", cut.Find(".odc-lc-tip").TextContent);
    }

    [Fact]
    public void The_axis_holds_the_whole_band_not_just_the_line()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [B(1, 10, -20, 40), B(2, 11, -18, 38)])
            .Add(c => c.Format, Whole)
            .Add(c => c.Now, Now));

        var ticks = cut.FindAll("g.odc-lc-axis")[0].QuerySelectorAll("text")
            .Select(t => decimal.Parse(t.TextContent.Replace(",", ""), CultureInfo.InvariantCulture)).ToList();
        Assert.True(ticks.Min() <= -20 && ticks.Max() >= 38, string.Join(", ", ticks));
    }

    private static double[] Numbers(string path) =>
        [.. System.Text.RegularExpressions.Regex.Matches(path, @"-?\d+(\.\d+)?").Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture))];

    [Theory]
    [InlineData(OdsStepCurve.Step)]
    [InlineData(OdsStepCurve.Linear)]
    [InlineData(OdsStepCurve.Smooth)]
    public void A_band_follows_every_curve_as_one_closed_shape(OdsStepCurve curve)
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [B(1, 2, -1, 5), B(2, 3, 0, 6), B(3, 2, -2, 4), B(4, 5, 1, 8)])
            .Add(c => c.Curve, curve)
            .Add(c => c.Now, Now));

        var band = cut.Find("path.odc-sc-band").GetAttribute("d")!;
        Assert.Single(band.Split('Z', StringSplitOptions.RemoveEmptyEntries));
        Assert.DoesNotContain("NaN", band);
        // A smooth edge is sampled between entries, a stepped one doubles back at each, a straight one does neither.
        var corners = band.Split(" L ").Length;
        Assert.Equal(curve switch { OdsStepCurve.Step => 14, OdsStepCurve.Linear => 8, _ => 98 }, corners);
    }

    [Fact]
    public void A_lone_banded_entry_is_a_narrow_bar_never_a_zero_height_one()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [B(1, 2, null, null), B(2, 3, 3, 3), B(3, 4, null, null)])
            .Add(c => c.Now, Now));

        var n = Numbers(cut.Find("path.odc-sc-band").GetAttribute("d")!);
        // M x-3 top L x+3 top L x+3 bottom L x-3 bottom: six units wide, at least one tall where low equals high.
        Assert.Equal(6, n[2] - n[0], 1);
        Assert.True(n[5] - n[1] >= 1, string.Join(", ", n));
    }

    [Fact]
    public void A_banded_line_draws_no_area_wash_and_a_plain_one_still_does()
    {
        using var ctx = NewContext();
        var banded = ctx.Render<OdsStepChart>(p => p.Add(c => c.Series, [B(1, 2, -1, 5), B(2, 3, 0, 6)]).Add(c => c.Area, true).Add(c => c.Now, Now));
        var plain = ctx.Render<OdsStepChart>(p => p.Add(c => c.Series, [P(2026, 1, 2), P(2026, 2, 3)]).Add(c => c.Area, true).Add(c => c.Now, Now));

        Assert.Empty(banded.FindAll("linearGradient"));
        Assert.NotEmpty(plain.FindAll("linearGradient"));
    }

    [Fact]
    public void An_entry_with_only_one_edge_has_no_band()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [B(1, 2, -1, null), B(2, 3, null, 6)])
            .Add(c => c.TextEquivalent, true)
            .Add(c => c.Now, Now));

        Assert.Empty(cut.FindAll("path.odc-sc-band"));
        Assert.DoesNotContain("Range", cut.Find(".odc-sr-only thead").TextContent);
    }

    [Fact]
    public void A_table_cell_states_a_banded_lines_range_after_its_value_and_a_plain_line_its_value_alone()
    {
        var banded = new OdsTermHistorySeries { Key = "t", Label = "Temperature range", Group = "c", Format = Whole, Points = [B(1, 2, -1, 5), B(2, 3, null, null)] };
        var plain = new OdsTermHistorySeries { Key = "p", Label = "Mean", Group = "c", Format = Whole, Points = [P(2026, 1, 4)] };

        var rows = OdsTermHistoryChart.TableRows([banded, plain], new OdsTableSort(OdsTermHistoryChart.DateKey, OdsSortDirection.Asc));

        Assert.Equal("2 (-1 to 5)", OdsTermHistoryChart.CellText(banded, rows[0], rows[0].Values["t"]));
        Assert.Equal("4", OdsTermHistoryChart.CellText(plain, rows[0], rows[0].Values["p"]));
        // February has a value and no range: the value alone.
        Assert.Equal("3", OdsTermHistoryChart.CellText(banded, rows[1], rows[1].Values["t"]));
    }

    // ── Timed and dense lines ────────────────────────────────────────────────────────────────

    private static OdsStepPoint H(int day, int hour, decimal value) =>
        new(new DateOnly(2026, 6, day), value) { Time = new TimeOnly(hour, 0) };

    [Fact]
    public void A_timed_entry_plots_at_its_hour_and_the_readout_and_text_equivalent_say_the_time()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [H(15, 9, 10), H(15, 10, 12), H(15, 11, 11)])
            .Add(c => c.TextEquivalent, true)
            .Add(c => c.Now, Now));

        var rows = cut.FindAll(".odc-sr-only tbody th").Select(th => th.TextContent.Trim()).ToList();
        Assert.Equal(["2026-06-15 09:00", "2026-06-15 10:00", "2026-06-15 11:00"], rows);
        // Within two days the axis names hours, never three identical month labels.
        var axis = cut.FindAll("g.odc-lc-axis")[1].TextContent;
        Assert.Contains("09:00", axis);
        Assert.DoesNotContain("Jun", axis);
        // Three discs on three distinct x positions: the hour is on the time axis, not collapsed onto the day.
        var xs = cut.FindAll("circle.odc-lc-hit").Select(c => c.GetAttribute("cx")).Distinct().ToList();
        Assert.Equal(3, xs.Count);

        cut.FindAll("circle.odc-lc-hit")[1].TriggerEvent("onmouseenter", new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.Contains(", 10:00", cut.Find(".odc-lc-tip-k").TextContent);
    }

    [Fact]
    public void A_dense_line_draws_its_in_force_dot_alone_hovers_from_strips_and_counts_its_entries()
    {
        using var ctx = NewContext();
        var start = new DateTime(2026, 5, 1);
        var series = Enumerable.Range(0, OdsStepChart.DenseThreshold + 1)
            .Select(i => start.AddHours(i))
            .Select((t, i) => new OdsStepPoint(DateOnly.FromDateTime(t), i % 7) { Time = TimeOnly.FromDateTime(t) })
            .ToList();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, series)
            .Add(c => c.Title, "AQI")
            .Add(c => c.TextEquivalent, true)
            .Add(c => c.TextEquivalentDense, "The table under the chart lists them.")
            .Add(c => c.Now, Now));

        Assert.Empty(cut.FindAll("circle.odc-lc-hit"));
        Assert.Single(cut.FindAll("svg circle:not(.odc-lc-hring)"));
        var strips = cut.FindAll("rect.odc-lc-hit");
        Assert.InRange(strips.Count, 50, 600);
        Assert.Empty(cut.FindAll(".odc-sr-only table"));
        Assert.Equal("AQI: 401 entries, too many to list beside the chart. The table under the chart lists them.",
            cut.Find("p.odc-sr-only").TextContent.Trim());

        // The first strip stands for the first entry, the last for the last.
        strips[0].TriggerEvent("onmouseenter", new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.StartsWith("May 1, 2026, 0", cut.Find(".odc-lc-tip-k").TextContent);
        cut.FindAll("rect.odc-lc-hit")[^1].TriggerEvent("onmouseenter", new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.StartsWith("May 17, 2026, 1", cut.Find(".odc-lc-tip-k").TextContent);
        Assert.Single(cut.FindAll("circle.odc-lc-hring"));
    }

    [Fact]
    public void Four_hundred_entries_are_not_yet_dense()
    {
        using var ctx = NewContext();
        var series = Enumerable.Range(0, OdsStepChart.DenseThreshold)
            .Select(i => new OdsStepPoint(new DateOnly(2025, 1, 1).AddDays(i), i % 5))
            .ToList();
        var cut = ctx.Render<OdsStepChart>(p => p.Add(c => c.Series, series).Add(c => c.TextEquivalent, true).Add(c => c.Now, Now));

        Assert.Equal(OdsStepChart.DenseThreshold, cut.FindAll("circle.odc-lc-hit").Count);
        Assert.Empty(cut.FindAll("rect.odc-lc-hit"));
    }

    [Fact]
    public void The_table_keeps_two_hours_of_one_day_apart_and_writes_their_time()
    {
        var a = new OdsTermHistorySeries
        {
            Key = "a",
            Label = "A",
            Group = "g",
            Points = [H(15, 9, 1), H(15, 10, 2)],
        };

        var rows = OdsTermHistoryChart.TableRows([a], new OdsTableSort(OdsTermHistoryChart.DateKey, OdsSortDirection.Desc));

        Assert.Equal([new TimeOnly(10, 0), new TimeOnly(9, 0)], rows.Select(r => r.Time));
    }

    // ── The hour repeated when clocks go back ─────────────────────────────────────────────────

    // 25 October 2026, Europe/Oslo: 02:00 +02:00 is followed by 02:00 +01:00.
    private static OdsStepPoint Z(int hour, int offsetHours, decimal value) =>
        new(new DateOnly(2026, 10, 25), value) { Time = new TimeOnly(hour, 0), Offset = TimeSpan.FromHours(offsetHours) };

    private static readonly IReadOnlyList<OdsStepPoint> FallBack = [Z(1, 2, 1), Z(2, 2, 2), Z(2, 1, 3), Z(3, 1, 4)];

    [Fact]
    public void The_repeated_hour_plots_twice_and_reads_apart_by_its_offset()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, FallBack)
            .Add(c => c.TextEquivalent, true)
            .Add(c => c.Now, new DateTime(2026, 11, 1, 12, 0, 0)));

        var rows = cut.FindAll(".odc-sr-only tbody th").Select(th => th.TextContent.Trim()).ToList();
        Assert.Equal(
            ["2026-10-25 01:00", "2026-10-25 02:00 (UTC+02:00)", "2026-10-25 02:00 (UTC+01:00)", "2026-10-25 03:00"],
            rows);
        // Four instants, four places on the axis, in time order.
        var xs = cut.FindAll("circle.odc-lc-hit")
            .Select(c => double.Parse(c.GetAttribute("cx")!, CultureInfo.InvariantCulture))
            .ToList();
        Assert.Equal(4, xs.Distinct().Count());
        Assert.Equal(xs.OrderBy(x => x), xs);
        // The steps are an hour apart, so the skipped wall-clock reading leaves no gap.
        Assert.Equal(xs[1] - xs[0], xs[2] - xs[1], 3);
    }

    [Fact]
    public void The_table_keeps_the_repeated_hour_as_two_rows_in_time_order()
    {
        var a = new OdsTermHistorySeries { Key = "a", Label = "A", Group = "g", Points = FallBack };

        var rows = OdsTermHistoryChart.TableRows([a], new OdsTableSort(OdsTermHistoryChart.DateKey, OdsSortDirection.Asc));

        Assert.Equal([1m, 2m, 3m, 4m], rows.Select(r => r.Values["a"]));
        Assert.Equal([false, true, true, false], rows.Select(r => r.Repeated));
    }

    // ── Keyboard ─────────────────────────────────────────────────────────────────────────────

    private static string Key(IRenderedComponent<OdsStepChart> cut, string key)
    {
        cut.Find(".odc-lc-plot").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = key });
        return cut.Find(".odc-lc-tip-k").TextContent;
    }

    private static List<OdsStepPoint> Hours(DateTime start, int count) =>
        [.. Enumerable.Range(0, count)
            .Select(i => start.AddHours(i))
            .Select((t, i) => new OdsStepPoint(DateOnly.FromDateTime(t), i % 7) { Time = TimeOnly.FromDateTime(t) })];

    [Fact]
    public void Home_End_and_the_page_keys_jump_a_day_of_hours()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, Hours(new DateTime(2026, 6, 10), 72))
            .Add(c => c.Now, Now));

        Assert.Contains("Page Up and Page Down to jump a day", cut.Find(".odc-lc-plot").GetAttribute("aria-label"));
        Assert.True(cut.Find(".odc-lc-plot").HasAttribute("data-page-keys"));

        Assert.StartsWith("Jun 10, 2026, 00:00", Key(cut, "Home"));
        Assert.StartsWith("Jun 11, 2026, 00:00", Key(cut, "PageDown"));
        Assert.StartsWith("Jun 11, 2026, 01:00", Key(cut, "ArrowRight"));
        Assert.StartsWith("Jun 12, 2026, 23:00", Key(cut, "End"));
        Assert.StartsWith("Jun 12, 2026, 23:00", Key(cut, "PageDown"));
        Assert.StartsWith("Jun 11, 2026, 23:00", Key(cut, "PageUp"));
        Assert.StartsWith("Jun 10, 2026, 23:00", Key(cut, "PageUp"));
        Assert.StartsWith("Jun 10, 2026, 00:00", Key(cut, "PageUp"));
    }

    [Fact]
    public void A_dense_line_reads_by_keyboard_without_discs()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, Hours(new DateTime(2026, 5, 1), OdsStepChart.DenseThreshold + 1))
            .Add(c => c.Now, Now));

        Assert.Empty(cut.FindAll("circle.odc-lc-hit"));
        Assert.StartsWith("May 1, 2026, 00:00", Key(cut, "Home"));
        Assert.StartsWith("May 2, 2026, 00:00", Key(cut, "PageDown"));
        Assert.StartsWith("May 17, 2026, 16:00", Key(cut, "End"));
        Assert.Single(cut.FindAll("circle.odc-lc-hring"));
    }

    [Fact]
    public void Undated_by_the_hour_the_page_keys_jump_a_month()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [P(2026, 1, 1), P(2026, 2, 2), P(2026, 3, 3), P(2026, 4, 4)])
            .Add(c => c.Now, Now));

        Assert.Contains("jump a month", cut.Find(".odc-lc-plot").GetAttribute("aria-label"));
        Assert.StartsWith("Jan 1, 2026", Key(cut, "Home"));
        Assert.StartsWith("Feb 1, 2026", Key(cut, "PageDown"));
        Assert.StartsWith("Apr 1, 2026", Key(cut, "End"));
        Assert.StartsWith("Mar 1, 2026", Key(cut, "PageUp"));
    }

    [Fact]
    public void Several_dense_lines_count_every_entry_and_keep_one_in_force_dot_each()
    {
        using var ctx = NewContext();
        var hours = Hours(new DateTime(2026, 5, 1), OdsStepChart.DenseThreshold + 1);
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Lines, (IReadOnlyList<OdsStepLine>)
            [
                new OdsStepLine { Id = "a", Label = "A", Points = hours },
                new OdsStepLine { Id = "b", Label = "B", Points = [.. hours.Select(h => h with { Value = h.Value + 1 })] },
            ])
            .Add(c => c.Title, "Air")
            .Add(c => c.TextEquivalent, true)
            .Add(c => c.Now, Now));

        Assert.Equal(2, cut.FindAll("svg circle:not(.odc-lc-hring)").Count);
        Assert.StartsWith("Air: 802 entries", cut.Find("p.odc-sr-only").TextContent.Trim());
        // Each strip names the line nearest the pointer: one strip, one readout.
        cut.FindAll("rect.odc-lc-hit")[0].TriggerEvent("onmouseenter", new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.Contains("May 1, 2026, 0", cut.Find(".odc-lc-tip-k").TextContent);
    }

    // ── Time axis labels ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(2, true, false)]   // within two days: hours
    [InlineData(3, false, false)]  // past two days: days ("10 Jun")
    [InlineData(92, false, false)] // within 92 days: still days
    [InlineData(93, false, true)]  // past 92 days: months ("Jun ’26")
    public void The_time_axis_names_hours_then_days_then_months(int spanDays, bool hours, bool months)
    {
        using var ctx = NewContext();
        var start = new DateTime(2026, 1, 10);
        var points = spanDays <= 3
            ? Hours(start, spanDays * 24 + 1)
            : [.. Enumerable.Range(0, spanDays + 1)
                .Select(i => new OdsStepPoint(DateOnly.FromDateTime(start).AddDays(i), i % 3) { Time = TimeOnly.MinValue })];
        // "Now" at the last entry: the axis runs to the present, so a far-off present would widen the span.
        var cut = ctx.Render<OdsStepChart>(p => p.Add(c => c.Series, points).Add(c => c.Now, start.AddDays(spanDays)));

        var labels = cut.FindAll("g.odc-lc-axis")[1].QuerySelectorAll("text").Select(t => t.TextContent).ToList();
        Assert.NotEmpty(labels);
        Assert.Equal(hours, labels.All(l => l.Contains(':')));
        Assert.Equal(months, labels.All(l => l.Contains('’')));
        // No label repeats the one before it.
        Assert.DoesNotContain(labels.Zip(labels.Skip(1)), pair => pair.First == pair.Second);
    }

    // ── The value in force ───────────────────────────────────────────────────────────────────

    [Fact]
    public void The_figure_is_the_value_in_force_and_never_a_scheduled_one()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [P(2025, 9, 2150), P(2026, 3, 2250), P(2026, 10, 2350)])
            .Add(c => c.Format, Whole)
            .Add(c => c.ShowDelta, true)
            .Add(c => c.DeltaTone, OdsDeltaTone.Neutral)
            .Add(c => c.Now, Now));

        Assert.Equal("2,250", cut.Find(".odc-lc-num").TextContent.Trim());
        // In force vs the entry BEFORE it — not vs the first, and not toward the scheduled one.
        var delta = cut.Find(".odc-lc-delta");
        Assert.Equal("+100", delta.TextContent.Trim());
        Assert.Contains("neutral", delta.ClassList);
    }

    [Fact]
    public void A_scheduled_entry_is_a_hollow_dot_past_a_dashed_segment()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [P(2025, 9, 2150), P(2026, 10, 2350)])
            .Add(c => c.Format, Whole)
            .Add(c => c.Now, Now));

        Assert.Single(cut.FindAll("path.odc-sc-line.future"));
        Assert.Single(cut.FindAll("circle[fill='var(--mud-palette-surface)']"));
        Assert.Single(cut.FindAll("line.odc-sc-now"));
    }

    [Theory]
    [InlineData(OdsStepScale.Absolute, true)]
    [InlineData(OdsStepScale.Indexed, false)]
    public void The_axis_unit_heads_the_ticks_only_while_they_carry_real_figures(OdsStepScale scale, bool shown)
    {
        using var ctx = NewContext();

        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [P(2025, 9, 2150), P(2026, 3, 2250)])
            .Add(c => c.Format, Whole)
            .Add(c => c.Scale, scale)
            .Add(c => c.AxisUnit, "NOK")
            .Add(c => c.Now, Now));

        var unit = cut.FindAll("g.odc-lc-axis text.odc-sc-unit");
        if (shown)
        {
            var text = Assert.Single(unit);
            Assert.Equal("NOK", text.TextContent);
            Assert.Equal("end", text.GetAttribute("text-anchor"));
            // Right-aligned with the tick labels, above the plot's top gridline.
            var tick = cut.FindAll("g.odc-lc-axis text").First(t => !t.ClassList.Contains("odc-sc-unit"));
            Assert.Equal(tick.GetAttribute("x"), text.GetAttribute("x"));
        }
        else
        {
            Assert.Empty(unit);
        }
    }

    [Fact]
    public void Without_an_axis_unit_none_is_drawn()
    {
        using var ctx = NewContext();

        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [P(2025, 9, 2150), P(2026, 3, 2250)])
            .Add(c => c.Format, Whole)
            .Add(c => c.Now, Now));

        Assert.Empty(cut.FindAll(".odc-sc-unit"));
    }

    [Fact]
    public void A_single_entry_series_is_a_flat_hold_with_no_delta()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [P(2025, 9, 95)])
            .Add(c => c.Format, Whole)
            .Add(c => c.ShowDelta, true)
            .Add(c => c.Now, Now));

        Assert.Empty(cut.FindAll(".odc-lc-delta"));
        Assert.Equal("no changes yet", cut.Find(".odc-sc-leg-idx").TextContent.Trim());
    }

    [Fact]
    public void An_empty_series_renders_the_empty_line_and_no_plot()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Series, [])
            .Add(c => c.EmptyLabel, "Nothing recorded yet.")
            .Add(c => c.Now, Now));

        Assert.Empty(cut.FindAll("svg"));
        Assert.Contains("Nothing recorded yet.", cut.Markup);
    }

    // ── Several lines ────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Several_lines_plot_indexed_change_and_the_legend_keeps_the_money()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Lines,
            [
                new OdsStepLine { Id = "rent", Label = "Monthly rent", Color = "var(--chart-1)", Points = [P(2025, 9, 2000), P(2026, 3, 2200)] },
                new OdsStepLine { Id = "park", Label = "Parking space", Color = "var(--chart-2)", Points = [P(2025, 9, 100), P(2026, 3, 120)] },
            ])
            .Add(c => c.Format, Whole)
            .Add(c => c.TextEquivalent, true)
            .Add(c => c.Now, Now));

        // No single figure headlines a comparison.
        Assert.Empty(cut.FindAll(".odc-lc-num"));
        Assert.All(cut.FindAll(".odc-lc-axis text").Take(4), t => Assert.EndsWith("%", t.TextContent));

        var legend = cut.FindAll(".odc-sc-leg");
        Assert.Equal(2, legend.Count);
        Assert.Equal("2,200", legend[0].QuerySelector(".odc-sc-leg-val")!.TextContent.Trim());
        Assert.Equal("+10%", legend[0].QuerySelector(".odc-sc-leg-idx")!.TextContent.Trim());
        Assert.Equal("+20%", legend[1].QuerySelector(".odc-sc-leg-idx")!.TextContent.Trim());
        // The text equivalent names the series once there is more than one.
        Assert.Contains("Series", cut.Find(".odc-sr-only table thead").TextContent);
    }

    [Fact]
    public void An_absolute_comparison_states_the_move_in_money()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsStepChart>(p => p
            .Add(c => c.Lines,
            [
                new OdsStepLine { Id = "a", Label = "A", Points = [P(2025, 9, 2000), P(2026, 3, 2200)] },
                new OdsStepLine { Id = "b", Label = "B", Points = [P(2025, 9, 100), P(2026, 3, 90)] },
            ])
            .Add(c => c.Scale, OdsStepScale.Absolute)
            .Add(c => c.Format, Whole)
            .Add(c => c.Now, Now));

        var moves = cut.FindAll(".odc-sc-leg-idx").Select(e => e.TextContent.Trim()).ToList();
        Assert.Equal(["+200", "−10"], moves);
    }

    [Theory]
    [InlineData(0.001, "0%")]
    [InlineData(-0.004, "0%")]
    [InlineData(0.05, "+5%")]
    [InlineData(-0.1, "−10%")]
    public void An_indexed_tick_takes_its_sign_from_the_rounded_magnitude(double value, string expected) =>
        Assert.Equal(expected, OdsStepChart.FormatIndexed(value));

    [Fact]
    public void Clipping_at_the_now_marker_interpolates_the_crossing()
    {
        (double X, double Y)[] walk = [(0, 10), (100, 10), (100, 20), (200, 20)];

        var solid = OdsStepChart.Clip(walk, 150, keepBelow: true);
        var dashed = OdsStepChart.Clip(walk, 150, keepBelow: false);

        Assert.Equal((150d, 20d), solid[^1]);
        Assert.Equal((150d, 20d), dashed[0]);
        Assert.Equal((200d, 20d), dashed[^1]);
    }

    // ── The term history chart's comparison rules ────────────────────────────────────────────

    private static OdsTermHistorySeries S(string key, string group) => new()
    {
        Key = key,
        Label = key,
        Group = group,
        Points = [P(2025, 9, 1)],
    };

    private static readonly IReadOnlyList<OdsTermHistorySeries> List =
        [S("rent", "amt:USD"), S("parking", "amt:USD"), S("cleaning", "amt:USD"), S("water", "amt:USD"), S("arrears", "pct"), S("fee-eur", "amt:EUR")];

    [Fact]
    public void A_series_measured_differently_replaces_the_selection()
    {
        var next = OdsTermHistoryChart.NextSelection(["rent", "parking"], ["rent", "parking", "arrears"], List, cap: 4);
        Assert.Equal(["arrears"], next);

        // Another currency is another unit too.
        Assert.Equal(["fee-eur"], OdsTermHistoryChart.NextSelection(["rent"], ["rent", "fee-eur"], List, cap: 4));
    }

    [Fact]
    public void A_series_sharing_the_unit_joins_the_selection_up_to_the_cap()
    {
        Assert.Equal(["rent", "parking"], OdsTermHistoryChart.NextSelection(["rent"], ["rent", "parking"], List, cap: 4));
        Assert.Equal(["rent", "parking"], OdsTermHistoryChart.NextSelection(["rent", "parking"], ["rent", "parking", "water"], List, cap: 2));
    }

    [Fact]
    public void Removing_the_last_line_keeps_it()
    {
        Assert.Equal(["rent"], OdsTermHistoryChart.NextSelection(["rent"], [], List, cap: 4));
        Assert.Equal(["parking"], OdsTermHistoryChart.NextSelection(["rent", "parking"], ["parking"], List, cap: 4));
    }

    [Fact]
    public void A_lone_series_gets_no_picker_but_keeps_the_axis_toggle()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsTermHistoryChart>(p => p
            .Add(c => c.Series, [S("rent", "amt:USD")])
            .Add(c => c.Now, Now));

        Assert.Empty(cut.FindAll(".odc-ms-trigger"));
        Assert.Contains("Change", cut.Markup);
        Assert.Contains("Value", cut.Markup);
    }

    [Fact]
    public void A_host_scale_hides_the_axis_toggle_and_decides_how_the_plot_reads()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsTermHistoryChart>(p => p
            .Add(c => c.Series, [S("rent", "amt:USD")])
            .Add(c => c.Scale, OdsStepScale.Indexed)
            .Add(c => c.ScaleToggle, false)
            .Add(c => c.Now, Now));

        Assert.Empty(cut.FindAll("[aria-label='Y-axis']"));
        // One line would read Value under Auto; the host asked for Change.
        Assert.Contains(cut.FindAll(".odc-lc-axis text"), t => t.TextContent.EndsWith('%'));
    }

    [Fact]
    public async Task Several_series_render_a_quiet_glyph_picker_opening_on_the_first()
    {
        // The picker is a MudMenu, whose services dispose asynchronously only.
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsTermHistoryChart>(p => p
            .Add(c => c.Series, [S("rent", "amt:USD"), S("parking", "amt:USD")])
            .Add(c => c.Now, Now));

        var trigger = cut.Find(".odc-ms-trigger");
        Assert.Contains("quiet", trigger.ClassList);
        Assert.Equal("§", trigger.QuerySelector(".odc-ms-glyph")!.TextContent);
        Assert.Equal("1", trigger.QuerySelector(".odc-ms-count")!.TextContent);
        Assert.Single(cut.FindAll(".odc-sc-leg"));
    }

    /// <summary>
    /// An option row reads name · value · direction, the value in its direction's colour — the
    /// OptionContent the chart hands its multi-select, rendered by opening the picker.
    /// </summary>
    [Fact]
    public async Task A_picker_row_reads_name_value_and_direction()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<PickerHost>();

        cut.Find(".odc-ms-trigger").Click();

        var rows = cut.FindAll(".odc-ms-opt");
        Assert.Equal(2, rows.Count);
        Assert.Contains("Monthly rent", rows[0].TextContent, StringComparison.Ordinal);
        var value = rows[0].QuerySelector(".odc-thc-val")!;
        Assert.Equal("2,250.00 USD", value.TextContent);
        Assert.Contains("color:var(--finance-expense)", value.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("Outgoing", rows[0].QuerySelector(".odc-thc-dir")!.TextContent, StringComparison.Ordinal);
        // Only the plotted row's dash carries its line colour.
        Assert.NotNull(rows[0].QuerySelector(".odc-opt-icon")!.GetAttribute("style"));
        Assert.Null(rows[1].QuerySelector(".odc-opt-icon")!.GetAttribute("style"));
    }

    private sealed class PickerHost : Microsoft.AspNetCore.Components.ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudBlazor.MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<OdsTermHistoryChart>(1);
            builder.AddComponentParameter(2, nameof(OdsTermHistoryChart.Series), (IReadOnlyList<OdsTermHistorySeries>)
            [
                S("rent", "amt:USD") with { Label = "Monthly rent", Value = "2,250.00 USD", ToneLabel = "Outgoing", ToneColor = "var(--finance-expense)", Color = "var(--finance-expense)" },
                S("parking", "amt:USD") with { Label = "Parking space", Value = "95.00 USD" },
            ]);
            builder.AddComponentParameter(3, nameof(OdsTermHistoryChart.Now), (DateTime?)Now);
            builder.CloseComponent();
        }
    }

    [Theory]
    [InlineData(2150, 107.5)]
    [InlineData(1, 0.05)]
    [InlineData(0.08, 0.005)]
    [InlineData(-0.5, 0.005)]
    public void A_flat_series_gets_a_band_proportional_to_its_value(double value, double expected) =>
        Assert.Equal(expected, OdsStepChart.FlatBand(value), 6);

    [Fact]
    public void Nothing_renders_when_no_series_has_a_point()
    {
        using var ctx = NewContext();
        var cut = ctx.Render<OdsTermHistoryChart>(p => p
            .Add(c => c.Series, [new OdsTermHistorySeries { Key = "x", Label = "x", Points = [] }]));

        Assert.Equal("", cut.Markup.Trim());
    }

    // ── AllowEmpty, a seeded selection and the host's actions (the dashboard's exchange-rate card) ──

    [Fact]
    public void With_allow_empty_the_last_line_can_be_removed_and_a_pick_starts_from_nothing()
    {
        Assert.Empty(OdsTermHistoryChart.NextSelection(["rent"], [], List, cap: 4, allowEmpty: true));
        Assert.Equal(["fee-eur"], OdsTermHistoryChart.NextSelection([], ["fee-eur"], List, cap: 4, allowEmpty: true));
    }

    [Fact]
    public async Task With_allow_empty_nothing_is_plotted_until_the_reader_picks()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsTermHistoryChart>(p => p
            .Add(c => c.Series, [S("rent", "amt:USD"), S("parking", "amt:USD")])
            .Add(c => c.AllowEmpty, true)
            .Add(c => c.EmptyLabel, "Choose a currency.")
            .Add(c => c.Actions, b => b.AddMarkupContent(0, "<button class=\"host-action\">Settings</button>"))
            .Add(c => c.Now, Now));

        Assert.Contains("Choose a currency.", cut.Markup);
        Assert.Empty(cut.FindAll(".odc-sc-leg"));
        Assert.All(cut.FindAll(".odc-ms-trigger .odc-ms-count"), count => Assert.Equal("0", count.TextContent));
        // No line, no axis to switch: only the host's action stays at the end.
        Assert.DoesNotContain("Change", cut.Find(".odc-thc-end").TextContent);
        Assert.Single(cut.FindAll(".odc-thc-end .host-action"));
    }

    [Fact]
    public async Task With_allow_empty_and_no_series_the_card_still_renders_its_empty_label()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsTermHistoryChart>(p => p
            .Add(c => c.Series, [])
            .Add(c => c.AllowEmpty, true)
            .Add(c => c.EmptyLabel, "No currency has a rate yet.")
            .Add(c => c.Now, Now));

        Assert.Contains("No currency has a rate yet.", cut.Markup);
    }

    [Fact]
    public async Task A_seeded_selection_obeys_the_rules_and_is_plotted()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsTermHistoryChart>(p => p
            .Add(c => c.Series, List)
            .Add(c => c.AllowEmpty, true)
            // Unknown keys drop; the first valid key's group wins; the cap of two holds.
            .Add(c => c.DefaultSelected, ["gone", "parking", "arrears", "rent", "water"])
            .Add(c => c.Palette, ["var(--chart-1)", "var(--chart-2)"])
            .Add(c => c.Now, Now));

        Assert.Equal("2", cut.Find(".odc-ms-trigger .odc-ms-count").TextContent);
        var legend = cut.Find(".odc-sc-legend").TextContent;
        Assert.Contains("parking", legend, StringComparison.Ordinal);
        Assert.Contains("rent", legend, StringComparison.Ordinal);
        Assert.DoesNotContain("arrears", legend, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pick_is_reported_to_the_host()
    {
        await using var ctx = NewContext();
        IReadOnlyList<string>? reported = null;
        var cut = ctx.Render<AllowEmptyHost>(p => p.Add(h => h.OnChange, keys => reported = keys));

        cut.Find(".odc-ms-trigger").Click();
        cut.FindAll(".odc-ms-opt input")[1].Change(true);

        Assert.Equal(["parking"], reported);
    }

    [Fact]
    public async Task Emptying_the_plot_survives_a_rerender_with_the_old_seed()
    {
        await using var ctx = NewContext();
        IReadOnlyList<string>? reported = null;
        var cut = ctx.Render<AllowEmptyHost>(p => p
            .Add(h => h.Seed, ["rent"])
            .Add(h => h.OnChange, keys => reported = keys));
        Assert.Single(cut.FindAll(".odc-sc-leg"));

        cut.Find(".odc-ms-trigger").Click();
        cut.FindAll(".odc-ms-opt input")[0].Change(false);
        cut.Render(p => p.Add(h => h.Seed, ["rent"]));

        Assert.Empty(reported!);
        Assert.Empty(cut.FindAll(".odc-sc-leg"));
    }

    private sealed class AllowEmptyHost : Microsoft.AspNetCore.Components.ComponentBase
    {
        [Microsoft.AspNetCore.Components.Parameter] public Action<IReadOnlyList<string>>? OnChange { get; set; }

        [Microsoft.AspNetCore.Components.Parameter] public IReadOnlyList<string>? Seed { get; set; }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudBlazor.MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<OdsTermHistoryChart>(1);
            builder.AddComponentParameter(2, nameof(OdsTermHistoryChart.Series),
                (IReadOnlyList<OdsTermHistorySeries>)[S("rent", "amt:USD"), S("parking", "amt:USD")]);
            builder.AddComponentParameter(3, nameof(OdsTermHistoryChart.AllowEmpty), true);
            builder.AddComponentParameter(4, nameof(OdsTermHistoryChart.SelectedChanged),
                Microsoft.AspNetCore.Components.EventCallback.Factory.Create<IReadOnlyList<string>>(this, keys => OnChange?.Invoke(keys)));
            builder.AddComponentParameter(5, nameof(OdsTermHistoryChart.Now), (DateTime?)Now);
            builder.AddComponentParameter(6, nameof(OdsTermHistoryChart.DefaultSelected), Seed);
            builder.CloseComponent();
        }
    }
}
