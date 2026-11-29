using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Odyssey.Core.Ai;

namespace Odyssey.Core.Internet.News.Extraction;

public static class NewsAiExtractionServiceCollectionExtensions
{
    /// <summary>
    /// The AI full-article extraction graph both hosts share (issue #605 Phase 2, §7.8): the settings lookup, the AI step
    /// and the provider on its OWN named client and circuit breaker, so neither statement analysis nor recipe import can
    /// open it, nor the reverse. The caller must also call <c>AddFileAnalysis</c>, which registers the processor settings
    /// and the transport timeout. The API also registers <see cref="NewsAiExtractionService"/>; only the worker sends.
    /// Not <see cref="Fetching.NewsEgress"/>: this is processor traffic to the administrator's endpoint, not feed traffic.
    /// </summary>
    public static IServiceCollection AddNewsAiExtraction(this IServiceCollection services)
    {
        services.TryAddScoped<INewsAiExtractionSettingsLookup, NewsAiExtractionSettingsLookup>();
        services.TryAddScoped<NewsAiExtractionStep>();
        services.TryAddTransient<ClaudeApiKeyHandler>();
        services.TryAddTransient<NewsAiTransmissionCounter>();

        var client = services.AddHttpClient<INewsAiExtractionProvider, ClaudeNewsArticleExtractionProvider>(http =>
        {
            // No BaseAddress: the destination is admin-editable and comes from the request's checked snapshot.
            http.DefaultRequestHeaders.Add("anthropic-version", "2023-06-01");
            http.Timeout = Timeout.InfiniteTimeSpan;
        })
            // Redirects are never followed: the key and the page would travel to an unconfigured host.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            // Outside the resilience pipeline: a missing key is not transient and must not count against the breaker.
            .AddHttpMessageHandler<ClaudeApiKeyHandler>();
        client.AddStandardResilienceHandler()
            .Configure((resilience, sp) =>
            {
                var timeout = Math.Min(sp.GetRequiredService<AiTransportOptions>().TimeoutSeconds, NewsExtractionTiming.MaxAiTimeoutSeconds);
                var attempt = TimeSpan.FromSeconds(timeout);
                resilience.AttemptTimeout.Timeout = attempt;
                resilience.TotalRequestTimeout.Timeout = NewsExtractionTiming.AiTotalRequestTimeout(timeout);
                resilience.CircuitBreaker.SamplingDuration = attempt * 2;

                // ONE transport retry, and only on 429, 503 and 529 — the repeat transmission the consent names.
                resilience.Retry.MaxRetryAttempts = 1;
                resilience.Retry.ShouldHandle = args => ValueTask.FromResult(
                    args.Outcome.Result is { } response && (int)response.StatusCode is 429 or 503 or 529);
            });

        // INSIDE the pipeline, after the retry strategy: it sees each transmission, so `Retried` is observed (N7).
        client.AddHttpMessageHandler<NewsAiTransmissionCounter>();
        return services;
    }
}
