using System.Net.Http.Json;
using System.Text.Json;
using BreakingB.Database.Tests;
using BreakingB.Identity;
using BreakingB.Pricing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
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

    public virtual async ValueTask InitializeAsync()
    {
        _database = await TestDatabase.CreateMigratedAsync();
        if (SetUp)
        {
            await using var command = _database.Source.CreateCommand(
                """INSERT INTO ops.setting (key, value, updated_by) VALUES ('setup', '{"completedAt": "2026-01-02T00:00:00Z", "completedBy": "test-admin"}', 'test-admin')""");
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

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Database", _database!.ConnectionString);
        builder.UseSetting("Pricing:Refresh", "false");
        builder.UseSetting("Authentication:Mode", SignIn);
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }
    }
}

public static class Http
{
    public static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public static Task<HttpResponseMessage> Post(this HttpClient client, string path, object body) =>
        client.PostAsJsonAsync(new Uri(path, UriKind.Relative), body, ApiFactory.Json, Cancel);

    public static Task<HttpResponseMessage> Get(this HttpClient client, string path) =>
        client.GetAsync(new Uri(path, UriKind.Relative), Cancel);

    public static async Task<JsonElement> JsonAsync(this HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);
}
