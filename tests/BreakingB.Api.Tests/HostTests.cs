using System.Net;
using BreakingB.Api.Hosting;
using BreakingB.Identity;
using BreakingB.Pricing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BreakingB.Api.Tests;

public sealed class HostTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Liveness_answers()
    {
        var response = await api.CreateClient().Get("/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    [Trait("Req", "ENG-08")]
    public async Task Ready_once_data_is_in_memory()
    {
        var response = await api.CreateClient().Get("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // While the data is read at a start, an answer says so and when to ask again; a page that waits shows it (WS-07).
    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "WS-07")]
    public async Task A_request_during_the_start_is_told_to_ask_again_soon()
    {
        using var snapshots = new Snapshots(api.Database.Source, TimeProvider.System);
        var context = new DefaultHttpContext { RequestServices = api.Services, Response = { Body = new MemoryStream() } };
        var refused = await BreakingB.Api.Endpoints.ApiEndpoints.Guard(EndpointFilterInvocationContext.Create(context), _ => throw Assert.Throws<SnapshotUnavailableException>(snapshots.Require));
        await Assert.IsAssignableFrom<IResult>(refused).ExecuteAsync(context);
        Assert.Equal((503, "2"), (context.Response.StatusCode, context.Response.Headers.RetryAfter.ToString()));
        context.Response.Body.Position = 0;
        using var problem = await System.Text.Json.JsonDocument.ParseAsync(context.Response.Body, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("starting", problem.RootElement.GetProperty("reason").GetString());
        Assert.Equal("/problems/unavailable", problem.RootElement.GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("/api")]
    [InlineData("/api/v1/unknown")]
    public async Task Unknown_api_path_is_problem_details(string path)
    {
        var response = await api.As("someone").Get(path);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "SEC-07")]
    public async Task Api_responses_are_never_cached()
    {
        var response = await api.As("someone").Get("/api/v1/glossary");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));

        // This instance has no public https address, as on Compose: a browser told to use HTTPS for a year could not come back.
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    [Theory]
    [Trait("Req", "IAM-02")]
    [InlineData(Roles.User, HttpStatusCode.OK)]
    [InlineData(Roles.Admin, HttpStatusCode.OK)]
    [InlineData(Roles.ApiClient, HttpStatusCode.OK)]
    [InlineData(Roles.BatchClient, HttpStatusCode.Forbidden)]
    [InlineData("Other", HttpStatusCode.Forbidden)]
    public async Task Each_role_reaches_what_it_may(string role, HttpStatusCode expected)
    {
        var response = await api.As("someone", role).Get("/api/v1/rule-coverage");
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    [Trait("Req", "LIC-07")]
    public async Task About_names_the_build()
    {
        var about = await (await api.As("someone").Get("/api/about")).JsonAsync();
        Assert.Equal("AGPL-3.0-only", about.GetProperty("license").GetString());
        Assert.True(about.GetProperty("localBuild").GetBoolean());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, about.GetProperty("commit").ValueKind);
        Assert.False(string.IsNullOrEmpty(about.GetProperty("version").GetString()));
    }

    [Fact]
    [Trait("Req", "LIC-07")]
    public async Task The_notice_and_the_license_are_served_as_the_repository_holds_them()
    {
        var root = FindRoot();
        var notice = await api.As("someone").Get("/api/about/notice");
        Assert.Equal("text/plain", notice.Content.Headers.ContentType?.MediaType);
        Assert.Equal(await File.ReadAllTextAsync(Path.Combine(root, "NOTICE"), Http.Cancel), await notice.Content.ReadAsStringAsync(Http.Cancel));
        Assert.Contains("without warranty", await notice.Content.ReadAsStringAsync(Http.Cancel), StringComparison.Ordinal);

        var license = await api.As("someone").Get("/api/about/license");
        Assert.Equal(await File.ReadAllTextAsync(Path.Combine(root, "LICENSE"), Http.Cancel), await license.Content.ReadAsStringAsync(Http.Cancel));
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BreakingB.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }

    [Fact]
    [Trait("Req", "IAM-07")]
    public void Development_sign_in_refuses_to_start_in_production()
    {
        using var production = new ProductionFactory();
        var error = Assert.Throws<InvalidOperationException>(production.CreateClient);
        Assert.Contains("Development sign-in is on, and this is Production", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "IAM-07")]
    [InlineData("localhost:8080", null, true)]
    [InlineData("127.0.0.1:8080", null, true)]
    [InlineData("[::1]:8080", null, true)]
    [InlineData("192.0.2.7:8080", null, true)]
    [InlineData("localhost:8080", "http://localhost:8080", true)]
    [InlineData("127.0.0.1:8080", "http://127.0.0.1:8080", true)]
    [InlineData("rebound.example.net:8080", null, false)]
    [InlineData("rebound.example.net:8080", "http://rebound.example.net:8080", false)]
    [InlineData("localhost.example.net", null, false)]
    [InlineData("localhost:8080", "https://other.example.net", false)]
    [InlineData("localhost:8080", "http://localhost:3000", false)]
    [InlineData("localhost:8080", "null", false)]
    public async Task Development_sign_in_answers_only_this_computers_own_pages(string host, string? origin, bool answered)
    {
        foreach (var path in (string[])["/api/about", "/mcp", "/"])
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Host = host;
            if (origin is not null)
            {
                request.Headers.Add("Origin", origin);
            }

            var response = await api.CreateClient().SendAsync(request, Http.Cancel);
            var body = await response.Content.ReadAsStringAsync(Http.Cancel);
            Assert.Equal(!answered, response.StatusCode == HttpStatusCode.Forbidden && body.Contains("signs every request in", StringComparison.Ordinal));
        }
    }

    [Fact]
    [Trait("Req", "IAM-07")]
    public void Development_sign_in_answers_to_a_name_the_settings_allow()
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("app", 8080);
        Assert.NotNull(LocalRequests.Refusal(context.Request, []));
        Assert.Null(LocalRequests.Refusal(context.Request, ["app"]));
        context.Request.Headers.Origin = "http://other.example.net";
        Assert.NotNull(LocalRequests.Refusal(context.Request, ["app"]));
    }

    [Fact]
    [Trait("Req", "LOC-03")]
    public void A_database_password_file_refuses_to_start_in_production()
    {
        using var production = new ProductionFactory(signIn: null, resource: "https://breaking-b.example.com", database: "PasswordFile");
        var error = Assert.Throws<InvalidOperationException>(production.CreateClient);
        Assert.Contains("Database password files are for the local Compose stack, and this is Production", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "IAM-01")]
    public void Entra_sign_in_refuses_to_start_without_its_tenant_and_application()
    {
        using var production = new ProductionFactory(signIn: EntraSignIn.Name, resource: "https://breaking-b.example.com");
        var error = Assert.Throws<InvalidOperationException>(production.CreateClient);
        Assert.Contains("Entra sign-in needs Authentication:Entra:TenantId and Authentication:Entra:ClientId", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "MCP-03")]
    public void Production_refuses_to_start_without_its_public_address()
    {
        using var production = new ProductionFactory(signIn: null);
        var error = Assert.Throws<InvalidOperationException>(production.CreateClient);
        Assert.Contains("Set Mcp:Resource", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "API-04")]
    [Trait("Req", "K8S-01")]
    public async Task The_contract_needs_the_sign_in_the_API_needs()
    {
        using var production = new ProductionFactory(signIn: null, resource: "https://breaking-b.example.com");
        Assert.Equal(HttpStatusCode.Unauthorized, (await production.CreateClient().Get("/openapi/v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await production.CreateClient().Get("/openapi")).StatusCode);

        // Built once: the same bytes for everyone signed in, with no server named after a request's Host header.
        var signedIn = api.As("contract-reader");
        var (first, second) = (await signedIn.Get("/openapi/v1.json"), await signedIn.Get("/openapi/v1.json"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(Http.Cancel), await second.Content.ReadAsStringAsync(Http.Cancel));
        var document = await second.JsonAsync();
        Assert.Equal("Breaking B API", document.GetProperty("info").GetProperty("title").GetString());
        Assert.False(document.TryGetProperty("servers", out var servers) && servers.GetArrayLength() > 0);
        Assert.Equal(HttpStatusCode.OK, (await signedIn.Get("/openapi")).StatusCode);
    }

    // Probes ask a pod by its own address; through the public one, whether the instance is healthy is nobody's business.
    [Fact]
    [Trait("Req", "SEC-04")]
    [Trait("Req", "K8S-01")]
    public async Task Health_checks_do_not_answer_at_the_public_address()
    {
        using var production = new ProductionFactory(signIn: null, resource: "https://breaking-b.example.com/mcp");
        foreach (var path in new[] { "/health/live", "/health/ready", "/Health/live" })
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(path, "Breaking-B.example.com"));
        }

        Assert.Equal(HttpStatusCode.OK, await StatusAsync("/health/live", "192.0.2.10:8080"));

        async Task<HttpStatusCode> StatusAsync(string path, string host)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
            request.Headers.Host = host;
            return (await production.CreateClient().SendAsync(request, Http.Cancel)).StatusCode;
        }
    }

    [Fact]
    [Trait("Req", "SEC-04")]
    [Trait("Req", "API-03")]
    public async Task Requests_without_a_sign_in_are_limited_by_address()
    {
        var files = Directory.CreateTempSubdirectory("bb-web-");
        await File.WriteAllTextAsync(Path.Combine(files.FullName, "synthetic.js"), "// Synthetic", Http.Cancel);
        await File.WriteAllTextAsync(Path.Combine(files.FullName, "index.html"), "<html></html>", Http.Cancel);
        using var production = new ProductionFactory(signIn: null, resource: "https://breaking-b.example.com", perAddress: 2, webRoot: files.FullName);
        var client = production.CreateClient();

        // The gateway adds the address it was called from last; what stands before it is the caller's own word.
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/glossary", "198.51.100.1, 203.0.113.5")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/openapi/v1.json", "198.51.100.2, 203.0.113.5", "Bearer nothing")).StatusCode);
        var over = await GetAsync("/.well-known/oauth-protected-resource", "198.51.100.3, 203.0.113.5");
        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.InRange(over.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync("/api/v1/glossary", "203.0.113.5", "Bearer nothing")).StatusCode);

        // A made-up sign-in is counted for the page's files too: the header is read before any file is served.
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/synthetic.js", "203.0.113.9", "nothing")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/synthetic.js", "203.0.113.9", "Bearer nothing")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync("/synthetic.js", "203.0.113.9", "Bearer nothing")).StatusCode);

        // Another address has its own count, and a request from inside the network has none.
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/glossary", "203.0.113.6")).StatusCode);
        foreach (var inside in new string?[] { null, null, null })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/glossary", inside)).StatusCode);
        }

        Task<HttpResponseMessage> GetAsync(string path, string? forwarded, string? authorization = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
            if (forwarded is not null)
            {
                request.Headers.Add("X-Forwarded-For", forwarded);
            }

            if (authorization is not null)
            {
                request.Headers.TryAddWithoutValidation("Authorization", authorization);
            }

            return client.SendAsync(request, Http.Cancel);
        }
    }

    [Theory]
    [Trait("Req", "SEC-04")]
    [InlineData("203.0.113.5", "203.0.113.5")]
    [InlineData("::ffff:203.0.113.5", "203.0.113.5")]
    [InlineData("2001:db8:1:2:3:4:5:6", "20010DB800010002")]
    [InlineData("2001:db8:1:2::9", "20010DB800010002")]
    [InlineData("127.0.0.1", null)]
    [InlineData("fd00::1", null)]
    [InlineData("203.0.113.5, unknown", null)]
    [InlineData("", null)]
    public void An_address_is_counted_as_the_customer_it_belongs_to(string forwarded, string? expected) => Assert.Equal(expected, AddressLimits.Address(forwarded));

    [Theory]
    [Trait("Req", "SEC-04")]
    [InlineData(10, 0)]
    [InlineData(172, 16)]
    [InlineData(192, 168)]
    [InlineData(100, 64)]
    public void A_private_address_can_stand_for_everyone_so_it_is_not_counted(int first, int second) => Assert.Null(AddressLimits.Address($"{first}.{second}.0.4"));

    // However many addresses send requests, the counts kept for them have a limit.
    [Fact]
    [Trait("Req", "SEC-04")]
    public void Counts_kept_for_addresses_have_a_limit()
    {
        var counts = Enumerable.Range(0, 200_000).Select(i => AddressLimits.Count($"20010DB8{i:X8}")).ToList();
        Assert.All(counts, c => Assert.InRange(c, 0, AddressLimits.Counts - 1));
        Assert.True(counts.Distinct().Count() > AddressLimits.Counts / 2);
        Assert.Equal(AddressLimits.Count("203.0.113.5"), AddressLimits.Count("203.0.113.5"));
    }

    // A new bundle that cannot be read, for want of memory as well, must not stop the instance that still prices.
    [Fact]
    [Trait("Req", "ENG-08")]
    public async Task Failing_to_read_new_data_never_stops_the_refresh()
    {
        var database = Npgsql.NpgsqlDataSource.Create("Host=localhost");
        await database.DisposeAsync();
        using var snapshots = new Snapshots(database, TimeProvider.System);
        snapshots.Use(new BreakingB.Engine.Snapshot());
        using var refresh = new SnapshotRefresh(snapshots, new LoadPermissions(database), api.Services.GetRequiredService<IConfiguration>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<SnapshotRefresh>.Instance);
        await refresh.StartAsync(Http.Cancel);
        await Task.Delay(300, Http.Cancel);
        Assert.False(refresh.ExecuteTask!.IsCompleted);
        Assert.NotNull(snapshots.Current);
        await refresh.StopAsync(Http.Cancel);
    }

    [Theory]
    [Trait("Req", "MCP-03")]
    [Trait("Req", "AI-04")]
    [InlineData("https://breaking-b.example.com/mcp", "https://breaking-b.example.com")]
    [InlineData("http://breaking-b.example.com/mcp", "http://forged.example.net")]
    [InlineData(null, "http://forged.example.net")]
    public void Links_name_the_configured_https_address_and_not_the_requests_host(string? resource, string expected)
    {
        // An approval link or sign-in challenge sent to a forged Host would point a person at another site; only an
        // unset or non-https Mcp:Resource, which Production refuses to start with, falls back to the request.
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Mcp:Resource"] = resource }).Build();
        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("forged.example.net");
        Assert.Equal(expected, BreakingB.Mcp.PublicAddress.Origin(context, configuration));
    }

    private sealed class ProductionFactory(string? signIn = DevelopmentSignIn.Name, string? resource = null, string? database = null, int? perAddress = null, string? webRoot = null) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            if (webRoot is not null)
            {
                builder.UseWebRoot(webRoot);
            }

            builder.UseSetting("Database:Authentication", database);
            builder.UseSetting("Database:PasswordFile", database is null ? null : "/run/breakingb/db-password");
            builder.UseSetting("Authentication:Mode", signIn);
            builder.UseSetting("Mcp:Resource", resource);
            builder.UseSetting("RateLimits:AddressPerMinute", (perAddress ?? 1200).ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.UseSetting("ConnectionStrings:Database", "Host=localhost");
        }
    }
}

