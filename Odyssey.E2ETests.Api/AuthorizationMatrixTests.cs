using System.Net;
using Odyssey.Context.Authorization;
using Odyssey.Dtos.Authorization;
using Odyssey.TestData;
using Xunit;

namespace Odyssey.E2ETests.Api;

/// <summary>
/// Exercises permission enforcement through the REAL login → cookie → authorization-policy path,
/// using the four seeded role users. This is what the in-process faked-auth API tests cannot prove:
/// that a real sign-in bakes the role's permission claims into the cookie and the
/// <c>[Authorize(Policy = …)]</c> gates actually allow/deny accordingly.
/// </summary>
[Collection(ApiStackCollection.Name)]
public class AuthorizationMatrixTests(ApiStackFixture fixture)
{
    // Read-only, permission-gated endpoints and the claim each requires. Read-only keeps the suite
    // safe against the shared seeded database.
    private static readonly (string Endpoint, string RequiredClaim)[] GatedEndpoints =
    [
        ("/api/users", PermissionClaims.UsersRead),       // Admin-only — the clear discriminator.
        ("/api/accounts", PermissionClaims.AccountsRead), // every role has this.
        // The net-worth history (issue #90) folds three claim-gated sources — transactions, account
        // estimates and exchange rates — behind accounts.read alone, and §10.3 accepts that because
        // every role reaching it already holds all three. AuthorizationPolicyTests pins the premise
        // against RoleClaimMap; this pins the gate itself over a real login.
        ("/api/accounts/net-worth-history", PermissionClaims.AccountsRead),
        ("/api/budgets", PermissionClaims.BudgetsRead),   // every role has this.
        // Photos module (issue #321) — Admin/Owner/User hold these, Guest holds none (whole module 403).
        ("/api/photos", PermissionClaims.PhotosRead),
        ("/api/albums", PermissionClaims.PhotoAlbumsRead),
        ("/api/photo-tags", PermissionClaims.PhotoTagsRead),
        // Recipes (issue #525) — every role holds both reads, Guest included.
        ("/api/recipes", PermissionClaims.RecipesRead),
        ("/api/recipe-tags", PermissionClaims.RecipeTagsRead),
        // Admin-only via the dedicated file-analysis.audit claim, granted to the Admin role by
        // RoleClaimSeeder's reconciliation. Exercises that seeding over real login (the injected-claim
        // API tier can't) — Admin → 200, Owner/User/Guest → 403. (#264)
        ("/api/file-analysis/audit", PermissionClaims.FileAnalysisAudit),
        // System settings (issue #349) — Admin-only, reconciled onto the role by RoleClaimSeeder the
        // same way. GET never writes, so it's safe in the strict-200 matrix.
        ("/api/system-settings", PermissionClaims.SystemSettingsRead),
        // Encrypted secret settings (issue #444) — the STATUS endpoint, gated by the same read claim as
        // its plaintext sibling and for the same reason: a write-only caller must not be able to probe
        // the resource. It returns a flat 200 (one entry per registered key, whether or not a value is
        // stored), so it belongs in the strict-200 matrix. The two write endpoints are not here — they
        // are 204-returning mutations, and their claim boundary is covered in Odyssey.Api.Tests.
        ("/api/system-settings/secrets", PermissionClaims.SystemSettingsRead),
        // Exchange-rate sync (issue #349): the three reads the Currencies page makes. Each is a flat 200
        // from the stored state alone — status reads the stored provider list, never Norges Bank.
        ("/api/system-settings/exchange-rate-sync/currencies", PermissionClaims.SystemSettingsRead),
        ("/api/system-settings/exchange-rate-sync/status", PermissionClaims.SystemSettingsRead),
        ("/api/system-settings/exchange-rate-sync/runs", PermissionClaims.SystemSettingsRead),
        // File-volume telemetry (issue #346) — Admin-only through its own claim, reconciled onto the role by
        // RoleClaimSeeder. A flat 200 whether or not volumes are configured ([] when the store is not set up).
        ("/api/file-storage/volumes", PermissionClaims.FileStorageRead),
        // The location map's basemap configuration (issue #370) — locations.read, held by every role, so
        // all four seeded users get 200. An in-memory options read, safe on the shared stack.
        ("/api/map-styles", PermissionClaims.LocationsRead),
        // Instruments and their prices (issue #446) — both reads held by every role.
        ("/api/instruments", PermissionClaims.InstrumentsRead),
        ("/api/instruments/summary", PermissionClaims.InstrumentsRead),
        ("/api/instruments/watchlist?mainCurrency=NOK", PermissionClaims.InstrumentPricesRead),
        ("/api/instruments/history?mainCurrency=NOK", PermissionClaims.InstrumentPricesRead),
        ("/api/instrument-prices", PermissionClaims.InstrumentPricesRead),
        // Price-source administration — system-settings.read, Admin only.
        ("/api/system-settings/instrument-price-sources", PermissionClaims.SystemSettingsRead),
        // The rate a conversion would use (issue #472) — exchange-rates.read, held by every role. A
        // currency to itself is a flat 200 whatever rates the stack holds.
        ("/api/exchange-rates/resolved?from=NOK&to=NOK", PermissionClaims.ExchangeRatesRead),
        // The news reader (issue #470 §7.2): news.read is held by every role; the status is file-storage.read (Admin).
        // Each is a database-only flat 200 on the shared stack.
        ("/api/news-feeds", PermissionClaims.NewsRead),
        ("/api/news-feeds/catalogue", PermissionClaims.NewsRead),
        ("/api/news-feeds/unread-counts", PermissionClaims.NewsRead),
        ("/api/news-articles?limit=1", PermissionClaims.NewsRead),
        ("/api/news-tags", PermissionClaims.NewsRead),
        ("/api/news-status", PermissionClaims.FileStorageRead),
        // The OPML export (issue #508 §5.1): every fetch URL, so news-feeds.update (Admin and Owner). A read-only 200.
        ("/api/news-feeds/opml", PermissionClaims.NewsFeedsUpdate),
        // Podcasts (issue #556 §7.2): the episode list is news.read, a database-only 200.
        ("/api/podcast-episodes?limit=1", PermissionClaims.NewsRead),
    ];

