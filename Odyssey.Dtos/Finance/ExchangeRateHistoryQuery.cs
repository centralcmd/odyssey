using System.ComponentModel.DataAnnotations;

namespace Odyssey.Dtos.Finance;

/// <summary>
/// The query string of <c>GET /api/exchange-rates/history</c>, bound with <c>[FromQuery]</c>: what one unit
/// of each of <see cref="Codes"/> has been worth in <see cref="MainCurrency"/> between <see cref="From"/> and
/// <see cref="To"/>. Backs the dashboard's exchange-rate chart.
/// </summary>
/// <remarks>
/// <para>
/// A <c>sealed class</c>, following the list-query convention for query-string binding models.
/// </para>
/// <para>
/// It lives in <c>Odyssey.Dtos</c> so the client <b>shares</b> <see cref="MaxCurrencies"/> instead of restating
/// it: a table of the values asks for up to that many. The chart itself draws at most four lines (its palette),
/// a client rule that is not this cap. The chart always names its <see cref="Interval"/>; the
/// span rule (<see cref="IntervalFor"/>) is the server's default for a caller that names none.
/// </para>
/// <para>
/// The window and the cap are checked by <see cref="Validate"/>, not by data annotations, because a window
/// rule needs <c>From</c> and <c>To</c> together; the same split <see cref="NetWorthHistoryQuery"/> makes.
/// </para>
/// </remarks>
public sealed class ExchangeRateHistoryQuery
{
    /// <summary>
    /// The most currencies one request may ask for. The dashboard card's table view shows any number of
    /// currencies (the chart draws four at most); this bounds the response, which grows with every code.
    /// </summary>
    public const int MaxCurrencies = 32;

    /// <summary>The longest window, in days, sampled per business day.</summary>
    public const int MaxDailyDays = 92;

    /// <summary>The longest window, in days, sampled per week; anything longer is sampled per month.</summary>
    public const int MaxWeeklyDays = 731;

    /// <summary>
    /// The earliest <see cref="From"/> accepted. Bounds the sampled grid: without it a <c>from</c> of 0001-01-01
    /// would make about 24,000 monthly points per currency. Older than any rate the app can hold.
    /// </summary>
    public static readonly DateOnly EarliestFrom = new(1900, 1, 1);

    /// <summary>The currency every rate is expressed in. Defaults to NOK; must be an active currency.</summary>
    [StringLength(3)]
    public string? MainCurrency { get; set; }

    /// <summary>
    /// The currencies to chart, as repeated <c>codes=</c> keys. Empty is valid: the response then carries only
    /// <see cref="ExchangeRateHistory.Available"/>, for the picker.
    /// </summary>
    public List<string> Codes { get; set; } = [];

    /// <summary>Window start. Absent means the earliest rate any requested currency has.</summary>
    public DateOnly? From { get; set; }

    /// <summary>Window end; absent resolves to today (UTC). Must not be in the future.</summary>
    public DateOnly? To { get; set; }

    /// <summary>
    /// How the window is sampled — the reader's choice on the dashboard chart. Honoured whatever the window's
    /// length: <c>Daily</c> over years is allowed. The response stays bounded by the rates stored, because a day
    /// before a currency's first rate has no point; <see cref="EarliestFrom"/> only bounds the date grid sampled
    /// on the server. Absent: <see cref="IntervalFor"/> picks by span.
    /// </summary>
    [EnumDataType(typeof(ExchangeRateHistoryInterval))]
    public ExchangeRateHistoryInterval? Interval { get; set; }

    /// <summary>
    /// How a window is sampled when the request names no <see cref="Interval"/>, from its length alone: up to
    /// <see cref="MaxDailyDays"/> days per business day, up to <see cref="MaxWeeklyDays"/> per week, longer
    /// per month.
    /// </summary>
    public static ExchangeRateHistoryInterval IntervalFor(DateOnly from, DateOnly to)
    {
        var days = to.DayNumber - from.DayNumber;
        return days <= MaxDailyDays
            ? ExchangeRateHistoryInterval.Daily
            : days <= MaxWeeklyDays ? ExchangeRateHistoryInterval.Weekly : ExchangeRateHistoryInterval.Monthly;
    }

    /// <summary>
    /// The window and code rules, as <c>(field, message)</c> pairs for <c>ModelState</c>. The main-currency check
    /// is a database lookup and throws instead, as on the net-worth history.
    /// </summary>
    public IReadOnlyList<(string Field, string Message)> Validate(DateOnly today)
    {
        var errors = new List<(string, string)>();
        var to = To ?? today;

        if (To is { } requested && requested > today)
        {
            errors.Add((nameof(To), $"'to' must not be in the future; today is {today:yyyy-MM-dd} (UTC)."));
        }

        if (From is { } from && from > to)
        {
            errors.Add((nameof(From), "'from' must not be after 'to'."));
        }

        if (From is { } early && early < EarliestFrom)
        {
            errors.Add((nameof(From), $"'from' must not be before {EarliestFrom:yyyy-MM-dd}."));
        }

        var codes = NormalizedCodes();
        if (codes.Count > MaxCurrencies)
        {
            errors.Add((nameof(Codes), $"At most {MaxCurrencies} currencies can be requested at once."));
        }

        if (codes.Any(code => code.Length != 3 || !code.All(char.IsAsciiLetterUpper)))
        {
            errors.Add((nameof(Codes), "Every code must be a 3-letter ISO-4217 code."));
        }

        return errors;
    }

    /// <summary>The requested codes, trimmed, upper-cased and de-duplicated in request order.</summary>
    public List<string> NormalizedCodes() =>
        Codes
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();
}
