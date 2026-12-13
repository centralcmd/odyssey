using Bunit;
using Odyssey.Client.Layout;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The rail has no light/dark toggle (design system, AppShell.jsx): the theme is set in User → Preferences only,
/// so the rail ends with the active module's page buttons.
/// </summary>
[Trait("Category", "SourceLint")]
public class NavRailThemeToggleTests
{
    [Theory]
    [InlineData("finance/dashboard")]
    [InlineData("journal/dashboard")]
    [InlineData("preferences")]
    public async Task The_rail_offers_no_theme_toggle(string current)
    {
        await using var ctx = new BunitContext();
        var cut = ctx.Render<NavRail>(p => p
            .Add(r => r.Current, current)
            .Add(r => r.CanView, _ => true));

        Assert.Empty(cut.FindAll(".odn-foot"));
        Assert.DoesNotContain(cut.FindAll("button"), b =>
            (b.GetAttribute("aria-label") ?? string.Empty).Contains("mode", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(cut.FindAll("button .material-icons"), icon =>
            icon.TextContent.Trim() is "light_mode" or "dark_mode");
    }

    [Fact]
    public void The_component_stylesheet_no_longer_styles_the_rail_foot()
    {
        var css = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "css", "odyssey-components.css"));
        Assert.DoesNotContain(".odn-foot", css);
    }
}
