using Bunit;
using Microsoft.AspNetCore.Components;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The two atoms the system-settings grid is built from, rendered: <see cref="OdsSettingField"/> (the notched-outline
/// setting block) and <see cref="OdsErrorSummary"/> (the "n problems · Review" control beside a disabled Save). Each
/// assertion is a claim the design system makes in prose that would otherwise be re-decided by whoever next edits the
/// markup. The page-level wiring of the two stays in <see cref="SettingFieldTests"/>.
/// </summary>
public class SettingFieldRenderTests : IAsyncDisposable
{
    private readonly BunitContext ctx = new();

    public SettingFieldRenderTests()
    {
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
    }

    public ValueTask DisposeAsync() => ctx.DisposeAsync();

    // ── OdsSettingField ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The browser cuts the notch, so the gap tracks the label's own text metrics at any font size or zoom; a
    /// span-over-border reimplementation looks identical at the default size and breaks at 200 % zoom. The label in
    /// the legend is a real <c>&lt;label for&gt;</c> whenever the control has a focusable id.
    /// </summary>
    [Fact]
    public void The_outline_is_a_real_fieldset_whose_legend_labels_the_control()
    {
        var cut = Field(p => p.Add(f => f.HtmlFor, "max-upload"));

        var legend = cut.Find("fieldset > legend.odc-sfield-legend");
        var label = legend.QuerySelector("label")!;
        Assert.Equal("Max upload", label.TextContent);
        Assert.Equal("max-upload", label.GetAttribute("for"));
        Assert.NotNull(cut.Find("fieldset").QuerySelector(".odc-sfield-ctrl [data-slot=control]"));
    }

    /// <summary>
    /// The error renders above the helper line and does not displace it: the reader keeps the definition of the setting
    /// while fixing its value. It is the field-error path, so it alone carries <c>role="alert"</c>.
    /// </summary>
    [Fact]
    public void The_error_renders_above_the_description_without_displacing_it()
    {
        var cut = Field(p => p
            .Add(f => f.Help, "The largest file anyone can upload.")
            .Add(f => f.Error, "Must be between 1 and 512."));

        var after = cut.FindAll(".odc-sfield > *").Select(e => e.ClassName).ToList();
        var error = after.FindIndex(c => c == "odc-sfield-err");
        var help = after.FindIndex(c => c == "odc-sfield-help");
        Assert.True(error >= 0 && help > error, $"Expected the error before the helper line, got [{string.Join(", ", after)}].");
        Assert.Equal("alert", cut.Find(".odc-sfield-err").GetAttribute("role"));
        Assert.Contains("The largest file anyone can upload.", cut.Find(".odc-sfield-help").TextContent, StringComparison.Ordinal);
    }

    /// <summary>
    /// An advisory is neither invalid nor a live region of its own: announcement is routed through the page's
    /// <c>OdsLiveAnnouncer</c>, because a region inserted with its content is frequently not announced. Its meaning is
    /// text, not colour or icon alone (WCAG 1.4.1): the word "Advisory" precedes it and the glyph is hidden.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_advisory_states_its_meaning_in_text_and_is_neither_invalid_nor_live(bool tile)
    {
        var cut = Field(p => p
            .Add(f => f.Tile, tile)
            .Add(f => f.AdvisoryId, "adv")
            .Add(f => f.Advisory, (RenderFragment)(b => b.AddContent(0, "Above the recommended size."))));

        var advisory = cut.Find("#adv.odc-sfield-advisory");
        Assert.Equal("Advisory Above the recommended size.", advisory.QuerySelector("div")!.TextContent.Trim());
        Assert.Equal("Advisory", advisory.QuerySelector("b")!.TextContent);
        Assert.Equal("true", advisory.QuerySelector(".material-icons")!.GetAttribute("aria-hidden"));
        Assert.Empty(advisory.QuerySelectorAll("[role], [aria-live], [aria-invalid]"));
        Assert.Null(advisory.GetAttribute("role"));
        Assert.Null(advisory.GetAttribute("aria-live"));
        Assert.Empty(cut.FindAll("[aria-invalid]"));
    }

    /// <summary>Coral outranks amber, and two border colours cannot both win, so a row both advised and invalid reads as invalid.</summary>
    [Fact]
    public void An_error_outranks_an_advisory_on_the_outline()
    {
        RenderFragment advisory = b => b.AddContent(0, "Above the recommended size.");

        var advised = Field(p => p.Add(f => f.Advisory, advisory));
        var both = Field(p => p.Add(f => f.Advisory, advisory).Add(f => f.Error, "Too large."));

        Assert.Equal("odc-sfield-frame advised", advised.Find("fieldset").ClassName);
        Assert.Equal("odc-sfield-frame error", both.Find("fieldset").ClassName);
    }

    /// <summary>A switch or an action has no text value to notch a label into, so its tile spans the grid.</summary>
    [Fact]
    public void A_tile_always_spans_the_grid()
    {
        var tile = Field(p => p.Add(f => f.Tile, true));
        var frame = Field(p => p.Add(f => f.Wide, false));

        Assert.Contains("wide", tile.Find(".odc-sfield").ClassList);
        Assert.Empty(tile.FindAll("fieldset"));
        Assert.DoesNotContain("wide", frame.Find(".odc-sfield").ClassList);
    }

    // ── OdsErrorSummary ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A button, not a banner: pressing it is what makes a disabled primary action recoverable by keyboard. The count is
    /// folded into the accessible name, so it reads "2 problems, review" rather than three fragments; and it announces
    /// nothing itself, because the validation behind it recomputes on every keystroke.
    /// </summary>
    [Fact]
    public void The_error_summary_is_a_named_button_that_announces_nothing()
    {
        var reviews = 0;
        var cut = ctx.Render<OdsErrorSummary>(p => p
            .Add(s => s.Count, 2)
            .Add(s => s.OnReview, EventCallback.Factory.Create(this, () => reviews++)));

        var button = cut.Find("button.odc-errsum");
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Equal("2 problems, review", button.GetAttribute("aria-label"));
        Assert.All(button.Children, child => Assert.Equal("true", child.GetAttribute("aria-hidden")));
        Assert.Empty(cut.FindAll("[aria-live], [role=status], [role=alert]"));

        button.Click();
        Assert.Equal(1, reviews);
    }

    /// <summary>
    /// <c>aria-expanded</c> is present only when there is something to expand: announcing "collapsed" on a control that
    /// just moves focus promises a disclosure that never opens. With problems listed, each entry is a button that jumps.
    /// </summary>
    [Fact]
    public void Aria_expanded_is_only_present_when_the_summary_expands()
    {
        var plain = ctx.Render<OdsErrorSummary>(p => p.Add(s => s.Count, 1));
        Assert.False(plain.Find("button.odc-errsum").HasAttribute("aria-expanded"));

        OdsErrorSummaryProblem? jumped = null;
        var problem = new OdsErrorSummaryProblem("Max upload", "Files", "max-upload");
        var listed = ctx.Render<OdsErrorSummary>(p => p
            .Add(s => s.Problems, [problem])
            .Add(s => s.OnJump, EventCallback.Factory.Create<OdsErrorSummaryProblem>(this, x => jumped = x)));
        var button = listed.Find("button.odc-errsum");
        Assert.Equal("false", button.GetAttribute("aria-expanded"));

        button.Click();
        Assert.Equal("true", listed.Find("button.odc-errsum").GetAttribute("aria-expanded"));
        var item = listed.Find("button.odc-errsum-item");
        Assert.Equal("button", item.GetAttribute("type"));
        item.Click();
        Assert.Equal(problem, jumped);
    }

    // ── The controls a settings row hands its description to ─────────────────────────────────────

    /// <summary>
    /// A Toggle row's helper line reaches assistive tech (WCAG 1.3.1). MudSwitch has no describedby of its own, so
    /// <see cref="OdsSwitch"/> exposes one, and it wins over a stray value a call site splats on.
    /// </summary>
    [Fact]
    public void The_switch_is_described_by_its_parameter_over_a_stray_attribute()
    {
        var cut = ctx.Render<OdsSwitch>(p => p
            .Add(s => s.Label, "Enabled")
            .Add(s => s.AriaDescribedBy, "row-help")
            .AddUnmatched("aria-describedby", "stray"));

        Assert.Equal("row-help", cut.Find("input").GetAttribute("aria-describedby"));
    }

    /// <summary>
    /// The count pill is decorative ("Save changes, 3" tells a screen-reader user nothing), so the count is restated in
    /// a named visually-hidden suffix inside the button's accessible name; without a label it still names something.
    /// </summary>
    [Theory]
    [InlineData("unsaved changes", ", 3 unsaved changes")]
    [InlineData(null, ", 3 pending")]
    public void The_button_badge_announces_what_it_counts(string? label, string announced)
    {
        var cut = ctx.Render<OdsButton>(p => p
            .Add(b => b.Badge, "3")
            .Add(b => b.BadgeLabel, label)
            .AddChildContent("Save changes"));

        var button = cut.Find("button");
        Assert.Equal("true", button.QuerySelector(".odc-btn-badge")!.GetAttribute("aria-hidden"));
        Assert.Equal(announced, button.QuerySelector(".sr-only")!.TextContent.Trim());
    }

    private IRenderedComponent<OdsSettingField> Field(Action<ComponentParameterCollectionBuilder<OdsSettingField>> extra) =>
        ctx.Render<OdsSettingField>(p =>
        {
            p.Add(f => f.Label, "Max upload")
                .Add(f => f.ChildContent, (RenderFragment)(b =>
                {
                    b.OpenElement(0, "input");
                    b.AddAttribute(1, "id", "max-upload");
                    b.AddAttribute(2, "data-slot", "control");
                    b.CloseElement();
                }));
            extra(p);
        });
}
