using BreakingB.Catalog;
using BreakingB.Database.Tests;
using Dapper;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Each kind of code search reads its index, within the serving release, and never every code (SRCH-01, SCL-10;
/// docs/architecture/database.md#queries-and-indexes). The codes and descriptions are synthetic.
/// </summary>
[Trait("Req", "SRCH-01")]
[Trait("Req", "SCL-10")]
public sealed class SearchPlanTests : IAsyncLifetime
{
    private TestDatabase _database = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await TestDatabase.CreateMigratedAsync();
        await TestCatalog.CodesAsync(_database.Source);
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);

        // Synthetic: the published release and nine others, 4,000 codes each. As in CMS's descriptions, a word is in
        // few codes: one code in 200 is a walker, the others have made-up words of their own.
        await connection.ExecuteAsync("""
            INSERT INTO release.release (dataset_id, name, year, landing_url, link)
              SELECT 'hcpcs', 'Synthetic ' || i, 2026, 'https://www.cms.gov/h', 'https://www.cms.gov/h.zip' FROM generate_series(1, 9) i;
            INSERT INTO release.artifact (release_id, file_name, landing_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
              SELECT id, 'h.zip', 'https://www.cms.gov/h', repeat('0', 64), 1, 'import', '00000000-0000-7000-8000-000000000010', now()
              FROM release.release WHERE name LIKE 'Synthetic %';
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
              SELECT a.release_id, '[2026-01-01,2027-01-01)', 'V' || lpad(i::text, 4, '0'),
                'Synthetic ' || w.word, 'Synthetic ' || w.word || ' with ' || left(md5('b' || i), 7) || ', model ' || i,
                '2000-01-01', '{}', a.id, 'h.txt', i
              FROM release.artifact a, generate_series(1, 4000) i,
                LATERAL (SELECT CASE WHEN i % 200 = 7 THEN 'folding walker' ELSE 'item ' || left(md5('a' || i), 6) END AS word) w
              WHERE a.release_id IN (SELECT id FROM release.release WHERE dataset_id = 'hcpcs');
            ANALYZE ref.hcpcs_code;
            """);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Theory]
    [InlineData("V0123")]
    [InlineData("V01")]
    [InlineData("folding walker")]
    [InlineData("walkr")]
    public async Task Code_search_reads_indexes(string q)
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        var plan = string.Join('\n', await connection.QueryAsync<string>(
            "EXPLAIN (ANALYZE) " + SearchService.Sql("ref.hcpcs_code", "code"), SearchService.Parameters(q, new DateOnly(2026, 5, 1))));
        Assert.DoesNotContain("Seq Scan on hcpcs_code", plan, StringComparison.Ordinal);
        Assert.Contains("hcpcs_code", plan, StringComparison.Ordinal);
    }
}
