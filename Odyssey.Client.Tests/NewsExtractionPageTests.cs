using System.Net;
using Bunit;
using Moq;
using Odyssey.ApiClient;
using Odyssey.Client.Pages.Internet;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;
using Xunit;
using static Odyssey.Client.Tests.NewsPageTestContext;
using static Odyssey.Client.Tests.NewsPageTests;

namespace Odyssey.Client.Tests;

/// <summary>
/// Full-article extraction on /news (issue #606 §3.2–§3.5, §7.2, §10; AC 1–6, 13, 14, 21): the default view on expand,
/// the automatic request after 1 s, polling to a terminal status and the switch to the reader's own result, the
/// request-time notices (silent for Auto), the AI copy's label, the menu items and the claim gates.
/// </summary>
public class NewsExtractionPageTests
{
    internal static readonly string[] Extractors =
        [.. AllNewsClaims, PermissionClaims.NewsExtract, PermissionClaims.NewsExtractAi];

    internal static readonly string[] StandardOnly = [.. AllNewsClaims, PermissionClaims.NewsExtract];

    internal static NewsArticleExtractionSummary Summary(NewsExtractionMethod method, NewsExtractionStatus status,
        bool hasCopy = false, DateTime? completed = null, string? failure = null, bool stale = false) => new()
        {
            Method = method,
            Status = status,
            FailureCode = failure,
            RequestedAtUtc = Now.UtcDateTime.AddMinutes(-5),
            CompletedAtUtc = completed ?? (status is NewsExtractionStatus.Queued or NewsExtractionStatus.Running ? null : Now.UtcDateTime.AddMinutes(-4)),
            HasCopy = hasCopy,
            CopyExtractedAtUtc = hasCopy ? Now.UtcDateTime.AddMinutes(-4) : null,
            CopyTextLength = hasCopy ? 400 : null,
            CopyIsStale = stale,
        };

    internal static NewsArticleExtractionDetail Copy(NewsExtractionMethod method, NewsExtractionStatus status, string? text,
        DateTime? extractedAt = null) => new()
        {
            Method = method,
            Status = status,
            RequestedAtUtc = Now.UtcDateTime.AddMinutes(-1),
            CompletedAtUtc = status is NewsExtractionStatus.Queued or NewsExtractionStatus.Running ? null : Now.UtcDateTime,
            HasCopy = text is not null,
            CopyExtractedAtUtc = text is null ? null : extractedAt ?? Now.UtcDateTime.AddMinutes(-4),
            Text = text,
            AiExtracted = method == NewsExtractionMethod.Ai,
            FetchedHost = "news.example",
        };

