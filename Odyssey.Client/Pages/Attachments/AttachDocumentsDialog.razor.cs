using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Authorization;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Attachments;

/// <summary>Where a file handed to <see cref="AttachDocumentsDialog.Attach"/> came from.</summary>
public enum AttachDocumentSource
{
    Upload,
    Library,
}

/// <summary>One file the dialog hands to its host — the DS <c>onSubmit</c> item. Its details are already stored with it.</summary>
public sealed record AttachDocumentItem(AttachDocumentSource Source, Guid FileId, string Name);

public partial class AttachDocumentsDialog
{
    internal const string UploadTab = "upload";
    internal const string LibraryTab = "library";

    /// <summary>A library row's attachability — disabled rows say why in text, never colour alone.</summary>
    internal enum LibraryState
    {
        Available,
        AlreadyAttached,
        TypeNotAllowed,
    }

    private static readonly IReadOnlyList<string> DocumentExtensions = [".pdf", ".png", ".jpg", ".jpeg", ".webp"];

    [Inject] private IFilesApiClient FilesApi { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;
    [Inject] private IUploadLimitsCache UploadLimits { get; set; } = default!;
    [Inject] private IFileDetailsEditor Editor { get; set; } = default!;
    [Inject] private IJSRuntime Js { get; set; } = default!;
    [Inject] private AuthenticationStateProvider AuthenticationState { get; set; } = default!;

    [Parameter] public bool Open { get; set; }
    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    /// <summary>What the documents are kept with — the one line of copy that differs per surface.</summary>
    [Parameter, EditorRequired] public string Subtitle { get; set; } = string.Empty;

    /// <summary>The surface's first guess of an upload's document type, from its name. Unset → <c>Other</c>.</summary>
    [Parameter] public Func<string, string>? GuessKind { get; set; }

    /// <summary>FileMetadata ids already linked to the record — shown disabled as "Already attached".</summary>
    [Parameter] public IReadOnlyCollection<Guid> AttachedIds { get; set; } = [];

    /// <summary>
    /// Reads the linked ids when the host does not hold them (an account row, whose files load with its
    /// expanded section). Unioned with <see cref="AttachedIds"/>; a failed read leaves the rows enabled
    /// and the server's own duplicate check answers.
    /// </summary>
    [Parameter] public Func<Task<IReadOnlyCollection<Guid>>>? LoadAttachedIds { get; set; }

    /// <summary>
    /// Applies the server's document allow-list (<see cref="DocumentContentTypes"/>) to both tabs — the
    /// contract and property attach endpoints refuse anything else with a 400.
    /// </summary>
    [Parameter] public bool RestrictToDocumentTypes { get; set; }

    /// <summary>The extensions the upload tab accepts. Ignored under <see cref="RestrictToDocumentTypes"/>.</summary>
    [Parameter] public IReadOnlyList<string>? UploadExtensions { get; set; }

    /// <summary>
    /// A surface's own, tighter per-file cap in megabytes. The effective cap is the smaller of it and
    /// the instance-wide one — a surface may tighten, never loosen.
    /// </summary>
    [Parameter] public int? SurfaceMaxMegabytes { get; set; }

    /// <summary>Links one file to the record; returns whether it succeeded. The host reports its own failure.</summary>
    [Parameter, EditorRequired] public Func<AttachDocumentItem, Task<bool>> Attach { get; set; } = default!;

    /// <summary>Raised with the items that linked, after at least one did, so the host re-reads its documents.</summary>
    [Parameter] public EventCallback<IReadOnlyList<AttachDocumentItem>> OnAttached { get; set; }

    /// <summary>Announces the attach in a snackbar. Off for a host that only stages the ids until its own save.</summary>
    [Parameter] public bool Announce { get; set; } = true;

    /// <summary>
    /// Which folder on the file store an upload goes to (issue #449): <c>Journal</c> from journal entries and tasks,
    /// <c>Finance</c> from every finance surface. Chosen by the host, never by the user, and placement only.
    /// </summary>
    [Parameter, EditorRequired] public FileUploadArea Area { get; set; }

    private string _tab = UploadTab;
    private List<OdsUploadFile> _uploads = [];
    private string? _error;
    private bool _busy;

    // The dialog's one announcement for a failure or warning while it is open (issue #449 §6): a role="alert" line,
    // re-keyed per batch so an identical second message is announced again. No failure or warning toast is raised
    // while the dialog is open — a toast sits outside the modal, is read twice and has a close control a keyboard user
    // cannot reach.
    private string? _notice;
    private int _noticeKey;
    private readonly string _noticeId = $"adm-notice-{Guid.NewGuid():N}";

    private void Notice(string? text)
    {
        _notice = text;
        if (text is not null)
        {
            _noticeKey++;
        }
    }

    private readonly Dictionary<Guid, FileListItem> _picked = [];
    private readonly HashSet<string> _metaOpen = [];

    // The detail fields in error, by upload row Uid.
    private Dictionary<string, Dictionary<OdsFileField, string>> _problems = [];
    private string? _focusId;
    private OdsFailedContact? _seenFailure;
    private bool _disposed;

    private static string FieldId(OdsUploadFile file, OdsFileField field) => $"adm-{file.Uid}-{field}";

    private List<FileListItem> _library = [];
    private bool _libraryLoaded;
    private bool _libraryLoading;
    private bool _libraryFailed;

    private HashSet<Guid> _loadedAttachedIds = [];

    // Upload rows already stored, by row Uid. A retry after a partial failure links these again rather
    // than storing a second copy of the bytes.
    private readonly Dictionary<string, Guid> _stored = [];

    // The name each stored row carries on the server, so a rename edited between tries is applied on
    // the retry rather than lost with the first store.
    private readonly Dictionary<string, string> _storedNames = [];

    // The details each stored row was sent with, so a change made between tries is saved on the retry.
    private readonly Dictionary<string, FileDetails> _storedDetails = [];

    private string _announce = string.Empty;

    private bool _canUpload;
    private bool _canBrowse;

    // Seeded with the shipped fallback so a render that beats the fetch still validates sanely.
    private UploadLimitsDto _uploadLimits = UploadLimitsCache.Fallback;

    private string Title => _canUpload ? "Attach documents" : "Choose from Files";

    private IReadOnlyList<string> Extensions =>
        RestrictToDocumentTypes ? DocumentExtensions : UploadExtensions ?? DocumentExtensions;

    private string AcceptAttribute => string.Join(',', Extensions);

    private string UploadHint =>
        $"{(RestrictToDocumentTypes ? DocumentContentTypes.Label : ExtensionLabel)} · up to {_uploadLimits.MaxUploadMegabytes} MB each · multiple at once";

    private string ExtensionLabel =>
        string.Join(", ", Extensions.Where(e => e != ".jpeg").Select(e => e.TrimStart('.').ToUpperInvariant()));

    // The panel adds "No files match …" for a search; this is the unsearched sentence.
    private string EmptyLibraryText => _canUpload ? "Files is empty — upload a document instead." : "Files is empty.";

    private string SubmitText => _tab == UploadTab
        ? (_uploads.Count > 1 ? $"Upload and attach {_uploads.Count}" : "Upload and attach")
        : (_picked.Count > 1 ? $"Attach {_picked.Count} documents" : "Attach document");

    private IReadOnlyList<DocumentSourceFile> LibraryRows =>
        [.. _library.Select(f => new DocumentSourceFile(f.Id, f.FileName, f.ContentType, f.SizeBytes, f.UploadedAtUtc, f))];

    private IReadOnlySet<Guid> PickedIds => _picked.Keys.ToHashSet();

    private DocumentSourceState PanelStateOf(DocumentSourceFile file) => StateOf(file.Id, file.ContentType) switch
    {
        LibraryState.AlreadyAttached => DocumentSourceState.AlreadyAttached,
        LibraryState.TypeNotAllowed => DocumentSourceState.TypeNotAllowed,
        _ => DocumentSourceState.Available,
    };

    protected override void OnParametersSet()
    {
        // EditorRequired is a compile error under TreatWarningsAsErrors; this catches a value cast from 0.
        if (!Enum.IsDefined(Area))
        {
            throw new InvalidOperationException("AttachDocumentsDialog needs an Area: Finance or Journal.");
        }
    }

    protected override async Task OnInitializedAsync()
    {
        var user = await AuthenticationState.GetUserAsync();
        _canUpload = user.HasPermission(PermissionClaims.FilesCreate);
        _canBrowse = user.HasPermission(PermissionClaims.FilesRead);
        if (!_canUpload)
        {
            _tab = LibraryTab;
        }

        _uploadLimits = await UploadLimits.GetAsync();
        if (SurfaceMaxMegabytes is { } surface)
        {
            _uploadLimits = _uploadLimits.TightenTo(surface);
        }

        // Uploads pick an issuer and stored files name theirs, on every surface.
        Editor.Changed += OnEditorChanged;
        await Editor.LoadContactsAsync();

        if (LoadAttachedIds is not null)
        {
            try
            {
                _loadedAttachedIds = [.. await LoadAttachedIds()];
            }
            catch (Exception)
            {
                // A failed read leaves the rows enabled; the server's own duplicate check answers.
            }
        }

        if (_tab == LibraryTab)
        {
            await LoadLibraryAsync();
        }
    }

    private string GuessKindOrDefault(string fileName) => GuessKind?.Invoke(fileName) ?? nameof(FileType.Other);

    private async Task OnTabChanged(string tab)
    {
        _tab = tab == LibraryTab ? LibraryTab : UploadTab;
        _error = null;
        Notice(null);
        if (_tab == LibraryTab && !_libraryLoaded)
        {
            await LoadLibraryAsync();
        }
    }

    /// <summary>Reads the Files store once. Public as a render-test seam, like the sections' LoadAsync.</summary>
    public async Task LoadLibraryAsync()
    {
        if (!_canBrowse)
        {
            return;
        }

        _libraryLoading = true;
        _libraryFailed = false;
        var result = await FilesApi.ListAllAsync();
        _libraryFailed = !result.IsSuccess;
        _library = [.. result.ValueOr([]).OrderByDescending(f => f.UploadedAtUtc)];
        _libraryLoaded = result.IsSuccess;
        _libraryLoading = false;
        StateHasChanged();
    }

    internal LibraryState StateOf(FileListItem file) => StateOf(file.Id, file.ContentType);

    private LibraryState StateOf(Guid id, string? contentType) =>
        AttachedIds.Contains(id) || _loadedAttachedIds.Contains(id) ? LibraryState.AlreadyAttached
        : RestrictToDocumentTypes && !DocumentContentTypes.IsAllowed(contentType) ? LibraryState.TypeNotAllowed
        : LibraryState.Available;

    internal static string ContentTypeIcon(string? contentType) => DocumentSourcePanel.ContentTypeIcon(contentType);

    internal static string ContentTypeShort(string? contentType) => DocumentSourcePanel.ContentTypeShort(contentType);

    private void TogglePick(DocumentSourceFile row)
    {
        if (_library.FirstOrDefault(f => f.Id == row.Id) is { } file)
        {
            TogglePick(file);
        }
    }

    private void TogglePick(FileListItem file)
    {
        if (StateOf(file) != LibraryState.Available)
        {
            return;
        }

        if (!_picked.Remove(file.Id))
        {
            _picked[file.Id] = file;
        }

        _error = null;
    }

    // Controlled list — filter out anything outside the allow-list or over the cap before it lands.
    private void OnUploadsChanged(IReadOnlyList<OdsUploadFile> files)
    {
        var kept = new List<OdsUploadFile>();
        var rejected = new List<string>();
        foreach (var f in files)
        {
            var ext = Path.GetExtension(f.Name).ToLowerInvariant();
            if (f.Source is not null && !Extensions.Contains(ext))
            {
                rejected.Add(RestrictToDocumentTypes
                    ? $"“{UploadFailureText.Clean(f.Name)}” can’t be attached. Only {DocumentContentTypes.Label} files are accepted."
                    : $"“{UploadFailureText.Clean(f.Name)}” can’t be attached. Allowed: {ExtensionLabel}.");
                continue;
            }
            if (f.SizeBytes > _uploadLimits.MaxUploadBytes)
            {
                rejected.Add($"“{UploadFailureText.Clean(f.Name)}” exceeds the {_uploadLimits.MaxUploadMegabytes} MB limit.");
                continue;
            }
            kept.Add(f);
        }

        _uploads = kept;
        if (_error is not null && _uploads.Count > 0)
        {
            _error = null;
        }

        // Every rejection of one pick in one alert (WCAG 3.3.1); a pick or removal with none clears a stale one.
        Notice(rejected.Count > 0 ? UploadFailureText.Several(rejected, itemised: true, "can’t be added") : null);
    }

    private void ToggleMeta(OdsUploadFile file)
    {
        if (!_metaOpen.Remove(file.Uid))
        {
            _metaOpen.Add(file.Uid);
        }
    }

    private Task Patch(OdsUploadFileExtraContext ctx, OdsFileField field, Action<OdsUploadFile> set)
    {
        set(ctx.File);
        _problems.GetValueOrDefault(ctx.File.Uid)?.Remove(field);
        return ctx.Changed.InvokeAsync();
    }

    // A contact whose create failed leaves the rows that named it, and the alert line says so.
    private void OnEditorChanged() => InvokeAsync(() =>
    {
        if (_disposed)
        {
            return;
        }

        if (Editor.FailedContact is { } failed && !ReferenceEquals(failed, _seenFailure))
        {
            _seenFailure = failed;
            foreach (var f in _uploads.Where(f => f.IssuedBy == failed.TempId))
            {
                f.IssuedBy = null;
            }

            Notice(failed.Message);
        }

        StateHasChanged();
    });

    // Each upload's details by row Uid, or null when an issuer's create failed: then nothing is stored.
    private async Task<Dictionary<string, FileDetails>?> DetailsOfAsync(IReadOnlyList<OdsUploadFile> uploads)
    {
        var issuers = uploads.Where(f => !string.IsNullOrEmpty(f.IssuedBy)).ToDictionary(f => f.Uid, f => f.IssuedBy);
        var details = new Dictionary<string, FileDetails>();
        foreach (var f in uploads)
        {
            var issuer = await Editor.ResolveIssuerAsync(issuers.GetValueOrDefault(f.Uid));
            if (issuer is null && issuers.ContainsKey(f.Uid))
            {
                return null;
            }

            details[f.Uid] = new FileDetails
            {
                FileType = Enum.TryParse<FileType>(f.Kind, out var type) ? type : FileType.Other,
                ValidFrom = f.ValidFrom,
                ValidTo = f.ValidTo,
                IssuedAt = f.IssuedAt,
                IssuedBy = Guid.TryParse(issuer, out var id) ? id : null,
            };
        }

        return details;
    }

    // False when a date is wrong: its message is on the field, which takes focus.
    private bool DatesAreValid()
    {
        _problems = [];
        foreach (var f in _uploads)
        {
            var errors = OdsFileDateRules.Check(f.ValidFrom, f.ValidTo, f.IssuedAt);
            if (errors.Count == 0)
            {
                continue;
            }

            _problems[f.Uid] = errors;
            _metaOpen.Add(f.Uid);
            _focusId ??= FieldId(f, errors.Keys.Min());
        }

        return _problems.Count == 0;
    }

    private async Task SubmitAsync()
    {
        if (_busy)
        {
            return;
        }

        _error = null;
        if ((_tab == UploadTab ? _uploads.Count : _picked.Count) == 0)
        {
            _error = _tab == UploadTab ? "Add at least one document to upload." : "Pick at least one file to attach.";
            return;
        }
        if (_tab == UploadTab && _uploads.Any(f => string.IsNullOrWhiteSpace(f.Name)))
        {
            _error = "Every document needs a name.";
            return;
        }
        if (_tab == UploadTab && !DatesAreValid())
        {
            return;
        }

        _busy = true;
        Notice(null);
        var attached = new List<AttachDocumentItem>();
        var failedUploads = new List<OdsUploadFile>();
        var perFile = new List<string>();
        var warnings = new List<string>();
        string? stoppedText = null;
        try
        {
            if (_tab == UploadTab)
            {
                var queue = _uploads.Where(f => f.Source is not null).ToList();
                if (await DetailsOfAsync(queue) is not { } details)
                {
                    return;
                }

                for (var i = 0; i < queue.Count; i++)
                {
                    var file = queue[i];
                    Guid id;
                    if (_stored.TryGetValue(file.Uid, out var stored))
                    {
                        id = stored;
                    }
                    else
                    {
                        var upload = await StoreAsync(file, details[file.Uid]);
                        if (!upload.IsSuccess)
                        {
                            // 507 / 503 / 429 stop the batch (issue #449 §3.2): the cause applies to every later file, so
                            // the failed file and every untried one stay in the list for a retry. Anything else is this
                            // file's own failure and the batch goes on.
                            var stop = UploadFailureText.StopOf(upload.Status);
                            if (stop != UploadStop.None)
                            {
                                failedUploads.AddRange(queue.Skip(i));
                                stoppedText = UploadFailureText.Stopped(stop, queue.Count - i, upload.RetryAfter);
                                break;
                            }

                            perFile.Add(UploadFailureText.PerFile(upload.Status, upload.Problem, file.Name, _uploadLimits.MaxUploadMegabytes));
                            failedUploads.Add(file);
                            continue;
                        }

                        id = upload.Value!.Id;
                        _storedNames[file.Uid] = file.Source!.Name;
                        _storedDetails[file.Uid] = details[file.Uid];
                    }

                    _stored[file.Uid] = id;
                    if (await ApplyEditsAsync(id, file, details[file.Uid]) is { } warning)
                    {
                        warnings.Add(warning);
                    }

                    var item = new AttachDocumentItem(AttachDocumentSource.Upload, id, file.Name.Trim());
                    if (await Attach(item))
                    {
                        attached.Add(item);
                    }
                    else
                    {
                        failedUploads.Add(file);
                    }
                }
            }
            else
            {
                foreach (var (fileId, file) in _picked.ToList())
                {
                    var item = new AttachDocumentItem(AttachDocumentSource.Library, fileId, file.FileName);
                    if (await Attach(item))
                    {
                        attached.Add(item);
                        _picked.Remove(fileId);
                    }
                }
            }

            // One alert for the whole batch, so nothing in it overwrites another part: why it stopped, the files'
            // own failures, then any warnings about edits.
            var parts = new List<string>();
            if (stoppedText is not null)
            {
                parts.Add(stoppedText);
            }

            if (perFile.Count > 0)
            {
                parts.Add(UploadFailureText.Several(perFile, itemised: true));
            }

            parts.AddRange(warnings);
            Notice(parts.Count > 0 ? string.Join(' ', parts) : null);

            if (attached.Count > 0)
            {
                if (Announce)
                {
                    Snackbar.Add(attached.Count == 1 ? "Document attached." : $"{attached.Count} documents attached.", Severity.Success);
                }

                await OnAttached.InvokeAsync(attached);
            }

            var failed = _tab == UploadTab ? failedUploads.Count : _picked.Count;
            if (failed == 0 && _notice is null)
            {
                await OpenChanged.InvokeAsync(false);
                return;
            }

            // Everything attached but an edit failed: the warning belongs on the alert line (issue #449 §6), so the
            // dialog stays open to show it, with nothing left to retry. Cancel closes it.
            if (failed == 0)
            {
                if (_tab == UploadTab)
                {
                    _uploads = failedUploads;
                }

                return;
            }

            // Partly failed: what linked is reported to the host; only the failures stay, for a retry
            // that neither re-stores nor re-links what already worked.
            if (_tab == UploadTab)
            {
                _uploads = failedUploads;
            }
            // An upload failure is already on the alert line; only an attach failure needs the generic one.
            if (_notice is null)
            {
                // The error line is role="alert", which announces it; a second copy in the live region would
                // read it twice.
                _error = failed == 1
                    ? "One document wasn’t attached. Try again, or remove it."
                    : $"{failed} documents weren’t attached. Try again, or remove them.";
            }
        }
        finally
        {
            _busy = false;
        }
    }

    // Stores one upload with its details, under its picked file name, in the host's area. The caller words a failure.
    private Task<ApiResult<FileUploadResponse>> StoreAsync(OdsUploadFile file, FileDetails details) =>
        FilesApi.UploadAsync(file.Source!.ToApiUpload(_uploadLimits.MaxUploadBytes), Area, details: details);

    // Applies what the server doesn't hold yet: an in-dropzone rename, and on a retry any details changed since the
    // file was stored. A failure keeps what is stored, says so, and does not block the attach.
    private async Task<string?> ApplyEditsAsync(Guid id, OdsUploadFile file, FileDetails details)
    {
        var wanted = file.Name.Trim();
        var current = _storedNames.GetValueOrDefault(file.Uid, file.Source!.Name);
        var renamed = !string.IsNullOrEmpty(wanted) && wanted != current;
        var retyped = details != _storedDetails.GetValueOrDefault(file.Uid);
        if (!renamed && !retyped)
        {
            return null;
        }

        var update = await FilesApi.UpdateMetadataAsync(id, null, renamed ? wanted : current, retyped ? details : null);
        if (update.IsSuccess)
        {
            _storedNames[file.Uid] = renamed ? wanted : current;
            _storedDetails[file.Uid] = details;
            return null;
        }

        file.Name = current;
        var failure = (renamed, retyped) switch
        {
            (true, true) => $"couldn’t be renamed to “{UploadFailureText.Clean(wanted)}”, and its new details weren’t saved",
            (true, false) => $"couldn’t be renamed to “{UploadFailureText.Clean(wanted)}”",
            _ => "its new details couldn’t be saved",
        };
        return $"“{UploadFailureText.Clean(current)}” was uploaded but {failure}: {UploadFailureText.Clean(update.Error)}";
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusId is not { } id)
        {
            return;
        }

        _focusId = null;
        try
        {
            await Js.InvokeVoidAsync("odsFocusById", id);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // JS unavailable (teardown): the error is on the field either way.
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Editor.Changed -= OnEditorChanged;
    }

    private Task CloseAsync() => OpenChanged.InvokeAsync(false);
}
