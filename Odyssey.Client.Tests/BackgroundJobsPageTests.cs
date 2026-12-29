using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages;
using Odyssey.Client.Pages.JobRuns;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Journal;
using Xunit;
using Odyssey.Client.Pages.Admin;

namespace Odyssey.Client.Tests;

/// <summary>
/// The Background jobs page rendered (issue #410 §11): regions, the jobs table (one expandable row per job, with Run now
/// and Show runs), Run items per <c>canRunNow</c>, Run now with its follow, Refresh, and the news status. The run
/// history is its own page: BackgroundJobRunsPageTests.
/// </summary>
public class BackgroundJobsPageTests
{
    static BackgroundJobsPageTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly DateTimeOffset Now = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    private static readonly string[] Admin = [PermissionClaims.SystemSettingsRead, PermissionClaims.SystemSettingsUpdate];

    private static BackgroundJobSummary Job(JobType type, Action<BackgroundJobSummary>? edit = null)
    {
        var job = new BackgroundJobSummary
        {
            JobType = type,
            Health = JobHealth.Healthy,
            CanRunNow = true,
            CanReadDetail = true,
            NotTickingAfterSeconds = 300,
            LastRun = new JobRunReference { Id = Guid.NewGuid(), Status = JobRunStatus.Succeeded, StartedAtUtc = Now.UtcDateTime.AddMinutes(-12), FinishedAtUtc = Now.UtcDateTime.AddMinutes(-11) },
        };
        edit?.Invoke(job);
        return job;
    }

    private static BackgroundJobsOverview Overview(params BackgroundJobSummary[] jobs) => new()
    {
        GeneratedAtUtc = Now.UtcDateTime,
        Jobs = jobs.Length > 0 ? [.. jobs] : [.. BackgroundJobPresentation.Jobs.Select(t => Job(t))],
    };

    private sealed class Fixture(BunitContext ctx, Mock<IBackgroundJobsApiClient> api, FakeTimeProvider time, BackgroundJobsOverview overview)
        : IAsyncDisposable
    {
        public BunitContext Ctx { get; } = ctx;

        public Mock<IBackgroundJobsApiClient> Api { get; } = api;

        public FakeTimeProvider Time { get; } = time;

        /// <summary>The overview the fixture answers with, unless a test replaces the setup.</summary>
        public BackgroundJobsOverview Overview { get; } = overview;

        public IRenderedComponent<MudPopoverProvider> Popover { get; set; } = default!;

        public ValueTask DisposeAsync() => Ctx.DisposeAsync();
    }

    private static Fixture NewFixture(BackgroundJobsOverview? overview = null, string[]? claims = null, Mock<INewsApiClient>? news = null)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var time = new FakeTimeProvider(Now);
        time.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo"));
        ctx.Services.AddSingleton<TimeProvider>(time);

        var answer = overview ?? Overview();
        var api = new Mock<IBackgroundJobsApiClient>();
        api.Setup(a => a.GetOverviewAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<BackgroundJobsOverview>.Success(answer, HttpStatusCode.OK));
        ctx.Services.AddSingleton(api.Object);
        ctx.Services.AddSingleton((news ?? new Mock<INewsApiClient>()).Object);
        ctx.Services.AddSingleton<AuthenticationStateProvider>(new SignedInWith(claims ?? Admin));

