using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Odyssey.Core.FileStorage.Files;
using Odyssey.Core.Journal.Originals;
using Odyssey.Core.Finance;
using Odyssey.Context;
using Odyssey.Dtos.Journal;
using Odyssey.Core.Journal.Interop;
using Odyssey.Core.Locations;
using IcalCalendar = Ical.Net.Calendar;
using IcalJournal = Ical.Net.CalendarComponents.Journal;
using CalendarProperty = Ical.Net.CalendarProperty;
using Attachment = Ical.Net.DataTypes.Attachment;

namespace Odyssey.Core.Journal;

public partial class JournalEntryIcsService
{
    // ---------------------------------------------------------------- Import

    /// <summary>Upper bound on the calendar's own text once inline files are lifted out — what <c>Ical.Net</c> parses in
    /// memory. Attached files and photos are bounded by the byte cap and disk, never by this.</summary>
    internal const long MaxCalendarTextChars = 64L * 1024 * 1024;

    /// <summary>Inline attachments one import may carry: each costs a temp file and an entry until the import ends.</summary>
    internal const int MaxInlineAttachments = 10_000;

    /// <summary>
    /// Imports a VJOURNAL <c>.ics</c>. Inline (base64) files and photos are spooled to disk by a streaming pre-pass,
    /// then each is matched to a stored file or library photo — the one it was exported from, else any with the same
    /// content — and stored new only when neither matches (files in the Journal area, photos in the library, through
    /// the upload checks). A file carrying inline files needs <paramref name="canLinkFiles"/> (<c>files.read</c>) and
    /// <paramref name="canCreateFiles"/>; one carrying inline photos needs <paramref name="canReadPhotos"/> and
    /// <paramref name="canCreatePhotos"/> — refused whole (403) at the first such attachment without them.
    /// </summary>
    public async Task<JournalEntryIcsImportResult> ImportAsync(
        Stream icsFile, long contentLength, string? contentType, string userId,
        bool canLinkFiles, bool canReadContacts, CancellationToken cancellationToken = default,
        LocationClaims? claims = null, bool canReadPhotos = false, bool canCreateFiles = false, bool canCreatePhotos = false)
    {
        var cap = await limits.GetAsync(cancellationToken);
        var maxFileBytes = Math.Min(cap.JournalIcsMaxImportBytes, transportFileCeiling);
        using var spool = await SpoolAsync(
            icsFile, contentLength, contentType, maxFileBytes, canLinkFiles && canCreateFiles, canReadPhotos && canCreatePhotos,
            cancellationToken);
        var journals = ParseJournals(spool, cap.JournalIcsMaxImportEntries);
        var lookups = await LoadLookupsAsync(journals, userId, canLinkFiles, canReadPhotos, canReadContacts, cancellationToken);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        // One snapshot of each record for the whole import, so a concurrent admin write cannot split
        // one file across two values of the same setting.
        var importLimits = await limits.GetAsync(cancellationToken);
        var maxLinksPerKind = (await journalLimits.GetAsync(cancellationToken)).JournalEntryMaxLinksPerKind;
        var skipped = new ImportSkipCollector(importLimits.ImportMaxSamplesPerSkipReason);
        var counts = new LinkSkipCounts();
        // A file or photo stored new by this import is an upload like any other, so the admin's per-file upload cap
        // applies to it; one matched to a stored file or photo is not stored again, so only the import's caps bound it.
        var maxNewFileBytes = Math.Min(maxFileBytes,
            uploadLimits is null ? long.MaxValue : (await uploadLimits.GetAsync(cancellationToken)).MaxUploadBytes);
        var inlineFiles = new InlineFileImporter(context, fileValidation, fileWriter, userId, maxFileBytes, maxNewFileBytes, skipped);
        var inlinePhotos = new InlinePhotoImporter(context, photoService, userId, maxFileBytes, skipped);
        // Places link only with locations.read + locations.create (issue #380 §8.4); null claims import text.
        var places = await IcsPlaces.ForImportAsync(context, claims ?? LocationClaims.None, userId, timeProvider, cancellationToken);
        var createdByUid = new Dictionary<string, JournalEntry>(StringComparer.Ordinal);
        var imported = 0;
        var updated = 0;

        foreach (var journal in journals)
        {
            // A block that fails any field rule is skipped whole and recorded — never partially applied.
            if (Validate(journal, skipped) is not { } fields)
            {
                continue;
            }

            var (target, isNew) = ResolveTarget(fields, lookups.EntriesByUid, createdByUid, userId, now);

            target.Title = fields.Title;
            target.Content = fields.Content;
            target.EntryDate = fields.EntryDate;
            ApplyLocation(target, journal, places);
            ApplyStatus(target, journal, isNew, now);

            if (isNew)
            {
                imported++;
            }
            else
            {
                target.UpdatedByUserId = userId;
                target.UpdatedAt = now;
                updated++;
            }

            ApplyTags(target, journal, lookups.TagIdsByName, counts, maxLinksPerKind, skipped);
            ApplyContacts(
                target, journal, canReadContacts, lookups.ContactIdsByUid, counts, maxLinksPerKind, skipped);
            var (fileRefs, photoRefs) = await ResolveAttachmentsAsync(
                journal, spool, inlineFiles, inlinePhotos, lookups, fields.Title, cancellationToken);
            ApplyAttachments(target, fileRefs, canLinkFiles, now, counts, maxLinksPerKind, skipped);
            ApplyPhotos(target, photoRefs, canReadPhotos, now, counts, maxLinksPerKind, skipped);
        }

        var collisions = await SaveWithCollisionHandlingAsync(skipped, places, cancellationToken);
        imported -= collisions;

        var result = BuildResult(imported, updated, skipped, counts);
        result.PlacesLinked = places.Linked;
        result.PlacesCreated = places.Created;
        result.StoredFileCount = inlineFiles.Stored;
        result.ReusedFileCount = inlineFiles.Reused;
        result.StoredPhotoCount = inlinePhotos.Stored;
        result.ReusedPhotoCount = inlinePhotos.Reused;
        return result;
    }

