using System.Net;
using System.Security.Claims;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Internet;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;
using Xunit;
using static Odyssey.Client.Tests.NewsPageTestContext;

namespace Odyssey.Client.Tests;

/// <summary>
/// A feed's uploaded image on <c>/news-feeds</c> (issue #648; AC 1–5, 7–11, 16): the row-menu items, the crop dialog's
/// feed binding, the remove confirmation, the re-read on every close, the claim refresh after a <c>403</c>, focus return
/// to the card's ⋯, and untrusted titles rendered as text. The crop stage itself is the shared
/// <see cref="OdsImageCropDialog"/> (its own lints in <see cref="ContactAvatarSurfaceTests"/>); here the binding's
/// parameters and its upload delegate are exercised directly, because the canvas needs a browser.
/// </summary>
public class NewsFeedImageTests
{
    private static readonly string[] OwnerClaims = [.. AllNewsClaims, PermissionClaims.PodcastAudioCreate];

    private static ExistingNewsFeed Feed(string title, Action<ExistingNewsFeed>? edit = null) => NewsFeedsPageTests.Feed(title, edit);

    private static NewsPageTestContext Context(IReadOnlyList<ExistingNewsFeed> feeds, IReadOnlyList<string>? claims = null)
    {
        var context = new NewsPageTestContext(claims ?? OwnerClaims);
        context.News.Setup(n => n.ListFeedsAsync(1, NewsLimits.MaxPageSize, null, null, NewsFeedState.All, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Ok(new PagedResult<ExistingNewsFeed> { Items = [.. feeds], TotalCount = feeds.Count }));
        context.NewsTags.Setup(n => n.ListAllAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new List<ExistingNewsTag>()));
        context.News.Setup(n => n.FeedCustomImageUrl(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .Returns((Guid id, Guid v) => $"http://localhost/api/news-feeds/{id}/custom-image?v={v}");
        var limits = new Mock<IUploadLimitsCache>();
        limits.Setup(l => l.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new UploadLimitsDto { MaxUploadMegabytes = 64, MaxUploadBytes = 64L * 1024 * 1024 });
        context.Ctx.Services.AddSingleton(limits.Object);
        return context;
    }

    private static IRenderedComponent<Bunit.Rendering.ContainerFragment> Render(NewsPageTestContext context, int cards)
    {
        context.State.Setup(s => s.LoadAsync<NewsFeedsPage.NewsFeedsPageState>(NewsFeedsPage.PageStateKey))
            .ReturnsAsync(new NewsFeedsPage.NewsFeedsPageState { Statuses = [] });
        var cut = context.Render<NewsFeedsPage>();
        cut.WaitForAssertion(() => Assert.Equal(cards, cut.FindAll(".odc-record-name").Count));
        return cut;
    }

    private sealed class ChangeableClaims(IReadOnlyList<string> claims) : AuthenticationStateProvider
    {
        private IReadOnlyList<string> current = claims;

        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(State());

        public void Set(IReadOnlyList<string> claims)
        {
            current = claims;
            NotifyAuthenticationStateChanged(Task.FromResult(State()));
        }

        private AuthenticationState State() => new(new ClaimsPrincipal(new ClaimsIdentity(
            [.. current.Select(c => new Claim(PermissionClaims.Type, c))], "test")));
    }

    private static string Trigger(ExistingNewsFeed feed) => $"#nf-{feed.Id} .odc-record-ctl button[aria-label='Actions for {feed.DisplayTitle}']";

    private static List<(string Label, string? AriaLabel)> Menu(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, ExistingNewsFeed feed)
    {
        cut.Find(Trigger(feed)).Click();
        cut.WaitForElement(".mud-menu-item");
        var items = cut.FindAll(".mud-menu-item")
            .Select(i => (Label: i.QuerySelector(".odc-menu-item-body > span:first-child")?.TextContent.Trim() ?? string.Empty, AriaLabel: i.GetAttribute("aria-label")))
            .Where(i => i.Label.Length > 0)
            .ToList();
        cut.Find(Trigger(feed)).Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-menu-item")));
        return items;
    }

    private static void Click(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, ExistingNewsFeed feed, string label)
    {
        cut.Find(Trigger(feed)).Click();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".mud-menu-item"), i => i.TextContent.Contains(label, StringComparison.Ordinal)));
        cut.FindAll(".mud-menu-item").First(i => i.TextContent.Contains(label, StringComparison.Ordinal)).Click();
    }

    private static string Polite(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) =>
        string.Concat(cut.FindAll("[role=status][aria-live=polite]").Select(e => e.TextContent));

    private static IRenderedComponent<OdsModal> RemoveDialog(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) =>
        cut.FindComponents<OdsModal>().Single(m => m.Instance.DescribedById == "nfi-rm-desc");

    private static int FocusReturnsTo(NewsPageTestContext context, ExistingNewsFeed feed) =>
        context.Ctx.JSInterop.Invocations.Count(i => i.Identifier == "odsRestoreFocusOwner"
            && i.Arguments.Count == 1 && Equals(i.Arguments[0], NewsFeedCard.MenuTriggerId(feed.Id)));

    // ── The menu (AC 3) ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Add_image_sits_after_edit_and_change_and_remove_replace_it_once_an_image_is_set()
    {
        var plain = Feed("Plain");
        var withImage = Feed("Pictured", f => f.CustomImageVersion = Guid.NewGuid());
        await using var context = Context([plain, withImage]);
        var cut = Render(context, 2);

        var labels = Menu(cut, plain);
        Assert.Equal(["View articles", "Mark all as read", "Mark all as unread", "Edit", "Add image", "Refresh now", "Pause", "Archive", "Delete…"], labels.Select(l => l.Label));
        Assert.Equal("Add image Plain", labels.Single(l => l.Label == "Add image").AriaLabel);

        labels = Menu(cut, withImage);
        Assert.Equal(["View articles", "Mark all as read", "Mark all as unread", "Edit", "Change image", "Remove image", "Refresh now", "Pause", "Archive", "Delete…"], labels.Select(l => l.Label));
        Assert.Equal("Change image Pictured", labels.Single(l => l.Label == "Change image").AriaLabel);
        Assert.Equal("Remove image Pictured", labels.Single(l => l.Label == "Remove image").AriaLabel);
    }

    [Fact]
    public async Task The_items_need_no_management_block_and_are_absent_on_an_archived_feed()
    {
        var unmanaged = NewsFeedsPageTests.Feed("Unmanaged", managed: false);
        var archived = Feed("Archived", f =>
        {
            f.ArchivedAtUtc = Now.UtcDateTime;
            f.IsActive = false;
            f.Health = NewsFeedHealth.Archived;
            f.CustomImageVersion = Guid.NewGuid();
        });
        await using var context = Context([unmanaged, archived]);
        var cut = Render(context, 2);

        Assert.Contains("Add image", Menu(cut, unmanaged).Select(l => l.Label));
        Assert.DoesNotContain(Menu(cut, archived), l => l.Label.Contains("image", StringComparison.Ordinal));
        // The archived feed's image still shows: archiving is a display state, not a removal.
        Assert.NotNull(cut.Find($"#nf-{archived.Id} .odc-record-mark.img img"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_reader_or_user_without_news_feeds_update_sees_the_image_and_no_image_items(bool user)
    {
        var feed = Feed("Pictured", f => f.CustomImageVersion = Guid.NewGuid());
        string[] claims = user ? [PermissionClaims.NewsRead, PermissionClaims.NewsUpdate] : [PermissionClaims.NewsRead];
        await using var context = Context([feed], claims);
        var cut = Render(context, 1);

        Assert.NotNull(cut.Find($"#nf-{feed.Id} .odc-record-mark.img img"));
        Assert.DoesNotContain(Menu(cut, feed), l => l.Label.Contains("image", StringComparison.Ordinal));
    }

    // ── The mark (AC 1, 2, 8) ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_podcasts_upload_replaces_its_artwork_contained_in_a_rounded_square()
    {
        var version = Guid.NewGuid();
        var podcast = Feed("Show", f =>
        {
            f.Kind = NewsFeedKind.Podcast;
            f.Podcast = new NewsFeedPodcast { ArtworkId = Guid.NewGuid() };
            f.CustomImageVersion = version;
        });
        await using var context = Context([podcast]);
        var cut = Render(context, 1);

        var mark = cut.Find($"#nf-{podcast.Id} .odc-record-mark.img");
        Assert.Contains("ground", mark.ClassList);
        Assert.DoesNotContain("round", mark.ClassList);
        Assert.Equal($"http://localhost/api/news-feeds/{podcast.Id}/custom-image?v={version}", mark.QuerySelector("img")!.GetAttribute("src"));
        Assert.Equal(string.Empty, mark.QuerySelector("img")!.GetAttribute("alt"));
    }

    [Fact]
    public void A_failed_image_shows_the_glyph_and_is_not_requested_again_until_the_version_changes()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddSingleton(Mock.Of<IClipboardService>());
        ctx.Services.AddSingleton(TimeProvider.System);
        ctx.Services.AddScoped<RelativeTimeTicker>();
        var feed = Feed("Pictured", f => f.CustomImageVersion = Guid.NewGuid());
        var first = new OdsRecordImage("custom?v=1", OdsAvatarFit.Contain);
        var cut = ctx.Render<NewsFeedCard>(p => p.Add(c => c.Feed, feed).Add(c => c.Mark, first));

        cut.Find(".odc-record-mark.img img").TriggerEvent("onerror", new Microsoft.AspNetCore.Components.Web.ErrorEventArgs());
        Assert.Empty(cut.FindAll(".odc-record-mark.img"));
        Assert.Equal("rss_feed", cut.Find(".odc-record-mark .material-icons").TextContent.Trim());

        cut.Render(p => p.Add(c => c.Mark, first with { }));
        Assert.Empty(cut.FindAll(".odc-record-mark.img"));

        cut.Render(p => p.Add(c => c.Mark, new OdsRecordImage("custom?v=2", OdsAvatarFit.Contain)));
        Assert.NotNull(cut.Find(".odc-record-mark.img img"));
    }

    // ── Add / change (AC 1, 7, 9, 11, 16) ────────────────────────────────────────────────────────

    [Fact]
    public async Task Add_image_expands_the_card_and_binds_the_organization_crop_to_the_feeds_limits()
    {
        var podcast = Feed("Show", f => { f.Kind = NewsFeedKind.Podcast; f.Podcast = new NewsFeedPodcast(); });
        await using var context = Context([podcast]);
        var cut = Render(context, 1);

        Click(cut, podcast, "Add image");

        var crop = cut.WaitForComponent<OdsImageCropDialog>().Instance;
        Assert.Equal("true", cut.Find($"#nf-{podcast.Id} .odc-record-trigger").GetAttribute("aria-expanded"));
        Assert.True(crop.Open);
        Assert.Equal("Crop image", crop.Title);
        Assert.Equal("image", crop.Subject);
        Assert.Equal("Choose an image", crop.ChooseLabel);
        Assert.False(crop.Cover);
        Assert.Equal("podcasts", crop.EmptyIcon);
        Assert.Equal($"{NewsFeedImageDialog.LogoNote} {NewsFeedImageDialog.PodcastNote}", crop.Note);
        Assert.Equal(NewsFeedCustomImageLimits.AllowedContentTypes, crop.AllowedContentTypes);
        Assert.Equal(NewsFeedCustomImageLimits.TypeLabel, crop.TypeLabel);
        Assert.Equal(NewsFeedCustomImageLimits.MaxSourceBytes, crop.MaxSourceBytes);
        Assert.Equal(NewsFeedCustomImageLimits.MaxSourceDimension, crop.MaxSourceDimension);
        Assert.Equal(NewsFeedCustomImageLimits.OutputDimension, crop.OutputDimension);
        Assert.Equal(NewsFeedCustomImageLimits.MaxImageMegabytes, crop.SurfaceMegabytes);
        Assert.Equal("feed-image", crop.UploadName);
        Assert.Equal(NewsFeedCard.MenuTriggerId(podcast.Id), crop.ReturnFocusToId);
    }

    [Fact]
    public async Task A_saved_image_re_reads_the_feed_and_the_card_shows_it()
    {
        var feed = Feed("Example News");
        var version = Guid.NewGuid();
        await using var context = Context([feed]);
        context.News.Setup(n => n.UploadFeedCustomImageAsync(feed.Id, It.IsAny<ApiUpload>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(feed with { CustomImageVersion = version }));
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(feed with { CustomImageVersion = version }));
        var cut = Render(context, 1);

        Click(cut, feed, "Add image");
        var crop = cut.WaitForComponent<OdsImageCropDialog>();
        Assert.Equal("rss_feed", crop.Instance.EmptyIcon);
        Assert.Equal(NewsFeedImageDialog.LogoNote, crop.Instance.Note);

        var uploaded = await cut.InvokeAsync(() => crop.Instance.OnUpload!(new ApiUpload("feed-image.png", "image/png", 3, () => new MemoryStream([1, 2, 3]))));
        Assert.True(uploaded.IsSuccess);
        await cut.InvokeAsync(() => crop.Instance.OnAnnounce.InvokeAsync("Image saved"));
        await cut.InvokeAsync(() => crop.Instance.OpenChanged.InvokeAsync(false));

        cut.WaitForAssertion(() => Assert.Equal(
            $"http://localhost/api/news-feeds/{feed.Id}/custom-image?v={version}",
            cut.Find($"#nf-{feed.Id} .odc-record-mark.img img").GetAttribute("src")));
        context.News.Verify(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>()), Times.Once);
        cut.WaitForAssertion(() => Assert.Equal(1, Polite(cut).Split("Image saved").Length - 1));
        // The card never went busy: its ⋯ trigger stayed mounted, and focus returns there.
        Assert.Empty(cut.FindAll(".nw-row-busy"));
        cut.WaitForAssertion(() => Assert.Equal(1, FocusReturnsTo(context, feed)));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InsufficientStorage)]
    public async Task A_refused_save_keeps_the_servers_text_and_retry_after_and_closing_re_reads(HttpStatusCode status)
    {
        var feed = Feed("Example News");
        await using var context = Context([feed]);
        var retry = TimeSpan.FromSeconds(42);
        context.News.Setup(n => n.UploadFeedCustomImageAsync(feed.Id, It.IsAny<ApiUpload>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<ExistingNewsFeed>(status, retryAfter: retry));
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(feed));
        var cut = Render(context, 1);

        Click(cut, feed, "Add image");
        var crop = cut.WaitForComponent<OdsImageCropDialog>();
        var result = await cut.InvokeAsync(() => crop.Instance.OnUpload!(new ApiUpload("feed-image.png", "image/png", 3, () => new MemoryStream([1, 2, 3]))));

        Assert.False(result.IsSuccess);
        Assert.Equal(status, result.Status);
        Assert.Equal($"Server said {(int)status}", result.Problem!.Detail);
        Assert.Equal(retry, result.RetryAfter);
        context.News.Verify(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>()), Times.Never);

        await cut.InvokeAsync(() => crop.Instance.OpenChanged.InvokeAsync(false));
        cut.WaitForAssertion(() => context.News.Verify(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>()), Times.Once));
        Assert.Equal(0, context.Refresher.Forbidden);
        cut.WaitForAssertion(() => Assert.Equal(1, FocusReturnsTo(context, feed)));
    }

    [Fact]
    public async Task A_403_on_save_refreshes_the_claims_on_close_and_the_image_items_leave_the_menu()
    {
        var feed = Feed("Example News");
        await using var context = Context([feed]);
        var claims = new ChangeableClaims(OwnerClaims);
        context.Ctx.Services.AddSingleton<AuthenticationStateProvider>(claims);
        var refresher = new FakeClaimsRefresher(() =>
        {
            claims.Set([PermissionClaims.NewsRead]);
            return Task.CompletedTask;
        });
        context.Ctx.Services.AddSingleton<IClaimsRefresher>(refresher);
        context.News.Setup(n => n.UploadFeedCustomImageAsync(feed.Id, It.IsAny<ApiUpload>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<ExistingNewsFeed>(HttpStatusCode.Forbidden));
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(feed));
        var cut = Render(context, 1);

        Click(cut, feed, "Add image");
        var crop = cut.WaitForComponent<OdsImageCropDialog>();
        var result = await cut.InvokeAsync(() => crop.Instance.OnUpload!(new ApiUpload("feed-image.png", "image/png", 3, () => new MemoryStream([1]))));
        Assert.Equal(HttpStatusCode.Forbidden, result.Status);
        // The alert is the dialog's; the refresh waits for the close, so the dialog is not torn down under the user.
        Assert.Equal(0, refresher.Forbidden);

        await cut.InvokeAsync(() => crop.Instance.OpenChanged.InvokeAsync(false));

        cut.WaitForAssertion(() => Assert.Equal(1, refresher.Refreshes));
        cut.WaitForAssertion(() => Assert.Equal(1, context.News.Invocations.Count(i => i.Method.Name == nameof(Odyssey.ApiClient.Resources.INewsApiClient.GetFeedAsync))));
        Assert.Equal(["View articles"], Menu(cut, feed).Select(l => l.Label));
        cut.WaitForAssertion(() => Assert.Equal(1, FocusReturnsTo(context, feed)));
    }

    [Fact]
    public async Task A_feed_gone_on_close_reloads_the_list_and_says_so()
    {
        var feed = Feed("Example News");
        var feeds = new List<ExistingNewsFeed> { feed };
        await using var context = Context(feeds);
        context.News.Setup(n => n.UploadFeedCustomImageAsync(feed.Id, It.IsAny<ApiUpload>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<ExistingNewsFeed>(HttpStatusCode.NotFound));
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Fail<ExistingNewsFeed>(HttpStatusCode.NotFound));
        var cut = Render(context, 1);

        Click(cut, feed, "Add image");
        var crop = cut.WaitForComponent<OdsImageCropDialog>();
        await cut.InvokeAsync(() => crop.Instance.OnUpload!(new ApiUpload("feed-image.png", "image/png", 3, () => new MemoryStream([1]))));
        feeds.Clear();
        await cut.InvokeAsync(() => crop.Instance.OpenChanged.InvokeAsync(false));

        cut.WaitForAssertion(() => Assert.Contains(NewsFeedsPage.FeedNoLongerExistsText, Polite(cut), StringComparison.Ordinal));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll($"#nf-{feed.Id}")));
    }

    // ── Remove (AC 4, 11) ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Remove_is_an_alertdialog_opening_on_cancel_described_by_its_body()
    {
        var feed = Feed("Example News", f => { f.CustomImageVersion = Guid.NewGuid(); f.Language = "nb"; });
        await using var context = Context([feed]);
        var cut = Render(context, 1);

        Click(cut, feed, "Remove image");

        cut.WaitForElement("#nfi-rm-desc");
        var modal = RemoveDialog(cut);
        Assert.True(modal.Instance.Open);
        Assert.Equal(OdsModalRole.AlertDialog, modal.Instance.Role);
        Assert.Equal(OdsModalInitialFocus.Cancel, modal.Instance.InitialFocus);
        Assert.Equal(OdsModalTone.Warning, modal.Instance.IconTone);
        Assert.Equal("hide_image", modal.Instance.Icon);
        Assert.False(modal.Instance.RequiredLegend);
        Assert.Equal(NewsFeedCard.MenuTriggerId(feed.Id), modal.Instance.ReturnFocusToId);
        Assert.Contains(context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsDialogA11y"
            && i.Arguments.Count == 3 && Equals(i.Arguments[1], "alertdialog") && Equals(i.Arguments[2], "nfi-rm-desc"));

        Assert.Contains("Remove image?", cut.Markup, StringComparison.Ordinal);
        var body = cut.Find("#nfi-rm-desc");
        Assert.Equal("The image is removed — Example News falls back to the feed icon everywhere. The feed itself is unchanged.",
            System.Text.RegularExpressions.Regex.Replace(body.TextContent, @"\s+", " ").Trim());
        var strong = body.QuerySelector("strong")!;
        Assert.Equal("nb", strong.GetAttribute("lang"));
        Assert.Equal("Example News", strong.QuerySelector("bdi")!.TextContent);
        Assert.EndsWith("Remove image", cut.Find("#nfi-rm-confirm").TextContent.Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_podcast_with_fetched_artwork_goes_back_to_it()
    {
        var podcast = Feed("Show", f =>
        {
            f.Kind = NewsFeedKind.Podcast;
            f.Podcast = new NewsFeedPodcast { ArtworkId = Guid.NewGuid() };
            f.CustomImageVersion = Guid.NewGuid();
        });
        await using var context = Context([podcast]);
        var cut = Render(context, 1);

        Click(cut, podcast, "Remove image");

        cut.WaitForAssertion(() => Assert.Contains("goes back to its podcast artwork. The feed itself is unchanged.", cut.Find("#nfi-rm-desc").TextContent, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_remove_announces_once_without_a_toast_and_the_card_falls_back(HttpStatusCode status)
    {
        var feed = Feed("Example News", f => f.CustomImageVersion = Guid.NewGuid());
        await using var context = Context([feed]);
        context.News.Setup(n => n.DeleteFeedCustomImageAsync(feed.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(status == HttpStatusCode.NoContent ? ApiResult.Success(status) : Fail(status));
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(feed with { CustomImageVersion = null }));
        var cut = Render(context, 1);
        Assert.NotNull(cut.Find($"#nf-{feed.Id} .odc-record-mark.img"));

        Click(cut, feed, "Remove image");
        cut.WaitForElement("#nfi-rm-confirm").Click();

        cut.WaitForAssertion(() => Assert.Equal(1, Polite(cut).Split(NewsFeedsPage.ImageRemovedText).Length - 1));
        Assert.False(RemoveDialog(cut).Instance.Open);
        Assert.Empty(cut.FindAll(".mud-snackbar"));
        Assert.Empty(cut.FindAll($"#nf-{feed.Id} .odc-record-mark.img"));
        Assert.Empty(cut.FindAll(".nw-row-busy"));
        cut.WaitForAssertion(() => Assert.Equal(1, FocusReturnsTo(context, feed)));
        Assert.Equal(["View articles", "Mark all as read", "Mark all as unread", "Edit", "Add image", "Refresh now", "Pause", "Archive", "Delete…"], Menu(cut, feed).Select(l => l.Label));
    }

    [Fact]
    public async Task A_refused_remove_shows_an_alert_in_the_dialog_which_stays_open()
    {
        var feed = Feed("Example News", f => f.CustomImageVersion = Guid.NewGuid());
        await using var context = Context([feed]);
        context.News.Setup(n => n.DeleteFeedCustomImageAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Fail(HttpStatusCode.Conflict));
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(feed));
        var cut = Render(context, 1);

        Click(cut, feed, "Remove image");
        Assert.Empty(cut.FindAll(".ods-modal [role=alert]"));
        cut.WaitForElement("#nfi-rm-confirm").Click();

        cut.WaitForAssertion(() => Assert.Contains("Server said 409", cut.Find("[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.True(RemoveDialog(cut).Instance.Open);
        Assert.DoesNotContain(NewsFeedsPage.ImageRemovedText, Polite(cut), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".mud-snackbar"));
        context.News.Verify(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>()), Times.Never);

        // Cancel closes it, re-reads the feed and returns focus to the card's ⋯.
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Cancel").Click();
        cut.WaitForAssertion(() => context.News.Verify(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>()), Times.Once));
        cut.WaitForAssertion(() => Assert.Equal(1, FocusReturnsTo(context, feed)));
    }

    [Fact]
    public async Task A_403_on_remove_refreshes_the_claims_when_the_dialog_closes()
    {
        var feed = Feed("Example News", f => f.CustomImageVersion = Guid.NewGuid());
        await using var context = Context([feed]);
        context.News.Setup(n => n.DeleteFeedCustomImageAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Fail(HttpStatusCode.Forbidden));
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(feed));
        var cut = Render(context, 1);

        Click(cut, feed, "Remove image");
        cut.WaitForElement("#nfi-rm-confirm").Click();
        cut.WaitForAssertion(() => Assert.Contains("Server said 403", cut.Find("[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.Equal(0, context.Refresher.Forbidden);

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Cancel").Click();
        cut.WaitForAssertion(() => Assert.Equal(1, context.Refresher.Forbidden));
    }

    // ── Untrusted titles (AC 10) ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_title_carrying_markup_is_text_in_the_menu_the_remove_body_and_the_announcement()
    {
        const string title = "<img src=x onerror=alert(1)>";
        var feed = Feed(title, f => f.CustomImageVersion = Guid.NewGuid());
        await using var context = Context([feed]);
        context.News.Setup(n => n.DeleteFeedCustomImageAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(feed with { CustomImageVersion = null }));
        var cut = Render(context, 1);

        Assert.Contains(Menu(cut, feed), l => l.AriaLabel == $"Remove image {title}");
        Click(cut, feed, "Remove image");
        var body = cut.WaitForElement("#nfi-rm-desc");
        Assert.Equal(title, body.QuerySelector("bdi")!.TextContent);
        Assert.Null(body.QuerySelector("img"));
        Assert.Empty(cut.FindAll("img[onerror]"));
    }
}
