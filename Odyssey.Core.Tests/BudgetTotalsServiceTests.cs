using Odyssey.Context;
using Odyssey.Core.Finance;
using Odyssey.Dtos.Finance;
using Xunit;
using ContextAccountType = Odyssey.Context.AccountType;
using ContextBudgetCategoryType = Odyssey.Context.BudgetCategoryType;

namespace Odyssey.Core.Tests;

/// <summary>
/// The dashboard budget card's totals: the same actuals the Budgets page derives from a budget's report, and
/// the conversion into a requested currency.
/// </summary>
public class BudgetTotalsServiceTests
{
    private static readonly DateTime June = new(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private sealed record Seeded(Budget Budget, TransactionTag Salary, TransactionTag Food, TransactionTag Rent, Account Account);

    private static async Task<Seeded> SeedAsync(OdysseyContext context, string baseCurrency = "USD")
    {
        var salary = new TransactionTag { Name = "Salary" };
        var food = new TransactionTag { Name = "Food" };
        var rent = new TransactionTag { Name = "Rent" };
        context.TransactionTags.AddRange(salary, food, rent);
        var account = new Account
        {
            Name = "Checking",
            Description = "Daily",
            AccountType = ContextAccountType.CheckingAccount,
            CurrencyCode = baseCurrency,
            Opened = June.AddYears(-1),
        };
        context.Accounts.Add(account);
        var budget = new Budget
        {
            Name = "June",
            StartDate = June,
            EndDate = new DateTime(2025, 6, 30, 0, 0, 0, DateTimeKind.Utc),
            BaseCurrencyCode = baseCurrency,
        };
        context.Budgets.Add(budget);
        await context.SaveChangesAsync();

        context.BudgetItems.AddRange(
            new BudgetItem { BudgetId = budget.BudgetId, TransactionTagId = salary.TransactionTagId, CategoryType = ContextBudgetCategoryType.Income, PlannedAmount = 1000 },
            new BudgetItem { BudgetId = budget.BudgetId, TransactionTagId = food.TransactionTagId, CategoryType = ContextBudgetCategoryType.Expense, PlannedAmount = 300 },
            new BudgetItem { BudgetId = budget.BudgetId, TransactionTagId = rent.TransactionTagId, CategoryType = ContextBudgetCategoryType.Expense, PlannedAmount = 500 });
        await context.SaveChangesAsync();
        return new Seeded(budget, salary, food, rent, account);
    }

    private static Transaction Txn(Seeded s, decimal amount, DateTime at, string currency, params TransactionTag[] tags)
    {
        var transaction = new Transaction
        {
            Description = "t",
            Amount = amount,
            TimeStamp = at,
            AccountId = s.Account.AccountId,
            CurrencyCode = currency,
            Status = TransactionStatus.New,
            StatusChangedAt = at,
        };
        foreach (var tag in tags)
        {
            transaction.TransactionTags.Add(tag);
        }

        return transaction;
    }

    [Fact]
    public async Task GetAsync_SumsPlannedAndActualsLikeTheBudgetsPage()
    {
        await using var context = TestContextFactory.Create();
        var s = await SeedAsync(context);
        context.Transactions.AddRange(
            Txn(s, 900, June.AddDays(1), "USD", s.Salary),
            Txn(s, -120, June.AddDays(2), "USD", s.Food),
            Txn(s, -40, June.AddDays(3), "USD", s.Food, s.Rent),       // counts under both tags
            Txn(s, -600, June.AddDays(4), "USD", s.Rent),
            Txn(s, -999, June.AddDays(5), "EUR", s.Food),              // other currency: excluded
            Txn(s, -999, June.AddMonths(1), "USD", s.Food),            // after the period: excluded
            Txn(s, -999, June.AddDays(-1), "USD", s.Food));            // before the period: excluded
        await context.SaveChangesAsync();

        var totals = await new BudgetTotalsService(context, new CurrencyConversionService(context)).GetAsync(s.Budget.BudgetId, null);

        Assert.NotNull(totals);
        Assert.Equal("USD", totals!.BaseCurrencyCode);
        Assert.Equal("USD", totals.CurrencyCode);
        Assert.False(totals.RateMissing);
        Assert.Equal(3, totals.ItemCount);
        Assert.Equal(1000m, totals.PlannedIncome);
        Assert.Equal(900m, totals.ActualIncome);
        Assert.Equal(800m, totals.PlannedExpenses);
        Assert.Equal(160m + 640m, totals.ActualExpenses);
    }

    [Fact]
    public async Task GetAsync_TheBudgetEndDayCounts()
    {
        await using var context = TestContextFactory.Create();
        var s = await SeedAsync(context);
        context.Transactions.Add(Txn(s, -10, new DateTime(2025, 6, 30, 23, 0, 0, DateTimeKind.Utc), "USD", s.Food));
        await context.SaveChangesAsync();

        var totals = await new BudgetTotalsService(context, new CurrencyConversionService(context)).GetAsync(s.Budget.BudgetId, null);

        Assert.Equal(10m, totals!.ActualExpenses);
    }

    [Fact]
    public async Task GetAsync_ConvertsEveryAmountAtTheLatestRate()
    {
        await using var context = TestContextFactory.Create();
        var s = await SeedAsync(context);
        context.Transactions.Add(Txn(s, 900, June.AddDays(1), "USD", s.Salary));
        context.ExchangeRates.Add(new ExchangeRate { FromCurrencyCode = "USD", ToCurrencyCode = "EUR", Rate = 0.5m, AsOf = June, CreatedAt = June });
        await context.SaveChangesAsync();

        var totals = await new BudgetTotalsService(context, new CurrencyConversionService(context)).GetAsync(s.Budget.BudgetId, "eur");

        Assert.Equal("EUR", totals!.CurrencyCode);
        Assert.Equal("USD", totals.BaseCurrencyCode);
        Assert.False(totals.RateMissing);
        Assert.Equal(500m, totals.PlannedIncome);
        Assert.Equal(450m, totals.ActualIncome);
        Assert.Equal(400m, totals.PlannedExpenses);
    }

    [Fact]
    public async Task GetAsync_WithoutARate_StaysInTheBaseCurrencyAndSaysSo()
    {
        await using var context = TestContextFactory.Create();
        var s = await SeedAsync(context);

        var totals = await new BudgetTotalsService(context, new CurrencyConversionService(context)).GetAsync(s.Budget.BudgetId, "SEK");

        Assert.True(totals!.RateMissing);
        Assert.Equal("USD", totals.CurrencyCode);
        Assert.Equal(1000m, totals.PlannedIncome);
    }

    [Fact]
    public async Task GetAsync_TheBaseCurrencyRequested_IsNotAConversion()
    {
        await using var context = TestContextFactory.Create();
        var s = await SeedAsync(context);

        var totals = await new BudgetTotalsService(context, new CurrencyConversionService(context)).GetAsync(s.Budget.BudgetId, "USD");

        Assert.False(totals!.RateMissing);
        Assert.Equal("USD", totals.CurrencyCode);
    }

    [Theory]
    [InlineData("XYZ")]
    [InlineData("dollars")]
    public async Task GetAsync_AnUnsupportedCurrency_IsRejected(string currency)
    {
        await using var context = TestContextFactory.Create();
        var s = await SeedAsync(context);

        await Assert.ThrowsAsync<DomainValidationException>(() =>
            new BudgetTotalsService(context, new CurrencyConversionService(context)).GetAsync(s.Budget.BudgetId, currency));
    }

    [Fact]
    public async Task GetAsync_AnUnknownBudget_IsNull()
    {
        await using var context = TestContextFactory.Create();

        var totals = await new BudgetTotalsService(context, new CurrencyConversionService(context)).GetAsync(Guid.NewGuid(), null);

        Assert.Null(totals);
    }

    [Fact]
    public async Task GetAsync_ABudgetWithoutItems_HasZeroTotals()
    {
        await using var context = TestContextFactory.Create();
        var budget = new Budget { Name = "Empty", StartDate = June, EndDate = June.AddDays(29), BaseCurrencyCode = "USD" };
        context.Budgets.Add(budget);
        await context.SaveChangesAsync();

        var totals = await new BudgetTotalsService(context, new CurrencyConversionService(context)).GetAsync(budget.BudgetId, null);

        Assert.Equal(0, totals!.ItemCount);
        Assert.Equal(0m, totals.PlannedIncome + totals.ActualIncome + totals.PlannedExpenses + totals.ActualExpenses);
    }
}
