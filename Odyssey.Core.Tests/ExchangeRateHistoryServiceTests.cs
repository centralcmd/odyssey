using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Core;
using Odyssey.Core.Finance;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// <see cref="ExchangeRateHistoryService"/>: the dashboard's exchange-rate chart. It samples the conversion
/// timeline, so these pin the sampling (closes, carry, gaps, now) and that the series is the rate a conversion
/// uses — inverted fetched rows and the NOK hop included — never a rate the service works out on its own.
/// </summary>
public class ExchangeRateHistoryServiceTests
{
    // A Wednesday, mid-afternoon.
    private static readonly DateTime Now = new(2026, 10, 21, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now);

    private readonly FakeTimeProvider clock = new(new DateTimeOffset(Now, TimeSpan.Zero));

    private static DateTime At(int year, int month, int day) => new(year, month, day, 14, 0, 0, DateTimeKind.Utc);

    private static ExchangeRate Rate(string from, string to, decimal rate, DateTime asOf, bool fetched = true) => new()
    {
        ExchangeRateId = Guid.NewGuid(),
        FromCurrencyCode = from,
        ToCurrencyCode = to,
        Rate = rate,
        AsOf = asOf,
        CreatedAt = asOf,
        Provider = fetched ? ExchangeRateProvider.NorgesBank : null,
    };

    private static async Task<OdysseyContext> Seed(params ExchangeRate[] rates)
    {
        var context = TestContextFactory.Create();
        context.Currencies.AddRange(
            // USD, EUR and SEK come from TestContextFactory.
            new Currency { CurrencyCode = "NOK", Name = "Norwegian Krone", MinorUnits = 2, Symbol = "kr" },
            new Currency { CurrencyCode = "CHF", Name = "Swiss Franc", MinorUnits = 2, Symbol = "Fr", Archived = Now.AddDays(-1) });
        context.ExchangeRates.AddRange(rates);
        await context.SaveChangesAsync();
        return context;
    }

    private ExchangeRateHistoryService Service(OdysseyContext context) =>
        new(context, new CurrencyConversionService(context, clock), clock);

    [Theory]
    [InlineData("2026-10-01", "2026-10-21", ExchangeRateHistoryInterval.Daily)]
    [InlineData("2026-07-21", "2026-10-21", ExchangeRateHistoryInterval.Daily)] // 92 days
    [InlineData("2026-07-20", "2026-10-21", ExchangeRateHistoryInterval.Weekly)] // 93 days
    [InlineData("2024-10-20", "2026-10-21", ExchangeRateHistoryInterval.Weekly)] // 731 days
    [InlineData("2024-10-19", "2026-10-21", ExchangeRateHistoryInterval.Monthly)]
    public void The_sampling_follows_the_window_length(string from, string to, ExchangeRateHistoryInterval expected) =>
        Assert.Equal(expected, ExchangeRateHistoryQuery.IntervalFor(DateOnly.Parse(from), DateOnly.Parse(to)));

    [Fact]
    public void Daily_closes_are_business_days_only()
    {
        var closes = ExchangeRateHistoryService.PeriodCloses(
            new DateOnly(2026, 10, 9), new DateOnly(2026, 10, 13), ExchangeRateHistoryInterval.Daily);

        // Fri 9, (Sat 10, Sun 11 skipped), Mon 12, Tue 13.
        Assert.Equal([new(2026, 10, 9), new(2026, 10, 12), new DateOnly(2026, 10, 13)], closes);
    }

    [Fact]
    public void A_weekend_only_daily_window_still_has_its_end()
    {
        var closes = ExchangeRateHistoryService.PeriodCloses(
            new DateOnly(2026, 10, 10), new DateOnly(2026, 10, 11), ExchangeRateHistoryInterval.Daily);

        Assert.Equal([new DateOnly(2026, 10, 11)], closes);
    }

    [Fact]
    public void Weekly_closes_are_sundays_and_the_last_period_closes_on_the_window_end()
    {
        var closes = ExchangeRateHistoryService.PeriodCloses(
            new DateOnly(2026, 9, 30), new DateOnly(2026, 10, 21), ExchangeRateHistoryInterval.Weekly);

        Assert.Equal(
            [new(2026, 10, 4), new(2026, 10, 11), new(2026, 10, 18), new DateOnly(2026, 10, 21)],
            closes);
    }

    [Fact]
    public void Monthly_closes_are_month_ends_and_the_last_period_closes_on_the_window_end()
    {
        var closes = ExchangeRateHistoryService.PeriodCloses(
            new DateOnly(2026, 7, 15), new DateOnly(2026, 10, 21), ExchangeRateHistoryInterval.Monthly);

        Assert.Equal(
            [new(2026, 7, 31), new(2026, 8, 31), new(2026, 9, 30), new DateOnly(2026, 10, 21)],
            closes);
    }

