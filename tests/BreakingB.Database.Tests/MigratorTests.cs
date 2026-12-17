using Dapper;
using DbUp.Engine;
using Npgsql;
using Xunit;

namespace BreakingB.Database.Tests;

[Trait("Req", "DB-05")]
public sealed class MigratorTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromMinutes(1);
    private static readonly SqlScript One = new("0001_a.sql", "CREATE TABLE a (id int); INSERT INTO a SELECT generate_series(1, 1000);");
    private static readonly SqlScript Three = new("0003_c.sql", "CREATE TABLE c (id int);");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Applies_each_embedded_script_once()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await Migrator.MigrateAsync(database.ConnectionString, Wait, Cancel);
        Assert.Equal(Migrator.EmbeddedScripts.Count, await CountAppliedAsync(database));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_runners_at_once_apply_each_script_once(bool upgrade)
    {

        SqlScript[] scripts = [One, new("0002_b.notx.sql", "CREATE INDEX CONCURRENTLY IF NOT EXISTS a_id ON a (id)"), Three];
        await using var database = await TestDatabase.CreateAsync();
        if (upgrade)
        {
            await Migrator.MigrateAsync(database.ConnectionString, scripts[..1], Wait, Cancel);
        }

        await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            Task.Run(() => Migrator.MigrateAsync(database.ConnectionString, scripts, Wait, Cancel), Cancel)));

        Assert.Equal(3, await CountAppliedAsync(database));
        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        Assert.Equal(1000, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM a"));
        Assert.True(await connection.ExecuteScalarAsync<bool>("SELECT indisvalid FROM pg_index WHERE indexrelid = 'a_id'::regclass"));
    }

    [Fact]
    public async Task A_failed_script_leaves_nothing_and_stops_the_rest()
    {
        SqlScript broken = new("0002_bad.sql", "CREATE TABLE half (id int); SELECT 1 / 0;");
        await using var database = await TestDatabase.CreateAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Migrator.MigrateAsync(database.ConnectionString, [One, broken, Three], Wait, Cancel));

        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        Assert.Equal(["a"], await connection.QueryAsync<string>(
            "SELECT table_name FROM information_schema.tables WHERE table_name IN ('a', 'half', 'c')"));

        // The lock was let go with the failure.
        await Migrator.MigrateAsync(database.ConnectionString, [One, Three], TimeSpan.FromSeconds(5), Cancel);
    }

    [Fact]
    public async Task Waiting_for_the_lock_is_limited()
    {
        await using var database = await TestDatabase.CreateAsync();
        SqlScript slow = new("0001_slow.sql", "SELECT pg_sleep(4)");
        var first = Task.Run(() => Migrator.MigrateAsync(database.ConnectionString, [slow], Wait, Cancel), Cancel);
        await Task.Delay(TimeSpan.FromSeconds(1.5), Cancel);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            Migrator.MigrateAsync(database.ConnectionString, [slow], TimeSpan.FromSeconds(1), Cancel));
        await first;
    }

    // Migration 0048: a rate kept before it, with a self-pay price as its kind of amount, loses that kind instead of failing
    // the new check, and every rate kept before it expires, so the next lookup checks the page again (AI-04, ENG-13).
    [Fact]
    [Trait("Req", "AI-04")]
    public async Task Rates_kept_before_the_page_check_expire_and_a_self_pay_price_stops_being_a_rate()
    {
        await using var database = await TestDatabase.CreateAsync();
        var scripts = Migrator.EmbeddedScripts.ToList();
        var before = scripts.FindIndex(s => s.Name.Contains("0048_", StringComparison.Ordinal));
        await Migrator.MigrateAsync(database.ConnectionString, scripts[..before], Wait, Cancel);
        await using (var connection = await database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO search.fetched_page (id, url, publisher_kind, publisher, content_type, sha256, byte_length, level_one, retrieved_at)
                VALUES ('00000000-0000-7000-8000-000000000001', 'https://example.com/fees', 'other', 'example.com', 'text/html', repeat('a', 64), 1, 'absent', now());
                INSERT INTO search.lookup_finding (kind, owner, status, code, date_of_service, amount, amount_type, quote, page_id, prompt_version, created_at, expires_at)
                VALUES ('rate', 'someone', 'unverified', 'E0100', '2026-08-01', 25, 'selfPayPrice', 'E0100 $25.00', '00000000-0000-7000-8000-000000000001', 'v1', now() - interval '1 day', now() + interval '1 day'),
                       ('rate', 'someone', 'unverified', 'E0105', '2026-08-01', 30, 'feeSchedule', 'E0105 $30.00', '00000000-0000-7000-8000-000000000001', 'v1', now() - interval '1 day', now() + interval '1 day');
                """);
        }

        await Migrator.MigrateAsync(database.ConnectionString, scripts, Wait, Cancel);
        await using var after = await database.Source.OpenConnectionAsync(Cancel);
        Assert.Equal(
            [("E0100", null, true), ("E0105", "feeSchedule", true)],
            (await after.QueryAsync<(string, string?, bool)>("SELECT code, amount_type, expires_at <= now() FROM search.lookup_finding ORDER BY code")).ToList());
    }

    private static async Task<int> CountAppliedAsync(TestDatabase database)
    {
        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        return await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM schemaversions");
    }
}
