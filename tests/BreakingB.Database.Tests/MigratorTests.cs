using Dapper;
using DbUp.Engine;
using Npgsql;
using Xunit;

namespace BreakingB.Database.Tests;

[Trait("Req", "DB-05")]
public sealed class MigratorTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromMinutes(1);
    private static readonly SqlScript One = new("0001_a.sql", "CREATE TABLE a (id int); INSERT INTO a SELECT generate_series(1, 1000);");
    private static readonly SqlScript Three = new("0003_c.sql", "CREATE TABLE c (id int);");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Applies_each_embedded_script_once()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await Migrator.MigrateAsync(database.ConnectionString, Wait, Cancel);
        Assert.Equal(Migrator.EmbeddedScripts.Count, await CountAppliedAsync(database));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_runners_at_once_apply_each_script_once(bool upgrade)
    {

        SqlScript[] scripts = [One, new("0002_b.notx.sql", "CREATE INDEX CONCURRENTLY IF NOT EXISTS a_id ON a (id)"), Three];
        await using var database = await TestDatabase.CreateAsync();
        if (upgrade)
        {
            await Migrator.MigrateAsync(database.ConnectionString, scripts[..1], Wait, Cancel);
        }

        await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            Task.Run(() => Migrator.MigrateAsync(database.ConnectionString, scripts, Wait, Cancel), Cancel)));

        Assert.Equal(3, await CountAppliedAsync(database));
        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        Assert.Equal(1000, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM a"));
        Assert.True(await connection.ExecuteScalarAsync<bool>("SELECT indisvalid FROM pg_index WHERE indexrelid = 'a_id'::regclass"));
    }

    [Fact]
    public async Task A_failed_script_leaves_nothing_and_stops_the_rest()
    {
        SqlScript broken = new("0002_bad.sql", "CREATE TABLE half (id int); SELECT 1 / 0;");
        await using var database = await TestDatabase.CreateAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Migrator.MigrateAsync(database.ConnectionString, [One, broken, Three], Wait, Cancel));

        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        Assert.Equal(["a"], await connection.QueryAsync<string>(
            "SELECT table_name FROM information_schema.tables WHERE table_name IN ('a', 'half', 'c')"));

        // The lock was let go with the failure.
        await Migrator.MigrateAsync(database.ConnectionString, [One, Three], TimeSpan.FromSeconds(5), Cancel);
    }

    // A script that converts a large table may take longer than any query should.
    [Fact]
    public async Task A_script_may_take_longer_than_a_query()
    {
        await using var database = await TestDatabase.CreateAsync();
        var impatient = new NpgsqlConnectionStringBuilder(database.ConnectionString) { CommandTimeout = 1 }.ConnectionString;
        await Migrator.MigrateAsync(impatient, [new SqlScript("0001_slow.sql", "SELECT pg_sleep(2)")], Wait, Cancel);
        Assert.Equal(1, await CountAppliedAsync(database));
    }

    [Fact]
    public async Task Waiting_for_the_lock_is_limited()
    {
        await using var database = await TestDatabase.CreateAsync();
        SqlScript slow = new("0001_slow.sql", "SELECT pg_sleep(4)");
        var first = Task.Run(() => Migrator.MigrateAsync(database.ConnectionString, [slow], Wait, Cancel), Cancel);
        await Task.Delay(TimeSpan.FromSeconds(1.5), Cancel);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            Migrator.MigrateAsync(database.ConnectionString, [slow], TimeSpan.FromSeconds(1), Cancel));
        await first;
    }

    // Migration 0048: a rate kept before it, with a self-pay price as its kind of amount, loses that kind instead of failing
    // the new check, and every rate kept before it expires, so the next lookup checks the page again (AI-04, ENG-13).
    [Fact]
    [Trait("Req", "AI-04")]
    public async Task Rates_kept_before_the_page_check_expire_and_a_self_pay_price_stops_being_a_rate()
    {
        await using var database = await TestDatabase.CreateAsync();
        var scripts = Migrator.EmbeddedScripts.ToList();
        var before = scripts.FindIndex(s => s.Name.Contains("0048_", StringComparison.Ordinal));
        await Migrator.MigrateAsync(database.ConnectionString, scripts[..before], Wait, Cancel);
        await using (var connection = await database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO search.fetched_page (id, url, publisher_kind, publisher, content_type, sha256, byte_length, level_one, retrieved_at)
                VALUES ('00000000-0000-7000-8000-000000000001', 'https://example.com/fees', 'other', 'example.com', 'text/html', repeat('a', 64), 1, 'absent', now());
                INSERT INTO search.lookup_finding (kind, owner, status, code, date_of_service, amount, amount_type, quote, page_id, prompt_version, created_at, expires_at)
                VALUES ('rate', 'someone', 'unverified', 'E0100', '2026-08-01', 25, 'selfPayPrice', 'E0100 $25.00', '00000000-0000-7000-8000-000000000001', 'v1', now() - interval '1 day', now() + interval '1 day'),
                       ('rate', 'someone', 'unverified', 'E0105', '2026-08-01', 30, 'feeSchedule', 'E0105 $30.00', '00000000-0000-7000-8000-000000000001', 'v1', now() - interval '1 day', now() + interval '1 day');
                """);
        }

        await Migrator.MigrateAsync(database.ConnectionString, scripts[..(before + 1)], Wait, Cancel);
        await using var after = await database.Source.OpenConnectionAsync(Cancel);
        Assert.Equal(
            [("E0100", null, true), ("E0105", "feeSchedule", true)],
            (await after.QueryAsync<(string, string?, bool)>("SELECT code, amount_type, expires_at <= now() FROM search.lookup_finding ORDER BY code")).ToList());

        // Migration 0059: findings kept before it were checked against words anywhere on the page, so none is kept.
        await Migrator.MigrateAsync(database.ConnectionString, scripts, Wait, Cancel);
        Assert.Equal(0, await after.ExecuteScalarAsync<int>("SELECT count(*)::int FROM search.lookup_finding"));
    }

    // Migration 0085: edits stored a release at a time are stored once, and every release reads as it did (ADR 0086).
    [Fact]
    [Trait("Req", "DB-03")]
    public async Task Coding_edits_loaded_before_are_kept_once_and_read_as_before()
    {
        await using var database = await TestDatabase.CreateAsync();
        var scripts = Migrator.EmbeddedScripts.ToList();
        var before = scripts.FindIndex(s => s.Name.Contains("0085_", StringComparison.Ordinal));
        await Migrator.MigrateAsync(database.ConnectionString, scripts[..before], Wait, Cancel);
        const string rows =
            """
            SELECT concat_ws('|', r.name, e.service_dates, e.column_one, e.column_two, e.effective, e.deletion, e.modifier_indicator, e.rationale, e.not_applicable)
            FROM ref.edit_ptp e JOIN release.release r ON r.id = e.release_id ORDER BY 1
            """;
        await using var connection = await database.Source.OpenConnectionAsync(Cancel);

        // Synthetic: three quarters of one part, a quarter of another, loaded newest first. Edit 1 is in all three quarters,
        // 2 left after the first, 3 came with the last, 4 is missing from the middle one, and 5 got an end date.
        await connection.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title) VALUES ('ncci-ptp-practitioner', 'Synthetic');
            INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license) VALUES ('x', '2026-12-08', 'x', true, true, true, true, false);
            INSERT INTO release.release (dataset_id, name, part_of, year, landing_url, link, published_at)
              SELECT 'ncci-ptp-practitioner', concat('Edits v', q, ' part ', p), concat('Edits v', q), 2026, 'x', concat('x', q, p), now() - q * interval '1 day'
              FROM (VALUES (1, 1), (2, 1), (3, 1), (3, 2)) v(q, p);
            INSERT INTO release.artifact (release_id, file_name, landing_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
              SELECT r.id, 'x', 'x', repeat('0', 64), 1, 'import', t.id, now() FROM release.release r, release.terms t;
            INSERT INTO ref.edit_ptp (release_id, service_dates, column_one, column_two, effective, deletion, modifier_indicator, rationale, not_applicable, artifact_id, source_member, source_row)
              SELECT r.id, daterange(('2026-01-01'::date + v.q * interval '3 months')::date, ('2026-04-01'::date + v.q * interval '3 months')::date), 'G000' || v.edit, 'J0001', '2026-01-01',
                CASE WHEN v.edit = 5 AND v.q = 3 THEN '2026-09-30'::date END, '1', 'Synthetic', CASE WHEN v.edit = 5 AND v.q = 3 THEN '{}'::text[] ELSE '{deletion}' END, a.id, r.name, v.q * 10 + v.edit
              FROM (VALUES (1, 1, 1), (2, 1, 1), (3, 1, 1), (1, 1, 2), (3, 1, 3), (1, 1, 4), (3, 1, 4), (1, 1, 5), (2, 1, 5), (3, 1, 5), (3, 2, 1)) v(q, p, edit)
                JOIN release.release r ON r.name = concat('Edits v', v.q, ' part ', v.p) JOIN release.artifact a ON a.release_id = r.id;
            """);
        var read = (await connection.QueryAsync<string>(rows)).ToList();
        Assert.Equal(11, read.Count);

        await Migrator.MigrateAsync(database.ConnectionString, scripts, Wait, Cancel);
        Assert.Equal(read, await connection.QueryAsync<string>(rows));
        Assert.Equal(
            ["part 1|G0001|1-|11", "part 1|G0002|1-2|12", "part 1|G0003|3-|33", "part 1|G0004|1-2|14", "part 1|G0004|3-|34", "part 1|G0005|1-3|15", "part 1|G0005|3-|35", "part 2|G0001|1-|31"],
            await connection.QueryAsync<string>(
                """
                SELECT concat(s.part, '|', p.column_one, '|', p.listed_from, '-', p.listed_until, '|', p.source_row)
                FROM ref.edit_ptp_pair p JOIN ref.edit_ptp_series s ON s.id = p.series_id ORDER BY 1
                """));
    }

    // Migration 0052: a file published before it is taken to have had its Level I rows loaded when its release holds a
    // Level I row, so pricing does not report them filtered because the archive keeps a filtered copy (CPT-04, CPT-09).
    [Fact]
    [Trait("Req", "CPT-09")]
    public async Task Files_published_with_their_level_one_rows_are_marked_so()
    {
        await using var database = await TestDatabase.CreateAsync();
        var scripts = Migrator.EmbeddedScripts.ToList();
        var before = scripts.FindIndex(s => s.Name.Contains("0052_", StringComparison.Ordinal));
        await Migrator.MigrateAsync(database.ConnectionString, scripts[..before], Wait, Cancel);
        var levelOne = new string('1', 5);
        await using (var connection = await database.Source.OpenConnectionAsync(Cancel))
        {
            foreach (var (id, code) in new[] { ("00000000-0000-7000-8000-000000000001", levelOne), ("00000000-0000-7000-8000-000000000002", "J0001") })
            {
                await connection.ExecuteAsync(
                    """
                    INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('part-b-drugs', 'Drugs', true, true) ON CONFLICT DO NOTHING;
                    WITH terms AS (
                      INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
                      VALUES ('https://www.cms.gov/a', '2026-12-01', 'test', true, true, true, true, true) RETURNING id),
                    release AS (
                      INSERT INTO release.release (dataset_id, name, year, landing_url, link)
                      VALUES ('part-b-drugs', @id, 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/a.zip') RETURNING id)
                    INSERT INTO release.artifact (id, release_id, file_name, landing_url, download_url, sha256, filtered_sha256, byte_length, supplied_by, terms_id, retrieved_at)
                    SELECT @id::uuid, release.id, 'rates.zip', 'https://www.cms.gov/a', 'https://www.cms.gov/a.zip', repeat('a', 64), repeat('b', 64), 10, 'download', terms.id, now()
                    FROM release, terms;
                    INSERT INTO ref.rate_drug (release_id, service_dates, code, not_applicable, artifact_id, source_member, source_row)
                    SELECT release_id, '[2026-10-01,2027-01-01)', @code, '{}', id, 'rates.csv', 2 FROM release.artifact WHERE id = @id::uuid;
                    """,
                    new { id, code });
            }
        }

        await Migrator.MigrateAsync(database.ConnectionString, scripts, Wait, Cancel);
        await using var after = await database.Source.OpenConnectionAsync(Cancel);
        Assert.Equal([true, false], (await after.QueryAsync<bool>("SELECT level_one_published FROM release.artifact ORDER BY id")).ToList());
    }

    // Migration 0053: First Coast's files are used only under its accepted terms, so an installation that loaded them
    // without an acceptance removes them (CPT-12, ADR 0050).
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [Trait("Req", "CPT-12")]
    public async Task First_Coast_files_loaded_before_its_terms_had_to_be_accepted_are_removed_unless_they_were(bool accepted, int removals)
    {
        await using var database = await TestDatabase.CreateAsync();
        var scripts = Migrator.EmbeddedScripts.ToList();
        var before = scripts.FindIndex(s => s.Name.Contains("0053_", StringComparison.Ordinal));
        await Migrator.MigrateAsync(database.ConnectionString, scripts[..before], Wait, Cancel);
        await using (var connection = await database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('contractor-fees-first-coast', 'First Coast', true, true);
                INSERT INTO release.release (dataset_id, name, year, landing_url, link)
                VALUES ('contractor-fees-first-coast', 'Synthetic', 2026, 'https://medicare.fcso.com/fees', 'https://medicare.fcso.com/a.zip');
                INSERT INTO release.license_text (sha256, source_url, body, license)
                VALUES (repeat('3', 64), 'https://medicare.fcso.com/terms', 'Synthetic terms.', 'contractor-fees-first-coast');
                """);
            if (accepted)
            {
                await connection.ExecuteAsync(
                    """
                    INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by)
                    VALUES ('contractor-fees-first-coast', 'use', repeat('3', 64), 'https://medicare.fcso.com/terms', 'admin')
                    """);
            }
        }

        await Migrator.MigrateAsync(database.ConnectionString, scripts, Wait, Cancel);
        await using var after = await database.Source.OpenConnectionAsync(Cancel);
        Assert.Equal(removals, await after.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.cpt_removal WHERE scope = 'contractor' AND dataset = 'contractor-fees-first-coast'"));
    }

    // Migration 0054: a line of a job in review keeps the flag it was read with as its restriction, and a flag that review
    // gave it does not become one (EDI-07).
    [Fact]
    [Trait("Req", "EDI-07")]
    public async Task Lines_read_before_restrictions_were_kept_apart_keep_theirs()
    {
        await using var database = await TestDatabase.CreateAsync();
        var scripts = Migrator.EmbeddedScripts.ToList();
        var before = scripts.FindIndex(s => s.Name.Contains("0054_", StringComparison.Ordinal));
        await Migrator.MigrateAsync(database.ConnectionString, scripts[..before], Wait, Cancel);
        await using (var connection = await database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO job.job (id, owner, format, state, created_at, expires_at, upload_key)
                VALUES ('00000000-0000-0000-0000-000000000001', 'owner', '837p', 'review', now(), now() + interval '1 day', decode(repeat('ab', 32), 'hex'));
                INSERT INTO job.job_input (job_id, claim, line, fields, flag) VALUES
                  ('00000000-0000-0000-0000-000000000001', 1, 1, '{}', '{"reason":"not_implemented_in_release","text":"The line counts anesthesia minutes, which this version does not price."}'),
                  ('00000000-0000-0000-0000-000000000001', 1, 2, '{}', '{"reason":"missing_input","text":"Needs the ZIP code."}'),
                  ('00000000-0000-0000-0000-000000000001', 1, 3, '{}', NULL);
                """);
        }

        await Migrator.MigrateAsync(database.ConnectionString, scripts, Wait, Cancel);
        await using var after = await database.Source.OpenConnectionAsync(Cancel);
        Assert.Equal([1], (await after.QueryAsync<int>("SELECT line FROM job.job_input WHERE restriction IS NOT NULL")).ToList());
    }

    // DB-05: migrations run before a rolling update, so instances of the previous version keep writing to the new
    // schema: a column they do not name gets a default.
    [Fact]
    [Trait("Req", "API-03")]
    public async Task Writes_from_instances_started_before_a_migration_still_succeed()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        await connection.ExecuteAsync(
            """
            INSERT INTO ops.idempotency_key (identity, key, fingerprint, lease_until, expires_at)
            VALUES ('owner', 'key', decode(repeat('ab', 32), 'hex'), now() + interval '5 minutes', now() + interval '1 day');
            INSERT INTO job.job (id, owner, format, state, created_at, expires_at, upload_key)
            VALUES ('00000000-0000-0000-0000-000000000001', 'owner', '837p', 'complete', now(), now() + interval '1 day', decode(repeat('ab', 32), 'hex'));
            INSERT INTO job.reconciliation (job_id, state, published_as_of, queued_at) VALUES ('00000000-0000-0000-0000-000000000001', 'queued', NULL, now());
            """);
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.idempotency_key WHERE attempt IS NOT NULL"));
    }

    private static async Task<int> CountAppliedAsync(TestDatabase database)
    {
        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        return await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM schemaversions");
    }
}
