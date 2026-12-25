using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>The last check for new files an Admin asked for (ADM-06).</summary>
/// <param name="FinishedAt">Null while ingestion has not finished it.</param>
/// <param name="Detail">What it came to, in a sentence.</param>
/// <param name="Progress">How far it is; null once it has finished.</param>
public sealed record FileCheck(DateTimeOffset RequestedAt, DateTimeOffset? FinishedAt, string? Detail, FileCheckProgress? Progress);

/// <param name="Done">How many datasets were checked since it was asked for.</param>
/// <param name="Total">How many it checks: every dataset an Admin has not paused.</param>
/// <param name="Current">The title of the one being checked; null before the first is done, and once all are.</param>
public sealed record FileCheckProgress(int Done, int Total, string? Current);

/// <summary>Check for new files now (ADM-06): every dataset at once, rather than each at its next scheduled check.</summary>
public static class FileChecks
{
    /// <summary>Asks ingestion for a check; one already waiting or running serves everyone who asks meanwhile.</summary>
    public static async Task RequestAsync(NpgsqlConnection connection, string actor)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtext('file check'))", transaction: transaction);
        if (await LastAsync(connection, transaction) is not { FinishedAt: null })
        {
            await connection.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by, scope) VALUES (@actor, 'check')", new { actor }, transaction);
            await Audit.AddAsync(connection, actor, "check for new files", "all datasets", transaction: transaction);
        }

        await transaction.CommitAsync();
    }

    public static async Task<FileCheck?> ReadAsync(NpgsqlConnection connection) =>
        await LastAsync(connection) is { } last ? last.FinishedAt is null ? last with { Progress = await ProgressAsync(connection, last.RequestedAt) } : last : null;

    // Datasets are checked in the order of a load, so one that comes before a dataset already checked, and has no time of
    // its own because it failed, is done too.
    private static async Task<FileCheckProgress> ProgressAsync(NpgsqlConnection connection, DateTimeOffset since)
    {
        var datasets = (await LoadProgress.DatasetsAsync(connection)).OrderBy(d => LoadProgress.OrderOf(d.Id)).ThenBy(d => d.Id, StringComparer.Ordinal).ToList();
        var times = (await connection.QueryAsync<(string Id, DateTime At, bool Failed)>(
            "SELECT id, coalesce(checked_at, '-infinity'), failed_runs > 0 FROM release.dataset")).ToDictionary(d => d.Id, d => (At: Utc(d.At), d.Failed));
        var last = datasets.FindLastIndex(d => times[d.Id].At >= since);
        var left = datasets.Where((d, i) => times[d.Id] is var (at, failed) && at < since && !(failed && i < last)).ToList();
        return new FileCheckProgress(datasets.Count - left.Count, datasets.Count, left.Count == datasets.Count ? null : left.FirstOrDefault().Title);
    }

    private static async Task<FileCheck?> LastAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction = null) =>
        await connection.QuerySingleOrDefaultAsync<(DateTime RequestedAt, DateTime? FinishedAt, string? Detail)?>(
            """
            SELECT r.requested_at, o.finished_at, o.detail FROM ops.cpt_removal r LEFT JOIN release.cpt_removal_outcome o ON o.removal_id = r.id
            WHERE r.scope = 'check' ORDER BY r.requested_at DESC LIMIT 1
            """,
            transaction: transaction) is { } last ? new FileCheck(Utc(last.RequestedAt), last.FinishedAt is { } at ? Utc(at) : null, last.Detail, null) : null;

    private static DateTimeOffset Utc(DateTime at) => new(DateTime.SpecifyKind(at, DateTimeKind.Utc));
}
