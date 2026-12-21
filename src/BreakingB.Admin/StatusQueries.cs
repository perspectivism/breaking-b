using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>What the Status page reads about ingestion (ADM-06): when each dataset was checked, held releases, open notices and firing alerts.</summary>
public static class StatusQueries
{
    public static async Task<IReadOnlyList<(string Id, DateTimeOffset? CheckedAt)>> CheckedAsync(NpgsqlConnection connection) =>
        [.. (await connection.QueryAsync<(string Id, DateTime? CheckedAt)>("SELECT id, checked_at FROM release.dataset ORDER BY id"))
            .Select(d => (d.Id, d.CheckedAt is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : (DateTimeOffset?)null))];

    /// <summary>Held releases and open notices, for the banner an Admin sees on every page (ING-07, ING-14).</summary>
    public static async Task<(int Held, int Notices)> AttentionAsync(NpgsqlConnection connection) =>
        await connection.QuerySingleAsync<(int, int)>(
            """
            SELECT (SELECT count(*)::int FROM release.release WHERE status = 'held'),
              (SELECT count(*)::int FROM release.notice WHERE resolved_at IS NULL) + (SELECT count(*)::int FROM ops.alert WHERE resolved_at IS NULL)
            """);

    /// <summary>Held releases by the reason they are held.</summary>
    public static async Task<IReadOnlyList<(string? Reason, int Count)>> HeldAsync(NpgsqlConnection connection) =>
        [.. await connection.QueryAsync<(string? Reason, int Count)>(
            "SELECT held_reason, count(*)::int FROM release.release WHERE status = 'held' GROUP BY held_reason ORDER BY held_reason")];

    public static async Task<IReadOnlyList<(string Kind, string Message)>> OpenNoticesAsync(NpgsqlConnection connection) =>
        [.. await connection.QueryAsync<(string, string)>("SELECT kind, message FROM release.notice WHERE resolved_at IS NULL ORDER BY at")];

    /// <summary>
    /// The releases in use whose last checks found something critical or worth a warning (ADR 0060), worst first, with
    /// whether a critical finding still waits for an Admin to keep the release or roll it back.
    /// </summary>
    public static async Task<IReadOnlyList<(string Dataset, string Title, string Name, string Severity, bool Open)>> FindingsAsync(NpgsqlConnection connection) =>
        [.. await connection.QueryAsync<(string, string, string, string, bool)>(
            """
            SELECT r.dataset_id, d.title, r.name, min(v.severity),
              EXISTS (SELECT FROM release.notice n WHERE n.release_id = r.id AND n.kind = 'findings' AND n.resolved_at IS NULL)
            FROM release.active_releases() a JOIN release.release r USING (id) JOIN release.dataset d ON d.id = r.dataset_id
            JOIN LATERAL (SELECT DISTINCT ON (check_name) severity FROM release.validation_result
                          WHERE release_id = r.id ORDER BY check_name, id DESC) v ON v.severity IN ('critical', 'warning')
            GROUP BY r.id, r.dataset_id, d.title, r.name
            ORDER BY min(v.severity), d.title, r.name -- critical sorts before warning
            """)];

    /// <summary>The alerts firing in Prometheus (OBS-05), oldest first, as their notice text.</summary>
    public static async Task<IReadOnlyList<string>> OpenAlertsAsync(NpgsqlConnection connection) =>
        [.. await connection.QueryAsync<string>(
            "SELECT summary || ' (alert ' || name || ')' FROM ops.alert WHERE resolved_at IS NULL ORDER BY started_at")];
}
