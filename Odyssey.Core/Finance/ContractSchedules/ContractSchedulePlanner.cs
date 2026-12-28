using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using TermDirection = Odyssey.Context.TermDirection;

namespace Odyssey.Core.Finance.ContractSchedules;

/// <summary>One payment a pass would create.</summary>
public sealed record PlannedPayment(DateTime DueDate, string? Label, decimal Amount, string CurrencyCode, string? StatusComment);

/// <summary>What one pass over a contract would do, or why it would do nothing.</summary>
public sealed record ContractSchedulePlan
{
    public ContractScheduleHoldReason HoldReason { get; init; }

    /// <summary>The label keys of the series behind a <c>NoExchangeRate</c> or <c>AmountOutOfRange</c> hold.</summary>
    public IReadOnlySet<string> BlockedSeries { get; init; } = new HashSet<string>();

    public IReadOnlyList<PlannedPayment> Payments { get; init; } = [];

    /// <summary>The end of the window, cut at the contract's own end.</summary>
    public DateTime WindowEnd { get; init; }

    /// <summary>A label key as a dictionary key: the unnamed series is the empty string.</summary>
    public static string SeriesKey(string? labelKey) => labelKey ?? string.Empty;
}

/// <summary>
/// Works out one contract's pass (issue #776 §8.1–§8.4) without writing anything. The worker executes the plan; the
/// schedule read reports its hold reason, so what a user is told and what the worker does come from the same rules.
/// </summary>
public sealed class ContractSchedulePlanner(OdysseyContext context, CurrencyConversionService conversion)
{
    private static readonly decimal MaxAmount = decimal.Parse(MoneyBounds.AmountMax, CultureInfo.InvariantCulture);

    /// <param name="contract">The contract with its <see cref="Contract.Terms"/> loaded.</param>
    /// <param name="today">The current UTC date.</param>
    public async Task<ContractSchedulePlan> PlanAsync(
        ContractTransactionSchedule schedule, Contract contract, DateTime today, CancellationToken cancellationToken)
    {
        if (ContractStatusRules.DeriveStatus(contract, today) is not (ContractStatus.Active or ContractStatus.Upcoming))
        {
            return Hold(ContractScheduleHoldReason.ContractNotInForce);
        }

        var account = await context.Accounts
            .AsNoTracking()
            .Where(a => a.AccountId == schedule.AccountId)
            .Select(a => new { a.CurrencyCode, a.Closed, a.Archived })
            .FirstOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return Hold(ContractScheduleHoldReason.AccountMissing);
        }

        var accountCurrency = CurrencyValidationService.Normalize(account.CurrencyCode);
        var dues = FindDueDates(schedule, contract, today, out var windowEnd);
        var termCurrencies = dues.Select(due => CurrencyOf(due.Term, accountCurrency)).Distinct(StringComparer.Ordinal).ToList();
        var currencies = await context.Currencies
            .AsNoTracking()
            .Where(c => c.CurrencyCode == accountCurrency || termCurrencies.Contains(c.CurrencyCode))
            .Select(c => new { c.CurrencyCode, c.MinorUnits, c.Archived })
            .ToDictionaryAsync(c => c.CurrencyCode, StringComparer.OrdinalIgnoreCase, cancellationToken);
        if (account.Closed is not null || account.Archived is not null
            || !currencies.TryGetValue(accountCurrency, out var target) || target.Archived is not null)
        {
            return Hold(ContractScheduleHoldReason.AccountUnavailable);
        }

