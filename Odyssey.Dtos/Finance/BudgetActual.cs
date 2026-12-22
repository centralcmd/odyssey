namespace Odyssey.Dtos.Finance;

/// <summary>
/// How a budget item reads its tag's signed transaction sum — one rule for the server's totals and the Budgets page.
/// </summary>
public static class BudgetActual
{
    /// <summary>
    /// The actual for an item of <paramref name="category"/>: money in for income, money out for an expense. It is
    /// negative when the tag netted the other way, so an expense tag that took in more than it paid out lowers
    /// the spending instead of counting as more of it.
    /// </summary>
    public static decimal Of(BudgetCategoryType category, decimal tagSum) =>
        category == BudgetCategoryType.Income ? tagSum : -tagSum;
}
