using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.Client.Authorization;
using Odyssey.Dtos.Authorization;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Client.Pages.Attachments;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Journal;

public partial class TasksPage
{
    [Inject] private FileUpdateFeed FileUpdates { get; set; } = default!;
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    private OdsConfirm _confirm = default!;

    // ── Data (the whole shared list; filtering/partitioning happen client-side so the board can show
    //    every column at once, matching the design system) ────────────────────────────────────────
    private List<JournalTaskSummary> _allTasks = [];
    private readonly Dictionary<Guid, ExistingJournalTask> _details = new();
    private readonly Dictionary<Guid, FileMetadataResponse?> _fileMeta = new();

    private List<ExistingJournalTaskTag> _tags = [];
    private Dictionary<Guid, ExistingJournalTaskTag> _tagById = new();
    private IReadOnlyList<OdsOption> _tagOptions = [];
    private IReadOnlyCollection<string> _archivedTagNames = [];

    // ── UI / permissions ──────────────────────────────────────────────────────
    private bool _isLoading = true;
    private bool _loadError;
    private string _announce = "";
    private bool _canCreate;
    private bool _canUpdate;
    private bool _canDelete;
    private bool _canReadFiles;
    private bool _canUploadFiles;

    // ── Persisted page state ───────────────────────────────────────────────────
    private const string PageStateKey = "tasks-page";
    private bool _overviewOpen = true;
    private bool _searchOpen = true;
    private string _search = string.Empty;
    private IReadOnlyCollection<string> _tagFilter = [];
    private IReadOnlyCollection<string> _statusFilter = [];
    // List first, as the design system opens Tasks; a saved Board choice still wins.
    private string _view = "list";
    private OdsTableSort _sort = DefaultSort;

    private static readonly IReadOnlyList<JournalTaskStatus> BoardKeys =
        [JournalTaskStatus.Backlog, JournalTaskStatus.Doing, JournalTaskStatus.Done];

    private static readonly IReadOnlyList<OdsOption> _statusOptions = JournalTaskUi.StatusOptions;

    private static readonly IReadOnlyList<OdsOption> _viewOptions =
        [new("board", "Board"), new("list", "List")];

    // ── Sort (list view; client-side) ───────────────────────────────────────────
    private static readonly OdsTableSort DefaultSort = new("status", OdsSortDirection.Asc);
    private static readonly IReadOnlyList<OdsSortField<JournalTaskSummary>> _sortFields =
    [
        new() { Key = "status", Label = "Status", Type = OdsSortType.Status, SortValue = t => StatusOrder(t.Status) },
        new() { Key = "position", Label = "Order", Type = OdsSortType.Number, SortValue = t => t.Position },
        new() { Key = "title", Label = "Title", Type = OdsSortType.Text, SortValue = t => t.Title.ToLowerInvariant() },
        new() { Key = "deadline", Label = "Deadline", Type = OdsSortType.Date, SortValue = t => t.Deadline is { } d ? d.ToDateTime(TimeOnly.MinValue) : (IComparable?)null },
    ];

    // Doing first, then Backlog, Done, Archived — the DS list ordering.
    private static int StatusOrder(JournalTaskStatus s) => s switch
    {
        JournalTaskStatus.Doing => 0,
        JournalTaskStatus.Backlog => 1,
        JournalTaskStatus.Done => 2,
        _ => 3,
    };

    // ── Computed ─────────────────────────────────────────────────────────────────
    private int Count(JournalTaskStatus s) => _allTasks.Count(t => t.Status == s);

    // The Overview's figures, over the same unfiltered set as the sub-line. Computed when the tasks or
    // the tags load — every mutation on this page reloads one or the other — not on every render.
    private JournalOverviews.TaskOverview _overview = JournalOverviews.TaskOverview.Empty;
    private void RefreshOverview() => _overview = JournalOverviews.Tasks(_tags, _allTasks);
    private bool _hasFilters => !string.IsNullOrWhiteSpace(_search) || _tagFilter.Count > 0 || _statusFilter.Count > 0;
    private bool _showArchived => _statusFilter.Count == 0 || _statusFilter.Contains(nameof(JournalTaskStatus.Archived));

