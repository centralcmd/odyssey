using System.Net;
using System.Reflection;
using System.Security.Claims;
using Bunit;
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
/// <c>FinanceDashboard</c> rendered for a test. The page loads nothing outside a browser
/// (<c>OperatingSystem.IsBrowser()</c>), so the state its browser-only initialiser would have set — the accounts
/// permission, the currency options, the header's totals — is set by name, the way
/// <see cref="UnifiedLocationsWritePathRenderTests"/> does, and a load the initialiser starts is called by name. A
/// renamed member fails loudly with the name to update.
/// </summary>
internal static class FinanceDashboardHarness
{
    public static AccountTotals Totals(string code) =>
        new() { MainCurrencyCode = code, NetWorth = 0m, TotalAssets = 0m, TotalLiabilities = 0m };

    public static ApiResult<AccountTotals> Ok(AccountTotals totals) => ApiResult<AccountTotals>.Success(totals, HttpStatusCode.OK);

    private static FieldInfo Field(object component, string name) =>
        component.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"{component.GetType().Name}.{name} was renamed; update this test.");

    public static void Set(object component, string name, object? value) => Field(component, name).SetValue(component, value);

    public static Task Call(object component, string name, params object?[] args) =>
        (Task)(component.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"{component.GetType().Name}.{name} was renamed; update this test."))
        .Invoke(component, args)!;

    /// <summary>
    /// The dashboard with the accounts permission, NOK as the main currency, three active currencies and the
    /// header's totals landed: what its browser-only initialiser would have left behind.
    /// </summary>
    public sealed class Harness : IAsyncDisposable
    {
        private readonly BunitContext ctx = new();

        public Harness()
        {
            ctx.JSInterop.Mode = JSRuntimeMode.Loose;
            ctx.Services.AddMudServices();
            Accounts.Setup(a => a.GetNetWorthHistoryAsync(It.IsAny<string>(), It.IsAny<NetWorthInterval?>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ApiResult<NetWorthHistory>.Failure(HttpStatusCode.InternalServerError, new ApiProblem()));
            ctx.Services.AddSingleton(Accounts.Object);
            ctx.Services.AddSingleton(new Mock<IUserPreferenceService>().Object);
            var referenceData = new Mock<IReferenceDataCache>();
            referenceData.Setup(r => r.CurrencyOptionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(CurrencyOptions);
            ctx.Services.AddSingleton(referenceData.Object);
            var pageState = new Mock<IPageStateService>();
            pageState.Setup(p => p.QueueSave(It.IsAny<string>(), It.IsAny<HomePageState>()))
                .Callback<string, HomePageState>((key, state) =>
                {
                    Assert.Equal("finance-dashboard-page", key);
                    Saved.Add(state);
                });
            ctx.Services.AddSingleton(pageState.Object);
            ctx.Services.AddSingleton<AuthenticationStateProvider>(new SignedIn());
            ctx.Render<MudPopoverProvider>();
            ctx.Render<MudSnackbarProvider>();
        }

        private static readonly IReadOnlyList<OdsOption> CurrencyOptions = [new("NOK", "NOK"), new("EUR", "EUR"), new("SEK", "SEK")];

        public Mock<IAccountsApiClient> Accounts { get; } = new();

        public List<HomePageState> Saved { get; } = [];

        public ISnackbar Snackbar => ctx.Services.GetRequiredService<ISnackbar>();

        public void Answer(string code, bool success) =>
            Accounts.Setup(a => a.GetTotalsAsync(code, It.IsAny<CancellationToken>()))
                .ReturnsAsync(success ? Ok(Totals(code)) : ApiResult<AccountTotals>.Failure(HttpStatusCode.InternalServerError, new ApiProblem()));

        public IRenderedComponent<FinanceDashboard> Render()
        {
            var page = ctx.Render<FinanceDashboard>();
            Set(page.Instance, "_canReadAccounts", true);
            Set(page.Instance, "_isLoadingAccounts", false);
            Set(page.Instance, "_isLoadingHistory", false);
            Set(page.Instance, "_currencyOptions", CurrencyOptions);
            Set(page.Instance, "_totals", Totals("NOK"));
            page.Render();
            return page;
        }

        public IRenderedComponent<CurrencySettingsDialog> Dialog(IRenderedComponent<FinanceDashboard> page, string title) =>
            page.FindComponents<CurrencySettingsDialog>().Single(d => d.Instance.Title == title);

        /// <summary>Opens the well's dialog through its settings button and applies <paramref name="code"/>.</summary>
        public async Task ApplyAsync(IRenderedComponent<FinanceDashboard> page, string title, string code)
        {
            page.Find($"button[aria-label='{title}']").Click();
            var dialog = Dialog(page, title);
            Assert.True(dialog.Instance.Open);
            await page.InvokeAsync(() => dialog.Instance.OnApply.InvokeAsync(code));
        }

        public ValueTask DisposeAsync() => ctx.DisposeAsync();
    }

    private sealed class SignedIn : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity("Test"))));
    }
}
