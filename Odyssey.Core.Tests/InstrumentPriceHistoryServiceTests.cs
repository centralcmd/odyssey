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

    private readonly ExchangeRateSyncTests.MutableClock clock = new(Now);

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
    public async Task An_unknown_currency_is_unprocessable()
    {
        await using var context = await Seed([], []);

        var error = await Assert.ThrowsAsync<DomainUnprocessableException>(
            () => Service(context).GetAsync(new InstrumentPriceHistoryQuery { MainCurrency = "XXQ" }));

        Assert.True(error.Errors!.ContainsKey("mainCurrency"));
    }
}
