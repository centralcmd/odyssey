using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Components;

public sealed partial class OdsFilesTable : IDisposable
{
    /// <summary>
    /// The Type and detail columns, for <see cref="Unsortable"/>. The Format column's key is <c>kind</c>: the Files
    /// endpoint's own name for it, which saved page state carries.
    /// </summary>
    public static readonly IReadOnlyList<string> DetailColumnKeys = ["fileType", "validFrom", "validTo", "issuedAt", "issuedBy"];

    [Inject] private IJSRuntime Js { get; set; } = default!;

    /// <summary>Rows to render (already filtered by the host).</summary>
    [Parameter, EditorRequired] public IEnumerable<OdsFilesRow> Files { get; set; } = [];

    /// <summary>
    /// File-specific overflow-menu items — Preview / Download / Analyze / Copy ID —
    /// slotted between the built-in Edit and Delete items. Edit and Delete are owned by
    /// the table; supply only the file-specific items here.
    /// </summary>
    [Parameter] public Func<OdsFilesRow, IReadOnlyList<OdsMenuItem>>? Actions { get; set; }

    /// <summary>
    /// Reads and saves a file's details, and names its issuer. Offers <i>Edit</i> when the caller may use it. Omit for a
    /// surface that has neither.
    /// </summary>
    [Parameter] public IFileDetailsEditor? Editor { get; set; }

    /// <summary>Raised with a file edited here or on any other surface, so the host updates the copies it holds.</summary>
    [Parameter] public EventCallback<FileMetadataResponse> OnUpdated { get; set; }

    /// <summary>Raised when the edited file turned out to be gone, so the host reads its list again.</summary>
    [Parameter] public EventCallback OnFileMissing { get; set; }

    /// <summary>
    /// Where focus goes when the edited row is gone: the section's attach button, or its heading. Several ids are tried
    /// in order.
    /// </summary>
    [Parameter] public string? ReturnFocusFallbackId { get; set; }

    /// <summary>
    /// Adds the Format column (PDF, Image, E-book, …), from a row's content type, for a surface that holds any kind of
    /// file: Files, books and recipes.
    /// </summary>
    [Parameter] public Func<string?, OdsFileKindInfo>? FormatFor { get; set; }

    /// <summary>
    /// Keys of columns that can't be sorted here, because the server sorts and doesn't sort by them. Their headers are
    /// plain text, not disabled buttons.
    /// </summary>
    [Parameter] public IReadOnlyCollection<string> Unsortable { get; set; } = [];

    /// <summary>Detach/delete a file — appends the danger Delete item after a divider.</summary>
    [Parameter] public EventCallback<OdsFilesRow> OnDelete { get; set; }

    /// <summary>
    /// Label of the danger item <see cref="OnDelete"/> appends. Set "Detach" on link surfaces where the
    /// verb removes only the link row and the file stays in the Files store (property documents).
    /// </summary>
    [Parameter] public string DeleteLabel { get; set; } = "Delete";

    /// <summary>Material icon of that item; pair "Detach" with <c>link_off</c>.</summary>
    [Parameter] public string DeleteIcon { get; set; } = "delete";

    /// <summary>Size cell renderer. Default: human-readable bytes (B / KB / MB).</summary>
    [Parameter] public Func<long, string>? FormatSize { get; set; }

    /// <summary>Uploaded cell renderer. Default: "Apr 12, 2026" in local time.</summary>
    [Parameter] public Func<DateTime, string>? FormatDate { get; set; }

    /// <summary>Initial sort (uncontrolled seed). Defaults to Uploaded, newest first.</summary>
    [Parameter] public OdsTableSort? DefaultSort { get; set; }

    /// <summary>Controlled sort — bind <c>@bind-Sort</c> to share one state with a toolbar <c>OdsSortSelect</c>.</summary>
    [Parameter] public OdsTableSort? Sort { get; set; }

    /// <summary>Raised with the complete next sort (enables <c>@bind-Sort</c>).</summary>
    [Parameter] public EventCallback<OdsTableSort> SortChanged { get; set; }

    /// <summary>Server-sort pass-through (issue #277): render <see cref="Files"/> verbatim, no client re-sort.</summary>
    [Parameter] public bool ServerSort { get; set; }

