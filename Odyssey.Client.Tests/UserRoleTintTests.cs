using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The four <c>/users</c> role tints, pinned by value (issue #94 §3, AC 36). <c>UserDisplay</c> is the only
/// copy now that the scoped rules they came from are deleted, so nothing else can catch a drift.
/// </summary>
public class UserRoleTintTests
{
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
        public static string AvatarBg(string role) => Odyssey.Client.Pages.Admin.UserDisplay.AvatarBg(role);

        public static string AvatarFg(string role) => Odyssey.Client.Pages.Admin.UserDisplay.AvatarFg(role);
    }
}
