using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>Administration in the browser (ADM-01 to ADM-08), for an Admin; everyone else never sees it.</summary>
public sealed class AdminTests(AdminTests.App web) : IClassFixture<AdminTests.App>
{
    private static readonly Dictionary<string, string> Screens = new()
    {
        ["audit"] = "Audit log",
        ["cpt"] = "CPT content",
        ["licenses"] = "Licenses",
        ["releases"] = "Releases",
        ["roles"] = "Roles",
        ["settings"] = "Settings",
        ["sources"] = "Sources",
        ["status"] = "Status",
        ["webhooks"] = "Webhooks",
    };

    // The header with every screen in it: the name and the tools share its first row, the tools at the right.
    [Theory]
    [InlineData("Admin")]
    [InlineData("User")]
    [Trait("Req", "RESP-01")]
    public async Task The_header_keeps_the_name_and_the_tools_on_its_first_row(string role)
    {
        var page = await web.OpenAsync(identity: $"header-{role}", roles: role);
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Navigation, new() { Name = "Main" })).ToBeVisibleAsync();
        foreach (var width in new[] { 320, 375, 768, 1000, 1024, 1140, 1167, 1168, 1280, 1920 })
        {
            await page.SetViewportSizeAsync(width, 800);
            var said = await page.EvaluateAsync<string>("""
                () => {
                  const box = (s) => document.querySelector(s).getBoundingClientRect();
                  const [bar, name, tools, screens] = ['header.bar', '.brand', '.tools', '.sections'].map(box);
                  const middle = (r) => (r.top + r.bottom) / 2;
                  const wrong = [];
                  if (Math.abs(middle(name) - middle(tools)) > 2) wrong.push('the tools are on another row than the name');
                  if (bar.right - tools.right > 40) wrong.push('the tools are not at the right');
                  if (innerWidth >= 1168 && Math.abs(middle(name) - middle(screens)) > 2) wrong.push('the screens are on a row of their own');
                  if (innerWidth >= 375 && bar.height > (innerWidth < 768 ? 145 : 125)) wrong.push('the header has too many rows, ' + bar.height + ' px');
                  return wrong.join('; ') + (wrong.length ? '' : 'ok ' + bar.height);
                }
                """);
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.Locator("header.bar").ScreenshotAsync(new() { Path = Path.Combine(folder, $"header-{role}-{width}.png") });
            }
            Assert.True(said.StartsWith("ok", StringComparison.Ordinal), $"At {width} px as {role}: {said}.");
        }
    }

    public static TheoryData<string, int> ScreensAndWidths()
    {
        var data = new TheoryData<string, int>();
        foreach (var screen in Screens.Keys)
        {
            foreach (var width in Pages.Widths)
            {
                data.Add(screen, width);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ScreensAndWidths))]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "RESP-04")]
    public async Task Each_admin_screen_passes_automated_accessibility_checks_without_sideways_scrolling(string screen, int width)
    {
        var page = await OpenAsync($"/admin/{screen}", width);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync(Screens[screen]);
        await Expect(page.GetByText(new Regex("^\\s*Reading.*…"))).ToHaveCountAsync(0);
        Assert.False(await page.OverflowsAsync(), $"/admin/{screen} scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        Assert.Empty(await page.ViolationsAsync());
    }

    /// <summary>
    /// A page that could not be read offers Try again. The button goes as it reads again, so the heading takes the keyboard.
    /// </summary>
    [Theory]
    [InlineData("/admin/cpt", "admin/cpt", "CPT content")]
    [InlineData("/admin/cpt", "admin/cpt/payment-modifiers", "Payment modifiers and code lists")]
    [InlineData("/admin/documents", "admin/documents", "Documents")]
    [InlineData("/admin/releases", "admin/releases*", "Releases")]
    [InlineData("/admin/settings", "admin/settings", "Settings")]
    [InlineData("/admin/sources", "admin/sources", "Sources")]
    [InlineData("/admin/status", "admin/status", "Status")]
    [InlineData("/admin/webhooks", "admin/webhooks", "Webhooks")]
    [InlineData("/connect-ai", "mcp-connection", "Connect an AI assistant")]
    [InlineData("/data", "catalog", "Medicare data")]
    [InlineData("/jobs", "jobs*", "Your jobs")]
    [InlineData("/jobs/00000000-0000-7000-8000-000000000099", "jobs/00000000-0000-7000-8000-000000000099", "Job not found")]
    [Trait("Req", "A11Y-01")]
    public async Task Try_again_keeps_the_keyboard_on_the_page(string path, string api, string heading)
    {
        var page = await OpenAsync("/admin/roles");
        await page.RouteAsync($"**/api/v1/{api}", route => route.AbortAsync());
        await page.GotoAsync(path);
        var again = page.GetByRole(AriaRole.Button, new() { Name = "Try again" });
        await Expect(again).ToBeVisibleAsync();
        await page.UnrouteAsync($"**/api/v1/{api}");
        await again.PressAsync("Enter");
        await Expect(again).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = heading, Exact = true }).Locator("xpath=ancestor-or-self::*[self::h1 or self::h2 or self::summary]")).ToBeFocusedAsync();
    }

    [Fact]
    [Trait("Req", "ADM-01")]
    public async Task Only_an_admin_finds_administration()
    {
        var page = await web.OpenAsync(identity: $"user-{Guid.NewGuid():N}", roles: "User");
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Administration" })).ToHaveCountAsync(0);
        await page.GotoAsync("/admin/status");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).Not.ToHaveTextAsync("Status");

        var admin = await OpenAsync("/");
        await admin.GetByRole(AriaRole.Link, new() { Name = "Administration" }).ClickAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Status", Level = 1 })).ToBeVisibleAsync();
    }

    [Fact]
    [Trait("Req", "ADM-06")]
    [Trait("Req", "SEC-11")]
    public async Task With_a_sign_in_the_OpenAPI_file_is_downloaded_by_the_page_and_a_failure_is_said()
    {
        var page = await OpenAsync("/admin/setup");
        await page.RouteAsync("**/api/v1/admin/status", async route =>
        {
            var response = await route.FetchAsync();
            var status = System.Text.Json.Nodes.JsonNode.Parse(await response.TextAsync())!;
            status["addresses"]!["signIn"] = true;
            await route.FulfillAsync(new() { Response = response, Body = status.ToJsonString() });
        });
        await page.GotoAsync("/admin/status");
        await page.OpenRowAsync("Tools and addresses");
        var file = page.Locator("app-status-tools").GetByRole(AriaRole.Button, new() { Name = "OpenAPI file" });
        var download = await page.RunAndWaitForDownloadAsync(() => file.ClickAsync());
        Assert.Equal("breaking-b-openapi.json", download.SuggestedFilename);
        Assert.Contains("\"openapi\"", await File.ReadAllTextAsync(await download.PathAsync(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.Locator("app-status-tools").ScreenshotAsync(new() { Path = Path.Combine(folder, "tools-entra.png"), Animations = ScreenshotAnimations.Disabled });
        }

        await page.RouteAsync("**/openapi/v1.json", route => route.FulfillAsync(new() { Status = 401 }));
        await file.ClickAsync();
        await Expect(page.Locator("app-status-tools p.hint[role=status]")).ToHaveTextAsync("The OpenAPI file could not be downloaded. Try again.");
    }

    [Fact]
    [Trait("Req", "ADM-06")]
    public async Task Status_shows_the_addresses_and_the_dates_each_payment_system_can_price()
    {
        var page = await OpenAsync("/admin/status");
        // What each address is for comes first, with a request ready to run; an AI assistant has a page of its own.
        await page.OpenRowAsync("Tools and addresses");
        var tools = page.Locator("app-status-tools");
        await Expect(tools.GetByRole(AriaRole.Heading)).ToHaveTextAsync(["Connect your own program (REST API)", "Connect an AI assistant (MCP server)", "See how the system is running (Grafana)", "Look at the data with SQL (PostgreSQL)"]);
        await Expect(tools).ToContainTextAsync("docker compose exec postgres psql -U breakingb_reader -d breakingb");
        await Expect(tools.Locator(".database")).ToContainTextAsync("5432");
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await tools.Page.WaitForTimeoutAsync(600);
            await tools.ScreenshotAsync(new() { Path = Path.Combine(folder, "tools.png"), Animations = ScreenshotAnimations.Disabled });
        }

        await Expect(tools).ToContainTextAsync("/api/v1");
        await Expect(tools).ToContainTextAsync("Sign-in: none needed on this local instance.");
        await Expect(tools).ToContainTextAsync("\"code\":\"E0100\"");
        await Expect(tools).Not.ToContainTextAsync("YOUR_TOKEN");
        await Expect(tools.GetByRole(AriaRole.Link, new() { Name = "How to connect one" })).ToHaveAttributeAsync("href", "/connect-ai");
        await Expect(tools).ToContainTextAsync("This instance has no Grafana address set.");
        await page.OpenRowAsync("Bulk jobs and Admin role");
        await page.OpenRowAsync("What you can price");
        var dates = page.GetByRole(AriaRole.Region, new() { Name = "Available pricing dates" });
        await Expect(dates.GetByRole(AriaRole.Row)).Not.ToHaveCountAsync(1);
        // Opening one row leaves the others as they were.
        await Expect(tools).ToContainTextAsync("/api/v1");
        await Expect(page.GetByText("1 of Medicare's files is on hold and may need you.", new() { Exact = false })).ToBeVisibleAsync();

        // The files row counts the file the warning does, and its table names it.
        await Expect(page.Locator("details", new() { HasText = "sets of files are in use" }).First).ToContainTextAsync("1 on hold");
        await page.OpenRowAsync("Medicare files");
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Data in use" })).ToContainTextAsync("On hold: ");

        // On a phone or a tablet each set of files is a block that says what its dates are, and no word is broken apart.
        foreach (var width in Pages.Widths)
        {
            await page.SetViewportSizeAsync(width, 800);
            Assert.False(await page.OverflowsAsync(), $"Status scrolls sideways at {width} px.");
            Assert.Equal(width < 800, await page.Locator(".files .narrow").First.IsVisibleAsync());
            var broken = await page.EvaluateAsync<string[]>(
                """
                () => {
                  const cut = [];
                  const walk = document.createTreeWalker(document.querySelector('.files'), NodeFilter.SHOW_TEXT);
                  while (walk.nextNode()) {
                    const node = walk.currentNode;
                    for (const m of node.data.matchAll(/[A-Za-z]+/g)) {
                      const range = document.createRange();
                      range.setStart(node, m.index);
                      range.setEnd(node, m.index + m[0].length);
                      if (new Set([...range.getClientRects()].map((r) => Math.round(r.top))).size > 1) cut.push(m[0]);
                    }
                  }
                  return cut;
                }
                """);
            Assert.True(broken.Length == 0, $"Words are broken at {width} px: {string.Join(", ", broken)}");
            if (Environment.GetEnvironmentVariable("LOOK") is { } look)
            {
                await page.Locator(".files").ScreenshotAsync(new() { Path = Path.Combine(look, $"status-files-{width}.png") });
            }
        }
    }

    // In its first moments the server has not read what it prices with. The page says so, and shows the data once it is
    // read, without a reload: it never says that nothing is loaded (ADM-06).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "ADM-06")]
    public async Task Status_says_the_server_is_starting_and_then_shows_its_data(int width)
    {
        var page = await OpenAsync("/admin/documents");
        await page.SetViewportSizeAsync(width, 900);
        await page.RouteAsync("**/api/v1/admin/status", async route =>
        {
            var response = await route.FetchAsync();
            var body = System.Text.Json.Nodes.JsonNode.Parse(await response.TextAsync())!;
            body["dataRead"] = false;
            body["datasets"] = new System.Text.Json.Nodes.JsonObject { ["bundleId"] = null, ["items"] = new System.Text.Json.Nodes.JsonArray() };
            body["availablePricingDates"] = new System.Text.Json.Nodes.JsonArray();
            await route.FulfillAsync(new() { Response = response, Body = body.ToJsonString() });
        });
        await page.GotoAsync("/admin/status");
        await Expect(page.GetByText("Breaking B just started and is still reading its data.", new() { Exact = false })).ToHaveCountAsync(2);
        await page.OpenRowAsync("Medicare files");
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Data in use" })).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Main)).Not.ToContainTextAsync("0 of 0");
        Assert.False(await page.OverflowsAsync());
        if (Environment.GetEnvironmentVariable("LOOK") is { } look)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(look, $"status-starting-{width}.png") });
        }

        await page.UnrouteAsync("**/api/v1/admin/status");
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Data in use" })).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(page.GetByText("Breaking B just started", new() { Exact = false })).ToHaveCountAsync(0);
    }

    // Documents download after every price file, so a new instance has none for a while: the page says so, shows them as
    // they come in, and leaves out AI analyses while AI is off (AI-06).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "AI-06")]
    public async Task Documents_that_have_not_come_yet_are_explained(int width)
    {
        var page = await OpenAsync("/admin/status");
        await page.SetViewportSizeAsync(width, 800);
        var auto = true;
        await page.RouteAsync("**/api/v1/admin/documents", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = $$"""{"documents":[],"autoDownload":{{(auto ? "true" : "false")}}}""",
        }));
        await page.GotoAsync("/admin/documents");
        await Expect(page.GetByText("They download last, after all of Medicare’s price files", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Analyses" })).ToHaveCountAsync(0);
        Assert.False(await page.OverflowsAsync());
        if (Environment.GetEnvironmentVariable("LOOK") is { } look)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(look, $"documents-none-{width}.png") });
        }

        auto = false;
        await page.ReloadAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Turn them on in Settings, under Data updates" })).ToHaveAttributeAsync("href", "/admin/settings");
    }

    // A long page is a list of rows, each with its answer: every row opens from the keyboard, none closes another, and
    // open or closed they fit a phone and pass the accessibility checks (ADM-02, ADM-06).
    [Theory]
    [InlineData("/admin/status", 320)]
    [InlineData("/admin/status", 1280)]
    [InlineData("/admin/cpt", 320)]
    [InlineData("/admin/cpt", 1280)]
    [InlineData("/admin/licenses", 320)]
    [InlineData("/admin/licenses", 1280)]
    [InlineData("/admin/releases", 320)]
    [InlineData("/admin/releases", 1280)]
    [InlineData("/admin/settings", 320)]
    [InlineData("/admin/settings", 1280)]
    [InlineData("/admin/sources", 320)]
    [InlineData("/admin/sources", 1280)]
    [Trait("Req", "ADM-02")]
    [Trait("Req", "ADM-06")]
    [Trait("Req", "RESP-01")]
    public async Task Rows_open_from_the_keyboard_and_stay_as_the_admin_leaves_them(string path, int width)
    {
        var page = await OpenAsync(path);
        await page.SetViewportSizeAsync(width, 800);
        var rows = page.Locator("app-fold > details");
        if (path == "/admin/releases")
        {
            await page.GetByLabel("Show").SelectOptionAsync("");
        }

        await Expect(rows.First).ToBeVisibleAsync();
        await Expect(page.GetByText("Reading…")).ToHaveCountAsync(0);
        var count = await rows.CountAsync();
        for (var i = 0; i < count; i++)
        {
            await Expect(rows.Nth(i).Locator(".answer")).Not.ToBeEmptyAsync();
        }

        await LookAsync(page, $"{path.Split('/')[^1]}-{width}-closed.png");
        Assert.False(await page.OverflowsAsync(), $"Closed, scrolls sideways at {width} px: {await page.PastTheEdgeAsync()}");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        for (var i = 0; i < count; i++)
        {
            if (await rows.Nth(i).GetAttributeAsync("open") is null)
            {
                await rows.Nth(i).Locator("> summary").PressAsync("Enter");
            }

            await Expect(rows.Nth(i)).ToHaveAttributeAsync("open", "");
        }

        await Expect(page.Locator("app-fold > details[open]")).ToHaveCountAsync(count);
        await LookAsync(page, $"{path.Split('/')[^1]}-{width}-open.png");
        Assert.False(await page.OverflowsAsync(), $"Open, scrolls sideways at {width} px: {await page.PastTheEdgeAsync()}");
        violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        await rows.First.Locator("> summary").PressAsync("Enter");
        await Expect(page.Locator("app-fold > details[open]")).ToHaveCountAsync(count - 1);
    }

    /// <summary>Confirms the question asked before a license is withdrawn.</summary>
    private static Task WithdrawAsync(IPage page, string license) =>
        page.GetByRole(AriaRole.Dialog, new() { Name = $"Withdraw {license}?" }).GetByRole(AriaRole.Button, new() { Name = "Withdraw the license" }).ClickAsync();

    private static async Task LookAsync(IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(folder, name), FullPage = true });
        }
    }

    // Supplying a file answers beside its button, in view even where the button is the last thing in the window, and a long
    // file name breaks rather than widening the page (RESP-01).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "ADM-04")]
    [Trait("Req", "RESP-01")]
    public async Task Supplying_a_file_answers_in_the_releases_own_card(int width)
    {
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        var name = $"{new string('x', 160)}{width}";
        await connection.ExecuteAsync(
            """
            INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
            VALUES ('ambulance', @name, 2029, 'https://www.cms.gov/a', 'https://www.cms.gov/x.zip', 'held', 'discovered', 'file', 'The address ' || @name || ' did not answer.')
            """,
            new { name });
        try
        {
            var page = await OpenAsync("/admin/releases");
            await page.SetViewportSizeAsync(width, 800);
            var card = page.GetByRole(AriaRole.Region, new() { Name = name, Exact = false });
            await page.OpenRowAsync($"Ambulance fee schedule: {name}");
            var supply = card.GetByRole(AriaRole.Button, new() { Name = "Supply the file" });
            await page.SetViewportSizeAsync(width, 400);
            await page.WaitForFunctionAsync(
                "b => { b.scrollIntoView({ block: 'end', behavior: 'instant' }); return Math.abs(window.innerHeight - b.getBoundingClientRect().bottom) < 1; }",
                await supply.ElementHandleAsync());
            await supply.ClickAsync();
            await Expect(card.GetByText("Choose the file first, in the box above.")).ToBeInViewportAsync(new() { Ratio = 1 });
            await Expect(card.GetByLabel("CMS file (ZIP)")).ToBeFocusedAsync();
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px: {await page.PastTheEdgeAsync()}");
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM release.release WHERE name = @name", new { name });
        }
    }

    // Retry all goes away with what it retried, so a keyboard goes on from what it came to (A11Y-01).
    [Fact]
    [Trait("Req", "ADM-04")]
    [Trait("Req", "A11Y-01")]
    public async Task Retry_all_leaves_the_keyboard_at_what_it_came_to()
    {
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
            SELECT 'ambulance', 'Synthetic retry ' || n, 2025, 'https://www.cms.gov/a', 'https://www.cms.gov/retry-' || n || '.zip', 'held', 'discovered', 'link', 'The file could not be downloaded.' FROM generate_series(1, 3) n
            """);
        try
        {
            var page = await OpenAsync("/admin/releases");
            var retry = page.GetByRole(AriaRole.Button, new() { Name = "Retry all 3 that could not be loaded" });
            await retry.FocusAsync();
            await page.Keyboard.PressAsync("Enter");
            await Expect(page.Locator("#releases-notice")).ToContainTextAsync("3 of 3 are tried again at the next data check.");
            await Expect(retry).ToHaveCountAsync(0);
            await Expect(page.Locator("#releases-notice")).ToBeFocusedAsync();

            // Each row stays and says what came of its try, as after Retry in the row: one leaves the list, one is held again.
            await connection.ExecuteAsync(
                """
                UPDATE release.release SET status = 'rejected', held_stage = NULL, held_reason = NULL, held_detail = NULL WHERE name = 'Synthetic retry 1';
                INSERT INTO release.command_outcome (command_id, succeeded, detail)
                  SELECT c.id, true, 'Tried.' FROM ops.release_command c JOIN release.release r ON r.id = c.release_id WHERE r.name IN ('Synthetic retry 1', 'Synthetic retry 2');
                """);
            foreach (var (n, came) in new[] { (1, "Done: rejected."), (2, "Done, but the release is still held for the reason above.") })
            {
                await page.OpenRowAsync($"Ambulance fee schedule: Synthetic retry {n}");
                await Expect(page.GetByRole(AriaRole.Region, new() { Name = $"Ambulance fee schedule: Synthetic retry {n}", Exact = true })).ToContainTextAsync(came, new() { Timeout = 20_000 });
            }
        }
        finally
        {
            await connection.ExecuteAsync(
                """
                DELETE FROM release.command_outcome WHERE command_id IN (SELECT c.id FROM ops.release_command c JOIN release.release r ON r.id = c.release_id WHERE r.name LIKE 'Synthetic retry %');
                DELETE FROM ops.release_command WHERE release_id IN (SELECT id FROM release.release WHERE name LIKE 'Synthetic retry %');
                DELETE FROM release.release WHERE name LIKE 'Synthetic retry %';
                """);
        }
    }

    // Back to top stands above the bar that keeps Save in view, never under it (DSN-03).
    [Theory]
    [InlineData(375)]
    [InlineData(1280)]
    [Trait("Req", "DSN-03")]
    public async Task Back_to_top_stands_above_the_bar_with_Save(int width)
    {
        var page = await OpenAsync("/admin/settings");
        await page.SetViewportSizeAsync(width, 500);
        await Expect(page.Locator(".save-bar")).ToBeVisibleAsync();
        await page.OpenRowAsync("Data updates");
        await page.OpenRowAsync("AI features");
        await page.WaitForTimeoutAsync(400);
        await page.EvaluateAsync("() => window.scrollTo({ top: 620, behavior: 'instant' })");
        var top = page.GetByRole(AriaRole.Button, new() { Name = "Back to top" });
        await Expect(top).ToBeInViewportAsync(new() { Ratio = 1 });
        await page.WaitForTimeoutAsync(400);
        var clear = await page.EvaluateAsync<bool>("() => document.querySelector('app-to-top button').getBoundingClientRect().bottom <= document.querySelector('.save-bar').getBoundingClientRect().top + 1");
        Assert.True(clear, "Back to top lies under the bar with Save.");
    }

    [Fact]
    [Trait("Req", "ADM-04")]
    [Trait("Req", "ADM-05")]
    public async Task A_held_release_shows_its_layout_change_and_an_approval_waits_for_ingestion()
    {
        var page = await OpenAsync("/admin/releases");
        var release = page.GetByRole(AriaRole.Region, new() { Name = "Ambulance fee schedule: 2027 Synthetic" });
        await page.OpenRowAsync("Ambulance fee schedule: 2027 Synthetic");
        await Expect(release).ToContainTextAsync("The file’s layout changed");
        await Expect(release).ToContainTextAsync("Columns gone: RVU_GROUND (number). New columns: GROUND_RVU (number).");
        await Expect(release).ToContainTextAsync("GROUND_RVU: 1.00, 1.75, 2.25");

        // Ingestion approves only a release held for review or a failed check, so a layout change offers no Approve.
        await Expect(release.GetByRole(AriaRole.Button, new() { Name = "Approve" })).ToHaveCountAsync(0);

        // What an action does is said in its release's card, and its buttons wait until ingestion has run it.
        // Rejecting cannot be undone, so it is confirmed with what it does; the second press of a double click, Cancel and
        // Escape send nothing, and focus returns to the button (ADM-04).
        var reject = release.GetByRole(AriaRole.Button, new() { Name = "Reject" });
        var confirm = page.GetByRole(AriaRole.Dialog, new() { Name = "Reject Ambulance fee schedule: 2027 Synthetic?" });
        var commands = 0;
        page.Request += (_, request) => commands += request.Url.EndsWith("/commands", StringComparison.Ordinal) ? 1 : 0;
        // Both presses in the page, so the second comes within the half second however busy the machine is.
        await reject.EvaluateAsync(
            """
            async button => {
              button.focus();
              button.click();
              const second = () => [...document.querySelectorAll('dialog[open] button')].find(b => b.textContent.trim() === 'Reject release');
              while (!second()) await new Promise(done => setTimeout(done));
              second().click();
            }
            """);
        await Expect(confirm).ToContainTextAsync("Breaking B will never price from this release.");
        await Expect(confirm).ToContainTextAsync("This cannot be undone.");
        await Expect(confirm.GetByRole(AriaRole.Button, new() { Name = "Cancel" })).ToBeFocusedAsync();
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        await page.WaitForTimeoutAsync(600);
        await confirm.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(confirm).ToBeHiddenAsync();
        await Expect(reject).ToBeFocusedAsync();
        await reject.ClickAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(confirm).ToBeHiddenAsync();
        Assert.Equal(0, commands);
        await reject.ClickAsync();
        await page.WaitForTimeoutAsync(600);
        await confirm.GetByRole(AriaRole.Button, new() { Name = "Reject release" }).ClickAsync();
        await Expect(release.GetByRole(AriaRole.Status)).ToContainTextAsync("This takes effect at the next data check. This page updates when it is done.");
        await Expect(release).ToContainTextAsync("Rejection waits for the next data check");
        Assert.Equal(1, commands);
        await Expect(release.GetByRole(AriaRole.Button, new() { Name = "Retry" })).ToBeDisabledAsync();

        // The screens are in the header, the current one marked; the worksheet is a click away.
        var main = page.GetByRole(AriaRole.Navigation, new() { Name = "Main" });
        await Expect(main.GetByRole(AriaRole.Link, new() { Name = "Administration" })).ToHaveAttributeAsync("aria-current", "page");
        await main.GetByRole(AriaRole.Link, new() { Name = "Worksheet" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/$"));
        await Expect(main.GetByRole(AriaRole.Link, new() { Name = "Worksheet" })).ToHaveAttributeAsync("aria-current", "page");
        await Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" })).ToBeVisibleAsync();
    }

    [Fact]
    [Trait("Req", "ADM-03")]
    [Trait("Req", "DSN-09")]
    public async Task A_setting_out_of_bounds_shows_its_error_on_leaving_the_field_and_is_not_saved()
    {
        var page = await OpenAsync("/admin/settings");
        await page.OpenRowAsync("Bulk jobs");
        var hours = page.GetByLabel("Keep bulk jobs and their results, in hours (1 to 720)");
        const string Message = "Keep bulk jobs from 1 to 720 hours.";

        // Nothing while typing; the error comes on leaving the field, and goes as soon as the value is right.
        await hours.FillAsync("0");
        await Expect(page.GetByText(Message)).ToHaveCountAsync(0);
        await hours.BlurAsync();
        await Expect(page.GetByText(Message)).ToBeVisibleAsync();
        await Expect(hours).ToHaveAttributeAsync("aria-invalid", "true");
        await hours.FillAsync("48");
        await Expect(page.GetByText(Message)).ToHaveCountAsync(0);

        // Saving out of bounds shows the error, focuses the field and sends nothing.
        await hours.FillAsync("721");
        // In a row closed since, too: it opens for the field to be fixed.
        await page.Locator("summary").Filter(new() { HasText = "Bulk jobs" }).ClickAsync();
        await Expect(hours).ToBeHiddenAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();
        await Expect(hours).ToBeFocusedAsync();
        await Expect(page.GetByText(Message)).ToBeVisibleAsync();
        await Expect(page.GetByText("Saved.")).ToHaveCountAsync(0);
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        // The limits under Data updates are checked the same way; how far back users may load can be left empty.
        await page.OpenRowAsync("Data updates");
        var back = page.GetByLabel("How many earlier years they may load (empty: no limit)");
        await back.FillAsync("-1");
        await back.BlurAsync();
        await Expect(page.GetByText("Enter a whole number of years, or leave it empty for no limit.")).ToBeVisibleAsync();
        await back.FillAsync(string.Empty);
        await Expect(page.GetByText("Enter a whole number of years, or leave it empty for no limit.")).ToHaveCountAsync(0);
        var drop = page.GetByLabel("Warn when a new file drops more than this percent of its rows");
        await Expect(drop).ToHaveValueAsync("10");
        await drop.FillAsync("101");
        await drop.BlurAsync();
        await Expect(page.GetByText("Enter a percent of rows above 0, up to 100.")).ToBeVisibleAsync();
        await Expect(page.GetByLabel("Count a price as a big change when it moves more than this percent")).ToHaveValueAsync("25");
    }

    [Fact]
    [Trait("Req", "ING-13")]
    public async Task A_release_that_changed_far_more_than_usual_is_in_use_and_shows_what_changed_until_an_admin_dismisses_the_note()
    {
        var page = await OpenAsync("/admin/status");
        // It is in use, so no closed row calls it a problem; opened, its file comes first.
        await Expect(page.Locator("summary").Filter(new() { HasText = "Medicare files" })).Not.ToContainTextAsync("large changes");
        await page.OpenRowAsync("Medicare files");
        var finding = page.GetByRole(AriaRole.Region, new() { Name = "Data in use" }).GetByRole(AriaRole.Row).Nth(1);
        await Expect(finding).ToContainTextAsync("In use, and changed far more than usual: 2028 Synthetic");
        await Expect(finding.GetByRole(AriaRole.Link, new() { Name = "See what changed" })).ToBeVisibleAsync();
        await page.Locator("a[href*=\"show=findings\"]").First.ClickAsync();

        await Expect(page.GetByLabel("Show")).ToHaveValueAsync("findings");
        var release = page.GetByRole(AriaRole.Region, new() { Name = "Ambulance fee schedule: 2028 Synthetic" });
        await page.OpenRowAsync("Ambulance fee schedule: 2028 Synthetic");
        // What changed and where to check it come first; how it was checked is folded away.
        await Expect(release).ToContainTextAsync("Far more of this file changed than usual. Breaking B prices with it, and it is not on hold.");
        await Expect(release.GetByRole(AriaRole.Link, new() { Name = "Medicare’s page for this file" })).ToHaveAttributeAsync("href", "https://www.cms.gov/a");
        await Expect(release.GetByText("0 rows added and 3 removed, of 5.")).ToBeHiddenAsync();
        await release.GetByText("Technical details").ClickAsync();
        await Expect(release).ToContainTextAsync("Rows added and removed, rate ambulance (critical): 0 rows added and 3 removed, of 5.");
        await Expect(release).ToContainTextAsync("Amounts changed, rate ambulance (warning):");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        // Rolling back says which dates it changes, and fits a phone; dismissing the note, which can be followed by a rollback, asks nothing.
        await page.SetViewportSizeAsync(320, 800);
        await release.GetByRole(AriaRole.Button, new() { Name = "Roll back" }).ClickAsync();
        var confirm = page.GetByRole(AriaRole.Dialog, new() { Name = "Roll back Ambulance fee schedule: 2028 Synthetic?" });
        await Expect(confirm).ToContainTextAsync("use the release before it, or cannot be priced if there is none.");
        await Expect(confirm.GetByRole(AriaRole.Button, new() { Name = "Roll back release" })).ToBeInViewportAsync(new() { Ratio = 1 });
        Assert.False(await page.OverflowsAsync(), "The question scrolls sideways at 320 px.");
        await page.Keyboard.PressAsync("Escape");
        await page.SetViewportSizeAsync(1280, 800);
        // At once, though ingestion closes the notice later: the note and its button say so, and nothing moves.
        var back = release.GetByRole(AriaRole.Button, new() { Name = "Roll back" });
        async Task<string> PlacesAsync() => await release.EvaluateAsync<string>(
            "r => [r, ...r.querySelectorAll('.actions button')].map(e => { const b = e.getBoundingClientRect(); return [b.x, b.y, b.width, b.height].map(Math.round).join(' '); }).join(' | ')");
        await release.GetByText("Technical details").ScrollIntoViewIfNeededAsync();
        var places = await PlacesAsync();
        await release.GetByRole(AriaRole.Button, new() { Name = "Dismiss this note" }).ClickAsync();
        await Expect(release).ToContainTextAsync("Dismissed. You can still roll it back.");
        await Expect(release).ToContainTextAsync("Note dismissed");
        Assert.Equal(places, await PlacesAsync());
        await Expect(release.GetByRole(AriaRole.Button, new() { Name = "Dismiss this note" })).ToHaveCountAsync(0);
        var done = release.GetByRole(AriaRole.Button, new() { Name = "Dismissed", Exact = true });
        await Expect(done).ToHaveAttributeAsync("aria-disabled", "true");
        await Expect(done).ToBeFocusedAsync();
        await Expect(back).ToBeVisibleAsync();

        // Nor does another page ask for it, without a reload. (Other tests' notices may be open.)
        async Task<string> WorksheetAsync()
        {
            await page.RunAndWaitForResponseAsync(
                () => page.GetByRole(AriaRole.Navigation).First.GetByRole(AriaRole.Link, new() { Name = "Worksheet" }).ClickAsync(),
                "**/api/v1/account");
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim" })).ToBeVisibleAsync();
            return string.Join(' ', await page.Locator(".banner").AllInnerTextsAsync());
        }

        var here = await WorksheetAsync();
        await page.GotoAsync("/admin/status");
        Assert.Equal(await WorksheetAsync(), here);
        await page.GotoAsync("/admin/status");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Needs attention" })).ToBeVisibleAsync();
        await Expect(page.Locator(".attention")).Not.ToContainTextAsync("2028 Synthetic");
        // The audit log says who, not that the status became nothing.
        await page.GotoAsync("/admin/audit");
        var kept = page.GetByRole(AriaRole.Row).Filter(new() { HasText = "Keep" }).Filter(new() { HasText = "2028 Synthetic" }).First;
        await Expect(kept).ToBeVisibleAsync();
        await Expect(kept).Not.ToContainTextAsync("nothing");
    }

    // A file its publisher replaced has two rows of one name: the earlier copy says so and offers nothing. Only an estimate priced
    // as published before the newer one still uses it, and none does when both are the same file.
    [Theory]
    [InlineData(1280, "2026-11-04")]
    [InlineData(320, "2026-11-04")]
    [InlineData(1280, "2026-11-02")]
    [Trait("Req", "ADM-04")]
    [Trait("Req", "ING-22")]
    public async Task A_copy_that_a_newer_one_replaced_says_so_and_has_nothing_to_decide(int width, string newer)
    {
        await using (var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO release.release (dataset_id, name, revision, year, landing_url, link, status, service_dates, publisher_date, published_at)
                SELECT 'ambulance', '2031 Replaced', n, 2031, 'https://www.cms.gov/a', 'https://www.cms.gov/synthetic-2031.zip', 'published',
                  '[2031-01-01,2032-01-01)', CASE n WHEN 1 THEN '2026-11-02' ELSE @newer::date END, make_date(2026, 11, 10 + n)::timestamp AT TIME ZONE 'UTC'
                FROM generate_series(1, 2) n
                ON CONFLICT DO NOTHING
                """,
                new { newer });
            // What the page says is what an estimate priced as published on a day uses.
            Assert.Equal(newer == "2026-11-02" ? 2 : 1, await connection.ExecuteScalarAsync<int>(
                "SELECT r.revision FROM release.active_releases('2026-11-03') a JOIN release.release r USING (id) WHERE r.name = '2031 Replaced'"));
        }

        try
        {
            var page = await OpenAsync("/admin/releases", width);
            await page.GetByLabel("Show").SelectOptionAsync("published");
            var copies = page.GetByRole(AriaRole.Region, new() { Name = "Ambulance fee schedule: 2031 Replaced" });
            await Expect(copies).ToHaveCountAsync(2);
            var (now, earlier) = (copies.Nth(0), copies.Nth(1));
            await Expect(now).ToContainTextAsync("Published");
            await Expect(earlier).ToContainTextAsync("Replaced by a newer copy on 2026-11-12");
            await Expect(earlier).Not.ToContainTextAsync("Published");
            foreach (var copy in (ILocator[])[now, earlier])
            {
                await copy.Locator("summary").First.ClickAsync();
            }

            await Expect(earlier).ToContainTextAsync(newer == "2026-11-02"
                ? "No estimate uses this copy any more: the newer one has a row of its own here."
                : "Only an estimate priced as published before 2026-11-04 still uses this one.");
            await Expect(now.GetByRole(AriaRole.Button, new() { Name = "Roll back" })).ToBeVisibleAsync();
            await Expect(earlier.GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
            Assert.False(await page.OverflowsAsync(), $"The page scrolls sideways at {width} px.");
            await LookAsync(page, $"replaced-{width}.png");
        }
        finally
        {
            await using var connection = await web.Database.Source.OpenConnectionAsync(CancellationToken.None);
            await connection.ExecuteAsync("DELETE FROM release.release WHERE name = '2031 Replaced'");
        }
    }

    // What a release changed the most, as the API gives it (AdminTests of the API cover that): synthetic amounts.
    [Theory]
    [InlineData(1280, false, false, "in 2027 Synthetic were not in this file")]
    [InlineData(320, false, false, "in 2027 Synthetic were not in this file")]
    [InlineData(1280, false, true, "compared from 2027 Synthetic were in no file of this version")]
    [InlineData(1280, true, false, "in the earlier copy of this file were not in the new one")]
    [Trait("Req", "ADM-04")]
    [Trait("Req", "RESP-01")]
    public async Task The_biggest_changes_of_a_release_show_before_and_now_and_what_is_left_out(int width, bool copy, bool part, string said)
    {
        var page = await OpenAsync("/admin/releases?show=findings", width);
        var failing = true;
        await page.RouteAsync("**/api/v1/admin/releases/*/changes", route => failing ? route.AbortAsync() : route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = """
                {"comparedWith":"2027 Synthetic","comparedWithLater":false,"removed":{"count":12,"of":40,"items":["A0426, contractor 00001, locality 01","A0432, contractor 00001, locality 01"],"pairs":PART,"altered":PART2,"withoutCpt":PART,"fromNoPart":PART},"largest":[
                  {"item":"A0430, contractor 00001, locality 01","description":"Synthetic air transport","amount":"Rural","before":"1200.00","now":"5400.50"},
                  {"item":"A0428, contractor 00001, locality 01","description":"Synthetic ground transport","amount":"Urban","before":"250.00","now":"80.00"}],
                 "withoutCpt":true,"page":"https://www.cms.gov/a"}
                """.Replace("PART2", part ? "3" : "0", StringComparison.Ordinal).Replace("PART", part ? "true" : "false", StringComparison.Ordinal).Replace("\"largest\"", $"\"comparedWithEarlierCopy\":{(copy ? "true" : "false")},\"comparedAsPart\":{(part ? "true" : "false")},\"largest\"", StringComparison.Ordinal),
        }));
        await page.ReloadAsync();
        var release = page.GetByRole(AriaRole.Region, new() { Name = "Ambulance fee schedule: 2028 Synthetic" });
        await Expect(release).ToContainTextAsync("Dates of service 2028-01-01 to 2028-12-31");
        // Whichever row the page opened by itself, this one is open now.
        if (await release.Locator("app-fold > details").First.GetAttributeAsync("open") is null)
        {
            await page.OpenRowAsync("Ambulance fee schedule: 2028 Synthetic");
        }

        // One that could not be read says so and is read again on request.
        await Expect(release).ToContainTextAsync("The biggest changes could not be read.");
        failing = false;
        await release.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();
        var row = release.GetByRole(AriaRole.Row).Filter(new() { HasText = "A0430" });
        await Expect(row).ToContainTextAsync("Rural: Synthetic air transport");
        await Expect(row.GetByRole(AriaRole.Cell)).ToHaveTextAsync(["$1,200.00", "$5,400.50"]);
        await Expect(release.Locator("caption")).ToHaveTextAsync(copy ? "Biggest changes since the earlier copy of this file" : "Biggest changes since 2027 Synthetic");
        await Expect(release).ToContainTextAsync("CPT codes changed as much too.");
        await Expect(release).ToContainTextAsync(new Regex($"When this file was loaded on \\d{{4}}-\\d\\d-\\d\\d, 12 of the 40 {(part ? "code pairs" : "items")} {said}: A0426, contractor 00001, locality 01; A0432, contractor 00001, locality 01; and 10 more\\.{(part ? " 3 other pairs were there but changed, such as with an end date\\. CPT codes among them are listed once CPT content is on for the web app, on the CPT content page\\." : "")}"));
        Assert.False(await page.OverflowsAsync(), $"The page scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        await LookAsync(page, $"changes-{width}.png");
    }

    [Fact]
    [Trait("Req", "ADM-02")]
    [Trait("Req", "CPT-04")]
    [Trait("Req", "CPT-10")]
    [Trait("Req", "DSN-09")]
    public async Task An_admin_accepts_the_license_only_with_every_statement_and_then_chooses_channels_and_payment_modifiers()
    {
        // No place chosen yet: the page keeps one that is, such as another test's.
        await using (var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            await connection.ExecuteAsync("DELETE FROM ops.setting WHERE key = 'cpt'");
        }

        var page = await OpenAsync("/admin/cpt");
        var accept = page.GetByRole(AriaRole.Button, new() { Name = "Accept the license" });
        await Expect(page.Locator("pre").First).ToContainTextAsync("Synthetic license text");
        await Expect(accept).ToBeDisabledAsync();
        var statements = page.GetByRole(AriaRole.Group, new() { Name = "Confirm each statement" }).GetByRole(AriaRole.Checkbox);
        var count = await statements.CountAsync();
        Assert.True(count > 0);
        for (var i = 0; i < count; i++)
        {
            await statements.Nth(i).CheckAsync();
        }

        // An end date already past is refused with the server's message before anything is sent (DSN-09).
        var ends = page.GetByLabel("License end date, only if the license states one");
        await ends.FillAsync("2020-01-01");
        await accept.ClickAsync();
        await Expect(ends).ToBeFocusedAsync();
        await Expect(page.Locator("#ends-download-error")).ToContainTextAsync("The license end date has passed.");
        await ends.FillAsync("");
        await Expect(page.Locator("#ends-download-error")).ToHaveCountAsync(0);

        await accept.PressAsync("Enter");
        await Expect(page.GetByText("Accepted by", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(accept).ToBeFocusedAsync();
        // Nothing shows yet, so it says what to do next, with the places preselected (CPT-10, ADR 0067).
        await Expect(page.GetByText("License accepted. Now choose where CPT codes show, below, then save.")).ToBeVisibleAsync();
        await Expect(page.GetByText("Showing now: nowhere", new() { Exact = false })).ToBeVisibleAsync();
        foreach (var place in Cpt.Places)
        {
            await Expect(page.GetByLabel(place, new() { Exact = true })).ToBeCheckedAsync();
            if (place != "Web app")
            {
                await page.GetByLabel(place, new() { Exact = true }).UncheckAsync();
            }
        }

        // MCP needs its own statement too, and saving says so. Allowing it keeps what is ticked and not saved yet.
        var save = page.GetByRole(AriaRole.Button, new() { Name = "Save places" });
        var mcp = page.GetByLabel(Cpt.Places[^1], new() { Exact = true });
        await mcp.CheckAsync();
        await save.ClickAsync();
        await Expect(page.GetByText("Places saved. The MCP server shows CPT codes once you allow it under AI use of CPT content, below.")).ToBeVisibleAsync();
        await mcp.UncheckAsync();
        await page.Locator("#ai-check-mcp").CheckAsync();
        await page.GetByRole(AriaRole.Region, new() { Name = "MCP clients" }).GetByRole(AriaRole.Button, new() { Name = "Allow" }).ClickAsync();
        await Expect(page.GetByText("Showing now: Web app, MCP server.", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(mcp).Not.ToBeCheckedAsync();
        await save.ClickAsync();
        await Expect(page.GetByText("Places saved.", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByText("Showing now: Web app.", new() { Exact = false })).ToBeVisibleAsync();

        // Withdrawn, and accepted again with a place unticked and not saved: what shows is what was saved, and it says so.
        await page.GetByRole(AriaRole.Button, new() { Name = "Withdraw the license" }).PressAsync("Enter");
        await WithdrawAsync(page, "the CPT license");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Accept the license" })).ToBeFocusedAsync();
        await page.GetByLabel("Bulk results and exports", new() { Exact = true }).CheckAsync();
        for (var i = 0; i < count; i++)
        {
            await statements.Nth(i).CheckAsync();
        }

        await accept.ClickAsync();
        await Expect(page.GetByText("License accepted. CPT codes show in the places saved before. Save places, below, to use the ones ticked now.")).ToBeVisibleAsync();
        await Expect(page.GetByText("Showing now: Web app.", new() { Exact = false })).ToBeVisibleAsync();
        await page.GetByLabel("Bulk results and exports", new() { Exact = true }).UncheckAsync();

        // The payment modifiers, CPT content, show once it is in force: what the manual says, to confirm all at once.
        var unusual = page.GetByRole(AriaRole.Row).Filter(new() { HasText = "Unusual services" });
        await Expect(unusual).ToContainTextAsync("QC");
        await Expect(unusual).ToContainTextAsync("Waits for you to save it");
        // The many rules nothing is known for yet ask for nothing, so they are folded under those with a list.
        var bilateral = page.GetByRole(AriaRole.Row).Filter(new() { HasText = "Bilateral procedure" });
        await Expect(bilateral).ToHaveCountAsync(0);
        await page.GetByText("rules without a list: not read yet", new() { Exact = false }).ClickAsync();
        await Expect(bilateral).ToContainTextAsync("Not read yet: Claims Processing Manual, chapter 23");
        await page.GetByText("rules without a list: not read yet", new() { Exact = false }).ClickAsync();
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        await Expect(unusual.GetByRole(AriaRole.Link, new() { Name = "Read it in Medicare’s document" })).ToHaveAttributeAsync("href", "https://www.cms.gov/synthetic-chapter-12.pdf#page=7");
        var saves = page.GetByRole(AriaRole.Button, new() { Name = "Save the lists" });
        await page.GetByLabel("Use for Unusual services").FillAsync("QC, QD");
        await saves.ClickAsync();
        // Said beside the button that was pressed, not above the long table.
        await Expect(page.Locator("#lists-saved")).ToContainTextAsync("Unusual services takes one modifier");
        await Expect(page.Locator("#lists-saved")).ToBeInViewportAsync();

        // A list Medicare names something for is never saved blank unasked: its claims would not be priced.
        await page.GetByLabel("Use for Unusual services").FillAsync("");
        await Expect(unusual).ToContainTextAsync("Blank: a claim that needs this list is not priced.");
        await saves.ClickAsync();
        var asked = page.GetByRole(AriaRole.Alert).Filter(new() { HasText = "Nothing is saved yet." });
        await Expect(asked).ToContainTextAsync("Unusual services");
        // What was refused before says nothing about the question asked now.
        await Expect(page.Locator("#lists-saved")).ToBeEmptyAsync();
        await asked.GetByRole(AriaRole.Button, new() { Name = "Save blank" }).ClickAsync();
        await Expect(unusual).ToContainTextAsync("Saved blank");
        await Expect(page.GetByText("1 list is saved blank although Medicare names", new() { Exact = false })).ToBeVisibleAsync();

        // One button takes Medicare's for every list that waits, and says under it what it does.
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Use Medicare’s list and save" })).ToHaveAccessibleDescriptionAsync(new System.Text.RegularExpressions.Regex("^Copies the codes and modifiers from Medicare’s documents"));
        await page.GetByRole(AriaRole.Button, new() { Name = "Use Medicare’s list and save" }).ClickAsync();
        await Expect(page.GetByText("Pricing uses these lists within a minute", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(unusual).ToContainTextAsync("In use");
        await Expect(page.GetByLabel("Use for Unusual services")).ToHaveValueAsync("QC");

        // Medicare changes its list: what was added and removed, against which version, and a way to take it.
        await using (var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            await using var change = new Npgsql.NpgsqlCommand(
                """
                DELETE FROM release.payment_modifier_reading WHERE role = 'no-adjustment';
                INSERT INTO release.payment_modifier_reading (version_id, role, modifiers, words, section, page)
                  SELECT id, 'no-adjustment', '{QB,QF}', 'Synthetic: -QB and -QF', '20.5', 7 FROM release.document_version WHERE document_id = 'claims-manual-12';
                """,
                connection);
            await change.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await page.ReloadAsync();
        // A list that waits opens its row by the time the page is read.
        var changed = page.GetByRole(AriaRole.Row).Filter(new() { HasText = "No change to the fee schedule amount" });
        await Expect(changed).ToContainTextAsync("Medicare changed its list");
        await Expect(changed.Locator("dl.changed-list")).ToContainTextAsync("AddedQFRemovedQA", new() { UseInnerText = false });
        await Expect(changed).ToContainTextAsync("Pricing still uses the list saved");
        violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        Assert.False(await page.OverflowsAsync());
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(folder, "lists.png"), FullPage = true });
        }

        await changed.GetByRole(AriaRole.Button, new() { Name = "Use Medicare’s list for No change to the fee schedule amount" }).PressAsync("Enter");
        await Expect(changed.GetByText("Medicare’s list is filled in. Choose Save the lists to finish.")).ToBeFocusedAsync();
        await saves.ClickAsync();
        await Expect(changed).ToContainTextAsync("In use");
        await Expect(changed.Locator("dl.changed-list")).ToHaveCountAsync(0);

        // A list Medicare no longer names: the way out is in its row, and what it leaves is not called unread.
        await using (var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            await connection.ExecuteAsync("UPDATE release.payment_modifier_reading SET modifiers = '{}', words = NULL, section = NULL, page = NULL WHERE role = 'no-adjustment'");
        }

        await page.ReloadAsync();
        await Expect(changed).ToContainTextAsync("No longer named in");
        await changed.GetByRole(AriaRole.Button, new() { Name = "Clear this list for No change to the fee schedule amount" }).PressAsync("Enter");
        await Expect(changed.GetByText("Cleared. Choose Save the lists to finish.")).ToBeFocusedAsync();
        await saves.ClickAsync();
        await Expect(page.Locator("#lists-saved")).ToContainTextAsync("Saved.");
        await page.GetByText("rules without a list", new() { Exact = false }).ClickAsync();
        await Expect(changed).ToContainTextAsync("Not named by Medicare");

        // The license needs nothing, so its row is closed and says who accepted it.
        await Expect(page.Locator("summary").Filter(new() { HasText = "License" }).First).ToContainTextAsync("Accepted by");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Withdraw the license" })).ToBeHiddenAsync();
        await page.OpenRowAsync("License");
        await page.GetByRole(AriaRole.Button, new() { Name = "Withdraw the license" }).ClickAsync();
        await WithdrawAsync(page, "the CPT license");
        await Expect(page.GetByText("Showing now: nowhere", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(page.GetByText("Shown once CPT content is in force", new() { Exact = false })).ToBeVisibleAsync();
    }

    [Fact]
    [Trait("Req", "CPT-04")]
    [Trait("Req", "CPT-05")]
    [Trait("Req", "CPT-10")]
    [Trait("Req", "CPT-11")]
    [Trait("Req", "ADM-10")]
    public async Task An_admin_accepts_every_ticked_license_at_once_and_can_withdraw_each()
    {
        // No place chosen yet: the page keeps one that is, such as another test's.
        await using (var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            await connection.ExecuteAsync("DELETE FROM ops.setting WHERE key = 'cpt'");
        }

        // The saved places are slow to come: nothing can be ticked before they do, so they never undo a tick. A Foundry
        // resource is connected.
        var page = await web.OpenAsync(identity: $"admin-{Guid.NewGuid():N}", roles: "Admin");
        var arrives = new TaskCompletionSource();
        await page.RouteAsync("**/api/v1/admin/cpt", async route =>
        {
            await arrives.Task;
            var response = await route.FetchAsync();
            await route.FulfillAsync(new() { Response = response, Body = (await response.TextAsync()).Replace("\"foundryConnected\":false", "\"foundryConnected\":true", StringComparison.Ordinal) });
        });
        await page.GotoAsync("/admin/licenses");
        await Expect(page.GetByText("Reading…")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Checkbox)).ToHaveCountAsync(0);
        arrives.SetResult();
        var accept = page.GetByRole(AriaRole.Button, new() { Name = "Accept selected and load data" });
        var cpt = page.GetByRole(AriaRole.Region, new() { Name = "CPT codes and descriptions" });
        var dental = page.GetByRole(AriaRole.Region, new() { Name = "Dental codes and descriptions" });
        // Each text is folded until asked for, and none is ticked to begin with.
        await cpt.GetByText("Read the license").ClickAsync();
        await Expect(cpt.Locator("pre")).ToContainTextAsync("Synthetic license text");
        await dental.GetByText("Read the license").ClickAsync();
        await Expect(dental.Locator("pre")).ToContainTextAsync("American Dental Association");
        await Expect(accept).ToBeDisabledAsync();

        // One box accepts a license and confirms the statements listed beside it (CPT-04, ADR 0063).
        var dentalBox = dental.GetByLabel("I accept: Dental codes and descriptions");
        await Expect(dentalBox).Not.ToBeCheckedAsync();
        await Expect(dental.Locator(".confirms li")).ToHaveCountAsync(2);
        await dentalBox.CheckAsync();
        await Expect(accept).ToBeEnabledAsync();

        // Where CPT content shows is asked once its license is ticked, which preselects them (CPT-10, ADR 0067). What
        // MCP needs confirmed stands beside the button while MCP is ticked, and only then (CPT-05).
        var places = page.GetByLabel("Web app", new() { Exact = true });
        await Expect(places).ToHaveCountAsync(0);
        await cpt.GetByLabel("I accept: CPT codes and descriptions").CheckAsync();
        foreach (var place in Cpt.Places)
        {
            await Expect(page.GetByLabel(place, new() { Exact = true })).ToBeCheckedAsync();
        }

        await Expect(page.GetByText("The button below also confirms:")).ToBeVisibleAsync();
        var statement = page.GetByText("I confirm that sending CPT content to MCP clients is permitted", new() { Exact = false });
        await Expect(statement).ToBeVisibleAsync();
        // Foundry's too, under a new license: the one before took its permission with it.
        var foundry = page.GetByLabel("Let your Microsoft Foundry models use CPT content");
        var models = page.GetByText("I confirm that sending CPT content to the Foundry models", new() { Exact = false });
        await Expect(models).ToBeVisibleAsync();
        await foundry.UncheckAsync();
        await Expect(models).ToHaveCountAsync(0);
        await foundry.CheckAsync();
        await Expect(models).ToBeVisibleAsync();
        // And web lookup's, whether or not it is on yet.
        var lookup = page.GetByLabel("Let web lookup use CPT content");
        var searches = page.GetByText("I confirm that sending CPT content to the web search service", new() { Exact = false });
        await Expect(searches).ToBeVisibleAsync();
        await lookup.UncheckAsync();
        await Expect(searches).ToHaveCountAsync(0);
        await lookup.CheckAsync();
        await Expect(searches).ToBeVisibleAsync();
        await page.GetByLabel("MCP server", new() { Exact = false }).UncheckAsync();
        await Expect(statement).ToHaveCountAsync(0);
        await page.GetByLabel("MCP server", new() { Exact = false }).CheckAsync();
        await Expect(statement).ToBeVisibleAsync();
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        if (Environment.GetEnvironmentVariable("LOOK") is { } look)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(look, "licenses.png"), FullPage = true });
        }

        // The whole of it is saved, or nothing: with the database's disk full, every tick is there to try again.
        await using (var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            await connection.ExecuteAsync("""
                CREATE FUNCTION ops.full_for_a_test() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'The disk is full, for a test' USING ERRCODE = 'disk_full';
                END $$;
                CREATE TRIGGER full_for_a_test BEFORE INSERT ON ops.ai_attestation FOR EACH ROW WHEN (NEW.destination = 'mcp') EXECUTE FUNCTION ops.full_for_a_test();
                """);
            try
            {
                await accept.PressAsync("Enter");
                await Expect(page.GetByText("The database is unavailable.", new() { Exact = false })).ToBeVisibleAsync();
                await Expect(accept).ToBeEnabledAsync();
                await Expect(cpt.GetByLabel("I accept: CPT codes and descriptions")).ToBeCheckedAsync();
                await Expect(statement).ToBeVisibleAsync();
                Assert.Equal(0, await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM ops.license_acceptance WHERE license = 'ada' AND withdrawn_at IS NULL"));
            }
            finally
            {
                await connection.ExecuteAsync("DROP FUNCTION ops.full_for_a_test() CASCADE");
            }

            // A text that changed meanwhile: the new one shows, only its own tick goes, and the places ticked stay.
            // Its row was closed since, ticked, which it says; the new text opens it.
            await page.GetByLabel("Web app", new() { Exact = true }).UncheckAsync();
            await foundry.UncheckAsync();
            await cpt.Locator("summary").First.ClickAsync();
            await Expect(cpt.Locator("summary").First).ToContainTextAsync("Ticked, not accepted yet");
            await connection.ExecuteAsync("INSERT INTO release.license_text (sha256, source_url, body, license, first_read_at, last_read_at) SELECT repeat('8', 64), source_url, 'Synthetic license text, changed', license, at, at FROM (SELECT source_url, license, greatest(now(), last_read_at) + interval '1 minute' AS at FROM release.license_text WHERE license = 'ama' ORDER BY last_read_at DESC LIMIT 1) newest");
            await accept.PressAsync("Enter");
            await Expect(page.GetByText("the text has changed since you opened it. Read the new text.", new() { Exact = false })).ToBeVisibleAsync();
            await Expect(cpt.Locator("summary").First).ToContainTextAsync("New text: read it, then tick it again");
            await Expect(cpt.Locator("pre")).ToContainTextAsync("Synthetic license text, changed");
            await Expect(cpt.GetByLabel("I accept: CPT codes and descriptions")).Not.ToBeCheckedAsync();
            await Expect(dentalBox).ToBeCheckedAsync();
            await Expect(accept).ToBeFocusedAsync();
            await cpt.GetByLabel("I accept: CPT codes and descriptions").CheckAsync();
            await Expect(places).Not.ToBeCheckedAsync();
            await Expect(foundry).Not.ToBeCheckedAsync();
            await places.CheckAsync();
            await foundry.CheckAsync();
        }

        // The button keeps the keyboard while it works and after, and stays where it is. What the page says it does stays
        // as it was pressed until the load ends, also once the licenses are accepted and only places could be saved.
        await page.SetViewportSizeAsync(320, 720);
        await accept.ScrollIntoViewIfNeededAsync();
        await accept.FocusAsync();
        var above = await TopAsync(accept);
        var says = await page.Locator("#licenses-does").InnerTextAsync();
        TaskCompletionSource accepting = new(), loading = new();
        await page.RouteAsync("**/api/v1/admin/licenses/acceptances", async route => { await accepting.Task; await route.ContinueAsync(); });
        await page.RouteAsync("**/api/v1/catalog/loads", async route => { await loading.Task; await route.ContinueAsync(); });
        await accept.PressAsync("Enter");
        await Expect(page.Locator(".loading progress")).ToBeVisibleAsync();
        Assert.Equal(above, await TopAsync(accept), 1.0);
        accepting.SetResult();
        await Expect(page.GetByText("Accepted. Asking to load", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(cpt.GetByText("Accepted by you", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Accept and load" })).ToBeVisibleAsync();
        await Expect(accept).ToHaveTextAsync("Accept selected and load data");
        await Expect(statement).ToBeVisibleAsync();
        Assert.Equal(says, await page.Locator("#licenses-does").InnerTextAsync());
        Assert.Equal(above, await TopAsync(accept), 1.0);
        loading.SetResult();
        await Expect(statement).ToHaveCountAsync(0);
        await page.UnrouteAsync("**/api/v1/admin/licenses/acceptances");
        await page.UnrouteAsync("**/api/v1/catalog/loads");
        await page.SetViewportSizeAsync(375, 720);
        await Expect(accept).ToBeFocusedAsync();
        Assert.Equal("foundry,mcp,web_search", await page.EvaluateAsync<string>("async () => (await (await fetch('/api/v1/admin/cpt')).json()).ai.map(a => a.destination).sort().join(',')"));
        await Expect(dental.GetByText("Accepted by you", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Accepted." })).ToBeVisibleAsync();
        await Cpt.ServesEverywhereAsync(page);

        // Withdrawing says so in the license's own card, which stays where it is and keeps the keyboard.
        var order = await page.Locator("app-license-checklist app-fold .heading").AllInnerTextsAsync();
        // The load that accepting asked for is over: a key pressed on a disabled button does nothing.
        await Expect(dental.GetByRole(AriaRole.Button, new() { Name = "Withdraw Dental codes and descriptions" })).ToBeEnabledAsync(new() { Timeout = 15_000 });
        var withdraw = dental.GetByRole(AriaRole.Button, new() { Name = "Withdraw Dental codes and descriptions" });
        await withdraw.PressAsync("Enter");

        // It asks first, and the answer under a second press of the same key changes nothing.
        var asks = page.GetByRole(AriaRole.Dialog, new() { Name = "Withdraw Dental codes and descriptions?" });
        await Expect(asks).ToContainTextAsync("accept the license again");
        await Expect(asks.GetByRole(AriaRole.Button, new() { Name = "Keep the license" })).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(asks).ToBeHiddenAsync();
        await Expect(withdraw).ToBeFocusedAsync();
        await Expect(dental.GetByText("Accepted by you", new() { Exact = false })).ToBeVisibleAsync();

        // The button is well clear of the license's text above it.
        var read = await dental.GetByText("Read the license", new() { Exact = true }).BoundingBoxAsync();
        var button = await withdraw.BoundingBoxAsync();
        Assert.True(button!.Y - (read!.Y + read.Height) >= 24, "Withdraw is close to Read the license.");
        await withdraw.PressAsync("Enter");
        await WithdrawAsync(page, "Dental codes and descriptions");
        await Expect(dental.GetByRole(AriaRole.Status)).ToHaveTextAsync("Withdrawn. Its content stops being used within a minute.");
        await Expect(dental.GetByRole(AriaRole.Status)).ToBeInViewportAsync();
        await Expect(dental.GetByRole(AriaRole.Heading).SummaryOf()).ToBeFocusedAsync();
        Assert.Equal(order, await page.Locator("app-license-checklist app-fold .heading").AllInnerTextsAsync());
        await Expect(dental.GetByLabel("I accept: Dental codes and descriptions")).Not.ToBeCheckedAsync();

        // Only a place changed: it is saved, and no load is asked for, as that brings in nothing.
        var loads = 0;
        page.Request += (_, request) => loads += request.Url.EndsWith("/catalog/loads", StringComparison.Ordinal) ? 1 : 0;
        await page.GetByLabel("Archived file downloads", new() { Exact = true }).UncheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save places" }).ClickAsync();
        await Expect(page.Locator(".loading [role=status]")).ToHaveTextAsync("Saved.");
        Assert.Equal(0, loads);

        // Over the hour's limit of loads: the licenses are saved all the same, and nothing is left to try again.
        await page.RouteAsync("**/api/v1/catalog/loads", route => route.FulfillAsync(new() { Status = 429, Headers = new Dictionary<string, string> { ["Retry-After"] = "1500" } }));
        await dental.GetByLabel("I accept: Dental codes and descriptions").CheckAsync();
        await Expect(page.Locator("#licenses-does")).ToContainTextAsync("saves where CPT content is shown");
        await accept.ClickAsync();
        await Expect(page.Locator(".loading [role=status]")).ToHaveTextAsync("Accepted. What the licenses add loads in the background within about a minute.");
        await withdraw.ClickAsync();
        await WithdrawAsync(page, "Dental codes and descriptions");
        await Expect(dental.GetByLabel("I accept: Dental codes and descriptions")).ToBeVisibleAsync();
        await cpt.GetByRole(AriaRole.Button, new() { Name = "Withdraw CPT codes and descriptions" }).ClickAsync();
        await WithdrawAsync(page, "CPT codes and descriptions");
        await Expect(cpt.GetByRole(AriaRole.Button, new() { Name = "Withdraw CPT codes and descriptions" })).ToHaveCountAsync(0);

        // Without the CPT license, what the button does names no place to show CPT content.
        await dental.GetByLabel("I accept: Dental codes and descriptions").CheckAsync();
        await Expect(page.Locator("#licenses-does")).ToContainTextAsync("Accepts Dental codes and descriptions, then loads all of");

        // The licenses cannot be read: Try again keeps the keyboard on the page, at its heading.
        await page.RouteAsync("**/api/v1/admin/licenses", route => route.AbortAsync());
        await page.ReloadAsync();
        var again = page.GetByRole(AriaRole.Button, new() { Name = "Try again" });
        await Expect(again).ToBeVisibleAsync();
        await page.UnrouteAsync("**/api/v1/admin/licenses");
        await again.PressAsync("Enter");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Licenses", Level = 1 })).ToBeFocusedAsync();
        await Expect(cpt).ToBeVisibleAsync();

        static Task<double> TopAsync(ILocator locator) => locator.EvaluateAsync<double>("e => e.getBoundingClientRect().top");
    }

    [Fact]
    [Trait("Req", "ADM-01")]
    [Trait("Req", "ADM-08")]
    [Trait("Req", "ADM-09")]
    public async Task A_saved_setting_is_in_the_audit_log_and_a_refused_one_says_why()
    {
        var page = await OpenAsync("/admin/settings");

        // With nothing changed the button says so.
        var save = page.GetByRole(AriaRole.Button, new() { Name = "Save changes" });
        var said = page.Locator(".save-bar [role=status]");
        await save.ClickAsync();
        await Expect(said).ToHaveTextAsync("Nothing has changed.");

        // One button saves every section that changed. What the server refuses is shown as it says it, that section keeps
        // what was typed, and the other is saved.
        const string Refusal = "Synthetic refusal: this cannot be saved now.";
        await page.RouteAsync("**/api/v1/admin/settings/ingestion", route => route.FulfillAsync(new() { Status = 422, ContentType = "application/problem+json", Body = $$"""{"detail": "{{Refusal}}"}""" }));
        await page.OpenRowAsync("Bulk jobs");
        var hours = page.GetByLabel("Keep bulk jobs and their results, in hours (1 to 720)");
        await hours.FillAsync("48");
        await page.OpenRowAsync("Data updates");
        var back = page.GetByLabel("How many earlier years they may load (empty: no limit)");
        await back.FillAsync("2");
        await save.ClickAsync();
        await Expect(said).ToContainTextAsync("Saved: Bulk jobs. Not saved: Data updates: " + Refusal);
        // On a phone, from the top with the row closed: the row comes into view, open, and what was refused with it.
        var updates = page.Locator("summary").Filter(new() { HasText = "Data updates" });
        await updates.ClickAsync();
        await page.SetViewportSizeAsync(320, 700);
        await page.EvaluateAsync("() => window.scrollTo(0, 0)");
        await save.PressAsync("Enter");
        await Expect(updates).ToBeFocusedAsync();
        await Expect(updates).ToBeInViewportAsync(new() { Ratio = 1 });
        await Expect(back).ToBeVisibleAsync();
        await Expect(said).ToContainTextAsync("Not saved: Data updates: ");
        await Expect(said).ToBeInViewportAsync(new() { Ratio = 1 });
        await page.SetViewportSizeAsync(1280, 800);
        await Expect(back).ToHaveValueAsync("2");
        await page.UnrouteAsync("**/api/v1/admin/settings/ingestion");
        await page.GetByLabel("Earlier years to load").SelectOptionAsync("0");
        await back.FillAsync(string.Empty);
        await save.ClickAsync();
        await Expect(said).ToHaveTextAsync("Saved.");
        await Expect(hours).ToHaveValueAsync("48");

        // What the last save came to says nothing of what is typed after it, and leaving asks before it is dropped.
        await hours.FillAsync("49");
        await Expect(said).ToHaveTextAsync("Not saved yet");
        await page.GetByRole(AriaRole.Link, new() { Name = "Audit log" }).ClickAsync();
        var leaving = page.GetByRole(AriaRole.Dialog, new() { Name = "Leave without saving?" });
        await Expect(leaving).ToContainTextAsync("Not saved yet: Bulk jobs.");
        await LookAsync(page, "leave.png");
        await leaving.GetByRole(AriaRole.Button, new() { Name = "Stay on this page" }).ClickAsync();
        await Expect(hours).ToHaveValueAsync("49");

        // Signing out is a way out, too: it asks, and staying keeps the change and the account.
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await Expect(leaving).ToContainTextAsync("Not saved yet: Bulk jobs.");
        await leaving.GetByRole(AriaRole.Button, new() { Name = "Stay on this page" }).ClickAsync();
        await Expect(hours).ToHaveValueAsync("49");
        await hours.FillAsync("48");
        await Expect(said).ToHaveTextAsync("Saved.");

        // The log says what changed in words, and by whom; the record as kept is a press away.
        await page.GetByRole(AriaRole.Link, new() { Name = "Audit log" }).ClickAsync();
        var row = page.GetByRole(AriaRole.Row).Filter(new() { HasText = "Change setting" }).Filter(new() { HasText = "retention" }).First;
        await Expect(row).ToContainTextAsync(new Regex("Bulk job hours:\\s*48"));
        await Expect(row).ToContainTextAsync("You");
        await row.GetByText("Full record").ClickAsync();
        await Expect(row).ToContainTextAsync("\"bulkJobHours\": 48");
        await Expect(row).ToContainTextAsync("Account ID");
    }

    // Staying after Back leaves the browser's history as it was, so the next Back goes where it would have; and a save
    // that lands while the question shows answers it (DSN-09).
    [Fact]
    [Trait("Req", "DSN-09")]
    public async Task Staying_keeps_the_way_back_and_a_save_that_lands_answers_the_question()
    {
        var page = await OpenAsync("/admin/status");
        var heading = page.GetByRole(AriaRole.Heading, new() { Level = 1 });
        foreach (var name in new[] { "Releases", "Licenses", "Settings" })
        {
            await page.GetByRole(AriaRole.Navigation).GetByRole(AriaRole.Link, new() { Name = name, Exact = true }).ClickAsync();
            await Expect(heading).ToHaveTextAsync(name);
        }

        await page.OpenRowAsync("Bulk jobs");
        var hours = page.GetByLabel("Keep bulk jobs and their results, in hours", new() { Exact = false });
        var was = await hours.InputValueAsync();
        await hours.FillAsync(was == "50" ? "51" : "50");
        var leaving = page.GetByRole(AriaRole.Dialog, new() { Name = "Leave without saving?" });
        await page.EvaluateAsync("() => history.back()");
        await leaving.GetByRole(AriaRole.Button, new() { Name = "Stay on this page" }).ClickAsync();
        await Expect(heading).ToHaveTextAsync("Settings");
        await Expect(page).ToHaveURLAsync(new Regex("/admin/settings$"));

        var held = new TaskCompletionSource();
        await page.RouteAsync("**/api/v1/admin/settings/retention", async route =>
        {
            if (route.Request.Method == "PUT")
            {
                await held.Task;
            }

            await route.ContinueAsync();
        });
        await page.GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();
        await page.EvaluateAsync("() => history.back()");
        await Expect(leaving).ToContainTextAsync("Not saved yet: Bulk jobs.");
        held.SetResult();
        await Expect(leaving).ToBeHiddenAsync();
        await Expect(heading).ToHaveTextAsync("Licenses");
        await page.UnrouteAsync("**/api/v1/admin/settings/retention");
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync("DELETE FROM ops.setting WHERE key = 'retention'");
    }

    // The last page takes its button with it, so the keyboard goes on from the first entry it brought (A11Y-01).
    [Fact]
    [Trait("Req", "ADM-08")]
    [Trait("Req", "A11Y-01")]
    public async Task Older_entries_keep_the_keyboards_place()
    {
        var page = await OpenAsync("/admin/status");
        static string Entries(int from, int count, string next) =>
            $$"""{"entries":[{{string.Join(',', Enumerable.Range(from, count).Select(n => $$"""{"id":{{n}},"at":"2026-05-01T06:00:00Z","actor":"synthetic","action":"setting.change","subject":"synthetic {{n}}","oldValue":null,"newValue":null}"""))}}],"actions":[],"next":{{next}}}""";
        await page.RouteAsync("**/api/v1/admin/audit*", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = route.Request.Url.Contains("before=", StringComparison.Ordinal) ? Entries(31, 2, "null") : Entries(1, 30, "30"),
        }));
        await page.GetByRole(AriaRole.Navigation).GetByRole(AriaRole.Link, new() { Name = "Audit log", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Older" }).PressAsync("Enter");
        var names = page.GetByRole(AriaRole.Rowheader);
        await Expect(names).ToHaveCountAsync(32);
        await Expect(names.Nth(30)).ToBeFocusedAsync();
        await Expect(names.Nth(30)).ToBeInViewportAsync();
    }

    // A save refused for a field in a closed row opens the row and shows the field, however far down it is (DSN-09).
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(375, 700)]
    [Trait("Req", "ADM-03")]
    [Trait("Req", "DSN-09")]
    public async Task A_field_to_fix_in_a_closed_row_is_brought_into_view(int width, int height)
    {
        var page = await OpenAsync("/admin/settings");
        await page.SetViewportSizeAsync(width, height);
        await page.OpenRowAsync("AI features");
        var field = page.GetByLabel("Most output tokens", new() { Exact = false }).First;
        await field.FillAsync("0");
        var row = page.Locator("summary").Filter(new() { HasText = "AI features" });
        await row.PressAsync("Enter");
        await Expect(field).ToBeHiddenAsync();
        await page.EvaluateAsync("() => window.scrollTo(0, 0)");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save changes" }).PressAsync("Enter");
        await Expect(field).ToBeFocusedAsync();
        await Expect(field).ToBeInViewportAsync(new() { Ratio = 1 });
        await Expect(page.Locator(".save-bar [role=status]")).ToHaveTextAsync("Not saved: fix the field marked under AI features.");
    }

    // A closed row says what is saved, and that it holds a change that is not (ADM-03).
    [Fact]
    [Trait("Req", "ADM-03")]
    public async Task A_closed_settings_row_says_what_is_saved_and_an_import_keeps_what_is_typed_elsewhere()
    {
        var page = await OpenAsync("/admin/settings");
        ILocator Row(string name) => page.Locator("summary").Filter(new() { HasText = name });
        var updates = Row("Data updates");
        var saved = await updates.InnerTextAsync();
        await page.OpenRowAsync("Data updates");
        var every = page.GetByLabel("Check each dataset every, in hours (1 to 744)");
        await every.FillAsync("7");
        await Expect(updates).Not.ToContainTextAsync("not saved yet");
        await updates.ClickAsync();
        await Expect(updates).ToContainTextAsync("Changed, not saved yet");
        Assert.Contains("Checks Medicare every 24 hours.", saved, StringComparison.Ordinal);
        await Expect(updates).ToContainTextAsync("Checks Medicare every 24 hours.");
        await page.OpenRowAsync("Bulk jobs");
        await page.GetByLabel("Keep bulk jobs and their results, in hours (1 to 720)").FillAsync("9999");
        await Row("Bulk jobs").ClickAsync();
        await Expect(Row("Bulk jobs")).ToContainTextAsync("Not saved: a field needs fixing");
        await Expect(Row("Bulk jobs")).Not.ToContainTextAsync("9999");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        // What an import came to shows above the bar with Save, also when it is refused, at every width.
        await page.OpenRowAsync("Export and import");
        var said = page.Locator("#settings-file-said");
        foreach (var width in new[] { 320, 1280 })
        {
            await page.SetViewportSizeAsync(width, 640);
            await ImportAsync("not JSON", "The file is not a settings export.");
            await ImportAsync("""{"format": "breaking-b-settings", "version": 1, "sections": {"retention": {"bulkJobHours": 0}}}""", "Keep bulk jobs from 1 to 720 hours.");
            await ImportAsync("""{"format": "breaking-b-settings", "version": 1, "sections": {"retention": {"bulkJobHours": 36}}}""", "Imported: Bulk jobs.");
            // Emptied each time: a browser says nothing when the same file, corrected, is chosen again.
            await Expect(page.GetByLabel("Import a settings file")).ToHaveValueAsync(string.Empty);
        }

        // Only what the file held is shown anew: the change typed in the other row is still there to save.
        await Expect(Row("Bulk jobs")).ToContainTextAsync("Kept for 36 hours");
        await Expect(Row("Bulk jobs")).Not.ToContainTextAsync("ot saved");
        await Expect(updates).ToContainTextAsync("Changed, not saved yet");
        await Expect(every).ToHaveValueAsync("7");

        // Other tests start from the defaults.
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync("DELETE FROM ops.setting WHERE key = 'retention'");

        async Task ImportAsync(string text, string answer)
        {
            await page.GetByLabel("Import a settings file").SetInputFilesAsync(
                new FilePayload { Name = "settings.json", MimeType = "application/json", Buffer = System.Text.Encoding.UTF8.GetBytes(text) });
            await Expect(said).ToContainTextAsync(answer);
            await page.WaitForFunctionAsync("() => document.getElementById('settings-file-said').getBoundingClientRect().bottom <= document.querySelector('.save-bar').getBoundingClientRect().top");
        }
    }

    // Each button in a source's row goes as it is pressed, so the keyboard goes on from what it did (A11Y-01); a change
    // typed in one row stays while another is started.
    [Fact]
    [Trait("Req", "ADM-05")]
    [Trait("Req", "A11Y-01")]
    public async Task Changing_a_source_keeps_the_keyboard_and_every_draft()
    {
        var page = await OpenAsync("/admin/sources");
        var one = page.GetByRole(AriaRole.Region, new() { Name = "Ambulance fee schedule" });
        await page.OpenRowAsync("Ambulance fee schedule");
        var move = one.GetByRole(AriaRole.Button, new() { Name = "Move landing pages" });
        var pages = one.GetByLabel("New landing pages, one per line");
        await move.PressAsync("Enter");
        await Expect(pages).ToBeFocusedAsync();
        await one.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).PressAsync("Enter");
        await Expect(move).ToBeFocusedAsync();
        await move.PressAsync("Enter");
        await pages.FillAsync("https://www.cms.gov/synthetic-typed");

        // Another row's change, saved for approval: titles are in order, and what waits is headed by one.
        var titles = await page.Locator("app-fold .heading").AllInnerTextsAsync();
        Assert.Equal(titles.Order(StringComparer.OrdinalIgnoreCase), titles, StringComparer.OrdinalIgnoreCase);
        await page.OpenRowAsync("Clinical laboratory fee schedule");
        var other = page.GetByRole(AriaRole.Region, new() { Name = "Clinical laboratory fee schedule" });
        await other.GetByRole(AriaRole.Button, new() { Name = "Edit definition" }).PressAsync("Enter");
        var yaml = other.GetByLabel("Definition, with a higher version");
        await Expect(yaml).ToBeFocusedAsync();
        await Expect(pages).ToHaveValueAsync("https://www.cms.gov/synthetic-typed");
        var text = await yaml.InputValueAsync();
        await yaml.FillAsync(new Regex(@"(?m)^version: \d+").Replace(text, "version: 9999"));
        await other.GetByRole(AriaRole.Button, new() { Name = "Save for approval" }).PressAsync("Enter");
        // The row's summary has the keyboard, so Space closes and opens the row and scrolls nothing.
        var laboratory = page.GetByRole(AriaRole.Heading, new() { Name = "Clinical laboratory fee schedule", Exact = true }).SummaryOf();
        await Expect(laboratory).ToBeFocusedAsync();
        var scrolled = await page.EvaluateAsync<double>("scrollY");
        await page.Keyboard.PressAsync("Space");
        await Expect(laboratory.Locator("xpath=..")).Not.ToHaveAttributeAsync("open", "");
        await page.Keyboard.PressAsync("Space");
        await Expect(laboratory.Locator("xpath=..")).ToHaveAttributeAsync("open", "");
        Assert.Equal(scrolled, await page.EvaluateAsync<double>("scrollY"), 1.0);
        var waiting = page.GetByRole(AriaRole.Region, new() { Name = "Clinical laboratory fee schedule, version 9999" });
        await Expect(waiting.GetByText("Edited by an Admin, by you,", new() { Exact = false })).ToBeVisibleAsync();
        await waiting.GetByRole(AriaRole.Button, new() { Name = "Reject" }).PressAsync("Enter");
        await Expect(waiting).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Waiting for a decision" })).ToBeFocusedAsync();
        await Expect(pages).ToHaveValueAsync("https://www.cms.gov/synthetic-typed");

        // Closed, the row says that a change waits in it.
        await page.Locator("summary").Filter(new() { HasText = "Ambulance fee schedule" }).First.ClickAsync();
        await Expect(one.Locator("summary").First).ToContainTextAsync("A change not saved yet");

        // A definition that is not valid: on a phone, too, the answer is in view, with the line and the field and no
        // name of a class.
        await page.SetViewportSizeAsync(320, 800);
        await other.GetByRole(AriaRole.Button, new() { Name = "Edit definition" }).PressAsync("Enter");
        await yaml.FillAsync("not: a definition");
        await other.GetByRole(AriaRole.Button, new() { Name = "Save for approval" }).ClickAsync();
        var refused = other.GetByText("The source definition is not valid at line 1: a definition has no field named not.");
        await Expect(refused).ToBeInViewportAsync(new() { Ratio = 1 });

        // Leaving would drop both drafts: it asks, naming them, and staying keeps them.
        await page.SetViewportSizeAsync(1280, 800);
        await page.GetByRole(AriaRole.Link, new() { Name = "Audit log" }).ClickAsync();
        var leaving = page.GetByRole(AriaRole.Dialog, new() { Name = "Leave without saving?" });
        await Expect(leaving).ToContainTextAsync("Not saved yet: Ambulance fee schedule, Clinical laboratory fee schedule.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        await page.Keyboard.PressAsync("Escape");
        await Expect(leaving).ToBeHiddenAsync();
        await Expect(yaml).ToHaveValueAsync("not: a definition");
        await page.GetByRole(AriaRole.Link, new() { Name = "Audit log" }).ClickAsync();
        await leaving.GetByRole(AriaRole.Button, new() { Name = "Leave without saving" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync("Audit log");
    }

    // A release acted on stays where it was, with what became of it, though the filter no longer finds it (ADM-04).
    [Fact]
    [Trait("Req", "ADM-04")]
    [Trait("Req", "A11Y-01")]
    public async Task A_rejected_release_stays_in_its_place_and_changing_the_filter_opens_no_row()
    {
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
            SELECT 'ambulance', 'Synthetic place ' || n, 2025, 'https://www.cms.gov/a', 'https://www.cms.gov/place-' || n || '.zip', 'held', 'parsed', 'validation', 'A check failed.' FROM generate_series(1, 12) n
            """);
        try
        {
            var page = await OpenAsync("/admin/releases");
            await page.OpenRowAsync("Ambulance fee schedule: Synthetic place 6");
            var release = page.GetByRole(AriaRole.Region, new() { Name = "Ambulance fee schedule: Synthetic place 6", Exact = true });
            await release.GetByRole(AriaRole.Button, new() { Name = "Reject" }).PressAsync("Enter");
            await page.WaitForTimeoutAsync(600);
            await page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Reject release" }).PressAsync("Enter");
            await Expect(release).ToContainTextAsync("Rejection waits for the next data check");

            // One reading that fails keeps the rows, says so in view, moves nothing, and is tried again.
            var place = (await release.BoundingBoxAsync())!.Y;
            await page.RouteAsync("**/api/v1/admin/releases*", route => route.AbortAsync());
            var late = page.GetByText("This page could not be refreshed just now", new() { Exact = false });
            await Expect(late).ToBeInViewportAsync(new() { Timeout = 15_000 });
            await LookAsync(page, "late.png");
            Assert.Equal(place, (await release.BoundingBoxAsync())!.Y, 1.0);

            await page.UnrouteAsync("**/api/v1/admin/releases*");
            await Expect(late).ToHaveCountAsync(0, new() { Timeout = 15_000 });
            var before = await page.Locator("app-fold .heading").AllInnerTextsAsync();
            await connection.ExecuteAsync(
                """
                UPDATE release.release SET status = 'rejected', held_stage = NULL, held_reason = NULL, held_detail = NULL WHERE name = 'Synthetic place 6';
                INSERT INTO release.command_outcome (command_id, succeeded, detail)
                  SELECT c.id, true, 'Rejected.' FROM ops.release_command c JOIN release.release r ON r.id = c.release_id WHERE r.name = 'Synthetic place 6';
                """);
            await Expect(release).ToContainTextAsync("Rejected: prices never use it.", new() { Timeout = 20_000 });
            await Expect(release).ToBeInViewportAsync();
            await Expect(release.GetByRole(AriaRole.Heading, new() { Level = 2 }).SummaryOf()).ToBeFocusedAsync();
            Assert.Equal(before, await page.Locator("app-fold .heading").AllInnerTextsAsync());

            // Neither what a command answers nor what has the keyboard lies under that notice, which shows while one waits.
            await page.OpenRowAsync("Ambulance fee schedule: Synthetic place 10");
            var waiting = page.GetByRole(AriaRole.Region, new() { Name = "Ambulance fee schedule: Synthetic place 10", Exact = true });
            await waiting.GetByRole(AriaRole.Button, new() { Name = "Retry" }).PressAsync("Enter");
            await Expect(waiting).ToContainTextAsync("Another try waits for the next data check");
            await page.RouteAsync("**/api/v1/admin/releases*", route => route.AbortAsync());
            await Expect(late).ToBeInViewportAsync(new() { Timeout = 15_000 });
            foreach (var width in new[] { 320, 1280 })
            {
                await page.SetViewportSizeAsync(width, 700);
                await page.OpenRowAsync($"Ambulance fee schedule: Synthetic place {(width == 320 ? 8 : 9)}");
                var other = page.GetByRole(AriaRole.Region, new() { Name = $"Ambulance fee schedule: Synthetic place {(width == 320 ? 8 : 9)}", Exact = true });
                var retry = other.GetByRole(AriaRole.Button, new() { Name = "Retry" });
                await retry.EvaluateAsync("(b, late) => window.scrollBy(0, b.getBoundingClientRect().bottom - document.querySelector('.late > p').getBoundingClientRect().top + 4)");
                await retry.PressAsync("Enter");
                var answer = other.GetByText("This takes effect at the next data check", new() { Exact = false });
                await Expect(answer).ToBeVisibleAsync();
                await page.WaitForFunctionAsync("([id, text]) => { const at = [...document.querySelectorAll('app-fold, section')].find(s => s.textContent.includes(id) && s.textContent.includes(text)); const said = document.createTreeWalker(at, 4); let n; while ((n = said.nextNode())) { if (n.data.includes(text)) { const r = document.createRange(); r.selectNodeContents(n); return r.getBoundingClientRect().bottom <= document.querySelector('.late > p').getBoundingClientRect().top; } } return false; }", new[] { $"Synthetic place {(width == 320 ? 8 : 9)}", "This takes effect at the next data check" });
            }

            await page.UnrouteAsync("**/api/v1/admin/releases*");
            await Expect(late).ToHaveCountAsync(0, new() { Timeout = 15_000 });

            // Only the first list opens a row; what the Admin closes stays closed as the filter changes, and the row goes.
            foreach (var open in await page.Locator("app-fold > details[open] > summary").AllAsync())
            {
                await page.Locator("app-fold > details[open] > summary").First.ClickAsync();
            }

            foreach (var filter in new[] { "", "held" })
            {
                await page.GetByLabel("Show").SelectOptionAsync(filter);
                await Expect(page.Locator("app-fold").First).ToBeVisibleAsync();
                await Expect(page.Locator("app-fold > details[open]")).ToHaveCountAsync(0);
            }

            // Also when the filter changes in the same moment as a row closes, before the browser has told the page of it.
            await page.OpenRowAsync("Ambulance fee schedule: Synthetic place 10");
            await page.GetByLabel("Show").EvaluateAsync("s => { document.querySelector('app-fold > details[open] > summary').click(); s.value = ''; s.dispatchEvent(new Event('change', { bubbles: true })); }");
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Ambulance fee schedule: Synthetic place 10", Exact = true })).ToBeVisibleAsync();
            await Expect(page.Locator("app-fold > details[open]")).ToHaveCountAsync(0);
            await page.GetByLabel("Show").SelectOptionAsync("held");

            await Expect(release).ToHaveCountAsync(0);
        }
        finally
        {
            await connection.ExecuteAsync(
                """
                DELETE FROM release.command_outcome WHERE command_id IN (SELECT c.id FROM ops.release_command c JOIN release.release r ON r.id = c.release_id WHERE r.name LIKE 'Synthetic place %');
                DELETE FROM ops.release_command WHERE release_id IN (SELECT id FROM release.release WHERE name LIKE 'Synthetic place %');
                DELETE FROM release.release WHERE name LIKE 'Synthetic place %';
                """);
        }
    }

    // One reading of the status that fails takes nothing away: it says so, and is tried again (ADM-06).
    [Fact]
    [Trait("Req", "ADM-06")]
    public async Task A_status_that_cannot_be_read_again_keeps_the_page()
    {
        var page = await OpenAsync("/admin/status");
        await page.OpenRowAsync("What you can price");
        var row = page.Locator("app-fold > details").Filter(new() { HasText = "What you can price" });
        await page.RouteAsync("**/api/v1/admin/status", route => route.AbortAsync());
        await page.RouteAsync("**/api/v1/admin/checks", route => route.FulfillAsync(new() { Status = 202, ContentType = "application/json", Body = "{\"requestedAt\":\"2026-05-01T06:00:00Z\",\"finishedAt\":null,\"detail\":null,\"progress\":{\"done\":4,\"total\":35,\"current\":\"Part B drug payment limits\"}}" }));
        await page.GetByRole(AriaRole.Button, new() { Name = "Check for new files now" }).PressAsync("Enter");
        var late = page.GetByText("This page could not be refreshed just now", new() { Exact = false });
        await Expect(late).ToBeInViewportAsync();
        // The server took the request, so the card says the check runs though the page could not be read again.
        await Expect(page.GetByText("Checking 5 of 35: Part B drug payment limits")).ToBeVisibleAsync();
        await Expect(row).ToHaveAttributeAsync("open", "");
        await page.UnrouteAsync("**/api/v1/admin/status");
        await Expect(late).ToHaveCountAsync(0, new() { Timeout = 15_000 });
        await Expect(row).ToHaveAttributeAsync("open", "");
    }

    // A license that has ended says so in its row, and its payment lists, CPT content, neither show nor wait (CPT-04,
    // CPT-10); what is typed in them stays while something else on the page is saved.
    [Fact]
    [Trait("Req", "ADM-02")]
    [Trait("Req", "CPT-10")]
    public async Task Lists_keep_what_is_typed_and_go_when_the_license_ends()
    {
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync(
            """
            UPDATE ops.license_acceptance SET withdrawn_at = now(), withdrawn_by = 'admin' WHERE withdrawn_at IS NULL;
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by)
              SELECT 'ama', 'download', sha256, source_url, 'admin' FROM release.license_text WHERE license = 'ama' ORDER BY last_read_at DESC, first_read_at DESC LIMIT 1;
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', '{"mode": "download"}', 'admin') ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            -- Another test may have saved the lists; here they wait.
            DELETE FROM ops.payment_modifier;
            """);
        try
        {
            var page = await OpenAsync("/admin/cpt");
            var lists = page.Locator("summary").Filter(new() { HasText = "Payment modifiers and code lists" });
            // The row opens by itself while a list waits, so a click here could close it.
            await Expect(page.Locator("app-fold > details").Filter(new() { Has = lists })).ToHaveAttributeAsync("open", "");
            var typed = page.GetByLabel("Use for Unusual services");
            await typed.FillAsync("QX");
            await page.OpenRowAsync("Where CPT codes show");
            // Saving reads the lists again: a read still under way when the license ends would take them off the page.
            await page.RunAndWaitForResponseAsync(
                () => page.GetByRole(AriaRole.Button, new() { Name = "Save places" }).ClickAsync(),
                "**/api/v1/admin/cpt/payment-modifiers");
            await Expect(page.GetByText("Places saved.", new() { Exact = false })).ToBeVisibleAsync();
            await Expect(typed).ToHaveValueAsync("QX");

            // The license ends while the page is open: what is pressed next says why it is refused, and the page then
            // shows the license as it is and no list.
            await connection.ExecuteAsync("UPDATE ops.license_acceptance SET ends_on = DATE '2000-01-01' WHERE withdrawn_at IS NULL AND license = 'ama'");
            await page.GetByRole(AriaRole.Button, new() { Name = "Save the lists" }).PressAsync("Enter");
            await Expect(page.Locator("#lists-notice")).ToContainTextAsync("Accept the CPT license first");
            await Expect(page.Locator("#lists-notice")).ToBeFocusedAsync();
            await Expect(typed).ToHaveCountAsync(0);
            await Expect(page.Locator("summary").Filter(new() { HasText = "License" }).First).ToContainTextAsync("The license ended on 2000-01-01.");
            await page.GetByLabel("Web app", new() { Exact = true }).CheckAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Save places" }).ClickAsync();
            await Expect(page.GetByText("Nothing was changed. The license ended on 2000-01-01. Accept it again to use CPT codes.")).ToBeVisibleAsync();
            await page.ReloadAsync();
            var license = page.Locator("summary").Filter(new() { HasText = "License" }).First;
            await Expect(license).ToContainTextAsync("The license ended on 2000-01-01. Accept it again to use CPT codes.");
            await Expect(license).Not.ToContainTextAsync("; ends");
            await Expect(lists).ToContainTextAsync("Shown once you accept the license.");
            await Expect(typed).ToHaveCountAsync(0);
        }
        finally
        {
            await connection.ExecuteAsync("UPDATE ops.license_acceptance SET withdrawn_at = now(), withdrawn_by = 'admin' WHERE withdrawn_at IS NULL; DELETE FROM ops.setting WHERE key = 'cpt'");
        }
    }

    // Sources lists many datasets, so a search finds one, and each keeps its pages and definition folded (ADM-05).
    [Fact]
    [Trait("Req", "ADM-05")]
    public async Task A_source_is_found_by_name_and_opened()
    {
        var page = await OpenAsync("/admin/sources");
        var all = page.Locator("section[aria-labelledby^='source-']");
        await Expect(all).Not.ToHaveCountAsync(0);
        await page.GetByLabel("Find a dataset").FillAsync("ambulance");
        var one = page.GetByRole(AriaRole.Region, new() { Name = "Ambulance fee schedule" });
        await Expect(one).ToBeVisibleAsync();
        await Expect(page.GetByText(new Regex(@"^\d+ of \d+ datasets\."))).ToBeVisibleAsync();
        await Expect(one.GetByRole(AriaRole.Button, new() { Name = "Move landing pages" })).ToBeHiddenAsync();
        await page.OpenRowAsync("Ambulance fee schedule");
        await one.GetByRole(AriaRole.Button, new() { Name = "Move landing pages" }).ClickAsync();
        await Expect(one.GetByLabel("New landing pages, one per line")).ToBeVisibleAsync();
        await page.GetByLabel("Find a dataset").FillAsync("no such dataset");
        await Expect(all).ToHaveCountAsync(0);
    }

    [Fact]
    [Trait("Req", "ING-07")]
    public async Task A_webhook_is_shown_by_its_host_only_once_added()
    {
        var page = await OpenAsync("/admin/webhooks");
        await page.GetByLabel("Add an address", new() { Exact = false }).FillAsync("https://hooks.example.com/services/T000/B000/synthetic");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add" }).ClickAsync();
        await Expect(page.GetByText("https://hooks.example.com/…")).ToBeVisibleAsync();
        await Expect(page.GetByText("synthetic", new() { Exact = false })).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
        await Expect(page.GetByText("None. Notices are shown", new() { Exact = false })).ToBeVisibleAsync();
    }

    // Check for new files now says that it runs, then what it found, without a reload (ADM-06).
    [Fact]
    [Trait("Req", "ADM-06")]
    public async Task Check_for_new_files_now_is_followed_to_its_end()
    {
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        var admin = await OpenAsync("/admin/status");
        const string Below = "() => document.getElementById('status-pricing').getBoundingClientRect().top + scrollY";
        const string Button = "() => { const b = document.querySelector('.check-now button').getBoundingClientRect(); return b.top + scrollY + b.width * 10000; }";
        var before = new Dictionary<int, (double Below, double Button)>();
        await Expect(admin.GetByRole(AriaRole.Button, new() { Name = "Check for new files now" })).ToBeVisibleAsync();
        foreach (var width in Pages.Widths)
        {
            await admin.SetViewportSizeAsync(width, 800);
            before[width] = (await admin.EvaluateAsync<double>(Below), await admin.EvaluateAsync<double>(Button));
        }

        // The page says so at once; the request is recorded only when the server has answered.
        await admin.RunAndWaitForResponseAsync(
            () => admin.GetByRole(AriaRole.Button, new() { Name = "Check for new files now" }).ClickAsync(new() { Timeout = 15_000 }),
            r => r.Request.Method == "POST" && r.Url.EndsWith("/admin/checks", StringComparison.Ordinal));
        await Expect(admin.GetByText("Starting: ", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(admin.GetByRole(AriaRole.Button, new() { Name = "Checking…" })).ToBeVisibleAsync();
        // Neither the button nor what is below it moves as the check begins, at any width.
        foreach (var width in Pages.Widths)
        {
            await admin.SetViewportSizeAsync(width, 800);
            var now = (Below: await admin.EvaluateAsync<double>(Below), Button: await admin.EvaluateAsync<double>(Button));
            Assert.True(Math.Abs(now.Below - before[width].Below) <= 1 && Math.Abs(now.Button - before[width].Button) <= 1, $"At {width} px: {before[width]} became {now}.");
        }

        // It says how far it is, so a check of several minutes never looks stuck.
        await connection.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('synthetic-a', 'Synthetic set A', false, false), ('synthetic-b', 'Synthetic set B', false, false);
            UPDATE release.dataset SET checked_at = now() WHERE id = 'synthetic-a';
            """);
        var following = admin.Locator(".check-text");
        await Expect(following).ToContainTextAsync(": Synthetic set B", new() { Timeout = 10_000 });
        await Expect(following).ToContainTextAsync("Checking ");
        await Expect(admin.GetByRole(AriaRole.Progressbar, new() { Name = "Sets of files checked" })).ToHaveAttributeAsync("value", new System.Text.RegularExpressions.Regex("^[1-9]"));
        await LookAsync(admin, "status-checking.png");
        await connection.ExecuteAsync("DELETE FROM release.dataset WHERE id IN ('synthetic-a', 'synthetic-b')");

        await connection.ExecuteAsync("INSERT INTO release.cpt_removal_outcome (removal_id, detail) SELECT id, '12 new files are in use and 10 are on hold. 11 sets could not be checked.' FROM ops.cpt_removal WHERE scope = 'check'");
        await Expect(admin.GetByText("12 new files are in use and 10 are on hold.", new() { Exact = false })).ToBeVisibleAsync(new() { Timeout = 10_000 });
        await Expect(admin.GetByRole(AriaRole.Button, new() { Name = "Check for new files now" })).ToBeEnabledAsync();
        // Nor as it ends, with the longest it says.
        foreach (var width in Pages.Widths)
        {
            await admin.SetViewportSizeAsync(width, 800);
            var now = (Below: await admin.EvaluateAsync<double>(Below), Button: await admin.EvaluateAsync<double>(Button));
            Assert.True(Math.Abs(now.Below - before[width].Below) <= 1 && Math.Abs(now.Button - before[width].Button) <= 1, $"At {width} px at the end: {before[width]} became {now}.");
        }
    }

    private async Task<IPage> OpenAsync(string path, int width = 1280)
    {
        var page = await web.OpenAsync(width, identity: $"admin-{Guid.NewGuid():N}", roles: "Admin");
        await page.GotoAsync(path);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToBeVisibleAsync();
        return page;
    }

    public sealed class App : WebApp
    {
        protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?> { ["Status:Database"] = "127.0.0.1:5432" };

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await AdminData.SeedAsync(Database.Source);
        }
    }
}

/// <summary>First-run setup (ADM-10): only an Admin can finish it; everyone else waits.</summary>
public sealed class SetupScreenTests(SetupScreenTests.App web) : IClassFixture<SetupScreenTests.App>
{
    [Fact]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "ADM-10")]
    [Trait("Req", "CPT-01")]
    [Trait("Req", "RESP-04")]
    public async Task Everyone_waits_until_an_admin_finishes_setup_and_then_prices()
    {
        var user = await web.OpenAsync(identity: "setup-user", roles: "User");
        await user.GotoAsync("/");
        await Expect(user.GetByRole(AriaRole.Heading, new() { Name = "Breaking B is being set up" })).ToBeVisibleAsync();
        await Expect(user.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" })).ToHaveCountAsync(0);
        await FitsEveryWidthAsync(user, "Breaking B is being set up");

        var admin = await web.OpenAsync(identity: "setup-admin", roles: "Admin");
        await admin.GotoAsync("/");
        // The wizard is loaded on demand, which can take longer than the default wait while the whole suite runs.
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Start pricing in one click" })).ToBeVisibleAsync(new() { Timeout = 15_000 });

        // It opens on one page with one main button, every license with what accepting it confirms; nothing is accepted
        // until it is chosen (CPT-04). Choosing instead takes the two steps.
        await Expect(admin.GetByRole(AriaRole.Button, new() { Name = "Accept all and start pricing" })).ToBeVisibleAsync();
        await admin.GetByRole(AriaRole.Region, new() { Name = "CPT codes and descriptions" }).GetByText("Read the license and what you confirm").ClickAsync();
        await Expect(admin.GetByLabel("CPT codes and descriptions: license text")).ToContainTextAsync("Synthetic license text");
        await FitsEveryWidthAsync(admin, "Start pricing in one click");
        await admin.GetByRole(AriaRole.Button, new() { Name = "Choose licenses and settings" }).ClickAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Set up Breaking B" })).ToBeVisibleAsync();
        // Step 1 lists every license with its text folded, none ticked: Breaking B never accepts for anyone (CPT-04).
        var accept = admin.GetByLabel("Accept all", new() { Exact = false });
        await Expect(accept).Not.ToBeCheckedAsync();
        var cpt = admin.GetByRole(AriaRole.Region, new() { Name = "CPT codes and descriptions" });
        await Expect(cpt.GetByLabel("I accept: CPT codes and descriptions")).Not.ToBeCheckedAsync();
        await Expect(cpt.Locator("pre")).ToBeHiddenAsync();
        await cpt.GetByText("Read the license").ClickAsync();
        await Expect(cpt.Locator("pre")).ToContainTextAsync("Synthetic license text");
        var violations = await admin.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        // The steps say which one is open, and Help lists only what works on this screen (DSN-03).
        await Expect(admin.GetByRole(AriaRole.List, new() { Name = "Setup steps" }).Locator("[aria-current=step]")).ToContainTextAsync("Licenses");
        await admin.GetByRole(AriaRole.Button, new() { Name = "Help" }).ClickAsync();
        var help = admin.GetByRole(AriaRole.Dialog, new() { Name = "Help" });
        await Expect(help).ToContainTextAsync("Nothing is saved until you choose Finish setup.");
        await Expect(help).Not.ToContainTextAsync("Price claim or Reprice claim");
        await Expect(help).Not.ToContainTextAsync("Statuses");
        await admin.Keyboard.PressAsync("Escape");

        // Only About opens before setup is finished (ADM-10, LIC-07), so the footer links nothing else.
        var footer = admin.GetByRole(AriaRole.Contentinfo);
        await Expect(footer.GetByRole(AriaRole.Link, new() { Name = "Medicare data" })).ToHaveCountAsync(0);
        await Expect(footer.GetByRole(AriaRole.Link, new() { Name = "Glossary" })).ToHaveCountAsync(0);

        // Accept all ticks each license; About opens over the wizard, which keeps the choice made.
        await accept.CheckAsync();
        await Expect(cpt.GetByLabel("I accept: CPT codes and descriptions")).ToBeCheckedAsync();
        await footer.GetByRole(AriaRole.Link, new() { Name = "About" }).ClickAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "About Breaking B" })).ToBeVisibleAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Set up Breaking B" })).ToBeHiddenAsync();
        await admin.GetByRole(AriaRole.Link, new() { Name = "Back to setup" }).ClickAsync();
        await Expect(accept).ToBeCheckedAsync();
        // With a license text open, the step is at its widest.
        await FitsEveryWidthAsync(admin, "Set up Breaking B");

        // Step 2 shows the defaults, the web app showing CPT codes once its license is ticked (CPT-10); the fields
        // are folded under Change defaults. Each step opens at its top, with the keyboard on its heading.
        await admin.SetViewportSizeAsync(320, 568);
        foreach (var (button, heading) in new[] { ("Next", "Options"), ("Back", "Licenses"), ("Next", "Options") })
        {
            await admin.GetByRole(AriaRole.Button, new() { Name = button, Exact = true }).PressAsync("Enter");
            await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = heading, Level = 2 })).ToBeFocusedAsync();
            Assert.Equal(0, await admin.EvaluateAsync<double>("scrollY"));
        }

        await admin.SetViewportSizeAsync(1280, 800);
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Options", Level = 2 })).ToBeVisibleAsync();
        // The preselected places, with what MCP needs confirmed in view before the fold is opened (CPT-05, ADR 0067).
        await Expect(admin.GetByText("CPT codes shown in: Web app, REST API, Bulk results and exports, Archived file downloads, MCP server", new() { Exact = true })).ToBeVisibleAsync();
        var statement = admin.GetByText("I confirm that sending CPT content to MCP clients is permitted", new() { Exact = false }).First;
        await Expect(admin.GetByText("Finish setup also confirms:")).ToBeVisibleAsync();
        await Expect(statement).ToBeVisibleAsync();
        // Foundry's as well, though none is connected here: connecting one later asks nothing again.
        await Expect(admin.GetByText("I confirm that sending CPT content to the Foundry models", new() { Exact = false }).First).ToBeVisibleAsync();
        var year = DateTime.UtcNow.Year;
        await Expect(admin.GetByText("choose Administration at the top of the page, then Settings or Licenses", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(admin.GetByText($"prices for {year + 1}", new() { Exact = false }).First).ToBeVisibleAsync();
        var every = admin.GetByLabel("Check each dataset every, in hours (1 to 744)");
        await Expect(every).ToBeHiddenAsync();
        await admin.GetByText("Change defaults").ClickAsync();
        // Earlier years stop where claims are filed (42 CFR 424.44(a)(1)), and before 2025, where prices have gaps (ADR 0066).
        await Expect(admin.GetByLabel("Earlier years to load").Locator("option")).ToHaveTextAsync(
            new[] { "None", $"{year - 1}", $"{year - 2} and {year - 1}", $"{year - 3} to {year - 1}" }.Take(Math.Min(4, year - 2024)).ToArray());
        await Expect(admin.GetByLabel("Earlier years to load").Locator("option:checked")).ToHaveTextAsync($"{year - 1}");
        if (Environment.GetEnvironmentVariable("LOOK") is { } setup)
        {
            // The fields fade in as they open; a picture taken before that ends shows them as if they were disabled.
            await Expect(admin.Locator("details.change")).ToHaveJSPropertyAsync("open", true);
            await admin.WaitForFunctionAsync("() => getComputedStyle(document.querySelector('details.change'), '::details-content').opacity === '1'");
            await admin.ScreenshotAsync(new() { Path = Path.Combine(setup, "finish.png"), FullPage = true });
        }

        await every.FillAsync("0");
        await Expect(admin.Locator("#setup-every-error")).ToHaveCountAsync(0);

        var address = admin.GetByLabel("Webhook address (optional)");
        await address.FillAsync("http://hooks.example.org/breaking-b");
        await address.BlurAsync();
        await Expect(admin.Locator("#setup-webhook-error")).ToHaveTextAsync("Enter an https:// address.");
        await address.FillAsync("https://hooks.example.org/breaking-b");
        await Expect(admin.Locator("#setup-webhook-error")).ToHaveCountAsync(0);

        // Each place is ticked. Without AI use, or without MCP, nothing is confirmed for MCP and it shows no CPT codes.
        foreach (var place in Cpt.Places)
        {
            await Expect(admin.GetByLabel(place, new() { Exact = true })).ToBeCheckedAsync();
        }

        var ai = admin.GetByLabel("Use CPT content with AI");
        await Expect(ai).ToBeCheckedAsync();
        await ai.UncheckAsync();
        await Expect(admin.GetByText("Finish setup also confirms:")).ToHaveCountAsync(0);
        await Expect(admin.GetByText("CPT codes shown in: Web app, REST API, Bulk results and exports, Archived file downloads", new() { Exact = true })).ToBeVisibleAsync();
        await ai.CheckAsync();
        await Expect(statement).ToBeVisibleAsync();

        // No Foundry resource is connected here, and web lookup needs AI on.
        await Expect(admin.GetByLabel("AI features on", new() { Exact = false })).ToBeDisabledAsync();
        await Expect(admin.GetByLabel("Web lookup of missing codes", new() { Exact = false })).ToBeDisabledAsync();
        // It says so first, in a box, with how to connect one; AI is optional.
        var off = admin.GetByRole(AriaRole.Note, new() { Name = "No Foundry resource is connected", Exact = false });
        await Expect(off).ToContainTextAsync("AI is optional");
        await Expect(off).ToContainTextAsync("scripts/ai-setup.sh");
        await Expect(off.GetByRole(AriaRole.Link, new() { Name = "How to connect Foundry" })).ToHaveAttributeAsync("href", new Regex("docs/ai-features\\.md#local-setup$"));
        // Programs have no identity of their own under development sign-in, so the list of those that may run paid
        // lookups is not offered.
        await Expect(admin.GetByLabel("Programs that may run paid web lookups", new() { Exact = false })).ToHaveCountAsync(0);

        // Buttons answer the pointer (DSN-01): plain and primary alike.
        await AnswersThePointerAsync(admin, admin.GetByRole(AriaRole.Button, new() { Name = "Back", Exact = true }));
        await AnswersThePointerAsync(admin, admin.GetByRole(AriaRole.Button, new() { Name = "Finish setup" }));

        // Finish checks the folded fields too: with them folded, it opens them and focuses the first error (DSN-09).
        await admin.GetByText("Change defaults").ClickAsync();
        await Expect(every).ToBeHiddenAsync();
        await admin.GetByRole(AriaRole.Button, new() { Name = "Finish setup" }).ClickAsync();
        await Expect(every).ToBeFocusedAsync();
        await Expect(admin.Locator("#setup-every-error")).ToHaveTextAsync("Check each dataset every 1 to 744 hours (31 days).");
        await every.FillAsync("24");
        await Expect(admin.Locator("#setup-every-error")).ToHaveCountAsync(0);
        await Expect(admin.GetByText("Notifications: on the Status page and hooks.example.org")).ToBeVisibleAsync();

        // Finish opens the worksheet, with how far the load of Medicare's files is above it (ADM-10).
        await admin.GetByRole(AriaRole.Button, new() { Name = "Finish setup" }).ClickAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Price a claim", Level = 1 })).ToBeVisibleAsync();
        await Expect(admin).ToHaveURLAsync(new Regex("/$"));
        await Expect(admin.GetByRole(AriaRole.Heading, new() { NameRegex = new Regex("^(Loading Medicare’s .*|\\d+ prices are ready\\. Now loading .*|Medicare’s prices are ready to use|No prices are ready to use yet|\\d+ of \\d+ Medicare price lists (is|are) ready to use)$") })).ToBeVisibleAsync();
        await Expect(admin.GetByRole(AriaRole.Navigation, new() { Name = "Main" })).ToBeVisibleAsync();

        // Every license ticked was accepted.
        await admin.GotoAsync("/admin/licenses");
        foreach (var name in new[] { "CPT codes and descriptions", "Dental codes and descriptions", "Provider taxonomy codes" })
        {
            await Expect(admin.GetByRole(AriaRole.Region, new() { Name = name }).GetByText("Accepted by you", new() { Exact = false })).ToBeVisibleAsync();
        }

        // An accepted license needs nothing, so its row is closed.
        await Expect(admin.GetByRole(AriaRole.Button, new() { Name = "Withdraw Dental codes and descriptions" })).ToBeHiddenAsync();

        await Cpt.ServesEverywhereAsync(admin);
        await Cpt.AllowsAiAsync(admin);

        await admin.GotoAsync("/admin/webhooks");
        await Expect(admin.GetByText("hooks.example.org", new() { Exact = false })).ToBeVisibleAsync();

        await user.GetByRole(AriaRole.Button, new() { Name = "Check again" }).ClickAsync();
        await Expect(user.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" })).ToBeVisibleAsync();
        Assert.Empty(await admin.ViolationsAsync());
    }

    /// <summary>The screen neither scrolls sideways nor fails the automated checks at any width (RESP-04, A11Y-01).</summary>
    private static async Task FitsEveryWidthAsync(IPage page, string heading)
    {
        foreach (var width in Pages.Widths)
        {
            await page.SetViewportSizeAsync(width, 800);
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = heading, Level = 1 })).ToBeVisibleAsync();
            Assert.False(await page.OverflowsAsync(), $"{heading} scrolls sideways at {width} px.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
        }

        await page.SetViewportSizeAsync(1280, 800);
    }

    public sealed class App : WebApp
    {
        protected override bool SetUp => false;

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await AdminData.SeedAsync(Database.Source);
        }
    }

    /// <summary>Hovering tints a button; holding the mouse down deepens the tint and nudges it down. Released off the button, nothing is clicked.</summary>
    private static async Task AnswersThePointerAsync(IPage page, ILocator button)
    {
        await page.Mouse.MoveAsync(0, 0);
        var resting = await button.EvaluateAsync<string>("e => getComputedStyle(e).backgroundColor");
        await button.HoverAsync();
        await Expect(button).Not.ToHaveCSSAsync("background-color", resting);
        var hovered = await button.EvaluateAsync<string>("e => getComputedStyle(e).backgroundColor");
        await page.Mouse.DownAsync();
        await Expect(button).Not.ToHaveCSSAsync("background-color", hovered);
        await Expect(button).ToHaveCSSAsync("transform", "matrix(1, 0, 0, 1, 0, 1)");
        await page.Mouse.MoveAsync(0, 0);
        await page.Mouse.UpAsync();
    }
}

