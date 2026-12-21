using System.ComponentModel.DataAnnotations;

namespace Odyssey.Dtos.Finance;

/// <summary>
/// One budget's planned and actual totals (the dashboard budget card): planned income and expenses
/// summed over its items, against the actuals its item tags have collected in its period — the same
/// numbers the Budgets page derives from <see cref="BudgetReport"/>, without shipping every transaction.
/// </summary>
/// <remarks>
/// The amounts are in <see cref="CurrencyCode"/>: the requested currency, converted from the budget's
/// base currency at the latest rate, or the base currency itself when none was requested or
/// <see cref="RateMissing"/> says no rate exists. Actual expenses are
/// money out less money in, so they are negative when more came back than was spent (<see cref="BudgetActual"/>).
/// </remarks>
public sealed record BudgetTotals
{
    public required Guid BudgetId { get; set; }

    [StringLength(3)]
    public required string BaseCurrencyCode { get; set; }

    /// <summary>The currency every amount here is in.</summary>
    [StringLength(3)]
    public required string CurrencyCode { get; set; }

    /// <summary>
    /// True when a currency other than the base was requested and no rate from the base to it exists:
    /// the amounts are then in the base currency.
    /// </summary>
    public bool RateMissing { get; set; }

    public int ItemCount { get; set; }

    public decimal PlannedIncome { get; set; }

    public decimal ActualIncome { get; set; }

    public decimal PlannedExpenses { get; set; }

    public decimal ActualExpenses { get; set; }
}
