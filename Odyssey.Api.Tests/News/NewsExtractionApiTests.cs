using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Context.Authorization;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;
using Xunit;
using static Odyssey.Api.Tests.News.NewsApiTestSupport;

namespace Odyssey.Api.Tests.News;

/// <summary>
/// Full-article extraction over HTTP (issue #605 §5.1–§5.4), on EF InMemory: the feed's mode and threshold, the request
/// rules, the article detail's block and the copy read. The worker side (claim, fetch, store) is covered in Core.
/// </summary>
public class NewsExtractionApiTests(NewsExtractionApiTests.Host host) : SharedApiHostTests<NewsExtractionApiTests.Host>(host)
{
    private const string Articles = "/api/news-articles";
    private const string Feeds = "/api/news-feeds";

    private static readonly string[] Extractors = [.. AllNewsClaims, PermissionClaims.NewsExtract];

    private static string Standard(Guid id) => $"{Articles}/{id}/extractions/standard";

    private static Task<HttpResponseMessage> RequestAsync(HttpClient client, Guid id, NewsExtractionTrigger trigger = NewsExtractionTrigger.User) =>
        client.PostAsJsonAsync(Standard(id), new NewsStandardExtractionRequest { Trigger = trigger });

    private async Task<(OdysseyApiFactory Factory, Guid Feed, Guid Article)> SeedAsync(
        NewsExtractionMode mode = NewsExtractionMode.Manual, string? link = "https://www.example.com/story/1", int bodyLength = 120,
        string[]? claims = null)
    {
        var factory = Factory.ForCaller(claims ?? Extractors);
        var feed = await factory.SeedFeedAsync(url: $"https://{Guid.NewGuid():N}.example.org/rss");
        var article = (await factory.SeedArticlesAsync(feed, 1, "Story")).Single();
        await factory.WithContextAsync(async context =>
        {
            (await context.NewsFeeds.SingleAsync(f => f.NewsFeedId == feed)).ExtractionMode = mode;
            var row = await context.NewsArticles.SingleAsync(a => a.NewsArticleId == article);
            row.Link = link;
            row.BodyLength = bodyLength;
            await context.SaveChangesAsync();
        });
        return (factory, feed, article);
    }

    // ── Claims ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Extract_is_held_by_Admin_Owner_and_User_and_every_holder_also_reads_news()
    {
        foreach (var role in new[] { RolePermissions.AdminClaims, RolePermissions.OwnerClaims, RolePermissions.UserClaims })
        {
            Assert.Contains(PermissionClaims.NewsExtract, role);
            Assert.Contains(PermissionClaims.NewsExtractAi, role);
            Assert.Contains(PermissionClaims.NewsRead, role);
        }

        Assert.DoesNotContain(PermissionClaims.NewsExtract, RolePermissions.GuestClaims);
        Assert.DoesNotContain(PermissionClaims.NewsExtractAi, RolePermissions.GuestClaims);
    }