/// <summary>First-run setup refused because a license changed while the page was open (CPT-04), on an instance of its own.</summary>
public sealed class ChangedLicenseSetupTests(SetupScreenTests.App web) : IClassFixture<SetupScreenTests.App>
{
    [Fact]
    [Trait("Req", "ADM-10")]
    [Trait("Req", "CPT-04")]
    public async Task A_license_that_changed_shows_its_new_text_and_setup_goes_on()
    {
        var admin = await web.OpenAsync(identity: "changed-license-admin", roles: "Admin");
        await admin.GotoAsync("/");
        var start = admin.GetByRole(AriaRole.Button, new() { Name = "Accept all and start pricing" });
        await Expect(start).ToBeVisibleAsync(new() { Timeout = 15_000 });

        // Ticked one by one: the tick was for the old text, so it goes, and the step to tick it again opens.
        await admin.GetByRole(AriaRole.Button, new() { Name = "Choose licenses and settings" }).ClickAsync();
        var box = admin.GetByLabel("I accept: CPT codes and descriptions");
        await box.CheckAsync();
        await admin.GetByRole(AriaRole.Button, new() { Name = "Next" }).ClickAsync();

        // What an Admin unticked stays so on the way back to the first page and here again; that page's own button uses
        // the defaults, and lists them.
        await admin.GetByText("Change defaults").ClickAsync();
        await admin.GetByLabel(Cpt.Places[3], new() { Exact = true }).UncheckAsync();
        var mcp = admin.GetByLabel("MCP clients: I confirm", new() { Exact = false });
        await mcp.UncheckAsync();
        await admin.GetByRole(AriaRole.Button, new() { Name = "Back", Exact = true }).ClickAsync();
        await admin.GetByRole(AriaRole.Button, new() { Name = "Back", Exact = true }).ClickAsync();
        await admin.GetByRole(AriaRole.Region, new() { Name = "CPT codes and descriptions" }).GetByText("Read the license and what you confirm").ClickAsync();
        await Expect(admin.GetByText("I confirm that sending CPT content to MCP clients is permitted under that license.")).ToBeVisibleAsync();
        await admin.GetByRole(AriaRole.Button, new() { Name = "Choose licenses and settings" }).ClickAsync();
        await Expect(box).ToBeCheckedAsync();
        await admin.GetByRole(AriaRole.Button, new() { Name = "Next" }).ClickAsync();
        await Expect(admin.GetByLabel(Cpt.Places[3], new() { Exact = true })).Not.ToBeCheckedAsync();
        await Expect(mcp).Not.ToBeCheckedAsync();
        await ChangeAsync('6');
        await admin.GetByRole(AriaRole.Button, new() { Name = "Finish setup" }).ClickAsync();
        await Expect(admin.Locator("#setup-notice")).ToContainTextAsync("text has changed since you opened it");
        await Expect(box).Not.ToBeCheckedAsync();
        await admin.GetByText("Read the license").First.ClickAsync();
        await Expect(admin.GetByLabel("CPT codes and descriptions: license text")).ToContainTextAsync("Synthetic text 6");

        // With the one button: the refusal, the new text, and the next press goes through.
        await admin.GetByRole(AriaRole.Button, new() { Name = "Back", Exact = true }).ClickAsync();
        await ChangeAsync('7');
        await start.ClickAsync();
        await Expect(admin.Locator("#setup-failure")).ToContainTextAsync("text has changed since you opened it");
        await admin.GetByRole(AriaRole.Region, new() { Name = "CPT codes and descriptions" }).GetByText("Read the license and what you confirm").ClickAsync();
        await Expect(admin.GetByLabel("CPT codes and descriptions: license text")).ToContainTextAsync("Synthetic text 7");
        await start.ClickAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Price a claim", Level = 1 })).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Cpt.ServesEverywhereAsync(admin);
    }

