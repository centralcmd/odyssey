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
using Odyssey.Dtos.Journal;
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
            WeatherHistoryMeasureVisuals.All.Select(m => m.Key));
}
