using System.Diagnostics;
using System.Text.Json;
using BreakingB.Api.Tests;
using Microsoft.Playwright;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// The performance budgets (DSN-04), from docs/specification/non-functional-requirements.md#design-values, on the
/// production build served with synthetic data. Lab measurements on this machine, not field data. The measuring tests
/// run only in `make budgets` (BREAKINGB_BUDGETS=1), alone, because other tests running at the same time slow the CPU
/// they measure. CI's shared machines differ in speed from run to run, so there (BREAKINGB_PAGE_SPEED=warn) a missed time
/// is a warning on the run; what does not depend on the machine, such as compression and layout shift, still fails.
/// </summary>
public sealed class BudgetTests(BudgetTests.App web) : IClassFixture<BudgetTests.App>
{
    private const double Performance = 0.90;
    private const double Accessibility = 1.0;
    private const double LargestContentfulPaint = 2500;
    private const double CumulativeLayoutShift = 0.1;
    private const double InteractionToNextPaint = 200;

    private static readonly bool Measuring = Environment.GetEnvironmentVariable("BREAKINGB_BUDGETS") == "1";
    private static readonly bool TimesOnlyWarn = Environment.GetEnvironmentVariable("BREAKINGB_PAGE_SPEED") == "warn";

    /// <summary>
    /// Lighthouse on the worksheet as it loads, the median of three runs: its defaults emulate a phone on a slow
    /// network and CPU.
    /// </summary>
    [Fact]
    [Trait("Req", "DSN-04")]
    public async Task The_worksheet_loads_within_the_Lighthouse_budgets()
    {
        Assert.SkipUnless(Measuring, "Measured by make budgets.");
        var url = new Uri(web.Address, "/").ToString();
        var report = await LighthouseAsync(url, $"{Identity.DevelopmentSignIn.IdentityHeader}: budget");

        var failed = string.Join(", ", report.GetProperty("failed").EnumerateArray().Select(a => a.GetString()));
        Timed(
            report.GetProperty("performance").GetDouble() >= Performance,
            $"Performance {report.GetProperty("performance")}: {report.GetProperty("metrics")}; largest element: {report.GetProperty("largestElement")}; shift: {report.GetProperty("cumulativeLayoutShift")}, moved: {report.GetProperty("moved")}; savings: {report.GetProperty("opportunities")}");
        Assert.True(report.GetProperty("accessibility").GetDouble() >= Accessibility, $"Accessibility {report.GetProperty("accessibility")}; failed: {failed}");
        Timed(report.GetProperty("largestContentfulPaint").GetDouble() <= LargestContentfulPaint, $"Largest Contentful Paint {report.GetProperty("largestContentfulPaint")} ms, over {LargestContentfulPaint}");
        Assert.True(report.GetProperty("cumulativeLayoutShift").GetDouble() <= CumulativeLayoutShift, $"Cumulative Layout Shift {report.GetProperty("cumulativeLayoutShift")}; moved: {report.GetProperty("moved")}");
    }

