using Odyssey.Dtos.Finance;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Authorization;
using Odyssey.Client.Pages.Attachments;
using Odyssey.Client.Pages.Photos;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Books;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Library;

public partial class BookRecord : IAsyncDisposable
{
    /// <summary>The problem code a stale <c>version</c> answers with (issue #527 §5).</summary>
    public const string VersionConflictCode = "book-version-conflict";

    [Inject] private IFileDetailsEditor Editor { get; set; } = default!;
    [Inject] private IBooksApiClient Books { get; set; } = default!;
    [Inject] private IFilesApiClient FilesApi { get; set; } = default!;
    [Inject] private AuthenticationStateProvider Auth { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;
    [Inject] private IClipboardService Clipboard { get; set; } = default!;
    [Inject] private IJSRuntime JsRuntime { get; set; } = default!;
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    [Parameter, EditorRequired] public Guid BookId { get; set; }

    /// <summary><c>books.update</c> — the contributor, image and file menus.</summary>
    [Parameter] public bool CanUpdate { get; set; }

    [Parameter] public bool CanReadContacts { get; set; }

    [Parameter] public bool CanReadPhotos { get; set; }

    [Parameter] public bool CanReadFiles { get; set; }

    /// <summary>The saved book no longer matches the page's filters; it stays until the list reloads.</summary>
    [Parameter] public bool OffFilter { get; set; }

    /// <summary>A fresh token opens New contributor — how the record ⋯ menu reaches a section it does not own.</summary>
    [Parameter] public Guid? ContributorRequestToken { get; set; }

    /// <summary>A fresh token opens Add images.</summary>
    [Parameter] public Guid? PhotosRequestToken { get; set; }

    /// <summary>A fresh token opens Attach files.</summary>
    [Parameter] public Guid? FilesRequestToken { get; set; }

    /// <summary>Raised with the book after every (re)read, so the list row can follow it.</summary>
    [Parameter] public EventCallback<ExistingBook> OnLoaded { get; set; }

    /// <summary>The page's one live region (two would race each other).</summary>
    [Parameter] public EventCallback<string> OnAnnounce { get; set; }

    private ExistingBook? _book;
    private bool _loadFailed;

    private Guid? _handledContributorToken;
    private Guid? _handledPhotosToken;
    private Guid? _handledFilesToken;

    private Guid _contributorKey = Guid.Empty;
    private bool _contributorOpen;
    private int? _contributorIndex;

    private Guid _photosKey = Guid.Empty;
    private bool _photosOpen;

    private Guid _filesKey = Guid.Empty;
    private bool _filesOpen;
    private readonly List<Guid> _collectedFiles = [];

    private IReadOnlyList<PhotoSummary> _photoSummaries = [];
    private int? _photoIndex;

    /// <summary>The book being shown; a render test sets it through <see cref="UseBook"/>.</summary>
    internal ExistingBook? Book => _book;

    protected override async Task OnInitializedAsync()
    {
        _canUpdatePhotos = (await Auth.GetUserAsync()).HasPermission(PermissionClaims.PhotosUpdate);
        if (!Interactivity.IsInteractive)
        {
            return;
        }

        await LoadAsync();
    }

    protected override void OnParametersSet()
    {
        if (_book is null)
        {
            return;
        }

        HandleRequests();
    }

    /// <summary>Test seam: show <paramref name="book"/> without a read, as the estimates section does.</summary>
    internal Task UseBook(ExistingBook book)
    {
        _book = book;
        _loadFailed = false;
        HandleRequests();
        return Task.CompletedTask;
    }

    /// <summary>Re-reads the book. Public because <c>OnInitializedAsync</c> early-returns outside the browser.</summary>
    public async Task LoadAsync()
    {
        var result = await Books.GetAsync(BookId);
        _loadFailed = !result.IsSuccess;
        if (result.IsSuccess && result.Value is { } book)
        {
            _book = book;
            await OnLoaded.InvokeAsync(book);
            HandleRequests();
        }

        StateHasChanged();
    }

    // A request that arrived while the book was still loading is honoured once it is in.
    private void HandleRequests()
    {
        if (Fresh(ContributorRequestToken, ref _handledContributorToken) && CanAddContributor)
        {
            OpenContributor(null);
        }

        if (Fresh(PhotosRequestToken, ref _handledPhotosToken) && CanUpdate && CanReadPhotos)
        {
            _photosKey = Guid.NewGuid();
            _photosOpen = true;
        }

        if (Fresh(FilesRequestToken, ref _handledFilesToken) && CanUpdate && CanReadFiles)
        {
            _collectedFiles.Clear();
            _filesKey = Guid.NewGuid();
            _filesOpen = true;
        }
    }

    private static bool Fresh(Guid? token, ref Guid? handled)
    {
        if (token is not { } t || t == Guid.Empty || t == handled)
        {
            return false;
        }

        handled = t;
        return true;
    }

    private bool CanAddContributor =>
        CanUpdate && CanReadContacts && _book is { } b && b.Contributors.Count < BookLimits.MaxContributors;

    // ── The PUT that every link change goes through ──────────────────────────────────────────

    /// <summary>
    /// The book as an <see cref="UpdateBook"/> that changes nothing: every scalar as stored, every array <c>null</c>
    /// (unchanged), the current version. A link change sets exactly one array on it.
    /// </summary>
    internal static UpdateBook Unchanged(ExistingBook b) => new()
    {
        Version = b.Version,
        Title = b.Title,
        Publisher = b.Publisher,
        Year = b.Year,
        Isbn = b.Isbn,
        Format = b.Format,
        Status = b.Status,
        Description = b.Description,
        Notes = b.Notes,
        MainAuthorContactId = b.MainAuthor.ContactId,
        Contributors = null,
        PhotoIds = null,
        CoverPhotoId = null,
        AttachmentFileIds = null,
        TagIds = null,
    };

    private async Task<bool> PutAsync(UpdateBook request, string failureLead, string said)
    {
        if (_book is not { } b)
        {
            return false;
        }

        var result = await Books.UpdateAsync(b.BookId, request);
        if (result.IsSuccess && result.Value is { } saved)
        {
            _book = saved;
            await OnLoaded.InvokeAsync(saved);
            await OnAnnounce.InvokeAsync(said);
            StateHasChanged();
            return true;
        }

        if (result.Problem?.Code == VersionConflictCode)
        {
            // Never an overwrite: the latest version is read back and the change is the user's to make again.
            Snackbar.Add("Someone else changed this book. It has been reloaded — make the change again.", Severity.Warning);
            await LoadAsync();
            return false;
        }

        result.OrToast(Snackbar, failureLead);
        return false;
    }

    // ── Contributors ─────────────────────────────────────────────────────────────────────────

    private List<ExistingBookContributor> OrderedContributors =>
        _book is null ? [] : [.. _book.Contributors.OrderBy(c => c.Position)];

    private static List<BookContributorRequest> Requests(IEnumerable<ExistingBookContributor> rows) =>
        [.. rows.Select(c => new BookContributorRequest { ContactId = c.Contact.ContactId, Role = c.Role })];

    private IReadOnlyList<OdsMenuItem>? ContributorMenu(int index)
    {
        if (!CanUpdate || !CanReadContacts || _book is null)
        {
            return null;
        }

        var rows = OrderedContributors;
        var row = rows[index];
        var name = row.Contact.Name ?? "contact";
        var items = new List<OdsMenuItem>
        {
            new() { Icon = "edit", Label = "Edit contributor", OnClick = EventCallback.Factory.Create(this, () => OpenContributor(index)) },
        };
        if (index > 0)
        {
            items.Add(new() { Icon = "arrow_upward", Label = "Move up", OnClick = EventCallback.Factory.Create(this, () => MoveContributorAsync(index, -1)) });
        }

        if (index < rows.Count - 1)
        {
            items.Add(new() { Icon = "arrow_downward", Label = "Move down", OnClick = EventCallback.Factory.Create(this, () => MoveContributorAsync(index, 1)) });
        }

        items.Add(new() { Icon = "content_copy", Label = "Copy name", OnClick = EventCallback.Factory.Create(this, () => Clipboard.CopyAsync(name, "Name copied")) });
        items.Add(new() { Divider = true });
        items.Add(new()
        {
            Icon = "person_remove",
            Label = "Remove contributor",
            AriaLabel = $"Remove contributor {name}",
            Danger = true,
            OnClick = EventCallback.Factory.Create(this, () => RemoveContributorAsync(index)),
        });
        return items;
    }

    private void OpenContributor(int? index)
    {
        _contributorIndex = index;
        _contributorKey = Guid.NewGuid();
        _contributorOpen = true;
    }

    /// <summary>The dialog's save: the whole ordered list with this row added (last) or replaced.</summary>
    private Task<bool> SaveContributorAsync(BookContributorRequest row)
    {
        var rows = Requests(OrderedContributors);
        var editing = _contributorIndex is { } i && i < rows.Count;
        if (editing)
        {
            rows[_contributorIndex!.Value] = row;
        }
        else
        {
            rows.Add(row);
        }

        return PutAsync(Unchanged(_book!) with { Contributors = rows },
            editing ? "Unable to save the contributor" : "Unable to add the contributor",
            editing ? "Contributor saved." : "Contributor added.");
    }

    private Task MoveContributorAsync(int index, int by)
    {
        var rows = Requests(OrderedContributors);
        var row = rows[index];
        rows.RemoveAt(index);
        rows.Insert(index + by, row);
        return PutAsync(Unchanged(_book!) with { Contributors = rows }, "Unable to move the contributor",
            $"Contributor moved to position {index + by + 1} of {rows.Count}.");
    }

    private async Task RemoveContributorAsync(int index)
    {
        // Immediate, as the design has it: the contact itself is kept and the book's PUT says what happened.
        var rows = OrderedContributors;
        var next = Requests(rows);
        next.RemoveAt(index);
        // The menu ids are positional, so the row after the removed one takes its index.
        var candidates = new[]
        {
            index < next.Count ? MenuSelector(ContributorMenuId(index)) : null,
            index > 0 ? MenuSelector(ContributorMenuId(index - 1)) : null,
            $"#{PeopleHeadingId}",
        };
        if (await PutAsync(Unchanged(_book!) with { Contributors = next }, "Unable to remove the contributor", "Contributor removed."))
        {
            FocusAfterRemoval(candidates);
        }
    }

    // ── Images ───────────────────────────────────────────────────────────────────────────────

    /// <summary>The images, cover first, then in the stored order.</summary>
    internal IReadOnlyList<BookImageDto> OrderedImages =>
        _book?.Images is not { } images ? []
        : [.. images.Where(i => i.PhotoId == _book.CoverPhotoId), .. images.Where(i => i.PhotoId != _book.CoverPhotoId)];

    private List<Guid> PhotoIds => [.. (_book?.Images ?? []).Select(i => i.PhotoId)];

    private async Task AddImagesAsync(IReadOnlyList<AttachPhotoItem> items)
    {
        _photosOpen = false;
        if (_book is not { } b)
        {
            return;
        }

        var current = PhotoIds;
        var added = items.Select(x => x.PhotoId).Where(id => !current.Contains(id)).Distinct().ToList();
        if (added.Count == 0)
        {
            return;
        }

        var ids = current.Concat(added).ToList();
        // The first image added to a cover-less book becomes its cover.
        var cover = b.CoverPhotoId ?? ids[0];
        var coverName = items.FirstOrDefault(x => x.PhotoId == cover)?.Name;
        var said = b.CoverPhotoId is null
            ? $"{BookVisuals.Plural(added.Count, "image", "images")} added. {(coverName is { Length: > 0 } ? coverName : "The first image")} is now the cover."
            : $"{BookVisuals.Plural(added.Count, "image", "images")} added.";
        await PutAsync(Unchanged(b) with { PhotoIds = ids, CoverPhotoId = cover }, "Unable to add images", said);
    }

    private Task SetCoverAsync(Guid? photoId)
    {
        var name = photoId is { } id ? ImageName(id) : null;
        return PutAsync(Unchanged(_book!) with { PhotoIds = PhotoIds, CoverPhotoId = photoId }, "Unable to change the cover",
            photoId is null ? "No cover selected." : $"{name} is now the cover.");
    }

    // Immediate: the photo stays in the library, only the link goes.
    private async Task DetachImageAsync(Guid photoId)
    {
        var wasCover = _book!.CoverPhotoId == photoId;
        var shown = OrderedImages.Select(i => i.PhotoId).ToList();
        var index = shown.IndexOf(photoId);
        var candidates = new[]
        {
            index >= 0 && index + 1 < shown.Count ? ImageMenuSelector(shown[index + 1]) : null,
            index > 0 ? ImageMenuSelector(shown[index - 1]) : null,
            $"#{ImagesHeadingId}",
        };
        if (await PutAsync(Unchanged(_book) with
        {
            PhotoIds = [.. PhotoIds.Where(id => id != photoId)],
            CoverPhotoId = wasCover ? null : _book.CoverPhotoId,
        }, "Unable to detach the image", wasCover ? "Image detached. No cover selected." : "Image detached."))
        {
            FocusAfterRemoval(candidates);
        }
    }

    private string ImageName(Guid photoId)
    {
        var images = OrderedImages;
        var index = images.ToList().FindIndex(i => i.PhotoId == photoId);
        var image = index < 0 ? null : images[index];
        return PhotoMappers.Label(image?.Title, image?.FileName, $"Image {index + 1}");
    }

    // ── The shared PhotoViewer over the images ───────────────────────────────────────────────
    // The viewer opens over the images in display order (cover first). The heart and the Archived badge come from the
    // book's image links themselves (BookImageDto.Favourited / Archived); the viewer's detail dialog reads the open
    // photo for its rail.

    private PhotoViewer? _viewer;
    private BookImageGrid? _imageGrid;
    private Guid? _lastOpenedPhoto;
    private bool _canUpdatePhotos;

    private string ImageIdPrefix => $"bk-image-{BookId:N}";

    // The tile to return to on close: the photo last shown (← / → move it), by its image button — the ⋯ menu's Open
    // item that may have opened the viewer is gone with its popover.
    private string? ViewerReturnFocusId => _lastOpenedPhoto is { } id ? _imageGrid?.TileId(id) : null;

    private void OpenImage(Guid photoId)
    {
        var images = OrderedImages;
        _photoSummaries = [.. images.Select(i => PhotoMappers.LinkSummary(i.PhotoId, i.Title, i.Favourited, i.Archived, i.ThumbnailsReady))];
        var index = images.ToList().FindIndex(i => i.PhotoId == photoId);
        _photoIndex = index < 0 ? 0 : index;
        _lastOpenedPhoto = images.Count == 0 ? null : images[_photoIndex.Value].PhotoId;
    }

    private void OnViewerIndexChanged(int? index)
    {
        _photoIndex = index;
        if (index is { } i && i >= 0 && i < _photoSummaries.Count)
        {
            _lastOpenedPhoto = _photoSummaries[i].PhotoId;
        }
    }

    // The tile heart favourites through the viewer, so a tile and the open photo do it the same way.
    private EventCallback<Guid> FavouriteCallback =>
        _canUpdatePhotos
            ? EventCallback.Factory.Create<Guid>(this, id => _viewer?.ToggleFavouriteAsync(id) ?? Task.CompletedTask)
            : default;

    // Favourite and archive are patched in place on the image link; an edit (the label is on the link) or a delete
    // (the link is gone) re-reads the book.
    internal async Task OnViewerChanged(PhotoViewerChange change)
    {
        var link = _book?.Images?.FirstOrDefault(i => i.PhotoId == change.PhotoId);
        switch (change.Kind)
        {
            case PhotoViewerChangeKind.Favourite when link is not null:
                link.Favourited = PhotoMappers.Toggled(link.Favourited);
                break;
            case PhotoViewerChangeKind.Archive when link is not null:
                link.Archived = PhotoMappers.Toggled(link.Archived);
                break;
            case PhotoViewerChangeKind.Edit:
            case PhotoViewerChangeKind.Delete:
                await LoadAsync();
                break;
        }

        StateHasChanged();
    }

    // ── Files ────────────────────────────────────────────────────────────────────────────────

    private IEnumerable<OdsFilesRow> FileRows => (_book?.Attachments ?? []).Select(a => new OdsFilesRow
    {
        Id = a.FileId.ToString(),
        Name = a.FileName,
        FileType = a.FileType,
        ContentType = a.ContentType,
        SizeBytes = a.SizeBytes,
        UploadedAtUtc = a.CreatedAt,
        ValidFrom = a.ValidFrom,
        ValidTo = a.ValidTo,
        IssuedAt = a.IssuedAt,
        IssuedBy = a.IssuedBy,
    });

    private void ApplyFileUpdate(FileMetadataResponse updated)
    {
        if ((_book?.Attachments ?? []).FirstOrDefault(a => a.FileId == updated.Id) is { } file)
        {
            file.FileName = updated.FileName;
            file.CopyDetailsFrom(updated);
        }
    }

    private BookAttachmentDto? AttachmentOf(OdsFilesRow row) =>
        (_book?.Attachments ?? []).FirstOrDefault(a => a.FileId.ToString() == row.Id);

    /// <summary>Download · Copy ID. There is no preview: an EPUB is never rendered.</summary>
    private IReadOnlyList<OdsMenuItem> FileMenu(OdsFilesRow row) =>
    [
        new OdsMenuItem
        {
            Icon = "download",
            Label = "Download",
            OnClick = EventCallback.Factory.Create(this, () => DownloadAsync(row)),
        },
        OdsMenuItem.CopyId(EventCallback.Factory.Create(this, () => Clipboard.CopyAsync(row.Id, OdsCopied.Id("File")))),
    ];

    private async Task DownloadAsync(OdsFilesRow row)
    {
        if (AttachmentOf(row) is not { } file)
        {
            return;
        }

        var content = await FilesApi.GetContentAsync(file.FileId);
        if (content is null)
        {
            Snackbar.Add("Download failed.", Severity.Error);
            return;
        }

        await JsRuntime.SaveFileAsync(content, file.FileName, file.ContentType);
    }

    private EventCallback<OdsFilesRow> DetachFileAction =>
        CanUpdate ? EventCallback.Factory.Create<OdsFilesRow>(this, DetachFileAsync) : default;

    private async Task DetachFileAsync(OdsFilesRow row)
    {
        if (AttachmentOf(row) is not { } file || _book is not { } b)
        {
            return;
        }

        // The neighbours in the table's default (name) order; a re-sorted or paged table that shows neither still
        // lands on a remaining row's menu before the section heading.
        var shown = (b.Attachments ?? []).OrderBy(a => a.FileName, StringComparer.CurrentCultureIgnoreCase).Select(a => a.FileId).ToList();
        var index = shown.IndexOf(file.FileId);
        var candidates = new[]
        {
            index + 1 < shown.Count ? MenuSelector(FileMenuId(shown[index + 1])) : null,
            index > 0 ? MenuSelector(FileMenuId(shown[index - 1])) : null,
            $"#{FilesSectionId} .odc-rec-menu button",
            $"#{FilesHeadingId}",
        };

        // Immediate: the file itself stays in Files, only the link goes.
        if (await PutAsync(Unchanged(b) with
        {
            AttachmentFileIds = [.. (b.Attachments ?? []).Select(a => a.FileId).Where(id => id != file.FileId)],
        }, "Unable to detach the file", "File detached."))
        {
            FocusAfterRemoval(candidates);
        }
    }

    /// <summary>
    /// The dialog hands over each uploaded or picked file; a book links them in ONE PUT once all are in, since every
    /// link change replaces the whole array.
    /// </summary>
    private Task<bool> CollectFile(AttachDocumentItem item)
    {
        _collectedFiles.Add(item.FileId);
        return Task.FromResult(true);
    }

    private async Task AddFilesAsync(IReadOnlyList<AttachDocumentItem> items)
    {
        if (_book is not { } b)
        {
            return;
        }

        var current = (b.Attachments ?? []).Select(a => a.FileId).ToList();
        var added = _collectedFiles.Concat(items.Select(i => i.FileId)).Where(id => !current.Contains(id)).Distinct().ToList();
        _collectedFiles.Clear();
        if (added.Count == 0)
        {
            return;
        }

        await PutAsync(Unchanged(b) with { AttachmentFileIds = [.. current, .. added] }, "Unable to attach the files",
            $"{BookVisuals.Plural(added.Count, "file", "files")} attached.");
    }

    // ── Focus after an immediate removal (WCAG 2.4.3) ────────────────────────────────────────
    // Remove contributor, Detach image and Detach file act at once, so the row and its ⋯ trigger unmount with the
    // PUT and focus would fall to <body>. The landing spot is chosen BEFORE the write, while the removed row still
    // has a position: the next row's menu trigger, else the previous row's, else the section heading once the
    // list is empty (the same chain TaskListRow and JournalEntryCard use, through focus-return.js).

    internal const string FocusReturnModule = "./js/focus-return.js";

    private string?[]? _focusAfterRemoval;
    private IJSObjectReference? _focusReturnJs;

    internal string PeopleHeadingId => $"bk-people-{BookId:N}";

    internal string ImagesHeadingId => $"bk-images-{BookId:N}";

    internal string FilesHeadingId => $"bk-files-{BookId:N}";

    internal string FilesSectionId => $"bk-files-section-{BookId:N}";

    private string FileMenuIdPrefix => $"bk-file-{BookId:N}";

    /// <summary>The wrapper id of the contributor tile's ⋯ trigger at <paramref name="index"/> (display order).</summary>
    internal string ContributorMenuId(int index) => $"bk-contrib-{BookId:N}-{index}-menu";

    internal string FileMenuId(Guid fileId) => OdsFilesTable.MenuTriggerId(FileMenuIdPrefix, fileId.ToString());

    internal static string MenuSelector(string wrapperId) => $"#{wrapperId} button";

    internal string ImageMenuSelector(Guid photoId) => $"#{ImageIdPrefix}-{photoId:N}-item .odc-phototile-menu button";

    private void FocusAfterRemoval(string?[] candidates)
    {
        _focusAfterRemoval = candidates;
        StateHasChanged();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusAfterRemoval is not { } candidates)
        {
            return;
        }

        _focusAfterRemoval = null;
        try
        {
            _focusReturnJs ??= await JsRuntime.InvokeAsync<IJSObjectReference>("import", FocusReturnModule);
            // The removal awaited its PUT, so the closing menu's own focus restore is long past: no deferral needed.
            // The string[] binds as the args array itself (spread); focus-return.js flattens either shape.
            await _focusReturnJs.InvokeVoidAsync("focusFirst", candidates);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or TaskCanceledException)
        {
            // Best-effort: the page's live region already announced the removal.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_focusReturnJs is not null)
        {
            try
            {
                await _focusReturnJs.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // The circuit is gone on teardown.
            }
        }

        GC.SuppressFinalize(this);
    }
}
