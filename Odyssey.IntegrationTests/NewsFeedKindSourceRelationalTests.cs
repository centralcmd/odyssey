// EF1002 flags interpolation into ExecuteSqlRawAsync. Every value interpolated below is a Guid or a constant this test
// generated itself — there is no external input.
#pragma warning disable EF1002

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MySqlConnector;
using Odyssey.Context;
using Odyssey.Core.Internet.News.Jobs;
using Odyssey.Dtos.Internet;
using Odyssey.MigrationService;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// Feed type provenance on real MariaDB (issue #610 §4, §11, §12): existing feeds become the user's choice with no
/// backfill, the two CHECKs refuse what they should, and the worker's one conditional write to <c>NewsFeeds</c> decides
/// only a Pending feed that is not being deleted, rotating the settings version. None of it runs on EF InMemory.
/// </summary>
[Collection(MariaDbCollection.Name)]
public class NewsFeedKindSourceRelationalTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_news_kind_source";
    private const int CheckViolation = 4025;

    /// <summary>The migration just before the type-provenance column.</summary>
    private const string BeforeKindSource = "20261129212707_AddNewsAiExtraction";

    [SkippableFact]
    public async Task AC1_A_feed_that_predates_the_column_is_the_users_choice_and_keeps_its_kind()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await RecreateAsync();
        await using var context = NewContext();
        await context.GetService<IMigrator>().MigrateAsync(BeforeKindSource);
        var article = await InsertFeedAsync(context, kind: 0);
        var podcast = await InsertFeedAsync(context, kind: 1);

        await MigrationRunner.MigrateAsync(context, CancellationToken.None);

        var rows = await context.NewsFeeds.AsNoTracking().ToDictionaryAsync(f => f.NewsFeedId);
        Assert.Equal((NewsFeedKind.Article, NewsFeedKindSource.User), (rows[article].Kind, rows[article].KindSource));
        Assert.Equal((NewsFeedKind.Podcast, NewsFeedKindSource.User), (rows[podcast].Kind, rows[podcast].KindSource));
    }

    [SkippableTheory]
    [InlineData("UPDATE `NewsFeeds` SET `KindSource` = 9")]
    [InlineData("UPDATE `NewsFeeds` SET `KindSource` = 1, `Kind` = 1")]
    [InlineData("UPDATE `NewsFeeds` SET `KindSource` = 1, `AutoDownload` = 1")]
    [InlineData("UPDATE `NewsFeeds` SET `KindSource` = 1, `AutoDeleteEnabled` = 1")]
    public async Task AC2_Each_check_refuses_its_violation(string update)
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await using var context = await MigratedAsync();
        await InsertFeedAsync(context, kind: 0);

        var refused = await Assert.ThrowsAsync<MySqlException>(() => context.Database.ExecuteSqlRawAsync(update));

        Assert.Equal(CheckViolation, refused.Number);
    }

    [SkippableFact]
    public async Task AC7_The_decision_sets_the_kind_and_source_and_rotates_the_version_of_a_pending_feed()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await using var context = await MigratedAsync();
        var id = await InsertFeedAsync(context, kind: 0, source: 1);
        var before = (await context.NewsFeeds.AsNoTracking().SingleAsync(f => f.NewsFeedId == id)).SettingsVersion;

        Assert.True(await NewsFeedKindDecision.DecideAsync(context, id, NewsFeedKind.Podcast, CancellationToken.None));

        var feed = await context.NewsFeeds.AsNoTracking().SingleAsync(f => f.NewsFeedId == id);
        Assert.Equal((NewsFeedKind.Podcast, NewsFeedKindSource.Detected), (feed.Kind, feed.KindSource));
        Assert.NotEqual(before, feed.SettingsVersion);
        Assert.Null(feed.KindChangedAtUtc);

        // Once decided, a second decision writes nothing.
        Assert.False(await NewsFeedKindDecision.DecideAsync(context, id, NewsFeedKind.Article, CancellationToken.None));
        Assert.Equal(NewsFeedKind.Podcast, (await context.NewsFeeds.AsNoTracking().SingleAsync(f => f.NewsFeedId == id)).Kind);
    }

    [SkippableFact]
    public async Task AC10_A_user_choice_that_landed_first_wins_and_the_decision_writes_nothing()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await using var context = await MigratedAsync();
        var id = await InsertFeedAsync(context, kind: 1, source: 0);
        var before = (await context.NewsFeeds.AsNoTracking().SingleAsync(f => f.NewsFeedId == id)).SettingsVersion;

        Assert.False(await NewsFeedKindDecision.DecideAsync(context, id, NewsFeedKind.Article, CancellationToken.None));

        var feed = await context.NewsFeeds.AsNoTracking().SingleAsync(f => f.NewsFeedId == id);
        Assert.Equal((NewsFeedKind.Podcast, NewsFeedKindSource.User, before), (feed.Kind, feed.KindSource, feed.SettingsVersion));
    }

    [SkippableFact]
    public async Task A_feed_pending_deletion_is_never_decided()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await using var context = await MigratedAsync();
        var id = await InsertFeedAsync(context, kind: 0, source: 1);
        await context.Database.ExecuteSqlRawAsync($"UPDATE `NewsFeeds` SET `DeletionRequestedAtUtc` = NOW() WHERE `NewsFeedId` = '{id}'");

        Assert.False(await NewsFeedKindDecision.DecideAsync(context, id, NewsFeedKind.Podcast, CancellationToken.None));
        Assert.Equal(NewsFeedKindSource.Pending, (await context.NewsFeeds.AsNoTracking().SingleAsync(f => f.NewsFeedId == id)).KindSource);
    }

    private static async Task<Guid> InsertFeedAsync(OdysseyContext context, int kind, int? source = null)
    {
        var id = Guid.NewGuid();
        var sourceColumn = source is null ? string.Empty : ", `KindSource`";
        var sourceValue = source is null ? string.Empty : $", {source}";
        await context.Database.ExecuteSqlRawAsync(
            $"""
            INSERT INTO `NewsFeeds` (`NewsFeedId`, `Url`, `UrlKeyHash`, `IsActive`, `DownloadImages`, `CreatedAtUtc`, `SettingsVersion`, `Kind`{sourceColumn})
            VALUES ('{id}', 'https://{id:N}.example.com/rss', UNHEX(SHA2('{id}', 256)), 1, 0, '2026-11-01', UUID(), {kind}{sourceValue});
            """);
        return id;
    }

    private async Task<OdysseyContext> MigratedAsync()
    {
        await RecreateAsync();
        var context = NewContext();
        await MigrationRunner.MigrateAsync(context, CancellationToken.None);
        return context;
    }

    private OdysseyContext NewContext() =>
        new(new DbContextOptionsBuilder<OdysseyContext>()
            .UseMySql(fixture.ConnectionStringFor(Database), ServerVersion.AutoDetect(fixture.OdysseyConnectionString))
            .Options);

    private async Task RecreateAsync()
    {
        await using var server = fixture.CreateOdysseyContext();
        await server.Database.ExecuteSqlRawAsync($"DROP DATABASE IF EXISTS `{Database}`");
        await server.Database.ExecuteSqlRawAsync($"CREATE DATABASE `{Database}`");
    }
}
