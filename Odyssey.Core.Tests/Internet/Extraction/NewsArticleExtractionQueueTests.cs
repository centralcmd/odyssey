using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Core.Ai;
using Odyssey.Core.Internet.News.Extraction;
using Odyssey.Dtos.Internet;
using Xunit;

namespace Odyssey.Core.Tests.Internet.Extraction;

/// <summary>
/// The extraction queue on EF InMemory (issue #605 §3 step 4, <i>Lease expiry</i>, A5#6): the oldest-first claim, the
/// busy-host skip (R1), the one-shot <c>TryClaimAsync</c>, and the sweep — reclaimed once, then <c>interrupted</c>;
/// unclaimed for 15 minutes, <c>not-started</c>.
/// </summary>
public sealed class NewsArticleExtractionQueueTests : IDisposable
{
    private static readonly Uri BusyLink = new("https://busy.example.com/story");
    private static readonly Uri FreeLink = new("https://free.example.org/story");

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
    private readonly DbContextOptions<OdysseyContext> options = new DbContextOptionsBuilder<OdysseyContext>()
        .UseInMemoryDatabase($"news-extraction-queue-{Guid.NewGuid():N}")
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
        .Options;

    private readonly OdysseyContext context;
    private readonly Guid owner = Guid.NewGuid();

    public NewsArticleExtractionQueueTests() => context = new OdysseyContext(options);

    public void Dispose() => context.Dispose();

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private NewsArticleExtractionQueue Queue() =>
        new(context, new AiTransportOptions(120), time, NullLogger<NewsArticleExtractionQueue>.Instance);

    private async Task<Guid> AddAsync(
        Uri? link = null,
        TimeSpan? age = null,
        NewsExtractionStatus status = NewsExtractionStatus.Queued,
        NewsExtractionMethod method = NewsExtractionMethod.Standard,
        byte attempts = 0,
        DateTime? leaseExpiresAtUtc = null)
    {
        var row = new NewsArticleExtraction
        {
            NewsArticleExtractionId = Guid.NewGuid(),
            NewsArticleId = Guid.NewGuid(),
            Method = method,
            Status = status,
            Trigger = NewsExtractionTrigger.User,
            RequestedAtUtc = Now - (age ?? TimeSpan.FromMinutes(1)),
            RequestedByUserId = "user-1",
            Attempts = attempts,
            LeaseOwner = status == NewsExtractionStatus.Running ? Guid.NewGuid() : null,
            LeaseExpiresAtUtc = leaseExpiresAtUtc,
            Generation = Guid.NewGuid(),
            LinkHostKeyHash = NewsExtractionRules.HostKeyOf(link ?? FreeLink),
        };
        context.NewsArticleExtractions.Add(row);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return row.NewsArticleExtractionId;
    }

    private async Task BusyAsync(Uri link, TimeSpan duration)
    {
        context.NewsHostThrottle.Add(new NewsHostThrottle { HostKeyHash = NewsExtractionRules.HostKeyOf(link), NextAllowedAtUtc = Now + duration });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
    }

    private Task<NewsArticleExtraction> RowAsync(Guid id) =>
        context.NewsArticleExtractions.AsNoTracking().SingleAsync(e => e.NewsArticleExtractionId == id);

    // ── Claim ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_oldest_queued_row_is_claimed_with_a_standard_lease()
    {
        var newer = await AddAsync(age: TimeSpan.FromMinutes(1));
        var older = await AddAsync(age: TimeSpan.FromMinutes(5));
        var before = (await RowAsync(older)).Generation;

        var claimed = await Queue().ClaimNextAsync(owner, CancellationToken.None);

        Assert.Equal(older, claimed);
        var row = await RowAsync(older);
        Assert.Equal(NewsExtractionStatus.Running, row.Status);
        Assert.Equal(owner, row.LeaseOwner);
        Assert.Equal(Now, row.ClaimedAtUtc);
        Assert.Equal(Now + NewsExtractionTiming.StandardLease, row.LeaseExpiresAtUtc);
        Assert.Equal(1, row.Attempts);
        Assert.NotEqual(before, row.Generation);
        Assert.Equal(NewsExtractionStatus.Queued, (await RowAsync(newer)).Status);
    }

    [Fact]
    public async Task An_ai_row_takes_the_ai_lease_for_the_transport_timeout()
    {
        var id = await AddAsync(method: NewsExtractionMethod.Ai);

        Assert.Equal(id, await Queue().ClaimNextAsync(owner, CancellationToken.None));

        Assert.Equal(Now + NewsExtractionTiming.AiLease(120), (await RowAsync(id)).LeaseExpiresAtUtc);
    }

