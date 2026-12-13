using Microsoft.Extensions.Caching.Memory;
using Odyssey.Context;
using Odyssey.Core.Finance;
using Odyssey.Core.SystemSettings;
using Odyssey.Dtos;

namespace Odyssey.Api.SystemSettings;

/// <summary>
/// Backs <see cref="IAccountLimitsLookup"/> (issue #434 key 15) through <see cref="IntLimitsLookup{TLimits}"/>,
/// which records the read-path clamp, the TTL and why a degraded result is not cached.
/// </summary>
public sealed class AccountLimitsLookup(
    OdysseyContext context,
    IMemoryCache cache,
    ILogger<AccountLimitsLookup> logger)
    : IntLimitsLookup<AccountLimits>(context, cache, logger, CacheKey, Spec, "account limits",
        (value, isDegraded) => new AccountLimits(value, isDegraded)),
      IAccountLimitsLookup
{
    internal const string CacheKey = "system-settings:account-limits";

    private static readonly IntSettingSpec Spec = new(
        SystemSettingsKeys.AccountMaxSmartTagsPerAccount,
        SystemSettingsDefaults.AccountMaxSmartTagsPerAccount,
        SystemSettingsBounds.AccountMaxSmartTagsPerAccountMin,
        SystemSettingsBounds.AccountMaxSmartTagsPerAccountMax);
}
