using System.Globalization;
using System.Text;
using BreakingB.Admin;
using Dapper;
using Npgsql;

namespace BreakingB.Ai;

/// <summary>What one run of the embedding builder did.</summary>
public sealed record EmbedReport(Guid? Index, string? State, int Passages, int Descriptions, Unavailable? Problem, string? Note = null);

/// <summary>
/// Builds the embeddings semantic search reads (AI-02, DOC-01): passages without Level I content (DOC-02) and code
/// descriptions, each text its own (CODE-05). Level I descriptions, uploaded or CMS's, and passages with Level I content are
/// embedded only while the AI use of CPT covers Foundry (CPT-05), dental descriptions only under the ADA license (CPT-11);
/// their vectors go when that ends. Each index holds one model version. A new model, or a new version of the same one, builds a new index
/// beside the active one, and only a complete index replaces it; until then queries keep the active index and the model
/// that built it (AI-13). A replaced index is kept for <see cref="RollbackWindow"/>.
/// </summary>
public sealed class EmbeddingIndex(NpgsqlDataSource database, Gate gate, Foundry foundry, TimeProvider clock)
{
    public const string Feature = "embed_index";

    /// <summary>The only vector size this storage holds.</summary>
    public const int Dimensions = 1536;

    public static readonly TimeSpan RollbackWindow = TimeSpan.FromDays(7);

    private const int Batch = 64;

    // The licensed descriptions that may be sent now, of every edition and release a search can use (CPT-03, CPT-05, CPT-11).
    private const string Licensed =
        """
        SELECT code, body AS text FROM search.cpt_description WHERE @levelOne
        UNION
        SELECT d.code, t.text FROM ref.level_one_description d
          JOIN release.active_releases() r ON r.id = d.release_id, LATERAL (VALUES (d.long_description), (d.short_description)) t(text)
        WHERE @levelOne AND r.dataset_id = ANY (@levelOneDatasets) AND t.text IS NOT NULL
        UNION
        SELECT d.code, d.description FROM ref.dental_description d JOIN release.active_releases() r ON r.id = d.release_id
        WHERE (SELECT enabled FROM release.dental_content) AND r.dataset_id = @dentalDataset AND d.description IS NOT NULL
        """;

    // Embedded only to learn which model version the deployment runs; nothing is stored from it.
    private const string Probe = "Breaking B embedding version check";

    /// <summary>The index queries use, or null when there is none.</summary>
    public static async Task<IndexRow?> ActiveAsync(NpgsqlConnection connection) =>
        await connection.QuerySingleOrDefaultAsync<IndexRow>(
            "SELECT id, deployment, model, model_version AS ModelVersion, state FROM search.embedding_index WHERE state = 'active'");

    /// <summary>Embeds what is missing, switches to a finished index, and drops what has expired.</summary>
    public async Task<EmbedReport> RunAsync(CancellationToken cancellationToken)
    {
        var role = foundry.Models[ModelRoles.Embeddings];
        if (role.Dimensions != Dimensions)
        {
            return new EmbedReport(null, null, 0, 0, null, $"The embeddings model gives {role.Dimensions?.ToString(CultureInfo.InvariantCulture) ?? "an unknown number of"} dimensions; this storage holds {Dimensions}.");
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var levelOne = (await CptState.ReadAsync(connection, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))).MaySend(Destinations.Foundry);
        await CleanAsync(connection, levelOne);
        var target = await TargetAsync(connection, role);
        var passages = 0;
        var descriptions = 0;
        var probed = false;
        while (true)
        {
            var (done, problem, moved) = await StepAsync(connection, target, levelOne, cancellationToken);
            passages += done.Passages;
            descriptions += done.Descriptions;
            target = moved ?? target;
            if (problem is not null)
            {
                return new EmbedReport(target.Id, target.State, passages, descriptions, problem);
            }

            if (done.Passages + done.Descriptions == 0)
            {
                // Nothing was missing, so nothing showed the model's version: ask once with a fixed text (AI-13).
                if (target.State != "active" || probed)
                {
                    break;
                }

                probed = true;
                var (_, probeProblem, probeMoved) = await EmbedAsync(connection, target, [Probe], cancellationToken);
                if (probeProblem is not null)
                {
                    return new EmbedReport(target.Id, target.State, passages, descriptions, probeProblem);
                }

                if (probeMoved is null)
                {
                    break;
                }

                target = probeMoved;
            }
        }

        if (target.State == "building")
        {
            await ActivateAsync(connection, target.Id);
            return new EmbedReport(target.Id, "active", passages, descriptions, null);
        }

        return new EmbedReport(target.Id, target.State, passages, descriptions, null);
    }

