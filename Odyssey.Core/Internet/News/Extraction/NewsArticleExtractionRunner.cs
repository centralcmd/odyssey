using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Internet.News.Content;
using Odyssey.Core.Internet.News.Fetching;
using Odyssey.Core.Internet.News.Files;
using Odyssey.Core.Internet.News.Jobs;
using Odyssey.Core.Internet.News.Parsing;
using Odyssey.Dtos;
using Odyssey.Dtos.Internet;

namespace Odyssey.Core.Internet.News.Extraction;

/// <summary>How one claimed extraction ended, for the run log.</summary>
public enum NewsExtractionRunResult
{
    Succeeded,
    Failed,

    /// <summary><c>ShorterThanFeed</c> or <c>NoContent</c>: nothing worth storing.</summary>
    WithoutCopy,

    /// <summary>The link's host was busy; the row went back to Queued for a later tick.</summary>
    Deferred,

    /// <summary>The row was gone or no longer this worker's; nothing was done.</summary>
    Skipped,
}

/// <summary>
/// Runs one claimed extraction (issue #605 §3 steps 4–10): the re-checks, the page fetch through <see cref="NewsEgress"/>
/// with the <see cref="NewsEgressPurpose.Page"/> purpose and NO grant, the decode and sniff, the extractor, the result
/// rule, and the copy swap in one save. The object-store write happens before the save; a rolled-back save leaves an
/// unreferenced object the store's hourly sweep releases.
/// </summary>
public sealed class NewsArticleExtractionRunner(
    OdysseyContext context,
    IHttpClientFactory httpClients,
    NewsHostThrottleGate throttle,
    NewsArticleWriter writer,
    IObjectStore store,
    INewsSettingsLookup settingsLookup,
    INewsCounterWriter counters,
    TimeProvider time,
    ILogger<NewsArticleExtractionRunner> logger,
    NewsAiExtractionStep? ai = null)
{
    private static readonly UTF8Encoding Utf8 = new(false);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task<NewsExtractionRunResult> RunAsync(Guid extractionId, Guid owner, CancellationToken cancellationToken)
    {
        var row = await context.NewsArticleExtractions.FirstOrDefaultAsync(e => e.NewsArticleExtractionId == extractionId, cancellationToken);
        if (row is not { Status: NewsExtractionStatus.Running } || row.LeaseOwner != owner)
        {
            return NewsExtractionRunResult.Skipped;
        }

        var pair = await (from a in context.NewsArticles
                          join f in context.NewsFeeds on a.NewsFeedId equals f.NewsFeedId
                          where a.NewsArticleId == row.NewsArticleId
                          select new { article = a, feed = f }).FirstOrDefaultAsync(cancellationToken);
        if (pair is null || pair.feed.DeletionRequestedAtUtc is not null)
        {
            return await EndAsync(row, NewsExtractionStatus.Failed, NewsExtractionFailureCodes.Interrupted, cancellationToken);
        }

        var (article, feed) = (pair.article, pair.feed);
        if (feed.ExtractionMode == NewsExtractionMode.Off || NewsExtractionRules.FetchableLink(article.Link) is not { } link)
        {
            return await EndAsync(row, NewsExtractionStatus.Failed, NewsExtractionFailureCodes.Off, cancellationToken);
        }

        // AI (issue #605 Phase 2, S#4): a host without the AI graph, a requester gone, disabled or without
        // news.extract-ai — fail closed before the page is even fetched.
        if (row.Method == NewsExtractionMethod.Ai && (ai is null || !await ai.RequesterHoldsAsync(row, cancellationToken)))
        {
            return await EndAsync(row, NewsExtractionStatus.Failed, NewsExtractionFailureCodes.AiUnavailable, cancellationToken);
        }

        var host = NewsUrlKey.CanonicalHost(link)!;
        if (await throttle.TryTakeAsync(host, cancellationToken) is not null)
        {
            return await DeferAsync(row, cancellationToken);
        }

        var settings = await settingsLookup.GetAsync(cancellationToken);
        var http = await NewsHttpFetch.GetAsync(
            httpClients.CreateClient(NewsEgress.HttpClientName),
            link,
            new NewsEgressContext(host, NewsEgressPurpose.Page, [], ChainOnFeedHost: false),
            etag: null,
            lastModified: null,
            settings.ExtractionMaxPageBytes,
            async (hop, ct) => await throttle.TryTakeAsync(hop, ct) is null,
            takeFirstHost: false,
            NewsExtractionTiming.PageFetchBudget,
            cancellationToken,
            acceptMediaType: IsHtml);
        switch (http.Outcome)
        {
            case NewsHttpOutcome.Throttled:
                return await DeferAsync(row, cancellationToken);
            case NewsHttpOutcome.Failed:
                return await EndAsync(row, NewsExtractionStatus.Failed, NewsExtractionRules.FailureCodeOf(http), cancellationToken);
            case NewsHttpOutcome.NotModified:
                return await EndAsync(row, NewsExtractionStatus.Failed, NewsExtractionFailureCodes.HttpStatus, cancellationToken);
        }

        var html = NewsFeedDecoder.Decode(http.Body, http.Charset ?? MetaCharset(http.Body));
        if (!LooksLikeHtml(html))
        {
            return await EndAsync(row, NewsExtractionStatus.Failed, NewsExtractionFailureCodes.NotHtml, cancellationToken);
        }

        var finalUrl = http.FinalUrl ?? link;
        if (row.Method == NewsExtractionMethod.Ai)
        {
            return await RunAiAsync(row, article, html, finalUrl, host, settings, cancellationToken);
        }

        var page = NewsArticleExtractor.Extract(html, finalUrl);
        switch (page.Refusal)
        {
            case NewsPageRefusal.TooLarge:
                return await EndAsync(row, NewsExtractionStatus.Failed, NewsExtractionFailureCodes.TooLarge, cancellationToken);
            case NewsPageRefusal.TooComplex:
                return await EndAsync(row, NewsExtractionStatus.Failed, NewsExtractionFailureCodes.TooComplex, cancellationToken);
        }

        var length = NewsText.CodePointLength(page.Text);
        if (length < NewsLimits.MinExtractedTextChars)
        {
            return await EndAsync(row, NewsExtractionStatus.NoContent, null, cancellationToken);
        }

        if (length <= article.BodyLength)
        {
            return await EndAsync(row, NewsExtractionStatus.ShorterThanFeed, null, cancellationToken);
        }

        var images = feed.DownloadImages
            ? page.Images.Take(settings.ImageMaxPerArticle).ToList()
            : [];
        return await StoreAsync(row, article, NewsUrlKey.CanonicalHost(finalUrl) ?? host, page.Text, page.Language, images, settings, cancellationToken);
    }

    /// <summary>
    /// The AI path (issue #605 §3 step 7, §13): the whole page's text, the step's checks, stamp and send, then the same
    /// result rule and copy swap as Standard, without images. Writes after the send ignore the host's cancellation: the
    /// page has left the deployment, so its outcome is recorded.
    /// </summary>
    private async Task<NewsExtractionRunResult> RunAiAsync(
        NewsArticleExtraction row, NewsArticle article, string html, Uri finalUrl, string host, NewsSettings settings, CancellationToken cancellationToken)
    {
        var page = NewsArticleExtractor.ExtractPageText(html, finalUrl);
        switch (page.Refusal)
        {
            case NewsPageRefusal.TooLarge:
                return await EndAsync(row, NewsExtractionStatus.Failed, NewsExtractionFailureCodes.TooLarge, cancellationToken);
            case NewsPageRefusal.TooComplex:
                return await EndAsync(row, NewsExtractionStatus.Failed, NewsExtractionFailureCodes.TooComplex, cancellationToken);
        }

        // A page without enough text to hold an article is not worth a send, nor a day's count.
        if (NewsText.CodePointLength(page.Text) < NewsLimits.MinExtractedTextChars)
        {
            return await EndAsync(row, NewsExtractionStatus.NoContent, null, cancellationToken);
        }

        var step = await ai!.SendAsync(row, article, page.Title, page.Text, cancellationToken);
        if (step.Lost)
        {
            return NewsExtractionRunResult.Skipped;
        }

        if (step.FailureCode is { } code)
        {
            return await EndAsync(row, NewsExtractionStatus.Failed, code, CancellationToken.None);
        }

        var text = step.Text ?? string.Empty;
        var length = NewsText.CodePointLength(text);
        if (length < NewsLimits.MinExtractedTextChars)
        {
            return await EndAsync(row, NewsExtractionStatus.NoContent, null, CancellationToken.None);
        }

        if (length <= article.BodyLength)
        {
            return await EndAsync(row, NewsExtractionStatus.ShorterThanFeed, null, CancellationToken.None);
        }

        return await StoreAsync(
            row, article, NewsUrlKey.CanonicalHost(finalUrl) ?? host, text, page.Language, [], settings, CancellationToken.None,
            step.Transfer?.NewsAiExtractionTransferId);
    }

    /// <summary>Writes the text, swaps the copy in one save and adjusts the storage totals (§3 step 9).</summary>
    /// <param name="transferId">AI only: the transfer whose answer this copy is (S#6).</param>
    internal async Task<NewsExtractionRunResult> StoreAsync(
        NewsArticleExtraction row,
        NewsArticle article,
        string fetchedHost,
        string text,
        string? language,
        IReadOnlyList<NewsPageImage> images,
        NewsSettings settings,
        CancellationToken cancellationToken,
        Guid? transferId = null)
    {
        var totals = await context.NewsStorageTotals.AsNoTracking()
            .Where(t => t.Id == NewsStorageTotal.SingletonId).Select(t => t.TextAndSourceBytes).FirstOrDefaultAsync(cancellationToken);
        if (NewsTextQuota.IsReached(totals, settings.TextQuotaBytes))
        {
            return await EndAsync(row, NewsExtractionStatus.Failed, NewsExtractionFailureCodes.QuotaReached, cancellationToken);
        }

        var now = Now;
        StoredObject stored;
        try
        {
            stored = await writer.PutAsync(
                new NewsArticleLayout(article.NewsFeedId, article.Bucket, article.NewsArticleId), "text/plain", Utf8.GetBytes(text), cancellationToken);
        }
        catch (Exception ex) when (ex is NewsHeadroomException or FileStorageUnavailableException)
        {
            return await EndAsync(row, NewsExtractionStatus.Failed, NewsExtractionFailureCodes.QuotaReached, cancellationToken);
        }

        // The previous copy: its text and (Standard) its images and their files (R2). Staged for graced release.
        var oldFiles = await context.NewsArticleFiles
            .Where(f => f.NewsArticleExtractionId == row.NewsArticleExtractionId && f.Kind == NewsArticleFileKind.ExtractedText)
            .ToListAsync(cancellationToken);
        var oldImages = await context.NewsArticleImages
            .Where(i => i.NewsArticleExtractionId == row.NewsArticleExtractionId).ToListAsync(cancellationToken);
        var oldImageFileIds = oldImages.Where(i => i.NewsArticleFileId != null).Select(i => i.NewsArticleFileId!.Value).ToList();
        var oldImageFiles = oldImageFileIds.Count == 0
            ? []
            : await context.NewsArticleFiles.Where(f => oldImageFileIds.Contains(f.NewsArticleFileId)).ToListAsync(cancellationToken);
        context.NewsArticleImages.RemoveRange(oldImages);
        var releasedText = await NewsIngestor.ReleaseAsync(context, store, oldFiles, cancellationToken);
        var releasedImages = await NewsIngestor.ReleaseAsync(context, store, oldImageFiles, cancellationToken);

        context.NewsArticleFiles.Add(new NewsArticleFile
        {
            NewsArticleFileId = Guid.NewGuid(),
            NewsArticleId = article.NewsArticleId,
            NewsArticleExtractionId = row.NewsArticleExtractionId,
            Kind = NewsArticleFileKind.ExtractedText,
            StoredObjectId = stored.Id,
            ContentType = "text/plain",
            SizeBytes = stored.SizeBytes,
            Sha256 = Convert.FromHexString(stored.Sha256Hash!),
            CreatedAtUtc = now,
        });
        for (var k = 0; k < images.Count; k++)
        {
            var image = images[k];
            context.NewsArticleImages.Add(new NewsArticleImage
            {
                NewsArticleImageId = Guid.NewGuid(),
                NewsArticleId = article.NewsArticleId,
                NewsArticleExtractionId = row.NewsArticleExtractionId,
                Position = null,
                DisplayOrder = k,
                Origin = NewsArticleImageOrigin.ExtractedPage,
                SourceUrl = image.SourceUrl,
                AltText = image.AltText,
                Width = image.Width,
                Height = image.Height,
                State = NewsArticleImageState.Pending,
            });
        }

        row.CopyExtractedAtUtc = now;
        row.CopyTextLength = NewsText.CodePointLength(text);
        row.CopyFetchedHost = NewsText.Clamp(fetchedHost, NewsLimits.MaxHostLength);
        row.CopyLanguage = language;
        row.CopySourceContentHash = article.ContentHash;
        row.CopySourceLinkKeyHash = article.LinkKeyHash;
        row.CopyTransferId = transferId;
        NewsExtractionTerminal.End(row, NewsExtractionStatus.Succeeded, null, now);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            logger.LogWarning("News extraction {ExtractionId} changed while its copy was being stored; the new text is left for the sweep.", row.NewsArticleExtractionId);
            return NewsExtractionRunResult.Skipped;
        }

        await counters.AddToStorageAsync(context, -releasedImages, stored.SizeBytes - releasedText, cancellationToken);
        return NewsExtractionRunResult.Succeeded;
    }

    private async Task<NewsExtractionRunResult> EndAsync(
        NewsArticleExtraction row, NewsExtractionStatus status, string? code, CancellationToken cancellationToken)
    {
        NewsExtractionTerminal.End(row, status, code, Now);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return NewsExtractionRunResult.Skipped;
        }

        return status switch
        {
            NewsExtractionStatus.Failed => NewsExtractionRunResult.Failed,
            NewsExtractionStatus.Succeeded => NewsExtractionRunResult.Succeeded,
            _ => NewsExtractionRunResult.WithoutCopy,
        };
    }

    /// <summary>A busy host: back to Queued without spending an attempt, for a later tick.</summary>
    private async Task<NewsExtractionRunResult> DeferAsync(NewsArticleExtraction row, CancellationToken cancellationToken)
    {
        row.Status = NewsExtractionStatus.Queued;
        row.LeaseOwner = null;
        row.LeaseExpiresAtUtc = null;
        row.Attempts = (byte)Math.Max(0, row.Attempts - 1);
        row.Generation = Guid.NewGuid();
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return NewsExtractionRunResult.Skipped;
        }

        return NewsExtractionRunResult.Deferred;
    }

    private static bool IsHtml(string? mediaType) =>
        string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);

    /// <summary>The decoded body's first non-whitespace character is <c>&lt;</c> (after any byte-order mark).</summary>
    internal static bool LooksLikeHtml(string text)
    {
        foreach (var c in text)
        {
            if (!char.IsWhiteSpace(c) && c != '﻿')
            {
                return c == '<';
            }
        }

        return false;
    }

    /// <summary>A <c>&lt;meta charset&gt;</c> in the first kilobyte, read as ASCII; the response header wins over it.</summary>
    internal static string? MetaCharset(byte[] body)
    {
        var head = Encoding.ASCII.GetString(body, 0, Math.Min(body.Length, 1024));
        var at = head.IndexOf("charset", StringComparison.OrdinalIgnoreCase);
        if (at < 0)
        {
            return null;
        }

        var start = at + "charset".Length;
        while (start < head.Length && head[start] is ' ' or '=' or '"' or '\'')
        {
            start++;
        }

        var end = start;
        while (end < head.Length && (char.IsAsciiLetterOrDigit(head[end]) || head[end] is '-' or '_'))
        {
            end++;
        }

        return end > start ? head[start..end] : null;
    }
}
