using System.Text.Json;
using BreakingB.Api.Tests;
using Dapper;
using Microsoft.Playwright;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// Other descriptions on request (DESC-04): collapsed by default, each with its source, long text cut with Show more,
/// and the preferred type kept in this browser; why a search result matched (DESC-03). Synthetic descriptions.
/// </summary>
public sealed class DescriptionTests(DescriptionTests.App web) : IClassFixture<DescriptionTests.App>
{
    // An everyday name lists Medicare's groups of it, each under its name, which each option says too; choosing works as ever.
    [Theory]
    [InlineData(1280)]
    [InlineData(320)]
    [Trait("Req", "SRCH-01")]
    [Trait("Req", "SRCH-02")]
    public async Task An_everyday_name_lists_the_codes_of_Medicares_groups_under_their_names(int width)
    {
        var page = await web.OpenAsync(width, identity: $"groups-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        var box = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
        await box.FillAsync("e/m");
        var list = page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" });
        await Expect(list.Locator(".group")).ToHaveTextAsync(
            ["Medicare group: Office E&M - Established", "Medicare group: Emergency Department E&M", "Medicare group: Hospital Outpatient E&M - Facility Fee"]);
        await Expect(list.Locator(".code")).ToHaveTextAsync(["G2082", "G2212", "G0380", "G0463"]);
        await Expect(list.GetByRole(AriaRole.Option).First).ToContainTextAsync("Medicare group: Office E&M - Established");
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        Assert.Empty(await page.ViolationsAsync());

        // The claim's panel, along the bottom of a narrow window, covers none of what was found.
        await box.EvaluateAsync("b => b.scrollIntoView({ block: 'center' })");
        Assert.Empty(await list.GetByRole(AriaRole.Option).EvaluateAllAsync<string[]>(
            """
            options => options.filter(o => {
              const { left, top, width, height } = o.getBoundingClientRect();
              const y = top + height / 2;
              // The list itself scrolls when it is long.
              return y < Math.min(innerHeight, o.parentElement.getBoundingClientRect().bottom) && !o.contains(document.elementFromPoint(left + width / 2, y));
            }).map(o => o.textContent)
            """));
        if (Environment.GetEnvironmentVariable("LOOK") is { } look)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(look, $"groups-{width}.png") });
        }

        await box.PressAsync("ArrowDown");
        await box.PressAsync("ArrowDown");
        await box.PressAsync("Enter");
        await Expect(page.GetByLabel("Line 1 code")).ToHaveValueAsync("G2212");
    }

    // Codes that have the words show at once; close matches go under them when Foundry answers, and nothing moves (SRCH-02).
    [Theory]
    [InlineData(1280, true)]
    [InlineData(320, false)]
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "SRCH-03")]
    [Trait("Req", "DSN-09")]
    public async Task Close_matches_arrive_under_the_codes_that_have_the_words(int width, bool dark)
    {
        var page = await web.OpenAsync(width, identity: $"close-{Guid.NewGuid():N}");
        await page.EmulateMediaAsync(new() { ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light });
        static object Item(string code, string matched, string words) => new { code, description = words, shortDescription = (string?)null, matched, descriptions = Array.Empty<object>(), matchedDescription = (string?)null, notPricedByMedicare = false };
        object[] having = [Item("E0100", "words", "Synthetic cane, any material"), Item("E0105", "words", "Synthetic cane, quad or three-prong")];
        object[] close = [Item("E0135", "meaning", "Synthetic walker, folding, that says what it is for in more words than one line holds on a phone"), Item("E0114", "similar", "Synthetic crutches")];
        var rest = new TaskCompletionSource<bool>();
        await page.RouteAsync("**/api/v1/codes/search", async route =>
        {
            var first = route.Request.PostData!.Contains("\"first\"", StringComparison.Ordinal);
            if (!first && !await rest.Task)
            {
                await route.AbortAsync();
                return;
            }

            await route.FulfillAsync(new()
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new { items = first ? having : [.. having, .. close], next = (string?)null, more = false, load = (string?)null, stillLoading = false, meaningLater = first }),
            });
        });
        await page.GotoAsync("/");
        var box = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
        var list = page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" });
        var options = list.GetByRole(AriaRole.Option);
        var heading = list.Locator(".close");
        await box.FillAsync("cane");
        await Expect(options).ToHaveCountAsync(2);
        await box.PressAsync("ArrowDown");
        await box.PressAsync("ArrowDown");
        await Expect(box).ToHaveAttributeAsync("aria-activedescendant", "code-option-1");
        await page.WaitForTimeoutAsync(100);
        var before = (await options.First.BoundingBoxAsync())!;

        // The ring is beside what is still to come, and not in the box as well.
        await Expect(heading).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("Close matches\\s*Still searching…"));
        await Expect(heading.Locator(".spinner")).ToBeVisibleAsync();
        await Expect(page.Locator("app-code-search svg.turning")).ToHaveCountAsync(0);
        await Expect(page.Locator("app-code-search > [role=status]")).ToHaveTextAsync("2 codes so far. Still searching for close matches.");
        await page.LookAsync($"close-waiting-{width}");
        Assert.Empty(await page.ViolationsAsync());

        rest.SetResult(true);
        await Expect(options).ToHaveCountAsync(4);
        await Expect(heading).ToHaveTextAsync("Close matches");
        await Expect(list.Locator(".code")).ToHaveTextAsync(["E0100", "E0105", "E0135", "E0114"]);
        await Expect(options.Nth(1)).Not.ToContainTextAsync("Close match");
        await Expect(options.Nth(2)).ToContainTextAsync("Close match");
        await Expect(page.Locator("app-code-search > [role=status]")).ToHaveTextAsync("4 codes found.");
        Assert.Equal(before.Y, (await options.First.BoundingBoxAsync())!.Y);
        await page.LookAsync($"close-{width}");

        // What the arrow keys had reached is still what Enter adds.
        await Expect(box).ToHaveAttributeAsync("aria-activedescendant", "code-option-1");
        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        Assert.Empty(await page.ViolationsAsync());

        // A list closed while it waits stays closed; one whose rest never comes keeps what it has.
        rest = new();
        await box.FillAsync("canes");
        await Expect(options).ToHaveCountAsync(2);
        await box.PressAsync("Escape");
        await Expect(list).ToBeHiddenAsync();
        rest.SetResult(true);
        await Expect(page.Locator("app-code-search > [role=status]")).ToHaveTextAsync("4 codes found.");
        await Expect(list).ToBeHiddenAsync();

        rest = new();
        await box.FillAsync("cane");
        await Expect(options).ToHaveCountAsync(2);
        await Expect(heading).ToBeVisibleAsync();
        rest.SetResult(false);
        await Expect(page.Locator("app-code-search > [role=status]")).ToHaveTextAsync("2 codes found.");
        await Expect(heading).ToHaveCountAsync(0);

        // A code chosen while it waits is added, and the late answer opens nothing.
        rest = new();
        await box.FillAsync("canes");
        await options.First.ClickAsync();
        await Expect(page.GetByLabel("Line 1 code")).ToHaveValueAsync("E0100");
        rest.SetResult(true);
        await page.WaitForTimeoutAsync(500);
        await Expect(list).ToBeHiddenAsync();
        await Expect(box).ToHaveValueAsync("");
    }

    // Typing on keeps the list until the next answer; matches by meaning are asked for once typing rests (SRCH-02, DSN-03).
    [Theory]
    [InlineData(1280, false)]
    [InlineData(320, true)]
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "DSN-03")]
    public async Task The_list_stands_while_typing_goes_on(int width, bool dark)
    {
        var page = await web.OpenAsync(width, identity: $"stands-{Guid.NewGuid():N}");
        await page.EmulateMediaAsync(new() { ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light });
        static object Item(string code, string matched, string words) => new { code, description = words, shortDescription = (string?)null, matched, descriptions = Array.Empty<object>(), matchedDescription = (string?)null, notPricedByMedicare = false };
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var held = new TaskCompletionSource();
        held.SetResult();
        await page.RouteAsync("**/api/v1/codes/search", async route =>
        {
            using var body = JsonDocument.Parse(route.Request.PostData!);
            var (q, step) = (body.RootElement.GetProperty("q").GetString()!, body.RootElement.GetProperty("step").GetString()!);
            asked.Enqueue($"{q} {step}");
            await held.Task;
            object[] having = q.Contains('x', StringComparison.Ordinal) ? [] : [Item("E0100", "words", $"Synthetic cane for {q}"), Item("E0105", "words", "Synthetic cane, quad")];
            await route.FulfillAsync(new()
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new { items = step == "first" ? having : [.. having, Item("E0135", "meaning", "Synthetic walker, folding")], next = (string?)null, more = false, load = (string?)null, stillLoading = false, meaningLater = step == "first" }),
            });
        });
        await page.GotoAsync("/");
        var box = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
        var list = page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" });
        var options = list.GetByRole(AriaRole.Option);
        await box.FillAsync("can");
        await Expect(options).ToHaveCountAsync(3);

        // Watched at every change of the page: from here on, the list never empties or closes.
        await page.EvaluateAsync("() => { window.emptied = 0; new MutationObserver(() => { const l = document.querySelector('#code-results'); if (l.hidden || !l.querySelector('[role=option]')) window.emptied++; }).observe(document.querySelector('app-code-search'), { subtree: true, childList: true, attributes: true }); }");
        asked.Clear();
        await box.PressSequentiallyAsync("es for", new() { Delay = 200 });
        await Expect(options.First).ToContainTextAsync("for canes for");
        await Expect(options).ToHaveCountAsync(3);
        Assert.Equal(0, await page.EvaluateAsync<int>("() => window.emptied"));
        Assert.Equal(["canes for all"], asked.Where(a => a.EndsWith(" all", StringComparison.Ordinal)));
        Assert.True(asked.Count > 2, string.Join(", ", asked));

        // An answer that takes long: the list from before dims, then goes, and words say that the search goes on.
        held = new();
        await box.PressAsync("ArrowDown");
        await box.PressSequentiallyAsync(" x");
        await Expect(box).Not.ToHaveAttributeAsync("aria-activedescendant", new System.Text.RegularExpressions.Regex("."));
        await Expect(list).ToHaveClassAsync("stale");
        await Expect(page.Locator("app-code-search svg.turning")).ToHaveCountAsync(1);
        await page.LookAsync($"stands-{width}");
        Assert.Empty(await page.ViolationsAsync());
        await Expect(page.Locator("app-code-search .message")).ToHaveTextAsync("Still searching…");
        await Expect(list).ToBeHiddenAsync();

        // Nothing has these words, so what is close in meaning is the first answer there is to show.
        held.SetResult();
        await Expect(list.Locator(".code")).ToHaveTextAsync(["E0135"]);
        await Expect(list.Locator(".close")).ToHaveTextAsync("Close matches");
        await Expect(list).Not.ToHaveClassAsync("stale");

        await box.FillAsync("");
        await Expect(list).ToBeHiddenAsync();
    }

    // What stands without a heading has the word typed, in the server's own order.
    [Fact]
    [Trait("Req", "SRCH-02")]
    public async Task Codes_that_have_the_word_come_without_a_heading_before_near_spellings()
    {
        await using var connection = await web.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync(
            """
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
            SELECT c.release_id, c.service_dates, v.code, NULL, v.words, c.added, '{}', c.artifact_id, 'h.txt', 9000 + v.n
            FROM ref.hcpcs_code c, (VALUES ('V8001', 'Walker, rigid, synthetic height', 1), ('V8002', 'Walking boot, synthetic', 2), ('V8000', 'Synthetic crutch used to walk', 3)) v(code, words, n)
            WHERE c.code = 'E0100'
            """);
        try
        {
            var page = await web.OpenAsync(1280, identity: $"words-{Guid.NewGuid():N}");
            await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
            await page.GotoAsync("/");
            var box = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
            await box.FillAsync("walk");
            var list = page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" });
            await Expect(list.Locator("li").Nth(0)).ToContainTextAsync("V8002");
            await Expect(list.Locator("li").Nth(1)).ToContainTextAsync("V8000");
            await Expect(list.Locator("li").Nth(2)).ToHaveTextAsync("Close matches");
            await Expect(list.Locator("li").Nth(3)).ToContainTextAsync("V8001");
            await Expect(list.GetByRole(AriaRole.Option).Nth(1)).Not.ToContainTextAsync("Close match");
            await page.LookAsync("close-walk");

            // Up from the box goes to the last one, and Down from there back to the first.
            var last = await list.GetByRole(AriaRole.Option).CountAsync() - 1;
            await box.PressAsync("ArrowUp");
            await Expect(box).ToHaveAttributeAsync("aria-activedescendant", $"code-option-{last}");
            await box.PressAsync("ArrowDown");
            await Expect(box).ToHaveAttributeAsync("aria-activedescendant", "code-option-0");
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM ref.hcpcs_code WHERE code LIKE 'V800%'");
        }
    }

    // A word that nothing has, as when it is misspelled: near spellings show at once, under the same heading.
    [Fact]
    [Trait("Req", "SRCH-02")]
    public async Task A_misspelled_word_shows_near_spellings_as_close_matches()
    {
        var page = await web.OpenAsync(375, identity: $"slip-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" }).FillAsync("walkr");
        var list = page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" });
        await Expect(list.Locator(".group")).ToHaveTextAsync(["Close matches"]);
        await Expect(list.GetByRole(AriaRole.Option).First).ToContainTextAsync("walker", new() { IgnoreCase = true });
        await page.LookAsync("close-slip");
    }

    // The arrow keys keep the code Enter would add in view, in the list and in the window, both ways round.
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(768, 800)]
    [InlineData(375, 700)]
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "DSN-09")]
    public async Task The_arrow_keys_keep_the_chosen_code_in_view(int width, int height)
    {
        var page = await web.OpenAsync(width, identity: $"arrows-{Guid.NewGuid():N}");
        await page.SetViewportSizeAsync(width, height);
        await page.RouteAsync("**/api/v1/codes/search", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(new
            {
                items = Enumerable.Range(1, 20).Select(i => new
                {
                    code = $"V9{i:000}",
                    description = "Synthetic item with a description that takes more than one line on a phone",
                    shortDescription = (string?)null,
                    matched = "group",
                    descriptions = Array.Empty<object>(),
                    matchedDescription = (string?)null,
                    medicareGroup = "Synthetic Group",
                    notPricedByMedicare = false,
                }),
                next = (string?)null,
                more = true,
                load = (string?)null,
                stillLoading = false,
            }),
        }));
        await page.GotoAsync("/");
        var box = page.GetByRole(AriaRole.Combobox, new() { Name = "Search for a code or a service" });
        await box.FillAsync("synthetic");
        await Expect(page.GetByRole(AriaRole.Listbox, new() { Name = "Codes found" }).GetByRole(AriaRole.Option)).ToHaveCountAsync(20);
        var at = -1;
        foreach (var (key, times) in new[] { ("ArrowDown", 20), ("ArrowUp", 20) })
        {
            for (var i = 0; i < times; i++)
            {
                await box.PressAsync(key);
                at = (at + (key == "ArrowDown" ? 1 : 19)) % 20;
                await Expect(box).ToHaveAttributeAsync("aria-activedescendant", $"code-option-{at}");
                var seen = await page.EvaluateAsync<string>(
                    """
                    () => {
                      const o = document.querySelector('[role=option][aria-selected=true]'), b = o.getBoundingClientRect();
                      const at = y => o.contains(document.elementFromPoint(b.x + b.width / 2, y));
                      return at(b.top + 3) && at(b.bottom - 3) ? '' : o.textContent;
                    }
                    """);
                Assert.True(seen.Length == 0, $"Out of view at {width} px after {key} {i + 1}: {seen}");
            }
        }

        // A description taller than the list, as on a phone, still shows its code, whichever way it is reached.
        await page.EvaluateAsync("() => { document.querySelector('#code-option-1').style.minHeight = document.querySelector('#code-results').clientHeight + 80 + 'px'; }");
        foreach (var key in new[] { "ArrowDown", "ArrowDown", "ArrowDown", "ArrowUp" })
        {
            await box.PressAsync(key);
        }

        await Expect(box).ToHaveAttributeAsync("aria-activedescendant", "code-option-1");
        Assert.True(await page.EvaluateAsync<bool>(
            "() => { const o = document.querySelector('#code-option-1').getBoundingClientRect(), l = document.querySelector('#code-results').getBoundingClientRect(); return o.top >= l.top - 1 && o.top < l.top + 4 && o.top >= 0 && o.top + 20 <= innerHeight; }"),
            $"Its code is out of view at {width} px.");
        await box.PressAsync("ArrowUp");
        await box.PressAsync("ArrowUp");

        // Back at the first code, its group's name is in view above it.
        await box.PressAsync("ArrowDown");
        await Expect(page.GetByText("Medicare group: Synthetic Group").First).ToBeInViewportAsync();
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(320)]
    [Trait("Req", "DESC-04")]
    [Trait("Req", "DESC-01")]
    public async Task Other_descriptions_open_on_request_and_the_preferred_type_is_kept(int width)
    {
        var page = await web.OpenAsync(width, identity: $"descriptions-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line", Exact = true }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(App.Walker);

        // The long description first; the short one behind a collapsed control, with its source.
        await Expect(page.Locator(".line .description .body")).ToHaveTextAsync(App.LongText);
        await page.GetByText("About this code").ClickAsync();
        await Expect(page.Locator(".line-details")).ToContainTextAsync("Description from CMS long");
        var others = page.GetByRole(AriaRole.Button, new() { Name = "Other descriptions (1)" });
        await Expect(others).ToHaveAttributeAsync("aria-expanded", "false");
        await others.ClickAsync();
        await Expect(page.Locator(".others li")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^CMS short\s*Synthetic folding walker$"));

        // Short first, kept in this browser: a new tab starts without the worksheet draft but with the preference.
        // The long text is then cut to a few lines with Show more.
        await page.GetByText("Display options").ClickAsync();
        await page.GetByLabel("Show descriptions").SelectOptionAsync("short");
        page = await page.Context.NewPageAsync();
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line", Exact = true }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(App.Walker);
        await Expect(page.Locator(".line .description")).ToHaveTextAsync("Synthetic folding walker");
        await page.GetByText("About this code").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Other descriptions (1)" }).ClickAsync();
        var more = page.Locator(".others").GetByRole(AriaRole.Button, new() { Name = "Show more" });
        await Expect(more).ToBeVisibleAsync();
        var cut = await page.Locator(".others .body").EvaluateAsync<double>("e => e.clientHeight");
        await more.ClickAsync();
        await Expect(page.Locator(".others").GetByRole(AriaRole.Button, new() { Name = "Show less" })).ToHaveAttributeAsync("aria-expanded", "true");
        Assert.True(await page.Locator(".others .body").EvaluateAsync<double>("e => e.clientHeight") > cut, "Show more did not show the whole text.");

        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(320)]
    [Trait("Req", "DESC-03")]
    public async Task A_match_on_another_description_says_which(int width)
    {
        var page = await web.OpenAsync(width, identity: $"matched-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        await page.GotoAsync("/");
        await page.GetByLabel("Search for a code or a service").FillAsync("rollator");

        // Only the short description has the word, so the option shows the long one and names the match.
        var option = page.GetByRole(AriaRole.Option).Filter(new() { HasText = App.Rollator });
        await Expect(option).ToContainTextAsync(App.RollatorLong);
        await Expect(option.Locator(".matched")).ToHaveTextAsync("matched: “Synthetic rollator”");

        // A match on the primary description needs no such line.
        await page.GetByLabel("Search for a code or a service").FillAsync("seat and wheels");
        await Expect(page.GetByRole(AriaRole.Option).Filter(new() { HasText = App.Rollator })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Option).Filter(new() { HasText = App.Rollator }).Locator(".matched")).ToHaveCountAsync(0);
    }

    // The date of service chooses the edition whose words a line shows (CPT-03); a code that edition lacks has none.
    [Fact]
    [Trait("Req", "CPT-03")]
    [Trait("Req", "DESC-01")]
    public async Task A_line_is_described_as_of_its_own_date()
    {
        var page = await web.OpenAsync(1280, identity: $"dated-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        // A code in the Level I shape with a letter no AMA format uses, and synthetic words, by the date asked for.
        var code = "0001" + "Z";
        await page.RouteAsync("**/api/v1/codes/search", async route =>
        {
            var year = System.Text.RegularExpressions.Regex.Match(route.Request.PostData ?? "", "\"date\":\"([0-9]{4})").Groups[1].Value;
            await route.FulfillAsync(new()
            {
                ContentType = "application/json",
                Body = year == "2024" ? """{"items":[],"next":null,"load":null}""" : $$"""
                    {"items":[{"code":"{{code}}","description":"Synthetic words of {{year}}","shortDescription":null,"matched":"exact",
                      "descriptions":[{"text":"Synthetic words of {{year}}","type":"long","source":"AMA","file":"synthetic.csv","edition":{{year}}}],"matchedDescription":null}],"next":null,"load":null}
                    """,
            });
        });
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add a line", Exact = true }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(code);
        var words = page.Locator(".line .description");
        await Expect(words).ToHaveTextAsync("Synthetic words of 2026");
        await page.GetByLabel("Line 1 date of service").FillAsync("2025-08-01");
        await Expect(words).ToHaveTextAsync("Synthetic words of 2025");
        await page.GetByLabel("Line 1 date of service").FillAsync("2024-08-01");
        await Expect(words).ToHaveCountAsync(0);
        await page.GetByLabel("Line 1 date of service").FillAsync("2026-08-01");
        await Expect(words).ToHaveTextAsync("Synthetic words of 2026");
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(320)]
    [Trait("Req", "CPT-03")]
    [Trait("Req", "EXP-03")]
    public async Task An_uploaded_code_medicare_does_not_price_says_so_in_search(int width)
    {
        var page = await web.OpenAsync(width, identity: $"not-priced-{Guid.NewGuid():N}");
        await page.Clock.SetSystemTimeAsync(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));

        // What the API returns for an uploaded CPT file (AdminTests covers the API): a code in the Level I shape, built
        // here from digits and a letter no AMA format uses, and a synthetic description.
        var code = "0001" + "Z";
        await page.RouteAsync("**/api/v1/codes/search", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = $$"""
                {"items":[{"code":"{{code}}","description":"Synthetic uploaded description","shortDescription":"Synthetic","matched":"words",
                  "descriptions":[{"text":"Synthetic uploaded description","type":"long","source":"AMA","file":"synthetic-2026.csv","edition":2026}],"matchedDescription":null,"notPricedByMedicare":true}],
                 "next":null,"load":null}
                """,
        }));
        await page.GotoAsync("/");
        await page.GetByLabel("Search for a code or a service").FillAsync("uploaded");
        var option = page.GetByRole(AriaRole.Option).Filter(new() { HasText = code });
        await Expect(option.Locator(".not-priced")).ToHaveTextAsync("Not priced by Medicare");

        // In a line, its description cites the file and edition it came from (EXP-03).
        await option.ClickAsync();
        await page.GetByText("About this code").ClickAsync();
        await Expect(page.Locator(".line-details")).ToContainTextAsync("Description from AMA long, 2026 edition, synthetic-2026.csv");

        Assert.False(await page.OverflowsAsync(), $"Scrolls sideways at {width} px.");
        var violations = await page.AccessibilityAsync();
        Assert.True(violations.Length == 0, violations.Describe());
    }

    /// <summary>The code catalog, with descriptions for the walker: a long one of more than three lines, and a short one that is not a part of it.</summary>
    public sealed class App : WebApp
    {
        public const string Walker = "E0135";

        public const string Rollator = "E0149";

        /// <summary>Synthetic: the long description lacks the short one's word.</summary>
        public const string RollatorLong = "Synthetic walker with seat and wheels";

        /// <summary>Synthetic: the same sentence many times.</summary>
        public static readonly string LongText = "Synthetic walker, folding" + string.Concat(Enumerable.Repeat(", with a synthetic part that makes this description long", 12)) + ".";

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
            await TestCatalog.ServiceGroupsAsync(Database.Source);
            await using var connection = await Database.Source.OpenConnectionAsync();
            await connection.ExecuteAsync("UPDATE ref.hcpcs_code SET long_description = @LongText, short_description = 'Synthetic folding walker' WHERE code = @Walker", new { LongText, Walker });
            await connection.ExecuteAsync(
                """
                INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
                VALUES ('00000000-0000-7000-8000-000000000011', '[2026-01-01,2027-01-01)', @Rollator, 'Synthetic rollator', @RollatorLong,
                  '2000-01-01', '{}', '00000000-0000-7000-8000-000000000012', 'h.txt', 5)
                """,
                new { Rollator, RollatorLong });
        }
    }
}
