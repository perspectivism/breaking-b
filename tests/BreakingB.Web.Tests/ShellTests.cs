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

    [Fact]
    [Trait("Req", "A11Y-01")]
    public async Task The_theme_list_shows_its_focus_ring_for_the_keyboard_and_not_after_a_click()
    {
        var page = await web.OpenAsync(scheme: ColorScheme.Light);
        await page.GotoAsync("/");
        var theme = page.GetByLabel("Theme");
        const string outline = "e => getComputedStyle(e).outlineStyle";

        await theme.ClickAsync();
        Assert.Equal("none", await theme.EvaluateAsync<string>(outline));

        // The list is open after the click; its first key closes it, the next reaches the closed list.
        await page.Keyboard.PressAsync("Escape");
        await page.Keyboard.PressAsync("Shift");
        Assert.Equal("solid", await theme.EvaluateAsync<string>(outline));

        // The theme is in the footer, after the Glossary link.
        await page.GetByRole(AriaRole.Contentinfo).GetByRole(AriaRole.Link, new() { Name = "Glossary" }).FocusAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(theme).ToBeFocusedAsync();
        Assert.Equal("solid", await theme.EvaluateAsync<string>(outline));
    }

    [Fact]
    [Trait("Req", "DSN-01")]
    public async Task A_chosen_theme_applies_at_once_and_is_there_before_the_next_page_draws()
    {
        var page = await web.OpenAsync(scheme: ColorScheme.Light);
        await page.GotoAsync("/");
        var light = await BackgroundAsync(page);

        await page.GetByLabel("Theme").SelectOptionAsync("dark");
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
        await Expect(page.GetByLabel("Theme")).ToHaveValueAsync("dark");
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

        await Expect(dark.GetByLabel("Theme")).ToHaveValueAsync("system");
        Assert.NotEqual(await BackgroundAsync(light), await BackgroundAsync(dark));
    }

    [Fact]
    [Trait("Req", "DSN-03")]
    [Trait("Req", "DSN-06")]
    public async Task The_question_mark_opens_help_with_the_shortcuts_and_the_status_legend()
    {
        var page = await web.OpenAsync();
        await page.GotoAsync("/");
        await page.Keyboard.PressAsync("?");

        var help = page.GetByRole(AriaRole.Dialog, new() { Name = "Help" });
        await Expect(help).ToBeVisibleAsync();
        await Expect(help).ToContainTextAsync("Price or Reprice");
        foreach (var word in new[] { "Priced", "Provisional estimate", "Before edits", "Not covered", "Unavailable" })
        {
            await Expect(help).ToContainTextAsync(word);
        }

        await page.Keyboard.PressAsync("Escape");
        await Expect(help).ToBeHiddenAsync();

        // Search and Ctrl or Cmd+Enter work only on the worksheet, so Help lists them only there.
        await page.GotoAsync("/glossary");
        await page.Keyboard.PressAsync("?");
        await Expect(help).ToContainTextAsync("This help");
        await Expect(help).Not.ToContainTextAsync("Price or Reprice");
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
