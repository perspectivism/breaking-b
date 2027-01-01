using System.Text.Json;
using BreakingB.Bulk.Data;
using BreakingB.Database.Tests;
using Dapper;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Pricing reads a job's claims a page at a time. The page of a file just uploaded, which the table's statistics do not
/// know yet, reads that page's lines and not the whole file's (DB-03, BULK-04; docs/architecture/database.md#queries-and-indexes).
/// The rows are synthetic.
/// </summary>
[Trait("Req", "DB-03")]
[Trait("Req", "BULK-04")]
public sealed class JobPlanTests : IAsyncLifetime
{
    private TestDatabase _database = null!;
    private Guid _job;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await TestDatabase.CreateMigratedAsync();
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);

        // Synthetic: earlier jobs, counted in the statistics, then one of 2,000 claims of three lines that is not. One claim in
        // 20 has a flagged line.
        await connection.ExecuteAsync("ALTER TABLE job.job_input SET (autovacuum_enabled = false)");
        foreach (var analyzed in new[] { true, false })
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO job.job (owner, format, state, created_at, expires_at, upload_key)
                  SELECT @owner, 'csv', 'complete', now(), now() + interval '1 day', decode(repeat('00', 32), 'hex') FROM generate_series(1, @jobs);
                INSERT INTO job.job_input (job_id, claim, line, fields, flag)
                  SELECT id, c, l, '{}', CASE WHEN c % 20 = 0 AND l = 2 THEN '{}'::jsonb END
                  FROM job.job, generate_series(1, 2000) c, generate_series(1, 3) l WHERE owner = @owner;
                """,
                new { owner = analyzed ? "earlier" : "fresh", jobs = analyzed ? 5 : 1 });
            if (analyzed)
            {
                await connection.ExecuteAsync("VACUUM ANALYZE job.job_input");
            }
        }

        _job = await connection.QuerySingleAsync<Guid>("SELECT id FROM job.job WHERE owner = 'fresh'");
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Theory]
    [InlineData(false, 300)]
    [InlineData(true, 300)]
    public async Task A_page_of_a_file_just_uploaded_reads_only_its_lines(bool flaggedOnly, int lines)
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        var parameters = new { job = _job, afterClaim = 500, claims = flaggedOnly ? 10 : 100 };
        var plan = await connection.QuerySingleAsync<string>("EXPLAIN (ANALYZE, FORMAT JSON) " + JobStore.InputsSql(flaggedOnly), parameters);

        // The most rows any step of the plan reads, over all the times it runs, those it throws away included.
        using var document = JsonDocument.Parse(plan);
        var most = Steps(document.RootElement[0].GetProperty("Plan")).Max(s =>
            (Number(s, "Actual Rows") + Number(s, "Rows Removed by Filter") + Number(s, "Rows Removed by Join Filter")) * Number(s, "Actual Loops"));
        Assert.True(most <= 3 * lines, $"{most} rows read:\n{plan}");

        var read = await JobStore.InputsAsync(connection, _job, 500, parameters.claims, flaggedOnly);
        var claims = read.Select(r => r.Claim).Distinct().ToList();
        Assert.Equal(flaggedOnly ? Enumerable.Range(1, 10).Select(i => 500 + (20 * i)) : Enumerable.Range(501, 100), claims);
        Assert.Equal(claims.Count * 3, read.Count);
    }

    private static IEnumerable<JsonElement> Steps(JsonElement step) =>
        step.TryGetProperty("Plans", out var inner) ? inner.EnumerateArray().SelectMany(Steps).Prepend(step) : [step];

    private static double Number(JsonElement step, string name) => step.TryGetProperty(name, out var value) ? value.GetDouble() : 0;
}
