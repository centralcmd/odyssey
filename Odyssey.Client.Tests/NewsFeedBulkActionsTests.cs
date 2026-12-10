using System.Net;
using Bunit;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages.Internet;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;
using Xunit;
using static Odyssey.Client.Tests.NewsPageTestContext;

namespace Odyssey.Client.Tests;

/// <summary>
/// The whole-feed items of a feed's ⋯ menu (Odyssey Design System · ui_kits/web/NewsFeeds.jsx, "Read state and
/// full-article extraction, whole feed"): Mark all as read / unread, Extract full articles and Extract full articles with
/// AI… — when each is offered (absent, never disabled), what it sends and what it says.
/// </summary>
public class NewsFeedBulkActionsTests
{
    private static readonly string[] Extractors = [.. AllNewsClaims, PermissionClaims.NewsExtract, PermissionClaims.NewsExtractAi];

    private static ExistingNewsFeed Feed(string title, Action<ExistingNewsFeed>? edit = null) => NewsFeedsPageTests.Feed(title, edit);

    private static NewsPageTestContext Context(IReadOnlyList<ExistingNewsFeed> feeds, IReadOnlyList<string>? claims = null)
    {
        var context = new NewsPageTestContext(claims ?? Extractors);
        context.News.Setup(n => n.ListFeedsAsync(1, NewsLimits.MaxPageSize, null, null, NewsFeedState.All, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PagedResult<ExistingNewsFeed> { Items = [.. feeds], TotalCount = feeds.Count }));
        context.NewsTags.Setup(n => n.ListAllAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new List<ExistingNewsTag>()));
        context.State.Setup(s => s.LoadAsync<NewsFeedsPage.NewsFeedsPageState>(NewsFeedsPage.PageStateKey))
            .ReturnsAsync(new NewsFeedsPage.NewsFeedsPageState { Statuses = [] });
        return context;
    }

    private static (IRenderedComponent<Bunit.Rendering.ContainerFragment> Cut, NewsFeedsPage Page) Render(NewsPageTestContext context, int cards)
    {
        var cut = context.Render<NewsFeedsPage>();
        cut.WaitForAssertion(() => Assert.Equal(cards, cut.FindAll(".odc-record-name").Count));
        return (cut, cut.FindComponent<NewsFeedsPage>().Instance);
    }

    private static List<string> Labels(NewsFeedsPage page, ExistingNewsFeed feed) =>
        [.. page.MenuFor(feed).Where(i => !i.Divider).Select(i => i.Label ?? string.Empty)];

    private static Task Click(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, NewsFeedsPage page, ExistingNewsFeed feed, string label) =>
        cut.InvokeAsync(() => page.MenuFor(feed).Single(i => i.Label == label).OnClick.InvokeAsync());

    private static string Toasts(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) =>
        string.Join(" | ", cut.FindAll(".mud-snackbar").Select(t => t.TextContent.Trim()));

    // ── Offered ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_items_follow_view_articles_in_order_with_the_feed_title_in_each_accessible_name()
    {
        var feed = Feed("Harbour Gazette");
        await using var context = Context([feed]);
        var (_, page) = Render(context, 1);

        var items = page.MenuFor(feed);

        Assert.Equal(
            ["View articles", "Mark all as read", "Mark all as unread", "Extract full articles", "Extract full articles with AI…", "Edit"],
            Labels(page, feed).Take(6));
        Assert.Equal("Mark all as read Harbour Gazette", items.Single(i => i.Label == "Mark all as read").AriaLabel);
        Assert.Equal("Extract full articles with AI… Harbour Gazette", items.Single(i => i.Label == "Extract full articles with AI…").AriaLabel);
        Assert.Equal(("done_all", "mark_email_unread", "article", "auto_awesome"), (
            items.Single(i => i.Label == "Mark all as read").Icon,
            items.Single(i => i.Label == "Mark all as unread").Icon,
            items.Single(i => i.Label == "Extract full articles").Icon,
            items.Single(i => i.Label == "Extract full articles with AI…").Icon));
    }

    [Fact]
    public async Task Each_item_is_absent_when_it_does_not_apply()
    {
        var allRead = Feed("All read", f => f.UnreadCount = 0);
        var allUnread = Feed("All unread", f => f.UnreadCount = f.ArticleCount);
        var off = Feed("Off", f => f.ExtractionMode = NewsExtractionMode.Off);
        var archived = Feed("Archived", f => { f.ArchivedAtUtc = Now.UtcDateTime; f.IsActive = false; f.Health = NewsFeedHealth.Archived; });
        var podcast = PodcastsPageTests.Podcast("Tidewater Talks", f => { f.UnreadCount = 2; f.Podcast!.EpisodeCount = 5; });
        await using var context = Context([allRead, allUnread, off, archived, podcast]);
        var (_, page) = Render(context, 5);

        Assert.DoesNotContain("Mark all as read", Labels(page, allRead));
        Assert.Contains("Mark all as unread", Labels(page, allRead));
        Assert.DoesNotContain("Mark all as unread", Labels(page, allUnread));
        Assert.DoesNotContain(Labels(page, off), l => l.StartsWith("Extract", StringComparison.Ordinal));
        Assert.DoesNotContain(Labels(page, archived), l => l.StartsWith("Extract", StringComparison.Ordinal));
        Assert.Contains("Mark all as read", Labels(page, archived));

        // A podcast's episodes are articles: read state yes, extraction never.
        Assert.Contains("Mark all as read", Labels(page, podcast));
        Assert.Contains("Mark all as unread", Labels(page, podcast));
        Assert.DoesNotContain(Labels(page, podcast), l => l.StartsWith("Extract", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Each_item_needs_its_own_claim()
    {
        var feed = Feed("Harbour Gazette");
        await using (var reader = Context([feed], [PermissionClaims.NewsRead]))
        {
            var (_, page) = Render(reader, 1);
            Assert.DoesNotContain(Labels(page, feed), l => l.StartsWith("Mark all", StringComparison.Ordinal) || l.StartsWith("Extract", StringComparison.Ordinal));
        }

        await using (var standardOnly = Context([feed], [.. AllNewsClaims, PermissionClaims.NewsExtract]))
        {
            var (_, page) = Render(standardOnly, 1);
            Assert.Contains("Extract full articles", Labels(page, feed));
            Assert.DoesNotContain("Extract full articles with AI…", Labels(page, feed));
        }

        await using var plain = Context([feed], AllNewsClaims);
        var (_, plainPage) = Render(plain, 1);
        Assert.Contains("Mark all as read", Labels(plainPage, feed));
        Assert.DoesNotContain(Labels(plainPage, feed), l => l.StartsWith("Extract", StringComparison.Ordinal));
    }

    // ── Mark all as read / unread ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, "Marked 4 articles as read.")]
    [InlineData(false, "Marked 307 articles as unread.")]
    public async Task Mark_all_runs_over_the_feed_alone_then_rereads_the_feed_and_says_how_many(bool isRead, string said)
    {
        var feed = Feed("Harbour Gazette");
        await using var context = Context([feed]);
        NewsArticleListFilter? sent = null;
        var marked = isRead ? 4 : 307;
        context.News.Setup(n => n.MarkReadAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Callback((NewsArticleListFilter f, DateTime _, CancellationToken _) => sent = f)
            .ReturnsAsync(Ok(new MarkNewsReadResult { MarkedCount = marked }));
        context.News.Setup(n => n.MarkUnreadAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Callback((NewsArticleListFilter f, DateTime _, CancellationToken _) => sent = f)
            .ReturnsAsync(Ok(new MarkNewsReadResult { MarkedCount = marked }));
        var updated = Feed("Harbour Gazette", f => { f.Id = feed.Id; f.UnreadCount = isRead ? 0 : f.ArticleCount; });
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(updated));
        var (cut, page) = Render(context, 1);

        await Click(cut, page, feed, isRead ? "Mark all as read" : "Mark all as unread");

        cut.WaitForAssertion(() => Assert.Contains(said, Toasts(cut), StringComparison.Ordinal));
        Assert.Equal([feed.Id], sent!.FeedIds);
        Assert.True(sent.IncludeArchivedFeeds);
        context.News.Verify(n => n.MarkReadAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            isRead ? Times.Once() : Times.Never());
        context.News.Verify(n => n.MarkUnreadAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            isRead ? Times.Never() : Times.Once());
        context.News.Verify(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>()), Times.Once);
        // The card shows the server's new count: the item that no longer applies has left its menu.
        Assert.DoesNotContain(isRead ? "Mark all as read" : "Mark all as unread", Labels(page, updated));
        Assert.Empty(cut.FindAll(".nw-row-busy"));
    }

    [Fact]
    public async Task Mark_all_repeats_while_the_server_says_more_and_a_first_failure_is_an_error_toast()
    {
        var feed = Feed("Harbour Gazette");
        await using var context = Context([feed]);
        context.News.SetupSequence(n => n.MarkReadAsync(It.IsAny<NewsArticleListFilter>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new MarkNewsReadResult { MarkedCount = 5000, HasMore = true }))
            .ReturnsAsync(Ok(new MarkNewsReadResult { MarkedCount = 2 }))
            .ReturnsAsync(ApiResult<MarkNewsReadResult>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Detail = "boom" }));
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(feed));
        var (cut, page) = Render(context, 1);

        await Click(cut, page, feed, "Mark all as read");
        cut.WaitForAssertion(() => Assert.Contains("Marked 5,002 articles as read.", Toasts(cut), StringComparison.Ordinal));

        await Click(cut, page, feed, "Mark all as read");
        cut.WaitForAssertion(() => Assert.Contains("Couldn’t mark the articles. Try again.", Toasts(cut), StringComparison.Ordinal));
        context.News.Verify(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void A_podcast_counts_episodes_and_nothing_marked_says_so()
    {
        var podcast = PodcastsPageTests.Podcast("Tidewater Talks");
        var feed = Feed("Harbour Gazette");

        Assert.Equal("Marked 1 episode as read.", NewsFeedsPage.MarkAllText(podcast, 1, isRead: true));
        Assert.Equal("Marked 2 articles as unread.", NewsFeedsPage.MarkAllText(feed, 2, isRead: false));
        Assert.Equal("Nothing to mark.", NewsFeedsPage.MarkAllText(feed, 0, isRead: true));
    }

    // ── Extract full articles ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Extract_full_articles_queues_at_once_and_says_what_is_still_waiting()
    {
        var feed = Feed("Harbour Gazette");
        await using var context = Context([feed]);
        context.News.Setup(n => n.RequestFeedStandardExtractionAsync(feed.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new NewsFeedExtractionResult { QueuedCount = 50, RemainingCount = 120 }));
        var (cut, page) = Render(context, 1);

        await Click(cut, page, feed, "Extract full articles");

        cut.WaitForAssertion(() => Assert.Contains(
            "Queued 50 articles for full-text extraction. 120 more are waiting — run it again once these finish.", Toasts(cut), StringComparison.Ordinal));
        context.News.Verify(n => n.RequestFeedStandardExtractionAsync(feed.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, NewsErrorCodes.ExtractionQueueFull, NewsExtractionTexts.QueueFull)]
    [InlineData(HttpStatusCode.Conflict, NewsErrorCodes.ExtractionOff, "Full-text extraction is turned off for this feed.")]
    [InlineData(HttpStatusCode.NotFound, null, "This feed no longer exists.")]
    [InlineData(HttpStatusCode.Forbidden, null, NewsExtractionTexts.NoLongerAllowed)]
    [InlineData(HttpStatusCode.InternalServerError, null, "Couldn’t queue the extractions. Try again.")]
    public async Task A_refused_extraction_is_an_error_toast_in_the_servers_terms(HttpStatusCode status, string? code, string said)
    {
        var feed = Feed("Harbour Gazette");
        await using var context = Context([feed]);
        context.News.Setup(n => n.RequestFeedStandardExtractionAsync(feed.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<NewsFeedExtractionResult>.Failure(status, new ApiProblem { Code = code }));
        var (cut, page) = Render(context, 1);

        await Click(cut, page, feed, "Extract full articles");

        cut.WaitForAssertion(() => Assert.Contains(said, Toasts(cut), StringComparison.Ordinal));
    }

    [Fact]
    public void The_extraction_texts_cover_one_none_and_ai()
    {
        Assert.Equal("Every article is already extracted or on its way.", NewsFeedsPage.ExtractAllText(new NewsFeedExtractionResult(), ai: false));
        Assert.Equal("Queued 1 article for AI full-text extraction.", NewsFeedsPage.ExtractAllText(new NewsFeedExtractionResult { QueuedCount = 1 }, ai: true));
        Assert.Equal(
            "Queued 0 articles for full-text extraction. 1 more is waiting — run it again once these finish.",
            NewsFeedsPage.ExtractAllText(new NewsFeedExtractionResult { RemainingCount = 1 }, ai: false));
    }

    // ── Extract full articles with AI… ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task With_AI_opens_the_consent_dialog_worded_for_the_feed_and_queues_under_the_shown_disclosure()
    {
        var feed = Feed("Harbour Gazette");
        await using var context = Context([feed]);
        context.News.Setup(n => n.GetAiExtractionOptionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Ok(NewsAiExtractionDialogTests.Options()));
        context.News.Setup(n => n.RequestFeedAiExtractionAsync(feed.Id, "v7", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new NewsFeedExtractionResult { QueuedCount = 3 }));
        var (cut, page) = Render(context, 1);

        await Click(cut, page, feed, "Extract full articles with AI…");

        cut.WaitForAssertion(() => Assert.Contains("Extract full articles with AI", cut.Markup, StringComparison.Ordinal));
        Assert.Contains("Pages of this feed’s articles", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("I agree to send these pages to Processor Co, named above.", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Queues the articles not yet extracted with AI, up to today’s remaining AI extractions.", cut.Markup, StringComparison.Ordinal);
        context.News.Verify(n => n.RequestFeedAiExtractionAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        cut.Find($"input#{NewsAiExtractionDialog.ConsentId}").Change(true);
        cut.Find($"#{NewsAiExtractionDialog.ConfirmId}").Click();

        cut.WaitForAssertion(() => Assert.Contains("Queued 3 articles for AI full-text extraction.", Toasts(cut), StringComparison.Ordinal));
        context.News.Verify(n => n.RequestFeedAiExtractionAsync(feed.Id, "v7", It.IsAny<CancellationToken>()), Times.Once);
        context.News.Verify(n => n.RequestAiExtractionAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll($"#{NewsAiExtractionDialog.ConfirmId}")));
    }

    [Fact]
    public async Task With_AI_a_refusal_shows_in_the_dialog_which_stays_open()
    {
        var feed = Feed("Harbour Gazette");
        await using var context = Context([feed]);
        context.News.Setup(n => n.GetAiExtractionOptionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Ok(NewsAiExtractionDialogTests.Options()));
        context.News.Setup(n => n.RequestFeedAiExtractionAsync(feed.Id, "v7", It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<NewsFeedExtractionResult>.Failure(HttpStatusCode.TooManyRequests, new ApiProblem { Code = NewsErrorCodes.ExtractionQueueFull }));
        var (cut, page) = Render(context, 1);

        await Click(cut, page, feed, "Extract full articles with AI…");
        cut.WaitForElement($"input#{NewsAiExtractionDialog.ConsentId}").Change(true);
        cut.Find($"#{NewsAiExtractionDialog.ConfirmId}").Click();

        cut.WaitForAssertion(() => Assert.Contains(NewsExtractionTexts.QueueFull, cut.Markup, StringComparison.Ordinal));
        Assert.NotEmpty(cut.FindAll($"#{NewsAiExtractionDialog.ConfirmId}"));
        Assert.DoesNotContain("Queued", Toasts(cut), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_AI_closing_the_dialog_returns_focus_to_the_feeds_menu_trigger()
    {
        var feed = Feed("Harbour Gazette");
        await using var context = Context([feed]);
        context.News.Setup(n => n.GetAiExtractionOptionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Ok(NewsAiExtractionDialogTests.Options()));
        var (cut, page) = Render(context, 1);

        await Click(cut, page, feed, "Extract full articles with AI…");
        cut.WaitForElement("[data-dialog-cancel]").Click();

        // The dialog stays mounted while closed, so OdsModal's after-close render runs and hands focus back to the ⋯.
        cut.WaitForAssertion(() => Assert.Contains(
            context.Ctx.JSInterop.Invocations,
            i => i.Identifier == "odsRestoreFocusOwner" && Equals(i.Arguments.SingleOrDefault(), NewsFeedCard.MenuTriggerId(feed.Id))));
    }

    // ── Mark all episodes seen ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Mark_all_episodes_seen_comes_first_only_for_a_podcast_with_new_episodes_and_the_claim()
    {
        var fresh = PodcastsPageTests.Podcast("Tidewater Talks", f => f.Podcast!.NewEpisodeCount = 2);
        var caughtUp = PodcastsPageTests.Podcast("Caught Up");
        var articles = Feed("Harbour Gazette");
        await using (var context = Context([fresh, caughtUp, articles]))
        {
            var (_, page) = Render(context, 3);

            var item = page.MenuFor(fresh).Where(i => !i.Divider).Skip(1).First();
            Assert.Equal(("Mark all episodes seen", "done_all", "Mark all episodes seen Tidewater Talks"), (item.Label, item.Icon, item.AriaLabel));
            Assert.DoesNotContain("Mark all episodes seen", Labels(page, caughtUp));
            Assert.DoesNotContain("Mark all episodes seen", Labels(page, articles));
        }

        await using var reader = Context([fresh], [PermissionClaims.NewsRead]);
        var (_, readerPage) = Render(reader, 1);
        Assert.DoesNotContain("Mark all episodes seen", Labels(readerPage, fresh));
    }

    [Fact]
    public async Task Mark_all_episodes_seen_posts_once_rereads_the_feed_and_says_how_many()
    {
        var feed = PodcastsPageTests.Podcast("Tidewater Talks", f => f.Podcast!.NewEpisodeCount = 3);
        await using var context = Context([feed]);
        context.Podcasts.Setup(p => p.MarkFeedSeenAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new PodcastMarkSeenResult { MarkedCount = 3 }));
        var updated = PodcastsPageTests.Podcast("Tidewater Talks", f => f.Id = feed.Id);
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(updated));
        var (cut, page) = Render(context, 1);

        await Click(cut, page, feed, "Mark all episodes seen");

        cut.WaitForAssertion(() => Assert.Contains("Marked 3 episodes as seen.", Toasts(cut), StringComparison.Ordinal));
        context.Podcasts.Verify(p => p.MarkFeedSeenAsync(feed.Id, It.IsAny<CancellationToken>()), Times.Once);
        Assert.DoesNotContain("Mark all episodes seen", Labels(page, updated));
    }

    [Fact]
    public async Task A_failed_reread_still_clears_the_new_count_after_a_successful_mark()
    {
        var feed = PodcastsPageTests.Podcast("Tidewater Talks", f => f.Podcast!.NewEpisodeCount = 3);
        await using var context = Context([feed]);
        context.Podcasts.Setup(p => p.MarkFeedSeenAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new PodcastMarkSeenResult { MarkedCount = 3 }));
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Fail<ExistingNewsFeed>(HttpStatusCode.InternalServerError));
        var (cut, page) = Render(context, 1);

        await Click(cut, page, feed, "Mark all episodes seen");

        cut.WaitForAssertion(() => Assert.Contains("Marked 3 episodes as seen.", Toasts(cut), StringComparison.Ordinal));
        Assert.DoesNotContain("Mark all episodes seen", Labels(page, feed with { Podcast = feed.Podcast! with { NewEpisodeCount = 0 } }));
        Assert.Single(cut.FindAll(".odc-record-name"));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Mark_all_episodes_seen_on_a_gone_feed_removes_its_card_and_another_failure_is_an_error_toast(HttpStatusCode status)
    {
        var feed = PodcastsPageTests.Podcast("Tidewater Talks", f => f.Podcast!.NewEpisodeCount = 3);
        await using var context = Context([feed]);
        context.Podcasts.Setup(p => p.MarkFeedSeenAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Fail<PodcastMarkSeenResult>(status));
        var (cut, page) = Render(context, 1);

        await Click(cut, page, feed, "Mark all episodes seen");

        if (status == HttpStatusCode.NotFound)
        {
            cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".odc-record-name")));
            // No card left to land on: focus goes to the list start, never to the body.
            Assert.Contains(context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsNewsFocusListStart");
        }
        else
        {
            cut.WaitForAssertion(() => Assert.Contains("Couldn’t mark the episodes. Try again.", Toasts(cut), StringComparison.Ordinal));
            Assert.Single(cut.FindAll(".odc-record-name"));
        }

        context.News.Verify(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>()), Times.Never);
    }
}