    /// <summary>
    /// Pricing a line and opening the math, with the CPU slowed four times: the slowest interaction is the Interaction to
    /// Next Paint (fewer than 50 interactions), and layout shifts not caused by input add up to the Cumulative Layout Shift.
    /// </summary>
    [Fact]
    [Trait("Req", "DSN-04")]
    public async Task Pricing_responds_and_stays_still_within_the_budgets()
    {
        Assert.SkipUnless(Measuring, "Measured by make budgets.");
        var page = await web.OpenAsync(identity: $"budget-{Guid.NewGuid():N}");
        await page.Context.AddInitScriptAsync("""
            window.__slowest = 0;
            window.__shift = 0;
            window.__moved = [];
            new PerformanceObserver(list => {
              for (const e of list.getEntries()) if (e.interactionId) window.__slowest = Math.max(window.__slowest, e.duration);
            }).observe({ type: 'event', durationThreshold: 16, buffered: true });
            new PerformanceObserver(list => {
              for (const e of list.getEntries()) if (!e.hadRecentInput) {
                window.__shift += e.value;
                const at = r => `${Math.round(r.x)},${Math.round(r.y)} ${Math.round(r.width)}x${Math.round(r.height)}`;
                window.__moved.push(`${e.value.toFixed(3)}: ` + e.sources.map(s => `${s.node?.localName ?? s.node?.parentElement?.localName ?? 'gone'}.${s.node?.className ?? ''} ${at(s.previousRect)} to ${at(s.currentRect)}`).join('; '));
              }
            }).observe({ type: 'layout-shift', buffered: true });
            """);
        var devtools = await page.Context.NewCDPSessionAsync(page);
        await devtools.SendAsync("Emulation.setCPUThrottlingRate", new Dictionary<string, object> { ["rate"] = 4 });
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");

        await page.GetByLabel("ZIP code").FillAsync(Zip);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").PressSequentiallyAsync(Cane);
        await page.GetByLabel("Line 1 modifiers, separated by spaces").PressSequentiallyAsync("NU");
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-05-01");
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Reprice" }).First).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Show the math" }).ClickAsync();
        await Expect(page.Locator("app-math ol").First).ToBeVisibleAsync();

        // Entries arrive after the next paint.
        await page.EvaluateAsync("() => new Promise(r => requestAnimationFrame(() => setTimeout(r, 100)))");
        var slowest = await page.EvaluateAsync<double>("window.__slowest");
        var shift = await page.EvaluateAsync<double>("window.__shift");
        Timed(slowest <= InteractionToNextPaint, $"Interaction to Next Paint {slowest} ms, over {InteractionToNextPaint}");
        Assert.True(shift <= CumulativeLayoutShift, $"Cumulative Layout Shift {shift}; moved: {await page.EvaluateAsync<string>("window.__moved.join('\\n')")}");
    }

    /// <summary>Scripts and styles travel compressed; the page, with its nonce, and API answers never are.</summary>
    [Fact]
    [Trait("Req", "DSN-04")]
    [Trait("Req", "SEC-07")]
    public async Task Scripts_and_styles_are_compressed_and_nothing_else_is()
    {
        var files = Directory.GetFiles(WebApp.WebRoot).Select(Path.GetFileName).ToList();
        var script = files.First(f => f!.StartsWith("main-", StringComparison.Ordinal) && f.EndsWith(".js", StringComparison.Ordinal));
        var style = files.First(f => f!.StartsWith("styles-", StringComparison.Ordinal) && f.EndsWith(".css", StringComparison.Ordinal));
        using var client = web.CreateClient();
        client.DefaultRequestHeaders.Add(Identity.DevelopmentSignIn.IdentityHeader, "budget");

        foreach (var (path, compressed) in new[] { ($"/{script}", true), ($"/{style}", true), ("/", false), ("/api/v1/account", false) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Accept-Encoding", "br, gzip");
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode, $"{path}: {response.StatusCode}");
            Assert.True(response.Content.Headers.ContentEncoding.Count > 0 == compressed, $"{path}: {string.Join(", ", response.Content.Headers.ContentEncoding)}");
            if (path == $"/{script}")
            {
                // As the build compressed it (npm run build), which is smaller than a server can make it on each request.
                var sent = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
                var built = Path.Combine(WebApp.WebRoot, script!);
                Assert.Equal(await File.ReadAllBytesAsync(built + ".br", TestContext.Current.CancellationToken), sent);
                Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
                Assert.Contains("Accept-Encoding", response.Headers.Vary);
                using var unpacked = new MemoryStream();
                await using (var brotli = new System.IO.Compression.BrotliStream(new MemoryStream(sent), System.IO.Compression.CompressionMode.Decompress))
                {
                    await brotli.CopyToAsync(unpacked, TestContext.Current.CancellationToken);
                }

                Assert.Equal(await File.ReadAllBytesAsync(built, TestContext.Current.CancellationToken), unpacked.ToArray());

                // A browser that does not take Brotli still gets it compressed, and one that takes nothing gets it whole.
                foreach (var (accepts, encoding) in new[] { ("gzip", "gzip"), ("br;q=0, gzip", "gzip"), ("identity", "") })
                {
                    using var other = new HttpRequestMessage(HttpMethod.Get, path);
                    other.Headers.Add("Accept-Encoding", accepts);
                    using var answer = await client.SendAsync(other, TestContext.Current.CancellationToken);
                    Assert.Equal(encoding, string.Join(", ", answer.Content.Headers.ContentEncoding));
                }
            }
        }
    }

    /// <summary>A budget that depends on the machine's speed: a failure, or on CI a warning GitHub shows on the run.</summary>
    private static void Timed(bool met, string missed)
    {
        if (TimesOnlyWarn && !met)
        {
            // On a line of its own, as GitHub reads a command only at the start of one.
            Console.Out.Write($"\n::warning title=Page speed (DSN-04)::{missed.ReplaceLineEndings(" ")}\n");
            return;
        }

        Assert.True(met, missed);
    }

    private static async Task<JsonElement> LighthouseAsync(string url, string header)
    {
        var start = new ProcessStartInfo("node")
        {
            ArgumentList = { Path.Combine(WebApp.Root, "scripts", "build", "lighthouse.mjs"), url, header },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode == 0, $"Lighthouse failed: {await errors}");
        return JsonDocument.Parse(await output).RootElement.Clone();
    }

    public sealed class App : WebApp
    {
    }
}
