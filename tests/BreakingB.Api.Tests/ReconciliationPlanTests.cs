using BreakingB.Bulk.Data;
using BreakingB.Database.Tests;
using Dapper;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// A page of a payment reconciliation report filtered by a rare status, kind or code reads its index, never every row of the
/// job (DB-03, RCN-05; docs/architecture/database.md#queries-and-indexes). The rows are synthetic.
/// </summary>
[Trait("Req", "DB-03")]
[Trait("Req", "RCN-05")]
public sealed class ReconciliationPlanTests : IAsyncLifetime
{
    private TestDatabase _database = null!;
    private Guid _job;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await TestDatabase.CreateMigratedAsync();
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);

        // Synthetic: three complete jobs, each with a report of 20,000 rows; 1 row in 100 has its own status, kind and code.
        await connection.ExecuteAsync("""
            INSERT INTO job.job (owner, format, state, created_at, expires_at, upload_key)
              SELECT 'synthetic', '837p', 'complete', now(), now() + interval '1 day', decode(repeat('00', 32), 'hex') FROM generate_series(1, 3);
            INSERT INTO job.reconciliation (job_id, state, queued_at) SELECT id, 'complete', now() FROM job.job;
            INSERT INTO job.reconciliation_line (job_id, row_number, code, kind, status, result)
              SELECT id, i, CASE WHEN i % 100 = 2 THEN 'E0100' ELSE 'J0739' END, CASE WHEN i % 100 = 0 THEN 'remittance' ELSE 'matched' END,
                CASE WHEN i % 100 = 1 THEN 'potential_underpayment' ELSE 'matches_estimate' END, '{}'
              FROM job.job, generate_series(1, 20000) i;
            """);
        await connection.ExecuteAsync("VACUUM ANALYZE job.reconciliation_line");
        _job = await connection.QueryFirstAsync<Guid>("SELECT id FROM job.job ORDER BY id");
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    // Whether exports serve Level I content changes the filter (CPT-10), never the index it reads.
    [Theory]
    [InlineData("potential_underpayment", null, null, "reconciliation_line_status", true)]
    [InlineData("potential_underpayment", null, null, "reconciliation_line_status", false)]
    [InlineData(null, "remittance", null, "reconciliation_line_kind", true)]
    [InlineData(null, "remittance", null, "reconciliation_line_kind", false)]
    [InlineData(null, null, "E0100", "reconciliation_line_code", true)]
    [InlineData(null, null, "E0100", "reconciliation_line_code", false)]
    public async Task A_page_filtered_by_a_rare_status_kind_or_code_reads_its_index(string? status, string? kind, string? code, string index, bool levelOne)
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        var plan = string.Join('\n', await connection.QueryAsync<string>(
            "EXPLAIN (ANALYZE) " + ReconciliationStore.LinesSql, new { job = _job, after = 0, count = 100, status, kind, code, levelOne }));
        Assert.True(plan.Contains(index, StringComparison.Ordinal), plan);
        Assert.DoesNotContain("Seq Scan", plan, StringComparison.Ordinal);
    }
}
