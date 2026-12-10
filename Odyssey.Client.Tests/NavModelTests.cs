using Odyssey.Dtos.Authorization;
using Odyssey.Client.Layout;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Unit coverage for <see cref="NavModel"/> — the pure (non-Blazor) navigation registry behind the
/// module rail / switcher / command palette (PR #299): active-route matching (case-insensitive, root
/// and prefix boundaries, external pages), module resolution + fallback, permission gating, and
/// query/fragment normalisation.
/// </summary>
public class NavModelTests
{
    private static NavPage Page(string key) =>
        NavModel.All.SelectMany(m => m.Groups).SelectMany(g => g.Items).First(p => p.Key == key);

    private static NavModule Module(string key) => NavModel.All.First(m => m.Key == key);

    private static readonly Func<NavPage, bool> Admin = _ => true;
    // A non-admin sees only ungated pages (claim == null).
    private static readonly Func<NavPage, bool> NonAdmin = p => p.Claim is null;

    // ── IsActive ────────────────────────────────────────────────────────────────
    [Fact]
    public void IsActive_exact_match() => Assert.True(NavModel.IsActive(Page("accounts"), "accounts"));

    [Fact]
    public void IsActive_is_case_insensitive() =>
        // Blazor routing is case-insensitive; /Accounts must still highlight Accounts (regression guard).
        Assert.True(NavModel.IsActive(Page("accounts"), "Accounts"));

    [Fact]
    public void IsActive_matches_sub_path_prefix() =>
        Assert.True(NavModel.IsActive(Page("accounts"), "accounts/42"));

    [Fact]
    public void IsActive_does_not_match_sibling_with_shared_prefix() =>
        // The "/" boundary: "accounts" must not light up for "accounts-archive".
        Assert.False(NavModel.IsActive(Page("accounts"), "accounts-archive"));

    [Fact]
    public void IsActive_a_dashboard_owns_its_own_route_only()
    {
        Assert.True(NavModel.IsActive(Page("finance-dashboard"), "finance/dashboard"));
        Assert.False(NavModel.IsActive(Page("finance-dashboard"), ""));
        Assert.False(NavModel.IsActive(Page("finance-dashboard"), "journal/dashboard"));
    }

    /// <summary>"journal/dashboard" sits under the Journal page's "journal" route; only the dashboard may light up.</summary>
    [Theory]
    [InlineData("journal/dashboard", "journal-dashboard")]
    [InlineData("JOURNAL/Dashboard", "journal-dashboard")]
    [InlineData("journal/42", "journal")]
    public void IsActive_a_route_another_page_owns_outright_lights_only_that_page(string relative, string expected) =>
        Assert.Equal([expected], NavModel.All.SelectMany(m => m.Groups).SelectMany(g => g.Items)
            .Where(p => NavModel.IsActive(p, relative)).Select(p => p.Key));

    [Fact]
    public void IsActive_external_page_is_never_active() =>
        Assert.False(NavModel.IsActive(Page("about"), Page("about").Href));

    // ── ModuleOf ────────────────────────────────────────────────────────────────
    [Theory]
    [InlineData("contracts", "finance")]
    // Contacts was relocated from its standalone module into the Journal module (design-system app shell).
    [InlineData("contacts", "journal")]
    [InlineData("account", "user")]
    [InlineData("settings", "system")]
    // The photo library lives under the Journal module (design-system app shell).
    [InlineData("photos", "journal")]
    [InlineData("albums", "journal")]
    [InlineData("photo-tags", "journal")]
    // The Library module (issue #526): Recipes and Recipe Tags.
    [InlineData("recipes", "library")]
    [InlineData("recipe-tags", "library")]
    // Every content module opens on its own dashboard; "/" (no page of its own) resolves to Journal, where it lands.
    [InlineData("finance/dashboard", "finance")]
    [InlineData("journal/dashboard", "journal")]
    [InlineData("library/dashboard", "library")]
    [InlineData("weather-points", "journal")]
    [InlineData("news", "library")]
    [InlineData("", "journal")]
    public void ModuleOf_resolves_owning_module(string relative, string expectedModuleKey) =>
        Assert.Equal(expectedModuleKey, NavModel.ModuleOf(relative).Key);

    [Fact]
    public void ModuleOf_unknown_route_falls_back_to_the_journal_module() =>
        Assert.Equal(NavModel.HomeModuleKey, NavModel.ModuleOf("nope-not-a-route").Key);

    /// <summary>
    /// There is no Dashboard module and no Internet module (design system, docs/components-dashboards.md): Finance,
    /// Journal and Library each open on their own dashboard, the first page of the rail, in a group of its own.
    /// </summary>
    [Fact]
    public void The_modules_are_finance_journal_library_user_system_and_each_content_module_opens_on_its_dashboard()
    {
        Assert.Equal(["finance", "journal", "library", "user", "system"], NavModel.All.Select(m => m.Key));
        foreach (var key in new[] { "finance", "journal", "library" })
        {
            var first = NavModel.All.Single(m => m.Key == key).Groups[0];
            Assert.Null(first.Label);
            var page = Assert.Single(first.Items);
            Assert.Equal(($"{key}-dashboard", "Dashboard", "space_dashboard", $"{key}/dashboard", (string?)null),
                (page.Key, page.Label, page.Icon, page.Href, page.Claim));
        }

        Assert.Equal("journal/dashboard", NavModel.HomeHref);
    }

