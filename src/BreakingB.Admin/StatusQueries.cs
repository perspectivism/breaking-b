using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>What the Status page reads about ingestion (ADM-06): when each dataset was checked, held releases, open notices and firing alerts.</summary>
public static class StatusQueries
{
    public static async Task<IReadOnlyList<(string Id, DateTimeOffset? CheckedAt)>> CheckedAsync(NpgsqlConnection connection) =>
        [.. (await connection.QueryAsync<(string Id, DateTime? CheckedAt)>("SELECT id, checked_at FROM release.dataset ORDER BY id"))
            .Select(d => (d.Id, d.CheckedAt is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : (DateTimeOffset?)null))];

    /// <summary>
    /// Datasets whose last check failed with no notice of their own, such as one about a page that did not answer: the
    /// Status page is where the load's message sends people for it (ING-14).
    /// </summary>
    public static async Task<IReadOnlyList<(string Id, string Title)>> UncheckedAsync(NpgsqlConnection connection) =>
        [.. await connection.QueryAsync<(string, string)>(
            """
            SELECT id, title FROM release.dataset d WHERE loadable AND failed_runs > 0
              AND NOT EXISTS (SELECT FROM release.notice n WHERE n.dataset_id = d.id AND n.kind = 'landing_page' AND n.resolved_at IS NULL)
            ORDER BY title
            """)];

    // Held releases that ask something of an Admin: not those that wait to be checked again by themselves.
    private const string Held = "status = 'held' AND (held_reason = 'approval' OR dataset_id <> ALL (@loading))";

    /// <summary>
    /// Held releases that need an Admin, and open notices about anything else, for the banner an Admin sees on every page
    /// (ING-07, ING-14). A held release has a notice of its own, so it is counted once. The licenses are those whose text
    /// could not be read during setup and has been since, and that nobody has accepted (ADM-10).
    /// </summary>
    public static async Task<(int Held, int Notices, int Licenses)> AttentionAsync(NpgsqlConnection connection) =>
        await connection.QuerySingleAsync<(int, int, int)>(
            $"""
            SELECT (SELECT count(*)::int FROM release.release WHERE {Held}),
              (SELECT count(*)::int FROM release.notice WHERE resolved_at IS NULL AND kind NOT IN ('findings', 'held')) + (SELECT count(*)::int FROM release.notice n WHERE {Releases.Undismissed}) + (SELECT count(*)::int FROM ops.alert WHERE resolved_at IS NULL),
              (SELECT count(*)::int FROM (SELECT license FROM release.license_text GROUP BY license
                 HAVING min(first_read_at) > (SELECT updated_at FROM ops.setting WHERE key = @setup)) late
               WHERE NOT EXISTS (SELECT FROM ops.license_acceptance a WHERE a.license = late.license))
            """,
            new { loading = await Releases.LoadingAsync(connection), setup = SetupState.Key });

    /// <summary>Held releases that need an Admin: each one's dataset, name and why it is held.</summary>
    public static async Task<IReadOnlyList<(string Dataset, string Name, string? Reason)>> HeldReleasesAsync(NpgsqlConnection connection) =>
        [.. await connection.QueryAsync<(string, string, string?)>(
            $"SELECT dataset_id, name, held_reason FROM release.release WHERE {Held} ORDER BY dataset_id, name",
            new { loading = await Releases.LoadingAsync(connection) })];

    public static async Task<IReadOnlyList<(string Kind, string Message)>> OpenNoticesAsync(NpgsqlConnection connection) =>
        [.. await connection.QueryAsync<(string, string)>(
            $"""
            SELECT kind, message FROM release.notice n WHERE resolved_at IS NULL AND (kind <> 'findings' OR ({Releases.Undismissed}))
              AND (kind <> 'held' OR release_id IS NULL OR EXISTS (SELECT FROM release.release r WHERE r.id = n.release_id AND {Held.Replace("dataset_id", "r.dataset_id", StringComparison.Ordinal)}))
            ORDER BY at
            """,
            new { loading = await Releases.LoadingAsync(connection) })];

    /// <summary>
    /// The releases in use whose last checks found something critical or worth a warning (ADR 0060), worst first, with
    /// whether the note about a critical finding still shows (ADR 0072).
    /// </summary>
    public static async Task<IReadOnlyList<(string Dataset, string Title, string Name, string Severity, bool Open)>> FindingsAsync(NpgsqlConnection connection) =>
        [.. await connection.QueryAsync<(string, string, string, string, bool)>(
            $"""
            SELECT r.dataset_id, d.title, r.name, min(v.severity),
              EXISTS (SELECT FROM release.notice n WHERE n.release_id = r.id AND {Releases.Undismissed})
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
