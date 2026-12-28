using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Core.Jobs;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Finance;

namespace Odyssey.Core.Finance.ContractSchedules;

/// <summary>
/// The scheduled-transactions job (issue #776 §3), catalogued as <see cref="JobType.ScheduledTransactions"/>. Every tick it
/// turns the scheduled rows whose date has passed Overdue, then runs a pass over each contract that is due: once a day at
/// UTC midnight, or at once after an opt-in, a schedule change or a move-back. Safe on every replica.
/// </summary>
public sealed class ScheduledTransactionsJob(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<ScheduledTransactionsJob> logger) : IPeriodicJob
{
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);

    public string Name => "scheduled-transactions";

    public TimeSpan Interval => Tick;

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        JobRunRecorder recorder;
        await using (var scope = scopes.CreateAsyncScope())
        {
            recorder = scope.ServiceProvider.GetRequiredService<JobRunRecorder>();
        }

        await recorder.HeartbeatAsync(JobType.ScheduledTransactions, cancellationToken);

        var (processed, failed, scheduled, overdue) = (0, 0, 0, 0);
        try
        {
            overdue = await MarkOverdueAsync(cancellationToken);
            foreach (var contractId in await DueContractsAsync(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<ScheduledTransactionGenerator>()
                    .RunAsync(contractId, cancellationToken);
                processed += result.Outcome == ContractPassOutcome.Completed ? 1 : 0;
                failed += result.Outcome == ContractPassOutcome.Failed ? 1 : 0;
                scheduled += result.TransactionsScheduled;
            }
        }
        finally
        {
            if (processed + failed + overdue > 0)
            {
                logger.LogInformation(
                    "Scheduled transactions: {Processed} contract(s) processed, {Failed} failed, {Scheduled} transaction(s) created, {Overdue} marked overdue.",
                    processed, failed, scheduled, overdue);
                await recorder.ExtendBurstAsync<ScheduledTransactionsJobRun>(JobType.ScheduledTransactions, run =>
                {
                    run.ContractsProcessed += processed;
                    run.ContractsFailed += failed;
                    run.TransactionsScheduled += scheduled;
                    run.TransactionsMarkedOverdue += overdue;
                }, CancellationToken.None);
                await recorder.CloseBurstAsync(JobType.ScheduledTransactions, CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// One conditional UPDATE over every scheduled row, whatever became of its contract. Never load-then-save: that could
    /// overwrite the status a user set in between and drop a real payment out of the totals.
    /// </summary>
    private async Task<int> MarkOverdueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        var now = Now;
        var today = now.Date;
        return await context.Transactions
            .Where(t => t.Status == TransactionStatus.Scheduled && t.TimeStamp < today)
            .ExecuteUpdateAsync(
                row => row.SetProperty(t => t.Status, TransactionStatus.Overdue).SetProperty(t => t.StatusChangedAt, now),
                cancellationToken);
    }

    private async Task<List<Guid>> DueContractsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ScheduledTransactionGenerator.Due(scope.ServiceProvider.GetRequiredService<OdysseyContext>(), Now)
            .OrderBy(s => s.NextRunAtUtc).ThenBy(s => s.ContractId)
            .Select(s => s.ContractId)
            .ToListAsync(cancellationToken);
    }
}
