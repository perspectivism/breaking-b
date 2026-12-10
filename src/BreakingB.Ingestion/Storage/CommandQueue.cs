using BreakingB.Ingestion.Releases;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>What people asked of releases: the web app adds to the queue, ingestion empties it.</summary>
internal static class CommandQueue
{
    /// <summary>The oldest command not carried out, except those skipped.</summary>
    public static Task<ReleaseCommand?> NextAsync(NpgsqlConnection connection, List<Guid> skipped) =>
        connection.QueryFirstOrDefaultAsync<ReleaseCommand>(
            """
            SELECT c.id AS Id, c.release_id AS ReleaseId, r.dataset_id AS DatasetId, c.action AS Action, c.requested_by AS RequestedBy,
              c.sha256 AS Sha256, c.reviewed_event AS ReviewedEvent, c.definition_id AS DefinitionId
            FROM ops.release_command c JOIN release.release r ON r.id = c.release_id
            WHERE NOT EXISTS (SELECT FROM release.command_outcome o WHERE o.command_id = c.id) AND c.id <> ALL (@skipped)
            ORDER BY c.requested_at, c.id LIMIT 1
            """,
            new { skipped });

    /// <summary>Records how a command ended. Requests to load the same release end with it.</summary>
    /// <param name="done">What to say when it succeeded; "Done." by default.</param>
    public static Task RecordAsync(NpgsqlConnection connection, ReleaseCommand command, string? problem, CancellationToken cancellationToken, string? done = null) =>
        connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO release.command_outcome (command_id, succeeded, detail)
            SELECT c.id, @succeeded, @detail FROM ops.release_command c
            WHERE (c.id = @Id OR (c.release_id = @ReleaseId AND c.action = 'load' AND @Action = 'load'))
              AND NOT EXISTS (SELECT FROM release.command_outcome o WHERE o.command_id = c.id)
            """,
            new { command.Id, command.ReleaseId, command.Action, succeeded = problem is null, detail = problem ?? done ?? "Done." },
            cancellationToken: cancellationToken));
}

internal sealed class ReleaseCommand
{
    public Guid Id { get; init; }

    public Guid ReleaseId { get; init; }

    public required string DatasetId { get; init; }

    public required string Action { get; init; }

    public required string RequestedBy { get; init; }

    /// <summary>For an approval: the file reviewed, and the last step of the release the reviewer saw.</summary>
    public string? Sha256 { get; init; }

    public long? ReviewedEvent { get; init; }

    /// <summary>For a trial: the waiting definition to try.</summary>
    public Guid? DefinitionId { get; init; }

    public Approval? Approval => Sha256 is { } sha256 && ReviewedEvent is { } reviewed ? new Approval(sha256, reviewed) : null;
}
