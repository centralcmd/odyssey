using System.Net;
using System.Security.Claims;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Layout;
using Odyssey.Client.Pages.Journal;
using Odyssey.Client.Pages.Weather;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Weather;
using Odyssey.Dtos.Locations;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Weather points in the client (issues #388, #668): the Weather points page, its dialogs, a point's nearby places,
/// a place's Weather source and weather sections, the options cache, the bounded claims refresh and the quiet toast.
/// </summary>
[Collection(nameof(WeatherWidgetSeam))]
[Trait("Category", "SourceLint")]
public partial class WeatherPointsUiTests
{
    private static readonly Guid OsloId = Guid.Parse("0510a000-0000-0000-0000-000000000001");
    private static readonly Guid BergenId = Guid.Parse("0510a000-0000-0000-0000-000000000002");
    private static readonly Guid StorgataId = Guid.Parse("0510a000-0000-0000-0000-000000000010");

    private static readonly string[] AdminClaims =
    [
        PermissionClaims.WeatherRead, PermissionClaims.WeatherPointsRead, PermissionClaims.WeatherPointsUpdate,
        PermissionClaims.WeatherPointsDelete, PermissionClaims.LocationsRead, PermissionClaims.LocationsUpdate,
        PermissionClaims.SystemSettingsRead,
    ];

    // ── Navigation and the page gate (AC 1, 22) ───────────────────────────────────────────────────

    [Fact]
    public void The_nav_item_sits_in_journal_after_locations_and_needs_weather_points_read()
    {
        var journal = NavModel.All.Single(m => m.Key == "journal").Groups.SelectMany(g => g.Items).Select(p => p.Key).ToList();
        Assert.Equal(journal.IndexOf("locations") + 1, journal.IndexOf("weather-points"));
        var item = NavModel.All.Single(m => m.Key == "journal").Groups.SelectMany(g => g.Items).Single(p => p.Key == "weather-points");
        Assert.Equal(("Weather points", "wb_sunny", "weather-points", PermissionClaims.WeatherPointsRead),
            (item.Label, item.Icon, item.Href, item.Claim));

        var page = typeof(WeatherPointsPage);
        Assert.Equal("/weather-points", ((RouteAttribute)Attribute.GetCustomAttribute(page, typeof(RouteAttribute))!).Template);
        Assert.Equal(PermissionClaims.WeatherPointsRead,
            ((Microsoft.AspNetCore.Authorization.AuthorizeAttribute)Attribute.GetCustomAttribute(page, typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute))!).Policy);
    }

    [Fact]
    public async Task The_page_shows_the_list_title_and_new_weather_point_to_an_admin()
    {
        var weather = Weather(Point("Oslo", OsloId), Point("Bergen", BergenId) with { ForecastEnabled = false, HistoryEnabled = false });
        await using var ctx = PageContext(weather, AdminClaims);

        var page = ctx.Render<WeatherPointsPage>();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".odc-record").Count));
        Assert.Contains("<PageTitle>Weather points — Odyssey</PageTitle>",
            File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Weather", "WeatherPointsPage.razor")), StringComparison.Ordinal);
        Assert.Contains("New weather point", page.Markup);
        Assert.Contains("2 points · 1 of 5 on a schedule", page.Markup);
        // A place uses its nearest point, so a row counts no places (#668 §3.7).
        Assert.DoesNotContain("Used by", page.Markup);
        Assert.DoesNotContain("linked", page.Markup, StringComparison.OrdinalIgnoreCase);
        // A Weather off row says so in words and is never dimmed (AC 28).
        Assert.Contains("Weather off", page.Markup);
        Assert.Empty(page.FindAll(".odc-record.dimmed"));
    }

    [Fact]
    public async Task Without_update_there_is_no_new_weather_point_and_no_sort_by_linked_places_exists()
    {
        var weather = Weather(Point("Oslo", OsloId));
        await using var ctx = PageContext(weather, [PermissionClaims.WeatherRead, PermissionClaims.WeatherPointsRead]);

        var page = ctx.Render<WeatherPointsPage>();

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".odc-record")));
        Assert.DoesNotContain("New weather point", page.Markup);
        // A stored "linked" sort from before #665 falls back to Name, which the server accepts.
        Assert.Equal(nameof(WeatherPointSortBy.Name), WeatherPointsPage.SortByFor("linked"));
    }

    [Fact]
    public async Task An_empty_list_offers_new_weather_point_and_a_failed_load_says_so()
    {
        var empty = Weather();
        await using (var ctx = PageContext(empty, AdminClaims))
        {
            var page = ctx.Render<WeatherPointsPage>();
            page.WaitForAssertion(() => Assert.Contains("No weather points yet", page.Markup));
            Assert.Contains("A weather point is a place weather is fetched for; each place uses the nearest one.", page.Markup);
        }

        var failing = new Mock<IWeatherApiClient>();
        failing.Setup(w => w.PointsAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<PagedResult<ExistingWeatherPoint>>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 }));
        await using (var ctx = PageContext(failing, AdminClaims))
        {
            var page = ctx.Render<WeatherPointsPage>();
            page.WaitForAssertion(() => Assert.Contains("Couldn't load weather points.", page.Markup));
            Assert.Contains("Weather points couldn’t be loaded. Your other data is unaffected.", page.Markup);
        }
    }

    [Fact]
    public async Task A_deep_link_outside_the_list_is_fetched_and_pinned_and_an_unknown_one_is_announced()
    {
        var hidden = Point("Tromsø", Guid.NewGuid());
        var weather = Weather(Point("Oslo", OsloId));
        weather.Setup(w => w.PointAsync(hidden.WeatherPointId, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(hidden));
        await using (var ctx = PageContext(weather, AdminClaims))
        {
            ctx.Services.GetRequiredService<NavigationManager>().NavigateTo($"weather-points?open={hidden.WeatherPointId}");
            var page = ctx.Render<WeatherPointsPage>();
            page.WaitForAssertion(() => Assert.Contains("Showing one weather point", page.Markup));
            Assert.Contains("Tromsø", page.Markup);
            Assert.Equal("true", page.Find($"#{WeatherPointsPage.CardId(hidden.WeatherPointId)} button[aria-expanded]").GetAttribute("aria-expanded"));
        }

        var unknown = Weather(Point("Oslo", OsloId));
        unknown.Setup(w => w.PointAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<ExistingWeatherPoint>.Failure(HttpStatusCode.NotFound, new ApiProblem { Status = 404 }));
        await using (var ctx = PageContext(unknown, AdminClaims))
        {
            ctx.Services.GetRequiredService<NavigationManager>().NavigateTo($"weather-points?open={Guid.NewGuid()}");
            var page = ctx.Render<WeatherPointsPage>();
            page.WaitForAssertion(() => Assert.Contains("That weather point no longer exists.", page.Markup));
        }
    }

    [Fact]
    public async Task Expanding_a_point_loads_its_nearby_places_by_id_name_distance_and_kind_only()
    {
        var weather = Weather(Point("Oslo", OsloId));
        weather.Setup(w => w.NearbyLocationsAsync(OsloId, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherPointNearbyLocations
        {
            Items =
            [
                new() { LocationId = StorgataId, Name = "Storgata 1", DistanceKm = 0, ServesForecast = true, ServesHistory = true },
                new() { LocationId = Guid.NewGuid(), Name = "Cabin", DistanceKm = 3, ServesHistory = true, Archived = true },
            ],
            Limit = 200,
            MaxDistanceKm = 50,
        }));
        await using var ctx = PageContext(weather, AdminClaims);
        var page = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointsPage>());
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".odc-record")));
        weather.Verify(w => w.NearbyLocationsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

        page.Find(".odc-record-trigger").Click();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".wx-nearby-tiles .odc-infotile").Count));
        Assert.Equal("Storgata 1", page.FindAll(".wx-nearby-tiles .odc-infotile-v a")[0].TextContent);
        Assert.Equal($"/locations?open={StorgataId}", page.FindAll(".wx-nearby-tiles .odc-infotile-v a")[0].GetAttribute("href"));
        Assert.Contains("less than 1 km", page.Markup);
        Assert.Contains("Forecast and history", page.Markup);
        Assert.Contains("archived", page.FindAll(".wx-nearby-tiles .odc-infotile")[1].TextContent);
        Assert.Contains("2 places", page.Markup);
        Assert.DoesNotContain("Showing the nearest", page.Markup);
        weather.Verify(w => w.NearbyLocationsAsync(OsloId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void Nearby_places_copy_takes_the_cap_and_cutoff_from_the_response()
    {
        var empty = new WeatherPointNearbyLocations { Limit = 7, MaxDistanceKm = 12 };
        Assert.Equal("No place is within 12 km of this point.", WeatherPointNearbySection.EmptyText(empty));
        Assert.Equal("No place is within 12 km of this point.", WeatherPointNearbySection.Announcement(empty));
        var truncated = empty with { Items = [new() { Name = "A" }, new() { Name = "B" }], Truncated = true };
        Assert.Equal("2 nearby places, showing the nearest 7", WeatherPointNearbySection.Announcement(truncated));
        Assert.Equal("1 place", WeatherPointNearbySection.Count(1));
        Assert.Equal("Forecast", WeatherPointNearbySection.Tag(new() { ServesForecast = true }));
    }

    [Fact]
    public async Task Truncated_nearby_places_say_how_many_show_and_an_empty_list_names_the_cutoff()
    {
        var weather = Weather(Point("Oslo", OsloId));
        weather.Setup(w => w.NearbyLocationsAsync(OsloId, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherPointNearbyLocations
        {
            Items = [new() { LocationId = StorgataId, Name = "Storgata 1", DistanceKm = 1, ServesForecast = true }],
            Truncated = true,
            Limit = 1,
            MaxDistanceKm = 30,
        }));
        await using (var ctx = PageContext(weather, AdminClaims))
        {
            var section = ctx.Render<WeatherPointNearbySection>(p => p.Add(s => s.WeatherPointId, OsloId).Add(s => s.PointName, "Oslo"));
            section.WaitForAssertion(() => Assert.Contains("Showing the nearest 1.", section.Markup));
        }

        var none = Weather(Point("Oslo", OsloId));
        none.Setup(w => w.NearbyLocationsAsync(OsloId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new WeatherPointNearbyLocations { Limit = 200, MaxDistanceKm = 30 }));
        await using (var ctx = PageContext(none, AdminClaims))
        {
            var section = ctx.Render<WeatherPointNearbySection>(p => p.Add(s => s.WeatherPointId, OsloId).Add(s => s.PointName, "Oslo"));
            section.WaitForAssertion(() => Assert.Contains("No place is within 30 km of this point.", section.Markup));
            Assert.Empty(section.FindAll("ul"));
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "The nearby places couldn’t be loaded.", true)]
    [InlineData(HttpStatusCode.Forbidden, "Nearby places aren’t available to you.", false)]
    public async Task A_failed_nearby_read_alerts_and_offers_a_retry_unless_forbidden(HttpStatusCode status, string text, bool retry)
    {
        var weather = Weather(Point("Oslo", OsloId));
        weather.SetupSequence(w => w.NearbyLocationsAsync(OsloId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPointNearbyLocations>.Failure(status, new ApiProblem { Status = (int)status }))
            .ReturnsAsync(Ok(new WeatherPointNearbyLocations { Limit = 200, MaxDistanceKm = 50 }));
        await using var ctx = PageContext(weather, AdminClaims);

        var section = ctx.Render<WeatherPointNearbySection>(p => p.Add(s => s.WeatherPointId, OsloId));

        // A failure alerts; a 403 is a plain empty line with no way to retry (design system · Weather.jsx).
        section.WaitForAssertion(() => Assert.Contains(text, section.Markup));
        Assert.Equal(retry, section.FindAll("[role=alert]").Count == 1);
        Assert.Equal(retry, section.FindAll("button").Any(b => b.TextContent.Contains("Try again", StringComparison.Ordinal)));
        if (retry)
        {
            await section.InvokeAsync(() => section.FindAll("button").Single(b => b.TextContent.Contains("Try again", StringComparison.Ordinal)).Click());
            section.WaitForAssertion(() => Assert.Contains("No place is within 50 km of this point.", section.Markup));
        }
    }

    [Fact]
    public async Task Try_again_moves_focus_to_the_section_label_before_the_button_leaves_the_dom()
    {
        var weather = Weather(Point("Oslo", OsloId));
        var pending = new TaskCompletionSource<ApiResult<WeatherPointNearbyLocations>>();
        weather.SetupSequence(w => w.NearbyLocationsAsync(OsloId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPointNearbyLocations>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 }))
            .Returns(pending.Task);
        await using var ctx = PageContext(weather, AdminClaims);
        var section = ctx.Render<WeatherPointNearbySection>(p => p.Add(s => s.WeatherPointId, OsloId));
        section.WaitForAssertion(() => Assert.Single(section.FindAll("[role=alert]")));
        var heading = section.Instance.HeadingId;
        Assert.Equal("-1", section.Find($"#{heading}").GetAttribute("tabindex"));

        await section.InvokeAsync(() => section.FindAll("button").Single(b => b.TextContent.Contains("Try again", StringComparison.Ordinal)).Click());

        Assert.Contains(ctx.JSInterop.Invocations, i => i.Identifier == "focusById" && Equals(i.Arguments[0], heading));
        // While the retry loads, the skeleton is a busy status with a text name; its bars are hidden.
        var skeleton = section.Find(".wx-nearby-skel");
        Assert.Equal(("status", "true"), (skeleton.GetAttribute("role"), skeleton.GetAttribute("aria-busy")));
        Assert.Equal("Loading nearby places", skeleton.QuerySelector(".sr-only")!.TextContent);
        Assert.NotNull(skeleton.QuerySelector("[aria-hidden=true]"));
        pending.SetResult(Ok(new WeatherPointNearbyLocations { Limit = 200, MaxDistanceKm = 50 }));
        section.WaitForAssertion(() => Assert.Contains("No place is within 50 km of this point.", section.Markup));
    }

    [Fact]
    public async Task A_silent_reload_keeps_the_list_on_screen_and_only_the_newest_answer_lands()
    {
        var weather = Weather(Point("Oslo", OsloId));
        var slow = new TaskCompletionSource<ApiResult<WeatherPointNearbyLocations>>();
        var fast = new TaskCompletionSource<ApiResult<WeatherPointNearbyLocations>>();
        static WeatherPointNearbyLocations One(string name) => new()
        {
            Items = [new() { LocationId = Guid.NewGuid(), Name = name, DistanceKm = 1, ServesForecast = true }],
            Limit = 200,
            MaxDistanceKm = 50,
        };
        weather.SetupSequence(w => w.NearbyLocationsAsync(OsloId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(One("First")))
            .Returns(slow.Task)
            .Returns(fast.Task);
        await using var ctx = PageContext(weather, AdminClaims);
        var section = ctx.Render<WeatherPointNearbySection>(p => p.Add(s => s.WeatherPointId, OsloId).Add(s => s.ReloadToken, 0));
        section.WaitForAssertion(() => Assert.Contains("First", section.Markup));

        section.Render(p => p.Add(s => s.ReloadToken, 1));
        Assert.Contains("First", section.Markup);
        Assert.Empty(section.FindAll(".wx-nearby-skel"));
        section.Render(p => p.Add(s => s.ReloadToken, 2));

        await section.InvokeAsync(() => fast.SetResult(Ok(One("Newest"))));
        section.WaitForAssertion(() => Assert.Contains("Newest", section.Markup));
        await section.InvokeAsync(() => slow.SetResult(Ok(One("Stale"))));
        Assert.DoesNotContain("Stale", section.Markup);
    }

    [Fact]
    public async Task A_rate_limited_nearby_read_keeps_try_again_focusable_but_aria_disabled()
    {
        var weather = Weather(Point("Oslo", OsloId));
        weather.Setup(w => w.NearbyLocationsAsync(OsloId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPointNearbyLocations>.Failure(HttpStatusCode.TooManyRequests, new ApiProblem { Status = 429 }));
        await using var ctx = PageContext(weather, AdminClaims);

        var section = ctx.Render<WeatherPointNearbySection>(p => p.Add(s => s.WeatherPointId, OsloId));

        section.WaitForAssertion(() => Assert.Contains("Too many weather requests. Try again in a moment.", section.Markup));
        var button = section.FindAll("button").Single(b => b.TextContent.Contains("Try again", StringComparison.Ordinal));
        Assert.Equal("true", button.GetAttribute("aria-disabled"));
        Assert.Null(button.GetAttribute("disabled"));
        await section.InvokeAsync(() => button.Click());
        weather.Verify(w => w.NearbyLocationsAsync(OsloId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_new_reload_token_reloads_nearby_places_once_and_silently()
    {
        var weather = Weather(Point("Oslo", OsloId));
        weather.Setup(w => w.NearbyLocationsAsync(OsloId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new WeatherPointNearbyLocations { Limit = 200, MaxDistanceKm = 50 }));
        await using var ctx = PageContext(weather, AdminClaims);
        var announced = new List<string>();
        var section = ctx.Render<WeatherPointNearbySection>(p => p.Add(s => s.WeatherPointId, OsloId).Add(s => s.ReloadToken, 0)
            .Add(s => s.OnAnnounce, (string m) => announced.Add(m)));
        section.WaitForAssertion(() => Assert.Single(announced));

        section.Render(p => p.Add(s => s.ReloadToken, 1));

        section.WaitForAssertion(() => weather.Verify(w => w.NearbyLocationsAsync(OsloId, It.IsAny<CancellationToken>()), Times.Exactly(2)));
        Assert.Single(announced);
    }

    [Fact]
    public async Task Nearby_places_need_locations_read()
    {
        var weather = Weather(Point("Oslo", OsloId));
        await using var ctx = PageContext(weather, [PermissionClaims.WeatherRead, PermissionClaims.WeatherPointsRead]);
        var page = ctx.Render<WeatherPointsPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".odc-record")));

        page.Find(".odc-record-trigger").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindComponents<OdsLocationMap>()));
        Assert.Empty(page.FindComponents<WeatherPointNearbySection>());
        weather.Verify(w => w.NearbyLocationsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task An_open_point_shows_its_map_at_the_current_position_and_its_forecast_after_the_nearby_places()
    {
        var weather = Weather(Point("Oslo", OsloId));
        await using var ctx = PageContext(weather, AdminClaims);
        var page = ctx.Render<WeatherPointsPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".odc-record")));

        page.Find(".odc-record-trigger").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindComponents<OdsLocationMap>()));
        var map = page.FindComponent<OdsLocationMap>();
        Assert.Equal("Oslo", map.Instance.Name);
        Assert.Equal(59.914m, map.Instance.Latitude);
        Assert.Equal(10.752m, map.Instance.Longitude);

        // The Journal dashboard's widgets, fixed to the point: its forecast, and five history charts on their own slots.
        var forecast = page.FindComponent<WeatherWidget>();
        Assert.Equal(OsloId, forecast.Instance.FixedPoint?.WeatherPointId);
        Assert.Equal(Odyssey.Client.Pages.Dashboards.DashboardKind.WeatherPoints, forecast.Instance.Dashboard);
        var history = page.FindComponents<Odyssey.Client.Pages.Dashboards.WeatherHistoryCard>();
        Assert.Equal(WeatherPointsPage.HistoryCards, history.Count);
        Assert.All(history, h => Assert.Equal(OsloId, h.Instance.FixedPointId));
        Assert.Equal(["Weather history 1", "Weather history 2", "Weather history 3", "Weather history 4", "Weather history 5"],
            history.Select(h => h.Instance.Title));
        Assert.Equal(Enumerable.Range(0, WeatherPointsPage.HistoryCards), history.Select(h => h.Instance.Slot));
        // Tiles · Map · Nearby places · History windows · Forecast · Weather history.
        page.WaitForAssertion(() => Assert.Equal(["Weather", "Map", "Nearby places", "History windows", "Forecast", "Weather history"],
            page.FindAll(".odc-record .odc-sectiondivider-l").Select(e => e.TextContent.Trim()).ToArray()));
        weather.Verify(w => w.CurrentAsync(OsloId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_point_with_its_forecast_off_shows_the_map_but_no_forecast_and_reads_none()
    {
        var weather = Weather(Point("Oslo", OsloId) with { ForecastEnabled = false });
        await using var ctx = PageContext(weather, AdminClaims);
        var page = ctx.Render<WeatherPointsPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".odc-record")));

        page.Find(".odc-record-trigger").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindComponents<OdsLocationMap>()));
        Assert.Empty(page.FindComponents<WeatherWidget>());
        weather.Verify(w => w.CurrentAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_failed_forecast_on_a_point_names_the_weather_point_and_leaves_the_record_alone()
    {
        var weather = Weather(Point("Oslo", OsloId));
        weather.Setup(w => w.CurrentAsync(OsloId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherCurrentResponse>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 }));
        await using var ctx = PageContext(weather, AdminClaims);
        var page = ctx.Render<WeatherPointsPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".odc-record")));

        page.Find(".odc-record-trigger").Click();

        page.WaitForAssertion(() => Assert.Contains("Weather couldn’t be loaded", page.Markup));
        Assert.Single(page.FindComponents<OdsLocationMap>());
        Assert.Equal(WeatherPointsPage.HistoryCards, page.FindComponents<Odyssey.Client.Pages.Dashboards.WeatherHistoryCard>().Count);
    }

    [Fact]
    public async Task A_point_whose_delete_was_interrupted_shows_the_map_but_no_forecast_and_reads_none()
    {
        var weather = Weather(Point("Oslo", OsloId) with { PurgeInProgress = true });
        await using var ctx = PageContext(weather, AdminClaims);
        var page = ctx.Render<WeatherPointsPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".odc-record")));

        page.Find(".odc-record-trigger").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindComponents<OdsLocationMap>()));
        Assert.Empty(page.FindComponents<WeatherWidget>());
        weather.Verify(w => w.CurrentAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task A_refresh_that_fetched_reloads_the_forecast_and_the_map_follows_the_row_without_being_recreated(bool fetched, int currentReads)
    {
        var point = Point("Oslo", OsloId);
        var weather = Weather(point);
        weather.Setup(w => w.RefreshPointAsync(OsloId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new WeatherRefreshResult { Fetched = fetched, IssuedAtUtc = DateTime.UtcNow }));
        var moved = point with { Site = point.Site with { Version = 2, Latitude = 60.1m, Longitude = 11.2m } };
        weather.Setup(w => w.PointAsync(OsloId, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(moved));
        await using var ctx = PageContext(weather, AdminClaims);
        var page = ctx.Render<WeatherPointsPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".odc-record")));
        page.Find(".odc-record-trigger").Click();
        page.WaitForAssertion(() => Assert.Single(page.FindComponents<WeatherWidget>()));
        var map = page.FindComponent<OdsLocationMap>().Instance;
        weather.Verify(w => w.CurrentAsync(OsloId, It.IsAny<CancellationToken>()), Times.Once);

        await page.InvokeAsync(() => MenuItem(page, "Refresh forecast for Oslo").OnClick.InvokeAsync());

        page.WaitForAssertion(() => weather.Verify(w => w.CurrentAsync(OsloId, It.IsAny<CancellationToken>()), Times.Exactly(currentReads)));
        page.WaitForAssertion(() => Assert.Equal(60.1m, page.FindComponent<OdsLocationMap>().Instance.Latitude));
        Assert.Same(map, page.FindComponent<OdsLocationMap>().Instance);
    }

    [Fact]
    public async Task The_maps_status_speaks_for_an_existing_row_but_not_over_a_just_created_ones_announcement()
    {
        // bUnit has no WebGL, so the map settles on WebGlUnavailable and reports it through OnStatus.
        var weather = Weather(Point("Oslo", OsloId));
        await using var ctx = PageContext(weather, AdminClaims);
        var page = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointsPage>());
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".odc-record")));

        page.Find(".odc-record-trigger").Click();

        page.WaitForAssertion(() => Assert.Equal("Map of Oslo can't be shown in this browser.", PageAnnouncement(page)));
        // The just-created case is Focus_lands_on_the_new_row_after_create: the same map status is dropped there.
    }

    // ── The create / settings dialog (AC 3–7, 30) ───────────────────────────────────────────────────

    [Fact]
    public async Task Creating_with_coordinates_catches_a_missing_field_and_sends_the_values()
    {
        var weather = Weather();
        NewWeatherPoint? sent = null;
        weather.Setup(w => w.CreatePointAsync(It.IsAny<NewWeatherPoint>(), It.IsAny<CancellationToken>()))
            .Callback((NewWeatherPoint r, CancellationToken _) => sent = r)
            .ReturnsAsync(Ok(Point("Oslo", OsloId)));
        await using var ctx = PageContext(weather, [PermissionClaims.WeatherPointsRead, PermissionClaims.WeatherPointsUpdate]);
        (ExistingWeatherPoint Point, bool FromLocation)? created = null;
        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.Cap, 5).Add(x => x.TrackedCount, 3)
            .Add(x => x.OnCreated, EventCallback.Factory.Create<(ExistingWeatherPoint, bool)>(new object(), c => created = c))));

        // Without locations.read only Enter coordinates is offered.
        Assert.Empty(cut.FindComponents<OdsCardSelect>());
        Assert.Contains("4 of 5 scheduled points in use", cut.Markup);
        await Press(cut, "Create weather point");
        cut.WaitForAssertion(() => Assert.Contains("Enter both latitude and longitude.", cut.Markup));
        Assert.Contains("Choose the time zone.", cut.Markup);
        Assert.Contains("Enter a name for the weather point.", cut.Markup);
        weather.Verify(w => w.CreatePointAsync(It.IsAny<NewWeatherPoint>(), It.IsAny<CancellationToken>()), Times.Never);

        await cut.InvokeAsync(() => cut.FindComponent<OdsTextInputField>().Instance.ValueChanged.InvokeAsync("Oslo"));
        var coordinates = cut.FindComponent<OdsCoordinateField>().Instance;
        await cut.InvokeAsync(() => coordinates.LatChanged.InvokeAsync(59.9139m));
        await cut.InvokeAsync(() => coordinates.LngChanged.InvokeAsync(10.7522m));
        var zone = cut.FindComponents<OdsCombobox>().Single(c => c.Instance.InputId!.StartsWith("wp-tz", StringComparison.Ordinal));
        await cut.InvokeAsync(() => zone.Instance.ValueChanged.InvokeAsync("Europe/Oslo"));
        await Press(cut, "Create weather point");

        cut.WaitForAssertion(() => Assert.NotNull(created));
        Assert.Equal(("Oslo", 59.9139m, 10.7522m, "Europe/Oslo", (Guid?)null), (sent!.Name, sent.Latitude, sent.Longitude, sent.TimeZoneId, sent.FromLocationId));
        Assert.True(sent.ForecastEnabled);
        Assert.False(created!.Value.FromLocation);
    }

    [Fact]
    public async Task Creating_from_a_location_lists_places_with_coordinates_and_sends_its_fingerprint()
    {
        var weather = Weather();
        NewWeatherPoint? sent = null;
        weather.Setup(w => w.CreatePointAsync(It.IsAny<NewWeatherPoint>(), It.IsAny<CancellationToken>()))
            .Callback((NewWeatherPoint r, CancellationToken _) => sent = r)
            .ReturnsAsync(Ok(Point("Storgata 1", OsloId)));
        var place = Place() with { WeatherFingerprint = "v1:fp" };
        var locations = UnifiedLocationsTestKit.Locations(place);
        await using var ctx = PageContext(weather, AdminClaims, locations);
        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.CanReadLocations, true).Add(x => x.LocationDebounceMs, 0)));

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<OdsCardSelect>()));
        Assert.Contains("Only places with coordinates are listed.", cut.Markup);
        locations.Verify(a => a.ListAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>?>(),
            It.IsAny<string?>(), It.IsAny<string?>(), true, It.IsAny<bool?>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        // The help line warns that the name is seen by everyone who can see weather.
        Assert.Contains("Shown to everyone who sees weather. Use a place name, not a person’s address.", cut.Markup);

        var select = cut.FindComponent<OdsLocationSelect>();
        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync(LocationPick.Existing(place.LocationId)));
        cut.WaitForAssertion(() => Assert.Contains("Copied from Storgata 1 now.", cut.Markup));
        Assert.Equal("Storgata 1", cut.FindComponent<OdsTextInputField>().Instance.Value);
        await Press(cut, "Create weather point");

        cut.WaitForAssertion(() => Assert.NotNull(sent));
        Assert.Equal((place.LocationId, "v1:fp"), (sent!.FromLocationId!.Value, sent.ExpectedLocationFingerprint));
        Assert.Null(sent.Latitude);
    }

    [Fact]
    public async Task With_no_eligible_place_the_source_field_says_so()
    {
        var locations = UnifiedLocationsTestKit.Locations();
        await using var ctx = PageContext(Weather(), AdminClaims, locations);

        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointDialog>(d => d.Add(x => x.Open, true).Add(x => x.CanReadLocations, true)));

        cut.WaitForAssertion(() => Assert.Contains("No places have coordinates yet. Add them on the Locations page.", cut.Markup));
    }

    // ── Search address: a third source for New weather point, gated on locations.create ─────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Search_address_is_offered_only_to_a_holder_of_locations_create(bool canCreateLocations)
    {
        var weather = Weather(Point("Oslo", OsloId));
        await using var ctx = PageContext(weather, canCreateLocations ? [.. AdminClaims, PermissionClaims.LocationsCreate] : AdminClaims);
        var page = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointsPage>());
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".odc-record")));

        await page.InvokeAsync(() => page.FindAll("button").First(b => b.TextContent.Contains("New weather point", StringComparison.Ordinal)).Click());

        var dialog = page.FindComponent<WeatherPointDialog>();
        Assert.Equal(canCreateLocations, dialog.Instance.CanSearchLocations);
        var sources = page.FindComponent<OdsCardSelect>().Instance.Options.Select(o => o.Value).ToList();
        Assert.Equal(canCreateLocations
                ? [WeatherPointDialog.FromLocationMode, WeatherPointDialog.CoordinatesMode, WeatherPointDialog.SearchMode]
                : [WeatherPointDialog.FromLocationMode, WeatherPointDialog.CoordinatesMode],
            sources);
        Assert.Equal(canCreateLocations, page.Markup.Contains("Find a place with Kartverket", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Search_address_alone_beside_coordinates_still_shows_the_source_picker_and_settings_never_offers_it()
    {
        var point = Point("Oslo", OsloId);
        await using (var ctx = PageContext(Weather(point), AdminClaims))
        {
            var create = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointDialog>(d => d
                .Add(x => x.Open, true).Add(x => x.CanSearchLocations, true)));
            Assert.Equal([WeatherPointDialog.CoordinatesMode, WeatherPointDialog.SearchMode],
                create.FindComponent<OdsCardSelect>().Instance.Options.Select(o => o.Value));
        }

        await using var settingsCtx = PageContext(Weather(point), AdminClaims);
        var settings = settingsCtx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.Point, point).Add(x => x.CanSearchLocations, true)));
        Assert.Empty(settings.FindComponents<OdsCardSelect>());
        Assert.Empty(settings.FindComponents<LocationSearch>());
    }

    [Fact]
    public async Task A_search_pick_fills_the_coordinate_fields_and_creates_with_those_coordinates_and_no_location()
    {
        var weather = Weather();
        NewWeatherPoint? sent = null;
        weather.Setup(w => w.CreatePointAsync(It.IsAny<NewWeatherPoint>(), It.IsAny<CancellationToken>()))
            .Callback((NewWeatherPoint r, CancellationToken _) => sent = r)
            .ReturnsAsync(Ok(Point("Storgata 3", OsloId)));
        var locations = UnifiedLocationsTestKit.Locations();
        UnifiedLocationsTestKit.Answer(locations, UnifiedLocationsTestKit.Candidate() with { AltitudeMeters = 14 });
        await using var ctx = PageContext(weather, AdminClaims, locations);
        (ExistingWeatherPoint Point, bool FromLocation)? created = null;
        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.CanSearchLocations, true).Add(x => x.SearchDebounceMs, 0)
            .Add(x => x.OnCreated, EventCallback.Factory.Create<(ExistingWeatherPoint, bool)>(new object(), c => created = c))));

        await cut.InvokeAsync(() => cut.FindComponent<OdsCardSelect>().Instance.ValueChanged.InvokeAsync(WeatherPointDialog.SearchMode));

        // The location dialog's search, its disclosure line included. Choosing the card does not move focus out
        // of the radio group (WCAG 3.2.2); only "Search again" puts it in the input.
        var input = cut.Find(".loc-search input[role=combobox]");
        Assert.Contains(LocationSearch.Disclosure, cut.Markup);
        Assert.DoesNotContain(ctx.JSInterop.Invocations,
            i => i.Identifier == "odsFocusById" && Equals(i.Arguments[0], input.Id));
        Assert.Empty(cut.FindComponents<OdsCoordinateField>());

        // Saving before a pick names what is missing and sends nothing.
        await Press(cut, "Create weather point");
        cut.WaitForAssertion(() => Assert.Contains(WeatherPointDialog.SearchNotPicked, cut.Markup));
        weather.Verify(w => w.CreatePointAsync(It.IsAny<NewWeatherPoint>(), It.IsAny<CancellationToken>()), Times.Never);

        cut.Find(".loc-search input[role=combobox]").Input("Storgata 3");
        cut.WaitForElement("li[role=option]", TimeSpan.FromSeconds(3));
        cut.Find("li[role=option]").MouseDown();

        // The pick fills name, rounded coordinates, altitude and time zone, and is announced; focus goes to the card.
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<OdsCoordinateField>()));
        Assert.Empty(cut.FindAll(".loc-search"));
        Assert.Equal("Storgata 3, 0155 OSLO", cut.FindComponent<OdsTextInputField>().Instance.Value);
        var coordinates = cut.FindComponent<OdsCoordinateField>().Instance;
        Assert.Equal((59.912m, 10.750m), (coordinates.Lat, coordinates.Lng));
        Assert.Equal(14m, cut.FindComponents<OdsNumberField>().Single(f => f.Instance.Id?.StartsWith("wp-alt", StringComparison.Ordinal) == true).Instance.Value);
        var zone = cut.FindComponents<OdsCombobox>().Single(c => c.Instance.InputId!.StartsWith("wp-tz", StringComparison.Ordinal));
        Assert.Equal("Europe/Oslo", zone.Instance.Value);
        Assert.Contains("Coordinates as Kartverket returned them", cut.Markup);
        // The search has unmounted, so this is the dialog's own polite region.
        Assert.Contains(cut.FindComponents<OdsLiveAnnouncer>(),
            a => a.Instance.Message == "Storgata 3, 0155 OSLO picked. Check the position, then create the weather point.");
        cut.WaitForAssertion(() => Assert.Contains(ctx.JSInterop.Invocations,
            i => i.Identifier == "odsFocusById" && i.Arguments[0] is string id && id.StartsWith("wp-picked-", StringComparison.Ordinal)));

        // Every field stays editable before saving.
        await cut.InvokeAsync(() => cut.FindComponent<OdsTextInputField>().Instance.ValueChanged.InvokeAsync("Home"));
        await Press(cut, "Create weather point");

        cut.WaitForAssertion(() => Assert.NotNull(created));
        Assert.Equal(("Home", 59.912m, 10.750m, (int?)14, "Europe/Oslo"),
            (sent!.Name, sent.Latitude, sent.Longitude, sent.AltitudeMeters, sent.TimeZoneId));
        Assert.Null(sent.FromLocationId);
        Assert.Null(sent.ExpectedLocationFingerprint);
        Assert.False(created!.Value.FromLocation);
        locations.Verify(a => a.CreateAsync(It.IsAny<NewLocation>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_candidate_with_no_time_zone_asks_for_one_and_a_long_name_is_cut_to_the_point_limit()
    {
        var weather = Weather();
        NewWeatherPoint? sent = null;
        weather.Setup(w => w.CreatePointAsync(It.IsAny<NewWeatherPoint>(), It.IsAny<CancellationToken>()))
            .Callback((NewWeatherPoint r, CancellationToken _) => sent = r)
            .ReturnsAsync(Ok(Point("Oslo", OsloId)));
        var locations = UnifiedLocationsTestKit.Locations();
        var longName = new string('n', WeatherRules.PointNameMaxLength + 40);
        UnifiedLocationsTestKit.Answer(locations, UnifiedLocationsTestKit.Candidate(kind: LocationCandidateKind.PlaceName, zone: null) with { Name = longName });
        await using var ctx = PageContext(weather, AdminClaims, locations);
        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.CanSearchLocations, true).Add(x => x.SearchDebounceMs, 0)));
        await cut.InvokeAsync(() => cut.FindComponent<OdsCardSelect>().Instance.ValueChanged.InvokeAsync(WeatherPointDialog.SearchMode));
        cut.Find(".loc-search input[role=combobox]").Input("Storgata");
        cut.WaitForElement("li[role=option]", TimeSpan.FromSeconds(3));
        cut.Find("li[role=option]").MouseDown();
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<OdsCoordinateField>()));

        Assert.Equal(longName[..WeatherRules.PointNameMaxLength], cut.FindComponent<OdsTextInputField>().Instance.Value);
        var zone = cut.FindComponents<OdsCombobox>().Single(c => c.Instance.InputId!.StartsWith("wp-tz", StringComparison.Ordinal));
        Assert.True(string.IsNullOrEmpty(zone.Instance.Value));
        Assert.Contains("Kartverket didn’t return a time zone Odyssey recognises. Choose the one this place keeps.", cut.Markup);

        // As with Enter coordinates, the zone is required: nothing is sent until one is chosen.
        await Press(cut, "Create weather point");
        cut.WaitForAssertion(() => Assert.Contains("Choose the time zone.", cut.Markup));
        weather.Verify(w => w.CreatePointAsync(It.IsAny<NewWeatherPoint>(), It.IsAny<CancellationToken>()), Times.Never);

        await cut.InvokeAsync(() => zone.Instance.ValueChanged.InvokeAsync("Europe/Oslo"));
        await Press(cut, "Create weather point");
        cut.WaitForAssertion(() => Assert.NotNull(sent));
        Assert.Equal(("Europe/Oslo", (Guid?)null, WeatherRules.PointNameMaxLength), (sent!.TimeZoneId, sent.FromLocationId, sent.Name!.Length));
    }

    [Fact]
    public async Task Search_again_brings_the_search_back_with_focus_in_it()
    {
        var locations = UnifiedLocationsTestKit.Locations();
        UnifiedLocationsTestKit.Answer(locations, UnifiedLocationsTestKit.Candidate());
        await using var ctx = PageContext(Weather(), AdminClaims, locations);
        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.CanSearchLocations, true).Add(x => x.SearchDebounceMs, 0)));
        await cut.InvokeAsync(() => cut.FindComponent<OdsCardSelect>().Instance.ValueChanged.InvokeAsync(WeatherPointDialog.SearchMode));
        cut.Find(".loc-search input[role=combobox]").Input("Storgata 3");
        cut.WaitForElement("li[role=option]", TimeSpan.FromSeconds(3));
        cut.Find("li[role=option]").MouseDown();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".loc-search")));

        await Press(cut, "Search again");

        var input = cut.WaitForElement(".loc-search input[role=combobox]");
        cut.WaitForAssertion(() => Assert.Contains(ctx.JSInterop.Invocations,
            i => i.Identifier == "odsFocusById" && Equals(i.Arguments[0], input.Id)));
        Assert.Empty(cut.FindComponents<OdsCoordinateField>());

        // Leaving the card and choosing it again must not pull focus into the new search (WCAG 3.2.2).
        var select = cut.FindComponent<OdsCardSelect>().Instance;
        await cut.InvokeAsync(() => select.ValueChanged.InvokeAsync(WeatherPointDialog.CoordinatesMode));
        await cut.InvokeAsync(() => select.ValueChanged.InvokeAsync(WeatherPointDialog.SearchMode));
        var again = cut.WaitForElement(".loc-search input[role=combobox]");
        Assert.DoesNotContain(ctx.JSInterop.Invocations,
            i => i.Identifier == "odsFocusById" && Equals(i.Arguments[0], again.Id));
    }

    [Theory]
    [InlineData("duplicate-name", "Another weather point is already called Oslo.")]
    [InlineData("stale", "Someone else changed this weather point. Reload to see their changes.")]
    [InlineData("purge-in-progress", "Finish deleting first; nothing else can be saved until it completes.")]
    public async Task A_conflict_on_save_lands_where_it_belongs(string code, string expected)
    {
        var point = Point("Oslo", OsloId);
        var weather = Weather(point);
        weather.Setup(w => w.UpdatePointAsync(OsloId, It.IsAny<UpdateWeatherPoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPointUpdateResult>.Failure(HttpStatusCode.Conflict, new ApiProblem { Status = 409, Code = code }));
        await using var ctx = PageContext(weather, AdminClaims);
        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.Point, point).Add(x => x.OnContinueDeleting, () => { })));

        await Press(cut, "Save");

        cut.WaitForAssertion(() => Assert.Contains(expected, cut.Markup));
        if (code != "duplicate-name")
        {
            var save = cut.FindAll("button").Single(b => b.TextContent.Contains("Save", StringComparison.Ordinal));
            Assert.Equal("true", save.GetAttribute("aria-disabled"));
            Assert.Contains(code == "stale" ? "Reload" : "Continue deleting", cut.Markup);
        }

        // The user's input is kept.
        Assert.Equal("Oslo", cut.FindComponent<OdsTextInputField>().Instance.Value);
    }

    [Fact]
    public async Task A_place_moved_while_creating_warns_rereads_the_source_and_sends_the_new_fingerprint()
    {
        var weather = Weather();
        var fingerprints = new List<string?>();
        weather.Setup(w => w.CreatePointAsync(It.IsAny<NewWeatherPoint>(), It.IsAny<CancellationToken>()))
            .Callback((NewWeatherPoint r, CancellationToken _) => fingerprints.Add(r.ExpectedLocationFingerprint))
            .ReturnsAsync(() => fingerprints.Count == 1
                ? ApiResult<ExistingWeatherPoint>.Failure(HttpStatusCode.Conflict, new ApiProblem { Status = 409, Code = "location-changed" })
                : Ok(Point("Storgata 1", OsloId)));
        var place = Place() with { WeatherFingerprint = "v1:before" };
        var moved = Place() with { Latitude = 60.1m, Longitude = 11.2m, WeatherFingerprint = "v1:after" };
        var locations = UnifiedLocationsTestKit.Locations(place);
        // The place moves on the server between the pick and the first create.
        locations.Setup(a => a.GetAsync(StorgataId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Ok(fingerprints.Count == 0 ? place : moved));
        await using var ctx = PageContext(weather, AdminClaims, locations);
        var created = false;
        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.CanReadLocations, true).Add(x => x.LocationDebounceMs, 0)
            .Add(x => x.OnCreated, EventCallback.Factory.Create<(ExistingWeatherPoint, bool)>(new object(), _ => created = true))));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<OdsLocationSelect>()));
        await cut.InvokeAsync(() => cut.FindComponent<OdsLocationSelect>().Instance.ValueChanged.InvokeAsync(LocationPick.Existing(StorgataId)));
        cut.WaitForAssertion(() => Assert.Contains("59.913, 10.739", cut.Markup));

        await Press(cut, "Create weather point");

        // The warning alert sits above the position card, the card now shows where the place is, and nothing closed.
        const string warning = "The location’s position changed while this dialog was open. Check the position below, then create the weather point again.";
        cut.WaitForAssertion(() => Assert.Contains(warning, cut.Markup));
        Assert.Contains(warning, cut.FindComponents<OdsAlert>().Single(a => a.Instance.Severity == MudBlazor.Severity.Warning).Markup);
        Assert.Contains("60.100, 11.200", cut.Markup);
        Assert.DoesNotContain("59.913, 10.739", cut.Markup);
        Assert.False(created);

        // Re-reviewed: the next create carries the fingerprint of the position the user has now seen.
        await Press(cut, "Create weather point");
        cut.WaitForAssertion(() => Assert.True(created));
        Assert.Equal(["v1:before", "v1:after"], fingerprints);
    }

    [Fact]
    public async Task Moving_a_point_shows_old_and_new_with_changed_in_words()
    {
        var point = Point("Oslo", OsloId);
        await using var ctx = PageContext(Weather(point), AdminClaims);
        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointDialog>(d => d.Add(x => x.Open, true).Add(x => x.Point, point)));

        Assert.DoesNotContain("After saving", cut.Markup);
        await cut.InvokeAsync(() => cut.FindComponent<OdsCoordinateField>().Instance.LatChanged.InvokeAsync(60.1m));

        cut.WaitForAssertion(() => Assert.Contains("After saving", cut.Markup));
        Assert.Contains("Weather uses now", cut.Markup);
        Assert.Single(cut.FindAll(".wx-changed"));
        Assert.DoesNotContain("linked", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    // ── The delete dialog (AC 8, 23, 31) ────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_typed_confirmation_is_labelled_described_and_aria_disabled_until_it_matches()
    {
        var point = Point("Oslo", OsloId) with { ForecastEnabled = false, HistoryEnabled = false };
        var weather = Weather(point);
        weather.Setup(w => w.DeletePointAsync(OsloId, It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        await using var ctx = PageContext(weather, AdminClaims);
        var done = false;
        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointPurgeDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.Point, point).Add(x => x.Mode, WeatherPurgeMode.Full)
            .Add(x => x.OnDone, () => done = true)));

        var field = cut.Find("input.odc-input");
        Assert.Contains("Type Oslo to confirm", cut.Find($"label[for='{field.Id}']").TextContent);
        var effects = cut.Find("ul.wx-effects");
        Assert.Contains(effects.Id!, field.GetAttribute("aria-describedby")!, StringComparison.Ordinal);
        var danger = DangerButton(cut);
        Assert.Equal("true", danger.GetAttribute("aria-disabled"));
        Assert.Null(danger.GetAttribute("disabled"));

        await cut.InvokeAsync(() => cut.Find(".wx-confirm").Click());
        cut.WaitForAssertion(() => Assert.Contains("Type Oslo exactly to confirm.", cut.Markup));
        weather.Verify(w => w.DeletePointAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

        await cut.InvokeAsync(() => cut.FindComponent<OdsTextInputField>().Instance.ValueChanged.InvokeAsync("Oslo"));
        Assert.Null(DangerButton(cut).GetAttribute("aria-disabled"));
        await cut.InvokeAsync(() => cut.Find(".wx-confirm").Click());

        cut.WaitForAssertion(() => Assert.True(done));
    }

    [Theory]
    [InlineData(true, true, "its forecast and historical data stop being fetched;")]
    [InlineData(true, false, "its forecast stops being fetched;")]
    [InlineData(false, true, "its historical data stops being fetched;")]
    [InlineData(false, false, null)]
    public async Task Deleting_a_point_with_weather_still_on_says_it_stops_in_the_same_step(bool forecast, bool history, string? expected)
    {
        var point = Point("Oslo", OsloId) with { ForecastEnabled = forecast, HistoryEnabled = history };
        await using var ctx = PageContext(Weather(point), AdminClaims);
        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointPurgeDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.Point, point).Add(x => x.Mode, WeatherPurgeMode.Full)));

        var effects = cut.Find("ul.wx-effects").TextContent;
        if (expected is null)
        {
            Assert.DoesNotContain("being fetched", effects, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains(expected, effects, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_history_while_it_is_on_says_it_stops_in_the_same_step(bool history)
    {
        var point = Point("Oslo", OsloId) with { HistoryEnabled = history };
        await using var ctx = PageContext(Weather(point), AdminClaims);
        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointPurgeDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.Point, point).Add(x => x.Mode, WeatherPurgeMode.HistoryOnly)));

        var effects = cut.Find("ul.wx-effects").TextContent;
        Assert.Equal(history, effects.Contains("historical data stops being fetched", StringComparison.Ordinal));
    }

    // A user presses the <button>, not the wrapper span: MudButton stops click propagation unless told
    // otherwise, so a click on the button must still reach the dialog's handler.
    [Theory]
    [InlineData(WeatherPurgeMode.HistoryOnly)]
    [InlineData(WeatherPurgeMode.Full)]
    public async Task Pressing_the_danger_button_itself_confirms_the_delete(WeatherPurgeMode mode)
    {
        var point = Point("Oslo", OsloId) with { ForecastEnabled = false, HistoryEnabled = false };
        var weather = Weather(point);
        weather.Setup(w => w.DeletePointAsync(OsloId, It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        weather.Setup(w => w.PurgePointHistoryAsync(OsloId, It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        await using var ctx = PageContext(weather, AdminClaims);
        var done = false;
        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointPurgeDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.Point, point).Add(x => x.Mode, mode)
            .Add(x => x.OnDone, () => done = true)));

        await cut.InvokeAsync(() => DangerButton(cut).Click());
        cut.WaitForAssertion(() => Assert.Contains("Type Oslo exactly to confirm.", cut.Markup));

        await cut.InvokeAsync(() => cut.FindComponent<OdsTextInputField>().Instance.ValueChanged.InvokeAsync("Oslo"));
        await cut.InvokeAsync(() => DangerButton(cut).Click());

        cut.WaitForAssertion(() => Assert.True(done));
        if (mode == WeatherPurgeMode.Full)
        {
            weather.Verify(w => w.DeletePointAsync(OsloId, It.IsAny<CancellationToken>()), Times.Once);
        }
        else
        {
            weather.Verify(w => w.PurgePointHistoryAsync(OsloId, It.IsAny<CancellationToken>()), Times.Once);
        }
    }

    [Theory]
    [InlineData(WeatherPurgeMode.Full)]
    [InlineData(WeatherPurgeMode.HistoryOnly)]
    public async Task The_delete_dialogs_never_speak_of_linked_or_unlinked_places(WeatherPurgeMode mode)
    {
        var point = Point("Oslo", OsloId) with { ForecastEnabled = false, HistoryEnabled = false };
        await using var ctx = PageContext(Weather(point), AdminClaims);

        var cut = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointPurgeDialog>(d => d
            .Add(x => x.Open, true).Add(x => x.Point, point).Add(x => x.Mode, mode)));

        Assert.DoesNotContain("linked", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    // ── A place's Weather source and sections (#668 §3.2–3.3) ─────────────────────────────────────────

    [Fact]
    public async Task The_match_alone_decides_which_sections_draw_without_an_options_read()
    {
        var weather = Weather();
        weather.Setup(w => w.CurrentAsync(OsloId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherCurrentResponse>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 }));
        await using var ctx = PageContext(weather, AdminClaims);
        var reads = new WeatherPointReads(weather.Object);

        IRenderedComponent<LocationWeatherSections> Render(LocationWeather? w) =>
            ctx.Render<LocationWeatherSections>(p => p.Add(s => s.Location, Place() with { Weather = w }).Add(s => s.Reads, reads));

        var both = Render(Nearest(Matched(), Matched() with { HasStoredHistory = true }));
        // A failed forecast leaves the history section working (AC 14).
        both.WaitForAssertion(() => Assert.Contains("The forecast couldn’t be loaded", both.Markup));
        // The Locations wrapper keeps its label, its source meta and its noun.
        Assert.Contains("The rest of this location is unaffected.", both.Markup);
        Assert.Equal("Weather", both.FindComponent<WeatherForecastSection>().Instance.Label);
        Assert.Single(both.FindComponents<WeatherHistorySection>());
        Assert.Equal(2, both.FindComponents<OdsRecordSection>().Count(s => s.Instance.Meta == "from Oslo · 2 km"));

        // Forecast and history from different points: each section names its own source.
        var split = Render(Nearest(Matched(), Matched() with { WeatherPointId = BergenId, Name = "Bygdøy", DistanceKm = 4 }));
        Assert.Single(split.FindComponents<OdsRecordSection>(), s => s.Instance.Meta == "from Bygdøy · 4 km");
        Assert.Equal(BergenId, split.FindComponent<WeatherHistorySection>().Instance.WeatherPointId);

        var historyOnly = Render(Nearest(null, Matched() with { ForecastEnabled = false, HasStoredHistory = true }));
        Assert.Empty(historyOnly.FindComponents<LocationWeatherForecastSection>());
        Assert.Single(historyOnly.FindComponents<WeatherHistorySection>());

        var none = Render(new LocationWeather { PlaceMatch = WeatherPlaceMatch.NoneWithinRange, MaxDistanceKm = 50 });
        Assert.Empty(none.FindComponents<LocationWeatherForecastSection>());
        Assert.Empty(none.FindComponents<WeatherHistorySection>());

        // No weather.read: the server sends no Weather, and nothing draws.
        var hidden = Render(null);
        Assert.Empty(hidden.FindComponents<LocationWeatherSourceSection>());

        weather.Verify(w => w.OptionsAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task The_weather_source_groups_one_point_serving_both_kinds_and_shows_distance_and_the_open_link_to_a_points_reader()
    {
        await using var ctx = PageContext(Weather(), AdminClaims);
        var both = Nearest(Matched(), Matched());

        var admin = ctx.Render<LocationWeatherSourceSection>(p => p.Add(s => s.Weather, both).Add(s => s.PlaceName, "Storgata 1")
            .Add(s => s.LocationId, StorgataId).Add(s => s.CanOpenPoints, true));
        var group = admin.Find("[role=group]");
        Assert.Equal("Forecast and history", admin.Find($"#{group.GetAttribute("aria-labelledby")}").TextContent);
        Assert.Contains("2 km", admin.Markup);
        Assert.Contains("from Storgata 1 to the point", admin.Markup);
        Assert.Equal($"/weather-points?open={OsloId}", admin.Find(".wx-open-link").GetAttribute("href"));
        Assert.Equal("Open Oslo in Weather points", admin.Find(".wx-open-link").TextContent);
        Assert.Empty(admin.FindAll("button"));

        var user = ctx.Render<LocationWeatherSourceSection>(p => p.Add(s => s.Weather, both).Add(s => s.PlaceName, "Storgata 1")
            .Add(s => s.LocationId, StorgataId));
        Assert.Empty(user.FindAll(".wx-open-link"));
    }

    [Fact]
    public async Task The_weather_source_splits_kinds_names_a_missing_one_and_warns_of_a_time_zone_mismatch()
    {
        await using var ctx = PageContext(Weather(), AdminClaims);
        var forecastOnly = Nearest(Matched() with { TimeZoneMismatch = true }, null) with { MaxDistanceKm = 25 };

        var cut = ctx.Render<LocationWeatherSourceSection>(p => p.Add(s => s.Weather, forecastOnly).Add(s => s.PlaceName, "Storgata 1")
            .Add(s => s.LocationId, StorgataId));

        Assert.Single(cut.FindAll("[role=group]"));
        Assert.Contains("No weather point with measured history within 25 km.", cut.Markup);
        Assert.Contains("Oslo keeps a different time zone from Storgata 1, so a weather day may be off by one.", cut.Markup);
        Assert.Empty(cut.FindAll("[aria-invalid]"));
    }

    [Theory]
    [InlineData(WeatherPlaceMatch.NoneWithinRange, "No weather point is within 40 km of Storgata 1.")]
    [InlineData(WeatherPlaceMatch.NoCoordinates, "Storgata 1 has no map coordinates, so no weather point can be matched.")]
    [InlineData((WeatherPlaceMatch)99, "No weather point is within 40 km of Storgata 1.")]
    public async Task A_place_without_a_match_says_why_and_offers_only_the_links_its_claims_allow(WeatherPlaceMatch match, string expected)
    {
        await using var ctx = PageContext(Weather(), AdminClaims);
        var weather = new LocationWeather { PlaceMatch = match, MaxDistanceKm = 40 };

        var plain = ctx.Render<LocationWeatherSourceSection>(p => p.Add(s => s.Weather, weather).Add(s => s.PlaceName, "Storgata 1")
            .Add(s => s.LocationId, StorgataId));
        Assert.Contains(expected, plain.Markup);
        Assert.Empty(plain.FindAll("a"));

        var admin = ctx.Render<LocationWeatherSourceSection>(p => p.Add(s => s.Weather, weather).Add(s => s.PlaceName, "Storgata 1")
            .Add(s => s.LocationId, StorgataId).Add(s => s.CanOpenPoints, true).Add(s => s.CanOpenSettings, true));
        var links = admin.FindAll("a").Select(a => a.GetAttribute("href")).ToArray();
        Assert.Equal(match == WeatherPlaceMatch.NoCoordinates ? [] : new[] { "/weather-points", "/settings" }, links);
    }

    [Fact]
    public async Task Two_records_on_one_point_share_one_current_and_one_daily_read()
    {
        var weather = Weather();
        var reads = new WeatherPointReads(weather.Object);

        await Task.WhenAll(reads.CurrentAsync(OsloId), reads.CurrentAsync(OsloId), reads.DailyAsync(OsloId), reads.DailyAsync(OsloId));
        await reads.CurrentAsync(BergenId);

        weather.Verify(w => w.CurrentAsync(OsloId, It.IsAny<CancellationToken>()), Times.Once);
        weather.Verify(w => w.DailyAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), OsloId, It.IsAny<CancellationToken>()), Times.Once);
        weather.Verify(w => w.CurrentAsync(BergenId, It.IsAny<CancellationToken>()), Times.Once);

        reads.Forget(OsloId);
        await reads.CurrentAsync(OsloId);
        weather.Verify(w => w.CurrentAsync(OsloId, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    // ── The options cache (AC 25) and the claims refresh (AC 33) ────────────────────────────────────

    [Fact]
    public async Task The_options_cache_is_shared_and_emptied_by_any_authentication_change()
    {
        var weather = Weather();
        var auth = new Switchable();
        var cache = new WeatherPointOptionsCache(weather.Object, auth);

        await cache.GetAsync();
        await cache.GetAsync();
        weather.Verify(w => w.OptionsAsync(null, It.IsAny<CancellationToken>()), Times.Once);

        auth.Announce(signedIn: false);
        auth.Announce(signedIn: true, user: "another");
        await cache.GetAsync();
        weather.Verify(w => w.OptionsAsync(null, It.IsAny<CancellationToken>()), Times.Exactly(2));

        cache.Invalidate();
        await cache.GetAsync();
        weather.Verify(w => w.OptionsAsync(null, It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task Five_parallel_403s_cause_exactly_one_refresh_and_repeats_none()
    {
        var auth = new Switchable();
        var calls = 0;
        var gate = new TaskCompletionSource<bool>();
        var refresher = new WeatherClaimsRefresher(auth, () => { Interlocked.Increment(ref calls); return gate.Task; });

        var parallel = Enumerable.Range(0, 5).Select(_ => refresher.OnResponseAsync(HttpStatusCode.Forbidden)).ToList();
        gate.SetResult(true);
        // The refresh's own announcement keeps the same signed-in user: it must not reset the flag.
        auth.Announce(signedIn: true);
        await Task.WhenAll(parallel);

        Assert.Equal(1, calls);
        Assert.False(await refresher.OnResponseAsync(HttpStatusCode.Forbidden));
        Assert.False(await refresher.OnResponseAsync(HttpStatusCode.Forbidden));
        Assert.False(await refresher.OnResponseAsync(HttpStatusCode.OK));
        Assert.Equal(1, calls);

        // A sign-out and sign-in starts a new session, which may refresh once more.
        auth.Announce(signedIn: false);
        auth.Announce(signedIn: true, user: "another");
        await refresher.OnResponseAsync(HttpStatusCode.Forbidden);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_refresh_that_changes_nothing_still_counts_and_a_non_403_never_refreshes()
    {
        var auth = new Switchable();
        var calls = 0;
        var refresher = new WeatherClaimsRefresher(auth, () => { calls++; return Task.FromResult(false); });

        Assert.False(await refresher.OnResponseAsync(HttpStatusCode.NotFound));
        Assert.Equal(0, calls);
        Assert.False(await refresher.OnResponseAsync(HttpStatusCode.Forbidden));
        Assert.False(await refresher.OnResponseAsync(HttpStatusCode.Forbidden));
        Assert.Equal(1, calls);
    }

    // ── The quiet toast (AC 35) ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_quiet_toast_is_not_a_live_region_and_has_a_close_button()
    {
        await using var ctx = new BunitContext();
        var quiet = ctx.Render<OdsToast>(p => p.Add(t => t.Message, "This place was merged or removed. Reload Locations.").Add(t => t.Severity, OdsToastSeverity.Warning)
            .Add(t => t.Live, false).Add(t => t.OnClose, () => { }));
        var toast = quiet.Find(".odc-toast");
        Assert.Null(toast.GetAttribute("role"));
        Assert.Equal("off", toast.GetAttribute("aria-live"));
        Assert.NotNull(quiet.Find("button.odc-toast-close[aria-label='Dismiss']"));
        Assert.Contains("This place was merged or removed. Reload Locations.", toast.TextContent);

        var live = ctx.Render<OdsToast>(p => p.Add(t => t.Message, "Saved."));
        Assert.Equal("status", live.Find(".odc-toast").GetAttribute("role"));
    }

    // ── Focus (AC 3, 26, 29; §6.4) ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Focus_lands_on_the_new_row_after_create()
    {
        var created = Point("Oslo", OsloId);
        var weather = Weather(Point("Bergen", BergenId), created);
        await using var ctx = PageContext(weather, AdminClaims);
        var page = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointsPage>());
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".odc-record").Count));
        await page.InvokeAsync(() => page.FindAll("button").First(b => b.TextContent.Contains("New weather point", StringComparison.Ordinal)).Click());
        var dialog = page.FindComponent<WeatherPointDialog>();

        await page.InvokeAsync(() => dialog.Instance.OnCreated.InvokeAsync((created, false)));

        page.WaitForAssertion(() => Assert.Equal([WeatherPointsPage.CardId(OsloId)], LastFocusChain(ctx)));
        Assert.Equal("true", page.Find($"#{WeatherPointsPage.CardId(OsloId)} button[aria-expanded]").GetAttribute("aria-expanded"));
        // The new row's Nearby places section loads as it mounts; its loading and empty lines must not replace this.
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".wx-section"),
            e => e.TextContent.Contains("No place is within 50 km of this point.", StringComparison.Ordinal)));
        Assert.Equal("Weather point Oslo created.", PageAnnouncement(page));
    }

    [Fact]
    public async Task A_deep_link_focuses_the_record_header_and_an_unknown_one_the_h1()
    {
        await using (var ctx = PageContext(Weather(Point("Bergen", BergenId), Point("Oslo", OsloId)), AdminClaims))
        {
            ctx.Services.GetRequiredService<NavigationManager>().NavigateTo($"weather-points?open={OsloId}");
            var page = ctx.Render<WeatherPointsPage>();

            page.WaitForAssertion(() => Assert.Equal([WeatherPointsPage.CardId(OsloId)], LastFocusChain(ctx)));
            Assert.Equal("true", page.Find($"#{WeatherPointsPage.CardId(OsloId)} button[aria-expanded]").GetAttribute("aria-expanded"));
            Assert.DoesNotContain("Showing one weather point", page.Markup);
        }

        var unknown = Weather(Point("Oslo", OsloId));
        unknown.Setup(w => w.PointAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<ExistingWeatherPoint>.Failure(HttpStatusCode.NotFound, new ApiProblem { Status = 404 }));
        await using (var ctx = PageContext(unknown, AdminClaims))
        {
            ctx.Services.GetRequiredService<NavigationManager>().NavigateTo($"weather-points?open={Guid.NewGuid()}");
            var page = ctx.Render<WeatherPointsPage>();

            // An empty chain is the page h1.
            page.WaitForAssertion(() => Assert.Equal([], LastFocusChain(ctx)));
            Assert.Contains("That weather point no longer exists.", page.Markup);
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(0, null)]
    public async Task Deleting_a_point_focuses_the_next_rows_menu_else_the_previous_else_the_h1(int deleted, int? focused)
    {
        var rows = focused is null
            ? new[] { Point("Oslo", OsloId) with { ForecastEnabled = false, HistoryEnabled = false } }
            : [Point("Oslo", OsloId) with { ForecastEnabled = false, HistoryEnabled = false }, Point("Bergen", BergenId) with { ForecastEnabled = false, HistoryEnabled = false }];
        var weather = Weather(rows);
        weather.Setup(w => w.DeletePointAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        await using var ctx = PageContext(weather, AdminClaims);
        var page = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointsPage>());
        page.WaitForAssertion(() => Assert.Equal(rows.Length, page.FindAll(".odc-record").Count));
        var target = rows[deleted];

        await page.InvokeAsync(() => MenuItem(page, $"Delete weather point {target.Name}").OnClick.InvokeAsync());
        await page.InvokeAsync(() => ConfirmField(page, target.Name).ValueChanged.InvokeAsync(target.Name));
        await page.InvokeAsync(() => page.Find(".wx-confirm").Click());

        var expected = focused is { } index ? new[] { WeatherPointsPage.MenuId(rows[index].WeatherPointId) } : [];
        page.WaitForAssertion(() => Assert.Equal(expected, LastFocusChain(ctx)));
        Assert.Contains($"Weather point {target.Name} deleted.", page.Markup);
    }

    [Fact]
    public async Task Deleting_history_returns_focus_to_the_points_own_menu()
    {
        var point = Point("Oslo", OsloId) with { HistoryEnabled = false };
        var weather = Weather(point, Point("Bergen", BergenId));
        weather.Setup(w => w.PurgePointHistoryAsync(OsloId, It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        await using var ctx = PageContext(weather, AdminClaims);
        var page = ctx.Render<ProvidersHost>(p => p.AddChildContent<WeatherPointsPage>());
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".odc-record").Count));

        await page.InvokeAsync(() => MenuItem(page, "Delete weather history of Oslo").OnClick.InvokeAsync());
        await page.InvokeAsync(() => ConfirmField(page, "Oslo").ValueChanged.InvokeAsync("Oslo"));
        await page.InvokeAsync(() => page.Find(".wx-confirm").Click());

        page.WaitForAssertion(() => Assert.Equal([WeatherPointsPage.MenuId(OsloId)], LastFocusChain(ctx)));
    }

    // ── The Locations page's deep link (AC 26, 29) ─────────────────────────────────────────────────────

    [Fact]
    public async Task A_locations_deep_link_focuses_the_record_header_and_an_unknown_one_the_h1()
    {
        await using (var ctx = LocationsPageContext(LocationsFor(Place())))
        {
            ctx.Services.GetRequiredService<NavigationManager>().NavigateTo($"locations?open={StorgataId}");
            var page = ctx.Render<ProvidersHost>(p => p.AddChildContent<LocationsPage>());

            page.WaitForAssertion(() => Assert.Equal([$"loc-{StorgataId}"], LastFocusChain(ctx)));
            Assert.Equal("true", page.Find($"#loc-{StorgataId} button[aria-expanded]").GetAttribute("aria-expanded"));
        }

        await using (var ctx = LocationsPageContext(LocationsFor(Place())))
        {
            ctx.Services.GetRequiredService<NavigationManager>().NavigateTo($"locations?open={Guid.NewGuid()}");
            var page = ctx.Render<ProvidersHost>(p => p.AddChildContent<LocationsPage>());

            page.WaitForAssertion(() => Assert.Equal([], LastFocusChain(ctx)));
            Assert.Contains("That location no longer exists.", page.Markup);
        }
    }

    // ── Source lints (AC 19, 24) ────────────────────────────────────────────────────────────────────

    [Fact]
    public void No_markup_string_renders_a_weather_surface()
    {
        var files = Directory.EnumerateFiles(Path.Combine(ClientSource.Root, "Pages", "Weather"), "*.*")
            .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .ToList();
        Assert.True(files.Count >= 20, $"The lint's scan set shrank to {files.Count} files.");
        var offenders = files.Where(f =>
        {
            var text = File.ReadAllText(f);
            return text.Contains("MarkupString", StringComparison.Ordinal) || text.Contains("innerHTML", StringComparison.Ordinal);
        }).ToList();
        Assert.True(offenders.Count == 0, $"MarkupString or innerHTML in: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void No_old_weather_claim_survives_in_the_client()
    {
        var offenders = Directory.EnumerateFiles(ClientSource.Root, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f =>
            {
                var text = File.ReadAllText(f);
                return new[] { "weather.locations.read", "weather.locations.update", "weather.history.delete", "WeatherLocationsRead", "WeatherLocationsUpdate", "WeatherHistoryDelete" }
                    .Any(old => text.Contains(old, StringComparison.Ordinal));
            })
            .ToList();
        Assert.Empty(offenders);
    }

    // ── Harness ─────────────────────────────────────────────────────────────────────────────────────

    private static ExistingWeatherPoint Point(string name, Guid id) => new()
    {
        WeatherPointId = id,
        Name = name,
        SettingsVersion = Guid.NewGuid(),
        ForecastEnabled = true,
        HistoryEnabled = true,
        IsTracked = true,
        HistoryWindowSummary = new WeatherHistoryWindowSummary { Count = 1, EarliestFrom = new DateOnly(2025, 1, 1), HasOpenEnd = true },
        HistoryWindows = [new ExistingWeatherHistoryWindow { From = new DateOnly(2025, 1, 1), Status = WeatherHistoryWindowStatus.Collecting, CoveredDays = 300 }],
        Site = new WeatherPointSiteDto { Version = 1, Latitude = 59.914m, Longitude = 10.752m, TimeZoneId = "Europe/Oslo", AppliedAt = new DateTime(2026, 3, 2) },
        EnabledAt = new DateTime(2026, 3, 2),
    };

    private static ExistingLocation Place() => new()
    {
        LocationId = StorgataId,
        Name = "Storgata 1",
        Latitude = 59.9133m,
        Longitude = 10.7389m,
        HasCoordinates = true,
        TimeZoneId = "Europe/Oslo",
    };

    private static MatchedWeatherPoint Matched() => new() { WeatherPointId = OsloId, Name = "Oslo", DistanceKm = 2, ForecastEnabled = true, HistoryEnabled = true };

    private static LocationWeather Nearest(MatchedWeatherPoint? forecast, MatchedWeatherPoint? history) =>
        new() { PlaceMatch = WeatherPlaceMatch.Nearest, MaxDistanceKm = 50, Forecast = forecast, History = history };


    private static ApiResult<T> Ok<T>(T value) => ApiResult<T>.Success(value, HttpStatusCode.OK);

    private static Mock<IWeatherApiClient> Weather(params ExistingWeatherPoint[] points)
    {
        var weather = new Mock<IWeatherApiClient>();
        weather.Setup(w => w.PointsAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PagedResult<ExistingWeatherPoint> { Items = [.. points], TotalCount = points.Length }));
        weather.Setup(w => w.OptionsAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherPointOptions()));
        weather.Setup(w => w.CurrentAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new WeatherCurrentResponse { Status = WeatherStatus.NoData }));
        weather.Setup(w => w.DailyAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new WeatherDailyResponse { History = new WeatherHistoryBounds() }));
        weather.Setup(w => w.NearbyLocationsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new WeatherPointNearbyLocations { Limit = 200, MaxDistanceKm = 50 }));
        // The single-point read the Settings dialog and the History windows section load (#437).
        foreach (var p in points)
        {
            weather.Setup(w => w.PointAsync(p.WeatherPointId, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(p));
        }

        return weather;
    }

    private static BunitContext PageContext(Mock<IWeatherApiClient> weather, IReadOnlyList<string> claims, Mock<ILocationsApiClient>? locations = null)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var auth = new SignedInWith(claims);
        ctx.Services.AddSingleton<AuthenticationStateProvider>(auth);
        ctx.Services.AddSingleton(weather.Object);
        ctx.Services.AddSingleton((locations ?? UnifiedLocationsTestKit.Locations()).Object);
        var settings = new Mock<ISystemSettingsApiClient>();
        settings.Setup(s => s.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new SystemSettingsDto { WeatherMaxTrackedPoints = 5 }));
        ctx.Services.AddSingleton(settings.Object);
        ctx.Services.AddSingleton(new Mock<IPageStateService>().Object);
        ctx.Services.AddSingleton<IWeatherPointOptionsCache>(new WeatherPointOptionsCache(weather.Object, auth));
        ctx.Services.AddSingleton<IWeatherClaimsRefresher>(new WeatherClaimsRefresher(auth, () => Task.FromResult(false)));
        // Both pages draw OdsLocationMap in an expanded record.
        ctx.Services.AddSingleton(new Mock<IMapStylesCache>().Object);
        ctx.Services.AddSingleton(Mock.Of<Odyssey.Client.Theme.IUserPreferenceService>(p => p.Current == new Odyssey.Client.Theme.UserPreferencesPage(true, "NOK", "NOK")));
        // The record's Weather history widgets read the clock.
        ctx.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero)));
        ctx.UseInteractivity();
        return ctx;
    }

    /// <summary>The ids the page last asked <c>odsFocusChainOrHeading</c> to try; an empty chain is the page h1.</summary>
    private static string[] LastFocusChain(BunitContext ctx) =>
        ctx.JSInterop.Invocations.LastOrDefault(i => i.Identifier == "odsFocusChainOrHeading").Arguments?[0] as string[] ?? ["(no focus call)"];

    /// <summary>A row-menu item, by the accessible name that says which record it acts on.</summary>
    /// <summary>What the page's own polite region says: the first announcer in its tree, ahead of every section's and dialog's.</summary>
    private static string? PageAnnouncement(IRenderedComponent<ProvidersHost> page) =>
        page.FindComponent<WeatherPointsPage>().FindComponents<OdsLiveAnnouncer>()[0].Instance.Message;

    /// <summary>The delete dialog's typed confirmation — not the page's search field, which is a text input too.</summary>
    private static OdsTextInputField ConfirmField(IRenderedComponent<ProvidersHost> page, string name) =>
        page.FindComponents<OdsTextInputField>().Single(f => f.Instance.Label == $"Type {name} to confirm").Instance;

    private static OdsMenuItem MenuItem<TPage>(IRenderedComponent<TPage> page, string ariaLabel) where TPage : class, IComponent =>
        page.FindComponents<OdsMenu>().SelectMany(m => m.Instance.Items).Single(i => i.AriaLabel == ariaLabel);

    private static Mock<ILocationsApiClient> LocationsFor(params ExistingLocation[] places)
    {
        var locations = UnifiedLocationsTestKit.Locations(places);
        locations.Setup(a => a.ListAllAsync(It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<bool?>(), It.IsAny<bool?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(places.ToList()));
        return locations;
    }

    /// <summary>The Locations page as a User holding <c>locations.update</c> and <c>weather.read</c>.</summary>
    private static BunitContext LocationsPageContext(Mock<ILocationsApiClient> locations, Mock<IWeatherApiClient>? weather = null)
    {
        var ctx = PageContext(weather ?? Weather(), [PermissionClaims.LocationsRead, PermissionClaims.LocationsUpdate, PermissionClaims.WeatherRead], locations);
        ctx.Services.AddSingleton(new Mock<IClipboardService>().Object);
        ctx.UseInteractivity();
        return ctx;
    }

    private static async Task Press(IRenderedComponent<ProvidersHost> cut, string label)
    {
        var button = cut.FindAll("button").Last(b => b.TextContent.Contains(label, StringComparison.Ordinal));
        await cut.InvokeAsync(() => button.Click());
    }

    private static AngleSharp.Dom.IElement DangerButton(IRenderedComponent<ProvidersHost> cut) =>
        cut.Find(".wx-confirm button");

    /// <summary>An authentication provider the test can announce a sign-in or sign-out on.</summary>
    private sealed class Switchable : AuthenticationStateProvider
    {
        private AuthenticationState state = For(true, "first");

        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(state);

        public void Announce(bool signedIn, string user = "first")
        {
            state = For(signedIn, user);
            NotifyAuthenticationStateChanged(Task.FromResult(state));
        }

        private static AuthenticationState For(bool signedIn, string user) => new(signedIn
            ? new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], "test"))
            : new ClaimsPrincipal(new ClaimsIdentity()));
    }
}
