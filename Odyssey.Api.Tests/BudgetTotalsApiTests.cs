using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;
using ContextBudgetCategoryType = Odyssey.Context.BudgetCategoryType;

namespace Odyssey.Api.Tests;

/// <summary>
/// GET /api/budgets/{id}/totals, behind the dashboard budget card. Its actuals are transaction sums, so it needs
/// transactions.read as well as budgets.read — the claim GET /{id}/transactions already asks for.
/// </summary>
public class BudgetTotalsApiTests(BudgetTotalsApiTests.Host host) : SharedApiHostTests<BudgetTotalsApiTests.Host>(host)
{
    private const string ActorUserId = "budget-totals-actor-id";

    private static readonly string[] Both = [PermissionClaims.BudgetsRead, PermissionClaims.TransactionsRead];

    private static string TotalsPath(Guid budgetId, string? currency = null) =>
        currency is null ? $"/api/budgets/{budgetId}/totals" : $"/api/budgets/{budgetId}/totals?currency={currency}";

    [Fact]
    public async Task Unauthenticated_IsUnauthorized()
    {
        await using var factory = new ApiFactory(permissions: null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(TotalsPath(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(PermissionClaims.BudgetsRead)]
    [InlineData(PermissionClaims.TransactionsRead)]
    public async Task OneClaimOfTheTwo_IsForbidden(string claim)
    {
        var factory = Factory.ForCaller([claim]);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(TotalsPath(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task BothClaims_AnUnknownBudget_IsNotFound()
    {
        var factory = Factory.ForCaller(Both);
        await EnsureDatabaseAsync(factory);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(TotalsPath(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task BothClaims_ReturnsThePlannedAndActualTotals()
    {
        var factory = Factory.ForCaller(Both);
        await EnsureDatabaseAsync(factory);
        var budgetId = await SeedBudgetAsync(factory);
        using var client = factory.CreateClient();

        var totals = await client.GetFromJsonAsync<BudgetTotals>(TotalsPath(budgetId));

        Assert.NotNull(totals);
        Assert.Equal(budgetId, totals!.BudgetId);
        Assert.Equal("USD", totals.CurrencyCode);
        Assert.Equal(2, totals.ItemCount);
        Assert.Equal(1000m, totals.PlannedIncome);
        Assert.Equal(400m, totals.ActualIncome);
        Assert.Equal(300m, totals.PlannedExpenses);
        Assert.Equal(75m, totals.ActualExpenses);
    }

    [Fact]
    public async Task ACurrencyWithoutARate_StaysInTheBaseCurrency()
    {
        var factory = Factory.ForCaller(Both);
        await EnsureDatabaseAsync(factory);
        var budgetId = await SeedBudgetAsync(factory);
        await RemoveRatesInvolvingAsync(factory, "ISK");
        using var client = factory.CreateClient();

        var totals = await client.GetFromJsonAsync<BudgetTotals>(TotalsPath(budgetId, "ISK"));

        Assert.True(totals!.RateMissing);
        Assert.Equal("USD", totals.CurrencyCode);
    }

    [Fact]
    public async Task AnUnsupportedCurrency_IsBadRequest()
    {
        var factory = Factory.ForCaller(Both);
        await EnsureDatabaseAsync(factory);
        var budgetId = await SeedBudgetAsync(factory);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(TotalsPath(budgetId, "XQQ"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<Guid> SeedBudgetAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        var june = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var salary = new TransactionTag { Name = $"Salary {Guid.NewGuid():N}" };
        var food = new TransactionTag { Name = $"Food {Guid.NewGuid():N}" };
        var account = new Account
        {
            Name = "Checking",
            Description = "Daily",
            AccountType = Odyssey.Context.AccountType.CheckingAccount,
            CurrencyCode = "USD",
            Opened = june.AddYears(-1),
        };
        var budget = new Budget { Name = "June", StartDate = june, EndDate = june.AddDays(29), BaseCurrencyCode = "USD" };
        context.AddRange(salary, food, account, budget);
        await context.SaveChangesAsync();

        context.BudgetItems.AddRange(
            new BudgetItem { BudgetId = budget.BudgetId, TransactionTagId = salary.TransactionTagId, CategoryType = ContextBudgetCategoryType.Income, PlannedAmount = 1000 },
            new BudgetItem { BudgetId = budget.BudgetId, TransactionTagId = food.TransactionTagId, CategoryType = ContextBudgetCategoryType.Expense, PlannedAmount = 300 });
        context.Transactions.AddRange(
            new Transaction
            {
                Description = "Pay",
                Amount = 400,
                TimeStamp = june.AddDays(2),
                AccountId = account.AccountId,
                CurrencyCode = "USD",
                Status = TransactionStatus.New,
                StatusChangedAt = june,
                TransactionTags = { salary },
            },
            new Transaction
            {
                Description = "Groceries",
                Amount = -75,
                TimeStamp = june.AddDays(3),
                AccountId = account.AccountId,
                CurrencyCode = "USD",
                Status = TransactionStatus.New,
                StatusChangedAt = june,
                TransactionTags = { food },
            });
        await context.SaveChangesAsync();
        return budget.BudgetId;
    }

    [Fact]
    public async Task ACurrencyCodeLongerThanThree_IsBadRequest()
    {
        var factory = Factory.ForCaller(Both);
        await EnsureDatabaseAsync(factory);
        var budgetId = await SeedBudgetAsync(factory);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(TotalsPath(budgetId, "EURO"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // The host is shared, so a missing-rate test removes every rate that could reach the code (directly, inverted
    // or through the NOK hop) rather than assume no other test seeded one.
    private static async Task RemoveRatesInvolvingAsync(WebApplicationFactory<Program> factory, string currency)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        context.ExchangeRates.RemoveRange(context.ExchangeRates.Where(r => r.FromCurrencyCode == currency || r.ToCurrencyCode == currency));
        await context.SaveChangesAsync();
    }

    private static async Task EnsureDatabaseAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<OdysseyContext>().Database.EnsureCreatedAsync();
    }

    /// <summary>The class's shared host: every test sets its own caller (<see cref="SharedApiHostClients"/>).</summary>
    public sealed class Host() : ApiFactory([]);

    public class ApiFactory(IReadOnlyCollection<string>? permissions)
        : OdysseyApiFactory(permissions, ActorUserId);
}