    /// <summary>
    /// Reads the upload through the streaming pre-pass, rejecting anything that makes the file as a whole unusable —
    /// wrong content type, over the size cap, inline files or photos the caller may not import. These are
    /// whole-request failures; every per-block problem after this point is a skip, not a throw.
    /// </summary>
    private async Task<IcsAttachmentSpool> SpoolAsync(
        Stream icsFile, long contentLength, string? contentType, long maxFileBytes, bool allowFiles, bool allowPhotos,
        CancellationToken cancellationToken)
    {
        if (!IsAcceptedContentType(contentType))
        {
            throw new DomainValidationException("The uploaded file must be a calendar file (text/calendar).");
        }

        var cap = await limits.GetAsync(cancellationToken);
        var maxImportBytes = cap.JournalIcsMaxImportBytes;
        if (contentLength > maxImportBytes)
        {
            throw new DomainValidationException($"The .ics file exceeds the {maxImportBytes / (1024 * 1024)} MB limit.");
        }

        using var reader = ImportFileReader.OpenBoundedTextReader(icsFile, maxImportBytes, ".ics");
        return await IcsAttachmentSpooler.SpoolAsync(
            reader,
            new IcsAttachmentSpooler.Options(
                maxFileBytes, Math.Min(maxImportBytes, MaxCalendarTextChars),
                AllowAttachments: allowFiles, MaxAttachments: MaxInlineAttachments, AllowPhotos: allowPhotos),
            cancellationToken);
    }