/// <summary>Without development sign-in and before Entra, nobody is signed in.</summary>
public sealed class SignedOutTests(SignedOutTests.Factory api) : IClassFixture<SignedOutTests.Factory>
{
    [Theory]
    [Trait("Req", "IAM-03")]
    [Trait("Req", "API-04")]
    [InlineData("/api/v1/glossary")]
    [InlineData("/api/v1/sources/00000000-0000-7000-8000-000000000101/file")]
    [InlineData("/api/about")]
    [InlineData("/api/about/license")]
    [InlineData("/api/about/notice")]
    public async Task Every_api_path_needs_sign_in(string path)
    {
        var response = await api.CreateClient().Get(path);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    [Trait("Req", "MCP-03")]
    public async Task Mcp_needs_sign_in()
    {
        using var content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/mcp", UriKind.Relative)) { Content = content };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        var response = await api.CreateClient().SendAsync(request, Http.Cancel);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(
            $"Bearer resource_metadata=\"{Host}/.well-known/oauth-protected-resource\"",
            Assert.Single(response.Headers.WwwAuthenticate).ToString());
    }

    [Theory]
    [Trait("Req", "MCP-03")]
    [Trait("Req", "K8S-01")]
    [InlineData("/.well-known/oauth-protected-resource")]
    [InlineData("/.well-known/oauth-protected-resource/mcp")]
    public async Task Mcp_metadata_names_the_resource_its_tenant_and_scope(string path)
    {
        // With a public https address, every answer tells browsers to use HTTPS only, for a year (SEC-07).
        Assert.Equal("max-age=31536000", Assert.Single((await api.CreateClient().Get(path)).Headers.GetValues("Strict-Transport-Security")));
        var response = await api.CreateClient().Get(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var metadata = await response.JsonAsync();
        Assert.Equal($"{Host}/mcp", metadata.GetProperty("resource").GetString());
        Assert.Equal([$"https://login.microsoftonline.com/{Tenant}/v2.0"], metadata.GetProperty("authorization_servers").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal([$"{Host}/mcp/mcp.access"], metadata.GetProperty("scopes_supported").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["header"], metadata.GetProperty("bearer_methods_supported").EnumerateArray().Select(e => e.GetString()));
    }

    /// <summary>A placeholder tenant and a documentation host, as a deployment would set them.</summary>
    private const string Tenant = "00000000-0000-0000-0000-000000000000";

    private const string Host = "https://breaking-b.example.com";

    public sealed class Factory : ApiFactory
    {
        protected override string? SignIn => null;

        protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
        {
            ["Mcp:Resource"] = Host,
            ["Mcp:TenantId"] = Tenant,
        };
    }
}

/// <summary>A new deployment, before anything is published (ENG-08, ING-23).</summary>
public sealed class EmptyDatabaseTests(EmptyDatabaseTests.Factory api) : IClassFixture<EmptyDatabaseTests.Factory>
{
    [Fact]
    [Trait("Req", "ENG-08")]
    [Trait("Req", "ING-23")]
    public async Task Ready_once_the_empty_database_is_read_so_data_can_be_loaded()
    {
        var client = api.As("first-user");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.Get("/health/ready")).StatusCode);

        // Until then nobody is told that data is missing: Status says it is not read, and the load bar asks again when files
        // are in use. A new installation has none, so its setup does not wait (ADM-06, ADM-10).
        var admin = api.As("first-admin", "Admin");
        Assert.False((await (await admin.Get("/api/v1/admin/status")).JsonAsync()).GetProperty("dataRead").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await admin.Get("/api/v1/admin/setup/progress")).StatusCode);
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await Dapper.SqlMapper.ExecuteAsync(
                connection,
                """
                INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, service_dates, publisher_date, published_at)
                VALUES ('hcpcs', 'In use', 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/used.zip', 'published', '[2026-01-01,2027-01-01)', '2025-11-02', now())
                """);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await admin.Get("/api/v1/admin/setup/progress")).StatusCode);
            await Dapper.SqlMapper.ExecuteAsync(connection, "DELETE FROM release.release WHERE name = 'In use'");
        }

        Assert.False(await api.Services.GetRequiredService<Snapshots>().RefreshAsync(Http.Cancel));
        Assert.Equal(HttpStatusCode.OK, (await client.Get("/health/ready")).StatusCode);
        Assert.True((await (await admin.Get("/api/v1/admin/status")).JsonAsync()).GetProperty("dataRead").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await admin.Get("/api/v1/admin/setup/progress")).StatusCode);
        Assert.Empty((await (await client.Get("/api/v1/datasets")).JsonAsync()).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await client.Get("/api/v1/catalog")).StatusCode);

        var price = await client.Post("/api/v1/price", new { lines = new[] { new { id = "1", code = TestWorld.Cane, dateOfService = "2026-05-01" } } });
        // Nothing to retry for: the answer is unpriced, with the loads the catalog offers as next steps.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, price.StatusCode);
        Assert.False(price.Headers.Contains("Retry-After"));
        var unpriced = await price.JsonAsync();
        Assert.Equal("no_data_for_date", unpriced.GetProperty("reason").GetString());
        var step = unpriced.GetProperty("nextSteps")[0];
        Assert.Equal("load", step.GetProperty("action").GetString());
        Assert.Equal(api.Listed, Assert.Single(step.GetProperty("request").GetProperty("body").GetProperty("releaseIds").EnumerateArray()).GetGuid());
    }

    public sealed class Factory : ApiFactory
    {
        protected override bool Priced => false;

        /// <summary>A code set release the catalog lists, not yet loaded.</summary>
        public Guid Listed { get; private set; }

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await using var connection = await Database.Source.OpenConnectionAsync();
            Listed = await Dapper.SqlMapper.ExecuteScalarAsync<Guid>(
                connection,
                """
                INSERT INTO release.dataset (id, title, loadable, may_retrieve, checked_at) VALUES ('hcpcs', 'HCPCS codes', true, true, now());
                INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
                VALUES ('https://www.cms.gov/a', '2026-12-01', 'test', true, true, true, true, false);
                INSERT INTO release.release (dataset_id, name, year, month, landing_url, link)
                VALUES ('hcpcs', 'Listed codes', 2026, 1, 'https://www.cms.gov/a', 'https://www.cms.gov/codes.zip') RETURNING id;
                """);
        }
    }
}

