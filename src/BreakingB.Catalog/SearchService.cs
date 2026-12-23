using System.ComponentModel;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;

namespace BreakingB.Catalog;

public sealed record SearchBody
{
    [Description("A code, part of one, or words from its description; at most 100 characters.")]
    public string Q { get; init; } = string.Empty;

    [Description("The date of service; today when omitted.")]
    public DateOnly? Date { get; init; }

    [Description("Look the text up as a code only, never by meaning, so it is never sent to an AI model: for a code typed into a line or read from a file (WS-05). Code search only.")]
    public bool? ByCode { get; init; }
}

public sealed record SearchResponse(IReadOnlyList<SearchItem> Items, [property: Description("Always null in this version: the first 20 are all there is.")] string? Next)
{
    [Description("For code search, when no code set is loaded for the date and this caller may load one that covers it: the releases to send to POST /api/v1/catalog/loads (ING-23, SRCH-02). Null otherwise.")]
    public IReadOnlyList<Guid>? Load { get; init; }

    [Description("True while files that list codes are still loading, so a code missing from the items may only not be loaded yet (ENG-14).")]
    public bool StillLoading { get; init; }
}

public sealed record SearchItem(
    string Code,
    [property: Description("The primary description: the long one, or the short one when there is no long one (DESC-01).")] string? Description,
    string? ShortDescription,
    [property: Description("exact, prefix, words, similar or meaning (semantic, when AI is available).")] string Matched)
{
    [Description("Every distinct description, the primary first, each once (DESC-02, DESC-05).")]
    public IReadOnlyList<DescriptionItem> Descriptions { get; init; } = [];

    [Description("The description that matched, when it is not the primary one (DESC-03).")]
    public string? MatchedDescription { get; init; }

    [Description("For a CPT code from an uploaded file: true when no CMS pricing file loaded for the date lists it, shown as \"Not priced by Medicare\"; it is never estimated (CPT-03). False otherwise.")]
    public bool NotPricedByMedicare { get; init; }
}

public sealed record DescriptionItem(
    string Text,
    [property: Description("long, medium or short.")] string Type,
    [property: Description("Who published it: CMS; AMA for a description from a CPT file an Admin uploaded (CPT-03); ADA for a dental code's description from CMS's relative value file, under the ADA license (CPT-11).")] string Source);

/// <summary>Descriptions shown once each (DESC-02).</summary>
public static partial class Descriptions
{
    /// <summary>
    /// The distinct descriptions, longest kind first: two that differ only in case, spacing or punctuation are one,
    /// and a shorter one that only cuts a longer one short is left out.
    /// </summary>
    public static IReadOnlyList<DescriptionItem> Distinct(IEnumerable<DescriptionItem> descriptions)
    {
        var kept = new List<(DescriptionItem Item, string Key)>();
        foreach (var item in descriptions.Where(d => !string.IsNullOrWhiteSpace(d.Text)))
        {
            var key = Key(item.Text);
            if (!kept.Any(k => k.Key.StartsWith(key, StringComparison.Ordinal)))
            {
                kept.Add((item, key));
            }
        }

        return [.. kept.Select(k => k.Item)];
    }

    private static string Key(string text) => Separators().Replace(text.ToLowerInvariant(), " ").Trim();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex Separators();
}

/// <summary>
/// Search of the codes and modifiers loaded for a date (SRCH-01, SRCH-03): exact and prefix matches of the
/// code, then full-text and trigram matches of its descriptions. Semantic matching joins them in the Ai module.
/// </summary>
public sealed class SearchService(NpgsqlDataSource database)
{
    public const int LongestQuery = 100;

    /// <summary>The dataset code search reads.</summary>
    public const string CodeDataset = "hcpcs";

    /// <summary>The most results one search returns.</summary>
    public const int Most = 20;

    /// <summary>
    /// CMS's codes for the date, the codes of CPT files an Admin uploaded (CPT-03), and the dental codes of the relative
    /// value file while the ADA license holds (CPT-11), ranked together.
    /// </summary>
    public async Task<SearchResponse> CodesAsync(string q, DateOnly date)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        q = q.Trim();
        await using var connection = await database.OpenConnectionAsync();
        var cms = await connection.QueryAsync<Found>(Sql("ref.hcpcs_code", "code"), Parameters(q, date));
        var uploaded = await connection.QueryAsync<Uploaded>(UploadedSql, Parameters(q, date));
        var dental = await connection.QueryAsync<Found>(DentalSql, Parameters(q, date));
        SearchMetrics.Record("code", started);

