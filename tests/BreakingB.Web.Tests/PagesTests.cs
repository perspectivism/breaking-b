using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>The About page (LIC-07), the glossary (GLOS-02) and connecting an AI assistant (MCP-06).</summary>
public sealed class PagesTests(WebApp web) : IClassFixture<WebApp>
{
    public static TheoryData<string, int, ColorScheme> Screens()
    {
        var data = new TheoryData<string, int, ColorScheme>();
        foreach (var path in new[] { "/about", "/connect-ai", "/glossary" })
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

        // A source reads as a sentence does: its section, a space, then when it was read.
        Assert.All(await page.Locator(".sources li").AllInnerTextsAsync(), s => Assert.Matches(@"\S \(retrieved \d{4}-\d\d-\d\d\)$", s));
        Assert.DoesNotContain(await page.Locator(".sources li").AllInnerTextsAsync(), s => s.Contains(" ,", StringComparison.Ordinal));
        // On paper the empty search box says nothing, and the footer's words come first, so they take no sheet of their own.
        await page.EmulateMediaAsync(new() { Media = Media.Print });
        await Expect(page.GetByLabel("Search the glossary")).ToBeHiddenAsync();
        Assert.Equal("0px", await page.Locator("main").EvaluateAsync<string>("e => getComputedStyle(e).minHeight"));
        Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('footer.bar').getBoundingClientRect().bottom <= document.querySelector('main').getBoundingClientRect().top"));
        await page.EmulateMediaAsync(new() { Media = Media.Screen });
        await page.GetByLabel("Search the glossary").FillAsync("sequestration");
        await Expect(page.Locator(".entry")).ToHaveCountAsync(1);
        await Expect(page.Locator("#sequestration")).ToContainTextAsync("Sequestration");
        await Expect(count).ToHaveTextAsync($"1 of {all} terms");
    }

    // Anyone who can price finds it in the menu: this instance's own address in each command, and Copy that says so.
    [Fact]
    [Trait("Req", "MCP-06")]
    public async Task Connecting_an_AI_assistant_shows_the_commands_for_this_instance_and_copies_them()
    {
        var page = await web.OpenAsync(identity: $"user-{Guid.NewGuid():N}", roles: "User");
        await page.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Navigation, new() { Name = "Main" }).GetByRole(AriaRole.Link, new() { Name = "AI assistants" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Connect an AI assistant", Level = 1 })).ToBeVisibleAsync();
        var address = new Uri(new Uri(page.Url), "/mcp").ToString();
        var claude = $"claude mcp add --scope user --transport http breaking-b {address}";
        await Expect(page.GetByText(claude, new() { Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByText($"codex mcp add breaking-b --url {address}", new() { Exact = true })).ToBeVisibleAsync();

        var copy = page.GetByRole(AriaRole.Button, new() { Name = "Copy the Claude Code command" });
        await copy.ClickAsync();
        await Expect(copy.Locator("xpath=..").GetByRole(AriaRole.Status)).ToHaveTextAsync("Copied.");
        Assert.Equal(claude, await page.EvaluateAsync<string>("() => navigator.clipboard.readText()"));

        // Development sign-in asks for none, and only an Admin can turn CPT codes on.
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "2. Try a question" })).ToBeVisibleAsync();
        await Expect(page.GetByText("An Admin can turn them on.", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Turn them on under CPT content" })).ToHaveCountAsync(0);
    }

    // On a deployment the commands carry the client ID and signing in is a step; without one, the page says who can help.
    [Fact]
    [Trait("Req", "MCP-06")]
    public async Task With_Microsoft_sign_in_the_commands_carry_the_client_id_or_the_page_says_it_is_not_set_up()
    {
        var page = await web.OpenAsync(identity: $"pages-{Guid.NewGuid():N}");
        var client = "\"00000000-0000-0000-0000-000000000000\"";
        await page.RouteAsync("**/api/v1/mcp-connection", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = $$"""{"address": "https://breaking-b.example.com/mcp", "signIn": true, "clientId": {{client}}, "cptCodes": true}""",
        }));
        await page.GotoAsync("/connect-ai");
        await Expect(page.GetByText("claude mcp add --scope user --transport http --client-id 00000000-0000-0000-0000-000000000000 breaking-b https://breaking-b.example.com/mcp", new() { Exact = false })).ToContainTextAsync("claude mcp login breaking-b");
        await Expect(page.GetByText("codex mcp login breaking-b", new() { Exact = false })).ToContainTextAsync("--oauth-client-id 00000000-0000-0000-0000-000000000000");
        await Expect(page.GetByText("The second line opens Microsoft’s sign-in page", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(page.GetByText("included, under the license an Admin accepted.", new() { Exact = false })).ToBeVisibleAsync();

        client = "null";
        await page.ReloadAsync();
        await Expect(page.GetByText("Microsoft sign-in for assistants is not set up", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(page.GetByText("claude mcp add", new() { Exact = false })).ToHaveCountAsync(0);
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
        else if (path == "/connect-ai")
        {
            await Expect(page.GetByText("claude mcp add", new() { Exact = false })).ToBeVisibleAsync();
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
