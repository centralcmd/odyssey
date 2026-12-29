// EF1002 flags interpolation into ExecuteSqlRawAsync. Every value interpolated below is a Guid or a
// literal this test generated itself — there is no external input — and the deletes are deliberately
// issued outside the services, so the ENGINE resolves the foreign keys rather than application code.
#pragma warning disable EF1002

using Odyssey.Core.Locations;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Testing.FileStorage;
using Odyssey.Core;
using Odyssey.Core.Finance;
using Odyssey.Core.Journal;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The relational half of issue #210. AC 16: the declared on-delete
/// behaviours observed firing at the engine (property and file <c>CASCADE</c>; attaching user
/// <c>SET NULL</c>), the property delete leaving the files themselves in place, and the unique
/// <c>(PropertyId, FileMetadataId)</c> index.
/// </summary>
/// <remarks>
/// None of this is observable on the fast tiers: the EF InMemory provider enforces no foreign keys and
/// no unique indexes and runs no migrations. The file's own issuer key is in
/// <see cref="FileDetailsRelationalTests"/>.
/// </remarks>
[Collection(MariaDbCollection.Name)]
public class PropertyFileRelationalTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_property_files";
    private const string Attacher = "property-doc-attacher";

    private static readonly DateTime Anchor = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // ── Schema ───────────────────────────────────────────────────────────────

    /// <summary>Every foreign key the table carries has the on-delete behaviour issue #210 §4 names.</summary>
    [SkippableFact]
    public async Task Every_foreign_key_carries_the_declared_on_delete_behaviour_and_the_pair_is_unique()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigrateAsync();

        await using var context = NewContext();
        var rules = await context.Database
            .SqlQuery<ForeignKeyRule>($"""
                SELECT k.COLUMN_NAME AS ColumnName, k.REFERENCED_TABLE_NAME AS ReferencedTable, r.DELETE_RULE AS DeleteRule
                FROM information_schema.KEY_COLUMN_USAGE k
                JOIN information_schema.REFERENTIAL_CONSTRAINTS r
                  ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA
                 AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME
                WHERE k.CONSTRAINT_SCHEMA = DATABASE()
                  AND k.TABLE_NAME = 'PropertyFiles'
                ORDER BY k.COLUMN_NAME
                """)
            .ToListAsync();

        Assert.Equal(
        [
            new ForeignKeyRule("AttachedByUserId", "AspNetUsers", "SET NULL"),
            new ForeignKeyRule("FileMetadataId", "FileMetadata", "CASCADE"),
            new ForeignKeyRule("PropertyId", "Properties", "CASCADE"),
        ], rules);

        var unique = await context.Database.SqlQuery<string>($"""
            SELECT CONCAT(COLUMN_NAME, ':', NON_UNIQUE) AS Value
            FROM information_schema.STATISTICS
            WHERE TABLE_SCHEMA = DATABASE()
              AND TABLE_NAME = 'PropertyFiles'
              AND INDEX_NAME = 'IX_PropertyFiles_PropertyId_FileMetadataId'
            ORDER BY SEQ_IN_INDEX
            """).ToListAsync();
        Assert.Equal(["PropertyId:0", "FileMetadataId:0"], unique);
    }

    // ── AC 16: the constraints firing at the engine ──────────────────────────

    /// <summary>
    /// Deleting a property at the ENGINE takes its document links with it, leaves another property's link
    /// to the same file alone, and leaves the file's metadata and bytes in place.
    /// </summary>
    [SkippableFact]
    public async Task Deleting_a_property_cascades_its_links_and_keeps_the_file_and_its_blob()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigrateAsync();

        Guid doomed, surviving, fileId;
        await using (var context = NewContext())
        {
            await AttributionUsers.EnsureAsync(context, Attacher);
            doomed = await SeedPropertyAsync(context, "Doomed");
            surviving = await SeedPropertyAsync(context, "Survivor");
            fileId = await SeedFileAsync(context);
            await SeedLinkAsync(context, doomed, fileId);
            await SeedLinkAsync(context, surviving, fileId);

            await context.Database.ExecuteSqlRawAsync($"DELETE FROM `Properties` WHERE `PropertyId` = '{doomed}'");
        }

        await using var verify = NewContext();
        Assert.False(await verify.PropertyFiles.AnyAsync(f => f.PropertyId == doomed));
        Assert.True(await verify.PropertyFiles.AnyAsync(f => f.PropertyId == surviving));
        var metadata = await verify.FileMetadata.AsNoTracking().SingleAsync(f => f.Id == fileId);
        Assert.True(await verify.StoredObjects.AnyAsync(o => o.Id == metadata.FinanceStoredObjectId && o.State == StoredObjectState.Committed));
    }

    /// <summary>AC 17 on the real provider: the service delete removes the links and keeps the file.</summary>
    [SkippableFact]
    public async Task The_service_delete_removes_the_links_and_keeps_the_file()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigrateAsync();

        Guid propertyId, fileId;
        await using (var context = NewContext())
        {
            await AttributionUsers.EnsureAsync(context, Attacher);
            propertyId = await SeedPropertyAsync(context, "Doomed");
            fileId = await SeedFileAsync(context);
            await Service(context).AttachFile(propertyId, new AttachPropertyFileRequest { FileMetadataId = fileId }, Attacher);

            Assert.True(await new PropertyService(context, new ContactLookup(context)).Delete(propertyId, userId: null));
        }

        await using var verify = NewContext();
        Assert.False(await verify.Properties.AnyAsync());
        Assert.False(await verify.PropertyFiles.AnyAsync());
        Assert.True(await verify.FileMetadata.AnyAsync(f => f.Id == fileId));
        var kept = await verify.FileMetadata.AsNoTracking().SingleAsync(f => f.Id == fileId);
        Assert.Equal(StoredObjectState.Committed, (await verify.StoredObjects.SingleAsync(o => o.Id == kept.FinanceStoredObjectId)).State);
    }

    [SkippableFact]
    public async Task Deleting_the_file_cascades_the_link_and_keeps_the_property()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigrateAsync();

        Guid propertyId, fileId;
        await using (var context = NewContext())
        {
            await AttributionUsers.EnsureAsync(context, Attacher);
            propertyId = await SeedPropertyAsync(context, "Storgata 14");
            fileId = await SeedFileAsync(context);
            await SeedLinkAsync(context, propertyId, fileId);

            await context.Database.ExecuteSqlRawAsync($"DELETE FROM `FileMetadata` WHERE `Id` = '{fileId}'");
        }

        await using var verify = NewContext();
        Assert.False(await verify.PropertyFiles.AnyAsync());
        Assert.True(await verify.Properties.AnyAsync(p => p.PropertyId == propertyId));
    }

    [SkippableFact]
    public async Task Deleting_the_attaching_user_nulls_the_attribution_and_keeps_the_document()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigrateAsync();

        Guid linkId;
        await using (var context = NewContext())
        {
            // The file is uploaded by someone else, so the user delete cannot reach the link through the
            // FileMetadata.UploadedByUserId key instead.
            await AttributionUsers.EnsureAsync(context, Attacher, "property-doc-uploader");
            linkId = await SeedLinkAsync(
                context, await SeedPropertyAsync(context, "Storgata 14"), await SeedFileAsync(context, "property-doc-uploader"));

            await context.Database.ExecuteSqlRawAsync($"DELETE FROM `AspNetUsers` WHERE `Id` = '{Attacher}'");
        }

        await using var verify = NewContext();
        var row = await verify.PropertyFiles.AsNoTracking().SingleAsync(f => f.PropertyFileId == linkId);
        Assert.Null(row.AttachedByUserId);
        Assert.Equal(Anchor, row.AttachedAtUtc);
    }

    /// <summary>
    /// The unique index is the backstop the service pre-check cannot be: a second row for one pair written
    /// straight through EF, past the service, is refused by the engine.
    /// </summary>
    [SkippableFact]
    public async Task The_unique_index_rejects_a_second_link_for_the_same_pair()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigrateAsync();

        Guid propertyId, fileId;
        await using (var context = NewContext())
        {
            await AttributionUsers.EnsureAsync(context, Attacher);
            propertyId = await SeedPropertyAsync(context, "Storgata 14");
            fileId = await SeedFileAsync(context);
            await SeedLinkAsync(context, propertyId, fileId);
        }

        await using (var context = NewContext())
        {
            context.PropertyFiles.Add(NewLink(propertyId, fileId));
            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        }

        await using var verify = NewContext();
        Assert.Equal(1, await verify.PropertyFiles.CountAsync());
    }

    /// <summary>Two concurrent attaches of one pair race to the unique index; exactly one row lands.</summary>
    [SkippableFact]
    public async Task Two_concurrent_attaches_of_the_same_pair_yield_exactly_one_row()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigrateAsync();

        Guid propertyId, fileId;
        await using (var seed = NewContext())
        {
            await AttributionUsers.EnsureAsync(seed, Attacher);
            propertyId = await SeedPropertyAsync(seed, "Storgata 14");
            fileId = await SeedFileAsync(seed);
        }

        await using var first = NewContext();
        await using var second = NewContext();

        var outcomes = await Task.WhenAll(
            AttemptAsync(Service(first), propertyId, fileId),
            AttemptAsync(Service(second), propertyId, fileId));

        Assert.Equal(1, outcomes.Count(succeeded => succeeded));
        await using var verify = NewContext();
        Assert.Equal(1, await verify.PropertyFiles.CountAsync());

        static async Task<bool> AttemptAsync(PropertyFileService service, Guid propertyId, Guid fileId)
        {
            try
            {
                await service.AttachFile(propertyId, new AttachPropertyFileRequest { FileMetadataId = fileId }, Attacher);
                return true;
            }
            catch (Exception exception) when (exception is DbUpdateException or DomainConflictException)
            {
                return false;
            }
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static PropertyFileService Service(OdysseyContext context) =>
        new(context);

    private static async Task<Guid> SeedPropertyAsync(OdysseyContext context, string name) =>
        (await new PropertyService(context, new ContactLookup(context)).Create(new NewProperty
        {
            Name = name,
            Description = "Residence",
            Type = PropertyType.RealEstate,
            CurrencyCode = "USD",
            RealEstateDetails = new RealEstateDetailsDto { Kind = RealEstateKind.House, City = "Oslo", CountryCode = "NO" },
        }, userId: null, claims: LocationClaims.Trusted)).PropertyId;

    private static async Task<Guid> SeedFileAsync(OdysseyContext context, string uploaderId = Attacher)
    {
        byte[] blobContent = [1, 2, 3];
        var metadata = new FileMetadata
        {
            Id = Guid.NewGuid(),
            UploadedByUserId = uploaderId,
            FileName = "deed.pdf",
            ContentType = "application/pdf",
            SizeBytes = 3,
            Sha256Hash = Guid.NewGuid().ToString("N"),
            FinanceStoredObjectId = StoredFileFixtures.AddStoredObjectRow(context),
            UploadedAtUtc = Anchor,
        };
        context.FileMetadata.Add(metadata);
        await context.SaveChangesAsync();
        return metadata.Id;
    }

    private static PropertyFile NewLink(Guid propertyId, Guid fileId) => new()
    {
        PropertyFileId = Guid.NewGuid(),
        PropertyId = propertyId,
        FileMetadataId = fileId,
        AttachedByUserId = Attacher,
        AttachedAtUtc = Anchor,
    };

    private static async Task<Guid> SeedLinkAsync(OdysseyContext context, Guid propertyId, Guid fileId)
    {
        var link = NewLink(propertyId, fileId);
        context.PropertyFiles.Add(link);
        await context.SaveChangesAsync();
        return link.PropertyFileId;
    }

    private sealed record ForeignKeyRule(string ColumnName, string ReferencedTable, string DeleteRule);

    // ── Fixture plumbing ───────────────────────────────────────────────────────

    private async Task MigrateAsync()
    {
        await fixture.CreateMigratedDatabaseAsync(Database);
    }

    private OdysseyContext NewContext() =>
        new(new DbContextOptionsBuilder<OdysseyContext>()
            .UseMySql(fixture.ConnectionStringFor(Database), ServerVersion.AutoDetect(fixture.OdysseyConnectionString))
            .Options);
}
