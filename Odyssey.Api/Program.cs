using Odyssey.Core.Internet.News;
using Odyssey.Core.FileStorage.Files;
using Odyssey.Core.Journal.Thumbnails;
using Odyssey.Core.Journal.Originals;
using Odyssey.Api;
using Odyssey.Api.ApiDocs;
using Odyssey.Api.Email;
using Odyssey.Api.Identity;
using Odyssey.Api.Legal;
using Odyssey.Context;
using Odyssey.Context.Authorization;
using Odyssey.Dtos.Authorization;
using Odyssey.Core.Finance;
using Odyssey.Core.Configuration;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Odyssey.Core.Email;
using Odyssey.Core.FileExport;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Finance.ExchangeRateSync;
using Odyssey.Core.Legal;
using Odyssey.Core.SystemSettings;
using Odyssey.Core.UserAdministration;
using Odyssey.Core.Weather;
using Odyssey.Api.Map;

var builder = WebApplication.CreateBuilder(args);

// Before anything reads a secret (issue #451 §1.4). The compose `${VAR:?...}` guards only catch unset
// or empty, and every placeholder in .env.prod.example is a valid non-empty value that is also public
// in this repository — so an operator who edited only ODYSSEY_DOMAIN and GHCR_OWNER would otherwise
// boot with a database password published in this repository. It covers configuration only: the five
// application credentials are read from the encrypted secret store (issue #445), never from here.
// The Production check lives inside the guard, not in an `if` here — a gate at the call site is a
// branch no test can reach.
builder.Configuration.ThrowIfPlaceholderValues(builder.Environment.EnvironmentName);

builder.AddDatabases();

// Cookie-only (issue #245). AddIdentityApiEndpoints would also register the BearerToken handler and make
// a bearer-or-cookie composite the default scheme, so /login?useCookies=false would mint 1 h access and
// 14 d refresh tokens that nothing here uses — and that the one-minute security-stamp revalidation below,
// which runs for the cookie only, never re-checks. The application cookie is therefore the only
// authentication scheme; CookieOnlyIdentityEndpoints refuses the two Identity routes that assume a
// bearer handler exists.
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme)
    .AddIdentityCookies();

var identityBuilder = builder.Services.AddIdentityCore<ApplicationUser>()
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<OdysseyContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders()
    // Password reset gets a provider of its own so its lifespan can be cut to an hour without
    // touching the shared "Default" provider that also issues email-confirmation tokens — those keep
    // the 1-day default that onboarding depends on (issue #405).
    .AddTokenProvider<PasswordResetTokenProvider<ApplicationUser>>(
        PasswordResetTokenProviderOptions.ProviderName)
    .AddApiEndpoints();

// Clears MustChangePassword on a completed reset or change (issue #406 §5.3). AddUserManager performs a
// plain AddScoped for UserManager<ApplicationUser>, so the last registration wins — which is why this must
// come AFTER the Identity builder chain above, or its own registration would overwrite it. MapIdentityApi
// resolves UserManager<ApplicationUser>, not the derived type, so what matters is that *that* service
// type resolves to OdysseyUserManager; AdminPasswordResetApiTests pins it.
identityBuilder.AddUserManager<OdysseyUserManager>();

// A rotated security stamp otherwise leaves other sessions alive for up to Identity's default 30 minutes,
// which is far too long when the rotation exists to revoke a possibly-compromised session (issue #406 §5.4
// and #405). One minute costs at most one indexed user lookup per active session per minute, on a request
// that was already hitting the database. It is a security property of the system, so it is set in code
// rather than exposed as configuration.
builder.Services.Configure<SecurityStampValidatorOptions>(
    options => options.ValidationInterval = TimeSpan.FromMinutes(1));

builder.Services.AddOptions<IdentityOptions>()
    .Configure(identity =>
        identity.Tokens.PasswordResetTokenProvider = PasswordResetTokenProviderOptions.ProviderName);

// Legal acceptance (issue #354 §5). This Replace MUST come after the Identity builder call above, which
// registers an IUserClaimsPrincipalFactory of its own (there were two such calls until issue #245; any
// further one would discard a factory handed to an earlier call): the app builds, boots and logs in, the
// pending-acceptance claim is simply never added, and the entire feature enforces nothing with no error
// anywhere. Replacing after it is order-independent and therefore correct regardless of which
// registration would otherwise win — LegalClaimsFactoryTests resolves the service from a real container
// and asserts the custom type, so a future reordering or a third Identity registration can't quietly
// reintroduce that failure mode.
builder.Services.Replace(
    ServiceDescriptor.Scoped<IUserClaimsPrincipalFactory<ApplicationUser>, LegalComplianceClaimsPrincipalFactory>());

// SecurityStampValidator's revalidation (the one-minute ValidationInterval configured above) is what re-runs the
// claims factory for an already-active session — the mechanism that bounds how long a session can
// outlive a newly published ToS. Wrapping the configured handler rather than replacing it keeps that
// behaviour intact and just records the principal being revalidated, which is how the factory tells an
// unattended revalidation from an interactive sign-in when compliance computation fails (§10.11).
// PostConfigure, not Configure, so this runs after every Identity registration regardless of order.
builder.Services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options =>
{
    var configuredValidate = options.Events.OnValidatePrincipal;
    options.Events.OnValidatePrincipal = async context =>
    {
        context.HttpContext.RequestServices.GetRequiredService<LegalRevalidationState>()
            .ExistingPrincipal = context.Principal;
        await configuredValidate(context);
    };
});

// The Legal options binding is GONE (issue #445 Wave 4). Its one member — the pseudonymization
// secret — moved to the encrypted secret store, so there is no section left to bind and no
// startup-time value left to validate.
//
// That removes the Production startup failure an unset secret used to cause, deliberately and with a
// cost: a Production deployment that upgrades without entering the credential now starts cleanly and
// fails at the first account deletion instead. A startup gate is not available any more — the value
// lives in a database this process has not migrated yet at the point options are validated, and a
// credential an administrator is expected to enter through the UI cannot be a precondition for the UI
// coming up. LegalPseudonymizer throws with the remedy in the message instead, inside the deletion's
// own transaction, so the acceptance rows stay intact and attributable.

// Singleton with an eagerly-bound content root: the LICENSE is read from disk once and cached for the
// process lifetime, so the per-request compliance computation never touches the filesystem.
builder.Services.AddSingleton<Odyssey.Context.Legal.ILicenseDocumentProvider>(
    _ => new Odyssey.Context.Legal.LicenseDocumentProvider(builder.Environment.ContentRootPath));
builder.Services.AddSingleton<ILegalPseudonymizer, LegalPseudonymizer>();
builder.Services.AddScoped<LegalComplianceService>();
builder.Services.AddScoped<LegalRevalidationState>();

