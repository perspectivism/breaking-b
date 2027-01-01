using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>The frame of every screen: its security policy, theme, help panel, widths and accessibility.</summary>
public sealed class ShellTests(WebApp web) : IClassFixture<WebApp>
{
    public static TheoryData<string, int, ColorScheme> Screens()
    {
        var data = new TheoryData<string, int, ColorScheme>();
        foreach (var path in new[] { "/", "/no-such-page" })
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

    // The screens' row has its place before sign-in says which there are, so nothing under it moves (DSN-04).
    [Theory]
    [InlineData(320)]
    [InlineData(375)]
    [InlineData(768)]
    [InlineData(1280)]
    [Trait("Req", "DSN-04")]
    public async Task The_page_stays_where_it_is_as_sign_in_ends(int width)
    {
        var page = await web.OpenAsync(width, identity: "still-admin", roles: "Admin,User");
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Navigation, new() { Name = "Main" })).ToBeVisibleAsync();
        var release = new TaskCompletionSource();
        await page.RouteAsync("**/api/v1/account", async route =>
        {
            await release.Task;
            await route.ContinueAsync();
        });
        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        const string Main = "() => document.getElementById('main')?.getBoundingClientRect().top ?? -1";
        await page.WaitForFunctionAsync("() => document.querySelector('.reserve.sections') !== null");
        var before = await page.EvaluateAsync<double>(Main);
        release.SetResult();
        await Expect(page.GetByRole(AriaRole.Navigation, new() { Name = "Main" })).ToBeVisibleAsync();
        Assert.Equal(before, await page.EvaluateAsync<double>(Main), 1.0);
    }

    // A screen shows once it is whole: painted while it is being filled, its lines would drop as what is above them comes. The
    // CPU is slowed, so that the browser paints in between.
    [Fact]
    [Trait("Req", "DSN-04")]
    public async Task The_worksheet_never_drops_as_it_loads()
    {
        for (var n = 0; n < 8; n++)
        {
            var page = await web.OpenAsync(412, identity: $"whole-{n}");
            await page.Context.AddInitScriptAsync("""
                window.__moved = [];
                new PerformanceObserver(list => { for (const e of list.getEntries()) window.__moved.push(e.value.toFixed(3) + ': ' + e.sources.map(s => `${s.node?.localName ?? 'gone'}.${s.node?.className ?? ''}`).join(', ')); })
                  .observe({ type: 'layout-shift', buffered: true });
                """);
            var devtools = await page.Context.NewCDPSessionAsync(page);
            await devtools.SendAsync("Emulation.setCPUThrottlingRate", new() { ["rate"] = 2 + (n % 4) });
            await page.GotoAsync("/");
            await Expect(page.Locator("#clear-worksheet")).ToBeVisibleAsync();
            await page.WaitForTimeoutAsync(400);
            Assert.Empty(await page.EvaluateAsync<string[]>("() => window.__moved"));
            await page.Context.CloseAsync();
        }
    }

    [Fact]
    [Trait("Req", "SEC-07")]
    public async Task The_page_runs_under_its_content_security_policy()
    {
        var page = await web.OpenAsync();
        var response = await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Breaking B" })).ToBeVisibleAsync();

        var policy = await response!.HeaderValueAsync("content-security-policy");
        Assert.NotNull(policy);
        Assert.Contains("script-src 'self' 'nonce-", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        var nonce = System.Text.RegularExpressions.Regex.Match(policy, "'nonce-([^']+)'").Groups[1].Value;
        Assert.NotEmpty(nonce);

        // Angular's scripts and styles carry this response's nonce, and nothing was refused.
        Assert.Equal(nonce, await page.Locator("app-root").GetAttributeAsync("ngcspnonce"));
        // The browser hides nonce attributes from the page, so they are read as properties.
        var nonces = await page.EvaluateAsync<string[]>("[...document.querySelectorAll('script, style')].map(e => e.nonce)");
        Assert.True(nonces.Length > 2);
        Assert.All(nonces, n => Assert.Equal(nonce, n));
        Assert.Empty(await page.ViolationsAsync());
    }

    // The theme switch is in the header on every screen, with the tools (DSN-01).
    [Fact]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "DSN-01")]
    public async Task The_theme_switch_is_in_the_header_and_works_by_keyboard()
    {
        var page = await web.OpenAsync(scheme: ColorScheme.Light);
        await page.GotoAsync("/");
        var theme = page.GetByRole(AriaRole.Banner).GetByRole(AriaRole.Button, new() { Name = "Use the dark theme" });
        await theme.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByRole(AriaRole.Banner).GetByRole(AriaRole.Button, new() { Name = "Use the light theme" })).ToBeFocusedAsync();
        Assert.Equal("dark", await page.EvaluateAsync<string>("document.documentElement.dataset.theme"));
        await Expect(page.GetByRole(AriaRole.Contentinfo).GetByText("Theme")).ToHaveCountAsync(0);
    }

    // Going between screens moves nothing in the header or the Administration menu, whatever each screen's height; the
    // chosen link is marked by a tint alone, and no link is underlined on hover (DSN-03, DSN-04).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "DSN-03")]
    [Trait("Req", "DSN-04")]
    public async Task Choosing_a_screen_moves_no_link(int width)
    {
        var page = await web.OpenAsync(width, identity: $"admin-{Guid.NewGuid():N}", roles: "Admin");
        const string places = """
            selector => [...document.querySelectorAll(selector)].map(a => {
              const r = a.getBoundingClientRect();
              return `${a.textContent.trim()} ${Math.round(r.left * 10)} ${Math.round(r.width * 10)} ${Math.round(r.top + window.scrollY)}`;
            }).join('; ')
            """;
        await page.GotoAsync("/admin/status");
        var menu = page.GetByRole(AriaRole.Navigation, new() { Name = "Administration" });
        await Expect(menu.GetByRole(AriaRole.Link)).Not.ToHaveCountAsync(0);
        Assert.Equal("stable", await page.EvaluateAsync<string>("() => getComputedStyle(document.documentElement).scrollbarGutter"));
        var before = await page.EvaluateAsync<string>(places, "nav a");
        foreach (var name in await menu.GetByRole(AriaRole.Link).AllInnerTextsAsync())
        {
            var link = menu.GetByRole(AriaRole.Link, new() { Name = name, Exact = true });
            await link.HoverAsync();
            Assert.Equal("none", await link.EvaluateAsync<string>("a => getComputedStyle(a).textDecorationLine"));
            await link.ClickAsync();
            await Expect(link).ToHaveAttributeAsync("aria-current", "page");
            Assert.Equal(before, await page.EvaluateAsync<string>(places, "nav a"));

            // Each says what it is for, and when to come to it, under its title.
            await Expect(page.Locator("main h1 + p.intro")).ToBeVisibleAsync();
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.ScreenshotAsync(new() { Path = System.IO.Path.Combine(folder, $"admin-{name.Replace(' ', '-')}-{width}.png") });
            }
        }

        await Expect(page.GetByText("Not sure where to go? Start with Status", new() { Exact = false })).ToBeVisibleAsync();

        var main = page.GetByRole(AriaRole.Navigation, new() { Name = "Main" });
        before = await page.EvaluateAsync<string>(places, "header nav a");
        foreach (var name in await main.GetByRole(AriaRole.Link).AllInnerTextsAsync())
        {
            var link = main.GetByRole(AriaRole.Link, new() { Name = name, Exact = true });
            await link.HoverAsync();
            Assert.Equal("none", await link.EvaluateAsync<string>("a => getComputedStyle(a).textDecorationLine"));
            await link.ClickAsync();
            await Expect(link).ToHaveAttributeAsync("aria-current", "page");
            Assert.Equal(before, await page.EvaluateAsync<string>(places, "header nav a"));
        }
    }

    // Back to top never covers the claim's main button on a phone (WS-09).
    [Fact]
    [Trait("Req", "DSN-03")]
    [Trait("Req", "WS-09")]
    public async Task Back_to_top_stays_clear_of_Price_claim()
    {
        var page = await web.OpenAsync(375);
        await page.GotoAsync("/");
        for (var n = 1; n <= 4; n++)
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        }

        await page.EvaluateAsync("() => window.scrollTo(0, 1000)");
        var top = page.GetByRole(AriaRole.Button, new() { Name = "Back to top" });
        await Expect(top).ToBeVisibleAsync();
        await page.WaitForTimeoutAsync(400);
        var button = (await top.BoundingBoxAsync())!;
        var panel = (await page.Locator("app-price-panel").BoundingBoxAsync())!;
        Assert.True(button.Y + button.Height <= panel.Y, $"Back to top ends at {button.Y + button.Height}, over the panel at {panel.Y}.");
    }

    // Nor when the page grows after the scroll, which brings the panel back under the button without another one (WS-09).
    [Fact]
    [Trait("Req", "DSN-03")]
    [Trait("Req", "WS-09")]
    public async Task Back_to_top_moves_when_the_page_grows_under_it()
    {
        var page = await web.OpenAsync(375);
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.EvaluateAsync(
            """
            () => {
              document.documentElement.style.overflowAnchor = 'none';
              const room = document.createElement('div');
              room.style.height = '3000px';
              document.getElementById('main').append(room);
              window.scrollTo({ top: Math.max(document.querySelector('app-price-panel').parentElement.getBoundingClientRect().bottom, innerHeight) + 100, behavior: 'instant' });
            }
            """);
        var top = page.GetByRole(AriaRole.Button, new() { Name = "Back to top" });
        await Expect(top).ToBeVisibleAsync();
        await page.WaitForTimeoutAsync(400);
        await page.EvaluateAsync("() => { document.querySelector('app-price-panel').parentElement.firstElementChild.style.minHeight = '3000px'; }");
        await page.WaitForFunctionAsync(
            """
            () => {
              const panel = document.querySelector('app-price-panel').getBoundingClientRect();
              const button = document.querySelector('app-to-top button').getBoundingClientRect();
              return panel.top > 0 && panel.top < innerHeight && button.bottom <= panel.top;
            }
            """, null, new() { Timeout = 5000 });
    }

    // Back to top shows past the first screen, and takes the page and the focus to the start (DSN-03).
    [Fact]
    [Trait("Req", "DSN-03")]
    public async Task Back_to_top_shows_once_scrolled_and_returns_to_the_start()
    {
        var page = await web.OpenAsync(375);
        await page.GotoAsync("/glossary");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Glossary", Level = 1 })).ToBeVisibleAsync();
        var top = page.GetByRole(AriaRole.Button, new() { Name = "Back to top" });
        await Expect(top).ToHaveCountAsync(0);
        // The heading stands before the terms come in; until they do there is nothing to scroll.
        await page.WaitForFunctionAsync("() => document.documentElement.scrollHeight > 3 * window.innerHeight");
        await page.EvaluateAsync("() => window.scrollTo(0, document.documentElement.scrollHeight)");
        await top.ClickAsync();
        await Expect(top).ToHaveCountAsync(0);
        await page.WaitForFunctionAsync("() => window.scrollY === 0");
        await Expect(page.Locator("#main")).ToBeFocusedAsync();
    }

    [Fact]
    [Trait("Req", "DSN-01")]
    public async Task A_chosen_theme_applies_at_once_and_is_there_before_the_next_page_draws()
    {
        var page = await web.OpenAsync(scheme: ColorScheme.Light);
        await page.GotoAsync("/");
        var light = await BackgroundAsync(page);

        await page.GetByRole(AriaRole.Button, new() { Name = "Use the dark theme" }).ClickAsync();
        Assert.NotEqual(light, await BackgroundAsync(page));
        Assert.Equal("dark", await page.EvaluateAsync<string>("document.documentElement.dataset.theme"));

        // Before any of the application's own scripts run, the saved theme is already on the page.
        await page.Context.AddInitScriptAsync("""
            document.addEventListener('readystatechange', () => {
              if (document.readyState === 'interactive') window.__themeBeforeApp = document.documentElement.dataset.theme;
            }, { once: true });
            """);
        await page.ReloadAsync();
        Assert.Equal("dark", await page.EvaluateAsync<string>("window.__themeBeforeApp"));
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Use the light theme" })).ToBeVisibleAsync();
        Assert.Empty(await page.ViolationsAsync());
    }

    [Fact]
    [Trait("Req", "DSN-01")]
    public async Task System_follows_the_operating_system()
    {
        var dark = await web.OpenAsync(scheme: ColorScheme.Dark);
        await dark.GotoAsync("/");
        var light = await web.OpenAsync(scheme: ColorScheme.Light);
        await light.GotoAsync("/");

        // Used and used again, the switch goes back to following the system: nothing stays saved.
        await dark.GetByRole(AriaRole.Button, new() { Name = "Use the light theme" }).ClickAsync();
        await dark.GetByRole(AriaRole.Button, new() { Name = "Use the dark theme" }).ClickAsync();
        Assert.Null(await dark.EvaluateAsync<string?>("() => localStorage.getItem('breakingb.theme')"));
        Assert.NotEqual(await BackgroundAsync(light), await BackgroundAsync(dark));
    }

    [Fact]
    [Trait("Req", "DSN-03")]
    [Trait("Req", "DSN-06")]
    public async Task The_question_mark_opens_help_with_the_shortcuts_and_the_status_legend()
    {
        var page = await web.OpenAsync();
        await page.GotoAsync("/");
        // A key pressed before the app has started goes nowhere.
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim", Level = 1 })).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("?");

        var help = page.GetByRole(AriaRole.Dialog, new() { Name = "Help" });
        await Expect(help).ToBeVisibleAsync();
        await Expect(help).ToContainTextAsync("Price claim or Reprice claim");
        foreach (var word in new[] { "Priced", "Priced with earlier rates", "Before edits", "Not covered", "Unavailable" })
        {
            await Expect(help).ToContainTextAsync(word);
        }

        await page.Keyboard.PressAsync("Escape");
        await Expect(help).ToBeHiddenAsync();

        // Search and Ctrl or Cmd+Enter work only on the worksheet, so Help lists them only there.
        await page.GotoAsync("/glossary");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Glossary", Level = 1 })).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("?");
        await Expect(help).ToContainTextAsync("This help");
        await Expect(help).Not.ToContainTextAsync("Price claim or Reprice claim");
        await Expect(help).Not.ToContainTextAsync("Search");
    }

    [Fact]
    public async Task The_header_shows_the_logo_and_name_and_leads_to_the_worksheet()
    {
        var page = await web.OpenAsync();
        await page.GotoAsync("/glossary");
        var brand = page.GetByRole(AriaRole.Banner).GetByRole(AriaRole.Link, new() { Name = "Breaking B", Exact = true });
        await Expect(brand.Locator("img[src=\"favicon.svg\"]")).ToBeVisibleAsync();
        await brand.ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/$"));
    }

    [Theory]
    [MemberData(nameof(Screens))]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "RESP-01")]
    [Trait("Req", "RESP-04")]
    public async Task Every_screen_passes_axe_and_fits_every_width(string path, int width, ColorScheme scheme)
    {
        var page = await web.OpenAsync(width, scheme);
        await page.GotoAsync(path);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToBeVisibleAsync();

        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        Assert.False(await page.OverflowsAsync(), "The page scrolls sideways.");
    }

    [Fact]
    [Trait("Req", "DSN-07")]
    public async Task With_reduced_motion_nothing_animates()
    {
        var page = await web.OpenAsync(motion: ReducedMotion.Reduce);
        await page.GotoAsync("/");
        // A key pressed before the app has started goes nowhere.
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim", Level = 1 })).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("?");
        await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Help" })).ToBeVisibleAsync();

        Assert.Equal(0, await page.EvaluateAsync<int>("document.getAnimations().length"));
        Assert.Equal(0, await page.EvaluateAsync<int>("""
            [...document.querySelectorAll('*')].filter(e => {
              const s = getComputedStyle(e);
              return parseFloat(s.transitionDuration) > 0 || parseFloat(s.animationDuration) > 0;
            }).length
            """));
    }

    private static Task<string> BackgroundAsync(IPage page) => page.EvaluateAsync<string>("getComputedStyle(document.body).backgroundColor");
}
