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
                candidates.Add(new ActiveDefinition(SourceDefinition.Parse(content), source, detail, approvedBy));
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

    /// <summary>Saves an Admin's edit for approval, and returns its ID. <see cref="InvalidDataException"/> says what is wrong with it.</summary>
    public static async Task<Guid> SaveEditAsync(NpgsqlConnection connection, string yaml, string actor)
    {
        var definition = SourceDefinition.Parse(yaml);
        var active = (await ActiveAsync(connection)).SingleOrDefault(a => a.Definition.Dataset == definition.Dataset)
            ?? throw new InvalidDataException($"There is no dataset {definition.Dataset}.");
        if (definition.Version <= active.Definition.Version)
        {
            throw new InvalidDataException($"The version must be above {active.Definition.Version}.");
        }

        if (!definition.LandingPages.All(p => Definitions.Hosts.Allows(new Uri(p))))
        {
            throw new InvalidDataException("Landing pages must be on an official site.");
        }

        return await connection.QuerySingleAsync<Guid>(
            """
            WITH saved AS (
              INSERT INTO ops.definition_version (dataset_id, version, source, source_detail, content, created_by)
              VALUES (@Dataset, @Version, 'manual', 'edit ' || gen_random_uuid(), @yaml, @actor) RETURNING id),
            audited AS (
              INSERT INTO ops.audit_entry (actor, action, subject) SELECT @actor, 'edit source definition', @Dataset || ' ' || id FROM saved)
            SELECT id FROM saved
            """,
            new { definition.Dataset, definition.Version, yaml, actor });
    }

    /// <summary>Puts a saved definition in use.</summary>
    public static async Task ApproveAsync(NpgsqlConnection connection, Guid id, string actor)
    {
        try
        {
            var approved = await connection.ExecuteAsync(
                """
                WITH approved AS (
                  UPDATE ops.definition_version SET approved_by = @actor, approved_at = now() WHERE id = @id AND approved_at IS NULL RETURNING dataset_id)
                INSERT INTO ops.audit_entry (actor, action, subject) SELECT @actor, 'approve source definition', dataset_id || ' ' || @id FROM approved
                """,
                new { id, actor });
            if (approved == 0)
            {
                throw new InvalidDataException("The definition does not exist or is already approved.");
            }
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new InvalidDataException("Another definition with this version is already approved.", e);
        }
    }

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
