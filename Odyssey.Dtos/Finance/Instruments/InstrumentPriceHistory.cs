using System.ComponentModel.DataAnnotations;

namespace Odyssey.Dtos.Finance;

/// <summary>
/// The query string of <c>GET /api/instruments/history</c>, bound with <c>[FromQuery]</c>: what one unit of each
/// of <see cref="Ids"/> has closed at, converted into <see cref="MainCurrency"/>, between <see cref="From"/> and
/// <see cref="To"/>. Backs the dashboard's instrument-price chart.
/// </summary>
/// <remarks>
/// It shares <see cref="ExchangeRateHistoryInterval"/> and <see cref="ExchangeRateHistoryQuery.IntervalFor"/> with
/// the exchange-rate chart, so both dashboard cards sample alike, and it lives in <c>Odyssey.Dtos</c> so the client
/// names the same <see cref="MaxInstruments"/>. The window and the cap are checked by
/// <see cref="Validate"/>, as on <see cref="ExchangeRateHistoryQuery"/>; "today" is the Oslo date, the one every
/// instrument price is dated by.
/// </remarks>
public sealed class InstrumentPriceHistoryQuery
{
    /// <summary>
    /// The most instruments one request may ask for. It bounds the response, not the chart: the chart draws four lines
    /// (its palette, a client rule) and the card's table takes the rest.
    /// </summary>
    public const int MaxInstruments = 32;

    /// <summary>The currency every close is converted into. Defaults to NOK; must be an active currency.</summary>
    [StringLength(3)]
    [RegularExpression("^[A-Za-z]{3}$")]
    public string? MainCurrency { get; set; }

    /// <summary>
    /// The instruments to chart, as repeated <c>ids=</c> keys. Empty is valid: the response then carries only
    /// <see cref="InstrumentPriceHistory.Available"/>, for the picker. An id that is unknown, archived or has no
    /// price is answered with an empty series, so a selection kept from an earlier visit never fails the request.
    /// </summary>
    public List<Guid> Ids { get; set; } = [];

    /// <summary>Window start. Absent means the earliest price any requested instrument has.</summary>
    public DateOnly? From { get; set; }

    /// <summary>Window end; absent resolves to today (Oslo). Must not be in the future.</summary>
    public DateOnly? To { get; set; }

    /// <summary>How the window is sampled. Absent: <see cref="ExchangeRateHistoryQuery.IntervalFor"/> picks by span.</summary>
    [EnumDataType(typeof(ExchangeRateHistoryInterval))]
    public ExchangeRateHistoryInterval? Interval { get; set; }

    /// <summary>The window and id rules, as <c>(field, message)</c> pairs for <c>ModelState</c>.</summary>
    public IReadOnlyList<(string Field, string Message)> Validate(DateOnly today)
    {
        var errors = new List<(string, string)>();
        var to = To ?? today;

        if (To is { } requested && requested > today)
        {
            errors.Add((nameof(To), $"'to' must not be in the future; today is {today:yyyy-MM-dd} (Oslo)."));
        }

        if (From is { } from && from > to)
        {
            errors.Add((nameof(From), "'from' must not be after 'to'."));
        }

        if (From is { } early && early < ExchangeRateHistoryQuery.EarliestFrom)
        {
            errors.Add((nameof(From), $"'from' must not be before {ExchangeRateHistoryQuery.EarliestFrom:yyyy-MM-dd}."));
        }

        if (NormalizedIds().Count > MaxInstruments)
        {
            errors.Add((nameof(Ids), $"At most {MaxInstruments} instruments can be requested at once."));
        }

        return errors;
    }

    /// <summary>The requested ids, de-duplicated in request order, without the empty id.</summary>
    public List<Guid> NormalizedIds() => Ids.Where(id => id != Guid.Empty).Distinct().ToList();
}

/// <summary>
/// The response of <c>GET /api/instruments/history</c>: per requested instrument, the close in force at the end of
/// each sampled period, converted into <see cref="MainCurrencyCode"/> at the rate of that close's trading date.
/// </summary>
public sealed record InstrumentPriceHistory
{
    public string MainCurrencyCode { get; set; } = string.Empty;

    /// <summary>The window actually charted: the request's, or from the earliest price when it gave none.</summary>
    public DateOnly From { get; set; }

    public DateOnly To { get; set; }

    public ExchangeRateHistoryInterval Interval { get; set; }

    /// <summary>
    /// Every active instrument with at least one price — what the chart's picker draws from — the dashboard's
    /// (<c>ShowOnDashboard</c>) first, then by symbol. Returned on every call, also when no id was requested.
    /// </summary>
    public List<InstrumentPriceHistoryAvailable> Available { get; set; } = [];

    /// <summary>One entry per requested id, in request order.</summary>
    public List<InstrumentPriceHistorySeries> Series { get; set; } = [];

    /// <summary>The attributions of the price sources behind the plotted points, ordered; empty when none was fetched.</summary>
    public List<string> Attributions { get; set; } = [];

    /// <summary>True when any plotted point is a close entered by hand.</summary>
    public bool IncludesManual { get; set; }
}

/// <summary>An instrument the chart can offer, with its latest close in the main currency.</summary>
public sealed record InstrumentPriceHistoryAvailable
{
    public required Guid InstrumentId { get; set; }

    public required string Symbol { get; set; }

    public required string Name { get; set; }

    public InstrumentType Type { get; set; }

    public required string NativeCurrencyCode { get; set; }

    public bool ShowOnDashboard { get; set; }

    public DateOnly LatestTradingDate { get; set; }

    /// <summary>The latest close in the main currency; null when <see cref="Unconvertible"/>.</summary>
    public decimal? LatestClose { get; set; }

    /// <summary>
    /// No rate from <see cref="NativeCurrencyCode"/> into the main currency was in force on the latest trading
    /// date. The chart does not offer such an instrument, and says how many it left out. Never converted 1:1.
    /// </summary>
    public bool Unconvertible { get; set; }
}

/// <summary>One instrument's sampled history. Empty when it had no convertible close in the window.</summary>
public sealed record InstrumentPriceHistorySeries
{
    public Guid InstrumentId { get; set; }

    public List<InstrumentPriceHistoryPoint> Points { get; set; } = [];
}

/// <summary>
/// The close in force at the end of <see cref="Date"/> — the newest trading date on or before it — in the main
/// currency. Unrounded.
/// </summary>
public sealed record InstrumentPriceHistoryPoint
{
    public DateOnly Date { get; set; }

    public decimal Close { get; set; }
}
