using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;

namespace BreakingB.Database;

/// <summary>One sign-in for a running unit or a person, and the group roles it gets (DB-06).</summary>
/// <param name="Unit">api, worker, ingest, scaler, or reader for people who use <c>db-connect.sh</c>.</param>
/// <param name="Name">The PostgreSQL role name; for Entra, the name the principal signs in with.</param>
/// <param name="ObjectId">The Entra object ID; set for Entra principals only.</param>
/// <param name="ObjectType">For Entra: service, user or group.</param>
/// <param name="PasswordFile">For the local Compose stack: the file holding the generated password.</param>
public sealed record Login(string Unit, string Name, string? ObjectId, string ObjectType, string? PasswordFile);

/// <summary>
/// Creates each unit's sign-in after the migrations, with only its group roles (DB-06, IAM-08, LOC-03). The migration
/// Job runs it as the server's administrator: in Azure an Entra principal is created for each workload identity, and in
/// the Compose stack a password role whose password is sent only as a SCRAM verifier, never as text.
/// </summary>
public static class Logins
{
    /// <summary>Each unit's group roles: the table in the database design.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> UnitRoles = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["api"] = ["app_reader", "jobs_writer", "ledger_writer", "ops_reader", "ops_writer"],
        ["ingest"] = ["app_reader", "ingestion_writer", "ledger_writer", "ops_reader"],
        ["reader"] = ["people_reader"],
        ["scaler"] = ["queue_reader"],
        ["worker"] = ["app_reader", "jobs_writer", "ops_reader"],
    };

    private static readonly string[] Units = ["api", "ingest", "scaler", "worker"];
    private static readonly string[] EntraTypes = ["group", "service", "user"];
    private const int MaxReaders = 20;

    /// <summary>
    /// Reads <c>Database:Logins:&lt;unit&gt;:Name</c> with <c>ObjectId</c> (Entra) or <c>PasswordFile</c> (Compose), and
    /// people's read-only sign-ins as <c>Database:Readers:&lt;n&gt;:Name</c> with <c>ObjectId</c> and <c>ObjectType</c>
    /// (user or group), or, in the Compose stack, a <c>PasswordFile</c>.
    /// </summary>
    public static IReadOnlyList<Login> Read(Func<string, string?> setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var logins = new List<Login>();
        foreach (var unit in Units)
        {
            if (Login(setting, $"Database:Logins:{unit}", unit, "service") is { } login)
            {
                logins.Add(login);
            }
        }

        for (var i = 0; i < MaxReaders; i++)
        {
            if (Login(setting, $"Database:Readers:{i}", "reader", "user") is { } reader)
            {
                logins.Add(reader);
            }
        }

        return logins;
    }

    /// <summary>
    /// Creates or updates each sign-in. <paramref name="open"/> opens a database by name: Entra principals are created
    /// in <c>postgres</c>, as Azure requires; group roles are granted in the application's database.
    /// </summary>
    public static async Task EnsureAsync(NpgsqlDataSource database, Func<string, NpgsqlDataSource> open, IReadOnlyList<Login> logins, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(logins);
        if (logins.Count == 0)
        {
            return;
        }

        if (logins.Any(l => l.ObjectId is not null))
        {
            // Azure: pgaadauth_* "must be run on the Postgres database" (learn.microsoft.com/azure/postgresql/security/security-connect-with-managed-identity, retrieved 2026-12-11).
            await using var postgres = open("postgres");
            await using var connection = await postgres.OpenConnectionAsync(cancellationToken);
            var existing = (await connection.QueryAsync<(string Name, string ObjectId)>(
                "SELECT rolname::text, objectid FROM pg_catalog.pgaadauth_list_principals(false)")).ToDictionary(p => p.Name, p => p.ObjectId, StringComparer.Ordinal);
            foreach (var login in logins.Where(l => l.ObjectId is not null))
            {
                if (existing.TryGetValue(login.Name, out var objectId))
                {
                    if (!string.Equals(objectId, login.ObjectId, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException($"The role {login.Name} belongs to another Entra object. Remove it, or choose another name.");
                    }

                    continue;
                }

                await connection.ExecuteAsync(new CommandDefinition(
                    "SELECT * FROM pg_catalog.pgaadauth_create_principal_with_oid(@Name, @ObjectId, @ObjectType, false, false)",
                    login,
                    cancellationToken: cancellationToken));
            }
        }

        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            foreach (var login in logins)
            {
                if (login.PasswordFile is { } file)
                {
                    var verifier = Verifier(await ReadPasswordAsync(file, cancellationToken));
                    var exists = await connection.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT FROM pg_roles WHERE rolname = @Name)", login);
                    await ExecuteFormattedAsync(connection, exists ? "ALTER ROLE %I WITH LOGIN PASSWORD %L" : "CREATE ROLE %I WITH LOGIN PASSWORD %L", login.Name, verifier);
                }

                foreach (var role in UnitRoles[login.Unit])
                {
                    await ExecuteFormattedAsync(connection, "GRANT %I TO %I", role, login.Name);
                }
            }
        }
    }

    /// <summary>
    /// A SCRAM-SHA-256 verifier for <paramref name="password"/>, in the form PostgreSQL stores
    /// (postgresql.org/docs/current/catalog-pg-authid.html; RFC 7677), so the password itself never reaches the server.
    /// </summary>
    public static string Verifier(string password, byte[]? salt = null)
    {
        const int iterations = 4096;
        salt ??= RandomNumberGenerator.GetBytes(16);
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        var clientKey = HMACSHA256.HashData(salted, "Client Key"u8);
        var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
        return $"SCRAM-SHA-256${iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(SHA256.HashData(clientKey))}:{Convert.ToBase64String(serverKey)}";
    }

    private static Login? Login(Func<string, string?> setting, string prefix, string unit, string defaultType)
    {
        if (setting($"{prefix}:Name") is not { Length: > 0 } name)
        {
            return null;
        }

        if (name.Length > 63 || name.Any(char.IsControl))
        {
            throw new InvalidOperationException($"{prefix}:Name is not a role name PostgreSQL keeps whole.");
        }

        var objectId = setting($"{prefix}:ObjectId") is { Length: > 0 } id ? id : null;
        var file = setting($"{prefix}:PasswordFile") is { Length: > 0 } path ? path : null;
        if ((objectId is null) == (file is null))
        {
            throw new InvalidOperationException($"{prefix} needs either ObjectId (Entra) or PasswordFile (Compose).");
        }

        if (objectId is not null && !Guid.TryParse(objectId, out _))
        {
            throw new InvalidOperationException($"{prefix}:ObjectId is not an object ID.");
        }

        var type = setting($"{prefix}:ObjectType") is { Length: > 0 } t ? t : defaultType;
        if (objectId is not null && (!EntraTypes.Contains(type, StringComparer.Ordinal) || (unit != "reader" && type != "service") || (unit == "reader" && type == "service")))
        {
            throw new InvalidOperationException($"{prefix}:ObjectType {type} does not fit; units are services, people are users or groups.");
        }

        return new Login(unit, name, objectId, type, file);
    }

    private static async Task<string> ReadPasswordAsync(string file, CancellationToken cancellationToken)
    {
        var password = (await File.ReadAllTextAsync(file, cancellationToken)).TrimEnd('\r', '\n');
        return password.Length >= 16 ? password : throw new InvalidOperationException($"The password in {file} is shorter than 16 characters.");
    }

    // Names and the verifier are quoted by PostgreSQL's own format(), since utility statements take no parameters.
    private static async Task ExecuteFormattedAsync(NpgsqlConnection connection, string template, string first, string second)
    {
        var statement = await connection.ExecuteScalarAsync<string>("SELECT format(@template, @first, @second)", new { template, first, second });
        await connection.ExecuteAsync(statement!);
    }
}