// Pin the Identity application auth cookie's security flags explicitly rather than inheriting the
// framework defaults (plus ForwardedHeaders), so the production posture is unambiguous:
//   - HttpOnly: never expose the cookie to JavaScript (mitigates XSS cookie theft).
//   - SameSite=Strict: the browser never attaches it to cross-site requests — defense-in-depth
//     against CSRF on top of the per-request antiforgery token, which now covers the Identity
//     endpoints too (see MapIdentityApi/MapControllers below). The client and API are same-site in
//     every deployment (same origin via the nginx /api proxy in the container stack; same-site
//     localhost across ports in dev), so Strict costs nothing here.
//   - SecurePolicy=Always in Production (HTTPS-only behind the proxy, independent of ForwardedHeaders);
//     SameAsRequest elsewhere so the plain-HTTP dev/Compose stack and the real-HTTP API tests still
//     receive and return the cookie.
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = builder.Environment.IsProduction()
        ? CookieSecurePolicy.Always
        : CookieSecurePolicy.SameAsRequest;

    // With the cookie as the default scheme (issue #245) its challenge and forbid answer every API
    // request, and the handler's defaults are 302s to /Account/Login and /Account/AccessDenied — pages
    // that do not exist here. The removed composite forwarded both to the bearer handler, which answered
    // with a bare 401/403; keep that wire behaviour. The events are assigned individually because
    // AddIdentityCookies already installed OnValidatePrincipal on the same instance.
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});

// RequireConfirmedAccount is pinned true unconditionally (issue #349) rather than bound from config:
// SignInManager<TUser> takes IOptions<IdentityOptions> (not IOptionsMonitor) and caches
// optionsAccessor.Value for the process lifetime, so this flag can never itself be live-toggled here.
// It gates whether SignInManager consults IUserConfirmation<ApplicationUser> at all — pinning it true
// makes that seam (SystemSettingsUserConfirmation, registered below) the single live decision point
// for EmailRequireConfirmation, in both directions. Leaving this false or config-bound would silently
// close the gate that seam depends on regardless of the stored DB value.
builder.Services.AddOptions<IdentityOptions>()
    .Configure(identity =>
    {
        identity.SignIn.RequireConfirmedAccount = true;

        // Password policy for a financial-PII app: at least 16 characters spanning all four classes.
        // Shared with Odyssey.MigrationService, which applies the same rules to the configured bootstrap
        // administrator (issue #290); this server-side policy is the authoritative gate (enforced by
        // MapIdentityApi's /register and /manage/info), and the client register page only mirrors it.
        PasswordPolicy.Apply(identity.Password);
    });

// Email confirmation / password reset delivery. MapIdentityApi resolves the generic
// IEmailSender<ApplicationUser>; without it Identity uses a no-op sender that silently
// drops the confirmation link.
//
// There is NO options binding left (issue #8 G3). Every Email:* value the sender needs is a row in
// the database-backed settings store — the sender identity and the throttle since issue #421, the
// relay credential since #445, and the transport and public link origin since #8 — so EmailOptions
// and the whole Email configuration section were deleted rather than trimmed. Nothing reads
// `Email:` from configuration any more, and re-adding a binding here would re-create the fallback
// path the moves exist to remove.
builder.Services.AddTransient<IEmailSender<ApplicationUser>, SmtpEmailSender>();

// The same sender behind a narrower, outcome-returning seam for the admin-initiated reset (issue #406
// §5.1) — one composition and one send path, so an admin-issued link is byte-identical to a self-service
// one. Deliberately not a second implementation: AdminPasswordResetApiTests asserts the reuse.
builder.Services.AddTransient<IPasswordResetLinkSender, SmtpEmailSender>();

// ...and once more for the first-party email change (issue #246): the confirmation to the new address
// and the notice to the old one, through the same composition and the same fail-closed transport rules.
builder.Services.AddTransient<IEmailChangeMailer, SmtpEmailSender>();

// The Production ValidateOnStart gate on Email:SmtpHost is GONE (issue #8 §11.3), and its removal is
// forced rather than incidental: a value entered through the settings UI cannot be a precondition for
// that UI coming up. The failure moves from startup to the first send, which logs and skips — the
// identical trade issue #445 made when Legal:PseudonymizationSecret lost its own gate and moved the
// failure into the first account deletion.
//
// What replaces it is a page-level signal, not a startup one: while no host is set, the System
// settings page reports "Transactional mail is not configured" in its header rollup. That covers an
// administrator who is looking; docs/deployment.md covers the operator who is not, and states the
// consequence — no confirmation and no password recovery until a relay is configured.

// Singleton: MapIdentityApi resolves the sender once from the root provider, so the throttle's
// counters must outlive any scope (issue #393).
builder.Services.AddSingleton<IEmailSendThrottle, EmailSendThrottle>();
// Singleton because it owns the PER-PROCESS fallback key (issue #445 Wave 3): one generated per call
// would make every digest unique and destroy the correlation the digests exist for.
builder.Services.AddSingleton<IEmailRecipientHashKey, EmailRecipientHashKey>();

// The sign-in-side half of EmailRequireConfirmation (issue #349) — see SystemSettingsUserConfirmation.
// AddScoped (not TryAdd) so this overrides Identity's own DefaultUserConfirmation<TUser> registered
// above by AddIdentityCore, mirroring the IEmailSender override immediately above.
builder.Services.AddScoped<IUserConfirmation<ApplicationUser>, Odyssey.Api.Identity.SystemSettingsUserConfirmation>();

