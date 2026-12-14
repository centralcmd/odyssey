using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Where a routed page lives and what it is called (CLAUDE.md, "Placement for new client code"; issue #719
/// OT-6): every routed page sits in a feature folder under <c>Pages/</c>, never loose in its root, and none is
/// named <c>*Card</c>, the name the old list pages carried before they became <c>*Page</c>.
/// </summary>
[Trait("Category", "SourceLint")]
public class PagePlacementSourceLintTests
{
    private static readonly string PagesRoot = Path.Combine(ClientSource.Root, "Pages");

    private static IEnumerable<string> RoutedPages() =>
        ClientSource.RazorFiles()
            .Where(file => File.ReadLines(file).Any(line => line.TrimStart().StartsWith("@page ", StringComparison.Ordinal)));

    [Fact]
    public void Routed_pages_are_found()
    {
        Assert.Contains(RoutedPages(), file => Path.GetFileName(file) == "SettingsPage.razor");
    }

    [Fact]
    public void No_routed_page_sits_loose_in_the_pages_root()
    {
        var loose = RoutedPages()
            .Where(file => string.Equals(Path.GetDirectoryName(file), PagesRoot, StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(loose.Count == 0, "Routed pages loose in Pages/: " + string.Join(", ", loose));
    }

    [Fact]
    public void No_routed_page_is_named_card()
    {
        var cards = RoutedPages()
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name!.EndsWith("Card", StringComparison.Ordinal))
            .ToList();

        Assert.True(cards.Count == 0, "Routed pages named *Card (name them *Page): " + string.Join(", ", cards));
    }
}
