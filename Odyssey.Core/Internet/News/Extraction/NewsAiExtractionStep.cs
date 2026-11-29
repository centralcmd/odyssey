using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core.Ai;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;

namespace Odyssey.Core.Internet.News.Extraction;

/// <summary>What the AI step ended as; the runner makes the terminal write.</summary>
/// <param name="FailureCode">Set when the request failed, before or after a send.</param>
/// <param name="Text">The copy to store, when the processor answered with one.</param>
/// <param name="Transfer">The transfer row (tracked on the runner's context) once a send was stamped.</param>
/// <param name="Lost">The stamp lost to the stale sweep: nothing was sent and the row is no longer this run's.</param>
public sealed record NewsAiStepResult(string? FailureCode, string? Text, NewsAiExtractionTransfer? Transfer, bool Lost)
{
    public static NewsAiStepResult Fail(string code, NewsAiExtractionTransfer? transfer = null) => new(code, null, transfer, false);
}

/// <summary>
/// The AI half of one claimed extraction (issue #605 §3 steps 4 and 7). Every pre-send check runs from an uncached
/// settings read and a mismatch refuses, never substitutes: the requester, the snapshot, the destination, the disclosure,
/// the credential (read BEFORE the stamp, S5#7), then the switch, last. The day-counter increment, the append-only
/// transfer row and <see cref="NewsArticleExtraction.TransferStartedAtUtc"/> are written in ONE transaction, fenced by the
/// row's generation, before the call; a stamped row is never sent again. Shares the runner's scoped context.
/// </summary>
public sealed class NewsAiExtractionStep(
    OdysseyContext context,
    INewsAiExtractionProvider provider,
    IAiProcessorSettingsLookup processorSettings,
    INewsAiExtractionSettingsLookup settings,
    ISecretSettingsReader secrets,
    TimeProvider time,
    ILogger<NewsAiExtractionStep> logger)
{
    private static readonly string[] NeededClaims = [PermissionClaims.NewsExtractAi];

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// The requester still exists, is not administratively disabled and still holds <c>news.extract-ai</c> (S#4, A5#8).
    /// A transient lockout is not a revocation and does not refuse.
    /// </summary>
    public async Task<bool> RequesterHoldsAsync(NewsArticleExtraction row, CancellationToken cancellationToken)
    {
        var held = await RequesterClaims.HeldAsync(context, row.RequestedByUserId, NeededClaims, cancellationToken);
        return held.Contains(PermissionClaims.NewsExtractAi);
    }

    /// <summary>Checks, stamps, sends and validates one page; never stores anything itself.</summary>
    public async Task<NewsAiStepResult> SendAsync(
        NewsArticleExtraction row, NewsArticle article, string? title, string pageText, CancellationToken cancellationToken)
    {
        var snapshot = await processorSettings.GetUncachedAsync(cancellationToken);
        if (!NewsAiExtractionDisclosure.IsUsable(snapshot))
        {
            return NewsAiStepResult.Fail(NewsExtractionFailureCodes.AiDisclosureChanged);
        }

        // Destination before disclosure (A2 in #602): a moved endpoint is named as such.
        if (!string.Equals(row.RequestBaseUrlOrigin, AiDestination.Origin(snapshot.BaseUrl), StringComparison.OrdinalIgnoreCase))
        {
            return NewsAiStepResult.Fail(NewsExtractionFailureCodes.AiDestinationChanged);
        }

        if (!string.Equals(row.RequestDisclosureVersion, NewsAiExtractionDisclosure.Compute(snapshot), StringComparison.Ordinal))
        {
            return NewsAiStepResult.Fail(NewsExtractionFailureCodes.AiDisclosureChanged);
        }

        var credential = await secrets.GetAsync(SecretSettingKeys.FileAnalysisApiKey, cancellationToken);
        if (credential.State != SecretReadState.Found)
        {
            logger.LogWarning("News extraction {ExtractionId}: the AI provider credential is {State}; nothing was sent.",
                row.NewsArticleExtractionId, credential.State);
            return NewsAiStepResult.Fail(NewsExtractionFailureCodes.AiUnavailable);
        }

        // The switch, LAST, read live.
        if (!await settings.IsEnabledAsync(cancellationToken))
        {
            return NewsAiStepResult.Fail(NewsExtractionFailureCodes.AiUnavailable);
        }

        var input = NewsAiExtractionInput.Prepare(title, pageText, snapshot.MaxTokens);
        var cap = await settings.GetMaxPerDayAsync(cancellationToken);
        var now = Now;
        var transfer = new NewsAiExtractionTransfer
        {
            NewsAiExtractionTransferId = Guid.NewGuid(),
            NewsArticleId = article.NewsArticleId,
            RequestedByUserId = row.RequestedByUserId,
            TransferStartedAtUtc = now,
            InputChars = input.Chars,
            InputCapped = input.Capped,
            AnalyzerModel = Truncate(snapshot.Model, 256),
            PromptVersion = NewsAiExtractionDisclosure.PromptVersion,
            MaxTokensInForce = snapshot.MaxTokens,
            AnalyzerBaseUrlOrigin = Truncate(AiDestination.Origin(snapshot.BaseUrl), 256),
            ProcessorInForce = Truncate(snapshot.Processor, 128),
            ProcessorRegionInForce = Truncate(snapshot.ProcessorRegion, 128),
            LawfulBasis = Truncate(snapshot.LawfulBasis, 128),
            ConsentRecorded = true,
            ConsentMethod = NewsAiExtractionDisclosure.ConsentMethod,
            ConsentText = NewsAiExtractionDisclosure.ConsentText(snapshot),
            DisclosureVersionInForce = row.RequestDisclosureVersion,
        };

        switch (await StampAsync(row, transfer, now, cap, cancellationToken))
        {
            case StampResult.CapReached:
                return NewsAiStepResult.Fail(NewsExtractionFailureCodes.AiDailyCap);
            case StampResult.Lost:
                logger.LogInformation("News extraction {ExtractionId} was taken by the stale sweep before its transfer; nothing was sent.",
                    row.NewsArticleExtractionId);
                return new NewsAiStepResult(null, null, null, Lost: true);
        }

        logger.LogInformation("News extraction {ExtractionId} sends article {ArticleId} to {Model} ({Chars} characters, capped: {Capped}).",
            row.NewsArticleExtractionId, article.NewsArticleId, snapshot.Model, input.Chars, input.Capped);

        NewsAiPageResult result;
        try
        {
            result = await provider.ExtractAsync(
                new NewsAiPageRequest(input.Title, input.Text, snapshot.Model!, snapshot.BaseUrl!, snapshot.MaxTokens), cancellationToken);
        }
        catch (AiCredentialUnavailableException)
        {
            // The key went between the read and the send (a race): nothing left the deployment, so the day is refunded.
            await NewsAiExtractionUsageCounter.RefundAsync(context, now, CancellationToken.None);
            Complete(transfer, NewsAiTransferOutcome.NotSent);
            return NewsAiStepResult.Fail(NewsExtractionFailureCodes.AiUnavailable, transfer);
        }
        catch (NewsAiProviderException ex)
        {
            logger.LogWarning("News extraction {ExtractionId}: the AI provider call failed ({Failure}).",
                row.NewsArticleExtractionId, ex.InnerException?.GetType().Name);
            transfer.Retried = ex.Retried;
            Complete(transfer, NewsAiTransferOutcome.Failed);
            return NewsAiStepResult.Fail(NewsExtractionFailureCodes.AiProviderError, transfer);
        }

        transfer.Retried = result.Retried;
        switch (result.Outcome)
        {
            case NewsAiPageOutcome.Truncated:
                Complete(transfer, NewsAiTransferOutcome.Failed);
                return NewsAiStepResult.Fail(NewsExtractionFailureCodes.AiTruncated, transfer);
            case NewsAiPageOutcome.Refused:
                Complete(transfer, NewsAiTransferOutcome.Failed);
                return NewsAiStepResult.Fail(NewsExtractionFailureCodes.AiRefused, transfer);
            case NewsAiPageOutcome.Malformed:
                Complete(transfer, NewsAiTransferOutcome.Failed);
                return NewsAiStepResult.Fail(NewsExtractionFailureCodes.AiMalformed, transfer);
        }

        Complete(transfer, NewsAiTransferOutcome.Succeeded);
        return new NewsAiStepResult(null, result.Text ?? string.Empty, transfer, false);
    }

    private enum StampResult
    {
        Stamped,
        CapReached,
        Lost,
    }

    /// <summary>
    /// The pre-send transaction (§3 step 7): the day count, the transfer row and the row's stamp, or none of them. On
    /// MariaDB inside the context's execution strategy, because a retrying strategy refuses a transaction it did not open.
    /// </summary>
    private async Task<StampResult> StampAsync(
        NewsArticleExtraction row, NewsAiExtractionTransfer transfer, DateTime now, int cap, CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational())
        {
            if (!await NewsAiExtractionUsageCounter.TryTakeAsync(context, now, cap, cancellationToken))
            {
                DetachUsage();
                return StampResult.CapReached;
            }

            return await SaveStampAsync(row, transfer, now, cancellationToken) ? StampResult.Stamped : StampResult.Lost;
        }

        var strategy = context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            if (!await NewsAiExtractionUsageCounter.TryTakeAsync(context, now, cap, cancellationToken))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return StampResult.CapReached;
            }

            if (!await SaveStampAsync(row, transfer, now, cancellationToken))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return StampResult.Lost;
            }

            await transaction.CommitAsync(cancellationToken);
            return StampResult.Stamped;
        });
    }

    private async Task<bool> SaveStampAsync(NewsArticleExtraction row, NewsAiExtractionTransfer transfer, DateTime now, CancellationToken cancellationToken)
    {
        context.NewsAiExtractionTransfers.Add(transfer);
        row.TransferStartedAtUtc = now;
        row.Generation = Guid.NewGuid();
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            context.Entry(transfer).State = EntityState.Detached;
            DetachUsage();
            return false;
        }
    }

    private void DetachUsage()
    {
        foreach (var entry in context.ChangeTracker.Entries<NewsAiExtractionUsage>().ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    private void Complete(NewsAiExtractionTransfer transfer, NewsAiTransferOutcome outcome)
    {
        transfer.Outcome = outcome;
        transfer.CompletedAtUtc = Now;
    }

    private static string? Truncate(string? value, int max) => value is { Length: > 0 } v && v.Length > max ? v[..max] : value;
}
