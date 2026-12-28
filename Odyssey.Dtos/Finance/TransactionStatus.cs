namespace Odyssey.Dtos.Finance;

/// <summary>Stored as an <c>int</c>, so the ordinals are a persistence contract and never renumbered.</summary>
public enum TransactionStatus
{
    New = 0,
    Approved = 1,
    Flagged = 2,

    /// <summary>An expected payment a contract created ahead of time (issue #776). Assigned only by the server.</summary>
    Scheduled = 3,

    /// <summary>A scheduled payment whose date has passed unresolved (issue #776). Assigned only by the server.</summary>
    Overdue = 4,
}
