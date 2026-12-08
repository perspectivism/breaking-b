using Dapper;
using Npgsql;
using Xunit;

namespace BreakingB.Database.Tests;

public sealed class SchemaTests : IAsyncLifetime
{
    private TestDatabase _database = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _database = await TestDatabase.CreateMigratedAsync();

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    [Trait("Req", "DB-01")]
    public async Task Every_schema_area_exists()
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        var schemas = await connection.QueryAsync<string>("SELECT schema_name FROM information_schema.schemata");
        Assert.Superset(new HashSet<string> { "job", "ops", "ref", "release", "search", "staging" }, schemas.ToHashSet());
    }

    [Theory]
    [Trait("Req", "DB-06")]
    [InlineData("app_reader", "SELECT 1 FROM release.release", true)]
    [InlineData("app_reader", "INSERT INTO release.dataset VALUES ('x', 'x')", false)]
    [InlineData("people_reader", "SELECT 1 FROM release.release", true)]
    [InlineData("people_reader", "DELETE FROM release.dataset", false)]
    [InlineData("people_reader", "CREATE TABLE job.x (id int)", false)]
    [InlineData("jobs_writer", "SELECT 1 FROM release.release", false)]
    [InlineData("ops_writer", "SELECT 1 FROM release.release", false)]
    [InlineData("ops_writer", "INSERT INTO release.dataset VALUES ('x', 'x')", false)]
    [InlineData("ledger_writer", "SELECT 1 FROM release.release", false)]
    [InlineData("ingestion_writer", "INSERT INTO release.dataset VALUES ('x', 'x')", true)]
    [InlineData("ingestion_writer", "CREATE TABLE staging.x (id int)", true)]
    [InlineData("ingestion_writer", "CREATE TABLE ref.x (id int)", false)]
    [InlineData("ingestion_writer", "DELETE FROM release.release_event", false)]
    [InlineData("ingestion_writer", "UPDATE release.bundle SET cause = ''", false)]
    [InlineData("ingestion_writer", "DELETE FROM release.release", false)]
    public async Task Roles_do_only_what_they_need(string role, string sql, bool allowed)
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        await connection.ExecuteAsync($"SET ROLE {role}");
        if (allowed)
        {
            await connection.ExecuteAsync(sql);
        }
        else
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(sql));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }
    }

    [Theory]
    [Trait("Req", "ING-06")]
    [InlineData("status, held_stage, held_reason", "'held', 'parsed', 'unmatched layout'", true)]
    [InlineData("status", "'held'", false)]
    [InlineData("status, held_stage, held_reason", "'parsed', 'parsed', 'x'", false)]
    [InlineData("status", "'published'", false)]
    [InlineData("status, published_at, service_dates", "'published', now(), '[2026-10-01,2027-01-01)'", true)]
    [InlineData("status", "'unknown'", false)]
    public async Task Release_states_are_consistent(string columns, string values, bool allowed)
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        await connection.ExecuteAsync("INSERT INTO release.dataset VALUES ('synthetic', 'Synthetic')");
        Task Insert() => connection.ExecuteAsync(
            $"INSERT INTO release.release (dataset_id, name, {columns}) VALUES ('synthetic', 'r', {values})");
        if (allowed)
        {
            await Insert();
        }
        else
        {
            var error = await Assert.ThrowsAsync<PostgresException>(Insert);
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        }
    }
}
