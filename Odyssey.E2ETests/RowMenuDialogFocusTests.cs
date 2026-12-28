using Microsoft.Playwright;
using Odyssey.TestData;
using Xunit;

namespace Odyssey.E2ETests;

/// <summary>
/// A closing row menu hands focus back to its trigger, sometimes after the dialog it opened has taken it (WCAG 2.4.3).
/// Which of the two is last varies, so the late return is made here rather than waited for.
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
                window.lateReturns = 0;
                document.addEventListener('focusin', e => {
                    if (window.lateReturns || !e.target.closest('[role="dialog"]')) return;
                    window.lateReturns = 1;
                    requestAnimationFrame(() => { button.focus(); if (document.activeElement === button) window.lateReturns = 2; });
                });
            }
            """);

        await page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = "Scheduled transactions" }).ClickAsync();

        await page.WaitForFunctionAsync("() => window.lateReturns === 2");
        await page.WaitForFunctionAsync("() => !!document.activeElement.closest('[role=\"dialog\"]')", null,
            new PageWaitForFunctionOptions { Timeout = 5_000 });

        await page.Keyboard.PressAsync("Escape");
        await page.WaitForFunctionAsync("() => !!document.activeElement.closest('[id^=\"con-\"][id$=\"-menu\"]')", null,
            new PageWaitForFunctionOptions { Timeout = 5_000 });
    }
}