    // ── NormalizePath ────────────────────────────────────────────────────────────
    [Theory]
    [InlineData("accounts", "accounts")]
    [InlineData("accounts?tab=1", "accounts")]
    [InlineData("accounts#section", "accounts")]
    [InlineData("accounts/42?x=1#y", "accounts/42")]
    [InlineData("", "")]
    public void NormalizePath_strips_query_and_fragment(string input, string expected) =>
        Assert.Equal(expected, NavModel.NormalizePath(input));

    [Fact]
    public void NormalizePath_then_IsActive_ignores_query() =>
        Assert.True(NavModel.IsActive(Page("accounts"), NavModel.NormalizePath("accounts?filter=open")));

    // ── Permission gating ────────────────────────────────────────────────────────
    [Fact]
    public void VisibleItems_system_shows_only_about_to_non_admin()
    {
        var visible = NavModel.VisibleItems(Module("system"), NonAdmin);
        Assert.Equal(new[] { "about" }, visible.Select(p => p.Key).ToArray());
    }

    [Fact]
    public void VisibleItems_system_shows_all_to_admin() =>
        Assert.Equal(9, NavModel.VisibleItems(Module("system"), Admin).Count);

    /// <summary>
    /// Files (files.read) lives in the System module, before Settings, not in Finance (design system, AppShell.jsx).
    /// </summary>
    [Fact]
    public void Files_sits_in_system_before_settings()
    {
        Assert.Equal("system", NavModel.ModuleOf("files").Key);
        Assert.DoesNotContain(Module("finance").Groups.SelectMany(g => g.Items), p => p.Key == "files");
        Assert.DoesNotContain("Documents", Module("finance").Groups.Select(g => g.Label));
        Assert.Equal(
            ["users", "roles", "analysis-log", "background-jobs", "background-job-runs", "legal-documents", "files", "settings", "about"],
            NavModel.VisibleItems(Module("system"), Admin).Select(p => p.Key));
        var files = Page("files");
        Assert.Equal(("Files", "folder", "files", PermissionClaims.FilesRead), (files.Label, files.Icon, files.Href, files.Claim));
        // A reader holding only files.read sees System for Files and About.
        Assert.Equal(["files", "about"],
            NavModel.VisibleItems(Module("system"), p => p.Claim is null || p.Claim == PermissionClaims.FilesRead).Select(p => p.Key));
    }

    /// <summary>Background jobs (issue #351) is read under the claim that gates the jobs' settings.</summary>
    [Fact]
    public void BackgroundJobs_isGatedBySystemSettingsRead() =>
        Assert.Equal(
            PermissionClaims.SystemSettingsRead,
            NavModel.VisibleItems(Module("system"), Admin).Single(p => p.Key == "background-jobs").Claim);

    /// <summary>The run history, its own page after Background jobs (design system), is read under the same claim.</summary>
    [Fact]
    public void BackgroundJobRuns_followsBackgroundJobsUnderTheSameClaim()
    {
        var page = Page("background-job-runs");
        Assert.Equal(("Background jobs run history", "history", "background-job-runs", PermissionClaims.SystemSettingsRead),
            (page.Label, page.Icon, page.Href, page.Claim));
        var keys = NavModel.VisibleItems(Module("system"), Admin).Select(p => p.Key).ToList();
        Assert.Equal(keys.IndexOf("background-jobs") + 1, keys.IndexOf("background-job-runs"));
    }

    /// <summary>
    /// The Terms of Service authoring surface (issue #354) is gated by <c>users.manage</c> — the same
    /// claim as the version-management endpoints it calls — not by the <c>system-settings.read</c> that
    /// gates the Settings entry beside it.
    /// </summary>
    [Fact]
    public void LegalDocuments_isGatedByUsersManage() =>
        Assert.Equal(
            PermissionClaims.UsersManage,
            NavModel.VisibleItems(Module("system"), Admin).Single(p => p.Key == "legal-documents").Claim);

    [Fact]
    public void VisibleGroups_drops_a_fully_gated_group()
    {
        // Finance "Commitments" (tax/contracts) is entirely claim-gated → a non-admin sees
        // only the Money + Reference groups.
        var groups = NavModel.VisibleGroups(Module("finance"), NonAdmin);
        Assert.DoesNotContain("Commitments", groups.Select(g => g.Label));
        Assert.Contains("Money", groups.Select(g => g.Label));
        Assert.Contains("Reference", groups.Select(g => g.Label));
    }

    /// <summary>Contracts leads the Commitments group, ahead of Tax Statements (design-system AppShell).</summary>
    [Fact]
    public void Commitments_lists_contracts_before_tax_statements() =>
        Assert.Equal(
            ["contracts", "tax-statements"],
            NavModel.VisibleGroups(Module("finance"), Admin).Single(g => g.Label == "Commitments").Items.Select(p => p.Key));

