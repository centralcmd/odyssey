using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Moq;
using Odyssey.ApiClient;
using Odyssey.Client.Pages.Internet;
using Odyssey.Dtos.Internet;
using Xunit;
using static Odyssey.Client.Tests.NewsPageTestContext;

namespace Odyssey.Client.Tests;

/// <summary>
/// The AI consent dialog (issue #606 §3.7; AC 9, 10): Loading → Resolved | Degraded | Unavailable, the served disclosure
/// verbatim, the never-pre-ticked box with its composed error and focus move, the reload that unchecks it, and the
/// POST carrying the disclosure version that was displayed.
/// </summary>
public class NewsAiExtractionDialogTests
{
    internal static NewsAiExtractionOptions Options(Action<NewsAiExtractionOptions>? edit = null)
    {
        var options = new NewsAiExtractionOptions
        {
            Enabled = true,
            Processor = "Processor Co",
            ProcessorRegion = "EU (Frankfurt)",
            LawfulBasis = "Consent",
            PrivacyNoticeUrl = "https://processor.example/privacy",
            DisclosureText = "The page's text is sent to the processor <b>verbatim</b>.",
            DisclosureVersion = "v7",
            MaxPerDay = 1000,
            RemainingToday = 997,
            MaxInputChars = 200_000,
        };
        edit?.Invoke(options);
        return options;
    }

    private sealed class Probe
    {
        public List<NewsArticleExtractionSummary> Started { get; } = [];
        public List<bool> OpenChanges { get; } = [];
    }

    private static (IRenderedComponent<Bunit.Rendering.ContainerFragment> Cut, Probe Probe) Render(NewsPageTestContext context, Guid articleId)
    {
        var probe = new Probe();
        var cut = context.Ctx.Render(b =>
        {
            b.OpenComponent<MudBlazor.MudDialogProvider>(0);
            b.CloseComponent();
            b.OpenComponent<MudBlazor.MudPopoverProvider>(1);
            b.CloseComponent();
            b.OpenComponent<NewsAiExtractionDialog>(2);
            b.AddComponentParameter(3, nameof(NewsAiExtractionDialog.ArticleId), articleId);
            b.AddComponentParameter(4, nameof(NewsAiExtractionDialog.Open), true);
            b.AddComponentParameter(5, nameof(NewsAiExtractionDialog.ReturnFocusToId), "nwa-extract-ai-x");
            b.AddComponentParameter(6, nameof(NewsAiExtractionDialog.OnStarted),
                EventCallback.Factory.Create<NewsArticleExtractionSummary>(probe, s => probe.Started.Add(s)));
            b.AddComponentParameter(7, nameof(NewsAiExtractionDialog.OpenChanged),
                EventCallback.Factory.Create<bool>(probe, v => probe.OpenChanges.Add(v)));
            b.CloseComponent();
        });
        return (cut, probe);
    }

    private static AngleSharp.Dom.IElement Confirm(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) => cut.Find($"#{NewsAiExtractionDialog.ConfirmId}");

    private static AngleSharp.Dom.IElement Consent(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) => cut.Find($"input#{NewsAiExtractionDialog.ConsentId}");

