using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context.Authorization;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// Issue #728 §1. The fallback policy only demands a signed-in user, so an endpoint with no claim policy is open to
/// every authenticated caller, Guest included. This sweep reads the BUILT endpoint set — controller actions and the
/// minimal-API endpoints (Identity, <c>/healthz</c>, the antiforgery token, the API docs) alike — and fails on any
/// endpoint that carries no permission-claim policy at class or method level and is not on
/// <see cref="ClaimFreeEndpoints"/>. <c>[AllowAnonymous]</c> endpoints count as claim-free: they must be listed too.
/// </summary>
public class ClaimPolicySweepTests(ClaimPolicySweepTests.Host host) : SharedApiHostTests<ClaimPolicySweepTests.Host>(host)
{
    /// <summary>
    /// Every endpoint that is deliberately reachable without a permission claim, with the reason. Controller actions
    /// are keyed <c>Controller.Action</c>; minimal-API endpoints <c>METHOD route</c>. A new entry needs a reason a
    /// reviewer can check: "any signed-in user manages their own account" is one, "it was easier" is not.
    /// </summary>
    private static readonly Dictionary<string, string> ClaimFreeEndpoints = new(StringComparer.Ordinal)
    {
        // ── Effective-limit lookups: the client interpolates the server's real cap instead of copying it ────────
        ["AccountLimitsController.Get"] = "Effective per-account limits, read by roles that hold no settings claim.",
        ["ContractLimitsController.Get"] = "Effective per-contract limits, read by roles that hold no settings claim.",
        ["ImportLimitsController.Get"] = "Effective import caps, read by every import surface whatever the caller's claims.",
        ["PropertyLimitsController.Get"] = "Effective per-property limits, read by roles that hold no settings claim.",
        ["UploadLimitsController.Get"] = "Effective upload cap, read by every upload surface whatever the caller's claims.",
        ["FileAnalysisDisclosureController.Get"] = "The processor disclosure the consent gate must show the user (GDPR Art. 13).",

        // ── The caller's own account ─────────────────────────────────────────────────────────────────────────────
        ["AccountSecurityController.ChangeEmail"] = "Changes the caller's own email; acts only on the signed-in user.",
        ["AccountSecurityController.ChangePassword"] = "Changes the caller's own password; acts only on the signed-in user.",
        ["AccountSecurityController.Logout"] = "Signs the caller's own session out.",
        ["AuthController.GetClaims"] = "Returns the caller's own claims, which the client needs to decide what to show.",
        ["AuthController.GetPermissions"] = "Returns the caller's own permission claims, which the client gates its UI on.",
        ["ProfileController.Get"] = "Reads the caller's own profile (and the must-change-password flag).",
        ["ProfileController.Put"] = "Updates the caller's own profile.",
        ["ProfileController.PostImage"] = "Uploads the caller's own profile picture.",
        ["ProfileController.DeleteImage"] = "Removes the caller's own profile picture.",
        ["GET /manage/info"] = "Identity: reads the caller's own account info.",
        ["POST /manage/info"] = "Identity: the write is refused for everyone by ManageInfoWriteBlock (issue #246).",
        ["POST /manage/2fa"] = "Identity: manages the caller's own two-factor authentication.",

        // ── Legal compliance: must work before the user holds (or after they lose) any claim ─────────────────────
        ["LegalController.GetLicense"] = "Anonymous: the License is shown before sign-in and registration.",
        ["LegalController.GetCurrentTermsOfService"] = "Anonymous: the Terms of Service are shown before sign-in and registration.",
        ["LegalController.GetStatus"] = "The caller's own compliance state, read while their claims are withheld pending acceptance.",
        ["LegalController.Respond"] = "Records the caller's own accept/decline, the step that grants their claims back.",

        // ── Anonymous by design: sign-in and recovery flows, liveness, the CSRF token ────────────────────────────
        ["GET /healthz"] = "Anonymous liveness probe; returns only the status and the version.",
        ["GET /api/antiforgery/token"] = "Anonymous: the SPA needs the CSRF token before it can post /login.",
        ["POST /login"] = "Anonymous: signing in.",
        ["POST /register"] = "Anonymous: self-registration (new accounts await approval).",
        ["POST /forgotPassword"] = "Anonymous: password recovery; rate limited per IdentityRateLimiting.",
        ["POST /resetPassword"] = "Anonymous: password recovery with an emailed token.",
        ["POST /resendConfirmationEmail"] = "Anonymous: email confirmation; rate limited per IdentityRateLimiting.",
        ["GET /confirmEmail"] = "Anonymous: the emailed confirmation link.",
        ["POST /refresh"] = "Anonymous: refused for every caller by CookieOnlyIdentityEndpoints (no bearer tokens, issue #245).",

        // ── API docs: any signed-in user when enabled, never in Production (issue #569) ──────────────────────────
        ["GET /openapi/{documentName}.json"] = "The OpenAPI document; describes routes, not data. Off in Production.",
        ["GET /scalar/{documentName?}"] = "The Scalar reference page. Off in Production.",
        ["GET /scalar/scalar.js"] = "A static Scalar asset. Off in Production.",
        ["GET /scalar/scalar.aspnetcore.js"] = "A static Scalar asset. Off in Production.",
        ["GET /scalar/favicon.svg"] = "A static Scalar asset. Off in Production.",
    };

