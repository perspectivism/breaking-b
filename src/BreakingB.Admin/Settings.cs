using System.Text.Json;
using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>Reads and saves settings, with an audit entry for every change.</summary>
public static class Settings
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Takes the setup turn in the transaction, so that two Admins finishing setup at once go one after the other, and
    /// says whether setup is finished (ADM-10). The turn ends with the transaction.
    /// </summary>
    public static async Task<bool> TakeSetupTurnAsync(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('breakingb.setup', 0))", transaction: transaction);
        return (await ReadAsync<SetupState>(connection, SetupState.Key)).Complete;
    }

    /// <summary>The saved settings, or the defaults.</summary>
    public static async Task<T> ReadAsync<T>(NpgsqlConnection connection, string key)
        where T : new()
    {
        var json = await connection.QuerySingleOrDefaultAsync<string>("SELECT value::text FROM ops.setting WHERE key = @key", new { key });
        return json is null ? new T() : JsonSerializer.Deserialize<T>(json, Json) ?? new T();
    }

    public static async Task SaveAsync<T>(NpgsqlConnection connection, string key, T value, string actor)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        await SaveAsync(connection, key, value, actor, transaction);
        await transaction.CommitAsync();
    }

    /// <summary>Saves within the caller's transaction, with its audit entry.</summary>
    public static Task SaveAsync<T>(NpgsqlConnection connection, string key, T value, string actor, NpgsqlTransaction transaction) =>
        connection.ExecuteAsync(
            """
            INSERT INTO ops.audit_entry (actor, action, subject, old_value, new_value)
            VALUES (@actor, 'change setting', @key, (SELECT value FROM ops.setting WHERE key = @key), @json::jsonb);

            INSERT INTO ops.setting (key, value, updated_by) VALUES (@key, @json::jsonb, @actor)
            ON CONFLICT (key) DO UPDATE SET value = excluded.value, updated_at = now(), updated_by = excluded.updated_by;
            """,
            new { actor, key, json = JsonSerializer.Serialize(value, Json) },
            transaction);
}
