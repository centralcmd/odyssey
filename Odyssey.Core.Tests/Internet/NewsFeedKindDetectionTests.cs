using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Odyssey.Context;
using Odyssey.Core.Internet.News.Jobs;
using Odyssey.Core.Internet.News.Parsing;
using Odyssey.Dtos.Internet;
using Odyssey.Testing.News;
using Xunit;

namespace Odyssey.Core.Tests.Internet;

/// <summary>
/// Feed type detection (issue #610 §3, §8.1) end to end on EF InMemory: a Pending feed is classified once, on its first
/// parse with items, BEFORE any item is stored, and never again; every other source is left alone.
/// </summary>
public sealed class NewsFeedKindDetectionTests : IAsyncLifetime
{
    private const string FeedUrl = "https://detect.example.org/feed.xml";

    private static readonly InMemoryDatabaseRoot DatabaseRoot = new();

    private readonly string databaseName = $"kind-detection-{Guid.NewGuid():N}";
    private readonly DirectoryInfo volume = Directory.CreateTempSubdirectory("odyssey-detect-");
    private NewsJobHarness news = null!;

    private void UseDatabase(DbContextOptionsBuilder<OdysseyContext> options) =>
        options.UseInMemoryDatabase(databaseName, DatabaseRoot).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));

    public async Task InitializeAsync() => news = await NewsJobHarness.CreateAsync(UseDatabase, volume.FullName);

    public async Task DisposeAsync()
    {
        await news.DisposeAsync();
        volume.Delete(recursive: true);
    }

    private Task TickAsync() => news.Job.RunOnceAsync(CancellationToken.None);

    private async Task NextFetchAsync(Guid feedId)
    {
        var state = await news.StateAsync(feedId);
        var wait = state.NextFetchAtUtc - news.Clock.GetUtcNow().UtcDateTime;
        news.Advance((wait > TimeSpan.Zero ? wait : TimeSpan.Zero) + TimeSpan.FromSeconds(1));
        await TickAsync();
    }

    private async Task<Guid> FeedAsync(NewsFeedKindSource source)
    {
        var id = await news.AddFeedAsync(FeedUrl);
        await news.WithContextAsync(async c =>
        {
            var feed = await c.NewsFeeds.SingleAsync(f => f.NewsFeedId == id);
            feed.KindSource = source;
            await c.SaveChangesAsync();
        });
        return id;
    }

    private Task<NewsFeed> FeedRowAsync(Guid id) => news.WithContextAsync(c => c.NewsFeeds.AsNoTracking().SingleAsync(f => f.NewsFeedId == id));

    /// <summary>An RSS document whose items carry an audio enclosure where <paramref name="audio"/> says so.</summary>
    private static string Rss(params bool[] audio)
    {
        var builder = new StringBuilder("""<?xml version="1.0" encoding="utf-8"?><rss version="2.0"><channel><title>Detect</title><link>https://detect.example.org/</link>""");
        for (var i = 0; i < audio.Length; i++)
        {
            var date = new DateTime(2026, 10, 1, 7, 0, 0, DateTimeKind.Utc).AddDays(i).ToString("r", CultureInfo.InvariantCulture);
            builder.Append(CultureInfo.InvariantCulture, $"<item><guid isPermaLink=\"false\">item-{i}</guid><title>Item {i}</title><description>Body {i}.</description><pubDate>{date}</pubDate>");
            if (audio[i])
            {
                builder.Append(CultureInfo.InvariantCulture, $"<enclosure url=\"https://cdn.example.org/{i}.mp3\" type=\"audio/mpeg\" length=\"1000\"/>");
            }

            builder.Append("</item>");
        }

        return builder.Append("</channel></rss>").ToString();
    }

    [Fact]
    public async Task AC7_A_pending_feed_mostly_carrying_audio_becomes_a_detected_podcast_before_its_first_item_is_stored()
    {
        news.Server.Feed(FeedUrl, Rss(true, true, false, true));
        var id = await FeedAsync(NewsFeedKindSource.Pending);
        var before = (await FeedRowAsync(id)).SettingsVersion;

        await TickAsync();

        var feed = await FeedRowAsync(id);
        Assert.Equal((NewsFeedKind.Podcast, NewsFeedKindSource.Detected), (feed.Kind, feed.KindSource));
        Assert.NotEqual(before, feed.SettingsVersion);
        Assert.Null(feed.KindChangedAtUtc);
        Assert.False(feed.AutoDownload);
        await news.WithContextAsync(async c =>
        {
            var articles = await c.NewsArticles.AsNoTracking().Where(a => a.NewsFeedId == id).ToListAsync();
            Assert.Equal(4, articles.Count);
            Assert.All(articles, a => Assert.Equal(NewsFeedKind.Podcast, a.FeedKind));
            Assert.NotNull(await c.PodcastFeedDetails.AsNoTracking().SingleOrDefaultAsync(d => d.NewsFeedId == id));
            Assert.Equal(0, (await c.NewsFeedCounters.SingleAsync(x => x.NewsFeedId == id)).UnreadCount);
            Assert.Equal(0, await c.PodcastEpisodeAudio.CountAsync(a => a.State == PodcastAudioState.Queued));
        });
    }

    [Fact]
    public async Task A_pending_feed_with_few_audio_items_becomes_a_detected_article_feed()
    {
        news.Server.Feed(FeedUrl, Rss(true, false, false));
        var id = await FeedAsync(NewsFeedKindSource.Pending);

        await TickAsync();

        var feed = await FeedRowAsync(id);
        Assert.Equal((NewsFeedKind.Article, NewsFeedKindSource.Detected), (feed.Kind, feed.KindSource));
        await news.WithContextAsync(async c =>
            Assert.All(await c.NewsArticles.AsNoTracking().Where(a => a.NewsFeedId == id).ToListAsync(), a => Assert.Equal(NewsFeedKind.Article, a.FeedKind)));
    }

    [Fact]
    public async Task AC9_A_parse_with_no_items_leaves_the_feed_pending_and_the_next_parse_decides()
    {
        news.Server.Feed(FeedUrl, Rss());
        var id = await FeedAsync(NewsFeedKindSource.Pending);

        await TickAsync();
        Assert.Equal(NewsFeedKindSource.Pending, (await FeedRowAsync(id)).KindSource);

        news.Server.Feed(FeedUrl, Rss(true));
        await NextFetchAsync(id);

        var feed = await FeedRowAsync(id);
        Assert.Equal((NewsFeedKind.Podcast, NewsFeedKindSource.Detected), (feed.Kind, feed.KindSource));
    }

    [Theory]
    [InlineData(NewsFeedKindSource.User)]
    [InlineData(NewsFeedKindSource.Import)]
    [InlineData(NewsFeedKindSource.Detected)]
    public async Task AC14_The_worker_never_changes_a_decided_feed_whatever_its_items(NewsFeedKindSource source)
    {
        news.Server.Feed(FeedUrl, Rss(true, true, true));
        var id = await FeedAsync(source);
        var before = (await FeedRowAsync(id)).SettingsVersion;

        await TickAsync();

        var feed = await FeedRowAsync(id);
        Assert.Equal((NewsFeedKind.Article, source, before), (feed.Kind, feed.KindSource, feed.SettingsVersion));
    }

    /// <summary>Serves <paramref name="body"/>, running <paramref name="meanwhile"/> first — a change made after the claim.</summary>
    private void FeedWithChange(string body, Func<OdysseyContext, Task> meanwhile) =>
        news.Server.Map(FeedUrl, _ =>
        {
            news.WithContextAsync(meanwhile).GetAwaiter().GetResult();
            var response = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
            response.Content.Headers.TryAddWithoutValidation("Content-Type", "application/rss+xml");
            return response;
        });

    [Fact]
    public async Task AC10_When_a_user_decides_during_the_fetch_nothing_is_stored_no_failure_counts_and_the_next_fetch_ingests()
    {
        var id = await FeedAsync(NewsFeedKindSource.Pending);
        FeedWithChange(Rss(true, true, true), async c =>
        {
            var feed = await c.NewsFeeds.SingleAsync(f => f.NewsFeedId == id);
            if (feed.KindSource == NewsFeedKindSource.Pending)
            {
                // The user's PUT lands after the claim, before the decision: they chose Articles explicitly.
                feed.KindSource = NewsFeedKindSource.User;
                await c.SaveChangesAsync();
            }
        });

        await TickAsync();

        var after = await FeedRowAsync(id);
        Assert.Equal((NewsFeedKind.Article, NewsFeedKindSource.User), (after.Kind, after.KindSource));
        Assert.Empty(await news.ArticlesAsync(id));
        var state = await news.StateAsync(id);
        Assert.Equal(0, state.ConsecutiveFailures);
        Assert.True(state.NextFetchAtUtc > news.Clock.GetUtcNow().UtcDateTime);

        await NextFetchAsync(id);

        var articles = await news.ArticlesAsync(id);
        Assert.Equal(3, articles.Count);
        Assert.All(articles, a => Assert.Equal(NewsFeedKind.Article, a.FeedKind));
    }

    [Fact]
    public async Task AC12_A_lease_lost_before_the_decision_writes_nothing_and_the_feed_stays_pending()
    {
        var id = await FeedAsync(NewsFeedKindSource.Pending);
        FeedWithChange(Rss(true, true, true), async c =>
        {
            // Another worker took the lease: the fence this fetch holds no longer matches.
            var state = await c.NewsFeedFetchStates.SingleAsync(s => s.NewsFeedId == id);
            state.FetchFence = Guid.NewGuid();
            await c.SaveChangesAsync();
        });

        await TickAsync();

        Assert.Equal(NewsFeedKindSource.Pending, (await FeedRowAsync(id)).KindSource);
        Assert.Empty(await news.ArticlesAsync(id));
    }

    [Fact]
    public async Task The_decision_writes_nothing_once_a_user_decided_first()
    {
        var id = await FeedAsync(NewsFeedKindSource.User);

        var decided = await news.WithContextAsync(async c =>
        {
            var result = await NewsFeedKindDecision.DecideAsync(c, id, NewsFeedKind.Podcast, CancellationToken.None);
            await c.SaveChangesAsync();
            return result;
        });

        Assert.False(decided);
        var feed = await FeedRowAsync(id);
        Assert.Equal((NewsFeedKind.Article, NewsFeedKindSource.User), (feed.Kind, feed.KindSource));
    }

    [Theory]
    [InlineData(new bool[0], null)]
    [InlineData(new[] { true }, NewsFeedKind.Podcast)]
    [InlineData(new[] { true, false }, NewsFeedKind.Article)]
    [InlineData(new[] { true, true }, NewsFeedKind.Podcast)]
    [InlineData(new[] { true, false, false }, NewsFeedKind.Article)]
    [InlineData(new[] { true, true, false, false }, NewsFeedKind.Podcast)]
    [InlineData(new[] { false, false, false }, NewsFeedKind.Article)]
    public void AC8_The_classifier_needs_unanimity_below_three_items_and_a_half_from_three(bool[] audio, NewsFeedKind? expected)
    {
        var parsed = NewsFeedParser.Parse(Encoding.UTF8.GetBytes(Rss(audio)), null, null);

        Assert.Equal(NewsFeedParseOutcome.Ok, parsed.Outcome);
        Assert.Equal(expected, NewsFeedKindClassifier.Classify(parsed.Feed!));
    }
}
