using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Internet.News.Reading;
using Odyssey.Dtos;
using Odyssey.Dtos.Internet;

namespace Odyssey.Core.Internet.News.Extraction;

/// <summary>
/// The API side of full-article extraction (issue #605 §3 steps 2–3): validates a request and upserts the method's row
/// to <c>Queued</c>. The worker does the rest. The URL fetched is always the article's stored link; nothing in a request
/// names a URL, a feed or another article.
/// </summary>
public sealed class NewsArticleExtractionService(OdysseyContext context, TimeProvider time)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Queues a standard extraction. <c>null</c> for an unknown or pending-deletion article. An already queued or running
    /// row is returned unchanged (idempotent); a concurrent insert that hits the unique index returns the winner's row.
    /// </summary>
    public Task<NewsArticleExtractionSummary?> RequestStandardAsync(
        Guid articleId, NewsExtractionTrigger trigger, string userId, CancellationToken cancellationToken) =>
        RequestAsync(articleId, NewsExtractionMethod.Standard, trigger, userId, configure: null, cancellationToken);

    /// <summary>
    /// The shared request path; <paramref name="configure"/> stamps a method's own request columns (AI provenance), and
    /// <paramref name="validate"/> runs a method's own gates once the article, its link and its feed's mode have passed and no
    /// row of the method is already waiting
    /// (AI: the switch, the credential, the disclosure, the day cap — §3 step 3).
    /// </summary>
    internal async Task<NewsArticleExtractionSummary?> RequestAsync(
        Guid articleId,
        NewsExtractionMethod method,
        NewsExtractionTrigger trigger,
        string userId,
        Action<NewsArticleExtraction>? configure,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task>? validate = null)
    {
        if (trigger is not (NewsExtractionTrigger.User or NewsExtractionTrigger.Auto))
        {
            throw NewsErrors.ExtractionTriggerUnknown();
        }

        var pair = await NewsQueryGuard.RunAsync(() => (
                from article in context.NewsArticles.AsNoTracking()
                join feed in context.NewsFeeds.AsNoTracking() on article.NewsFeedId equals feed.NewsFeedId
                where article.NewsArticleId == articleId && feed.DeletionRequestedAtUtc == null
                select new { article, feed })
            .News().FirstOrDefaultAsync(cancellationToken));
        if (pair is null)
        {
            return null;
        }

        var (article, feed) = (pair.article, pair.feed);
        if (NewsExtractionRules.FetchableLink(article.Link) is not { } link)
        {
            throw NewsErrors.ExtractionNoLink(articleId);
        }

        if (feed.ExtractionMode == NewsExtractionMode.Off)
        {
            throw NewsErrors.ExtractionOff(articleId);
        }

        var row = await context.NewsArticleExtractions
            .FirstOrDefaultAsync(e => e.NewsArticleId == articleId && e.Method == method, cancellationToken);
        if (trigger == NewsExtractionTrigger.Auto && (method != NewsExtractionMethod.Standard || !NewsExtractionRules.AutoEligible(feed, article, row)))
        {
            throw NewsErrors.ExtractionAutoNotEligible(articleId);
        }

        if (row is { Status: NewsExtractionStatus.Queued or NewsExtractionStatus.Running })
        {
            return NewsExtractionRules.Summary<NewsArticleExtractionSummary>(row, article);
        }

        // A method's own gates run only for a request that would enqueue: a repeat while the row is waiting returns it,
        // and the worker re-checks every gate before anything is sent.
        if (validate is not null)
        {
            await validate(cancellationToken);
        }

        var waiting = await context.NewsArticleExtractions.AsNoTracking()
            .CountAsync(e => e.RequestedByUserId == userId && e.Status == NewsExtractionStatus.Queued, cancellationToken);
        if (waiting >= NewsLimits.MaxQueuedExtractionsPerUser)
        {
            throw NewsErrors.ExtractionQueueFull(NewsLimits.MaxQueuedExtractionsPerUser);
        }

        var isNew = row is null;
        row ??= new NewsArticleExtraction { NewsArticleExtractionId = Guid.NewGuid(), NewsArticleId = articleId, Method = method };
        Queue(row, trigger, userId, link, configure);
        if (isNew)
        {
            context.NewsArticleExtractions.Add(row);
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The worker changed the row meanwhile; the next request sees its new state.
            throw NewsErrors.Busy();
        }
        catch (DbUpdateException) when (isNew)
        {
            // A concurrent request created the row first (the unique (article, method) index): return that one.
            context.Entry(row).State = EntityState.Detached;
            var winner = await context.NewsArticleExtractions.AsNoTracking()
                .FirstOrDefaultAsync(e => e.NewsArticleId == articleId && e.Method == method, cancellationToken);
            if (winner is null)
            {
                throw;
            }

            return NewsExtractionRules.Summary<NewsArticleExtractionSummary>(winner, article);
        }

        return NewsExtractionRules.Summary<NewsArticleExtractionSummary>(row, article);
    }

    /// <summary>
    /// Queues a standard extraction of every article of one feed that has a fetchable link and no request of that method
    /// yet. <c>null</c> for an unknown feed, a podcast or one pending deletion.
    /// </summary>
    public Task<NewsFeedExtractionResult?> RequestStandardForFeedAsync(Guid feedId, string userId, CancellationToken cancellationToken) =>
        RequestForFeedAsync(feedId, NewsExtractionMethod.Standard, userId, configure: null, cancellationToken);

    /// <summary>
    /// The whole-feed request (a feed's ⋯ Extract full articles). Only an article the per-article request would also
    /// accept is queued, as a <c>User</c> request: the feed's mode is not <c>Off</c>, the link is fetchable, and no row of
    /// the method exists — a queued, running or finished request is left alone, so a repeat never re-runs a copy and a
    /// failure stays for its own Try again. Newest first, up to the caller's free queue places
    /// (<see cref="NewsLimits.MaxQueuedExtractionsPerUser"/>) and, through <paramref name="validate"/>, a method's own
    /// budget (AI: today's remaining extractions, after the same gates as one article). Nothing is queued when the queue is
    /// already full (<c>429 news-extraction-queue-full</c>). The rows are inserted in one save; an insert that loses to a
    /// concurrent request for the same article answers <c>news-busy</c>, and a retry queues the rest.
    /// </summary>
    internal async Task<NewsFeedExtractionResult?> RequestForFeedAsync(
        Guid feedId,
        NewsExtractionMethod method,
        string userId,
        Action<NewsArticleExtraction>? configure,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<int>>? validate = null)
    {
        var feed = await NewsQueryGuard.RunAsync(() => context.NewsFeeds.AsNoTracking()
            .Where(f => f.NewsFeedId == feedId && f.DeletionRequestedAtUtc == null)
            .Select(f => new { f.Kind, f.ExtractionMode })
            .News().FirstOrDefaultAsync(cancellationToken));
        if (feed is null || feed.Kind == NewsFeedKind.Podcast)
        {
            return null;
        }

        if (feed.ExtractionMode == NewsExtractionMode.Off)
        {
            throw NewsErrors.ExtractionOffForFeed(feedId);
        }

        var candidates = await NewsQueryGuard.RunAsync(() => context.NewsArticles.AsNoTracking()
            // The scheme test is the cheap half of FetchableLink, pushed into the query so a feed whose newest links are not
            // web URLs cannot hide its older eligible articles from the scan; the full check runs in memory below.
            .Where(a => a.NewsFeedId == feedId && a.Link != null
                && (a.Link.StartsWith("https://") || a.Link.StartsWith("http://"))
                && !context.NewsArticleExtractions.Any(e => e.NewsArticleId == a.NewsArticleId && e.Method == method))
            .OrderByDescending(a => a.SortAtUtc).ThenByDescending(a => a.NewsArticleId)
            .Take(NewsLimits.MaxFeedExtractionScan)
            .Select(a => new { a.NewsArticleId, a.Link })
            .News().ToListAsync(cancellationToken));
        var eligible = candidates
            .Select(c => (Id: c.NewsArticleId, Link: NewsExtractionRules.FetchableLink(c.Link)))
            .Where(c => c.Link is not null)
            .ToList();
        if (eligible.Count == 0)
        {
            return new NewsFeedExtractionResult();
        }

        // A method's own gates first, as for one article: a switched-off or stale AI request is refused for that, not
        // for a full queue.
        var budget = validate is null ? int.MaxValue : await validate(cancellationToken);
        var waiting = await context.NewsArticleExtractions.AsNoTracking()
            .CountAsync(e => e.RequestedByUserId == userId && e.Status == NewsExtractionStatus.Queued, cancellationToken);
        var places = NewsLimits.MaxQueuedExtractionsPerUser - waiting;
        if (places <= 0)
        {
            throw NewsErrors.ExtractionQueueFull(NewsLimits.MaxQueuedExtractionsPerUser);
        }

        places = Math.Min(places, budget);

        var chosen = eligible.Take(places).ToList();
        foreach (var (id, link) in chosen)
        {
            var row = new NewsArticleExtraction { NewsArticleExtractionId = Guid.NewGuid(), NewsArticleId = id, Method = method };
            Queue(row, NewsExtractionTrigger.User, userId, link!, configure);
            context.NewsArticleExtractions.Add(row);
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A concurrent request that created a row for one of these articles first (the unique (article, method)
            // index) is news-busy, and a retry queues the rest. Anything else is a real fault and is not disguised.
            context.ChangeTracker.Clear();
            var ids = chosen.Select(c => c.Id).ToList();
            if (await context.NewsArticleExtractions.AsNoTracking()
                .AnyAsync(e => ids.Contains(e.NewsArticleId) && e.Method == method, cancellationToken))
            {
                throw NewsErrors.Busy();
            }

            throw;
        }

        return new NewsFeedExtractionResult { QueuedCount = chosen.Count, RemainingCount = eligible.Count - chosen.Count };
    }

    /// <summary>Puts a row into <c>Queued</c> for a new request: every field of the previous run is cleared.</summary>
    private void Queue(
        NewsArticleExtraction row, NewsExtractionTrigger trigger, string userId, Uri link, Action<NewsArticleExtraction>? configure)
    {
        row.Status = NewsExtractionStatus.Queued;
        row.Trigger = trigger;
        row.FailureCode = null;
        row.RequestedAtUtc = Now;
        row.RequestedByUserId = userId;
        row.ClaimedAtUtc = null;
        row.CompletedAtUtc = null;
        row.Attempts = 0;
        row.LeaseOwner = null;
        row.LeaseExpiresAtUtc = null;
        row.TransferStartedAtUtc = null;
        row.RequestDisclosureVersion = null;
        row.RequestBaseUrlOrigin = null;
        row.LinkHostKeyHash = NewsExtractionRules.HostKeyOf(link);
        row.Generation = Guid.NewGuid();
        configure?.Invoke(row);
    }
}