builder.Services.AddAuthorization(options =>
{
    foreach (var claimValue in RolePermissions.AllClaims)
    {
        options.AddPolicy(claimValue, policy =>
            policy.RequireClaim(PermissionClaims.Type, claimValue));
    }

    // Fail closed by default. Without this, an endpoint that is simply missing its
    // [Authorize] attribute is reachable anonymously — which is exactly how
    // GET /api/budgets/{id}/transactions once served financial records to the public
    // internet. MapControllers().RequireAuthorization() below covers controllers, but
    // not minimal-API endpoints; this covers both. Genuinely public endpoints
    // (login, register, password reset, /healthz) carry [AllowAnonymous], which wins.
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

var allowedCorsOrigins = CorsConfiguration.GetAllowedOrigins(builder.Configuration);

builder.Services.AddCors(options =>
{
    options.AddPolicy("ClientDevelopment", policy =>
    {
        if (builder.Environment.IsDevelopment())
        {
            policy
                // Not `_ => true`: reflection is limited to loopback and Codespaces hosts, since this
                // branch pairs it with AllowCredentials(). See CorsConfiguration.
                .SetIsOriginAllowed(CorsConfiguration.IsDevelopmentOriginAllowed)
                .AllowAnyHeader()
                .AllowAnyMethod()
                .AllowCredentials()
                // Let the WASM client read the download filename on cross-origin file downloads
                // (dev serves the client on a different port than the API). Without this the browser
                // hides Content-Disposition and downloads fall back to a generic name.
                // X-Odyssey-Export-Rows (issue #343 §5/§11) rides alongside Content-Disposition for the
                // same reason: WASM's browser-hosted HttpClient strips any response header not on this
                // list, so a header the client must read needs the same treatment here regardless of
                // what the server actually sends.
                .WithExposedHeaders("Content-Disposition", "X-Odyssey-Export-Rows", "Retry-After", "Location");
        }
        else
        {
            policy
                .WithOrigins(allowedCorsOrigins)
                .AllowAnyHeader()
                .AllowAnyMethod()
                .AllowCredentials()
                // X-Odyssey-Export-Rows (issue #343 §5/§11) rides alongside Content-Disposition for the
                // same reason: WASM's browser-hosted HttpClient strips any response header not on this
                // list, so a header the client must read needs the same treatment here regardless of
                // what the server actually sends.
                .WithExposedHeaders("Content-Disposition", "X-Odyssey-Export-Rows", "Retry-After", "Location");
        }
    });
});

// CSRF defense-in-depth for the cookie-authenticated SPA. The request token is echoed by the
// client in the X-XSRF-TOKEN header (see /api/antiforgery/token below). Validation is performed by
// the UseAntiforgery() middleware against the RequireAntiforgeryToken metadata attached to both the
// controllers and the Identity minimal-API endpoints (see MapIdentityApi/MapControllers below) — a
// metadata-only mechanism that, unlike the MVC AutoValidateAntiforgeryToken filter, doesn't depend
// on view-features services that AddControllers (Web API, no views) leaves unregistered.
// SuppressReadingTokenFromFormBody (issue #343 §5 design item 1): this client always sends the
// antiforgery token as the X-XSRF-TOKEN header (AntiforgeryHandler), never as a form field, so no
// protection is lost — and it stops antiforgery from parsing multipart/form-data request bodies at
// all, which is what makes ImportSizeLimitMiddleware's per-request transport limit (below) safe to
// apply regardless of how DefaultAntiforgeryTokenStore's form/header precedence actually resolves.
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-XSRF-TOKEN";
    options.SuppressReadingTokenFromFormBody = true;
});

builder.Services.AddIdentityRateLimiter(builder.Configuration);
builder.Services.AddImportExportRateLimiter();
builder.Services.AddNetWorthHistoryRateLimiter();
builder.Services.AddAdminActionRateLimiter(builder.Configuration);
// A THIRD AddRateLimiter call, again setting neither OnRejected nor GlobalLimiter so it cannot clobber
// the per-IP mail window (issue #94 §10.12).
builder.Services.AddProfileImageRateLimiter(builder.Configuration);
// The geocoding search proxy's per-user and instance-wide limits (issue #350). Same composition rules.
builder.Services.AddLocationSearchRateLimiter(builder.Configuration);
builder.Services.AddFileAnalysisRateLimiter(builder.Configuration);
builder.Services.AddRecipeImportRateLimiter(builder.Configuration);
// The full-article extraction request limits (issue #605 §5.4). Same composition rules.
builder.Services.AddNewsExtractionRateLimiter(builder.Configuration);
// The weather read and Admin-action limits (issue #348). Same composition rules.
builder.Services.AddWeatherRateLimiter(builder.Configuration);
// The background-jobs manual run's per-user limit (issue #409 §3.5). Same composition rules.
builder.Services.AddBackgroundJobsRateLimiter(builder.Configuration);
// The photo upload's per-user limit (issue #428 §7.9). Same composition rules.
builder.Services.AddPhotoUploadRateLimiter(builder.Configuration);
// The file upload's per-user limit (issue #448 §7.9), on POST /api/files and the contact image. Same composition rules.
builder.Services.AddFileUploadRateLimiter(builder.Configuration);

// The location map's basemap (issue #370): deploy-time, validated at start-up, served by MapStylesController.
builder.Services.AddMapStyles(builder.Configuration);

// The instance-wide half of the export concurrency control (issue #343 §5) — a singleton so every
// request's ExportConcurrencyFilter instance (one per request, via [TypeFilter]) shares the same
// underlying ConcurrencyLimiter.
builder.Services.AddSingleton<Odyssey.Api.GlobalExportConcurrencyLimiter>();

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.AddOpenApiDocument();

builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<TermService>();
builder.Services.AddScoped<AccountEstimateService>();
builder.Services.AddScoped<AccountSmartTagService>();
builder.Services.AddScoped<ContractSmartTagService>();
builder.Services.AddScoped<ContractSmartTagTransactionService>();
builder.Services.AddScoped<PropertyService>();
builder.Services.AddScoped<PropertySummaryService>();
builder.Services.AddScoped<PropertyEstimateService>();
builder.Services.AddScoped<PropertyEventService>();
builder.Services.AddScoped<PropertySmartTagService>();
builder.Services.AddScoped<PropertyFileService>();
builder.Services.AddScoped<BudgetItemService>();
builder.Services.AddScoped<BudgetService>();
builder.Services.AddScoped<BudgetTotalsService>();
builder.Services.AddScoped<TransactionService>();
builder.Services.AddScoped<TransactionTagService>();
builder.Services.AddScoped<Odyssey.Core.Journal.ContactService>();
builder.Services.AddSingleton<Odyssey.Api.ContactAuditLog>();
builder.Services.AddScoped<Odyssey.Core.Journal.ContactVCardService>();
builder.Services.AddScoped<Odyssey.Core.Journal.Avatar.ContactAvatarService>();
builder.Services.AddScoped<Odyssey.Core.Profiles.UserProfileImageService>();
builder.Services.AddScoped<CurrencyService>();
builder.Services.AddScoped<ExchangeRateService>();
builder.Services.AddScoped<CurrencyConversionService>();
// Instrument prices (issue #446): the watchlist, manual prices and the price-source catalogue.
// The production sources (Tiingo, issue #447) are registered in both hosts: the API reads their metadata for the
// status, bindings and run-now and never calls one; the worker runs the sync itself.
Odyssey.Core.Finance.Instruments.InstrumentPriceSyncServiceCollectionExtensions.AddProductionInstrumentPriceSources(builder.Services);
builder.Services.AddScoped<AccountTotalsService>();
builder.Services.AddScoped<NetWorthHistoryService>();
builder.Services.AddScoped<ExchangeRateHistoryService>();
builder.Services.AddScoped<FileService>();

// File upload size cap lives in one place (the "FileStorage" config section) and is applied at
// every layer that can reject an oversized request: the Kestrel request-body limit and the
// multipart form-length limit (both raised above their stock 30 MB / 128 MB defaults to match),
// and the application-level FileValidationService that produces the clean validation error. The
// reverse-proxy limits (nginx/Caddy) are static config kept at or above this value.
builder.Services.Configure<FileStorageOptions>(
    builder.Configuration.GetSection(FileStorageOptions.SectionName));
var fileStorageOptions = builder.Configuration.GetSection(FileStorageOptions.SectionName)
    .Get<FileStorageOptions>() ?? new FileStorageOptions();
builder.WebHost.ConfigureKestrel(options =>
    options.Limits.MaxRequestBodySize = fileStorageOptions.MaxRequestBodyBytes);
builder.Services.Configure<FormOptions>(options =>
    options.MultipartBodyLengthLimit = fileStorageOptions.MaxRequestBodyBytes);
