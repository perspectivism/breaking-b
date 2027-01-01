using BreakingB.Ingestion.Sources;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>Source definitions from mapping packs and Admins' edits (ING-15, ING-17).</summary>
public static class DefinitionStore
{
    /// <summary>For each dataset, the highest version of the built-in definition and the approved ones.</summary>
    public static async Task<IReadOnlyList<ActiveDefinition>> ActiveAsync(NpgsqlConnection connection)
    {
        var approved = (await connection.QueryAsync<(string Content, string Source, string Detail, string ApprovedBy)>(
            "SELECT content, source, source_detail, approved_by FROM ops.definition_version WHERE approved_at IS NOT NULL")).ToList();
        var candidates = new List<ActiveDefinition>();
        foreach (var (content, source, detail, approvedBy) in approved)
        {
            try
            {
                candidates.Add(new ActiveDefinition(SourceDefinition.Read(content), source, detail, approvedBy));
            }
            catch (InvalidDataException)
            {
                // Approved under another version of the application; the next best definition serves.
            }
        }

        return
        [
            .. Definitions.BuiltIn.Select(b => candidates.Where(c => c.Definition.Dataset == b.Dataset && c.Definition.Version > b.Version)
                .MaxBy(c => c.Definition.Version) ?? new ActiveDefinition(b, null, null, null)),
        ];
    }

    /// <summary>
    /// Saves an Admin's edit, or a Foundry proposal an Admin asked for (AI-05), for approval, and returns its ID.
    /// <see cref="InvalidDataException"/> says what is wrong with it.
    /// </summary>
    public static async Task<Guid> SaveEditAsync(
        NpgsqlConnection connection, string yaml, string actor, NpgsqlTransaction? transaction = null, string source = "manual", string? detail = null)
    {
        var definition = SourceDefinition.Read(yaml);
        var active = (await ActiveAsync(connection)).SingleOrDefault(a => a.Definition.Dataset == definition.Dataset)
            ?? throw new InvalidDataException($"There is no dataset {definition.Dataset}.");
        if (definition.Version <= active.Definition.Version)
        {
            throw new InvalidDataException($"The version must be above {active.Definition.Version}.");
        }

        // On the site the dataset is published on: an edit never moves it to another official site (ING-02).
        if (!definition.LandingPages.All(p => SourceLocations.OwnSite(active.Definition, new Uri(p))))
        {
            throw new InvalidDataException("Landing pages must be on the official site the dataset is published on.");
        }

        // Absent Level I content turns its filtering off (CPT-09); only the project's mapping packs may say so.
        if (definition.Terms.LevelOne == LevelOneContent.Absent && active.Definition.Terms.LevelOne != LevelOneContent.Absent)
        {
            throw new InvalidDataException("An edit cannot mark the files free of Level I content; a mapping pack can.");
        }

        // It lets Level I rows in without the license page CMS shows for a file's path (ADR 0073).
        if (definition.Terms.AmaLicense && !active.Definition.Terms.AmaLicense)
        {
            throw new InvalidDataException("An edit cannot add terms.amaLicense; a mapping pack can.");
        }

        // What no column name confirms is the project's mapping packs' to set: an edit could otherwise give a contractor's
        // fees another contractor's number, or read a file by position so that no change of its columns is noticed.
        if (Positional(definition).Except(Positional(active.Definition)).Any())
        {
            throw new InvalidDataException("An edit cannot add or change a field's constant, its part of the file name, or reading a file without its column names; a mapping pack can.");
        }

        // A release without a table's file would replace a whole one and take the table's rows out of use (ING-19).
        if (Uncovered(active.Definition, definition) is { Count: > 0 } uncovered)
        {
            throw new InvalidDataException($"An edit cannot leave {string.Join(", ", uncovered)} without a file on dates it has one for; a mapping pack can.");
        }

        return await connection.QuerySingleAsync<Guid>(
            """
            WITH saved AS (
              INSERT INTO ops.definition_version (dataset_id, version, source, source_detail, content, created_by)
              VALUES (@Dataset, @Version, @source, coalesce(@detail || ' ', 'edit ') || gen_random_uuid(), @yaml, @actor) RETURNING id),
            audited AS (
              INSERT INTO ops.audit_entry (actor, action, subject)
              SELECT @actor, CASE @source WHEN 'foundry' THEN 'propose source definition' ELSE 'edit source definition' END, @Dataset || ' ' || id FROM saved)
            SELECT id FROM saved
            """,
            new { definition.Dataset, definition.Version, yaml, actor, source, detail },
            transaction);
    }

