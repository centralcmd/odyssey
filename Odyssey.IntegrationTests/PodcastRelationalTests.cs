// EF1002 flags interpolation into ExecuteSqlRawAsync. Every value interpolated below is a Guid this test generated.
#pragma warning disable EF1002

using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Odyssey.Context;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Internet.News;
using Odyssey.Core.Internet.News.Jobs;
using Odyssey.Core.Internet.News.Podcasts;
using Odyssey.Core.Internet.News.Reading;
using Odyssey.Core.Journal.Thumbnails;
using Odyssey.Dtos;
using Odyssey.Dtos.Internet;
using Odyssey.Testing.FileStorage;
using Odyssey.Testing.Fixtures;
using Odyssey.Testing.News;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// Podcasts on real MariaDB (issue #556 §3.6, §3.8, §4, AC 19, 34, 35): the generated download guards that keep one
/// download per feed and per host across replicas, the reservation's <c>FOR UPDATE</c>, the relative counter updates,
/// the purge against the RESTRICT keys to <c>StoredObjects</c>, the retention predicate's date arithmetic, and the
/// episode list's query.
/// </summary>
[Collection(MariaDbSharedDatabaseCollection.Name)]
public sealed class PodcastRelationalTests(MariaDbFixture fixture) : IAsyncDisposable
{
    private const string FeedUrl = "https://show.example.org/podcast.xml";
    private const string Audio = "https://cdn.example.org/1.mp3";
    private const string Cover = "https://show.example.org/cover.jpg";
    private const int DuplicateKey = 1062;

    private readonly DirectoryInfo volume = Directory.CreateTempSubdirectory("odyssey-it-podcast-");
    private readonly TestClock clock = new();
    private readonly List<NewsJobHarness> extra = [];
    private NewsJobHarness? news;
    private string connection = string.Empty;

    public async ValueTask DisposeAsync()
    {
        if (news is not null)
        {
            await news.DisposeAsync();
        }

        foreach (var harness in extra)
        {
            await harness.DisposeAsync();
        }

        volume.Delete(recursive: true);
    }

    private async Task<NewsJobHarness> HarnessAsync()
    {
        connection = await fixture.CreateMigratedDatabaseAsync($"odyssey_podcast_{Guid.NewGuid():N}"[..40]);
        news = await NewsJobHarness.CreateAsync(
            options => options.UseMySql(connection, ServerVersion.AutoDetect(connection), OdysseyDatabaseRetry.Configure),
            volume.FullName, clock, configureServices: services =>
            {
                services.AddSingleton<PodcastAudioDownloadJob>();
                services.AddSingleton<PodcastAudioRetentionJob>();
                services.AddSingleton<IPhotoThumbnailRenderer>(new Renderer());
                services.AddSingleton(new PhotoThumbnailProcessHooks { Exit = _ => { } });
            });
        return news;
    }

    /// <summary>A second worker replica over the same database and the same fake publishers.</summary>
    private async Task<NewsJobHarness> ReplicaAsync(NewsJobHarness first)
    {
        var replica = await NewsJobHarness.CreateAsync(
            options => options.UseMySql(connection, ServerVersion.AutoDetect(connection), OdysseyDatabaseRetry.Configure),
            volume.FullName, clock, first.Server, configureServices: services => services.AddSingleton<PodcastAudioDownloadJob>());
        extra.Add(replica);
        return replica;
    }

    private sealed class Renderer : IPhotoThumbnailRenderer
    {
        public ThumbnailRenderResult Render(ThumbnailRenderRequest request) =>
            ThumbnailRenderResult.Rendered(new ThumbnailRendition([1, 2, 3, 4], 400, 400), new ThumbnailRendition([1, 2], 200, 200));
    }

