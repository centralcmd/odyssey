using Bunit;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// A typeset mark in an icon's slot takes the <c>glyph</c> class, which sets it in the text font and
/// centres it. Without it "§" is laid on the icon font's baseline and sits low in the event rail's circle.
/// </summary>
public class OdsIconFontTests
{
    [Theory]
    [InlineData("attach_file", "material-icons")]
    [InlineData("10k", "material-icons")]
    [InlineData(null, "material-icons")]
    [InlineData("", "material-icons")]
    [InlineData("§", "material-icons glyph")]
    public void The_class_tells_a_ligature_from_a_mark(string? icon, string expected) =>
        Assert.Equal(expected, OdsIconFont.Class(icon));

    [Theory]
    [InlineData(ContractEventType.TermChanged, true)]
    [InlineData(ContractEventType.Signed, false)]
    public async Task Only_a_mark_is_centred_on_the_event_rail(ContractEventType type, bool glyph)
    {
        await using var ctx = new BunitContext();
        var cut = ctx.Render<OdsEventRailItem>(p => p.Add(i => i.Icon, OdsTypeRegistries.ContractEventTypeOf(type).Icon));

        Assert.Equal(glyph, cut.Find(".odc-er-node > .material-icons").ClassList.Contains("glyph"));
    }

    [Theory]
    [InlineData(ContractEventType.TermChanged, true)]
    [InlineData(ContractEventType.Signed, false)]
    public async Task Only_a_mark_is_centred_in_the_type_select(ContractEventType type, bool glyph)
    {
        await using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var option = OdsTypeRegistries.ContractEventTypeOf(type);
        var popover = ctx.Render<MudPopoverProvider>();

        var cut = ctx.Render<OdsTypeSelect>(p => p.Add(s => s.Types, [option]).Add(s => s.Value, option.Key));

        cut.Find("button.odc-select-trigger").Click();

        Assert.Equal(glyph, cut.Find(".odc-select-trigger .odc-opt-icon").ClassList.Contains("glyph"));
        Assert.Equal(glyph, popover.Find("[role='menuitemradio'] .odc-opt-icon").ClassList.Contains("glyph"));
    }
}
