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
/// The whole-feed actions of a feed's ⋯ menu over HTTP, on EF InMemory: <c>POST /api/news-articles/mark-unread</c> (the
/// mirror of mark-read) scoped to one feed, and <c>POST /api/news-feeds/{id}/extractions/{standard|ai}</c>, which queue the
/// feed's articles with a link and no request of that method yet, newest first, up to the caller's free queue places.
/// </summary>
public class NewsFeedBulkActionsApiTests(NewsFeedBulkActionsApiTests.Host host) : SharedApiHostTests<NewsFeedBulkActionsApiTests.Host>(host)
{
    private const string Articles = "/api/news-articles";
    private const string Options = "/api/news-ai-extraction/options";

    private static readonly string[] Extractors = [.. AllNewsClaims, PermissionClaims.NewsExtract, PermissionClaims.NewsExtractAi];

    private static string FeedStandard(Guid feedId) => $"/api/news-feeds/{feedId}/extractions/standard";

    private static string FeedAi(Guid feedId) => $"/api/news-feeds/{feedId}/extractions/ai";

    /// <summary>An article feed with <paramref name="count"/> articles, each with its own link, the i-th sorted i minutes after Base.</summary>
    private async Task<(OdysseyApiFactory Factory, Guid Feed, List<Guid> Articles)> SeedAsync(
        int count, NewsExtractionMode mode = NewsExtractionMode.Manual, string[]? claims = null, bool read = false)
    {
        var factory = Factory.ForCaller(claims ?? Extractors);
        var feed = await factory.SeedFeedAsync(url: $"https://{Guid.NewGuid():N}.example.org/rss");
        var articles = await factory.SeedArticlesAsync(feed, count, "Story", read: read);
        await factory.WithContextAsync(async context =>
        {
            (await context.NewsFeeds.SingleAsync(f => f.NewsFeedId == feed)).ExtractionMode = mode;
            var rows = await context.NewsArticles.Where(a => a.NewsFeedId == feed).ToListAsync();
            foreach (var row in rows)
            {
                row.Link = $"https://www.example.com/story/{row.NewsArticleId:N}";
            }

            await context.SaveChangesAsync();
        });
        return (factory, feed, articles);
    }

    private static NewsArticleExtraction Waiting(Guid articleId, NewsExtractionMethod method = NewsExtractionMethod.Standard) => new()
    {
        NewsArticleExtractionId = Guid.NewGuid(),
        NewsArticleId = articleId,
        Method = method,
        Status = NewsExtractionStatus.Queued,
        Trigger = NewsExtractionTrigger.User,
        RequestedAtUtc = Base,
        RequestedByUserId = TestAuthHandler.DefaultActorUserId,
        Generation = Guid.NewGuid(),
        LinkHostKeyHash = new byte[32],
    };

    // ── Mark all as unread ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Mark_unread_scoped_to_one_feed_marks_only_its_read_articles_and_moves_its_unread_count()
    {
        var factory = Factory.ForCaller(AllNewsClaims);
        var feed = await factory.SeedFeedAsync(url: "https://unread-one.example.org/rss");
        var other = await factory.SeedFeedAsync(url: "https://unread-two.example.org/rss");
        var mine = await factory.SeedArticlesAsync(feed, 3, "Mine", read: true);
        var theirs = await factory.SeedArticlesAsync(other, 2, "Theirs", read: true);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync($"{Articles}/mark-unread", new MarkNewsRead { FeedIds = [feed], AsOfUtc = DateTimeOffset.UtcNow });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.ReadAsync<MarkNewsReadResult>();
        Assert.Equal((3, false), (result.MarkedCount, result.HasMore));
        var unread = await factory.WithContextAsync(c => c.NewsArticles.Where(a => !a.IsRead).Select(a => a.NewsArticleId).ToListAsync());
        Assert.True(mine.ToHashSet().SetEquals(unread));
        Assert.All(await factory.WithContextAsync(c => c.NewsArticles.Where(a => mine.Contains(a.NewsArticleId)).ToListAsync()), a => Assert.Null(a.ReadAtUtc));
        Assert.DoesNotContain(theirs, unread.Contains);
        var counters = await factory.WithContextAsync(c => c.NewsFeedCounters.ToDictionaryAsync(x => x.NewsFeedId, x => x.UnreadCount));
        Assert.Equal(3, counters[feed]);

        // Mark all as read undoes it; a second unread run finds nothing.
        var back = await (await client.PostAsJsonAsync($"{Articles}/mark-read", new MarkNewsRead { FeedIds = [feed], AsOfUtc = DateTimeOffset.UtcNow }))
            .ReadAsync<MarkNewsReadResult>();
        Assert.Equal(3, back.MarkedCount);
        var none = await (await client.PostAsJsonAsync($"{Articles}/mark-read", new MarkNewsRead { FeedIds = [feed], AsOfUtc = DateTimeOffset.UtcNow }))
            .ReadAsync<MarkNewsReadResult>();
        Assert.Equal(0, none.MarkedCount);
    }

