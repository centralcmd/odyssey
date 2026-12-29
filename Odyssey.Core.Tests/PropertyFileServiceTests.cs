using Odyssey.Core.Locations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Core.FileStorage;
using Odyssey.Testing.FileStorage;
using Odyssey.Core.Finance;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// Fast coverage for <see cref="PropertyFileService"/> (issue #210): attach, list order and scoping, detach, the duplicate
/// conflict and the unknown-property answers. Also AC 17: a property delete removes its document links but not the files.
/// </summary>
public class PropertyFileServiceTests
{
    private const string TestUserId = "test-user";
    private static readonly DateTimeOffset Start = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private static PropertyFileService Service(OdysseyContext context, TimeProvider? clock = null) =>
        new(context, clock ?? new FakeTimeProvider(Start));

    private static async Task<Guid> SeedProperty(OdysseyContext context, string name = "Storgata 14") =>
        (await new PropertyService(context, TestContextFactory.ContactLookup(context)).Create(PropertyTestData.House(name), userId: null, claims: LocationClaims.Trusted)).PropertyId;

    private static async Task<Guid> SeedFile(OdysseyContext context, string fileName = "deed.pdf")
    {
        var metadata = await StoredFileFixtures.StageFileAsync(
            context, TestFileStores.For(context).Writer, [1, 2, 3], fileName, uploadedByUserId: TestUserId,
            uploadedAtUtc: Start.UtcDateTime);
        await context.SaveChangesAsync();
        return metadata.Id;
    }

    // ── Attach ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AttachFile_ReturnsTheFileWithItsDetails_AttributedToTheCaller()
    {
        await using var context = TestContextFactory.Create();
        var service = Service(context);
        var propertyId = await SeedProperty(context);
        var fileId = await SeedFile(context);
        var file = await context.FileMetadata.SingleAsync();
        file.FileType = FileType.Deed;
        file.ValidFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        file.IssuedBy = Guid.NewGuid();

        var attached = await service.AttachFile(
            propertyId, new AttachPropertyFileRequest { FileMetadataId = fileId }, TestUserId);

        Assert.NotNull(attached);
        Assert.Equal(propertyId, attached!.PropertyId);
        Assert.Equal(fileId, attached.FileMetadata.Id);
        Assert.Equal("deed.pdf", attached.FileMetadata.FileName);
        Assert.Equal((FileType.Deed, file.ValidFrom, file.IssuedBy),
            (attached.FileMetadata.FileType, attached.FileMetadata.ValidFrom, attached.FileMetadata.IssuedBy));
        Assert.Equal(TestUserId, attached.AttachedByUserId);
        Assert.Equal(Start.UtcDateTime, attached.AttachedAtUtc);
        Assert.Null(attached.AttachedByName);

        var stored = await context.PropertyFiles.SingleAsync();
        Assert.Equal(attached.PropertyFileId, stored.PropertyFileId);
    }

    [Fact]
    public async Task AttachFile_UnknownProperty_ReturnsNull_AndStoresNothing()
    {
        await using var context = TestContextFactory.Create();
        var fileId = await SeedFile(context);

        var attached = await Service(context).AttachFile(
            Guid.NewGuid(), new AttachPropertyFileRequest { FileMetadataId = fileId }, TestUserId);

        Assert.Null(attached);
        Assert.False(await context.PropertyFiles.AnyAsync());
    }

    [Fact]
    public async Task AttachFile_Twice_IsAConflict_AndStoresOneRow()
    {
        await using var context = TestContextFactory.Create();
        var service = Service(context);
        var propertyId = await SeedProperty(context);
        var fileId = await SeedFile(context);
        var request = new AttachPropertyFileRequest { FileMetadataId = fileId };

        await service.AttachFile(propertyId, request, TestUserId);
        var error = await Assert.ThrowsAsync<DomainConflictException>(
            () => service.AttachFile(propertyId, request, TestUserId));

        Assert.Contains(fileId.ToString(), error.Message);
        Assert.Single(context.PropertyFiles);
    }

    [Fact]
    public async Task AttachFile_SameFileToTwoProperties_IsAllowed()
    {
        await using var context = TestContextFactory.Create();
        var service = Service(context);
        var first = await SeedProperty(context, "First");
        var second = await SeedProperty(context, "Second");
        var fileId = await SeedFile(context);

        await service.AttachFile(first, new AttachPropertyFileRequest { FileMetadataId = fileId }, TestUserId);
        await service.AttachFile(second, new AttachPropertyFileRequest { FileMetadataId = fileId }, TestUserId);

        Assert.Equal(2, await context.PropertyFiles.CountAsync());
    }

