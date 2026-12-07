namespace Odyssey.Dtos.Finance;

/// <summary>How an exchange-rate history is sampled (<see cref="ExchangeRateHistoryQuery.IntervalFor"/>).</summary>
public enum ExchangeRateHistoryInterval
{
    /// <summary>One point per business day (Monday–Friday).</summary>
    Daily = 0,

    /// <summary>One point per ISO week, dated its Sunday (or the window's end).</summary>
    Weekly = 1,

    /// <summary>One point per calendar month, dated its last day (or the window's end).</summary>
    Monthly = 2,

    /// <summary>One point per calendar year, dated 31 December (or the window's end). Only ever requested.</summary>
    Yearly = 3,
}

/// <summary>
/// The response of <c>GET /api/exchange-rates/history</c>: per requested currency, the rate in force at the
/// close of each sampled period, as units of <see cref="MainCurrencyCode"/> per 1 unit of that currency.
/// </summary>
public sealed record ExchangeRateHistory
{
    public string MainCurrencyCode { get; set; } = string.Empty;

    /// <summary>The window actually charted: the request's, or from the earliest rate when it gave none.</summary>
    public DateOnly From { get; set; }

    public DateOnly To { get; set; }

    public ExchangeRateHistoryInterval Interval { get; set; }

    /// <summary>
    /// Every active currency other than the main one with a rate into it in force now, with that rate — what the
    /// chart's picker offers — ordered by code. Returned on every call, also when no code was requested.
    /// </summary>
    public List<ExchangeRateHistoryAvailable> Available { get; set; } = [];

    /// <summary>One entry per requested code (other than the main currency), in request order.</summary>
    public List<ExchangeRateHistorySeries> Series { get; set; } = [];

    /// <summary>The provider attribution; null when no fetched row exists.</summary>
    public string? Attribution { get; set; }
}

/// <summary>A currency the chart can plot, and the rate into the main currency in force now.</summary>
public sealed record ExchangeRateHistoryAvailable
{
    public string CurrencyCode { get; set; } = string.Empty;

    /// <summary>Units of the main currency per 1 unit of <see cref="CurrencyCode"/>, unrounded.</summary>
    public decimal LatestRate { get; set; }
}

/// <summary>One currency's sampled history. Empty when it had no rate into the main currency in the window.</summary>
public sealed record ExchangeRateHistorySeries
{
    public string CurrencyCode { get; set; } = string.Empty;

    public List<ExchangeRateHistoryPoint> Points { get; set; } = [];
}

/// <summary>
/// The rate in force at the end of <see cref="Date"/> (UTC): the period's last day, or the window's end for the
/// period it cuts. Unrounded, so it can carry more than 8 decimals.
/// </summary>
public sealed record ExchangeRateHistoryPoint
{
    public DateOnly Date { get; set; }

    public decimal Rate { get; set; }
}
