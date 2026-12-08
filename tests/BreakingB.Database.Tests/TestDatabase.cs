using Dapper;
using Npgsql;

namespace BreakingB.Database.Tests;

/// <summary>A new, empty database on the server scripts/dev/with-test-db.sh started (TST-09).</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private readonly string _server;
    private readonly string _name;

    private TestDatabase(string server, string name)
    {
        _server = server;
        _name = name;
        ConnectionString = new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;
        Source = NpgsqlDataSource.Create(ConnectionString);
    }

    public string ConnectionString { get; }

    public NpgsqlDataSource Source { get; }

    public static async Task<TestDatabase> CreateAsync()
    {
        var server = Environment.GetEnvironmentVariable("TEST_DATABASE_CONNECTION_STRING")
            ?? throw new InvalidOperationException("Run the tests with make test, which starts a database.");
        var name = $"test_{Guid.NewGuid():N}";
        await using var source = NpgsqlDataSource.Create(server);
        await using var connection = await source.OpenConnectionAsync();
        await connection.ExecuteAsync($"CREATE DATABASE {name} TEMPLATE template0");
        return new TestDatabase(server, name);
    }

    public static async Task<TestDatabase> CreateMigratedAsync()
    {
        var database = await CreateAsync();
        await Migrator.MigrateAsync(database.ConnectionString, TimeSpan.FromMinutes(1), CancellationToken.None);
        return database;
    }

    public async ValueTask DisposeAsync()
    {
        await Source.DisposeAsync();
        await using var source = NpgsqlDataSource.Create(_server);
        await using var connection = await source.OpenConnectionAsync();
        await connection.ExecuteAsync($"DROP DATABASE {_name} WITH (FORCE)");
    }
}
