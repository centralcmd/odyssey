// EF1002 flags interpolation into ExecuteSqlRawAsync. Every value interpolated below is a Guid this test generated.
#pragma warning disable EF1002

using System.Data.Common;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Core.Finance;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Internet.News;
using Odyssey.Core.Internet.News.CustomImages;
using Odyssey.Core.Internet.News.Podcasts;
using Odyssey.Core.Internet.News.Reading;
using Odyssey.Dtos.Internet;
using Odyssey.Testing.FileStorage;
using Odyssey.Testing.Fixtures;
using Odyssey.Testing.News;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// Issue #648 AC 20 (#647 §5.5): the feed, article and episode lists read the feeds' uploaded-image versions in ONE
/// batched query per page, whatever the page size — never one per row. EF InMemory never invokes a
/// <see cref="DbCommandInterceptor"/>, so the count is only observable on MariaDB.
/// </summary>
[Collection(MariaDbSharedDatabaseCollection.Name)]
public sealed class NewsFeedCustomImageQueryCountTests(MariaDbFixture fixture) : IAsyncDisposable
{
    private const string ArticleFeedA = "https://a.example.org/rss";
    private const string ArticleFeedB = "https://b.example.org/rss";
    private const string PodcastFeed = "https://show.example.org/podcast.xml";
    private const string Cover = "https://show.example.org/cover.jpg";
    private const string UploaderId = "feed-image-count-uploader";

    private readonly DirectoryInfo volume = Directory.CreateTempSubdirectory("odyssey-it-feed-image-count-");
    private readonly CustomImageQueryCounter counter = new();
    private NewsJobHarness? news;
    private string connection = string.Empty;

    public async ValueTask DisposeAsync()
    {
        if (news is not null)
        {
            await news.DisposeAsync();
        }

        volume.Delete(recursive: true);
    }

    [SkippableTheory]
    [InlineData(1)]
    [InlineData(50)]
    public async Task Each_list_reads_the_custom_images_in_one_query_whatever_the_page_size(int limit)
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await SeedAsync();
        await using var scope = harness.Scope();
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<OdysseyContext>();
        var protection = DataProtectionProvider.Create("odyssey-it-feed-image-count");
        var volumes = services.GetRequiredService<FileStorageVolumeRegistry>();
        var search = new NewsArticleSearch(context);
        var articles = new NewsArticleService(context, search, new NewsListCursor(protection), new NewsCounterWriter(), null!, volumes,
            harness.Clock, NullLogger<NewsArticleService>.Instance);
        var feeds = new NewsFeedService(context, services.GetRequiredService<INewsSettingsLookup>(), new NewsFetchStateFlags(),
            new PodcastAudioRequests(), harness.Clock, NullLogger<NewsFeedService>.Instance);
        var episodes = new PodcastEpisodeService(context, articles, search, new PodcastEpisodeCursor(protection), new PodcastAudioRequests(),
            new NewsCounterWriter(), services.GetRequiredService<INewsSettingsLookup>(), null!, volumes, harness.Clock,
            NullLogger<PodcastEpisodeService>.Instance);

        counter.Reset();
        var feedPage = await feeds.ListAsync(new NewsFeedsQueryParams { Limit = limit }, canManage: true, CancellationToken.None);
        var feedQueries = counter.Count;

        counter.Reset();
        var articlePage = await articles.ListAsync(new NewsArticlesQueryParams { Limit = limit }, CancellationToken.None);
        var articleQueries = counter.Count;

        counter.Reset();
        var episodePage = await episodes.ListAsync(new PodcastEpisodesQueryParams { Limit = limit }, CancellationToken.None);
        var episodeQueries = counter.Count;