    /// <summary>A page whose one article's detail carries <paramref name="block"/>.</summary>
    internal static NewsPageTestContext ContextWith(NewsArticleSummary article, NewsArticleExtractionBlock block, IReadOnlyList<string>? claims = null)
    {
        var context = Context([article], claims ?? Extractors);
        context.News.Setup(n => n.GetArticleAsync(article.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Ok(DetailOf(article, d => d.Extraction = block)));
        context.News.Setup(n => n.GetAiExtractionOptionsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(NewsAiExtractionDialogTests.Options()));
        return context;
    }

    internal static NewsArticleExtractionBlock Block(NewsExtractionMode mode = NewsExtractionMode.Manual, bool hasLink = true,
        NewsArticleExtractionSummary? standard = null, NewsArticleExtractionSummary? ai = null, bool autoEligible = false) => new()
        {
            FeedMode = mode,
            HasLink = hasLink,
            AutoEligible = autoEligible,
            Standard = standard,
            Ai = ai,
        };

    private static IRenderedComponent<Bunit.Rendering.ContainerFragment> Opened(NewsPageTestContext context, NewsArticleSummary article)
    {
        var cut = context.Render<NewsPage>();
        cut.WaitForAssertion(() => Assert.Single(CardNames(cut)));
        Expand(cut, article);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll($"#{NewsArticleCard.ReadingId(article.Id)} .nw-body, #{NewsArticleCard.ReadingId(article.Id)} .nw-detail-loading")));
        return cut;
    }

    private static string Body(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, NewsArticleSummary article) =>
        cut.Find($"#{NewsArticleCard.ReadingId(article.Id)} .nw-body").TextContent;

    private static List<string> Versions(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) =>
        [.. cut.FindAll(".nw-extract [role=radio]").Select(b => b.TextContent.Trim())];

    private static string Checked(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) =>
        cut.Find(".nw-extract [role=radio][aria-checked=true]").TextContent.Trim();

    /// <summary>A button's visible label, without its decorative icon ligature.</summary>
    internal static string Label(AngleSharp.Dom.INode node) =>
        node is AngleSharp.Dom.IElement { ClassList: var classes } && classes.Contains("material-icons") ? string.Empty
        : node.NodeType == AngleSharp.Dom.NodeType.Text ? node.TextContent
        : string.Concat(node.ChildNodes.Select(Label)).Trim();

    private static AngleSharp.Dom.IElement BarButton(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, string label) =>
        cut.FindAll(".nw-extract button").Single(b => Label(b) == label);

    private static Task Advance(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, NewsPageTestContext context, double seconds) =>
        cut.InvokeAsync(() => context.Time.Advance(TimeSpan.FromSeconds(seconds)));

    private static void Polls(NewsPageTestContext context, NewsArticleSummary article, NewsExtractionMethod method, int times) =>
        context.News.Verify(n => n.GetExtractionAsync(article.Id, method, It.IsAny<CancellationToken>()), Times.Exactly(times));

    // ── Default view (§3.2; AC 3, 4) ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Expand_opens_on_the_full_article_when_a_standard_copy_exists()
    {
        var article = Article("Story");
        await using var context = ContextWith(article, Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Succeeded, hasCopy: true, stale: true)));
        context.News.Setup(n => n.GetExtractionAsync(article.Id, NewsExtractionMethod.Standard, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Copy(NewsExtractionMethod.Standard, NewsExtractionStatus.Succeeded, "The whole story.") with { CopyIsStale = true }));

        var cut = Opened(context, article);

        cut.WaitForAssertion(() => Assert.Contains("The whole story.", Body(cut, article), StringComparison.Ordinal));
        Assert.Equal([NewsExtractionTexts.FeedText, NewsExtractionTexts.FullArticle], Versions(cut));
        Assert.Equal(NewsExtractionTexts.FullArticle, Checked(cut));
        Assert.Equal("Article version", cut.Find(".nw-extract [role=radiogroup]").GetAttribute("aria-label"));
        var line = cut.Find(".nw-extract-line").TextContent;
        Assert.Contains("Full article from news.example, extracted", line, StringComparison.Ordinal);
        Assert.Contains("The feed has changed since. Use Extract again to refresh.", line, StringComparison.Ordinal);
        Assert.Equal("Extract again", Label(cut.Find(".nw-extract-actions button")));
        Assert.NotNull(cut.Find($"p#{NewsArticleCard.BodyIdPrefix(article.Id, NewsExtractionView.Full)}-p0"));
        Assert.Equal(NewsArticleCard.NameIdOf(article.Id), cut.Find(".nw-extract").GetAttribute("aria-labelledby"));

        // Selecting Feed text shows the feed body with no request (AC 2).
        cut.FindAll(".nw-extract [role=radio]").Single(b => b.TextContent.Trim() == NewsExtractionTexts.FeedText).Click();
        cut.WaitForAssertion(() => Assert.Contains("First paragraph.", Body(cut, article), StringComparison.Ordinal));
        Polls(context, article, NewsExtractionMethod.Standard, 1);
        context.News.Verify(n => n.RequestStandardExtractionAsync(It.IsAny<Guid>(), It.IsAny<NewsExtractionTrigger>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_ai_only_copy_never_opens_by_default_and_is_labelled_whenever_shown(bool guest)
    {
        var article = Article("Council minutes");
        await using var context = ContextWith(article, Block(ai: Summary(NewsExtractionMethod.Ai, NewsExtractionStatus.Succeeded, hasCopy: true)),
            guest ? ReaderOnly : Extractors);
        context.News.Setup(n => n.GetExtractionAsync(article.Id, NewsExtractionMethod.Ai, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Copy(NewsExtractionMethod.Ai, NewsExtractionStatus.Succeeded, "<script>alert(1)</script> <a href=\"javascript:x\">AI text</a>")));

        var cut = Opened(context, article);

        cut.WaitForAssertion(() => Assert.Equal(NewsExtractionTexts.FeedText, Checked(cut)));
        Assert.Contains("First paragraph.", Body(cut, article), StringComparison.Ordinal);
        Assert.Equal(!guest, cut.FindAll(".nw-extract-actions button").Count > 0);
        Polls(context, article, NewsExtractionMethod.Ai, 0);

        cut.FindAll(".nw-extract [role=radio]").Single(b => b.TextContent.Trim() == NewsExtractionTexts.AiVersion).Click();

        cut.WaitForAssertion(() => Assert.Contains("<script>alert(1)</script>", Body(cut, article), StringComparison.Ordinal));
        Assert.Empty(cut.FindAll(".nw-body script, .nw-body a"));
        var line = cut.Find(".nw-extract-line");
        Assert.Equal("AI-extracted", Label(line.QuerySelector(".odc-chip")!));
        Assert.Contains("It may differ from the original page.", line.TextContent, StringComparison.Ordinal);
        Assert.Equal("true", line.QuerySelector(".odc-chip .material-icons")!.GetAttribute("aria-hidden"));
        if (guest)
        {
            context.News.Verify(n => n.GetAiExtractionOptionsAsync(It.IsAny<CancellationToken>()), Times.Never);
        }
    }

    [Fact]
    public async Task An_off_feed_or_no_link_renders_no_button_and_nothing_at_all_without_copies()
    {
        var article = Article("Circuit notes");
        await using var context = ContextWith(article, Block(NewsExtractionMode.Off));

        var cut = Opened(context, article);

        cut.WaitForAssertion(() => Assert.Contains("First paragraph.", Body(cut, article), StringComparison.Ordinal));
        Assert.Empty(cut.FindAll(".nw-extract"));
        Assert.DoesNotContain("Extract full text", MenuLabels(cut, article));
    }

    [Fact]
    public async Task A_user_without_the_ai_claim_gets_no_ai_button_or_item_and_no_options_read()
    {
        var article = Article("Story");
        await using var context = ContextWith(article, Block(), StandardOnly);

        var cut = Opened(context, article);

        cut.WaitForAssertion(() => Assert.Equal(["Extract full text"], cut.FindAll(".nw-extract-actions button").Select(Label)));
        var menu = MenuLabels(cut, article);
        Assert.Contains("Extract full text", menu);
        Assert.DoesNotContain(NewsExtractionTexts.ExtractWithAi, menu);
        context.News.Verify(n => n.GetAiExtractionOptionsAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task The_menu_offers_the_extraction_items_and_the_versions_not_on_screen()
    {
        var article = Article("Bibliotek");
        await using var context = ContextWith(article, Block(
            standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Succeeded, hasCopy: true),
            ai: Summary(NewsExtractionMethod.Ai, NewsExtractionStatus.Succeeded, hasCopy: true)));
        context.News.Setup(n => n.GetExtractionAsync(article.Id, NewsExtractionMethod.Standard, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Copy(NewsExtractionMethod.Standard, NewsExtractionStatus.Succeeded, "Full.")));

        var cut = Opened(context, article);
        cut.WaitForAssertion(() => Assert.Equal(NewsExtractionTexts.FullArticle, Checked(cut)));

        var menu = MenuLabels(cut, article);
        Assert.Contains("Extract full text again", menu);
        Assert.Contains(NewsExtractionTexts.ExtractWithAi, menu);
        Assert.Contains("Show feed text", menu);
        Assert.Contains("Show AI version", menu);
        Assert.DoesNotContain("Show full article", menu);
        Assert.Equal([NewsExtractionTexts.FeedText, NewsExtractionTexts.FullArticle, NewsExtractionTexts.AiVersion], Versions(cut));
        Assert.NotNull(cut.Find($"#{NewsArticleCard.ActionsId(article.Id)} button"));
    }

    // ── Automatic (§3.5, S#5; AC 5) ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_auto_eligible_card_sends_one_auto_request_after_a_second_open_and_never_a_second()
    {
        var article = Article("Storm warning");
        await using var context = ContextWith(article, Block(NewsExtractionMode.Auto, autoEligible: true));
        context.News.Setup(n => n.RequestStandardExtractionAsync(article.Id, NewsExtractionTrigger.Auto, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<NewsArticleExtractionSummary>.Success(Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Queued), HttpStatusCode.Accepted));
        context.News.Setup(n => n.GetExtractionAsync(article.Id, NewsExtractionMethod.Standard, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Copy(NewsExtractionMethod.Standard, NewsExtractionStatus.Running, null)));

        var cut = Opened(context, article);
        await Advance(cut, context, 0.9);
        context.News.Verify(n => n.RequestStandardExtractionAsync(It.IsAny<Guid>(), It.IsAny<NewsExtractionTrigger>(), It.IsAny<CancellationToken>()), Times.Never);

        await Advance(cut, context, 0.2);

        cut.WaitForAssertion(() => context.News.Verify(n => n.RequestStandardExtractionAsync(article.Id, NewsExtractionTrigger.Auto, It.IsAny<CancellationToken>()), Times.Once));
        cut.WaitForAssertion(() => Assert.Contains(NewsExtractionTexts.RunningStandard, cut.Find(".nw-extract-status").TextContent, StringComparison.Ordinal));
        Assert.Equal("true", BarButton(cut, NewsExtractionTexts.Extracting).GetAttribute("aria-disabled"));
        Assert.NotNull(cut.Find(".nw-extract-spin"));
        Assert.True(cut.FindComponent<NewsArticleExtractionBar>().FindComponent<Odyssey.Client.Components.OdsSpinner>().Instance.Decorative);

        Expand(cut, article); // collapse
        Expand(cut, article); // and open again
        await Advance(cut, context, 2);
        context.News.Verify(n => n.RequestStandardExtractionAsync(It.IsAny<Guid>(), It.IsAny<NewsExtractionTrigger>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_card_collapsed_within_the_second_sends_nothing()
    {
        var article = Article("Storm warning");
        await using var context = ContextWith(article, Block(NewsExtractionMode.Auto, autoEligible: true));

        var cut = Opened(context, article);
        await Advance(cut, context, 0.5);
        Expand(cut, article);
        await Advance(cut, context, 2);

        context.News.Verify(n => n.RequestStandardExtractionAsync(It.IsAny<Guid>(), It.IsAny<NewsExtractionTrigger>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_429_on_the_automatic_request_is_silent()
    {
        var article = Article("Storm warning");
        await using var context = ContextWith(article, Block(NewsExtractionMode.Auto, autoEligible: true));
        context.News.Setup(n => n.RequestStandardExtractionAsync(article.Id, NewsExtractionTrigger.Auto, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<NewsArticleExtractionSummary>(HttpStatusCode.TooManyRequests, NewsErrorCodes.ExtractionQueueFull));

        var cut = Opened(context, article);
        await Advance(cut, context, 1.1);

        cut.WaitForAssertion(() => context.News.Verify(n => n.RequestStandardExtractionAsync(article.Id, NewsExtractionTrigger.Auto, It.IsAny<CancellationToken>()), Times.Once));
        cut.WaitForAssertion(() => Assert.Equal("Extract full text", Label(cut.Find(".nw-extract-actions button"))));
        Assert.Empty(cut.FindAll(".nw-extract-notice"));
        Assert.DoesNotContain(cut.FindAll(".mud-snackbar-content-message"), s => s.TextContent.Contains("extraction", StringComparison.OrdinalIgnoreCase));
    }

    // ── A request and its polling (§3.5, §10; AC 1, 13) ────────────────────────────────────────────

    [Fact]
    public async Task Extract_full_text_polls_to_succeeded_switches_and_says_so_once()
    {
        var article = Article("Ferry");
        await using var context = ContextWith(article, Block());
        context.News.Setup(n => n.RequestStandardExtractionAsync(article.Id, NewsExtractionTrigger.User, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<NewsArticleExtractionSummary>.Success(Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Queued), HttpStatusCode.Accepted));
        context.News.SetupSequence(n => n.GetExtractionAsync(article.Id, NewsExtractionMethod.Standard, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Copy(NewsExtractionMethod.Standard, NewsExtractionStatus.Running, null)))
            .ReturnsAsync(Ok(Copy(NewsExtractionMethod.Standard, NewsExtractionStatus.Succeeded, "The full ferry story.", Now.UtcDateTime)));

        var cut = Opened(context, article);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".nw-extract [role=radiogroup]")));
        BarButton(cut, "Extract full text").Click();

        cut.WaitForAssertion(() => Assert.Equal("true", BarButton(cut, NewsExtractionTexts.Extracting).GetAttribute("aria-disabled")));
        Assert.Null(BarButton(cut, NewsExtractionTexts.Extracting).GetAttribute("aria-label"));
        cut.WaitForAssertion(() => Assert.Contains(NewsExtractionTexts.RunningStandard, Polite(cut), StringComparison.Ordinal));
        Assert.Contains(NewsExtractionTexts.ExtractWithAi, cut.Find(".nw-extract-actions").TextContent, StringComparison.Ordinal);

        await Advance(cut, context, 2);
        cut.WaitForAssertion(() => Polls(context, article, NewsExtractionMethod.Standard, 1));
        Assert.Contains("First paragraph.", Body(cut, article), StringComparison.Ordinal);

        await Advance(cut, context, 2);

        cut.WaitForAssertion(() => Assert.Contains("The full ferry story.", Body(cut, article), StringComparison.Ordinal));
        Assert.Equal(NewsExtractionTexts.FullArticle, Checked(cut));
        cut.WaitForAssertion(() => Assert.Contains(NewsExtractionTexts.SwitchedStandard, Polite(cut), StringComparison.Ordinal));
        Assert.Equal("Extract again", Label(cut.Find(".nw-extract-actions button")));

        await Advance(cut, context, 30);
        Polls(context, article, NewsExtractionMethod.Standard, 2);
    }

    [Fact]
    public async Task A_finished_run_while_the_reader_is_in_the_text_shows_ready_instead_of_switching()
    {
        var article = Article("Ferry");
        await using var context = ContextWith(article, Block());
        context.Ctx.JSInterop.Setup<bool>("odsNewsReadingInProgress", _ => true).SetResult(true);
        context.News.Setup(n => n.RequestStandardExtractionAsync(article.Id, NewsExtractionTrigger.User, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<NewsArticleExtractionSummary>.Success(Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Queued), HttpStatusCode.Accepted));
        context.News.Setup(n => n.GetExtractionAsync(article.Id, NewsExtractionMethod.Standard, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Copy(NewsExtractionMethod.Standard, NewsExtractionStatus.Succeeded, "The full ferry story.", Now.UtcDateTime)));

        var cut = Opened(context, article);
        cut.WaitForAssertion(() => BarButton(cut, "Extract full text").Click());
        await Advance(cut, context, 2);

        cut.WaitForAssertion(() => Assert.Contains(NewsExtractionTexts.ReadyStandard, cut.Find(".nw-extract-status").TextContent, StringComparison.Ordinal));
        Assert.Equal(NewsExtractionTexts.FeedText, Checked(cut));
        Assert.Contains("First paragraph.", Body(cut, article), StringComparison.Ordinal);
        cut.WaitForAssertion(() => Assert.Contains(NewsExtractionTexts.ReadyStandard, Polite(cut), StringComparison.Ordinal));

        BarButton(cut, "Show full article").Click();

        cut.WaitForAssertion(() => Assert.Contains("The full ferry story.", Body(cut, article), StringComparison.Ordinal));
        Assert.Contains(context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsNewsFocusCheckedVersion");
    }

    [Fact]
    public async Task Polling_stops_on_collapse_and_resumes_on_re_expand()
    {
        var article = Article("Ferry");
        await using var context = ContextWith(article, Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Running)));
        context.News.Setup(n => n.GetExtractionAsync(article.Id, NewsExtractionMethod.Standard, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Copy(NewsExtractionMethod.Standard, NewsExtractionStatus.Running, null)));

        var cut = Opened(context, article);
        cut.WaitForAssertion(() => Assert.Contains(NewsExtractionTexts.RunningStandard, cut.Find(".nw-extract-status").TextContent, StringComparison.Ordinal));
        // Nothing is said on expand without a run of the reader's own (§6.5).
        Assert.DoesNotContain(NewsExtractionTexts.RunningStandard, Polite(cut), StringComparison.Ordinal);
        await Advance(cut, context, 2);
        cut.WaitForAssertion(() => Polls(context, article, NewsExtractionMethod.Standard, 1));

        Expand(cut, article);
        await Advance(cut, context, 20);
        Polls(context, article, NewsExtractionMethod.Standard, 1);

        Expand(cut, article);
        await Advance(cut, context, 2);
        cut.WaitForAssertion(() => Polls(context, article, NewsExtractionMethod.Standard, 2));
    }

    [Fact]
    public async Task Polling_waits_out_retry_after_and_three_failed_reads_show_retry()
    {
        var article = Article("Ferry");
        await using var context = ContextWith(article, Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Running)));
        context.News.SetupSequence(n => n.GetExtractionAsync(article.Id, NewsExtractionMethod.Standard, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<NewsArticleExtractionDetail>(HttpStatusCode.ServiceUnavailable, NewsErrorCodes.Busy, TimeSpan.FromSeconds(10)))
            .ReturnsAsync(Fail<NewsArticleExtractionDetail>(HttpStatusCode.InternalServerError))
            .ReturnsAsync(Fail<NewsArticleExtractionDetail>(HttpStatusCode.InternalServerError))
            .ReturnsAsync(Fail<NewsArticleExtractionDetail>(HttpStatusCode.InternalServerError));

        var cut = Opened(context, article);
        await Advance(cut, context, 2);
        cut.WaitForAssertion(() => Polls(context, article, NewsExtractionMethod.Standard, 1));
        await Advance(cut, context, 5);
        Polls(context, article, NewsExtractionMethod.Standard, 1);
        await Advance(cut, context, 5);
        cut.WaitForAssertion(() => Polls(context, article, NewsExtractionMethod.Standard, 2));
        await Advance(cut, context, 2);
        cut.WaitForAssertion(() => Polls(context, article, NewsExtractionMethod.Standard, 3));
        await Advance(cut, context, 2);
        cut.WaitForAssertion(() => Polls(context, article, NewsExtractionMethod.Standard, 4));

        cut.WaitForAssertion(() => Assert.Contains(NewsExtractionTexts.ReadError, cut.Find(".nw-extract-notice").TextContent, StringComparison.Ordinal));
        Assert.Null(cut.Find(".nw-extract-notice .mud-alert").GetAttribute("role"));
        Assert.Contains("Retry", cut.Find(".nw-extract-notice button").TextContent, StringComparison.Ordinal);
        await Advance(cut, context, 30);
        Polls(context, article, NewsExtractionMethod.Standard, 4);
    }

    // ── Request-time refusals (§7.2; AC 8) ─────────────────────────────────────────────────────────

    public static TheoryData<HttpStatusCode, string?, int?, string> Refusals => new()
    {
        { HttpStatusCode.TooManyRequests, null, 720, "Too many extraction requests. Try again in 12 min." },
        { HttpStatusCode.TooManyRequests, NewsErrorCodes.ExtractionQueueFull, null, NewsExtractionTexts.QueueFull },
        { HttpStatusCode.Forbidden, null, null, NewsExtractionTexts.NoLongerAllowed },
        { HttpStatusCode.Conflict, NewsErrorCodes.ExtractionNoLink, null, NewsExtractionTexts.NoLink },
        { HttpStatusCode.InternalServerError, null, null, NewsExtractionTexts.CouldNotStart },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_refused_manual_request_shows_its_sentence_inline_and_never_a_toast(HttpStatusCode status, string? code, int? retryAfter, string text)
    {
        var article = Article("Ferry");
        await using var context = ContextWith(article, Block());
        context.News.Setup(n => n.RequestStandardExtractionAsync(article.Id, NewsExtractionTrigger.User, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<NewsArticleExtractionSummary>(status, code, retryAfter is { } s ? TimeSpan.FromSeconds(s) : null));

        var cut = Opened(context, article);
        cut.WaitForAssertion(() => BarButton(cut, "Extract full text").Click());

        cut.WaitForAssertion(() => Assert.Contains(text, cut.Find(".nw-extract-notice").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("Server said", cut.Markup, StringComparison.Ordinal);
        cut.WaitForAssertion(() => Assert.Contains(text, Polite(cut), StringComparison.Ordinal));
        Assert.Equal(status == HttpStatusCode.InternalServerError, cut.FindAll(".nw-extract-notice button").Any(b => b.TextContent.Contains("Try again", StringComparison.Ordinal)));
        Assert.Equal("Extract full text", Label(cut.Find(".nw-extract-actions button")));
    }

    [Fact]
    public async Task A_failed_result_names_its_cause_keeps_the_earlier_copy_and_suggests_ai_in_words()
    {
        var article = Article("Harbour works");
        await using var context = ContextWith(article, Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Failed,
            hasCopy: true, completed: Now.UtcDateTime.AddHours(-1), failure: NewsExtractionFailureCodes.HttpStatus)));
        context.News.Setup(n => n.GetExtractionAsync(article.Id, NewsExtractionMethod.Standard, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Copy(NewsExtractionMethod.Standard, NewsExtractionStatus.Failed, "Earlier copy.") with
            {
                FailureCode = NewsExtractionFailureCodes.HttpStatus,
                CompletedAtUtc = Now.UtcDateTime.AddHours(-1),
            }));

        var cut = Opened(context, article);

        cut.WaitForAssertion(() => Assert.Contains(
            "The site refused the request. The earlier full article is still shown. You can try Extract with AI.",
            cut.Find(".nw-extract-notice").TextContent, StringComparison.Ordinal));
        Assert.Contains("Try again", cut.Find(".nw-extract-notice").TextContent, StringComparison.Ordinal);
        Assert.Single(cut.FindAll("button"), b => Label(b) == NewsExtractionTexts.ExtractWithAi);
        Assert.Contains("Earlier copy.", Body(cut, article), StringComparison.Ordinal);
    }
}
