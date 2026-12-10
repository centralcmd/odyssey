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

public partial class BackgroundJobs
{
    /// <summary>The jobs page's route, without a leading slash (relative to the base href).</summary>
    public const string Route = "background-jobs";

    public const string JobsHeadingId = "bgj-jobs-h";

    /// <summary>The order the Health column sorts in: the attention healths first, worst first.</summary>
    internal static readonly IReadOnlyList<JobHealth> HealthOrder =
        [JobHealth.NotTicking, JobHealth.Failing, JobHealth.Held, JobHealth.Overdue, JobHealth.Healthy, JobHealth.Idle, JobHealth.NotConfigured];

    [Inject] private IBackgroundJobsApiClient Api { get; set; } = default!;

    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;

    [Inject] private TimeProvider Time { get; set; } = default!;

    [Inject] private IJSRuntime Js { get; set; } = default!;

    [Inject] private NavigationManager Navigation { get; set; } = default!;

    [Inject] private INewsApiClient News { get; set; } = default!;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly ListLoader _overviewLoader = new();

    private OdsLiveAnnouncer? _polite;
    private OdsLiveAnnouncer? _assertive;
    private BackgroundJobToastHost? _toasts;
    private JobRunAnnouncements _announce = default!;

    private bool _canRun;

    // ── News (issue #473 §3.6) ─────────────────────────────────────────────────────────────────────
    // GET /api/news-status, read only by a file-storage.read holder. A failure shows nothing: the panel and the news
    // job's quota lines are absent rather than guessed, since the client holds no quota of its own.
    private bool _canReadNewsStatus;
    private Odyssey.Dtos.Internet.NewsStatus? _newsStatus;

    // ── Overview ───────────────────────────────────────────────────────────────────────────────────
    private BackgroundJobsOverview? _overview;
    private bool _overviewLoading = true;
    private bool _overviewError;
    private int? _problemCount;
    private string _workerHealthKey = string.Empty;
    private ITimer? _cooldownTimer;

    // ── Run now, follows ───────────────────────────────────────────────────────────────────────
    private readonly HashSet<JobType> _inFlight = [];
    private readonly List<FollowedRun> _follows = [];
    private string? _focusAfterRender;

