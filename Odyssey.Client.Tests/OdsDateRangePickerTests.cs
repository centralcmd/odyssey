using Bunit;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Each end of the range has its own accessible name, so a screen-reader user can tell the two inputs apart once a
/// date replaces the placeholder (WCAG 4.1.2; accessibility review on PR #702). The name derives from the caption,
/// so every filter bar that passes a <c>Label</c> (Photos, Journal, Instrument prices, the run history) gets one.
/// </summary>
public class OdsDateRangePickerTests
{
    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Render<MudPopoverProvider>();
        return ctx;
    }

    private static List<string?> NamesOf(IRenderedComponent<OdsDateRangePicker> cut) =>
        [.. cut.FindComponents<OdsDatePicker>().Select(p => p.Instance.AriaLabel)];

    [Fact]
    public async Task Each_input_is_named_from_the_caption()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsDateRangePicker>(p => p.Add(r => r.Label, "Taken"));

        Assert.Equal<string?>(["Taken from", "Taken to"], NamesOf(cut));
    }

    [Fact]
    public async Task Explicit_names_win_over_the_caption()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsDateRangePicker>(p => p
            .Add(r => r.Label, "Taken")
            .Add(r => r.FromAriaLabel, "Earliest day")
            .Add(r => r.ToAriaLabel, "Latest day"));

        Assert.Equal<string?>(["Earliest day", "Latest day"], NamesOf(cut));
    }

    [Fact]
    public async Task Without_a_caption_the_inputs_have_no_own_name()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsDateRangePicker>();

        Assert.All(NamesOf(cut), Assert.Null);
        Assert.Equal(2, NamesOf(cut).Count);
    }
}
