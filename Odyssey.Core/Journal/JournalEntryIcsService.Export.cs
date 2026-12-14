using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odyssey.Core.FileStorage.Files;
using Odyssey.Core.Journal.Originals;
using Odyssey.Core.Finance;
using Odyssey.Context;
using Odyssey.Dtos;
using Odyssey.Dtos.Journal;
using Odyssey.Core.Journal.Interop;
using Ical.Net.Serialization;
using IcalCalendar = Ical.Net.Calendar;
using IcalJournal = Ical.Net.CalendarComponents.Journal;
using CalDateTime = Ical.Net.DataTypes.CalDateTime;
using CalendarProperty = Ical.Net.CalendarProperty;
using Attachment = Ical.Net.DataTypes.Attachment;

namespace Odyssey.Core.Journal;

public partial class JournalEntryIcsService
{
    // ---------------------------------------------------------------- Export

    private sealed record ExportFile(Guid Id, string Head, long EncodedBytes, long SizeBytes);

    private sealed record ExportPlan(
        IQueryable<JournalEntry> BaseQuery, List<Guid> OrderedIds,
        IReadOnlyDictionary<Guid, ExportFile> Files, IReadOnlyDictionary<Guid, ExportFile> Photos,
        int AttachmentCount, int PhotoCount, long AttachmentBytes, long MaxBytes);

    private IQueryable<FileMetadata> VisibleFiles => context.FileMetadata.Where(FileReferenceCounter.VisibleInFilesStore(context));

    /// <summary>
    /// What <see cref="ExportStreamingAsync"/> would produce for <paramref name="query"/> (or, with
    /// <paramref name="onlyId"/>, for that one entry), refusing exactly where it would: over the entry cap, over the
    /// byte cap (judged from the attached files' and photos' stored sizes before any byte is encoded), or when an
    /// exported entry carries an attached file without <paramref name="canReadFiles"/> or a photo without
    /// <paramref name="canReadPhotos"/>. Null when <paramref name="onlyId"/> names no entry.
    /// </summary>
    public async Task<JournalEntryIcsExportSummary?> SummarizeExportAsync(
        JournalEntriesQueryParams query, bool canReadFiles, bool canReadPhotos, Guid? onlyId = null,
        CancellationToken cancellationToken = default)
    {
        var plan = await PrepareExportAsync(query, onlyId, canReadFiles, canReadPhotos, cancellationToken);
        return onlyId is not null && plan.OrderedIds.Count == 0
            ? null
            : new JournalEntryIcsExportSummary
            {
                EntryCount = plan.OrderedIds.Count,
                AttachmentCount = plan.AttachmentCount,
                PhotoCount = plan.PhotoCount,
                AttachmentBytes = plan.AttachmentBytes,
            };
    }

