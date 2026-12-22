using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>The Budgets page's own roll-ups over a budget's report: the Actual balance tile and the expense donut's total.</summary>
public class BudgetsPageActualsTests
{
    private static readonly Guid BudgetId = Guid.NewGuid();

    [Fact]
    public async Task An_expense_tag_that_netted_positive_raises_the_actual_balance()
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.BudgetsRead, PermissionClaims.TransactionsRead);
        var cache = new Mock<IReferenceDataCache> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        cache.Setup(c => c.TransactionTagsLoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReferenceDataLoad<ExistingTransactionTag>([], Failed: false));
        ctx.Services.AddSingleton(cache.Object);

        // Salary 1000 in; Rent 500 out; Refunds 200 in and 50 out, so 150 in on an expense item.
        var salary = Item("Salary", BudgetCategoryType.Income, 1000m);
        var rent = Item("Rent", BudgetCategoryType.Expense, 500m);
        var refunds = Item("Refunds", BudgetCategoryType.Expense, 50m);
        var budget = new ExistingBudget
        {
            BudgetId = BudgetId,
            Name = "Household",
            StartDate = new DateTime(2026, 1, 1),
            EndDate = new DateTime(2026, 12, 31),
            BaseCurrencyCode = "NOK",
            Archived = null,
            BudgetItems = [salary, rent, refunds],
        };
        var api = new Mock<IBudgetsApiClient> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        api.Setup(b => b.ListAsync(
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<PagedResult<ExistingBudget>>.Success(
                new PagedResult<ExistingBudget> { Items = [budget], TotalCount = 1, Offset = 0, Limit = 25 }, HttpStatusCode.OK));
        api.Setup(b => b.GetReportAsync(BudgetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<BudgetReport>.Success(new BudgetReport
            {
                CurrencyCode = "NOK",
                ExistingTransactionReport = [Sum(salary, 1000m), Sum(rent, -500m), Sum(refunds, 150m)],
            }, HttpStatusCode.OK));
        ctx.Services.AddSingleton(api.Object);

        var cut = ctx.Render<DialogProvidersHost>(p => p.AddChildContent<BudgetsPage>());
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<OdsRecordCard>()));
        var card = cut.FindComponent<OdsRecordCard>();
        await cut.InvokeAsync(() => card.Instance.OnToggle.InvokeAsync(true));

        cut.WaitForAssertion(() =>
        {
            var tile = cut.FindComponents<OdsInfoTile>().Single(t => t.Instance.Label == "Actual balance");
            Assert.Contains(OdsMoney.Format(650m, "NOK"), tile.Markup, StringComparison.Ordinal);
            Assert.Contains("ahead of plan", tile.Markup, StringComparison.Ordinal);
        });
        var expenses = cut.FindComponents<BudgetDonutPair>().Single(d => !d.Instance.Income);
        Assert.Equal(OdsMoney.Format(350m, "NOK"), expenses.FindAll(".odc-donut-total-amt")[1].TextContent);
    }

    private static ExistingTransactionReport Sum(ExistingBudgetItem item, decimal sum) =>
        new() { ExistingTransactionTag = item.Tag, Sum = sum };

    private static ExistingBudgetItem Item(string tag, BudgetCategoryType category, decimal planned)
    {
        var id = Guid.NewGuid();
        return new ExistingBudgetItem
        {
            BudgetItemId = Guid.NewGuid(),
            BudgetId = BudgetId,
            CategoryType = category,
            PlannedAmount = planned,
            TransactionTagId = id,
            Tag = new ExistingTransactionTag { TransactionTagId = id, Name = tag, Archived = null },
        };
    }
}
