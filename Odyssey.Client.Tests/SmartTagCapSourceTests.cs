using System.Text.RegularExpressions;
using Odyssey.Client.Services;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Source-lints for the per-account smart-tag cap (issue #434 key 15), joining the upload-cap lints in
/// <see cref="UploadCapSourceTests"/>.
///
/// <para>
/// <c>AccountSmartTagsSection</c> held the cap as <c>private const int MaxTags = 20</c>, mirroring a
/// server constant. Once the server value became admin-editable that mirror was the defect class
/// <c>CLAUDE.md</c> names outright: lowering the setting would let a user add tags the server then
/// refused, and raising it would be unusable because the local pre-check still stopped at 20.
/// </para>
///
/// <para>
/// Lints rather than reflection tests, for the same reason as the upload ones: the defect is a literal
/// in source. A page that reintroduces its own constant compiles, passes every behavioural test, and
/// simply stops honouring the administrator's value. What the section does with the live cap is rendered in
/// <see cref="SmartTagCapTests"/> and <see cref="ContractSmartTagSurfaceTests"/>.
/// </para>
/// </summary>
[Trait("Category", "SourceLint")]
public class SmartTagCapSourceTests
{
    /// <summary>
    /// Scoped to <c>Pages/</c>, matching both existing cap lints. Scoping to "any client file" would flag
    /// <see cref="AccountLimitsCache.Fallback"/> — the ONE place the number legitimately appears — which
    /// is a false positive that trains people to weaken the test.
    /// </summary>
    private static IEnumerable<(string File, string Text)> SmartTagPages() =>
        ClientSource.RazorFilesIn("Pages")
            .Select(file => (File: file, Text: File.ReadAllText(file)))
            .Where(pair => pair.Text.Contains("SmartTag", StringComparison.Ordinal));

    [Fact]
    public void No_page_declares_its_own_smart_tag_cap_constant()
    {
        var offenders = new List<string>();

        foreach (var (file, text) in SmartTagPages())
        {
            foreach (Match match in Regex.Matches(
                SourceLint.StripComments(text), @"const\s+int\s+Max(Tags|SmartTags)\w*\s*="))
            {
                offenders.Add($"{ClientSource.Relative(file)}:{SourceLint.LineAt(text, match.Index)}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Pages holding their own smart-tag cap constant — it must come from IAccountLimitsCache, or "
            + "an administrator's change reaches the server and not the pre-check: "
            + string.Join(", ", offenders));
    }

    /// <summary>
    /// A hardcoded cap number in a smart-tag page's user-visible text. The message must name the number
    /// actually in force, or it goes stale the moment an administrator changes the setting — and the old
    /// text named no number at all, which left the user guessing what the limit was.
    /// </summary>
    [Fact]
    public void No_page_states_a_literal_smart_tag_limit()
    {
        var offenders = new List<string>();

        foreach (var (file, text) in SmartTagPages())
        {
            foreach (Match match in Regex.Matches(
                SourceLint.StripComments(text), @"[Tt]ag limit[^<@\r\n]*\b\d+\b"))
            {
                offenders.Add($"{ClientSource.Relative(file)}:{SourceLint.LineAt(text, match.Index)} ('{match.Value}')");
            }
        }

        Assert.True(offenders.Count == 0,
            "Smart-tag pages stating a literal cap — interpolate the effective one instead: "
            + string.Join(", ", offenders));
    }
}
