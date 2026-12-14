using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The settle gate: a surface that submits ids produced by an inline create must wait for those
/// creates to land first.
/// </summary>
/// <remarks>
/// <para>
/// An inline "Add ‹name›" hands its picker a <b>temporary</b> id and POSTs behind it, because the
/// picker's callback cannot await. Submitting before that POST resolves sends an id no server row
/// backs. Every host therefore awaits its creator's <c>WhenSettledAsync()</c> (or, in the
/// file-analysis dialog, its own <c>WhenCreatesSettledAsync()</c>) before it builds a request.
/// </para>
/// <para>
/// What remains here is a rule over every host that maps a staged id, wherever it lives — a scan, not a
/// behaviour of one component. The file-analysis dialog's own gate (it stages through its session, not a
/// shared creator) is driven behaviourally in
/// <see cref="FileAnalysisQueuedDialogTests.Import_WaitsForEveryStagedCreate_BeforeItBuildsTheRequest"/>,
/// which holds both creates open while the import is asked for.
/// </para>
/// </remarks>
[Trait("Category", "SourceLint")]
public class StagedCreateSettleGateTests
{
    /// <summary>
    /// Anything that maps a staged id through <c>Resolve(</c> must also await the settle first —
    /// otherwise the map runs while the answer is still unknown and quietly yields null.
    /// </summary>
    [Fact]
    public void Every_host_that_resolves_a_staged_id_also_waits_for_it()
    {
        var offenders = new List<string>();
        var checkedHosts = new List<string>();

        foreach (var file in ClientSource.SourceFiles())
        {
            var text = File.ReadAllText(file);
            if (!text.Contains("Creator.Resolve(", StringComparison.Ordinal))
            {
                continue;
            }

            checkedHosts.Add(ClientSource.Relative(file));
            if (!text.Contains("WhenSettledAsync()", StringComparison.Ordinal))
            {
                offenders.Add(ClientSource.Relative(file));
            }
        }

        Assert.True(offenders.Count == 0,
            "These surfaces map a staged id without awaiting the create that produced it, so a submit "
            + "inside the round trip resolves to null and silently drops the link:\n"
            + string.Join("\n", offenders));

        Assert.True(checkedHosts.Count >= 5,
            "The lint found almost no host to check, so it proves little. Scanned: "
            + string.Join(", ", checkedHosts));
    }
}
