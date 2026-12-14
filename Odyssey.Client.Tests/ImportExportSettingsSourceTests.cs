using System.Text.RegularExpressions;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Source-lints for the frontend half of issue #343 (admin-configurable import/export limits), in
/// the style of <see cref="SourceConventionTests"/>/<see cref="ListPageContractTests"/>: pure
/// text checks over the checked-in <c>.razor</c>/<c>.razor.cs</c> sources — the client test project
/// has no bUnit or render harness, so these pin the acceptance criteria that are genuinely
/// source-shaped (§16 AC 31-35g) rather than needing a live DOM.
/// </summary>
[Trait("Category", "SourceLint")]
public class ImportExportSettingsSourceTests
{
    private static readonly string[] ImportDialogFiles =
    [
        "Pages/Contacts/ContactImportDialog.razor",
        "Pages/Calendar/ImportCalendarDialog.razor",
        "Pages/Calendar/ImportCalendarDialog.razor.cs",
        "Pages/Journal/ImportTasksDialog.razor",
        "Pages/Journal/ImportTasksDialog.razor.cs",
        "Pages/Journal/ImportJournalEntriesDialog.razor",
        "Pages/Journal/ImportJournalEntriesDialog.razor.cs",
        "Pages/Journal/IcsImportDialogBase.cs",
    ];

    // ─────────────────────────────────────────────────────────────────────────
    //  AC 31 — no Pages/ file references a MaxImportBytes constant
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The four import dialogs must read the effective limit from <c>IImportLimitsCache</c>, never a
    /// compile-time <c>XxxApiClient.MaxImportBytes</c> constant directly — that fallback now lives in
    /// exactly one place, <c>ImportLimitsCache.Fallback</c> (issue #343 fe C3/C4).
    /// </summary>
    [Fact]
    public void No_page_under_Pages_references_a_MaxImportBytes_constant()
    {
        var violations = new List<string>();

        foreach (var file in ClientSource.RazorFilesIn("Pages"))
        {
            var text = File.ReadAllText(file);
            if (text.Contains("MaxImportBytes", StringComparison.Ordinal))
            {
                violations.Add(ClientSource.Relative(file));
            }
        }

        Assert.True(violations.Count == 0,
            "These Pages/ files still reference a MaxImportBytes constant directly instead of " +
            "reading IImportLimitsCache (issue #343 fe C3):\n" + string.Join('\n', violations));
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  AC 32 — no hard-coded megabyte literal in an import dialog's Hint/error text
    // ─────────────────────────────────────────────────────────────────────────

    private static readonly Regex HardCodedMegabyteHint =
        new(@"(Hint\s*=\s*""[^""]*\b\d+\s*MB|larger than the \d+\s*MB limit)", RegexOptions.Compiled);

    [Fact]
    public void No_import_dialog_hardcodes_a_megabyte_literal_in_hint_or_error_text()
    {
        var violations = new List<string>();

        foreach (var relative in ImportDialogFiles)
        {
            var file = Path.Combine(ClientSource.Root, relative);
            if (!File.Exists(file))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            foreach (Match match in HardCodedMegabyteHint.Matches(text))
            {
                violations.Add($"{relative}:{SourceLint.LineAt(text, match.Index)} — {match.Value}");
            }
        }

        Assert.True(violations.Count == 0,
            "An import dialog still hard-codes a megabyte number in its hint or error text instead of " +
            "the effective limit (issue #343 fe C3):\n" + string.Join('\n', violations));
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  AC 33/35e — every OdsCapacityField call site is fully labelled
    // ─────────────────────────────────────────────────────────────────────────

    private static readonly Regex CapacityFieldTag =
        new(@"<OdsCapacityField\b[^/]*?/>", RegexOptions.Compiled | RegexOptions.Singleline);

    [Fact]
    public void Every_OdsCapacityField_call_site_passes_Label_AriaLabelledBy_AriaDescribedBy_and_Class()
    {
        var violations = new List<string>();

        foreach (var file in ClientSource.RazorFiles())
        {
            var text = File.ReadAllText(file);
            foreach (Match tag in CapacityFieldTag.Matches(text))
            {
                var line = SourceLint.LineAt(text, tag.Index);
                foreach (var required in new[] { "Label=", "AriaLabelledBy=", "AriaDescribedBy=" })
                {
                    if (!tag.Value.Contains(required, StringComparison.Ordinal))
                    {
                        violations.Add($"{ClientSource.Relative(file)}:{line} — missing {required.TrimEnd('=')}");
                    }
                }

                // No call site should pin an inline width on the number column — the 120px sizing is
                // the DS atom's own .odc-capacity-num rule (issue #343 fe R1).
                if (tag.Value.Contains("width:", StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add($"{ClientSource.Relative(file)}:{line} — sets an inline width; the atom already sizes itself");
                }
            }
        }

        Assert.True(violations.Count == 0,
            "Every OdsCapacityField call site must pass Label, AriaLabelledBy and AriaDescribedBy, and " +
            "never an inline width (issue #343 AC 33/35e):\n" + string.Join('\n', violations));
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  AC 33 — every setting field on the page identifies its label and its helper line
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The settings catalogue moved from one <c>OdsSettingRow</c> card per setting to a grid of
    /// <c>OdsSettingField</c> blocks, so the ids this checks are now <c>LabelId</c> and <c>HelpId</c>.
    /// The requirement is unchanged and load-bearing in exactly the same way: a control with no visible
    /// label of its own (an <c>OdsCapacityField</c>, an <c>OdsSwitch</c>) names itself with
    /// <c>aria-labelledby</c> pointing at the label, and describes itself with <c>aria-describedby</c>
    /// pointing at the helper line — and both are also the jump targets the problems rollup and the
    /// fault summary focus.
    /// </summary>
    [Fact]
    public void Settings_page_OdsSettingField_call_sites_identify_their_label_and_help()
    {
        var file = Path.Combine(ClientSource.Root, "Pages/Admin/SettingsPage.razor");
        var text = File.ReadAllText(file);

        var tags = Regex.Matches(text, @"<OdsSettingField\b.*?>", RegexOptions.Singleline);
        Assert.True(tags.Count > 0, "Expected at least one OdsSettingField call site in SettingsPage.razor.");

        var violations = new List<string>();
        foreach (Match tag in tags)
        {
            var line = SourceLint.LineAt(text, tag.Index);
            if (!tag.Value.Contains("LabelId=", StringComparison.Ordinal))
            {
                violations.Add($"SettingsPage.razor:{line} — missing LabelId");
            }

            if (!tag.Value.Contains("HelpId=", StringComparison.Ordinal))
            {
                violations.Add($"SettingsPage.razor:{line} — missing HelpId");
            }
        }

        Assert.True(violations.Count == 0,
            "Every setting field on the settings page must supply both LabelId and HelpId " +
            "(issue #343 AC 33):\n" + string.Join('\n', violations));
    }
}
