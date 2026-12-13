using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Core.Finance;
using Odyssey.Core.Finance.Instruments;
using Odyssey.Core.Finance.Instruments.Sources;
using Odyssey.Dtos.Finance;
using Odyssey.TestShared.InstrumentPrices;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// <see cref="InstrumentPriceHistoryService"/>: the dashboard's instrument-price chart. These pin the sampling (the
/// close in force at each period's end, the carry-in before the window, no point before the first close), that a
/// close converts at its own trading date's rate and never 1:1, the picker's list and the attributions.
/// </summary>
public class InstrumentPriceHistoryServiceTests
{
    // A Wednesday, mid-afternoon in Oslo.
    private static readonly DateTime Now = new(2026, 10, 21, 13, 0, 0, DateTimeKind.Utc);

    private readonly FakeTimeProvider clock = new(new DateTimeOffset(Now, TimeSpan.Zero));

    private static Instrument Stock(string symbol, string currency, bool onDashboard = true, DateTime? archived = null) => new()
    {
        InstrumentId = Guid.NewGuid(),
        Symbol = symbol,
        Name = $"{symbol} Inc.",
        Type = InstrumentType.Stock,
        CurrencyCode = currency,
        ListingKey = $"{symbol}|XTST",
        ShowOnDashboard = onDashboard,
        Archived = archived,
        CreatedAtUtc = Now,
        UpdatedAtUtc = Now,
    };

    private static InstrumentPrice Close(Instrument instrument, DateOnly date, decimal close, string? source = null) => new()
    {
        InstrumentPriceId = Guid.NewGuid(),
        InstrumentId = instrument.InstrumentId,
        TradingDate = date,
        Close = close,
        SourceKey = source,
        CreatedAtUtc = Now,
    };

    private static ExchangeRate Rate(string from, decimal rate, DateOnly day) => new()
    {
        ExchangeRateId = Guid.NewGuid(),
        FromCurrencyCode = from,
        ToCurrencyCode = "NOK",
        Rate = rate,
        AsOf = OsloDate.StartOfDayUtc(day).AddHours(10),
        CreatedAt = OsloDate.StartOfDayUtc(day).AddHours(10),
    };

    private static async Task<OdysseyContext> Seed(Instrument[] instruments, InstrumentPrice[] prices, params ExchangeRate[] rates)
    {
        var context = TestContextFactory.Create();
        context.Currencies.Add(new Currency { CurrencyCode = "NOK", Name = "Norwegian Krone", MinorUnits = 2, Symbol = "kr" });
        context.Instruments.AddRange(instruments);
        context.InstrumentPrices.AddRange(prices);
        context.ExchangeRates.AddRange(rates);
        await context.SaveChangesAsync();
        return context;
    }

    private InstrumentPriceHistoryService Service(OdysseyContext context) =>
        new(context, new CurrencyConversionService(context, clock), new InstrumentPriceSourceCatalogue([new FakePrimarySource()]), clock);

    private static InstrumentPriceHistoryQuery Query(DateOnly? from, DateOnly? to, ExchangeRateHistoryInterval interval, params Instrument[] instruments) => new()
    {
        MainCurrency = "NOK",
        Ids = instruments.Select(i => i.InstrumentId).ToList(),
        From = from,
        To = to,
        Interval = interval,
    };

    [Fact]
    public async Task Each_week_shows_the_newest_close_on_or_before_its_end_and_carries_in_the_close_before_the_window()
    {
        var eqnr = Stock("EQNR", "NOK");
        // Fri 2 Oct is before the window; nothing in the week of 5–11 Oct; Wed 14 Oct inside it.
        await using var context = await Seed([eqnr], [Close(eqnr, new(2026, 10, 2), 250m), Close(eqnr, new(2026, 10, 14), 260m)]);

        var history = await Service(context).GetAsync(
            Query(new(2026, 10, 5), new(2026, 10, 20), ExchangeRateHistoryInterval.Weekly, eqnr));

        Assert.Equal(
            [
                new InstrumentPriceHistoryPoint { Date = new(2026, 10, 11), Close = 250m },
                new InstrumentPriceHistoryPoint { Date = new(2026, 10, 18), Close = 260m },
                new InstrumentPriceHistoryPoint { Date = new(2026, 10, 20), Close = 260m },
            ],
            history.Series.Single().Points);
    }

    [Fact]
    public async Task No_start_opens_the_window_at_the_first_close_and_no_period_before_it_has_a_point()
    {
        var eqnr = Stock("EQNR", "NOK");
        await using var context = await Seed([eqnr], [Close(eqnr, new(2026, 10, 15), 100m)]);

        var history = await Service(context).GetAsync(Query(null, new(2026, 10, 20), ExchangeRateHistoryInterval.Daily, eqnr));

        Assert.Equal(new DateOnly(2026, 10, 15), history.From);
        Assert.Equal([new(2026, 10, 15), new(2026, 10, 16), new DateOnly(2026, 10, 19), new(2026, 10, 20)],
            history.Series.Single().Points.Select(p => p.Date));
    }

