namespace Odyssey.Dtos.Finance;

/// <summary>
/// Which transaction statuses are real money, and what an unpaid row's status is (issue #776). The server's totals
/// filter and the client's status requests name this declaration.
/// </summary>
/// <remarks>
/// <see cref="Posted"/> is a positive list on purpose: a status added later counts in no total until someone decides
/// that it does.
/// </remarks>
public static class TransactionStatusRules
{
    /// <summary>The <c>400</c> code for a caller assigning <c>Scheduled</c> or <c>Overdue</c> to a new or real transaction.</summary>
    public const string ReservedCode = "transaction_status_reserved";

    /// <summary>The statuses of a real transaction, the only ones any figure or count includes.</summary>
    public static readonly IReadOnlyList<TransactionStatus> Posted =
        [TransactionStatus.New, TransactionStatus.Approved, TransactionStatus.Flagged];

    public static bool IsPosted(TransactionStatus status) => Posted.Contains(status);

    /// <summary>An expected payment: created by a contract, not yet real.</summary>
    public static bool IsUnpaid(TransactionStatus status) =>
        status is TransactionStatus.Scheduled or TransactionStatus.Overdue;

    /// <summary>
    /// The status an unpaid row dated <paramref name="timeStamp"/> has: <c>Overdue</c> once its date is before
    /// <paramref name="todayUtc"/> (a UTC midnight).
    /// </summary>
    public static TransactionStatus UnpaidStatusFor(DateTime timeStamp, DateTime todayUtc) =>
        timeStamp < todayUtc ? TransactionStatus.Overdue : TransactionStatus.Scheduled;
}
