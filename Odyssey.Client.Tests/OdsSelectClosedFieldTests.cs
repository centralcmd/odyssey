using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The closed <see cref="OdsSelect"/> field starts at its left edge (design system · <i>Dropdowns</i>, "The closed
/// field"): the selected option's glyph and label come from the value itself, with nothing drawn before them but a
/// caller's prefix. The chevron at the right edge is drawn by the stylesheet on <c>.odc-select</c>.
/// </summary>
public class OdsSelectClosedFieldTests
{
    private static readonly IReadOnlyList<OdsOption> Options =
    [
        new("paperback", "Paperback") { Icon = "book" },
        new("other", "Other"),
    ];

    private sealed class Host : ComponentBase
    {
        [Parameter] public string Value { get; set; } = "";
        [Parameter] public string? Prefix { get; set; }
        [Parameter] public string? Label { get; set; } = "Format";
        [Parameter] public string? AriaLabel { get; set; }
        [Parameter] public string? Id { get; set; }
        [Parameter] public bool Required { get; set; }
        [Parameter] public string? Error { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<OdsSelect>(1);
            builder.AddComponentParameter(2, nameof(OdsSelect.Label), Label);
            builder.AddComponentParameter(3, nameof(OdsSelect.Value), Value);
            builder.AddComponentParameter(4, nameof(OdsSelect.Options), Options);
            builder.AddComponentParameter(5, nameof(OdsSelect.Prefix), Prefix);
            builder.AddComponentParameter(6, nameof(OdsSelect.AriaLabel), AriaLabel);
            builder.AddComponentParameter(7, nameof(OdsSelect.Id), Id);
            builder.AddComponentParameter(8, nameof(OdsSelect.Required), Required);
            builder.AddComponentParameter(9, nameof(OdsSelect.Error), Error);
            builder.CloseComponent();
        }
    }

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }

    [Fact]
    public async Task An_option_glyph_is_drawn_once_with_the_value_and_reserves_no_space_before_it()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Value, "paperback"));

        Assert.Empty(cut.FindAll(".mud-input-adornment-start"));
        var field = cut.Find("div.mud-input-slot[role=combobox]");
        Assert.Equal("book", Assert.Single(field.QuerySelectorAll(".odc-opt-icon")).TextContent);
        Assert.Contains("Paperback", field.TextContent);
    }

    [Fact]
    public async Task An_option_without_a_glyph_starts_at_the_same_edge()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Value, "other"));

        Assert.Empty(cut.FindAll(".mud-input-adornment-start"));
        Assert.Equal("Other", cut.Find("div.mud-input-slot[role=combobox]").TextContent.Trim());
    }

    [Fact]
    public async Task A_prefix_is_the_only_thing_drawn_before_the_value()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Value, "paperback").Add(h => h.Prefix, "Cover"));

        Assert.Equal("Cover", Assert.Single(cut.FindAll(".mud-input-adornment-start")).TextContent.Trim());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Cover")]
    public async Task Every_select_carries_the_class_that_draws_its_chevron(string? prefix)
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Value, "paperback").Add(h => h.Prefix, prefix));

        Assert.NotNull(cut.Find(".mud-select.odc-select .mud-input"));
    }

    /// <summary>The name is on the combobox itself: the input beside it is hidden, so a name there is never read.</summary>
    [Theory]
    [InlineData("Format", null, null, "Format")]
    [InlineData(null, "Cover", null, "Cover")]
    [InlineData(null, "Show", "Imports shown", "Imports shown")]
    [InlineData(null, null, "Weather point", "Weather point")]
    public async Task The_combobox_carries_the_accessible_name(string? label, string? prefix, string? ariaLabel, string expected)
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p
            .Add(h => h.Value, "paperback")
            .Add(h => h.Label, label)
            .Add(h => h.Prefix, prefix)
            .Add(h => h.AriaLabel, ariaLabel));

        Assert.Equal(expected, cut.Find("[role=combobox]").GetAttribute("aria-label"));
    }

    [Fact]
    public async Task The_combobox_keeps_its_name_when_the_value_is_cleared_and_follows_a_new_one()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Value, "paperback").Add(h => h.Label, null).Add(h => h.AriaLabel, "Unit"));

        // With no value MudSelect shows its input in place of the div, so the combobox is another element.
        cut.Render(p => p.Add(h => h.Value, "").Add(h => h.AriaLabel, "Unit of flour"));

        Assert.Equal("Unit of flour", cut.Find("[role=combobox]").GetAttribute("aria-label"));
    }

    /// <summary>An error summary focuses the first control inside the element with the field's id.</summary>
    [Theory]
    [InlineData("paperback")]
    [InlineData("")]
    public async Task An_id_names_an_element_that_holds_the_combobox(string value)
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Value, value).Add(h => h.Id, "bk-f-format"));

        Assert.NotNull(Assert.Single(cut.FindAll("#bk-f-format")).QuerySelector("[role=combobox]"));
    }

    /// <summary>A required MudSelect checks itself on blur, which must not clear an error the form still holds.</summary>
    [Theory]
    [InlineData("paperback", true)]
    [InlineData("paperback", false)]
    [InlineData("", true)]
    public async Task Leaving_the_field_keeps_the_forms_error_and_ties_it_to_the_combobox(string value, bool required)
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p
            .Add(h => h.Value, value)
            .Add(h => h.Required, required)
            .Add(h => h.Error, "Pick another format."));

        await cut.Find(".mud-select").FocusOutAsync();

        var combobox = cut.Find("[role=combobox]");
        Assert.Equal("true", combobox.GetAttribute("aria-invalid"));
        Assert.Equal(required ? "true" : "false", combobox.GetAttribute("aria-required"));
        Assert.Equal(required ? 1 : 0, cut.FindAll(".odc-select-required").Count);
        Assert.Contains("Pick another format.", cut.Find($"#{combobox.GetAttribute("aria-describedby")}").TextContent);
    }

    [Fact]
    public async Task A_corrected_field_drops_its_error_and_an_emptied_required_one_still_says_so()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p
            .Add(h => h.Value, "paperback")
            .Add(h => h.Required, true)
            .Add(h => h.Error, "Pick another format."));
        await cut.Find(".mud-select").FocusOutAsync();

        cut.Render(p => p.Add(h => h.Value, "other").Add(h => h.Error, null));
        await cut.Find(".mud-select").FocusOutAsync();

        Assert.Equal("false", cut.Find("[role=combobox]").GetAttribute("aria-invalid"));
        Assert.DoesNotContain("Pick another format.", cut.Markup);

        cut.Render(p => p.Add(h => h.Value, ""));
        await cut.Find(".mud-select").FocusOutAsync();

        Assert.Equal("true", cut.Find("[role=combobox]").GetAttribute("aria-invalid"));
    }
}
