using System.Net;
using Odyssey.Dtos.Finance;

namespace Odyssey.Core.Finance;

/// <summary>
/// A delete of a transaction tag that something still references: <c>409</c> with code
/// <see cref="TransactionTagDeleteBlocked.InUseCode"/>, one count per blocker class in the extensions, and the
/// explaining clauses joined into the message for callers that read only the detail.
/// </summary>
public sealed class TransactionTagInUseException(
    string message,
    int budgetItemCount,
    int accountCount,
    int contractCount,
    int propertyCount,
    int transactionCount) : DomainException(message)
{
    public int BudgetItemCount { get; } = budgetItemCount;

    public int AccountCount { get; } = accountCount;

    public int ContractCount { get; } = contractCount;

    public int PropertyCount { get; } = propertyCount;

    public int TransactionCount { get; } = transactionCount;

    public override int StatusCode => (int)HttpStatusCode.Conflict;

    public override string? Code => TransactionTagDeleteBlocked.InUseCode;

    public override IReadOnlyDictionary<string, object?>? Extensions =>
        new Dictionary<string, object?>
        {
            [TransactionTagDeleteBlocked.BudgetItemCountExtension] = BudgetItemCount,
            [TransactionTagDeleteBlocked.AccountCountExtension] = AccountCount,
            [TransactionTagDeleteBlocked.ContractCountExtension] = ContractCount,
            [TransactionTagDeleteBlocked.PropertyCountExtension] = PropertyCount,
            [TransactionTagDeleteBlocked.TransactionCountExtension] = TransactionCount,
        };
}
