namespace Odyssey.Api;

/// <summary>
/// The per-user limits on starting a full-article extraction (issue #605 §5.4, S#4): one fixed window per method.
/// Deploy-time configuration, for the reason <see cref="FileAnalysisRateLimiting"/> gives.
/// </summary>
public static class NewsExtractionRateLimiting
{
    public const string StandardPolicy = "news-extraction-standard";

    public static IServiceCollection AddNewsExtractionRateLimiter(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddPerUserFixedWindowOptions<NewsExtractionStandardRateLimitOptions>(configuration, NewsExtractionStandardRateLimitOptions.SectionName);
        services.AddRateLimiter(options => options.AddPerUserFixedWindowPolicy<NewsExtractionStandardRateLimitOptions>(StandardPolicy));
        return services;
    }
}

/// <summary>Bound from <c>RateLimiting:NewsExtractionStandard</c>: 60 standard extractions per user per hour.</summary>
public sealed class NewsExtractionStandardRateLimitOptions()
    : PerUserFixedWindowRateLimitOptions(permitLimit: 60, windowSeconds: 3600)
{
    public const string SectionName = "RateLimiting:NewsExtractionStandard";
}
