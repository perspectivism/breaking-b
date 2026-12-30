using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Web;
using Azure.Core;
using Azure.Identity;
using BreakingB.Ai;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Signing a local instance in to Foundry in a browser (AI-10, ADR 0029), with Microsoft's own libraries against a
/// stand-in for Microsoft. The real page is checked on a real resource (DS-18).
/// </summary>
public sealed class LocalSignInTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("breakingb-sign-in-").FullName;
    private readonly FakeMicrosoft _microsoft = new();
    private readonly HttpClient _http;

    public LocalSignInTests() => _http = new HttpClient(_microsoft);

    public void Dispose()
    {
        _http.Dispose();
        _microsoft.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    [Trait("Req", "AI-10")]
    public async Task A_browser_sign_in_is_kept_and_renewed_without_asking_again()
    {
        var page = Task.FromResult("");
        var account = await SignIn().SignInWithBrowserAsync(FreePort(), address =>
        {
            Assert.StartsWith("https://login.microsoftonline.com/organizations/oauth2/v2.0/authorize?", address.AbsoluteUri, StringComparison.Ordinal);
            page = BrowserAsync(address, ("code", "synthetic-code"));
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken);

        Assert.Equal("breakingb-ai@example.com", account);
        Assert.Contains("You can close this page", await page, StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
        {
            foreach (var file in Directory.GetFiles(_directory))
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            }
        }

        // Another process, such as the running app, finds the sign-in and renews the expired token.
        var credential = SignIn().Credential();
        Assert.NotNull(credential);
        var token = await credential.GetTokenAsync(new TokenRequestContext([LocalSignIn.Scope]), TestContext.Current.CancellationToken);
        Assert.Equal("token-2", token.Token);
        Assert.Equal(["authorization_code", "refresh_token"], _microsoft.Grants);
    }

    [Fact]
    [Trait("Req", "AI-10")]
    public async Task A_refused_browser_sign_in_says_why_and_leaves_nobody_signed_in()
    {
        var page = Task.FromResult("");
        var failed = await Assert.ThrowsAsync<AuthenticationFailedException>(() => SignIn().SignInWithBrowserAsync(
            FreePort(),
            address =>
            {
                page = BrowserAsync(address, ("error", "access_denied"), ("error_description", "AADSTS50105: Synthetic"));
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken));

        Assert.Contains("AADSTS50105", failed.Message, StringComparison.Ordinal);
        Assert.Contains("The terminal says why", await page, StringComparison.Ordinal);
        Assert.Null(SignIn().Credential());
    }

    [Fact]
    [Trait("Req", "AI-10")]
    public async Task A_browser_sign_in_nobody_finishes_can_be_stopped()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SignIn().SignInWithBrowserAsync(FreePort(), _ => Task.CompletedTask, stop.Token));

        Assert.Null(SignIn().Credential());
    }

    private LocalSignIn SignIn() => new(_directory) { Http = _http };

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>
    /// What a browser does once Microsoft's page is done: it posts the answer to the address it was given. The library
    /// listens there only once the page has been shown.
    /// </summary>
    private static async Task<string> BrowserAsync(Uri page, params (string Name, string Value)[] answer)
    {
        var asked = HttpUtility.ParseQueryString(page.Query);
        var values = answer.Append(("state", asked["state"]!)).Select(a => KeyValuePair.Create(a.Item1, a.Item2));
        using var browser = new HttpClient();
        Assert.Equal("form_post", asked["response_mode"]);
        for (var tries = 0; ; tries++)
        {
            try
            {
                using var form = new FormUrlEncodedContent(values);
                using var response = await browser.PostAsync(new Uri(asked["redirect_uri"]!), form);
                return await response.Content.ReadAsStringAsync();
            }
            catch (HttpRequestException) when (tries < 100)
            {
                await Task.Delay(50);
            }
        }
    }

    private sealed class FakeMicrosoft : HttpMessageHandler
    {
        private const string Tenant = "00000000-0000-0000-0000-000000000000";

        public List<string> Grants { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            object body;
            if (request.RequestUri!.AbsolutePath.EndsWith("/discovery/instance", StringComparison.Ordinal))
            {
                body = new
                {
                    tenant_discovery_endpoint = $"https://login.microsoftonline.com/{Tenant}/v2.0/.well-known/openid-configuration",
                    metadata = new[] { new { preferred_network = "login.microsoftonline.com", preferred_cache = "login.windows.net", aliases = new[] { "login.microsoftonline.com", "login.windows.net" } } },
                };
            }
            else
            {
                Assert.EndsWith("/oauth2/v2.0/token", request.RequestUri.AbsolutePath, StringComparison.Ordinal);
                Grants.Add(HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(cancellationToken))["grant_type"]!);
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                body = new
                {
                    token_type = "Bearer",
                    scope = LocalSignIn.Scope,
                    // The first is as good as expired, so that it is renewed when next used.
                    expires_in = Grants.Count == 1 ? 30 : 3600,
                    access_token = $"token-{Grants.Count}",
                    refresh_token = "synthetic-refresh",
                    client_info = Part(new { uid = "synthetic-user", utid = Tenant }),
                    id_token = $"{Part(new { alg = "none", typ = "JWT" })}.{Part(new
                    {
                        aud = "synthetic-client",
                        exp = now + 3600,
                        iat = now,
                        iss = $"https://login.microsoftonline.com/{Tenant}/v2.0",
                        nbf = now,
                        oid = "synthetic-user",
                        preferred_username = "breakingb-ai@example.com",
                        sub = "synthetic-user",
                        tid = Tenant,
                        ver = "2.0",
                    })}.none",
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"), RequestMessage = request };
        }

        private static string Part(object value) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
