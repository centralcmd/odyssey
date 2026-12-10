using Microsoft.Playwright;

namespace Odyssey.E2ETests;

/// <summary>
/// Reads and sets the signed-in user's theme for browser tests that check a page in both themes.
/// </summary>
/// <remarks>
/// The rail has no light/dark toggle: the Preferences page's "Dark mode" switch is the only theme control
/// (design system). <see cref="SetAsync"/> therefore leaves the current page, saves the preference there and
/// comes back, so call it between passes, never with a dialog open or unsaved input on the page.
/// </remarks>
internal static class E2ETheme
{
    /// <summary>The Preferences request the Save button sends; it decides when the new theme is stored.</summary>
    private const string PreferencesPath = "preferences";

    /// <summary>Whether the root element carries the dark theme, as the theme provider mirrors it.</summary>
    public static Task<bool> IsDarkAsync(IPage page) =>
        page.EvaluateAsync<bool>("() => document.documentElement.dataset.theme === 'dark'");

    /// <summary>
    /// The user's saved theme, read from the Preferences switch (the page opens on the stored value), then
    /// back to the page the test was on. Unlike <see cref="IsDarkAsync"/> it cannot race the preference load
    /// that follows sign-in, during which the root shows the dark-first default.
    /// </summary>
    /// <remarks>Like <see cref="SetAsync"/>, it reloads the page: call it before the test builds page state.</remarks>
    public static async Task<bool> SavedIsDarkAsync(IPage page)
    {
        var returnTo = page.Url;
        var dark = await (await DarkModeSwitchAsync(page)).IsCheckedAsync();
        await page.GotoAsync(returnTo);
        return dark;
    }

    /// <summary>
    /// Saves <paramref name="dark"/> as the user's theme through the Preferences page, then returns to the page
    /// the test was on and waits until the root element shows that theme.
    /// </summary>
    public static async Task SetAsync(IPage page, bool dark)
    {
        var returnTo = page.Url;
        var toggle = await DarkModeSwitchAsync(page);

        if (await toggle.IsCheckedAsync() != dark)
        {
            await toggle.SetCheckedAsync(dark, new LocatorSetCheckedOptions { Force = true });
            await page.RunAndWaitForResponseAsync(
                () => page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save changes" }).ClickAsync(),
                response => response.Url.Contains(PreferencesPath, StringComparison.Ordinal) && response.Request.Method == "PUT");
        }

        if (!string.Equals(page.Url, returnTo, StringComparison.Ordinal))
        {
            await page.GotoAsync(returnTo);
        }

        await page.WaitForFunctionAsync(
            $"() => (document.documentElement.dataset.theme === 'dark') === {dark.ToString().ToLowerInvariant()}",
            null,
            new PageWaitForFunctionOptions { Timeout = 30_000 });
    }

    /// <summary>Opens Preferences and returns its "Dark mode" switch once the page has loaded it.</summary>
    public static async Task<ILocator> DarkModeSwitchAsync(IPage page)
    {
        await page.GotoAsync("/preferences");
        var toggle = page.GetByLabel("Dark mode", new PageGetByLabelOptions { Exact = true });
        await toggle.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached, Timeout = 30_000 });
        return toggle;
    }
}
