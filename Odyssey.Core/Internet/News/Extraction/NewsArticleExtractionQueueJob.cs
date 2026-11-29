using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Core.Jobs;
using Odyssey.Dtos.Application;

namespace Odyssey.Core.Internet.News.Extraction;

/// <summary>
/// The full-article extraction queue, run by <c>Odyssey.Worker</c> (issue #605 §3). Every tick: the heartbeat, the stale
/// sweep, then at most ONE claimed extraction run to completion. Work-driven and never run by hand: it only fetches what
/// a user or the client acting on an Automatic feed asked for. Replicas coordinate only through the rows.
/// </summary>
public sealed class NewsArticleExtractionQueueJob(IServiceScopeFactory scopes, ILogger<NewsArticleExtractionQueueJob> logger) : IPeriodicJob
{
    private readonly Guid owner = Guid.NewGuid();

    public string Name => "news-article-extraction";

    public TimeSpan Interval => NewsExtractionTiming.Tick;

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        JobRunRecorder recorder;
        await using (var recorderScope = scopes.CreateAsyncScope())
        {
            recorder = recorderScope.ServiceProvider.GetRequiredService<JobRunRecorder>();
        }

        await recorder.HeartbeatAsync(JobType.NewsArticleExtraction, cancellationToken);

        await using var scope = scopes.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<NewsArticleExtractionQueue>();
        try
        {
            await queue.SweepAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("The news extraction stale sweep failed ({Failure}).", ex.GetType().Name);
        }

        if (await queue.ClaimNextAsync(owner, cancellationToken) is not { } claimed)
        {
            await recorder.CloseBurstAsync(JobType.NewsArticleExtraction, cancellationToken);
            return;
        }

        NewsExtractionRunResult result;
        await using (var runScope = scopes.CreateAsyncScope())
        {
            try
            {
                result = await runScope.ServiceProvider.GetRequiredService<NewsArticleExtractionRunner>().RunAsync(claimed, owner, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Never out of the job: the lease expires and the sweep reclaims the row once, then fails it.
                logger.LogError("News extraction {ExtractionId} failed unexpectedly ({Failure}).", claimed, ex.GetType().Name);
                result = NewsExtractionRunResult.Failed;
            }
        }

        if (result is NewsExtractionRunResult.Deferred or NewsExtractionRunResult.Skipped)
        {
            return;
        }

        await recorder.ExtendBurstAsync<NewsArticleExtractionJobRun>(JobType.NewsArticleExtraction, run =>
        {
            switch (result)
            {
                case NewsExtractionRunResult.Succeeded:
                    run.ExtractionsSucceeded++;
                    break;
                case NewsExtractionRunResult.Failed:
                    run.ExtractionsFailed++;
                    break;
                case NewsExtractionRunResult.WithoutCopy:
                    run.ExtractionsWithoutCopy++;
                    break;
            }
        }, CancellationToken.None);
    }
}
