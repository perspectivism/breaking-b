using System.Globalization;
using BreakingB.Api.Tests;
using Microsoft.Playwright;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// Paste rows, CSV import and export (WS-05) in the browser. Codes are HCPCS Level II; the rates, ZIP code and
/// description are <see cref="TestWorld"/>'s and <see cref="TestCatalog"/>'s synthetic ones, so the cane with NU is
/// $100.00 in state XX. The patient name is made up.
/// </summary>
public sealed class ImportTests(ImportTests.App web) : IClassFixture<ImportTests.App>
{
    private const string Day = "2026-05-01";
    private const string Patient = "Pat Example";

    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "WS-05")]
    [Trait("Req", "WS-07")]
    [Trait("Req", "SEC-01")]
    public async Task Pasted_rows_show_a_preview_and_only_valid_pricing_columns_are_added_and_sent(int width)
    {
        var page = await OpenAsync(width);
        var sent = Bodies(page);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Cane);
        await page.WaitForFunctionAsync("sessionStorage.getItem('breakingb.draft') !== null");

        await page.GetByRole(AriaRole.Button, new() { Name = "Paste rows", Exact = true }).ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Paste rows" });
        await dialog.GetByLabel("Rows copied from a spreadsheet, with the column names in the first row").FillAsync(
            $"Patient\tHCPCS\tMod\tDOS\tZIP\n{Patient}\t{Cane}\tNU\t{Day}\t{Zip}\n{Patient}\tE01\tNU\t{Day}\t{Zip}\n");

        var preview = dialog.GetByRole(AriaRole.Region, new() { Name = "Preview" });
        await Expect(preview.GetByRole(AriaRole.Columnheader, new() { Name = "B HCPCS" })).ToBeVisibleAsync();
        await Expect(preview.GetByRole(AriaRole.Row).Filter(new() { HasText = "3" }).Last).ToContainTextAsync("Enter the five-character procedure code.");
        await Expect(preview).Not.ToContainTextAsync(Patient);
        await Expect(dialog.GetByText("Dropped, never sent: Patient.")).ToBeVisibleAsync();
        Assert.Empty(await page.ViolationsAsync());
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        await dialog.GetByRole(AriaRole.Button, new() { Name = "Add 1 of 2 lines" }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(page.GetByLabel("Line 2 code")).ToHaveValueAsync(Cane);

        // Added rows count as typed (ADR 0091): no mark, and the draft keeps them, without the dropped column.
        await Expect(page.GetByText("Imported", new() { Exact = true })).ToHaveCountAsync(0);
        await page.WaitForFunctionAsync("JSON.parse(sessionStorage.getItem('breakingb.draft') ?? '{}').worksheet?.lines?.length === 2");
        Assert.DoesNotContain(Patient, await Draft(page), StringComparison.Ordinal);

        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.Locator("app-line-result")).ToHaveCountAsync(2);
        Assert.All(sent(), body => Assert.DoesNotContain(Patient, body, StringComparison.Ordinal));
        Assert.NotEmpty(sent());
        Assert.False(await page.OverflowsAsync());

        // A refresh brings them back.
        await page.ReloadAsync();
        await Expect(page.GetByText("Your claim was restored")).ToBeVisibleAsync();
        await Expect(page.GetByLabel("Line 2 code")).ToHaveValueAsync(Cane);
    }

    // A claim's 50 lines, each its own question, are asked about 25 at a time: one request each would use up most of the
    // requests a person has in a minute, and the rates and the estimate would wait (API-03). Where the server cannot read one
    // line, it answers none of them, so each is then asked about alone.
    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 52)]
    [Trait("Req", "WS-05")]
    [Trait("Req", "API-03")]
    public async Task Fifty_pasted_lines_are_asked_about_together(bool refused, int expected)
    {
        var page = await OpenAsync();
        var asked = 0;
        await page.RouteAsync("**/api/v1/required-inputs", async route =>
        {
            asked++;
            var several = System.Text.Json.JsonDocument.Parse(route.Request.PostData!).RootElement.GetProperty("lines").GetArrayLength() > 1;
            if (refused && several)
            {
                await route.FulfillAsync(new() { Status = 400, ContentType = "application/problem+json", Body = "{}" });
            }
            else
            {
                await route.ContinueAsync();
            }
        });
        await page.GetByRole(AriaRole.Button, new() { Name = "Paste rows", Exact = true }).ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Paste rows" });
        var rows = Enumerable.Range(0, 50).Select(i => $"{Cane}\tNU\t{new DateOnly(2026, 5, 1).AddDays(i):yyyy-MM-dd}\t{Zip}");
        await dialog.GetByLabel("Rows copied from a spreadsheet, with the column names in the first row").FillAsync("HCPCS\tMod\tDOS\tZIP\n" + string.Join('\n', rows) + "\n");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Add 50 of 50 lines" }).ClickAsync();
        await Expect(page.Locator(".line")).ToHaveCountAsync(50);
        await Expect(page.GetByLabel("Line 1 charge", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(page.GetByLabel("Line 50 charge", new() { Exact = false })).ToBeVisibleAsync();
        await page.WaitForTimeoutAsync(500);
        Assert.Equal(expected, asked);
    }

    // What rows should look like shows before any are chosen or pasted, and can be downloaded, on the worksheet and for a job.
    [Theory]
    [InlineData(1280)]
    [InlineData(320)]
    [Trait("Req", "WS-05")]
    [Trait("Req", "BULK-01")]
    public async Task An_example_of_the_rows_shows_before_importing_and_imports_as_it_is(int width)
    {
        var page = await OpenAsync(width);
        await page.GetByRole(AriaRole.Button, new() { Name = "Paste rows", Exact = true }).ClickAsync();
        var paste = page.GetByRole(AriaRole.Dialog, new() { Name = "Paste rows" });
        await Expect(paste.GetByRole(AriaRole.Region, new() { Name = "Example rows" })).ToContainTextAsync("E0143");
        await LookAsync(page, $"example-paste-{width}");
        await paste.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Import CSV", Exact = true }).ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Import CSV" });
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Choose CSV file" })).ToBeFocusedAsync();
        await Expect(dialog.GetByRole(AriaRole.Region, new() { Name = "Example rows" })).ToContainTextAsync("NU KX");
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        await LookAsync(page, $"example-import-{width}");

        var example = await page.RunAndWaitForDownloadAsync(() => dialog.GetByRole(AriaRole.Button, new() { Name = "Download this example" }).ClickAsync());
        var file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");
        await example.SaveAsAsync(file);
        try
        {
            var chooser = await page.RunAndWaitForFileChooserAsync(() => dialog.GetByRole(AriaRole.Button, new() { Name = "Choose CSV file" }).ClickAsync());
            await chooser.SetFilesAsync(file);
            await Expect(dialog.GetByRole(AriaRole.Region, new() { Name = "Example rows" })).ToHaveCountAsync(0);
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Add 2 of 2 lines" }).ClickAsync();
            await Expect(page.GetByLabel("Line 2 code")).ToHaveValueAsync("A4253");
        }
        finally
        {
            File.Delete(file);
        }

        await page.GotoAsync("/jobs");
        await page.GetByText("See an example CSV file").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Example rows" })).ToContainTextAsync("claim number");
        Assert.False(await page.OverflowsAsync(), $"Bulk jobs scrolls sideways at {width} px.");
        await LookAsync(page, $"example-jobs-{width}", whole: true);
    }

    private static async Task LookAsync(IPage page, string name, bool whole = false)
    {
        if (Environment.GetEnvironmentVariable("LOOK") is { } look)
        {
            await page.WaitForTimeoutAsync(600);
            await page.ScreenshotAsync(new() { Path = Path.Combine(look, $"{name}.png"), FullPage = whole, Animations = ScreenshotAnimations.Disabled });
        }
    }

    [Fact]
    [Trait("Req", "WS-05")]
    [Trait("Req", "RES-04")]
    [Trait("Req", "BULK-07")]
    [Trait("Req", "DESC-05")]
    [Trait("Req", "CODE-06")]
    public async Task An_imported_CSV_file_prices_and_exports_with_leading_zeros_and_the_last_priced_label()
    {
        var page = await OpenAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Import CSV" }).ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Import CSV" });
        var chooser = await page.RunAndWaitForFileChooserAsync(() =>
            dialog.GetByRole(AriaRole.Button, new() { Name = "Choose CSV file" }).ClickAsync());
        await chooser.SetFilesAsync(new FilePayload
        {
            Name = "lines.csv",
            MimeType = "text/csv",
            Buffer = System.Text.Encoding.UTF8.GetBytes(
                $"﻿code,modifier 1,date of service,zip code,charge,notes\r\n{Cane},NU,5/1/2026,{Zip},$120.00,\"=1+1\"\r\n"),
        });

        await Expect(dialog.GetByText("lines.csv")).ToBeVisibleAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Add 1 of 1 line" }).ClickAsync();
        await Expect(page.GetByLabel("Line 1 code")).ToHaveValueAsync(Cane);
        await Expect(page.GetByLabel("Line 1 charge")).ToHaveValueAsync("120.00");

        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First).ToBeVisibleAsync();

        var current = await ExportAsync(page);
        Assert.Equal(Cane, current["code"]);
        Assert.Equal("Synthetic cane, any material", current["description"]);
        Assert.Equal("No CMS coverage indicator is published for this code.", current["coverage"]);
        Assert.Equal(Zip, current["zip"]);
        Assert.Equal("120.00", current["charge"]);
        Assert.Equal("100.00", current["allowed_amount"]);
        Assert.Equal(string.Empty, current["label"]);
        Assert.DoesNotContain(current.Keys, k => k == "notes");

        await page.GetByLabel("Line 1 charge").FillAsync("130.00");
        await Expect(page.GetByText("Last priced estimate")).ToBeVisibleAsync();
        var stale = await ExportAsync(page);
        Assert.Equal("120.00", stale["charge"]);
        Assert.Equal("Last priced estimate", stale["label"]);
        Assert.Equal("requested", stale["estimate"]);
        await Expect(page.GetByText("Exported 1 line.")).ToBeVisibleAsync();
    }

    /// <summary>Exports the estimate and reads the first row by column name.</summary>
    private static async Task<Dictionary<string, string>> ExportAsync(IPage page)
    {
        var download = await page.RunAndWaitForDownloadAsync(() =>
            page.GetByRole(AriaRole.Button, new() { Name = "Export CSV" }).ClickAsync());
        Assert.Equal("breaking-b-estimate.csv", download.SuggestedFilename);
        var text = await File.ReadAllTextAsync(await download.PathAsync());
        Assert.EndsWith("\r\n", text, StringComparison.Ordinal);
        using var parser = new Microsoft.VisualBasic.FileIO.TextFieldParser(new StringReader(text))
        {
            TextFieldType = Microsoft.VisualBasic.FileIO.FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
        };
        parser.SetDelimiters(",");
        var header = parser.ReadFields()!;
        var row = parser.ReadFields()!;
        return header.Zip(row).ToDictionary(p => p.First, p => p.Second);
    }

    [Fact]
    [Trait("Req", "WS-05")]
    [Trait("Req", "DESC-01")]
    public async Task A_pasted_code_is_described_by_a_lookup_that_never_reaches_AI()
    {
        var page = await OpenAsync();
        var sent = Bodies(page);
        await PasteAsync(page, $"HCPCS\tMod\tDOS\n{Cane}\tNU\t{Day}\n", "Add 1 of 1 line");
        await Expect(page.GetByLabel("Line 1 code")).ToHaveValueAsync(Cane);

        // The description lookup for the line's code asks for a lookup by code only (WS-05).
        await Expect(page.GetByText("Synthetic cane").First).ToBeVisibleAsync();
        var lookups = sent().Where(b => b.Contains("/codes/search", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(lookups);
        Assert.All(lookups, b => Assert.Contains("\"byCode\":true", b, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "WS-05")]
    [Trait("Req", "WS-07")]
    public async Task A_pasted_date_is_kept_in_the_draft_on_the_lines_that_take_it()
    {
        var page = await OpenAsync();

        // A row with a date, then a row without one and a typed line, which take the worksheet's date: the pasted one.
        await PasteAsync(page, $"HCPCS\tMod\tDOS\n{Cane}\tNU\t{Day}\n", "Add 1 of 1 line");
        await PasteAsync(page, $"HCPCS\tMod\n{Cane}\tNU\n", "Add 1 of 1 line");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
        await page.GetByLabel("Line 3 code").FillAsync(Cane);
        await Expect(page.GetByLabel("Line 3 date of service")).ToHaveValueAsync(Day);

        // All three count as typed (ADR 0091), so the draft has them.
        await page.WaitForFunctionAsync("d => JSON.parse(sessionStorage.getItem('breakingb.draft') ?? '{}').worksheet?.lines?.filter(l => l.dateOfService === d).length === 3", Day);
    }

    // Rows pasted over a blank line take its place, and lines that gain the same fields are said together
    // (WS-05, WS-06).
    [Fact]
    [Trait("Req", "WS-05")]
    [Trait("Req", "WS-06")]
    public async Task Rows_pasted_over_a_blank_line_take_its_place_and_are_said_together()
    {
        var page = await OpenAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await PasteAsync(page, $"HCPCS\tMod\tDOS\n{Cane}\tNU\t{Day}\n{Cane}\tNU\t{Day}\n", "Add 2 of 2 lines");
        await Expect(page.GetByLabel("Line 2 charge")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Lines" }).Locator(":scope > [role=status]")).ToHaveTextAsync("Lines 1 and 2 now each have a Charge field.");
    }

    private static async Task PasteAsync(IPage page, string rows, string add)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = "Paste rows", Exact = true }).ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Paste rows" });
        await dialog.GetByLabel("Rows copied from a spreadsheet, with the column names in the first row").FillAsync(rows);
        await dialog.GetByRole(AriaRole.Button, new() { Name = add }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
    }

    private async Task<IPage> OpenAsync(int width = 1280)
    {
        var page = await web.OpenAsync(width, identity: $"import-{Guid.NewGuid():N}");

        // The synthetic data covers 2026, so the browser's today, the default date of service, is in it.
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim" })).ToBeVisibleAsync();
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        return page;
    }

    private static Task<string?> Draft(IPage page) =>
        page.EvaluateAsync<string?>("sessionStorage.getItem('breakingb.draft')");

    /// <summary>Every request body the page sends to the API.</summary>
    private static Func<IReadOnlyList<string>> Bodies(IPage page)
    {
        var bodies = new System.Collections.Concurrent.ConcurrentQueue<string>();
        page.Request += (_, request) =>
        {
            if (request.Url.Contains("/api/", StringComparison.Ordinal))
            {
                bodies.Enqueue(request.Url + " " + (request.PostData ?? string.Empty));
            }
        };
        return () => [.. bodies];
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
