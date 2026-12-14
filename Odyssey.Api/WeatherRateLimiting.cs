using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Odyssey.Dtos.Weather;
using Odyssey.Dtos.Journal;

namespace Odyssey.Api;

/// <summary>
/// The two per-user limits on weather (issue #348 §5; issue #387). Some reads can trigger an on-demand MET request
/// for an untracked point, and the Admin's refresh, history purge and point delete each start outbound or bulk
/// work, so both are bounded. Deploy-time configuration for the reason <see cref="ProfileImageRateLimiting"/> gives.
/// </summary>
public static class WeatherRateLimiting
{
    public const string ReadPolicy = "weather-read";
    public const string RefreshPolicy = "weather-refresh";

    /// <summary>
    /// The event and entry weather batch reads (issue #430 §7.7): their own, tighter window, so a batch of up to
    /// <c>WeatherRules.BatchMaxIds</c> items cannot spend the single read's budget a hundred times over.
    /// </summary>
    public const string BatchPolicy = "weather-read-batch";

    /// <summary>
    /// <c>GET /api/weather/history</c> (issue #724 §5): the read window for every resolution, and at most one
    /// <c>resolution=Hour</c> read in flight per user, because an uncapped hourly read streams for as long as the
    /// stored hours last.
    /// </summary>
    public const string HistoryPolicy = "weather-history";

    public static IServiceCollection AddWeatherRateLimiter(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddPerUserFixedWindowOptions<WeatherReadRateLimitOptions>(configuration, WeatherReadRateLimitOptions.SectionName);
        services.AddPerUserFixedWindowOptions<WeatherRefreshRateLimitOptions>(configuration, WeatherRefreshRateLimitOptions.SectionName);
        services.AddPerUserFixedWindowOptions<WeatherReadBatchRateLimitOptions>(configuration, WeatherReadBatchRateLimitOptions.SectionName);

        // Its own AddRateLimiter call setting neither OnRejected nor GlobalLimiter, so it composes with the
        // others and inherits IdentityRateLimiting's RFC 7807 429.
        services.AddRateLimiter(options => options
            .AddPerUserFixedWindowPolicy<WeatherReadRateLimitOptions>(ReadPolicy)
            .AddPerUserFixedWindowPolicy<WeatherRefreshRateLimitOptions>(RefreshPolicy)
            .AddPerUserFixedWindowPolicy<WeatherReadBatchRateLimitOptions>(BatchPolicy)
            .AddPolicy(HistoryPolicy, HistoryPartition));

        return services;
    }

    private static RateLimitPartition<string> HistoryPartition(HttpContext context)
    {
        var limits = context.RequestServices.GetRequiredService<IOptions<WeatherReadRateLimitOptions>>().Value;
        var window = new FixedWindowRateLimiterOptions
        {
            PermitLimit = limits.PermitLimit,
            Window = TimeSpan.FromSeconds(limits.WindowSeconds),
            QueueLimit = 0,
        };
        var user = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unknown";
        return IsExempt(context.Request.Query["resolution"])
            ? RateLimitPartition.GetFixedWindowLimiter($"{HistoryPolicy}:{user}", _ => window)
            : RateLimitPartition.Get($"{HistoryPolicy}:hour:{user}", _ => new WeatherHourReadLimiter(window));
    }

    /// <summary>
    /// Fail closed (issue #724 §5): a request escapes the hourly limit only with exactly one <c>resolution</c> that
    /// names, case-insensitively as the model binder reads it, a known resolution other than <c>Hour</c>. A numeric
    /// value, a duplicate key, an unknown name or <c>Hour</c> in any case is limited.
    /// </summary>
    internal static bool IsExempt(Microsoft.Extensions.Primitives.StringValues values) =>
        values.Count == 1
        && values[0] is { Length: > 0 } value
        && !char.IsDigit(value[0]) && value[0] is not ('-' or '+') && !char.IsWhiteSpace(value[0])
        && Enum.TryParse<WeatherHistoryResolution>(value, ignoreCase: true, out var resolution)
        && Enum.IsDefined(resolution)
        && resolution != WeatherHistoryResolution.Hour;
}

/// <summary>Bound from <c>RateLimiting:WeatherRead</c>: 120 reads per user per minute.</summary>
public sealed class WeatherReadRateLimitOptions()
    : PerUserFixedWindowRateLimitOptions(permitLimit: 120, windowSeconds: 60)
{
    public const string SectionName = "RateLimiting:WeatherRead";
}

/// <summary>Bound from <c>RateLimiting:WeatherRefresh</c>: 6 refresh/purge/delete calls per user per 5 minutes.</summary>
public sealed class WeatherRefreshRateLimitOptions()
    : PerUserFixedWindowRateLimitOptions(permitLimit: 6, windowSeconds: 300)
{
    public const string SectionName = "RateLimiting:WeatherRefresh";
}

/// <summary>Bound from <c>RateLimiting:WeatherReadBatch</c>: 20 batch reads per user per minute (issue #430 §7.7).</summary>
public sealed class WeatherReadBatchRateLimitOptions()
    : PerUserFixedWindowRateLimitOptions(permitLimit: 20, windowSeconds: 60)
{
    public const string SectionName = "RateLimiting:WeatherReadBatch";
}
