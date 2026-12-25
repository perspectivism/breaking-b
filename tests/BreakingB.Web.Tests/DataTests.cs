using BreakingB.Admin;
using BreakingB.Api.Tests;
using BreakingB.Catalog;
using BreakingB.Pricing;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// The Medicare data page, Load data and reprice, and Load data for a date in search (ING-23, SRCH-02). Releases are
/// synthetic rows the catalog lists; no file is downloaded, so a test finishes a load by recording its outcome, as
/// the ingestion worker would. Each test loads its own release, so they never share a load.
/// </summary>
public sealed class DataTests(DataTests.App web) : IClassFixture<DataTests.App>
{
    [Theory]
    [InlineData(1280)]
    [InlineData(375)]
    [Trait("Req", "ING-23")]
    [Trait("Req", "RESP-02")]
    public async Task The_data_page_lists_releases_by_status_and_follows_a_load(int width)
    {
        var page = await OpenAsync(width);
        // A worksheet line, so a load ended on this page makes it ask again what it needs (WS-02).
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Drug);
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-12-10");
        var asked = 0;
        page.Request += (_, request) =>
        {
            if (request.Url.EndsWith("/api/v1/required-inputs", StringComparison.Ordinal))
            {
                asked++;
            }
        };
        await page.GetByRole(AriaRole.Link, new() { Name = "Medicare data" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Medicare data", Level = 1 })).ToBeVisibleAsync();

        var codes = page.GetByRole(AriaRole.Region, new() { Name = "Synthetic hcpcs data", Exact = true });
        await Expect(codes.GetByText("Loaded for dates of service: 2026-01-01 to 2026-12-31")).ToBeVisibleAsync();
        await Expect(page.GetByLabel("Year", new() { Exact = true })).ToHaveValueAsync("2026");
        // Years before 2025 have no prices here, so none is offered (ADR 0066).
        Assert.All(await page.GetByLabel("Year", new() { Exact = true }).Locator("option").AllInnerTextsAsync(), y => Assert.True(int.Parse(y, System.Globalization.CultureInfo.InvariantCulture) >= 2025, y));
        // The files behind each dataset are folded, with how many are loaded (ING-23).
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Synthetic hcpcs data, 2026" })).ToHaveCountAsync(0);
        await codes.GetByText(new System.Text.RegularExpressions.Regex(@"^2026 files: \d of \d loaded$")).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Synthetic hcpcs data, 2026" })).ToContainTextAsync("Ready to price");
        await page.GetByLabel("Year", new() { Exact = true }).SelectOptionAsync("2025");
        var held = page.GetByRole(AriaRole.Region, new() { Name = "Synthetic hcpcs data, 2025" }).GetByRole(AriaRole.Row).Filter(new() { HasText = "Synthetic codes April 2025" });
        await Expect(held).ToContainTextAsync("Needs Admin review");
        await Expect(held).ToContainTextAsync(App.HeldDetail);
        await Expect(page.GetByText("Medicare lists nothing here for 2025.")).ToHaveCountAsync(2);

        // A held release is the Admin's to review, so it offers no Load of its own; the year has one button (ADR 0045).
        await Expect(held.GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
        var loadAll = page.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Load all ") });
        await page.GetByLabel("Year", new() { Exact = true }).SelectOptionAsync("2026");
        await Expect(loadAll).ToHaveAccessibleNameAsync("Load all 2026 rates");
        await Expect(loadAll).ToHaveAccessibleDescriptionAsync(new System.Text.RegularExpressions.Regex("^Everything Medicare has published for 2026 that is not loaded yet"));

        var name = width == 1280 ? App.AmbulanceWide : App.AmbulanceNarrow;
        await OpenFilesAsync(page, "ambulance");
        var row = page.GetByRole(AriaRole.Row).Filter(new() { HasText = name });
        await Expect(row).ToContainTextAsync("Available to load");
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        await page.GetByRole(AriaRole.Button, new() { Name = $"Load {name}", Exact = true }).ClickAsync();
        await Expect(page.GetByText($"{name}: Loading Medicare data.")).ToBeVisibleAsync();
        await Expect(row).ToContainTextAsync("Loading");

        var before = asked;
        await web.FinishLoadsAsync(name);
        await Expect(page.GetByText($"{name}: Medicare data loaded.")).ToBeVisibleAsync(new() { Timeout = 15_000 });

        // It stays as another load is asked for, so the button under the pointer does not move (DSN-09).
        await page.RouteAsync("**/api/v1/catalog/loads", route => route.FulfillAsync(new() { Status = 429, Headers = new Dictionary<string, string> { ["Retry-After"] = "1500" } }));
        await loadAll.ClickAsync();
        await Expect(page.GetByText("Too many loads", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(page.GetByText($"{name}: Medicare data loaded.")).ToBeVisibleAsync();

        await page.WaitForTimeoutAsync(500);
        Assert.True(asked > before, "The worksheet line was not asked about again after the load.");
    }

    [Theory]
    [MemberData(nameof(Screens))]
    [Trait("Req", "A11Y-01")]
    [Trait("Req", "RESP-01")]
    [Trait("Req", "RESP-04")]
    public async Task The_data_page_passes_automated_accessibility_checks_at_every_width(int width, ColorScheme scheme)
    {
        var page = await web.OpenAsync(width, scheme, identity: $"data-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/data");
        await OpenFilesAsync(page, "hcpcs");
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Synthetic hcpcs data, 2026" })).ToBeVisibleAsync();

        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    /// <summary>Opens a dataset's files, folded until asked for.</summary>
    internal static Task OpenFilesAsync(IPage page, string dataset) =>
        page.Locator("section.dataset").Filter(new() { HasText = $"Synthetic {dataset}" }).First.GetByText(new System.Text.RegularExpressions.Regex(@" files: ")).ClickAsync();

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
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "ING-23")]
    public async Task Search_offers_to_load_the_codes_for_a_date_not_loaded()
    {
        var page = await OpenAsync(375);
        var add = page.GetByRole(AriaRole.Button, new() { Name = "Add a line" });
        await add.ClickAsync();
        await page.GetByLabel("Line 1 date of service").FillAsync("2025-02-03");
        var search = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
        await search.FillAsync(Cane);

        var offer = page.GetByRole(AriaRole.Option, new() { Name = "Load data for 2025-02-03" });
        await Expect(offer).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "No codes are loaded for 2025-02-03" })).ToBeAttachedAsync();
        await search.PressAsync("ArrowDown");
        await search.PressAsync("Enter");

        // The answer is under the search box, where it was asked: at this width the estimate that says it too is out of view.
        await Expect(page.Locator("app-code-search .message")).ToContainTextAsync("Loading Medicare data. You can keep working");
        await Expect(page.Locator("app-code-search .message")).ToBeInViewportAsync(new() { Ratio = 1 });
        await search.FillAsync("E");
        await Expect(page.GetByText("Loading Medicare data. You can keep working")).ToHaveCountAsync(1);
        Assert.Equal(1, await web.LoadsAskedAsync(App.CodesJanuary2025));
    }

