using System.Text;
using BreakingB.Ai;
using BreakingB.Api.Hosting;
using BreakingB.Api.Tests;
using BreakingB.Engine;
using BreakingB.Pricing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// The documentation screenshots (DOCS-06), each in a defined state on <see cref="TestWorld"/>'s synthetic data
/// (HCPCS Level II only), at a fixed viewport, in the light theme, with the Liberation fonts the dev container and the
/// CI runner both install. Each is compared with the committed copy in docs/screenshots and fails past a small
/// tolerance; with BREAKINGB_WRITE_SCREENSHOTS=1, as <c>npm run screenshots</c> sets it, the test writes them instead.
/// docs/screenshots/manifest.yaml describes each one; scripts/build/screenshots.mjs checks it against the docs.
/// </summary>
public sealed class ScreenshotTests(ScreenshotTests.App web) : IClassFixture<ScreenshotTests.App>
{
    /// <summary>The share of pixels that may differ from the committed copy, for small differences in font rendering.</summary>
    private const double Tolerance = 0.001;

    private const string Day = "2026-05-01";

    /// <summary>A synthetic page of a made-up contractor that the web lookup screenshot finds a rate on; <see cref="FakeWeb"/> serves it.</summary>
    private const string LookupPage = "https://www.contractor.example/synthetic-fees.html";

    private static readonly string[] FirstStep = ["S1"];

    private static readonly string[] NewEquipment = ["NU"];

    private static readonly bool Write = Environment.GetEnvironmentVariable("BREAKINGB_WRITE_SCREENSHOTS") == "1";

    private static readonly string Folder = Path.Combine(WebApp.Root, "docs", "screenshots");

    private static readonly Dictionary<string, Func<ScreenshotTests, Task<byte[]>>> Captures = new()
    {
        ["admin-status.png"] = t => t.AdminStatusAsync(),
        ["ask-about-price.png"] = t => t.AskAsync(),
        ["bulk-jobs.png"] = t => t.BulkJobsAsync(),
        ["compare-range.png"] = t => t.CompareRangeAsync(),
        ["critical-access.png"] = t => t.CriticalAccessAsync(),
        ["glossary-popover.png"] = t => t.GlossaryPopoverAsync(),
        ["held-release.png"] = t => t.HeldReleaseAsync(),
        ["job-reconciliation.png"] = t => t.ReconciliationAsync(),
        ["job-review-837i.png"] = t => t.InstitutionalReviewAsync(),
        ["job-review.png"] = t => t.JobReviewAsync(),
        ["job-summary.png"] = t => t.JobSummaryAsync(),
        ["results.png"] = t => t.ResultsAsync(1280),
        ["results-phone.png"] = t => t.ResultsAsync(375),
        ["results-phone-top.png"] = t => t.ResultsAsync(375, toAttention: true),
        ["search.png"] = t => t.SearchAsync(),
        ["setup-licenses.png"] = t => t.SetupLicensesAsync(),
        ["web-lookup-finding.png"] = t => t.WebLookupAsync(),
        ["worksheet-fields.png"] = t => t.WorksheetFieldsAsync(),
        ["worksheet-hospital.png"] = t => t.WorksheetHospitalAsync(),
    };

    public static TheoryData<string> Names => [.. Captures.Keys.Order(StringComparer.Ordinal)];