    private bool MatchQ(JournalTaskSummary t) =>
        string.IsNullOrWhiteSpace(_search)
        || t.Title.Contains(_search, StringComparison.OrdinalIgnoreCase)
        || (t.Content?.Contains(_search, StringComparison.OrdinalIgnoreCase) ?? false);
    private bool MatchTag(JournalTaskSummary t) =>
        _tagFilter.Count == 0 || t.TagIds.Any(id => _tagFilter.Contains(id.ToString()));

    // No status filter → all three columns. Otherwise only the selected board columns — which may be
    // empty if the filter names only off-board statuses (e.g. Archived only), in which case the board is
    // hidden and just the Archived section shows.
    private IReadOnlyList<JournalTaskStatus> BoardColumns =>
        _statusFilter.Count == 0
            ? [.. BoardKeys]
            : [.. BoardKeys.Where(k => _statusFilter.Contains(k.ToString()))];

    private IReadOnlyList<JournalTaskSummary> BoardTasks =>
        [.. _allTasks.Where(t => t.Status != JournalTaskStatus.Archived && BoardColumns.Contains(t.Status) && MatchQ(t) && MatchTag(t))];

    private IReadOnlyList<JournalTaskSummary> ArchivedTasks =>
        [.. _allTasks.Where(t => t.Status == JournalTaskStatus.Archived && MatchQ(t) && MatchTag(t))];

    private IReadOnlyList<JournalTaskSummary> ListTasks
    {
        get
        {
            var want = _statusFilter.Count > 0
                ? _statusFilter.Select(s => Enum.TryParse<JournalTaskStatus>(s, out var e) ? e : (JournalTaskStatus?)null).Where(e => e is not null).Cast<JournalTaskStatus>().ToHashSet()
                : [.. Enum.GetValues<JournalTaskStatus>()];
            var basis = _allTasks.Where(t => want.Contains(t.Status) && MatchQ(t) && MatchTag(t)).ToList();
            return OdsSortHelpers.SortRows(basis, _sortFields, _sort, t => t.JournalTaskId.ToString());
        }
    }

    private IReadOnlyList<OdsTagChips.Tag> TagChips(JournalTaskSummary t) =>
        OdsTagChips.Tag.For(t.TagIds, _tagById, tag => tag.Name, tag => tag.Icon, tag => tag.Color);

    // ── Lifecycle ────────────────────────────────────────────────────────────────
    protected override async Task OnInitializedAsync()
    {
        if (!Interactivity.IsInteractive)
        {
            return;
        }

        FileUpdates.Updated += OnFileUpdated;
        await RestorePageStateAsync();
        await LoadPermissionsAsync();
        await LoadTags();
        await LoadTasks();
    }

    private async Task LoadPermissionsAsync()
    {
        var user = await AuthenticationStateProvider.GetUserAsync();
        _canCreate = user.HasPermission(PermissionClaims.TasksCreate);
        _canUpdate = user.HasPermission(PermissionClaims.TasksUpdate);
        _canDelete = user.HasPermission(PermissionClaims.TasksDelete);
        _canReadFiles = user.HasPermission(PermissionClaims.FilesRead);
        _canUploadFiles = user.HasPermission(PermissionClaims.FilesCreate);
    }

    private async Task LoadTags() => SetTags((await TaskTags.ListAllAsync()).ItemsOrToast(Snackbar, "task tags"));

    // A dialog's inline tag create POSTs at once, so the tag exists even when the dialog is cancelled (issue #613):
    // the page's filter, overview and next dialog need it. A failed re-read keeps the list the page has.
    internal async Task OnTagsCreatedAsync(IReadOnlyCollection<Guid> ids)
    {
        if (!TagQuickCreateHost.NeedsTagReload(ids, _tagById))
        {
            return;
        }

        var result = await TaskTags.ListAllAsync();
        var tags = result.ItemsOrToast(Snackbar, "task tags");
        if (result.IsSuccess)
        {
            SetTags(tags);
            StateHasChanged();
        }
    }