    private async Task<ExportPlan> PrepareExportAsync(
        JournalEntriesQueryParams query, Guid? onlyId, bool canReadFiles, bool canReadPhotos, CancellationToken cancellationToken)
    {
        IQueryable<JournalEntry> baseQuery;
        if (onlyId is { } id)
        {
            // The single-entry export ignores every filter and status: the row menu names exactly one entry.
            baseQuery = context.JournalEntries.AsNoTracking().Where(e => e.JournalEntryId == id);
        }
        else
        {
            baseQuery = JournalEntryService.ApplyFilters(context.JournalEntries.AsNoTracking(), query);
            baseQuery = query.Status switch
            {
                ArchivalStatus.Active => baseQuery.Where(e => e.Archived == null),
                ArchivalStatus.Archived => baseQuery.Where(e => e.Archived != null),
                _ => baseQuery, // omitted → all statuses, including archived (deliberate divergence from the list default)
            };
        }

        var effectiveLimits = await limits.GetAsync(cancellationToken);
        var maxExportRows = effectiveLimits.JournalIcsMaxExportRows;
        var maxExportBytes = effectiveLimits.JournalIcsMaxExportBytes;

        // No explicit transaction: OdysseyContext enables EnableRetryOnFailure() in production, which
        // forbids a bare Database.BeginTransactionAsync unless the ENTIRE unit of work runs inside one
        // CreateExecutionStrategy().ExecuteAsync call (verified against real MariaDB) — that doesn't
        // compose with a chunked read that yields output as it goes. Instead, the ordered
        // JournalEntryId set is captured in one cheap up-front read, and each chunk is fetched
        // independently by a fixed id batch — see ExportChunking.ReorderToSnapshot for the consistency
        // trade-off this makes relative to the RepeatableRead snapshot this replaced (PR #403 review
        // fix). Unlike the other three surfaces, the row-count cap here throws on the exact count
        // rather than a bounded max+1 probe (ExportLimitExceededException, not DomainValidationException
        // — pre-existing shape, unchanged), so the full ordered id list is always fetched.
        var orderedIds = await baseQuery
            .OrderBy(e => e.EntryDate).ThenBy(e => e.JournalEntryId)
            .Select(e => e.JournalEntryId)
            .ToListAsync(cancellationToken);
        if (onlyId is null && maxExportRows is { } max && orderedIds.Count > max)
        {
            throw new ExportLimitExceededException(max);
        }

        // Attached files and linked photos travel inline. Only a file the Files store shows is exported with its
        // content (a photo's own original is not readable under files.read), and only a photo whose original
        // resolves; one that does not keeps its bare reference, which a re-import into the same instance resolves.
        var fileLinks = await baseQuery.SelectMany(e => e.Attachments).Select(a => a.FileId).ToListAsync(cancellationToken);
        var files = new Dictionary<Guid, ExportFile>();
        if (fileLinks.Count > 0 && fileContent is not null)
        {
            var distinct = fileLinks.Distinct().ToList();
            var rows = await VisibleFiles.AsNoTracking()
                .Where(f => distinct.Contains(f.Id))
                .Select(f => new { f.Id, f.FileName, f.ContentType, f.Sha256Hash, f.SizeBytes })
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                files[row.Id] = Planned(new IcsBinaryAttachmentHeader(row.Id, row.FileName, row.ContentType, row.Sha256Hash, row.SizeBytes));
            }
        }

        var photoLinks = await baseQuery.SelectMany(e => e.Photos).Select(p => p.PhotoId).ToListAsync(cancellationToken);
        var photoFiles = new Dictionary<Guid, ExportFile>();
        if (photoLinks.Count > 0 && photoContent is not null)
        {
            var distinct = photoLinks.Distinct().ToList();
            var described = await PhotoOriginalSource
                .Describe(context, context.Photos.AsNoTracking().Where(p => distinct.Contains(p.PhotoId)))
                .ToListAsync(cancellationToken);
            var labels = await context.Photos.AsNoTracking()
                .Where(p => distinct.Contains(p.PhotoId))
                .Select(p => new { p.PhotoId, p.Title, p.Caption })
                .ToDictionaryAsync(p => p.PhotoId, cancellationToken);
            foreach (var row in described)
            {
                var label = labels.GetValueOrDefault(row.PhotoId);
                photoFiles[row.PhotoId] = Planned(new IcsBinaryAttachmentHeader(
                    row.PhotoId, row.FileName, row.ContentType, row.Sha256Hash, row.SizeBytes,
                    IsPhoto: true, Title: label?.Title, Caption: label?.Caption));
            }
        }

        var inlineFiles = fileLinks.Where(files.ContainsKey).ToList();
        var inlinePhotos = photoLinks.Where(photoFiles.ContainsKey).ToList();
        if (inlineFiles.Count > 0 && !canReadFiles)
        {
            throw new DomainForbiddenException(
                $"These entries have {inlineFiles.Count} attached {(inlineFiles.Count == 1 ? "file" : "files")}, and exporting "
                + "attached files needs permission to read files.");
        }

        if (inlinePhotos.Count > 0 && !canReadPhotos)
        {
            throw new DomainForbiddenException(
                $"These entries have {inlinePhotos.Count} {(inlinePhotos.Count == 1 ? "photo" : "photos")}, and exporting "
                + "photos needs permission to read photos.");
        }

        var estimatedBytes = inlineFiles.Sum(fid => files[fid].EncodedBytes) + inlinePhotos.Sum(pid => photoFiles[pid].EncodedBytes);
        if (estimatedBytes > maxExportBytes)
        {
            throw new DomainValidationException(
                $"The export would be at least {estimatedBytes / (1024 * 1024)} MB with its attached files and photos, over the "
                + $"{maxExportBytes / (1024 * 1024)} MB export limit — narrow the filters.");
        }