    // Read-gated endpoints whose authorized result is NOT a flat 200 — they 404 on a random id (or 503
    // when their feature is off), so they can't join the strict-200 GatedEndpoints matrix above. We
    // assert the claim BOUNDARY only: lacking the claim → 403; holding it → past authorization
    // (anything but 401/403). Proves the new resumable-reviews read endpoint enforces file-analysis.read
    // over real login → cookie → policy, which the injected-claim API tier can't. (#267)
    private static readonly (string Endpoint, string RequiredClaim)[] ReadBoundaryEndpoints =
    [
        ($"/api/accounts/{Guid.NewGuid()}/files/analysis/resumable", PermissionClaims.FileAnalysisRead),
        // Issue #472: 200 or 404 depending on the seeded rates, so the boundary only.
        ("/api/exchange-rates/latest?from=NOK&to=USD", PermissionClaims.ExchangeRatesRead),
        ("/api/exchange-rates/resolved?from=USD&to=EUR", PermissionClaims.ExchangeRatesRead),
        // Issue #470: a random id is a 404 once authorized.
        ($"/api/news-feeds/{Guid.NewGuid()}", PermissionClaims.NewsRead),
        ($"/api/news-articles/{Guid.NewGuid()}", PermissionClaims.NewsRead),
        // Issue #556: a random episode or artwork id is a 404 once authorized.
        ($"/api/podcast-episodes/{Guid.NewGuid()}", PermissionClaims.NewsRead),
        ($"/api/podcast-episodes/{Guid.NewGuid()}/audio/content", PermissionClaims.NewsRead),
        ($"/api/podcast-artwork/{Guid.NewGuid()}/content", PermissionClaims.NewsRead),
        // Issue #525: a random recipe id is a 404 once authorized.
        ($"/api/recipes/{Guid.NewGuid()}", PermissionClaims.RecipesRead),
    ];

