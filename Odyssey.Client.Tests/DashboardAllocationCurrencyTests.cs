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
/// The allocation wells' currencies (Odyssey Design System · Dashboard · AllocationCard): each well — assets and
/// liabilities — has its own settings button, dialog and currency, kept in the <c>home-page</c> page state, so one
/// can read NOK while the other reads SEK. Any currency but the main one fetches the totals again in it, and only
/// that well follows it. The rules live in <see cref="DashboardFigures"/> and are tested directly; the page's wiring
/// is rendered.
/// </summary>
/// <remarks>
/// <c>FinanceDashboard</c> loads nothing outside a browser (<c>OperatingSystem.IsBrowser()</c>), so the state its
/// browser-only initialiser would have set — the accounts permission, the currency options, the header's totals — is
/// set by name, the way <see cref="UnifiedLocationsWritePathRenderTests"/> does; the first-load fan-out is called by
/// name for the same reason. Everything after that goes through the rendered page: its buttons, its dialogs, its
/// donuts, the API it calls and the page state it saves. A renamed member fails <see cref="Field"/> loudly.
/// </remarks>
public class DashboardAllocationCurrencyTests
{
    private static AccountTotals Totals(string code) =>
        new() { MainCurrencyCode = code, NetWorth = 0m, TotalAssets = 0m, TotalLiabilities = 0m };

    [Fact]
    public void The_donuts_draw_the_picked_totals_when_they_landed_else_the_headers()
    {
        var header = Totals("NOK");
        var picked = Totals("EUR");

        Assert.Same(picked, DashboardFigures.ShownAllocation(picked, header));
        Assert.Same(header, DashboardFigures.ShownAllocation(null, header));
        Assert.Null(DashboardFigures.ShownAllocation(null, null));
    }

    [Fact]
    public void The_donuts_are_formatted_in_the_drawn_responses_currency_never_the_pick()
    {
        // A failed EUR fetch draws the header's NOK totals: the figures must read NOK.
        Assert.Equal("NOK", DashboardFigures.AllocationCurrency(DashboardFigures.ShownAllocation(null, Totals("NOK")), "NOK"));
        Assert.Equal("EUR", DashboardFigures.AllocationCurrency(Totals("EUR"), "NOK"));
        Assert.Equal("NOK", DashboardFigures.AllocationCurrency(null, "NOK"));
    }

    [Fact]
    public void A_failed_fetch_names_the_well_the_pick_and_the_currency_drawn()
    {
        Assert.Equal("Couldn’t load the asset allocation in EUR. Showing it in NOK.",
            DashboardFigures.AllocationFallbackMessage("asset", "EUR", "NOK"));
        Assert.Equal("Couldn’t load the liability allocation in SEK. Showing it in NOK.",
            DashboardFigures.AllocationFallbackMessage("liability", "SEK", "NOK"));
    }

    [Fact]
    public void Each_well_keeps_its_own_currency_and_an_older_shared_pick_seeds_both()
    {
        Assert.Equal(("NOK", "SEK"), DashboardFigures.KeptAllocationCurrencies(new HomePageState
        {
            AssetAllocationCurrencyCode = "NOK",
            LiabilityAllocationCurrencyCode = "SEK",
        }));

        // Saved before the split: the one shared pick carries over to both wells.
        Assert.Equal(("EUR", "EUR"), DashboardFigures.KeptAllocationCurrencies(new HomePageState { AllocationCurrencyCode = "EUR" }));

        // A well's own pick wins over the old shared one.
        Assert.Equal(("USD", "EUR"), DashboardFigures.KeptAllocationCurrencies(new HomePageState
        {
            AllocationCurrencyCode = "EUR",
            AssetAllocationCurrencyCode = "USD",
        }));

        Assert.Equal((null, null), DashboardFigures.KeptAllocationCurrencies(new HomePageState()));
    }

