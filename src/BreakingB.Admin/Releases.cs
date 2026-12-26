using System.ComponentModel;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>A check a release passed or failed when it was last validated; a measurement of change also says how much it matters.</summary>
public sealed record ReleaseCheck(
    string Name,
    bool Passed,
    string Detail,
    [property: Description("critical, warning or info for a measurement of how much the release changed; null for a check that holds a release when it fails.")] string? Severity = null);

/// <summary>
/// How much a measured change in a release matters (ING-13, ADR 0060). A finding never holds a release: critical tells the
/// Admins in a notice, warning shows on the Releases and Status pages, info only on the Releases page.
/// </summary>
public static class Findings
{
    public const string Critical = "critical";
    public const string Warning = "warning";
    public const string Info = "info";

    /// <summary>A release that drops more than this percentage of a table's rows is a critical finding, whatever the settings.</summary>
    public const int CriticalRemovalPercent = 50;

    /// <summary>
    /// The severity of the rows a release lacks of the one compared with: critical above half, a warning above the
    /// setting. Compared with a later release (an earlier year loaded afterwards), the rows it lacks are mostly codes CMS
    /// added since, so only the critical share counts.
    /// </summary>
    public static string ForRows(long missing, long before, decimal rowChangePercent, bool later) =>
        missing * 100 > before * CriticalRemovalPercent ? Critical
        : !later && missing * 100 > before * rowChangePercent ? Warning
        : Info;

    /// <summary>The worse of two severities.</summary>
    public static string Worse(string one, string other) =>
        one == Critical || other == Critical ? Critical : one == Warning || other == Warning ? Warning : Info;

    /// <summary>The severity of a share of amounts: <paramref name="above"/> when more than <paramref name="share"/> percent, otherwise info.</summary>
    public static string ForShare(long count, long total, decimal share, string above) => count * 100 > total * share ? above : Info;
}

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
    string? Pending,
    [property: Description("Whether far more of the published release changed than usual, and no Admin has dismissed the note that says so or rolled it back (ADR 0072).")] bool FindingsOpen,
    [property: Description("What went wrong, in a sentence, while the release is held; null otherwise.")] string? HeldDetail = null,
    [property: Description("Whether a held release waits its turn: Breaking B checks it again by itself, as after a license is accepted, and an Admin has nothing to do.")] bool Queued = false,
    [property: Description("When a newer copy of the same file took every date of this one, while that copy is in use: estimates use the newer one then. Null otherwise.")] DateTimeOffset? ReplacedAt = null,
    [property: Description("For a replaced copy, the day its publisher published the newer one, or Breaking B first saw it where the publisher gives no day: an estimate priced as published before that day still uses this copy. Null when no estimate does, as when both are the same file.")] DateOnly? UsedBefore = null);

/// <summary>A held release whose file layout is not one Breaking B reads, with what differs.</summary>
public sealed record HeldLayout(string Dataset, string Title, bool NeedsLicense, string? Diff);

/// <summary>The Releases screen (ADM-04): the list, and the decisions ingestion carries out.</summary>
public static class Releases
{
    /// <summary>The commands an Admin may give; ingestion checks each against the release's state when it runs it.</summary>
    public static readonly IReadOnlySet<string> Actions = new HashSet<string>(StringComparer.Ordinal) { "approve", "keep", "reject", "retry", "roll_back" };

    /// <summary>
    /// Whether a findings notice <c>n</c> still shows: open, and not dismissed by an Admin, which counts from the press
    /// though ingestion closes the notice at its next run (ADR 0072).
    /// </summary>
    internal const string Undismissed =
        "n.kind = 'findings' AND n.resolved_at IS NULL AND NOT EXISTS (SELECT FROM ops.release_command k WHERE k.release_id = n.release_id AND k.action = 'keep' AND k.requested_at >= n.at)";

    /// <summary>
    /// The datasets still to be checked under the licenses accepted now. What their held releases say was true before
    /// that check, which reads each again by itself, so until then they ask nothing of an Admin (ING-14).
    /// </summary>
    internal static async Task<string[]> LoadingAsync(NpgsqlConnection connection) =>
        [.. (await LoadProgress.DatasetsAsync(connection)).Where(d => !d.Done).Select(d => d.Id)];

    /// <summary>The day a release counts from when prices are asked for as published on a day (<c>release.active_releases</c>).</summary>
    private static string Known(string release) => $"coalesce({release}.publisher_date, ({release}.first_observed_at AT TIME ZONE 'UTC')::date)";