    [Fact]
    public async Task Mark_read_and_unread_named_on_a_podcast_feed_cover_its_episodes()
    {
        var factory = Factory.ForCaller(AllNewsClaims);
        var podcast = await factory.SeedFeedAsync(url: "https://unread-podcast.example.org/podcast.xml");
        var episodes = await factory.SeedArticlesAsync(podcast, 2, "Episode");
        await factory.WithContextAsync(async context =>
        {
            (await context.NewsFeeds.SingleAsync(f => f.NewsFeedId == podcast)).Kind = NewsFeedKind.Podcast;
            foreach (var row in await context.NewsArticles.Where(a => a.NewsFeedId == podcast).ToListAsync())
            {
                row.FeedKind = NewsFeedKind.Podcast;
            }

            await context.SaveChangesAsync();
        });
        using var client = factory.CreateClient();

        var read = await (await client.PostAsJsonAsync($"{Articles}/mark-read", new MarkNewsRead { FeedIds = [podcast], AsOfUtc = DateTimeOffset.UtcNow }))
            .ReadAsync<MarkNewsReadResult>();
        Assert.Equal(2, read.MarkedCount);
        var unread = await (await client.PostAsJsonAsync($"{Articles}/mark-unread", new MarkNewsRead { FeedIds = [podcast], AsOfUtc = DateTimeOffset.UtcNow }))
            .ReadAsync<MarkNewsReadResult>();
        Assert.Equal(2, unread.MarkedCount);
        Assert.All(await factory.WithContextAsync(c => c.NewsArticles.Where(a => episodes.Contains(a.NewsArticleId)).ToListAsync()), a => Assert.False(a.IsRead));
    }

    [Fact]
    public async Task Mark_unread_needs_news_update()
    {
        var factory = Factory.ForCaller(ReadOnly);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync($"{Articles}/mark-unread", new MarkNewsRead { AsOfUtc = DateTimeOffset.UtcNow });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ── Extract full articles (standard) ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Standard_queues_every_article_with_a_link_and_no_request_yet_and_a_repeat_queues_nothing()
    {
        var (factory, feed, articles) = await SeedAsync(4);
        await factory.WithContextAsync(async context =>
        {
            // One without a link, one with a usable link that is not a web URL, one already requested: none is queued.
            (await context.NewsArticles.SingleAsync(a => a.NewsArticleId == articles[0])).Link = null;
            (await context.NewsArticles.SingleAsync(a => a.NewsArticleId == articles[1])).Link = "mailto:editor@example.com";
            var done = Waiting(articles[2]);
            done.Status = NewsExtractionStatus.Failed;
            done.RequestedByUserId = "someone-else";
            context.NewsArticleExtractions.Add(done);
            await context.SaveChangesAsync();
        });
        using var client = factory.CreateClient();

        var response = await client.PostAsync(FeedStandard(feed), null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.ReadAsync<NewsFeedExtractionResult>();
        Assert.Equal((1, 0), (result.QueuedCount, result.RemainingCount));
        var row = await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().SingleAsync(e => e.NewsArticleId == articles[3]));
        Assert.Equal(
            (NewsExtractionMethod.Standard, NewsExtractionStatus.Queued, NewsExtractionTrigger.User, TestAuthHandler.DefaultActorUserId),
            (row.Method, row.Status, row.Trigger, row.RequestedByUserId));
        Assert.NotEmpty(row.LinkHostKeyHash);
        var failed = await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().SingleAsync(e => e.NewsArticleId == articles[2]));
        Assert.Equal(NewsExtractionStatus.Failed, failed.Status);

        var again = await (await client.PostAsync(FeedStandard(feed), null)).ReadAsync<NewsFeedExtractionResult>();
        Assert.Equal((0, 0), (again.QueuedCount, again.RemainingCount));
        Assert.Equal(2, await factory.WithContextAsync(c => c.NewsArticleExtractions.CountAsync()));
    }