    private static string Show(params string[] audio) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd">
        <channel><title>The Show</title><link>https://show.example.org/</link><itunes:image href="{Cover}"/>
        {string.Concat(audio.Select((url, i) => $"""
            <item><guid isPermaLink="false">ep-{i}</guid><title>Episode {i}</title><description>Notes.</description>
            <pubDate>Sun, 2{i} Oct 2026 07:00:00 GMT</pubDate><enclosure url="{url}" type="audio/mpeg" length="10"/></item>
            """))}
        </channel></rss>
        """;

    private async Task<Guid> PodcastAsync(NewsJobHarness harness, params string[] audio)
    {
        harness.Server.Feed(FeedUrl, Show(audio));
        harness.Server.Bytes(Cover, ContactImageFixtures.BaselineJpeg(), "image/jpeg");
        var feedId = await harness.AddFeedAsync(FeedUrl);
        await harness.WithContextAsync(c => c.Database.ExecuteSqlRawAsync(
            $"UPDATE `NewsFeeds` SET `Kind` = 1, `AutoDeleteEnabled` = 1, `AutoDeleteAfterDays` = 30 WHERE `NewsFeedId` = '{feedId}'"));
        await harness.Job.RunOnceAsync(CancellationToken.None);
        return feedId;
    }

    private Task QueueAllAsync(NewsJobHarness harness) =>
        harness.WithContextAsync(async c =>
        {
            var requests = new PodcastAudioRequests();
            foreach (var id in await c.PodcastEpisodeAudio.Select(a => a.NewsArticleId).ToListAsync())
            {
                await requests.RequestAsync(c, id, clock.GetUtcNow().UtcDateTime, CancellationToken.None);
            }
        });

    /// <summary>AC 16, 19 on MariaDB: the reservation under its lock, the store write, the relative counters.</summary>
    [SkippableFact]
    public async Task A_download_reserves_stores_and_counts_its_bytes_through_the_relational_paths()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        var file = PodcastAudioFixtures.Mp3([new(0, null, "Intro"), new(5_000, null, "Main")]);
        harness.Server.Bytes(Audio, file, "audio/mpeg");
        await PodcastAsync(harness, Audio);
        await QueueAllAsync(harness);

        await harness.Host.Services.GetRequiredService<PodcastAudioDownloadJob>().RunOnceAsync(CancellationToken.None);

        await harness.WithContextAsync(async c =>
        {
            var audio = await c.PodcastEpisodeAudio.AsNoTracking().SingleAsync();
            Assert.Equal((PodcastAudioState.Stored, (long?)file.Length, 0L), (audio.State, audio.SizeBytes, audio.ReservedBytes));
            Assert.Null(audio.FeedDownloadGuard);
            var totals = await c.NewsStorageTotals.AsNoTracking().SingleAsync();
            Assert.Equal((file.LongLength, 0L), (totals.AudioBytes, totals.AudioReservedBytes));
            Assert.Equal(2, await c.PodcastChapters.CountAsync(ch => ch.Source == PodcastChapterSource.AudioFile));
        });
    }

    /// <summary>§3.6 step 2 (arch R3): the generated guards refuse a second live download of one feed or one host.</summary>
    [SkippableFact]
    public async Task The_generated_guards_allow_one_download_per_feed_and_per_host()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        await PodcastAsync(harness, Audio, "https://cdn.example.org/2.mp3");
        var ids = await harness.WithContextAsync(c => c.PodcastEpisodeAudio.Select(a => a.NewsArticleId).ToListAsync());

        await harness.WithContextAsync(c => c.Database.ExecuteSqlRawAsync(
            $"UPDATE `PodcastEpisodeAudio` SET `State` = 2 WHERE `NewsArticleId` = '{ids[0]}'"));
        var second = await Assert.ThrowsAsync<MySqlException>(() => harness.WithContextAsync(c => c.Database.ExecuteSqlRawAsync(
            $"UPDATE `PodcastEpisodeAudio` SET `State` = 2 WHERE `NewsArticleId` = '{ids[1]}'")));
        Assert.Equal(DuplicateKey, second.Number);

        // Another feed on the same host is refused by the host guard; freeing the first lets it through.
        await harness.WithContextAsync(c => c.Database.ExecuteSqlRawAsync(
            $"UPDATE `PodcastEpisodeAudio` SET `State` = 1 WHERE `NewsArticleId` = '{ids[0]}'"));
        Assert.Equal(1, await harness.WithContextAsync(c => c.Database.ExecuteSqlRawAsync(
            $"UPDATE `PodcastEpisodeAudio` SET `State` = 2 WHERE `NewsArticleId` = '{ids[1]}'")));
    }

    /// <summary>AC 34 on MariaDB: the purge releases audio and artwork through the RESTRICT keys and zeroes the totals.</summary>
    [SkippableFact]
    public async Task Deleting_a_podcast_feed_purges_its_rows_and_releases_its_files()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        harness.Server.Bytes(Audio, PodcastAudioFixtures.Mp3(), "audio/mpeg");
        var feedId = await PodcastAsync(harness, Audio);
        await QueueAllAsync(harness);
        await harness.Host.Services.GetRequiredService<PodcastAudioDownloadJob>().RunOnceAsync(CancellationToken.None);
        await harness.WithContextAsync(c => c.Database.ExecuteSqlRawAsync(
            $"UPDATE `NewsFeeds` SET `DeletionRequestedAtUtc` = NOW() WHERE `NewsFeedId` = '{feedId}'"));

        await harness.Job.RunOnceAsync(CancellationToken.None);

        await harness.WithContextAsync(async c =>
        {
            Assert.False(await c.NewsFeeds.AnyAsync());
            Assert.False(await c.PodcastEpisodeAudio.AnyAsync());
            Assert.False(await c.PodcastArtworkFiles.AnyAsync());
            var released = await c.StoredObjects.Where(o => o.FeatureKey.StartsWith("Podcast")).ToListAsync();
            Assert.NotEmpty(released);
            Assert.All(released, o => Assert.Equal(StoredObjectState.PendingDelete, o.State));
            var totals = await c.NewsStorageTotals.AsNoTracking().SingleAsync();
            Assert.Equal((0L, 0L), (totals.AudioBytes, totals.ArtworkBytes));
            Assert.True(totals.AudioPendingReleaseBytes > 0);
        });
    }

    /// <summary>
    /// Download all episodes on MariaDB: the raw bulk update queues the feed's <c>None</c> and <c>Failed</c> rows outside
    /// the cooldown, and its <c>EXISTS</c> over <c>NewsFeeds</c> queues nothing once the feed is paused.
    /// </summary>
    [SkippableFact]
    public async Task Download_all_queues_the_feeds_eligible_rows_and_nothing_on_a_paused_feed()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        var feedId = await PodcastAsync(harness, Audio, "https://cdn.example.org/b.mp3", "https://cdn.example.org/c.mp3");
        var now = clock.GetUtcNow().UtcDateTime;
        var ids = await harness.WithContextAsync(c => c.PodcastEpisodeAudio.OrderBy(a => a.NewsArticleId).Select(a => a.NewsArticleId).ToListAsync());
        Assert.Equal(3, ids.Count);
        await harness.WithContextAsync(c => c.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE `PodcastEpisodeAudio` SET `State` = {(byte)PodcastAudioState.Failed}, `Attempts` = 3 WHERE `NewsArticleId` = {ids[0]}"));
        await harness.WithContextAsync(c => c.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE `PodcastEpisodeAudio` SET `LastUserRequestAtUtc` = {now} WHERE `NewsArticleId` = {ids[2]}"));
        var requests = new PodcastAudioRequests();

        await harness.WithContextAsync(c => c.Database.ExecuteSqlInterpolatedAsync($"UPDATE `NewsFeeds` SET `IsActive` = 0 WHERE `NewsFeedId` = {feedId}"));
        Assert.Equal(0, await harness.WithContextAsync(c => requests.RequestAllForFeedAsync(c, feedId, now, CancellationToken.None)));

        await harness.WithContextAsync(c => c.Database.ExecuteSqlInterpolatedAsync($"UPDATE `NewsFeeds` SET `IsActive` = 1 WHERE `NewsFeedId` = {feedId}"));
        Assert.Equal(2, await harness.WithContextAsync(c => requests.RequestAllForFeedAsync(c, feedId, now, CancellationToken.None)));

        var rows = await harness.WithContextAsync(c => c.PodcastEpisodeAudio.AsNoTracking().ToDictionaryAsync(a => a.NewsArticleId));
        Assert.Equal((PodcastAudioState.Queued, (byte)0), (rows[ids[0]].State, rows[ids[0]].Attempts));
        Assert.Equal(PodcastAudioState.Queued, rows[ids[1]].State);
        Assert.Equal(PodcastAudioRequestedBy.User, rows[ids[1]].RequestedBy);
        Assert.Equal(PodcastAudioState.None, rows[ids[2]].State);
    }

    /// <summary>AC 22 on MariaDB: the retention predicate's date arithmetic translates and releases the due row.</summary>
    [SkippableFact]
    public async Task Retention_releases_audio_past_its_countdown()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        harness.Server.Bytes(Audio, PodcastAudioFixtures.Mp3(), "audio/mpeg");
        await PodcastAsync(harness, Audio);
        await QueueAllAsync(harness);
        await harness.Host.Services.GetRequiredService<PodcastAudioDownloadJob>().RunOnceAsync(CancellationToken.None);
        var played = clock.GetUtcNow().UtcDateTime;
        await harness.WithContextAsync(c => c.Database.ExecuteSqlInterpolatedAsync($"UPDATE `PodcastEpisodes` SET `LastPlayedAtUtc` = {played}"));
        var retention = harness.Host.Services.GetRequiredService<PodcastAudioRetentionJob>();

        clock.Advance(TimeSpan.FromDays(29));
        Assert.Equal(0, (await retention.PassAsync(CancellationToken.None)).Released);
        clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(1, (await retention.PassAsync(CancellationToken.None)).Released);
        Assert.Equal(PodcastAudioState.None, await harness.WithContextAsync(c => c.PodcastEpisodeAudio.Select(a => a.State).SingleAsync()));
    }

    private PodcastEpisodeService EpisodeService(IServiceProvider services)
    {
        var context = services.GetRequiredService<OdysseyContext>();
        var volumes = services.GetRequiredService<FileStorageVolumeRegistry>();
        var protection = DataProtectionProvider.Create("odyssey-it-podcasts");
        var search = new NewsArticleSearch(context);
        var articles = new NewsArticleService(context, search, new NewsListCursor(protection), new NewsCounterWriter(), null!, volumes,
            clock, NullLogger<NewsArticleService>.Instance);
        return new PodcastEpisodeService(context, articles, search, new PodcastEpisodeCursor(protection), new PodcastAudioRequests(),
            new NewsCounterWriter(), services.GetRequiredService<INewsSettingsLookup>(), null!, volumes, clock,
            NullLogger<PodcastEpisodeService>.Instance);
    }

    private async Task<NewsJobHarness> StoredEpisodeAsync()
    {
        var harness = await HarnessAsync();
        harness.Server.Bytes(Audio, PodcastAudioFixtures.Mp3(), "audio/mpeg");
        await PodcastAsync(harness, Audio);
        await QueueAllAsync(harness);
        await harness.Host.Services.GetRequiredService<PodcastAudioDownloadJob>().RunOnceAsync(CancellationToken.None);
        Assert.Equal(PodcastAudioState.Stored, await harness.WithContextAsync(c => c.PodcastEpisodeAudio.Select(a => a.State).SingleAsync()));
        return harness;
    }

    /// <summary>
    /// Issue #593 AC 13 on MariaDB: the consumption rule's <c>CASE</c> agrees with the in-memory form for every stamp
    /// combination — the case <c>GREATEST</c> would get wrong is one stamp <c>NULL</c>.
    /// </summary>
    [SkippableFact]
    public async Task Playback_the_consumption_rule_translates_and_agrees_with_its_in_memory_form()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await StoredEpisodeAsync();
        var stored = await harness.WithContextAsync(c => c.PodcastEpisodeAudio.Select(a => a.StoredAtUtc).SingleAsync());
        DateTime?[] stamps = [null, stored!.Value.AddDays(-1), stored.Value, stored.Value.AddDays(1), stored.Value.AddDays(2)];
        foreach (var played in stamps)
        {
            foreach (var listened in stamps)
            {
                await harness.WithContextAsync(c => c.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE `PodcastEpisodes` SET `LastPlayedAtUtc` = {played}, `LastListenedAtUtc` = {listened}"));
                var queried = await harness.WithContextAsync(c =>
                    PodcastConsumption.Rows(c.PodcastEpisodeAudio.AsNoTracking(), c.PodcastEpisodes.AsNoTracking()).Select(r => r.ConsumedAtUtc).SingleAsync());
                Assert.Equal(PodcastConsumption.ConsumedAt(played, listened, stored), queried);
            }
        }
    }

    /// <summary>Issue #593 AC 14 on MariaDB: saved on day 0 and listened on day 20 releases on day 50, not day 30.</summary>
    [SkippableFact]
    public async Task Playback_retention_counts_from_the_later_of_saved_and_listened()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await StoredEpisodeAsync();
        var start = clock.GetUtcNow().UtcDateTime;
        var listened = start.AddDays(20);
        await harness.WithContextAsync(c => c.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE `PodcastEpisodes` SET `LastPlayedAtUtc` = {start}, `LastListenedAtUtc` = {listened}"));
        var retention = harness.Host.Services.GetRequiredService<PodcastAudioRetentionJob>();

        clock.Advance(TimeSpan.FromDays(31));
        Assert.Equal(0, (await retention.PassAsync(CancellationToken.None)).Released);
        clock.Advance(TimeSpan.FromDays(20));
        Assert.Equal(1, (await retention.PassAsync(CancellationToken.None)).Released);
    }

    /// <summary>
    /// Issue #593 AC 8–11 on MariaDB: the conditional updates translate. A repeated identical save is still saved (not a
    /// 404 from zero changed rows), a finish stamps and clears, and a save inside the guard window is ignored.
    /// </summary>
    [SkippableFact]
    public async Task Playback_saves_finishes_and_guards_through_the_relational_updates()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await StoredEpisodeAsync();
        var id = await harness.WithContextAsync(c => c.PodcastEpisodes.Select(e => e.NewsArticleId).SingleAsync());
        await using var scope = harness.Scope();
        var service = EpisodeService(scope.ServiceProvider);
        Task<PodcastEpisode> RowAsync() => harness.WithContextAsync(c => c.PodcastEpisodes.AsNoTracking().SingleAsync());

        Assert.Equal(PodcastPlaybackOutcome.Saved, await service.SavePlaybackAsync(id, new PodcastPlaybackUpdate { PositionSeconds = 1234 }, CancellationToken.None));
        Assert.Equal(PodcastPlaybackOutcome.Saved, await service.SavePlaybackAsync(id, new PodcastPlaybackUpdate { PositionSeconds = 1234 }, CancellationToken.None));
        Assert.Equal(1234, (await RowAsync()).PlaybackPositionSeconds);
        Assert.Equal(PodcastPlaybackOutcome.NotFound, await service.SavePlaybackAsync(Guid.NewGuid(), new PodcastPlaybackUpdate { PositionSeconds = 1 }, CancellationToken.None));

        Assert.Equal(PodcastPlaybackOutcome.Saved, await service.SavePlaybackAsync(id, new PodcastPlaybackUpdate { Completed = true }, CancellationToken.None));
        var finished = await RowAsync();
        Assert.Equal((clock.GetUtcNow().UtcDateTime, (int?)null), (finished.LastListenedAtUtc!.Value, finished.PlaybackPositionSeconds));

        clock.Advance(TimeSpan.FromSeconds(30));
        await service.SavePlaybackAsync(id, new PodcastPlaybackUpdate { PositionSeconds = 3000 }, CancellationToken.None);
        Assert.Null((await RowAsync()).PlaybackPositionSeconds);
        clock.Advance(TimeSpan.FromSeconds(PodcastLimits.PlaybackCompletionGuardSeconds));
        await service.SavePlaybackAsync(id, new PodcastPlaybackUpdate { PositionSeconds = 3000 }, CancellationToken.None);
        Assert.Equal(3000, (await RowAsync()).PlaybackPositionSeconds);
    }

    /// <summary>
    /// The new state on MariaDB: both columns default to <c>0</c>, and the one-episode set, the feed's bulk mark-seen, the
    /// device stamp and the finished listen each clear or set it through their raw statements.
    /// </summary>
    [SkippableFact]
    public async Task The_new_state_is_set_and_cleared_through_the_relational_updates()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await StoredEpisodeAsync();
        var (id, feedId) = await harness.WithContextAsync(async c =>
        {
            var row = await c.PodcastEpisodes.AsNoTracking().SingleAsync();
            return (row.NewsArticleId, row.NewsFeedId);
        });
        await using var scope = harness.Scope();
        var service = EpisodeService(scope.ServiceProvider);
        Task<bool> IsNewAsync() => harness.WithContextAsync(c => c.PodcastEpisodes.AsNoTracking().Select(e => e.IsNew).SingleAsync());

        var defaults = await harness.WithContextAsync(c => c.Database.SqlQuery<string>($"""
            SELECT CONCAT(`TABLE_NAME`, '.', `COLUMN_NAME`, '=', `COLUMN_DEFAULT`) AS `Value` FROM `information_schema`.`COLUMNS`
            WHERE `TABLE_SCHEMA` = DATABASE() AND ((`TABLE_NAME` = 'PodcastEpisodes' AND `COLUMN_NAME` = 'IsNew')
                OR (`TABLE_NAME` = 'NewsFeeds' AND `COLUMN_NAME` = 'MarkNewItemsRead'))
            """).ToListAsync());
        Assert.Equal(["NewsFeeds.MarkNewItemsRead=0", "PodcastEpisodes.IsNew=0"], defaults.Order());
        Assert.False(await IsNewAsync());

        Assert.True(await service.SetNewAsync(id, true, CancellationToken.None));
        Assert.True(await IsNewAsync());
        Assert.Single((await service.ListAsync(new PodcastEpisodesQueryParams { IsNew = true }, CancellationToken.None)).Items);
        Assert.Empty((await service.ListAsync(new PodcastEpisodesQueryParams { IsNew = false }, CancellationToken.None)).Items);
        Assert.False(await service.SetNewAsync(Guid.NewGuid(), true, CancellationToken.None));

        Assert.Equal(1, (await service.MarkFeedSeenAsync(feedId, CancellationToken.None))!.MarkedCount);
        Assert.False(await IsNewAsync());
        Assert.Equal(0, (await service.MarkFeedSeenAsync(feedId, CancellationToken.None))!.MarkedCount);

        await service.SetNewAsync(id, true, CancellationToken.None);
        await service.StampPlayedAsync(id, CancellationToken.None);
        Assert.False(await IsNewAsync());

        await service.SetNewAsync(id, true, CancellationToken.None);
        Assert.Equal(PodcastPlaybackOutcome.Saved, await service.SavePlaybackAsync(id, new PodcastPlaybackUpdate { Completed = true }, CancellationToken.None));
        Assert.False(await IsNewAsync());
    }

    /// <summary>Issue #593 AC 19: the migrated CHECK bounds the shared position at 0 … one week.</summary>
    [SkippableTheory]
    [InlineData(-1)]
    [InlineData(604_801)]
    public async Task Playback_the_check_constraint_bounds_the_position(int position)
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await StoredEpisodeAsync();
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => harness.WithContextAsync(c =>
            c.Database.ExecuteSqlInterpolatedAsync($"UPDATE `PodcastEpisodes` SET `PlaybackPositionSeconds` = {position}")));
        Assert.Contains("CK_PodcastEpisodes_Ranges", failure.ToString(), StringComparison.Ordinal);
    }

    /// <summary>§5.2 #6 on MariaDB: the list's joins, the audio-state filter and the keyset translate.</summary>
    [SkippableFact]
    public async Task The_episode_list_filters_and_pages_on_mariadb()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        await PodcastAsync(harness, Audio, "https://cdn.example.org/2.mp3", "https://cdn.example.org/3.mp3");
        await using var scope = harness.Scope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        var volumes = scope.ServiceProvider.GetRequiredService<FileStorageVolumeRegistry>();
        var protection = DataProtectionProvider.Create("odyssey-it-podcasts");
        var search = new NewsArticleSearch(context);
        var articles = new NewsArticleService(context, search, new NewsListCursor(protection), new NewsCounterWriter(), null!, volumes,
            clock, NullLogger<NewsArticleService>.Instance);
        var service = new PodcastEpisodeService(context, articles, search, new PodcastEpisodeCursor(protection), new PodcastAudioRequests(),
            new NewsCounterWriter(), scope.ServiceProvider.GetRequiredService<INewsSettingsLookup>(), null!, volumes, clock,
            NullLogger<PodcastEpisodeService>.Instance);

        var first = await service.ListAsync(new PodcastEpisodesQueryParams { Limit = 2 }, CancellationToken.None);
        var second = await service.ListAsync(new PodcastEpisodesQueryParams { Limit = 2, Cursor = first.NextCursor }, CancellationToken.None);
        var none = await service.ListAsync(new PodcastEpisodesQueryParams { AudioState = [PodcastAudioState.Stored] }, CancellationToken.None);

        Assert.Equal(3, first.TotalCount);
        Assert.Equal(3, first.Items.Concat(second.Items).Select(i => i.Id).Distinct().Count());
        Assert.True(first.Items[0].SortAtUtc >= first.Items[1].SortAtUtc);
        Assert.Empty(none.Items);
    }

    /// <summary>AC 17 on MariaDB: two replicas running at once never download two episodes of one feed together.</summary>
    [SkippableFact]
    public async Task Two_replicas_running_at_once_download_one_episode_of_a_feed_at_a_time()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var first = await HarnessAsync();
        var second = await ReplicaAsync(first);
        // The winner's download is held open until the other replica has ended its run: a download that finished first
        // would free the feed, and the other replica would then rightly take the second episode.
        using var release = new ManualResetEventSlim();
        foreach (var url in new[] { Audio, "https://cdn.example.org/2.mp3" })
        {
            first.Server.Map(url, _ =>
            {
                release.Wait(TimeSpan.FromSeconds(60));
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(PodcastAudioFixtures.Mp3()) };
                response.Content.Headers.TryAddWithoutValidation("Content-Type", "audio/mpeg");
                return response;
            });
        }

        await PodcastAsync(first, Audio, "https://cdn.example.org/2.mp3");
        await QueueAllAsync(first);

        var runs = new[] { first, second }
            .Select(replica => Task.Run(() => replica.Host.Services.GetRequiredService<PodcastAudioDownloadJob>().RunOnceAsync(CancellationToken.None)))
            .ToList();
        try
        {
            // Two downloads at once would hold both runs open, and this would time out.
            await await Task.WhenAny(runs).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal([PodcastAudioState.Queued, PodcastAudioState.Downloading], await StatesAsync());
        }
        finally
        {
            release.Set();
        }

        await Task.WhenAll(runs);
        Assert.Equal([PodcastAudioState.Queued, PodcastAudioState.Stored], await StatesAsync());

        async Task<List<PodcastAudioState>> StatesAsync() =>
            [.. (await first.WithContextAsync(c => c.PodcastEpisodeAudio.Select(a => a.State).ToListAsync())).Order()];
    }

    /// <summary>AC 19 on MariaDB: two replicas whose downloads would together cross the quota — the lock admits one.</summary>
    [SkippableFact]
    public async Task The_reservation_lock_admits_one_of_two_downloads_that_together_cross_the_quota()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var first = await HarnessAsync();
        var file = PodcastAudioFixtures.Mp3(frames: 64);
        const string Other = "https://other.example.net/podcast.xml";
        const string OtherAudio = "https://media.example.net/1.mp3";
        first.Server.Bytes(Audio, file, "audio/mpeg");
        first.Server.Bytes(OtherAudio, file, "audio/mpeg");
        await first.WithContextAsync(c =>
            c.Database.ExecuteSqlRawAsync("UPDATE `SystemSettings` SET `Value` = '1' WHERE `Key` = 'PodcastAudioStoreMaxGiB'"));
        var second = await ReplicaAsync(first);
        await PodcastAsync(first, Audio);
        first.Server.Feed(Other, Show(OtherAudio));
        var otherFeed = await first.AddFeedAsync(Other);
        await first.WithContextAsync(c => c.Database.ExecuteSqlRawAsync($"UPDATE `NewsFeeds` SET `Kind` = 1 WHERE `NewsFeedId` = '{otherFeed}'"));
        await first.Job.RunOnceAsync(CancellationToken.None);
        await QueueAllAsync(first);
        // After the news ticks, whose maintenance recounts the totals: room for one file and a half, so both downloads
        // pass every check alone, not together.
        await first.WithContextAsync(c =>
            c.Database.ExecuteSqlRawAsync($"UPDATE `NewsStorageTotals` SET `AudioBytes` = {(1L << 30) - (file.Length * 3 / 2)}"));

        await Task.WhenAll(
            first.Host.Services.GetRequiredService<PodcastAudioDownloadJob>().RunOnceAsync(CancellationToken.None),
            second.Host.Services.GetRequiredService<PodcastAudioDownloadJob>().RunOnceAsync(CancellationToken.None));

        await first.WithContextAsync(async c =>
        {
            var rows = await c.PodcastEpisodeAudio.AsNoTracking().ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.Equal(1, rows.Count(r => r.State == PodcastAudioState.Stored));
            Assert.Equal(1, rows.Count(r => r.State == PodcastAudioState.Deferred && r.DeferredReason == PodcastAudioDeferredReason.AudioQuota));
            Assert.Equal(0L, (await c.NewsStorageTotals.AsNoTracking().SingleAsync()).AudioReservedBytes);
        });
    }
}
