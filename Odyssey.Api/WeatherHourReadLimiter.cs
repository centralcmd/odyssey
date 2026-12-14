using System.Threading.RateLimiting;

namespace Odyssey.Api;

/// <summary>
/// One user's limiter for <c>resolution=Hour</c> history reads (issue #724 §5): the read window first, then a single
/// permit with no queue. The concurrency lease is held until the endpoint's result has completed or aborted, the
/// whole streamed body included, so a second read while one streams is refused with <c>Retry-After: 5</c>.
/// </summary>
internal sealed class WeatherHourReadLimiter(FixedWindowRateLimiterOptions window) : RateLimiter
{
    public const int RetryAfterSeconds = 5;

    private readonly FixedWindowRateLimiter windowLimiter = new(window);
    private readonly ConcurrencyLimiter concurrency = new(new ConcurrencyLimiterOptions { PermitLimit = 1, QueueLimit = 0 });

    public override TimeSpan? IdleDuration =>
        windowLimiter.IdleDuration is { } a && concurrency.IdleDuration is { } b ? (a < b ? a : b) : null;

    public override RateLimiterStatistics? GetStatistics() => concurrency.GetStatistics();

    protected override RateLimitLease AttemptAcquireCore(int permitCount) => Combine(windowLimiter.AttemptAcquire(permitCount), permitCount);

    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken) =>
        Combine(await windowLimiter.AcquireAsync(permitCount, cancellationToken), permitCount);

    private RateLimitLease Combine(RateLimitLease windowLease, int permitCount)
    {
        if (!windowLease.IsAcquired)
        {
            return windowLease;
        }

        // The window permit is spent once taken (a fixed window does not return permits on dispose).
        windowLease.Dispose();
        var lease = concurrency.AttemptAcquire(permitCount);
        if (lease.IsAcquired)
        {
            return lease;
        }

        lease.Dispose();
        return new BusyLease();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            windowLimiter.Dispose();
            concurrency.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await windowLimiter.DisposeAsync();
        await concurrency.DisposeAsync();
    }

    /// <summary>A refusal that carries <c>Retry-After</c>, which <c>IdentityRateLimiting.OnRejectedAsync</c> writes.</summary>
    private sealed class BusyLease : RateLimitLease
    {
        public override bool IsAcquired => false;

        public override IEnumerable<string> MetadataNames => [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            if (metadataName == MetadataName.RetryAfter.Name)
            {
                metadata = TimeSpan.FromSeconds(RetryAfterSeconds);
                return true;
            }

            metadata = null;
            return false;
        }
    }
}
