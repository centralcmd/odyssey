using Microsoft.Extensions.DependencyInjection.Extensions;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Auth;
using Odyssey.Client;
using Odyssey.Client.Auth;
using Odyssey.Client.Authorization;
using Odyssey.Dtos.Authorization;
using Odyssey.Client.Theme;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using MudBlazor.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var configuredApiBaseAddress = builder.Configuration["ApiBaseAddress"];

var shouldUseRelativeBase = string.IsNullOrWhiteSpace(configuredApiBaseAddress);

// "ApiBaseAddress" can only come from wwwroot/appsettings*.json, served as a static file: this code
// runs in the BROWSER, which never sees the dev-server host process's environment variables — so
// setting the variable on the Aspire client resource would be a no-op, and AppHost.cs deliberately
// does not (issue #422). Blazor WASM's own environment auto-detection (which would otherwise fetch
// appsettings.Development.json) also doesn't fire for an Aspire-launched project resource here, so
// falling back to the same-origin "/api/" path (correct under Docker, where nginx proxies it) leaves
// local `dotnet run`/Aspire dev with nothing to talk to and every request 404s to the SPA fallback.
// Debug vs. Release is a reliable, compile-time-fixed signal instead: Docker always publishes Release
// (see Odyssey.Client/Dockerfile), while every local run (Aspire's AppHost, or a bare
// `dotnet run --project Odyssey.Client`) is Debug by default — and the API's local port is fixed at
// 5188 in both of those cases (see Odyssey.AppHost/AppHost.cs, docker-compose.yml).
#if DEBUG
var localDebugApiBaseAddress = "http://localhost:5188";
#else
var localDebugApiBaseAddress = (string?)null;
#endif

var apiBaseAddress = shouldUseRelativeBase
    ? localDebugApiBaseAddress ?? new Uri(new Uri(builder.HostEnvironment.BaseAddress), "api/").ToString()
    : configuredApiBaseAddress;

// The clock (issue #415): the weather hours cache expires answers by it, and ContractDetailView injects it.
// One registration, so a test host can substitute its own.
builder.Services.TryAddSingleton(TimeProvider.System);

// The request pipeline is browser-specific only at its outermost layer: BrowserCredentialsHandler
// opts fetch into sending the auth cookie cross-origin, then hands off to the library's portable
// antiforgery handler. A non-browser consumer swaps the outer handler for an HttpClientHandler with
// a cookie container and reuses everything below it.
//
// LegalComplianceHandler sits outermost of all (issue #354 §5): it inspects the final response of
// EVERY typed client, so a mid-session 451 routes to the acceptance interstitial no matter which
// client — or which background writer, e.g. PageStateService's debounced saves — made the call. It is
// browser-side for the same reason BrowserCredentialsHandler is: redirecting is a presentation
// decision, and Odyssey.ApiClient returns results rather than acting on them.
//
// PasswordChangeRequiredHandler sits alongside it (issue #406 §7), for the same reason and with the
// same reach: a forced password reset triggered mid-session shows up as a 403 on whatever call happens
// next, and one handler turns that into one redirect instead of ~200 call sites each checking. It
// signals through a singleton notifier rather than navigating itself — handler instances are built into
// the pipeline below, so no component can resolve *this* instance from DI.
//
// UnauthorizedHandler is the third of the kind (issue #250): a 401 on a domain call means the cookie has
// expired or been revoked, and without it every page fails with a Retry that can never succeed. It too
// signals a singleton notifier; SessionExpiryRedirect (App.razor) reloads to the sign-in page.
builder.Services.AddTransient<BrowserCredentialsHandler>();
builder.Services.AddTransient<LegalComplianceHandler>();
builder.Services.AddSingleton<PasswordChangeRequiredNotifier>();
builder.Services.AddTransient<PasswordChangeRequiredHandler>();
builder.Services.AddSingleton<SessionExpiredNotifier>();
builder.Services.AddTransient(sp =>
    new UnauthorizedHandler(sp.GetRequiredService<SessionExpiredNotifier>(), new Uri(apiBaseAddress!)));
builder.Services.AddScoped(sp =>
{
    var legalCompliance = sp.GetRequiredService<LegalComplianceHandler>();
    var passwordChange = sp.GetRequiredService<PasswordChangeRequiredHandler>();
    var unauthorized = sp.GetRequiredService<UnauthorizedHandler>();
    var browserCredentials = sp.GetRequiredService<BrowserCredentialsHandler>();
    var antiforgery = sp.GetRequiredService<AntiforgeryHandler>();
    legalCompliance.InnerHandler = passwordChange;
    passwordChange.InnerHandler = unauthorized;
    unauthorized.InnerHandler = browserCredentials;
    browserCredentials.InnerHandler = antiforgery;
    antiforgery.InnerHandler = new HttpClientHandler();

    return new HttpClient(legalCompliance)
    {
        BaseAddress = new Uri(apiBaseAddress!)
    };
});

