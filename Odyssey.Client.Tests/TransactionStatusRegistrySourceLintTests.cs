using System.Text.RegularExpressions;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// One registry says how a transaction status looks (issue #777 §4). The row, the filter, the overview tile, the detail
/// panel and the dialog each had their own copy, and a copy that misses a status shows it as New.
/// </summary>
[Trait("Category", "SourceLint")]
public class TransactionStatusRegistrySourceLintTests
{
    private const string Registry = "TransactionStatusVisuals.cs";

    // A switch arm or a dictionary entry that gives a status a word, a tone or an icon.
    private static readonly Regex Mapping = new(
        @"TransactionStatus\.(New|Approved|Flagged|Scheduled|Overdue)\]?\s*(=>|=)\s*(\(?""|OdsChipTone\.|new\b)", RegexOptions.Compiled);

    [Fact]
    public void No_other_file_maps_a_status_to_a_look()
    {
        var offenders = Directory.EnumerateFiles(ClientSource.Root, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && Path.GetFileName(f) != Registry)
            .Where(f => Mapping.IsMatch(SourceLint.StripComments(File.ReadAllText(f))))
            .Select(ClientSource.Relative)
            .ToList();

        Assert.True(offenders.Count == 0, $"Use {Registry} instead of a second status mapping:\n  " + string.Join("\n  ", offenders));
    }

    [Fact]
    public void Every_status_has_its_own_word_and_icon()
    {
        var all = Enum.GetValues<TransactionStatus>();

        Assert.Equal(all.Order(), TransactionStatusVisuals.Order.Order());
        Assert.Equal(all.Length, all.Select(s => TransactionStatusVisuals.Info(s).Label).Distinct().Count());
        Assert.Equal(all.Length, all.Select(s => TransactionStatusVisuals.Info(s).Icon).Distinct().Count());
        Assert.All(all, s => Assert.Equal(s.ToString(), TransactionStatusVisuals.Info(s).Label));
    }
}
