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

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<OdsSelect>(1);
            builder.AddComponentParameter(2, nameof(OdsSelect.Label), "Format");
            builder.AddComponentParameter(3, nameof(OdsSelect.Value), Value);
            builder.AddComponentParameter(4, nameof(OdsSelect.Options), Options);
            builder.AddComponentParameter(5, nameof(OdsSelect.Prefix), Prefix);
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
}
