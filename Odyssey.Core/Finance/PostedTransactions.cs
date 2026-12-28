using System.Linq.Expressions;
using Odyssey.Context;
using Odyssey.Dtos.Finance;

namespace Odyssey.Core.Finance;

/// <summary>
/// The query form of <see cref="TransactionStatusRules.Posted"/> (issue #776 §8.6): the one filter every balance, budget,
/// report and transaction count goes through, so an expected payment never counts as money.
/// <c>PostedTransactionsSourceLintTests</c> fails on a read that skips it without being on its reviewed list.
/// </summary>
public static class PostedTransactions
{
    /// <summary>For a navigation inside a projection: <c>a.Transactions.AsQueryable().Where(PostedTransactions.IsPosted)</c>.</summary>
    public static readonly Expression<Func<Transaction, bool>> IsPosted = Build<Transaction>(transaction => transaction.Status);

    private static readonly Expression<Func<TransactionTagLink, bool>> IsPostedLink =
        Build<TransactionTagLink>(link => link.Transaction!.Status);

    public static IQueryable<Transaction> WherePosted(this IQueryable<Transaction> transactions) => transactions.Where(IsPosted);

    /// <summary>The links whose transaction is posted.</summary>
    public static IQueryable<TransactionTagLink> WherePosted(this IQueryable<TransactionTagLink> links) => links.Where(IsPostedLink);

    // Built from the shared list as literals, not as a captured collection: the predicate then translates to a constant
    // IN (…), which the (AccountId, TimeStamp, Amount, Status) index can answer.
    private static Expression<Func<T, bool>> Build<T>(Expression<Func<T, TransactionStatus>> status) =>
        Expression.Lambda<Func<T, bool>>(
            TransactionStatusRules.Posted
                .Select(posted => (Expression)Expression.Equal(status.Body, Expression.Constant(posted)))
                .Aggregate(Expression.OrElse),
            status.Parameters);
}