    // Write-gated endpoints and the write claim each requires. Probed with DELETE against a random,
    // non-existent id so the call is non-mutating against the shared seeded database: a role lacking the
    // claim is stopped at authorization (403) before the handler runs; a role holding it gets past
    // authorization to a not-found / no-op result (anything but 401/403). This closes the real-cookie
    // write-permission gap the read-only matrix above leaves open (#240 M3).
    private static readonly (string Endpoint, string RequiredClaim)[] WriteGatedEndpoints =
    [
        ($"/api/accounts/{Guid.NewGuid()}", PermissionClaims.AccountsDelete),
        ($"/api/contracts/{Guid.NewGuid()}", PermissionClaims.ContractsDelete),
        ($"/api/transactions/{Guid.NewGuid()}", PermissionClaims.TransactionsDelete),
        ($"/api/transaction-tags/{Guid.NewGuid()}", PermissionClaims.TransactionTagsDelete),
        ($"/api/contacts/{Guid.NewGuid()}", PermissionClaims.ContactsDelete),
        // Contact child collections (issue #325) are written under contacts.update (issue #287 M3); probe
        // each DELETE so the sub-resource routes are pinned in the matrix, not just the base resource.
        ($"/api/contacts/{Guid.NewGuid()}/addresses/{Guid.NewGuid()}", PermissionClaims.ContactsUpdate),
        ($"/api/contacts/{Guid.NewGuid()}/emails/{Guid.NewGuid()}", PermissionClaims.ContactsUpdate),
        ($"/api/contacts/{Guid.NewGuid()}/phones/{Guid.NewGuid()}", PermissionClaims.ContactsUpdate),
        ($"/api/exchange-rates/{Guid.NewGuid()}", PermissionClaims.ExchangeRatesDelete),
        ($"/api/photos/{Guid.NewGuid()}", PermissionClaims.PhotosDelete),
        ($"/api/albums/{Guid.NewGuid()}", PermissionClaims.PhotoAlbumsDelete),
        ($"/api/photo-tags/{Guid.NewGuid()}", PermissionClaims.PhotoTagsDelete),
        // Recipes (issue #525): Admin/Owner/User delete; Guest holds no recipe write claim.
        ($"/api/recipes/{Guid.NewGuid()}", PermissionClaims.RecipesDelete),
        ($"/api/recipe-tags/{Guid.NewGuid()}", PermissionClaims.RecipeTagsDelete),
        ($"/api/users/{Guid.NewGuid()}", PermissionClaims.UsersDelete), // Admin-only discriminator.
        ($"/api/instruments/{Guid.NewGuid()}", PermissionClaims.InstrumentsDelete),
        ($"/api/instrument-prices/{Guid.NewGuid()}", PermissionClaims.InstrumentPricesDelete),
        // The news reader (issue #470 §7.2): Admin/Owner manage feeds and tags; Guest holds no news write claim.
        ($"/api/news-feeds/{Guid.NewGuid()}", PermissionClaims.NewsFeedsDelete),
        ($"/api/news-tags/{Guid.NewGuid()}", PermissionClaims.NewsTagsDelete),
        ($"/api/news-articles/{Guid.NewGuid()}/tags/{Guid.NewGuid()}", PermissionClaims.NewsUpdate),
        // Podcasts (issue #556 §7.2): removing stored audio is podcast-audio.delete — Admin, Owner and User, not Guest.
        ($"/api/podcast-episodes/{Guid.NewGuid()}/audio", PermissionClaims.PodcastAudioDelete),
    ];

