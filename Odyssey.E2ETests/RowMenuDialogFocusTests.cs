using Microsoft.Playwright;
using Odyssey.TestData;
using Xunit;

namespace Odyssey.E2ETests;

/// <summary>
/// A closing row menu hands focus back to its trigger, sometimes after the dialog it opened has taken it (WCAG 2.4.3).
/// Which of the two is last varies, so the late return is made here rather than waited for. Delete is used because its
/// dialog loads nothing: one that does places focus again afterwards and would hide the defect.
/// </summary>
[Collection(StackCollection.Name)]
public sealed class RowMenuDialogFocusTests(StackFixture fixture)
{
    [SkippableFact]
    public async Task A_dialog_opened_from_a_row_menu_keeps_focus_and_returns_it_on_escape()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);

        await using var context = await fixture.Browser!.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = fixture.BaseUrl,
            IgnoreHTTPSErrors = true,
        });
        var page = await context.NewPageAsync();
        var user = DemoUsers.All.First(candidate => candidate.Role == "Admin");
        await page.GotoAsync("/login");
        await E2ESignIn.SignInAsync(page, user.Email, user.Password);

        await page.GotoAsync("/contracts");
        var trigger = page.Locator("[id^='con-'][id$='-menu']").First;
        await trigger.ClickAsync(new LocatorClickOptions { Timeout = 30_000 });
        await trigger.EvaluateAsync("""
            host => {
                const button = host.matches('button') ? host : host.querySelector('button');
                let quiet = 0;
                window.returnedLate = false;
                // Five frames after the dialog last moved focus, so its own placement is over.
                document.addEventListener('focusin', e => { if (e.target.closest('.ods-modal')) quiet = 5; });
                const wait = () => {
                    if (quiet && !--quiet) {
                        button.focus();
                        window.returnedLate = document.activeElement === button;
                        return;
                    }
                    requestAnimationFrame(wait);
                };
                wait();
            }
            """);

        await page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = "Delete", Exact = true }).ClickAsync();

        await page.WaitForFunctionAsync("() => window.returnedLate");
        await page.WaitForFunctionAsync("() => !!document.activeElement.closest('.ods-modal')", null,
            new PageWaitForFunctionOptions { Timeout = 5_000 });

        await page.Keyboard.PressAsync("Escape");
        await page.WaitForFunctionAsync("() => !!document.activeElement.closest('[id^=\"con-\"][id$=\"-menu\"]')", null,
            new PageWaitForFunctionOptions { Timeout = 5_000 });
    }
}
