using System.Reflection;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Weather;
using Xunit;
using M = Odyssey.Dtos.Weather.WeatherHistoryMeasures;

namespace Odyssey.Core.Tests;

/// <summary>
/// The history read's pure calendar and folding rules (issue #710 §8.3, §8.4; AC 16): period bounds per resolution,
/// the calendar's ends, partial edges, the measure rules and their one rounding, and state that grows with the stored
/// days, never with the requested span.
/// </summary>
public class WeatherHistoryFoldTests
{
    private static readonly DateOnly Today = new(2026, 12, 12);

    [Theory]
    [InlineData("2026-03-18", WeatherHistoryResolution.Day, "2026-03-18", "2026-03-18")]
    [InlineData("2026-03-18", WeatherHistoryResolution.Week, "2026-03-16", "2026-03-22")]
    [InlineData("2026-03-16", WeatherHistoryResolution.Week, "2026-03-16", "2026-03-22")]
    [InlineData("2026-03-22", WeatherHistoryResolution.Week, "2026-03-16", "2026-03-22")]
    [InlineData("2026-03-18", WeatherHistoryResolution.Month, "2026-03-01", "2026-03-31")]
    [InlineData("2026-03-18", WeatherHistoryResolution.Year, "2026-01-01", "2026-12-31")]
    [InlineData("2024-02-29", WeatherHistoryResolution.Month, "2024-02-01", "2024-02-29")]
    [InlineData("2026-02-10", WeatherHistoryResolution.Month, "2026-02-01", "2026-02-28")]
    [InlineData("2024-02-29", WeatherHistoryResolution.Week, "2024-02-26", "2024-03-03")]
    [InlineData("2025-12-31", WeatherHistoryResolution.Month, "2025-12-01", "2025-12-31")]
    [InlineData("2026-01-01", WeatherHistoryResolution.Year, "2026-01-01", "2026-12-31")]
    // An ISO week across a year end: Mon 29 Dec 2025 – Sun 4 Jan 2026.
    [InlineData("2025-12-29", WeatherHistoryResolution.Week, "2025-12-29", "2026-01-04")]
    [InlineData("2026-01-04", WeatherHistoryResolution.Week, "2025-12-29", "2026-01-04")]
    // The calendar's ends: no exception, bounds clamped.
    [InlineData("9999-12-31", WeatherHistoryResolution.Week, "9999-12-27", "9999-12-31")]
    [InlineData("9999-12-31", WeatherHistoryResolution.Month, "9999-12-01", "9999-12-31")]
    [InlineData("9999-12-31", WeatherHistoryResolution.Year, "9999-01-01", "9999-12-31")]
    [InlineData("9999-12-31", WeatherHistoryResolution.Day, "9999-12-31", "9999-12-31")]
    [InlineData("0001-01-01", WeatherHistoryResolution.Week, "0001-01-01", "0001-01-07")]
    [InlineData("0001-01-03", WeatherHistoryResolution.Week, "0001-01-01", "0001-01-07")]
    [InlineData("0001-01-01", WeatherHistoryResolution.Month, "0001-01-01", "0001-01-31")]
    [InlineData("0001-01-01", WeatherHistoryResolution.Year, "0001-01-01", "0001-12-31")]
    public void A_day_falls_in_its_calendar_period(string day, WeatherHistoryResolution resolution, string start, string end)
    {
        var (s, e) = WeatherHistoryPeriods.PeriodOf(DateOnly.Parse(day), resolution);

        Assert.Equal(DateOnly.Parse(start), s);
        Assert.Equal(DateOnly.Parse(end), e);
    }

    [Fact]
    public void A_week_period_starts_on_monday_and_ends_on_sunday_for_every_day_of_a_year()
    {
        for (var day = new DateOnly(2026, 1, 1); day.Year == 2026; day = day.AddDays(1))
        {
            var (start, end) = WeatherHistoryPeriods.PeriodOf(day, WeatherHistoryResolution.Week);
            Assert.Equal(DayOfWeek.Monday, start.DayOfWeek);
            Assert.Equal(DayOfWeek.Sunday, end.DayOfWeek);
            Assert.InRange(day, start, end);
        }
    }