    // Write endpoints stacking two [Authorize] policies: a role must hold EVERY claim, so one holding
    // only one of them is the case worth pinning. Probed the same non-mutating way, against a currency
    // code that does not exist. The sync's other writes — PUT a currency, POST runs, POST status/refresh —
    // start work or call Norges Bank, so they stay in Odyssey.Api.Tests rather than on the shared stack.
    private static readonly (string Endpoint, string[] RequiredClaims)[] MultiClaimWriteEndpoints =
    [
        ("/api/system-settings/exchange-rate-sync/currencies/ZZZ/rates",
            [PermissionClaims.SystemSettingsUpdate, PermissionClaims.ExchangeRatesDelete]),
    ];

    // Write endpoints that take a POST and no body, probed against a random id so the call is non-mutating: a role
    // holding the claim gets past authorization to a 404, one lacking it a 403 before the handler runs.
    private static readonly (string Endpoint, string RequiredClaim)[] PostGatedEndpoints =
    [
        // Podcasts (issue #556 §7.2): a server download is podcast-audio.create — Admin, Owner and User, not Guest.
        ($"/api/podcast-episodes/{Guid.NewGuid()}/audio", PermissionClaims.PodcastAudioCreate),
    ];

    private static IEnumerable<(string Endpoint, string[] RequiredClaims)> AllWriteGatedEndpoints =>
        WriteGatedEndpoints.Select(e => (e.Endpoint, new[] { e.RequiredClaim })).Concat(MultiClaimWriteEndpoints);

