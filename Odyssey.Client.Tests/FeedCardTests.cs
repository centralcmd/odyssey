using System.Net;
using Bunit;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Internet;
using Odyssey.Dtos.Internet;
using Xunit;
using static Odyssey.Client.Tests.NewsPageTestContext;
using static Odyssey.Client.Tests.NewsPageTests;

namespace Odyssey.Client.Tests;

/// <summary>
/// The dashboard Feed card (design system · Dashboard.jsx FeedCard, docs/components-feed-card.md): article feeds only
/// in the picker, unread articles from the chosen feeds within the age limit, ✓ marks one read (and puts it back on a
/// failure), ⋮ Mark all read, and no ✓ or ⋮ without news.update.
/// </summary>
public class FeedCardTests
{
    private static readonly Guid Chosen = Guid.NewGuid();

    private static NewsPageTestContext Context(FeedCardSettings? kept, params NewsArticleSummary[] articles)
    {
        var context = new NewsPageTestContext();
        context.News.Setup(n => n.GetCatalogueAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new List<NewsFeedCatalogueEntry>
            {
                CatalogueFeed("Market notes", id: Chosen),
                CatalogueFeed("A podcast", f => f.Kind = NewsFeedKind.Podcast),
                CatalogueFeed("Old archive", f => f.State = NewsFeedState.Archived),
            }));
        context.State.Setup(s => s.LoadAsync<FeedCardSettings>(FeedCard.PageStateKey)).ReturnsAsync(kept);
        context.News.Setup(n => n.ListArticlesAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Page(articles, total: articles.Length + 2)));
        return context;
    }

    private static FeedCardSettings ChosenFeed() => new() { FeedIds = [Chosen.ToString()] };

    private static IRenderedComponent<Bunit.Rendering.ContainerFragment> Render(NewsPageTestContext context, bool canUpdate = true) =>
        context.Render<FeedCard>(new Dictionary<string, object?> { [nameof(FeedCard.CanUpdate)] = canUpdate });

    [Fact]
    public async Task Offers_only_live_article_feeds_and_asks_nothing_until_one_is_chosen()
    {
        await using var context = Context(null);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Contains("Choose article feeds in the Feed picker above.", cut.Markup, StringComparison.Ordinal));
        var picker = cut.FindComponent<OdsMultiSelect>().Instance;
        Assert.Equal(["Market notes"], picker.Options.Select(o => o.Label));
        Assert.Equal("Feed", picker.Label);
        Assert.Empty(cut.FindAll(".fd-count"));
        context.News.Verify(n => n.ListArticlesAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Lists_unread_articles_of_the_chosen_feeds_within_the_age_limit()
    {
        NewsArticleListFilter? asked = null;
        int? limit = null;
        await using var context = Context(ChosenFeed(), Article("Rates held"), Article("Patch notes"));
        context.News.Setup(n => n.ListArticlesAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), null, It.IsAny<CancellationToken>()))
            .Callback((NewsArticleListFilter f, int l, string? _, CancellationToken _) => (asked, limit) = (f, l))
            .ReturnsAsync(Ok(Page([Article("Rates held"), Article("Patch notes")], total: 4)));
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("li.fd-row").Count));
        Assert.Equal([Chosen], asked!.FeedIds);
        Assert.Equal([NewsArticleReadStatus.Unread], asked.Statuses);
        Assert.Equal(Now.AddHours(-FeedCard.DefaultMaxAgeHours), asked.From);
        Assert.Equal(FeedCard.DefaultMaxItems, limit);
        Assert.Equal("4 unread", cut.Find(".fd-count").TextContent);

        var link = cut.Find("li.fd-row a.fd-title");
        Assert.Equal("Rates held", link.TextContent);
        Assert.Equal("_blank", link.GetAttribute("target"));
        Assert.Equal("noopener noreferrer", link.GetAttribute("rel"));
        Assert.Contains("Example News", cut.Find("li.fd-row .fd-src").TextContent, StringComparison.Ordinal);
        Assert.Equal("Mark read: Rates held", cut.Find("li.fd-row .fd-tick button").GetAttribute("aria-label"));
    }

    [Fact]
    public async Task Tick_marks_the_article_read_and_drops_its_row()
    {
        var first = Article("Rates held");
        await using var context = Context(ChosenFeed(), first, Article("Patch notes"));
        context.News.Setup(n => n.SetReadAsync(first.Id, true, It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("li.fd-row").Count));
        context.News.Setup(n => n.ListArticlesAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Page([Article("Patch notes")], total: 1)));

        await cut.InvokeAsync(() => cut.Find("button[aria-label='Mark read: Rates held']").Click());

        cut.WaitForAssertion(() => Assert.DoesNotContain("Rates held", cut.Markup, StringComparison.Ordinal));
        context.News.Verify(n => n.SetReadAsync(first.Id, true, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_refused_tick_puts_the_row_back_and_says_so()
    {
        var first = Article("Rates held");
        await using var context = Context(ChosenFeed(), first);
        context.News.Setup(n => n.SetReadAsync(first.Id, true, It.IsAny<CancellationToken>())).ReturnsAsync(Fail(HttpStatusCode.InternalServerError));
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));

        await cut.InvokeAsync(() => cut.Find("button[aria-label='Mark read: Rates held']").Click());

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t mark “Rates held” read", cut.Markup, StringComparison.Ordinal));
        Assert.Single(cut.FindAll("li.fd-row"));
        Assert.Equal("3 unread", cut.Find(".fd-count").TextContent);
    }

    [Fact]
    public async Task Mark_all_read_marks_the_listed_scope_as_of_the_page()
    {
        NewsArticleListFilter? marked = null;
        DateTime? asOf = null;
        await using var context = Context(ChosenFeed(), Article("Rates held"));
        context.News.Setup(n => n.MarkReadAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Callback((NewsArticleListFilter f, DateTime a, CancellationToken _) => (marked, asOf) = (f, a))
            .ReturnsAsync(Ok(new MarkNewsReadResult { MarkedCount = 3, HasMore = false }));
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));
        context.News.Setup(n => n.ListArticlesAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Page([], total: 0)));

        var menu = cut.FindComponent<OdsMenu>().Instance;
        Assert.Equal("Feed actions", menu.AriaLabel);
        await cut.InvokeAsync(() => menu.Items.Single(i => i.Label == "Mark all read").OnClick.InvokeAsync());

        cut.WaitForAssertion(() => Assert.Contains("All caught up.", cut.Markup, StringComparison.Ordinal));
        Assert.Equal([Chosen], marked!.FeedIds);
        Assert.Equal([NewsArticleReadStatus.Unread], marked.Statuses);
        Assert.Equal(Now.UtcDateTime, asOf);
    }

    [Fact]
    public async Task Without_news_update_there_is_no_tick_and_no_menu()
    {
        await using var context = Context(ChosenFeed(), Article("Rates held"));
        var cut = Render(context, canUpdate: false);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));
        Assert.Empty(cut.FindAll(".fd-tick"));
        Assert.Empty(cut.FindComponents<OdsMenu>());
        Assert.NotNull(cut.Find("button[aria-label='Feed settings']"));
    }

    [Fact]
    public async Task A_failed_load_offers_retry()
    {
        await using var context = Context(ChosenFeed());
        context.News.Setup(n => n.ListArticlesAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<NewsArticlePage>(HttpStatusCode.InternalServerError));
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Equal("alert", cut.Find(".fd-msg").GetAttribute("role")));
        context.News.Setup(n => n.ListArticlesAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Page([Article("Rates held")])));
        await cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Contains("Retry", StringComparison.Ordinal)).Click());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));
    }

    [Fact]
    public async Task Choosing_a_feed_saves_it_and_loads()
    {
        await using var context = Context(null, Article("Rates held"));
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Contains("Choose article feeds", cut.Markup, StringComparison.Ordinal));

        var picker = cut.FindComponent<OdsMultiSelect>().Instance;
        await cut.InvokeAsync(() => picker.ValuesChanged.InvokeAsync([Chosen.ToString()]));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));
        context.State.Verify(s => s.QueueSave(FeedCard.PageStateKey, It.Is<FeedCardSettings>(k => k.FeedIds.SequenceEqual(new[] { Chosen.ToString() }))), Times.Once);
    }

    [Theory]
    [InlineData(5, 72, 5, 72)]
    [InlineData(12, 0, 12, 0)]
    [InlineData(7, 50, FeedCard.DefaultMaxItems, FeedCard.DefaultMaxAgeHours)]
    public void Kept_settings_outside_the_offered_choices_fall_back_to_the_defaults(int items, int age, int wantItems, int wantAge)
    {
        var normal = FeedCard.Normalise(new FeedCardSettings { MaxItems = items, MaxAgeHours = age });
        Assert.Equal((wantItems, wantAge), (normal.MaxItems, normal.MaxAgeHours));
    }

    [Fact]
    public void Home_shows_the_card_to_news_readers_and_passes_news_update() =>
        Assert.Contains("<Odyssey.Client.Pages.Internet.FeedCard CanUpdate=\"_canUpdateNews\" />",
            File.ReadAllText(SourcePath("Odyssey.Client", "Pages", "Finance", "Home.razor")), StringComparison.Ordinal);

    private static string SourcePath(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Odyssey.sln")))
        {
            dir = dir.Parent;
        }

        return Path.Combine([dir!.FullName, .. parts]);
    }
}
