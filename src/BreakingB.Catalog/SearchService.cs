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
}

public sealed record SearchResponse(IReadOnlyList<SearchItem> Items, [property: Description("Always null in this version: the first 20 are all there is.")] string? Next)
{
    [Description("For code search, when no code set is loaded for the date and this caller may load one that covers it: the releases to send to POST /api/v1/catalog/loads (ING-23, SRCH-02). Null otherwise.")]
    public IReadOnlyList<Guid>? Load { get; init; }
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
}

public sealed record DescriptionItem(
    string Text,
    [property: Description("long or short.")] string Type,
    [property: Description("Who published it: CMS.")] string Source);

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

    public Task<SearchResponse> CodesAsync(string q, DateOnly date) => SearchAsync("ref.hcpcs_code", "code", q, date);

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
              (ARRAY['exact', 'prefix', 'words', 'similar'])[tier] AS Matched,
              to_tsvector('english', coalesce(long_description, '')) @@ websearch_to_tsquery('english', @q)
                OR coalesce(long_description, '') %> @q AS LongMatched
            FROM best ORDER BY tier, score DESC, code
            """;
    }

    /// <summary>The parameters of <see cref="Sql"/>; a prefix search treats LIKE's wildcards as absent.</summary>
    internal static object Parameters(string q, DateOnly date) =>
        new { q, prefix = q.Replace("%", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal), date };

    // CMS publishes a long and a short description; the long one leads (DESC-01).
    private static SearchItem Item(Found row) => Item(row.Code, row.Long, row.Short, row.Matched, row.LongMatched);

    /// <summary>A result from a code's descriptions; <paramref name="longMatched"/> says whether the long one matched.</summary>
    public static SearchItem Item(string code, string? longDescription, string? shortDescription, string matched, bool longMatched)
    {
        var row = new Found(code, longDescription, shortDescription, matched, longMatched);
        var descriptions = Descriptions.Distinct([new(row.Long ?? string.Empty, "long", "CMS"), new(row.Short ?? string.Empty, "short", "CMS")]);
        var matchedOther = row.Matched is "words" or "similar" or "meaning" && row.Long is not null && !row.LongMatched && descriptions.Count > 1;
        return new SearchItem(row.Code, row.Long ?? row.Short, row.Short, row.Matched)
        {
            Descriptions = descriptions,
            MatchedDescription = matchedOther ? row.Short : null,
        };
    }

    private sealed record Found(string Code, string? Long, string? Short, string Matched, bool LongMatched);
}
