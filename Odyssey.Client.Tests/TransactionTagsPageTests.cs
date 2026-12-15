using System.Net;
using System.Text.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// A transaction tag in use refuses delete with <c>409 transaction-tag-in-use</c> and one count per blocker class
/// (design system TransactionTags.jsx · <c>blockers</c>): the page opens the blocked dialog with one clause per class
/// instead of a toast.
/// </summary>
public class TransactionTagsPageTests
{
    private static readonly string[] AllTagClaims =
    [
        PermissionClaims.TransactionTagsRead, PermissionClaims.TransactionTagsCreate, PermissionClaims.TransactionTagsUpdate,
        PermissionClaims.TransactionTagsDelete,
    ];

    private static readonly ExistingTransactionTag Groceries = new() { TransactionTagId = Guid.NewGuid(), Name = "Groceries", Archived = null };

    private static ApiProblem InUse(
        int budgetItems = 0,
        int accounts = 0,
        int contracts = 0,
        int properties = 0,
        int transactions = 0,
        string code = TransactionTagDeleteBlocked.InUseCode) => new()
        {
            Status = 409,
            Detail = "This tag is used on 2 transactions. Remove it from those transactions first.",
            Code = code,
            Extensions = new Dictionary<string, JsonElement>
            {
                [TransactionTagDeleteBlocked.BudgetItemCountExtension] = JsonSerializer.SerializeToElement(budgetItems),
                [TransactionTagDeleteBlocked.AccountCountExtension] = JsonSerializer.SerializeToElement(accounts),
                [TransactionTagDeleteBlocked.ContractCountExtension] = JsonSerializer.SerializeToElement(contracts),
                [TransactionTagDeleteBlocked.PropertyCountExtension] = JsonSerializer.SerializeToElement(properties),
                [TransactionTagDeleteBlocked.TransactionCountExtension] = JsonSerializer.SerializeToElement(transactions),
            },
        };

    [Fact]
    public void Every_blocking_class_becomes_its_own_clause_in_the_servers_order()
    {
        var clauses = OdsTagAdmin<ExistingTransactionTag>.BlockedClausesOf(
            ApiResult.Failure(HttpStatusCode.Conflict, InUse(budgetItems: 2, accounts: 1, contracts: 3, properties: 1, transactions: 4)),
            TransactionTagVisuals.TagDeleteBlockedClauses);

        Assert.Equal(
            [
                "2 budget items plan for this tag.",
                "This tag is a smart tag on 1 account. Remove it there first.",
                "This tag is a smart tag on 3 contracts.",
                "This tag is a smart tag on 1 property. Remove it there first.",
                "This tag is used on 4 transactions. Remove it from those transactions first.",
            ],
            clauses);
    }

    [Fact]
    public void Singular_counts_read_as_singular() =>
        Assert.Equal(
            [
                "1 budget item plans for this tag.",
                "This tag is a smart tag on 1 contract.",
                "This tag is used on 1 transaction. Remove it from those transactions first.",
            ],
            TransactionTagVisuals.TagDeleteBlockedClauses(InUse(budgetItems: 1, contracts: 1, transactions: 1)));

    [Fact]
    public void A_zero_count_adds_no_clause() =>
        Assert.Equal(
            ["This tag is a smart tag on 2 properties. Remove it there first."],
            TransactionTagVisuals.TagDeleteBlockedClauses(InUse(properties: 2)));

    [Fact]
    public void Another_conflict_all_zero_counts_or_no_extensions_is_no_clause_so_the_delete_toasts()
    {
        Assert.Null(OdsTagAdmin<ExistingTransactionTag>.BlockedClausesOf(
            ApiResult.Failure(HttpStatusCode.Conflict, InUse(transactions: 2, code: "something-else")), TransactionTagVisuals.TagDeleteBlockedClauses));
        Assert.Null(OdsTagAdmin<ExistingTransactionTag>.BlockedClausesOf(
            ApiResult.Failure(HttpStatusCode.Conflict, InUse()), TransactionTagVisuals.TagDeleteBlockedClauses));
        Assert.Null(OdsTagAdmin<ExistingTransactionTag>.BlockedClausesOf(
            ApiResult.Failure(HttpStatusCode.UnprocessableEntity, InUse(transactions: 2)), TransactionTagVisuals.TagDeleteBlockedClauses));
        Assert.Null(TransactionTagVisuals.TagDeleteBlockedClauses(
            new ApiProblem { Status = 409, Code = TransactionTagDeleteBlocked.InUseCode }));
    }

    [Theory]
    [InlineData("\"3\"")]
    [InlineData("3000000000")]
    [InlineData("2.5")]
    [InlineData("-1")]
    [InlineData("null")]
    public void A_count_that_is_not_a_positive_int_adds_no_clause(string json) =>
        Assert.Null(TransactionTagVisuals.TagDeleteBlockedClauses(new ApiProblem
        {
            Status = 409,
            Code = TransactionTagDeleteBlocked.InUseCode,
            Extensions = new Dictionary<string, JsonElement>
            {
                [TransactionTagDeleteBlocked.TransactionCountExtension] = JsonDocument.Parse(json).RootElement.Clone(),
            },
        }));

    [Fact]
    public async Task The_page_passes_the_transaction_tag_clauses_to_the_shared_admin()
    {
        await using var ctx = PageTestContext.Create(AllTagClaims);
        ctx.UseInteractivity(false);
        var api = new Mock<ITagsApiClient<ExistingTransactionTag>>();
        api.Setup(t => t.ListAllAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingTransactionTag>>.Success([Groceries], HttpStatusCode.OK));
        api.Setup(t => t.ListAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<PagedResult<ExistingTransactionTag>>.Success(
                new PagedResult<ExistingTransactionTag> { Items = [Groceries], Offset = 0, Limit = 25, TotalCount = 1 }, HttpStatusCode.OK));
        ctx.Services.AddSingleton(api.Object);
        ctx.Render<MudPopoverProvider>();

        var admin = ctx.Render<TransactionTagsPage>().FindComponent<OdsTagAdmin<ExistingTransactionTag>>().Instance;

        Assert.Equal(
            ["This tag is used on 2 transactions. Remove it from those transactions first."],
            admin.DeleteBlockedClauses!(InUse(transactions: 2)));
    }
}
