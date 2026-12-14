using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Admin;
using Odyssey.Dtos.Application;
using Xunit;
using static Odyssey.Client.Tests.SettingsPageHarness;

namespace Odyssey.Client.Tests;

/// <summary>
/// The source-reading half of <see cref="SettingFieldTests"/>: the sweeps over every call site, the
/// stylesheet rules, and the one check that pairs a render with the component stylesheet. Kept apart
/// so filtering out <c>Category=SourceLint</c> still runs every render test.
/// </summary>
[Trait("Category", "SourceLint")]
public class SettingFieldSourceLintTests
{
    private const string PercentKey = "fileAnalysisMatchAutoLinkThreshold";

    private const string FeedsKey = "newsMaxFeeds";

    private static string Component(string name) =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Components", name));

    /// <summary>The System settings page over a valid DTO, rendered for an administrator.</summary>
    private static IRenderedComponent<SettingsPage> RenderPage(BunitContext ctx) => ctx.Render<SettingsPage>();

    /// <summary>
    /// Inside the notched frame the sheet hides the control's own help/error node, so the field owns the
    /// message and the control is handed only a state flag. Passing the real text to both would render
    /// it twice on a tile and not at all inside a frame.
    /// </summary>
    [Fact]
    public async Task The_field_owns_the_message_and_the_control_owns_only_the_state()
    {
        await using var ctx = NewPageContext(SettingsClient(ValidDto()).Object);
        var page = RenderPage(ctx);

        foreach (var key in new[] { FeedsKey, PercentKey })
        {
            page.Find($"#ss-in-{key}").Input("0");
            var field = page.Find($"#ss-in-{key}").Closest(".odc-sfield")!;

            var message = field.QuerySelector(".odc-sfield-err")!.TextContent.Trim();
            Assert.StartsWith("Must be between", message, StringComparison.Ordinal);
            // The control is marked invalid, but its own help/error line never carries the message.
            Assert.All(field.QuerySelectorAll(".odc-sfield-ctrl *"),
                element => Assert.DoesNotContain(message, element.TextContent, StringComparison.Ordinal));
        }

        // The suppression the state-only error depends on is real.
        var sheet = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "css", "odyssey-components.css"));
        Assert.Contains(".odc-sfield-ctrl .odc-field-help { display: none; }", sheet, StringComparison.Ordinal);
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
    /// <c>.odc-sfield-tile-ctrl</c>, which is what the rule must name. bUnit applies no CSS, so this
    /// one reads the stylesheet.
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
                if (Regex.IsMatch(hint.Groups["value"].Value, @"\d+(\s| )*MB", RegexOptions.IgnoreCase))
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
