using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Source-lints for the consent-gate half of issue #421 Wave 1 (AC 20): no page re-hardcodes a processor fact. What
/// the panel renders, the composed consent sentence and the cache's fallback are pinned by rendering, in
/// <see cref="FileAnalysisConsentPanelTests"/>.
///
/// <para>
/// These exist because the defect they guard against was not a bug in logic, it was a <em>duplicate</em>:
/// the four processor facts lived on the server AND as compile-time constants in the client, and had
/// silently drifted until the consent gate named a model the server did not use. A lint is the only
/// thing that stops that reappearing, since both copies compile fine.
/// </para>
///
/// <para>
/// Scoped to <c>.razor</c> files under <c>Pages/</c> on purpose. The last-resort copy legitimately
/// still exists in <c>Services/FileAnalysisDisclosureCache.Fallback</c> — a failed fetch must render
/// something complete rather than a blank disclosure — and that is exactly where it belongs.
/// </para>
/// </summary>
[Trait("Category", "SourceLint")]
public class FileAnalysisDisclosureSourceTests
{
    /// <summary>The four values that must never be re-hardcoded in a page.</summary>
    private static readonly string[] DisclosureLiterals =
    [
        "Anthropic",
        "United States",
        "Consent · GDPR Art. 6(1)(a)",
        "anthropic.com/legal/privacy",
    ];

    /// <summary>
    /// The specific defect this wave fixes: the panel hardcoded a model name in prose while
    /// <c>appsettings.json</c> configured a different one. Any <c>claude-*</c> literal in a page is that
    /// bug returning.
    /// </summary>
    [Fact]
    public void No_page_hardcodes_a_model_name()
    {
        var violations = new List<string>();

        foreach (var file in ClientSource.RazorFilesIn("Pages"))
        {
            var text = File.ReadAllText(file);
            var index = text.IndexOf("claude-", StringComparison.OrdinalIgnoreCase);
            while (index >= 0)
            {
                // A mention inside a comment documents the fix; only rendered markup is the defect.
                // Razor block comments span lines, so this cannot be decided line-locally.
                if (!IsInComment(text, index))
                {
                    var line = LineContaining(text, index);
                    violations.Add($"{ClientSource.Relative(file)}:{SourceLint.LineAt(text, index)} — {line.Trim()}");
                }

                index = text.IndexOf("claude-", index + 1, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.True(violations.Count == 0,
            "A model name must come from GET /api/file-analysis/disclosure, never a literal — that is "
            + "the drift issue #421 Wave 1 fixes: " + string.Join("; ", violations));
    }

    /// <summary>
    /// Neither in an interpolation nor <strong>in prose</strong>. The prose case is the one the first
    /// draft of this lint missed: the panel read "Anthropic retains the data…" as a literal sentence, so
    /// a changed processor would have produced a gate naming two different processors.
    /// </summary>
    [Fact]
    public void No_page_hardcodes_a_disclosure_value()
    {
        var violations = new List<string>();

        foreach (var file in ClientSource.RazorFilesIn("Pages"))
        {
            var text = File.ReadAllText(file);
            foreach (var literal in DisclosureLiterals)
            {
                var index = text.IndexOf(literal, StringComparison.Ordinal);
                while (index >= 0)
                {
                    if (!IsInComment(text, index))
                    {
                        violations.Add($"{ClientSource.Relative(file)}:{SourceLint.LineAt(text, index)} — '{literal}'");
                    }

                    index = text.IndexOf(literal, index + 1, StringComparison.Ordinal);
                }
            }
        }

        Assert.True(violations.Count == 0,
            "Disclosure values must come from the server, in prose as well as in interpolations: "
            + string.Join("; ", violations));
    }

    /// <summary>
    /// Whether <paramref name="index"/> sits inside a comment of any kind. Block-aware on purpose: a
    /// multi-line <c>@* … *@</c> explaining this very fix would otherwise trip the lint on its own
    /// continuation lines, which is how a lint gets weakened to shut it up. The shared stripper blanks
    /// a comment in place, so a matched (non-blank) character that changed was inside one.
    /// </summary>
    private static bool IsInComment(string text, int index) =>
        SourceLint.StripComments(text)[index] != text[index];

    private static string LineContaining(string text, int index)
    {
        var start = text.LastIndexOf('\n', Math.Min(index, text.Length - 1)) + 1;
        var end = text.IndexOf('\n', index);
        return end < 0 ? text[start..] : text[start..end];
    }
}