// The cap on file CONTENT is now the admin-editable setting, not the configured transport ceiling
// (issue #421 Wave 4). FileStorage:MaxFileSizeBytes keeps its startup role above — it sizes Kestrel and
// the multipart limit, and bounds how far the setting can be raised — but the number a user is actually
// validated against is read live, so lowering the cap takes effect without a redeploy.
builder.Services.AddScoped<FileValidationService>(sp =>
    new FileValidationService(sp.GetRequiredService<IUploadLimitsLookup>()));

builder.Services.AddScoped<UserAdministrationService>();
builder.Services.AddScoped<Odyssey.Core.Identity.IUserDisplayNameResolver, Odyssey.Api.Identity.UserDisplayNameResolver>();
builder.Services.AddScoped<Odyssey.Core.Profiles.ProfileService>();
builder.Services.AddScoped<Odyssey.Core.Preferences.UserPreferencesService>();

builder.Services.AddScoped<TaxStatementService>();


// Admin-configurable runtime settings store (issue #349). IMemoryCache isn't registered anywhere
// else in the solution — it backs SystemSettingsLookup's 30s TTL over the Contracts fields,
// the only cached (non-perimeter) reads this feature introduces.
builder.Services.AddMemoryCache();
builder.Services.AddScoped<Odyssey.Api.SystemSettings.SystemSettingsService>();
builder.Services.AddScoped<Odyssey.Core.Finance.ISystemSettingsLookup, Odyssey.Api.SystemSettings.SystemSettingsLookup>();

// The sixteen import/export volume caps (issue #343 and a follow-up), same 30s-cached-lookup shape
// as the Contracts settings above, just owned by Odyssey.Core.Journal (the four import/export
// services' home) instead.
builder.Services.AddScoped<Odyssey.Core.Journal.IImportExportLimitsLookup, Odyssey.Api.SystemSettings.ImportExportLimitsLookup>();

// The AI file-analysis settings lookup (issue #421 Wave 1) is registered by AddFileAnalysis below, with its own
// cache key: shared with the worker since issue #444, which reads it uncached before every transfer.

// The photo/journal per-request caps (issue #421 Wave 3). A second lookup rather than a method on
// ISystemSettingsLookup: the nine Wave 3 caps span two domain projects, and a lookup interface lives
// in the project that consumes it so that project's tests can fake it.
builder.Services.AddScoped<Odyssey.Core.Journal.IJournalLimitsLookup, Odyssey.Api.SystemSettings.JournalLimitsLookup>();

// The upload cap (issue #421 Wave 4) and the startup ceiling that bounds it. The ceilings object is a
// singleton because the configuration behind it is fixed at startup.
builder.Services.AddScoped<Odyssey.Core.Finance.IUploadLimitsLookup, Odyssey.Api.SystemSettings.UploadLimitsLookup>();
// The per-account limits (issue #434 key 15). Its own cache key and its own eviction, for the same
// reason every other lookup here has one: sharing an entry would make an unrelated save evict it.
builder.Services.AddScoped<Odyssey.Core.Finance.IAccountLimitsLookup, Odyssey.Api.SystemSettings.AccountLimitsLookup>();
builder.Services.AddScoped<Odyssey.Core.Finance.IContractLimitsLookup, Odyssey.Api.SystemSettings.ContractLimitsLookup>();
builder.Services.AddScoped<Odyssey.Core.Finance.IPropertyLimitsLookup, Odyssey.Api.SystemSettings.PropertyLimitsLookup>();
builder.Services.AddSingleton<Odyssey.Api.SystemSettings.RequestCapCeilings>();

// Encrypted secret settings (issue #444). The registry is a singleton because its only input is the
// host environment; the protector is a singleton over IDataProtectionProvider; the durability check
// reads KeyManagementOptions, which is fixed once the container is built. Everything that touches a
// DbContext is scoped.
// The registry, protector and reader are shared with Odyssey.Worker (AddSecretSettingsReading); the write
// side below is the API's alone.
builder.Services.AddSecretSettingsReading();
builder.Services.AddSingleton<Odyssey.Api.SystemSettings.IKeyRingDurability,
    Odyssey.Api.SystemSettings.KeyRingDurability>();
builder.Services.AddScoped<Odyssey.Api.SystemSettings.SecretSettingsService>();

builder.Services.AddScoped<ContractService>();
builder.Services.AddScoped<ContractPartyService>();
builder.Services.AddScoped<ContractFileService>();
builder.Services.AddScoped<ContractSummaryService>();
builder.Services.AddScoped<ContractEventService>();

// Journal module (issue #311). The lookups keep the module boundary one-directional in code even though
// finance and journal now share one DbContext. No feature toggle — capability is gated by claims only.
builder.Services.AddScoped<Odyssey.Core.Finance.IContactLookup, Odyssey.Core.Journal.ContactLookup>();
builder.Services.AddScoped<Odyssey.Core.Finance.IContactReferenceGuard, Odyssey.Core.Finance.ContactReferenceGuard>();
builder.Services.AddScoped<Odyssey.Core.Finance.IFileLookup, Odyssey.Core.Finance.FileLookup>();
builder.Services.AddScoped<Odyssey.Core.Journal.JournalEntryService>();
builder.Services.AddScoped<Odyssey.Core.Journal.JournalEntryIcsService>();
builder.Services.AddScoped<Odyssey.Core.Journal.JournalTagService>();
builder.Services.AddScoped<Odyssey.Core.Journal.JournalTaskService>();
builder.Services.AddScoped<Odyssey.Core.Journal.JournalTaskTagService>();
builder.Services.AddScoped<Odyssey.Core.Journal.TaskIcsService>();

// Photos module (issue #321), now part of the merged OdysseyContext; consumes the Finance lookups above and
// reads originals through PhotoOriginalSource for in-process EXIF/IPTC/XMP extraction. IPhotoLookup is the narrow
// read surface the Journal module uses to link library photos. Gated by claims only.
builder.Services.AddSingleton<Odyssey.Core.Journal.IPhotoMetadataExtractor, Odyssey.Core.Journal.PhotoMetadataExtractor>();
builder.Services.AddScoped<Odyssey.Core.Journal.PhotoMetadataService>();
builder.Services.AddScoped<Odyssey.Core.Journal.PhotoService>();
builder.Services.AddScoped<Odyssey.Core.Journal.PhotoTagService>();
builder.Services.AddScoped<Odyssey.Core.Journal.PhotoAlbumService>();
builder.Services.AddScoped<Odyssey.Core.Journal.IPhotoLookup, Odyssey.Core.Journal.PhotoLookup>();

