using Bunit;
using MudBlazor.Services;
using Odyssey.Client.Pages.JobRuns;
using Odyssey.Client.Services;
using Odyssey.Dtos.Application;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// A job's detail (the former job tile): the health and activity split (Odyssey Design System · components-background-jobs.md, "Health and
/// activity"): the health chip and a separate Working chip, Last work done with its span, Last checked, the check
/// interval on the Next line, and the Waiting line of a queue job.
/// </summary>
public class BackgroundJobDetailTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 11, 5, 10, 0, 0, DateTimeKind.Utc);

    private readonly BunitContext ctx = new();

    public BackgroundJobDetailTests()
    {
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => ctx.DisposeAsync().AsTask();

    private static BackgroundJobSummary Job(Action<BackgroundJobSummary>? edit = null)
    {
        var job = new BackgroundJobSummary
        {
            JobType = JobType.NewsFeedFetch,
            Health = JobHealth.Healthy,
            CheckIntervalSeconds = 30,
            LastHeartbeatAtUtc = Now.AddSeconds(-20),
            NotTickingAfterSeconds = 300,
        };
        edit?.Invoke(job);
        return job;
    }

    private IRenderedComponent<BackgroundJobDetail> Render(BackgroundJobSummary job) =>
        ctx.Render<BackgroundJobDetail>(p => p
            .Add(c => c.Job, job)
            .Add(c => c.GeneratedAtUtc, new DateTimeOffset(Now)));

    /// <summary>The tiles in render order (label, value): an ordered list, so an order assertion means what it says.</summary>
    private static List<KeyValuePair<string, string>> TileList(IRenderedComponent<BackgroundJobDetail> cut) =>
        cut.FindAll(".odc-meta-tile").Select(t => KeyValuePair.Create(
            t.QuerySelector(".odc-meta-tile-label")!.TextContent.Trim(),
            t.QuerySelector(".odc-meta-tile-value")!.TextContent.Trim())).ToList();

    private static Dictionary<string, string> Tiles(IRenderedComponent<BackgroundJobDetail> cut) =>
        TileList(cut).ToDictionary(t => t.Key, t => t.Value);

    [Fact]
    public void A_working_job_shows_the_working_chip_beside_its_health_never_instead_of_it()
    {
        var cut = Render(Job(j =>
        {
            j.Health = JobHealth.Failing;
            j.IsActive = true;
        }));

        var chips = cut.FindAll(".bgj-tile-chips .odc-chip").Select(c => c.TextContent).ToList();
        Assert.Equal(2, chips.Count);
        Assert.Contains("Failing", chips[0]);
        Assert.Contains("Working", chips[1]);

        var idle = Render(Job(j => j.Health = JobHealth.Idle));
        var only = Assert.Single(idle.FindAll(".bgj-tile-chips .odc-chip"));
        Assert.Contains("Idle", only.TextContent);
    }

    [Fact]
    public void The_tiles_read_last_work_done_last_checked_and_how_often_the_job_checks()
    {
        var cut = Render(Job(j => j.LastRun = new JobRunReference
        {
            Id = Guid.NewGuid(),
            Status = JobRunStatus.Succeeded,
            StartedAtUtc = Now.AddMinutes(-58),
            FinishedAtUtc = Now.AddMinutes(-12),
        }));

        Assert.Equal(["Last work done", "Last success", "Last checked", "Next", "24 h"], TileList(cut).Select(t => t.Key));
        var tiles = Tiles(cut);
        Assert.StartsWith("Succeeded · 12 minutes ago", tiles["Last work done"]);
        Assert.Contains($"{RunTime.Full(Now.AddMinutes(-58))} – {RunTime.Clock(Now.AddMinutes(-12))}", tiles["Last work done"]);
        Assert.Equal("None yet", tiles["Last success"]);
        Assert.StartsWith("20 seconds ago", tiles["Last checked"]);
        Assert.Equal("Checks for work every 30 s", tiles["Next"]);
    }

    [Fact]
    public void A_job_that_has_not_done_work_reads_none_yet_and_a_short_run_shows_one_time()
    {
        var never = Tiles(Render(Job(j => j.LastHeartbeatAtUtc = null)));
        Assert.Equal("None yet", never["Last work done"]);
        Assert.Equal("Never", never["Last checked"]);

        var shortRun = new JobRunReference
        {
            Id = Guid.NewGuid(),
            Status = JobRunStatus.Succeeded,
            StartedAtUtc = Now.AddMinutes(-5).AddSeconds(-20),
            FinishedAtUtc = Now.AddMinutes(-5),
        };
        Assert.Equal(RunTime.Full(Now.AddMinutes(-5)), BackgroundJobPresentation.WorkSpan(shortRun));
    }

    [Fact]
    public void A_queue_job_shows_what_waits_and_any_other_job_has_no_waiting_tile()
    {
        Assert.Equal("3 waiting", Tiles(Render(Job(j => j.PendingCount = 3)))["Waiting"]);
        Assert.Equal("Nothing waiting", Tiles(Render(Job(j => j.PendingCount = 0)))["Waiting"]);
        Assert.DoesNotContain("Waiting", Tiles(Render(Job())).Keys);
    }

    [Theory]
    [InlineData(2, "every 2 s")]
    [InlineData(30, "every 30 s")]
    [InlineData(60, "every 1 min")]
    [InlineData(300, "every 5 min")]
    [InlineData(3600, "every 1 h")]
    [InlineData(86400, "every 24 h")]
    public void The_check_interval_reads_in_the_largest_whole_unit(int seconds, string expected) =>
        Assert.Equal(expected, BackgroundJobPresentation.Every(seconds));

    [Fact]
    public void A_cadence_job_names_its_next_run_instead_of_its_check_interval()
    {
        var next = Now.AddHours(1);
        Assert.Equal($"Next run expected {RunTime.Clock(next)}",
            BackgroundJobPresentation.NextLine(Job(j => j.NextExpectedRunAtUtc = next)));
    }
}
