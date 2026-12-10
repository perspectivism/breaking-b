using BreakingB.Admin;
using BreakingB.Api.Tests;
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
public sealed class AiTests(AiTests.App web) : IClassFixture<AiTests.App>
{
    [Fact]
    [Trait("Req", "AI-04")]
    [Trait("Req", "ADM-11")]
    public async Task Web_lookup_goes_on_only_with_its_terms_shown_and_the_limits_are_saved_with_it()
    {
        var page = await AdminAsync("/admin/settings");
        var web = page.GetByLabel("Web lookup of missing codes", new() { Exact = false });
        await Expect(web).ToBeDisabledAsync();
        await page.GetByLabel("AI features on", new() { Exact = false }).CheckAsync();
        await Expect(page.GetByText("Web IQ", new() { Exact = false }).First).ToBeVisibleAsync();
        await web.CheckAsync();
        await page.GetByLabel("Web lookup requests a day", new() { Exact = false }).FillAsync("40");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save AI features" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Saved." })).ToBeVisibleAsync();

        await page.ReloadAsync();
        await Expect(page.GetByLabel("Web lookup of missing codes", new() { Exact = false })).ToBeCheckedAsync();
        await Expect(page.GetByLabel("Web lookup requests a day", new() { Exact = false })).ToHaveValueAsync("40");

        // Back off, so the other tests in this class see AI as they expect.
        await page.GetByLabel("AI features on", new() { Exact = false }).UncheckAsync();
        await Expect(page.GetByLabel("Web lookup of missing codes", new() { Exact = false })).Not.ToBeCheckedAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save AI features" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Saved." })).ToBeVisibleAsync();
    }

    [Fact]
    [Trait("Req", "AI-12")]
    [Trait("Req", "ADM-06")]
    public async Task Status_shows_each_model_role_with_its_status_and_the_sign_in()
    {
        var page = await AdminAsync("/admin/status");
        var roles = page.GetByRole(AriaRole.Table, new() { Name = "Model roles" });
        await Expect(roles.GetByRole(AriaRole.Row)).ToHaveCountAsync(4);
        await Expect(roles).ToContainTextAsync("Provisional");
        await Expect(roles).ToContainTextAsync("Never");
        // The synthetic token is not a JSON Web Token, so its object ID cannot be read.
        await Expect(page.GetByText("object ID could not be read", new() { Exact = false })).ToBeVisibleAsync();
    }

    [Fact]
    [Trait("Req", "AI-14")]
    [Trait("Req", "EXP-09")]
    [Trait("Req", "OBJ-06")]
    public async Task Explain_in_plain_language_shows_a_labeled_explanation_beside_the_description()
    {
        // AI off: no button.
        var page = await WorksheetAsync("E0100");
        await Expect(page.Locator(".details .description")).ToHaveTextAsync("Synthetic cane, any material");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Explain in plain language" })).ToHaveCountAsync(0);

        await web.AiAsync(true);
        try
        {
            web.Foundry.Answer(new { text = "A synthetic walking cane made of any material." });
            page = await WorksheetAsync("E0100", 320);
            await page.GetByRole(AriaRole.Button, new() { Name = "Explain in plain language" }).ClickAsync();

            // Labeled, beside the description it explains, which stays as it was with its source named.
            var explanation = page.GetByRole(AriaRole.Region, new() { Name = "AI explanation of E0100" });
            await Expect(explanation).ToContainTextAsync("AI explanation");
            await Expect(explanation).ToContainTextAsync("A synthetic walking cane made of any material.");
            await Expect(explanation).ToContainTextAsync("Explains the CMS long description: “Synthetic cane, any material”");
            await Expect(page.Locator(".details .description")).ToHaveTextAsync("Synthetic cane, any material");

            Assert.False(await page.OverflowsAsync(), "Scrolls sideways at 320 px.");
            var violations = await page.AccessibilityAsync();
            Assert.True(violations.Length == 0, violations.Describe());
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
        await page.GetByRole(AriaRole.Button, new() { Name = "add a line", Exact = true }).ClickAsync();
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
    public sealed class App : WebApp
    {
        public RecordedFoundry Foundry { get; } = new();

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
        }

        /// <summary>Turns AI on or off as an Admin's saved settings would.</summary>
        public async Task AiAsync(bool enabled)
        {
            await using var connection = await Database.Source.OpenConnectionAsync();
            await BreakingB.Admin.Settings.SaveAsync(connection, AiSettings.Key, new AiSettings { Enabled = enabled }, "test-admin");
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Foundry:Endpoint", RecordedFoundry.Endpoint.ToString());
            builder.ConfigureTestServices(services => services.AddSingleton(Foundry.Connect()));
        }
    }
}
