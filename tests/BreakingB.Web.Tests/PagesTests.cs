using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>The About page (LIC-07) and the glossary (GLOS-02).</summary>
public sealed class PagesTests(WebApp web) : IClassFixture<WebApp>
{
    public static TheoryData<string, int, ColorScheme> Screens()
    {
        var data = new TheoryData<string, int, ColorScheme>();
        foreach (var path in new[] { "/about", "/glossary" })
        {
            foreach (var width in Pages.Widths)
            {
                foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
                {
                    data.Add(path, width, scheme);
                }
            }
        }

        return data;
    }

    [Fact]
    [Trait("Req", "LIC-07")]
    [Trait("Req", "LIC-03")]
    public async Task About_shows_the_notice_the_license_the_build_and_the_CPT_notice()
    {
        var page = await OpenAsync("/");
        await page.GetByRole(AriaRole.Contentinfo).GetByRole(AriaRole.Link, new() { Name = "About" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "About Breaking B" })).ToBeVisibleAsync();

        var notice = await File.ReadAllTextAsync(Path.Combine(WebApp.Root, "NOTICE"), TestContext.Current.CancellationToken);
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Notice" }).Locator("pre")).ToHaveTextAsync(notice.Trim());
        Assert.Contains("provided as is, without warranty of any kind", System.Text.RegularExpressions.Regex.Replace(notice, @"\s+", " "), StringComparison.Ordinal);
        await Expect(page.GetByText("Its results are estimates, not adjudicated payments.", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(page.GetByText("CPT is copyrighted by the American Medical Association.", new() { Exact = false })).ToBeVisibleAsync();

        var build = page.GetByRole(AriaRole.Region, new() { Name = "Source and build" });
        await Expect(build).ToContainTextAsync("Local build");
        // An image not built from a release says so beside its version, here and in the footer.
        await Expect(build).ToContainTextAsync("(local build)");
        await Expect(page.GetByRole(AriaRole.Contentinfo)).ToContainTextAsync("(local build)");
        await Expect(build).ToContainTextAsync("Ask the operator of this instance for its source.");

        await page.GetByRole(AriaRole.Button, new() { Name = "Show the license" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "License text" })).ToContainTextAsync("GNU AFFERO GENERAL PUBLIC LICENSE");
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/about")]
    [InlineData("/glossary")]
    [Trait("Req", "LIC-07")]
    public async Task Every_screen_says_in_its_footer_that_results_are_estimates_provided_as_is(string path)
    {
        var page = await OpenAsync(path);
        await Expect(page.GetByRole(AriaRole.Contentinfo)).ToContainTextAsync("Estimates only, not Medicare payments. Provided as is, without warranty; use at your own risk.");
    }

    [Fact]
    [Trait("Req", "GLOS-02")]
    [Trait("Req", "EXP-04")]
    public async Task The_glossary_is_searchable_and_a_popover_leads_to_its_entry()
    {
        var page = await OpenAsync("/glossary");
        var count = page.GetByRole(AriaRole.Status).Filter(new() { HasText = "terms" });
        await Expect(count).ToContainTextAsync(" of ");
        var all = await page.Locator(".entry").CountAsync();
        Assert.True(all > 10);

        await page.GetByLabel("Search the glossary").FillAsync("sequestration");
        await Expect(page.Locator(".entry")).ToHaveCountAsync(1);
        await Expect(page.Locator("#sequestration")).ToContainTextAsync("Sequestration");
        await Expect(count).ToHaveTextAsync($"1 of {all} terms");
    }

    [Theory]
    [MemberData(nameof(Screens))]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "RESP-01")]
    public async Task Each_page_passes_automated_accessibility_checks_without_sideways_scrolling(string path, int width, ColorScheme scheme)
    {
        var page = await OpenAsync(path, width, scheme);
        if (path == "/about")
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Show the license" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "License text" })).ToBeVisibleAsync();
        }
        else
        {
            await Expect(page.Locator(".entry").First).ToBeVisibleAsync();
        }

        Assert.False(await page.OverflowsAsync(), $"{path} scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        Assert.Empty(await page.ViolationsAsync());
    }

    private async Task<IPage> OpenAsync(string path, int width = 1280, ColorScheme scheme = ColorScheme.Light)
    {
        var page = await web.OpenAsync(width, scheme, identity: $"pages-{Guid.NewGuid():N}");
        await page.GotoAsync(path);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToBeVisibleAsync();
        return page;
    }
}
