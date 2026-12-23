using Dapper;
using Npgsql;

namespace BreakingB.Catalog;

/// <summary>The answer to a request for one release: the job that loads it, or why there is none.</summary>
/// <param name="Job">Null when the release is refused or already loaded.</param>
/// <param name="Joined">Whether someone had asked for it already.</param>
public sealed record LoadTicket(Guid Release, Guid? Job, bool Joined, LoadRefusal? Refusal);

/// <param name="Succeeded">Null while the job waits or runs.</param>
public sealed record LoadJob(Guid Job, Guid Release, bool? Succeeded, string? Detail);

/// <summary>Asks ingestion to load releases. A request for a release that is already wanted joins it.</summary>
public static class LoadRequests
{
    public static async Task<IReadOnlyList<LoadTicket>> AddAsync(
        NpgsqlConnection connection, IEnumerable<Guid> releases, string requester, LoadRights permission, DateOnly today)
    {
        var tickets = new List<LoadTicket>();
        await using var transaction = await connection.BeginTransactionAsync();

        // Two people asking at once: the second sees what the first asked for.
        await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('load requests', 0))", transaction: transaction);
        var catalog = await DataCatalog.ReadAsync(connection, transaction);
        foreach (var id in releases.Distinct())
        {
            var release = catalog.Releases.FirstOrDefault(r => r.Id == id);
            if (release is null || release.Status is CatalogStatus.ReadyToPrice or CatalogStatus.AwaitingLicense or CatalogStatus.NeedsAdminReview)
            {
                tickets.Add(new LoadTicket(id, null, false, release is null ? LoadRefusal.NotFound : release.Status == CatalogStatus.ReadyToPrice ? null : LoadRefusal.NeedsAdminReview));
                continue;
            }

            // Work already asked for, an Admin's approval or retry included, is joined and adds none. A new load
            // command is only for a caller the rights allow, also for a release a stalled load left mid-pipeline. An
            // open load is preferred: recording a release's outcome closes all its open loads together.
            var open = await connection.QueryFirstOrDefaultAsync<Guid?>(
                """
                SELECT id FROM ops.release_command c WHERE release_id = @id AND action IN ('approve', 'load', 'retry')
                  AND NOT EXISTS (SELECT FROM release.command_outcome o WHERE o.command_id = c.id) ORDER BY action = 'load' DESC, id LIMIT 1
                """,
                new { id },
                transaction);
            if (open is null && permission.Refuses(release, today) is { } refusal)
            {
                tickets.Add(new LoadTicket(id, null, false, refusal));
                continue;
            }

            // Only while the release is still to load or mid-pipeline: ingestion may have held it since the catalog was read.
            var job = open ?? await connection.QuerySingleOrDefaultAsync<Guid?>(
                """
                INSERT INTO ops.release_command (release_id, action, requested_by)
                SELECT @id, 'load', @requester FROM release.release
                WHERE id = @id AND status IN ('discovered', 'downloaded', 'parsed', 'validated', 'staged')
                RETURNING id
                """,
                new { id, requester },
                transaction);
            if (job is null)
            {
                tickets.Add(new LoadTicket(id, null, false, LoadRefusal.NeedsAdminReview));
                continue;
            }

            await connection.ExecuteAsync(
                "INSERT INTO ops.audit_entry (actor, action, subject) SELECT @requester, 'request load', name || ' ' || id FROM release.release WHERE id = @id", new { requester, id }, transaction);
            tickets.Add(new LoadTicket(id, job, open is not null, null));
        }

        await transaction.CommitAsync();
        return tickets;
    }

    public static async Task<IReadOnlyList<LoadJob>> StatusAsync(NpgsqlConnection connection, IReadOnlyCollection<Guid> jobs) =>
        [.. await connection.QueryAsync<LoadJob>(
            """
            SELECT c.id AS Job, c.release_id AS Release, o.succeeded AS Succeeded, o.detail AS Detail
            FROM ops.release_command c LEFT JOIN release.command_outcome o ON o.command_id = c.id WHERE c.id = ANY (@jobs) AND c.action IN ('approve', 'load', 'retry') ORDER BY c.id
            """,
            new { jobs = jobs.ToArray() })];
}
