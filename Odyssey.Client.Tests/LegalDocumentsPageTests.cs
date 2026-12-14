using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages;
using Odyssey.Client.Services;
using Odyssey.Dtos.Application;
using Xunit;
using Odyssey.Client.Pages.Admin;

namespace Odyssey.Client.Tests;

/// <summary>
/// The admin Terms of Service page, <c>/legal-documents</c> (issue #728 §4): the own-compliance blocker that comes
/// before anything else, the load failure and its retry, publishing the first version behind a confirm, and opening a
/// version from the history. The boundary is <see cref="ILegalApiClient"/>.
/// </summary>
public class LegalDocumentsPageTests
{
    static LegalDocumentsPageTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly LegalComplianceStatus Compliant = new() { LicenseCompliant = true, TosCompliant = true, CurrentTosVersionId = 2 };

    private static readonly DateTime Published = new(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly Mock<ILegalApiClient> legal = new(MockBehavior.Strict);
    private readonly Mock<ISnackbar> snackbar = new();

    private void Status(params LegalComplianceStatus[] answers)
    {
        var queue = new Queue<LegalComplianceStatus>(answers);
        legal.Setup(l => l.GetStatusAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ApiResult<LegalComplianceStatus>.Success(queue.Count > 1 ? queue.Dequeue() : queue.Peek(), HttpStatusCode.OK));
    }

    private void Current(TermsOfServiceDocument? current, params ExistingTermsOfServiceVersion[] versions)
    {
        legal.Setup(l => l.GetCurrentTermsOfServiceAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<TermsOfServiceDocument?>.Success(current, HttpStatusCode.OK));
        legal.Setup(l => l.GetVersionsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingTermsOfServiceVersion>>.Success([.. versions], HttpStatusCode.OK));
    }

    [Fact]
    public void An_admin_who_owes_an_acceptance_is_sent_to_accept_first_and_nothing_else_loads()
    {
        Status(new LegalComplianceStatus { LicenseCompliant = true, TosCompliant = false });
        var cut = Render();

        cut.WaitForAssertion(() => Assert.Contains("Accept the current terms before managing them", cut.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Contains("Publish new version", StringComparison.Ordinal));
        legal.Verify(l => l.GetVersionsAsync(It.IsAny<CancellationToken>()), Times.Never);

        cut.FindAll("button").Single(b => b.TextContent.Contains("Review terms", StringComparison.Ordinal)).Click();

        Assert.EndsWith("/accept-terms?returnUrl=%2Flegal-documents", cut.Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failed_load_offers_a_retry_that_loads_the_page()
    {
        var calls = 0;
        legal.Setup(l => l.GetStatusAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++calls == 1
                ? ApiResult<LegalComplianceStatus>.Failure(new HttpRequestException("down"))
                : ApiResult<LegalComplianceStatus>.Success(Compliant, HttpStatusCode.OK));
        Current(null);
        var cut = Render();

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t load legal documents", cut.Markup, StringComparison.Ordinal));
        cut.FindAll("button").Single(b => b.TextContent.Contains("Retry", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Contains("No version published yet.", cut.Markup, StringComparison.Ordinal));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void The_first_version_is_published_trimmed_after_a_confirm_and_the_page_reloads()
    {
        // Publishing makes the admin non-compliant too, so the reload lands on the blocker.
        Status(Compliant, new LegalComplianceStatus { LicenseCompliant = true, TosCompliant = false });
        Current(null);
        NewTermsOfServiceVersion? sent = null;
        legal.Setup(l => l.PublishVersionAsync(It.IsAny<NewTermsOfServiceVersion>(), It.IsAny<CancellationToken>()))
            .Callback<NewTermsOfServiceVersion, CancellationToken>((version, _) => sent = version)
            .ReturnsAsync(ApiResult<TermsOfServiceVersionDetail>.Success(
                new TermsOfServiceVersionDetail { Id = 1, Content = "Be kind.", PublishedAt = Published }, HttpStatusCode.Created));
        var cut = Render();

        cut.WaitForAssertion(() => Assert.Contains("No version published yet.", cut.Markup, StringComparison.Ordinal));
        Assert.Contains("No versions yet", cut.Markup, StringComparison.Ordinal);
        Assert.True(PublishButton(cut).HasAttribute("disabled"));

        cut.Find("textarea").Input("  Be kind.  ");
        Assert.False(PublishButton(cut).HasAttribute("disabled"));
        PublishButton(cut).Click();
        cut.WaitForAssertion(() => Assert.Contains("This becomes version 1", cut.Markup, StringComparison.Ordinal));
        legal.Verify(l => l.PublishVersionAsync(It.IsAny<NewTermsOfServiceVersion>(), It.IsAny<CancellationToken>()), Times.Never);
        cut.FindAll(".ods-modal button").Single(b => b.TextContent.Contains("Publish version", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Contains("Accept the current terms before managing them", cut.Markup, StringComparison.Ordinal));
        Assert.Equal("Be kind.", sent?.Content);
    }

    [Fact]
    public void A_failed_publish_toasts_keeps_the_draft_and_does_not_reload()
    {
        Status(Compliant);
        Current(null);
        legal.Setup(l => l.PublishVersionAsync(It.IsAny<NewTermsOfServiceVersion>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<TermsOfServiceVersionDetail>.Failure(
                HttpStatusCode.BadRequest, new ApiProblem { Detail = "content is too long" }));
        var cut = Render();

        cut.WaitForAssertion(() => Assert.Contains("No version published yet.", cut.Markup, StringComparison.Ordinal));
        cut.Find("textarea").Input("Be kind.");
        PublishButton(cut).Click();
        cut.WaitForAssertion(() => Assert.Contains("This becomes version 1", cut.Markup, StringComparison.Ordinal));
        cut.FindAll(".ods-modal button").Single(b => b.TextContent.Contains("Publish version", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => snackbar.Verify(s => s.Add(
            It.Is<string>(m => m.StartsWith("Couldn't publish the Terms of Service", StringComparison.Ordinal)),
            Severity.Error, It.IsAny<Action<SnackbarOptions>>(), It.IsAny<string>()), Times.Once));
        // Still the editor with the draft, one status read (no reload), and nothing claims a publish happened.
        Assert.Equal("Be kind.", cut.Find("textarea").GetAttribute("value") ?? cut.Find("textarea").TextContent);
        Assert.False(PublishButton(cut).HasAttribute("disabled"));
        Assert.DoesNotContain("Every user will be asked to re-accept", cut.Markup, StringComparison.Ordinal);
        legal.Verify(l => l.GetStatusAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void The_history_marks_the_newest_as_current_and_a_row_opens_its_full_text()
    {
        Status(Compliant);
        Current(new TermsOfServiceDocument { Id = 2, Content = "Version two.", PublishedAt = Published },
            new ExistingTermsOfServiceVersion { Id = 2, PublishedAt = Published, PublishedByDisplayName = "Ada Admin" },
            new ExistingTermsOfServiceVersion { Id = 1, PublishedAt = Published.AddDays(-30), PublishedByDisplayName = null });
        legal.Setup(l => l.GetVersionAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<TermsOfServiceVersionDetail>.Success(
                new TermsOfServiceVersionDetail { Id = 1, Content = "Version one.", PublishedAt = Published.AddDays(-30) }, HttpStatusCode.OK));
        var cut = Render();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("table.lg-vtbl tbody tr").Count));
        var rows = cut.FindAll("table.lg-vtbl tbody tr");
        Assert.Equal("Current", rows[0].QuerySelector(".lg-ver-cur")?.TextContent);
        Assert.Null(rows[1].QuerySelector(".lg-ver-cur"));
        Assert.Equal("Ada Admin", rows[0].QuerySelector(".lg-ver-by")!.TextContent);
        Assert.Equal("deleted user", rows[1].QuerySelector(".lg-ver-by")!.TextContent);
        Assert.Contains("Editing on top of version 2", cut.Markup, StringComparison.Ordinal);
        Assert.Equal("Version two.", cut.Find("textarea").GetAttribute("value"));
        // An unchanged draft is not publishable.
        Assert.True(PublishButton(cut).HasAttribute("disabled"));

        cut.FindAll("table.lg-vtbl tbody tr")[1].Click();

        cut.WaitForAssertion(() => Assert.Equal("Version one.", cut.Find(".lg-ver-view").TextContent));
        Assert.Contains("Terms of Service — version 1", cut.Markup, StringComparison.Ordinal);
        legal.Verify(l => l.GetVersionAsync(1, It.IsAny<CancellationToken>()), Times.Once);
    }

    private IRenderedComponent<Host> Render()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton(legal.Object);
        ctx.Services.AddSingleton(snackbar.Object);
        ctx.Services.AddSingleton(Mock.Of<IClipboardService>());
        ctx.UseInteractivity();
        return ctx.Render<Host>();
    }

    private static AngleSharp.Dom.IElement PublishButton(IRenderedComponent<Host> cut) =>
        cut.FindAll("button").Single(b => b.TextContent.Contains("Publish new version", StringComparison.Ordinal));

    /// <summary>The page beside MudBlazor's providers, which its modals portal into.</summary>
    public sealed class Host : ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<LegalDocumentsPage>(2);
            builder.CloseComponent();
        }
    }
}