    /// <summary>Puts back the index most recently replaced, while it is still kept (AI-13).</summary>
    public async Task<bool> RollBackAsync()
    {
        await using var connection = await database.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var previous = await connection.QuerySingleOrDefaultAsync<Guid?>(
            "SELECT id FROM search.embedding_index WHERE state = 'retired' AND retired_at > @since ORDER BY retired_at DESC LIMIT 1",
            new { since = clock.GetUtcNow() - RollbackWindow }, transaction);
        if (previous is null)
        {
            return false;
        }

        await connection.ExecuteAsync(
            """
            UPDATE search.embedding_index SET state = 'retired', retired_at = @now WHERE state IN ('active', 'building');
            UPDATE search.embedding_index SET state = 'active', activated_at = @now, retired_at = NULL WHERE id = @previous;
            """,
            new { previous, now = clock.GetUtcNow() }, transaction);
        await transaction.CommitAsync();
        return true;
    }

    /// <summary>
    /// The index to fill: one being built for this deployment, else the active one if it is for it, else a new one.
    /// An index being built for another deployment is abandoned.
    /// </summary>
    private async Task<IndexRow> TargetAsync(NpgsqlConnection connection, RoleModel role)
    {
        var indexes = (await connection.QueryAsync<IndexRow>(
            "SELECT id, deployment, model, model_version AS ModelVersion, state FROM search.embedding_index WHERE state IN ('active', 'building')")).ToList();
        if (indexes.FirstOrDefault(i => i.State == "building") is { } building)
        {
            if (building.Deployment == role.Deployment && building.Model == role.Model)
            {
                return building;
            }

            await RetireAsync(connection, building.Id);
        }

        return indexes.FirstOrDefault(i => i.State == "active" && i.Deployment == role.Deployment && i.Model == role.Model)
            ?? await CreateAsync(connection, role, null);
    }