    [Fact]
    public async Task A_close_converts_at_its_own_days_rate_and_one_without_a_rate_has_no_point()
    {
        var aapl = Stock("AAPL", "USD");
        await using var context = await Seed(
            [aapl],
            [Close(aapl, new(2026, 10, 12), 20m), Close(aapl, new(2026, 10, 14), 21m), Close(aapl, new(2026, 10, 16), 22m)],
            // No rate yet on the 12th; 10 from the 13th; 11 from the 16th.
            Rate("USD", 10m, new(2026, 10, 13)),
            Rate("USD", 11m, new(2026, 10, 16)));

        var history = await Service(context).GetAsync(
            Query(new(2026, 10, 12), new(2026, 10, 16), ExchangeRateHistoryInterval.Daily, aapl));

        Assert.Equal(
            [
                new InstrumentPriceHistoryPoint { Date = new(2026, 10, 14), Close = 210m },
                new InstrumentPriceHistoryPoint { Date = new(2026, 10, 15), Close = 210m },
                new InstrumentPriceHistoryPoint { Date = new(2026, 10, 16), Close = 242m },
            ],
            history.Series.Single().Points);
    }

    [Fact]
    public async Task The_picker_lists_active_priced_instruments_dashboard_first_and_flags_the_unconvertible()
    {
        var zeta = Stock("ZETA", "NOK");
        var alpha = Stock("ALPHA", "NOK", onDashboard: false);
        var sap = Stock("SAP", "EUR");
        var old = Stock("OLD", "NOK", archived: Now);
        var unpriced = Stock("NEW", "NOK");
        await using var context = await Seed(
            [zeta, alpha, sap, old, unpriced],
            [Close(zeta, new(2026, 10, 20), 1m), Close(alpha, new(2026, 10, 20), 2m), Close(sap, new(2026, 10, 20), 3m), Close(old, new(2026, 10, 20), 4m)]);

        var history = await Service(context).GetAsync(new InstrumentPriceHistoryQuery { MainCurrency = "NOK" });

        Assert.Equal(["SAP", "ZETA", "ALPHA"], history.Available.Select(a => a.Symbol));
        Assert.True(history.Available[0].Unconvertible);
        Assert.Null(history.Available[0].LatestClose);
        Assert.Equal(1m, history.Available[1].LatestClose);
        Assert.Empty(history.Series);
    }

    [Fact]
    public async Task Attributions_name_the_sources_behind_the_plotted_points_and_a_manual_close_is_flagged()
    {
        var eqnr = Stock("EQNR", "NOK");
        await using var context = await Seed(
            [eqnr],
            [Close(eqnr, new(2026, 10, 19), 100m, FakePrimarySource.DeclaredKey), Close(eqnr, new(2026, 10, 20), 101m)]);

        var history = await Service(context).GetAsync(
            Query(new(2026, 10, 19), new(2026, 10, 20), ExchangeRateHistoryInterval.Daily, eqnr));

        Assert.Equal(["Prices from Fake fake-primary"], history.Attributions);
        Assert.True(history.IncludesManual);
    }

    [Fact]
    public async Task A_close_on_the_start_date_is_in_the_window_and_the_day_before_is_only_the_carry_in()
    {
        var onStart = Stock("ONST", "NOK");
        var carried = Stock("CARR", "NOK");
        await using var context = await Seed(
            [onStart, carried],
            [
                Close(onStart, new(2026, 10, 13), 100m), Close(onStart, new(2026, 10, 14), 110m),
                Close(carried, new(2026, 10, 13), 200m), Close(carried, new(2026, 10, 15), 220m),
            ]);

        var history = await Service(context).GetAsync(
            Query(new(2026, 10, 14), new(2026, 10, 15), ExchangeRateHistoryInterval.Daily, onStart, carried));

        // The close dated on the start wins over the carry-in; the carry-in serves only a period with nothing newer.
        Assert.Equal([110m, 110m], history.Series[0].Points.Select(p => p.Close));
        Assert.Equal([200m, 220m], history.Series[1].Points.Select(p => p.Close));
        Assert.Equal([new DateOnly(2026, 10, 14), new(2026, 10, 15)], history.Series[1].Points.Select(p => p.Date));
    }

    [Fact]
    public async Task A_carried_in_close_with_no_rate_at_its_own_date_has_no_point_never_one_to_one()
    {
        var aapl = Stock("AAPL", "USD");
        await using var context = await Seed(
            [aapl],
            [Close(aapl, new(2026, 10, 13), 20m), Close(aapl, new(2026, 10, 15), 21m)],
            // The first rate is published on the 14th: none was in force at the end of the 13th.
            Rate("USD", 10m, new(2026, 10, 14)));

        var history = await Service(context).GetAsync(
            Query(new(2026, 10, 14), new(2026, 10, 15), ExchangeRateHistoryInterval.Daily, aapl));

        Assert.Equal([new InstrumentPriceHistoryPoint { Date = new(2026, 10, 15), Close = 210m }], history.Series.Single().Points);
    }

