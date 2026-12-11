using System.Net;
using Bunit;
using Moq;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Internet;
using Odyssey.Dtos;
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
        context.State.Setup(s => s.LoadAsync<FeedCardSettings>(DashboardPageState.Key(DashboardKind.Library, FeedCard.Widget))).ReturnsAsync(kept);
        context.News.Setup(n => n.ListArticleTextsAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Ok(Page(articles, total: articles.Length + 2)));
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
        context.News.Verify(n => n.ListArticleTextsAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Lists_unread_articles_of_the_chosen_feeds_within_the_age_limit()
    {
        NewsArticleListFilter? asked = null;
        int? limit = null;
        await using var context = Context(ChosenFeed(), Article("Rates held"), Article("Patch notes"));
        context.News.Setup(n => n.ListArticleTextsAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback((NewsArticleListFilter f, int l, int _, CancellationToken _) => (asked, limit) = (f, l))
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
        context.News.Setup(n => n.ListArticleTextsAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Page([Article("Patch notes"), Article("Fresh one")], total: 2)));

        await cut.InvokeAsync(() => cut.Find("button[aria-label='Mark read: Rates held']").Click());

        cut.WaitForAssertion(() => Assert.Contains("Fresh one", cut.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain(cut.FindAll("li.fd-row .fd-title"), t => t.TextContent == "Rates held");
        Assert.Equal("2 unread", cut.Find(".fd-count").TextContent);
        Assert.Equal("Marked read: Rates held. 3 unread.", cut.Find(".fd-announce").TextContent);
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
        context.News.Setup(n => n.ListArticleTextsAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Page([], total: 0)));

        var menu = cut.FindComponent<OdsMenu>().Instance;
        Assert.Equal("Feed actions", menu.AriaLabel);
        await cut.InvokeAsync(() => menu.Items.Single(i => i.Label == "Mark all read").OnClick.InvokeAsync());

        cut.WaitForAssertion(() => Assert.Contains("All caught up.", cut.Markup, StringComparison.Ordinal));
        Assert.Contains("Marked 3 articles read.", cut.Markup, StringComparison.Ordinal);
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
        context.News.Setup(n => n.ListArticleTextsAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<NewsArticlePage>(HttpStatusCode.InternalServerError));
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Equal("alert", cut.Find(".fd-msg").GetAttribute("role")));
        context.News.Setup(n => n.ListArticleTextsAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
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
        context.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Library, FeedCard.Widget), It.Is<FeedCardSettings>(k => k.FeedIds.SequenceEqual(new[] { Chosen.ToString() }))), Times.Once);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://user@example.org/a")]
    [InlineData("/relative")]
    public async Task A_link_that_is_not_plain_http_renders_as_text(string link)
    {
        await using var context = Context(ChosenFeed(), Article("Rates held", a => a.Link = link));
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));
        Assert.Empty(cut.FindAll("li.fd-row a"));
        Assert.Equal("Rates held", cut.Find("span.fd-title").TextContent);
    }

    [Fact]
    public async Task A_publisher_link_opens_apart_and_sends_no_referrer()
    {
        await using var context = Context(ChosenFeed(), Article("Rates held", a => a.Link = "https://example.org/a b"));
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));
        var link = cut.Find("a.fd-title");
        Assert.Equal("https://example.org/a%20b", link.GetAttribute("href"));
        Assert.Equal("no-referrer", link.GetAttribute("referrerpolicy"));
    }

    [Fact]
    public async Task Tick_moves_focus_to_the_next_row_and_then_to_the_heading()
    {
        var first = Article("Rates held");
        var second = Article("Patch notes");
        await using var context = Context(ChosenFeed(), first, second);
        var module = context.Ctx.JSInterop.SetupModule("./js/feed-card.js");
        module.SetupVoid("focusFirst", _ => true).SetVoidResult();
        context.News.Setup(n => n.SetReadAsync(It.IsAny<Guid>(), true, It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        context.News.Setup(n => n.ListArticleTextsAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Page([first, second], total: 2)));
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("li.fd-row").Count));
        var secondTick = cut.Find("button[aria-label='Mark read: Patch notes']").Id;
        var heading = cut.Find("h2.fd-ttl").Id;
        Assert.Equal("-1", cut.Find("h2.fd-ttl").GetAttribute("tabindex"));

        await cut.InvokeAsync(() => cut.Find("button[aria-label='Mark read: Rates held']").Click());

        cut.WaitForAssertion(() => Assert.Single(module.Invocations["focusFirst"]));
        Assert.Equal(new[] { secondTick, heading }, (string[])module.Invocations["focusFirst"][0].Arguments[0]!);
    }

    [Fact]
    public async Task A_tick_the_server_no_longer_knows_counts_as_read()
    {
        var first = Article("Rates held");
        await using var context = Context(ChosenFeed(), first);
        context.News.Setup(n => n.SetReadAsync(first.Id, true, It.IsAny<CancellationToken>())).ReturnsAsync(Fail(HttpStatusCode.NotFound));
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));
        context.News.Setup(n => n.ListArticleTextsAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Page([], total: 0)));

        await cut.InvokeAsync(() => cut.Find("button[aria-label='Mark read: Rates held']").Click());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("li.fd-row")));
        Assert.DoesNotContain("Couldn’t mark", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_tick_after_a_reload_does_not_put_the_row_back_twice()
    {
        var first = Article("Rates held");
        await using var context = Context(ChosenFeed(), first);
        var pending = new TaskCompletionSource<ApiResult>();
        context.News.Setup(n => n.SetReadAsync(first.Id, true, It.IsAny<CancellationToken>())).Returns(pending.Task);
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));

        await cut.InvokeAsync(() => cut.Find("button[aria-label='Mark read: Rates held']").Click());
        var picker = cut.FindComponent<OdsMultiSelect>().Instance;
        await cut.InvokeAsync(() => picker.ValuesChanged.InvokeAsync([Chosen.ToString()]));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));
        await cut.InvokeAsync(() => pending.SetResult(Fail(HttpStatusCode.InternalServerError)));

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t mark “Rates held” read", cut.Markup, StringComparison.Ordinal));
        Assert.Single(cut.FindAll("li.fd-row"));
    }

    [Fact]
    public async Task A_capped_count_says_so()
    {
        await using var context = Context(ChosenFeed());
        context.News.Setup(n => n.ListArticleTextsAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Page([Article("Rates held")], total: 1000, capped: true)));
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Equal("1000+ unread", cut.Find(".fd-count").TextContent));
    }

    [Fact]
    public async Task Kept_feeds_that_are_gone_or_archived_leave_the_card_asking_for_one()
    {
        await using var context = Context(new FeedCardSettings { FeedIds = [Guid.NewGuid().ToString(), "not-a-guid"] });
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Contains("Choose article feeds", cut.Markup, StringComparison.Ordinal));
        context.News.Verify(n => n.ListArticleTextsAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_failed_catalogue_retries_from_a_fresh_catalogue()
    {
        await using var context = Context(ChosenFeed(), Article("Rates held"));
        context.News.SetupSequence(n => n.GetCatalogueAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<List<NewsFeedCatalogueEntry>>(HttpStatusCode.InternalServerError))
            .ReturnsAsync(Ok(new List<NewsFeedCatalogueEntry> { CatalogueFeed("Market notes", id: Chosen) }));
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal("alert", cut.Find(".fd-msg").GetAttribute("role")));

        await cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Contains("Retry", StringComparison.Ordinal)).Click());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));
        context.News.Verify(n => n.GetCatalogueAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Theory]
    [InlineData(HttpStatusCode.UnprocessableEntity, NewsErrorCodes.MarkReadScopeInvalid, "The feed changed. It has been refreshed; try again.")]
    [InlineData(HttpStatusCode.InternalServerError, null, "Couldn’t mark the feed read:")]
    public async Task Mark_all_read_that_fails_at_once_says_why(HttpStatusCode status, string? code, string expected)
    {
        await using var context = Context(ChosenFeed(), Article("Rates held"));
        context.News.Setup(n => n.MarkReadAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<MarkNewsReadResult>(status, code));
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));

        var menu = cut.FindComponent<OdsMenu>().Instance;
        await cut.InvokeAsync(() => menu.Items.Single().OnClick.InvokeAsync());

        cut.WaitForAssertion(() => Assert.Contains(expected, cut.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Mark_all_read_that_fails_partway_says_how_many_went()
    {
        await using var context = Context(ChosenFeed(), Article("Rates held"));
        context.News.SetupSequence(n => n.MarkReadAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new MarkNewsReadResult { MarkedCount = 500, HasMore = true }))
            .ReturnsAsync(Fail<MarkNewsReadResult>(HttpStatusCode.InternalServerError));
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));

        await cut.InvokeAsync(() => cut.FindComponent<OdsMenu>().Instance.Items.Single().OnClick.InvokeAsync());

        cut.WaitForAssertion(() => Assert.Contains("Marked 500 read, then stopped:", cut.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Settings_change_how_many_how_long_and_how_old_and_are_kept()
    {
        NewsArticleListFilter? asked = null;
        int? limit = null;
        int? length = null;
        await using var context = Context(ChosenFeed(), Article("Rates held"));
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.fd-row")));
        Assert.Equal(FeedCard.DefaultTextLength, cut.FindComponent<FeedCard>().Instance.RequestedTextLength);
        context.News.Setup(n => n.ListArticleTextsAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback((NewsArticleListFilter f, int l, int t, CancellationToken _) => (asked, limit, length) = (f, l, t))
            .ReturnsAsync(Ok(Page([Article("Rates held")])));

        var dialog = cut.FindComponent<FeedCardSettingsDialog>().Instance;
        await cut.InvokeAsync(() => dialog.OnApply.InvokeAsync(new FeedCardSettings
        {
            MaxItems = 17,
            TextLength = 900,
            FullText = true,
            MaxAgeHours = 30,
            KeepAll = true,
        }));

        cut.WaitForAssertion(() => Assert.Equal(17, limit));
        Assert.Equal(NewsLimits.MaxBodyLength, length);
        Assert.Null(asked!.From);
        Assert.Equal([Chosen], asked.FeedIds);
        context.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Library, FeedCard.Widget), It.Is<FeedCardSettings>(k =>
            k.MaxItems == 17 && k.TextLength == 900 && k.FullText && k.MaxAgeHours == 30 && k.KeepAll
            && k.FeedIds.SequenceEqual(new[] { Chosen.ToString() }))), Times.Once);

        await cut.InvokeAsync(() => dialog.OnApply.InvokeAsync(new FeedCardSettings { MaxItems = 3, TextLength = 120, MaxAgeHours = 30 }));

        cut.WaitForAssertion(() => Assert.Equal(3, limit));
        Assert.Equal(120, length);
        Assert.Equal(Now.AddHours(-30), asked!.From);
    }

    [Fact]
    public async Task A_row_shows_the_servers_cut_text_with_an_ellipsis_when_cut_and_keeps_its_line_breaks()
    {
        await using var context = Context(ChosenFeed(),
            Article("Cut", a => (a.Text, a.TextTruncated) = ("First line\nsecond", true)),
            Article("Whole", a => (a.Text, a.TextTruncated) = ("All of it.", false)),
            Article("Older server", a => a.Excerpt = "Only the excerpt."),
            Article("Empty", a => (a.Excerpt, a.Text, a.TextTruncated) = ("", "  ", false)));
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindAll("li.fd-row").Count));
        var rows = cut.FindAll("li.fd-row");
        Assert.Equal("First line\nsecond…", rows[0].QuerySelector(".fd-text")!.TextContent);
        Assert.Equal("All of it.", rows[1].QuerySelector(".fd-text")!.TextContent);
        Assert.Equal("Only the excerpt.", rows[2].QuerySelector(".fd-text")!.TextContent);
        Assert.Null(rows[3].QuerySelector(".fd-text"));
        Assert.Contains("white-space: pre-line;", File.ReadAllText(SourcePath("Odyssey.Client", "Pages", "Internet", "FeedCard.razor.css")), StringComparison.Ordinal);
    }

    private static IRenderedComponent<Bunit.Rendering.ContainerFragment> RenderDialog(
        NewsPageTestContext context, FeedCardSettings settings, Action<FeedCardSettings> applied, Action closed) =>
        context.Render<FeedCardSettingsDialog>(new Dictionary<string, object?>
        {
            [nameof(FeedCardSettingsDialog.Open)] = true,
            [nameof(FeedCardSettingsDialog.Settings)] = settings,
            [nameof(FeedCardSettingsDialog.OnApply)] =
                Microsoft.AspNetCore.Components.EventCallback.Factory.Create<FeedCardSettings>(new object(), applied),
            [nameof(FeedCardSettingsDialog.OpenChanged)] =
                Microsoft.AspNetCore.Components.EventCallback.Factory.Create<bool>(new object(), open =>
                {
                    if (!open)
                    {
                        closed();
                    }
                }),
        });

    [Fact]
    public async Task The_settings_dialog_offers_three_numbers_and_two_boxes_and_hands_back_the_picked_ones()
    {
        await using var context = new NewsPageTestContext();
        FeedCardSettings? applied = null;
        var closed = false;
        var kept = new FeedCardSettings { FeedIds = ["a"], MaxItems = 5, TextLength = 300, MaxAgeHours = 72 };
        var cut = RenderDialog(context, kept, v => applied = v, () => closed = true);

        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindComponents<OdsNumberField>().Count));
        var numbers = cut.FindComponents<OdsNumberField>();
        Assert.Equal(["Number of articles", "Text length", "Skip articles older than"], numbers.Select(n => n.Instance.Label));
        Assert.Equal([5m, 300m, 72m], numbers.Select(n => n.Instance.Value));
        Assert.Equal([null, "characters", "hours"], numbers.Select(n => n.Instance.Unit));
        Assert.Equal([(double?)FeedCard.MaxItemsLimit, NewsLimits.MaxBodyLength, FeedCard.MaxAgeHoursLimit], numbers.Select(n => n.Instance.Max));
        var boxes = cut.FindComponents<OdsCheckbox>();
        Assert.Equal(["Full article", "Keep all"], boxes.Select(b => b.Instance.Label));
        Assert.Empty(cut.FindAll("[class*='odc-select']"));

        await cut.InvokeAsync(() => numbers[0].Instance.ValueChanged.InvokeAsync(20m));
        await cut.InvokeAsync(() => numbers[1].Instance.ValueChanged.InvokeAsync(1200m));
        await cut.InvokeAsync(() => boxes[1].Instance.CheckedChanged.InvokeAsync(true));
        cut.WaitForAssertion(() => Assert.True(cut.FindComponents<OdsNumberField>()[2].Instance.Disabled));
        await cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click());

        Assert.Equal(new FeedCardSettings { FeedIds = kept.FeedIds, MaxItems = 20, TextLength = 1200, MaxAgeHours = 72, KeepAll = true }, applied);
        Assert.True(closed);
    }

    [Theory]
    [InlineData(0, 300, 72, "Number of articles")]
    [InlineData(51, 300, 72, "Number of articles")]
    [InlineData(5, 0, 72, "Text length")]
    [InlineData(5, 262_145, 72, "Text length")]
    [InlineData(5, 300, 0, "Skip articles older than")]
    [InlineData(5, 300, 8_761, "Skip articles older than")]
    public async Task Save_refuses_a_number_out_of_range_under_its_field_and_keeps_the_dialog_open(
        int items, int length, int hours, string field)
    {
        await using var context = new NewsPageTestContext();
        FeedCardSettings? applied = null;
        var closed = false;
        var cut = RenderDialog(context, new FeedCardSettings(), v => applied = v, () => closed = true);
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindComponents<OdsNumberField>().Count));
        var numbers = cut.FindComponents<OdsNumberField>();
        await cut.InvokeAsync(() => numbers[0].Instance.ValueChanged.InvokeAsync((decimal?)items));
        await cut.InvokeAsync(() => numbers[1].Instance.ValueChanged.InvokeAsync((decimal?)length));
        await cut.InvokeAsync(() => numbers[2].Instance.ValueChanged.InvokeAsync((decimal?)hours));

        await cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click());

        var wrong = cut.FindComponents<OdsNumberField>().Single(n => n.Instance.Error is not null);
        Assert.Equal(field, wrong.Instance.Label);
        Assert.StartsWith("Enter a whole number from 1 to ", wrong.Instance.Error, StringComparison.Ordinal);
        Assert.Null(applied);
        Assert.False(closed);
    }

    [Fact]
    public async Task A_ticked_box_skips_the_check_of_the_number_it_disables_and_keeps_the_saved_one()
    {
        await using var context = new NewsPageTestContext();
        FeedCardSettings? applied = null;
        var cut = RenderDialog(context, new FeedCardSettings { TextLength = 500, MaxAgeHours = 48 }, v => applied = v, () => { });
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindComponents<OdsNumberField>().Count));
        var numbers = cut.FindComponents<OdsNumberField>();
        var boxes = cut.FindComponents<OdsCheckbox>();
        await cut.InvokeAsync(() => numbers[1].Instance.ValueChanged.InvokeAsync(null));
        await cut.InvokeAsync(() => numbers[2].Instance.ValueChanged.InvokeAsync(2.5m));
        await cut.InvokeAsync(() => boxes[0].Instance.CheckedChanged.InvokeAsync(true));
        await cut.InvokeAsync(() => boxes[1].Instance.CheckedChanged.InvokeAsync(true));

        await cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click());

        Assert.NotNull(applied);
        Assert.Equal((500, true, 48, true), (applied!.TextLength, applied.FullText, applied.MaxAgeHours, applied.KeepAll));
    }

    [Fact]
    public void Null_kept_feeds_read_as_none() =>
        Assert.Empty(FeedCard.Normalise(new FeedCardSettings { FeedIds = null! }).FeedIds);

    [Theory]
    [InlineData(5, 300, 72, 5, 300, 72, false)]
    [InlineData(50, 262_144, 8_760, 50, 262_144, 8_760, false)]
    [InlineData(0, 0, 9_000, FeedCard.DefaultMaxItems, FeedCard.DefaultTextLength, FeedCard.DefaultMaxAgeHours, false)]
    [InlineData(51, 262_145, -1, FeedCard.DefaultMaxItems, FeedCard.DefaultTextLength, FeedCard.DefaultMaxAgeHours, false)]
    [InlineData(12, 300, 0, 12, 300, FeedCard.DefaultMaxAgeHours, true)]
    public void Kept_settings_out_of_range_fall_back_to_the_defaults_and_an_old_zero_age_means_keep_all(
        int items, int length, int age, int wantItems, int wantLength, int wantAge, bool wantKeepAll)
    {
        var normal = FeedCard.Normalise(new FeedCardSettings { MaxItems = items, TextLength = length, MaxAgeHours = age });
        Assert.Equal((wantItems, wantLength, wantAge, wantKeepAll), (normal.MaxItems, normal.TextLength, normal.MaxAgeHours, normal.KeepAll));
    }

    [Fact]
    public void The_upper_bounds_name_the_servers_declarations()
    {
        Assert.Equal(NewsLimits.MaxTextPageSize, FeedCard.MaxItemsLimit);
        Assert.Equal(NewsLimits.MaxExcerptLength, FeedCard.DefaultTextLength);
    }

    [Theory]
    [InlineData("Finance", "FinanceDashboard", "Finance")]
    [InlineData("Dashboards", "LibraryDashboard", "Library")]
    public void A_dashboard_shows_the_card_to_news_readers_with_its_own_settings_and_passes_news_update(
        string folder, string page, string dashboard)
    {
        var markup = string.Join(' ', File.ReadAllText(SourcePath("Odyssey.Client", "Pages", folder, page + ".razor")).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var code = File.ReadAllText(SourcePath("Odyssey.Client", "Pages", folder, page + ".razor.cs"));

        Assert.Matches($@"@if \(_canReadNews\) \{{ <Odyssey\.Client\.Pages\.Internet\.FeedCard Dashboard=""DashboardKind\.{dashboard}"" CanUpdate=""_canUpdateNews"" />", markup);
        Assert.Contains("_canReadNews = user.HasPermission(PermissionClaims.NewsRead);", code, StringComparison.Ordinal);
        Assert.Contains("_canUpdateNews = user.HasPermission(PermissionClaims.NewsUpdate);", code, StringComparison.Ordinal);
    }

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
