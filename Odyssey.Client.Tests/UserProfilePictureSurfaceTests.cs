using System.Text.RegularExpressions;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// What stays a source check of the four client surfaces the user profile picture touches (issue #94
/// §3): the scoped-CSS rules and the tints they carried (bUnit evaluates no stylesheet), the <c>/users</c>
/// row alt (rows load only in a browser), and the client-wide URL scan. The alt text, the token, the failed
/// state, the pre-claim window, the overlay field, removal and the page-owned token are rendered in
/// <see cref="UserProfilePictureTests"/>.
///
/// <para>
/// These are source lints because the defects they catch <b>render perfectly</b>. A picture passed a
/// tint as a <c>Class</c> instead of <c>Bg</c>/<c>Fg</c> shows a plausible neutral monogram; a
/// page-level failed flag blanks every row only once an image actually 404s; a decorative image given
/// a descriptive alt reads twice to a screen reader and looks identical to everyone else.
/// </para>
/// </summary>
[Trait("Category", "SourceLint")]
public class UserProfilePictureSurfaceTests
{
    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine([ClientSource.Root, .. parts]));

    // ── AC 33: alt text follows what the image IS ─────────────────────────────────────────────────

    /// <summary>
    /// AC 33, the list-row half: a <c>/users</c> row image is decorative because the adjacent cell names the
    /// person. The rows are loaded by the page's browser-gated initialiser, so bUnit never renders one; the
    /// <c>/account</c>, header and detail-panel halves are rendered in <see cref="UserProfilePictureTests"/>.
    /// </summary>
    [Fact]
    public void The_users_row_image_is_decorative()
    {
        var rows = SourceLint.StripComments(Read("Pages", "Users.razor"));

        Assert.Contains("<UserProfileMark User=\"user\" CanReadProfileImages=\"_canReadProfileImages\" Alt=\"\" />", rows, StringComparison.Ordinal);
    }

    // ── AC 38: the tint survives the move ─────────────────────────────────────────────────────────

    /// <summary>
    /// AC 38. The header monogram keeps its <c>.ph-avatar</c> tone, and <c>Account.razor.css</c>
    /// retains no dead rule.
    ///
    /// <para>
    /// The tone matters because it is a <i>soft</i> <c>color-mix</c> tint, not the avatar component's
    /// solid primary fill — taking the default would silently change the monogram's appearance and its
    /// 4.5:1 pairing, with nothing failing. The design system's Account kit keeps the existing
    /// <c>.ph-avatar</c> span and renders the picture <b>inside</b> it, which preserves the tone by
    /// construction and leaves the rule live rather than dead.
    /// </para>
    /// </summary>
    [Fact]
    public void The_account_header_keeps_its_own_tone_and_its_rule_stays_live()
    {
        var markup = SourceLint.StripComments(Read("Pages", "Account.razor"));
        var css = Read("Pages", "Account.razor.css");

        // The rule is still USED — so it is not dead, and the tint it carries is still the one in force.
        Assert.Contains("class=\"ph-avatar\"", markup, StringComparison.Ordinal);
        Assert.Contains(".ph-avatar {", css, StringComparison.Ordinal);
        Assert.Contains("color-mix(in srgb, var(--mud-palette-primary) 14%, transparent)", css, StringComparison.Ordinal);

        // ...and the picture fills the same circle, so the mark does not change size or shape between
        // its two states.
        Assert.Contains(".ph-avatar img {", css, StringComparison.Ordinal);
        Assert.Contains("object-fit: cover;", css, StringComparison.Ordinal);
    }

    /// <summary>
    /// The profile card's 64px monogram span is <b>gone</b>, not merely unused. Its replacement is the
    /// design-system field, whose avatar is the <c>lg</c> step written as an inline style — so a
    /// leftover rule would be dead and unreachable, and the tint it carried has to travel as the
    /// field's <c>Bg</c>/<c>Fg</c> pair instead.
    /// </summary>
    [Fact]
    public void The_profile_cards_old_monogram_rule_is_removed_and_its_tint_travels_as_a_value()
    {
        var css = Read("Pages", "AccountProfileSection.razor.css");
        var markup = Read("Pages", "AccountProfileSection.razor");

        Assert.DoesNotContain(".acc-avatar-xl {", css, StringComparison.Ordinal);
        Assert.DoesNotContain("acc-avatar-xl", markup, StringComparison.Ordinal);

        // Scoped CSS does not cross a component boundary, so the tint is a VALUE, not a class.
        Assert.Contains(
            "Bg=\"color-mix(in srgb, var(--mud-palette-primary) 14%, transparent)\"",
            markup, StringComparison.Ordinal);
        Assert.Contains("Fg=\"var(--mud-palette-primary)\"", markup, StringComparison.Ordinal);
    }

    /// <summary>
    /// AC 36's automatable half. The <c>/users</c> role tint has to survive the move to
    /// <c>OdsAvatar</c>'s <c>Bg</c>/<c>Fg</c>: the <c>usr-av-*</c> rules are scoped to the page, and a
    /// <c>Class</c> would compile, render, and silently produce the default neutral tint on every row.
    /// </summary>
    [Fact]
    public void The_users_row_tint_travels_as_values_and_the_dead_rules_are_removed()
    {
        var mark = SourceLint.StripComments(Read("Pages", "UserProfileMark.razor"));
        var css = Read("Pages", "Users.razor.css");

        Assert.Contains("Bg=\"@UserDisplay.AvatarBg(User.Role)\"", mark, StringComparison.Ordinal);
        Assert.Contains("Fg=\"@UserDisplay.AvatarFg(User.Role)\"", mark, StringComparison.Ordinal);

        // The scoped rules the tints came from are GONE, not merely unused: the mark is a separate
        // component now, so a surviving `.usr-av-*` would be dead and unreachable while still reading
        // as the source of truth. Same rule as `.acc-avatar-xl` above.
        Assert.DoesNotContain(".usr-av-owner", css, StringComparison.Ordinal);
        Assert.DoesNotContain(".avatar {", css, StringComparison.Ordinal);

        // Comments stripped: the doc comment on the replacement legitimately NAMES the removed helper
        // to say why it is gone, and a lint a doc comment can fail is a lint that gets the doc deleted.
        Assert.DoesNotContain(
            "AvatarClass", SourceLint.StripComments(Read("Pages", "UserDisplay.cs")), StringComparison.Ordinal);
    }

    /// <summary>
    /// The four role tints, pinned by VALUE. <c>UserDisplay</c> is now the only copy — the scoped rules
    /// they were carried across from are deleted — so nothing else can catch a drift, and a silently
    /// changed tint is exactly the class of defect that renders perfectly.
    /// </summary>
    [Theory]
    [InlineData("Owner", "color-mix(in srgb, var(--mud-palette-primary) 14%, transparent)", "var(--mud-palette-primary)")]
    [InlineData("Admin", "color-mix(in srgb, var(--mud-palette-tertiary) 18%, transparent)", "var(--mud-palette-tertiary)")]
    [InlineData("User", "color-mix(in srgb, var(--mud-palette-secondary) 16%, transparent)", "var(--mud-palette-secondary)")]
    [InlineData("Guest", "var(--mud-palette-action-disabled-background)", "var(--mud-palette-text-secondary)")]
    public void Each_role_keeps_the_tint_its_scoped_rule_declared(string role, string bg, string fg)
    {
        // Through the helper rather than by reading the switch arms: Guest is the DEFAULT arm, so a
        // source match would have to special-case it — and the thing under test is the value a caller
        // receives, not how the switch is written.
        Assert.Equal(bg, UserDisplayAccessor.AvatarBg(role));
        Assert.Equal(fg, UserDisplayAccessor.AvatarFg(role));
    }

    /// <summary>
    /// <c>UserDisplay</c> is <c>internal</c> to the client, and the test assembly sees it through
    /// <c>InternalsVisibleTo</c> — this shim just keeps the reflection-free call readable.
    /// </summary>
    private static class UserDisplayAccessor
    {
        public static string AvatarBg(string role) => Odyssey.Client.Pages.UserDisplay.AvatarBg(role);

        public static string AvatarFg(string role) => Odyssey.Client.Pages.UserDisplay.AvatarFg(role);
    }

    // ── The URL is never hand-built ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The <c>?v=</c> key is what makes the browser re-request after a replace — without it the
    /// <c>src</c> string is unchanged, Blazor emits no DOM update, and the read path's
    /// <c>no-cache</c>/<c>ETag</c> machinery never comes into play — so the URL belongs to the typed
    /// client.
    /// </summary>
    [Fact]
    public void No_surface_hand_builds_a_profile_image_url()
    {
        var offenders = ClientSource.SourceFiles()
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"""[^""]*api/profile-images"))
            .Select(ClientSource.Relative)
            .ToList();

        Assert.True(offenders.Count == 0,
            "Profile-image URLs must come from IProfileApiClient.ImageUrl: " + string.Join(", ", offenders));
    }
}
