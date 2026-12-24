using Dapper;
using Npgsql;
using Xunit;

namespace BreakingB.Database.Tests;

public sealed class SchemaTests : IAsyncLifetime
{
    private TestDatabase _database = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _database = await TestDatabase.CreateMigratedAsync();

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    [Trait("Req", "DB-01")]
    [Trait("Req", "TST-09")]
    public async Task Every_schema_area_exists()
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        var schemas = await connection.QueryAsync<string>("SELECT schema_name FROM information_schema.schemata");
        Assert.Superset(new HashSet<string> { "job", "ops", "ref", "release", "search", "staging" }, schemas.ToHashSet());
    }

    [Theory]
    [Trait("Req", "DB-06")]
    [InlineData("app_reader", "SELECT 1 FROM release.release", true)]
    [InlineData("app_reader", "INSERT INTO release.dataset VALUES ('x', 'x')", false)]
    [InlineData("people_reader", "SELECT 1 FROM release.release", true)]
    [InlineData("people_reader", "DELETE FROM release.dataset", false)]
    [InlineData("people_reader", "CREATE TABLE job.x (id int)", false)]
    [InlineData("jobs_writer", "SELECT 1 FROM release.release", false)]
    [InlineData("ops_writer", "SELECT 1 FROM release.release", false)]
    [InlineData("ops_writer", "INSERT INTO release.dataset VALUES ('x', 'x')", false)]
    [InlineData("ops_writer", "INSERT INTO ops.audit_entry (actor, action, subject) VALUES ('x', 'x', 'x')", true)]
    [InlineData("ops_writer", "UPDATE ops.audit_entry SET actor = ''", false)]
    [InlineData("ops_writer", "DELETE FROM ops.audit_entry", false)]
    [InlineData("ops_writer", "UPDATE ops.definition_version SET content = ''", false)]
    [InlineData("ops_writer", "UPDATE ops.definition_version SET rejected_by = 'x', rejected_at = now() WHERE false", true)]
    [InlineData("ingestion_writer", "UPDATE ops.definition_version SET rejected_by = 'x' WHERE false", false)]
    [InlineData("ops_reader", "SELECT 1 FROM ops.setting", true)]
    [InlineData("ops_reader", "SELECT 1 FROM ops.audit_entry", false)]
    [InlineData("people_reader", "SELECT 1 FROM ops.webhook", false)]
    [InlineData("ops_reader", "SELECT 1 FROM ops.webhook", true)]
    [InlineData("ops_writer", "UPDATE ops.webhook SET address = 'https://a'", false)]
    [InlineData("ingestion_writer", "UPDATE release.notice SET sent_at = now()", true)]
    [InlineData("ops_reader", "INSERT INTO ops.setting VALUES ('x', '{}', now(), 'x')", false)]
    [InlineData("app_reader", "SELECT 1 FROM ops.setting", false)]
    [InlineData("ingestion_writer", "UPDATE ops.definition_version SET approved_by = 'x'", false)]
    [InlineData("ingestion_writer", "INSERT INTO ops.setting VALUES ('x', '{}', now(), 'x')", false)]
    [InlineData("ledger_writer", "SELECT 1 FROM release.release", false)]
    [InlineData("ingestion_writer", "INSERT INTO release.dataset VALUES ('x', 'x')", true)]
    [InlineData("ingestion_writer", "CREATE TABLE staging.x (id int)", true)]
    [InlineData("ingestion_writer", "CREATE TABLE ref.x (id int)", false)]
    [InlineData("ingestion_writer", "DELETE FROM release.release_event", false)]
    [InlineData("ingestion_writer", "UPDATE release.bundle SET cause = ''", false)]
    [InlineData("ingestion_writer", "DELETE FROM release.release", false)]
    [InlineData("ingestion_writer", "INSERT INTO release.license_text (sha256, source_url, body) VALUES (repeat('a', 64), 'x', 'x')", true)]
    [InlineData("ingestion_writer", "UPDATE release.license_text SET body = ''", false)]
    [InlineData("ops_writer", "UPDATE ops.license_acceptance SET accepted_by = ''", false)]
    [InlineData("ops_writer", "UPDATE ops.license_acceptance SET withdrawn_by = 'x', withdrawn_at = now()", true)]
    [InlineData("ops_writer", "DELETE FROM search.cpt_description", true)]
    [InlineData("people_reader", "SELECT 1 FROM search.cpt_description", false)]
    [InlineData("people_reader", "SELECT 1 FROM ref.level_one_description", false)]
    [InlineData("ingestion_writer", "SELECT 1 FROM search.cpt_description", true)]
    [InlineData("ingestion_writer", "DELETE FROM search.cpt_description", false)]
    [InlineData("people_reader", "SELECT 1 FROM search.licensed_code_embedding", false)]
    [InlineData("app_reader", "SELECT 1 FROM search.cpt_description", true)]
    [InlineData("people_reader", "SELECT 1 FROM ops.ai_attestation", true)]
    [InlineData("ingestion_writer", "INSERT INTO ops.cpt_removal (requested_by) VALUES ('x')", false)]
    [InlineData("people_reader", "SELECT 1 FROM release.payment_modifier_reading", false)]
    [InlineData("people_reader", "SELECT 1 FROM release.payment_modifier", false)]
    [InlineData("people_reader", "SELECT 1 FROM ops.payment_modifier", false)]
    [InlineData("app_reader", "SELECT 1 FROM release.payment_modifier_reading", false)]
    [InlineData("app_reader", "SELECT 1 FROM ops.payment_modifier", false)]
    [InlineData("app_reader", "SELECT 1 FROM release.payment_modifier", true)]
    [InlineData("ingestion_writer", "UPDATE release.payment_modifier_reading SET words = ''", false)]
    [InlineData("ops_reader", "SELECT 1 FROM ops.payment_modifier", true)]
    [InlineData("ops_reader", "UPDATE ops.payment_modifier SET modifiers = '{}'", false)]
    public async Task Roles_do_only_what_they_need(string role, string sql, bool allowed)
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        await connection.ExecuteAsync($"SET ROLE {role}");
        if (allowed)
        {
            await connection.ExecuteAsync(sql);
        }
        else
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(sql));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }
    }

    [Theory]
    [Trait("Req", "ING-06")]
    [InlineData("status, held_stage, held_reason, held_detail", "'held', 'parsed', 'layout', 'x'", true)]
    [InlineData("status", "'held'", false)]
    [InlineData("status, held_stage, held_reason, held_detail", "'parsed', 'parsed', 'layout', 'x'", false)]
    [InlineData("status", "'published'", false)]
    [InlineData("status, published_at, service_dates", "'published', now(), '[2026-10-01,2027-01-01)'", true)]
    [InlineData("status", "'unknown'", false)]
    public async Task Release_states_are_consistent(string columns, string values, bool allowed)
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        await connection.ExecuteAsync("INSERT INTO release.dataset VALUES ('synthetic', 'Synthetic')");
        Task Insert() => connection.ExecuteAsync(
            $"INSERT INTO release.release (dataset_id, name, year, landing_url, link, {columns}) VALUES ('synthetic', 'r', 2026, 'x', 'x', {values})");
        if (allowed)
        {
            await Insert();
        }
        else
        {
            var error = await Assert.ThrowsAsync<PostgresException>(Insert);
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        }
    }

    [Fact]
    [Trait("Req", "DB-02")]
    public async Task Two_rates_for_one_date_in_a_release_are_refused()
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        await connection.ExecuteAsync("""
            INSERT INTO release.dataset VALUES ('synthetic', 'Synthetic');
            INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
              VALUES ('x', '2026-12-08', 'x', true, true, true, true, false);
            INSERT INTO release.release (dataset_id, name, year, landing_url, link) VALUES ('synthetic', 'a', 2026, 'x', 'x'), ('synthetic', 'b', 2026, 'x', 'x');
            INSERT INTO release.artifact (release_id, file_name, landing_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
              SELECT r.id, 'x', 'x', repeat('0', 64), 1, 'import', t.id, now() FROM release.release r, release.terms t;
            """);
        Task Insert(string release, string dates) => connection.ExecuteAsync($"""
            INSERT INTO ref.rate_drug (release_id, service_dates, code, payment_limit, not_applicable, artifact_id, source_member, source_row)
            SELECT r.id, '{dates}', 'TEST-0001', 1, '{"{}"}', a.id, 'x', 1 FROM release.release r JOIN release.artifact a ON a.release_id = r.id WHERE r.name = '{release}'
            """);

        await Insert("a", "[2026-10-01,2026-11-15)");
        await Insert("a", "[2026-11-15,2027-01-01)");
        await Insert("b", "[2026-10-01,2027-01-01)");
        var error = await Assert.ThrowsAsync<PostgresException>(() => Insert("a", "[2026-12-01,2026-12-02)"));
        Assert.Equal(PostgresErrorCodes.ExclusionViolation, error.SqlState);
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("990001", true)]
    [InlineData("99A001", true)]
    [InlineData("990001A", true)]
    [InlineData("990001H0001", true)] // A CCN and a suffix, as 17 of CMS's 2026 records write it (migration 0044).
    [InlineData("990001H00012", false)]
    [InlineData("99001", false)]
    [InlineData("990001 ", false)]
    [InlineData("99a001", false)]
    [InlineData("", false)]
    public async Task A_provider_specific_file_ccn_is_kept_as_cms_writes_it_and_nothing_else(string ccn, bool allowed)
    {
        await using var connection = await _database.Source.OpenConnectionAsync(Cancel);
        await connection.ExecuteAsync("""
            INSERT INTO release.dataset VALUES ('synthetic', 'Synthetic');
            INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
              VALUES ('x', '2026-12-08', 'x', true, true, true, true, false);
            INSERT INTO release.release (dataset_id, name, year, landing_url, link) VALUES ('synthetic', 'a', 2026, 'x', 'x');
            INSERT INTO release.artifact (release_id, file_name, landing_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
              SELECT r.id, 'x', 'x', repeat('0', 64), 1, 'import', t.id, now() FROM release.release r, release.terms t;
            """);
        Task Insert() => connection.ExecuteAsync("""
            INSERT INTO ref.opps_provider (release_id, service_dates, ccn, effective, not_applicable, artifact_id, source_member, source_row)
            SELECT r.id, '[2026-07-01,)', @ccn, '2000-08-01', '{}', a.id, 'x', 1 FROM release.release r JOIN release.artifact a ON a.release_id = r.id
            """, new { ccn });
        if (allowed)
        {
            await Insert();
        }
        else
        {
            var error = await Assert.ThrowsAsync<PostgresException>(Insert);
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        }
    }
}
