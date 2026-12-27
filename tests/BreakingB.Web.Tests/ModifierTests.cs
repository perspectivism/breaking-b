using BreakingB.Api.Tests;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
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

    // A modifier typed whole and then chosen, by mouse, touch or keyboard, is added, never taken out again; once it is in the
    // field, choosing it does take it out.
    [Theory]
    [InlineData(1280, "mouse")]
    [InlineData(320, "mouse")]
    [InlineData(1280, "keys")]
    [Trait("Req", "MOD-02")]
    public async Task A_modifier_typed_whole_and_then_chosen_is_added(int width, string by)
    {
        var page = await web.OpenAsync(width, identity: $"modifiers-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Cane);
        var field = page.GetByRole(AriaRole.Combobox, new() { Name = "Line 1 modifiers, separated by spaces" });
        var list = page.GetByRole(AriaRole.Listbox, new() { Name = "Modifiers for line 1" });
        async Task ChooseAsync(string modifier)
        {
            var option = list.GetByRole(AriaRole.Option).Filter(new() { HasText = modifier });
            await Expect(option).ToHaveCountAsync(1);
            if (by == "mouse")
            {
                await option.ClickAsync();
                return;
            }

            var at = await option.EvaluateAsync<int>("e => [...e.parentElement.children].indexOf(e)");
            for (var i = 0; i <= at; i++)
            {
                await field.PressAsync("ArrowDown");
            }

            await field.PressAsync("Enter");
        }

        // The one the line recommends, then one found by the search; the list stays open, with both marked.
        await field.ClickAsync();
        await field.PressSequentiallyAsync("nu");
        await Expect(list.GetByRole(AriaRole.Option, new() { Selected = true })).ToHaveCountAsync(0);
        await ChooseAsync("NU");
        await Expect(field).ToHaveValueAsync("NU ");
        await field.PressSequentiallyAsync("rt");
        await ChooseAsync("RT");
        await Expect(field).ToHaveValueAsync("NU RT ");
        await Expect(list).ToBeVisibleAsync();
        await Expect(list.GetByRole(AriaRole.Option, new() { Selected = true })).ToHaveCountAsync(2);

        // Typed again, it is in the field once.
        await field.PressSequentiallyAsync("rt");
        await ChooseAsync("RT");
        await Expect(field).ToHaveValueAsync("NU RT ");

        // Typed and left without choosing, it is kept, and the list then marks it and takes it out.
        await field.FillAsync("");
        await field.PressSequentiallyAsync("nu");
        await page.GetByLabel("Line 1 units").ClickAsync();
        await Expect(field).ToHaveValueAsync("NU");
        await field.ClickAsync();
        await Expect(list.GetByRole(AriaRole.Option, new() { Selected = true })).ToHaveCountAsync(1);
        await ChooseAsync("NU");
        await Expect(field).ToHaveValueAsync("");
    }

    // An option marked before the search answers stays marked when its matches join the list, so Enter chooses it (MOD-02).
    [Fact]
    [Trait("Req", "MOD-02")]
    public async Task A_late_search_answer_leaves_the_marked_modifier_marked()
    {
        var page = await web.OpenAsync(1280, identity: $"modifiers-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(Cane);
        var field = page.GetByRole(AriaRole.Combobox, new() { Name = "Line 1 modifiers, separated by spaces" });
        var options = page.GetByRole(AriaRole.Listbox, new() { Name = "Modifiers for line 1" }).GetByRole(AriaRole.Option);
        var marked = page.Locator("app-modifier-picker li.active");
        await field.ClickAsync();
        await Expect(options.Filter(new() { HasText = "NU" })).ToHaveCountAsync(1);
        var answer = new TaskCompletionSource();
        await page.RouteAsync("**/api/v1/modifiers/search**", async route =>
        {
            await answer.Task;
            await route.ContinueAsync();
        });
        var asked = page.WaitForRequestAsync("**/api/v1/modifiers/search**");
        await field.PressSequentiallyAsync("n");
        await asked;
        await field.PressAsync("ArrowDown");
        await Expect(marked).ToHaveCountAsync(1);
        var code = await marked.Locator(".code").InnerTextAsync();
        var said = page.Locator("app-modifier-picker [role=status]");
        await Expect(said).Not.ToContainTextAsync("in the list.");
        answer.SetResult();
        await Expect(said).ToContainTextAsync("in the list.");
        await Expect(marked.Locator(".code")).ToHaveTextAsync(code);
        await field.PressAsync("Enter");
        await Expect(field).ToHaveValueAsync($"{code} ");

        // Up from nothing marked goes to the last.
        await field.PressAsync("ArrowUp");
        await Expect(options.Last).ToHaveClassAsync("active");
    }

    // CMS's code file has no CPT modifiers, so those Breaking B prices with come from its lists; and a modifier in no list is never
    // called misspelled. Synthetic modifiers, in a shape no real one has, built here (MOD-02, CPT-10).
    [Fact]
    [Trait("Req", "MOD-02")]
    [Trait("Req", "CPT-10")]
    public async Task A_CPT_modifier_is_found_and_one_in_no_list_can_be_kept()
    {
        var modifier = "0" + "Z";
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.license_text (sha256, source_url, body) VALUES (repeat('1', 64), 'https://www.cms.gov/l', 'Synthetic license text.');
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by, purpose) VALUES (repeat('1', 64), 'https://www.cms.gov/l', 'admin', 'download');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', '{"mode": "download", "channels": {"web": true}}', 'admin');
            INSERT INTO ops.payment_modifier (role, modifiers, cms_modifiers, confirmed_by) VALUES ('bilateral', ARRAY[@modifier], ARRAY[@modifier], 'test');
            """,
            new { modifier });
        var gates = web.Services.GetRequiredService<BreakingB.Api.Hosting.InstanceGates>();
        try
        {
            await gates.RefreshAsync(TestContext.Current.CancellationToken);
            var page = await web.OpenAsync(1280, identity: $"modifiers-{Guid.NewGuid():N}");
            await page.GotoAsync("/");
            await page.GetByRole(AriaRole.Button, new() { Name = "Add a line" }).ClickAsync();
            var field = page.GetByRole(AriaRole.Combobox, new() { Name = "Line 1 modifiers, separated by spaces" });
            var options = page.GetByRole(AriaRole.Listbox, new() { Name = "Modifiers for line 1" }).GetByRole(AriaRole.Option);
            foreach (var typed in new[] { "0", modifier, "bilat" })
            {
                await field.FillAsync("");
                await field.PressSequentiallyAsync(typed);
                await Expect(options).ToHaveCountAsync(1);
                await Expect(options.First).ToContainTextAsync("Bilateral procedure");
            }

            await field.FillAsync("0" + "Q");
            await Expect(page.GetByText("is in no list Breaking B has for this date. You can keep it")).ToBeVisibleAsync();
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM ops.payment_modifier; DELETE FROM ops.setting WHERE key = 'cpt'; DELETE FROM ops.license_acceptance; DELETE FROM release.license_text");
            await gates.RefreshAsync(TestContext.Current.CancellationToken);
        }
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
