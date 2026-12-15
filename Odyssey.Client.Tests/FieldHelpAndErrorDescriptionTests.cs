using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// A field keeps its help visible beside its error, and its control is described by both
/// (Odyssey Design System · FieldShell). <see cref="OdsFieldShell"/> renders the two lines, the error
/// on <c>{id}-help-error</c> when help is present; a wrapper that owns its input must list both ids,
/// or the error stays on screen but out of what a screen reader announces for the control.
/// </summary>
public class FieldHelpAndErrorDescriptionTests
{
    private const string HelpText = "Help text";
    private const string ErrorText = "Error text";

    public static TheoryData<string> Fields() => ["text", "number", "money", "amount", "note", "type", "reference", "stepper"];

    [Theory]
    [MemberData(nameof(Fields))]
    public async Task Help_and_error_both_render_and_both_describe_the_control(string field)
    {
        await using var ctx = NewContext();
        var cut = Render(ctx, field, help: HelpText, error: ErrorText);

        Assert.Equal([HelpText, ErrorText], Lines(cut));
        Assert.Equal([HelpText, ErrorText], Described(cut));
    }

    [Theory]
    [MemberData(nameof(Fields))]
    public async Task An_error_alone_describes_the_control_on_the_help_id(string field)
    {
        await using var ctx = NewContext();
        var cut = Render(ctx, field, help: field == "reference" ? "" : null, error: ErrorText);

        Assert.Equal([ErrorText], Lines(cut));
        Assert.Equal([ErrorText], Described(cut));
    }

    /// <summary>
    /// <c>OdsAmountField</c> counts a <c>HelpContent</c> fragment as help, exactly as a <c>Help</c>
    /// string: the shell renders the fragment on <c>{id}-help</c> and moves the error to
    /// <c>{id}-help-error</c>, so the control must name both.
    /// </summary>
    [Fact]
    public async Task An_amount_help_fragment_and_error_both_render_and_both_describe_the_control()
    {
        await using var ctx = NewContext();
        var cut = As(ctx.Render<OdsAmountField>(p => p
            .Add(c => c.Label, "Amount")
            .Add(c => c.HelpContent, HelpText)
            .Add(c => c.Error, ErrorText)));

        Assert.Equal([HelpText, ErrorText], Lines(cut));
        Assert.Equal([HelpText, ErrorText], Described(cut));
    }

    /// <summary>
    /// <c>OdsMoneyField</c> counts a <c>HelpContent</c> fragment as help, as <c>OdsAmountField</c> does.
    /// </summary>
    [Fact]
    public async Task A_money_help_fragment_and_error_both_render_and_both_describe_the_control()
    {
        await using var ctx = NewContext();
        var cut = As(ctx.Render<OdsMoneyField>(p => p
            .Add(c => c.Label, "Money")
            .Add(c => c.Currency, "NOK")
            .Add(c => c.HelpContent, HelpText)
            .Add(c => c.Error, ErrorText)));

        Assert.Equal([HelpText, ErrorText], Lines(cut));
        Assert.Equal([HelpText, ErrorText], Described(cut));
    }

    /// <summary>
    /// A field's own extra ids keep their place around the shell's help and error ids: an external
    /// description and a unit ahead of them, a character counter and a required marker after them.
    /// </summary>
    [Fact]
    public async Task A_text_input_lists_an_external_description_ahead_of_its_help_and_error()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsTextInputField>(p => p
            .Add(c => c.Id, "f").Add(c => c.AriaDescribedBy, "row-hint")
            .Add(c => c.Help, HelpText).Add(c => c.Error, ErrorText));