    // ── List ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetFiles_NullForAnUnknownProperty_EmptyForOneWithoutDocuments()
    {
        await using var context = TestContextFactory.Create();
        var service = Service(context);

        Assert.Null(await service.GetFiles(Guid.NewGuid()));
        Assert.Empty((await service.GetFiles(await SeedProperty(context)))!);
    }

    [Fact]
    public async Task GetFiles_IsOldestAttachmentFirst_AndScopedToTheProperty()
    {
        await using var context = TestContextFactory.Create();
        var clock = new FakeTimeProvider(Start);
        var service = Service(context, clock);
        var propertyId = await SeedProperty(context, "Mine");
        var otherId = await SeedProperty(context, "Other");
        var later = await SeedFile(context, "a-later.pdf");
        var earlier = await SeedFile(context, "z-earlier.pdf");
        var elsewhere = await SeedFile(context, "elsewhere.pdf");

        await service.AttachFile(propertyId, new AttachPropertyFileRequest { FileMetadataId = later }, TestUserId);
        clock.AdjustTime(Start.AddDays(-1));
        await service.AttachFile(propertyId, new AttachPropertyFileRequest { FileMetadataId = earlier }, TestUserId);
        clock.AdjustTime(Start.AddDays(-2));
        await service.AttachFile(otherId, new AttachPropertyFileRequest { FileMetadataId = elsewhere }, TestUserId);

        var files = await service.GetFiles(propertyId);

        Assert.Equal(["z-earlier.pdf", "a-later.pdf"], files!.Select(f => f.FileMetadata.FileName));
        Assert.All(files!, f => Assert.Equal(propertyId, f.PropertyId));
        Assert.Equal(["elsewhere.pdf"], (await service.GetFiles(otherId))!.Select(f => f.FileMetadata.FileName));
    }

    // ── Detach ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DetachFile_RemovesTheLinkOnly_AndReportsAbsence()
    {
        await using var context = TestContextFactory.Create();
        var service = Service(context);
        var propertyId = await SeedProperty(context);
        var fileId = await SeedFile(context);
        await service.AttachFile(propertyId, new AttachPropertyFileRequest { FileMetadataId = fileId }, TestUserId);

        Assert.False(await service.DetachFile(Guid.NewGuid(), fileId));
        Assert.True(await service.DetachFile(propertyId, fileId));
        Assert.False(await service.DetachFile(propertyId, fileId));

        Assert.False(await context.PropertyFiles.AnyAsync());
        Assert.True(await context.FileMetadata.AnyAsync(f => f.Id == fileId));
        Assert.Equal(StoredObjectState.Committed, Assert.Single(context.StoredObjects).State);
    }

    [Fact]
    public async Task IsFileAttached_IsScopedToThePair()
    {
        await using var context = TestContextFactory.Create();
        var service = Service(context);
        var propertyId = await SeedProperty(context);
        var otherId = await SeedProperty(context, "Other");
        var fileId = await SeedFile(context);
        await service.AttachFile(propertyId, new AttachPropertyFileRequest { FileMetadataId = fileId }, TestUserId);

        Assert.True(await service.IsFileAttached(propertyId, fileId));
        Assert.False(await service.IsFileAttached(otherId, fileId));
        Assert.True(await service.PropertyExists(otherId));
        Assert.False(await service.PropertyExists(Guid.NewGuid()));
    }

    // ── AC 17: a property delete removes its links, never the files ───────────

    [Fact]
    public async Task PropertyDelete_RemovesItsDocumentLinks_ButKeepsTheFilesAndOtherPropertiesLinks()
    {
        await using var context = TestContextFactory.Create();
        var service = Service(context);
        var propertyId = await SeedProperty(context);
        var otherId = await SeedProperty(context, "Other");
        var first = await SeedFile(context, "deed.pdf");
        var second = await SeedFile(context, "valuation.pdf");
        await service.AttachFile(propertyId, new AttachPropertyFileRequest { FileMetadataId = first }, TestUserId);
        await service.AttachFile(propertyId, new AttachPropertyFileRequest { FileMetadataId = second }, TestUserId);
        await service.AttachFile(otherId, new AttachPropertyFileRequest { FileMetadataId = first }, TestUserId);

        Assert.True(await new PropertyService(context, TestContextFactory.ContactLookup(context)).Delete(propertyId, userId: null));

        var remaining = Assert.Single(context.PropertyFiles);
        Assert.Equal(otherId, remaining.PropertyId);
        Assert.Equal(2, await context.FileMetadata.CountAsync());
        Assert.Equal(2, await context.StoredObjects.CountAsync(o => o.State == StoredObjectState.Committed));
    }
}