// Books (issue #527), a Library-module feature. Gated by the books.* claims only; IContactBookCredits lets the
// Journal-side contact delete ask about book credits without referencing the Books namespace.
builder.Services.AddScoped<Odyssey.Core.Books.BookService>();
builder.Services.AddScoped<Odyssey.Core.Books.BookTagService>();
builder.Services.AddScoped<Odyssey.Core.Journal.IContactBookCredits, Odyssey.Core.Books.ContactBookCredits>();
// Recipes (issue #525). No feature toggle — gated by the recipes.* claims only; links library photos through
// IPhotoLookup above.
builder.Services.AddScoped<Odyssey.Core.Recipes.RecipeService>();
// AI recipe import (issue #602): the API enqueues, reads and accepts; the worker sends. AddFileAnalysis (below) supplies
// the shared processor settings and transport timeout this graph reads.
Odyssey.Core.Recipes.Import.RecipeImportServiceCollectionExtensions.AddRecipeImport(builder.Services);
builder.Services.AddScoped<Odyssey.Core.Recipes.Import.RecipeImportService>();
builder.Services.AddScoped<Odyssey.Core.Recipes.RecipeTagService>();

// Calendar module (issue #323). No feature toggle — capability is gated by claims only.
builder.Services.AddScoped<Odyssey.Core.Journal.CalendarService>();
builder.Services.AddScoped<Odyssey.Core.Journal.CalendarEventService>();
builder.Services.AddScoped<Odyssey.Core.Journal.RecurrencePatternService>();
builder.Services.AddScoped<Odyssey.Core.Journal.CalendarIcsService>();

// Household locations (issue #350). No feature toggle — gated by the locations.* claims only.
builder.Services.AddScoped<Odyssey.Core.Journal.LocationService>();
builder.Services.AddScoped<Odyssey.Core.Journal.Geocoding.LocationSearchService>();
// A singleton: the dedicated, size-limited search cache and the single-flight table must outlive a request.
builder.Services.AddSingleton<Odyssey.Core.Journal.Geocoding.LocationSearchCache>();
// The two geocoding clients (§3, §7.6, §7.7). Each has a COMPILE-TIME base address that no setting or input
// can change, does not follow redirects, decompresses only gzip/deflate/brotli (the 256 KB response cap in
// GeocodingHttp counts inflated bytes), and has every HttpClient logger removed — the outbound URL carries
// the query, and the default handler logs would write it at Information. No retries and no resilience
// handler: a 3 s budget per provider is enforced in the client, and a miss is a 503.
foreach (var (client, baseAddress) in new[]
{
    (typeof(Odyssey.Core.Journal.Geocoding.KartverketLocationSearch), Odyssey.Core.Journal.Geocoding.KartverketLocationSearch.BaseAddress),
    (typeof(Odyssey.Core.Journal.Geocoding.OpenMeteoLocationSearch), Odyssey.Core.Journal.Geocoding.OpenMeteoLocationSearch.BaseAddress),
})
{
    builder.Services.AddHttpClient(client.Name, http =>
        {
            http.BaseAddress = new Uri(baseAddress);
            // The client's own linked token enforces the 3 s; this is only a backstop.
            http.Timeout = TimeSpan.FromSeconds(10);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Odyssey/1.0 (+https://github.com/centralcmd/odyssey)");
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip
                | System.Net.DecompressionMethods.Deflate
                | System.Net.DecompressionMethods.Brotli,
        })
        .RemoveAllLoggers();
}

builder.Services.AddTransient<Odyssey.Core.Journal.Geocoding.ILocationSearchSource>(sp =>
    new Odyssey.Core.Journal.Geocoding.KartverketLocationSearch(sp.GetRequiredService<IHttpClientFactory>()
        .CreateClient(nameof(Odyssey.Core.Journal.Geocoding.KartverketLocationSearch))));
builder.Services.AddTransient<Odyssey.Core.Journal.Geocoding.ILocationSearchSource>(sp =>
    new Odyssey.Core.Journal.Geocoding.OpenMeteoLocationSearch(sp.GetRequiredService<IHttpClientFactory>()
        .CreateClient(nameof(Odyssey.Core.Journal.Geocoding.OpenMeteoLocationSearch))));

// Weather (issue #348). No feature toggle — gated by the weather.* claims, and nothing is fetched until an
// Admin sets the MET contact. The fetch path is shared with Odyssey.Worker, which runs the schedule; the API
// fetches only on demand and for the Admin refresh.
builder.Services.AddWeatherFetching();
builder.Services.AddScoped<Odyssey.Core.Weather.WeatherReadService>();
builder.Services.AddScoped<Odyssey.Core.Weather.WeatherHistoryReadService>();
builder.Services.AddScoped<Odyssey.Core.Weather.WeatherBatchReadService>();
builder.Services.AddScoped<Odyssey.Core.Weather.WeatherFeedReadService>();
builder.Services.AddScoped<Odyssey.Core.Weather.WeatherPointService>();

// The purge (N2): bulk ExecuteDelete on a real engine, tracked RemoveRange on the EF InMemory provider,
// where ExecuteDelete throws.
if (builder.Configuration.GetValue<bool>("UseInMemoryDatabase") || builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddScoped<Odyssey.Core.Weather.IWeatherHistoryPurger, Odyssey.Core.Weather.TrackedWeatherHistoryPurger>();
}
else
{
    builder.Services.AddScoped<Odyssey.Core.Weather.IWeatherHistoryPurger, Odyssey.Core.Weather.RelationalWeatherHistoryPurger>();
}

// Exchange-rate sync (issue #349). The fetch path is shared with Odyssey.Worker, which executes every run; the
// API reads the provider's list, writes the switches and purges, and only STARTS a manual run.
builder.Services.AddExchangeRateSync();
builder.Services.AddScoped<Odyssey.Core.Finance.ExchangeRateSync.ExchangeRateSyncCurrencyService>();
// Under Testing no worker runs, so run-now executes inline and no test leaves a Running row holding the guard.
if (builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddSingleton<Odyssey.Api.ExchangeRateSync.IExchangeRateSyncDispatcher, Odyssey.Api.ExchangeRateSync.InlineExchangeRateSyncDispatcher>();
}
else
{
    builder.Services.AddSingleton<Odyssey.Api.ExchangeRateSync.IExchangeRateSyncDispatcher, Odyssey.Api.ExchangeRateSync.WorkerExchangeRateSyncDispatcher>();
}

builder.Services.AddSingleton(TimeProvider.System);

// Filesystem object storage (issue #346). Shared with Odyssey.Worker, which runs the maintenance job: the API
// registers NO hosted service for the store (A3.1). Volumes and bindings are deploy-time configuration
// (FileStorage:Volumes / FileStorage:Bindings), verified below before the host listens.
builder.Services.AddFileStorage();
// Photo thumbnails (issue #362): the storage feature, the service the photo paths use. The
// job and the decoder are the worker's alone; nothing here decodes an image.
builder.Services.AddPhotoThumbnails();
// Photo originals (issue #428): the storage feature, the content source every reader uses and the writer.
builder.Services.AddPhotoOriginals();
// Files on the store (issue #448): the finance, journal and contact-avatar areas, the writer every upload uses and the
// content source every download reads through.
builder.Services.AddStoredFiles();
// News reader (issue #470): the NewsArticles storage feature, which every host with volumes binds. The fetching job runs
// in the worker; the API makes no outbound request for news.
builder.Services.AddNewsReader();
builder.Services.AddScoped<Odyssey.Core.Internet.News.Reading.INewsArticleSearch, Odyssey.Core.Internet.News.Reading.NewsArticleSearch>();
builder.Services.AddSingleton<Odyssey.Core.Internet.News.Reading.NewsListCursor>();
builder.Services.AddScoped<Odyssey.Core.Internet.News.Reading.NewsFeedService>();
// A feed's uploaded image (issue #647): upload, remove and the inline read.
builder.Services.AddScoped<Odyssey.Core.Internet.News.CustomImages.NewsFeedCustomImageService>();
builder.Services.AddScoped<Odyssey.Core.Internet.News.Reading.NewsArticleService>();
// Full-article extraction requests (issue #605 §5.4); the worker owns the queue and the runner (AddNewsFeedFetching).
builder.Services.AddScoped<Odyssey.Core.Internet.News.Extraction.NewsArticleExtractionService>();
// AI full-article extraction (issue #605 Phase 2): the API checks and queues; the worker sends. AddFileAnalysis (below)
// supplies the shared processor settings and transport timeout this graph reads.
Odyssey.Core.Internet.News.Extraction.NewsAiExtractionServiceCollectionExtensions.AddNewsAiExtraction(builder.Services);
builder.Services.AddScoped<Odyssey.Core.Internet.News.Extraction.NewsAiExtractionService>();
builder.Services.AddSingleton<Odyssey.Core.Internet.News.Reading.PodcastEpisodeCursor>();
builder.Services.AddScoped<Odyssey.Core.Internet.News.Podcasts.PodcastEpisodeService>();
builder.Services.AddScoped<Odyssey.Core.Internet.News.Reading.NewsTagService>();
builder.Services.AddScoped<Odyssey.Core.Internet.News.Reading.NewsStatusService>();
// OPML import and export (issue #508): the services, and the one-import-at-a-time permit, shared by every request.
builder.Services.AddScoped<Odyssey.Core.Internet.News.Opml.NewsOpmlImportService>();
builder.Services.AddScoped<Odyssey.Core.Internet.News.Opml.NewsOpmlExportService>();
builder.Services.AddSingleton<Odyssey.Api.NewsOpmlImportLimiter>();
builder.Services.AddNewsSearchLimiter(builder.Configuration);
// The manual news run (§5.5 item 27): under Testing no worker runs, so it executes inline, as run-now does for the
// exchange-rate sync.
if (builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddSingleton<Odyssey.Api.News.INewsRunDispatcher, Odyssey.Api.News.InlineNewsRunDispatcher>();
}
else
{
    builder.Services.AddSingleton<Odyssey.Api.News.INewsRunDispatcher, Odyssey.Api.News.WorkerNewsRunDispatcher>();
}

builder.Services.AddScoped<AdminFileExportService>();

// The background-jobs page (issue #409): the run log's read model and the manual run of every job. The recording
// services are registered by each job's own registration above; the API runs no job and no sweep on a timer.
builder.Services.AddScoped<Odyssey.Core.Jobs.BackgroundJobsService>();

// File analysis (issue #444): options, the settings lookup, the prompt template, the API-key handler, the provider's
// typed client with its resilience pipeline, the enqueue service and the queue. ONE registration shared with the
// worker, which performs the transfer — so the redirect, credential and retry posture cannot differ between hosts.
builder.Services.AddFileAnalysis(builder.Configuration);
builder.Services.AddScoped<FileAnalysisService>();

// Data Protection, registered UNCONDITIONALLY (issue #444 §10). Before this it was registered only
// when a keys path was configured, leaving the framework's implicit registration — an ephemeral or
// profile-local key ring — everywhere else. The shared application name keeps keys interchangeable
// across rebuilt containers and, now, across the API and the migrations job.
//
// Persisting to a mounted volume is what stops every redeploy rotating the ring and logging every
// user out; with credentials stored under it, it is also what stops them being lost. That volume is
// therefore SECRET-BEARING — see docs/deployment.md for the backup and incident-response guidance.
var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
var dataProtection = builder.Services.AddDataProtection().SetApplicationName(Odyssey.Core.SystemSettings.DataProtectionKeyRing.ApplicationName);
if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
{
    // A CONFIGURED but unwritable directory fails startup, deliberately. Data Protection's own
    // behaviour there is to fall back to an in-memory ring with a log warning, which is the silent
    // ephemeral failure this feature cannot tolerate. Note the posture split: an UNCONFIGURED path
    // only warns (a bare `dotnet run` and every CI host sit there, and the write-path 503 covers
    // them), while a configured-but-unwritable one is always a misconfiguration whose only silent
    // outcome is data loss.
    DataProtectionKeyDirectory.EnsureWritable(dataProtectionKeysPath);
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));
}

