using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>The last check for new files an Admin asked for (ADM-06).</summary>
/// <param name="FinishedAt">Null while ingestion has not finished it.</param>
/// <param name="Detail">What it came to, in a sentence.</param>
public sealed record FileCheck(DateTimeOffset RequestedAt, DateTimeOffset? FinishedAt, string? Detail);

/// <summary>Check for new files now (ADM-06): every dataset at once, rather than each at its next scheduled check.</summary>
public static class FileChecks
{
    /// <summary>Asks ingestion for a check; one already waiting or running serves everyone who asks meanwhile.</summary>
    public static async Task RequestAsync(NpgsqlConnection connection, string actor)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtext('file check'))", transaction: transaction);
        if (await ReadAsync(connection, transaction) is not { FinishedAt: null })
        {
            await connection.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by, scope) VALUES (@actor, 'check')", new { actor }, transaction);
            await Audit.AddAsync(connection, actor, "check for new files", "all datasets", transaction: transaction);
        }

        await transaction.CommitAsync();
    }

    public static async Task<FileCheck?> ReadAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction = null) =>
        await connection.QuerySingleOrDefaultAsync<(DateTime RequestedAt, DateTime? FinishedAt, string? Detail)?>(
            """
            SELECT r.requested_at, o.finished_at, o.detail FROM ops.cpt_removal r LEFT JOIN release.cpt_removal_outcome o ON o.removal_id = r.id
            WHERE r.scope = 'check' ORDER BY r.requested_at DESC LIMIT 1
            """,
            transaction: transaction) is { } last ? new FileCheck(Utc(last.RequestedAt), last.FinishedAt is { } at ? Utc(at) : null, last.Detail) : null;

    private static DateTimeOffset Utc(DateTime at) => new(DateTime.SpecifyKind(at, DateTimeKind.Utc));
}
