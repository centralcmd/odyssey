using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos;

namespace Odyssey.Core.SystemSettings;

/// <summary>
/// Backs <see cref="IWeatherSettingsLookup"/> (issue #348 §11) on the shared 30s TTL, evicted by
/// <c>SystemSettingsService</c> when any of the five rows changes.
///
/// <para>
/// <strong>The contact fails closed.</strong> A stored contact the shape rule rejects reads as "not set", so
/// no MET request is made with it — it never reaches a request header. The interval's conservative
/// direction is <strong>larger</strong> (fewer requests); the tracked cap's is <strong>smaller</strong>.
/// A degraded resolution is not cached, so recovery is immediate on the next good read.
/// </para>
/// </summary>
public sealed class WeatherSettingsLookup(
    OdysseyContext context,
    IMemoryCache cache,
    ILogger<WeatherSettingsLookup> logger) : IWeatherSettingsLookup
{
    public const string CacheKey = "system-settings:weather";

    /// <summary>The keys this entry serves; <c>SystemSettingsCacheEvictionTests</c> reads it.</summary>
    private static readonly string[] Keys =
    [
        SystemSettingsKeys.WeatherUserAgentContact,
        SystemSettingsKeys.WeatherRefreshIntervalMinutes,
        SystemSettingsKeys.WeatherMaxTrackedPoints,
        SystemSettingsKeys.WeatherNearestMaxDistanceKm,
        SystemSettingsKeys.WeatherDefaultPointId,
        SystemSettingsKeys.WeatherAlertsRefreshIntervalMinutes,
        SystemSettingsKeys.WeatherAirQualityRefreshIntervalMinutes,
        SystemSettingsKeys.WeatherFeedBackfillDailyLimit,
        SystemSettingsKeys.WeatherHourlyDailyRequestLimit,
        SystemSettingsKeys.WeatherAlertsLanguage,
    ];

    private static readonly IntSettingSpec Interval = new(
        SystemSettingsKeys.WeatherRefreshIntervalMinutes,
        SystemSettingsDefaults.WeatherRefreshIntervalMinutes,
        SystemSettingsBounds.WeatherRefreshIntervalMinutesMin,
        SystemSettingsBounds.WeatherRefreshIntervalMinutesMax,
        ConservativeDirection.Larger);

    private static readonly IntSettingSpec MaxTracked = new(
        SystemSettingsKeys.WeatherMaxTrackedPoints,
        SystemSettingsDefaults.WeatherMaxTrackedPoints,
        SystemSettingsBounds.WeatherMaxTrackedPointsMin,
        SystemSettingsBounds.WeatherMaxTrackedPointsMax);

    /// <summary>Issue #665: the conservative direction is smaller, so a fault never widens which points a place may use.</summary>
    private static readonly IntSettingSpec NearestMaxDistance = new(
        SystemSettingsKeys.WeatherNearestMaxDistanceKm,
        SystemSettingsDefaults.WeatherNearestMaxDistanceKm,
        SystemSettingsBounds.WeatherNearestMaxDistanceKmMin,
        SystemSettingsBounds.WeatherNearestMaxDistanceKmMax);

    /// <summary>Issue #696: polling intervals resolve longer when degraded.</summary>
    private static readonly IntSettingSpec AlertsInterval = new(
        SystemSettingsKeys.WeatherAlertsRefreshIntervalMinutes,
        SystemSettingsDefaults.WeatherAlertsRefreshIntervalMinutes,
        SystemSettingsBounds.WeatherAlertsRefreshIntervalMinutesMin,
        SystemSettingsBounds.WeatherAlertsRefreshIntervalMinutesMax,
        ConservativeDirection.Larger);

    private static readonly IntSettingSpec AirQualityInterval = new(
        SystemSettingsKeys.WeatherAirQualityRefreshIntervalMinutes,
        SystemSettingsDefaults.WeatherAirQualityRefreshIntervalMinutes,
        SystemSettingsBounds.WeatherAirQualityRefreshIntervalMinutesMin,
        SystemSettingsBounds.WeatherAirQualityRefreshIntervalMinutesMax,
        ConservativeDirection.Larger);

    /// <summary>Issue #696: the daily limit resolves smaller when degraded, so a fault never raises the request volume.</summary>
    private static readonly IntSettingSpec BackfillDailyLimit = new(
        SystemSettingsKeys.WeatherFeedBackfillDailyLimit,
        SystemSettingsDefaults.WeatherFeedBackfillDailyLimit,
        SystemSettingsBounds.WeatherFeedBackfillDailyLimitMin,
        SystemSettingsBounds.WeatherFeedBackfillDailyLimitMax);

    /// <summary>Issue #724: like the backfill limit, a degraded read resolves smaller.</summary>
    private static readonly IntSettingSpec HourlyDailyLimit = new(
        SystemSettingsKeys.WeatherHourlyDailyRequestLimit,
        SystemSettingsDefaults.WeatherHourlyDailyRequestLimit,
        SystemSettingsBounds.WeatherHourlyDailyRequestLimitMin,
        SystemSettingsBounds.WeatherHourlyDailyRequestLimitMax);

    private readonly IntSettingResolver resolver = new(cache, logger, CacheKey);

    public async Task<WeatherSettings> GetAsync(CancellationToken cancellationToken = default)
    {
        if (cache.TryGetValue(CacheKey, out WeatherSettings? cached) && cached is not null)
        {
            return cached;
        }

        var (values, readFailed) = await resolver.ReadAsync(context, Keys, "weather settings", cancellationToken);
        var interval = resolver.Resolve(Interval, values, readFailed);
        var maxTracked = resolver.Resolve(MaxTracked, values, readFailed);
        var nearest = resolver.Resolve(NearestMaxDistance, values, readFailed);
        var alertsInterval = resolver.Resolve(AlertsInterval, values, readFailed);
        var airQualityInterval = resolver.Resolve(AirQualityInterval, values, readFailed);
        var backfillLimit = resolver.Resolve(BackfillDailyLimit, values, readFailed);
        var hourlyLimit = resolver.Resolve(HourlyDailyLimit, values, readFailed);

        var degraded = readFailed || interval.IsDegraded || maxTracked.IsDegraded || nearest.IsDegraded
            || alertsInterval.IsDegraded || airQualityInterval.IsDegraded || backfillLimit.IsDegraded
            || hourlyLimit.IsDegraded;
        string? contact = null;
        if (values.TryGetValue(SystemSettingsKeys.WeatherUserAgentContact, out var storedContact) && storedContact.Length > 0)
        {
            if (WeatherRules.ValidateContact(storedContact) is null)
            {
                contact = storedContact;
            }
            else
            {
                degraded = true;
                logger.LogError("The stored weather contact is not a usable email or https URL; weather fetching is off until it is fixed.");
            }
        }

        Guid? householdDefault = null;
        if (values.TryGetValue(SystemSettingsKeys.WeatherDefaultPointId, out var storedDefault) && storedDefault.Length > 0)
        {
            if (Guid.TryParse(storedDefault, out var id))
            {
                householdDefault = id;
            }
            else
            {
                degraded = true;
            }
        }

        var language = SystemSettingsDefaults.WeatherAlertsLanguage;
        if (values.TryGetValue(SystemSettingsKeys.WeatherAlertsLanguage, out var storedLanguage))
        {
            if (WeatherRules.ValidateAlertsLanguage(storedLanguage) is null)
            {
                language = storedLanguage;
            }
            else
            {
                degraded = true;
            }
        }

        var settings = new WeatherSettings(
            contact, interval.Value, maxTracked.Value, householdDefault, degraded, nearest.Value,
            alertsInterval.Value, airQualityInterval.Value, backfillLimit.Value, language,
            hourlyLimit.Value);
        if (!degraded)
        {
            cache.Set(CacheKey, settings, IntSettingResolver.CacheTtl);
        }

        return settings;
    }
}