    [Fact]
    public async Task A_reader_without_news_extract_is_refused_the_request_but_may_read()
    {
        var (factory, _, article) = await SeedAsync(claims: ReadOnly);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await RequestAsync(client, article)).StatusCode);
        var read = await client.GetAsync(Standard(article));
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(NewsErrorCodes.ExtractionNotFound, (await read.ProblemAsync()).Code());
        Assert.Equal(0, await factory.WithContextAsync(c => c.NewsArticleExtractions.CountAsync()));
    }

    // ── The request (§5.4) ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_request_queues_one_row_answers_202_with_its_location_and_a_repeat_enqueues_nothing()
    {
        var (factory, _, article) = await SeedAsync();
        using var client = factory.CreateClient();

        var first = await RequestAsync(client, article);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(Standard(article), first.Headers.Location?.OriginalString);
        var summary = await first.ReadAsync<NewsArticleExtractionSummary>();
        Assert.Equal((NewsExtractionMethod.Standard, NewsExtractionStatus.Queued, false), (summary.Method, summary.Status, summary.HasCopy));

        var again = await RequestAsync(client, article);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        var rows = await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().ToListAsync());
        var row = Assert.Single(rows);
        Assert.Equal((TestAuthHandler.DefaultActorUserId, NewsExtractionTrigger.User), (row.RequestedByUserId, row.Trigger));
        Assert.NotEmpty(row.LinkHostKeyHash);

        var detail = await (await client.GetAsync($"{Articles}/{article}")).ReadAsync<NewsArticleDetail>();
        Assert.Equal((NewsExtractionMode.Manual, true, false), (detail.Extraction.FeedMode, detail.Extraction.HasLink, detail.Extraction.AutoEligible));
        Assert.Equal(NewsExtractionStatus.Queued, detail.Extraction.Standard?.Status);
        Assert.Null(detail.Extraction.Ai);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("mailto:editor@example.com")]
    [InlineData("not a url")]
    public async Task An_article_without_a_fetchable_link_is_409_no_link(string? link)
    {
        var (factory, _, article) = await SeedAsync(link: link);
        using var client = factory.CreateClient();

        var response = await RequestAsync(client, article);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(NewsErrorCodes.ExtractionNoLink, (await response.ProblemAsync()).Code());
        var detail = await (await client.GetAsync($"{Articles}/{article}")).ReadAsync<NewsArticleDetail>();
        Assert.False(detail.Extraction.HasLink);
    }

    [Fact]
    public async Task A_feed_switched_off_is_409_off()
    {
        var (factory, _, article) = await SeedAsync(NewsExtractionMode.Off);
        using var client = factory.CreateClient();

        var response = await RequestAsync(client, article);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(NewsErrorCodes.ExtractionOff, (await response.ProblemAsync()).Code());
    }

    [Fact]
    public async Task Auto_runs_once_on_an_Auto_feed_below_the_threshold_and_User_is_always_allowed()
    {
        var (factory, _, article) = await SeedAsync(NewsExtractionMode.Auto, bodyLength: 120);
        using var client = factory.CreateClient();
        var before = await (await client.GetAsync($"{Articles}/{article}")).ReadAsync<NewsArticleDetail>();
        Assert.True(before.Extraction.AutoEligible);

        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(client, article, NewsExtractionTrigger.Auto)).StatusCode);
        await factory.WithContextAsync(async c =>
        {
            var row = await c.NewsArticleExtractions.SingleAsync();
            row.Status = NewsExtractionStatus.Failed;
            row.FailureCode = NewsExtractionFailureCodes.Network;
            await c.SaveChangesAsync();
        });

        var second = await RequestAsync(client, article, NewsExtractionTrigger.Auto);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(NewsErrorCodes.ExtractionAutoNotEligible, (await second.ProblemAsync()).Code());
        var retry = await RequestAsync(client, article);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal((NewsExtractionStatus.Queued, null), await factory.WithContextAsync(async c =>
        {
            var row = await c.NewsArticleExtractions.AsNoTracking().SingleAsync();
            return (row.Status, row.FailureCode);
        }));
    }

    [Theory]
    [InlineData(NewsExtractionMode.Manual, 120)]
    [InlineData(NewsExtractionMode.Auto, 500)]
    [InlineData(NewsExtractionMode.Auto, 4_000)]
    public async Task Auto_is_409_unless_the_feed_is_Auto_and_the_body_is_below_the_threshold(NewsExtractionMode mode, int bodyLength)
    {
        var (factory, _, article) = await SeedAsync(mode, bodyLength: bodyLength);
        using var client = factory.CreateClient();

        var response = await RequestAsync(client, article, NewsExtractionTrigger.Auto);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(NewsErrorCodes.ExtractionAutoNotEligible, (await response.ProblemAsync()).Code());
    }

    [Fact]
    public async Task A_missing_or_unknown_trigger_is_400_and_an_unknown_article_404()
    {
        var (factory, _, article) = await SeedAsync();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(Standard(article), JsonBody(new { }))).StatusCode);
        var unknown = await client.PostAsync(Standard(article), JsonBody(new { trigger = "Sometimes" }));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RequestAsync(client, Guid.NewGuid())).StatusCode);
        Assert.Equal(0, await factory.WithContextAsync(c => c.NewsArticleExtractions.CountAsync()));
    }

    [Fact]
    public async Task The_fifty_first_queued_request_of_one_user_is_429_queue_full()
    {
        var (factory, feed, article) = await SeedAsync();
        await factory.WithContextAsync(async c =>
        {
            for (var i = 0; i < NewsLimits.MaxQueuedExtractionsPerUser; i++)
            {
                c.NewsArticleExtractions.Add(new NewsArticleExtraction
                {
                    NewsArticleExtractionId = Guid.NewGuid(),
                    NewsArticleId = Guid.NewGuid(),
                    Method = NewsExtractionMethod.Standard,
                    Status = NewsExtractionStatus.Queued,
                    Trigger = NewsExtractionTrigger.User,
                    RequestedAtUtc = Base,
                    RequestedByUserId = TestAuthHandler.DefaultActorUserId,
                    Generation = Guid.NewGuid(),
                    LinkHostKeyHash = new byte[32],
                });
            }

            await c.SaveChangesAsync();
        });
        using var client = factory.CreateClient();

        var response = await RequestAsync(client, article);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(NewsErrorCodes.ExtractionQueueFull, (await response.ProblemAsync()).Code());
    }

    // ── The copy (§5.3) ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_copy_reads_its_text_and_only_its_own_images_and_the_feed_images_exclude_them()
    {
        var (factory, feed, article) = await SeedAsync();
        var feedImage = await factory.SeedImageAsync(feed, article, [1, 2, 3]);
        var extractionId = Guid.NewGuid();
        await factory.WithContextAsync(async c =>
        {
            var source = await c.NewsArticles.AsNoTracking().SingleAsync(a => a.NewsArticleId == article);
            c.NewsArticleExtractions.Add(new NewsArticleExtraction
            {
                NewsArticleExtractionId = extractionId,
                NewsArticleId = article,
                Method = NewsExtractionMethod.Standard,
                Status = NewsExtractionStatus.Succeeded,
                Trigger = NewsExtractionTrigger.User,
                RequestedAtUtc = Base,
                CompletedAtUtc = Base.AddSeconds(5),
                Generation = Guid.NewGuid(),
                LinkHostKeyHash = new byte[32],
                CopyExtractedAtUtc = Base.AddSeconds(5),
                CopyTextLength = 11,
                CopyFetchedHost = "www.example.com",
                CopyLanguage = "nb",
                CopySourceContentHash = source.ContentHash,
                CopySourceLinkKeyHash = source.LinkKeyHash,
            });
            await c.SaveChangesAsync();
        });
        var textFile = await factory.SeedTextAsync(feed, article, "Full story.");
        var pageImage = await factory.SeedImageAsync(feed, article, [4, 5, 6]);
        await factory.WithContextAsync(async c =>
        {
            var file = await c.NewsArticleFiles.SingleAsync(f => f.NewsArticleFileId == textFile);
            file.Kind = NewsArticleFileKind.ExtractedText;
            file.NewsArticleExtractionId = extractionId;
            var image = await c.NewsArticleImages.SingleAsync(i => i.NewsArticleImageId == pageImage);
            image.Origin = NewsArticleImageOrigin.ExtractedPage;
            image.NewsArticleExtractionId = extractionId;
            image.Position = null;
            await c.SaveChangesAsync();
        });
        using var client = factory.CreateClient();

        var copy = await (await client.GetAsync(Standard(article))).ReadAsync<NewsArticleExtractionDetail>();

        Assert.Equal(("Full story.", false, false, false), (copy.Text, copy.TextUnavailable, copy.AiExtracted, copy.CopyIsStale));
        Assert.Equal(("www.example.com", "nb", true), (copy.FetchedHost, copy.Language, copy.HasCopy));
        Assert.Equal([pageImage], copy.Images.Select(i => i.Id));
        var detail = await (await client.GetAsync($"{Articles}/{article}")).ReadAsync<NewsArticleDetail>();
        Assert.Equal([feedImage], detail.Images.Select(i => i.Id));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Articles}/{article}/images/{pageImage}/content")).StatusCode);

        // The feed revises the article: the copy is marked stale, never replaced or hidden.
        await factory.WithContextAsync(async c =>
        {
            (await c.NewsArticles.SingleAsync(a => a.NewsArticleId == article)).ContentHash = Enumerable.Repeat((byte)7, 32).ToArray();
            await c.SaveChangesAsync();
        });
        var stale = await (await client.GetAsync(Standard(article))).ReadAsync<NewsArticleExtractionDetail>();
        Assert.True(stale.CopyIsStale);
        Assert.Equal("Full story.", stale.Text);
    }

    [Fact]
    public async Task An_unknown_method_is_400_and_an_unknown_article_404()
    {
        var (factory, _, article) = await SeedAsync();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Articles}/{article}/extractions/magic")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Articles}/{article}/extractions/Standard")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Articles}/{Guid.NewGuid()}/extractions/standard")).StatusCode);
    }

    // ── The feed's mode and threshold (§5.1) ──────────────────────────────────────────────────────────

    [Fact]
    public async Task A_new_feed_defaults_to_on_request_at_500_and_an_omitted_field_on_put_keeps_the_stored_value()
    {
        var factory = Factory.ForCaller(Extractors);
        using var client = factory.CreateClient();

        var created = await (await client.PostAsJsonAsync(Feeds, new NewNewsFeed
        {
            Url = $"https://{Guid.NewGuid():N}.example.org/feed.xml",
            FetchIntervalMinutes = 30,
            DownloadImages = true,
        })).ReadAsync<ExistingNewsFeed>();
        Assert.Equal((NewsExtractionMode.Manual, 500), (created.ExtractionMode, created.ExtractionThresholdChars));

        var update = new UpdateNewsFeed
        {
            Version = created.Version,
            Url = created.Management!.Url,
            DownloadImages = true,
            IsActive = true,
            Kind = NewsFeedKindChoice.Article,
            AutoDownload = false,
            AutoDeleteEnabled = false,
            AutoDeleteAfterDays = 30,
            ExtractionMode = NewsExtractionMode.Auto,
            ExtractionThresholdChars = 1_200,
        };
        var changed = await (await client.PutAsJsonAsync($"{Feeds}/{created.Id}", update)).ReadAsync<ExistingNewsFeed>();
        Assert.Equal((NewsExtractionMode.Auto, 1_200), (changed.ExtractionMode, changed.ExtractionThresholdChars));

        var kept = await (await client.PutAsJsonAsync($"{Feeds}/{created.Id}",
            update with { Version = changed.Version, ExtractionMode = null, ExtractionThresholdChars = null })).ReadAsync<ExistingNewsFeed>();
        Assert.Equal((NewsExtractionMode.Auto, 1_200), (kept.ExtractionMode, kept.ExtractionThresholdChars));
    }

    [Theory]
    [InlineData("\"Sometimes\"", 500)]
    [InlineData("\"Auto\"", 49)]
    [InlineData("\"Auto\"", 10_001)]
    public async Task An_unknown_mode_or_a_threshold_out_of_bounds_is_400(string mode, int threshold)
    {
        var factory = Factory.ForCaller(Extractors);
        using var client = factory.CreateClient();
        var body = new StringContent(
            $$"""{"url":"https://{{Guid.NewGuid():N}}.example.org/feed.xml","fetchIntervalMinutes":30,"downloadImages":true,"extractionMode":{{mode}},"extractionThresholdChars":{{threshold}}}""",
            System.Text.Encoding.UTF8, "application/json");

        var response = await client.PostAsync(Feeds, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ── The per-user request limits (§5.4, §5.5, S#4) ─────────────────────────────────────────────────

    /// <summary>
    /// The limiter counts every request that reaches the action, so a refused one (404, 400) still spends a permit: the
    /// second request of one user inside the window is 429 with Retry-After, and another user's first is not limited.
    /// </summary>
    [Theory]
    [InlineData("RateLimiting:NewsExtractionStandard:PermitLimit", "standard", "{\"trigger\":\"User\"}", HttpStatusCode.NotFound)]
    [InlineData("RateLimiting:NewsExtractionAi:PermitLimit", "ai", "{\"consent\":false,\"disclosureVersion\":\"x\"}", HttpStatusCode.BadRequest)]
    public async Task The_extraction_limit_is_per_user_and_answers_429_with_retry_after(
        string section, string method, string body, HttpStatusCode unlimited)
    {
        await using var factory = new OdysseyApiFactory(
            [.. Extractors, PermissionClaims.NewsExtractAi],
            configuration: new Dictionary<string, string?> { [section] = "1" });
        using var client = factory.CreateClient();
        var url = $"{Articles}/{Guid.NewGuid()}/extractions/{method}";
        HttpRequestMessage Request(string? actor = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            };
            if (actor is not null)
            {
                request.Headers.Add(TestAuthHandler.ActorOverrideHeader, actor);
            }

            return request;
        }

        Assert.Equal(unlimited, (await client.SendAsync(Request())).StatusCode);
        var limited = await client.SendAsync(Request());

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        Assert.Equal(unlimited, (await client.SendAsync(Request("another-user"))).StatusCode);
    }

    public sealed class Host() : OdysseyApiFactory([]);
}
