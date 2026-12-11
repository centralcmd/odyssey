using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Authorization;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.JobRuns;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using static Odyssey.Client.Pages.JobRuns.BackgroundJobPresentation;

namespace Odyssey.Client.Pages;

public partial class BackgroundJobRuns
{
    /// <summary>The page's route, without a query.</summary>
    public const string Route = "background-job-runs";

    /// <summary>
    /// The user-preference key the filters persist under (#410 §3.7). It moved with the page from
    /// <c>background-jobs-page</c>; choices stored under the old key are not carried over.
    /// </summary>
    public const string PageKey = "background-job-runs-page";

    public const string FirstFilterId = "bgj-filter-job";

    public const string DatesCaptionId = "bgj-dates-caption";

    /// <summary>A burst of multi-select toggles is one request (X11).</summary>
    public static readonly TimeSpan FilterDebounce = TimeSpan.FromMilliseconds(300);

    [Inject] private IBackgroundJobsApiClient Api { get; set; } = default!;

    [Inject] private IPageStateService PageState { get; set; } = default!;

    [Inject] private TimeProvider Time { get; set; } = default!;

    [Inject] private IJSRuntime Js { get; set; } = default!;

    [Inject] private IClipboardService Clipboard { get; set; } = default!;

    /// <summary><c>?job=</c> — repeatable; each value passes the allow-list (F13, FS3, S-N4).</summary>
    [SupplyParameterFromQuery(Name = "job")]
    public string[]? JobQuery { get; set; }

    private readonly CancellationTokenSource _lifetime = new();
    private readonly ListLoader _overviewLoader = new();
    private readonly ListLoader _runsLoader = new();

    private OdsLiveAnnouncer? _polite;
    private OdsLiveAnnouncer? _assertive;
    private JobRunAnnouncements _announce = default!;

    // ── The overview, read quietly: generatedAtUtc and each job's canReadDetail ─────────────────────
    private BackgroundJobsOverview? _overview;
    private bool _overviewLoading = true;

    // ── Filters and the run log ────────────────────────────────────────────────────────────────────
    private JobRunFilters _filters = JobRunFilters.Default;
    private ITimer? _filterDebounce;
    private bool _tzUtc;
    private List<ExistingJobRun> _runs = [];
    private int _total;
    private int _page = 1;
    private bool _runsLoading = true;
    private bool _runsRefetching;
    private bool _runsError;
    private bool _runsBadFilters;

    // ── Details ────────────────────────────────────────────────────────────────────────────────────
    private readonly Dictionary<Guid, JobRunDetailState> _details = [];
    private string? _focusAfterRender;
    private string _appliedJobQuery = string.Empty;

    protected override async Task OnInitializedAsync()
    {
        _announce = new JobRunAnnouncements(
            text => InvokeAsync(() => _polite?.Announce(text) ?? Task.CompletedTask),
            text => InvokeAsync(() => _assertive?.Announce(text) ?? Task.CompletedTask),
            Time);

        await RestoreFiltersAsync();
        await Task.WhenAll(LoadOverviewAsync(), LoadRunsAsync(RunsAnnouncement.None));
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusAfterRender is not { } id)
        {
            return;
        }

