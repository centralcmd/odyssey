using Microsoft.Extensions.Caching.Memory;
using Odyssey.Context;
using Odyssey.Core.Finance;
using Odyssey.Core.SystemSettings;
using Odyssey.Dtos;

namespace Odyssey.Api.SystemSettings;

/// <summary>
/// Backs <see cref="IContractLimitsLookup"/> (issue #166) through <see cref="IntLimitsLookup{TLimits}"/>, on
/// its own cache key: sharing one would make another area's save evict this entry.
/// </summary>
public sealed class ContractLimitsLookup(
    OdysseyContext context,
    IMemoryCache cache,
    ILogger<ContractLimitsLookup> logger)
    : IntLimitsLookup<ContractLimits>(context, cache, logger, CacheKey, Spec, "contract limits",
        (value, isDegraded) => new ContractLimits(value, isDegraded)),
      IContractLimitsLookup
{
    internal const string CacheKey = "system-settings:contract-limits";

    private static readonly IntSettingSpec Spec = new(
        SystemSettingsKeys.ContractMaxSmartTagsPerContract,
        SystemSettingsDefaults.ContractMaxSmartTagsPerContract,
        SystemSettingsBounds.ContractMaxSmartTagsPerContractMin,
        SystemSettingsBounds.ContractMaxSmartTagsPerContractMax);
}