    // The tables, but for those only a check reads, that some date has a file for in one definition and not in the other.
    private static List<string> Uncovered(SourceDefinition active, SourceDefinition edit)
    {
        var days = active.Files.Concat(edit.Files).SelectMany(f => new[] { f.AbsentBefore, f.AbsentFrom }).OfType<DateOnly>().Append(DateOnly.MinValue).Distinct().ToList();
        return [.. active.Files.Select(f => f.Table).Distinct().Where(t => !LoadTarget.Find(t).IsOnlyChecked && days.Any(d => Has(active, t, d) && !Has(edit, t, d))).Order(StringComparer.Ordinal)];

        static bool Has(SourceDefinition definition, string table, DateOnly day) =>
            definition.Files.Any(f => f.Table == table && (f.AbsentBefore ?? DateOnly.MinValue) <= day && day < (f.AbsentFrom ?? DateOnly.MaxValue));
    }

    // The fields given a constant or a part of the file name, with the name's pattern, and those of a file without column
    // names by position.
    private static IEnumerable<string> Positional(SourceDefinition definition) => definition.Files.SelectMany(f => f.Fields
        .Where(x => x.Value.Value is not null || x.Value.FromMember is not null || f.HeaderRows == 0)
        .Select(x => $"{f.Table} {x.Key} {x.Value.Value} {x.Value.FromMember} {(x.Value.FromMember is null ? null : f.Member)} {(f.HeaderRows == 0 && x.Value.Value is null && x.Value.FromMember is null ? x.Value.Start : null)}"));

