using System.Reflection;
using Odyssey.Context.Authorization;
using Odyssey.Dtos.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Api.Tests;

[Trait("Category", "SourceLint")]
public class AuthorizationPolicyTests
{
    /// <summary>
    /// Every role and the claims it holds, read from <see cref="RolePermissions.RoleClaimMap"/> — the
    /// single enumeration (issue #90 G9). Never a literal list of the four shipped roles: a guard that
    /// names its own roles cannot see a fifth one, so it keeps passing while the conclusion it exists
    /// to protect quietly stops holding.
    /// </summary>
    private static (string Role, string[] Claims)[] MappedRoles() =>
        RolePermissions.RoleClaimMap.Select(role => (role.RoleName, role.Claims)).ToArray();

    /// <summary>Every claim constant, discovered the same way the Blazor client discovers them.</summary>
    private static IEnumerable<string> DeclaredClaims() =>
        typeof(PermissionClaims)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && !field.IsInitOnly
                            && field.FieldType == typeof(string)
                            && field.Name != nameof(PermissionClaims.Type))
            .Select(field => (string)field.GetRawConstantValue()!);

    /// <summary>
    /// Guards the one way the claim vocabulary can still silently break now that it has a single
    /// definition: declaring a constant but forgetting to add it to <see cref="RolePermissions.AllClaims"/>.
    /// No role would then hold it — Admin included — so every endpoint gated on it 403s for everyone,
    /// with nothing at compile time to catch it.
    /// </summary>
    [Fact]
    public void Every_declared_permission_claim_is_granted_by_AllClaims()
    {
        var missing = DeclaredClaims().Except(RolePermissions.AllClaims).OrderBy(claim => claim, StringComparer.Ordinal);

        Assert.True(!missing.Any(),
            $"Declared in PermissionClaims but absent from RolePermissions.AllClaims: {string.Join(", ", missing)}");
    }

    /// <summary>The reverse: a role must not grant a claim that no longer exists in the vocabulary.</summary>
    [Fact]
    public void Every_role_claim_is_a_declared_permission_claim()
    {
        var declared = DeclaredClaims().ToHashSet(StringComparer.Ordinal);
        var roles = new (string Role, string[] Claims)[] { (nameof(RolePermissions.AllClaims), RolePermissions.AllClaims) }
            .Concat(MappedRoles())
            .ToArray();

        foreach (var (role, claims) in roles)
        {
            var unknown = claims.Where(claim => !declared.Contains(claim)).ToArray();
            Assert.True(unknown.Length == 0, $"{role} grants undeclared claim(s): {string.Join(", ", unknown)}");
        }
    }

    /// <summary>
    /// The claim values are the wire contract: they are persisted in <c>AspNetRoleClaims</c> by
    /// migrations and baked into issued auth cookies, so renaming one silently de-authorizes existing
    /// users and rows. Pins the count so a drive-by rename or deletion has to be deliberate.
    /// 102 before the standalone subscriptions feature was removed, taking its four
    /// <c>subscriptions.*</c> claims with it, and 98 before the standalone insurance-policy feature
    /// went the same way with its four <c>insurance.*</c> claims, and 94 before issue #190 moved
    /// account terms onto contracts and deleted the account-term read/write claim pair. 98 once issue
    /// #167 added the six <c>properties.*</c> claims. 101 once issue #350 added <c>locations.read</c>,
    /// <c>.create</c> and <c>.update</c> (deliberately no delete). 106 once issue #348 added
    /// <c>weather.read</c>, <c>weather.preferences.update</c>, <c>weather.points.read</c>,
    /// <c>weather.points.update</c> and <c>weather.points.delete</c>. 107 once issue #346 added
    /// <c>file-storage.read</c>. 108 once issue #380 added <c>locations.delete</c>, the claim #350
    /// deliberately left out. 107 once the whole-database JSON export was removed with its
    /// <c>data.export</c> claim. 115 once issue #446 added the eight instrument claims, and 123 once issue
    /// #470 added the eight news-reader claims, 125 once issue #556 added <c>podcast-audio.create</c> and
    /// <c>podcast-audio.delete</c>, 133 once issue #527 added the eight book claims, and 141 once issue #525 added the
    /// eight recipe claims, 142 once issue #602 added <c>recipes.import</c>, and 144 once issue #605 added
    /// <c>news.extract</c> and <c>news.extract-ai</c>.
    /// </summary>
    [Fact]
    public void Permission_claim_vocabulary_has_the_expected_size() =>
        Assert.Equal(144, DeclaredClaims().Count());

    /// <summary>
    /// Pins the premise the system-settings claim split rests on (issue #421 §10.10).
    ///
    /// <para>
    /// The three <c>system-settings.*</c> claims are Admin-only, and a fair amount of reasoning leans on
    /// that: the split between <c>update</c> and <c>security.update</c> is defence-in-depth against a
    /// future role rather than a live boundary, and the settings controller gates BOTH verbs on
    /// <c>system-settings.read</c> so a write-only caller cannot use 403-vs-200 as a value oracle.
    /// Nothing asserted it, so the day one of these claims is granted to Owner or User that reasoning
    /// would quietly stop holding, with no test to notice.
    /// </para>
    ///
    /// <para>
    /// Failing this test is not necessarily a bug — it is the signal to revisit that reasoning and
    /// decide whether the per-field split now needs to be a real boundary.
    /// </para>
    /// </summary>
    [Fact]
    public void System_settings_claims_are_granted_to_Admin_only()
    {
        string[] systemSettingsClaims =
        [
            PermissionClaims.SystemSettingsRead,
            PermissionClaims.SystemSettingsUpdate,
            PermissionClaims.SystemSettingsSecurityUpdate,
        ];

        var nonAdminRoles = MappedRoles()
            .Where(role => !string.Equals(role.Role, RoleDefinitions.Admin, StringComparison.Ordinal))
            .ToArray();

        var leaks = (from role in nonAdminRoles
                     from claim in systemSettingsClaims
                     where role.Claims.Contains(claim, StringComparer.Ordinal)
                     select $"{role.Role} holds '{claim}'").ToList();

        Assert.True(leaks.Count == 0,
            "system-settings.* is Admin-only by design, and issue #421 §10.10 relies on it, as does issue "
            + "#433 §7.2 (the prompt guidance takes the ordinary claim because only Admin holds it). "
            + "Revisit that reasoning before granting these: " + string.Join(", ", leaks));

        // The other half of the premise: Admin must actually hold all three, or the settings page is
        // unreachable for everyone.
        Assert.All(systemSettingsClaims, claim => Assert.Contains(claim, RolePermissions.AdminClaims));
    }

    /// <summary>
    /// Pins the premise the claim-conditional <c>409</c> on a blocked contact delete rests on
    /// (issue #157 §5.4).
    ///
    /// <para>
    /// The refusal payload names the blocking contracts only for a caller that also holds
    /// <c>contracts.read</c>. Withholding them from everyone would protect nobody — every shipped role
    /// holding <c>contacts.delete</c> holds <c>contracts.read</c> too — while making erasure harder for
    /// every real caller. The conditional is kept for a future role that breaks the pairing; this test
    /// is what makes that future loud instead of silent.
    /// </para>
    ///
    /// <para>
    /// The same pairing makes the detach path's composed gate — <c>contacts.delete</c> <b>and</b>
    /// <c>contracts.update</c> — satisfiable rather than a trap, so both are asserted here.
    /// </para>
    /// </summary>
    [Fact]
    public void No_role_holds_ContactsDelete_without_the_contract_claims_it_is_paired_with()
    {
        var roles = MappedRoles();

        var gaps = (from role in roles
                    where role.Claims.Contains(PermissionClaims.ContactsDelete, StringComparer.Ordinal)
                    from paired in new[] { PermissionClaims.ContractsRead, PermissionClaims.ContractsUpdate }
                    where !role.Claims.Contains(paired, StringComparer.Ordinal)
                    select $"{role.Role} holds '{PermissionClaims.ContactsDelete}' without '{paired}'").ToList();

        Assert.True(gaps.Count == 0,
            "Issue #157 §5.4 relies on every ContactsDelete holder also holding the contract claims: "
            + "the 409's contract list is withheld without contracts.read, and the detach path composes "
            + "contracts.update. Revisit that reasoning before granting these apart: "
            + string.Join(", ", gaps));
    }

    /// <summary>
    /// AC 26. Pins the premise issue #75 §10.2 rests on: a budget item read now carries the transaction
    /// tag's name, description and archival date under <c>budgets.read</c>, which is not
    /// <c>transactions.tags.read</c>.
    ///
    /// <para>
    /// That crossover was accepted on the strength of an observation — every shipped role holds both
    /// claims together, so no role actually gains a projection it could not already reach. An
    /// observation is not an invariant, so this makes it one: the day a role is granted
    /// <c>budgets.read</c> without the tag claim, the exposure argument has to be re-made rather than
    /// quietly falling over.
    /// </para>
    /// </summary>
    [Fact]
    public void No_role_holds_BudgetsRead_without_TransactionTagsRead()
    {
        var roles = MappedRoles();

        var gaps = roles
            .Where(role => role.Claims.Contains(PermissionClaims.BudgetsRead, StringComparer.Ordinal))
            .Where(role => !role.Claims.Contains(PermissionClaims.TransactionTagsRead, StringComparer.Ordinal))
            .Select(role => role.Role)
            .ToList();

        Assert.True(gaps.Count == 0,
            "Issue #75 §10.2 accepts embedding the transaction tag on every budget item because no "
            + "shipped role reaches budgets.read without transactions.tags.read. Re-make that argument "
            + "before granting them apart. Roles that do: " + string.Join(", ", gaps));
    }

    /// <summary>
    /// AC 21. Pins the premise issue #146 §7.3 rests on: a contract document's <c>issuedBy</c> is
    /// returned as a bare <c>Contact</c> id under <c>contracts.read</c>, with no name beside it and no
    /// server-side resolution — deliberately, since resolving it would move a contact attribute across
    /// the <c>contacts.read</c> boundary.
    ///
    /// <para>
    /// The residual is that a caller holding <c>contracts.read</c> but not <c>contacts.read</c> would
    /// learn some contact exists and was involved. That was accepted because no shipped role is in
    /// that position — the <c>contracts.read</c> holders are Admin, Owner and User, and all three also
    /// hold <c>contacts.read</c>; Guest holds neither <c>Contracts*</c> claim. An observation is not
    /// an invariant, so this makes it one: a future role split that reopens the exposure fails the
    /// build instead of regressing silently.
    /// </para>
    /// </summary>
    [Fact]
    public void No_role_holds_ContractsRead_without_ContactsRead()
    {
        var gaps = MappedRoles()
            .Where(role => role.Claims.Contains(PermissionClaims.ContractsRead, StringComparer.Ordinal))
            .Where(role => !role.Claims.Contains(PermissionClaims.ContactsRead, StringComparer.Ordinal))
            .Select(role => role.Role)
            .ToList();

        Assert.True(gaps.Count == 0,
            "Issue #146 §7.3 accepts returning a contract document's issuedBy as a bare contact id "
            + "because no shipped role reaches contracts.read without contacts.read. Re-make that "
            + "argument before granting them apart. Roles that do: " + string.Join(", ", gaps));
    }

    /// <summary>
    /// Issue #348 §7.2: every weather response names a location, so a role that reads weather must be able
    /// to read the locations it names.
    /// </summary>
    [Fact]
    public void No_role_holds_WeatherRead_without_LocationsRead()
    {
        var gaps = MappedRoles()
            .Where(role => role.Claims.Contains(PermissionClaims.WeatherRead, StringComparer.Ordinal))
            .Where(role => !role.Claims.Contains(PermissionClaims.LocationsRead, StringComparer.Ordinal))
            .Select(role => role.Role)
            .ToList();

        Assert.True(gaps.Count == 0, "Roles holding weather.read without locations.read: " + string.Join(", ", gaps));
    }

    /// <summary>
    /// Issue #348 §7.2, N4: the purge destroys history no one can re-fetch, so only Admin holds it — and the
    /// two Admin-only location claims with it, since they are what can send coordinates to MET Norway.
    /// </summary>
    [Fact]
    public void Only_Admin_holds_the_weather_admin_claims()
    {
        string[] adminOnly = [PermissionClaims.WeatherPointsDelete, PermissionClaims.WeatherPointsRead, PermissionClaims.WeatherPointsUpdate];
        Assert.All(adminOnly, claim => Assert.Contains(claim, RolePermissions.AllClaims));
        Assert.All(adminOnly, claim => Assert.Contains(claim, RolePermissions.AdminClaims));

        var holders = MappedRoles()
            .Where(role => role.Claims.Intersect(adminOnly, StringComparer.Ordinal).Any())
            .Select(role => role.Role)
            .ToList();
        Assert.Equal(["Admin"], holders);
    }

    /// <summary>The three values issue #387 §7.2 renamed away. Release notes and the changelog name them; nothing else may.</summary>
    internal static readonly string[] RetiredWeatherClaimValues =
        ["weather.locations.read", "weather.locations.update", "weather.history.delete"];

    /// <summary>
    /// Issue #387 AC 9: no role holds a retired weather value, so <c>RoleClaimSeeder</c> — which reconciles
    /// <c>AspNetRoleClaims</c> to this mapping, removals included — revokes them on its next run.
    /// </summary>
    [Fact]
    public void No_role_holds_a_retired_weather_claim_value()
    {
        Assert.All(RetiredWeatherClaimValues, value => Assert.DoesNotContain(value, RolePermissions.AllClaims));
        Assert.All(MappedRoles(), role => Assert.Empty(role.Claims.Intersect(RetiredWeatherClaimValues, StringComparer.Ordinal)));
        var constants = typeof(PermissionClaims)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!);
        Assert.Empty(constants.Intersect(RetiredWeatherClaimValues, StringComparer.Ordinal));
    }

    /// <summary>
    /// Issue #387 §7.2, AC 10: linking a place to a weather point needs <c>locations.update</c> and
    /// <c>weather.read</c>; the holders of both are exactly Admin, Owner and User, and Guest lacks the first.
    /// </summary>
    [Fact]
    public void The_weather_link_is_held_by_exactly_Admin_Owner_and_User()
    {
        var holders = MappedRoles()
            .Where(role => role.Claims.Contains(PermissionClaims.LocationsUpdate, StringComparer.Ordinal)
                && role.Claims.Contains(PermissionClaims.WeatherRead, StringComparer.Ordinal))
            .Select(role => role.Role)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(["Admin", "Owner", "User"], holders);
        Assert.DoesNotContain(PermissionClaims.LocationsUpdate, RolePermissions.GuestClaims);
        Assert.Contains(PermissionClaims.WeatherRead, RolePermissions.GuestClaims);
    }

    /// <summary>
    /// Issue #350 §7.2/§7.3: Guest reads the household's locations — a product decision — and writes none
    /// of them. Issue #380 decision 4 added <c>locations.delete</c>, and Guest does not hold it either.
    /// </summary>
    [Fact]
    public void Guest_holds_exactly_locations_read_among_the_location_claims()
    {
        var guestLocationClaims = RolePermissions.GuestClaims
            .Where(claim => claim.StartsWith("locations.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal([PermissionClaims.LocationsRead], guestLocationClaims);
        Assert.DoesNotContain(PermissionClaims.LocationsDelete, RolePermissions.GuestClaims);
    }

    /// <summary>
    /// Issue #380 decision 4 (AC 12): <c>locations.delete</c> is the erasure path and reaches Admin, Owner
    /// and User through <c>JournalModuleClaims</c> — never Guest.
    /// </summary>
    [Fact]
    public void LocationsDelete_is_held_by_exactly_Admin_Owner_and_User()
    {
        Assert.Equal("locations.delete", PermissionClaims.LocationsDelete);
        Assert.Contains(PermissionClaims.LocationsDelete, RolePermissions.JournalModuleClaims);
        Assert.Contains(PermissionClaims.LocationsDelete, RolePermissions.AdminClaims);
        Assert.Contains(PermissionClaims.LocationsDelete, RolePermissions.OwnerClaims);
        Assert.Contains(PermissionClaims.LocationsDelete, RolePermissions.UserClaims);
        Assert.DoesNotContain(PermissionClaims.LocationsDelete, RolePermissions.GuestClaims);
    }

    /// <summary>
    /// Issue #446 §7.2: every role reads instruments and prices; only Admin and Owner write them. Source
    /// administration is the Admin's <c>system-settings.*</c> pair, so it is not part of this table.
    /// </summary>
    [Theory]
    [InlineData(PermissionClaims.InstrumentsRead, new[] { "Admin", "Guest", "Owner", "User" })]
    [InlineData(PermissionClaims.InstrumentPricesRead, new[] { "Admin", "Guest", "Owner", "User" })]
    [InlineData(PermissionClaims.InstrumentsCreate, new[] { "Admin", "Owner" })]
    [InlineData(PermissionClaims.InstrumentsUpdate, new[] { "Admin", "Owner" })]
    [InlineData(PermissionClaims.InstrumentsDelete, new[] { "Admin", "Owner" })]
    [InlineData(PermissionClaims.InstrumentPricesCreate, new[] { "Admin", "Owner" })]
    [InlineData(PermissionClaims.InstrumentPricesUpdate, new[] { "Admin", "Owner" })]
    [InlineData(PermissionClaims.InstrumentPricesDelete, new[] { "Admin", "Owner" })]
    public void The_instrument_claims_are_held_by_exactly_the_specified_roles(string claim, string[] expected)
    {
        var holders = MappedRoles()
            .Where(role => role.Claims.Contains(claim))
            .Select(role => role.Role)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected, holders);
    }

    /// <summary>
    /// Issue #470 §7.2: every role reads the household's news, Guest included; Admin, Owner and User keep its shared
    /// read state and article tags; only Admin and Owner manage feeds and news tags.
    /// </summary>
    [Theory]
    [InlineData(PermissionClaims.NewsRead, new[] { "Admin", "Guest", "Owner", "User" })]
    [InlineData(PermissionClaims.NewsUpdate, new[] { "Admin", "Owner", "User" })]
    [InlineData(PermissionClaims.NewsFeedsCreate, new[] { "Admin", "Owner" })]
    [InlineData(PermissionClaims.NewsFeedsUpdate, new[] { "Admin", "Owner" })]
    [InlineData(PermissionClaims.NewsFeedsDelete, new[] { "Admin", "Owner" })]
    [InlineData(PermissionClaims.NewsTagsCreate, new[] { "Admin", "Owner" })]
    [InlineData(PermissionClaims.NewsTagsUpdate, new[] { "Admin", "Owner" })]
    [InlineData(PermissionClaims.NewsTagsDelete, new[] { "Admin", "Owner" })]
    [InlineData(PermissionClaims.PodcastAudioCreate, new[] { "Admin", "Owner", "User" })]
    [InlineData(PermissionClaims.PodcastAudioDelete, new[] { "Admin", "Owner", "User" })]
    public void The_news_claims_are_held_by_exactly_the_specified_roles(string claim, string[] expected)
    {
        var holders = MappedRoles()
            .Where(role => role.Claims.Contains(claim))
            .Select(role => role.Role)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected, holders);
    }

    /// <summary>
    /// Issue #470 AC 64: <c>GET /api/news-status</c> is gated on <c>file-storage.read</c> and shows feed display titles,
    /// custom titles included, so it may never reach a caller who could not read the feed.
    /// </summary>
    [Fact]
    public void Every_role_holding_FileStorageRead_also_holds_NewsRead()
    {
        Assert.Contains(MappedRoles(), role => role.Claims.Contains(PermissionClaims.FileStorageRead));
        Assert.DoesNotContain(MappedRoles(), role =>
            role.Claims.Contains(PermissionClaims.FileStorageRead) && !role.Claims.Contains(PermissionClaims.NewsRead));
    }

    /// <summary>Issue #470 §7.2: no role manages feeds or tags, or keeps the read state, without reading the news.</summary>
    [Fact]
    public void No_role_holds_a_news_write_claim_without_NewsRead()
    {
        string[] writes =
        [
            PermissionClaims.NewsUpdate, PermissionClaims.NewsFeedsCreate, PermissionClaims.NewsFeedsUpdate, PermissionClaims.NewsFeedsDelete,
            PermissionClaims.NewsTagsCreate, PermissionClaims.NewsTagsUpdate, PermissionClaims.NewsTagsDelete,
            PermissionClaims.PodcastAudioCreate, PermissionClaims.PodcastAudioDelete,
        ];

        Assert.DoesNotContain(MappedRoles(), role =>
            writes.Any(role.Claims.Contains) && !role.Claims.Contains(PermissionClaims.NewsRead));
    }

    /// <summary>
    /// Issue #527 §7.2: the main author is a required contact, so a role able to create or update a book without
    /// <c>contacts.read</c> could never save one; and a book read names its contacts (§7.3), which is no disclosure
    /// only while every <c>books.read</c> holder also holds <c>contacts.read</c>.
    /// </summary>
    [Fact]
    public void No_role_holds_a_book_claim_without_ContactsRead()
    {
        string[] bookClaims = [PermissionClaims.BooksRead, PermissionClaims.BooksCreate, PermissionClaims.BooksUpdate];
        var gaps = MappedRoles()
            .Where(role => bookClaims.Any(claim => role.Claims.Contains(claim, StringComparer.Ordinal)))
            .Where(role => !role.Claims.Contains(PermissionClaims.ContactsRead, StringComparer.Ordinal))
            .Select(role => role.Role)
            .ToList();

        Assert.True(gaps.Count == 0,
            "Issue #527 needs contacts.read beside books.read/create/update (a required contact author, and contact "
            + "names on every book read). Roles that do not: " + string.Join(", ", gaps));
    }

    /// <summary>
    /// Issue #556 §7.2: every role that manages feeds — and so can turn podcast automation on — can also queue and
    /// remove podcast audio by hand, so no manager is left unable to clean up what automation stored.
    /// </summary>
    [Fact]
    public void Every_role_holding_NewsFeedsUpdate_also_holds_both_podcast_audio_claims()
    {
        Assert.Contains(MappedRoles(), role => role.Claims.Contains(PermissionClaims.NewsFeedsUpdate));
        Assert.DoesNotContain(MappedRoles(), role =>
            role.Claims.Contains(PermissionClaims.NewsFeedsUpdate)
            && !(role.Claims.Contains(PermissionClaims.PodcastAudioCreate) && role.Claims.Contains(PermissionClaims.PodcastAudioDelete)));
    }

    /// <summary>
    /// Issue #593 §7.3: a finished in-browser listen (<c>PUT …/playback</c>, <c>news.update</c>) starts the auto-delete
    /// clock on the client's word alone. That is trusted only because every role able to send it can already remove the
    /// audio outright; if this ever fails, the listened stamp needs server-side evidence before it may drive a delete.
    /// </summary>
    [Fact]
    public void Every_role_holding_NewsUpdate_also_holds_PodcastAudioDelete()
    {
        Assert.Contains(MappedRoles(), role => role.Claims.Contains(PermissionClaims.NewsUpdate));
        Assert.DoesNotContain(MappedRoles(), role =>
            role.Claims.Contains(PermissionClaims.NewsUpdate) && !role.Claims.Contains(PermissionClaims.PodcastAudioDelete));
    }

    /// <summary>Issue #446 §7.3: every price read embeds instrument fields, so a price reader must read instruments.</summary>
    [Fact]
    public void No_role_holds_InstrumentPricesRead_without_InstrumentsRead() =>
        Assert.DoesNotContain(MappedRoles(), role =>
            role.Claims.Contains(PermissionClaims.InstrumentPricesRead) && !role.Claims.Contains(PermissionClaims.InstrumentsRead));

    /// <summary>
    /// Issue #380 decision 3 (S-R6): <c>locations.read</c> sees every address in the app, so the set of roles
    /// holding it is pinned exactly — widening it is a visible change, not a side effect.
    /// </summary>
    [Fact]
    public void LocationsRead_is_held_by_exactly_Admin_Owner_User_and_Guest()
    {
        var holders = MappedRoles()
            .Where(role => role.Claims.Contains(PermissionClaims.LocationsRead))
            .Select(role => role.Role)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["Admin", "Guest", "Owner", "User"], holders);
    }

    /// <summary>
    /// The contact vCard export writes each geocoded address's coordinates and time zone under
    /// <c>contacts.read</c> alone — a product decision (PR #510) that is safe only while reading contacts
    /// implies reading places. A role granted contacts.read without locations.read must fail here, so that
    /// decision is re-opened rather than silently widened.
    /// </summary>
    [Fact]
    public void Contacts_read_implies_locations_read()
    {
        var gaps = MappedRoles()
            .Where(role => role.Claims.Contains(PermissionClaims.ContactsRead) && !role.Claims.Contains(PermissionClaims.LocationsRead))
            .Select(role => role.Role)
            .ToArray();

        Assert.Empty(gaps);
    }

    /// <summary>
    /// Issue #380 decision 3: after the conversion, the place text of a linked event, series or entry lives
    /// only in the <c>locations.read</c>-gated embed, so every role that reads the calendar or the journal
    /// must also read places.
    /// </summary>
    [Fact]
    public void Calendar_read_and_journal_read_each_imply_locations_read()
    {
        var gaps = MappedRoles()
            .Where(role => (role.Claims.Contains(PermissionClaims.CalendarRead) || role.Claims.Contains(PermissionClaims.JournalRead))
                && !role.Claims.Contains(PermissionClaims.LocationsRead))
            .Select(role => role.Role)
            .ToArray();

        Assert.Empty(gaps);
    }

    /// <summary>
    /// Issue #380 §7.1.4 and v8-L3: entering an address on a contact or property creates or finds a place, so
    /// every role with <c>contacts.create</c>/<c>.update</c> or <c>properties.create</c>/<c>.update</c> holds
    /// <c>locations.create</c>; and every role with <c>contacts.create</c> holds <c>locations.read</c>, since a
    /// vCard import's <c>AddressesLinked − PlacesCreated</c> is a count of matched places.
    /// </summary>
    [Fact]
    public void Contact_and_property_writers_hold_locations_create_and_contact_creators_locations_read()
    {
        string[] writers =
        [
            PermissionClaims.ContactsCreate, PermissionClaims.ContactsUpdate,
            PermissionClaims.PropertiesCreate, PermissionClaims.PropertiesUpdate,
        ];

        var createGaps = MappedRoles()
            .Where(role => writers.Any(role.Claims.Contains) && !role.Claims.Contains(PermissionClaims.LocationsCreate))
            .Select(role => role.Role)
            .ToArray();
        var readGaps = MappedRoles()
            .Where(role => role.Claims.Contains(PermissionClaims.ContactsCreate) && !role.Claims.Contains(PermissionClaims.LocationsRead))
            .Select(role => role.Role)
            .ToArray();

        Assert.Empty(createGaps);
        Assert.Empty(readGaps);
    }

    /// <summary>
    /// Issue #380 decision 7 (v7, D3): an editor's <c>otherUses</c> must be a full count of record uses, so
    /// "nothing else uses it" is true for every kind before an <c>AllUses</c> edit. Every role with
    /// <c>contacts.update</c> or <c>properties.update</c> therefore holds the three location write claims and
    /// all four record read claims.
    /// </summary>
    [Fact]
    public void Contact_and_property_editors_hold_every_claim_an_AllUses_edit_relies_on() =>
        Assert.Empty(AllUsesEditorGaps(MappedRoles()));

    /// <summary>The decision 7 guard is not decorative: it fails for a role missing a read claim (AC 26).</summary>
    [Fact]
    public void The_AllUses_editor_guard_fails_for_a_role_that_cannot_read_every_kind()
    {
        (string, string[])[] hypothetical =
        [
            ("Editor", [
                PermissionClaims.ContactsUpdate, PermissionClaims.LocationsRead,
                PermissionClaims.LocationsCreate, PermissionClaims.LocationsUpdate,
            ]),
        ];

        Assert.Equal(["Editor"], AllUsesEditorGaps(hypothetical));
    }

    private static string[] AllUsesEditorGaps(IEnumerable<(string Role, string[] Claims)> roles)
    {
        string[] required =
        [
            PermissionClaims.LocationsRead, PermissionClaims.LocationsCreate, PermissionClaims.LocationsUpdate,
            PermissionClaims.ContactsRead, PermissionClaims.PropertiesRead,
            PermissionClaims.CalendarRead, PermissionClaims.JournalRead,
        ];

        return roles
            .Where(role => role.Claims.Contains(PermissionClaims.ContactsUpdate) || role.Claims.Contains(PermissionClaims.PropertiesUpdate))
            .Where(role => required.Any(claim => !role.Claims.Contains(claim)))
            .Select(role => role.Role)
            .ToArray();
    }

    /// <summary>
    /// Issue #208 §7.2 keeps the party write gated on <c>contracts.update</c> alone, so a caller may name
    /// a property as a party exactly as it may name an account or contact — and the write echoes the
    /// property's name and type back. That is only harmless while no role reaches
    /// <c>contracts.update</c> without <c>properties.read</c>. This pins it: a role granted one without
    /// the other fails the build and forces the write-side gate to be revisited.
    /// </summary>
    [Fact]
    public void No_role_holds_ContractsUpdate_without_PropertiesRead()
    {
        var gaps = MappedRoles()
            .Where(role => role.Claims.Contains(PermissionClaims.ContractsUpdate, StringComparer.Ordinal))
            .Where(role => !role.Claims.Contains(PermissionClaims.PropertiesRead, StringComparer.Ordinal))
            .Select(role => role.Role)
            .ToList();

        Assert.True(gaps.Count == 0,
            "Issue #208 §7.2 lets contracts.update name a property as a party without properties.read "
            + "because no shipped role holds the first without the second. Re-make that argument, or "
            + "gate the property party write on properties.read, before granting them apart. Roles "
            + "that do: " + string.Join(", ", gaps));
    }

    public static TheoryData<string, string, string, string> TagIconModules => new()
    {
        { PermissionClaims.JournalRead, PermissionClaims.JournalCreate, PermissionClaims.JournalUpdate, PermissionClaims.JournalTagsRead },
        { PermissionClaims.TasksRead, PermissionClaims.TasksCreate, PermissionClaims.TasksUpdate, PermissionClaims.TaskTagsRead },
        { PermissionClaims.PhotosRead, PermissionClaims.PhotosCreate, PermissionClaims.PhotosUpdate, PermissionClaims.PhotoTagsRead },
        { PermissionClaims.BooksRead, PermissionClaims.BooksCreate, PermissionClaims.BooksUpdate, PermissionClaims.BookTagsRead },
        { PermissionClaims.RecipesRead, PermissionClaims.RecipesCreate, PermissionClaims.RecipesUpdate, PermissionClaims.RecipeTagsRead },
    };

    /// <summary>
    /// Issue #345 §7.3. A journal entry, task or photo response carries <c>displayIcon</c> — an attribute of
    /// its tags, which <c>X.tags.read</c> otherwise gates — and <c>tagIds</c> in tag-name order. Both reach
    /// the record's read claim and, through the <c>POST</c>/<c>PUT</c> bodies, its write claims. That is
    /// harmless only while no role holds any of those without <c>X.tags.read</c>; this pins it.
    /// </summary>
    [Theory]
    [MemberData(nameof(TagIconModules))]
    public void No_role_holds_a_record_claim_without_its_tag_read_claim(string read, string create, string update, string tagsRead)
    {
        var gaps = MappedRoles()
            .SelectMany(role => new[] { read, create, update }
                .Where(claim => role.Claims.Contains(claim, StringComparer.Ordinal))
                .Where(_ => !role.Claims.Contains(tagsRead, StringComparer.Ordinal))
                .Select(claim => $"{role.Role} ({claim})"))
            .ToList();

        Assert.True(gaps.Count == 0,
            $"Issue #345 §7.3 serves displayIcon and name-ordered tagIds without {tagsRead} because no "
            + "shipped role holds a record claim without it. Null displayIcon and id-order tagIds for such "
            + "a caller before granting them apart. Roles that do: " + string.Join(", ", gaps));
    }

    /// <summary>
    /// Issue #345 §7.3, the endpoint half of the pin above: the role pin guards the role map, not the
    /// endpoints. Every action that returns a journal entry, task or photo read model must be gated by
    /// exactly that module's read, create or update claim — so an endpoint returning one under another
    /// claim (even a sibling such as <c>photos.albums.read</c>) fails the build.
    /// </summary>
    [Fact]
    public void Every_action_returning_a_tag_icon_record_is_gated_by_its_own_module()
    {
        var allowed = new Dictionary<Type, string[]>
        {
            [typeof(Odyssey.Dtos.Journal.ExistingJournalEntry)] = [PermissionClaims.JournalRead, PermissionClaims.JournalCreate, PermissionClaims.JournalUpdate],
            [typeof(Odyssey.Dtos.Journal.JournalEntrySummary)] = [PermissionClaims.JournalRead, PermissionClaims.JournalCreate, PermissionClaims.JournalUpdate],
            [typeof(Odyssey.Dtos.Journal.ExistingJournalTask)] = [PermissionClaims.TasksRead, PermissionClaims.TasksCreate, PermissionClaims.TasksUpdate],
            [typeof(Odyssey.Dtos.Journal.JournalTaskSummary)] = [PermissionClaims.TasksRead, PermissionClaims.TasksCreate, PermissionClaims.TasksUpdate],
            [typeof(Odyssey.Dtos.Journal.ExistingPhoto)] = [PermissionClaims.PhotosRead, PermissionClaims.PhotosCreate, PermissionClaims.PhotosUpdate],
            [typeof(Odyssey.Dtos.Journal.PhotoSummary)] = [PermissionClaims.PhotosRead, PermissionClaims.PhotosCreate, PermissionClaims.PhotosUpdate],
            [typeof(Odyssey.Dtos.Books.ExistingBook)] = [PermissionClaims.BooksRead, PermissionClaims.BooksCreate, PermissionClaims.BooksUpdate],
            [typeof(Odyssey.Dtos.Books.BookSummary)] = [PermissionClaims.BooksRead, PermissionClaims.BooksCreate, PermissionClaims.BooksUpdate],
            [typeof(Odyssey.Dtos.Recipes.ExistingRecipe)] = [PermissionClaims.RecipesRead, PermissionClaims.RecipesCreate, PermissionClaims.RecipesUpdate],
            [typeof(Odyssey.Dtos.Recipes.RecipeSummary)] = [PermissionClaims.RecipesRead, PermissionClaims.RecipesCreate, PermissionClaims.RecipesUpdate],
        };

        var controllers = typeof(Program).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(type));

        var found = 0;
        var violations = new List<string>();
        foreach (var controller in controllers)
        {
            var classPolicies = controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                .Select(authorize => authorize.Policy).OfType<string>().ToArray();

            foreach (var method in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var declared = method.GetCustomAttributes<ProducesResponseTypeAttribute>(inherit: true)
                    .Select(produces => produces.Type)
                    .Append(method.ReturnType)
                    .SelectMany(Unwrap)
                    .Where(allowed.ContainsKey)
                    .Distinct()
                    .ToList();
                if (declared.Count == 0)
                {
                    continue;
                }

                found++;
                var policies = classPolicies
                    .Concat(method.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                        .Select(authorize => authorize.Policy).OfType<string>())
                    .ToArray();
                foreach (var type in declared)
                {
                    if (policies.Length == 0 || !policies.All(policy => allowed[type].Contains(policy, StringComparer.Ordinal)))
                    {
                        violations.Add($"{controller.Name}.{method.Name} returns {type.Name} under [{string.Join(", ", policies)}]");
                    }
                }
            }
        }

        // A reflection lint whose scan set silently empties keeps passing after a rename.
        Assert.True(found >= 10, $"Expected the journal, task, photo and recipe read/write actions; found {found}.");
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));

        static IEnumerable<Type> Unwrap(Type? type)
        {
            if (type is null)
            {
                yield break;
            }

            yield return type;
            if (type.IsGenericType)
            {
                foreach (var argument in type.GetGenericArguments().SelectMany(Unwrap))
                {
                    yield return argument;
                }
            }

            if (type.IsArray)
            {
                foreach (var element in Unwrap(type.GetElementType()))
                {
                    yield return element;
                }
            }
        }
    }

    /// <summary>
    /// Issue #217 §7.2 lets <c>properties.create</c>/<c>.update</c> set a homeowner association without
    /// also requiring <c>contacts.read</c>, and the 400/422 split answers whether a GUID names an
    /// Organization contact. That is harmless only while no role holds a property write claim without
    /// <c>contacts.read</c>.
    /// </summary>
    [Fact]
    public void No_role_holds_a_property_write_claim_without_ContactsRead()
    {
        var gaps = MappedRoles()
            .Where(role => role.Claims.Contains(PermissionClaims.PropertiesCreate, StringComparer.Ordinal)
                           || role.Claims.Contains(PermissionClaims.PropertiesUpdate, StringComparer.Ordinal))
            .Where(role => !role.Claims.Contains(PermissionClaims.ContactsRead, StringComparer.Ordinal))
            .Select(role => role.Role)
            .ToList();

        Assert.True(gaps.Count == 0,
            "Issue #217 §7.2 gates the homeowner-association write on properties.create/.update alone "
            + "because no shipped role holds either without contacts.read. Re-make that argument, or "
            + "gate the link on contacts.read, before granting them apart. Roles that do: "
            + string.Join(", ", gaps));
    }

    /// <summary>
    /// Issue #217 §7.3 — the read-side twin of the test above, raised as a non-blocking observation in
    /// the spec's security review. <c>ExistingProperty.HomeownerAssociation</c> shows a contact's name
    /// under <c>properties.read</c>; it is no disclosure while every <c>properties.read</c> holder also
    /// holds <c>contacts.read</c>.
    /// </summary>
    [Fact]
    public void No_role_holds_PropertiesRead_without_ContactsRead()
    {
        var gaps = MappedRoles()
            .Where(role => role.Claims.Contains(PermissionClaims.PropertiesRead, StringComparer.Ordinal))
            .Where(role => !role.Claims.Contains(PermissionClaims.ContactsRead, StringComparer.Ordinal))
            .Select(role => role.Role)
            .ToList();

        Assert.True(gaps.Count == 0,
            "Issue #217 §7.3 returns a homeowner association's contact name under properties.read "
            + "because no shipped role holds it without contacts.read. Re-make that argument, or "
            + "withhold the name from such callers, before granting them apart. Roles that do: "
            + string.Join(", ", gaps));
    }

    /// <summary>
    /// Issue #218 AC 15. Retiring the <c>Property</c>/<c>Vehicle</c> account types moved every such
    /// account onto a property record, so what was <c>accounts.read</c> (and <c>accounts.estimates.read</c>)
    /// data became <c>properties.read</c> (and <c>properties.estimates.read</c>) data. §7.2 accepts that
    /// on one observation: every role that could see it before still can. This pins that observation —
    /// a role granted the account claim without its property twin would silently lose sight of what
    /// the migration moved.
    /// </summary>
    [Fact]
    public void Every_role_with_an_account_read_claim_holds_its_property_twin()
    {
        (string Account, string Property)[] twins =
        [
            (PermissionClaims.AccountsRead, PermissionClaims.PropertiesRead),
            (PermissionClaims.AccountsEstimatesRead, PermissionClaims.PropertiesEstimatesRead),
        ];

        var gaps = (from role in MappedRoles()
                    from twin in twins
                    where role.Claims.Contains(twin.Account, StringComparer.Ordinal)
                    where !role.Claims.Contains(twin.Property, StringComparer.Ordinal)
                    select $"{role.Role} holds '{twin.Account}' without '{twin.Property}'").ToList();

        Assert.True(gaps.Count == 0,
            "Issue #218 §7.2 moved Property/Vehicle account data under the property claims on the "
            + "premise that no role loses sight of it. Roles that would: " + string.Join(", ", gaps));
    }

    [Fact]
    public void PermissionClaimsConfigurePolicies()
    {
        var options = new AuthorizationOptions();

        foreach (var claimValue in RolePermissions.AllClaims)
        {
            options.AddPolicy(claimValue, policy =>
                policy.RequireClaim(PermissionClaims.Type, claimValue));
        }

        foreach (var claimValue in RolePermissions.AllClaims)
        {
            var policy = options.GetPolicy(claimValue);

            Assert.NotNull(policy);
            Assert.Contains(policy!.Requirements, requirement =>
                requirement is ClaimsAuthorizationRequirement claimsRequirement
                && claimsRequirement.ClaimType == PermissionClaims.Type
                && claimsRequirement.AllowedValues != null
                && claimsRequirement.AllowedValues.Contains(claimValue));
        }
    }

    /// <summary>
    /// AC13. <c>GET /api/accounts/net-worth-history</c> folds three claim-gated sources — transactions,
    /// account estimates and exchange rates — behind the single <c>accounts.read</c> gate, and issue
    /// #90 §10.3 accepts that on the strength of one observation: every role that can reach the
    /// endpoint already holds all three and can read the rows directly, so the endpoint discloses
    /// nothing new to anyone who can call it.
    ///
    /// <para>
    /// The roles come from <see cref="RolePermissions.RoleClaimMap"/>, not a literal — that is the
    /// whole point of the guard. Field values, not source text: <c>AdminClaims</c> is a
    /// <c>[..AllClaims, …]</c> spread materialised at field initialisation, which a source-lint would
    /// miss entirely.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_role_with_AccountsRead_also_holds_the_three_claims_the_net_worth_history_folds()
    {
        string[] folded =
        [
            PermissionClaims.TransactionsRead,
            PermissionClaims.AccountsEstimatesRead,
            PermissionClaims.ExchangeRatesRead,
        ];

        var gaps = (from role in MappedRoles()
                    where role.Claims.Contains(PermissionClaims.AccountsRead, StringComparer.Ordinal)
                    from claim in folded
                    where !role.Claims.Contains(claim, StringComparer.Ordinal)
                    select $"{role.Role} holds '{PermissionClaims.AccountsRead}' without '{claim}'").ToList();

        Assert.True(gaps.Count == 0,
            "Issue #90 §10.3 accepts the net-worth-history disclosure ONLY because every accounts.read "
            + "holder can already read the transactions, estimates and rates the series is folded from. "
            + "If this fires, that acceptance is VOID: re-make the argument (or gate the finer intervals) "
            + "before granting these apart. Roles that do: " + string.Join(", ", gaps));
    }

    /// <summary>
    /// AC14. The other half of AC13's premise: a role must not be able to receive claims through a
    /// path the map does not describe. <c>RoleClaimSeeder</c> is the only writer of
    /// <c>AspNetRoleClaims</c>, so it has to reconcile against exactly
    /// <see cref="RolePermissions.RoleClaimMap"/> — a second hand-written pairing there would grant a
    /// role claims that AC13 never enumerates.
    /// </summary>
    [Fact]
    public void RoleClaimSeeder_reconciles_against_RoleClaimMap_and_nothing_else()
    {
        var source = SourceTree.ReadAllText("Odyssey.MigrationService", "RoleClaimSeeder.cs");

        Assert.Contains("RolePermissions.RoleClaimMap", source, StringComparison.Ordinal);

        string[] perRoleArrays =
        [
            nameof(RolePermissions.AdminClaims),
            nameof(RolePermissions.OwnerClaims),
            nameof(RolePermissions.UserClaims),
            nameof(RolePermissions.GuestClaims),
        ];

        var rebuilt = perRoleArrays
            .Where(name => source.Contains("RolePermissions." + name, StringComparison.Ordinal))
            .ToList();

        Assert.True(rebuilt.Count == 0,
            "RoleClaimSeeder names a per-role claim array directly instead of walking "
            + "RolePermissions.RoleClaimMap, which re-opens the second-copy problem issue #90 G9 closed: "
            + string.Join(", ", rebuilt));
    }

    /// <summary>
    /// The attach actions every current link-by-id surface exposes, by route name. A floor for the
    /// discovery in <see cref="LinkByIdAttachActions"/>: if a refactor changed how routes are declared
    /// and the scan went quiet, the guards below would pass vacuously without it.
    /// </summary>
    private static readonly string[] KnownLinkByIdAttachRoutes =
    [
        "AttachAccountFile",
        "AttachTransactionFile",
        "AttachTaxStatementFile",
        "AttachContractFile",
        "AttachPropertyFile",
    ];

    private sealed record FilesPostAction(string Name, bool TakesBytes, string[] Policies);

    /// <summary>
    /// Every <c>POST …/files</c> action in the API, found by reflection over the controllers'
    /// attribute routes (class <c>[Route]</c> combined with the action template), with the policies
    /// its <c>[Authorize]</c> attributes demand at class and action level.
    ///
    /// <para>
    /// <c>TakesBytes</c> separates an upload — an <see cref="IFormFile"/> parameter or a
    /// <c>multipart/form-data</c> <c>[Consumes]</c> — from a link-by-id attach. Anything not
    /// recognisably an upload counts as link-by-id, so a new surface fails closed.
    /// </para>
    /// </summary>
    private static IReadOnlyList<FilesPostAction> FilesPostActions()
    {
        var controllers = typeof(Program).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(type));

        var actions = new List<FilesPostAction>();
        foreach (var controller in controllers)
        {
            var classTemplates = controller.GetCustomAttributes<RouteAttribute>(inherit: true)
                .Select(route => route.Template)
                .DefaultIfEmpty(string.Empty)
                .ToArray();
            var classPolicies = controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                .Select(authorize => authorize.Policy)
                .OfType<string>()
                .ToArray();

            foreach (var method in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var posts = method.GetCustomAttributes<HttpMethodAttribute>(inherit: true)
                    .Where(attribute => attribute.HttpMethods.Contains("POST", StringComparer.OrdinalIgnoreCase));

                foreach (var post in posts)
                {
                    var routes = classTemplates.Select(classTemplate => post.Template switch
                    {
                        null => classTemplate,
                        var template when template.StartsWith('/') || template.StartsWith("~/", StringComparison.Ordinal) => template,
                        var template => $"{classTemplate}/{template}",
                    });

                    if (!routes.Any(route => string.Equals(
                            route.TrimEnd('/').Split('/')[^1], "files", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var takesBytes =
                        method.GetParameters().Any(parameter =>
                            typeof(IFormFile).IsAssignableFrom(parameter.ParameterType)
                            || typeof(IEnumerable<IFormFile>).IsAssignableFrom(parameter.ParameterType))
                        || method.GetCustomAttributes<ConsumesAttribute>(inherit: true)
                            .Any(consumes => consumes.ContentTypes.Contains("multipart/form-data", StringComparer.OrdinalIgnoreCase));

                    var policies = classPolicies
                        .Concat(method.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                            .Select(authorize => authorize.Policy)
                            .OfType<string>())
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();

                    actions.Add(new FilesPostAction(
                        post.Name ?? $"{controller.Name}.{method.Name}", takesBytes, policies));
                }
            }
        }

        return actions;
    }

    private static IReadOnlyList<FilesPostAction> LinkByIdAttachActions() =>
        FilesPostActions().Where(action => !action.TakesBytes).ToList();

    /// <summary>
    /// Issue #233. Attaching an existing file BY ID to a record makes that file's bytes downloadable
    /// through the record's own read claim, so the record's <c>*.update</c> claim alone would let a
    /// caller without <c>files.read</c> name any file id and read it back through the record — a
    /// confused deputy. Every link-by-id attach therefore stacks <c>files.read</c>, as the contract and
    /// property surfaces did first. Reflection rather than a list, so a new surface cannot drift.
    ///
    /// <para>
    /// A byte upload is deliberately out of scope: it cannot reach an existing file, which is why the
    /// contact avatar (bytes, never a <c>fileId</c>) is gated on <c>contacts.update</c> alone.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_link_by_id_attach_action_requires_FilesRead()
    {
        var discovered = LinkByIdAttachActions();

        var missingFromScan = KnownLinkByIdAttachRoutes
            .Except(discovered.Select(action => action.Name), StringComparer.Ordinal)
            .ToList();
        Assert.True(missingFromScan.Count == 0,
            "The POST …/files scan no longer discovers known link-by-id attach actions, so the guard would "
            + "pass vacuously. Fix the discovery: " + string.Join(", ", missingFromScan));

        var ungated = discovered
            .Where(action => !action.Policies.Contains(PermissionClaims.FilesRead, StringComparer.Ordinal))
            .Select(action => action.Name)
            .ToList();

        Assert.True(ungated.Count == 0,
            "A link-by-id attach makes the file readable through the record's read claim, so it must also "
            + "require files.read (issue #233). Add [Authorize(Policy = PermissionClaims.FilesRead)] to: "
            + string.Join(", ", ungated));
    }

    /// <summary>
    /// The other half of the classification: the byte-upload endpoint is recognised as one, so the
    /// guard above is telling the two shapes apart rather than excluding nothing.
    /// </summary>
    [Fact]
    public void Files_post_scan_classifies_the_upload_endpoint_as_taking_bytes()
    {
        var upload = Assert.Single(FilesPostActions(), action => action.Name == "PostFile");

        Assert.True(upload.TakesBytes);
    }

    /// <summary>
    /// Issue #233 AC 2. Stacking <c>files.read</c> onto the attach actions changes no shipped role's
    /// behaviour only because every role that already reached an attach action — by holding all its
    /// other policies — also holds <c>files.read</c>. Derived from the same scan, so a new surface is
    /// covered without editing this test.
    /// </summary>
    [Fact]
    public void Every_role_that_can_reach_a_link_by_id_attach_action_holds_FilesRead()
    {
        var gaps = (from action in LinkByIdAttachActions()
                    let recordPolicies = action.Policies
                        .Where(policy => !string.Equals(policy, PermissionClaims.FilesRead, StringComparison.Ordinal))
                        .ToArray()
                    where recordPolicies.Length > 0
                    from role in MappedRoles()
                    where recordPolicies.All(policy => role.Claims.Contains(policy, StringComparer.Ordinal))
                    where !role.Claims.Contains(PermissionClaims.FilesRead, StringComparer.Ordinal)
                    select $"{role.Role} can reach {action.Name} via {string.Join(" + ", recordPolicies)} "
                           + $"without '{PermissionClaims.FilesRead}'").ToList();

        Assert.True(gaps.Count == 0,
            "Issue #233 added files.read to the attach-by-id actions on the premise that no shipped role "
            + "loses access. Roles that would: " + string.Join(", ", gaps));
    }

    // ── Background jobs (issue #409 §3.1, S1, A1/S5, A-N4) ───────────────────────────────────────────────

    /// <summary>
    /// The manual-run claims beyond <c>system-settings.update</c>, pinned per job (AC 22). The file-storage pass is
    /// gated on <c>file-storage.read</c> BY DECISION (A-N4, S-N5): no file-storage write claim exists, the claim is
    /// Admin-only and the pass is identical to a scheduled one. Adding a file-storage write claim is the trigger to
    /// move this gate onto it.
    /// </summary>
    [Fact]
    public void Each_jobs_manual_run_claims_are_pinned()
    {
        var claims = Odyssey.Core.Jobs.JobCatalogue.Entries.ToDictionary(entry => entry.JobType, entry => entry.ManualRunClaims);

        Assert.Empty(claims[Dtos.Application.JobType.ExchangeRateSync]);
        Assert.Equal([PermissionClaims.WeatherPointsUpdate], claims[Dtos.Application.JobType.Weather]);
        Assert.Equal([PermissionClaims.FileStorageRead], claims[Dtos.Application.JobType.FileStorageMaintenance]);
        Assert.Equal([PermissionClaims.PhotosUpdate], claims[Dtos.Application.JobType.PhotoThumbnails]);
        Assert.Equal([PermissionClaims.NewsFeedsUpdate], claims[Dtos.Application.JobType.NewsFeedFetch]);
        Assert.Equal([PermissionClaims.CalendarUpdate], claims[Dtos.Application.JobType.RecurrenceKeyBackfill]);
        Assert.Empty(claims[Dtos.Application.JobType.PodcastAudioDownload]);
        Assert.Equal([PermissionClaims.NewsFeedsUpdate], claims[Dtos.Application.JobType.PodcastAudioRetention]);
        Assert.Equal(PermissionClaims.SystemSettingsUpdate, Odyssey.Core.Jobs.JobCatalogue.ManualRunBaseClaim);
        Assert.DoesNotContain(DeclaredClaims(), claim => claim.StartsWith("file-storage.", StringComparison.Ordinal)
            && claim != PermissionClaims.FileStorageRead);
    }

    /// <summary>The detail-read claims (A1/S5): a field from a job's own domain follows that domain's read claim.</summary>
    [Fact]
    public void Each_jobs_detail_read_claim_is_pinned()
    {
        var claims = Odyssey.Core.Jobs.JobCatalogue.Entries.ToDictionary(entry => entry.JobType, entry => entry.DetailReadClaim);

        Assert.Null(claims[Dtos.Application.JobType.ExchangeRateSync]);
        Assert.Equal(PermissionClaims.WeatherPointsRead, claims[Dtos.Application.JobType.Weather]);
        Assert.Equal(PermissionClaims.FileStorageRead, claims[Dtos.Application.JobType.FileStorageMaintenance]);
        Assert.Equal(PermissionClaims.PhotosRead, claims[Dtos.Application.JobType.PhotoThumbnails]);
        Assert.Equal(PermissionClaims.NewsFeedsUpdate, claims[Dtos.Application.JobType.NewsFeedFetch]);
        Assert.Equal(PermissionClaims.CalendarRead, claims[Dtos.Application.JobType.RecurrenceKeyBackfill]);
        Assert.Equal(PermissionClaims.NewsRead, claims[Dtos.Application.JobType.PodcastAudioDownload]);
        Assert.Equal(PermissionClaims.NewsRead, claims[Dtos.Application.JobType.PodcastAudioRetention]);
    }

    /// <summary>
    /// S1 and the cross-claim rule, as the shipped roles stand: every role holding <c>system-settings.update</c> holds
    /// each job's manual-run claims, and every role holding <c>system-settings.read</c> holds each detail-read claim —
    /// so splitting them later is a deliberate act that fails here first, never a silent narrowing of the page.
    /// </summary>
    [Fact]
    public void Every_role_that_can_open_the_page_holds_every_job_claim()
    {
        foreach (var (role, roleClaims) in MappedRoles())
        {
            foreach (var entry in Odyssey.Core.Jobs.JobCatalogue.Entries)
            {
                if (roleClaims.Contains(PermissionClaims.SystemSettingsUpdate))
                {
                    Assert.All(entry.ManualRunClaims, claim => Assert.True(roleClaims.Contains(claim),
                        $"{role} holds system-settings.update but not {claim}, so it cannot run {entry.JobType}."));
                }

                if (roleClaims.Contains(PermissionClaims.SystemSettingsRead) && entry.DetailReadClaim is { } read)
                {
                    Assert.True(roleClaims.Contains(read), $"{role} holds system-settings.read but not {read}.");
                }
            }
        }
    }

    /// <summary>The controller's policies agree with the catalogue: read on the class, the base claim on the run action.</summary>
    [Fact]
    public void The_background_jobs_controller_policies_match_the_catalogue()
    {
        var controller = typeof(Odyssey.Api.Controllers.BackgroundJobsController);
        Assert.Equal(
            Odyssey.Core.Jobs.JobCatalogue.ReadBaseClaim,
            Assert.Single(controller.GetCustomAttributes<AuthorizeAttribute>()).Policy);
        var post = controller.GetMethod(nameof(Odyssey.Api.Controllers.BackgroundJobsController.PostRun))!;
        Assert.Equal(
            Odyssey.Core.Jobs.JobCatalogue.ManualRunBaseClaim,
            Assert.Single(post.GetCustomAttributes<AuthorizeAttribute>()).Policy);
    }
}
