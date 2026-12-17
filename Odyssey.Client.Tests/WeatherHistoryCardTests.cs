using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Weather;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The Journal dashboard's Weather history card (Odyssey Design System · Dashboard.jsx WeatherHistoryChartCard;
/// docs/components-weather.md "Dashboard — weather history card"), fed by GET /api/weather/history (issue #710): the
/// points it offers, the default point and request window, the measures offered only with values, their units and
/// formats, the ⓘ lines, and the empty card when no point has history.
/// </summary>
public class WeatherHistoryCardTests
{
    static WeatherHistoryCardTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly DateOnly Today = new(2026, 11, 9);
    private static readonly Guid Bergen = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid Oslo = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid Tromso = Guid.Parse("00000000-0000-0000-0000-00000000000c");

    private static WeatherHistoryPeriod Period(DateOnly start, decimal? temp, int? sunrise = null, decimal? precip = null) => new()
    {
        Start = start,
        End = start.AddDays(6),
        ObservedDays = temp is null ? 0 : 7,
        SunDays = sunrise is null ? 0 : 7,
        MeanTempC = temp,
        PrecipitationMm = precip,
        SunriseMinutes = sunrise,
    };

    private static WeatherHistoryResponse Response(params WeatherHistoryPeriod[] periods) => new()
    {
        Point = new WeatherPointRef { WeatherPointId = Oslo, Name = "Oslo" },
        Status = periods.Length > 0 ? WeatherStatus.Ok : WeatherStatus.NoData,
        Resolution = WeatherHistoryResolution.Week,
        From = Today.AddMonths(-12),
        To = Today,
        Periods = periods,
        History = new WeatherHistoryBounds
        {
            Stations = [new WeatherStationRef { Group = WeatherMeasureGroup.Wind, Name = null }],
        },
    };

    private sealed record Harness(BunitContext Ctx, Mock<IWeatherApiClient> Api);