    /// <summary>
    /// Moves a dataset to other landing pages when the publisher moved them (ING-17): a new version, on the official
    /// sites only, put in use at once. Its pages and their terms are read by the next check, through the normal pipeline.
    /// </summary>
    public static async Task<Guid> MoveLandingPagesAsync(NpgsqlConnection connection, string dataset, IReadOnlyList<string> pages, string actor)
    {
        var active = (await ActiveAsync(connection)).SingleOrDefault(a => a.Definition.Dataset == dataset)
            ?? throw new InvalidDataException($"There is no dataset {dataset}.");
        if (pages.Count == 0 || pages.Any(p => !Uri.TryCreate(p, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidDataException("Enter each landing page as an https:// address.");
        }

        await using var transaction = await connection.BeginTransactionAsync();
        var id = await SaveEditAsync(connection, active.Definition.WithLandingPages(pages), actor, transaction);
        await ApproveAsync(connection, id, actor, transaction);
        await transaction.CommitAsync();
        return id;
    }

    /// <summary>
    /// Proposes landing pages that source location search found (AI-15): a new version, saved as a Foundry proposal for
    /// an Admin to approve or reject as any waiting definition; nothing changes until then.
    /// </summary>
    public static async Task<Guid> ProposeLandingPagesAsync(NpgsqlConnection connection, string dataset, IReadOnlyList<string> pages, string actor)
    {
        var active = (await ActiveAsync(connection)).SingleOrDefault(a => a.Definition.Dataset == dataset)
            ?? throw new InvalidDataException($"There is no dataset {dataset}.");
        return await SaveEditAsync(connection, active.Definition.WithLandingPages(pages), actor, source: "foundry", detail: "source location");
    }

    /// <summary>Why a dataset's landing pages cannot be read now, from its open notice (ING-14); null when they can.</summary>
    public static Task<string?> PageProblemAsync(NpgsqlConnection connection, string dataset) =>
        connection.QueryFirstOrDefaultAsync<string?>(
            "SELECT message FROM release.notice WHERE dataset_id = @dataset AND kind = 'landing_page' AND resolved_at IS NULL ORDER BY at DESC",
            new { dataset });

    /// <summary>
    /// How the notice begins when a release was found and loaded but not checked for a correction: its landing pages
    /// were read, so there is no moved page to look for.
    /// </summary>
    public const string CorrectionUnchecked = "could not be checked for a correction.";

    /// <summary>Why a file behind a license page cannot be read: nobody has accepted the text the page shows.</summary>
    public const string LicenseUnaccepted = "An Admin has not accepted its license.";

    /// <summary>What the notice says when the landing pages were read and a release on them was not understood.</summary>
    public const string ReleaseUnread = "lists a release in a form Breaking B does not read";

    /// <summary>Whether the landing pages may have moved, so that searching for the new page can help (AI-15).</summary>
    public static bool MayHaveMoved(string problem) =>
        !problem.Contains(CorrectionUnchecked, StringComparison.Ordinal) && !problem.Contains(ReleaseUnread, StringComparison.Ordinal);

    /// <summary>Every dataset whose landing pages cannot be read now, with the newest open notice's message (ING-14).</summary>
    public static async Task<IReadOnlyDictionary<string, string>> PageProblemsAsync(NpgsqlConnection connection) =>
        (await connection.QueryAsync<(string Dataset, string Message)>(
            "SELECT DISTINCT ON (dataset_id) dataset_id, message FROM release.notice WHERE kind = 'landing_page' AND resolved_at IS NULL ORDER BY dataset_id, at DESC"))
            .ToDictionary(r => r.Dataset, r => r.Message, StringComparer.Ordinal);

    /// <summary>Puts a saved definition in use.</summary>
    public static async Task ApproveAsync(NpgsqlConnection connection, Guid id, string actor, NpgsqlTransaction? transaction = null)
    {
        try
        {
            var approved = await connection.ExecuteAsync(
                """
                WITH approved AS (
                  UPDATE ops.definition_version SET approved_by = @actor, approved_at = now()
                  WHERE id = @id AND approved_at IS NULL AND rejected_at IS NULL RETURNING dataset_id)
                INSERT INTO ops.audit_entry (actor, action, subject) SELECT @actor, 'approve source definition', dataset_id || ' ' || @id FROM approved
                """,
                new { id, actor },
                transaction);
            if (approved == 0)
            {
                throw new InvalidDataException("The definition does not exist or is already decided.");
            }
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new InvalidDataException("Another definition with this version is already approved.", e);
        }
    }

    /// <summary>What a definition Foundry proposed is for, its source detail; null for any other definition.</summary>
    public static Task<string?> ProposalAsync(NpgsqlConnection connection, Guid id) =>
        connection.QuerySingleOrDefaultAsync<string?>("SELECT source_detail FROM ops.definition_version WHERE id = @id AND source = 'foundry'", new { id });

    /// <summary>Turns down a waiting definition (ADM-05): it stays on record and is never used.</summary>
    public static async Task RejectAsync(NpgsqlConnection connection, Guid id, string actor)
    {
        var rejected = await connection.ExecuteAsync(
            """
            WITH rejected AS (
              UPDATE ops.definition_version SET rejected_by = @actor, rejected_at = now()
              WHERE id = @id AND approved_at IS NULL AND rejected_at IS NULL RETURNING dataset_id)
            INSERT INTO ops.audit_entry (actor, action, subject) SELECT @actor, 'reject source definition', dataset_id || ' ' || @id FROM rejected
            """,
            new { id, actor });
        if (rejected == 0)
        {
            throw new InvalidDataException("The definition does not exist or is already decided.");
        }
    }

    /// <summary>
    /// Definitions from mapping packs and edits that wait for an Admin (ADM-05): neither approved nor rejected, and newer
    /// than the one in use, oldest first.
    /// </summary>
    public static async Task<IReadOnlyList<WaitingDefinition>> WaitingAsync(NpgsqlConnection connection)
    {
        var active = (await ActiveAsync(connection)).ToDictionary(a => a.Definition.Dataset, a => a.Definition.Version, StringComparer.Ordinal);
        var rows = await connection.QueryAsync<WaitingDefinition>(
            """
            SELECT d.id, d.dataset_id AS Dataset, d.version, d.source AS Origin, d.source_detail AS Detail, d.created_by AS CreatedBy,
              d.created_at AS CreatedAt, d.content AS Yaml, t.release AS TrialRelease, t.passed AS TrialPassed, t.detail AS TrialDetail
            FROM ops.definition_version d
            LEFT JOIN LATERAL (
              SELECT r.name AS release, o.succeeded AS passed, o.detail FROM ops.release_command c
              JOIN release.release r ON r.id = c.release_id LEFT JOIN release.command_outcome o ON o.command_id = c.id
              WHERE c.definition_id = d.id ORDER BY c.requested_at DESC, c.id DESC LIMIT 1) t ON true
            WHERE d.approved_at IS NULL AND d.rejected_at IS NULL ORDER BY d.created_at, d.id
            """);
        return [.. rows.Where(r => active.TryGetValue(r.Dataset, out var inUse) && r.Version > inUse)];
    }

    /// <summary>
    /// Queues a trial of a waiting definition on a held release of its dataset that has its file (ING-17, ADM-05). Ingestion
    /// runs it and records the outcome; nothing about the release changes.
    /// </summary>
    public static async Task<Guid> TrialAsync(NpgsqlConnection connection, Guid definition, Guid release, string actor)
    {
        var id = await connection.QuerySingleOrDefaultAsync<Guid?>(
            """
            WITH target AS (
              SELECT r.id, r.name FROM release.release r JOIN ops.definition_version d ON d.dataset_id = r.dataset_id
              WHERE d.id = @definition AND d.approved_at IS NULL AND d.rejected_at IS NULL AND r.id = @release AND r.status = 'held'
                AND EXISTS (SELECT FROM release.artifact a WHERE a.release_id = r.id)),
            queued AS (
              INSERT INTO ops.release_command (release_id, action, requested_by, definition_id)
              SELECT id, 'trial', @actor, @definition FROM target RETURNING id),
            audited AS (
              INSERT INTO ops.audit_entry (actor, action, subject) SELECT @actor, 'try source definition', target.name || ' ' || @definition FROM target, queued)
            SELECT id FROM queued
            """,
            new { definition, release, actor });
        return id ?? throw new InvalidDataException("Try a waiting definition on a held release of its dataset that has its file.");
    }

    /// <summary>A definition's YAML while it waits for a decision; null once approved or rejected.</summary>
    internal static Task<string?> WaitingYamlAsync(NpgsqlConnection connection, Guid id) =>
        connection.QuerySingleOrDefaultAsync<string?>(
            "SELECT content FROM ops.definition_version WHERE id = @id AND approved_at IS NULL AND rejected_at IS NULL", new { id });

    /// <summary>
    /// Stores a pack's definitions that are newer than those in use, and returns how many. They wait
    /// for an Admin unless the setting applies packs by itself.
    /// </summary>
    public static async Task<int> SavePackAsync(NpgsqlConnection connection, MappingPack pack, bool apply)
    {
        var active = await ActiveAsync(connection);
        var newer = pack.Sources.Where(s => active.Any(a => a.Definition.Dataset == s.Definition.Dataset && a.Definition.Version < s.Definition.Version)).ToList();
        await using var transaction = await connection.BeginTransactionAsync();

        // Applied by itself, it is a record of its own: the same pack may be waiting for approval since before.
        var stored = await connection.ExecuteAsync(
            """
            INSERT INTO ops.definition_version (dataset_id, version, source, source_detail, content, created_by, approved_by, approved_at)
            VALUES (@Dataset, @Version, 'mapping_pack', @detail, @Yaml, 'system', CASE WHEN @apply THEN 'system' END, CASE WHEN @apply THEN now() END)
            ON CONFLICT DO NOTHING
            """,
            newer.Select(s => new { s.Definition.Dataset, s.Definition.Version, s.Yaml, detail = $"pack {pack.Version}{(apply ? ", applied automatically" : "")}", apply }),
            transaction);
        if (stored > 0)
        {
            await NoticePackAsync(connection, apply ? $"Mapping pack {pack.Version} was applied." : $"Mapping pack {pack.Version} is ready to approve.", transaction);
        }

        await transaction.CommitAsync();
        return stored;
    }

    /// <summary>What the Admins are told of a pack that is refused, before why.</summary>
    internal const string PackRefused =
        "Breaking B could not use an update to how it reads Medicare's files, so it keeps reading them as it does now. Your prices are not affected. Details:";

    /// <summary>A pack was read, or there is none, so an earlier refusal no longer stands.</summary>
    internal static Task PackReadAsync(NpgsqlConnection connection) =>
        connection.ExecuteAsync(
            """
            UPDATE release.notice SET resolved_at = now()
            WHERE kind = 'mapping_pack' AND resolved_at IS NULL AND (starts_with(message, @PackRefused) OR starts_with(message, 'The newest mapping pack cannot be used:'))
            """,
            new { PackRefused });

    /// <summary>Replaces what the Admins were last told about packs.</summary>
    internal static Task NoticePackAsync(NpgsqlConnection connection, string message, NpgsqlTransaction? transaction = null) =>
        connection.ExecuteAsync(
            """
            WITH resolved AS (UPDATE release.notice SET resolved_at = now() WHERE kind = 'mapping_pack' AND resolved_at IS NULL AND message <> @message)
            INSERT INTO release.notice (kind, message) SELECT 'mapping_pack', @message
            WHERE NOT EXISTS (SELECT FROM release.notice WHERE kind = 'mapping_pack' AND resolved_at IS NULL AND message = @message)
            """,
            new { message },
            transaction);
}
