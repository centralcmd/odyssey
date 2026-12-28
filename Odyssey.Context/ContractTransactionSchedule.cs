using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Odyssey.Dtos.Finance;

namespace Odyssey.Context;

/// <summary>
/// A contract's opt-in to scheduled transactions (issue #776 §4). A table of its own rather than columns on
/// <see cref="Contract"/>, because <c>PUT /api/contracts/{id}</c> replaces the whole contract and an older caller would
/// silently switch generation off.
/// </summary>
/// <remarks>
/// <see cref="Version"/> is rotated by every writer — the worker's passes, a schedule change and a move-back — so of two
/// that overlap, the later save fails with everything staged in it.
/// </remarks>
[Index(nameof(Enabled), nameof(NextRunAtUtc))]
public class ContractTransactionSchedule
{
    [Key]
    public Guid ContractId { get; set; }

    public bool Enabled { get; set; }

    /// <summary>The account the payments are created on; <c>null</c> puts generation on hold.</summary>
    public Guid? AccountId { get; set; }

    public int AheadDays { get; set; } = ContractScheduleRules.DefaultAheadDays;

    /// <summary>
    /// Every due date up to and including this one has been handled, for all of the contract's terms. This alone
    /// prevents duplicates: a transaction carries no link to the contract that created it.
    /// </summary>
    public DateOnly? GeneratedThrough { get; set; }

    /// <summary>The latest <see cref="Term.CreatedAtUtc"/> the last successful pass saw. It tells a new series from an old one.</summary>
    public DateTime? NewestTermSeenAtUtc { get; set; }

    public DateTime NextRunAtUtc { get; set; }

    /// <summary>Set by every completed pass, one that ended on hold included.</summary>
    public DateTime? LastRunAtUtc { get; set; }

    [ConcurrencyCheck]
    public Guid Version { get; set; }
}