        // The pages really carried the versions, so the one query is the one that resolved them.
        Assert.Contains(feedPage.Items, f => f.CustomImageVersion is not null);
        Assert.Contains(articlePage.Items, a => a.FeedCustomImageVersion is not null);
        Assert.Contains(episodePage.Items, e => e.FeedCustomImageVersion is not null);
        Assert.Equal(1, feedQueries);
        Assert.Equal(1, articleQueries);
        Assert.Equal(1, episodeQueries);
    }

    /// <summary>Two article feeds and a podcast, each with several items, each with an uploaded image.</summary>
    private async Task<NewsJobHarness> SeedAsync()
    {
        connection = await fixture.CreateMigratedDatabaseAsync($"odyssey_feedimgq_{Guid.NewGuid():N}"[..40]);
        news = await NewsJobHarness.CreateAsync(options => options
            .UseMySql(connection, ServerVersion.AutoDetect(connection), OdysseyDatabaseRetry.Configure)
            .AddInterceptors(counter), volume.FullName);
        await news.WithContextAsync(async c =>
        {
            c.Users.Add(new ApplicationUser { Id = UploaderId, UserName = "counter@example.com", NormalizedUserName = "COUNTER@EXAMPLE.COM" });
            await c.SaveChangesAsync();
        });

        news.Server.Feed(ArticleFeedA, Articles("a"));
        news.Server.Feed(ArticleFeedB, Articles("b"));
        news.Server.Feed(PodcastFeed, Show());
        news.Server.Bytes(Cover, ContactImageFixtures.BaselineJpeg(), "image/jpeg");
        var feedIds = new[]
        {
            await news.AddFeedAsync(ArticleFeedA),
            await news.AddFeedAsync(ArticleFeedB),
            await news.AddFeedAsync(PodcastFeed),
        };
        await news.WithContextAsync(c => c.Database.ExecuteSqlRawAsync(
            $"UPDATE `NewsFeeds` SET `Kind` = 1 WHERE `NewsFeedId` = '{feedIds[2]}'"));
        await news.Job.RunOnceAsync(CancellationToken.None);

        foreach (var feedId in feedIds)
        {
            await UploadAsync(news, feedId);
        }

        return news;
    }

    private static string Articles(string prefix) => NewsFeedFixtures.Rss(
        [.. Enumerable.Range(0, 4).Select(i => new NewsFeedFixtures.Item(
            $"{prefix}-{i}", $"Story {prefix}{i}", $"https://{prefix}.example.org/{i}", "Body.", $"Mon, 2{i} Oct 2026 08:00:00 GMT"))]);

    private static string Show() => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd">
        <channel><title>The Show</title><link>https://show.example.org/</link><itunes:image href="{Cover}"/>
        {string.Concat(Enumerable.Range(0, 4).Select(i => $"""
            <item><guid isPermaLink="false">ep-{i}</guid><title>Episode {i}</title><description>Notes.</description>
            <pubDate>Sun, 2{i} Oct 2026 07:00:00 GMT</pubDate><enclosure url="https://cdn.example.org/{i}.mp3" type="audio/mpeg" length="10"/></item>
            """))}
        </channel></rss>
        """;

    private static async Task UploadAsync(NewsJobHarness harness, Guid feedId)
    {
        await using var scope = harness.Scope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        var store = scope.ServiceProvider.GetRequiredService<IObjectStore>();
        var service = new NewsFeedCustomImageService(context, store, new FixedUploadLimits(64L * 1024 * 1024),
            scope.ServiceProvider.GetRequiredService<TimeProvider>(), NullLogger<NewsFeedCustomImageService>.Instance);
        await service.UploadAsync(feedId, ContactImageFixtures.BaselinePng(), "image/png", UploaderId);
    }

    private sealed class FixedUploadLimits(long maxBytes) : IUploadLimitsLookup
    {
        public Task<UploadLimits> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new UploadLimits(maxBytes, (int)(maxBytes / (1024 * 1024)), IsDegraded: false));
    }

    /// <summary>Counts the reads of <c>NewsFeedCustomImages</c>; every context of the harness carries it.</summary>
    private sealed class CustomImageQueryCounter : DbCommandInterceptor
    {
        private int count;

        public int Count => Volatile.Read(ref count);

        public void Reset() => Interlocked.Exchange(ref count, 0);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("`NewsFeedCustomImages`", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref count);
            }

            return ValueTask.FromResult(result);
        }
    }
}
