using Odyssey.Client.Components;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>The dashboard budget card's persisted picks (<see cref="DashboardBudgetCard.PageStateKey"/>).</summary>
public sealed class DashboardBudgetPageState
{
    /// <summary>The budget the reader picked; null follows the default.</summary>
    public Guid? BudgetId { get; set; }

    /// <summary>The currency the totals are shown in; null follows each budget's base currency.</summary>
    public string? CurrencyCode { get; set; }
}

/// <summary>
/// The dashboard budget card's choices (Odyssey Design System · Dashboard.jsx · BudgetCard), kept out of the
/// component so they can be tested without rendering it.
/// </summary>
internal static class DashboardBudget
{
    /// <summary>The picker's value for "follow the default", which is no budget id.</summary>
    internal const string DefaultValue = "default";

    /// <summary>
    /// The default budget: the active budget whose period covers <paramref name="today"/> (the latest-starting,
    /// if several do), else the latest-starting active budget; null when there is no active budget.
    /// </summary>
    internal static ExistingBudget? Default(IEnumerable<ExistingBudget> budgets, DateTime today)
    {
        var active = budgets
            .Where(b => b.Archived is null)
            .OrderByDescending(b => b.StartDate)
            .ThenBy(b => b.BudgetId)
            .ToList();
        var day = today.Date;
        return active.FirstOrDefault(b => b.StartDate.Date <= day && day <= b.EndDate.Date) ?? active.FirstOrDefault();
    }

    /// <summary>The kept pick, when it still exists; a deleted one falls back to the default. An archived one stays.</summary>
    internal static ExistingBudget? Picked(IEnumerable<ExistingBudget> budgets, Guid? keptId) =>
        keptId is { } id ? budgets.FirstOrDefault(b => b.BudgetId == id) : null;

    /// <summary>"Jan 01, 2026 – Dec 31, 2026", as the Budgets page writes a date.</summary>
    internal static string Period(ExistingBudget budget) =>
        $"{OdsDates.Long(budget.StartDate)} – {OdsDates.Long(budget.EndDate)}";

    /// <summary>
    /// The picker's list: the default first, labelled with the budget it resolves to and the note "Default", then
    /// the other active budgets newest start first, each noted with its period, plus an archived pick so it stays
    /// listed (noted "Archived").
    /// </summary>
    internal static IReadOnlyList<OdsOption> Options(IEnumerable<ExistingBudget> budgets, ExistingBudget? fallback, ExistingBudget? picked)
    {
        var options = new List<OdsOption>();
        if (fallback is not null)
        {
            options.Add(new OdsOption(DefaultValue, fallback.Name) { Note = "Default" });
        }

        options.AddRange(budgets
            .Where(b => (b.Archived is null || b.BudgetId == picked?.BudgetId) && b.BudgetId != fallback?.BudgetId)
            .OrderByDescending(b => b.StartDate)
            .ThenBy(b => b.BudgetId)
            .Select(b => new OdsOption(b.BudgetId.ToString(), b.Name) { Note = b.Archived is null ? Period(b) : "Archived" }));
        return options;
    }

    /// <summary>
    /// What a row's status line says: "{n} % of plan", "Over by {amount}" (expenses) or "Above plan by {amount}"
    /// (income), "Net income of {amount}" (expenses) or "Net expense of {amount}" (income) for a negative actual, or
    /// "Nothing planned". Never colour or the bar alone.
    /// </summary>
    internal static string Status(bool income, decimal actual, decimal planned, Func<decimal, string> money)
    {
        if (actual < 0)
        {
            return $"{(income ? "Net expense" : "Net income")} of {money(-actual)}";
        }

        if (planned <= 0)
        {
            return "Nothing planned";
        }

        if (actual > planned)
        {
            return income ? $"Above plan by {money(actual - planned)}" : $"Over by {money(actual - planned)}";
        }

        return $"{Math.Round(actual / planned * 100, MidpointRounding.AwayFromZero):0} % of plan";
    }

    /// <summary>The bar's fill, the actual's share of plan, capped at 100.</summary>
    internal static double Fill(decimal actual, decimal planned) =>
        planned > 0 ? Math.Clamp((double)(actual / planned) * 100, 0, 100) : 0;

    /// <summary>The ⓘ tooltip's currency line.</summary>
    internal static string CurrencyLine(BudgetTotals totals) =>
        string.Equals(totals.CurrencyCode, totals.BaseCurrencyCode, StringComparison.OrdinalIgnoreCase)
            ? $"Amounts in {totals.BaseCurrencyCode}, the budget's base currency"
            : $"Amounts in {totals.CurrencyCode}, converted from {totals.BaseCurrencyCode} at the latest rates";
}
