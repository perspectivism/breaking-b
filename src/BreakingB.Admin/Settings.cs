using System.Text.Json;
using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>Reads and saves settings, with an audit entry for every change.</summary>
public static class Settings
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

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
        await connection.ExecuteAsync(
            """
            INSERT INTO ops.audit_entry (actor, action, subject, old_value, new_value)
            VALUES (@actor, 'change setting', @key, (SELECT value FROM ops.setting WHERE key = @key), @json::jsonb);

            INSERT INTO ops.setting (key, value, updated_by) VALUES (@key, @json::jsonb, @actor)
            ON CONFLICT (key) DO UPDATE SET value = excluded.value, updated_at = now(), updated_by = excluded.updated_by;
            """,
            new { actor, key, json = JsonSerializer.Serialize(value, Json) },
            transaction);
        await transaction.CommitAsync();
    }
}