// Behind the reverse proxy (Caddy terminates TLS → client nginx → api over internal HTTP), honor
// X-Forwarded-* so the API sees the original https scheme. Required for Secure auth cookies and
// correct absolute links. The proxy IPs are dynamic within the Docker network, so we can't pin an
// exact address — but they are always private, so trust only the private (RFC 1918 + loopback)
// ranges rather than every source. That keeps a directly-connecting external client from spoofing
// X-Forwarded-For (which would otherwise poison the client IP seen by logging/audit). A deployment
// with a known proxy subnet can override this via ForwardedHeaders:KnownNetworks (CIDR list).
//
// ForwardLimit is the number of proxy hops in front of the API, and production has TWO (issue #244):
// Caddy sets X-Forwarded-For to the client, nginx appends Caddy's address, so the API receives
// `<client>, <caddy>`. The framework default of 1 consumes only the rightmost entry, which made
// Caddy's container IP the RemoteIpAddress of every request — one shared rate-limit partition for
// the whole internet, and Caddy's address on every audit line. The walk still stops at the first
// entry outside KnownNetworks, so a public client cannot push a spoofed entry past a real one; the
// limit only bounds how far a chain of TRUSTED hops is followed. A deployment with a different hop
// count (an extra load balancer, or nginx exposed directly) sets ForwardedHeaders:ForwardLimit.
// The dev compose stack is one such topology (nginx published on loopback, no Caddy), so there a
// local caller's own X-Forwarded-For entry is honoured — accepted, see docs/deployment.md.
//
// ValidateOnStart so a non-positive limit fails at boot naming the key, rather than as a bare
// ArgumentOutOfRangeException out of the options setter on the first request.
builder.Services.AddOptions<ForwardedHeadersOptions>().Configure(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

    var forwardLimit = builder.Configuration.GetValue("ForwardedHeaders:ForwardLimit", 2);
    if (forwardLimit < 1)
    {
        throw new InvalidOperationException(
            $"ForwardedHeaders:ForwardLimit must be at least 1 (the number of proxy hops in front of the API); got {forwardLimit}.");
    }

    options.ForwardLimit = forwardLimit;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();

    var configuredNetworks = builder.Configuration
        .GetSection("ForwardedHeaders:KnownNetworks")
        .Get<string[]>();

    var networks = configuredNetworks is { Length: > 0 }
        ? configuredNetworks
        : ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"];

    foreach (var cidr in networks)
    {
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
    }
}).ValidateOnStart();

