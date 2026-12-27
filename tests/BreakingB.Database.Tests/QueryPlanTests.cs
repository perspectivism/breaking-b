using Dapper;
using Xunit;

namespace BreakingB.Database.Tests;

/// <summary>Reading one release of many must not read them all.</summary>
[Trait("Req", "DB-03")]
public sealed class QueryPlanTests : IAsyncLifetime
{
    private TestDatabase _database = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await TestDatabase.CreateMigratedAsync();
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);

        // Synthetic: 20 releases of 400 rows each.
        await connection.ExecuteAsync("""
            INSERT INTO release.dataset (id, title) VALUES ('synthetic', 'Synthetic');
            INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
              VALUES ('x', '2026-12-08', 'x', true, true, true, true, false);
            INSERT INTO release.release (dataset_id, name, year, landing_url, link) SELECT 'synthetic', i::text, 2026, 'x', 'x' FROM generate_series(1, 20) i;
            INSERT INTO release.artifact (release_id, file_name, landing_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
              SELECT r.id, 'x', 'x', repeat('0', 64), 1, 'import', t.id, now() FROM release.release r, release.terms t;
            INSERT INTO ref.rate_ambulance (release_id, service_dates, contractor, locality, code, relative_value, practice_cost_index, base_rate, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', 'x', i::text, 'TEST-0001', 1, 1, 1, '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.drug_not_payable (release_id, service_dates, code, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', 'TEST-' || i, '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.rate_drug (release_id, service_dates, code, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', 'TEST-' || i, '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.zip_locality (release_id, service_dates, zip, state, contractor, locality, area, extension, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', i::text, 'XX', 'x', 'x', 'rural', 'unused', '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, added, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', 'E' || lpad(i::text, 4, '0'), '2026-01-01', '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.hcpcs_modifier (release_id, service_dates, modifier, added, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', chr(65 + i / 26) || chr(65 + i % 26), '2026-01-01', '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.dmepos_area_zip (release_id, service_dates, state, zip, area, area_name, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', 'XX', lpad(i::text, 5, 'Z'), 'x', 'x', '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.dmepos_rural_zip (release_id, service_dates, state, zip, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', 'XX', lpad(i::text, 5, 'Z'), '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.rate_dme (release_id, service_dates, code, modifier, modifier_2, state, category, rural, gap_fill, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', 'E' || lpad(i::text, 4, '0'), '', '', 'XX', 'IN', 'no', 'no', '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.rate_dme_area (release_id, service_dates, code, modifier, modifier_2, modifier_3, area, fee, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', 'E' || lpad(i::text, 4, '0'), '', '', '', 'x', 1, '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.rate_dme_mail_order (release_id, service_dates, code, modifier, modifier_2, modifier_3, fee, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', 'E' || lpad(i::text, 4, '0'), '', '', '', 1, '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.rate_dme_nutrition (release_id, service_dates, code, modifier, modifier_2, state, fee, rural, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', 'E' || lpad(i::text, 4, '0'), '', '', 'XX', 1, 'no', '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.hpsa_zip (release_id, service_dates, state, zip, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', 'XX', lpad(i::text, 5, 'Z'), '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            INSERT INTO ref.zip_plus_four (release_id, service_dates, state, zip, plus_four, contractor, locality, area, not_applicable, artifact_id, source_member, source_row)
              SELECT release_id, '[2026-01-01,2027-01-01)', 'XX', 'ZIPCD', lpad(i::text, 4, '0'), 'x', 'x', 'rural', '{}', id, 'x', i FROM release.artifact, generate_series(1, 400) i;
            ANALYZE;
            """);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Theory]
    [InlineData("SELECT * FROM ref.dmepos_area_zip WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.dmepos_rural_zip WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.drug_not_payable WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.hcpcs_code WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.hcpcs_modifier WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.hpsa_zip WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.rate_ambulance WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.rate_dme WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.rate_dme_area WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.rate_dme_mail_order WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.rate_dme_nutrition WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.rate_drug WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.zip_locality WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.zip_plus_four WHERE release_id = $release")]
    [InlineData("SELECT * FROM ref.rate_drug WHERE release_id = $release AND code = 'TEST-7' AND service_dates @> '2026-12-08'::date")]
    [InlineData("SELECT * FROM ref.zip_locality WHERE release_id = $release AND zip = '7' AND service_dates @> '2026-12-08'::date")]
    public async Task One_release_is_read_by_index(string query)
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        var release = await connection.QuerySingleAsync<Guid>("SELECT id FROM release.release ORDER BY id LIMIT 1");
        var plan = string.Join('\n', await connection.QueryAsync<string>("EXPLAIN (ANALYZE) " + query.Replace("$release", $"'{release}'", StringComparison.Ordinal)));
        Assert.DoesNotContain("Seq Scan", plan, StringComparison.Ordinal);
    }
}