        _focusAfterRender = null;
        try
        {
            await Js.InvokeVoidAsync("odsFocusById", id);
        }
        catch (JSException)
        {
        }
    }

    // ── Restore ────────────────────────────────────────────────────────────────────────────────────

    // Stored values and every ?job= value pass the allow-list by exact name and are de-duplicated; anything dropped
    // rewrites the stored state (FS3). A ?job= link is persisted like any filter choice (S-FS3).
    private async Task RestoreFiltersAsync()
    {
        var stored = await PageState.LoadAsync<BackgroundJobsPageState>(PageKey);
        var filters = JobRunFilters.FromState(stored);
        _appliedJobQuery = JobQueryKey;
        if (JobQuery is { Length: > 0 } query)
        {
            var linked = JobRunAllowList.Clean(query, BackgroundJobPresentation.Jobs);
            if (linked.Count > 0)
            {
                filters = filters with { Jobs = linked };
            }
        }

        _filters = filters;
        if (stored is null || stored.Fingerprint != filters.ToState().Fingerprint)
        {
            PageState.QueueSave(PageKey, filters.ToState());
        }
    }

    private string JobQueryKey => JobQuery is { Length: > 0 } query ? string.Join('\n', query) : string.Empty;

    /// <summary>
    /// A navigation to <c>/background-job-runs?job=…</c> while the page is already showing reuses this component, so the
    /// link is applied here as well as on first load: the Job filter becomes the linked jobs, persisted like any
    /// choice (frontend review on PR #418). A link whose every value fails the allow-list changes nothing.
    /// </summary>
    protected override async Task OnParametersSetAsync()
    {
        var key = JobQueryKey;
        if (key == _appliedJobQuery)
        {
            return;
        }

        _appliedJobQuery = key;
        if (JobQuery is not { Length: > 0 } query)
        {
            return;
        }

        var linked = JobRunAllowList.Clean(query, BackgroundJobPresentation.Jobs);
        if (linked.Count > 0 && !linked.SequenceEqual(_filters.Jobs))
        {
            await ApplyAsync(_filters with { Jobs = linked });
        }
    }

    // ── The overview (quiet) ───────────────────────────────────────────────────────────────────────

    /// <summary>The run history filtered to <paramref name="job"/>: what every "Show runs" link opens.</summary>
    public static string RouteFor(JobType job) => $"{Route}?job={job}";

    private DateTimeOffset GeneratedAt => _overview is { } overview
        ? new DateTimeOffset(DateTime.SpecifyKind(overview.GeneratedAtUtc, DateTimeKind.Utc))
        : Time.GetUtcNow();

    // A failure leaves the last overview (or none) in place: nothing on this page is built from it but the Totals, the
    // relative times and "Not shown", and each has a safe fallback.
    private async Task LoadOverviewAsync()
    {
        var response = await _overviewLoader.RunAsync(ct => Api.GetOverviewAsync(ct));
        if (response.IsSuperseded)
        {
            return;
        }

        _overviewLoading = false;
        if (response.Value is { IsSuccess: true, Value: { } overview })
        {
            _overview = overview;
        }

        StateHasChanged();
    }

    /// <summary>"96%"; null with no runs, which the tile shows as a dash with "No runs" as its text (#410 X15, F15).</summary>
    internal static string? SuccessRate(JobRunTotalsWindow window) => window.Runs == 0
        ? null
        : $"{Math.Round(window.Succeeded * 100.0 / window.Runs).ToString("0", CultureInfo.CurrentCulture)}%";

    private BackgroundJobSummary? SummaryOf(JobType job) => _overview?.Jobs.FirstOrDefault(j => j.JobType == job);

    /// <summary>A run whose job the caller cannot read the detail of: its nulled counts read "Not shown" (F-N5).</summary>
    private bool NotShown(ExistingJobRun run) =>
        JobVisuals.ContainsKey(run.JobType) && SummaryOf(run.JobType) is { CanReadDetail: false };

    // ── Filters ────────────────────────────────────────────────────────────────────────────────────

    private string DateCaption => _tzUtc
        ? "Format yyyy-mm-dd. Days in UTC — your time zone wasn’t recognised"
        : $"Format yyyy-mm-dd. Days in your time zone, {Time.LocalTimeZone.Id}";

    /// <summary>Today in the zone the Started days are read in, so neither end can be picked in the future.</summary>
    private DateTime StartedMax => (_tzUtc ? Time.GetUtcNow().UtcDateTime : Time.GetLocalNow().DateTime).Date;

    private string TimeZoneToSend => _tzUtc ? "UTC" : Time.LocalTimeZone.Id;

    private Task OnJobsChanged(IReadOnlyCollection<string> values) =>
        Debounce(_filters with { Jobs = JobRunAllowList.Clean(values, BackgroundJobPresentation.Jobs) });

    private Task OnStatusesChanged(IReadOnlyCollection<string> values) =>
        Debounce(_filters with { Statuses = JobRunAllowList.Clean(values, BackgroundJobPresentation.Statuses) });

    private Task OnTriggersChanged(IReadOnlyCollection<string> values) =>
        Debounce(_filters with { Triggers = JobRunAllowList.Clean(values, BackgroundJobPresentation.Triggers) });

    // MudDatePicker raises ValueChanged with the date the page itself just set, so an unchanged day is not a change
    // (docs/frontend-mudblazor-gotchas.md).
    private Task OnStartedFromChanged(DateTime? value) => ToDateOnly(value) == _filters.StartedFrom
        ? Task.CompletedTask
        : ApplyAsync(_filters with { StartedFrom = ToDateOnly(value) });

    private Task OnStartedToChanged(DateTime? value) => ToDateOnly(value) == _filters.StartedTo
        ? Task.CompletedTask
        : ApplyAsync(_filters with { StartedTo = ToDateOnly(value) });

    private Task OnSortChanged(OdsTableSort sort) =>
        sort == _filters.Sort ? Task.CompletedTask : ApplyAsync(_filters with { Sort = sort });

    private Task OnPageSizeChanged(int size)
    {
        var next = OdsPageSizes.Batch.Contains(size) ? size : JobRunFilters.DefaultPageSize;
        return next == _filters.PageSize ? Task.CompletedTask : ApplyAsync(_filters with { PageSize = next });
    }

    // A multi-select toggle shows at once and is queried 300 ms after the last one, so a burst is one request (X11).
    private Task Debounce(JobRunFilters next)
    {
        _filters = next;
        _filterDebounce?.Dispose();
        _filterDebounce = Time.CreateTimer(_ => InvokeAsync(() => ApplyAsync(_filters)), null, FilterDebounce, Timeout.InfiniteTimeSpan);
        return Task.CompletedTask;
    }

    // Every application returns to page 1, persists (never the dates) and announces the count (a user change).
    private Task ApplyAsync(JobRunFilters next)
    {
        _filterDebounce?.Dispose();
        _filterDebounce = null;
        _filters = next;
        _page = 1;
        PageState.QueueSave(PageKey, next.ToState());
        return LoadRunsAsync(RunsAnnouncement.Count);
    }

    private async Task ResetFiltersAsync()
    {
        _filterDebounce?.Dispose();
        _filterDebounce = null;
        _filters = JobRunFilters.Default;
        _page = 1;
        PageState.QueueSave(PageKey, _filters.ToState());
        _focusAfterRender = FirstFilterId;
        await LoadRunsAsync(RunsAnnouncement.Reset);
    }

    private Task OnPageChanged(int page)
    {
        _page = page;
        return LoadRunsAsync(RunsAnnouncement.Count);
    }

    private static DateOnly? ToDateOnly(DateTime? value) => value is { } date ? DateOnly.FromDateTime(date) : null;

    private static DateTime? ToDateTime(DateOnly? value) => value?.ToDateTime(TimeOnly.MinValue);

    // ── The run log ────────────────────────────────────────────────────────────────────────────────

    private enum RunsAnnouncement { None, Count, Reset }

    // Only a user's filter, sort or page change announces "{n} runs"; a programmatic re-read does not (X11, F-N4).
    // ListLoader numbers each request and cancels the previous one, so a slower earlier response is dropped (V1).
    private async Task LoadRunsAsync(RunsAnnouncement announcement)
    {
        if (_runsError || _runsBadFilters)
        {
            _runsError = false;
            _runsBadFilters = false;
            _runsLoading = true;
        }
        else if (!_runsLoading)
        {
            _runsRefetching = true;
        }

        StateHasChanged();

        var response = await _runsLoader.RunAsync(ct => Api.ListRunsAsync(_page, _filters.PageSize, _filters.ToRequest(TimeZoneToSend), ct));
        if (response.IsSuperseded)
        {
            return;
        }

        var result = response.Value;

        // A 400 keyed tz retries once in UTC, and the page remembers it for its lifetime (S-N1, V2). A 400 keyed
        // anything else never retries.
        if (!_tzUtc && _filters.HasDates && result.Status == HttpStatusCode.BadRequest && result.Problem?.ErrorFor("tz") is not null)
        {
            _tzUtc = true;
            response = await _runsLoader.RunAsync(ct => Api.ListRunsAsync(_page, _filters.PageSize, _filters.ToRequest(TimeZoneToSend), ct));
            if (response.IsSuperseded)
            {
                return;
            }

            result = response.Value;
        }

        _runsLoading = false;
        _runsRefetching = false;
        if (result.IsSuccess && result.Value is { } paged)
        {
            // Retention pruning (or another tab) can shrink the log under the page being shown: a page past the last
            // one is re-read as the last, rather than left as "No runs yet" with the pager hidden (frontend review on
            // PR #418).
            var lastPage = Math.Max(1, (paged.TotalCount + _filters.PageSize - 1) / _filters.PageSize);
            if (paged.Items.Count == 0 && paged.TotalCount > 0 && _page > lastPage)
            {
                _page = lastPage;
                await LoadRunsAsync(announcement);
                return;
            }

            _runs = [.. paged.Items];
            _total = paged.TotalCount;
            var count = Plural(paged.TotalCount, "run", "runs");
            if (announcement == RunsAnnouncement.Count)
            {
                _announce.SayCount(count);
            }
            else if (announcement == RunsAnnouncement.Reset)
            {
                _announce.SayCount($"Filters reset. {count}");
            }
        }
        else
        {
            _runs = [];
            _total = 0;
            _runsBadFilters = result.Status == HttpStatusCode.BadRequest;
            _runsError = !_runsBadFilters;
        }

        StateHasChanged();
    }

    private Task RetryRunsAsync() => LoadRunsAsync(RunsAnnouncement.None);

    // Seconds, not minutes: a manual run beside a scheduled one can start in the same minute, and two rows sharing one
    // "Show details for …" name could not be told apart (frontend review on PR #418).
    internal static string RowLabel(ExistingJobRun run) => $"{JobOf(run.JobType).Name} run started {RunTime.Precise(run.StartedAtUtc)}";

    private IReadOnlyList<OdsMenuItem> RunActions(ExistingJobRun run, OdsRecordActionContext _) =>
    [
        new()
        {
            Icon = "fingerprint",
            Label = "Copy run ID",
            OnClick = EventCallback.Factory.Create(this, () => Clipboard.CopyAsync(run.Id.ToString(), OdsCopied.Id("Run"))),
        },
    ];

    private IReadOnlyList<OdsRecordColumn<ExistingJobRun>> Columns =>
    [
        new()
        {
            Key = nameof(JobRunSortBy.StartedAt), HeaderText = "Started", Sortable = true, SortType = OdsSortType.Date,
            SortValue = r => r.StartedAtUtc, Cell = StartedCell,
        },
        new()
        {
            Key = nameof(JobRunSortBy.JobType), HeaderText = "Job", Sortable = true, SortType = OdsSortType.Text,
            SortValue = r => (int)r.JobType, Cell = (r, _) => b => b.AddContent(0, JobOf(r.JobType).Name),
        },
        new() { Key = "trigger", HeaderText = "Trigger", Cell = (r, _) => b => b.AddContent(0, TriggerOf(r.Trigger)) },
        new()
        {
            Key = nameof(JobRunSortBy.Status), HeaderText = "Status", Sortable = true, SortType = OdsSortType.Status,
            SortValue = r => (int)r.Status, Cell = StatusCell,
        },
        new()
        {
            Key = nameof(JobRunSortBy.Duration), HeaderText = "Duration", Sortable = true, SortType = OdsSortType.Number,
            Align = OdsAlign.End, SortValue = r => r.DurationMs,
            Cell = (r, _) => b => b.AddContent(0, r.DurationMs is { } ms ? Duration(ms) : r.Status == JobRunStatus.Running ? "Running" : "Ongoing"),
        },
        new() { Key = "processed", HeaderText = "Processed", Align = OdsAlign.End, Cell = (r, _) => CountCell(r, r.ItemsProcessed) },
        new() { Key = "failed", HeaderText = "Failed", Align = OdsAlign.End, Cell = (r, _) => CountCell(r, r.ItemsFailed) },
        new() { Key = "problem", HeaderText = "Problem", Cell = (r, _) => b => b.AddContent(0, ProblemOf(r)) },
    ];

    private string ProblemOf(ExistingJobRun run) => run.FailureCategory is { } category
        ? FailureOf(category)
        : run.Status == JobRunStatus.Held
            ? HeldOf(run.HeldReason) is { } held ? JobRunDetailBodyBase.Capitalize(held) : NotShown(run) ? "Not shown" : "Held"
            : "None";

    // ── Details ────────────────────────────────────────────────────────────────────────────────────

    private JobRunDetailState? DetailStateOf(Guid id) => _details.GetValueOrDefault(id);

    // On first expand (and again when a Refresh dropped a live entry while it was open). A retry replaces a failure.
    private async Task EnsureDetailAsync(Guid id)
    {
        if (_details.TryGetValue(id, out var current) && current.Status != JobRunDetailStatus.Failed)
        {
            return;
        }

        _details[id] = JobRunDetailState.Loading;
        StateHasChanged();
        var result = await Api.GetRunAsync(id, _lifetime.Token);
        if (_lifetime.IsCancellationRequested)
        {
            return;
        }

        _details[id] = result.IsSuccess && result.Value is { } detail
            ? new JobRunDetailState(JobRunDetailStatus.Loaded, detail)
            : new JobRunDetailState(result.Status == HttpStatusCode.NotFound ? JobRunDetailStatus.Gone : JobRunDetailStatus.Failed);
        StateHasChanged();
    }

    /// <summary>Runs a menu item's work without holding the menu open (MudMenu waits for its handler) — the Currencies pattern (F20).</summary>
    private void Detach(Func<Task> work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            await DispatchExceptionAsync(ex);
        }
    }

    private async Task RefreshAsync()
    {
        foreach (var id in _details.Where(pair => pair.Value.IsLive).Select(pair => pair.Key).ToList())
        {
            _details.Remove(id);
        }

        _announce.Say("Run history refreshed", AnnouncementKind.Refresh);
        await Task.WhenAll(LoadOverviewAsync(), LoadRunsAsync(RunsAnnouncement.None));
    }

    /// <summary>Test seam: the page's announcement policy, whose <c>Requested</c> log a page test reads.</summary>
    internal JobRunAnnouncements Announcements => _announce;

    public void Dispose()
    {
        _lifetime.Cancel();
        _filterDebounce?.Dispose();
        _overviewLoader.Dispose();
        _runsLoader.Dispose();
        _announce?.Dispose();
        _lifetime.Dispose();
    }
}
