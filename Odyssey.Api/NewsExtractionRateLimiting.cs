namespace Odyssey.Api;

/// <summary>
/// The per-user limits on starting a full-article extraction (issue #605 §5.4–§5.5, S#5): one fixed window per method.
/// Deploy-time configuration, for the reason <see cref="FileAnalysisRateLimiting"/> gives.
/// </summary>
public static class NewsExtractionRateLimiting
{
    public const string StandardPolicy = "news-extraction-standard";

    public const string AiPolicy = "news-extraction-ai";

    public static IServiceCollection AddNewsExtractionRateLimiter(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddPerUserFixedWindowOptions<NewsExtractionStandardRateLimitOptions>(configuration, NewsExtractionStandardRateLimitOptions.SectionName);
        services.AddPerUserFixedWindowOptions<NewsExtractionAiRateLimitOptions>(configuration, NewsExtractionAiRateLimitOptions.SectionName);
        services.AddRateLimiter(options =>
        {
            options.AddPerUserFixedWindowPolicy<NewsExtractionStandardRateLimitOptions>(StandardPolicy);
            options.AddPerUserFixedWindowPolicy<NewsExtractionAiRateLimitOptions>(AiPolicy);
        });
        return services;
    }
}

/// <summary>Bound from <c>RateLimiting:NewsExtractionStandard</c>: 60 standard extractions per user per hour.</summary>
public sealed class NewsExtractionStandardRateLimitOptions()
    : PerUserFixedWindowRateLimitOptions(permitLimit: 60, windowSeconds: 3600)
{
    public const string SectionName = "RateLimiting:NewsExtractionStandard";
}

/// <summary>Bound from <c>RateLimiting:NewsExtractionAi</c>: 5 AI extractions per user per hour.</summary>
public sealed class NewsExtractionAiRateLimitOptions()
    : PerUserFixedWindowRateLimitOptions(permitLimit: 5, windowSeconds: 3600)
{
    public const string SectionName = "RateLimiting:NewsExtractionAi";
}
