using System.Reflection;
using DbUp;
using DbUp.Engine;
using Npgsql;

namespace BreakingB.Database;

/// <summary>Applies the embedded migrations, one runner at a time (ADR 0007).</summary>
public static class Migrator
{
    /// <summary>Scripts with this suffix run without a transaction and must be safe to run again.</summary>
    public const string NoTransactionSuffix = ".notx.sql";

    // Any constant works, as long as every version of the application uses the same one.
    private const long LockKey = 0x42_42_4D_49_47; // "BBMIG"

    public static IReadOnlyList<SqlScript> EmbeddedScripts { get; } = LoadScripts();

    public static Task MigrateAsync(string connectionString, TimeSpan lockTimeout, CancellationToken cancellationToken) =>
        MigrateAsync(connectionString, EmbeddedScripts, lockTimeout, cancellationToken);

    public static async Task MigrateAsync(
        string connectionString, IReadOnlyList<SqlScript> scripts, TimeSpan lockTimeout, CancellationToken cancellationToken)
    {
        await using var source = NpgsqlDataSource.Create(connectionString);
        await MigrateAsync(source, scripts, lockTimeout, cancellationToken);
    }

    /// <summary>Migrates through <paramref name="source"/>, which may sign in with a token (<see cref="DatabaseSource"/>).</summary>
    public static Task MigrateAsync(NpgsqlDataSource source, TimeSpan lockTimeout, CancellationToken cancellationToken) =>
        MigrateAsync(source, EmbeddedScripts, lockTimeout, cancellationToken);

    public static async Task MigrateAsync(
        NpgsqlDataSource source, IReadOnlyList<SqlScript> scripts, TimeSpan lockTimeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(scripts);

        // Disposing the connection releases the lock.
        await using var connection = await source.OpenConnectionAsync(cancellationToken);
        await TakeLockAsync(connection, lockTimeout, cancellationToken);

        // One engine per script keeps the two kinds in order with each other.
        foreach (var script in scripts.OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            var builder = DeployChanges.To.PostgresqlDatabase(new DbUp.Postgresql.PostgresqlConnectionManager(source))
                .WithScripts(script)
                .WithVariablesDisabled()
                // No limit: converting a large table takes longer than the 30 seconds a query gets, and more on a slow disk.
                .WithExecutionTimeout(TimeSpan.Zero)
                .LogToNowhere();
            builder = script.Name.EndsWith(NoTransactionSuffix, StringComparison.Ordinal)
                ? builder.WithoutTransaction()
                : builder.WithTransactionPerScript();

            var result = builder.Build().PerformUpgrade();
            if (!result.Successful)
            {
                throw new InvalidOperationException($"Migration {script.Name} failed.", result.Error);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        // Audit logging (SEC-15), on every run: the server loads pgaudit only after the restart that follows turning it on,
        // so a run before that restart creates nothing and a later run catches up. pgaudit refuses to be created unless
        // loaded; that refusal is only a notice.
        await using var audit = new NpgsqlCommand(
            """
            DO $$
            BEGIN
              IF EXISTS (SELECT 1 FROM pg_available_extensions WHERE name = 'pgaudit') THEN
                BEGIN
                  CREATE EXTENSION IF NOT EXISTS pgaudit;
                EXCEPTION WHEN OTHERS THEN
                  RAISE NOTICE 'pgaudit is not loaded yet: %', SQLERRM;
                END;
              END IF;
            END
            $$
            """,
            connection);
        await audit.ExecuteNonQueryAsync(cancellationToken);
    }

    // Polled: waiting inside pg_advisory_lock deadlocks with a concurrent index build (ADR 0007).
    private static async Task TakeLockAsync(NpgsqlConnection connection, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        await using var attempt = new NpgsqlCommand("SELECT pg_try_advisory_lock($1)", connection);
        attempt.Parameters.AddWithValue(LockKey);
        while (await attempt.ExecuteScalarAsync(cancellationToken) is not true)
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Another migration held the lock for too long.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }
    }

    private static List<SqlScript> LoadScripts()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var scripts = new List<SqlScript>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            scripts.Add(new SqlScript(name, reader.ReadToEnd()));
        }

        return scripts;
    }
}
