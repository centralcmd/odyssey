using System.Globalization;
using System.Text.RegularExpressions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Client.Pages;
using Odyssey.Dtos.Application;
using Odyssey.Testing;
using Xunit;
using static Odyssey.Client.Tests.SettingsPageHarness;

namespace Odyssey.Client.Tests;

/// <summary>
/// The accessibility contract of the non-blocking advisory (issue #434 §3), and the contrast of the two
/// colours that decided its treatment.
///
/// <para>
/// The treatment is <c>.odc-setting-advisory</c>, structured like <c>.alert.warning</c> so it reads as
/// the same family, but with two deliberate departures — each one a contrast failure in the thing it
/// departs from. <c>.alert.warning</c> tints the whole container and only <c>.alert-body</c> returns to
/// text-primary, so the word "Advisory" outside the body would inherit the amber accent and miss 4.5:1;
/// and <c>.ss-grpnote</c>'s icon carries <c>opacity: 0.8</c>, which lands its glyph under 3:1. Both are
/// asserted here rather than left as prose, because a later colour tweak should fail a test rather than
/// ship.
/// </para>
/// </summary>
[Trait("Category", "SourceLint")]
public class SettingAdvisoryTests
{
    private const string AdvisedKey = "calendarIcsMaxImportMegabytes";

