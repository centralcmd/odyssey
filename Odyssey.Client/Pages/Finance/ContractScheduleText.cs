using Odyssey.Client.Components;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>What the client says about a contract's transaction schedule: the hold reasons in words, and the saved values.</summary>
public static class ContractScheduleText
{
    public const string UnnamedTerm = "Unnamed term";

    /// <summary>What resolves a hold, where the page has a way to it.</summary>
    public enum Fix
    {
        None,
        Account,
        ExchangeRate,
    }

    public sealed record Hold(string Title, string Detail, Fix Fix = Fix.None);

    /// <summary>The hold in words, or <c>null</c> when nothing stops the schedule.</summary>
    public static Hold? HoldFor(ExistingContractTransactionSchedule schedule, ContractStatus status)
    {
        var blocking = schedule.Series.Where(s => s.BlocksSchedule).Select(s => TermName(s)).ToList();
        var term = blocking.Count == 0 ? "a term" : string.Join(" and ", blocking);
        return schedule.HoldReason switch
        {
            ContractScheduleHoldReason.None => null,
            ContractScheduleHoldReason.ContractNotInForce => new("Waiting for the contract",
                "Transactions are created only while the contract is active or upcoming. "
                + $"This one is {OdsContractStatus.Meta(status).Label.ToLowerInvariant()}."),
            ContractScheduleHoldReason.AccountMissing => new("Choose an account", "The account no longer exists.", Fix.Account),
            ContractScheduleHoldReason.AccountUnavailable => new("Account can't be used",
                $"{schedule.Account?.Name ?? "The account"} is closed or archived, or its currency is archived.", Fix.Account),
            ContractScheduleHoldReason.NoExchangeRate => new("Exchange rate missing",
                $"An amount in {term} has no exchange rate to the account's currency. "
                + "No payments are created for this contract until there is one.", Fix.ExchangeRate),
            ContractScheduleHoldReason.AmountOutOfRange => new("Amount too large",
                $"{Capitalized(term)} is too large to convert to the account's currency. "
                + "No payments are created for this contract until it is corrected."),
            _ => new("On hold", "No payments are created for this contract right now."),
        };
    }

    public static string TermName(ContractScheduleSeries series) =>
        string.IsNullOrWhiteSpace(series.Label) ? UnnamedTerm : series.Label;

    public static string Days(int days) => $"{days} day{(days == 1 ? "" : "s")}";

    /// <summary>The worker has something to create, so a save is followed by a wait for it.</summary>
    public static bool WillCreate(ExistingContractTransactionSchedule schedule) =>
        schedule.Enabled && schedule.HoldReason == ContractScheduleHoldReason.None && schedule.Series.Count > 0;

    /// <summary>Payments still to come can be created again, so there have to be some.</summary>
    public static bool CanCreateAgain(ExistingContractTransactionSchedule? schedule, DateOnly todayUtc) =>
        schedule is { Enabled: true, HoldReason: ContractScheduleHoldReason.None, GeneratedThrough: { } through } && through > todayUtc;

    /// <summary>Both hold the same choices, so what changed between them is the worker's own bookkeeping.</summary>
    public static bool SameChoices(ExistingContractTransactionSchedule a, ExistingContractTransactionSchedule b) =>
        a.Enabled == b.Enabled && a.Account?.AccountId == b.Account?.AccountId && a.AheadDays == b.AheadDays;

    /// <summary>The conflict message: what someone else saved, and what a second save does.</summary>
    public static string Conflict(ExistingContractTransactionSchedule saved, bool withGeneratedThrough = false)
    {
        var parts = new List<string> { saved.Enabled ? "on" : "off", saved.Account?.Name ?? "no account", Days(saved.AheadDays) };
        if (withGeneratedThrough)
        {
            parts.Add(saved.GeneratedThrough is { } through ? $"created through {OdsDates.Long(through)}" : "nothing created yet");
        }

        return $"Someone changed this while you were editing. Now saved: {string.Join(", ", parts)}. Save again to replace it.";
    }

    private static string Capitalized(string text) => string.Concat(text[..1].ToUpperInvariant(), text.AsSpan(1));
}
