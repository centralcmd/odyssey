using Odyssey.Context;
using Odyssey.Dtos.Finance;
using Odyssey.Core.Pagination;
using Odyssey.Dtos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Core.FileStorage;
using Odyssey.Core.FileStorage.Files;

namespace Odyssey.Core.Finance;

public class FileService
{
    private readonly OdysseyContext context;
    private readonly FileValidationService validationService;

    private readonly StoredFileWriter? writer;
    private readonly IObjectStore? store;
    private readonly StoredFileContentSource source;
    private readonly IContactLookup? contactLookup;
    private readonly ILogger<FileService> logger;

    /// <param name="writer">The file store's writer (issue #448): every upload goes to disk. Null only in a host with no
    /// file store, where an upload is a <c>503</c>.</param>
    /// <param name="contactLookup">Checks a file's issuer. Null only in a host that never records one.</param>
    public FileService(
        OdysseyContext context,
        FileValidationService validationService,
        StoredFileWriter? writer = null,
        IObjectStore? store = null,
        StoredFileContentSource? source = null,
        IContactLookup? contactLookup = null,
        ILogger<FileService>? logger = null)
    {
        this.context = context;
        this.validationService = validationService;
        this.writer = writer;
        this.store = store;
        this.source = source ?? new StoredFileContentSource(context, store);
        this.contactLookup = contactLookup;
        this.logger = logger ?? NullLogger<FileService>.Instance;
    }

    /// <summary>The files <c>/api/files</c> may show: every one but a photo's own original (issue #428).</summary>
    private IQueryable<FileMetadata> VisibleFiles => context.FileMetadata.Where(FileReferenceCounter.VisibleInFilesStore(context));

    /// <summary>
    /// Validates the upload, writes it to <paramref name="area"/>'s folder on the file store and creates its
    /// <see cref="FileMetadata"/> in one save (issue #448 §3.3). The body is streamed from the caller's spooled form file —
    /// never copied into a <c>byte[]</c> — and the size and hash recorded are the store's measurement of what it wrote.
    /// <paramref name="details"/> is validated before any byte is written, so a refused date or issuer leaves no file.
    /// </summary>
    public async Task<FileUploadResponse> UploadFileAsync(
        FileUpload file, FileUploadArea area, string userId, string? description, FileDetails? details = null,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(area))
        {
            throw new DomainValidationException("Choose where the file is stored: Finance, Journal or Library.", code: null, field: "area");
        }

        await validationService.ValidateFileAsync(file, cancellationToken);
        var validated = details is null ? null : await ValidateDetailsAsync(details, cancellationToken);
        if (writer is null)
        {
            throw new FileStorageUnavailableException("File storage is not set up on this server.");
        }

        FileMetadata fileMetadata;
        await using (var stream = file.OpenReadStream())
        {
            fileMetadata = await writer.StageNewFileAsync(
                context, StoredFileAreas.For(area), stream, validationService.SanitizeFileName(file.FileName), file.ContentType,
                userId, description, Math.Max(1, file.Length), cancellationToken);
        }

        if (validated is not null)
        {
            Apply(fileMetadata, validated);
        }

        await SaveDetailsAsync(validated?.IssuedBy, cancellationToken);

