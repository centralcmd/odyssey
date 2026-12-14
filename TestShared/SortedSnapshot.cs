// Linked (not referenced) into the test projects that pin a vocabulary, beside SourceTree.cs, which it reads the
// committed snapshot through.

using Xunit;

namespace Odyssey.Testing;

/// <summary>
/// Pins a set of values (claim strings, setting keys) to a committed, sorted snapshot file — one value per line —
/// instead of to a count. A count fails on every legitimate addition without saying what changed; a snapshot's
/// failure names the values added and removed, and the committed diff shows the change in review.
/// </summary>
/// <remarks>
/// Lines starting with <c>#</c> are comments and blank lines are ignored. To accept a deliberate change, rerun the
/// test with <see cref="UpdateVariable"/> set to <c>1</c>: the file is rewritten in place (its comment lines kept),
/// and the rewrite is what goes in the commit. An update run always FAILS, even when nothing changed, so a job that
/// sets the variable can never turn a snapshot test green; review the diff, then re-run without it.
/// </remarks>
internal static class SortedSnapshot
{
    public const string UpdateVariable = "ODYSSEY_UPDATE_SNAPSHOTS";

    /// <summary>
    /// Asserts that <paramref name="actual"/>, sorted ordinally, equals the snapshot at the repository-relative
    /// <paramref name="snapshotPath"/>.
    /// </summary>
    public static void AssertMatches(IEnumerable<string> actual, params string[] snapshotPath)
    {
        var path = SourceTree.File(snapshotPath);
        var sorted = actual.Order(StringComparer.Ordinal).ToArray();
        var lines = File.Exists(path) ? File.ReadAllLines(path) : [];

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            var header = lines.Where(line => line.StartsWith('#'));
            File.WriteAllLines(path, header.Concat(sorted));
            Assert.Fail($"{string.Join('/', snapshotPath)}: snapshot rewritten ({UpdateVariable}=1); review the diff and re-run without it.");
        }

        var expected = lines.Where(line => line.Length > 0 && !line.StartsWith('#')).ToArray();
        if (expected.SequenceEqual(sorted, StringComparer.Ordinal))
        {
            return;
        }

        var added = sorted.Except(expected, StringComparer.Ordinal).ToArray();
        var removed = expected.Except(sorted, StringComparer.Ordinal).ToArray();
        var relative = string.Join('/', snapshotPath);
        Assert.Fail(
            $"{relative} no longer matches ({sorted.Length} values now, {expected.Length} in the snapshot).\n"
            + $"  Added:   {(added.Length == 0 ? "(none)" : string.Join(", ", added))}\n"
            + $"  Removed: {(removed.Length == 0 ? "(none)" : string.Join(", ", removed))}\n"
            + (added.Length == 0 && removed.Length == 0 ? "  The same values occur a different number of times.\n" : "")
            + $"If the change is deliberate, rerun with {UpdateVariable}=1 and commit the rewritten file.");
    }
}