    /// <summary>
    /// Embeds one batch of what the target lacks: passages first, those that may hold Level I content only under the AI use
    /// of CPT for Foundry (DOC-02), then CMS's descriptions, then licensed ones.
    /// </summary>
    private async Task<(Counts Done, Unavailable? Problem, IndexRow? Moved)> StepAsync(NpgsqlConnection connection, IndexRow target, bool levelOne, CancellationToken cancellationToken)
    {
        var passages = (await connection.QueryAsync<PassageRow>(
            $"""
            SELECT c.version_id AS VersionId, c.ordinal, c.text, c.level_one <> 'absent' AS LevelOne
            FROM search.document_chunk c JOIN release.document_version v ON v.id = c.version_id
            WHERE v.replaced_at IS NULL AND {DocumentSearch.Sendable}
              AND NOT EXISTS (SELECT 1 FROM search.chunk_embedding e WHERE e.index_id = @Id AND e.version_id = c.version_id AND e.ordinal = c.ordinal)
            ORDER BY c.version_id, c.ordinal LIMIT @Batch
            """,
            new { target.Id, Batch, levelOne })).ToList();
        if (passages.Count > 0)
        {
            var (vectors, problem, moved) = await EmbedAsync(connection, target, [.. passages.Select(p => p.Text)], cancellationToken, passages.Any(p => p.LevelOne));
            if (vectors is null)
            {
                return (new Counts(0, 0), problem, moved);
            }

            await connection.ExecuteAsync(
                "INSERT INTO search.chunk_embedding (index_id, version_id, ordinal, embedding) SELECT @index, unnest(@versions), unnest(@ordinals), unnest(@vectors::text[])::vector ON CONFLICT DO NOTHING",
                new { index = (moved ?? target).Id, versions = passages.Select(p => p.VersionId).ToArray(), ordinals = passages.Select(p => p.Ordinal).ToArray(), vectors = Texts(vectors) });
            return (new Counts(passages.Count, 0), null, moved);
        }

        var descriptions = (await connection.QueryAsync<string>(
            """
            SELECT DISTINCT d.text FROM (
              SELECT unnest(ARRAY[c.long_description, c.short_description]) AS text
              FROM ref.hcpcs_code c JOIN release.active_releases() r ON r.id = c.release_id WHERE r.dataset_id = 'hcpcs') d
            WHERE d.text IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM search.code_embedding e WHERE e.index_id = @Id AND e.text_sha256 = encode(sha256(convert_to(d.text, 'UTF8')), 'hex'))
            ORDER BY d.text LIMIT @Batch
            """,
            new { target.Id, Batch })).ToList();
        if (descriptions.Count > 0)
        {
            var (vectors, problem, moved) = await EmbedAsync(connection, target, descriptions, cancellationToken);
            if (vectors is null)
            {
                return (new Counts(0, 0), problem, moved);
            }

            await connection.ExecuteAsync(
                "INSERT INTO search.code_embedding (index_id, text_sha256, embedding) SELECT @index, unnest(@hashes), unnest(@vectors::text[])::vector ON CONFLICT DO NOTHING",
                new { index = (moved ?? target).Id, hashes = descriptions.Select(Hash).ToArray(), vectors = Texts(vectors) });
            return (new Counts(0, descriptions.Count), null, moved);
        }

        var licensed = (await connection.QueryAsync<LicensedRow>(
            $"""
            SELECT d.code, d.text, d.code ~ '^[0-9]' AS LevelOne FROM ({Licensed}) d
            WHERE NOT EXISTS (
              SELECT 1 FROM search.licensed_code_embedding e
              WHERE e.index_id = @Id AND e.code = d.code AND e.text_sha256 = encode(sha256(convert_to(d.text, 'UTF8')), 'hex'))
            ORDER BY d.code, d.text LIMIT {Gate.MostTexts}
            """,
            new { target.Id, levelOne, levelOneDatasets = Catalog.SearchService.LevelOneDatasets, dentalDataset = Catalog.SearchService.DentalDataset })).ToList();
        if (licensed.Count > 0)
        {
            var (vectors, problem, moved) = await EmbedAsync(connection, target, [.. licensed.Select(d => d.Text)], cancellationToken, licensed.Any(d => d.LevelOne));
            if (vectors is null)
            {
                return (new Counts(0, 0), problem, moved);
            }

            await connection.ExecuteAsync(
                "INSERT INTO search.licensed_code_embedding (index_id, code, text_sha256, embedding) SELECT @index, unnest(@codes), unnest(@hashes), unnest(@vectors::text[])::halfvec ON CONFLICT DO NOTHING",
                new { index = (moved ?? target).Id, codes = licensed.Select(d => d.Code).ToArray(), hashes = licensed.Select(d => Hash(d.Text)).ToArray(), vectors = Texts(vectors) });
            return (new Counts(0, licensed.Count), null, moved);
        }

        return (new Counts(0, 0), null, null);
    }

    /// <summary>
    /// Embeds texts for the target. When Foundry names another model version than the target holds, the vectors go to a
    /// new index for that version, which then becomes the target.
    /// </summary>
    private async Task<(IReadOnlyList<ReadOnlyMemory<float>>? Vectors, Unavailable? Problem, IndexRow? Moved)> EmbedAsync(
        NpgsqlConnection connection, IndexRow target, IReadOnlyList<string> texts, CancellationToken cancellationToken, bool levelOne = false)
    {
        var outcome = await gate.EmbedAsync(new EmbedRequest(Feature, texts) { Deployment = target.Deployment, LevelOne = levelOne }, cancellationToken);
        if (outcome.Result is not { } result)
        {
            return (null, outcome.Problem, null);
        }

        if (result.Vectors.Any(v => v.Length != Dimensions))
        {
            return (null, Unavailable.Failed, null);
        }

        if (target.ModelVersion is null)
        {
            await connection.ExecuteAsync("UPDATE search.embedding_index SET model_version = @Model WHERE id = @Id", new { result.Model, target.Id });
            return (result.Vectors, null, target with { ModelVersion = result.Model });
        }

        if (target.ModelVersion == result.Model)
        {
            return (result.Vectors, null, null);
        }

        // The deployment now runs another version (AI-13): build a new index for it beside the active one.
        if (target.State == "building")
        {
            await RetireAsync(connection, target.Id);
        }

        var next = await CreateAsync(connection, new RoleModel(ModelRoles.Embeddings, target.Deployment, target.Model, "", [], Dimensions), result.Model);
        return (result.Vectors, null, next);
    }