    [Fact]
    public async Task A_row_whose_host_is_busy_is_skipped_and_never_blocks_the_rest()
    {
        var busy = await AddAsync(BusyLink, age: TimeSpan.FromMinutes(10));
        var free = await AddAsync(FreeLink, age: TimeSpan.FromMinutes(1));
        await BusyAsync(BusyLink, TimeSpan.FromSeconds(30));

        Assert.Equal(free, await Queue().ClaimNextAsync(owner, CancellationToken.None));
        Assert.Null(await Queue().ClaimNextAsync(owner, CancellationToken.None));
        Assert.Equal(NewsExtractionStatus.Queued, (await RowAsync(busy)).Status);

        time.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(busy, await Queue().ClaimNextAsync(owner, CancellationToken.None));
    }

    [Fact]
    public async Task A_throttle_row_that_is_already_free_does_not_hold_its_host()
    {
        var id = await AddAsync(BusyLink);
        await BusyAsync(BusyLink, TimeSpan.Zero);

        Assert.Equal(id, await Queue().ClaimNextAsync(owner, CancellationToken.None));
    }

    [Theory]
    [InlineData(NewsExtractionStatus.Running)]
    [InlineData(NewsExtractionStatus.Succeeded)]
    [InlineData(NewsExtractionStatus.Failed)]
    [InlineData(NewsExtractionStatus.NoContent)]
    [InlineData(NewsExtractionStatus.ShorterThanFeed)]
    public async Task Only_a_queued_row_is_claimable(NewsExtractionStatus status)
    {
        var id = await AddAsync(status: status, leaseExpiresAtUtc: Now.AddMinutes(1));

        Assert.Null(await Queue().ClaimNextAsync(owner, CancellationToken.None));
        Assert.False(await Queue().TryClaimAsync(id, owner, CancellationToken.None));
        Assert.Equal(status, (await RowAsync(id)).Status);
    }

    [Fact]
    public async Task An_empty_queue_claims_nothing_and_an_unknown_id_is_refused()
    {
        Assert.Null(await Queue().ClaimNextAsync(owner, CancellationToken.None));
        Assert.False(await Queue().TryClaimAsync(Guid.NewGuid(), owner, CancellationToken.None));
    }

    [Fact]
    public async Task A_row_is_claimed_once_and_the_second_worker_loses()
    {
        var id = await AddAsync();
        var other = Guid.NewGuid();

        Assert.True(await Queue().TryClaimAsync(id, owner, CancellationToken.None));
        Assert.False(await Queue().TryClaimAsync(id, other, CancellationToken.None));

        Assert.Equal(owner, (await RowAsync(id)).LeaseOwner);
        Assert.Equal(1, (await RowAsync(id)).Attempts);
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task A_concurrent_write_to_the_claimed_row_makes_the_claim_lose()
    {
        var id = await AddAsync();
        // Another replica's context holds the row first and rotates the token after this one has read it.
        await using var rival = new OdysseyContext(options);
        var mine = await context.NewsArticleExtractions.SingleAsync(e => e.NewsArticleExtractionId == id);
        var theirs = await rival.NewsArticleExtractions.SingleAsync(e => e.NewsArticleExtractionId == id);
        theirs.Status = NewsExtractionStatus.Failed;
        theirs.Generation = Guid.NewGuid();
        await rival.SaveChangesAsync();

        mine.Status = NewsExtractionStatus.Running;
        mine.Generation = Guid.NewGuid();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => context.SaveChangesAsync());
    }

    // ── Sweep ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_expired_standard_lease_is_reclaimed_once_then_fails_interrupted()
    {
        var id = await AddAsync();
        var queue = Queue();
        Assert.True(await queue.TryClaimAsync(id, owner, CancellationToken.None));

        time.Advance(NewsExtractionTiming.StandardLease + TimeSpan.FromSeconds(1));
        Assert.Equal(0, await queue.SweepAsync(CancellationToken.None));
        var requeued = await RowAsync(id);
        Assert.Equal(NewsExtractionStatus.Queued, requeued.Status);
        Assert.Null(requeued.LeaseOwner);
        Assert.Null(requeued.LeaseExpiresAtUtc);
        Assert.Null(requeued.FailureCode);
        Assert.Equal(1, requeued.Attempts);

        Assert.True(await queue.TryClaimAsync(id, owner, CancellationToken.None));
        Assert.Equal(2, (await RowAsync(id)).Attempts);
        time.Advance(NewsExtractionTiming.StandardLease + TimeSpan.FromSeconds(1));
        Assert.Equal(1, await queue.SweepAsync(CancellationToken.None));

        var failed = await RowAsync(id);
        Assert.Equal(NewsExtractionStatus.Failed, failed.Status);
        Assert.Equal(NewsExtractionFailureCodes.Interrupted, failed.FailureCode);
        Assert.Equal(Now, failed.CompletedAtUtc);
        Assert.Null(failed.LeaseOwner);
        Assert.Null(failed.LeaseExpiresAtUtc);
    }

