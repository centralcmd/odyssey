using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// A transaction-tag delete refused while something references the tag answers <c>409</c> with code
/// <see cref="TransactionTagDeleteBlocked.InUseCode"/> and one count per blocker class, which the client's
/// blocked-delete dialog (Odyssey Design System · TransactionTags.jsx · TagDeleteBlockedModal) reads.
/// The <c>detail</c> keeps the explaining clauses for callers that read only the message.
/// </summary>
public class TransactionTagDeleteBlockedApiTests(TransactionTagDeleteBlockedApiTests.Host host)
    : SharedApiHostTests<TransactionTagDeleteBlockedApiTests.Host>(host)
{
    private const string ActorUserId = "transaction-tag-delete-blocked-actor-id";

    [Fact]
    public async Task A_refused_delete_carries_the_code_and_a_count_per_blocker_class()
    {
        var tagId = await SeedTagAppliedToTwoTransactionsAsync();
        using var client = Factory.ForCaller([PermissionClaims.TransactionTagsRead, PermissionClaims.TransactionTagsDelete]).CreateClient();

        var refused = await client.DeleteAsync($"/api/transaction-tags/{tagId}");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(TransactionTagDeleteBlocked.InUseCode, problem.GetProperty("code").GetString());
        Assert.Equal(2, problem.GetProperty(TransactionTagDeleteBlocked.TransactionCountExtension).GetInt32());
        Assert.Equal(0, problem.GetProperty(TransactionTagDeleteBlocked.BudgetItemCountExtension).GetInt32());
        Assert.Equal(0, problem.GetProperty(TransactionTagDeleteBlocked.AccountCountExtension).GetInt32());
        Assert.Equal(0, problem.GetProperty(TransactionTagDeleteBlocked.ContractCountExtension).GetInt32());
        Assert.Equal(0, problem.GetProperty(TransactionTagDeleteBlocked.PropertyCountExtension).GetInt32());
        Assert.Contains("used on 2 transactions", problem.GetProperty("detail").GetString());
    }

    private async Task<Guid> SeedTagAppliedToTwoTransactionsAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();

        var tag = new TransactionTag { TransactionTagId = Guid.NewGuid(), Name = $"Blocked {Guid.NewGuid():N}" };
        var account = new Account
        {
            AccountId = Guid.NewGuid(),
            Name = "Tagged account",
            Description = string.Empty,
            Opened = DateTime.UtcNow,
            AccountType = Odyssey.Context.AccountType.CheckingAccount,
            CurrencyCode = "NOK",
        };
        context.TransactionTags.Add(tag);
        context.Accounts.Add(account);

        foreach (var description in new[] { "Weekly shop", "Top-up shop" })
        {
            var transaction = new Transaction
            {
                TransactionId = Guid.NewGuid(),
                Description = description,
                Amount = -42.00m,
                AccountId = account.AccountId,
                CurrencyCode = "NOK",
                TimeStamp = DateTime.UtcNow,
                Status = TransactionStatus.New,
                StatusChangedAt = DateTime.UtcNow,
            };
            context.Transactions.Add(transaction);
            context.TransactionTagLinks.Add(new TransactionTagLink
            {
                TransactionId = transaction.TransactionId,
                TransactionTagId = tag.TransactionTagId,
            });
        }

        await context.SaveChangesAsync();
        return tag.TransactionTagId;
    }

    public sealed class Host() : OdysseyApiFactory([], ActorUserId);
}
