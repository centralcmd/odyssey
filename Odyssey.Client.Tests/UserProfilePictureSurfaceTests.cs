using System.Text.RegularExpressions;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// What stays a source check of the four client surfaces the user profile picture touches (issue #94 §3): the
/// scoped-CSS rules, which bUnit does not apply, and the client-wide URL scan. Everything the surfaces render
/// (the alt text, the tints as values, the token, the failed state, the pre-claim window, removal and the
/// page-owned token) is asserted in <see cref="UserProfilePictureTests"/>.
/// </summary>
[Trait("Category", "SourceLint")]
public class UserProfilePictureSurfaceTests
{
    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine([ClientSource.Root, .. parts]));

    /// <summary>
    /// AC 38. The header circle keeps its <i>soft</i> <c>color-mix</c> tint rather than the avatar component's
    /// solid primary fill, which would change the monogram's look and its 4.5:1 pairing with nothing failing; and
    /// the picture fills the same circle, so the mark keeps its size and shape in both states. That the picture
    /// renders inside <c>.ph-avatar</c> is asserted in <see cref="UserProfilePictureTests"/>.
    /// </summary>
    [Fact]
    public void The_account_header_circle_keeps_its_soft_tint_and_the_picture_fills_it()
    {
        var css = Read("Pages", "Account", "AccountPage.razor.css");

        Assert.Contains("color-mix(in srgb, var(--mud-palette-primary) 14%, transparent)", Rule(css, ".ph-avatar"), StringComparison.Ordinal);
        Assert.Contains("object-fit: cover;", Rule(css, ".ph-avatar img"), StringComparison.Ordinal);
    }

    /// <summary>
    /// The scoped rules the avatar tints used to come from are gone, not merely unused. The marks are separate
    /// components now, so a surviving rule could never match and would still read as the source of truth; the
    /// tints travel as <c>Bg</c>/<c>Fg</c> values instead.
    /// </summary>
    [Theory]
    [InlineData("Account/AccountProfileSection.razor.css", ".acc-avatar-xl {")]
    [InlineData("Admin/UsersPage.razor.css", ".usr-av-owner")]
    [InlineData("Admin/UsersPage.razor.css", ".avatar {")]
    public void The_retired_avatar_rules_stay_deleted(string file, string selector)
    {
        Assert.DoesNotContain(selector, Read(["Pages", .. file.Split('/')]), StringComparison.Ordinal);
    }

    /// <summary>
    /// The <c>?v=</c> key is what makes the browser re-request after a replace: without it the <c>src</c> string
    /// is unchanged, Blazor emits no DOM update, and the read path's <c>no-cache</c>/<c>ETag</c> machinery never
    /// comes into play. So the URL belongs to the typed client.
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

    /// <summary>The body of the rule whose selector is exactly <paramref name="selector"/>.</summary>
    private static string Rule(string css, string selector)
    {
        var match = Regex.Match(css, $@"(?m)^{Regex.Escape(selector)}\s*\{{(?<body>[^}}]*)\}}");
        Assert.True(match.Success, $"AccountPage.razor.css has no '{selector}' rule.");
        return match.Groups["body"].Value;
    }
}