    /// <summary>Replaces the whole first-run empty state, for onboarding copy that needs markup.</summary>
    [Parameter] public RenderFragment? Empty { get; set; }

    // ── List states (forwarded verbatim to OdsRecordTable → OdsListStatus) ────
    /// <summary>The first fetch is in flight — renders a spinner instead of rows.</summary>
    [Parameter] public bool Loading { get; set; }

    /// <summary>A background refetch is in flight — renders the indeterminate bar above the table.</summary>
    [Parameter] public bool Refetching { get; set; }

    /// <summary>The fetch failed — renders the error state with a Retry, never the empty state.</summary>
    [Parameter] public bool Error { get; set; }

    /// <summary>Retry the failed fetch.</summary>
    [Parameter] public EventCallback OnRetry { get; set; }

    /// <summary>Optional detail line under the error title.</summary>
    [Parameter] public string? ErrorDescription { get; set; }

    /// <summary>A search or filter is narrowing the rows, so empty means "no matches", not "first run".</summary>
    [Parameter] public bool HasFilters { get; set; }

    /// <summary>Clear every filter and search — offered from the filtered-empty state.</summary>
    [Parameter] public EventCallback OnClearFilters { get; set; }

    /// <summary>Lower-case plural noun for the state copy.</summary>
    [Parameter] public string Noun { get; set; } = "files";

    /// <summary>Material Icons ligature for the first-run empty state.</summary>
    [Parameter] public string EmptyIcon { get; set; } = "folder_open";

    /// <summary>First-run empty title. Defaults to "No {Noun} yet".</summary>
    [Parameter] public string? EmptyTitle { get; set; }

    /// <summary>First-run empty supporting line.</summary>
    [Parameter] public string? EmptyDescription { get; set; }

    /// <summary>The first-run CTA — pass an OdsButton.</summary>
    [Parameter] public RenderFragment? CreateAction { get; set; }

    /// <summary>Utility classes for the refetch bar.</summary>
    [Parameter] public string? BarClass { get; set; }

    [Parameter] public string? Class { get; set; }

    /// <summary>Accessible name for the table (no visible caption). Defaults to "Files".</summary>
    [Parameter] public string? AriaLabel { get; set; }

    /// <summary>
    /// A prefix that makes each row's menu-trigger id STABLE — derived from the file id rather than the table's
    /// per-instance slot — so a host can hand it to a dialog's <c>ReturnFocusToId</c> and still find the trigger
    /// after a re-render (centralcmd/odyssey#445 §6.8). Null (the default) keeps the slot ids. The prefix must be
    /// unique on the page; <see cref="MenuTriggerId"/> builds the id the same way for the host.
    /// </summary>
    [Parameter] public string? MenuTriggerIdPrefix { get; set; }

    /// <summary>The stable menu-trigger id of the row for <paramref name="fileId"/> under <paramref name="prefix"/>.</summary>
    public static string MenuTriggerId(string prefix, string fileId) => $"{prefix}-{fileId}-menu";

    private Func<object, string>? MenuTriggerIdForKey =>
        MenuTriggerIdPrefix is { } prefix ? key => MenuTriggerId(prefix, (string)key) : null;

    private static readonly OdsTableSort DefaultUploadedSort = new("uploaded", OdsSortDirection.Desc);

    private List<OdsRecordColumn<OdsFilesRow>> _columns = [];
    private (bool ShowFormat, string Unsortable) _columnsFor;

    // Editing runs in a dialog rather than through OdsRecordTable's row lifecycle, so the table
    // owns the row being edited, the dialog's open state and the post-save "Saved" flash.
    private OdsFilesRow? _editRow;
    private Guid _editKey;
    private bool _editOpen;
    private string? _returnFocusTo;
    private readonly HashSet<string> _savedIds = [];
    private IFileDetailsEditor? _subscribed;
    private bool _disposed;

    private string TableClass => string.IsNullOrWhiteSpace(Class) ? "odc-files" : $"odc-files {Class}";

