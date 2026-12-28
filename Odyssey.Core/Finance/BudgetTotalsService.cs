using Odyssey.Context;
using Odyssey.Dtos.Finance;
using Microsoft.EntityFrameworkCore;

namespace Odyssey.Core.Finance;

/// <summary>
/// A budget's planned and actual totals, optionally converted into another currency (the dashboard
/// budget card). The actuals follow <see cref="BudgetService.GetTransactions"/> exactly: per item tag,
/// the signed sum of the transactions in the budget's base currency and period that carry the tag; an
/// income item contributes its tag's sum, an expense item that sum negated (<see cref="BudgetActual"/>),
/// and two items on one tag both count it — the figures the Budgets page shows for the same budget.
/// </summary>
public class BudgetTotalsService(OdysseyContext context, CurrencyConversionService conversion)
{
    /// <summary>
    /// The totals of <paramref name="budgetId"/>, or <c>null</c> when it does not exist. A
    /// <paramref name="currencyCode"/> other than the base converts every amount at the latest rate; an
    /// unsupported or archived code is a <see cref="DomainValidationException"/>; a missing rate leaves
    /// the amounts in the base currency and says so with <see cref="BudgetTotals.RateMissing"/>.
    /// </summary>
    public async Task<BudgetTotals?> GetAsync(Guid budgetId, string? currencyCode, CancellationToken cancellationToken = default)
    {
        string? target = null;
        if (!string.IsNullOrWhiteSpace(currencyCode))
        {
            target = CurrencyValidationService.Normalize(currencyCode);
            await CurrencyValidationService.EnsureSupportedAndActive(context, target, "currency", cancellationToken);
        }

        var budget = await context.Budgets
            .AsNoTracking()
            .Where(b => b.BudgetId == budgetId)
            .Select(b => new
            {
                b.BaseCurrencyCode,
                b.StartDate,
                b.EndDate,
                Items = b.BudgetItems.Select(i => new { i.TransactionTagId, i.CategoryType, i.PlannedAmount }).ToList(),
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (budget is null)
        {
            return null;
        }

        var tagIds = budget.Items.Select(i => i.TransactionTagId).Distinct().ToList();
        var (periodStart, periodEndExclusive) = PeriodBounds.Of(budget.StartDate, budget.EndDate);
        var rows = tagIds.Count == 0
            ? []
            : await context.Transactions
                .AsNoTracking()
                .WherePosted()
                .Where(t => t.CurrencyCode == budget.BaseCurrencyCode)
                .Where(t => t.TimeStamp >= periodStart && t.TimeStamp < periodEndExclusive)
                .Where(t => t.TransactionTags.Any(tag => tagIds.Contains(tag.TransactionTagId)))
                .Select(t => new
                {
                    t.Amount,
                    TagIds = t.TransactionTags
                        .Where(tag => tagIds.Contains(tag.TransactionTagId))
                        .Select(tag => tag.TransactionTagId)
                        .ToList(),
                })
                .ToListAsync(cancellationToken);

        var sumByTag = new Dictionary<Guid, decimal>();
        foreach (var row in rows)
        {
            foreach (var tagId in row.TagIds)
            {
                sumByTag[tagId] = sumByTag.GetValueOrDefault(tagId) + row.Amount;
            }
        }

        decimal plannedIncome = 0, actualIncome = 0, plannedExpenses = 0, actualExpenses = 0;
        foreach (var item in budget.Items)
        {
            var tagSum = sumByTag.GetValueOrDefault(item.TransactionTagId);
            if (item.CategoryType == Odyssey.Context.BudgetCategoryType.Income)
            {
                plannedIncome += item.PlannedAmount;
                actualIncome += BudgetActual.Of(Odyssey.Dtos.Finance.BudgetCategoryType.Income, tagSum);
            }
            else
            {
                plannedExpenses += item.PlannedAmount;
                actualExpenses += BudgetActual.Of(Odyssey.Dtos.Finance.BudgetCategoryType.Expense, tagSum);
            }
        }

        var baseCode = budget.BaseCurrencyCode;
        var shownCode = baseCode;
        var rate = 1m;
        var rateMissing = false;
        if (target is not null && !string.Equals(target, baseCode, StringComparison.Ordinal))
        {
            var rates = await conversion.GetLatestRatesToAsync(target, [baseCode], cancellationToken: cancellationToken);
            if (rates.TryGetValue(baseCode, out var found))
            {
                rate = found;
                shownCode = target;
            }
            else
            {
                rateMissing = true;
            }
        }

        return new BudgetTotals
        {
            BudgetId = budgetId,
            BaseCurrencyCode = baseCode,
            CurrencyCode = shownCode,
            RateMissing = rateMissing,
            ItemCount = budget.Items.Count,
            PlannedIncome = plannedIncome * rate,
            ActualIncome = actualIncome * rate,
            PlannedExpenses = plannedExpenses * rate,
            ActualExpenses = actualExpenses * rate,
        };
    }
}
