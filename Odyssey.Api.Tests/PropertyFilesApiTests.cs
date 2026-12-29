using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Core.FileStorage;
using Odyssey.Testing.FileStorage;
using Odyssey.Context.Authorization;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Odyssey.Testing;
using Xunit;
using static Odyssey.Api.Tests.PropertyApiTestSupport;

namespace Odyssey.Api.Tests;

/// <summary>
/// Endpoint contract for property documents (issue #210 §5): attach, list, download and detach,
/// their claim gating, the shared content-type allow-list and the absence of a cap.
/// </summary>
[Trait("Category", "SourceLint")]
public class PropertyFilesApiTests(PropertyFilesApiTests.Host host) : SharedApiHostTests<PropertyFilesApiTests.Host>(host)
{
    private const string ActorUserId = "property-doc-actor";
    private const string ActorEmail = "property-doc-actor@example.com";
    private const string DisplayName = "Ada L.";

    private static readonly string[] ReadWriteWithFiles =
    [
        PermissionClaims.PropertiesRead, PermissionClaims.PropertiesUpdate, PermissionClaims.FilesRead,
    ];

    public class ApiFactory(IReadOnlyCollection<string>? permissions)
        : OdysseyApiFactory(permissions, ActorUserId);

    private static string FilesPath(Guid propertyId) => $"{PropertyPath(propertyId)}/files";

    private static string FilePath(Guid propertyId, Guid fileId) => $"{FilesPath(propertyId)}/{fileId}";

    // ── AC 1: attach, then list ────────────────────────────────────────────────

    [Fact]
    public async Task Attach_ReturnsCreatedWithDownloadLocation_AndTheListCarriesEveryField()
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        await SeedActorProfileAsync(factory);
        var propertyId = await SeedPropertyAsync(factory);
        var contactId = await SeedContactAsync(factory);
        var fileId = await SeedFileAsync(factory, issuedBy: contactId);

        var attach = await client.PostAsJsonAsync(
            FilesPath(propertyId), new AttachPropertyFileRequest { FileMetadataId = fileId });

        Assert.Equal(HttpStatusCode.Created, attach.StatusCode);
        Assert.EndsWith(FilePath(propertyId, fileId), attach.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);