    [Fact]
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "AI-04")]
    public async Task With_web_lookup_on_search_offers_loading_data_before_the_paid_lookup()
    {
        await web.WebLookupAsync(true);
        try
        {
            var page = await OpenAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
            await page.GetByLabel("Line 1 date of service").FillAsync("2025-02-03");
            await page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" }).FillAsync(Cane);

            var options = page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" }).GetByRole(AriaRole.Option);
            await Expect(options.Last).ToHaveTextAsync("Search with Foundry · Paid lookup");
            var texts = await options.AllInnerTextsAsync();
            Assert.Equal("Load data for 2025-02-03", texts[^2].Trim());
        }
        finally
        {
            await web.WebLookupAsync(false);
        }
    }

    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "RES-04")]
    public async Task Load_data_and_reprice_loads_the_missing_release_then_prices_again()
    {
        var page = await OpenAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Drug);
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-12-10");
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Estimate unavailable" })).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Load data and reprice" }).ClickAsync();
        await Expect(page.GetByText("Loading Medicare data. You can keep working")).ToBeVisibleAsync();
        // A switch to another window and back leaves the button focused: it is not taken for focus the person moved.
        await page.EvaluateAsync("() => document.activeElement.dispatchEvent(new FocusEvent('focusout', { bubbles: true, relatedTarget: null }))");

        // The worker publishes the release: the data now covers the date.
        var asked = 0;
        page.Request += (_, request) =>
        {
            if (request.Url.EndsWith("/api/v1/required-inputs", StringComparison.Ordinal))
            {
                asked++;
            }
        };
        web.Services.GetRequiredService<Snapshots>().Use(Complete, web.Catalog);
        await web.FinishLoadsAsync("Synthetic drugs October 2026");
        await Expect(page.GetByText("Medicare data loaded. Repriced with it.")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Estimate unavailable" })).ToBeHiddenAsync();

        // What the line needs is asked again for the data loaded, so its hints and fields follow it.
        Assert.True(asked > 0, "The line was not asked about again after the load.");

        // The reprice is reported beside the load, without scrolling; focus, left on the button the new estimate removed,
        // goes to the estimate rather than the page (WS-07).
        await Expect(page.Locator("#estimate-heading")).ToBeFocusedAsync();
    }

    private async Task<IPage> OpenAsync(int width = 1280)
    {
        var page = await web.OpenAsync(width, identity: $"data-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim" })).ToBeVisibleAsync();
        await page.GetByLabel("ZIP code").FillAsync(TestWorld.Zip);
        return page;
    }

    /// <summary>The web app with a catalog of synthetic releases: loaded, listed and held.</summary>
    public sealed class App : WebApp
    {
        public const string AmbulanceWide = "Synthetic ambulance January 2026";
        public const string AmbulanceNarrow = "Synthetic ambulance April 2026";
        public const string HeldDetail = "The row count fell by more than half.";

        public static readonly Guid CodesJanuary2025 = new("00000000-0000-7000-8000-000000000051");

        public DataCatalog Catalog { get; private set; } = null!;

        /// <summary>Turns AI and web lookup on or off as an Admin's saved settings would; Foundry is a recording here.</summary>
        public async Task WebLookupAsync(bool enabled)
        {
            await using var connection = await Database.Source.OpenConnectionAsync();
            var settings = new AiSettings { Enabled = enabled, WebLookup = enabled, WebLookupTerms = enabled ? LookupTerms.Id : null };
            await BreakingB.Admin.Settings.SaveAsync(connection, AiSettings.Key, settings, "test-admin");
        }

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
            await using var connection = await Database.Source.OpenConnectionAsync();
            await connection.ExecuteAsync(
                """
                UPDATE release.dataset SET loadable = true, may_retrieve = true WHERE id = 'hcpcs';
                INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES
                  ('ambulance', 'Synthetic ambulance fee schedule', true, true),
                  ('part-b-drugs', 'Synthetic part-b-drugs data', true, true);
                INSERT INTO release.release (id, dataset_id, name, year, month, landing_url, link) VALUES
                  (@CodesJanuary2025, 'hcpcs', 'Synthetic codes January 2025', 2025, 1, 'https://www.cms.gov/c', 'https://www.cms.gov/c1.zip'),
                  (gen_random_uuid(), 'ambulance', @AmbulanceWide, 2026, 1, 'https://www.cms.gov/a', 'https://www.cms.gov/a1.zip'),
                  (gen_random_uuid(), 'ambulance', @AmbulanceNarrow, 2026, 4, 'https://www.cms.gov/a', 'https://www.cms.gov/a4.zip'),
                  (@OctoberDrugs, 'part-b-drugs', 'Synthetic drugs October 2026', 2026, 10, 'https://www.cms.gov/d', 'https://www.cms.gov/d10.zip');
                INSERT INTO release.release (dataset_id, name, year, month, landing_url, link, status, held_stage, held_reason, held_detail)
                VALUES ('hcpcs', 'Synthetic codes April 2025', 2025, 4, 'https://www.cms.gov/c', 'https://www.cms.gov/c4.zip',
                  'held', 'validated', 'validation', @HeldDetail);
                """,
                new { CodesJanuary2025, AmbulanceWide, AmbulanceNarrow, OctoberDrugs, HeldDetail });
            Catalog = await DataCatalog.ReadAsync(connection);
            Services.GetRequiredService<Snapshots>().Use(Snapshot, Catalog);
        }

        /// <summary>Records every open load of the release as done, as the ingestion worker would.</summary>
        public async Task FinishLoadsAsync(string release)
        {
            await using var connection = await Database.Source.OpenConnectionAsync();
            await connection.ExecuteAsync(
                """
                INSERT INTO release.command_outcome (command_id, succeeded, detail)
                SELECT c.id, true, 'Loaded.' FROM ops.release_command c JOIN release.release r ON r.id = c.release_id
                WHERE r.name = @release AND NOT EXISTS (SELECT FROM release.command_outcome o WHERE o.command_id = c.id)
                """,
                new { release });
        }

        public async Task<int> LoadsAskedAsync(Guid release)
        {
            await using var connection = await Database.Source.OpenConnectionAsync();
            return await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.release_command WHERE release_id = @release AND action = 'load'", new { release });
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Foundry:Endpoint", RecordedFoundry.Endpoint.ToString());
            builder.ConfigureTestServices(services => services.AddSingleton(new RecordedFoundry().Connect()));
        }
    }
}

