using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Client.Pages.Internet;
using Odyssey.Client.Pages.JobRuns;
using Odyssey.Dtos;
using Odyssey.Dtos.Internet;
using Xunit;
using static Odyssey.Client.Tests.NewsPageTestContext;

namespace Odyssey.Client.Tests;

/// <summary>
/// The podcast changes outside <c>/podcasts</c> (issue #559 §3.3–§3.6): the feed dialog's Type and Podcast settings
/// and the always-confirmed switch back, the Feeds page's Type filter, By type tile and podcast card, the News page's
/// articles-only catalogue and redirect, and the status panel's audio bar.
/// </summary>
public class PodcastFeedSurfaceTests
{
    // ── The feed dialog ────────────────────────────────────────────────────────────────────────────

    private static IRenderedComponent<Bunit.Rendering.ContainerFragment> RenderDialog(NewsPageTestContext context, ExistingNewsFeed? feed = null,
        NewsFeedKind initialKind = NewsFeedKind.Article, List<ExistingNewsFeed>? saved = null) =>
        context.Ctx.Render(b =>
        {
            b.OpenComponent<MudBlazor.MudDialogProvider>(0);
            b.CloseComponent();
            b.OpenComponent<MudBlazor.MudPopoverProvider>(1);
            b.CloseComponent();
            b.OpenComponent<NewsFeedDialog>(2);
            b.AddComponentParameter(3, nameof(NewsFeedDialog.Open), true);
            b.AddComponentParameter(4, nameof(NewsFeedDialog.Feed), feed);
            b.AddComponentParameter(5, nameof(NewsFeedDialog.InitialKind), initialKind);
            b.AddComponentParameter(6, nameof(NewsFeedDialog.Saved),
                EventCallback.Factory.Create<ExistingNewsFeed>(new object(), f => saved?.Add(f)));
            b.CloseComponent();
        });

    private static Task<bool> Submit(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) =>
        cut.InvokeAsync(() => cut.FindComponents<OdsFormDialog>()[0].Instance.OnSubmit!());

    /// <summary>A button of the switch-back prompt: the modal that carries the confirmation's described body.</summary>
    private static AngleSharp.Dom.IElement ConfirmButton(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, string label) =>
        cut.FindAll(".ods-modal").Single(m => m.QuerySelector(".odc-confirm-body") is not null)
            .QuerySelectorAll("button").Single(b => b.TextContent.Trim().EndsWith(label, StringComparison.Ordinal));

    private static AngleSharp.Dom.IElement Switch(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, string label) =>
        cut.FindAll("label").First(l => l.TextContent.Contains(label, StringComparison.Ordinal)).QuerySelector("input")!;

    [Fact]
    public async Task New_podcast_opens_on_podcast_and_sends_the_type_and_the_automation()
    {
        await using var context = new NewsPageTestContext();
        NewNewsFeed? sent = null;
        context.News.Setup(n => n.CreateFeedAsync(It.IsAny<NewNewsFeed>(), It.IsAny<CancellationToken>()))
            .Callback((NewNewsFeed f, CancellationToken _) => sent = f)
            .ReturnsAsync(Ok(PodcastsPageTests.Podcast("Show")));
        var cut = RenderDialog(context, initialKind: NewsFeedKind.Podcast);

        Assert.Contains("New podcast", cut.Markup, StringComparison.Ordinal);
        Assert.Equal("true", cut.Find($"#{NewsFeedDialog.KindId} input[value='Podcast']").HasAttribute("checked") ? "true" : "false");
        Assert.Equal("Podcast settings", cut.Find("fieldset.pod-fieldset legend").TextContent.Trim());
        Assert.Equal(NewsFeedDialog.AutoDownloadHelpId, Switch(cut, "Download new episodes automatically").GetAttribute("aria-describedby"));
        Assert.Empty(cut.FindAll($"#{NewsFeedDialog.DaysId}, #{NewsFeedDialog.DaysId} input"));

        Switch(cut, "Download new episodes automatically").Change(true);
        Switch(cut, "Remove audio automatically").Change(true);
        cut.WaitForAssertion(() => Assert.Contains($"{PodcastLimits.MinAutoDeleteDays} to {PodcastLimits.MaxAutoDeleteDays:N0} days.", cut.Markup, StringComparison.Ordinal));
        cut.Find("input[type=url], input#nf-form-url, #nf-form-url input").Input("https://show.example/podcast.xml");

        Assert.True(await Submit(cut));
        Assert.Equal((NewsFeedKindChoice.Podcast, true, true, PodcastLimits.DefaultAutoDeleteDays),
            (sent!.Kind, sent.AutoDownload, sent.AutoDeleteEnabled, sent.AutoDeleteAfterDays));
    }