    private void SetTags(List<ExistingJournalTaskTag> tags)
    {
        _tags = tags;
        _tagById = _tags.ToDictionary(t => t.JournalTaskTagId);
        RefreshOverview();
        _archivedTagNames = [.. _tags.Where(t => t.Archived is not null).Select(t => t.Name)];
        _tagOptions =
        [
            .. _tags.Where(t => t.Archived is null)
                .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(JournalOverviews.TaskTagOption),
        ];
    }

    // The whole shared list, all statuses (incl. Archived — the server hides Archived unless the status
    // filter names it, so we request every status and partition client-side for the board + list).
    private static readonly string[] AllStatuses =
        [nameof(JournalTaskStatus.Backlog), nameof(JournalTaskStatus.Doing), nameof(JournalTaskStatus.Done), nameof(JournalTaskStatus.Archived)];

    private IJSObjectReference? _boardJs;
    private Guid? _pendingFocusCardId;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_pendingFocusCardId is not { } cardId)
        {
            return;
        }

        _pendingFocusCardId = null;
        try
        {
            _boardJs ??= await JS.InvokeAsync<IJSObjectReference>("import", "./js/journal-board.js");
            await _boardJs.InvokeVoidAsync("focusMove", cardId.ToString());
        }
        catch (Exception)
        {
            // Best-effort focus return; the move was already announced via the live region.
        }
    }

    private async Task LoadTasks()
    {
        // Track failure explicitly: ItemsOrToast falls back to [], which is indistinguishable from a
        // genuinely empty set and would render the onboarding empty state after a 500.
        var result = await Tasks.ListAsync(statuses: AllStatuses);
        _allTasks = result.ItemsOrToast(Snackbar, "tasks");
        RefreshOverview();
        _loadError = !result.IsSuccess;

        _announce = _loadError ? "Couldn't load tasks."
            : $"{_allTasks.Count} task{(_allTasks.Count == 1 ? "" : "s")} loaded.";
        _isLoading = false;
        StateHasChanged();
    }

    // ── Page-state persistence ─────────────────────────────────────────────────
    private Task RestorePageStateAsync() =>
        PageState.RestoreOrSeedAsync<TasksPageState>(PageStateKey, ApplyPageState, BuildPageState);

    private void ApplyPageState(TasksPageState state)
    {
        _overviewOpen = state.OverviewOpen;
        _searchOpen = state.SearchOpen;
        _search = state.Search ?? string.Empty;
        _tagFilter = state.TagFilter ?? [];
        _statusFilter = _statusOptions.KnownValues(state.StatusFilter);
        _view = state.View == "board" ? "board" : "list";
        _sort = OdsSortHelpers.Resolve(_sortFields, state.SortField, state.SortDirection, DefaultSort);
    }

    private TasksPageState BuildPageState() => new()
    {
        OverviewOpen = _overviewOpen,
        SearchOpen = _searchOpen,
        Search = _search,
        TagFilter = [.. _tagFilter],
        StatusFilter = [.. _statusFilter],
        View = _view,
        SortField = _sort.Key,
        SortDirection = _sort.Dir,
    };

    private void PersistPageState() => PageState.QueueSave(PageStateKey, BuildPageState());

    private void OnOverviewToggled(bool open) { _overviewOpen = open; PersistPageState(); }
    private void OnSearchToggled(bool open) { _searchOpen = open; PersistPageState(); }
    private void OnSearchChanged(string value) { _search = value ?? string.Empty; PersistPageState(); StateHasChanged(); }
    private void OnTagFilterChanged(IReadOnlyCollection<string> values) { _tagFilter = values ?? []; PersistPageState(); StateHasChanged(); }
    private void OnStatusFilterChanged(IReadOnlyCollection<string> values) { _statusFilter = values ?? []; PersistPageState(); StateHasChanged(); }
    private void OnViewChanged(string value) { _view = value == "board" ? "board" : "list"; PersistPageState(); StateHasChanged(); }
    private void OnSortChanged(OdsTableSort sort) { _sort = sort; PersistPageState(); StateHasChanged(); }

    private void ClearFilters()
    {
        _search = string.Empty;
        _tagFilter = [];
        _statusFilter = [];
        PersistPageState();
        StateHasChanged();
    }

    internal sealed class TasksPageState
    {
        public bool OverviewOpen { get; set; } = true;
        public bool SearchOpen { get; set; } = true;
        public string Search { get; set; } = string.Empty;
        public List<string> TagFilter { get; set; } = [];
        public List<string> StatusFilter { get; set; } = [];
        public string View { get; set; } = "list";
        public string? SortField { get; set; }
        public OdsSortDirection? SortDirection { get; set; }
    }

    // ── Detail / file hydration ──────────────────────────────────────────────────
    private async Task<ExistingJournalTask?> EnsureDetail(Guid id)
    {
        if (_details.TryGetValue(id, out var cached))
        {
            return cached;
        }

        var task = await Tasks.GetAsync(id);
        if (task is null)
        {
            return null;
        }

        _details[id] = task;
        await HydrateFilesAsync(task);
        return task;
    }

    private async Task HydrateFilesAsync(ExistingJournalTask task)
    {
        if (!_canReadFiles)
        {
            return;
        }

        foreach (var a in task.Attachments)
        {
            if (_fileMeta.ContainsKey(a.FileId))
            {
                continue;
            }

            _fileMeta[a.FileId] = await Files.GetMetadataAsync(a.FileId);
        }
    }

    // ── Mutations (all through PUT, re-projecting the loaded task) ─────────────────
    private async Task OnMove(OdsTaskBoard<JournalTaskSummary>.Move move)
    {
        var detail = await EnsureDetail(move.Id);
        if (detail is null)
        {
            return;
        }

        var update = JournalTaskWrite.FromDetail(detail, move.ToStatus, move.ToIndex);
        if ((await Tasks.UpdateAsync(move.Id, update)).Toast(Snackbar, "Unable to move task", null))
        {
            _announce = $"{detail.Title} moved to {move.ToStatus}.";
            await ReloadTask(move.Id);
            // The reload re-renders the board, dropping keyboard focus; return it to the moved card.
            _pendingFocusCardId = move.Id;
        }
    }

    private async Task SetStatus(JournalTaskSummary t, JournalTaskStatus target)
    {
        if (!_canUpdate)
        {
            return;
        }

        var detail = await EnsureDetail(t.JournalTaskId);
        if (detail is null)
        {
            return;
        }

        var update = JournalTaskWrite.FromDetail(detail, target);
        if ((await Tasks.UpdateAsync(t.JournalTaskId, update)).Toast(Snackbar, "Unable to update task", $"Task set to {target}."))
        {
            _announce = $"{t.Title} set to {target}.";
            await ReloadTask(t.JournalTaskId);
        }
    }

    private async Task ArchiveTask(JournalTaskSummary t)
    {
        if (!_canUpdate)
        {
            return;
        }

        var detail = await EnsureDetail(t.JournalTaskId);
        if (detail is null)
        {
            return;
        }

        var archiving = t.Status != JournalTaskStatus.Archived;
        var target = archiving ? JournalTaskStatus.Archived : JournalTaskStatus.Backlog;
        var update = JournalTaskWrite.FromDetail(detail, target);
        if ((await Tasks.UpdateAsync(t.JournalTaskId, update)).Toast(Snackbar,
                archiving ? "Unable to archive task" : "Unable to unarchive task",
                archiving ? "Task archived." : "Task unarchived."))
        {
            _announce = archiving ? "Task archived." : "Task unarchived.";
            await ReloadTask(t.JournalTaskId);
        }
    }

    private async Task ConfirmDelete(Guid id)
    {
        if (!_canDelete)
        {
            return;
        }

        var task = _allTasks.FirstOrDefault(t => t.JournalTaskId == id);
        var confirmed = await _confirm.AskAsync("Delete task", $"Permanently delete '{task?.Title}'? This cannot be undone.", "Delete");
        if (confirmed && (await Tasks.DeleteAsync(id)).Toast(Snackbar, "Delete failed", "Task deleted."))
        {
            _announce = "Task deleted.";
            _details.Remove(id);
            await LoadTasks();
        }
    }

    private async Task ReloadTask(Guid id)
    {
        _details.Remove(id);
        await LoadTasks();
    }

    private Task CopyId(Guid id) => Clipboard.CopyAsync(id.ToString(), OdsCopied.Id("Task"));

    // ── VTODO/.ics export + import (issue #337) ────────────────────────────────────
    // Import creates or updates, so it needs BOTH claims (mirrors the server's stacked policies).
    private bool _canImport => _canCreate && _canUpdate;
    private bool _exporting;
    private bool _importOpen;

    // The set the "Export filtered" action would produce, computed with the SAME semantics the server
    // applies: search + tag filter, and either the explicit status filter or (when none) archived hidden.
    private bool MatchStatusFilter(JournalTaskSummary t) =>
        _statusFilter.Count == 0 ? t.Status != JournalTaskStatus.Archived : _statusFilter.Contains(t.Status.ToString());
    private int FilteredCount => _allTasks.Count(t => MatchQ(t) && MatchTag(t) && MatchStatusFilter(t));

    private enum TaskExportScope { All, Filtered }

    // All ignores the page filters and exports every task (all four statuses, incl. archived); Filtered
    // forwards the current search/tag/status set so the download matches the visible view. The browser downloads the
    // file itself (DownloadIcsAsync below), never through the WASM heap.
    private async Task ExportTasksAsync(TaskExportScope scope)
    {
        if (_exporting)
        {
            return;
        }

        _exporting = true;
        _announce = "Preparing task export…";
        try
        {
            var exported = scope == TaskExportScope.Filtered
                ? await DownloadIcsAsync("Unable to export tasks", _search, [.. _tagFilter], [.. _statusFilter])
                : await DownloadIcsAsync("Unable to export tasks", statuses: AllStatuses);
            if (exported is not { } summary)
            {
                return;
            }

            var message = $"Exporting {Plural(summary.TaskCount, "task")}{AttachedSuffix(summary)} — your browser is downloading the file.";
            _announce = message;
            Snackbar.Add(message, Severity.Success);
        }
        finally
        {
            _exporting = false;
        }
    }

    // Per-task export (card + row menu): a single-VTODO .ics. Pairs the id with all statuses so an
    // archived task still exports (the export otherwise hides archived when no status filter is given).
    private async Task ExportTaskAsync(JournalTaskSummary t)
    {
        if (_exporting)
        {
            return;
        }

        _exporting = true;
        try
        {
            if (await DownloadIcsAsync("Unable to export the task", statuses: AllStatuses, ids: [t.JournalTaskId.ToString()]) is not { } summary)
            {
                return;
            }

            _announce = $"Exporting {t.Title}.";
            Snackbar.Add($"Exporting {t.Title}{AttachedSuffix(summary)} — your browser is downloading the file.", Severity.Success);
        }
        finally
        {
            _exporting = false;
        }
    }

    // Every export carries its attached files inline, so it can be far larger than the WASM heap: the summary runs the
    // server's checks first (caps, files.read for attachments) and reports a refusal as a toast, then the browser
    // downloads the file straight to disk. A failure after that point shows in the browser's own download list.
    private async Task<TaskIcsExportSummary?> DownloadIcsAsync(
        string failureLead, string? search = null, IReadOnlyCollection<string>? tagIds = null,
        IReadOnlyCollection<string>? statuses = null, IReadOnlyCollection<string>? ids = null)
    {
        var summary = (await Tasks.SummarizeIcsExportAsync(search, tagIds, statuses, ids)).OrToast(Snackbar, failureLead);
        if (summary is null)
        {
            return null;
        }

        await NativeTransfer.DownloadAsync(Tasks.ExportIcsUrl(search, tagIds, statuses, ids));
        return summary;
    }

    private static string Plural(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    private static string AttachedSuffix(TaskIcsExportSummary summary) =>
        summary.AttachmentCount == 0 ? "" : $" with {Plural(summary.AttachmentCount, "attached file")} ({ByteSize.Format(summary.AttachmentBytes)})";

    private void OpenImport()
    {
        if (!_canImport)
        {
            return;
        }

        _importOpen = true;
    }

    private async Task OnImported()
    {
        _details.Clear();
        await LoadTasks();
    }

    // ── Create / edit dialog ──────────────────────────────────────────────────────
    private bool _dialogOpen;
    private Guid _dialogKey;
    private ExistingJournalTask? _editTask;

    private void AddClicked()
    {
        if (!_canCreate)
        {
            return;
        }

        _editTask = null;
        _dialogKey = Guid.NewGuid();
        _dialogOpen = true;
    }

    private async Task OpenEdit(JournalTaskSummary t)
    {
        if (!_canUpdate)
        {
            return;
        }

        var detail = await EnsureDetail(t.JournalTaskId);
        if (detail is null)
        {
            return;
        }

        _editTask = detail;
        _dialogKey = Guid.NewGuid();
        _dialogOpen = true;
    }

    // ── Attach documents / remove from task (row menus, DS Tasks) ─────────────────
    // A task's attachment set is written whole through PUT, so both actions re-project the loaded
    // task with the set changed and everything else untouched.
    private bool CanAttachFiles => _canUpdate && (_canUploadFiles || _canReadFiles);

    private ExistingJournalTask? _attachTask;
    private Guid _attachKey;
    private bool _attachOpen;

    private async Task OpenAttach(JournalTaskSummary t)
    {
        if (!CanAttachFiles)
        {
            return;
        }

        var detail = await EnsureDetail(t.JournalTaskId);
        if (detail is null)
        {
            return;
        }

        _attachTask = detail;
        _attachKey = Guid.NewGuid();
        _attachOpen = true;
    }

    // One write per file, each re-reading the task first. The per-file result is what lets the dialog
    // keep a failed file's row for a retry: staging every id and committing once after the dialog had
    // closed lost the whole pick on a single failed write, with only a toast to say so.
    private async Task<bool> AttachOne(AttachDocumentItem item)
    {
        if (_attachTask is not { } task)
        {
            return false;
        }

        var (result, _) = await JournalTaskAttachments.AddAsync(Tasks, task.JournalTaskId, [item.FileId]);
        return result.Toast(Snackbar, $"Couldn’t attach “{item.Name}”");
    }

    private async Task OnTaskFilesAttached(IReadOnlyList<AttachDocumentItem> items)
    {
        if (_attachTask is not { } task)
        {
            return;
        }

        Snackbar.Add(items.Count == 1 ? "Document attached." : $"{items.Count} documents attached.", Severity.Success);
        _announce = $"{items.Count} document{(items.Count == 1 ? "" : "s")} attached to {task.Title}.";
        await ReloadTask(task.JournalTaskId);
    }

    private async Task RemoveFile(JournalTaskSummary t, Guid fileId)
    {
        if (!_canUpdate)
        {
            return;
        }

        var (result, _) = await JournalTaskAttachments.RemoveAsync(Tasks, t.JournalTaskId, fileId);
        if (result.Toast(Snackbar, "Unable to remove the file", "File removed from task."))
        {
            _announce = $"File removed from {t.Title}.";
        }

        await ReloadTask(t.JournalTaskId);
    }

    /// <summary>The row's unfolded file list — hydrated metadata, dangling / unreadable ids omitted.</summary>
    private async Task<IReadOnlyList<FileMetadataResponse>> LoadFiles(Guid taskId)
    {
        var detail = await EnsureDetail(taskId);
        if (detail is null)
        {
            return [];
        }

        return [.. detail.Attachments.Select(a => _fileMeta.GetValueOrDefault(a.FileId)).OfType<FileMetadataResponse>()];
    }

    internal async Task OnTaskSaved()
    {
        _details.Clear();
        // The dialog may have minted tags inline; reload them so the saved task's chips resolve.
        await LoadTags();
        await LoadTasks();
    }

    // A file edited on one row: the other rows and a reopened list read this store.
    private void OnFileUpdated(FileMetadataResponse updated) => _fileMeta.Values.OfType<FileMetadataResponse>().Apply(updated);

    public async ValueTask DisposeAsync()
    {
        FileUpdates.Updated -= OnFileUpdated;
        if (_boardJs is not null)
        {
            try
            { await _boardJs.DisposeAsync(); }
            catch (Exception) { /* JS already gone on teardown */ }
        }
    }
}
