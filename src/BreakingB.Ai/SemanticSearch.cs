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

    public async Task<SearchResponse> CodesAsync(string q, DateOnly date, CancellationToken cancellationToken, bool byCode = false)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var found = await text.CodesAsync(q, date);

        // A code looked up as one, such as a value read from a file, may hold anything: it never goes to Foundry (WS-05).
        if (byCode || !HasWords(q))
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

        var near = (await connection.QueryAsync<Near>(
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
            SELECT code AS Code, long_description AS Long, short_description AS Short, is_long AS LongMatched
            FROM near ORDER BY distance, code
            LIMIT @Most
            """,
            new { date, index = index.Id, vector = EmbeddingIndex.Text(vector), Farthest, SearchService.Most })).ToList();
        SearchMetrics.Record("semantic", started);
        return found with { Items = Fuse(found.Items, near) };
    }

    /// <summary>Exact and prefix matches keep the lead; the rest are ranked by both lists, each code once.</summary>
    internal static IReadOnlyList<SearchItem> Fuse(IReadOnlyList<SearchItem> text, IReadOnlyList<Near> near)
    {
        var lead = text.Where(i => i.Matched is "exact" or "prefix").ToList();
        var scores = new Dictionary<string, (double Score, SearchItem Item)>();
        void Add(SearchItem item, int rank) =>
            scores[item.Code] = scores.TryGetValue(item.Code, out var seen) ? (seen.Score + Score(rank), seen.Item) : (Score(rank), item);

        foreach (var (item, rank) in text.Except(lead).Select((item, rank) => (item, rank)))
        {
            Add(item, rank);
        }

        foreach (var (row, rank) in near.Where(n => lead.All(l => l.Code != n.Code)).Select((row, rank) => (row, rank)))
        {
            Add(SearchService.Item(row.Code, row.Long, row.Short, "meaning", row.LongMatched), rank);
        }

        return [.. lead.Concat(scores.Values.OrderByDescending(s => s.Score).ThenBy(s => s.Item.Code, StringComparer.Ordinal).Select(s => s.Item)).Take(SearchService.Most)];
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

    /// <summary>A code close in meaning; <see cref="LongMatched"/> says whether its long description was the closer one.</summary>
    internal sealed record Near(string Code, string? Long, string? Short, bool LongMatched);
}