    private const string Warning = "Above 1 GB the whole upload is buffered to the API's temporary disk.";

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }

    private static IRenderedComponent<OdsSettingRow> Row(BunitContext ctx, bool footer, bool control) =>
        ctx.Render<OdsSettingRow>(p =>
        {
            p.Add(c => c.Icon, "mail")
                .Add(c => c.Title, "Correspondence address")
                .Add(c => c.Desc, "Where replies go.")
                .Add(c => c.AdvisoryId, "adv")
                .Add(c => c.Advisory, "This address has never received mail.");
            if (footer)
            {
                p.Add(c => c.Footer, "<input id=\"footer-ctl\" />");
            }

            if (control)
            {
                p.AddChildContent("<input id=\"row-ctl\" />");
            }
        });

    /// <summary>The System settings page with the server's advisory on <see cref="AdvisedKey"/>.</summary>
    private static (BunitContext Context, IRenderedComponent<Settings> Page) AdvisedPage()
    {
        var dto = ValidDto();
        dto.CalendarIcsMaxImportMegabytes = 4096;
        dto.Warnings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(SystemSettingsUpdate.CalendarIcsMaxImportMegabytes)] = Warning,
        };
        var ctx = NewPageContext(SettingsClient(dto).Object);
        return (ctx, ctx.Render<Settings>());
    }

    private static string ComponentCss() =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Components", "OdsSettingRow.razor.css"));

    /// <summary>
    /// The same stylesheet with <c>/* … */</c> comments stripped — the note explaining WHY the icon is at
    /// full opacity necessarily contains the word "opacity".
    /// </summary>
    private static string DeclaredCss() =>
        Regex.Replace(ComponentCss(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    // ── Structure and semantics ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// The advisory renders in its OWN slot, after both <c>ChildContent</c> and <c>Footer</c> and
    /// independent of either. That is the point: the two existing slots are strictly either/or, and the
    /// one row the correspondence heuristic targets is a <c>Text</c> row that already occupies
    /// <c>Footer</c>.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task The_advisory_is_a_third_independent_slot(bool footer, bool control)
    {
        await using var ctx = NewContext();
        var row = Row(ctx, footer, control);

        var advisory = row.Find(".odc-setting-advisory");
        Assert.Contains("This address has never received mail.", advisory.TextContent, StringComparison.Ordinal);
        Assert.Equal(footer, row.FindAll("#footer-ctl").Count == 1);
        Assert.Equal(control, row.FindAll("#row-ctl").Count == 1);

        // Rendered AFTER the footer, so an advisory and a footer control coexist on one row.
        if (footer)
        {
            var nodes = row.FindAll(".odc-setting-footer, .odc-setting-advisory").Select(e => e.ClassName).ToList();
            Assert.Equal(["odc-setting-footer", "odc-setting-advisory"], nodes);
        }
    }

    /// <summary>
    /// Meaning as TEXT, never colour or icon alone (WCAG 1.1.1 / 1.3.3 / 1.4.1): the literal word
    /// "Advisory" precedes the message and the icon is <c>aria-hidden</c>. This is also what makes it
    /// distinguishable from a field error by more than hue — a different icon and a different prefix.
    /// </summary>
    [Fact]
    public async Task The_advisory_states_its_meaning_in_text_with_a_hidden_icon()
    {
        await using var ctx = NewContext();
        var advisory = Row(ctx, footer: true, control: false).Find("#adv");

        Assert.Equal("Advisory", advisory.QuerySelector("strong")!.TextContent);
        Assert.StartsWith("Advisory", advisory.QuerySelector(".odc-setting-advisory-body")!.TextContent.Trim(), StringComparison.Ordinal);
        var icon = advisory.QuerySelector(".material-icons")!;
        Assert.Equal("true", icon.GetAttribute("aria-hidden"));

        // A different glyph from the error path's error_outline.
        Assert.Equal("info_outline", icon.TextContent);
    }

    /// <summary>
    /// An advisory is not a validation error. It must never set <c>aria-invalid</c>, and it must not be a
    /// live region of its own — a live region inserted into the DOM at the same time as its content is
    /// frequently not announced at all, and <c>role="alert"</c> stays reserved for the field-error path
    /// because an advisory must not interrupt.
    /// </summary>
    [Fact]
    public async Task The_advisory_is_neither_invalid_nor_a_live_region()
    {
        await using var ctx = NewContext();
        var advisory = Row(ctx, footer: true, control: false).Find(".odc-setting-advisory");

        foreach (var element in new[] { advisory }.Concat(advisory.QuerySelectorAll("*")))
        {
            Assert.Null(element.GetAttribute("aria-invalid"));
            Assert.Null(element.GetAttribute("role"));
            Assert.Null(element.GetAttribute("aria-live"));
        }
    }

    /// <summary>
    /// Programmatic association: the advisory's id is appended to the control's
    /// <c>aria-describedby</c>, so a screen-reader user reaching the field hears the advisory as part of
    /// the field's description rather than only if they navigate past it. And the page announces through
    /// the announcer it already hosts.
    /// </summary>
    [Fact]
    public async Task The_advisory_is_referenced_from_the_controls_describedby()
    {
        var (ctx, page) = AdvisedPage();
        await using (ctx)
        {
            var describedBy = page.Find($"#ss-in-{AdvisedKey}").GetAttribute("aria-describedby")!.Split(' ');

            Assert.Contains($"ss-desc-{AdvisedKey}", describedBy);
            Assert.Contains($"ss-advisory-{AdvisedKey}", describedBy);
            Assert.Contains(Warning, page.Find($"#ss-advisory-{AdvisedKey}").TextContent, StringComparison.Ordinal);

            // A row with no advisory names none.
            Assert.DoesNotContain(
                "ss-advisory-calendarIcsMaxExportMegabytes",
                page.Find("#ss-in-calendarIcsMaxExportMegabytes").GetAttribute("aria-describedby")!.Split(' '));

            // Announced through the existing OdsLiveAnnouncer, not a freshly-inserted live region.
            Assert.NotEmpty(page.FindComponents<OdsLiveAnnouncer>());
            Assert.Null(page.Find($"#ss-advisory-{AdvisedKey}").GetAttribute("aria-live"));
        }
    }

    /// <summary>
    /// An advisory must not participate in validation state: it cannot appear as a field error, count
    /// toward the blocking summary, or disable the Save button.
    /// </summary>
    [Fact]
    public async Task The_advisory_does_not_block_saving()
    {
        var (ctx, page) = AdvisedPage();
        await using (ctx)
        {
            page.Find("#ss-in-newsMaxFeeds").Input("150");

            var field = page.Find($"#ss-in-{AdvisedKey}").Closest(".odc-sfield")!;
            Assert.Null(field.QuerySelector(".odc-sfield-err"));
            Assert.Null(page.Find($"#ss-in-{AdvisedKey}").GetAttribute("aria-invalid"));
            Assert.DoesNotContain(page.FindComponents<OdsErrorSummary>(), summary => summary.Instance.Problems is { Count: > 0 });
            var save = page.FindAll("button").Single(b => b.TextContent.Contains("Save changes", StringComparison.Ordinal));
            Assert.False(save.HasAttribute("disabled"));
        }
    }

    // ── Contrast ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Advisory text meets 4.5:1 and its icon 3:1 against the effective row background — the amber tint
    /// composited over the card surface — in BOTH the dark default and the light theme.
    ///
    /// <para>
    /// The colours are <strong>resolved from the real token chain</strong>, not restated here:
    /// <c>--warning-text</c> → <c>--amber-800</c> → a hex, read out of <c>app.css</c>, in the theme block
    /// that actually applies. So this fails if the advisory's declared token changes, if that token's
    /// definition changes, or if the amber ramp underneath it moves — whereas hardcoding the endpoint hex
    /// would only have caught the first.
    /// </para>
    /// </summary>
    [Theory]
    // Text needs 4.5:1; the icon is a non-text graphic, so 3:1 (WCAG 1.4.11).
    [InlineData("--warning-text", false, 4.5)]
    [InlineData("--pending-text", false, 3.0)]
    [InlineData("--warning-text", true, 4.5)]
    [InlineData("--pending-text", true, 3.0)]
    public void Advisory_colours_meet_their_contrast_minimum(string token, bool dark, double minimum)
    {
        var foreground = ResolveToken(token, dark);
        var background = EffectiveRowBackground(dark);
        var ratio = ContrastRatio(foreground, background);

        Assert.True(ratio >= minimum,
            $"{token} ({(dark ? "dark" : "light")}) resolves to {Describe(foreground)} on "
            + $"{Describe(background)} = {ratio:0.00}:1, below the required {minimum:0.0}:1.");
    }

    /// <summary>
    /// The tokens the theory above resolves are the ones the component stylesheet actually references.
    /// Without this the contrast maths could stay green while the CSS drifted to something else entirely.
    /// </summary>
    [Fact]
    public void The_checked_tokens_are_the_ones_the_stylesheet_references()
    {
        var css = DeclaredCss();
        var block = css[css.IndexOf(".odc-setting-advisory", StringComparison.Ordinal)..];

        Assert.Contains("color: var(--pending-text)", block, StringComparison.Ordinal);
        Assert.Contains("color: var(--warning-text)", block, StringComparison.Ordinal);
        Assert.Contains("background: var(--finance-pending-soft)", block, StringComparison.Ordinal);
    }

    /// <summary>
    /// Reusing the established tokens means the rule needs NO dark override of its own — the tokens
    /// theme themselves. That is the substantive win over hand-picked hexes, so it is asserted rather
    /// than left as a comment: a reintroduced <c>[data-theme]</c> block here is a signal that somebody
    /// has gone back to bespoke colours.
    /// </summary>
    [Fact]
    public void The_advisory_needs_no_theme_override_of_its_own()
    {
        Assert.DoesNotContain("data-theme", DeclaredCss(), StringComparison.Ordinal);
    }

    /// <summary>
    /// The two specific traps that decided the treatment: the icon must be at FULL opacity (the
    /// <c>.ss-grpnote</c> failure) and the <c>0.38</c> disabled alpha must not appear at all.
    /// </summary>
    [Fact]
    public void The_advisory_avoids_the_two_opacity_traps()
    {
        var css = DeclaredCss();
        var block = css[css.IndexOf(".odc-setting-advisory", StringComparison.Ordinal)..];

        Assert.DoesNotContain("opacity", block, StringComparison.Ordinal);
        Assert.DoesNotContain("0.38", block, StringComparison.Ordinal);
    }

    /// <summary>
    /// The advisory has its OWN spacing rather than inheriting <c>.odc-setting-footer</c>'s, which is
    /// still missing top spacing and a divider — the open #425 gap. It also grows downward only, so an
    /// advisory appearing after a save cannot move the focused control.
    /// </summary>
    [Fact]
    public void The_advisory_declares_its_own_spacing()
    {
        var css = DeclaredCss();
        var block = css[css.IndexOf(".odc-setting-advisory {", StringComparison.Ordinal)..];
        var rule = block[..block.IndexOf('}')];

        Assert.Contains("margin:", rule, StringComparison.Ordinal);
        Assert.DoesNotContain("position: absolute", rule, StringComparison.Ordinal);
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────

    private static (int R, int G, int B) Hex(string value)
    {
        var hex = value.TrimStart('#');
        return (
            int.Parse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            int.Parse(hex[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            int.Parse(hex[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    private static string AppCss() =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "css", "app.css"));

    /// <summary>
    /// The theme block that applies for <paramref name="dark"/>. OdysseyThemeProvider stamps
    /// <c>data-theme="dark"</c> on the root element in dark mode and removes the attribute in light mode — it never writes
    /// <c>data-theme="light"</c> — so the client's convention is <c>:root</c> for light defaults and
    /// <c>[data-theme='dark']</c> for the dark overrides.
    /// </summary>
    private static string ThemeBlock(bool dark)
    {
        var css = AppCss();

        // Every dark override, concatenated: app.css has several [data-theme='dark'] blocks and the
        // tokens under test are not all in the same one.
        const string darkSelector = @"\[data-theme='dark'\]\s*\{[^}]*\}";

        if (dark)
        {
            return string.Join("\n", Regex.Matches(css, darkSelector, RegexOptions.Singleline)
                .Select(match => match.Value));
        }

        // For light, the dark blocks are REMOVED rather than the light ones selected. Both matter:
        // several of these tokens are declared in more than one light block, so last-declaration-wins
        // has to be evaluated over the whole light cascade — but leaving the dark blocks in would let a
        // later dark override win the lookup, which is what the first version of this helper did.
        return Regex.Replace(css, darkSelector, string.Empty, RegexOptions.Singleline);
    }

    /// <summary>
    /// Resolves a CSS custom property to a concrete colour, following <c>var(--x)</c> indirection — so
    /// <c>--warning-text</c> → <c>--amber-800</c> → <c>#92400E</c>. Dark lookups fall back to the light
    /// definition when the dark blocks do not override the token, which mirrors the cascade.
    /// </summary>
    private static (int R, int G, int B) ResolveToken(string token, bool dark)
    {
        // Dark lookups fall back to the light definition when the dark blocks do not override a token.
        var scoped = ThemeBlock(dark);

        for (var hop = 0; hop < 5; hop++)
        {
            var value = Declaration(scoped, token) ?? Declaration(ThemeBlock(dark: false), token);
            Assert.NotNull(value);

            if (value!.StartsWith('#'))
            {
                return Hex(value);
            }

            var indirect = Regex.Match(value, @"var\(\s*(?<name>--[a-z0-9-]+)\s*\)");
            Assert.True(indirect.Success, $"Cannot resolve '{token}' — it is '{value}'.");
            token = indirect.Groups["name"].Value;
        }

        throw new InvalidOperationException($"Token indirection for '{token}' did not terminate.");
    }

    /// <summary>The LAST declaration of a custom property, matching how the cascade resolves duplicates.</summary>
    private static string? Declaration(string css, string token)
    {
        var matches = Regex.Matches(css, Regex.Escape(token) + @"\s*:\s*(?<value>[^;]+);")
            .Select(match => match.Groups["value"].Value.Trim())
            .ToList();

        return matches.Count == 0 ? null : matches[^1];
    }

    /// <summary>
    /// The amber tint composited over the card surface — what the advisory's text actually sits on. Both
    /// halves come from source: the surface from the MudTheme palette, the tint from
    /// <c>--finance-pending-soft</c> — its base colour and the theme's <c>--tint-soft</c> strength.
    /// </summary>
    private static (int R, int G, int B) EffectiveRowBackground(bool dark)
    {
        var theme = File.ReadAllText(Path.Combine(ClientSource.Root, "Theme", "OdysseyTheme.cs"));

        // Surface is declared once per palette; the dark palette is the first in the file.
        var surfaces = Regex.Matches(theme, @"Surface\s*=\s*""(?<hex>#[0-9A-Fa-f]{6})""")
            .Select(match => match.Groups["hex"].Value)
            .ToList();
        Assert.True(surfaces.Count >= 2, "Expected a Surface for each of the two palettes.");

        var tint = Declaration(ThemeBlock(dark), "--finance-pending-soft")
            ?? Declaration(ThemeBlock(dark: false), "--finance-pending-soft");
        Assert.NotNull(tint);

        // The tint is derived (colors_and_type.css §2c): its base colour mixed toward transparent
        // at the theme's --tint-soft strength. Resolve both halves through the same token chain; a
        // legacy rgba() literal is still read directly.
        (int R, int G, int B) over;
        double alpha;
        var mix = Regex.Match(tint!,
            @"color-mix\(\s*in\s+srgb\s*,\s*var\(\s*(?<base>--[a-z0-9-]+)\s*\)\s+var\(\s*(?<pct>--[a-z0-9-]+)\s*\)\s*,\s*transparent\s*\)");
        if (mix.Success)
        {
            over = ResolveToken(mix.Groups["base"].Value, dark);
            var pct = Declaration(ThemeBlock(dark), mix.Groups["pct"].Value)
                ?? Declaration(ThemeBlock(dark: false), mix.Groups["pct"].Value);
            Assert.NotNull(pct);
            alpha = double.Parse(pct!.TrimEnd('%'), CultureInfo.InvariantCulture) / 100;
        }
        else
        {
            var rgba = Regex.Match(tint!, @"rgba\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*([\d.]+)\s*\)");
            Assert.True(rgba.Success, $"--finance-pending-soft is neither a derived color-mix() nor an rgba() value: '{tint}'.");
            over = (
                int.Parse(rgba.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(rgba.Groups[2].Value, CultureInfo.InvariantCulture),
                int.Parse(rgba.Groups[3].Value, CultureInfo.InvariantCulture));
            alpha = double.Parse(rgba.Groups[4].Value, CultureInfo.InvariantCulture);
        }

        return Composite(over, alpha, Hex(dark ? surfaces[0] : surfaces[1]));
    }

    private static string Describe((int R, int G, int B) rgb) => $"rgb({rgb.R},{rgb.G},{rgb.B})";

    /// <summary>Alpha-composites <paramref name="over"/> onto <paramref name="under"/>.</summary>
    private static (int R, int G, int B) Composite((int R, int G, int B) over, double alpha, (int R, int G, int B) under) =>
        ((int)Math.Round(alpha * over.R + (1 - alpha) * under.R),
         (int)Math.Round(alpha * over.G + (1 - alpha) * under.G),
         (int)Math.Round(alpha * over.B + (1 - alpha) * under.B));

    private static double ContrastRatio((int R, int G, int B) a, (int R, int G, int B) b)
    {
        var (high, low) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (high + 0.05) / (low + 0.05);
    }

    /// <summary>WCAG relative luminance.</summary>
    private static double Luminance((int R, int G, int B) rgb)
    {
        static double Channel(int value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(rgb.R) + 0.7152 * Channel(rgb.G) + 0.0722 * Channel(rgb.B);
    }
}