    [Theory]
    [InlineData("0001-01-01", "9999-12-31")]
    [InlineData("0001-01-02", "9999-12-30")]
    [InlineData("0001-01-03", "9999-12-29")]
    [InlineData("2026-06-01", "2026-06-30")]
    public void The_air_quality_span_clamps_at_the_calendar_ends(string from, string to)
    {
        var (fromUtc, toUtc) = WeatherHistoryPeriods.AirQualitySpanUtc(DateOnly.Parse(from), DateOnly.Parse(to));

        Assert.Equal(DateTimeKind.Utc, fromUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, toUtc.Kind);
        Assert.True(fromUtc <= DateOnly.Parse(from).ToDateTime(TimeOnly.MinValue));
        Assert.True(toUtc == DateTime.MaxValue || toUtc > DateOnly.Parse(to).ToDateTime(TimeOnly.MinValue));
    }

    [Fact]
    public void The_air_quality_span_has_a_day_of_margin_each_side()
    {
        var (fromUtc, toUtc) = WeatherHistoryPeriods.AirQualitySpanUtc(new DateOnly(2026, 6, 10), new DateOnly(2026, 6, 12));

        Assert.Equal(new DateTime(2026, 6, 9, 0, 0, 0, DateTimeKind.Utc), fromUtc);
        Assert.Equal(new DateTime(2026, 6, 14, 0, 0, 0, DateTimeKind.Utc), toUtc);
        Assert.Equal(DateTime.MinValue, WeatherHistoryPeriods.AirQualitySpanUtc(DateOnly.MinValue, DateOnly.MinValue).FromUtc);
        Assert.Equal(DateTime.MinValue, WeatherHistoryPeriods.AirQualitySpanUtc(DateOnly.MinValue.AddDays(1), DateOnly.MinValue.AddDays(1)).FromUtc);
        Assert.Equal(DateTime.MaxValue, WeatherHistoryPeriods.AirQualitySpanUtc(DateOnly.MaxValue, DateOnly.MaxValue).ToUtc);
        Assert.Equal(DateTime.MaxValue, WeatherHistoryPeriods.AirQualitySpanUtc(DateOnly.MaxValue.AddDays(-1), DateOnly.MaxValue.AddDays(-1)).ToUtc);
        Assert.Equal(new DateTime(9999, 12, 31, 0, 0, 0), WeatherHistoryPeriods.AirQualitySpanUtc(DateOnly.MaxValue.AddDays(-2), DateOnly.MaxValue.AddDays(-2)).ToUtc);
    }

