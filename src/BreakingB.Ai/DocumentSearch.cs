using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Ai;

/// <summary>A CMS passage an answer may cite (DOC-01), with where it is in its document.</summary>
public sealed record Passage(Guid VersionId, int Ordinal, string Title, string? Section, string? Heading, int FirstPage, int LastPage, string Url, string Text);

/// <summary>
/// Finds the CMS passages that ground an answer (AI-03): words and, when AI can embed the question, meaning, fused as in
/// code search. Only passages without Level I content (DOC-02), whatever the licenses, as ingestion keeps no text of one
/// that may hold it; without dental codes unless the ADA license is confirmed (CPT-11), as those keep their text; of the
/// versions in use; from addresses on cms.gov (AI-07).
/// </summary>
public sealed class DocumentSearch(NpgsqlDataSource database, Gate gate)
{
    /// <summary>The condition a chunk <c>c</c> meets to be sent to AI: no dental code, or the ADA license (CPT-11).</summary>
    internal const string Dental = $"\n  AND (NOT {CodeShape.DentalWordSql} OR (SELECT enabled FROM release.dental_content))";

    /// <summary>The most passages one answer gets.</summary>
    public const int Most = 6;

    private const int Candidates = 20;

    public async Task<IReadOnlyList<Passage>> FindAsync(string text, string feature, bool levelOne, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var words = (await connection.QueryAsync<Key>(
            $"""
            SELECT c.version_id AS VersionId, c.ordinal
            FROM search.document_chunk c JOIN release.document_version v ON v.id = c.version_id,
              websearch_to_tsquery('english', @text) q
            WHERE v.replaced_at IS NULL AND c.level_one = 'absent' AND c.text IS NOT NULL{Dental}
              AND to_tsvector('english', coalesce(c.heading, '') || ' ' || c.text) @@ q
            ORDER BY ts_rank_cd(to_tsvector('english', coalesce(c.heading, '') || ' ' || c.text), q) DESC, c.version_id, c.ordinal
            LIMIT @Candidates
            """,
            new { text, Candidates })).ToList();

        var near = await NearAsync(connection, text, feature, levelOne, cancellationToken);
        var scores = new Dictionary<Key, double>();
        foreach (var list in new[] { words, near })
        {
            foreach (var (key, rank) in list.Select((key, rank) => (key, rank)))
            {
                scores[key] = scores.GetValueOrDefault(key) + SemanticSearch.Score(rank);
            }
        }

        var chosen = scores.OrderByDescending(s => s.Value).ThenBy(s => s.Key.VersionId).ThenBy(s => s.Key.Ordinal).Select(s => s.Key).ToList();
        if (chosen.Count == 0)
        {
            return [];
        }

        var rows = (await connection.QueryAsync<Passage>(
            $"""
            SELECT c.version_id AS VersionId, c.ordinal, d.title, c.section, c.heading, c.first_page AS FirstPage, c.last_page AS LastPage, v.url, c.text
            FROM search.document_chunk c
              JOIN release.document_version v ON v.id = c.version_id
              JOIN release.document d ON d.id = v.document_id
            WHERE (c.version_id, c.ordinal) IN (SELECT * FROM unnest(@versions, @ordinals))
              AND v.replaced_at IS NULL AND c.level_one = 'absent' AND c.text IS NOT NULL{Dental}
            """,
            new { versions = chosen.Select(k => k.VersionId).ToArray(), ordinals = chosen.Select(k => k.Ordinal).ToArray() }))
            .Where(p => IsCms(p.Url))
            .ToDictionary(p => new Key(p.VersionId, p.Ordinal));
        return [.. chosen.Where(rows.ContainsKey).Select(k => rows[k]).Take(Most)];
    }

    /// <summary>Whether an address is on cms.gov, the only publisher an answer cites documents from (AI-07).</summary>
    public static bool IsCms(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && (uri.Host.Equals("cms.gov", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".cms.gov", StringComparison.OrdinalIgnoreCase));

    /// <summary>Passages close in meaning, or none when AI or the index cannot give them (AI-13).</summary>
    private async Task<List<Key>> NearAsync(NpgsqlConnection connection, string text, string feature, bool levelOne, CancellationToken cancellationToken)
    {
        if (await EmbeddingIndex.ActiveAsync(connection) is not { ModelVersion: { } version } index)
        {
            return [];
        }

        var outcome = await gate.EmbedAsync(new EmbedRequest(feature, [text]) { Deployment = index.Deployment, LevelOne = levelOne }, cancellationToken);
        if (outcome.Result is not { } embedded || embedded.Model != version)
        {
            if (outcome.Result is not null)
            {
                AiTelemetry.EmbeddingMismatch();
            }

            return [];
        }

        return (await connection.QueryAsync<Key>(
            """
            SELECT e.version_id AS VersionId, e.ordinal
            FROM search.chunk_embedding e JOIN release.document_version v ON v.id = e.version_id
            WHERE e.index_id = @index AND v.replaced_at IS NULL AND e.embedding <=> @vector::vector <= @Farthest
            ORDER BY e.embedding <=> @vector::vector, e.version_id, e.ordinal
            LIMIT @Candidates
            """,
            new { index = index.Id, vector = EmbeddingIndex.Text(embedded.Vectors[0]), SemanticSearch.Farthest, Candidates })).ToList();
    }

    private sealed record Key(Guid VersionId, int Ordinal);
}
