using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Core.FileStorage;
using Odyssey.Core.FileStorage.Files;
using Odyssey.Core.Finance;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Odyssey.Testing.Logging;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// A file's document details (issue #792): the two writes that set them, what each refuses, and what an edit logs.
/// </summary>
public class FileDetailsServiceTests : FileStorage.FileStorageTestBase
{
    private const string Editor = "editor-1";

    private static readonly DateTime From = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Issued = new(2025, 12, 18, 0, 0, 0, DateTimeKind.Utc);

    private sealed class LoggerOf<T> : RecordingLogger, ILogger<T>;

    private readonly LoggerOf<FileService> logger = new();

    private async Task<(AsyncServiceScope Scope, OdysseyContext Context, FileService Service)> NewAsync()
    {
        var host = await NewFilesHostAsync();
        var scope = host.Scope();
        var sp = scope.ServiceProvider;
        var context = sp.GetRequiredService<OdysseyContext>();
        return (scope, context, new FileService(
            context, new FileValidationService(),
            writer: sp.GetRequiredService<StoredFileWriter>(), store: sp.GetRequiredService<IObjectStore>(),
            source: sp.GetRequiredService<StoredFileContentSource>(),
            contactLookup: TestContextFactory.ContactLookup(context), logger: logger));
    }

    private static FileUpload Pdf(string name = "policy.pdf")
    {
        byte[] content = [(byte)'%', (byte)'P', (byte)'D', (byte)'F', 1];
        return new FileUpload(name, "application/pdf", content.Length, () => new MemoryStream(content));
    }

    private static async Task<Guid> SeedContactAsync(OdysseyContext context)
    {
        var contact = new Contact
        {
            ExternalUid = $"urn:uuid:{Guid.NewGuid()}",
            NormalizedName = "ACME INSURANCE",
            Type = ContactType.Organization,
            OrganizationDetails = new() { LegalName = "Acme Insurance" },
        };
        context.Contacts.Add(contact);
        await context.SaveChangesAsync();
        return contact.ContactId;
    }

    private static FileDetails Full(Guid? issuer = null) => new()
    {
        FileType = FileType.InsurancePolicy,
        ValidFrom = From,
        ValidTo = To,
        IssuedAt = Issued,
        IssuedBy = issuer,
    };

    private static Task<FileMetadataResponse?> EditAsync(FileService service, Guid fileId, FileDetails? details) =>
        service.UpdateFileMetadataAsync(fileId, new UpdateFileMetadataRequest { Description = "kept", Details = details }, Editor);

    private static (FileType, DateTime?, DateTime?, DateTime?, Guid?) Of(FileMetadata file) =>
        (file.FileType, file.ValidFrom, file.ValidTo, file.IssuedAt, file.IssuedBy);

    // ── Upload ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_upload_stores_and_returns_its_details()
    {
        var (scope, context, service) = await NewAsync();
        await using var _ = scope;
        var issuer = await SeedContactAsync(context);

        var uploaded = await service.UploadFileAsync(Pdf(), FileUploadArea.Finance, "u", null, Full(issuer));

        var expected = (FileType.InsurancePolicy, (DateTime?)From, (DateTime?)To, (DateTime?)Issued, (Guid?)issuer);
        Assert.Equal(expected, (uploaded.FileType, uploaded.ValidFrom, uploaded.ValidTo, uploaded.IssuedAt, uploaded.IssuedBy));
        Assert.Equal(expected, Of(await context.FileMetadata.SingleAsync()));
    }

    [Fact]
    public async Task An_upload_without_details_is_Other_with_no_dates_or_issuer()
    {
        var (scope, context, service) = await NewAsync();
        await using var _ = scope;

        await service.UploadFileAsync(Pdf(), FileUploadArea.Finance, "u", null);

        Assert.Equal((FileType.Other, null, null, null, null), Of(await context.FileMetadata.SingleAsync()));
    }

