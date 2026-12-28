using System.Text.RegularExpressions;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Core.Tests.ContractSchedules;

/// <summary>
/// Every read of transactions in <c>Odyssey.Core</c> goes through <c>PostedTransactions</c> or is a reviewed exception
/// (issue #776 §8.6, criterion 33), so a new total cannot quietly count expected payments as money.
/// </summary>
[Trait("Category", "SourceLint")]
public partial class PostedTransactionsSourceLintTests
{
    /// <summary>
    /// The accesses that must see unpaid rows, or write. Each is <c>file: the line</c>; adding one is a decision that
    /// scheduled rows belong in it, so say why.
    /// </summary>
    private static readonly HashSet<string> Reviewed = new(StringComparer.Ordinal)
    {
        // The ledger itself: the list, one row, existence checks and writes.
        "TransactionService.cs: var q = context.Transactions.AsQueryable();",
        "TransactionService.cs: await context.Transactions.AnyAsync(t => t.TransactionId == transactionId, cancellationToken);",
        "TransactionService.cs: var transaction = await context.Transactions",
        "TransactionService.cs: context.Transactions.Add(transaction);",
        "TransactionService.cs: var transaction = await context.Transactions.FirstOrDefaultAsync(e => e.TransactionId == id, cancellationToken);",
        "TransactionService.cs: context.Transactions.Remove(transaction);",
        "TransactionService.cs: OwnerExists = (context, id, ct) => context.Transactions.AnyAsync(t => t.TransactionId == id, ct),",
        // The by-status breakdown reports the unpaid counts; its total takes the posted ones only.
        "TransactionService.cs: var byStatus = await context.Transactions",
        "FileAnalysisService.cs: context.Transactions.Add(transaction);",
        // Reference guards: a scheduled row holds its account, currency, tag and contact like any other.
        "AccountService.cs: if (await context.Transactions.AnyAsync(t => t.AccountId == id, cancellationToken))",
        "CurrencyService.cs: await context.Transactions.CountAsync(t => t.CurrencyCode == code, cancellationToken),",
        "TransactionTagService.cs: var appliedTo = await Context.TransactionTagLinks",
        "ContactReferenceGuard.cs: await context.Transactions",
        // The tag half of the smart-tag match; the transactions it selects are filtered.
        "ContractSmartTagTransactionService.cs: var taggedTransactionIds = context.Set<TransactionTagLink>()",
        // The scheduled rows' own writers.
        "ScheduledTransactionsJob.cs: return await context.Transactions",
        "ScheduledTransactionGenerator.cs: context.Transactions.Add(new Transaction",
        "ScheduledTransactionGenerator.cs: TransactionTagLinks =",
        // The model's answer, not the ledger.
        "ClaudeFileAnalysisProvider.cs: return rawInput.Transactions",
    };

    [Fact]
    public void Core_reads_transactions_only_through_the_posted_filter_or_a_reviewed_exception()
    {
        var found = SourceTree.Files("Odyssey.Core", "*.cs")
            .SelectMany(path => UnfilteredAccesses(File.ReadAllText(path)).Select(line => $"{Path.GetFileName(path)}: {line}"))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Empty(found.Except(Reviewed));
        Assert.Empty(Reviewed.Except(found)); // a stale entry would excuse the next line that happens to match it
    }

    [Theory]
    [InlineData("var x = await context.Transactions.SumAsync(t => t.Amount);")]
    [InlineData("var x = await db.TransactionTagLinks.CountAsync();")]
    [InlineData("var x = context.Set<Transaction>().Count();")]
    [InlineData("var x = context.Set<TransactionTagLink>().Count();")]
    [InlineData("var x = account.Transactions.Sum(t => t.Amount);")]
    [InlineData("var x = account.Transactions.AsQueryable().Sum(t => t.Amount);")]
    [InlineData("var x = context.Transactions.AsNoTracking().Where(t => t.Amount > 0);")]
    public void An_unfiltered_access_is_found(string source) => Assert.Single(UnfilteredAccesses(source));

    [Theory]
    [InlineData("var x = await context.Transactions.WherePosted().SumAsync(t => t.Amount);")]
    [InlineData("var x = context.Transactions\n    .AsNoTracking()\n    .WherePosted()\n    .Count();")]
    [InlineData("var x = context.Set<TransactionTagLink>().WherePosted().Count();")]
    [InlineData("var x = account.Transactions.AsQueryable().Where(PostedTransactions.IsPosted).Sum(t => t.Amount);")]
    [InlineData("// context.Transactions.Sum()")]
    public void A_filtered_access_passes(string source) => Assert.Empty(UnfilteredAccesses(source));

    private static IEnumerable<string> UnfilteredAccesses(string source)
    {
        var code = SourceLint.StripCommentsAndStrings(source);
        foreach (Match access in Access().Matches(code))
        {
            if (!Filtered().IsMatch(code[(access.Index + access.Length)..]))
            {
                var start = code.LastIndexOf('\n', access.Index) + 1;
                var end = code.IndexOf('\n', access.Index);
                yield return code[start..(end < 0 ? code.Length : end)].Trim();
            }
        }
    }

    // DbSet, Set<T>() and navigation access alike; an object initializer's collection member counts too.
    [GeneratedRegex(@"(\.(Transactions|TransactionTagLinks)\b|\bSet<(Transaction|TransactionTagLink)>\(\)|\bTransactionTagLinks\s*=)")]
    private static partial Regex Access();

    [GeneratedRegex(@"^(\s*\.As(NoTracking|Queryable)\(\))*\s*\.(WherePosted\(\)|Where\(PostedTransactions\.IsPosted\))")]
    private static partial Regex Filtered();
}
