using BreakingB.Api.Tests;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Playwright;
using Xunit;

namespace BreakingB.Web.Tests;

/// <summary>
/// The web app's production build, served by the API on a real port with <see cref="TestWorld"/>'s synthetic data,
/// in Chrome for Testing's headless shell: the one in the dev container, or the one BREAKINGB_BROWSER names.
/// </summary>
public class WebApp : ApiFactory
{
    public const string DefaultBrowser = "/opt/chrome-headless-shell/chrome-headless-shell";

    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public WebApp() => UseKestrel(0);

    public Uri Address { get; private set; } = null!;

    public static string Root { get; } = FindRoot();

    public static string WebRoot => Path.Combine(Root, "src", "web", "dist", "web", "browser");

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        Assert.True(File.Exists(Path.Combine(WebRoot, "index.html")), "The web app is not built: run make build.");
        using var client = CreateClient();
        Address = client.BaseAddress!;
        _playwright = await Playwright.CreateAsync();

        // Chrome's own sandbox needs user namespaces, which the dev container does not allow; the browser opens
        // only this test's own server.
        _browser = await _playwright.Chromium.LaunchAsync(new()
        {
            ExecutablePath = Environment.GetEnvironmentVariable("BREAKINGB_BROWSER") ?? DefaultBrowser,
            Args = ["--no-sandbox"],
        });
    }

    public override async ValueTask DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }

        _playwright?.Dispose();
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// A new page, as a person at a width, in a color scheme, recording any Content Security Policy violation. With
    /// an identity, development sign-in signs it in as that account, with the roles given; with touch, it taps as a
    /// phone does.
    /// </summary>
    public async Task<IPage> OpenAsync(
        int width = 1280,
        ColorScheme scheme = ColorScheme.Light,
        ReducedMotion motion = ReducedMotion.NoPreference,
        string? identity = null,
        bool touch = false,
        string? roles = null)
    {
        var headers = new Dictionary<string, string>();
        if (identity is not null)
        {
            headers[Identity.DevelopmentSignIn.IdentityHeader] = identity;
        }

        if (roles is not null)
        {
            headers[Identity.DevelopmentSignIn.RolesHeader] = roles;
        }

        var context = await _browser!.NewContextAsync(new()
        {
            BaseURL = Address.ToString(),
            ViewportSize = new() { Width = width, Height = 800 },
            ColorScheme = scheme,
            ReducedMotion = motion,
            HasTouch = touch,
            ExtraHTTPHeaders = headers.Count == 0 ? null : headers,
        });
        await context.AddInitScriptAsync("""
            window.__violations = [];
            document.addEventListener('securitypolicyviolation', e => window.__violations.push(e.violatedDirective + ' ' + e.blockedURI));
            """);
        return await context.NewPageAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseWebRoot(WebRoot);
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BreakingB.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }
}

public static class Pages
{
    /// <summary>The widths every screen is tested at (RESP-04): two phones, a tablet and a desktop.</summary>
    public static readonly int[] Widths = [320, 375, 768, 1280];

    private static readonly string[] Standards = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"];

    public static async Task<string[]> ViolationsAsync(this IPage page) => await page.EvaluateAsync<string[]>("window.__violations");

    /// <summary>The WCAG 2.2 AA rules axe can check automatically (A11Y-01); evidence, not proof of conformance.</summary>
    public static async Task<AxeResultItem[]> AccessibilityAsync(this IPage page) =>
        (await page.RunAxe(new AxeRunOptions { RunOnly = new RunOnlyOptions { Type = "tag", Values = [.. Standards] } })).Violations;

    /// <summary>Whether the page scrolls sideways (RESP-01, WCAG 1.4.10).</summary>
    public static async Task<bool> OverflowsAsync(this IPage page) =>
        await page.EvaluateAsync<bool>("document.documentElement.scrollWidth > document.documentElement.clientWidth");

    public static string Describe(this IEnumerable<AxeResultItem> violations) =>
        string.Join("\n", violations.Select(v => $"{v.Id}: {v.Help} ({string.Join(", ", v.Nodes.Select(n => n.Target?.ToString()))})"));
}
