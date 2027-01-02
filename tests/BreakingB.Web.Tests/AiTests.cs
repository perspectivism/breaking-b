using BreakingB.Admin;
using BreakingB.Api.Tests;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// AI features in the web app (AI-01, AI-04, AI-14, ADM-11), against a synthetic Foundry: <see cref="RecordedFoundry"/>
/// answers every model call, and no request leaves the test.
/// </summary>
public sealed partial class AiTests(AiTests.App web) : IClassFixture<AiTests.App>, IAsyncLifetime
{
    /// <summary>The general questions offered as links; the other written answers reply to typed questions.</summary>
    private static readonly string[] Offered =
        ["what-is-allowed-amount", "how-fee-schedules-work", "how-cost-sharing-works", "what-modifiers-do", "why-estimates-differ"];

    private static readonly string[] FirstPage = ["N1"];
    private static readonly string[] SecondLine = ["L2"];
    private static readonly string[] FirstLine = ["1"];
    private static readonly string[] FirstStep = ["S1"];
    private static readonly string[] PastedLine = ["L1"];
    private static readonly string[] WebPage = ["N1"];
    private static readonly string[] NewEquipment = ["NU"];

    /// <summary>Tests run in any order, so each starts with AI off, whatever the one before it left.</summary>
    public async ValueTask InitializeAsync() => await web.AiAsync(false);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    [Trait("Req", "AI-04")]
    [Trait("Req", "ADM-11")]
    public async Task Web_lookup_goes_on_only_with_its_terms_shown_and_the_limits_are_saved_with_it()
    {
        var page = await AdminAsync("/admin/settings");
        await page.OpenRowAsync("AI features");
        var web = page.GetByLabel("Web lookup of missing codes", new() { Exact = false });
        await Expect(web).ToBeDisabledAsync();
        await page.GetByLabel("AI features on", new() { Exact = false }).CheckAsync();
        await Expect(page.GetByText("Web IQ", new() { Exact = false }).First).ToBeVisibleAsync();
        // It is ticked with AI, and comes back as it was left when AI is unticked and ticked again.
        await Expect(web).ToBeCheckedAsync();
        await Expect(page.GetByText("Breaking B shows each lookup of a code or rate and asks before sending it. Two are sent at once: a question in Ask about this price that nothing here answers, and a code in Explain … in plain language that only a shortened description is loaded for. Microsoft charges for each search.")).ToBeVisibleAsync();
        await web.UncheckAsync();
        await page.GetByLabel("AI features on", new() { Exact = false }).UncheckAsync();
        await page.GetByLabel("AI features on", new() { Exact = false }).CheckAsync();
        await Expect(web).Not.ToBeCheckedAsync();
        await web.CheckAsync();
        await page.GetByLabel("Web lookup requests a day", new() { Exact = false }).FillAsync("40");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Saved." })).ToBeVisibleAsync();

        await page.ReloadAsync();
        await page.OpenRowAsync("AI features");
        await Expect(page.GetByLabel("Web lookup of missing codes", new() { Exact = false })).ToBeCheckedAsync();
        await Expect(page.GetByLabel("Web lookup requests a day", new() { Exact = false })).ToHaveValueAsync("40");

        // Back off, so the other tests in this class see AI as they expect.
        await page.GetByLabel("AI features on", new() { Exact = false }).UncheckAsync();
        await Expect(page.GetByLabel("Web lookup of missing codes", new() { Exact = false })).Not.ToBeCheckedAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Saved." })).ToBeVisibleAsync();
    }