    /// <param name="findings">Only releases whose last checks found something critical or worth a warning.</param>
    public static async Task<IReadOnlyList<AdminRelease>> ListAsync(NpgsqlConnection connection, string? dataset, string? status, bool findings = false)
    {
        var loading = await LoadingAsync(connection);
        var rows = await connection.QueryAsync<Row>(
            $"""
            SELECT r.id, r.dataset_id AS Dataset, d.title AS DatasetTitle, r.name, r.revision, r.status, r.held_stage AS HeldStage,
              r.held_reason AS HeldReason, lower(r.service_dates) AS FromDay, upper(r.service_dates) - 1 AS ToDay, r.published_at AS PublishedAt,
              (SELECT max(e.id) FROM release.release_event e WHERE e.release_id = r.id) AS LastEvent,
              (SELECT a.sha256 FROM release.artifact a WHERE a.release_id = r.id ORDER BY a.retrieved_at DESC LIMIT 1) AS Sha256,
              (SELECT l.sha256 FROM release.license_text l WHERE l.source_url = r.link ORDER BY l.last_read_at DESC LIMIT 1) AS LicenseSha256,
              (SELECT json_agg(json_build_object('name', v.check_name, 'passed', v.passed, 'detail', v.detail, 'severity', v.severity) ORDER BY v.check_name)::text
                 FROM (SELECT DISTINCT ON (check_name) check_name, passed, detail, severity FROM release.validation_result
                       WHERE release_id = r.id ORDER BY check_name, id DESC) v) AS Checks,
              (SELECT x.diff::text FROM release.layout_diff x WHERE x.release_id = r.id ORDER BY x.id DESC LIMIT 1) AS LayoutDiff,
              (SELECT c.action FROM ops.release_command c WHERE c.release_id = r.id AND c.action <> 'keep'
                 AND NOT EXISTS (SELECT FROM release.command_outcome o WHERE o.command_id = c.id) ORDER BY c.requested_at DESC LIMIT 1) AS Pending,
              EXISTS (SELECT FROM release.notice n WHERE n.release_id = r.id AND {Undismissed}) AS FindingsOpen,
              CASE WHEN r.status = 'held' THEN r.held_detail END AS HeldDetail, newer.at AS ReplacedAt,
              CASE WHEN newer.day > {Known("r")} THEN newer.day END AS UsedBefore
            FROM release.release r JOIN release.dataset d ON d.id = r.dataset_id
              LEFT JOIN LATERAL (SELECT min(n.published_at) AS at, min({Known("n")}) AS day FROM release.release n
                WHERE (n.dataset_id, n.name) = (r.dataset_id, r.name) AND n.revision > r.revision AND n.status = 'published'
                  AND r.status = 'published' AND n.service_dates @> r.service_dates) newer ON true
            WHERE (@dataset::text IS NULL OR r.dataset_id = @dataset) AND (@status::text IS NULL OR r.status = @status)
              AND (NOT @findings OR newer.at IS NULL AND EXISTS (
                SELECT FROM (SELECT DISTINCT ON (check_name) severity FROM release.validation_result
                             WHERE release_id = r.id ORDER BY check_name, id DESC) v WHERE v.severity IN ('critical', 'warning')))
            ORDER BY d.title, r.first_observed_at DESC NULLS LAST, r.name, r.revision DESC
            """,
            new { dataset, status, findings });
        return [.. rows.Select(r => new AdminRelease(
            r.Id, r.Dataset, r.DatasetTitle, r.Name, r.Revision, r.Status, r.HeldStage, r.HeldReason,
            r.FromDay, r.ToDay,
            Utc(r.PublishedAt),
            r.LastEvent, r.Sha256, r.LicenseSha256,
            r.Checks is null ? [] : JsonSerializer.Deserialize<List<ReleaseCheck>>(r.Checks, SettingsSections.Strict) ?? [],
            r.LayoutDiff is null ? null : JsonDocument.Parse(r.LayoutDiff).RootElement.Clone(),
            r.Pending,
            r.FindingsOpen,
            r.HeldDetail,
            r.Status == "held" && r.HeldReason != "approval" && loading.Contains(r.Dataset),
            Utc(r.ReplacedAt),
            r.UsedBefore))];

        static DateTimeOffset? Utc(DateTime? at) => at is { } t ? new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)) : null;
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
            throw new AdminException("Approve, keep, reject, retry or roll back.");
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
        var published = action is "keep" or "roll_back";
        if (r.Status != (published ? "published" : "held"))
        {
            var done = action switch { "approve" => "approved", "keep" => "kept", "reject" => "rejected", "retry" => "retried", _ => "rolled back" };
            throw new AdminException($"{r.Name} is {r.Status.Replace('_', ' ')}. Only a {(published ? "published" : "held")} release can be {done}.");
        }

        // Keeping a release dismisses the note that far more of it changed than usual (ADR 0072); without one there is nothing to dismiss.
        if (action == "keep" && !await connection.ExecuteScalarAsync<bool>(
            $"SELECT EXISTS (SELECT FROM release.notice n WHERE n.release_id = @release AND {Undismissed})", new { release }))
        {
            throw new AdminException($"{r.Name} has no note about large changes to dismiss.");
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
        DateOnly? FromDay, DateOnly? ToDay, DateTime? PublishedAt, long? LastEvent, string? Sha256, string? LicenseSha256, string? Checks, string? LayoutDiff, string? Pending, bool FindingsOpen, string? HeldDetail, DateTime? ReplacedAt, DateOnly? UsedBefore);
}