    private async Task ChangeAsync(char mark)
    {
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync(
            "INSERT INTO release.license_text (sha256, source_url, body, license, first_read_at, last_read_at) SELECT repeat(@mark, 64), source_url, 'Synthetic text ' || @mark, license, at, at FROM (SELECT source_url, license, greatest(now(), last_read_at) + interval '1 minute' AS at FROM release.license_text WHERE license = 'ama' ORDER BY last_read_at DESC LIMIT 1) newest",
            new { mark = mark.ToString() });
    }
}

/// <summary>First-run setup with its one main button (ADM-10), on an instance of its own.</summary>
public sealed class OneButtonSetupTests(SetupScreenTests.App web) : IClassFixture<SetupScreenTests.App>
{
    // Accept all and start pricing accepts every license offered, keeps the defaults and opens the claim, with how
    // far the load is above it (ADM-10, CPT-04).
    [Fact]
    [Trait("Req", "ADM-10")]
    [Trait("Req", "CPT-04")]
    public async Task One_button_accepts_the_licenses_and_opens_the_first_claim()
    {
        var admin = await web.OpenAsync(identity: "one-button-admin", roles: "Admin");
        await admin.GotoAsync("/");
        var start = admin.GetByRole(AriaRole.Button, new() { Name = "Accept all and start pricing" });
        await Expect(start).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(admin.GetByText("Choosing this accepts every license above and confirms its statements.")).ToBeVisibleAsync();
        // With the load ended, the bar puts the next step first: nobody needs to wait for the rest.
        await Expect(admin.GetByText("Accept the licenses above to start pricing.", new() { Exact = false })).ToBeVisibleAsync();
        // It says where CPT codes will show, AI programs included, and lists what that confirms with the license (CPT-05).
        await Expect(admin.GetByText("AI programs you connect through MCP, and Microsoft Foundry models and web lookup if you turn AI on, can receive CPT codes.", new() { Exact = false })).ToBeVisibleAsync();
        await admin.GetByRole(AriaRole.Region, new() { Name = "CPT codes and descriptions" }).GetByText("Read the license and what you confirm").ClickAsync();
        await Expect(admin.GetByText("I confirm that sending CPT content to MCP clients is permitted under that license.")).ToBeVisibleAsync();
        await admin.StillAsync();
        if (Environment.GetEnvironmentVariable("LOOK") is { } look)
        {
            await admin.ScreenshotAsync(new() { Path = Path.Combine(look, "start.png"), FullPage = true });
        }

        await start.ClickAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Price a claim", Level = 1 })).ToBeVisibleAsync(new() { Timeout = 15_000 });

        await admin.GotoAsync("/admin/licenses");
        await Expect(admin.GetByText("Accepted by", new() { Exact = false }).First).ToBeVisibleAsync();
        await Expect(admin.GetByRole(AriaRole.Checkbox, new() { NameRegex = new Regex("^I accept: ") })).ToHaveCountAsync(0);
        await Expect(admin.GetByText("Every license is accepted. You can still change where CPT content is shown.")).ToBeVisibleAsync();
        await Cpt.ServesEverywhereAsync(admin);
        await Cpt.AllowsAiAsync(admin);
    }
}

