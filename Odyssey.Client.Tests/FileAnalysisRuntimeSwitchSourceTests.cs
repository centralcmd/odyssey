using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// What is left of the client half of issue #439 as source checks. The menu's dependence on the live switch,
/// the disclosure fallback, the re-prompt after a <c>409 disclosure_changed</c> and the version echo are
/// rendered in <see cref="FileAnalysisRuntimeSwitchTests"/> and <see cref="FileAnalysisQueuedDialogTests"/>.
/// Two checks stay here because rendering cannot observe them:
/// <list type="bullet">
/// <item>the client-wide scan for a copy of the provider base URL (a rule over every page, not a behaviour);</item>
/// <item>focus landing on the re-prompt notice. The dialog's content is rendered by the MudBlazor dialog
/// container after the dialog's own after-render pass, so under bUnit the notice's element reference is still
/// unassigned when <c>FocusAsync</c> runs (it throws "ElementReference has not been configured correctly",
/// swallowed by the dialog's catch) and no focus call is ever recorded.</item>
/// </list>
/// </summary>
[Trait("Category", "SourceLint")]
public class FileAnalysisRuntimeSwitchSourceTests
{
    private static string DialogCodeBehind =>
        File.ReadAllText(Path.Combine(
            ClientSource.Root, "Pages", "Finance", "FileAnalysisDialog.razor.cs"));

    private static string DialogMarkup =>
        File.ReadAllText(Path.Combine(
            ClientSource.Root, "Pages", "Finance", "FileAnalysisDialog.razor"));

    /// <summary>
    /// The re-prompt's explanation receives focus, once per re-prompt, so a keyboard or screen-reader user lands
    /// on the reason rather than on a checkbox that silently reset beneath them. The element it focuses is
    /// programmatically focusable (<c>tabindex="-1"</c>) — that half is also asserted by rendering.
    /// </summary>
    [Fact]
    public void TheRepromptExplanation_IsFocused()
    {
        Assert.Contains("_disclosureChangedNeedsFocus = true", DialogCodeBehind, StringComparison.Ordinal);
        Assert.Contains("_disclosureChangedRef.FocusAsync()", DialogCodeBehind, StringComparison.Ordinal);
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
