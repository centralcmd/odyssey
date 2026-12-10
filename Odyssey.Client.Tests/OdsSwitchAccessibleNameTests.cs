using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// A label-less <see cref="OdsSwitch"/> is named on its input, whichever way the caller names it. An explicit
/// <c>aria-labelledby</c> passed even as null replaced the one MudSwitch derives from <c>AriaLabel</c>, so every
/// <c>AriaLabel</c> switch (the System settings toggles, a capacity field's "no limit", Preferences' Dark mode)
/// rendered with no accessible name.
/// </summary>
public class OdsSwitchAccessibleNameTests
{
    [Fact]
    public async Task An_aria_label_names_the_input()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsSwitch>(p => p.Add(s => s.AriaLabel, "Dark mode"));

        Assert.Equal("Dark mode", NameOf(cut));
    }

    [Fact]
    public async Task AriaLabelledBy_wins_over_a_stray_aria_labelledby()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsSwitch>(p => p
            .Add(s => s.AriaLabelledBy, "row-title")
            .AddUnmatched("aria-labelledby", "stray"));

        Assert.Equal("row-title", cut.Find("input").GetAttribute("aria-labelledby"));
    }

    [Fact]
    public async Task A_caller_attribute_reaches_the_input_when_no_name_parameter_is_set()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<OdsSwitch>(p => p.AddUnmatched("aria-labelledby", "caller-title"));

        Assert.Equal("caller-title", cut.Find("input").GetAttribute("aria-labelledby"));
    }

    private static string? NameOf(IRenderedComponent<OdsSwitch> cut)
    {
        var id = cut.Find("input").GetAttribute("aria-labelledby");
        Assert.False(string.IsNullOrEmpty(id));
        return cut.Find($"#{id}").TextContent.Trim();
    }

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }
}
