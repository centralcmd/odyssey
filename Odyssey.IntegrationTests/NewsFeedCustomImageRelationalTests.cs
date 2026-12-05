using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Core.Finance;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Internet.News.CustomImages;
using Odyssey.Core.Internet.News.CustomImages.Files;
using Odyssey.Core.Internet.News.Reading;
using Odyssey.Dtos.Internet;
using Odyssey.Testing.FileStorage;
using Odyssey.Testing.Fixtures;
using Odyssey.Testing.News;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// A feed's uploaded image on real MariaDB (issue #647 §3, §4.1, §14): the three keys, both races (two concurrent
/// replaces trip the concurrency token, two concurrent first uploads trip the primary key), the purge race on the feed
/// key, an unclassified failure left to the sweep, the tampered-row repair and the purge's release. EF InMemory enforces
/// none of the keys and no transaction, so none of this is visible to the fast tiers.
/// </summary>
/// <remarks>
/// The races are made DETERMINISTIC: the loser's save runs the winner's whole request from a <see cref="SaveChangesInterceptor"/>
/// after the loser has read and staged everything, the exact interleaving two real requests can produce.
/// </remarks>
[Collection(MariaDbSharedDatabaseCollection.Name)]
public sealed class NewsFeedCustomImageRelationalTests(MariaDbFixture fixture) : IAsyncDisposable
{
    private const string FeedUrl = "https://feeds.example.org/rss";
    private const string UploaderId = "feed-image-uploader";

    private readonly DirectoryInfo volume = Directory.CreateTempSubdirectory("odyssey-it-feed-image-");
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

    // ── Keys ────────────────────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task The_keys_are_cascade_from_the_feed_restrict_unique_to_the_object_and_set_null_indexed_to_the_user()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();

