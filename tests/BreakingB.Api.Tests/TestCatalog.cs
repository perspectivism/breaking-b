using Dapper;
using Npgsql;

namespace BreakingB.Api.Tests;

/// <summary>Synthetic published reference data for the database-backed endpoints. The descriptions are made up.</summary>
public static class TestCatalog
{
    /// <summary>A published code set for 2026: E0100, E0135 and A0428, and the modifier NU, with synthetic descriptions.</summary>
    public static async Task CodesAsync(NpgsqlDataSource database)
    {
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title, checked_at) VALUES ('hcpcs', 'Synthetic hcpcs data', now());
            INSERT INTO release.terms (id, source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
            VALUES ('00000000-0000-7000-8000-000000000010', 'https://www.cms.gov/h', '2026-12-01', 'test', true, true, true, true, false);
            INSERT INTO release.release (id, dataset_id, name, year, landing_url, link, status, service_dates, published_at, first_observed_at)
            VALUES ('00000000-0000-7000-8000-000000000011', 'hcpcs', 'Synthetic', 2026, 'https://www.cms.gov/h', 'https://www.cms.gov/h.zip',
              'published', '[2026-01-01,2027-01-01)', now(), now());
            INSERT INTO release.artifact (id, release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
            VALUES ('00000000-0000-7000-8000-000000000012', '00000000-0000-7000-8000-000000000011', 'h.zip', 'https://www.cms.gov/h',
              'https://www.cms.gov/h.zip', repeat('b', 64), 10, 'download', '00000000-0000-7000-8000-000000000010', now());
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
            SELECT '00000000-0000-7000-8000-000000000011', '[2026-01-01,2027-01-01)', code, short, long, '2000-01-01', '{}', '00000000-0000-7000-8000-000000000012', 'h.txt', n
            FROM (VALUES ('E0100', 'Synthetic cane', 'Synthetic cane, any material', 1), ('E0135', 'Synthetic walker', 'Synthetic walker, folding', 2),
              ('A0428', 'Synthetic transport', 'Synthetic ground transport', 3)) v(code, short, long, n);
            INSERT INTO ref.hcpcs_modifier (release_id, service_dates, modifier, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
            VALUES ('00000000-0000-7000-8000-000000000011', '[2026-01-01,2027-01-01)', 'NU', 'Synthetic new equipment', 'Synthetic: new equipment', '2000-01-01', '{}',
              '00000000-0000-7000-8000-000000000012', 'h.txt', 4);
            """);
    }

    /// <summary>
    /// A published release of CMS's service groups with seven Level II codes in the groups CMS puts them in, added to the code
    /// set of <see cref="CodesAsync"/> with synthetic descriptions, and the caller's codes, built from their shape.
    /// </summary>
    public static async Task ServiceGroupsAsync(NpgsqlDataSource database, params (string Code, string Family)[] others)
    {
        (string Code, string Family)[] rows =
        [
            ("G0380", "Emergency Department E&M"), ("G0463", "Hospital Outpatient E&M - Facility Fee"),
            ("G2082", "Office E&M - Established"), ("G2212", "Office E&M - Established"),
            ("G0008", "Vaccine Administration"), ("G0009", "Vaccine Administration"), ("Q2039", "Vaccine Product"), .. others,
        ];
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
            SELECT '00000000-0000-7000-8000-000000000011', '[2026-01-01,2027-01-01)', code, NULL, long, '2000-01-01', '{}', '00000000-0000-7000-8000-000000000012', 'h.txt', n
            FROM (VALUES ('G0380', 'Synthetic emergency care, level 1', 11), ('G0463', 'Synthetic clinic care, an office visit in a hospital', 12),
              ('G2082', 'Synthetic care with a supervised injectable drug', 13), ('G2212', 'Synthetic prolonged office care', 14),
              ('G0008', 'Synthetic giving of an influenza vaccine', 15), ('G0009', 'Synthetic giving of a pneumococcal vaccine', 16),
              ('Q2039', 'Synthetic influenza vaccine', 17)) v(code, long, n);
            INSERT INTO release.dataset (id, title, checked_at) VALUES ('service-groups', 'Synthetic service groups', now());
            INSERT INTO release.release (id, dataset_id, name, year, landing_url, link, status, service_dates, published_at, first_observed_at)
            VALUES ('00000000-0000-7000-8000-000000000061', 'service-groups', 'Synthetic', 2025, 'https://data.cms.gov/data.json', 'https://data.cms.gov/g.csv',
              'published', '[2025-07-01,9999-12-31)', now(), now());
            INSERT INTO release.artifact (id, release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
            VALUES ('00000000-0000-7000-8000-000000000062', '00000000-0000-7000-8000-000000000061', 'g.csv', 'https://data.cms.gov/data.json',
              'https://data.cms.gov/g.csv', repeat('7', 64), 10, 'download', '00000000-0000-7000-8000-000000000010', now());
            INSERT INTO ref.service_group (release_id, service_dates, code, category, subcategory, family, not_applicable, artifact_id, source_member, source_row)
            SELECT '00000000-0000-7000-8000-000000000061', '[2025-07-01,9999-12-31)', code, 'E&M', 'Synthetic Subcategory', family, '{}', '00000000-0000-7000-8000-000000000062', 'g.csv', n
            FROM unnest(@codes, @families) WITH ORDINALITY v(code, family, n);
            """,
            new { codes = rows.Select(r => r.Code).ToArray(), families = rows.Select(r => r.Family).ToArray() });
    }

    /// <summary>
    /// A published physician fee schedule release for 2026 whose relative value file gave one dental code, built here
    /// from its shape, a description (CPT-11); and, when <paramref name="licensed"/>, an Admin's ADA confirmation.
    /// The code and its description are made up.
    /// </summary>
    public static async Task<string> DentalAsync(NpgsqlDataSource database, bool licensed)
    {
        var code = "D" + new string('9', 3) + "8";
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title, checked_at) VALUES ('physician-fee-schedule', 'Synthetic physician data', now()) ON CONFLICT DO NOTHING;
            INSERT INTO release.terms (id, source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
            VALUES ('00000000-0000-7000-8000-000000000020', 'https://www.cms.gov/p', '2026-12-01', 'test', true, true, true, true, false);
            INSERT INTO release.release (id, dataset_id, name, year, landing_url, link, status, service_dates, published_at, first_observed_at)
            VALUES ('00000000-0000-7000-8000-000000000021', 'physician-fee-schedule', 'Synthetic RVU', 2026, 'https://www.cms.gov/p', 'https://www.cms.gov/p.zip',
              'published', '[2026-01-01,2027-01-01)', now(), now());
            INSERT INTO release.artifact (id, release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
            VALUES ('00000000-0000-7000-8000-000000000022', '00000000-0000-7000-8000-000000000021', 'p.zip', 'https://www.cms.gov/p',
              'https://www.cms.gov/p.zip', repeat('c', 64), 10, 'download', '00000000-0000-7000-8000-000000000020', now());
            INSERT INTO ref.dental_description (release_id, service_dates, code, modifier, description, not_applicable, artifact_id, source_member, source_row)
            VALUES ('00000000-0000-7000-8000-000000000021', '[2026-01-01,2027-01-01)', @code, '', 'Synthetic tooth care', '{}',
              '00000000-0000-7000-8000-000000000022', 'p.txt', 7);
            """,
            new { code });
        if (licensed)
        {
            await connection.ExecuteAsync(
                "INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @sha, 'x', 'admin')",
                new { sha = BreakingB.Admin.DentalNotice.Sha256 });
        }

        return code;
    }

    /// <summary>
    /// CMS's descriptions of Level I codes (CPT-02): a published physician fee schedule release for 2026 with a short one of
    /// each code, and a clinical laboratory release with a short and a long one of the last. The codes come from the
    /// caller, built from their shape; the descriptions are made up.
    /// </summary>
    public static async Task LevelOneAsync(NpgsqlDataSource database, params string[] codes)
    {
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO release.terms (id, source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
            VALUES ('00000000-0000-7000-8000-000000000050', 'https://www.cms.gov/p', '2026-12-01', 'test', true, true, true, true, true);
            INSERT INTO release.dataset (id, title, checked_at) VALUES ('physician-fee-schedule', 'Synthetic physician data', now()), ('clinical-lab', 'Synthetic lab data', now()) ON CONFLICT DO NOTHING;
            INSERT INTO release.release (id, dataset_id, name, year, landing_url, link, status, service_dates, published_at, first_observed_at)
            SELECT id::uuid, dataset, name, 2026, 'https://www.cms.gov/p', 'https://www.cms.gov/' || name || '.zip', 'published', '[2026-01-01,2027-01-01)', now(), now()
            FROM (VALUES ('00000000-0000-7000-8000-000000000051', 'physician-fee-schedule', 'Synthetic-RVU'), ('00000000-0000-7000-8000-000000000053', 'clinical-lab', 'Synthetic-lab')) v(id, dataset, name);
            INSERT INTO release.artifact (id, release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
            SELECT id::uuid, release::uuid, 'p.zip', 'https://www.cms.gov/p', 'https://www.cms.gov/p.zip', repeat(digit, 64), 10, 'download', '00000000-0000-7000-8000-000000000050', now()
            FROM (VALUES ('00000000-0000-7000-8000-000000000052', '00000000-0000-7000-8000-000000000051', '5'), ('00000000-0000-7000-8000-000000000054', '00000000-0000-7000-8000-000000000053', '6')) v(id, release, digit);
            INSERT INTO ref.level_one_description (release_id, service_dates, code, modifier, short_description, long_description, not_applicable, artifact_id, source_member, source_row)
            SELECT '00000000-0000-7000-8000-000000000051'::uuid, '[2026-01-01,2027-01-01)'::daterange, c.code, m.modifier, 'Synth abbrev proc ' || c.n, NULL, '{}'::text[], '00000000-0000-7000-8000-000000000052'::uuid, 'p.txt', c.n
            FROM unnest(@codes) WITH ORDINALITY c(code, n), (VALUES (''), ('TC')) m(modifier)
            UNION ALL
            SELECT '00000000-0000-7000-8000-000000000053'::uuid, '[2026-01-01,2027-01-01)', @last, '', 'synth abbrev proc ' || @count, 'Synthetic measurement of a made-up substance', '{}', '00000000-0000-7000-8000-000000000054', 'l.csv', 1;
            """,
            new { codes, last = codes[^1], count = codes.Length });
    }

    /// <summary>
    /// A citation for the files <see cref="TestWorld"/>'s rows cite (artifact <see cref="Guid.Empty"/>), with the
    /// fields' published names and positions and an archived copy with the checksum given that may be served. Synthetic.
    /// </summary>
    public static async Task SyntheticFilesAsync(NpgsqlDataSource database, string sha256)
    {
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title, checked_at) VALUES ('dmepos', 'Synthetic dmepos data', now()) ON CONFLICT DO NOTHING;
            INSERT INTO release.terms (id, source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
            VALUES ('00000000-0000-7000-8000-000000000020', 'https://www.cms.gov/rates', '2026-12-01', 'test', true, true, true, true, false);
            INSERT INTO release.release (id, dataset_id, name, year, landing_url, link)
            VALUES ('00000000-0000-7000-8000-000000000021', 'dmepos', 'Synthetic release', 2026, 'https://www.cms.gov/rates', 'https://www.cms.gov/rates.zip');
            INSERT INTO release.artifact (id, release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
            VALUES ('00000000-0000-0000-0000-000000000000', '00000000-0000-7000-8000-000000000021', 'rates.zip', 'https://www.cms.gov/rates',
              'https://www.cms.gov/rates.zip', @sha256, 10, 'download', '00000000-0000-7000-8000-000000000020', '2026-12-01T12:00:00Z');
            INSERT INTO release.source_field (artifact_id, table_name, member, field, published_name, position, length) VALUES
              ('00000000-0000-0000-0000-000000000000', 'ref.rate_dme', 'rate_dme.txt', 'fee', 'Fee Amount', 3, NULL),
              ('00000000-0000-0000-0000-000000000000', 'ref.zip_locality', 'zip_locality.txt', 'state', 'STATE', 6, 2);
            """,
            new { sha256 });
    }
}
