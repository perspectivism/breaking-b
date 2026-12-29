using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace BreakingB.Web.Tests;

/// <summary>
/// Signing in with Entra (IAM-01) in a real browser with Microsoft's own sign-in library, against a stand-in for
/// Microsoft's sign-in page. What the real page does is checked on a deployment.
/// </summary>
public sealed class SignInTests(WebApp web) : IClassFixture<WebApp>
{
    private const string Authority = "https://login.microsoftonline.com";

    [Fact]
    [Trait("Req", "IAM-01")]
    public async Task A_new_tab_signs_in_without_the_button_and_opens_the_page_asked_for()
    {
        var (first, microsoft) = await OpenAsync();
        await first.GotoAsync("/");

        // Nobody is signed in to Microsoft yet: it was asked once, without showing anything, and the button is offered.
        await Expect(Heading(first, "Sign in")).ToBeVisibleAsync();
        Assert.Equal(["none"], microsoft.Asked);
        await SignInAsync(first, "ann");
        await Expect(Heading(first, "Price a claim")).ToBeVisibleAsync();
        Assert.Equal(["none", "shown"], microsoft.Asked);

        // A second tab, and one opened after every other was closed, as when the browser is opened again.
        var second = await first.Context.NewPageAsync();
        await second.GotoAsync("/data");
        await Expect(Heading(second, "Medicare data")).ToBeVisibleAsync();
        Assert.EndsWith("/data", second.Url, StringComparison.Ordinal);
        var third = await first.Context.NewPageAsync();
        await first.CloseAsync();
        await second.CloseAsync();
        await third.GotoAsync("/");
        await Expect(Heading(third, "Price a claim")).ToBeVisibleAsync();
        Assert.Equal(["none", "shown", "none", "none"], microsoft.Asked);
        Assert.Equal("ann", microsoft.LastToken);
        Assert.Empty(await third.ViolationsAsync());
    }

    [Fact]
    [Trait("Req", "IAM-01")]
    public async Task When_Microsoft_needs_the_person_the_page_stays_and_is_not_left_again()
    {
        var (page, microsoft) = await OpenAsync();
        await page.GotoAsync("/");
        await Expect(Heading(page, "Sign in")).ToBeVisibleAsync();
        await page.ReloadAsync();
        await Expect(Heading(page, "Sign in")).ToBeVisibleAsync();
        await page.GotoAsync("/data");
        await Expect(Heading(page, "Sign in")).ToBeVisibleAsync();
        Assert.Equal(["none"], microsoft.Asked);
    }

    [Fact]
    [Trait("Req", "IAM-01")]
    [Trait("Req", "WS-07")]
    public async Task Sign_out_in_one_tab_holds_in_every_tab_until_someone_signs_in_again()
    {
        var (first, microsoft) = await OpenAsync();
        await first.GotoAsync("/");
        await SignInAsync(first, "ann");
        await Expect(Heading(first, "Price a claim")).ToBeVisibleAsync();
        var second = await first.Context.NewPageAsync();
        await second.GotoAsync("/");
        await Expect(Heading(second, "Price a claim")).ToBeVisibleAsync();
        Assert.True(await TokensAsync(second) > 0);

        // Both tabs show it, the other one keeps no token, and a new tab does not go back to Microsoft.
        await first.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await Expect(Heading(first, "Signed out")).ToBeVisibleAsync();
        await Expect(Heading(second, "Signed out")).ToBeVisibleAsync();
        await Expect(second.GetByText("Price a claim")).ToBeHiddenAsync();
        await WaitForNoTokensAsync(second);
        var asked = microsoft.Asked.Count;
        var third = await first.Context.NewPageAsync();
        await third.GotoAsync("/");
        await Expect(Heading(third, "Signed out")).ToBeVisibleAsync();
        await second.ReloadAsync();
        await Expect(Heading(second, "Signed out")).ToBeVisibleAsync();
        Assert.Equal(asked, microsoft.Asked.Count);

        // Someone else signs in: the tab the first person used comes in as them.
        await SignInAsync(first, "ben");
        await Expect(Heading(first, "Price a claim")).ToBeVisibleAsync();
        await second.ReloadAsync();
        await Expect(Heading(second, "Price a claim")).ToBeVisibleAsync();
        Assert.Equal("ben", microsoft.LastToken);
        await third.ReloadAsync();
        await Expect(Heading(third, "Price a claim")).ToBeVisibleAsync();
        Assert.Equal("ben", microsoft.LastToken);
    }

    private static ILocator Heading(IPage page, string name) =>
        page.GetByRole(AriaRole.Heading, new() { Name = name, Exact = true, Level = 1 });

