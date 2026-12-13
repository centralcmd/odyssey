using System.Net;
using Odyssey.ApiClient;
using Odyssey.Client.Services;
using Odyssey.Dtos.Application;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary><see cref="SingleFlightCache{TValue}"/>, the slot the lookup caches compose (issue #718 DU-6).</summary>
public class SingleFlightCacheTests
{
    private static readonly AccountLimitsDto Live = new()
    {
        MaxSmartTagsPerAccount = 7,
    };

    private static readonly AccountLimitsDto Fallback = new()
    {
        MaxSmartTagsPerAccount = 20,
    };

    [Fact]
    public async Task Concurrent_readers_share_one_load_and_a_success_is_cached()
    {
        var gate = new TaskCompletionSource<AccountLimitsDto?>();
        var calls = 0;
        var cache = new SingleFlightCache<AccountLimitsDto>(_ =>
        {
            calls++;
            return gate.Task;
        });

        var first = cache.GetAsync();
        var second = cache.GetAsync();
        gate.SetResult(Live);

        Assert.Same(Live, await first);
        Assert.Same(Live, await second);
        Assert.Same(Live, await cache.GetAsync());
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_failure_is_never_cached()
    {
        var next = (AccountLimitsDto?)null;
        var calls = 0;
        var cache = new SingleFlightCache<AccountLimitsDto>(_ =>
        {
            calls++;
            return Task.FromResult(next);
        });

        Assert.Null(await cache.GetAsync());
        next = Live;
        Assert.Same(Live, await cache.GetAsync());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_load_that_throws_is_never_cached()
    {
        var calls = 0;
        var cache = new SingleFlightCache<AccountLimitsDto>(_ =>
        {
            calls++;
            return calls == 1
                ? Task.FromException<AccountLimitsDto?>(new HttpRequestException("down"))
                : Task.FromResult<AccountLimitsDto?>(Live);
        });

        await Assert.ThrowsAsync<HttpRequestException>(() => cache.GetAsync());
        Assert.Same(Live, await cache.GetAsync());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_failed_load_never_clears_a_slot_that_was_replaced_meanwhile()
    {
        var failing = new TaskCompletionSource<AccountLimitsDto?>();
        var calls = 0;
        var cache = new SingleFlightCache<AccountLimitsDto>(_ =>
        {
            calls++;
            return calls == 1 ? failing.Task : Task.FromResult<AccountLimitsDto?>(Live);
        });

        var stale = cache.GetAsync();
        cache.Invalidate();
        Assert.Same(Live, await cache.GetAsync());

        failing.SetResult(null);
        Assert.Null(await stale);

        Assert.Same(Live, await cache.GetAsync());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Invalidate_makes_the_next_reader_refetch()
    {
        var calls = 0;
        var cache = new SingleFlightCache<AccountLimitsDto>(_ =>
        {
            calls++;
            return Task.FromResult<AccountLimitsDto?>(Live);
        });

        await cache.GetAsync();
        cache.Invalidate();
        await cache.GetAsync();

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_fallback_reading_says_it_is_degraded()
    {
        var cache = SingleFlightCache<AccountLimitsDto>.Over(_ =>
            Task.FromResult(ApiResult<AccountLimitsDto>.Failure(HttpStatusCode.ServiceUnavailable, new ApiProblem())));

        var read = await cache.GetAsync(Fallback);

        Assert.Same(Fallback, read.Value);
        Assert.True(read.IsDegraded);
    }

    [Fact]
    public async Task A_live_reading_is_not_degraded()
    {
        var cache = SingleFlightCache<AccountLimitsDto>.Over(_ =>
            Task.FromResult(ApiResult<AccountLimitsDto>.Success(Live, HttpStatusCode.OK)));

        var read = await cache.GetAsync(Fallback);

        Assert.Same(Live, read.Value);
        Assert.False(read.IsDegraded);
    }

    [Fact]
    public async Task One_readers_cancellation_never_cancels_the_shared_load()
    {
        var gate = new TaskCompletionSource<AccountLimitsDto?>();
        var tokens = new List<CancellationToken>();
        var cache = new SingleFlightCache<AccountLimitsDto>(ct =>
        {
            tokens.Add(ct);
            return gate.Task;
        });
        using var cancelled = new CancellationTokenSource();

        var first = cache.GetAsync();
        var second = cache.GetAsync(cancelled.Token);
        await cancelled.CancelAsync();
        gate.SetResult(Live);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Assert.Same(Live, await first);
        Assert.Same(Live, await cache.GetAsync());
        Assert.Equal([CancellationToken.None], tokens);
    }
}