    protected override async Task OnParametersSetAsync()
    {
        var wanted = (FormatFor is not null, string.Join(',', Unsortable));
        if (_columns.Count == 0 || _columnsFor != wanted)
        {
            _columnsFor = wanted;
            _columns = BuildColumns();
        }

        if (!ReferenceEquals(Editor, _subscribed))
        {
            if (_subscribed is not null)
            {
                _subscribed.Changed -= OnEditorChanged;
                _subscribed.FileUpdated -= OnFileUpdated;
            }

            _subscribed = Editor;
            if (Editor is not null)
            {
                Editor.Changed += OnEditorChanged;
                Editor.FileUpdated += OnFileUpdated;
                await Editor.InitializeAsync();
            }
        }

        // Contacts are read only when there is an issuer to name.
        if (Editor is { ContactsState: OdsContactsState.Pending } && Files.Any(f => f.IssuedBy is not null))
        {
            await Editor.LoadContactsAsync();
        }
    }

    private void OnEditorChanged() => InvokeAsync(() =>
    {
        if (!_disposed)
        {
            StateHasChanged();
        }
    });

    private void OnFileUpdated(FileMetadataResponse file) => InvokeAsync(async () =>
    {
        if (!_disposed)
        {
            await OnUpdated.InvokeAsync(file);
        }
    });

    private List<OdsRecordColumn<OdsFilesRow>> BuildColumns()
    {
        var columns = new List<OdsRecordColumn<OdsFilesRow>>
        {
            new()
            {
                Key = "name",
                HeaderText = "Name",
                CellClass = "odc-files-name",
                SortValue = f => f.Name.ToLowerInvariant(),
                Cell = NameCell,
            },
            new()
            {
                Key = "fileType",
                HeaderText = "Type",
                SortType = OdsSortType.Status,
                SortValue = f => OdsTypeRegistries.FileTypeOf(f.FileType).Label.ToLowerInvariant(),
                Cell = (file, _) => TypeChip(file),
            },
        };
        if (FormatFor is not null)
        {
            columns.Add(new()
            {
                Key = "kind",
                HeaderText = "Format",
                CellClass = "odc-rec-muted",
                SortValue = f => (FormatFor?.Invoke(f.ContentType).Label ?? string.Empty).ToLowerInvariant(),
                Cell = (file, _) => FormatCell(file),
            });
        }

        columns.Add(new()
        {
            Key = "size",
            HeaderText = "Size",
            Align = OdsAlign.End,
            SortType = OdsSortType.Number,
            CellClass = "odc-rec-muted",
            SortValue = f => f.SizeBytes,
            Cell = (file, _) => Text(SizeText(file)),
        });
        columns.Add(new()
        {
            Key = "uploaded",
            HeaderText = "Uploaded",
            Align = OdsAlign.End,
            SortType = OdsSortType.Date,
            CellClass = "odc-rec-muted",
            SortValue = f => f.UploadedAtUtc,
            Cell = (file, _) => Text(DateText(file.UploadedAtUtc)),
        });
        columns.Add(DetailDate("validFrom", "Valid from", f => f.ValidFrom));
        columns.Add(DetailDate("validTo", "Valid to", f => f.ValidTo));
        columns.Add(DetailDate("issuedAt", "Issued", f => f.IssuedAt));
        columns.Add(new()
        {
            Key = "issuedBy",
            HeaderText = "Issued by",
            CellClass = "odc-rec-muted",
            SortValue = f => (IssuerName(f) ?? string.Empty).ToLowerInvariant(),
            Cell = (file, _) => Text(IssuerName(file)),
        });

        foreach (var column in columns)
        {
            column.Sortable = !Unsortable.Contains(column.Key);
        }

        return columns;
    }

    // Calendar dates: shown as stored. A time-zone conversion could show the day before.
    private static OdsRecordColumn<OdsFilesRow> DetailDate(string key, string header, Func<OdsFilesRow, DateTime?> value) => new()
    {
        Key = key,
        HeaderText = header,
        Align = OdsAlign.End,
        SortType = OdsSortType.Date,
        CellClass = "odc-rec-muted",
        SortValue = f => value(f),
        Cell = (file, _) => Text(value(file) is { } date ? OdsDates.LongUnpadded(date) : null),
    };

    // A format's colour is a category colour (oklch) or a theme token; only the first takes the glyph lightness.
    private static string FormatInk(string color) =>
        color.StartsWith("oklch", StringComparison.Ordinal) ? OdsGlyphInk.Glyph(color) : color;