    [Fact]
    public async Task Standard_takes_the_newest_first_up_to_the_callers_free_queue_places_and_reports_the_rest()
    {
        var (factory, feed, articles) = await SeedAsync(5);
        var places = 3;
        await factory.WithContextAsync(async context =>
        {
            for (var i = 0; i < NewsLimits.MaxQueuedExtractionsPerUser - places; i++)
            {
                var other = Waiting(Guid.NewGuid());
                context.NewsArticleExtractions.Add(other);
            }

            await context.SaveChangesAsync();
        });
        using var client = factory.CreateClient();

        var result = await (await client.PostAsync(FeedStandard(feed), null)).ReadAsync<NewsFeedExtractionResult>();

        Assert.Equal((places, 2), (result.QueuedCount, result.RemainingCount));
        var queued = await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking()
            .Where(e => articles.Contains(e.NewsArticleId)).Select(e => e.NewsArticleId).ToListAsync());
        // SeedArticlesAsync sorts the i-th article i minutes after Base, so the newest are the last three.
        Assert.True(articles.Skip(2).ToHashSet().SetEquals(queued));

        var full = await client.PostAsync(FeedStandard(feed), null);
        Assert.Equal(HttpStatusCode.TooManyRequests, full.StatusCode);
        Assert.Equal(NewsErrorCodes.ExtractionQueueFull, (await full.ProblemAsync()).Code());
    }

    [Fact]
    public async Task Standard_scans_the_newest_eligible_articles_up_to_the_scan_cap_past_any_non_web_links()
    {
        // One past the cap: the oldest article is the only one with a web link, so it is found only because non-web links
        // are filtered before the cap applies.
        var (factory, feed, articles) = await SeedAsync(NewsLimits.MaxFeedExtractionScan + 1);
        await factory.WithContextAsync(async context =>
        {
            foreach (var row in await context.NewsArticles.Where(a => a.NewsFeedId == feed && a.NewsArticleId != articles[0]).ToListAsync())
            {
                row.Link = $"mailto:{row.NewsArticleId:N}@example.com";
            }

            await context.SaveChangesAsync();
        });
        using var client = factory.CreateClient();

        var oldest = await (await client.PostAsync(FeedStandard(feed), null)).ReadAsync<NewsFeedExtractionResult>();

        Assert.Equal((1, 0), (oldest.QueuedCount, oldest.RemainingCount));
        Assert.Equal(articles[0], await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().Select(e => e.NewsArticleId).SingleAsync()));

        // Now every other article is eligible (cap + 0 of them, the oldest having its row): the scan stops at the cap, so
        // RemainingCount counts what the scan saw past the free places (50 − 1 waiting), not the whole feed.
        await factory.WithContextAsync(async context =>
        {
            foreach (var row in await context.NewsArticles.Where(a => a.NewsFeedId == feed && a.NewsArticleId != articles[0]).ToListAsync())
            {
                row.Link = $"https://www.example.com/story/{row.NewsArticleId:N}";
            }

            await context.SaveChangesAsync();
        });

        var capped = await (await client.PostAsync(FeedStandard(feed), null)).ReadAsync<NewsFeedExtractionResult>();

        var places = NewsLimits.MaxQueuedExtractionsPerUser - 1;
        Assert.Equal((places, NewsLimits.MaxFeedExtractionScan - places), (capped.QueuedCount, capped.RemainingCount));
        var queued = await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking()
            .Where(e => e.NewsArticleId != articles[0]).Select(e => e.NewsArticleId).ToListAsync());
        Assert.True(articles.TakeLast(places).ToHashSet().SetEquals(queued));
    }

    [Fact]
    public async Task Standard_on_a_feed_switched_off_is_409_off_and_queues_nothing()
    {
        var (factory, feed, _) = await SeedAsync(2, NewsExtractionMode.Off);
        using var client = factory.CreateClient();

        var response = await client.PostAsync(FeedStandard(feed), null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(NewsErrorCodes.ExtractionOff, (await response.ProblemAsync()).Code());
        Assert.Equal(0, await factory.WithContextAsync(c => c.NewsArticleExtractions.CountAsync()));
    }

    [Fact]
    public async Task Standard_on_a_podcast_an_unknown_feed_or_one_pending_deletion_is_404()
    {
        var (factory, podcast, _) = await SeedAsync(1);
        await factory.WithContextAsync(async context =>
        {
            (await context.NewsFeeds.SingleAsync(f => f.NewsFeedId == podcast)).Kind = NewsFeedKind.Podcast;
            await context.SaveChangesAsync();
        });
        var deleting = await factory.SeedFeedAsync(url: "https://deleting.example.org/rss", pendingDeletion: true);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(FeedStandard(podcast), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(FeedStandard(Guid.NewGuid()), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(FeedStandard(deleting), null)).StatusCode);
        Assert.Equal(0, await factory.WithContextAsync(c => c.NewsArticleExtractions.CountAsync()));
    }

    [Fact]
    public async Task Standard_needs_news_extract()
    {
        var (factory, feed, _) = await SeedAsync(1, claims: AllNewsClaims);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(FeedStandard(feed), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(FeedAi(feed), new { consent = true, disclosureVersion = "x" })).StatusCode);
    }

    // ── Extract full articles with AI ─────────────────────────────────────────────────────────────────

    private async Task<string> EnableAiAsync(OdysseyApiFactory factory, HttpClient client, int? maxPerDay = null)
    {
        Factory.Secrets.State = SecretReadState.Found;
        await factory.SetSystemSettingAsync(SystemSettingsKeys.NewsAiExtractionEnabled, "true");
        if (maxPerDay is { } cap)
        {
            await factory.SetSystemSettingAsync(SystemSettingsKeys.NewsAiExtractionMaxPerDay, cap.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return (await (await client.GetAsync(Options)).ReadAsync<NewsAiExtractionOptions>()).DisclosureVersion;
    }

    [Fact]
    public async Task Ai_queues_under_one_consent_up_to_todays_remaining_and_stamps_the_disclosure_and_destination()
    {
        var (factory, feed, articles) = await SeedAsync(3);
        using var client = factory.CreateClient();
        var version = await EnableAiAsync(factory, client, maxPerDay: 2);

        var response = await client.PostAsJsonAsync(FeedAi(feed), new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var result = await response.ReadAsync<NewsFeedExtractionResult>();
        Assert.Equal((2, 1), (result.QueuedCount, result.RemainingCount));
        var rows = await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().ToListAsync());
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal((NewsExtractionMethod.Ai, NewsExtractionStatus.Queued, version), (r.Method, r.Status, r.RequestDisclosureVersion));
            Assert.False(string.IsNullOrEmpty(r.RequestBaseUrlOrigin));
        });
        Assert.True(articles.Skip(1).ToHashSet().SetEquals(rows.Select(r => r.NewsArticleId)));

        // The queued rows count against today's cap, so the next request is the day cap.
        var capped = await client.PostAsJsonAsync(FeedAi(feed), new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version });
        Assert.Equal(HttpStatusCode.TooManyRequests, capped.StatusCode);
        Assert.Equal(NewsErrorCodes.AiExtractionDailyCap, (await capped.ProblemAsync()).Code());
    }

    [Fact]
    public async Task Ai_without_consent_with_a_stale_disclosure_or_switched_off_queues_nothing()
    {
        var (factory, feed, _) = await SeedAsync(2);
        using var client = factory.CreateClient();
        var version = await EnableAiAsync(factory, client);

        var refused = await client.PostAsJsonAsync(FeedAi(feed), new { consent = false, disclosureVersion = version });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.True((await refused.ProblemAsync()).HasError("consent"));

        var stale = await client.PostAsJsonAsync(FeedAi(feed), new NewsAiExtractionRequest { Consent = true, DisclosureVersion = "stale" });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(NewsErrorCodes.AiExtractionDisclosureChanged, (await stale.ProblemAsync()).Code());

        await factory.SetSystemSettingAsync(SystemSettingsKeys.NewsAiExtractionEnabled, "false");
        var off = await client.PostAsJsonAsync(FeedAi(feed), new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, off.StatusCode);
        Assert.Equal(NewsErrorCodes.AiExtractionDisabled, (await off.ProblemAsync()).Code());

        Assert.Equal(0, await factory.WithContextAsync(c => c.NewsArticleExtractions.CountAsync()));
    }

    [Fact]
    public async Task Ai_with_consent_missing_from_the_body_is_400_consent_and_queues_nothing()
    {
        var (factory, feed, _) = await SeedAsync(1);
        using var client = factory.CreateClient();
        var version = await EnableAiAsync(factory, client);

        var response = await client.PostAsJsonAsync(FeedAi(feed), new { disclosureVersion = version });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.ProblemAsync()).HasError("consent"));
        Assert.Equal(0, await factory.WithContextAsync(c => c.NewsArticleExtractions.CountAsync()));
    }

    [Fact]
    public async Task Ai_switched_off_is_refused_for_that_even_when_the_queue_is_also_full()
    {
        var (factory, feed, _) = await SeedAsync(1);
        using var client = factory.CreateClient();
        var version = await EnableAiAsync(factory, client);
        await factory.WithContextAsync(async context =>
        {
            for (var i = 0; i < NewsLimits.MaxQueuedExtractionsPerUser; i++)
            {
                context.NewsArticleExtractions.Add(Waiting(Guid.NewGuid()));
            }

            await context.SaveChangesAsync();
        });
        await factory.SetSystemSettingAsync(SystemSettingsKeys.NewsAiExtractionEnabled, "false");

        var response = await client.PostAsJsonAsync(FeedAi(feed), new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(NewsErrorCodes.AiExtractionDisabled, (await response.ProblemAsync()).Code());
    }

    [Fact]
    public async Task Ai_leaves_articles_that_already_have_an_AI_request_and_ignores_standard_ones()
    {
        var (factory, feed, articles) = await SeedAsync(2);
        await factory.WithContextAsync(async context =>
        {
            var standard = Waiting(articles[0]);
            standard.Status = NewsExtractionStatus.Succeeded;
            var ai = Waiting(articles[1], NewsExtractionMethod.Ai);
            ai.Status = NewsExtractionStatus.Succeeded;
            context.NewsArticleExtractions.AddRange(standard, ai);
            await context.SaveChangesAsync();
        });
        using var client = factory.CreateClient();
        var version = await EnableAiAsync(factory, client);

        var result = await (await client.PostAsJsonAsync(FeedAi(feed), new NewsAiExtractionRequest { Consent = true, DisclosureVersion = version }))
            .ReadAsync<NewsFeedExtractionResult>();

        Assert.Equal((1, 0), (result.QueuedCount, result.RemainingCount));
        var queued = await factory.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().SingleAsync(e => e.Status == NewsExtractionStatus.Queued));
        Assert.Equal((articles[0], NewsExtractionMethod.Ai), (queued.NewsArticleId, queued.Method));
    }

    public sealed class Host() : OdysseyApiFactory([], configureServices: services =>
    {
        services.RemoveAll<ISecretSettingsReader>();
        services.AddSingleton<ISecretSettingsReader>(SharedSecrets);
    })
    {
        private static readonly NewsAiExtractionApiTests.SwitchableSecrets SharedSecrets = new();

        public NewsAiExtractionApiTests.SwitchableSecrets Secrets => SharedSecrets;

        public override async Task ResetStoreAsync()
        {
            SharedSecrets.State = SecretReadState.Found;
            await base.ResetStoreAsync();
        }
    }
}