/// <summary>First-run setup and the worksheet while Medicare's files load for the first time (ADM-10, ENG-14), on an instance of its own.</summary>
public sealed class FirstLoadTests(FirstLoadTests.App web) : IClassFixture<FirstLoadTests.App>
{
    // The page follows the load by itself: a license that comes in late can be accepted without a reload, on this page; the
    // bar says what happens; and a line whose files are not in yet is never said to have no price.
    [Fact]
    [Trait("Req", "ADM-10")]
    [Trait("Req", "CPT-04")]
    [Trait("Req", "ENG-14")]
    [Trait("Req", "A11Y-01")]
    public async Task Setup_follows_the_load_and_the_worksheet_says_what_is_still_loading()
    {
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync("DELETE FROM release.license_text WHERE license = 'ioce'");
        var admin = await web.OpenAsync(identity: "first-load-admin", roles: "Admin");
        await admin.GotoAsync("/");
        var start = admin.Locator("button.primary");
        await Expect(start).ToHaveTextAsync("Getting the licenses ready…", new() { Timeout = 15_000 });
        await Expect(admin.GetByText("Connecting to Medicare’s website…")).ToBeVisibleAsync();
        await Expect(admin.GetByText("Choosing this accepts every license above and confirms its statements.", new() { Exact = false })).ToBeVisibleAsync();
        var places = await PlacesAsync(admin);

        // The files start while one text is not here, then the last text comes in: the button stays where it is.
        await connection.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('hcpcs', 'Synthetic codes', true, true), ('dmepos', 'Synthetic equipment', true, true), ('zip-locality', 'Synthetic ZIP codes', true, true) ON CONFLICT DO NOTHING;
            INSERT INTO release.release (dataset_id, name, year, landing_url, link) VALUES ('hcpcs', 'Synthetic codes 2026', 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/c.zip');
            """);
        await Expect(start).ToHaveTextAsync(new Regex(@"^\s*Accept \d and start pricing\s*$"), new() { Timeout = 10_000 });
        await Expect(admin.GetByText("licenses above that can be read and confirms their statements.", new() { Exact = false })).ToBeVisibleAsync();
        Assert.Equal(places, await PlacesAsync(admin));
        await connection.ExecuteAsync("INSERT INTO release.license_text (sha256, source_url, body, license) VALUES (repeat('4', 64), 'https://license.example.com/ioce', 'Synthetic terms for tests.', 'ioce')");
        await Expect(start).ToHaveTextAsync("Accept all and start pricing", new() { Timeout = 10_000 });
        Assert.Equal(places, await PlacesAsync(admin));
        await Expect(admin.GetByText("Downloading: Synthetic codes")).ToBeVisibleAsync();
        var violations = await admin.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        await web.Services.GetRequiredService<BreakingB.Pricing.Snapshots>().RefreshAsync(TestContext.Current.CancellationToken);
        await start.ClickAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { NameRegex = new Regex("^Loading Medicare’s \\d{4} prices$") })).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(admin.Locator("#main")).ToBeFocusedAsync();
        Assert.Equal(0, await admin.EvaluateAsync<double>("scrollY"));
        // One line says what can be priced, and the services are folded under it, so the bar leaves the first screen to the claim.
        var services = admin.Locator("app-load-bar summary");
        await Expect(services).ToContainTextAsync("No prices are ready yet.");
        if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
        {
            await admin.ScreenshotAsync(new() { Path = Path.Combine(folder, "bar-1280.png") });
            await admin.SetViewportSizeAsync(375, 800);
            await admin.ScreenshotAsync(new() { Path = Path.Combine(folder, "bar-375.png") });
            await admin.SetViewportSizeAsync(1280, 800);
        }

        foreach (var width in new[] { 320, 1280 })
        {
            await admin.SetViewportSizeAsync(width, 800);
            var height = await admin.EvaluateAsync<double>("() => document.querySelector('.banner.load').getBoundingClientRect().height");
            Assert.True(height < (width == 320 ? 280 : 180), $"The bar is {height} px tall at {width} px.");
        }

        // A file's title can be long: the bar is as tall as with a short one, at any width.
        const string Tall = "() => Math.round(document.querySelector('.banner.load').getBoundingClientRect().height)";
        var tall = new Dictionary<int, int>();
        foreach (var width in Pages.Widths)
        {
            await admin.SetViewportSizeAsync(width, 800);
            tall[width] = await admin.EvaluateAsync<int>(Tall);
        }

        await connection.ExecuteAsync("UPDATE release.dataset SET title = 'Synthetic codes with a title as long as the longest that Medicare gives any' WHERE id = 'hcpcs'");
        await Expect(admin.GetByText("with a title as long as", new() { Exact = false }).First).ToBeVisibleAsync(new() { Timeout = 15_000 });
        foreach (var width in Pages.Widths)
        {
            await admin.SetViewportSizeAsync(width, 800);
            Assert.True(tall[width] == await admin.EvaluateAsync<int>(Tall), $"The bar changes height with the title at {width} px.");
        }

        await services.ClickAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Nothing can be priced yet" })).ToBeVisibleAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Available soon: still downloading or being saved" })).ToBeVisibleAsync();

        // Search and the line say that files are still loading, and Price claim waits.
        await admin.GetByLabel("Search for a code or a service").FillAsync("E0100");
        await Expect(admin.GetByText("Not found yet: Medicare’s code lists are still loading.", new() { Exact = false }).First).ToBeVisibleAsync();
        await admin.GetByLabel("Search for a code or a service").FillAsync("");
        await admin.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await admin.GetByLabel("ZIP code", new() { Exact = false }).First.FillAsync("00000");
        await admin.GetByLabel("Line 1 code").FillAsync("E0100");
        await Expect(admin.GetByText("Still loading; it appears here when ready")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        await Expect(admin.Locator("#price")).ToHaveTextAsync("Waiting for Medicare’s files…");
        await Expect(admin.GetByText("No Medicare rate")).ToHaveCountAsync(0);
        await Expect(admin.GetByText("ZIP codes are still loading.", new() { Exact = false })).ToBeVisibleAsync();

        // A line's fields stand beside each other on a wide window, and the settings' boxes at one height.
        var tops = await admin.EvaluateAsync<double[]>("() => [...document.querySelectorAll('.fields input')].slice(0, 4).map(e => e.getBoundingClientRect().top)");
        Assert.True(tops.Max() - tops.Min() < 2, $"The line's boxes are at {string.Join(", ", tops)}.");
        await admin.GetByLabel("Place of service").SelectOptionAsync("asc");
        await Expect(admin.GetByLabel("The surgical center's county", new() { Exact = false })).ToBeVisibleAsync();
        await admin.SetViewportSizeAsync(1600, 900);
        var boxes = await admin.EvaluateAsync<double[]>("() => [...document.querySelectorAll('.settings > .field > .control')].map(e => e.getBoundingClientRect().top)");
        Assert.True(boxes.Length >= 4 && boxes.Max() - boxes.Min() < 2, $"The settings' boxes are at {string.Join(", ", boxes)}.");
        await admin.SetViewportSizeAsync(1280, 800);
        violations = await admin.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        // The bar follows the load after a reload too, until it ends.
        await admin.ReloadAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { NameRegex = new Regex("^Loading Medicare’s \\d{4} prices$") })).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(admin.Locator("#price")).ToHaveTextAsync("Waiting for Medicare’s files…", new() { Timeout = 15_000 });
        await admin.Locator("#price").ClickAsync(new() { Force = true });
        var waits = admin.Locator("app-price-panel").GetByRole(AriaRole.Alert);
        await Expect(waits).ToContainTextAsync("still loading: HCPCS");

        // What this line waits for, not every file any line could need, which filled the window.
        await Expect(waits).Not.ToContainTextAsync("Ambulance");
        Assert.True(await waits.EvaluateAsync<double>("e => e.getBoundingClientRect().height") < 200, "What Price claim waits for fills the page.");
        if (Environment.GetEnvironmentVariable("LOOK") is { } waiting)
        {
            await waits.ScreenshotAsync(new() { Path = Path.Combine(waiting, "waits.png") });
        }

        // The load ends without the files: never called ready, with the way to the reason. What Price claim waited for is over.
        await connection.ExecuteAsync("UPDATE release.dataset SET failed_runs = 1");
        await web.Services.GetRequiredService<BreakingB.Pricing.Snapshots>().RefreshAsync(TestContext.Current.CancellationToken);
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "No prices are ready to use yet" })).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(admin.Locator("app-load-bar")).ToContainTextAsync("this page tells you when they are ready to use");
        await Expect(admin.Locator("app-load-bar details")).Not.ToHaveAttributeAsync("open", "");
        if (Environment.GetEnvironmentVariable("LOOK") is { } look)
        {
            foreach (var width in new[] { 1280, 375 })
            {
                await admin.SetViewportSizeAsync(width, 800);
                await admin.EvaluateAsync("() => window.scrollTo({ top: 0, behavior: 'instant' })");
                await admin.ScreenshotAsync(new() { Path = Path.Combine(look, $"ended-{width}.png") });
            }

            await admin.SetViewportSizeAsync(1280, 800);
        }

        await Expect(waits).ToBeEmptyAsync(new() { Timeout = 15_000 });
        await admin.EvaluateAsync("() => window.scrollTo({ top: 0, behavior: 'instant' })");
        // Files whose check failed are tried again hourly: said as it is, with where to see why, and it can be put away.
        await Expect(admin.Locator("app-load-bar")).ToContainTextAsync("could not be checked yet. Breaking B tries again every hour.");
        await Expect(admin.Locator("app-load-bar").GetByRole(AriaRole.Link, new() { Name = "Open Status" })).ToHaveAttributeAsync("href", "/admin/status");
        var dismiss = admin.GetByRole(AriaRole.Button, new() { Name = "Dismiss" });
        var bar = admin.Locator("app-load-bar .track");
        await Expect(bar).ToHaveCountAsync(0);
        await Expect(dismiss).ToBeVisibleAsync();
        // While anything is on its way the bar stays, and nothing hides it; then Dismiss stands in the corner, on the heading's line.
        var earlier = "[2025]";
        await admin.RouteAsync("**/api/v1/admin/setup/progress", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = $$"""{"files":9,"done":2,"total":2,"percent":100,"minutesLeft":null,"current":null,"saving":false,"checking":true,"earlierYears":{{earlier}},"earlierPercent":40,"nextYear":null,"systems":[{"system":"dmepos","state":"ready","minutesLeft":null,"reason":null,"rulesLoading":false}]}""",
        }));
        // While this year loads the bar keeps one height on a phone, whatever it says, so nothing below it moves (DSN-09).
        var said = string.Empty;
        Func<IRoute, Task> loading = route => route.FulfillAsync(new() { ContentType = "application/json", Body = said });
        await admin.RouteAsync("**/api/v1/admin/setup/progress", loading);
        int[] widths = [320, 326, 360, 363, 375, 560, 600, 640, 660, 685, 710, 768, 775, 790, 810, 1280];
        var heights = widths.ToDictionary(w => w, _ => new List<string>());
        foreach (var (years, state, rules, left, minutes, line) in new[]
        {
            ("[]", "waiting", "false", "null", 0, "No prices are ready yet."),
            ("[]", "waiting", "false", "17", 12, "No prices are ready yet. The first are ready in about 12 minutes."),
            ("[]", "waiting", "false", "9", 9, "No prices are ready yet. The first are ready in about 9 minutes."),
            ("[2025]", "waiting", "false", "17", 12, "No prices are ready yet. The first are ready in about 12 minutes."),
            ("[2025]", "ready", "true", "5", 5, "All rates are in. Some claim rules are still loading."),
            ("[2025]", "ready", "false", "1", 0, "All Medicare price lists are ready to use."),
        })
        {
            said = $$"""{"files":1,"done":1,"total":3,"percent":40,"minutesLeft":{{left}},"current":"Synthetic codes","saving":false,"checking":true,"earlierYears":{{years}},"earlierPercent":0,"nextYear":null,"year":2026,"systems":[{"system":"dmepos","state":"{{state}}","minutesLeft":{{(minutes == 0 ? "null" : minutes)}},"reason":null,"rulesLoading":{{rules}}}]}""";
            await admin.ReloadAsync();
            await Expect(admin.Locator("app-load-bar summary")).ToContainTextAsync(line, new() { Timeout = 15_000 });
            await Expect(admin.Locator("app-load-bar h2")).ToHaveTextAsync(years == "[]" ? "Loading Medicare’s 2026 prices" : "Loading 2026 prices, then 2025");
            foreach (var (width, seen) in heights)
            {
                await admin.SetViewportSizeAsync(width, 800);
                seen.Add(await admin.EvaluateAsync<string>("() => document.querySelector('app-load-bar').getBoundingClientRect().height.toFixed(0)"));
            }
        }

        var moved = heights.Where(h => h.Value.Distinct().Count() > 1).Select(h => $"{h.Key} px: {string.Join(", ", h.Value)}").ToList();
        Assert.True(moved.Count == 0, "The bar changes height at " + string.Join("; ", moved));

        await admin.UnrouteAsync("**/api/v1/admin/setup/progress", loading);
        await admin.SetViewportSizeAsync(1280, 800);
        foreach (var years in new[] { "[2025]", "[]" })
        {
            earlier = years;
            await admin.ReloadAsync();
            await Expect(admin.GetByRole(AriaRole.Heading, new() { NameRegex = new Regex(years == "[]" ? "^Medicare’s prices are ready to use$" : @"^\d{4} prices are ready\. Now loading 2025$") })).ToBeVisibleAsync(new() { Timeout = 15_000 });
            await Expect(bar).ToHaveCountAsync(years == "[]" ? 0 : 1);
            await Expect(dismiss).ToHaveCountAsync(years == "[]" ? 1 : 0);
            if (Environment.GetEnvironmentVariable("LOOK") is { } ready)
            {
                foreach (var width in new[] { 375, 1280 })
                {
                    await admin.SetViewportSizeAsync(width, 800);
                    await admin.ScreenshotAsync(new() { Path = Path.Combine(ready, $"ready-{(years == "[]" ? "all" : "earlier")}-{width}.png") });
                }
            }
        }

        foreach (var width in Pages.Widths)
        {
            await admin.SetViewportSizeAsync(width, 800);
            var gap = await admin.EvaluateAsync<double>(
                "() => { const [h, b] = ['.load h2', '.load .top button'].map(s => document.querySelector(s).getBoundingClientRect()); return b.top < h.bottom && b.left >= h.right ? 1 : 0; }");
            Assert.True(gap == 1, $"Dismiss is not beside the heading at {width}.");
        }

        await admin.SetViewportSizeAsync(1280, 800);
        await admin.GetByRole(AriaRole.Button, new() { Name = "Dismiss" }).PressAsync("Enter");
        await Expect(admin.Locator("#main")).ToBeFocusedAsync();
        // The header stays in view.
        Assert.Equal(0, await admin.EvaluateAsync<double>("scrollY"));
    }

    /// <summary>Where the setup button is at each width.</summary>
    private static async Task<string> PlacesAsync(IPage page)
    {
        var places = new List<string>();
        foreach (var width in Pages.Widths)
        {
            await page.SetViewportSizeAsync(width, 800);
            places.Add($"{width}: {await page.EvaluateAsync<int>("() => Math.round(document.querySelector('button.primary').getBoundingClientRect().top + scrollY)")}");
        }

        await page.SetViewportSizeAsync(1280, 800);
        return string.Join(", ", places);
    }

    public sealed class App : WebApp
    {
        protected override bool SetUp => false;

        protected override bool Priced => false;

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await AdminData.SeedAsync(Database.Source);
            await using var connection = await Database.Source.OpenConnectionAsync();
            await connection.ExecuteAsync("DELETE FROM release.notice; DELETE FROM release.layout_diff; DELETE FROM release.validation_result; DELETE FROM release.release_event; DELETE FROM release.release; DELETE FROM release.dataset");
        }
    }
}

/// <summary>Where CPT content is served, as the screens name each place and as the server answers (CPT-10, ADR 0067).</summary>
internal static class Cpt
{
    public static readonly string[] Places = ["Web app", "REST API, for clients other than the web app", "Bulk results and exports", "Archived file downloads", "MCP server, which also needs the AI use statement for MCP"];

    /// <summary>Foundry too, though none is connected: connecting one later asks nothing again (CPT-05).</summary>
    public static async Task AllowsAiAsync(IPage page) =>
        Assert.Equal("foundry,mcp,web_search", await page.EvaluateAsync<string>("async () => (await (await fetch('/api/v1/admin/cpt')).json()).ai.map(a => a.destination).sort().join(',')"));

    public static async Task ServesEverywhereAsync(IPage page) =>
        Assert.Equal("archivedFiles,exports,mcp,rest,web", await page.EvaluateAsync<string>(
            "async () => { const { serving } = await (await fetch('/api/v1/admin/cpt')).json(); return Object.keys(serving).filter(k => serving[k]).sort().join(','); }"));
}
