using Npgsql;

namespace BreakingB.Database;

/// <summary>
/// The one way every unit opens the database (IAM-08, LOC-03). <c>Database:Authentication</c> chooses how it signs in:
/// <c>Entra</c> uses a token for the pod's workload identity as the password (Azure, no password exists);
/// <c>PasswordFile</c> reads the password from the file <c>Database:PasswordFile</c> names (the local Compose stack, whose
/// credentials live in a Docker volume) and is refused in Production; anything else uses the connection string as given
/// (disposable test databases, which need no password).
/// </summary>
public static class DatabaseSource
{
    public const string Entra = "Entra";
    public const string PasswordFile = "PasswordFile";

    // The audience Azure Database for PostgreSQL accepts (learn.microsoft.com/azure/postgresql/security/security-entra-configure, retrieved 2026-12-11).
    private static readonly string[] Scopes = ["https://ossrdbms-aad.database.windows.net/.default"];

    /// <summary>
    /// Builds the data source. <paramref name="setting"/> reads configuration keys such as <c>Database:Authentication</c>;
    /// <paramref name="production"/> says whether the unit runs as Production.
    /// </summary>
    public static NpgsqlDataSource Create(string connectionString, Func<string, string?> setting, bool production)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var builder = new NpgsqlDataSourceBuilder(connectionString);

        // Neither database Breaking B runs on signs in with Kerberos: Azure Database for PostgreSQL offers PostgreSQL and
        // Microsoft Entra sign-in, and Azure connections are encrypted with TLS (SEC-14). Trying Kerberos encryption first
        // only makes .NET print an error about the Kerberos library the image leaves out, then connect without it.
        builder.ConnectionStringBuilder.GssEncryptionMode = GssEncryptionMode.Disable;
        switch (setting("Database:Authentication"))
        {
            case var mode when string.Equals(mode, Entra, StringComparison.OrdinalIgnoreCase):
                if (builder.ConnectionStringBuilder.SslMode != SslMode.VerifyFull)
                {
                    throw new InvalidOperationException("Entra database sign-in needs SSL Mode=VerifyFull in the connection string (SEC-14).");
                }

                // Azure.Identity keeps each token until shortly before it expires, so asking per new connection is cheap.
                if (Environment.GetEnvironmentVariable("AZURE_FEDERATED_TOKEN_FILE") is not { Length: > 0 })
                {
                    throw new InvalidOperationException("Entra database sign-in needs a workload identity: AZURE_FEDERATED_TOKEN_FILE is not set.");
                }

                var credential = new Azure.Identity.WorkloadIdentityCredential();
                builder.UsePasswordProvider(
                    _ => credential.GetToken(new Azure.Core.TokenRequestContext(Scopes), default).Token,
                    async (_, cancellationToken) => (await credential.GetTokenAsync(new Azure.Core.TokenRequestContext(Scopes), cancellationToken)).Token);
                break;
            case var mode when string.Equals(mode, PasswordFile, StringComparison.OrdinalIgnoreCase):
                if (production)
                {
                    throw new InvalidOperationException("Database password files are for the local Compose stack, and this is Production. Use Entra sign-in, or set the environment to Development.");
                }

                var file = setting("Database:PasswordFile") is { Length: > 0 } path ? path : throw new InvalidOperationException("Database:PasswordFile is not set.");
                if (builder.ConnectionStringBuilder.Password is { Length: > 0 })
                {
                    throw new InvalidOperationException("The connection string holds a password; with a password file it must not.");
                }

                // Read for each new connection, so a reset of the local credentials needs only a restart of the database.
                builder.UsePasswordProvider(_ => Read(file), async (_, cancellationToken) => (await File.ReadAllTextAsync(file, cancellationToken)).TrimEnd('\r', '\n'));
                break;
            case { Length: > 0 } mode:
                throw new InvalidOperationException($"Database:Authentication is {mode}; use {Entra} or {PasswordFile}, or leave it unset.");
            default:
                break;
        }

        return builder.Build();
    }

    /// <summary>
    /// Whether a process without a web host runs as Production, read as the web host reads it: ASPNETCORE_ENVIRONMENT,
    /// then DOTNET_ENVIRONMENT, and Production when neither is set.
    /// </summary>
    public static bool IsProduction(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var name = environment("ASPNETCORE_ENVIRONMENT") is { Length: > 0 } web ? web : environment("DOTNET_ENVIRONMENT");
        return string.IsNullOrEmpty(name) || string.Equals(name, "Production", StringComparison.OrdinalIgnoreCase);
    }

    private static string Read(string file) => File.ReadAllText(file).TrimEnd('\r', '\n');
}
