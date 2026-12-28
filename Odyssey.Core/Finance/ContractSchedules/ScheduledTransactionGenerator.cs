using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Dtos.Finance;

namespace Odyssey.Core.Finance.ContractSchedules;

/// <summary>How a pass over one contract ended.</summary>
public enum ContractPassOutcome
{
    /// <summary>Opted out, not due, or already handled by another replica.</summary>
    NotDue,

    /// <summary>The pass ran, on hold or not, and its save committed.</summary>
    Completed,

    /// <summary>Another writer saved first. Nothing was written, and the contract stays due.</summary>
    LostRace,

    /// <summary>Nothing was written; the contract is retried after <see cref="ScheduledTransactionGenerator.RetryDelay"/>.</summary>
    Failed,
}

public readonly record struct ContractPassResult(ContractPassOutcome Outcome, int TransactionsScheduled = 0);

/// <summary>
/// Creates one contract's scheduled transactions (issue #776 §3). Everything a pass writes — the transactions, their tags,
/// the contract's dates — is ONE save fenced by <see cref="ContractTransactionSchedule.Version"/>, so a failed, repeated or
/// concurrent pass creates no duplicates.
/// </summary>
public sealed class ScheduledTransactionGenerator(
    OdysseyContext context,
    ContractSchedulePlanner planner,
    TimeProvider timeProvider,
    ILogger<ScheduledTransactionGenerator> logger)
{
    public static readonly TimeSpan RetryDelay = TimeSpan.FromHours(1);

    private const int DescriptionMaxLength = 256;

    /// <summary>The enabled schedules whose next pass is due.</summary>
    public static IQueryable<ContractTransactionSchedule> Due(OdysseyContext context, DateTime now) =>
        context.ContractTransactionSchedules.AsNoTracking().Where(s => s.Enabled && s.NextRunAtUtc <= now);

    public async Task<ContractPassResult> RunAsync(Guid contractId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        // Loaded before anything else: a change saved after this read rotates Version and fails this pass's save.
        var schedule = await context.ContractTransactionSchedules
            .FirstOrDefaultAsync(s => s.ContractId == contractId, cancellationToken);
        if (schedule is null || !schedule.Enabled || schedule.NextRunAtUtc > now)
        {
            return new ContractPassResult(ContractPassOutcome.NotDue);
        }

        var version = schedule.Version;
        try
        {
            var created = await StageAsync(schedule, now, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            return new ContractPassResult(ContractPassOutcome.Completed, created);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new ContractPassResult(ContractPassOutcome.LostRace);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The type only: a database message can quote the row, and with it the contract's name.
            logger.LogError("Creating the scheduled transactions of contract {ContractId} failed ({ExceptionType}); it is retried later.",
                contractId, exception.GetType().Name);
            await PostponeAsync(contractId, version, now, cancellationToken);
            return new ContractPassResult(ContractPassOutcome.Failed);
        }
    }

    private async Task<int> StageAsync(ContractTransactionSchedule schedule, DateTime now, CancellationToken cancellationToken)
    {
        var today = now.Date;
        schedule.Version = Guid.NewGuid();
        schedule.LastRunAtUtc = now;
        schedule.NextRunAtUtc = today.AddDays(1);

        var contract = await context.Contracts
            .AsNoTracking()
            .Include(c => c.Terms)
            .FirstOrDefaultAsync(c => c.ContractId == schedule.ContractId, cancellationToken)
            ?? throw new DbUpdateConcurrencyException("The contract was deleted during the pass.");

        var plan = await planner.PlanAsync(schedule, contract, today, cancellationToken);
        if (plan.HoldReason != ContractScheduleHoldReason.None)
        {
            return 0;
        }

        if (plan.Payments.Count > 0)
        {
            await StageTransactionsAsync(schedule, contract, plan.Payments, now, cancellationToken);
        }

        var handled = DateOnly.FromDateTime(plan.WindowEnd);
        if (schedule.GeneratedThrough is not { } through || through < handled)
        {
            schedule.GeneratedThrough = handled;
        }

        // From the terms this pass loaded, never from a clock: the API that created them may run on another one.
        if (contract.Terms.Count > 0 && contract.Terms.Max(term => term.CreatedAtUtc) is var newest
            && (schedule.NewestTermSeenAtUtc is not { } seen || seen < newest))
        {
            schedule.NewestTermSeenAtUtc = newest;
        }

        return plan.Payments.Count;
    }

    private async Task StageTransactionsAsync(
        ContractTransactionSchedule schedule, Contract contract, IReadOnlyList<PlannedPayment> payments, DateTime now,
        CancellationToken cancellationToken)
    {
        var tagIds = await context.ContractSmartTags
            .AsNoTracking()
            .Where(s => s.ContractId == contract.ContractId && s.TransactionTag!.Archived == null)
            .Select(s => s.TransactionTagId)
            .ToListAsync(cancellationToken);
        var roles = await (
            from party in context.ContractParties.AsNoTracking()
            join contact in context.Contacts.AsNoTracking() on party.ContactId equals (Guid?)contact.ContactId
            where party.ContractId == contract.ContractId && contact.Archived == null
            select new ContactRole(contact.ContactId, party.FromDate, party.ToDate)).ToListAsync(cancellationToken);

        foreach (var payment in payments)
        {
            var transactionId = Guid.NewGuid();
            context.Transactions.Add(new Transaction
            {
                TransactionId = transactionId,
                AccountId = schedule.AccountId!.Value,
                Description = Describe(contract.Name, payment.Label),
                Amount = payment.Amount,
                CurrencyCode = payment.CurrencyCode,
                TimeStamp = DateTime.SpecifyKind(payment.DueDate, DateTimeKind.Utc),
                Status = TransactionStatus.Scheduled,
                StatusComment = payment.StatusComment,
                StatusChangedAt = now,
                ContactId = CounterpartyOn(payment.DueDate, roles),
                TransactionTagLinks =
                    [.. tagIds.Select(tagId => new TransactionTagLink { TransactionId = transactionId, TransactionTagId = tagId })],
            });
        }
    }

    /// <summary>The contract's contact when exactly one is in a role that day; two say nothing about who is paid.</summary>
    private static Guid? CounterpartyOn(DateTime dueDate, List<ContactRole> roles)
    {
        var contacts = roles
            .Where(role => (role.From is not { } from || from.Date <= dueDate) && (role.To is not { } to || to.Date >= dueDate))
            .Select(role => role.ContactId)
            .Distinct()
            .Take(2)
            .ToList();
        return contacts.Count == 1 ? contacts[0] : null;
    }

    private static string Describe(string contractName, string? label)
    {
        var description = label is null ? contractName : $"{contractName} · {label}";
        if (description.Length <= DescriptionMaxLength)
        {
            return description;
        }

        // Never through the middle of a surrogate pair.
        var length = char.IsHighSurrogate(description[DescriptionMaxLength - 1]) ? DescriptionMaxLength - 1 : DescriptionMaxLength;
        return description[..length];
    }

    /// <summary>
    /// Moves the contract's next pass out, in a save of its own, so one that keeps failing is not retried every tick.
    /// A schedule someone changed since is left due: the failure belongs to the state before that change.
    /// </summary>
    private async Task PostponeAsync(Guid contractId, Guid version, DateTime now, CancellationToken cancellationToken)
    {
        context.ChangeTracker.Clear();
        var schedule = await context.ContractTransactionSchedules
            .FirstOrDefaultAsync(s => s.ContractId == contractId && s.Version == version, cancellationToken);
        if (schedule is null)
        {
            return;
        }

        schedule.Version = Guid.NewGuid();
        schedule.NextRunAtUtc = now + RetryDelay;
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Changed in between: it stays due and is read afresh.
        }
    }

    private sealed record ContactRole(Guid ContactId, DateTime? From, DateTime? To);
}
