using System.Text.Json;
using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>A check a release passed or failed when it was last validated.</summary>
public sealed record ReleaseCheck(string Name, bool Passed, string Detail);

/// <summary>A release as the Releases screen lists it (ADM-04), with what an Admin needs to decide.</summary>
public sealed record AdminRelease(
    Guid Id,
    string Dataset,
    string DatasetTitle,
    string Name,
    int Revision,
    string Status,
    string? HeldStage,
    string? HeldReason,
    DateOnly? From,
    DateOnly? To,
    DateTimeOffset? PublishedAt,
    long? LastEvent,
    string? Sha256,
    string? LicenseSha256,
    IReadOnlyList<ReleaseCheck> Checks,
    JsonElement? LayoutDiff,
    string? Pending);

/// <summary>The Releases screen (ADM-04): the list, and the decisions ingestion carries out.</summary>
public sealed record HeldLayout(string Dataset, string Title, bool NeedsLicense, string? Diff);

public static class Releases
{
    /// <summary>The commands an Admin may give; ingestion checks each against the release's state when it runs it.</summary>
    public static readonly IReadOnlySet<string> Actions = new HashSet<string>(StringComparer.Ordinal) { "approve", "reject", "retry", "roll_back" };

    public static async Task<IReadOnlyList<AdminRelease>> ListAsync(NpgsqlConnection connection, string? dataset, string? status)
    {
        var rows = await connection.QueryAsync<Row>(
            """
            SELECT r.id, r.dataset_id AS Dataset, d.title AS DatasetTitle, r.name, r.revision, r.status, r.held_stage AS HeldStage,
              r.held_reason AS HeldReason, lower(r.service_dates) AS FromDay, upper(r.service_dates) - 1 AS ToDay, r.published_at AS PublishedAt,
              (SELECT max(e.id) FROM release.release_event e WHERE e.release_id = r.id) AS LastEvent,
              (SELECT a.sha256 FROM release.artifact a WHERE a.release_id = r.id ORDER BY a.retrieved_at DESC LIMIT 1) AS Sha256,
              (SELECT l.sha256 FROM release.license_text l WHERE l.source_url = r.link ORDER BY l.last_read_at DESC LIMIT 1) AS LicenseSha256,
              (SELECT json_agg(json_build_object('name', v.check_name, 'passed', v.passed, 'detail', v.detail) ORDER BY v.check_name)::text
                 FROM (SELECT DISTINCT ON (check_name) check_name, passed, detail FROM release.validation_result
                       WHERE release_id = r.id ORDER BY check_name, id DESC) v) AS Checks,
              (SELECT x.diff::text FROM release.layout_diff x WHERE x.release_id = r.id ORDER BY x.id DESC LIMIT 1) AS LayoutDiff,
              (SELECT c.action FROM ops.release_command c WHERE c.release_id = r.id
                 AND NOT EXISTS (SELECT FROM release.command_outcome o WHERE o.command_id = c.id) ORDER BY c.requested_at DESC LIMIT 1) AS Pending
            FROM release.release r JOIN release.dataset d ON d.id = r.dataset_id
            WHERE (@dataset::text IS NULL OR r.dataset_id = @dataset) AND (@status::text IS NULL OR r.status = @status)
            ORDER BY d.title, r.first_observed_at DESC NULLS LAST, r.name, r.revision DESC
            """,
            new { dataset, status });
        return [.. rows.Select(r => new AdminRelease(
            r.Id, r.Dataset, r.DatasetTitle, r.Name, r.Revision, r.Status, r.HeldStage, r.HeldReason,
            r.FromDay, r.ToDay,
            r.PublishedAt is { } p ? new DateTimeOffset(DateTime.SpecifyKind(p, DateTimeKind.Utc)) : null,
            r.LastEvent, r.Sha256, r.LicenseSha256,
            r.Checks is null ? [] : JsonSerializer.Deserialize<List<ReleaseCheck>>(r.Checks, SettingsSections.Strict) ?? [],
            r.LayoutDiff is null ? null : JsonDocument.Parse(r.LayoutDiff).RootElement.Clone(),
            r.Pending))];
    }

    /// <summary>
    /// Records a decision for ingestion to carry out (database roles: the api never writes prices). An approval names the
    /// file and the step the Admin reviewed, so a release that moved on since is not approved unseen.
    /// </summary>
    /// <summary>A held release's dataset, whether its files need a license, and its latest layout change, or null when it is not held.</summary>
    public static Task<HeldLayout?> HeldLayoutAsync(NpgsqlConnection connection, Guid id) =>
        connection.QuerySingleOrDefaultAsync<HeldLayout?>(
            """
            SELECT r.dataset_id AS Dataset, d.title, r.needs_license AS NeedsLicense,
              (SELECT x.diff::text FROM release.layout_diff x WHERE x.release_id = r.id ORDER BY x.id DESC LIMIT 1) AS Diff
            FROM release.release r JOIN release.dataset d ON d.id = r.dataset_id
            WHERE r.id = @id AND r.status = 'held'
            """,
            new { id });

