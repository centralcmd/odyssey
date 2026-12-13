using Microsoft.Extensions.Caching.Memory;
using Odyssey.Context;
using Odyssey.Core.SystemSettings;

namespace Odyssey.Api.SystemSettings;

/// <summary>
/// The one implementation behind the per-area limits lookups (<see cref="AccountLimitsLookup"/>,
/// <see cref="ContractLimitsLookup"/>, <see cref="PropertyLimitsLookup"/>; issue #718 DU-2): one int
/// setting, resolved by <see cref="IntSettingResolver"/> and cached on its 30s TTL, evicted by
/// <see cref="SystemSettingsService"/> the moment the value actually changes.
/// </summary>
/// <remarks>
/// <para>
/// <b>The cache key is a parameter, never shared.</b> <c>SystemSettingDescriptor.CacheKeyToEvict</c> is a
/// single string, so sharing an entry would make one area's save evict another's. Each subclass names its
/// own key, and the registry evicts it through that subclass's <c>CacheKey</c>.
/// </para>
/// <para>
/// <b>The ceiling is load-bearing</b> (issue #168): the <c>[Range]</c> runs on the HTTP path only, so a row
/// left above it by a hand edit, a restore, or a save made before the ceiling narrowed would otherwise
/// reach the caller verbatim and break the very query the cap exists to keep answerable. The resolver
/// clamps it on read.
/// </para>
/// <para>
/// <b>A degraded result is deliberately NOT cached</b>: the value is also served by a claim-free read
/// endpoint that must fail closed, and a degraded answer must not outlive the fault by a further 30s.
/// </para>
/// </remarks>
/// <typeparam name="TLimits">The area's reading, built by <c>create</c> from the value and the degraded flag.</typeparam>
public abstract class IntLimitsLookup<TLimits>(
    OdysseyContext context,
    IMemoryCache cache,
    ILogger logger,
    string cacheKey,
    IntSettingSpec spec,
    string what,
    Func<int, bool, TLimits> create)
    where TLimits : class
{
    private readonly IntSettingResolver resolver = new(cache, logger, cacheKey);

    public async Task<TLimits> GetAsync(CancellationToken cancellationToken = default)
    {
        if (cache.TryGetValue(cacheKey, out TLimits? cached) && cached is not null)
        {
            return cached;
        }

        var (values, readFailed) = await resolver.ReadAsync(context, [spec.Key], what, cancellationToken);
        var resolved = resolver.Resolve(spec, values, readFailed);
        var limits = create(resolved.Value, resolved.IsDegraded);

        if (!resolved.IsDegraded)
        {
            cache.Set(cacheKey, limits, IntSettingResolver.CacheTtl);
        }

        return limits;
    }
}
