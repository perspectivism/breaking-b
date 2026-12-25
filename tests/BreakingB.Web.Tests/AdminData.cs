using Dapper;
using Npgsql;

namespace BreakingB.Web.Tests;

/// <summary>
/// What the administration screens show in the browser tests and screenshots: a synthetic license text, a held release
/// of the ambulance fee schedule whose file changed its columns, a published one with a critical finding that waits for
/// an Admin (ADR 0060), and payment modifiers read from a version of chapter 12 in synthetic letter-first shapes
/// (ADR 0021). Nothing here is CMS content.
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
            INSERT INTO release.license_text (sha256, source_url, body, license, first_read_at, last_read_at)
            SELECT repeat(l.sha, 64), 'https://license.example.com/' || l.id, 'Synthetic terms for tests. They are not the publisher''s text.', l.id, '2026-12-01T00:00:00Z', '2026-12-01T00:00:00Z'
            FROM (VALUES ('contractor-fees-first-coast', '3'), ('ioce', '4')) AS l (id, sha) ON CONFLICT DO NOTHING;
            -- A check that failed counts as done whatever licenses a test accepts, so the held release keeps asking for an Admin.
            INSERT INTO release.dataset (id, title, loadable, may_retrieve, failed_runs) VALUES ('ambulance', 'Ambulance fee schedule', true, true, 1) ON CONFLICT DO NOTHING;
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
        await connection.ExecuteAsync(
            """
            WITH published AS (
              INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, service_dates, publisher_date, published_at)
              VALUES ('ambulance', '2028 Synthetic', 2028, 'https://www.cms.gov/a', 'https://www.cms.gov/synthetic-2028.zip', 'published',
                '[2028-01-01,2029-01-01)', '2026-11-02', '2026-11-03T00:00:00Z')
              RETURNING id),
            checks AS (
              INSERT INTO release.validation_result (release_id, check_name, passed, detail, severity)
              SELECT id, c.name, true, c.detail, c.severity FROM published, (VALUES
                ('rate_ambulance: rows', '0 rows added and 3 removed, of 5.', 'critical'),
                ('rate_ambulance: amounts', '1 of 8 amounts moved more than 25 percent.', 'warning'),
                ('rate_ambulance: extreme amounts', '0 of 8 amounts more than doubled or halved.', 'info')) AS c (name, detail, severity))
            INSERT INTO release.notice (kind, dataset_id, release_id, message, sent_at)
            SELECT 'findings', 'ambulance', id,
              '2028 Synthetic is in use, and far more of it changed than usual. Nothing is on hold: see the biggest changes on the Releases page, and roll it back only if they look wrong.', now()
            FROM published;
            """);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.document (id, title) VALUES ('claims-manual-12', 'Chapter 12') ON CONFLICT DO NOTHING;
            WITH terms AS (
              INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
              VALUES ('https://www.cms.gov/m', '2026-12-01', 'test', true, true, true, true, false) RETURNING id),
            version AS (
              INSERT INTO release.document_version (document_id, url, publisher_version, sha256, byte_length, retrieved_at, terms_id, list_version, level_one)
              SELECT 'claims-manual-12', 'https://www.cms.gov/synthetic-chapter-12.pdf', 'Rev. 1', repeat('e', 64), 10, now(), terms.id, 1, 'unknown' FROM terms
              WHERE NOT EXISTS (SELECT FROM release.document_version WHERE document_id = 'claims-manual-12') RETURNING id)
            INSERT INTO release.payment_modifier_reading (version_id, role, modifiers, words, section, page)
            SELECT version.id, r.role, r.modifiers, r.words, r.section, 7 FROM version, (VALUES
              ('no-adjustment', '{QA,QB}'::text[], 'Synthetic: no adjustment for modifiers -QA (a) and -QB (b)', '20.5'),
              ('unusual-services', '{QC}', 'Synthetic: billed with the "-QC" modifier', '40.2')) AS r (role, modifiers, words, section);
            """);
        return held;
    }
}
