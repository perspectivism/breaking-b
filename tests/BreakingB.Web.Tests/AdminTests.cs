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
        await Expect(page.GetByText("Reading", new() { Exact = false })).ToHaveCountAsync(0);
        Assert.False(await page.OverflowsAsync(), $"/admin/{screen} scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        Assert.Empty(await page.ViolationsAsync());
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
    public async Task Status_shows_the_addresses_and_the_dates_each_payment_system_can_price()
    {
        var page = await OpenAsync("/admin/status");
        await Expect(page.GetByText("/mcp", new() { Exact = false }).First).ToBeVisibleAsync();
        var dates = page.GetByRole(AriaRole.Region, new() { Name = "Available pricing dates" });
        await Expect(dates.GetByRole(AriaRole.Row)).Not.ToHaveCountAsync(1);
        await Expect(page.GetByText("held for review", new() { Exact = false })).ToBeVisibleAsync();
    }

    [Fact]
    [Trait("Req", "ADM-04")]
    [Trait("Req", "ADM-05")]
    public async Task A_held_release_shows_its_layout_change_and_an_approval_waits_for_ingestion()
    {
        var page = await OpenAsync("/admin/releases");
        var release = page.GetByRole(AriaRole.Region, new() { Name = "Ambulance fee schedule: 2027 Synthetic" });
        await Expect(release).ToContainTextAsync("The file’s layout changed");
        await Expect(release).ToContainTextAsync("Columns gone: RVU_GROUND (number). New columns: GROUND_RVU (number).");
        await Expect(release).ToContainTextAsync("GROUND_RVU: 1.00, 1.75, 2.25");
        await release.GetByRole(AriaRole.Button, new() { Name = "Reject" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Ingestion carries this out" })).ToBeVisibleAsync();
        await Expect(release).ToContainTextAsync("reject waits for ingestion");
    }

    [Fact]
    [Trait("Req", "ADM-02")]
    [Trait("Req", "CPT-04")]
    [Trait("Req", "CPT-10")]
    public async Task An_admin_accepts_the_license_only_with_every_statement_and_then_chooses_channels_and_payment_modifiers()
    {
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

        await accept.ClickAsync();
        await Expect(page.GetByText("Accepted by", new() { Exact = false })).ToBeVisibleAsync();
        await page.GetByLabel("Web app", new() { Exact = true }).CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save channels" }).ClickAsync();
        await Expect(page.GetByText("Serving now: Web app", new() { Exact = false })).ToBeVisibleAsync();

        // The payment modifiers, CPT content, show once it is in force: what the manual says, to confirm all at once.
        var unusual = page.GetByRole(AriaRole.Row).Filter(new() { HasText = "Unusual services" });
        await Expect(unusual).ToContainTextAsync("QC");
        await Expect(unusual).ToContainTextAsync("To confirm");
        await Expect(page.GetByRole(AriaRole.Row).Filter(new() { HasText = "Bilateral procedure" })).ToContainTextAsync("Not found");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        await page.GetByLabel("Use for Unusual services").FillAsync("QC, QD");
        await page.GetByRole(AriaRole.Button, new() { Name = "Confirm all" }).ClickAsync();
        await Expect(page.GetByText("Unusual services takes one modifier", new() { Exact = false })).ToBeVisibleAsync();
        await page.GetByLabel("Use for Unusual services").FillAsync("qc");
        await page.GetByRole(AriaRole.Button, new() { Name = "Confirm all" }).ClickAsync();
        await Expect(page.GetByText("Pricing uses them now", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(unusual).ToContainTextAsync("Confirmed by");

        await page.GetByRole(AriaRole.Button, new() { Name = "Withdraw the license" }).ClickAsync();
        await Expect(page.GetByText("Serving now: nowhere", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(page.GetByText("Shown once CPT content is in force", new() { Exact = false })).ToBeVisibleAsync();
    }

    [Fact]
    [Trait("Req", "CPT-04")]
    [Trait("Req", "CPT-11")]
    [Trait("Req", "ADM-10")]
    public async Task An_admin_accepts_every_fully_ticked_license_at_once_and_can_withdraw_each()
    {
        var page = await OpenAsync("/admin/licenses");
        var accept = page.GetByRole(AriaRole.Button, new() { Name = "Accept selected and load data" });
        var cpt = page.GetByRole(AriaRole.Region, new() { Name = "CPT codes and descriptions" });
        var dental = page.GetByRole(AriaRole.Region, new() { Name = "Dental codes and descriptions" });
        await Expect(cpt.Locator("pre")).ToContainTextAsync("Synthetic license text");
        await Expect(dental.Locator("pre")).ToContainTextAsync("American Dental Association");
        await Expect(accept).ToBeDisabledAsync();

        // None is ticked to begin with; a license with one statement unticked is not accepted.
        var dentalStatements = dental.GetByRole(AriaRole.Checkbox);
        Assert.Equal(2, await dentalStatements.CountAsync());
        await dentalStatements.Nth(0).CheckAsync();
        await Expect(accept).ToBeDisabledAsync();
        await dentalStatements.Nth(1).CheckAsync();
        var cptStatements = cpt.GetByRole(AriaRole.Group, new() { Name = "Confirm each statement to accept" }).GetByRole(AriaRole.Checkbox);
        for (var i = 0; i < await cptStatements.CountAsync(); i++)
        {
            await cptStatements.Nth(i).CheckAsync();
        }

        await cpt.GetByLabel("Web app", new() { Exact = true }).CheckAsync();
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
        await accept.ClickAsync();
        await Expect(cpt.GetByText("Accepted by", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(dental.GetByText("Accepted by", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Accepted." })).ToBeVisibleAsync();

        await dental.GetByRole(AriaRole.Button, new() { Name = "Withdraw Dental codes and descriptions" }).ClickAsync();
        await Expect(dental.GetByText("Not accepted")).ToBeVisibleAsync();
        await cpt.GetByRole(AriaRole.Button, new() { Name = "Withdraw CPT codes and descriptions" }).ClickAsync();
        await Expect(cpt.GetByRole(AriaRole.Button, new() { Name = "Withdraw CPT codes and descriptions" })).ToHaveCountAsync(0);
    }

    [Fact]
    [Trait("Req", "ADM-01")]
    [Trait("Req", "ADM-08")]
    [Trait("Req", "ADM-09")]
    public async Task A_saved_setting_is_in_the_audit_log_and_a_refused_one_says_why()
    {
        var page = await OpenAsync("/admin/settings");
        var hours = page.GetByLabel("Keep bulk jobs and their results, in hours (1 to 720)");
        await hours.FillAsync("0");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save bulk jobs" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "between 1 and 720" })).ToBeVisibleAsync();
        await hours.FillAsync("48");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save bulk jobs" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Saved." })).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Link, new() { Name = "Audit log" }).ClickAsync();
        var row = page.GetByRole(AriaRole.Row).Filter(new() { HasText = "change setting" }).Filter(new() { HasText = "retention" }).First;
        await Expect(row).ToBeVisibleAsync();
        await row.GetByText("Values").ClickAsync();
        await Expect(row).ToContainTextAsync("\"bulkJobHours\": 48");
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

    private async Task<IPage> OpenAsync(string path, int width = 1280)
    {
        var page = await web.OpenAsync(width, identity: $"admin-{Guid.NewGuid():N}", roles: "Admin");
        await page.GotoAsync(path);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToBeVisibleAsync();
        return page;
    }

    public sealed class App : WebApp
    {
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
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Set up Breaking B" })).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(admin.GetByLabel("No CPT codes", new() { Exact = true })).ToBeCheckedAsync();
        var violations = await admin.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        // The steps say which one is open, and Help lists only what works on this screen (DSN-03).
        await Expect(admin.GetByText("Step 1 of 5")).ToBeVisibleAsync();
        await Expect(admin.GetByRole(AriaRole.List, new() { Name = "Setup steps" }).Locator("[aria-current=step]")).ToContainTextAsync("CPT codes");
        await admin.GetByRole(AriaRole.Button, new() { Name = "Help" }).ClickAsync();
        var help = admin.GetByRole(AriaRole.Dialog, new() { Name = "Help" });
        await Expect(help).ToContainTextAsync("Nothing is saved until you choose Finish setup.");
        await Expect(help).Not.ToContainTextAsync("Price or Reprice");
        await Expect(help).Not.ToContainTextAsync("Statuses");
        await admin.Keyboard.PressAsync("Escape");

        // Only About opens before setup is finished (ADM-10, LIC-07), so the footer links nothing else.
        var footer = admin.GetByRole(AriaRole.Contentinfo);
        await Expect(footer.GetByRole(AriaRole.Link, new() { Name = "Medicare data" })).ToHaveCountAsync(0);
        await Expect(footer.GetByRole(AriaRole.Link, new() { Name = "Glossary" })).ToHaveCountAsync(0);

        // Choosing CPT content needs the license accepted before going on.
        await admin.GetByLabel("CPT codes from CMS files", new() { Exact = true }).CheckAsync();
        await Expect(admin.GetByRole(AriaRole.Button, new() { Name = "Next" })).ToBeDisabledAsync();
        // About opens over the wizard, which keeps the choice made.
        await footer.GetByRole(AriaRole.Link, new() { Name = "About" }).ClickAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "About Breaking B" })).ToBeVisibleAsync();
        await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = "Set up Breaking B" })).ToBeHiddenAsync();
        await admin.GetByRole(AriaRole.Link, new() { Name = "Back to setup" }).ClickAsync();
        await Expect(admin.GetByLabel("CPT codes from CMS files", new() { Exact = true })).ToBeCheckedAsync();
        // With the license text shown, the step is at its widest.
        await FitsEveryWidthAsync(admin, "Set up Breaking B");
        await admin.GetByLabel("No CPT codes", new() { Exact = true }).CheckAsync();
        foreach (var heading in new[] { "Data updates", "Notifications", "AI features", "Finish" })
        {
            await admin.GetByRole(AriaRole.Button, new() { Name = "Next" }).ClickAsync();
            await Expect(admin.GetByRole(AriaRole.Heading, new() { Name = heading, Level = 2 })).ToBeVisibleAsync();
            if (heading == "Notifications")
            {
                await admin.GetByLabel("Webhook address (optional)").FillAsync("https://hooks.example.org/breaking-b");
            }

            if (heading == "AI features")
            {
                // No Foundry resource is connected here, and web lookup needs AI on.
                await Expect(admin.GetByLabel("AI features on", new() { Exact = false })).ToBeDisabledAsync();
                await Expect(admin.GetByLabel("Web lookup of missing codes", new() { Exact = false })).ToBeDisabledAsync();
            }
        }

        await Expect(admin.GetByText("hooks.example.org", new() { Exact = false })).ToBeVisibleAsync();
        await admin.GetByRole(AriaRole.Button, new() { Name = "Finish setup" }).ClickAsync();
        await Expect(admin.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" })).ToBeVisibleAsync();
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
}