    public static TheoryData<string, FileDetails> Refused() => new()
    {
        { "FileType", new FileDetails { FileType = (FileType)999 } },
        { "ValidTo", new FileDetails { FileType = FileType.Other, ValidFrom = To, ValidTo = From } },
        { "ValidFrom", new FileDetails { FileType = FileType.Other, ValidFrom = new DateTime(202, 1, 1, 0, 0, 0, DateTimeKind.Utc) } },
        { "ValidTo", new FileDetails { FileType = FileType.Other, ValidTo = DateTime.MinValue } },
        { "IssuedAt", new FileDetails { FileType = FileType.Other, IssuedAt = DateTime.MinValue } },
        { "IssuedBy", new FileDetails { FileType = FileType.Other, IssuedBy = Guid.NewGuid() } },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_refused_upload_names_the_field_and_writes_nothing(string field, FileDetails details)
    {
        var (scope, context, service) = await NewAsync();
        await using var _ = scope;

        var refusal = await Assert.ThrowsAsync<DomainValidationException>(() =>
            service.UploadFileAsync(Pdf(), FileUploadArea.Finance, "u", null, details));

        Assert.Equal([field], refusal.Errors!.Keys);
        Assert.Empty(context.FileMetadata);
        Assert.Empty(context.StoredObjects);
    }

    // ── Edit ─────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_refused_edit_names_the_field_and_changes_nothing(string field, FileDetails details)
    {
        var (scope, context, service) = await NewAsync();
        await using var _ = scope;
        var file = await service.UploadFileAsync(Pdf(), FileUploadArea.Finance, "u", "old", Full());

        var refusal = await Assert.ThrowsAsync<DomainValidationException>(() => service.UpdateFileMetadataAsync(
            file.Id, new UpdateFileMetadataRequest { FileName = "renamed.pdf", Description = "new", Details = details }, Editor));

        Assert.Equal([field], refusal.Errors!.Keys);
        // The tracked row too: a later save on this context must not carry half an edit.
        var row = await context.FileMetadata.SingleAsync();
        Assert.Equal(("policy.pdf", "old"), (row.FileName, row.Description));
        Assert.Equal((FileType.InsurancePolicy, From, To, Issued, null), Of(row));
        Assert.Empty(logger.Entries);
    }

    /// <summary>The object is replaced whole: a property left out is cleared, never kept.</summary>
    [Fact]
    public async Task Sent_details_replace_all_five()
    {
        var (scope, context, service) = await NewAsync();
        await using var _ = scope;
        var file = await service.UploadFileAsync(Pdf(), FileUploadArea.Finance, "u", null, Full(await SeedContactAsync(context)));

        var edited = await EditAsync(service, file.Id, new FileDetails { FileType = FileType.Receipt });

        Assert.Equal((FileType.Receipt, null, null, null, null), Of(await context.FileMetadata.SingleAsync()));
        Assert.Equal((FileType.Receipt, null), (edited!.FileType, edited.IssuedBy));
    }

    /// <summary>A client that predates the details sends none, and must not wipe them.</summary>
    [Fact]
    public async Task An_edit_without_details_leaves_them_alone()
    {
        var (scope, context, service) = await NewAsync();
        await using var _ = scope;
        var file = await service.UploadFileAsync(Pdf(), FileUploadArea.Finance, "u", null, Full());

        var edited = await EditAsync(service, file.Id, details: null);

        Assert.Equal("kept", edited!.Description);
        Assert.Equal((FileType.InsurancePolicy, From, To, Issued, null), Of(await context.FileMetadata.SingleAsync()));
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task Dates_are_normalised_to_utc()
    {
        var (scope, context, service) = await NewAsync();
        await using var _ = scope;
        var file = await service.UploadFileAsync(Pdf(), FileUploadArea.Finance, "u", null);
        var local = new DateTime(2026, 3, 1, 9, 0, 0, DateTimeKind.Local);

        await EditAsync(service, file.Id, new FileDetails { FileType = FileType.Other, IssuedAt = local });

        var stored = (await context.FileMetadata.SingleAsync()).IssuedAt!.Value;
        Assert.Equal((local.ToUniversalTime(), DateTimeKind.Utc), (stored, stored.Kind));
    }

    /// <summary>The rules apply on write only: a stored inverted pair, kept by the migration, is still returned as stored.</summary>
    [Fact]
    public async Task A_stored_inverted_pair_is_returned_unchanged()
    {
        var (scope, context, service) = await NewAsync();
        await using var _ = scope;
        var file = await service.UploadFileAsync(Pdf(), FileUploadArea.Finance, "u", null);
        var row = await context.FileMetadata.SingleAsync();
        (row.ValidFrom, row.ValidTo) = (To, From);
        await context.SaveChangesAsync();

        var read = await service.GetFileMetadataAsync(file.Id);

        Assert.Equal((To, From), (read!.ValidFrom, read.ValidTo));
    }

    // ── A contact's avatar ───────────────────────────────────────────────────

    [Fact]
    public async Task An_avatar_can_be_renamed_but_holds_no_details()
    {
        var (scope, context, service) = await NewAsync();
        await using var _ = scope;
        var file = await service.UploadFileAsync(Pdf(), FileUploadArea.Finance, "u", null);
        var row = await context.FileMetadata.SingleAsync();
        (row.ContactAvatarStoredObjectId, row.FinanceStoredObjectId) = (row.FinanceStoredObjectId, null);
        await context.SaveChangesAsync();

        var refusal = await Assert.ThrowsAsync<DomainValidationException>(() =>
            EditAsync(service, file.Id, new FileDetails { FileType = FileType.Contract }));
        Assert.Equal(["FileType"], refusal.Errors!.Keys);
        refusal = await Assert.ThrowsAsync<DomainValidationException>(() =>
            EditAsync(service, file.Id, new FileDetails { FileType = FileType.Other, IssuedAt = Issued }));
        Assert.Equal(["IssuedAt"], refusal.Errors!.Keys);

        // The edit dialog always sends the object; one that holds nothing is not a refusal.
        Assert.Equal("kept", (await EditAsync(service, file.Id, new FileDetails { FileType = FileType.Other }))!.Description);
    }

    // ── The change log ───────────────────────────────────────────────────────

    [Fact]
    public async Task A_changed_type_is_logged_without_dates_issuer_or_name()
    {
        var (scope, context, service) = await NewAsync();
        await using var _ = scope;
        var issuer = await SeedContactAsync(context);
        var file = await service.UploadFileAsync(Pdf("salary.pdf"), FileUploadArea.Finance, "u", null);

        await EditAsync(service, file.Id, new FileDetails { FileType = FileType.Statement, ValidFrom = From, IssuedBy = issuer });

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal(
            $"File details changed: user {Editor}, file {file.Id}, fields FileType, ValidFrom, IssuedBy, type Other -> Statement.",
            entry.Message);
        Assert.DoesNotContain(entry.ArgumentText, text => text.Contains(issuer.ToString()) || text.Contains("2026") || text.Contains("salary"));
    }

    [Fact]
    public async Task Resending_the_same_details_logs_nothing()
    {
        var (scope, context, service) = await NewAsync();
        await using var _ = scope;
        var file = await service.UploadFileAsync(Pdf(), FileUploadArea.Finance, "u", null, Full());

        await EditAsync(service, file.Id, Full());

        Assert.Empty(logger.Entries);
    }
}
