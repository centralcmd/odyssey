using System.Net;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>Reading a contract's schedule, and the wait for the worker after a save (issue #777 §3.4, §5).</summary>
public sealed class ContractScheduleWatcherTests : IDisposable
{
    private static readonly Guid ContractId = Guid.NewGuid();
    private static readonly DateTime SavedRun = new(2026, 12, 28, 8, 0, 0, DateTimeKind.Utc);

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero));
    private readonly Mock<IContractsApiClient> client = new();
    private readonly List<string> said = [];
    private readonly ContractScheduleWatcher watcher;
    private int reads;

    public ContractScheduleWatcherTests()
    {
        watcher = new ContractScheduleWatcher(
            client.Object, time, _ => ContractStatus.Paused, () => Task.CompletedTask,
            (_, text) =>
            {
                said.Add(text);
                return Task.CompletedTask;
            });
    }

    public void Dispose() => watcher.Dispose();

    private static ExistingContractTransactionSchedule Schedule(
        DateTime? lastRun = null, ContractScheduleHoldReason hold = ContractScheduleHoldReason.None, bool series = true) => new()
        {
            ContractId = ContractId,
            Enabled = true,
            HoldReason = hold,
            LastRunAtUtc = lastRun,
            Series = series ? [new ContractScheduleSeries { TermId = Guid.NewGuid(), Label = "Rent" }] : [],
        };

    private void ReadsReturn(Func<int, ApiResult<ExistingContractTransactionSchedule>> answer) =>
        client.Setup(c => c.GetTransactionScheduleAsync(ContractId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => answer(++reads));

    private static ApiResult<ExistingContractTransactionSchedule> Ok(ExistingContractTransactionSchedule schedule) =>
        ApiResult<ExistingContractTransactionSchedule>.Success(schedule, HttpStatusCode.OK);

    private static ApiResult<ExistingContractTransactionSchedule> Down() =>
        ApiResult<ExistingContractTransactionSchedule>.Failure(HttpStatusCode.ServiceUnavailable, new ApiProblem { Title = "Down" });

    private async Task TickAsync(int times)
    {
        for (var i = 0; i < times; i++)
        {
            // Let the loop reach its next delay before the clock moves past it.
            await Task.Delay(20);
            time.Advance(ContractScheduleWatcher.Interval);
        }

        await Task.Delay(20);
    }

    private ContractScheduleView View => watcher.View(ContractId)!;

    [Fact]
    public async Task The_first_read_is_announced_and_a_later_one_keeps_the_answer_on_screen()
    {
        ReadsReturn(n => n == 1 ? Ok(Schedule(SavedRun)) : Down());

        await watcher.LoadAsync(ContractId);
        Assert.Equal(["Loading scheduled transactions…"], said);

        await watcher.LoadAsync(ContractId);

        Assert.True(View.Failed);
        Assert.NotNull(View.Schedule);
        Assert.Equal("Couldn't load scheduled transactions.", said[^1]);
    }

    [Fact]
    public async Task An_overtaken_read_is_dropped()
    {
        var slow = new TaskCompletionSource<ApiResult<ExistingContractTransactionSchedule>>();
        client.Setup(c => c.GetTransactionScheduleAsync(ContractId, It.IsAny<CancellationToken>())).Returns(slow.Task);
        var load = watcher.LoadAsync(ContractId);

        var saved = Schedule(SavedRun, series: false);
        await watcher.ApplyAsync(ContractId, saved, wait: true);
        slow.SetResult(Ok(Schedule()));
        await load;

        Assert.Same(saved, View.Schedule);
    }

    [Fact]
    public async Task A_save_is_followed_every_ten_seconds_until_the_worker_has_run()
    {
        ReadsReturn(n => Ok(Schedule(n < 3 ? SavedRun : SavedRun.AddHours(1))));

        await watcher.ApplyAsync(ContractId, Schedule(SavedRun), wait: true);
        Assert.Equal(ContractScheduleView.Wait.Creating, View.Progress);
        Assert.Equal(0, reads);

        await TickAsync(2);
        Assert.Equal(ContractScheduleView.Wait.Creating, View.Progress);

        await TickAsync(1);
        Assert.Equal(ContractScheduleView.Wait.None, View.Progress);
        Assert.Equal(["Creating transactions. This can take a minute.", "Scheduled transactions are up to date."], said);

        await TickAsync(2);
        Assert.Equal(3, reads);
    }

    [Fact]
    public async Task After_two_minutes_it_stops_and_refresh_says_whether_the_worker_has_acted()
    {
        var run = SavedRun;
        ReadsReturn(_ => Ok(Schedule(run)));
        await watcher.ApplyAsync(ContractId, Schedule(SavedRun), wait: true);

        await TickAsync(12);
        Assert.Equal(ContractScheduleView.Wait.Slow, View.Progress);
        Assert.Equal(12, reads);
        await TickAsync(2);
        Assert.Equal(12, reads);

        await watcher.RetryAsync(ContractId);
        Assert.Equal(ContractScheduleView.Wait.Slow, View.Progress);

        run = SavedRun.AddMinutes(5);
        await watcher.RetryAsync(ContractId);
        Assert.Equal(ContractScheduleView.Wait.None, View.Progress);
        Assert.Equal("Scheduled transactions are up to date.", said[^1]);
    }

    [Fact]
    public async Task A_save_that_ends_on_hold_is_announced_and_not_followed()
    {
        await watcher.ApplyAsync(ContractId, Schedule(SavedRun, ContractScheduleHoldReason.NoExchangeRate), wait: true);
        await TickAsync(2);

        Assert.Equal(ContractScheduleView.Wait.None, View.Progress);
        Assert.Equal(["On hold: Exchange rate missing."], said);
        Assert.Equal(0, reads);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Nothing_to_create_or_no_open_record_is_not_followed(bool wait, bool series)
    {
        await watcher.ApplyAsync(ContractId, Schedule(SavedRun, series: series), wait);
        await TickAsync(2);

        Assert.Equal(0, reads);
        Assert.Empty(said);
    }

    [Fact]
    public async Task Closing_the_record_ends_the_wait()
    {
        ReadsReturn(_ => Ok(Schedule(SavedRun)));
        await watcher.ApplyAsync(ContractId, Schedule(SavedRun), wait: true);
        await TickAsync(1);

        watcher.StopWaiting();
        await TickAsync(3);

        Assert.Equal(1, reads);
        Assert.Equal(ContractScheduleView.Wait.None, View.Progress);
    }

    [Fact]
    public async Task A_failed_read_ends_the_wait_with_the_error()
    {
        ReadsReturn(_ => Down());
        await watcher.ApplyAsync(ContractId, Schedule(SavedRun), wait: true);
        await TickAsync(3);

        Assert.Equal(1, reads);
        Assert.True(View.Failed);
        Assert.Equal(ContractScheduleView.Wait.None, View.Progress);
        Assert.Equal("Couldn't load scheduled transactions.", said[^1]);
    }
}
