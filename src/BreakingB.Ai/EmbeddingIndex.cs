using System.Globalization;
using System.Text;
using BreakingB.Admin;
using Dapper;
using Npgsql;

namespace BreakingB.Ai;

/// <summary>What one run of the embedding builder did.</summary>
public sealed record EmbedReport(Guid? Index, string? State, int Passages, int Descriptions, Unavailable? Problem, string? Note = null)
{
    /// <summary>Whether nothing was done because another run is going.</summary>
    public bool Elsewhere { get; init; }
}

/// <summary>
/// Builds the embeddings semantic search reads (AI-02, DOC-01): passages without Level I content (DOC-02) and code
/// descriptions, each text its own (CODE-05). Level I descriptions, uploaded or CMS's, and passages with Level I content are
/// embedded only while the AI use of CPT covers Foundry (CPT-05), dental descriptions only under the ADA license (CPT-11);
/// their vectors go when that ends. Each index holds one model version. A new model, or a new version of the same one, builds a new index
/// beside the active one, and only a complete index replaces it; until then queries keep the active index and the model
/// that built it (AI-13). A replaced index is kept for <see cref="RollbackWindow"/>. At Foundry's limit it waits and carries
/// on, and it records how far it is for the people waiting for it (ADR 0079).
/// </summary>
public sealed class EmbeddingIndex(NpgsqlDataSource database, Gate gate, Foundry foundry, TimeProvider clock)
{
    public const string Feature = "embed_index";

    /// <summary>The only vector size this storage holds.</summary>
    public const int Dimensions = 1536;

    public static readonly TimeSpan RollbackWindow = TimeSpan.FromDays(7);

    private const int Batch = Gate.MostTexts;

    /// <summary>The most characters one call sends: about 25 thousand tokens.</summary>
    private const int MostText = 100_000;

    /// <summary>Smaller calls gain nothing: about the longest single passage, 1 thousand tokens.</summary>
    private const int LeastText = 4_000;

    /// <summary>How many calls in a row Foundry may throttle before the run stops until the next one.</summary>
    public const int MostThrottled = 10;

    /// <summary>The wait after a throttled call when Foundry names none, doubling up to <see cref="LongestWait"/>.</summary>
    public TimeSpan Backoff { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Limits are per minute, so no wait is longer; it also keeps a waiting run from looking dead.</summary>
    public TimeSpan LongestWait { get; init; } = TimeSpan.FromMinutes(1);

    // Characters the next call may hold: less after a throttled one, since a call larger than what a small quota allows a
    // minute would never go through; more again after one that did.
    private int _room = MostText;

    // The last call: its characters, and how long Foundry asked to wait. And how many in a row it throttled.
    private int _sent;
    private TimeSpan? _asked;
    private int _throttled;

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

    // CMS's Level II descriptions, long and short, each text once.
    private const string Plain =
        """
        SELECT DISTINCT t.text FROM ref.hcpcs_code c JOIN release.active_releases() r ON r.id = c.release_id,
          LATERAL (VALUES (c.long_description), (c.short_description)) t(text)
        WHERE r.dataset_id = 'hcpcs' AND t.text IS NOT NULL
        """;

    // Embedded only to learn which model version the deployment runs; nothing is stored from it.
    private const string Probe = "Breaking B embedding version check";

    /// <summary>The index queries use, or null when there is none.</summary>
    public static async Task<IndexRow?> ActiveAsync(NpgsqlConnection connection) =>
        await connection.QuerySingleOrDefaultAsync<IndexRow>(
            "SELECT id, deployment, model, model_version AS ModelVersion, state FROM search.embedding_index WHERE state = 'active'");

    /// <summary>Whether a run is due: AI was just turned on, data or permissions changed, one stopped, or an hour passed.</summary>
    public async Task<bool> DueAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<long>(BreakingB.Database.Queues.DueEmbedding) > 0;
    }

