using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using BreakingB.Identity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Entra sign-in (IAM-01, IAM-02, MCP-03) with tokens signed by a key made for the test run, as Entra would sign them;
/// every ID is a placeholder. The rules are ADR 0011's: a token's scope and client must suit the path it calls.
/// </summary>
public sealed class EntraTests(EntraTests.Factory api) : IClassFixture<EntraTests.Factory>
{
    public const string Tenant = "00000000-0000-0000-0000-000000000000";
    public const string Application = "00000000-0000-0000-0000-0000000000a2";
    public const string RestProgram = "00000000-0000-0000-0000-0000000000a3";
    public const string McpClient = "00000000-0000-0000-0000-0000000000a4";
    public const string Unknown = "00000000-0000-0000-0000-0000000000a5";

    /// <summary>The MCP endpoint's public address, on a documentation host.</summary>
    public const string McpResource = "https://breakingb.example.com/mcp";
    private const string Person = "00000000-0000-0000-0000-0000000000b1";

    [Fact]
    [Trait("Req", "IAM-01")]
    public async Task The_web_apps_token_reads_the_api()
    {
        var response = await Send(HttpMethod.Get, "/api/v1/account", api.Person(EntraSignIn.AppScope, Application, Roles.User));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Person, (await response.JsonAsync()).GetProperty("id").GetString());
    }

    // The AI assistants page gives a person the address and client ID to sign in with, never the application's own.
    [Fact]
    [Trait("Req", "MCP-06")]
    public async Task A_person_reads_where_an_assistant_connects_and_the_client_id_it_signs_in_with()
    {
        var connection = await (await Send(HttpMethod.Get, "/api/v1/mcp-connection", api.Person(EntraSignIn.AppScope, Application, Roles.User))).JsonAsync();
        Assert.Equal((McpResource, true, McpClient, false), (
            connection.GetProperty("address").GetString(), connection.GetProperty("signIn").GetBoolean(),
            connection.GetProperty("clientId").GetString(), connection.GetProperty("cptCodes").GetBoolean()));
    }

    [Theory]
    [Trait("Req", "IAM-01")]
    [InlineData("audience")]
    [InlineData("expired")]
    [InlineData("issuer")]
    [InlineData("key")]
    public async Task A_token_that_fails_validation_is_not_signed_in(string fault)
    {
        var token = api.Token(fault, [new(Claims.Scope, EntraSignIn.AppScope), new(Claims.AuthorizedParty, Application), new(Claims.Roles, Roles.User)]);
        var response = await Send(HttpMethod.Get, "/api/v1/glossary", token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [Trait("Req", "IAM-01")]
    [Trait("Req", "MCP-03")]
    [InlineData(EntraSignIn.AppScope, RestProgram, HttpStatusCode.OK)]
    [InlineData(EntraSignIn.AppScope, Unknown, HttpStatusCode.Forbidden)]
    [InlineData(EntraSignIn.McpScope, McpClient, HttpStatusCode.Forbidden)]
    public async Task People_reach_rest_only_from_the_web_app_and_allowed_programs(string scope, string client, HttpStatusCode expected)
    {
        var response = await Send(HttpMethod.Get, "/api/v1/glossary", api.Person(scope, client, Roles.User));
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [Trait("Req", "IAM-03")]
    [InlineData(EntraSignIn.AppScope, "/api/v1/glossary")]
    [InlineData(EntraSignIn.AppScope, "/api/v1/account")]
    [InlineData(EntraSignIn.McpScope, "/mcp")]
    public async Task A_signed_in_person_without_a_role_is_refused(string scope, string path)
    {
        var token = api.Token(null, [new(Claims.Scope, scope), new(Claims.AuthorizedParty, scope == EntraSignIn.McpScope ? McpClient : Application)]);
        Assert.Equal(HttpStatusCode.Forbidden, (path == "/mcp" ? await Mcp(token) : await Send(HttpMethod.Get, path, token)).StatusCode);
    }

    [Theory]
    [Trait("Req", "MCP-03")]
    [InlineData(EntraSignIn.McpScope, Roles.User, HttpStatusCode.OK)]
    [InlineData(EntraSignIn.McpScope, Roles.Admin, HttpStatusCode.OK)]
    [InlineData(EntraSignIn.AppScope, Roles.User, HttpStatusCode.Forbidden)]
    [InlineData(EntraSignIn.AppScope + " " + EntraSignIn.McpScope, Roles.User, HttpStatusCode.Forbidden)]
    public async Task An_agent_signs_in_as_the_person_with_the_mcp_scope_only(string scope, string role, HttpStatusCode expected)
    {
        var response = await Mcp(api.Person(scope, McpClient, role));
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    [Trait("Req", "MCP-03")]
    public async Task An_admins_agent_token_is_refused_on_rest()
    {
        var response = await Send(HttpMethod.Get, "/api/v1/glossary", api.Person(EntraSignIn.McpScope, McpClient, Roles.Admin));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [Trait("Req", "IAM-02")]
    [Trait("Req", "MCP-03")]
    [InlineData(Roles.ApiClient, "/api/v1/glossary", HttpStatusCode.OK)]
    [InlineData(Roles.ApiClient, "/mcp", HttpStatusCode.OK)]
    [InlineData(Roles.BatchClient, "/api/v1/glossary", HttpStatusCode.Forbidden)]
    [InlineData(Roles.BatchClient, "/mcp", HttpStatusCode.Forbidden)]
    [InlineData(Roles.User, "/api/v1/glossary", HttpStatusCode.Forbidden)]
    public async Task Programs_act_by_their_application_role(string role, string path, HttpStatusCode expected)
    {
        var token = api.Program(RestProgram, role);
        var response = path == "/mcp" ? await Mcp(token) : await Send(HttpMethod.Get, path, token);
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [Trait("Req", "IAM-02")]
    [Trait("Req", "MCP-03")]
    [InlineData("azpacr", "1", "/api/v1/glossary", HttpStatusCode.Forbidden)]
    [InlineData("appidacr", "1", "/api/v1/glossary", HttpStatusCode.Forbidden)]
    [InlineData("azpacr", "1", "/mcp", HttpStatusCode.Forbidden)]
    [InlineData("azpacr", "2", "/api/v1/glossary", HttpStatusCode.OK)]
    public async Task A_program_that_used_a_client_secret_is_refused(string claim, string value, string path, HttpStatusCode expected)
    {
        var token = api.Token(
            null, [new(Claims.AuthorizedParty, RestProgram), new(Claims.Roles, Roles.ApiClient), new(Claims.Kind, Claims.Application), new(claim, value)],
            subject: RestProgram);
        var response = path == "/mcp" ? await Mcp(token) : await Send(HttpMethod.Get, path, token);
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [Trait("Req", "IAM-02")]
    [Trait("Req", "ADM-01")]
    [InlineData(EntraSignIn.AppScope, Application, Roles.Admin, HttpStatusCode.OK)]
    [InlineData(EntraSignIn.AppScope, Application, Roles.User, HttpStatusCode.Forbidden)]
    [InlineData(EntraSignIn.AppScope, RestProgram, Roles.Admin, HttpStatusCode.Forbidden)]
    [InlineData(EntraSignIn.McpScope, McpClient, Roles.Admin, HttpStatusCode.Forbidden)]
    public async Task Administration_answers_an_admin_in_the_web_app_only(string scope, string client, string role, HttpStatusCode expected)
    {
        var response = await Send(HttpMethod.Get, "/api/v1/admin/settings", api.Person(scope, client, role));
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [Trait("Req", "MCP-01")]
    [InlineData(EntraSignIn.AppScope, Application, HttpStatusCode.NotFound)]
    [InlineData(EntraSignIn.AppScope, RestProgram, HttpStatusCode.Forbidden)]
    [InlineData(EntraSignIn.McpScope, McpClient, HttpStatusCode.Forbidden)]
    public async Task Only_the_web_app_confirms_a_lookup_an_agent_asked_for(string scope, string client, HttpStatusCode expected)
    {
        // No approval has this ID, so the web app's own token gets as far as finding none.
        var response = await Send(HttpMethod.Post, $"/api/v1/lookup-approvals/{Guid.CreateVersion7()}", api.Person(scope, client, Roles.User));
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    [Trait("Req", "IAM-01")]
    public async Task Administration_needs_sign_in()
    {
        var response = await api.CreateClient().Get("/api/v1/admin/settings");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [Trait("Req", "IAM-02")]
    [InlineData(Channel.WebApp, EntraSignIn.AppScope, Application, false, true)]
    [InlineData(Channel.WebApp, EntraSignIn.AppScope, RestProgram, false, false)]
    [InlineData(Channel.WebApp, EntraSignIn.McpScope, Application, false, false)]
    [InlineData(Channel.WebApp, "", RestProgram, true, false)]
    [InlineData(Channel.Rest, "", RestProgram, true, true)]
    [InlineData(Channel.Mcp, EntraSignIn.McpScope, McpClient, false, true)]
    public void Administration_and_confirmations_need_the_web_apps_own_token(Channel channel, string scope, string client, bool program, bool allowed)
    {
        var rules = new TokenRules(Factory.Options);
        var scopes = scope.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var roles = new HashSet<string> { program ? Roles.ApiClient : Roles.Admin };
        Assert.Equal(allowed, rules.Allows(new Caller(Person, program, roles, scopes, client), channel));
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string token)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await api.CreateClient().SendAsync(request, Http.Cancel);
    }

    private async Task<HttpResponseMessage> Mcp(string token)
    {
        using var content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/mcp", UriKind.Relative)) { Content = content };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await api.CreateClient().SendAsync(request, Http.Cancel);
    }

    /// <summary>The API with Entra sign-in, trusting a key made for the run instead of fetching Entra's.</summary>
    public sealed class Factory : ApiFactory
    {
        public static readonly EntraOptions Options = new() { TenantId = Tenant, ClientId = Application, RestClientIds = [RestProgram] };

        private static readonly string Issuer = $"https://login.microsoftonline.com/{Tenant}/v2.0";
        private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "test" };
        private readonly RsaSecurityKey _other = new(RSA.Create(2048)) { KeyId = "test" };

        protected override string? SignIn => EntraSignIn.Name;

        protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
        {
            [$"{EntraSignIn.Section}:TenantId"] = Tenant,
            [$"{EntraSignIn.Section}:ClientId"] = Application,
            [$"{EntraSignIn.Section}:RestClientIds:0"] = RestProgram,
            ["Mcp:ClientId"] = McpClient,
            ["Mcp:Resource"] = McpResource,
        };

        public string Person(string scope, string client, string role) =>
            Token(null, [new(Claims.Scope, scope), new(Claims.AuthorizedParty, client), new(Claims.Roles, role)]);

        /// <summary>A program's token from client credentials: no scope, an application role.</summary>
        public string Program(string client, string role) =>
            Token(null, [new(Claims.AuthorizedParty, client), new(Claims.Roles, role), new(Claims.Kind, Claims.Application)], subject: client);

        /// <summary>A token, valid unless <paramref name="fault"/> names what to get wrong.</summary>
        public string Token(string? fault, IEnumerable<Claim> claims, string subject = EntraTests.Person)
        {
            var now = DateTime.UtcNow;
            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = fault == "issuer" ? "https://login.microsoftonline.com/00000000-0000-0000-0000-0000000000ff/v2.0" : Issuer,
                Audience = fault == "audience" ? Unknown : Application,
                IssuedAt = now.AddMinutes(-10),
                NotBefore = now.AddMinutes(-10),
                Expires = fault == "expired" ? now.AddMinutes(-6) : now.AddMinutes(10),
                Subject = new ClaimsIdentity([new(Claims.ObjectId, subject), new("tid", Tenant), new("ver", "2.0"), .. claims]),
                SigningCredentials = new SigningCredentials(fault == "key" ? _other : _key, SecurityAlgorithms.RsaSha256),
            });
        }

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.PostConfigure<JwtBearerOptions>(EntraSignIn.Name, jwt =>
            {
                var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                configuration.SigningKeys.Add(_key);
                jwt.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                jwt.TokenValidationParameters.IssuerSigningKeys = [_key];
                jwt.TokenValidationParameters.ValidIssuer = Issuer;
                jwt.TokenValidationParameters.IssuerValidator = null;
            }));
        }
    }
}