        var fixture = new Fixture(ctx, api, time, answer);
        fixture.Popover = ctx.Render<MudPopoverProvider>();
        return fixture;
    }

    private static IRenderedComponent<BackgroundJobsPage> Render(Fixture f)
    {
        var cut = f.Ctx.Render<BackgroundJobsPage>();
        cut.WaitForAssertion(() => f.Api.Verify(a => a.GetOverviewAsync(It.IsAny<CancellationToken>()), Times.AtLeastOnce()));
        return cut;
    }

    private static IReadOnlyList<AngleSharp.Dom.IElement> OpenMenu(Fixture f, IRenderedComponent<BackgroundJobsPage> cut)
    {
        cut.Find("button[aria-label='More actions']").Click();
        f.Popover.WaitForAssertion(() => Assert.Contains("Refresh", f.Popover.Markup));
        return f.Popover.FindAll(".mud-menu-item");
    }

    /// <summary>The jobs table's rows, one per job, excluding expanded detail rows.</summary>
    private static int JobRowCount(IRenderedComponent<BackgroundJobsPage> cut) =>
        cut.FindAll("table[aria-label='Jobs'] tbody tr:not(.odc-rec-detail-row) .bgj-job-name").Count;

    /// <summary>
    /// Steps a follow one read at a time through the page's follower seam: each wait blocks until the test releases
    /// it, so a test decides exactly when a tick happens instead of racing a timer. With <see cref="Time"/> set, each
    /// released wait also advances the fake clock by the interval (the 3-minute cap needs it).
    /// </summary>
    private sealed class FollowSteps
    {
        private readonly SemaphoreSlim gate = new(0);

        public FakeTimeProvider? Time { get; init; }

        public async Task Delay(TimeSpan span, CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            Time?.Advance(span);
        }

        public void Step(int count = 1) => gate.Release(count);
    }

    /// <summary>
    /// Waits for the renderer's current work item to finish. A follow's end removes its line (a render, which is what
    /// WaitForAssertion re-checks on) and THEN announces, in the same work item, so the announcement is asserted only
    /// once that item has run — not on a render that happened before it.
    /// </summary>
    private static Task Settled(IRenderedComponent<BackgroundJobsPage> cut) => cut.InvokeAsync(() => { });

    private static List<string?> FocusCalls(Fixture f) =>
        [.. f.Ctx.JSInterop.Invocations.Where(i => i.Identifier == "odsFocusById").Select(i => i.Arguments[0] as string)];

    private static void Starts(Fixture f, JobType job, Guid runId) =>
        f.Api.Setup(a => a.RunNowAsync(job, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<JobRunStarted>.Success(new JobRunStarted { Id = runId }, HttpStatusCode.Accepted));

    private static ApiResult<JobRunDetail> Detail(Guid id, JobType job, JobRunStatus status, int processed = 4) =>
        ApiResult<JobRunDetail>.Success(new WeatherJobRunDetail
        {
            Id = id,
            JobType = job,
            Status = status,
            StartedAtUtc = Now.UtcDateTime.AddMinutes(-30),
            ItemsProcessed = processed,
            PointsAttempted = processed,
        }, HttpStatusCode.OK);

    private static async Task<IRenderedComponent<BackgroundJobsPage>> RenderLoaded(Fixture f, FollowSteps? steps = null, int? rows = null)
    {
        var cut = Render(f);
        cut.WaitForAssertion(() => Assert.Equal(rows ?? BackgroundJobPresentation.Jobs.Count, JobRowCount(cut)));
        if (steps is not null)
        {
            await cut.InvokeAsync(() => cut.Instance.FollowDelay = steps.Delay);
        }

        return cut;
    }

    // ── The page: regions and the jobs table (design system: one RecordTable row per job) ──────────

    [Fact]
    public async Task The_page_has_its_labelled_regions_a_jobs_table_and_attention_only_with_a_problem()
    {
        await using var f = NewFixture();
        var cut = await RenderLoaded(f);

        Assert.NotNull(cut.Find("section[aria-label='Overview']"));
        Assert.Empty(cut.FindAll("section[aria-label='Search']"));
        Assert.Equal(["Jobs"], cut.FindAll("h2.bgj-h2").Select(h => h.TextContent.Trim()));
        // The Overview is a glance: three tiles, and the totals live on the run history.
        Assert.Equal(["Jobs", "Need attention", "Working"], OverviewTiles(cut).Select(t => t.Label));
        Assert.Equal([$"{BackgroundJobPresentation.Jobs.Count}", "0", "0"], OverviewTiles(cut).Select(t => t.Value));
        Assert.Equal("-1", cut.Find($"#{BackgroundJobsPage.JobsHeadingId}").GetAttribute("tabindex"));
        Assert.NotNull(cut.Find("table[aria-label='Jobs']"));
        Assert.Empty(cut.FindAll("table[aria-label='Run history']"));
        Assert.DoesNotContain("Attention", cut.Markup);
        Assert.DoesNotContain("Nothing is working right now.", cut.Markup);
        Assert.DoesNotContain("Runs · 24 h", cut.Markup);
        // The run took a minute, so Last work done shows its span rather than the one time it finished.
        Assert.Contains($"{RunTime.Full(Now.UtcDateTime.AddMinutes(-12))} – {RunTime.Clock(Now.UtcDateTime.AddMinutes(-11))}", cut.Markup);
        Assert.Contains("11 minutes ago", cut.Markup);
    }

    [Fact]
    public async Task Each_job_row_shows_job_health_last_work_next_and_24_h()
    {
        await using var f = NewFixture(Overview(
            Job(JobType.Weather, j =>
            {
                j.Health = JobHealth.Failing;
                j.IsActive = true;
                j.CheckIntervalSeconds = 30;
                j.Totals = new JobRunTotals { Last24h = new JobRunTotalsWindow { Runs = 3, Failed = 1 } };
            })));
        var cut = await RenderLoaded(f, rows: 1);

        Assert.Equal(["Job", "Health", "Last work done", "Next", "24 h", "Actions"],
            cut.FindAll("table[aria-label='Jobs'] thead th")
                .Select(th => (th.QuerySelector("button > span") ?? th).TextContent.Trim()).Where(t => t.Length > 0));
        var cells = cut.Find("table[aria-label='Jobs'] tbody tr").Children.Select(c => c.TextContent.Trim()).ToList();
        Assert.Contains(cells, c => c.Contains("Weather"));
        Assert.Contains(cells, c => c.Contains("Failing") && c.Contains("Working"));
        Assert.Contains(cells, c => c.StartsWith("Succeeded · 11 minutes ago", StringComparison.Ordinal));
        Assert.Contains(cells, c => c == BackgroundJobPresentation.NextLine(f.Overview.Jobs[0]));
        Assert.Contains(cells, c => c == "3 runs · 1 failed");
    }

    [Fact]
    public async Task Expanding_a_job_opens_its_detail_from_the_overview_without_a_request()
    {
        await using var f = NewFixture();
        var cut = await RenderLoaded(f);

        cut.Find("button[aria-label='Show details for Weather']").Click();

        var expanded = cut.Find("button[aria-label='Hide details for Weather']");
        var group = cut.Find($"#{expanded.GetAttribute("aria-controls")}");
        Assert.Equal("Details for Weather", group.GetAttribute("aria-label"));
        Assert.Equal(["Last work done", "Last success", "Last checked", "Next", "24 h"],
            group.QuerySelectorAll(".odc-meta-tile-label").Select(l => l.TextContent.Trim()));
        Assert.NotNull(group.QuerySelector(".bgj-tile-chips"));
        f.Api.Verify(a => a.GetRunAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        f.Api.Verify(a => a.ListRunsAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<JobRunsFilter?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task The_health_header_sorts_the_jobs_that_need_attention_first()
    {
        await using var f = NewFixture(Overview(
            Job(JobType.ExchangeRateSync), Job(JobType.Weather, j => j.Health = JobHealth.Idle),
            Job(JobType.FileStorageMaintenance, j => j.Health = JobHealth.NotTicking), Job(JobType.PhotoThumbnails, j => j.Health = JobHealth.Overdue)));
        var cut = await RenderLoaded(f, rows: 4);
        Assert.Equal(["Exchange-rate sync", "Weather", "File-storage maintenance", "Photo thumbnails"], JobNames(cut));

        cut.FindAll("table[aria-label='Jobs'] thead th button").Single(b => b.TextContent.Contains("Health")).Click();

        cut.WaitForAssertion(() => Assert.Equal(["File-storage maintenance", "Photo thumbnails", "Exchange-rate sync", "Weather"], JobNames(cut)));
    }

    [Fact]
    public async Task The_job_header_sorts_the_jobs_by_name_a_to_z_first()
    {
        await using var f = NewFixture(Overview(
            Job(JobType.PhotoThumbnails), Job(JobType.Weather), Job(JobType.FileStorageMaintenance), Job(JobType.ExchangeRateSync)));
        var cut = await RenderLoaded(f, rows: 4);
        Assert.Equal(["Photo thumbnails", "Weather", "File-storage maintenance", "Exchange-rate sync"], JobNames(cut));

        SortBy(cut, "Job");

        cut.WaitForAssertion(() => Assert.Equal(["Exchange-rate sync", "File-storage maintenance", "Photo thumbnails", "Weather"], JobNames(cut)));
    }

    [Fact]
    public async Task The_last_work_header_sorts_newest_first_and_puts_a_job_that_never_ran_at_one_end()
    {
        await using var f = NewFixture(Overview(
            Job(JobType.ExchangeRateSync, j => j.LastRun!.FinishedAtUtc = Now.UtcDateTime.AddMinutes(-5)),
            Job(JobType.Weather, j => j.LastRun = null),
            Job(JobType.FileStorageMaintenance, j => j.LastRun!.FinishedAtUtc = Now.UtcDateTime.AddHours(-3)),
            Job(JobType.PhotoThumbnails, j => { j.LastRun!.FinishedAtUtc = null; j.LastRun.StartedAtUtc = Now.UtcDateTime.AddMinutes(-30); })));
        var cut = await RenderLoaded(f, rows: 4);

        SortBy(cut, "Last work done");

        cut.WaitForAssertion(() =>
        {
            var ran = JobNames(cut).Where(n => n != "Weather").ToList();
            Assert.Equal(["Exchange-rate sync", "Photo thumbnails", "File-storage maintenance"], ran);
            Assert.Contains(JobNames(cut).IndexOf("Weather"), new[] { 0, 3 });
        });
    }

    private static void SortBy(IRenderedComponent<BackgroundJobsPage> cut, string header) =>
        cut.FindAll("table[aria-label='Jobs'] thead th button").Single(b => b.TextContent.Contains(header, StringComparison.Ordinal)).Click();

    private static List<string> JobNames(IRenderedComponent<BackgroundJobsPage> cut) =>
        [.. cut.FindAll("table[aria-label='Jobs'] tbody tr:not(.odc-rec-detail-row) .bgj-job-name > span:last-child").Select(n => n.TextContent.Trim())];

    // ── Row actions: Run now and Show runs ─────────────────────────────────────────────────────────

    private static IReadOnlyList<AngleSharp.Dom.IElement> OpenRowMenu(Fixture f, IRenderedComponent<BackgroundJobsPage> cut, string job)
    {
        var row = cut.FindAll("table[aria-label='Jobs'] tbody tr:not(.odc-rec-detail-row)").Single(r => r.TextContent.Contains(job, StringComparison.Ordinal));
        row.QuerySelector("button[aria-label^='Actions for']")!.Click();
        f.Popover.WaitForAssertion(() => Assert.Contains("Show runs", f.Popover.Markup));
        return f.Popover.FindAll(".mud-menu-item");
    }

    [Fact]
    public async Task A_rows_run_now_starts_that_job_and_show_runs_opens_the_run_history_filtered_to_it()
    {
        var runId = Guid.NewGuid();
        await using var f = NewFixture();
        Starts(f, JobType.Weather, runId);
        var cut = await RenderLoaded(f);

        var items = OpenRowMenu(f, cut, "Weather");
        Assert.Equal(2, items.Count);
        Assert.Contains("Run now", items[0].TextContent);
        Assert.Contains("Show runs", items[1].TextContent);
        await items[0].ClickAsync(new());

        cut.WaitForAssertion(() => f.Api.Verify(a => a.RunNowAsync(JobType.Weather, It.IsAny<CancellationToken>()), Times.Once));
        cut.WaitForAssertion(() => Assert.Contains("Stop following weather run", cut.Markup));

        var show = OpenRowMenu(f, cut, "Weather").Single(i => i.TextContent.Contains("Show runs"));
        await show.ClickAsync(new());

        var nav = f.Ctx.Services.GetRequiredService<NavigationManager>();
        cut.WaitForAssertion(() => Assert.EndsWith("/background-job-runs?job=Weather", nav.Uri));
    }

    [Fact]
    public async Task A_row_in_cooldown_names_when_and_choosing_it_runs_nothing()
    {
        var at = Now.UtcDateTime.AddMinutes(52);
        await using var f = NewFixture(Overview(Job(JobType.Weather, j => j.ManualRunAvailableAtUtc = at)));
        var cut = await RenderLoaded(f, rows: 1);

        var run = OpenRowMenu(f, cut, "Weather").Single(i => i.TextContent.Contains("Run now"));
        Assert.Contains($"Run now — available {RunTime.Clock(at)}", run.TextContent);
        await run.ClickAsync(new());

        cut.WaitForAssertion(() => Assert.Contains($"Weather can run again at {RunTime.Clock(at)}.", cut.Instance.Announcements.Requested));
        f.Api.Verify(a => a.RunNowAsync(It.IsAny<JobType>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_queue_job_and_a_reader_without_update_get_show_runs_alone()
    {
        await using var f = NewFixture();
        var cut = await RenderLoaded(f);
        Assert.Equal(["Show runs"], cut.Instance.JobActions(f.Overview.Jobs.Single(j => j.JobType == JobType.FileAnalysis), default!).Select(i => i.Label));

        await using var reader = NewFixture(claims: [PermissionClaims.SystemSettingsRead]);
        var plain = await RenderLoaded(reader);
        Assert.All(reader.Overview.Jobs, j => Assert.Equal(["Show runs"], plain.Instance.JobActions(j, default!).Select(i => i.Label)));
    }

    // ── Attention and totals (AC 1, 2, 15) ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_failing_job_raises_attention_with_a_show_runs_button()
    {
        await using var f = NewFixture(Overview(
            Job(JobType.ExchangeRateSync, j => j.Health = JobHealth.Failing),
            Job(JobType.Weather), Job(JobType.FileStorageMaintenance), Job(JobType.PhotoThumbnails)));
        var cut = Render(f);

        cut.WaitForAssertion(() => Assert.Contains("Attention", cut.Markup));
        Assert.Contains($"Exchange-rate sync’s last run failed at {RunTime.Clock(Now.UtcDateTime.AddMinutes(-11))}.", cut.Markup);
        Assert.Contains("Show exchange-rate sync runs", cut.Markup);
    }

    [Fact]
    public async Task Show_job_runs_opens_the_run_history_filtered_to_that_job()
    {
        await using var f = NewFixture(Overview([.. BackgroundJobPresentation.Jobs.Select(t =>
            Job(t, j => j.Health = t == JobType.Weather ? JobHealth.Failing : j.Health))]));
        var cut = await RenderLoaded(f);

        cut.FindAll("button.alert-fix").Single(b => b.TextContent.Contains("Show weather runs")).Click();

        var nav = f.Ctx.Services.GetRequiredService<NavigationManager>();
        cut.WaitForAssertion(() => Assert.EndsWith("/background-job-runs?job=Weather", nav.Uri));
    }

    private static List<(string Label, string Value)> OverviewTiles(IRenderedComponent<BackgroundJobsPage> cut) =>
        [.. cut.FindAll("section[aria-label='Overview'] .odc-infotile").Select(t =>
            (t.QuerySelector(".odc-infotile-k")!.TextContent.Trim(), t.QuerySelector(".odc-infotile-v")!.TextContent.Trim()))];

    [Fact]
    public async Task A_run_in_progress_shows_in_its_jobs_row_and_counts_as_working()
    {
        var overview = Overview(Job(JobType.ExchangeRateSync), Job(JobType.Weather, j => j.IsActive = true));
        overview.Running = [new RunningJobRun { Id = Guid.NewGuid(), JobType = JobType.Weather, Trigger = JobRunTrigger.Manual, StartedAtUtc = Now.UtcDateTime.AddMinutes(-8) }];
        await using var f = NewFixture(overview);
        var cut = await RenderLoaded(f, rows: 2);

        Assert.Equal("1", OverviewTiles(cut).Single(t => t.Label == "Working").Value);
        cut.Find("button[aria-label='Show details for Weather']").Click();
        var running = cut.Find(".bgj-job-detail ul[aria-label='Working now']");
        Assert.Equal($"Manual run · started {RunTime.Clock(Now.UtcDateTime.AddMinutes(-8))} (8 minutes ago)", running.TextContent.Trim());

        cut.Find("button[aria-label='Show details for Exchange-rate sync']").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".bgj-job-detail").Count));
        Assert.Single(cut.FindAll("ul[aria-label='Working now']"));
    }

    [Fact]
    public async Task A_thumbnail_worker_problem_is_an_alert_in_the_photo_thumbnails_row()
    {
        var overview = Overview(Job(JobType.FileStorageMaintenance), Job(JobType.PhotoThumbnails));
        overview.WorkerHealth = new BackgroundJobsWorkerHealth { Thumbnails = new ThumbnailWorkerHealth { State = ThumbnailWorkerState.PolicyFailed } };
        await using var f = NewFixture(overview);
        var cut = await RenderLoaded(f, rows: 2);
        const string line = "Photo thumbnails are stopped: the image decoder failed its security check.";

        Assert.Contains(cut.FindAll(".alert-body"), b => b.TextContent.Contains(line, StringComparison.Ordinal));
        Assert.Contains(cut.FindAll("button.alert-fix"), b => b.TextContent.Contains("Show photo thumbnails runs", StringComparison.Ordinal));

        cut.Find("button[aria-label='Show details for File-storage maintenance']").Click();
        cut.Find("button[aria-label='Show details for Photo thumbnails']").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".bgj-job-detail").Count));
        var alert = Assert.Single(cut.FindAll(".bgj-job-detail .mud-alert"));
        Assert.Contains(line, alert.TextContent, StringComparison.Ordinal);
        Assert.Contains("Photo thumbnails", alert.Closest("tr")!.PreviousElementSibling!.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_job_held_by_its_worker_problem_counts_once_in_need_attention()
    {
        var overview = Overview(Job(JobType.FileStorageMaintenance, j => j.Health = JobHealth.Held), Job(JobType.Weather, j => j.Health = JobHealth.Failing));
        overview.WorkerHealth = new BackgroundJobsWorkerHealth { FileStorage = new FileStorageWorkerHealth { FailingWorkers = 1, FailingChecks = ["V3"] } };
        await using var f = NewFixture(overview);
        var cut = await RenderLoaded(f, rows: 2);

        Assert.Equal("2", OverviewTiles(cut).Single(t => t.Label == "Need attention").Value);
        Assert.Equal(2, BackgroundJobsPage.JobsNeedingAttention(overview));
    }

    [Fact]
    public async Task A_worker_health_problem_is_an_attention_line_and_an_alert_in_its_jobs_row()
    {
        var overview = Overview(Job(JobType.FileStorageMaintenance), Job(JobType.PhotoThumbnails), Job(JobType.Weather));
        overview.WorkerHealth = new BackgroundJobsWorkerHealth { FileStorage = new FileStorageWorkerHealth { FailingWorkers = 2, FailingChecks = ["V3"] } };
        await using var f = NewFixture(overview);
        var cut = await RenderLoaded(f, rows: 3);
        const string line = "2 workers can’t verify file storage (V3). File-storage maintenance is held on them.";

        Assert.Contains(cut.FindAll(".alert-body"), b => b.TextContent.Contains(line, StringComparison.Ordinal));
        cut.FindAll("button.alert-fix").Single(b => b.TextContent.Contains("Show file-storage maintenance runs")).Click();
        var nav = f.Ctx.Services.GetRequiredService<NavigationManager>();
        cut.WaitForAssertion(() => Assert.EndsWith("/background-job-runs?job=FileStorageMaintenance", nav.Uri));
        nav.NavigateTo("background-jobs");
        Assert.Equal("1", OverviewTiles(cut).Single(t => t.Label == "Need attention").Value);

        cut.Find("button[aria-label='Show details for File-storage maintenance']").Click();
        cut.Find("button[aria-label='Show details for Photo thumbnails']").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".bgj-job-detail").Count));
        var alert = Assert.Single(cut.FindAll(".bgj-job-detail .mud-alert"));
        Assert.Contains(line, alert.TextContent, StringComparison.Ordinal);
        Assert.Contains("File-storage maintenance", alert.Closest("tr")!.PreviousElementSibling!.TextContent, StringComparison.Ordinal);
    }

    // ── Run items per canRunNow (AC 12) ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Run_items_follow_can_run_now_and_name_their_cooldown()
    {
        await using var f = NewFixture(Overview(
            Job(JobType.ExchangeRateSync),
            Job(JobType.Weather, j => j.CanRunNow = false),
            Job(JobType.FileStorageMaintenance, j => j.ManualRunAvailableAtUtc = Now.UtcDateTime.AddMinutes(52)),
            Job(JobType.PhotoThumbnails),
            Job(JobType.Unknown)));
        var cut = Render(f);
        cut.WaitForAssertion(() => Assert.Equal(5, JobRowCount(cut)));

        var items = OpenMenu(f, cut).Select(i => i.TextContent.Trim()).ToList();

        Assert.Equal(
            ["Run exchange-rate sync", $"Run file-storage maintenance — available {RunTime.Clock(Now.UtcDateTime.AddMinutes(52))}", "Run photo thumbnails", "View run history", "Refresh"],
            items);
        Assert.Contains("Other job", cut.Markup);
        var cooling = f.Popover.FindAll(".mud-menu-item").Single(i => i.TextContent.Contains("available"));
        Assert.True(cooling.HasAttribute("disabled") || cooling.ClassList.Contains("mud-disabled"), cooling.OuterHtml);
    }

    [Fact]
    public async Task Every_run_item_exists_while_the_overview_is_loading()
    {
        await using var f = NewFixture();
        f.Api.Setup(a => a.GetOverviewAsync(It.IsAny<CancellationToken>())).Returns(new TaskCompletionSource<ApiResult<BackgroundJobsOverview>>().Task);
        var cut = Render(f);

        var items = OpenMenu(f, cut).Select(i => i.TextContent.Trim()).ToList();

        Assert.Equal(["Run exchange-rate sync", "Run weather", "Run file-storage maintenance", "Run photo thumbnails", "Run instrument-price sync", "Run news feeds", "Run recurrence keys", "Run podcast audio clean-up", "Run recipe import clean-up", "View run history", "Refresh"], items);
        Assert.Equal("true", cut.Find("section[aria-label='Overview']").GetAttribute("aria-busy"));
    }

    /// <summary>Issue #444: the file-analysis queue has a row but no Run item — it only runs consented analyses.</summary>
    [Fact]
    public async Task The_file_analysis_queue_has_a_row_but_no_run_item()
    {
        await using var f = NewFixture();
        var cut = await RenderLoaded(f);

        Assert.Contains(cut.FindAll(".bgj-job-name"), h => h.TextContent.Contains("File analysis", StringComparison.Ordinal));
        Assert.DoesNotContain(cut.Instance.RunItems, i => i.Job == JobType.FileAnalysis);
    }

    [Fact]
    public async Task A_reader_without_system_settings_update_gets_no_run_items()
    {
        await using var f = NewFixture(claims: [PermissionClaims.SystemSettingsRead]);
        var cut = Render(f);
        cut.WaitForAssertion(() => Assert.Equal(BackgroundJobPresentation.Jobs.Count, JobRowCount(cut)));

        Assert.Equal(["View run history", "Refresh"], OpenMenu(f, cut).Select(i => i.TextContent.Trim()));
    }

    [Fact]
    public async Task A_run_item_in_cooldown_comes_back_on_its_own_when_the_cooldown_passes()
    {
        var available = Now.UtcDateTime.AddMinutes(1);
        await using var f = NewFixture(Overview(
            Job(JobType.ExchangeRateSync), Job(JobType.Weather, j => j.ManualRunAvailableAtUtc = available),
            Job(JobType.FileStorageMaintenance), Job(JobType.PhotoThumbnails),
            Job(JobType.FileAnalysis, j => j.CanRunNow = false), Job(JobType.InstrumentPriceSync),
            Job(JobType.NewsFeedFetch), Job(JobType.RecurrenceKeyBackfill),
            Job(JobType.PodcastAudioDownload, j => j.CanRunNow = false), Job(JobType.PodcastAudioRetention),
            Job(JobType.RecipeImport, j => j.CanRunNow = false), Job(JobType.RecipeImportRetention),
            Job(JobType.NewsArticleExtraction, j => j.CanRunNow = false),
            Job(JobType.ScheduledTransactions, j => j.CanRunNow = false)));
        var cut = await RenderLoaded(f);
        Assert.Contains(cut.Instance.RunItems, i => i.Job == JobType.Weather && i.Disabled);

        await cut.InvokeAsync(() => f.Time.Advance(TimeSpan.FromMinutes(1)));

        cut.WaitForAssertion(() => Assert.Contains(cut.Instance.RunItems, i => i.Job == JobType.Weather && !i.Disabled && i.Label == "Run weather"));
        var items = OpenMenu(f, cut);
        Assert.Contains(items, i => i.TextContent.Trim() == "Run weather");
    }

    // ── Run now and follow (AC 13, 14) ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Run_now_starts_a_follow_with_a_named_stop_button_and_stop_removes_it()
    {
        var runId = Guid.NewGuid();
        await using var f = NewFixture();
        f.Api.Setup(a => a.RunNowAsync(JobType.Weather, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<JobRunStarted>.Success(new JobRunStarted { Id = runId }, HttpStatusCode.Accepted));
        var cut = Render(f);
        cut.WaitForAssertion(() => Assert.Equal(BackgroundJobPresentation.Jobs.Count, JobRowCount(cut)));

        OpenMenu(f, cut).Single(i => i.TextContent.Trim() == "Run weather").Click();

        cut.WaitForAssertion(() => Assert.Contains("Stop following weather run", cut.Markup));
        var group = cut.Find("[role=group][aria-label='Followed runs']");
        Assert.Null(group.GetAttribute("aria-live"));
        Assert.Contains("Weather run started", cut.Find(".bgj-toast-host").TextContent);

        cut.FindAll(".bgj-follow button").Single().Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".bgj-follow")));
        Assert.Empty(cut.Instance.Follows);
    }

    [Fact]
    public async Task A_refused_run_is_an_error_toast_and_never_shows_the_servers_detail()
    {
        await using var f = NewFixture();
        f.Api.Setup(a => a.RunNowAsync(JobType.Weather, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<JobRunStarted>.Failure(HttpStatusCode.Conflict,
                new ApiProblem { Status = 409, Code = JobRunConflictCodes.AlreadyRunning, Detail = "SERVER-DETAIL" }));
        var cut = Render(f);
        cut.WaitForAssertion(() => Assert.Equal(BackgroundJobPresentation.Jobs.Count, JobRowCount(cut)));

        await cut.InvokeAsync(() => cut.Instance.RunNowAsync(JobType.Weather));

        cut.WaitForAssertion(() => Assert.Contains("A weather run is already in progress.", cut.Find(".bgj-toast-host").TextContent));
        Assert.DoesNotContain("SERVER-DETAIL", cut.Markup);
        Assert.Empty(cut.Instance.Follows);
    }

    [Fact]
    public async Task Removing_a_focused_follow_line_moves_focus_to_the_next_stop_button_then_the_heading()
    {
        var weather = Guid.NewGuid();
        var photos = Guid.NewGuid();
        await using var f = NewFixture();
        Starts(f, JobType.Weather, weather);
        Starts(f, JobType.PhotoThumbnails, photos);
        var cut = await RenderLoaded(f, new FollowSteps());
        await cut.InvokeAsync(() => cut.Instance.RunNowAsync(JobType.Weather));
        await cut.InvokeAsync(() => cut.Instance.RunNowAsync(JobType.PhotoThumbnails));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".bgj-follow").Count));
        var (first, second) = (cut.Instance.Follows[0].StopId, cut.Instance.Follows[1].StopId);
        var active = first;
        f.Ctx.JSInterop.Setup<string?>("odsActiveElementId").SetResult(active);

        cut.Find($"#{first}").Click();

        cut.WaitForAssertion(() => Assert.Equal(second, FocusCalls(f).LastOrDefault()));
        await Settled(cut);
        Assert.Single(cut.FindAll(".bgj-follow"));
        Assert.Contains("Stopped following weather run.", cut.Instance.Announcements.Requested);

        f.Ctx.JSInterop.Setup<string?>("odsActiveElementId").SetResult(second);
        cut.Find($"#{second}").Click();

        cut.WaitForAssertion(() => Assert.Equal(BackgroundJobsPage.JobsHeadingId, FocusCalls(f).LastOrDefault()));
        Assert.Empty(cut.FindAll(".bgj-follow"));
    }

    /// <summary>A tick changes nothing on screen; the follow's end re-reads the overview, so the job's row shows the run.</summary>
    [Fact]
    public async Task A_finished_follow_announces_its_outcome_and_re_reads_the_overview()
    {
        var runId = Guid.NewGuid();
        await using var f = NewFixture();
        Starts(f, JobType.Weather, runId);
        var status = JobRunStatus.Running;
        // A tick that finds the run still Running renders nothing, so WaitForAssertion (which re-checks on renders)
        // could miss the read: the test awaits the read itself instead.
        var firstRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Api.Setup(a => a.GetRunAsync(runId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Detail(runId, JobType.Weather, status))
            .Callback(() => firstRead.TrySetResult());
        var steps = new FollowSteps();
        var cut = await RenderLoaded(f, steps);
        await cut.InvokeAsync(() => cut.Instance.RunNowAsync(JobType.Weather));
        cut.WaitForAssertion(() => Assert.Single(cut.Instance.Follows));
        // One read on load, one after the 202.
        cut.WaitForAssertion(() => f.Api.Verify(a => a.GetOverviewAsync(It.IsAny<CancellationToken>()), Times.Exactly(2)));

        steps.Step();
        await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(10));
        f.Api.Verify(a => a.GetRunAsync(runId, It.IsAny<CancellationToken>()), Times.Once);
        f.Api.Verify(a => a.GetOverviewAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));

        status = JobRunStatus.Succeeded;
        steps.Step();

        cut.WaitForAssertion(() => Assert.Empty(cut.Instance.Follows));
        await Settled(cut);
        Assert.Contains("Weather run succeeded", cut.Instance.Announcements.Requested);
        cut.WaitForAssertion(() => f.Api.Verify(a => a.GetOverviewAsync(It.IsAny<CancellationToken>()), Times.Exactly(3)));
    }

    [Fact]
    public async Task A_follow_stopped_by_errors_says_to_refresh()
    {
        var runId = Guid.NewGuid();
        await using var f = NewFixture();
        Starts(f, JobType.Weather, runId);
        f.Api.Setup(a => a.GetRunAsync(runId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<JobRunDetail>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 }));
        var steps = new FollowSteps();
        var cut = await RenderLoaded(f, steps);
        await cut.InvokeAsync(() => cut.Instance.RunNowAsync(JobType.Weather));
        cut.WaitForAssertion(() => Assert.Single(cut.Instance.Follows));

        steps.Step(JobRunFollower.MaxConsecutiveErrors);

        cut.WaitForAssertion(() => Assert.Empty(cut.Instance.Follows));
        await Settled(cut);
        Assert.Contains("Stopped following weather run. Select Refresh to check again.", cut.Instance.Announcements.Requested);
        f.Api.Verify(a => a.GetRunAsync(runId, It.IsAny<CancellationToken>()), Times.Exactly(JobRunFollower.MaxConsecutiveErrors));
    }

    [Fact]
    public async Task A_follow_that_reaches_its_cap_says_the_run_is_still_running()
    {
        var runId = Guid.NewGuid();
        await using var f = NewFixture();
        Starts(f, JobType.Weather, runId);
        f.Api.Setup(a => a.GetRunAsync(runId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Detail(runId, JobType.Weather, JobRunStatus.Running));
        var steps = new FollowSteps { Time = f.Time };
        var cut = await RenderLoaded(f, steps);
        await cut.InvokeAsync(() => cut.Instance.RunNowAsync(JobType.Weather));
        cut.WaitForAssertion(() => Assert.Single(cut.Instance.Follows));

        steps.Step(36);

        cut.WaitForAssertion(() => Assert.Empty(cut.Instance.Follows));
        await Settled(cut);
        Assert.Contains("Weather is still running. Select Refresh to check again.", cut.Instance.Announcements.Requested);
        f.Api.Verify(a => a.GetRunAsync(runId, It.IsAny<CancellationToken>()), Times.Exactly(36));
    }

    // ── Refresh and retry (AC 16) ───────────────────────────────────────────────────────────────────────

    private static async Task Refresh(Fixture f, IRenderedComponent<BackgroundJobsPage> cut, int overviewReads)
    {
        OpenMenu(f, cut).Single(i => i.TextContent.Trim() == "Refresh").Click();
        await Task.Yield();
        cut.WaitForAssertion(() => f.Api.Verify(a => a.GetOverviewAsync(It.IsAny<CancellationToken>()), Times.Exactly(overviewReads)));
    }

    [Fact]
    public async Task Refresh_announces_when_attention_and_worker_health_change_and_when_they_clear()
    {
        var healthy = Overview();
        var failing = Overview(
            Job(JobType.ExchangeRateSync, j => j.Health = JobHealth.Failing),
            Job(JobType.Weather), Job(JobType.FileStorageMaintenance), Job(JobType.PhotoThumbnails));
        failing.WorkerHealth = new BackgroundJobsWorkerHealth { FileStorage = new FileStorageWorkerHealth { FailingWorkers = 1, FailingChecks = ["V3"] } };
        var current = healthy;
        await using var f = NewFixture();
        f.Api.Setup(a => a.GetOverviewAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ApiResult<BackgroundJobsOverview>.Success(current, HttpStatusCode.OK));
        var cut = await RenderLoaded(f);
        var workerLine = Assert.Single(BackgroundJobsPage.WorkerHealthLines(failing.WorkerHealth));

        current = failing;
        await Refresh(f, cut, 2);

        // Exchange-rate sync failing, and file-storage maintenance held by its worker: two jobs, as the tile counts.
        cut.WaitForAssertion(() => Assert.Contains("2 jobs need attention", cut.Instance.Announcements.Requested));
        Assert.Contains(workerLine, cut.Instance.Announcements.Requested);

        current = healthy;
        await Refresh(f, cut, 3);

        cut.WaitForAssertion(() => Assert.Contains("No jobs need attention", cut.Instance.Announcements.Requested));
        Assert.Contains("Worker health is back to normal", cut.Instance.Announcements.Requested);
        Assert.Equal(2, cut.Instance.Announcements.Requested.Count(t => t == "Background jobs refreshed"));
    }

    [Fact]
    public async Task Retrying_the_overview_moves_focus_to_the_jobs_heading()
    {
        await using var f = NewFixture();
        var fail = true;
        f.Api.Setup(a => a.GetOverviewAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => fail
            ? ApiResult<BackgroundJobsOverview>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 })
            : ApiResult<BackgroundJobsOverview>.Success(Overview(), HttpStatusCode.OK));
        var cut = Render(f);
        cut.WaitForAssertion(() => Assert.Contains("Couldn’t load the job overview.", cut.Markup));
        Assert.Contains("The jobs couldn’t be loaded. Retry from the overview.", cut.Find("table[aria-label='Jobs']").TextContent);

        fail = false;
        cut.Find("#bgj-overview-retry").Click();

        cut.WaitForAssertion(() => Assert.Equal(BackgroundJobPresentation.Jobs.Count, JobRowCount(cut)));
        Assert.Equal(BackgroundJobsPage.JobsHeadingId, FocusCalls(f).LastOrDefault());
        Assert.Equal("-1", cut.Find($"#{BackgroundJobsPage.JobsHeadingId}").GetAttribute("tabindex"));
    }

    // ── News (issue #473 §3.6; AC 24, 38, 39) ───────────────────────────────────────────────────────────

    private static Mock<INewsApiClient> NewsWith(Odyssey.Dtos.Internet.NewsStatus status)
    {
        var news = new Mock<INewsApiClient>();
        news.Setup(n => n.GetStatusAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<Odyssey.Dtos.Internet.NewsStatus>.Success(status, HttpStatusCode.OK));
        return news;
    }

    private static Odyssey.Dtos.Internet.NewsStatus TextFull() => new()
    {
        Storage = Odyssey.Dtos.Internet.NewsStorageState.Ready,
        Volume = "news",
        ArticleCount = 1200,
        FeedCount = 18,
        ImageBytes = 3L << 30,
        ImageQuotaBytes = 50L << 30,
        TextAndSourceBytes = 21L << 30,
        TextAndSourceQuotaBytes = 20L << 30,
        TextAndSourceQuotaReached = true,
        VolumeFreeBytes = 100L << 30,
    };

    [Fact]
    public async Task With_file_storage_read_the_news_panel_and_the_text_quota_line_render()
    {
        var news = NewsWith(TextFull());
        await using var f = NewFixture(claims: [.. Admin, PermissionClaims.FileStorageRead], news: news);
        var cut = Render(f);

        cut.WaitForElement("button[aria-label='Show details for News feeds']").Click();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find(".bgj-job-detail h3.bgj-h3")));
        var tile = cut.Find(".bgj-job-detail");
        Assert.Equal("News storage", tile.QuerySelector("h3")!.TextContent.Trim());
        Assert.NotNull(tile.QuerySelector(".bgj-news-sec .bgj-news"));
        Assert.Empty(cut.FindAll("section[aria-label='Overview'] .bgj-news"));
        Assert.Contains("Text storage quota reached — raise it in Settings", tile.TextContent, StringComparison.Ordinal);
        Assert.Equal("settings", tile.QuerySelector(".bgj-warn a")!.GetAttribute("href"));
        Assert.DoesNotContain("Image storage quota reached", tile.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_file_storage_read_news_status_is_never_requested()
    {
        var news = NewsWith(TextFull());
        await using var f = NewFixture(news: news);
        var cut = Render(f);

        cut.WaitForElement("button[aria-label='Show details for News feeds']").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".bgj-job-detail")));
        Assert.Empty(cut.FindAll(".bgj-news-sec"));
        Assert.Empty(cut.FindAll(".bgj-warn"));
        news.Verify(n => n.GetStatusAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task The_news_storage_panel_is_shared_by_the_three_news_storage_jobs_with_ids_of_its_own()
    {
        // Image, text and audio all filled, so every id the panel can carry is rendered three times.
        var news = NewsWith(TextFull() with
        {
            TopFeedsByImageBytes = [new() { FeedId = Guid.NewGuid(), DisplayTitle = "Feed", ImageBytes = 1L << 30 }],
            AudioQuotaBytes = 2L << 30,
            TopFeedsByAudioBytes = [new() { FeedId = Guid.NewGuid(), DisplayTitle = "Podcast", AudioBytes = 1L << 30 }],
        });
        await using var f = NewFixture(claims: [.. Admin, PermissionClaims.FileStorageRead], news: news);
        var cut = await RenderLoaded(f);
        cut.WaitForAssertion(() => news.Verify(n => n.GetStatusAsync(It.IsAny<CancellationToken>()), Times.Once));

        foreach (var job in new[] { "News feeds", "Article extraction", "Podcast downloads", "Weather" })
        {
            cut.Find($"button[aria-label='Show details for {job}']").Click();
        }

        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindAll(".bgj-job-detail").Count));
        var panels = cut.FindAll(".bgj-news-sec");
        Assert.Equal(3, panels.Count);
        // Each panel sits in its own job's detail row, never in Weather's.
        var owners = panels.Select(p => p.Closest("tr")!.PreviousElementSibling!.QuerySelector(".bgj-job-name > span:last-child")!.TextContent.Trim()).ToList();
        Assert.Equal(["Article extraction", "News feeds", "Podcast downloads"], owners.Order(StringComparer.Ordinal));
        var ids = cut.FindAll(".bgj-news [id]").Select(e => e.Id).ToList();
        Assert.Contains(ids, id => id!.EndsWith("-top-audio", StringComparison.Ordinal));
        Assert.Contains(ids, id => id!.EndsWith("-audio", StringComparison.Ordinal) && !id.EndsWith("-top-audio", StringComparison.Ordinal));
        Assert.Equal(ids.Count, ids.Distinct().Count());
        foreach (var labelled in cut.FindAll(".bgj-news [aria-labelledby]"))
        {
            Assert.Single(cut.FindAll($"#{labelled.GetAttribute("aria-labelledby")}"));
        }
    }
}
