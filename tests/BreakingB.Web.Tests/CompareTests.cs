using BreakingB.Api.Tests;
using BreakingB.Pricing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// Historical comparison (EXP-07) and its step chart (DSN-08) in the browser, with <see cref="TestWorld.Repriced"/>:
/// synthetic data in which the cane with NU is $100.00 to June 30, 2026, $110.00 from July 1 in a release that
/// replaces the first, and has no data from January 1, 2027. Each expected amount is arithmetic, not a CMS value.
/// </summary>
public sealed class CompareTests(CompareTests.App web) : IClassFixture<CompareTests.App>
{
    [Theory]
    [InlineData(1280)]
    [InlineData(320)]
    [Trait("Req", "EXP-07")]
    public async Task Two_dates_show_both_amounts_the_difference_and_what_changed(int width)
    {
        var page = await ComparingAsync(width);
        await page.GetByLabel("First date").FillAsync("2026-05-01");
        await page.GetByLabel("Second date").FillAsync("2026-08-01");
        await page.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();

        var row = page.GetByRole(AriaRole.Table, new() { Name = "Allowed amount on both dates" }).GetByRole(AriaRole.Row).Filter(new() { HasText = "line 1" });
        await Expect(row).ToHaveTextAsync(new System.Text.RegularExpressions.Regex($@"{Cane} NU line\s1\s*\$100\.00\s*\$110\.00\s*\+\$10\.00\s*\+10\.0%"));
        await Expect(row.Locator(".up")).ToHaveCountAsync(2);
        await Expect(page.GetByRole(AriaRole.List, new() { Name = "What changed" })).ToContainTextAsync(
            $"{Cane} NU line 1: Synthetic equipment July 2026 replaced Synthetic equipment January 2026: Published amount $100.00 to $110.00");

        // The other way round the rate goes down, with a minus and the other color.
        await page.GetByLabel("First date").FillAsync("2026-08-01");
        await page.GetByLabel("Second date").FillAsync("2026-05-01");
        await page.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();
        await Expect(row).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"\$110\.00\s*\$100\.00\s*−\$10\.00\s*−9\.1%"));
        await Expect(row.Locator(".down")).ToHaveCountAsync(2);
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.Locator("app-compare-dates").ScreenshotAsync(new() { Path = Path.Combine(folder, $"compare-{width}.png") });
        }

        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px: {await page.PastTheEdgeAsync()}");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(320)]
    [Trait("Req", "EXP-07")]
    [Trait("Req", "DSN-08")]
    [Trait("Req", "ENG-11")]
    public async Task A_date_range_draws_a_step_chart_with_its_gap_and_the_same_numbers_in_a_table(int width)
    {
        var page = await ComparingAsync(width);
        await page.GetByLabel("Date range").CheckAsync();
        await page.GetByLabel("From", new() { Exact = true }).FillAsync("2026-01-01");
        await page.GetByLabel("To, up to ten years later").FillAsync("2027-03-31");
        await page.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();

        var chart = page.GetByRole(AriaRole.Img, new() { Name = "Allowed amount, Equipment and supplies" });
        await Expect(chart).ToHaveAttributeAsync(
            "aria-label",
            "Allowed amount, Equipment and supplies. 2026-01-01 to 2026-06-30: $100.00; 2026-07-01 to 2026-12-31: $110.00; 2027-01-01 to 2027-03-31: no estimate.");
        await Expect(page.Locator("app-step-chart line.step")).ToHaveCountAsync(2);
        await Expect(page.Locator("app-step-chart rect.gap")).ToHaveCountAsync(1);
        await Expect(page.GetByText("No comparable estimate")).ToBeVisibleAsync();

        var table = page.GetByRole(AriaRole.Table, new() { Name = "Allowed amount over the range" });
        await Expect(table.GetByRole(AriaRole.Row)).ToHaveCountAsync(4);
        await Expect(table.GetByRole(AriaRole.Row).Nth(3)).ToContainTextAsync("No estimate: Medicare's rates for 2027-01-01 are not loaded");
        // On a phone each row is a card: a column a word wide made rows very tall.
        var cells = await table.GetByRole(AriaRole.Row).Nth(1).EvaluateAsync<double[]>("row => [...row.cells].map(c => Math.round(c.getBoundingClientRect().left))");
        Assert.Equal(width == 320, cells.Distinct().Count() == 1);

        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        Assert.Empty(await page.ViolationsAsync());
    }

    // ADJ-10: a year with one rate for every clinician stands beside each rate of a year that has two, in the table and in the
    // charts. Synthetic: $58.00 in 2025, then $60.00, or $62.00 for a qualifying APM participant.
    [Theory]
    [InlineData(1280, ColorScheme.Light)]
    [InlineData(320, ColorScheme.Dark)]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "DSN-08")]
    [Trait("Req", "EXP-07")]
    public async Task A_year_with_one_physician_rate_is_compared_with_each_rate_of_the_next(int width, ColorScheme scheme)
    {
        web.Services.GetRequiredService<Snapshots>().Use(AcrossTheFirstQualifyingYear);
        try
        {
            var page = await ComparingAsync(width, code: PhysicianService);
            await page.EmulateMediaAsync(new() { ColorScheme = scheme });
            await page.GetByLabel("First date").FillAsync("2025-05-01");
            await page.GetByLabel("Second date").FillAsync("2026-05-01");
            await page.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();

            var rows = page.GetByRole(AriaRole.Table, new() { Name = "Allowed amount on both dates" }).GetByRole(AriaRole.Row);
            await Expect(rows).ToHaveCountAsync(3);
            await Expect(rows.Filter(new() { HasText = "qualifying APM participant" }).GetByRole(AriaRole.Cell)).ToHaveTextAsync(["$58.00", "$62.00", "+$4.00", "+6.9%"]);
            await Expect(rows.Filter(new() { HasText = "other clinician" }).GetByRole(AriaRole.Cell)).ToHaveTextAsync(["$58.00", "$60.00", "+$2.00", "+3.4%"]);

            // What both rates share is said once; each has its own conversion factor.
            var changed = await page.GetByRole(AriaRole.List, new() { Name = "What changed" }).GetByRole(AriaRole.Listitem).AllTextContentsAsync();
            Assert.Equal(changed.Distinct(), changed);
            Assert.Contains(changed, c => c.Contains("Conversion factor 29 to 30", StringComparison.Ordinal));
            Assert.Contains(changed, c => c.Contains("Conversion factor for qualifying Alternative Payment Model participants 29 to 31", StringComparison.Ordinal));
            await page.LookAsync($"qp-years-{width}");
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px: {await page.PastTheEdgeAsync()}");

            await page.GetByLabel("Date range").CheckAsync();
            await page.GetByLabel("From", new() { Exact = true }).FillAsync("2025-07-01");
            await page.GetByLabel("To, up to ten years later").FillAsync("2026-06-30");
            await page.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();
            var charts = page.Locator("app-step-chart").GetByRole(AriaRole.Img);
            await Expect(charts).ToHaveCountAsync(2);
            foreach (var chart in await charts.AllAsync())
            {
                await Expect(chart).ToHaveAttributeAsync("aria-label", new System.Text.RegularExpressions.Regex("2025-07-01 to 2025-12-31: .58.00; 2026-01-01 to 2026-06-30: .6[02].00"));
            }

            await page.LookAsync($"qp-range-{width}");
        }
        finally
        {
            web.Services.GetRequiredService<Snapshots>().Use(Repriced);
        }
    }

    // On a sheet, which nobody can scroll, every column of the comparison is there: a few lines as a table, more as cards.
    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [Trait("Req", "EXP-07")]
    public async Task A_date_range_fits_on_paper(int lines)
    {
        var page = await ComparingAsync(1280, lines);
        await page.GetByLabel("Date range").CheckAsync();
        await page.GetByLabel("From", new() { Exact = true }).FillAsync("2026-01-01");
        await page.GetByLabel("To, up to ten years later").FillAsync("2027-03-31");
        await page.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();
        var box = page.GetByRole(AriaRole.Region, new() { Name = "Allowed amount over the range" });
        await Expect(box).ToBeVisibleAsync();

        // The width a Letter sheet leaves between its margins.
        await page.SetViewportSizeAsync(720, 900);
        await page.EmulateMediaAsync(new() { Media = Media.Print });
        Assert.True(await box.EvaluateAsync<bool>("e => e.scrollWidth <= e.clientWidth + 1 && e.getBoundingClientRect().right <= innerWidth"), "Cut off at the right.");
        await Expect(box).ToContainTextAsync("Synthetic equipment July 2026");
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.PdfAsync(new() { Path = Path.Combine(folder, $"range-{lines}.pdf"), Format = "Letter" });
        }
    }

    [Fact]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "EXP-07")]
    public async Task A_range_over_ten_years_is_refused_with_the_reason_before_it_is_sent()
    {
        var page = await ComparingAsync(1280);
        await page.GetByLabel("Date range").CheckAsync();
        await page.GetByLabel("From", new() { Exact = true }).FillAsync("2026-01-01");
        var to = page.GetByLabel("To, up to ten years later");
        await to.FillAsync("2040-01-01");
        await Expect(to).Not.ToHaveAttributeAsync("aria-invalid", "true");
        await page.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();

        // The server's own check and message (PriceRequestBody), shown on the field and focused; nothing is sent.
        await Expect(to).ToBeFocusedAsync();
        await Expect(to).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(page.Locator("#compare-to-error")).ToHaveTextAsync("A range starts on or before its last day and spans at most ten years.");
        await Expect(page.Locator("app-compare-dates [role=status]")).ToBeEmptyAsync();

        // Once shown, the error goes as soon as the range is right.
        await to.FillAsync("2027-03-31");
        await Expect(page.Locator("#compare-to-error")).ToHaveCountAsync(0);
    }

    /// <summary>The code, the cane with NU unless another is named, priced on 2026-05-01 in state XX, with Compare dates open.</summary>
    private async Task<IPage> ComparingAsync(int width, int lines = 1, string code = Cane)
    {
        var page = await web.OpenAsync(width, identity: $"compare-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByLabel("ZIP code").FillAsync(Zip);
        for (var line = 1; line <= lines; line++)
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
            await page.GetByLabel($"Line {line} code").FillAsync(code);
            await page.GetByLabel($"Line {line} modifiers, separated by spaces").FillAsync(code == Cane ? "NU" : "");
            await page.GetByLabel($"Line {line} date of service").FillAsync("2026-05-01");
        }

        if (code != Cane)
        {
            await page.Locator("#setting").SelectOptionAsync("nonFacility");
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First).ToBeVisibleAsync();
        await page.GetByText("Compare dates", new() { Exact = true }).ClickAsync();
        return page;
    }

    public sealed class App : WebApp
    {
        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            Services.GetRequiredService<Snapshots>().Use(Repriced);
        }
    }
}
