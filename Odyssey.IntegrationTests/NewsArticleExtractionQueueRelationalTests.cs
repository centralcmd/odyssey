using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Core.Ai;
using Odyssey.Core.Internet.News.Extraction;
using Odyssey.Dtos.Internet;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The full-article extraction queue's claim on real MariaDB (issue #728 §2), modelled on
/// <see cref="FileAnalysisQueueRelationalTests"/>. The EF InMemory tier (<c>NewsArticleExtractionQueueTests</c>) pins the
/// claim order and the busy-host skip; what only a real engine shows is the race the worker runs on every replica: two
/// replicas claiming at once each get a different row under their own lease, and two racing for ONE row leave exactly
/// one claim, fenced by <see cref="NewsArticleExtraction.Generation"/>.
/// </summary>
[Collection(MariaDbSharedDatabaseCollection.Name)]
public class NewsArticleExtractionQueueRelationalTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_news_extraction_queue";

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    [SkippableFact]
    public async Task Two_replicas_claiming_at_once_each_get_a_different_extraction()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateMigratedDatabaseAsync(Database);
        var feedId = await AddFeedAsync();
        var first = await QueueAsync(feedId, "https://one.example.com/story");
        var second = await QueueAsync(feedId, "https://two.example.org/story");
        var ownerA = Guid.NewGuid();
        var ownerB = Guid.NewGuid();

        await using var a = NewContext();
        await using var b = NewContext();
        var claims = await Task.WhenAll(
            Queue(a).ClaimNextAsync(ownerA, CancellationToken.None),
            Queue(b).ClaimNextAsync(ownerB, CancellationToken.None));

        Assert.All(claims, claim => Assert.NotNull(claim));
        Assert.Equal(new[] { first, second }.Order(), claims.Select(c => c!.Value).Order());

        await using var verify = NewContext();
        var rows = await verify.NewsArticleExtractions.AsNoTracking().ToDictionaryAsync(e => e.NewsArticleExtractionId);
        Assert.All(rows.Values, row => Assert.Equal(NewsExtractionStatus.Running, row.Status));
        Assert.All(rows.Values, row => Assert.Equal(1, row.Attempts));
        Assert.Equal(ownerA, rows[claims[0]!.Value].LeaseOwner);
        Assert.Equal(ownerB, rows[claims[1]!.Value].LeaseOwner);
    }

    [SkippableFact]
    public async Task Two_replicas_racing_for_one_extraction_leave_exactly_one_claim()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateMigratedDatabaseAsync(Database);
        var only = await QueueAsync(await AddFeedAsync(), "https://one.example.com/story");
        var ownerA = Guid.NewGuid();
        var ownerB = Guid.NewGuid();

        await using var a = NewContext();
        await using var b = NewContext();
        var claims = await Task.WhenAll(
            Queue(a).ClaimNextAsync(ownerA, CancellationToken.None),
            Queue(b).ClaimNextAsync(ownerB, CancellationToken.None));

        Assert.Equal(only, Assert.Single(claims, claim => claim is not null));
        Assert.Single(claims, claim => claim is null);

        await using var verify = NewContext();
        var row = await verify.NewsArticleExtractions.AsNoTracking().SingleAsync();
        Assert.Equal(NewsExtractionStatus.Running, row.Status);
        // One write landed: the loser's save was refused on the generation token, so the attempt counts once and the
        // lease names the winner.
        Assert.Equal(1, row.Attempts);
        Assert.Equal(claims[0] is not null ? ownerA : ownerB, row.LeaseOwner);
    }

    private NewsArticleExtractionQueue Queue(OdysseyContext context) =>
        new(context, new AiTransportOptions(120), time, NullLogger<NewsArticleExtractionQueue>.Instance);

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    private async Task<Guid> AddFeedAsync()
    {
        await using var context = NewContext();
        var feedId = Guid.NewGuid();
        context.NewsFeeds.Add(new NewsFeed
        {
            NewsFeedId = feedId,
            Url = $"https://{feedId:N}.example/feed",
            UrlKeyHash = Hash(feedId.ToString()),
            DownloadImages = false,
            IsActive = true,
            CreatedAtUtc = Now,
            SettingsVersion = Guid.NewGuid(),
        });
        context.NewsFeedFetchStates.Add(new NewsFeedFetchState { NewsFeedId = feedId, FetchFence = Guid.NewGuid(), NextFetchAtUtc = Now });
        context.NewsFeedCounters.Add(new NewsFeedCounter { NewsFeedId = feedId });
        await context.SaveChangesAsync();
        return feedId;
    }

    /// <summary>An article and its Queued standard extraction, one second after the previous one so the claim order is the insert order.</summary>
    private async Task<Guid> QueueAsync(Guid feedId, string link)
    {
        await using var context = NewContext();
        var articleId = Guid.NewGuid();
        context.NewsArticles.Add(new NewsArticle
        {
            NewsArticleId = articleId,
            NewsFeedId = feedId,
            Bucket = 1,
            Title = "A title",
            ContentHash = Hash($"c:{articleId}"),
            IdentityHash = Hash($"h:{articleId}"),
            BodyLength = 10,
            FirstSeenAtUtc = Now,
            LastSeenAtUtc = Now,
            SortAtUtc = Now,
            FeedVisible = true,
        });
        var extraction = new NewsArticleExtraction
        {
            NewsArticleExtractionId = Guid.NewGuid(),
            NewsArticleId = articleId,
            Method = NewsExtractionMethod.Standard,
            Status = NewsExtractionStatus.Queued,
            Trigger = NewsExtractionTrigger.User,
            RequestedAtUtc = Now,
            Generation = Guid.NewGuid(),
            LinkHostKeyHash = NewsExtractionRules.HostKeyOf(new Uri(link)),
        };
        context.NewsArticleExtractions.Add(extraction);
        await context.SaveChangesAsync();
        time.Advance(TimeSpan.FromSeconds(1));
        return extraction.NewsArticleExtractionId;
    }

    private OdysseyContext NewContext() => new(new DbContextOptionsBuilder<OdysseyContext>()
        .UseMySql(fixture.ConnectionStringFor(Database), ServerVersion.AutoDetect(fixture.OdysseyConnectionString))
        .Options);
}