        var rules = await harness.WithContextAsync(async c =>
        {
            var found = new Dictionary<string, string>(StringComparer.Ordinal);
            var db = c.Database.GetDbConnection();
            await db.OpenAsync();
            await using var command = db.CreateCommand();
            command.CommandText =
                "SELECT k.COLUMN_NAME, r.DELETE_RULE FROM information_schema.REFERENTIAL_CONSTRAINTS r "
                + "JOIN information_schema.KEY_COLUMN_USAGE k ON k.CONSTRAINT_SCHEMA = r.CONSTRAINT_SCHEMA AND k.CONSTRAINT_NAME = r.CONSTRAINT_NAME "
                + "WHERE r.CONSTRAINT_SCHEMA = DATABASE() AND r.TABLE_NAME = 'NewsFeedCustomImages'";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                found[reader.GetString(0)] = reader.GetString(1);
            }

            return found;
        });
        var indexes = await harness.WithContextAsync(async c =>
        {
            var found = new Dictionary<string, bool>(StringComparer.Ordinal);
            var db = c.Database.GetDbConnection();
            await db.OpenAsync();
            await using var command = db.CreateCommand();
            command.CommandText =
                "SELECT COLUMN_NAME, MIN(NON_UNIQUE) FROM information_schema.STATISTICS "
                + "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'NewsFeedCustomImages' AND SEQ_IN_INDEX = 1 GROUP BY COLUMN_NAME";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                found[reader.GetString(0)] = Convert.ToInt64(reader.GetValue(1)) == 0;
            }

            return found;
        });

        Assert.Equal("CASCADE", rules["NewsFeedId"]);
        Assert.Equal("RESTRICT", rules["StoredObjectId"]);
        Assert.Equal("SET NULL", rules["UploadedByUserId"]);
        Assert.True(indexes["StoredObjectId"]);
        Assert.False(indexes["UploadedByUserId"]);
    }

    [SkippableFact]
    public async Task A_stored_object_with_an_image_cannot_be_deleted_and_a_deleted_uploader_leaves_the_image()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        var feedId = await harness.AddFeedAsync(FeedUrl);
        await UploadAsync(harness, feedId, ContactImageFixtures.BaselinePng(), "image/png");
        var row = await RowAsync(harness, feedId);

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => harness.WithContextAsync(c =>
            c.Database.ExecuteSqlRawAsync("DELETE FROM `StoredObjects` WHERE `Id` = {0}", row!.StoredObjectId)));
        Assert.Contains("foreign key", refused.Message, StringComparison.OrdinalIgnoreCase);

        await harness.WithContextAsync(c => c.Database.ExecuteSqlRawAsync("DELETE FROM `AspNetUsers` WHERE `Id` = {0}", UploaderId));
        var after = await RowAsync(harness, feedId);
        Assert.NotNull(after);
        Assert.Null(after!.UploadedByUserId);
    }

    // ── Races ───────────────────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Two_concurrent_replaces_the_loser_is_409_and_its_reservation_is_gone()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        var feedId = await harness.AddFeedAsync(FeedUrl);
        await UploadAsync(harness, feedId, ContactImageFixtures.BaselinePng(), "image/png");

        var error = await Assert.ThrowsAsync<NewsException>(() => UploadWithInterleavingAsync(
            harness, feedId, ContactImageFixtures.StillWebp(), "image/webp",
            () => UploadAsync(harness, feedId, ContactImageFixtures.BaselineJpeg(), "image/jpeg")));

        Assert.Equal(409, error.StatusCode);
        Assert.Equal(NewsErrorCodes.CustomImageChanged, error.Code);
        var winner = await RowAsync(harness, feedId);
        Assert.Equal("image/jpeg", winner!.ContentType);
        await AssertOnlyTheRowsObjectRemainsAsync(harness, winner.StoredObjectId);
    }

    [SkippableFact]
    public async Task Two_concurrent_first_uploads_the_loser_is_409_and_its_reservation_is_gone()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        var feedId = await harness.AddFeedAsync(FeedUrl);

        var error = await Assert.ThrowsAsync<NewsException>(() => UploadWithInterleavingAsync(
            harness, feedId, ContactImageFixtures.StillWebp(), "image/webp",
            () => UploadAsync(harness, feedId, ContactImageFixtures.BaselineJpeg(), "image/jpeg")));

        Assert.Equal(409, error.StatusCode);
        var winner = await RowAsync(harness, feedId);
        Assert.Equal("image/jpeg", winner!.ContentType);
        await AssertOnlyTheRowsObjectRemainsAsync(harness, winner.StoredObjectId);
    }

    [SkippableFact]
    public async Task A_feed_purged_between_the_check_and_the_insert_is_not_found_and_the_reservation_is_gone()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        var feedId = await harness.AddFeedAsync(FeedUrl);

        var outcome = await UploadWithInterleavingAsync(
            harness, feedId, ContactImageFixtures.BaselinePng(), "image/png",
            async () =>
            {
                await harness.WithContextAsync(c => c.Database.ExecuteSqlRawAsync(
                    "UPDATE `NewsFeeds` SET `DeletionRequestedAtUtc` = UTC_TIMESTAMP() WHERE `NewsFeedId` = {0}", feedId));
                await harness.Job.RunOnceAsync(CancellationToken.None);
            });

        Assert.Equal(NewsFeedCustomImageUploadOutcome.FeedNotFound, outcome);
        Assert.False(await harness.WithContextAsync(c => c.NewsFeeds.AnyAsync(f => f.NewsFeedId == feedId)));
        Assert.Equal(0, await harness.WithContextAsync(c => c.StoredObjects.CountAsync(o => o.FeatureKey == NewsFeedCustomImageStorage.FeatureKey)));
        Assert.Empty(FilesOnDisk());
    }

    [SkippableFact]
    public async Task An_unclassified_save_failure_propagates_and_leaves_the_reservation_to_the_sweep()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        var feedId = await harness.AddFeedAsync(FeedUrl);

        await Assert.ThrowsAsync<DbUpdateException>(() => UploadWithInterleavingAsync(
            harness, feedId, ContactImageFixtures.BaselinePng(), "image/png",
            () => throw new DbUpdateException("A simulated ambiguous failure.")));

        // The save may have committed for all the service knows, so the reservation is not abandoned.
        Assert.Null(await RowAsync(harness, feedId));
        var pending = await harness.WithContextAsync(c => c.StoredObjects.AsNoTracking()
            .Where(o => o.FeatureKey == NewsFeedCustomImageStorage.FeatureKey).Select(o => o.State).ToListAsync());
        Assert.Equal([StoredObjectState.Pending], pending);
        Assert.Single(FilesOnDisk());
    }

    // ── Repair and purge ────────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task A_tampered_row_is_repaired_by_uploading_the_same_bytes()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        var feedId = await harness.AddFeedAsync(FeedUrl);
        await UploadAsync(harness, feedId, ContactImageFixtures.BaselinePng(), "image/png");
        var before = await RowAsync(harness, feedId);
        await harness.WithContextAsync(c => c.Database.ExecuteSqlRawAsync(
            "UPDATE `NewsFeedCustomImages` SET `ContentType` = 'image/svg+xml' WHERE `NewsFeedId` = {0}", feedId));

        var outcome = await UploadAsync(harness, feedId, ContactImageFixtures.BaselinePng(), "image/png");

        var after = await RowAsync(harness, feedId);
        Assert.Equal(NewsFeedCustomImageUploadOutcome.Replaced, outcome);
        Assert.Equal("image/png", after!.ContentType);
        Assert.NotEqual(before!.ImageVersion, after.ImageVersion);
        Assert.NotEqual(before.StoredObjectId, after.StoredObjectId);
        Assert.Equal(StoredObjectState.PendingDelete, await StateAsync(harness, before.StoredObjectId));
    }

    [SkippableFact]
    public async Task Purging_a_feed_removes_its_image_row_and_releases_the_object()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var harness = await HarnessAsync();
        var feedId = await harness.AddFeedAsync(FeedUrl);
        await UploadAsync(harness, feedId, ContactImageFixtures.BaselinePng(), "image/png");
        var row = await RowAsync(harness, feedId);
        await harness.WithContextAsync(c => c.Database.ExecuteSqlRawAsync(
            "UPDATE `NewsFeeds` SET `DeletionRequestedAtUtc` = UTC_TIMESTAMP() WHERE `NewsFeedId` = {0}", feedId));

        await harness.Job.RunOnceAsync(CancellationToken.None);

        Assert.False(await harness.WithContextAsync(c => c.NewsFeeds.AnyAsync(f => f.NewsFeedId == feedId)));
        Assert.Null(await RowAsync(harness, feedId));
        Assert.Equal(StoredObjectState.PendingDelete, await StateAsync(harness, row!.StoredObjectId));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────────

    private async Task<NewsJobHarness> HarnessAsync()
    {
        connection = await fixture.CreateMigratedDatabaseAsync($"odyssey_feedimg_{Guid.NewGuid():N}"[..40]);
        news = await NewsJobHarness.CreateAsync(Use, volume.FullName);
        await news.WithContextAsync(async c =>
        {
            c.Users.Add(new ApplicationUser { Id = UploaderId, UserName = "uploader@example.com", NormalizedUserName = "UPLOADER@EXAMPLE.COM" });
            await c.SaveChangesAsync();
        });
        return news;
    }

    private void Use(DbContextOptionsBuilder<OdysseyContext> options) =>
        options.UseMySql(connection, ServerVersion.AutoDetect(connection), OdysseyDatabaseRetry.Configure);

    private static NewsFeedCustomImageService ServiceFor(IServiceProvider services, OdysseyContext context, IObjectStore store) =>
        new(context, store, new FixedUploadLimits(64L * 1024 * 1024), services.GetRequiredService<TimeProvider>(),
            NullLogger<NewsFeedCustomImageService>.Instance);

    /// <summary>One whole request: its own scope, context and store.</summary>
    private static async Task<NewsFeedCustomImageUploadOutcome> UploadAsync(NewsJobHarness harness, Guid feedId, byte[] bytes, string contentType)
    {
        await using var scope = harness.Scope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        var store = scope.ServiceProvider.GetRequiredService<IObjectStore>();
        return await ServiceFor(scope.ServiceProvider, context, store).UploadAsync(feedId, bytes, contentType, UploaderId);
    }

    /// <summary>
    /// The loser's request, with <paramref name="interleave"/> run once just before its save reaches the database — after
    /// it read the row, wrote its reservation and staged its changes.
    /// </summary>
    private async Task<NewsFeedCustomImageUploadOutcome> UploadWithInterleavingAsync(
        NewsJobHarness harness, Guid feedId, byte[] bytes, string contentType, Func<Task> interleave)
    {
        await using var scope = harness.Scope();
        var builder = new DbContextOptionsBuilder<OdysseyContext>();
        Use(builder);
        builder.AddInterceptors(new BeforeSave(interleave));
        await using var context = new OdysseyContext(builder.Options);
        var store = ActivatorUtilities.CreateInstance<ObjectStore>(scope.ServiceProvider, context);
        return await ServiceFor(scope.ServiceProvider, context, store).UploadAsync(feedId, bytes, contentType, UploaderId);
    }

    private static Task<NewsFeedCustomImage?> RowAsync(NewsJobHarness harness, Guid feedId) =>
        harness.WithContextAsync(c => c.NewsFeedCustomImages.AsNoTracking().SingleOrDefaultAsync(i => i.NewsFeedId == feedId));

    private static Task<StoredObjectState> StateAsync(NewsJobHarness harness, Guid id) =>
        harness.WithContextAsync(c => c.StoredObjects.AsNoTracking().Where(o => o.Id == id).Select(o => o.State).SingleAsync());

    private async Task AssertOnlyTheRowsObjectRemainsAsync(NewsJobHarness harness, Guid storedObjectId)
    {
        var rows = await harness.WithContextAsync(c => c.StoredObjects.AsNoTracking()
            .Where(o => o.FeatureKey == NewsFeedCustomImageStorage.FeatureKey && o.State != StoredObjectState.PendingDelete)
            .Select(o => new { o.Id, o.State }).ToListAsync());
        var only = Assert.Single(rows);
        Assert.Equal(storedObjectId, only.Id);
        Assert.Equal(StoredObjectState.Committed, only.State);

        // The loser's file went with its row; what is left is the winner's and any graced release.
        var released = await harness.WithContextAsync(c => c.StoredObjects.CountAsync(o =>
            o.FeatureKey == NewsFeedCustomImageStorage.FeatureKey && o.State == StoredObjectState.PendingDelete));
        Assert.Equal(1 + released, FilesOnDisk().Count);
    }

    private List<string> FilesOnDisk()
    {
        var root = Path.Combine(volume.FullName, NewsFeedCustomImageStorage.RootFolder);
        return Directory.Exists(root) ? [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)] : [];
    }

    private sealed class BeforeSave(Func<Task> interleave) : SaveChangesInterceptor
    {
        private bool ran;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!ran)
            {
                ran = true;
                await interleave();
            }

            return result;
        }
    }
}