        return new FileUploadResponse
        {
            Id = fileMetadata.Id,
            FileName = fileMetadata.FileName,
            ContentType = fileMetadata.ContentType,
            SizeBytes = fileMetadata.SizeBytes,
            Sha256Hash = fileMetadata.Sha256Hash,
            UploadedAtUtc = fileMetadata.UploadedAtUtc,
            Description = fileMetadata.Description,
            FileType = fileMetadata.FileType,
            ValidFrom = fileMetadata.ValidFrom,
            ValidTo = fileMetadata.ValidTo,
            IssuedAt = fileMetadata.IssuedAt,
            IssuedBy = fileMetadata.IssuedBy,
        };
    }

    public async Task<FileMetadataResponse?> GetFileMetadataAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var metadata = await VisibleFiles
            .AsNoTracking()
            .FirstOrDefaultAsync(fm => fm.Id == fileId, cancellationToken);

        if (metadata is null)
        {
            return null;
        }

        return ToResponse(metadata);
    }

    public async Task<(FileMetadataResponse? Metadata, Stream? Content)> GetFileContentAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var metadata = await VisibleFiles
            .AsNoTracking()
            .FirstOrDefaultAsync(fm => fm.Id == fileId, cancellationToken);
        if (metadata is null)
        {
            return (null, null);
        }

        // The one read path (issue #448 §3.4): the file streams from the store.
        var content = await source.OpenAsync(VisibleFiles.Where(fm => fm.Id == fileId), cancellationToken);
        if (content is null)
        {
            return (null, null);
        }

        return (ToResponse(metadata), content.Content);
    }

    /// <summary>Server-side paged list (issue #277): filename search + date/kind filters + allowlisted sort, returning a total count.</summary>
    public async Task<PagedResult<FileListItem>> ListAsync(
        FilesQueryParams query,
        CancellationToken cancellationToken = default)
    {
        var q = VisibleFiles.AsNoTracking();

        var term = ListQuery.NormalizeSearch(query.Search);
        if (term is not null)
        {
            var pattern = ListQuery.ContainsPattern(term);
            q = q.Where(fm => EF.Functions.Like(fm.FileName, pattern));
        }

        if (query.UploadedFromUtc is { } from)
        {
            q = q.Where(fm => fm.UploadedAtUtc >= from);
        }
        if (query.UploadedToUtc is { } to)
        {
            q = q.Where(fm => fm.UploadedAtUtc <= to);
        }

        // `kind` derives from the MIME type via a SQL-translatable prefix mapping (PDF · Image · File).
        q = query.Kind switch
        {
            FileKind.Pdf => q.Where(fm => fm.ContentType == "application/pdf"),
            FileKind.Image => q.Where(fm => fm.ContentType.StartsWith("image/")),
            FileKind.File => q.Where(fm => fm.ContentType != "application/pdf" && !fm.ContentType.StartsWith("image/")),
            _ => q,
        };

        var ascending = ListQuery.Ascending(query.SortDir, naturalDefaultAscending: query.SortBy is FileSortBy.Name or FileSortBy.Kind);
        IOrderedQueryable<FileMetadata> sorted = query.SortBy switch
        {
            FileSortBy.Name => ascending ? q.OrderBy(fm => fm.FileName) : q.OrderByDescending(fm => fm.FileName),
            FileSortBy.Size => ascending ? q.OrderBy(fm => fm.SizeBytes) : q.OrderByDescending(fm => fm.SizeBytes),
            FileSortBy.Kind => ascending
                ? q.OrderBy(fm => fm.ContentType == "application/pdf" ? 0 : fm.ContentType.StartsWith("image/") ? 1 : 2)
                : q.OrderByDescending(fm => fm.ContentType == "application/pdf" ? 0 : fm.ContentType.StartsWith("image/") ? 1 : 2),
            _ => ascending ? q.OrderBy(fm => fm.UploadedAtUtc) : q.OrderByDescending(fm => fm.UploadedAtUtc),
        };
        q = sorted.ThenBy(fm => fm.Id);

        return await q.ToPagedResultAsync(
            query.Offset, query.Limit,
            fm => new FileListItem
            {
                Id = fm.Id,
                FileName = fm.FileName,
                ContentType = fm.ContentType,
                SizeBytes = fm.SizeBytes,
                UploadedAtUtc = fm.UploadedAtUtc,
                Description = fm.Description,
                FileType = fm.FileType,
                ValidFrom = fm.ValidFrom,
                ValidTo = fm.ValidTo,
                IssuedAt = fm.IssuedAt,
                IssuedBy = fm.IssuedBy,
            },
            cancellationToken);
    }

    /// <summary>
    /// The name a rename to <paramref name="fileName"/> would store, or a
    /// <see cref="Odyssey.Core.DomainValidationException"/> when nothing survives sanitization. Exposed so a
    /// caller that commits other work before the rename (the photo edit) can refuse up front rather
    /// than half-commit.
    /// </summary>
    public string SanitizeRenamedFileName(string fileName) => validationService.SanitizeRenamedFileName(fileName);

    /// <summary>
    /// Renames, re-describes and — only when <see cref="UpdateFileMetadataRequest.Details"/> is sent — replaces the
    /// document details of a file. The one write path for the details after upload (issue #792), so every record the file
    /// is attached to shows the change.
    /// </summary>
    public async Task<FileMetadataResponse?> UpdateFileMetadataAsync(
        Guid fileId, UpdateFileMetadataRequest request, string userId, CancellationToken cancellationToken = default)
    {
        var metadata = await VisibleFiles.FirstOrDefaultAsync(fm => fm.Id == fileId, cancellationToken);

        if (metadata == null)
        {
            return null;
        }

        // Optional rename. Only applied when a non-blank name is supplied so existing
        // description-only callers leave the file name untouched. The name goes through the same
        // sanitizer as an upload (issue #247), and is resolved before anything is mutated so a refused
        // name leaves the tracked row untouched: a stored CR/LF or quote reaches every consumer of the
        // name, not only the download header.
        var renamedTo = string.IsNullOrWhiteSpace(request.FileName)
            ? null
            : validationService.SanitizeRenamedFileName(request.FileName);

        FileDetails? details = null;
        if (request.Details is { } requested)
        {
            RefuseDetailsOnAvatar(metadata, requested);
            details = await ValidateDetailsAsync(requested, cancellationToken);
        }

        metadata.Description = request.Description?.Length > 256 ? request.Description[..256] : request.Description;

        if (renamedTo is not null)
        {
            metadata.FileName = renamedTo;
        }

        var previousType = metadata.FileType;
        List<string> changed = [];
        if (details is not null)
        {
            changed = ChangedFields(metadata, details);
            Apply(metadata, details);
        }

        await SaveDetailsAsync(details?.IssuedBy, cancellationToken);

        // Who changed what a document claims to be, which also decides whether it may be analysed. No dates, issuer or
        // file name: those can be personal data.
        if (changed.Count > 0)
        {
            logger.LogInformation(
                "File details changed: user {UserId}, file {FileId}, fields {Fields}, type {PreviousType} -> {NewType}.",
                userId, metadata.Id, string.Join(", ", changed), previousType, metadata.FileType);
        }

        return ToResponse(metadata);
    }

    public async Task<bool> DeleteFileAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var metadata = await VisibleFiles
            .FirstOrDefaultAsync(fm => fm.Id == fileId, cancellationToken);

        if (metadata is null)
        {
            return false;
        }

        // The application-level counterpart to Contact.AvatarFileId's ON DELETE SET NULL (issue #86 §6).
        // The real constraint does this in MariaDB, but the EF InMemory provider enforces no foreign
        // keys at all, so without this the fast test tiers would exercise none of the graceful detach —
        // and a contact whose image file was deleted from the Files page must simply fall back to its
        // type glyph, never fail. Tracked update, not ExecuteUpdateAsync, for the same provider reason.
        var referencing = await context.Contacts
            .Where(c => c.AvatarFileId == fileId)
            .ToListAsync(cancellationToken);
        foreach (var contact in referencing)
        {
            contact.AvatarFileId = null;
        }

        // The file on disk is released for erasure after the deletion grace (issue #448).
        await StoredFileRemoval.StageRemoveAsync(context, store, metadata, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        return true;
    }

    private static FileMetadataResponse ToResponse(FileMetadata metadata) => new()
    {
        Id = metadata.Id,
        FileName = metadata.FileName,
        ContentType = metadata.ContentType,
        SizeBytes = metadata.SizeBytes,
        Sha256Hash = metadata.Sha256Hash,
        UploadedAtUtc = metadata.UploadedAtUtc,
        Description = metadata.Description,
        FileType = metadata.FileType,
        ValidFrom = metadata.ValidFrom,
        ValidTo = metadata.ValidTo,
        IssuedAt = metadata.IssuedAt,
        IssuedBy = metadata.IssuedBy,
    };

    /// <summary>
    /// The details as they will be stored — dates normalised by <see cref="DocumentValidity"/> — or a refusal naming the
    /// field. The issuer is only ever checked for existence, so no write here can create or change a contact
    /// (issue #146 §4.3).
    /// </summary>
    private async Task<FileDetails> ValidateDetailsAsync(FileDetails details, CancellationToken cancellationToken)
    {
        // Model validation refuses this over HTTP; a direct caller is refused here.
        if (!Enum.IsDefined(details.FileType))
        {
            throw new DomainValidationException("Choose a valid file type.", code: null, field: nameof(FileDetails.FileType));
        }

        var (from, to, issuedAt) = DocumentValidity.Normalize(details.ValidFrom, details.ValidTo, details.IssuedAt);
        if (details.IssuedBy is { } issuer)
        {
            var lookup = contactLookup
                ?? throw new InvalidOperationException("A file's issuer was given, but this host has no contact lookup.");
            if (!(await lookup.ExistingIdsAsync([issuer], cancellationToken)).Contains(issuer))
            {
                throw IssuerNotFound(issuer);
            }
        }

        return new FileDetails
        {
            FileType = details.FileType,
            ValidFrom = from,
            ValidTo = to,
            IssuedAt = issuedAt,
            IssuedBy = details.IssuedBy,
        };
    }

    /// <summary>A contact's avatar image is not a document: it holds no details (issue #792 §8.4), only a name.</summary>
    private static void RefuseDetailsOnAvatar(FileMetadata metadata, FileDetails details)
    {
        if (metadata.ContactAvatarStoredObjectId is null)
        {
            return;
        }

        var field = details switch
        {
            { FileType: not FileType.Other } => nameof(FileDetails.FileType),
            { ValidFrom: not null } => nameof(FileDetails.ValidFrom),
            { ValidTo: not null } => nameof(FileDetails.ValidTo),
            { IssuedAt: not null } => nameof(FileDetails.IssuedAt),
            { IssuedBy: not null } => nameof(FileDetails.IssuedBy),
            _ => null,
        };
        if (field is not null)
        {
            throw new DomainValidationException("A contact's image cannot have document details.", code: null, field: field);
        }
    }

    private static List<string> ChangedFields(FileMetadata metadata, FileDetails details)
    {
        var changed = new List<string>();
        Compare(metadata.FileType == details.FileType, nameof(FileDetails.FileType));
        Compare(metadata.ValidFrom == details.ValidFrom, nameof(FileDetails.ValidFrom));
        Compare(metadata.ValidTo == details.ValidTo, nameof(FileDetails.ValidTo));
        Compare(metadata.IssuedAt == details.IssuedAt, nameof(FileDetails.IssuedAt));
        Compare(metadata.IssuedBy == details.IssuedBy, nameof(FileDetails.IssuedBy));
        return changed;

        void Compare(bool same, string field)
        {
            if (!same)
            {
                changed.Add(field);
            }
        }
    }

    private static void Apply(FileMetadata metadata, FileDetails details)
    {
        metadata.FileType = details.FileType;
        metadata.ValidFrom = details.ValidFrom;
        metadata.ValidTo = details.ValidTo;
        metadata.IssuedAt = details.IssuedAt;
        metadata.IssuedBy = details.IssuedBy;
    }

    /// <summary>
    /// Saves, reading a violated key to <c>Contacts</c> as the issuer having been deleted after it was checked. Any other
    /// violation keeps its own handling.
    /// </summary>
    private async Task SaveDetailsAsync(Guid? issuer, CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (issuer is not null && DbErrors.MissingReferenceNames(ex, "Contacts"))
        {
            throw IssuerNotFound(issuer.Value);
        }
    }

    private static DomainValidationException IssuerNotFound(Guid issuer) =>
        new($"Contact with ID {issuer} was not found.", code: null, field: nameof(FileDetails.IssuedBy));
}
