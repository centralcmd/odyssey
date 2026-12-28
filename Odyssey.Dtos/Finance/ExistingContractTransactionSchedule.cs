namespace Odyssey.Dtos.Finance;

/// <summary>
/// A contract's transaction schedule (issue #776). A contract that never opted in reads as a disabled schedule with
/// the starting window and no <see cref="Version"/>.
/// </summary>
public sealed record ExistingContractTransactionSchedule
{
    public required Guid ContractId { get; set; }

    public bool Enabled { get; set; }

    public ContractAccountReference? Account { get; set; }

    public int AheadDays { get; set; } = ContractScheduleRules.DefaultAheadDays;

    /// <summary><see cref="ContractScheduleHoldReason.None"/> while the schedule is off.</summary>
    public ContractScheduleHoldReason HoldReason { get; set; }

    /// <summary>Every due date up to and including this one has been handled; <c>null</c> before the first successful run.</summary>
    public DateOnly? GeneratedThrough { get; set; }

    /// <summary>When the worker last finished a pass over the contract, a pass that ended on hold included.</summary>
    public DateTime? LastRunAtUtc { get; set; }

    public DateTime? NextRunAtUtc { get; set; }

    /// <summary>Echoed on a write; <c>null</c> when no schedule exists yet.</summary>
    public Guid? Version { get; set; }

    public List<ContractScheduleSeries> Series { get; set; } = [];
}

/// <summary>One series of the contract with a periodic amount in force today or later (issue #776).</summary>
public sealed record ContractScheduleSeries
{
    /// <summary>The entry in force today, else the next one to take effect.</summary>
    public required Guid TermId { get; set; }

    public string? Label { get; set; }

    /// <summary>The first due date on or after today. It can lie beyond the window.</summary>
    public DateOnly? NextDueDate { get; set; }

    /// <summary>The series causes the schedule's <c>NoExchangeRate</c> or <c>AmountOutOfRange</c> hold.</summary>
    public bool BlocksSchedule { get; set; }
}
