using System.Net;
using System.Security.Claims;
using Bunit;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages;
using Odyssey.Client.Services;
using Odyssey.Client.Theme;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Weather;
using Xunit;
using Odyssey.Client.Pages.Account;

namespace Odyssey.Client.Tests;

/// <summary>
/// The Weather point row on Preferences (design system · Preferences.jsx, components-weather.md →
/// Preferences → Weather point): the dashboard card's choice, saved through the weather endpoint and
/// never in the page's preferences blob.
/// </summary>
public class PreferencesWeatherPointTests
{
    private static readonly WeatherPointRef Home = new() { WeatherPointId = Guid.NewGuid(), Name = "Home" };
    private static readonly WeatherPointRef Cabin = new() { WeatherPointId = Guid.NewGuid(), Name = "Cabin" };

    private readonly Mock<IWeatherApiClient> weather = new();
    private readonly Mock<IUserPreferenceService> preferences = new();

    [Fact]
    public async Task The_row_offers_the_household_default_first_and_opens_on_the_stored_place()
    {
        await using var ctx = Context(stored: Cabin);

        var page = ctx.Render<PreferencesPage>();

        page.WaitForAssertion(() => Assert.Contains("Weather point", page.Markup));
        var select = WeatherSelect(page);
        Assert.Equal(["Home (household default)", "Cabin"], select.Instance.Options.Select(o => o.Label));
        Assert.Equal(Cabin.WeatherPointId.ToString("D"), select.Instance.Value);
    }

    [Fact]
    public async Task The_dark_mode_switch_is_named_for_assistive_technology()
    {
        // The only theme control since the rail's toggle was removed (design system · Preferences.jsx), so a
        // screen reader must be able to find it by name, like the page's other controls.
        await using var ctx = Context();

        var page = ctx.Render<PreferencesPage>();

        // OdsSwitch names the input through aria-labelledby (a hidden label MudSwitch renders), not aria-label.
        page.WaitForAssertion(() => Assert.Single(page.FindAll("input[type=checkbox][aria-labelledby]"), input =>
            page.FindAll($"#{input.GetAttribute("aria-labelledby")}").SingleOrDefault()?.TextContent.Trim() == "Dark mode"));
    }