var app = builder.Build();

// "Testing" is an in-process test-host name, not a deployment environment (issue #451 Phase 3): four
// places key off it to weaken the app, antiforgery enforcement included. Refuse to serve traffic under
// it rather than letting a self-hoster who typed it meaning "staging" find out later. See
// TestingEnvironmentGuard for why the signal is the server type.
TestingEnvironmentGuard.Validate(
    app.Environment.EnvironmentName,
    app.Services.GetService<Microsoft.AspNetCore.Hosting.Server.IServer>()?.GetType().FullName);

// Accent folding is ICU-backed and silently degrades to nothing under invariant globalization, which
// is the alpine runtime image's default (issue #48 §5). Refuse to serve rather than let contact-alias
// uniqueness disagree with the database's own index — a condition no test tier can reproduce.
GlobalizationGuard.EnsureIcuAvailable();

// Location time zones need a time-zone database, which the alpine image ships only with tzdata (issue #350).
TimeZoneDataGuard.EnsureTimeZoneDataAvailable();

// File storage (issue #346 §3.6): every misconfiguration stops the API here, before Kestrel listens — a wrong
// mount, a lost volume, an unbound feature. The API is the only host that writes a volume's marker, so it is the
// one that initialises an empty volume or adopts one after a database reset. With no volumes configured and
// nothing stored (or on the EF InMemory provider) this is a no-op and the store is simply unavailable.
await app.Services.VerifyFileStorageAsync(FileStorageVerifyMode.Initialize);

// Key-ring diagnostics (issue #444 §10). The DETECTED REPOSITORY TYPE is logged, not the config key:
// the config key is the cause, the repository type is the actual condition, and the durability check
// allow-lists durable types — so an operator diagnosing an unexpected 503 on a secret write needs to
// see what was classified, especially on a deployment persisting keys somewhere the allow-list does
// not yet name.
//
// A secondary signal only. An unconfigured path deliberately does NOT fail startup: a bare
// `dotnet run`, every CI host and any stack that has not adopted the keys volume all sit there, and
// the write-path refusal is what covers them. Failing startup instead would turn a recoverable
// misconfiguration into an outage for every deployment, including ones storing no secrets at all.
{
    var keyRing = app.Services.GetRequiredService<Odyssey.Api.SystemSettings.IKeyRingDurability>();
    if (keyRing.IsDurable)
    {
        app.Logger.LogInformation(
            "Data Protection key ring is persisted by {Repository}.", keyRing.RepositoryTypeName);
    }
    else
    {
        app.Logger.LogWarning(
            "Data Protection has no explicitly configured durable key repository (detected: "
            + "{Repository}). Auth cookies and antiforgery tokens will not survive a restart, and "
            + "writes to encrypted secret settings will be refused with 503. Set "
            + "DataProtection:KeysPath to a durable, writable directory.",
            keyRing.RepositoryTypeName);
    }
}

app.UseForwardedHeaders();

// Liveness probe + running version. The version is stamped from <Version> in
// Directory.Build.props (kept in sync by release-please) into the assembly's
// informational version; we trim the "+<git-sha>" build metadata the SDK appends.
app.MapGet("/healthz", () =>
{
    var informationalVersion = Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    var version = informationalVersion.Split('+', 2)[0];
    return Results.Ok(new { status = "ok", version });
}).AllowAnonymous();

// The whole Identity group is limited, not just the anonymous four: /manage/* is authenticated but
// still cheap to hammer, and one policy over the group leaves no endpoint uncovered as MapIdentityApi
// grows.
var identityApi = app.MapIdentityApi<ApplicationUser>()
    .RequireRateLimiting(IdentityRateLimiting.PolicyName);

// No bearer tokens (issue #245): /login must ask for a cookie and /refresh does not exist.
identityApi.RequireCookieOnlyIdentity();

// The global FallbackPolicy (see AddAuthorization above) requires an authenticated user on any
// endpoint that declares no authorization metadata of its own — which is every endpoint
// MapIdentityApi maps outside /manage. Without this, /login itself would demand a login.
//
// Scoped by route rather than applied to the whole group on purpose: MapIdentityApi puts
// /manage/* behind its own RequireAuthorization, and AllowAnonymous beats it wherever both are
// present. A blanket .AllowAnonymous() here would silently expose /manage/info, /manage/2fa and
// the rest to unauthenticated callers.
identityApi.Add(endpoint =>
{
    if (endpoint is RouteEndpointBuilder route &&
        route.RoutePattern.RawText?.Contains("/manage", StringComparison.OrdinalIgnoreCase) != true)
    {
        endpoint.Metadata.Add(new AllowAnonymousAttribute());
    }
});

// ...and a far tighter one over just /forgotPassword and /resendConfirmationEmail, which put a
// message on the wire on every call. Applied after the group policy on purpose — see the method's
// remarks for why the ordering is what makes it take effect. Whether it actually landed is checked
// at the bottom of this file, against the built endpoints.
identityApi.RequireMailEndpointRateLimiting();

// One structured line per completed password reset (issue #405) — attached to /resetPassword alone,
// not to the group, for the reason spelled out in the method's remarks.
identityApi.LogPasswordResetCompletion(
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PasswordResetLogging)));

// POST /manage/info is closed (issue #246): it changed the sign-in email with no password check and no
// notice to the old address, and its password change skipped lockout accounting. GET /manage/info stays —
// the client resolves its session through it. Both writes have first-party replacements under
// /api/account. Whether the block landed is checked, fail-fast, at the bottom of this file.
identityApi.BlockManageInfoWrites();

// API documentation (issue #569): the OpenAPI document at /openapi/v1.json and the Scalar reference at
// /scalar/v1. On by default in Development, elsewhere only when ApiDocs:Enabled says so — and NEVER in
// Production (issue #451 §1.3): the environment check is the half that cannot be forgotten in an env file.
// ApiDocs:RequireLogin is parsed in every environment, so a malformed value stops the host wherever it was
// written, even where the docs are off.
var apiDocsRequireLogin = ApiDocsConfiguration.ReadRequireLogin(app.Configuration);
ApiDocsConfiguration.WarnOnRetiredKey(
    app.Configuration, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ApiDocsConfiguration)));
if (ApiDocsConfiguration.IsEnabled(app.Environment, app.Configuration))
{
    app.UseApiDocsHeaders();
    app.MapApiDocs(apiDocsRequireLogin);
}

app.UseExceptionHandler(new ExceptionHandlerOptions
{
    ExceptionHandler = GlobalExceptionHandler.HandleAsync
});

// Enable CORS for the configured client origins in all environments. This allows running the
// frontend and backend from Codespaces preview URLs and other dev tooling.
app.UseCors("ClientDevelopment");

if (app.Environment.IsProduction())
{
    // In production, we want to redirect to HTTPS when certificates are configured.
    app.UseHttpsRedirection();
}

