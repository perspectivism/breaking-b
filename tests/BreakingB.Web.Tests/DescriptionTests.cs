using BreakingB.Api.Tests;
using Dapper;
using Microsoft.Playwright;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// Other descriptions on request (DESC-04): collapsed by default, each with its source, long text cut with Show more,
/// and the preferred type kept in this browser. Synthetic descriptions.
/// </summary>
public sealed class DescriptionTests(DescriptionTests.App web) : IClassFixture<DescriptionTests.App>
{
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
        await page.GetByRole(AriaRole.Button, new() { Name = "add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(App.Walker);

        // The long description first; the short one behind a collapsed control, with its source.
        await Expect(page.Locator(".details .description")).ToHaveTextAsync(App.LongText);
        var others = page.GetByRole(AriaRole.Button, new() { Name = "Other descriptions (1)" });
        await Expect(others).ToHaveAttributeAsync("aria-expanded", "false");
        await others.ClickAsync();
        await Expect(page.Locator(".others li")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^CMS short\s*Synthetic folding walker$"));

        // Short first, kept after a reload; the long text is then cut to a few lines with Show more.
        await page.GetByText("Advanced pricing").ClickAsync();
        await page.GetByLabel("Show descriptions").SelectOptionAsync("short");
        await page.ReloadAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "add a line" }).ClickAsync();
        await page.GetByLabel("Line 1 code").FillAsync(App.Walker);
        await Expect(page.Locator(".details .description")).ToHaveTextAsync("Synthetic folding walker");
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

    /// <summary>The code catalog, with descriptions for the walker: a long one of more than three lines, and a short one that is not a part of it.</summary>
    public sealed class App : WebApp
    {
        public const string Walker = "E0135";

        /// <summary>Synthetic: the same sentence many times.</summary>
        public static readonly string LongText = "Synthetic walker, folding" + string.Concat(Enumerable.Repeat(", with a synthetic part that makes this description long", 12)) + ".";

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
            await using var connection = await Database.Source.OpenConnectionAsync();
            await connection.ExecuteAsync("UPDATE ref.hcpcs_code SET long_description = @LongText, short_description = 'Synthetic folding walker' WHERE code = @Walker", new { LongText, Walker });
        }
    }
}