    /// <summary>Parses the spooled calendar text, refusing an unparseable file or more VJOURNALs than the batch limit.</summary>
    private static List<IcalJournal> ParseJournals(IcsAttachmentSpool spool, int? maxEntries)
    {
        IcalCalendar? parsed;
        try
        {
            parsed = IcalCalendar.Load(new StringReader(spool.CalendarText));
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not DomainValidationException)
        {
            throw new DomainValidationException("The file could not be parsed as a valid iCalendar (.ics) file.");
        }

        if (parsed is null)
        {
            throw new DomainValidationException("The file could not be parsed as a valid iCalendar (.ics) file.");
        }

        var journals = parsed.Journals;
        var maxVJournals = maxEntries ?? int.MaxValue;
        if (journals.Count > maxVJournals)
        {
            throw new DomainValidationException($"The file contains more than {maxVJournals} journal entries (VJOURNAL).");
        }

        return [.. journals];
    }

    /// <summary>
    /// Everything the per-block loop needs to resolve a reference, fetched in one batch up front rather
    /// than per block: the entries this file could update, the tag vocabulary, and the contact/file/photo
    /// references the caller is allowed to link.
    /// </summary>
    private sealed record ImportLookups(
        Dictionary<string, JournalEntry> EntriesByUid,
        Dictionary<string, Guid> TagIdsByName,
        IReadOnlyDictionary<string, Guid> ContactIdsByUid,
        IReadOnlySet<Guid> ExistingAttachmentIds,
        IReadOnlyDictionary<Guid, Guid> PhotoIdsByReference);

    private async Task<ImportLookups> LoadLookupsAsync(
        List<IcalJournal> journals, string userId, bool canLinkFiles, bool canReadPhotos, bool canReadContacts,
        CancellationToken cancellationToken)
    {
        // Match targets by UID → ExternalUid. Only load entries whose (well-formed) UID appears in this file.
        var incomingUids = journals
            .Select(j => j.Uid)
            .Where(u => u is not null && u.Length <= MaxExternalUidLength && IsValidExternalUid(u))
            .Select(u => u!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var existing = incomingUids.Count == 0
            ? new List<JournalEntry>()
            : await context.JournalEntries
                .Include(e => e.EntryTags)
                .Include(e => e.Contacts)
                .Include(e => e.Photos)
                .Include(e => e.Attachments)
                .Where(e => incomingUids.Contains(e.ExternalUid))
                .ToListAsync(cancellationToken);

        // Every tag, archived ones included, indexed by case-insensitive exact name: the export writes an archived
        // tag's name too, so matching only active tags made a re-import strip it. On a duplicate name the first wins,
        // and an active tag is offered before an archived one.
        var tagRows = await context.JournalTags
            .Select(t => new { t.JournalTagId, t.Name, t.Archived })
            .ToListAsync(cancellationToken);
        var tagsByName = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tagRows.OrderBy(t => t.Archived is null ? 0 : 1).ThenBy(t => t.JournalTagId))
        {
            tagsByName.TryAdd(tag.Name, tag.JournalTagId);
        }

        var references = CollectReferences(journals);
        var contactIdByUid = canReadContacts && references.ContactUids.Count > 0
            ? await contacts.ResolveIdsByExternalUidAsync(references.ContactUids, cancellationToken)
            : new Dictionary<string, Guid>(StringComparer.Ordinal);
        var existingAttachmentIds = canLinkFiles && references.AttachmentFileIds.Count > 0
            ? await files.ExistingIdsAsync(references.AttachmentFileIds, cancellationToken)
            : (IReadOnlySet<Guid>)new HashSet<Guid>();
        // Issue #428 §3.3: a reference resolves to an existing photo (by photo id, or by the file id a photo wrapped
        // before the move) and never creates one. Linking photos needs photos.read.
        var photoIdByReference = canReadPhotos && references.PhotoFileIds.Count > 0
            ? await photos.ResolveReferencesAsync(references.PhotoFileIds, cancellationToken)
            : new Dictionary<Guid, Guid>();

        return new ImportLookups(
            existing.ToDictionary(e => e.ExternalUid, StringComparer.Ordinal),
            tagsByName,
            contactIdByUid,
            existingAttachmentIds,
            photoIdByReference);
    }

    /// <summary>The validated scalar fields of one VJOURNAL block, ready to write onto a row.</summary>
    private readonly record struct EntryFields(string? Uid, string Title, string Content, DateTime EntryDate);

