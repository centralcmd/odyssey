namespace Odyssey.Dtos.Finance;

/// <summary>
/// The <c>409</c> a delete of a transaction tag in use answers: code <see cref="InUseCode"/> and one count extension
/// per blocker class (the five <c>RESTRICT</c> keys to <c>TransactionTags</c>), each <c>0</c> when that class does not
/// block. Counts only, never the blocking records: naming them would reach past <c>transactions.tags.delete</c>.
/// </summary>
public static class TransactionTagDeleteBlocked
{
    public const string InUseCode = "transaction-tag-in-use";

    /// <summary>Budget items that plan for the tag.</summary>
    public const string BudgetItemCountExtension = "budgetItemCount";

    /// <summary>Accounts that watch the tag as a smart tag.</summary>
    public const string AccountCountExtension = "accountCount";

    /// <summary>Contracts that watch the tag as a smart tag.</summary>
    public const string ContractCountExtension = "contractCount";

    /// <summary>Properties that watch the tag as a smart tag.</summary>
    public const string PropertyCountExtension = "propertyCount";

    /// <summary>Transactions that carry the tag.</summary>
    public const string TransactionCountExtension = "transactionCount";
}
