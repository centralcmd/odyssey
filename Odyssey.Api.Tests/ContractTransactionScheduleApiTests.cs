using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Context.Authorization;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;
using ContractType = Odyssey.Context.ContractType;

namespace Odyssey.Api.Tests;

/// <summary>
/// The three transaction-schedule endpoints and what a Guest sees of their result (issue #776 §5, §10), over real HTTP.
/// The rules themselves are pinned on <c>Odyssey.Core.Tests</c>.
/// </summary>
public class ContractTransactionScheduleApiTests(ContractTransactionScheduleApiTests.Host host)
    : SharedApiHostTests<ContractTransactionScheduleApiTests.Host>(host)
{
    private static readonly string[] Writer =
        [PermissionClaims.ContractsRead, PermissionClaims.ContractsUpdate, PermissionClaims.TransactionsCreate];

    private static readonly string[] Everything = [.. RolePermissions.AllClaims];

    [Fact]
    public async Task Opting_in_moving_back_and_opting_out_round_trip()
    {
        var (contractId, accountId) = await SeedAsync();
        using var client = Factory.ForCaller(Writer).CreateClient();

        var unset = await client.GetFromJsonAsync<ExistingContractTransactionSchedule>(Path(contractId));
        Assert.False(unset!.Enabled);
        Assert.Null(unset.Version);

        var saved = await ReadAsync(await client.PutAsJsonAsync(Path(contractId),
            new { enabled = true, accountId, aheadDays = 30, version = (Guid?)null }));
        Assert.Equal((true, 30, accountId), (saved.Enabled, saved.AheadDays, saved.Account!.AccountId));

        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);
        using var early = await client.PutAsJsonAsync($"{Path(contractId)}/generated-through", new { generatedThrough = tomorrow, version = saved.Version });
        await AssertProblemAsync(early, HttpStatusCode.UnprocessableEntity, "generatedThrough"); // nothing generated yet

        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            (await db.ContractTransactionSchedules.SingleAsync(s => s.ContractId == contractId)).GeneratedThrough = tomorrow.AddDays(10);
            await db.SaveChangesAsync();
        }

        using var past = await client.PutAsJsonAsync($"{Path(contractId)}/generated-through", new { generatedThrough = tomorrow.AddDays(-2), version = saved.Version });
        await AssertProblemAsync(past, HttpStatusCode.BadRequest, "generatedThrough");
        var moved = await ReadAsync(await client.PutAsJsonAsync($"{Path(contractId)}/generated-through", new { generatedThrough = tomorrow, version = saved.Version }));
        Assert.Equal(tomorrow, moved.GeneratedThrough);

        using var stale = await client.PutAsJsonAsync(Path(contractId), new { enabled = false, accountId, aheadDays = 30, version = saved.Version });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.False((await ReadAsync(await client.PutAsJsonAsync(Path(contractId),
            new { enabled = false, accountId, aheadDays = 30, version = moved.Version }))).Enabled);
    }

    [Theory]
    [InlineData("{\"enabled\":true,\"aheadDays\":0}", "aheadDays")]
    [InlineData("{\"enabled\":true,\"aheadDays\":367}", "aheadDays")]
    [InlineData("{\"enabled\":true}", "aheadDays")]
    [InlineData("{\"enabled\":true,\"aheadDays\":90}", "accountId")]
    public async Task A_refused_body_names_the_field(string body, string field)
    {
        var (contractId, _) = await SeedAsync();
        using var client = Factory.ForCaller(Writer).CreateClient();

        using var response = await client.PutAsync(Path(contractId), new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, field);
    }

    [Fact]
    public async Task An_unknown_contract_is_404_everywhere()
    {
        using var client = Factory.ForCaller(Writer).CreateClient();
        var id = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path(id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync(Path(id), new { aheadDays = 90 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PutAsJsonAsync($"{Path(id)}/generated-through", new { generatedThrough = DateOnly.MaxValue })).StatusCode);
    }

    /// <summary>Criterion 34: without its claim each endpoint refuses, and one of the write's two claims is not enough.</summary>
    [Theory]
    [InlineData("GET", "", PermissionClaims.ContractsRead)]
    [InlineData("PUT", "", PermissionClaims.ContractsUpdate)]
    [InlineData("PUT", "", PermissionClaims.TransactionsCreate)]
    [InlineData("PUT", "/generated-through", PermissionClaims.ContractsUpdate)]
    [InlineData("PUT", "/generated-through", PermissionClaims.TransactionsCreate)]
    public async Task Each_endpoint_refuses_a_caller_without_one_of_its_claims(string method, string suffix, string missing)
    {
        var (contractId, _) = await SeedAsync();
        using var client = Factory.ForCaller([.. Everything.Except([missing])]).CreateClient();

        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), Path(contractId) + suffix)
        {
            Content = method == "PUT" ? JsonContent.Create(new { }) : null,
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Criterion 35: scheduled rows are transactions like any other to a Guest, but the schedule is not theirs to read.</summary>
    [Fact]
    public async Task A_guest_lists_scheduled_rows_but_not_the_schedule()
    {
        var (contractId, accountId) = await SeedAsync();
        await AddTransactionAsync(accountId, TransactionStatus.Scheduled);
        using var client = Factory.ForCaller([.. RolePermissions.GuestClaims]).CreateClient();

        var page = await client.GetFromJsonAsync<PagedResult<ExistingTransaction>>($"/api/transactions?accountIds={accountId}");

        Assert.Equal(TransactionStatus.Scheduled, Assert.Single(page!.Items).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Path(contractId))).StatusCode);
    }

    /// <summary>Criterion 36: the request DTO has no navigation to bind, so a nested object is ignored.</summary>
    [Fact]
    public async Task A_nested_account_or_contract_creates_and_changes_nothing()
    {
        var (contractId, accountId) = await SeedAsync();
        using var client = Factory.ForCaller(Writer).CreateClient();

        var saved = await ReadAsync(await client.PutAsJsonAsync(Path(contractId), new
        {
            enabled = true,
            accountId,
            aheadDays = 30,
            generatedThrough = "2099-01-01",
            contractId = Guid.NewGuid(),
            account = new { accountId, name = "Overposted", description = "x", currencyCode = "USD" },
            contract = new { contractId, name = "Overposted" },
        }));

        Assert.Equal((contractId, "Checking"), (saved.ContractId, saved.Account!.Name));
        Assert.Null(saved.GeneratedThrough);
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        Assert.False(await db.Accounts.AnyAsync(a => a.Name == "Overposted"));
        Assert.False(await db.Contracts.AnyAsync(c => c.Name == "Overposted"));
    }

    [Theory]
    [InlineData(TransactionStatus.Scheduled)]
    [InlineData(TransactionStatus.Overdue)]
    public async Task Creating_a_transaction_with_a_reserved_status_is_refused_with_its_code(TransactionStatus status)
    {
        var (_, accountId) = await SeedAsync();
        using var client = Factory.ForCaller([PermissionClaims.TransactionsCreate]).CreateClient();

        using var response = await client.PostAsJsonAsync("/api/transactions",
            new NewTransaction { Description = "x", Amount = 1m, AccountId = accountId, CurrencyCode = "EUR", Status = status, TimeStamp = DateTime.UtcNow });

        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest, "status");
        Assert.Equal(TransactionStatusRules.ReservedCode, problem.GetProperty("code").GetString());
    }

    /// <summary>Criterion 38: an unpaid row carries files like a real one, and the file outlives the row.</summary>
    [Theory]
    [InlineData(TransactionStatus.Scheduled)]
    [InlineData(TransactionStatus.Overdue)]
    public async Task Files_attach_list_and_detach_on_an_unpaid_row(TransactionStatus status)
    {
        var (_, accountId) = await SeedAsync();
        var (first, second, fileId) = (await AddTransactionAsync(accountId, status), await AddTransactionAsync(accountId, TransactionStatus.New), Guid.NewGuid());
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            db.FileMetadata.Add(new FileMetadata
            {
                Id = fileId,
                FileName = "invoice.pdf",
                ContentType = "application/pdf",
                SizeBytes = 1,
                Sha256Hash = "a",
                UploadedAtUtc = DateTime.UtcNow,
                FinanceStoredObjectId = Guid.NewGuid(),
            });
            await db.SaveChangesAsync();
        }

        using var client = Factory.ForCaller(Everything).CreateClient();
        async Task<int> CountAsync(Guid id) =>
            (await client.GetFromJsonAsync<List<ExistingTransactionFile>>($"/api/transactions/{id}/files"))!.Count;

        foreach (var id in new[] { first, second })
        {
            (await client.PostAsJsonAsync($"/api/transactions/{id}/files", new { fileId })).EnsureSuccessStatusCode();
        }

        Assert.Equal(1, await CountAsync(first));
        (await client.DeleteAsync($"/api/transactions/{first}/files/{fileId}")).EnsureSuccessStatusCode();
        Assert.Equal(0, await CountAsync(first));

        (await client.PostAsJsonAsync($"/api/transactions/{first}/files", new { fileId })).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/api/transactions/{first}")).EnsureSuccessStatusCode();
        Assert.Equal(1, await CountAsync(second));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────

    private static string Path(Guid contractId) => $"/api/contracts/{contractId}/transaction-schedule";

    private static async Task<ExistingContractTransactionSchedule> ReadAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ExistingContractTransactionSchedule>())!;
    }

    private static async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string field)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(problem.GetProperty("errors").EnumerateObject(), error => string.Equals(error.Name, field, StringComparison.OrdinalIgnoreCase));
        return problem;
    }

    private async Task<(Guid ContractId, Guid AccountId)> SeedAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        if (!await db.Currencies.AnyAsync(c => c.CurrencyCode == "EUR"))
        {
            db.Currencies.Add(new Currency { CurrencyCode = "EUR", Name = "Euro", MinorUnits = 2, Symbol = "€" });
        }

        var account = new Account { Name = "Checking", Description = "", AccountType = Odyssey.Context.AccountType.CheckingAccount, CurrencyCode = "EUR", Opened = DateTime.UtcNow.AddYears(-1) };
        var contract = new Contract { Name = "Flat", Type = ContractType.Rental, StartDate = DateTime.UtcNow.Date, Ready = DateTime.UtcNow, Signed = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow };
        db.AddRange(account, contract);
        await db.SaveChangesAsync();
        return (contract.ContractId, account.AccountId);
    }

    private async Task<Guid> AddTransactionAsync(Guid accountId, TransactionStatus status)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        var row = new Transaction { Description = "Flat · Rent", Amount = -1m, TimeStamp = DateTime.UtcNow.Date.AddDays(3), AccountId = accountId, CurrencyCode = "EUR", Status = status };
        db.Transactions.Add(row);
        await db.SaveChangesAsync();
        return row.TransactionId;
    }

    public sealed class Host() : OdysseyApiFactory([]);
}
