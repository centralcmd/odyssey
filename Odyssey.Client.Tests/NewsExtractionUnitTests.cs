using System.Net;
using System.Text.RegularExpressions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Internet;
using Odyssey.Client.Pages.JobRuns;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Internet;
using Odyssey.Testing;
using Xunit;
using static Odyssey.Client.Tests.NewsExtractionPageTests;
using static Odyssey.Client.Tests.NewsPageTestContext;

namespace Odyssey.Client.Tests;

/// <summary>
/// The extraction bar's derivation and rendering per state (issue #606 §3.3–§3.4; AC 7, 8, 18), the feed dialog's two
/// fields (§3.6; AC 12), the feed card tile, the job's presentation and the source-lints (AC 10, 11).
/// </summary>
[Trait("Category", "SourceLint")]
public class NewsExtractionUnitTests
{
    private static readonly DateTime Clock = Now.UtcDateTime;

    private static NewsExtractionBarModel Model(NewsArticleExtractionBlock block, bool canExtract = true, bool canExtractAi = true,
        bool aiAvailable = true, Action<NewsArticleExtraction>? edit = null)
    {
        var ex = new NewsArticleExtraction(Guid.NewGuid(), block);
        edit?.Invoke(ex);
        return NewsExtractionModel.Build(ex, canExtract, canExtractAi, aiAvailable, Clock);
    }

    // ── Buttons (§3.3) ─────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, true, NewsExtractionMode.Manual, true, true)]
    [InlineData(false, true, NewsExtractionMode.Manual, false, true)]
    [InlineData(true, false, NewsExtractionMode.Manual, false, false)]
    [InlineData(true, true, NewsExtractionMode.Off, false, false)]
    [InlineData(true, true, NewsExtractionMode.Auto, true, true)]
    public void Buttons_follow_the_claims_the_link_and_the_mode(bool canExtract, bool hasLink, NewsExtractionMode mode, bool std, bool ai)
    {
        var model = Model(Block(mode, hasLink), canExtract: canExtract);
        Assert.Equal(std, model.Standard is not null);
        Assert.Equal(ai, model.Ai is not null);
        Assert.Null(Model(Block(mode, hasLink), canExtractAi: false).Ai);
    }

