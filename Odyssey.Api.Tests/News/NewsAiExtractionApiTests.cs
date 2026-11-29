using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;
using Xunit;
using static Odyssey.Api.Tests.News.NewsApiTestSupport;

namespace Odyssey.Api.Tests.News;

/// <summary>
/// AI full-article extraction over HTTP (issue #605 Phase 2, §5.5–§5.6), on EF InMemory: the claim before the body, the
/// consent, the switch, the credential, the disclosure, the day cap and the options. The worker side (re-checks, the
/// stamp, the send) is covered in <c>Odyssey.Core.Tests</c>.
/// </summary>
public class NewsAiExtractionApiTests(NewsAiExtractionApiTests.Host host) : SharedApiHostTests<NewsAiExtractionApiTests.Host>(host)
{
    private const string Articles = "/api/news-articles";
    private const string Options = "/api/news-ai-extraction/options";

    private static readonly string[] AiExtractors = [.. AllNewsClaims, PermissionClaims.NewsExtractAi];

    private static string Ai(Guid id) => $"{Articles}/{id}/extractions/ai";

    private async Task<(OdysseyApiFactory Factory, Guid Article)> SeedAsync(bool enabled = true, string[]? claims = null)
    {
        Factory.Secrets.State = SecretReadState.Found;
        var factory = Factory.ForCaller(claims ?? AiExtractors);
        if (enabled)
        {
            await factory.SetSystemSettingAsync(SystemSettingsKeys.NewsAiExtractionEnabled, "true");
        }

        var feed = await factory.SeedFeedAsync(url: $"https://{Guid.NewGuid():N}.example.org/rss");
        var article = (await factory.SeedArticlesAsync(feed, 1, "Story")).Single();
        await factory.WithContextAsync(async context =>
        {
            var row = await context.NewsArticles.SingleAsync(a => a.NewsArticleId == article);
            row.Link = "https://www.example.com/story/1";
            await context.SaveChangesAsync();
        });
        return (factory, article);
    }

    private static async Task<string> VersionAsync(HttpClient client) =>
        (await (await client.GetAsync(Options)).ReadAsync<NewsAiExtractionOptions>()).DisclosureVersion;

    private static Task<HttpResponseMessage> RequestAsync(HttpClient client, Guid id, object body) => client.PostAsJsonAsync(Ai(id), body);

