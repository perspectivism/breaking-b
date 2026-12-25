using BreakingB.Catalog;
using BreakingB.Database.Tests;
using Dapper;
using Npgsql;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Each kind of code search reads its index, within the serving release, and never every code (SRCH-01, SCL-10;
/// docs/architecture/database.md#queries-and-indexes). The codes and descriptions are synthetic.
/// </summary>
[Trait("Req", "SRCH-01")]
[Trait("Req", "SCL-10")]
public sealed class SearchPlanTests(SearchPlanTests.Rows rows) : IClassFixture<SearchPlanTests.Rows>
{
    /// <summary>Seconds for a statement that writes thousands of rows on a busy machine: only the plans are tested here.</summary>
    private const int Patient = 300;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("V0123")]
    [InlineData("V01")]
    [InlineData("folding walker")]
    [InlineData("wheel chair")]
    [InlineData("walkr")]
    public async Task Code_search_reads_indexes(string q)
    {
        await using var connection = await rows.Source.OpenConnectionAsync(Cancel);
        var plan = string.Join('\n', await connection.QueryAsync<string>(
            "EXPLAIN (ANALYZE) " + SearchService.Sql("ref.hcpcs_code", "code"), SearchService.Parameters(q, new DateOnly(2026, 5, 1))));
        Assert.DoesNotContain("Seq Scan on hcpcs_code", plan, StringComparison.Ordinal);
        Assert.Contains("hcpcs_code", plan, StringComparison.Ordinal);
    }

    // Synthetic: a release of service groups with every code of both levels, 30 to a group, as CMS's are at most a few hundred.
    [Fact]
    [Trait("Req", "CPT-02")]
    public async Task Service_group_search_reads_indexes()
    {
        await using var connection = await rows.Source.OpenConnectionAsync(Cancel);
        await connection.ExecuteAsync("""
            INSERT INTO release.dataset (id, title) VALUES ('service-groups', 'Synthetic service groups');
            INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, service_dates, published_at, first_observed_at)
              VALUES ('service-groups', 'Synthetic groups', 2025, 'https://data.cms.gov/data.json', 'https://data.cms.gov/g.csv', 'published', '[2025-01-01,)', now(), now());
            INSERT INTO release.artifact (release_id, file_name, landing_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
              SELECT id, 'g.csv', 'https://data.cms.gov/data.json', repeat('0', 64), 1, 'import', '00000000-0000-7000-8000-000000000010', now() FROM release.release WHERE dataset_id = 'service-groups';
            INSERT INTO ref.service_group (release_id, service_dates, code, category, subcategory, family, not_applicable, artifact_id, source_member, source_row)
              SELECT r.id, r.service_dates, c.code, 'E&M', 'Synthetic', CASE WHEN i % 400 = 7 THEN 'Office E&M - New' ELSE 'Synthetic ' || left(md5((i % 400)::text), 6) END, '{}', a.id, 'g.csv', i
              FROM release.release r JOIN release.artifact a ON a.release_id = r.id, generate_series(1, 9999) i,
                LATERAL (VALUES ('V' || lpad(i::text, 4, '0')), (lpad(i::text, 4, '0') || 'Z')) c(code) WHERE r.dataset_id = 'service-groups';
            """, commandTimeout: Patient);
        await connection.ExecuteAsync("VACUUM ANALYZE ref.service_group", commandTimeout: Patient);
        foreach (var (sql, tables) in new[]
        {
            (SearchService.GroupSql, new[] { "service_group", "hcpcs_code" }),
            (SearchService.LevelOneGroupSql, ["service_group", "cpt_description", "level_one_description"]),
        })
        {
            var plan = string.Join('\n', await connection.QueryAsync<string>("EXPLAIN (ANALYZE) " + sql, SearchService.GroupParameters("office visit", new DateOnly(2026, 5, 1))));
            foreach (var table in tables)
            {
                Assert.Contains(table, plan, StringComparison.Ordinal);
                Assert.False(plan.Contains($"Seq Scan on {table}", StringComparison.Ordinal), plan);
            }

            Assert.NotEmpty(await connection.QueryAsync(sql, SearchService.GroupParameters("office visit", new DateOnly(2026, 5, 1))));
        }
    }

    [Fact]
    [Trait("Req", "CODE-05")]
    [Trait("Req", "DB-03")]
    public async Task Level_I_search_by_meaning_reads_the_vector_index()
    {
        await using var connection = await rows.Source.OpenConnectionAsync(Cancel);

        // Synthetic vectors: 2,000 codes, each anywhere in 16 directions, as descriptions vary smoothly, with three texts
        // close together. In tight groups with nothing between them, the index could not get from one group to another.
        await connection.ExecuteAsync(
            """
            INSERT INTO ops.ai_attestation (acceptance_id, destination, statement, accepted_by) SELECT id, 'foundry', 'Synthetic statement.', 'admin' FROM ops.license_acceptance;
            INSERT INTO search.embedding_index (id, deployment, model, model_version, dimensions, state, created_at) VALUES ('00000000-0000-7000-8000-000000000095', 'm', 'm', 'm', 1536, 'active', now());
            INSERT INTO search.licensed_code_embedding (index_id, code, text_sha256, embedding)
              SELECT '00000000-0000-7000-8000-000000000095', lpad(i::text, 4, '0') || 'Z', encode(sha256(i::text::bytea), 'hex'),
                (SELECT '{' || string_agg(d || ':' || round((hashtext(i % 2000 || 'code' || d) / 2147483648.0 + hashtext(i || 'text' || d) / 21474836480.0)::numeric, 4), ',') || '}/1536'
                 FROM generate_series(1, 16) d)::sparsevec::halfvec
              FROM generate_series(1, 6000) i;
            """, commandTimeout: Patient);
        await connection.ExecuteAsync("ANALYZE search.licensed_code_embedding");
        var parameters = new { index = Guid.Parse("00000000-0000-7000-8000-000000000095"), vector = "[1" + string.Concat(Enumerable.Repeat(",0", 1535)) + "]", BreakingB.Ai.SemanticSearch.Farthest };

        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        // PostgreSQL may read and sort every one of this few rows instead, which misses none; the test is of the index, for more.
        await connection.ExecuteAsync(BreakingB.Ai.SemanticSearch.ClosestSettings + "; SET LOCAL enable_sort = off", transaction: transaction);
        var plan = string.Join('\n', await connection.QueryAsync<string>("EXPLAIN (ANALYZE) " + BreakingB.Ai.SemanticSearch.ClosestSql, parameters, transaction));

        Assert.True(plan.Contains("Index Scan using licensed_code_embedding_embedding_idx", StringComparison.Ordinal), plan);

        // The index is built with some chance, so it may miss a few of the closest; reading every row misses none.
        var found = (await connection.QueryAsync<string>(BreakingB.Ai.SemanticSearch.ClosestSql, parameters, transaction)).ToHashSet();
        await connection.ExecuteAsync("SET LOCAL enable_sort = on; SET LOCAL enable_indexscan = off", transaction: transaction);
        var closest = (await connection.QueryAsync<string>(BreakingB.Ai.SemanticSearch.ClosestSql, parameters, transaction)).ToHashSet();
        Assert.True(closest.Count >= 100, $"Only {closest.Count} are close.");
        Assert.True(found.Intersect(closest).Count() >= closest.Count * 0.9, $"Found {found.Intersect(closest).Count()} of the {closest.Count} closest.");
    }

    // A year of claims has a date a day: every code on every date is one lookup in an index, in one statement.
    [Fact]
    [Trait("Req", "DESC-05")]
    public async Task Descriptions_for_a_file_with_a_year_of_dates_read_indexes()
    {
        await using var connection = await rows.Source.OpenConnectionAsync(Cancel);
        var keys = Enumerable.Range(0, 365).Select(i => (Code: i.ToString("0000", System.Globalization.CultureInfo.InvariantCulture) + "Z", Date: new DateOnly(2026, 1, 1).AddDays(i))).ToList();
        var parameters = new { codes = keys.Select(k => k.Code).ToArray(), dates = keys.Select(k => k.Date).ToArray(), levelOne = SearchService.LevelOneDatasets };
        foreach (var (sql, tables) in new[]
        {
            (SearchService.ListedSql, new[] { "hcpcs_code" }),
            (SearchService.ListedDentalSql, ["dental_description"]),
            (SearchService.ListedLevelOneSql, ["cpt_description", "level_one_description"]),
        })
        {
            var plan = string.Join('\n', await connection.QueryAsync<string>("EXPLAIN (ANALYZE) " + sql, parameters));
            foreach (var table in tables)
            {
                Assert.Contains(table, plan, StringComparison.Ordinal);
                Assert.False(plan.Contains($"Seq Scan on {table}", StringComparison.Ordinal), plan);
            }
        }
    }

    [Theory]
    [Trait("Req", "CPT-02")]
    [Trait("Req", "CPT-03")]
    [InlineData("exact")]
    [InlineData("prefix")]
    [InlineData("folding walker")]
    [InlineData("wheel chair")]
    [InlineData("walkr")]
    public async Task Level_I_description_search_reads_indexes(string q)
    {
        // A code in the Level I shape, built here: four digits and a letter no AMA format uses (synthetic).
        q = q switch { "exact" => "0123" + "Z", "prefix" => "012", _ => q };
        await using var connection = await rows.Source.OpenConnectionAsync(Cancel);
        var plan = string.Join('\n', await connection.QueryAsync<string>(
            "EXPLAIN (ANALYZE) " + SearchService.LevelOneSql, SearchService.Parameters(q, new DateOnly(2026, 5, 1))));
        Assert.False(plan.Contains("Seq Scan on cpt_description", StringComparison.Ordinal), plan);
        Assert.False(plan.Contains("Seq Scan on level_one_description", StringComparison.Ordinal), plan);
        Assert.Contains("cpt_description", plan, StringComparison.Ordinal);
        Assert.Contains("level_one_description", plan, StringComparison.Ordinal);
    }

    /// <summary>
    /// The codes and descriptions, written once for every test here: most only read them, and the others add tables no other
    /// test reads.
    /// </summary>
    public sealed class Rows : IAsyncLifetime
    {
        private TestDatabase _database = null!;

        public NpgsqlDataSource Source => _database.Source;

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
                """, commandTimeout: Patient);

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
                """, commandTimeout: Patient);

            // CMS's descriptions of the same shape: two releases of 9,999 codes, three rows each for a code's modifiers.
            await connection.ExecuteAsync("""
                INSERT INTO release.dataset (id, title) VALUES ('physician-fee-schedule', 'Synthetic physician data');
                INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, service_dates, published_at, first_observed_at)
                  SELECT 'physician-fee-schedule', 'Synthetic RVU ' || i, 2026, 'https://www.cms.gov/p', 'https://www.cms.gov/p.zip', 'published',
                    daterange('2026-01-01'::date + (i - 1) * 90, '2026-01-01'::date + i * 90), now(), now() FROM generate_series(1, 2) i;
                INSERT INTO release.artifact (release_id, file_name, landing_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
                  SELECT id, 'p.zip', 'https://www.cms.gov/p', repeat('0', 64), 1, 'import', '00000000-0000-7000-8000-000000000010', now()
                  FROM release.release WHERE dataset_id = 'physician-fee-schedule';
                INSERT INTO ref.level_one_description (release_id, service_dates, code, modifier, short_description, not_applicable, artifact_id, source_member, source_row)
                  SELECT r.id, r.service_dates, lpad(i::text, 4, '0') || 'Z', m, CASE WHEN i % 200 = 7 THEN 'Synth fold walker ' || i ELSE 'Synth item ' || left(md5('e' || i), 8) END, '{}', a.id, 'p.txt', i
                  FROM release.release r JOIN release.artifact a ON a.release_id = r.id, generate_series(1, 9999) i, unnest(ARRAY['', 'TC', 'KX']) m
                  WHERE r.dataset_id = 'physician-fee-schedule';
                """, commandTimeout: Patient);
            await connection.ExecuteAsync("VACUUM ANALYZE ref.level_one_description", commandTimeout: Patient);

            // An upload's rows wait in the text indexes' pending lists, which keep a large upload fast, until autovacuum, which
            // an insert of this size starts, merges them; until then a search may read every row. The plans here are those
            // after it.
            await connection.ExecuteAsync("VACUUM ANALYZE search.cpt_description", commandTimeout: Patient);
        }

        public ValueTask DisposeAsync() => _database.DisposeAsync();
    }
}