    [Fact]
    public void Yearly_closes_are_year_ends_and_the_last_period_closes_on_the_window_end()
    {
        var closes = ExchangeRateHistoryService.PeriodCloses(
            new DateOnly(2023, 6, 15), new DateOnly(2026, 10, 21), ExchangeRateHistoryInterval.Yearly);

        Assert.Equal(
            [new(2023, 12, 31), new(2024, 12, 31), new(2025, 12, 31), new DateOnly(2026, 10, 21)],
            closes);
    }

    [Fact]
    public async Task A_yearly_point_carries_the_rate_in_force_at_the_end_of_its_year()
    {
        await using var context = await Seed(
            Rate("USD", "NOK", 9.0m, At(2024, 3, 1)),
            Rate("USD", "NOK", 9.5m, At(2024, 12, 30)),
            Rate("USD", "NOK", 10.0m, At(2025, 6, 1)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery
        {
            Codes = ["USD"],
            From = new DateOnly(2024, 1, 1),
            To = Today,
            Interval = ExchangeRateHistoryInterval.Yearly,
        });

        Assert.Equal(ExchangeRateHistoryInterval.Yearly, history.Interval);
        Assert.Equal(
            [(new DateOnly(2024, 12, 31), 9.5m), (new(2025, 12, 31), 10.0m), (Today, 10.0m)],
            history.Series[0].Points.Select(point => (point.Date, point.Rate)));
    }

    [Fact]
    public async Task A_point_carries_the_rate_in_force_at_the_end_of_its_day()
    {
        await using var context = await Seed(
            Rate("USD", "NOK", 10.0m, At(2026, 9, 1)),
            Rate("USD", "NOK", 10.5m, At(2026, 10, 15)),
            Rate("USD", "NOK", 10.7m, At(2026, 10, 19)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery
        {
            MainCurrency = "NOK",
            Codes = ["USD"],
            From = new DateOnly(2026, 10, 14),
            To = Today,
        });

        Assert.Equal(ExchangeRateHistoryInterval.Daily, history.Interval);
        var points = Assert.Single(history.Series).Points;
        // The carry-in before the window serves the 14th; the 19th's rate counts from its own day on.
        Assert.Equal(
            [(new DateOnly(2026, 10, 14), 10.0m), (new(2026, 10, 15), 10.5m), (new(2026, 10, 16), 10.5m),
             (new(2026, 10, 19), 10.7m), (new(2026, 10, 20), 10.7m), (new DateOnly(2026, 10, 21), 10.7m)],
            points.Select(point => (point.Date, point.Rate)));
    }

    [Fact]
    public async Task A_requested_interval_wins_over_the_span_rule_at_any_length()
    {
        // Three years would sample monthly by span; the reader asked for daily and gets every business day.
        await using var context = await Seed(Rate("USD", "NOK", 10m, At(2023, 10, 2)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery
        {
            Codes = ["USD"],
            From = new DateOnly(2023, 10, 2),
            To = Today,
            Interval = ExchangeRateHistoryInterval.Daily,
        });

        Assert.Equal(ExchangeRateHistoryInterval.Daily, history.Interval);
        var dates = history.Series[0].Points.Select(point => point.Date).ToList();
        Assert.Equal(
            ExchangeRateHistoryService.PeriodCloses(new DateOnly(2023, 10, 2), Today, ExchangeRateHistoryInterval.Daily),
            dates);
        Assert.True(dates.Count > 700);
        Assert.DoesNotContain(dates, date => date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
    }

    [Fact]
    public async Task Daily_from_the_earliest_accepted_date_is_bounded_by_the_first_rate()
    {
        // The widest daily request the API accepts: the grid spans 1900 to today, but only business days since
        // the first stored rate carry a point.
        var firstRate = new DateOnly(2024, 1, 2);
        await using var context = await Seed(Rate("USD", "NOK", 10m, At(firstRate.Year, firstRate.Month, firstRate.Day)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery
        {
            Codes = ["USD"],
            From = ExchangeRateHistoryQuery.EarliestFrom,
            Interval = ExchangeRateHistoryInterval.Daily,
        });

        var businessDays = ExchangeRateHistoryService.PeriodCloses(firstRate, Today, ExchangeRateHistoryInterval.Daily).Count;
        Assert.Equal(businessDays, history.Series[0].Points.Count);
        Assert.Equal(firstRate, history.Series[0].Points[0].Date);
    }

    [Fact]
    public async Task A_requested_interval_wins_over_the_span_rule_on_a_short_window()
    {
        // Two weeks would sample daily by span; monthly gives one point, closing on the window's end.
        await using var context = await Seed(Rate("USD", "NOK", 10m, At(2026, 9, 1)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery
        {
            Codes = ["USD"],
            From = new DateOnly(2026, 10, 7),
            To = Today,
            Interval = ExchangeRateHistoryInterval.Monthly,
        });

        Assert.Equal(ExchangeRateHistoryInterval.Monthly, history.Interval);
        Assert.Equal([Today], history.Series[0].Points.Select(point => point.Date));
    }

    [Fact]
    public async Task No_interval_keeps_the_span_rule()
    {
        await using var context = await Seed(Rate("USD", "NOK", 10m, At(2023, 10, 2)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery
        {
            Codes = ["USD"],
            From = new DateOnly(2023, 10, 2),
            To = Today,
        });

        Assert.Equal(ExchangeRateHistoryInterval.Monthly, history.Interval);
    }

    [Fact]
    public async Task Periods_before_the_first_rate_have_no_point()
    {
        await using var context = await Seed(Rate("USD", "NOK", 10m, At(2026, 10, 20)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery
        {
            Codes = ["USD"],
            From = new DateOnly(2026, 10, 14),
        });

        Assert.Equal([new DateOnly(2026, 10, 20), new DateOnly(2026, 10, 21)], history.Series[0].Points.Select(point => point.Date));
    }

    [Fact]
    public async Task A_rate_dated_later_today_is_not_yet_in_force()
    {
        await using var context = await Seed(
            Rate("USD", "NOK", 10m, At(2026, 10, 20)),
            Rate("USD", "NOK", 11m, Now.AddHours(2)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery { Codes = ["USD"], From = Today });

        Assert.Equal(10m, Assert.Single(history.Series[0].Points).Rate);
    }

    [Fact]
    public async Task The_series_is_the_conversion_rate_inverted_and_via_nok_alike()
    {
        // Main EUR: USD resolves via NOK (USD→NOK × NOK→EUR, the second leg an inverted fetched EUR→NOK row).
        await using var context = await Seed(
            Rate("USD", "NOK", 10m, At(2026, 10, 20)),
            Rate("EUR", "NOK", 11m, At(2026, 10, 20)));
        var conversion = new CurrencyConversionService(context, clock);

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery
        {
            MainCurrency = "EUR",
            Codes = ["USD", "NOK"],
            From = Today,
        });

        Assert.Equal(await conversion.ConvertAsync(1m, "USD", "EUR"), history.Series[0].Points[0].Rate);
        Assert.Equal(await conversion.ConvertAsync(1m, "NOK", "EUR"), history.Series[1].Points[0].Rate);
        Assert.Equal(1m / 11m, history.Series[1].Points[0].Rate);
    }

    [Fact]
    public async Task Available_lists_active_currencies_that_resolve_into_the_main_one()
    {
        await using var context = await Seed(
            Rate("USD", "NOK", 10m, At(2026, 10, 20)),
            Rate("CHF", "NOK", 12m, At(2026, 10, 20)),
            Rate("SEK", "NOK", 1m, Now.AddDays(3))); // Upcoming only: nothing in force

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery());

        Assert.Equal([("USD", 10m)], history.Available.Select(available => (available.CurrencyCode, available.LatestRate)));
        Assert.Empty(history.Series);
        Assert.Equal("Norges Bank (NLOD 2.0)", history.Attribution);
    }

    [Fact]
    public async Task No_start_means_the_earliest_rate_of_the_requested_codes()
    {
        await using var context = await Seed(
            Rate("USD", "NOK", 9m, At(2019, 1, 2)),
            Rate("EUR", "NOK", 11m, At(2021, 6, 1)),
            Rate("USD", "NOK", 10m, At(2026, 10, 20)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery { Codes = ["EUR", "USD"] });

        Assert.Equal(new DateOnly(2019, 1, 2), history.From);
        Assert.Equal(ExchangeRateHistoryInterval.Monthly, history.Interval);
        Assert.Equal(["EUR", "USD"], history.Series.Select(series => series.CurrencyCode));
        Assert.Equal(new DateOnly(2019, 1, 31), history.Series[1].Points[0].Date);
        Assert.Equal(new DateOnly(2021, 6, 30), history.Series[0].Points[0].Date);
        Assert.Equal(Today, history.Series[1].Points[^1].Date);
    }

    [Fact]
    public async Task The_main_currency_and_duplicates_are_dropped_and_an_unknown_code_is_an_empty_series()
    {
        await using var context = await Seed(Rate("USD", "NOK", 10m, At(2026, 10, 20)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery
        {
            Codes = ["nok", "usd", "USD", "XYZ"],
            From = Today,
        });

        Assert.Equal(["USD", "XYZ"], history.Series.Select(series => series.CurrencyCode));
        Assert.Empty(history.Series[1].Points);
    }

    [Fact]
    public async Task Only_the_main_currency_requested_asks_no_timeline_and_returns_no_series()
    {
        await using var context = await Seed(Rate("USD", "NOK", 10m, At(2026, 10, 20)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery { Codes = ["NOK"] });

        Assert.Empty(history.Series);
        Assert.Equal(["USD"], history.Available.Select(available => available.CurrencyCode));
        Assert.Equal(Today, history.From); // no rate requested: the window is just its end
    }

    [Fact]
    public async Task A_past_end_excludes_a_rate_from_the_next_day_on_and_keeps_one_from_that_day()
    {
        var end = new DateOnly(2026, 10, 14);
        await using var context = await Seed(
            Rate("USD", "NOK", 10m, At(2026, 10, 13)),
            Rate("USD", "NOK", 11m, new DateTime(2026, 10, 14, 23, 59, 59, DateTimeKind.Utc)), // last instant of the end day
            Rate("USD", "NOK", 12m, new DateTime(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc))); // the bound is exclusive

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery
        {
            Codes = ["USD"],
            From = new DateOnly(2026, 10, 13),
            To = end,
        });

        Assert.Equal(end, history.To);
        Assert.Equal([(new DateOnly(2026, 10, 13), 10m), (end, 11m)],
            history.Series[0].Points.Select(point => (point.Date, point.Rate)));
        // The picker's figure is the rate in force now, whatever window is charted.
        Assert.Equal(12m, history.Available.Single().LatestRate);
    }

    [Fact]
    public async Task With_no_start_and_an_end_before_the_first_rate_the_window_closes_on_the_end()
    {
        await using var context = await Seed(Rate("USD", "NOK", 10m, At(2026, 10, 20)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery
        {
            Codes = ["USD"],
            To = new DateOnly(2026, 10, 1),
        });

        Assert.Equal((new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 1)), (history.From, history.To));
        Assert.Empty(history.Series[0].Points);
    }

    [Fact]
    public async Task An_archived_currency_is_not_offered_but_its_history_is_still_charted_when_asked()
    {
        // A reader's kept selection can name a currency archived since; its past rates are still real.
        await using var context = await Seed(Rate("CHF", "NOK", 12m, At(2026, 10, 20)));

        var history = await Service(context).GetAsync(new ExchangeRateHistoryQuery { Codes = ["CHF"], From = Today });

        Assert.Empty(history.Available);
        Assert.Equal([12m], history.Series[0].Points.Select(point => point.Rate));
    }

    [Theory]
    [InlineData("ZZZ")]
    [InlineData("CHF")] // archived
    public async Task An_unknown_or_archived_main_currency_is_refused(string main)
    {
        await using var context = await Seed();

        await Assert.ThrowsAsync<DomainValidationException>(() =>
            Service(context).GetAsync(new ExchangeRateHistoryQuery { MainCurrency = main }));
    }

    [Fact]
    public async Task Without_a_fetched_row_there_is_no_attribution()
    {
        await using var context = await Seed(Rate("USD", "NOK", 10m, At(2026, 10, 20), fetched: false));

        Assert.Null((await Service(context).GetAsync(new ExchangeRateHistoryQuery())).Attribution);
    }

    [Fact]
    public void The_query_rules_name_their_field()
    {
        var errors = new ExchangeRateHistoryQuery
        {
            // One past the cap, one of them malformed: both code rules fire.
            Codes = [.. Enumerable.Range(0, ExchangeRateHistoryQuery.MaxCurrencies).Select(i => $"A{(char)('A' + i / 26)}{(char)('A' + i % 26)}"), "u$d"],
            From = Today.AddDays(2),
            To = Today.AddDays(1),
        }.Validate(Today);

        Assert.Contains(errors, error => error.Field == "To");
        Assert.Contains(errors, error => error.Field == "From");
        Assert.Equal(2, errors.Count(error => error.Field == "Codes"));
        Assert.Empty(new ExchangeRateHistoryQuery { Codes = ["usd", "USD", "eur", "sek", "gbp"] }.Validate(Today));
        // Duplicates fold before the cap is counted: the cap itself passes.
        Assert.Empty(new ExchangeRateHistoryQuery
        {
            Codes = [.. Enumerable.Range(0, ExchangeRateHistoryQuery.MaxCurrencies).Select(i => $"A{(char)('A' + i / 26)}{(char)('A' + i % 26)}"), "aaa"],
        }.Validate(Today));
    }

    [Fact]
    public void A_start_before_1900_is_refused_so_the_grid_stays_bounded()
    {
        Assert.Contains(new ExchangeRateHistoryQuery { From = new DateOnly(1, 1, 1) }.Validate(Today), error => error.Field == "From");
        Assert.Empty(new ExchangeRateHistoryQuery { From = ExchangeRateHistoryQuery.EarliestFrom }.Validate(Today));
    }
}
