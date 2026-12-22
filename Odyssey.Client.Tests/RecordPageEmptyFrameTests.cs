using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The page half of <see cref="RecordSectionEmptyFrameTests"/>: a host page puts no frame of its own around a section,
/// so an open record with nothing in it shows plain lines.
/// </summary>
public sealed class RecordPageEmptyFrameTests : IAsyncLifetime
{
    static RecordPageEmptyFrameTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private readonly BunitContext ctx = PageTestContext.Create(
        PermissionClaims.AccountsRead, PermissionClaims.BudgetsRead, PermissionClaims.TaxesRead,
        PermissionClaims.TransactionsRead, PermissionClaims.FilesRead);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ctx.DisposeAsync();

    [Fact]
    public void Accounts()
    {
        var limits = new Mock<IAccountLimitsCache>();
        limits.Setup(l => l.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(AccountLimitsCache.Fallback);
        ctx.Services.AddSingleton(limits.Object);
        Serve<IAccountsApiClient, List<ExistingAccount>>(
        [
            new()
            {
                AccountId = Guid.NewGuid(),
                Name = "Savings",
                Description = "",
                Opened = new DateTime(2026, 1, 1),
            },
        ]);

        AssertPlain<AccountsPage>("No files attached to this account yet.", "No transactions recorded for this account yet.");
    }

    [Fact]
    public void Budgets()
    {
        Serve<IBudgetsApiClient, PagedResult<ExistingBudget>>(Page(new ExistingBudget
        {
            BudgetId = Guid.NewGuid(),
            Name = "Spring",
            StartDate = new DateTime(2026, 3, 1),
            EndDate = new DateTime(2026, 5, 31),
            Archived = null,
        }));

        AssertPlain<BudgetsPage>("No transactions fall within this budget's period yet.");
    }

    [Fact]
    public void Tax_statements()
    {
        Serve<ITaxStatementsApiClient, PagedResult<ExistingTaxStatement>>(Page(new ExistingTaxStatement
        {
            TaxStatementId = Guid.NewGuid(),
            Name = "Tax 2025",
            FiscalYear = 2025,
            StartDate = new DateTime(2025, 1, 1),
            EndDate = new DateTime(2025, 12, 31),
        }));

        AssertPlain<TaxStatementsPage>("No documents attached yet");
    }

    /// <summary>Opens the page's one record and checks each line's ancestors, up to the record body, for a frame.</summary>
    private void AssertPlain<TPage>(params string[] emptyTexts)
        where TPage : IComponent
    {
        var cut = ctx.Render<DialogProvidersHost>(h => h.AddChildContent<TPage>());
        cut.WaitForAssertion(() => cut.Find(".odc-record button[aria-expanded]"));
        cut.Find(".odc-record button[aria-expanded]").Click();

        cut.WaitForAssertion(() =>
        {
            foreach (var text in emptyTexts)
            {
                var line = cut.FindAll(".odc-record-body .odc-empty.line")
                    .Single(l => l.TextContent.Contains(text, StringComparison.Ordinal));
                for (var parent = line.ParentElement!; !parent.ClassList.Contains("odc-record-body"); parent = parent.ParentElement!)
                {
                    Assert.DoesNotContain(parent.ClassList, c => c.Contains("frame", StringComparison.Ordinal));
                }
            }
        });
    }

    private static PagedResult<T> Page<T>(T item) => new() { Items = [item], Offset = 0, Limit = 25, TotalCount = 1 };

    /// <summary>An auto-mock of the client whose list reads answer <paramref name="value"/>; every other read is an empty success.</summary>
    private void Serve<TClient, TValue>(TValue value)
        where TClient : class =>
        ctx.Services.AddSingleton(new Mock<TClient> { DefaultValueProvider = new Answers<TValue>(value) }.Object);

    private sealed class Answers<TValue>(TValue value) : PageTestContext.EmptySuccess
    {
        protected override object GetDefaultValue(Type type, Mock mock) =>
            type == typeof(Task<ApiResult<TValue>>)
                ? Task.FromResult(ApiResult<TValue>.Success(value, HttpStatusCode.OK))
                : base.GetDefaultValue(type, mock);
    }
}