    /// <summary>
    /// Field-level validation for one block. Returns null and records the reason when the block cannot be
    /// imported; every rule here is a per-block skip so one bad entry never fails the file.
    /// </summary>
    private static EntryFields? Validate(IcalJournal journal, ImportSkipCollector skipped)
    {
        var title = journal.Summary?.Trim();
        var sample = string.IsNullOrWhiteSpace(title) ? UntitledEntry : title;

        var rawUid = journal.Uid;

        // A UID longer than the column would, on a strict-mode MariaDB, surface as a non-duplicate
        // DbUpdateException the collision handler doesn't recognize — a whole-batch 500 that breaks the
        // skip-and-continue contract. Bound it here so an over-length UID is a clean per-block skip.
        // Checked before the pattern so the regex only ever runs over a bounded value.
        if (rawUid is { Length: > MaxExternalUidLength })
        {
            skipped.Add($"UID exceeds the maximum length of {MaxExternalUidLength} characters.", sample);
            return null;
        }

        if (rawUid is not null && !IsValidExternalUid(rawUid))
        {
            skipped.Add("Invalid UID: control characters or leading/trailing whitespace not allowed.", sample);
            return null;
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            skipped.Add("Entry is missing a title (SUMMARY).", sample);
            return null;
        }

        if (title.Length > MaxTitleLength)
        {
            skipped.Add($"Title exceeds the maximum length of {MaxTitleLength} characters.", sample);
            return null;
        }

        var content = journal.Description;
        if (string.IsNullOrWhiteSpace(content))
        {
            skipped.Add("Entry is missing content (DESCRIPTION).", sample);
            return null;
        }

        if (content.Length > MaxContentLength)
        {
            skipped.Add($"Description exceeds the maximum length of {MaxContentLength} characters.", sample);
            return null;
        }

        var entryDate = ToEntryDate(journal.Start);
        if (entryDate is null)
        {
            skipped.Add("Entry date (DTSTART) is required.", sample);
            return null;
        }

        if (entryDate.Value.Year is < 1900 or > 2100)
        {
            skipped.Add("Entry date must fall within the years 1900–2100.", sample);
            return null;
        }

        return new EntryFields(
            string.IsNullOrEmpty(rawUid) ? null : rawUid, title, content, entryDate.Value);
    }

    /// <summary>
    /// Finds the row this block writes to: an existing entry with the same UID, a row created earlier in
    /// this same file (last-write-wins on a duplicate UID), or a new entry.
    /// </summary>
    private (JournalEntry Target, bool IsNew) ResolveTarget(
        EntryFields fields, Dictionary<string, JournalEntry> entriesByUid,
        Dictionary<string, JournalEntry> createdByUid, string userId, DateTime now)
    {
        if (fields.Uid is { } uid)
        {
            if (entriesByUid.TryGetValue(uid, out var existingRow))
            {
                return (existingRow, false);
            }

            if (createdByUid.TryGetValue(uid, out var createdRow))
            {
                return (createdRow, false);
            }
        }

        var target = new JournalEntry
        {
            ExternalUid = fields.Uid ?? JournalEntryService.NewExternalUid(),
            Title = fields.Title,
            Content = fields.Content,
            CreatedByUserId = userId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.JournalEntries.Add(target);
        if (fields.Uid is { } newUid)
        {
            createdByUid[newUid] = target;
        }

        return (target, true);
    }

    private static JournalEntryIcsImportResult BuildResult(
        int imported, int updated, ImportSkipCollector skipped, LinkSkipCounts counts) => new()
        {
            ImportedCount = imported,
            UpdatedCount = updated,
            Skipped = skipped.ToGroups((reason, count, samples) => new JournalEntryImportSkipGroup
            {
                Reason = reason,
                Count = count,
                SampleTitles = samples,
            }),
            SkippedTagLinkCount = counts.Tags,
            SkippedContactLinkCount = counts.Contacts,
            SkippedAttachmentCount = counts.Attachments,
            SkippedPhotoCount = counts.Photos,
        };
}