    [Fact]
    public async Task Several_instruments_keep_the_request_order_drop_duplicates_and_empty_ids_and_share_the_earliest_start()
    {
        var early = Stock("EARLY", "NOK");
        var late = Stock("LATE", "NOK");
        var unknown = Guid.NewGuid();
        await using var context = await Seed(
            [early, late],
            [Close(early, new(2026, 10, 13), 10m), Close(late, new(2026, 10, 15), 20m)]);

        var history = await Service(context).GetAsync(new InstrumentPriceHistoryQuery
        {
            MainCurrency = "NOK",
            Ids = [late.InstrumentId, Guid.Empty, early.InstrumentId, late.InstrumentId, unknown],
            To = new(2026, 10, 15),
            Interval = ExchangeRateHistoryInterval.Daily,
        });

        Assert.Equal([late.InstrumentId, early.InstrumentId, unknown], history.Series.Select(s => s.InstrumentId));
        Assert.Equal(new DateOnly(2026, 10, 13), history.From);
        // The later instrument has no point before its first close; the unknown id is answered with an empty series.
        Assert.Equal([new DateOnly(2026, 10, 15)], history.Series[0].Points.Select(p => p.Date));
        Assert.Equal([new DateOnly(2026, 10, 13), new(2026, 10, 14), new(2026, 10, 15)], history.Series[1].Points.Select(p => p.Date));
        Assert.Empty(history.Series[2].Points);
    }

    [Fact]
    public async Task A_start_before_the_first_close_is_kept_and_the_grid_begins_at_the_first_close()
    {
        var eqnr = Stock("EQNR", "NOK");
        await using var context = await Seed([eqnr], [Close(eqnr, new(2026, 10, 14), 100m)]);

        var history = await Service(context).GetAsync(
            Query(new(2026, 10, 1), new(2026, 10, 15), ExchangeRateHistoryInterval.Daily, eqnr));

        Assert.Equal(new DateOnly(2026, 10, 1), history.From);
        Assert.Equal([new DateOnly(2026, 10, 14), new(2026, 10, 15)], history.Series.Single().Points.Select(p => p.Date));
    }

    [Fact]
    public async Task A_start_after_the_end_is_clamped_to_the_end()
    {
        // The controller refuses an inverted window; a direct caller still gets a one-day window, not an exception.
        var eqnr = Stock("EQNR", "NOK");
        await using var context = await Seed([eqnr], [Close(eqnr, new(2026, 10, 14), 100m)]);

        var history = await Service(context).GetAsync(
            Query(new(2026, 10, 20), new(2026, 10, 15), ExchangeRateHistoryInterval.Daily, eqnr));

        Assert.Equal(new DateOnly(2026, 10, 15), history.From);
        Assert.Equal(new DateOnly(2026, 10, 15), history.To);
    }

    [Fact]
    public async Task On_one_date_a_manual_close_beats_a_fetched_one_and_only_the_plotted_rows_are_attributed()
    {
        var eqnr = Stock("EQNR", "NOK");
        await using var context = await Seed(
            [eqnr],
            [Close(eqnr, new(2026, 10, 15), 100m, FakePrimarySource.DeclaredKey), Close(eqnr, new(2026, 10, 15), 105m)]);

        var history = await Service(context).GetAsync(
            Query(new(2026, 10, 15), new(2026, 10, 15), ExchangeRateHistoryInterval.Daily, eqnr));

        Assert.Equal([105m], history.Series.Single().Points.Select(p => p.Close));
        Assert.True(history.IncludesManual);
        Assert.Empty(history.Attributions);
    }

    [Fact]
    public async Task No_interval_follows_the_exchange_rate_rule_for_the_window_length()
    {
        var eqnr = Stock("EQNR", "NOK");
        await using var context = await Seed([eqnr], [Close(eqnr, new(2024, 1, 2), 100m)]);
        var from = new DateOnly(2024, 1, 1);
        var to = new DateOnly(2026, 10, 20);

        var history = await Service(context).GetAsync(new InstrumentPriceHistoryQuery
        {
            MainCurrency = "NOK",
            Ids = [eqnr.InstrumentId],
            From = from,
            To = to,
        });

        Assert.Equal(ExchangeRateHistoryQuery.IntervalFor(from, to), history.Interval);
        Assert.NotEqual(ExchangeRateHistoryInterval.Daily, history.Interval);
    }

    [Fact]
    public async Task An_unknown_currency_is_unprocessable()
    {
        await using var context = await Seed([], []);

        var error = await Assert.ThrowsAsync<DomainUnprocessableException>(
            () => Service(context).GetAsync(new InstrumentPriceHistoryQuery { MainCurrency = "XXQ" }));

        Assert.True(error.Errors!.ContainsKey("mainCurrency"));
    }
}