    private static Harness NewContext(WeatherPointOptions options, WeatherHistoryResponse response, Guid? preferred = null)
    {
        var ctx = PageTestContext.Create(PermissionClaims.WeatherRead);
        var api = new Mock<IWeatherApiClient>();
        api.Setup(a => a.HistoryAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<WeatherHistoryResolution>(),
                It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherHistoryResponse>.Success(response, HttpStatusCode.OK));
        api.Setup(a => a.PreferencesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPreferences>.Success(new WeatherPreferences
            {
                DefaultPoint = preferred is { } id ? new WeatherPointRef { WeatherPointId = id } : null,
            }, HttpStatusCode.OK));
        var cache = new Mock<IWeatherPointOptionsCache>();
        cache.Setup(c => c.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPointOptions>.Success(options, HttpStatusCode.OK));
        ctx.Services.AddSingleton(api.Object);
        ctx.Services.AddSingleton(cache.Object);
        ctx.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero)));
        return new Harness(ctx, api);
    }

    private static WeatherPointOptions Options() => new()
    {
        Points =
        [
            new WeatherPointOption { WeatherPointId = Tromso, Name = "Tromsø" },
            new WeatherPointOption { WeatherPointId = Oslo, Name = "Oslo", HistoryFrom = new DateOnly(2020, 1, 1) },
            new WeatherPointOption { WeatherPointId = Bergen, Name = "Bergen", HistoryFrom = new DateOnly(2024, 3, 1) },
        ],
        HouseholdDefaultPointId = Bergen,
    };

    [Fact]
    public async Task The_readers_own_point_is_asked_for_over_the_last_twelve_months_weekly_with_mean_temperature_drawn()
    {
        var h = NewContext(Options(), Response(Period(Today.AddDays(-14), 4.2m), Period(Today.AddDays(-7), 2.1m, 450)), preferred: Oslo);
        await using var _ = h.Ctx;

        var cut = h.Ctx.Render<WeatherHistoryCard>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".odc-sc-leg")));
        h.Api.Verify(a => a.HistoryAsync(Today.AddMonths(-12), Today, WeatherHistoryResolution.Week, Oslo, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains("Mean temperature", cut.Find(".odc-sc-leg").TextContent);
        Assert.Contains("2.1 °C", cut.Find(".odc-sc-leg").TextContent);
        Assert.Contains("Measures", cut.Find(".odc-ms-trigger").TextContent);
        var about = cut.Find("[id^='hcc-about-']").TextContent;
        Assert.StartsWith("Oslo · weekly · last 12 months.", about);
        Assert.Contains("Each point folds its days: mean temperature — mean.", about);
        Assert.Contains("Weather: measured by MET Norway (Frost) · UTC days.", about);
        Assert.Contains("2 weather measures aren’t offered: no station near Oslo measures them", about);
    }

    [Fact]
    public async Task Without_a_preference_the_household_point_with_history_is_the_default()
    {
        var h = NewContext(Options(), Response(Period(Today, 1m)));
        await using var _ = h.Ctx;

        var cut = h.Ctx.Render<WeatherHistoryCard>();

        cut.WaitForAssertion(() => h.Api.Verify(a => a.HistoryAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(),
            It.IsAny<WeatherHistoryResolution>(), Bergen, It.IsAny<CancellationToken>()), Times.Once));
    }

    [Fact]
    public async Task With_no_point_that_has_history_the_card_says_so_and_asks_nothing()
    {
        var h = NewContext(new WeatherPointOptions { Points = [new WeatherPointOption { WeatherPointId = Tromso, Name = "Tromsø" }] }, Response());
        await using var _ = h.Ctx;

        var cut = h.Ctx.Render<WeatherHistoryCard>();

        cut.WaitForAssertion(() => Assert.Contains("No weather point has history yet.", cut.Markup));
        h.Api.Verify(a => a.HistoryAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<WeatherHistoryResolution>(),
            It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void All_time_runs_from_the_points_first_stored_day_and_custom_fills_an_empty_end()
    {
        var earliest = new DateOnly(2020, 1, 1);

        Assert.Equal((earliest, Today), WeatherHistoryCard.RequestWindow(new NetWorthRange(NetWorthRangePreset.All), Today, earliest));
        Assert.Equal((Today.AddMonths(-6), Today), WeatherHistoryCard.RequestWindow(new NetWorthRange(NetWorthRangePreset.SixMonths), Today, earliest));
        Assert.Equal((earliest, new DateOnly(2025, 1, 1)),
            WeatherHistoryCard.RequestWindow(new NetWorthRange(NetWorthRangePreset.Custom, null, new DateOnly(2025, 1, 1)), Today, earliest));
    }

    // ── Failure, retry and apply ────────────────────────────────────────────────────────────────

    private static void HistoryAnswers(Harness h, ApiResult<WeatherHistoryResponse> result) =>
        h.Api.Setup(a => a.HistoryAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<WeatherHistoryResolution>(),
                It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private static ApiResult<WeatherHistoryResponse> Down() =>
        ApiResult<WeatherHistoryResponse>.Failure(new HttpRequestException("down"));

    private static OdsHistoryChartSettings Settings(Guid point, OdsChartView view = OdsChartView.Chart,
        OdsChartInterval interval = OdsChartInterval.Weekly) =>
        new(new NetWorthRange(NetWorthRangePreset.TwelveMonths), default, null, interval, point.ToString(), view);

    private static Task ApplyAsync(IRenderedComponent<WeatherHistoryCard> cut, OdsHistoryChartSettings settings) =>
        cut.InvokeAsync(() => cut.FindComponent<OdsHistoryChartCard>().Instance.OnSettingsChange.InvokeAsync(settings));

    private static void VerifyHistory(Harness h, Guid point, Times times) =>
        h.Api.Verify(a => a.HistoryAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<WeatherHistoryResolution>(),
            point, It.IsAny<CancellationToken>()), times);

    [Fact]
    public async Task A_failed_first_read_shows_the_error_card_and_retry_draws_the_chart()
    {
        var h = NewContext(Options(), Response(Period(Today, 1m)), preferred: Oslo);
        HistoryAnswers(h, Down());
        await using var _ = h.Ctx;

        var cut = h.Ctx.Render<WeatherHistoryCard>();

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t load the weather history.", cut.Find("[role=alert]").TextContent));
        HistoryAnswers(h, ApiResult<WeatherHistoryResponse>.Success(Response(Period(Today, 1m)), HttpStatusCode.OK));
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".odc-sc-leg")));
        Assert.Empty(cut.FindAll("[role=alert]"));
        VerifyHistory(h, Oslo, Times.Exactly(2));
    }

    [Fact]
    public async Task A_failed_options_read_shows_the_error_card_and_asks_for_no_history()
    {
        var h = NewContext(Options(), Response(Period(Today, 1m)));
        var cache = new Mock<IWeatherPointOptionsCache>();
        cache.Setup(c => c.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPointOptions>.Failure(new HttpRequestException("down")));
        h.Ctx.Services.AddSingleton(cache.Object);
        await using var _ = h.Ctx;

        var cut = h.Ctx.Render<WeatherHistoryCard>();

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t load the weather history.", cut.Find("[role=alert]").TextContent));
        h.Api.Verify(a => a.HistoryAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<WeatherHistoryResolution>(),
            It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Applying_another_point_asks_again_while_a_view_change_alone_only_redraws()
    {
        var h = NewContext(Options(), Response(Period(Today, 1m)), preferred: Oslo);
        await using var _ = h.Ctx;
        var cut = h.Ctx.Render<WeatherHistoryCard>();
        cut.WaitForAssertion(() => VerifyHistory(h, Oslo, Times.Once()));

        await ApplyAsync(cut, Settings(Bergen));
        cut.WaitForAssertion(() => VerifyHistory(h, Bergen, Times.Once()));

        await ApplyAsync(cut, Settings(Bergen, OdsChartView.Table));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".odc-thc-scroll table")));
        VerifyHistory(h, Bergen, Times.Once());
        VerifyHistory(h, Oslo, Times.Once());
    }

    [Fact]
    public async Task A_failed_redraw_after_apply_keeps_the_chart_and_says_so_inline()
    {
        var h = NewContext(Options(), Response(Period(Today, 1m)), preferred: Oslo);
        await using var _ = h.Ctx;
        var cut = h.Ctx.Render<WeatherHistoryCard>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".odc-sc-leg")));
        HistoryAnswers(h, Down());

        await ApplyAsync(cut, Settings(Oslo, interval: OdsChartInterval.Monthly));

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t update the chart.", cut.Find(".odc-hcc-refetch[role=alert]").TextContent));
        Assert.Single(cut.FindAll(".odc-sc-leg"));
        h.Api.Verify(a => a.HistoryAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), WeatherHistoryResolution.Month,
            Oslo, It.IsAny<CancellationToken>()), Times.Once);
    }

    private static WeatherHistoryPeriod Hour(DateTimeOffset at, decimal aqi) => new()
    {
        Start = DateOnly.FromDateTime(at.DateTime),
        End = DateOnly.FromDateTime(at.DateTime),
        At = at,
        AirQualityDays = 1,
        AirQualityHours = 1,
        Aqi = aqi,
    };

    [Fact]
    public async Task Hourly_asks_for_hours_and_charts_air_quality_at_each_local_time_keeping_other_picks_for_later()
    {
        var offset = TimeSpan.FromHours(1);
        var response = Response(
            Hour(new DateTimeOffset(2026, 11, 9, 9, 0, 0, offset), 1.4m),
            Hour(new DateTimeOffset(2026, 11, 9, 10, 0, 0, offset), 2.6m));
        response.Resolution = WeatherHistoryResolution.Hour;
        var h = NewContext(Options(), response, preferred: Oslo);
        await using var _ = h.Ctx;
        var cut = h.Ctx.Render<WeatherHistoryCard>();
        cut.WaitForAssertion(() => VerifyHistory(h, Oslo, Times.Once()));

        await ApplyAsync(cut, Settings(Oslo, OdsChartView.Both, OdsChartInterval.Hourly));

        cut.WaitForAssertion(() => h.Api.Verify(a => a.HistoryAsync(Today.AddMonths(-12), Today, WeatherHistoryResolution.Hour,
            Oslo, It.IsAny<CancellationToken>()), Times.Once));
        var aqi = WeatherHistoryMeasures.All[WeatherHistoryMeasures.Aqi].Field;
        await cut.InvokeAsync(() => cut.FindComponent<OdsTermHistoryChart>().Instance.SelectedChanged.InvokeAsync([aqi]));
        cut.WaitForAssertion(() => Assert.Contains("Air quality index", cut.Find(".odc-sc-leg").TextContent));

        // The table names each hour at its local time, newest first, under a Time column.
        var rows = cut.FindAll(".odc-thc-scroll tbody th").Select(th => th.TextContent.Trim()).ToList();
        Assert.Equal(["Mon, 9 Nov 2026, 10:00", "Mon, 9 Nov 2026, 09:00"], rows);
        Assert.Contains("Time", cut.Find(".odc-thc-scroll thead").TextContent);
        // The chart's present is the point's clock: 12:00 UTC is 13:00 at +01:00, so neither hour reads as scheduled.
        Assert.Equal(new DateTime(2026, 11, 9, 13, 0, 0), cut.Instance.ChartNow);
        Assert.DoesNotContain("Scheduled", cut.Find(".odc-lc").InnerHtml);

        var about = cut.Find("[id^='hcc-about-']").TextContent;
        Assert.StartsWith("Oslo · hourly · last 12 months.", about);
        Assert.Contains("Each hour as stored, never folded. High and low are a day’s, so they are offered at Daily and coarser; sun and moon are a value per day.", about);
        Assert.DoesNotContain("folds its days", about);
        // Oslo measures nothing (no MeasuredFrom), so there is no "a value per day" line to add.
        Assert.DoesNotContain("keeps its measured weather a value per day", about);

        // Mean temperature, with no measured hour in this answer, is still kept behind the new pick.
        var mean = WeatherHistoryMeasures.All[WeatherHistoryMeasures.MeanTempC].Field;
        Mock.Get(h.Ctx.Services.GetRequiredService<IPageStateService>()).Verify(ps => ps.QueueSave(
            "journal-dashboard-weather-history-page",
            It.Is<WeatherHistoryPageState>(k => k.Measures!.SequenceEqual(new[] { aqi, mean }) && k.Interval == OdsChartInterval.Hourly)), Times.Once);
    }

    private static WeatherHistoryResponse HourResponse(params WeatherHistoryPeriod[] periods)
    {
        var response = Response(periods);
        response.Resolution = WeatherHistoryResolution.Hour;
        return response;
    }

    private static ApiResult<WeatherHistoryResponse> Ok(WeatherHistoryResponse response) =>
        ApiResult<WeatherHistoryResponse>.Success(response, HttpStatusCode.OK);

    [Fact]
    public async Task A_pick_Hourly_does_not_offer_waits_there_and_draws_again_once_a_daily_resolution_is_back()
    {
        var h = NewContext(Options(), Response(Period(Today, 1m)), preferred: Oslo);
        await using var _ = h.Ctx;
        var cut = h.Ctx.Render<WeatherHistoryCard>();
        cut.WaitForAssertion(() => Assert.Contains("Mean temperature", cut.Find(".odc-sc-leg").TextContent));

        // No measured hour in the answer: mean temperature, the default pick, is not drawn and nothing replaces it.
        HistoryAnswers(h, Ok(HourResponse(Hour(new DateTimeOffset(2026, 11, 9, 9, 0, 0, TimeSpan.FromHours(1)), 1.4m))));
        await ApplyAsync(cut, Settings(Oslo, interval: OdsChartInterval.Hourly));
        cut.WaitForAssertion(() => Assert.Contains("Choose one or more measures", cut.Markup));
        Assert.Empty(cut.FindAll(".odc-sc-leg"));

        // Weekly again: the kept pick is drawn without being picked again.
        HistoryAnswers(h, Ok(Response(Period(Today, 1m))));
        await ApplyAsync(cut, Settings(Oslo, interval: OdsChartInterval.Weekly));
        cut.WaitForAssertion(() => Assert.Contains("Mean temperature", cut.Find(".odc-sc-leg").TextContent));
    }

    private static WeatherHistoryPeriod MeasuredHour(DateTimeOffset at, decimal temperature, decimal precipitation, decimal wind, decimal gust) => new()
    {
        Start = DateOnly.FromDateTime(at.DateTime),
        End = DateOnly.FromDateTime(at.DateTime),
        At = at,
        ObservedHours = 1,
        MeanTempC = temperature,
        PrecipitationMm = precipitation,
        MeanWindSpeedMps = wind,
        MaxWindGustMps = gust,
    };

    [Fact]
    public async Task Hourly_offers_the_measured_hours_relabelled_and_names_where_each_plotted_group_came_from()
    {
        var offset = TimeSpan.FromHours(1);
        var response = HourResponse(
            MeasuredHour(new DateTimeOffset(2026, 11, 9, 9, 0, 0, offset), 4.2m, 0.4m, 6.1m, 11.3m),
            MeasuredHour(new DateTimeOffset(2026, 11, 9, 10, 0, 0, offset), 4.6m, 0m, 5.8m, 10.9m));
        response.History!.HourlyStations =
        [
            new WeatherHourlyStationRef { Group = WeatherMeasureGroup.Temperature, Name = "Oslo - Blindern", DistanceKm = 3, SameAsDaily = true },
            new WeatherHourlyStationRef { Group = WeatherMeasureGroup.Precipitation, Name = "Oslo - Bygdøy", DistanceKm = 5, SameAsDaily = false },
            new WeatherHourlyStationRef { Group = WeatherMeasureGroup.Wind, Name = null, DistanceKm = 9, SameAsDaily = false },
        ];
        var h = NewContext(Options(), Response(Period(Today, 1m)), preferred: Oslo);
        await using var _ = h.Ctx;
        var cut = h.Ctx.Render<WeatherHistoryCard>();
        cut.WaitForAssertion(() => Assert.Contains("Mean temperature", cut.Find(".odc-sc-leg").TextContent));
        HistoryAnswers(h, Ok(response));

        await ApplyAsync(cut, Settings(Oslo, OdsChartView.Both, OdsChartInterval.Hourly));

        // The kept Mean temperature pick is the hour's own value now, under its hourly label; High and Low are a day's.
        cut.WaitForAssertion(() => Assert.Contains("Temperature", cut.Find(".odc-sc-leg").TextContent));
        Assert.DoesNotContain("Mean temperature", cut.Find(".odc-sc-leg").TextContent);
        var offered = cut.FindComponent<OdsTermHistoryChart>().Instance.Series.Select(x => (x.Key, x.Label)).ToList();
        Assert.Equal(
            [("MeanTempC", "Temperature"), ("PrecipitationMm", "Precipitation"), ("MeanWindSpeedMps", "Wind"), ("MaxWindGustMps", "Gusts")],
            offered);
        Assert.Contains("Temperature (°C)", cut.Find(".odc-thc-scroll thead").TextContent);

        var about = cut.Find("[id^='hcc-about-']").TextContent;
        Assert.Contains("Weather: measured by MET Norway (Frost) · each hour, in the point’s local time.", about);
        Assert.DoesNotContain("UTC days", about);
        // Only the plotted group's station, without any station id.
        Assert.Contains("Hourly temperature: Oslo - Blindern, 3 km away — the same station as the daily values.", about);
        Assert.DoesNotContain("Hourly precipitation", about);

        var wind = WeatherHistoryMeasures.All[WeatherHistoryMeasures.MeanWindSpeedMps].Field;
        var precipitation = WeatherHistoryMeasures.All[WeatherHistoryMeasures.PrecipitationMm].Field;
        await cut.InvokeAsync(() => cut.FindComponent<OdsTermHistoryChart>().Instance.SelectedChanged.InvokeAsync([wind, precipitation]));
        cut.WaitForAssertion(() => Assert.Contains(
            "Hourly precipitation: Oslo - Bygdøy, 5 km away — another station than the daily values.", cut.Find("[id^='hcc-about-']").TextContent));
        Assert.Contains("Hourly wind: a MET station, 9 km away — another station than the daily values.", cut.Find("[id^='hcc-about-']").TextContent);
    }

    [Fact]
    public void A_point_that_measures_days_but_has_no_hours_says_hourly_history_is_turned_on_per_point()
    {
        var response = HourResponse(Hour(new DateTimeOffset(2026, 11, 9, 9, 0, 0, TimeSpan.FromHours(1)), 1.4m));
        var aqi = WeatherHistoryMeasureVisuals.All.Single(m => m.Index == WeatherHistoryMeasures.Aqi);

        var measuring = WeatherHistoryCard.AboutLinesFor("Oslo", WeatherHistoryCard.DefaultRange, OdsChartInterval.Hourly,
            response, [aqi], measuredFrom: new DateOnly(2024, 1, 1));
        var notMeasuring = WeatherHistoryCard.AboutLinesFor("Oslo", WeatherHistoryCard.DefaultRange, OdsChartInterval.Hourly,
            response, [aqi], measuredFrom: null);

        const string Line = "Oslo keeps its measured weather a value per day: hourly history is turned on per weather point, in Weather points";
        Assert.Contains(Line, measuring);
        Assert.DoesNotContain(Line, notMeasuring);
        // Never at a daily resolution, which always has the daily values.
        Assert.DoesNotContain(Line, WeatherHistoryCard.AboutLinesFor("Oslo", WeatherHistoryCard.DefaultRange, OdsChartInterval.Daily,
            response, [aqi], measuredFrom: new DateOnly(2024, 1, 1)));
    }

    [Fact]
    public async Task Hourly_with_nothing_stored_says_so()
    {
        var h = NewContext(Options(), Response(Period(Today, 1m)), preferred: Oslo);
        await using var _ = h.Ctx;
        var cut = h.Ctx.Render<WeatherHistoryCard>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".odc-sc-leg")));
        HistoryAnswers(h, Ok(HourResponse()));

        await ApplyAsync(cut, Settings(Oslo, interval: OdsChartInterval.Hourly));

        cut.WaitForAssertion(() => Assert.Contains("Nothing is stored for Oslo in this period.", cut.Markup));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public async Task The_hour_repeated_when_clocks_go_back_is_two_rows_told_apart_by_offset()
    {
        // 25 October 2026 in Oslo: 02:00 +02:00, then 02:00 +01:00. Each is its own instant and its own row.
        var h = NewContext(Options(), HourResponse(
            Hour(new DateTimeOffset(2026, 10, 25, 2, 0, 0, TimeSpan.FromHours(2)), 1.4m),
            Hour(new DateTimeOffset(2026, 10, 25, 2, 0, 0, TimeSpan.FromHours(1)), 2.6m),
            Hour(new DateTimeOffset(2026, 10, 25, 3, 0, 0, TimeSpan.FromHours(1)), 3.1m)), preferred: Oslo);
        await using var _ = h.Ctx;
        var cut = h.Ctx.Render<WeatherHistoryCard>();
        cut.WaitForAssertion(() => VerifyHistory(h, Oslo, Times.Once()));

        await ApplyAsync(cut, Settings(Oslo, OdsChartView.Both, OdsChartInterval.Hourly));
        var aqi = WeatherHistoryMeasures.All[WeatherHistoryMeasures.Aqi].Field;
        await cut.InvokeAsync(() => cut.FindComponent<OdsTermHistoryChart>().Instance.SelectedChanged.InvokeAsync([aqi]));

        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".odc-thc-scroll tbody tr").Count));
        var rows = cut.FindAll(".odc-thc-scroll tbody th").Select(th => th.TextContent.Trim()).ToList();
        Assert.Equal(
            ["Sun, 25 Oct 2026, 03:00", "Sun, 25 Oct 2026, 02:00 (UTC+01:00)", "Sun, 25 Oct 2026, 02:00 (UTC+02:00)"],
            rows);
    }

    [Fact]
    public void An_hours_point_carries_its_local_time_and_the_resolution_maps_to_the_hour_read()
    {
        var at = new DateTimeOffset(2026, 10, 25, 2, 0, 0, TimeSpan.FromHours(2));
        var series = WeatherHistoryMeasureVisuals.BuildSeries([Hour(at, 3.2m)]);

        var point = Assert.Single(Assert.Single(series).Points);
        Assert.Equal(new DateOnly(2026, 10, 25), point.Date);
        Assert.Equal(new TimeOnly(2, 0), point.Time);
        Assert.Equal(TimeSpan.FromHours(2), point.Offset);
        Assert.Equal(WeatherHistoryResolution.Hour, WeatherHistoryCard.ResolutionFor(OdsChartInterval.Hourly));
        Assert.Equal("Time", WeatherHistoryCard.PeriodLabelFor(OdsChartInterval.Hourly));
        Assert.Equal(nameof(OdsChartInterval.Hourly), WeatherHistoryCard.IntervalOptions[0].Value);
    }

    [Fact]
    public void The_latest_day_is_the_points_own_today_when_it_is_already_tomorrow_in_utc_terms()
    {
        var utcToday = new DateOnly(2026, 12, 12);

        // East of UTC around local midnight the point's newest stored day is already the 13th.
        Assert.Equal(new DateOnly(2026, 12, 13), WeatherHistoryCard.LatestDay(utcToday, new DateOnly(2026, 12, 13)));
        // An older newest day, or none, never pulls the window back before today.
        Assert.Equal(utcToday, WeatherHistoryCard.LatestDay(utcToday, new DateOnly(2026, 11, 30)));
        Assert.Equal(utcToday, WeatherHistoryCard.LatestDay(utcToday, null));
    }

    [Fact]
    public void Only_measures_with_a_value_are_offered_each_with_its_unit_for_the_table()
    {
        var series = WeatherHistoryMeasureVisuals.BuildSeries([Period(Today, 3m, 462, precip: 12.4m), Period(Today.AddDays(7), null, 470)]);

        Assert.Equal(["MeanTempC", "PrecipitationMm", "SunriseMinutes"], series.Select(s => s.Key));
        var sunrise = series.Single(s => s.Key == "SunriseMinutes");
        Assert.Equal(2, sunrise.Points.Count);
        Assert.Equal("07:50", sunrise.Value);
        Assert.Equal("local time", sunrise.Unit);
        Assert.Equal("mm", series.Single(s => s.Key == "PrecipitationMm").Unit);
        Assert.Equal("12.4", series.Single(s => s.Key == "PrecipitationMm").TableFormat!(12.4m));
    }

    [Theory]
    [InlineData(7.7, "07:42")]
    [InlineData(24.5, "00:30 +1 d")]
    [InlineData(-0.25, "23:45 −1 d")]
    public void A_clock_time_outside_its_day_is_marked(double hours, string expected) =>
        Assert.Equal(expected, WeatherHistoryMeasureVisuals.Clock((decimal)hours));

    [Fact]
    public void Daylight_reads_hours_and_minutes() =>
        Assert.Equal("7 h 12 min", WeatherHistoryMeasureVisuals.Duration(7.2m));

    [Fact]
    public void Every_server_measure_has_one_card_measure_in_the_declared_order() =>
        Assert.Equal(
            WeatherHistoryMeasures.All.Select(r => r.Field),
            WeatherHistoryMeasureVisuals.All.Where(m => m.OwnKey is null).Select(m => m.Key));

    [Fact]
    public void Temperature_range_is_the_mean_through_a_band_from_the_low_to_the_high()
    {
        var periods = new[]
        {
            new WeatherHistoryPeriod { Start = Today.AddDays(-7), End = Today, ObservedDays = 7, MeanTempC = 2.1m, MinTempC = -3.4m, MaxTempC = 6.8m },
        };

        var range = Assert.Single(WeatherHistoryMeasureVisuals.BuildSeries(periods), s => s.Key == WeatherHistoryMeasureVisuals.TemperatureRangeKey);

        Assert.Equal("Temperature range", range.Label);
        var point = Assert.Single(range.Points);
        Assert.Equal((2.1m, -3.4m, 6.8m), (point.Value!.Value, point.Low!.Value, point.High!.Value));
        Assert.Equal(WeatherHistoryMeasureVisuals.Celsius.Key, range.Group);
    }

    [Fact]
    public void Temperature_range_is_not_offered_without_a_low_and_a_high()
    {
        // Hourly sends a mean and no high or low: a band of nothing would only repeat the mean.
        var periods = new[] { new WeatherHistoryPeriod { Start = Today, End = Today, ObservedHours = 1, MeanTempC = 2.1m } };

        var series = WeatherHistoryMeasureVisuals.BuildSeries(periods, hourly: true);

        Assert.DoesNotContain(series, s => s.Key == WeatherHistoryMeasureVisuals.TemperatureRangeKey);
        Assert.Contains(series, s => s.Key == WeatherHistoryMeasures.All[WeatherHistoryMeasures.MeanTempC].Field);
    }

    [Fact]
    public void Temperature_range_is_not_one_more_measure_no_station_measures()
    {
        var response = Response(Period(Today.AddDays(-7), 2.1m));
        response.History!.Stations = [new WeatherStationRef { Group = WeatherMeasureGroup.Temperature, Name = null }];

        var about = WeatherHistoryCard.AboutLinesFor("Oslo", WeatherHistoryCard.DefaultRange, OdsChartInterval.Weekly, response, []);

        // Mean temperature, High and Low: three server measures, not four with the range composed from them.
        Assert.Contains("3 weather measures aren’t offered: no station near Oslo measures them", about);
    }

    [Fact]
    public void Temperature_range_is_not_offered_with_only_a_low_or_only_a_high()
    {
        var periods = new[]
        {
            new WeatherHistoryPeriod { Start = Today.AddDays(-14), End = Today.AddDays(-8), ObservedDays = 7, MeanTempC = 2.1m, MinTempC = -3.4m },
            new WeatherHistoryPeriod { Start = Today.AddDays(-7), End = Today, ObservedDays = 7, MeanTempC = 2.4m, MaxTempC = 6.8m },
        };

        Assert.DoesNotContain(WeatherHistoryMeasureVisuals.BuildSeries(periods), s => s.Key == WeatherHistoryMeasureVisuals.TemperatureRangeKey);
    }

    [Fact]
    public void A_first_visit_still_shows_mean_temperature_not_the_range() =>
        Assert.Equal([WeatherHistoryMeasures.All[WeatherHistoryMeasures.MeanTempC].Field], WeatherHistoryCard.DefaultMeasures);

    [Fact]
    public void A_composed_measure_key_never_names_a_server_field() =>
        Assert.All(WeatherHistoryMeasureVisuals.All.Where(m => m.OwnKey is not null),
            m => Assert.DoesNotContain(m.Key, WeatherHistoryMeasures.All.Select(r => r.Field)));
}
