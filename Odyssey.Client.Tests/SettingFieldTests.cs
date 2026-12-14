using System.Text.RegularExpressions;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Source-lints over the System settings page's wiring of its two atoms, <c>OdsSettingField</c> and
/// <c>OdsErrorSummary</c>, and over upload hints across the client. The atoms' own contracts are rendered in
/// <see cref="SettingFieldRenderTests"/>, and the page's row wiring (problem list, percent scaling, day units, toggle
/// descriptions) in <see cref="SettingsPageRowWiringTests"/>.
/// </summary>
[Trait("Category", "SourceLint")]
public class SettingFieldTests
{
    private static string Component(string name) =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Components", name));

    private static string Page() =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Admin", "SettingsPage.razor"));

    private static string PageCodeBehind() =>
        ClientSource.CodeBehind("Pages/Admin/SettingsPage.razor.cs");

    /// <summary>
    /// The error summary announces nothing itself (rendered in <see cref="SettingFieldRenderTests"/>), so the page has
    /// to: it announces politely on a save attempt.
    /// </summary>
    [Fact]
    public void The_settings_page_carries_its_own_announcer()
    {
        Assert.Contains("<OdsLiveAnnouncer", Page(), StringComparison.Ordinal);
    }

    // ── The page-level wiring ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Each <c>RenderFragment</c> in the page's <c>@code</c> block, keyed by method name. The fragments
    /// are what actually place a control in the DOM, so enumerating them is the only way to make a claim
    /// about "every call site" that stays true when one is added.
    /// </summary>
    private static Dictionary<string, string> RenderFragments()
    {
        var page = Page();
        var code = page.IndexOf("@code {", StringComparison.Ordinal);
        Assert.True(code >= 0, "SettingsPage.razor has no @code block.");

        var fragments = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match declaration in Regex.Matches(
                     page[code..], @"private RenderFragment (?<name>\w+)\(", RegexOptions.None))
        {
            // The body runs to the next member declaration, or the end of the block.
            var from = declaration.Index;
            var next = Regex.Match(page[code..][(from + declaration.Length)..], @"\n    private \w");
            var length = next.Success ? declaration.Length + next.Index : page[code..].Length - from;
            fragments[declaration.Groups["name"].Value] = page[code..].Substring(from, length);
        }

