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
/// The create-account dialog's text inputs are <c>OdsField</c>s, which bind on input rather than on
/// change and take their error as a string (issue #546). The name is still required, the account
/// number keeps its 64-character cap, and what is typed reaches the create call.
/// </summary>
public sealed class CreateAccountDialogTests : IAsyncLifetime
{
    private const string NameError = "Give the account a name.";

    private readonly BunitContext ctx = new();
    private readonly Mock<IAccountsApiClient> accounts = new();

    static CreateAccountDialogTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    public CreateAccountDialogTests()
    {
        // Interactive, so the dialog takes the default currency and loads its pickers; without a
        // currency the save stops before the API.
        ctx.UseInteractivity();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        accounts.Setup(a => a.CreateAsync(It.IsAny<NewAccount>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult.Success(HttpStatusCode.Created));
        ctx.Services.AddSingleton(accounts.Object);

        var referenceData = new Mock<IReferenceDataCache>();
        referenceData.Setup(r => r.ContactsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        referenceData.Setup(r => r.ActiveCurrenciesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        referenceData.Setup(r => r.CurrencyOptionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        ctx.Services.AddSingleton(referenceData.Object);

        var preferences = new Mock<IUserPreferenceService>();
        preferences.SetupGet(p => p.DefaultCurrency).Returns("NOK");
        ctx.Services.AddSingleton(preferences.Object);

        ctx.Services.AddSingleton(Mock.Of<IContactQuickCreate>());
        ctx.Services.AddSingleton<AuthenticationStateProvider>(new SignedOut());
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ctx.DisposeAsync();

    [Fact]
    public void An_empty_name_is_refused_with_the_fields_error_and_calls_no_api()
    {
        var cut = Render();

        Submit(cut);

        cut.WaitForAssertion(() => Assert.Contains(NameError, cut.Markup, StringComparison.Ordinal));
        accounts.Verify(a => a.CreateAsync(It.IsAny<NewAccount>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void A_typed_name_clears_the_error()
    {
        var cut = Render();
        Submit(cut);
        cut.WaitForAssertion(() => Assert.Contains(NameError, cut.Markup, StringComparison.Ordinal));

        Input(cut, "Account name").Input("Everyday Checking");
        Submit(cut);

        cut.WaitForAssertion(() => Assert.DoesNotContain(NameError, cut.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void The_account_number_keeps_its_64_character_cap()
    {
        var cut = Render();

        Assert.Equal("64", Input(cut, "Account number").GetAttribute("maxlength"));
    }

    [Fact]
    public void The_entered_values_reach_the_create_call()
    {
        var cut = Render();

        Input(cut, "Account name").Input("  Everyday Checking  ");
        Input(cut, "Account number").Input("1234.56.78901");
        PickType(cut, "Checking");
        Submit(cut);

        cut.WaitForAssertion(() => accounts.Verify(a => a.CreateAsync(
            It.Is<NewAccount>(n => n.Name == "Everyday Checking"
                && n.AccountNumber == "1234.56.78901"
                && n.AccountType == AccountType.CheckingAccount
                && n.CurrencyCode == "NOK"),
            It.IsAny<CancellationToken>()), Times.Once));
    }

    private IRenderedComponent<Host> Render()
    {
        var cut = ctx.Render<Host>();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindComponents<OdsField>(), f => f.Instance.Label == "Account number"));
        return cut;
    }

    private static AngleSharp.Dom.IElement Input(IRenderedComponent<Host> cut, string label) =>
        cut.FindComponents<OdsField>().Single(f => f.Instance.Label == label).Find("input");

    private static void PickType(IRenderedComponent<Host> cut, string label)
    {
        cut.FindComponent<OdsAccountTypeSelect>().Find("button[aria-haspopup]").Click();
        cut.WaitForAssertion(() => cut.FindAll("[role=menuitemradio]")
            .Single(o => o.QuerySelector(".odc-typesel-lab")?.TextContent == label).Click());
    }

    private static void Submit(IRenderedComponent<Host> cut) =>
        cut.FindAll(".ods-modal button").Single(b => b.TextContent.Trim().EndsWith("Create account", StringComparison.Ordinal)).Click();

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
            builder.OpenComponent<CreateAccountDialog>(3);
            builder.AddComponentParameter(4, nameof(CreateAccountDialog.Open), true);
            builder.CloseComponent();
        }
    }
}