    private async Task<IndexRow> CreateAsync(NpgsqlConnection connection, RoleModel role, string? version)
    {
        var id = await connection.ExecuteScalarAsync<Guid>(
            """
            INSERT INTO search.embedding_index (deployment, model, model_version, dimensions, state, created_at)
            VALUES (@Deployment, @Model, @version, @Dimensions, 'building', @now) RETURNING id
            """,
            new { role.Deployment, role.Model, version, Dimensions, now = clock.GetUtcNow() });
        return new IndexRow(id, role.Deployment, role.Model, version, "building");
    }

    /// <summary>Switches queries to a finished index; the one it replaces is kept for the rollback window.</summary>
    private async Task ActivateAsync(NpgsqlConnection connection, Guid id)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync(
            """
            UPDATE search.embedding_index SET state = 'retired', retired_at = @now WHERE state = 'active';
            UPDATE search.embedding_index SET state = 'active', activated_at = @now WHERE id = @id;
            """,
            new { id, now = clock.GetUtcNow() }, transaction);
        await transaction.CommitAsync();
    }

    private async Task RetireAsync(NpgsqlConnection connection, Guid id) =>
        await connection.ExecuteAsync("UPDATE search.embedding_index SET state = 'retired', retired_at = @now WHERE id = @id", new { id, now = clock.GetUtcNow() });

    /// <summary>Drops indexes past the rollback window, and vectors of passages whose document was replaced.</summary>
    // A passage that may no longer be sent loses its vectors too: one with Level I content once the AI use of CPT no
    // longer covers Foundry, one with a dental code once the ADA license is withdrawn (DOC-02, CPT-10, CPT-11). So does a
    // licensed description, and one no upload or release holds any more (CODE-05, CPT-06).
    private async Task CleanAsync(NpgsqlConnection connection, bool levelOne) =>
        await connection.ExecuteAsync(
            $"""
            DELETE FROM search.embedding_index WHERE state = 'retired' AND retired_at <= @since;
            DELETE FROM search.chunk_embedding e USING release.document_version v WHERE v.id = e.version_id AND v.replaced_at IS NOT NULL;
            DELETE FROM search.chunk_embedding e USING search.document_chunk c
              WHERE c.version_id = e.version_id AND c.ordinal = e.ordinal AND NOT ({DocumentSearch.Sendable});
            DELETE FROM search.licensed_code_embedding e WHERE NOT EXISTS (
              SELECT FROM ({Licensed}) d WHERE d.code = e.code AND encode(sha256(convert_to(d.text, 'UTF8')), 'hex') = e.text_sha256);
            """,
            new { since = clock.GetUtcNow() - RollbackWindow, levelOne, levelOneDatasets = Catalog.SearchService.LevelOneDatasets, dentalDataset = Catalog.SearchService.DentalDataset });

    /// <summary>The hex SHA-256 of a description, as the database computes it for the lookup.</summary>
    public static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>A vector in pgvector's text form.</summary>
    public static string Text(ReadOnlyMemory<float> vector) =>
        "[" + string.Join(',', vector.ToArray().Select(f => f.ToString("R", CultureInfo.InvariantCulture))) + "]";

    private static string[] Texts(IReadOnlyList<ReadOnlyMemory<float>> vectors) => [.. vectors.Select(Text)];

    public sealed record IndexRow(Guid Id, string Deployment, string Model, string? ModelVersion, string State);

    private sealed record PassageRow(Guid VersionId, int Ordinal, string Text, bool LevelOne);

    private sealed record LicensedRow(string Code, string Text, bool LevelOne);

    private sealed record Counts(int Passages, int Descriptions);
}
