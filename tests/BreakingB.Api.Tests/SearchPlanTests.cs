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

        // Synthetic uploaded CPT descriptions: two editions of 9,999 codes in the Level I shape, built here from digits
        // and a letter no AMA format uses, each with a long, a medium and a short description; one in 200 is a walker.
        await connection.ExecuteAsync("""
            WITH acceptance AS (
              INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (repeat('1', 64), 'https://www.cms.gov/l', 'admin') RETURNING id),
            upload AS (
              INSERT INTO ops.cpt_upload (acceptance_id, file_name, sha256, edition_year, descriptions, uploaded_by)
              SELECT id, 'synthetic-' || y || '.csv', repeat(y::text, 64), 2020 + y, 29997, 'admin' FROM acceptance, generate_series(5, 6) y RETURNING id)
            INSERT INTO search.cpt_description (upload_id, code, type, body)
              SELECT upload.id, lpad(i::text, 4, '0') || 'Z', t.type,
                CASE WHEN i % 200 = 7 THEN 'Synthetic folding walker ' || i ELSE 'Synthetic item ' || left(md5('c' || i), 8) END
                  || CASE t.type WHEN 'long' THEN ' with ' || left(md5('d' || i), 7) || ', model ' || i WHEN 'medium' THEN ' model ' || i ELSE '' END
              FROM upload, generate_series(1, 9999) i, (VALUES ('long'), ('medium'), ('short')) t(type);
            """);

        // An upload's rows wait in the text indexes' pending lists, which keep a large upload fast, until autovacuum, which
        // an insert of this size starts, merges them; until then a search may read every row. The plans here are those
        // after it.
        await connection.ExecuteAsync("VACUUM ANALYZE search.cpt_description");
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

    [Theory]
    [Trait("Req", "CPT-03")]
    [InlineData("exact")]
    [InlineData("prefix")]
    [InlineData("folding walker")]
    [InlineData("walkr")]
    public async Task Uploaded_description_search_reads_indexes(string q)
    {
        // A code in the Level I shape, built here: four digits and a letter no AMA format uses (synthetic).
        q = q switch { "exact" => "0123" + "Z", "prefix" => "012", _ => q };
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        var plan = string.Join('\n', await connection.QueryAsync<string>(
            "EXPLAIN (ANALYZE) " + SearchService.UploadedSql, SearchService.Parameters(q, new DateOnly(2026, 5, 1))));
        Assert.False(plan.Contains("Seq Scan on cpt_description", StringComparison.Ordinal), plan);
        Assert.Contains("cpt_description", plan, StringComparison.Ordinal);
    }
}
