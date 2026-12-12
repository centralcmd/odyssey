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
/// WeatherAlertBanner, WeatherTodayStrip, the card settings' "Also show").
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

    // ── The air-quality tile ─────────────────────────────────────────────────────────────────────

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

        var today = WeatherTodayStrip.Today(response, now);
        Assert.NotNull(today);
        Assert.Equal(AirQualityBand.Low, today!.Now.Band);
        // 23:00 UTC is 01:00 on the 24th in Oslo, so the very-high step is tomorrow there.
        Assert.Equal(AirQualityBand.High, today.Later!.Band);

        var flat = WeatherTodayStrip.Today(response with { Steps = [Step(10, AirQualityBand.Medium), Step(14, AirQualityBand.Low)] }, now);
        Assert.Null(flat!.Later);
        Assert.Null(WeatherTodayStrip.Today(response with { Steps = [Step(14, AirQualityBand.Low)] }, now));
    }

    // ── The banner ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_banner_is_not_a_live_region_and_says_from_for_an_upcoming_warning()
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
        Assert.Equal(MudBlazor.Severity.Error, banner.FindComponent<MudBlazor.MudAlert>().Instance.Severity);
        Assert.Contains("Yellow warning:", banner.Find(".wx-alert-head").TextContent);
        Assert.Equal("Kuling", banner.Find(".wx-alert-head [lang=nb]").TextContent);
        banner.FindAll("button").Single(b => b.TextContent.Contains("1 more warning")).Click();
        Assert.Contains("Red warning from", banner.FindAll(".wx-alert-more .wx-alert-head")[0].TextContent);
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
    public async Task The_card_shows_current_warnings_and_todays_sun_above_the_tiles()
    {
        await using var ctx = FeedCard(weather =>
        {
            weather.Setup(w => w.AlertsAsync(null, null, null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherAlertsResponse
            {
                Status = WeatherFeedStatus.Ok,
                Alerts = [Alert("a", WeatherAwarenessColour.Orange, active: true, "Gale", WeatherAlertRules.LanguageEnglish)],
            }));
            weather.Setup(w => w.AstronomyAsync(null, null, null, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new WeatherAstronomyResponse
            {
                Status = WeatherFeedStatus.Ok,
                SunStatus = WeatherFeedStatus.Ok,
                MoonStatus = WeatherFeedStatus.NoData,
                Days = [new() { Date = new DateOnly(2026, 10, 23), Sun = new() { State = SunState.PolarNight } }],
            }));
        });

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => Assert.Contains("Orange warning:", card.Find(".wx-alerts").TextContent));
        card.WaitForAssertion(() => Assert.Contains("Polar night: the sun does not rise today", card.Find(".wx-today").TextContent));
    }

    [Fact]
    public async Task A_feed_hidden_in_the_card_settings_is_never_requested()
    {
        var state = new Mock<IPageStateService>();
        state.Setup(s => s.LoadAsync<WeatherCardPageState>(DashboardPageState.Key(DashboardKind.Journal, WeatherWidget.Widget)))
            .ReturnsAsync(new WeatherCardPageState { HiddenFeeds = [WeatherCardFeeds.Alerts, WeatherCardFeeds.AirQuality] });
        Mock<IWeatherApiClient>? client = null;
        await using var ctx = FeedCard(weather => client = weather, state);

        var card = ctx.Render<WeatherWidget>();

        card.WaitForAssertion(() => client!.Verify(w => w.AstronomyAsync(null, null, null, It.IsAny<CancellationToken>()), Times.Once));
        client!.Verify(w => w.AlertsAsync(It.IsAny<Guid?>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()), Times.Never);
        client.Verify(w => w.AirQualityAsync(It.IsAny<Guid?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_failed_warnings_read_says_so_with_try_again_and_a_quiet_feed_renders_nothing()
    {
        await using var ctx = FeedCard(weather =>
        {
            weather.Setup(w => w.AlertsAsync(null, null, null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(ApiResult<WeatherAlertsResponse>.Failure(new HttpRequestException("down")));
            weather.Setup(w => w.AirQualityAsync(null, null, null, It.IsAny<CancellationToken>()))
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

        var warnings = card.FindAll(".wx-show-feeds input[type=checkbox]")[0];
        await card.InvokeAsync(() => card.Find($"#{warnings.Id}").Change(false));

        const string said = "You won’t see warnings for this point on the dashboard.";
        card.WaitForAssertion(() => Assert.Contains(card.FindAll("[role=status]"), r => r.TextContent.Contains(said)));
        var line = card.Find(".wx-show-feeds .wx-show-warn");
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
            weather.Setup(w => w.AstronomyAsync(null, null, null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new WeatherAstronomyResponse { Status = WeatherFeedStatus.FeedDisabled }));
            weather.Setup(w => w.AirQualityAsync(null, null, null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new WeatherAirQualityResponse { Status = WeatherFeedStatus.FeedDisabled }));
            setup(weather);
        }, state: state);
    }
}
