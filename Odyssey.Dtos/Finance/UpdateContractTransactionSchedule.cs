using System.ComponentModel.DataAnnotations;

namespace Odyssey.Dtos.Finance;

/// <summary>Replaces a contract's transaction schedule (issue #776).</summary>
public sealed record UpdateContractTransactionSchedule
{
    public bool Enabled { get; set; }

    /// <summary>Required when <see cref="Enabled"/> is true; a service rule, like the account's own state.</summary>
    public Guid? AccountId { get; set; }

    /// <summary>Nullable so that an omitted value is refused rather than read as 0.</summary>
    [Required]
    [Range(ContractScheduleRules.MinAheadDays, ContractScheduleRules.MaxAheadDays)]
    public int? AheadDays { get; set; }

    /// <summary>The value last read; <c>null</c> when no schedule exists yet.</summary>
    public Guid? Version { get; set; }
}