    [Fact]
    public void Contacts_page_is_gated_by_ContactsRead()
        // Contacts was relocated into the Journal module and gated to mirror ContactsCard's
        // [Authorize(Policy = ContactsRead)]. Pin the claim directly (not just via the "Journal is
        // fully gated" invariant) so a future ungating is caught as an explicit intent regression.
        => Assert.Equal(PermissionClaims.ContactsRead, Page("contacts").Claim);

    [Fact]
    public void AllVisiblePages_respects_gate_and_tags_owning_module()
    {
        var adminKeys = NavModel.AllVisiblePages(Admin).Select(h => h.Page.Key).ToList();
        var nonAdminKeys = NavModel.AllVisiblePages(NonAdmin).Select(h => h.Page.Key).ToList();

        Assert.Contains("contracts", adminKeys);
        Assert.DoesNotContain("contracts", nonAdminKeys);     // contracts.read gated
        Assert.DoesNotContain("users", nonAdminKeys);         // users.read gated
        Assert.Contains("accounts", nonAdminKeys);            // ungated

        var accounts = NavModel.AllVisiblePages(Admin).First(h => h.Page.Key == "accounts");
        Assert.Equal("finance", accounts.ModuleKey);
    }

    // ── VisibleModules (issue #311 FE #1: drop zero-visible-page modules) ─────────
    [Fact]
    public void VisibleModules_admin_sees_every_module() =>
        Assert.Equal(NavModel.All.Count, NavModel.VisibleModules(Admin).Count);

    [Fact]
    public void VisibleModules_keeps_a_content_module_for_its_dashboard_alone()
    {
        var keys = NavModel.VisibleModules(NonAdmin).Select(m => m.Key).ToList();

        // Every other Journal page is claim-gated, but the dashboard is not (sign-in lands there), so a user holding
        // none of those claims still sees the Journal module, with the dashboard as its one page.
        Assert.Contains("journal", keys);
        Assert.Equal(["journal-dashboard"],
            NavModel.AllVisiblePages(NonAdmin).Where(h => h.ModuleKey == "journal").Select(h => h.Page.Key));
        Assert.Contains("finance", keys);
    }

    /// <summary>
    /// The dashboards carry no claim (the design: a dashboard drops the widgets the reader lacks the claim for and still
    /// shows its header), so a reader holding no claim at all still sees Finance, Journal and Library; Journal and
    /// Library then hold their dashboard alone. The old rule that a module with no readable page disappears no longer hides a content module.
    /// </summary>
    [Fact]
    public void VisibleModules_with_no_claim_keeps_each_content_module_with_its_dashboard_alone()
    {
        static bool NoClaims(NavPage page) => page.Claim is null;

        Assert.Equal(["finance", "journal", "library", "user", "system"], NavModel.VisibleModules(NoClaims).Select(m => m.Key));
        // Finance also has ungated pages (Accounts, Transactions…); Journal and Library have only their dashboards.
        foreach (var key in new[] { "journal", "library" })
        {
            Assert.Equal([$"{key}-dashboard"],
                NavModel.AllVisiblePages(NoClaims).Where(h => h.ModuleKey == key).Select(h => h.Page.Key));
        }
    }

    // ── Instruments (issue #452 §3.1) ────────────────────────────────────────────
    /// <summary>
    /// Both instrument pages sit under Finance → Reference straight after Exchange rates, each gated by the
    /// claim on its page's <c>[Authorize]</c>: the list by <c>instruments.read</c>, the prices by
    /// <c>instrument-prices.read</c>.
    /// </summary>
    [Fact]
    public void Instrument_pages_follow_exchange_rates_under_reference()
    {
        var reference = NavModel.All.Single(m => m.Key == "finance").Groups.Single(g => g.Label == "Reference").Items
            .Select(p => p.Key).ToList();
        var at = reference.IndexOf("exchange-rates");

        Assert.Equal(["instruments", "instrument-prices"], reference.Skip(at + 1).Take(2));
    }

    [Theory]
    [InlineData("instruments", "Instruments", "candlestick_chart", "instruments", PermissionClaims.InstrumentsRead)]
    [InlineData("instrument-prices", "Instrument prices", "query_stats", "instrument-prices", PermissionClaims.InstrumentPricesRead)]
    public void Instrument_pages_are_claim_gated(string key, string label, string icon, string href, string claim)
    {
        var page = Page(key);
        Assert.Equal((label, icon, href, claim), (page.Label, page.Icon, page.Href, page.Claim));
        Assert.DoesNotContain(key, NavModel.AllVisiblePages(NonAdmin).Select(h => h.Page.Key));
    }

    /// <summary>"instruments" must not light up on "/instrument-prices", nor the reverse.</summary>
    [Fact]
    public void Instrument_routes_do_not_cross_highlight()
    {
        Assert.False(NavModel.IsActive(Page("instruments"), "instrument-prices"));
        Assert.False(NavModel.IsActive(Page("instrument-prices"), "instruments"));
        Assert.True(NavModel.IsActive(Page("instrument-prices"), NavModel.NormalizePath("instrument-prices?instrument=1")));
    }
}
