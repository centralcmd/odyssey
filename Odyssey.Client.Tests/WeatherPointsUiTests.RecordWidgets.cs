using Bunit;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.Client.Pages.Weather;
using Odyssey.Dtos.Weather;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The record's sections (design system · WeatherPoints.jsx): where Stations sits, and when the five Weather history
/// widgets show.
/// </summary>
public partial class WeatherPointsUiTests
{
    private static readonly DateTime Fetched = new(2026, 11, 8, 6, 0, 0, DateTimeKind.Utc);

    private static WeatherPointFeed Feed(WeatherFeedKind kind, bool enabled, DateTime? lastSuccess) =>
        new() { Kind = kind, Enabled = enabled, LastSuccessUtc = lastSuccess };

    public static TheoryData<string, bool> HistoryCases => new()
    {
        { "history on", true },
        { "history off, measured days stored", true },
        { "history off, sun fetched", true },
        { "history off, moon fetched", true },
        { "history off, air quality fetched", true },
        { "history off, nothing stored", false },
        { "history off, a feed on but never fetched", false },
        { "history off, only warnings fetched", false },
    };

    private static ExistingWeatherPoint HistoryCase(string name) => (Point("Oslo", OsloId) with { HistoryEnabled = false }) switch
    {
        var p when name == "history on" => p with { HistoryEnabled = true },
        var p when name == "history off, measured days stored" => p with { LastObservationSuccessUtc = Fetched },
        var p when name == "history off, sun fetched" => p with { Feeds = [Feed(WeatherFeedKind.Sun, false, Fetched)] },
        var p when name == "history off, moon fetched" => p with { Feeds = [Feed(WeatherFeedKind.Moon, false, Fetched)] },
        var p when name == "history off, air quality fetched" => p with { Feeds = [Feed(WeatherFeedKind.AirQuality, false, Fetched)] },
        var p when name == "history off, a feed on but never fetched" => p with { Feeds = [Feed(WeatherFeedKind.AirQuality, true, null)] },
        var p when name == "history off, only warnings fetched" => p with { Feeds = [Feed(WeatherFeedKind.Alerts, true, Fetched)] },
        var p => p,
    };

    [Theory]
    [MemberData(nameof(HistoryCases))]
    public void The_weather_history_widgets_show_while_history_is_on_or_something_is_stored(string name, bool shown)
    {
        Assert.Equal(shown, WeatherPointsPage.HistoryShown(HistoryCase(name)));
    }

    [Fact]
    public async Task A_point_with_history_off_and_nothing_stored_shows_no_weather_history()
    {
        var weather = Weather(HistoryCase("history off, nothing stored"));
        await using var ctx = PageContext(weather, AdminClaims);
        var page = ctx.Render<WeatherPointsPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".odc-record")));

        page.Find(".odc-record-trigger").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindComponents<OdsLocationMap>()));
        Assert.Empty(page.FindComponents<WeatherHistoryCard>());
        Assert.DoesNotContain("Weather history", page.FindAll(".odc-record .odc-sectiondivider-l").Select(e => e.TextContent.Trim()));
    }

    [Fact]
    public async Task Stations_sit_after_the_map_and_before_nearby_places()
    {
        var point = Point("Oslo", OsloId) with
        {
            Stations =
            [
                new WeatherPointStation { Group = WeatherMeasureGroup.Temperature, StationId = "SN18700", Name = "Oslo - Blindern", DistanceKm = 3, MaxDistanceKm = 25 },
            ],
        };
        var weather = Weather(point);
        await using var ctx = PageContext(weather, AdminClaims);
        var page = ctx.Render<WeatherPointsPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".odc-record")));

        page.Find(".odc-record-trigger").Click();

        page.WaitForAssertion(() => Assert.Equal(
            ["Weather", "Map", "Stations", "Nearby places", "History windows", "Forecast", "Weather history"],
            page.FindAll(".odc-record .odc-sectiondivider-l").Select(e => e.TextContent.Trim()).ToArray()));
    }
}
