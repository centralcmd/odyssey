using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

public partial class ContractFilesTable
{
    private OdsConfirm _confirm = default!;

    /// <summary>The owning contract id (the download/detach route's <c>{id}</c>).</summary>
    [Parameter, EditorRequired] public Guid ContractId { get; set; }

    /// <summary>The contract's documents. An edit is written into these, so the contract the page holds stays current.</summary>
    [Parameter] public IReadOnlyList<ExistingContractFile> Files { get; set; } = [];

    [Parameter] public bool CanDownload { get; set; }

    [Parameter] public bool CanDelete { get; set; }

    /// <summary>The id of the section's heading, where focus goes when the file being edited turns out to be gone.</summary>
    [Parameter] public string? HeadingId { get; set; }

    /// <summary>Raised after a detach, or when an edited file turned out to be gone, so the host re-fetches the contract.</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    private IEnumerable<OdsFilesRow> FileRows => Files.Select(f => f.FileMetadata.ToFilesRow());

    private ExistingFileMetadata FileById(string id) => Files.First(f => f.FileMetadata.Id.ToString() == id).FileMetadata;

    private IReadOnlyList<OdsMenuItem> BuildMenu(OdsFilesRow row)
    {
        var file = FileById(row.Id);
        var menu = new List<OdsMenuItem>();

        if (CanDownload)
        {
            menu.Add(new OdsMenuItem
            {
                Icon = "download",
                Label = "Download",
                OnClick = EventCallback.Factory.Create(this, () => DownloadAsync(file)),
            });
        }

        menu.Add(OdsMenuItem.CopyId(EventCallback.Factory.Create(this, () => Clipboard.CopyAsync(file.Id.ToString(), OdsCopied.Id("File")))));

        return menu;
    }

    private async Task DownloadAsync(ExistingFileMetadata file)
    {
        var result = await Contracts.DownloadFileAsync(ContractId, file.Id);
        if (result.OrToast(Snackbar, "Download failed") is not { } content)
        {
            return;
        }

        await JsRuntime.SaveFileAsync(content, file.FileName, file.ContentType);
    }

    /// <summary>
    /// Detaching stays live on an archived contract: archiving hides a contract from the
    /// default list, it does not lock it, and the closing invoice or handover note is exactly what
    /// gets attached after an agreement ends. Permission is the only gate.
    /// </summary>
    private EventCallback<OdsFilesRow> DeleteAction =>
        CanDelete ? EventCallback.Factory.Create<OdsFilesRow>(this, row => ConfirmDetachAsync(FileById(row.Id))) : default;

    private async Task ConfirmDetachAsync(ExistingFileMetadata file)
    {
        var confirmed = await _confirm.AskAsync("Detach document", $"Detach '{file.FileName}'? The file itself is kept in your files.", "Detach", "link_off");

        if (!confirmed)
        {
            return;
        }

        if ((await Contracts.DetachFileAsync(ContractId, file.Id)).Toast(Snackbar, "Detach failed", "Document detached."))
        {
            await OnChanged.InvokeAsync();
        }
    }
}
