using Microsoft.Playwright;
using Odyssey.TestData;
using Xunit;

namespace Odyssey.E2ETests;

/// <summary>
/// Clicking an <c>OdsSelect</c>'s chevron focuses the combobox as well as opening its list. The chevron is drawn by the
/// stylesheet, so only a browser shows where the click lands: beside the combobox it opens the list with the keys dead,
/// and Escape reaches the dialog behind it (WCAG 2.1.1). Checked on a select with a glyph and on a prefixed one.
/// </summary>
/// <remarks>Nothing is saved, so the seeded data is untouched. One test, one sign-in (<see cref="E2ESignIn"/>).</remarks>
[Collection(StackCollection.Name)]
public sealed class SelectChevronFocusTests(StackFixture fixture)
{
    [SkippableFact]
    public async Task Clicking_the_chevron_focuses_the_combobox_and_its_keys_work()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);

        await using var context = await fixture.Browser!.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = fixture.BaseUrl,
            IgnoreHTTPSErrors = true,
            ViewportSize = new ViewportSize { Width = 1280, Height = 1000 },
        });
        var page = await context.NewPageAsync();

        var user = DemoUsers.All.First(candidate => candidate.Role == "Admin");
        await page.GotoAsync("/login");
        await E2ESignIn.SignInAsync(page, user.Email, user.Password);
        await page.GotoAsync("/books", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

        var cover = await ClickChevronAsync(page.Locator(".odc-select", new PageLocatorOptions { HasText = "Cover" }));
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(cover).ToHaveAttributeAsync("aria-expanded", "false");

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "New book" }).First.ClickAsync();
        var format = await ClickChevronAsync(page.GetByRole(AriaRole.Dialog).Locator(".odc-select", new LocatorLocatorOptions { HasText = "Format" }));
        await Assertions.Expect(format).ToContainTextAsync("Paperback");
        await page.Keyboard.PressAsync("ArrowDown");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(format).ToHaveAttributeAsync("aria-expanded", "false");
        await Assertions.Expect(format).ToContainTextAsync("Pocket paperback");
    }

    /// <summary>Clicks where the chevron is drawn, so the target is the whole field, and returns its combobox.</summary>
    private static async Task<ILocator> ClickChevronAsync(ILocator select)
    {
        var field = select.Locator(".mud-input");
        var combobox = field.GetByRole(AriaRole.Combobox);
        var box = await field.BoundingBoxAsync() ?? throw new InvalidOperationException("The select is not visible.");
        await field.ClickAsync(new LocatorClickOptions { Position = new Position { X = box.Width - 18, Y = box.Height / 2 } });

        await Assertions.Expect(combobox).ToHaveAttributeAsync("aria-expanded", "true");
        await Assertions.Expect(combobox).ToBeFocusedAsync();
        return combobox;
    }
}
