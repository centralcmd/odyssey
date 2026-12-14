using Microsoft.AspNetCore.Components;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Application;

namespace Odyssey.Client.Pages.Journal;

/// <summary>
/// The code-behind the two single-file <c>.ics</c> import dialogs of the journal module share (issue #718 DU-11):
/// <see cref="ImportJournalEntriesDialog"/> (VJOURNAL) and <see cref="ImportTasksDialog"/> (VTODO). It owns the pick,
/// the pre-checks against the effective limit, the native upload with the typed-client fallback, the announcement,
/// the focus move to the result heading and the reset; each dialog supplies its markup and the few kind-specific
/// hooks below. The calendar import is not one of these: its phases, target calendar and stop-upload flow are its own.
/// </summary>
/// <typeparam name="TResult">The import's result DTO.</typeparam>
public abstract class IcsImportDialogBase<TResult> : ComponentBase
    where TResult : class
{
    // The most the typed-client fallback reads into the WASM heap (its arrays top out near 2 GB, and the heap well
    // before that once copied). Only reached when the browser holds no handle to the picked file.
    // A named per-surface megabyte constant, not a server cap: it narrows nothing the server enforces.
    private const int FallbackMaxMegabytes = 512;
    private const long FallbackMaxBytes = FallbackMaxMegabytes * 1024L * 1024;

    private readonly HashSet<string> openReasons = new(StringComparer.Ordinal);
    private bool focusResultPending;

    // Effective limit (issue #343 §3/§11) — read from the live IImportLimitsCache, which itself
    // falls back to the shipped default when the load fails, so the dialog still opens and accepts
    // a file at that limit rather than erroring out (fe C4 — the fallback lives in the cache, not
    // here; see ImportLimitsCache.Fallback).
    private ImportLimitsDto limits = ImportLimitsCache.Fallback;

    [Inject] protected IImportLimitsCache ImportLimits { get; set; } = default!;

    [Inject] protected INativeTransfer NativeTransfer { get; set; } = default!;

    [Parameter] public bool Open { get; set; }

    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    /// <summary>Fires after an import that created or updated any rows, so the page reloads what it shows.</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    /// <summary>The picker's container: the browser keeps the picked File for it, so a large file uploads straight from disk.</summary>
    protected abstract string UploadId { get; }

    /// <summary>What the live region says while the file uploads (WCAG 4.1.3).</summary>
    protected abstract string ImportingAnnouncement { get; }

    /// <summary>The endpoint the browser posts the picked file to.</summary>
    protected abstract string ImportUrl { get; }

    /// <summary>This kind's effective import cap, in megabytes, out of the limits.</summary>
    protected abstract int MaxImportMegabytes(ImportLimitsDto importLimits);

    /// <summary>The typed-client fallback, used when the browser holds no handle to the picked file.</summary>
    protected abstract Task<ApiResult<TResult>> ImportAsync(ApiUpload upload);

    /// <summary>The rows the import created.</summary>
    protected abstract int ImportedCount(TResult result);

    /// <summary>The rows the import updated in place.</summary>
    protected abstract int UpdatedCount(TResult result);

    /// <summary>The rows skipped, summed over the reasons; zero without a result.</summary>
    protected abstract int SkippedTotal { get; }

    /// <summary>The sentence on the attached files (and photos) stored or matched, or null when there were none.</summary>
    protected abstract string? AttachedContentMessage { get; }

    /// <summary>The result's skip reasons, mapped once when the result arrives rather than on every render.</summary>
    protected abstract IEnumerable<ImportResultSummary.Group> SkipGroupsOf(TResult result);

    protected IReadOnlyList<OdsUploadFile> Files { get; private set; } = [];

    protected string? FileError { get; private set; }

    protected string? Error { get; private set; }

    protected bool IsImporting { get; private set; }

    protected TResult? Result { get; private set; }

    protected IReadOnlyList<ImportResultSummary.Group> SkipGroups { get; private set; } = [];

    protected string FileName { get; private set; } = "file";

    protected string? Announce { get; private set; }

    /// <summary>The result heading, which takes focus once the summary renders.</summary>
    protected ElementReference ResultHeading { get; set; }

    /// <summary>The skip reasons expanded in the result.</summary>
    protected IReadOnlySet<string> OpenReasons => openReasons;

    protected long ImportLimitBytes => MaxImportMegabytes(limits) * 1024L * 1024;

    protected override async Task OnParametersSetAsync()
    {
        if (!Open)
        {
            return;
        }

        limits = await ImportLimits.GetAsync();
    }

    protected void OnFilesChanged(IReadOnlyList<OdsUploadFile> files)
    {
        Files = files;
        FileError = null;
        Error = null;
    }

    protected async Task SubmitAsync()
    {
        if (IsImporting)
        {
            return;
        }

        FileError = null;
        Error = null;

        var importLimitBytes = ImportLimitBytes;
        var file = Files.FirstOrDefault()?.Source;
        if (file is null)
        {
            FileError = "Choose a .ics file to import.";
        }
        else if (!file.Name.EndsWith(".ics", StringComparison.OrdinalIgnoreCase))
        {
            FileError = "That isn't a .ics file. iCalendar files use the .ics extension.";
        }
        else if (file.Size > importLimitBytes)
        {
            FileError = $"That file is larger than the {ByteSize.Format(importLimitBytes)} limit.";
        }

        if (FileError is not null)
        {
            return;
        }

        IsImporting = true;
        // A file carrying attachments can take minutes to upload; say it started (WCAG 4.1.3).
        Announce = ImportingAnnouncement;
        try
        {
            // The browser posts the picked file itself when it can — an import carrying attached files can be far
            // larger than the WASM heap. The typed client is the fallback, with the same effective value used for the
            // pre-check above and for OpenReadStream (issue #343 fe C2).
            var native = await NativeTransfer.TryUploadAsync<TResult>(UploadId, file!, ImportUrl, "text/calendar");
            if (native is null && file!.Size > FallbackMaxBytes)
            {
                // The typed client reads the whole file into the WASM heap, which cannot hold a very large one.
                Error = $"This browser could not stream the file, and files over {ByteSize.Format(FallbackMaxBytes)} "
                    + "cannot be read into the page. Choose the file again with Browse, then import.";
                return;
            }

            var outcome = native ?? await ImportAsync(file!.ToApiUpload(importLimitBytes));
            if (!outcome.IsSuccess)
            {
                Error = outcome.Error ?? "The file could not be imported.";
                return;
            }

            FileName = string.IsNullOrWhiteSpace(file!.Name) ? "file" : file.Name;
            Result = outcome.Value;
            SkipGroups = [.. SkipGroupsOf(Result!)];

            if (ImportedCount(Result!) > 0 || UpdatedCount(Result!) > 0)
            {
                await OnChanged.InvokeAsync();
            }

            Announce = $"{ImportedCount(Result!)} imported, {UpdatedCount(Result!)} updated, {SkippedTotal} skipped."
                + (AttachedContentMessage is { } attached ? " " + attached : "");
            focusResultPending = true;
        }
        finally
        {
            IsImporting = false;
            // A failed attempt clears "Importing…" so a retry announces it again: the announcer only speaks a message
            // that differs from the one it holds (WCAG 4.1.3).
            if (Result is null)
            {
                Announce = null;
            }
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (Open && Result is null)
        {
            await NativeTransfer.WatchAsync(UploadId);
        }

        // The result heading is rendered inside MudDialog's (deferred) dialog content, so its
        // ElementReference can still be unconfigured on the render that first sets the result — guard on
        // Id (empty ⇒ not yet wired) so FocusAsync never throws, and treat focus as best-effort (the
        // summary is also announced via the live region for assistive tech).
        if (focusResultPending && !string.IsNullOrEmpty(ResultHeading.Id))
        {
            focusResultPending = false;
            try
            {
                await ResultHeading.FocusAsync();
            }
            catch (Exception)
            {
                // The element went away between the guard and the focus call — ignore.
            }
        }
    }

    protected void ToggleReason(string reason)
    {
        if (!openReasons.Remove(reason))
        {
            openReasons.Add(reason);
        }
    }

    protected void Reset()
    {
        Result = null;
        SkipGroups = [];
        Files = [];
        FileError = null;
        Error = null;
        Announce = null;
        openReasons.Clear();
    }

    protected async Task CloseAsync()
    {
        Reset();
        // Drop the browser's reference to the picked file, so a closed dialog holds no handle to it.
        await NativeTransfer.ForgetAsync(UploadId);
        await OpenChanged.InvokeAsync(false);
    }
}
