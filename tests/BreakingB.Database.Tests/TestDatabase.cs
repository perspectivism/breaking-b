using Dapper;
using Npgsql;

namespace BreakingB.Database.Tests;

/// <summary>A new, empty database on the server scripts/dev/with-test-db.sh started (TST-09).</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    // A migration takes many locks in one go. Test processes share one server, so at most this many migrate at a
    // time, or the server's lock table fills ("out of shared memory").
    private const int MigrationsAtOnce = 4;

    // The advisory lock key for those turns, held on the server's own database, never a test's.
    private const int MigrationGate = 7301;

    // Every test process shares one server. While the licensed tier loads full CMS files and the other suites run, a new
    // connection has taken longer than Npgsql's default 15 seconds to open, so tests wait longer before failing.
    private const int ConnectSeconds = 60;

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
        var server = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TEST_DATABASE_CONNECTION_STRING")
            ?? throw new InvalidOperationException("Run the tests with make test, which starts a database."))
        { Timeout = ConnectSeconds }.ConnectionString;
        var name = $"test_{Guid.NewGuid():N}";
        await using var source = NpgsqlDataSource.Create(server);
        await using var connection = await source.OpenConnectionAsync();
        await connection.ExecuteAsync($"CREATE DATABASE {name} TEMPLATE template0");
        return new TestDatabase(server, name);
    }

    public static async Task<TestDatabase> CreateMigratedAsync()
    {
        var database = await CreateAsync();
        await using var gate = NpgsqlDataSource.Create(database._server);
        await using var connection = await gate.OpenConnectionAsync();
        var turn = await TakeTurnAsync(connection);
        try
        {
            await Migrator.MigrateAsync(database.ConnectionString, TimeSpan.FromMinutes(1), CancellationToken.None);
        }
        finally
        {
            await connection.ExecuteAsync("SELECT pg_advisory_unlock(@MigrationGate, @turn)", new { MigrationGate, turn });
        }

        return database;
    }

    private static async Task<int> TakeTurnAsync(NpgsqlConnection connection)
    {
        while (true)
        {
            for (var turn = 0; turn < MigrationsAtOnce; turn++)
            {
                if (await connection.ExecuteScalarAsync<bool>("SELECT pg_try_advisory_lock(@MigrationGate, @turn)", new { MigrationGate, turn }))
                {
                    return turn;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Source.DisposeAsync();
        await using var source = NpgsqlDataSource.Create(_server);
        await using var connection = await source.OpenConnectionAsync();
        await connection.ExecuteAsync($"DROP DATABASE {_name} WITH (FORCE)");
    }
}
