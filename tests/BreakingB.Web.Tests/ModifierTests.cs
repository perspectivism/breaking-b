using BreakingB.Api.Tests;
using Dapper;
using Microsoft.Playwright;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// The modifier control (MOD-02): searchable, multi-select, with each modifier's code and description, the line's
/// recommended modifiers first and every other one in effect found by typing. Synthetic modifiers and descriptions.
/// </summary>
public sealed class ModifierTests(ModifierTests.App web) : IClassFixture<ModifierTests.App>
{
    [Theory]
    [InlineData(1280)]
    [InlineData(320)]
    [Trait("Req", "MOD-02")]
    [Trait("Req", "A11Y-01")]
    public async Task Modifiers_are_chosen_from_a_searchable_list_with_the_recommended_ones_first(int width)
    {
        var page = await web.OpenAsync(width, identity: $"modifiers-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Cane);
        await Expect(page.GetByText("Add modifier NU to see the rate")).ToBeVisibleAsync();

        // On focus: the recommended modifier, with its description.
        var field = page.GetByRole(AriaRole.Combobox, new() { Name = "Line 1 modifiers, separated by spaces" });
        await field.FocusAsync();
        var list = page.GetByRole(AriaRole.Listbox, new() { Name = "Modifiers for line 1" });
        await Expect(list.GetByRole(AriaRole.Option)).ToHaveCountAsync(1);
        await Expect(list.GetByRole(AriaRole.Option).First).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"NU\s*Synthetic: new equipment\s*Recommended for this code"));

        // Typing searches every modifier in effect, by code here; arrows and Enter add one and keep the list open.
        await field.PressSequentiallyAsync("r");
        await Expect(list.GetByRole(AriaRole.Option)).ToHaveCountAsync(2);
        await Expect(list.GetByRole(AriaRole.Option).Nth(0)).ToContainTextAsync("RR");
        await Expect(list.GetByRole(AriaRole.Option).Nth(1)).ToContainTextAsync("RT");
        await field.PressAsync("ArrowDown");
        await field.PressAsync("Enter");
        await Expect(field).ToHaveValueAsync("RR ");
        await Expect(list).ToBeVisibleAsync();

        // With nothing typed, the list shows the recommended and the chosen; a chosen one is marked selected.
        await Expect(list.GetByRole(AriaRole.Option, new() { Name = "RR", Selected = true })).ToBeVisibleAsync();
        await field.PressAsync("ArrowDown");
        await field.PressAsync("Enter");
        await Expect(field).ToHaveValueAsync("RR NU ");

        // By words, and choosing a chosen one again removes it.
        await field.PressSequentiallyAsync("right");
        await Expect(list.GetByRole(AriaRole.Option)).ToHaveCountAsync(1);
        await list.GetByRole(AriaRole.Option).First.ClickAsync();
        await Expect(field).ToHaveValueAsync("RR NU RT ");
        await list.GetByRole(AriaRole.Option).Filter(new() { HasText = "RR" }).ClickAsync();
        await Expect(field).ToHaveValueAsync("NU RT ");

        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());

        // Escape closes the list; leaving the field keeps what it holds.
        await field.PressAsync("Escape");
        await Expect(list).ToBeHiddenAsync();
        await page.GetByLabel("Line 1 date of service").FocusAsync();
        await Expect(field).ToHaveValueAsync("NU RT ");
    }

    /// <summary>The code catalog, with two more synthetic modifiers in the code release.</summary>
    public sealed class App : WebApp
    {
        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
            await using var connection = await Database.Source.OpenConnectionAsync();
            await connection.ExecuteAsync(
                """
                INSERT INTO ref.hcpcs_modifier (release_id, service_dates, modifier, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
                VALUES
                  ('00000000-0000-7000-8000-000000000011', '[2026-01-01,2027-01-01)', 'RR', 'Synthetic rental', 'Synthetic: rental', '2000-01-01', '{}',
                    '00000000-0000-7000-8000-000000000012', 'h.txt', 5),
                  ('00000000-0000-7000-8000-000000000011', '[2026-01-01,2027-01-01)', 'RT', 'Synthetic right side', 'Synthetic: right side', '2000-01-01', '{}',
                    '00000000-0000-7000-8000-000000000012', 'h.txt', 6);
                """);
        }
    }
}
