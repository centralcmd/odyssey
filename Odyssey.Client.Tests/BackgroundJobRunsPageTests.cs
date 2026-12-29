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
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The Background jobs run history page rendered (issue #410 §11; it was the lower half of Background jobs): the Search
/// region, the links and stored state through the allow-list, the run list's request handling (debounce, stale
/// responses, the <c>tz</c> fallback), sort, reset and expanding a row.
/// </summary>
public class BackgroundJobRunsPageTests
{
    static BackgroundJobRunsPageTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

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

    private static ExistingJobRun Run(JobType type, JobRunStatus status = JobRunStatus.Succeeded, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        JobType = type,
        Status = status,
        Trigger = JobRunTrigger.Scheduled,
        StartedAtUtc = Now.UtcDateTime.AddMinutes(-30),
        FinishedAtUtc = status == JobRunStatus.Running ? null : Now.UtcDateTime.AddMinutes(-29),
        DurationMs = status == JobRunStatus.Running ? null : 1800,
        ItemsProcessed = 4,
        ItemsFailed = 0,
    };

    private static ApiResult<PagedResult<ExistingJobRun>> Page(params ExistingJobRun[] runs) =>
        ApiResult<PagedResult<ExistingJobRun>>.Success(new PagedResult<ExistingJobRun> { Items = runs, TotalCount = runs.Length }, HttpStatusCode.OK);

    private sealed class Fixture(BunitContext ctx, Mock<IBackgroundJobsApiClient> api, Mock<IPageStateService> state, FakeTimeProvider time)
        : IAsyncDisposable
    {
        public BunitContext Ctx { get; } = ctx;

        public Mock<IBackgroundJobsApiClient> Api { get; } = api;

        public Mock<IPageStateService> State { get; } = state;

        public FakeTimeProvider Time { get; } = time;

        public Mock<IClipboardService> Clipboard { get; } = new();

        public IRenderedComponent<MudPopoverProvider> Popover { get; set; } = default!;

        /// <summary>Every run-list request's filter, in order.</summary>
        public List<JobRunsFilter?> Requests { get; } = [];

        /// <summary>Answers every run-list request with <paramref name="answer"/>, recording each.</summary>
        public void ListRuns(Func<JobRunsFilter?, ApiResult<PagedResult<ExistingJobRun>>> answer) =>
            Api.Setup(a => a.ListRunsAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<JobRunsFilter?>(), It.IsAny<CancellationToken>()))
                .Returns((int _, int _, JobRunsFilter? filter, CancellationToken _) =>
                {
                    Requests.Add(filter);
                    return Task.FromResult(answer(filter));
                });

        public ValueTask DisposeAsync() => Ctx.DisposeAsync();
    }

    private static Fixture NewFixture(
        BackgroundJobsOverview? overview = null, string[]? claims = null, BackgroundJobsPageState? stored = null, ExistingJobRun[]? runs = null)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var time = new FakeTimeProvider(Now);
        time.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo"));
        ctx.Services.AddSingleton<TimeProvider>(time);

        var api = new Mock<IBackgroundJobsApiClient>();
        api.Setup(a => a.GetOverviewAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<BackgroundJobsOverview>.Success(overview ?? Overview(), HttpStatusCode.OK));
        api.Setup(a => a.GetRunAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => ApiResult<JobRunDetail>.Success(
                new WeatherJobRunDetail { Id = id, JobType = JobType.Weather, Status = JobRunStatus.Succeeded, PointsAttempted = 6, StartedAtUtc = Now.UtcDateTime }, HttpStatusCode.OK));
        ctx.Services.AddSingleton(api.Object);

        var state = new Mock<IPageStateService>();
        state.Setup(s => s.LoadAsync<BackgroundJobsPageState>(BackgroundJobRunsPage.PageKey)).ReturnsAsync(stored);
        ctx.Services.AddSingleton(state.Object);
        ctx.Services.AddSingleton<AuthenticationStateProvider>(new SignedInWith(claims ?? Admin));

        var fixture = new Fixture(ctx, api, state, time);
        fixture.Clipboard.Setup(c => c.CopyAsync(It.IsAny<string>(), It.IsAny<string?>())).ReturnsAsync(true);
        ctx.Services.AddSingleton(fixture.Clipboard.Object);
        var rows = runs ?? [Run(JobType.Weather), Run(JobType.ExchangeRateSync)];
        fixture.ListRuns(_ => Page(rows));
        fixture.Popover = ctx.Render<MudPopoverProvider>();
        return fixture;
    }

    private static IRenderedComponent<BackgroundJobRunsPage> Render(Fixture f, string? uri = null)
    {
        if (uri is not null)
        {
            f.Ctx.Services.GetRequiredService<NavigationManager>().NavigateTo(uri);
        }

        var cut = f.Ctx.Render<BackgroundJobRunsPage>();
        cut.WaitForAssertion(() => Assert.NotEmpty(f.Requests));
        return cut;
    }

    private static IReadOnlyList<AngleSharp.Dom.IElement> OpenMenu(Fixture f, IRenderedComponent<BackgroundJobRunsPage> cut)
    {
        cut.Find("button[aria-label='More actions']").Click();
        f.Popover.WaitForAssertion(() => Assert.Contains("Refresh", f.Popover.Markup));
        return f.Popover.FindAll(".mud-menu-item");
    }

    /// <summary>Renders the page and waits until its runs are on screen.</summary>
    private static Task<IRenderedComponent<BackgroundJobRunsPage>> RenderLoaded(Fixture f)
    {
        var cut = Render(f);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button.odc-rec-expand")));
        return Task.FromResult(cut);
    }

    private static List<string?> FocusCalls(Fixture f) =>
        [.. f.Ctx.JSInterop.Invocations.Where(i => i.Identifier == "odsFocusById").Select(i => i.Arguments[0] as string)];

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

    // ── The page (design system: the run history is its own page) ──────────────────────────────────

    [Fact]
    public async Task The_page_has_its_totals_its_search_region_and_one_labelled_runs_table()
    {
        await using var f = NewFixture();
        var cut = await RenderLoaded(f);

        Assert.Contains("Background jobs run history", cut.Find("h1").TextContent);
        Assert.NotNull(cut.Find("section[aria-label='Search']"));
        Assert.NotNull(cut.Find("section[aria-label='Run history']"));
        var overview = cut.Find("section[aria-label='Overview']");
        Assert.Equal("Totals", overview.QuerySelector("h2")!.TextContent.Trim());
        cut.WaitForAssertion(() => Assert.Equal(
            ["Runs · 24 h", "Failed · 24 h", "Success · 24 h", "Runs · 7 d", "Failed · 7 d", "Success · 7 d"],
            cut.FindAll("section[aria-label='Overview'] .odc-infotile-k").Select(k => k.TextContent.Trim())));
        Assert.DoesNotContain("Attention", cut.Markup);
        Assert.Equal(2, cut.FindAll("button.odc-rec-expand").Count);
    }

    [Fact]
    public async Task The_header_menu_links_back_to_the_jobs_and_refreshes_and_has_no_run_item()
    {
        await using var f = NewFixture();
        var cut = await RenderLoaded(f);

        var items = OpenMenu(f, cut);

        Assert.Equal(2, items.Count);
        Assert.Contains("View background jobs", items[0].TextContent);
        Assert.Contains("Refresh", items[1].TextContent);
        Assert.DoesNotContain(items, i => i.TextContent.Contains("Run ", StringComparison.Ordinal));
        Assert.EndsWith("background-jobs", f.Popover.FindAll("a").Single(a => a.TextContent.Contains("View background jobs")).GetAttribute("href"));
    }

    [Fact]
    public async Task Refresh_re_reads_the_runs_and_the_overview_and_says_so()
    {
        await using var f = NewFixture();
        var cut = await RenderLoaded(f);
        var before = f.Requests.Count;

        OpenMenu(f, cut).Single(i => i.TextContent.Contains("Refresh")).Click();

        cut.WaitForAssertion(() => Assert.Equal(before + 1, f.Requests.Count));
        cut.WaitForAssertion(() => f.Api.Verify(a => a.GetOverviewAsync(It.IsAny<CancellationToken>()), Times.Exactly(2)));
        Assert.Contains("Run history refreshed", cut.Instance.Announcements.Requested);
    }

    /// <summary>The overview is read quietly: a job's canReadDetail tells "Not shown" from "Not recorded".</summary>
    [Fact]
    public async Task A_count_the_caller_cannot_read_says_not_shown_and_a_failed_overview_shows_nothing()
    {
        var run = Run(JobType.PhotoThumbnails) with { ItemsProcessed = null, ItemsFailed = null };
        await using var f = NewFixture(Overview([.. BackgroundJobPresentation.Jobs.Select(t =>
            Job(t, j => j.CanReadDetail = t != JobType.PhotoThumbnails))]), runs: [run]);
        var cut = await RenderLoaded(f);

        cut.WaitForAssertion(() => Assert.Contains("Not shown", cut.Find("tbody tr").TextContent));

        await using var failed = NewFixture(runs: [run]);
        failed.Api.Setup(a => a.GetOverviewAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<BackgroundJobsOverview>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 }));
        var plain = await RenderLoaded(failed);

        Assert.Contains("Not recorded", plain.Find("tbody tr").TextContent);
        Assert.DoesNotContain("Not shown", plain.Find("tbody tr").TextContent);
        Assert.DoesNotContain("Couldn’t load the job overview.", plain.Markup);
    }

    // ── Links and stored state (AC 8, 17, 26) ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Repeated_and_invalid_job_links_apply_once_each_and_are_persisted()
    {
        await using var f = NewFixture();
        var cut = Render(f, "/background-job-runs?job=Weather&job=Weather&job=7&job=photothumbnails&job=PhotoThumbnails");

        var first = Assert.Single(f.Requests);
        Assert.Equal([JobType.Weather, JobType.PhotoThumbnails], first!.JobTypes);
        f.State.Verify(s => s.QueueSave(BackgroundJobRunsPage.PageKey, It.Is<BackgroundJobsPageState>(st =>
            st.Jobs!.SequenceEqual(new[] { "Weather", "PhotoThumbnails" }))), Times.Once);
        Assert.Equal(["Weather", "PhotoThumbnails"], cut.FindComponents<OdsMultiSelect>()[0].Instance.Values);
    }

    [Fact]
    public async Task A_stored_invalid_value_is_dropped_without_a_request_error_and_the_state_rewritten()
    {
        await using var f = NewFixture(stored: new BackgroundJobsPageState { Jobs = ["Weather", "Weather", "2"], Statuses = ["Bogus"], SortKey = "StartedAt", SortDir = "desc", PageSize = 25 });
        var cut = Render(f);

        Assert.Equal([JobType.Weather], Assert.Single(f.Requests)!.JobTypes);
        Assert.Null(f.Requests[0]!.Statuses);
        f.State.Verify(s => s.QueueSave(BackgroundJobRunsPage.PageKey, It.Is<BackgroundJobsPageState>(st =>
            st.Jobs!.SequenceEqual(new[] { "Weather" }) && st.Statuses!.Count == 0)), Times.Once);
    }

    [Fact]
    public async Task Currencies_links_to_the_page_filtered_to_the_sync()
    {
        await using var f = NewFixture();
        var cut = Render(f, "/background-job-runs?job=ExchangeRateSync");

        Assert.Equal([JobType.ExchangeRateSync], f.Requests[0]!.JobTypes);
        Assert.NotNull(cut.Find("section[aria-label='Search']"));
        Assert.Equal(["ExchangeRateSync"], cut.FindComponents<OdsMultiSelect>()[0].Instance.Values);
    }

    // ── Filters (AC 7, 27) ──────────────────────────────────────────────────────────────────────────────

    private static Task Toggle(IRenderedComponent<BackgroundJobRunsPage> cut, int select, params string[] values) =>
        cut.InvokeAsync(() => cut.FindComponents<OdsMultiSelect>()[select].Instance.ValuesChanged.InvokeAsync(values));

    [Fact]
    public async Task A_burst_of_toggles_is_one_request_after_the_debounce()
    {
        await using var f = NewFixture();
        var cut = Render(f);

        await Toggle(cut, 0, "Weather");
        await Toggle(cut, 0, "Weather", "PhotoThumbnails");
        await Toggle(cut, 1, "Failed");
        Assert.Single(f.Requests);

        await cut.InvokeAsync(() => f.Time.Advance(BackgroundJobRunsPage.FilterDebounce));

        cut.WaitForAssertion(() => Assert.Equal(2, f.Requests.Count));
        Assert.Equal([JobType.Weather, JobType.PhotoThumbnails], f.Requests[1]!.JobTypes);
        Assert.Equal([JobRunStatus.Failed], f.Requests[1]!.Statuses);
    }

    [Fact]
    public async Task A_slower_earlier_response_never_replaces_a_newer_one()
    {
        await using var f = NewFixture();
        var cut = Render(f);
        var slow = new TaskCompletionSource<ApiResult<PagedResult<ExistingJobRun>>>();
        var newer = Run(JobType.PhotoThumbnails);
        var calls = 0;
        f.Api.Setup(a => a.ListRunsAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<JobRunsFilter?>(), It.IsAny<CancellationToken>()))
            .Returns(() => ++calls == 1 ? slow.Task : Task.FromResult(Page(newer)));

        await Toggle(cut, 0, "Weather");
        await cut.InvokeAsync(() => f.Time.Advance(BackgroundJobRunsPage.FilterDebounce));
        await Toggle(cut, 0, "PhotoThumbnails");
        await cut.InvokeAsync(() => f.Time.Advance(BackgroundJobRunsPage.FilterDebounce));
        cut.WaitForAssertion(() => Assert.Contains("Photo thumbnails run started", cut.Markup));

        await cut.InvokeAsync(() => slow.SetResult(Page(Run(JobType.Weather), Run(JobType.Weather))));

        Assert.Single(cut.FindAll("tbody tr:not(.odc-rec-detail-row)"));
        Assert.Contains("Photo thumbnails run started", cut.Markup);
    }

    // ── tz (AC 9, 28) ───────────────────────────────────────────────────────────────────────────────────

    private static Task PickTo(IRenderedComponent<BackgroundJobRunsPage> cut, DateTime day) =>
        cut.InvokeAsync(() => cut.FindComponent<OdsDateRangePicker>().Instance.ToChanged.InvokeAsync(day));

    private static ApiResult<PagedResult<ExistingJobRun>> BadRequest(string field) =>
        ApiResult<PagedResult<ExistingJobRun>>.Failure(HttpStatusCode.BadRequest, new ApiProblem
        {
            Status = 400,
            Errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { [field] = ["rejected"] },
        });

    [Fact]
    public async Task A_rejected_zone_retries_once_in_utc_and_later_requests_stay_in_utc()
    {
        await using var f = NewFixture();
        var cut = Render(f);
        f.ListRuns(filter => filter?.TimeZone == "Europe/Oslo" ? BadRequest("tz") : Page(Run(JobType.Weather)));

        await PickTo(cut, new DateTime(2026, 11, 5));

        cut.WaitForAssertion(() => Assert.Equal(["Europe/Oslo", "UTC"], f.Requests.Skip(1).Select(r => r!.TimeZone)));
        Assert.Equal(new DateOnly(2026, 11, 5), f.Requests[^1]!.StartedTo);

        await cut.InvokeAsync(() => cut.FindComponent<OdsDateRangePicker>().Instance.FromChanged.InvokeAsync(new DateTime(2026, 11, 1)));
        cut.WaitForAssertion(() => Assert.Equal(4, f.Requests.Count));
        Assert.Equal("UTC", f.Requests[^1]!.TimeZone);
    }

    [Fact]
    public async Task Started_days_end_at_today_in_the_zone_they_are_read_in()
    {
        await using var f = NewFixture();
        // 23:30 UTC on 5 November is 00:30 on 6 November in Oslo, so the two zones disagree on "today".
        f.Time.SetUtcNow(new DateTimeOffset(2026, 11, 5, 23, 30, 0, TimeSpan.Zero));
        var cut = Render(f);

        Assert.Equal(new DateTime(2026, 11, 6), cut.FindComponent<OdsDateRangePicker>().Instance.Max);

        f.ListRuns(filter => filter?.TimeZone == "Europe/Oslo" ? BadRequest("tz") : Page(Run(JobType.Weather)));
        await PickTo(cut, new DateTime(2026, 11, 5));

        cut.WaitForAssertion(() => Assert.Equal(new DateTime(2026, 11, 5), cut.FindComponent<OdsDateRangePicker>().Instance.Max));
    }

    [Fact]
    public async Task A_400_keyed_anything_else_never_retries_and_offers_reset()
    {
        await using var f = NewFixture();
        var cut = Render(f);
        f.ListRuns(_ => BadRequest("startedFrom"));

        await PickTo(cut, new DateTime(2026, 11, 5));

        cut.WaitForAssertion(() => Assert.Contains("These filters couldn’t be applied.", cut.Markup));
        Assert.Equal(2, f.Requests.Count);
        Assert.All(f.Requests.Skip(1), r => Assert.Equal("Europe/Oslo", r!.TimeZone));
    }

    // ── Expanding a row (AC 10) ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Expanding_a_row_names_the_run_loads_its_detail_into_a_labelled_group()
    {
        var run = Run(JobType.Weather);
        await using var f = NewFixture(runs: [run]);
        var cut = Render(f);
        var name = BackgroundJobRunsPage.RowLabel(run);
        Assert.Equal($"Weather run started {RunTime.Precise(run.StartedAtUtc)}", name);

        var toggle = cut.WaitForElement($"button[aria-label='Show details for {name}']");
        toggle.Click();

        cut.WaitForAssertion(() => Assert.Contains("Details loaded", cut.Markup));
        var expanded = cut.Find($"button[aria-label='Hide details for {name}']");
        var group = cut.Find($"#{expanded.GetAttribute("aria-controls")}");
        Assert.Equal("group", group.GetAttribute("role"));
        Assert.Equal($"Details for {name}", group.GetAttribute("aria-label"));
        Assert.Contains("Points attempted", group.TextContent);
        f.Api.Verify(a => a.GetRunAsync(run.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_failed_detail_shows_an_alert_with_retry()
    {
        var run = Run(JobType.Weather);
        await using var f = NewFixture(runs: [run]);
        var fail = true;
        f.Api.Setup(a => a.GetRunAsync(run.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() => fail
            ? ApiResult<JobRunDetail>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 })
            : ApiResult<JobRunDetail>.Success(new JobRunDetail { Id = run.Id, JobType = JobType.Weather, Status = JobRunStatus.Succeeded }, HttpStatusCode.OK));
        var cut = Render(f);

        cut.WaitForElement("button.odc-rec-expand").Click();

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t load these details.", cut.Markup));
        Assert.Contains("Couldn’t load details", cut.Find(".bgj-detail [role=status]").TextContent);
        Assert.Null(cut.Find(".bgj-detail").GetAttribute("aria-busy"));

        fail = false;
        cut.FindAll(".bgj-detail button").Single(b => b.TextContent.Contains("Retry")).Click();
        cut.WaitForAssertion(() => Assert.Contains("Details loaded", cut.Find(".bgj-detail [role=status]").TextContent));
    }

    // ── Sort (AC 6) ─────────────────────────────────────────────────────────────────────────────────────

    private static AngleSharp.Dom.IElement Header(IRenderedComponent<BackgroundJobRunsPage> cut, string text) =>
        cut.FindAll("thead th[aria-sort]").Single(th => th.QuerySelector("button > span")!.TextContent.Trim() == text);

    [Fact]
    public async Task The_header_sort_and_the_sort_select_share_one_state_and_re_query()
    {
        await using var f = NewFixture();
        var cut = await RenderLoaded(f);
        var select = cut.FindComponent<OdsSortSelect<ExistingJobRun>>();
        Assert.Equal("descending", Header(cut, "Started").GetAttribute("aria-sort"));
        Assert.Equal("none", Header(cut, "Duration").GetAttribute("aria-sort"));
        Assert.Equal((JobRunSortBy?)JobRunSortBy.StartedAt, f.Requests[0]!.SortBy);

        Header(cut, "Duration").QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(2, f.Requests.Count));
        var byHeader = select.Instance.Sort!;
        Assert.Equal(nameof(JobRunSortBy.Duration), byHeader.Key);
        var word = byHeader.Dir == OdsSortDirection.Asc ? "ascending" : "descending";
        Assert.Equal(word, Header(cut, "Duration").GetAttribute("aria-sort"));
        Assert.Equal("none", Header(cut, "Started").GetAttribute("aria-sort"));
        Assert.Equal((JobRunSortBy?)JobRunSortBy.Duration, f.Requests[^1]!.SortBy);
        Assert.Equal(byHeader.Dir == OdsSortDirection.Asc, f.Requests[^1]!.Ascending);

        await cut.InvokeAsync(() => select.Instance.SortChanged.InvokeAsync(new OdsTableSort(nameof(JobRunSortBy.Status), OdsSortDirection.Asc)));

        cut.WaitForAssertion(() => Assert.Equal(3, f.Requests.Count));
        Assert.Equal("ascending", Header(cut, "Status").GetAttribute("aria-sort"));
        Assert.Equal("none", Header(cut, "Duration").GetAttribute("aria-sort"));
        Assert.Equal((JobRunSortBy?)JobRunSortBy.Status, f.Requests[^1]!.SortBy);
        Assert.True(f.Requests[^1]!.Ascending);
        f.State.Verify(s => s.QueueSave(BackgroundJobRunsPage.PageKey, It.Is<BackgroundJobsPageState>(st =>
            st.SortKey == nameof(JobRunSortBy.Status) && st.SortDir == "asc")), Times.Once);
    }

    // ── Reset (AC 7) ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Reset_clears_the_stored_state_announces_focuses_the_first_filter_and_sends_no_zone()
    {
        await using var f = NewFixture(stored: new BackgroundJobsPageState { Jobs = ["Weather"], Statuses = ["Failed"], SortKey = "Duration", SortDir = "asc", PageSize = 50 });
        // A narrowed list matches nothing, so the empty state's Reset filters is the way back — the bar has none.
        f.ListRuns(filter => Page(filter?.JobTypes is { Count: > 0 } ? [] : [Run(JobType.Weather), Run(JobType.ExchangeRateSync)]));
        var cut = Render(f);
        await PickTo(cut, new DateTime(2026, 11, 5));
        cut.WaitForAssertion(() => Assert.Equal("Europe/Oslo", f.Requests[^1]!.TimeZone));
        Assert.DoesNotContain("Reset filters", cut.Find(".bgj-filter-bar").TextContent);
        f.State.Invocations.Clear();

        cut.WaitForAssertion(() => Assert.Contains("No runs match these filters.", cut.Markup));
        cut.FindAll(".bgj-empty button").Single(b => b.TextContent.Contains("Reset filters")).Click();

        cut.WaitForAssertion(() => Assert.Contains("Filters reset. 2 runs", cut.Instance.Announcements.Requested));
        var defaults = JobRunFilters.Default.ToState();
        f.State.Verify(s => s.QueueSave(BackgroundJobRunsPage.PageKey, It.Is<BackgroundJobsPageState>(st => st.Fingerprint == defaults.Fingerprint)), Times.Once);
        Assert.Equal(BackgroundJobRunsPage.FirstFilterId, FocusCalls(f).LastOrDefault());
        var last = f.Requests[^1]!;
        Assert.Null(last.TimeZone);
        Assert.Null(last.StartedFrom);
        Assert.Null(last.StartedTo);
        Assert.True(last.JobTypes is null or { Count: 0 });
        Assert.Equal((JobRunSortBy?)JobRunSortBy.StartedAt, last.SortBy);
        Assert.DoesNotContain("Reset filters", cut.Find(".bgj-filter-bar").TextContent);
    }

    // ── Detail loading and retry (AC 10; accessibility review, finding 2) ───────────────────────────────

    [Fact]
    public async Task A_pending_detail_is_busy_and_says_loading_details_until_it_arrives()
    {
        var run = Run(JobType.Weather);
        await using var f = NewFixture(runs: [run]);
        var pending = new TaskCompletionSource<ApiResult<JobRunDetail>>();
        f.Api.Setup(a => a.GetRunAsync(run.Id, It.IsAny<CancellationToken>())).Returns(pending.Task);
        var cut = await RenderLoaded(f);

        cut.WaitForElement("button.odc-rec-expand").Click();

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find(".bgj-detail").GetAttribute("aria-busy")));
        Assert.Equal("Loading details", cut.Find(".bgj-detail [role=status]").TextContent.Trim());

        await cut.InvokeAsync(() => pending.SetResult(Detail(run.Id, JobType.Weather, JobRunStatus.Succeeded)));

        cut.WaitForAssertion(() => Assert.Equal("Details loaded", cut.Find(".bgj-detail [role=status]").TextContent.Trim()));
        Assert.Null(cut.Find(".bgj-detail").GetAttribute("aria-busy"));
    }

    [Fact]
    public async Task Retrying_a_failed_detail_refetches_and_moves_focus_to_the_detail_body()
    {
        var run = Run(JobType.Weather);
        await using var f = NewFixture(runs: [run]);
        var fail = true;
        f.Api.Setup(a => a.GetRunAsync(run.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() => fail
            ? ApiResult<JobRunDetail>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 })
            : Detail(run.Id, JobType.Weather, JobRunStatus.Succeeded));
        var cut = await RenderLoaded(f);
        cut.WaitForElement("button.odc-rec-expand").Click();
        cut.WaitForAssertion(() => Assert.Equal("Couldn’t load details", cut.Find(".bgj-detail [role=status]").TextContent.Trim()));
        var body = cut.Find(".bgj-detail");
        Assert.Equal("-1", body.GetAttribute("tabindex"));

        fail = false;
        cut.Find($"#bgj-detail-retry-{run.Id:N}").Click();

        cut.WaitForAssertion(() => Assert.Equal("Details loaded", cut.Find(".bgj-detail [role=status]").TextContent.Trim()));
        Assert.Equal(body.Id, FocusCalls(f).LastOrDefault());
        f.Api.Verify(a => a.GetRunAsync(run.Id, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    // ── Frontend and accessibility review fixes (PR #418) ───────────────────────────────────────────────

    [Fact]
    public async Task The_started_range_is_the_photo_librarys_picker_with_no_caption()
    {
        await using var f = NewFixture();
        var cut = await RenderLoaded(f);

        var range = cut.FindComponent<OdsDateRangePicker>();
        Assert.Equal("Started", range.Instance.Label);
        Assert.Equal("Filter by date started", range.Instance.AriaLabel);
        Assert.Equal(["From", "To"], range.FindComponents<OdsDatePicker>().Select(p => p.Instance.Placeholder));
        // Each input keeps its own name, derived from the caption, so the two are told apart once a date fills them.
        Assert.Equal(["Started from", "Started to"], range.FindComponents<OdsDatePicker>().Select(p => p.Instance.AriaLabel));
        Assert.All(range.FindComponents<OdsDatePicker>(), p => Assert.Null(p.Instance.AriaDescribedBy));
        Assert.DoesNotContain("Format yyyy-mm-dd", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("time zone", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_past_the_end_of_a_shrunken_log_is_re_read_as_the_last_page()
    {
        await using var f = NewFixture();
        var pages = new List<int>();
        var rows = Enumerable.Range(0, 25).Select(_ => Run(JobType.Weather)).ToArray();
        f.Api.Setup(a => a.ListRunsAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<JobRunsFilter?>(), It.IsAny<CancellationToken>()))
            .Returns((int page, int _, JobRunsFilter? filter, CancellationToken _) =>
            {
                pages.Add(page);
                f.Requests.Add(filter);
                var paged = pages.Count == 1
                    ? new PagedResult<ExistingJobRun> { Items = rows, TotalCount = 30 }
                    : page == 2
                        ? new PagedResult<ExistingJobRun> { Items = [], TotalCount = 20 }
                        : new PagedResult<ExistingJobRun> { Items = rows[..20], TotalCount = 20 };
                return Task.FromResult(ApiResult<PagedResult<ExistingJobRun>>.Success(paged, HttpStatusCode.OK));
            });
        var cut = await RenderLoaded(f);

        await cut.InvokeAsync(() => cut.FindComponent<OdsPager>().Instance.PageChanged.InvokeAsync(2));

        cut.WaitForAssertion(() => Assert.Equal([1, 2, 1], pages));
        Assert.Equal(20, cut.FindAll("tbody tr:not(.odc-rec-detail-row)").Count);
        Assert.DoesNotContain("No runs yet", cut.Markup);
    }

    [Fact]
    public async Task A_job_link_followed_while_the_page_is_open_is_applied()
    {
        await using var f = NewFixture();
        var cut = await RenderLoaded(f);
        Assert.Null(f.Requests[^1]!.JobTypes);

        await cut.InvokeAsync(() => f.Ctx.Services.GetRequiredService<NavigationManager>().NavigateTo("/background-job-runs?job=PhotoThumbnails"));

        cut.WaitForAssertion(() => Assert.Equal([JobType.PhotoThumbnails], f.Requests[^1]!.JobTypes));
        Assert.Equal(["PhotoThumbnails"], cut.FindComponents<OdsMultiSelect>()[0].Instance.Values);
    }

    [Fact]
    public async Task Two_runs_of_one_job_in_the_same_minute_have_distinct_row_names()
    {
        var first = Run(JobType.Weather) with { StartedAtUtc = Now.UtcDateTime.AddMinutes(-5) };
        var second = Run(JobType.Weather) with { StartedAtUtc = Now.UtcDateTime.AddMinutes(-5).AddSeconds(20), Trigger = JobRunTrigger.Manual };
        await using var f = NewFixture(runs: [first, second]);
        var cut = await RenderLoaded(f);

        var names = cut.FindAll("button.odc-rec-expand").Select(b => b.GetAttribute("aria-label")).ToList();

        Assert.Equal(2, names.Distinct().Count());
    }

    [Fact]
    public async Task Every_run_row_has_a_copy_run_id_action_that_copies_its_id()
    {
        var run = Run(JobType.Weather);
        await using var f = NewFixture(runs: [run]);
        var cut = await RenderLoaded(f);

        cut.Find("button[aria-label^='Actions for']").Click();
        f.Popover.WaitForAssertion(() => Assert.Contains("Copy run ID", f.Popover.Markup));
        var item = f.Popover.FindAll(".mud-menu-item").Single(i => i.TextContent.Contains("Copy run ID"));
        Assert.Contains("fingerprint", item.TextContent);
        await item.ClickAsync(new());

        f.Clipboard.Verify(c => c.CopyAsync(run.Id.ToString(), "Run ID copied."), Times.Once);
    }

    [Fact]
    public async Task Zero_runs_show_a_dash_with_no_runs_as_its_text()
    {
        await using var f = NewFixture();
        var cut = Render(f);

        cut.WaitForAssertion(() => Assert.Equal(6, cut.FindAll("section[aria-label='Overview'] .odc-infotile").Count));
        var success = cut.FindAll(".odc-infotile").Single(s => s.TextContent.Contains("Success · 24 h"));
        Assert.Equal("true", success.QuerySelector("[aria-hidden]")!.GetAttribute("aria-hidden"));
        Assert.Contains("No runs", success.QuerySelector(".sr-only")!.TextContent);
    }

    [Fact]
    public async Task The_totals_count_every_job_and_say_when_they_could_not_be_loaded()
    {
        var overview = Overview();
        overview.Totals = new JobRunTotals
        {
            Last24h = new JobRunTotalsWindow { Runs = 40, Succeeded = 38, Failed = 2 },
            Last7d = new JobRunTotalsWindow { Runs = 300, Succeeded = 297, Failed = 3 },
        };
        await using var f = NewFixture(overview);
        var cut = await RenderLoaded(f);
        cut.WaitForAssertion(() => Assert.Equal(["40", "2", "95%", "300", "3", "99%"],
            cut.FindAll("section[aria-label='Overview'] .odc-infotile-v").Select(v => v.TextContent.Trim())));

        await using var failing = NewFixture();
        failing.Api.Setup(a => a.GetOverviewAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<BackgroundJobsOverview>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 }));
        var failed = await RenderLoaded(failing);
        failed.WaitForAssertion(() => Assert.Contains("The totals couldn’t be loaded. Refresh to try again.",
            failed.Find("section[aria-label='Overview']").TextContent, StringComparison.Ordinal));
        Assert.Empty(failed.FindAll(".mud-alert"));
    }
}
