using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Odyssey.Context;

[Index(nameof(Type), nameof(Archived))]
[Index(nameof(Archived))]
public class Contract
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public Guid ContractId { get; set; }

    [StringLength(256)]
    [Required]
    public required string Name { get; set; }

    [Required]
    public ContractType Type { get; set; } = ContractType.Other;

    [StringLength(1024)]
    public string? Description { get; set; }

    /// <summary>
    /// The number printed on the paperwork — a policy, agreement, customer or order number (issue
    /// #181). The <b>counterparty's</b> identifier, so deliberately not unique; null is the healthy
    /// steady state. No index: search is a leading-wildcard <c>LIKE</c> and sorting happens in memory
    /// after projection, so neither access path could use one.
    /// </summary>
    [StringLength(64)]
    public string? ReferenceNumber { get; set; }

    /// <summary>
    /// Start of a <b>term</b> contract. Optional — an open-started ongoing agreement leaves it null.
    /// Mutually exclusive with <see cref="CompletionDate"/>: a contract is either term-based
    /// (<see cref="StartDate"/>/<see cref="EndDate"/>) or a one-off (<see cref="CompletionDate"/>).
    /// </summary>
    public DateTime? StartDate { get; set; }

    public DateTime? EndDate { get; set; }

    /// <summary>
    /// Completion date of a <b>one-off</b> contract — a point-in-time agreement (a purchase / closing)
    /// with no ongoing term. Non-null marks the contract as one-off; <see cref="StartDate"/> and
    /// <see cref="EndDate"/> are then null (issue #174 §6).
    /// </summary>
    public DateTime? CompletionDate { get; set; }

    /// <summary>
    /// First calendar day of the smart-tag scope (issue #308) — the date range the smart-tag
    /// transaction match applies, independent of the term. Always UTC midnight (unlike
    /// <see cref="StartDate"/>, which is stored as entered); null = no lower bound. Copied from the
    /// term on create by <c>SmartTagScopeRules.FromTerm</c> and edited separately afterwards.
    /// <c>CK_Contracts_SmartTagScopeOrder</c> keeps it on or before <see cref="SmartTagScopeEnd"/>.
    /// </summary>
    public DateTime? SmartTagScopeStart { get; set; }

    /// <summary>Last calendar day (inclusive) of the smart-tag scope; null = no upper bound.</summary>
    public DateTime? SmartTagScopeEnd { get; set; }

    /// <summary>
    /// Archival timestamp — <b>not</b> a soft-delete marker. Non-null means the contract is archived
    /// (retained, hidden from the default list, fully restorable by clearing it); null means it is in
    /// the active set. Toggled through the regular update endpoint; permanent removal is the separate
    /// hard <c>DELETE</c> (issue #174 §6).
    /// </summary>
    public DateTime? Archived { get; set; }

    /// <summary>
    /// Pause timestamp (issue #140) — non-null means the contract is temporarily suspended, and the
    /// value records <b>when</b> it entered that state. Null is the default and the healthy steady
    /// state. The same shape as <see cref="Archived"/> and as <c>Subscription.Paused</c>, but the
    /// opposite intent: a paused contract stays listed, stays fully editable, and only stops
    /// contributing to what the file costs to run.
    ///
    /// <para>
    /// <b>Orthogonal in storage, ordered in presentation.</b> A row may legitimately hold both stamps;
    /// nothing clears one when the other is set, and the derived <c>ContractStatus</c> decides which
    /// is reported. No index: the derived status is computed in memory after projection, so this is
    /// never a SQL predicate.
    /// </para>
    /// </summary>
    public DateTime? Paused { get; set; }

    /// <summary>
    /// Ready-for-signature timestamp (issue #145) — non-null means the contract has been marked ready
    /// for signature, and the value records <b>when</b>. Null is the default and a healthy state.
    ///
    /// <para>
    /// A <b>stamp</b> in the same shape as <see cref="Archived"/> and <see cref="Paused"/>: its
    /// presence is the state and its value is the moment. That is what keeps the signature states
    /// <c>Draft</c>/<c>Ready</c> derived rather than stored, so no persisted status column can drift
    /// from the stamps. No index — the derived status is computed in memory after projection, so this
    /// is never a SQL predicate.
    /// </para>
    /// </summary>
    public DateTime? Ready { get; set; }

    /// <summary>
    /// Signed-by-all-parties timestamp (issue #145) — non-null means every party has signed, and the
    /// value records <b>when</b>. Null is the default and a healthy state: a contract with no
    /// <see cref="Signed"/> stamp is <i>unsigned</i>, and derives as <c>Ready</c> when
    /// <see cref="Ready"/> is present or <c>Draft</c> when it is not.
    ///
    /// <para>
    /// Independent of <c>ContractEvent</c>'s <c>Signed</c> event type in both directions (issue #138):
    /// setting this creates no event, and creating a <c>Signed</c> event leaves this null. Two writers
    /// onto one fact is a reconciliation problem this feature deliberately does not take on.
    /// </para>
    /// </summary>
    public DateTime? Signed { get; set; }

    [Required]
    public required DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Who added the record — read back as the "Added by …" line on the event log's origin marker.
    /// <c>SET NULL</c>, per the user-attribution rule (<c>UserAttributionForeignKeyTests</c>): a
    /// contract is shared household data and must outlive its author. Null on every contract created
    /// before the column existed, and the read path shows no line at all rather than a name it never
    /// recorded; a deleted author reads the same way, since the two nulls cannot be told apart.
    /// </summary>
    public string? CreatedByUserId { get; set; }

    public ICollection<ContractParty> Parties { get; set; } = new List<ContractParty>();
    public ICollection<ContractFile> Files { get; set; } = new List<ContractFile>();

    /// <summary>
    /// The contract's time-versioned price history (issue #135) — the only owner of a term (issue #190).
    /// Load-bearing in two places, not cosmetic: <c>ContractService.Delete</c> includes it so the
    /// cascade also happens under the EF InMemory provider the fast test tiers run on, and
    /// <c>ContractService.ListAsync</c> projects <c>Terms.Count</c> as a correlated subquery in the
    /// one list query, which is what keeps <c>TermCount</c> free of an extra round trip.
    /// </summary>
    public ICollection<Term> Terms { get; set; } = new List<Term>();

    /// <summary>
    /// The contract's user-maintained event log (issue #138). Load-bearing for the same reason
    /// <see cref="Terms"/> is: <c>ContractService.Delete</c> includes it so the cascade also happens
    /// under the EF InMemory provider the fast test tiers run on, which enforces no foreign keys at
    /// all. Nothing on the read path loads it — the log is unbounded and has its own paged endpoint.
    /// </summary>
    public ICollection<ContractEvent> Events { get; set; } = new List<ContractEvent>();

    /// <summary>
    /// The contract's smart tags (issue #166) — the curated transaction tags this contract's saved
    /// filter resolves against. Load-bearing for the same reason <see cref="Terms"/> and
    /// <see cref="Events"/> are: <c>ContractService.Delete</c> includes it so the cascade also happens
    /// under the EF InMemory provider the fast test tiers run on, which enforces no foreign keys at
    /// all.
    /// </summary>
    public ICollection<ContractSmartTag> SmartTags { get; set; } = new List<ContractSmartTag>();

    /// <summary>The scheduled-transactions opt-in (issue #776); <c>null</c> until the contract first opts in.</summary>
    public ContractTransactionSchedule? TransactionSchedule { get; set; }
}
