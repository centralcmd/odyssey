using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Internet.News.Extraction;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The relational half of AI full-article extraction (issue #605 Phase 2, §4.4–§4.5, AC 25, 29): the atomic day counter
/// under concurrent sends at cap − 1, the refund, the CHECKs and the declared on-delete rules of the new tables.
/// </summary>
[Collection(MariaDbSharedDatabaseCollection.Name)]
public class NewsAiExtractionRelationalTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_news_ai_extraction";

    private static readonly DateTime Day = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    [SkippableFact]
    public async Task Two_concurrent_sends_at_cap_minus_one_take_exactly_one_send()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateMigratedDatabaseAsync(Database);
        await using (var seed = NewContext())
        {
            await seed.Database.ExecuteSqlRawAsync("DELETE FROM `NewsAiExtractionUsage`");
            Assert.True(await NewsAiExtractionUsageCounter.TryTakeAsync(seed, Day, cap: 2, CancellationToken.None));
        }

        var taken = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var context = NewContext();
            var strategy = context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await context.Database.BeginTransactionAsync();
                var ok = await NewsAiExtractionUsageCounter.TryTakeAsync(context, Day, cap: 2, CancellationToken.None);
                await Task.Delay(200);
                await transaction.CommitAsync();
                return ok;
            });
        }));

        Assert.Equal(1, taken.Count(t => t));
        await using var verify = NewContext();
        Assert.Equal(2, await verify.NewsAiExtractionUsage.Where(u => u.UsageDateUtc == Day.Date).Select(u => u.SentCount).SingleAsync());
        Assert.False(await NewsAiExtractionUsageCounter.TryTakeAsync(verify, Day, cap: 2, CancellationToken.None));
    }

    [SkippableFact]
    public async Task A_refund_gives_one_send_back_and_never_goes_below_zero()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateMigratedDatabaseAsync(Database);
        var day = Day.AddDays(3);
        await using var context = NewContext();
        await context.Database.ExecuteSqlRawAsync("DELETE FROM `NewsAiExtractionUsage` WHERE `UsageDateUtc` = {0}", day.Date);

        Assert.True(await NewsAiExtractionUsageCounter.TryTakeAsync(context, day, cap: 5, CancellationToken.None));
        await NewsAiExtractionUsageCounter.RefundAsync(context, day, CancellationToken.None);
        await NewsAiExtractionUsageCounter.RefundAsync(context, day, CancellationToken.None);

        Assert.Equal(0, await context.NewsAiExtractionUsage.AsNoTracking().Where(u => u.UsageDateUtc == day.Date).Select(u => u.SentCount).SingleAsync());
        Assert.Equal(0, await NewsAiExtractionUsageCounter.CommittedAsync(context, day, CancellationToken.None));
    }

    [SkippableFact]
    public async Task The_checks_refuse_an_unknown_outcome_and_a_negative_count()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateMigratedDatabaseAsync(Database);
        await using var context = NewContext();

        await Assert.ThrowsAnyAsync<Exception>(() => context.Database.ExecuteSqlRawAsync(
            "INSERT INTO `NewsAiExtractionUsage` (`UsageDateUtc`, `SentCount`) VALUES ('2001-01-01', -1)"));
        await Assert.ThrowsAnyAsync<Exception>(() => context.Database.ExecuteSqlRawAsync(
            "INSERT INTO `NewsAiExtractionTransfers` (`NewsAiExtractionTransferId`, `TransferStartedAtUtc`, `Outcome`, `InputChars`, "
            + "`InputCapped`, `Retried`, `MaxTokensInForce`, `ConsentRecorded`) VALUES ({0}, UTC_TIMESTAMP(), 5, 1, 0, 0, 1, 1)",
            Guid.NewGuid()));
    }

    [SkippableFact]
    public async Task The_foreign_keys_carry_the_declared_on_delete_rules()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateMigratedDatabaseAsync(Database);
        await using var context = NewContext();

        var rules = await context.Database.SqlQuery<ForeignKeyRule>($"""
                SELECT CONCAT(k.TABLE_NAME, '.', k.COLUMN_NAME) AS ColumnName, r.DELETE_RULE AS DeleteRule
                FROM information_schema.KEY_COLUMN_USAGE k
                JOIN information_schema.REFERENTIAL_CONSTRAINTS r
                  ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME
                WHERE k.CONSTRAINT_SCHEMA = DATABASE() AND k.TABLE_NAME IN ('NewsAiExtractionTransfers', 'NewsArticleExtractions')
                """)
            .ToDictionaryAsync(row => row.ColumnName, row => row.DeleteRule);

        // The consent record outlives the article and the requester (S#6); the copy outlives a lost transfer row.
        Assert.Equal("SET NULL", rules["NewsAiExtractionTransfers.NewsArticleId"]);
        Assert.Equal("SET NULL", rules["NewsAiExtractionTransfers.RequestedByUserId"]);
        Assert.Equal("SET NULL", rules["NewsArticleExtractions.CopyTransferId"]);
    }

    private OdysseyContext NewContext() => new(new DbContextOptionsBuilder<OdysseyContext>()
        .UseMySql(fixture.ConnectionStringFor(Database), ServerVersion.AutoDetect(fixture.OdysseyConnectionString),
            mysql => mysql.EnableRetryOnFailure(5))
        .Options);

    private sealed record ForeignKeyRule(string ColumnName, string DeleteRule);
}
