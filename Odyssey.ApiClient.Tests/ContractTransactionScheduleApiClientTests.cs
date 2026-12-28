using System.Text.Json;
using Odyssey.ApiClient.Resources;
using Odyssey.Dtos.Finance;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.ApiClient.Tests;

/// <summary>The typed client for a contract's transaction schedule (issue #776): routes, bodies and the answer.</summary>
public class ContractTransactionScheduleApiClientTests
{
    private static readonly Guid ContractId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Version = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private const string Answer = """
        {
          "contractId": "22222222-2222-2222-2222-222222222222", "enabled": true, "account": null, "aheadDays": 90,
          "holdReason": 4, "generatedThrough": "2027-03-28", "lastRunAtUtc": null, "nextRunAtUtc": null,
          "version": "33333333-3333-3333-3333-333333333333",
          "series": [ { "termId": "44444444-4444-4444-4444-444444444444", "label": "Rent", "nextDueDate": "2027-01-01", "blocksSchedule": true } ]
        }
        """;

    private static (IContractsApiClient Client, RecordingHttpHandler Handler) Create()
    {
        var handler = new RecordingHttpHandler(Answer);
        return (new ContractsApiClient(new OdysseyApi(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") })), handler);
    }

    private static JsonElement Body(RecordingHttpHandler handler) => JsonDocument.Parse(handler.LastBody!).RootElement;

    [Fact]
    public async Task Reads_the_schedule_with_its_ordinal_hold_and_plain_dates()
    {
        var (client, handler) = Create();

        var result = await client.GetTransactionScheduleAsync(ContractId);

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Equal($"/api/contracts/{ContractId}/transaction-schedule", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Equal(ContractScheduleHoldReason.NoExchangeRate, result.Value!.HoldReason);
        Assert.Equal(new DateOnly(2027, 3, 28), result.Value.GeneratedThrough);
        Assert.True(Assert.Single(result.Value.Series).BlocksSchedule);
    }

    [Fact]
    public async Task Puts_the_choices_with_the_version_they_were_made_on()
    {
        var (client, handler) = Create();

        await client.UpdateTransactionScheduleAsync(
            ContractId, new UpdateContractTransactionSchedule { Enabled = true, AccountId = null, AheadDays = 365, Version = Version });

        Assert.Equal(HttpMethod.Put, handler.LastRequest!.Method);
        Assert.Equal($"/api/contracts/{ContractId}/transaction-schedule", handler.LastRequest.RequestUri!.AbsolutePath);
        var body = Body(handler);
        Assert.Equal(365, body.GetProperty("aheadDays").GetInt32());
        Assert.Equal(Version, body.GetProperty("version").GetGuid());
    }

    [Fact]
    public async Task Moves_generated_through_back_on_its_own_route()
    {
        var (client, handler) = Create();

        await client.UpdateGeneratedThroughAsync(
            ContractId, new UpdateGeneratedThrough { GeneratedThrough = new DateOnly(2027, 1, 31), Version = Version });

        Assert.Equal(HttpMethod.Put, handler.LastRequest!.Method);
        Assert.Equal($"/api/contracts/{ContractId}/transaction-schedule/generated-through", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Equal("2027-01-31", Body(handler).GetProperty("generatedThrough").GetString());
    }
}
