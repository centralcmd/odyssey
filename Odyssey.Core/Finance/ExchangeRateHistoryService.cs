using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Finance.ExchangeRateSync;
using Odyssey.Dtos.Finance;

namespace Odyssey.Core.Finance;

/// <summary>
/// What one unit of each requested currency has been worth in a main currency over a window — the dashboard's
/// exchange-rate chart (<c>GET /api/exchange-rates/history</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>It resolves nothing itself.</b> The rate series is <see cref="CurrencyConversionService.GetRateTimelineToAsync"/>
/// — direct rows, inverted fetched rows and the NOK hop, merged under <see cref="ExchangeRateOrdering"/> — so a
/// charted rate is exactly the rate a conversion used then. This class only samples that step series: one point
/// per period of the requested <see cref="ExchangeRateHistoryQuery.Interval"/> (else
/// <see cref="ExchangeRateHistoryQuery.IntervalFor"/>, by span), carrying the rate in force at the end of the
/// period's last day (UTC), or at <c>now</c> for today. A period before the currency's first rate has no point.
/// </para>
/// <para>
/// The picker's list (<see cref="ExchangeRateHistory.Available"/>) is the latest-rate resolution over
/// every active currency, so it offers exactly the currencies a conversion into the main currency would find a
/// rate for now.
/// </para>
/// </remarks>
public class ExchangeRateHistoryService(
    OdysseyContext context,
    CurrencyConversionService conversionService,
    TimeProvider? injectedTimeProvider = null)
{
    /// <summary>The lower bound when the request names no start: older than any rate the app can hold.</summary>
    internal static readonly DateTime EarliestBound =
        ExchangeRateHistoryQuery.EarliestFrom.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    private const string DefaultMainCurrency = "NOK";

    private readonly TimeProvider timeProvider = injectedTimeProvider ?? TimeProvider.System;

    public async Task<ExchangeRateHistory> GetAsync(ExchangeRateHistoryQuery query, CancellationToken cancellationToken = default)
    {
        var main = CurrencyValidationService.Normalize(
            string.IsNullOrWhiteSpace(query.MainCurrency) ? DefaultMainCurrency : query.MainCurrency);
        await CurrencyValidationService.EnsureSupportedAndActive(context, main, "mainCurrency", cancellationToken);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        var to = query.To ?? today;
        var codes = query.NormalizedCodes().Where(code => code != main).ToList();

        var active = await context.Currencies
            .AsNoTracking()
            .Where(currency => currency.Archived == null && currency.CurrencyCode != main)
            .Select(currency => currency.CurrencyCode)
            .ToListAsync(cancellationToken);
        var available = (await conversionService.GetLatestRatesToAsync(main, active, cancellationToken: cancellationToken))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new ExchangeRateHistoryAvailable { CurrencyCode = pair.Key, LatestRate = pair.Value })
            .ToList();

        // `to` is a whole UTC day; a rate counts when it took effect before that day ended, and never after now
        // ("in force" is AsOf <= now). The timeline's upper bound is exclusive, hence the tick.
        var dayAfterTo = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var upper = dayAfterTo < now ? dayAfterTo : now.AddTicks(1);
        var lower = query.From?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) ?? EarliestBound;

        var timelines = codes.Count == 0
            ? new Dictionary<string, IReadOnlyList<CurrencyConversionService.RatePoint>>()
            : await conversionService.GetRateTimelineToAsync(main, codes, lower, upper, cancellationToken);

        // No start requested: the window opens at the earliest rate any requested currency has.
        var earliest = timelines.Values
            .Where(timeline => timeline.Count > 0)
            .Select(timeline => (DateTime?)timeline[0].AsOf)
            .Min();
        var from = query.From ?? (earliest is { } first ? DateOnly.FromDateTime(first) : to);
        if (from > to)
        {
            from = to;
        }

        var interval = query.Interval ?? ExchangeRateHistoryQuery.IntervalFor(from, to);
        // A close before the earliest rate has no point, so the grid starts there: a daily window opened at
        // 1900-01-01 samples only the days a rate can serve.
        var gridFrom = earliest is { } firstRate && DateOnly.FromDateTime(firstRate) > from
            ? DateOnly.FromDateTime(firstRate)
            : from;
        var closes = PeriodCloses(gridFrom < to ? gridFrom : to, to, interval);

        var series = codes
            .Select(code => new ExchangeRateHistorySeries
            {
                CurrencyCode = code,
                Points = timelines.TryGetValue(code, out var timeline) ? Sample(timeline, closes, now) : [],
            })
            .ToList();

        var fetched = await context.ExchangeRates.AnyAsync(rate => rate.Provider != null, cancellationToken);

        return new ExchangeRateHistory
        {
            MainCurrencyCode = main,
            From = from,
            To = to,
            Interval = interval,
            Available = available,
            Series = series,
            Attribution = fetched ? ExchangeRateSyncConstants.Attribution : null,
        };
    }

    /// <summary>
    /// The date each sampled period closes on, ascending: business days for <c>Daily</c>; each ISO week's Sunday
    /// for <c>Weekly</c>, each month's last day for <c>Monthly</c> and 31 December for <c>Yearly</c>, the last period closing on <paramref name="to"/>.
    /// A week or month the window starts inside is kept — its close is inside the window.
    /// </summary>
    internal static List<DateOnly> PeriodCloses(DateOnly from, DateOnly to, ExchangeRateHistoryInterval interval)
    {
        var closes = new List<DateOnly>();
        if (interval == ExchangeRateHistoryInterval.Daily)
        {
            for (var day = from; day <= to; day = day.AddDays(1))
            {
                if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                {
                    closes.Add(day);
                }
            }

            // A window made only of a weekend still shows the rate in force at its end.
            if (closes.Count == 0)
            {
                closes.Add(to);
            }

            return closes;
        }

        var grid = interval switch
        {
            ExchangeRateHistoryInterval.Weekly => NetWorthInterval.Weekly,
            ExchangeRateHistoryInterval.Yearly => NetWorthInterval.Yearly,
            _ => NetWorthInterval.Monthly,
        };
        for (var start = NetWorthPeriods.StartOfPeriod(from, grid); start <= to; start = NetWorthPeriods.AddPeriods(start, grid, 1))
        {
            var last = NetWorthPeriods.AddPeriods(start, grid, 1).AddDays(-1);
            closes.Add(last < to ? last : to);
        }

        return closes;
    }

    /// <summary>
    /// The rate in force at the end of each close day — the last step whose <c>AsOf</c> is before the next day
    /// began, and not after <paramref name="now"/>. Closes before the first step have no point.
    /// </summary>
    internal static List<ExchangeRateHistoryPoint> Sample(
        IReadOnlyList<CurrencyConversionService.RatePoint> timeline, IReadOnlyList<DateOnly> closes, DateTime now)
    {
        var points = new List<ExchangeRateHistoryPoint>(closes.Count);
        var index = -1;
        foreach (var close in closes)
        {
            var endOfDay = close.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var bound = endOfDay < now ? endOfDay : now.AddTicks(1);
            while (index + 1 < timeline.Count && timeline[index + 1].AsOf < bound)
            {
                index++;
            }

            if (index >= 0)
            {
                points.Add(new ExchangeRateHistoryPoint { Date = close, Rate = timeline[index].Rate });
            }
        }

        return points;
    }
}