    [Theory]
    [InlineData("", "Enter the number of days.")]
    [InlineData("2.5", "Enter a whole number of days.")]
    [InlineData("0", "Enter a number from")]
    public void The_day_count_is_checked_like_the_server(string value, string message) =>
        Assert.StartsWith(message, NewsFeedDialog.ValidateDays(value.Length == 0 ? null : decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public async Task Articles_selected_sends_the_automation_off_and_keeps_the_day_count()
    {
        var feed = PodcastsPageTests.Podcast("Show", f =>
        {
            f.Podcast!.AutoDownload = true;
            f.Podcast.AutoDeleteEnabled = true;
            f.Podcast.AutoDeleteAfterDays = 14;
            f.Kind = NewsFeedKind.Article;
        });
        await using var context = new NewsPageTestContext();
        UpdateNewsFeed? sent = null;
        context.News.Setup(n => n.UpdateFeedAsync(feed.Id, It.IsAny<UpdateNewsFeed>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, UpdateNewsFeed u, CancellationToken _) => sent = u)
            .ReturnsAsync(Ok(feed));
        var cut = RenderDialog(context, feed);

        Assert.True(await Submit(cut));

        Assert.Equal(((NewsFeedKindChoice?)NewsFeedKindChoice.Article, (bool?)false, (bool?)false, (int?)14), (sent!.Kind, sent.AutoDownload, sent.AutoDeleteEnabled, sent.AutoDeleteAfterDays));
    }

    [Fact]
    public async Task Switching_a_podcast_to_articles_is_confirmed_with_the_fresh_count_and_cancel_reverts_and_focuses_podcast()
    {
        var feed = PodcastsPageTests.Podcast("Show");
        var fresh = PodcastsPageTests.Podcast("Show", f => f.Podcast!.StoredAudioCount = 3);
        await using var context = new NewsPageTestContext();
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(fresh));
        var cut = RenderDialog(context, feed);

        cut.Find($"#{NewsFeedDialog.KindId} input[value='Article']").Change(true);
        Assert.False(await Submit(cut));

        cut.WaitForAssertion(() => Assert.Contains("Switch to articles?", cut.Markup, StringComparison.Ordinal));
        Assert.Contains("Audio for 3 episodes will be removed from the server. Episodes and their show notes are kept.", cut.Markup, StringComparison.Ordinal);
        context.News.Verify(n => n.UpdateFeedAsync(It.IsAny<Guid>(), It.IsAny<UpdateNewsFeed>(), It.IsAny<CancellationToken>()), Times.Never);

        ConfirmButton(cut, "Cancel").Click();

        cut.WaitForAssertion(() => Assert.True(cut.Find($"#{NewsFeedDialog.KindId} input[value='Podcast']").HasAttribute("checked")
            || cut.FindComponent<OdsRadioGroup>().Instance.Value == nameof(NewsFeedKind.Podcast)));
        Assert.Contains(context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsFocusRadioGroup" && Equals(i.Arguments[0], NewsFeedDialog.KindId));
    }

    [Fact]
    public async Task A_confirmed_switch_back_that_fails_to_save_keeps_articles_selected()
    {
        var feed = PodcastsPageTests.Podcast("Show");
        await using var context = new NewsPageTestContext();
        context.News.Setup(n => n.GetFeedAsync(feed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(feed));
        context.News.Setup(n => n.UpdateFeedAsync(feed.Id, It.IsAny<UpdateNewsFeed>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<ExistingNewsFeed>(HttpStatusCode.UnprocessableEntity, NewsErrorCodes.FeedLimit));
        var cut = RenderDialog(context, feed);

        cut.Find($"#{NewsFeedDialog.KindId} input[value='Article']").Change(true);
        Assert.False(await Submit(cut));
        cut.WaitForAssertion(() => Assert.Contains("Switch to articles?", cut.Markup, StringComparison.Ordinal));

        ConfirmButton(cut, "Switch to articles").Click();
        cut.WaitForAssertion(() => Assert.False(cut.FindComponent<OdsConfirmDialog>().Instance.Open));

        cut.WaitForAssertion(() => Assert.Contains("The feed limit has been reached.", cut.Markup, StringComparison.Ordinal));
        Assert.Equal(nameof(NewsFeedKind.Article), cut.FindComponent<OdsRadioGroup>().Instance.Value);
        Assert.DoesNotContain(context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsFocusRadioGroup");
    }

    // ── The Feeds page ─────────────────────────────────────────────────────────────────────────────

    private static NewsPageTestContext FeedsContext(IReadOnlyList<ExistingNewsFeed> feeds)
    {
        var context = new NewsPageTestContext();
        context.News.Setup(n => n.ListFeedsAsync(1, NewsLimits.MaxPageSize, null, null, NewsFeedState.All, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PagedResult<ExistingNewsFeed> { Items = [.. feeds], TotalCount = feeds.Count }));
        context.NewsTags.Setup(n => n.ListAllAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new List<ExistingNewsTag>()));
        return context;
    }

    [Fact]
    public async Task Kind_podcast_ticks_the_type_filter_and_the_podcast_card_counts_episodes_and_views_them()
    {
        var article = NewsFeedsPageTests.Feed("Harbour Gazette");
        var podcast = PodcastsPageTests.Podcast("Tidewater Talks", f =>
        {
            f.Podcast!.Author = "Harbour Radio";
            f.Podcast.ArtworkId = Guid.NewGuid();
        });
        await using var context = FeedsContext([article, podcast]);
        context.Ctx.Services.GetRequiredService<NavigationManager>().NavigateTo("news-feeds?kind=podcast");

        var cut = context.Render<NewsFeedsPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Tidewater Talks"], cut.FindAll(".odc-record-name").Select(e => e.TextContent.Trim())));
        var card = cut.Find($"#nf-{podcast.Id}");
        Assert.Contains("Podcast", card.QuerySelector(".odc-chip")!.TextContent, StringComparison.Ordinal);
        Assert.Contains("Harbour Radio", card.TextContent, StringComparison.Ordinal);
        Assert.Contains("episodes", card.TextContent, StringComparison.Ordinal);
        Assert.Contains("on the server", card.TextContent, StringComparison.Ordinal);
        Assert.StartsWith("http://localhost/api/podcast-artwork/", card.QuerySelector("img")!.GetAttribute("src"), StringComparison.Ordinal);
        var byType = cut.FindAll(".odc-summary-grid > *").Single(t => t.TextContent.Contains("By type", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Articles", byType.TextContent, StringComparison.Ordinal);
        Assert.Contains("Podcasts", byType.TextContent, StringComparison.Ordinal);

        var page = cut.FindComponent<NewsFeedsPage>().Instance;
        Assert.Equal("View episodes", page.MenuFor(podcast)[0].Label);
        Assert.Equal("View articles", page.MenuFor(article)[0].Label);
    }

    private static NewsPageTestContext FeedsContext(IReadOnlyList<ExistingNewsFeed> feeds, IReadOnlyList<string> claims)
    {
        var context = new NewsPageTestContext(claims);
        context.News.Setup(n => n.ListFeedsAsync(1, NewsLimits.MaxPageSize, null, null, NewsFeedState.All, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PagedResult<ExistingNewsFeed> { Items = [.. feeds], TotalCount = feeds.Count }));
        context.NewsTags.Setup(n => n.ListAllAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new List<ExistingNewsTag>()));
        return context;
    }

    private static readonly string[] AudioClaims = [.. NewsPageTestContext.AllNewsClaims, Odyssey.Dtos.Authorization.PermissionClaims.PodcastAudioCreate];

    [Fact]
    public async Task Download_all_episodes_is_offered_only_on_an_active_podcast_to_a_podcast_audio_create_holder()
    {
        var podcast = PodcastsPageTests.Podcast("Tidewater Talks");
        var paused = PodcastsPageTests.Podcast("Quiet Hour", f => f.IsActive = false);
        var archived = PodcastsPageTests.Podcast("Old Show", f => f.ArchivedAtUtc = NewsPageTestContext.Now.UtcDateTime);
        var article = NewsFeedsPageTests.Feed("Harbour Gazette");
        await using (var context = FeedsContext([podcast, paused, archived, article], AudioClaims))
        {
            var cut = context.Render<NewsFeedsPage>();
            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".odc-record-name")));
            var page = cut.FindComponent<NewsFeedsPage>().Instance;
            Assert.Equal(["View episodes", "Download all episodes"], page.MenuFor(podcast).Take(2).Select(i => i.Label));
            Assert.DoesNotContain(page.MenuFor(paused), i => i.Label == "Download all episodes");
            Assert.DoesNotContain(page.MenuFor(archived), i => i.Label == "Download all episodes");
            Assert.DoesNotContain(page.MenuFor(article), i => i.Label == "Download all episodes");
        }

        await using var without = FeedsContext([podcast], NewsPageTestContext.AllNewsClaims);
        var plain = without.Render<NewsFeedsPage>();
        plain.WaitForAssertion(() => Assert.NotEmpty(plain.FindAll(".odc-record-name")));
        Assert.DoesNotContain(plain.FindComponent<NewsFeedsPage>().Instance.MenuFor(podcast), i => i.Label == "Download all episodes");
    }

    [Fact]
    public async Task Download_all_episodes_confirms_with_the_servers_count_and_queues_them()
    {
        var podcast = PodcastsPageTests.Podcast("Tidewater Talks");
        await using var context = FeedsContext([podcast], AudioClaims);
        context.Podcasts.Setup(p => p.GetDownloadAllPreviewAsync(podcast.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PodcastBulkDownloadPreview { EligibleCount = 12, DeclaredBytes = 10L * 1024 * 1024, UndeclaredSizeCount = 2 }));
        context.Podcasts.Setup(p => p.DownloadAllAsync(podcast.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PodcastBulkDownloadResult { QueuedCount = 12 }));
        var cut = context.Render<NewsFeedsPage>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".odc-record-name")));
        var page = cut.FindComponent<NewsFeedsPage>();