// Every typed API client + the transport core live in Odyssey.ApiClient.
builder.Services.AddOdysseyApiClient();

// The snackbar provider's one configuration (issue #473 §6.7): bottom-right, a close icon, no duplicate stacking.
// Error snackbars set RequireInteraction per call so they stay until dismissed; the Undo one sets its 8 s.
builder.Services.AddMudServices(config => Odyssey.Client.Services.SnackbarDefaults.Configure(config.SnackbarConfiguration));
builder.Services.AddScoped<CookieAuthenticationStateProvider>();
builder.Services.AddScoped<AuthenticationStateProvider>(sp => sp.GetRequiredService<CookieAuthenticationStateProvider>());
builder.Services.AddScoped<IUserPreferenceService, UserPreferenceService>();
builder.Services.AddScoped<Odyssey.Client.Services.IPageStateService, Odyssey.Client.Services.PageStateService>();
builder.Services.AddScoped<Odyssey.Client.Services.IClipboardService, Odyssey.Client.Services.ClipboardService>();
builder.Services.AddSingleton<Odyssey.Client.Services.IRenderInteractivity, Odyssey.Client.Services.BrowserRenderInteractivity>();
// Scoped is app-lifetime in WASM, which is the point: currencies, tags and contacts are fetched once
// per session instead of once per dialog open (issue #372).
builder.Services.AddScoped<Odyssey.Client.Services.IReferenceDataCache, Odyssey.Client.Services.ReferenceDataCache>();
builder.Services.AddScoped<Odyssey.Client.Services.IImportLimitsCache, Odyssey.Client.Services.ImportLimitsCache>();
builder.Services.AddScoped<Odyssey.Client.Services.IUploadLimitsCache, Odyssey.Client.Services.UploadLimitsCache>();
builder.Services.AddScoped<Odyssey.Client.Services.INativeTransfer, Odyssey.Client.Services.NativeTransfer>();
builder.Services.AddScoped<Odyssey.Client.Services.IMapStylesCache, Odyssey.Client.Services.MapStylesCache>();
builder.Services.AddScoped<Odyssey.Client.Services.IWeatherPointOptionsCache, Odyssey.Client.Services.WeatherPointOptionsCache>();
// One claims refresh per signed-in session after a 403, shared by every page that asks (issue #509 §7.3, v5 §5).
builder.Services.AddScoped<Odyssey.Client.Services.IClaimsRefresher, Odyssey.Client.Services.ClaimsRefresher>();
builder.Services.AddScoped<Odyssey.Client.Services.IWeatherClaimsRefresher, Odyssey.Client.Services.WeatherClaimsRefresher>();
builder.Services.AddScoped<Odyssey.Client.Services.IAccountLimitsCache, Odyssey.Client.Services.AccountLimitsCache>();
builder.Services.AddScoped<Odyssey.Client.Services.IContractLimitsCache, Odyssey.Client.Services.ContractLimitsCache>();
builder.Services.AddScoped<Odyssey.Client.Services.IPropertyLimitsCache, Odyssey.Client.Services.PropertyLimitsCache>();
builder.Services.AddScoped<Odyssey.Client.Services.IFileAnalysisDisclosureCache, Odyssey.Client.Services.FileAnalysisDisclosureCache>();
// One 60-second clock for every OdsRelativeTime on a page (issue #473 §4.1).
builder.Services.AddScoped<Odyssey.Client.Services.RelativeTimeTicker>();
// The news feed catalogue and tag list, per signed-in user (issue #473 §4.1, §8.3).
builder.Services.AddScoped<Odyssey.Client.Services.INewsCatalogueCache, Odyssey.Client.Services.NewsCatalogueCache>();
builder.Services.AddScoped<Odyssey.Client.Services.NewsStoreGate>();
// Transient: one creator per dialog — the temporary ids it hands out are only meaningful to the
// surface holding them.
builder.Services.AddTransient<Odyssey.Client.Services.IContactQuickCreate, Odyssey.Client.Services.ContactQuickCreate>();
builder.Services.AddScoped<Odyssey.Client.Services.FileUpdateFeed>();
// Transient for the same reason: each files surface owns its contacts state and staged contact creates.
builder.Services.AddTransient<Odyssey.Client.Components.IFileDetailsEditor, Odyssey.Client.Services.FileDetailsEditor>();
builder.Services.AddTransient(typeof(Odyssey.Client.Services.ITagQuickCreate<>), typeof(Odyssey.Client.Services.TagQuickCreate<>));

builder.Services.AddAuthorizationCore(options =>
{
    var permissionClaims = typeof(PermissionClaims).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string) && field.Name != nameof(PermissionClaims.Type))
        .Select(field => (string)field.GetRawConstantValue()!)
        .Distinct();

    foreach (var claimValue in permissionClaims)
    {
        options.AddPolicy(claimValue, policy =>
            policy.RequireClaim(PermissionClaims.Type, claimValue));
    }
});

await builder.Build().RunAsync();
