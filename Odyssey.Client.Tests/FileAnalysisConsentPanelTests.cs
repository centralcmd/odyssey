using System.Net;
using Bunit;
using Moq;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Models;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos.Application;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The analyze-file consent gate's disclosure (issue #421 Wave 1). The four processor facts used to be client constants
/// that drifted from the server until the gate named a model the server did not use; these render the panel with a
/// disclosure that names none of the shipped defaults and check every fact on screen comes from it.
/// </summary>
public class FileAnalysisConsentPanelTests
{
    private static readonly FileAnalysisDisclosureDto Served = new()
    {
        Processor = "Acme Cognition",
        ProcessorRegion = "European Union",
        LawfulBasis = "Contract · GDPR Art. 6(1)(b)",
        PrivacyNoticeUrl = "https://acme.example/privacy",
        Model = "acme-reader-2",
    };

    /// <summary>
    /// The panel stays presentational: it renders from its parameters alone, in a context that registers no Odyssey
    /// service. It was split out of the dialog in #373 for that reason, and injecting an API client here is how a
    /// fetch would creep back in.
    /// </summary>
    [Fact]
    public async Task The_panel_renders_from_its_parameters_alone()
    {
        await using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        var cut = ctx.Render<FileAnalysisConsentPanel>(p => p
            .Add(x => x.Disclosure, Served)
            .Add(x => x.DisclosureResolved, true));

        Assert.Contains("Acme Cognition", cut.Find(".fan-xfer").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_processor_fact_on_screen_comes_from_the_disclosure()
    {
        await using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        var cut = ctx.Render<FileAnalysisConsentPanel>(p => p
            .Add(x => x.Disclosure, Served)
            .Add(x => x.DisclosureResolved, true));

        Assert.Equal("acme-reader-2 · European Union", cut.Find(".fan-xfer-s.mono").TextContent.Trim());
        Assert.Equal("Contract · GDPR Art. 6(1)(b)", cut.Find(".fan-consent-basis b").TextContent);
        Assert.Equal("https://acme.example/privacy", cut.Find(".fan-facts a").GetAttribute("href"));
        Assert.Equal(FileAnalysisConsent.Compose("Acme Cognition"), cut.Find(".fan-consent-text").TextContent);

        foreach (var shipped in new[] { "Anthropic", "United States", "Consent · GDPR Art. 6(1)(a)", "anthropic.com" })
        {
            Assert.DoesNotContain(shipped, cut.Markup, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The affirmed sentence is composed from the processor it is given, so the panel and the affirmation cannot
    /// name two different processors.
    /// </summary>
    [Fact]
    public void The_consent_sentence_names_the_processor_it_is_given()
    {
        var text = FileAnalysisConsent.Compose("Acme Cognition");

        Assert.Contains("to Acme Cognition for analysis", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Anthropic", text, StringComparison.Ordinal);
        Assert.Contains(FileAnalysisConsent.BackgroundSentence, text, StringComparison.Ordinal);
    }

    /// <summary>The last-resort copy for a failed fetch must be complete: a blank disclosure is worse than a stale one.</summary>
    [Fact]
    public void The_cache_fallback_carries_every_disclosure_value()
    {
        var fallback = FileAnalysisDisclosureCache.Fallback;

        Assert.False(string.IsNullOrWhiteSpace(fallback.Processor));
        Assert.False(string.IsNullOrWhiteSpace(fallback.ProcessorRegion));
        Assert.False(string.IsNullOrWhiteSpace(fallback.LawfulBasis));
        Assert.StartsWith("https://", fallback.PrivacyNoticeUrl, StringComparison.Ordinal);
    }

    /// <summary>
    /// The fallback supplies display text only. Carrying <c>Enabled = true</c> would turn a failed fetch into a green
    /// light for a transfer the server may have switched off (issue #439), so a refused read reads as off and
    /// unresolved.
    /// </summary>
    [Fact]
    public async Task A_failed_disclosure_read_is_never_treated_as_switched_on()
    {
        var api = new Mock<IFileAnalysisDisclosureApiClient>();
        api.Setup(a => a.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<FileAnalysisDisclosureDto>.Failure(HttpStatusCode.ServiceUnavailable, new ApiProblem()));
        var cache = new FileAnalysisDisclosureCache(api.Object);

        var disclosure = await cache.GetAsync();

        Assert.Same(FileAnalysisDisclosureCache.Fallback, disclosure);
        Assert.False(disclosure.Enabled);
        Assert.False(cache.IsResolved);
    }
}
