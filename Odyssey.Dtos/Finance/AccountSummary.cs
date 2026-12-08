namespace Odyssey.Dtos.Finance;

/// <summary>Account counts bucketed by derived status (issue #372). Status is derived from the
/// <c>Archived</c>/<c>Closed</c> columns: archived wins over closed, closed over open.</summary>
public sealed record AccountStatusCounts
{
    public int Open { get; set; }

    public int Closed { get; set; }

    public int Archived { get; set; }
}

/// <summary>A typed count used by the account summary rollup (mirrors <c>ContractTypeCount</c>).</summary>
public sealed record AccountTypeCount
{
    public AccountType Type { get; set; }

    public int Count { get; set; }
}

/// <summary>
/// Summary rollup for the accounts page header (issue #372): counts by status and type and the combined
/// value. Replaces the page's former whole-table fetch — every figure here is computed server-side from a
/// lean projection. It carries no per-account allocation: the asset/liability donuts live on the
/// Dashboard alone and read <see cref="AccountTotals.Allocations"/>, converted into one currency.
/// </summary>
/// <remarks>
/// Archived accounts are counted in <see cref="CountsByStatus"/> but excluded from
/// <see cref="CountsByType"/> and <see cref="CombinedValue"/> — closed accounts still count toward
/// both, matching the page's long-standing balance rule. <see cref="CombinedValue"/> is a naive
/// cross-currency sum (no FX on this path).
/// </remarks>
public sealed record AccountSummary
{
    public int TotalAccounts { get; set; }

    public required AccountStatusCounts CountsByStatus { get; set; }

    /// <summary>Per-type counts over the live (non-archived) set — the "By type" breakdown tile.</summary>
    public List<AccountTypeCount> CountsByType { get; set; } = new();

    /// <summary>Combined effective value across non-archived accounts (assets plus liabilities).</summary>
    public decimal CombinedValue { get; set; }
}
