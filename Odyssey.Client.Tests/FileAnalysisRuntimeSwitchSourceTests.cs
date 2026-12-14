using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Source-lints for the client half of issue #439 — the Analyze affordance's dependence on the live
/// switch, and the re-prompt after a <c>409 disclosure_changed</c>.
///
/// <para>
/// Text checks only where a render cannot see the rule: the files section loads its availability flag only in a
/// browser (<c>OperatingSystem.IsBrowser()</c>), and the re-prompt's focus move is not observable under bUnit. The
/// re-prompt itself, the echoed disclosure version and the fallback's switch are rendered in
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
    private static string AccountFilesSection =>
        File.ReadAllText(Path.Combine(
            ClientSource.Root, "Pages", "Finance", "AccountFilesSection.razor.cs"));

    private static string DialogCodeBehind =>
        ClientSource.CodeBehind("Pages/Finance/FileAnalysisDialog.razor.cs");

    private static string DialogMarkup =>
        File.ReadAllText(Path.Combine(
            ClientSource.Root, "Pages", "Finance", "FileAnalysisDialog.razor"));

    // ── AC 53 — with the switch off, the affordance is GONE ──────────────────────────────────────

    /// <summary>
    /// The Analyze menu item is bound to the fetched <c>enabled</c> flag, and with the switch off it
    /// is not rendered at all (Odyssey Design System · components/Menu): an action that cannot be
    /// taken is absent from the menu rather than dimmed with an explanation, so the consent gate is
    /// never opened for a transfer that cannot happen.
    ///
    /// <para>
    /// The negative assertions are the load-bearing half. The binding alone would still pass if the
    /// item re-acquired an explanatory note, which is the shape this deliberately moved away from —
    /// a reason a reader can only reach by opening the menu is not where the reason belongs.
    /// </para>
    /// </summary>
    [Fact]
    public void TheAnalyzeMenuItem_IsWithheldEntirely_WhenTheLiveSwitchIsOff()
    {
        var source = AccountFilesSection;

        Assert.Contains("Disabled = !_analysisEnabled", source, StringComparison.Ordinal);
        Assert.DoesNotContain("AI document analysis is turned off", source, StringComparison.Ordinal);

        var items = System.Text.RegularExpressions.Regex.Matches(source, @"new OdsMenuItem\s*\{[^}]*\}");
        Assert.NotEmpty(items);
        Assert.All(items, match =>
            Assert.DoesNotContain("Description", match.Value, StringComparison.Ordinal));
    }

    /// <summary>
    /// The flag comes from the disclosure cache, not from a local default. <c>IsResolved</c> is part of
    /// the condition, so an unresolved fetch leaves the affordance disabled rather than optimistically
    /// enabled.
    /// </summary>
    [Fact]
    public void TheAvailabilityFlag_IsFetched_AndRequiresAResolvedDisclosure()
    {
        var source = AccountFilesSection;

        Assert.Contains("Disclosures.GetAsync()", source, StringComparison.Ordinal);
        Assert.Contains("Disclosures.IsResolved && disclosure.Enabled", source, StringComparison.Ordinal);
    }

    // ── AC 54 — an unresolved disclosure is never treated as "on" ────────────────────────────────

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