    private static async Task SignInAsync(IPage page, string person)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = person }).ClickAsync();
    }

    private static Task<int> TokensAsync(IPage page) =>
        page.EvaluateAsync<int>("Object.keys(sessionStorage).filter(k => /accesstoken|idtoken|refreshtoken/i.test(k)).length");

    private static async Task WaitForNoTokensAsync(IPage page) =>
        await page.WaitForFunctionAsync("Object.keys(sessionStorage).every(k => !/accesstoken|idtoken|refreshtoken/i.test(k))");

    /// <summary>A browser whose page says to sign in with Entra, and the stand-in it signs in with.</summary>
    private async Task<(IPage Page, FakeMicrosoft Microsoft)> OpenAsync()
    {
        var page = await web.OpenAsync(identity: $"sign-in-{Guid.NewGuid():N}");
        var microsoft = new FakeMicrosoft();
        await page.Context.RouteAsync($"{Authority}/**", microsoft.AnswerAsync);
        var settings = WebUtility.HtmlEncode(JsonSerializer.Serialize(new
        {
            mode = "entra",
            authority = $"{Authority}/{FakeMicrosoft.Tenant}",
            clientId = FakeMicrosoft.Client,
            scope = $"api://{FakeMicrosoft.Client}/app.access",
        }));
        await page.Context.RouteAsync(url => url.StartsWith(web.Address.ToString(), StringComparison.Ordinal), async route =>
        {
            if (route.Request.Headers.TryGetValue("authorization", out var token))
            {
                microsoft.LastToken = token["Bearer token-".Length..];
            }

            if (route.Request.ResourceType != "document")
            {
                await route.ContinueAsync();
                return;
            }

            var response = await route.FetchAsync();
            var body = await response.TextAsync();
            var start = body.IndexOf("<meta name=\"breakingb-sign-in\"", StringComparison.Ordinal);
            var end = body.IndexOf('>', start) + 1;
            var headers = response.Headers.ToDictionary(h => h.Key, h => h.Value.Replace("connect-src 'self'", $"connect-src 'self' {Authority}", StringComparison.Ordinal));
            await route.FulfillAsync(new()
            {
                Response = response,
                Headers = headers,
                Body = $"{body[..start]}<meta name=\"breakingb-sign-in\" content=\"{settings}\" />{body[end..]}",
            });
        });
        return (page, microsoft);
    }

    /// <summary>Microsoft's sign-in page as far as the library sees it: it knows one person at most and signs them in again without asking.</summary>
    private sealed class FakeMicrosoft
    {
        public const string Tenant = "00000000-0000-0000-0000-000000000000";
        public const string Client = "00000000-0000-0000-0000-000000000001";

        private static readonly string[] People = ["ann", "ben"];

        private readonly Dictionary<string, string> _nonces = [];
        private string? _person;

        /// <summary>Each time a browser came to sign in: "none" when nothing may be shown, otherwise "shown".</summary>
        public List<string> Asked { get; } = [];

        public string? LastToken { get; set; }

        public async Task AnswerAsync(IRoute route)
        {
            var url = new Uri(route.Request.Url);
            var query = HttpUtility.ParseQueryString(url.Query);
            switch (url.AbsolutePath[(url.AbsolutePath.LastIndexOf('/') + 1)..])
            {
                case "authorize":
                    var silent = query["prompt"] == "none";
                    if (query["as"] is { } chosen)
                    {
                        _person = chosen;
                    }
                    else
                    {
                        Asked.Add(silent ? "none" : "shown");
                    }

                    var back = $"{query["redirect_uri"]}#state={Uri.EscapeDataString(query["state"]!)}";
                    if (_person is null && !silent)
                    {
                        await PageAsync(route, string.Concat(People.Select(p => $"<button onclick=\"location.replace(location.href + '&as={p}')\">{p}</button>")));
                    }
                    else if (_person is null)
                    {
                        await GoAsync(route, $"{back}&error=login_required&error_description=AADSTS50058");
                    }
                    else
                    {
                        var code = Guid.NewGuid().ToString("N");
                        _nonces[code] = query["nonce"]!;
                        await GoAsync(route, $"{back}&code={code}&client_info={Info(_person)}");
                    }

                    break;
                case "token":
                    var form = HttpUtility.ParseQueryString(route.Request.PostData ?? "");
                    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    await route.FulfillAsync(new()
                    {
                        ContentType = "application/json",
                        Headers = new Dictionary<string, string> { ["Access-Control-Allow-Origin"] = "*" },
                        Body = JsonSerializer.Serialize(new
                        {
                            token_type = "Bearer",
                            scope = $"openid profile offline_access api://{Client}/app.access",
                            expires_in = 3600,
                            access_token = $"token-{_person}",
                            refresh_token = "refresh",
                            client_info = Info(_person!),
                            id_token = $"{Part(new { alg = "none", typ = "JWT" })}.{Part(new
                            {
                                aud = Client,
                                iss = $"{Authority}/{Tenant}/v2.0",
                                iat = now,
                                nbf = now,
                                exp = now + 3600,
                                nonce = _nonces[form["code"]!],
                                oid = _person,
                                sub = _person,
                                tid = Tenant,
                                preferred_username = $"{_person}@example.com",
                                ver = "2.0",
                            })}.none",
                        }),
                    });
                    break;
                case "logout":
                    _person = null;
                    await GoAsync(route, query["post_logout_redirect_uri"]!);
                    break;
                default:
                    await route.FulfillAsync(new() { Status = 404 });
                    break;
            }
        }

        private static string Info(string person) => Part(new { uid = person, utid = Tenant });

        private static string Part(object value) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static Task GoAsync(IRoute route, string address) =>
            PageAsync(route, $"<script>location.replace({JsonSerializer.Serialize(address)})</script>");

        private static Task PageAsync(IRoute route, string body) =>
            route.FulfillAsync(new() { ContentType = "text/html", Body = $"<!doctype html><title>Microsoft</title>{body}" });
    }
}
