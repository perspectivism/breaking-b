using System.Text.Json;
using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>One audited Admin action: who, by Entra object ID, when, and the old and new values (ADM-08).</summary>
public sealed record AuditEntry(long Id, DateTimeOffset At, string Actor, string Action, string Subject, JsonElement? OldValue, JsonElement? NewValue);

/// <summary>Writes and reads the audit log. Entries are only ever added.</summary>
public static class Audit
{
    public const int PageSize = 100;

    public static Task AddAsync(NpgsqlConnection connection, string actor, string action, string subject, object? oldValue = null, object? newValue = null, NpgsqlTransaction? transaction = null) =>
        connection.ExecuteAsync(
            "INSERT INTO ops.audit_entry (actor, action, subject, old_value, new_value) VALUES (@actor, @action, @subject, @old::jsonb, @new::jsonb)",
            new { actor, action, subject, old = Json(oldValue), @new = Json(newValue) },
            transaction);

    /// <summary>
    /// The newest entries first, filtered by time, actor and action; <paramref name="before"/> pages back. One more than
    /// <see cref="PageSize"/> says that another page follows.
    /// </summary>
    public static async Task<IReadOnlyList<AuditEntry>> ReadAsync(
        NpgsqlConnection connection, DateTimeOffset? from, DateTimeOffset? to, string? actor, string? action, long? before)
    {
        var rows = await connection.QueryAsync<(long Id, DateTime At, string Actor, string Action, string Subject, string? Old, string? New)>(
            """
            SELECT id, at, actor, action, subject, old_value::text, new_value::text FROM ops.audit_entry
            WHERE (@from::timestamptz IS NULL OR at >= @from) AND (@to::timestamptz IS NULL OR at < @to)
              AND (@actor::text IS NULL OR actor = @actor) AND (@action::text IS NULL OR action = @action)
              AND (@before::bigint IS NULL OR id < @before)
            ORDER BY id DESC LIMIT @count
            """,
            new { from, to, actor, action, before, count = PageSize + 1 });
        return [.. rows.Select(r => new AuditEntry(r.Id, new DateTimeOffset(r.At, TimeSpan.Zero), r.Actor, r.Action, r.Subject, Parse(r.Old), Parse(r.New)))];
    }

    /// <summary>The actions recorded so far, for the filter.</summary>
    public static async Task<IReadOnlyList<string>> ActionsAsync(NpgsqlConnection connection) =>
        [.. await connection.QueryAsync<string>("SELECT DISTINCT action FROM ops.audit_entry ORDER BY action")];

    private static string? Json(object? value) => value is null ? null : JsonSerializer.Serialize(value, SettingsSections.Strict);

    private static JsonElement? Parse(string? json) => json is null ? null : JsonDocument.Parse(json).RootElement.Clone();
}
