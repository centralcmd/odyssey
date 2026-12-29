// EF1002 flags interpolation into raw SQL. Every value interpolated below is a Guid this test generated itself, and the
// deletes are deliberately issued outside the services, so the ENGINE resolves the foreign key.
#pragma warning disable EF1002

using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Odyssey.Context;
using Odyssey.Core;
using Odyssey.Core.Finance;
using Odyssey.Core.Journal;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Odyssey.Testing.FileStorage;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The relational half of a file's document details (issue #792): the issuer's <c>SET NULL</c> key, the reference guard's
/// matching statement, and the race between an issuer's check and its save.
/// </summary>
/// <remarks>
/// None of this is observable on the fast tiers: the EF InMemory provider enforces no foreign keys, and
/// <see cref="ContactReferenceGuard"/>'s statements throw on it.
/// </remarks>
[Collection(MariaDbCollection.Name)]
public class FileDetailsRelationalTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_file_details";
    private const string Uploader = "file-details-uploader";

    private static readonly DateTime Anchor = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Read back from the engine rather than the model. <c>SET NULL</c> is explicit: EF's default for an optional
    /// relationship emits <c>RESTRICT</c>, under which any contact that ever issued a document would be undeletable.
    /// </summary>
    [SkippableFact]
    public async Task The_issuer_key_is_SET_NULL_and_indexed()
    {
        await using var context = await MigratedContextAsync();

        Assert.Equal("SET NULL", await MigrationSeam.ScalarAsync(context, """
            SELECT r.DELETE_RULE
            FROM information_schema.KEY_COLUMN_USAGE k
            JOIN information_schema.REFERENTIAL_CONSTRAINTS r
              ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME
            WHERE k.CONSTRAINT_SCHEMA = DATABASE() AND k.TABLE_NAME = 'FileMetadata' AND k.COLUMN_NAME = 'IssuedBy'
              AND k.REFERENCED_TABLE_NAME = 'Contacts'
            """));
        Assert.Equal(1L, await MigrationSeam.CountAsync(context, """
            SELECT COUNT(*) FROM information_schema.STATISTICS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'FileMetadata' AND INDEX_NAME = 'IX_FileMetadata_IssuedBy'
            """));
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_the_issuing_contact_clears_the_issuer_and_keeps_the_file(bool throughTheGuard)
    {
        await using var context = await MigratedContextAsync();
        var contactId = await SeedContactAsync(context);
        var fileId = await SeedFileAsync(context, contactId);

        if (throughTheGuard)
        {
            await new ContactReferenceGuard(context).ClearAndCascadeReferencesAsync(contactId);
        }
        else
        {
            await context.Database.ExecuteSqlRawAsync($"DELETE FROM `Contacts` WHERE `ContactId` = '{contactId}'");
        }

        await using var verify = NewContext();
        var row = await verify.FileMetadata.AsNoTracking().SingleAsync(f => f.Id == fileId);
        Assert.Null(row.IssuedBy);
        Assert.Equal((FileType.Signed, Anchor, Anchor.AddYears(1)), (row.FileType, row.ValidFrom, row.ValidTo));
        Assert.Equal(throughTheGuard, await verify.Contacts.AnyAsync(c => c.ContactId == contactId));
    }

    /// <summary>The highest ordinal is stored as itself: a plain int with no CHECK, so a new type is not a migration.</summary>
    [SkippableFact]
    public async Task Every_type_round_trips_as_its_ordinal()
    {
        await using var context = await MigratedContextAsync();
        var fileId = await SeedFileAsync(context);

        foreach (var type in Enum.GetValues<FileType>())
        {
            await Service(context).UpdateFileMetadataAsync(
                fileId, new UpdateFileMetadataRequest { Details = new FileDetails { FileType = type } }, Uploader);

            Assert.Equal((int)type, Convert.ToInt32(
                await MigrationSeam.ScalarAsync(context, $"SELECT `FileType` FROM `FileMetadata` WHERE `Id` = '{fileId}'"),
                CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// The issuer is deleted after the check says it exists: the engine refuses the key, and the caller is told what the
    /// check would have said instead of getting a 500.
    /// </summary>
    [SkippableFact]
    public async Task An_issuer_deleted_between_the_check_and_the_save_is_a_refusal_on_the_issuer()
    {
        await using var context = await MigratedContextAsync();
        var fileId = await SeedFileAsync(context);
        var issuer = await SeedContactAsync(context);

        await using var racing = NewContext(new DeleteContactBeforeSave(issuer, () => NewContext()));

        var refusal = await Assert.ThrowsAsync<DomainValidationException>(() => Service(racing).UpdateFileMetadataAsync(
            fileId, new UpdateFileMetadataRequest { Details = new FileDetails { FileType = FileType.Invoice, IssuedBy = issuer } }, Uploader));

        Assert.Contains("IssuedBy", refusal.Errors!.Keys);
        await using var verify = NewContext();
        Assert.Equal(FileType.Signed, (await verify.FileMetadata.AsNoTracking().SingleAsync(f => f.Id == fileId)).FileType);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static FileService Service(OdysseyContext context) =>
        new(context, new FileValidationService(), contactLookup: new ContactLookup(context));

    /// <summary>Deletes the contact on another connection once the check has passed, just before the row is written.</summary>
    private sealed class DeleteContactBeforeSave(Guid contactId, Func<OdysseyContext> newContext) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await using var other = newContext();
            await other.Database.ExecuteSqlRawAsync($"DELETE FROM `Contacts` WHERE `ContactId` = '{contactId}'", cancellationToken);
            return result;
        }
    }

    private static async Task<Guid> SeedContactAsync(OdysseyContext context)
    {
        var contact = new Contact
        {
            ContactId = Guid.NewGuid(),
            ExternalUid = $"urn:uuid:{Guid.NewGuid()}",
            NormalizedName = "THE LANDLORD",
            Type = ContactType.Organization,
            OrganizationDetails = new() { LegalName = "The landlord" },
        };
        context.Contacts.Add(contact);
        await context.SaveChangesAsync();
        return contact.ContactId;
    }

    private static async Task<Guid> SeedFileAsync(OdysseyContext context, Guid? issuedBy = null)
    {
        await AttributionUsers.EnsureAsync(context, Uploader);
        var file = new FileMetadata
        {
            Id = Guid.NewGuid(),
            UploadedByUserId = Uploader,
            FileName = "agreement.pdf",
            ContentType = "application/pdf",
            SizeBytes = 3,
            Sha256Hash = Guid.NewGuid().ToString("N"),
            FinanceStoredObjectId = StoredFileFixtures.AddStoredObjectRow(context),
            UploadedAtUtc = Anchor,
            FileType = FileType.Signed,
            ValidFrom = Anchor,
            ValidTo = Anchor.AddYears(1),
            IssuedAt = Anchor.AddDays(-14),
            IssuedBy = issuedBy,
        };
        context.FileMetadata.Add(file);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return file.Id;
    }

    // ── Fixture plumbing ───────────────────────────────────────────────────────

    private async Task<OdysseyContext> MigratedContextAsync()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateMigratedDatabaseAsync(Database);
        return NewContext();
    }

    private OdysseyContext NewContext(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<OdysseyContext>()
            .UseMySql(fixture.ConnectionStringFor(Database), ServerVersion.AutoDetect(fixture.OdysseyConnectionString))
            .AddInterceptors(interceptors)
            .Options);
}
