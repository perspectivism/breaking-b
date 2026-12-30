using System.Text.RegularExpressions;
using BreakingB.Catalog;
using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Ai;

/// <summary>
/// Code search with meaning (SRCH-03, AI-02): exact and prefix code matches first, then text and semantic matches
/// combined by reciprocal rank fusion. Search always works: without AI, without an index, or when the embedding model's
/// version no longer matches the index, it is text search alone (SRCH-05, AI-13).
/// </summary>
public sealed partial class SemanticSearch(NpgsqlDataSource database, SearchService text, Gate gate)
{
    public const string Feature = "search";

    /// <summary>
    /// The farthest cosine distance a semantic match may be. Proposed, not measured: the evaluation on a real model
    /// (P4) sets it.
    /// </summary>
    public const double Farthest = 0.6;

    // Recent query vectors, in memory only and never logged, so a search typed again is not sent again.
    private const int Remembered = 1000;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Index, string Q), ReadOnlyMemory<float>> _vectors = new();

    // The usual constant of reciprocal rank fusion: a lower rank still counts, without one list dominating.
    private const int FusionK = 60;

    /// <summary>The best matches, in the order a person reads them (<see cref="SearchService.InReadingOrder"/>).</summary>
    public async Task<SearchResponse> CodesAsync(string q, DateOnly date, bool levelOne, CancellationToken cancellationToken, bool byCode = false)
    {
        var best = await BestAsync(q, date, levelOne, cancellationToken, byCode);
        return best with { Items = SearchService.InReadingOrder(best.Items, q) };
    }

    /// <summary>The best matches, the best first: what the evaluation measures (AI-12).</summary>
    public async Task<SearchResponse> BestAsync(string q, DateOnly date, bool levelOne, CancellationToken cancellationToken, bool byCode = false)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var found = await text.CodesAsync(q, date, levelOne);

        // A code looked up as one, such as a value read from a file, may hold anything: it never goes to Foundry (WS-05).
        // An everyday name that found its group is answered already.
        if (byCode || !HasWords(q) || SearchService.Answered(found, q))
        {
            return found;
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        if (await EmbeddingIndex.ActiveAsync(connection) is not { ModelVersion: { } version } index)
        {
            return found;
        }

        var key = (index.Id, q.Trim().ToLowerInvariant());
        if (!_vectors.TryGetValue(key, out var vector))
        {
            // A typed CPT-shaped string goes to Foundry only under the attestation (CPT-05); otherwise the gate refuses.
            var outcome = await gate.EmbedAsync(new EmbedRequest(Feature, [q.Trim()]) { Deployment = index.Deployment, LevelOne = HasLevelOneShape(q) }, cancellationToken);
            if (outcome.Result is not { } embedded || embedded.Model != version)
            {
                if (outcome.Result is not null)
                {
                    AiTelemetry.EmbeddingMismatch();
                }

                return found;
            }

            vector = embedded.Vectors[0];
            if (_vectors.Count >= Remembered)
            {
                _vectors.Clear();
            }

            _vectors[key] = vector;
        }

        var near = (await connection.QueryAsync<Meant>(
            """
            WITH release AS (
              SELECT id FROM release.active_releases() WHERE dataset_id = 'hcpcs' AND serves @> @date::date),
            codes AS (
              SELECT c.code, c.long_description, c.short_description, d.is_long,
                encode(sha256(convert_to(d.text, 'UTF8')), 'hex') AS hash
              FROM ref.hcpcs_code c JOIN release r ON r.id = c.release_id
                CROSS JOIN LATERAL (VALUES (c.long_description, true), (c.short_description, false)) d(text, is_long)
              WHERE c.service_dates @> @date::date AND d.text IS NOT NULL),
            near AS (
              SELECT DISTINCT ON (codes.code) codes.code, codes.long_description, codes.short_description, codes.is_long,
                e.embedding <=> @vector::vector AS distance
              FROM codes JOIN search.code_embedding e ON e.index_id = @index AND e.text_sha256 = codes.hash
              WHERE e.embedding <=> @vector::vector <= @Farthest
              ORDER BY codes.code, distance, codes.is_long DESC)
            SELECT code AS Code, long_description AS Long, short_description AS Short, is_long AS LongMatched, distance AS Distance
            FROM near ORDER BY distance, code
            LIMIT @Most
            """,
            new { date, index = index.Id, vector = EmbeddingIndex.Text(vector), Farthest, SearchService.Most }))
            .Select(m => new Near(SearchService.Item(m.Code, m.Long, m.Short, "meaning", m.LongMatched), m.Distance));
        var licensed = await LicensedAsync(connection, index.Id, vector, date, levelOne, cancellationToken);
        SearchMetrics.Record("semantic", started);
        var closest = near.Concat(licensed).OrderBy(n => n.Distance).ThenBy(n => n.Item.Code, StringComparer.Ordinal).ToList();
        return found with
        {
            Items = Fuse(found.Items, closest, q),
            More = found.More || found.Items.Select(i => i.Code).Union(closest.Select(n => n.Item.Code)).Count() > SearchService.Most,
        };
    }

    /// <summary>
    /// Level I codes close in meaning, for a caller served them, while the AI use of CPT covers Foundry (CODE-05, CPT-10), and
    /// dental ones while the ADA license holds (CPT-11). When a permission ends, their vectors count for nothing from then on,
    /// and the next embedding run deletes them.
    /// </summary>
    private static async Task<IReadOnlyList<Near>> LicensedAsync(
        NpgsqlConnection connection, Guid index, ReadOnlyMemory<float> vector, DateOnly date, bool levelOne, CancellationToken cancellationToken)
    {
        var parameters = new { date, index, vector = EmbeddingIndex.Text(vector), Farthest, SearchService.Most, SearchService.DentalDataset };
        var near = (await connection.QueryAsync<Meant>(
            """
            WITH distances AS MATERIALIZED (
              SELECT code, text_sha256, embedding <=> @vector::halfvec AS distance FROM search.licensed_code_embedding
              WHERE index_id = @index AND code LIKE 'D%' AND (SELECT enabled FROM release.dental_content)),
            dental AS (
              SELECT DISTINCT ON (d.code) d.code, d.description
              FROM ref.dental_description d JOIN release.active_releases() r ON r.id = d.release_id AND r.serves @> @date::date
              WHERE r.dataset_id = @DentalDataset AND d.service_dates @> @date::date AND d.description IS NOT NULL
              ORDER BY d.code, d.modifier = '' DESC, d.modifier)
            SELECT d.code AS Code, NULL AS Long, d.description AS Short, false AS LongMatched, n.distance AS Distance
            FROM dental d JOIN distances n ON n.code = d.code AND n.text_sha256 = encode(sha256(convert_to(d.description, 'UTF8')), 'hex')
            WHERE n.distance <= @Farthest ORDER BY n.distance, d.code LIMIT @Most
            """,
            parameters)).Select(m => new Near(SearchService.DentalItem(m.Code, m.Short, "meaning"), m.Distance)).ToList();
        if (!levelOne)
        {
            return near;
        }

        // The closest texts through the vector index: enough for 20 codes with several texts each, in several years. The
        // index covers every embedding index and dental text too, so it is read on until enough of this one's are found.
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await connection.ExecuteAsync(ClosestSettings, transaction: transaction);
        var closest = (await connection.QueryAsync<(string Code, string Hash, double Distance)>(ClosestSql, parameters, transaction)).ToList();
        await transaction.CommitAsync(cancellationToken);
        return closest.Count == 0
            ? near
            : [.. near, .. (await SearchService.LevelOneNearAsync(connection, date, closest)).Select(n => new Near(n.Item, n.Distance))];
    }

    /// <summary>How far the vector index is read for <see cref="ClosestSql"/>, in its transaction.</summary>
    internal const string ClosestSettings = "SET LOCAL hnsw.ef_search = 200; SET LOCAL hnsw.iterative_scan = strict_order";

    /// <summary>The Level I texts closest to a search, by the vector index (SearchPlanTests).</summary>
    internal const string ClosestSql =
        """
        SELECT code, text_sha256, distance FROM (
          SELECT code, text_sha256, embedding <=> @vector::halfvec AS distance FROM search.licensed_code_embedding
          WHERE index_id = @index AND code < 'D' AND EXISTS (
            SELECT FROM ops.ai_attestation t JOIN ops.license_acceptance a ON a.id = t.acceptance_id
            WHERE t.destination = 'foundry' AND t.withdrawn_at IS NULL AND a.license = 'ama' AND a.withdrawn_at IS NULL)
          ORDER BY embedding <=> @vector::halfvec LIMIT 200) closest
        WHERE distance <= @Farthest
        """;

    /// <summary>
    /// Exact and prefix matches keep the lead, as do the codes of a service group asked for by an everyday name; the rest
    /// are ranked by both lists, each code once, before the near spellings of a search of several words.
    /// </summary>
    internal static IReadOnlyList<SearchItem> Fuse(IReadOnlyList<SearchItem> text, IReadOnlyList<Near> near, string q)
    {
        var lead = text.Where(i => i.Matched is "exact" or "prefix" || SearchService.Leads(i, q)).ToList();
        var loose = text.Where(i => SearchService.Loose(i, q)).ToList();
        var scores = new Dictionary<string, (double Score, SearchItem Item)>();
        void Add(SearchItem item, int rank) =>
            scores[item.Code] = scores.TryGetValue(item.Code, out var seen) ? (seen.Score + Score(rank), seen.Item) : (Score(rank), item);

        foreach (var (item, rank) in text.Except(lead).Except(loose).Select((item, rank) => (item, rank)))
        {
            Add(item, rank);
        }

        foreach (var (row, rank) in near.Where(n => lead.All(l => l.Code != n.Item.Code)).Select((row, rank) => (row, rank)))
        {
            Add(row.Item, rank);
        }

        return [.. lead.Concat(scores.Values.OrderByDescending(s => s.Score).ThenBy(s => s.Item.Code, StringComparer.Ordinal).Select(s => s.Item)).Concat(loose.Where(i => !scores.ContainsKey(i.Code))).Take(SearchService.Most)];
    }

    /// <summary>A rank's share in reciprocal rank fusion, counted from 0.</summary>
    internal static double Score(int rank) => 1.0 / (FusionK + rank + 1);

    /// <summary>Whether the search has a word to find by meaning, rather than a code or part of one.</summary>
    private static bool HasWords(string q) => Word().IsMatch(q);

    internal static bool HasLevelOneShape(string q) => Token().Matches(q).Any(t => CodeShape.IsLevelOne(t.Value.ToUpperInvariant()));

    [GeneratedRegex(@"\p{L}{3,}")]
    private static partial Regex Word();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Token();

    /// <summary>A code close in meaning, and how far.</summary>
    internal sealed record Near(SearchItem Item, double Distance);

    // LongMatched says whether the long description was the closer one.
    private sealed record Meant(string Code, string? Long, string? Short, bool LongMatched, double Distance);
}