    // ── Claims ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Without_news_extract_ai_both_endpoints_are_403_even_with_an_invalid_body()
    {
        var (factory, article) = await SeedAsync(claims: [.. AllNewsClaims, PermissionClaims.NewsExtract]);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await RequestAsync(client, article, new { consent = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Options)).StatusCode);
        Assert.Empty(await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().ToListAsync()));
    }

    [Fact]
    public async Task A_guest_is_refused_both_endpoints()
    {
        var (factory, article) = await SeedAsync(claims: [.. Odyssey.Context.Authorization.RolePermissions.GuestClaims]);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await RequestAsync(client, article, new { consent = true, disclosureVersion = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Options)).StatusCode);
    }

    // ── The request ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_consented_request_is_202_with_its_location_and_stamps_the_disclosure_and_destination()
    {
        var (factory, article) = await SeedAsync();
        using var client = factory.CreateClient();
        var version = await VersionAsync(client);

        var response = await RequestAsync(client, article, new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(Ai(article), response.Headers.Location?.OriginalString);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var summary = await response.ReadAsync<NewsArticleExtractionSummary>();
        Assert.Equal((NewsExtractionMethod.Ai, NewsExtractionStatus.Queued), (summary.Method, summary.Status));
        var row = await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().SingleAsync());
        Assert.Equal(version, row.RequestDisclosureVersion);
        Assert.False(string.IsNullOrEmpty(row.RequestBaseUrlOrigin));
        Assert.Null(row.TransferStartedAtUtc);

        // A repeat while queued returns the same row; nothing is sent from the API, so no transfer exists.
        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(client, article, new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version })).StatusCode);
        Assert.Single(await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().ToListAsync()));
        Assert.Empty(await factory.WithContextAsync(c => c.NewsAiExtractionTransfers.AsNoTracking().ToListAsync()));
    }

    [Fact]
    public async Task Consent_false_or_missing_is_400_and_queues_nothing()
    {
        var (factory, article) = await SeedAsync();
        using var client = factory.CreateClient();
        var version = await VersionAsync(client);

        var refused = await RequestAsync(client, article, new { consent = false, disclosureVersion = version });
        var missing = await RequestAsync(client, article, new { disclosureVersion = version });
        var noVersion = await RequestAsync(client, article, new { consent = true });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.True((await refused.ProblemAsync()).HasError("consent"));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noVersion.StatusCode);
        Assert.Empty(await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().ToListAsync()));
    }

    [Fact]
    public async Task The_switch_off_is_503_disabled()
    {
        var (factory, article) = await SeedAsync(enabled: false);
        using var client = factory.CreateClient();
        var version = await VersionAsync(client);

        var response = await RequestAsync(client, article, new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(NewsErrorCodes.AiExtractionDisabled, (await response.ProblemAsync()).Code());
    }

    [Theory]
    [InlineData(SecretReadState.NotSet)]
    [InlineData(SecretReadState.Unreadable)]
    public async Task A_credential_not_set_or_unreadable_is_409_unavailable(SecretReadState state)
    {
        var (factory, article) = await SeedAsync();
        using var client = factory.CreateClient();
        var version = await VersionAsync(client);
        Factory.Secrets.State = state;

        var response = await RequestAsync(client, article, new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(NewsErrorCodes.AiExtractionUnavailable, (await response.ProblemAsync()).Code());
    }

    [Fact]
    public async Task A_stale_disclosure_version_is_409_disclosure_changed()
    {
        var (factory, article) = await SeedAsync();
        using var client = factory.CreateClient();

        var response = await RequestAsync(client, article, new NewsAiExtractionRequest { Consent = true, DisclosureVersion = "stale-version" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(NewsErrorCodes.AiExtractionDisclosureChanged, (await response.ProblemAsync()).Code());
    }

    [Fact]
    public async Task The_day_cap_counts_sends_and_pending_requests_and_answers_429_with_retry_after()
    {
        var (factory, article) = await SeedAsync();
        await factory.SetSystemSettingAsync(SystemSettingsKeys.NewsAiExtractionMaxPerDay, "2");
        await factory.WithContextAsync(async c =>
        {
            c.NewsAiExtractionUsage.Add(new NewsAiExtractionUsage { UsageDateUtc = DateTime.UtcNow.Date, SentCount = 1 });
            await c.SaveChangesAsync();
        });
        using var client = factory.CreateClient();
        var version = await VersionAsync(client);
        var feed = await factory.WithContextAsync(c => c.NewsArticles.AsNoTracking().Where(a => a.NewsArticleId == article).Select(a => a.NewsFeedId).SingleAsync());
        var second = (await factory.SeedArticlesAsync(feed, 1, "Other")).Single();
        await factory.WithContextAsync(async c =>
        {
            (await c.NewsArticles.SingleAsync(a => a.NewsArticleId == second)).Link = "https://www.example.com/story/2";
            await c.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(client, article, new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version })).StatusCode);
        var capped = await RequestAsync(client, second, new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version });

        Assert.Equal(HttpStatusCode.TooManyRequests, capped.StatusCode);
        Assert.Equal(NewsErrorCodes.AiExtractionDailyCap, (await capped.ProblemAsync()).Code());
        var retryAfter = capped.Headers.RetryAfter?.Delta;
        Assert.NotNull(retryAfter);
        Assert.InRange(retryAfter!.Value.TotalSeconds, 1, 86_400);
        var options = await (await client.GetAsync(Options)).ReadAsync<NewsAiExtractionOptions>();
        Assert.Equal((2, 0), (options.MaxPerDay, options.RemainingToday));
    }

    [Fact]
    public async Task A_repeat_while_queued_returns_the_row_even_with_the_day_cap_full()
    {
        var (factory, article) = await SeedAsync();
        await factory.SetSystemSettingAsync(SystemSettingsKeys.NewsAiExtractionMaxPerDay, "1");
        using var client = factory.CreateClient();
        var version = await VersionAsync(client);
        var request = new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version };

        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(client, article, request)).StatusCode);
        var repeat = await RequestAsync(client, article, request);

        Assert.Equal(HttpStatusCode.Accepted, repeat.StatusCode);
        Assert.Equal(NewsExtractionStatus.Queued, (await repeat.ReadAsync<NewsArticleExtractionSummary>()).Status);
        Assert.Single(await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().ToListAsync()));
    }

    [Fact]
    public async Task An_unknown_article_is_404_and_a_feed_switched_off_is_409()
    {
        var (factory, article) = await SeedAsync();
        using var client = factory.CreateClient();
        var version = await VersionAsync(client);
        var body = new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version };

        Assert.Equal(HttpStatusCode.NotFound, (await RequestAsync(client, Guid.NewGuid(), body)).StatusCode);
        await factory.WithContextAsync(async c =>
        {
            foreach (var feed in await c.NewsFeeds.ToListAsync())
            {
                feed.ExtractionMode = NewsExtractionMode.Off;
            }

            await c.SaveChangesAsync();
        });
        var off = await RequestAsync(client, article, body);
        Assert.Equal(HttpStatusCode.Conflict, off.StatusCode);
        Assert.Equal(NewsErrorCodes.ExtractionOff, (await off.ProblemAsync()).Code());
    }

    // ── Options ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_options_carry_the_disclosure_the_cap_and_the_input_limit_and_are_no_store()
    {
        var (factory, _) = await SeedAsync();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(Options);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var options = await response.ReadAsync<NewsAiExtractionOptions>();
        Assert.True(options.Enabled);
        Assert.False(string.IsNullOrEmpty(options.Processor));
        Assert.False(string.IsNullOrEmpty(options.ProcessorRegion));
        Assert.False(string.IsNullOrEmpty(options.LawfulBasis));
        Assert.Contains("If the service is busy, the request is sent once more.", options.DisclosureText, StringComparison.Ordinal);
        Assert.Equal(NewsLimits.MaxDisclosureVersionLength, options.DisclosureVersion.Length);
        Assert.Equal((SystemSettingsDefaults.NewsAiExtractionMaxPerDay, SystemSettingsDefaults.NewsAiExtractionMaxPerDay), (options.MaxPerDay, options.RemainingToday));
        Assert.InRange(options.MaxInputChars, 1, NewsLimits.MaxAiExtractionInputChars);
    }

    [Fact]
    public async Task The_options_report_disabled_when_the_switch_is_off_or_the_key_is_missing()
    {
        var (factory, _) = await SeedAsync(enabled: false);
        using var client = factory.CreateClient();

        Assert.False((await (await client.GetAsync(Options)).ReadAsync<NewsAiExtractionOptions>()).Enabled);
        await factory.SetSystemSettingAsync(SystemSettingsKeys.NewsAiExtractionEnabled, "true");
        Factory.Secrets.State = SecretReadState.NotSet;
        Assert.False((await (await client.GetAsync(Options)).ReadAsync<NewsAiExtractionOptions>()).Enabled);
    }

    [Fact]
    public void The_ai_rate_limit_defaults_to_five_per_user_per_hour()
    {
        var options = new NewsExtractionAiRateLimitOptions();

        Assert.Equal((5, 3600), (options.PermitLimit, options.WindowSeconds));
        Assert.Equal("news-extraction-ai", NewsExtractionRateLimiting.AiPolicy);
    }

    /// <summary>A key reader a test can switch between found, not set and unreadable.</summary>
    public sealed class SwitchableSecrets : ISecretSettingsReader
    {
        public SecretReadState State { get; set; } = SecretReadState.Found;

        public Task<SecretResult> GetAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(key != SecretSettingKeys.FileAnalysisApiKey ? SecretResult.NotSet : State switch
            {
                SecretReadState.Found => SecretResult.Found("test-key"),
                SecretReadState.Unreadable => SecretResult.Unreadable,
                _ => SecretResult.NotSet,
            });
    }

    public sealed class Host() : OdysseyApiFactory([], configureServices: services =>
    {
        services.RemoveAll<ISecretSettingsReader>();
        services.AddSingleton<ISecretSettingsReader>(SharedSecrets);
    })
    {
        private static readonly SwitchableSecrets SharedSecrets = new();

        public SwitchableSecrets Secrets => SharedSecrets;

        public override async Task ResetStoreAsync()
        {
            SharedSecrets.State = SecretReadState.Found;
            await base.ResetStoreAsync();
        }
    }
}
