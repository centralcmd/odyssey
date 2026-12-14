using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The source-text half of <see cref="FeedCardTests"/>: the card's line-break styling, which lives in scoped CSS that
/// bUnit does not apply. Where the dashboards place the card is rendered in <see cref="DashboardFeedCardTests"/>.
/// </summary>
[Trait("Category", "SourceLint")]
public class FeedCardSourceLintTests
{
    [Fact]
    public void The_text_keeps_its_line_breaks()
    {
        Assert.Contains("white-space: pre-line;", File.ReadAllText(SourceTree.File("Odyssey.Client", "Pages", "Internet", "FeedCard.razor.css")), StringComparison.Ordinal);
    }
}
