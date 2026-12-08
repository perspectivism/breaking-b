using System.Reflection;
using BreakingB.Ingestion.Download;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Sources;

/// <param name="Origin">Where it came from: null for the build, otherwise <c>foundry</c>, <c>manual</c> or <c>mapping_pack</c>.</param>
public sealed record ActiveDefinition(SourceDefinition Definition, string? Origin, string? OriginDetail, string? ApprovedBy);

/// <summary>The source definitions in use, and the Admin's own edits (ING-15, ING-17).</summary>
public static class Definitions
{
    public static IReadOnlyList<SourceDefinition> BuiltIn { get; } = LoadBuiltIn();

    /// <summary>The hosts releases come from (ING-02).</summary>
    public static OfficialHosts Hosts { get; } = new(["www.cms.gov"]);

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
            .. BuiltIn.Select(b => candidates.Where(c => c.Definition.Dataset == b.Dataset && c.Definition.Version > b.Version)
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

        if (!definition.LandingPages.All(p => Hosts.Allows(new Uri(p))))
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

    private static List<SourceDefinition> LoadBuiltIn()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var definitions = new List<SourceDefinition>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("sources/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            definitions.Add(SourceDefinition.Parse(reader.ReadToEnd()));
        }

        return definitions;
    }
}