    [Fact]
    [Trait("Req", "DOCS-06")]
    public void Every_committed_screenshot_has_a_capture()
    {
        Assert.SkipWhen(Write, "Writing the screenshots.");
        string[] committed = Directory.Exists(Folder) ? [.. Directory.GetFiles(Folder, "*.png").Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)] : [];
        Assert.Equal(Captures.Keys.Order(StringComparer.Ordinal), committed);
    }

    [Theory]
    [MemberData(nameof(Names))]
    [Trait("Req", "DOCS-06")]
    [Trait("Req", "RESP-05")]
    [Trait("Req", "DSN-08")]
    public async Task Screenshot_matches_the_committed_copy(string name)
    {
        var image = await Captures[name](this);
        var path = Path.Combine(Folder, name);
        if (Write)
        {
            Directory.CreateDirectory(Folder);
            await File.WriteAllBytesAsync(path, image, TestContext.Current.CancellationToken);
            return;
        }

        Assert.True(File.Exists(path), $"{name} is not committed: run npm run screenshots.");
        var differs = await DifferenceAsync(image, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.True(differs <= Tolerance, $"{name} differs from the committed copy in {differs:P2} of its pixels: if the change is intended, run npm run screenshots.");
    }

    /// <summary>
    /// The primary image (RESP-05): the cane with NU in state XX with an $80.00 charge, priced, with the amounts, the
    /// breakdown and the math open on its first two parts, or only as far as the Attention note, so that the phone and
    /// desktop images stand side by side at one height. A margin keeps the content off the edges, except below the last step,
    /// where it would cut into the next one.
    /// </summary>
    private async Task<byte[]> ResultsAsync(int width, bool toAttention = false)
    {
        var page = await PricedAsync(width, "80.00");
        await page.GetByRole(AriaRole.Button, new() { Name = "Show the math" }).ClickAsync();
        await Expect(page.Locator("app-math .equations").First).ToBeVisibleAsync();
        var area = await page.EvaluateAsync<double[]>(
            """
            toAttention => {
              const top = document.querySelector('app-results').getBoundingClientRect();
              const last = toAttention ? document.querySelector('app-results .attention') : document.querySelectorAll('app-math .part')[1];
              return [top.left + scrollX, top.top + scrollY, top.width, last.getBoundingClientRect().bottom - top.top];
            }
            """,
            toAttention);
        // The page's content security policy refuses a stylesheet added here, so what floats over the result is hidden one by one.
        await page.EvaluateAsync("() => document.querySelectorAll('app-to-top, app-price-panel').forEach(e => { e.style.visibility = 'hidden'; e.style.setProperty('opacity', '0'); })");
        return await page.ScreenshotAsync(new()
        {
            FullPage = true,
            Clip = new() { X = (float)area[0] - 16, Y = (float)area[1] - 16, Width = (float)area[2] + 32, Height = (float)area[3] + (toAttention ? 32 : 16) },
            Animations = ScreenshotAnimations.Disabled,
        });
    }

    /// <summary>Search for "synthetic" with its ranked results open.</summary>
    private async Task<byte[]> SearchAsync()
    {
        var page = await OpenAsync(1280);
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" }).FillAsync("synthetic");
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "codes found." })).ToBeAttachedAsync();
        var list = (await page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" }).BoundingBoxAsync())!;
        return await page.ScreenshotAsync(new() { Clip = new() { X = 0, Y = 0, Width = 1280, Height = list.Y + list.Height + 24 }, Animations = ScreenshotAnimations.Disabled });
    }

    /// <summary>A line for the cane, which needs a charge, with its Medicare rate.</summary>
    private async Task<byte[]> WorksheetFieldsAsync()
    {
        var page = await ReadyAsync(1280);
        await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync("$");
        return await page.GetByRole(AriaRole.Region, new() { Name = "Lines" }).ScreenshotAsync(Shot());
    }

    /// <summary>The synthetic visit in a hospital outpatient department, with the hospital search open on "synthetic".</summary>
    private async Task<byte[]> WorksheetHospitalAsync()
    {
        var page = await OpenAsync(1280);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Visit);
        await page.GetByLabel("Line 1 date of service").FillAsync(Day);
        await page.Locator("#setting").SelectOptionAsync("outpatientHospital");
        await page.Locator("#worksheet-ccn").FillAsync("synthetic");
        await Expect(page.GetByRole(AriaRole.Option).Filter(new() { HasText = "SYNTHETIC GENERAL HOSPITAL" })).ToBeVisibleAsync();
        var area = await page.EvaluateAsync<double[]>(
            """
            () => {
              const top = document.querySelector('#setting').closest('.field').getBoundingClientRect();
              const list = document.querySelector('app-place-search [role="listbox"]').getBoundingClientRect();
              const left = Math.min(top.left, list.left);
              const right = Math.max(top.right, list.right);
              return [left + scrollX, top.top + scrollY, right - left, list.bottom - top.top];
            }
            """);
        return await page.ScreenshotAsync(new()
        {
            FullPage = true,
            Clip = new() { X = (float)area[0] - 8, Y = (float)area[1] - 8, Width = (float)area[2] + 16, Height = (float)area[3] + 16 },
            Animations = ScreenshotAnimations.Disabled,
        });
    }

    /// <summary>
    /// A critical access hospital's claim: a clinician's service at $45.00 and the hospital's own visit, paid at cost, from the
    /// estimated total to the last line.
    /// </summary>
    private async Task<byte[]> CriticalAccessAsync()
    {
        var snapshots = web.Services.GetRequiredService<Snapshots>();
        var before = snapshots.Require();
        snapshots.Use(ForQualifyingStatus);
        try
        {
            var page = await OpenAsync(1280);
            var codes = new[] { PhysicianService, Visit };
            for (var line = 1; line <= codes.Length; line++)
            {
                await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
                await page.GetByLabel($"Line {line} code").FillAsync(codes[line - 1]);
                await page.GetByLabel($"Line {line} date of service").FillAsync(Day);
            }

            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await page.Locator("#setting").SelectOptionAsync("criticalAccessHospital");
            await page.GetByLabel("Part B deductible, 2026").SelectOptionAsync("Met");
            await page.Locator("#qp-status").SelectOptionAsync("No");
            await page.Locator("#price").ClickAsync();
            await Expect(page.Locator("app-estimate-set")).ToContainTextAsync("$40.57");
            await page.EvaluateAsync("scrollTo(0, 0)");
            await page.WaitForTimeoutAsync(600);
            var area = await page.EvaluateAsync<double[]>(
                """
                () => {
                  const top = document.querySelector('app-estimate-set app-claim-totals').getBoundingClientRect();
                  const last = document.querySelector('app-estimate-set app-claim-lines').getBoundingClientRect();
                  return [top.left + scrollX, top.top + scrollY, top.width, last.bottom - top.top];
                }
                """);
            return await page.ScreenshotAsync(new()
            {
                FullPage = true,
                Clip = new() { X = (float)area[0] - 8, Y = (float)area[1] - 8, Width = (float)area[2] + 16, Height = (float)area[3] + 16 },
                Animations = ScreenshotAnimations.Disabled,
            });
        }
        finally
        {
            snapshots.Use(before);
        }
    }

    /// <summary>The glossary popover for the allowed amount, opened from a priced line.</summary>
    private async Task<byte[]> GlossaryPopoverAsync()
    {
        var page = await PricedAsync(1280, "80.00");
        var line = page.Locator("app-estimate-set .summary").First;

        // Bring the line to the top of the viewport, so the clip below, which is in viewport coordinates, holds the line and the popover under it.
        await line.EvaluateAsync("e => e.scrollIntoView({ block: 'start' })");
        await line.GetByRole(AriaRole.Button, new() { Name = "Allowed amount", Exact = true }).ClickAsync();
        var popover = page.Locator("app-term [popover]:popover-open").First;
        await Expect(popover).ToBeVisibleAsync();
        var a = (await line.BoundingBoxAsync())!;
        var b = (await popover.BoundingBoxAsync())!;
        var (left, top) = (Math.Min(a.X, b.X), Math.Min(a.Y, b.Y));
        var (right, bottom) = (Math.Max(a.X + a.Width, b.X + b.Width), Math.Max(a.Y + a.Height, b.Y + b.Height));
        return await page.ScreenshotAsync(new() { Clip = new() { X = left, Y = top, Width = right - left, Height = bottom - top }, Animations = ScreenshotAnimations.Disabled });
    }

    /// <summary>The cane over 2026 and early 2027: two prices, then a gap with no estimate.</summary>
    private async Task<byte[]> CompareRangeAsync()
    {
        var page = await PricedAsync(1280);
        await page.GetByText("Compare dates", new() { Exact = true }).ClickAsync();
        await page.GetByLabel("Date range").CheckAsync();
        await page.GetByLabel("From", new() { Exact = true }).FillAsync("2026-01-01");
        await page.GetByLabel("To, up to ten years later").FillAsync("2027-03-31");
        await page.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();
        await Expect(page.Locator("app-step-chart rect.gap")).ToHaveCountAsync(1);
        return await page.Locator("app-compare-dates").ScreenshotAsync(Shot());
    }

    /// <summary>The Status page (ADM-06) of an instance at a fixed public address, with every dataset checked at a fixed time.</summary>
    private async Task<byte[]> AdminStatusAsync()
    {
        var page = await OpenAsync(1280, "/admin/status", "Status", "Admin");
        await page.OpenRowAsync("What you can price");
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Available pricing dates" })).ToBeVisibleAsync();
        return await page.Locator("main").ScreenshotAsync(Shot());
    }

    /// <summary>A held release whose file changed its columns, as the Releases screen shows it (ADM-04, ING-14).</summary>
    private async Task<byte[]> HeldReleaseAsync()
    {
        var page = await OpenAsync(1280, "/admin/releases", "Releases", "Admin");
        var release = page.GetByRole(AriaRole.Region, new() { Name = "Ambulance fee schedule: 2027 Synthetic" });
        await page.OpenRowAsync("Ambulance fee schedule: 2027 Synthetic");
        await Expect(release).ToContainTextAsync("Columns gone");
        return await release.ScreenshotAsync(Shot());
    }

    /// <summary>What the Bulk jobs page is for (BULK-01, RCN-01), with two claim files and the payment that answers them added.</summary>
    private async Task<byte[]> BulkJobsAsync()
    {
        static FilePayload Text(string name, string text) => new() { Name = name, MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(text) };
        static string Claims(string number) => Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.Claim(number), .. Synthetic837.Line(1, Drug)]);
        var page = await OpenAsync(1280, "/jobs", "Bulk jobs", "User", $"screenshots-{Guid.NewGuid():N}");
        var check = page.GetByRole(AriaRole.Region, new() { Name = "Check what Medicare paid" });
        await check.Locator("input[type=file]").First.SetInputFilesAsync(
        [
            Text("claims-monday.837", Claims("TESTCLAIM1")),
            Text("claims-tuesday.837", Claims("TESTCLAIM2")),
            Text("payment.835", Synthetic835.File(47.04m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Claim("TESTCLAIM2", 45m, 23.52m, 6m)])),
        ]);
        await Expect(check.GetByRole(AriaRole.Button, new() { Name = "Remove", Exact = false })).ToHaveCountAsync(3);
        return await page.Locator(".choices").ScreenshotAsync(Shot());
    }

    /// <summary>A bulk job in review whose one claim is flagged: a cane with no ZIP code (BULK-01, EDI-07).</summary>
    private async Task<byte[]> JobReviewAsync()
    {
        var owner = $"screenshots-{Guid.NewGuid():N}";
        var id = await JobAsync(owner, $"claim,code,modifier,units,date,zip,charge\nTESTCLAIM1,{Cane},NU,1,{Day},,80\n", priceAll: false);
        var page = await OpenAsync(1280, $"/jobs/{id}", "Bulk job", "User", owner);
        var review = page.GetByRole(AriaRole.Region, new() { Name = "Review" });
        await Expect(review).ToContainTextAsync("Needs");
        return await review.ScreenshotAsync(Shot());
    }

    /// <summary>
    /// An 837I outpatient file's claim in review (EDI-02): the synthetic visit, with the CCN found for the billing
    /// provider's NPI in the Hospital CCN column for the reviewer to confirm.
    /// </summary>
    private async Task<byte[]> InstitutionalReviewAsync()
    {
        var owner = $"screenshots-{Guid.NewGuid():N}";
        var id = await JobAsync(owner, Synthetic837.File(Synthetic837.OneVisitClaim(), version: Synthetic837.Institutional), priceAll: false, "application/edi-x12");
        var page = await OpenAsync(1280, $"/jobs/{id}", "Bulk job", "User", owner);
        var claim = page.GetByRole(AriaRole.Region, new() { Name = "Claim 1 · TESTCLAIM1", Exact = true });
        await claim.GetByRole(AriaRole.Button, new() { Name = "Edit claim" }).ClickAsync();
        await Expect(claim.GetByLabel("Line 1 code")).ToBeFocusedAsync();
        await Expect(claim.GetByLabel("Line 1 hospital CCN")).ToHaveValueAsync(GeneralCcn);
        return await claim.ScreenshotAsync(Shot());
    }

    /// <summary>
    /// A complete bulk job's summary (BULK-11, DSN-08): a priced drug and cane, a code with no payment amount, and a
    /// cane priced without its ZIP code, flagged.
    /// </summary>
    private async Task<byte[]> JobSummaryAsync()
    {
        var owner = $"screenshots-{Guid.NewGuid():N}";
        var csv = $"""
            claim,code,modifier,units,date,zip,charge
            TESTCLAIM1,{Drug},,3,2026-08-01,,45
            TESTCLAIM1,{Cane},NU,1,{Day},{Zip},80
            TESTCLAIM2,{Unpriced},,1,{Day},{Zip},50
            TESTCLAIM3,{Cane},NU,1,{Day},,80

            """;
        var id = await JobAsync(owner, csv, priceAll: true);
        var page = await OpenAsync(1280, $"/jobs/{id}", "Bulk job", "User", owner);
        var summary = page.GetByRole(AriaRole.Region, new() { Name = "Summary" });
        await Expect(summary).ToContainTextAsync("Allowed totals");
        return await summary.ScreenshotAsync(Shot());
    }

    /// <summary>
    /// A synthetic 837P job's payment reconciliation (RCN-01, RCN-05, DSN-08): two lines paid as estimated,
    /// one with a lower and one with a higher allowed amount, one denied, one with an adjustment to review, and a
    /// provider-level adjustment kept with the payment.
    /// </summary>
    private async Task<byte[]> ReconciliationAsync()
    {
        var owner = $"screenshots-{Guid.NewGuid():N}";
        var claims = Synthetic837.File(
            [.. Synthetic837.Parties(), .. Enumerable.Range(1, 6).SelectMany(n => (IEnumerable<string>)[Synthetic837.Claim($"TESTCLAIM{n}"), .. n == 5 ? Synthetic837.Line(1, "E0100", units: "1", charge: "80", modifiers: "NU") : Synthetic837.Line(1, Drug)])]);
        var id = await JobAsync(owner, claims, priceAll: true, "application/edi-x12");

        // Charge 45 - 15 - 6 - 0.48 = 23.52 paid on 30 allowed; charge 45 - 20 - 5 - 0.40 = 19.60 paid on 25 allowed;
        // charge 45 - 10 - 7 - 0.56 = 27.44 paid on 35 allowed; nothing allowed or paid; 5.00 more taken than CMS explains.
        Api.Tests.Adjustment[] asEstimated = [new("CO", "45", 15m), new("PR", "2", 6m), new("CO", "253", 0.48m)];
        var remittance = Synthetic835.File(
            111.35m,
            [
                .. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(Drug, 45m, 23.52m, 30m, asEstimated),
                .. Synthetic835.Claim("TESTCLAIM2", 45m, 19.60m, 5m), .. Synthetic835.Line(Drug, 45m, 19.60m, 25m, [new("CO", "45", 20m), new("PR", "2", 5m), new("CO", "253", 0.40m)]),
                .. Synthetic835.Claim("TESTCLAIM3", 45m, 23.52m, 6m), .. Synthetic835.Line(Drug, 45m, 23.52m, 30m, asEstimated),
                .. Synthetic835.Claim("TESTCLAIM4", 45m, 27.44m, 7m), .. Synthetic835.Line(Drug, 45m, 27.44m, 35m, [new("CO", "45", 10m), new("PR", "2", 7m), new("CO", "253", 0.56m)]),
                .. Synthetic835.Claim("TESTCLAIM5", 80m, 0m), .. Synthetic835.Line("E0100", 80m, 0m, 0m, [new("CO", "TEST1", 80m)], modifiers: "NU", units: "1"),
                .. Synthetic835.Claim("TESTCLAIM6", 45m, 18.52m, 6m), .. Synthetic835.Line(Drug, 45m, 18.52m, 30m, [.. asEstimated, new("CO", "TEST2", 5m)]),
            ],
            [Synthetic835.ProviderAdjustment("WO", 1.25m)]);
        using (var client = web.As(owner, "User"))
        {
            using var content = new StringContent(remittance, System.Text.Encoding.UTF8, "application/edi-x12");
            using var response = await client.PostAsync(new Uri($"/api/v1/jobs/{id}/remittances", UriKind.Relative), content, TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        await web.RunJobsAsync();

        // The code set describes only the cane; the picture needs the drug described too. No other picture has it.
        const string Describe =
            """
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
            VALUES ('00000000-0000-7000-8000-000000000011', '[2026-01-01,2027-01-01)', @code, 'Synthetic drug', 'Synthetic drug, 1 mg', '2000-01-01', '{}',
              '00000000-0000-7000-8000-000000000012', 'h.txt', 5)
            """;
        await CodeAsync(Describe);
        try
        {
            return await ReconciliationPictureAsync(id, owner);
        }
        finally
        {
            await CodeAsync("DELETE FROM ref.hcpcs_code WHERE code = @code");
        }

        async Task CodeAsync(string sql)
        {
            await using var command = web.Database.Source.CreateCommand(sql);
            command.Parameters.AddWithValue("code", Drug);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
    }

    private async Task<byte[]> ReconciliationPictureAsync(string id, string owner)
    {
        // The attachment time, pinned like the page's clock.
        await using (var pin = web.Database.Source.CreateCommand("UPDATE job.remittance_file SET attached_at = '2026-05-01T12:00:00Z' WHERE job_id = @job"))
        {
            pin.Parameters.AddWithValue("job", Guid.Parse(id));
            await pin.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var page = await OpenAsync(1280, $"/jobs/{id}", "Payment check", "User", owner);
        // The job's own summary and lines stand below and load apart: until both are there, the page still changes height.
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Allowed totals" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Lines, flagged claims first" })).ToContainTextAsync("Open claim 2 in the worksheet");
        var reconciliation = page.GetByRole(AriaRole.Region, new() { Name = "Payment reconciliation" });
        await Expect(reconciliation).ToContainTextAsync("Potential underpayment");

        await Expect(reconciliation.GetByRole(AriaRole.Region, new() { Name = "Codes to check" })).ToContainTextAsync("E0100");

        // The rows load after the summary, both codes with their descriptions.
        await Expect(reconciliation.GetByRole(AriaRole.Region, new() { Name = "Reconciliation rows" })).ToContainTextAsync("TESTCLAIM2");
        await Expect(reconciliation).ToContainTextAsync("1 835 file, 1 provider-level adjustment");
        // Back to top floats over the page and is no part of the report.
        await page.EvaluateAsync("() => { document.querySelector('app-to-top').style.display = 'none'; }");
        return await reconciliation.ScreenshotAsync(Shot());
    }

    /// <summary>
    /// Ask about this price (AI-01) on the priced cane, with a recorded answer: a fact citing the math's first step and
    /// an interpretation, labeled.
    /// </summary>
    private async Task<byte[]> AskAsync()
    {
        await web.AiAsync(true);
        try
        {
            var page = await PricedAsync(1280);
            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            await ask.GetByRole(AriaRole.Button, new() { Name = "Why this payment system?" }).ClickAsync();
            web.Foundry.Answer(new
            {
                answer = new[]
                {
                    new { text = "The cane is durable medical equipment, so Medicare pays it from the DMEPOS fee schedule for the state.", kind = "fact", citations = FirstStep },
                    new { text = "A contractor may read the modifiers on the claim differently.", kind = "interpretation", citations = Array.Empty<string>() },
                },
                noSource = false,
                priceAgain = (object?)null,
            });
            await ask.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
            await Expect(ask.GetByRole(AriaRole.Button, new() { Name = "Source [1]" })).ToBeVisibleAsync();
            return await ask.ScreenshotAsync(Shot());
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    /// <summary>
    /// A web lookup finding (AI-04, ENG-13): the cane on a day in 2025, which no synthetic data covers, a rate found on a
    /// made-up contractor's synthetic page, shown with its source and quote and unchecked until Use this rate is chosen.
    /// </summary>
    private async Task<byte[]> WebLookupAsync()
    {
        const string Quote = "E0100 NU XX 2025-01-01 to 2025-06-30 $123.45 per unit";

        // A made-up contractor, so the made-up rate is credited to no real one.
        Publishers.AddSynthetic("Synthetic Contractor", "contractor.example");
        web.Web.Page(LookupPage, $"Synthetic fee schedule for state XX. {Quote}. Other rows follow.");
        await web.AiAsync(true, webLookup: true);
        try
        {
            var page = await OpenAsync(1280);
            await page.GetByLabel("ZIP code").FillAsync(Zip);
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
            await page.GetByLabel("Line 1 code").FillAsync(Cane);
            await page.GetByLabel("Line 1 modifiers, separated by spaces").FillAsync("NU");
            await page.GetByLabel("Line 1 date of service").FillAsync("2025-02-01");
            await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Look up the rate on the web · Paid lookup" }).ClickAsync();
            var preview = page.GetByRole(AriaRole.Region, new() { Name = "Will be sent to Foundry" });
            web.Foundry.Searched([LookupPage]).Answer(new
            {
                findings = new[]
                {
                    new
                    {
                        passage = "P1", code = Cane, description = (string?)null, amount = "123.45", amountType = "feeSchedule", unit = "per unit",
                        effectiveFrom = "2025-01-01", effectiveTo = "2025-06-30", state = State, locality = (string?)null, setting = "notApplicable",
                        modifiers = NewEquipment, quote = Quote,
                    },
                },
            });
            await preview.GetByRole(AriaRole.Button, new() { Name = "Approve and look up" }).ClickAsync();
            var results = page.GetByRole(AriaRole.Region, new() { Name = "Web lookup results" });
            await Expect(results.GetByLabel("Use this rate")).Not.ToBeCheckedAsync();
            return await results.ScreenshotAsync(Shot());
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    /// <summary>Uploads a file, a CSV unless said otherwise, as its owner and, with priceAll, prices it; returns the job's ID.</summary>
    private async Task<string> JobAsync(string owner, string file, bool priceAll, string type = "text/csv")
    {
        using var client = web.As(owner, "User");
        using var content = new StringContent(file, System.Text.Encoding.UTF8, type);
        using var response = await client.PostAsync(new Uri("/api/v1/jobs" + (priceAll ? "?priceAll=true" : string.Empty), UriKind.Relative), content, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var id = (await response.JsonAsync()).GetProperty("id").GetString()!;
        if (priceAll)
        {
            await web.RunJobsAsync();
        }

        return id;
    }

    /// <summary>First-run setup's first page with the CPT license's synthetic text open (ADM-10, CPT-04).</summary>
    private async Task<byte[]> SetupLicensesAsync()
    {
        await SetUpAsync(false);
        try
        {
            var page = await OpenAsync(1280, "/", "Start pricing in one click", "Admin");
            var cpt = page.GetByRole(AriaRole.Region, new() { Name = "CPT codes and descriptions" });
            await cpt.GetByText("Read the license and what you confirm").ClickAsync();
            await Expect(cpt.Locator("pre")).ToBeVisibleAsync();
            // Back to top shows or not with where the click left the page.
            await page.EvaluateAsync("() => document.querySelectorAll('app-to-top').forEach(e => { e.style.visibility = 'hidden'; })");
            return await page.Locator("main").ScreenshotAsync(Shot());
        }
        finally
        {
            await SetUpAsync(true);
        }
    }

    private async Task SetUpAsync(bool done)
    {
        await using var command = web.Database.Source.CreateCommand(done
            ? """INSERT INTO ops.setting (key, value, updated_by) VALUES ('setup', '{"completedAt": "2026-01-02T00:00:00Z", "completedBy": "test-admin"}', 'test-admin') ON CONFLICT DO NOTHING"""
            : "DELETE FROM ops.setting WHERE key = 'setup'");
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        await web.Services.GetRequiredService<InstanceGates>().RefreshAsync(TestContext.Current.CancellationToken);
    }

    // What floats over the page as it scrolls is left out: it belongs to no part shown.
    private static LocatorScreenshotOptions Shot() => new() { Animations = ScreenshotAnimations.Disabled };

    private async Task<IPage> OpenAsync(int width, string path = "/", string heading = "Price a claim", string? roles = null, string? identity = null)
    {
        // A phone's picture has two pixels a point, as phones do, so its text is sharp where a page shows it small.
        var page = await web.OpenAsync(width, ColorScheme.Light, ReducedMotion.Reduce, identity: identity ?? $"screenshots-{Guid.NewGuid():N}", roles: roles, scale: width < 768 ? 2 : 1);
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync(path);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = heading, Level = 1 })).ToBeVisibleAsync();

        // Pinned fonts: the same on every machine that has the Liberation fonts. Set through the style object, which
        // the Content Security Policy allows.
        await page.EvaluateAsync("""
            async () => {
              document.documentElement.style.setProperty('--font-sans', '"Liberation Sans", sans-serif');
              document.documentElement.style.setProperty('--font-mono', '"Liberation Mono", monospace');
              await document.fonts.ready;
            }
            """);
        return page;
    }

    /// <summary>A worksheet with the cane with NU on <see cref="Day"/> in state XX.</summary>
    private async Task<IPage> ReadyAsync(int width, string? charge = null)
    {
        var page = await OpenAsync(width);
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Cane);
        await page.GetByLabel("Line 1 modifiers, separated by spaces").FillAsync("NU");
        await page.GetByLabel("Line 1 date of service").FillAsync(Day);
        await Expect(page.GetByLabel("Line 1 charge")).ToBeVisibleAsync();

        // The description and the rate come by requests of their own, in any order; a slower machine may still wait for one.
        await Expect(page.Locator(".line .description")).ToHaveTextAsync("Synthetic cane, any material");
        await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Line 1 Medicare rate" })).ToContainTextAsync("$");
        if (charge is not null)
        {
            await page.GetByLabel("Line 1 charge").FillAsync(charge);
        }

        await page.GetByLabel("Line 1 charge").BlurAsync();
        return page;
    }

    private async Task<IPage> PricedAsync(int width, string? charge = null)
    {
        var page = await ReadyAsync(width, charge);
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First).ToBeVisibleAsync();
        return page;
    }

    // The share of pixels whose color differs noticeably, compared in a blank page's canvas; 1 when the sizes differ.
    private async Task<double> DifferenceAsync(byte[] actual, byte[] expected)
    {
        var page = await web.OpenAsync();
        return await page.EvaluateAsync<double>(
            """
            async ([a, b]) => {
              const read = async (base64) => {
                const bytes = Uint8Array.from(atob(base64), (c) => c.charCodeAt(0));
                const image = await createImageBitmap(new Blob([bytes], { type: 'image/png' }));
                const canvas = new OffscreenCanvas(image.width, image.height);
                const context = canvas.getContext('2d');
                context.drawImage(image, 0, 0);
                return context.getImageData(0, 0, image.width, image.height);
              };
              const [x, y] = [await read(a), await read(b)];
              if (x.width !== y.width || x.height !== y.height) {
                return 1;
              }
              let differing = 0;
              for (let i = 0; i < x.data.length; i += 4) {
                const most = Math.max(
                  Math.abs(x.data[i] - y.data[i]),
                  Math.abs(x.data[i + 1] - y.data[i + 1]),
                  Math.abs(x.data[i + 2] - y.data[i + 2]));
                if (most > 48) {
                  differing++;
                }
              }
              return differing / (x.width * x.height);
            }
            """,
            new[] { Convert.ToBase64String(actual), Convert.ToBase64String(expected) });
    }

    /// <summary>
    /// The web app with the code catalog for search, the second equipment release for the date range, and the
    /// administration data, at a fixed public address with every dataset checked at a fixed time.
    /// </summary>
    public sealed class App : WebApp
    {
        /// <summary>Recorded Foundry answers for the AI screenshots; AI is off except while one is captured.</summary>
        public RecordedFoundry Foundry { get; } = new();

        public FakeWeb Web { get; } = new();

        protected override bool Jobs => true;

        /// <summary>Turns AI on or off as an Admin's saved settings would.</summary>
        public async Task AiAsync(bool enabled, bool webLookup = false)
        {
            await using var connection = await Database.Source.OpenConnectionAsync();
            var settings = new BreakingB.Admin.AiSettings
            {
                Enabled = enabled,
                WebLookup = webLookup,
                WebLookupTerms = webLookup ? BreakingB.Admin.LookupTerms.Id : null,
            };
            await BreakingB.Admin.Settings.SaveAsync(connection, BreakingB.Admin.AiSettings.Key, settings, "test-admin");
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Foundry:Endpoint", RecordedFoundry.Endpoint.ToString());
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(new In2026());
                services.AddSingleton(Foundry.Connect());
                services.AddSingleton(_ => new BreakingB.Ai.PageFetcher(new HttpClient(Web), new Pinned()));
            });
        }

        /// <summary>
        /// The server's clock, running from a day of 2026: which prices count as this year's depends on it, and the synthetic
        /// ones are of 2026.
        /// </summary>
        private sealed class In2026 : TimeProvider
        {
            private readonly TimeSpan _back = DateTimeOffset.UtcNow - new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow - _back;
        }

        /// <summary>The time a page is fetched, pinned like the browser's clock, so the screenshot shows the same retrieval date.</summary>
        private sealed class Pinned : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        }

        protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
        {
            ["Mcp:Resource"] = "https://breakingb.example.com/mcp",
            ["Status:GrafanaUrl"] = "https://grafana.example.com/",
        };

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
            await AdminData.SeedAsync(Database.Source);
            // The snapshot's synthetic datasets get rows too, so every dataset shown has been checked.
            await using var command = Database.Source.CreateCommand(
                """
                INSERT INTO release.dataset (id, title, loadable, may_retrieve)
                SELECT id, id, true, true FROM unnest(@ids) AS id
                ON CONFLICT DO NOTHING;
                UPDATE release.dataset SET checked_at = '2026-09-01T06:00:00Z';
                -- The release in use with a finding is of a dataset the instance prices with, and of the year on the screen.
                UPDATE release.release SET dataset_id = 'dmepos', name = '2026 Synthetic', year = 2026, service_dates = '[2026-01-01,2027-01-01)',
                  publisher_date = '2026-08-28', published_at = '2026-08-29T00:00:00Z' WHERE name = '2028 Synthetic';
                UPDATE release.notice SET dataset_id = 'dmepos', message = replace(message, '2028 Synthetic', '2026 Synthetic') WHERE message LIKE '2028 Synthetic%';
                """);
            command.Parameters.AddWithValue("ids", Checked);
            await command.ExecuteNonQueryAsync();
            // Published images name the datasets as their source definitions do (data/sources).
            Services.GetRequiredService<Snapshots>().Use(Repriced with
            {
                Codes = Named(Repriced.Codes),
                Drugs = Named(Repriced.Drugs),
                Equipment = Named(Repriced.Equipment),
                HospitalEnrollments = Named(Repriced.HospitalEnrollments),
                HospitalPairs = Named(Repriced.HospitalPairs),
                HospitalUnitLimits = Named(Repriced.HospitalUnitLimits),
                IppsWageIndex = Named(Repriced.IppsWageIndex),
                Places = Named(Repriced.Places),
                Opps = Through2026(Named(Repriced.Opps)),
                OppsApc = Named(Repriced.OppsApc),
                OppsRule = Named(Repriced.OppsRule),
                OppsHospitals = Named(Repriced.OppsHospitals),
                OppsProviders = Named(Repriced.OppsProviders),
                PractitionerPairs = Named(Repriced.PractitionerPairs),
                PractitionerUnitLimits = Named(Repriced.PractitionerUnitLimits),
                ProviderTaxonomies = Named(Repriced.ProviderTaxonomies),
                SupplierUnitLimits = Named(Repriced.SupplierUnitLimits),
                AddOnEdits = Named(Repriced.AddOnEdits),
            });
        }

        /// <summary>The datasets the Status page shows as checked: the ones the synthetic world loads, and some it does not.</summary>
        private static readonly string[] Checked =
        [
            "ambulance", "anesthesia", "anesthesia-base-units", "dmepos", "hcpcs", "hospital-enrollments", "ipps-wage-index", "ncci-add-on", "ncci-mue-dme-supplier", "ncci-mue-outpatient-hospital", "ncci-mue-practitioner",
            "ncci-ptp-outpatient-hospital", "ncci-ptp-practitioner", "opps", "opps-apc", "opps-hospitals", "opps-rule", "opsf", "part-b-drugs", "physician-fee-schedule", "provider-taxonomy",
            "zip-locality",
        ];

        /// <summary>The dataset with nothing after 2026: on the day the Status page shows, Medicare has published no later year.</summary>
        private static Dataset<T> Through2026<T>(Dataset<T> dataset)
        {
            var end = new DateOnly(2027, 1, 1);
            return dataset with
            {
                Releases = [.. dataset.Releases.Select(r => r with { Serves = [.. r.Serves.Select(d => d.Until > end ? d with { Until = end } : d)] })],
            };
        }

        private static Dataset<T> Named<T>(Dataset<T> dataset)
        {
            var definition = File.ReadLines(Path.Combine(WebApp.Root, "data", "sources", dataset.Id + ".yaml"));
            var title = definition.First(l => l.StartsWith("title: ", StringComparison.Ordinal))["title: ".Length..].Trim().Trim('"');
            return dataset with { Title = title };
        }
    }
}
