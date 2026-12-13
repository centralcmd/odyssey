using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.Client.Layout;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Pages.Finance.Instruments;
using Odyssey.Client.Pages.Internet;
using Odyssey.Client.Pages.Weather;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// One dashboard per module, built from reusable widgets that keep their settings per dashboard (design system,
/// docs/components-dashboards.md): the page-state keys, the one-time carry-over from the single dashboard's
/// <c>home-*</c> keys, the "/" redirect and the Journal and Library dashboards.
/// </summary>
[Trait("Category", "SourceLint")]
public class DashboardsTests
{
    static DashboardsTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private sealed record Kept(string Value);

    // ── Keys ──────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(DashboardKind.Finance, BudgetWidget, "finance-dashboard-budget-page")]
    [InlineData(DashboardKind.Finance, ExchangeRatesWidget, "finance-dashboard-exchange-rates-page")]
    [InlineData(DashboardKind.Finance, InstrumentPricesWidget, "finance-dashboard-instrument-prices-page")]
    [InlineData(DashboardKind.Finance, FeedWidget, "finance-dashboard-feed-page")]
    [InlineData(DashboardKind.Library, FeedWidget, "library-dashboard-feed-page")]
    [InlineData(DashboardKind.Journal, WeatherWidgetName, "journal-dashboard-weather-page")]
    [InlineData(DashboardKind.Journal, WeatherHistoryWidgetName, "journal-dashboard-weather-history-page")]
    public void A_widget_keeps_its_settings_under_its_dashboard(DashboardKind dashboard, string widget, string key) =>
        Assert.Equal(key, DashboardPageState.Key(dashboard, widget));

    private const string BudgetWidget = DashboardBudgetCard.Widget;
    private const string ExchangeRatesWidget = ExchangeRateHistoryCard.Widget;
    private const string InstrumentPricesWidget = InstrumentPriceHistoryCard.Widget;
    private const string FeedWidget = FeedCard.Widget;
    private const string WeatherWidgetName = WeatherWidget.Widget;
    private const string WeatherHistoryWidgetName = WeatherHistoryCard.Widget;

    [Theory]
    [InlineData(BudgetWidget, "home-budget-page")]
    [InlineData(ExchangeRatesWidget, "home-exchange-rates-page")]
    [InlineData(InstrumentPricesWidget, "home-instrument-prices-page")]
    [InlineData(FeedWidget, "home-feed-page")]
    [InlineData(WeatherWidgetName, "home-weather-page")]
    public void The_carried_over_key_is_the_single_dashboards(string widget, string legacy) =>
        Assert.Equal(legacy, DashboardPageState.LegacyKey(widget));

    // ── Carried over once ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_dashboard_with_its_own_state_never_reads_the_old_key()
    {
        var state = new Mock<IPageStateService>();
        state.Setup(s => s.LoadAsync<Kept>("library-dashboard-feed-page")).ReturnsAsync(new Kept("own"));

        var kept = await state.Object.LoadWidgetAsync<Kept>(DashboardKind.Library, FeedWidget);

        Assert.Equal("own", kept?.Value);
        state.Verify(s => s.LoadAsync<Kept>("home-feed-page"), Times.Never);
    }

    [Fact]
    public async Task A_dashboard_with_no_state_of_its_own_reads_the_old_key_and_copies_it_forward_once()
    {
        var state = new Mock<IPageStateService>();
        var old = new Kept("old");
        state.Setup(s => s.LoadAsync<Kept>("home-feed-page")).ReturnsAsync(old);

        var kept = await state.Object.LoadWidgetAsync<Kept>(DashboardKind.Finance, FeedWidget);

        Assert.Same(old, kept);
        state.Verify(s => s.QueueSave("finance-dashboard-feed-page", old), Times.Once);
        state.Verify(s => s.QueueSave("home-feed-page", It.IsAny<Kept>()), Times.Never);
    }

    [Fact]
    public async Task Nothing_kept_anywhere_is_null_and_saves_nothing()
    {
        var state = new Mock<IPageStateService>();

        Assert.Null(await state.Object.LoadWithFallbackAsync<Kept>("finance-dashboard-page", "home-page"));
        state.Verify(s => s.QueueSave(It.IsAny<string>(), It.IsAny<Kept>()), Times.Never);
    }

