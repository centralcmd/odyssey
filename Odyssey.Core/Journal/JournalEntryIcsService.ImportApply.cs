using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Odyssey.Core.FileStorage.Files;
using Odyssey.Core.Journal.Originals;
using Odyssey.Core.Finance;
using Odyssey.Context;
using Odyssey.Dtos.Journal;
using Odyssey.Core.Journal;
using Odyssey.Core.Journal.Interop;
using Ical.Net.Serialization;
using IcalCalendar = Ical.Net.Calendar;
using IcalJournal = Ical.Net.CalendarComponents.Journal;
using CalendarProperty = Ical.Net.CalendarProperty;
using Attachment = Ical.Net.DataTypes.Attachment;

namespace Odyssey.Core.Journal;

public partial class JournalEntryIcsService
{
    // ── Reference collection + batched resolution ───────────────────────────────

    private sealed record CollectedReferences(
        List<string> ContactUids, List<Guid> AttachmentFileIds, List<Guid> PhotoFileIds);

    private static CollectedReferences CollectReferences(IEnumerable<IcalJournal> journals)
    {
        var contactUids = new HashSet<string>(StringComparer.Ordinal);
        var attachmentFileIds = new HashSet<Guid>();
        var photoFileIds = new HashSet<Guid>();

        foreach (var journal in journals)
        {
            foreach (var uid in journal.Properties.GetMany<string>(ContactProperty))
            {
                if (!string.IsNullOrEmpty(uid))
                {
                    contactUids.Add(uid);
                }
            }

            foreach (var attachment in journal.Attachments)
            {
                if (TryParseAttachment(attachment, out var scheme, out var fileId) && fileId is { } id)
                {
                    if (scheme == FileUriScheme)
                    {
                        attachmentFileIds.Add(id);
                    }
                    else if (scheme == PhotoUriScheme)
                    {
                        photoFileIds.Add(id);
                    }
                }
            }
        }

        return new CollectedReferences(
            contactUids.ToList(), attachmentFileIds.ToList(), photoFileIds.ToList());
    }

    // ── Per-block field application ─────────────────────────────────────────────

    private static void ApplyLocation(JournalEntry entry, IcalJournal journal, IcsPlaces places)
    {
        var location = journal.Properties.Get<string>(LocationProperty);

        // Over-length is dropped: on create the field stays unset, on update the existing value is left
        // unchanged (§9 F5) — never cleared by an over-length import.
        if (location is { Length: > MaxLocationLength })
        {
            return;
        }

        var value = string.IsNullOrEmpty(location) ? null : location;
        if (places.Enabled)
        {
            (entry.LocationId, entry.Location) = places.Map(value);
        }
        else
        {
            // Without both location claims the link is left as it is: only the detail text is imported.
            entry.Location = value;
        }
    }

    private void ApplyStatus(JournalEntry entry, IcalJournal journal, bool isNew, DateTime now)
    {
        var intent = FromVJournalStatus(journal.Status);
        if (isNew)
        {
            entry.Archived = intent == StatusIntent.Cancelled ? now : null;
            return;
        }

        switch (intent)
        {
            case StatusIntent.Cancelled:
                // Archive; keep the original timestamp if already archived (idempotent re-import).
                entry.Archived ??= now;
                break;
            case StatusIntent.Active:
                entry.Archived = null;
                break;
            case StatusIntent.Absent:
                // Leave the current archived state untouched — an absent STATUS is not "un-archive" (§5).
                break;
        }
    }

    private static void ApplyTags(
        JournalEntry entry, IcalJournal journal, Dictionary<string, Guid> tagsByName, LinkSkipCounts counts,
        int maxLinksPerKind, ImportSkipCollector skipped)
    {
        var names = journal.Categories.Select(category => category?.Trim()).Where(name => !string.IsNullOrEmpty(name));
        var resolved = ImportLinks.Resolve(
            names, name => tagsByName.TryGetValue(name!, out var tagId) ? tagId : null, maxLinksPerKind,
            onUnresolved: () => counts.Tags++,
            onCapped: () => Capped(entry, maxLinksPerKind, skipped, () => counts.Tags++));

        ImportLinks.Replace(entry.EntryTags, resolved, link => link.JournalTagId,
            tagId => new JournalEntryTag { JournalTagId = tagId });
    }

