using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Journal;

public partial class JournalFileRows : IDisposable
{
    [Inject] private IFilesApiClient Files { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;
    [Inject] private IClipboardService Clipboard { get; set; } = default!;
    [Inject] private IJSRuntime JsRuntime { get; set; } = default!;
    [Inject] private IFileDetailsEditor Editor { get; set; } = default!;

    /// <summary>Hydrated metadata for the entry's attachment files (dangling / no-access ids omitted by the host).</summary>
    [Parameter] public IReadOnlyList<FileMetadataResponse> Attachments { get; set; } = [];

    [Parameter] public bool CanDownload { get; set; }

    /// <summary>Raised with the file id when the caller detaches a file from the entry. Unset = no Remove item.</summary>
    [Parameter] public EventCallback<Guid>? OnRemove { get; set; }

    /// <summary>
    /// The host's polite announcer. Set it where the rows sit inside another dialog: a save is then announced there, with
    /// no toast, which would land outside the modal.
    /// </summary>
    [Parameter] public EventCallback<string> OnAnnounce { get; set; }

    /// <summary>
    /// Raised with the id of a file that turned out to be deleted when its Edit dialog closes. The host drops the row and
    /// returns focus, as it does for a removal.
    /// </summary>
    [Parameter] public EventCallback<Guid> OnFileGone { get; set; }

    /// <summary>Where focus goes when the edited row's menu is gone; the control that opened or fills the list.</summary>
    [Parameter] public string? ReturnFocusFallbackId { get; set; }

    /// <summary>The list's DOM id — the card's disclosure button points at it with aria-controls.</summary>
    [Parameter] public string? Id { get; set; }

    /// <summary>One file per line — for a form column rather than a card (the entry dialog).</summary>
    [Parameter] public bool SingleColumn { get; set; }

    /// <summary>The Remove item's label — "Remove from entry" or "Remove from task" (DS JournalFileRow removeLabel).</summary>
    [Parameter] public string RemoveLabel { get; set; } = "Remove from entry";

    /// <summary>
    /// The DOM id of one row's ⋯ wrapper. Static so the host can name a row's menu as a focus target
    /// without this component having to hand its ids out — a removal destroys the menu that had focus,
    /// and the host is what is still mounted afterwards to put focus back (WCAG 2.4.3).
    /// </summary>
    public static string MenuId(string? listId, Guid fileId) => $"{listId ?? "jec-files"}-menu-{fileId}";

    private FileMetadataResponse? _edited;
    private Guid _editKey;
    private bool _editOpen;
    private bool _disposed;

    protected override async Task OnInitializedAsync()
    {
        Editor.Changed += Refresh;
        Editor.FileUpdated += ApplyUpdate;
        await Editor.InitializeAsync();
    }

    protected override async Task OnParametersSetAsync()
    {
        Editor.ToastOnSave = !OnAnnounce.HasDelegate;
        // Contacts are read only when there is an issuer to name.
        if (Editor.ContactsState == OdsContactsState.Pending && Attachments.Any(f => f.IssuedBy is not null))
        {
            await Editor.LoadContactsAsync();
        }
    }

    private void ApplyUpdate(FileMetadataResponse updated)
    {
        Attachments.Apply(updated);
        Refresh();
    }

    private void Refresh() => InvokeAsync(() =>
    {
        if (!_disposed)
        {
            StateHasChanged();
        }
    });

    private void OpenEdit(FileMetadataResponse f)
    {
        _edited = f;
        _editKey = Guid.NewGuid();
        _editOpen = true;
    }

    private Task SavedAsync(FileMetadataResponse _) => OnAnnounce.InvokeAsync(FileDetailsEditor.SavedText);

    public void Dispose()
    {
        _disposed = true;
        Editor.Changed -= Refresh;
        Editor.FileUpdated -= ApplyUpdate;
    }

    /// <summary>
    /// What a row shows for a field its source could not supply (issue #522 v4 "Defensive mapping"): a calendar link's
    /// name, size or upload time is null without <c>files.read</c>, and a row drawn anyway must not throw.
    /// </summary>
    public const string Unknown = "Unknown";

    /// <summary>The size a mapped row carries when its source had none; shown as <see cref="Unknown"/>.</summary>
    public const long UnknownSize = -1;

    private const long Kilobyte = 1024;
    private const long Megabyte = 1024 * 1024;

    // Matches OdsFilesTable's default so a size reads the same on both surfaces.
    private static string FormatSize(long bytes)
    {
        if (bytes < 0)
        {
            return Unknown;
        }

        if (bytes < Kilobyte)
        {
            return $"{bytes} B";
        }

        return bytes < Megabyte
            ? $"{bytes / (double)Kilobyte:0.#} KB"
            : $"{bytes / (double)Megabyte:0.#} MB";
    }

    private IReadOnlyList<OdsMenuItem> BuildMenu(FileMetadataResponse f)
    {
        var menu = new List<OdsMenuItem>();
        if (Editor.CanEdit)
        {
            menu.Add(new OdsMenuItem { Icon = "edit", Label = "Edit", OnClick = EventCallback.Factory.Create(this, () => OpenEdit(f)) });
        }

        if (CanDownload)
        {
            menu.Add(new OdsMenuItem
            {
                Icon = "download",
                Label = "Download",
                OnClick = EventCallback.Factory.Create(this, () => DownloadAsync(f)),
            });
        }

        menu.Add(OdsMenuItem.CopyId(EventCallback.Factory.Create(this, () => Clipboard.CopyAsync(f.Id.ToString(), OdsCopied.Id("File")))));

        if (OnRemove is { } remove)
        {
            menu.Add(new OdsMenuItem { Divider = true });
            menu.Add(new OdsMenuItem
            {
                Icon = "link_off",
                Label = RemoveLabel,
                Danger = true,
                OnClick = EventCallback.Factory.Create(this, () => remove.InvokeAsync(f.Id)),
            });
        }

        return menu;
    }

    private async Task DownloadAsync(FileMetadataResponse f)
    {
        var content = await Files.GetContentAsync(f.Id);
        if (content is null)
        {
            Snackbar.Add("Download failed.", Severity.Error);
            return;
        }

        await JsRuntime.SaveFileAsync(content, f.FileName, f.ContentType);
    }
}
