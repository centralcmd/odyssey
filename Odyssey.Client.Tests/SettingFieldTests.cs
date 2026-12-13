using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Client.Pages;
using Odyssey.Dtos.Application;
using Xunit;
using static Odyssey.Client.Tests.SettingsPageHarness;

namespace Odyssey.Client.Tests;

/// <summary>
/// The contracts of the two atoms the system-settings grid is built from — <c>OdsSettingField</c> (the
/// notched-outline setting block) and <c>OdsErrorSummary</c> (the "n problems · Review" control beside a
/// disabled Save) — plus the page-level rules that only hold if the two are wired together correctly.
///
/// <para>
/// The atoms and the page are rendered and their output checked (issue #727 turned these from source pins into
/// bUnit tests). What stays a source or stylesheet check is what bUnit cannot see: the sweeps over every call site
/// in the client, and the CSS that hides or dims a node.
/// </para>
/// </summary>
[Trait("Category", "SourceLint")]
public class SettingFieldTests
{
    private const string PercentKey = "fileAnalysisMatchAutoLinkThreshold";

    private const string FeedsKey = "newsMaxFeeds";

    private static string Component(string name) =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Components", name));

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Render<MudPopoverProvider>();
        return ctx;
    }

    private static IRenderedComponent<OdsSettingField> Field(
        BunitContext ctx, bool tile = false, string? error = null, string? help = "What the setting does",
        string? advisory = null, bool wide = false) =>
        ctx.Render<OdsSettingField>(p =>
        {
            p.Add(c => c.Label, "Maximum feeds")
                .Add(c => c.HtmlFor, "ctl")
                .Add(c => c.LabelId, "ttl")
                .Add(c => c.Help, help)
                .Add(c => c.HelpId, "desc")
                .Add(c => c.Error, error)
                .Add(c => c.ErrorId, "err")
                .Add(c => c.AdvisoryId, "adv")
                .Add(c => c.Tile, tile)
                .Add(c => c.Wide, wide)
                .AddChildContent("<input id=\"ctl\" />");
            if (advisory is not null)
            {
                p.Add(c => c.Advisory, advisory);
            }
        });

    /// <summary>Every element in <paramref name="root"/>'s subtree, the root included.</summary>
    private static IEnumerable<IElement> SelfAndDescendants(IElement root) => [root, .. root.QuerySelectorAll("*")];

    // ── OdsSettingField ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The outline is a real <c>fieldset</c>/<c>legend</c>, not a floating span over a border.
    ///
    /// <para>
    /// This is the whole reason the atom exists in this shape: the BROWSER cuts the notch, so the gap
    /// tracks the label's own text metrics at any font size or zoom, and nothing has to be painted to
    /// match the card behind it. A span-over-border reimplementation looks identical at the default
    /// size and breaks at 200% zoom or with a user font stack — the two cases nobody screenshots.
    /// </para>
    /// </summary>
    [Fact]
    public async Task The_outline_is_a_real_fieldset_and_legend()
    {
        await using var ctx = NewContext();
        var field = Field(ctx);

        var fieldset = field.Find("fieldset.odc-sfield-frame");
        var legend = Assert.IsAssignableFrom<IElement>(fieldset.FirstElementChild);
        Assert.Equal("LEGEND", legend.TagName);
        Assert.Contains("odc-sfield-legend", legend.ClassList);

        // The label inside the legend is a real <label for> whenever the control has a focusable id.
        var label = legend.QuerySelector("label.odc-sfield-label")!;
        Assert.Equal("ctl", label.GetAttribute("for"));
        Assert.Equal("Maximum feeds", label.TextContent);
        Assert.NotNull(fieldset.QuerySelector("#ctl"));
    }

    /// <summary>
    /// The error renders ABOVE the helper line and does not displace it: the reader keeps the definition
    /// of the setting while fixing its value. Both nodes are independent conditionals, so neither can
    /// suppress the other.
    /// </summary>
    [Fact]
    public async Task The_error_does_not_displace_the_description()
    {
        await using var ctx = NewContext();

        var invalid = Field(ctx, error: "Must be between 1 and 500");
        var nodes = invalid.Find(".odc-sfield").Children.Select(child => child.ClassName).ToList();
        var errorAt = nodes.IndexOf("odc-sfield-err");
        var helpAt = nodes.IndexOf("odc-sfield-help");
        Assert.True(errorAt >= 0 && helpAt > errorAt,
            $"The error block must render before (above) the helper line, not instead of it: {string.Join(", ", nodes)}.");
        Assert.Equal("What the setting does", invalid.Find("#desc").TextContent.Trim());

        // An error alone still shows; the helper line is gated on its own content, never on the error.
        var bare = Field(ctx, error: "Must be between 1 and 500", help: null);
        Assert.Single(bare.FindAll(".odc-sfield-err"));
        Assert.Empty(bare.FindAll(".odc-sfield-help"));
        Assert.Single(Field(ctx).FindAll(".odc-sfield-help"));
    }

    /// <summary>
    /// An advisory is not a validation error and not a live region of its own. It must never set
    /// <c>aria-invalid</c>, and <c>role="alert"</c> stays reserved for the field-error path because an
    /// advisory must not interrupt — a live region inserted into the DOM at the same time as its content
    /// is frequently not announced at all, so announcement is routed through the page's existing
    /// <c>OdsLiveAnnouncer</c> instead.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_advisory_is_neither_invalid_nor_a_live_region(bool tile)
    {
        await using var ctx = NewContext();
        var field = Field(ctx, tile: tile, advisory: "Above 1 GB the upload is buffered to disk.");

        var advisory = field.Find(".odc-sfield-advisory");
        foreach (var element in SelfAndDescendants(advisory))
        {
            Assert.Null(element.GetAttribute("aria-invalid"));
            Assert.Null(element.GetAttribute("role"));
            Assert.Null(element.GetAttribute("aria-live"));
        }
    }

    /// <summary>
    /// Meaning as TEXT, never colour or icon alone (WCAG 1.4.1): the literal word "Advisory" precedes the
    /// message and the glyph is <c>aria-hidden</c>. This is also what makes an advisory distinguishable
    /// from a field error by more than hue.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_advisory_states_its_meaning_in_text_with_a_hidden_icon(bool tile)
    {
        await using var ctx = NewContext();
        var field = Field(ctx, tile: tile, advisory: "Above 1 GB the upload is buffered to disk.");

        var advisory = field.Find("#adv");
        Assert.Equal("Advisory", advisory.QuerySelector("b.odc-sfield-advisory-t")!.TextContent);
        Assert.Equal("Advisory Above 1 GB the upload is buffered to disk.", advisory.TextContent.Replace("info", "").Trim());
        Assert.Equal("true", advisory.QuerySelector(".material-icons")!.GetAttribute("aria-hidden"));
    }

    /// <summary>
    /// The amber outline is suppressed while an error is showing. Coral outranks amber and two border
    /// colours cannot both win, so a row that is both advised and invalid must read as invalid.
    /// </summary>
    [Fact]
    public async Task An_error_outranks_an_advisory_on_the_outline()
    {
        await using var ctx = NewContext();

        var advised = Field(ctx, advisory: "Advice").Find("fieldset").ClassList;
        Assert.Contains("advised", advised);
        Assert.DoesNotContain("error", advised);

        var both = Field(ctx, advisory: "Advice", error: "Must be between 1 and 500").Find("fieldset").ClassList;
        Assert.Contains("error", both);
        Assert.DoesNotContain("advised", both);
    }

    /// <summary>
    /// A tile always spans the grid. A switch or an action has no text value to notch a label into, so it
    /// renders as one full-width tile — a half-width tile would leave the control floating beside a gap.
    /// </summary>
    [Fact]
    public async Task A_tile_always_spans_the_grid()
    {
        await using var ctx = NewContext();

        Assert.Contains("wide", Field(ctx, tile: true).Find(".odc-sfield").ClassList);
        Assert.DoesNotContain("wide", Field(ctx).Find(".odc-sfield").ClassList);
        Assert.Contains("wide", Field(ctx, wide: true).Find(".odc-sfield").ClassList);
    }

    // ── OdsErrorSummary ──────────────────────────────────────────────────────────────────────────

    private static IReadOnlyList<OdsErrorSummaryProblem> TwoProblems =>
        [new("Maximum feeds — Must be between 1 and 500", "News"), new("Auto-link threshold — Must be between 1 and 100%", "Files")];

    /// <summary>
    /// It is a BUTTON, not a banner. Pressing it moves focus to the offending field, and that is what
    /// makes a disabled primary action recoverable by keyboard — a banner saying the same words is not
    /// operable and leaves the user hunting.
    /// </summary>
    [Fact]
    public async Task The_error_summary_is_a_button()
    {
        await using var ctx = NewContext();
        var summary = ctx.Render<OdsErrorSummary>(p => p.Add(c => c.Problems, TwoProblems));

        var button = summary.Find(".odc-errsum");
        Assert.Equal("BUTTON", button.TagName);
        Assert.Equal("button", button.GetAttribute("type"));

        button.Click();
        Assert.All(summary.FindAll(".odc-errsum-item"), item =>
        {
            Assert.Equal("BUTTON", item.TagName);
            Assert.Equal("button", item.GetAttribute("type"));
        });
        Assert.Equal(2, summary.FindAll(".odc-errsum-item").Count);
    }

    /// <summary>
    /// The count is folded into the accessible NAME, so it reads "2 problems, review" rather than
    /// "2 · Review" — the visible count, the separator and the action word are all <c>aria-hidden</c>,
    /// which would otherwise announce as three disconnected fragments.
    /// </summary>
    [Fact]
    public async Task The_count_is_folded_into_the_accessible_name()
    {
        await using var ctx = NewContext();
        var summary = ctx.Render<OdsErrorSummary>(p => p.Add(c => c.Count, 2));

        Assert.Equal("2 problems, review", summary.Find(".odc-errsum").GetAttribute("aria-label"));
        foreach (var part in new[] { ".odc-errsum-count", ".odc-errsum-sep", ".odc-errsum-act" })
        {
            Assert.Equal("true", summary.Find(part).GetAttribute("aria-hidden"));
        }

        Assert.Equal("1 problem, review",
            ctx.Render<OdsErrorSummary>(p => p.Add(c => c.Count, 1)).Find(".odc-errsum").GetAttribute("aria-label"));
    }

    /// <summary>
    /// It announces NOTHING itself. The validation behind it recomputes on every keystroke, so a live
    /// region here would interrupt a screen-reader user once per character of "1000"; the page announces
    /// politely on a save ATTEMPT instead.
    /// </summary>
    [Fact]
    public async Task The_error_summary_is_not_a_live_region()
    {
        await using var ctx = NewContext();
        var summary = ctx.Render<OdsErrorSummary>(p => p.Add(c => c.Problems, TwoProblems));
        summary.Find(".odc-errsum").Click();

        foreach (var element in summary.FindAll("*"))
        {
            Assert.Null(element.GetAttribute("aria-live"));
            Assert.NotEqual("status", element.GetAttribute("role"));
            Assert.NotEqual("alert", element.GetAttribute("role"));
        }

        // …and the page does announce, through its own live region.
        await using var pageContext = NewPageContext(SettingsClient(ValidDto()).Object);
        var page = pageContext.Render<Settings>();
        Assert.NotEmpty(page.FindComponents<OdsLiveAnnouncer>());
    }

    /// <summary>
    /// <c>aria-expanded</c> is present only when there is something to expand. Announcing "collapsed" on
    /// a control that just moves focus is a promise of a disclosure that never opens.
    /// </summary>
    [Fact]
    public async Task Aria_expanded_is_only_present_when_the_control_expands()
    {
        await using var ctx = NewContext();

        var counted = ctx.Render<OdsErrorSummary>(p => p.Add(c => c.Count, 2));
        Assert.Null(counted.Find(".odc-errsum").GetAttribute("aria-expanded"));

        var listed = ctx.Render<OdsErrorSummary>(p => p.Add(c => c.Problems, TwoProblems));
        Assert.Equal("false", listed.Find(".odc-errsum").GetAttribute("aria-expanded"));
        listed.Find(".odc-errsum").Click();
        Assert.Equal("true", listed.Find(".odc-errsum").GetAttribute("aria-expanded"));
    }

    // ── The page-level wiring ────────────────────────────────────────────────────────────────────

    /// <summary>The System settings page over a valid DTO, rendered for an administrator.</summary>
    private static IRenderedComponent<Settings> RenderPage(BunitContext ctx) => ctx.Render<Settings>();

    /// <summary>
    /// Every listed problem points at a RENDERED row. A search-filtered row is removed from the DOM
    /// entirely and <c>window.odsFocusById</c> is a bare <c>.focus()</c> that no-ops silently on a
    /// missing id, so an entry built from the whole catalogue would be a dead end presented as a fix.
    /// </summary>
    [Fact]
    public async Task The_problem_list_is_built_from_rendered_sections_only()
    {
        await using var ctx = NewPageContext(SettingsClient(ValidDto()).Object);
        var page = RenderPage(ctx);

        page.Find($"#ss-in-{FeedsKey}").Input("0");
        page.Find($"#ss-in-{PercentKey}").Input("0");
        Assert.Equal(2, page.FindComponent<OdsErrorSummary>().Instance.Problems!.Count);

        var search = page.FindComponent<OdsSearchField>();
        await page.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync("Maximum feeds"));

        var problems = page.FindComponent<OdsErrorSummary>().Instance.Problems!;
        var problem = Assert.Single(problems);
        Assert.StartsWith("Maximum feeds — ", problem.Label, StringComparison.Ordinal);
        Assert.NotNull(page.Find($"#{problem.TargetId}"));
        Assert.Empty(page.FindAll($"#ss-in-{PercentKey}"));
    }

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
    /// A stored 0.0–1.0 fraction is entered as a whole percent, scaled at the control boundary — never
    /// exposed raw with a two-decimal stepper, which gives the reader no clue the number is a proportion
    /// and is a fiddly target. The bounds and the error message follow the displayed unit, so the field
    /// can never report a range it would refuse.
    /// </summary>
    [Fact]
    public async Task A_percent_row_scales_at_the_control_boundary()
    {
        var dto = ValidDto();
        dto.FileAnalysisMatchAutoLinkThreshold = 0.62m;
        var settings = SettingsClient(dto);
        SystemSettingsUpdate? sent = null;
        settings.Setup(client => client.UpdateAsync(Moq.It.IsAny<SystemSettingsUpdate>(), Moq.It.IsAny<CancellationToken>()))
            .Callback<SystemSettingsUpdate, CancellationToken>((update, _) => sent = update)
            .Returns(Task.FromResult(Odyssey.ApiClient.ApiResult<SystemSettingsDto>.Success(dto, System.Net.HttpStatusCode.OK)));
        await using var ctx = NewPageContext(settings.Object);
        var page = RenderPage(ctx);

        var input = page.Find($"#ss-in-{PercentKey}");
        Assert.Equal("62", input.GetAttribute("value"));
        Assert.Equal("1", input.GetAttribute("min"));
        Assert.Equal("100", input.GetAttribute("max"));
        Assert.Contains("%", input.Closest(".odc-sfield")!.TextContent, StringComparison.Ordinal);

        // The message is phrased in the unit the field shows.
        input.Input("150");
        Assert.Equal("Must be between 1 and 100%", page.Find($"#ss-in-{PercentKey}").Closest(".odc-sfield")!
            .QuerySelector(".odc-sfield-err")!.TextContent.Trim());

        // The stored contract is untouched: the request still carries the fraction.
        page.Find($"#ss-in-{PercentKey}").Input("70");
        page.FindAll("button").Single(b => b.TextContent.Contains("Save changes", StringComparison.Ordinal)).Click();
        page.WaitForAssertion(() => Assert.Equal(0.70m, sent?.FileAnalysisMatchAutoLinkThreshold));
    }

    /// <summary>
    /// A unit-bearing row states its unit in the input rather than in prose (PR #449). Three day-valued
    /// rows shipped without one, rendering a bare number beside siblings reading "30 days".
    /// </summary>
    [Theory]
    [InlineData("calendarMaxWindowDays")]
    [InlineData("calendarMaxEventDurationDays")]
    [InlineData("contractEndingWindowDays")]
    public async Task Day_valued_rows_carry_their_unit(string key)
    {
        var row = Settings.AllItems.SingleOrDefault(item => item.Key == key);
        Assert.True(row is not null, $"Setting row '{key}' is no longer in the catalogue.");
        Assert.Equal("days", row!.Unit);

        await using var ctx = NewPageContext(SettingsClient(ValidDto()).Object);
        var field = RenderPage(ctx).Find($"#ss-in-{key}").Closest(".odc-sfield")!;
        Assert.Contains("days", field.QuerySelector(".odc-sfield-ctrl")!.TextContent, StringComparison.Ordinal);
    }

    /// <summary>
    /// A Toggle row's helper line reaches assistive tech (WCAG 1.3.1 Level A; PR #449, accessibility
    /// review).
    ///
    /// <para>
    /// Every other control type on the page passes <c>AriaDescribedBy</c>; Toggle rows did not, so the
    /// description and any server advisory were visible but unannounced. <c>MudSwitch</c> has no
    /// <c>AriaDescribedBy</c> of its own, which is why <c>OdsSwitch</c> has to expose one — and why the
    /// attribute must win over the <c>UserAttributes</c> splat, or a call site's stray value wins.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Toggle_rows_describe_their_control()
    {
        await using var ctx = NewPageContext(SettingsClient(ValidDto()).Object);
        var page = RenderPage(ctx);

        var field = page.Find("#ss-desc-require2fa").Closest(".odc-sfield")!;
        var toggle = field.QuerySelector("input")!;
        Assert.True(toggle.GetAttribute("aria-describedby") is not null, field.OuterHtml);
        Assert.Contains("ss-desc-require2fa", toggle.GetAttribute("aria-describedby")!.Split(' '));

        // The component's own parameter wins over a stray attribute from a call site.
        var alone = ctx.Render<OdsSwitch>(p => p
            .Add(c => c.AriaLabel, "Dark mode")
            .Add(c => c.AriaDescribedBy, "desc-1")
            .AddUnmatched("aria-describedby", "stray"));
        Assert.Equal("desc-1", alone.Find("input").GetAttribute("aria-describedby"));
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
            File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Settings.razor.css")),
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

    // ── Upload hints and badges: sweeps over every call site in the client ──────────────────────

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
    /// The count pill carries its meaning as text, not as a shape (PR #449, test review).
    ///
    /// <para>
    /// The pill is decorative: "Save changes, 3" tells a screen-reader user nothing, so the visible
    /// glyph is <c>aria-hidden</c> and the count is repeated as a NAMED visually-hidden suffix inside
    /// the button — part of its accessible name rather than a separate node an author has to remember
    /// to associate. A badge with no <c>BadgeLabel</c> would announce a bare number, which is why the
    /// fallback names something rather than defaulting to empty.
    /// </para>
    /// </summary>
    [Fact]
    public async Task The_button_badge_announces_what_it_counts()
    {
        await using var ctx = NewContext();
        var named = ctx.Render<OdsButton>(p => p
            .Add(c => c.Badge, "3")
            .Add(c => c.BadgeLabel, "unsaved changes")
            .AddChildContent("Save changes"));

        // The visible pill is decorative…
        var pill = named.Find("button .odc-btn-badge");
        Assert.Equal("true", pill.GetAttribute("aria-hidden"));
        Assert.Equal("3", pill.TextContent);

        // …and the same count is restated for assistive tech, named by BadgeLabel, inside the button.
        Assert.Equal(", 3 unsaved changes", named.Find("button .sr-only").TextContent);

        // A bare number is never announced: the fallback names something.
        var unnamed = ctx.Render<OdsButton>(p => p.Add(c => c.Badge, "3").AddChildContent("Save changes"));
        var suffix = unnamed.Find("button .sr-only").TextContent.Trim();
        Assert.StartsWith(", 3 ", suffix, StringComparison.Ordinal);
        Assert.True(suffix.Length > ", 3 ".Length, "A badge with no BadgeLabel must still name what it counts.");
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