    public static async Task<Guid> CommandAsync(NpgsqlConnection connection, string actor, Guid release, string action, string? sha256, long? reviewedEvent)
    {
        if (!Actions.Contains(action))
        {
            throw new AdminException("Approve, reject, retry or roll back.");
        }

        if (action == "approve" && (sha256 is null || reviewedEvent is null))
        {
            throw new AdminException("An approval names the file and the step you reviewed.");
        }

        var known = await connection.QuerySingleOrDefaultAsync<(string Name, string Status)?>(
            "SELECT name, status FROM release.release WHERE id = @release", new { release });
        if (known is not { } r)
        {
            throw new AdminException("There is no such release.");
        }

        // Ingestion checks again when it carries the command out; this answers a mistake at once.
        if (r.Status != (action == "roll_back" ? "published" : "held"))
        {
            var done = action switch { "approve" => "approved", "reject" => "rejected", "retry" => "retried", _ => "rolled back" };
            throw new AdminException($"{r.Name} is {r.Status.Replace('_', ' ')}. Only a {(action == "roll_back" ? "published" : "held")} release can be {done}.");
        }

        await using var transaction = await connection.BeginTransactionAsync();
        var id = await connection.QuerySingleAsync<Guid>(
            """
            INSERT INTO ops.release_command (release_id, action, requested_by, sha256, reviewed_event)
            VALUES (@release, @action, @actor, @sha256, @reviewedEvent) RETURNING id
            """,
            new { release, action, actor, sha256 = action == "approve" ? sha256 : null, reviewedEvent = action == "approve" ? reviewedEvent : null },
            transaction);
        await Audit.AddAsync(connection, actor, action.Replace('_', ' '), r.Name, new { status = r.Status }, new { command = id, sha256, reviewedEvent }, transaction);
        await transaction.CommitAsync();
        return id;
    }

    /// <summary>
    /// Queues a CMS file an Admin supplied for a held release that has no file yet (ING-21). Ingestion checks and loads it
    /// as it would a download, under the same acceptance, then deletes the stored copy. A file of a dataset not known to be
    /// free of Level I content is taken only while a CPT license holds, since it is stored unfiltered until then (CPT-09).
    /// </summary>
    /// <param name="freeOfLevelOne">The datasets whose source definitions say their files hold no Level I content.</param>
    public static async Task<Guid> ImportAsync(
        NpgsqlConnection connection, string actor, Guid release, string fileName, string sha256, Stream content, IReadOnlySet<string> freeOfLevelOne, DateOnly today)
    {
        var known = await connection.QuerySingleOrDefaultAsync<(string Dataset, string Name, string Status, string? HeldReason, bool HasFile)?>(
            """
            SELECT dataset_id, name, status, held_reason, EXISTS (SELECT FROM release.artifact a WHERE a.release_id = r.id)
            FROM release.release r WHERE id = @release
            """,
            new { release });
        if (known is not { } r)
        {
            throw new AdminException("There is no such release.");
        }

        // The file may hold CPT rows: it is stored only once a license covers it. Changed terms are verified first (ING-20).
        if (r.HeldReason == "license")
        {
            throw new AdminException($"Accept the license for {r.Name} first.");
        }

        if (r.Status != "held" || r.HasFile || r.HeldReason is not ("file" or "link"))
        {
            throw new AdminException($"Only a release held because its file could not be retrieved takes one. {r.Name} is {r.Status.Replace('_', ' ')}{(r.HasFile ? " and has its file" : "")}.");
        }

        if (!freeOfLevelOne.Contains(r.Dataset) && !(await CptState.ReadAsync(connection, today)).Licensed)
        {
            throw new AdminException($"{r.Name} may hold CPT content, so its file is taken only under an accepted CPT license. Accept one on the CPT content page, or wait for ingestion to download it.");
        }

        await using var transaction = await connection.BeginTransactionAsync();
        var id = await connection.QuerySingleAsync<Guid>(
            "INSERT INTO ops.release_command (release_id, action, requested_by) VALUES (@release, 'import', @actor) RETURNING id",
            new { release, actor },
            transaction);
        await using (var insert = new NpgsqlCommand(
            "INSERT INTO ops.release_import (command_id, file_name, sha256, content) VALUES (@id, @fileName, @sha256, @content)", connection, transaction))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("fileName", fileName);
            insert.Parameters.AddWithValue("sha256", sha256);
            insert.Parameters.Add(new NpgsqlParameter("content", NpgsqlTypes.NpgsqlDbType.Bytea) { Value = content });
            await insert.ExecuteNonQueryAsync();
        }

        await Audit.AddAsync(connection, actor, "import a file", r.Name, new { status = r.Status }, new { command = id, fileName, sha256 }, transaction);
        await transaction.CommitAsync();
        return id;
    }

    private sealed record Row(
        Guid Id, string Dataset, string DatasetTitle, string Name, int Revision, string Status, string? HeldStage, string? HeldReason,
        DateOnly? FromDay, DateOnly? ToDay, DateTime? PublishedAt, long? LastEvent, string? Sha256, string? LicenseSha256, string? Checks, string? LayoutDiff, string? Pending);
}