    private static readonly HashSet<string> ClaimPolicies = new(RolePermissions.AllClaims, StringComparer.Ordinal);

    [Fact]
    public void Every_endpoint_carries_a_claim_policy_or_is_on_the_claim_free_allow_list()
    {
        var endpoints = ClaimFreeEndpointKeys(Factory);

        var unlisted = endpoints.Where(key => !ClaimFreeEndpoints.ContainsKey(key)).OrderBy(key => key, StringComparer.Ordinal).ToList();

        Assert.True(unlisted.Count == 0,
            "These endpoints carry no permission-claim policy, so every signed-in user (Guest included) can reach them. "
            + "Add [Authorize(Policy = PermissionClaims.…)], or — if claim-free by design — list them in "
            + "ClaimPolicySweepTests.ClaimFreeEndpoints with the reason:\n" + string.Join("\n", unlisted));
    }

    /// <summary>
    /// The allow-list only shrinks by being pruned: an entry whose endpoint gained a claim policy, or was removed, is
    /// a stale exemption a later endpoint of the same name would silently inherit.
    /// </summary>
    [Fact]
    public void Every_claim_free_allow_list_entry_names_a_live_claim_free_endpoint()
    {
        var endpoints = ClaimFreeEndpointKeys(Factory).ToHashSet(StringComparer.Ordinal);

        var stale = ClaimFreeEndpoints.Keys.Where(key => !endpoints.Contains(key)).OrderBy(key => key, StringComparer.Ordinal).ToList();

        Assert.True(stale.Count == 0,
            "These ClaimFreeEndpoints entries no longer name a claim-free endpoint (it gained a policy or was removed); "
            + "delete them:\n" + string.Join("\n", stale));
    }

    /// <summary>
    /// The scan set itself: a sweep whose discovery silently empties keeps passing. Every controller action and the
    /// known minimal-API endpoints must be in it.
    /// </summary>
    [Fact]
    public void The_sweep_sees_controller_actions_and_minimal_api_endpoints()
    {
        var all = RouteEndpoints(Factory).ToList();

        Assert.True(all.Count(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is not null) > 300,
            "Expected several hundred controller actions in the endpoint set.");
        Assert.Contains(all, endpoint => endpoint.RoutePattern.RawText == "/healthz");
        Assert.Contains(all, endpoint => endpoint.RoutePattern.RawText == "/login");
        Assert.Contains(all, endpoint => endpoint.RoutePattern.RawText == "/api/antiforgery/token");
        Assert.Contains(all, endpoint => endpoint.RoutePattern.RawText?.StartsWith("/openapi/", StringComparison.Ordinal) == true);
    }

    private static IEnumerable<RouteEndpoint> RouteEndpoints(OdysseyApiFactory factory) =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

    /// <summary>
    /// The detection rule itself, proved on synthetic metadata so a regression in <see cref="IsClaimFree"/> cannot
    /// hide behind an allow-list that happens to match. <c>AuthorizationMiddleware</c> skips every policy when any
    /// <see cref="IAllowAnonymous"/> is present, so a method-level <c>[AllowAnonymous]</c> under a class-level claim
    /// policy is claim-free.
    /// </summary>
    [Fact]
    public void The_detection_treats_allow_anonymous_as_claim_free_even_under_a_claim_policy()
    {
        var claim = RolePermissions.AllClaims.First();

        Assert.False(IsClaimFree(new EndpointMetadataCollection(new AuthorizeAttribute(claim))));
        Assert.True(IsClaimFree(new EndpointMetadataCollection()));
        Assert.True(IsClaimFree(new EndpointMetadataCollection(new AuthorizeAttribute())));
        Assert.True(IsClaimFree(new EndpointMetadataCollection(new AuthorizeAttribute("NotAClaimPolicy"))));
        Assert.True(IsClaimFree(new EndpointMetadataCollection(new AuthorizeAttribute(claim), new AllowAnonymousAttribute())));
        Assert.True(IsClaimFree(new EndpointMetadataCollection(new AllowAnonymousAttribute(), new AuthorizeAttribute(claim))));
    }

    private static bool IsClaimFree(EndpointMetadataCollection metadata) =>
        metadata.GetMetadata<IAllowAnonymous>() is not null
        || !metadata.GetOrderedMetadata<IAuthorizeData>()
            .Any(authorize => authorize.Policy is { } policy && ClaimPolicies.Contains(policy));

    private static List<string> ClaimFreeEndpointKeys(OdysseyApiFactory factory) =>
        RouteEndpoints(factory)
            .Where(endpoint => IsClaimFree(endpoint.Metadata))
            .Select(Key)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static string Key(RouteEndpoint endpoint)
    {
        if (endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action)
        {
            return $"{action.ControllerTypeInfo.Name}.{action.MethodInfo.Name}";
        }

        var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];
        var verb = methods.Count == 0 ? "ANY" : string.Join(",", methods.Order(StringComparer.Ordinal));
        return $"{verb} {endpoint.RoutePattern.RawText}";
    }

    /// <summary>The API docs are switched on so their endpoints are in the sweep too (they are off under Testing by default).</summary>
    public sealed class Host() : OdysseyApiFactory(configuration: new Dictionary<string, string?> { ["ApiDocs:Enabled"] = "true" });
}
