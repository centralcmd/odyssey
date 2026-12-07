using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Weather;
using Odyssey.Client.Services;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Weather history in a location's record (design system · Weather.jsx WeatherHistorySection
/// and WeatherHistoryChart, components-weather.md → Weather history): the window, its bounds from
/// the daily response, the custom range, the measures and the states.
/// </summary>
[Collection(nameof(WeatherWidgetSeam))]
public class WeatherHistorySectionTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 10, 28);
    private static readonly DateOnly Yesterday = Today.AddDays(-1);

    private readonly Mock<IWeatherApiClient> weather = new();
    private readonly List<(DateOnly From, DateOnly To)> requests = [];
    private readonly List<(string Key, WeatherHistorySection.SavedWindow State)> saves = [];
    private WeatherHistorySection.SavedWindow? saved;

    public WeatherHistorySectionTests() => WeatherHistorySection.Today = static () => Today;

    public void Dispose() => WeatherHistorySection.Today = static () => DateOnly.FromDateTime(DateTime.Now);

    // ── The window ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_first_window_is_the_last_365_days_in_one_card_with_facts_chart_and_attribution()
    {
        Serve(measuredFrom: new DateOnly(2025, 3, 2), measuredThrough: Yesterday);
        await using var ctx = Context();

        var section = Render(ctx);

        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));
        Assert.Equal((Yesterday.AddDays(-364), Yesterday), Assert.Single(requests));
        Assert.Contains("365</b> of 365", section.Markup);
        Assert.Single(section.FindComponents<WeatherHistoryChart>());
        Assert.Contains("Weather data from MET Norway", section.Markup);
        // One card, as the contract-terms chart: the picker heads it on the left, the window on the right.
        var head = section.Find(".odc-lc.wx-hist-card > .odc-lc-head");
        Assert.NotNull(head.QuerySelector(".odc-lc-controls .odc-ms-trigger"));
        Assert.NotNull(head.QuerySelector(".odc-lc-controls.end .wx-hist-range"));
        Assert.NotNull(section.Find(".wx-hist-card").QuerySelector("dl.wx-hist-facts"));
        Assert.Empty(section.FindComponents<OdsSegmentedControl>());
        // OdsIconButton draws an SVG icon constant; a Material ligature would render an empty button.
        Assert.All(section.FindComponents<OdsIconButton>(), b => Assert.StartsWith("<", b.Instance.Icon, StringComparison.Ordinal));
        // Nothing is remembered for a place nobody has touched.
        Assert.Empty(saves);
    }

    [Fact]
    public async Task What_the_values_are_is_behind_an_info_button_and_the_attribution_ends_the_ledger()
    {
        Serve(measuredFrom: new DateOnly(2025, 3, 2), measuredThrough: Yesterday);
        await using var ctx = Context();

        var section = Render(ctx);

        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));
        var info = section.FindComponents<OdsIconButton>().Single(b => b.Instance.AriaLabel == "About these values");
        var button = info.Find("button");
        // The tooltip's popover is not linked to its trigger, so the same text describes the button.
        var described = section.Find($"#{button.GetAttribute("aria-describedby")}");
        Assert.Equal(WeatherHistorySection.AboutText(Stations), described.TextContent);
        Assert.Contains("Temperature: Oslo - Blindern, 3 km", described.TextContent);
        Assert.NotNull(section.Find(".wx-hist-card .wx-hist-lead").QuerySelector("button[aria-label='About these values']"));
        // The attribution, which both licences require to be visible, closes the ledger row inside the card.
        var attribution = section.Find(".wx-hist-card .odc-sc-legend > .wx-hist-attr");
        Assert.Contains("Weather data from MET Norway", attribution.TextContent);
        Assert.Empty(section.FindAll(".wx-foot"));
        Assert.DoesNotContain("midnight to midnight", section.Find(".wx-hist-card .odc-sc-legend").TextContent);
    }

    [Fact]
    public async Task The_info_bubble_draws_the_lead_one_row_per_station_and_the_UTC_note()
    {
        Serve(measuredFrom: new DateOnly(2025, 3, 2), measuredThrough: Yesterday);
        await using var ctx = Context();
        // MudBlazor 9.13 opens a tooltip on focus only when the browser reports keyboard-visible focus
        // (MudBlazor #13553); loose interop would answer false, as for a click.
        ctx.JSInterop.Setup<bool>("mudElementRef.isFocusVisible", _ => true).SetResult(true);
        var popover = ctx.Render<MudBlazor.MudPopoverProvider>();

        var section = Render(ctx);
        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));
        section.Find(".wx-hist-lead .mud-tooltip-root").FocusIn();

        popover.WaitForAssertion(() => Assert.NotNull(popover.Find(".wx-hist-about-body")));
        var body = popover.Find(".wx-hist-about-body");
        Assert.Equal(WeatherHistorySection.AboutLead(Stations), body.QuerySelector(".wx-hist-about-lead")!.TextContent);
        Assert.Equal(
            Stations.Select(WeatherMeasures.StationLine),
            body.QuerySelectorAll(".wx-hist-about-list > .wx-hist-about-row").Select(r => r.TextContent));
        Assert.Equal(WeatherHistorySection.DayNote, body.Children[^1].TextContent);
        // The structured bubble does not replace the plain description the trigger is linked to.
        var button = section.Find("button[aria-label='About these values']");
        Assert.Equal(WeatherHistorySection.AboutText(Stations), section.Find($"#{button.GetAttribute("aria-describedby")}").TextContent);
    }

    [Fact]
    public async Task A_measure_whose_group_has_no_station_is_not_offered_and_the_info_says_why()
    {
        stations = [Stations[0], Stations[1], new() { Group = WeatherMeasureGroup.Wind, MaxDistanceKm = 30 }];
        // A wind chart was remembered, from before the wind station was gone.
        saved = new WeatherHistorySection.SavedWindow { Measures = ["wind", "gust"] };
        Serve(measuredFrom: new DateOnly(2025, 3, 2), measuredThrough: Yesterday);
        await using var ctx = Context();

        var section = Render(ctx);

        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));
        Assert.Equal(["temp", "precip"], section.FindComponent<OdsMultiSelect>().Instance.Options.Select(o => o.Value));
        // The remembered measures fall back to what the place measures.
        Assert.Equal([WeatherMeasures.Temperature], section.FindComponent<WeatherHistoryChart>().Instance.Measures);
        Assert.Contains("Wind: no station within 30 km", section.Find($"#{section.Find("button[aria-label='About these values']").GetAttribute("aria-describedby")}").TextContent);
    }

    [Fact]
    public void Before_any_lookup_every_measure_is_offered()
    {
        Assert.Equal(WeatherMeasures.All, WeatherMeasures.Offered([]));
        Assert.StartsWith("Daily values from the MET Norway stations nearest", WeatherHistorySection.AboutText([]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_history_off_place_re_anchors_on_its_last_measured_day_and_says_so()
    {
        var stopped = new DateOnly(2026, 8, 30);
        Serve(measuredFrom: new DateOnly(2026, 1, 1), measuredThrough: stopped);
        await using var ctx = Context();

        var section = Render(ctx, Row(enabled: false));

        section.WaitForAssertion(() => Assert.Equal(2, requests.Count));
        Assert.Equal((new DateOnly(2026, 1, 1), stopped), requests[1]);
        section.WaitForAssertion(() => Assert.Contains("Historical data is turned off for Cabin point.", section.Markup));
    }

    [Fact]
    public async Task A_picker_echoing_the_windows_own_date_is_not_a_pick()
    {
        // MudDatePicker raises DateChanged when its value is set from code; that must not count as a pick.
        Serve(measuredFrom: new DateOnly(2025, 1, 1), measuredThrough: Yesterday);
        await using var ctx = Context();
        var section = Render(ctx);
        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));

        await section.InvokeAsync(() => Picker(section, "From").Instance.ValueChanged.InvokeAsync(Yesterday.AddDays(-364).ToDateTime(TimeOnly.MinValue)));
        await section.InvokeAsync(() => Picker(section, "To").Instance.ValueChanged.InvokeAsync(Yesterday.ToDateTime(TimeOnly.MinValue)));

        Assert.Single(requests);
        Assert.Empty(saves);
    }

    [Fact]
    public async Task Earlier_steps_back_a_whole_window_and_stops_at_the_first_full_one()
    {
        var start = Yesterday.AddDays(-89);
        Serve(measuredFrom: start, measuredThrough: Yesterday);
        saved = new WeatherHistorySection.SavedWindow { From = Yesterday.AddDays(-39) };
        await using var ctx = Context();
        var section = Render(ctx);
        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));

        await section.InvokeAsync(() => Nav(section, "Earlier").Instance.OnClick.InvokeAsync());
        section.WaitForAssertion(() => Assert.Equal((Yesterday.AddDays(-79), Yesterday.AddDays(-40)), requests[^1]));

        // 90 days of history hold two and a quarter 40-day windows: the next step lands on the first full one.
        await section.InvokeAsync(() => Nav(section, "Earlier").Instance.OnClick.InvokeAsync());
        section.WaitForAssertion(() => Assert.Equal((start, start.AddDays(39)), requests[^1]));
        section.WaitForAssertion(() => Assert.True(Nav(section, "Earlier").Instance.Disabled));
    }

    [Fact]
    public async Task Picking_a_from_date_moves_only_that_end_within_the_cap()
    {
        Serve(measuredFrom: new DateOnly(2025, 1, 1), measuredThrough: Yesterday);
        await using var ctx = Context();
        var section = Render(ctx);
        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));
        var from = new DateOnly(2026, 6, 1);

        await section.InvokeAsync(() => Picker(section, "From").Instance.ValueChanged.InvokeAsync(from.ToDateTime(TimeOnly.MinValue)));

        section.WaitForAssertion(() => Assert.Equal((from, Yesterday), requests[^1]));
        // Each end is bounded by the cap measured from the other, so no pick can exceed it.
        Assert.Equal(Yesterday.AddDays(-(WeatherRules.DailyMaxDays - 1)).ToDateTime(TimeOnly.MinValue), Picker(section, "From").Instance.Min);
        Assert.Equal(Yesterday.ToDateTime(TimeOnly.MinValue), Picker(section, "To").Instance.Max);
    }

    [Fact]
    public async Task Clearing_a_date_changes_nothing_because_the_window_always_has_two_ends()
    {
        Serve(measuredFrom: new DateOnly(2025, 1, 1), measuredThrough: Yesterday);
        await using var ctx = Context();
        var section = Render(ctx);
        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));

        await section.InvokeAsync(() => Picker(section, "To").Instance.ValueChanged.InvokeAsync(null));

        Assert.Single(requests);
    }

    // ── Remembered per user and location ──────────────────────────────────────────────────────────

    [Fact]
    public async Task A_window_ending_on_the_newest_day_is_remembered_with_an_open_end()
    {
        Serve(measuredFrom: new DateOnly(2025, 1, 1), measuredThrough: Yesterday);
        await using var ctx = Context();
        var section = Render(ctx);
        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));
        var from = new DateOnly(2026, 6, 1);

        await section.InvokeAsync(() => Picker(section, "From").Instance.ValueChanged.InvokeAsync(from.ToDateTime(TimeOnly.MinValue)));

        var (key, state) = Assert.Single(saves);
        Assert.Equal($"weather-history-{CabinPoint}", key);
        Assert.Equal(from, state.From);
        // "Up to now" means up to now on the next visit, not up to the day it was chosen.
        Assert.Null(state.To);
        Assert.Equal([WeatherMeasures.Temperature], state.Measures);
    }

    [Fact]
    public async Task A_window_ending_earlier_is_remembered_as_both_dates()
    {
        Serve(measuredFrom: new DateOnly(2025, 1, 1), measuredThrough: Yesterday);
        await using var ctx = Context();
        var section = Render(ctx);
        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));
        var to = new DateOnly(2026, 8, 31);

        await section.InvokeAsync(() => Picker(section, "To").Instance.ValueChanged.InvokeAsync(to.ToDateTime(TimeOnly.MinValue)));

        Assert.Equal(to, saves[^1].State.To);
        Assert.Equal(Yesterday.AddDays(-364), saves[^1].State.From);
    }

    [Fact]
    public async Task An_open_end_runs_to_the_newest_day_and_a_closed_one_comes_back_as_it_was()
    {
        Serve(measuredFrom: new DateOnly(2025, 1, 1), measuredThrough: Yesterday);
        saved = new WeatherHistorySection.SavedWindow { From = new DateOnly(2026, 6, 1), Measures = ["wind", "gust"] };
        await using (var ctx = Context())
        {
            var section = Render(ctx);
            section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));
            Assert.Equal((new DateOnly(2026, 6, 1), Yesterday), Assert.Single(requests));
            Assert.Equal([WeatherMeasures.Wind, WeatherMeasures.Gust], section.FindComponent<WeatherHistoryChart>().Instance.Measures);
            Assert.Contains("Strongest gust", section.Markup);
        }

        requests.Clear();
        saved = new WeatherHistorySection.SavedWindow { From = new DateOnly(2026, 6, 1), To = new DateOnly(2026, 7, 31) };
        await using (var ctx = Context())
        {
            var section = Render(ctx);
            section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));
            Assert.Equal((new DateOnly(2026, 6, 1), new DateOnly(2026, 7, 31)), Assert.Single(requests));
        }
    }

    [Fact]
    public async Task Choosing_measures_is_remembered_with_the_window()
    {
        Serve(measuredFrom: new DateOnly(2025, 1, 1), measuredThrough: Yesterday);
        await using var ctx = Context();
        var section = Render(ctx);
        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));

        await section.InvokeAsync(() => section.FindComponent<OdsMultiSelect>().Instance.ValuesChanged.InvokeAsync([WeatherMeasures.Temperature, WeatherMeasures.Precipitation]));

        Assert.Equal([WeatherMeasures.Precipitation], saves[^1].State.Measures);
        Assert.Null(saves[^1].State.To);
    }

    [Theory]
    // An open end runs to the newest day; a remembered From older than the cap moves up to fit.
    [InlineData("2026-06-01", null, "2024-01-01", "2026-06-01", "2026-10-27")]
    [InlineData("2025-01-01", null, "2024-01-01", "2025-10-27", "2026-10-27")]
    // A closed window comes back as it was, pulled inside the stored history if that has shrunk.
    [InlineData("2026-06-01", "2026-07-31", "2024-01-01", "2026-06-01", "2026-07-31")]
    [InlineData("2026-01-01", "2026-07-31", "2026-03-02", "2026-03-02", "2026-07-31")]
    [InlineData("2025-06-01", "2025-07-31", "2026-03-02", "2026-03-02", "2026-10-27")]
    // Nothing remembered: the last 365 days, from the history start when there is less.
    [InlineData(null, null, "2026-03-02", "2026-03-02", "2026-10-27")]
    [InlineData(null, null, "2024-01-01", "2025-10-28", "2026-10-27")]
    public void A_remembered_window_resolves_inside_the_history_and_the_cap(
        string? from, string? to, string earliest, string expectedFrom, string expectedTo)
    {
        var state = from is null ? null : new WeatherHistorySection.SavedWindow
        {
            From = DateOnly.Parse(from),
            To = to is null ? null : DateOnly.Parse(to),
        };

        Assert.Equal((DateOnly.Parse(expectedFrom), DateOnly.Parse(expectedTo)),
            WeatherHistorySection.Resolve(state, new DateOnly(2026, 10, 27), DateOnly.Parse(earliest)));
    }

    [Theory]
    [InlineData(new[] { "wind", "gust" }, new[] { "wind", "gust" })]
    [InlineData(new[] { "precip", "wind" }, new[] { "precip" })]
    [InlineData(new[] { "sunshine" }, new[] { "temp" })]
    public void Remembered_measures_keep_one_unit(string[] saved, string[] expected) =>
        Assert.Equal(expected, WeatherHistorySection.RestoreMeasures(saved));

    // ── States ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task No_station_says_there_is_no_history_and_forecasts_are_unaffected()
    {
        Serve(measuredFrom: null, measuredThrough: null, station: false);
        await using var ctx = Context();

        var section = Render(ctx);

        section.WaitForAssertion(() => Assert.Contains("none for temperature within 25 km, precipitation within 15 km or wind within 30 km", section.Markup));
        Assert.Empty(section.FindComponents<OdsDatePicker>());
    }

    [Fact]
    public async Task Without_a_frost_client_id_an_admin_is_pointed_at_system_settings()
    {
        Serve(measuredFrom: null, measuredThrough: null, configured: false);
        await using var ctx = Context();

        var section = Render(ctx, Row(enabled: true), canSetUp: true, canOpenSettings: true);

        section.WaitForAssertion(() => Assert.Contains("Historical weather service is not configured. See", section.Markup));
        var link = section.Find("a.wx-link");
        Assert.Equal("/settings", link.GetAttribute("href"));
        Assert.Equal("system settings", link.TextContent);
        Assert.DoesNotContain("No MET Norway station", section.Markup);
        Assert.DoesNotContain("check back later", section.Markup);
    }

    [Fact]
    public async Task Without_a_frost_client_id_everyone_else_gets_the_message_without_the_link()
    {
        Serve(measuredFrom: null, measuredThrough: null, configured: false);
        await using var ctx = Context();

        var section = Render(ctx);

        section.WaitForAssertion(() => Assert.Contains("Historical weather service is not configured.", section.Markup));
        Assert.Empty(section.FindAll("a.wx-link"));
    }

    [Fact]
    public async Task History_turned_off_outranks_an_unconfigured_frost()
    {
        // Nothing would be fetched anyway: the place's own switch is the answer, not the instance's setup.
        Serve(measuredFrom: null, measuredThrough: null, configured: false);
        await using var ctx = Context();

        var section = Render(ctx, Row(enabled: false), canSetUp: true, canOpenSettings: true);

        section.WaitForAssertion(() => Assert.Contains("Historical data is turned off for Cabin point.", section.Markup));
        Assert.DoesNotContain("not configured", section.Markup);
    }

    [Fact]
    public async Task History_stored_before_frost_was_unset_still_shows()
    {
        Serve(measuredFrom: new DateOnly(2025, 1, 1), measuredThrough: Yesterday, configured: false);
        await using var ctx = Context();

        var section = Render(ctx, canSetUp: true);

        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));
        Assert.DoesNotContain("not configured", section.Markup);
    }

    [Theory]
    [InlineData(true, "No measured weather yet.")]
    [InlineData(false, "Historical data is turned off for Cabin point.")]
    public async Task Nothing_stored_names_the_reason(bool enabled, string expected)
    {
        Serve(measuredFrom: null, measuredThrough: null);
        await using var ctx = Context();

        var section = Render(ctx, Row(enabled));

        section.WaitForAssertion(() => Assert.Contains(expected, section.Markup));
    }

    [Fact]
    public async Task A_429_rests_with_try_again_and_no_attribution()
    {
        weather.Setup(w => w.DailyAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherDailyResponse>.Failure(HttpStatusCode.TooManyRequests, new ApiProblem { Status = 429 }));
        await using var ctx = Context();

        var section = Render(ctx);

        section.WaitForAssertion(() => Assert.Contains("Weather is resting for a moment", section.Markup));
        Assert.Contains("Try again", section.Markup);
        Assert.DoesNotContain("Weather data from MET Norway", section.Markup);
    }

    // ── The chart ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_missing_day_breaks_the_band_and_a_lone_day_is_a_bar_with_a_dot()
    {
        var from = new DateOnly(2026, 10, 1);
        // Days 0–2 measured, 3–4 missing, 5 alone, 6 missing, 7–9 measured.
        int[] measured = [0, 1, 2, 5, 7, 8, 9];
        await using var ctx = Context();

        var chart = ctx.Render<WeatherHistoryChart>(p => p
            .Add(c => c.Days, [.. measured.Select(i => Day(from.AddDays(i), 2 + i))])
            .Add(c => c.From, from).Add(c => c.To, from.AddDays(9)).Add(c => c.LocationName, "Cabin"));

        Assert.Equal(2, chart.FindAll(".odc-line-svg path.wx-hist-band").Count);
        Assert.Single(chart.FindAll(".odc-line-svg rect.wx-hist-band"));
        Assert.Equal(2, chart.FindAll(".odc-line-svg polyline.wx-hist-mean").Count);
        Assert.Single(chart.FindAll(".odc-line-svg circle.wx-hist-dot"));
        Assert.Contains("3 of 10 days were not measured", chart.Markup);
        Assert.Contains("Break: not measured", chart.Markup);
        // High, low and mean, plus the Measured at column (#659): a not-measured row still spans every column.
        Assert.Equal(3, chart.FindAll("td[colspan='4']").Count);
    }

    // ── Measured at (#659 §3.3) ─────────────────────────────────────────────────────────────────

    private static readonly DateOnly StationFrom = new(2026, 10, 1);

    /// <summary>
    /// Five days: 0 measured at SN18700 before the site moved, 1 after it (a new site version, a new name), 2 not
    /// measured with no temperature station that day, 3 not measured although a station was assigned, 4 measured
    /// with no entry in the per-day list (an old backend).
    /// </summary>
    private static IRenderedComponent<WeatherHistoryChart> StationChart(BunitContext ctx, string[]? measures = null) =>
        ctx.Render<WeatherHistoryChart>(p => p
            .Add(c => c.Days, [Day(StationFrom, 2), Day(StationFrom.AddDays(1), 3), Day(StationFrom.AddDays(4), 4)])
            .Add(c => c.From, StationFrom).Add(c => c.To, StationFrom.AddDays(4)).Add(c => c.LocationName, "Cabin")
            .Add(c => c.Measures, measures ?? [WeatherMeasures.Temperature])
            .Add(c => c.ObservedDayStations,
            [
                new WeatherObservedDayStations { Date = StationFrom, SiteVersion = 1, TemperatureStationId = "SN18700", PrecipitationStationId = "SN18700" },
                new WeatherObservedDayStations { Date = StationFrom.AddDays(1), SiteVersion = 2, TemperatureStationId = "SN18700" },
                new WeatherObservedDayStations { Date = StationFrom.AddDays(2), SiteVersion = 2, TemperatureStationId = null },
                new WeatherObservedDayStations { Date = StationFrom.AddDays(3), SiteVersion = 2, TemperatureStationId = "SN18700" },
            ])
            .Add(c => c.ObservationStations,
            [
                new WeatherHistoryStation { StationId = "SN18700", SiteVersion = 1, Name = "Oslo - Blindern", DistanceKm = 3 },
                new WeatherHistoryStation { StationId = "SN18700", SiteVersion = 2, Name = "Oslo - Blindern II\u202E" },
            ]));

    [Fact]
    public async Task The_tooltip_names_the_station_of_the_day_and_its_site_version()
    {
        await using var ctx = Context();
        var chart = StationChart(ctx);
        var hits = chart.FindAll("rect.odc-lc-hit");

        hits[0].MouseEnter();
        Assert.Equal("Measured at Oslo - Blindern, 3 km", chart.Find(".odc-lc-tip .wx-hist-tip-st").TextContent);
        Assert.NotNull(chart.Find(".odc-lc-tip .wx-hist-tip-st bdi"));

        // The point moved: the next day reads the new site's row, its name cleaned of the bidi override.
        chart.FindAll("rect.odc-lc-hit")[1].MouseEnter();
        Assert.Equal("Measured at Oslo - Blindern II", chart.Find(".odc-lc-tip .wx-hist-tip-st").TextContent);

        chart.FindAll("rect.odc-lc-hit")[2].MouseEnter();
        var tip = chart.Find(".odc-lc-tip");
        Assert.Equal("No temperature station that day", tip.QuerySelector(".wx-hist-tip-gap")!.TextContent);
        Assert.DoesNotContain("Not measured", tip.TextContent);

        chart.FindAll("rect.odc-lc-hit")[3].MouseEnter();
        tip = chart.Find(".odc-lc-tip");
        Assert.Contains("Not measured — the station didn’t report this day", tip.TextContent);
        Assert.Empty(tip.QuerySelectorAll(".wx-hist-tip-st"));

        // A day the response names no station for has no line at all.
        chart.FindAll("rect.odc-lc-hit")[4].MouseEnter();
        tip = chart.Find(".odc-lc-tip");
        Assert.Empty(tip.QuerySelectorAll(".wx-hist-tip-st"));
        Assert.Empty(tip.QuerySelectorAll(".wx-hist-tip-gap"));
    }

    [Fact]
    public async Task The_line_follows_the_plotted_group()
    {
        await using var ctx = Context();
        var chart = StationChart(ctx, [WeatherMeasures.Precipitation]);

        chart.FindAll("rect.odc-lc-hit")[1].MouseEnter();
        Assert.Equal("No precipitation station that day", chart.Find(".odc-lc-tip .wx-hist-tip-gap").TextContent);
    }

    [Fact]
    public async Task The_keyboard_readout_ends_with_the_station_sentence()
    {
        await using var ctx = Context();
        var chart = StationChart(ctx);
        var plot = chart.Find(".odc-lc-plot");

        plot.Focus();
        plot.KeyDown("ArrowLeft");
        Assert.EndsWith(": not measured", chart.Find(".odc-sr-only[aria-live]").TextContent);
        plot.KeyDown("ArrowLeft");
        Assert.EndsWith(": No temperature station that day", chart.Find(".odc-sr-only[aria-live]").TextContent);
        plot.KeyDown("ArrowLeft");
        plot.KeyDown("ArrowLeft");
        Assert.EndsWith("mean 2°. Measured at Oslo - Blindern, 3 km.", chart.Find(".odc-sr-only[aria-live]").TextContent);
    }

    [Fact]
    public async Task The_table_has_a_measured_at_column_and_the_no_station_row_spans_it()
    {
        await using var ctx = Context();
        var chart = StationChart(ctx);

        Assert.Equal(["Date", "High", "Low", "Mean", "Measured at"], chart.FindAll("thead th").Select(th => th.TextContent));
        var rows = chart.FindAll("tbody tr");
        Assert.Equal("Measured at Oslo - Blindern, 3 km", rows[0].QuerySelectorAll("td")[^1].TextContent);
        Assert.NotNull(rows[0].QuerySelector("td:last-child > bdi"));
        Assert.Equal("Measured at Oslo - Blindern II", rows[1].QuerySelectorAll("td")[^1].TextContent);
        Assert.Equal("No temperature station that day", rows[2].QuerySelector("td[colspan='4']")!.TextContent);
        Assert.Equal("Not measured", rows[3].QuerySelector("td[colspan='4']")!.TextContent);
        // No entry for the day: the cell is there and reads as the table's other empty values do.
        Assert.Equal(4, rows[4].QuerySelectorAll("td").Length);
        Assert.Equal("—", rows[4].QuerySelectorAll("td")[^1].TextContent);
    }

    [Fact]
    public async Task The_section_hands_the_day_stations_to_the_chart()
    {
        dayStationId = "SN18700";
        Serve(measuredFrom: new DateOnly(2025, 3, 2), measuredThrough: Yesterday);
        await using var ctx = Context();

        var section = Render(ctx);

        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));
        var chart = section.FindComponent<WeatherHistoryChart>().Instance;
        Assert.Equal(365, chart.ObservedDayStations.Count);
        Assert.Equal("SN18700", Assert.Single(chart.ObservationStations).StationId);
        Assert.Contains("Measured at Oslo - Blindern, 3 km", section.Find("tbody tr:last-child td:last-child").TextContent);
    }

    [Fact]
    public async Task Precipitation_draws_a_bar_per_measured_day_and_shades_the_missing_ones()
    {
        var from = new DateOnly(2026, 10, 1);
        int[] measured = [0, 1, 2, 5, 7, 8, 9];
        await using var ctx = Context();

        var chart = ctx.Render<WeatherHistoryChart>(p => p
            .Add(c => c.Days, [.. measured.Select(i => Day(from.AddDays(i), 2 + i))])
            .Add(c => c.From, from).Add(c => c.To, from.AddDays(9)).Add(c => c.LocationName, "Cabin")
            .Add(c => c.Measures, [WeatherMeasures.Precipitation]));

        Assert.Equal(7, chart.FindAll(".odc-line-svg rect.wx-hist-bar-mark").Count);
        // A missing bar would read as a dry day, so the day is shaded instead.
        Assert.Equal(3, chart.FindAll(".odc-line-svg rect.wx-hist-nodata").Count);
        Assert.Empty(chart.FindAll(".odc-line-svg .wx-hist-band"));
        Assert.Contains("Shaded: not measured", chart.Markup);
        // (1+1.5+2+3.5+4.5+5+5.5) = 23 mm over the window; the amount axis names its unit once.
        Assert.Contains("23.0 mm total", chart.Find(".odc-sc-legend").TextContent);
        Assert.Contains(">mm</text>", chart.Markup);
        Assert.Equal(["Date", "Precipitation", "Measured at"], chart.FindAll("thead th").Select(th => th.TextContent));
    }

    [Fact]
    public async Task Wind_and_gusts_share_the_metres_per_second_axis_told_apart_by_shape()
    {
        var from = new DateOnly(2026, 10, 1);
        await using var ctx = Context();

        var chart = ctx.Render<WeatherHistoryChart>(p => p
            .Add(c => c.Days, [.. Enumerable.Range(0, 10).Select(i => Day(from.AddDays(i), 5))])
            .Add(c => c.From, from).Add(c => c.To, from.AddDays(9)).Add(c => c.LocationName, "Cabin")
            .Add(c => c.Measures, [WeatherMeasures.Wind, WeatherMeasures.Gust]));

        Assert.Single(chart.FindAll(".odc-line-svg polyline.wx-hist-series:not(.thin)"));
        Assert.Single(chart.FindAll(".odc-line-svg polyline.wx-hist-series.thin"));
        // Gusts carry a dot per day up to 90 days; mean wind is the plain line.
        Assert.Equal(10, chart.FindAll(".odc-line-svg circle").Count);
        var ledger = chart.Find(".odc-sc-legend").TextContent;
        Assert.Contains("3.0 m/s avg", ledger);
        Assert.Contains("8.0 m/s max", ledger);
        Assert.DoesNotContain("not measured", ledger);
        Assert.Contains(">m/s</text>", chart.Markup);
        Assert.Contains("mean wind and gusts", chart.Find("svg").GetAttribute("aria-label"));
    }

    [Fact]
    public async Task Choosing_a_measure_in_another_unit_replaces_the_selection_and_its_facts()
    {
        Serve(measuredFrom: new DateOnly(2025, 3, 2), measuredThrough: Yesterday);
        await using var ctx = Context();
        var section = Render(ctx);
        section.WaitForAssertion(() => Assert.Contains("Days measured", section.Markup));
        var picker = section.FindComponent<OdsMultiSelect>();
        Assert.Equal("Measures", picker.Instance.Label);
        // Only a selected row carries its hue.
        Assert.Equal(["var(--brand-text)", null, null, null], picker.Instance.Options.Select(o => o.IconColor));

        await section.InvokeAsync(() => picker.Instance.ValuesChanged.InvokeAsync([WeatherMeasures.Temperature, WeatherMeasures.Precipitation]));

        Assert.Equal([WeatherMeasures.Precipitation], section.FindComponent<WeatherHistoryChart>().Instance.Measures);
        Assert.Contains("Wettest day", section.Markup);
        Assert.Contains("Days with precipitation", section.Markup);
        Assert.DoesNotContain("Average of daily means", section.Markup);
        // A change of measure is client-side: one response carries every measure.
        Assert.Single(requests);
    }

    [Theory]
    [InlineData(new[] { "temp" }, new[] { "temp", "precip" }, new[] { "precip" })]
    [InlineData(new[] { "wind" }, new[] { "wind", "gust" }, new[] { "wind", "gust" })]
    [InlineData(new[] { "wind", "gust" }, new[] { "gust" }, new[] { "gust" })]
    [InlineData(new[] { "precip" }, new string[0], new[] { "precip" })]
    [InlineData(new[] { "wind", "gust" }, new[] { "wind", "gust", "temp" }, new[] { "temp" })]
    public void The_selection_never_empties_and_never_mixes_units(string[] current, string[] next, string[] expected) =>
        Assert.Equal(expected, WeatherMeasures.NextSelection(current, next));

    [Fact]
    public void The_window_facts_follow_the_unit_plotted()
    {
        var from = new DateOnly(2026, 10, 1);
        var days = Enumerable.Range(0, 4).Select(i => Day(from.AddDays(i), i * 2)).ToList();

        var mm = WeatherHistorySection.FactsFor(days, 5, "mm");
        Assert.Equal(["Total", "Wettest day", "Days with precipitation", "Days measured"], mm.Select(f => f.Label));
        Assert.Equal("6.0 mm", mm[0].Value);
        Assert.Equal(from.AddDays(3), mm[1].Date);
        // Day 0 has 0 mm, below the 0.1 mm a gauge reports.
        Assert.Equal("3", mm[2].Value);
        Assert.Equal((" of 5"), mm[3].After);

        var ms = WeatherHistorySection.FactsFor(days, 5, "ms");
        Assert.Equal(["Average wind", "Windiest day", "Strongest gust", "Days measured"], ms.Select(f => f.Label));
        Assert.Equal("8.0 m/s", ms[2].Value);
    }

    [Fact]
    public void A_year_is_labelled_by_month_with_the_year_on_january_and_the_first_label()
    {
        var labels = WeatherHistoryChart.DateLabels(new DateOnly(2025, 10, 28), 365, 1100);

        Assert.Equal("Nov 2025", labels[0].Text);
        Assert.Contains(labels, l => l.Text == "Jan 2026");
        Assert.Contains(labels, l => l.Text == "Feb");
        Assert.All(labels, l => Assert.True(l.Start));
    }

    [Fact]
    public void Up_to_ninety_days_is_labelled_from_the_newest_day_back()
    {
        var labels = WeatherHistoryChart.DateLabels(new DateOnly(2026, 9, 1), 60, 1100);

        Assert.Equal(59, labels[^1].Index);
        Assert.All(labels, l => Assert.False(l.Start));
    }

    [Theory]
    [InlineData("2026-10-27", 60, "2026-08-29", "2026-10-27")]
    [InlineData("2026-12-01", 60, "2026-08-29", "2026-10-27")]
    [InlineData("2026-03-01", 60, "2026-03-02", "2026-04-30")]
    [InlineData("2026-03-01", 365, "2026-03-02", "2026-10-27")]
    public void A_step_stays_whole_and_inside_the_stored_history(string end, int days, string from, string to) =>
        Assert.Equal((DateOnly.Parse(from), DateOnly.Parse(to)), WeatherHistorySection.Place(
            DateOnly.Parse(end), days, new DateOnly(2026, 3, 2), new DateOnly(2026, 10, 27)));

    // ── Harness ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The weather point nearest the cabin (issues #387, #665).</summary>
    private static readonly Guid CabinPoint = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <summary>The cabin's nearest point; <paramref name="enabled"/> is historical data — the half this section follows.</summary>
    private static MatchedWeatherPoint Row(bool enabled) => new()
    {
        WeatherPointId = CabinPoint,
        Name = "Cabin point",
        ForecastEnabled = true,
        HistoryEnabled = enabled,
        HasStoredHistory = true,
    };

    private static WeatherDaySummary Day(DateOnly date, decimal mean) => new()
    {
        Date = date,
        Observed = new WeatherDayObserved
        {
            MinTempC = mean - 3,
            MaxTempC = mean + 3,
            MeanTempC = mean,
            PrecipitationMm = mean / 2,
            MeanWindSpeedMps = 3,
            MaxWindGustMps = 8,
        },
    };

    /// <summary>Answers every daily request with each measured day of the range, and the given bounds.</summary>
    /// <summary>Every group measured at a station near the cabin — the ordinary case.</summary>
    private static readonly IReadOnlyList<WeatherStationRef> Stations =
    [
        new() { Group = WeatherMeasureGroup.Temperature, Name = "Oslo - Blindern", DistanceKm = 3, MaxDistanceKm = 25 },
        new() { Group = WeatherMeasureGroup.Precipitation, Name = "Oslo - Hovin", DistanceKm = 2, MaxDistanceKm = 15 },
        new() { Group = WeatherMeasureGroup.Wind, Name = "Oslo - Blindern", DistanceKm = 3, MaxDistanceKm = 30 },
    ];

    private IReadOnlyList<WeatherStationRef> stations = Stations;

    /// <summary>The temperature station every served day names (#659); null serves no per-day stations at all.</summary>
    private string? dayStationId;

    private void Serve(DateOnly? measuredFrom, DateOnly? measuredThrough, bool station = true, bool configured = true) =>
        weather.Setup(w => w.DailyAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), CabinPoint, It.IsAny<CancellationToken>()))
            .ReturnsAsync((DateOnly from, DateOnly to, Guid? _, CancellationToken _) =>
            {
                requests.Add((from, to));
                var days = measuredFrom is { } first && measuredThrough is { } last
                    ? Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(from.AddDays)
                        .Where(d => d >= first && d <= last).Select(d => Day(d, 5)).ToList()
                    : [];
                return ApiResult<WeatherDailyResponse>.Success(new WeatherDailyResponse
                {
                    Point = new WeatherPointRef { WeatherPointId = CabinPoint, Name = "Cabin point" },
                    Status = days.Count > 0 ? WeatherStatus.Ok : WeatherStatus.NoData,
                    Days = days,
                    History = new WeatherHistoryBounds { MeasuredFrom = measuredFrom, MeasuredThrough = measuredThrough, HasObservationStation = station, ObservationsConfigured = configured, Stations = stations },
                    ObservedDayStations = [.. days.Select(d => new WeatherObservedDayStations { Date = d.Date, SiteVersion = 1, TemperatureStationId = dayStationId })],
                    ObservationStations = dayStationId is null ? [] : [new WeatherHistoryStation { StationId = dayStationId, SiteVersion = 1, Name = "Oslo - Blindern", DistanceKm = 3 }],
                }, HttpStatusCode.OK);
            });

    /// <summary>The section reads one point; with no <paramref name="row"/> the cabin point's history is on.</summary>
    private IRenderedComponent<WeatherHistorySection> Render(
        BunitContext ctx, MatchedWeatherPoint? row = null, bool canSetUp = false, bool canOpenSettings = false) =>
        ctx.Render<WeatherHistorySection>(p => p.Add(c => c.WeatherPointId, (row ?? Row(enabled: true)).WeatherPointId)
            .Add(c => c.PointName, (row ?? Row(enabled: true)).Name)
            .Add(c => c.HistoryOff, !(row ?? Row(enabled: true)).HistoryEnabled)
            .Add(c => c.CanSetUp, canSetUp).Add(c => c.CanOpenSettings, canOpenSettings));

    private static IRenderedComponent<OdsIconButton> Nav(IRenderedComponent<WeatherHistorySection> section, string direction) =>
        section.FindComponents<OdsIconButton>().Single(b => b.Instance.AriaLabel.StartsWith(direction, StringComparison.Ordinal));

    private static IRenderedComponent<OdsDatePicker> Picker(IRenderedComponent<WeatherHistorySection> section, string end) =>
        section.FindComponents<OdsDatePicker>().Single(p => p.Instance.AriaLabel == end);

    private BunitContext Context()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton(weather.Object);
        var pageState = new Mock<IPageStateService>();
        pageState.Setup(p => p.LoadAsync<WeatherHistorySection.SavedWindow>(It.IsAny<string>())).ReturnsAsync(() => saved);
        pageState.Setup(p => p.QueueSave(It.IsAny<string>(), It.IsAny<WeatherHistorySection.SavedWindow>()))
            .Callback((string key, WeatherHistorySection.SavedWindow state) => saves.Add((key, state)));
        ctx.Services.AddSingleton(pageState.Object);
        return ctx;
    }
}