    [Fact]
    public async Task A_running_row_inside_its_lease_is_left_alone()
    {
        var id = await AddAsync();
        var queue = Queue();
        Assert.True(await queue.TryClaimAsync(id, owner, CancellationToken.None));

        time.Advance(NewsExtractionTiming.StandardLease - TimeSpan.FromSeconds(1));

        Assert.Equal(0, await queue.SweepAsync(CancellationToken.None));
        Assert.Equal(NewsExtractionStatus.Running, (await RowAsync(id)).Status);
    }

    [Fact]
    public async Task A_running_row_without_a_lease_counts_as_expired()
    {
        var id = await AddAsync(status: NewsExtractionStatus.Running, attempts: NewsExtractionTiming.MaxAttempts, leaseExpiresAtUtc: null);

        Assert.Equal(1, await Queue().SweepAsync(CancellationToken.None));
        Assert.Equal(NewsExtractionFailureCodes.Interrupted, (await RowAsync(id)).FailureCode);
    }

    [Fact]
    public async Task A_row_queued_and_unclaimed_for_fifteen_minutes_fails_not_started()
    {
        var stale = await AddAsync(age: NewsExtractionTiming.UnclaimedTimeout + TimeSpan.FromSeconds(1));
        var edge = await AddAsync(age: NewsExtractionTiming.UnclaimedTimeout);
        var fresh = await AddAsync(age: TimeSpan.FromMinutes(14));

        Assert.Equal(1, await Queue().SweepAsync(CancellationToken.None));

        var failed = await RowAsync(stale);
        Assert.Equal(NewsExtractionStatus.Failed, failed.Status);
        Assert.Equal(NewsExtractionFailureCodes.NotStarted, failed.FailureCode);
        Assert.Equal(Now, failed.CompletedAtUtc);
        Assert.Equal(NewsExtractionStatus.Queued, (await RowAsync(edge)).Status);
        Assert.Equal(NewsExtractionStatus.Queued, (await RowAsync(fresh)).Status);
    }

    [Fact]
    public async Task A_row_starved_by_a_busy_host_ends_not_started_rather_than_waiting_forever()
    {
        var id = await AddAsync(BusyLink, age: TimeSpan.FromMinutes(1));
        await BusyAsync(BusyLink, TimeSpan.FromHours(1));
        var queue = Queue();

        time.Advance(NewsExtractionTiming.UnclaimedTimeout);
        Assert.Null(await queue.ClaimNextAsync(owner, CancellationToken.None));
        Assert.Equal(1, await queue.SweepAsync(CancellationToken.None));

        Assert.Equal(NewsExtractionFailureCodes.NotStarted, (await RowAsync(id)).FailureCode);
    }

    [Fact]
    public async Task The_sweep_keeps_a_stored_copy_and_ignores_terminal_rows()
    {
        var id = await AddAsync(status: NewsExtractionStatus.Running, attempts: 2, leaseExpiresAtUtc: Now.AddSeconds(-1));
        var row = await context.NewsArticleExtractions.SingleAsync(e => e.NewsArticleExtractionId == id);
        row.CopyExtractedAtUtc = Now.AddDays(-1);
        row.CopyTextLength = 1234;
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var done = await AddAsync(status: NewsExtractionStatus.Succeeded, age: TimeSpan.FromDays(1));

        Assert.Equal(1, await Queue().SweepAsync(CancellationToken.None));

        var failed = await RowAsync(id);
        Assert.Equal(NewsExtractionStatus.Failed, failed.Status);
        Assert.Equal(1234, failed.CopyTextLength);
        Assert.NotNull(failed.CopyExtractedAtUtc);
        Assert.Equal(NewsExtractionStatus.Succeeded, (await RowAsync(done)).Status);
    }

    [Fact]
    public void The_terminal_write_clears_the_lease_and_rotates_the_token()
    {
        var row = new NewsArticleExtraction { Status = NewsExtractionStatus.Running, LeaseOwner = owner, LeaseExpiresAtUtc = Now, Generation = Guid.NewGuid() };
        var before = row.Generation;

        NewsExtractionTerminal.Fail(row, NewsExtractionFailureCodes.Timeout, Now);

        Assert.Equal((NewsExtractionStatus.Failed, NewsExtractionFailureCodes.Timeout, Now), (row.Status, row.FailureCode, row.CompletedAtUtc));
        Assert.Null(row.LeaseOwner);
        Assert.Null(row.LeaseExpiresAtUtc);
        Assert.NotEqual(before, row.Generation);
        Assert.False(NewsExtractionTerminal.TransferStarted(row));
    }
}