    private static void ApplyContacts(
        JournalEntry entry, IcalJournal journal, bool canReadContacts,
        IReadOnlyDictionary<string, Guid> contactIdByUid, LinkSkipCounts counts,
        int maxLinksPerKind, ImportSkipCollector skipped)
    {
        var references = journal.Properties.GetMany<string>(ContactProperty)
            .Where(v => !string.IsNullOrEmpty(v)).ToList();

        // The collection is only replaced when the caller can resolve this kind of reference (§9, N1):
        // without contacts.read, every reference is skipped and the existing links are left entirely
        // untouched — a full-replace would otherwise silently wipe links the caller can't re-resolve.
        if (!canReadContacts)
        {
            counts.Contacts += references.Count;
            return;
        }

        var resolved = ImportLinks.Resolve(
            references, uid => contactIdByUid.TryGetValue(uid, out var contactId) ? contactId : null, maxLinksPerKind,
            onUnresolved: () => counts.Contacts++,
            onCapped: () => Capped(entry, maxLinksPerKind, skipped, () => counts.Contacts++));

        ImportLinks.Replace(entry.Contacts, resolved, link => link.ContactId,
            contactId => new JournalEntryContact { ContactId = contactId });
    }

    /// <summary>
    /// One block's attachment references, in file order, split by kind: an inline file or photo resolved (stored or
    /// matched) by its importer, an <c>odyssey-file:</c>/<c>odyssey-photo:</c> reference resolved against what already
    /// exists. Null where a reference did not resolve. Any other ATTACH (a third party's link) is ignored, never counted.
    /// </summary>
    private static async Task<(List<Guid?> Files, List<Guid?> Photos)> ResolveAttachmentsAsync(
        IcalJournal journal, IcsAttachmentSpool spool, InlineFileImporter inlineFiles, InlinePhotoImporter inlinePhotos,
        ImportLookups lookups, string sampleTitle, CancellationToken cancellationToken)
    {
        var files = new List<Guid?>();
        var photoRefs = new List<Guid?>();
        foreach (var attachment in journal.Attachments)
        {
            if (spool.Find(attachment.Uri) is { } spooled)
            {
                if (spooled.IsPhoto)
                {
                    photoRefs.Add(await inlinePhotos.ResolveAsync(spooled, sampleTitle, cancellationToken));
                }
                else
                {
                    files.Add(await inlineFiles.ResolveAsync(spooled, sampleTitle, cancellationToken));
                }
            }
            else if (TryParseAttachment(attachment, out var scheme, out var id))
            {
                if (scheme == FileUriScheme)
                {
                    files.Add(id is { } fileId && lookups.ExistingAttachmentIds.Contains(fileId) ? fileId : null);
                }
                else
                {
                    photoRefs.Add(id is { } reference && lookups.PhotoIdsByReference.TryGetValue(reference, out var photoId) ? photoId : null);
                }
            }
        }

        return (files, photoRefs);
    }

    private static void ApplyAttachments(
        JournalEntry entry, IReadOnlyList<Guid?> references, bool canLinkFiles,
        DateTime now, LinkSkipCounts counts, int maxLinksPerKind, ImportSkipCollector skipped)
    {
        // Without files.read every reference is skipped and the entry's existing links are left untouched (§9, N1). An
        // inline file never reaches here without files.read: the import is refused up front.
        if (!canLinkFiles)
        {
            counts.Attachments += references.Count;
            return;
        }

        var resolved = ImportLinks.Resolve(
            references, fileId => fileId, maxLinksPerKind,
            onUnresolved: () => counts.Attachments++,
            onCapped: () => Capped(entry, maxLinksPerKind, skipped, () => counts.Attachments++));

        ImportLinks.Replace(entry.Attachments, resolved, link => link.FileId,
            fileId => new JournalEntryAttachment { FileId = fileId, CreatedAt = now });
    }

    private static void ApplyPhotos(
        JournalEntry entry, IReadOnlyList<Guid?> references, bool canReadPhotos, DateTime now, LinkSkipCounts counts,
        int maxLinksPerKind, ImportSkipCollector skipped)
    {
        if (!canReadPhotos)
        {
            counts.Photos += references.Count;
            return;
        }

        // A bare reference no existing photo answers to → skip this link only; it never creates one (issue #428 §3.3).
        var resolved = ImportLinks.Resolve(
            references, photoId => photoId, maxLinksPerKind,
            onUnresolved: () => counts.Photos++,
            onCapped: () => Capped(entry, maxLinksPerKind, skipped, () => counts.Photos++));

        ReplacePhotos(entry, resolved, now);
    }

