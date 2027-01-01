using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BreakingB.Api.Tests;
using BreakingB.Bulk.Jobs;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Npgsql;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// Bulk jobs in the browser on SYNTHETIC files (BULK-01, BULK-11): add a file, review and edit a flagged claim, Price
/// all, then the summary, filters, downloads and opening a claim in the worksheet. Amounts come from
/// <see cref="TestWorld"/>, so they are arithmetic only.
/// </summary>
public sealed class JobsTests(JobsTests.App web) : IClassFixture<JobsTests.App>
{
    /// <summary>A cane is priced in a state, so its line without a ZIP code waits for review.</summary>
    private static readonly string CaneCsv = $"claim,code,modifier,units,date,charge\n=TESTCLAIM1,{TestWorld.Cane},NU,1,2026-05-01,45\n";

    [Fact]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "BULK-11")]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "EXP-09")]
    [Trait("Req", "WS-05")]
    public async Task A_flagged_claim_is_edited_priced_filtered_downloaded_and_opened_in_the_worksheet()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Link, new() { Name = "Bulk jobs" }).ClickAsync();
        await AddAsync(page, CaneCsv);

        // Reading the upload is background work; under the full test run it can take longer than the default wait.
        await Expect(page.GetByText("Ready for review")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        var claim = page.GetByRole(AriaRole.Region, new() { Name = "Claim 1" });
        await Expect(claim).ToContainTextAsync("Needs");
        // By keyboard, Edit goes to the first field it opens, and Cancel back to Edit.
        var edit = claim.GetByRole(AriaRole.Button, new() { Name = "Edit claim" });
        var why = claim.GetByText("Needs", new() { Exact = false });
        await Expect(why).ToBeVisibleAsync();
        await edit.PressAsync("Enter");
        await Expect(claim.GetByLabel("Line 1 code")).ToBeFocusedAsync();
        await Expect(why).ToBeVisibleAsync();
        await claim.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).PressAsync("Enter");
        await Expect(edit).ToBeFocusedAsync();
        await edit.ClickAsync();
        await Expect(claim.GetByLabel("Line 1 code")).ToBeFocusedAsync();

        // A cell breaking the server's rule says so on Save, with the server's message, and nothing is sent (DSN-09).
        var zip = claim.GetByLabel("Line 1 ZIP code");
        await zip.FillAsync("123");
        await Expect(zip).Not.ToHaveAttributeAsync("aria-invalid", "true");
        // A slow press: the error waits for its end, or Save would move from under the pointer and the press be lost.
        await claim.GetByRole(AriaRole.Button, new() { Name = "Save edits" }).ClickAsync(new() { Delay = 300 });
        await Expect(zip).ToBeFocusedAsync();
        await Expect(claim.Locator("#edit-1-zip-error")).ToHaveTextAsync("Enter five digits, or nine.");
        await zip.FillAsync(TestWorld.Zip);
        await Expect(claim.Locator("#edit-1-zip-error")).ToHaveCountAsync(0);

        await claim.GetByRole(AriaRole.Button, new() { Name = "Save edits" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Claim 1 saved." })).ToBeVisibleAsync();
        await Expect(page.GetByText("No claim needs review.")).ToBeVisibleAsync();

        // Nothing is left to edit, so the keyboard is at Price all; the word about the edit goes with the pricing.
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Price all" })).ToBeFocusedAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync();
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await Expect(page.GetByText("Claim 1 saved.")).ToHaveCountAsync(0);
        await web.RunJobsAsync();
        // While the lines are on their way, or could not be read, the table says that, and not that none matches.
        var held = new TaskCompletionSource();
        await page.RouteAsync("**/results?**", async route => { await held.Task; await route.AbortAsync(); });
        await page.ReloadAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Summary" })).ToBeVisibleAsync();

        var lines = page.GetByRole(AriaRole.Region, new() { Name = "Lines, flagged claims first" });
        await Expect(lines).ToContainTextAsync("Reading the lines…");
        await Expect(lines.GetByText("No line matches.")).ToHaveCountAsync(0);
        held.SetResult();
        await Expect(lines.GetByRole(AriaRole.Alert)).ToHaveTextAsync("The lines could not be read. Refresh the page to try again.");
        await Expect(lines.GetByText("No line matches.")).ToHaveCountAsync(0);
        await page.UnrouteAsync("**/results?**");
        await page.ReloadAsync();
        var row = lines.GetByRole(AriaRole.Row).Filter(new() { HasText = TestWorld.Cane });
        await Expect(row).ToContainTextAsync("Priced");
        await Expect(row).ToContainTextAsync("Priced, edited before pricing");

        // A status bar filters the table; selecting it again shows every line (DSN-08). The filters narrow it too.
        var priced = page.GetByRole(AriaRole.Button, new() { Name = "Priced", Exact = false });
        await priced.ClickAsync();
        await Expect(priced).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(row).ToBeVisibleAsync();
        await priced.ClickAsync();
        await Expect(priced).ToHaveAttributeAsync("aria-pressed", "false");
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Status" }).SelectOptionAsync("unavailable");
        await Expect(lines.GetByText("No line matches.")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Status" }).SelectOptionAsync("");
        await Expect(row).ToBeVisibleAsync();

        // On paper: every count of the summary, though a press on one filters the table, and nothing about what only a screen can do.
        await PrintedAsync(page, "print-job", ["1 line"], [page.Locator("button.bar"), row], [page.GetByRole(AriaRole.Heading, new() { Name = "Downloads" }), page.GetByRole(AriaRole.Heading, new() { Name = "Delete job" }), page.GetByText("Deletes the job's inputs", new() { Exact = false }), lines.Locator("th.screen-only"), page.GetByRole(AriaRole.Combobox, new() { Name = "Status" })]);

        await page.GetByLabel("Show every column").CheckAsync();
        await PrintedAsync(page, "print-job-wide", ["ZIP code", TestWorld.Zip], [row], []);
        await page.GetByLabel("Show every column").UncheckAsync();

        // Downloads leave the job as it is; a cell a spreadsheet would run as a formula is escaped (BULK-11).
        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Lines (CSV)" }).ClickAsync());
        var csv = await File.ReadAllTextAsync((await download.PathAsync())!, TestContext.Current.CancellationToken);
        Assert.Contains(TestWorld.Cane, csv, StringComparison.Ordinal);
        Assert.Contains("'=TESTCLAIM1", csv, StringComparison.Ordinal);

        await page.GetByRole(AriaRole.Button, new() { Name = "Open claim 1 in the worksheet" }).ClickAsync();
        await Expect(page.GetByLabel("Line 1 code")).ToHaveValueAsync(TestWorld.Cane);
        await Expect(page.GetByText("Imported", new() { Exact = true }).First).ToBeVisibleAsync();
    }

    // The summary counts every line once by what came of it, says what to do about flagged and skipped claims, and names
    // reasons in words. The cane is $100 for NU, at most 10 units on a line (synthetic); RR has no amount.
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "BULK-11")]
    [Trait("Req", "DSN-08")]
    public async Task The_summary_tells_denied_flagged_and_skipped_apart_in_words(int width)
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Check what Medicare paid" })).ToContainTextAsync("You don’t need to estimate the claims first.");
        string Row(int claim, string modifier, int units, string date) => $"{claim},{TestWorld.Cane},{modifier},{units},{date},{TestWorld.Zip}\n";
        await AddAsync(page, "claim,code,modifier,units,date,zip\n" + Row(1, "NU", 1, "2026-05-01") + Row(2, "NU", 11, "2026-05-01") + Row(3, "RR", 1, "2026-05-01") + Row(4, "NU", 1, "TEST"));
        await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync(new() { Timeout = 15_000 });
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.RunJobsAsync();
        await page.SetViewportSizeAsync(width, 900);
        await page.ReloadAsync();

        var summary = page.GetByRole(AriaRole.Region, new() { Name = "Summary" });
        var bars = summary.Locator(".bars > .bar");
        await Expect(bars).ToHaveCountAsync(5);
        Assert.Equal(
            ["Priced|1 line", "Denied|1 line", "Estimate unavailable|1 line", "Flagged|1 claim", "Skipped|1 claim"],
            await bars.EvaluateAllAsync<string[]>("a => a.map(b => [...b.children].map(c => c.textContent.trim()).filter(t => t).join('|'))"));
        await Expect(summary).ToContainTextAsync("To fix one, open it in the worksheet");
        await Expect(summary).ToContainTextAsync("Correct them in the file, then add it again.");
        await Expect(summary).Not.ToContainTextAsync("mue_line_denied");

        var lines = page.GetByRole(AriaRole.Region, new() { Name = "Lines, flagged claims first" });
        await page.GetByRole(AriaRole.Button, new() { Name = "Denied", Exact = false }).ClickAsync();
        await Expect(lines.Locator("td[data-label='Status']")).ToHaveTextAsync(["Denied"]);
        await Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Status" })).ToHaveValueAsync("denied");
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Status" }).SelectOptionAsync("");
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Reason" }).SelectOptionAsync(new SelectOptionValue { Label = "Units above a medically unlikely edit on a line: denied" });
        await Expect(lines.Locator("td[data-label='Status']")).ToHaveTextAsync(["Denied"]);
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"summary-{width}.png"), FullPage = true });
        }

        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "WS-05")]
    public async Task A_line_kept_out_of_pricing_stays_out_of_the_worksheet_and_the_page_says_so()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");

        // The second line counts minutes (SV103 MJ) for a drug, which is paid by the unit.
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug),
            .. Synthetic837.Line(2, TestWorld.Drug, units: "30", unitBasis: "MJ"),
        ];
        await AddAsync(page, Synthetic837.File(body), "claims.txt");
        await Expect(page.GetByText("Ready for review")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync();

        // The job is queued only once the page has its answer.
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.RunJobsAsync();
        await page.ReloadAsync();

        string? told = null;
        page.Dialog += (_, dialog) =>
        {
            told = dialog.Message;
            _ = dialog.AcceptAsync();
        };
        await page.GetByRole(AriaRole.Button, new() { Name = "Open claim 1 in the worksheet" }).ClickAsync();
        await Expect(page.GetByLabel("Line 1 code")).ToHaveValueAsync(TestWorld.Drug);
        await Expect(page.GetByLabel("Line 2 code")).ToHaveCountAsync(0);
        Assert.Equal(
            "Line 2 of claim 1 stays out of the worksheet: the line counts minutes, and Medicare pays only anesthesia by the minute. Open the rest?",
            told);
    }

    // A file is dropped on the box as well as chosen; let go beside it, nothing happens, where the browser would open the file
    // in place of the page.
    [Fact]
    [Trait("Req", "BULK-01")]
    public async Task A_dropped_file_is_added_and_one_dropped_beside_the_box_does_nothing()
    {
        static Task<string> DropAsync(ILocator on, string name, string text) => on.EvaluateAsync<string>(
            """
            (el, [name, text]) => {
              const data = new DataTransfer();
              data.items.add(new File([text], name));
              return ['dragover', 'drop'].map(kind => !el.dispatchEvent(new DragEvent(kind, { dataTransfer: data, bubbles: true, cancelable: true }))).join();
            }
            """,
            new[] { name, text });

        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        var claims = Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug)]);
        var estimate = page.GetByRole(AriaRole.Region, new() { Name = "Estimate what Medicare should pay" });
        await Expect(estimate).ToContainTextAsync("or drop it here");

        // True: the page took the event, so the browser does nothing of its own with the file.
        Assert.Equal("true,true", await DropAsync(page.Locator("h1"), "monday.837p", claims));
        await page.GotoAsync("/");
        Assert.Equal("true,true", await DropAsync(page.Locator("h1"), "monday.837p", claims));
        await page.GotoAsync("/jobs");
        await Expect(page.Locator("app-payment-check, app-jobs-page").First).ToBeVisibleAsync();
        Assert.Equal("true,true", await DropAsync(estimate, "monday.837p", claims));
        await Expect(page.GetByText("Ready for review")).ToBeVisibleAsync(new() { Timeout = 15_000 });

        // Dropped on the payment check, each file goes where it belongs by what is in it.
        await page.GotoAsync("/jobs");
        var check = page.GetByRole(AriaRole.Region, new() { Name = "Check what Medicare paid" });
        await DropAsync(check, "whatever.name", claims);
        await Expect(check.GetByRole(AriaRole.List, new() { Name = "The claims you sent (837)" })).ToContainTextAsync("whatever.name");
    }

    // While files are dragged over the page the boxes light up, and the one under them says to let go; nothing moves, and
    // crossing what is in a box does not end it.
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "DSN-07")]
    public async Task Files_dragged_over_a_box_say_where_to_let_go(int width)
    {
        static Task DragAsync(ILocator on, string kind, string? to = null) => on.EvaluateAsync(
            """
            (el, [kind, to]) => {
              const data = new DataTransfer();
              data.items.add(new File(['x'], 'monday.837p'));
              const other = to ? el.querySelector(to) ?? document.querySelector(to) : null;
              el.dispatchEvent(new DragEvent(kind, { dataTransfer: data, bubbles: true, cancelable: true, relatedTarget: other }));
            }
            """,
            new[] { kind, to });

        var page = await web.OpenAsync(width, identity: $"user-{Guid.NewGuid():N}", roles: "User");
        await page.GotoAsync("/jobs");
        var check = page.GetByRole(AriaRole.Region, new() { Name = "Check what Medicare paid" });
        var go = check.Locator(".let-go");
        await Expect(go).ToHaveCSSAsync("opacity", "0");
        const string Places = "() => [...document.querySelectorAll('.choices h2, .choices button')].filter(e => !e.closest('details')).map(e => { const b = e.getBoundingClientRect(); return [b.left, b.top].join(' '); }).join()";
        var before = await page.EvaluateAsync<string>(Places);

        await DragAsync(page.Locator("h1"), "dragover");
        await Expect(page.Locator("body")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("dragging-files"));
        await Expect(page.Locator("body")).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("dragging-files"));

        await check.GetByRole(AriaRole.Heading, new() { Name = "Check what Medicare paid" }).ScrollIntoViewIfNeededAsync();
        before = await page.EvaluateAsync<string>(Places);
        await DragAsync(check, "dragover");
        await Expect(go).ToHaveCSSAsync("opacity", "1");
        await Expect(go).ToHaveTextAsync("Let go to add these files");
        Assert.Equal(before, await page.EvaluateAsync<string>(Places));
        await Expect(go.Locator("span")).ToBeInViewportAsync();
        await Expect(check.GetByRole(AriaRole.Heading, new() { Name = "Check what Medicare paid" })).ToHaveCSSAsync("opacity", "0.25");
        await page.LookAsync($"drag-over-{width}");
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
        await page.EvaluateAsync("() => Promise.allSettled(document.getAnimations().map(a => a.finished)).then(() => {})");
        await page.LookAsync($"drag-over-dark-{width}");
        // Forced colors drop the background and the shadow, so the words keep an outline.
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light, ForcedColors = ForcedColors.Active });
        await Expect(go.Locator("span")).ToHaveCSSAsync("border-top-style", "solid");
        await Expect(go.Locator("span")).ToHaveCSSAsync("border-top-width", "2px");
        await page.LookAsync($"drag-over-forced-{width}");
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light, ForcedColors = ForcedColors.None });
        await DragAsync(check, "dragleave", "h2");
        await Expect(check).ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\bover\b"));
        await DragAsync(check, "dragleave", "h1");
        await Expect(check).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\bover\b"));
        await Expect(go).ToHaveCSSAsync("opacity", "0");
    }

    [Fact]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "BULK-05")]
    [Trait("Req", "ENG-12")]
    public async Task A_refused_file_says_why_and_a_deleted_job_is_gone()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");

        // Estimates as of a reference date only when asked for (ENG-12).
        await Expect(page.GetByLabel("Use earlier rates when Medicare hasn’t published new ones yet")).Not.ToBeCheckedAsync();
        await AddAsync(page, "not,a,claim,file\n1,2,3,4\n");
        await Expect(page.GetByRole(AriaRole.Alert)).ToBeVisibleAsync();
        await Expect(page.GetByText("Refused")).ToBeVisibleAsync();

        page.Dialog += (_, dialog) => _ = dialog.AcceptAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Delete job" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Bulk jobs", Level = 1 })).ToBeVisibleAsync();
        await Expect(page.GetByText("No jobs yet.", new() { Exact = false })).ToBeVisibleAsync();
    }

    [Fact]
    [Trait("Req", "BULK-01")]
    public async Task Only_users_and_admins_find_bulk_jobs()
    {
        var client = await web.OpenAsync(identity: $"client-{Guid.NewGuid():N}", roles: "ApiClient");
        await client.GotoAsync("/");
        await Expect(client.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToBeVisibleAsync();
        await Expect(client.GetByRole(AriaRole.Link, new() { Name = "Bulk jobs" })).ToHaveCountAsync(0);
        await client.GotoAsync("/jobs");
        await Expect(client.GetByRole(AriaRole.Heading, new() { Level = 1 })).Not.ToHaveTextAsync("Bulk jobs");

        var admin = await web.OpenAsync(identity: $"admin-{Guid.NewGuid():N}", roles: "Admin");
        await admin.GotoAsync("/jobs");
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Bulk jobs", Level = 1 })).ToBeVisibleAsync();
    }

    [Fact]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "RESP-04")]
    public async Task The_jobs_screens_pass_automated_accessibility_checks_without_sideways_scrolling()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        await FitsEveryWidthAsync(page, "Bulk jobs");

        await AddAsync(page, CaneCsv);
        await Expect(page.GetByText("Ready for review")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Edit claim" }).ClickAsync();
        await Expect(page.GetByLabel("Line 1 code")).ToBeFocusedAsync();
        await FitsEveryWidthAsync(page, "Bulk job");

        await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync();
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.RunJobsAsync();
        await page.ReloadAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Summary" })).ToBeVisibleAsync();
        await FitsEveryWidthAsync(page, "Bulk job");
        Assert.Empty(await page.ViolationsAsync());
    }

    // Review asks for the rental month as the worksheet does: by choice, until a modifier gives it.
    [Fact]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "WS-02")]
    public async Task Review_asks_for_the_rental_month_by_choice()
    {
        var snapshots = web.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForReview);
        try
        {
            var page = await OpenAsync($"user-{Guid.NewGuid():N}");
            await page.GotoAsync("/jobs");
            await AddAsync(page, $"claim,code,modifiers,units,date,charge,zip\n1,{TestWorld.Bed},RR,1,2026-05-01,90,{TestWorld.Zip}\n1,{TestWorld.Cane},NU,1,2026-05-01,45,{TestWorld.Zip}\n1,{TestWorld.Bed},RR,1,2026-06-01,90,{TestWorld.Zip}\n");
            var claim = page.GetByRole(AriaRole.Region, new() { NameRegex = new Regex("^Claim 1\\b") });
            await Expect(claim).ToContainTextAsync("Needs the rental month: Medicare pays the full monthly fee for months 1 to 3", new() { Timeout = 15_000 });
            await claim.GetByRole(AriaRole.Button, new() { Name = "Edit claim" }).ClickAsync();
            var month = claim.GetByLabel("Line 1 rental month");
            var modifiers = claim.GetByLabel("Line 1 modifiers");
            await month.SelectOptionAsync("Months 4 to 13");
            await modifiers.FillAsync("RR KH");
            await Expect(claim.GetByText("KH means month 1. Change the rental month or the modifier.")).ToBeVisibleAsync();
            await modifiers.FillAsync("RR KJ");
            await Expect(claim.GetByText("4 to 13, from modifier KJ")).ToBeVisibleAsync();
            await Expect(month).ToHaveCountAsync(0);
            await modifiers.FillAsync("RR");
            await Expect(month).ToHaveValueAsync("4");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, "month-job.png"), FullPage = true });
            }

            // The months are those of the code that asked. The cane beside it is not asked for one.
            await Expect(claim.GetByLabel("Line 2 code")).ToBeVisibleAsync();
            await Expect(claim.GetByLabel("Line 2 rental month")).ToHaveCountAsync(0);
            await claim.GetByLabel("Line 1 code").FillAsync(TestWorld.Stimulator);
            await Expect(month).ToHaveCountAsync(0);
            await Expect(claim.GetByText("Asked again if the new code is rented")).ToBeVisibleAsync();
            await claim.GetByLabel("Line 1 code").FillAsync(TestWorld.Bed);
            await Expect(month.Locator("option")).ToHaveCountAsync(4);
            await Expect(month).ToHaveValueAsync("4");

            await claim.GetByRole(AriaRole.Button, new() { Name = "Save edits" }).ClickAsync();
            // The month saved is still a choice, and a line bought instead of rented is saved without one.
            await Expect(page.GetByText("Claim 1 saved.")).ToBeVisibleAsync();
            await claim.GetByRole(AriaRole.Button, new() { Name = "Edit claim" }).ClickAsync();
            await Expect(month.Locator("option")).ToHaveTextAsync(["Choose", "Months 1 to 3", "Months 4 to 13", "After month 13"]);
            await Expect(month).ToHaveValueAsync("4");
            await claim.GetByLabel("Line 1 code").FillAsync(TestWorld.Cane);
            await modifiers.FillAsync("NU");
            await page.LookAsync("month-other-code");
            await claim.GetByLabel("Line 3 rental month").SelectOptionAsync("Months 4 to 13");
            var request = await page.RunAndWaitForRequestAsync(() => claim.GetByRole(AriaRole.Button, new() { Name = "Save edits" }).ClickAsync(), r => r.Method == "PATCH");
            Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(request.PostData!).RootElement.GetProperty("claims")[0].GetProperty("lines")[0].GetProperty("fields").GetProperty("rentalMonth").ValueKind);
            await Expect(page.GetByText("No claim needs review.")).ToBeVisibleAsync();
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // RCN-01: the files of a payment check wait for the start too, wherever the reader goes, and nothing more can be added to
    // them meanwhile. The other box waits for them.
    [Fact]
    [Trait("Req", "RCN-01")]
    public async Task A_payment_check_sent_while_Breaking_B_starts_is_still_there_after_another_page()
    {
        static FilePayload Text(string name, string text) => new() { Name = name, MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(text) };
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        var starting = true;
        await page.RouteAsync(url => new Uri(url).AbsolutePath == "/api/v1/jobs", route => starting && route.Request.Method == "POST"
            ? route.FulfillAsync(new() { Status = 503, ContentType = "application/problem+json", Headers = new Dictionary<string, string> { ["Retry-After"] = "1" }, Body = Starting })
            : route.ContinueAsync());
        await page.GotoAsync("/jobs");
        var check = page.GetByRole(AriaRole.Region, new() { Name = "Check what Medicare paid" });
        await check.Locator("input[type=file]").First.SetInputFilesAsync(
        [
            Text("claims.837", Synthetic837.File(Synthetic837.OneDrugClaim())),
            Text("payment.835", Synthetic835.File(0m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [new("CO", "TEST1", 45m)])])),
        ]);
        await Expect(check.GetByText("payment.835").First).ToBeVisibleAsync();
        await check.GetByRole(AriaRole.Button, new() { Name = "Compare payments" }).ClickAsync();
        var other = page.GetByRole(AriaRole.Region, new() { Name = "Estimate what Medicare should pay" });
        await Expect(check.GetByText("Breaking B is still starting. It reads your files as soon as it is ready…")).ToBeVisibleAsync();
        await DropAsync(check, "more.837");
        await Expect(check.GetByRole(AriaRole.Alert)).ToContainTextAsync("Your files are still being added, so this one was not.");
        await DropAsync(other, "second.csv");
        await Expect(other.GetByRole(AriaRole.Alert)).ToContainTextAsync("Your payment check is still being added, so this file was not.");
        await Expect(other.GetByRole(AriaRole.Button, new() { Name = "Choose claim file" })).ToBeDisabledAsync();
        await Expect(other.GetByText("Your payment check is being added first")).ToBeVisibleAsync();
        await page.LookAsync("payment-check-starting");

        await page.GetByRole(AriaRole.Link, new() { Name = "Worksheet", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim", Level = 1 })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Bulk jobs", Exact = true }).ClickAsync();
        await Expect(check.GetByRole(AriaRole.Listitem).Filter(new() { HasText = "claims.837" }).First).ToBeVisibleAsync();
        await Expect(check.GetByText("Breaking B is still starting. It reads your files as soon as it is ready…")).ToBeVisibleAsync();
        starting = false;
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Payment check", Level = 1 })).ToBeVisibleAsync(new() { Timeout = 15_000 });

        // Once it is in, the page starts empty again.
        await page.GetByRole(AriaRole.Link, new() { Name = "Bulk jobs", Exact = true }).ClickAsync();
        await Expect(check.GetByRole(AriaRole.Button, new() { Name = "Add claim files" })).ToBeEnabledAsync();
        await Expect(check.GetByText("claims.837")).ToHaveCountAsync(0);
    }

    private const string Starting = """{"type":"/problems/unavailable","reason":"starting","detail":"Breaking B is still starting. Try again in a few seconds."}""";

    private static async Task DropAsync(ILocator box, string name) => await box.EvaluateAsync(
        """
        (el, name) => {
          const data = new DataTransfer();
          data.items.add(new File(['claim,code\n2,E0100\n'], name));
          el.dispatchEvent(new DragEvent('drop', { dataTransfer: data, bubbles: true, cancelable: true }));
        }
        """,
        name);

    // BULK-01: a file dropped while Breaking B starts waits for it, says so, and is then read, once. A second one is refused
    // meanwhile. Whoever went to another page stays there, and the job is in the list; whoever came back before it was
    // ready finds it still waiting, or why it was refused.
    [Theory]
    [InlineData("stays")]
    [InlineData("leaves")]
    [InlineData("returns")]
    [InlineData("refused")]
    [Trait("Req", "BULK-01")]
    public async Task A_file_added_while_Breaking_B_starts_waits_for_it(string reader)
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        var (starting, refused, keys) = (true, false, new ConcurrentBag<string>());
        await page.RouteAsync(url => new Uri(url).AbsolutePath == "/api/v1/jobs", async route =>
        {
            if (route.Request.Method != "POST")
            {
                await route.ContinueAsync();
                return;
            }

            keys.Add(route.Request.Headers["idempotency-key"]);
            if (refused)
            {
                await route.FulfillAsync(new() { Status = 429, ContentType = "application/problem+json", Body = """{"detail":"Too many files at once (synthetic)."}""" });
                return;
            }

            if (starting)
            {
                await route.FulfillAsync(new() { Status = 503, ContentType = "application/problem+json", Headers = new Dictionary<string, string> { ["Retry-After"] = "1" }, Body = Starting });
                return;
            }

            await route.ContinueAsync();
        });
        await page.GotoAsync("/jobs");
        await page.GetByRole(AriaRole.Region, new() { Name = "Estimate what Medicare should pay" }).Locator("input[type=file]").SetInputFilesAsync(new FilePayload { Name = "claims.csv", MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes($"claim,code,modifiers,units,date,zip\n1,{TestWorld.Cane},NU,1,2026-05-01,{TestWorld.Zip}\n") });
        await Expect(page.GetByText("Breaking B is still starting. It reads your file as soon as it is ready…")).ToBeVisibleAsync();
        await page.LookAsync("upload-starting");
        if (reader != "stays")
        {
            await page.GetByRole(AriaRole.Link, new() { Name = "Worksheet", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim", Level = 1 })).ToBeVisibleAsync();
        }

        if (reader is "returns")
        {
            await page.GetByRole(AriaRole.Link, new() { Name = "Bulk jobs", Exact = true }).ClickAsync();
            await Expect(page.GetByText("Breaking B is still starting. It reads your file as soon as it is ready…")).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Choose claim file" })).ToBeDisabledAsync();
        }

        if (reader is "refused")
        {
            await page.RunAndWaitForResponseAsync(() => { refused = true; return Task.CompletedTask; }, r => r.Status == 429);
            await page.EvaluateAsync("() => new Promise(done => setTimeout(done, 300))");
            await page.GetByRole(AriaRole.Link, new() { Name = "Bulk jobs", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Too many files at once (synthetic).");
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Choose claim file" })).ToBeEnabledAsync();
            return;
        }

        if (reader is "leaves")
        {
            await page.RunAndWaitForResponseAsync(() => { starting = false; return Task.CompletedTask; }, r => r.Ok && r.Request.Method == "POST" && new Uri(r.Url).AbsolutePath == "/api/v1/jobs");
            await page.EvaluateAsync("() => new Promise(done => setTimeout(done, 500))");
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim", Level = 1 })).ToBeVisibleAsync();
            await page.GetByRole(AriaRole.Link, new() { Name = "Bulk jobs", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Your jobs" }).GetByRole(AriaRole.Row)).ToHaveCountAsync(2);
            return;
        }

        await DropAsync(page.GetByRole(AriaRole.Region, new() { Name = "Estimate what Medicare should pay" }), "second.csv");
        await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Your first file is still being added, so this one was not.");
        await page.LookAsync("upload-second");
        starting = false;
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Bulk job", Level = 1, Exact = true })).ToBeVisibleAsync(new() { Timeout = 15_000 });
        Assert.Single(keys.Distinct());
    }

    // A stimulator is tried for two months before it is bought, so its rental months are its own (chapter 20, 30.1.2).
    [Fact]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "WS-02")]
    public async Task Review_offers_the_rental_months_of_a_stimulator()
    {
        var snapshots = web.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForReview);
        try
        {
            var page = await OpenAsync($"user-{Guid.NewGuid():N}");
            await page.GotoAsync("/jobs");
            await AddAsync(page, $"claim,code,modifiers,units,date,charge,zip\n1,{TestWorld.Stimulator},RR KI,1,2026-05-01,90,{TestWorld.Zip}\n");
            var claim = page.GetByRole(AriaRole.Region, new() { NameRegex = new Regex("^Claim 1\\b") });
            await Expect(claim).ToContainTextAsync("Needs the rental month", new() { Timeout = 15_000 });
            await claim.GetByRole(AriaRole.Button, new() { Name = "Edit claim" }).ClickAsync();
            var month = claim.GetByLabel("Line 1 rental month");
            await Expect(month.Locator("option")).ToHaveTextAsync(["Choose", "Month 1", "Month 2", "After month 2"]);
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // DSN-09, A11Y-01: down a list of flagged claims, a saved one leaves and the keyboard goes on at the claim that took its
    // place; what was typed is asked about before another claim, or the page, takes its place.
    [Fact]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "A11Y-01")]
    public async Task Review_goes_on_at_the_next_claim_and_never_drops_what_was_typed_unasked()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        await AddAsync(page, "claim,code,units,date,charge,zip\n" + string.Concat(Enumerable.Range(1, 8).Select(n => $"{n},{TestWorld.Cane},1,2026-05-01,45,{TestWorld.Zip}\n")));
        ILocator Claim(int n) => page.GetByRole(AriaRole.Region, new() { NameRegex = new Regex($"^Claim {n}\\b") });
        ILocator Edit(int n) => Claim(n).GetByRole(AriaRole.Button, new() { Name = "Edit claim" });
        // Opening a claim puts the keyboard in its first field, a frame later: typing before that would land there.
        async Task EditAsync(int n)
        {
            await Edit(n).PressAsync("Enter");
            await Expect(Claim(n).GetByLabel("Line 1 code")).ToBeFocusedAsync();
        }

        await Expect(Claim(5)).ToContainTextAsync("Needs modifier NU.", new() { Timeout = 15_000 });
        await Expect(Claim(5)).ToContainTextAsync("NU");

        await EditAsync(5);

        // What the line needs is read whole beside its fields, also where those scroll sideways in their box.
        foreach (var width in new[] { 320, 375, 768, 1280 })
        {
            await page.SetViewportSizeAsync(width, 800);
            var box = page.GetByRole(AriaRole.Region, new() { Name = "Edit claim 5" });
            var outside = await box.EvaluateAsync<string>(
                """
                b => [0, b.scrollWidth].map(left => {
                  b.scrollLeft = left;
                  const [at, text] = [b.getBoundingClientRect(), b.querySelector('td app-status').getBoundingClientRect()];
                  return text.width > 0 && text.left >= at.left - 1 && text.right <= at.right + 1 ? '' : `${text.left} to ${text.right} in ${at.left} to ${at.right}`;
                }).filter(Boolean).join('; ')
                """);
            Assert.True(outside.Length == 0, $"At {width} px what the line needs is cut off: {outside}.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await box.EvaluateAsync("b => b.scrollLeft = 0");
                await Claim(5).ScreenshotAsync(new() { Path = Path.Combine(folder, $"review-edit-{width}.png") });
            }
        }

        await Claim(5).GetByLabel("Line 1 modifiers").FillAsync("NU");
        await Claim(5).GetByRole(AriaRole.Button, new() { Name = "Save edits" }).PressAsync("Enter");
        await Expect(Claim(5)).ToHaveCountAsync(0);
        await Expect(Edit(6)).ToBeFocusedAsync();
        await Expect(Edit(6)).ToBeInViewportAsync();

        // The last one gone, the one before it.
        await EditAsync(8);
        await Claim(8).GetByLabel("Line 1 modifiers").FillAsync("NU");
        await Claim(8).GetByRole(AriaRole.Button, new() { Name = "Save edits" }).PressAsync("Enter");
        await Expect(Edit(7)).ToBeFocusedAsync();

        // Typed and not saved: another claim, Price all and a link ask first; nothing typed, nothing asked.
        ILocator Question(string heading) => page.GetByRole(AriaRole.Dialog, new() { Name = heading });
        await EditAsync(1);
        await EditAsync(2);
        var modifiers = Claim(2).GetByLabel("Line 1 modifiers");
        await modifiers.FillAsync("NU");
        foreach (var (way, heading, text, stay) in new[]
        {
            (Edit(3), "Close claim 2 without saving?", "What you typed in claim 2 is not saved.", "Keep editing"),
            (page.GetByRole(AriaRole.Button, new() { Name = "Price all" }), "Price all without saving claim 2?", "so it is priced as it was", "Keep editing"),
            (page.GetByRole(AriaRole.Link, new() { Name = "All jobs" }), "Leave without saving?", "Not saved yet: Claim 2.", "Stay on this page"),
        })
        {
            await way.PressAsync("Enter");
            await Expect(Question(heading)).ToContainTextAsync(text);
            await Question(heading).GetByRole(AriaRole.Button, new() { Name = stay }).PressAsync("Enter");
            await Expect(Question(heading)).ToBeHiddenAsync();
            await Expect(modifiers).ToHaveValueAsync("NU");
        }

        await modifiers.FillAsync("");
        await EditAsync(3);
        await Claim(3).GetByLabel("Line 1 modifiers").FillAsync("NU");
        await Edit(4).PressAsync("Enter");
        await Question("Close claim 3 without saving?").GetByRole(AriaRole.Button, new() { Name = "Close without saving" }).PressAsync("Enter");
        await Expect(Claim(4).GetByLabel("Line 1 code")).ToBeFocusedAsync();
        Assert.Empty(await page.ViolationsAsync());

        // Priced: the review is gone, and the keyboard is at the job's own heading.
        await Claim(4).GetByLabel("Line 1 modifiers").FillAsync("NU");
        await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).PressAsync("Enter");
        await Question("Price all without saving claim 4?").GetByRole(AriaRole.Button, new() { Name = "Price without saving" }).PressAsync("Enter");
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Bulk job", Level = 1 })).ToBeFocusedAsync();
    }

    // DSN-09: past the first page of flagged claims, a save never shows a shorter list on the way, which would move the page.
    [Fact]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "DSN-09")]
    public async Task A_save_past_the_first_page_of_flagged_claims_keeps_every_claim_shown()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        await AddAsync(page, "claim,code,units,date,charge,zip\n" + string.Concat(Enumerable.Range(1, 130).Select(n => $"{n},{TestWorld.Cane},1,2026-05-01,45,{TestWorld.Zip}\n")));
        ILocator Claim(int n) => page.GetByRole(AriaRole.Region, new() { NameRegex = new Regex($"^Claim {n}\\b") });
        await page.GetByRole(AriaRole.Button, new() { Name = "Show more flagged claims" }).ClickAsync(new() { Timeout = 15_000 });
        await Claim(120).GetByRole(AriaRole.Button, new() { Name = "Edit claim" }).PressAsync("Enter");
        await Expect(Claim(120).GetByLabel("Line 1 code")).ToBeFocusedAsync();
        await Claim(120).GetByLabel("Line 1 modifiers").FillAsync("NU");
        await page.EvaluateAsync("() => { const count = () => document.querySelectorAll('section.claim').length; window.fewest = count(); new MutationObserver(() => window.fewest = Math.min(window.fewest, count())).observe(document.body, { childList: true, subtree: true }); }");
        await Claim(120).GetByRole(AriaRole.Button, new() { Name = "Save edits" }).PressAsync("Enter");
        await Expect(Claim(121).GetByRole(AriaRole.Button, new() { Name = "Edit claim" })).ToBeFocusedAsync();
        await Expect(Claim(120)).ToHaveCountAsync(0);
        Assert.Equal(129, await page.EvaluateAsync<int>("() => window.fewest"));
    }

    // A page of lines is ten: where its columns fit the window scrolls, never a box inside it; where they do not, or every
    // column shows, the box is short enough to keep its sideways bar and its column names in view. A bar goes to the lines
    // it chose, and the next page starts at its first line, for the eye and the keyboard, on the last page too.
    [Fact]
    [Trait("Req", "BULK-11")]
    [Trait("Req", "A11Y-01")]
    public async Task A_page_of_lines_scrolls_with_the_window_and_the_next_one_starts_at_its_first_line()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        // The test world's drug rates end on September 30.
        await page.GetByLabel("Use earlier rates when Medicare hasn’t published new ones yet").CheckAsync();
        await AddAsync(page, "claim,code,units,date,charge\n" + string.Concat(Enumerable.Range(1, 12).Select(n => $"{n},{TestWorld.Drug},300,2026-11-02,9000\n")));
        await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync(new() { Timeout = 15_000 });
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.RunJobsAsync();
        await page.ReloadAsync();
        await Expect(page.GetByText("$36,000.00", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(page.Locator("dl > div").Filter(new() { HasText = "Lines done" })).ToContainTextAsync("12");

        var lines = page.GetByRole(AriaRole.Region, new() { Name = "Lines, flagged claims first" });
        var amounts = lines.Locator("td[data-label='Allowed']");
        await Expect(amounts).ToHaveCountAsync(10);
        await Expect(amounts.First).ToHaveTextAsync("$3,000.00");
        // Which lines these are, on paper too, where the others are not.
        await PrintedAsync(page, "print-job-paged", ["1 to 10 of 12 lines"], [lines], []);
        var names = lines.GetByRole(AriaRole.Columnheader);
        foreach (var width in new[] { 768, 1024, 1280, 1920 })
        {
            await page.SetViewportSizeAsync(width, 800);
            var inside = await lines.EvaluateAsync<int>("r => r.scrollHeight - r.clientHeight");
            Assert.True(width >= 1280 ? inside <= 1 : (await lines.BoundingBoxAsync())!.Height <= 0.7 * 800 + 2, $"The lines table is as tall as it should not be at {width} px.");
            await amounts.Last.ScrollIntoViewIfNeededAsync();
            await Expect(names.First).ToBeInViewportAsync();
            Assert.True(await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - innerWidth") <= 0, $"The page scrolls sideways at {width} px.");
        }

        await page.SetViewportSizeAsync(1280, 800);
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await lines.ScreenshotAsync(new() { Path = Path.Combine(folder, "job-lines-1280.png") });
        }

        // A date in a status stays whole.
        var status = lines.Locator("td[data-label='Status']").First;
        await Expect(status).ToHaveTextAsync("Priced with earlier rates, as of 2026-09-30");
        Assert.Equal(1, await status.Locator(".date").EvaluateAsync<int>("e => e.getClientRects().length"));

        await page.GetByLabel("Show every column").CheckAsync();
        await page.WaitForFunctionAsync("r => r.clientHeight <= 0.7 * innerHeight + 2 && r.scrollHeight > r.clientHeight", await lines.ElementHandleAsync());
        await page.GetByLabel("Show every column").UncheckAsync();

        // A bar's lines come into view with the keyboard.
        var heading = page.GetByRole(AriaRole.Heading, new() { Name = "Lines", Exact = true });
        await page.EvaluateAsync("() => window.scrollTo(0, 0)");
        await page.GetByRole(AriaRole.Button, new() { Name = "Priced with earlier rates", Exact = false }).PressAsync("Enter");
        await Expect(heading).ToBeFocusedAsync();
        await Expect(heading).ToBeInViewportAsync();
        await Expect(amounts.First).ToBeInViewportAsync();

        // In view already, choosing a bar moves nothing: its lines, the same ten, are read, and the focus stays on it.
        await page.SetViewportSizeAsync(1280, 2400);
        var still = await page.EvaluateAsync<double>("() => window.scrollY");
        var bar = page.GetByRole(AriaRole.Button, new() { Name = "Priced with earlier rates", Exact = false });
        await page.RunAndWaitForResponseAsync(() => bar.PressAsync("Enter"), "**/results?*");
        await page.EvaluateAsync("() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(() => requestAnimationFrame(done))))");
        await Expect(bar).ToBeFocusedAsync();
        Assert.Equal(still, await page.EvaluateAsync<double>("() => window.scrollY"));

        // On a tablet the table scrolls in its box: another page starts at its first line there too.
        await page.SetViewportSizeAsync(768, 800);
        await lines.EvaluateAsync("r => r.scrollTo(0, r.scrollHeight)");
        Assert.True(await lines.EvaluateAsync<double>("r => r.scrollTop") > 100);
        await page.GetByRole(AriaRole.Button, new() { Name = "Next page" }).PressAsync("Enter");
        await Expect(amounts).ToHaveCountAsync(2);
        await Expect(page.GetByText("11 to 12 of 12 lines", new() { Exact = true })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Previous page" }).PressAsync("Enter");
        await Expect(amounts).ToHaveCountAsync(10);
        await lines.EvaluateAsync("r => r.scrollTo(0, r.scrollHeight)");
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Status" }).SelectOptionAsync("provisional");
        await page.WaitForFunctionAsync("r => r.scrollTop === 0", await lines.ElementHandleAsync());
        await Expect(amounts.First).ToBeInViewportAsync();
        await page.SetViewportSizeAsync(1280, 800);

        await page.GetByRole(AriaRole.Button, new() { Name = "Next page" }).PressAsync("Enter");
        await Expect(amounts).ToHaveCountAsync(2);
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Next page" })).ToBeDisabledAsync();
        await Expect(heading).ToBeFocusedAsync();
        await Expect(amounts.First).ToBeInViewportAsync();
        // The last page's place stays on the sheet of its last line (DSN-05).
        await PrintedAsync(page, "print-job-last", ["11 to 12 of 12 lines"], [lines], []);
        await page.EmulateMediaAsync(new() { Media = Media.Print });
        Assert.Equal("avoid", await page.GetByText("11 to 12 of 12 lines", new() { Exact = true }).Locator("..").EvaluateAsync<string>("e => getComputedStyle(e).breakBefore"));
    }

    // BULK-11, RESP-01: the lines table leads with each line's code, status and amounts, the same values and column names
    // as the CSV download, in view at 1280 px without scrolling sideways; codes never break; Show every column adds the
    // rest; on a phone each line is a card with every value under its column name. A line without an estimate (the
    // cane rented, which this world publishes no amount for) has no amount there, as in the CSV, and its status says so.
    [Fact]
    [Trait("Req", "BULK-11")]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "RES-04")]
    [Trait("Req", "RESP-01")]
    public async Task The_lines_table_leads_with_the_amounts_and_shows_cards_on_a_phone()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        await AddAsync(page, $"claim,code,modifier,units,date,charge,zip\n1,{TestWorld.Cane},NU,1,2026-05-01,45,{TestWorld.Zip}\n1,{TestWorld.Cane},RR,1,2026-05-01,45,{TestWorld.Zip}\n2,E9999,,1,2026-05-01,45,{TestWorld.Zip}\n");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Price all" })).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync();
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.RunJobsAsync();
        await page.ReloadAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Summary" })).ToBeVisibleAsync();

        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Lines (CSV)" }).ClickAsync());
        var csv = (await File.ReadAllLinesAsync((await download.PathAsync())!, TestContext.Current.CancellationToken)).Select(CsvCells).ToArray();
        string[] CsvRow(string modifier) => csv.Single(r => r[Array.IndexOf(csv[0], "Modifiers")] == modifier);
        string Csv(string column) => CsvRow("NU")[Array.IndexOf(csv[0], column)];

        // The code not in the code set has no estimate: it is counted once above the totals, never in a total's lines (ENG-09).
        await Expect(page.GetByText("2 lines have no estimate, so the totals leave them out.")).ToBeVisibleAsync();
        var totals = page.GetByRole(AriaRole.Region, new() { Name = "Allowed totals" });
        await Expect(totals.Locator("td[data-label='Lines included']")).ToHaveTextAsync("1 of 1 line");

        var lines = page.GetByRole(AriaRole.Region, new() { Name = "Lines, flagged claims first" });
        ILocator Line(string modifier) => lines.GetByRole(AriaRole.Row).Filter(new() { Has = page.Locator("td[data-label='Modifiers']", new() { HasTextRegex = new Regex($"^\\s*{modifier}\\s*$") }) });
        var sold = Line("NU");
        var rented = Line("RR");
        // A rental with no rate has no amount at all, so it is not called priced beside the purchase that is (RES-04).
        await Expect(rented.Locator("td[data-label='Status']")).ToHaveTextAsync("Estimate unavailable, flagged");
        await Expect(rented.Locator("td[data-label='Allowed']")).ToHaveTextAsync(string.Empty);
        Assert.Equal(string.Empty, CsvRow("RR")[Array.IndexOf(csv[0], "Allowed")]);
        var headers = await lines.GetByRole(AriaRole.Columnheader).AllInnerTextsAsync();
        string[] shown = ["Claim", "Line", "Code", "Modifiers", "Date of service", "Status", "Allowed", "Medicare payment, deductible met", "Patient responsibility, deductible met", "Reason", "Worksheet"];
        Assert.Equal(shown, headers.Select(h => h.Trim()));
        foreach (var column in new[] { "Allowed", "Medicare payment, deductible met", "Patient responsibility, deductible met" })
        {
            Assert.NotEqual(string.Empty, Csv(column));
            await Expect(sold.Locator($"td[data-label='{column}']")).ToHaveTextAsync("$" + Csv(column));
        }

        // At 1280 px the amounts are in view without scrolling sideways, and a code stays on one line.
        var region = await lines.BoundingBoxAsync();
        var patient = await lines.GetByRole(AriaRole.Columnheader, new() { Name = "Patient responsibility, deductible met" }).BoundingBoxAsync();
        Assert.True(patient!.X + patient.Width <= region!.X + region.Width, $"The patient column ends at {patient.X + patient.Width}, past the table's edge at {region.X + region.Width}.");
        Assert.Equal(1, await sold.Locator("td[data-label='Code'] .mono").EvaluateAsync<int>("e => { const r = document.createRange(); r.selectNodeContents(e); return r.getClientRects().length; }"));

        // Under the line, what the code is; the reason a line has no estimate is not said again as what needs attention.
        await Expect(sold.Locator("xpath=following-sibling::tr[1]")).ToHaveTextAsync(Csv("Description"));
        var unpriced = csv.Single(r => r[Array.IndexOf(csv[0], "Code")] == "E9999");
        Assert.NotEqual(string.Empty, unpriced[Array.IndexOf(csv[0], "Reason")]);
        Assert.DoesNotContain(unpriced[Array.IndexOf(csv[0], "Reason")], unpriced[Array.IndexOf(csv[0], "Attention")], StringComparison.Ordinal);

        // Show every column adds the rest, each named as in the CSV download.
        await page.GetByLabel("Show every column").CheckAsync();
        await Expect(lines.GetByRole(AriaRole.Columnheader, new() { Name = "Claim control number" })).ToBeVisibleAsync();
        await Expect(sold.Locator("td[data-label='Medicare payment, deductible not met']")).ToHaveTextAsync("$" + Csv("Medicare payment, deductible not met"));
        foreach (var column in new[] { "Description", "Coverage indicator", "Attention" })
        {
            Assert.NotEqual(string.Empty, Csv(column));
            await Expect(sold.Locator($"td[data-label='{column}']")).ToHaveTextAsync(Csv(column));
        }

        foreach (var header in await lines.GetByRole(AriaRole.Columnheader).AllInnerTextsAsync())
        {
            Assert.True(header.Trim() == "Worksheet" || csv[0].Contains(header.Trim()), $"{header} is not a column of the CSV download.");
        }

        await page.GetByLabel("Show every column").UncheckAsync();

        // A description of the length CMS's are takes no width from the columns, and covers none of them (RESP-01).
        const string Long = "Synthetic description, adjustable or fixed, with tip and handle, as long as the longer ones Medicare publishes";
        await page.RouteAsync("**/results?*", async route =>
        {
            var answer = await route.FetchAsync();
            var body = System.Text.Json.Nodes.JsonNode.Parse(await answer.TextAsync())!;
            foreach (var line in body["lines"]!.AsArray())
            {
                line!["description"] = Long;
            }

            await route.FulfillAsync(new() { Response = answer, Body = body.ToJsonString() });
        });
        foreach (var width in new[] { 1280, 768 })
        {
            await page.SetViewportSizeAsync(width, 800);
            await page.ReloadAsync();
            await page.GetByLabel("Show every column").CheckAsync();
            var whole = await sold.Locator("td[data-label='Description']").BoundingBoxAsync();
            Assert.True(whole!.Width >= 300, $"The description has {whole.Width} px at {width} px with every column.");
            Assert.Equal(1, await sold.Locator("td[data-label='ZIP code']").EvaluateAsync<int>("e => { const r = document.createRange(); r.selectNodeContents(e); return r.getClientRects().length; }"));
            await page.GetByLabel("Show every column").UncheckAsync();
            var described = sold.Locator("xpath=following-sibling::tr[1]");
            await Expect(described).ToHaveTextAsync(Long);
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await lines.ScreenshotAsync(new() { Path = Path.Combine(folder, $"lines-{width}.png") });
            }

            var words = await described.Locator("p").BoundingBoxAsync();
            var seen = await lines.BoundingBoxAsync();
            Assert.True(words!.X + words.Width <= seen!.X + seen.Width, $"The description runs out of view at {width} px.");
            Assert.True(width < 1280 || await lines.EvaluateAsync<bool>("e => e.scrollWidth <= e.clientWidth"), "The lines table scrolls sideways at 1280 px.");
            var above = await sold.Locator("td[data-label='Status']").BoundingBoxAsync();
            var text = await described.GetByRole(AriaRole.Cell).BoundingBoxAsync();
            Assert.True(text!.Y >= above!.Y + above.Height - 1, $"The description covers the line's status at {width} px.");
            var first = await sold.Locator("td[data-label='Allowed']").BoundingBoxAsync();
            Assert.True(first!.X + first.Width <= seen.X + seen.Width, $"The allowed amount is out of view at {width} px.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
        }

        foreach (var width in new[] { 320, 375 })
        {
            await page.SetViewportSizeAsync(width, 800);
            Assert.False(await page.OverflowsAsync(), $"The job page scrolls sideways at {width} px.");
            Assert.True(await lines.EvaluateAsync<bool>("e => e.scrollWidth <= e.clientWidth"), $"The lines table scrolls sideways at {width} px.");
            var allowed = sold.Locator("td[data-label='Allowed']");
            Assert.Equal("block", await allowed.EvaluateAsync<string>("e => getComputedStyle(e).display"));
            Assert.Contains("Allowed", await allowed.EvaluateAsync<string>("e => getComputedStyle(e, '::before').content"), StringComparison.Ordinal);
            await Expect(lines.GetByRole(AriaRole.Cell, new() { Name = "$" + Csv("Allowed") })).ToHaveCountAsync(1);
            await Expect(sold.Locator("td[data-label='Code']").GetByText(Long)).ToBeVisibleAsync();
            await Expect(lines.GetByText(Long).Filter(new() { Visible = true })).ToHaveCountAsync(await lines.Locator("td[data-label='Code']").CountAsync());
        }

        Assert.Empty(await page.ViolationsAsync());
    }

    // EDI-02: an 837I claim whose CCN was found from the billing provider's NPI is listed in review with it, though no line
    // is flagged, so the reviewer can confirm it.
    [Fact]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "PS-06")]
    public async Task An_837I_claims_suggested_ccn_is_shown_for_review()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        await AddAsync(page, Synthetic837.File(Synthetic837.OneVisitClaim(), version: Synthetic837.Institutional), "claims.837");

        await Expect(page.GetByText("Ready for review")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Claim 1" })).ToContainTextAsync($"Hospital CCN {TestWorld.GeneralCcn}");
        Assert.Empty(await page.ViolationsAsync());
    }

    // EDI-02: an 837I claim whose billing NPI matches no CCN shows a Hospital CCN column in review; the CCN entered prices it.
    [Fact]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "PS-06")]
    public async Task An_837I_claims_hospital_ccn_is_entered_in_review()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        var body = Synthetic837.OneVisitClaim().Select(s => s.Replace(Synthetic837.FakeNpi, TestWorld.FailingNpi("987654321"), StringComparison.Ordinal));
        await AddAsync(page, Synthetic837.File(body, version: Synthetic837.Institutional), "claims.837");

        await Expect(page.GetByText("Ready for review")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(page.GetByText("837I outpatient file", new() { Exact = false }).First).ToBeVisibleAsync();
        var claim = page.GetByRole(AriaRole.Region, new() { Name = "Claim 1" });
        await claim.GetByRole(AriaRole.Button, new() { Name = "Edit claim" }).ClickAsync();
        await Expect(claim.GetByLabel("Line 1 code")).ToBeFocusedAsync();
        await claim.GetByLabel("Line 1 hospital CCN").FillAsync(TestWorld.GeneralCcn.ToLowerInvariant());
        await claim.GetByRole(AriaRole.Button, new() { Name = "Save edits" }).ClickAsync();
        await Expect(page.GetByText("Claim 1 saved.")).ToBeVisibleAsync();
        await Expect(claim).ToContainTextAsync($"Hospital CCN {TestWorld.GeneralCcn}");
        await Expect(claim.Locator("app-status")).ToHaveCountAsync(0);

        await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync();
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.RunJobsAsync();
        await page.ReloadAsync();
        var row = page.GetByRole(AriaRole.Region, new() { Name = "Lines, flagged claims first" }).GetByRole(AriaRole.Row).Filter(new() { HasText = TestWorld.Visit });
        await Expect(row).ToContainTextAsync("100.00");
    }

    // EDI-02, PS-01: a critical access hospital's claim asks for no CCN; its clinician's line is priced, 1.5 x 30.00 = 45.00
    // (synthetic), and its own says that it is paid at cost, with nothing to review.
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "PS-01")]
    [Trait("Req", "RESP-01")]
    public async Task A_critical_access_hospitals_claim_asks_for_no_ccn_and_says_what_is_paid_at_cost(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForQualifyingStatus);
        try
        {
            var page = await web.OpenAsync(width, identity: $"user-{Guid.NewGuid():N}");
            await page.GotoAsync("/jobs");
            await AddAsync(page, Synthetic837.File(
                [
                    .. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1", "85"),
                    .. Synthetic837.OutpatientLine(1, TestWorld.PhysicianService, revenue: "0983"), .. Synthetic837.OutpatientLine(2, TestWorld.Visit),
                ],
                version: Synthetic837.Institutional), "claims.837");

            await Expect(page.GetByText("Ready for review")).ToBeVisibleAsync(new() { Timeout = 15_000 });
            var claim = page.GetByRole(AriaRole.Region, new() { Name = "Claim 1" });
            await Expect(claim).ToContainTextAsync("The hospital’s own service, paid at cost, so not priced");
            await Expect(page.Locator("main")).Not.ToContainTextAsync("CCN");
            await page.LookAsync($"critical-access-review-{width}");
            await claim.GetByRole(AriaRole.Button, new() { Name = "Edit claim" }).ClickAsync();
            await Expect(claim.GetByLabel("Line 1 code")).ToBeFocusedAsync();
            await Expect(claim.GetByLabel("Line 1 hospital CCN")).ToHaveCountAsync(0);
            await page.LookAsync($"critical-access-edit-{width}");
            await claim.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();

            await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync();
            await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
            await web.RunJobsAsync();
            await page.ReloadAsync();
            var rows = page.GetByRole(AriaRole.Region, new() { Name = "Lines, flagged claims first" }).GetByRole(AriaRole.Row);
            await Expect(rows.Filter(new() { HasText = TestWorld.PhysicianService })).ToContainTextAsync("45.00");
            await Expect(rows.Filter(new() { HasText = TestWorld.Visit })).ToContainTextAsync("reasonable cost");
            await Expect(rows.Filter(new() { HasText = TestWorld.Visit }).Locator("td[data-label='Status']")).ToHaveTextAsync("Paid at cost");

            // Counted on its own, not as an estimate that could not be made, and its bar filters the table.
            var bar = page.GetByRole(AriaRole.Button, new() { Name = "Paid at cost" });
            await Expect(bar).ToContainTextAsync("1 line");
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Estimate unavailable" })).ToHaveCountAsync(0);
            await bar.ClickAsync();
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Lines, flagged claims first" })).Not.ToContainTextAsync(TestWorld.PhysicianService);
            var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Lines (CSV)" }).ClickAsync());
            Assert.Contains(",criticalAccessHospital,", await File.ReadAllTextAsync(await download.PathAsync(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            await page.LookAsync($"critical-access-job-{width}");
            Assert.Empty(await page.ViolationsAsync());
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // ENG-09, BULK-11: priced without its CCN, the hospital's estimate is withheld, so its total has no amount, never $0.00.
    [Fact]
    [Trait("Req", "BULK-01")]
    public async Task The_example_file_is_read_whole_as_one_claim()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        await page.GetByText("See an example CSV file").ClickAsync();
        // On a desktop the whole example is in view, the charge included.
        var table = page.GetByRole(AriaRole.Region, new() { Name = "Example rows" });
        Assert.True(await table.EvaluateAsync<bool>("t => t.scrollWidth <= t.clientWidth"), "The example's columns are cut off.");
        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Download this example" }).ClickAsync());
        await using var stream = await download.CreateReadStreamAsync();
        using var reader = new StreamReader(stream);
        await AddAsync(page, await reader.ReadToEndAsync(TestContext.Current.CancellationToken), download.SuggestedFilename);

        await Expect(page.GetByText("Ready for review")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        static string Count(string text) => $"dt:text-is('{text}') + dd";
        await Expect(page.Locator(Count("Lines read"))).ToHaveTextAsync("2");
        await Expect(page.Locator(Count("Claims skipped"))).ToHaveTextAsync("0");
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Claim 2" })).ToHaveCountAsync(0);
    }

    [Fact]
    [Trait("Req", "BULK-11")]
    [Trait("Req", "ENG-09")]
    public async Task A_total_no_line_has_an_amount_for_shows_none()
    {
        // In this world the practitioner's estimate is shown beside the hospital's, so the line keeps its payment system.
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForZipAreas);
        try
        {
            var page = await OpenAsync($"user-{Guid.NewGuid():N}");
            await page.GotoAsync("/jobs");
            var body = Synthetic837.OneVisitClaim().Select(s => s.Replace(Synthetic837.FakeNpi, TestWorld.FailingNpi("987654321"), StringComparison.Ordinal));
            await AddAsync(page, Synthetic837.File(body, version: Synthetic837.Institutional), "claims.837");
            await Expect(page.GetByText("Ready for review")).ToBeVisibleAsync(new() { Timeout = 15_000 });

            await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync();
            await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
            await web.RunJobsAsync();
            await page.ReloadAsync();
            var total = page.GetByRole(AriaRole.Region, new() { Name = "Allowed totals" }).GetByRole(AriaRole.Row).Filter(new() { HasText = "0 of 1 line" });
            await Expect(total.GetByRole(AriaRole.Cell).Nth(1)).ToHaveTextAsync("No amount");
            await Expect(total.GetByRole(AriaRole.Cell).Last).ToHaveTextAsync("Partial: 1 line has no amount");
            await Expect(total).Not.ToContainTextAsync("$");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // RCN-01: the page says what each choice needs, sorts files by what is in them, names the file at fault, keeps what was
    // added after a refusal, and makes one job of several claim files, so one 835 is compared with them all.
    [Fact]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "RESP-04")]
    public async Task A_payment_is_checked_against_several_claim_files_and_a_wrong_file_is_named()
    {
        static FilePayload Text(string name, string text) => new() { Name = name, MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(text) };
        static string Claims(string number, string code = TestWorld.Drug, string date = "20260801") =>
            Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.Claim(number), .. Synthetic837.Line(1, code, date: date)]);
        static string Paid(params string[] numbers) => Synthetic835.File(
            numbers.Length * 23.52m,
            [.. numbers.SelectMany(n => Synthetic835.Claim(n, 45m, 23.52m, 6m).Concat(Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, [new("CO", "45", 15m), new("PR", "2", 6m), new("CO", "253", 0.48m)])))]);

        var owner = $"user-{Guid.NewGuid():N}";
        var page = await OpenAsync(owner);

        // The browser sends a closing page's request without the headers these tests add, so the page adds the account to it.
        await page.AddInitScriptAsync(
            $$"""
            const send = window.fetch;
            const account = { '{{Identity.DevelopmentSignIn.IdentityHeader}}': '{{owner}}', '{{Identity.DevelopmentSignIn.RolesHeader}}': 'User' };
            window.fetch = (url, init) => send(url, init?.keepalive ? { ...init, headers: { ...init.headers, ...account } } : init);
            """);
        await page.GotoAsync("/jobs");
        var check = page.GetByRole(AriaRole.Region, new() { Name = "Check what Medicare paid" });
        var estimate = page.GetByRole(AriaRole.Region, new() { Name = "Estimate what Medicare should pay" });
        var alert = check.GetByRole(AriaRole.Alert);
        var compare = check.GetByRole(AriaRole.Button, new() { Name = "Compare payments" });
        var sent = check.GetByRole(AriaRole.List, new() { Name = "The claims you sent (837)" });
        var paid = check.GetByRole(AriaRole.List, new() { Name = "What Medicare paid (835)" });

        // Each file chooser offers its own kind: claims to estimate, claims sent, payments.
        await Expect(estimate.Locator("input[type=file]")).ToHaveAttributeAsync("accept", ".csv,.837,.837p,.837i,.clm,.txt,.dat,.edi,.x12");
        await Expect(check.Locator("input[type=file]").First).ToHaveAttributeAsync("accept", ".837,.837p,.837i,.clm,.txt,.dat,.edi,.x12");
        await Expect(check.Locator("input[type=file]").Last).ToHaveAttributeAsync("accept", ".835,.era,.txt,.dat,.edi,.x12");

        // A phone's has no choice of all files, so it offers every one.
        var phone = await web.OpenAsync(375, identity: $"user-{Guid.NewGuid():N}", touch: true);
        await phone.GotoAsync("/jobs");
        await Expect(phone.Locator("input[type=file]")).ToHaveCountAsync(3);
        await Expect(phone.Locator("input[type=file][accept]")).ToHaveCountAsync(0);

        // What is missing is said on the button, and by keyboard the message is next.
        await compare.PressAsync("Enter");
        await Expect(alert).ToHaveTextAsync("Add the claims you sent and the payment file that answers them.");
        await Expect(alert).ToBeFocusedAsync();

        // A payment added under the estimate goes where it belongs, with the claims it came with.
        await estimate.Locator("input[type=file]").SetInputFilesAsync([Text("payment.835", Paid("TESTCLAIM1", "TESTCLAIM2")), Text("monday.837", Claims("TESTCLAIM1"))]);
        await Expect(paid).ToContainTextAsync("payment.835");
        await Expect(sent).ToContainTextAsync("monday.837");
        await Expect(check.GetByRole(AriaRole.Heading, new() { Name = "Check what Medicare paid" })).ToBeFocusedAsync();

        // Files go by what is in them, not by the button: one that is neither, and one added twice, are named.
        await check.Locator("input[type=file]").Last.SetInputFilesAsync(
            [Text("tuesday.837", Claims("TESTCLAIM2").Replace("SE*", "SE*9", StringComparison.Ordinal)), Text("again.837", Claims("TESTCLAIM1")), Text("list.txt", "claim,code\n1,2\n")]);
        await Expect(sent.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(2);
        await Expect(alert).ToContainTextAsync("again.837 is the same file as one already here");
        await Expect(alert).ToContainTextAsync("list.txt is not an 837 claim file or an 835 payment file");
        foreach (var width in Pages.Widths)
        {
            await page.SetViewportSizeAsync(width, 800);
            Assert.False(await page.OverflowsAsync(), $"Bulk jobs scrolls sideways at {width} px: {await page.EvaluateAsync<string>(Widest)}");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"pay-{width}.png"), FullPage = true });
            }
        }

        await page.SetViewportSizeAsync(1280, 800);

        // The file that cannot be read is named, nothing else is lost, and the refused job is not left in the list.
        await compare.ClickAsync();
        await Expect(alert).ToContainTextAsync("tuesday.837: A transaction trailer (SE)");
        await sent.GetByRole(AriaRole.Button, new() { Name = "Remove tuesday.837" }).PressAsync("Enter");
        await Expect(check.GetByRole(AriaRole.Button, new() { Name = "Add another claim file" })).ToBeFocusedAsync();
        await check.Locator("input[type=file]").First.SetInputFilesAsync(Text("tuesday.837", Claims("TESTCLAIM2")));

        // A payment file refused after the claims were read is named too; the claims are not added twice.
        await paid.GetByRole(AriaRole.Button, new() { Name = "Remove payment.835" }).ClickAsync();
        await check.Locator("input[type=file]").Last.SetInputFilesAsync(Text("broken.835", Paid("TESTCLAIM1").Replace("SE*", "SE*9", StringComparison.Ordinal)));
        await Expect(paid).ToContainTextAsync("broken.835");
        await compare.ClickAsync();
        await Expect(alert).ToContainTextAsync("broken.835: A transaction trailer (SE)");

        // Left without a comparison, the job made from the claims goes with the page.
        var gone = page.WaitForResponseAsync(r => r.Request.Method == "DELETE" && r.Url.Contains("/api/v1/jobs/", StringComparison.Ordinal));
        await page.GetByRole(AriaRole.Link, new() { Name = "Worksheet" }).First.ClickAsync();
        Assert.True((await gone).Ok);
        await page.GetByRole(AriaRole.Link, new() { Name = "Bulk jobs" }).First.ClickAsync();
        await Expect(compare).ToBeVisibleAsync();
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Your jobs" })).ToHaveCountAsync(0);

        // So it does when the page is reloaded, or its tab closed.
        await check.Locator("input[type=file]").First.SetInputFilesAsync([Text("monday.837", Claims("TESTCLAIM1")), Text("broken.835", Paid("TESTCLAIM1").Replace("SE*", "SE*9", StringComparison.Ordinal))]);
        await Expect(paid).ToContainTextAsync("broken.835");
        await compare.ClickAsync();
        await Expect(alert).ToContainTextAsync("broken.835: A transaction trailer (SE)");
        await page.ReloadAsync();
        await Expect(compare).ToBeVisibleAsync();

        // The deletion may end after the new page asked for the list; the one after it has it.
        await page.WaitForTimeoutAsync(500);
        await page.ReloadAsync();
        await Expect(compare).ToBeVisibleAsync();
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Your jobs" })).ToHaveCountAsync(0);

        // A file can hold several interchanges: the file at fault is still the one named.
        await check.Locator("input[type=file]").First.SetInputFilesAsync(
            [Text("two.837", Claims("TESTCLAIM1") + Claims("TESTCLAIM2")), Text("bad.837", Claims("TESTCLAIM3").Replace("SE*", "SE*9", StringComparison.Ordinal)), Text("good.837", Claims("TESTCLAIM4")), Text("payment.835", Paid("TESTCLAIM1"))]);
        await Expect(paid).ToContainTextAsync("payment.835");
        await compare.ClickAsync();
        await Expect(alert).ToContainTextAsync("bad.837: A transaction trailer (SE)");
        foreach (var name in new[] { "two.837", "bad.837", "good.837", "payment.835" })
        {
            await check.GetByRole(AriaRole.Button, new() { Name = $"Remove {name}" }).ClickAsync();
        }

        // Two files of one name are told apart: on the list, on their buttons and in what is said of them.
        await check.Locator("input[type=file]").First.SetInputFilesAsync([Text("monday.837", Claims("TESTCLAIM1")), Text("monday.837", Claims("TESTCLAIM2"))]);
        await Expect(sent.GetByRole(AriaRole.Button)).ToHaveTextAsync(["Remove monday.837", "Remove monday.837 (2)"]);
        await check.Locator("input[type=file]").Last.SetInputFilesAsync(Text("broken.835", Paid("TESTCLAIM1").Replace("SE*", "SE*9", StringComparison.Ordinal)));
        await compare.ClickAsync();
        await Expect(alert).ToContainTextAsync("broken.835: A transaction trailer (SE)");
        await paid.GetByRole(AriaRole.Button, new() { Name = "Remove broken.835" }).ClickAsync();
        await check.Locator("input[type=file]").Last.SetInputFilesAsync(Text("payment.835", Paid("TESTCLAIM1", "TESTCLAIM2")));
        await Expect(paid).ToContainTextAsync("payment.835");
        await compare.ClickAsync();

        // One job, priced without another step, its comparison first.
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Payment check", Level = 1 })).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.RunJobsAsync();
        await page.ReloadAsync();
        var report = page.GetByRole(AriaRole.Region, new() { Name = "Payment reconciliation" });
        await Expect(report.GetByRole(AriaRole.Button, new() { Name = "Matches estimate", Exact = false })).ToContainTextAsync("2 of the 2 lines compared match.");
        await Expect(page.Locator("#job-summary")).ToBeVisibleAsync();
        Assert.True(await page.EvaluateAsync<bool>("() => document.getElementById('job-reconciliation').getBoundingClientRect().top < document.getElementById('job-summary').getBoundingClientRect().top"));
        await page.GetByRole(AriaRole.Link, new() { Name = "All jobs" }).ClickAsync();
        var list = page.GetByRole(AriaRole.Region, new() { Name = "Your jobs" }).GetByRole(AriaRole.Row);
        await Expect(list).ToHaveCountAsync(2);
        await Expect(list.Last).ToContainTextAsync("Payment check, 837P file");

        // A claim with something missing waits for the person, and says what happens next.
        await check.Locator("input[type=file]").First.SetInputFilesAsync([Text("cane.837", Claims("TESTCLAIM3", code: TestWorld.Cane, date: "20260501")), Text("payment.835", Paid("TESTCLAIM3"))]);
        await Expect(paid).ToContainTextAsync("payment.835");
        await compare.ClickAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Review", Exact = true })).ToContainTextAsync("Medicare's payment is attached. It is compared with the estimates as soon as the claims are priced.", new() { Timeout = 15_000 });
        await page.GetByRole(AriaRole.Button, new() { Name = "Price all and compare" }).ClickAsync();
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
    }

    // RCN-01, RCN-05, DSN-08: an 837 file added with the 835 that answers it becomes a job with the 835 attached; once
    // the job is priced each line is compared, a status bar filters the rows, and the reconciliation can be deleted and
    // attached again from the job's page. Charge 45 - 15 - 6 - 0.48 = 23.52 paid on 30 allowed matches the drug's
    // estimate, (30 - 6) x 0.98; the second claim reports 25 allowed against the same estimate.
    [Fact]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "DSN-08")]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "RCN-05")]
    public async Task An_835_added_with_its_837_is_priced_and_compared_filtered_deleted_and_attached_again()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        var claims = Synthetic837.File(
            [.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug), Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug)]);
        var remittance = Synthetic835.File(
            40m,
            [
                .. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, [new("CO", "45", 15m), new("PR", "2", 6m), new("CO", "253", 0.48m)]),
                .. Synthetic835.Claim("TESTCLAIM2", 45m, 19.60m, 5m), .. Synthetic835.Line(TestWorld.Drug, 45m, 19.60m, 25m, [new("CO", "45", 20m), new("PR", "2", 5m), new("CO", "253", 0.40m)]),
            ],
            [Synthetic835.ProviderAdjustment("WO", 3.12m)]);
        await CheckPaymentAsync(
            page,
            new FilePayload { Name = "remittance.835", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(remittance) },
            new FilePayload { Name = "claims.837", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(claims) });
        var reconciliation = page.GetByRole(AriaRole.Region, new() { Name = "Payment reconciliation" });
        await Expect(reconciliation).ToContainTextAsync("Waiting to compare");
        var files = reconciliation.GetByRole(AriaRole.Region, new() { Name = "Attached 835 files" });
        await Expect(files).ToContainTextAsync("$40.00");

        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.RunJobsAsync();
        await page.ReloadAsync();
        var rows = reconciliation.GetByRole(AriaRole.Region, new() { Name = "Reconciliation rows" });
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM1" })).ToContainTextAsync("Matches estimate");
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM2" })).ToContainTextAsync("Potential underpayment");
        await FitsEveryWidthAsync(page, "Payment check");

        // No drug's amount depends on whether the clinicians qualify, so that is not asked (ADJ-10).
        await Expect(reconciliation.GetByRole(AriaRole.Combobox, new() { Name = "Are the clinicians qualifying", Exact = false })).ToHaveCountAsync(0);

        // What the report comes to: half matches, and ($30.00 - $25.00) x 0.8 x 0.98 = $3.92 less was paid, since the 835 says no deductible was left; nothing more or denied.
        var matches = reconciliation.GetByRole(AriaRole.Button, new() { Name = "Matches estimate", Exact = false });
        await Expect(matches).ToContainTextAsync("50%");
        await Expect(matches).ToContainTextAsync("1 of the 2 lines compared matches.");
        var under = reconciliation.GetByRole(AriaRole.Button, new() { Name = "Potential underpayment", Exact = false });
        await Expect(under).ToContainTextAsync("$3.92");
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM2" })).ToContainTextAsync("Medicare allowed $25.00 for this service, $5.00 less than the estimated $30.00.");
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM1" })).Not.ToContainTextAsync("Medicare allowed");
        await Expect(reconciliation).ToContainTextAsync("No line was paid more than estimated.");
        await Expect(reconciliation.GetByRole(AriaRole.Button, new() { Name = "Denied", Exact = false })).ToHaveCountAsync(0);
        // What Medicare took back apart from any claim is folded on the screen and said on paper.
        var apart = reconciliation.GetByRole(AriaRole.Region, new() { Name = "Provider-level adjustments" });
        await Expect(apart).ToBeHiddenAsync();
        await PrintedAsync(page, "print-check", ["50%", "$3.92", "1 provider-level adjustment", "$3.12"], [matches, under, rows, reconciliation.Locator(".apart")], [page.GetByText("Deletes the job's inputs", new() { Exact = false }), reconciliation.GetByRole(AriaRole.Heading, new() { Name = "Downloads" }), reconciliation.GetByText("Compare with the rates of an earlier day")]);

        // The largest difference comes first, whichever claim it is on.
        await Expect(rows.GetByRole(AriaRole.Row).Nth(1)).ToContainTextAsync("TESTCLAIM2");

        // A result filters the rows; selecting it again, or Show every line, shows them all (DSN-08).
        await matches.ClickAsync();
        await Expect(matches).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM2" })).ToHaveCountAsync(0);
        await reconciliation.GetByRole(AriaRole.Button, new() { Name = "Show every line" }).ClickAsync();
        await Expect(matches).ToHaveAttributeAsync("aria-pressed", "false");
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM2" })).ToHaveCountAsync(1);
        await matches.ClickAsync();
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM2" })).ToHaveCountAsync(0);
        await matches.ClickAsync();
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM2" })).ToHaveCountAsync(1);

        var download = await page.RunAndWaitForDownloadAsync(() => reconciliation.GetByRole(AriaRole.Button, new() { Name = "Rows (CSV)" }).ClickAsync());
        var csv = await File.ReadAllTextAsync((await download.PathAsync())!, TestContext.Current.CancellationToken);
        Assert.Contains("potential_underpayment", csv, StringComparison.Ordinal);

        page.Dialog += (_, dialog) => _ = dialog.AcceptAsync();
        const string Attach = "() => document.getElementById('attach-835').getBoundingClientRect().top - document.getElementById('job-reconciliation').getBoundingClientRect().top";
        var attachAt = await page.EvaluateAsync<double>(Attach);
        await reconciliation.GetByRole(AriaRole.Button, new() { Name = "Delete reconciliation" }).PressAsync("Enter");
        await Expect(rows).ToHaveCountAsync(0);

        // The button stays where it was, and the keyboard goes on from it (DSN-09).
        await Expect(reconciliation.GetByRole(AriaRole.Button, new() { Name = "Attach 835" })).ToBeFocusedAsync();
        Assert.Equal(attachAt, await page.EvaluateAsync<double>(Attach));
        await page.ReloadAsync();
        await Expect(reconciliation).ToBeVisibleAsync();
        await Expect(files).ToHaveCountAsync(0);

        // Attach 835 on the complete job's page compares at once.
        await reconciliation.Locator("input[type=file]").SetInputFilesAsync(new FilePayload { Name = "again.835", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(remittance) });
        await Expect(reconciliation).ToContainTextAsync("Waiting to compare");
        await web.RunJobsAsync();
        await page.ReloadAsync();
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM1" })).ToContainTextAsync("Matches estimate");
        await reconciliation.GetByText("1 835 file, 1 provider-level adjustment").ClickAsync();
        await Expect(files).ToContainTextAsync("$40.00");

        // Several payment files let go together are each attached, and one the job has already is named.
        await reconciliation.EvaluateAsync(
            """
            (el, texts) => {
              const data = new DataTransfer();
              texts.forEach((text, i) => data.items.add(new File([text], `dropped-${i + 1}.835`)));
              el.dispatchEvent(new DragEvent('drop', { dataTransfer: data, bubbles: true, cancelable: true }));
            }
            """,
            new[] { remittance, remittance + "\n" });
        await Expect(reconciliation).ToContainTextAsync("This file is attached already, so it was not added again.");
        await Expect(reconciliation).ToContainTextAsync("2 835 files");
    }

    // RCN-05: a long report is paged, the most money to check on its first page, with its columns in view on a desktop
    // however large the amounts, and each line shows the math of its estimate. The drug is $10.00 a unit (synthetic). Claim 30's
    // 9,000 units are $90,000.00 allowed; with 50,000 allowed and 39,200 paid, (90,000 - 50,000) x 0.8 x 0.98 = 31,360.00 less, as the 835 took no deductible.
    [Fact]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "RCN-05")]
    [Trait("Req", "RESP-01")]
    public async Task A_long_reconciliation_is_paged_with_every_column_in_view_and_shows_the_math_of_an_estimate()
    {
        var owner = $"user-{Guid.NewGuid():N}";
        static string Number(int n) => $"TESTCLAIM-LONG-{n:00000}";
        var claims = Synthetic837.File(
            [.. Synthetic837.Parties(), .. Enumerable.Range(1, 30).SelectMany(n => (IEnumerable<string>)[Synthetic837.Claim(Number(n)), .. n == 30 ? Synthetic837.Line(1, TestWorld.Drug, units: "9000", charge: "99000") : Synthetic837.Line(1, TestWorld.Drug)])]);
        Api.Tests.Adjustment[] asEstimated = [new("CO", "45", 15m), new("PR", "2", 6m), new("CO", "253", 0.48m)];
        var remittance = Synthetic835.File(
            39_200m + (28 * 23.52m) + 18.52m,
            [
                .. Enumerable.Range(1, 28).SelectMany(n => Synthetic835.Claim(Number(n), 45m, 23.52m, 6m).Concat(Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, asEstimated))),
                .. Synthetic835.Claim(Number(29), 45m, 18.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 18.52m, 30m, [.. asEstimated, new("CO", "TEST1", 5m)]),
                .. Synthetic835.Claim(Number(30), 99_000m, 39_200m, 10_000m),
                .. Synthetic835.Line(TestWorld.Drug, 99_000m, 39_200m, 50_000m, [new("CO", "45", 49_000m), new("PR", "2", 10_000m), new("CO", "253", 800m)]),
            ]);
        var page = await OpenAsync(owner);
        await page.GotoAsync("/jobs");
        await CheckPaymentAsync(
            page,
            new FilePayload { Name = "claims.837", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(claims) },
            new FilePayload { Name = "remittance.835", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(remittance) });
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.RunJobsAsync();
        await page.ReloadAsync();

        var report = page.GetByRole(AriaRole.Region, new() { Name = "Payment reconciliation" });
        var rows = report.GetByRole(AriaRole.Region, new() { Name = "Reconciliation rows" });
        await Expect(report).ToContainTextAsync("1 to 10 of 30");
        await Expect(report.GetByRole(AriaRole.Button, new() { Name = "Potential underpayment", Exact = false })).ToContainTextAsync("$31,360.00");
        await Expect(report.GetByRole(AriaRole.Button, new() { Name = "Matches estimate", Exact = false })).ToContainTextAsync("96%");
        await Expect(rows.GetByRole(AriaRole.Row).Nth(1)).ToContainTextAsync(Number(30));
        await Expect(rows.GetByRole(AriaRole.Row).Nth(2)).ToContainTextAsync("Needs review");
        await Expect(rows.GetByRole(AriaRole.Row)).ToHaveCountAsync(11);

        // On a desktop nothing scrolls sideways, and no box scrolls inside the page.
        foreach (var width in new[] { 1280, 1440, 1920 })
        {
            await page.SetViewportSizeAsync(width, 800);
            var spare = await rows.EvaluateAsync<int[]>("r => { const t = r.querySelector('table').getBoundingClientRect(), s = r.closest('section').getBoundingClientRect(); return [Math.floor(s.right - t.right), document.documentElement.scrollWidth - window.innerWidth, r.scrollHeight - r.clientHeight]; }");
            Assert.True(spare[0] >= 0 && spare[1] <= 0 && spare[2] <= 1, $"At {width} px: {string.Join(", ", spare)}");
        }

        // Every amount of a column ends at the same edge as its heading, however large it is.
        foreach (var width in new[] { 1280, 1920 })
        {
            await page.SetViewportSizeAsync(width, 800);
            var edges = await rows.EvaluateAsync<int[]>("r => { const text = e => { const g = document.createRange(); g.selectNodeContents([...(e.querySelector(':scope > .whole') ?? e).childNodes].find(n => n.nodeType === 3 && n.data.trim())); return Math.round(g.getBoundingClientRect().right); }; return [3, 4, 5, 6].map(n => new Set([...r.querySelectorAll(`tr > :nth-child(${n})`)].map(text)).size); }");
            Assert.Equal([1, 1, 1, 1], edges);
        }

        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            foreach (var width in new[] { 1280, 768, 375, 320 })
            {
                await page.SetViewportSizeAsync(width, 800);
                await report.ScreenshotAsync(new() { Path = Path.Combine(folder, $"recon-{width}.png") });
                await report.EvaluateAsync("r => r.scrollIntoView()");
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"recon-{width}-top.png") });
                await rows.EvaluateAsync("r => r.scrollIntoView()");
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"recon-{width}-rows.png") });
            }
        }

        await FitsEveryWidthAsync(page, "Payment check");
        await page.SetViewportSizeAsync(1280, 800);

        // On a tablet each line is a card with every value in view, and its math opens under it: nothing scrolls sideways.
        foreach (var width in new[] { 641, 768, 1024, 1279 })
        {
            await page.SetViewportSizeAsync(width, 800);
            var link = rows.GetByRole(AriaRole.Button, new() { Name = $"the math of {Number(7)}, line 1", Exact = false });
            await link.PressAsync("Enter");
            await Expect(rows.GetByRole(AriaRole.Group, new() { Name = $"The math, {Number(7)}, line 1" })).ToBeVisibleAsync();
            var wrong = await rows.EvaluateAsync<string>(
                """
                r => {
                  const box = r.getBoundingClientRect(), wrong = [];
                  for (const e of r.querySelectorAll('[data-label], .math-panel')) {
                    const at = e.getBoundingClientRect();
                    if (at.right > box.right + 1 || at.left < box.left - 1 || e.scrollWidth > e.clientWidth + 1) wrong.push(e.dataset.label ?? 'the math');
                  }
                  if (r.scrollHeight > r.clientHeight + 1 || r.scrollWidth > r.clientWidth + 1) wrong.push('the box scrolls');
                  const [card, math] = [r.querySelector('.math-row').previousElementSibling, r.querySelector('.math-row')].map(e => e.getBoundingClientRect());
                  if (Math.abs(math.top - card.bottom) > 2) wrong.push('the math is ' + (math.top - card.bottom) + ' px from its card');
                  return [...new Set(wrong)].join(', ');
                }
                """);
            Assert.True(wrong.Length == 0, $"At {width} px: {wrong}.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } seen)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(seen, $"recon-math-{width}.png") });
            }

            await link.PressAsync("Enter");
        }

        await page.SetViewportSizeAsync(1280, 800);

        // By keyboard, the next page starts at its first line, and its focus.
        await report.GetByRole(AriaRole.Button, new() { Name = "Next page" }).PressAsync("Enter");
        await Expect(report).ToContainTextAsync("11 to 20 of 30");
        await Expect(report.GetByRole(AriaRole.Heading, new() { Name = "Lines", Exact = true })).ToBeFocusedAsync();
        await Expect(rows.GetByRole(AriaRole.Row).Nth(1)).ToBeInViewportAsync();
        await report.GetByRole(AriaRole.Button, new() { Name = "Next page" }).PressAsync("Enter");
        await Expect(report).ToContainTextAsync("21 to 30 of 30");
        await Expect(report.GetByRole(AriaRole.Button, new() { Name = "Next page" })).ToBeDisabledAsync();

        // A result starts again at the first of its own lines.
        await report.GetByRole(AriaRole.Button, new() { Name = "Potential underpayment", Exact = false }).ClickAsync();
        await Expect(rows.GetByRole(AriaRole.Row)).ToHaveCountAsync(2);
        await Expect(rows.GetByRole(AriaRole.Row).Nth(1)).ToContainTextAsync("−$31,360.00");

        // By keyboard, the math of the estimate opens under its line, with the coinsurance the remittance reported.
        var math = rows.GetByRole(AriaRole.Button, new() { Name = $"the math of {Number(30)}, line 1", Exact = false });
        await math.PressAsync("Enter");
        await Expect(math).ToHaveAttributeAsync("aria-expanded", "true");
        var shown = rows.GetByRole(AriaRole.Group, new() { Name = $"The math, {Number(30)}, line 1" });
        await Expect(shown).ToContainTextAsync("$90,000.00");
        await Expect(shown).ToContainTextAsync("$10,000.00");
        await Expect(shown).ToContainTextAsync("$70,560.00");
        await shown.GetByRole(AriaRole.Button, new() { Name = "$10,000.00", Exact = false }).First.ClickAsync();
        await Expect(shown).ToContainTextAsync("Medicare reported this coinsurance on the 835 (PR-2).");
        if (Environment.GetEnvironmentVariable("LOOK") is { } pictures)
        {
            foreach (var width in new[] { 1280, 375 })
            {
                await page.SetViewportSizeAsync(width, 800);
                await report.ScreenshotAsync(new() { Path = Path.Combine(pictures, $"recon-math-{width}.png") });
            }
        }

        await FitsEveryWidthAsync(page, "Payment check");
        await math.PressAsync("Enter");
        await Expect(shown).ToHaveCountAsync(0);
    }

    // ADR 0070: neither file says whether the clinicians are qualifying APM participants, so the check asks once. Another answer
    // after a refused payment is another job; the job's page and a claim opened in the worksheet keep it.
    [Fact]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "A11Y-01")]
    public async Task A_payment_check_asks_once_whether_the_clinicians_qualify()
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForQualifyingStatus);
        try
        {
            // Outside a facility $60.00, or $62.00 with QP status: (60 - 12) x 0.98 = 47.04.
            var claims = Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1", "11"), .. Synthetic837.Line(1, TestWorld.PhysicianService, units: "1", charge: "100")]);
            var remittance = Synthetic835.File(47.04m, [.. Synthetic835.Claim("TESTCLAIM1", 100m, 47.04m, 12m), .. Synthetic835.Line(TestWorld.PhysicianService, 100m, 47.04m, 60m, [new("CO", "45", 40m), new("PR", "2", 12m), new("CO", "253", 0.96m)])]);
            static FilePayload Text(string name, string text) => new() { Name = name, MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(text) };
            var page = await OpenAsync($"user-{Guid.NewGuid():N}");
            await page.GotoAsync("/jobs");
            var check = page.GetByRole(AriaRole.Region, new() { Name = "Check what Medicare paid" });
            var status = check.GetByRole(AriaRole.Combobox, new() { Name = "Are the clinicians qualifying Alternative Payment Model (APM) participants?" });
            await Expect(status).ToHaveValueAsync(string.Empty);
            foreach (var width in Pages.Widths)
            {
                await page.SetViewportSizeAsync(width, 800);
                Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
                Assert.Equal(string.Empty, await check.EvaluateAsync<string>(
                    "c => [...c.querySelectorAll('*')].filter(e => e.getBoundingClientRect().right > c.getBoundingClientRect().right).map(e => e.tagName + ' ' + e.textContent.trim().slice(0, 30)).join('; ')"));
                if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
                {
                    await check.ScreenshotAsync(new() { Path = Path.Combine(folder, $"check-qp-{width}.png") });
                }
            }

            await page.SetViewportSizeAsync(1280, 800);
            await status.SelectOptionAsync("Yes, all of them");
            await check.Locator("input[type=file]").First.SetInputFilesAsync([Text("claims.837", claims), Text("broken.835", remittance.Replace("SE*", "SE*9", StringComparison.Ordinal))]);
            var compare = check.GetByRole(AriaRole.Button, new() { Name = "Compare payments" });
            await compare.ClickAsync();
            await Expect(check.GetByRole(AriaRole.Alert)).ToContainTextAsync("broken.835: A transaction trailer (SE)", new() { Timeout = 15_000 });
            await check.GetByRole(AriaRole.Button, new() { Name = "Remove broken.835" }).ClickAsync();
            await status.SelectOptionAsync("No, none of them");
            await check.Locator("input[type=file]").Last.SetInputFilesAsync(Text("payment.835", remittance));
            await compare.ClickAsync();

            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Payment check", Level = 1, Exact = true })).ToBeVisibleAsync(new() { Timeout = 15_000 });
            var report = page.GetByRole(AriaRole.Region, new() { Name = "Payment reconciliation" });
            var answer = report.GetByRole(AriaRole.Combobox, new() { Name = "Are the clinicians qualifying Alternative Payment Model (APM) participants?" });
            await Expect(answer).ToHaveValueAsync("notQp");
            await web.RunJobsAsync();
            await page.ReloadAsync();
            var matches = report.GetByRole(AriaRole.Button, new() { Name = "Matches estimate", Exact = false });
            await Expect(matches).ToContainTextAsync("line compared matches");

            // On the job's page the answer can change: the job is priced and compared again, with the page left where it is.
            // Moving through the choices with the keyboard prices nothing until the button is pressed.
            var again = report.GetByRole(AriaRole.Button, new() { Name = "Price again with this answer" });
            await Expect(again).ToHaveCountAsync(0);
            await answer.FocusAsync();
            await answer.PressAsync("ArrowUp");
            await Expect(again).ToBeVisibleAsync();
            await Expect(matches).ToBeVisibleAsync();
            foreach (var width in Pages.Widths)
            {
                await page.SetViewportSizeAsync(width, 800);
                Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
                await page.LookAsync($"job-qp-picked-{width}");
            }

            await page.SetViewportSizeAsync(1280, 800);
            await answer.FocusAsync();
            await answer.PressAsync("ArrowDown");
            await Expect(again).ToHaveCountAsync(0);
            var pricing = report.GetByText("Pricing and comparing again with your answer…");
            foreach (var (choice, kept) in new[] { ("Yes, all of them", "qp"), ("No, none of them", "notQp") })
            {
                await answer.FocusAsync();
                await answer.SelectOptionAsync(choice);
                // The message shows while the answer is still being sent; the job is queued only once the server has it.
                await page.RunAndWaitForResponseAsync(() => again.PressAsync("Enter"), r => r.Request.Method == "PATCH" && r.Ok);
                await Expect(pricing).ToBeVisibleAsync();
                await Expect(matches).ToHaveCountAsync(0);
                await web.RunJobsAsync();
                await Expect(pricing).ToHaveCountAsync(0, new() { Timeout = 15_000 });
                await Expect(answer).ToHaveValueAsync(kept);
                await Expect(answer).ToBeFocusedAsync();
                await Expect(report.GetByRole(AriaRole.Button, new() { Name = kept == "notQp" ? "Matches estimate" : "Potential underpayment", Exact = false }).First).ToBeVisibleAsync(new() { Timeout = 15_000 });
            }

            await page.LookAsync("job-qp-1280");
            await FitsEveryWidthAsync(page, "Payment check");

            await page.GetByRole(AriaRole.Button, new() { Name = "claim 1 in the worksheet", Exact = false }).First.ClickAsync();
            await Expect(page.Locator("#qp-status")).ToHaveValueAsync("notQp");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // RCN-02: what a biller's payment usually holds besides claims paid as estimated: one Medicare took back, one it took back
    // and paid again, and one after another insurer. Each is one row that says which. Three units allowed 30.00: (30 - 6) x
    // 0.98 = 23.52; first paid 19.60 on 25.00 (a synthetic mistake).
    [Fact]
    [Trait("Req", "RCN-02")]
    [Trait("Req", "RCN-05")]
    public async Task A_payment_taken_back_corrected_or_made_after_another_insurer_says_so_in_one_row()
    {
        var drug = TestWorld.Drug;
        string[] names = ["TESTPAID", "TESTBACK", "TESTFIXED", "TESTSECOND", "TESTWHOLE"];
        Adjustment[] first = [new("CO", "45", 20m), new("PR", "2", 5m), new("CO", "253", 0.40m)];
        IEnumerable<string> Paid(string claim) => [.. Synthetic835.Claim(claim, 45m, 23.52m, 6m), .. Synthetic835.Line(drug, 45m, 23.52m, 30m, [new("CO", "45", 15m), new("PR", "2", 6m), new("CO", "253", 0.48m)])];
        IEnumerable<string> TakenBack(string claim) => [.. Synthetic835.Claim(claim, -45m, -19.60m, -5m, "22"), .. Synthetic835.Line(drug, -45m, -19.60m, -25m, first.Select(a => a with { Amount = -a.Amount }))];
        static FilePayload Text(string name, string text) => new() { Name = name, MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(text) };
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        await CheckPaymentAsync(
            page,
            Text("claims.837", Synthetic837.File([.. Synthetic837.Parties(), .. names.SelectMany(n => (IEnumerable<string>)[Synthetic837.Claim(n), .. Synthetic837.Line(1, drug)])])),
            Text("october.835", Synthetic835.File(39.20m, names[1..3].SelectMany(n => (IEnumerable<string>)[.. Synthetic835.Claim(n, 45m, 19.60m, 5m), .. Synthetic835.Line(drug, 45m, 19.60m, 25m, first)]), paid: "20261010")),
            Text("november.835", Synthetic835.File(
                31.16m,
                [
                    .. Paid("TESTPAID"), .. TakenBack("TESTBACK"), .. TakenBack("TESTFIXED"), .. Paid("TESTFIXED"),
                    .. Synthetic835.Claim("TESTSECOND", 45m, 9.80m, 0m, "2"), .. Synthetic835.Line(drug, 45m, 9.80m, 30m, [new("CO", "45", 15m), new("OA", "23", 20m), new("CO", "253", 0.20m)]),
                    .. Synthetic835.Claim("TESTWHOLE", 45m, 13.52m, 6m, "2", [new("OA", "23", 10m)]), .. Synthetic835.Line(drug, 45m, 23.52m, 30m, [new("CO", "45", 15m), new("PR", "2", 6m), new("CO", "253", 0.48m)]),
                ],
                paid: "20261110")));
        await web.RunJobsAsync();
        await page.ReloadAsync();

        var report = page.GetByRole(AriaRole.Region, new() { Name = "Payment reconciliation" });
        ILocator Row(string claim) => report.GetByRole(AriaRole.Row).Filter(new() { Has = page.GetByRole(AriaRole.Rowheader, new() { Name = claim }) });
        await Expect(Row("TESTBACK")).ToContainTextAsync("Medicare took this payment back. If it paid the claim again later, add that 835 file too.");
        await Expect(Row("TESTBACK")).ToContainTextAsync("\u2212$19.60");
        await Expect(Row("TESTBACK")).Not.ToContainTextAsync("Medicare allowed");
        await Expect(Row("TESTFIXED")).ToContainTextAsync("Medicare took back an earlier payment for this claim. This row shows the result that replaced it.");
        await Expect(Row("TESTFIXED")).ToContainTextAsync("Matches estimate");
        await Expect(Row("TESTSECOND")).ToContainTextAsync("Another insurer paid first, which lowers what Medicare pays, so the payment is not compared.");
        await Expect(Row("TESTSECOND")).ToContainTextAsync("OA-23 $20.00 Less because another insurer paid first");
        await Expect(Row("TESTWHOLE")).ToContainTextAsync("Whole claim: OA-23 $10.00 Less because another insurer paid first");
        foreach (var name in names)
        {
            await Expect(Row(name)).ToHaveCountAsync(1);
        }

        foreach (var width in Pages.Widths)
        {
            await page.SetViewportSizeAsync(width, 800);
            await page.LookAsync($"taken-back-{width}");
        }

        await FitsEveryWidthAsync(page, "Payment check");
    }

    // ADJ-10: a job that waits in review has no prices yet, so an answer is kept for them, and nothing says it is pricing.
    [Fact]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "RCN-01")]
    public async Task An_answer_changed_in_review_is_saved_for_the_pricing_to_come()
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForQualifyingStatus);
        try
        {
            // A hospital's claims always wait. A clinician's at a critical access hospital: (45 - 9) x 1.15 x 0.98 = 40.57.
            var claims = Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1", "85"), .. Synthetic837.OutpatientLine(1, TestWorld.PhysicianService, revenue: "0983")], version: Synthetic837.Institutional);
            var remittance = Synthetic835.File(40.57m, [.. Synthetic835.Claim("TESTCLAIM1", 100m, 40.57m, 9m), .. Synthetic835.Line(TestWorld.PhysicianService, 100m, 40.57m, 45m, [new("CO", "45", 50.43m), new("PR", "2", 9m)])]);
            static FilePayload Text(string name, string text) => new() { Name = name, MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(text) };
            var page = await OpenAsync($"user-{Guid.NewGuid():N}");
            await page.GotoAsync("/jobs");
            await page.GetByRole(AriaRole.Combobox, new() { Name = "Are the clinicians qualifying Alternative Payment Model (APM) participants?" }).SelectOptionAsync("Yes, all of them");
            await CheckPaymentAsync(page, Text("claims.837", claims), Text("payment.835", remittance));
            await Expect(page.GetByText("Ready for review")).ToBeVisibleAsync();
            var report = page.GetByRole(AriaRole.Region, new() { Name = "Payment reconciliation" });
            var answer = report.GetByRole(AriaRole.Combobox);
            await answer.SelectOptionAsync("No, none of them");
            var save = report.GetByRole(AriaRole.Button, new() { Name = "Save this answer" });
            await save.ClickAsync();
            await Expect(report.GetByText("Saved. It is used when you price the claims.")).ToBeVisibleAsync();
            await Expect(save).ToHaveCountAsync(0);
            await Expect(report.GetByText("again with your answer")).ToHaveCountAsync(0);
            await page.LookAsync("answer-in-review");
            await page.GetByRole(AriaRole.Button, new() { Name = "Price all and compare" }).ClickAsync();
            await Expect(page.GetByText("Ready for review")).ToHaveCountAsync(0);
            await web.RunJobsAsync();
            await page.ReloadAsync();
            await Expect(answer).ToHaveValueAsync("notQp");
            await Expect(report.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM1" })).ToHaveCountAsync(1);
            await Expect(report.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM1" })).ToContainTextAsync("$40.57");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // RCN-05, RESP-01: a line with several estimates, here by setting and qualifying status, stays one card on a tablet and a
    // phone: its further estimates join it, with no label that has nothing under it, and each math button names its own.
    [Fact]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "RCN-05")]
    [Trait("Req", "RESP-01")]
    public async Task A_reconciled_line_with_several_estimates_is_one_card()
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForQualifyingStatus);
        try
        {
            // Place of service 18 is listed for neither rate, so the line has four estimates (chapter 12, section 20.4.2).
            // Allowed 60: (60 - 12) x 0.98 = 47.04.
            var claims = Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1", "18"), .. Synthetic837.Line(1, TestWorld.PhysicianService, units: "1", charge: "100")]);
            var remittance = Synthetic835.File(47.04m, [.. Synthetic835.Claim("TESTCLAIM1", 100m, 47.04m, 12m), .. Synthetic835.Line(TestWorld.PhysicianService, 100m, 47.04m, 60m, [new("CO", "45", 40m), new("PR", "2", 12m), new("CO", "253", 0.96m)])]);
            var page = await OpenAsync($"user-{Guid.NewGuid():N}");
            await page.GotoAsync("/jobs");
            await CheckPaymentAsync(
                page,
                new FilePayload { Name = "claims.837", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(claims) },
                new FilePayload { Name = "remittance.835", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(remittance) });
            await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
            await web.RunJobsAsync();
            await page.ReloadAsync();

            var rows = page.GetByRole(AriaRole.Region, new() { Name = "Reconciliation rows" });
            await Expect(rows.Locator("tbody tr")).ToHaveCountAsync(4);
            var names = await rows.GetByRole(AriaRole.Button, new() { Name = "Show the math", Exact = false }).AllTextContentsAsync();
            Assert.Equal(4, names.Select(n => n.Trim()).Distinct().Count());
            foreach (var width in new[] { 320, 375, 641, 768, 1279 })
            {
                await page.SetViewportSizeAsync(width, 800);
                var wrong = await rows.EvaluateAsync<string>(
                    """
                    r => {
                      const wrong = [], cards = [...r.querySelectorAll('tbody tr')];
                      for (const e of r.querySelectorAll('tbody [data-label]')) {
                        if (e.getClientRects().length > 0 && !e.innerText.trim()) wrong.push('nothing under ' + e.dataset.label);
                      }
                      cards.slice(1).forEach((c, i) => {
                        const gap = c.getBoundingClientRect().top - cards[i].getBoundingClientRect().bottom;
                        if (Math.abs(gap) > 1) wrong.push(gap + ' px between estimates');
                      });
                      return [...new Set(wrong)].join(', ');
                    }
                    """);
                Assert.True(wrong.Length == 0, $"At {width} px: {wrong}.");
                if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
                {
                    await rows.ScreenshotAsync(new() { Path = Path.Combine(folder, $"recon-estimates-{width}.png") });
                }
            }

            await FitsEveryWidthAsync(page, "Payment check");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // RCN-05, DSN-08, A11Y-01, RESP-01: the codes to check add up the report by code, the most money first, and a code shows its lines.
    [Fact]
    [Trait("Req", "RCN-05")]
    [Trait("Req", "DSN-08")]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "RESP-01")]
    public async Task Codes_to_check_lead_with_the_most_money_and_a_code_shows_only_its_lines()
    {
        // The drug: 3 units at $10.00 (synthetic). On claims 1 and 2, 25 allowed and 19.60 paid: 5 x 0.8 x 0.98 = 3.92 less than estimated; denied
        // on 3, as estimated on 4 to 12. The other codes are denied, each billed $1.00 more than the one before.
        string[] others = ["A4253", "A4259", "A4265", "A6010", "A7030"];
        var owner = $"user-{Guid.NewGuid():N}";
        var claims = Synthetic837.File(
            [
                .. Synthetic837.Parties(),
                .. Enumerable.Range(1, 12).SelectMany(n => (IEnumerable<string>)[Synthetic837.Claim($"TESTCLAIM{n}"), .. Synthetic837.Line(1, TestWorld.Drug)]),
                .. others.SelectMany((code, i) => (IEnumerable<string>)[Synthetic837.Claim($"TESTOTHER{i}"), .. Synthetic837.Line(1, code, units: "1", charge: $"{40 + i}")]),
            ]);
        var remittance = Synthetic835.File(
            (2 * 19.60m) + (9 * 23.52m),
            [
                .. Enumerable.Range(1, 2).SelectMany(n => Synthetic835.Claim($"TESTCLAIM{n}", 45m, 19.60m, 5m).Concat(Synthetic835.Line(TestWorld.Drug, 45m, 19.60m, 25m, [new("CO", "45", 20m), new("PR", "2", 5m), new("CO", "253", 0.40m)]))),
                .. Synthetic835.Claim("TESTCLAIM3", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [new("CO", "TEST1", 45m)]),
                .. Enumerable.Range(4, 9).SelectMany(n => Synthetic835.Claim($"TESTCLAIM{n}", 45m, 23.52m, 6m).Concat(Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, [new("CO", "45", 15m), new("PR", "2", 6m), new("CO", "253", 0.48m)]))),
                .. others.SelectMany((code, i) => Synthetic835.Claim($"TESTOTHER{i}", 40 + i, 0m).Concat(Synthetic835.Line(code, 40 + i, 0m, 0m, [new("CO", "TEST1", 40 + i)], units: "1"))),
            ]);
        var page = await OpenAsync(owner);
        await page.GotoAsync("/jobs");
        await CheckPaymentAsync(
            page,
            new FilePayload { Name = "claims.837", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(claims) },
            new FilePayload { Name = "remittance.835", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(remittance) });
        // Some of its codes need a modifier, so it waits for the person first.
        await page.GetByRole(AriaRole.Button, new() { Name = "Price all and compare" }).ClickAsync();
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.RunJobsAsync();
        await page.ReloadAsync();

        var report = page.GetByRole(AriaRole.Region, new() { Name = "Payment reconciliation" });
        var rows = report.GetByRole(AriaRole.Region, new() { Name = "Reconciliation rows" });
        var codes = report.GetByRole(AriaRole.Region, new() { Name = "Codes to check" });

        // The five with the most money: the drug, 7.84 paid less and 45.00 billed and denied, then the others by what was billed.
        await Expect(codes.GetByRole(AriaRole.Rowheader)).ToContainTextAsync([TestWorld.Drug, "A7030", "A6010", "A4265", "A4259"]);
        await Expect(codes.GetByRole(AriaRole.Row).Nth(1).GetByRole(AriaRole.Cell)).ToContainTextAsync(["$7.84", "—", "$45.00"]);
        await Expect(codes.GetByRole(AriaRole.Row).Nth(1)).ToContainTextAsync("2 lines");
        await Expect(codes.GetByRole(AriaRole.Row).Nth(2)).ToContainTextAsync("$44.00");

        // A denied line has no estimated payment, so its math stands beside the allowed amount it explains.
        var denial = rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM3" });
        await Expect(denial.GetByRole(AriaRole.Cell).Nth(2)).ToHaveTextAsync("—");
        await Expect(denial.GetByRole(AriaRole.Cell).Nth(5)).ToContainTextAsync("the estimate is $30.00.");
        await Expect(denial.GetByRole(AriaRole.Cell).Nth(5).GetByRole(AriaRole.Button)).ToContainTextAsync("Show the math");
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            foreach (var width in new[] { 1280, 768, 375, 320 })
            {
                await page.SetViewportSizeAsync(width, 800);
                await report.ScreenshotAsync(new() { Path = Path.Combine(folder, $"codes-{width}.png") });
            }

            await page.SetViewportSizeAsync(1280, 800);
        }

        await FitsEveryWidthAsync(page, "Payment check");
        foreach (var width in new[] { 320, 375, 768, 1024, 1280 })
        {
            await page.SetViewportSizeAsync(width, 800);
            Assert.True(await codes.EvaluateAsync<bool>("c => c.scrollWidth <= c.clientWidth"), $"A column of the codes is out of view at {width} px.");
            Assert.True(await codes.EvaluateAsync<bool>("c => [...c.querySelectorAll('button')].every(b => b.getClientRects().length === 1 && b.offsetHeight < 60)"), $"A code breaks at {width} px.");
        }

        // By keyboard, a code shows its own lines, whatever their result, and the page counts them.
        var drug = codes.GetByRole(AriaRole.Button, new() { Name = TestWorld.Drug });
        await drug.PressAsync("Enter");
        await Expect(drug).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(report).ToContainTextAsync($"Only lines with code {TestWorld.Drug}, the most money to check first.");
        await Expect(report).ToContainTextAsync("1 to 10 of 12");
        await Expect(rows).Not.ToContainTextAsync("TESTOTHER");
        await Expect(report.GetByRole(AriaRole.Heading, new() { Name = "Lines", Exact = true })).ToBeInViewportAsync();

        // A result takes the code's place: one filter at a time.
        var deniedBox = report.GetByRole(AriaRole.Button, new() { Name = "Denied", Exact = false });
        await deniedBox.ClickAsync();
        await Expect(drug).ToHaveAttributeAsync("aria-pressed", "false");
        await Expect(rows.GetByRole(AriaRole.Rowheader)).ToHaveCountAsync(6);
        await report.GetByRole(AriaRole.Button, new() { Name = "Show every line" }).PressAsync("Enter");
        await Expect(report).ToContainTextAsync("1 to 10 of 17");
        await Expect(report.GetByRole(AriaRole.Heading, new() { Name = "Lines", Exact = true })).ToBeFocusedAsync();

        // The rest of the codes on request, and back.
        await report.GetByRole(AriaRole.Button, new() { Name = "Show all 6 codes" }).ClickAsync();
        await Expect(codes.GetByRole(AriaRole.Rowheader)).ToHaveCountAsync(6);
        await report.GetByRole(AriaRole.Button, new() { Name = "Show fewer codes" }).ClickAsync();
        await Expect(codes.GetByRole(AriaRole.Rowheader)).ToHaveCountAsync(5);

        // On a phone a tap on a code brings its lines into view.
        await page.SetViewportSizeAsync(375, 800);
        await codes.GetByRole(AriaRole.Button, new() { Name = "A7030" }).ClickAsync();
        await Expect(rows.GetByRole(AriaRole.Rowheader)).ToHaveCountAsync(1);
        await Expect(rows.GetByRole(AriaRole.Rowheader)).ToBeInViewportAsync();
    }

    /// <summary>The cells of a CSV row the download wrote: a quoted cell may hold commas and doubled quotes.</summary>
    private static string[] CsvCells(string row)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < row.Length; i++)
        {
            var c = row[i];
            if (quoted && c == '"' && i + 1 < row.Length && row[i + 1] == '"')
            {
                cell.Append(c);
                i++;
            }
            else if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ',' && !quoted)
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        cells.Add(cell.ToString());
        return [.. cells];
    }

    // What a report comes to is on its printed page, and its controls are not (DSN-05).
    private static async Task PrintedAsync(IPage page, string name, string[] said, ILocator[] shown, ILocator[] hidden)
    {
        await page.EmulateMediaAsync(new() { Media = Media.Print });
        foreach (var part in shown)
        {
            await Expect(part.First).ToBeVisibleAsync();
        }

        foreach (var part in hidden)
        {
            await Expect(part.First).ToBeHiddenAsync();
        }

        // A choice just made is drawn a moment later: wait for it, so what follows measures the page as it is printed.
        foreach (var s in said)
        {
            await Expect(page.Locator("main")).ToContainTextAsync(s, new() { UseInnerText = true });
        }

        // Every column of every table is on the page: a Letter sheet is 816 px wide, less a margin of 38 on each side.
        var size = page.ViewportSize!;
        await page.SetViewportSizeAsync(740, 980);
        Assert.Empty(await page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('main :is(th, td)')].filter(e => { const b = e.getBoundingClientRect(); return b.width > 1 && b.right > document.documentElement.clientWidth + 1; }).map(e => e.outerHTML.slice(0, 120))"));
        await page.SetViewportSizeAsync(size.Width, size.Height);

        Assert.Empty(await page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('button:not(.term, .value, .box, .box button, .bar, .mono)')].filter(e => e.getClientRects().length > 0).map(e => e.outerHTML.slice(0, 80))"));
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.PdfAsync(new() { Path = Path.Combine(folder, $"{name}.pdf"), Format = "Letter" });
        }

        await page.EmulateMediaAsync(new() { Media = Media.Screen });
    }

    private async Task<IPage> OpenAsync(string identity) => await web.OpenAsync(identity: identity, roles: "User");

    private static async Task AddAsync(IPage page, string csv, string name = "claims.csv")
    {
        // The worksheet has a file input too: wait for the Bulk jobs page, so the file never goes to the page being left.
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Bulk jobs", Level = 1, Exact = true })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Region, new() { Name = "Estimate what Medicare should pay" }).Locator("input[type=file]").SetInputFilesAsync(new FilePayload
        {
            Name = name,
            MimeType = name.EndsWith(".csv", StringComparison.Ordinal) ? "text/csv" : "text/plain",
            Buffer = Encoding.UTF8.GetBytes(csv),
        });
        // The job page opens once the file is read; under the full test run that can take longer than the default wait.
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Bulk job", Level = 1, Exact = true })).ToBeVisibleAsync(new() { Timeout = 15_000 });
    }

    /// <summary>
    /// Adds claim files and the payment that answers them under Check what Medicare paid, and compares: the job opens, and
    /// its claims are priced at once, since nothing in them needs correcting.
    /// </summary>
    private static async Task CheckPaymentAsync(IPage page, params FilePayload[] files)
    {
        var check = page.GetByRole(AriaRole.Region, new() { Name = "Check what Medicare paid" });
        await check.Locator("input[type=file]").First.SetInputFilesAsync(files);
        await Expect(check.GetByRole(AriaRole.Button, new() { Name = "Remove", Exact = false })).ToHaveCountAsync(files.Length);
        await check.GetByRole(AriaRole.Button, new() { Name = "Compare payments" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Payment check", Level = 1, Exact = true })).ToBeVisibleAsync(new() { Timeout = 15_000 });
    }

    /// <summary>The screen neither scrolls sideways nor fails the automated checks at any width (RESP-04, A11Y-01).</summary>
    private static async Task FitsEveryWidthAsync(IPage page, string heading)
    {
        foreach (var width in Pages.Widths)
        {
            await page.SetViewportSizeAsync(width, 800);
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = heading, Level = 1, Exact = true })).ToBeVisibleAsync();
            Assert.False(await page.OverflowsAsync(), $"{heading} scrolls sideways at {width} px: {await page.EvaluateAsync<string>(Widest)}");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
        }

        await page.SetViewportSizeAsync(1280, 800);
    }

    private const string Widest = """
        [...document.querySelectorAll('body *')]
          .filter(e => e.getBoundingClientRect().right > document.documentElement.clientWidth)
          .slice(0, 5).map(e => e.tagName + '.' + e.className + ' ' + Math.round(e.getBoundingClientRect().right)).join('; ')
        """;

    public sealed class App : WebApp
    {
        protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
        {
            ["Jobs:Cleanup"] = "false",
            ["RateLimits:CreationsPerHour"] = "1000",
        };

        protected override bool Jobs => true;

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
        }
    }
}