// Before authorization, so a refused request on a no-store endpoint carries the header too (issue #602 §5).
app.UseMiddleware<NoStoreMiddleware>();

app.UseAuthentication();
app.UseAuthorization();

// The admin-initiated-reset gate (issue #406 §5.6): while a user's MustChangePassword is set, every
// authenticated endpoint is refused except the five that let them out of it. Placed immediately after
// UseAuthorization so the principal exists, and BEFORE the legal gate on purpose: a forced credential
// change outranks acceptance, and a user with both pending must be able to reach
// POST /api/account/password (which the legal allowlist admits for exactly this reason) rather than being
// bounced between two gates neither of which it can satisfy. Unconditional, including in Testing — no user
// has the flag set by default, so it is inert until an admin triggers a reset.
app.UseMiddleware<PasswordChangeRequiredMiddleware>();

// The legal-acceptance gate (issue #354 §5). Positioned here on purpose: after UseAuthentication so the
// principal (and therefore the pending-acceptance claim) exists, and before UseAntiforgery so a gated
// write is answered with the 451 the client's LegalComplianceHandler keys off rather than an antiforgery
// 400 that tells it nothing. Unconditional, including in Testing — the TestAuthHandler principal never
// carries the claim, so it is a no-op there and the gate's real logic is covered by its own tests.
app.UseMiddleware<LegalComplianceMiddleware>();

// Runs after UseForwardedHeaders so the limiter partitions on the real client IP rather than the
// reverse proxy's, and after routing has selected the endpoint so the policy and mail-endpoint
// metadata are visible. Only the Identity group is limited: everything else carries no policy, and
// the global limiter that adds the mail window resolves to a no-op partition for it.
app.UseRateLimiter();

// Applies the configured, admin-editable per-surface byte cap to the request transport before
// anything (including antiforgery, next) can read the body (issue #343 §5). Unconditional — including
// in Testing — so every test tier exercises the same code path; a no-op for any endpoint not carrying
// ImportSizeLimitMetadata.
app.UseMiddleware<ImportSizeLimitMiddleware>();

app.UseAntiforgery();

// UseAntiforgery defers enforcement: on a missing/invalid token it sets a failed
// IAntiforgeryValidationFeature and continues, expecting the endpoint to react. MVC controllers
// reading a JSON body have nothing that inspects it (the MVC filter that would relies on
// view-features services a Web API doesn't register), so translate a failed validation into a 400
// here before the controller runs.
app.Use(async (context, next) =>
{
    if (context.Features.Get<IAntiforgeryValidationFeature>() is { IsValid: false })
    {
        // Emit the same RFC 7807 application/problem+json shape as every other error path
        // (GlobalExceptionHandler / ControllerProblemExtensions) so clients parse failures uniformly.
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = ReasonPhrases.GetReasonPhrase(StatusCodes.Status400BadRequest),
            Detail = "Invalid or missing antiforgery token.",
        };
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json");
        return;
    }

    await next(context);
});

// Issues an antiforgery request token (and sets the paired secret cookie) for the SPA to echo in
// the X-XSRF-TOKEN header on writes. GET is a safe method, so the endpoint isn't itself validated.
// Reachable at /api/antiforgery/token in dev and (via the nginx /api/ proxy) in the container stack.
app.MapGet("/api/antiforgery/token", (IAntiforgery antiforgery, HttpContext context) =>
{
    var tokens = antiforgery.GetAndStoreTokens(context);
    return Results.Ok(new { token = tokens.RequestToken ?? string.Empty });
}).AllowAnonymous();

// The antiforgery middleware validates only unsafe (POST/PUT/PATCH/DELETE) requests to endpoints
// carrying RequireAntiforgeryToken metadata; safe methods (incl. GETs, so /confirmEmail) pass
// through untouched. Both the MVC controllers and the state-changing Identity minimal-API endpoints
// (/login, /register, /manage/*, ...) are tagged, so the whole write surface is guarded uniformly
// rather than leaving the Identity flows on SameSite-cookie protection alone. The Testing
// environment is exempt so the in-memory API tests, which inject claims and carry no token, keep
// passing — and TestingEnvironmentGuard, above, is what stops that exemption reaching a deployment:
// only an in-process test host is allowed to run under the name.
// Fail closed: require an authenticated user on every controller endpoint by default, so a
// controller action that forgets its [Authorize] attribute can't leak data. Per-action
// [Authorize(Policy = ...)] claim checks still apply on top (policies combine); the Identity
// minimal-API (/login, /register, ...), /healthz and the antiforgery-token endpoint are not
// controllers and are deliberately left anonymous.
if (!app.Environment.IsEnvironment("Testing"))
{
    identityApi.WithMetadata(new RequireAntiforgeryTokenAttribute());
    app.MapControllers()
        .WithMetadata(new RequireAntiforgeryTokenAttribute())
        .RequireAuthorization();
}
else
{
    app.MapControllers().RequireAuthorization();
}

// The startup self-checks over the built endpoint set. Last, so every Map* call and convention above
// has been applied — and materialized once, because enumerating a data source rebuilds its endpoints
// and re-runs every convention on them.
//
// All three are read from the BUILT endpoints rather than from an IEndpointConventionBuilder.Finally
// convention. Two of them used to be, on the assumption that Finally runs after the whole group has
// been walked; RouteEndpointDataSource in fact applies group conventions and then group finally
// conventions per endpoint, so those reports fired against the first endpoint built and logged their
// "route not found" error on every single boot while working correctly. See
// IdentityRateLimiting.ValidateMailEndpointRateLimiting.
var builtEndpoints = ((IEndpointRouteBuilder)app).DataSources
    .SelectMany(source => source.Endpoints)
    .ToArray();

var startupCheckLoggers = app.Services.GetRequiredService<ILoggerFactory>();

// Log-and-degrade: a mail-window or completion-log gap is a degradation, not a hole.
IdentityRateLimiting.ValidateMailEndpointRateLimiting(
    builtEndpoints, startupCheckLoggers.CreateLogger(typeof(IdentityRateLimiting)));
PasswordResetLogging.ValidatePasswordResetLogging(
    builtEndpoints, startupCheckLoggers.CreateLogger(typeof(PasswordResetLogging)));
CookieOnlyIdentityEndpoints.ValidateCookieOnlyIdentity(
    builtEndpoints, startupCheckLoggers.CreateLogger(typeof(CookieOnlyIdentityEndpoints)));

// Fail fast rather than boot into an unrecoverable lockout (issue #406 §5.6): a removed
// [PasswordChangeExempt], or a renamed route on one of the five endpoints that let a gated user out of
// the state, is not a hole — it is a user who can never change their password or sign out.
PasswordChangeExemptRoutes.ValidateExemptEndpoints(builtEndpoints);

// Fail fast too: an unblocked POST /manage/info is a hole, not a degradation (issue #246).
ManageInfoWriteBlock.ValidateBlocked(builtEndpoints);

app.Run();