    /// <summary>Every widget that keeps a setting reads it through the carry-over, and never saves under a <c>home-*</c> key.</summary>
    [Theory]
    [InlineData("Pages/Finance/DashboardBudgetCard.razor.cs", "DashboardBudgetPageState")]
    [InlineData("Pages/Finance/ExchangeRateHistoryCard.razor.cs", "ExchangeRateHistoryPageState")]
    [InlineData("Pages/Finance/Instruments/InstrumentPriceHistoryCard.razor.cs", "InstrumentPriceHistoryPageState")]
    [InlineData("Pages/Internet/FeedCard.razor.cs", "FeedCardSettings")]
    [InlineData("Pages/Weather/WeatherWidget.razor.cs", "WeatherCardPageState")]
    public void Every_widget_loads_through_the_carry_over_and_saves_under_its_dashboard(string file, string state)
    {
        var code = File.ReadAllText(Path.Combine(ClientSource.Root, file));

        Assert.Contains($"PageState.LoadWidgetAsync<{state}>(Dashboard, Widget)", code, StringComparison.Ordinal);
        Assert.Contains("internal string PageStateKey => DashboardPageState.Key(Dashboard, Widget);", code, StringComparison.Ordinal);
        Assert.DoesNotContain("\"home-", code, StringComparison.Ordinal);
    }