    [Fact]
    public void A_failed_pick_is_announced_only_once_the_headers_totals_have_landed()
    {
        Assert.Null(DashboardFigures.AllocationFallbackToAnnounce("EUR", null));
        Assert.Equal("EUR", DashboardFigures.AllocationFallbackToAnnounce("EUR", Totals("NOK")));
        Assert.Null(DashboardFigures.AllocationFallbackToAnnounce(null, Totals("NOK")));
    }

    [Fact]
    public async Task A_failure_that_beats_the_headers_totals_on_the_first_load_is_still_announced()
    {
        var header = new TaskCompletionSource<ApiResult<AccountTotals>>();
        await using var harness = new Harness();
        harness.Accounts.Setup(a => a.GetTotalsAsync("NOK", It.IsAny<CancellationToken>())).Returns(header.Task);
        harness.Answer("EUR", success: false);
        var page = harness.Render();
        Set(page.Instance, "_totals", null);
        // The asset well's pick, kept from an earlier visit.
        await page.InvokeAsync(() => Call(page.Instance, "ResolveKeptCurrenciesAsync", null, "EUR", null));

        // The first load fetches the header's totals and both wells' side by side: the EUR well fails first.
        var load = page.InvokeAsync(() => Call(page.Instance, "LoadTotalsAndAllocationAsync"));
        harness.Accounts.Verify(a => a.GetTotalsAsync("EUR", It.IsAny<CancellationToken>()), Times.Once);
        Assert.Empty(harness.Snackbar.ShownSnackbars);

        // Announced once everything has settled, naming its well — and said once only.
        header.SetResult(Ok(Totals("NOK")));
        await load;
        var shown = Assert.Single(harness.Snackbar.ShownSnackbars);
        Assert.Equal("Couldn’t load the asset allocation in EUR. Showing it in NOK.", shown.Message);
        Assert.Equal(Severity.Warning, shown.Severity);
    }