    protected override async Task OnInitializedAsync()
    {
        _announce = new JobRunAnnouncements(
            text => InvokeAsync(() => _polite?.Announce(text) ?? Task.CompletedTask),
            text => InvokeAsync(() => _assertive?.Announce(text) ?? Task.CompletedTask),
            Time);

        var user = await AuthenticationStateProvider.GetUserAsync();
        _canRun = user.HasPermission(PermissionClaims.SystemSettingsUpdate);
        _canReadNewsStatus = user.HasPermission(PermissionClaims.FileStorageRead);

        await Task.WhenAll(LoadOverviewAsync(), LoadNewsStatusAsync());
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

    // ── Overview ───────────────────────────────────────────────────────────────────────────────────

    private DateTimeOffset GeneratedAt => _overview is { } overview
        ? new DateTimeOffset(DateTime.SpecifyKind(overview.GeneratedAtUtc, DateTimeKind.Utc))
        : Time.GetUtcNow();

    private async Task LoadOverviewAsync(bool announceChanges = false)
    {
        var response = await _overviewLoader.RunAsync(ct => Api.GetOverviewAsync(ct));
        if (response.IsSuperseded)
        {
            return;
        }

        var result = response.Value;
        _overviewLoading = false;
        if (result.IsSuccess && result.Value is { } overview)
        {
            _overview = overview;
            _overviewError = false;
            var problems = JobsNeedingAttention(overview);
            var workerHealth = string.Join('\n', WorkerHealthLines(overview.WorkerHealth));
            if (announceChanges)
            {
                if (_problemCount is { } before && before != problems)
                {
                    _announce.Say(problems == 0 ? "No jobs need attention" : $"{Plural(problems, "job needs", "jobs need")} attention", AnnouncementKind.Refresh);
                }

                if (workerHealth != _workerHealthKey)
                {
                    _announce.Say(workerHealth.Length == 0 ? "Worker health is back to normal" : workerHealth.Replace('\n', ' '), AnnouncementKind.Refresh);
                }
            }

            _problemCount = problems;
            _workerHealthKey = workerHealth;
            ArmCooldownTimer();
        }
        else
        {
            _overviewError = true;
        }

        StateHasChanged();
    }

    /// <summary>
    /// A Run item in cooldown says "available HH:mm" and is disabled until then. One timer, aimed at the earliest of
    /// the overview's cooldown ends, re-renders the menu when it passes, so the item comes back on its own rather than
    /// waiting for Refresh (frontend review on PR #418). It is re-armed for the next one and disposed with the page.
    /// </summary>
    private void ArmCooldownTimer()
    {
        _cooldownTimer?.Dispose();
        _cooldownTimer = null;
        var now = Time.GetUtcNow().UtcDateTime;
        var next = _overview?.Jobs
            .Select(j => j.ManualRunAvailableAtUtc)
            .OfType<DateTime>()
            .Select(at => DateTime.SpecifyKind(at, DateTimeKind.Utc))
            .Where(at => at > now)
            .DefaultIfEmpty()
            .Min();
        if (next is not { } at || at == default)
        {
            return;
        }

        _cooldownTimer = Time.CreateTimer(_ => _ = InvokeAsync(() =>
        {
            if (_lifetime.IsCancellationRequested)
            {
                return;
            }

            ArmCooldownTimer();
            StateHasChanged();
        }), null, at - now, Timeout.InfiniteTimeSpan);
    }

    // Retry's button leaves the DOM with its alert, so focus moves to the Jobs heading the reload fills in rather than
    // falling back to the body (accessibility review on PR #418, WCAG 2.4.3).
    private Task RetryOverviewAsync()
    {
        _overviewError = false;
        _overviewLoading = true;
        _focusAfterRender = JobsHeadingId;
        return LoadOverviewAsync();
    }

    private BackgroundJobSummary? SummaryOf(JobType job) => _overview?.Jobs.FirstOrDefault(j => j.JobType == job);

    /// <summary>One line per worker-health block that reports a problem; a null block (no claim) is not shown (V4).</summary>
    /// <summary>The worker-health lines alone: what the Refresh announcement compares and reads out.</summary>
    internal static List<string> WorkerHealthLines(BackgroundJobsWorkerHealth? health) =>
        [.. WorkerHealthProblems(health).Select(p => p.Text)];

    /// <summary>The Overview's "Need attention": what <see cref="JobsNeedingAttention"/> counts, or 0 before the overview.</summary>
    private int AttentionCount => _overview is { } overview ? JobsNeedingAttention(overview) : 0;

    /// <summary>
    /// The jobs behind the Attention lines: those Failing, Not ticking, Held or Overdue, and those a worker-health problem
    /// holds. A job held by its worker problem counts once, though it has two lines; the Refresh announcement uses the
    /// same count, so the tile and "{n} jobs need attention" agree (architecture and frontend reviews on PR #700).
    /// </summary>
    internal static int JobsNeedingAttention(BackgroundJobsOverview overview) =>
        overview.Jobs.Where(j => AttentionHealths.Contains(j.Health)).Select(j => j.JobType)
            .Concat(WorkerHealthProblems(overview.WorkerHealth).Select(p => p.Job))
            .Distinct()
            .Count();

    private IReadOnlyList<RunningJobRun> RunningOf(JobType job) =>
        _overview is { } overview ? [.. overview.Running.Where(r => r.JobType == job)] : [];

    private IReadOnlyList<string> WorkerHealthOf(JobType job) =>
        _overview is { } overview ? [.. WorkerHealthProblems(overview.WorkerHealth).Where(p => p.Job == job).Select(p => p.Text)] : [];

    /// <summary>
    /// One row per job whose health needs attention, worded with absolute times so it never reads stale (F17), then one
    /// per worker-health problem with the job it holds.
    /// </summary>
    private IReadOnlyCollection<PageHeaderProblem>? Problems => _overview?.Jobs
        .Where(j => AttentionHealths.Contains(j.Health))
        .Select(j => new PageHeaderProblem
        {
            Severity = j.Health is JobHealth.Failing or JobHealth.NotTicking ? PageHeaderSeverity.Error : PageHeaderSeverity.Warning,
            Message = ProblemText(j),
            ViewLabel = $"Show {JobOf(j.JobType).Lower} runs",
            OnView = EventCallback.Factory.Create(this, () => ShowRuns(j.JobType)),
        })
        .Concat(WorkerHealthProblems(_overview.WorkerHealth).Select(p => new PageHeaderProblem
        {
            // A worker-health problem, after the jobs': the job it holds is named, and its runs are one click away.
            Severity = PageHeaderSeverity.Warning,
            Message = p.Text,
            ViewLabel = $"Show {JobOf(p.Job).Lower} runs",
            OnView = EventCallback.Factory.Create(this, () => ShowRuns(p.Job)),
        }))
        .ToList();

    internal static string ProblemText(BackgroundJobSummary job)
    {
        var name = JobOf(job.JobType).Name;
        return job.Health switch
        {
            JobHealth.Failing => $"{name}’s last run failed{((job.LastRun is { } last ? last.FinishedAtUtc ?? last.StartedAtUtc : job.LastHeartbeatAtUtc) is { } failedAt ? $" at {RunTime.Clock(failedAt)}" : string.Empty)}.",
            JobHealth.NotTicking => $"{name} is not ticking. Last heartbeat {(job.LastHeartbeatAtUtc is { } beat ? RunTime.Clock(beat) : "never")}.",
            JobHealth.Held => HeldOf(job.HeldReason) is { } reason
                ? $"{name} is held: {reason}{(job.HeldUntilUtc is { } until ? $" until {RunTime.Clock(until)}" : string.Empty)}."
                : $"{name} is held.",
            JobHealth.Overdue => $"{name} is overdue. {(job.LastRun is { } run ? $"Last work done {RunTime.Full(run.StartedAtUtc)}" : "It has done no work yet")}.",
            _ => name,
        };
    }

    // ── The jobs table ─────────────────────────────────────────────────────────────────────────────

    private IReadOnlyList<BackgroundJobSummary> JobRows => _overview?.Jobs ?? [];

    /// <summary>"Show {job} runs" / a row's Show runs: the run history, filtered to that job (X5, F18).</summary>
    private void ShowRuns(JobType job) => Navigation.NavigateTo(BackgroundJobRuns.RouteFor(job));

    private static int HealthRank(BackgroundJobSummary j) => RankIn(HealthOrder, j.Health);

    private static int RankIn<T>(IReadOnlyList<T> order, T value)
    {
        for (var i = 0; i < order.Count; i++)
        {
            if (EqualityComparer<T>.Default.Equals(order[i], value))
            {
                return i;
            }
        }
        return int.MaxValue;
    }

    private IReadOnlyList<OdsRecordColumn<BackgroundJobSummary>> JobColumns =>
    [
        new() { Key = "job", HeaderText = "Job", Sortable = true, SortType = OdsSortType.Text, SortValue = j => JobOf(j.JobType).Name, Cell = JobNameCell },
        new() { Key = "health", HeaderText = "Health", Sortable = true, SortType = OdsSortType.Status, SortValue = j => HealthRank(j), Cell = HealthCell },
        new()
        {
            Key = "lastWork", HeaderText = "Last work done", Sortable = true, SortType = OdsSortType.Date,
            SortValue = j => j.LastRun is { } last ? last.FinishedAtUtc ?? last.StartedAtUtc : null, Cell = LastWorkCell,
        },
        new() { Key = "next", HeaderText = "Next", Cell = (j, _) => b => b.AddContent(0, NextLine(j)) },
        new()
        {
            Key = "last24h", HeaderText = "24 h",
            Cell = (j, _) => b => b.AddContent(0, $"{Plural(j.Totals.Last24h.Runs, "run", "runs")} · {Count(j.Totals.Last24h.Failed)} failed"),
        },
    ];

    /// <summary>
    /// A row's actions: Run now — the job's Run item under the header menu's rules, so absent where the menu has none —
    /// and Show runs. An unavailable Run now is kept and names its state ("Run now — available 10:52"), as the menu item
    /// does; OdsMenuItem omits a Disabled item, so choosing it says when the job can run instead.
    /// </summary>
    internal IReadOnlyList<OdsMenuItem> JobActions(BackgroundJobSummary job, OdsRecordActionContext _)
    {
        var items = new List<OdsMenuItem>(2);
        if (RunItemFor(job.JobType) is { } run)
        {
            var visual = JobOf(job.JobType);
            var label = _inFlight.Contains(job.JobType)
                ? $"Starting {visual.Lower}…"
                : run.Disabled && job.ManualRunAvailableAtUtc is { } at ? $"Run now — available {RunTime.Clock(at)}" : "Run now";
            items.Add(new OdsMenuItem
            {
                Icon = "play_arrow",
                Label = label,
                AriaLabel = $"{label} — {visual.Name}",
                OnClick = EventCallback.Factory.Create(this, () =>
                {
                    if (run.Disabled)
                    {
                        SayUnavailable(job);
                    }
                    else
                    {
                        Detach(() => RunNowAsync(job.JobType));
                    }
                }),
            });
        }

        items.Add(new OdsMenuItem
        {
            Icon = "manage_search",
            Label = "Show runs",
            AriaLabel = $"Show runs — {JobOf(job.JobType).Name}",
            OnClick = EventCallback.Factory.Create(this, () => ShowRuns(job.JobType)),
        });
        return items;
    }

    private void SayUnavailable(BackgroundJobSummary job)
    {
        var name = JobOf(job.JobType).Name;
        _announce.Say(_inFlight.Contains(job.JobType)
            ? $"{name} is starting."
            : job.ManualRunAvailableAtUtc is { } at ? $"{name} can run again at {RunTime.Clock(at)}." : $"{name} can’t run right now.");
    }

    // ── Run now ────────────────────────────────────────────────────────────────────────────────────

    internal sealed record RunItem(JobType Job, string Label, string? MenuIcon, bool Disabled);

    /// <summary>
    /// The header menu's Run items (§3.5, F7, FS5): built from the presentation map, so they exist while the overview
    /// loads or has failed; once it has loaded, a job the caller cannot run is not rendered, one in cooldown or in
    /// flight is disabled and says why. The coarse gate is system-settings.update; the per-job decision is the server's
    /// <c>canRunNow</c> — the client holds no claim list.
    /// </summary>
    internal IReadOnlyList<RunItem> RunItems
    {
        get
        {
            return [.. BackgroundJobPresentation.Jobs.Select(RunItemFor).OfType<RunItem>()];
        }
    }

    /// <summary>One job's Run item, or <c>null</c> where it has none (see <see cref="RunItems"/>).</summary>
    internal RunItem? RunItemFor(JobType job)
    {
        if (!_canRun)
        {
            return null;
        }

        var visual = JobOf(job);
        // A job with no Run label has no manual run at all (the file-analysis queue, issue #444).
        if (visual.RunLabel is null)
        {
            return null;
        }

        var summary = SummaryOf(job);
        if (_overview is not null && summary is not { CanRunNow: true })
        {
            return null;
        }

        if (_inFlight.Contains(job))
        {
            return new RunItem(job, $"Starting {visual.Lower}…", visual.MenuIcon, true);
        }

        return summary?.ManualRunAvailableAtUtc is { } at && DateTime.SpecifyKind(at, DateTimeKind.Utc) > Time.GetUtcNow().UtcDateTime
            ? new RunItem(job, $"{visual.RunLabel} — available {RunTime.Clock(at)}", visual.MenuIcon, true)
            : new RunItem(job, visual.RunLabel!, visual.MenuIcon, false);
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

    internal async Task RunNowAsync(JobType job)
    {
        if (!JobVisuals.ContainsKey(job) || !_inFlight.Add(job))
        {
            return;
        }

        var visual = JobOf(job);
        _announce.Say($"Starting {visual.Lower} run…");
        StateHasChanged();

        ApiResult<JobRunStarted> result;
        try
        {
            result = await Api.RunNowAsync(job, _lifetime.Token);
        }
        finally
        {
            _inFlight.Remove(job);
        }

        if (_lifetime.IsCancellationRequested)
        {
            return;
        }

        var outcome = JobRunOutcome.Describe(job, result);
        if (outcome.Success)
        {
            _toasts?.Push(OdsToastSeverity.Success, outcome.Text);
            _announce.Say(outcome.Text);
            if (outcome.FollowRunId is { } runId)
            {
                StartFollowing(job, runId);
            }

            await ReloadAsync();
        }
        else
        {
            _toasts?.Push(OdsToastSeverity.Error, outcome.Text);
            _announce.Alert(outcome.Text);
            StateHasChanged();
        }
    }

    // The overview and the news status, re-read.
    private Task ReloadAsync() => Task.WhenAll(LoadOverviewAsync(), LoadNewsStatusAsync());

    private async Task LoadNewsStatusAsync()
    {
        if (!_canReadNewsStatus)
        {
            return;
        }

        var result = await News.GetStatusAsync(_lifetime.Token);
        if (result.IsSuccess)
        {
            _newsStatus = result.Value;
            StateHasChanged();
        }
    }

    private async Task RefreshAsync()
    {
        _announce.Say("Background jobs refreshed", AnnouncementKind.Refresh);
        await Task.WhenAll(LoadOverviewAsync(announceChanges: true), LoadNewsStatusAsync());
    }

    // ── Follow ─────────────────────────────────────────────────────────────────────────────────────

    internal sealed class FollowedRun(JobType job, Guid runId, CancellationToken lifetime)
    {
        public JobType Job { get; } = job;

        public Guid RunId { get; } = runId;

        public CancellationTokenSource Cancellation { get; } = CancellationTokenSource.CreateLinkedTokenSource(lifetime);

        public string StopId => $"bgj-stop-{RunId:N}";
    }

    internal IReadOnlyList<FollowedRun> Follows => _follows;

    /// <summary>Test seam: the page's announcement policy, whose <c>Requested</c> log a page test reads.</summary>
    internal JobRunAnnouncements Announcements => _announce;

    /// <summary>The follower's wait between reads; <c>null</c> in the app. A page test steps follows through it.</summary>
    internal Func<TimeSpan, CancellationToken, Task>? FollowDelay { get; set; }

    private void StartFollowing(JobType job, Guid runId)
    {
        if (_follows.Any(f => f.RunId == runId))
        {
            return;
        }

        var follow = new FollowedRun(job, runId, _lifetime.Token);
        _follows.Add(follow);
        _ = FollowAsync(follow);
    }

    private async Task FollowAsync(FollowedRun follow)
    {
        // A tick changes nothing on screen: the run history is another page, and the job's row changes when the follow
        // ends and the overview is re-read.
        var result = await JobRunFollower.FollowAsync(Api, follow.RunId, Time, _ => Task.CompletedTask, follow.Cancellation.Token, FollowDelay);
        if (result.End == FollowEnd.Stopped || _lifetime.IsCancellationRequested)
        {
            return;
        }

        await InvokeAsync(async () =>
        {
            var lower = JobOf(follow.Job).Lower;
            await RemoveFollowAsync(follow);
            switch (result.End)
            {
                case FollowEnd.Finished:
                    _announce.Say($"{JobOf(follow.Job).Name} run {StatusSentenceOf(result.Last!.Status)}");
                    await ReloadAsync();
                    break;
                case FollowEnd.Cap:
                    _announce.Say($"{JobOf(follow.Job).Name} is still running. Select Refresh to check again.");
                    break;
                default:
                    _announce.Say($"Stopped following {lower} run. Select Refresh to check again.");
                    break;
            }
        });
    }

    private async Task StopFollowingAsync(FollowedRun follow)
    {
        follow.Cancellation.Cancel();
        await RemoveFollowAsync(follow);
        _announce.Say($"Stopped following {JobOf(follow.Job).Lower} run.");
    }

    // When the removed line held focus, focus moves to the next remaining Stop button, else to the heading (A4).
    private async Task RemoveFollowAsync(FollowedRun follow)
    {
        var index = _follows.IndexOf(follow);
        if (index < 0)
        {
            return;
        }

        string? active = null;
        try
        {
            active = await Js.InvokeAsync<string?>("odsActiveElementId");
        }
        catch (JSException)
        {
        }

        _follows.RemoveAt(index);
        follow.Cancellation.Dispose();
        if (active == follow.StopId)
        {
            _focusAfterRender = _follows.Count == 0 ? JobsHeadingId : _follows[Math.Min(index, _follows.Count - 1)].StopId;
        }

        StateHasChanged();
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _cooldownTimer?.Dispose();
        foreach (var follow in _follows)
        {
            follow.Cancellation.Dispose();
        }

        _overviewLoader.Dispose();
        _announce?.Dispose();
        _lifetime.Dispose();
    }
}
