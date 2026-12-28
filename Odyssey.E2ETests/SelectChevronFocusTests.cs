using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Odyssey.TestData;
using Xunit;

namespace Odyssey.E2ETests;

/// <summary>
/// Clicking an <c>OdsSelect</c>'s chevron or its prefix focuses the combobox as well as opening its list. The stylesheet
/// decides where such a click lands, so only a browser shows it: beside the combobox it opens the list with the keys
/// dead, and Escape reaches the dialog behind it (WCAG 2.1.1). Checked on a select with a glyph and on a prefixed one,
/// together with the rest of what only the stylesheet decides: the chevron is there at all, a form row holding a
/// select stacks on a phone, and an ingredient's longest unit is not cut off at any width.
/// </summary>
/// <remarks>Nothing is saved, so the seeded data is untouched. One test, one sign-in (<see cref="E2ESignIn"/>).</remarks>
[Collection(StackCollection.Name)]
public sealed class SelectChevronFocusTests(StackFixture fixture)
{
    [SkippableFact]
    public async Task Clicking_the_chevron_or_the_prefix_focuses_the_combobox_and_a_phone_stacks_the_row()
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

        var select = page.Locator(".odc-select", new PageLocatorOptions { HasText = "Cover" });
        var cover = await ClickChevronAsync(select);
        await Assertions.Expect(cover).ToHaveAccessibleNameAsync("Cover");
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(cover).ToHaveAttributeAsync("aria-expanded", "false");

        var prefix = await select.Locator(".mud-input-adornment-text").BoundingBoxAsync() ?? throw new InvalidOperationException("The prefix is not visible.");
        await page.Locator("h1").ClickAsync();
        await page.Mouse.ClickAsync(prefix.X + (prefix.Width / 2), prefix.Y + (prefix.Height / 2));
        await Assertions.Expect(cover).ToBeFocusedAsync();
        await Assertions.Expect(cover).ToHaveAttributeAsync("aria-expanded", "true");
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(cover).ToHaveAttributeAsync("aria-expanded", "false");

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "New book" }).First.ClickAsync();
        var format = await ClickChevronAsync(page.GetByRole(AriaRole.Dialog).Locator(".odc-select", new LocatorLocatorOptions { HasText = "Format" }));
        await Assertions.Expect(format).ToContainTextAsync("Paperback");
        await page.Keyboard.PressAsync("ArrowDown");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(format).ToHaveAttributeAsync("aria-expanded", "false");
        await Assertions.Expect(format).ToContainTextAsync("Pocket paperback");

        // The jump an error summary makes to a field, by the field's id.
        await page.EvaluateAsync("() => { document.activeElement.blur(); window.odsFocusFirstIn('bk-f-format', true, 0); }");
        await Assertions.Expect(format).ToBeFocusedAsync();

        // The onboarding gate's own jump, which has no summary to go through.
        await page.EvaluateAsync("async () => { document.activeElement.blur(); (await import('/js/profile-gate.js')).focusById('bk-f-format'); }");
        await Assertions.Expect(format).ToBeFocusedAsync();

        await page.SetViewportSizeAsync(320, 800);
        var row = page.GetByRole(AriaRole.Dialog).Locator(".odc-form-row:has(.odc-select)");
        await Assertions.Expect(row).ToHaveCSSAsync("grid-template-columns", new Regex(@"^[\d.]+px$"));

        // A recipe's ingredient row is not a form row: its unit still has to show in full beside the chevron.
        await page.GotoAsync("/recipes", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "New recipe" }).First.ClickAsync();
        await page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Ingredients" }).First.ClickAsync();
        var unit = page.Locator(".rc-ing-unit").GetByRole(AriaRole.Combobox);
        await unit.ClickAsync();
        await page.Locator(".mud-popover-open .mud-list-item", new PageLocatorOptions { HasText = "Tablespoon (tbsp)" }).ClickAsync();
        await Assertions.Expect(unit).ToContainTextAsync("Tablespoon (tbsp)");
        foreach (var width in new[] { 320, 720, 1280 })
        {
            await page.SetViewportSizeAsync(width, 800);
            Assert.True(await unit.EvaluateAsync<bool>("field => field.scrollWidth <= field.clientWidth"), $"The unit is cut off at {width} px.");
        }
    }

    /// <summary>Clicks where the chevron is drawn, so the target is the whole field, and returns its combobox.</summary>
    private static async Task<ILocator> ClickChevronAsync(ILocator select)
    {
        var field = select.Locator(".mud-input");
        var combobox = field.GetByRole(AriaRole.Combobox);
        Assert.StartsWith("\"expand_more\"", await field.EvaluateAsync<string>("field => getComputedStyle(field, '::after').content"));
        var box = await field.BoundingBoxAsync() ?? throw new InvalidOperationException("The select is not visible.");
        await field.ClickAsync(new LocatorClickOptions { Position = new Position { X = box.Width - 18, Y = box.Height / 2 } });

        await Assertions.Expect(combobox).ToHaveAttributeAsync("aria-expanded", "true");
        await Assertions.Expect(combobox).ToBeFocusedAsync();
        return combobox;
    }
}
