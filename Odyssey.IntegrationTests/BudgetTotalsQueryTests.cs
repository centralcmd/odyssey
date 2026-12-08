using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Finance;
using Odyssey.Dtos.Finance;
using Odyssey.MigrationService;
using Xunit;
using ContextBudgetCategoryType = Odyssey.Context.BudgetCategoryType;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The dashboard budget card's totals on the real engine: the per-transaction tag projection in
/// <see cref="BudgetTotalsService"/> must translate on MariaDB, which the EF InMemory tier cannot prove, and the
/// figures must equal the ones the fast tier pins.
/// </summary>
[Collection(MariaDbPrivateDatabaseCollection.Name)]
public class BudgetTotalsQueryTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_budget_totals";

    [SkippableFact]
    public async Task Totals_sum_the_item_tags_in_the_base_currency_and_period_and_convert()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await RecreateAsync();

        try
        {
            var june = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);
            Guid budgetId;
            await using (var seed = NewContext())
            {
                await MigrationRunner.MigrateAsync(seed, CancellationToken.None);
                var salary = new TransactionTag { Name = "Salary" };
                var food = new TransactionTag { Name = "Food" };
                var rent = new TransactionTag { Name = "Rent" };
                var account = new Account
                {
                    Name = "Checking",
                    Description = "Daily",
                    AccountType = Odyssey.Context.AccountType.CheckingAccount,
                    CurrencyCode = "USD",
                    Opened = june.AddYears(-1),
                };
                var budget = new Budget { Name = "June", StartDate = june, EndDate = june.AddDays(29), BaseCurrencyCode = "USD" };
                seed.AddRange(salary, food, rent, account, budget);
                await seed.SaveChangesAsync();

                seed.BudgetItems.AddRange(
                    new BudgetItem { BudgetId = budget.BudgetId, TransactionTagId = salary.TransactionTagId, CategoryType = ContextBudgetCategoryType.Income, PlannedAmount = 1000 },
                    new BudgetItem { BudgetId = budget.BudgetId, TransactionTagId = food.TransactionTagId, CategoryType = ContextBudgetCategoryType.Expense, PlannedAmount = 300 },
                    new BudgetItem { BudgetId = budget.BudgetId, TransactionTagId = rent.TransactionTagId, CategoryType = ContextBudgetCategoryType.Expense, PlannedAmount = 500 });
                Transaction Txn(decimal amount, DateTime at, string currency, params TransactionTag[] tags)
                {
                    var t = new Transaction
                    {
                        Description = "t",
                        Amount = amount,
                        TimeStamp = at,
                        AccountId = account.AccountId,
                        CurrencyCode = currency,
                        Status = TransactionStatus.New,
                        StatusChangedAt = at,
                    };
                    foreach (var tag in tags)
                    {
                        t.TransactionTags.Add(tag);
                    }

                    return t;
                }

                seed.Transactions.AddRange(
                    Txn(900, june.AddDays(1), "USD", salary),
                    Txn(-120, june.AddDays(2), "USD", food),
                    Txn(-40, june.AddDays(3), "USD", food, rent),
                    Txn(-600, june.AddDays(4), "USD", rent),
                    Txn(-999, june.AddDays(5), "EUR", food),
                    Txn(-999, june.AddMonths(1), "USD", food),                                       // July 1 00:00: out
                    Txn(-1, june, "USD", food),                                                      // first instant: in
                    Txn(-2, new DateTime(2025, 6, 30, 23, 59, 59, DateTimeKind.Utc), "USD", food),   // last second: in
                    Txn(-999, june.AddSeconds(-1), "USD", food));                                    // before: out
                seed.ExchangeRates.Add(new ExchangeRate { FromCurrencyCode = "USD", ToCurrencyCode = "EUR", Rate = 0.5m, AsOf = june, CreatedAt = june });
                await seed.SaveChangesAsync();
                budgetId = budget.BudgetId;
            }

            await using var context = NewContext();
            var service = new BudgetTotalsService(context, new CurrencyConversionService(context));

            var totals = await service.GetAsync(budgetId, null);
            Assert.NotNull(totals);
            Assert.Equal(900m, totals!.ActualIncome);
            Assert.Equal(803m, totals.ActualExpenses);
            Assert.Equal(800m, totals.PlannedExpenses);

            var converted = await service.GetAsync(budgetId, "EUR");
            Assert.Equal("EUR", converted!.CurrencyCode);
            Assert.Equal(450m, converted.ActualIncome);
            Assert.Equal(401.5m, converted.ActualExpenses);
        }
        finally
        {
            await DropAsync();
        }
    }

    private async Task RecreateAsync()
    {
        await using var admin = AdminContext();
        await admin.Database.ExecuteSqlRawAsync($"DROP DATABASE IF EXISTS `{Database}`");
        await admin.Database.ExecuteSqlRawAsync($"CREATE DATABASE `{Database}`");
    }

    private async Task DropAsync()
    {
        await using var admin = AdminContext();
        await admin.Database.ExecuteSqlRawAsync($"DROP DATABASE IF EXISTS `{Database}`");
    }

    private OdysseyContext AdminContext() =>
        new(new DbContextOptionsBuilder<OdysseyContext>()
            .UseMySql(fixture.OdysseyConnectionString, ServerVersion.AutoDetect(fixture.OdysseyConnectionString))
            .Options);

    private OdysseyContext NewContext()
    {
        var connection = fixture.ConnectionStringFor(Database);
        return new OdysseyContext(new DbContextOptionsBuilder<OdysseyContext>()
            .UseMySql(connection, ServerVersion.AutoDetect(connection))
            .Options);
    }
}
