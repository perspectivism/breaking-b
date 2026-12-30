using Dapper;
using Npgsql;
using Xunit;

namespace BreakingB.Database.Tests;

/// <summary>Each unit's sign-in and its group roles (DB-06, LOC-03), and what the autoscaler may read (SCL-02).</summary>
[Trait("Req", "DB-06")]
public sealed class LoginsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("bb-logins-").FullName;
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task The_verifier_is_the_one_PostgreSQL_computes_for_the_same_password_and_salt()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        var role = $"verifier_{_suffix}";
        try
        {
            await connection.ExecuteAsync($"SET password_encryption = 'scram-sha-256'; CREATE ROLE {role} PASSWORD 'correct-horse-battery'");
            var stored = await connection.ExecuteScalarAsync<string>("SELECT rolpassword FROM pg_authid WHERE rolname = @role", new { role });

            // SCRAM-SHA-256$<iterations>:<salt>$<StoredKey>:<ServerKey>
            var salt = Convert.FromBase64String(stored!.Split('$')[1].Split(':')[1]);
            Assert.Equal(stored, Logins.Verifier("correct-horse-battery", salt));
        }
        finally
        {
            await connection.ExecuteAsync($"DROP ROLE IF EXISTS {role}");
        }
    }

    [Fact]
    [Trait("Req", "LOC-03")]
    public async Task Each_unit_gets_its_roles_and_a_reset_password_replaces_the_old()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        var api = $"bb_api_{_suffix}";
        var scaler = $"bb_scaler_{_suffix}";
        var file = Path.Combine(_directory, "api");
        var scalerFile = Path.Combine(_directory, "scaler");
        await File.WriteAllTextAsync(file, "first-generated-password\n", Cancel);
        await File.WriteAllTextAsync(scalerFile, "scaler-generated-password", Cancel);
        var logins = Logins.Read(key => key switch
        {
            "Database:Logins:api:Name" => api,
            "Database:Logins:api:PasswordFile" => file,
            "Database:Logins:scaler:Name" => scaler,
            "Database:Logins:scaler:PasswordFile" => scalerFile,
            _ => null,
        });

        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        try
        {
            await Logins.EnsureAsync(database.Source, _ => throw new InvalidOperationException("No Entra principal here."), logins, Cancel);
            var first = await PasswordAsync(connection, api);
            Assert.StartsWith("SCRAM-SHA-256$4096:", first, StringComparison.Ordinal);
            Assert.True(await connection.ExecuteScalarAsync<bool>("SELECT rolcanlogin FROM pg_roles WHERE rolname = @api", new { api }));

            Assert.Equal(Logins.UnitRoles["api"], await RolesAsync(connection, api));
            Assert.Equal(["queue_reader"], await RolesAsync(connection, scaler));

            // A reset writes a new password file; the next migration run replaces the old verifier.
            await File.WriteAllTextAsync(file, "second-generated-password", Cancel);
            await Logins.EnsureAsync(database.Source, _ => throw new InvalidOperationException("No Entra principal here."), logins, Cancel);
            var second = await PasswordAsync(connection, api);
            Assert.NotEqual(first, second);
            var salt = Convert.FromBase64String(second.Split('$')[1].Split(':')[1]);
            Assert.Equal(second, Logins.Verifier("second-generated-password", salt));
        }
        finally
        {
            await connection.ExecuteAsync($"DROP OWNED BY {api}, {scaler}; DROP ROLE IF EXISTS {api}; DROP ROLE IF EXISTS {scaler}");
        }
    }

    [Theory]
    [InlineData("Database:Logins:api:ObjectId", "not-a-guid", "not an object ID")]
    [InlineData("Database:Logins:api:ObjectType", "user", "does not fit")]
    [InlineData("Database:Readers:0:Name", "Operators", "Database:Readers:0 needs either ObjectId")]
    [InlineData("Database:Logins:worker:Name", "worker", "either ObjectId (Entra) or PasswordFile (Compose)")]
    public void A_login_that_cannot_be_made_stops_the_migration(string key, string value, string expected)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Database:Logins:api:Name"] = "api",
            ["Database:Logins:api:ObjectId"] = "00000000-0000-0000-0000-000000000000",
            [key] = value,
        };
        var e = Assert.Throws<InvalidOperationException>(() => Logins.Read(settings.GetValueOrDefault));
        Assert.Contains(expected, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void People_read_through_Entra_as_users_or_groups()
    {
        var logins = Logins.Read(key => key switch
        {
            "Database:Readers:0:Name" => "Database readers",
            "Database:Readers:0:ObjectId" => "00000000-0000-0000-0000-000000000000",
            "Database:Readers:0:ObjectType" => "group",
            _ => null,
        });
        var reader = Assert.Single(logins);
        Assert.Equal(("reader", "group"), (reader.Unit, reader.ObjectType));
        Assert.Equal(["people_reader"], Logins.UnitRoles[reader.Unit]);
    }

    [Fact]
    [Trait("Req", "SCL-02")]
    public async Task The_autoscaler_counts_queued_jobs_and_reconciliations_expired_leases_and_waiting_requests_and_reads_nothing_else()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await using var connection = await database.Source.OpenConnectionAsync(Cancel);

        // Synthetic jobs: one per state, plus a running job whose lease expired and a queued one that expired.
        await connection.ExecuteAsync(
            """
            INSERT INTO job.job (owner, format, state, created_at, expires_at, lease_expires, upload_key)
            SELECT 'synthetic', 'csv', s, now(), now() + interval '1 day', l, decode(repeat('00', 32), 'hex')
            FROM (VALUES ('validating', NULL::timestamptz), ('rejected', NULL), ('review', NULL), ('queued', NULL),
                         ('running', now() + interval '1 minute'), ('running', now() - interval '1 minute'),
                         ('complete', NULL), ('failed', NULL)) AS v(s, l);
            INSERT INTO job.job (owner, format, state, created_at, expires_at, upload_key)
            VALUES ('synthetic', 'csv', 'queued', now() - interval '2 days', now() - interval '1 day', decode(repeat('00', 32), 'hex'));
            -- Reconciliations: queued and expired on the complete job count; queued on a job in review waits for pricing.
            INSERT INTO job.reconciliation (job_id, state, queued_at, lease_expires)
            SELECT id, 'queued', now(), NULL FROM job.job WHERE state IN ('complete', 'review');
            INSERT INTO job.job (owner, format, state, created_at, expires_at, upload_key)
            VALUES ('synthetic', '837p', 'complete', now(), now() + interval '1 day', decode(repeat('00', 32), 'hex'));
            INSERT INTO job.reconciliation (job_id, state, queued_at, lease_expires)
            SELECT id, 'running', now(), now() - interval '1 minute' FROM job.job WHERE state = 'complete' AND NOT EXISTS (SELECT FROM job.reconciliation r WHERE r.job_id = job.job.id);
            INSERT INTO ops.cpt_removal (requested_by) VALUES ('synthetic'), ('synthetic');
            INSERT INTO release.cpt_removal_outcome (removal_id, detail) SELECT id, 'Done.' FROM ops.cpt_removal LIMIT 1;
            """);

        await connection.ExecuteAsync("SET ROLE queue_reader");
        Assert.Equal(4, await connection.ExecuteScalarAsync<long>(Queues.WaitingJobs));
        Assert.Equal(1, await connection.ExecuteScalarAsync<long>(Queues.WaitingRequests));
        Assert.Equal(1, await connection.ExecuteScalarAsync<long>(Queues.DueEmbedding));

        var refused = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteScalarAsync<string>("SELECT owner FROM job.job LIMIT 1"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    private static async Task<string> PasswordAsync(NpgsqlConnection connection, string role) =>
        (await connection.ExecuteScalarAsync<string>("SELECT rolpassword FROM pg_authid WHERE rolname = @role", new { role }))!;

    private static async Task<string[]> RolesAsync(NpgsqlConnection connection, string role) =>
        [.. await connection.QueryAsync<string>(
            "SELECT g.rolname::text FROM pg_auth_members m JOIN pg_roles g ON g.oid = m.roleid JOIN pg_roles u ON u.oid = m.member WHERE u.rolname = @role ORDER BY 1",
            new { role })];
}