        // An uploaded code is Level I and a dental code the ADA's, neither of which CMS's code file holds (CODE-02), so
        // each code comes from one list.
        var tiers = new[] { "exact", "prefix", "words", "similar" };
        return new SearchResponse(
            [.. cms.Select(r => (Item: Item(r), r.Matched, r.Score))
                .Concat(uploaded.Select(r => (Item: Item(r), r.Matched, r.Score)))
                .Concat(dental.Select(r => (Item: DentalItem(r), r.Matched, r.Score)))
                .OrderBy(r => Array.IndexOf(tiers, r.Matched)).ThenByDescending(r => r.Score).ThenBy(r => r.Item.Code, StringComparer.Ordinal)
                .Take(Most)
                .Select(r => r.Item)],
            null);
    }

    public Task<SearchResponse> ModifiersAsync(string q, DateOnly date) => SearchAsync("ref.hcpcs_modifier", "modifier", q, date);

    private async Task<SearchResponse> SearchAsync(string table, string key, string q, DateOnly date)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        q = q.Trim();
        await using var connection = await database.OpenConnectionAsync();

        var rows = await connection.QueryAsync<Found>(
            Sql(table, key),
            Parameters(q, date));
        SearchMetrics.Record(key, started);
        return new SearchResponse([.. rows.Select(Item)], null);
    }

    /// <summary>The search query for one table; its plan is tested in SearchPlanTests.</summary>
    internal static string Sql(string table, string key)
    {
        // Parameterized throughout (SEC-03); only the table and column, from this class, are written in. One index lookup
        // per kind of match, each within the release serving the date, and only the best rows are scored
        // (docs/architecture/database.md#queries-and-indexes). A row takes its first match, in the order exact, prefix,
        // words, similar.
        var serving = $"c.{key} AS code, c.long_description, c.short_description, c.search_words FROM {table} c "
            + "WHERE c.release_id = ANY (ARRAY(SELECT id FROM release)) AND c.service_dates @> @date::date";
        return
            $"""
            WITH release AS (
              SELECT id FROM release.active_releases() WHERE dataset_id = 'hcpcs' AND serves @> @date::date),
            candidate AS (
              SELECT 1 AS tier, {serving} AND c.{key} = upper(@q)
              UNION ALL SELECT 2, {serving} AND c.{key} LIKE upper(@prefix) || '%'
              UNION ALL SELECT 3, {serving} AND c.search_words @@ websearch_to_tsquery('english', @q)
              UNION ALL SELECT 4, {serving} AND coalesce(c.long_description, c.short_description, '') %> @q),
            found AS (SELECT DISTINCT ON (code) * FROM candidate ORDER BY code, tier),
            best AS (
              SELECT code, long_description, short_description, tier,
                ts_rank(search_words, websearch_to_tsquery('english', @q))
                  + word_similarity(@q, coalesce(long_description, short_description, '')) AS score
              FROM found ORDER BY tier, score DESC, code LIMIT {Most})
            SELECT code AS Code, long_description AS Long, short_description AS Short,
              (ARRAY['exact', 'prefix', 'words', 'similar'])[tier] AS Matched, score::float8 AS Score,
              to_tsvector('english', coalesce(long_description, '')) @@ websearch_to_tsquery('english', @q)
                OR coalesce(long_description, '') %> @q AS LongMatched
            FROM best ORDER BY tier, score DESC, code
            """;
    }

    /// <summary>
    /// The search of uploaded CPT descriptions (CPT-03, CODE-05), with the parameters of <see cref="Sql"/>: each kind of
    /// match through its own index (SearchPlanTests), then each matched code's descriptions from the newest upload that
    /// holds it (upload IDs are UUIDv7, so they sort by time). Every type the file has is searched and shown.
    /// </summary>
    internal static readonly string UploadedSql =
        $"""
        WITH candidate AS (
          SELECT 1 AS tier, code FROM search.cpt_description WHERE code = upper(@q)
          UNION ALL SELECT 2, code FROM search.cpt_description WHERE code LIKE upper(@prefix) || '%'
          UNION ALL SELECT 3, code FROM search.cpt_description WHERE to_tsvector('english', body) @@ websearch_to_tsquery('english', @q)
          UNION ALL SELECT 4, code FROM search.cpt_description WHERE body %> @q),
        found AS (SELECT code, min(tier) AS tier FROM candidate GROUP BY code),
        scored AS (
          SELECT f.code, f.tier,
            max(d.body) FILTER (WHERE d.type = 'long') AS long,
            max(d.body) FILTER (WHERE d.type = 'medium') AS medium,
            max(d.body) FILTER (WHERE d.type = 'short') AS short,
            max(ts_rank(to_tsvector('english', d.body), websearch_to_tsquery('english', @q)) + word_similarity(@q, d.body)) AS score,
            (array_agg(d.type ORDER BY ts_rank(to_tsvector('english', d.body), websearch_to_tsquery('english', @q)) + word_similarity(@q, d.body) DESC, d.type))[1] AS best
          -- Each found code's newest description of each type, looked up by code, so through its index whatever the
          -- planner guesses of how many codes were found.
          FROM found f CROSS JOIN LATERAL (
            SELECT DISTINCT ON (type) type, body FROM search.cpt_description
            WHERE code = f.code ORDER BY type, upload_id DESC) d
          GROUP BY f.code, f.tier)
        SELECT code AS Code, long AS Long, medium AS Medium, short AS Short,
          (ARRAY['exact', 'prefix', 'words', 'similar'])[tier] AS Matched, score::float8 AS Score, best AS Best
        FROM scored ORDER BY tier, score DESC, code LIMIT {Most}
        """;

    /// <summary>
    /// The search of dental codes (CPT-11), with the parameters of <see cref="Sql"/>: the descriptions the physician fee
    /// schedule release serving the date was loaded with, only while the ADA license holds. A release holds about a
    /// thousand, so they are matched after its rows are read through the release index.
    /// </summary>
    internal static readonly string DentalSql =
        $"""
        WITH release AS (
          SELECT id FROM release.active_releases() WHERE dataset_id = '{DentalDataset}' AND serves @> @date::date),
        dental AS (
          SELECT DISTINCT ON (code) code, description FROM ref.dental_description
          WHERE release_id = ANY (ARRAY(SELECT id FROM release)) AND service_dates @> @date::date
            AND description IS NOT NULL AND (SELECT enabled FROM release.dental_content)
          ORDER BY code, modifier = '' DESC, modifier),
        candidate AS (
          SELECT code, description,
            CASE WHEN code = upper(@q) THEN 1
              WHEN code LIKE upper(@prefix) || '%' THEN 2
              WHEN to_tsvector('english', description) @@ websearch_to_tsquery('english', @q) THEN 3
              WHEN description %> @q THEN 4 END AS tier,
            ts_rank(to_tsvector('english', description), websearch_to_tsquery('english', @q)) + word_similarity(@q, description) AS score
          FROM dental)
        SELECT code AS Code, NULL AS Long, description AS Short, (ARRAY['exact', 'prefix', 'words', 'similar'])[tier] AS Matched,
          score::float8 AS Score, false AS LongMatched
        FROM candidate WHERE tier IS NOT NULL ORDER BY tier, score DESC, code LIMIT {Most}
        """;

    /// <summary>The dataset whose relative value file gives the dental descriptions (CPT-11).</summary>
    public const string DentalDataset = "physician-fee-schedule";

    /// <summary>Who holds the copyright of a dental code's description (CPT-11).</summary>
    public const string Ada = "ADA";

    /// <summary>The parameters of <see cref="Sql"/>; a prefix search treats LIKE's wildcards as absent.</summary>
    internal static object Parameters(string q, DateOnly date) =>
        new { q, prefix = q.Replace("%", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal), date };

    // CMS publishes a long and a short description; the long one leads (DESC-01).
    private static SearchItem Item(Found row) => Item(row.Code, row.Long, row.Short, row.Matched, row.LongMatched);

    // An uploaded file's descriptions, labeled AMA, the most complete first (DESC-01).
    private static SearchItem Item(Uploaded row)
    {
        var descriptions = Descriptions.Distinct(
            [new(row.Long ?? string.Empty, "long", Ama), new(row.Medium ?? string.Empty, "medium", Ama), new(row.Short ?? string.Empty, "short", Ama)]);
        var primary = row.Long ?? row.Medium ?? row.Short;
        var matched = row.Best switch { "long" => row.Long, "medium" => row.Medium, _ => row.Short };
        return new SearchItem(row.Code, primary, row.Short, row.Matched)
        {
            Descriptions = descriptions,
            MatchedDescription = row.Matched is "words" or "similar" && matched != primary && descriptions.Any(d => d.Text == matched) ? matched : null,
        };
    }

    /// <summary>Who published an uploaded description.</summary>
    public const string Ama = "AMA";

    /// <summary>A result from a code's descriptions; <paramref name="longMatched"/> says whether the long one matched.</summary>
    public static SearchItem Item(string code, string? longDescription, string? shortDescription, string matched, bool longMatched)
    {
        var row = new Found(code, longDescription, shortDescription, matched, 0, longMatched);
        var descriptions = Descriptions.Distinct([new(row.Long ?? string.Empty, "long", "CMS"), new(row.Short ?? string.Empty, "short", "CMS")]);
        var matchedOther = row.Matched is "words" or "similar" or "meaning" && row.Long is not null && !row.LongMatched && descriptions.Count > 1;
        return new SearchItem(row.Code, row.Long ?? row.Short, row.Short, row.Matched)
        {
            Descriptions = descriptions,
            MatchedDescription = matchedOther ? row.Short : null,
        };
    }

    // A dental code's description from CMS's relative value file: an abbreviation, labeled with the ADA as its holder.
    private static SearchItem DentalItem(Found row) =>
        new(row.Code, row.Short, row.Short, row.Matched) { Descriptions = row.Short is { } text ? [new(text, "short", Ada)] : [] };

    private sealed record Found(string Code, string? Long, string? Short, string Matched, double Score, bool LongMatched);

    private sealed record Uploaded(string Code, string? Long, string? Medium, string? Short, string Matched, double Score, string Best);
}
