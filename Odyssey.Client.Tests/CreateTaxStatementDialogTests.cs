using System.Net;
using System.Security.Claims;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Client.Theme;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The create-tax-statement dialog's name and notes are <c>OdsField</c>s, which bind on input rather
/// than on change and take their error as a string (issue #546). The name (prefilled "Tax year …") is
/// still required, the notes stay multiline, and what is typed reaches the create call.
/// </summary>
public sealed class CreateTaxStatementDialogTests : IAsyncLifetime
{
    private const string NameError = "Give the statement a name.";

    private readonly BunitContext ctx = new();
    private readonly Mock<ITaxStatementsApiClient> taxStatements = new();

    static CreateTaxStatementDialogTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    public CreateTaxStatementDialogTests()
    {
        // Interactive, so the dialog takes the default currency as its base; without one the save
        // stops before the API.
        ctx.UseInteractivity();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        taxStatements.Setup(t => t.CreateAsync(It.IsAny<NewTaxStatement>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult.Success(HttpStatusCode.Created));
        ctx.Services.AddSingleton(taxStatements.Object);

        var referenceData = new Mock<IReferenceDataCache>();
        referenceData.Setup(r => r.ActiveCurrenciesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        referenceData.Setup(r => r.CurrencyOptionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        ctx.Services.AddSingleton(referenceData.Object);

        var preferences = new Mock<IUserPreferenceService>();
        preferences.SetupGet(p => p.DefaultCurrency).Returns("NOK");
        ctx.Services.AddSingleton(preferences.Object);

        ctx.Services.AddSingleton(Mock.Of<ITagQuickCreate<ExistingTransactionTag>>());
        ctx.Services.AddSingleton<AuthenticationStateProvider>(new SignedOut());
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ctx.DisposeAsync();

    [Fact]
    public void An_emptied_name_is_refused_with_the_fields_error_and_calls_no_api()
    {
        var cut = Render();

        Field(cut, "Statement name").Find("input").Input(string.Empty);
        Submit(cut);

        cut.WaitForAssertion(() => Assert.Contains(NameError, cut.Markup, StringComparison.Ordinal));
        taxStatements.Verify(t => t.CreateAsync(It.IsAny<NewTaxStatement>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void A_typed_name_clears_the_error()
    {
        // Not interactive: no base currency, so the second save stops at that check and the dialog
        // stays open, which is what lets the cleared error be observed rather than a closed dialog.
        ctx.UseInteractivity(false);
        var cut = Render();
        Field(cut, "Statement name").Find("input").Input(string.Empty);
        Submit(cut);
        cut.WaitForAssertion(() => Assert.Contains(NameError, cut.Markup, StringComparison.Ordinal));

        Field(cut, "Statement name").Find("input").Input("Tax year 2025 (amended)");
        Submit(cut);

        cut.WaitForAssertion(() => Assert.DoesNotContain(NameError, cut.Markup, StringComparison.Ordinal));
        Assert.NotEmpty(cut.FindAll(".ods-modal"));
        taxStatements.Verify(t => t.CreateAsync(It.IsAny<NewTaxStatement>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void The_notes_field_is_multiline()
    {
        var cut = Render();

        var notes = Field(cut, "Notes");
        Assert.True(notes.Instance.Multiline);
        Assert.Single(notes.FindAll("textarea"));
    }

    [Fact]
    public void The_entered_name_and_notes_reach_the_create_call()
    {
        var cut = Render();

        Field(cut, "Statement name").Find("input").Input("  Tax year 2025 (amended)  ");
        Field(cut, "Notes").Find("textarea").Input("  Line one\nLine two  ");
        Submit(cut);

        cut.WaitForAssertion(() => taxStatements.Verify(t => t.CreateAsync(
            It.Is<NewTaxStatement>(n => n.Name == "Tax year 2025 (amended)"
                && n.Notes == "Line one\nLine two"
                && n.BaseCurrencyCode == "NOK"),
            It.IsAny<CancellationToken>()), Times.Once));
    }

    private IRenderedComponent<Host> Render()
    {
        var cut = ctx.Render<Host>();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindComponents<OdsField>(), f => f.Instance.Label == "Notes"));
        return cut;
    }

    private static IRenderedComponent<OdsField> Field(IRenderedComponent<Host> cut, string label) =>
        cut.FindComponents<OdsField>().Single(f => f.Instance.Label == label);

    private static void Submit(IRenderedComponent<Host> cut) =>
        cut.FindAll(".ods-modal button").Single(b => b.TextContent.Trim().EndsWith("Create statement", StringComparison.Ordinal)).Click();

    private sealed class SignedOut : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));
    }

    /// <summary>The dialog beside MudBlazor's providers, which portal the modal it renders into.</summary>
    public sealed class Host : ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<MudSnackbarProvider>(2);
            builder.CloseComponent();
            builder.OpenComponent<CreateTaxStatementDialog>(3);
            builder.AddComponentParameter(4, nameof(CreateTaxStatementDialog.Open), true);
            builder.CloseComponent();
        }
    }
}
