using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Journal;

/// <summary>
/// The VJOURNAL import's hooks into <see cref="IcsImportDialogBase{TResult}"/>: its upload id, limit, endpoint, and the
/// result sentences for the four link kinds and the attached files and photos.
/// </summary>
public partial class ImportJournalEntriesDialog
{
    protected override string UploadId => "journal-import-upload";

    protected override string ImportingAnnouncement => "Importing journal entries…";

    protected override string ImportUrl => Journal.ImportUrl;

    protected override int MaxImportMegabytes(ImportLimitsDto importLimits) => importLimits.JournalIcsMaxImportMegabytes;

    protected override Task<ApiResult<JournalEntryIcsImportResult>> ImportAsync(ApiUpload upload) => Journal.ImportAsync(upload);

    protected override int ImportedCount(JournalEntryIcsImportResult result) => result.ImportedCount;

    protected override int UpdatedCount(JournalEntryIcsImportResult result) => result.UpdatedCount;

    protected override IEnumerable<ImportResultSummary.Group> SkipGroupsOf(JournalEntryIcsImportResult result) =>
        result.Skipped.Select(g => new ImportResultSummary.Group(g.Reason, g.Count, g.SampleTitles));

    protected override int SkippedTotal => Result?.Skipped.Sum(g => g.Count) ?? 0;

    private int SoftSkips => Result is null
        ? 0
        : Result.SkippedTagLinkCount + Result.SkippedContactLinkCount
          + Result.SkippedAttachmentCount + Result.SkippedPhotoCount;

    // The four link-level skip tallies, joined into one sentence (§3 #6 / §6): "3 tag links, 1 contact
    // link, and 2 attachments couldn't be resolved and were left off — the entries themselves imported."
    private string SoftSkipMessage
    {
        get
        {
            var parts = new List<string>();
            AddPart(parts, Result?.SkippedTagLinkCount ?? 0, "tag link", "tag links");
            AddPart(parts, Result?.SkippedContactLinkCount ?? 0, "contact link", "contact links");
            AddPart(parts, Result?.SkippedAttachmentCount ?? 0, "attachment", "attachments");
            AddPart(parts, Result?.SkippedPhotoCount ?? 0, "photo", "photos");

            var single = parts.Count == 1 && SoftSkips == 1;
            var joined = parts.Count switch
            {
                1 => parts[0],
                2 => $"{parts[0]} and {parts[1]}",
                _ => $"{string.Join(", ", parts.Take(parts.Count - 1))}, and {parts[^1]}",
            };
            return $"{joined} couldn't be resolved and {(single ? "was" : "were")} left off — the entries themselves imported. See reasons above.";
        }
    }

    // "2 attached files stored; 1 photo added to the library; 3 matched to files or photos already stored, so not
    // stored again." Null when the file carried no attached files or photos.
    protected override string? AttachedContentMessage
    {
        get
        {
            if (Result is not { } r
                || !(r.StoredFileCount > 0 || r.ReusedFileCount > 0 || r.StoredPhotoCount > 0 || r.ReusedPhotoCount > 0))
            {
                return null;
            }

            var parts = new List<string>();
            var storedFiles = r.StoredFileCount;
            var storedPhotos = r.StoredPhotoCount;
            var reused = r.ReusedFileCount + r.ReusedPhotoCount;
            if (storedFiles > 0)
            {
                parts.Add($"{storedFiles} attached {(storedFiles == 1 ? "file" : "files")} stored");
            }

            if (storedPhotos > 0)
            {
                parts.Add($"{storedPhotos} {(storedPhotos == 1 ? "photo" : "photos")} added to the photo library");
            }

            if (reused > 0)
            {
                parts.Add($"{reused} matched to {(reused == 1 ? "a file or photo" : "files or photos")} already stored, so not stored again");
            }

            return string.Join("; ", parts) + ".";
        }
    }

    private static void AddPart(List<string> parts, int count, string singular, string plural)
    {
        if (count > 0)
        {
            parts.Add($"{count} {(count == 1 ? singular : plural)}");
        }
    }
}