        return new ExportPlan(
            baseQuery, orderedIds, files, photoFiles, inlineFiles.Count, inlinePhotos.Count,
            inlineFiles.Sum(fid => files[fid].SizeBytes) + inlinePhotos.Sum(pid => photoFiles[pid].SizeBytes),
            maxExportBytes);
    }

    private static ExportFile Planned(IcsBinaryAttachmentHeader header)
    {
        var head = IcsBinaryAttachmentWriter.BuildHead(header);
        return new ExportFile(header.Id!.Value, head, IcsBinaryAttachmentWriter.EncodedLength(head, header.Size), header.Size);
    }

    /// <summary>
    /// Streams every entry matching <paramref name="query"/>'s filters — or, with <paramref name="onlyId"/>, that one
    /// entry — directly to <paramref name="output"/>, in row-keyset chunks (issue #343 §5 Goal 8). Unlike the list
    /// endpoint, archived entries are <b>included</b> when no status is supplied (§5 — backup/migration use case).
    /// Attached files and linked photos travel inline as base64 <c>ATTACH</c> lines, streamed from their stores and
    /// never held whole in memory. Throws <see cref="ExportLimitExceededException"/> (→ 400) if the matched set
    /// exceeds the configured <c>JournalIcsMaxExportRows</c> cap, and refuses (400/403) exactly as
    /// <see cref="SummarizeExportAsync"/> does — all before <paramref name="onReady"/> is invoked.
    /// <paramref name="onReady"/> is called exactly once, with the file name and row count, before the first byte.
    /// <para>
    /// The byte cap is judged exactly for the attached content up front; an entry whose text would still cross it
    /// throws <see cref="IcsExportSizeExceededException"/> once the response has started, and the caller aborts the
    /// connection rather than delivering a file that stops early.
    /// </para>
    /// </summary>
    public async Task ExportStreamingAsync(
        JournalEntriesQueryParams query, bool includeContacts, Stream output, Action<string, int> onReady,
        CancellationToken cancellationToken = default, bool includePlaceNames = false,
        bool canReadFiles = false, bool canReadPhotos = false, Guid? onlyId = null)
    {
        var plan = await PrepareExportAsync(query, onlyId, canReadFiles, canReadPhotos, cancellationToken);
        var count = plan.OrderedIds.Count;

        var exportDate = timeProvider.GetUtcNow().UtcDateTime;
        var name = onlyId is not null
            ? $"odyssey-journal-entry-{exportDate:yyyyMMdd-HHmmss}Z.ics"
            : $"odyssey-journal-entries{(HasAnyFilter(query) ? "-filtered" : string.Empty)}-{exportDate:yyyyMMdd-HHmmss}Z.ics";
        onReady(name, count);

        var (head, tail) = IcsChunkSerializer.BuildEnvelope(ProductId);
        await IcsChunkSerializer.WriteAsync(output, head, cancellationToken);
        var writtenBytes = (long)Encoding.UTF8.GetByteCount(head) + Encoding.UTF8.GetByteCount(tail);

        var written = 0;
        foreach (var idBatch in plan.OrderedIds.Chunk(ExportChunking.ChunkSize))
        {
            var rows = await plan.BaseQuery
                .Where(e => idBatch.Contains(e.JournalEntryId))
                .Include(e => e.EntryTags)
                .Include(e => e.Contacts)
                .Include(e => e.Photos)
                .Include(e => e.Attachments)
                .ToListAsync(cancellationToken);
            var entries = ExportChunking.ReorderToSnapshot(idBatch, rows, e => e.JournalEntryId);
            if (entries.Count == 0)
            {
                continue; // every id in this batch was deleted between the snapshot and this fetch
            }

            var lookups = await LoadExportLookupsAsync(entries, includeContacts, includePlaceNames, cancellationToken);
            foreach (var entry in entries)
            {
                var inlinePhotos = entry.Photos.OrderBy(p => p.Position)
                    .Select(p => plan.Photos.GetValueOrDefault(p.PhotoId)).OfType<ExportFile>().ToList();
                var inlineFiles = entry.Attachments.OrderBy(a => a.CreatedAt)
                    .Select(a => plan.Files.GetValueOrDefault(a.FileId)).OfType<ExportFile>().ToList();

                var calendar = new IcalCalendar();
                calendar.Journals.Add(BuildVJournal(entry, lookups, plan.Files, plan.Photos));
                var text = IcsChunkSerializer.SerializeComponents(calendar);
                var split = text.LastIndexOf("END:VJOURNAL", StringComparison.Ordinal);
                var (prefix, suffix) = split < 0 ? (text, string.Empty) : (text[..split], text[split..]);

                var entryBytes = Encoding.UTF8.GetByteCount(text) + inlinePhotos.Sum(f => f.EncodedBytes) + inlineFiles.Sum(f => f.EncodedBytes);
                if (writtenBytes + entryBytes > plan.MaxBytes)
                {
                    logger.LogWarning(
                        "Journal entries .ics export stopped at {WrittenBytes} bytes (cap {MaxBytes}); {WrittenRows}/{TotalRows} entries delivered.",
                        writtenBytes, plan.MaxBytes, written, count);
                    throw new IcsExportSizeExceededException(
                        $"The export grew past the {plan.MaxBytes / (1024 * 1024)} MB export limit while it was being written.");
                }

                await IcsChunkSerializer.WriteAsync(output, prefix, cancellationToken);
                foreach (var photo in inlinePhotos)
                {
                    await WriteInlinePhotoAsync(output, photo, cancellationToken);
                }

                foreach (var file in inlineFiles)
                {
                    await WriteInlineFileAsync(output, file, cancellationToken);
                }

                await IcsChunkSerializer.WriteAsync(output, suffix, cancellationToken);
                writtenBytes += entryBytes;
                written++;
            }
        }

        await IcsChunkSerializer.WriteAsync(output, tail, cancellationToken);
    }

    private async Task WriteInlineFileAsync(Stream output, ExportFile file, CancellationToken cancellationToken)
    {
        var content = await fileContent!.OpenAsync(VisibleFiles.Where(f => f.Id == file.Id), cancellationToken);
        if (content is null)
        {
            // Removed since the plan was made: keep the reference rather than drop the link silently.
            await IcsChunkSerializer.WriteAsync(output, $"ATTACH:{FileUriScheme}:{file.Id}\r\n", cancellationToken);
            return;
        }

        await using var stream = content.Content;
        await IcsBinaryAttachmentWriter.WriteAsync(output, file.Head, stream, cancellationToken);
    }

    private async Task WriteInlinePhotoAsync(Stream output, ExportFile photo, CancellationToken cancellationToken)
    {
        var content = await photoContent!.OpenAsync(photo.Id, cancellationToken);
        if (content is null)
        {
            await IcsChunkSerializer.WriteAsync(output, $"ATTACH:{PhotoUriScheme}:{photo.Id}\r\n", cancellationToken);
            return;
        }

        await using var stream = content.Content;
        await IcsBinaryAttachmentWriter.WriteAsync(output, photo.Head, stream, cancellationToken);
    }

    // Every filter JournalEntriesQueryParams carries has to be listed here, because this decides the
    // "-filtered" segment in the exported filename — a set narrowed by a filter this misses would be
    // handed to the user named as the full export. Adding a filter to the query model means adding it
    // here too; ExportFiltered_FileName_* pins each one.
    private static bool HasAnyFilter(JournalEntriesQueryParams query) =>
        !string.IsNullOrWhiteSpace(query.Search)
        || query.TagIds is { Length: > 0 }
        || query.ContactIds is { Length: > 0 }
        || query.From is not null
        || query.To is not null
        || query.HasPhotos is not null
        || query.HasFiles is not null
        || query.Status is not null;

    private sealed record ExportLookups(
        IReadOnlyDictionary<Guid, string> TagNames,
        IReadOnlySet<Guid> ExistingPhotoIds,
        IReadOnlyDictionary<Guid, string>? ContactUids,
        IReadOnlyDictionary<Guid, string> PlaceNames);

    // Batches the tag/photo/(optionally) contact lookups for exactly the entries passed in, per chunk, so each chunk's
    // lookups stay scoped to that chunk rather than the whole matched set (issue #343 §5 Goal 8).
    private async Task<ExportLookups> LoadExportLookupsAsync(
        IReadOnlyList<JournalEntry> entries, bool includeContacts, bool includePlaceNames, CancellationToken cancellationToken)
    {
        // A linked place's name is written only for a locations.read holder (issue #380 §8.4); never GEO.
        var placeNames = await IcsPlaces.NamesAsync(context, entries.Select(e => e.LocationId), includePlaceNames, cancellationToken);

        var tagIds = entries.SelectMany(e => e.EntryTags.Select(t => t.JournalTagId)).Distinct().ToList();
        var tagNames = tagIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await context.JournalTags
                .Where(t => tagIds.Contains(t.JournalTagId))
                .ToDictionaryAsync(t => t.JournalTagId, t => t.Name, cancellationToken);

        var photoIds = entries.SelectMany(e => e.Photos.Select(p => p.PhotoId)).Distinct().ToList();
        // Issue #428: a photo is written by its own id; import still accepts an old export's file ids.
        var existingPhotoIds = await photos.ExistingIdsAsync(photoIds, cancellationToken);

        IReadOnlyDictionary<Guid, string>? contactUids = null;
        if (includeContacts)
        {
            var contactIds = entries
                .SelectMany(e => e.Contacts.Select(c => c.ContactId)).Distinct().ToList();
            contactUids = contactIds.Count == 0
                ? new Dictionary<Guid, string>()
                : await contacts.ResolveExternalUidsAsync(contactIds, cancellationToken);
        }

        return new ExportLookups(tagNames, existingPhotoIds, contactUids, placeNames);
    }

    private static IcalJournal BuildVJournal(
        JournalEntry entry, ExportLookups lookups,
        IReadOnlyDictionary<Guid, ExportFile> inlineFiles, IReadOnlyDictionary<Guid, ExportFile> inlinePhotos)
    {
        var journal = new IcalJournal
        {
            Uid = entry.ExternalUid,
            Summary = entry.Title,
            Description = entry.Content,
            // VJOURNAL status set is DRAFT/FINAL/CANCELLED; Odyssey has only active vs archived (§9).
            Status = entry.Archived is null ? "FINAL" : "CANCELLED",
            // Date component only (VALUE=DATE) — a journal entry carries no time of day.
            Start = new CalDateTime(entry.EntryDate.Year, entry.EntryDate.Month, entry.EntryDate.Day),
        };

        if (IcsPlaces.ExportText(entry.LocationId, entry.Location, lookups.PlaceNames) is { } place)
        {
            journal.Properties.Add(new CalendarProperty(LocationProperty, place));
        }

        foreach (var link in entry.EntryTags)
        {
            if (lookups.TagNames.TryGetValue(link.JournalTagId, out var name))
            {
                journal.Categories.Add(name);
            }
        }

        // X-ODYSSEY-CONTACT is emitted only when the caller holds contacts.read (§9/§10.2).
        if (lookups.ContactUids is { } contactUids)
        {
            foreach (var link in entry.Contacts)
            {
                if (contactUids.TryGetValue(link.ContactId, out var uid))
                {
                    journal.Properties.Add(new CalendarProperty(ContactProperty, uid));
                }
            }
        }

        // A photo or file whose content travels inline is written by the caller; only one that cannot keeps its bare
        // reference (issue #428 §3.3: a photo by its PhotoId). A link whose library Photo no longer resolves is dropped,
        // mirroring the read DTO.
        foreach (var photo in entry.Photos.OrderBy(p => p.Position))
        {
            if (!inlinePhotos.ContainsKey(photo.PhotoId) && lookups.ExistingPhotoIds.Contains(photo.PhotoId))
            {
                journal.Attachments.Add(new Attachment { Uri = new Uri($"{PhotoUriScheme}:{photo.PhotoId}") });
            }
        }

        foreach (var attachment in entry.Attachments.Where(a => !inlineFiles.ContainsKey(a.FileId)).OrderBy(a => a.CreatedAt))
        {
            journal.Attachments.Add(new Attachment { Uri = new Uri($"{FileUriScheme}:{attachment.FileId}") });
        }

        return journal;
    }
}
