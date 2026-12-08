using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Finance.Instruments.Sources;
using Odyssey.Dtos.Finance;

namespace Odyssey.Core.Finance.Instruments;

/// <summary>
/// What one unit of each requested instrument has closed at, in a main currency, over a window — the dashboard's
/// instrument-price chart (<c>GET /api/instruments/history</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>It decides nothing new.</b> The close for a date is <see cref="InstrumentPriceOrdering"/>'s winner, the
/// periods are <see cref="ExchangeRateHistoryService.PeriodCloses"/> (so both dashboard cards sample alike), and a
/// close converts exactly as on the watchlist (<see cref="InstrumentRateLookup"/>: the rate in force at the end of
/// its trading date, Oslo). Each period's point is the newest close on or before the period's last day; a period
/// before the first close has no point, and a close with no rate into the main currency gives no point either —
/// never 1:1.
/// </para>
/// <para>
/// A fixed number of queries whatever the instrument count: the active instruments, the bindings, the latest close
/// per instrument (the picker's list), the requested window plus one carry-in close per instrument, one rate
/// timeline and the attribution lookup in memory.
/// </para>
/// </remarks>
public sealed class InstrumentPriceHistoryService(
    OdysseyContext context,
    CurrencyConversionService conversion,
    InstrumentPriceSourceCatalogue sources,
    TimeProvider? injectedTimeProvider = null)
{
    private const string DefaultMainCurrency = "NOK";

    private readonly TimeProvider timeProvider = injectedTimeProvider ?? TimeProvider.System;

    public async Task<InstrumentPriceHistory> GetAsync(InstrumentPriceHistoryQuery query, CancellationToken cancellationToken = default)
    {
        var main = (string.IsNullOrWhiteSpace(query.MainCurrency) ? DefaultMainCurrency : query.MainCurrency).Trim().ToUpperInvariant();
        if (!await context.Currencies.AnyAsync(c => c.CurrencyCode == main && c.Archived == null, cancellationToken))
        {
            throw new DomainUnprocessableException($"Currency '{main}' is not available.", "mainCurrency");
        }

        var today = OsloDate.Today(timeProvider);
        var to = query.To ?? today;

        var active = await context.Instruments.AsNoTracking()
            .Where(i => i.Archived == null)
            .ToListAsync(cancellationToken);
        var byId = active.ToDictionary(i => i.InstrumentId);
        var activeIds = byId.Keys.ToList();
        var priorities = await InstrumentPriceReader.PrioritiesAsync(context, activeIds, cancellationToken);
        var latest = await InstrumentPriceReader.LatestAsync(context, activeIds, priorities, cancellationToken);

        var requested = query.NormalizedIds().Where(byId.ContainsKey).ToList();
        var winners = await WindowAsync(requested, query.From, to, priorities, cancellationToken);

        // No start requested: the window opens at the earliest close any requested instrument has.
        var earliest = winners.Values.Where(list => list.Count > 0).Select(list => (DateOnly?)list[0].TradingDate).Min();
        var from = query.From ?? earliest ?? to;
        if (from > to)
        {
            from = to;
        }

        var interval = query.Interval ?? ExchangeRateHistoryQuery.IntervalFor(from, to);
        var gridFrom = earliest is { } first && first > from ? first : from;
        var closes = ExchangeRateHistoryService.PeriodCloses(gridFrom < to ? gridFrom : to, to, interval);

        var rates = await RatesAsync(main, byId, latest.Values.Concat(winners.Values.SelectMany(list => list)), cancellationToken);

        var history = new InstrumentPriceHistory
        {
            MainCurrencyCode = main,
            From = from,
            To = to,
            Interval = interval,
        };

        history.Available = latest.Values
            .Select(price => (Instrument: byId[price.InstrumentId], Price: price))
            .OrderByDescending(pair => pair.Instrument.ShowOnDashboard)
            .ThenBy(pair => pair.Instrument.Symbol, StringComparer.Ordinal)
            .ThenBy(pair => pair.Instrument.InstrumentId)
            .Select(pair =>
            {
                var close = rates.Convert(pair.Price.Close, pair.Instrument.CurrencyCode, pair.Price.TradingDate);
                return new InstrumentPriceHistoryAvailable
                {
                    InstrumentId = pair.Instrument.InstrumentId,
                    Symbol = pair.Instrument.Symbol,
                    Name = pair.Instrument.Name,
                    Type = pair.Instrument.Type,
                    NativeCurrencyCode = pair.Instrument.CurrencyCode,
                    ShowOnDashboard = pair.Instrument.ShowOnDashboard,
                    LatestTradingDate = pair.Price.TradingDate,
                    LatestClose = close,
                    Unconvertible = close is null,
                };
            })
            .ToList();

        var shownSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in query.NormalizedIds())
        {
            var series = new InstrumentPriceHistorySeries { InstrumentId = id };
            if (byId.TryGetValue(id, out var instrument) && winners.TryGetValue(id, out var closesOfInstrument))
            {
                foreach (var (date, price) in Sample(closesOfInstrument, closes))
                {
                    if (rates.Convert(price.Close, instrument.CurrencyCode, price.TradingDate) is not { } converted)
                    {
                        continue;
                    }

                    series.Points.Add(new InstrumentPriceHistoryPoint { Date = date, Close = converted });
                    if (price.SourceKey is null)
                    {
                        history.IncludesManual = true;
                    }
                    else
                    {
                        shownSources.Add(price.SourceKey);
                    }
                }
            }

            history.Series.Add(series);
        }

        history.Attributions = shownSources.Select(sources.Find)
            .Where(source => source is not null && !string.IsNullOrWhiteSpace(source.Attribution))
            .Select(source => source!.Attribution)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(text => text, StringComparer.Ordinal)
            .ToList();
        return history;
    }

    /// <summary>
    /// The winning close per date for each instrument, ascending, inside the window — plus, when the window has a
    /// start, the newest close before it, which serves the first period.
    /// </summary>
    private async Task<Dictionary<Guid, List<InstrumentPrice>>> WindowAsync(
        List<Guid> ids, DateOnly? from, DateOnly to, Func<Guid, string, int> priorities, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = context.InstrumentPrices.AsNoTracking().Where(p => ids.Contains(p.InstrumentId) && p.TradingDate <= to);
        if (from is { } start)
        {
            rows = rows.Where(p => p.TradingDate >= start);
        }

        var inWindow = await rows.ToListAsync(cancellationToken);
        var carry = from is { } bound
            ? (await InstrumentPriceReader.LatestAsync(context, ids, priorities, cancellationToken, before: bound)).Values
            : Enumerable.Empty<InstrumentPrice>();

        return InstrumentPriceOrdering.WinnersPerDate(inWindow.Concat(carry), priorities)
            .GroupBy(p => p.InstrumentId)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.TradingDate).ToList());
    }

    /// <summary>One rate timeline into <paramref name="main"/> covering every close that may be converted.</summary>
    private async Task<InstrumentRateLookup> RatesAsync(
        string main, Dictionary<Guid, Instrument> instruments, IEnumerable<InstrumentPrice> prices, CancellationToken cancellationToken)
    {
        var list = prices.ToList();
        var foreign = list.Select(p => instruments[p.InstrumentId].CurrencyCode)
            .Where(code => !string.Equals(code, main, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (foreign.Count == 0)
        {
            return new InstrumentRateLookup(main);
        }

        var dates = list.Select(p => p.TradingDate).ToList();
        var timeline = await conversion.GetRateTimelineToAsync(
            main, foreign,
            OsloDate.StartOfDayUtc(dates.Min().AddDays(1)),
            OsloDate.StartOfDayUtc(dates.Max().AddDays(1)),
            cancellationToken);
        return new InstrumentRateLookup(main, timeline);
    }

    /// <summary>
    /// For each period close, the newest close dated on or before it. Closes before the first price have no point.
    /// </summary>
    internal static IEnumerable<(DateOnly Date, InstrumentPrice Price)> Sample(
        IReadOnlyList<InstrumentPrice> ascending, IReadOnlyList<DateOnly> closes)
    {
        var index = -1;
        foreach (var close in closes)
        {
            while (index + 1 < ascending.Count && ascending[index + 1].TradingDate <= close)
            {
                index++;
            }

            if (index >= 0)
            {
                yield return (close, ascending[index]);
            }
        }
    }
}