    /// <summary>With web lookup on, an Admin can let it use CPT codes, and stop it, without the API (CPT-05, ADR 0067).</summary>
    [Fact]
    [Trait("Req", "AI-04")]
    [Trait("Req", "CPT-05")]
    public async Task Web_search_is_allowed_for_CPT_content_on_its_page_only_while_web_lookup_is_on()
    {
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.license_text (sha256, source_url, body, first_read_at, last_read_at)
            VALUES (repeat('6', 64), 'https://license.example.com/synthetic', 'Synthetic license text.', now(), now()) ON CONFLICT DO NOTHING;
            """);
        await web.AiAsync(true);
        try
        {
            var page = await AdminAsync("/admin/cpt", 375);
            var search = page.GetByRole(AriaRole.Region, new() { Name = "Web search" });
            await page.OpenRowAsync("AI use of CPT content");
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Microsoft Foundry models" })).ToBeVisibleAsync();
            await Expect(search).ToHaveCountAsync(0);

            await web.AiAsync(true, webLookup: true);
            await page.ReloadAsync();
            foreach (var statement in await StatementsAsync(page))
            {
                await statement.CheckAsync();
            }

            await page.GetByRole(AriaRole.Button, new() { Name = "Accept the license" }).ClickAsync();
            await Expect(page.GetByText("License accepted.", new() { Exact = false })).ToBeVisibleAsync();
            Assert.False(await MaySearchAsync(connection));
            // Without its statement ticked, Allow says what to do; with it, the button that replaces it takes the keyboard.
            var allow = search.GetByRole(AriaRole.Button, new() { Name = "Allow" });
            await allow.ClickAsync();
            await Expect(search.GetByRole(AriaRole.Status)).ToHaveTextAsync("Tick the statement above first, then Allow.");
            await search.GetByLabel("web search service used by web lookup", new() { Exact = false }).CheckAsync();
            var at = await TopAsync(allow);
            await allow.PressAsync("Enter");
            await Expect(search).ToContainTextAsync("Allowed by");
            // The statement confirmed stays in view, and the button that undoes it is where Allow was.
            await Expect(search.GetByLabel("web search service used by web lookup", new() { Exact = false })).ToBeCheckedAsync();
            await Expect(search.GetByRole(AriaRole.Status)).ToHaveTextAsync("AI use allowed.");
            var withdraw = search.GetByRole(AriaRole.Button, new() { Name = "Withdraw" });
            await Expect(withdraw).ToBeFocusedAsync();
            Assert.Equal(at, await TopAsync(withdraw), 1.0);
            await withdraw.PressAsync("Enter");
            await Expect(search.GetByRole(AriaRole.Checkbox)).ToBeFocusedAsync();
            await search.GetByRole(AriaRole.Checkbox).CheckAsync();
            await allow.ClickAsync();
            await Expect(withdraw).ToBeVisibleAsync();
            // The second press of a double click does not undo it.
            await withdraw.DispatchEventAsync("click", new { detail = 2 });
            await Expect(withdraw).ToBeVisibleAsync();
            Assert.True(await MaySearchAsync(connection));
            Assert.False(await page.OverflowsAsync(), "Scrolls sideways at 375 px.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());

            // Turning web lookup off keeps a line already allowed in view, so it can still be withdrawn.
            await web.AiAsync(true);
            await page.ReloadAsync();
            await page.OpenRowAsync("AI use of CPT content");
            await withdraw.PressAsync("Enter");
            await Expect(search).ToHaveCountAsync(0);
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "AI use of CPT content" }).SummaryOf()).ToBeFocusedAsync();
            await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "AI use withdrawn." })).ToBeInViewportAsync();
            Assert.False(await MaySearchAsync(connection));

            // The MCP server needs its own line, and every message says so until it has it (CPT-10).
            await page.OpenRowAsync("Where CPT codes show");
            await page.GetByLabel("Web app", new() { Exact = true }).CheckAsync();
            await page.GetByLabel("MCP server", new() { Exact = false }).CheckAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Save places" }).ClickAsync();
            const string Mcp = "The MCP server shows CPT codes once you allow it under AI use of CPT content, below.";
            await Expect(page.GetByText("Places saved. " + Mcp)).ToBeVisibleAsync();
            await page.OpenRowAsync("License");
            foreach (var statement in await StatementsAsync(page))
            {
                await statement.CheckAsync();
            }

            await page.GetByRole(AriaRole.Button, new() { Name = "Accept the license" }).ClickAsync();
            await Expect(page.GetByText("License accepted. CPT codes show in the other places ticked below. " + Mcp, new() { Exact = false })).ToBeVisibleAsync();
            await page.GetByLabel("REST API", new() { Exact = false }).ClickAsync();
            foreach (var statement in await StatementsAsync(page))
            {
                await statement.CheckAsync();
            }

            await page.GetByRole(AriaRole.Button, new() { Name = "Accept the license" }).ClickAsync();
            await Expect(page.GetByText("to use the ones ticked now. " + Mcp, new() { Exact = false })).ToBeVisibleAsync();

            // Removal takes its button away: its heading takes the keyboard, and the page says it was asked for.
            await page.OpenRowAsync("Remove all CPT content");
            await page.GetByLabel("to confirm", new() { Exact = false }).FillAsync("remove all CPT content");
            await page.GetByRole(AriaRole.Button, new() { Name = "Remove", Exact = true }).PressAsync("Enter");
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Remove all CPT content" }).SummaryOf()).ToBeFocusedAsync();
            await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Removal asked for." })).ToBeVisibleAsync();
        }
        finally
        {
            await web.AiAsync(false);
            await connection.ExecuteAsync("DELETE FROM ops.setting WHERE key = 'cpt'; DELETE FROM ops.cpt_removal");
        }

        static Task<double> TopAsync(ILocator locator) => locator.EvaluateAsync<double>("e => e.getBoundingClientRect().top");

        static async Task<IReadOnlyList<ILocator>> StatementsAsync(IPage page)
        {
            var boxes = page.GetByRole(AriaRole.Group, new() { Name = "Confirm each statement" }).GetByRole(AriaRole.Checkbox);
            await Expect(boxes.First).ToBeVisibleAsync();
            return await boxes.AllAsync();
        }

        static async Task<bool> MaySearchAsync(Npgsql.NpgsqlConnection connection) =>
            (await CptState.ReadAsync(connection, DateOnly.FromDateTime(DateTime.UtcNow))).MaySend(BreakingB.Ai.Destinations.WebSearch);
    }

    /// <summary>
    /// Foundry connected after setup, which then did not ask: turning AI on offers CPT use, ticked as in setup. Where AI is
    /// on already without it, the box is there to tick and nothing counts as changed until it is.
    /// </summary>
    [Fact]
    [Trait("Req", "CPT-05")]
    [Trait("Req", "AI-01")]
    public async Task Turning_AI_on_offers_CPT_use_ticked_while_the_license_holds()
    {
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.license_text (sha256, source_url, body, first_read_at, last_read_at)
            VALUES (repeat('6', 64), 'https://license.example.com/synthetic', 'Synthetic license text.', now(), now()) ON CONFLICT DO NOTHING;
            """);
        try
        {
            var page = await AdminAsync("/admin/settings", 375);
            await page.OpenRowAsync("AI features");
            var on = page.GetByLabel("AI features on", new() { Exact = false });
            var cpt = page.GetByLabel("Use CPT codes with AI", new() { Exact = true });
            var lookup = page.GetByLabel("Web lookup of missing codes", new() { Exact = false });
            var search = page.GetByLabel("Use CPT codes in web lookup", new() { Exact = true });
            var save = page.GetByRole(AriaRole.Button, new() { Name = "Save changes" });
            var saved = page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Saved." });

            // No CPT license: nothing to allow.
            await on.CheckAsync();
            await Expect(lookup).ToBeCheckedAsync();
            await Expect(cpt).ToHaveCountAsync(0);
            await Expect(search).ToHaveCountAsync(0);
            await on.UncheckAsync();

            await page.GotoAsync("/admin/cpt");
            var statements = page.GetByRole(AriaRole.Group, new() { Name = "Confirm each statement" }).GetByRole(AriaRole.Checkbox);
            await Expect(statements.First).ToBeVisibleAsync();
            foreach (var statement in await statements.AllAsync())
            {
                await statement.CheckAsync();
            }

            await page.GetByRole(AriaRole.Button, new() { Name = "Accept the license" }).ClickAsync();
            await Expect(page.GetByText("License accepted.", new() { Exact = false })).ToBeVisibleAsync();
            Assert.False(await AllowedAsync());

            await page.GotoAsync("/admin/settings");
            await page.OpenRowAsync("AI features");
            await Expect(cpt).ToHaveCountAsync(0);
            await on.CheckAsync();
            await Expect(cpt).ToBeCheckedAsync();
            await Expect(cpt).ToHaveAccessibleDescriptionAsync(new System.Text.RegularExpressions.Regex("I confirm that sending CPT content to the Foundry models"));
            // Web lookup is ticked with AI, and its use of CPT codes with it; the box is there only while web lookup is.
            await Expect(search).ToBeCheckedAsync();
            await Expect(search).ToHaveAccessibleDescriptionAsync(new System.Text.RegularExpressions.Regex("I confirm that sending CPT content to the web search service"));
            await lookup.UncheckAsync();
            await Expect(search).ToHaveCountAsync(0);
            await lookup.CheckAsync();
            await Expect(search).ToBeCheckedAsync();
            Assert.False(await page.OverflowsAsync(), "Scrolls sideways at 375 px.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
            if (Environment.GetEnvironmentVariable("LOOK") is { } look)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(look, "ai-375.png"), FullPage = true });
                await page.SetViewportSizeAsync(1280, 800);
                await page.ScreenshotAsync(new() { Path = Path.Combine(look, "ai-1280.png"), FullPage = true });
                await page.SetViewportSizeAsync(375, 720);
            }

            await save.ClickAsync();
            await Expect(saved).ToBeVisibleAsync();
            await Expect(cpt).ToHaveCountAsync(0);
            await Expect(search).ToHaveCountAsync(0);
            Assert.True(await AllowedAsync());
            Assert.True(await AllowedAsync(BreakingB.Ai.Destinations.WebSearch));

            // On already without it: unticked, and not a change until it is ticked.
            await page.GotoAsync("/admin/cpt");
            await page.OpenRowAsync("AI use of CPT content");
            await page.GetByRole(AriaRole.Region, new() { Name = "Microsoft Foundry models" }).GetByRole(AriaRole.Button, new() { Name = "Withdraw" }).PressAsync("Enter");
            await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "AI use withdrawn." })).ToBeVisibleAsync();
            await page.GotoAsync("/admin/settings");
            await page.OpenRowAsync("AI features");
            await Expect(cpt).Not.ToBeCheckedAsync();
            await Expect(page.GetByText("Not saved yet")).ToHaveCountAsync(0);
            await cpt.CheckAsync();
            await Expect(page.GetByText("Not saved yet")).ToBeVisibleAsync();
            await save.ClickAsync();
            await Expect(saved).ToBeVisibleAsync();
            Assert.True(await AllowedAsync());
        }
        finally
        {
            await web.AiAsync(false);
            await connection.ExecuteAsync("DELETE FROM ops.setting WHERE key = 'cpt'; DELETE FROM ops.cpt_removal; UPDATE ops.license_acceptance SET withdrawn_at = now(), withdrawn_by = 'admin' WHERE withdrawn_at IS NULL");
        }

        async Task<bool> AllowedAsync(string destination = BreakingB.Ai.Destinations.Foundry) =>
            (await CptState.ReadAsync(connection, DateOnly.FromDateTime(DateTime.UtcNow))).MaySend(destination);
    }

    [Fact]
    [Trait("Req", "AI-12")]
    [Trait("Req", "ADM-06")]
    public async Task Status_shows_each_model_role_with_its_status_and_the_sign_in()
    {
        var page = await AdminAsync("/admin/status");
        await page.OpenRowAsync("AI features");
        var roles = page.GetByRole(AriaRole.Table, new() { Name = "Model roles" });
        await Expect(roles.GetByRole(AriaRole.Row)).ToHaveCountAsync(4);
        await Expect(roles).ToContainTextAsync("Provisional");
        await Expect(roles).ToContainTextAsync("Never");
        // The synthetic token is not a JSON Web Token, so its object ID cannot be read.
        await Expect(page.GetByText("object ID could not be read", new() { Exact = false })).ToBeVisibleAsync();

        // AI is turned on in Settings, so Status leads to that row there, opened and in view.
        foreach (var width in new[] { 1280, 375 })
        {
            await page.SetViewportSizeAsync(width, 800);
            await page.GotoAsync("/admin/status");
            await page.OpenRowAsync("AI features");
            await page.GetByRole(AriaRole.Link, new() { Name = "Turn on AI features in Settings" }).ClickAsync();
            await Expect(page.GetByLabel("AI features on", new() { Exact = false })).ToBeInViewportAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "AI features" }).SummaryOf()).ToBeFocusedAsync();
            await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Settings", Exact = true })).ToHaveAttributeAsync("aria-current", "page");
        }
    }

    [Theory]
    [InlineData("status")]
    [InlineData("settings")]
    [Trait("Req", "AI-02")]
    [Trait("Req", "ADM-06")]
    public async Task The_AI_row_follows_search_by_meaning_until_it_is_ready_or_says_why_it_stopped(string screen)
    {
        // Off: nothing about it.
        var page = await AdminAsync($"/admin/{screen}");
        var row = page.Locator($"#{screen}-ai").Locator("xpath=ancestor::summary");
        await Expect(row).ToContainTextAsync("Off.");
        await Expect(row).Not.ToContainTextAsync("Search by meaning");

        await web.AiAsync(true);
        try
        {
            await page.ReloadAsync();
            await Expect(row).ToContainTextAsync("Search by meaning: starting.");

            var body = "";
            await page.RouteAsync("**/api/v1/admin/ai/search-by-meaning", route => route.FulfillAsync(new() { ContentType = "application/json", Body = body }));
            foreach (var (name, state, words) in new[]
            {
                ("preparing", """{"state":"preparing","percent":42,"minutesLeft":5,"problem":null,"usable":false}""", "getting ready, 42% done, about 5 minutes left. Until it is ready, search matches codes and words."),
                ("ready", """{"state":"ready","percent":null,"minutesLeft":null,"problem":null,"usable":true}""", "ready."),
                ("stopped", """{"state":"stopped","percent":42,"minutesLeft":null,"problem":"Microsoft Foundry's limit was reached too many times in a row. Give the embeddings deployment more tokens per minute. Breaking B tries again every 10 minutes.","usable":false}""", "stopped at 42%. Microsoft Foundry's limit"),
            })
            {
                body = state;
                // From "starting" and "preparing" the page follows by itself; from a resting state a new visit shows it at once.
                if (name == "stopped")
                {
                    await page.ReloadAsync();
                }

                await Expect(row).ToContainTextAsync($"Search by meaning: {words}", new() { Timeout = 15_000 });
                if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
                {
                    foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
                    {
                        await page.EmulateMediaAsync(new() { ColorScheme = scheme });
                        await page.WaitForTimeoutAsync(500);
                        foreach (var width in new[] { 320, 375, 768, 1280 })
                        {
                            await page.SetViewportSizeAsync(width, 900);
                            await row.ScreenshotAsync(new() { Path = Path.Combine(folder, $"meaning-{screen}-{name}-{scheme}-{width}.png") });
                        }
                    }
                }
            }
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    [Fact]
    [Trait("Req", "AI-14")]
    [Trait("Req", "EXP-09")]
    [Trait("Req", "OBJ-06")]
    public async Task Explain_in_plain_language_shows_a_labeled_explanation_beside_the_description()
    {
        // AI off: no button.
        var page = await WorksheetAsync("E0100");
        await Expect(page.Locator(".line .description")).ToHaveTextAsync("Synthetic cane, any material");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "in plain language" })).ToHaveCountAsync(0);

        await web.AiAsync(true);
        try
        {
            web.Foundry.Answer(new { text = "A synthetic walking cane made of any material." });
            page = await WorksheetAsync("E0100", 320);
            await page.GetByRole(AriaRole.Button, new() { Name = "Explain E0100 in plain language" }).ClickAsync();

            // Labeled, beside the description it explains, which stays as it was with its source named.
            var explanation = page.GetByRole(AriaRole.Region, new() { Name = "AI explanation of E0100" });
            await Expect(explanation).ToContainTextAsync("AI explanation");
            await Expect(explanation).ToContainTextAsync("A synthetic walking cane made of any material.");
            await Expect(explanation).ToContainTextAsync("Written by AI from CMS's description, “Synthetic cane, any material”, and general medical knowledge.");
            // The file and row are with the code's other details, not under the words.
            await Expect(explanation).Not.ToContainTextAsync(" row ");
            await page.GetByText("About this code", new() { Exact = true }).ClickAsync();
            await Expect(page.Locator(".line-details")).ToContainTextAsync("Description the AI explanation used: CMS hcpcs");
            await Expect(page.Locator(".line .description")).ToHaveTextAsync("Synthetic cane, any material");

            Assert.False(await page.OverflowsAsync(), "Scrolls sideways at 320 px.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // A clipped description is backed by the pages read, each linked; without one, the words say that nothing backs them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "AI-14")]
    [Trait("Req", "EXP-09")]
    public async Task An_explanation_links_the_pages_read_or_says_that_it_is_not_verified(bool read)
    {
        await web.AiAsync(true);
        try
        {
            var page = await WorksheetAsync("E0100", 320);
            await page.RouteAsync("**/api/v1/codes/explain", route => route.FulfillAsync(new()
            {
                ContentType = "application/json",
                Body = """{"cached":false,"code":"E0100","label":"AI explanation","text":"A synthetic walking cane made of any material.","original":"Synthetic cane","originalPublisher":"CMS","originalType":"short","promptVersion":"test","source":{"kind":"dataset","dataset":"hcpcs","file":"synthetic.txt"},"pages":"""
                    + (read ? """[{"title":"CMS, Canes","url":"https://www.cms.gov/synthetic/canes","retrievedAt":"2026-05-01T12:00:00Z"},{"title":"medical.example.com, Walking aids","url":"https://medical.example.com/canes","retrievedAt":"2026-05-01T12:00:00Z"}]}""" : "[]}"),
            }));
            await page.GetByRole(AriaRole.Button, new() { Name = "Explain E0100 in plain language" }).ClickAsync();
            var explanation = page.GetByRole(AriaRole.Region, new() { Name = "AI explanation of E0100" });
            const string Unverified = "No source page could be read, so this explanation is not verified.";
            if (read)
            {
                await Expect(explanation).ToContainTextAsync("Written by AI from CMS's description, “Synthetic cane”, and these pages: CMS, Canes, medical.example.com, Walking aids.");
                await Expect(explanation.GetByRole(AriaRole.Link, new() { Name = "CMS, Canes" })).ToHaveAttributeAsync("href", "https://www.cms.gov/synthetic/canes");
                await Expect(explanation.GetByRole(AriaRole.Link)).ToHaveCountAsync(2);
                await Expect(explanation).Not.ToContainTextAsync(Unverified);
            }
            else
            {
                await Expect(explanation).ToContainTextAsync($"and general medical knowledge. {Unverified}");
            }

            Assert.False(await page.OverflowsAsync(), "Scrolls sideways at 320 px.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
                {
                    await page.EmulateMediaAsync(new() { ColorScheme = scheme });
                    await page.WaitForTimeoutAsync(500);
                    foreach (var width in new[] { 320, 375, 768, 1280 })
                    {
                        await page.SetViewportSizeAsync(width, 900);
                        await page.Locator(".line").First.ScreenshotAsync(new() { Path = Path.Combine(folder, $"explain-{read}-{scheme}-{width}.png") });
                    }
                }
            }
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // With search by meaning ready, the box lists what has the words, then what only means the same, from one server.
    [Fact]
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "AI-02")]
    public async Task The_search_box_finds_by_meaning_under_its_own_heading()
    {
        await web.AiAsync(true);
        var foundry = web.Foundry.Connect();
        try
        {
            var gate = new BreakingB.Ai.Gate(web.Database.Source, foundry, TimeProvider.System);
            Assert.Null((await new BreakingB.Ai.EmbeddingIndex(web.Database.Source, gate, foundry, TimeProvider.System).RunAsync(TestContext.Current.CancellationToken)).Problem);
            var page = await web.OpenAsync(1280, identity: $"meaning-{Guid.NewGuid():N}");
            await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
            await page.GotoAsync("/");
            await page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" }).FillAsync("stick");
            var list = page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" });
            await Expect(list.Locator(".group")).ToHaveTextAsync(["Close matches"]);
            await Expect(list.GetByRole(AriaRole.Option).First).ToContainTextAsync("E0100");
        }
        finally
        {
            await web.AiAsync(false);
            await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
            await connection.ExecuteAsync("DELETE FROM search.embedding_index");
        }
    }

    // An explanation takes seconds: a ring turns beside the words until it is there, and nothing on the page moves.
    // The reason sat under the link, so the link read as explaining the edit.
    [Theory]
    [InlineData(320, false)]
    [InlineData(375, true)]
    [InlineData(768, false)]
    [InlineData(1280, true)]
    [Trait("Req", "AI-14")]
    [Trait("Req", "WS-08")]
    public async Task Why_a_line_is_denied_comes_before_the_link_that_explains_its_code(int width, bool dark)
    {
        await web.AiAsync(true);
        try
        {
            var page = await WorksheetAsync("E0100", width);
            await page.EmulateMediaAsync(new() { ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light });
            await page.GetByLabel("ZIP code").FillAsync(TestWorld.Zip);
            await page.GetByLabel("Line 1 modifiers").FillAsync("NU");
            await page.GetByLabel("Line 1 units").FillAsync("50");
            var reason = page.Locator(".line .denial");
            await Expect(reason).ToContainTextAsync("Medically unlikely edit: 50 units");
            var link = page.GetByRole(AriaRole.Button, new() { Name = "Explain E0100 in plain language" });
            var above = (await reason.BoundingBoxAsync())!;
            Assert.True((await link.BoundingBoxAsync())!.Y >= above.Y + above.Height);
            Assert.False(await page.OverflowsAsync());
            await page.WaitForTimeoutAsync(500);
            await page.LookAsync($"reason-{width}");
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    [Theory]
    [InlineData(320, false)]
    [InlineData(1280, true)]
    [Trait("Req", "AI-14")]
    public async Task A_slow_explanation_shows_that_it_goes_on(int width, bool dark)
    {
        await web.AiAsync(true);
        try
        {
            var page = await WorksheetAsync("E0100", width);
            await page.EmulateMediaAsync(new() { ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light });
            var release = new TaskCompletionSource();
            var sent = 0;
            await page.RouteAsync("**/api/v1/codes/explain", async route =>
            {
                Interlocked.Increment(ref sent);
                await release.Task;
                // Answered here: a remembered explanation would leave a reply that another test then gets.
                await route.FulfillAsync(new()
                {
                    ContentType = "application/json",
                    Body = """{"cached":false,"code":"E0100","label":"AI explanation","text":"A synthetic walking cane made of any material.","original":"Synthetic cane, any material","originalPublisher":"CMS","originalType":"long","promptVersion":"test","source":{"kind":"dataset","dataset":"hcpcs","file":"synthetic.txt"}}""",
                });
            });
            var button = page.Locator("app-explain button");
            var line = page.Locator(".line").First;
            // The line is complete before it is measured.
            await Expect(button).ToBeVisibleAsync();
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            var before = (await line.BoundingBoxAsync())!;
            await button.ClickAsync();
            await Expect(button.GetByText("Explaining…")).ToBeVisibleAsync();
            await Expect(button.GetByText("in plain language")).ToBeHiddenAsync();
            await Expect(button.Locator(".spinner")).ToBeVisibleAsync();
            Assert.Equal(before.Height, (await line.BoundingBoxAsync())!.Height);
            await page.WaitForTimeoutAsync(500);
            await page.LookAsync($"explaining-{width}");

            // Pressed again, it asks nothing more.
            await button.ClickAsync(new() { Force = true });
            release.SetResult();
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "AI explanation of E0100" })).ToContainTextAsync("A synthetic walking cane");
            Assert.Equal(1, sent);
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // A clipped description is explained with pages about the code, each named with its link.
    [Theory]
    [InlineData(320, false)]
    [InlineData(1280, true)]
    [Trait("Req", "AI-14")]
    [Trait("Req", "EXP-09")]
    public async Task An_explanation_of_a_clipped_description_names_the_pages_it_used(int width, bool dark)
    {
        const string Medical = "https://medical.example.com/walkers", Clipped = "Synth walkr fold";
        web.Web.Page(Medical, "Synthetic: E0135 is a walker that folds flat.");
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        var full = await connection.ExecuteScalarAsync<string>("SELECT long_description FROM ref.hcpcs_code WHERE code = 'E0135'");
        await connection.ExecuteAsync("UPDATE ref.hcpcs_code SET long_description = NULL, short_description = @text WHERE code = 'E0135'; DELETE FROM search.code_explanation", new { text = Clipped });
        await web.AiAsync(true, webLookup: true);
        try
        {
            web.Foundry.Searched([Medical]).Answer(new { text = "A walking frame that folds flat, for someone who needs support on both sides.", pages = FirstPage });
            var page = await WorksheetAsync("E0135", width);
            await page.EmulateMediaAsync(new() { ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light });
            await page.GetByRole(AriaRole.Button, new() { Name = "Explain E0135 in plain language" }).ClickAsync();

            var explanation = page.GetByRole(AriaRole.Region, new() { Name = "AI explanation of E0135" });
            await Expect(explanation).ToContainTextAsync("folds flat");
            await Expect(explanation.Locator(".hint")).ToHaveTextAsync($"Written by AI from CMS's description, “{Clipped}”, and this page: medical.example.com.");
            await Expect(explanation.GetByRole(AriaRole.Link)).ToHaveAttributeAsync("href", Medical);
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.WaitForTimeoutAsync(500);
                await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"explain-{width}.png") });
            }
        }
        finally
        {
            await web.AiAsync(false);
            await connection.ExecuteAsync("UPDATE ref.hcpcs_code SET long_description = @full, short_description = 'Synthetic walker' WHERE code = 'E0135'", new { full });
        }
    }

    // Nobody is asked which line a question is about: it covers them all, and the lines without a price are named.
    [Theory]
    [InlineData(320, false)]
    [InlineData(1280, true)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-03")]
    public async Task A_question_covers_every_line_without_choosing_one(int width, bool dark)
    {
        await web.AiAsync(true);
        try
        {
            var page = await WorksheetAsync(TestWorld.Cane, width);
            await page.EmulateMediaAsync(new() { ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light });
            await page.GetByLabel("ZIP code").FillAsync(TestWorld.Zip);
            await page.GetByLabel("Line 1 modifiers, separated by spaces").FillAsync("NU");
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).First.ClickAsync();
            await page.GetByLabel("Line 2 code").FillAsync("E0135");
            await page.Locator("#price").ClickAsync();

            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            await Expect(ask.GetByRole(AriaRole.Combobox)).ToHaveCountAsync(0);
            await ask.GetByRole(AriaRole.Button, new() { Name = "Why couldn't line 2 be priced?" }).ClickAsync();
            var question = ask.GetByLabel("Ask a question about the claim or any line");
            await Expect(question).ToHaveValueAsync("Why couldn't line 2 be priced?");
            web.Foundry.Answer(new { answer = new[] { new { text = "Line 2 has no rate for this date.", kind = "fact", citations = SecondLine } }, noSource = false, priceAgain = (object?)null });
            await ask.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
            await Expect(ask).ToContainTextAsync("Line 2 has no rate for this date.");
            var (_, sent) = web.Foundry.LastSent();
            Assert.Contains("E0135", sent, StringComparison.Ordinal);
            Assert.Contains(TestWorld.Cane, sent, StringComparison.Ordinal);
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } folder)
            {
                await page.WaitForTimeoutAsync(500);
                await ask.ScreenshotAsync(new() { Path = Path.Combine(folder, $"ask-{width}.png") });
            }
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-03")]
    [Trait("Req", "AI-07")]
    public async Task Ask_about_this_price_answers_with_citations_and_labels_interpretation()
    {
        await web.AiAsync(true);
        try
        {
            var page = await WorksheetAsync(TestWorld.Cane, 320);
            await page.GetByLabel("ZIP code").FillAsync(TestWorld.Zip);
            await page.GetByLabel("Line 1 modifiers, separated by spaces").FillAsync("NU");
            await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
            await Expect(page.Locator("app-line-result")).ToHaveCountAsync(1);

            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            await ask.GetByRole(AriaRole.Button, new() { Name = "Why this payment system?" }).ClickAsync();
            await Expect(ask.GetByLabel("Ask a question")).ToHaveValueAsync("Why this payment system?");
            web.Foundry.Answer(new
            {
                answer = new[]
                {
                    new { text = "The cane is priced on the synthetic equipment fee schedule.", kind = "fact", citations = FirstStep },
                    new { text = "A contractor may read this differently.", kind = "interpretation", citations = Array.Empty<string>() },
                },
                noSource = false,
                priceAgain = (object?)null,
            });
            await ask.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();

            await Expect(ask).ToContainTextAsync("AI answer");
            await Expect(ask).ToContainTextAsync("The cane is priced on the synthetic equipment fee schedule.");
            await Expect(ask.Locator("p.interpretation")).ToContainTextAsync("Interpretation: A contractor may read this differently.");
            await Expect(ask.GetByRole(AriaRole.List, new() { Name = "Sources" }).GetByRole(AriaRole.Listitem)).ToHaveCountAsync(1);
            // Its number marks the source in the list, and moves to it.
            var source = ask.GetByRole(AriaRole.List, new() { Name = "Sources" }).GetByRole(AriaRole.Listitem);
            await Expect(source).Not.ToHaveAttributeAsync("aria-current", "true");
            await ask.GetByRole(AriaRole.Button, new() { Name = "Source [1]" }).ClickAsync();
            await Expect(source).ToHaveAttributeAsync("aria-current", "true");
            await Expect(source).ToBeFocusedAsync();
            await Expect(source).ToBeInViewportAsync(new() { Ratio = 1 });

            Assert.False(await page.OverflowsAsync(), "Scrolls sideways at 320 px.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // Pressing a source's number moves nothing where the source is in sight, and always shows which one it is.
    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "ENG-10")]
    public async Task A_denied_answer_says_why_and_its_numbers_mark_their_sources(int width)
    {
        await web.AiAsync(true);
        try
        {
            var page = await WorksheetAsync(TestWorld.Cane, width);
            await page.GetByLabel("ZIP code").FillAsync(TestWorld.Zip);
            await page.GetByLabel("Line 1 modifiers, separated by spaces").FillAsync("NU");
            await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
            await Expect(page.Locator("app-line-result")).ToHaveCountAsync(1);
            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            await ask.GetByLabel("Ask a question").FillAsync("how much do 11 units of line 1 cost");
            web.Foundry.Answer(new { answer = Array.Empty<object>(), noSource = false, priceAgain = new { lines = FirstLine, units = "11", modifiers = (string[]?)null, setting = (string?)null, rentalMonth = (int?)null } });
            web.Foundry.Answer(new { asksForPrice = true, asksForRule = false, answer = Array.Empty<object>(), noSource = false, priceAgain = (object?)null });
            await ask.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
            await Expect(ask).ToContainTextAsync("Medicare denies every unit on the line");

            var sources = ask.GetByRole(AriaRole.List, new() { Name = "Sources" }).GetByRole(AriaRole.Listitem);
            await Expect(sources).ToHaveCountAsync(2);
            await sources.Last.ScrollIntoViewIfNeededAsync();
            var before = await page.EvaluateAsync<double>("scrollY");
            await ask.GetByRole(AriaRole.Button, new() { Name = "Source [2]" }).ClickAsync();
            await Expect(sources.Last).ToHaveAttributeAsync("aria-current", "true");
            if (width == 1280)
            {
                Assert.Equal(before, await page.EvaluateAsync<double>("scrollY"));
            }

            await page.LookAsync($"cite-{width}");
            await ask.GetByRole(AriaRole.Button, new() { Name = "Source [1]" }).ClickAsync();
            await Expect(sources.First).ToHaveAttributeAsync("aria-current", "true");
            await Expect(sources.Last).Not.ToHaveAttributeAsync("aria-current", "true");
            await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
            await page.WaitForTimeoutAsync(600);
            await page.LookAsync($"cite-dark-{width}");
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // The answer's card opens at once and says what is happening; with motion turned off, nothing in it moves.
    [Theory]
    [InlineData(1280, false)]
    [InlineData(320, true)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "DSN-07")]
    public async Task Asking_opens_the_answers_card_at_once_and_says_what_is_happening(int width, bool still)
    {
        await web.AiAsync(true, webLookup: true);
        try
        {
            var page = await AskPageAsync(width);
            await page.EmulateMediaAsync(new() { ReducedMotion = still ? ReducedMotion.Reduce : ReducedMotion.NoPreference });
            var release = new TaskCompletionSource();
            await page.RouteAsync("**/api/v1/questions", async route =>
            {
                await release.Task;
                await route.ContinueAsync();
            });
            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            await Expect(ask).ToContainTextAsync("Only your question and the code it is about are sent there.");
            await ask.GetByLabel("Ask a question").FillAsync("Why this payment system?");
            web.Foundry.Answer(new { answer = new[] { new { text = "It is equipment.", kind = "fact", citations = FirstStep } }, noSource = false, priceAgain = (object?)null });
            await ask.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();

            var working = ask.Locator(".working");
            await Expect(working).ToContainTextAsync("Why this payment system?");
            await Expect(ask.GetByRole(AriaRole.Status).First).ToContainTextAsync("Reading your estimate and CMS documents…");
            Assert.Equal(!still, await working.EvaluateAsync<bool>("e => e.getAnimations({ subtree: true }).length > 0"));
            Assert.False(await page.OverflowsAsync(), "Scrolls sideways.");

            release.SetResult();
            await Expect(ask).ToContainTextAsync("It is equipment.");
            await Expect(working).ToHaveCountAsync(0);
            await Expect(ask.Locator(".asked")).ToHaveTextAsync("Why this payment system?");
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // An answer belongs to the estimate it was asked about: one that comes after another was priced is not shown under it.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-03")]
    public async Task An_answer_that_comes_after_a_new_price_is_not_shown_under_it()
    {
        await web.AiAsync(true);
        try
        {
            var page = await AskPageAsync(1280);
            var (release, answered) = (new TaskCompletionSource(), new TaskCompletionSource());
            await page.RouteAsync("**/api/v1/questions", async route =>
            {
                await release.Task;
                try
                {
                    await route.FulfillAsync(new() { ContentType = "application/json", Body = """{"label":"AI answer","answer":[{"text":"It is about the first estimate.","kind":"notice","citations":[]}],"citations":[],"noSource":false,"codes":[],"webSearched":false,"promptVersion":"test"}""" });
                }
                catch (PlaywrightException)
                {
                    // The page no longer waits for it.
                }

                answered.SetResult();
            });
            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            await ask.GetByLabel("Ask a question").FillAsync("Why this payment system?");
            await ask.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
            await Expect(ask.Locator(".working")).ToHaveCountAsync(1);

            await page.GetByLabel("Units").First.FillAsync("2");
            await page.GetByRole(AriaRole.Button, new() { Name = "Reprice claim" }).ClickAsync();
            await Expect(ask.Locator(".working")).ToHaveCountAsync(0);
            release.SetResult();
            await answered.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            await ask.GetByLabel("Ask a question").FillAsync("And now?");
            await Expect(ask.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true })).ToBeEnabledAsync();
            await Expect(ask).Not.ToContainTextAsync("It is about the first estimate.");
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // What was sent to web search is shown, since it names the service a question calls "this".
    [Theory]
    [InlineData(1280)]
    [InlineData(320)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task An_answer_from_the_web_says_what_was_searched_for(int width)
    {
        const string Standalone = "How often does Medicare cover a standard cane, E0100?";
        await web.AiAsync(true, webLookup: true);
        try
        {
            var page = await AskPageAsync(width);
            await page.RouteAsync("**/api/v1/questions", route => route.FulfillAsync(new()
            {
                ContentType = "application/json",
                Body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    label = "AI answer",
                    answer = new[] { new { text = "Synthetic: Medicare covers a cane once every five years.", kind = "fact", citations = WebPage } },
                    citations = new[] { new { id = "N1", kind = "document", title = "Synthetic: canes and crutches", url = "https://www.cms.gov/synthetic/canes" } },
                    noSource = false,
                    codes = Array.Empty<object>(),
                    webSearched = true,
                    searchedFor = Standalone,
                    promptVersion = "synthetic",
                }),
            }));
            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            await ask.GetByLabel("Ask a question").FillAsync("How often is this covered?");
            await ask.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();

            await Expect(ask).ToContainTextAsync($"CMS and Medicare contractor websites were searched for “{Standalone}”.");
            Assert.False(await page.OverflowsAsync(), "Scrolls sideways.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } look)
            {
                await ask.ScreenshotAsync(new() { Path = Path.Combine(look, $"searched-{width}.png") });
            }
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // The suggested question about last year is answered by the engine, also while the model cannot be reached.
    [Theory]
    [InlineData(1280)]
    [InlineData(320)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-03")]
    public async Task What_changed_since_last_year_is_answered_without_AI(int width)
    {
        await web.AiAsync(true);
        try
        {
            var page = await AskPageAsync(width);
            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            await ask.GetByRole(AriaRole.Button, new() { Name = "What changed since last year?" }).ClickAsync();
            var sent = web.Foundry.Requests.Count;
            await ask.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();

            await Expect(ask).ToContainTextAsync("Breaking B's answer");
            await Expect(ask).ToContainTextAsync("a year earlier");
            Assert.Equal(sent, web.Foundry.Requests.Count);
            Assert.False(await page.OverflowsAsync(), "Scrolls sideways.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } look)
            {
                await ask.ScreenshotAsync(new() { Path = Path.Combine(look, $"last-year-{width}.png") });
            }
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // Asked for a code, Breaking B's own search finds it, and one press puts it on the claim.
    [Theory]
    [InlineData(1280)]
    [InlineData(320)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-03")]
    public async Task A_code_found_for_a_question_can_be_added_to_the_claim(int width)
    {
        await web.AiAsync(true);
        try
        {
            var page = await AskPageAsync(width);
            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            await ask.GetByLabel("Ask a question").FillAsync("What's the code for the folding walker?");
            web.Foundry.Wants("folding walker", onlyCode: true, "walker, folding").Picks("E0135");
            await ask.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();

            var codes = ask.GetByRole(AriaRole.List, new() { Name = "Codes found" });
            await Expect(codes.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(1);
            await Expect(codes).ToContainTextAsync("E0135 Synthetic walker, folding");
            await Expect(ask.GetByRole(AriaRole.List, new() { Name = "Sources" })).ToHaveCountAsync(0);
            await codes.GetByRole(AriaRole.Button, new() { Name = "Add E0135 to the claim" }).ClickAsync();

            await Expect(codes).ToContainTextAsync("Added as line 2");
            await Expect(ask).ToContainTextAsync("Choose Reprice claim at the top to include what you added.");
            await Expect(page.GetByLabel("Line 2 code")).ToHaveValueAsync("E0135");

            // Asked again, a code already on the claim is not offered once more.
            await ask.GetByLabel("Ask a question").FillAsync("Which code is the folding walker?");
            web.Foundry.Wants("folding walker", onlyCode: true, "walker, folding").Picks("E0135");
            await ask.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
            await Expect(codes).ToContainTextAsync("Already on line 2");
            await Expect(codes.GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
            Assert.False(await page.OverflowsAsync(), "Scrolls sideways.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // Written answers come at once, so one takes the place of another with nothing in between, and choosing the one shown
    // again changes nothing: the card stays the same element, and never says that it is working.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "DSN-07")]
    public async Task General_answers_take_each_others_place_without_a_flicker()
    {
        await web.AiAsync(true);
        try
        {
            var page = await AskPageAsync(1280);
            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            var questions = Offered.Select(id => BreakingB.Ai.Questions.Predefined[id]).ToList();
            var asked = 0;
            page.Request += (_, r) => asked += r.Url.EndsWith("/questions", StringComparison.Ordinal) ? 1 : 0;
            await ask.GetByRole(AriaRole.Button, new() { Name = questions[0] }).ClickAsync();
            await Expect(ask.Locator(".asked")).ToHaveTextAsync(questions[0]);
            await page.EvaluateAsync(
                """
                () => {
                  window.changes = 0;
                  const box = document.querySelector('.answer').parentElement;
                  window.first = document.querySelector('.answer');
                  new MutationObserver(all => { window.changes += all.length; }).observe(box, { childList: true, subtree: true, characterData: true, attributes: true });
                }
                """);

            for (var i = 0; i < 4; i++)
            {
                await ask.GetByRole(AriaRole.Button, new() { Name = questions[0] }).ClickAsync();
            }

            await page.WaitForTimeoutAsync(300);
            Assert.Equal(0, await page.EvaluateAsync<int>("window.changes"));

            foreach (var question in new[] { questions[1], questions[2], questions[1], questions[0] })
            {
                await ask.GetByRole(AriaRole.Button, new() { Name = question }).ClickAsync();
                await Expect(ask.Locator(".asked")).ToHaveTextAsync(question);
                Assert.True(await page.EvaluateAsync<bool>("document.querySelector('.answer') === window.first"), "The card was drawn anew.");
            }

            Assert.Equal(3, asked);
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // A general question has a written answer with CMS links: nothing goes to Foundry.
    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-03")]
    public async Task General_questions_have_written_answers_with_CMS_links(int width)
    {
        await web.AiAsync(true);
        try
        {
            var page = await AskPageAsync(width);
            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            var before = web.Foundry.Requests.Count;
            foreach (var question in Offered.Select(id => BreakingB.Ai.Questions.Predefined[id]))
            {
                await ask.GetByRole(AriaRole.Button, new() { Name = question }).ClickAsync();
                await Expect(ask.Locator(".answer:not(.working) .asked")).ToHaveTextAsync(question);
                await Expect(ask).ToContainTextAsync("Breaking B's answer");
                await Expect(ask).Not.ToContainTextAsync("couldn't find");
                await Expect(ask.GetByRole(AriaRole.List, new() { Name = "Sources" }).GetByRole(AriaRole.Link).First).ToHaveAttributeAsync("href", CmsLink());
                Assert.False(await page.OverflowsAsync(), "Scrolls sideways.");
            }

            Assert.Equal(before, web.Foundry.Requests.Count);
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^https://www\.(cms|medicare)\.gov/")]
    private static partial System.Text.RegularExpressions.Regex CmsLink();

    /// <summary>The worksheet with a priced cane, where the box is.</summary>
    private async Task<IPage> AskPageAsync(int width)
    {
        var page = await WorksheetAsync(TestWorld.Cane, width);
        await page.GetByLabel("ZIP code").FillAsync(TestWorld.Zip);
        await page.GetByLabel("Line 1 modifiers, separated by spaces").FillAsync("NU");
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.Locator("app-line-result")).ToHaveCountAsync(1);
        return page;
    }

    // A line that could not be priced offers the box too, with questions about why (ADR 0045). The synthetic cane is
    // priced to June 30, 2026 only.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-04")]
    public async Task A_line_that_could_not_be_priced_can_be_asked_why()
    {
        await web.AiAsync(true);
        try
        {
            var page = await WorksheetAsync(TestWorld.Cane, 320);
            await page.GetByLabel("ZIP code").FillAsync(TestWorld.Zip);
            await page.GetByLabel("Line 1 modifiers, separated by spaces").FillAsync("NU");
            await page.GetByLabel("Line 1 date of service").FillAsync("2026-08-01");
            await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Estimate unavailable" })).ToBeVisibleAsync();

            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            await Expect(ask).ToContainTextAsync("Ask questions to learn more about this result, such as why a line could or couldn't be priced");
            await Expect(ask).ToContainTextAsync("Your question is sent to AI as typed, with the claim's codes and amounts, so leave out patient details.");
            await Expect(ask.GetByRole(AriaRole.Button, new() { Name = "What would it take to price it?" })).ToBeVisibleAsync();
            await ask.GetByRole(AriaRole.Button, new() { Name = "Why couldn't this be priced?" }).ClickAsync();
            await Expect(ask.GetByLabel("Ask a question")).ToHaveValueAsync("Why couldn't this be priced?");
            await Expect(ask.GetByRole(AriaRole.Button, new() { Name = "Why this payment system?" })).ToHaveCountAsync(0);

            Assert.False(await page.OverflowsAsync(), "Scrolls sideways at 320 px.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    [Fact]
    [Trait("Req", "BULK-08")]
    [Trait("Req", "WS-05")]
    public async Task Pasted_lines_are_asked_about_as_typed_ones_are()
    {
        await web.AiAsync(true);
        try
        {
            var page = await web.OpenAsync(1280, identity: $"user-{Guid.NewGuid():N}");
            await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
            await page.GotoAsync("/");
            await page.GetByRole(AriaRole.Button, new() { Name = "Paste rows", Exact = true }).ClickAsync();
            var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Paste rows" });
            await dialog.GetByLabel("Rows copied from a spreadsheet, with the column names in the first row")
                .FillAsync($"code\tmodifiers\tdate of service\tZIP\n{TestWorld.Cane}\tNU\t2026-05-01\t{TestWorld.Zip}\n");
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Add 1 of 1 line" }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
            await Expect(page.Locator("app-line-result")).ToHaveCountAsync(1);

            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            await ask.GetByRole(AriaRole.Button, new() { Name = "Why this payment system?" }).ClickAsync();
            web.Foundry.Answer(new { answer = new[] { new { text = "Line 1 is on the synthetic schedule.", kind = "fact", citations = PastedLine } }, noSource = false, priceAgain = (object?)null });
            await ask.GetByRole(AriaRole.Button, new() { Name = "Ask", Exact = true }).ClickAsync();
            await Expect(ask).ToContainTextAsync("Line 1 is on the synthetic schedule.");
            Assert.Contains(TestWorld.Cane, web.Foundry.LastSent().Input, StringComparison.Ordinal);
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // A claim opened from an uploaded file: no question of one's own, no request to AI, nothing kept in the browser, and a
    // search with AI asks for today instead of the file's date.
    [Theory]
    [InlineData(320, true)]
    [InlineData(1280, false)]
    [Trait("Req", "BULK-08")]
    [Trait("Req", "WS-05")]
    [Trait("Req", "AI-04")]
    public async Task A_claim_opened_from_an_uploaded_file_gets_only_general_questions_and_is_never_saved(int width, bool dark)
    {
        const string Uploaded = "2026-04-07";
        await web.AiAsync(true, webLookup: true);
        try
        {
            var page = await web.OpenAsync(width, identity: $"user-{Guid.NewGuid():N}");
            await page.EmulateMediaAsync(new() { ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light });
            await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
            await page.GotoAsync("/jobs");
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Bulk jobs", Level = 1, Exact = true })).ToBeVisibleAsync();
            await page.GetByRole(AriaRole.Region, new() { Name = "Estimate what Medicare should pay" }).Locator("input[type=file]").SetInputFilesAsync(new FilePayload
            {
                Name = "claims.csv",
                MimeType = "text/csv",
                Buffer = System.Text.Encoding.UTF8.GetBytes($"claim,code,modifier,units,date,zip\n1,{TestWorld.Cane},NU,1,{Uploaded},{TestWorld.Zip}\n"),
            });
            await page.GetByRole(AriaRole.Button, new() { Name = "Price all" }).ClickAsync(new() { Timeout = 15_000 });
            await Expect(page.GetByText("Waiting to price", new() { Exact = false }).First).ToBeVisibleAsync();
            await web.RunJobsAsync();
            await page.ReloadAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Open claim 1 in the worksheet" }).ClickAsync();
            await Expect(page.GetByLabel("Line 1 code")).ToHaveValueAsync(TestWorld.Cane);
            await Expect(page.GetByText("Imported", new() { Exact = true })).ToHaveCountAsync(1);
            var asked = web.Foundry.Requests.Count;
            await page.Locator("#price").ClickAsync();
            await Expect(page.Locator("app-line-result")).ToHaveCountAsync(1);

            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Ask about this price" });
            await Expect(ask).ToContainTextAsync("This claim has details from an uploaded file, so only these general questions can be asked. They are answered without AI.");
            await Expect(ask.GetByRole(AriaRole.Textbox)).ToHaveCountAsync(0);
            await Expect(ask.GetByRole(AriaRole.Button, new() { Name = "Why this payment system?" })).ToHaveCountAsync(0);
            await ask.GetByRole(AriaRole.Button, new() { Name = "How do Medicare fee schedules work?" }).ClickAsync();
            await Expect(ask).ToContainTextAsync("Breaking B's answer");
            Assert.Equal(asked, web.Foundry.Requests.Count);
            Assert.Null(await page.EvaluateAsync<string?>("sessionStorage.getItem('breakingb.draft')"));
            Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
            if (Environment.GetEnvironmentVariable("LOOK") is { } look)
            {
                await page.WaitForTimeoutAsync(500);
                await ask.ScreenshotAsync(new() { Path = Path.Combine(look, $"uploaded-{width}.png") });
            }

            // The lookup asks for today, never the file's date (BULK-08).
            var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
            page.Request += (_, request) =>
            {
                if (request.Url.Contains("/api/", StringComparison.Ordinal) && request.Url.Contains("lookup", StringComparison.OrdinalIgnoreCase))
                {
                    sent.Enqueue(request.PostData ?? string.Empty);
                }
            };
            await page.GetByLabel("Search for a code or a service").FillAsync("cane any material");
            var options = page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" }).GetByRole(AriaRole.Option);
            await Expect(options.Last).ToHaveTextAsync("Not listed? Find the code with AI");
            await options.Last.ClickAsync();
            await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Find a code with AI" }).GetByRole(AriaRole.Link, new() { Name = "terms", Exact = false })).ToBeVisibleAsync();
            Assert.NotEmpty(sent);
            Assert.All(sent, b => Assert.DoesNotContain(Uploaded, b, StringComparison.Ordinal));
            Assert.Contains(sent, b => b.Contains("2026-05-01", StringComparison.Ordinal));
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    [Fact]
    [Trait("Req", "MCP-01")]
    [Trait("Req", "AI-04")]
    public async Task A_person_approves_their_agents_lookup_on_its_page_and_no_one_else_can()
    {
        const string CmsPage = "https://www.cms.gov/synthetic/hcpcs-codes-approval.html";
        const string Phrase = "synthetic forearm crutches";
        // A real HCPCS Level II code the test catalog does not have; the page and the description are synthetic.
        const string Found = "E0110";
        var cancel = TestContext.Current.CancellationToken;
        web.Web.Page(CmsPage, $"Synthetic code list for 2026. {Found} Synthetic crutches, forearm, pair. {TestWorld.Cane} Synthetic web words for a cane.");
        await web.AiAsync(true, webLookup: true);
        try
        {
            // What the MCP web_lookup tool does for an agent: plan the lookup and keep it for its person.
            var person = $"user-{Guid.NewGuid():N}";
            var lookup = web.Services.GetRequiredService<BreakingB.Ai.WebLookup>();
            var plan = await lookup.PlanAsync(
                new BreakingB.Ai.LookupBody { Items = [new BreakingB.Ai.LookupItemBody { Line = "p", Fields = ["code"], Phrase = Phrase }] },
                new BreakingB.Catalog.LoadRights(false, false, null), cancel);
            var approval = await lookup.RequestApprovalAsync(plan, person, cancel);

            var other = await web.OpenAsync(1280, identity: $"user-{Guid.NewGuid():N}");
            await other.GotoAsync($"/approve/{approval.Id}");
            await Expect(other.GetByText("There is no lookup waiting for you at this address.")).ToBeVisibleAsync();
            await Expect(other.GetByRole(AriaRole.Button, new() { Name = "Approve and look up" })).ToHaveCountAsync(0);

            var sentBefore = web.Foundry.Requests.Count;
            var page = await web.OpenAsync(320, identity: person);
            // A day the synthetic code set covers: the page looks up the candidates Breaking B has for today.
            await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
            await page.GotoAsync($"/approve/{approval.Id}");
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Approve a web lookup", Level = 1 })).ToBeVisibleAsync();
            var preview = page.GetByRole(AriaRole.Region, new() { Name = "Will be sent to Foundry" });
            await Expect(preview).ToContainTextAsync($"phrase “{Phrase}”");
            await Expect(preview.GetByRole(AriaRole.Checkbox, new() { Name = "Line p" })).ToBeDisabledAsync();
            Assert.Equal(sentBefore, web.Foundry.Requests.Count);
            Assert.False(await page.OverflowsAsync(), "Scrolls sideways at 320 px.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());

            web.Foundry.Searched([CmsPage]).Answer(new
            {
                findings = new[]
                {
                    new
                    {
                        passage = "P1", code = Found, description = "Synthetic crutches, forearm, pair", amount = (string?)null, amountType = (string?)null,
                        unit = (string?)null, effectiveFrom = (string?)null, effectiveTo = (string?)null, state = (string?)null, locality = (string?)null,
                        setting = (string?)null, modifiers = Array.Empty<string>(), quote = $"{Found} Synthetic crutches, forearm, pair",
                    },
                    new
                    {
                        passage = "P1", code = TestWorld.Cane, description = "Synthetic web words for a cane", amount = (string?)null, amountType = (string?)null,
                        unit = (string?)null, effectiveFrom = (string?)null, effectiveTo = (string?)null, state = (string?)null, locality = (string?)null,
                        setting = (string?)null, modifiers = Array.Empty<string>(), quote = $"{TestWorld.Cane} Synthetic web words for a cane",
                    },
                },
            });
            await preview.GetByRole(AriaRole.Button, new() { Name = "Approve and look up" }).ClickAsync();

            var results = page.GetByRole(AriaRole.Region, new() { Name = "Web lookup results" });
            await Expect(results).ToContainTextAsync("Synthetic crutches, forearm, pair");
            Assert.Equal("confirmed", (await lookup.ApprovalAsync(approval.Id, person, cancel))!.Status);

            // A code Breaking B has keeps its Medicare description; the agent reads the results, so nothing is added here.
            var candidates = results.GetByRole(AriaRole.List, new() { Name = "Codes found" });
            await Expect(candidates).ToContainTextAsync("Synthetic cane, any material");
            await Expect(candidates).Not.ToContainTextAsync("Synthetic web words for a cane");
            await Expect(candidates.GetByRole(AriaRole.Button)).ToHaveCountAsync(0);

            // Opened again, the page shows what was found and cannot run it twice.
            await page.ReloadAsync();
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Web lookup results" })).ToContainTextAsync("Synthetic crutches, forearm, pair");
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Approve and look up" })).ToHaveCountAsync(0);

            // Not now leaves the lookup waiting; one that expires while its page is open says so and sends nothing.
            var late = (await lookup.RequestApprovalAsync(plan, person, cancel)).Id;
            await page.GotoAsync($"/approve/{late}");
            await page.GetByRole(AriaRole.Button, new() { Name = "Not now" }).ClickAsync();
            await Expect(page).ToHaveURLAsync(new Uri(web.Address, "/").ToString());
            Assert.Equal("pending", (await lookup.ApprovalAsync(late, person, cancel))!.Status);
            await page.GotoAsync($"/approve/{late}");
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Approve and look up" })).ToBeEnabledAsync();
            await using (var connection = await web.Database.Source.OpenConnectionAsync(cancel))
            {
                await connection.ExecuteAsync(
                    "UPDATE ops.lookup_approval SET created_at = now() - interval '20 minutes', expires_at = now() - interval '10 minutes' WHERE id = @late",
                    new { late });
            }

            var sentLate = web.Foundry.Requests.Count;
            await page.GetByRole(AriaRole.Button, new() { Name = "Approve and look up" }).ClickAsync();
            await Expect(page.GetByText("This lookup expired before it was approved.")).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Approve and look up" })).ToHaveCountAsync(0);
            Assert.Equal(sentLate, web.Foundry.Requests.Count);
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    [Theory]
    [Trait("Req", "MCP-01")]
    [Trait("Req", "RESP-03")]
    [MemberData(nameof(Screens))]
    public async Task The_approval_page_passes_accessibility_checks_in_each_state(int width, ColorScheme scheme)
    {
        const string CmsPage = "https://www.cms.gov/synthetic/hcpcs-codes-screens.html";
        const string Phrase = "synthetic wheeled walker";
        // A real HCPCS Level II code the test catalog does not have; the page and the description are synthetic.
        const string Found = "E0141";
        var cancel = TestContext.Current.CancellationToken;
        web.Web.Page(CmsPage, $"Synthetic code list for 2026. {Found} Synthetic walker, wheeled.");
        await web.AiAsync(true, webLookup: true);
        try
        {
            var person = $"user-{Guid.NewGuid():N}";
            var lookup = web.Services.GetRequiredService<BreakingB.Ai.WebLookup>();
            async Task<Guid> RequestAsync()
            {
                var plan = await lookup.PlanAsync(
                    new BreakingB.Ai.LookupBody { Items = [new BreakingB.Ai.LookupItemBody { Line = "p", Fields = ["code"], Phrase = Phrase }] },
                    new BreakingB.Catalog.LoadRights(false, false, null), cancel);
                return (await lookup.RequestApprovalAsync(plan, person, cancel)).Id;
            }

            var page = await web.OpenAsync(width, scheme, identity: person);
            await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
            async Task CheckAsync(string state)
            {
                Assert.False(await page.OverflowsAsync(), $"{state}: scrolls sideways at {width} px.");
                var violations = await page.AccessibilityAsync();
                Assert.True(violations.Length == 0, $"{state}: {violations.Describe()}");
            }

            await page.GotoAsync($"/approve/{await RequestAsync()}");
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Will be sent to Foundry" })).ToBeVisibleAsync();
            await CheckAsync("preview");

            var done = await RequestAsync();
            web.Foundry.Searched([CmsPage]).Answer(new
            {
                findings = new[]
                {
                    new
                    {
                        passage = "P1", code = Found, description = "Synthetic walker, wheeled", amount = (string?)null, amountType = (string?)null,
                        unit = (string?)null, effectiveFrom = (string?)null, effectiveTo = (string?)null, state = (string?)null, locality = (string?)null,
                        setting = (string?)null, modifiers = Array.Empty<string>(), quote = $"{Found} Synthetic walker, wheeled",
                    },
                },
            });
            Assert.Null((await lookup.ConfirmAsync(done, person, servesLevelOne: false, cancel)).Problem);
            await page.GotoAsync($"/approve/{done}");
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Web lookup results" })).ToContainTextAsync("Synthetic walker, wheeled");
            await CheckAsync("results");

            var expired = await RequestAsync();
            await using (var connection = await web.Database.Source.OpenConnectionAsync(cancel))
            {
                await connection.ExecuteAsync("UPDATE ops.lookup_approval SET created_at = now() - interval '20 minutes', expires_at = now() - interval '10 minutes' WHERE id = @expired", new { expired });
            }

            await page.GotoAsync($"/approve/{expired}");
            await Expect(page.GetByText("This lookup expired before it was approved.")).ToBeVisibleAsync();
            await CheckAsync("expired");

            await page.GotoAsync($"/approve/{Guid.NewGuid()}");
            await Expect(page.GetByText("There is no lookup waiting for you at this address.")).ToBeVisibleAsync();
            await CheckAsync("no lookup");
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    public static TheoryData<int, ColorScheme> Screens()
    {
        var data = new TheoryData<int, ColorScheme>();
        foreach (var width in Pages.Widths)
        {
            data.Add(width, ColorScheme.Light);
            data.Add(width, ColorScheme.Dark);
        }

        return data;
    }

    [Fact]
    [Trait("Req", "AI-04")]
    [Trait("Req", "SRCH-02")]
    public async Task Search_with_Foundry_previews_what_is_sent_and_adds_a_candidate_to_the_worksheet()
    {
        const string CmsPage = "https://www.cms.gov/synthetic/hcpcs-codes.html";
        const string Phrase = "synthetic underarm crutches";
        // A real HCPCS Level II code the test catalog does not have; the page and the description are synthetic.
        const string Found = "E0114";
        // The synthetic walker the test catalog has, which the words first typed do not match.
        const string Walker = "E0135";
        web.Web.Page(CmsPage, $"Synthetic code list for 2026. {Found} Synthetic crutches, underarm, pair. {Walker} Synthetic web words for a walker.");
        await web.AiAsync(true, webLookup: true);
        try
        {
            var sentBefore = web.Foundry.Requests.Count;
            var page = await WorksheetAsync(TestWorld.Cane, 320);
            var search = page.GetByLabel("Search for a code or a service");
            // Words that match a loaded description, so local matches are listed too.
            await search.FillAsync("cane any material");
            var options = page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" }).GetByRole(AriaRole.Option);
            await Expect(options.Last).ToHaveTextAsync("Not listed? Find the code with AI");
            await options.Last.ClickAsync();

            // The phrase, editable, with what is sent beside it; nothing is until Find codes.
            var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Find a code with AI" });
            var words = dialog.GetByLabel("Describe the service or item");
            await Expect(words).ToHaveValueAsync("cane any material");
            await words.FillAsync(Phrase);
            await Expect(words).ToHaveAccessibleDescriptionAsync(new System.Text.RegularExpressions.Regex("Your words, the year 20\\d\\d and possible matching codes are sent to Microsoft Foundry"));
            await Expect(dialog.GetByRole(AriaRole.Link, new() { Name = "terms", Exact = false })).ToBeVisibleAsync();
            Assert.Equal(sentBefore, web.Foundry.Requests.Count);
            // The codes search found are behind the box, and not repeated in it.
            await Expect(dialog).Not.ToContainTextAsync(TestWorld.Cane);
            await Expect(dialog.GetByRole(AriaRole.Button)).ToHaveTextAsync(["Cancel", "Find codes"]);
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());

            // A loaded code is for the words: it is listed and the web is not searched.
            await words.FillAsync("zimmer frame that folds");
            web.Foundry.Names("walker, folding").Picks(Walker);
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Find codes" }).ClickAsync();
            var local = dialog.GetByRole(AriaRole.List, new() { Name = "Codes found" });
            await Expect(local).ToContainTextAsync("Synthetic walker, folding");
            await Expect(local.GetByRole(AriaRole.Button, new() { Name = $"Add {Walker} to the worksheet" })).ToBeVisibleAsync();
            Assert.Equal(sentBefore, web.Foundry.Requests.Count);
            if (Environment.GetEnvironmentVariable("LOOK") is { } seen)
            {
                await page.WaitForTimeoutAsync(500);
                await page.ScreenshotAsync(new() { Path = Path.Combine(seen, "phrase-loaded.png") });
            }

            // Other words need another search.
            await words.FillAsync(Phrase);
            await Expect(local).ToHaveCountAsync(0);

            web.Foundry.Searched([CmsPage]).Answer(new
            {
                findings = new[]
                {
                    new
                    {
                        passage = "P1", code = Found, description = "Synthetic crutches, underarm, pair", amount = (string?)null, amountType = (string?)null,
                        unit = (string?)null, effectiveFrom = (string?)null, effectiveTo = (string?)null, state = (string?)null, locality = (string?)null,
                        setting = (string?)null, modifiers = Array.Empty<string>(), quote = $"{Found} Synthetic crutches, underarm, pair",
                    },
                    new
                    {
                        passage = "P1", code = Walker, description = "Synthetic web words for a walker", amount = (string?)null, amountType = (string?)null,
                        unit = (string?)null, effectiveFrom = (string?)null, effectiveTo = (string?)null, state = (string?)null, locality = (string?)null,
                        setting = (string?)null, modifiers = Array.Empty<string>(), quote = $"{Walker} Synthetic web words for a walker",
                    },
                },
            });
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Find codes" }).ClickAsync();

            var candidates = dialog.GetByRole(AriaRole.List, new() { Name = "Codes found" });
            await Expect(candidates).ToContainTextAsync("Synthetic crutches, underarm, pair");

            // A candidate Breaking B has, though not among the local matches, keeps its Medicare description.
            await Expect(candidates).ToContainTextAsync("Synthetic walker, folding");
            await Expect(candidates).Not.ToContainTextAsync("Synthetic web words for a walker");

            // Done, the same words cannot be paid for twice; other words can be searched for.
            await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Find codes" })).ToHaveCountAsync(0);
            await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Close", Exact = true })).ToBeVisibleAsync();
            await Expect(dialog.GetByText("Line search")).ToHaveCountAsync(0);
            if (Environment.GetEnvironmentVariable("LOOK") is { } look)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(look, "phrase-found.png") });
            }

            await Expect(candidates).ToContainTextAsync("Verified lead from web lookup");
            Assert.False(await page.OverflowsAsync(), "Scrolls sideways at 320 px.");
            violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());

            await candidates.GetByRole(AriaRole.Button, new() { Name = $"Add {Found} to the worksheet" }).ClickAsync();
            await Expect(dialog).ToBeHiddenAsync();
            await Expect(page.GetByLabel("Line 2 code")).ToHaveValueAsync(Found);
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // The list of codes shuts when the dialog opens and does not come back over the lines when it closes; a code added
    // from it empties the search and says its line, as one chosen from the list does.
    [Fact]
    [Trait("Req", "AI-04")]
    [Trait("Req", "SRCH-01")]
    public async Task The_search_list_stays_shut_after_finding_a_code_with_AI()
    {
        await web.AiAsync(true, webLookup: true);
        try
        {
            var page = await WorksheetAsync(TestWorld.Cane, 1280);
            var search = page.GetByLabel("Search for a code or a service");
            var list = page.Locator("#code-results");
            var offer = page.GetByRole(AriaRole.Option, new() { Name = "Not listed? Find the code with AI" });
            var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Find a code with AI" });
            await search.FillAsync("cane any material");
            await offer.ClickAsync();
            await Expect(dialog).ToBeVisibleAsync();
            await Expect(list).ToBeHiddenAsync();
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
            await Expect(dialog).ToHaveCountAsync(0);
            await Expect(search).ToBeFocusedAsync();
            await Expect(list).ToBeHiddenAsync();
            await Expect(search).ToHaveValueAsync("cane any material");

            // A click in the search shows the list again.
            await search.ClickAsync();
            await offer.ClickAsync();
            web.Foundry.Names("walker, folding").Picks("E0135");
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Find codes" }).ClickAsync();
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Add E0135 to the worksheet" }).ClickAsync();
            await Expect(dialog).ToHaveCountAsync(0);
            await Expect(page.GetByLabel("Line 2 code")).ToHaveValueAsync("E0135");
            await Expect(list).ToBeHiddenAsync();
            await Expect(search).ToHaveValueAsync("");
            await Expect(search).ToHaveAttributeAsync("placeholder", "Line 2 added: E0135");
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    // The same card as the Ask box says what is happening while codes are looked for.
    [Theory]
    [InlineData(1280, false)]
    [InlineData(768, false)]
    [InlineData(320, true)]
    [Trait("Req", "AI-04")]
    [Trait("Req", "DSN-07")]
    public async Task Finding_a_code_shows_that_it_is_working(int width, bool still)
    {
        await web.AiAsync(true, webLookup: true);
        try
        {
            var page = await WorksheetAsync(TestWorld.Cane, width);
            await page.EmulateMediaAsync(new() { ReducedMotion = still ? ReducedMotion.Reduce : ReducedMotion.NoPreference });
            await page.GetByLabel("Search for a code or a service").FillAsync("cane any material");
            var offer = page.GetByRole(AriaRole.Option, new() { Name = "Not listed? Find the code with AI" });
            await Expect(offer).ToBeVisibleAsync();
            // The offer moves only when it is pointed at, so nothing distracts from the codes while someone types.
            const string Moving = "e => e.getAnimations({ subtree: true }).length > 0";
            Assert.False(await offer.EvaluateAsync<bool>(Moving));
            await offer.HoverAsync();
            Assert.Equal(!still, await offer.EvaluateAsync<bool>(Moving));
            await offer.ClickAsync();
            var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Find a code with AI" });
            await Expect(dialog.GetByRole(AriaRole.Link, new() { Name = "terms", Exact = false })).ToBeVisibleAsync();
            var release = new TaskCompletionSource();
            await page.RouteAsync("**/api/v1/lookups", async route =>
            {
                await release.Task;
                await route.ContinueAsync();
            });
            web.Foundry.Names("walker, folding").Picks("E0135");
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Find codes" }).ClickAsync();

            var working = dialog.Locator(".working");
            await Expect(working).ToContainTextAsync("Looking for matching codes…");
            Assert.Equal(!still, await page.EvaluateAsync<bool>("document.getAnimations().some(a => a.playState === 'running')"));
            Assert.False(await page.OverflowsAsync(), "Scrolls sideways.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());

            release.SetResult();
            await Expect(dialog.GetByRole(AriaRole.List, new() { Name = "Codes found" })).ToContainTextAsync("E0135");
            await Expect(working).ToHaveCountAsync(0);
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    [Fact]
    [Trait("Req", "AI-04")]
    [Trait("Req", "ENG-13")]
    [Trait("Req", "EXP-09")]
    public async Task A_missing_rate_is_looked_up_from_the_result_and_used_only_when_chosen()
    {
        // Synthetic: a contractor page with a fee for the cane after the test data ends.
        const string ContractorPage = "https://www.cgsmedicare.com/jc/synthetic-fees.html";
        const string Quote = "E0100 NU XX 2026-07-01 to 2026-12-31 $123.45 per unit";
        web.Web.Page(ContractorPage, $"Synthetic fee schedule for state XX. {Quote}. Other rows follow.");
        await web.AiAsync(true, webLookup: true);
        try
        {
            var page = await WorksheetAsync(TestWorld.Cane);
            await page.GetByLabel("ZIP code").FillAsync(TestWorld.Zip);
            await page.GetByLabel("Line 1 modifiers, separated by spaces").FillAsync("NU");
            await page.GetByLabel("Line 1 date of service").FillAsync("2026-08-01");
            await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Estimate unavailable" })).ToBeVisibleAsync();

            // Web lookup comes last, and nothing is sent before the preview is approved.
            var sentBefore = web.Foundry.Requests.Count;
            await page.GetByRole(AriaRole.Button, new() { Name = "Look up the rate on the web · Paid lookup" }).ClickAsync();
            var preview = page.GetByRole(AriaRole.Region, new() { Name = "Will be sent to Foundry" });
            await Expect(preview).ToContainTextAsync("Line 1");
            await Expect(preview).ToContainTextAsync("Rate: sends");
            await Expect(preview).Not.ToContainTextAsync(TestWorld.Zip);
            Assert.Equal(sentBefore, web.Foundry.Requests.Count);

            web.Foundry.Searched([ContractorPage]).Answer(new
            {
                findings = new[]
                {
                    new
                    {
                        passage = "P1", code = TestWorld.Cane, description = (string?)null, amount = "123.45", amountType = "feeSchedule", unit = "per unit",
                        effectiveFrom = "2026-07-01", effectiveTo = "2026-12-31", state = TestWorld.State, locality = (string?)null, setting = "notApplicable",
                        modifiers = NewEquipment, quote = Quote,
                    },
                },
            });
            await preview.GetByRole(AriaRole.Button, new() { Name = "Approve and look up" }).ClickAsync();

            // Apart from the estimate, with its source; unchecked until chosen.
            var results = page.GetByRole(AriaRole.Region, new() { Name = "Web lookup results" });
            await Expect(results).ToContainTextAsync("Published rate from web lookup");
            await Expect(results).ToContainTextAsync("$123.45");
            await Expect(results.GetByRole(AriaRole.Link, new() { Name = "CGS" })).ToHaveAttributeAsync("href", ContractorPage);
            await Expect(results).ToContainTextAsync("E0100 · $123.45 per unit");
            var use = results.GetByLabel("Use this rate");
            await Expect(use).Not.ToBeCheckedAsync();
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());

            await use.CheckAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Estimate using your supplied rate" })).ToBeVisibleAsync();
            await Expect(page.GetByText("Rate from web lookup", new() { Exact = true })).ToBeVisibleAsync();
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    [Fact]
    [Trait("Req", "AI-06")]
    public async Task Documents_page_analyzes_a_changed_document_for_review()
    {
        await using (var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            // Synthetic: one manual whose passage changed between two versions.
            await connection.ExecuteAsync(
                """
                INSERT INTO release.terms (id, source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
                VALUES ('00000000-0000-7000-8000-0000000000a0', 'https://www.cms.gov/m', '2026-12-01', 'test', true, true, true, false, false);
                INSERT INTO release.document (id, title) VALUES ('synthetic-manual', 'Synthetic manual');
                INSERT INTO release.document_version (id, document_id, url, sha256, byte_length, retrieved_at, terms_id, list_version, level_one, replaced_at) VALUES
                  ('00000000-0000-7000-8000-0000000000a1', 'synthetic-manual', 'https://www.cms.gov/synthetic.pdf', repeat('a', 64), 10, '2026-11-01', '00000000-0000-7000-8000-0000000000a0', 1, 'unknown', '2026-12-01'),
                  ('00000000-0000-7000-8000-0000000000a2', 'synthetic-manual', 'https://www.cms.gov/synthetic.pdf', repeat('b', 64), 10, '2026-12-01', '00000000-0000-7000-8000-0000000000a0', 1, 'unknown', NULL);
                INSERT INTO search.document_chunk (version_id, ordinal, section, first_page, last_page, level_one, text) VALUES
                  ('00000000-0000-7000-8000-0000000000a1', 1, 'Synthetic 20', 2, 2, 'absent', 'Synthetic: rentals end after 13 months.'),
                  ('00000000-0000-7000-8000-0000000000a2', 1, 'Synthetic 20', 2, 2, 'absent', 'Synthetic: rentals end after 15 months.');
                """);
        }

        await web.AiAsync(true);
        try
        {
            var page = await AdminAsync("/admin/documents", 375);
            var row = page.GetByRole(AriaRole.Row).Filter(new() { HasText = "Synthetic manual" });
            await Expect(row).ToContainTextAsync("1");
            web.Foundry.Answer(new
            {
                summary = "A synthetic rental period changed.",
                findings = new[]
                {
                    new
                    {
                        passage = "P1", rule = BreakingB.Engine.RuleCatalog.All.Keys.Order(StringComparer.Ordinal).First(), effect = "mayAffect",
                        change = "The synthetic rental period is now 15 months.", test = "Price month 14 of a synthetic rental.",
                    },
                },
            });
            await row.GetByRole(AriaRole.Button, new() { Name = "Analyze changes to Synthetic manual" }).ClickAsync();

            // For review: labeled, with the passage it rests on; nothing is applied.
            var analysis = page.GetByRole(AriaRole.Region, new() { Name = "Synthetic manual" });
            await Expect(analysis).ToContainTextAsync("AI analysis");
            await Expect(analysis).ToContainTextAsync("May affect");
            await Expect(analysis).ToContainTextAsync("Test to write: Price month 14 of a synthetic rental.");
            await Expect(analysis.GetByRole(AriaRole.Link, new() { Name = "Synthetic 20, page 2" })).ToHaveAttributeAsync("href", "https://www.cms.gov/synthetic.pdf#page=2");
            Assert.False(await page.OverflowsAsync(), "Scrolls sideways at 375 px.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());

            await analysis.GetByRole(AriaRole.Button, new() { Name = "Set aside" }).ClickAsync();
            await Expect(page.GetByText("No analyses wait for review.")).ToBeVisibleAsync();
        }
        finally
        {
            await web.AiAsync(false);
        }
    }

    private async Task<IPage> WorksheetAsync(string code, int width = 1280)
    {
        var page = await web.OpenAsync(width, identity: $"user-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line", Exact = true }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(code);
        return page;
    }

    private async Task<IPage> AdminAsync(string path, int width = 1280)
    {
        var page = await web.OpenAsync(width, identity: $"admin-{Guid.NewGuid():N}", roles: "Admin");
        await page.GotoAsync(path);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToBeVisibleAsync();
        return page;
    }

    /// <summary>The app with a synthetic Foundry resource connected, and <see cref="TestCatalog"/>'s synthetic descriptions.</summary>
    // The paid search is offered only with web lookup on, and only where the page may have moved (AI-15).
    [Fact]
    [Trait("Req", "AI-15")]
    [Trait("Req", "ADM-05")]
    public async Task A_paid_search_for_a_page_is_offered_only_where_it_can_help()
    {
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        async Task SayAsync(string message) => await connection.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title) VALUES ('part-b-deductible', 'Medicare Part B deductible') ON CONFLICT DO NOTHING;
            DELETE FROM release.notice WHERE dataset_id = 'part-b-deductible';
            INSERT INTO release.notice (kind, dataset_id, message) VALUES ('landing_page', 'part-b-deductible', @message);
            """,
            new { message });
        const string Unchecked = "Synthetic 2027 could not be checked for a correction. The version loaded stays in use, and the next check tries again.";
        await web.AiAsync(enabled: true, webLookup: true);
        try
        {
            await SayAsync(Unchecked);
            var page = await AdminAsync("/admin/sources", 375);
            var one = page.GetByRole(AriaRole.Region, new() { Name = "Medicare Part B deductible" });
            var search = one.GetByRole(AriaRole.Button, new() { Name = "Search the web for the new page" });
            await Expect(one.GetByText("Problem at the last check", new() { Exact = true })).ToBeVisibleAsync();
            await Expect(page.GetByText("1 had a problem at the last check, listed first.", new() { Exact = false })).ToBeVisibleAsync();
            await Expect(one.GetByText(Unchecked)).ToBeVisibleAsync();
            await Expect(search).ToHaveCountAsync(0);
            if (Environment.GetEnvironmentVariable("LOOK") is { } look)
            {
                await page.ScreenshotAsync(new() { Path = Path.Combine(look, "sources-375.png") });
                await page.SetViewportSizeAsync(1280, 800);
                await page.ScreenshotAsync(new() { Path = Path.Combine(look, "sources-1280.png") });
            }

            await SayAsync("Synthetic: the page did not answer.");
            await page.ReloadAsync();
            await Expect(search).ToBeVisibleAsync();

            await web.AiAsync(enabled: true);
            await page.ReloadAsync();
            await Expect(one.GetByText("Synthetic: the page did not answer.")).ToBeVisibleAsync();
            await Expect(search).ToHaveCountAsync(0);
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM release.notice WHERE dataset_id = 'part-b-deductible'");
            await web.AiAsync(false);
        }
    }

    public sealed class App : WebApp
    {
        public RecordedFoundry Foundry { get; } = new();

        public FakeWeb Web { get; } = new();

        protected override bool Jobs => true;

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
        }

        /// <summary>Turns AI on or off as an Admin's saved settings would.</summary>
        public async Task AiAsync(bool enabled, bool webLookup = false)
        {
            await using var connection = await Database.Source.OpenConnectionAsync();
            var settings = new AiSettings { Enabled = enabled, WebLookup = webLookup, WebLookupTerms = webLookup ? LookupTerms.Id : null };
            await BreakingB.Admin.Settings.SaveAsync(connection, AiSettings.Key, settings, "test-admin");
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Foundry:Endpoint", RecordedFoundry.Endpoint.ToString());
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(Foundry.Connect());
                services.AddSingleton(sp => new BreakingB.Ai.PageFetcher(new HttpClient(Web), sp.GetRequiredService<TimeProvider>()));
            });
        }
    }
}
