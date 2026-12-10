using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Layout;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The news reader's navigation (issue #473 §3.1, AC 1; now in the Library module) and the per-user news catalogue cache (§8.3, AC 15).
/// </summary>
public class NewsNavigationAndCacheTests
{
    private static Func<NavPage, bool> Holding(params string[] claims) => page => page.Claim is null || claims.Contains(page.Claim);

    [Fact]
    public void The_news_reader_opens_the_library_rail_after_its_dashboard()
    {
        Assert.DoesNotContain(NavModel.All, m => m.Key == "internet");
        var pages = NavModel.All.Single(m => m.Key == "library").Groups.SelectMany(g => g.Items).ToList();
        Assert.Equal([("News", "news", "feed", PermissionClaims.NewsRead), ("Podcasts", "podcasts", "podcasts", PermissionClaims.NewsRead)],
            pages.Skip(1).Take(2).Select(p => (p.Label, p.Href, p.Icon, p.Claim)));
        var feeds = pages.Single(p => p.Key == "news-feeds");
        Assert.Equal(("Feeds", "news-feeds", "rss_feed", PermissionClaims.NewsRead), (feeds.Label, feeds.Href, feeds.Icon, feeds.Claim));
        var tags = pages.Single(p => p.Key == "news-tags");
        Assert.Equal(("News Tags", "news-tags", "local_offer", PermissionClaims.NewsRead), (tags.Label, tags.Href, tags.Icon, tags.Claim));
        Assert.Equal(pages.IndexOf(feeds) + 1, pages.IndexOf(tags));
    }

    [Fact]
    public void News_read_alone_shows_the_four_news_pages_beside_the_library_dashboard()
    {
        Assert.Equal(["library-dashboard"],
            NavModel.AllVisiblePages(Holding()).Where(hit => hit.ModuleKey == "library").Select(hit => hit.Page.Key));
        Assert.Equal(["library-dashboard", "news", "podcasts", "news-feeds", "news-tags"],
            NavModel.AllVisiblePages(Holding(PermissionClaims.NewsRead)).Where(hit => hit.ModuleKey == "library").Select(hit => hit.Page.Key));
        Assert.Equal("library", NavModel.ModuleOf("news").Key);
        Assert.Equal("journal", NavModel.ModuleOf("weather-points").Key);
    }

    [Fact]
    public void The_feeds_route_does_not_highlight_news() =>
        Assert.Equal("news-feeds", NavModel.All.Single(m => m.Key == "library").Groups.SelectMany(g => g.Items)
            .Single(p => NavModel.IsActive(p, "news-feeds")).Href);

    private sealed class SwitchableAuth : AuthenticationStateProvider
    {
        public string UserId { get; set; } = "alice";

        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserId)], "test"))));

        public void SignIn(string id)
        {
            UserId = id;
            NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
        }
    }

    [Fact]
    public async Task The_cache_is_cleared_when_the_signed_in_user_changes()
    {
        var tags = new Mock<ITagsApiClient<ExistingNewsTag>>();
        var reads = 0;
        tags.Setup(n => n.ListAllAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ApiResult<List<ExistingNewsTag>>.Success([new() { NewsTagId = Guid.NewGuid(), Name = $"read {++reads}" }], HttpStatusCode.OK));
        var auth = new SwitchableAuth();
        using var cache = new NewsCatalogueCache(Mock.Of<INewsApiClient>(), tags.Object, auth);

        var first = await cache.GetTagsAsync();
        var again = await cache.GetTagsAsync();
        Assert.Same(first.Value, again.Value);

        auth.SignIn("bob");
        var bob = await cache.GetTagsAsync();

        Assert.NotSame(first.Value, bob.Value);
        Assert.Equal("read 2", bob.Value!.Single().Name);
    }

    [Fact]
    public async Task A_different_user_never_sees_the_previous_users_read_even_without_the_event()
    {
        var news = new Mock<INewsApiClient>();
        var reads = 0;
        news.Setup(n => n.GetCatalogueAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ApiResult<List<NewsFeedCatalogueEntry>>.Success([new() { Id = Guid.NewGuid(), DisplayTitle = $"read {++reads}" }], HttpStatusCode.OK));
        var auth = new SwitchableAuth();
        using var cache = new NewsCatalogueCache(news.Object, Mock.Of<ITagsApiClient<ExistingNewsTag>>(), auth);

        await cache.GetCatalogueAsync();
        auth.UserId = "bob";

        Assert.Equal("read 2", (await cache.GetCatalogueAsync()).Value!.Single().DisplayTitle);
    }

    [Fact]
    public async Task A_failure_is_never_cached()
    {
        var tags = new Mock<ITagsApiClient<ExistingNewsTag>>();
        tags.SetupSequence(n => n.ListAllAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingNewsTag>>.Failure(HttpStatusCode.ServiceUnavailable, new ApiProblem { Code = NewsErrorCodes.Busy }))
            .ReturnsAsync(ApiResult<List<ExistingNewsTag>>.Success([], HttpStatusCode.OK));
        using var cache = new NewsCatalogueCache(Mock.Of<INewsApiClient>(), tags.Object, new SwitchableAuth());

        Assert.False((await cache.GetTagsAsync()).IsSuccess);
        Assert.True((await cache.GetTagsAsync()).IsSuccess);
    }
}