    /// <summary>Embeds what is missing, switches to a finished index, and drops what has expired. One run goes at a time.</summary>
    public async Task<EmbedReport> RunAsync(CancellationToken cancellationToken)
    {
        await using var turn = await database.OpenConnectionAsync(cancellationToken);
        if (!await turn.ExecuteScalarAsync<bool>("SELECT pg_try_advisory_lock(hashtextextended('search by meaning', 0))"))
        {
            return new EmbedReport(null, null, 0, 0, null) { Elsewhere = true };
        }

        try
        {
            await turn.ExecuteAsync(
                """
                INSERT INTO search.embedding_run (state, total, done, began, started_at, updated_at, inputs)
                SELECT 'running', 0, 0, 0, @now, @now, inputs FROM search.embedding_inputs
                ON CONFLICT (single) DO UPDATE SET state = excluded.state, total = 0, done = 0, began = 0, started_at = excluded.started_at,
                  updated_at = excluded.updated_at, problem = NULL, inputs = excluded.inputs
                """,
                new { now = clock.GetUtcNow() });
            var report = await BuildAsync(cancellationToken);
            var reason = report.Problem?.Reason ?? (report.Note is null ? null : Unavailable.Failed.Reason);
            await EndAsync(reason is null ? "done" : "stopped", reason);
            return report;
        }
        catch (Exception)
        {
            // Stopped with its process: the next one goes on at once. Anything else is a problem, tried again later.
            await EndAsync("stopped", cancellationToken.IsCancellationRequested ? null : Unavailable.Failed.Reason);
            throw;
        }
        finally
        {
            await turn.ExecuteAsync("SELECT pg_advisory_unlock(hashtextextended('search by meaning', 0))");
        }

        Task EndAsync(string state, string? problem) =>
            turn.ExecuteAsync(
                "UPDATE search.embedding_run SET state = @state, problem = @problem, updated_at = @now, inputs = CASE WHEN @state = 'stopped' AND @problem IS NULL THEN '' ELSE inputs END",
                new { state, problem, now = clock.GetUtcNow() });
    }

