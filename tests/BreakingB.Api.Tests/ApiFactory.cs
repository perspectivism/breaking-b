using System.Net.Http.Json;
using System.Text.Json;
using BreakingB.Bulk.Jobs;
using BreakingB.Database.Tests;
using BreakingB.Identity;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Npgsql;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>The API in process, on a new migrated database, signed in by development sign-in, pricing with <see cref="TestWorld"/>.</summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private TestDatabase? _database;

    public TestDatabase Database => _database!;

    protected virtual string? SignIn => DevelopmentSignIn.Name;

    protected virtual IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>();

    /// <summary>Whether the test world's snapshot is in memory from the start.</summary>
    protected virtual bool Priced => true;

    /// <summary>Whether an Admin has finished first-run setup (ADM-10), as every test but the setup tests needs.</summary>
    protected virtual bool SetUp => true;

    /// <summary>Whether bulk jobs can be made: they pin the bundle a test world snapshot names, 1 to 4.</summary>
    protected virtual bool Jobs => false;

    public virtual async ValueTask InitializeAsync()
    {
        _database = await TestDatabase.CreateMigratedAsync();
        if (SetUp)
        {
            await using var command = _database.Source.CreateCommand(
                """INSERT INTO ops.setting (key, value, updated_by) VALUES ('setup', '{"completedAt": "2026-01-02T00:00:00Z", "completedBy": "test-admin"}', 'test-admin')""");
            await command.ExecuteNonQueryAsync();
        }

        if (Jobs)
        {
            await using var command = _database.Source.CreateCommand("INSERT INTO release.bundle (cause) SELECT 'synthetic test world' FROM generate_series(1, 4)");
            await command.ExecuteNonQueryAsync();
        }

        if (Priced)
        {
            Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>A client acting as someone, with roles.</summary>
    public HttpClient As(string identity, params string[] roles)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(DevelopmentSignIn.IdentityHeader, identity);
        client.DefaultRequestHeaders.Add(DevelopmentSignIn.RolesHeader, string.Join(',', roles.Length == 0 ? [Roles.User] : roles));
        return client;
    }

    /// <summary>Prices every waiting job, then runs every waiting payment reconciliation, as a worker would, on the application's clock.</summary>
    public async Task RunJobsAsync()
    {
        var database = Services.GetRequiredService<NpgsqlDataSource>();
        var clock = Services.GetRequiredService<TimeProvider>();
        var runner = new JobRunner(database, Services.GetRequiredService<PricingService>(), clock, new LeaseOptions());
        var reconciler = new Reconciler(database, runner, clock, new LeaseOptions());
        while (await runner.RunOneAsync(TestContext.Current.CancellationToken) || await reconciler.RunOneAsync(TestContext.Current.CancellationToken))
        {
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Database", _database!.ConnectionString);
        builder.UseSetting("Pricing:Refresh", "false");
        builder.UseSetting("Authentication:Mode", SignIn);
        // A class's tests share one identity and one fixed minute (SCL-11), so on
        // a fast machine they could reach the per-minute limits by timing alone.
        // The tests of those limits set their own in Settings.
        builder.UseSetting("RateLimits:PersonPerMinute", "100000");
        builder.UseSetting("RateLimits:ApplicationPerMinute", "100000");
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }
    }
}

public static class Http
{
    public static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>For an MCP client: its first request may take longer than the default 5 seconds on a busy machine.</summary>
    public static McpClientOptions Mcp => new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan };

    public static Task<HttpResponseMessage> Post(this HttpClient client, string path, object body) =>
        client.PostAsJsonAsync(new Uri(path, UriKind.Relative), body, ApiFactory.Json, Cancel);

    public static Task<HttpResponseMessage> Get(this HttpClient client, string path) =>
        client.GetAsync(new Uri(path, UriKind.Relative), Cancel);

    /// <summary>The body as JSON. Every reason text in it must have its details filled in: none keeps a placeholder.</summary>
    public static async Task<JsonElement> JsonAsync(this HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Cancel);
        var unfilled = System.Text.RegularExpressions.Regex.Match(body, @"""(text|detail)"":""[^""]*\{[a-z]\w*\}");
        Assert.False(unfilled.Success, $"A reason text keeps a placeholder: {unfilled.Value}");
        return JsonSerializer.Deserialize<JsonElement>(body);
    }
}
