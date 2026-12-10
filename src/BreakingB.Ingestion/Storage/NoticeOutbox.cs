using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>A notice not yet sent to the webhooks (ADR 0017).</summary>
public sealed record UnsentNotice(long Id, DateTimeOffset At, string Kind, string? Dataset, string Message);

/// <summary>Notices waiting to go to the webhooks, and the record of those sent.</summary>
public static class NoticeOutbox
{
    public static async Task<IReadOnlyList<UnsentNotice>> UnsentAsync(NpgsqlConnection connection, int limit) =>
        [.. (await connection.QueryAsync<(long Id, DateTime At, string Kind, string? Dataset, string Message)>(
                "SELECT id, at, kind, dataset_id, message FROM release.notice WHERE sent_at IS NULL ORDER BY id LIMIT @limit", new { limit }))
            .Select(n => new UnsentNotice(n.Id, new DateTimeOffset(DateTime.SpecifyKind(n.At, DateTimeKind.Utc)), n.Kind, n.Dataset, n.Message))];

    public static Task MarkSentAsync(NpgsqlConnection connection, long id) =>
        connection.ExecuteAsync("UPDATE release.notice SET sent_at = now() WHERE id = @id", new { id });

    /// <summary>With no webhook, every notice counts as sent, so none from before the first webhook is sent later.</summary>
    public static Task MarkAllSentAsync(NpgsqlConnection connection) =>
        connection.ExecuteAsync("UPDATE release.notice SET sent_at = now() WHERE sent_at IS NULL");
}
