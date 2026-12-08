using Odyssey.Dtos.Finance;

namespace Odyssey.Core.Finance.Instruments;

/// <summary>
/// Converts an instrument close into a display currency by stepping a rate timeline: a close for trading date
/// <c>D</c> converts at the newest rate strictly before <c>D + 1 day at 00:00 Europe/Oslo</c>, matching
/// <see cref="CurrencyConversionService"/>'s exclusive bound. A missing rate is <c>null</c>, never 1:1. Shared by
/// the watchlist and the price history, so both convert one close alike.
/// </summary>
internal sealed class InstrumentRateLookup(
    string display,
    IReadOnlyDictionary<string, IReadOnlyList<CurrencyConversionService.RatePoint>>? timeline = null)
{
    public decimal? Convert(decimal amount, string currency, DateOnly date)
    {
        if (string.Equals(currency, display, StringComparison.Ordinal))
        {
            return amount;
        }

        if (timeline is null || !timeline.TryGetValue(currency, out var points) || points.Count == 0)
        {
            return null;
        }

        var bound = OsloDate.StartOfDayUtc(date.AddDays(1));
        decimal? rate = null;
        foreach (var point in points)
        {
            if (point.AsOf >= bound)
            {
                break;
            }

            rate = point.Rate;
        }

        return rate is { } r ? amount * r : null;
    }
}
