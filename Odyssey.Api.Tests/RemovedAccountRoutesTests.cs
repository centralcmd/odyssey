using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Context.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;
using TermValueUnit = Odyssey.Dtos.Finance.TermValueUnit;

namespace Odyssey.Api.Tests;

/// <summary>
/// Routes removed from under <c>/api/accounts/{id}</c>, each a plain <c>404</c> even to a caller holding every claim
/// and naming an account that exists. There is no redirect or shim. Issue #727 merged the two guards into one theory.
/// <list type="bullet">
/// <item>Issue #287 H2 — <c>GET /api/accounts/{id}/transactions</c>. It was the only route that returned
/// transactions without <c>transactions.read</c>, embedded contacts without <c>contacts.read</c>, and had no row
/// limit; nothing called it. <c>GET /api/transactions?accountIds=</c> is the supported, paged and claim-gated way to
/// list an account's transactions.</item>
/// <item>Issue #190 AC 16 — the five account-owned term routes. The contract term routes are the only term API.</item>
/// </list>
/// </summary>
public class RemovedAccountRoutesTests
{
    private static readonly NewTerm TermBody = new()
    {
        Label = "Interest rate",
        ValueUnit = TermValueUnit.Percentage,
        Value = 0.03m,
        EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    public static TheoryData<string, string> RemovedRoutes() => new()
    {
        // Issue #287 H2: bypassed transactions.read and contacts.read.
        { "GET", "/transactions" },
        // Issue #190 AC 16: the account-owned terms.
        { "GET", "/terms" },
        { "GET", "/terms/current" },
        { "POST", "/terms" },
        { "PUT", $"/terms/{Guid.NewGuid()}" },
        { "DELETE", $"/terms/{Guid.NewGuid()}" },
    };

    [Theory]
    [MemberData(nameof(RemovedRoutes))]
    public async Task A_removed_account_route_is_not_found_even_with_every_claim(string method, string suffix)
    {
        await using var factory = new OdysseyApiFactory(RolePermissions.AllClaims);
        using var client = factory.CreateClient();
        var accountId = await SeedAccountAsync(factory);

        // Positive controls: the account itself and the supported transaction listing both answer, so the 404
        // below is specific to the removed route rather than a broken factory or a global fallthrough.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/accounts/{accountId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/transactions?accountIds={accountId}")).StatusCode);

        using var request = new HttpRequestMessage(new HttpMethod(method), $"/api/accounts/{accountId}{suffix}");
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(TermBody);
        }

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task<Guid> SeedAccountAsync(OdysseyApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        await context.Database.EnsureCreatedAsync();

        var account = new Account
        {
            Name = "Checking",
            Description = "Exists, so a 404 cannot be the account's.",
            Opened = DateTime.UtcNow,
            AccountType = Odyssey.Context.AccountType.CheckingAccount,
            CurrencyCode = "USD",
        };
        context.Accounts.Add(account);
        await context.SaveChangesAsync();
        return account.AccountId;
    }
}