    [Fact]
    public async Task Loading_says_so_then_renders_the_served_disclosure_verbatim_with_the_box_unticked()
    {
        var article = Guid.NewGuid();
        var options = new TaskCompletionSource<ApiResult<NewsAiExtractionOptions>>();
        await using var context = new NewsPageTestContext();
        context.News.Setup(n => n.GetAiExtractionOptionsAsync(It.IsAny<CancellationToken>())).Returns(options.Task);

        var (cut, _) = Render(context, article);

        cut.WaitForAssertion(() => Assert.Contains("Loading the AI details…", cut.Find(".nw-ai-loading [role=status]").TextContent, StringComparison.Ordinal));
        Assert.Empty(cut.FindAll($"#{NewsAiExtractionDialog.ConfirmId}"));
        Assert.Equal("Cancel", cut.Find("[data-dialog-cancel]").TextContent.Trim());

        await cut.InvokeAsync(() => options.SetResult(Ok(Options())));

        cut.WaitForAssertion(() => Assert.Equal("The page's text is sent to the processor <b>verbatim</b>.", cut.Find($"#{NewsAiExtractionDialog.DisclosureId}").TextContent));
        Assert.Empty(cut.FindAll($"#{NewsAiExtractionDialog.DisclosureId} b"));
        Assert.False(Consent(cut).HasAttribute("checked"));
        Assert.Equal("true", Consent(cut).GetAttribute("aria-required"));
        Assert.Null(Consent(cut).GetAttribute("aria-invalid"));
        Assert.Contains("I agree to send this page to Processor Co, named above.", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("EU (Frankfurt)", cut.Find(".fan-xfer").TextContent, StringComparison.Ordinal);
        Assert.Contains("Lawful basis recorded: Consent", cut.Find(".fan-consent-basis").TextContent, StringComparison.Ordinal);
        Assert.Contains("997 of 1,000 AI extractions left today.", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("The result is labelled AI-extracted. It may differ from the page.", cut.Markup, StringComparison.Ordinal);
        Assert.Contains(cut.FindAll("a"), a => a.GetAttribute("href") == "https://processor.example/privacy");
        Assert.Equal("Cancel", cut.Find("[data-dialog-cancel]").TextContent.Trim());
    }

    [Fact]
    public async Task Confirm_unticked_shows_the_error_and_moves_focus_to_the_box_then_sends_the_displayed_version()
    {
        var article = Guid.NewGuid();
        await using var context = new NewsPageTestContext();
        context.News.Setup(n => n.GetAiExtractionOptionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Ok(Options()));
        var summary = NewsExtractionPageTests.Summary(NewsExtractionMethod.Ai, NewsExtractionStatus.Queued);
        context.News.Setup(n => n.RequestAiExtractionAsync(article, "v7", It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<NewsArticleExtractionSummary>.Success(summary, HttpStatusCode.Accepted));
        var (cut, probe) = Render(context, article);
        cut.WaitForAssertion(() => Confirm(cut));

        Confirm(cut).Click();

        cut.WaitForAssertion(() => Assert.Equal("Tick the box to continue.", cut.Find($"#{NewsAiExtractionDialog.ConsentErrorId}").TextContent));
        Assert.Equal("alert", cut.Find($"#{NewsAiExtractionDialog.ConsentErrorId}").GetAttribute("role"));
        Assert.Equal("true", Consent(cut).GetAttribute("aria-invalid"));
        Assert.Equal(NewsAiExtractionDialog.ConsentErrorId, Consent(cut).GetAttribute("aria-describedby"));
        cut.WaitForAssertion(() => Assert.Contains(context.Ctx.JSInterop.Invocations,
            i => i.Identifier == "odsFocusFirstIn" && Equals(i.Arguments[0], NewsAiExtractionDialog.ConsentId)));
        context.News.Verify(n => n.RequestAiExtractionAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        Consent(cut).Change(true);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll($"#{NewsAiExtractionDialog.ConsentErrorId}")));
        Confirm(cut).Click();

        cut.WaitForAssertion(() => Assert.Equal([summary], probe.Started));
        context.News.Verify(n => n.RequestAiExtractionAsync(article, "v7", It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal([false], probe.OpenChanges);
    }

    [Fact]
    public async Task A_changed_disclosure_reloads_the_details_unchecks_the_box_and_says_why()
    {
        var article = Guid.NewGuid();
        await using var context = new NewsPageTestContext();
        context.News.SetupSequence(n => n.GetAiExtractionOptionsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Options()))
            .ReturnsAsync(Ok(Options(o => { o.DisclosureVersion = "v8"; o.DisclosureText = "New words."; })));
        context.News.Setup(n => n.RequestAiExtractionAsync(article, "v7", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<NewsArticleExtractionSummary>(HttpStatusCode.Conflict, NewsErrorCodes.AiExtractionDisclosureChanged));
        var summary = NewsExtractionPageTests.Summary(NewsExtractionMethod.Ai, NewsExtractionStatus.Queued);
        context.News.Setup(n => n.RequestAiExtractionAsync(article, "v8", It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<NewsArticleExtractionSummary>.Success(summary, HttpStatusCode.Accepted));
        var (cut, probe) = Render(context, article);
        cut.WaitForAssertion(() => Consent(cut).Change(true));

        Confirm(cut).Click();

        cut.WaitForAssertion(() => Assert.Equal("New words.", cut.Find($"#{NewsAiExtractionDialog.DisclosureId}").TextContent));
        Assert.Contains(NewsExtractionTexts.AiDetailsChanged, cut.Markup, StringComparison.Ordinal);
        Assert.False(Consent(cut).HasAttribute("checked"));
        Assert.Empty(probe.Started);

        Consent(cut).Change(true);
        Confirm(cut).Click();
        cut.WaitForAssertion(() => Assert.Equal([summary], probe.Started));
        context.News.Verify(n => n.RequestAiExtractionAsync(article, "v8", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_failed_options_read_is_degraded_with_retry_and_no_confirm()
    {
        await using var context = new NewsPageTestContext();
        context.News.SetupSequence(n => n.GetAiExtractionOptionsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<NewsAiExtractionOptions>(HttpStatusCode.InternalServerError))
            .ReturnsAsync(Ok(Options()));
        var (cut, _) = Render(context, Guid.NewGuid());

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t load the AI details.", cut.Find(".mud-alert[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.Empty(cut.FindAll($"#{NewsAiExtractionDialog.ConfirmId}"));
        Assert.Equal("Close", cut.Find("[data-dialog-cancel]").TextContent.Trim());

        cut.Find($"#{NewsAiExtractionDialog.RetryId}").Click();

        cut.WaitForAssertion(() => Confirm(cut));
        Assert.False(Consent(cut).HasAttribute("checked"));
    }

    [Theory]
    [InlineData(false, 5, "AI extraction is turned off by an administrator.")]
    [InlineData(true, 0, "No AI extractions left today. Try again tomorrow.")]
    public async Task Unavailable_explains_why_and_offers_close_only(bool enabled, int remaining, string text)
    {
        await using var context = new NewsPageTestContext();
        context.News.Setup(n => n.GetAiExtractionOptionsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Options(o => { o.Enabled = enabled; o.RemainingToday = remaining; })));
        var (cut, _) = Render(context, Guid.NewGuid());

        cut.WaitForAssertion(() => Assert.Contains(text, cut.Markup, StringComparison.Ordinal));
        Assert.Empty(cut.FindAll($"#{NewsAiExtractionDialog.ConfirmId}"));
        Assert.Empty(cut.FindAll($"input#{NewsAiExtractionDialog.ConsentId}"));
        Assert.Equal("Close", cut.Find("[data-dialog-cancel]").TextContent.Trim());
    }

    [Fact]
    public async Task An_ai_off_answer_on_confirm_turns_the_dialog_unavailable()
    {
        var article = Guid.NewGuid();
        await using var context = new NewsPageTestContext();
        context.News.Setup(n => n.GetAiExtractionOptionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Ok(Options()));
        context.News.Setup(n => n.RequestAiExtractionAsync(article, "v7", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<NewsArticleExtractionSummary>(HttpStatusCode.ServiceUnavailable, NewsErrorCodes.AiExtractionDisabled));
        var (cut, probe) = Render(context, article);
        cut.WaitForAssertion(() => Consent(cut).Change(true));

        Confirm(cut).Click();

        cut.WaitForAssertion(() => Assert.Contains(NewsExtractionTexts.AiDisabled, cut.Markup, StringComparison.Ordinal));
        Assert.Empty(cut.FindAll($"#{NewsAiExtractionDialog.ConfirmId}"));
        Assert.Empty(probe.Started);
    }
}
