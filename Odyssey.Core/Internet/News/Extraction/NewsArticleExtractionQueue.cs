using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Core.Ai;
using Odyssey.Dtos.Internet;

namespace Odyssey.Core.Internet.News.Extraction;

/// <summary>
/// The extraction queue's row-level coordination (issue #605 §3 step 4, *Lease expiry*): the claim and the stale sweep.
/// Every status write rotates <see cref="NewsArticleExtraction.Generation"/>, so replicas coordinate through the rows.
/// The claim skips a row whose link host is busy in <c>NewsHostThrottle</c>, so one slow host never blocks the rest.
/// </summary>
public sealed class NewsArticleExtractionQueue(
    OdysseyContext context,
    AiTransportOptions transport,
    TimeProvider time,
    ILogger<NewsArticleExtractionQueue> logger)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>Claims the oldest claimable Queued row for <paramref name="owner"/>; <c>null</c> when none could be claimed.</summary>
    public async Task<Guid?> ClaimNextAsync(Guid owner, CancellationToken cancellationToken)
    {
        var now = Now;
        var candidates = await context.NewsArticleExtractions.AsNoTracking()
            .Where(e => e.Status == NewsExtractionStatus.Queued
                && !context.NewsHostThrottle.Any(t => t.HostKeyHash == e.LinkHostKeyHash && t.NextAllowedAtUtc > now))
            .OrderBy(e => e.RequestedAtUtc)
            .ThenBy(e => e.NewsArticleExtractionId)
            .Select(e => e.NewsArticleExtractionId)
            .Take(NewsExtractionTiming.ClaimCandidates)
            .ToListAsync(cancellationToken);
        foreach (var id in candidates)
        {
            if (await TryClaimAsync(id, owner, cancellationToken))
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>Claims one Queued row; false when another replica claimed it first or it is no longer Queued.</summary>
    public async Task<bool> TryClaimAsync(Guid extractionId, Guid owner, CancellationToken cancellationToken)
    {
        var row = await context.NewsArticleExtractions.FirstOrDefaultAsync(e => e.NewsArticleExtractionId == extractionId, cancellationToken);
        if (row is not { Status: NewsExtractionStatus.Queued })
        {
            Detach(row);
            return false;
        }

        var now = Now;
        row.Status = NewsExtractionStatus.Running;
        row.ClaimedAtUtc = now;
        row.LeaseOwner = owner;
        row.LeaseExpiresAtUtc = now + NewsExtractionTiming.Lease(row.Method, transport.TimeoutSeconds);
        row.Attempts++;
        row.Generation = Guid.NewGuid();
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        finally
        {
            Detach(row);
        }
    }

    /// <summary>
    /// The stale sweep (A#4, A5#6): a Running row past its lease is reclaimed once (Standard, or AI before anything was
    /// sent) and fails <c>interrupted</c> at the second expiry — an AI row that already started its transfer fails at once,
    /// never sent twice; a Queued row nobody claimed within <see cref="NewsExtractionTiming.UnclaimedTimeout"/> fails
    /// <c>not-started</c>. Returns how many rows it ended.
    /// </summary>
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var now = Now;
        var unclaimedCutoff = now - NewsExtractionTiming.UnclaimedTimeout;
        var stale = await context.NewsArticleExtractions.AsNoTracking()
            .Where(e => (e.Status == NewsExtractionStatus.Running && (e.LeaseExpiresAtUtc == null || e.LeaseExpiresAtUtc < now))
                || (e.Status == NewsExtractionStatus.Queued && e.RequestedAtUtc < unclaimedCutoff))
            .Select(e => e.NewsArticleExtractionId)
            .Take(100)
            .ToListAsync(cancellationToken);
        var ended = 0;
        foreach (var id in stale)
        {
            if (await SweepOneAsync(id, now, unclaimedCutoff))
            {
                ended++;
            }
        }

        return ended;
    }

    private async Task<bool> SweepOneAsync(Guid id, DateTime now, DateTime unclaimedCutoff)
    {
        var row = await context.NewsArticleExtractions.FirstOrDefaultAsync(e => e.NewsArticleExtractionId == id, CancellationToken.None);
        if (row is null)
        {
            return false;
        }

        var ended = false;
        if (row.Status == NewsExtractionStatus.Running && (row.LeaseExpiresAtUtc is null || row.LeaseExpiresAtUtc < now))
        {
            if (row.Attempts < NewsExtractionTiming.MaxAttempts && !NewsExtractionTerminal.TransferStarted(row))
            {
                row.Status = NewsExtractionStatus.Queued;
                row.LeaseOwner = null;
                row.LeaseExpiresAtUtc = null;
                row.Generation = Guid.NewGuid();
            }
            else
            {
                NewsExtractionTerminal.Fail(row, NewsExtractionFailureCodes.Interrupted, now);
                ended = true;
                if (NewsExtractionTerminal.TransferStarted(row))
                {
                    // The send's transfer row (§4.5): stamped with the same instant, still open. The job never re-sends.
                    var started = row.TransferStartedAtUtc;
                    foreach (var transfer in await context.NewsAiExtractionTransfers
                                 .Where(t => t.NewsArticleId == row.NewsArticleId && t.TransferStartedAtUtc == started && t.Outcome == null)
                                 .ToListAsync(CancellationToken.None))
                    {
                        transfer.Outcome = NewsAiTransferOutcome.Interrupted;
                        transfer.CompletedAtUtc = now;
                    }
                }
            }
        }
        else if (row.Status == NewsExtractionStatus.Queued && row.RequestedAtUtc < unclaimedCutoff)
        {
            NewsExtractionTerminal.Fail(row, NewsExtractionFailureCodes.NotStarted, now);
            ended = true;
        }
        else
        {
            Detach(row);
            return false;
        }

        try
        {
            await context.SaveChangesAsync(CancellationToken.None);
            if (ended)
            {
                logger.LogWarning("News extraction {ExtractionId} was ended by the stale sweep ({Code}).", row.NewsArticleExtractionId, row.FailureCode);
            }

            return ended;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        finally
        {
            Detach(row);
            foreach (var entry in context.ChangeTracker.Entries<NewsAiExtractionTransfer>().ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    private void Detach(NewsArticleExtraction? row)
    {
        if (row is not null)
        {
            context.Entry(row).State = EntityState.Detached;
        }
    }
}

/// <summary>The terminal writes (§9), in one place: the request columns only, never the stored copy.</summary>
public static class NewsExtractionTerminal
{
    public static void Fail(NewsArticleExtraction row, string code, DateTime now) =>
        End(row, NewsExtractionStatus.Failed, code, now);

    public static void End(NewsArticleExtraction row, NewsExtractionStatus status, string? code, DateTime now)
    {
        row.Status = status;
        row.FailureCode = code;
        row.CompletedAtUtc = now;
        row.LeaseOwner = null;
        row.LeaseExpiresAtUtc = null;
        row.Generation = Guid.NewGuid();
    }

    /// <summary>Whether anything was sent to an AI processor for the latest request. Always false for Standard.</summary>
    public static bool TransferStarted(NewsArticleExtraction row) => row.TransferStartedAtUtc is not null;
}