        Assert.Equal("row-hint f-help f-help-error", cut.Find("input").GetAttribute("aria-describedby"));
    }

    [Fact]
    public async Task A_number_field_lists_an_external_description_and_its_unit_ahead_of_its_error()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsNumberField>(p => p
            .Add(c => c.Id, "f").Add(c => c.AriaDescribedBy, "row-hint").Add(c => c.Unit, "%")
            .Add(c => c.Error, ErrorText));

        Assert.Equal("row-hint f-unit f-help", cut.Find("input").GetAttribute("aria-describedby"));
    }

    [Fact]
    public async Task A_note_field_lists_its_counter_after_its_help_and_error()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsNoteField>(p => p
            .Add(c => c.Id, "f").Add(c => c.AriaDescribedBy, "a b a").Add(c => c.MaxLength, 10)
            .Add(c => c.Help, HelpText).Add(c => c.Error, ErrorText));

        Assert.Equal("a b f-help f-help-error f-count", cut.Find("textarea").GetAttribute("aria-describedby"));
    }

    [Fact]
    public async Task A_required_type_select_lists_its_required_marker_after_its_help()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsTypeSelect>(p => p
            .Add(c => c.Id, "f").Add(c => c.Required, true)
            .Add(c => c.Types, [new OdsTypeOption { Key = "A", Label = "A", Icon = "label", Color = "#888888", Soft = "#88888833" }])
            .Add(c => c.Help, HelpText));

        Assert.Equal("f-help f-req", cut.Find("[aria-describedby]").GetAttribute("aria-describedby"));
    }

    /// <summary>
    /// The shared helper names exactly the ids the shell renders, for every help/error combination.
    /// </summary>
    [Theory]
    [InlineData(false, false, null)]
    [InlineData(true, false, "f-help")]
    [InlineData(false, true, "f-help")]
    [InlineData(true, true, "f-help f-help-error")]
    public async Task The_shared_helper_names_the_ids_the_shell_renders(bool hasHelp, bool hasError, string? expected)
    {
        Assert.Equal(expected, OdsFieldShell.DescribedBy("f", hasHelp, hasError));

        await using var ctx = NewContext();
        var shell = ctx.Render<OdsFieldShell>(p => p
            .Add(c => c.HtmlFor, "f")
            .Add(c => c.Help, hasHelp ? HelpText : null)
            .Add(c => c.Error, hasError ? ErrorText : null));
        var rendered = shell.FindAll(".odc-field-help").Select(line => line.Id).ToList();
        Assert.Equal(expected?.Split(' ') ?? [], rendered);
    }

    [Fact]
    public void The_shared_helper_skips_empty_extras_and_drops_repeats()
    {
        Assert.Equal("x f-help y", OdsFieldShell.DescribedBy("f", hasHelp: false, hasError: true,
            before: [null, "", " x ", "f-help"], after: ["y", "x"]));
        Assert.Null(OdsFieldShell.DescribedBy("f", hasHelp: false, hasError: false, before: [null, " "]));
    }

    /// <summary>
    /// With neither help nor an error there is nothing to describe the control, so it carries no
    /// <c>aria-describedby</c> at all rather than one naming a <c>{id}-help</c> that never renders.
    /// </summary>
    [Fact]
    public async Task A_reference_field_with_neither_help_nor_error_is_not_described()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsReferenceNumberField>(p => p.Add(c => c.Label, "Reference").Add(c => c.Help, ""));

        Assert.Empty(Lines(As(cut)));
        Assert.Null(cut.Find("input").GetAttribute("aria-describedby"));
    }

    /// <summary>
    /// The reference field's own live check (an over-long value here) reaches the shell through the
    /// same path as an outside error: shown under the help, and named after it by the control.
    /// </summary>
    [Fact]
    public async Task A_reference_live_error_and_help_both_render_and_both_describe_the_control()
    {
        var tooLong = new string('A', OdsReferenceNumberRules.MaxLength + 6);
        var live = OdsReferenceNumberRules.Validate(tooLong)?.Message;
        Assert.False(string.IsNullOrEmpty(live));

        await using var ctx = NewContext();
        var cut = As(ctx.Render<OdsReferenceNumberField>(p => p
            .Add(c => c.Label, "Reference")
            .Add(c => c.Help, HelpText)
            .Add(c => c.Value, tooLong)));

        Assert.Equal([HelpText, live!], Lines(cut));
        Assert.Equal([HelpText, live!], Described(cut));
    }

    [Fact]
    public async Task A_coordinate_error_is_styled_and_announced_as_an_error()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsCoordinateField>(p => p.Add(c => c.Help, HelpText).Add(c => c.Error, ErrorText));

        var line = cut.Find(".odc-field-help.error");
        Assert.Equal("alert", line.GetAttribute("role"));
        Assert.Equal(ErrorText, line.TextContent.Trim());
    }

    [Fact]
    public async Task A_coordinate_help_line_is_not_an_alert()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsCoordinateField>(p => p.Add(c => c.Help, HelpText));

        var line = cut.Find(".odc-field-help");
        Assert.False(line.ClassList.Contains("error"));
        Assert.Null(line.GetAttribute("role"));
    }

    private static IRenderedComponent<IComponent> Render(BunitContext ctx, string field, string? help, string error) =>
        field switch
        {
            "text" => As(ctx.Render<OdsTextInputField>(p => p.Add(c => c.Label, "Text").Add(c => c.Help, help).Add(c => c.Error, error))),
            "number" => As(ctx.Render<OdsNumberField>(p => p.Add(c => c.Label, "Number").Add(c => c.Help, help).Add(c => c.Error, error))),
            "money" => As(ctx.Render<OdsMoneyField>(p => p.Add(c => c.Label, "Money").Add(c => c.Currency, "NOK").Add(c => c.Help, help).Add(c => c.Error, error))),
            "amount" => As(ctx.Render<OdsAmountField>(p => p.Add(c => c.Label, "Amount").Add(c => c.Help, help).Add(c => c.Error, error))),
            "note" => As(ctx.Render<OdsNoteField>(p => p.Add(c => c.Label, "Note").Add(c => c.Help, help).Add(c => c.Error, error))),
            "type" => As(ctx.Render<OdsTypeSelect>(p => p
                .Add(c => c.Label, "Type")
                .Add(c => c.Types, [new OdsTypeOption { Key = "A", Label = "A", Icon = "label", Color = "#888888", Soft = "#88888833" }])
                .Add(c => c.Help, help).Add(c => c.Error, error))),
            "reference" => As(ctx.Render<OdsReferenceNumberField>(p => p.Add(c => c.Label, "Reference").Add(c => c.Help, help ?? HelpText).Add(c => c.Error, error))),
            "stepper" => As(ctx.Render<OdsStepperField>(p => p.Add(c => c.Label, "Stepper").Add(c => c.Help, help).Add(c => c.Error, error))),
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

    private static IRenderedComponent<IComponent> As<T>(IRenderedComponent<T> cut) where T : IComponent =>
        (IRenderedComponent<IComponent>)(object)cut;

    private static List<string> Lines(IRenderedComponent<IComponent> cut) =>
        cut.FindAll(".odc-field-help").Select(line => line.TextContent.Trim()).ToList();

    /// <summary>The texts of the elements the control's <c>aria-describedby</c> names, in order; a dangling id fails.</summary>
    private static List<string> Described(IRenderedComponent<IComponent> cut)
    {
        var ids = cut.Find("[aria-describedby]").GetAttribute("aria-describedby")!
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(id => !id.EndsWith("-req", StringComparison.Ordinal));
        return ids.Select(id => cut.Find($"#{id}").TextContent.Trim()).ToList();
    }

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Render<MudPopoverProvider>();
        return ctx;
    }
}
