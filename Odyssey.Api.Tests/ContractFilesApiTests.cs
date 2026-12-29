using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Api.Identity;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Testing.FileStorage;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;
using ContractType = Odyssey.Dtos.Finance.ContractType;

namespace Odyssey.Api.Tests;

/// <summary>
/// The contract-document list (issue #146): its claim gating, empty against missing, whose name it resolves, and that a
/// document's type never drives the contract's status. What the documents are is <see cref="FileDetailsApiTests"/>.
/// </summary>
public class ContractFilesApiTests(ContractFilesApiTests.Host host) : SharedApiHostTests<ContractFilesApiTests.Host>(host)
{
    private const string Path = "/api/contracts";
    private const string ActorUserId = "contract-doc-actor";
    private const string ActorEmail = "doc-actor@example.com";
    private const string DisplayName = "Ada L.";

    private static readonly string[] ReadWriteWithFiles =
    [
        PermissionClaims.ContractsRead, PermissionClaims.ContractsCreate,
        PermissionClaims.ContractsUpdate, PermissionClaims.FilesRead,
    ];

    public class ApiFactory(IReadOnlyCollection<string>? permissions)
        : OdysseyApiFactory(permissions, ActorUserId);

    // ── Claim gating ─────────────────────────────────────────────────────

    [Fact]
    public async Task ListFiles_WithoutContractsRead_ReturnsForbidden()
    {
        var factory = Factory.ForCaller([PermissionClaims.ContractsUpdate]);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"{Path}/{Guid.NewGuid()}/files");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ListFiles_Unauthenticated_ReturnsUnauthorized()
    {
        var factory = Factory.ForCaller(null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"{Path}/{Guid.NewGuid()}/files");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ── AC 7: empty vs. missing ────────────────────────────────────────────────

    [Fact]
    public async Task ListFiles_NoDocuments_ReturnsEmptyArray_MissingContractReturnsNotFound()
    {
        var factory = Factory.ForCaller(ReadWriteWithFiles);
        using var client = factory.CreateClient();
        var contractId = await CreateContractAsync(client);

        var empty = await client.GetAsync($"{Path}/{contractId}/files");
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.Empty((await empty.Content.ReadFromJsonAsync<List<ExistingContractFile>>())!);

        var missing = await client.GetAsync($"{Path}/{Guid.NewGuid()}/files");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    // ── AC 8: attribution ──────────────────────────────────────────────────────

    /// <summary>
    /// AC 8 — the list resolves <c>attachedByName</c> at the API edge under the caller's own claims,
    /// exactly as the inlined collection on <c>GET /api/contracts/{id}</c> does, and the raw id is
    /// returned alongside it. The name is never the GUID: an unresolvable id answers the resolver's
    /// neutral label instead.
    /// </summary>
    [Fact]
    public async Task ListFiles_ResolvesAttachedByName_AndNeverRendersTheIdAsAName()
    {
        var factory = Factory.ForCaller(ReadWriteWithFiles);
        using var client = factory.CreateClient();
        await SeedActorProfileAsync(factory);
        var contractId = await CreateContractAsync(client);
        await AttachAsync(factory, client, contractId);

        var listed = Assert.Single(
            (await client.GetFromJsonAsync<List<ExistingContractFile>>($"{Path}/{contractId}/files"))!);

        Assert.Equal(ActorUserId, listed.AttachedByUserId);
        Assert.Equal(DisplayName, listed.AttachedByName);
        Assert.NotEqual(ActorUserId, listed.AttachedByName);
    }

    [Fact]
    public async Task ListFiles_UnresolvableAttacher_ReturnsTheNeutralLabel_NotTheId()
    {
        var factory = Factory.ForCaller(ReadWriteWithFiles);
        using var client = factory.CreateClient();
        var contractId = await CreateContractAsync(client);
        await AttachAsync(factory, client, contractId);

        var listed = Assert.Single(
            (await client.GetFromJsonAsync<List<ExistingContractFile>>($"{Path}/{contractId}/files"))!);

        Assert.Equal(UserDisplayNameResolver.UnknownUser, listed.AttachedByName);
        Assert.Equal(ActorUserId, listed.AttachedByUserId);
    }

    /// <summary>
    /// AC 8's other axis — the one the two tests above hold constant. The resolver withholds the
    /// email from a caller without <c>users.read</c> and falls back to it for one that holds it, and
    /// that gate is claim-conditional on the <b>caller</b>. Varying only the attacher's profile would
    /// still pass if the gate were dropped for this endpoint, so the claim is varied here directly.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListFiles_ResolvesTheAttacherUnderTheCallersOwnClaims(bool callerHoldsUsersRead)
    {
        string[] permissions = callerHoldsUsersRead
            ? [.. ReadWriteWithFiles, PermissionClaims.UsersRead]
            : ReadWriteWithFiles;

        var factory = Factory.ForCaller(permissions);
        using var client = factory.CreateClient();
        // No profile at all, so the resolver's only remaining candidate is the email.
        await SeedActorProfileAsync(factory, displayName: null);
        var contractId = await CreateContractAsync(client);
        await AttachAsync(factory, client, contractId);

        var response = await client.GetAsync($"{Path}/{contractId}/files");
        var body = await response.Content.ReadAsStringAsync();
        var listed = Assert.Single((await response.Content.ReadFromJsonAsync<List<ExistingContractFile>>())!);

        if (callerHoldsUsersRead)
        {
            Assert.Equal(ActorEmail, listed.AttachedByName);
        }
        else
        {
            Assert.Equal(UserDisplayNameResolver.UnknownUser, listed.AttachedByName);
            Assert.DoesNotContain(ActorEmail, body, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ── A label, never a status ────────────────────────────────────────────────

    /// <summary>
    /// <see cref="FileType.Draft"/> shares a word with <see cref="ContractStatus.Draft"/> and must never drive it
    /// (issue #309 AC 5), on a signed contract or an unsigned one.
    /// </summary>
    [Theory]
    [InlineData(true, ContractStatus.Active)]
    [InlineData(false, ContractStatus.Ready)]
    public async Task ADraftFile_HasNoEffectOnTheContractStatus(bool signed, ContractStatus expected)
    {
        var factory = Factory.ForCaller(ReadWriteWithFiles);
        using var client = factory.CreateClient();
        var contractId = await CreateContractAsync(client, signed);

        await AttachAsync(factory, client, contractId, FileType.Draft);

        var contract = (await client.GetFromJsonAsync<ExistingContract>($"{Path}/{contractId}"))!;
        Assert.Equal(FileType.Draft, Assert.Single(contract.Files).FileMetadata.FileType);
        Assert.Equal(expected, contract.Status);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static async Task<Guid> CreateContractAsync(HttpClient client, bool signed = true)
    {
        var post = await client.PostAsJsonAsync(Path, new NewContract
        {
            Name = "Service agreement",
            Type = ContractType.Service,
            StartDate = DateTime.UtcNow.AddDays(-30),
            Ready = DateTime.UtcNow.AddDays(-40),
            Signed = signed ? DateTime.UtcNow.AddDays(-35) : null,
        });
        post.EnsureSuccessStatusCode();
        return (await post.Content.ReadFromJsonAsync<ExistingContract>())!.ContractId;
    }

    private static async Task<Guid> AttachAsync(
        OdysseyApiFactory factory,
        HttpClient client,
        Guid contractId,
        FileType fileType = FileType.Signed)
    {
        var fileId = await SeedFileAsync(factory, fileType);
        var attach = await client.PostAsJsonAsync(
            $"{Path}/{contractId}/files", new AttachContractFileRequest { FileMetadataId = fileId });
        attach.EnsureSuccessStatusCode();
        return fileId;
    }

    private static async Task<Guid> SeedFileAsync(OdysseyApiFactory factory, FileType fileType)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        await db.Database.EnsureCreatedAsync();

        byte[] blobContent = [1, 2, 3];
        var metadata = new FileMetadata
        {
            Id = Guid.NewGuid(),
            UploadedByUserId = ActorUserId,
            FileName = "agreement.pdf",
            ContentType = "application/pdf",
            SizeBytes = 3,
            FileType = fileType,
            Sha256Hash = Guid.NewGuid().ToString("N"),
            UploadedAtUtc = DateTime.UtcNow,
            FinanceStoredObjectId = await StoredFileFixtures.PutAsync(scope.ServiceProvider, blobContent),
        };
        db.FileMetadata.Add(metadata);
        await db.SaveChangesAsync();
        return metadata.Id;
    }

    private static async Task SeedActorProfileAsync(OdysseyApiFactory factory, string? displayName = DisplayName)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        await db.Database.EnsureCreatedAsync();

        db.Users.Add(new ApplicationUser { Id = ActorUserId, UserName = ActorEmail, Email = ActorEmail });
        if (displayName is not null)
        {
            db.UserProfiles.Add(new UserProfile { UserId = ActorUserId, DisplayName = displayName });
        }

        await db.SaveChangesAsync();
    }

    /// <summary>The class's shared host: every caller's claims travel per request (<see cref="SharedApiHostClients"/>).</summary>
    public sealed class Host() : ApiFactory([]);
}
