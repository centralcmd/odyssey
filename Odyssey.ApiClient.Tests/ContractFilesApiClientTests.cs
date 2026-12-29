using System.Net;
using System.Text;
using Odyssey.ApiClient.Resources;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.ApiClient.Tests;

/// <summary>
/// The two typed-client methods issue #146 adds to the contract-file surface: the contract-scoped
/// <c>PUT</c> and the <c>GET</c> list. AC 19.
/// </summary>
public class ContractFilesApiClientTests
{
    private static readonly Guid ContractId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid FileId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ContactId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static (IContractsApiClient Client, RecordingHttpHandler Handler) Create(
        string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new RecordingHttpHandler(body, status,
            status == HttpStatusCode.BadRequest ? RecordingHttpHandler.ProblemMediaType : RecordingHttpHandler.JsonMediaType);
        var api = new OdysseyApi(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });
        return (new ContractsApiClient(api), handler);
    }

    private const string OneFile = """
        [{
          "contractFileId": "44444444-4444-4444-4444-444444444444",
          "contractId": "11111111-1111-1111-1111-111111111111",
          "fileMetadata": {
            "id": "22222222-2222-2222-2222-222222222222",
            "fileName": "agreement.pdf",
            "contentType": "application/pdf",
            "sizeBytes": 3,
            "fileBlobId": "55555555-5555-5555-5555-555555555555",
            "uploadedAtUtc": "2026-01-05T00:00:00Z",
            "fileType": 5,
            "validFrom": "2026-01-01T00:00:00Z",
            "validTo": "2026-12-31T00:00:00Z",
            "issuedAt": "2025-12-18T00:00:00Z",
            "issuedBy": "33333333-3333-3333-3333-333333333333"
          },
          "attachedByUserId": "user-1",
          "attachedByName": "Ada L.",
          "attachedAtUtc": "2026-01-05T00:00:00Z"
        }]
        """;

    [Fact]
    public async Task ListFilesAsync_IssuesGetToTheContractScopedRoute()
    {
        var (client, handler) = Create("[]");

        await client.ListFilesAsync(ContractId);

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Equal($"/api/contracts/{ContractId}/files", handler.LastRequest.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task ListFilesAsync_DeserialisesTheFilesDetails()
    {
        var (client, _) = Create(OneFile);

        var result = await client.ListFilesAsync(ContractId);

        var file = Assert.Single(result.Value!);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), file.FileMetadata.ValidFrom);
        Assert.Equal(new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc), file.FileMetadata.ValidTo);
        Assert.Equal(new DateTime(2025, 12, 18, 0, 0, 0, DateTimeKind.Utc), file.FileMetadata.IssuedAt);
        Assert.Equal(ContactId, file.FileMetadata.IssuedBy);
        Assert.Equal(FileType.Deed, file.FileMetadata.FileType);
        Assert.Equal("Ada L.", file.AttachedByName);
    }
}