    [SkippableFact]
    public async Task Unauthenticated_requests_are_challenged_with_401()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);

        using var client = fixture.CreateAnonymousClient();

        foreach (var (endpoint, _) in GatedEndpoints)
        {
            var response = await client.GetAsync(endpoint);
            Assert.True(
                response.StatusCode == HttpStatusCode.Unauthorized,
                $"Anonymous GET {endpoint}: expected 401, got {(int)response.StatusCode} {response.StatusCode}.");
        }

        foreach (var (endpoint, _) in AllWriteGatedEndpoints)
        {
            var response = await client.DeleteAsync(endpoint);
            Assert.True(
                response.StatusCode == HttpStatusCode.Unauthorized,
                $"Anonymous DELETE {endpoint}: expected 401, got {(int)response.StatusCode} {response.StatusCode}.");
        }

        foreach (var (endpoint, _) in ReadBoundaryEndpoints)
        {
            var response = await client.GetAsync(endpoint);
            Assert.True(
                response.StatusCode == HttpStatusCode.Unauthorized,
                $"Anonymous GET {endpoint}: expected 401, got {(int)response.StatusCode} {response.StatusCode}.");
        }
    }

    [SkippableFact]
    public async Task Each_role_clears_or_is_denied_read_boundary_endpoints_per_its_real_claims()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);

        foreach (var user in DemoUsers.All)
        {
            var client = await fixture.CreateAuthenticatedClientAsync(user.Email, user.Password);
            var claims = ClaimsForRole(user.Role);

            foreach (var (endpoint, requiredClaim) in ReadBoundaryEndpoints)
            {
                var response = await client.GetAsync(endpoint);

                if (claims.Contains(requiredClaim))
                {
                    // Holds the claim: must clear authorization. The id is random and the result varies
                    // (404 not-found, or 503 if the feature is off) — only that it's neither 401 nor 403.
                    Assert.True(
                        response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden),
                        $"{user.Role} GET {endpoint} (has '{requiredClaim}'): expected to pass authorization, " +
                        $"got {(int)response.StatusCode} {response.StatusCode}.");
                }
                else
                {
                    Assert.True(
                        response.StatusCode == HttpStatusCode.Forbidden,
                        $"{user.Role} GET {endpoint} (lacks '{requiredClaim}'): expected 403 Forbidden, " +
                        $"got {(int)response.StatusCode} {response.StatusCode}.");
                }
            }
        }
    }

    [SkippableFact]
    public async Task Each_role_is_allowed_or_forbidden_per_its_real_claims()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);

        foreach (var user in DemoUsers.All)
        {
            var client = await fixture.CreateAuthenticatedClientAsync(user.Email, user.Password);
            var claims = ClaimsForRole(user.Role);

            foreach (var (endpoint, requiredClaim) in GatedEndpoints)
            {
                var response = await client.GetAsync(endpoint);
                var expected = claims.Contains(requiredClaim) ? HttpStatusCode.OK : HttpStatusCode.Forbidden;

                Assert.True(
                    response.StatusCode == expected,
                    $"{user.Role} GET {endpoint} (needs '{requiredClaim}'): expected {(int)expected} {expected}, " +
                    $"got {(int)response.StatusCode} {response.StatusCode}.");
            }
        }
    }

    [SkippableFact]
    public async Task Each_role_is_allowed_or_forbidden_on_writes_per_its_real_claims()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);

        foreach (var user in DemoUsers.All)
        {
            var client = await fixture.CreateAuthenticatedClientAsync(user.Email, user.Password);
            var claims = ClaimsForRole(user.Role);

            foreach (var (endpoint, requiredClaims) in AllWriteGatedEndpoints)
            {
                var requiredClaim = string.Join("' + '", requiredClaims);
                if (requiredClaims.All(claims.Contains))
                {
                    // Authorized: send a valid antiforgery token so the write clears the antiforgery
                    // gate and actually reaches the handler. The target id is random, so the exact
                    // result varies (404 / 204 no-op) — only that it is neither 401 nor 403 matters.
                    // A tokenless DELETE would short-circuit at the antiforgery 400 and never exercise
                    // authorization at all, hiding a regression.
                    var response = await fixture.DeleteWithAntiforgeryAsync(client, endpoint);
                    Assert.True(
                        response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden),
                        $"{user.Role} DELETE {endpoint} (has '{requiredClaim}'): expected to pass authorization, " +
                        $"got {(int)response.StatusCode} {response.StatusCode}.");
                }
                else
                {
                    // Lacking the claim: authorization runs before antiforgery, so the request is
                    // forbidden (403) before any token check — this branch stays intentionally
                    // tokenless to assert that pre-antiforgery authorization denial.
                    var response = await client.DeleteAsync(endpoint);
                    Assert.True(
                        response.StatusCode == HttpStatusCode.Forbidden,
                        $"{user.Role} DELETE {endpoint} (lacks '{requiredClaim}'): expected 403 Forbidden, " +
                        $"got {(int)response.StatusCode} {response.StatusCode}.");
                }
            }
        }
    }

    [SkippableFact]
    public async Task Each_role_is_allowed_or_forbidden_on_post_writes_per_its_real_claims()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        foreach (var user in DemoUsers.All)
        {
            var client = await fixture.CreateAuthenticatedClientAsync(user.Email, user.Password);
            var claims = ClaimsForRole(user.Role);
            foreach (var (endpoint, requiredClaim) in PostGatedEndpoints)
            {
                var response = await fixture.PostWithAntiforgeryAsync(client, endpoint, new { });
                if (claims.Contains(requiredClaim))
                {
                    Assert.True(
                        response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden),
                        $"{user.Role} POST {endpoint} (has '{requiredClaim}'): expected to pass authorization, got {(int)response.StatusCode}.");
                }
                else
                {
                    Assert.True(
                        response.StatusCode == HttpStatusCode.Forbidden,
                        $"{user.Role} POST {endpoint} (lacks '{requiredClaim}'): expected 403 Forbidden, got {(int)response.StatusCode}.");
                }
            }
        }
    }

    private static string[] ClaimsForRole(string role) => role switch
    {
        RoleDefinitions.Admin => RolePermissions.AdminClaims,
        RoleDefinitions.Owner => RolePermissions.OwnerClaims,
        RoleDefinitions.User => RolePermissions.UserClaims,
        RoleDefinitions.Guest => RolePermissions.GuestClaims,
        _ => throw new InvalidOperationException($"Unknown demo role '{role}'."),
    };
}