/// <summary>A load that ends while the worksheet cannot be priced, with a catalog of its own, since a load changes it.</summary>
public sealed class LoadWhileEditingTests(DataTests.App web) : IClassFixture<DataTests.App>
{
    // A reprice that cannot start when the load ends, here for malformed units, is not reported as done (ING-23).
    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "WS-07")]
    public async Task A_load_that_ends_while_a_field_is_malformed_asks_for_Reprice()
    {
        var page = await web.OpenAsync(1280, identity: $"data-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByLabel("ZIP code").FillAsync(TestWorld.Zip);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Drug);
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-12-10");
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Load data and reprice" }).ClickAsync();
        await Expect(page.GetByText("Loading Medicare data. You can keep working")).ToBeVisibleAsync();
        await page.GetByLabel("Line 1 units").FillAsync("abc");

        web.Services.GetRequiredService<Snapshots>().Use(Complete, web.Catalog);
        await web.FinishLoadsAsync("Synthetic drugs October 2026");
        await Expect(page.GetByText("Medicare data loaded. Choose Reprice to use it.")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(page.GetByText("Repriced with it.")).ToHaveCountAsync(0);
    }
}

/// <summary>A load whose reprice fails, with a catalog of its own, since a load changes it.</summary>
public sealed class LoadThenFailedRepriceTests(DataTests.App web) : IClassFixture<DataTests.App>
{
    // A reprice after a load that fails is not reported as done (ING-23).
    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "WS-07")]
    public async Task A_failed_reprice_after_a_load_asks_for_Reprice()
    {
        var page = await web.OpenAsync(1280, identity: $"data-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByLabel("ZIP code").FillAsync(TestWorld.Zip);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Drug);
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-12-10");
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Load data and reprice" }).ClickAsync();
        await Expect(page.GetByText("Loading Medicare data. You can keep working")).ToBeVisibleAsync();
        await page.RouteAsync("**/api/v1/price", route => route.AbortAsync());

        web.Services.GetRequiredService<Snapshots>().Use(Complete, web.Catalog);
        await web.FinishLoadsAsync("Synthetic drugs October 2026");
        await Expect(page.GetByText("Medicare data loaded. Choose Reprice to use it.")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(page.GetByText("Repriced with it.")).ToHaveCountAsync(0);
    }
}

/// <summary>A load during which the person clicked the page, with a catalog of its own, since a load changes it.</summary>
public sealed class LoadAfterClickingThePageTests(DataTests.App web) : IClassFixture<DataTests.App>
{
    // Focus the person put on the page itself stays there when the reprice removes Load data and reprice (WS-07).
    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "WS-07")]
    public async Task Focus_the_person_moved_to_the_page_stays_after_the_reprice()
    {
        var page = await web.OpenAsync(1280, identity: $"data-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByLabel("ZIP code").FillAsync(TestWorld.Zip);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Drug);
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-12-10");
        await page.GetByRole(AriaRole.Button, new() { Name = "Price claim", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Load data and reprice" }).ClickAsync();
        await Expect(page.GetByText("Loading Medicare data. You can keep working")).ToBeVisibleAsync();
        // As a click outside the main area does, focus leaves the button for the page.
        await page.EvaluateAsync("() => document.activeElement.blur()");
        Assert.True(await page.EvaluateAsync<bool>("() => document.activeElement === document.body"));

        web.Services.GetRequiredService<Snapshots>().Use(Complete, web.Catalog);
        await web.FinishLoadsAsync("Synthetic drugs October 2026");
        await Expect(page.GetByText("Medicare data loaded. Repriced with it.")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await page.WaitForTimeoutAsync(300);
        Assert.True(await page.EvaluateAsync<bool>("() => document.activeElement === document.body"), "Focus moved off the page.");
    }
}

public sealed class LoadAfterLeavingTheDataPageTests(DataTests.App web) : IClassFixture<DataTests.App>
{
    // A load started on the Medicare data page and left running is still followed: when it ends, the worksheet's lines
    // ask again what they need (ING-23, WS-02).
    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "WS-02")]
    public async Task A_load_left_running_still_refreshes_the_worksheet()
    {
        var page = await web.OpenAsync(1280, identity: $"data-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByLabel("ZIP code").FillAsync(TestWorld.Zip);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Drug);
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-12-10");
        await page.GetByRole(AriaRole.Link, new() { Name = "Medicare data" }).ClickAsync();
        await DataTests.OpenFilesAsync(page, "ambulance");
        await page.GetByRole(AriaRole.Button, new() { Name = $"Load {DataTests.App.AmbulanceWide}", Exact = true }).ClickAsync();
        await Expect(page.GetByText($"{DataTests.App.AmbulanceWide}: Loading Medicare data.")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Worksheet" }).ClickAsync();
        await Expect(page.GetByLabel("Line 1 code")).ToHaveValueAsync(Drug);

        var asked = 0;
        page.Request += (_, request) =>
        {
            if (request.Url.EndsWith("/api/v1/required-inputs", StringComparison.Ordinal))
            {
                asked++;
            }
        };
        await web.FinishLoadsAsync(DataTests.App.AmbulanceWide);
        for (var waited = 0; asked == 0 && waited < 15_000; waited += 250)
        {
            await page.WaitForTimeoutAsync(250);
        }

        Assert.True(asked > 0, "The worksheet line was not asked about again after the load ended.");
    }
}

/// <summary>The Medicare data page opened again while a load runs, on its own catalog.</summary>
public sealed class LoadWhileTheDataPageIsReopenedTests(DataTests.App web) : IClassFixture<DataTests.App>
{
    // The page opened again while a load it no longer follows runs says when it ends, and reads the list again (ING-23).
    [Fact]
    [Trait("Req", "ING-23")]
    public async Task The_data_page_opened_again_says_when_a_running_load_ends()
    {
        var page = await web.OpenAsync(1280, identity: $"data-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Link, new() { Name = "Medicare data" }).ClickAsync();
        await DataTests.OpenFilesAsync(page, "ambulance");
        await page.GetByRole(AriaRole.Button, new() { Name = $"Load {DataTests.App.AmbulanceWide}", Exact = true }).ClickAsync();
        await Expect(page.GetByText($"{DataTests.App.AmbulanceWide}: Loading Medicare data.")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Worksheet" }).ClickAsync();
        await Expect(page.GetByLabel("ZIP code")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Medicare data" }).ClickAsync();
        await DataTests.OpenFilesAsync(page, "ambulance");
        var row = page.GetByRole(AriaRole.Row).Filter(new() { HasText = DataTests.App.AmbulanceWide });
        await Expect(row).ToContainTextAsync("Loading");

        await web.FinishLoadsAsync(DataTests.App.AmbulanceWide);
        await Expect(page.GetByText("Medicare data loaded.")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(row).Not.ToContainTextAsync("Loading");
    }
}
