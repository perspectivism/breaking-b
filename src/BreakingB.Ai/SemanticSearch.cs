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
        var found = await text.CodesAsync(q, date, levelOne);

        // A code looked up as one, such as a value read from a file, may hold anything: it never goes to Foundry (WS-05).
        // An everyday name that found its group is answered already.
        if (byCode || !HasWords(q) || SearchService.Answered(found, q))
        {
            return found;
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        if (await EmbeddingIndex.ActiveAsync(connection) is not { ModelVersion: { } version } index
            || await ClosestAsync(connection, index.Id, index.Deployment, version, q, date, levelOne, SearchService.Most, cancellationToken) is not { } closest)
        {
            return found;
        }

        return found with
        {
            Items = Fuse(found.Items, closest, q),
            More = found.More || found.Items.Select(i => i.Code).Union(closest.Select(n => n.Item.Code)).Count() > SearchService.Most,
        };
    }

    /// <summary>
    /// The list the search box shows as it fills (SRCH-02): with <paramref name="all"/> false, what matches by words, at once,
    /// saying when matches by meaning are still to come; then all of it, those same codes first, so none moves under a
    /// pointer. A search whose vector is remembered is answered whole at once.
    /// </summary>
    public async Task<SearchResponse> StepAsync(string q, DateOnly date, bool levelOne, bool all, CancellationToken cancellationToken)
    {
        var found = await text.CodesAsync(q, date, levelOne);
        if (HasWords(q) && !SearchService.Answered(found, q))
        {
            await using var connection = await database.OpenConnectionAsync(cancellationToken);
            if (await EmbeddingIndex.ActiveAsync(connection) is { ModelVersion: { } version } index)
            {
                if (!all && !_vectors.ContainsKey(Key(index.Id, q)))
                {
                    if (await gate.EmbedAvailableAsync(HasLevelOneShape(q), cancellationToken) is null)
                    {
                        return found with { Items = First(found.Items, q), More = false, MeaningLater = true };
                    }
                }
                else
                {
                    // Without an answer from Foundry, the rest is what words found.
                    var closest = await ClosestAsync(connection, index.Id, index.Deployment, version, q, date, levelOne, Deep, cancellationToken) ?? [];
                    var worded = found.More && closest.Count > 0
                        ? await SearchService.HavingWordsAsync(connection, q, date, [.. closest.Select(n => n.Item)])
                        : new HashSet<string>();
                    var items = Together(found.Items, closest, worded, q);
                    return found with
                    {
                        Items = items,
                        More = found.More || found.Items.Concat(closest.Select(n => n.Item)).DistinctBy(i => i.Code).Count() > items.Count,
                    };
                }
            }
        }

        return found with { Items = SearchService.InReadingOrder(found.Items, q) };
    }

    private static (Guid Index, string Q) Key(Guid index, string q) => (index, q.Trim().ToLowerInvariant());

    /// <summary>The codes closest in meaning, the closest first; null when Foundry gives no answer that fits the index.</summary>
    private async Task<IReadOnlyList<Near>?> ClosestAsync(
        NpgsqlConnection connection, Guid index, string? deployment, string version, string q, DateOnly date, bool levelOne, int most, CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var key = Key(index, q);
        if (!_vectors.TryGetValue(key, out var vector))
        {
            // A typed CPT-shaped string goes to Foundry only under the attestation (CPT-05); otherwise the gate refuses.
            var outcome = await gate.EmbedAsync(new EmbedRequest(Feature, [q.Trim()]) { Deployment = deployment, LevelOne = HasLevelOneShape(q) }, cancellationToken);
            if (outcome.Result is not { } embedded || embedded.Model != version)
            {
                if (outcome.Result is not null)
                {
                    AiTelemetry.EmbeddingMismatch();
                }

                return null;
            }

            vector = embedded.Vectors[0];
            if (_vectors.Count >= Remembered)
            {
                _vectors.Clear();
            }

            _vectors[key] = vector;
        }

        IReadOnlyList<(string Hash, double Distance)> closest;
        await using (var transaction = await connection.BeginTransactionAsync(cancellationToken))
        {
            await connection.ExecuteAsync(ClosestSettings, transaction: transaction);
            closest = [.. await connection.QueryAsync<(string, double)>(ClosestTextsSql, new { index, vector = EmbeddingIndex.Text(vector), Farthest }, transaction)];
            await transaction.CommitAsync(cancellationToken);
        }

        var near = closest.Count == 0
            ? []
            : (await connection.QueryAsync<Meant>(
                DescribedSql, new { date, hashes = closest.Select(c => c.Hash).ToArray(), distances = closest.Select(c => c.Distance).ToArray(), Most = most }))
                .Select(m => new Near(SearchService.Item(m.Code, m.Long, m.Short, "meaning", m.LongMatched), m.Distance));
        var licensed = await LicensedAsync(connection, index, vector, date, levelOne, most, cancellationToken);
        SearchMetrics.Record("semantic", started);
        return [.. near.Concat(licensed).OrderBy(n => n.Distance).ThenBy(n => n.Item.Code, StringComparer.Ordinal)];
    }

    /// <summary>The most codes shown while matches by meaning are still to come: places are left for those.</summary>
    internal const int MostFirst = 15;

    // How many by meaning to look among: the closest 20 may all have a common word, and the first list has those.
    private const int Deep = 60;

    // Of the places left, those kept for codes that only mean the same, so the many codes of a common word do not take them all.
    private const int KeptClose = 3;

    /// <summary>
    /// What shows at once: the best matches by words. Near spellings wait, as they come after matches by meaning, unless
    /// nothing else matched one word, which may be a slip of the finger.
    /// </summary>
    internal static IReadOnlyList<SearchItem> First(IReadOnlyList<SearchItem> text, string q)
    {
        var firm = text.Where(i => i.Matched != "similar").Take(MostFirst).ToList();
        return SearchService.InReadingOrder(firm.Count > 0 ? firm : [.. text.Where(i => !SearchService.Loose(i, q)).Take(MostFirst)], q);
    }

    /// <summary>
    /// The whole list: <see cref="First"/> as it was, then more codes that have the words, those closest in meaning chosen,
    /// then the codes that only mean the same, the closest first, and near spellings.
    /// </summary>
    /// <param name="worded">The codes of <paramref name="closest"/> that have the words, beyond those in <paramref name="text"/>.</param>
    internal static IReadOnlyList<SearchItem> Together(IReadOnlyList<SearchItem> text, IReadOnlyList<Near> closest, IReadOnlySet<string> worded, string q)
    {
        var first = First(text, q);
        var shown = first.Select(i => i.Code).ToHashSet(StringComparer.Ordinal);
        var firm = text.Where(i => i.Matched != "similar" && !shown.Contains(i.Code)).ToDictionary(i => i.Code, StringComparer.Ordinal);
        var near = closest.Where(n => !shown.Contains(n.Item.Code))
            .Select(n => firm.GetValueOrDefault(n.Item.Code) ?? (worded.Contains(n.Item.Code) ? n.Item with { Matched = "words" } : n.Item)).ToList();
        var chosen = near.Where(i => i.Matched == "meaning").Take(KeptClose)
            .Concat(near).Concat(firm.Values).Concat(text.Where(i => i.Matched == "similar"))
            .DistinctBy(i => i.Code).Where(i => !shown.Contains(i.Code)).Take(SearchService.Most - first.Count).ToList();
        return
        [
            .. first,
            .. SearchService.InReadingOrder([.. chosen.Where(i => i.Matched is not ("meaning" or "similar"))], q),
            .. near.Where(i => i.Matched == "meaning" && chosen.Contains(i)),
            .. chosen.Where(i => i.Matched == "similar").OrderBy(i => i.Code, StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// Level I codes close in meaning, for a caller served them, while the AI use of CPT covers Foundry (CODE-05, CPT-10), and
    /// dental ones while the ADA license holds (CPT-11). When a permission ends, their vectors count for nothing from then on,
    /// and the next embedding run deletes them.
    /// </summary>
    private static async Task<IReadOnlyList<Near>> LicensedAsync(
        NpgsqlConnection connection, Guid index, ReadOnlyMemory<float> vector, DateOnly date, bool levelOne, int most, CancellationToken cancellationToken)
    {
        var parameters = new { date, index, vector = EmbeddingIndex.Text(vector), Farthest, Most = most, SearchService.DentalDataset };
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
            : [.. near, .. (await SearchService.LevelOneNearAsync(connection, date, closest, most)).Select(n => new Near(n.Item, n.Distance))];
    }

    /// <summary>How far the vector index is read for <see cref="ClosestSql"/>, in its transaction.</summary>
    internal const string ClosestSettings = "SET LOCAL hnsw.ef_search = 200; SET LOCAL hnsw.iterative_scan = strict_order";

    /// <summary>The Level II texts closest to a search, by the vector index (SearchPlanTests).</summary>
    internal const string ClosestTextsSql =
        """
        SELECT text_sha256, distance FROM (
          SELECT text_sha256, embedding <=> @vector::halfvec AS distance FROM search.code_embedding
          WHERE index_id = @index ORDER BY embedding <=> @vector::halfvec LIMIT 200) closest
        WHERE distance <= @Farthest
        """;

    /// <summary>
    /// The Level II codes those texts describe on the date, each with its closest one: a text of another release only finds
    /// nothing. The texts are picked out before anything is joined, which spares sorting every code of the release.
    /// </summary>
    internal const string DescribedSql =
        """
        WITH release AS (
          SELECT id FROM release.active_releases() WHERE dataset_id = 'hcpcs' AND serves @> @date::date),
        texts AS MATERIALIZED (
          SELECT c.code, c.long_description, c.short_description, d.is_long, encode(sha256(convert_to(d.text, 'UTF8')), 'hex') AS hash
          FROM ref.hcpcs_code c CROSS JOIN LATERAL (VALUES (c.long_description, true), (c.short_description, false)) d(text, is_long)
          WHERE c.release_id = ANY (ARRAY(SELECT id FROM release)) AND c.service_dates @> @date::date
            AND encode(sha256(convert_to(d.text, 'UTF8')), 'hex') = ANY (@hashes)),
        found AS (
          SELECT DISTINCT ON (t.code) t.code, t.long_description, t.short_description, t.is_long, n.distance
          FROM texts t JOIN unnest(@hashes, @distances) n(hash, distance) USING (hash)
          ORDER BY t.code, n.distance, t.is_long DESC)
        SELECT code AS Code, long_description AS Long, short_description AS Short, is_long AS LongMatched, distance AS Distance
        FROM found ORDER BY distance, code LIMIT @Most
        """;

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
