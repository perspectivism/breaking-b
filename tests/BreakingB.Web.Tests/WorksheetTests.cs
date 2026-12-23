using System.Globalization;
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
        await Expect(page.GetByText("State XX")).ToBeVisibleAsync();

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

    [Fact]
    [Trait("Req", "WS-07")]
    public async Task A_removed_line_undone_makes_the_estimate_current_with_no_request()
    {
        var page = await PricedAsync(lines: 2);
        var requests = Count(page, "/api/v1/price");

        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 2" }).ClickAsync();
        // The line leaves the table at once; a note under it offers the line back.
        var removed = page.GetByRole(AriaRole.List, new() { Name = "Removed lines" });
        await Expect(removed).ToContainTextAsync("Line 2");
        await Expect(page.GetByLabel("Line 2 code")).ToBeHiddenAsync();
        await Expect(page.GetByText("Last priced estimate")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Changes pending" })).ToBeVisibleAsync();

        // An Undo pressed at once after Remove is taken for a second press of it (DSN-09).
        await page.WaitForTimeoutAsync(600);
        await removed.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") }).ClickAsync();
        await Expect(page.GetByText("Last priced estimate")).ToBeHiddenAsync();
        await Expect(page.GetByText("Changes pending")).ToBeHiddenAsync();
        await Expect(removed).ToBeHiddenAsync();
        await Expect(page.GetByLabel("Line 2 code")).ToBeVisibleAsync();
        Assert.Equal(0, requests());

        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 2" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();
        await Expect(removed).ToBeHiddenAsync();
        await Expect(page.Locator("app-line-result")).ToHaveCountAsync(1);
        Assert.Equal(1, requests());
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
    [Trait("Req", "WS-07")]
    public async Task Inputs_a_code_change_cleared_come_back_with_undo()
    {
        var page = await OpenAsync();
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU", units: "2");
        await page.GetByLabel("Line 1 code").BlurAsync();

        await Code(page, 1).FillAsync("E0135");
        await Expect(page.GetByLabel("Line 1 modifiers, separated by spaces")).ToHaveValueAsync(string.Empty);
        await Expect(page.GetByLabel("Line 1 units")).ToHaveValueAsync(string.Empty);

        await page.GetByLabel("Line 1 code").BlurAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Undo", Exact = true }).ClickAsync();
        await Expect(Code(page, 1)).ToHaveValueAsync(Cane);
        await Expect(page.GetByLabel("Line 1 modifiers, separated by spaces")).ToHaveValueAsync("NU");
        await Expect(page.GetByLabel("Line 1 units")).ToHaveValueAsync("2");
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

        // By keyboard: Enter on Clear, then Enter twice on Undo.
        await page.WaitForTimeoutAsync(600);
        await clear.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(undo).ToBeFocusedAsync();
        await page.WaitForTimeoutAsync(600);
        await page.Keyboard.PressAsync("Enter");
        await Expect(clear).ToBeFocusedAsync();
        await page.WaitForTimeoutAsync(200);
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForTimeoutAsync(200);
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
    // the Remove of the line that took its place; the note's Undo brings the line back with focus on its code (WS-04).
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
        await Expect(page.GetByRole(AriaRole.List, new() { Name = "Removed lines" }).GetByRole(AriaRole.Listitem)).ToHaveCountAsync(1);
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" })).ToBeFocusedAsync();

        // By keyboard: Enter twice removes one more line, and the page does not scroll.
        await page.WaitForTimeoutAsync(600);
        var scrolled = await ScrollAsync(page);
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForTimeoutAsync(200);
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForTimeoutAsync(300);
        await Expect(page.Locator(".line")).ToHaveCountAsync(1);
        Assert.True(await ScrollAsync(page) <= scrolled, $"The page scrolled down at {width} px.");

        // The first Undo keeps focus with the notes, on the one left; the last puts it on the line's code.
        await page.WaitForTimeoutAsync(600);
        var undo = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") });
        await undo.First.ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(2);
        await Expect(undo.First).ToBeFocusedAsync();
        await page.WaitForTimeoutAsync(600);
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".line")).ToHaveCountAsync(3);
        await Expect(page.Locator("input:focus")).ToHaveAttributeAsync("aria-label", new Regex("^Line [123] code$"));
    }

    // The head's row keeps its height from the empty worksheet on: the first line moves nothing above the settings, and
    // "Claim restored." leaves with the last line (DSN-09).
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
        // A code, so its removal is offered back: a blank line is not.
        await Code(page, 1).FillAsync(Cane);

        await page.GetByRole(AriaRole.Button, new() { Name = "New claim", Exact = true }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await page.Locator("#undo-clear").ClickAsync();
        await Expect(page.GetByText("Claim restored.")).ToBeVisibleAsync();
        await page.GetByLabel("ZIP code").FillAsync("1");
        await Expect(page.GetByText("Claim restored.")).ToBeHiddenAsync();
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") }).ClickAsync();
        await Expect(Code(page, 1)).ToBeVisibleAsync();
        await Expect(page.GetByText("Claim restored.")).ToBeHiddenAsync();
    }

    // Lines brought back from the notes, in the order focus leads, keep their order; on a phone the next note's Undo
    // takes the pressed one's place on screen, and each restore is said with its fields (WS-07, WS-06).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "WS-06")]
    public async Task Lines_undone_from_the_notes_in_order_keep_their_order(int width)
    {
        var page = await ReadyAsync(lines: 3, width: width);
        for (var n = 1; n <= 3; n++)
        {
            await page.GetByLabel($"Line {n} units").FillAsync(n.ToString(CultureInfo.InvariantCulture));
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".line")).ToHaveCountAsync(1);

        await page.WaitForTimeoutAsync(600);
        var first = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") }).First;
        await first.ScrollIntoViewIfNeededAsync();
        var top = (await first.BoundingBoxAsync())!.Y;
        await ClickCenterAsync(page, first);
        var next = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") });
        await Expect(next).ToHaveCountAsync(1);
        await Expect(next).ToBeFocusedAsync();
        // Even with the page at its end: the notes keep their height while focus stays in them.
        Assert.True(Math.Abs(top - (await next.BoundingBoxAsync())!.Y) < 2, $"The next Undo moved from under the finger at {width} px.");
        await Expect(page.Locator("section.lines > p.visually-hidden[role=status]")).ToHaveTextAsync(new Regex($"^Line 1 restored: {Cane} NU, 2026-05-01, 1 unit\\. It has a Charge field\\.$"));

        await page.WaitForTimeoutAsync(600);
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".line")).ToHaveCountAsync(3);
        for (var n = 1; n <= 3; n++)
        {
            await Expect(page.GetByLabel($"Line {n} units")).ToHaveValueAsync(n.ToString(CultureInfo.InvariantCulture));
        }
    }

    // A copy and a line added from search are said; a removal said again after the Edits Undo is heard again (WS-06).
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
        await page.GetByRole(AriaRole.Group, new() { Name = "Edits" }).GetByRole(AriaRole.Button, new() { Name = "Undo" }).ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(3);
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 3" }).ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(2);
        await page.WaitForTimeoutAsync(300);
        var said = await page.EvaluateAsync<string[]>("() => window.said");
        Assert.True(said.Count(s => s.StartsWith("Line 3 removed", StringComparison.Ordinal)) >= 2, "The second removal was not said: " + string.Join(" | ", said));
    }

    // A note's Undo while pricing does nothing and says nothing; the Edits Undo stays in view when a line comes back
    // above it (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task Undo_from_a_note_waits_for_pricing_and_the_Edits_Undo_stays_in_view()
    {
        var page = await PricedAsync(lines: 4);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        var release = new TaskCompletionSource();
        await page.RouteAsync("**/api/v1/price", async route =>
        {
            await release.Task;
            await route.ContinueAsync();
        });
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();
        // Unavailable while pricing; pressed anyway, as a click on it is.
        await page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") }).ClickAsync(new() { Force = true });
        await page.WaitForTimeoutAsync(300);
        await Expect(page.Locator(".line")).ToHaveCountAsync(3);
        await Expect(page.Locator("section.lines > p.visually-hidden[role=status]")).Not.ToContainTextAsync("restored");
        release.SetResult();
        await Expect(page.GetByText("Last priced estimate")).ToBeHiddenAsync();
        await page.UnrouteAsync("**/api/v1/price");

        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        var undo = page.GetByRole(AriaRole.Group, new() { Name = "Edits" }).GetByRole(AriaRole.Button, new() { Name = "Undo" });
        await undo.ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(3);
        await page.WaitForTimeoutAsync(300);
        await Expect(undo).ToBeInViewportAsync();
    }

    // A failed ZIP code lookup is tried again when a field is left, not on every key: typing moves nothing and the live
    // region stays quiet until an answer comes (GEO-04, DSN-09).
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "GEO-04")]
    [Trait("Req", "DSN-09")]
    public async Task A_failed_ZIP_lookup_is_tried_again_when_a_field_is_left(int width)
    {
        var page = await OpenAsync(width);
        var fail = true;
        var lookups = 0;
        await page.RouteAsync("**/api/v1/locations/resolve", async route =>
        {
            lookups++;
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
        await Expect(page.GetByText("The ZIP code lookup failed.")).ToBeVisibleAsync();
        await AddLineAsync(page);
        await Expect(page.GetByText("The ZIP code lookup failed.")).ToBeVisibleAsync();
        await page.WaitForTimeoutAsync(300);
        var before = lookups;
        await page.EvaluateAsync("() => { window.zipChanges = 0; new MutationObserver(() => window.zipChanges++).observe(document.getElementById('zip-where'), { subtree: true, childList: true, characterData: true }); }");
        var code = Code(page, 1);
        var at = (await code.BoundingBoxAsync())!.Y;
        await code.PressSequentiallyAsync(Cane, new() { Delay = 60 });
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(before, lookups);
        Assert.Equal(0, await page.EvaluateAsync<int>("() => window.zipChanges"));
        Assert.Equal(at, (await code.BoundingBoxAsync())!.Y, 0.5);

        fail = false;
        await code.PressAsync("Tab");
        await Expect(page.GetByText("State XX")).ToBeVisibleAsync();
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
        await Expect(page.GetByRole(AriaRole.List, new() { Name = "Removed lines" }).GetByRole(AriaRole.Listitem)).ToHaveCountAsync(1);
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
        await Expect(status).ToHaveTextAsync(new Regex($"^Line 1 removed: {Cane} NU, 2026-05-01(, 1 unit)?\\. 1 line left\\. Undo is in the note under the lines\\.$"));
        await page.WaitForTimeoutAsync(600);
        await page.Keyboard.PressAsync("Enter");
        await Expect(status).ToHaveTextAsync(new Regex($"^Line 1 removed: {Cane} NU, 2026-05-01(, 1 unit)?\\. No lines left\\."));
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
        await page.GetByLabel("Line 1 units").FillAsync("abc");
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
        await Expect(page.GetByText("Add a line and choose Price to see the estimate.")).ToBeVisibleAsync();
        await Expect(page.Locator("#estimate-heading")).Not.ToBeFocusedAsync();
    }

    [Fact]
    [Trait("Req", "WS-07")]
    public async Task A_failed_request_keeps_the_draft_and_its_history()
    {
        var page = await ReadyAsync();
        await page.RouteAsync("**/api/v1/price", route => route.AbortAsync());
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Alert)).ToHaveTextAsync("Breaking B could not be reached. Check your connection and try again.");
        await Expect(Code(page, 1)).ToHaveValueAsync(Cane);
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Undo", Exact = true })).Not.ToHaveAttributeAsync("aria-disabled", "true");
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

    [Fact]
    [Trait("Req", "GEO-04")]
    public async Task A_ZIP_code_CMS_does_not_list_is_never_replaced_and_a_state_can_be_chosen()
    {
        var page = await OpenAsync();
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU");
        await page.GetByLabel("ZIP code").FillAsync(Unlisted);
        await Expect(page.GetByText("New ZIP codes can be missing from it.", new() { Exact = false })).ToBeVisibleAsync();

        await page.GetByLabel("Price by state instead").FillAsync("xx");
        await Expect(page.GetByLabel("Price by state instead")).ToHaveValueAsync(State);
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(Allowed(page)).ToHaveTextAsync("$100.00");
        await Expect(page.GetByLabel("ZIP code")).ToHaveValueAsync(Unlisted);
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

    // Lines brought back from the notes, top note first, return to their places whatever was removed in between (WS-07).
    [Theory]
    [InlineData(2, "1 1")]
    [InlineData(3, "1 1 1")]
    [InlineData(3, "2 2")]
    [InlineData(3, "3 2 1")]
    [InlineData(4, "3 3 2")]
    [Trait("Req", "WS-07")]
    public async Task Lines_undone_from_the_notes_return_to_their_places(int lines, string removals)
    {
        var page = await ReadyAsync(lines: lines);
        for (var n = 1; n <= lines; n++)
        {
            await page.GetByLabel($"Line {n} units").FillAsync(n.ToString(CultureInfo.InvariantCulture));
        }

        foreach (var n in removals.Split(' '))
        {
            await page.WaitForTimeoutAsync(600);
            await page.GetByRole(AriaRole.Button, new() { Name = $"Remove line {n}" }).ClickAsync();
        }

        var notes = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") });
        for (var left = removals.Split(' ').Length; left > 0; left--)
        {
            await page.WaitForTimeoutAsync(600);
            await notes.First.ClickAsync();
            await Expect(notes).ToHaveCountAsync(left - 1);
        }

        for (var n = 1; n <= lines; n++)
        {
            await Expect(page.GetByLabel($"Line {n} units")).ToHaveValueAsync(n.ToString(CultureInfo.InvariantCulture));
        }
    }

    // On a priced worksheet, every removal undone in the notes' order makes the estimate current again (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task Removals_undone_in_order_on_a_priced_worksheet_leave_it_current()
    {
        var page = await PricedAsync(lines: 2);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        var notes = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") });
        await page.WaitForTimeoutAsync(600);
        await notes.First.ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await notes.First.ClickAsync();
        await Expect(notes).ToHaveCountAsync(0);
        await Expect(page.GetByText("Last priced estimate")).ToBeHiddenAsync();
        await Expect(page.Locator("app-price-panel").GetByText("Changes pending")).ToBeHiddenAsync();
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

    // A claim under two fee schedules: each has its own amount, and only the physician's is a choice; its range is never
    // taken for the claim's (ENG-09, RES-06). With a field that is wrong, the answer waits and the field takes focus.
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
            await Expect(which).ToContainTextAsync("Medicare pays 4 different amounts for Physician fee schedule.");
            var panel = page.Locator("app-price-panel .figures");
            await Expect(panel).ToContainTextAsync("Medicare allows, Equipment and supplies");
            await Expect(panel).ToContainTextAsync("Medicare allows, Physician fee schedule");
            await Expect(panel.Locator(".total")).ToHaveCountAsync(2);

            await page.GetByLabel("Line 2 units").FillAsync("x");
            await which.GetByRole(AriaRole.Button, new() { Name = "Office (11)" }).ClickAsync();
            await Expect(which).ToBeVisibleAsync();
            await Expect(page.GetByLabel("Line 2 units")).ToBeFocusedAsync();
            await page.GetByLabel("Line 2 units").FillAsync("1");
            await which.GetByRole(AriaRole.Button, new() { Name = "Office (11)" }).ClickAsync();
            await Expect(which).ToContainTextAsync("Medicare pays 2 different amounts for Physician fee schedule.");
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
        await first.FillAsync("x");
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

    // The Edits Undo stays where it was when a line comes back above it, so a second press lands on it again, not on
    // what moved there; the restored line is whole at once (WS-07, DSN-09).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task The_Edits_Undo_stays_under_the_pointer_as_lines_come_back(int width)
    {
        var page = await PricedAsync(lines: 3, width: width);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();
        await Expect(page.GetByRole(AriaRole.List, new() { Name = "Removed lines" })).ToBeHiddenAsync();
        var undo = page.GetByRole(AriaRole.Group, new() { Name = "Edits" }).GetByRole(AriaRole.Button, new() { Name = "Undo" });
        await undo.ScrollIntoViewIfNeededAsync();
        var box = (await undo.BoundingBoxAsync())!;
        await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        await Expect(page.Locator(".line")).ToHaveCountAsync(3);
        await page.WaitForTimeoutAsync(300);
        Assert.True(Math.Abs(box.Y - (await undo.BoundingBoxAsync())!.Y) < 2, $"The Edits Undo moved at {width} px.");
        await Expect(undo).ToBeInViewportAsync();

        await page.WaitForTimeoutAsync(300);
        await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        await page.WaitForTimeoutAsync(300);
        await Expect(page.Locator(".line")).ToHaveCountAsync(3);
    }

    // The Edits Undo and Redo say the lines they take away and bring back (WS-06).
    [Fact]
    [Trait("Req", "WS-06")]
    public async Task The_Edits_Undo_and_Redo_say_the_lines_they_change()
    {
        var page = await ReadyAsync(lines: 1);
        var status = page.Locator("section.lines > p.visually-hidden[role=status]");
        var search = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
        await search.FillAsync("cane");
        await Expect(page.GetByRole(AriaRole.Option).Filter(new() { HasText = "Synthetic cane, any material" })).ToBeVisibleAsync();
        await search.PressAsync("ArrowDown");
        await search.PressAsync("Enter");
        await Expect(page.Locator(".line")).ToHaveCountAsync(2);
        var edits = page.GetByRole(AriaRole.Group, new() { Name = "Edits" });

        await edits.GetByRole(AriaRole.Button, new() { Name = "Undo" }).ClickAsync();
        await Expect(status).ToHaveTextAsync(new Regex($"^Line 2 removed: {Cane}, 2026-05-01(, 1 unit)?\\.$"));
        await edits.GetByRole(AriaRole.Button, new() { Name = "Redo" }).ClickAsync();
        await Expect(status).ToHaveTextAsync(new Regex($"^Line 2 added: {Cane}, 2026-05-01(, 1 unit)?\\."));

        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 2" }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await edits.GetByRole(AriaRole.Button, new() { Name = "Undo" }).ClickAsync();
        await Expect(status).ToHaveTextAsync(new Regex($"^Line 2 restored: {Cane}, 2026-05-01(, 1 unit)?\\."));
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

    // Enter on a note's Undo scrolled out of view leaves focus on the next Undo in view (WCAG 2.4.11).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task A_notes_Undo_pressed_out_of_view_leaves_focus_in_view()
    {
        var page = await ReadyAsync(lines: 4);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        var notes = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") });
        // Remove moves focus once the page has rendered; focus set before then would be taken back.
        await Expect(notes).ToHaveCountAsync(2);
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" })).ToBeFocusedAsync();
        await page.WaitForTimeoutAsync(100);
        await notes.First.FocusAsync();
        await page.EvaluateAsync("() => window.scrollTo(0, 0)");
        await page.WaitForTimeoutAsync(600);
        await page.Keyboard.PressAsync("Enter");
        await Expect(notes).ToHaveCountAsync(1);
        await Expect(notes).ToBeFocusedAsync();
        await Expect(notes).ToBeInViewportAsync();
    }

    // After a note's Undo, with notes left, the first press elsewhere acts on what it pressed; the notes give back their
    // height only after it (WS-07, DSN-09).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task A_press_outside_the_notes_after_their_Undo_acts_first_time(int width)
    {
        var page = await PricedAsync(lines: 4, width: width);
        var prices = 0;
        page.Request += (_, request) =>
        {
            if (request.Url.EndsWith("/api/v1/price", StringComparison.Ordinal))
            {
                prices++;
            }
        };
        for (var n = 0; n < 3; n++)
        {
            await page.WaitForTimeoutAsync(600);
            await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        }

        var notes = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") });
        await page.WaitForTimeoutAsync(600);
        await notes.First.ScrollIntoViewIfNeededAsync();
        await ClickCenterAsync(page, notes.First);
        await Expect(notes).ToHaveCountAsync(2);
        await page.WaitForTimeoutAsync(600);
        var reprice = page.Locator("#price");
        await reprice.ScrollIntoViewIfNeededAsync();
        await ClickCenterAsync(page, reprice);
        await Expect(page.GetByText("Last priced estimate")).ToBeHiddenAsync();
        Assert.Equal(1, prices);
    }

    // On an unpriced worksheet the notes end the page: after their Undo, a button above them acts first time (DSN-09). The
    // last line's Duplicate is on screen with the notes only on wider screens.
    [Theory]
    [InlineData(768)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task A_press_above_the_notes_at_the_pages_end_acts_first_time(int width)
    {
        var page = await ReadyAsync(lines: 4, width: width);
        for (var n = 0; n < 3; n++)
        {
            await page.WaitForTimeoutAsync(600);
            await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        }

        var notes = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") });
        await page.EvaluateAsync("() => window.scrollTo(0, document.documentElement.scrollHeight)");
        await page.WaitForTimeoutAsync(600);
        await ClickCenterAsync(page, notes.First);
        await Expect(notes).ToHaveCountAsync(2);
        await page.WaitForTimeoutAsync(600);
        var duplicate = page.GetByRole(AriaRole.Button, new() { Name = "Duplicate" }).Last;
        await Expect(duplicate).ToBeInViewportAsync();
        await ClickCenterAsync(page, duplicate);
        await Expect(page.Locator(".line")).ToHaveCountAsync(3);
    }

    // Steady presses on a note's Undo, put under the pointer on purpose, act at a little over double-click speed (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task Steady_presses_on_a_notes_Undo_each_bring_a_line_back()
    {
        var page = await ReadyAsync(lines: 4);
        for (var n = 0; n < 3; n++)
        {
            await page.WaitForTimeoutAsync(600);
            await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        }

        var notes = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") });
        await page.WaitForTimeoutAsync(600);
        await notes.First.ScrollIntoViewIfNeededAsync();
        var box = (await notes.First.BoundingBoxAsync())!;
        for (var n = 0; n < 3; n++)
        {
            await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
            await page.WaitForTimeoutAsync(350);
        }

        await Expect(page.Locator(".line")).ToHaveCountAsync(4);
    }

    // A line removed from the end comes back before a line added after it, as the note says (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task A_line_removed_from_the_end_comes_back_before_one_added_later()
    {
        var page = await ReadyAsync(lines: 3);
        for (var n = 1; n <= 3; n++)
        {
            await page.GetByLabel($"Line {n} units").FillAsync(n.ToString(CultureInfo.InvariantCulture));
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 3" }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await AddLineAsync(page);
        await page.GetByLabel("Line 3 units").FillAsync("4");
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing line 3") }).ClickAsync();
        for (var n = 1; n <= 4; n++)
        {
            await Expect(page.GetByLabel($"Line {n} units")).ToHaveValueAsync(n.ToString(CultureInfo.InvariantCulture));
        }

        await Expect(page.Locator("section.lines > p.visually-hidden[role=status]")).ToHaveTextAsync(new Regex("^Line 3 restored"));
    }

    // Redo of a note's Undo says the line is restored, an Undo or Redo of a typed value names the field, and Restore last
    // priced inputs says so, keeps focus on the Edits Undo and offers no removal back (WS-06, WS-07).
    [Fact]
    [Trait("Req", "WS-06")]
    [Trait("Req", "WS-07")]
    public async Task Undo_Redo_and_Restore_say_what_they_changed()
    {
        var page = await PricedAsync(lines: 2);
        var status = page.Locator("section.lines > p.visually-hidden[role=status]");
        var edits = page.GetByRole(AriaRole.Group, new() { Name = "Edits" });
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 2" }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") }).ClickAsync();
        await edits.GetByRole(AriaRole.Button, new() { Name = "Undo" }).ClickAsync();
        await Expect(status).ToHaveTextAsync(new Regex("^Line 2 removed: "));
        await edits.GetByRole(AriaRole.Button, new() { Name = "Redo" }).ClickAsync();
        await Expect(status).ToHaveTextAsync(new Regex("^Line 2 restored: "));

        await page.GetByLabel("Line 1 units").FillAsync("3");
        await page.GetByLabel("Line 1 units").BlurAsync();
        await edits.GetByRole(AriaRole.Button, new() { Name = "Undo" }).ClickAsync();
        await Expect(status).ToHaveTextAsync("Undone: line 1 units.");
        await edits.GetByRole(AriaRole.Button, new() { Name = "Redo" }).ClickAsync();
        await Expect(status).ToHaveTextAsync("Redone: line 1 units.");

        await AddLineAsync(page);
        await FillLineAsync(page, 3, Cane, "NU");
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Restore last priced inputs" }).ClickAsync();
        await Expect(status).ToHaveTextAsync(new Regex("^Last priced inputs restored\\. Line 3 removed: "));
        await Expect(page.Locator("#edits-undo")).ToBeFocusedAsync();
        await Expect(page.GetByRole(AriaRole.List, new() { Name = "Removed lines" })).ToHaveCountAsync(0);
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
        var heights = new List<double> { (await where.BoundingBoxAsync())!.Height };
        var release = new TaskCompletionSource();
        var fail = false;
        await page.RouteAsync("**/api/v1/locations/resolve", async route =>
        {
            await release.Task;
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
        await Expect(page.GetByText("Looking up this ZIP code")).ToBeVisibleAsync();
        heights.Add((await where.BoundingBoxAsync())!.Height);
        release.SetResult();
        await Expect(page.GetByText("State XX")).ToBeVisibleAsync();
        heights.Add((await where.BoundingBoxAsync())!.Height);
        // An unlisted ZIP code brings the state field with it, so its longer text moves nothing more.
        fail = true;
        await page.GetByLabel("ZIP code").FillAsync(RuralZip);
        await Expect(page.GetByText("The ZIP code lookup failed.")).ToBeVisibleAsync();
        heights.Add((await where.BoundingBoxAsync())!.Height);
        Assert.True(heights.All(h => Math.Abs(h - heights[0]) < 1), $"Heights at {width} px: {string.Join(", ", heights)}");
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

    // On touch, the click comes in a task after the finger lifts: after a note's Undo, the first tap below the notes acts
    // on what was under it, and the notes shrink back only then (WS-07, DSN-09).
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [InlineData(768)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task A_tap_below_the_notes_after_their_Undo_acts_first_time(int width)
    {
        var page = await PricedAsync(lines: 4, width: width, touch: true);
        for (var n = 0; n < 3; n++)
        {
            await page.WaitForTimeoutAsync(600);
            await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        }

        var notes = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") });
        await page.WaitForTimeoutAsync(600);
        await notes.First.ScrollIntoViewIfNeededAsync();
        var box = (await notes.First.BoundingBoxAsync())!;
        await page.Touchscreen.TapAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        await Expect(notes).ToHaveCountAsync(2);
        await page.WaitForTimeoutAsync(600);
        var undo = page.Locator("#edits-undo");
        await undo.EvaluateAsync("b => b.scrollIntoView({ block: 'center' })");
        var at = (await undo.BoundingBoxAsync())!;
        await page.Touchscreen.TapAsync(at.X + (at.Width / 2), at.Y + (at.Height / 2));
        await Expect(notes).ToHaveCountAsync(3);
        await Expect(page.Locator(".line")).ToHaveCountAsync(1);
    }

    // Notes that read differently still put each next Undo where the pressed one was: Undo starts each note (WS-07).
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    public async Task Steady_presses_bring_back_lines_whose_notes_differ(int width)
    {
        var page = await ReadyAsync(lines: 4, width: width);
        await page.GetByLabel("Line 2 units").FillAsync("2");
        await page.GetByLabel("Line 3 modifiers, separated by spaces").FillAsync("NU KX");
        await page.GetByLabel("Line 4 units").FillAsync("12");
        for (var n = 0; n < 4; n++)
        {
            await page.WaitForTimeoutAsync(600);
            await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        }

        var notes = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing ") });
        await page.WaitForTimeoutAsync(600);
        await notes.First.ScrollIntoViewIfNeededAsync();
        var box = (await notes.First.BoundingBoxAsync())!;
        for (var n = 0; n < 4; n++)
        {
            await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
            await page.WaitForTimeoutAsync(450);
        }

        await Expect(page.Locator(".line")).ToHaveCountAsync(4);
    }

    // An Undo that brings a field back says both what it undid and the field (WS-06).
    [Fact]
    [Trait("Req", "WS-06")]
    public async Task Undo_that_brings_a_field_back_says_both()
    {
        var page = await PricedAsync(lines: 2);
        var status = page.Locator("section.lines > p.visually-hidden[role=status]");
        await Code(page, 2).FillAsync("J0739");
        await Expect(page.GetByLabel("Line 2 charge")).ToBeHiddenAsync();
        await page.WaitForTimeoutAsync(600);
        await page.Locator("#edits-undo").ClickAsync();
        await Expect(status).ToHaveTextAsync("Undone: line 2 code and modifiers. Line 2 now has a Charge field.");
        // The field is added in a node of its own in a region that is not atomic, so only it is read.
        await Expect(status.Locator("span").Last).ToHaveTextAsync("Line 2 now has a Charge field.");
        await Expect(status).ToHaveAttributeAsync("aria-atomic", "false");
    }

    // A field that returns at once, because it holds a value, is still said after what was undone, never before it (WS-06).
    [Fact]
    [Trait("Req", "WS-06")]
    public async Task What_was_undone_is_said_before_the_field_it_brings_back()
    {
        var page = await PricedAsync(lines: 1);
        await page.GetByLabel("Line 1 charge").FillAsync("80.00");
        await page.GetByLabel("Line 1 charge").BlurAsync();
        await Code(page, 1).FillAsync("J0739");
        await Expect(page.GetByLabel("Line 1 charge")).ToBeHiddenAsync();
        await page.WaitForTimeoutAsync(1200);
        await page.EvaluateAsync("""
            () => {
              const status = document.querySelector('section.lines > p.visually-hidden[role=status]');
              window.heard = [];
              new MutationObserver(() => window.heard.push(status.textContent.trim())).observe(status, { childList: true, characterData: true, subtree: true });
            }
            """);
        await page.Locator("#edits-undo").ClickAsync();
        await Expect(page.Locator("section.lines > p.visually-hidden[role=status]")).ToHaveTextAsync(new Regex("^Undone: line 1 .*\\. Line 1 now has a Charge field\\.$"));
        var heard = await page.EvaluateAsync<string[]>("() => window.heard.filter(t => t !== '')");
        Assert.All(heard, text => Assert.StartsWith("Undone: ", text, StringComparison.Ordinal));
    }

    // A key that changes nothing, such as a value typed again over itself, never joins what is typed next to an earlier
    // edit: one Undo takes back only the last field (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task A_key_that_changes_nothing_joins_no_earlier_step()
    {
        var page = await ReadyAsync(lines: 2);
        var units = page.GetByLabel("Line 1 units");
        await units.FillAsync("1");
        await units.BlurAsync();
        await page.GetByLabel("Line 1 charge").FillAsync("80.00");
        await page.GetByLabel("Line 1 charge").BlurAsync();
        await units.SelectTextAsync();
        await units.PressSequentiallyAsync("12");
        await units.BlurAsync();
        await page.Locator("#edits-undo").ClickAsync();
        await Expect(units).ToHaveValueAsync("1");
        await Expect(page.GetByLabel("Line 1 charge")).ToHaveValueAsync("80.00");

        // A space typed before another modifier, after a line was removed: the line stays removed.
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 2" }).ClickAsync();
        var modifiers = page.GetByLabel("Line 1 modifiers, separated by spaces");
        await modifiers.FocusAsync();
        await modifiers.PressAsync("End");
        await modifiers.PressSequentiallyAsync(" KX");
        await modifiers.BlurAsync();
        await page.WaitForTimeoutAsync(600);
        await page.Locator("#edits-undo").ClickAsync();
        await Expect(modifiers).ToHaveValueAsync("NU");
        await Expect(page.Locator(".line")).ToHaveCountAsync(1);
    }

    // Remove says the note under the lines only when there is one: a blank line leaves none (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task Removing_a_blank_line_points_to_no_note()
    {
        var page = await ReadyAsync(lines: 1);
        await AddLineAsync(page);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 2" }).ClickAsync();
        await Expect(page.Locator("section.lines > p.visually-hidden[role=status]")).ToHaveTextAsync("Line 2 removed: no code, 2026-05-01. 1 line left.");
        await Expect(page.GetByRole(AriaRole.List, new() { Name = "Removed lines" })).ToHaveCountAsync(0);
    }

    // A Redo that removes a line again offers it as it stood, edits included, and says it as the note does (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task Redoing_a_removal_offers_the_line_with_its_edits()
    {
        var page = await PricedAsync(lines: 2);
        await page.GetByLabel("Line 2 units").FillAsync("3");
        await page.GetByLabel("Line 2 units").BlurAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 2" }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await page.Locator("#edits-undo").ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(2);
        await page.GetByRole(AriaRole.Group, new() { Name = "Edits" }).GetByRole(AriaRole.Button, new() { Name = "Redo" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.List, new() { Name = "Removed lines" })).ToContainTextAsync($"Line 2 removed: {Cane} NU, 2026-05-01, 3 units.");
        await Expect(page.Locator("section.lines > p.visually-hidden[role=status]")).ToHaveTextAsync($"Line 2 removed: {Cane} NU, 2026-05-01, 3 units. Undo is in the note under the lines.");
        await page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing line 2") }).ClickAsync();
        await Expect(page.GetByLabel("Line 2 units")).ToHaveValueAsync("3");
    }

    // The bar's buttons keep their places from the empty worksheet on: typing moves nothing, and Undo and Redo pressed
    // steadily at one spot walk to the empty worksheet and back, landing on nothing else (WS-07, DSN-09).
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [InlineData(768)]
    [InlineData(1280)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task Undo_and_Redo_keep_their_place_to_the_empty_worksheet_and_back(int width)
    {
        var page = await OpenAsync(width);
        var bar = await ButtonsAsync(page, "div.bar button");
        await page.GetByLabel("ZIP code").PressSequentiallyAsync("1");
        Assert.Equal(bar, await ButtonsAsync(page, "div.bar button"));
        await page.GetByLabel("ZIP code").PressAsync("Backspace");
        Assert.Equal(bar, await ButtonsAsync(page, "div.bar button"));

        page = await PricedAsync(lines: 1, width: width);
        var edits = page.GetByRole(AriaRole.Group, new() { Name = "Edits" });
        foreach (var (name, x) in new[] { ("Undo", 0.5f), ("Redo", 0.25f) })
        {
            var button = edits.GetByRole(AriaRole.Button, new() { Name = name });
            await button.ScrollIntoViewIfNeededAsync();
            var left = (await button.BoundingBoxAsync())!.X;
            for (var n = 0; n < 12 && await button.GetAttributeAsync("aria-disabled") != "true"; n++)
            {
                var box = (await button.BoundingBoxAsync())!;
                Assert.True(Math.Abs(left - box.X) < 1, $"{name} moved sideways at {width} px.");
                await page.Mouse.ClickAsync(box.X + (box.Width * x), box.Y + (box.Height / 2));
                await page.WaitForTimeoutAsync(700);
            }

            await Expect(button).ToHaveAttributeAsync("aria-disabled", "true");
            await Expect(page.Locator(".line")).ToHaveCountAsync(name == "Undo" ? 0 : 1);
        }

        await Expect(Code(page, 1)).ToHaveValueAsync(Cane);
        await Expect(page.Locator("app-price-panel").GetByText("Changes pending")).ToBeHiddenAsync();
    }

    // Enter twice on Restore last priced inputs restores once: focus moved to the Edits Undo, which takes no second
    // press (DSN-09).
    [Fact]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task Restore_pressed_twice_by_key_restores_once()
    {
        var page = await PricedAsync(lines: 1);
        await page.GetByLabel("Line 1 units").FillAsync("3");
        await page.GetByLabel("Line 1 units").BlurAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Restore last priced inputs" }).FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForTimeoutAsync(150);
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForTimeoutAsync(300);
        await Expect(page.GetByLabel("Line 1 units")).ToHaveValueAsync(string.Empty);
        await Expect(page.Locator("app-price-panel").GetByText("Changes pending")).ToBeHiddenAsync();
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

    // A priced line the Edits Undo takes away again, after Restore last priced inputs, is offered back in a note (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task A_priced_line_undo_takes_away_again_is_offered_back()
    {
        var page = await PricedAsync(lines: 2);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 2" }).ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Restore last priced inputs" }).ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(2);
        await page.WaitForTimeoutAsync(600);
        await page.Locator("#edits-undo").ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(1);
        await Expect(page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Undo removing line 2") })).ToBeVisibleAsync();
        await Expect(page.Locator("section.lines > p.visually-hidden[role=status]")).ToHaveTextAsync(new Regex("^Line 2 removed: .*\\. Undo is in the note under the lines\\.$"));
    }

    // Duplicate with some of the copy on screen moves nothing; the ZIP code's resting hint is outside its live region
    // (DSN-09, WS-06).
    [Fact]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "WS-06")]
    public async Task Duplicate_mid_screen_moves_nothing_and_the_resting_ZIP_hint_is_not_announced()
    {
        var page = await OpenAsync();
        await Expect(page.GetByText("Where the service was given.")).ToBeVisibleAsync();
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

    // On a phone, steady presses on the Edits Undo stay on it: Restore keeps its place while dimmed, so the bar never
    // re-wraps (WS-07, DSN-09).
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [Trait("Req", "WS-07")]
    [Trait("Req", "DSN-09")]
    public async Task Steady_Edits_Undo_presses_on_a_phone_stay_on_Undo(int width)
    {
        var page = await PricedAsync(lines: 1, width: width);
        foreach (var value in new[] { "2", "3", "4" })
        {
            await page.GetByLabel("Line 1 units").FillAsync(value);
            await page.GetByLabel("Line 1 units").BlurAsync();
        }

        var undo = page.Locator("#edits-undo");
        await undo.ScrollIntoViewIfNeededAsync();
        var box = (await undo.BoundingBoxAsync())!;
        for (var n = 0; n < 3; n++)
        {
            await page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
            await page.WaitForTimeoutAsync(800);
        }

        await Expect(page.Locator(".line")).ToHaveCountAsync(1);
        await Expect(page.GetByLabel("Line 1 units")).ToHaveValueAsync(string.Empty);
        Assert.True(Math.Abs(box.X - (await undo.BoundingBoxAsync())!.X) < 1, $"Undo moved sideways at {width} px.");
    }

    // A priced line an Undo walks back past adding is offered back as it was priced, never blank (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task Walking_back_past_a_priced_lines_adding_offers_it_as_priced()
    {
        var page = await PricedAsync(lines: 1);
        await AddLineAsync(page);
        await FillLineAsync(page, 2, Cane, "NU");
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();
        await Expect(page.GetByText("Last priced estimate")).ToBeHiddenAsync();
        var undo = page.Locator("#edits-undo");
        for (var n = 0; n < 8 && await page.Locator(".line").CountAsync() > 1; n++)
        {
            await page.WaitForTimeoutAsync(600);
            await undo.ClickAsync();
        }

        await Expect(page.Locator(".line")).ToHaveCountAsync(1);
        await Expect(page.GetByRole(AriaRole.List, new() { Name = "Removed lines" })).ToContainTextAsync($"Line 2 removed: {Cane} NU, 2026-05-01");
    }

    // Typing that ends where it began leaves no undo step, nor does a date filled with the value it had, so Undo undoes
    // the modifiers typed before them (WS-07).
    [Fact]
    [Trait("Req", "WS-07")]
    public async Task Typing_undone_by_hand_leaves_no_undo_step()
    {
        var page = await ReadyAsync(lines: 1);
        var units = page.GetByLabel("Line 1 units");
        await units.PressSequentiallyAsync("5");
        await units.PressAsync("Backspace");
        await units.BlurAsync();
        await page.Locator("#edits-undo").ClickAsync();
        await Expect(page.Locator("section.lines > p.visually-hidden[role=status]")).ToHaveTextAsync("Undone: line 1 modifiers.");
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
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Equipment and supplies" })).ToHaveCountAsync(0);

        await page.Locator("#price").ClickAsync();
        await Expect(page.Locator("app-line-result").First).ToContainTextAsync("$200.00");
    }

    // A rate that could not be read says so, never that there is none, and the next change asks again (WS-08).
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
        await page.GetByLabel("Line 1 units").FillAsync("2");
        await Expect(rate).ToContainTextAsync("$200.00");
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
    // National rates are a choice of their own, labeled on the line and in the estimate (WS-01).
    [Fact]
    [Trait("Req", "WS-01")]
    public async Task A_claim_needs_its_ZIP_code_unless_national_rates_are_chosen()
    {
        var page = await OpenAsync();
        await AddLineAsync(page);
        await FillLineAsync(page, 1, Cane, "NU");
        var zip = page.GetByLabel("ZIP code");
        await Expect(zip).Not.ToHaveAttributeAsync("aria-invalid", "true");
        await page.Locator("#price").ClickAsync();
        await Expect(page.Locator("app-price-panel").GetByRole(AriaRole.Alert)).ToHaveTextAsync("Enter the ZIP code where the service was given or, for equipment, where the patient lives.");
        await Expect(zip).ToBeFocusedAsync();
        await Expect(zip).ToHaveAttributeAsync("aria-invalid", "true");

        await page.GetByRole(AriaRole.Button, new() { Name = "No ZIP code? Use national rates" }).ClickAsync();
        await Expect(zip).Not.ToHaveAttributeAsync("aria-invalid", "true");
        await page.Locator("#price").ClickAsync();
        await Expect(page.Locator("#price")).ToHaveTextAsync("Reprice claim");

        // The next claim asks for its ZIP code again.
        await page.GetByRole(AriaRole.Button, new() { Name = "New claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "No ZIP code? Use national rates" })).ToBeVisibleAsync();
    }

    // The ZIP code field is described by its resting hint, outside the live region (WS-06).
    [Fact]
    [Trait("Req", "WS-06")]
    public async Task The_ZIP_code_field_is_described_by_its_resting_hint()
    {
        var page = await OpenAsync();
        await Expect(page.GetByLabel("ZIP code")).ToHaveAccessibleDescriptionAsync("Where the service was given.");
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
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Who provided the services" })).ToBeVisibleAsync();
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
            await Expect(panel).ToContainTextAsync("Medicare allows");
            await units.ScrollIntoViewIfNeededAsync();
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = System.IO.Path.Combine(folder, $"physician-{width}.png") });
                await page.ScreenshotAsync(new() { Path = System.IO.Path.Combine(folder, $"physician-full-{width}.png"), FullPage = true });
            }

            var share = await panel.EvaluateAsync<double>("e => e.getBoundingClientRect().height / innerHeight");
            Assert.True(share < (width < 960 ? 0.3 : 0.5), $"The panel takes {share:P0} of a window of {width} by {height} px.");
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

    [Fact]
    [Trait("Req", "ING-19")]
    [Trait("Req", "WS-08")]
    public async Task A_refused_publication_date_says_why_on_its_field_and_on_the_line()
    {
        var page = await ReadyAsync();
        var rate = page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" });
        await Expect(rate).ToContainTextAsync("$100.00");
        await page.GetByText("Advanced pricing", new() { Exact = true }).ClickAsync();
        var published = page.GetByLabel("Price as published on a date");
        await published.FillAsync("2099-01-01");

        // The rate shown is no longer that of the claim as it stands.
        await Expect(rate).Not.ToContainTextAsync("$100.00");
        await page.Locator("#price").ClickAsync();
        await Expect(page.Locator("#worksheet-publishedAsOf-error")).ToBeVisibleAsync();
        await Expect(published).ToHaveAttributeAsync("aria-invalid", "true");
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
        await page.RunAndWaitForFileChooserAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Import a CSV file" }).ClickAsync());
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
