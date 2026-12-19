using System.Net;
using System.Text;
using System.Text.Json;
using BreakingB.Identity;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Interactive MCP sign-in (MCP-03, ADR 0011) driven by the MCP C# SDK's own client: the 401 challenge, the protected-resource
/// metadata, the authorization server's metadata, the code exchange with PKCE, and a tool call with the token. The authorization
/// server is a fake at Entra's address, since the test cannot sign a person in; it issues a token as Entra would.
/// </summary>
public sealed class McpSignInTests(EntraTests.Factory api) : IClassFixture<EntraTests.Factory>
{
    private static readonly string Authority = $"https://login.microsoftonline.com/{EntraTests.Tenant}";

    [Fact]
    [Trait("Req", "MCP-03")]
    public async Task An_interactive_client_discovers_entra_signs_in_and_calls_a_tool()
    {
        var entra = new FakeEntra(api.Person(EntraSignIn.McpScope, EntraTests.McpClient, Roles.User));
        using var http = new HttpClient(new Router(api.Server.CreateHandler(), entra));
        var options = new ClientOAuthOptions
        {
            ClientId = EntraTests.McpClient,
            RedirectUri = new Uri("http://localhost:1179/callback"),
            AuthorizationCallbackHandler = (context, _) =>
            {
                entra.Authorized = context.AuthorizationUri;
                var state = System.Web.HttpUtility.ParseQueryString(context.AuthorizationUri.Query)["state"];
                return Task.FromResult<AuthorizationResult?>(new AuthorizationResult { Code = "synthetic-code", State = state });
            },
        };
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(EntraTests.McpResource), TransportMode = HttpTransportMode.StreamableHttp, OAuth = options },
            http);
        await using var client = await McpClient.CreateAsync(transport, Http.Mcp, cancellationToken: Http.Cancel);

        var tools = await client.ListToolsAsync(cancellationToken: Http.Cancel);
        Assert.Contains(tools, t => t.Name == "get_glossary");
        var parameters = System.Web.HttpUtility.ParseQueryString(entra.Authorized!.Query);
        Assert.Equal(($"{Authority}/oauth2/v2.0/authorize", EntraTests.McpClient, "S256"), (entra.Authorized.GetLeftPart(UriPartial.Path), parameters["client_id"], parameters["code_challenge_method"]));
        Assert.Contains($"{EntraTests.McpResource}/{EntraSignIn.McpScope}", parameters["scope"]!.Split(' '));
        Assert.Contains("code_verifier=", entra.TokenRequest, StringComparison.Ordinal);
    }

    /// <summary>Sends Entra's addresses to the fake and everything else to the application.</summary>
    private sealed class Router(HttpMessageHandler application, FakeEntra entra) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _application = new(application);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri!.Host == "login.microsoftonline.com" ? entra.AnswerAsync(request) : _application.SendAsync(request, cancellationToken);
    }

    /// <summary>Entra's metadata and token endpoint, as far as the client uses them. Synthetic; nothing leaves the test.</summary>
    private sealed class FakeEntra(string token)
    {
        private static readonly string[] ResponseTypes = ["code"];
        private static readonly string[] ChallengeMethods = ["S256"];

        public Uri? Authorized { get; set; }

        public string TokenRequest { get; private set; } = string.Empty;

        public async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.Contains("/.well-known/", StringComparison.Ordinal))
            {
                return Json(new Dictionary<string, object>
                {
                    ["issuer"] = $"{Authority}/v2.0",
                    ["authorization_endpoint"] = $"{Authority}/oauth2/v2.0/authorize",
                    ["token_endpoint"] = $"{Authority}/oauth2/v2.0/token",
                    ["response_types_supported"] = ResponseTypes,
                    ["code_challenge_methods_supported"] = ChallengeMethods,
                });
            }

            if (request.Method == HttpMethod.Post && path == $"/{EntraTests.Tenant}/oauth2/v2.0/token")
            {
                TokenRequest = await request.Content!.ReadAsStringAsync();
                return Json(new Dictionary<string, object> { ["access_token"] = token, ["token_type"] = "Bearer", ["expires_in"] = 600 });
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(object body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }
}
