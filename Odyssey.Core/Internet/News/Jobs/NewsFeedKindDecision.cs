using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Internet;

namespace Odyssey.Core.Internet.News.Jobs;

/// <summary>
/// The worker's one write to the API-owned <c>NewsFeeds</c> table (issue #610 §3): a conditional update of the type, its
/// source and the settings version, only while the feed is still <see cref="NewsFeedKindSource.Pending"/> and not pending
/// deletion. Rotating <see cref="NewsFeed.SettingsVersion"/> makes an edit built from an earlier read answer
/// <c>409 news-feed-changed</c>. The relational path is one statement, so it can never overwrite a concurrent API write;
/// EF InMemory (the fast tiers) runs the same predicate as a tracked change the caller's save writes.
/// </summary>
public static class NewsFeedKindDecision
{
    /// <summary>Whether this call decided the type (<c>false</c>: a user decided first, or the feed is being deleted).</summary>
    public static async Task<bool> DecideAsync(OdysseyContext context, Guid feedId, NewsFeedKind kind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var version = Guid.NewGuid();
        if (context.Database.IsRelational())
        {
            var rows = await context.NewsFeeds
                .Where(f => f.NewsFeedId == feedId && f.KindSource == NewsFeedKindSource.Pending && f.DeletionRequestedAtUtc == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(f => f.Kind, kind)
                    .SetProperty(f => f.KindSource, NewsFeedKindSource.Detected)
                    .SetProperty(f => f.SettingsVersion, version), cancellationToken);
            return rows == 1;
        }

        var feed = await context.NewsFeeds.FirstOrDefaultAsync(
            f => f.NewsFeedId == feedId && f.KindSource == NewsFeedKindSource.Pending && f.DeletionRequestedAtUtc == null, cancellationToken);
        if (feed is null)
        {
            return false;
        }

        feed.Kind = kind;
        feed.KindSource = NewsFeedKindSource.Detected;
        feed.SettingsVersion = version;
        return true;
    }
}
