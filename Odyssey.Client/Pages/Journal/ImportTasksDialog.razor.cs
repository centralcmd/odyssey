using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Journal;

/// <summary>
/// The VTODO import's hooks into <see cref="IcsImportDialogBase{TResult}"/>: its upload id, limit, endpoint, and the
/// result sentences for the unresolved tag and attachment links and the attached files.
/// </summary>
public partial class ImportTasksDialog
{
    protected override string UploadId => "task-import-upload";

    protected override string ImportingAnnouncement => "Importing tasks…";

    protected override string ImportUrl => Tasks.ImportIcsUrl;

    protected override int MaxImportMegabytes(ImportLimitsDto importLimits) => importLimits.TaskIcsMaxImportMegabytes;

    protected override Task<ApiResult<TaskIcsImportResult>> ImportAsync(ApiUpload upload) => Tasks.ImportIcsAsync(upload);

    protected override int ImportedCount(TaskIcsImportResult result) => result.ImportedCount;

    protected override int UpdatedCount(TaskIcsImportResult result) => result.UpdatedCount;

    protected override IEnumerable<ImportResultSummary.Group> SkipGroupsOf(TaskIcsImportResult result) =>
        result.Skipped.Select(g => new ImportResultSummary.Group(g.Reason, g.Count, g.SampleTitles));

    protected override int SkippedTotal => Result?.Skipped.Sum(g => g.Count) ?? 0;

    private int SoftSkips => Result is null ? 0 : Result.SkippedTagLinkCount + Result.SkippedAttachmentCount;

    private string SoftSkipMessage
    {
        get
        {
            var tags = Result?.SkippedTagLinkCount ?? 0;
            var attachments = Result?.SkippedAttachmentCount ?? 0;
            var parts = new List<string>();
            if (tags > 0)
            {
                parts.Add($"{tags} tag {(tags == 1 ? "name" : "names")} didn't match a board tag");
            }

            if (attachments > 0)
            {
                parts.Add($"{attachments} {(attachments == 1 ? "attachment" : "attachments")} couldn't be linked");
            }

            return $"{string.Join(" and ", parts)} — left off, but the tasks themselves imported.";
        }
    }

    // "2 attached files stored; 1 matched to a file already stored, so not stored again." Null when the file carried
    // no attached files.
    protected override string? AttachedContentMessage
    {
        get
        {
            if (Result is not { } r || !(r.StoredFileCount > 0 || r.ReusedFileCount > 0))
            {
                return null;
            }

            var parts = new List<string>();
            if (r.StoredFileCount > 0)
            {
                parts.Add($"{r.StoredFileCount} attached {(r.StoredFileCount == 1 ? "file" : "files")} stored");
            }

            if (r.ReusedFileCount > 0)
            {
                parts.Add($"{r.ReusedFileCount} matched to {(r.ReusedFileCount == 1 ? "a file" : "files")} already stored, so not stored again");
            }

            return string.Join("; ", parts) + ".";
        }
    }
}