    private async Task<EmbedReport> BuildAsync(CancellationToken cancellationToken)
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
        await CountAsync(connection, target, levelOne);
        var passages = 0;
        var descriptions = 0;
        var probed = false;
        while (true)
        {
            var (done, problem, moved) = await StepAsync(connection, target, levelOne, cancellationToken);
            passages += done.Passages;
            descriptions += done.Descriptions;
            if (moved is not null)
            {
                var another = moved.Id != target.Id;
                target = moved;
                if (another)
                {
                    await CountAsync(connection, target, levelOne);
                }
            }

            if (problem == Unavailable.Busy && await WaitAsync(connection, cancellationToken))
            {
                continue;
            }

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
                if (probeProblem == Unavailable.Busy && await WaitAsync(connection, cancellationToken))
                {
                    probed = false;
                    continue;
                }

                if (probeProblem is not null)
                {
                    return new EmbedReport(target.Id, target.State, passages, descriptions, probeProblem);
                }

                if (probeMoved is null)
                {
                    break;
                }

                target = probeMoved;
                await CountAsync(connection, target, levelOne);
            }
        }

        // One with nothing in it, before any data has loaded, would say that searches can use it.
        if (target.State == "building" && await connection.ExecuteScalarAsync<bool>(
            """
            SELECT EXISTS (SELECT FROM search.code_embedding WHERE index_id = @Id) OR EXISTS (SELECT FROM search.chunk_embedding WHERE index_id = @Id)
              OR EXISTS (SELECT FROM search.licensed_code_embedding WHERE index_id = @Id)
            """,
            new { target.Id }))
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

    /// <summary>Records how much text the target needs and holds, in characters, as this run begins to fill it.</summary>
    private async Task CountAsync(NpgsqlConnection connection, IndexRow target, bool levelOne) =>
        await connection.ExecuteAsync(
            $"""
            WITH needed AS (
              SELECT length(c.text) AS size,
                EXISTS (SELECT FROM search.chunk_embedding e WHERE e.index_id = @Id AND e.version_id = c.version_id AND e.ordinal = c.ordinal) AS held
              FROM search.document_chunk c JOIN release.document_version v ON v.id = c.version_id
              WHERE v.replaced_at IS NULL AND {DocumentSearch.Sendable}
              UNION ALL
              SELECT length(d.text), EXISTS (SELECT FROM search.code_embedding e WHERE e.index_id = @Id AND e.text_sha256 = encode(sha256(convert_to(d.text, 'UTF8')), 'hex'))
              FROM ({Plain}) d
              UNION ALL
              SELECT length(d.text), EXISTS (
                SELECT FROM search.licensed_code_embedding e
                WHERE e.index_id = @Id AND e.code = d.code AND e.text_sha256 = encode(sha256(convert_to(d.text, 'UTF8')), 'hex'))
              FROM ({Licensed}) d),
            counted AS (SELECT coalesce(sum(size), 0) AS total, coalesce(sum(size) FILTER (WHERE held), 0) AS held FROM needed)
            UPDATE search.embedding_run SET total = c.total, done = c.held, began = c.held, started_at = @now, updated_at = @now FROM counted c
            """,
            new { target.Id, levelOne, levelOneDatasets = Catalog.SearchService.LevelOneDatasets, dentalDataset = Catalog.SearchService.DentalDataset, now = clock.GetUtcNow() });

    private async Task AdvanceAsync(NpgsqlConnection connection, int characters) =>
        await connection.ExecuteAsync(
            "UPDATE search.embedding_run SET done = least(total, done + @characters), updated_at = @now", new { characters, now = clock.GetUtcNow() });

    /// <summary>
    /// Waits after a throttled call, as long as Foundry asked, and makes the next one smaller; false once it throttled
    /// <see cref="MostThrottled"/> in a row.
    /// </summary>
    private async Task<bool> WaitAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        if (++_throttled >= MostThrottled)
        {
            return false;
        }

        _room = Math.Max(LeastText, _sent / 2);
        await AdvanceAsync(connection, 0);
        var wait = _asked ?? Backoff * Math.Pow(2, _throttled - 1);
        wait = wait < LongestWait ? wait : LongestWait;
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, clock, cancellationToken);
        }

        return true;
    }

    /// <summary>As many of these, in order, as the next call may hold; at least one.</summary>
    private List<T> Fitting<T>(IEnumerable<T> rows, Func<T, string> text)
    {
        var fitting = new List<T>();
        var size = 0;
        foreach (var row in rows)
        {
            size += text(row).Length;
            if (fitting.Count > 0 && size > _room)
            {
                break;
            }

            fitting.Add(row);
        }

        return fitting;
    }

    /// <summary>
    /// Embeds one batch of what the target lacks: passages first, those that may hold Level I content only under the AI use
    /// of CPT for Foundry (DOC-02), then CMS's descriptions, then licensed ones.
    /// </summary>
    private async Task<(Counts Done, Unavailable? Problem, IndexRow? Moved)> StepAsync(NpgsqlConnection connection, IndexRow target, bool levelOne, CancellationToken cancellationToken)
    {
        var passages = Fitting(await connection.QueryAsync<PassageRow>(
            $"""
            SELECT c.version_id AS VersionId, c.ordinal, c.text, c.level_one <> 'absent' AS LevelOne
            FROM search.document_chunk c JOIN release.document_version v ON v.id = c.version_id
            WHERE v.replaced_at IS NULL AND {DocumentSearch.Sendable}
              AND NOT EXISTS (SELECT 1 FROM search.chunk_embedding e WHERE e.index_id = @Id AND e.version_id = c.version_id AND e.ordinal = c.ordinal)
            ORDER BY c.version_id, c.ordinal LIMIT @Batch
            """,
            new { target.Id, Batch, levelOne }), p => p.Text);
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
            await AdvanceAsync(connection, passages.Sum(p => p.Text.Length));
            return (new Counts(passages.Count, 0), null, moved);
        }

        var descriptions = Fitting(await connection.QueryAsync<string>(
            $"""
            SELECT d.text FROM ({Plain}) d
            WHERE NOT EXISTS (SELECT 1 FROM search.code_embedding e WHERE e.index_id = @Id AND e.text_sha256 = encode(sha256(convert_to(d.text, 'UTF8')), 'hex'))
            ORDER BY d.text LIMIT @Batch
            """,
            new { target.Id, Batch }), d => d);
        if (descriptions.Count > 0)
        {
            var (vectors, problem, moved) = await EmbedAsync(connection, target, descriptions, cancellationToken);
            if (vectors is null)
            {
                return (new Counts(0, 0), problem, moved);
            }

            await connection.ExecuteAsync(
                "INSERT INTO search.code_embedding (index_id, text_sha256, embedding) SELECT @index, unnest(@hashes), unnest(@vectors::text[])::halfvec ON CONFLICT DO NOTHING",
                new { index = (moved ?? target).Id, hashes = descriptions.Select(Hash).ToArray(), vectors = Texts(vectors) });
            await AdvanceAsync(connection, descriptions.Sum(d => d.Length));
            return (new Counts(0, descriptions.Count), null, moved);
        }

        var licensed = Fitting(await connection.QueryAsync<LicensedRow>(
            $"""
            SELECT d.code, d.text, d.code ~ '^[0-9]' AS LevelOne FROM ({Licensed}) d
            WHERE NOT EXISTS (
              SELECT 1 FROM search.licensed_code_embedding e
              WHERE e.index_id = @Id AND e.code = d.code AND e.text_sha256 = encode(sha256(convert_to(d.text, 'UTF8')), 'hex'))
            ORDER BY d.code, d.text LIMIT @Batch
            """,
            new { target.Id, Batch, levelOne, levelOneDatasets = Catalog.SearchService.LevelOneDatasets, dentalDataset = Catalog.SearchService.DentalDataset }), d => d.Text);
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
            await AdvanceAsync(connection, licensed.Sum(d => d.Text.Length));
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
        var outcome = await gate.EmbedAsync(new EmbedRequest(Feature, texts) { Deployment = target.Deployment, LevelOne = levelOne, Once = true }, cancellationToken);
        (_sent, _asked) = (texts.Sum(t => t.Length), outcome.RetryAfter);
        if (outcome.Result is not { } result)
        {
            return (null, outcome.Problem, null);
        }

        (_throttled, _room) = (0, Math.Min(MostText, _room * 2));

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