        var file = Assert.Single((await client.GetFromJsonAsync<List<ExistingPropertyFile>>(FilesPath(propertyId)))!);
        Assert.Equal(propertyId, file.PropertyId);
        Assert.Equal(fileId, file.FileMetadata.Id);
        Assert.Equal(contactId, file.FileMetadata.IssuedBy);
        Assert.Equal(ActorUserId, file.AttachedByUserId);
        Assert.Equal(DisplayName, file.AttachedByName);
        Assert.Equal(DisplayName, file.FileMetadata.UploadedByName);
    }

    [Fact]
    public async Task List_IsOrderedByAttachmentTime_AndScopedToTheProperty()
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        var propertyId = await SeedPropertyAsync(factory);
        var otherId = await SeedPropertyAsync(factory, name: "Cabin");
        var first = await AttachAsync(factory, client, propertyId);
        var second = await AttachAsync(factory, client, propertyId);
        await AttachAsync(factory, client, otherId);

        var files = (await client.GetFromJsonAsync<List<ExistingPropertyFile>>(FilesPath(propertyId)))!;

        Assert.Equal([first, second], files.Select(f => f.FileMetadata.Id));
    }

    // ── AC 2: download ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Download_ReturnsTheBytes_WithSafeDownloadHeaders()
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        var propertyId = await SeedPropertyAsync(factory);
        byte[] bytes = [0x25, 0x50, 0x44, 0x46, 0x2d];
        var fileId = await AttachAsync(factory, client, propertyId, content: bytes);
        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(bytes));

        var response = await client.GetAsync(FilePath(propertyId, fileId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal($"\"{expectedHash}\"", response.Headers.ETag!.Tag);
    }

    // ── AC 4: detach ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Detach_RemovesTheLinkOnly_AndTheFileSurvives()
    {
        var factory = Factory;
        using var client = factory.ClientFor([.. ReadWriteWithFiles]);
        var propertyId = await SeedPropertyAsync(factory);
        var fileId = await AttachAsync(factory, client, propertyId);

        var delete = await client.DeleteAsync(FilePath(propertyId, fileId));

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<List<ExistingPropertyFile>>(FilesPath(propertyId)))!);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/files/{fileId}/content")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        var metadata = await db.FileMetadata.SingleAsync(m => m.Id == fileId);
        Assert.True(await db.StoredObjects.AnyAsync(o => o.Id == metadata.FinanceStoredObjectId && o.State == StoredObjectState.Committed));
    }

    // ── AC 5: claims ───────────────────────────────────────────────────────────

    public static TheoryData<string[], HttpStatusCode> AttachClaimCases => new()
    {
        { [PermissionClaims.PropertiesRead, PermissionClaims.FilesRead], HttpStatusCode.Forbidden },
        { [PermissionClaims.PropertiesRead, PermissionClaims.PropertiesUpdate], HttpStatusCode.Forbidden },
        { [PermissionClaims.PropertiesUpdate, PermissionClaims.FilesRead], HttpStatusCode.Created },
    };

    [Theory]
    [MemberData(nameof(AttachClaimCases))]
    public async Task Attach_RequiresPropertiesUpdateAndFilesRead(string[] claims, HttpStatusCode expected)
    {
        var factory = Factory;
        using var client = factory.ClientFor(claims);
        var propertyId = await SeedPropertyAsync(factory);
        var fileId = await SeedFileAsync(factory);

        var attach = await client.PostAsJsonAsync(
            FilesPath(propertyId), new AttachPropertyFileRequest { FileMetadataId = fileId });

        Assert.Equal(expected, attach.StatusCode);
        Assert.Equal(expected == HttpStatusCode.Created, await AttachedCountAsync(factory, propertyId) == 1);
    }

    [Fact]
    public async Task ListAndDownload_RequirePropertiesRead()
    {
        var factory = Factory.ForCaller(ReadWriteWithFiles);
        using var seedClient = factory.ClientFor(ReadWriteWithFiles);
        var propertyId = await SeedPropertyAsync(factory);
        var fileId = await AttachAsync(factory, seedClient, propertyId);

        using var deniedClient = factory.ClientFor([PermissionClaims.PropertiesUpdate, PermissionClaims.FilesRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await deniedClient.GetAsync(FilesPath(propertyId))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await deniedClient.GetAsync(FilePath(propertyId, fileId))).StatusCode);

        using var admittedClient = factory.ClientFor([PermissionClaims.PropertiesRead]);
        Assert.Equal(HttpStatusCode.OK, (await admittedClient.GetAsync(FilesPath(propertyId))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admittedClient.GetAsync(FilePath(propertyId, fileId))).StatusCode);
    }

    [Fact]
    public async Task Detach_RequiresPropertiesUpdate_ButNotFilesRead()
    {
        var factory = Factory.ForCaller(ReadWriteWithFiles);
        using var seedClient = factory.ClientFor(ReadWriteWithFiles);
        var propertyId = await SeedPropertyAsync(factory);
        var fileId = await AttachAsync(factory, seedClient, propertyId);

        using var deniedClient = factory.ClientFor([PermissionClaims.PropertiesRead, PermissionClaims.FilesRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await deniedClient.DeleteAsync(FilePath(propertyId, fileId))).StatusCode);

        using var admittedClient = factory.ClientFor([PermissionClaims.PropertiesUpdate]);
        Assert.Equal(HttpStatusCode.NoContent, (await admittedClient.DeleteAsync(FilePath(propertyId, fileId))).StatusCode);
    }

    // ── AC 6: the allow-list ───────────────────────────────────────────────────

    [Fact]
    public async Task Attach_WithADisallowedStoredContentType_IsBadRequest_AndWritesNothing()
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        var propertyId = await SeedPropertyAsync(factory);
        var fileId = await SeedFileAsync(factory, contentType: "text/html");

        var attach = await client.PostAsJsonAsync(
            FilesPath(propertyId), new AttachPropertyFileRequest { FileMetadataId = fileId });

        Assert.Equal(HttpStatusCode.BadRequest, attach.StatusCode);
        Assert.Contains("Content type 'text/html' is not allowed for property documents.",
            await attach.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0, await AttachedCountAsync(factory, propertyId));
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/png")]
    [InlineData("image/jpeg")]
    [InlineData("image/webp")]
    public async Task Attach_AcceptsEveryAllowListedType(string contentType)
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        var propertyId = await SeedPropertyAsync(factory);
        var fileId = await SeedFileAsync(factory, contentType: contentType);

        var attach = await client.PostAsJsonAsync(
            FilesPath(propertyId), new AttachPropertyFileRequest { FileMetadataId = fileId });

        Assert.Equal(HttpStatusCode.Created, attach.StatusCode);
    }

    [Fact]
    public async Task Attach_AnUnknownFile_IsNotFound()
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        var propertyId = await SeedPropertyAsync(factory);

        var attach = await client.PostAsJsonAsync(
            FilesPath(propertyId), new AttachPropertyFileRequest { FileMetadataId = Guid.NewGuid() });

        Assert.Equal(HttpStatusCode.NotFound, attach.StatusCode);
    }

    // ── AC 7, 8: duplicates and no cap ─────────────────────────────────────────

    [Fact]
    public async Task Attach_TheSameFileTwiceToOneProperty_IsConflict_ButTwoPropertiesMayShareIt()
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        var first = await SeedPropertyAsync(factory);
        var second = await SeedPropertyAsync(factory, name: "Cabin");
        var fileId = await SeedFileAsync(factory);
        var body = new AttachPropertyFileRequest { FileMetadataId = fileId };

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(FilesPath(first), body)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(FilesPath(first), body)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(FilesPath(second), body)).StatusCode);
        Assert.Equal(1, await AttachedCountAsync(factory, first));
    }

    [Fact]
    public async Task Attach_SixtyFiles_AllSucceed_BecauseThereIsNoCap()
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        var propertyId = await SeedPropertyAsync(factory);

        for (var i = 0; i < 60; i++)
        {
            await AttachAsync(factory, client, propertyId);
        }

        Assert.Equal(60, (await client.GetFromJsonAsync<List<ExistingPropertyFile>>(FilesPath(propertyId)))!.Count);
    }

    // ── AC 11, 15: not found ───────────────────────────────────────────────────

    [Fact]
    public async Task AnUnknownProperty_IsNotFound_OnEveryEndpoint()
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        await EnsureCreatedAsync(factory);
        var fileId = await SeedFileAsync(factory);
        var missing = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(
            FilesPath(missing), new AttachPropertyFileRequest { FileMetadataId = fileId })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(FilesPath(missing))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(FilePath(missing, fileId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(FilePath(missing, fileId))).StatusCode);
    }

    [Fact]
    public async Task APropertyWithNoDocuments_ListsAnEmptyArray()
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        var propertyId = await SeedPropertyAsync(factory);

        var response = await client.GetAsync(FilesPath(propertyId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AFileAttachedToA_IsNotFoundThroughB()
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        var a = await SeedPropertyAsync(factory);
        var b = await SeedPropertyAsync(factory, name: "Cabin");
        var fileId = await AttachAsync(factory, client, a);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(FilePath(b, fileId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(FilePath(b, fileId))).StatusCode);

        Assert.Equal(1, await AttachedCountAsync(factory, a));
    }

    // ── AC 12, 13, 14: limits unchanged, no leaked personal data, no over-posting ──

    [Fact]
    public async Task PropertyLimits_AreUnchanged()
    {
        var factory = Factory;
        using var client = factory.ClientFor([PermissionClaims.PropertiesRead]);
        await EnsureCreatedAsync(factory);

        using var document = JsonDocument.Parse(await client.GetStringAsync(LimitsPath));

        Assert.Equal(["maxSmartTagsPerProperty"], document.RootElement.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task TheList_CarriesNoIssuerNameAndNoPropertyPersonalData()
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        var propertyId = await SeedPropertyAsync(factory, city: "Trondheim-Unique-City");
        var contactId = await SeedContactAsync(factory);
        await AttachAsync(factory, client, propertyId, issuedBy: contactId);

        var body = await client.GetStringAsync(FilesPath(propertyId));

        Assert.Contains(contactId.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Acme", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Trondheim-Unique-City", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Maple St house", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Attach_IgnoresNestedObjectsAndABodyPropertyId()
    {
        var factory = Factory;
        using var client = factory.ClientFor(ReadWriteWithFiles);
        var target = await SeedPropertyAsync(factory);
        var decoy = await SeedPropertyAsync(factory, name: "Decoy");
        var contactId = await SeedContactAsync(factory);
        var fileId = await SeedFileAsync(factory);

        var attach = await client.PostAsync(FilesPath(target), Json($$"""
            {
              "fileMetadataId": "{{fileId}}",
              "propertyId": "{{decoy}}",
              "issuedBy": "{{contactId}}",
              "fileMetadata": { "id": "{{fileId}}", "fileName": "renamed.exe", "contentType": "text/html" },
              "property": { "propertyId": "{{decoy}}", "name": "Hijacked" },
              "contact": { "contactId": "{{contactId}}", "normalizedName": "hijacked" }
            }
            """));

        Assert.Equal(HttpStatusCode.Created, attach.StatusCode);
        Assert.Equal(1, await AttachedCountAsync(factory, target));
        Assert.Equal(0, await AttachedCountAsync(factory, decoy));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        var metadata = await db.FileMetadata.AsNoTracking().SingleAsync(m => m.Id == fileId);
        Assert.Equal("deed.pdf", metadata.FileName);
        Assert.Equal("application/pdf", metadata.ContentType);
        Assert.Equal("Decoy", (await db.Properties.AsNoTracking().SingleAsync(p => p.PropertyId == decoy)).Name);
        Assert.Equal("acme corp", (await db.Contacts.AsNoTracking().SingleAsync(c => c.ContactId == contactId)).NormalizedName);
        Assert.Equal(1, await db.Contacts.CountAsync());
        Assert.Equal(2, await db.Properties.CountAsync());
    }

    // ── AC 17: the property delete removes the links, not the files ────────────

    [Fact]
    public async Task DeletingTheProperty_RemovesItsLinks_AndKeepsTheFile()
    {
        var factory = Factory;
        using var client = factory.ClientFor([.. ReadWriteWithFiles, PermissionClaims.PropertiesDelete]);
        var propertyId = await SeedPropertyAsync(factory);
        var fileId = await AttachAsync(factory, client, propertyId);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(PropertyPath(propertyId))).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        Assert.False(await db.PropertyFiles.AnyAsync(f => f.PropertyId == propertyId));
        Assert.True(await db.FileMetadata.AnyAsync(m => m.Id == fileId));
    }

    // ── AC 20: one allow-list ──────────────────────────────────────────────────

    /// <summary>
    /// The document content-type allow-list is declared once, in <c>DocumentContentTypes</c>, and both
    /// attach paths reach it through the one shared helper — a second copy is the drift-prone duplicate
    /// issue #210 §6 forbids. (Other surfaces' upload lists, e.g. tax statements, are separate rules.)
    /// </summary>
    [Fact]
    public void TheDocumentAllowList_IsDeclaredExactlyOnce()
    {
        var root = SourceTree.Root;
        var declaration = File.ReadAllText(Path.Combine(root, "Odyssey.Dtos", "Finance", "DocumentContentTypes.cs"));
        Assert.Contains("\"application/pdf\"", declaration, StringComparison.Ordinal);

        var helper = File.ReadAllText(Path.Combine(root, "Odyssey.Api", "DocumentAttachmentExtensions.cs"));
        Assert.Contains("DocumentContentTypes.Allowed", helper, StringComparison.Ordinal);
        Assert.DoesNotContain("\"application/pdf\"", helper, StringComparison.Ordinal);

        foreach (var controller in new[] { "ContractFilesController.cs", "PropertyFilesController.cs" })
        {
            var source = File.ReadAllText(Path.Combine(root, "Odyssey.Api", "Controllers", controller));
            Assert.Contains("ValidateAttachableDocumentAsync", source, StringComparison.Ordinal);
            Assert.DoesNotContain("\"application/pdf\"", source, StringComparison.Ordinal);
            Assert.DoesNotContain("AllowedContentTypes", source, StringComparison.Ordinal);
        }
    }

    // ── AC 24: the read-path crossover stays safe ──────────────────────────────

    /// <summary>
    /// Issue #210 §7.3 accepts that <c>properties.read</c> returns file metadata and bytes because no role
    /// holds it without <c>files.read</c>. A role-mapping change that breaks that premise must fail here,
    /// not widen file exposure through the property surface silently.
    /// </summary>
    [Fact]
    public void EveryRoleHoldingPropertiesRead_AlsoHoldsFilesRead()
    {
        var offenders = RolePermissions.RoleClaimMap
            .Where(role => role.Claims.Contains(PermissionClaims.PropertiesRead)
                && !role.Claims.Contains(PermissionClaims.FilesRead))
            .Select(role => role.RoleName)
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "Issue #210 §7.3: these roles hold properties.read without files.read, so the property "
            + "document list and download would expose file data they cannot otherwise read. Revisit the "
            + "property-document read path before changing the role mapping: " + string.Join(", ", offenders));
        Assert.Contains(RolePermissions.RoleClaimMap, role => role.Claims.Contains(PermissionClaims.PropertiesRead));
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<Guid> AttachAsync(
        OdysseyApiFactory factory,
        HttpClient client,
        Guid propertyId,
        Guid? issuedBy = null,
        byte[]? content = null)
    {
        var fileId = await SeedFileAsync(factory, content: content, issuedBy: issuedBy);
        var attach = await client.PostAsJsonAsync(
            FilesPath(propertyId), new AttachPropertyFileRequest { FileMetadataId = fileId });
        attach.EnsureSuccessStatusCode();
        return fileId;
    }

    private static async Task<Guid> SeedFileAsync(
        OdysseyApiFactory factory, string contentType = "application/pdf", byte[]? content = null, Guid? issuedBy = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        await db.Database.EnsureCreatedAsync();

        var bytes = content ?? [1, 2, 3];
        var blobContent = bytes;
        var metadata = new FileMetadata
        {
            Id = Guid.NewGuid(),
            UploadedByUserId = ActorUserId,
            FileName = "deed.pdf",
            ContentType = contentType,
            SizeBytes = bytes.Length,
            Sha256Hash = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            UploadedAtUtc = DateTime.UtcNow,
            FinanceStoredObjectId = await StoredFileFixtures.PutAsync(scope.ServiceProvider, blobContent),
            IssuedBy = issuedBy,
        };
        db.FileMetadata.Add(metadata);
        await db.SaveChangesAsync();
        return metadata.Id;
    }

    private static async Task<Guid> SeedContactAsync(OdysseyApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        await db.Database.EnsureCreatedAsync();

        var contact = new Contact
        {
            ExternalUid = $"urn:uuid:{Guid.NewGuid()}",
            NormalizedName = "acme corp",
            Type = ContactType.Organization,
            OrganizationDetails = new() { LegalName = "Acme Corp" },
        };
        db.Contacts.Add(contact);
        await db.SaveChangesAsync();
        return contact.ContactId;
    }

    private static async Task SeedActorProfileAsync(OdysseyApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        await db.Database.EnsureCreatedAsync();

        db.Users.Add(new ApplicationUser { Id = ActorUserId, UserName = ActorEmail, Email = ActorEmail });
        db.UserProfiles.Add(new UserProfile { UserId = ActorUserId, DisplayName = DisplayName });
        await db.SaveChangesAsync();
    }

    private static async Task<int> AttachedCountAsync(OdysseyApiFactory factory, Guid propertyId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        return await db.PropertyFiles.CountAsync(f => f.PropertyId == propertyId);
    }

    /// <summary>The class's shared host: every caller's claims travel per request (<see cref="SharedApiHostClients"/>).</summary>
    public sealed class Host() : ApiFactory(permissions: null);
}
