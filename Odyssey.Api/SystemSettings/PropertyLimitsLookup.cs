using Microsoft.Extensions.Caching.Memory;
using Odyssey.Context;
using Odyssey.Core.Finance;
using Odyssey.Core.SystemSettings;
using Odyssey.Dtos;

namespace Odyssey.Api.SystemSettings;

/// <summary>
/// Backs <see cref="IPropertyLimitsLookup"/> (issue #167) through <see cref="IntLimitsLookup{TLimits}"/>, on
/// its own cache key: sharing one would make another area's save evict this entry.
/// </summary>
public sealed class PropertyLimitsLookup(
    OdysseyContext context,
    IMemoryCache cache,
    ILogger<PropertyLimitsLookup> logger)
    : IntLimitsLookup<PropertyLimits>(context, cache, logger, CacheKey, Spec, "property limits",
        (value, isDegraded) => new PropertyLimits(value, isDegraded)),
      IPropertyLimitsLookup
{
    internal const string CacheKey = "system-settings:property-limits";

    private static readonly IntSettingSpec Spec = new(
        SystemSettingsKeys.PropertyMaxSmartTagsPerProperty,
        SystemSettingsDefaults.PropertyMaxSmartTagsPerProperty,
        SystemSettingsBounds.PropertyMaxSmartTagsPerPropertyMin,
        SystemSettingsBounds.PropertyMaxSmartTagsPerPropertyMax);
}
