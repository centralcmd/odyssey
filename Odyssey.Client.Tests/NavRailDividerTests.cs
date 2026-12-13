using AngleSharp.Dom;
using Bunit;
using Odyssey.Client.Layout;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The module rail has one divider, under the module label, and none between a module's page groups (design system,
/// AppShell.jsx): Finance's Money, Commitments and Reference, and the dashboards' own groups, run on as one
/// column of buttons.
/// </summary>
[Trait("Category", "SourceLint")]
public class NavRailDividerTests
{
    [Theory]
    [InlineData("finance/dashboard")]
    [InlineData("journal/dashboard")]
    [InlineData("library/dashboard")]
    [InlineData("account")]
    [InlineData("settings")]
    public async Task The_rail_draws_only_the_divider_under_the_module_label(string current)
    {
        await using var ctx = new BunitContext();
        var cut = ctx.Render<NavRail>(p => p
            .Add(r => r.Current, current)
            .Add(r => r.CanView, _ => true));

        var divider = Assert.Single(cut.FindAll(".odn-divider"));
        Assert.Contains("odn-modlabel", divider.PreviousElementSibling!.ClassList);
        Assert.Empty(cut.FindAll(".odn-subdiv"));

        var module = NavModel.ModuleOf(current);
        Assert.Equal(NavModel.VisibleItems(module, _ => true).Select(p => p.Label),
            cut.FindAll("nav .odn-railbtn").Select(b => b.GetAttribute("aria-label")));
        Assert.All(cut.Find("nav").Children, c => Assert.Equal("BUTTON", c.TagName));
    }

    [Fact]
    public void The_component_stylesheet_no_longer_styles_a_group_divider()
    {
        var css = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "css", "odyssey-components.css"));
        Assert.DoesNotContain(".odn-subdiv", css);
    }
}
