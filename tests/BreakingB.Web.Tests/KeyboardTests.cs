using BreakingB.Api.Tests;
using Microsoft.Playwright;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// A whole estimate with the keyboard only (A11Y-01, WCAG 2.1.1): every control is reached with Tab from where the
/// last step left focus, never clicked or focused by script. Synthetic data; amounts are arithmetic, not CMS values.
/// </summary>
public sealed class KeyboardTests(KeyboardTests.App web) : IClassFixture<KeyboardTests.App>
{
    [Fact]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "DSN-03")]
    [Trait("Req", "EXP-04")]
    [Trait("Req", "GLOS-03")]
    public async Task Search_price_and_read_the_result_with_the_keyboard_only()
    {
        var page = await web.OpenAsync(identity: $"keyboard-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim" })).ToBeVisibleAsync();

        // Search: the slash key moves to the box; arrows and Enter add the code as a line.
        await page.Keyboard.PressAsync("/");
        await Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" })).ToBeFocusedAsync();
        await page.Keyboard.TypeAsync("cane");
        await Expect(page.GetByRole(AriaRole.Option).Filter(new() { HasText = "Synthetic cane, any material" })).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("ArrowDown");
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByLabel("Line 1 code")).ToHaveValueAsync(Cane);

        // The fields, by Tab; the date of service is today by default.
        await TypeAsync(page, page.GetByLabel("ZIP code"), Zip);
        await TypeAsync(page, page.GetByLabel("Line 1 modifiers, separated by spaces"), "NU");
        await TypeAsync(page, page.GetByLabel("Line 1 charge"), "80");

        // Price from anywhere with Ctrl+Enter.
        await page.Keyboard.PressAsync("Control+Enter");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First).ToBeVisibleAsync();
        await Expect(page.Locator("app-estimate-set .totals")).ToContainTextAsync("$80.00");

        // A glossary term opens on keyboard focus and Escape closes it.
        await TabToAsync(page, page.Locator("app-estimate-set .totals").GetByRole(AriaRole.Button, new() { Name = "Allowed amount", Exact = true }));
        var popover = page.GetByRole(AriaRole.Dialog, new() { Name = "Allowed amount" });
        await Expect(popover).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(popover).ToBeHiddenAsync();

        // The math, and a section below the result.
        await TabToAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Show the math" }));
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("app-math ol").First).ToBeVisibleAsync();
        await TabToAsync(page, page.GetByText("Compare dates", new() { Exact = true }));
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByLabel("First date")).ToBeVisibleAsync();
    }

    private static async Task TypeAsync(IPage page, ILocator field, string text)
    {
        await TabToAsync(page, field);
        await page.Keyboard.TypeAsync(text);
        await Expect(field).ToHaveValueAsync(text);
    }

    /// <summary>Presses Tab until the target has focus, failing if it is never reached.</summary>
    private static async Task TabToAsync(IPage page, ILocator target)
    {
        for (var presses = 0; presses < 100; presses++)
        {
            if (await target.EvaluateAsync<bool>("element => element === document.activeElement"))
            {
                return;
            }

            await page.Keyboard.PressAsync("Tab");
        }

        Assert.Fail($"Tab never reached {target}.");
    }

    /// <summary>The web app with the code catalog for search.</summary>
    public sealed class App : WebApp
    {
        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
        }
    }
}
