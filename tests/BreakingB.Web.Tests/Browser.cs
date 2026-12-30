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

    // The windows the test now running has open, and that test.
    private readonly List<IBrowserContext> _open = [];
    private string? _openedBy;

    public WebApp() => UseKestrel(0);

    // The test projects run at once and share the machine, so an answer may take longer than Playwright's five seconds.
    // Speed is measured by make budgets, with nothing else running (DSN-04).
    static WebApp() => Assertions.SetDefaultExpectTimeout(15_000);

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
    /// phone does. The windows of the class's earlier tests are closed first: each keeps its memory and goes on asking
    /// the server for as long as it is open, and hundreds of them slowed CI's machine until it stopped.
    /// </summary>
    public async Task<IPage> OpenAsync(
        int width = 1280,
        ColorScheme scheme = ColorScheme.Light,
        ReducedMotion motion = ReducedMotion.NoPreference,
        string? identity = null,
        bool touch = false,
        string? roles = null,
        float scale = 1)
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

        // The tests of a class run one after another, so what another test opened is no longer used.
        var test = TestContext.Current.Test?.UniqueID;
        if (test != _openedBy)
        {
            foreach (var earlier in _open)
            {
                await earlier.CloseAsync();
            }

            _open.Clear();
            _openedBy = test;
        }

        var context = await _browser!.NewContextAsync(new()
        {
            BaseURL = Address.ToString(),
            ViewportSize = new() { Width = width, Height = 800 },
            ColorScheme = scheme,
            ReducedMotion = motion,
            HasTouch = touch,
            DeviceScaleFactor = scale,
            ExtraHTTPHeaders = headers.Count == 0 ? null : headers,
        });
        _open.Add(context);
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

    /// <summary>Waits until nothing slides or fades, such as a fold that pushes down what is below it.</summary>
    public static Task StillAsync(this IPage page) => page.EvaluateAsync(
        "() => Promise.allSettled(document.getAnimations().filter(a => a.effect?.getComputedTiming().endTime !== Infinity).map(a => a.finished)).then(() => null)");

    /// <summary>Opens a row of a long page (app-fold) by its heading; one already open stays open.</summary>
    public static async Task OpenRowAsync(this IPage page, string heading)
    {
        var row = page.Locator("app-fold > details").Filter(new() { Has = page.GetByRole(AriaRole.Heading, new() { Name = heading, Exact = true }) });
        await row.WaitForAsync();
        if (await row.GetAttributeAsync("open") is null)
        {
            await row.Locator("> summary").ClickAsync();
        }

        await Assertions.Expect(row).ToHaveAttributeAsync("open", "");
    }

    /// <summary>The part of a row (app-fold) that takes the keyboard, found by the heading it holds.</summary>
    public static ILocator SummaryOf(this ILocator heading) => heading.Locator("xpath=ancestor::summary");

    public static async Task<string[]> ViolationsAsync(this IPage page) => await page.EvaluateAsync<string[]>("window.__violations");

    /// <summary>
    /// The WCAG 2.2 AA rules axe can check automatically (A11Y-01); evidence, not proof of conformance. Every screen test
    /// calls it, so it also fails when a control a click acts on shows another cursor than the hand, or than "not allowed"
    /// while disabled (DSN-01).
    /// </summary>
    public static async Task<AxeResultItem[]> AccessibilityAsync(this IPage page)
    {
        // Contrast is checked on the screen at rest: what an action adds fades in for a moment (DSN-07). The end of an
        // animation whose element has left meanwhile never comes, so the wait has a limit.
        await page.EvaluateAsync("() => Promise.race([Promise.allSettled(document.getAnimations().filter(a => a.effect.getComputedTiming().endTime !== Infinity).map(a => a.finished)).then(() => null), new Promise(done => setTimeout(() => done(null), 2000))])");
        var cursors = await page.WrongCursorsAsync();
        Assert.True(cursors.Length == 0, "Wrong cursor: " + string.Join("; ", cursors));
        return (await page.RunAxe(new AxeRunOptions { RunOnly = new RunOnlyOptions { Type = "tag", Values = [.. Standards] } })).Violations;
    }

    /// <summary>
    /// Each visible control a single click acts on whose cursor is not the hand, or "not allowed" while disabled. A
    /// glossary term shows the help cursor: it explains a word rather than acting.
    /// </summary>
    public static async Task<string[]> WrongCursorsAsync(this IPage page) => await page.EvaluateAsync<string[]>("""
        () => {
          const choice = 'input[type=checkbox], input[type=radio]';
          const controls = [...document.querySelectorAll(
            `button, select, summary, [role=option], ${choice}, input[type=file], label`)]
            .filter(e => e.tagName !== 'LABEL' || e.control?.matches(choice));
          return controls
            .filter(e => e.getClientRects().length > 0)
            .flatMap(e => {
              const target = e.tagName === 'LABEL' ? e.control : e;
              const disabled = target.disabled || target.getAttribute('aria-disabled') === 'true';
              const expected = e.matches('button.term') ? 'help' : disabled ? 'not-allowed' : 'pointer';
              const actual = getComputedStyle(e).cursor;
              const name = (e.textContent || e.getAttribute('aria-label') || e.id || '').trim().slice(0, 40);
              return actual === expected ? [] : [`${e.tagName.toLowerCase()} "${name}" shows ${actual}, not ${expected}`];
            });
        }
        """);

    /// <summary>Saves a picture of the whole page to look at, where LOOK names a folder for them.</summary>
    public static async Task LookAsync(this IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"{name}.png"), FullPage = true });
        }
    }

    /// <summary>Whether the page scrolls sideways (RESP-01, WCAG 1.4.10).</summary>
    public static async Task<bool> OverflowsAsync(this IPage page) =>
        await page.EvaluateAsync<bool>("document.documentElement.scrollWidth > document.documentElement.clientWidth");

    /// <summary>What reaches past the right edge, for the message of a test that found the page scrolling sideways.</summary>
    public static async Task<string> PastTheEdgeAsync(this IPage page) =>
        string.Join('\n', await page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('body *')].filter(e => e.getBoundingClientRect().right > document.documentElement.clientWidth + 0.5).filter(e => !e.closest('.scroll') && e.checkVisibility()).map(e => e.tagName + '.' + e.className + ' ' + Math.round(e.getBoundingClientRect().right) + ' ' + e.textContent.trim().slice(0, 40)).slice(0, 15)"));

    public static string Describe(this IEnumerable<AxeResultItem> violations) =>
        string.Join("\n", violations.Select(v => $"{v.Id}: {v.Help} ({string.Join(", ", v.Nodes.Select(n => n.Target?.ToString()))})"));
}
