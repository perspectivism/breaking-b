using Dapper;
using Npgsql;

namespace BreakingB.Web.Tests;

/// <summary>
/// What the administration screens show in the browser tests and screenshots: a synthetic license text, and a held
/// release of the ambulance fee schedule whose file changed its columns. Nothing here is CMS content.
/// </summary>
public static class AdminData
{
    public const string LicenseSha = "2222222222222222222222222222222222222222222222222222222222222222";

    public static async Task<Guid> SeedAsync(NpgsqlDataSource database)
    {
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO release.license_text (sha256, source_url, body, first_read_at, last_read_at)
            VALUES (@LicenseSha, 'https://license.example.com/synthetic', 'Synthetic license text for tests. It is not CMS''s text.', '2026-12-01T00:00:00Z', '2026-12-01T00:00:00Z')
            ON CONFLICT DO NOTHING;
            INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('ambulance', 'Ambulance fee schedule', true, true) ON CONFLICT DO NOTHING;
            """,
            new { LicenseSha });
        var held = await connection.QuerySingleAsync<Guid>(
            """
            INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
            VALUES ('ambulance', '2027 Synthetic', 2027, 'https://www.cms.gov/a', 'https://www.cms.gov/synthetic.zip', 'held', 'parsed', 'layout', 'The columns changed.')
            RETURNING id
            """);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.release_event (release_id, to_status, cause, actor) VALUES (@held, 'held', 'The columns changed.', 'ingestion');
            INSERT INTO release.validation_result (release_id, check_name, passed, detail) VALUES
              (@held, 'columns', false, 'One column is missing and one is new.'),
              (@held, 'file size', true, 'Within the expected range.');
            INSERT INTO release.layout_diff (release_id, diff) VALUES
              (@held, '{"missing": ["RVU_GROUND"], "unexpected": ["GROUND_RVU"], "samples": {"GROUND_RVU": ["1.00", "1.75", "2.25"]}, "types": {"RVU_GROUND": "number", "GROUND_RVU": "number"}}');
            """,
            new { held });
        return held;
    }
}
