using System.Net;
using Bunit;
using Moq;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Weather;
using Odyssey.Dtos.Weather;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The Hourly history switch, its counts and refusals, and the list chip (issue #724; DS docs/components-weather.md
/// "The weather switches" and the Weather points list).
/// </summary>
public partial class WeatherPointsUiTests
{
    private static IRenderedComponent<ProvidersHost> HourlySettings(Bunit.BunitContext ctx, ExistingWeatherPoint point,
        int hourlyCount = 0, int? cap = 5, int? requestLimit = 48) =>
        ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointDialog>(d => d
            .Add(x => x.Open, true)
            .Add(x => x.Point, point)
            .Add(x => x.Cap, cap)
            .Add(x => x.HourlyCount, hourlyCount)
            .Add(x => x.HourlyRequestLimit, requestLimit)));

    private static IRenderedComponent<OdsSwitch> Switch(IRenderedComponent<ProvidersHost> cut, string label)
    {
        var suffix = label == "Hourly history" ? "-hh-l" : "-hs-l";
        return cut.FindComponents<OdsSwitch>().Single(s => s.Instance.AriaLabelledBy?.EndsWith(suffix, StringComparison.Ordinal) == true);
    }

    private static string HourlyRow(IRenderedComponent<ProvidersHost> cut) =>
        cut.FindAll(".wx-toggle").Single(r => r.QuerySelector(".wx-toggle-label")?.TextContent.Trim() == "Hourly history").TextContent;

    [Fact]
    public async Task Hourly_history_sits_under_historical_data_only_while_it_is_on_and_explains_each_state()
    {
        var point = Point("Oslo", OsloId) with { HourlyHistoryEnabled = true };
        await using var ctx = PageContext(Weather(point), AdminClaims);
        var cut = HourlySettings(ctx, point, hourlyCount: 2);

        cut.WaitForAssertion(() => Assert.Contains("Hourly history", cut.Markup));
        var row = cut.FindAll(".wx-toggle").Single(r => r.TextContent.Contains("Hourly history", StringComparison.Ordinal));
        Assert.Contains("wx-toggle-sub", row.ClassName);
        // The limit as served by settings, and the count with this point in it.
        Assert.Contains("older hours fill in, newest first, up to 48 requests a day.", row.TextContent);
        Assert.Contains("2 of 5 points with hourly history.", row.TextContent);

        await cut.InvokeAsync(() => Switch(cut, "Hourly history").Instance.CheckedChanged.InvokeAsync(false));
        Assert.Contains("Weather history shows this point’s measured weather a value per day.", HourlyRow(cut));
        Assert.Contains("1 of 5 points with hourly history.", HourlyRow(cut));

        await cut.InvokeAsync(() => Switch(cut, "Historical data").Instance.CheckedChanged.InvokeAsync(false));
        Assert.DoesNotContain("Hourly history", cut.Markup);
    }

    [Fact]
    public async Task Off_on_a_point_with_stored_hours_says_they_stay_and_an_unreadable_limit_names_no_number()
    {
        var point = Point("Oslo", OsloId) with { HasObservedHours = true };
        await using var ctx = PageContext(Weather(point), AdminClaims);
        var cut = HourlySettings(ctx, point, cap: null, requestLimit: null);

        cut.WaitForAssertion(() => Assert.Contains("No more hours are fetched. Stored hours stay and are still shown.", HourlyRow(cut)));
        Assert.DoesNotContain("points with hourly history", HourlyRow(cut));

        await cut.InvokeAsync(() => Switch(cut, "Hourly history").Instance.CheckedChanged.InvokeAsync(true));
        Assert.Contains("older hours fill in, newest first.", HourlyRow(cut));
        Assert.DoesNotContain("requests a day", HourlyRow(cut));
    }

    [Fact]
    public async Task Save_sends_hourly_only_with_history_so_turning_history_off_sends_it_off()
    {
        var point = Point("Oslo", OsloId) with { HourlyHistoryEnabled = true };
        var weather = Weather(point);
        var sent = new List<UpdateWeatherPoint>();
        weather.Setup(w => w.UpdatePointAsync(OsloId, It.IsAny<UpdateWeatherPoint>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, UpdateWeatherPoint r, CancellationToken _) => sent.Add(r))
            .ReturnsAsync(ApiResult<WeatherPointUpdateResult>.Failure(HttpStatusCode.Conflict, new ApiProblem { Status = 409, Code = "stale" }));
        await using var ctx = PageContext(weather, AdminClaims);
        var cut = HourlySettings(ctx, point, hourlyCount: 1);
        cut.WaitForAssertion(() => Assert.Contains("Hourly history", cut.Markup));

        await Press(cut, "Save");
        cut.WaitForAssertion(() => Assert.Single(sent));
        Assert.True(sent[0].HourlyHistoryEnabled);
    }

    [Fact]
    public async Task Turning_historical_data_off_sends_hourly_off_even_though_the_switch_was_on()
    {
        var point = Point("Oslo", OsloId) with { HourlyHistoryEnabled = true };
        var weather = Weather(point);
        UpdateWeatherPoint? sent = null;
        weather.Setup(w => w.UpdatePointAsync(OsloId, It.IsAny<UpdateWeatherPoint>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, UpdateWeatherPoint r, CancellationToken _) => sent = r)
            .ReturnsAsync(Ok(new WeatherPointUpdateResult { Point = point }));
        await using var ctx = PageContext(weather, AdminClaims);
        var cut = HourlySettings(ctx, point, hourlyCount: 1);
        cut.WaitForAssertion(() => Assert.Contains("Hourly history", cut.Markup));

        await cut.InvokeAsync(() => Switch(cut, "Historical data").Instance.CheckedChanged.InvokeAsync(false));
        await Press(cut, "Save");

        cut.WaitForAssertion(() => Assert.NotNull(sent));
        Assert.False(sent!.HourlyHistoryEnabled);
    }

    [Fact]
    public async Task At_the_limit_switching_it_on_warns_before_saving_but_a_point_already_counted_does_not()
    {
        var off = Point("Oslo", OsloId);
        await using (var ctx = PageContext(Weather(off), AdminClaims))
        {
            var cut = HourlySettings(ctx, off, hourlyCount: 5);
            cut.WaitForAssertion(() => Assert.Contains("Hourly history", cut.Markup));
            Assert.DoesNotContain("All 5 points with hourly history are in use", cut.Markup);

            await cut.InvokeAsync(() => Switch(cut, "Hourly history").Instance.CheckedChanged.InvokeAsync(true));
            Assert.Contains("All 5 points with hourly history are in use. Saving will be refused unless another point turns it off.", cut.Markup);
        }

        var on = Point("Oslo", OsloId) with { HourlyHistoryEnabled = true };
        await using (var ctx = PageContext(Weather(on), AdminClaims))
        {
            var cut = HourlySettings(ctx, on, hourlyCount: 5);
            cut.WaitForAssertion(() => Assert.Contains("5 of 5 points with hourly history.", HourlyRow(cut)));
            Assert.DoesNotContain("All 5 points with hourly history are in use", cut.Markup);
        }
    }

    [Fact]
    public async Task The_hourly_cap_422_keeps_the_switch_on_says_why_under_it_and_focuses_it()
    {
        var point = Point("Oslo", OsloId);
        var weather = Weather(point);
        weather.Setup(w => w.UpdatePointAsync(OsloId, It.IsAny<UpdateWeatherPoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPointUpdateResult>.Failure(HttpStatusCode.UnprocessableEntity, new ApiProblem
            {
                Status = 422,
                Errors = new Dictionary<string, string[]> { ["hourlyHistoryEnabled"] = ["5 of 5 weather points already keep hourly history."] },
            }));
        await using var ctx = PageContext(weather, AdminClaims);
        var cut = HourlySettings(ctx, point, hourlyCount: 5);
        cut.WaitForAssertion(() => Assert.Contains("Hourly history", cut.Markup));
        await cut.InvokeAsync(() => Switch(cut, "Hourly history").Instance.CheckedChanged.InvokeAsync(true));

        await Press(cut, "Save");

        cut.WaitForAssertion(() => Assert.Contains(
            "5 of 5 points with hourly history are in use. Turn hourly history off for another point, or raise the limit in System settings → Weather.",
            cut.Find(".wx-toggle.error [role=alert]").TextContent));
        Assert.True(Switch(cut, "Hourly history").Instance.Checked);
        var row = cut.Find(".wx-toggle.error");
        Assert.Equal(row.Id, ctx.JSInterop.Invocations.Last(i => i.Identifier == "odsFocusFirstIn").Arguments[0]);
        Assert.Null(cut.FindComponents<OdsProblemAlert>().FirstOrDefault(a => a.Instance.Title == "The weather point couldn’t be saved"));
    }

    [Fact]
    public async Task A_held_cap_gate_is_the_dialogs_problem_alert_and_keeps_every_input()
    {
        var point = Point("Oslo", OsloId);
        var weather = Weather(point);
        weather.Setup(w => w.UpdatePointAsync(OsloId, It.IsAny<UpdateWeatherPoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPointUpdateResult>.Failure(HttpStatusCode.ServiceUnavailable,
                new ApiProblem { Status = 503, Code = "cap-gate-busy" }));
        await using var ctx = PageContext(weather, AdminClaims);
        var cut = HourlySettings(ctx, point);
        cut.WaitForAssertion(() => Assert.Contains("Hourly history", cut.Markup));
        await cut.InvokeAsync(() => Switch(cut, "Hourly history").Instance.CheckedChanged.InvokeAsync(true));

        await Press(cut, "Save");

        cut.WaitForAssertion(() => Assert.Contains(
            "Another weather point is being switched on right now. Nothing was saved — try again in a moment.", cut.Markup));
        Assert.True(Switch(cut, "Hourly history").Instance.Checked);
        Assert.Contains(ctx.JSInterop.Invocations, i => i.Identifier is "odsFocus" or "odsFocusById" or "odsFocusFirstIn"
            && i.Arguments.Count > 0 && i.Arguments[0] is string id && id.EndsWith("-feed-problem", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_list_shows_an_hourly_chip_only_where_hourly_history_takes_effect_and_counts_only_those()
    {
        var effective = Point("Oslo", OsloId) with { HourlyHistoryEnabled = true };
        var historyOff = Point("Bergen", Guid.NewGuid()) with { HourlyHistoryEnabled = true, HistoryEnabled = false };
        await using var ctx = PageContext(Weather(effective, historyOff), AdminClaims);

        var page = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointsPage>());

        page.WaitForAssertion(() => Assert.Contains("Oslo", page.Markup));
        Assert.Single(page.FindAll(".odc-chip, .ods-chip, [class*=chip]"), c => c.TextContent.Trim() == "Hourly history");
        Assert.True(WeatherPointsPage.HasHourlyInEffect(effective));
        Assert.False(WeatherPointsPage.HasHourlyInEffect(historyOff));
        Assert.False(WeatherPointsPage.HasHourlyInEffect(effective with { PurgeInProgress = true }));
    }
}
