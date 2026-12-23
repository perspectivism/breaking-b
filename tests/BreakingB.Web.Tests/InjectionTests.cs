using BreakingB.Api.Tests;
using BreakingB.Catalog;
using BreakingB.Pricing;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// Threat W-1: markup in text from each untrusted source (a CMS code description, a release's name and its held detail
/// from ingestion, a pasted cell) shows as text; nothing in it runs or loads. Synthetic data.
/// </summary>
public sealed class InjectionTests(InjectionTests.App web) : IClassFixture<InjectionTests.App>
{
    /// <summary>Markup that would run script and load an image if the page ever inserted it as HTML.</summary>
    public const string Hostile = "<img src=\"/x.png\" onerror=\"window.__ran=true\"><script>window.__ran=true</script>";

    [Fact]
    [Trait("Req", "SEC-01")]
    [Trait("Req", "SEC-07")]
    public async Task Markup_from_every_untrusted_source_shows_as_text()
    {
        var page = await web.OpenAsync(identity: $"injection-{Guid.NewGuid():N}");
        var images = new List<string>();
        page.Request += (_, request) =>
        {
            if (request.Url.EndsWith("/x.png", StringComparison.Ordinal))
            {
                images.Add(request.Url);
            }
        };
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Price a claim" })).ToBeVisibleAsync();

        // A code description from CMS's file, in search and on the line it adds.
        var search = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
        await search.FillAsync("E0135");
        await Expect(page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" }).GetByRole(AriaRole.Option).First).ToContainTextAsync(Hostile);
        await search.PressAsync("ArrowDown");
        await search.PressAsync("Enter");
        await Expect(page.GetByText(Hostile, new() { Exact = true }).First).ToBeVisibleAsync();

        // A pasted cell, in the preview.
        await page.GetByRole(AriaRole.Button, new() { Name = "Paste rows", Exact = true }).ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Paste rows" });
        await dialog.GetByLabel("Rows copied from a spreadsheet, with the column names in the first row").FillAsync($"code\tmodifiers\n{Cane}\t{Hostile}\n");
        await Expect(dialog.GetByRole(AriaRole.Region, new() { Name = "Preview" })).ToContainTextAsync(Hostile);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();

        // A release's name and held detail, on the Medicare data page.
        await page.GetByRole(AriaRole.Link, new() { Name = "Medicare data" }).ClickAsync();
        await page.GetByLabel("Year", new() { Exact = true }).SelectOptionAsync("2025");
        await page.Locator("section.dataset").Filter(new() { HasText = "Synthetic hcpcs data" }).First.GetByText("2025 files: ", new() { Exact = false }).ClickAsync();
        var row = page.GetByRole(AriaRole.Region, new() { Name = "Synthetic hcpcs data, 2025" }).GetByRole(AriaRole.Row).Filter(new() { HasText = "Needs Admin review" });
        await Expect(row).ToContainTextAsync($"Synthetic {Hostile}");
        await Expect(row).ToContainTextAsync($"Detail {Hostile}");

        Assert.False(await page.EvaluateAsync<bool>("window.__ran === true"), "Script in the text ran.");
        Assert.Equal(0, await page.Locator("img[src='/x.png'], main script").CountAsync());
        Assert.Empty(images);
        Assert.Empty(await page.ViolationsAsync());
    }

    /// <summary>The code catalog with a hostile description for the walker, and a held code release with a hostile name and detail.</summary>
    public sealed class App : WebApp
    {
        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
            await using var connection = await Database.Source.OpenConnectionAsync();
            await connection.ExecuteAsync(
                """
                UPDATE ref.hcpcs_code SET short_description = @Hostile, long_description = @Hostile WHERE code = 'E0135';
                UPDATE release.dataset SET loadable = true, may_retrieve = true WHERE id = 'hcpcs';
                INSERT INTO release.release (dataset_id, name, year, month, landing_url, link, status, held_stage, held_reason, held_detail)
                VALUES ('hcpcs', @Name, 2025, 4, 'https://www.cms.gov/c', 'https://www.cms.gov/c4.zip', 'held', 'validated', 'validation', @Detail);
                """,
                new { Hostile, Name = $"Synthetic {Hostile}", Detail = $"Detail {Hostile}" });
            Services.GetRequiredService<Snapshots>().Use(Snapshot, await DataCatalog.ReadAsync(connection));
        }
    }
}