    [Fact]
    public async Task A_stored_place_that_is_no_longer_selectable_reads_as_the_household_default()
    {
        await using var ctx = Context(stored: new WeatherPointRef { WeatherPointId = Guid.NewGuid(), Name = "Old flat" });

        var page = ctx.Render<PreferencesPage>();

        page.WaitForAssertion(() => Assert.Equal("", WeatherSelect(page).Instance.Value));
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public async Task The_row_is_absent_without_the_claim_or_with_one_place(bool claim, int places)
    {
        await using var ctx = Context(locations: new[] { Home, Cabin }[..places], canChoose: claim);

        var page = ctx.Render<PreferencesPage>();

        page.WaitForAssertion(() => Assert.Contains("Main currency", page.Markup));
        Assert.DoesNotContain("Weather point", page.Markup);
    }

    [Fact]
    public async Task Saving_a_changed_place_goes_to_the_weather_endpoint_and_not_the_preferences_blob()
    {
        weather.Setup(w => w.SetPreferenceAsync(Cabin.WeatherPointId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        await using var ctx = Context();
        var page = ctx.Render<PreferencesPage>();
        page.WaitForAssertion(() => WeatherSelect(page));

        await page.InvokeAsync(() => WeatherSelect(page).Instance.ValueChanged.InvokeAsync(Cabin.WeatherPointId.ToString("D")));
        await page.InvokeAsync(() => SaveButton(page).Click());

        page.WaitForAssertion(() => weather.Verify(w => w.SetPreferenceAsync(Cabin.WeatherPointId, It.IsAny<CancellationToken>()), Times.Once));
        preferences.Verify(p => p.SaveUserPreferencesAsync(It.IsAny<UserPreferencesPage>()), Times.Never);
    }

    [Fact]
    public async Task Choosing_the_household_default_sends_null()
    {
        weather.Setup(w => w.SetPreferenceAsync(null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        await using var ctx = Context(stored: Cabin);
        var page = ctx.Render<PreferencesPage>();
        page.WaitForAssertion(() => WeatherSelect(page));

        await page.InvokeAsync(() => WeatherSelect(page).Instance.ValueChanged.InvokeAsync(""));
        await page.InvokeAsync(() => SaveButton(page).Click());

        page.WaitForAssertion(() => weather.Verify(w => w.SetPreferenceAsync(null, It.IsAny<CancellationToken>()), Times.Once));
    }

    [Fact]
    public async Task A_400_puts_the_error_on_the_row_and_keeps_it_dirty()
    {
        weather.Setup(w => w.SetPreferenceAsync(Cabin.WeatherPointId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult.Failure(HttpStatusCode.BadRequest, new ApiProblem { Status = 400 }));
        await using var ctx = Context();
        var page = ctx.Render<PreferencesPage>();
        page.WaitForAssertion(() => WeatherSelect(page));

        await page.InvokeAsync(() => WeatherSelect(page).Instance.ValueChanged.InvokeAsync(Cabin.WeatherPointId.ToString("D")));
        await page.InvokeAsync(() => SaveButton(page).Click());

        page.WaitForAssertion(() => Assert.Equal("That weather point no longer has a forecast. Choose another one.", WeatherSelect(page).Instance.Error));
        Assert.False(SaveButton(page).HasAttribute("disabled"));
    }

    // ── Row chrome (design system · Preferences.jsx, SettingRow) ─────────────────────────────────────

    [Fact]
    public async Task A_changed_row_carries_the_dirty_dot_and_its_spoken_unsaved_change()
    {
        await using var ctx = Context();
        var page = ctx.Render<PreferencesPage>();
        page.WaitForAssertion(() => WeatherSelect(page));
        Assert.Empty(page.FindAll(".odc-setting-dot"));

        await page.InvokeAsync(() => WeatherSelect(page).Instance.ValueChanged.InvokeAsync(Cabin.WeatherPointId.ToString("D")));

        var row = page.FindComponents<OdsSettingRow>().Single(r => r.Instance.Title == "Weather point");
        var title = row.Find(".odc-setting-ttl");
        Assert.Equal("true", title.QuerySelector(".odc-setting-dot")!.GetAttribute("aria-hidden"));
        Assert.Equal("(unsaved change)", title.QuerySelector(".sr-only")!.TextContent.Trim());
        // Only the changed row is marked.
        Assert.Single(page.FindAll(".odc-setting-dot"));
    }

    [Fact]
    public async Task A_search_matching_no_row_shows_the_empty_state_naming_the_query()
    {
        await using var ctx = Context();
        var page = ctx.Render<PreferencesPage>();
        page.WaitForAssertion(() => WeatherSelect(page));

        await page.InvokeAsync(() => page.FindComponent<PageHeader>().Instance.SearchOpenChanged.InvokeAsync(true));
        await page.InvokeAsync(() => page.FindComponent<OdsSearchField>().Instance.ValueChanged.InvokeAsync("  zebra  "));

        page.WaitForAssertion(() => Assert.Empty(page.FindComponents<OdsSettingRow>()));
        var empty = page.FindComponent<OdsEmptyState>();
        Assert.Contains("No preferences match", empty.Markup);
        Assert.Contains("Nothing here matches \"zebra\".", string.Concat(empty.Nodes.Select(n => n.TextContent)));
    }

    // ── Harness ──────────────────────────────────────────────────────────────────────────────────────

    private static IRenderedComponent<OdsSelect> WeatherSelect(IRenderedComponent<PreferencesPage> page) =>
        page.FindComponents<OdsSelect>().Single(s => s.Instance.AriaLabel == "Weather point");

    private static AngleSharp.Dom.IElement SaveButton(IRenderedComponent<PreferencesPage> page) =>
        page.FindAll("button").Single(b => b.TextContent.Contains("Save changes") || b.TextContent.Contains("Saved"));

    private BunitContext Context(WeatherPointRef? stored = null, WeatherPointRef[]? locations = null, bool canChoose = true)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        var page = new UserPreferencesPage(true, "NOK", "NOK");
        preferences.SetupGet(p => p.Current).Returns(page);
        preferences.SetupGet(p => p.DefaultCurrency).Returns("NOK");
        preferences.SetupGet(p => p.MainCurrency).Returns("NOK");
        preferences.Setup(p => p.GetDarkModePreferencesAsync()).ReturnsAsync(true);

        var reference = new Mock<IReferenceDataCache>();
        reference.Setup(r => r.ActiveCurrenciesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        reference.Setup(r => r.CurrencyOptionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);

        weather.Setup(w => w.OptionsAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult<WeatherPointOptions>.Success(
            new WeatherPointOptions
            {
                Points = [.. (locations ?? [Home, Cabin]).Select(p => new WeatherPointOption { WeatherPointId = p.WeatherPointId, Name = p.Name, ForecastEnabled = true })],
                HouseholdDefaultPointId = Home.WeatherPointId,
            }, HttpStatusCode.OK));
        weather.Setup(w => w.PreferencesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult<WeatherPreferences>.Success(
            new WeatherPreferences { DefaultPoint = stored, HouseholdDefaultPoint = Home }, HttpStatusCode.OK));

        ctx.Services.AddSingleton(preferences.Object);
        ctx.Services.AddSingleton(new Mock<IPageStateService>().Object);
        ctx.Services.AddSingleton(reference.Object);
        ctx.Services.AddSingleton(weather.Object);
        var auth = new Claims(canChoose
            ? [PermissionClaims.UserPreferencesRead, PermissionClaims.WeatherRead, PermissionClaims.WeatherPreferencesUpdate]
            : [PermissionClaims.UserPreferencesRead, PermissionClaims.WeatherRead]);
        ctx.Services.AddSingleton<AuthenticationStateProvider>(auth);
        ctx.Services.AddSingleton<IWeatherPointOptionsCache>(new WeatherPointOptionsCache(weather.Object, auth));
        ctx.UseInteractivity();
        return ctx;
    }

    private sealed class Claims(IReadOnlyList<string> permissions) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(
                [.. permissions.Select(p => new Claim(PermissionClaims.Type, p))], "test"))));
    }
}
