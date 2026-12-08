using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// OdsInlineSelect's quiet trigger and an option's list note (design system · components/Select <c>quiet</c> and
/// <c>options[].hint</c>; the dashboard weather card's place picker). Quiet changes only the chrome, and a note is
/// drawn in the open list only — never on the trigger.
/// </summary>
public class OdsInlineSelectQuietTests
{
    private static readonly IReadOnlyList<OdsOption> Options =
    [
        new("", "Oslo") { Note = "Household default" },
        new("cabin", "Cabin"),
    ];

    private sealed class Host : ComponentBase
    {
        [Parameter] public bool Quiet { get; set; }
        [Parameter] public string? Label { get; set; }
        [Parameter] public string? Prefix { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<OdsInlineSelect>(1);
            builder.AddComponentParameter(2, nameof(OdsInlineSelect.Value), "");
            builder.AddComponentParameter(3, nameof(OdsInlineSelect.Options), Options);
            builder.AddComponentParameter(4, nameof(OdsInlineSelect.Quiet), Quiet);
            builder.AddComponentParameter(5, nameof(OdsInlineSelect.Label), Label);
            builder.AddComponentParameter(6, nameof(OdsInlineSelect.Prefix), Prefix);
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
    public async Task Without_Quiet_the_trigger_keeps_its_chrome()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Prefix, "View"));

        Assert.DoesNotContain("quiet", cut.Find("button.odc-rpp-trigger").ClassList);
        Assert.DoesNotContain("quiet", cut.Find(".odc-rpp").ClassList);
    }

    [Fact]
    public async Task Quiet_marks_the_trigger_and_names_it_by_its_value_then_its_label()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Quiet, true).Add(h => h.Label, "Weather point"));

        var trigger = cut.Find("button.odc-rpp-trigger");
        Assert.Contains("quiet", trigger.ClassList);
        Assert.Contains("quiet", cut.Find(".odc-rpp").ClassList);
        Assert.Equal("Oslo", trigger.QuerySelector("b")!.TextContent);
        Assert.Equal("Oslo, Weather point", trigger.GetAttribute("aria-label"));
    }

    [Fact]
    public async Task A_note_is_drawn_in_the_open_list_only_and_only_for_the_option_that_has_one()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Quiet, true).Add(h => h.Label, "Weather point"));
        Assert.Empty(cut.FindAll(".odc-typesel-note"));

        cut.Find("button.odc-rpp-trigger").Click();
        cut.Render();

        var rows = cut.FindAll("[role='menuitemradio']");
        Assert.Equal(2, rows.Count);
        Assert.Equal("Household default", rows[0].QuerySelector(".odc-typesel-note")!.TextContent);
        Assert.Null(rows[1].QuerySelector(".odc-typesel-note"));
        Assert.Null(cut.Find("button.odc-rpp-trigger").QuerySelector(".odc-typesel-note"));
    }
}
