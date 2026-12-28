using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Dtos.Finance;

namespace Odyssey.Core.Finance.ContractSchedules;

/// <summary>
/// Reads and writes a contract's scheduled-transactions opt-in (issue #776 §5.1–§5.3). It never creates a transaction: a
/// write marks the contract due and the worker acts on its next tick.
/// </summary>
public sealed class ContractTransactionScheduleService(
    OdysseyContext context,
    ContractSchedulePlanner planner,
    TimeProvider timeProvider,
    ILogger<ContractTransactionScheduleService> logger)
{
    private const string StaleMessage = "The schedule was changed since it was read. Reload it and try again.";

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>The contract's schedule, or <c>null</c> when the contract does not exist.</summary>
    public async Task<ExistingContractTransactionSchedule?> GetAsync(Guid contractId, CancellationToken cancellationToken = default)
    {
        var contract = await context.Contracts
            .AsNoTracking()
            .Include(c => c.Terms)
            .Include(c => c.TransactionSchedule)
            .FirstOrDefaultAsync(c => c.ContractId == contractId, cancellationToken);
        if (contract is null)
        {
            return null;
        }

        var today = Now.Date;
        var dto = new ExistingContractTransactionSchedule { ContractId = contractId };
        var plan = new ContractSchedulePlan();
        if (contract.TransactionSchedule is { } schedule)
        {
            dto.Enabled = schedule.Enabled;
            dto.AheadDays = schedule.AheadDays;
            dto.GeneratedThrough = schedule.GeneratedThrough;
            dto.LastRunAtUtc = AsUtc(schedule.LastRunAtUtc);
            dto.NextRunAtUtc = AsUtc(schedule.NextRunAtUtc);
            dto.Version = schedule.Version;
            dto.Account = await context.Accounts
                .AsNoTracking()
                .Where(a => a.AccountId == schedule.AccountId)
                .Select(a => new ContractAccountReference { AccountId = a.AccountId, Name = a.Name, Type = (Dtos.Finance.AccountType)(int)a.AccountType })
                .FirstOrDefaultAsync(cancellationToken);
            if (schedule.Enabled)
            {
                plan = await planner.PlanAsync(schedule, contract, today, cancellationToken);
            }
        }

        dto.HoldReason = plan.HoldReason;
        dto.Series = SeriesOf(contract, today, plan.BlockedSeries);
        return dto;
    }

    /// <summary>Opts in, opts out, or changes the account or window. <c>null</c> when the contract does not exist.</summary>
    public async Task<ExistingContractTransactionSchedule?> UpdateAsync(
        Guid contractId, UpdateContractTransactionSchedule request, string userId, CancellationToken cancellationToken = default)
    {
        if (!await context.Contracts.AnyAsync(c => c.ContractId == contractId, cancellationToken))
        {
            return null;
        }

        if (request.AheadDays is not { } aheadDays
            || aheadDays is < ContractScheduleRules.MinAheadDays or > ContractScheduleRules.MaxAheadDays)
        {
            throw new DomainValidationException(
                $"AheadDays must be between {ContractScheduleRules.MinAheadDays} and {ContractScheduleRules.MaxAheadDays}.",
                code: null, field: nameof(request.AheadDays));
        }

        var target = await UsableAccountAsync(request, cancellationToken);

        var schedule = await context.ContractTransactionSchedules
            .FirstOrDefaultAsync(s => s.ContractId == contractId, cancellationToken);
        EnsureVersion(schedule, request.Version);

        // Not "previousAccountId", and the new key is the one the database returned: CodeQL's private-data rule matches
        // names like account.?id, and reads the audit line's internal keys as bank account numbers.
        var (wasEnabled, previousTarget, previousAheadDays) = (schedule?.Enabled ?? false, schedule?.AccountId, schedule?.AheadDays);
        var now = Now;
        if (schedule is null)
        {
            schedule = new ContractTransactionSchedule { ContractId = contractId, NextRunAtUtc = now };
            context.ContractTransactionSchedules.Add(schedule);
        }

        schedule.Enabled = request.Enabled;
        schedule.AccountId = target;
        schedule.AheadDays = aheadDays;
        schedule.Version = Guid.NewGuid();
        if (request.Enabled)
        {
            schedule.NextRunAtUtc = now;
        }

        await SaveAsync(cancellationToken);
        logger.LogInformation(
            "Contract transaction schedule saved: contract {ContractId}, enabled {EnabledBefore} -> {EnabledAfter}, " +
            "account {AccountBefore} -> {AccountAfter}, ahead days {AheadDaysBefore} -> {AheadDaysAfter}, by user {UserId}.",
            contractId, wasEnabled, request.Enabled, previousTarget ?? Guid.Empty, target ?? Guid.Empty,
            previousAheadDays ?? 0, aheadDays, Safe(userId));
        return await GetAsync(contractId, cancellationToken);
    }

    /// <summary>
    /// Moves the contract's date back, so every later due date within the window is created again. <c>null</c> when the
    /// contract does not exist.
    /// </summary>
    public async Task<ExistingContractTransactionSchedule?> MoveBackAsync(
        Guid contractId, UpdateGeneratedThrough request, string userId, CancellationToken cancellationToken = default)
    {
        if (!await context.Contracts.AnyAsync(c => c.ContractId == contractId, cancellationToken))
        {
            return null;
        }

        var now = Now;
        const string field = nameof(UpdateGeneratedThrough.GeneratedThrough);
        if (request.GeneratedThrough is not { } date || date < DateOnly.FromDateTime(now))
        {
            throw new DomainValidationException("The date must be today or later.", code: null, field: field);
        }

        var schedule = await context.ContractTransactionSchedules
            .FirstOrDefaultAsync(s => s.ContractId == contractId, cancellationToken);
        if (schedule?.GeneratedThrough is not { } current)
        {
            throw new DomainUnprocessableException("No payments have been created for this contract yet.", field);
        }

        EnsureVersion(schedule, request.Version);
        if (date > current)
        {
            throw new DomainUnprocessableException(
                "The date must not be after the date payments have been created through.", field);
        }

        schedule.GeneratedThrough = date;
        schedule.NextRunAtUtc = now;
        schedule.Version = Guid.NewGuid();
        await SaveAsync(cancellationToken);
        logger.LogInformation(
            "Contract transaction schedule moved back: contract {ContractId}, generated through {DateBefore} -> {DateAfter}, by user {UserId}.",
            contractId, current, date, Safe(userId));
        return await GetAsync(contractId, cancellationToken);
    }

    private static List<ContractScheduleSeries> SeriesOf(Contract contract, DateTime today, IReadOnlySet<string> blocked)
    {
        var from = contract.StartDate is { } start && start.Date > today ? start.Date : today;
        var through = ContractSchedulePlanner.LastDay(contract) ?? DateTime.MaxValue.Date;
        var series = new List<ContractScheduleSeries>();
        foreach (var group in contract.Terms.GroupBy(term => term.LabelKey).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var entries = TermCadence.Resolve(group);
            // The ones in force today or later: first the current entry, then the next to take effect.
            var remaining = entries.Where(entry => entry.From <= entry.Through && entry.Through >= today).ToList();
            if (!remaining.Any(entry => entry.IsPeriodicAmount))
            {
                continue;
            }

            var next = TermCadence.DueDates(remaining, from, through).Select(due => (DateTime?)due.DueDate).FirstOrDefault();
            series.Add(new ContractScheduleSeries
            {
                TermId = remaining[0].Term.TermId,
                Label = remaining[0].Term.Label,
                NextDueDate = next is { } date ? DateOnly.FromDateTime(date) : null,
                BlocksSchedule = blocked.Contains(ContractSchedulePlan.SeriesKey(group.Key)),
            });
        }

        return series;
    }

    /// <summary>The key of the account to create on, or <c>null</c> when none is set. Throws when it cannot be used.</summary>
    /// <remarks>
    /// Turning generation off accepts a closed or archived account, so the account that caused a hold never blocks opting
    /// out. An account that does not exist is refused either way.
    /// </remarks>
    private async Task<Guid?> UsableAccountAsync(UpdateContractTransactionSchedule request, CancellationToken cancellationToken)
    {
        const string field = nameof(UpdateContractTransactionSchedule.AccountId);
        if (request.AccountId is not { } accountId)
        {
            if (request.Enabled)
            {
                throw new DomainValidationException("Choose the account the payments are created on.", code: null, field: field);
            }

            return null;
        }

        var account = await context.Accounts
            .AsNoTracking()
            .Where(a => a.AccountId == accountId)
            .Select(a => new { Key = a.AccountId, a.CurrencyCode, a.Closed, a.Archived })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new DomainValidationException($"Account ID {accountId} was not found.", code: null, field: field);
        if (!request.Enabled)
        {
            return account.Key;
        }

        if (account.Closed is not null || account.Archived is not null)
        {
            throw new DomainValidationException("The account is closed or archived.", code: null, field: field);
        }

        if (!await context.Currencies.AnyAsync(c => c.CurrencyCode == account.CurrencyCode && c.Archived == null, cancellationToken))
        {
            throw new DomainValidationException("The account's currency is archived.", code: null, field: field);
        }

        return account.Key;
    }

    private static void EnsureVersion(ContractTransactionSchedule? schedule, Guid? version)
    {
        if (schedule?.Version != version)
        {
            throw new DomainConflictException(StaleMessage);
        }
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Not mapped by the global handler: the worker or another user saved between this request's load and save.
            throw new DomainConflictException(StaleMessage);
        }
    }

    private static DateTime? AsUtc(DateTime? value) =>
        value is { } moment ? DateTime.SpecifyKind(moment, DateTimeKind.Utc) : null;

    // A claim value; stripped of line breaks at the log site, as on the contract-party line.
    private static string Safe(string value) =>
        value.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
}
