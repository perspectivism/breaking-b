using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BreakingB.Api.Tests;
using BreakingB.Pricing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// The worksheet (WS-01..07, DSN-09, GEO-04) in the browser. Codes are HCPCS Level II; rates, ZIP codes and
/// descriptions are <see cref="TestWorld"/>'s and <see cref="TestCatalog"/>'s synthetic ones, so each expected
/// amount is arithmetic: the cane with NU is $100.00 in state XX, and Medicare pays the lesser of that and the charge.
/// </summary>
public sealed class WorksheetTests(WorksheetTests.App web) : IClassFixture<WorksheetTests.App>
{
    private const string LookupFailed = "This ZIP code could not be looked up.";

    private const string Day = "2026-05-01";

    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "WS-01")]
    [Trait("Req", "DSN-03")]
    [Trait("Req", "DESC-01")]
    [Trait("Req", "RESP-02")]
    [Trait("Req", "OBJ-03")]
    [Trait("Req", "SRCH-06")]
    [Trait("Req", "WS-07")]
    public async Task Search_adds_a_line_that_prices_with_the_location(int width)
    {
        var page = await OpenAsync(width);
        var search = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
        await search.FillAsync("cane");
        var option = page.GetByRole(AriaRole.Option).Filter(new() { HasText = "Synthetic cane, any material" });
        await Expect(option).ToBeVisibleAsync();
        await search.PressAsync("ArrowDown");
        await search.PressAsync("Enter");

        await Expect(Code(page, 1)).ToHaveValueAsync(Cane);
        await Expect(page.GetByText("Synthetic cane, any material")).ToBeVisibleAsync();
        await FillLineAsync(page, 1, modifiers: "NU");
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await Expect(page.Locator("#zip-where")).ToContainTextAsync(State);

        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(Allowed(page)).ToHaveTextAsync("$100.00");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First).ToBeVisibleAsync();

        // Change an input and reprice: two units of the $100.00 cane (synthetic).
        await page.GetByLabel("Line 1 units").FillAsync("2");
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();
        await Expect(Allowed(page)).ToHaveTextAsync("$200.00");
        await Expect(page.GetByText("Changes pending")).ToBeHiddenAsync();
        Assert.False(await page.OverflowsAsync());
        Assert.Empty(await page.ViolationsAsync());
    }

    // There is no undo: a value typed back to what was priced makes the estimate current again, and a removed line is
    // left out of the next price (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task A_value_changed_back_makes_the_estimate_current_with_no_request()
    {
        var page = await PricedAsync(lines: 2);
        var requests = Count(page, "/api/v1/price");

        var units = page.GetByLabel("Line 2 units");
        var priced = await units.InputValueAsync();
        await units.FillAsync("3");
        await Expect(page.GetByText("Last priced estimate")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Changes pending" })).ToBeVisibleAsync();
        await units.FillAsync(priced);
        await Expect(page.GetByText("Last priced estimate")).ToBeHiddenAsync();
        await Expect(page.GetByText("Changes pending")).ToBeHiddenAsync();
        Assert.Equal(0, requests());

        // Add a line is the only button under the lines, whatever was edited.
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 2" }).ClickAsync();
        await Expect(page.Locator("div.bar button")).ToHaveTextAsync(["Add a line"]);
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();
        await Expect(page.Locator("app-line-result")).ToHaveCountAsync(1);
        Assert.Equal(1, requests());
    }

    // What belongs to the last patient outlives the last line, so New claim still clears it; what was said of the estimate
    // does not outlive it (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task With_every_line_removed_new_claim_still_clears_the_patients_settings()
    {
        var page = await PricedAsync(lines: 1);
        var panel = page.Locator("app-price-panel");
        var deductible = page.Locator(".deductible select").First;
        var next = page.Locator("#clear-worksheet");
        await deductible.SelectOptionAsync(new SelectOptionValue { Index = 1 });
        var met = await deductible.InputValueAsync();
        await page.RouteAsync("**/api/v1/price", route => route.AbortAsync());
        await page.Locator("#price").ClickAsync();
        await Expect(panel.GetByRole(AriaRole.Alert)).ToContainTextAsync("Breaking B could not be reached.");
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        await Expect(panel).ToContainTextAsync("Nothing to price yet");
        await Expect(panel).Not.ToContainTextAsync("could not be reached");

        await Expect(deductible).ToHaveValueAsync(met);
        await Expect(next).ToHaveAttributeAsync("aria-disabled", "false");
        await page.WaitForTimeoutAsync(600);
        await next.ClickAsync();
        await Expect(deductible).Not.ToHaveValueAsync(met);
        await Expect(next).ToHaveAttributeAsync("aria-disabled", "true");
        await page.WaitForTimeoutAsync(600);
        await page.Locator("#undo-clear").ClickAsync();
        await Expect(deductible).ToHaveValueAsync(met);
    }

    // An estimate is of the lines it priced: with every line removed, no amount and no Reprice stand anywhere, and the next
    // claim typed starts afresh (WS-07).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    public async Task With_every_line_removed_no_estimate_shows(int width)
    {
        var page = await PricedAsync(lines: 1, width: width);
        var requests = Count(page, "/api/v1/price");
        var panel = page.Locator("app-price-panel");
        await Expect(panel).ToContainTextAsync("Estimated total");
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        await Expect(panel).ToContainTextAsync("Nothing to price yet");
        await Expect(panel).Not.ToContainTextAsync("$");
        await Expect(panel).Not.ToContainTextAsync("Changes pending");
        await Expect(page.Locator("#price")).ToHaveTextAsync("Price claim");
        await Expect(page.Locator("app-line-result")).ToHaveCountAsync(0);
        await Expect(page.GetByText("Last priced estimate")).ToHaveCountAsync(0);
        if (Environment.GetEnvironmentVariable("LOOK") is { } look)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(look, $"no-lines-{width}.png"), FullPage = true });
        }

        await page.WaitForTimeoutAsync(600);
        await page.Locator("#price").ClickAsync();
        await Expect(panel.GetByRole(AriaRole.Alert)).ToContainTextAsync("There is nothing to price yet.");
        await Expect(page.Locator("app-line-result")).ToHaveCountAsync(0);
        Assert.Equal(0, requests());

        // A new line starts afresh: the estimate is gone, not only out of sight.
        await page.WaitForTimeoutAsync(600);
        await AddLineAsync(page);
        await Expect(page.Locator(".line")).ToHaveCountAsync(1);
        await Expect(panel).Not.ToContainTextAsync("$");
        await Expect(panel).Not.ToContainTextAsync("Changes pending");
        await Expect(page.Locator("#price")).ToHaveTextAsync("Price claim");
        await Expect(page.Locator("app-line-result")).ToHaveCountAsync(0);
        await FillLineAsync(page, 1, Cane, "NU");
        await page.Locator("#price").ClickAsync();
        await Expect(page.Locator("app-line-result")).ToHaveCountAsync(1);
        await Expect(panel).ToContainTextAsync("Estimated total");
    }

    [Fact]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task Clear_worksheet_says_so_beside_it_and_can_be_undone_until_a_line_is_added()
    {
        var page = await PricedAsync(lines: 2);
        var clear = page.GetByRole(AriaRole.Button, new() { Name = "New claim", Exact = true });
        // As the estimate arrives New claim can come to stand where Price claim was pressed: a press at once is that one's second.
        await page.WaitForTimeoutAsync(600);
        await clear.ClickAsync();

        var said = page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Ready for a new claim" });
        await Expect(said).ToBeVisibleAsync();
        await Expect(Code(page, 1)).ToBeHiddenAsync();
        var undo = said.GetByRole(AriaRole.Button, new() { Name = "Undo" });
        await Expect(undo).ToBeFocusedAsync();
        // A second press right away clears nothing more and is no Undo.
        await clear.ClickAsync(new() { Force = true });
        await page.WaitForTimeoutAsync(600);

        await undo.ClickAsync();
        await Expect(said).ToBeHiddenAsync();
        await Expect(Code(page, 2)).ToHaveValueAsync(Cane);
        await Expect(page.Locator("app-line-result")).ToHaveCountAsync(2);
        await Expect(page.GetByText("Last priced estimate")).ToBeHiddenAsync();
        await Expect(clear).ToBeFocusedAsync();

        // With nothing left to clear, a press keeps focus on the button rather than moving it to Undo. A press at once
        // after Undo is taken for a second press of Undo.
        await page.WaitForTimeoutAsync(600);
        await clear.ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await clear.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForTimeoutAsync(100);
        await Expect(clear).ToBeFocusedAsync();

        // A ZIP code typed after clearing keeps the Undo. Ctrl+Z in a field is the field's own undo, and in the Paste
        // rows dialog it is the dialog's; elsewhere it is Undo.
        var zip = page.GetByLabel("ZIP code");
        await zip.FillAsync(Unlisted);
        await Expect(said).ToBeVisibleAsync();
        await zip.PressAsync("Control+z");
        await Expect(said).ToBeVisibleAsync();
        await Expect(Code(page, 1)).ToBeHiddenAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Paste rows", Exact = true }).ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Paste rows" });
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).FocusAsync();
        await page.Keyboard.PressAsync("Control+z");
        await Expect(said).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
        await said.GetByRole(AriaRole.Button, new() { Name = "Undo" }).FocusAsync();
        await page.Keyboard.PressAsync("Control+z");
        await Expect(said).ToBeHiddenAsync();
        await Expect(Code(page, 2)).ToHaveValueAsync(Cane);
        await Expect(zip).ToHaveValueAsync(Zip);

        await clear.ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await AddLineAsync(page);
        await Expect(said).ToBeHiddenAsync();
    }

    [Fact]
    [Trait("Req", "WS-02")]
    public async Task Units_are_explained_only_where_a_payment_rule_says_what_one_is()
    {
        var page = await OpenAsync();
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU");
        await Expect(page.GetByLabel("Line 1 charge")).ToBeVisibleAsync();
        await Expect(page.Locator(".line").First.GetByText("Units:")).ToHaveCountAsync(0);
        await Expect(page.GetByLabel("Line 1 units")).ToHaveAttributeAsync("placeholder", "1");
    }

    // The synthetic hospital visit: only the OPPS lists and pays it, so in another setting the line and the result say so.
    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "PS-04")]
    [Trait("Req", "WS-03")]
    [Trait("Req", "RESP-01")]
    public async Task A_code_only_a_hospital_outpatient_department_is_paid_for_asks_for_that_setting(int width)
    {
        var page = await OpenAsync(width);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Visit);
        var line = page.Locator(".line").First;
        await Expect(line).ToContainTextAsync($"The fee schedules Breaking B prices from list {Visit} only for a hospital outpatient department. Choose Hospital outpatient as the place of service to see how it is paid.");
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px with the setting shown.");

        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Estimate unavailable" })).ToBeVisibleAsync();
        // A rate typed now would be refused for want of the setting, so none is offered.
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Use your own rate" })).ToHaveCountAsync(0);
        var setting = page.Locator("#setting");
        await setting.SelectOptionAsync("nonFacility");
        await Expect(line).ToContainTextAsync($"The fee schedules Breaking B prices from list {Visit} only for a hospital outpatient department, not for the setting entered. Change the place of service to Hospital outpatient to see how it is paid.");
        // The shortcut prices as the button does: the estimate comes into view with focus on its heading.
        await setting.PressAsync("Control+Enter");
        await Expect(page.Locator("#estimate-heading")).ToBeFocusedAsync();
        // A rate for the setting entered would be refused too, so none is offered.
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Use your own rate" })).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Button, new() { Name = "Change the place of service" }).ClickAsync();
        await Expect(setting).ToBeFocusedAsync();
        await setting.SelectOptionAsync(new SelectOptionValue { Label = "Hospital outpatient (19, 22)" });
        await Expect(page.GetByRole(AriaRole.Combobox, new() { NameRegex = new Regex("^Hospital ") }).First).ToBeVisibleAsync();
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px with a hospital outpatient department chosen.");
        Assert.Empty(await page.ViolationsAsync());
    }

    [Fact]
    [Trait("Req", "WS-06")]
    public async Task Screen_readers_hear_conditional_fields_as_they_appear()
    {
        var page = await OpenAsync();
        await AddLineAsync(page);
        var announced = page.GetByRole(AriaRole.Region, new() { Name = "Lines" }).Locator(":scope > [role=status]");
        await Expect(announced).ToHaveTextAsync(string.Empty);

        await FillLineAsync(page, 1, Cane, "NU");
        await Expect(page.GetByLabel("Line 1 charge")).ToBeVisibleAsync();
        await Expect(announced).ToHaveTextAsync("Line 1 now has a Charge field.");
    }

    [Fact]
    [Trait("Req", "WS-07")]
    public async Task A_marker_clears_when_the_value_returns_to_its_priced_value()
    {
        var page = await PricedAsync();
        var units = page.GetByLabel("Line 1 units");
        await units.FillAsync("2");
        var changed = page.Locator(".line").First.Locator("app-status.marker:not(.unshown)").Filter(new() { HasText = "Changed" });
        await Expect(changed).ToBeVisibleAsync();
        await units.FillAsync(string.Empty);
        await Expect(changed).ToBeHiddenAsync();
        await Expect(page.GetByText("Changes pending")).ToBeHiddenAsync();
    }

    [Fact]
    [Trait("Req", "WS-04")]
    public async Task A_new_code_clears_the_inputs_tied_to_the_old_one()
    {
        var page = await OpenAsync();
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU", units: "2");
        await page.GetByLabel("Line 1 code").BlurAsync();

        await Code(page, 1).FillAsync("E0135");
        await Expect(page.GetByLabel("Line 1 modifiers, separated by spaces")).ToHaveValueAsync(string.Empty);
        await Expect(page.GetByLabel("Line 1 units")).ToHaveValueAsync(string.Empty);
        await Expect(page.GetByLabel("Line 1 date of service")).ToHaveValueAsync("2026-05-01");
    }

    // A double click or a quick second tap lands where the first did: on Clear worksheet, which then has nothing to clear,
    // and on Price, which is busy; no other button moves under it (DSN-09, WS-07).
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [InlineData(768)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "RESP-02")]
    public async Task A_second_press_of_Clear_worksheet_or_Price_lands_on_the_same_button(int width)
    {
        var page = await PricedAsync(lines: 2, width: width);
        var chose = false;
        page.FileChooser += (_, _) => chose = true;
        var clear = page.GetByRole(AriaRole.Button, new() { Name = "New claim", Exact = true });
        await clear.ScrollIntoViewIfNeededAsync();
        var before = await ButtonsAsync(page, ".head .buttons button");
        var box = (await clear.BoundingBoxAsync())!;
        await page.Mouse.DblClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));

        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Ready for a new claim" })).ToBeVisibleAsync();
        await Expect(Code(page, 1)).ToBeHiddenAsync();
        await Expect(page.Locator("dialog[open]")).ToHaveCountAsync(0);
        Assert.False(chose, $"The second press opened Import CSV at {width} px.");
        // The note is by the buttons: before them where there is room, else under them.
        await Expect(page.Locator(".cleared")).ToBeInViewportAsync(new() { Ratio = 1 });

        Assert.Equal(before, await ButtonsAsync(page, ".head .buttons button"));

        await page.WaitForTimeoutAsync(600);
        await page.Locator("#undo-clear").ClickAsync();
        await Expect(Code(page, 2)).ToHaveValueAsync(Cane);
        var release = new TaskCompletionSource();
        var requests = 0;
        await page.RouteAsync("**/api/v1/price", async route =>
        {
            requests++;
            await release.Task;
            await route.ContinueAsync();
        });
        var price = page.Locator("#price");
        await page.GetByLabel("Line 1 units").FillAsync("2");
        await price.ScrollIntoViewIfNeededAsync();
        var idle = await ButtonsAsync(page, "#price");
        box = (await price.BoundingBoxAsync())!;
        await page.Mouse.DblClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));

        // Busy, not canceled: Price is where it was, with Cancel beside it.
        await Expect(price).ToHaveAttributeAsync("aria-disabled", "true");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Cancel" })).ToBeVisibleAsync();
        Assert.Equal(idle, await ButtonsAsync(page, "#price"));
        release.SetResult();
        await Expect(page.Locator("#estimate-heading")).ToBeFocusedAsync();

        // A second click 200 ms later at the same spot, after the estimate came into view, lands on nothing that moved there.
        await page.WaitForTimeoutAsync(200);
        await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        await page.WaitForTimeoutAsync(200);
        await Expect(page.Locator("#estimate-heading")).ToBeFocusedAsync();
        Assert.Equal(1, requests);
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
    }

    // Undo pressed twice, by mouse 200 ms apart or by Enter, restores once; its row stays, saying so; a held key repeats
    // nothing (DSN-09, WS-07).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task Undo_pressed_twice_restores_once_and_a_held_key_repeats_nothing(int width)
    {
        var page = await PricedAsync(lines: 2, width: width);
        var clear = page.GetByRole(AriaRole.Button, new() { Name = "New claim", Exact = true });
        await clear.ClickAsync();
        await page.WaitForTimeoutAsync(600);
        var undo = page.Locator("#undo-clear");
        var box = (await undo.BoundingBoxAsync())!;
        await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        await page.WaitForTimeoutAsync(200);
        await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Claim restored." })).ToBeVisibleAsync();
        await Expect(Code(page, 2)).ToHaveValueAsync(Cane);

        // By keyboard: Enter on Clear, then Enter twice on Undo. The second comes 200 ms later by the page's own clock, since
        // a busy computer can take longer than a double press to send it from here.
        await page.WaitForTimeoutAsync(600);
        await clear.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(undo).ToBeFocusedAsync();
        await page.WaitForTimeoutAsync(600);
        await undo.EvaluateAsync(
            "b => { window.pressedAgain = new Promise(done => b.addEventListener('click', () => setTimeout(() => { const on = document.activeElement; on.click(); done(on.id); }, 200), { once: true })); }");
        await page.Keyboard.PressAsync("Enter");
        Assert.Equal("clear-worksheet", await page.EvaluateAsync<string>("() => window.pressedAgain"));
        await page.WaitForTimeoutAsync(200);
        await Expect(clear).ToBeFocusedAsync();
        await Expect(Code(page, 2)).ToHaveValueAsync(Cane);

        // The first edit after Undo moves nothing above the settings: the note's row stays.
        var zip = page.GetByLabel("ZIP code");
        await zip.ScrollIntoViewIfNeededAsync();
        var settings = page.GetByRole(AriaRole.Heading, new() { Name = "Location and settings" });
        var at = (await settings.BoundingBoxAsync())!.Y;
        var field = (await zip.BoundingBoxAsync())!.Y;
        await zip.PressAsync("End");
        await zip.PressSequentiallyAsync("1");
        await page.WaitForTimeoutAsync(200);
        Assert.Equal(at, (await settings.BoundingBoxAsync())!.Y);
        Assert.Equal(field, (await zip.BoundingBoxAsync())!.Y);
        await zip.PressAsync("Backspace");

        // Ctrl+Z at once after Clear worksheet is its Undo: a key of its own, never a second press.
        await page.WaitForTimeoutAsync(600);
        await clear.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForTimeoutAsync(100);
        await page.Keyboard.PressAsync("Control+z");
        await Expect(Code(page, 2)).ToHaveValueAsync(Cane);

        // Enter held on Clear worksheet clears once.
        await page.WaitForTimeoutAsync(600);
        await clear.FocusAsync();
        await page.Keyboard.DownAsync("Enter");
        for (var i = 0; i < 5; i++)
        {
            await page.WaitForTimeoutAsync(150);
            await page.Keyboard.DownAsync("Enter");
        }

        await page.Keyboard.UpAsync("Enter");
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Ready for a new claim" })).ToBeVisibleAsync();
        await Expect(Code(page, 1)).ToBeHiddenAsync();
    }

    // Remove pressed twice removes one line, as the next line moves under the pointer. Focus goes, without scrolling, to
    // the Remove of the line that took its place (WS-04).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "WS-04")]
    [Trait("Req", "DSN-09")]
    public async Task Remove_pressed_twice_removes_one_line(int width)
    {
        var page = await ReadyAsync(lines: 3, width: width);
        var remove = page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" });
        await remove.ScrollIntoViewIfNeededAsync();
        var box = (await remove.BoundingBoxAsync())!;
        await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        await page.WaitForTimeoutAsync(200);
        await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        await page.WaitForTimeoutAsync(300);
        await Expect(page.Locator(".line")).ToHaveCountAsync(2);
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" })).ToBeFocusedAsync();

        // By keyboard: Enter twice removes one more line, and the page does not scroll.
        await page.WaitForTimeoutAsync(600);
        var scrolled = await ScrollAsync(page);
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForTimeoutAsync(300);
        await Expect(page.Locator(".line")).ToHaveCountAsync(1);
        Assert.True(await ScrollAsync(page) <= scrolled, $"The page scrolled down at {width} px.");

        // Removing the last line moves focus to Add a line, where the second press adds nothing and a later one acts.
        await page.WaitForTimeoutAsync(600);
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForTimeoutAsync(300);
        await Expect(page.Locator(".line")).ToHaveCountAsync(0);
        await Expect(page.Locator("#add-line")).ToBeFocusedAsync();
        await page.WaitForTimeoutAsync(600);
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".line")).ToHaveCountAsync(1);
    }

    // The head's row keeps its height from the empty worksheet on: the first line moves nothing above the settings, and
    // "Claim restored." leaves with the next edit (DSN-09).
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task The_first_line_moves_nothing_above_the_settings(int width)
    {
        var page = await OpenAsync(width);
        // Clear worksheet is there from the start, unavailable with nothing to clear.
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "New claim", Exact = true })).ToHaveAttributeAsync("aria-disabled", "true");
        const string Top = "() => document.getElementById('settings-heading').getBoundingClientRect().top + scrollY";
        var at = await page.EvaluateAsync<double>(Top);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "New claim", Exact = true })).ToBeVisibleAsync();
        Assert.Equal(at, await page.EvaluateAsync<double>(Top));
        await Code(page, 1).FillAsync(Cane);

        await page.GetByRole(AriaRole.Button, new() { Name = "New claim", Exact = true }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await page.Locator("#undo-clear").ClickAsync();
        await Expect(page.GetByText("Claim restored.")).ToBeVisibleAsync();
        await page.GetByLabel("ZIP code").FillAsync("1");
        await Expect(page.GetByText("Claim restored.")).ToBeHiddenAsync();
    }

    // A copy and a line added from search are said; a removal said again in the same words is heard again (WS-06).
    [Fact]
    [Trait("Req", "WS-06")]
    [Trait("Req", "WS-04")]
    public async Task Copies_additions_and_repeated_removals_are_said()
    {
        var page = await ReadyAsync(lines: 1);
        var status = page.Locator("section.lines > p.visually-hidden[role=status]");
        await page.EvaluateAsync("() => { window.said = []; new MutationObserver(() => window.said.push(document.querySelector('section.lines > p.visually-hidden[role=status]').textContent.trim())).observe(document.querySelector('section.lines > p.visually-hidden[role=status]'), { subtree: true, childList: true, characterData: true }); }");
        await page.GetByRole(AriaRole.Button, new() { Name = "Duplicate" }).ClickAsync();
        await Expect(status).ToHaveTextAsync(new Regex("^Line 2 added, a copy of line 1\\. It has a Charge field\\.$"));

        var search = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
        await search.FillAsync("cane");
        await Expect(page.GetByRole(AriaRole.Option).Filter(new() { HasText = "Synthetic cane, any material" })).ToBeVisibleAsync();
        await search.PressAsync("ArrowDown");
        await search.PressAsync("Enter");
        await Expect(status).ToHaveTextAsync(new Regex($"^Line 3 added: {Cane}"));

        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 3" }).ClickAsync();
        await Expect(status).ToHaveTextAsync(new Regex("^Line 3 removed"));
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Duplicate" }).Last.ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(3);
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 3" }).ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(2);
        await page.WaitForTimeoutAsync(300);
        var said = await page.EvaluateAsync<string[]>("() => window.said");
        Assert.True(said.Count(s => s.StartsWith("Line 3 removed", StringComparison.Ordinal)) >= 2, "The second removal was not said: " + string.Join(" | ", said));
    }

    // A failed ZIP code lookup is tried again by itself every few seconds, and at once when a field is left: typing moves nothing
    // and the live region stays quiet until an answer comes (GEO-04, DSN-09).
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "GEO-04")]
    [Trait("Req", "DSN-09")]
    public async Task A_failed_ZIP_lookup_is_tried_again_until_it_answers(int width)
    {
        var page = await OpenAsync(width);
        var fail = true;
        await page.RouteAsync("**/api/v1/locations/resolve", async route =>
        {
            if (fail)
            {
                await route.AbortAsync();
            }
            else
            {
                await route.ContinueAsync();
            }
        });
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await Expect(page.GetByText(LookupFailed)).ToBeVisibleAsync();
        await AddLineAsync(page);
        await Expect(page.GetByText(LookupFailed)).ToBeVisibleAsync();
        // The new line has finished sliding in.
        await page.WaitForTimeoutAsync(500);
        await page.EvaluateAsync("() => { window.zipChanges = 0; new MutationObserver(() => window.zipChanges++).observe(document.getElementById('zip-where'), { subtree: true, childList: true, characterData: true }); }");
        var code = Code(page, 1);
        var at = (await code.BoundingBoxAsync())!.Y;
        await code.PressSequentiallyAsync(Cane, new() { Delay = 60 });
        // Long enough for it to be tried again meanwhile, and to fail.
        await page.WaitForRequestAsync("**/api/v1/locations/resolve");
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(0, await page.EvaluateAsync<int>("() => window.zipChanges"));
        Assert.Equal(at, (await code.BoundingBoxAsync())!.Y, 0.5);

        fail = false;
        await code.PressAsync("Tab");
        await Expect(page.Locator("#zip-where")).ToContainTextAsync(State);

        // Nothing touched: the answer comes when Breaking B can be reached again.
        fail = true;
        await page.GetByLabel("ZIP code").FillAsync(RuralZip);
        await Expect(page.GetByText(LookupFailed)).ToBeVisibleAsync();
        fail = false;
        await Expect(page.GetByText(LookupFailed)).ToBeHiddenAsync();
    }

    // Just after it starts, Breaking B still reads its data and answers 503. A page opened then waits for the ZIP code, the rate and
    // the line's fields and shows them, with nothing touched and no failure said (GEO-04, WS-07, WS-08).
    [Fact]
    [Trait("Req", "GEO-04")]
    [Trait("Req", "WS-07")]
    [Trait("Req", "WS-08")]
    public async Task A_page_opened_while_Breaking_B_starts_waits_and_then_answers()
    {
        var page = await OpenAsync();
        var (starting, asked) = (true, 0);
        foreach (var path in new[] { "locations/resolve", "price*", "required-inputs", "codes/search" })
        {
            await page.RouteAsync("**/api/v1/" + path, async route =>
            {
                if (starting)
                {
                    asked++;
                    await route.FulfillAsync(new() { Status = 503, ContentType = "application/problem+json", Headers = new Dictionary<string, string> { ["Retry-After"] = "2" }, Body = """{"type":"/problems/unavailable","reason":"starting","detail":"Breaking B is still starting. Try again in a few seconds."}""" });
                }
                else
                {
                    await route.ContinueAsync();
                }
            });
        }

        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU");
        await Expect(page.GetByText("Looking up this ZIP code… Breaking B is still starting.")).ToBeVisibleAsync();
        await Expect(page.Locator("#zip-where .spinner")).ToBeVisibleAsync();
        await page.LookAsync("starting");
        await page.WaitForTimeoutAsync(1000);
        // One request at a time asks again, so the page does not use up the person's requests before the first answer (API-03).
        var before = asked;
        await page.WaitForTimeoutAsync(2500);
        Assert.InRange(asked - before, 0, 2);
        await Expect(page.GetByText(LookupFailed)).ToHaveCountAsync(0);
        var rate = page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" });
        await Expect(rate).ToContainTextAsync("Finding the rate…");
        starting = false;
        await Expect(page.Locator("#zip-where")).ToContainTextAsync(State);
        await Expect(rate).ToContainTextAsync("$100.00");
        await Expect(page.GetByLabel("Line 1 charge")).ToBeVisibleAsync();
    }

    // A line without an amount, here equipment without a modifier, is left out of the claim's total and named, and its fee
    // schedule is not counted (WS-09). An answer whose request fails says so beside its question, with the answer the amounts
    // are for marked again, so that a press on the other tries again (RES-06).
    [Fact]
    [Trait("Req", "WS-09")]
    [Trait("Req", "RES-06")]
    public async Task A_line_without_an_amount_is_named_beside_the_total_and_a_failed_answer_keeps_its_question()
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        try
        {
            var page = await OpenAsync();
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await AddLineAsync(page);
            await FillLineAsync(page, 1, PhysicianService);
            await AddLineAsync(page);
            await FillLineAsync(page, 2, Cane);
            await page.Locator("#price").ClickAsync();
            var panel = page.Locator("app-price-panel .figures");
            var total = page.GetByRole(AriaRole.Region, new() { Name = "Estimated total" });
            foreach (var part in new[] { panel, total })
            {
                await Expect(part).ToContainTextAsync(new Regex(@"\$[\d.]+\s+to \$[\d.]+"));
            }

            // Named once in each place a person looks: beside the panel's total, and above the estimate's (ENG-09).
            await Expect(panel).ToContainTextAsync("Without line 2: needs a modifier");
            // For want of a modifier: Medicare does not refuse the code (CODE-06).
            var second = page.Locator("app-claim-lines tbody tr").Nth(1);
            await Expect(second).ToHaveTextAsync(new Regex(@"Needs\s+a\s+modifier"));
            await Expect(second).Not.ToContainTextAsync("Not covered");
            await Expect(page.GetByText("For priced lines only. Not included: line 2.")).ToHaveCountAsync(1);
            await Expect(total).Not.ToContainTextAsync("Without line 2");
            await Expect(total).ToContainTextAsync("What Medicare allows for this claim");
            await Expect(total).Not.ToContainTextAsync("fee schedules");

            var which = page.GetByRole(AriaRole.Region, new() { Name = "Which one applies?" });
            var office = which.GetByRole(AriaRole.Button, new() { Name = "Office or home (11, 12)" });
            await office.ClickAsync();
            await Expect(office).ToHaveAttributeAsync("aria-pressed", "true");
            await Expect(page.Locator("app-estimate-set").First).Not.ToContainTextAsync("$45.00");
            // Not sure: the line has its range again, never a reason for having no amount.
            var unsure = which.GetByRole(AriaRole.Button, new() { Name = "Not sure: show both" }).First;
            var first = page.Locator("app-claim-lines tbody tr").First.Locator("td.amount");
            await Expect(first).ToHaveTextAsync(new Regex(@"^\s*\$60\.00\s+to \$62\.00\s*$"));
            await unsure.ClickAsync();
            await Expect(first).ToHaveTextAsync(new Regex(@"^\s*\$45\.00\s+to \$62\.00\s*$"));
            await office.ClickAsync();
            await Expect(first).ToContainTextAsync("$60.00");
            await page.RouteAsync("**/api/v1/price", route => route.FulfillAsync(new() { Status = 500 }));
            await unsure.ClickAsync();
            await Expect(which.GetByRole(AriaRole.Alert)).ToContainTextAsync("Your answer was not priced, so nothing changed.");
            await Expect(office).ToHaveAttributeAsync("aria-pressed", "true");
            await Expect(unsure).ToHaveAttributeAsync("aria-pressed", "false");
            await Expect(first).ToContainTextAsync("$60.00");
            await Expect(page.GetByText("Changes pending")).ToHaveCountAsync(0);
            if (Environment.GetEnvironmentVariable("LOOK") is { } failed)
            {
                await which.ScreenshotAsync(new() { Path = Path.Combine(failed, "answer-failed.png") });
            }

            // Pressed again once Breaking B answers, it is priced. A canceled answer is taken back too, and while one is priced
            // its question says so.
            await page.UnrouteAsync("**/api/v1/price");
            await unsure.ClickAsync();
            await Expect(first).ToHaveTextAsync(new Regex(@"^\s*\$45\.00\s+to \$62\.00\s*$"));
            await Expect(which.GetByText("Your answer was not priced", new() { Exact = false })).ToHaveCountAsync(0);
            var release = new TaskCompletionSource();
            await page.RouteAsync("**/api/v1/price", async route =>
            {
                await release.Task;
                await route.AbortAsync();
            });
            await office.ClickAsync();
            await Expect(which.GetByRole(AriaRole.Status)).ToContainTextAsync("Pricing…");
            if (Environment.GetEnvironmentVariable("LOOK") is { } pricing)
            {
                await page.WaitForTimeoutAsync(500);
                await page.ScreenshotAsync(new() { Path = Path.Combine(pricing, "answer-pricing.png") });
                foreach (var width in new[] { 320, 390 })
                {
                    await page.SetViewportSizeAsync(width, 800);
                    await which.ScreenshotAsync(new() { Path = Path.Combine(pricing, $"answer-pricing-{width}.png") });
                }

                await page.SetViewportSizeAsync(1280, 800);
                await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
                await which.ScreenshotAsync(new() { Path = Path.Combine(pricing, "answer-pricing-dark.png") });
                await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
            }

            await page.Locator("app-price-panel").GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
            await Expect(unsure).ToHaveAttributeAsync("aria-pressed", "true");
            await Expect(which.GetByRole(AriaRole.Status)).ToBeEmptyAsync();
            release.SetResult();

            // On paper the card of who provided the services is whole, so no heading prints over it (DSN-05).
            await page.EmulateMediaAsync(new() { Media = Media.Print });
            Assert.Equal("avoid", await page.Locator("fieldset.clinician").EvaluateAsync<string>("e => getComputedStyle(e).breakInside"));
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                foreach (var format in new[] { "Letter", "A4" })
                {
                    await page.PdfAsync(new() { Path = Path.Combine(folder, $"claim-{format}.pdf"), Format = format });
                }

                await page.EmulateMediaAsync(new() { Media = Media.Screen });
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, "without.png"), FullPage = true });
            }
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // A claim priced while Breaking B starts waits for it, with a ring that turns, so it does not look stuck.
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    public async Task A_claim_priced_while_Breaking_B_starts_shows_that_it_waits(int width)
    {
        var page = await OpenAsync(width);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU");
        var starting = true;
        await page.RouteAsync("**/api/v1/price", route => starting
            ? route.FulfillAsync(new()
            {
                Status = 503,
                ContentType = "application/problem+json",
                Headers = new Dictionary<string, string> { ["Retry-After"] = "1" },
                Body = """{"type":"/problems/unavailable","reason":"starting","detail":"Breaking B is still starting. Try again in a moment."}""",
            })
            : route.ContinueAsync());
        var panel = page.Locator("app-price-panel");
        await page.Locator("#price").ClickAsync();
        await Expect(panel.GetByText("Breaking B is starting…")).ToBeVisibleAsync();
        await Expect(panel.Locator(".spinner")).ToBeVisibleAsync();
        var (words, cancel) = ((await panel.GetByText("Breaking B is starting…").BoundingBoxAsync())!, (await panel.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).BoundingBoxAsync())!);
        Assert.True(words.X + words.Width <= cancel.X, $"The words run into Cancel at {width} px.");
        Assert.True(words.Height < 30, $"The words wrap at {width} px.");
        Assert.False(await page.OverflowsAsync(), await page.PastTheEdgeAsync());
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            foreach (var scheme in new[] { ColorScheme.Dark, ColorScheme.Light })
            {
                await page.EmulateMediaAsync(new() { ColorScheme = scheme });
                await page.WaitForTimeoutAsync(500);
                await panel.ScreenshotAsync(new() { Path = Path.Combine(folder, $"starting-{width}-{scheme}.png") });
            }
        }

        starting = false;
        await Expect(page.Locator("app-line-result").First).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(panel.Locator(".spinner")).ToHaveCountAsync(0);
    }

    // Rates that could not be read are asked for again only while the worksheet is on screen, and when it comes back (WS-08, API-03).
    [Fact]
    [Trait("Req", "WS-08")]
    public async Task Nothing_asks_for_rates_after_the_worksheet_is_left()
    {
        var page = await OpenAsync(1280);
        var (fail, asked) = (true, 0);
        await page.RouteAsync("**/api/v1/price?preview=true", async route =>
        {
            asked++;
            if (fail)
            {
                await route.FulfillAsync(new() { Status = 500 });
            }
            else
            {
                await route.ContinueAsync();
            }
        });
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU");
        var rate = page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" });
        await Expect(rate).ToContainTextAsync("The rate could not be read just now.");
        await page.GetByRole(AriaRole.Link, new() { Name = "Glossary" }).First.ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Glossary", Level = 1 })).ToBeVisibleAsync();
        var before = asked;
        await page.WaitForTimeoutAsync(6500);
        Assert.Equal(before, asked);
        fail = false;
        await page.GoBackAsync();
        await Expect(rate).ToContainTextAsync("$100.00");
    }

    // A press on a neighbouring button, a short way from the first, acts (DSN-09).
    [Fact]
    [Trait("Req", "DSN-09")]
    public async Task A_press_on_a_neighbouring_button_acts()
    {
        var page = await ReadyAsync(lines: 2);
        var duplicate = (await page.GetByRole(AriaRole.Button, new() { Name = "Duplicate" }).First.BoundingBoxAsync())!;
        var remove = (await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).BoundingBoxAsync())!;
        await page.Mouse.ClickAsync(duplicate.X + duplicate.Width - 2, duplicate.Y + (duplicate.Height / 2));
        await page.WaitForTimeoutAsync(150);
        await page.Mouse.ClickAsync(remove.X + 2, remove.Y + (remove.Height / 2));
        await Expect(page.Locator(".line")).ToHaveCountAsync(2);
    }

    // A press on another line's Remove, however soon, acts: only a second press on the same spot or the button focus
    // moved to is held back (DSN-09). Two lines' buttons are on screen together only on a wide screen.
    [Fact]
    [Trait("Req", "WS-04")]
    [Trait("Req", "DSN-09")]
    public async Task A_press_on_another_lines_Remove_acts_at_once()
    {
        var page = await ReadyAsync(lines: 5, width: 1280);
        await page.EvaluateAsync("() => document.getElementById('lines-heading').scrollIntoView({ block: 'start' })");
        await ClickCenterAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }));
        await page.WaitForTimeoutAsync(150);
        await ClickCenterAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Remove line 2" }));
        await Expect(page.Locator(".line")).ToHaveCountAsync(3);
        await page.WaitForTimeoutAsync(150);
        await ClickCenterAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Duplicate" }).Nth(1));
        await Expect(page.Locator(".line")).ToHaveCountAsync(4);
    }

    // Each removal is announced with its line, its code and the lines left, so a repeat is still heard; the last line's
    // Remove puts focus on the way to add one (WS-04, WS-06).
    [Fact]
    [Trait("Req", "WS-04")]
    [Trait("Req", "WS-06")]
    public async Task Each_removal_is_announced_and_the_last_leaves_focus_on_adding_a_line()
    {
        var page = await ReadyAsync(lines: 2, width: 375);
        var status = page.Locator("section.lines > p.visually-hidden[role=status]");
        // The ZIP code's live region stays quiet: removing a line does not look the ZIP code up again.
        await page.EvaluateAsync("() => { window.zipChanges = 0; new MutationObserver(() => window.zipChanges++).observe(document.getElementById('zip-where'), { subtree: true, childList: true, characterData: true }); }");
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        await Expect(status).ToHaveTextAsync(new Regex($"^Line 1 removed: {Cane} NU, 2026-05-01(, 1 unit)?\\. 1 line left\\.$"));
        await page.WaitForTimeoutAsync(600);
        await page.Keyboard.PressAsync("Enter");
        await Expect(status).ToHaveTextAsync(new Regex($"^Line 1 removed: {Cane} NU, 2026-05-01(, 1 unit)?\\. No lines left\\.$"));
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Add a line" })).ToBeFocusedAsync();
        Assert.Equal(0, await page.EvaluateAsync<int>("() => window.zipChanges"));
    }

    // Removing the last of tall priced lines leaves focus on a Remove the person can see (WCAG 2.4.11).
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "WS-04")]
    [Trait("Req", "DSN-09")]
    public async Task Removing_the_last_priced_line_keeps_focus_in_view(int width)
    {
        var page = await PricedAsync(lines: 4, width: width);
        var last = page.GetByRole(AriaRole.Button, new() { Name = "Remove line 4" });
        await last.ScrollIntoViewIfNeededAsync();
        await last.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        var focused = page.GetByRole(AriaRole.Button, new() { Name = "Remove line 3" });
        await Expect(focused).ToBeFocusedAsync();
        await Expect(focused).ToBeInViewportAsync();
    }

    // Duplicate pressed twice makes one copy (DSN-09).
    [Fact]
    [Trait("Req", "WS-04")]
    [Trait("Req", "DSN-09")]
    public async Task Duplicate_pressed_twice_makes_one_copy()
    {
        var page = await ReadyAsync(lines: 2);
        var duplicate = page.GetByRole(AriaRole.Button, new() { Name = "Duplicate" }).First;
        await duplicate.ScrollIntoViewIfNeededAsync();
        var box = (await duplicate.BoundingBoxAsync())!;
        await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        await page.WaitForTimeoutAsync(200);
        await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        await page.WaitForTimeoutAsync(300);
        await Expect(page.Locator(".line")).ToHaveCountAsync(3);
    }

    // Price with a malformed field brings the field into view; a second click there lands on nothing that moved (DSN-09).
    [Theory]
    [InlineData(375)]
    [InlineData(768)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task Price_pressed_twice_with_a_malformed_field_keeps_focus_on_the_field(int width)
    {
        var page = await ReadyAsync(lines: 4, width: width);
        await page.GetByLabel("Line 1 units").FillAsync("0");
        var price = page.Locator("#price");
        await price.ScrollIntoViewIfNeededAsync();
        var box = (await price.BoundingBoxAsync())!;
        await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        await page.WaitForTimeoutAsync(200);
        await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        await page.WaitForTimeoutAsync(300);
        await Expect(page.GetByLabel("Line 1 units")).ToBeFocusedAsync();
        await Expect(page.Locator("details[open] summary").Filter(new() { HasText = "About this code" })).ToHaveCountAsync(0);
    }

    // A click from a key is never taken for a second pointer press, wherever the pointer last was (DSN-09).
    [Fact]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "DSN-03")]
    public async Task A_key_press_is_never_taken_for_a_second_pointer_press()
    {
        var page = await ReadyAsync();
        await page.Mouse.ClickAsync(8, 8);
        await page.Locator("#price").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#estimate-heading")).ToBeFocusedAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Enter the deductible" }).First.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".deductible select").First).ToBeFocusedAsync();
    }

    // Ctrl+Enter in the Paste rows dialog belongs to the dialog: nothing is priced behind it.
    [Fact]
    [Trait("Req", "WS-05")]
    [Trait("Req", "DSN-03")]
    public async Task Ctrl_Enter_in_the_paste_dialog_prices_nothing_behind_it()
    {
        var page = await ReadyAsync();
        var requests = Count(page, "/api/v1/price");
        await page.GetByRole(AriaRole.Button, new() { Name = "Paste rows", Exact = true }).ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Paste rows" });
        await dialog.GetByRole(AriaRole.Textbox).First.PressAsync("Control+Enter");
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(0, requests());
        await Expect(dialog).ToBeVisibleAsync();
    }

    // An estimate that arrives after the person left the worksheet is not brought into view when they come back (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task An_estimate_that_arrives_after_leaving_the_worksheet_takes_no_focus()
    {
        var page = await ReadyAsync();
        var release = new TaskCompletionSource();
        await page.RouteAsync("**/api/v1/price", async route =>
        {
            await release.Task;
            await route.ContinueAsync();
        });
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Contentinfo).GetByRole(AriaRole.Link, new() { Name = "Glossary" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Glossary", Level = 1 })).ToBeVisibleAsync();
        release.SetResult();
        await page.WaitForTimeoutAsync(500);

        await page.GetByRole(AriaRole.Link, new() { Name = "Breaking B" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim" })).ToBeVisibleAsync();
        await page.WaitForTimeoutAsync(500);
        await Expect(page.Locator("#estimate-heading")).Not.ToBeFocusedAsync();
        Assert.Equal(0, await page.EvaluateAsync<int>("() => Math.round(window.scrollY)"));
    }

    [Fact]
    [Trait("Req", "WS-07")]
    public async Task Cancel_returns_to_editing_and_a_late_response_is_discarded()
    {
        var page = await ReadyAsync();
        var release = new TaskCompletionSource();
        await page.RouteAsync("**/api/v1/price", async route =>
        {
            await release.Task;
            try
            {
                await route.ContinueAsync();
            }
            catch (PlaywrightException)
            {
                // The page already gave up on the request.
            }
        });

        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByLabel("Line 1 units")).ToHaveAttributeAsync("readonly", string.Empty);
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true })).ToHaveAttributeAsync("aria-disabled", "true");
        await page.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(page.GetByLabel("Line 1 units")).Not.ToHaveAttributeAsync("readonly", string.Empty);

        // Focus stays with Price, which Cancel stood beside; nothing moves to the estimate.
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true })).ToBeFocusedAsync();

        release.SetResult();
        await page.WaitForTimeoutAsync(500);
        await Expect(page.GetByText("Choose Price claim to see what Medicare pays")).ToBeVisibleAsync();
        await Expect(page.Locator("#estimate-heading")).Not.ToBeFocusedAsync();
    }

    [Fact]
    [Trait("Req", "WS-07")]
    public async Task A_failed_request_keeps_the_draft()
    {
        var page = await ReadyAsync();
        await page.RouteAsync("**/api/v1/price", route => route.AbortAsync());
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Alert)).ToHaveTextAsync("Breaking B could not be reached. Check your connection and try again.");
        await Expect(Code(page, 1)).ToHaveValueAsync(Cane);
    }

    [Fact]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task Price_is_blocked_by_malformed_input_but_not_by_missing_input()
    {
        var page = await OpenAsync();
        var requests = Count(page, "/api/v1/price");
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await AddLineAsync(page);
        await Code(page, 1).FillAsync("E01");
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.Locator(".line .error").GetByText("Enter the five-character procedure code.")).ToBeVisibleAsync();
        await Expect(Code(page, 1)).ToBeFocusedAsync();
        await Expect(Code(page, 1)).ToHaveValueAsync("E01");
        Assert.Equal(0, requests());

        // No modifier: it still prices, as a labeled or unavailable estimate. A person takes longer than the
        // moment a press at the same spot is held back after the page moved (DSN-09).
        await page.WaitForTimeoutAsync(600);
        await Code(page, 1).FillAsync(Cane);
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Reprice claim" })).ToBeVisibleAsync();
        Assert.Equal(1, requests());
    }

    [Fact]
    [Trait("Req", "DSN-09")]
    public async Task Typed_codes_follow_one_rule_for_paste_drop_case_and_spaces()
    {
        var page = await OpenAsync();
        await AddLineAsync(page);
        var code = Code(page, 1);

        await code.FillAsync("e01");
        await Expect(code).ToHaveValueAsync("E01");

        // A paste or drop that would make the code too long is refused whole; the field keeps its value.
        await PasteAsync(code, "E0100 E0135", "paste");
        await Expect(code).ToHaveValueAsync("E01");
        await Expect(page.GetByText("Enter just the five-character procedure code.")).ToBeVisibleAsync();
        await PasteAsync(code, "00 extra", "drop");
        await Expect(code).ToHaveValueAsync("E01");

        await code.FillAsync(string.Empty);
        await PasteAsync(code, "  e0100  ", "paste");
        await Expect(code).ToHaveValueAsync(Cane);
        await Expect(page.GetByText("Enter just the five-character procedure code.")).ToBeHiddenAsync();

        // A synthetic test code, built here so no file holds it, is refused as built.
        await code.FillAsync(string.Concat("TEST", "-", "0001"));
        await code.BlurAsync();
        await Expect(page.GetByText("Enter the five-character procedure code.")).ToBeVisibleAsync();
    }

    // Typed key by key, as a person does: a letter or a second point does nothing. A paste loses its currency sign and commas,
    // and one that would have to be guessed at stays, with its error.
    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "DSN-09")]
    public async Task A_number_takes_no_key_that_can_never_be_right_and_a_paste_is_cleaned_but_never_guessed_at(int width)
    {
        var page = await ReadyAsync(1, width);
        var charge = page.GetByLabel("Line 1 charge");
        var units = page.GetByLabel("Line 1 units");
        var zip = page.GetByLabel("ZIP code");

        await charge.ClickAsync();
        await charge.PressSequentiallyAsync("12abc5.5.0");
        await Expect(charge).ToHaveValueAsync("125.50");
        await units.FillAsync("");
        await units.PressSequentiallyAsync("x2");
        await Expect(units).ToHaveValueAsync("2");
        await zip.FillAsync("");
        await zip.PressSequentiallyAsync("5a3140");
        await Expect(zip).ToHaveValueAsync("53140");

        await charge.FillAsync("");
        await PasteAsync(charge, " $1,234.50\n", "paste");
        await Expect(charge).ToHaveValueAsync("1234.50");
        await charge.BlurAsync();
        await Expect(page.GetByText("Enter dollars and cents, such as 125.50.")).ToHaveCountAsync(0);

        // A space holds nothing back, and Ctrl+Z takes back the cleaned paste, not what is in another field.
        await charge.FillAsync("");
        await charge.PressSequentiallyAsync("1 25");
        await Expect(charge).ToHaveValueAsync("125");
        await charge.FillAsync("");
        await charge.BlurAsync();
        await PasteAsync(charge, "$1,234.50", "paste");
        await Expect(charge).ToHaveValueAsync("1234.50");
        await charge.PressAsync("ControlOrMeta+z");
        await Expect(charge).ToHaveValueAsync("");
        await Expect(page.GetByLabel("Line 1 code")).Not.ToHaveValueAsync("");
        await Expect(zip).ToHaveValueAsync("53140");

        // A comma is kept and named, never dropped, and so is a ZIP code that is too long.
        await units.FillAsync("");
        await units.PressSequentiallyAsync("2,5");
        await Expect(units).ToHaveValueAsync("2,5");
        await units.BlurAsync();
        await Expect(units).ToHaveAttributeAsync("aria-invalid", "true");
        await units.FillAsync("2");
        await zip.FillAsync("");
        await PasteAsync(zip, "12345-67890", "paste");
        await Expect(zip).ToHaveValueAsync("12345-67890");
        await zip.FillAsync("53140");

        // What the browser itself pastes, with nothing to clean, is left alone and checked.
        await page.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        await page.EvaluateAsync("() => navigator.clipboard.writeText('12O.50')");
        await charge.FillAsync("");
        await charge.PressAsync("ControlOrMeta+v");
        await Expect(charge).ToHaveValueAsync("12O.50");
        await charge.BlurAsync();
        await Expect(page.GetByText("Enter dollars and cents, such as 125.50.")).ToBeVisibleAsync();

        // And corrected in place.
        await charge.ClickAsync();
        await charge.PressAsync("Home");
        await charge.PressAsync("ArrowRight");
        await charge.PressAsync("ArrowRight");
        await charge.PressAsync("Delete");
        await charge.PressSequentiallyAsync("0");
        await Expect(charge).ToHaveValueAsync("120.50");
        await Expect(page.GetByText("Enter dollars and cents, such as 125.50.")).ToHaveCountAsync(0);

        Assert.Equal(["decimal", "decimal", "numeric"], await Task.WhenAll(new[] { charge, units, zip }.Select(f => f.GetAttributeAsync("inputmode"))));
    }

    [Fact]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "WS-02")]
    [Trait("Req", "CODE-06")]
    public async Task A_currency_paste_and_a_leading_zero_are_kept_and_conditional_fields_say_why()
    {
        var page = await ReadyAsync();
        await Expect(page.GetByLabel("ZIP code")).ToHaveValueAsync(Zip);
        Assert.StartsWith("0", Zip, StringComparison.Ordinal);

        var charge = page.GetByLabel("Line 1 charge");
        await Expect(charge).ToBeVisibleAsync();
        var why = page.GetByRole(AriaRole.Button, new() { Name = "Why am I being asked this?" }).First;
        await Expect(why).ToHaveAttributeAsync("aria-expanded", "false");
        await why.ClickAsync();
        await Expect(why).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(page.GetByText("Medicare pays on the lesser of the charge and the fee schedule amount.")).ToBeVisibleAsync();

        // The explanation already says what the rule does, so it cites only the rule's CMS sources, as links.
        var explained = page.Locator(".why-text").Filter(new() { HasText = "lesser of the charge" });
        await Expect(explained).ToContainTextAsync("Source:");
        await Expect(explained).Not.ToContainTextAsync("Rule:");
        await Expect(explained.GetByRole(AriaRole.Link).First).ToHaveAttributeAsync("href", new System.Text.RegularExpressions.Regex("^https://"));

        // A press on it leaves it open; one anywhere else, Escape or the keyboard moving on closes it.
        await explained.GetByText("lesser of the charge").ClickAsync();
        await Expect(explained).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Heading, new() { Level = 1 }).ClickAsync();
        await Expect(explained).ToBeHiddenAsync();
        await why.ClickAsync();
        await charge.ClickAsync();
        await Expect(explained).ToBeHiddenAsync();
        await Expect(charge).ToBeFocusedAsync();
        await why.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(explained).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(explained.GetByRole(AriaRole.Link).First).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(explained).ToBeHiddenAsync();
        await Expect(why).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(explained).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Shift+Tab");
        await Expect(explained).ToBeHiddenAsync();

        // The line shows CMS's coverage indicator for the code, or says there is none (CODE-06).
        await Expect(page.Locator("p.hint.coverage")).ToHaveTextAsync("No CMS coverage indicator is published for this code.");

        await charge.FillAsync("$1,080.00");
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(Allowed(page)).ToHaveTextAsync("$100.00");
    }

    [Fact]
    [Trait("Req", "CODE-07")]
    [Trait("Req", "EXP-03")]
    public async Task The_line_shows_the_codes_own_coding_edits_for_reference_before_pricing()
    {
        var page = await ReadyAsync();

        // Folded under the line until asked for: the cane's medically unlikely edit for equipment suppliers, with its row;
        // it changes no amount (synthetic).
        await page.GetByText("About this code", new() { Exact = true }).First.ClickAsync();
        var edits = page.GetByRole(AriaRole.List, new() { Name = "Line 1 coding edits" });
        await Expect(edits).ToContainTextAsync($"Up to 10 units of {Cane} on each claim line (adjudication indicator 1).");
        // The source line names the edit table, so the text does not repeat it.
        await Expect(edits).Not.ToContainTextAsync("data: Up to");
        await Expect(edits).ToContainTextAsync("edit_mue.txt row 1");
        await Expect(page.Locator(".hint.coding-edits")).ToContainTextAsync("CMS coding edits, for reference; they change no amount:");
        Assert.False(await page.OverflowsAsync(), "Scrolls sideways.");

        // CMS's own file names are longer than these, with no space to break at.
        await page.SetViewportSizeAsync(320, 800);
        await edits.Locator(".source").First.EvaluateAsync("e => { e.textContent = 'MCR_MUE_DMESupplierServices_Eff_10-01-2026_AlphaNumeric.txt row 1'; }");
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at 320 px: {await page.PastTheEdgeAsync()}");
    }

    // The synthetic visit at the synthetic hospital, wage index 1: $100.00 allowed (TestWorld).
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Req", "WS-03")]
    public async Task A_hospital_found_by_name_enters_its_ccn_and_prices_the_visit()
    {
        var page = await OpenAsync();
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Visit);
        await page.Locator("#setting").SelectOptionAsync("outpatientHospital");

        // One box, as for a code: a name is typed and chosen, and the box then holds the hospital's CCN, its name under it.
        var search = page.Locator("#worksheet-ccn");
        await Expect(page.Locator("#worksheet-cbsa")).ToBeVisibleAsync();
        await search.FillAsync("synthetic gen");
        await Expect(page.GetByRole(AriaRole.Option).Filter(new() { HasText = "SYNTHETIC GENERAL HOSPITAL" })).ToBeVisibleAsync();
        await search.PressAsync("ArrowDown");
        await search.PressAsync("Enter");
        await Expect(search).ToHaveValueAsync(GeneralCcn);
        await Expect(page.Locator("app-place-search .named")).ToContainTextAsync("SYNTHETIC GENERAL HOSPITAL");

        // With the hospital known, its county is not asked, nor the ZIP code: the hospital is the place.
        await Expect(page.Locator("#worksheet-cbsa")).ToHaveCountAsync(0);

        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(Allowed(page)).ToHaveTextAsync("$100.00");
        Assert.Empty(await page.ViolationsAsync());
    }

    // A CCN typed whole names its hospital with no choosing; text that is no hospital is never priced with, and says so once
    // the box is left; the name comes back with a restored draft (PS-06, DSN-09).
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Req", "DSN-09")]
    public async Task A_typed_CCN_names_its_hospital_and_other_text_is_refused()
    {
        var page = await OpenAsync();
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Visit);
        await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
        var search = page.Locator("#worksheet-ccn");
        await search.PressSequentiallyAsync("synthetic");
        await Expect(page.GetByRole(AriaRole.Listbox, new() { Name = "Hospitals found" })).ToBeVisibleAsync();
        await Expect(page.Locator("#worksheet-ccn-error")).ToHaveCountAsync(0);
        await search.BlurAsync();
        await Expect(page.Locator("#worksheet-ccn-error")).ToHaveTextAsync("Choose a hospital from the list, or enter its six-character CCN.");
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        var prices = Count(page, "/api/v1/price");
        await page.Locator("#price").ClickAsync();
        await Expect(search).ToBeFocusedAsync();
        Assert.Equal(0, prices());

        await search.FillAsync(GeneralCcn.ToLowerInvariant());
        await Expect(page.Locator("app-place-search .named")).ToContainTextAsync("SYNTHETIC GENERAL HOSPITAL");
        await Expect(page.GetByRole(AriaRole.Listbox, new() { Name = "Hospitals found" })).ToBeHiddenAsync();
        await search.BlurAsync();
        await Expect(page.Locator("#worksheet-ccn-error")).ToHaveCountAsync(0);

        await page.ReloadAsync();
        await Expect(page.Locator("app-place-search .named")).ToContainTextAsync("SYNTHETIC GENERAL HOSPITAL");
    }

    // The synthetic visit at a hospital in the synthetic CBSA, wage index 1.1 (TestWorld.ForZipAreas): 60 percent of the
    // $100 rate adjusted, 100 x 0.6 x 1.1 + 100 x 0.4 = $106.00, a labeled estimate without the hospital's CCN.
    [Fact]
    [Trait("Req", "WS-01")]
    [Trait("Req", "PS-06")]
    public async Task A_county_found_by_name_enters_its_cbsa_and_prices_the_visit_with_the_areas_wage_index()
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForZipAreas);
        try
        {
            var page = await OpenAsync();
            await AddLineAsync(page);
            await FillLineAsync(page, 1, Visit);
            await page.Locator("#setting").SelectOptionAsync("outpatientHospital");

            var search = page.Locator("#worksheet-cbsa");
            await search.FillAsync("somewhere xx");
            await Expect(page.GetByRole(AriaRole.Option).Filter(new() { HasText = "SOMEWHERE, XX" })).ToContainTextAsync("Synthetic Urban");
            await search.PressAsync("ArrowDown");
            await search.PressAsync("Enter");
            await Expect(page.Locator("#worksheet-cbsa")).ToHaveValueAsync(new string('7', 5));
            await Expect(page.Locator("app-place-search .named")).ToContainTextAsync("SOMEWHERE, XX");

            await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
            await Expect(page.GetByText("$106.00").First).ToBeVisibleAsync();
            Assert.Empty(await page.ViolationsAsync());
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // A surgery center's rate in the synthetic CBSA, wage index 1.1: 1000 x 0.5 x 1.1 + 1000 x 0.5 = $1,050.00. The ZIP code's
    // area gives it, so the line never asks for a county the claim can be priced without.
    [Fact]
    [Trait("Req", "WS-01")]
    [Trait("Req", "PS-06")]
    public async Task A_surgery_centers_rate_shows_from_the_ZIP_code_without_a_county()
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForSurgeryCenters);
        try
        {
            var page = await OpenAsync();
            await AddLineAsync(page);
            await FillLineAsync(page, 1, Visit);
            await page.Locator("#setting").SelectOptionAsync("asc");
            var rate = page.Locator(".line .rate");
            await Expect(rate).ToContainTextAsync("Choose the county to see the rate");
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await Expect(rate).ToContainTextAsync("$1,050.00");
            await Expect(rate).Not.ToContainTextAsync("county");
            await page.Locator("#price").ClickAsync();
            await Expect(Allowed(page)).ToHaveTextAsync("$1,050.00");

            // A center that missed quality reporting is paid by the lower conversion factor: $1,000 / 50 x 49 = $980, half of it by
            // the area's wage index of 1.1. The box belongs to surgery centers alone.
            var missed = page.GetByLabel("This center missed Medicare's quality reporting");
            await missed.CheckAsync();
            await Expect(rate).ToContainTextAsync("$1,029.00");
            await page.Locator("#price").ClickAsync();
            await Expect(Allowed(page)).ToHaveTextAsync("$1,029.00");
            await page.Locator("#setting").SelectOptionAsync("nonFacility");
            await Expect(missed).ToHaveCountAsync(0);
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // A rental whose month is not entered has a rate and no amount: why is said once, with the button for it, in place of three
    // amounts that each say so, and nothing is said to change an amount there is none of.
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "RES-04")]
    [Trait("Req", "RESP-01")]
    public async Task An_estimate_with_no_amount_says_why_once(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForReview);
        try
        {
            var page = await OpenAsync(width);
            await AddLineAsync(page);
            await FillLineAsync(page, 1, TestWorld.Bed, "RR");
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await page.Locator("#price").ClickAsync();
            var estimate = page.Locator("app-estimate-set");
            await Expect(estimate.Locator(".lacks app-status")).ToHaveTextAsync("Needs the rental month");
            await Expect(estimate.GetByText("Enter the rental month", new() { Exact = false })).ToHaveCountAsync(1);
            await Expect(estimate.GetByText("Unavailable")).ToHaveCountAsync(0);
            await Expect(page.GetByText("could change this amount", new() { Exact = false })).ToHaveCountAsync(0);
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.Locator("app-results").ScreenshotAsync(new() { Path = Path.Combine(folder, $"lacks-{width}.png") });
                await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
                await page.Locator("app-results").ScreenshotAsync(new() { Path = Path.Combine(folder, $"lacks-{width}-dark.png") });
            }

            await estimate.GetByRole(AriaRole.Button, new() { Name = "Enter the rental month" }).ClickAsync();
            var month = page.GetByLabel("Line 1 rental month", new() { Exact = false });
            await Expect(month).ToBeFocusedAsync();
            await month.SelectOptionAsync("Months 1 to 3");
            await page.Locator("#price").ClickAsync();
            await Expect(Allowed(page)).ToHaveTextAsync("$50.00");
            await Expect(estimate.Locator(".lacks")).ToHaveCountAsync(0);
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // PS-01, WS-02: a nutrition pump asks only whether its 15 months are over, and a laboratory's trip how many patients
    // it was for. The pump is $100.00 a month (synthetic); the trip is the Claims Processing Manual's formula (chapter 16,
    // 60.2), 20 miles x the 2026 rate of $1.25 / 4 patients = $6.25.
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "PS-01")]
    [Trait("Req", "WS-02")]
    [Trait("Req", "RESP-01")]
    public async Task A_nutrition_pump_and_a_laboratorys_trip_ask_what_they_need(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForNutritionAndTravel);
        try
        {
            var page = await OpenAsync(width);
            await AddLineAsync(page);
            await FillLineAsync(page, 1, TestWorld.Pump, "RR");
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            var month = page.GetByLabel("Line 1 rental month", new() { Exact = false });
            await Expect(month.Locator("option")).ToHaveTextAsync(["Choose", "Months 1 to 15", "After month 15"]);
            await page.Locator("#price").ClickAsync();
            await Expect(Allowed(page)).ToHaveTextAsync("$100.00");
            await month.SelectOptionAsync("After month 15");
            await page.Locator("#price").ClickAsync();
            await Expect(page.Locator("app-estimate-set")).ToContainTextAsync("Not paid");

            // Final, so the panel does not promise an estimate or something to do (RES-04).
            await Expect(page.Locator("app-price-panel")).ToContainTextAsync("Medicare pays nothing for this claim. The reasons are below.");
            await Expect(page.Locator("app-price-panel")).Not.ToContainTextAsync("No estimate yet");
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync("Not paid");
            await page.LookAsync($"pays-nothing-{width}");
            await month.SelectOptionAsync("Months 1 to 15");

            await AddLineAsync(page);
            await FillLineAsync(page, 2, TestWorld.Travel);
            await page.GetByLabel("Line 2 units", new() { Exact = false }).FillAsync("20");
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 2 Medicare rate" })).ToContainTextAsync("Enter the number of patients to see the rate");
            await page.GetByLabel("Line 2 patients on the trip", new() { Exact = false }).FillAsync("4");
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 2 Medicare rate" })).ToContainTextAsync("$6.25");

            // Typed as a spreadsheet writes it, a number of units is read as one (DSN-09).
            await page.GetByLabel("Line 2 units", new() { Exact = false }).FillAsync("2,000");
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 2 Medicare rate" })).ToContainTextAsync("$625.00");
            await page.GetByLabel("Line 2 units", new() { Exact = false }).FillAsync("20");
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 2 Medicare rate" })).ToContainTextAsync("$6.25");
            await page.Locator("#price").ClickAsync();
            await Expect(page.Locator("app-estimate-set")).ToContainTextAsync("$6.25");
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            await page.LookAsync($"nutrition-travel-{width}");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // PS-01: a critical access hospital that bills for its clinicians. At the facility rate, 1.5 x $30.00 = $45.00 allowed; the
    // patient's 20 percent is $9.00, and Medicare's $36.00 becomes 36.00 x 1.15 = $41.40, less 2 percent $40.57 (chapter 4,
    // 250.2, on the synthetic rate). A clinic visit is the hospital's own service, paid at cost.
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "PS-01")]
    [Trait("Req", "RESP-01")]
    public async Task A_critical_access_hospital_is_paid_more_for_its_clinicians_and_its_cost_for_the_rest(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForQualifyingStatus);
        try
        {
            var page = await OpenAsync(width);
            await AddLineAsync(page);
            await FillLineAsync(page, 1, TestWorld.PhysicianService);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await page.GetByLabel("Place of service").SelectOptionAsync("Critical access hospital");
            await Expect(page.Locator("#setting-hint")).ToHaveTextAsync("For a hospital that bills Medicare for its clinicians (Method II). If they bill for themselves, choose Facility.");
            await AddLineAsync(page);
            await FillLineAsync(page, 2, TestWorld.Visit);
            await page.Locator("#price").ClickAsync();
            var estimate = page.Locator("app-estimate-set");
            await Expect(estimate).ToContainTextAsync("Paid at cost");
            await estimate.GetByRole(AriaRole.Group, new() { NameRegex = new("qualifying participant") }).GetByText("No", new() { Exact = true }).ClickAsync();

            // The fields are locked while the answer is priced, from the next time the page is drawn: a change made before that is dropped.
            await Expect(page.Locator("app-price-panel")).Not.ToContainTextAsync("Which one applies");
            await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("Met");
            await page.Locator("#price").ClickAsync();
            await Expect(estimate).ToContainTextAsync("$40.57");
            await Expect(estimate).ToContainTextAsync("$9.00");
            await Expect(estimate).ToContainTextAsync("add up to more than the allowed amount");
            await Expect(page.Locator("app-price-panel")).ToContainTextAsync("Medicare pays this hospital 15 percent more for clinicians");
            await Expect(page.Locator("app-price-panel")).Not.ToContainTextAsync("not assigned");
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync("$45.00");
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 2 Medicare rate" })).ToContainTextAsync("Paid at cost");
            await page.LookAsync($"critical-access-{width}");
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");

            // Nothing but the hospital's own services: there is no total to be left out of, and nothing to enter.
            await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
            await page.Locator("#price").ClickAsync();
            await Expect(page.Locator("app-price-panel")).ToContainTextAsync("so there is no amount to estimate");
            var result = page.Locator("app-results");
            await Expect(result).ToContainTextAsync("Paid at cost");
            await Expect(result).Not.ToContainTextAsync("Estimate unavailable");
            await AddLineAsync(page);
            await FillLineAsync(page, 2, TestWorld.Visit);
            await page.Locator("#price").ClickAsync();
            await Expect(page.Locator("#estimate, app-estimate-set").First).ToContainTextAsync("Paid at cost");
            await Expect(page.Locator("app-price-panel")).ToContainTextAsync("its cost for everything here");
            await Expect(result).Not.ToContainTextAsync("Estimate unavailable");
            await Expect(result).Not.ToContainTextAsync("so the totals leave");
            await page.LookAsync($"critical-access-cost-{width}");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // A capped rental asks which months the line is in, until a modifier says it; where the two disagree, the question stays with
    // what to change. The bed is $50.00 a month (synthetic), and 75 percent of it from month 4 (42 CFR 414.229(b)).
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "WS-02")]
    [Trait("Req", "RESP-01")]
    public async Task The_rental_month_is_chosen_until_a_modifier_gives_it(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForReview);
        try
        {
            var page = await OpenAsync(width);
            async Task LookAsync(string name)
            {
                Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
                if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
                {
                    await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"month-{name}-{width}.png"), FullPage = true });
                }
            }

            await AddLineAsync(page);
            await FillLineAsync(page, 1, TestWorld.Bed, "RR");
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            var month = page.GetByLabel("Line 1 rental month", new() { Exact = false });
            await Expect(month.Locator("option")).ToHaveTextAsync(["Choose", "Months 1 to 3", "Months 4 to 13", "After month 13"]);
            await month.SelectOptionAsync("Months 4 to 13");
            await page.Locator("#price").ClickAsync();
            await Expect(Allowed(page)).ToHaveTextAsync("$37.50");
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync("$37.50");
            await LookAsync("chosen");

            var modifiers = page.GetByLabel("Line 1 modifiers", new() { Exact = false });
            await modifiers.FillAsync("RR KJ ");
            await Expect(page.GetByText("Rental month: 4 to 13, from modifier KJ")).ToBeVisibleAsync();
            await Expect(month).ToHaveCountAsync(0);
            await LookAsync("said");

            // Without the modifier the question is back, with the answer it had.
            await modifiers.FillAsync("RR ");
            await Expect(month).ToHaveValueAsync("4");

            await modifiers.FillAsync("RR KH ");
            await Expect(page.GetByText("KH means month 1. Change the rental month or the modifier.")).ToBeVisibleAsync();
            await Expect(month).ToHaveAttributeAsync("aria-invalid", "true");
            await LookAsync("conflict");
            await month.SelectOptionAsync("Months 1 to 3");
            await Expect(page.GetByText("Rental month: 1, from modifier KH")).ToBeVisibleAsync();
            await page.Locator("#price").ClickAsync();
            await Expect(Allowed(page)).ToHaveTextAsync("$50.00");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    [Fact]
    [Trait("Req", "GEO-04")]
    public async Task A_ZIP_code_CMS_does_not_list_is_never_replaced()
    {
        var page = await OpenAsync();
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU");
        await page.GetByLabel("ZIP code").FillAsync(Unlisted);
        await Expect(page.GetByText(NotListed)).ToBeVisibleAsync();
        await Expect(page.GetByLabel("ZIP code")).ToHaveValueAsync(Unlisted);
        await page.GetByLabel("ZIP code").FillAsync(string.Empty);
        await Expect(page.GetByText(NotListed)).ToHaveCountAsync(0);
    }

    private const string NotListed = "Medicare has no such ZIP code. Make sure it is correct.";

    // The panel names what stands between the claim and its estimate, never how many lines there are or that something is
    // wrong somewhere; what Price claim could not do is said once, in the same place (WS-07, DSN-09).
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task The_panel_names_what_is_missing(int width)
    {
        var page = await OpenAsync(width);
        var panel = page.Locator("app-price-panel");
        var list = panel.Locator(".todo li");
        var wide = width >= 1280;
        async Task LookAsync(string name)
        {
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"panel-{name}-{width}.png") });
                await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
                await page.WaitForTimeoutAsync(500);
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"panel-{name}-{width}-dark.png") });
                await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
            }
        }

        await Expect(panel).ToContainTextAsync("Nothing to price yet");
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane);
        await Expect(panel).ToContainTextAsync("Not ready to price");
        await Expect(list).ToHaveTextAsync(["Enter the ZIP code.", "Line 1: add modifier NU."]);
        await LookAsync("zip");

        var button = page.Locator("#price");
        var before = (await button.BoundingBoxAsync())!;
        await button.ClickAsync();
        await Expect(panel.GetByRole(AriaRole.Alert)).ToHaveTextAsync("Enter the ZIP code. Line 1: add modifier NU.");
        await Expect(page.GetByLabel("ZIP code")).ToBeFocusedAsync();
        if (wide)
        {
            await Expect(panel.Locator(".todo")).ToHaveClassAsync(new Regex("asked"));
            var after = (await button.BoundingBoxAsync())!;
            var scrolled = await page.EvaluateAsync<double>("() => scrollY");
            Assert.True(Math.Abs(after.Height - before.Height) < 1, $"The button changed at {width} px, scrolled {scrolled}.");
            Assert.True((await panel.Locator(".notice").BoundingBoxAsync())!.Width < 2, "The panel said it twice.");
        }

        await LookAsync("asked");
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await Expect(panel).ToContainTextAsync("Almost ready to price");
        await Expect(list).ToHaveTextAsync(["Line 1: add modifier NU."]);

        await AddLineAsync(page);
        await Expect(list).ToHaveTextAsync(["Line 1: add modifier NU.", "Line 2: enter the procedure code."]);
        await FillLineAsync(page, 2, Cane, "NU");
        await page.GetByLabel("Line 2 units").FillAsync("0");
        await page.GetByLabel("Line 2 units").BlurAsync();
        await Expect(list).ToHaveTextAsync(["Line 1: add modifier NU.", "Line 2: correct the units."]);
        await LookAsync("several");
        await page.GetByLabel("Line 2 units").FillAsync("1");
        await page.GetByLabel("Line 1 modifiers", new() { Exact = false }).FillAsync("NU ");
        await Expect(panel).ToContainTextAsync("Ready to price");
        await Expect(list).ToHaveCountAsync(0);
        await LookAsync("ready");
    }

    [Fact]
    [Trait("Req", "WS-07")]
    public async Task A_draft_is_restored_for_the_same_account_and_deleted_for_another()
    {
        var page = await ReadyAsync(identity: "draft-owner");
        await page.ReloadAsync();
        await Expect(page.GetByText("Your claim was restored")).ToBeVisibleAsync();
        await Expect(Code(page, 1)).ToHaveValueAsync(Cane);

        await page.SetExtraHTTPHeadersAsync(new Dictionary<string, string> { [Identity.DevelopmentSignIn.IdentityHeader] = "someone-else" });
        await page.ReloadAsync();
        await Expect(page.GetByText("Add a line", new() { Exact = false }).First).ToBeVisibleAsync();
        await Expect(page.GetByText("Your claim was restored")).ToBeHiddenAsync();
        Assert.Null(await page.EvaluateAsync<string?>("sessionStorage.getItem('breakingb.draft')"));
    }

    [Fact]
    [Trait("Req", "WS-07")]
    public async Task Signing_out_in_one_tab_clears_another_and_Back_shows_nothing()
    {
        var page = await ReadyAsync();
        var other = await page.Context.NewPageAsync();
        await other.GotoAsync("/");
        await AddLineAsync(other);
        await Expect(Code(other, 1)).ToBeVisibleAsync();

        await page.GotoAsync("/no-such-page");
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Signed out" })).ToBeVisibleAsync();
        await Expect(other.GetByRole(AriaRole.Heading, new() { Name = "Signed out" })).ToBeVisibleAsync();
        await Expect(other.Locator(".line")).ToHaveCountAsync(0);

        await page.GoBackAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Signed out" })).ToBeVisibleAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(0);
    }

    [Fact]
    [Trait("Req", "WS-07")]
    public async Task A_tab_reopened_after_sign_out_and_a_new_sign_in_restores_no_draft()
    {
        var page = await ReadyAsync();
        var draft = await page.EvaluateAsync<string>("sessionStorage.getItem('breakingb.draft')");
        Assert.NotNull(draft);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();

        // A reopened tab gets its session storage back, holding the draft saved before the sign-out.
        var reopened = await page.Context.NewPageAsync();
        await reopened.AddInitScriptAsync($"sessionStorage.setItem('breakingb.draft', {System.Text.Json.JsonSerializer.Serialize(draft)});");
        await reopened.GotoAsync("/");
        await Expect(reopened.GetByRole(AriaRole.Heading, new() { Name = "Signed out" })).ToBeVisibleAsync();
        await reopened.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await Expect(reopened.GetByRole(AriaRole.Heading, new() { Name = "Price a claim" })).ToBeVisibleAsync();
        await Expect(reopened.Locator(".line")).ToHaveCountAsync(0);
        await Expect(reopened.GetByText("Your claim was restored")).ToBeHiddenAsync();

        // The one local person signed in again, so a tab opened from now on does not ask.
        var next = await page.Context.NewPageAsync();
        await next.GotoAsync("/");
        await Expect(next.GetByRole(AriaRole.Heading, new() { Name = "Price a claim" })).ToBeVisibleAsync();
        await Expect(next.Locator(".line")).ToHaveCountAsync(0);
    }

    [Theory]
    [MemberData(nameof(Screens))]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "RESP-01")]
    [Trait("Req", "RESP-04")]
    public async Task A_priced_worksheet_passes_automated_accessibility_checks_without_sideways_scrolling(int width, ColorScheme scheme)
    {
        var page = await PricedAsync(width: width, scheme: scheme);
        await page.GetByRole(AriaRole.Button, new() { Name = "Why am I being asked this?" }).First.ClickAsync();
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    public static TheoryData<int, ColorScheme> Screens()
    {
        var data = new TheoryData<int, ColorScheme>();
        foreach (var width in Pages.Widths)
        {
            data.Add(width, ColorScheme.Light);
            data.Add(width, ColorScheme.Dark);
        }

        return data;
    }

    /// <summary>A ZIP code in no CMS file here (synthetic).</summary>
    private static string Unlisted => 99.ToString("D5", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<IPage> OpenAsync(int width = 1280, ColorScheme scheme = ColorScheme.Light, string? identity = null, bool touch = false)
    {
        var page = await web.OpenAsync(width, scheme, identity: identity ?? $"worksheet-{Guid.NewGuid():N}", touch: touch);

        // The synthetic data covers 2026, so the browser's today, the default date of service, is in it.
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim" })).ToBeVisibleAsync();
        return page;
    }

    /// <summary>A worksheet with lines of the cane with NU on <see cref="Day"/> in state XX, ready to price.</summary>
    private async Task<IPage> ReadyAsync(int lines = 1, int width = 1280, ColorScheme scheme = ColorScheme.Light, string? identity = null, bool touch = false)
    {
        var page = await OpenAsync(width, scheme, identity, touch);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        for (var n = 1; n <= lines; n++)
        {
            await AddLineAsync(page);
            await FillLineAsync(page, n, Cane, "NU");
        }

        await Expect(page.GetByLabel("Line 1 charge")).ToBeVisibleAsync();
        return page;
    }

    private async Task<IPage> PricedAsync(int lines = 1, int width = 1280, ColorScheme scheme = ColorScheme.Light, bool touch = false)
    {
        var page = await ReadyAsync(lines, width, scheme, touch: touch);
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Reprice" })).ToBeVisibleAsync();
        return page;
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "DSN-04")]
    [Trait("Req", "DSN-09")]
    public async Task Typing_modifiers_neither_moves_the_page_nor_shows_an_error_before_leaving_the_field(int width)
    {
        var page = await OpenAsync(width);
        await AddLineAsync(page);
        await FillLineAsync(page, 1, code: Cane, modifiers: "NU");
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        var field = page.GetByLabel("Line 1 modifiers, separated by spaces");
        await field.FillAsync(string.Empty);
        await field.BlurAsync();
        await field.ClickAsync();
        await Expect(page.GetByLabel("Part B deductible, 2026")).ToBeVisibleAsync();
        // Clear of the panel along the window's bottom, so typing has nothing to bring into view.
        await field.EvaluateAsync("f => f.scrollIntoView({ block: 'center' })");
        await page.WaitForTimeoutAsync(500);
        var start = await PlaceAsync(page);

        // A word part-typed matches no modifier: nothing moves and no error shows until the field is left (DSN-09).
        foreach (var key in new[] { "N", "U", " ", "R", "T", " ", "L" })
        {
            await field.PressSequentiallyAsync(key);
            await page.WaitForTimeoutAsync(400);
            Assert.Equal(start, await PlaceAsync(page));
            await Expect(page.Locator("#modifiers-" + await LineKeyAsync(page) + "-error")).ToHaveCountAsync(0);
        }
    }

    // A field on screen never moves: the ZIP code, the deductible and the place of service are there from the start, each
    // under its own label, and what a code or a choice adds comes after them (DSN-09, WS-03).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "WS-03")]
    public async Task Fields_a_choice_adds_come_after_those_already_there(int width)
    {
        var page = await OpenAsync(width);
        const string Fields = """
            () => [...document.querySelectorAll('.settings > .field, .settings > fieldset, .settings > details')].map(f => {
              const r = f.getBoundingClientRect();
              return [f.querySelector('label, legend, summary').textContent.trim().split(/\s{2,}|\n/)[0], Math.round(r.left), Math.round(r.top + scrollY)].join(' ');
            })
            """;
        var before = await page.EvaluateAsync<string[]>(Fields);
        Assert.StartsWith("ZIP code", before[0], StringComparison.Ordinal);
        Assert.StartsWith("Place of service", before[1], StringComparison.Ordinal);
        Assert.StartsWith("Part B deductible, 2026", before[2], StringComparison.Ordinal);
        await Expect(page.GetByLabel("Part B deductible, 2026")).ToHaveValueAsync("unknown");

        async Task SameAsync(string when)
        {
            await page.WaitForTimeoutAsync(500);
            var now = await page.EvaluateAsync<string[]>(Fields);
            Assert.Equal(before[..3], now[..3]);
            Assert.True(now.Length >= before.Length, when);
        }

        await AddLineAsync(page);
        await FillLineAsync(page, 1, Visit);
        await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).Not.ToHaveTextAsync(string.Empty);
        await SameAsync("a code was entered");
        await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
        await Expect(page.Locator("#worksheet-ccn")).ToBeVisibleAsync();
        await SameAsync("the hospital is asked for");
        var added = await page.EvaluateAsync<bool>("() => document.getElementById('worksheet-ccn').getBoundingClientRect().top >= document.getElementById('setting').getBoundingClientRect().bottom");
        Assert.True(added, "The hospital is not under the place of service.");
        await page.Locator("#setting").SelectOptionAsync(string.Empty);
        await SameAsync("the place of service was taken back");
        await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("partlyMet");
        await Expect(page.GetByLabel("Amount left to pay, 2026")).ToBeVisibleAsync();
        await SameAsync("the amount left is asked for");
        await AddLineAsync(page);
        await page.GetByLabel("Line 2 date of service").FillAsync("2025-05-01");
        await Expect(page.GetByLabel("Part B deductible, 2025")).ToBeVisibleAsync();
        var place = (await page.EvaluateAsync<string[]>(Fields))[1];
        Assert.Equal(before[1], place);
    }

    // A date typed by keyboard passes through years such as 0002: none asks for a deductible or a rate, or moves a field.
    [Fact]
    [Trait("Req", "WS-02")]
    [Trait("Req", "DSN-09")]
    public async Task A_date_being_typed_asks_for_nothing_yet()
    {
        var page = await ReadyAsync(2);
        await page.EvaluateAsync(
            """
            () => {
              window.years = new Set();
              new MutationObserver(() => document.querySelectorAll('.deductible > label').forEach(l => window.years.add(l.textContent.trim().split(/\s{2,}/)[0])))
                .observe(document.body, { childList: true, subtree: true, characterData: true });
            }
            """);
        var date = page.GetByLabel("Line 2 date of service");
        await date.FocusAsync();
        await date.PressSequentiallyAsync("05012025", new() { Delay = 120 });
        await Expect(date).ToHaveValueAsync("2025-05-01");
        await Expect(page.GetByLabel("Part B deductible, 2025")).ToBeVisibleAsync();
        var seen = await page.EvaluateAsync<string[]>("() => [...window.years]");
        Assert.All(seen, y => Assert.Matches("20(25|26)", y));
    }

    // An answer about one year's deductible is not another year's: the box for the line's year says why it is empty.
    [Fact]
    [Trait("Req", "ADJ-07")]
    public async Task A_deductible_answer_stays_with_its_year()
    {
        var page = await ReadyAsync(1);
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-05-01");
        await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("met");
        await page.GetByLabel("Line 1 date of service").FillAsync("2025-05-01");
        await Expect(page.GetByLabel("Part B deductible, 2025")).ToHaveValueAsync("unknown");
        await Expect(page.Locator("#deductible-hint")).ToHaveTextAsync("Your answer was for 2026. Each year has its own deductible.");
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-05-01");
        await Expect(page.GetByLabel("Part B deductible, 2026")).ToHaveValueAsync("met");
        await Expect(page.Locator("#deductible-hint")).ToHaveTextAsync("What the patient pays first each year.");
    }

    // A code with several rates, for the place and the clinician, moves neither its own box nor what is under it.
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "WS-08")]
    [Trait("Req", "DSN-09")]
    public async Task A_code_with_four_rates_moves_nothing(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        try
        {
            var page = await OpenAsync(width);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await AddLineAsync(page);
            await page.GetByLabel("Line 1 date of service").FillAsync(Day);
            var code = Code(page, 1);
            const string At = "e => e.getBoundingClientRect().top + scrollY";
            // The new line has finished sliding in.
            await page.WaitForTimeoutAsync(500);
            var before = await code.EvaluateAsync<double>(At);
            await code.FillAsync(PhysicianService);
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync("The place and the clinician decide which.");
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync(new Regex(@"\$[\d.,]+ to \$"));
            Assert.Equal(before, await code.EvaluateAsync<double>(At), 1.0);
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // As after New claim, which keeps the place: the clinician alone decides, and both rates are named (WS-08).
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "WS-08")]
    [Trait("Req", "DSN-09")]
    public async Task A_code_with_two_rates_shows_both_and_moves_nothing(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        try
        {
            var page = await OpenAsync(width);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await page.Locator("#setting").SelectOptionAsync("nonFacility");
            await AddLineAsync(page);
            await page.GetByLabel("Line 1 date of service").FillAsync(Day);
            var code = Code(page, 1);
            const string At = "e => e.getBoundingClientRect().top + scrollY";
            // The new line has finished sliding in.
            await page.WaitForTimeoutAsync(500);
            var before = await code.EvaluateAsync<double>(At);
            await code.FillAsync(PhysicianService);
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync("APM participant");
            Assert.Equal(before, await code.EvaluateAsync<double>(At), 1.0);
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // Choosing an answer changes the amounts and nothing else: the question stays where it is on every frame, nothing says
    // that changes are pending, no button dims, and an open calculation stays open (RES-06, DSN-09).
    // With a second line, an answer settles who pays the whole claim, and the total above the question gains those amounts;
    // with many units the amounts are of five digits. Scroll anchoring, which some browsers lack, is off: it would hide
    // that what is above the question changed height. What is below it, down to the first fee schedule, stays as well.
    [Theory]
    [InlineData(320, 1)]
    [InlineData(768, 1)]
    [InlineData(1280, 1)]
    [InlineData(320, 2)]
    [InlineData(375, 2)]
    [InlineData(390, 2)]
    [InlineData(412, 2)]
    [InlineData(700, 2)]
    [InlineData(768, 2)]
    [InlineData(1024, 2)]
    [InlineData(1100, 2)]
    [InlineData(1280, 2)]
    [InlineData(320, 2, "25")]
    [InlineData(320, 2, "250")]
    [InlineData(320, 2, "2500")]
    [InlineData(375, 2, "2500")]
    [InlineData(390, 2, "250")]
    [InlineData(768, 2, "250")]
    [InlineData(430, 3)]
    [InlineData(600, 3)]
    [Trait("Req", "RES-06")]
    [Trait("Req", "DSN-09")]
    public async Task Choosing_an_answer_moves_nothing(int width, int lines, string units = "")
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        try
        {
            var page = await OpenAsync(width);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await AddLineAsync(page);
            await FillLineAsync(page, 1, PhysicianService);
            if (lines >= 2)
            {
                await AddLineAsync(page);
                await FillLineAsync(page, 2, Cane, "NU");
            }

            // A line with no amount, which the panel names under the total.
            if (lines == 3)
            {
                await AddLineAsync(page);
                await FillLineAsync(page, 3, Cane);
            }

            if (units.Length > 0)
            {
                await page.GetByLabel("Line 1 units").FillAsync(units);
            }

            await page.Locator("#price").ClickAsync();
            var which = page.GetByRole(AriaRole.Region, new() { Name = "Which one applies?" });
            await Expect(which).ToBeVisibleAsync();
            // Slow enough that whatever shows while it prices is seen.
            await page.RouteAsync("**/api/v1/price", async route =>
            {
                await Task.Delay(150, TestContext.Current.CancellationToken);
                await route.ContinueAsync();
            });
            await page.WaitForTimeoutAsync(800);
            if (Environment.GetEnvironmentVariable("LOOK") is { } look)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(look, $"answers-{width}-{lines}{units}.png"), FullPage = false });
                await page.Locator(".claim-lines").ScreenshotAsync(new() { Path = Path.Combine(look, $"lines-{width}-{lines}{units}.png") });
                await page.Locator("app-price-panel").ScreenshotAsync(new() { Path = Path.Combine(look, $"panel-{width}-{lines}{units}.png") });
            }

            // Every answer is in view, so no press has to scroll to one.
            await which.EvaluateAsync("e => e.scrollIntoView({ block: 'start', behavior: 'instant' })");
            await page.WaitForTimeoutAsync(200);
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px: {await page.PastTheEdgeAsync()}");
            await page.EvaluateAsync("""
                () => {
                  document.documentElement.style.overflowAnchor = 'none';
                  const seen = { below: new Set(), panel: new Set(), tops: new Set(), pending: 0, dimmed: 0, words: new Set(), errors: 0 };
                  window.seen = seen;
                  window.addEventListener('error', () => seen.errors++);
                  const look = () => {
                    const box = document.querySelector('.which');
                    seen.tops.add(box ? Math.round(box.getBoundingClientRect().top) : 'gone');
                    seen.below.add(box ? ['app-claim-lines', '.group'].map((s) => document.querySelector(s)).map((e) => (e ? Math.round(e.getBoundingClientRect().top + scrollY) : '')).join(' ') : 'gone');
                    seen.words.add(box ? box.querySelector(':scope > p').textContent.trim() + ' ' + Math.round(box.getBoundingClientRect().height) : 'gone');
                    seen.panel.add(Math.round(document.querySelector('app-price-panel .panel').getBoundingClientRect().height));
                    if (document.querySelector('app-results .pending')) seen.pending++;
                    if ([...document.querySelectorAll('app-results button, #price')].some((b) => Number(getComputedStyle(b).opacity) < 1)) seen.dimmed++;
                    requestAnimationFrame(look);
                  };
                  look();
                }
                """);
            foreach (var name in new[] { "Office or home (11, 12)", "Facility, such as a hospital", "Not sure: show both", "Office or home (11, 12)", "No", "Yes" })
            {
                var button = which.GetByRole(AriaRole.Button, new() { Name = name, Exact = true }).First;
                await button.ClickAsync();
                await Expect(button).ToHaveAttributeAsync("aria-pressed", "true");
                await page.WaitForTimeoutAsync(900);
            }

            var seen = await page.EvaluateAsync<string>("""
                () => {
                  const one = (set, what) => (set.size === 1 ? `one ${what}` : JSON.stringify([...set]));
                  return `${one(seen.tops, 'place')}, ${one(seen.below, 'place below')}, ${seen.pending} pending, ${seen.dimmed} dimmed, ${one(seen.words, 'text')}, ${one(seen.panel, 'panel height')}, ${seen.errors} errors`;
                }
                """);
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"answered-{width}-{lines}{units}.png"), FullPage = false });
                await page.Locator(".claim-lines").ScreenshotAsync(new() { Path = Path.Combine(folder, $"lines-{width}-{lines}{units}-answered.png") });
                await page.Locator("app-price-panel").ScreenshotAsync(new() { Path = Path.Combine(folder, $"panel-{width}-{lines}{units}-answered.png") });
            }

            Assert.Equal("one place, one place below, 0 pending, 0 dimmed, one text, one panel height, 0 errors", seen);
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // A claim under two fee schedules: each has its own amount below, only the physician's is a choice, and the panel adds
    // them into the claim's one total (WS-09, RES-06). With a field that is wrong, the answer waits and the field takes focus.
    [Fact]
    [Trait("Req", "RES-06")]
    [Trait("Req", "ENG-09")]
    public async Task Which_one_applies_counts_only_the_amounts_its_answer_decides()
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        try
        {
            var page = await OpenAsync();
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await AddLineAsync(page);
            await FillLineAsync(page, 1, PhysicianService);
            await AddLineAsync(page);
            await FillLineAsync(page, 2, Cane, "NU");
            await page.Locator("#price").ClickAsync();
            var which = page.GetByRole(AriaRole.Region, new() { Name = "Which one applies?" });
            await Expect(which).ToContainTextAsync("Choose an answer to see only the amount that applies.");
            var panel = page.Locator("app-price-panel .figures");
            // One total for the claim, as a range until the answers decide it (WS-09).
            await Expect(panel).ToContainTextAsync("Estimated total");
            await Expect(panel).ToContainTextAsync("Answer “Which one applies?” below to narrow it.");
            await Expect(panel.Locator(".total")).ToHaveTextAsync(new Regex(@"^\s*\$[\d.]+\s+to \$[\d.]+\s*$"));
            // The same total heads the estimate, where Price claim brings the person.
            var total = page.GetByRole(AriaRole.Region, new() { Name = "Estimated total" });
            await Expect(total).ToBeInViewportAsync();
            await Expect(total).ToContainTextAsync(await panel.Locator(".total").InnerTextAsync());
            await Expect(total).ToContainTextAsync("What Medicare allows for this claim, from 2 fee schedules");

            await page.GetByLabel("Line 2 units").FillAsync("0");
            await which.GetByRole(AriaRole.Button, new() { Name = "Office or home (11, 12)" }).ClickAsync();
            await Expect(which).ToBeVisibleAsync();
            await Expect(page.GetByLabel("Line 2 units")).ToBeFocusedAsync();
            await page.GetByLabel("Line 2 units").FillAsync("1");
            await which.GetByRole(AriaRole.Button, new() { Name = "Office or home (11, 12)" }).ClickAsync();
            var parts = page.Locator("app-estimate-set").First.Locator(".group");
            await Expect(parts).ToHaveCountAsync(3);
            // Which part is which, and how to open the folded ones.
            var breakdown = page.GetByRole(AriaRole.Heading, new() { Name = "Breakdown by fee schedule", Level = 3 });
            await Expect(breakdown).ToBeVisibleAsync();
            await Expect(page.GetByText("Select a fee schedule to open or close it.")).ToBeVisibleAsync();

            // A line's own answer is the whole claim's until it is given one, and says which that is (ADJ-10).
            var own = page.GetByLabel("Is this line’s clinician a Qualifying Alternative Payment Model participant?").First;
            await Expect(own.Locator("option").First).ToHaveTextAsync("Same as whole claim (not known)");

            // The question stays with its answer marked, so the answer can be changed or taken back where it was given.
            var office = which.GetByRole(AriaRole.Button, new() { Name = "Office or home (11, 12)" });
            var facility = which.GetByRole(AriaRole.Button, new() { Name = "Facility, such as a hospital" });
            await Expect(office).ToHaveAttributeAsync("aria-pressed", "true");
            await Expect(office).ToBeFocusedAsync();
            await which.GetByRole(AriaRole.Button, new() { Name = "No", Exact = true }).ClickAsync();
            await Expect(parts).ToHaveCountAsync(2);
            await Expect(breakdown).ToBeVisibleAsync();
            await Expect(page.GetByText("Select a fee schedule to open or close it.")).ToBeHiddenAsync();
            await Expect(panel.Locator(".total")).ToHaveTextAsync(new Regex(@"^\s*\$[\d.]+\s*$"));
            await Expect(panel).ToContainTextAsync("What Medicare allows for this claim, from 2 fee schedules");
            await Expect(page.Locator("app-estimate-set").First).Not.ToContainTextAsync("$45.00");
            await facility.ClickAsync();
            await Expect(facility).ToHaveAttributeAsync("aria-pressed", "true");
            await Expect(office).ToHaveAttributeAsync("aria-pressed", "false");
            await Expect(page.Locator("#setting")).ToHaveValueAsync("facility");
            await Expect(page.Locator("app-estimate-set").First).ToContainTextAsync("$45.00");
            Assert.Empty(await page.ViolationsAsync());
            if (Environment.GetEnvironmentVariable("LOOK") is { } look)
            {
                await which.ScreenshotAsync(new() { Path = Path.Combine(look, "which.png") });
            }

            await which.GetByRole(AriaRole.Button, new() { Name = "Not sure: show both" }).First.ClickAsync();
            await Expect(parts).ToHaveCountAsync(3);
            await Expect(page.Locator("#setting")).ToHaveValueAsync("");

            // Once the only line it decides has an answer of its own, the claim's answer changes nothing and is not asked (ADJ-10).
            await Expect(which.GetByRole(AriaRole.Button, new() { Name = "No", Exact = true })).ToHaveAttributeAsync("aria-pressed", "true");
            await own.SelectOptionAsync("qp");
            await page.Locator("#price").ClickAsync();
            await Expect(page.Locator("app-estimate-set").First).ToContainTextAsync("$62.00");
            await Expect(office).ToBeVisibleAsync();
            await Expect(which.GetByRole(AriaRole.Button, new() { Name = "No", Exact = true })).ToHaveCountAsync(0);
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // Why a line has no rate stands while the clinician's percentage is typed, so nothing jumps under the pointer (DSN-09).
    [Fact]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "WS-08")]
    public async Task A_line_without_a_rate_still_says_why_while_the_percentage_is_typed()
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        try
        {
            var page = await OpenAsync(1280);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await AddLineAsync(page);
            await FillLineAsync(page, 1, PhysicianService);
            await AddLineAsync(page);
            await FillLineAsync(page, 2, Cane);
            await page.GetByLabel("Line 2 date of service").FillAsync("2019-05-01");
            var why = page.Locator(".line").Nth(1).GetByText("are not loaded", new() { Exact = false }).First;
            await Expect(why).ToBeVisibleAsync();
            var mips = page.GetByLabel("Merit-based Incentive Payment System (MIPS) adjustment, percent");
            await mips.FocusAsync();
            const string At = "e => e.getBoundingClientRect().top";
            var before = await mips.EvaluateAsync<double>(At);
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync("$");
            foreach (var key in "-2.25")
            {
                await mips.PressAsync(key.ToString());
                // At once, and after the rates have been asked for again.
                Assert.Equal(before, await mips.EvaluateAsync<double>(At), 1.0);
                await Expect(why).ToBeVisibleAsync();
                await page.WaitForTimeoutAsync(450);
                Assert.Equal(before, await mips.EvaluateAsync<double>(At), 1.0);
                await Expect(why).ToBeVisibleAsync();
                // So does the other line's rate.
                await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync("$");
            }
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // While an answer about the claim is not whole, or is wrong and left so, no rate is on its way: the line does not say one is,
    // and keeps the last, dimmed, so that nothing moves (WS-08, DSN-09).
    [Theory]
    [InlineData(1280)]
    [InlineData(320)]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "WS-08")]
    public async Task A_rate_is_said_to_be_on_its_way_only_while_it_is(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        try
        {
            var page = await ReadyAsync(1, width);
            await AddLineAsync(page);
            await FillLineAsync(page, 2, PhysicianService);
            var rate = page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" });
            await Expect(rate).ToContainTextAsync("$100.00");
            var mips = page.Locator("#worksheet-mipsPercent");
            await mips.FillAsync("0");
            await page.WaitForTimeoutAsync(600);
            await Expect(rate).Not.ToContainTextAsync("before your change");
            var line = page.Locator(".line").First;
            var height = await line.EvaluateAsync<double>("e => e.getBoundingClientRect().height");
            var asked = Count(page, "/api/v1/price");
            foreach (var typed in (string[])["-", "-."])
            {
                await mips.FillAsync(typed);
                await page.WaitForTimeoutAsync(500);
                await Expect(rate).ToContainTextAsync("Rate before your change");
                await Expect(rate).ToContainTextAsync("$100.00");
                Assert.Equal(height, await line.EvaluateAsync<double>("e => e.getBoundingClientRect().height"), 1.0);
            }

            Assert.Equal(0, asked());

            // Left so, the field says what to do, and Price claim leads to it.
            await page.Locator("#price").ClickAsync();
            await Expect(mips).ToBeFocusedAsync();
            await Expect(page.Locator("#worksheet-mipsPercent-error")).ToBeVisibleAsync();
            Assert.Equal(0, asked());
            await mips.FillAsync("");
            await Expect(rate).Not.ToContainTextAsync("before your change");
            await Expect(rate).ToContainTextAsync("$100.00");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // A refresh brings back what was typed: a percentage that is wrong stays, says why, and the panel says that an answer is
    // missing, not that rates are on their way (WS-07, WS-08).
    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "WS-08")]
    public async Task A_refresh_with_an_unfinished_answer_says_what_holds_the_rates_back(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        try
        {
            var page = await ReadyAsync(1, width);
            await AddLineAsync(page);
            await FillLineAsync(page, 2, PhysicianService);
            var rate = page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" });
            await Expect(rate).ToContainTextAsync("$100.00");
            var mips = page.Locator("#worksheet-mipsPercent");
            await mips.FillAsync("-");
            await page.ReloadAsync();
            await Expect(page.GetByText("Your claim was restored")).ToBeVisibleAsync();
            await Expect(mips).ToHaveValueAsync("-");
            await Expect(page.Locator("#worksheet-mipsPercent-error")).ToBeVisibleAsync();
            if (width >= 1280)
            {
                await Expect(page.Locator("app-price-panel")).ToContainTextAsync("Correct the MIPS adjustment.");
            }

            await mips.FillAsync("-2");
            await Expect(rate).ToContainTextAsync("$100.00");
            await Expect(page.Locator("#worksheet-mipsPercent-error")).ToHaveCountAsync(0);
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // The next claim is usually at the same office: its place stays, the patient's deductible and lines go (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task A_new_claim_keeps_the_office_and_forgets_the_patient()
    {
        var page = await PricedAsync();
        await page.Locator("#setting").SelectOptionAsync("nonFacility");
        await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("met");
        await page.GetByRole(AriaRole.Button, new() { Name = "New claim", Exact = true }).ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(0);
        await Expect(page.GetByLabel("ZIP code")).ToHaveValueAsync(Zip);
        await Expect(page.Locator("#setting")).ToHaveValueAsync("nonFacility");
        await Expect(page.Locator(".deductible select")).ToHaveValueAsync("unknown");
        await page.Locator("#undo-clear").ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(1);
        await Expect(page.Locator(".deductible select")).ToHaveValueAsync("met");
    }

    // A field only the server can refuse takes focus and comes into view, as one the page refuses does (DSN-09).
    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "DSN-09")]
    public async Task A_field_the_server_refuses_is_brought_into_view(int width)
    {
        var page = await ReadyAsync(1, width);
        await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("partlyMet");
        await page.GetByLabel("Amount left to pay, 2026").FillAsync("99999");
        await page.Locator("#price").ClickAsync();
        await Expect(page.GetByLabel("Amount left to pay, 2026")).ToBeFocusedAsync();
        await Expect(page.GetByLabel("Amount left to pay, 2026")).ToBeInViewportAsync();
    }

    // A claim over two years has two deductibles: what is wrong with one is said at that one, and it alone takes focus.
    [Fact]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "ADJ-06")]
    public async Task A_refused_deductible_is_said_at_its_own_year()
    {
        var page = await ReadyAsync(2);
        await page.GetByLabel("Line 2 date of service").FillAsync("2027-02-01");
        var (first, second) = (page.GetByLabel("Amount left to pay, 2026"), page.GetByLabel("Amount left to pay, 2027"));
        await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("partlyMet");
        await first.FillAsync("50");
        await page.GetByLabel("Part B deductible, 2027").SelectOptionAsync("partlyMet");
        await second.FillAsync("99999");
        await page.Locator("#price").ClickAsync();
        await Expect(second).ToBeFocusedAsync();
        await Expect(second).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(second).ToHaveAccessibleDescriptionAsync(new Regex("2027"));
        await Expect(first).Not.ToHaveAttributeAsync("aria-invalid", "true");

        // One the page itself refuses, the same.
        await second.FillAsync("60");
        await first.FillAsync("5.555");
        await page.Locator("#price").ClickAsync();
        await Expect(first).ToBeFocusedAsync();
        await Expect(second).Not.ToHaveAttributeAsync("aria-invalid", "true");
    }

    // A number worked out on another line leads to that line's own step (EXP-10).
    [Fact]
    [Trait("Req", "EXP-10")]
    public async Task Go_to_a_step_opens_the_line_it_is_on()
    {
        var page = await ReadyAsync(2);
        await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("notMet");
        await page.Locator("#price").ClickAsync();
        var second = page.Locator("app-line-result").Nth(1);
        await second.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("math", RegexOptions.IgnoreCase) }).First.ClickAsync();
        await second.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Show every step") }).ClickAsync();
        var numbers = second.Locator("app-math .steps button.value[aria-expanded]");
        await Expect(numbers.First).ToBeVisibleAsync();
        var go = second.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Go to step \\d+ of line 1$") });
        for (var i = 0; i < await numbers.CountAsync() && await go.CountAsync() == 0; i++)
        {
            // Where the number came from is drawn before the next is pressed, which would close it.
            await numbers.Nth(i).ClickAsync();
            await Expect(numbers.Nth(i)).ToHaveAttributeAsync("aria-expanded", "true");
        }

        await go.ClickAsync();
        await Expect(page.Locator("app-line-result").First.Locator("app-math li:focus")).ToBeInViewportAsync();
    }

    // The deductible's and the ZIP code's Changed markers never cover their label on a narrow screen (DSN-09).
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [Trait("Req", "DSN-09")]
    public async Task Changed_markers_leave_their_labels_readable(int width)
    {
        var page = await PricedAsync(width: width);
        var select = page.Locator("#deductible-2026");
        const string Top = "s => s.getBoundingClientRect().top + window.scrollY";
        var top = await select.EvaluateAsync<double>(Top);
        await select.SelectOptionAsync("met");
        await Expect(page.Locator(".deductible label > .marker")).ToBeVisibleAsync();
        var legend = await page.EvaluateAsync<string>("() => { const l = document.querySelector('.deductible label'); const m = l.querySelector('.marker').getBoundingClientRect(); const r = l.getBoundingClientRect(); return 'legend ' + r.width + 'x' + r.height + ' marker ' + m.width + 'x' + m.height + ' at ' + (m.top - r.top); }");
        Assert.True(Math.Abs(top - await select.EvaluateAsync<double>(Top)) < 1, $"The select moved at {width} px: {legend}");
        await page.GetByLabel("ZIP code").FillAsync(RuralZip);
        foreach (var holder in new[] { ".deductible label", "label[for=worksheet-zip]" })
        {
            await Expect(page.Locator($"{holder} > .marker")).ToBeVisibleAsync();
            var overlap = await page.EvaluateAsync<bool>("""
                holder => {
                  const h = document.querySelector(holder);
                  const text = [...h.childNodes].find(n => n.nodeType === 3 && n.textContent.trim() !== '');
                  const range = document.createRange();
                  range.selectNodeContents(text);
                  const m = h.querySelector(':scope > .marker').getBoundingClientRect();
                  return [...range.getClientRects()].some(r => r.left < m.right && m.left < r.right && r.top < m.bottom && m.top < r.bottom);
                }
                """, holder);
            Assert.False(overlap, $"The Changed marker covers the {holder} text at {width} px.");
        }
    }

    // A pointer press on another button elsewhere on screen acts at once, even on the one focus moved to: a pointer
    // cannot double-click two places (DSN-09).
    [Fact]
    [Trait("Req", "DSN-09")]
    public async Task A_press_elsewhere_on_what_focus_moved_to_acts_at_once()
    {
        var page = await ReadyAsync(lines: 3);
        await page.EvaluateAsync("() => document.getElementById('lines-heading').scrollIntoView({ block: 'start' })");
        await ClickCenterAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Remove line 3" }));
        await Expect(page.Locator(".line")).ToHaveCountAsync(2);
        var focused = page.Locator(":focus");
        await Expect(focused).ToHaveAttributeAsync("id", new Regex("^remove-"));
        await page.WaitForTimeoutAsync(150);
        await ClickCenterAsync(page, focused);
        await Expect(page.Locator(".line")).ToHaveCountAsync(1);

        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "New claim", Exact = true }).ClickAsync();
        await Expect(page.Locator("#undo-clear")).ToBeFocusedAsync();
        await page.WaitForTimeoutAsync(150);
        await ClickCenterAsync(page, page.Locator("#undo-clear"));
        await Expect(page.Locator(".line")).ToHaveCountAsync(1);
    }

    // What a line needs is asked for again when the request is lost or fails, and until it is known the rate is dimmed, since
    // a field still to come may decide it (WS-02, WS-08).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "WS-02")]
    [Trait("Req", "WS-08")]
    public async Task A_line_gets_its_fields_after_the_request_for_them_fails(bool answered)
    {
        var page = await OpenAsync();
        var fails = true;
        await page.RouteAsync("**/api/v1/required-inputs", async route =>
        {
            if (!fails)
            {
                await route.ContinueAsync();
            }
            else if (answered)
            {
                await route.FulfillAsync(new() { Status = 500, ContentType = "application/problem+json", Body = "{}" });
            }
            else
            {
                await route.AbortAsync();
            }
        });
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU");
        var rate = page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" });
        await Expect(rate).ToContainTextAsync("Finding the rate…");
        await Expect(rate.Locator(".before .value")).ToHaveCountAsync(1);
        await Expect(page.GetByLabel("Line 1 charge")).ToHaveCountAsync(0);
        fails = false;
        await Expect(page.GetByLabel("Line 1 charge")).ToBeVisibleAsync(new() { Timeout = 8000 });
        await Expect(rate.Locator(".before")).ToHaveCountAsync(0);
        await Expect(rate).ToContainTextAsync("Medicare rate");
    }

    // A line added from search is said within a second even when the server is slow to say what it needs; its fields are
    // said when they come. On a phone the search field says what it added, since the line may be far below (WS-06, SRCH-01).
    [Fact]
    [Trait("Req", "WS-06")]
    [Trait("Req", "SRCH-01")]
    public async Task A_line_added_from_search_is_said_at_once_and_shown_under_the_search()
    {
        var page = await OpenAsync(375);
        await page.RouteAsync("**/api/v1/required-inputs", async route =>
        {
            await Task.Delay(3000);
            await route.ContinueAsync();
        });
        var status = page.Locator("section.lines > p.visually-hidden[role=status]");
        var search = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
        await search.FillAsync("cane");
        await Expect(page.GetByRole(AriaRole.Option).Filter(new() { HasText = "Synthetic cane, any material" })).ToBeVisibleAsync();
        await search.PressAsync("ArrowDown");
        await search.PressAsync("Enter");
        await Expect(search).ToHaveAttributeAsync("placeholder", $"Line 1 added: {Cane}");
        await Expect(status).ToHaveTextAsync(new Regex($"^Line 1 added: {Cane}, 2026-05-01(, 1 unit)?\\.$"), new() { Timeout = 2000 });
        await Expect(status).ToHaveTextAsync("Line 1 now has a Charge field.", new() { Timeout = 6000 });
        await search.PressAsync("Tab");
        await Expect(search).ToHaveAttributeAsync("placeholder", "Search for a code or a service");
    }

    // Duplicate at the window's lower edge brings the copy's start into view, keeping the button in view (WS-04).
    [Fact]
    [Trait("Req", "WS-04")]
    public async Task Duplicate_at_the_windows_edge_shows_the_copy()
    {
        var page = await ReadyAsync(lines: 2);
        var duplicate = page.GetByRole(AriaRole.Button, new() { Name = "Duplicate" }).Last;
        await duplicate.EvaluateAsync("b => window.scrollBy(0, b.getBoundingClientRect().bottom - window.innerHeight + 4)");

        // A pointer press moves nothing under the pointer; a note over the button says where the copy is, for a moment.
        var at = await ScrollAsync(page);
        var buttons = await ButtonsAsync(page, ".line:nth-of-type(2) .actions button");
        await ClickCenterAsync(page, duplicate);
        await Expect(page.Locator(".line")).ToHaveCountAsync(3);
        var note = page.Locator(".copy-note");
        await Expect(note).ToHaveTextAsync("Copied to line 3, below");
        await Expect(note).ToBeInViewportAsync(new() { Ratio = 1 });
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(at, await ScrollAsync(page));
        Assert.Equal(buttons, await ButtonsAsync(page, ".line:nth-of-type(2) .actions button"));
        await Expect(note).ToHaveCountAsync(0);

        // From a key, the copy's start comes into view.
        await duplicate.EvaluateAsync("b => window.scrollBy(0, b.getBoundingClientRect().bottom - window.innerHeight + 4)");
        await duplicate.FocusAsync();
        await page.WaitForTimeoutAsync(600);
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".line")).ToHaveCountAsync(4);
        await page.WaitForTimeoutAsync(300);
        var shown = await page.EvaluateAsync<bool>("() => document.querySelectorAll('.line')[3].getBoundingClientRect().top < window.innerHeight - 40");
        Assert.True(shown, "The copy is out of view.");
        await Expect(duplicate).ToBeInViewportAsync();
    }

    // What the ZIP code lookup says takes the same room whatever it says, so nothing below it moves (DSN-09, GEO-04).
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [InlineData(768)]
    [InlineData(1280)]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "GEO-04")]
    public async Task The_ZIP_lookup_text_keeps_one_height(int width)
    {
        var page = await OpenAsync(width);
        var where = page.Locator(".zip-where");
        var below = page.Locator(".display");
        var heights = new List<double> { (await where.BoundingBoxAsync())!.Height };
        var tops = new List<double> { (await below.BoundingBoxAsync())!.Y };
        var release = new TaskCompletionSource();
        var fail = false;
        object? located = null;
        await page.RouteAsync("**/api/v1/locations/resolve", async route =>
        {
            await release.Task;
            if (fail)
            {
                await route.AbortAsync();
            }
            else if (located is not null)
            {
                await route.FulfillAsync(new() { ContentType = "application/json", Body = JsonSerializer.Serialize(located) });
            }
            else
            {
                await route.ContinueAsync();
            }
        });
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await Expect(page.GetByText("Looking up this ZIP code")).ToBeVisibleAsync();
        heights.Add((await where.BoundingBoxAsync())!.Height);
        tops.Add((await below.BoundingBoxAsync())!.Y);
        release.SetResult();
        await Expect(page.Locator("#zip-where")).ToContainTextAsync(State);
        heights.Add((await where.BoundingBoxAsync())!.Height);
        tops.Add((await below.BoundingBoxAsync())!.Y);
        // A real ZIP code: who the contractor is comes with its number, the longest name included.
        foreach (var (zip, state, number, name) in new[] { ("53140", "WI", "06302", "National Government Services"), ("50309", "IA", "05102", "WPS Government Health Administrators") })
        {
            located = new { status = "found", zip, state, contractor = number, contractorName = name, locality = "00", area = "urban", reason = (object?)null, nearby = Array.Empty<object>() };
            await page.GetByLabel("ZIP code").FillAsync(zip);
            await Expect(where).ToContainTextAsync($"{state} · locality 00 · A/B MAC: {name} ({number})");
            heights.Add((await where.BoundingBoxAsync())!.Height);
            tops.Add((await below.BoundingBoxAsync())!.Y);
            if (Environment.GetEnvironmentVariable("LOOK") is { } look)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(look, $"contractor-{state}-{width}.png") });
            }
        }

        // The two waits that can be long, each with a ring that turns.
        located = new { status = "unavailable", zip = Zip, reason = new { reason = "still_loading", text = "Synthetic" }, nearby = Array.Empty<object>() };
        await page.GetByLabel("ZIP code").FillAsync("00001");
        await Expect(where).ToContainTextAsync("Looking up this ZIP code… ZIP codes are still loading.");
        await Expect(where.Locator(".spinner")).ToBeVisibleAsync();
        heights.Add((await where.BoundingBoxAsync())!.Height);
        tops.Add((await below.BoundingBoxAsync())!.Y);
        if (Environment.GetEnvironmentVariable("LOOK") is { } waiting)
        {
            await page.WaitForTimeoutAsync(600);
            await page.ScreenshotAsync(new() { Path = Path.Combine(waiting, $"zip-loading-{width}.png") });
            await page.Locator("#zip-where .waiting span:last-child").EvaluateAsync("e => e.textContent = 'Looking up this ZIP code… Breaking B is still starting.'");
            Assert.True(Math.Abs((await where.BoundingBoxAsync())!.Height - heights[0]) < 1, $"Starting is higher at {width} px.");
            await page.ScreenshotAsync(new() { Path = Path.Combine(waiting, $"zip-starting-{width}.png") });
            await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
            await page.WaitForTimeoutAsync(500);
            await page.ScreenshotAsync(new() { Path = Path.Combine(waiting, $"zip-dark-{width}.png") });
            await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
            await page.ReloadAsync();
        }

        // An unlisted ZIP code, none and the message for none: all in the same room, the fields beside it as wide.
        located = null;
        var beside = (await page.Locator("#setting").BoundingBoxAsync())!;
        var steps = new (string Name, Func<Task> Do, string Says)[]
        {
            ("unlisted", () => page.GetByLabel("ZIP code").FillAsync(Unlisted), NotListed),
            ("empty", () => page.GetByLabel("ZIP code").FillAsync(string.Empty), "Where the service is given."),
            ("none", async () =>
            {
                await AddLineAsync(page);
                await page.Locator("#price").ClickAsync();
                // Price claim goes to the field, which can scroll the page.
                await Expect(page.GetByLabel("ZIP code")).ToBeFocusedAsync();
            }, "Enter the ZIP code."),
        };
        foreach (var (name, act, says) in steps)
        {
            await act();
            await Expect(where).ToContainTextAsync(says);
            await page.EvaluateAsync("() => scrollTo(0, 0)");
            heights.Add((await where.BoundingBoxAsync())!.Height);
            tops.Add((await below.BoundingBoxAsync())!.Y);
            var now = (await page.Locator("#setting").BoundingBoxAsync())!;
            Assert.True(Math.Abs(now.X - beside.X) < 1 && Math.Abs(now.Y - beside.Y) < 1 && Math.Abs(now.Width - beside.Width) < 1, $"The place of service moved at {width} px ({name}): {beside.X}, {beside.Y}, {beside.Width} to {now.X}, {now.Y}, {now.Width}.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"place-{name}-{width}.png") });
            }
        }

        fail = true;
        await page.GetByLabel("ZIP code").FillAsync(RuralZip);
        await Expect(page.GetByText(LookupFailed)).ToBeVisibleAsync();
        heights.Add((await where.BoundingBoxAsync())!.Height);
        Assert.True(heights.All(h => Math.Abs(h - heights[0]) < 1), $"Heights at {width} px: {string.Join(", ", heights)}");
        Assert.True(tops.All(y => Math.Abs(y - tops[0]) < 1), $"What stands below moved at {width} px: {string.Join(", ", tops)}");
    }

    // A quick ZIP code lookup goes from the hint to the answer, and a new date from one answer to the next, with nothing
    // shown between them that would flash (DSN-09, GEO-04).
    [Fact]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "GEO-04")]
    public async Task A_quick_ZIP_lookup_does_not_flicker()
    {
        var page = await OpenAsync();
        await page.RouteAsync("**/api/v1/locations/resolve", async route =>
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            await route.ContinueAsync();
        });
        await AddLineAsync(page);
        await page.EvaluateAsync(
            """
            () => {
              const box = document.querySelector('.zip-where');
              const read = () => box.textContent.replace(/\s+/g, ' ').trim();
              window.said = [read()];
              new MutationObserver(() => { if (read() !== window.said.at(-1)) window.said.push(read()); })
                .observe(box, { childList: true, subtree: true, characterData: true });
            }
            """);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await Expect(page.Locator("#zip-where")).ToContainTextAsync(State);
        await page.WaitForTimeoutAsync(600);
        var said = await page.EvaluateAsync<string[]>("() => window.said");
        Assert.Equal(2, said.Length);
        Assert.Equal("Where the service is given.", said[0]);
        Assert.Contains(State, said[1], StringComparison.Ordinal);

        // Another day of the same year: the answer it has stays while it is asked again.
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-02-02");
        await page.WaitForTimeoutAsync(800);
        Assert.Equal(said, await page.EvaluateAsync<string[]>("() => window.said"));
    }

    // A search shows that it goes on only once it takes long: first a ring in the icon's place, then words (SRCH-02).
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "DSN-09")]
    public async Task A_slow_search_shows_that_it_goes_on(int width)
    {
        var page = await OpenAsync(width);
        var release = new TaskCompletionSource();
        var starting = false;
        await page.RouteAsync("**/api/v1/codes/search*", async route =>
        {
            await release.Task;
            if (starting)
            {
                await route.FulfillAsync(new() { Status = 503, ContentType = "application/problem+json", Headers = new Dictionary<string, string> { ["Retry-After"] = "2" }, Body = """{"type":"/problems/unavailable","reason":"starting","detail":"Breaking B is still starting. Try again in a few seconds."}""" });
                return;
            }

            await route.ContinueAsync();
        });
        var search = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
        var ring = page.Locator("app-code-search svg.turning");
        await search.ClickAsync();
        var before = (await search.BoundingBoxAsync())!;
        await search.PressSequentiallyAsync("cane");
        Assert.Equal(0, await ring.CountAsync());
        await Expect(ring).ToBeVisibleAsync();
        await Expect(page.GetByText("Still searching…")).ToHaveCountAsync(0);
        await Expect(page.GetByText("Still searching…")).ToBeVisibleAsync();
        await page.LookAsync($"search-slow-{width}");

        // Typing on keeps both.
        await search.PressSequentiallyAsync("s");
        Assert.Equal(1, await ring.CountAsync());
        await Expect(page.GetByText("Still searching…")).ToBeVisibleAsync();
        Assert.Equal(before.Y, (await search.BoundingBoxAsync())!.Y);

        starting = true;
        release.SetResult();
        await Expect(page.GetByText("Searching… Breaking B is still starting.")).ToBeVisibleAsync();
        starting = false;
        var first = page.Locator("#code-results [role=option]").First;
        await Expect(first).ToBeVisibleAsync();
        await Expect(ring).ToHaveCountAsync(0);

        // A quick answer comes with neither.
        await page.EvaluateAsync("() => { window.turned = false; new MutationObserver(() => { window.turned ||= !!document.querySelector('app-code-search svg.turning'); }).observe(document.querySelector('app-code-search'), { attributes: true, childList: true, subtree: true }); }");
        await search.FillAsync("walker");
        await Expect(first).ToContainTextAsync("walker", new() { IgnoreCase = true });
        Assert.False(await page.EvaluateAsync<bool>("() => window.turned"));
    }

    // Search chosen while pricing adds nothing and says so in its field (SRCH-01).
    [Fact]
    [Trait("Req", "SRCH-01")]
    public async Task Search_while_pricing_says_nothing_was_added()
    {
        var page = await ReadyAsync(lines: 1);
        var release = new TaskCompletionSource();
        await page.RouteAsync("**/api/v1/price", async route =>
        {
            await release.Task;
            await route.ContinueAsync();
        });
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        var search = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
        await search.FillAsync("cane");
        await Expect(page.GetByRole(AriaRole.Option).Filter(new() { HasText = "Synthetic cane, any material" })).ToBeVisibleAsync();
        await search.PressAsync("ArrowDown");
        await search.PressAsync("Enter");
        await Expect(search).ToHaveAttributeAsync("placeholder", "Nothing added while pricing");
        await Expect(page.Locator("section.lines > p.visually-hidden[role=status]")).ToHaveTextAsync("Nothing added while pricing.");
        await Expect(page.Locator(".line")).ToHaveCountAsync(1);
        release.SetResult();
    }

    // A field that a code brings is said, with the line it is on (WS-06).
    [Fact]
    [Trait("Req", "WS-06")]
    public async Task A_field_a_code_brings_back_is_said()
    {
        var page = await PricedAsync(lines: 2);
        var status = page.Locator("section.lines > p.visually-hidden[role=status]");
        await Code(page, 2).FillAsync("J0739");
        await Expect(page.GetByLabel("Line 2 charge")).ToBeHiddenAsync();
        await Code(page, 2).FillAsync(Cane);
        await Expect(page.GetByLabel("Line 2 charge")).ToBeVisibleAsync();
        await Expect(status).ToHaveTextAsync("Line 2 now has a Charge field.");
    }

    // A removal says the line, what it held and how many are left (WS-06).
    [Fact]
    [Trait("Req", "WS-06")]
    public async Task A_removal_says_the_line_and_how_many_are_left()
    {
        var page = await ReadyAsync(lines: 1);
        await AddLineAsync(page);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 2" }).ClickAsync();
        await Expect(page.Locator("section.lines > p.visually-hidden[role=status]")).ToHaveTextAsync("Line 2 removed: no code, 2026-05-01. 1 line left.");
    }

    // Clear worksheet's Undo brings lines back whole at once, with the fields they had (WS-07, DSN-09).
    [Fact]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task Undo_of_Clear_worksheet_brings_lines_back_whole()
    {
        var page = await ReadyAsync(lines: 2);
        await page.RouteAsync("**/api/v1/required-inputs", async route =>
        {
            await Task.Delay(2000);
            await route.ContinueAsync();
        });
        await page.GetByRole(AriaRole.Button, new() { Name = "New claim", Exact = true }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await page.Locator("#undo-clear").ClickAsync();
        await Expect(page.GetByLabel("Line 2 charge")).ToBeVisibleAsync(new() { Timeout = 500 });
    }

    // Duplicate with some of the copy on screen moves nothing; the ZIP code's resting hint is outside its live region
    // (DSN-09, WS-06).
    [Fact]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "WS-06")]
    public async Task Duplicate_mid_screen_moves_nothing_and_the_resting_ZIP_hint_is_not_announced()
    {
        var page = await OpenAsync();
        await Expect(page.GetByText("Where the service is given.")).ToBeVisibleAsync();
        await Expect(page.Locator("#zip-where")).ToHaveTextAsync(string.Empty);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU");
        await page.EvaluateAsync("() => document.getElementById('lines-heading').scrollIntoView({ block: 'start' })");
        var before = await ScrollAsync(page);
        await ClickCenterAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Duplicate" }));
        await Expect(page.Locator(".line")).ToHaveCountAsync(2);
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(before, await ScrollAsync(page));
    }

    // Medicare's rate shows on a line as it is typed, before Price: what is missing is said as what to do, units and
    // charge never change what it is called, and it is the rate the estimate then uses (WS-08).
    [Fact]
    [Trait("Req", "WS-08")]
    public async Task A_lines_Medicare_rate_shows_before_the_claim_is_priced()
    {
        var page = await OpenAsync();
        var prices = Count(page, "/api/v1/price?preview=true");
        await AddLineAsync(page);
        await Code(page, 1).FillAsync(Cane);
        await page.GetByLabel("Line 1 date of service").FillAsync(Day);
        var rate = page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" });
        await Expect(rate).ToHaveTextAsync("Add modifier NU to see the rate");
        await page.GetByLabel("Line 1 modifiers, separated by spaces").FillAsync("NU");
        await Expect(rate).ToHaveTextAsync("Add a ZIP code to see the rate");
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await Expect(rate).ToHaveTextAsync(new Regex("^\\s*Medicare rate\\s*\\$100\\.00\\s*$"));
        await page.GetByLabel("Line 1 units").FillAsync("2");
        await Expect(rate).ToHaveTextAsync(new Regex("^\\s*Medicare rate for 2 units\\s*\\$200\\.00\\s*$"));

        // The charge changes what Medicare pays, never the rate: typing it asks for nothing.
        await page.WaitForTimeoutAsync(600);
        var before = prices();
        await page.GetByLabel("Line 1 charge").FillAsync("80");
        await page.WaitForTimeoutAsync(600);
        Assert.Equal(before, prices());
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "DMEPOS" })).ToHaveCountAsync(0);

        await page.Locator("#price").ClickAsync();
        await Expect(page.Locator("app-line-result").First).ToContainTextAsync("$200.00");
    }

    // A line with no rate says why and is no error, so the browser logs none (WS-08).
    [Fact]
    [Trait("Req", "WS-08")]
    public async Task A_line_without_a_rate_leaves_no_error_in_the_browser()
    {
        var page = await OpenAsync();
        var errors = new List<string>();
        page.Console += (_, message) =>
        {
            if (message.Type == "error")
            {
                errors.Add(message.Text);
            }
        };
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Unpriced, "NU");
        await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync("Not covered");
        Assert.Empty(errors);
    }

    // A rate that could not be read says so, never that there is none, and is asked again by itself (WS-08).
    [Fact]
    [Trait("Req", "WS-08")]
    public async Task A_rate_that_could_not_be_read_says_so()
    {
        var page = await OpenAsync();
        var failing = true;
        await page.RouteAsync("**/api/v1/price?preview=true", async route =>
        {
            if (failing)
            {
                await route.AbortAsync();
            }
            else
            {
                await route.ContinueAsync();
            }
        });
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU");
        var rate = page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" });
        await Expect(rate).ToContainTextAsync("The rate could not be read just now.");
        failing = false;
        await Expect(rate).ToContainTextAsync("$100.00");
    }

    // Price with nothing entered says what is missing and what to do, and goes to where it is done (WS-07, DSN-09).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "WS-09")]
    [Trait("Req", "DSN-09")]
    public async Task Price_with_nothing_entered_says_what_to_do(int width)
    {
        var page = await OpenAsync(width);
        var said = page.Locator("app-price-panel").GetByRole(AriaRole.Alert);
        await page.Locator("#price").ClickAsync();
        await Expect(said).ToHaveTextAsync("There is nothing to price yet. Add a code in the search box, then choose Price claim.");
        await Expect(said).ToBeInViewportAsync();
        await Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" })).ToBeFocusedAsync();
        await AddLineAsync(page);
        await Expect(said).ToHaveTextAsync(string.Empty);
    }

    // Where the service was given sets most rates, so a claim needs its ZIP code: Price says so and goes to the field.
    [Fact]
    [Trait("Req", "WS-01")]
    public async Task A_claim_needs_its_ZIP_code()
    {
        var page = await OpenAsync();
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU");
        var zip = page.GetByLabel("ZIP code");
        await Expect(zip).Not.ToHaveAttributeAsync("aria-invalid", "true");
        await page.Locator("#price").ClickAsync();
        await Expect(page.Locator("app-price-panel").GetByRole(AriaRole.Alert)).ToHaveTextAsync("Enter the ZIP code.");
        await Expect(zip).ToBeFocusedAsync();
        await Expect(zip).ToHaveAttributeAsync("aria-invalid", "true");

        await zip.FillAsync(Zip);
        await Expect(zip).Not.ToHaveAttributeAsync("aria-invalid", "true");
        await page.Locator("#price").ClickAsync();
        await Expect(Allowed(page)).ToHaveTextAsync("$100.00");
    }

    // The answer about a ZIP code arrives after the keyboard has moved on, and leaves it there (A11Y-01).
    [Fact]
    [Trait("Req", "WS-01")]
    [Trait("Req", "A11Y-01")]
    public async Task Tab_right_after_a_ZIP_code_goes_to_the_next_field()
    {
        var page = await OpenAsync();
        var zip = page.GetByLabel("ZIP code");
        await zip.FocusAsync();
        await page.Keyboard.TypeAsync(Zip);
        await page.Keyboard.PressAsync("Tab");
        await Expect(page.Locator("#setting")).ToBeFocusedAsync();
        await Expect(page.Locator("#zip-where")).ToContainTextAsync(State);
        await Expect(page.Locator("#setting")).ToBeFocusedAsync();
    }

    // The ZIP code field is described by its resting hint, outside the live region (WS-06).
    [Fact]
    [Trait("Req", "WS-06")]
    public async Task The_ZIP_code_field_is_described_by_its_resting_hint()
    {
        var page = await OpenAsync();
        await Expect(page.GetByLabel("ZIP code")).ToHaveAccessibleDescriptionAsync("Where the service is given.");
    }

    // An answer put back to what is assumed stays under the person changing it, though no line depends on it any more: the
    // card goes when the claim's lines change (DSN-09).
    [Fact]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "WS-03")]
    public async Task Who_provided_the_services_stays_while_it_is_being_answered()
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        try
        {
            var page = await OpenAsync(1280);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await AddLineAsync(page);
            await Code(page, 1).FillAsync(PhysicianService);
            var provided = page.GetByRole(AriaRole.Group, new() { Name = "Who provided the services (whole claim)", Exact = true });
            var participation = page.GetByLabel("Medicare participation");
            await participation.SelectOptionAsync("nonParticipating");
            var mips = page.GetByLabel("Merit-based Incentive Payment System (MIPS) adjustment, percent");
            await mips.FillAsync("5");
            await Code(page, 1).FillAsync(Cane);
            await Expect(provided).ToHaveAccessibleDescriptionAsync("No line on this claim depends on these answers now.");

            await participation.SelectOptionAsync("");
            await Expect(participation).ToBeVisibleAsync();
            await mips.FocusAsync();
            await mips.PressAsync("Backspace");
            await Expect(mips).ToHaveValueAsync("");
            await Expect(mips).ToBeFocusedAsync();
            await page.WaitForTimeoutAsync(500);
            await Expect(mips).ToBeFocusedAsync();

            await AddLineAsync(page);
            await Expect(provided).ToHaveCountAsync(0);
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // A physician's service has the most rates and totals: the setting and the clinician's status each split them.
    [Theory]
    [InlineData(320, 640)]
    [InlineData(375, 800)]
    [InlineData(1280, 800)]
    [Trait("Req", "WS-08")]
    [Trait("Req", "WS-09")]
    [Trait("Req", "DSN-09")]
    public async Task A_physicians_service_keeps_the_claim_in_view_and_its_fields_still(int width, int height)
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        try
        {
            var page = await OpenAsync(width);
            await page.SetViewportSizeAsync(width, height);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await AddLineAsync(page);
            var code = Code(page, 1);
            await code.FillAsync("G01");
            await page.WaitForTimeoutAsync(400);
            var before = await code.EvaluateAsync<double>("e => e.getBoundingClientRect().top");
            await code.FillAsync(PhysicianService);

            // What the code asks about the clinician comes under the line: the box being typed in does not move.
            var provided = page.GetByRole(AriaRole.Group, new() { Name = "Who provided the services (whole claim)", Exact = true });
            await Expect(provided).ToBeVisibleAsync();
            // It is the claim's, not the line's above it: after the button that adds a line, naming the lines it matters to.
            await Expect(provided).ToHaveAccessibleDescriptionAsync("One set of answers for the whole claim. They can change the rate of line 1.");
            Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('#add-line').getBoundingClientRect().bottom <= document.querySelector('.clinician').getBoundingClientRect().top"));
            // Each field is a label over its box, whatever is said under the box: nothing lies on anything else (DSN-04).
            var covered = await page.EvaluateAsync<string[]>(
                """
                () => [...document.querySelectorAll('.settings > .field, .clinician > .field')].flatMap(f => {
                  const parts = [...f.querySelectorAll('label, input, select, .hint')].filter(e => !e.closest('.unshown')).map(e => [e, e.getBoundingClientRect()]).filter(([, r]) => r.height > 0);
                  return parts.flatMap(([a, x], i) => parts.slice(i + 1).filter(([b, y]) => !a.contains(b) && !b.contains(a) &&
                    x.bottom > y.top + 1 && y.bottom > x.top + 1 && x.right > y.left + 1 && y.right > x.left + 1).map(([b]) => a.textContent.trim().slice(0, 40) + ' / ' + b.textContent.trim().slice(0, 40)));
                })
                """);
            Assert.Empty(covered);
            Assert.Equal(before, await code.EvaluateAsync<double>("e => e.getBoundingClientRect().top"), 1.0);

            await page.GetByLabel("Line 1 date of service").FillAsync(Day);
            var rate = page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" });
            await Expect(rate).ToContainTextAsync("$");
            var units = page.GetByLabel("Line 1 units");
            await page.WaitForTimeoutAsync(500);
            var place = await units.EvaluateAsync<double>("e => e.getBoundingClientRect().top + scrollY");
            await units.FillAsync("2");

            // The rates before the change stand dimmed while the new ones are found, so nothing moves.
            await Expect(rate).ToContainTextAsync("Finding the rate…");
            Assert.Equal(place, await units.EvaluateAsync<double>("e => e.getBoundingClientRect().top + scrollY"), 1.0);
            await Expect(rate).ToContainTextAsync("for 2 units");
            Assert.Equal(place, await units.EvaluateAsync<double>("e => e.getBoundingClientRect().top + scrollY"), 1.0);

            await page.Locator("#price").ClickAsync();
            var panel = page.Locator("app-price-panel .panel");
            await Expect(panel).ToContainTextAsync("Estimated total");
            await units.ScrollIntoViewIfNeededAsync();
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = System.IO.Path.Combine(folder, $"physician-{width}.png") });
                await page.ScreenshotAsync(new() { Path = System.IO.Path.Combine(folder, $"physician-full-{width}.png"), FullPage = true });
            }

            var share = await panel.EvaluateAsync<double>("e => e.getBoundingClientRect().height / innerHeight");
            Assert.True(share < (width < 1056 ? 0.3 : 0.5), $"The panel takes {share:P0} of a window of {width} by {height} px.");
            await Expect(page.Locator("#price")).ToBeInViewportAsync(new() { Ratio = 1 });
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px: {await page.PastTheEdgeAsync()}");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Req", "WS-01")]
    [Trait("Req", "WS-03")]
    public async Task Only_a_hospital_or_an_area_CMS_lists_is_priced_with_and_the_choice_survives_a_reload()
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForZipAreas);
        try
        {
            var page = await OpenAsync();
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await AddLineAsync(page);
            await FillLineAsync(page, 1, Visit);
            var setting = page.Locator("#setting");
            await setting.SelectOptionAsync("outpatientHospital");

            // Six letters have a CCN's shape, but CMS lists no such hospital.
            var hospital = page.Locator("#worksheet-ccn");
            await hospital.FillAsync("valley");
            await hospital.BlurAsync();
            await Expect(page.Locator("#worksheet-ccn-error")).ToBeVisibleAsync();
            await Expect(page.Locator("#worksheet-cbsa")).ToBeVisibleAsync();
            var prices = Count(page, "/api/v1/price");
            await page.Locator("#price").ClickAsync();
            await Expect(hospital).ToBeFocusedAsync();
            Assert.Equal(0, prices());
            await hospital.FillAsync("");

            // An area typed whole is found and named; with it the rate shows, though no hospital is chosen.
            var county = page.Locator("#worksheet-cbsa");
            await county.FillAsync(new string('7', 5));
            await Expect(page.Locator("app-place-search .named")).ToContainTextAsync("Synthetic Urban");
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync("$106.00");
            await county.FillAsync("99998");
            await county.BlurAsync();
            await Expect(page.Locator("#worksheet-cbsa-error")).ToBeVisibleAsync();
            await county.FillAsync(new string('7', 5));

            await page.ReloadAsync();
            await Expect(setting).ToHaveValueAsync("outpatientHospital");
            await Expect(page.Locator("app-place-search .named")).ToContainTextAsync("Synthetic Urban");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // A date's year is typed digit by digit, which the field holds as year 0002: no date yet, so nothing is said of it and
    // nothing moves (DSN-09).
    [Fact]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "WS-04")]
    public async Task A_date_whose_year_is_half_typed_says_nothing_and_moves_nothing()
    {
        var page = await ReadyAsync();
        var date = page.GetByLabel("Line 1 date of service");
        var line = page.Locator(".line").First;
        var outside = line.GetByText("Medicare has no rate loaded for this date.", new() { Exact = false });
        await date.FillAsync("2019-05-01");
        await Expect(outside).ToBeVisibleAsync();
        await date.FillAsync("2026-05-01");
        await Expect(outside).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync("$100.00");
        var height = await line.EvaluateAsync<double>("e => e.getBoundingClientRect().height");
        foreach (var year in (string[])["0002", "0020", "0202"])
        {
            await date.FillAsync(year + "-05-01");
            await Expect(outside).ToHaveCountAsync(0);
            Assert.Equal(height, await line.EvaluateAsync<double>("e => e.getBoundingClientRect().height"), 1.0);
        }
    }

    // While a modifier, the units or the date is typed, letter by letter, the line's rate stands, dimmed, and nothing on the page
    // moves in any frame, also where the server is slow; the rate of what was typed then takes its place (WS-08, DSN-09).
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [InlineData(768)]
    [InlineData(1280)]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "WS-08")]
    public async Task Typing_on_a_line_never_takes_its_rate_away(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        try
        {
            var page = await OpenAsync(width);
            await page.EvaluateAsync("() => { document.documentElement.style.overflowAnchor = 'none'; }");
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await AddLineAsync(page);
            await FillLineAsync(page, 1, Cane, "NU");
            await AddLineAsync(page);
            await FillLineAsync(page, 2, PhysicianService);
            await page.RouteAsync("**/api/v1/price*", async route =>
            {
                await Task.Delay(200);
                await route.ContinueAsync();
            });
            await page.EvaluateAsync("""
                () => {
                  window.__seen = new Set();
                  const top = document.querySelector('app-worksheet-page');
                  const look = () => {
                    const at = (e) => Math.round(e.getBoundingClientRect().height);
                    const rates = [...document.querySelectorAll('.line .rate')].map((r) => r.textContent.includes('$'));
                    window.__seen.add(JSON.stringify([[...document.querySelectorAll('.line')].map(at), Math.round(document.getElementById('add-line').getBoundingClientRect().top - top.getBoundingClientRect().top), rates]));
                    requestAnimationFrame(look);
                  };
                  window.__look = look;
                }
                """);
            foreach (var (line, code) in new[] { (1, "$100.00"), (2, "$") })
            {
                var rate = page.GetByRole(AriaRole.Group, new() { Name = $"Line {line} Medicare rate" });
                await Expect(rate).ToContainTextAsync(code);
            }

            await page.WaitForTimeoutAsync(600);
            await page.EvaluateAsync("() => window.__look()");
            var problems = new List<string>();
            async Task TypeAsync(string what, int steps, string label, params string[] keys)
            {
                var field = page.GetByLabel(label, new() { Exact = false }).First;
                await field.FocusAsync();
                await field.PressAsync("End");
                await page.EvaluateAsync("() => { window.__seen.clear(); }");
                foreach (var key in keys)
                {
                    await field.PressAsync(key);
                    await page.WaitForTimeoutAsync(120);
                }

                await page.WaitForTimeoutAsync(900);
                var seen = await page.EvaluateAsync<string[]>("() => [...window.__seen]");
                if (seen.Length > steps)
                {
                    problems.Add($"{what}: {string.Join(" then ", seen)}");
                }
            }

            // As it was, whatever is typed on the way.
            await TypeAsync("half a modifier and back", 1, "Line 1 modifiers", " ", "r", "Backspace");
            await TypeAsync("a letter less and again", 1, "Line 1 modifiers", "Backspace", "u");
            await TypeAsync("half a first modifier and back", 1, "Line 2 modifiers", "r", "Backspace");
            await TypeAsync("units", 1, "Line 1 units", "0", "Backspace");
            await TypeAsync("units that are none", 1, "Line 1 units", ".", "Backspace");
            // A modifier with no rate here: the line changes once, when the answer is there, and once back.
            await TypeAsync("a second modifier", 2, "Line 1 modifiers", " ", "r", "t");
            await TypeAsync("taking it out", 2, "Line 1 modifiers", "Backspace", "Backspace", "Backspace");
            await TypeAsync("a first modifier", 2, "Line 2 modifiers", "r", "t");
            await TypeAsync("taking the first out", 2, "Line 2 modifiers", "Backspace", "Backspace");
            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));

            // The first modifier a code needs: what it asks for stands until the modifier is whole.
            await page.GetByLabel("Line 1 modifiers", new() { Exact = false }).FillAsync("");
            var first = page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" });
            await Expect(first).ToContainTextAsync("Add modifier NU to see the rate");
            await page.GetByLabel("Line 1 modifiers", new() { Exact = false }).PressSequentiallyAsync("n");
            await page.WaitForTimeoutAsync(500);
            await Expect(first).ToContainTextAsync("Add modifier NU to see the rate");
            await Expect(page.Locator("app-price-panel")).ToContainTextAsync("Line 1: add modifier NU.");
            await page.GetByLabel("Line 1 modifiers", new() { Exact = false }).PressSequentiallyAsync("u");
            await Expect(first).ToContainTextAsync("$100.00");

            // Left with half a modifier after it, the line says what is wrong now, not what it lacked before.
            await page.GetByLabel("Line 1 modifiers", new() { Exact = false }).FillAsync("");
            await Expect(first).ToContainTextAsync("Add modifier NU to see the rate");
            await page.GetByLabel("Line 1 modifiers", new() { Exact = false }).PressSequentiallyAsync("nu r");
            await page.GetByLabel("Line 1 units").FocusAsync();
            await Expect(first).ToContainTextAsync("Correct what is marked below to see the rate");
            await Expect(first).Not.ToContainTextAsync("Add modifier");
            await Expect(page.Locator("app-price-panel")).Not.ToContainTextAsync("Ready to price");
            await page.GetByLabel("Line 1 modifiers", new() { Exact = false }).FillAsync("nu");
            await Expect(first).ToContainTextAsync("$100.00");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // Units over Medicare's limit are denied, all of them, so the line says that and why, never a rate for them (WS-08, ENG-10).
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "WS-08")]
    [Trait("Req", "ENG-10")]
    public async Task A_line_Medicare_denies_for_its_units_says_so_instead_of_a_rate(int width)
    {
        var page = await OpenAsync(width);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU");
        var rate = page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" });
        await Expect(rate).ToContainTextAsync("$100.00");
        await page.GetByLabel("Line 1 units").FillAsync("50");
        await Expect(rate).ToContainTextAsync("Denied");
        await Expect(rate).Not.ToContainTextAsync("$");
        await Expect(page.Locator(".line").First).ToContainTextAsync("Medicare denies every unit");
        await Expect(page.Locator(".line .denial")).ToContainTextAsync("Medically unlikely edit: 50 units");
        await Expect(page.Locator(".line").First.GetByText("Medicare denies every unit")).ToHaveCountAsync(1);
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.Locator(".line").First.ScreenshotAsync(new() { Path = Path.Combine(folder, $"denied-{width}.png") });
        }

        // The estimate says it on the line too, beside a fee schedule amount that would read as paid.
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim" }).ClickAsync();
        var priced = page.Locator("app-line-result").First;
        await Expect(priced.GetByRole(AriaRole.Heading, new() { Level = 3 })).ToContainTextAsync("Denied");
        await Expect(priced.Locator(".denial")).ToContainTextAsync("Medicare pays nothing for this line. Medically unlikely edit: 50 units");
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px: {await page.PastTheEdgeAsync()}");
        if (Environment.GetEnvironmentVariable("LOOK") is { } looks)
        {
            foreach (var scheme in new[] { ColorScheme.Dark, ColorScheme.Light })
            {
                await page.EmulateMediaAsync(new() { ColorScheme = scheme });
                await page.WaitForTimeoutAsync(600);
                await priced.ScreenshotAsync(new() { Path = Path.Combine(looks, $"denied-estimate-{width}-{scheme}.png") });
            }
        }

        // While the corrected units are looked up, the old answer is dimmed and says so.
        var slow = new TaskCompletionSource();
        await page.RouteAsync("**/api/v1/price", async route =>
        {
            await slow.Task;
            await route.ContinueAsync();
        });
        await page.GetByLabel("Line 1 units").FillAsync("1");
        await Expect(rate).ToContainTextAsync("Checking your change…");
        await Expect(rate).Not.ToContainTextAsync("The reason is below");
        slow.SetResult();
        await Expect(rate).ToContainTextAsync("$100.00");
    }

    // A phone held sideways, and a small tablet: every field of a line and its buttons are on the page (RESP-01).
    [Theory]
    [InlineData(640)]
    [InlineData(667)]
    [InlineData(703)]
    [InlineData(704)]
    [Trait("Req", "RESP-01")]
    public async Task A_line_fits_a_phone_held_sideways(int width)
    {
        var page = await ReadyAsync(1, width);
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px: {await page.PastTheEdgeAsync()}");
        var beyond = await page.Locator(".line").First.EvaluateAsync<double>("e => e.getBoundingClientRect().right - e.closest('ol').getBoundingClientRect().right");
        Assert.True(beyond <= 0.5, $"The line is {beyond} px wider than its list at {width} px.");
        var inside = await page.Locator(".line").First.EvaluateAsync<bool>("e => { const r = e.getBoundingClientRect().right; return [...e.querySelectorAll('input, button')].every((x) => x.getBoundingClientRect().right <= r); }");
        Assert.True(inside, $"A field leaves the line at {width} px.");
    }

    // The panel keeps its height for the claim an answer is about; with lines removed and priced again it has no empty room.
    [Fact]
    [Trait("Req", "RES-06")]
    public async Task The_panel_takes_its_own_height_again_once_the_claim_has_other_lines()
    {
        web.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        try
        {
            var page = await OpenAsync(390);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await AddLineAsync(page);
            await FillLineAsync(page, 1, PhysicianService);
            foreach (var n in new[] { 2, 3, 4 })
            {
                await AddLineAsync(page);
                await FillLineAsync(page, n, Cane);
            }

            await page.Locator("#price").ClickAsync();
            var figures = page.Locator("app-price-panel .figures");
            await Expect(figures).ToContainTextAsync("needs a modifier");
            var tall = await figures.EvaluateAsync<double>("e => e.getBoundingClientRect().height");
            foreach (var n in new[] { 4, 3, 2 })
            {
                await page.GetByRole(AriaRole.Button, new() { Name = $"Remove line {n}" }).ClickAsync();
                await Expect(page.Locator(".claim-lines > .line")).ToHaveCountAsync(n - 1);
                // A second press at the same place so soon is taken for a double one.
                await page.WaitForTimeoutAsync(600);
            }

            await page.Locator("#price").ClickAsync();
            await Expect(figures).Not.ToContainTextAsync("needs a modifier");
            await Expect(page.Locator("section.which")).ToBeVisibleAsync();
            var heights = await figures.EvaluateAsync<double[]>("e => { const kept = e.getBoundingClientRect().height; e.style.minHeight = ''; return [kept, e.getBoundingClientRect().height]; }");
            Assert.Equal(heights[1], heights[0], 1.0);
            Assert.True(heights[0] < tall, $"{heights[0]} px after {tall} px.");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Snapshot);
        }
    }

    // The page is whole when it is first shown: Add a line, under the claim's parts, is where it stays, so a press on it as
    // soon as it is there does not land beside it. A slowed browser paints the frames a fast one skips.
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "DSN-04")]
    public async Task The_worksheet_is_whole_when_it_is_first_shown(int width)
    {
        var page = await web.OpenAsync(width, identity: $"whole-{Guid.NewGuid():N}");
        await page.Context.AddInitScriptAsync("""
            window.__places = [];
            window.__rooms = [];
            const look = () => {
              const add = document.getElementById('add-line');
              const room = document.querySelector('.drawn .outcome');
              if (room?.checkVisibility({ visibilityProperty: true })) window.__rooms.push(Math.round(room.getBoundingClientRect().height));
              if (add?.checkVisibility({ visibilityProperty: true })) window.__places.push(Math.round(add.getBoundingClientRect().top - document.querySelector('app-worksheet-page').getBoundingClientRect().top));
              requestAnimationFrame(look);
            };
            requestAnimationFrame(look);
            """);
        var browser = await page.Context.NewCDPSessionAsync(page);
        await browser.SendAsync("Emulation.setCPUThrottlingRate", new Dictionary<string, object> { ["rate"] = 6 });

        // Whether a frame falls between is chance, so the page is opened several times.
        for (var i = 0; i < 6; i++)
        {
            await page.GotoAsync("/");
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Add a line" })).ToBeVisibleAsync();
            await Expect(page.Locator("app-results")).ToBeAttachedAsync();
            await page.WaitForTimeoutAsync(400);
            Assert.Single((await page.EvaluateAsync<int[]>("() => window.__places")).Distinct());

            // The results code arrives after the page: a page that shrinks for a moment moves the button all the same.
            Assert.Single((await page.EvaluateAsync<int[]>("() => window.__rooms")).Distinct());
        }
    }

    // A restored claim shows once its lines have their fields and descriptions, so none grows and moves what is below it. A
    // server that does not answer does not hold it back: here it answers only once the claim is seen, however slow the machine.
    [Theory]
    [InlineData(320, true)]
    [InlineData(1280, true)]
    [InlineData(1280, false)]
    [Trait("Req", "DSN-04")]
    [Trait("Req", "WS-07")]
    public async Task A_restored_claim_is_whole_when_it_is_first_shown(int width, bool answers)
    {
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var page = await ReadyAsync(2, width);
        await page.Context.AddInitScriptAsync("""
            window.__places = [];
            const look = () => {
              const add = document.getElementById('add-line');
              if (add?.checkVisibility({ visibilityProperty: true })) window.__places.push(Math.round(add.getBoundingClientRect().top - document.querySelector('app-worksheet-page').getBoundingClientRect().top));
              requestAnimationFrame(look);
            };
            requestAnimationFrame(look);
            """);
        foreach (var path in new[] { "**/api/v1/required-inputs", "**/api/v1/codes/search*" })
        {
            await page.RouteAsync(path, async route =>
            {
                await (answers ? Task.Delay(300) : seen.Task);
                await route.ContinueAsync();
            });
        }

        await page.ReloadAsync();
        await Expect(Code(page, 2)).ToBeVisibleAsync();
        seen.SetResult();
        if (answers)
        {
            await Expect(page.GetByLabel("Line 2 charge")).ToBeVisibleAsync();
            await page.WaitForTimeoutAsync(1200);
            Assert.Single((await page.EvaluateAsync<int[]>("() => window.__places")).Distinct());
        }

        await page.UnrouteAllAsync(new() { Behavior = UnrouteBehavior.IgnoreErrors });
    }

    // One line the server refuses says why, and the others keep their rates.
    [Fact]
    [Trait("Req", "WS-08")]
    public async Task A_refused_line_leaves_the_other_lines_rates()
    {
        var page = await ReadyAsync();
        var lines = page.Locator(".line");
        await Expect(lines.First).ToContainTextAsync("$100.00");
        await AddLineAsync(page);
        await Code(page, 2).FillAsync(Unlisted);
        await page.GetByLabel("Line 2 date of service").FillAsync("2026-05-01");
        await Expect(lines.Nth(1)).ToContainTextAsync("CPT codes and modifiers are not enabled here.");
        await Expect(lines.First).ToContainTextAsync("$100.00");
        await Expect(lines.First).Not.ToContainTextAsync("No Medicare rate");
        await Expect(lines.First).Not.ToContainTextAsync("CPT codes");

        // Refused again by Price claim, it is said at the field, and not a second time under it.
        await page.Locator("#price").ClickAsync();
        await Expect(Code(page, 2)).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(lines.Nth(1).GetByText("CPT codes and modifiers are not enabled here.").Filter(new() { Visible = true })).ToHaveCountAsync(1);
    }

    // What the empty claim's text names, it does: each is a link to it, not only words about a button elsewhere.
    [Fact]
    [Trait("Req", "WS-01")]
    [Trait("Req", "WS-05")]
    public async Task The_empty_claims_text_leads_to_what_it_names()
    {
        var page = await OpenAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Search for a code", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" })).ToBeFocusedAsync();
        // Importing shows what the rows should look like before it asks for the file.
        await page.GetByRole(AriaRole.Button, new() { Name = "Import a CSV file" }).ClickAsync();
        var import = page.GetByRole(AriaRole.Dialog, new() { Name = "Import CSV" });
        await Expect(import.GetByRole(AriaRole.Region, new() { Name = "Example rows" })).ToBeVisibleAsync();
        await import.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "paste rows from a spreadsheet" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Paste rows" })).ToBeVisibleAsync();
    }

    // After pricing the page rests at the estimate, past the claim's panel: the way to the next claim is beside its heading.
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "WS-09")]
    public async Task A_new_claim_is_one_press_from_a_priced_one(int width)
    {
        var page = await PricedAsync(2, width);
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "New claim", Exact = true })).ToHaveCountAsync(1);
        var next = page.GetByRole(AriaRole.Button, new() { Name = "Start a new claim" });
        await Expect(next).ToBeInViewportAsync(new() { Ratio = 1 });

        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.ScreenshotAsync(new() { Path = System.IO.Path.Combine(folder, $"next-{width}.png") });
        }

        await next.ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(0);
        await Expect(page.Locator("#undo-clear")).ToBeInViewportAsync();
        await page.Locator("#undo-clear").ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(2);
    }

    // Past the claim, its panel has left the window: Back to top stands at the bottom, clear of other controls.
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [Trait("Req", "DSN-03")]
    public async Task Back_to_top_stays_in_the_window_and_clear_of_controls(int width)
    {
        var page = await PricedAsync(4, width);
        await page.SetViewportSizeAsync(width, 640);
        var top = page.GetByRole(AriaRole.Button, new() { Name = "Back to top" });
        var (places, over) = (0, new List<string>());
        for (var y = 700; y < await page.EvaluateAsync<int>("document.documentElement.scrollHeight - innerHeight"); y += 180)
        {
            await page.EvaluateAsync("y => window.scrollTo({ top: y, behavior: 'instant' })", y);

            // Past the moment in which it slides in.
            await page.WaitForTimeoutAsync(350);
            places++;
            await Expect(top).ToBeInViewportAsync(new() { Ratio = 1 });
            var covered = await top.EvaluateAsync<string>(
                """
                e => {
                  const b = e.getBoundingClientRect();
                  return [...document.querySelectorAll('button, a, input, select, summary')].filter(o => o !== e && o.checkVisibility({ visibilityProperty: true })).filter(o => {
                    const c = o.getBoundingClientRect();
                    return c.left < b.right - 2 && c.right > b.left + 2 && c.top < b.bottom - 2 && c.bottom > b.top + 2;
                  }).map(o => (o.textContent.trim().slice(0, 40) || o.id) + ' ' + ['left', 'top', 'right', 'bottom'].map(k => Math.round(o.getBoundingClientRect()[k]) + '/' + Math.round(b[k])).join(' ')).join('; ');
                }
                """);
            if (covered != "")
            {
                over.Add($"at {y} px: {covered}");
            }
        }

        // Where fields fill the screen there may be no free place; elsewhere it takes one.
        Assert.True(over.Count * 10 <= places, $"It covers a control at {over.Count} of {places} places: {string.Join(", ", over)}");
    }

    /// <summary>Clicks the middle of what is on screen now, with no scrolling, as a person would.</summary>
    private static async Task ClickCenterAsync(IPage page, ILocator target)
    {
        var box = (await target.BoundingBoxAsync())!;
        await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
    }

    private static Task<int> ScrollAsync(IPage page) => page.EvaluateAsync<int>("() => Math.round(window.scrollY)");

    /// <summary>Each matching button's name and box in the document, to compare before and after a press.</summary>
    private static Task<string> ButtonsAsync(IPage page, string selector) =>
        page.EvaluateAsync<string>("""
            selector => Promise.allSettled(document.getAnimations().map(a => a.finished)).then(() => [...document.querySelectorAll(selector)].map(b => {
              const r = b.getBoundingClientRect();
              return `${b.textContent.trim()} ${Math.round(r.left)},${Math.round(r.top + window.scrollY)} ${Math.round(r.width)}x${Math.round(r.height)}`;
            }).join("; "))
            """, selector);

    /// <summary>Where the first line's modifiers field is in the document, and how far the page is scrolled.</summary>
    private static Task<double[]> PlaceAsync(IPage page) =>
        page.EvaluateAsync<double[]>("""
            () => {
              const f = document.querySelector('[aria-label="Line 1 modifiers, separated by spaces"]').getBoundingClientRect();
              return [Math.round(f.top + window.scrollY), Math.round(f.left), Math.round(window.scrollY)];
            }
            """);

    private static async Task<string> LineKeyAsync(IPage page) =>
        (await page.GetByLabel("Line 1 modifiers, separated by spaces").GetAttributeAsync("id"))!["modifiers-".Length..];

    private static async Task AddLineAsync(IPage page)
    {
        var add = page.GetByRole(AriaRole.Button, new() { Name = "Add a line" });
        await add.First.ClickAsync();
    }

    private static async Task FillLineAsync(IPage page, int n, string? code = null, string? modifiers = null, string? units = null)
    {
        if (code is not null)
        {
            await Code(page, n).FillAsync(code);
        }

        if (modifiers is not null)
        {
            await page.GetByLabel($"Line {n} modifiers, separated by spaces").FillAsync(modifiers);
        }

        if (units is not null)
        {
            await page.GetByLabel($"Line {n} units").FillAsync(units);
        }

        await page.GetByLabel($"Line {n} date of service").FillAsync(Day);
    }

    private static ILocator Code(IPage page, int n) => page.GetByLabel($"Line {n} code");

    private static ILocator Allowed(IPage page) =>
        page.Locator("app-estimate-set .total").Filter(new() { HasText = "Allowed amount" }).Locator(".amount").First;

    private static async Task PasteAsync(ILocator field, string text, string kind) => await field.EvaluateAsync(
        """
        (el, [text, kind]) => {
          const data = new DataTransfer();
          data.setData('text', text);
          el.focus();
          el.dispatchEvent(kind === 'paste'
            ? new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true })
            : new DragEvent('drop', { dataTransfer: data, bubbles: true, cancelable: true }));
        }
        """,
        new[] { text, kind });

    private static Func<int> Count(IPage page, string path)
    {
        var count = 0;
        page.Request += (_, request) =>
        {
            if (request.Url.EndsWith(path, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref count);
            }
        };
        return () => Volatile.Read(ref count);
    }

    public sealed class App : WebApp
    {
        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
        }
    }
}
