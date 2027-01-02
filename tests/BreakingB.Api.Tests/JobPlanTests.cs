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
        Assert.True(Most(plan) <= 3 * lines, $"{Most(plan)} rows read:\n{plan}");

        var read = await JobStore.InputsAsync(connection, _job, 500, parameters.claims, flaggedOnly);
        var claims = read.Select(r => r.Claim).Distinct().ToList();
        Assert.Equal(flaggedOnly ? Enumerable.Range(1, 10).Select(i => 500 + (20 * i)) : Enumerable.Range(501, 100), claims);
        Assert.Equal(claims.Count * 3, read.Count);
    }

    // Each patient has two claims, 1,000 apart: a page's earlier claims are found by the patient, not by reading the job (EDI-14).
    [Fact]
    public async Task The_earlier_claims_of_a_pages_patients_are_found_without_reading_the_file()
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        await connection.ExecuteAsync("ALTER TABLE job.job_claim SET (autovacuum_enabled = false)");
        foreach (var owner in new[] { "earlier", "fresh" })
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO job.job_claim (job_id, claim, service_at_billing, patient, provider)
                SELECT id, c, true, 1 + (c - 1) % 1000, 1 FROM job.job, generate_series(1, 2000) c WHERE owner = @owner
                """,
                new { owner });
            if (owner == "earlier")
            {
                await connection.ExecuteAsync("VACUUM ANALYZE job.job_claim");
            }
        }

        var plan = await connection.QuerySingleAsync<string>("EXPLAIN (ANALYZE, FORMAT JSON) " + JobStore.LinksSql, new { job = _job, afterClaim = 1500, lastClaim = 1600 });
        Assert.True(Most(plan) <= 900, $"{Most(plan)} rows read:\n{plan}");
        var links = await JobStore.LinksAsync(connection, _job, 1500, 1600);
        Assert.Equal(Enumerable.Range(1501, 100), links.Keys.Order());
    }

    // The most rows any step of the plan reads, over all the times it runs, those it throws away included.
    private static double Most(string plan)
    {
        using var document = JsonDocument.Parse(plan);
        return Steps(document.RootElement[0].GetProperty("Plan")).Max(s =>
            (Number(s, "Actual Rows") + Number(s, "Rows Removed by Filter") + Number(s, "Rows Removed by Join Filter")) * Number(s, "Actual Loops"));
    }

    private static IEnumerable<JsonElement> Steps(JsonElement step) =>
        step.TryGetProperty("Plans", out var inner) ? inner.EnumerateArray().SelectMany(Steps).Prepend(step) : [step];

    private static double Number(JsonElement step, string name) => step.TryGetProperty(name, out var value) ? value.GetDouble() : 0;
}
