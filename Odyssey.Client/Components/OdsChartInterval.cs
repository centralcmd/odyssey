using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Components;

/// <summary>
/// A history chart card's resolution (DS <c>ChartInterval</c>). The first four share their numbers with
/// <see cref="ExchangeRateHistoryInterval"/>, so a kept page state reads the same either way. <see cref="Hourly"/>
/// is offered only by a card that passes it in its own Resolution options (the weather-history card, for air
/// quality); the finance cards never do.
/// </summary>
public enum OdsChartInterval
{
    Daily = 0,
    Weekly = 1,
    Monthly = 2,
    Yearly = 3,
    Hourly = 4,
}

/// <summary>The finance cards' boundary between their API's interval and the chart card's.</summary>
public static class OdsChartIntervalExtensions
{
    public static OdsChartInterval ToChartInterval(this ExchangeRateHistoryInterval interval) => interval switch
    {
        ExchangeRateHistoryInterval.Daily => OdsChartInterval.Daily,
        ExchangeRateHistoryInterval.Monthly => OdsChartInterval.Monthly,
        ExchangeRateHistoryInterval.Yearly => OdsChartInterval.Yearly,
        _ => OdsChartInterval.Weekly,
    };

    /// <summary>The finance read's interval. Hourly is never offered there; it would read as Daily.</summary>
    public static ExchangeRateHistoryInterval ToExchangeRateInterval(this OdsChartInterval interval) => interval switch
    {
        OdsChartInterval.Daily or OdsChartInterval.Hourly => ExchangeRateHistoryInterval.Daily,
        OdsChartInterval.Monthly => ExchangeRateHistoryInterval.Monthly,
        OdsChartInterval.Yearly => ExchangeRateHistoryInterval.Yearly,
        _ => ExchangeRateHistoryInterval.Weekly,
    };
}
