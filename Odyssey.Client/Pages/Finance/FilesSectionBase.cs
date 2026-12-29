using Odyssey.Client.Components;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>
/// Shared load / preview / download / detach machinery for the file sections on account and
/// transaction detail panels. Subclasses supply the markup and the type-specific hooks: the
/// API path, the parent noun, how to read a row's metadata and how to surface a preview.
/// Attaching belongs to the host's <i>Attach documents</i> action, editing to the shared table.
/// </summary>
public abstract class FilesSectionBase<TFile> : ComponentBase
{
    [Inject] protected IFilesApiClient Files { get; set; } = default!;
    [Inject] protected ISnackbar Snackbar { get; set; } = default!;
    [Inject] protected IJSRuntime JsRuntime { get; set; } = default!;
    [Inject] protected IClipboardService Clipboard { get; set; } = default!;
    [Inject] protected IFileDetailsEditor Editor { get; set; } = default!;

    [Parameter] public bool CanDelete { get; set; }
    [Parameter] public bool CanDownload { get; set; }

    /// <summary>The id of the section's heading, where focus goes when the file being edited turns out to be gone.</summary>
    [Parameter] public string? HeadingId { get; set; }

    protected OdsConfirm confirm = default!;
    protected List<TFile> items = [];
    protected bool isLoading;
    protected readonly HashSet<Guid> deletingFiles = [];
    protected readonly HashSet<Guid> downloadingFiles = [];
    protected readonly HashSet<Guid> previewingFiles = [];

    private static readonly string[] PreviewableContentTypes =
        ["image/jpeg", "image/jpg", "image/png", "image/gif", "image/webp", "application/pdf"];

    /// <summary>Loads this parent's attachments through its own typed client.</summary>
    protected abstract Task<ApiResult<List<TFile>>> ListFilesAsync();

    /// <summary>Detaches one attachment through this parent's typed, parent-routed client.</summary>
    protected abstract Task<ApiResult> DetachFileAsync(Guid fileId);

    /// <summary>The parent noun used in user-facing messages ("account", "transaction").</summary>
    protected abstract string EntityNoun { get; }

    /// <summary>Reads the shared metadata off a row of the concrete file type.</summary>
    protected abstract ExistingFileMetadata MetadataOf(TFile file);

    /// <summary>Builds and opens the concrete preview dialog once a blob URL is ready.</summary>
    protected abstract void ShowPreview(TFile file, string blobUrl, string contentType);

    protected static bool IsPreviewable(string contentType) =>
        PreviewableContentTypes.Contains(contentType, StringComparer.OrdinalIgnoreCase);

    [Inject] protected IRenderInteractivity Interactivity { get; set; } = default!;

    protected override async Task OnInitializedAsync()
    {
        if (!Interactivity.IsInteractive)
        {
            return;
        }

        await LoadFilesAsync();
    }

    protected async Task LoadFilesAsync()
    {
        isLoading = true;
        items = (await ListFilesAsync()).ItemsOrToast(Snackbar, "files");
        isLoading = false;
    }

    /// <summary>A file edited here or elsewhere: the held copies follow, with no re-read.</summary>
    protected void ApplyUpdate(FileMetadataResponse updated) => items.Select(MetadataOf).Apply(updated);

    protected async Task PreviewFileAsync(TFile file)
    {
        var meta = MetadataOf(file);
        if (!previewingFiles.Add(meta.Id))
        {
            return;
        }

        StateHasChanged();
        try
        {
            var content = await Files.GetContentAsync(meta.Id);
            if (content is null)
            { Snackbar.Add("Preview failed.", Severity.Error); return; }

            var contentType = content.ContentType ?? meta.ContentType;
            var blobUrl = await JsRuntime.InvokeAsync<string>("createBlobUrl", content.Bytes, contentType);
            ShowPreview(file, blobUrl, contentType);
        }
        catch (Exception ex) { Snackbar.Add($"Preview failed: {ex.Message}", Severity.Error); }
        finally { previewingFiles.Remove(meta.Id); }
    }

    protected async Task DownloadFileAsync(TFile file)
    {
        var meta = MetadataOf(file);
        if (!downloadingFiles.Add(meta.Id))
        {
            return;
        }

        StateHasChanged();
        try
        {
            var content = await Files.GetContentAsync(meta.Id);
            if (content is null)
            { Snackbar.Add("Download failed.", Severity.Error); return; }

            await JsRuntime.SaveFileAsync(content, meta.FileName);
        }
        catch (Exception ex) { Snackbar.Add($"Download failed: {ex.Message}", Severity.Error); }
        finally { downloadingFiles.Remove(meta.Id); }
    }

    protected async Task ConfirmDeleteAsync(TFile file)
    {
        var meta = MetadataOf(file);
        var confirmed = await confirm.AskAsync("Detach file", $"Detach '{meta.FileName}' from this {EntityNoun}?", "Detach", "link_off");

        if (confirmed)
        {
            await DeleteFileAsync(file);
        }
    }

    private async Task DeleteFileAsync(TFile file)
    {
        var meta = MetadataOf(file);
        if (!deletingFiles.Add(meta.Id))
        {
            return;
        }

        StateHasChanged();
        try
        {
            var result = await DetachFileAsync(meta.Id);
            if (IsAlreadyDetached(result))
            {
                Snackbar.Add("File was already detached.", Severity.Info);
                items.RemoveAll(f => MetadataOf(f).Id == meta.Id);
            }
            else if (result.Toast(Snackbar, "Delete failed", "File detached."))
            {
                items.RemoveAll(f => MetadataOf(f).Id == meta.Id);
            }
        }
        finally { deletingFiles.Remove(meta.Id); }
    }

    /// <summary>
    /// A detach answered <c>404</c> means the link is already gone — another tab or another user
    /// detached it first (issue #287 H3 made that a <c>404</c> rather than a silent <c>204</c>). The row is
    /// stale either way, so it is dropped rather than left on screen beside a "Delete failed" toast.
    /// </summary>
    internal static bool IsAlreadyDetached(ApiResult result) =>
        !result.IsSuccess && result.Status == System.Net.HttpStatusCode.NotFound;

}
