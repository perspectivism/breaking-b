using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BreakingB.Api.Tests;
using BreakingB.Engine;
using BreakingB.Ingestion.Releases;
using BreakingB.Pricing;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// The result (RES-04..06, EXP-01..10, ENG-12, DSN-08) in the browser. Codes are HCPCS Level II; rates, policy
/// values and files are <see cref="TestWorld"/>'s synthetic ones, so each expected amount is arithmetic, never a CMS
/// value: the cane with NU is $100.00 in state XX, coinsurance is 20 percent, sequestration 2 percent and the
/// deductible $100.00. With a $80.00 charge: allowed $80.00; deductible met, the patient pays $16.00 and Medicare
/// $64.00 less $1.28; not met, the patient pays $80.00 and Medicare nothing.
/// </summary>
public sealed class ResultsTests(ResultsTests.App web) : IClassFixture<ResultsTests.App>
{
    private const string Day = "2026-05-01";

    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "RES-06")]
    [Trait("Req", "RES-05")]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "DSN-08")]
    [Trait("Req", "EXP-09")]
    [Trait("Req", "CHG-01")]
    [Trait("Req", "PS-02")]
    [Trait("Req", "RES-01")]
    [Trait("Req", "CODE-06")]
    [Trait("Req", "EXP-03")]
    public async Task Amounts_facts_and_attention_come_first_then_the_lines_and_the_details(int width)
    {
        var page = await PricedAsync(width, charge: "80");

        await Expect(Total(page, "Allowed amount")).ToContainTextAsync("$80.00");
        await Expect(Total(page, "Allowed amount")).ToContainTextAsync("1 of 1 line");

        // With the breakdown drawn, the Medicare and patient amounts appear once, in it, not again as totals (DSN-08).
        await Expect(page.Locator("app-estimate-set .total")).ToHaveCountAsync(1);
        var whoPays = page.GetByRole(AriaRole.Region, new() { Name = "Who pays the allowed amount" });
        var met = whoPays.GetByRole(AriaRole.Figure).Filter(new() { HasText = "If the deductible is met" });
        await Expect(met).ToContainTextAsync("Medicare pays $62.72");
        await Expect(met).ToContainTextAsync("Federal cut $1.28");
        await Expect(met).ToContainTextAsync("Patient pays $16.00");
        var notMet = whoPays.GetByRole(AriaRole.Figure).Filter(new() { HasText = "If none of the deductible is paid" });
        await Expect(notMet).ToContainTextAsync("Medicare pays $0.00");
        await Expect(notMet).ToContainTextAsync("Patient pays $80.00");
        await Expect(notMet).Not.ToContainTextAsync("Federal cut");
        await Expect(whoPays.GetByRole(AriaRole.Figure)).ToHaveCountAsync(2);
        await Expect(whoPays).ToContainTextAsync("The patient does not pay it; the provider receives that much less.");
        await Expect(page.Locator("app-estimate-set .group").GetByText("$62.72")).ToHaveCountAsync(1);

        // Before them, the claim's total and who pays it, a range for want of the deductible (WS-09).
        var total = page.GetByRole(AriaRole.Region, new() { Name = "Estimated total" });
        await Expect(total).ToContainTextAsync("$80.00");
        await Expect(total).ToContainTextAsync(new Regex(@"Medicare pays\s*\$0\.00 to \$62\.72"));
        await Expect(total).ToContainTextAsync(new Regex(@"Patient pays\s*\$16\.00 to \$80\.00"));
        await Expect(total.Locator(".hint:not(.room) .answer")).ToHaveTextAsync("Fill in “Part B deductible” above to narrow it.");

        // The deductible was not entered: one note above the amounts says why they are shown both ways, once, and
        // its button goes to the setting (ADJ-07).
        var note = page.GetByRole(AriaRole.Note).Filter(new() { HasText = "Whether it is met was not entered, so both cases are shown." });
        await Expect(note).ToContainTextAsync("Medicare pays only after the patient's yearly Part B deductible is met.");
        await Expect(page.GetByText("Medicare pays only after")).ToHaveCountAsync(1);
        await note.GetByRole(AriaRole.Button, new() { Name = "Enter the deductible" }).ClickAsync();
        await Expect(page.Locator("#deductible-2026")).ToBeFocusedAsync();

        // Facts beside the amounts: date and date basis, geographic basis and the labeled defaults.
        await page.GetByText("What this estimate assumes").First.ClickAsync();
        var facts = page.GetByRole(AriaRole.List, new() { Name = "Facts" });
        await Expect(facts).ToContainTextAsync("Date of service 2026-05-01. Calculated for the requested date.");
        // The place the amounts are for stays in view, outside the folded facts (WS-01).
        await Expect(page.GetByText("Priced for the location entered.")).ToBeVisibleAsync();
        await Expect(facts).ToContainTextAsync("Assumes 1 unit.");

        // Only rent already paid for the cane could change its amounts (chapter 20, 30.1.1): one attention note says so.
        var attention = page.GetByRole(AriaRole.Complementary).Filter(new() { HasText = "Attention" });
        await Expect(attention).ToContainTextAsync("Attention (1)");
        await Expect(attention).ToContainTextAsync("Line 1 · Limits that depend on earlier rentals: Not checked: Breaking B cannot see this patient's earlier claims.");


        // The line: fee schedule and allowed amounts, the rate's source badge, and charge review.
        var line = page.Locator("app-line-result");
        await Expect(line).ToContainTextAsync("Fee schedule amount");
        await Expect(line).ToContainTextAsync("$100.00");
        await Expect(line).ToContainTextAsync("Synthetic dmepos data, Synthetic release, effective 2026-01-01 to 2026-06-30");
        await Expect(line).ToContainTextAsync("Charge review: The charge is below the fee schedule amount.");
        await Expect(line).ToContainTextAsync("No CMS coverage indicator is published for this code.");

        // The only line of its group does not repeat the totals above it.
        await Expect(line).Not.ToContainTextAsync("Estimated Medicare payment");
        await Expect(line).Not.ToContainTextAsync("Allowed amount");

        await page.GetByText("Checks", new() { Exact = true }).ClickAsync();
        var checks = page.GetByRole(AriaRole.Table, new() { Name = "Checks by line" });
        var mue = checks.GetByRole(AriaRole.Row).Filter(new() { HasText = "Medically unlikely edits" });
        await Expect(mue).ToContainTextAsync("Checked");
        await Expect(mue).ToContainTextAsync("No published edit matched");
        await Expect(page.GetByText("Original Medicare Part B estimate, not a payment decision. Medicare decides coverage and medical necessity from the claim and the patient's record.")).ToBeVisibleAsync();

        // The order every result reads in (RES-06).
        Assert.True(await page.EvaluateAsync<bool>(
            """
            () => {
              const order = ['.totals', 'app-line-result', 'details.below', 'p.note'].map(s => document.querySelector(s));
              return order.every((el, i) => el && (i === 0 || order[i - 1].compareDocumentPosition(el) & Node.DOCUMENT_POSITION_FOLLOWING));
            }
            """));
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        Assert.False(
            await page.EvaluateAsync<bool>("[...document.querySelectorAll('.amounts dt')].some(d => d.scrollWidth > d.clientWidth)"),
            $"An amount's name spills into its value at {width} px.");

        // The bar's segment widths are set from script, which the Content Security Policy allows (SEC-07).
        Assert.Empty(await page.ViolationsAsync());
    }

    [Fact]
    [Trait("Req", "RES-06")]
    [Trait("Req", "EXP-08")]
    [Trait("Req", "ENG-11")]
    public async Task A_check_that_could_not_run_is_named_in_the_attention_list_between_the_amounts_and_the_lines()
    {
        web.Services.GetRequiredService<Snapshots>().Use(WithoutUnitLimits);
        try
        {
            var page = await PricedAsync(charge: "80");

            // The attention list names the amounts the skipped check affects, with the catalog's text.
            var attention = page.GetByRole(AriaRole.Complementary).Filter(new() { HasText = "Attention" });
            await Expect(attention).ToContainTextAsync("Medically unlikely edits could change this amount and could not be evaluated.");
            await Expect(attention).Not.ToContainTextAsync("Affects the");
            await Expect(page.Locator("app-line-result")).Not.ToContainTextAsync("Charge review:");

            // One line: its amounts are the totals, said once there, with the edits named once for the result (DSN-08).
            await Expect(page.Locator("app-line-result dt").Filter(new() { HasText = "Allowed amount" })).ToHaveCountAsync(0);

            await page.GetByText("Checks", new() { Exact = true }).ClickAsync();
            var checks = page.GetByRole(AriaRole.Table, new() { Name = "Checks by line" });
            await Expect(checks.GetByRole(AriaRole.Row).Filter(new() { HasText = "Medically unlikely edits" })).ToContainTextAsync("Skipped");
            Assert.True(await page.EvaluateAsync<bool>(
                """
                () => {
                  const order = ['.totals', 'aside.attention', 'app-line-result'].map(s => document.querySelector(s));
                  return order.every((el, i) => el && (i === 0 || order[i - 1].compareDocumentPosition(el) & Node.DOCUMENT_POSITION_FOLLOWING));
                }
                """));
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    [Theory]
    [InlineData(1280, false)]
    [InlineData(375, true)]
    [Trait("Req", "EXP-10")]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "EXP-01")]
    [Trait("Req", "EXP-04")]
    [Trait("Req", "GLOS-03")]
    [Trait("Req", "RES-02")]
    [Trait("Req", "RESP-03")]
    public async Task Each_value_in_the_math_links_to_its_evidence_and_back(int width, bool touch)
    {
        var page = await PricedAsync(width, charge: "80", touch: touch);
        await Press(page.GetByRole(AriaRole.Button, new() { Name = "Show the math" }), touch);

        // First the few equations that change the amount: no times 1, minus $0.00 or repeated title (EXP-01).
        var math = page.Locator("app-math");
        await Expect(math.Locator(".part h4")).ToHaveTextAsync(
        [
            "The amount Medicare allows",
            "If the deductible is met, the patient pays $16.00 and Medicare pays $62.72",
            "If none of the deductible is paid, the patient pays $80.00 and Medicare pays $0.00",
        ]);
        await Expect(math.Locator(".equations li")).ToHaveCountAsync(7);
        await Expect(math.Locator(".equations .numbers").First).ToContainTextAsync("lesser of $100.00 and $80.00", new() { UseInnerText = true });
        await Expect(math.Locator(".equations .formula").Filter(new() { HasText = "× Coinsurance" }).First).ToBeVisibleAsync();

        // A number opens where it came from right under its equation, and again closes it.
        var published = page.GetByRole(AriaRole.Button, new() { Name = "Published amount $100.00", Exact = true });
        await Expect(published).ToHaveAccessibleDescriptionAsync("Synthetic dmepos data, Synthetic release, effective 2026-01-01 to 2026-06-30, rate_dme.txt row 1");
        await Press(published, touch);
        await Expect(published).ToHaveAttributeAsync("aria-expanded", "true");
        var origin = page.GetByRole(AriaRole.Region, new() { Name = "Where Published amount came from" });
        await Expect(origin).ToContainTextAsync("Field \"Fee Amount\" (column C), row 1 of rate_dme.txt.");
        await Press(origin.GetByText("File details and archived copy"), touch);
        await Expect(origin).ToContainTextAsync("SHA-256");
        await Expect(origin.GetByRole(AriaRole.Button, new() { Name = "Download archived copy" })).ToBeVisibleAsync();
        await Press(published, touch);
        await Expect(origin).ToHaveCountAsync(0);

        // By keyboard, too.
        var charge = page.GetByRole(AriaRole.Button, new() { Name = "Charge $80.00", Exact = true });
        await charge.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Where Charge came from" })).ToContainTextAsync("Your entry in the worksheet: charge.");

        // The rows used from Medicare's files, each value leading back to its number.
        await Press(math.GetByText("Rows used from Medicare’s files"), touch);
        var rows = math.GetByRole(AriaRole.Table, new() { Name = "rate_dme.txt, row 1" });
        await Expect(rows.GetByRole(AriaRole.Row).Filter(new() { HasText = "Fee Amount" })).ToContainTextAsync("column C");
        await Press(rows.GetByRole(AriaRole.Button, new() { Name = "$100.00, step 1" }), touch);
        await Expect(published).ToBeFocusedAsync();
        await Expect(published).ToHaveAttributeAsync("aria-expanded", "true");

        // Every step, for whoever checks each one: the formula with names, then with the numbers.
        await Press(math.GetByRole(AriaRole.Button, new() { Name = "Show every step (16)" }), touch);
        await Expect(math.Locator(".steps > li")).ToHaveCountAsync(16);
        await Expect(math.Locator(".steps > li").Nth(3).Locator(".numbers")).ToContainTextAsync("$80.00 × 20% = $16.00", new() { UseInnerText = true });
        await Expect(math.Locator("p.formula").Filter(new() { HasText = "Fee schedule amount = Amount for one unit × Units" }).First).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Sequestration 2%", Exact = true }).First).ToBeVisibleAsync();
        await Press(math.GetByRole(AriaRole.Button, new() { Name = "Show the short version" }), touch);

        // A glossary term in the math opens by tap or click, never by hover; so does a field's explanation.
        var term = math.GetByRole(AriaRole.Button, new() { Name = "Coinsurance", Exact = true }).First;
        var popover = page.GetByRole(AriaRole.Dialog, new() { Name = "Coinsurance" });
        if (!touch)
        {
            await term.HoverAsync();
            await Expect(popover).ToBeHiddenAsync();
        }

        await Press(term, touch);
        await Expect(popover).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(popover).ToBeHiddenAsync();
        var why = page.GetByRole(AriaRole.Button, new() { Name = "Why am I being asked this?" }).First;
        await Press(why, touch);
        await Expect(why).ToHaveAttributeAsync("aria-expanded", "true");

        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "RESP-02")]
    public async Task Payment_systems_sit_side_by_side_on_a_wide_screen_and_take_turns_on_a_phone(int width)
    {
        // The cane is priced by the equipment fee schedule, the drug by the drug payment limits: two payment systems.
        var page = await PricedAsync(width);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line", Exact = true }).ClickAsync();
        await page.GetByLabel("Line 2 code").FillAsync(Drug);
        await page.GetByLabel("Line 2 date of service").FillAsync("2026-08-01");
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();
        await Expect(page.Locator("app-line-result")).ToHaveCountAsync(2);

        if (width >= 1056)
        {
            var groups = page.Locator("section.group");
            await Expect(groups).ToHaveCountAsync(2);
            var first = (await groups.Nth(0).BoundingBoxAsync())!;
            var second = (await groups.Nth(1).BoundingBoxAsync())!;
            Assert.Equal(first.Y, second.Y, 1);
            Assert.True(second.X >= first.X + first.Width, "The payment systems are not side by side.");
        }
        else
        {
            var groups = page.Locator("details.group");
            await Expect(groups).ToHaveCountAsync(2);
            await Expect(groups.Nth(0)).ToHaveAttributeAsync("open", string.Empty);
            await Expect(groups.Nth(1)).Not.ToHaveAttributeAsync("open", string.Empty);

            // On paper, where nothing opens, both are whole.
            await Expect(groups.Nth(1).Locator("app-line-result")).ToBeHiddenAsync();
            await page.EmulateMediaAsync(new() { Media = Media.Print });
            await Expect(groups.Nth(1).Locator("app-line-result")).ToBeVisibleAsync();
            Assert.True(await groups.EvaluateAllAsync<bool>("all => all.every(g => { const [box, last] = [g.getBoundingClientRect(), g.querySelector('app-line-result').getBoundingClientRect()]; return last.height > 0 && last.bottom <= box.bottom + 1; })"), "A closed fee schedule is not drawn whole on paper.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.PdfAsync(new() { Path = System.IO.Path.Combine(folder, "print-groups.pdf"), Format = "Letter" });
            }

            await page.EmulateMediaAsync(new() { Media = Media.Screen });
            await groups.Nth(1).Locator("> summary").ClickAsync();
            await Expect(groups.Nth(1).Locator("app-line-result")).ToBeVisibleAsync();
        }

        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    [Fact]
    [Trait("Req", "CODE-06")]
    public async Task Coverage_indicator_shows_with_its_source_on_the_worksheet_line_and_in_the_result()
    {
        var page = await OpenAsync(1280, ColorScheme.Light, false);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Drug);
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-08-01");

        var text = $"CMS coverage indicator: {DrugCoverage}. General CMS reference information, not a coverage decision for any patient.";
        const string Source = "Synthetic hcpcs data, Synthetic release, effective 2025-01-01 to 2027-12-31, hcpcs_code.txt row 1";
        var worksheet = page.Locator("p.hint.coverage");
        await Expect(worksheet).ToContainTextAsync(text);
        await Expect(worksheet).ToContainTextAsync(Source);

        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        var result = page.Locator("app-line-result p.coverage");
        await Expect(result).ToContainTextAsync(text);
        await Expect(page.Locator("app-line-result details.badge")).ToContainTextAsync($"Coverage indicator: {Source}");
        await Expect(page.Locator(".coverage app-status.critical")).ToHaveCountAsync(0);
    }

    [Fact]
    [Trait("Req", "CODE-06")]
    [Trait("Req", "DSN-06")]
    public async Task A_not_covered_code_is_marked_critical_on_the_worksheet_line_and_in_the_result()
    {
        var page = await OpenAsync(1280, ColorScheme.Light, false);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Unpriced);
        await page.GetByLabel("Line 1 date of service").FillAsync(Day);

        var text = $"CMS coverage indicator: {NotCoveredLabel}.";
        var worksheet = page.Locator("p.hint.coverage");
        await Expect(worksheet).ToContainTextAsync(text);
        await Expect(worksheet.Locator("app-status.critical")).ToHaveTextAsync("Not covered");

        // The code has no amount, so the status sits where the amounts would be.
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        var result = page.GetByRole(AriaRole.Region, new() { Name = "Estimate", Exact = true }).Locator("p.coverage");
        await Expect(result).ToContainTextAsync(text);
        await Expect(result.Locator("app-status.critical")).ToHaveTextAsync("Not covered");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    // A printed estimate, or its PDF, has what was entered and what it came to, and none of the page's controls.
    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    [Trait("Req", "DSN-05")]
    public async Task A_printed_estimate_has_the_claim_and_the_amounts_and_no_controls(ColorScheme scheme)
    {
        var page = await PricedAsync(charge: "80", scheme: scheme);
        await page.GetByRole(AriaRole.Button, new() { Name = "Show the math" }).ClickAsync();
        var numbers = page.Locator("app-math button.value");
        await Expect(numbers.First).ToBeVisibleAsync();
        await page.EmulateMediaAsync(new() { Media = Media.Print });

        var estimate = page.GetByRole(AriaRole.Region, new() { Name = "Estimate", Exact = true });
        await Expect(estimate.GetByText("Allowed amount", new() { Exact = true }).First).ToBeVisibleAsync();
        await Expect(page.GetByLabel("Line 1 code")).ToBeVisibleAsync();
        await Expect(page.GetByText("Estimates only, not Medicare payments.", new() { Exact = false })).ToBeVisibleAsync();
        foreach (var hidden in (string[])["header", "nav", "button:not(.term, .value, .mono)", ".screen-only", "app-price-panel", "app-to-top", "app-code-search"])
        {
            Assert.Empty(await page.EvaluateAsync<string[]>("s => [...document.querySelectorAll(s)].filter(e => e.getClientRects().length > 0).map(e => e.outerHTML.slice(0, 80))", hidden));
        }

        // What the estimate assumes is said, though it is folded on the screen.
        await Expect(page.GetByText("Assumes 1 unit.", new() { Exact = false }).First).ToBeVisibleAsync();

        // The math that was opened keeps its numbers, though each is a button on the screen.
        await Expect(numbers.First).ToBeVisibleAsync();

        // Always on white, with the segments of who pays drawn.
        Assert.Equal("light", await page.EvaluateAsync<string>("() => getComputedStyle(document.documentElement).colorScheme"));
        Assert.Equal("exact", await page.Locator("app-breakdown-bar .bar").First.EvaluateAsync<string>("e => getComputedStyle(e).printColorAdjust"));
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.PdfAsync(new() { Path = System.IO.Path.Combine(folder, $"print-{scheme}.pdf"), Format = "Letter" });
        }
    }

    [Fact]
    [Trait("Req", "EXP-05")]
    public async Task Copy_calculation_copies_the_math_labels_and_citations()
    {
        var page = await PricedAsync(charge: "80");
        await page.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);

        await page.GetByRole(AriaRole.Button, new() { Name = "Copy calculation" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Calculation copied." })).ToBeVisibleAsync();
        var text = await page.EvaluateAsync<string>("() => navigator.clipboard.readText()");

        Assert.Contains($"Line 1: {Cane} NU, date of service {Day}", text, StringComparison.Ordinal);
        Assert.Contains("Allowed amount: $80.00", text, StringComparison.Ordinal);
        Assert.Contains("No CMS coverage indicator is published for this code.", text, StringComparison.Ordinal);
        Assert.Contains("Assumes 1 unit.", text, StringComparison.Ordinal);
        Assert.Contains("The math", text, StringComparison.Ordinal);
        Assert.Contains("lesser of $100.00 and $80.00 = $80.00", text, StringComparison.Ordinal);
        // Each step names what it works out, since later steps use that name.
        Assert.Contains("   Lesser of the charge and the fee schedule amount = lesser of ", text, StringComparison.Ordinal);
        Assert.Contains("Published amount: $100.00 (Synthetic dmepos data, Synthetic release, effective 2026-01-01 to 2026-06-30, rate_dme.txt row 1)", text, StringComparison.Ordinal);
        Assert.Contains($"CMS Synthetic dmepos data, Synthetic release, rates.zip: https://www.cms.gov/rates.zip (retrieved", text, StringComparison.Ordinal);
        Assert.Contains($"SHA-256 {App.Checksum}", text, StringComparison.Ordinal);
        Assert.Contains("Original Medicare Part B estimate, not a payment decision.", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "API-04")]
    [Trait("Req", "CPT-06")]
    public async Task The_archived_copy_downloads_and_access_is_checked_at_download_time()
    {
        var page = await PricedAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Show the math" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Published amount $100.00", Exact = true }).ClickAsync();
        await page.GetByText("File details and archived copy").ClickAsync();
        var download = page.GetByRole(AriaRole.Button, new() { Name = "Download archived copy" });

        var file = await page.RunAndWaitForDownloadAsync(() => download.ClickAsync());
        Assert.Equal("rates.zip", file.SuggestedFilename);
        await using (var stream = await file.CreateReadStreamAsync())
        using (var copy = new MemoryStream())
        {
            await stream.CopyToAsync(copy, TestContext.Current.CancellationToken);
            Assert.Equal(App.Content, copy.ToArray());
        }

        await web.WithdrawAsync();
        try
        {
            await download.ClickAsync();
            await Expect(page.GetByRole(AriaRole.Alert).Filter(new() { HasText = "Download refused" })).ToBeVisibleAsync();
        }
        finally
        {
            await web.WithdrawAsync(serve: true);
        }
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "RES-04")]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "ENG-11")]
    public async Task Estimate_unavailable_offers_the_reference_date_and_another_date(int width)
    {
        var page = await OpenAsync(width);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Drug);
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-12-10");
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();

        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Estimate unavailable" })).ToBeVisibleAsync();
        await Expect(page.GetByText("Available pricing dates: 2026-07-01 to 2026-09-30").First).ToBeVisibleAsync();
        await Expect(page.GetByText("Includes the Medicare and patient split.")).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Choose another date" }).ClickAsync();
        await Expect(page.GetByLabel("Line 1 date of service")).ToBeFocusedAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Estimate with earlier rates (2026-09-30)" }).ClickAsync();
        var provisional = page.GetByRole(AriaRole.Region, new() { Name = "Estimate with earlier rates" });
        await Expect(provisional).ToContainTextAsync("$10.00");
        await Expect(provisional).ToContainTextAsync("Estimate with earlier rates, as of 2026-09-30");
        await Expect(page.Locator("app-price-panel")).ToContainTextAsync("Estimate with earlier rates");

        // Earlier rates that come to no amount either are no estimate, and the panel does not say so.
        await page.RouteAsync("**/api/v1/price", async route =>
        {
            var answer = await route.FetchAsync();
            var body = System.Text.Json.Nodes.JsonNode.Parse(await answer.TextAsync())!;
            if (body["provisional"] is { } earlier)
            {
                earlier["totals"] = new System.Text.Json.Nodes.JsonArray();
            }

            await route.FulfillAsync(new() { Response = answer, Body = body.ToJsonString() });
        });
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice claim" }).PressAsync("Enter");
        await Expect(page.Locator("app-price-panel")).ToContainTextAsync("No estimate yet");
        await page.UnrouteAsync("**/api/v1/price");
        await page.GetByRole(AriaRole.Button, new() { Name = "Show only the requested date" }).ClickAsync();
        await Expect(provisional).ToBeHiddenAsync();
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    // The cane with NU, $100.00, and the synthetic hospital visit with no setting chosen, which only the OPPS lists.
    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "RES-06")]
    [Trait("Req", "PS-04")]
    [Trait("Req", "WS-07")]
    public async Task A_line_that_cannot_be_priced_leaves_a_partial_total_and_is_named_once(int width)
    {
        var page = await PricedAsync(width);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 2 code").FillAsync(Visit);
        await page.GetByLabel("Line 2 date of service").FillAsync(Day);
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();

        // The estimate that Price asked for is brought into view, with focus on its heading.
        await Expect(page.Locator("#estimate-heading")).ToBeFocusedAsync();
        var allowed = Total(page, "Allowed amount");
        await Expect(allowed.Locator(".amount")).ToHaveTextAsync("$100.00");
        await Expect(allowed).ToContainTextAsync("Subtotal");
        await Expect(allowed).ToContainTextAsync("1 of 2 lines");
        await Expect(page.Locator("app-estimate-set .total").GetByText("Unavailable")).ToHaveCountAsync(0);
        await Expect(page.Locator("app-estimate-set .subtotal")).ToHaveCountAsync(0);

        // The line with no estimate is named once, with the way to its reason; no priced line is left out.
        await Expect(page.GetByText("Not included: line 2")).ToHaveCountAsync(1);
        await Expect(page.GetByRole(AriaRole.List, new() { Name = "Lines not included" })).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Button, new() { Name = "Why line 2 has no estimate" }).ClickAsync();
        var reason = page.Locator("#unpriced-2");
        await Expect(reason).ToBeFocusedAsync();
        // Its focus ring clears the top of the screen, and its next steps stand apart.
        Assert.True((await reason.BoundingBoxAsync())!.Y >= 8, $"The focused heading is clipped at {width} px.");
        var region = page.GetByRole(AriaRole.Region, new() { Name = $"Line 2 {Visit}" });
        await Expect(region).ToContainTextAsync($"The fee schedules Breaking B prices from list {Visit} only for a hospital outpatient department. Choose Hospital outpatient as the place of service to see how it is paid.");
        Assert.True(await region.EvaluateAsync<bool>("""
            section => {
              const boxes = [...section.querySelectorAll("button")].map(b => b.getBoundingClientRect());
              return boxes.length > 0 && boxes.every((a, i) => boxes.slice(i + 1).every(b =>
                b.left - a.right >= 4 || a.left - b.right >= 4 || b.top - a.bottom >= 4 || a.top - b.bottom >= 4));
            }
            """), $"Next steps touch at {width} px.");

        await page.GetByRole(AriaRole.Button, new() { Name = "Change the place of service" }).ClickAsync();
        await Expect(page.Locator("#setting")).ToBeFocusedAsync();

        // The estimate's own Reprice also brings the new estimate into view with focus on its heading.
        await page.GetByLabel("Line 1 units").FillAsync("2");
        await page.Locator("app-results .pending").GetByRole(AriaRole.Button, new() { Name = "Reprice" }).ClickAsync();
        await Expect(page.Locator("#estimate-heading")).ToBeFocusedAsync();
        await Expect(allowed.Locator(".amount")).ToHaveTextAsync("$200.00");
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    // A synthetic typed rate (labeled synthetic): the allowed amount is the rate times one unit.
    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "ENG-13")]
    [Trait("Req", "EXP-09")]
    [Trait("Req", "WS-07")]
    public async Task A_typed_rate_prices_a_separate_labeled_estimate_and_stays_in_the_draft(int width)
    {
        var page = await OpenAsync(width);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Unpriced);
        await page.GetByLabel("Line 1 modifiers, separated by spaces").FillAsync("NU");
        await page.GetByLabel("Line 1 date of service").FillAsync(Day);
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Estimate unavailable" })).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Use your own rate" }).ClickAsync();
        var rate = page.GetByLabel("Line 1 your rate for one unit");
        await Expect(rate).ToBeFocusedAsync();
        // No fee schedule Breaking B prices lists the code, so the person says which payment system the rate is for.
        await rate.FillAsync("12.5");
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();
        await Expect(page.Locator(".line .error").GetByText("Choose the payment system your rate is for.")).ToBeVisibleAsync();

        // A rate for a payment system that does not match the line is refused, and the line says so (ENG-13).
        // A person takes longer than the moment a press at the same spot is held back after the page moved (DSN-09).
        await page.WaitForTimeoutAsync(600);
        await page.GetByLabel("Line 1 payment system for your rate").SelectOptionAsync("physician-fee-schedule");
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();
        await Expect(page.Locator("app-worksheet-page").GetByText("The supplied rate was not used").First).ToBeVisibleAsync();
        await Expect(page.Locator("app-results .unavailable")).ToContainTextAsync("The supplied rate was not used");
        await page.GetByLabel("Line 1 payment system for your rate").SelectOptionAsync("dmepos");
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();

        var supplied = page.GetByRole(AriaRole.Region, new() { Name = "Estimate using your supplied rate" });
        await Expect(supplied.Locator(".total").Filter(new() { HasText = "Allowed amount" }).Locator(".amount").First).ToHaveTextAsync("$12.50");
        await Expect(supplied.GetByText("Your supplied rate").First).ToBeVisibleAsync();
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        await page.ReloadAsync();
        await Expect(page.GetByText("Your claim was restored")).ToBeVisibleAsync();
        await Expect(page.GetByLabel("Line 1 your rate for one unit")).ToHaveValueAsync("12.5");
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove your rate from line 1" }).ClickAsync();
        await Expect(page.GetByLabel("Line 1 your rate for one unit")).ToBeHiddenAsync();
    }

    // With two lines and none priced, the refused rate is said under its line in the estimate too (ENG-13).
    [Fact]
    [Trait("Req", "ENG-13")]
    public async Task A_refused_rate_is_said_under_its_line_when_no_line_is_priced()
    {
        var page = await OpenAsync(1280);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        for (var n = 1; n <= 2; n++)
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
            await page.GetByLabel($"Line {n} code").FillAsync(Unpriced);
            await page.GetByLabel($"Line {n} modifiers, separated by spaces").FillAsync("NU");
            await page.GetByLabel($"Line {n} date of service").FillAsync(Day);
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await page.Locator("app-results").GetByRole(AriaRole.Button, new() { Name = "Use your own rate" }).First.ClickAsync();
        await page.GetByLabel("Line 1 your rate for one unit").FillAsync("12.5");
        await page.GetByLabel("Line 1 payment system for your rate").SelectOptionAsync("physician-fee-schedule");
        await page.WaitForTimeoutAsync(600);
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();
        await Expect(page.Locator("app-results").GetByText("The supplied rate was not used")).ToHaveCountAsync(1);
    }

    [Fact]
    [Trait("Req", "WS-07")]
    [Trait("Req", "ADJ-07")]
    public async Task Removing_a_line_marks_the_unedited_line_whose_amount_changed()
    {
        // None of the deductible paid: the first cane uses all $100.00 of it, so the second's patient share is 20 percent.
        var page = await PricedAsync(lines: 2);
        await Expect(Pays(page, "If none of the deductible is paid")).ToContainTextAsync("Patient pays $120.00");
        await Expect(page.GetByText("amount changed after repricing")).ToBeHiddenAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Remove line 1" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();

        await Expect(Pays(page, "If none of the deductible is paid")).ToContainTextAsync("Patient pays $100.00");
        await Expect(page.GetByText("Line 1: amount changed after repricing")).ToBeVisibleAsync();
    }

    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "DSN-08")]
    public async Task An_entered_deductible_balance_is_said_above_the_amounts_it_reduces()
    {
        // $20.00 left: the patient pays it and 20 percent of the other $60.00, $32.00; Medicare $48.00 less 2 percent.
        var page = await PricedAsync(charge: "80");
        await page.Locator("#deductible-2026").SelectOptionAsync("partlyMet");
        await page.Locator("#remaining-2026").FillAsync("20");
        await page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First.ClickAsync();

        var note = page.GetByRole(AriaRole.Note).Filter(new() { HasText = "Part B deductible for 2026" });
        await Expect(note).ToContainTextAsync("Part B deductible for 2026: $20.00 left, as entered. The lines pay it first, in date order.");
        await Expect(note.GetByRole(AriaRole.Button, new() { Name = "Enter the deductible" })).ToHaveCountAsync(0);
        var pays = page.GetByRole(AriaRole.Region, new() { Name = "Who pays the allowed amount" });
        await Expect(pays).ToContainTextAsync("Medicare pays $47.04");
        await Expect(pays).ToContainTextAsync("Patient pays $32.00");
    }

    [Theory]
    [MemberData(nameof(Screens))]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "RESP-01")]
    [Trait("Req", "DSN-06")]
    public async Task A_result_with_its_math_open_passes_automated_accessibility_checks(int width, ColorScheme scheme)
    {
        var page = await PricedAsync(width, charge: "80", scheme: scheme);
        await page.GetByText("Checks", new() { Exact = true }).ClickAsync();
        await page.GetByText("Charge review", new() { Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Show the math" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Published amount $100.00", Exact = true }).ClickAsync();
        await page.GetByText("File details and archived copy").ClickAsync();
        await Expect(page.GetByText("SHA-256")).ToBeVisibleAsync();

        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    // The cane is $100: a charge below it costs the provider, so it stands out; one above it is ordinary.
    [Theory]
    [InlineData(1280, "80", "−$20.00", true)]
    [InlineData(320, "80", "−$20.00", true)]
    [InlineData(1280, "100", "$0.00", false)]
    [InlineData(1280, "120", "+$20.00", false)]
    [Trait("Req", "CHG-01")]
    public async Task Charge_review_names_the_code_and_marks_a_charge_that_loses_money(int width, string charge, string difference, bool marked)
    {
        var page = await PricedAsync(width, charge: charge);
        await page.GetByText("Charge review", new() { Exact = true }).ClickAsync();
        var table = page.GetByRole(AriaRole.Table, new() { Name = "Charge review by line" });
        await Expect(table.GetByRole(AriaRole.Columnheader, new() { Name = "Difference from fee schedule" })).ToHaveCountAsync(1);
        var row = table.GetByRole(AriaRole.Row).Nth(1);
        await Expect(row.GetByRole(AriaRole.Cell).First).ToHaveTextAsync($"{Cane} NU line 1");
        await Expect(row.GetByRole(AriaRole.Cell).Last).ToHaveTextAsync(difference);
        await Expect(row.Locator(".look")).ToHaveCountAsync(marked ? 1 : 0);
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.Locator("details", new() { Has = table }).ScreenshotAsync(new() { Path = Path.Combine(folder, $"charge-{width}-{charge}.png") });
        }

        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
    }

    // The names of CMS's files are longer than a phone is wide, also where a code has no estimate (RESP-01).
    [Fact]
    [Trait("Req", "RESP-01")]
    [Trait("Req", "CODE-06")]
    public async Task A_long_file_name_does_not_make_a_phone_scroll_sideways()
    {
        var page = await OpenAsync(320);
        await page.RouteAsync("**/api/v1/price", async route =>
        {
            var answer = await route.FetchAsync();
            var body = System.Text.RegularExpressions.Regex.Replace(await answer.TextAsync(), @"""[a-z_]+\.txt""", "\"SYNTHETIC2026_OCT_CODES_WITH_A_LONG_NAME_00000000.txt\"");
            await route.FulfillAsync(new() { Response = answer, Body = body });
        });
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(TestWorld.Unpriced);
        await page.GetByLabel("Line 1 date of service").FillAsync(Day);
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.Locator("app-coverage").First).ToContainTextAsync("A_LONG_NAME");
        Assert.False(await page.OverflowsAsync(), "Scrolls sideways at 320 px.");
    }

    // A charge that is not compared is listed with why, not said to be missing.
    [Fact]
    [Trait("Req", "CHG-01")]
    public async Task Charge_review_says_why_a_charge_was_not_compared()
    {
        var page = await PricedAsync(charge: "0");
        await page.GetByText("Charge review", new() { Exact = true }).ClickAsync();
        var row = page.GetByRole(AriaRole.Table, new() { Name = "Charge review by line" }).GetByRole(AriaRole.Row).Nth(1);
        await Expect(row).ToContainTextAsync($"{Cane} NU line 1");
        await Expect(row).ToContainTextAsync("The charge is zero.");
    }

    // A date without rates of its own still asks for the rental month, which the estimate with earlier rates needs, and the
    // estimate's button goes to that field (ENG-12). The bed is $50.00 a month (synthetic).
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "WS-02")]
    public async Task An_estimate_with_earlier_rates_can_be_given_the_rental_month_it_asks_for(int width)
    {
        var snapshots = web.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForReview);
        try
        {
            var page = await OpenAsync(width);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
            await page.GetByLabel("Line 1 code").FillAsync(TestWorld.Bed);
            await page.GetByLabel("Line 1 modifiers").FillAsync("RR ");
            await page.GetByLabel("Line 1 date of service").FillAsync("2026-08-10");
            await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Estimate with earlier rates (2026-06-30)" }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Enter the rental month" }).First.ClickAsync();
            var month = page.GetByLabel("Line 1 rental month");
            await Expect(month).ToBeFocusedAsync();
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"rental-{width}.png"), FullPage = true });
            }

            await month.SelectOptionAsync("Months 1 to 3");
            await page.GetByRole(AriaRole.Button, new() { Name = "Reprice claim", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Estimate with earlier rates" })).ToContainTextAsync("$50.00");
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // The way from the total to a line without an estimate ends at the reason earlier rates gave it, not only at the date's.
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "RES-04")]
    public async Task A_line_earlier_rates_leave_out_says_why_where_the_total_leads(int width)
    {
        var snapshots = web.Services.GetRequiredService<Snapshots>();
        var codes = TestWorld.ForReview.Codes;
        snapshots.Use(TestWorld.ForReview with { Codes = codes with { Releases = [codes.Releases[0] with { Serves = [TestWorld.Span("2026-01-01", "2026-07-01")] }] } });
        try
        {
            var page = await OpenAsync(width);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            foreach (var (line, code, modifier) in new[] { (1, TestWorld.Cane, "NU "), (2, "Z9999", "") })
            {
                await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
                await page.GetByLabel($"Line {line} code").FillAsync(code);
                await page.GetByLabel($"Line {line} modifiers").FillAsync(modifier);
                await page.GetByLabel($"Line {line} date of service").FillAsync("2026-08-10");
            }

            await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Estimate with earlier rates (2026-06-30)" }).ClickAsync();
            var earlier = page.GetByRole(AriaRole.Region, new() { Name = "Estimate with earlier rates" });
            await earlier.GetByRole(AriaRole.Button, new() { Name = "Why line 2 has no estimate" }).ClickAsync();
            var card = earlier.GetByRole(AriaRole.Region, new() { Name = "Line 2 Z9999" });
            await Expect(card.GetByRole(AriaRole.Heading)).ToBeFocusedAsync();
            await Expect(card).ToContainTextAsync("Z9999 is not in the code set for 2026-06-30, the latest one loaded before the date of service.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"noearlier-{width}.png") });
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"noearlier-{width}-full.png"), FullPage = true });
            }
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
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

    private static ILocator Pays(IPage page, string scenario) => page.GetByRole(AriaRole.Figure).Filter(new() { HasText = scenario }).First;

    private static ILocator Total(IPage page, string amount) => page.Locator("app-estimate-set .total").Filter(new() { HasText = amount }).First;

    private static async Task Press(ILocator target, bool touch)
    {
        if (touch)
        {
            await target.TapAsync();
        }
        else
        {
            await target.ClickAsync();
        }
    }

    // A line that only lacks a modifier says so first and is put right in one press, alone or among priced lines; what CMS
    // says of coverage is left out where it says nothing (RES-04).
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [Trait("Req", "RES-04")]
    public async Task A_missing_modifier_is_added_and_priced_in_one_press(int lines)
    {
        var page = await OpenAsync();
        for (var n = 1; n <= lines; n++)
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
            await page.GetByLabel($"Line {n} code").FillAsync(Cane);
            await page.GetByLabel($"Line {n} date of service").FillAsync(Day);
            if (n < lines)
            {
                await page.GetByLabel($"Line {n} modifiers, separated by spaces").FillAsync("NU");
            }
        }

        await page.Locator("#price").ClickAsync();
        var estimate = page.GetByRole(AriaRole.Region, new() { Name = "Estimate", Exact = true });
        var fix = estimate.GetByRole(AriaRole.Button, new() { Name = lines == 1 ? "Add NU and reprice" : "Add NU to line 2 and reprice" });
        await Expect(fix).ToBeVisibleAsync();
        await fix.ClickAsync();
        await Expect(page.GetByLabel($"Line {lines} modifiers, separated by spaces")).ToHaveValueAsync("NU");
        await Expect(estimate.GetByText("Estimate unavailable")).ToHaveCountAsync(0);
        await Expect(estimate.Locator("app-line-result")).ToHaveCountAsync(lines);
        await Expect(fix).ToHaveCountAsync(0);
    }

    private async Task<IPage> OpenAsync(int width = 1280, ColorScheme scheme = ColorScheme.Light, bool touch = false)
    {
        var page = await web.OpenAsync(width, scheme, identity: $"results-{Guid.NewGuid():N}", touch: touch);
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim" })).ToBeVisibleAsync();
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        return page;
    }

    /// <summary>Lines of the cane with NU on <see cref="Day"/> in state XX, each with the charge, priced.</summary>
    private async Task<IPage> PricedAsync(int width = 1280, string? charge = null, int lines = 1, ColorScheme scheme = ColorScheme.Light, bool touch = false)
    {
        var page = await OpenAsync(width, scheme, touch);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        for (var n = 1; n <= lines; n++)
        {
            var add = page.GetByRole(AriaRole.Button, new() { Name = "Add a line" });
            await add.First.ClickAsync();
            await page.GetByLabel($"Line {n} code").FillAsync(Cane);
            await page.GetByLabel($"Line {n} modifiers, separated by spaces").FillAsync("NU");
            await page.GetByLabel($"Line {n} date of service").FillAsync(Day);
            if (charge is not null)
            {
                await page.GetByLabel($"Line {n} charge").FillAsync(charge);
            }
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First).ToBeVisibleAsync();
        return page;
    }

    // Two units of the preventive drug are $100.00, all of it Medicare's; the other drug's $10.00 has 20 percent and the
    // deductible. The sentence stands on the card where every line qualifies, else on the line that does, and only once.
    [Theory]
    [InlineData(320, ColorScheme.Dark)]
    [InlineData(375, ColorScheme.Light)]
    [InlineData(768, ColorScheme.Light)]
    [InlineData(1280, ColorScheme.Light)]
    [Trait("Req", "ADJ-06")]
    [Trait("Req", "RES-06")]
    public async Task A_service_without_a_deductible_or_coinsurance_says_the_patient_pays_nothing(int width, ColorScheme scheme)
    {
        const string Nothing = "No deductible or coinsurance applies, so the patient pays nothing.";
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForNoCostSharing);
        try
        {
            var page = await OpenAsync(width, scheme);
            await AddAsync(1, OutpatientDrug, "2");
            await page.Locator("#price").ClickAsync();
            var said = page.Locator("app-estimate-set").GetByText(Nothing);
            await Expect(said).ToBeVisibleAsync();
            await Expect(said).ToHaveCountAsync(1);
            await Expect(page.Locator("app-line-result").GetByText(Nothing)).ToHaveCountAsync(0);
            await Expect(page.Locator("app-estimate-set").GetByRole(AriaRole.Button, new() { Name = "Enter the deductible" })).ToHaveCountAsync(0);
            await LookAsync("free");

            // What is entered as paid of the deductible changes nothing here, so the card does not say the line pays it.
            await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("notMet");
            await page.Locator("#price").ClickAsync();
            await Expect(said).ToHaveCountAsync(1);
            await Expect(page.Locator("app-estimate-set").GetByText("as entered")).ToHaveCountAsync(0);
            await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("unknown");

            await AddAsync(2, Drug, "1");
            await page.Locator("#price").ClickAsync();
            var lines = page.Locator("app-line-result");
            await Expect(lines).ToHaveCountAsync(2);
            await Expect(said).ToHaveCountAsync(1);
            await Expect(lines.Nth(0)).ToContainTextAsync(Nothing);
            await Expect(lines.Nth(1)).Not.ToContainTextAsync(Nothing);
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            Assert.Empty(await page.ViolationsAsync());
            await LookAsync("free-mixed");

            async Task AddAsync(int line, string code, string units)
            {
                await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
                await page.GetByLabel($"Line {line} code").FillAsync(code);
                await page.GetByLabel($"Line {line} units").FillAsync(units);
                await page.GetByLabel($"Line {line} date of service").FillAsync("2026-08-01");
            }

            async Task LookAsync(string name)
            {
                if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
                {
                    await page.Locator("app-estimate-set").ScreenshotAsync(new() { Path = Path.Combine(folder, $"{name}-{width}.png") });
                }
            }
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // The visit is paid to both, $100 to the hospital and $60 to the clinician; the drug and the therapy, which comes from
    // the physician fee schedule, are the hospital's: $100 + $50 + $30. Each claim has its own total, in the panel and with
    // the estimate, its own lines, and no sum of the two anywhere.
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "PS-04")]
    [Trait("Req", "WS-09")]
    [Trait("Req", "RES-06")]
    public async Task The_hospitals_and_the_clinicians_claims_each_have_a_total_and_their_lines(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForPayees);
        try
        {
            var page = await OpenAsync(width);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            foreach (var (code, line) in new[] { (Visit, 1), (TestWorld.OutpatientDrug, 2), (TestWorld.Therapy, 3) })
            {
                await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
                await page.GetByLabel($"Line {line} code").FillAsync(code);
                await page.GetByLabel($"Line {line} date of service").FillAsync(Day);
            }

            await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
            await page.Locator("#worksheet-ccn").FillAsync(TestWorld.GeneralCcn);
            await page.Locator("#price").ClickAsync();

            // The deductible is not known, so who pays is not one amount: the panel has the totals alone.
            var panel = page.GetByRole(AriaRole.Complementary, new() { Name = "Claim summary" });
            await Expect(panel).ToContainTextAsync(new System.Text.RegularExpressions.Regex(@"Hospital’s claim\s*\$180\.00\s*Clinician’s claim\s*\$60\.00"));
            var hospital = page.GetByRole(AriaRole.Region, new() { Name = "Hospital’s claim" });
            var clinician = page.GetByRole(AriaRole.Region, new() { Name = "Clinician’s claim" });
            await Expect(hospital).ToContainTextAsync("$180.00");
            await Expect(clinician).ToContainTextAsync("$60.00");
            var results = page.Locator("app-estimate-set");
            await Expect(results).ToContainTextAsync("The hospital and the clinician each bill Medicare for their own part and are paid separately, so these totals are not added together. A line that is paid to both is on both claims.");
            await Expect(results).Not.ToContainTextAsync("$240.00");
            await Expect(results).Not.ToContainTextAsync("Estimated total");

            var lines = results.Locator(".on-claim");
            await Expect(lines).ToHaveCountAsync(2);
            var listed = page.GetByRole(AriaRole.Table, new() { Name = "Hospital’s claim, line by line" }).GetByRole(AriaRole.Row);
            await Expect(listed).ToHaveCountAsync(5);
            await Expect(listed.Filter(new() { HasText = TestWorld.Therapy })).ToContainTextAsync("Physician fee schedule");
            await Expect(listed.Filter(new() { HasText = TestWorld.Therapy })).ToContainTextAsync("$30.00");
            await Expect(listed.Last).ToContainTextAsync("$180.00");
            await Expect(page.GetByRole(AriaRole.Table, new() { Name = "Clinician’s claim, line by line" }).GetByRole(AriaRole.Row)).ToHaveCountAsync(3);
            await Expect(lines.Nth(0).Locator(".group")).ToHaveCountAsync(2);
            await Expect(lines.Nth(0)).ToContainTextAsync("Paid to the hospital");
            await Expect(lines.Nth(1)).Not.ToContainTextAsync("Paid to the hospital");

            // A code opens the fee schedule its line is folded in, and leads to it.
            var therapy = lines.Nth(0).Locator(".group").Filter(new() { HasText = "Physician fee schedule" });
            await Expect(therapy).Not.ToHaveAttributeAsync("open", string.Empty);
            await listed.GetByRole(AriaRole.Button, new() { Name = $"{TestWorld.Therapy} details of line 3" }).ClickAsync();
            await Expect(therapy).ToHaveAttributeAsync("open", string.Empty);
            await Expect(therapy.GetByRole(AriaRole.Heading, new() { Name = $"Line 3 {TestWorld.Therapy}" })).ToBeFocusedAsync();
            await Expect(therapy.GetByRole(AriaRole.Heading, new() { Name = $"Line 3 {TestWorld.Therapy}" })).ToBeInViewportAsync();
            await Expect(therapy.GetByText("Medicare uses the physician fee schedule to price this service for hospitals too. The hospital bills it and is paid this amount; the clinician is not.")).ToBeVisibleAsync();
            await Expect(results).Not.ToContainTextAsync("The amount for each answer");
            await Expect(lines.Nth(1).Locator("app-line-result")).ToHaveCountAsync(1);
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"payees-{width}.png"), FullPage = true });
                foreach (var format in new[] { "A4", "Letter" })
                {
                    await page.PdfAsync(new() { Path = Path.Combine(folder, $"payees-{width}-{format}.pdf"), Format = format });
                }
            }
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // The list says in a few words why a line has no amount, with the worksheet's mark where Medicare does not cover the code or
    // the person can do something about it; the note beside the total says the same (CODE-06, RES-04).
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [InlineData(768)]
    [InlineData(1280)]
    [Trait("Req", "CODE-06")]
    [Trait("Req", "RES-04")]
    [Trait("Req", "RESP-01")]
    public async Task The_list_says_why_a_line_has_no_amount(int width)
    {
        var page = await OpenAsync(width);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        (string Code, string Day, string Modifier, string Says, string? Mark)[] lines =
        [
            (Cane, Day, "NU", "$100.00", null),
            (Unpriced, Day, "NU", "Not covered", "critical"),
            (Cane, Day, "", "Needs a modifier", "caution"),
            (Cane, "2019-05-01", "NU", "Prices not loaded", null),
        ];
        for (var i = 0; i < lines.Length; i++)
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
            await page.GetByLabel($"Line {i + 1} code").FillAsync(lines[i].Code);
            await page.GetByLabel($"Line {i + 1} date of service").FillAsync(lines[i].Day);
            if (lines[i].Modifier != "")
            {
                await page.GetByLabel($"Line {i + 1} modifiers", new() { Exact = false }).FillAsync(lines[i].Modifier);
            }
        }

        await page.Locator("#price").ClickAsync();
        var table = page.GetByRole(AriaRole.Table, new() { Name = "The claim, line by line" });
        var amounts = table.Locator("tbody td.amount");
        await Expect(amounts).ToHaveCountAsync(lines.Length);
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.Locator("app-claim-lines").ScreenshotAsync(new() { Path = Path.Combine(folder, $"why-{width}.png") });
            await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
            await page.Locator("app-results").ScreenshotAsync(new() { Path = Path.Combine(folder, $"why-{width}-dark.png") });
        }

        await Expect(amounts).ToHaveTextAsync([.. lines.Select(l => l.Says)]);
        for (var i = 0; i < lines.Length; i++)
        {
            await Expect(amounts.Nth(i).Locator("app-status")).ToHaveCountAsync(lines[i].Mark is null ? 0 : 1);
            if (lines[i].Mark is { } mark)
            {
                await Expect(amounts.Nth(i).Locator("app-status")).ToHaveClassAsync(new Regex($@"\b{mark}\b"));
            }
        }

        await Expect(page.Locator("app-price-panel")).ToContainTextAsync(
            "Without line 2: not covered. Without line 3: needs a modifier. Without line 4: prices not loaded");
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");

        // The longest reasons there are take two lines on a phone too, and stay in their column.
        foreach (var longest in new[] { "Check\u00a0place of\u00a0service", "Check\u00a0the assignment", "Needs\u00a0the patient\u00a0count", "Needs\u00a0the rental\u00a0month" })
        {
            var fits = await amounts.Nth(2).EvaluateAsync<string>("""
                (cell, text) => {
                  const status = cell.querySelector('app-status');
                  const words = [...status.childNodes].find((n) => n.textContent.trim().startsWith('Needs') || n.textContent.trim().startsWith('Check'));
                  words.textContent = text;
                  const [a, b, code] = [cell.getBoundingClientRect(), status.getBoundingClientRect(), cell.parentElement.querySelector('button').getBoundingClientRect()];
                  const lines = Math.round(b.height / parseFloat(getComputedStyle(status).lineHeight));
                  return lines <= 2 && b.left >= code.right && b.right <= a.right + 1 && status.scrollWidth <= status.clientWidth + 1
                    ? 'fits' : `${lines} lines, cell ${a.left} to ${a.right}, words ${b.left} to ${b.right}, code to ${code.right}`;
                }
                """, longest);
            if (Environment.GetEnvironmentVariable("LOOK") is { } place)
            {
                await page.Locator("app-claim-lines").ScreenshotAsync(new() { Path = Path.Combine(place, $"longest-{width}-{longest.Length}{longest[0]}.png") });
            }

            Assert.Equal("fits", fits);
        }
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    // A claim of many lines lists the first ten, with the total of all, and the rest when asked; paper has every one. A line
    // with no estimate is in the list too, and its code leads to the reason.
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "RES-06")]
    [Trait("Req", "RESP-01")]
    public async Task A_long_claim_is_listed_line_by_line(int width)
    {
        var page = await OpenAsync(width);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        for (var line = 1; line <= 12; line++)
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
            await page.GetByLabel($"Line {line} code").FillAsync(line == 12 ? Unpriced : Cane);
            await page.GetByLabel($"Line {line} date of service").FillAsync(Day);
            if (line < 12)
            {
                await page.GetByLabel($"Line {line} modifiers", new() { Exact = false }).FillAsync("NU");
            }
        }

        await page.Locator("#price").ClickAsync();
        var table = page.GetByRole(AriaRole.Table, new() { Name = "The claim, line by line" });
        var rows = table.Locator("tbody").GetByRole(AriaRole.Row);
        await Expect(rows).ToHaveCountAsync(10);
        await Expect(rows.First).ToContainTextAsync("$100.00");
        await Expect(table.Locator("tfoot")).ToHaveTextAsync(new Regex(@"^\s*Total of 11 of 12 lines\s*\$1,100\.00\s*$"));
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.Locator("app-claim-lines").ScreenshotAsync(new() { Path = Path.Combine(folder, $"long-{width}.png") });
            await page.PdfAsync(new() { Path = Path.Combine(folder, $"long-{width}.pdf"), Format = "Letter" });
        }

        await page.EmulateMediaAsync(new() { Media = Media.Print });
        await Expect(rows).ToHaveCountAsync(12);
        await Expect(rows.First).ToContainTextAsync(Cane);
        // One total for the list, not one at the foot of each sheet.
        await Expect(table.Locator("tfoot")).ToHaveCSSAsync("display", "table-row-group");
        await page.EmulateMediaAsync(new() { Media = Media.Screen });
        var toggle = page.Locator("app-claim-lines button.more");
        await toggle.ClickAsync();
        await Expect(rows).ToHaveCountAsync(12);
        // CMS's file says Medicare does not cover it, so the list and the panel say that, in the line's own words and mark.
        await Expect(rows.Last.Locator("app-status.critical")).ToHaveTextAsync("Not covered");
        await Expect(rows.Last).Not.ToContainTextAsync("No estimate");
        Assert.Equal(1, await rows.Last.Locator("app-status span").EvaluateAsync<int>("e => { const r = document.createRange(); r.selectNodeContents(e); return new Set([...r.getClientRects()].map(b => Math.round(b.top))).size; }"));
        await Expect(page.Locator("app-price-panel")).ToContainTextAsync("Without line 12: not covered");
        await Expect(toggle).ToHaveTextAsync("Show the first 10");
        // Closing the list leaves its reader at its end, not where the page used to be.
        await toggle.ClickAsync();
        await Expect(rows).ToHaveCountAsync(10);
        await Expect(toggle).ToBeInViewportAsync();
        // A press within half a second of the page moving counts as the end of a double click and does nothing (DSN-09).
        await page.WaitForTimeoutAsync(600);
        await toggle.ClickAsync();
        await Expect(rows).ToHaveCountAsync(12);
        await rows.Last.GetByRole(AriaRole.Button).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = $"Line 12 {Unpriced}" })).ToBeFocusedAsync();
        // A line's own heading is not left against the window's edge.
        await page.WaitForTimeoutAsync(600);
        await rows.First.GetByRole(AriaRole.Button).ClickAsync();
        var heading = page.Locator("app-line-result h3").First;
        await Expect(heading).ToBeFocusedAsync();
        await page.WaitForTimeoutAsync(700);
        Assert.InRange(await heading.EvaluateAsync<double>("e => e.getBoundingClientRect().top"), 8, 200);
    }

    // A claim that is not assigned (Claims Processing Manual, chapter 1, 30.3.12): of a $60 rate the provider is allowed 95
    // percent, $57. Medicare pays 80 percent of it less 2 percent, $44.69, and the patient owes the rest of the limiting
    // charge, 115 percent of $57: $65.55 less $44.69. The total says both, and why they are more than $57.
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "ADJ-02")]
    [Trait("Req", "WS-09")]
    public async Task A_claim_that_is_not_assigned_says_what_the_patient_owes(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForQualifyingStatus with
        {
            Policy = new Policy([.. TestWorld.Snapshot.Policy.Parameters, .. Policy.BuiltIn.Parameters.Where(p => p.Name is "pfs-limiting-charge" or "pfs-nonparticipating")]),
        });
        try
        {
            var page = await OpenAsync(width);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
            await page.GetByLabel("Line 1 code").FillAsync(TestWorld.PhysicianService);
            await page.GetByLabel("Line 1 date of service").FillAsync(Day);
            await page.Locator("#setting").SelectOptionAsync("nonFacility");
            await page.Locator("#deductible-2026").SelectOptionAsync("met");
            await page.Locator("#participation").SelectOptionAsync("nonAssigned");
            await page.Locator("#qp-status").SelectOptionAsync("notQp");
            await page.Locator("#price").ClickAsync();

            var total = page.Locator("app-claim-totals .claim");
            await Expect(total).ToContainTextAsync("$57.00");
            await Expect(total.Locator("dl > div")).ToHaveTextAsync([new Regex(@"Medicare pays\s*\$44\.69"), new Regex(@"Patient pays\s*\$20\.86")]);
            await Expect(total).ToContainTextAsync("The claim is not assigned, so the patient can owe more than Medicare allows.");
            await Expect(total).Not.ToContainTextAsync("not certain");
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.Locator("app-estimate-set").ScreenshotAsync(new() { Path = Path.Combine(folder, $"unassigned-{width}.png") });
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"unassigned-page-{width}.png"), FullPage = true });
            }

            // A charge under the rate is what Medicare allows, and the two shares add up to it, so nothing is said of more:
            // $40.00 is 80 percent less the 2 percent cut, $31.36, and the rest, $8.64.
            await page.GetByLabel("Line 1 charge").FillAsync("40");
            await page.Locator("#price").ClickAsync();
            await Expect(total).ToContainTextAsync("$40.00");
            await Expect(total.Locator("dl > div")).ToHaveTextAsync([new Regex(@"Medicare pays\s*\$31\.36"), new Regex(@"Patient pays\s*\$8\.64")]);
            await Expect(total).Not.ToContainTextAsync("more than Medicare allows");
            await Expect(page.Locator("app-price-panel")).Not.ToContainTextAsync("more than Medicare allows");
            await page.GetByLabel("Line 1 charge").FillAsync("");

            // Equipment is priced as assigned, so its federal cut has a row: 2 percent of $80.00.
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
            await page.GetByLabel("Line 2 code").FillAsync(Cane);
            await page.GetByLabel("Line 2 modifiers", new() { Exact = false }).FillAsync("NU");
            await page.Locator("#price").ClickAsync();
            await Expect(total.Locator("dl > div")).ToHaveTextAsync([new Regex(@"Medicare pays\s*\$123\.09"), new Regex(@"Federal cut\s*\$1\.60"), new Regex(@"Patient pays\s*\$40\.86")]);
            await Expect(page.Locator("app-estimate-set")).ToContainTextAsync("The patient does not pay it; the provider receives that much less.");
            await Expect(page.Locator("app-estimate-set")).Not.ToContainTextAsync("so the patient bears it");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // Of a visit at a hospital, one unit is too many on the clinician's claim and not on the hospital's: the denial says whose
    // it is, since the hospital's part of the same line is paid.
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "ENG-10")]
    [Trait("Req", "PS-04")]
    public async Task A_denial_on_one_claim_of_a_line_says_whose_payment_it_is(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForPayeesWithLimit);
        try
        {
            var page = await OpenAsync(width);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
            await page.GetByLabel("Line 1 code").FillAsync(Visit);
            await page.GetByLabel("Line 1 date of service").FillAsync(Day);
            await page.GetByLabel("Line 1 units").FillAsync("2");
            await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
            await page.Locator("#worksheet-ccn").FillAsync(TestWorld.GeneralCcn);

            // The line says so before the claim is priced, beside the rate of the part that is paid.
            var line = page.Locator(".line").First;
            await Expect(line.Locator(".denial")).ToContainTextAsync("Medicare pays the clinician nothing for this line. Medically unlikely edit: 2 units");
            await Expect(line.GetByText("paid to the hospital").First).ToBeVisibleAsync();
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } before)
            {
                foreach (var scheme in new[] { ColorScheme.Dark, ColorScheme.Light })
                {
                    await page.EmulateMediaAsync(new() { ColorScheme = scheme });
                    await page.WaitForTimeoutAsync(500);
                    await line.ScreenshotAsync(new() { Path = Path.Combine(before, $"line-part-denied-{width}-{scheme}.png") });
                }
            }

            await page.Locator("#price").ClickAsync();

            var claims = page.Locator("app-estimate-set .on-claim");
            await Expect(claims.Nth(1).Locator(".denial").First).ToContainTextAsync("Medicare pays the clinician nothing for this line. Medically unlikely edit: 2 units");
            await Expect(claims.Nth(0).Locator(".denial")).ToHaveCountAsync(0);
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.Locator("app-estimate-set").ScreenshotAsync(new() { Path = Path.Combine(folder, $"one-claim-denied-{width}.png") });
            }
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // Of a test the physician fee schedule pays both sides for, each claim has its part and says which: the test itself,
    // $90, to the hospital, and reading its results, $60, to the clinician. The line names both rates, and two dates
    // compare each part with itself.
    [Theory]
    [InlineData(320)]
    [InlineData(1280)]
    [Trait("Req", "PS-04")]
    [Trait("Req", "WS-08")]
    [Trait("Req", "EXP-07")]
    [Trait("Req", "DSN-05")]
    public async Task A_test_is_the_hospitals_and_reading_it_the_clinicians(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForPayees);
        try
        {
            var page = await OpenAsync(width);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
            await page.GetByLabel("Line 1 code").FillAsync(TestWorld.Mammogram);
            await page.GetByLabel("Line 1 date of service").FillAsync(Day);
            await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
            await page.Locator("#worksheet-ccn").FillAsync(TestWorld.GeneralCcn);
            await Expect(page.Locator(".line").First).ToContainTextAsync(new System.Text.RegularExpressions.Regex(@"paid to the hospital[\s\S]*\$90\.00|\$90\.00[\s\S]*paid to the hospital"));
            await Expect(page.Locator(".line").First).ToContainTextAsync("paid to the clinician");
            await page.Locator("#price").ClickAsync();

            var results = page.Locator("app-estimate-set");
            var claims = results.Locator(".on-claim");
            await Expect(claims).ToHaveCountAsync(2);
            await Expect(claims.Nth(0)).ToContainTextAsync("$90.00");
            await Expect(claims.Nth(1)).ToContainTextAsync("$60.00");
            await Expect(claims.Nth(0).GetByRole(AriaRole.Table).GetByRole(AriaRole.Row).Nth(1)).ToContainTextAsync("The test itself");
            await Expect(claims.Nth(1).GetByRole(AriaRole.Table).GetByRole(AriaRole.Row).Nth(1)).ToContainTextAsync("Reading the results");
            await Expect(results).Not.ToContainTextAsync("$150.00");
            await Expect(results).Not.ToContainTextAsync("the clinician is not");
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");

            await page.GetByText("Compare dates", new() { Exact = true }).ClickAsync();
            await page.GetByLabel("First date").FillAsync(Day);
            await page.GetByLabel("Second date").FillAsync("2026-08-01");
            await page.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();
            var table = page.GetByRole(AriaRole.Table, new() { Name = "Allowed amount on both dates" });
            await Expect(table.GetByRole(AriaRole.Row).Filter(new() { HasText = "paid to the hospital" })).ToContainTextAsync("$90.00");
            await Expect(table.GetByRole(AriaRole.Row).Filter(new() { HasText = "paid to the clinician" })).ToContainTextAsync("$60.00");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"parts-{width}.png"), FullPage = true });
                await page.PdfAsync(new() { Path = Path.Combine(folder, $"parts-{width}.pdf"), Format = "Letter" });
            }
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // The patient has one deductible, which the hospital's claim draws on first: nothing is left to the clinician's, and that
    // number leads to the step of the hospital's math it came from. The fee schedule it is in is folded, and opens.
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "EXP-10")]
    [Trait("Req", "PS-04")]
    public async Task What_the_hospitals_claim_leaves_of_the_deductible_leads_to_its_step(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForPayees);
        try
        {
            var page = await OpenAsync(width);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            foreach (var (code, line) in new[] { (Visit, 1), (TestWorld.Mammogram, 2) })
            {
                await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
                await page.GetByLabel($"Line {line} code").FillAsync(code);
                await page.GetByLabel($"Line {line} date of service").FillAsync(Day);
            }

            await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
            await page.Locator("#worksheet-ccn").FillAsync(TestWorld.GeneralCcn);
            await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("notMet");
            await page.Locator("#price").ClickAsync();

            var claims = page.Locator("app-estimate-set .on-claim");
            var folded = claims.Nth(0).Locator("details.group").Filter(new() { HasText = "Physician fee schedule" });
            await Expect(folded).Not.ToHaveAttributeAsync("open", "");
            var clinician = claims.Nth(1).Locator("app-line-result").First;
            await clinician.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("math", RegexOptions.IgnoreCase) }).First.ClickAsync();
            await clinician.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Show every step") }).ClickAsync();
            var numbers = clinician.Locator("app-math .steps button.value[aria-expanded]");
            await Expect(numbers.First).ToBeVisibleAsync();
            var go = clinician.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Go to step \\d+ of line 2 on the hospital’s claim$") });
            for (var i = 0; i < await numbers.CountAsync() && await go.CountAsync() == 0; i++)
            {
                await numbers.Nth(i).ClickAsync();
                await Expect(numbers.Nth(i)).ToHaveAttributeAsync("aria-expanded", "true");
            }

            await go.ClickAsync();
            await Expect(folded).ToHaveAttributeAsync("open", "");
            await Expect(folded.Locator("app-math li:focus")).ToBeInViewportAsync();
            await Expect(page.Locator("app-estimate-set")).ToContainTextAsync("Assumes Medicare applies the deductible to the hospital's claim before anyone else's.");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // The hospital's claim has two lines and the clinician's one. Side by side their lists are as high as each other, so what
    // is under them starts level; on a phone each keeps its own height. The panel says who pays each claim, as its card does.
    [Theory]
    [InlineData(320, ColorScheme.Light)]
    [InlineData(375, ColorScheme.Dark)]
    [InlineData(768, ColorScheme.Light)]
    [InlineData(1280, ColorScheme.Light)]
    [InlineData(1280, ColorScheme.Dark)]
    [Trait("Req", "PS-04")]
    [Trait("Req", "WS-09")]
    [Trait("Req", "RESP-02")]
    public async Task Two_claims_side_by_side_start_level_and_the_panel_says_who_pays_each(int width, ColorScheme scheme)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForPayees);
        try
        {
            var page = await OpenAsync(width, scheme);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            foreach (var (code, line) in new[] { (Visit, 1), (TestWorld.OutpatientDrug, 2) })
            {
                await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
                await page.GetByLabel($"Line {line} code").FillAsync(code);
                await page.GetByLabel($"Line {line} date of service").FillAsync(Day);
            }

            await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
            await page.Locator("#worksheet-ccn").FillAsync(TestWorld.GeneralCcn);
            await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("met");
            await page.Locator("#price").ClickAsync();

            var results = page.Locator("app-estimate-set");
            var shares = page.Locator("app-claim-totals dl");
            await Expect(shares).ToHaveCountAsync(2);
            var split = page.GetByRole(AriaRole.Complementary, new() { Name = "Claim summary" }).Locator("dl");
            await Expect(split).ToHaveCountAsync(2);
            for (var claim = 0; claim < 2; claim++)
            {
                foreach (var name in new[] { "Medicare pays", "Federal cut", "Patient pays" })
                {
                    var paid = await shares.Nth(claim).Locator("div").Filter(new() { HasText = name }).Locator("dd").InnerTextAsync();
                    Assert.Contains("$", paid, StringComparison.Ordinal);
                    await Expect(split.Nth(claim).Locator("div").Filter(new() { HasText = name }).Locator("dd")).ToHaveTextAsync(paid);
                }
            }

            // Along the bottom of a narrow window the panel keeps to the two totals.
            await Expect(split.First).ToBeVisibleAsync(new() { Visible = width >= 1056 });

            var lists = results.Locator("app-claim-lines");
            var (first, second) = ((await lists.Nth(0).BoundingBoxAsync())!, (await lists.Nth(1).BoundingBoxAsync())!);
            var under = results.Locator(".on-claim .group");
            await Expect(under).ToHaveCountAsync(2);
            var (left, right) = ((await under.Nth(0).BoundingBoxAsync())!, (await under.Nth(1).BoundingBoxAsync())!);
            if (width >= 1280)
            {
                Assert.Equal(first.Y, second.Y, 1f);
                Assert.Equal(first.Height, second.Height, 1f);
                Assert.Equal(left.Y, right.Y, 1f);
                Assert.True(first.X < second.X);
            }
            else
            {
                Assert.True(second.Height < first.Height, "The shorter list keeps its own height.");
            }

            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"level-{width}-{scheme}.png"), FullPage = true });
            }
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // Three claims beside the lines: the hospital's, the clinician's and an equipment supplier's. In a low window the panel
    // keeps to the totals and what they leave out, so its buttons never leave the window.
    [Theory]
    [InlineData(1056, 600, false)]
    [InlineData(1366, 657, false)]
    [InlineData(1920, 945, true)]
    [Trait("Req", "PS-04")]
    [Trait("Req", "WS-09")]
    public async Task With_three_claims_the_panel_keeps_its_buttons_in_the_window(int width, int height, bool split)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForThreePayees);
        try
        {
            var page = await OpenAsync(width);
            await page.SetViewportSizeAsync(width, height);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            foreach (var (code, line) in new[] { (Visit, 1), (Cane, 2), (Unpriced, 3) })
            {
                await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
                await page.GetByLabel($"Line {line} code").FillAsync(code);
                await page.GetByLabel($"Line {line} date of service").FillAsync(Day);
            }

            await page.GetByLabel("Line 2 modifiers").First.FillAsync("NU ");

            await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
            await page.Locator("#worksheet-ccn").FillAsync(TestWorld.GeneralCcn);
            await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("met");
            await page.Locator("#price").ClickAsync();
            var panel = page.GetByRole(AriaRole.Complementary, new() { Name = "Claim summary" });
            await Expect(panel.Locator(".fade")).ToHaveCountAsync(3);
            await Expect(panel).ToContainTextAsync("Without line 3: ");
            await Expect(panel.Locator("dl").First).ToBeVisibleAsync(new() { Visible = split });
            await Expect(panel.GetByText("DMEPOS supplier’s claim")).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "DMEPOS supplier’s claim" })).ToContainTextAsync("Priced from the DMEPOS fee schedule.");
            await Expect(page.Locator("app-claim-totals")).ToContainTextAsync("The hospital, the clinician and the DMEPOS supplier each bill Medicare for their own part and are paid separately, so these totals are not added together.");

            // As while changing the first line: the panel has moved to the top of the window.
            await page.GetByLabel("Line 1 code").EvaluateAsync("e => window.scrollTo(0, e.getBoundingClientRect().top + scrollY - 8)");
            await Expect(page.Locator("#price")).ToBeInViewportAsync(new() { Ratio = 1 });
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"three-{width}.png") });
            }
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // Along the bottom of a narrow window the panel stays low with several claims, and what the keyboard moves to is never
    // under it, going forward or back (WCAG 2.4.11).
    [Theory]
    [InlineData(1024, 768)]
    [InlineData(768, 1024)]
    [InlineData(375, 667)]
    [Trait("Req", "DSN-07")]
    [Trait("Req", "WS-09")]
    public async Task With_three_claims_the_panel_along_the_bottom_hides_no_focused_control(int width, int height)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForThreePayees);
        try
        {
            var page = await OpenAsync(width);
            await page.SetViewportSizeAsync(width, height);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            foreach (var (code, line) in new[] { (Visit, 1), (Cane, 2), (Unpriced, 3) })
            {
                await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
                await page.GetByLabel($"Line {line} code").FillAsync(code);
                await page.GetByLabel($"Line {line} date of service").FillAsync(Day);
            }

            await page.GetByLabel("Line 2 modifiers").First.FillAsync("NU ");
            await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
            await page.Locator("#worksheet-ccn").FillAsync(TestWorld.GeneralCcn);
            await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("met");
            await page.Locator("#price").ClickAsync();
            var panel = page.GetByRole(AriaRole.Complementary, new() { Name = "Claim summary" });
            await Expect(panel.Locator(".fade")).ToHaveCountAsync(3);

            // A phone has room for one note; the estimate names the lines.
            await Expect(panel.GetByText("Without line 3: ")).ToBeVisibleAsync(new() { Visible = width >= 640 });
            await Expect(panel.GetByText("Not every line is included. See below.")).ToBeVisibleAsync(new() { Visible = width < 640 });
            var box = (await panel.BoundingBoxAsync())!;
            Assert.True(box.Height <= height * 0.36, $"The panel is {box.Height} px high in a window of {height}.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.GetByLabel("Line 1 code").EvaluateAsync("e => window.scrollTo(0, e.getBoundingClientRect().top + scrollY - 8)");
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"three-bottom-{width}.png") });
            }

            await TabsOverNothingAsync(page);
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // A line Medicare pays for in another's payment leaves nothing out of the totals, so a phone's panel does not say one is.
    [Theory]
    [InlineData(TestWorld.Packaged, false)]
    [InlineData(Unpriced, true)]
    [Trait("Req", "PS-04")]
    [Trait("Req", "WS-09")]
    public async Task On_a_phone_the_panel_says_a_line_is_left_out_only_where_an_amount_is_missing(string code, bool missing)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForThreePayees);
        try
        {
            var page = await PriceForAHospitalAsync(390, 844, Visit, code);
            var panel = page.GetByRole(AriaRole.Complementary, new() { Name = "Claim summary" });
            await Expect(panel.Locator(".fade")).ToHaveCountAsync(2);
            await Expect(panel.GetByText("Not every line is included. See below.")).ToBeVisibleAsync(new() { Visible = missing });
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // Where the panel would fill most of the window, as with very large text or zoom, it lies in the page below the lines, so
    // it covers nothing; it is back along the bottom once the window has room.
    [Fact]
    [Trait("Req", "DSN-07")]
    [Trait("Req", "WS-09")]
    public async Task A_panel_too_high_for_the_window_scrolls_with_the_page()
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForThreePayees);
        try
        {
            var page = await PriceForAHospitalAsync(320, 200, Visit, Unpriced);
            var panel = page.Locator("app-price-panel");
            await Expect(panel).ToHaveCSSAsync("position", "static");
            await TabsOverNothingAsync(page);
            await page.SetViewportSizeAsync(320, 900);
            await Expect(panel).ToHaveCSSAsync("position", "sticky");
            await TabsOverNothingAsync(page);
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // Beside the opened list the panel gives way, and the page keeps no room for it: the field being typed in stays in view as
    // the arrow keys go down the codes found.
    [Theory]
    [InlineData(320, 568)]
    [InlineData(640, 400)]
    [Trait("Req", "DESC-04")]
    [Trait("Req", "DSN-07")]
    public async Task The_search_field_stays_in_view_with_a_high_panel(int width, int height)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForThreePayees);
        try
        {
            var page = await PriceForAHospitalAsync(width, height, Visit, Cane, Unpriced);
            var field = page.Locator("#code-search");
            await field.ClickAsync();
            await field.FillAsync("synthetic");
            await Expect(page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" }).GetByRole(AriaRole.Option).First).ToBeVisibleAsync();
            for (var n = 0; n < 10; n++)
            {
                await field.PressAsync("ArrowDown");
                await Expect(page.Locator("#code-results [aria-selected=true]")).ToBeInViewportAsync(new() { Ratio = 0.9f });
                var cut = await field.EvaluateAsync<string>("e => { const b = e.getBoundingClientRect(); return b.top >= 0 && b.bottom <= innerHeight ? '' : `${b.top} to ${b.bottom}`; }");
                Assert.True(cut.Length == 0, $"The field is at {cut} of {height} px after {n + 1} times.");
            }
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    private async Task<IPage> PriceForAHospitalAsync(int width, int height, params string[] codes)
    {
        var page = await OpenAsync(width);
        await page.SetViewportSizeAsync(width, 900);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        foreach (var (index, code) in codes.Index())
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
            await page.GetByLabel($"Line {index + 1} code").FillAsync(code);
            await page.GetByLabel($"Line {index + 1} date of service").FillAsync(Day);
        }

        await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
        await page.Locator("#worksheet-ccn").FillAsync(TestWorld.GeneralCcn);
        await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("met");
        await page.Locator("#price").ClickAsync();
        await Expect(page.Locator("app-price-panel .fade").First).ToBeVisibleAsync();
        await page.SetViewportSizeAsync(width, height);
        return page;
    }

    // Goes over the page's controls with Tab and back with Shift+Tab: none that gets the focus is under the panel.
    private static async Task TabsOverNothingAsync(IPage page)
    {
        await page.GetByLabel("ZIP code").FocusAsync();
        var stops = 0;
        foreach (var key in new[] { "Tab", "Shift+Tab" })
        {
            for (var n = 0; n < 45; n++)
            {
                await page.Keyboard.PressAsync(key);
                var under = await page.EvaluateAsync<string?>(
                    """
                    () => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(() => {
                      const [e, panel] = [document.activeElement, document.querySelector('app-price-panel')];
                      if (panel.contains(e) || e === document.body) { done(null); return; }
                      const [a, b] = [e.getBoundingClientRect(), panel.getBoundingClientRect()];
                      const hidden = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top);
                      done(hidden > 1 ? `${e.id || e.textContent.trim()}: ${hidden} px` : '');
                    })))
                    """);
                Assert.True(string.IsNullOrEmpty(under), $"Under the panel after {key}: {under}");
                stops += under is null ? 0 : 1;
            }
        }

        Assert.True(stops > 60, $"Only {stops} controls had the focus.");
    }

    // Wherever the service was given, the panel beside the button says who pays, once for each claim: also where the place is
    // not known and makes no difference to the amount.
    [Theory]
    [InlineData("nonFacility", 1)]
    [InlineData("facility", 1)]
    [InlineData("asc", 2)]
    [InlineData("outpatientHospital", 2)]
    [InlineData("criticalAccessHospital", 1)]
    [InlineData("", 1)]
    [Trait("Req", "PS-04")]
    [Trait("Req", "WS-09")]
    public async Task The_panel_says_who_pays_at_every_place_of_service(string setting, int claims)
    {
        web.Services.GetRequiredService<Snapshots>().Use(setting == "asc" ? TestWorld.ForSurgeryCenters with { Physician = TestWorld.ForPayees.Physician } : TestWorld.ForPayees);
        try
        {
            var page = await OpenAsync(1280);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
            await page.GetByLabel("Line 1 code").FillAsync(Visit);
            await page.GetByLabel("Line 1 date of service").FillAsync(Day);
            await page.Locator("#setting").SelectOptionAsync(setting);
            if (setting == "outpatientHospital")
            {
                await page.Locator("#worksheet-ccn").FillAsync(TestWorld.GeneralCcn);
            }

            await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("met");
            await page.Locator("#price").ClickAsync();
            await Expect(page.Locator("app-claim-totals section").First).ToBeVisibleAsync();
            var panel = page.GetByRole(AriaRole.Complementary, new() { Name = "Claim summary" });
            await Expect(panel.Locator("dl")).ToHaveCountAsync(claims);
            await Expect(panel.GetByText("Patient pays")).ToHaveCountAsync(claims);
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"place-{setting}.png"), FullPage = true });
            }
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // The hospital's claim comes to more than the patient's whole deductible, which was not entered: only its lines depend on
    // it. The clinician's claim has one amount each for Medicare and the patient, and says nothing of two cases.
    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "PS-04")]
    [Trait("Req", "RES-06")]
    public async Task A_deductible_not_entered_splits_only_the_claim_it_can_reach()
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForPayees);
        try
        {
            var page = await OpenAsync(1280);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            foreach (var (code, line) in new[] { (TestWorld.Mammogram, 1), (TestWorld.Therapy, 2), (Visit, 3) })
            {
                await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
                await page.GetByLabel($"Line {line} code").FillAsync(code);
                await page.GetByLabel($"Line {line} date of service").FillAsync(Day);
            }

            await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
            await page.Locator("#worksheet-ccn").FillAsync(TestWorld.GeneralCcn);
            await page.Locator("#price").ClickAsync();

            var hospital = page.GetByRole(AriaRole.Region, new() { Name = "Hospital’s claim" });
            var clinician = page.GetByRole(AriaRole.Region, new() { Name = "Clinician’s claim" });
            await Expect(hospital).ToContainTextAsync("Fill in “Part B deductible” above to narrow it.");
            await Expect(clinician).ToContainTextAsync("$120.00");
            await Expect(clinician).ToContainTextAsync("$94.08");
            await Expect(clinician).ToContainTextAsync("$24.00");
            await Expect(clinician).Not.ToContainTextAsync("deductible");

            // Beside the button too: who pays the clinician's claim is certain, who pays the hospital's is not.
            var split = page.GetByRole(AriaRole.Complementary, new() { Name = "Claim summary" }).Locator("dl");
            await Expect(split).ToHaveCountAsync(1);
            await Expect(split).ToContainTextAsync("$94.08");
            await Expect(split).ToContainTextAsync("$24.00");
            var claims = page.Locator("app-estimate-set .on-claim");
            await Expect(claims.Nth(0)).ToContainTextAsync("If none of the deductible is paid");
            await Expect(claims.Nth(1)).ToContainTextAsync("Assumes Medicare applies the deductible to the hospital's claim before anyone else's.");
            await Expect(claims.Nth(1)).Not.ToContainTextAsync("both cases are shown");
            await Expect(claims.Nth(1)).Not.ToContainTextAsync("If the deductible is met");

            // On paper the estimate starts a sheet, so its heading is never alone at the foot of the one before.
            await page.EmulateMediaAsync(new() { Media = Media.Print });
            await Expect(page.Locator("app-results")).ToHaveCSSAsync("break-before", "page");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // The visit draws $60.00 or $62.00 of the balance by who the clinician is, so what the cane after it draws
    // is open: the claim's card leads to the question that decides it, and the reason names it.
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "RES-06")]
    public async Task What_an_open_answer_leaves_of_the_deductible_names_the_question(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForQualifyingStatus);
        try
        {
            var page = await OpenAsync(width);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            foreach (var (code, line) in new[] { (TestWorld.PhysicianService, 1), (Cane, 2) })
            {
                await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
                await page.GetByLabel($"Line {line} code").FillAsync(code);
                await page.GetByLabel($"Line {line} date of service").FillAsync(Day);
            }

            await page.GetByLabel("Line 2 modifiers", new() { Exact = false }).FillAsync("NU");
            await page.Locator("#setting").SelectOptionAsync("nonFacility");
            await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("notMet");
            await page.Locator("#price").ClickAsync();

            // Who pays is a range like the total, never a dash that only an answer would fill. Synthetic: of $60.00 or $62.00 and
            // the cane's $100.00, the patient pays the $100.00 deductible and 20% of the rest; Medicare pays what is left less 2%.
            var card = page.Locator("app-claim-totals");
            await Expect(card.Locator(".hint:not(.room) .answer")).ToHaveTextAsync("Answer “Which one applies?” below to narrow it.");
            await Expect(card.Locator("dd")).ToHaveTextAsync(["$47.04 to $48.61", "$0.96 to $0.99", "$112.00 to $112.40"]);
            await Expect(page.Locator("app-estimate-set")).Not.ToContainTextAsync("Unavailable");
            await Expect(page.Locator("app-claim-totals")).Not.ToContainTextAsync("The reason is below.");
            await Expect(page.Locator("app-estimate-set")).ToContainTextAsync("How much of the deductible is left for this line depends on whether the clinician is a qualifying Alternative Payment Model participant.");
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"open-{width}.png"), FullPage = true });
            }
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    // Two fee schedules side by side: opening a card's calculation makes the card longer and moves nothing beside or above it.
    [Theory]
    [InlineData(1280)]
    [InlineData(1800)]
    [Trait("Req", "EXP-01")]
    [Trait("Req", "RES-06")]
    [Trait("Req", "RESP-01")]
    public async Task An_open_calculation_stays_in_its_card_beside_the_others(int width)
    {
        var page = await OpenAsync(width);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        foreach (var (line, code, day) in new[] { (1, TestWorld.Cane, Day), (2, TestWorld.Drug, "2026-08-01") })
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
            await page.GetByLabel($"Line {line} code").FillAsync(code);
            await page.GetByLabel($"Line {line} date of service").FillAsync(day);
        }

        await page.GetByLabel("Line 1 modifiers").FillAsync("NU");
        await page.Locator("#price").ClickAsync();
        var cards = page.Locator("app-estimate-set .systems .group");
        await Expect(cards).ToHaveCountAsync(2);
        const string Places = "() => [...document.querySelectorAll('app-estimate-set .systems .group')].map(e => { const b = e.getBoundingClientRect(); return [b.left, b.top + scrollY, b.width].map(Math.round).join(' '); })";
        foreach (var card in new[] { 1, 0 })
        {
            var before = await page.EvaluateAsync<string[]>(Places);
            Assert.Equal(before[0].Split(' ')[1], before[1].Split(' ')[1]);
            await cards.Nth(card).GetByRole(AriaRole.Button, new() { Name = "Show the math" }).ClickAsync();
            await Expect(cards.Nth(card).Locator("app-math")).ToBeVisibleAsync();
            Assert.Equal(before, await page.EvaluateAsync<string[]>(Places));
            await page.LookAsync($"math-beside-{card}-{width}");
        }

        var outside = await page.EvaluateAsync<string[]>(
            """
            () => [...document.querySelectorAll('app-math *')].filter(e => {
              const card = e.closest('.group').getBoundingClientRect();
              const b = e.getBoundingClientRect();
              return b.width > 1 && (b.right > card.right + 1 || b.left < card.left - 1);
            }).map(e => e.outerHTML.slice(0, 120))
            """);
        Assert.Empty(outside);
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
    }

    // CMS's own file names are long, and a hospital's calculation has the most sources. Every part of it is opened here: it
    // stays inside its card at every width, and a card alone takes the width of the page.
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [InlineData(1800)]
    [Trait("Req", "EXP-01")]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "RESP-01")]
    public async Task An_open_hospital_calculation_fits_its_card_and_uses_the_page(int width)
    {
        web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        try
        {
            var page = await OpenAsync(width);
            await page.RouteAsync("**/api/v1/price", async route =>
            {
                var response = await route.FetchAsync();
                var body = (await response.TextAsync())
                    .Replace("opps_hospital.txt", "508 Version OPPS Hospital Impact File/2026 NFRM OPPS Hospital Impact File.12.15.25.csv", StringComparison.Ordinal)
                    .Replace("rate_opps.txt", "508-compliant-version-2026_October_Web_Addendum_B.10.14.26.txt", StringComparison.Ordinal);
                await route.FulfillAsync(new() { Response = response, Body = body });
            });
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
            await page.GetByLabel("Line 1 code").FillAsync(Visit);
            await page.GetByLabel("Line 1 date of service").FillAsync(Day);
            await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
            await page.Locator("#worksheet-ccn").FillAsync("SYN002");
            await page.Locator("#price").ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Show the math" }).First.ClickAsync();

            // 60 percent of the $100 rate at the hospital's wage index of 0.9, and the other 40 percent: one equation.
            var math = page.Locator("app-math");
            await Expect(math.Locator(".equations .numbers").Filter(new() { HasText = "0.9" }).First).ToContainTextAsync(new System.Text.RegularExpressions.Regex(@"×\s*60%\s*×\s*0\.9\s*\+\s*\S+\s*×\s*40%\s*="), new() { UseInnerText = true });
            await math.Locator(".equations .value").Nth(2).ClickAsync();
            await math.GetByText("Rows used from Medicare’s files").ClickAsync();
            var outside = await page.EvaluateAsync<string[]>(
                """
                () => {
                  const card = document.querySelector('app-math').closest('.group').getBoundingClientRect();
                  return [...document.querySelectorAll('app-math *')].filter(e => {
                    const b = e.getBoundingClientRect();
                    return b.width > 1 && (b.right > card.right + 1 || b.left < card.left - 1);
                  }).map(e => e.outerHTML.slice(0, 120));
                }
                """);
            Assert.Empty(outside);
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            var share = await page.EvaluateAsync<double>("() => document.querySelector('app-math').closest('.group').getBoundingClientRect().width / document.querySelector('app-results').getBoundingClientRect().width");
            Assert.True(share > 0.95, $"The open calculation takes {share:P0} of the width.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"math-{width}.png"), FullPage = true });
            }
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    /// <summary>The web app with a citation for the synthetic files, and an archived copy it may serve.</summary>
    public sealed class App : WebApp
    {
        public static readonly byte[] Content = Encoding.UTF8.GetBytes("synthetic,file\n1,2\n");

        public static string Checksum { get; } = Convert.ToHexStringLower(SHA256.HashData(Content));

        private readonly DirectoryInfo _archive = Directory.CreateTempSubdirectory("breakingb-archive-");

        protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?> { ["Archive:Directory"] = _archive.FullName };

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
            using (var stream = new MemoryStream(Content))
            {
                await new FileArchive(_archive.FullName).SaveAsync(Checksum, stream, TestContext.Current.CancellationToken);
            }

            await TestCatalog.SyntheticFilesAsync(Database.Source, Checksum);
        }

        /// <summary>Withdraws permission to serve the archived copy, or gives it back.</summary>
        public async Task WithdrawAsync(bool serve = false)
        {
            await using var connection = await Database.Source.OpenConnectionAsync();
            await connection.ExecuteAsync(
                "UPDATE release.terms SET may_serve_file = @serve WHERE id = (SELECT terms_id FROM release.artifact WHERE id = @Id)",
                new { serve, Id = Guid.Empty });
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            _archive.Delete(recursive: true);
            GC.SuppressFinalize(this);
        }
    }
}
