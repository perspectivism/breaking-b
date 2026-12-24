using System.Text;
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
        await claim.GetByRole(AriaRole.Button, new() { Name = "Edit claim" }).ClickAsync();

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

        await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync();
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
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

        // Downloads leave the job as it is; a cell a spreadsheet would run as a formula is escaped (BULK-11).
        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Lines (CSV)" }).ClickAsync());
        var csv = await File.ReadAllTextAsync((await download.PathAsync())!, TestContext.Current.CancellationToken);
        Assert.Contains(TestWorld.Cane, csv, StringComparison.Ordinal);
        Assert.Contains("'=TESTCLAIM1", csv, StringComparison.Ordinal);

        await page.GetByRole(AriaRole.Button, new() { Name = "Open claim 1 in the worksheet" }).ClickAsync();
        await Expect(page.GetByLabel("Line 1 code")).ToHaveValueAsync(TestWorld.Cane);
        await Expect(page.GetByText("Imported", new() { Exact = true }).First).ToBeVisibleAsync();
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

    [Fact]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "BULK-05")]
    [Trait("Req", "ENG-12")]
    public async Task A_refused_file_says_why_and_a_deleted_job_is_gone()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");

        // Estimates as of a reference date only when asked for (ENG-12).
        await Expect(page.GetByLabel("If rates for a date are not loaded, estimate with the latest loaded and label it")).Not.ToBeCheckedAsync();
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
        await FitsEveryWidthAsync(page, "Bulk job");

        await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync();
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.RunJobsAsync();
        await page.ReloadAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Summary" })).ToBeVisibleAsync();
        await FitsEveryWidthAsync(page, "Bulk job");
        Assert.Empty(await page.ViolationsAsync());
    }

    // BULK-11, RESP-01: the lines table leads with each line's code, status and amounts, the same values and column names
    // as the CSV download, in view at 1280 px without scrolling sideways; codes never break; Show every column adds the
    // rest; on a phone each line is a card with every value under its column name. A line priced without an allowed
    // amount (the cane rented, which this world publishes no amount for) says No amount there, as the totals do.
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
        await Expect(page.GetByText("1 line has no estimate, so the totals leave it out.")).ToBeVisibleAsync();
        var totals = page.GetByRole(AriaRole.Region, new() { Name = "Allowed totals" });
        await Expect(totals.Locator("td[data-label='Lines included']")).ToHaveTextAsync("1 of 2 lines");
        await Expect(totals.Locator("td[data-label='Complete']")).ToHaveTextAsync("Partial: 1 line has no amount");

        var lines = page.GetByRole(AriaRole.Region, new() { Name = "Lines, flagged claims first" });
        ILocator Line(string modifier) => lines.GetByRole(AriaRole.Row).Filter(new() { Has = page.Locator("td[data-label='Modifiers']", new() { HasTextRegex = new Regex($"^\\s*{modifier}\\s*$") }) });
        var sold = Line("NU");
        var rented = Line("RR");
        await Expect(rented.Locator("td[data-label='Status']")).ToHaveTextAsync("No allowed amount");
        await Expect(page.GetByText("The lines counted as priced include 1 line with no allowed amount. The Reason column says why.")).ToBeVisibleAsync();
        await Expect(rented.Locator("td[data-label='Allowed']")).ToHaveTextAsync("No amount");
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

    // ENG-09, BULK-11: priced without its CCN, the hospital's estimate is withheld, so its total has no amount, never $0.00.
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

    // RCN-01, RCN-05, DSN-08: an 837 file dropped with the 835 that answers it becomes a job with the 835 attached; once
    // the job is priced each line is compared, a status bar filters the rows, and the reconciliation can be deleted and
    // attached again from the job's page. Charge 45 - 15 - 6 - 0.48 = 23.52 paid on 30 allowed matches the drug's
    // estimate, (30 - 6) x 0.98; the second claim reports 25 allowed against the same estimate.
    [Fact]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "DSN-08")]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "RCN-05")]
    public async Task An_835_dropped_with_its_837_is_compared_once_the_job_is_priced_filtered_deleted_and_attached_again()
    {
        var page = await OpenAsync($"user-{Guid.NewGuid():N}");
        await page.GotoAsync("/jobs");
        var claims = Synthetic837.File(
            [.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug), Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug)]);
        var remittance = Synthetic835.File(
            43.12m,
            [
                .. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, [new("CO", "45", 15m), new("PR", "2", 6m), new("CO", "253", 0.48m)]),
                .. Synthetic835.Claim("TESTCLAIM2", 45m, 19.60m, 5m), .. Synthetic835.Line(TestWorld.Drug, 45m, 19.60m, 25m, [new("CO", "45", 20m), new("PR", "2", 5m), new("CO", "253", 0.40m)]),
            ]);
        await page.Locator("input[type=file]").SetInputFilesAsync(
        [
            new FilePayload { Name = "remittance.835", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(remittance) },
            new FilePayload { Name = "claims.837", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(claims) },
        ]);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Bulk job", Level = 1, Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByText("Ready for review")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        var reconciliation = page.GetByRole(AriaRole.Region, new() { Name = "Payment reconciliation" });
        await Expect(reconciliation).ToContainTextAsync("Waiting to compare");
        var files = reconciliation.GetByRole(AriaRole.Region, new() { Name = "Attached 835 files" });
        await Expect(files).ToContainTextAsync("$43.12");

        await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync();
        await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.RunJobsAsync();
        await page.ReloadAsync();
        var rows = reconciliation.GetByRole(AriaRole.Region, new() { Name = "Reconciliation rows" });
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM1" })).ToContainTextAsync("Matches estimate");
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM2" })).ToContainTextAsync("Potential underpayment");
        await FitsEveryWidthAsync(page, "Bulk job");

        // A status bar filters the rows; selecting it again shows them all (DSN-08).
        var matches = reconciliation.GetByRole(AriaRole.Button, new() { Name = "Matches estimate", Exact = false });
        await matches.ClickAsync();
        await Expect(matches).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM2" })).ToHaveCountAsync(0);
        await matches.ClickAsync();
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM2" })).ToHaveCountAsync(1);

        var download = await page.RunAndWaitForDownloadAsync(() => reconciliation.GetByRole(AriaRole.Button, new() { Name = "Rows (CSV)" }).ClickAsync());
        var csv = await File.ReadAllTextAsync((await download.PathAsync())!, TestContext.Current.CancellationToken);
        Assert.Contains("potential_underpayment", csv, StringComparison.Ordinal);

        page.Dialog += (_, dialog) => _ = dialog.AcceptAsync();
        await reconciliation.GetByRole(AriaRole.Button, new() { Name = "Delete reconciliation" }).ClickAsync();
        await Expect(rows).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await Expect(reconciliation).ToBeVisibleAsync();
        await Expect(files).ToHaveCountAsync(0);

        // Attach 835 on the complete job's page compares at once.
        await reconciliation.Locator("input[type=file]").SetInputFilesAsync(new FilePayload { Name = "again.835", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(remittance) });
        await Expect(reconciliation).ToContainTextAsync("Waiting to compare");
        await web.RunJobsAsync();
        await page.ReloadAsync();
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "TESTCLAIM1" })).ToContainTextAsync("Matches estimate");
        await Expect(files).ToContainTextAsync("$43.12");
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

    private async Task<IPage> OpenAsync(string identity) => await web.OpenAsync(identity: identity, roles: "User");

    private static async Task AddAsync(IPage page, string csv, string name = "claims.csv")
    {
        // The worksheet has a file input too: wait for the Bulk jobs page, so the file never goes to the page being left.
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Bulk jobs", Level = 1, Exact = true })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Region, new() { Name = "Add a file" }).Locator("input[type=file]").SetInputFilesAsync(new FilePayload
        {
            Name = name,
            MimeType = name.EndsWith(".csv", StringComparison.Ordinal) ? "text/csv" : "text/plain",
            Buffer = Encoding.UTF8.GetBytes(csv),
        });
        // The job page opens once the file is read; under the full test run that can take longer than the default wait.
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Bulk job", Level = 1, Exact = true })).ToBeVisibleAsync(new() { Timeout = 15_000 });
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
