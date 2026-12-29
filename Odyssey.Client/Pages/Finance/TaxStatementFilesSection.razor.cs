using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

public partial class TaxStatementFilesSection
{
    private OdsConfirm _confirm = default!;

    [Parameter, EditorRequired] public Guid StatementId { get; set; }

    /// <summary>Statement name — shown as the context line in the file viewer.</summary>
    [Parameter] public string? StatementName { get; set; }

    /// <summary>The documents currently attached to this statement (embedded on the statement DTO).</summary>
    [Parameter] public List<ExistingTaxStatementFile> Files { get; set; } = [];

    /// <summary>
    /// The disclosure shell. False renders the section bare — no OdsCollapsible, no header — for a host
    /// that introduces it with its own OdsSectionDivider (an OdsRecordCard body).
    /// </summary>
    [Parameter] public bool Chrome { get; set; } = true;

    [Parameter] public bool CanDownload { get; set; }
    [Parameter] public bool CanDelete { get; set; }

    /// <summary>The id of the section's heading, where focus goes when the file being edited turns out to be gone.</summary>
    [Parameter] public string? HeadingId { get; set; }

    /// <summary>Raised after a detach, or when an edited file turned out to be gone, so the host re-fetches the statement.</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    private bool _isOpen;

    private static readonly string[] PreviewableContentTypes =
        ["image/jpeg", "image/png", "image/webp", "application/pdf"];

    private IEnumerable<OdsFilesRow> FileRows => Files.Select(f => f.FileMetadata.ToFilesRow());

    private ExistingTaxStatementFile FileById(string id) =>
        Files.First(f => f.FileMetadata.Id.ToString() == id);

    private IReadOnlyList<OdsMenuItem> BuildMenu(OdsFilesRow row)
    {
        var file = FileById(row.Id);
        var menu = new List<OdsMenuItem>();

        if (CanDownload && PreviewableContentTypes.Contains(file.FileMetadata.ContentType, StringComparer.OrdinalIgnoreCase))
        {
            menu.Add(new OdsMenuItem { Icon = "visibility", Label = "Preview", OnClick = EventCallback.Factory.Create(this, () => PreviewAsync(file)) });
        }

        if (CanDownload)
        {
            menu.Add(new OdsMenuItem { Icon = "download", Label = "Download", OnClick = EventCallback.Factory.Create(this, () => DownloadAsync(file)) });
        }

        menu.Add(OdsMenuItem.CopyId(EventCallback.Factory.Create(this, () => Clipboard.CopyAsync(file.FileMetadata.Id.ToString(), OdsCopied.Id("File")))));

        return menu;
    }

    private async Task DownloadAsync(ExistingTaxStatementFile file)
    {
        var content = await FilesApi.GetContentAsync(file.FileMetadata.Id);
        if (content is null)
        { Snackbar.Add("Download failed.", Severity.Error); return; }

        await JsRuntime.SaveFileAsync(content, file.FileMetadata.FileName);
    }

    // "Preview" opens the design-system file viewer (FilePreviewDialog), the same
    // in-app document viewer the account/transaction file sections use.
    private async Task PreviewAsync(ExistingTaxStatementFile file)
    {
        var content = await FilesApi.GetContentAsync(file.FileMetadata.Id);
        if (content is null)
        { Snackbar.Add("Preview failed.", Severity.Error); return; }

        var contentType = content.ContentType ?? file.FileMetadata.ContentType;
        var blobUrl = await JsRuntime.InvokeAsync<string>("createBlobUrl", content.Bytes, contentType);
        _preview = new PreviewState(blobUrl, contentType, file.FileMetadata.FileName,
            file.FileMetadata.SizeBytes, file.FileMetadata.UploadedAtUtc, file.FileMetadata.FileType);
        _previewKey = Guid.NewGuid();
        _previewOpen = true;
    }

    private PreviewState? _preview;
    private Guid _previewKey;
    private bool _previewOpen;

    private sealed record PreviewState(
        string BlobUrl, string ContentType, string FileName, long SizeBytes, DateTime UploadedAtUtc,
        Odyssey.Dtos.FileType FileType);

    private EventCallback<OdsFilesRow> DeleteAction =>
        CanDelete ? EventCallback.Factory.Create<OdsFilesRow>(this, row => ConfirmDetachAsync(FileById(row.Id))) : default;

    private async Task ConfirmDetachAsync(ExistingTaxStatementFile file)
    {
        var confirmed = await _confirm.AskAsync("Detach document", $"Detach '{file.FileMetadata.FileName}' from this tax statement?", "Detach", "link_off");

        if (confirmed
            && (await TaxStatements.DetachFileAsync(StatementId, file.FileMetadata.Id)).Toast(Snackbar, "Detach failed", "Document detached."))
        {
            await OnChanged.InvokeAsync();
        }
    }
}