    [Fact]
    public void The_finance_dashboard_reads_the_old_home_page_state_once_and_saves_under_its_own()
    {
        var code = File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "FinanceDashboard.razor.cs"));

        Assert.Contains("private const string PageStateKey = \"finance-dashboard-page\";", code, StringComparison.Ordinal);
        Assert.Contains("PageState.LoadWithFallbackAsync<HomePageState>(PageStateKey, LegacyPageStateKey)", code, StringComparison.Ordinal);
        Assert.Contains("PageState.QueueSave(PageStateKey,", code, StringComparison.Ordinal);
        Assert.DoesNotContain("QueueSave(LegacyPageStateKey", code, StringComparison.Ordinal);
    }

    // ── The Finance dashboard ─────────────────────────────────────────────────────────────────

    /// <summary>The design's order, top to bottom, with each widget placed for the Finance dashboard.</summary>
    [Fact]
    public void The_finance_dashboard_places_its_widgets_in_the_designs_order()
    {
        var markup = File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "FinanceDashboard.razor"));

        string[] order =
        [
            "<PageHeader Title=\"Finance\"",
            "<OdsLineChart",
            "<div class=\"dash-row\">",
            "<DashboardBudgetCard Dashboard=\"DashboardKind.Finance\"",
            "<ExchangeRateHistoryCard Dashboard=\"DashboardKind.Finance\"",
            "InstrumentPriceHistoryCard Dashboard=\"DashboardKind.Finance\"",
            "WatchlistCard",
            "<RecentTransactionsWidget Dashboard=\"DashboardKind.Finance\"",
            "FeedCard Dashboard=\"DashboardKind.Finance\"",
        ];
        var at = order.Select(token => markup.IndexOf(token, StringComparison.Ordinal)).ToList();

        Assert.DoesNotContain(-1, at);
        Assert.Equal(at.Order(), at);
        Assert.DoesNotContain("WeatherWidget", markup, StringComparison.Ordinal);
    }

    /// <summary>Asset and Liability allocation are two widgets: one well each, side by side in one row.</summary>
    [Fact]
    public void The_allocation_pair_is_two_single_wells_in_one_dashboard_row()
    {
        var markup = File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "FinanceDashboard.razor"));
        var row = markup[markup.IndexOf("<div class=\"dash-row\">", StringComparison.Ordinal)..];
        row = row[..row.IndexOf("</div>", StringComparison.Ordinal)];

        Assert.Contains("<OdsAllocationDonuts Class=\"odc-alloc-single\" ShowLiabilities=\"false\"", row, StringComparison.Ordinal);
        Assert.Contains("<OdsAllocationDonuts Class=\"odc-alloc-single\" ShowAssets=\"false\"", row, StringComparison.Ordinal);
        Assert.Contains("AriaLabel=\"Asset allocation settings\"", row, StringComparison.Ordinal);
        Assert.Contains("AriaLabel=\"Liability allocation settings\"", row, StringComparison.Ordinal);

        var css = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "css", "odyssey-components.css"));
        Assert.Contains(".odc-alloc-row.odc-alloc-single { grid-template-columns: minmax(0, 1fr); }", css, StringComparison.Ordinal);
        Assert.Contains(".dash-row { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1fr); gap: 14px;", css, StringComparison.Ordinal);
    }

    // ── The Journal dashboard ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_root_redirects_to_the_journal_dashboard()
    {
        await using var ctx = PageTestContext.Create();
        var nav = ctx.Services.GetRequiredService<NavigationManager>();

        ctx.Render<JournalDashboard>();

        Assert.Equal("journal/dashboard", nav.ToBaseRelativePath(nav.Uri));
        Assert.Equal(NavModel.HomeHref, nav.ToBaseRelativePath(nav.Uri));
        // Replacing the entry keeps Back from bouncing through "/".
        Assert.True(Assert.IsType<BunitNavigationManager>(nav).History.First().Options.ReplaceHistoryEntry);
    }

    [Fact]
    public async Task The_journal_dashboard_greets_the_reader_and_shows_the_weather_widget_with_its_own_settings()
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.WeatherRead);
        ctx.Services.GetRequiredService<NavigationManager>().NavigateTo("journal/dashboard");

        var page = ctx.Render<JournalDashboard>();

        Assert.StartsWith("Good ", page.Find("h1").TextContent.Trim(), StringComparison.Ordinal);
        Assert.Contains("Your journal at a glance", page.Markup, StringComparison.Ordinal);
        Assert.Equal(DashboardKind.Journal, page.FindComponent<WeatherWidget>().Instance.Dashboard);
        Assert.Equal(DashboardKind.Journal, page.FindComponent<WeatherHistoryCard>().Instance.Dashboard);
    }

    [Fact]
    public async Task Without_weather_read_the_journal_dashboard_keeps_its_header_and_drops_the_widget()
    {
        await using var ctx = PageTestContext.Create();
        ctx.Services.GetRequiredService<NavigationManager>().NavigateTo("journal/dashboard");

        var page = ctx.Render<JournalDashboard>();

        Assert.Single(page.FindAll("h1"));
        Assert.Empty(page.FindComponents<WeatherWidget>());
        Assert.Empty(page.FindComponents<WeatherHistoryCard>());
    }

    [Theory]
    [InlineData(9, "Ada", "Good morning, Ada")]
    [InlineData(12, "Ada", "Good afternoon, Ada")]
    [InlineData(18, "", "Good evening")]
    public void The_greeting_follows_the_hour(int hour, string first, string expected) =>
        Assert.Equal(expected, JournalDashboard.GreetingFor(hour, first));

    [Theory]
    [InlineData("ada.lovelace@example.com", "Ada")]
    [InlineData("grace_hopper", "Grace")]
    [InlineData("", "")]
    public void The_first_name_is_the_first_part_capitalised(string raw, string expected) =>
        Assert.Equal(expected, JournalDashboard.FirstNameFrom(raw));

    // ── The Library dashboard ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_library_dashboard_shows_the_feed_widget_with_its_own_settings_to_a_news_reader()
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.NewsRead);

        var page = ctx.Render<LibraryDashboard>();

        Assert.Equal("Library", page.Find("h1").TextContent.Trim());
        Assert.Contains("Books, recipes and news at a glance", page.Markup, StringComparison.Ordinal);
        var feed = page.FindComponent<FeedCard>().Instance;
        Assert.Equal((DashboardKind.Library, false), (feed.Dashboard, feed.CanUpdate));
    }

    [Fact]
    public async Task Without_news_read_the_library_dashboard_keeps_its_header_and_drops_the_feed()
    {
        await using var ctx = PageTestContext.Create();

        var page = ctx.Render<LibraryDashboard>();

        Assert.Equal("Library", page.Find("h1").TextContent.Trim());
        Assert.Empty(page.FindComponents<FeedCard>());
    }
}
