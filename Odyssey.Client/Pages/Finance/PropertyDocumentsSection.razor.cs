using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using MudBlazor;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Client.Pages.Attachments;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

public partial class PropertyDocumentsSection
{
    private OdsConfirm _confirm = default!;

    [Inject] private IPropertiesApiClient Properties { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;
    [Inject] private IClipboardService Clipboard { get; set; } = default!;
    [Inject] private IJSRuntime JsRuntime { get; set; } = default!;
    [Inject] private IFileDetailsEditor Editor { get; set; } = default!;
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    [Parameter, EditorRequired] public ExistingProperty Property { get; set; } = default!;

    /// <summary>Detach (<c>properties.update</c>).</summary>
    [Parameter] public bool CanUpdate { get; set; }

    /// <summary>
    /// Attach (<c>properties.update</c> AND <c>files.read</c>, §7.2) — the section's own empty-state copy
    /// and the attach dialog both key on it.
    /// </summary>
    [Parameter] public bool CanAttach { get; set; }

    /// <summary>
    /// A fresh token opens the attach dialog — how the row menu's "Attach documents" reaches a section
    /// it does not own, the <see cref="PropertyEstimatesSection.NewEstimateRequestToken"/> shape.
    /// </summary>
    [Parameter] public Guid? AttachRequestToken { get; set; }

    /// <summary>Raised with the document count after every (re)load.</summary>
    [Parameter] public EventCallback<int> OnCountChanged { get; set; }

    private Guid? _handledAttachToken;

    private List<ExistingPropertyFile> _files = [];
    private bool _isLoading = true;
    private bool _loadFailed;

    private string HeadingId => $"prop-documents-{Property.PropertyId:N}";

    private Guid _attachKey = Guid.Empty;
    private bool _attachOpen;

    // The attach dialog decides its own "Upload new" tab from files.create.
    private string AttachSubtitle =>
        $"Keep {(Property.Type == PropertyType.Vehicle
            ? "the registration, an inspection, the insurance certificate or a warranty"
            : "the deed, the purchase agreement, a valuation or a warranty")} with {Property.Name}. Files stay in Files; attaching links them here.";

    private async Task<bool> AttachAsync(AttachDocumentItem item)
    {
        return (await Properties.AttachFileAsync(Property.PropertyId, AttachDocumentRequests.Property(item)))
            .Toast(Snackbar, $"Couldn’t attach “{item.Name}”");
    }

    private string SectionMeta => _isLoading && _files.Count == 0 ? "" : $"{_files.Count} file{(_files.Count == 1 ? "" : "s")}";

    private string EmptyText => !CanAttach
        ? "No documents are attached to this property."
        : Property.Type == PropertyType.Vehicle
            ? "No documents yet — attach the registration, an inspection, the insurance certificate or a warranty."
            : "No documents yet — attach the deed, the purchase agreement, a valuation or a warranty.";

    protected override async Task OnInitializedAsync()
    {
        if (!Interactivity.IsInteractive)
        {
            return;
        }

        await LoadAsync();
    }

    protected override void OnParametersSet()
    {
        if (AttachRequestToken is not { } token || token == Guid.Empty || token == _handledAttachToken)
        {
            return;
        }

        _handledAttachToken = token;
        if (CanAttach)
        {
            OpenAttach();
        }
    }

    /// <summary>
    /// Re-reads the documents. Public because <c>OnInitializedAsync</c> early-returns outside the
    /// browser, so a render test has no other way in — the seam the estimates section exposes too.
    /// </summary>
    public async Task LoadAsync()
    {
        _isLoading = true;
        var result = await Properties.ListFilesAsync(Property.PropertyId);
        _loadFailed = !result.IsSuccess;
        if (result.IsSuccess)
        {
            _files = result.ValueOr([]);
        }

        _isLoading = false;
        if (!_loadFailed)
        {
            await OnCountChanged.InvokeAsync(_files.Count);
        }

        StateHasChanged();
    }

    private void OpenAttach()
    {
        _attachKey = Guid.NewGuid();
        _attachOpen = true;
    }

    private IEnumerable<OdsFilesRow> FileRows => _files.Select(f => f.FileMetadata.ToFilesRow());

    private ExistingPropertyFile FileById(string id) => _files.First(f => f.FileMetadata.Id.ToString() == id);

    private IReadOnlyList<OdsMenuItem> BuildMenu(OdsFilesRow row)
    {
        var file = FileById(row.Id);
        return
        [
            new OdsMenuItem
            {
                Icon = "download",
                Label = "Download",
                OnClick = EventCallback.Factory.Create(this, () => DownloadAsync(file)),
            },
            OdsMenuItem.CopyId(EventCallback.Factory.Create(this, () => Clipboard.CopyAsync(file.FileMetadata.Id.ToString(), OdsCopied.Id("File")))),
        ];
    }

    private async Task DownloadAsync(ExistingPropertyFile file)
    {
        var result = await Properties.DownloadFileAsync(Property.PropertyId, file.FileMetadata.Id);
        if (result.OrToast(Snackbar, "Download failed") is not { } content)
        {
            return;
        }

        await JsRuntime.SaveFileAsync(content, file.FileMetadata.FileName, file.FileMetadata.ContentType);
    }

    private EventCallback<OdsFilesRow> DetachAction =>
        CanUpdate ? EventCallback.Factory.Create<OdsFilesRow>(this, row => ConfirmDetachAsync(FileById(row.Id))) : default;

    private async Task ConfirmDetachAsync(ExistingPropertyFile file)
    {
        var confirmed = await _confirm.AskAsync("Detach document", $"Detach '{file.FileMetadata.FileName}' from {Property.Name}? The file itself is kept in Files.", "Detach", "link_off");
        if (!confirmed)
        {
            return;
        }

        if ((await Properties.DetachFileAsync(Property.PropertyId, file.FileMetadata.Id)).Toast(Snackbar, "Detach failed", "Document detached."))
        {
            await LoadAsync();
        }
    }
}
