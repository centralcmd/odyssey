using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Weather;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// <c>GET /api/weather/history</c>'s service on the EF InMemory provider (issue #710 §12): resolution, statuses,
/// the four stores folded by their rules and their site ownership, the unbounded range, and the picker's new bounds.
/// The relational side — the query count, cancellation, the calendar's ends on MariaDB and the perf budgets — is in
/// <c>Odyssey.IntegrationTests</c>.
/// </summary>
public class WeatherHistoryReadTests
{
    private const string UserId = "history-reader";
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime Fetched = new(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc);

    // ── Observed ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Measured_days_fold_into_one_period_per_month_with_a_measured_day()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        Seed(h, Measured(point.Id, new DateOnly(2025, 3, 2), mean: 1.0m, max: 5m, min: -3m, rain: 2.5m, wind: 3m, gust: 9m),
            Measured(point.Id, new DateOnly(2025, 3, 3), mean: 1.5m, max: 7.5m, min: -1m, rain: 0.2m, wind: 4m, gust: 12.4m),
            Measured(point.Id, new DateOnly(2025, 5, 9), mean: 9m),
            Measured(point.Id, new DateOnly(2026, 11, 30), mean: -2m));

        var read = await History(h, point.Id, new DateOnly(2025, 1, 1), new DateOnly(2026, 12, 12), WeatherHistoryResolution.Month);

        Assert.Equal(WeatherStatus.Ok, read.Status);
        Assert.Equal(WeatherResolvedFrom.Explicit, read.ResolvedFrom);
        Assert.Equal(WeatherHistoryBasis.Forecast, read.AirQualityBasis);
        Assert.Equal([new DateOnly(2025, 3, 1), new DateOnly(2025, 5, 1), new DateOnly(2026, 11, 1)], read.Periods.Select(p => p.Start));
        Assert.Equal([new DateOnly(2025, 3, 31), new DateOnly(2025, 5, 31), new DateOnly(2026, 11, 30)], read.Periods.Select(p => p.End));
        var march = read.Periods[0];
        Assert.Equal((1.3m, 7.5m, -3m, 2.7m, 3.5m, 12.4m), (march.MeanTempC, march.MaxTempC, march.MinTempC, march.PrecipitationMm, march.MeanWindSpeedMps, march.MaxWindGustMps));
        Assert.Equal(2, march.ObservedDays);
        Assert.False(march.Partial);
        Assert.Null(read.Periods[1].MeanWindSpeedMps);
        Assert.Null(read.Periods[1].MaxWindGustMps);
        Assert.Equal(9m, read.Periods[1].MeanTempC);
        Assert.NotNull(read.History);
    }

    [Fact]
    public async Task A_forecast_only_day_row_is_never_folded()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        Seed(h, new WeatherDay
        {
            WeatherPointId = point.Id,
            LocalDate = new DateOnly(2026, 6, 1),
            ForecastMinTempC = 4,
            ForecastCoverageHours = 24,
            UpdatedAtUtc = Fetched,
        });

        var read = await History(h, point.Id, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 1), WeatherHistoryResolution.Month);

        Assert.Equal(WeatherStatus.NoData, read.Status);
        Assert.Empty(read.Periods);
        Assert.NotNull(read.History);
    }

    [Fact]
    public async Task Day_resolution_returns_each_measured_day_unchanged()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        Seed(h, Measured(point.Id, new DateOnly(2026, 3, 2), mean: 1.2m, max: 5.4m, min: -3.1m, rain: 2.5m, wind: 3.3m, gust: 9.9m));

        var read = await History(h, point.Id, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), WeatherHistoryResolution.Day);

        var day = Assert.Single(read.Periods);
        Assert.Equal((new DateOnly(2026, 3, 2), new DateOnly(2026, 3, 2), false), (day.Start, day.End, day.Partial));
        Assert.Equal((1.2m, 5.4m, -3.1m, 2.5m, 3.3m, 9.9m), (day.MeanTempC, day.MaxTempC, day.MinTempC, day.PrecipitationMm, day.MeanWindSpeedMps, day.MaxWindGustMps));
    }

    [Fact]
    public async Task A_range_far_beyond_the_daily_cap_succeeds()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        Seed(h, Measured(point.Id, new DateOnly(2016, 1, 5), mean: 1m), Measured(point.Id, new DateOnly(2026, 1, 5), mean: 2m));

        var read = await History(h, point.Id, new DateOnly(2016, 1, 1), new DateOnly(2026, 12, 12), WeatherHistoryResolution.Month);

        Assert.Equal(2, read.Periods.Count);
    }

    [Fact]
    public async Task The_current_month_of_a_range_ending_today_is_not_partial()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        Seed(h, Measured(point.Id, new DateOnly(2026, 12, 3), mean: 1m));

        var read = await History(h, point.Id, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 12), WeatherHistoryResolution.Month);

        Assert.False(Assert.Single(read.Periods).Partial);
    }

    // ── Sun and moon ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Sun_and_moon_minutes_equal_what_the_astronomy_read_shows_across_a_dst_change()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        // Oslo leaves summer time on Sunday 25 Oct 2026: 06:10Z is 08:10 on the 24th and 07:12Z is 08:12 on the 25th.
        Seed(h,
            Astronomy(point.Id, new DateOnly(2026, 10, 24), rise: At(10, 24, 6, 10), set: At(10, 24, 15, 50), noon: At(10, 24, 11, 0), moonrise: At(10, 24, 14, 3), moonset: At(10, 24, 23, 59), phase: 120m),
            Astronomy(point.Id, new DateOnly(2026, 10, 25), rise: At(10, 25, 7, 12), set: At(10, 25, 15, 47), noon: At(10, 25, 11, 0), moonrise: At(10, 25, 14, 30), moonset: null, phase: 133.3m));

        var read = await History(h, point.Id, new DateOnly(2026, 10, 24), new DateOnly(2026, 10, 25), WeatherHistoryResolution.Day);
        var astronomy = await h.FeedRead().AstronomyAsync(
            new WeatherAstronomyQuery { WeatherPointId = point.Id, From = new DateOnly(2026, 10, 24), To = new DateOnly(2026, 10, 25) },
            UserId, CancellationToken.None);

        Assert.Equal(2, read.Periods.Count);
        foreach (var (period, day) in read.Periods.Zip(astronomy.Days))
        {
            var midnight = day.Date.ToDateTime(TimeOnly.MinValue);
            Assert.Equal(Minutes(day.Sun!.Sunrise, midnight), period.SunriseMinutes);
            Assert.Equal(Minutes(day.Sun.Sunset, midnight), period.SunsetMinutes);
            Assert.Equal(Minutes(day.Sun.SolarNoon, midnight), period.SolarNoonMinutes);
            Assert.Equal(day.Sun.DayLengthMinutes, period.DaylightMinutes);
            Assert.Equal(Minutes(day.Moon!.Moonrise, midnight), period.MoonriseMinutes);
            Assert.Equal(Minutes(day.Moon.Moonset, midnight), period.MoonsetMinutes);
            Assert.Equal(day.Moon.IlluminationPct, period.MoonIlluminationPct);
            Assert.Equal((1, 1), (period.SunDays, period.MoonDays));
        }

        Assert.Equal(490, read.Periods[0].SunriseMinutes);
        Assert.Equal(492, read.Periods[1].SunriseMinutes);
        Assert.Null(read.Periods[1].MoonsetMinutes);
    }

    [Fact]
    public async Task Polar_days_and_a_sunset_after_midnight_keep_their_unwrapped_minutes()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync("Tromsø", latitude: 69.649m, longitude: 18.956m);
        Seed(h,
            // Polar night: no sunrise or sunset, the sun below the horizon at noon.
            Astronomy(point.Id, new DateOnly(2026, 12, 5), rise: null, set: null, noon: At(12, 5, 10, 45), noonElevation: -3.2m, midnightElevation: -46m),
            // Polar day: the sun above the horizon at midnight.
            Astronomy(point.Id, new DateOnly(2026, 6, 15), rise: null, set: null, noon: At(6, 15, 10, 45), noonElevation: 44m, midnightElevation: 2.6m),
            // Sunset after 24:00 local (22:30Z is 00:30 the next day in summer).
            Astronomy(point.Id, new DateOnly(2026, 7, 27), rise: At(7, 27, 0, 50), set: At(7, 27, 22, 30), noon: At(7, 27, 10, 45)),
            Astronomy(point.Id, new DateOnly(2026, 7, 28), rise: At(7, 28, 0, 55), set: At(7, 28, 22, 10), noon: At(7, 28, 10, 45)));

        var days = await History(h, point.Id, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 12), WeatherHistoryResolution.Day);
        var week = await History(h, point.Id, new DateOnly(2026, 7, 27), new DateOnly(2026, 7, 28), WeatherHistoryResolution.Week);

        var polarDay = days.Periods.Single(p => p.Start == new DateOnly(2026, 6, 15));
        var polarNight = days.Periods.Single(p => p.Start == new DateOnly(2026, 12, 5));
        Assert.Equal(1440, polarDay.DaylightMinutes);
        Assert.Null(polarDay.SunriseMinutes);
        Assert.Equal(0, polarNight.DaylightMinutes);
        Assert.Null(polarNight.SunriseMinutes);
        Assert.Null(polarNight.SunsetMinutes);
        Assert.Equal(1470, days.Periods.Single(p => p.Start == new DateOnly(2026, 7, 27)).SunsetMinutes);
        Assert.Equal(1460, Assert.Single(week.Periods).SunsetMinutes); // (1470 + 1450) / 2, never wrapped
    }

    [Theory]
    [InlineData(WeatherHistoryResolution.Day)]
    [InlineData(WeatherHistoryResolution.Week)]
    [InlineData(WeatherHistoryResolution.Month)]
    [InlineData(WeatherHistoryResolution.Year)]
    public async Task Astronomy_on_the_first_days_of_the_calendar_reads_through_the_clamped_day_bounds(WeatherHistoryResolution resolution)
    {
        using var h = new WeatherTestHarness(Now);
        // +14:00: local midnight of 0001-01-01 lies before DateTime.MinValue in UTC, so the day's start is clamped.
        var point = await h.EnableAsync("Kiritimati", zone: "Pacific/Kiritimati");
        Seed(h,
            Astronomy(point.Id, new DateOnly(1, 1, 1), rise: new DateTime(1, 1, 1, 6, 0, 0, DateTimeKind.Utc), set: new DateTime(1, 1, 1, 18, 0, 0, DateTimeKind.Utc),
                noon: new DateTime(1, 1, 1, 12, 0, 0, DateTimeKind.Utc), moonrise: new DateTime(1, 1, 1, 9, 0, 0, DateTimeKind.Utc), phase: 180m),
            // Polar day: the day length comes from the day's bounds, not from a sunrise and sunset.
            Astronomy(point.Id, new DateOnly(1, 1, 2), rise: null, set: null, noon: new DateTime(1, 1, 2, 12, 0, 0, DateTimeKind.Utc), noonElevation: 40m, midnightElevation: 3m));

        var read = await History(h, point.Id, DateOnly.MinValue, DateOnly.MaxValue, resolution);

        Assert.Equal(WeatherStatus.Ok, read.Status);
        Assert.Equal(DateOnly.MinValue, read.Periods[0].Start);
        Assert.Equal(2, read.Periods.Sum(p => p.SunDays));
        if (resolution == WeatherHistoryResolution.Day)
        {
            Assert.Equal(2, read.Periods.Count);
            Assert.Equal(1440, read.Periods[1].DaylightMinutes);
            Assert.Equal(100m, read.Periods[0].MoonIlluminationPct);
            Assert.NotNull(read.Periods[0].SunriseMinutes);
        }
    }

    [Theory]
    [InlineData("Pacific/Kiritimati")] // +14:00
    [InlineData("Pacific/Pago_Pago")] // −11:00
    [InlineData("Europe/Oslo")]
    public void The_clock_clamps_at_both_ends_of_the_calendar(string zone)
    {
        var clock = new WeatherHistoryReadService.Clock([new WeatherPointSite
        {
            WeatherPointId = Guid.NewGuid(),
            SiteVersion = 1,
            Latitude = 0m,
            Longitude = 0m,
            TimeZoneId = zone,
            AppliedAt = Now.UtcDateTime,
        }]);
        var min = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        var max = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);

        var (firstStart, firstEnd) = clock.DayBoundsUtc(DateOnly.MinValue);
        var (lastStart, lastEnd) = clock.DayBoundsUtc(DateOnly.MaxValue);

        Assert.True(firstStart >= min && firstStart < firstEnd);
        Assert.True(lastStart < lastEnd);
        Assert.Equal(max, lastEnd);
        Assert.InRange(clock.LocalDate(min, 1), DateOnly.MinValue, new DateOnly(1, 1, 2));
        Assert.InRange(clock.LocalDate(max, 1), new DateOnly(9999, 12, 30), DateOnly.MaxValue);
        Assert.NotNull(clock.LocalMinutes(min, DateOnly.MinValue));
        Assert.NotNull(clock.LocalMinutes(max, DateOnly.MaxValue));
        Assert.Null(clock.LocalMinutes(null, DateOnly.MaxValue));
    }

    [Fact]
    public async Task Moon_times_are_day_only_while_illumination_and_sun_times_average_at_coarser_resolutions()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        Seed(h,
            Astronomy(point.Id, new DateOnly(2026, 3, 16), rise: At(3, 16, 5, 0), set: At(3, 16, 17, 0), noon: At(3, 16, 11, 0), moonrise: At(3, 16, 8, 0), moonset: At(3, 16, 20, 0), phase: 90m),
            Astronomy(point.Id, new DateOnly(2026, 3, 17), rise: At(3, 17, 4, 58), set: At(3, 17, 17, 2), noon: At(3, 17, 11, 0), moonrise: At(3, 17, 8, 50), moonset: At(3, 17, 21, 0), phase: 270m));

        foreach (var resolution in new[] { WeatherHistoryResolution.Week, WeatherHistoryResolution.Month, WeatherHistoryResolution.Year })
        {
            var period = Assert.Single((await History(h, point.Id, new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 17), resolution)).Periods);
            Assert.Null(period.MoonriseMinutes);
            Assert.Null(period.MoonsetMinutes);
            Assert.Equal(50m, period.MoonIlluminationPct);
            Assert.Equal(359, period.SunriseMinutes); // 06:00 and 05:58 local
        }
    }

    [Fact]
    public async Task Forward_astronomy_rows_are_not_history()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        Seed(h,
            Astronomy(point.Id, new DateOnly(2026, 12, 12), rise: At(12, 12, 8, 10), set: At(12, 12, 14, 12), noon: At(12, 12, 11, 0)),
            Astronomy(point.Id, new DateOnly(2026, 12, 13), rise: At(12, 13, 8, 11), set: At(12, 13, 14, 12), noon: At(12, 13, 11, 0)));

        var read = await History(h, point.Id, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), WeatherHistoryResolution.Day);

        Assert.Equal([new DateOnly(2026, 12, 12)], read.Periods.Select(p => p.Start));
    }

    // ── Air quality ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_air_quality_day_is_its_highest_index_and_mean_concentration_by_point_local_date()
    {
        using var h = new WeatherTestHarness(new DateTimeOffset(2026, 7, 2, 12, 0, 0, TimeSpan.Zero));
        var point = await h.EnableAsync();
        Seed(h,
            Step(point.Id, 1, new DateTime(2026, 7, 1, 8, 0, 0), aqi: 1.2m, no2: 10m),
            Step(point.Id, 1, new DateTime(2026, 7, 1, 9, 0, 0), aqi: 2.4m, no2: 21m),
            // 22:30Z is 00:30 on 2 July in Oslo's summer: the next local date.
            Step(point.Id, 1, new DateTime(2026, 7, 1, 22, 30, 0), aqi: 3.0m, no2: 40m),
            // After now: a forecast of the future, never history.
            Step(point.Id, 1, new DateTime(2026, 7, 2, 13, 0, 0), aqi: 4.5m, no2: 90m));

        var days = await History(h, point.Id, new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 2), WeatherHistoryResolution.Day);
        var month = await History(h, point.Id, new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 2), WeatherHistoryResolution.Month);

        Assert.Equal(2, days.Periods.Count);
        Assert.Equal((2.4m, 15.5m, 2, 1), (days.Periods[0].Aqi, days.Periods[0].No2UgM3, days.Periods[0].AirQualityHours, days.Periods[0].AirQualityDays));
        Assert.Equal((3.0m, 40m, 1), (days.Periods[1].Aqi, days.Periods[1].No2UgM3, days.Periods[1].AirQualityHours));
        var m = Assert.Single(month.Periods);
        Assert.Equal(2.7m, m.Aqi); // the mean of the daily highs 2.4 and 3.0
        Assert.Equal((2, 3), (m.AirQualityDays, m.AirQualityHours));
        Assert.Null(m.MeanTempC);
        Assert.Equal(0, m.ObservedDays);
    }

    [Fact]
    public async Task A_site_move_mid_day_makes_one_air_quality_day_from_the_owning_site_of_each_hour()
    {
        using var h = new WeatherTestHarness(new DateTimeOffset(2026, 7, 3, 12, 0, 0, TimeSpan.Zero));
        var point = await h.EnableAsync();
        var moved = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc); // 14:00 in Oslo
        await MoveAsync(h, point.Id, moved);
        var site1 = await h.Context.WeatherPointSites.SingleAsync(s => s.WeatherPointId == point.Id && s.SiteVersion == 1);
        site1.AppliedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await h.Context.SaveChangesAsync();
        h.Context.ChangeTracker.Clear();
        var steps = new List<WeatherAirQualityStep>();
        for (var hour = 0; hour < 24; hour++)
        {
            var at = new DateTime(2026, 6, 30, 22, 0, 0).AddHours(hour); // 00:00–23:00 local on 1 July
            steps.Add(Step(point.Id, 1, at, aqi: 1m, no2: 10m));
            steps.Add(Step(point.Id, 2, at, aqi: 3m, no2: 30m));
        }

        Seed(h, [.. steps]);

        var read = await History(h, point.Id, new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 1), WeatherHistoryResolution.Month);

        var period = Assert.Single(read.Periods);
        Assert.Equal((1, 24), (period.AirQualityDays, period.AirQualityHours));
        Assert.Equal(3m, period.Aqi);
        Assert.Equal(18.3m, period.No2UgM3); // 14 hours at 10 from site 1 before 14:00, 10 at 30 from site 2 after it
    }

    [Fact]
    public async Task Rows_of_a_superseded_site_are_not_folded()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        await MoveAsync(h, point.Id, new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        Seed(h,
            // 10 June belongs to site 2: a sun half from site 1 and an hour from site 1 are hidden.
            Astronomy(point.Id, new DateOnly(2026, 6, 10), rise: At(6, 10, 2, 0), set: At(6, 10, 20, 0), noon: At(6, 10, 11, 0), sunSite: 1, moonSite: 1),
            Step(point.Id, 1, new DateTime(2026, 6, 10, 10, 0, 0), aqi: 2m, no2: 10m));

        var read = await History(h, point.Id, new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30), WeatherHistoryResolution.Month);

        Assert.Equal(WeatherStatus.NoData, read.Status);
        Assert.Empty(read.Periods);
    }

    // ── Hour ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Hour_returns_each_stored_air_quality_hour_stamped_with_its_local_start_and_nothing_else()
    {
        using var h = new WeatherTestHarness(new DateTimeOffset(2026, 7, 2, 12, 0, 0, TimeSpan.Zero));
        var point = await h.EnableAsync();
        Seed(h,
            Measured(point.Id, new DateOnly(2026, 7, 1), mean: 18m),
            Astronomy(point.Id, new DateOnly(2026, 7, 1), rise: At(7, 1, 2, 0), set: At(7, 1, 20, 0), noon: At(7, 1, 11, 0)),
            // 21:30Z on 30 June is 23:30 on 30 June in Oslo's summer: outside the range.
            Step(point.Id, 1, new DateTime(2026, 6, 30, 21, 30, 0), aqi: 9m, no2: 99m),
            Step(point.Id, 1, new DateTime(2026, 7, 1, 8, 0, 0), aqi: 1.235m, no2: 10.25m),
            Step(point.Id, 1, new DateTime(2026, 7, 1, 9, 0, 0), aqi: null, no2: 21m),
            // After now: a forecast of the future, never history.
            Step(point.Id, 1, new DateTime(2026, 7, 2, 13, 0, 0), aqi: 4.5m, no2: 90m));

        var read = await History(h, point.Id, new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 2), WeatherHistoryResolution.Hour);

        Assert.Equal(WeatherStatus.Ok, read.Status);
        Assert.Equal(WeatherHistoryResolution.Hour, read.Resolution);
        Assert.Equal(
            [new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.FromHours(2)), new DateTimeOffset(2026, 7, 1, 11, 0, 0, TimeSpan.FromHours(2))],
            read.Periods.Select(p => p.At!.Value));
        var first = read.Periods[0];
        Assert.Equal((new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 1), false), (first.Start, first.End, first.Partial));
        Assert.Equal((1.24m, 10.3m), (first.Aqi, first.No2UgM3)); // rounded once, away from zero
        Assert.Equal((1, 1, 0, 0, 0), (first.AirQualityHours, first.AirQualityDays, first.ObservedDays, first.SunDays, first.MoonDays));
        Assert.Null(first.MeanTempC);
        Assert.Null(first.SunriseMinutes);
        Assert.Null(read.Periods[1].Aqi); // a missing value stays null, never 0
        Assert.NotNull(read.History);
    }

    [Fact]
    public async Task Hour_maps_every_air_quality_measure_to_its_own_field_and_includes_the_hour_that_is_now()
    {
        // 12:00Z on 2 July is now: that hour is stored history; 13:00Z is not. 22:00Z on 2 July is 00:00 on 3 July, past the range.
        using var h = new WeatherTestHarness(new DateTimeOffset(2026, 7, 2, 12, 0, 0, TimeSpan.Zero));
        var point = await h.EnableAsync();
        var distinct = Step(point.Id, 1, new DateTime(2026, 7, 2, 12, 0, 0), aqi: 1.1m, no2: 6.6m);
        distinct.AqiNo2 = 2.2m;
        distinct.AqiPm10 = 3.3m;
        distinct.AqiPm25 = 4.4m;
        distinct.AqiO3 = 5.5m;
        distinct.Pm10 = 7.7m;
        distinct.Pm25 = 8.8m;
        distinct.O3 = 9.9m;
        Seed(h,
            distinct,
            Step(point.Id, 1, new DateTime(2026, 7, 2, 13, 0, 0), aqi: 2m, no2: 2m),
            Step(point.Id, 1, new DateTime(2026, 7, 2, 22, 0, 0), aqi: 3m, no2: 3m));

        var read = await History(h, point.Id, new DateOnly(2026, 7, 2), new DateOnly(2026, 7, 2), WeatherHistoryResolution.Hour);

        var only = Assert.Single(read.Periods);
        Assert.Equal(new DateTimeOffset(2026, 7, 2, 14, 0, 0, TimeSpan.FromHours(2)), only.At);
        Assert.Equal(
            [1.1m, 2.2m, 3.3m, 4.4m, 5.5m, 6.6m, 7.7m, 8.8m, 9.9m],
            [only.Aqi!.Value, only.AqiNo2!.Value, only.AqiPm10!.Value, only.AqiPm25!.Value, only.AqiO3!.Value,
                only.No2UgM3!.Value, only.Pm10UgM3!.Value, only.Pm25UgM3!.Value, only.O3UgM3!.Value]);
    }

    [Fact]
    public async Task Hour_keeps_the_two_hours_of_a_daylight_saving_fall_back_apart_by_their_offset()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        Seed(h,
            // Oslo falls back at 01:00Z on 25 October 2026: 00:00Z and 01:00Z both read 02:00 local.
            Step(point.Id, 1, new DateTime(2026, 10, 25, 0, 0, 0), aqi: 1m, no2: 10m),
            Step(point.Id, 1, new DateTime(2026, 10, 25, 1, 0, 0), aqi: 2m, no2: 20m));

        var read = await History(h, point.Id, new DateOnly(2026, 10, 25), new DateOnly(2026, 10, 25), WeatherHistoryResolution.Hour);

        Assert.Equal(
            [new DateTimeOffset(2026, 10, 25, 2, 0, 0, TimeSpan.FromHours(2)), new DateTimeOffset(2026, 10, 25, 2, 0, 0, TimeSpan.FromHours(1))],
            read.Periods.Select(p => p.At!.Value));
        Assert.Equal([1m, 2m], read.Periods.Select(p => p.Aqi!.Value));
    }

    [Fact]
    public async Task Hour_takes_each_hour_from_the_site_that_owns_it_and_measured_days_alone_are_no_data()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        await MoveAsync(h, point.Id, new DateTime(2026, 6, 10, 12, 0, 0, DateTimeKind.Utc));
        Seed(h,
            Step(point.Id, 1, new DateTime(2026, 6, 10, 11, 0, 0), aqi: 1m, no2: 10m),
            Step(point.Id, 2, new DateTime(2026, 6, 10, 11, 0, 0), aqi: 5m, no2: 50m),
            Step(point.Id, 1, new DateTime(2026, 6, 10, 13, 0, 0), aqi: 1m, no2: 10m),
            Step(point.Id, 2, new DateTime(2026, 6, 10, 13, 0, 0), aqi: 3m, no2: 30m),
            Measured(point.Id, new DateOnly(2026, 6, 20), mean: 15m));

        var read = await History(h, point.Id, new DateOnly(2026, 6, 10), new DateOnly(2026, 6, 10), WeatherHistoryResolution.Hour);
        var measuredOnly = await History(h, point.Id, new DateOnly(2026, 6, 20), new DateOnly(2026, 6, 20), WeatherHistoryResolution.Hour);

        Assert.Equal([1m, 3m], read.Periods.Select(p => p.Aqi!.Value));
        Assert.Equal(WeatherStatus.NoData, measuredOnly.Status);
        Assert.Empty(measuredOnly.Periods);
    }

    // ── All stores, any range ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_whole_calendar_returns_the_same_periods_as_the_stored_range_at_every_resolution()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        Seed(h,
            Measured(point.Id, new DateOnly(2006, 2, 3), mean: 1m),
            Measured(point.Id, new DateOnly(2026, 11, 30), mean: 2m),
            Astronomy(point.Id, new DateOnly(2016, 5, 5), rise: At(5, 5, 3, 0, 2016), set: At(5, 5, 19, 0, 2016), noon: At(5, 5, 11, 0, 2016)),
            Step(point.Id, 1, new DateTime(2026, 12, 11, 9, 0, 0), aqi: 1.5m, no2: 12m));

        foreach (var resolution in Enum.GetValues<WeatherHistoryResolution>())
        {
            var all = await History(h, point.Id, DateOnly.MinValue, DateOnly.MaxValue, resolution);
            var stored = await History(h, point.Id, new DateOnly(2006, 2, 3), new DateOnly(2026, 12, 12), resolution);

            // Year folds 2026's measured day and hour into one period; Hour holds only the stored air-quality hour.
            Assert.Equal(resolution switch { WeatherHistoryResolution.Year => 3, WeatherHistoryResolution.Hour => 1, _ => 4 }, all.Periods.Count);
            Assert.Equal(
                JsonSerializer.Serialize(stored.Periods.Select(p => p with { Partial = false })),
                JsonSerializer.Serialize(all.Periods));
        }
    }

    [Fact]
    public async Task A_point_with_only_feed_rows_reports_them_and_no_measured_values()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        Seed(h, Step(point.Id, 1, new DateTime(2026, 12, 11, 9, 0, 0), aqi: 1.5m, no2: 12m));

        var read = await History(h, point.Id, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 12), WeatherHistoryResolution.Week);

        Assert.Equal(WeatherStatus.Ok, read.Status);
        var period = Assert.Single(read.Periods);
        Assert.Equal(0, period.ObservedDays);
        Assert.Null(period.MeanTempC);
        Assert.Equal(1.5m, period.Aqi);
    }

    // ── Resolution and status ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_unknown_explicit_point_is_not_found_and_no_point_at_all_is_no_place()
    {
        using var h = new WeatherTestHarness(Now);

        await Assert.ThrowsAsync<DomainNotFoundException>(() =>
            History(h, Guid.NewGuid(), new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 2), WeatherHistoryResolution.Day));
        var none = await History(h, null, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 2), WeatherHistoryResolution.Day);

        Assert.Equal(WeatherStatus.NoPlace, none.Status);
        Assert.Null(none.Point);
        Assert.Null(none.History);
        Assert.Empty(none.Periods);
    }

    [Fact]
    public async Task Without_an_explicit_point_the_preference_then_the_household_default_answers()
    {
        using var h = new WeatherTestHarness(Now);
        var home = await h.EnableAsync("Home");
        var cabin = await h.EnableAsync("Cabin", latitude: 61m, longitude: 9m);
        h.Settings.Value = h.Settings.Value with { HouseholdDefaultPointId = home.Id };

        var household = await History(h, null, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 2), WeatherHistoryResolution.Day);
        await h.Read().SetPreferenceAsync(UserId, new UpdateWeatherPreferences { DefaultPointId = cabin.Id }, CancellationToken.None);
        var preferred = await History(h, null, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 2), WeatherHistoryResolution.Day);

        Assert.Equal((home.Id, WeatherResolvedFrom.Household), (household.Point!.WeatherPointId, household.ResolvedFrom));
        Assert.Equal((cabin.Id, WeatherResolvedFrom.Preferred), (preferred.Point!.WeatherPointId, preferred.ResolvedFrom));
    }

    [Fact]
    public async Task A_point_being_purged_reads_as_no_data_without_history()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        Seed(h, Measured(point.Id, new DateOnly(2026, 3, 2), mean: 1m));
        var row = await h.Context.WeatherPoints.SingleAsync(p => p.WeatherPointId == point.Id);
        row.PurgeStartedAt = Now.UtcDateTime;
        await h.Context.SaveChangesAsync();
        h.Context.ChangeTracker.Clear();

        var read = await History(h, point.Id, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), WeatherHistoryResolution.Day);

        Assert.Equal(WeatherStatus.NoData, read.Status);
        Assert.Empty(read.Periods);
        Assert.Null(read.History);
    }

    [Fact]
    public async Task A_forecast_off_point_with_kept_history_answers_by_explicit_id()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync(forecast: false, history: false, tracked: false);
        Seed(h, Measured(point.Id, new DateOnly(2026, 3, 2), mean: 1m));

        var read = await History(h, point.Id, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), WeatherHistoryResolution.Month);

        Assert.Equal(WeatherStatus.Ok, read.Status);
        Assert.Single(read.Periods);
    }

    [Fact]
    public async Task The_history_block_is_the_daily_reads_field_for_field()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync();
        Seed(h, Measured(point.Id, new DateOnly(2026, 3, 2), mean: 1m), Measured(point.Id, new DateOnly(2026, 9, 2), mean: 1m));

        var history = await History(h, point.Id, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), WeatherHistoryResolution.Month);
        var daily = await h.Read().DailyAsync(
            new WeatherDailyQuery { WeatherPointId = point.Id, From = new DateOnly(2026, 3, 1), To = new DateOnly(2026, 3, 31) }, UserId, CancellationToken.None);

        Assert.Equal(JsonSerializer.Serialize(daily.History), JsonSerializer.Serialize(history.History));
        Assert.Equal(new DateOnly(2026, 9, 2), history.History!.MeasuredThrough);
    }

    [Fact]
    public async Task The_read_never_calls_out_whatever_the_range()
    {
        using var h = new WeatherTestHarness(Now);
        var point = await h.EnableAsync(tracked: false);
        Seed(h, Measured(point.Id, new DateOnly(2026, 3, 2), mean: 1m));

        await History(h, point.Id, DateOnly.MinValue, DateOnly.MaxValue, WeatherHistoryResolution.Day);
        await History(h, null, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), WeatherHistoryResolution.Day);

        Assert.Equal(0, h.Forecasts.Calls);
        Assert.Empty(h.Observations.DailyCalls);
        Assert.Equal(0, h.Observations.StationCalls);
        Assert.Empty(h.FeedHttp.Requests);
    }

    [Fact]
    public async Task A_caller_that_skipped_model_validation_still_gets_a_400()
    {
        using var h = new WeatherTestHarness(Now);

        await Assert.ThrowsAsync<DomainValidationException>(() => History(h, null, new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 1), WeatherHistoryResolution.Day));
        await Assert.ThrowsAsync<DomainValidationException>(() => h.HistoryRead().HistoryAsync(
            new WeatherHistoryQuery { From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 1, 1), Resolution = (WeatherHistoryResolution)3 },
            UserId, CancellationToken.None));
    }

    // ── Picker bounds ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Options_carry_each_points_measured_and_history_bounds()
    {
        using var h = new WeatherTestHarness(Now);
        var measured = await h.EnableAsync("Measured", history: false);
        var airOnly = await h.EnableAsync("Air", latitude: 60m, longitude: 10m);
        var empty = await h.EnableAsync("Empty", latitude: 61m, longitude: 10m);
        Seed(h,
            Measured(measured.Id, new DateOnly(2020, 2, 3), mean: 1m),
            Measured(measured.Id, new DateOnly(2026, 12, 10), mean: 1m),
            Step(airOnly.Id, 1, new DateTime(2026, 12, 1, 22, 30, 0), aqi: 1m, no2: 1m), // 23:30 local, 1 Dec
            Step(airOnly.Id, 1, new DateTime(2026, 12, 11, 23, 30, 0), aqi: 1m, no2: 1m), // 00:30 local, 12 Dec
            Step(airOnly.Id, 1, new DateTime(2026, 12, 13, 9, 0, 0), aqi: 1m, no2: 1m)); // after now

        var options = (await h.Read().OptionsAsync(null, CancellationToken.None))!.Points.ToDictionary(p => p.WeatherPointId);
        var daily = await h.Read().DailyAsync(
            new WeatherDailyQuery { WeatherPointId = measured.Id, From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 1, 2) }, UserId, CancellationToken.None);

        Assert.Equal((daily.History!.MeasuredFrom, daily.History.MeasuredThrough), (options[measured.Id].MeasuredFrom, options[measured.Id].MeasuredThrough));
        Assert.Equal((new DateOnly(2020, 2, 3), new DateOnly(2026, 12, 10)), (options[measured.Id].HistoryFrom, options[measured.Id].HistoryThrough));
        Assert.Equal((null, null), (options[airOnly.Id].MeasuredFrom, options[airOnly.Id].MeasuredThrough));
        Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 12)), (options[airOnly.Id].HistoryFrom, options[airOnly.Id].HistoryThrough));
        Assert.Equal((null, null), (options[empty.Id].HistoryFrom, options[empty.Id].HistoryThrough));
    }

    [Fact]
    public async Task Options_bound_astronomy_at_each_points_own_local_today()
    {
        // 12:00Z on 12 Dec is 13:00 the 12th in Oslo and 01:00 the 13th in Auckland.
        using var h = new WeatherTestHarness(Now);
        var oslo = await h.EnableAsync("Oslo");
        var auckland = await h.EnableAsync("Auckland", zone: "Pacific/Auckland", latitude: -36.85m, longitude: 174.76m);
        var rows = new List<WeatherAstronomyDay>();
        for (var day = new DateOnly(2026, 12, 1); day <= new DateOnly(2026, 12, 22); day = day.AddDays(1))
        {
            rows.Add(Astronomy(oslo.Id, day, rise: null, set: null, noon: null));
            rows.Add(Astronomy(auckland.Id, day, rise: null, set: null, noon: null));
        }

        Seed(h, [.. rows]);

        var options = (await h.Read().OptionsAsync(null, CancellationToken.None))!.Points.ToDictionary(p => p.WeatherPointId);

        Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 12)), (options[oslo.Id].HistoryFrom, options[oslo.Id].HistoryThrough));
        Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 13)), (options[auckland.Id].HistoryFrom, options[auckland.Id].HistoryThrough));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────

    private static Task<WeatherHistoryResponse> History(
        WeatherTestHarness h, Guid? pointId, DateOnly from, DateOnly to, WeatherHistoryResolution resolution) =>
        h.HistoryRead().HistoryAsync(
            new WeatherHistoryQuery { WeatherPointId = pointId, From = from, To = to, Resolution = resolution }, UserId, CancellationToken.None);

    private static void Seed(WeatherTestHarness h, params object[] rows)
    {
        h.Context.AddRange(rows);
        h.Context.SaveChanges();
        h.Context.ChangeTracker.Clear();
    }

    /// <summary>A second site from <paramref name="appliedAt"/> on, at a nearby position in the same zone.</summary>
    private static async Task MoveAsync(WeatherTestHarness h, Guid pointId, DateTime appliedAt)
    {
        h.Context.WeatherPointSites.Add(new WeatherPointSite
        {
            WeatherPointId = pointId,
            SiteVersion = 2,
            Latitude = 59.95m,
            Longitude = 10.8m,
            TimeZoneId = "Europe/Oslo",
            AppliedAt = appliedAt,
        });
        var point = await h.Context.WeatherPoints.SingleAsync(p => p.WeatherPointId == pointId);
        point.CurrentSiteVersion = 2;
        await h.Context.SaveChangesAsync();
        h.Context.ChangeTracker.Clear();
    }

    private static WeatherDay Measured(
        Guid pointId, DateOnly date, decimal? mean, decimal? max = null, decimal? min = null, decimal? rain = null, decimal? wind = null, decimal? gust = null) => new()
        {
            WeatherPointId = pointId,
            LocalDate = date,
            ObservedMeanTempC = mean,
            ObservedMaxTempC = max,
            ObservedMinTempC = min,
            ObservedPrecipitationMm = rain,
            ObservedMeanWindSpeedMps = wind,
            ObservedMaxWindGustMps = gust,
            ObservedFetchedAtUtc = Fetched,
            ObservedSiteVersion = 1,
            UpdatedAtUtc = Fetched,
        };

    private static WeatherAstronomyDay Astronomy(
        Guid pointId, DateOnly date, DateTime? rise, DateTime? set, DateTime? noon, DateTime? moonrise = null, DateTime? moonset = null,
        decimal? phase = null, decimal? noonElevation = 30m, decimal? midnightElevation = -30m, int sunSite = 1, int moonSite = 1) => new()
        {
            WeatherPointId = pointId,
            LocalDate = date,
            SunSiteVersion = sunSite,
            SunriseUtc = rise,
            SunsetUtc = set,
            SolarNoonUtc = noon,
            SolarNoonElevationDeg = noonElevation,
            SolarMidnightElevationDeg = midnightElevation,
            SunFetchedAtUtc = Fetched,
            MoonSiteVersion = moonSite,
            MoonriseUtc = moonrise,
            MoonsetUtc = moonset,
            MoonPhaseDeg = phase,
            MoonFetchedAtUtc = Fetched,
        };

    private static WeatherAirQualityStep Step(Guid pointId, int site, DateTime timeUtc, decimal? aqi, decimal? no2) => new()
    {
        WeatherPointId = pointId,
        SiteVersion = site,
        TimeUtc = DateTime.SpecifyKind(timeUtc, DateTimeKind.Utc),
        ReferenceTimeUtc = DateTime.SpecifyKind(timeUtc, DateTimeKind.Utc).AddHours(-12),
        Aqi = aqi,
        No2 = no2,
    };

    private static DateTime At(int month, int day, int hour, int minute, int year = 2026) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    private static int? Minutes(DateTimeOffset? local, DateTime midnight) =>
        local is { } l ? (int)Math.Round((l.DateTime - midnight).TotalMinutes, MidpointRounding.AwayFromZero) : null;
}