    [Fact]
    public void A_range_starting_on_a_wednesday_cuts_its_first_week_and_folds_only_the_days_inside()
    {
        var fold = new WeatherHistoryFold(WeatherHistoryResolution.Week, new DateOnly(2026, 3, 18), new DateOnly(2026, 3, 29), Today);
        foreach (var day in Days(new DateOnly(2026, 3, 18), new DateOnly(2026, 3, 29)))
        {
            fold.AddObserved(day, Observed(mean: day.Day));
        }

        var periods = fold.Result();

        Assert.Equal(2, periods.Count);
        Assert.Equal((new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 22), true, 5), (periods[0].Start, periods[0].End, periods[0].Partial, periods[0].ObservedDays));
        Assert.Equal(20m, periods[0].MeanTempC); // (18 + 19 + 20 + 21 + 22) / 5
        Assert.Equal((new DateOnly(2026, 3, 23), false, 7), (periods[1].Start, periods[1].Partial, periods[1].ObservedDays));
    }

    [Fact]
    public void A_range_ending_before_today_cuts_its_last_period_but_one_ending_today_does_not()
    {
        var cut = new WeatherHistoryFold(WeatherHistoryResolution.Month, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 20), Today);
        cut.AddObserved(new DateOnly(2026, 11, 3), Observed(mean: 1));
        var running = new WeatherHistoryFold(WeatherHistoryResolution.Month, new DateOnly(2026, 12, 1), Today, Today);
        running.AddObserved(new DateOnly(2026, 12, 3), Observed(mean: 1));
        var day = new WeatherHistoryFold(WeatherHistoryResolution.Day, new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 3), Today);
        day.AddObserved(new DateOnly(2026, 12, 3), Observed(mean: 1));

        Assert.True(Assert.Single(cut.Result()).Partial);
        Assert.False(Assert.Single(running.Result()).Partial);
        Assert.False(Assert.Single(day.Result()).Partial);
    }

    [Fact]
    public void Each_observed_measure_folds_by_its_rule_and_rounds_once_away_from_zero()
    {
        var fold = new WeatherHistoryFold(WeatherHistoryResolution.Month, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), Today);
        // Means of 1.25 and of -0.05 prove the rounding: 1.3 and -0.1, never banker's 1.2 / -0.0.
        fold.AddObserved(new DateOnly(2026, 3, 1), Observed(mean: 1.0m, max: 5.0m, min: -3.0m, rain: 2.5m, wind: 0.0m, gust: 9.0m));
        fold.AddObserved(new DateOnly(2026, 3, 2), Observed(mean: 1.5m, max: 7.5m, min: -1.0m, rain: 0.2m, wind: -0.1m, gust: 12.4m));

        var period = Assert.Single(fold.Result());

        Assert.Equal(1.3m, period.MeanTempC);
        Assert.Equal(7.5m, period.MaxTempC);
        Assert.Equal(-3.0m, period.MinTempC);
        Assert.Equal(2.7m, period.PrecipitationMm);
        Assert.Equal(-0.1m, period.MeanWindSpeedMps);
        Assert.Equal(12.4m, period.MaxWindGustMps);
        Assert.Equal(2, period.ObservedDays);
    }

    [Fact]
    public void A_null_is_skipped_never_read_as_zero()
    {
        var fold = new WeatherHistoryFold(WeatherHistoryResolution.Month, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), Today);
        fold.AddObserved(new DateOnly(2026, 3, 1), Observed(mean: 4m));
        fold.AddObserved(new DateOnly(2026, 3, 2), Observed(mean: null));

        var period = Assert.Single(fold.Result());

        Assert.Equal(4m, period.MeanTempC);
        Assert.Null(period.MeanWindSpeedMps);
        Assert.Null(period.MaxWindGustMps);
        Assert.Null(period.PrecipitationMm);
        Assert.Equal(2, period.ObservedDays);
    }

    [Fact]
    public void Moonrise_and_moonset_are_day_only_and_illumination_and_sun_times_are_means()
    {
        var week = new WeatherHistoryFold(WeatherHistoryResolution.Week, new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 22), Today);
        var day = new WeatherHistoryFold(WeatherHistoryResolution.Day, new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 22), Today);
        foreach (var fold in new[] { week, day })
        {
            fold.AddMoon(new DateOnly(2026, 3, 16), [600m, 1300m, 40m]);
            fold.AddMoon(new DateOnly(2026, 3, 17), [650m, null, 50m]);
            fold.AddSun(new DateOnly(2026, 3, 16), [400.4m, 1470m, 740m, 600m]);
            fold.AddSun(new DateOnly(2026, 3, 17), [398.6m, 1450m, 740m, 604m]);
        }

        var w = Assert.Single(week.Result());
        var d = day.Result();

        Assert.Null(w.MoonriseMinutes);
        Assert.Null(w.MoonsetMinutes);
        Assert.Equal(45m, w.MoonIlluminationPct);
        Assert.Equal(400, w.SunriseMinutes);
        Assert.Equal(1460, w.SunsetMinutes); // unwrapped: the plain mean of 1470 and 1450
        Assert.Equal(602, w.DaylightMinutes);
        Assert.Equal((2, 2), (w.SunDays, w.MoonDays));
        Assert.Equal((600, 1300), (d[0].MoonriseMinutes, d[0].MoonsetMinutes));
        Assert.Equal(400, d[0].SunriseMinutes);
        Assert.Equal(399, d[1].SunriseMinutes);
        Assert.Null(d[1].MoonsetMinutes);
    }

    [Fact]
    public void An_air_quality_day_takes_the_highest_index_and_the_mean_concentration_and_a_month_the_mean_of_the_days()
    {
        var aq = new WeatherHistoryAirQualityDay();
        var month = new WeatherHistoryFold(WeatherHistoryResolution.Month, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), Today);
        aq.Reset(new DateOnly(2026, 3, 1));
        aq.AddHour(Aq(aqi: 1.2m, no2: 10m));
        aq.AddHour(Aq(aqi: 2.4m, no2: 21m));
        aq.AddHour(Aq(aqi: null, no2: null));
        month.AddAirQuality(aq);
        aq.Reset(new DateOnly(2026, 3, 2));
        aq.AddHour(Aq(aqi: 1.0m, no2: 5m));
        month.AddAirQuality(aq);

        var period = Assert.Single(month.Result());

        Assert.Equal(1.7m, period.Aqi); // (2.4 + 1.0) / 2
        Assert.Equal(10.3m, period.No2UgM3); // (15.5 + 5) / 2 = 10.25 → 10.3
        Assert.Equal((2, 4), (period.AirQualityDays, period.AirQualityHours));
        Assert.Null(period.AqiO3);
    }

    [Fact]
    public void The_whole_calendar_over_three_stored_days_holds_three_periods_of_state()
    {
        foreach (var resolution in Enum.GetValues<WeatherHistoryResolution>())
        {
            var fold = new WeatherHistoryFold(resolution, DateOnly.MinValue, DateOnly.MaxValue, Today);
            fold.AddObserved(DateOnly.MinValue, Observed(mean: 1));
            fold.AddObserved(new DateOnly(2026, 6, 1), Observed(mean: 2));
            fold.AddObserved(DateOnly.MaxValue, Observed(mean: 3));

            Assert.Equal(3, fold.PeriodCount);
            Assert.All(fold.Result(), p => Assert.False(p.Partial));
        }
    }

    [Fact]
    public void The_measure_declarations_name_every_period_field_once_with_its_basis()
    {
        var fields = typeof(WeatherHistoryPeriod).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(decimal?) || p.PropertyType == typeof(int?))
            .Select(p => p.Name)
            .ToList();

        Assert.Equal(M.Count, M.All.Count);
        Assert.Equal(fields.Order(), M.All.Select(m => m.Field).Order());
        Assert.Equal(6, M.All.Count(m => m.Basis == WeatherHistoryBasis.Observed));
        Assert.Equal(7, M.All.Count(m => m.Basis == WeatherHistoryBasis.Astronomical));
        Assert.Equal(9, M.All.Count(m => m.Basis == WeatherHistoryBasis.Forecast));
        Assert.All(M.All.Skip(M.AirQualityFirst), m => Assert.Equal(WeatherHistoryBasis.Forecast, m.Basis));
        Assert.All(M.All.Take(M.SunFirst), m => Assert.Equal(WeatherHistoryBasis.Observed, m.Basis));
        Assert.Equal(nameof(WeatherHistoryPeriod.Aqi), M.All[M.Aqi].Field);
        Assert.Equal(nameof(WeatherHistoryPeriod.O3UgM3), M.All[M.O3UgM3].Field);
        Assert.Equal(nameof(WeatherHistoryPeriod.MoonIlluminationPct), M.All[M.MoonIlluminationPct].Field);
    }

    [Fact]
    public void Every_measure_reaches_its_own_field()
    {
        var fold = new WeatherHistoryFold(WeatherHistoryResolution.Day, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 1), Today);
        var day = new DateOnly(2026, 3, 1);
        fold.AddObserved(day, [0m, 1m, 2m, 3m, 4m, 5m]);
        fold.AddSun(day, [6m, 7m, 8m, 9m]);
        fold.AddMoon(day, [10m, 11m, 12m]);
        var aq = new WeatherHistoryAirQualityDay();
        aq.Reset(day);
        aq.AddHour([13m, 14m, 15m, 16m, 17m, 18m, 19m, 20m, 21m]);
        fold.AddAirQuality(aq);

        var period = Assert.Single(fold.Result());

        foreach (var rule in M.All.Select((rule, index) => (rule, index)))
        {
            var value = typeof(WeatherHistoryPeriod).GetProperty(rule.rule.Field)!.GetValue(period);
            Assert.Equal(rule.index, Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private static IEnumerable<DateOnly> Days(DateOnly from, DateOnly to)
    {
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            yield return day;
        }
    }

    private static decimal?[] Observed(decimal? mean, decimal? max = null, decimal? min = null, decimal? rain = null, decimal? wind = null, decimal? gust = null) =>
        [mean, max, min, rain, wind, gust];

    private static decimal?[] Aq(decimal? aqi, decimal? no2) => [aqi, null, null, null, null, no2, null, null, null];
}