/// <summary>On Kestrel, the server the image runs, so limits the test server does not apply are tested as deployed.</summary>
public sealed class KestrelTests(KestrelTests.Factory api) : IClassFixture<KestrelTests.Factory>
{
    private readonly HttpClient _client = api.As("chunked-sender");

    [Theory]
    [Trait("Req", "API-03")]
    [Trait("Req", "MCP-01")]
    [InlineData("/api/v1/price", """{"lines":[{"id":" """)]
    [InlineData("/mcp", """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"price","arguments":{"lines":[{"id":" """)]
    public async Task A_body_without_its_length_is_cut_off_at_the_limit(string path, string start)
    {
        // A JSON string longer than the limit, sent in chunks with no declared length.
        var body = new MemoryStream([.. System.Text.Encoding.UTF8.GetBytes(start.TrimEnd()), .. Enumerable.Repeat((byte)'x', (int)RequestLimits.MaxBody), .. "\"}]}}}"u8]);
        using var content = new StreamContent(body);
        content.Headers.ContentType = new("application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = content };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.TransferEncodingChunked = true;
        var response = await _client.SendAsync(request, Http.Cancel);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    public sealed class Factory : ApiFactory
    {
        public Factory() => UseKestrel(0);
    }
}

/// <summary>The web app's page and its Content Security Policy (SEC-07), with a stand-in page as the build.</summary>
public sealed class PageTests(PageTests.Factory api) : IClassFixture<PageTests.Factory>
{
    [Theory]
    [Trait("Req", "SEC-07")]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/glossary")]
    public async Task The_page_carries_a_new_nonce_and_its_policy_each_time(string path)
    {
        var first = await api.CreateClient().Get(path);
        var second = await api.CreateClient().Get(path);
        var nonces = new List<string>();
        foreach (var response in new[] { first, second })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
            Assert.True(response.Headers.CacheControl?.NoCache);
            var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
            var nonce = System.Text.RegularExpressions.Regex.Match(policy, "script-src 'self' 'nonce-([^']+)'").Groups[1].Value;
            Assert.Contains($"style-src 'self' 'nonce-{nonce}'", policy, StringComparison.Ordinal);
            Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
            Assert.Contains("object-src 'none'", policy, StringComparison.Ordinal);
            Assert.DoesNotContain("unsafe", policy, StringComparison.Ordinal);
            var html = await response.Content.ReadAsStringAsync(Http.Cancel);
            Assert.Contains($"ngCspNonce=\"{nonce}\"", html, StringComparison.Ordinal);
            Assert.DoesNotContain(WebApp.NoncePlaceholder, html, StringComparison.Ordinal);
            nonces.Add(nonce);
        }

        Assert.NotEqual(nonces[0], nonces[1]);
    }

    [Theory]
    [Trait("Req", "SEC-07")]
    [InlineData("/api/v1/glossary")]
    [InlineData("/openapi/v1.json")]
    [InlineData("/app.js")]
    public async Task Everything_else_loads_nothing_and_is_never_framed(string path)
    {
        var response = await api.As("someone").Get(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(WebApp.LockedDown, Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
    }

    public sealed class Factory : ApiFactory
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("breakingb-web-");

        public Factory()
        {
            File.WriteAllText(Path.Combine(_root.FullName, "index.html"), $"<!doctype html><html><body><app-root ngCspNonce=\"{WebApp.NoncePlaceholder}\"></app-root></body></html>");
            File.WriteAllText(Path.Combine(_root.FullName, "app.js"), "console.log('app');");
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            _root.Delete(recursive: true);
            GC.SuppressFinalize(this);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseWebRoot(_root.FullName);
        }
    }
}