        var rates = await conversion.GetLatestRatesToAsync(
            accountCurrency, termCurrencies.Where(code => code != accountCurrency), cancellationToken: cancellationToken);
        var withoutRate = new HashSet<string>(StringComparer.Ordinal);
        var outOfRange = new HashSet<string>(StringComparer.Ordinal);
        var payments = new List<PlannedPayment>(dues.Count);
        foreach (var (term, dueDate) in dues)
        {
            var currency = CurrencyOf(term, accountCurrency);
            var amount = term.Value!.Value;
            string? comment = null;
            if (currency != accountCurrency)
            {
                if (!rates.TryGetValue(currency, out var rate))
                {
                    withoutRate.Add(ContractSchedulePlan.SeriesKey(term.LabelKey));
                    continue;
                }

                var decimals = currencies.TryGetValue(currency, out var source) ? source.MinorUnits : 2;
                comment = $"Estimated from {FormatAmount(amount, decimals)} {currency}";
                amount = Math.Round(amount * rate, target.MinorUnits, MidpointRounding.AwayFromZero);
            }

            if (amount > MaxAmount)
            {
                outOfRange.Add(ContractSchedulePlan.SeriesKey(term.LabelKey));
                continue;
            }

            payments.Add(new PlannedPayment(
                dueDate, term.Label, term.Direction == TermDirection.Incoming ? amount : -amount, accountCurrency, comment));
        }

        // One term holds the whole contract: the contract has one GeneratedThrough, and moving it past a skipped term's
        // payments would mean that they are never created.
        if (withoutRate.Count > 0)
        {
            return Hold(ContractScheduleHoldReason.NoExchangeRate, withoutRate);
        }

        return outOfRange.Count > 0
            ? Hold(ContractScheduleHoldReason.AmountOutOfRange, outOfRange)
            : new ContractSchedulePlan { Payments = payments, WindowEnd = windowEnd };
    }

    /// <summary>The contract's own last day a payment can fall on, or <c>null</c> when it is open-ended.</summary>
    /// <remarks>
    /// A one-off contract stays Active after its completion date and has no end date, so without this it would
    /// generate for ever.
    /// </remarks>
    public static DateTime? LastDay(Contract contract) => (contract.CompletionDate ?? contract.EndDate)?.Date;

    /// <summary>The due dates one pass creates (§8.2), oldest first.</summary>
    private static List<(Term Term, DateTime DueDate)> FindDueDates(
        ContractTransactionSchedule schedule, Contract contract, DateTime today, out DateTime windowEnd)
    {
        var lastDay = LastDay(contract);
        DateTime Cut(DateTime date) => lastDay is { } last && last < date ? last : date;

        var ahead = today.AddDays(schedule.AheadDays);
        windowEnd = Cut(ahead);
        var generatedThrough = schedule.GeneratedThrough?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var first = contract.StartDate is { } start && start.Date > today ? start.Date : today;
        var newest = schedule.NewestTermSeenAtUtc;

        var dues = new List<(Term, DateTime)>();
        foreach (var series in contract.Terms.GroupBy(term => term.LabelKey))
        {
            // A series no pass has seen starts from today rather than after the shared date, and catches up with that date
            // even when the window now ends before it.
            var isNew = newest is null || series.All(term => term.CreatedAtUtc > newest);
            var from = !isNew && generatedThrough is { } handled && handled >= first ? handled.AddDays(1) : first;
            var through = isNew && generatedThrough is { } shared && shared > ahead ? Cut(shared) : windowEnd;
            dues.AddRange(TermCadence.DueDates(TermCadence.Resolve(series), from, through).Select(due => (due.Entry.Term, due.DueDate)));
        }

        return [.. dues.OrderBy(due => due.Item2)];
    }

    // Every amount term names its currency; a row without one is read as being in the account's own.
    private static string CurrencyOf(Term term, string accountCurrency) =>
        string.IsNullOrWhiteSpace(term.CurrencyCode) ? accountCurrency : CurrencyValidationService.Normalize(term.CurrencyCode);

    /// <summary>The currency's own decimals, and any the amount really has beyond them.</summary>
    private static string FormatAmount(decimal amount, int minorUnits)
    {
        var decimals = Math.Clamp(minorUnits, 0, MoneyBounds.AmountScale);
        var format = decimals == MoneyBounds.AmountScale
            ? "0." + new string('0', decimals)
            : "0." + new string('0', decimals) + new string('#', MoneyBounds.AmountScale - decimals);
        return amount.ToString(format, CultureInfo.InvariantCulture);
    }

    private static ContractSchedulePlan Hold(ContractScheduleHoldReason reason, IReadOnlySet<string>? blocked = null) =>
        new() { HoldReason = reason, BlockedSeries = blocked ?? new HashSet<string>() };
}