    // The DS menu convention: Edit (when editable), the host's file-specific items, then a
    // divider + Delete. No "View details" — the row has nothing to expand into.
    private IReadOnlyList<OdsMenuItem> BuildActions(OdsFilesRow file, OdsRecordActionContext ctx)
    {
        var items = new List<OdsMenuItem>();

        if (Editor is { CanEdit: true })
        {
            items.Add(new OdsMenuItem
            {
                Icon = "edit",
                Label = "Edit",
                OnClick = EventCallback.Factory.Create(this, () => StartEdit(file, ctx.MenuTriggerId)),
            });
        }

        if (Actions is not null)
        {
            items.AddRange(Actions(file));
        }

        if (OnDelete.HasDelegate)
        {
            items.Add(new OdsMenuItem { Divider = true });
            items.Add(new OdsMenuItem
            {
                Icon = DeleteIcon,
                Label = DeleteLabel,
                Danger = true,
                OnClick = EventCallback.Factory.Create(this, ctx.Remove),
            });
        }

        return items;
    }

    // OdsRecordTable raises OnDelete with the row key (the Id string); map it back
    // to the row so the host works with the same denormalized shape it passed in.
    private Task HandleDelete(object key)
    {
        if (!OnDelete.HasDelegate)
        {
            return Task.CompletedTask;
        }

        var row = Files.FirstOrDefault(f => f.Id.Equals(key));
        return row is null ? Task.CompletedTask : OnDelete.InvokeAsync(row);
    }

    private string? IssuerName(OdsFilesRow file) =>
        OdsFileIssuer.Text(file.IssuedBy, Editor?.Contacts, Editor?.ContactsState ?? OdsContactsState.Withheld);

    private static string DefaultFormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:F1} KB";
        }

        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }

    private void StartEdit(OdsFilesRow file, string menuTriggerId)
    {
        _returnFocusTo = string.Join(' ', new[] { menuTriggerId, ReturnFocusFallbackId }.Where(id => !string.IsNullOrEmpty(id)));
        _editRow = file;
        _editKey = Guid.NewGuid();
        _editOpen = true;
    }

    // Close by toggling Open only — never by clearing _editRow, which gates the mount. An inline
    // MudDialog dismisses its teleported instance by re-rendering with Visible=false, so unmounting
    // it in the same pass skips that render: OdsModal's closed-edge focus restore (WCAG 2.4.3) never
    // runs and focus drops to <body> instead of the row's action menu. The dialog therefore stays
    // mounted after the first Edit; the fresh _editKey per open is what re-initialises it.
    private void OnEditOpenChanged(bool open) => _editOpen = open;

    private void HandleSaved(FileMetadataResponse saved)
    {
        // Deliberately not awaited: the flash outlives the save, and awaiting it would hold the
        // dialog's submit button in its busy state for the whole confirm window.
        _ = FlashSavedAsync(saved.Id.ToString());
    }

    private async Task HandleMissingAsync()
    {
        await OnFileMissing.InvokeAsync();
        if (_disposed)
        {
            // It was the only file: the table went with it, and the dialog with the table, before the dialog
            // could hand focus back.
            try
            {
                await Js.InvokeVoidAsync("odsFocusChainOrHeading", (object)(ReturnFocusFallbackId?.Split(' ') ?? []));
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
            {
                // JS unavailable (teardown).
            }
        }
    }

    /// <summary>Show the transient "Saved" chip on a row, then clear it.</summary>
    private async Task FlashSavedAsync(string id)
    {
        _savedIds.Add(id);
        StateHasChanged();
        await Task.Delay(OdsTiming.ConfirmFlashMs);
        if (_disposed)
        {
            return;
        }

        _savedIds.Remove(id);
        StateHasChanged();
    }

    private string SizeText(OdsFilesRow file) =>
        FormatSize?.Invoke(file.SizeBytes) ?? DefaultFormatSize(file.SizeBytes);

    private string DateText(DateTime uploadedUtc) =>
        FormatDate?.Invoke(uploadedUtc) ?? OdsDates.LongUnpadded(uploadedUtc.ToLocalTime());

    public void Dispose()
    {
        _disposed = true;
        if (_subscribed is not null)
        {
            _subscribed.Changed -= OnEditorChanged;
            _subscribed.FileUpdated -= OnFileUpdated;
        }
    }
}
