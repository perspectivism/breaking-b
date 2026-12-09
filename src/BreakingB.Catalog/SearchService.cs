using System.ComponentModel;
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

public sealed record SearchResponse(IReadOnlyList<SearchItem> Items, [property: Description("Always null in this version: the first 20 are all there is.")] string? Next);

public sealed record SearchItem(
    string Code,
    [property: Description("The long description, or the short one when there is no long one.")] string? Description,
    string? ShortDescription,
    [property: Description("exact, prefix, words or similar.")] string Matched);

/// <summary>
/// Search of the codes and modifiers loaded for a date (SRCH-01, SRCH-03): exact and prefix matches of the
/// code, then full-text and trigram matches of its descriptions. Semantic matching arrives in B10.
/// </summary>
public sealed class SearchService(NpgsqlDataSource database)
{
    public const int LongestQuery = 100;

    private const int Most = 20;

    public Task<SearchResponse> CodesAsync(string q, DateOnly date) => SearchAsync("ref.hcpcs_code", "code", q, date);

    public Task<SearchResponse> ModifiersAsync(string q, DateOnly date) => SearchAsync("ref.hcpcs_modifier", "modifier", q, date);

    private async Task<SearchResponse> SearchAsync(string table, string key, string q, DateOnly date)
    {
        q = q.Trim();
        await using var connection = await database.OpenConnectionAsync();

        // Parameterized throughout (SEC-03); only the table and column, from this class, are written in.
        var rows = await connection.QueryAsync<SearchItem>(
            $"""
            WITH release AS (
              SELECT id FROM release.active_releases() WHERE dataset_id = 'hcpcs' AND serves @> @date::date),
            found AS (
              SELECT c.{key} AS code, coalesce(c.long_description, c.short_description) AS description, c.short_description,
                CASE WHEN c.{key} = upper(@q) THEN 'exact'
                  WHEN c.{key} LIKE upper(@prefix) || '%' THEN 'prefix'
                  WHEN to_tsvector('english', coalesce(c.long_description, '') || ' ' || coalesce(c.short_description, '')) @@ websearch_to_tsquery('english', @q) THEN 'words'
                  WHEN coalesce(c.long_description, c.short_description, '') %> @q THEN 'similar' END AS matched,
                ts_rank(to_tsvector('english', coalesce(c.long_description, '') || ' ' || coalesce(c.short_description, '')), websearch_to_tsquery('english', @q))
                  + word_similarity(@q, coalesce(c.long_description, c.short_description, '')) AS score
              FROM {table} c JOIN release r ON r.id = c.release_id
              WHERE c.service_dates @> @date::date)
            SELECT code AS Code, description AS Description, short_description AS ShortDescription, matched AS Matched FROM found
            WHERE matched IS NOT NULL
            ORDER BY array_position(ARRAY['exact', 'prefix', 'words', 'similar'], matched), score DESC, code
            LIMIT {Most}
            """,
            new { q, prefix = q.Replace("%", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal), date });
        return new SearchResponse([.. rows], null);
    }
}