        var item = page.Instance.MenuFor(podcast).Single(i => i.Label == "Download all episodes");
        await cut.InvokeAsync(() => item.OnClick.InvokeAsync());

        cut.WaitForAssertion(() => Assert.Contains("12 episodes aren’t on the server yet", cut.Find("#nf-dla-desc").TextContent, StringComparison.Ordinal));
        Assert.Contains("(2 give no size)", cut.Find("#nf-dla-desc").TextContent, StringComparison.Ordinal);
        cut.Find("#nf-dla-confirm").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("#nf-dla-desc")));
        context.Podcasts.Verify(p => p.DownloadAllAsync(podcast.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Download_all_episodes_with_nothing_to_queue_offers_close_only_and_a_full_store_shows_in_place()
    {
        var podcast = PodcastsPageTests.Podcast("Tidewater Talks");
        await using var context = FeedsContext([podcast], AudioClaims);
        context.Podcasts.SetupSequence(p => p.GetDownloadAllPreviewAsync(podcast.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PodcastBulkDownloadPreview { EligibleCount = 0 }))
            .ReturnsAsync(Ok(new PodcastBulkDownloadPreview { EligibleCount = 1, DeclaredBytes = 1024 }));
        context.Podcasts.Setup(p => p.DownloadAllAsync(podcast.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Odyssey.ApiClient.ApiResult<PodcastBulkDownloadResult>.Failure((HttpStatusCode)507,
                new Odyssey.ApiClient.ApiProblem { Code = NewsErrorCodes.PodcastAudioQuotaReached }));
        var cut = context.Render<NewsFeedsPage>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".odc-record-name")));
        var page = cut.FindComponent<NewsFeedsPage>();
        Task Open() => cut.InvokeAsync(() => page.Instance.MenuFor(podcast).Single(i => i.Label == "Download all episodes").OnClick.InvokeAsync());

        await Open();
        cut.WaitForAssertion(() => Assert.Contains("Every episode is already on the server", cut.Find("#nf-dla-desc").TextContent, StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("#nf-dla-confirm"));
        var close = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Close");
        Assert.Equal("true", close.GetAttribute("data-dialog-cancel"));
        close.Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("#nf-dla-desc")));

        await Open();
        cut.WaitForAssertion(() => Assert.Contains("1 episode isn’t on the server yet", cut.Find("#nf-dla-desc").TextContent, StringComparison.Ordinal));
        cut.Find("#nf-dla-confirm").Click();
        cut.WaitForAssertion(() => Assert.Contains("audio storage limit is reached", cut.Markup, StringComparison.Ordinal));
        Assert.NotEmpty(cut.FindAll("#nf-dla-desc"));
    }

    [Fact]
    public async Task An_expanded_podcast_card_shows_its_automation_tiles()
    {
        var podcast = PodcastsPageTests.Podcast("Tidewater Talks", f =>
        {
            f.Podcast!.AutoDownload = true;
            f.Podcast.AutoDeleteEnabled = true;
            f.Podcast.AutoDeleteAfterDays = 30;
        });
        await using var context = FeedsContext([podcast]);

        var cut = context.Render<NewsFeedsPage>();
        cut.WaitForElement($"#nf-{podcast.Id} .odc-record-trigger").Click();

        cut.WaitForAssertion(() => Assert.Contains("Auto-download", cut.Find($"#nf-{podcast.Id}").TextContent, StringComparison.Ordinal));
        Assert.Contains("After 30 days", cut.Find($"#nf-{podcast.Id}").TextContent, StringComparison.Ordinal);
        Assert.Contains("Audio on the server", cut.Find($"#nf-{podcast.Id}").TextContent, StringComparison.Ordinal);
    }

    [Fact] // issue #614 AC 6, AC 7
    public async Task An_undecided_card_shows_detecting_type_and_a_decided_one_its_type_tile()
    {
        var pending = NewsFeedsPageTests.Feed("Pending feed", f => { f.KindSource = NewsFeedKindSource.Pending; f.Health = NewsFeedHealth.Pending; });
        var detected = PodcastsPageTests.Podcast("Detected show", f => f.KindSource = NewsFeedKindSource.Detected);
        await using var context = FeedsContext([pending, detected]);

        var cut = context.Render<NewsFeedsPage>();
        var card = cut.WaitForElement($"#nf-{pending.Id}");
        var chips = card.QuerySelectorAll(".odc-chip").Select(c => c.TextContent.Trim()).ToList();
        Assert.Contains(chips, c => c.EndsWith("Detecting type", StringComparison.Ordinal));
        Assert.True(chips.FindIndex(c => c.EndsWith("Detecting type", StringComparison.Ordinal)) < chips.FindIndex(c => c.Contains("Pending first fetch", StringComparison.Ordinal)));

        cut.Find($"#nf-{pending.Id} .odc-record-trigger").Click();
        cut.WaitForAssertion(() => Assert.Contains("Health", cut.Find($"#nf-{pending.Id}").TextContent, StringComparison.Ordinal));
        // No Type tile while detecting: the chip already says it (it would read "Articles").
        Assert.DoesNotContain(cut.Find($"#nf-{pending.Id}").QuerySelectorAll(".odc-infotile"), t => t.TextContent.Contains("Articles", StringComparison.Ordinal));

        cut.Find($"#nf-{detected.Id} .odc-record-trigger").Click();
        cut.WaitForAssertion(() => Assert.Contains("Podcast · detected automatically", cut.Find($"#nf-{detected.Id}").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("Detecting type", cut.Find($"#nf-{detected.Id}").TextContent, StringComparison.Ordinal);
    }

    // ── News ───────────────────────────────────────────────────────────────────────────────────────

    private static NewsPageTestContext NewsContext(params NewsFeedCatalogueEntry[] catalogue)
    {
        var context = new NewsPageTestContext();
        context.News.Setup(n => n.GetCatalogueAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Ok(catalogue.ToList()));
        context.NewsTags.Setup(n => n.ListAllAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new List<ExistingNewsTag>()));
        context.News.Setup(n => n.GetUnreadCountsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Ok(new NewsUnreadCounts()));
        context.News.Setup(n => n.ListArticlesAsync(It.IsAny<Odyssey.ApiClient.Resources.NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new NewsArticlePage { Items = [], TotalCount = 0 }));
        return context;
    }

    private static readonly NewsFeedCatalogueEntry ArticleEntry =
        new() { Id = Guid.NewGuid(), DisplayTitle = "Harbour Gazette", Kind = NewsFeedKind.Article, ArticleCount = 3 };

    private static readonly NewsFeedCatalogueEntry PodcastEntry =
        new() { Id = Guid.NewGuid(), DisplayTitle = "Tidewater Talks", Kind = NewsFeedKind.Podcast, ArticleCount = 9 };

    [Fact]
    public async Task News_redirects_a_podcast_link_to_podcasts()
    {
        await using var context = NewsContext(ArticleEntry, PodcastEntry);
        var nav = context.Ctx.Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo($"news?feedId={PodcastEntry.Id}");

        var cut = context.Render<NewsPage>();

        cut.WaitForAssertion(() => Assert.EndsWith($"podcasts?feedId={PodcastEntry.Id}", nav.Uri, StringComparison.Ordinal));
        context.News.Verify(n => n.ListArticlesAsync(It.IsAny<Odyssey.ApiClient.Resources.NewsArticleListFilter>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task News_leaves_podcasts_out_of_its_feed_filter()
    {
        await using var context = NewsContext(ArticleEntry, PodcastEntry);

        var cut = context.Render<NewsPage>();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".nw-loading")));
        Assert.Equal(["Harbour Gazette"], cut.FindComponent<NewsPage>().Instance.FeedOptions.Select(o => o.Label));
    }

    // ── Background jobs ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_status_panel_counts_artwork_in_the_image_bar_and_adds_an_audio_bar_with_the_graced_bytes()
    {
        const long GiB = 1024L * 1024 * 1024;
        using var ctx = new BunitContext();
        ctx.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        var status = new NewsStatus
        {
            Storage = NewsStorageState.Ready,
            ImageBytes = 4 * GiB,
            ArtworkBytes = 1 * GiB,
            ImageQuotaBytes = 20 * GiB,
            TextAndSourceBytes = 1 * GiB,
            TextAndSourceQuotaBytes = 20 * GiB,
            AudioBytes = 9 * GiB,
            AudioPendingReleaseBytes = 1 * GiB,
            AudioQuotaBytes = 10 * GiB,
            AudioQuotaReached = true,
            TopFeedsByAudioBytes = [new() { FeedId = Guid.NewGuid(), DisplayTitle = "Tidewater Talks", AudioBytes = 9 * GiB }],
        };

        var cut = ctx.Render<NewsStatusPanel>(p => p.Add(c => c.Status, status));

        var bars = cut.FindAll("[role=progressbar]");
        Assert.Equal(3, bars.Count);
        Assert.Equal("25", bars[0].GetAttribute("aria-valuenow"));
        Assert.Equal("Audio", cut.Find($"#{bars[2].GetAttribute("aria-labelledby")}").TextContent.Trim());
        Assert.Equal($"Full, {NewsStatusPanel.GiB(10 * GiB)} of {NewsStatusPanel.GiB(10 * GiB)} GiB", bars[2].GetAttribute("aria-valuetext"));
        Assert.Contains($"{NewsStatusPanel.GiB(GiB)} GiB awaiting removal", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Largest podcasts by audio", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Artwork", cut.Markup, StringComparison.Ordinal);
    }

    /// <summary>Counts <see cref="INewsCatalogueCache.Invalidate"/> over the real cache.</summary>
    private sealed class CountingCatalogue(NewsCatalogueCache inner) : INewsCatalogueCache
    {
        public int Invalidations { get; private set; }

        public Task<Odyssey.ApiClient.ApiResult<List<NewsFeedCatalogueEntry>>> GetCatalogueAsync(CancellationToken ct = default) => inner.GetCatalogueAsync(ct);

        public Task<Odyssey.ApiClient.ApiResult<List<ExistingNewsTag>>> GetTagsAsync(CancellationToken ct = default) => inner.GetTagsAsync(ct);

        public void Invalidate()
        {
            Invalidations++;
            inner.Invalidate();
        }

        public void InvalidateTags() => inner.InvalidateTags();
    }

    [Fact] // issue #614 AC 12
    public async Task Leaving_the_import_for_podcasts_invalidates_the_catalogue_but_skips_the_reload_and_announcement()
    {
        await using var context = FeedsContext([NewsFeedsPageTests.Feed("Harbour Gazette")]);
        CountingCatalogue? counting = null;
        context.Ctx.Services.AddScoped<INewsCatalogueCache>(sp => counting = new CountingCatalogue(ActivatorUtilities.CreateInstance<NewsCatalogueCache>(sp)));
        var cut = context.Render<NewsFeedsPage>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".odc-record")));
        context.News.Invocations.Clear();

        await cut.InvokeAsync(() => cut.FindComponent<NewsFeedsPage>().Instance.OnImportClosedForNavigation(sent: true));

        Assert.Equal(1, counting!.Invalidations);
        Assert.DoesNotContain(context.News.Invocations, i => i.Method.Name == nameof(Odyssey.ApiClient.Resources.INewsApiClient.ListFeedsAsync));
        Assert.DoesNotContain("Feed list updated.", cut.Markup, StringComparison.Ordinal);
    }
}
