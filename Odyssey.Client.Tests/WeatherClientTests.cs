using System.Net;
using System.Security.Claims;
using Bunit;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages.Journal;
using Odyssey.Client.Pages.Weather;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Weather;
using Odyssey.Dtos.Locations;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Weather in the client (issue #348; design system · Weather.jsx, weather-data.js): the symbol words, the
/// units, the Admin menu by claim and state, and the dashboard card's states.
/// </summary>
[Collection(nameof(WeatherWidgetSeam))]
public partial class WeatherClientTests : IDisposable
{
    public void Dispose()
    {
        WeatherWidget.LocalNow = static () => DateTime.Now;
        WeatherFeedText.UtcNow = static () => DateTime.UtcNow;
    }

    // ── Symbols and units ────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("clearsky_day", "Clear sky", "clearsky_day")]
    [InlineData("clearsky_night", "Clear sky", "clearsky_night")]
    [InlineData("partlycloudy_polartwilight", "Partly cloudy", "partlycloudy_polartwilight")]
    [InlineData("cloudy", "Cloudy", "cloudy")]
    [InlineData("lightrain", "Light rain", "lightrain")]
    [InlineData("heavysleetshowersandthunder_day", "Heavy sleet showers and thunder", "heavysleetshowersandthunder_day")]
    // A variant base without a variant draws its day glyph; a variant on a base that has none is ignored.
    [InlineData("fair", "Fair", "fair_day")]
    [InlineData("rainshowers_sometime", "Rain showers", "rainshowers_day")]
    [InlineData("fog_night", "Fog", "fog")]
    // MET spells two thunder bases with a doubled "s" and so do its files, whichever spelling arrives.
    [InlineData("lightsleetshowersandthunder_night", "Light sleet showers and thunder", "lightssleetshowersandthunder_night")]
    public void Every_symbol_has_words_and_mets_own_glyph(string code, string label, string file)
    {
        var symbol = WeatherVisuals.SymbolOf(code)!;
        Assert.True(symbol.Known);
        Assert.Equal(label, symbol.Label);
        Assert.Equal($"images/weather/{file}.svg", symbol.Image);
    }

    [Theory]
    [InlineData("tornado_day")]
    // Thunder only comes with rain, sleet or snow in MET's legend: a clear sky with thunder is not guessed at.
    [InlineData("clearskyandthunder_day")]
    public void An_unknown_symbol_is_never_guessed(string code)
    {
        var symbol = WeatherVisuals.SymbolOf(code)!;
        Assert.False(symbol.Known);
        Assert.Equal("Unknown conditions", symbol.Label);
        Assert.Null(symbol.Image);
        Assert.Equal("cloud", symbol.Icon);
    }

    [Theory]
    [InlineData("lightssleetshowersandthunder_day", "Light sleet showers and thunder")]
    [InlineData("lightssnowshowersandthunder_polartwilight", "Light snow showers and thunder")]
    public void Mets_doubled_s_thunder_codes_resolve_to_their_base(string code, string label)
    {
        var symbol = WeatherVisuals.SymbolOf(code)!;
        Assert.True(symbol.Known);
        Assert.Equal(label, symbol.Label);
        Assert.Equal($"images/weather/{code}.svg", symbol.Image);
    }

    [Fact]
    public void Every_met_legend_code_is_a_known_symbol()
    {
        var unknown = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "met-symbol-codes.txt"))
            .Where(line => line.Length > 0 && line[0] != '#')
            .Where(code => !WeatherVisuals.SymbolOf(code)!.Known)
            .ToList();

        Assert.Empty(unknown);
    }

    [Theory]
    [InlineData(-3.4, "−3°")]
    [InlineData(-0.4, "0°")]
    [InlineData(2.5, "3°")]
    [InlineData(null, "—")]
    public void Temperatures_are_whole_degrees_with_a_true_minus(double? value, string expected) =>
        Assert.Equal(expected, WeatherVisuals.Temp((decimal?)value));

    [Theory]
    [InlineData(0, "N", "north")]
    [InlineData(225, "SW", "south-west")]
    [InlineData(350, "N", "north")]
    [InlineData(-90, "W", "west")]
    public void Wind_direction_reads_as_a_compass_point_with_its_name(int degrees, string point, string words)
    {
        Assert.Equal(point, WeatherVisuals.CompassOf(degrees));
        Assert.Equal(words, WeatherVisuals.CompassWordsOf(degrees));
    }

    [Fact]
    public void The_fingerprint_is_the_shared_rule()
    {
        var location = Location(59.91273m, 10.75027m);
        Assert.Equal("v1:59.913:10.750:12:Europe/Oslo", WeatherVisuals.Fingerprint(location));
    }

    // ── Row menus by claim (issue #388 §3) ───────────────────────────────────────────────────────

    [Fact]
    public void A_location_row_menu_offers_no_weather_point_item()
    {
        var labels = LocationsPage.BuildRowActions(Location(), new LocationsPage.LocationRowClaims(true, true),
                default, default, default, default, default, default)
            .Where(i => !i.Divider).Select(i => i.Label).ToList();

        // A place uses its nearest weather point (issue #665); nothing links one by hand.
        Assert.DoesNotContain(labels, l => l is not null && l.Contains("weather", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(labels.IndexOf("Copy ID") + 1, labels.IndexOf("Merge into…"));
    }

    private static IReadOnlyList<string?> PointLabels(ExistingWeatherPoint p, bool canUpdate = true, bool canDelete = true) =>
        [.. WeatherPointsPage.BuildRowActions(p, canUpdate, canDelete, default, default, default, default).Where(i => !i.Divider).Select(i => i.Label)];

    [Fact]
    public void The_point_menu_follows_state_and_claims()
    {
        var point = Row(Location());
        Assert.Equal(["Weather settings…", "Refresh forecast", "Delete weather history…", "Delete weather point…"], PointLabels(point));
        Assert.Equal(["Weather settings…", "Refresh forecast", "Delete weather history…"], PointLabels(point with { IsHouseholdDefault = true }));
        Assert.Equal(["Weather settings…", "Delete weather history…"], PointLabels(point with { ForecastEnabled = false, HistoryEnabled = false, IsHouseholdDefault = true }).Take(2));
        Assert.Equal(["Weather settings…", "Delete weather history…", "Delete weather point…"], PointLabels(point with { ForecastEnabled = false, HistoryEnabled = false }));
        Assert.Equal(["Weather settings…", "Refresh forecast", "Delete weather history…", "Delete weather point…"], PointLabels(point with { HistoryEnabled = false }));
        Assert.Equal(["Continue deleting…"], PointLabels(point with { PurgeInProgress = true }));
        // Absent without the claim, never dimmed (AC 22).
        Assert.Empty(PointLabels(point, canUpdate: false, canDelete: false));
        Assert.Equal(["Delete weather history…", "Delete weather point…"], PointLabels(point, canUpdate: false));
        Assert.Equal(["Delete weather history…", "Delete weather point…"], PointLabels(point with { ForecastEnabled = false, HistoryEnabled = false }, canUpdate: false));
        Assert.Equal(["Weather settings…"], PointLabels(point with { ForecastEnabled = false, HistoryEnabled = false }, canDelete: false));
        Assert.All(WeatherPointsPage.BuildRowActions(point, true, true, default, default, default, default).Where(i => !i.Divider),
            i => Assert.Contains(point.Name, i.AriaLabel, StringComparison.Ordinal));
    }

    // ── Dashboard card ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Ok_shows_now_the_days_and_the_attribution_from_the_response()
    {
        var home = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" };
        // The card's own clock, pinned, so a run that straddles midnight cannot disagree with itself.
        WeatherWidget.LocalNow = static () => new DateTime(2026, 10, 23, 12, 0, 0);
        var today = new DateOnly(2026, 10, 23);
        Mock<IWeatherApiClient>? api = null;
        await using var ctx = Context(weather =>
        {
            api = weather;
            weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherCurrentResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Step = new WeatherStep { SymbolCode = "rain", AirTemperatureC = -2.6m, WindSpeedMps = 4, WindFromDirectionDeg = 225, IssuedAtUtc = DateTime.UtcNow },
                Attribution = new WeatherAttribution { Text = "Served attribution", License = "NLOD 2.0 / CC BY 4.0", Url = "https://api.met.no/" },
            }));
            weather.Setup(w => w.DailyAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherDailyResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Days =
                [
                    new WeatherDaySummary { Date = today.AddDays(-1), Observed = new WeatherDayObserved { MinTempC = 2, MaxTempC = 9, PrecipitationMm = 1.2m } },
                    new WeatherDaySummary { Date = today, Forecast = new WeatherDayForecast { SymbolCode = "rain", MinTempC = 4, MaxTempC = 11, CoverageHours = 14, PrecipitationMm = 6.2m } },
                    new WeatherDaySummary { Date = today.AddDays(1), Forecast = new WeatherDayForecast { SymbolCode = "cloudy", MinTempC = 3, MaxTempC = 9, CoverageHours = 24 } },
                ],
            }));
        });

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.Contains("−3°", card.Markup));
        // No visible title: the header is the place, with "Weather" only for a screen reader.
        Assert.Equal("Weather · Home", card.Find("h2.wx-place").TextContent.Replace(" ", " ").Trim());
        Assert.Equal("Weather · ", card.Find("h2.wx-place .odc-sr-only").TextContent.Replace(" ", " "));
        Assert.DoesNotContain("wb_sunny", card.Find(".odc-card-header").InnerHtml);
        Assert.Contains("Rain", card.Markup);
        // Now sits in the head — glyph, temperature over wind, all aria-hidden and read as one sentence — and the
        // body draws no Now block.
        var head = card.Find(".odc-card-header");
        Assert.Equal("true", head.QuerySelector(".wx-head-now")!.GetAttribute("aria-hidden"));
        Assert.Equal("−3°", head.QuerySelector(".wx-head-temp")!.TextContent.Trim());
        Assert.EndsWith("4 m/s", head.QuerySelector(".wx-head-wind")!.TextContent.Trim());
        Assert.Contains("Now rain, −3°, wind 4 m/s from south-west.", head.TextContent);
        Assert.Empty(card.FindAll(".wx-now"));
        Assert.NotNull(head.QuerySelector("button[aria-label='Weather card settings']"));
        Assert.Contains("Rain, high 11°, low 4°", card.Markup);
        Assert.Contains("14 h of forecast", card.Markup);
        Assert.Equal(2, card.FindAll(".wx-day").Count);
        // The foot's issue time and attribution moved behind the ⓘ: its text form describes the button.
        Assert.Empty(card.FindAll(".wx-foot"));
        Assert.Empty(card.FindAll(".wx-attr"));
        // Yesterday's measured line is the place page's, not the card's.
        Assert.Empty(card.FindAll(".wx-measured"));
        Assert.DoesNotContain("Station day in UTC", card.Markup);
        // …so the card's daily read starts a day before today (date slack), not two (yesterday plus slack).
        api!.Verify(w => w.DailyAsync(today.AddDays(-1), today.AddDays(WeatherForecastBody.DaysShown), null, It.IsAny<CancellationToken>()), Times.Once);
        var about = card.Find("button[aria-label='About this forecast']");
        var described = card.Find($"#{about.GetAttribute("aria-describedby")}").TextContent;
        Assert.StartsWith("Forecast issued ", described);
        Assert.Contains("Served attribution · NLOD 2.0 / CC BY 4.0, api.met.no.", described);
        Assert.Empty(card.FindAll("button:contains('Refresh')"));
    }

    [Theory]
    [InlineData(WeatherStatus.NoPlace, true, "Go to Weather points")]
    [InlineData(WeatherStatus.NoPlace, false, "An administrator can create a weather point")]
    [InlineData(WeatherStatus.NotConfigured, true, "Open System settings")]
    [InlineData(WeatherStatus.NotConfigured, false, "Weather isn’t set up yet")]
    public void Each_empty_state_names_its_way_out(WeatherStatus status, bool admin, string expected)
    {
        using var ctx = Context(
            weather => weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new WeatherCurrentResponse { Status = status })),
            admin ? [PermissionClaims.WeatherRead, PermissionClaims.WeatherPointsRead, PermissionClaims.WeatherPointsUpdate, PermissionClaims.SystemSettingsUpdate] : null);

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.Contains(expected, card.Markup));
    }

    [Fact]
    public async Task Choosing_a_place_saves_it_and_keeps_the_picker_mounted_and_enabled()
    {
        var home = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" };
        var cabin = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Cabin" };
        Mock<IWeatherApiClient>? client = null;
        await using var ctx = Context(weather =>
        {
            client = weather;
            weather.Setup(w => w.OptionsAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new WeatherPointOptions { Points = [Option(home), Option(cabin)], HouseholdDefaultPointId = home.WeatherPointId }));
            weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherCurrentResponse
            {
                Point = home,
                Status = WeatherStatus.NoData,
            }));
            weather.Setup(w => w.SetPreferenceAsync(cabin.WeatherPointId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        });

        var card = ctx.Render<WeatherWidget>();
        card.WaitForAssertion(() => Assert.Single(card.FindComponents<Odyssey.Client.Components.OdsInlineSelect>()));
        var picker = card.FindComponent<Odyssey.Client.Components.OdsInlineSelect>();

        await card.InvokeAsync(() => picker.Instance.ValueChanged.InvokeAsync(cabin.WeatherPointId.ToString("D")));

        card.WaitForAssertion(() => client!.Verify(w => w.SetPreferenceAsync(cabin.WeatherPointId, It.IsAny<CancellationToken>()), Times.Once));
        // The same component instance survives the reload, never disabled: focus has nowhere to fall.
        Assert.Same(picker.Instance, card.FindComponent<Odyssey.Client.Components.OdsInlineSelect>().Instance);
        Assert.False(picker.Instance.Disabled);
        Assert.Empty(card.FindAll(".wx-skel"));
    }

    [Fact]
    public async Task A_widget_fixed_to_a_point_reads_that_point_and_shows_it_in_a_disabled_picker()
    {
        var home = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" };
        var cabin = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Cabin" };
        Mock<IWeatherApiClient>? client = null;
        await using var ctx = Context(weather =>
        {
            client = weather;
            weather.Setup(w => w.CurrentAsync(cabin.WeatherPointId, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherCurrentResponse
            {
                Point = cabin,
                Status = WeatherStatus.NoData,
            }));
        });

        var card = ctx.Render<WeatherWidget>(p => p
            .Add(c => c.Dashboard, Odyssey.Client.Pages.Dashboards.DashboardKind.WeatherPoints)
            .Add(c => c.FixedPoint, cabin));

        card.WaitForAssertion(() => Assert.Single(card.FindComponents<Odyssey.Client.Components.OdsInlineSelect>()));
        var picker = card.FindComponent<Odyssey.Client.Components.OdsInlineSelect>().Instance;
        // The record's own point, shown but not changeable there; the reader's own choice is neither read nor changed.
        Assert.True(picker.Disabled);
        Assert.Equal(cabin.WeatherPointId.ToString("D"), picker.Value);
        client!.Verify(w => w.CurrentAsync(cabin.WeatherPointId, It.IsAny<CancellationToken>()), Times.Once);
        client.Verify(w => w.CurrentAsync(null, It.IsAny<CancellationToken>()), Times.Never);
        client.Verify(w => w.PreferencesAsync(It.IsAny<CancellationToken>()), Times.Never);
        client.Verify(w => w.SetPreferenceAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_failed_reload_after_a_save_keeps_the_picker_and_says_the_choice_is_saved()
    {
        var home = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" };
        var cabin = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Cabin" };
        var currentCalls = 0;
        await using var ctx = Context(weather =>
        {
            weather.Setup(w => w.OptionsAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new WeatherPointOptions { Points = [Option(home), Option(cabin)], HouseholdDefaultPointId = home.WeatherPointId }));
            weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(() => ++currentCalls == 1
                ? Ok(new WeatherCurrentResponse { Point = home, Status = WeatherStatus.NoData })
                : ApiResult<WeatherCurrentResponse>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 }));
            weather.Setup(w => w.SetPreferenceAsync(cabin.WeatherPointId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        });
        var card = ctx.Render<WeatherWidget>();
        card.WaitForAssertion(() => Assert.Single(card.FindComponents<Odyssey.Client.Components.OdsInlineSelect>()));
        var picker = card.FindComponent<Odyssey.Client.Components.OdsInlineSelect>();

        await card.InvokeAsync(() => picker.Instance.ValueChanged.InvokeAsync(cabin.WeatherPointId.ToString("D")));

        // The picker the viewer is on stays mounted (WCAG 2.4.3); the failure is said beside it.
        card.WaitForAssertion(() => Assert.Contains("Your choice is saved, but the weather couldn’t be reloaded.", card.Markup));
        Assert.Same(picker.Instance, card.FindComponent<Odyssey.Client.Components.OdsInlineSelect>().Instance);
        Assert.DoesNotContain("Weather couldn’t be loaded", card.Markup);
        Assert.DoesNotContain("Weather now shows Cabin", card.Markup);
    }

    [Fact]
    public async Task Someone_who_cannot_choose_a_place_never_loads_the_picker_options()
    {
        Mock<IWeatherApiClient>? client = null;
        await using var ctx = Context(weather =>
        {
            client = weather;
            weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherCurrentResponse
            {
                Point = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" },
                Status = WeatherStatus.NoData,
            }));
        }, claims: [PermissionClaims.WeatherRead]);

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.Contains("Weather", card.Markup));
        card.WaitForAssertion(() => client!.Verify(w => w.CurrentAsync(null, It.IsAny<CancellationToken>()), Times.Once));
        client!.Verify(w => w.OptionsAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
        client.Verify(w => w.PreferencesAsync(It.IsAny<CancellationToken>()), Times.Never);
        Assert.Single(card.FindAll("h2.wx-place"));
        Assert.Empty(card.FindAll("button[aria-label='About this forecast']"));
    }

    [Fact]
    public void A_429_rests_with_try_again()
    {
        using var ctx = Context(weather => weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherCurrentResponse>.Failure(HttpStatusCode.TooManyRequests, new ApiProblem { Status = 429 })));

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.Contains("Weather is resting for a moment", card.Markup));
        Assert.Contains("Try again", card.Markup);
    }

    [Fact]
    public async Task The_picker_is_quiet_and_shows_only_the_place_marking_the_household_default_in_the_list()
    {
        var home = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" };
        var cabin = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Cabin" };
        await using var ctx = Context(weather =>
        {
            weather.Setup(w => w.OptionsAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new WeatherPointOptions { Points = [Option(home), Option(cabin)], HouseholdDefaultPointId = home.WeatherPointId }));
            weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new WeatherCurrentResponse { Point = home, Status = WeatherStatus.NoData }));
        });

        var card = ctx.Render<WeatherWidget>();
        card.WaitForAssertion(() => Assert.Single(card.FindComponents<Odyssey.Client.Components.OdsInlineSelect>()));
        var picker = card.FindComponent<Odyssey.Client.Components.OdsInlineSelect>();

        Assert.True(picker.Instance.Quiet);
        var trigger = card.Find(".wx-picker button.odc-rpp-trigger");
        Assert.Contains("quiet", trigger.ClassList);
        Assert.Equal("Home", trigger.QuerySelector("b")!.TextContent);
        Assert.Null(trigger.QuerySelector(".odc-rpp-prefix"));
        // The name starts with what is shown (WCAG 2.5.3) and says what it picks.
        Assert.Equal("Home, Weather point", trigger.GetAttribute("aria-label"));
        Assert.Equal([("Home", "Household default"), ("Cabin", null)], picker.Instance.Options.Select(o => (o.Label, o.Note)));
        // A screen reader still finds the card by its heading; the place rides in the picker's name.
        Assert.Equal("Weather", card.Find("h2.odc-sr-only").TextContent);
        Assert.Empty(card.FindAll("h2.wx-place"));
    }

    [Fact]
    public async Task A_stale_forecast_keeps_its_warning_in_the_card_while_the_issue_time_and_attribution_go_behind_the_info_button()
    {
        var home = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" };
        await using var ctx = Context(weather =>
        {
            weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherCurrentResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Stale = true,
                Step = new WeatherStep { SymbolCode = "rain", AirTemperatureC = 4, IssuedAtUtc = DateTime.UtcNow },
                Attribution = new WeatherAttribution(),
            }));
        });

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.Contains("Not up to date", card.Find(".wx-foot .wx-stale").TextContent));
        Assert.Empty(card.FindAll(".wx-attr"));
        Assert.DoesNotContain("Weather data from MET Norway", card.Find(".wx-foot").TextContent);
        Assert.NotNull(card.Find("button[aria-label='About this forecast']"));
    }

    [Theory]
    [InlineData(WeatherStatus.NoPlace)]
    [InlineData(WeatherStatus.NotConfigured)]
    public void With_no_place_to_name_the_card_draws_no_header_row_but_keeps_its_heading(WeatherStatus status)
    {
        using var ctx = Context(weather => weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new WeatherCurrentResponse { Status = status })));

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.NotEmpty(card.FindAll(".wx-empty")));
        Assert.Empty(card.FindAll(".odc-card-header"));
        Assert.Equal("Weather", card.Find("h2.odc-sr-only").TextContent);
    }

    [Theory]
    [InlineData("https://api.met.no/", "api.met.no")]
    [InlineData("http://example.org/path/", "example.org/path")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    public void The_attribution_address_is_the_served_url_without_its_scheme(string? url, string expected) =>
        Assert.Equal(expected, WeatherVisuals.AttributionAddress(url));

    [Fact]
    public void The_cards_picker_names_the_household_default_bare_while_preferences_keeps_its_suffix()
    {
        var home = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" };
        var options = new WeatherPointOptions { Points = [Option(home)], HouseholdDefaultPointId = home.WeatherPointId };

        Assert.Equal(("Home", "Household default"), WeatherVisuals.CardPickerOptions(options).Select(o => (o.Label, o.Note)).Single());
        Assert.Equal("Home (household default)", WeatherVisuals.PickerOptions(options).Single().Label);
        Assert.Equal("Household default", WeatherVisuals.CardPickerOptions(new WeatherPointOptions()).Single().Label);
    }

    [Fact]
    public void The_set_up_link_needs_read_as_well_as_update()
    {
        using var ctx = Context(
            weather => weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new WeatherCurrentResponse { Status = WeatherStatus.NoPlace })),
            [PermissionClaims.WeatherRead, PermissionClaims.WeatherPointsUpdate]);

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.Contains("An administrator can create a weather point", card.Markup));
        Assert.DoesNotContain("Go to Weather points", card.Markup);
    }

    // ── Day-tile measures (the card's ⚙) ─────────────────────────────────────────────────────────────

    [Fact]
    public void A_day_sentence_reads_every_measure_the_tile_shows_and_only_those()
    {
        var day = new WeatherDaySummary
        {
            Date = new DateOnly(2026, 10, 23),
            Forecast = new WeatherDayForecast
            {
                SymbolCode = "rain",
                MinTempC = 4,
                MaxTempC = 11,
                PrecipitationMm = 6.2m,
                MeanWindSpeedMps = 4.4m,
                WindFromDirectionDeg = 225,
                MeanRelativeHumidityPct = 78.4m,
                MeanAirPressureHpa = 1011.6m,
                MaxUvIndexClearSky = 2.6m,
                CoverageHours = 24,
            },
        };

        Assert.Equal("Rain, high 11°, low 4°, 6.2 mm precipitation, wind 4 m/s from south-west, humidity 78 %, pressure 1012 hPa, UV index 3",
            WeatherForecastBody.DaySentence(day));
        var some = WeatherTileMeasures.FromHidden([WeatherTileMeasures.Temperature, WeatherTileMeasures.Pressure, WeatherTileMeasures.Uv]);
        Assert.Equal("Rain, 6.2 mm precipitation, wind 4 m/s from south-west, humidity 78 %", WeatherForecastBody.DaySentence(day, some));
        // A day without UV says so rather than reading a dash.
        Assert.EndsWith("UV index 3", WeatherForecastBody.DaySentence(day));
        Assert.EndsWith("UV index unknown", WeatherForecastBody.DaySentence(day with { Forecast = day.Forecast! with { MaxUvIndexClearSky = null } }));
    }

    [Fact]
    public void The_kept_measures_drop_unknown_keys_and_keep_display_order()
    {
        var kept = WeatherTileMeasures.FromHidden(["uv", "nonsense", "wind"]);
        Assert.Equal(["wind", "uv"], kept.Hidden);
        Assert.False(kept.Shows("wind"));
        Assert.True(kept.Shows("humidity"));
        Assert.True(WeatherTileMeasures.FromHidden(null).ShowsEverything);
        Assert.True(kept.With("wind", true).With("uv", true).ShowsEverything);
    }

    [Fact]
    public async Task The_kept_choice_hides_tile_measures_and_never_the_heads_now()
    {
        var home = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" };
        WeatherWidget.LocalNow = static () => new DateTime(2026, 10, 23, 12, 0, 0);
        var today = new DateOnly(2026, 10, 23);
        var state = new Mock<IPageStateService>();
        state.Setup(s => s.LoadAsync<WeatherCardPageState>(DashboardPageState.Key(DashboardKind.Journal, WeatherWidget.Widget)))
            .ReturnsAsync(new WeatherCardPageState { HiddenMeasures = ["temperature", "wind", "humidity", "pressure", "uv"] });
        await using var ctx = Context(weather =>
        {
            weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherCurrentResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Step = new WeatherStep { SymbolCode = "rain", AirTemperatureC = 7, WindSpeedMps = 5, WindFromDirectionDeg = 180, IssuedAtUtc = DateTime.UtcNow },
            }));
            weather.Setup(w => w.DailyAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherDailyResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Days = [new WeatherDaySummary { Date = today, Forecast = new WeatherDayForecast { SymbolCode = "rain", MinTempC = 4, MaxTempC = 11, PrecipitationMm = 6.2m, MeanWindSpeedMps = 3, CoverageHours = 24 } }],
            }));
        }, state: state);

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.Single(card.FindAll(".wx-day")));
        var tile = card.Find(".wx-day");
        Assert.Empty(tile.QuerySelectorAll(".wx-day-temp"));
        Assert.Empty(tile.QuerySelectorAll(".wx-day-facts"));
        Assert.NotNull(tile.QuerySelector(".wx-day-precip"));
        Assert.Contains("Rain, 6.2 mm precipitation", tile.TextContent);
        // The head's now is not the setting's to hide.
        Assert.Equal("7°", card.Find(".wx-head-temp").TextContent.Trim());
        Assert.EndsWith("5 m/s", card.Find(".wx-head-wind").TextContent.Trim());
    }

    [Fact]
    public async Task Apply_shows_the_choice_and_keeps_it_as_the_hidden_measures()
    {
        var home = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" };
        WeatherWidget.LocalNow = static () => new DateTime(2026, 10, 23, 12, 0, 0);
        var today = new DateOnly(2026, 10, 23);
        var state = new Mock<IPageStateService>();
        await using var ctx = Context(weather =>
        {
            weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherCurrentResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Step = new WeatherStep { SymbolCode = "rain", AirTemperatureC = 7, WindSpeedMps = 5, IssuedAtUtc = DateTime.UtcNow },
            }));
            weather.Setup(w => w.DailyAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherDailyResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Days = [new WeatherDaySummary { Date = today, Forecast = new WeatherDayForecast { SymbolCode = "rain", MinTempC = 4, MaxTempC = 11, MeanRelativeHumidityPct = 80, CoverageHours = 24 } }],
            }));
        }, state: state);

        // The dialog is a MudDialog: it renders into the providers beside the card.
        var card = ctx.Render<CardWithProviders>();
        card.WaitForAssertion(() => Assert.Equal(4, card.Find(".wx-day-facts").QuerySelectorAll(".wx-day-fact").Length));

        await card.InvokeAsync(() => card.Find("button[aria-label='Weather card settings']").Click());
        // One list: the six forecast measures, Sun, Moon, Air quality, then Weather warnings.
        var boxes = card.FindAll(".wx-show input[type=checkbox]");
        Assert.Equal(10, boxes.Count);
        Assert.All(boxes, b => Assert.NotNull(card.Find($"#{b.GetAttribute("aria-describedby")}")));
        await card.InvokeAsync(() => card.Find($"#{boxes[3].Id}").Change(false));
        await card.InvokeAsync(() => card.Find("button:contains('Apply')").Click());

        card.WaitForAssertion(() => Assert.Equal(3, card.Find(".wx-day-facts").QuerySelectorAll(".wx-day-fact").Length));
        Assert.DoesNotContain("80 %", card.Find(".wx-day").TextContent);
        state.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Journal, WeatherWidget.Widget),
            It.Is<WeatherCardPageState>(k => k.HiddenMeasures!.SequenceEqual(new[] { "humidity" }))), Times.Once);
    }

    [Theory]
    [InlineData(2.6, "UV 3")]
    [InlineData(2.5, "UV 3")]
    [InlineData(0.0, "UV 0")]
    [InlineData(null, "UV —")]
    public void Uv_reads_the_whole_index_or_a_dash(double? value, string expected) =>
        Assert.Equal(expected, WeatherVisuals.Uv((decimal?)value));

    [Theory]
    [InlineData(0.0, "transform: rotate(180deg)")]
    [InlineData(225.0, "transform: rotate(405deg)")]
    [InlineData(213.4, "transform: rotate(393deg)")]
    public void The_wind_arrow_points_where_the_wind_blows_to(double from, string expected) =>
        Assert.Equal(expected, WeatherVisuals.WindArrowStyle((decimal)from));

    [Fact]
    public async Task A_tile_shows_each_fact_value_and_a_dash_for_one_the_day_lacks()
    {
        var full = new WeatherDayForecast
        {
            SymbolCode = "rain",
            MinTempC = 4,
            MaxTempC = 11,
            MeanWindSpeedMps = 4.4m,
            WindFromDirectionDeg = 225,
            MeanRelativeHumidityPct = 78.4m,
            MeanAirPressureHpa = 1011.6m,
            MaxUvIndexClearSky = 2.6m,
            CoverageHours = 24,
        };
        await using (var ctx = DayContext(full, new Mock<IPageStateService>()))
        {
            var card = ctx.Render<WeatherWidget>();
            card.WaitForAssertion(() => Assert.Equal(4, card.FindAll(".wx-day-fact").Count));
            var facts = card.FindAll(".wx-day-fact");
            Assert.Equal("transform: rotate(405deg)", facts[0].QuerySelector(".wx-wind-arrow")!.GetAttribute("style"));
            Assert.EndsWith("4 m/s", facts[0].TextContent.Trim());
            Assert.EndsWith("78 %", facts[1].TextContent.Trim());
            Assert.EndsWith("1012 hPa", facts[2].TextContent.Trim());
            Assert.EndsWith("UV 3", facts[3].TextContent.Trim());
        }

        var bare = new WeatherDayForecast { SymbolCode = "rain", MinTempC = 4, MaxTempC = 11, CoverageHours = 24 };
        await using (var ctx = DayContext(bare, new Mock<IPageStateService>()))
        {
            var card = ctx.Render<WeatherWidget>();
            card.WaitForAssertion(() => Assert.Equal(4, card.FindAll(".wx-day-fact").Count));
            var facts = card.FindAll(".wx-day-fact");
            // No direction: no arrow, and every missing value is a dash so the tiles keep one height.
            Assert.Null(facts[0].QuerySelector(".wx-wind-arrow"));
            Assert.All(facts.Take(3), f => Assert.EndsWith("—", f.TextContent.Trim()));
            Assert.EndsWith("UV —", facts[3].TextContent.Trim());
            Assert.Contains("wind unknown, humidity unknown, pressure unknown, UV index unknown", card.Find(".wx-day").TextContent);
        }
    }

    [Fact]
    public async Task Cancel_keeps_the_tiles_and_saves_nothing()
    {
        var state = new Mock<IPageStateService>();
        await using var ctx = DayContext(new WeatherDayForecast { SymbolCode = "rain", MeanRelativeHumidityPct = 80, CoverageHours = 24 }, state);
        var card = ctx.Render<CardWithProviders>();
        card.WaitForAssertion(() => Assert.Equal(4, card.FindAll(".wx-day-fact").Count));

        await card.InvokeAsync(() => card.Find("button[aria-label='Weather card settings']").Click());
        var boxes = card.FindAll(".wx-show input[type=checkbox]");
        await card.InvokeAsync(() => card.Find($"#{boxes[3].Id}").Change(false));
        await card.InvokeAsync(() => card.Find("button:contains('Cancel')").Click());

        card.WaitForAssertion(() => Assert.Empty(card.FindAll(".wx-show")));
        Assert.Equal(4, card.FindAll(".wx-day-fact").Count);
        Assert.Contains("80 %", card.Find(".wx-day").TextContent);
        state.Verify(s => s.QueueSave(It.IsAny<string>(), It.IsAny<WeatherCardPageState>()), Times.Never);

        // Opening again starts from what is applied, not from the cancelled draft.
        await card.InvokeAsync(() => card.Find("button[aria-label='Weather card settings']").Click());
        Assert.All(card.FindAll(".wx-show input[type=checkbox]"), b => Assert.True(((AngleSharp.Html.Dom.IHtmlInputElement)b).IsChecked));
    }

    [Fact]
    public async Task Ticking_every_hidden_box_then_apply_keeps_an_empty_hidden_list()
    {
        var state = new Mock<IPageStateService>();
        state.Setup(s => s.LoadAsync<WeatherCardPageState>(DashboardPageState.Key(DashboardKind.Journal, WeatherWidget.Widget)))
            .ReturnsAsync(new WeatherCardPageState { HiddenMeasures = ["wind", "uv"] });
        await using var ctx = DayContext(new WeatherDayForecast { SymbolCode = "rain", CoverageHours = 24 }, state);
        var card = ctx.Render<CardWithProviders>();
        card.WaitForAssertion(() => Assert.Equal(2, card.FindAll(".wx-day-facts .wx-day-fact").Count));

        await card.InvokeAsync(() => card.Find("button[aria-label='Weather card settings']").Click());
        // One plain list: no "Show all", no visible group heading — the legend is for a screen reader only.
        Assert.Empty(card.FindAll("button:contains('Show all')"));
        Assert.Equal("Show on the card", card.Find(".wx-show legend.odc-sr-only").TextContent);
        var labels = card.FindAll(".wx-show .wx-show-row .odc-check-label").Select(l => l.TextContent.Trim()).ToList();
        Assert.Equal(["Temperature", "Precipitation", "Wind", "Humidity", "Pressure", "UV index", "Sun", "Moon", "Air quality", "Weather warnings"], labels);
        foreach (var key in new[] { "wind", "uv" })
        {
            var box = card.FindAll(".wx-show input[type=checkbox]").Single(b => b.Id!.EndsWith($"-{key}", StringComparison.Ordinal));
            await card.InvokeAsync(() => card.Find($"#{box.Id}").Change(true));
        }

        await card.InvokeAsync(() => card.Find("button:contains('Apply')").Click());

        card.WaitForAssertion(() => Assert.Equal(4, card.FindAll(".wx-day-facts .wx-day-fact").Count));
        state.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Journal, WeatherWidget.Widget),
            It.Is<WeatherCardPageState>(k => k.HiddenMeasures != null && k.HiddenMeasures.Count == 0)), Times.Once);
    }

    [Fact]
    public async Task A_kept_choice_that_cannot_be_read_shows_every_measure()
    {
        var faulted = new Mock<IPageStateService>();
        faulted.Setup(s => s.LoadAsync<WeatherCardPageState>(DashboardPageState.Key(DashboardKind.Journal, WeatherWidget.Widget))).ThrowsAsync(new InvalidOperationException("storage"));
        await using (var ctx = DayContext(new WeatherDayForecast { SymbolCode = "rain", MinTempC = 4, MaxTempC = 11, CoverageHours = 24 }, faulted))
        {
            var card = ctx.Render<WeatherWidget>();
            card.WaitForAssertion(() => Assert.Equal(4, card.FindAll(".wx-day-fact").Count));
            Assert.NotNull(card.Find(".wx-day-temp"));
        }

        var none = new Mock<IPageStateService>();
        none.Setup(s => s.LoadAsync<WeatherCardPageState>(DashboardPageState.Key(DashboardKind.Journal, WeatherWidget.Widget))).ReturnsAsync((WeatherCardPageState?)null);
        await using (var ctx = DayContext(new WeatherDayForecast { SymbolCode = "rain", MinTempC = 4, MaxTempC = 11, CoverageHours = 24 }, none))
        {
            var card = ctx.Render<WeatherWidget>();
            card.WaitForAssertion(() => Assert.Equal(4, card.FindAll(".wx-day-fact").Count));
            Assert.NotNull(card.Find(".wx-day-temp"));
        }
    }

    [Fact]
    public async Task A_kept_choice_survives_a_quiet_reload_after_a_place_is_chosen()
    {
        var home = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" };
        var cabin = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Cabin" };
        WeatherWidget.LocalNow = static () => new DateTime(2026, 10, 23, 12, 0, 0);
        var today = new DateOnly(2026, 10, 23);
        var state = new Mock<IPageStateService>();
        state.Setup(s => s.LoadAsync<WeatherCardPageState>(DashboardPageState.Key(DashboardKind.Journal, WeatherWidget.Widget)))
            .ReturnsAsync(new WeatherCardPageState { HiddenMeasures = ["humidity", "pressure"] });
        Mock<IWeatherApiClient>? client = null;
        await using var ctx = Context(weather =>
        {
            client = weather;
            weather.Setup(w => w.OptionsAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherPointOptions { Points = [Option(home), Option(cabin)] }));
            weather.Setup(w => w.SetPreferenceAsync(cabin.WeatherPointId, It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
            weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherCurrentResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Step = new WeatherStep { SymbolCode = "rain", AirTemperatureC = 7, WindSpeedMps = 5, IssuedAtUtc = DateTime.UtcNow },
            }));
            weather.Setup(w => w.DailyAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherDailyResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Days = [new WeatherDaySummary { Date = today, Forecast = new WeatherDayForecast { SymbolCode = "rain", CoverageHours = 24 } }],
            }));
        }, state: state);

        var card = ctx.Render<WeatherWidget>();
        card.WaitForAssertion(() => Assert.Equal(2, card.FindAll(".wx-day-fact").Count));
        var picker = card.FindComponent<Odyssey.Client.Components.OdsInlineSelect>();
        await card.InvokeAsync(() => picker.Instance.ValueChanged.InvokeAsync(cabin.WeatherPointId.ToString("D")));

        card.WaitForAssertion(() => client!.Verify(w => w.CurrentAsync(null, It.IsAny<CancellationToken>()), Times.Exactly(2)));
        Assert.Equal(2, card.FindAll(".wx-day-fact").Count);
        state.Verify(s => s.LoadAsync<WeatherCardPageState>(DashboardPageState.Key(DashboardKind.Journal, WeatherWidget.Widget)), Times.Once);
    }

    private static BunitContext DayContext(WeatherDayForecast forecast, Mock<IPageStateService> state)
    {
        var home = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" };
        WeatherWidget.LocalNow = static () => new DateTime(2026, 10, 23, 12, 0, 0);
        var today = new DateOnly(2026, 10, 23);
        return Context(weather =>
        {
            weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherCurrentResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Step = new WeatherStep { SymbolCode = "rain", AirTemperatureC = 7, WindSpeedMps = 5, IssuedAtUtc = DateTime.UtcNow },
            }));
            weather.Setup(w => w.DailyAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherDailyResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Days = [new WeatherDaySummary { Date = today, Forecast = forecast }],
            }));
        }, state: state);
    }

    private sealed class CardWithProviders : Microsoft.AspNetCore.Components.ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudBlazor.MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudBlazor.MudDialogProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<WeatherWidget>(2);
            builder.CloseComponent();
        }
    }

    // ── Harness ──────────────────────────────────────────────────────────────────────────────────────

    private static ExistingLocation Location(decimal latitude = 59.91273m, decimal longitude = 10.75027m, bool archived = false) => new()
    {
        LocationId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        Name = "Home",
        Latitude = latitude,
        Longitude = longitude,
        AltitudeMeters = 12,
        TimeZoneId = "Europe/Oslo",
        Archived = archived ? DateTime.UtcNow : null,
    };

    private static WeatherPointOption Option(WeatherPointRef point) =>
        new() { WeatherPointId = point.WeatherPointId, Name = point.Name, ForecastEnabled = true, HistoryEnabled = true };

    private static ExistingWeatherPoint Row(ExistingLocation l) => new()
    {
        WeatherPointId = l.LocationId,
        Name = l.Name,
        ForecastEnabled = true,
        HistoryEnabled = true,
        IsTracked = true,
        Site = new WeatherPointSiteDto
        {
            Version = 1,
            Latitude = WeatherRules.RoundCoordinate(l.Latitude!.Value),
            Longitude = WeatherRules.RoundCoordinate(l.Longitude!.Value),
            AltitudeMeters = l.AltitudeMeters,
            TimeZoneId = l.TimeZoneId!,
        },
    };

    private static ApiResult<T> Ok<T>(T value) => ApiResult<T>.Success(value, HttpStatusCode.OK);

    private static BunitContext Context(Action<Mock<IWeatherApiClient>> setup, IReadOnlyList<string>? claims = null, Mock<IPageStateService>? state = null)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        var weather = new Mock<IWeatherApiClient>();
        weather.Setup(w => w.OptionsAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherPointOptions()));
        weather.Setup(w => w.PreferencesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherPreferences()));
        weather.Setup(w => w.DailyAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new WeatherDailyResponse()));
        setup(weather);

        ctx.Services.AddSingleton(weather.Object);
        var auth = new Claims(claims ?? [PermissionClaims.WeatherRead, PermissionClaims.WeatherPreferencesUpdate]);
        ctx.Services.AddSingleton<AuthenticationStateProvider>(auth);
        ctx.Services.AddSingleton<Odyssey.Client.Services.IWeatherPointOptionsCache>(new Odyssey.Client.Services.WeatherPointOptionsCache(weather.Object, auth));
        ctx.Services.AddSingleton((state ?? new Mock<IPageStateService>()).Object);
        ctx.UseInteractivity();
        return ctx;
    }

    private sealed class Claims(IReadOnlyList<string> permissions) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(
                [.. permissions.Select(p => new Claim(PermissionClaims.Type, p))], "test"))));
    }
}

/// <summary>
/// Serialises the weather test classes, which move the weather components' process-wide clock and retry
/// statics (<c>WeatherWidget.LocalNow</c>, <c>WeatherHistorySection.Today</c>, <c>WeatherDayHours.ViewerOffset</c>,
/// <c>WeatherRetry.CoolDown</c>) or render components that read them.
/// </summary>
[CollectionDefinition(nameof(WeatherWidgetSeam), DisableParallelization = true)]
public sealed class WeatherWidgetSeam;
