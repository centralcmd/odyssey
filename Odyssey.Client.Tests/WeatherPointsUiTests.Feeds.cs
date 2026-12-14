using System.Net;
using Bunit;
using Moq;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Weather;
using Odyssey.Dtos.Weather;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>The MET feed switches, chips and tiles on the weather points page (issue #699 §3.3–§3.4).</summary>
public partial class WeatherPointsUiTests
{
    private static ExistingWeatherPoint WithFeeds(ExistingWeatherPoint p, params WeatherPointFeed[] feeds) => p with { Feeds = feeds };

    [Fact]
    public async Task Save_sends_all_four_feed_switches_as_shown()
    {
        var point = WithFeeds(Point("Oslo", OsloId), new WeatherPointFeed { Kind = WeatherFeedKind.Alerts, Enabled = true },
            new WeatherPointFeed { Kind = WeatherFeedKind.Moon, Enabled = true });
        var weather = Weather(point);
        UpdateWeatherPoint? sent = null;
        weather.Setup(w => w.UpdatePointAsync(OsloId, It.IsAny<UpdateWeatherPoint>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, UpdateWeatherPoint r, CancellationToken _) => sent = r)
            .ReturnsAsync(Ok(new WeatherPointUpdateResult { Point = point }));
        await using var ctx = PageContext(weather, AdminClaims);
        var cut = Settings(ctx, point);

        await Press(cut, "Save");

        cut.WaitForAssertion(() => Assert.NotNull(sent));
        Assert.Equal((true, false, true, false), (sent!.AlertsEnabled, sent.SunEnabled, sent.MoonEnabled, sent.AirQualityEnabled));
    }

    [Fact]
    public async Task A_feed_capacity_422_turns_its_switch_off_and_says_why_under_it()
    {
        var point = WithFeeds(Point("Oslo", OsloId), new WeatherPointFeed { Kind = WeatherFeedKind.AirQuality, Enabled = true });
        var weather = Weather(point);
        weather.Setup(w => w.UpdatePointAsync(OsloId, It.IsAny<UpdateWeatherPoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPointUpdateResult>.Failure(HttpStatusCode.UnprocessableEntity, new ApiProblem
            {
                Status = 422,
                Errors = new Dictionary<string, string[]> { ["airQualityEnabled"] = ["5 of 5 air-quality points are in use."] },
            }));
        await using var ctx = PageContext(weather, AdminClaims);
        var cut = Settings(ctx, point);

        await Press(cut, "Save");

        cut.WaitForAssertion(() => Assert.Contains("5 of 5 air-quality points are in use. Air quality was turned off.", cut.Find(".wx-toggle-error").TextContent));
        var row = cut.Find(".wx-toggle.error");
        Assert.Contains("Air quality", row.TextContent);
        // Focus lands on the switch through its row: OdsSwitch renders its own input id.
        var focus = ctx.JSInterop.Invocations.Single(i => i.Identifier == "odsFocusFirstIn");
        Assert.Equal(row.Id, focus.Arguments[0]);
        Assert.NotNull(row.QuerySelector("input[type=checkbox]"));
        Assert.Null(cut.FindComponents<OdsProblemAlert>().FirstOrDefault(a => a.Instance.Title == "The weather point couldn’t be saved"));
    }

    [Fact]
    public async Task A_422_on_an_unknown_key_shows_the_problem_alert_and_never_echoes_the_key()
    {
        var point = Point("Oslo", OsloId);
        var weather = Weather(point);
        weather.Setup(w => w.UpdatePointAsync(OsloId, It.IsAny<UpdateWeatherPoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPointUpdateResult>.Failure(HttpStatusCode.UnprocessableEntity, new ApiProblem
            {
                Status = 422,
                Detail = "The request could not be processed.",
                Errors = new Dictionary<string, string[]> { ["<img src=x>"] = ["nope"] },
            }));
        await using var ctx = PageContext(weather, AdminClaims);
        var cut = Settings(ctx, point);

        await Press(cut, "Save");

        cut.WaitForAssertion(() => Assert.Contains("The weather point couldn’t be saved", cut.Markup));
        Assert.Empty(cut.FindAll(".wx-toggle-error"));
        Assert.DoesNotContain("<img src=x>", cut.Markup);
    }

    [Theory]
    [InlineData(WeatherFeedBackfillState.InProgress, "Fetching history · 40 days left · 3 requests today")]
    [InlineData(WeatherFeedBackfillState.Complete, "History complete")]
    public void A_feed_tile_says_when_it_was_checked_and_how_its_history_stands(WeatherFeedBackfillState state, string backfill)
    {
        using var ctx = new Bunit.BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(ctx.Services, Weather().Object);
        MudBlazor.Services.ServiceCollectionExtensions.AddMudServices(ctx.Services);
        var point = WithFeeds(Point("Oslo", OsloId), new WeatherPointFeed
        {
            Kind = WeatherFeedKind.Sun,
            Enabled = true,
            Backfill = new() { State = state, Remaining = 40, RequestsUsedToday = 3 },
        });

        var tiles = ctx.Render<WeatherPointTiles>(p => p.Add(t => t.Row, point));

        Assert.Contains("Not checked yet", tiles.Markup);
        Assert.Contains(backfill, tiles.Markup);
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, " 1 more feed will update within a few minutes.")]
    [InlineData(3, " 3 more feeds will update within a few minutes.")]
    public void The_refresh_announcement_names_queued_feeds(int queued, string expected) =>
        Assert.Equal(expected, WeatherPointsPage.FeedsQueuedText(queued));
}
