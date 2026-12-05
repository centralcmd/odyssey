using System.Globalization;
using System.Text.Json;
using Odyssey.ApiClient;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>
/// The transaction-tag family's reader for <c>OdsTagAdmin.DeleteBlockedClauses</c> (Odyssey Design System ·
/// TransactionTags.jsx · <c>blockers</c>): one clause per blocker class the <c>409 transaction-tag-in-use</c> counts.
/// </summary>
public static class TransactionTagVisuals
{
    /// <summary>
    /// The blocked dialog's clauses, in the server's blocker order: budget items, accounts, contracts, properties,
    /// transactions. A class whose count is missing, not a whole number or not positive adds no clause; <c>null</c>
    /// for any other problem, or one with no clause at all, so the delete falls back to the toast.
    /// </summary>
    public static IReadOnlyList<string>? TagDeleteBlockedClauses(ApiProblem problem)
    {
        if (problem.Code != TransactionTagDeleteBlocked.InUseCode || problem.Extensions is null)
        {
            return null;
        }

        var clauses = new List<string>();

        if (Count(problem, TransactionTagDeleteBlocked.BudgetItemCountExtension) is { } items)
        {
            clauses.Add(items == 1
                ? "1 budget item plans for this tag."
                : $"{N(items)} budget items plan for this tag.");
        }

        if (Count(problem, TransactionTagDeleteBlocked.AccountCountExtension) is { } accounts)
        {
            clauses.Add($"This tag is a smart tag on {N(accounts)} account{(accounts == 1 ? "" : "s")}. Remove it there first.");
        }

        if (Count(problem, TransactionTagDeleteBlocked.ContractCountExtension) is { } contracts)
        {
            clauses.Add($"This tag is a smart tag on {N(contracts)} contract{(contracts == 1 ? "" : "s")}.");
        }

        if (Count(problem, TransactionTagDeleteBlocked.PropertyCountExtension) is { } properties)
        {
            clauses.Add($"This tag is a smart tag on {N(properties)} propert{(properties == 1 ? "y" : "ies")}. Remove it there first.");
        }

        if (Count(problem, TransactionTagDeleteBlocked.TransactionCountExtension) is { } transactions)
        {
            clauses.Add($"This tag is used on {N(transactions)} transaction{(transactions == 1 ? "" : "s")}. Remove it from those transactions first.");
        }

        return clauses.Count == 0 ? null : clauses;
    }

    private static int? Count(ApiProblem problem, string key) =>
        problem.Extensions!.TryGetValue(key, out var element)
        && element.ValueKind == JsonValueKind.Number
        && element.TryGetInt32(out var n)
        && n > 0
            ? n
            : null;

    private static string N(int n) => n.ToString(CultureInfo.CurrentCulture);
}
