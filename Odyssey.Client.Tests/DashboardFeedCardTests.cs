using Bunit;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Pages.Internet;
using Odyssey.Dtos.Authorization;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Each dashboard hosting the Feed card shows it to news readers only, keeps the card's settings under its own
/// dashboard, and lets ✓ and Mark all read through only with <c>news.update</c>.
/// </summary>
public class DashboardFeedCardTests
{
    static DashboardFeedCardTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    public static TheoryData<DashboardKind> Hosts => [DashboardKind.Finance, DashboardKind.Library];

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task A_news_reader_gets_the_card_under_the_dashboards_own_settings_and_without_update(DashboardKind dashboard)
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.NewsRead);

        var page = Render(ctx, dashboard);

        page.WaitForAssertion(() => Assert.Single(page.FindComponents<FeedCard>()));
        var feed = page.FindComponent<FeedCard>().Instance;
        Assert.Equal((dashboard, false), (feed.Dashboard, feed.CanUpdate));
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task News_update_reaches_the_card(DashboardKind dashboard)
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.NewsRead, PermissionClaims.NewsUpdate);

        var page = Render(ctx, dashboard);

        page.WaitForAssertion(() => Assert.Single(page.FindComponents<FeedCard>()));
        Assert.True(page.FindComponent<FeedCard>().Instance.CanUpdate);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task Without_news_read_the_dashboard_drops_the_card_even_with_update(DashboardKind dashboard)
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.NewsUpdate);

        var page = Render(ctx, dashboard);

        Assert.Single(page.FindAll("h1"));
        Assert.Empty(page.FindComponents<FeedCard>());
    }

    private static IRenderedComponent<Bunit.Rendering.ContainerFragment> Render(BunitContext ctx, DashboardKind dashboard)
    {
        var page = dashboard switch
        {
            DashboardKind.Finance => typeof(FinanceDashboard),
            DashboardKind.Library => typeof(LibraryDashboard),
            _ => throw new ArgumentOutOfRangeException(nameof(dashboard)),
        };
        return ctx.Render(b =>
        {
            b.OpenComponent(0, page);
            b.CloseComponent();
        });
    }
}
