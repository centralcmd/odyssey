using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The dashboard Feed card's source-text checks, kept apart from the behavioural <see cref="FeedCardTests"/> so the
/// SourceLint trait covers only these: the row keeps its line breaks in CSS, and each dashboard hosts the card for news
/// readers with its own settings.
/// </summary>
[Trait("Category", "SourceLint")]
public class FeedCardSourceTests
{
    [Fact]
    public void A_rows_text_keeps_its_line_breaks()
    {
        Assert.Contains("white-space: pre-line;", File.ReadAllText(SourceTree.File("Odyssey.Client", "Pages", "Internet", "FeedCard.razor.css")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Finance", "FinanceDashboard", "Finance")]
    [InlineData("Dashboards", "LibraryDashboard", "Library")]
    public void A_dashboard_shows_the_card_to_news_readers_with_its_own_settings_and_passes_news_update(
        string folder, string page, string dashboard)
    {
        var markup = string.Join(' ', File.ReadAllText(SourceTree.File("Odyssey.Client", "Pages", folder, page + ".razor")).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var code = File.ReadAllText(SourceTree.File("Odyssey.Client", "Pages", folder, page + ".razor.cs"));

        Assert.Matches($@"@if \(_canReadNews\) \{{ <Odyssey\.Client\.Pages\.Internet\.FeedCard Dashboard=""DashboardKind\.{dashboard}"" CanUpdate=""_canUpdateNews"" />", markup);
        Assert.Contains("_canReadNews = user.HasPermission(PermissionClaims.NewsRead);", code, StringComparison.Ordinal);
        Assert.Contains("_canUpdateNews = user.HasPermission(PermissionClaims.NewsUpdate);", code, StringComparison.Ordinal);
    }
}