    [Fact]
    public void Labels_change_while_a_method_runs_and_the_other_stays_available()
    {
        Assert.Equal(NewsExtractionTexts.ExtractFullText, Model(Block()).Standard!.Label);
        Assert.Equal(NewsExtractionTexts.ExtractAgain,
            Model(Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.NoContent))).Standard!.Label);

        var running = Model(Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Running)));
        Assert.Equal(new NewsExtractionButton(NewsExtractionTexts.Extracting, true), running.Standard);
        Assert.Equal(new NewsExtractionButton(NewsExtractionTexts.ExtractWithAi, false), running.Ai);
        Assert.Equal(NewsExtractionTexts.RunningStandard, running.Lines.Single().Text);

        var starting = Model(Block(), edit: ex => ex.Standard.Starting = true);
        Assert.True(starting.Standard!.Running);
        Assert.Equal(NewsExtractionTexts.Starting, starting.Lines.Single().Text);

        var ai = Model(Block(ai: Summary(NewsExtractionMethod.Ai, NewsExtractionStatus.Queued)));
        Assert.Equal(new NewsExtractionButton(NewsExtractionTexts.ExtractingWithAi, true), ai.Ai);
        Assert.False(ai.Standard!.Running);
    }

    [Fact]
    public void Ai_off_at_page_load_hides_only_the_ai_button()
    {
        var model = Model(Block(), aiAvailable: false);
        Assert.Null(model.Ai);
        Assert.NotNull(model.Standard);
    }

    [Fact]
    public void Nothing_renders_with_one_version_no_claim_nothing_running_and_no_notice()
    {
        Assert.True(Model(Block(), canExtract: false, canExtractAi: false).IsEmpty);
        Assert.False(Model(Block()).IsEmpty);
    }

    // ── Versions and lines (§3.2, §3.3, FE#17) ────────────────────────────────────────────────────

    [Fact]
    public void Versions_list_only_existing_copies_in_order_and_an_ai_copy_is_never_the_default()
    {
        var both = Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Succeeded, hasCopy: true),
            ai: Summary(NewsExtractionMethod.Ai, NewsExtractionStatus.Succeeded, hasCopy: true));
        Assert.Equal([NewsExtractionView.Feed, NewsExtractionView.Full, NewsExtractionView.Ai], Model(both).Versions.Select(v => v.View));
        Assert.Equal(NewsExtractionView.Full, new NewsArticleExtraction(Guid.NewGuid(), both).View);

        var aiOnly = Block(ai: Summary(NewsExtractionMethod.Ai, NewsExtractionStatus.Succeeded, hasCopy: true));
        Assert.Equal(NewsExtractionView.Feed, new NewsArticleExtraction(Guid.NewGuid(), aiOnly).View);
        Assert.Equal([NewsExtractionView.Feed, NewsExtractionView.Ai], Model(aiOnly).Versions.Select(v => v.View));
    }

    [Fact]
    public void The_shown_versions_line_comes_first_then_the_other_methods_run_at_most_two()
    {
        var block = Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Running, hasCopy: true),
            ai: Summary(NewsExtractionMethod.Ai, NewsExtractionStatus.Running, hasCopy: true));
        var onAi = Model(block, edit: ex => ex.View = NewsExtractionView.Ai);
        Assert.Equal([NewsExtractionLineKind.AiView, NewsExtractionLineKind.Running], onAi.Lines.Select(l => l.Kind));
        Assert.Equal(NewsExtractionMethod.Ai, onAi.Lines[1].Method);

        var onFull = Model(block);
        Assert.Equal([NewsExtractionLineKind.FullView, NewsExtractionLineKind.Running], onFull.Lines.Select(l => l.Kind));
        Assert.Equal(NewsExtractionMethod.Standard, onFull.Lines[1].Method);
    }

    [Fact]
    public void An_off_feed_with_copies_says_extraction_is_off()
    {
        var model = Model(Block(NewsExtractionMode.Off, standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Succeeded, hasCopy: true)),
            edit: ex => ex.View = NewsExtractionView.Feed);
        Assert.Equal(NewsExtractionTexts.Off, model.Lines.Single().Text);
        Assert.Null(model.Standard);
    }

    [Fact]
    public void A_vanished_copy_falls_back_to_the_feed_text_first()
    {
        var ex = new NewsArticleExtraction(Guid.NewGuid(), Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Succeeded, hasCopy: true)));
        ex.Block.Standard!.HasCopy = false;
        Assert.True(ex.FallBackIfGone());
        Assert.Equal(NewsExtractionView.Feed, ex.View);
    }

    // ── Notices (§3.4, FE#13) ──────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(NewsExtractionStatus.ShorterThanFeed, "The full page had no more text than the feed, so the feed text is shown.")]
    [InlineData(NewsExtractionStatus.NoContent, "No article text was found on the page.")]
    public void A_poor_result_is_an_info_notice_that_suggests_ai_in_words(NewsExtractionStatus status, string text)
    {
        var notice = Model(Block(standard: Summary(NewsExtractionMethod.Standard, status))).Notices.Single();
        Assert.Equal(Severity.Info, notice.Severity);
        Assert.Equal($"{text} You can try Extract with AI.", notice.Spoken);
        Assert.Equal(NewsNoticeAction.None, notice.Action);

        Assert.Equal(text, Model(Block(standard: Summary(NewsExtractionMethod.Standard, status)), canExtractAi: false).Notices.Single().Spoken);
    }

    [Fact]
    public void A_failure_is_a_warning_with_try_again_and_keeps_the_earlier_copy_in_words()
    {
        var notice = Model(Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Failed, hasCopy: true,
            failure: NewsExtractionFailureCodes.TooLarge))).Notices.Single();
        Assert.Equal(Severity.Warning, notice.Severity);
        Assert.Equal("The page is too large to extract. The earlier full article is still shown. You can try Extract with AI.", notice.Spoken);
        Assert.Equal(NewsNoticeAction.TryAgain, notice.Action);

        var ai = Model(Block(ai: Summary(NewsExtractionMethod.Ai, NewsExtractionStatus.Failed, hasCopy: true,
            failure: NewsExtractionFailureCodes.AiProviderError))).Notices.Single();
        Assert.Equal("The AI service didn’t respond. The earlier AI version is still available.", ai.Spoken);
        Assert.Equal(NewsNoticeAction.None, ai.Action);
    }

    [Fact]
    public void A_result_older_than_a_day_shows_no_notice_unless_it_arrived_while_open()
    {
        var old = Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.NoContent, completed: Clock.AddHours(-25)));
        Assert.Empty(Model(old).Notices);
        Assert.NotNull(Model(old).Standard);
        Assert.Single(Model(old, edit: ex => ex.Standard.Fresh = true).Notices);
    }

    [Theory]
    [InlineData(NewsExtractionFailureCodes.Network, "Couldn’t reach the article’s site.")]
    [InlineData(NewsExtractionFailureCodes.UnsupportedEncoding, "The site sent the page in a format Odyssey can’t read.")]
    [InlineData(NewsExtractionFailureCodes.BlockedAddress, "The link points to an address Odyssey won’t fetch.")]
    [InlineData(NewsExtractionFailureCodes.AiRefused, "No article was found on the page.")]
    [InlineData("something-newer", "The extraction didn’t work.")]
    [InlineData(null, "The extraction didn’t work.")]
    public void Every_failure_code_has_its_sentence_and_an_unknown_one_the_generic(string? code, string text) =>
        Assert.Equal(text, NewsExtractionTexts.Failure(code));

    [Fact]
    public void Every_curated_failure_code_is_worded()
    {
        var codes = typeof(NewsExtractionFailureCodes).GetFields()
            .Where(f => f.IsLiteral && f.Name != nameof(NewsExtractionFailureCodes.Off))
            .Select(f => (string)f.GetRawConstantValue()!);
        Assert.All(codes, c => Assert.NotEqual(NewsExtractionTexts.Generic, NewsExtractionTexts.Failure(c)));
    }

    [Fact]
    public void The_rate_limit_sentence_rounds_retry_after_up_to_minutes()
    {
        Assert.Equal("Too many extraction requests. Try again in 12 min.", NewsExtractionTexts.RateLimited(TimeSpan.FromSeconds(700)));
        Assert.Equal("Too many extraction requests. Try again in 1 min.", NewsExtractionTexts.RateLimited(TimeSpan.FromSeconds(5)));
        Assert.Equal(NewsExtractionTexts.RateLimitedSoon, NewsExtractionTexts.RateLimited(null));
    }

    // ── The bar rendered (§3.3, §6) ────────────────────────────────────────────────────────────────

    private static IRenderedComponent<NewsArticleExtractionBar> RenderBar(NewsPageTestContext context, NewsArticleExtraction ex,
        bool canExtract = true, bool canExtractAi = true) =>
        context.Ctx.Render<NewsArticleExtractionBar>(p => p
            .Add(b => b.ArticleId, ex.ArticleId)
            .Add(b => b.Extraction, ex)
            .Add(b => b.Model, NewsExtractionModel.Build(ex, canExtract, canExtractAi, true, Clock))
            .Add(b => b.Link, "https://www.example.org/story")
            .Add(b => b.LabelledById, "title"));

    [Fact]
    public async Task The_bar_is_a_named_group_whose_buttons_are_named_by_their_labels()
    {
        await using var context = new NewsPageTestContext();
        var ex = new NewsArticleExtraction(Guid.NewGuid(), Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Running)));

        var cut = RenderBar(context, ex);

        Assert.Equal("group", cut.Find(".nw-extract").GetAttribute("role"));
        Assert.Equal("title", cut.Find(".nw-extract").GetAttribute("aria-labelledby"));
        Assert.Empty(cut.FindAll("[role=radiogroup]"));
        var buttons = cut.FindAll(".nw-extract-actions button");
        Assert.Equal([NewsExtractionTexts.Extracting, NewsExtractionTexts.ExtractWithAi], buttons.Select(Label));
        Assert.Equal("true", buttons[0].GetAttribute("aria-disabled"));
        Assert.All(buttons, b => Assert.Null(b.GetAttribute("aria-label")));
        Assert.NotNull(cut.Find($"#{NewsArticleExtractionBar.AiHostId(ex.ArticleId)} button"));
        Assert.Empty(cut.FindAll("[aria-live], [role=status], [role=alert]"));
    }

    [Fact]
    public async Task A_full_view_names_the_site_from_the_link_and_flags_a_stale_copy()
    {
        await using var context = new NewsPageTestContext();
        var ex = new NewsArticleExtraction(Guid.NewGuid(), Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Succeeded, hasCopy: true, stale: true)));

        var cut = RenderBar(context, ex, canExtract: false, canExtractAi: false);

        Assert.Single(cut.FindAll("[role=radiogroup]"));
        Assert.Empty(cut.FindAll(".nw-extract-actions"));
        Assert.Contains("Full article from www.example.org, extracted 4 min ago", cut.Find(".nw-extract-line").TextContent, StringComparison.Ordinal);
        Assert.Contains("The feed has changed since. Use Extract again to refresh.", cut.Find(".nw-extract-line").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_notice_is_silent_compact_and_never_repeats_a_bar_button()
    {
        await using var context = new NewsPageTestContext();
        var ex = new NewsArticleExtraction(Guid.NewGuid(), Block(standard: Summary(NewsExtractionMethod.Standard, NewsExtractionStatus.Failed,
            failure: NewsExtractionFailureCodes.Gone)));

        var cut = RenderBar(context, ex);

        var notice = cut.Find(".nw-extract-notice .mud-alert");
        Assert.Null(notice.GetAttribute("role"));
        Assert.Contains("The article is no longer on the site. You can try Extract with AI.", notice.TextContent, StringComparison.Ordinal);
        Assert.Equal(["Try again"], notice.QuerySelectorAll("button").Select(Label));
        Assert.Single(cut.FindAll("button"), b => Label(b) == NewsExtractionTexts.ExtractWithAi);
    }

    // ── The feed dialog (§3.6; AC 12) ──────────────────────────────────────────────────────────────

    private static IRenderedComponent<Bunit.Rendering.ContainerFragment> RenderFeedDialog(NewsPageTestContext context, ExistingNewsFeed? feed = null) =>
        context.Ctx.Render(b =>
        {
            b.OpenComponent<MudDialogProvider>(0);
            b.CloseComponent();
            b.OpenComponent<MudPopoverProvider>(1);
            b.CloseComponent();
            b.OpenComponent<NewsFeedDialog>(2);
            b.AddComponentParameter(3, nameof(NewsFeedDialog.Open), true);
            b.AddComponentParameter(4, nameof(NewsFeedDialog.Feed), feed);
            b.CloseComponent();
        });

    private static Task<bool> Submit(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) =>
        cut.InvokeAsync(() => cut.FindComponent<OdsFormDialog>().Instance.OnSubmit!());

    private static void ChooseMode(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, NewsExtractionMode mode) =>
        cut.Find($"#{NewsFeedDialog.ExtractionModeId} input[value='{mode}']").Change(mode.ToString());

    private static AngleSharp.Dom.IElement Threshold(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) =>
        cut.Find($"input#{NewsFeedDialog.ThresholdId}, #{NewsFeedDialog.ThresholdId} input");

    [Fact]
    public async Task A_new_feed_defaults_to_on_request_and_shows_the_threshold_only_for_automatic()
    {
        await using var context = new NewsPageTestContext();
        NewNewsFeed? sent = null;
        context.News.Setup(n => n.CreateFeedAsync(It.IsAny<NewNewsFeed>(), It.IsAny<CancellationToken>()))
            .Callback((NewNewsFeed f, CancellationToken _) => sent = f)
            .ReturnsAsync(Ok(NewsFeedsPageTests.Feed("Example")));
        var cut = RenderFeedDialog(context);

        Assert.True(cut.Find($"#{NewsFeedDialog.ExtractionModeId} input[value='Manual']").HasAttribute("checked"));
        Assert.Contains("Show an Extract full text button on each article.", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Fetch the full article when the feed text is short. Some feeds are short on purpose.", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll($"#{NewsFeedDialog.ThresholdId}"));

        ChooseMode(cut, NewsExtractionMode.Auto);

        cut.WaitForAssertion(() => Assert.Equal(NewsLimits.DefaultExtractionThresholdChars.ToString(System.Globalization.CultureInfo.InvariantCulture), Threshold(cut).GetAttribute("value")));
        Assert.Contains(NewsFeedForm.ThresholdHelp, cut.Markup, StringComparison.Ordinal);
        Assert.Contains($"{NewsLimits.MaxExtractionThresholdChars:N0}", NewsFeedForm.ThresholdHelp, StringComparison.Ordinal);
        Threshold(cut).Input("800");
        cut.Find($"input#{NewsFeedDialog.UrlId}, #{NewsFeedDialog.UrlId} input").Input("https://example.com/feed.xml");

        Assert.True(await Submit(cut));

        Assert.Equal(NewsExtractionMode.Auto, sent!.ExtractionMode);
        Assert.Equal(800, sent.ExtractionThresholdChars);
    }

    [Theory]
    [InlineData(NewsLimits.MinExtractionThresholdChars - 1)]
    [InlineData(NewsLimits.MaxExtractionThresholdChars + 1)]
    public async Task An_out_of_range_threshold_blocks_only_while_automatic_is_selected(int chars)
    {
        await using var context = new NewsPageTestContext();
        NewNewsFeed? sent = null;
        context.News.Setup(n => n.CreateFeedAsync(It.IsAny<NewNewsFeed>(), It.IsAny<CancellationToken>()))
            .Callback((NewNewsFeed f, CancellationToken _) => sent = f)
            .ReturnsAsync(Ok(NewsFeedsPageTests.Feed("Example")));
        var cut = RenderFeedDialog(context);
        cut.Find($"input#{NewsFeedDialog.UrlId}, #{NewsFeedDialog.UrlId} input").Input("https://example.com/feed.xml");
        ChooseMode(cut, NewsExtractionMode.Auto);
        cut.WaitForAssertion(() => Threshold(cut).Input(chars.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        Assert.False(await Submit(cut));
        cut.WaitForAssertion(() => Assert.Contains(NewsFeedForm.ThresholdMessage, cut.Markup, StringComparison.Ordinal));
        Assert.Equal("true", Threshold(cut).GetAttribute("aria-invalid"));
        Assert.Contains(context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsFocusById" && Equals(i.Arguments[0], NewsFeedDialog.ThresholdId));

        // On request: the hidden kept value never blocks a save, and the default goes instead.
        ChooseMode(cut, NewsExtractionMode.Manual);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll($"#{NewsFeedDialog.ThresholdId}")));
        Assert.True(await Submit(cut));
        Assert.Equal(NewsExtractionMode.Manual, sent!.ExtractionMode);
        Assert.Equal(NewsLimits.DefaultExtractionThresholdChars, sent.ExtractionThresholdChars);
    }

    [Fact]
    public async Task Editing_keeps_the_stored_mode_and_threshold()
    {
        await using var context = new NewsPageTestContext();
        var feed = NewsFeedsPageTests.Feed("Example", f => { f.ExtractionMode = NewsExtractionMode.Off; f.ExtractionThresholdChars = 1200; });
        UpdateNewsFeed? sent = null;
        context.News.Setup(n => n.UpdateFeedAsync(feed.Id, It.IsAny<UpdateNewsFeed>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, UpdateNewsFeed u, CancellationToken _) => sent = u)
            .ReturnsAsync(Ok(feed));
        var cut = RenderFeedDialog(context, feed);

        Assert.True(cut.Find($"#{NewsFeedDialog.ExtractionModeId} input[value='Off']").HasAttribute("checked"));
        Assert.True(await Submit(cut));
        Assert.Equal((NewsExtractionMode.Off, 1200), (sent!.ExtractionMode!.Value, sent.ExtractionThresholdChars!.Value));

    }

    [Fact]
    public async Task A_podcast_shows_and_sends_neither_extraction_field()
    {
        await using var context = new NewsPageTestContext();
        UpdateNewsFeed? sent = null;
        var podcast = NewsFeedsPageTests.Feed("Show", f =>
        {
            f.Kind = NewsFeedKind.Podcast;
            f.Podcast = new NewsFeedPodcast { AutoDeleteAfterDays = PodcastLimits.DefaultAutoDeleteDays };
        });
        context.News.Setup(n => n.UpdateFeedAsync(podcast.Id, It.IsAny<UpdateNewsFeed>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, UpdateNewsFeed u, CancellationToken _) => sent = u)
            .ReturnsAsync(Ok(podcast));
        var pod = RenderFeedDialog(context, podcast);
        Assert.Empty(pod.FindAll($"#{NewsFeedDialog.ExtractionModeId}"));
        Assert.True(await Submit(pod));
        Assert.Null(sent!.ExtractionMode);
        Assert.Null(sent.ExtractionThresholdChars);
    }

    [Theory]
    [InlineData(NewsExtractionMode.Off, 500, "Off")]
    [InlineData(NewsExtractionMode.Manual, 500, "On request")]
    [InlineData(NewsExtractionMode.Auto, 1500, "Automatic, under 1,500 characters")]
    public void The_feed_cards_tile_states_the_mode_in_words(NewsExtractionMode mode, int threshold, string text) =>
        Assert.Equal(text, NewsFeedCard.ExtractionText(NewsFeedsPageTests.Feed("F", f => { f.ExtractionMode = mode; f.ExtractionThresholdChars = threshold; })));

    // ── The background job (§4) ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_extraction_queue_is_catalogued_without_a_run_item_and_its_detail_shows_three_counts()
    {
        var visual = BackgroundJobPresentation.JobOf(JobType.NewsArticleExtraction);
        Assert.Equal("Article extraction", visual.Name);
        Assert.Null(visual.RunLabel);
        Assert.Contains(JobType.NewsArticleExtraction, BackgroundJobPresentation.Jobs);
        Assert.Equal(typeof(JobRunDetailNewsArticleExtraction), JobRunDetailRegistry.BodyFor(new NewsArticleExtractionJobRunDetail()));

        await using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var run = new NewsArticleExtractionJobRunDetail
        {
            Id = Guid.NewGuid(),
            JobType = JobType.NewsArticleExtraction,
            Status = JobRunStatus.Succeeded,
            StartedAtUtc = Clock,
            ExtractionsSucceeded = 7,
            ExtractionsFailed = 2,
            ExtractionsWithoutCopy = null,
        };
        var cut = ctx.Render<JobRunDetailNewsArticleExtraction>(p => p.Add(x => x.Run, run).Add(x => x.CanReadDetail, true));

        Assert.Contains("Extracted", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("No copy kept", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("7", cut.Markup, StringComparison.Ordinal);
    }

    // ── Source-lints (AC 10, 11) ───────────────────────────────────────────────────────────────────

    private static IEnumerable<string> ExtractionFiles()
    {
        var internet = Path.Combine(ClientSource.Root, "Pages", "Internet");
        return Directory.EnumerateFiles(internet, "*Extraction*.*")
            .Concat(Directory.EnumerateFiles(internet, "NewsArticleCard.razor*"))
            .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .ToList();
    }

    [Fact]
    public void No_extraction_file_compiles_a_processor_name_a_disclosure_sentence_or_a_cap()
    {
        var files = ExtractionFiles().ToList();
        Assert.True(files.Count >= 6, string.Join(", ", files));
        var banned = new Regex(@"\bAnthropic\b|\bClaude\b|\bOpenAI\b|(?i:cookies|account details|MarkupString|linkify|autolink)");
        var offenders = files
            .Where(f => banned.IsMatch(SourceLint.StripComments(File.ReadAllText(f))))
            .Select(ClientSource.Relative)
            .ToList();
        Assert.True(offenders.Count == 0, "The served options name the processor; extracted text is encoded only: " + string.Join(", ", offenders));

        var caps = new[] { NewsLimits.MinExtractionThresholdChars, NewsLimits.MaxExtractionThresholdChars, NewsLimits.DefaultExtractionThresholdChars };
        var literal = files.Where(f =>
        {
            var source = SourceLint.StripComments(File.ReadAllText(f));
            return caps.Any(c => Regex.IsMatch(source, $@"(?<![\w.#-]){c}(?![\w.%-]|px)") || source.Contains(c.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
        }).Select(ClientSource.Relative).ToList();
        Assert.True(literal.Count == 0, "Name the NewsLimits constant: " + string.Join(", ", literal));
    }
}