    private static void Capped(JournalEntry entry, int maxLinksPerKind, ImportSkipCollector skipped, Action count)
    {
        count();
        skipped.Add(LinksCappedReason(maxLinksPerKind), entry.Title);
    }

    private static void ReplacePhotos(JournalEntry entry, IReadOnlyList<Guid> desiredPhotoIds, DateTime now)
    {
        var desired = desiredPhotoIds.ToHashSet();
        foreach (var photo in entry.Photos.Where(p => !desired.Contains(p.PhotoId)).ToList())
        {
            entry.Photos.Remove(photo);
        }

        var existing = entry.Photos.ToDictionary(p => p.PhotoId);
        for (var i = 0; i < desiredPhotoIds.Count; i++)
        {
            var photoId = desiredPhotoIds[i];
            if (existing.TryGetValue(photoId, out var photo))
            {
                photo.Position = i;
            }
            else
            {
                entry.Photos.Add(new JournalEntryPhoto { PhotoId = photoId, Position = i, CreatedAt = now });
            }
        }
    }

    // ── Persistence with DB-authoritative collision handling ────────────────────

    // Persists the import in one SaveChanges. A caught unique-constraint violation (a genuine race with a
    // concurrent import choosing the same new UID) is translated into a per-block collision skip and the
    // save retried, so it never surfaces as a raw 500 / unhandled DbUpdateException (§5 step 3.2, AC 25).
    // Detection is provider-agnostic: after a failed save, any Added entry whose UID now exists in the DB
    // is the loser of a race. Returns the number of entries dropped as collisions.
    private async Task<int> SaveWithCollisionHandlingAsync(
        ImportSkipCollector skipped, IcsPlaces places, CancellationToken cancellationToken)
    {
        var droppedCollisions = 0;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await places.SaveChangesAsync(context, cancellationToken);
                return droppedCollisions;
            }
            catch (DbUpdateException)
            {
                var added = context.ChangeTracker.Entries<JournalEntry>()
                    .Where(e => e.State == EntityState.Added)
                    .Select(e => e.Entity)
                    .ToList();
                if (added.Count == 0)
                {
                    throw;
                }

                var addedUids = added.Select(e => e.ExternalUid).ToList();
                var clashingUids = (await context.JournalEntries
                        .AsNoTracking()
                        .Where(e => addedUids.Contains(e.ExternalUid))
                        .Select(e => e.ExternalUid)
                        .ToListAsync(cancellationToken))
                    .ToHashSet(StringComparer.Ordinal);

                var clashing = added.Where(e => clashingUids.Contains(e.ExternalUid)).ToList();
                if (clashing.Count == 0)
                {
                    throw;
                }

                foreach (var entry in clashing)
                {
                    DetachEntryGraph(entry);
                    skipped.Add("External ID is already in use by another journal entry.", entry.Title);
                    droppedCollisions++;
                }
            }
        }

        throw new DomainConflictException("A concurrent import collision could not be resolved. Please retry.");
    }

    // Detaches the dropped entry and its link rows only. A file or photo the import stored for it stays staged and is
    // saved: it is a complete upload in its own right (a Files-store row or a library photo), the stored counts report
    // it truthfully, and a retry of the same file matches it by content instead of storing it twice. This is reached
    // only on a genuine UID race with another writer.
    private void DetachEntryGraph(JournalEntry entry)
    {
        foreach (var link in entry.EntryTags.ToList())
        {
            context.Entry(link).State = EntityState.Detached;
        }

        foreach (var link in entry.Contacts.ToList())
        {
            context.Entry(link).State = EntityState.Detached;
        }

        foreach (var photo in entry.Photos.ToList())
        {
            context.Entry(photo).State = EntityState.Detached;
        }

        foreach (var attachment in entry.Attachments.ToList())
        {
            context.Entry(attachment).State = EntityState.Detached;
        }

        context.Entry(entry).State = EntityState.Detached;
    }
}
