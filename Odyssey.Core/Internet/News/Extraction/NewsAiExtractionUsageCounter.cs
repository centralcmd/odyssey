using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Internet;

namespace Odyssey.Core.Internet.News.Extraction;

/// <summary>
/// The household's AI extraction day counter (issue #605 §4.4). On MariaDB the increment is two statements — an
/// <c>INSERT IGNORE</c> of the day's row and a conditional <c>UPDATE … WHERE SentCount &lt; cap</c> — so two workers at
/// cap − 1 cannot both send: zero affected rows means the cap is reached. The caller runs it inside its pre-send
/// transaction. The EF InMemory tiers use a tracked fallback saved with the caller's own save (no atomicity there; the
/// race is covered in <c>Odyssey.IntegrationTests</c>).
/// </summary>
public static class NewsAiExtractionUsageCounter
{
    /// <summary>How long a day's row is kept before the news maintenance prunes it.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    /// <summary>Takes one of today's sends; false when the cap is already reached.</summary>
    public static async Task<bool> TryTakeAsync(OdysseyContext context, DateTime day, int cap, CancellationToken cancellationToken)
    {
        var date = day.Date;
        if (context.Database.IsRelational())
        {
            await context.Database.ExecuteSqlRawAsync(
                "INSERT IGNORE INTO `NewsAiExtractionUsage` (`UsageDateUtc`, `SentCount`) VALUES ({0}, 0)", [date], cancellationToken);
            var taken = await context.Database.ExecuteSqlRawAsync(
                "UPDATE `NewsAiExtractionUsage` SET `SentCount` = `SentCount` + 1 WHERE `UsageDateUtc` = {0} AND `SentCount` < {1}",
                [date, cap], cancellationToken);
            return taken == 1;
        }

        var row = await context.NewsAiExtractionUsage.FirstOrDefaultAsync(u => u.UsageDateUtc == date, cancellationToken);
        if (row is null)
        {
            row = new NewsAiExtractionUsage { UsageDateUtc = date, SentCount = 0 };
            context.NewsAiExtractionUsage.Add(row);
        }

        if (row.SentCount >= cap)
        {
            return false;
        }

        row.SentCount++;
        return true;
    }

    /// <summary>
    /// Gives back a send that never left the deployment (S5#7). On MariaDB it is applied at once; on InMemory it is saved
    /// with the caller's next save.
    /// </summary>
    public static async Task RefundAsync(OdysseyContext context, DateTime day, CancellationToken cancellationToken)
    {
        var date = day.Date;
        if (context.Database.IsRelational())
        {
            await context.Database.ExecuteSqlRawAsync(
                "UPDATE `NewsAiExtractionUsage` SET `SentCount` = `SentCount` - 1 WHERE `UsageDateUtc` = {0} AND `SentCount` > 0",
                [date], cancellationToken);
            return;
        }

        var row = await context.NewsAiExtractionUsage.FirstOrDefaultAsync(u => u.UsageDateUtc == date, cancellationToken);
        if (row is { SentCount: > 0 })
        {
            row.SentCount--;
        }
    }

    /// <summary>
    /// What the day has used or will use: the day's sends plus the AI requests that may still send — Queued, or Running
    /// without a transfer yet (a started transfer is already in the count).
    /// </summary>
    public static async Task<int> CommittedAsync(OdysseyContext context, DateTime day, CancellationToken cancellationToken)
    {
        var date = day.Date;
        var sent = await context.NewsAiExtractionUsage.AsNoTracking()
            .Where(u => u.UsageDateUtc == date).Select(u => (int?)u.SentCount).FirstOrDefaultAsync(cancellationToken) ?? 0;
        var pending = await context.NewsArticleExtractions.AsNoTracking()
            .CountAsync(e => e.Method == NewsExtractionMethod.Ai
                && (e.Status == NewsExtractionStatus.Queued || (e.Status == NewsExtractionStatus.Running && e.TransferStartedAtUtc == null)),
                cancellationToken);
        return sent + pending;
    }

    /// <summary>Seconds until the next UTC midnight, when the cap resets: the <c>Retry-After</c> of a <c>429</c>.</summary>
    public static int SecondsToNextDay(DateTime now) =>
        Math.Max(1, (int)Math.Ceiling((now.Date.AddDays(1) - now).TotalSeconds));
}
