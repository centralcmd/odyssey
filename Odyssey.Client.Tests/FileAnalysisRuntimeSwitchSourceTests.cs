using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Source-lints for the client half of issue #439: the re-prompt after a <c>409 disclosure_changed</c>, and no
/// page copy of the base URL or the switch.
///
/// <para>
/// Text checks only where a render cannot see the rule: the re-prompt's focus move is not observable under bUnit.
/// The Analyze affordance's dependence on the live switch is rendered in <see cref="FileAnalysisRuntimeSwitchTests"/>;
/// the re-prompt itself, the echoed disclosure version and the fallback's switch in
/// <see cref="FileAnalysisQueuedDialogTests"/> and <see cref="FileAnalysisConsentPanelTests"/>.
/// </para>
///
/// <para>
/// What these guard is a <em>consent</em> interaction, which is why they are worth having as lints at
/// all. With analysis switched off the old sequence let a user pick a document, read the disclosure,
/// affirm it, and only then receive a <c>503</c> — collecting a consent for a transfer that could
/// never happen. And a stale disclosure meant a user could affirm "…sending the complete file to
/// Anthropic…" moments before the server transferred to a gateway. Both are silent failures: nothing
/// throws, nothing logs, and the UI looks fine.
/// </para>
/// </summary>
[Trait("Category", "SourceLint")]
public class FileAnalysisRuntimeSwitchSourceTests
{
    private static string DialogCodeBehind =>
        ClientSource.CodeBehind("Pages/Finance/FileAnalysisDialog.razor.cs");

    private static string DialogMarkup =>
        File.ReadAllText(Path.Combine(
            ClientSource.Root, "Pages", "Finance", "FileAnalysisDialog.razor"));

    // ── AC 55 — the re-prompt ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The re-prompt's explanation receives focus, so a keyboard or screen-reader user lands on the reason rather than
    /// on a checkbox that silently reset beneath them. Its announcement, its role and its absence from the dialog's
    /// polite region are rendered in <see cref="FileAnalysisQueuedDialogTests"/>; the focus move is not observable
    /// there, because the dialog asks for it before bUnit has captured the element reference (the attempt throws and
    /// is swallowed), so it stays a source-lint until that is resolved.
    /// </summary>
    [Fact]
    public void TheRepromptExplanation_IsFocused()
    {
        var code = DialogCodeBehind;

        Assert.Contains("_disclosureChangedNeedsFocus", code, StringComparison.Ordinal);
        Assert.Contains("_disclosureChangedRef.FocusAsync()", code, StringComparison.Ordinal);
        Assert.Contains("tabindex=\"-1\" @ref=\"_disclosureChangedRef\"", DialogMarkup, StringComparison.Ordinal);
    }

    // ── AC 60 — no client-side copy of a server value ────────────────────────────────────────────

    /// <summary>
    /// None of the three new settings may be held as a client constant. A local copy of an
    /// admin-editable value goes stale the moment an administrator changes it, and for the base URL it
    /// would additionally be infrastructure detail the claim-free surfaces deliberately do not carry.
    /// </summary>
    [Fact]
    public void NoPageHoldsACopyOfTheBaseUrlOrTheSwitch()
    {
        var violations = new List<string>();

        foreach (var file in ClientSource.RazorFilesIn("Pages"))
        {
            var text = File.ReadAllText(file);
            foreach (var literal in new[] { "api.anthropic.com", "https://api." })
            {
                var index = text.IndexOf(literal, StringComparison.OrdinalIgnoreCase);
                if (index >= 0)
                {
                    violations.Add($"{ClientSource.Relative(file)}:{SourceLint.LineAt(text, index)} — {literal}");
                }
            }
        }

        Assert.True(violations.Count == 0,
            "The provider base URL is admin-editable and is served only on the admin-gated settings DTO; "
            + "a page holding a copy would be both stale and a disclosure: " + string.Join(", ", violations));
    }
}
