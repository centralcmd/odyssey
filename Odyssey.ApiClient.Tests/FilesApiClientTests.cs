using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using System.Net;
using System.Text;
using Odyssey.ApiClient.Resources;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.ApiClient.Tests;

/// <summary>
/// <c>UpdateMetadataAsync</c> returns an <see cref="ApiResult{T}"/> (issue #252): a failed rename used
/// to surface as a bare <c>null</c>, dropping the server's <c>400</c>/<c>409</c> reason on the floor.
/// </summary>
public class FilesApiClientTests
{
    private static readonly Guid FileId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static (IFilesApiClient Client, RecordingHttpHandler Handler) Create(
        string body, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "application/json")
    {
        var handler = new RecordingHttpHandler(status, body, mediaType);
        var api = new OdysseyApi(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });
        return (new FilesApiClient(api), handler);
    }

    [Fact]
    public async Task UpdateMetadataAsync_PutsTheNameAndDescription_AndReturnsTheStoredMetadata()
    {
        var (client, handler) = Create("""
            {
              "id": "22222222-2222-2222-2222-222222222222",
              "fileName": "deed.pdf",
              "contentType": "application/pdf",
              "sizeBytes": 3,
              "sha256Hash": "abc",
              "uploadedAtUtc": "2026-01-05T00:00:00Z",
              "description": "Signed copy"
            }
            """);

        var result = await client.UpdateMetadataAsync(FileId, "Signed copy", "deed.pdf");

        Assert.True(result.IsSuccess);
        Assert.Equal(FileId, result.Value!.Id);
        Assert.Equal("deed.pdf", result.Value.FileName);
        Assert.Equal("Signed copy", result.Value.Description);
        Assert.Equal(HttpMethod.Put, handler.LastRequest!.Method);
        Assert.Equal($"/api/files/{FileId}/metadata", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("\"deed.pdf\"", handler.LastBody, StringComparison.Ordinal);
        Assert.Contains("\"Signed copy\"", handler.LastBody, StringComparison.Ordinal);
    }

    /// <summary>The details travel as one nested object, and only when the caller has them to replace.</summary>
    [Fact]
    public async Task UpdateMetadataAsync_SendsTheDetailsOnlyWhenGiven()
    {
        var (client, handler) = Create("{}");

        await client.UpdateMetadataAsync(FileId, null, "deed.pdf");
        Assert.Contains("\"details\":null", handler.LastBody, StringComparison.Ordinal);

        await client.UpdateMetadataAsync(FileId, null, "deed.pdf", Details);
        Assert.Contains(
            "\"details\":{\"fileType\":5,\"validFrom\":\"2026-01-01T00:00:00Z\",\"validTo\":null,\"issuedAt\":null,"
            + "\"issuedBy\":\"33333333-3333-3333-3333-333333333333\"}",
            handler.LastBody, StringComparison.Ordinal);
    }

    /// <summary>A per-field <c>400</c> keeps its <c>errors</c>, so the dialog can put the message on the control.</summary>
    [Fact]
    public async Task UpdateMetadataAsync_KeepsAPerFieldRefusal()
    {
        var (client, _) = Create(
            """{"title":"Bad Request","status":400,"detail":"x","errors":{"IssuedBy":["Contact was not found."]}}""",
            HttpStatusCode.BadRequest, "application/problem+json");

        var result = await client.UpdateMetadataAsync(FileId, null, "deed.pdf", Details);

        Assert.Equal("Contact was not found.", result.Problem!.ErrorFor("IssuedBy"));
    }

    /// <summary>The upload names each detail as its own form field, and leaves an empty one out.</summary>
    [Fact]
    public async Task UploadAsync_SendsTheDetailsAsFormFields()
    {
        var (client, handler) = Create("{}", HttpStatusCode.Created);

        await client.UploadAsync(
            new ApiUpload("deed.pdf", "application/pdf", 3, () => new MemoryStream([1, 2, 3])), FileUploadArea.Finance, details: Details);

        Assert.Matches("name=\"?fileType\"?\\r\\n(?:.*\\r\\n)*?\\r\\n5\\r\\n", handler.LastBody);
        Assert.Matches("name=\"?validFrom\"?\\r\\n(?:.*\\r\\n)*?\\r\\n2026-01-01T00:00:00", handler.LastBody);
        Assert.Contains("33333333-3333-3333-3333-333333333333", handler.LastBody, StringComparison.Ordinal);
        Assert.DoesNotContain("validTo", handler.LastBody, StringComparison.Ordinal);
    }

    private static FileDetails Details => new()
    {
        FileType = FileType.Deed,
        ValidFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        IssuedBy = Guid.Parse("33333333-3333-3333-3333-333333333333"),
    };

    /// <summary>The server's reason survives on the result — the whole point of leaving <c>T?</c>.</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "File name is too long.")]
    [InlineData(HttpStatusCode.Forbidden, "You do not have permission to update files.")]
    [InlineData(HttpStatusCode.Conflict, "A file with that name already exists.")]
    public async Task UpdateMetadataAsync_KeepsTheServersReasonOnFailure(HttpStatusCode status, string detail)
    {
        var (client, _) = Create(
            $$"""{"title":"Rejected","status":{{(int)status}},"detail":"{{detail}}"}""",
            status,
            "application/problem+json");

        var result = await client.UpdateMetadataAsync(FileId, null, "deed.pdf");

        Assert.False(result.IsSuccess);
        Assert.Equal(status, result.Status);
        Assert.Equal(detail, result.Problem!.Detail);
        Assert.Null(result.Value);
    }

    /// <summary>An unreachable API is a failure result carrying the transport's reason, never a throw.</summary>
    [Fact]
    public async Task UpdateMetadataAsync_TurnsANetworkFailureIntoAFailureResult()
    {
        var api = new OdysseyApi(new HttpClient(new RecordingHttpHandler(_ => throw new HttpRequestException("the API is unreachable"))) { BaseAddress = new Uri("http://localhost/") });
        var client = new FilesApiClient(api);

        var result = await client.UpdateMetadataAsync(FileId, null, "deed.pdf");

        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        Assert.Contains("the API is unreachable", result.Error, StringComparison.Ordinal);
    }
}
