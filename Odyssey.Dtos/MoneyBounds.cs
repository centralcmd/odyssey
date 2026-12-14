namespace Odyssey.Dtos;

/// <summary>
/// The write-side bounds of every money amount and exchange rate a request can carry, derived from the
/// column each one is stored in (issue #240). One declaration, named by every <c>[Range]</c> that
/// guards such a column, so a request DTO can never accept a value its column cannot hold.
/// </summary>
/// <remarks>
/// <para>
/// Without these bounds a value outside the column's precision reached MariaDB and failed there
/// (error 1264, out of range) as a <c>500</c>, and a rate below half the rate column's smallest step
/// passed <c>Rate &gt; 0</c> and was stored as <c>0.00000000</c> — silently zeroing every conversion
/// through it. Both are compile-time bounds, so they belong in <c>[Range]</c> (docs/architecture/settings.md), where model
/// validation turns them into a <c>400</c> before the service runs.
/// </para>
/// <para>
/// <strong>Only magnitude is validated, never scale.</strong> The limits bound how large a value may be
/// (and, for a rate, how small); a value inside them carrying more decimal places than the column's
/// scale is accepted and rounded by the column on write. The scale constants below describe the
/// column; nothing enforces them on a request.
/// </para>
/// <para>
/// The limits are strings because <c>[Range(typeof(decimal), …)]</c> takes its limits that way — a
/// <c>decimal</c> is not a valid attribute argument. Every <c>[Range]</c> naming them must set
/// <c>ParseLimitsInInvariantCulture</c> and <c>ConvertValueInInvariantCulture</c>: the limits carry a
/// <c>.</c> separator, which a comma-decimal culture would otherwise misparse.
/// </para>
/// <para>
/// The precision/scale pairs restate the EF model's <c>[Precision]</c>/<c>HasPrecision</c>; a guard
/// test in <c>Odyssey.Api.Tests</c> reads the model and fails if either side moves without the other.
/// </para>
/// </remarks>
public static class MoneyBounds
{
    /// <summary>Precision of every money-amount column: <c>decimal(18,6)</c>.</summary>
    public const int AmountPrecision = 18;

    /// <summary>Scale of every money-amount column: <c>decimal(18,6)</c>.</summary>
    public const int AmountScale = 6;

    /// <summary>The largest magnitude a <c>decimal(18,6)</c> column holds, negated.</summary>
    public const string AmountMin = "-999999999999.999999";

    /// <summary>The largest magnitude a <c>decimal(18,6)</c> column holds.</summary>
    public const string AmountMax = "999999999999.999999";

    /// <summary>Precision of the exchange-rate column: <c>decimal(18,8)</c>.</summary>
    public const int ExchangeRatePrecision = 18;

    /// <summary>Scale of the exchange-rate column: <c>decimal(18,8)</c>.</summary>
    public const int ExchangeRateScale = 8;

    /// <summary>
    /// The smallest positive rate a <c>decimal(18,8)</c> column holds — the floor that keeps a rate from
    /// being stored as zero. A rate below it is refused. This is a floor on magnitude only: a rate at or
    /// above it with more than eight decimal places is accepted and rounded by the column to the nearest
    /// step, like every other value these bounds guard.
    /// </summary>
    public const string ExchangeRateMin = "0.00000001";

    /// <summary>The largest rate a <c>decimal(18,8)</c> column holds.</summary>
    public const string ExchangeRateMax = "9999999999.99999999";

    /// <summary>Precision of the instrument closing-price column: <c>decimal(18,8)</c>.</summary>
    public const int InstrumentPricePrecision = 18;

    /// <summary>The smallest positive instrument close a <c>decimal(18,8)</c> column holds.</summary>
    public const string InstrumentPriceMin = "0.00000001";

    /// <summary>The largest instrument close a <c>decimal(18,8)</c> column holds.</summary>
    public const string InstrumentPriceMax = "9999999999.99999999";
}
