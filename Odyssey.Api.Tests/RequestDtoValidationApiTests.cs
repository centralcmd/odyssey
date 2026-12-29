using System.Net;
using System.Net.Http.Json;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Dtos.Authorization;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// Request DTOs carry the data annotations the DTO convention requires, rather than relying on a handler
/// (or on Mapster's fallback to <c>Other</c>) to catch a bad value, so model validation refuses
/// the body with a <c>400</c> before the action runs (issue #287 M5). Every route here names a record id
/// that does not exist: a <c>400</c> therefore proves validation ran first, where a <c>404</c> would
/// mean the body got through.
/// </summary>
public class RequestDtoValidationApiTests(RequestDtoValidationApiTests.Host host) : SharedApiHostTests<RequestDtoValidationApiTests.Host>(host)
{
    public static TheoryData<string, string> AttachRoutes() => new()
    {
        { "/api/accounts/{0}/files", PermissionClaims.AccountsUpdate },
        { "/api/tax-statements/{0}/files", PermissionClaims.TaxesUpdate },
        { "/api/transactions/{0}/files", PermissionClaims.TransactionsUpdate },
    };

    /// <summary>
    /// <c>FileId</c> is required on all three attach requests (issue #287 M5): an omitted id would bind to
    /// <see cref="Guid.Empty"/> and surface as a confusing "file not found".
    /// </summary>
    [Theory]
    [MemberData(nameof(AttachRoutes))]
    public async Task Attach_WithoutAFileId_IsRejectedByModelValidation(string route, string updateClaim)
    {
        var factory = Factory.ForCaller([updateClaim, PermissionClaims.FilesRead]);
        using var client = factory.CreateClient();
        var url = string.Format(route, Guid.NewGuid());

        var response = await client.PostAsJsonAsync(url, new Dictionary<string, object>());

        // The `required` member is what refuses the body — [Required] alone is inert on a non-nullable
        // Guid — and the problem names the missing property rather than some other failure.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("fileId", text, StringComparison.OrdinalIgnoreCase);

        // The positive control: with an id the body passes, and the action finds no such record.
        var complete = await client.PostAsJsonAsync(url, new Dictionary<string, object> { ["fileId"] = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.NotFound, complete.StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"role\":null}")]
    public async Task AssignRole_WithoutARole_IsRejectedByModelValidation(string json)
    {
        var factory = Factory.ForCaller([PermissionClaims.UsersUpdate]);
        using var client = factory.CreateClient();

        var response = await client.PutAsync($"/api/users/{Guid.NewGuid()}/role",
            new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// The boundary itself: 256 characters fits the column, so validation passes and the service
    /// refuses the unknown role on its own terms — still a 400, but without a <c>role</c> model error.
    /// </summary>
    [Fact]
    public async Task AssignRole_WithARoleExactlyTheColumnWidth_PassesModelValidation()
    {
        var factory = Factory.ForCaller([PermissionClaims.UsersUpdate]);
        using var client = factory.CreateClient();

        var response = await client.PutAsJsonAsync($"/api/users/{Guid.NewGuid()}/role",
            new { role = new string('r', 256) });

        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("does not exist", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AssignRole_WithARoleLongerThanTheColumn_IsRejectedByModelValidation()
    {
        var factory = Factory.ForCaller([PermissionClaims.UsersUpdate]);
        using var client = factory.CreateClient();

        var response = await client.PutAsJsonAsync($"/api/users/{Guid.NewGuid()}/role",
            new { role = new string('r', 257) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblem>();
        Assert.Contains(problem!.Errors.Keys, key => string.Equals(key, "role", StringComparison.OrdinalIgnoreCase));
    }

    private sealed record ValidationProblem(Dictionary<string, string[]> Errors);

    /// <summary>The class's shared host: every caller's claims travel per request (<see cref="SharedApiHostClients"/>).</summary>
    public sealed class Host() : OdysseyApiFactory([]);
}
