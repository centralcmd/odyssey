using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.Client.Pages.Weather;
using MudBlazor.Services;
using Odyssey.Client.Services;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The MET feeds on the dashboard card and in the shared wording (issue #699 §3.1–§3.2; design system · Weather.jsx
/// WeatherAlertBanner, WeatherDayFeeds on the tiles, the hours' feeds, the card settings' Weather warnings row).
/// </summary>
public partial class WeatherClientTests
{
    private static readonly DateTimeOffset FeedNoon = new(2026, 10, 23, 12, 0, 0, TimeSpan.FromHours(2));

    // ── Wording ──────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(WeatherAlertMessageType.Cancel, true, true, false, "Cancelled")]
    [InlineData(WeatherAlertMessageType.Update, true, true, false, "Updated")]
    [InlineData(WeatherAlertMessageType.Alert, false, true, false, "Active")]
    [InlineData(WeatherAlertMessageType.Alert, false, false, false, "Upcoming")]
    [InlineData(WeatherAlertMessageType.Alert, false, false, true, "Ended")]
    [InlineData(WeatherAlertMessageType.Cancel, false, false, true, "Cancelled")]
    [InlineData(WeatherAlertMessageType.Update, true, false, true, "Updated")]
    public void A_warnings_status_word_comes_from_server_fields_first_match_wins(
        WeatherAlertMessageType type, bool superseded, bool active, bool ended, string expected)
    {
        var alert = new WeatherAlertDto { MessageType = type, IsSuperseded = superseded, IsActive = active, IsUpcoming = !active && !ended, HasEnded = ended };
        Assert.Equal(expected, WeatherFeedText.AlertStatus(alert));
    }

    [Theory]
    [InlineData(WeatherFeedKind.Alerts, WeatherFeedBackfillState.Pending, 14, 0, "History queued · 14 months to fetch")]
    [InlineData(WeatherFeedKind.Sun, WeatherFeedBackfillState.InProgress, 1240, 12, "Fetching history · 1,240 days left · 12 requests today")]
    [InlineData(WeatherFeedKind.AirQuality, WeatherFeedBackfillState.WaitingForProvider, 0, 0, "Up to date with MET’s archive")]
    [InlineData(WeatherFeedKind.Moon, WeatherFeedBackfillState.Paused, 3, 0, "Paused: the daily limit is 0")]
    [InlineData(WeatherFeedKind.Moon, WeatherFeedBackfillState.Paused, 3, 40, "Paused until tomorrow · 40 requests today")]
    [InlineData(WeatherFeedKind.Moon, WeatherFeedBackfillState.NotApplicable, 0, 0, "History is off")]
    public void The_backfill_line_names_the_feeds_own_unit(WeatherFeedKind kind, WeatherFeedBackfillState state, int remaining, int used, string expected)
    {
        var feed = new WeatherPointFeed { Kind = kind, Enabled = true, Backfill = new() { State = state, Remaining = remaining, RequestsUsedToday = used } };
        Assert.Equal(expected, WeatherFeedText.Backfill(feed));
    }

    [Fact]
    public void Relative_times_and_languages_follow_the_kit()
    {
        var now = new DateTime(2026, 10, 23, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal("just now", WeatherFeedText.Ago(now.AddSeconds(-20), now));
        Assert.Equal("12 min ago", WeatherFeedText.Ago(now.AddMinutes(-12), now));
        Assert.Equal("3 h ago", WeatherFeedText.Ago(now.AddHours(-3), now));
        Assert.Equal("yesterday", WeatherFeedText.Ago(now.AddHours(-30), now));
        Assert.Equal(WeatherVisuals.Date(now.AddDays(-3)), WeatherFeedText.Ago(now.AddDays(-3), now));
        Assert.Equal("1 day", WeatherFeedText.Units(WeatherFeedKind.Sun, 1));
        Assert.Equal("1 run", WeatherFeedText.Units(WeatherFeedKind.AirQuality, 1));
        Assert.Equal("1 month", WeatherFeedText.Units(WeatherFeedKind.Alerts, 1));
        Assert.Equal("never", WeatherFeedText.Ago(null));
        Assert.Equal("nb", WeatherFeedText.Lang(WeatherAlertRules.LanguageNorwegian));
        Assert.Null(WeatherFeedText.Lang(WeatherAlertRules.LanguageEnglish));
        Assert.Equal("24 h", WeatherFeedText.DayLength(1440));
        Assert.Equal("5 h 56 min", WeatherFeedText.DayLength(356));
    }

    // ── The air-quality record figure ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void Air_quality_today_keeps_later_only_when_higher_and_within_the_points_today()
    {
        var now = new DateTime(2026, 10, 23, 10, 30, 0, DateTimeKind.Utc);
        WeatherAirQualityStepDto Step(int hour, AirQualityBand band) =>
            new() { TimeUtc = new DateTime(2026, 10, 23, 0, 0, 0, DateTimeKind.Utc).AddHours(hour), Band = band };

        var response = new WeatherAirQualityResponse
        {
            TimeZoneId = "Europe/Oslo",
            Steps = [Step(10, AirQualityBand.Low), Step(14, AirQualityBand.Medium), Step(16, AirQualityBand.High), Step(23, AirQualityBand.VeryHigh)],
        };

        var today = WeatherAirQualityToday.Of(response, now);
        Assert.NotNull(today);
        Assert.Equal(AirQualityBand.Low, today!.Now.Band);
        // 23:00 UTC is 01:00 on the 24th in Oslo, so the very-high step is tomorrow there.
        Assert.Equal(AirQualityBand.High, today.Later!.Band);

        var flat = WeatherAirQualityToday.Of(response with { Steps = [Step(10, AirQualityBand.Medium), Step(14, AirQualityBand.Low)] }, now);
        Assert.Null(flat!.Later);
        Assert.Null(WeatherAirQualityToday.Of(response with { Steps = [Step(14, AirQualityBand.Low)] }, now));
    }

    // ── The banner ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Each_warning_is_its_own_alert_toned_by_its_own_level_and_none_is_a_live_region()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var alerts = new[]
        {
            Alert("a", WeatherAwarenessColour.Yellow, active: true, "Kuling", WeatherAlertRules.LanguageNorwegian),
            Alert("b", WeatherAwarenessColour.Red, active: false, "Snow", WeatherAlertRules.LanguageEnglish),
        };

        var banner = ctx.Render<WeatherAlertBanner>(p => p.Add(b => b.Alerts, alerts));

        Assert.Empty(banner.FindAll("[role=alert], [role=status], [aria-live]"));
        Assert.Equal("Weather warnings", banner.Find("ul.wx-alert-list").GetAttribute("aria-label"));
        var items = banner.FindAll("ul.wx-alert-list > li");
        Assert.Equal(2, items.Count);
        Assert.Equal(
            [MudBlazor.Severity.Warning, MudBlazor.Severity.Error],
            banner.FindComponents<MudBlazor.MudAlert>().Select(a => a.Instance.Severity));
        Assert.Contains("Yellow warning:", items[0].QuerySelector(".wx-alert-head")!.TextContent);
        Assert.Equal("Kuling", items[0].QuerySelector(".wx-alert-head [lang=nb]")!.TextContent);
        Assert.Contains("Red warning from", items[1].QuerySelector(".wx-alert-head")!.TextContent);
        Assert.DoesNotContain("more warning", banner.Markup);
        Assert.Equal(2, banner.FindAll("button.wx-alert-btn[aria-expanded=false]").Count);
    }

    [Fact]
    public void The_warnings_own_line_is_the_disclosure_with_no_second_details_line()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var gale = Alert("a", WeatherAwarenessColour.Yellow, active: true, "Gale", WeatherAlertRules.LanguageEnglish) with
        {
            Description = "Strong wind.",
            Instruction = "Secure loose objects.",
        };

        var banner = ctx.Render<WeatherAlertBanner>(p => p.Add(b => b.Alerts, new[] { gale }));

        var line = banner.Find("button.wx-alert-btn");
        Assert.Contains("Yellow warning:", line.TextContent);
        Assert.Equal("false", line.GetAttribute("aria-expanded"));
        Assert.DoesNotContain("Details:", banner.Markup);
        Assert.Empty(banner.FindAll(".wx-alert-details"));

        line.Click();

        line = banner.Find("button.wx-alert-btn");
        Assert.Equal("true", line.GetAttribute("aria-expanded"));
        var body = banner.Find($"#{line.GetAttribute("aria-controls")}");
        Assert.Contains("What to expect", body.TextContent);
        Assert.Contains("Secure loose objects.", body.TextContent);
        Assert.NotNull(banner.Find(".wx-alert-tog[data-open]"));
    }

    [Fact]
    public void Each_warning_opens_on_its_own()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var alerts = new[]
        {
            Alert("a", WeatherAwarenessColour.Orange, active: true, "Rain", WeatherAlertRules.LanguageEnglish) with { Description = "Heavy rain." },
            Alert("b", WeatherAwarenessColour.Yellow, active: true, "Gale", WeatherAlertRules.LanguageEnglish) with { Description = "Strong wind." },
        };

        var banner = ctx.Render<WeatherAlertBanner>(p => p.Add(b => b.Alerts, alerts));

        banner.FindAll("button.wx-alert-btn")[1].Click();

        var lines = banner.FindAll("button.wx-alert-btn");
        Assert.Equal("false", lines[0].GetAttribute("aria-expanded"));
        Assert.Equal("true", lines[1].GetAttribute("aria-expanded"));
        var details = Assert.Single(banner.FindAll(".wx-alert-details"));
        Assert.Contains("Strong wind.", details.TextContent);
    }

    [Fact]
    public void A_stale_read_with_warnings_says_when_they_were_last_checked_under_the_list_outside_every_alert()
    {
        WeatherFeedText.UtcNow = static () => new DateTime(2026, 10, 23, 12, 0, 0, DateTimeKind.Utc);
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        var banner = ctx.Render<WeatherAlertBanner>(p => p
            .Add(b => b.Alerts, new[] { Alert("a", WeatherAwarenessColour.Yellow, active: true, "Gale", WeatherAlertRules.LanguageEnglish) })
            .Add(b => b.Stale, true)
            .Add(b => b.LastSuccessUtc, new DateTime(2026, 10, 23, 9, 0, 0, DateTimeKind.Utc)));

        var stale = banner.Find(".wx-alerts > .wx-feed-stale");
        Assert.EndsWith("Warnings last checked 3 h ago", stale.TextContent.Trim());
        Assert.Empty(banner.FindAll(".wx-alert-list .wx-feed-stale"));
    }

    [Fact]
    public void No_warnings_on_a_stale_read_still_says_when_they_were_last_checked()
    {
        WeatherFeedText.UtcNow = static () => new DateTime(2026, 10, 23, 12, 0, 0, DateTimeKind.Utc);
        using var ctx = new BunitContext();
        ctx.Services.AddMudServices();

        var banner = ctx.Render<WeatherAlertBanner>(p => p
            .Add(b => b.Stale, true)
            .Add(b => b.LastSuccessUtc, new DateTime(2026, 10, 23, 9, 0, 0, DateTimeKind.Utc)));

        Assert.EndsWith("Warnings last checked 3 h ago", banner.Find(".wx-feed-stale").TextContent.Trim());
    }

    // ── The card ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_card_shows_warnings_under_its_head_and_sun_moon_and_air_quality_on_the_day_tiles()
    {
        var today = new DateOnly(2026, 10, 23);
        Mock<IWeatherApiClient>? client = null;
        await using var ctx = FeedCard(weather =>
        {
            client = weather;
            weather.Setup(w => w.AlertsAsync(null, null, null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherAlertsResponse
            {
                Status = WeatherFeedStatus.Ok,
                Alerts = [Alert("a", WeatherAwarenessColour.Orange, active: true, "Gale", WeatherAlertRules.LanguageEnglish)],
            }));
            weather.Setup(w => w.AstronomyAsync(null, It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherAstronomyResponse
            {
                Status = WeatherFeedStatus.Ok,
                SunStatus = WeatherFeedStatus.Ok,
                MoonStatus = WeatherFeedStatus.Ok,
                Days =
                [
                    new()
                    {
                        Date = today,
                        Sun = new() { State = SunState.Normal, Sunrise = new DateTimeOffset(2026, 10, 23, 8, 2, 0, TimeSpan.FromHours(2)), Sunset = new DateTimeOffset(2026, 10, 23, 17, 41, 0, TimeSpan.FromHours(2)) },
                        Moon = new() { Phase = MoonPhase.WaxingCrescent, IlluminationPct = 26.4m },
                    },
                ],
            }));
            weather.Setup(w => w.AirQualityAsync(null, It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherAirQualityResponse
            {
                Status = WeatherFeedStatus.Ok,
                TimeZoneId = "Europe/Oslo",
                Steps =
                [
                    new() { TimeUtc = new DateTime(2026, 10, 23, 8, 0, 0, DateTimeKind.Utc), Aqi = 1.2m, Band = AirQualityBand.Low },
                    new() { TimeUtc = new DateTime(2026, 10, 23, 15, 0, 0, DateTimeKind.Utc), Aqi = 2.4m, Band = AirQualityBand.Medium },
                ],
            }));
        });

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.Contains("Orange warning:", card.Find(".wx-alerts").TextContent));
        // Under the head, before the body.
        Assert.Equal("wx-alerts", card.Find(".odc-card-header").NextElementSibling!.ClassList.First());
        card.WaitForAssertion(() => Assert.Contains("08:02–17:41", card.Find(".wx-day-feeds").TextContent));
        var feeds = card.Find(".wx-day-feeds");
        Assert.Contains("26 %", feeds.TextContent);
        Assert.Equal("Medium", feeds.QuerySelector(".wx-band-medium")!.TextContent);
        Assert.Contains("sunrise 08:02, sunset 17:41, waxing crescent, 26 % lit, air quality at worst medium", feeds.QuerySelector(".sr-only")!.TextContent);
        Assert.Empty(card.FindAll(".wx-today"));
        // Sun and moon for every tile's day; air quality for the point's today and tomorrow, in every zone.
        client!.Verify(w => w.AstronomyAsync(null, today, today.AddDays(WeatherWidget.DaysShown - 1), It.IsAny<CancellationToken>()), Times.Once);
        client.Verify(w => w.AirQualityAsync(null, WeatherWidget.AirFromUtc(today), WeatherWidget.AirToUtc(today), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Hidden_warnings_are_never_requested_and_sun_moon_and_air_quality_follow_the_point_not_the_boxes()
    {
        var state = new Mock<IPageStateService>();
        // A choice kept under the retired "Also show": hidden air quality stays hidden, now as a day-tile measure.
        state.Setup(s => s.LoadAsync<WeatherCardPageState>(DashboardPageState.Key(DashboardKind.Journal, WeatherWidget.Widget)))
            .ReturnsAsync(new WeatherCardPageState { HiddenFeeds = [WeatherCardFeeds.Alerts, WeatherTileMeasures.AirQuality] });
        Mock<IWeatherApiClient>? client = null;
        await using var ctx = FeedCard(weather => client = weather, state);

        var card = ctx.Render<CardWithProviders>();

        card.WaitForAssertion(() => client!.Verify(w => w.AstronomyAsync(null, It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()), Times.Once));
        client!.Verify(w => w.AirQualityAsync(null, It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()), Times.Once);
        client.Verify(w => w.AlertsAsync(It.IsAny<Guid?>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()), Times.Never);

        await card.InvokeAsync(() => card.Find("button[aria-label='Weather card settings']").Click());
        bool Checked(string suffix) => ((AngleSharp.Html.Dom.IHtmlInputElement)card.FindAll(".wx-show input[type=checkbox]")
            .Single(b => b.Id!.EndsWith(suffix, StringComparison.Ordinal))).IsChecked;
        Assert.False(Checked("-airQuality"));
        Assert.True(Checked("-sun"));
        Assert.False(Checked("-feed-alerts"));

        // The next Apply rewrites both lists.
        await card.InvokeAsync(() => card.Find("button:contains('Apply')").Click());
        state.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Journal, WeatherWidget.Widget), It.Is<WeatherCardPageState>(k =>
            k.HiddenMeasures!.SequenceEqual(new[] { WeatherTileMeasures.AirQuality }) && k.HiddenFeeds!.SequenceEqual(new[] { WeatherCardFeeds.Alerts }))), Times.Once);
    }

    [Fact]
    public async Task A_failed_sun_and_moon_read_is_one_line_under_the_tiles_with_try_again()
    {
        await using var ctx = FeedCard(weather => weather.Setup(w => w.AstronomyAsync(null, It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherAstronomyResponse>.Failure(new HttpRequestException("down"))));

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.Contains("Couldn’t load sun and moon.", card.Find(".wx-feed-notes .wx-feed-note").TextContent));
        Assert.Contains("Try again", card.Find(".wx-feed-note button").TextContent);
        // The tiles keep their forecast; the day list is where a successful retry sends focus.
        Assert.NotNull(card.Find(".wx-days[tabindex='-1']"));
        Assert.StartsWith("wx-feed-days-", card.Find(".wx-days").Id);
    }

    [Fact]
    public async Task A_failed_warnings_read_says_so_with_try_again_and_a_quiet_feed_renders_nothing()
    {
        await using var ctx = FeedCard(weather =>
        {
            weather.Setup(w => w.AlertsAsync(null, null, null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(ApiResult<WeatherAlertsResponse>.Failure(new HttpRequestException("down")));
            weather.Setup(w => w.AirQualityAsync(null, It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new WeatherAirQualityResponse { Status = WeatherFeedStatus.OutsideCoverage }));
        });

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.Contains("Couldn’t check for weather warnings.", card.Find(".wx-alert-err").TextContent));
        Assert.Contains("Try again", card.Find(".wx-alert-err button").TextContent);
        Assert.DoesNotContain("Air quality", card.Markup);
    }

    [Fact]
    public async Task A_feed_read_that_throws_settles_as_its_error_and_not_a_skeleton()
    {
        await using var ctx = FeedCard(weather => weather.Setup(w => w.AlertsAsync(null, null, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("down")));

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.Contains("Couldn’t check for weather warnings.", card.Find(".wx-alert-err").TextContent));
    }

    [Fact]
    public async Task Hiding_warnings_in_the_card_settings_is_announced_as_well_as_described()
    {
        await using var ctx = FeedCard(_ => { });
        var card = ctx.Render<CardWithProviders>();
        card.WaitForAssertion(() => Assert.Single(card.FindAll("button[aria-label='Weather card settings']")));
        await card.InvokeAsync(() => card.Find("button[aria-label='Weather card settings']").Click());

        // Weather warnings is the one list's last row.
        var warnings = card.FindAll(".wx-show input[type=checkbox]")[^1];
        await card.InvokeAsync(() => card.Find($"#{warnings.Id}").Change(false));

        const string said = "You won’t see warnings for this point on the dashboard.";
        card.WaitForAssertion(() => Assert.Contains(card.FindAll("[role=status]"), r => r.TextContent.Contains(said)));
        var line = card.Find(".wx-show .wx-show-warn");
        Assert.Contains(said, line.TextContent);
        Assert.Contains(line.Id, card.Find($"#{warnings.Id}").GetAttribute("aria-describedby")!.Split(' '));
    }

    private static WeatherAlertDto Alert(string id, WeatherAwarenessColour colour, bool active, string eventName, string language) => new()
    {
        ProviderAlertId = id,
        MessageType = WeatherAlertMessageType.Alert,
        AwarenessColour = colour,
        AwarenessLevel = (int)colour,
        IsActive = active,
        IsUpcoming = !active,
        EventName = eventName,
        Area = "Oslo",
        Title = eventName,
        Language = language,
        StartsAt = active ? FeedNoon.AddHours(-2) : FeedNoon.AddDays(1),
        EndsAt = FeedNoon.AddDays(2),
    };

    /// <summary>A card with a forecast, so the feeds show; every feed read is quiet unless <paramref name="setup"/> says otherwise.</summary>
    private static BunitContext FeedCard(Action<Mock<IWeatherApiClient>> setup, Mock<IPageStateService>? state = null)
    {
        var home = new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Home" };
        WeatherWidget.LocalNow = static () => new DateTime(2026, 10, 23, 12, 0, 0);
        return Context(weather =>
        {
            weather.Setup(w => w.CurrentAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherCurrentResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Step = new WeatherStep { SymbolCode = "rain", AirTemperatureC = 7, WindSpeedMps = 5, IssuedAtUtc = new DateTime(2026, 10, 23, 10, 0, 0, DateTimeKind.Utc) },
            }));
            weather.Setup(w => w.DailyAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherDailyResponse
            {
                Point = home,
                Status = WeatherStatus.Ok,
                Days = [new WeatherDaySummary { Date = new DateOnly(2026, 10, 23), Forecast = new WeatherDayForecast { SymbolCode = "rain", CoverageHours = 24 } }],
            }));
            weather.Setup(w => w.AlertsAsync(null, null, null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new WeatherAlertsResponse { Status = WeatherFeedStatus.FeedDisabled }));
            weather.Setup(w => w.AstronomyAsync(null, It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new WeatherAstronomyResponse { Status = WeatherFeedStatus.FeedDisabled }));
            weather.Setup(w => w.AirQualityAsync(null, It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new WeatherAirQualityResponse { Status = WeatherFeedStatus.FeedDisabled }));
            setup(weather);
        }, state: state);
    }
}