        return fragments;
    }

    /// <summary>
    /// Inside the notched frame the sheet hides the control's own help/error node, so the field owns the
    /// message and the control is handed only a state flag. Passing the real text to both would render
    /// it twice on a tile and not at all inside a frame.
    ///
    /// <para>
    /// Enumerated rather than spot-checked (PR #449, test review). The previous form asserted the
    /// absence of one hand-written string that embedded a newline and eight spaces of indentation — so
    /// reformatting the file, or adding a control that got it wrong in a different shape, would have
    /// gone green while claiming to have checked "every control call site".
    /// </para>
    /// </summary>
    [Fact]
    public void The_field_owns_the_message_and_the_control_owns_only_the_state()
    {
        var fragments = RenderFragments();
        var controls = fragments.Where(f => f.Key.EndsWith("Control", StringComparison.Ordinal)).ToList();

        Assert.True(controls.Count >= 5,
            $"Only {controls.Count} control fragments found — the enumeration is not seeing the @code block.");

        foreach (var (name, body) in controls)
        {
            if (!body.Contains("Error=", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.True(body.Contains("Error=\"@FieldStateFor(item)\"", StringComparison.Ordinal),
                $"{name} must hand the control the state placeholder, not the message.");
            Assert.False(body.Contains("Error=\"@ErrorFor(", StringComparison.Ordinal),
                $"{name} passes the message text to the control; the field renders it, so it would double up.");
        }

        // …and the field wrapper itself carries the text.
        Assert.True(fragments.TryGetValue("FrameField", out var frame), "No FrameField fragment found.");
        Assert.Contains("Error=\"@ErrorFor(item)\"", frame, StringComparison.Ordinal);

        Assert.Contains("private string? FieldStateFor(SettingItem item) => ErrorFor(item) is null ? null : \" \";",
            PageCodeBehind(), StringComparison.Ordinal);

        // The suppression this depends on is real.
        var sheet = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "css", "odyssey-components.css"));
        Assert.Contains(".odc-sfield-ctrl .odc-field-help { display: none; }", sheet, StringComparison.Ordinal);
    }

    /// <summary>
    /// No page holds a size cap as a literal. The cap is an admin-editable runtime setting, so a typed
    /// number is a claim that goes stale silently — the user-visible half of the same defect as a
    /// hard-coded pre-check. Where the effective cap is not known, the hint omits the size clause rather
    /// than asserting a default that may not be this deployment's.
    /// </summary>
    [Fact]
    public void No_upload_hint_carries_a_hard_coded_size_cap()
    {
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(ClientSource.Root, "*.razor", SearchOption.AllDirectories))
        {
            foreach (Match hint in Regex.Matches(File.ReadAllText(file), @"Hint=""(?<value>[^""]*)"""))
            {
                if (Regex.IsMatch(hint.Groups["value"].Value, @"\d+(\s| )*MB", RegexOptions.IgnoreCase))
                {
                    offenders.Add($"{ClientSource.Relative(file)} — {hint.Groups["value"].Value}");
                }
            }
        }

        // The component's own fallback is the other half: it must not name a number either. It lives in
        // the code-behind partial, where the @code block moved when it outgrew the inline-block limit.
        var upload = Component("OdsFileUpload.razor.cs");
        var fallback = upload[upload.IndexOf("private string EffectiveHint =>", StringComparison.Ordinal)..];
        Assert.DoesNotContain("25 MB", fallback[..fallback.IndexOf(';')], StringComparison.Ordinal);

        Assert.True(offenders.Count == 0,
            "Upload hints must interpolate the effective cap, never state it as a literal:\n"
            + string.Join('\n', offenders));
    }

    // ── PR #449 review findings ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Every dropzone states this deployment's cap (PR #449, frontend review).
    ///
    /// <para>
    /// The sibling test above bans a LITERAL in the hint. This one closes the other end: a call site
    /// that passes neither <c>Hint</c> nor <c>MaxMegabytes</c> renders the fallback, which omits the
    /// size clause entirely rather than asserting a default that may not be this deployment's. Three
    /// Journal call sites regressed exactly that way when the hardcoded "25 MB" default was removed —
    /// silently, because a missing clause reads as a design choice rather than a defect.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_file_upload_call_site_states_its_cap()
    {
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(ClientSource.Root, "*.razor", SearchOption.AllDirectories))
        {
            var source = File.ReadAllText(file);
            foreach (Match use in Regex.Matches(source, @"<OdsFileUpload\b"))
            {
                var close = source.IndexOf("/>", use.Index, StringComparison.Ordinal);
                Assert.True(close > 0, $"Unterminated <OdsFileUpload> in {ClientSource.Relative(file)}.");

                var element = source[use.Index..close];
                if (!element.Contains("Hint=", StringComparison.Ordinal)
                    && !element.Contains("MaxMegabytes=", StringComparison.Ordinal))
                {
                    offenders.Add($"{ClientSource.Relative(file)}:{source[..use.Index].Count(c => c == '\n') + 1}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "Every OdsFileUpload must pass Hint or MaxMegabytes, or its hint drops the size clause:\n"
            + string.Join('\n', offenders));
    }

    /// <summary>
    /// The claim-locked dimming never composites the helper line (WCAG 1.4.3 Level AA; PR #449,
    /// accessibility review).
    ///
    /// <para>
    /// The two field shapes need different targets to mean the same thing. On the Frame shape the
    /// helper line is a SIBLING of <c>.odc-sfield-frame</c>; on the Tile shape it is a DESCENDANT of
    /// <c>.odc-sfield-tile</c>, sitting in <c>.odc-sfield-tile-main</c> beside the label. So dimming
    /// the tile greys the one sentence that says why the row is locked — the same compounding failure
    /// PR #448 fixed once already on <c>OdsSettingRow</c>. The control lives in a separate
    /// <c>.odc-sfield-tile-ctrl</c>, which is what the rule must name.
    /// </para>
    /// </summary>
    [Fact]
    public void The_locked_dimming_spares_the_tile_helper_line()
    {
        var css = Regex.Replace(
            File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Admin", "SettingsPage.razor.css")),
            @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        foreach (Match rule in Regex.Matches(css, @"(?<selectors>[^{}]+)\{(?<body>[^{}]*)\}"))
        {
            if (!Regex.IsMatch(rule.Groups["body"].Value, @"\b(opacity|filter|animation)\s*:"))
            {
                continue;
            }

            foreach (var selector in rule.Groups["selectors"].Value.Split(','))
            {
                var trimmed = selector.Trim();
                if (!trimmed.Contains(".locked", StringComparison.Ordinal))
                {
                    continue;
                }

                // The tile itself encloses the helper line; only its control column may be dimmed.
                Assert.False(
                    trimmed.EndsWith(".odc-sfield-tile", StringComparison.Ordinal)
                        || trimmed.EndsWith(".locked", StringComparison.Ordinal),
                    $"'{trimmed}' composites the tile's helper line, which must stay legible.");
            }
        }

        // And the shape the rule is supposed to have, so deleting it outright fails too.
        Assert.Contains(".odc-sfield-tile-ctrl", css, StringComparison.Ordinal);
    }

    /// <summary>
    /// A call site that sets <c>Badge</c> also names what it counts. Without this the component's
    /// fallback ("pending") silently stands in for a label the author never considered.
    /// </summary>
    [Fact]
    public void Every_badge_call_site_names_its_count()
    {
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(ClientSource.Root, "*.razor", SearchOption.AllDirectories))
        {
            var source = File.ReadAllText(file);
            foreach (Match use in Regex.Matches(source, @"<OdsButton\b"))
            {
                var close = source.IndexOf(">", use.Index, StringComparison.Ordinal);
                Assert.True(close > 0, $"Unterminated <OdsButton> in {ClientSource.Relative(file)}.");

                var element = source[use.Index..close];
                if (element.Contains("Badge=", StringComparison.Ordinal)
                    && !element.Contains("BadgeLabel=", StringComparison.Ordinal))
                {
                    offenders.Add($"{ClientSource.Relative(file)}:{source[..use.Index].Count(c => c == '\n') + 1}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "An OdsButton Badge must be paired with a BadgeLabel naming what it counts:\n"
            + string.Join('\n', offenders));
    }
}
