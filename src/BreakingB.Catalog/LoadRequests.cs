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
            var refusal = release is null ? LoadRefusal.NotFound
                : release.Status is CatalogStatus.AwaitingLicense or CatalogStatus.NeedsAdminReview ? LoadRefusal.NeedsAdminReview
                : release.Status == CatalogStatus.AvailableToLoad ? permission.Refuses(release, today)
                : (LoadRefusal?)null;
            if (refusal is not null || release!.Status == CatalogStatus.ReadyToPrice)
            {
                tickets.Add(new LoadTicket(id, null, false, refusal));
                continue;
            }

            var open = await connection.QueryFirstOrDefaultAsync<Guid?>(
                """
                SELECT id FROM ops.release_command c WHERE release_id = @id AND action = 'load'
                  AND NOT EXISTS (SELECT FROM release.command_outcome o WHERE o.command_id = c.id) ORDER BY id LIMIT 1
                """,
                new { id },
                transaction);
            var job = open ?? await connection.QuerySingleAsync<Guid>(
                "INSERT INTO ops.release_command (release_id, action, requested_by) VALUES (@id, 'load', @requester) RETURNING id", new { id, requester }, transaction);
            await connection.ExecuteAsync(
                "INSERT INTO ops.audit_entry (actor, action, subject) VALUES (@requester, 'request load', @id::text)", new { requester, id }, transaction);
            tickets.Add(new LoadTicket(id, job, open is not null, null));
        }

        await transaction.CommitAsync();
        return tickets;
    }

    public static async Task<IReadOnlyList<LoadJob>> StatusAsync(NpgsqlConnection connection, IReadOnlyCollection<Guid> jobs) =>
        [.. await connection.QueryAsync<LoadJob>(
            """
            SELECT c.id AS Job, c.release_id AS Release, o.succeeded AS Succeeded, o.detail AS Detail
            FROM ops.release_command c LEFT JOIN release.command_outcome o ON o.command_id = c.id WHERE c.id = ANY (@jobs) AND c.action = 'load' ORDER BY c.id
            """,
            new { jobs = jobs.ToArray() })];
}
