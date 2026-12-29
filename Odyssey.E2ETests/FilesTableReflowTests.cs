using Microsoft.Playwright;
using Odyssey.TestData;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.E2ETests;

/// <summary>
/// The files table at WCAG 1.4.10's 320 px (issue #794, AC 21 and 25): it scrolls inside its own frame, by keyboard, and
/// the page does not scroll sideways. In its Edit dialog, Escape closes an open list first and the dialog second, and focus
/// goes back to the row's menu.
/// </summary>
/// <remarks>Nothing is saved. The seeded files arrive after the stack is healthy (<see cref="DemoFileWait"/>).</remarks>
[Collection(StackCollection.Name)]
public sealed class FilesTableReflowTests(StackFixture fixture)
{
    [SkippableFact]
    public async Task The_files_table_scrolls_by_keyboard_in_its_own_frame_and_escape_closes_one_layer()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);

        await using var context = await fixture.Browser!.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = fixture.BaseUrl,
            IgnoreHTTPSErrors = true,
            ViewportSize = new ViewportSize { Width = 320, Height = 900 },
        });
        var page = await context.NewPageAsync();
        var user = DemoUsers.All.First(candidate => candidate.Role == "Admin");
        await page.GotoAsync("/login");
        await E2ESignIn.SignInAsync(page, user.Email, user.Password);

        var menus = page.Locator("button[aria-label^='Actions for file']");
        Assert.True(await DemoFileWait.UntilAsync(async () =>
        {
            await page.GotoAsync("/files", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
            return await menus.CountAsync() > 0;
        }), "The seeded stack lists no files.");

        Assert.Equal(320, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));

        await page.Locator(".odc-files-scroll").FocusAsync();
        var issuer = page.Locator(".odc-files-scroll th", new PageLocatorOptions { HasText = "Issued by" });
        Assert.False(await InFrameAsync(issuer), "\"Issued by\" is in view before scrolling, so the test proves nothing.");
        for (var i = 0; i < 60 && !await InFrameAsync(issuer); i++)
        {
            await page.Keyboard.PressAsync("ArrowRight");
            await page.WaitForTimeoutAsync(50);
        }

        Assert.True(await InFrameAsync(issuer), "Right arrow never brought \"Issued by\" into view.");

        await menus.First.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = "Edit" }).First.ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog);
        var type = dialog.Locator(".odc-select-trigger").First;
        await type.ClickAsync();
        await Assertions.Expect(type).ToHaveAttributeAsync("aria-expanded", "true");

        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(type).ToHaveAttributeAsync("aria-expanded", "false");
        await Assertions.Expect(dialog).ToBeVisibleAsync();

        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await Assertions.Expect(menus.First).ToBeFocusedAsync();
    }

    private static Task<bool> InFrameAsync(ILocator cell) => cell.EvaluateAsync<bool>(
        """
        (el) => {
            const cell = el.getBoundingClientRect();
            const frame = el.closest('.odc-files-scroll').getBoundingClientRect();
            return cell.left >= frame.left - 1 && cell.right <= frame.right + 1;
        }
        """);
}