    [Fact]
    public async Task Each_well_is_fetched_in_its_own_currency_and_the_header_keeps_the_main_one()
    {
        await using var harness = new Harness();
        harness.Answer("EUR", success: true);
        harness.Answer("SEK", success: false);
        var page = harness.Render();

        await harness.ApplyAsync(page, "Asset allocation settings", "EUR");

        // The asset well alone is fetched again and drawn in EUR; the liability well keeps the header's NOK.
        harness.Accounts.Verify(a => a.GetTotalsAsync("EUR", It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal("Asset allocation in EUR", AssetsLabel(page));
        Assert.Equal("Liability allocation in NOK", LiabilitiesLabel(page));

        // A failed fetch is said, the well falls back to the header's totals, and the pick (a setting) stays.
        await harness.ApplyAsync(page, "Liability allocation settings", "SEK");
        Assert.Equal("Liability allocation in NOK", LiabilitiesLabel(page));
        Assert.Equal("Couldn’t load the liability allocation in SEK. Showing it in NOK.", Assert.Single(harness.Snackbar.ShownSnackbars).Message);
        Assert.Equal("SEK", harness.Dialog(page, "Liability allocation settings").Instance.Value);
        Assert.Equal("Asset allocation in EUR", AssetsLabel(page));

        // The main currency needs no second call: the header's totals are already in it.
        await harness.ApplyAsync(page, "Asset allocation settings", "NOK");
        harness.Accounts.Verify(a => a.GetTotalsAsync("NOK", It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal("Asset allocation in NOK", AssetsLabel(page));
    }

    [Fact]
    public async Task Both_currencies_are_kept_with_the_rest_of_the_page_state()
    {
        await using var harness = new Harness();
        harness.Answer("EUR", success: true);
        harness.Answer("SEK", success: true);
        var page = harness.Render();

        await harness.ApplyAsync(page, "Asset allocation settings", "EUR");
        await harness.ApplyAsync(page, "Liability allocation settings", "SEK");

        // One save per pick, each carrying both wells and the chart's own settings; the shared pre-split field
        // is never written again.
        Assert.Equal(2, harness.Saved.Count);
        Assert.Equal(("EUR", (string?)null), (harness.Saved[0].AssetAllocationCurrencyCode, harness.Saved[0].LiabilityAllocationCurrencyCode));
        var last = harness.Saved[1];
        Assert.Equal(("EUR", "SEK"), (last.AssetAllocationCurrencyCode, last.LiabilityAllocationCurrencyCode));
        Assert.Equal(NetWorthRange.Default, last.NetWorthRange);
        Assert.All(harness.Saved, state => Assert.Null(state.AllocationCurrencyCode));

        // A currency that is no longer active is not kept: the well follows the main currency again.
        await harness.ApplyAsync(page, "Asset allocation settings", "XYZ");
        Assert.Null(harness.Saved[^1].AssetAllocationCurrencyCode);

        // Kept picks seed each well's dialog on the next visit (an older shared pick seeds both).
        var next = harness.Render();
        await next.InvokeAsync(() => Call(next.Instance, "ResolveKeptCurrenciesAsync", null, "EUR", "SEK"));
        next.Render();
        Assert.Equal("EUR", harness.Dialog(next, "Asset allocation settings").Instance.Value);
        Assert.Equal("SEK", harness.Dialog(next, "Liability allocation settings").Instance.Value);
    }

    [Fact]
    public async Task Each_allocation_well_has_its_own_settings_button_and_currency_dialog()
    {
        await using var harness = new Harness();
        var page = harness.Render();

        Assert.False(harness.Dialog(page, "Asset allocation settings").Instance.Open);
        page.Find("button[aria-label='Asset allocation settings']").Click();
        Assert.True(harness.Dialog(page, "Asset allocation settings").Instance.Open);
        Assert.False(harness.Dialog(page, "Liability allocation settings").Instance.Open);

        page.Find("button[aria-label='Liability allocation settings']").Click();
        Assert.True(harness.Dialog(page, "Liability allocation settings").Instance.Open);

        // Each well is named in its own currency, the main one until a pick lands.
        Assert.Equal("Asset allocation in NOK", AssetsLabel(page));
        Assert.Equal("Liability allocation in NOK", LiabilitiesLabel(page));
        Assert.Equal("NOK", harness.Dialog(page, "Asset allocation settings").Instance.Value);
    }

    // Each well is its own OdsAllocationDonuts, and its donut draws the labelled svg only when the well has slices;
    // the label each is handed is what names the well.
    private static string? AssetsLabel(IRenderedComponent<FinanceDashboard> page) =>
        Assert.Single(page.FindComponents<OdsAllocationDonuts>(), d => d.Instance.AssetsAriaLabel is not null).Instance.AssetsAriaLabel;

    private static string? LiabilitiesLabel(IRenderedComponent<FinanceDashboard> page) =>
        Assert.Single(page.FindComponents<OdsAllocationDonuts>(), d => d.Instance.LiabilitiesAriaLabel is not null).Instance.LiabilitiesAriaLabel;

    private static ApiResult<AccountTotals> Ok(AccountTotals totals) => ApiResult<AccountTotals>.Success(totals, HttpStatusCode.OK);

    private static FieldInfo Field(object component, string name) =>
        component.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"{component.GetType().Name}.{name} was renamed; update this test.");

    private static void Set(object component, string name, object? value) => Field(component, name).SetValue(component, value);

    private static Task Call(object component, string name, params object?[] args) =>
        (Task)(component.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"{component.GetType().Name}.{name} was renamed; update this test."))
        .Invoke(component, args)!;

    /// <summary>
    /// The dashboard with the accounts permission, NOK as the main currency, three active currencies and the
    /// header's totals landed: what its browser-only initialiser would have left behind.
    /// </summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly BunitContext ctx = new();

        public Harness()
        {
            ctx.JSInterop.Mode = JSRuntimeMode.Loose;
            ctx.Services.AddMudServices();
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
