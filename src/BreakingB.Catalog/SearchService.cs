using System.ComponentModel;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;

namespace BreakingB.Catalog;

public sealed record SearchBody
{
    [Description("A code, part of one, words from its description, or all of it; at most 12,000 characters.")]
    public string Q { get; init; } = string.Empty;

    [Description("The date of service; today when omitted.")]
    public DateOnly? Date { get; init; }

    [Description("Look the text up as a code only, never by meaning, so it is never sent to an AI model: for a code typed into a line or read from a file (WS-05). Code search only.")]
    public bool? ByCode { get; init; }

    [Description("For a list that shows as it fills: \"first\" for the matches by words, at once, then, where the answer says meaningLater, \"all\" for those same codes in the same order with the close matches after them. Omit it for the 20 best matches in one answer. Code search only.")]
    public string? Step { get; init; }
}

/// <summary>The steps of <see cref="SearchBody.Step"/>.</summary>
public static class SearchSteps
{
    public const string First = "first";
    public const string All = "all";
}

public sealed record SearchResponse(
    [property: Description("At most 20, the best matches: the exact code, codes that start with the text, codes of the CMS service groups it is an everyday name of, such as \"office visit\", descriptions that start with it, descriptions with its words, codes whose service group has its words, near spellings, then matches by meaning alone; for several words, those by meaning come before near spellings. Each kind is in code order, except those of service groups, which stay together by group, and those by meaning, closest first.")] IReadOnlyList<SearchItem> Items,
    [property: Description("Always null in this version: more says whether anything was left out.")] string? Next)
{
    [Description("Whether more matched than the items listed: another word narrows the search.")]
    public required bool More { get; init; }

    [Description("For code search, when no code set is loaded for the date and this caller may load one that covers it: the releases to send to POST /api/v1/catalog/loads (ING-23, SRCH-02). Null otherwise.")]
    public IReadOnlyList<Guid>? Load { get; init; }

    [Description("True while files that list codes are still loading, so a code missing from the items may only not be loaded yet (ENG-14).")]
    public bool StillLoading { get; init; }

    [Description("True for step \"first\" when matches by meaning are still to come: ask again with step \"all\". False otherwise.")]
    public bool MeaningLater { get; init; }
}

public sealed record SearchItem(
    string Code,
    [property: Description("The primary description: the long one, or the short one when there is no long one (DESC-01).")] string? Description,
    string? ShortDescription,
    [property: Description("exact, prefix, group (by the CMS service group in medicareGroup), words, similar or meaning (semantic, when AI is available).")] string Matched)
{
    [Description("Every distinct description, the primary first, each once (DESC-02, DESC-05).")]
    public IReadOnlyList<DescriptionItem> Descriptions { get; init; } = [];

    [Description("The description that matched, when it is not the primary one (DESC-03).")]
    public string? MatchedDescription { get; init; }

    [Description("For a code found by its CMS service group (SRCH-01): the group's name, from CMS's Restructured BETOS Classification System. Null otherwise.")]
    public string? MedicareGroup { get; init; }

    [Description("For a CPT code from an uploaded file: true when no CMS pricing file loaded for the date lists it, shown as \"Not priced by Medicare\"; it is never estimated (CPT-03). False otherwise.")]
    public bool NotPricedByMedicare { get; init; }
}

public sealed record DescriptionItem(
    string Text,
    [property: Description("long, medium or short.")] string Type,
    [property: Description("Who published it: CMS; AMA for a description from a CPT file an Admin uploaded (CPT-03), shown instead of CMS's for the codes the file has; ADA for a dental code's description from CMS's relative value file, under the ADA license (CPT-11); Breaking B for its own words for what Medicare pays with a CPT modifier (MOD-02).")] string Source)
{
    [Description("For a description from an uploaded CPT file, the file's name (EXP-03). Null otherwise.")]
    public string? File { get; init; }

    [Description("For a description from an uploaded CPT file, its edition year (CPT-03). Null otherwise.")]
    public int? Edition { get; init; }
}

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

    /// <summary>Whether a description of the code starts with these words, whatever the case and punctuation.</summary>
    internal static bool Starts(SearchItem item, string q) =>
        Key(q) is { Length: > 0 } words
        && item.Descriptions.Select(d => d.Text).Append(item.MatchedDescription ?? string.Empty).Any(d => Key(d).StartsWith(words, StringComparison.Ordinal));

    private static string Key(string text) => Separators().Replace(text.ToLowerInvariant(), " ").Trim();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex Separators();
}

/// <summary>
/// Search of the codes and modifiers loaded for a date (SRCH-01, SRCH-03): exact and prefix matches of the
/// code, then full-text and trigram matches of its descriptions. Semantic matching joins them in the Ai module.
/// </summary>
public sealed partial class SearchService(NpgsqlDataSource database)
{
    /// <summary>The longest search: a whole description, of which CMS's longest is 10,001 characters, a laboratory panel's.</summary>
    public const int LongestQuery = 12_000;

    // Spellings are compared by the opening of a search only: comparing thousands of characters with every description
    // takes seconds. Its words, and whether a description starts with it, are looked for in full.
    private const int LongestOpening = 100;

    /// <summary>Whether the search is longer than anyone types: a description pasted whole.</summary>
    internal static bool Pasted(string q) => q.Length > LongestOpening;

    /// <summary>The dataset code search reads.</summary>
    public const string CodeDataset = "hcpcs";

    /// <summary>The most results one search returns.</summary>
    public const int Most = 20;

    // One more than is returned, so a search can say that there are more.
    private const int Read = Most + 1;

    /// <summary>
    /// The matches in the order a person reads them (SRCH-02): the exact code, codes that start with the text, those of the
    /// service groups it is an everyday name of (<see cref="ServiceGroups"/>), descriptions that start with it, as CMS's name
    /// the item first ("Walker, folding"), those that only have its words, codes whose service group has them, near
    /// spellings, which never come before a code that has the words, then matches by meaning alone; for several words, near spellings come last (<see cref="Loose"/>). Codes run in order within each kind, so a family stays together, and a
    /// service group's codes stay under its name; the ones by meaning stay closest first. Which matches are listed is
    /// decided before, by how well they match.
    /// </summary>
    public static IReadOnlyList<SearchItem> InReadingOrder(IReadOnlyList<SearchItem> items, string q)
    {
        var meant = items.Where(i => i.Matched == "meaning").ToList();
        var loose = meant.Count == 0 ? [] : items.Where(i => Loose(i, q)).ToList();
        return
        [
            .. items.Except(meant).Except(loose).OrderBy(Kind).ThenBy(i => i.Matched == "group" ? ServiceGroups.Rank(i, q) : 0)
                .ThenBy(i => i.MedicareGroup, StringComparer.Ordinal).ThenBy(i => i.Code, StringComparer.Ordinal),
            .. meant,
            .. loose.OrderBy(i => i.Code, StringComparer.Ordinal),
        ];

        int Kind(SearchItem item) => item.Matched switch
        {
            "exact" => 0,
            "prefix" => 1,
            "group" => ServiceGroups.Leads(item, q) ? 2 : 5,
            "similar" => Begins(item) ? 6 : 7,
            _ => Begins(item) ? 3 : 4,
        };

        bool Begins(SearchItem item) => Descriptions.Starts(item, q) || Joined(q).Any(j => Descriptions.Starts(item, j.Said));
    }

    /// <summary>
    /// Whether a match is only a near spelling of a search of several words. It may be like one of them alone, as every neck
    /// brace is like "cervical rfa", so a match by the meaning of them all is better.
    /// </summary>
    public static bool Loose(SearchItem item, string q) => item.Matched == "similar" && q.Trim().Contains(' ', StringComparison.Ordinal);

    /// <summary>Whether a match is of a service group the search is an everyday name of, so it stays ahead of matches by words or meaning.</summary>
    public static bool Leads(SearchItem item, string q) => ServiceGroups.Leads(item, q);

    /// <summary>
    /// Whether a search says an everyday name and nothing else, and found codes by it: that answers it, so matches by
    /// meaning would only add codes of other things.
    /// </summary>
    public static bool Answered(SearchResponse found, string q) =>
        ServiceGroups.Besides(q) is null && found.Items.Any(i => ServiceGroups.Leads(i, q));

    /// <summary>
    /// CMS's codes for the date; with <paramref name="levelOne"/>, Level I codes by the descriptions of the CPT files an
    /// Admin uploaded (CPT-03) and of CMS's fee schedules (CPT-02); and the dental codes of the relative value file while
    /// the ADA license holds (CPT-11), ranked together.
    /// </summary>
    /// <param name="levelOne">Whether the caller is served Level I content (CPT-10). Without it, none takes a place in the results.</param>
    public async Task<SearchResponse> CodesAsync(string q, DateOnly date, bool levelOne)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        q = XRay().Replace(q.Trim(), "x-ray");
        await using var connection = await database.OpenConnectionAsync();
        var cms = await connection.QueryAsync<Found>(Sql("ref.hcpcs_code", "code"), Parameters(q, date));
        var licensed = levelOne ? await connection.QueryAsync<LevelOne>(LevelOneSql, Parameters(q, date)) : [];
        var dental = await connection.QueryAsync<Found>(DentalSql, Parameters(q, date));
        const string Split = "MedicareGroup,Narrowed";
        var inGroups = (await connection.QueryAsync(GroupSql, (Found row, string name, bool narrowed) => (Item: Item(row) with { MedicareGroup = name }, narrowed), GroupParameters(q, date), splitOn: Split))
            .Concat(levelOne ? await connection.QueryAsync(LevelOneGroupSql, (LevelOne row, string name, bool narrowed) => (Item: Item(row) with { MedicareGroup = name }, narrowed), GroupParameters(q, date), splitOn: Split) : [])
            .ToList();
        SearchMetrics.Record("code", started);

        // CMS's code file holds neither Level I nor dental codes (CODE-02), so each code comes from one of these lists, and
        // may be in a service group too: an everyday name of the group is the better reason, its own words the lesser one.
        var named = ServiceGroups.Of(q).Count > 0;
        string[] tiers = named ? ["exact", "prefix", "group", "words", "similar"] : ["exact", "prefix", "words", "group", "similar"];
        (SearchItem Item, string Matched, double Score)[] described =
            [
                .. cms.Select(r => (Item: Item(r), r.Matched, r.Score)),
                .. licensed.Select(r => (Item: Item(r), r.Matched, r.Score)),
                .. dental.Select(r => (Item: DentalItem(r), r.Matched, r.Score)),
            ];
        // The words beside an everyday name, as in "knee brace hinged", choose among its codes. When no code of its groups has
        // them, descriptions that have the whole search answer it; when there are none either, all of its codes are better than
        // nothing. CPT descriptions abbreviate or leave out much, so when only Level II codes have the words, the CPT codes stay:
        // "er visit level 3" is the usual visits too, and not only the Level II code that says "level 3".
        SearchItem[] grouped = [.. inGroups.Where(g => g.narrowed).Select(g => g.Item)];
        if (grouped.Length == 0 && !described.Any(d => d.Matched != "similar"))
        {
            grouped = [.. inGroups.Select(g => g.Item)];
        }
        else if (grouped.Length > 0 && !grouped.Any(IsLevelOne))
        {
            grouped = [.. grouped, .. inGroups.Select(g => g.Item).Where(IsLevelOne)];
        }

        // Near spellings of an everyday name are of other things: "per visit" for "er visit".
        return Response(
            Close([
                .. grouped.Select(i => (Item: i, i.Matched, Score: (double)-ServiceGroups.Rank(i, q))),
                .. described.Where(d => d.Matched != "similar" || !named || grouped.Length == 0),
            ])
                .OrderBy(r => Array.IndexOf(tiers, r.Matched)).ThenByDescending(r => r.Score).ThenBy(r => r.Item.MedicareGroup, StringComparer.Ordinal)
                .ThenBy(r => r.Item.Code, StringComparer.Ordinal)
                .Select(r => r.Item).DistinctBy(i => i.Code));
    }

    /// <summary>
    /// Those of the codes whose descriptions have the words of the search. Asked of a few codes found by meaning, when more
    /// had the words than were read: one that has them is not only a close match.
    /// </summary>
    public static async Task<IReadOnlySet<string>> HavingWordsAsync(NpgsqlConnection connection, string q, DateOnly date, IReadOnlyCollection<SearchItem> items)
    {
        var parameters = new DynamicParameters(Parameters(XRay().Replace(q.Trim(), "x-ray"), date));
        parameters.Add("codes", items.Select(i => i.Code).ToArray());
        parameters.Add("texts", items.Select(i => string.Join(' ', i.Descriptions.Select(d => d.Text))).ToArray());
        return (await connection.QueryAsync<string>(
            $"SELECT t.code FROM unnest(@codes, @texts) t(code, body) WHERE to_tsvector('english', t.body) @@ {Asked}", parameters)).ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsLevelOne(SearchItem item) => char.IsAsciiDigit(item.Code[0]);

    // How alike a near spelling must be beside real matches: "cane" and "cannula" are not (0.6, the least PostgreSQL calls similar).
    private const double Alike = 0.7;

    /// <summary>Without the near spellings that are only somewhat alike, unless nothing matched better.</summary>
    private static IEnumerable<(SearchItem Item, string Matched, double Score)> Close(IReadOnlyList<(SearchItem Item, string Matched, double Score)> matches) =>
        matches.All(m => m.Matched == "similar") ? matches : matches.Where(m => m.Matched != "similar" || m.Score >= Alike);

    private static SearchResponse Response(IEnumerable<SearchItem> best)
    {
        var read = best.Take(Read).ToList();
        return new SearchResponse([.. read.Take(Most)], null) { More = read.Count > Most };
    }

    /// <summary>
    /// The primary description (DESC-01) of each of these codes on its date, for a file that lists codes (DESC-05). A code
    /// without one is left out; Level I codes are too, unless the caller is served them (CPT-10). All dates are asked for at
    /// once: a file with a year of claims has hundreds.
    /// </summary>
    public static async Task<IReadOnlyDictionary<(string Code, DateOnly Date), DescriptionItem>> PrimaryAsync(
        NpgsqlConnection connection, IReadOnlyCollection<(string Code, DateOnly Date)> keys, bool levelOne)
    {
        var parameters = new { codes = keys.Select(k => k.Code).ToArray(), dates = keys.Select(k => k.Date).ToArray(), levelOne = LevelOneDatasets };
        var found = (await connection.QueryAsync(ListedSql, (DateOnly date, Found row) => (Item: Item(row), date), parameters, splitOn: "Code"))
            .Concat(await connection.QueryAsync(ListedDentalSql, (DateOnly date, Found row) => (Item: DentalItem(row), date), parameters, splitOn: "Code"))
            .Concat(levelOne ? await connection.QueryAsync(ListedLevelOneSql, (DateOnly date, LevelOne row) => (Item: Item(row), date), parameters, splitOn: "Code") : []);
        var primary = new Dictionary<(string, DateOnly), DescriptionItem>();
        foreach (var (item, date) in found.Where(f => f.Item.Descriptions.Count > 0))
        {
            primary.TryAdd((item.Code, date), item.Descriptions[0]);
        }

        return primary;
    }

    // The releases in use are worked out once, then each code is one index lookup in the release serving its date: a join
    // the planner may turn into a read of the whole table is kept out by OFFSET 0.
    internal const string ListedSql =
        """
        WITH active AS MATERIALIZED (SELECT id, serves FROM release.active_releases() WHERE dataset_id = 'hcpcs')
        SELECT k.date, c.*
        FROM unnest(@codes, @dates) k(code, date) JOIN active r ON r.serves @> k.date
          CROSS JOIN LATERAL (
            SELECT code AS Code, long_description AS Long, short_description AS Short, 'exact' AS Matched, 1::float8 AS Score, true AS LongMatched
            FROM ref.hcpcs_code WHERE release_id = r.id AND service_dates @> k.date AND code = k.code OFFSET 0) c
        """;

    internal const string ListedDentalSql =
        $"""
        WITH active AS MATERIALIZED (
          SELECT id, serves FROM release.active_releases() WHERE dataset_id = '{DentalDataset}' AND (SELECT enabled FROM release.dental_content))
        SELECT k.date, c.*
        FROM unnest(@codes, @dates) k(code, date) JOIN active r ON r.serves @> k.date
          CROSS JOIN LATERAL (
            SELECT code AS Code, NULL AS Long, description AS Short, 'exact' AS Matched, 1::float8 AS Score, false AS LongMatched
            FROM ref.dental_description WHERE release_id = r.id AND service_dates @> k.date AND code = k.code AND description IS NOT NULL
            ORDER BY modifier = '' DESC, modifier LIMIT 1) c
        """;

    internal static readonly string ListedLevelOneSql =
        $"""
        WITH active AS MATERIALIZED (SELECT id, dataset_id, serves FROM release.active_releases() WHERE dataset_id = ANY (@levelOne)),
        day AS MATERIALIZED (SELECT d.date, ARRAY({EditionOn("d.date")}) AS edition FROM (SELECT DISTINCT unnest(@dates) AS date) d)
        SELECT b.date, b.code AS Code, a.long AS AmaLong, a.medium AS AmaMedium, a.short AS AmaShort, c.long AS CmsLong, c.short AS CmsShort,
          'exact' AS Matched, 1::float8 AS Score, NULL::text AS Best, {Files}
        FROM unnest(@codes, @dates) b(code, date) JOIN day ON day.date = b.date
          {DescriptionsOf("day.edition", "(SELECT id, dataset_id FROM active WHERE serves @> b.date)", "b.date")}
        """;

    // The words searched, or the search with two of them written as one (Joined).
    private const string Asked =
        "(CASE WHEN @joined::text IS NULL THEN websearch_to_tsquery('english', @q) ELSE websearch_to_tsquery('english', @q) || to_tsquery('english', @joined) END)";

    // How well a description has the words. One that starts with them is about them, so it outranks any that only has them (a
    // rank and a similarity are each at most 1). One with two of them written as one is ranked as that word finds it, before
    // the others: "wheel chair" lists what "wheelchair" does, not the parts whose descriptions say both.
    private static string Score(string words, params string[] texts)
    {
        string Ranked(string query, string said, string prefix) =>
            $"ts_rank({words}, {query}) + word_similarity({said}, coalesce({string.Join(", ", texts)}, '')) + CASE WHEN {string.Join(" OR ", texts.Select(t => $"{t} ILIKE {prefix} || '%'"))} THEN 2 ELSE 0 END";
        return $"coalesce((SELECT max(4 + {Ranked("to_tsquery('english', j.query)", "j.said", "j.said")}) FROM unnest(@said::text[], @queries::text[]) j(said, query) WHERE {words} @@ to_tsquery('english', j.query)), {Ranked(Asked, "@opening", "@prefix")})";
    }

    /// <param name="levelOne">Whether the caller is served CPT content (CPT-10): the CPT modifiers Breaking B prices with are then listed too.</param>
    public async Task<SearchResponse> ModifiersAsync(string q, DateOnly date, bool levelOne)
    {
        var found = await SearchAsync("ref.hcpcs_modifier", "modifier", q, date);
        if (levelOne)
        {
            await using var connection = await database.OpenConnectionAsync();
            if (await CptModifiers.SearchAsync(connection, q, date) is { Count: > 0 } licensed)
            {
                // A near spelling is only worth a place when nothing matches better.
                var all = InReadingOrder([.. licensed, .. found.Items.Where(i => i.Matched != "similar")], q);
                return found with { Items = [.. all.Take(Most)], More = found.More || all.Count > Most };
            }
        }

        return found with { Items = InReadingOrder(found.Items, q) };
    }

    private async Task<SearchResponse> SearchAsync(string table, string key, string q, DateOnly date)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        q = q.Trim();
        await using var connection = await database.OpenConnectionAsync();

        var rows = await connection.QueryAsync<Found>(
            Sql(table, key),
            Parameters(q, date));
        SearchMetrics.Record(key, started);
        return Response(Close([.. rows.Select(r => (Item(r), r.Matched, r.Score))]).Select(r => r.Item));
    }

    /// <summary>The search query for one table; its plan is tested in SearchPlanTests.</summary>
    internal static string Sql(string table, string key)
    {
        // Parameterized throughout (SEC-03); only the table and column, from this class, are written in. One index lookup
        // per kind of match, each within the release serving the date, and only the best rows are scored
        // (docs/architecture/database.md#queries-and-indexes). A row takes its first match, in the order exact, prefix,
        // words, similar. Similar words are the slowest to look for, and only worth it while the others left room, as in LevelOneSql.
        var serving = $"c.{key} AS code, c.long_description, c.short_description, c.search_words FROM {table} c "
            + "WHERE c.release_id = ANY (ARRAY(SELECT id FROM release)) AND c.service_dates @> @date::date";
        return
            $"""
            WITH release AS (
              SELECT id FROM release.active_releases() WHERE dataset_id = 'hcpcs' AND serves @> @date::date),
            worded AS (
              SELECT 1 AS tier, {serving} AND c.{key} = upper(@q)
              UNION ALL SELECT 2, {serving} AND c.{key} LIKE upper(@prefix) || '%'
              UNION ALL SELECT 3, {serving} AND c.search_words @@ {Asked}),
            room AS (
              SELECT count(DISTINCT code) < {Read} AND numnode({Asked}) > 0 AS roomy FROM worded),
            candidate AS (
              SELECT * FROM worded
              UNION ALL SELECT 4, {serving} AND coalesce(c.long_description, c.short_description, '') %> @opening AND (SELECT roomy FROM room)),
            found AS (SELECT DISTINCT ON (code) * FROM candidate ORDER BY code, tier),
            best AS (
              SELECT code, long_description, short_description, tier,
                {Score("search_words", "long_description", "short_description")} AS score
              FROM found ORDER BY tier, score DESC, code LIMIT {Read})
            SELECT code AS Code, long_description AS Long, short_description AS Short,
              (ARRAY['exact', 'prefix', 'words', 'similar'])[tier] AS Matched, score::float8 AS Score,
              to_tsvector('english', coalesce(long_description, '')) @@ {Asked}
                OR coalesce(long_description, '') %> @opening AS LongMatched
            FROM best ORDER BY tier, score DESC, code
            """;
    }

    /// <summary>
    /// The search of Level I descriptions, uploaded (CPT-03) and CMS's (CPT-02, CODE-05), with the parameters of
    /// <see cref="Sql"/>: each kind of match through its own index (SearchPlanTests), then the best codes' descriptions,
    /// from the uploaded edition and the releases for the date (<see cref="EditionSql"/>). Both are searched; a match on an uploaded description is preferred as the one that matched. A kind of
    /// match is looked for only while the kinds ranked before it left room, as a common word is like thousands of descriptions.
    /// </summary>
    internal static readonly string LevelOneSql =
        $"""
        WITH {LevelOneOnDate},
        started AS (
          SELECT CASE WHEN code = upper(@q) THEN 1 ELSE 2 END AS tier, {UploadedColumns} AND code LIKE upper(@prefix) || '%'
          UNION ALL SELECT CASE WHEN c.code = upper(@q) THEN 1 ELSE 2 END, {CmsColumns} AND c.code LIKE upper(@prefix) || '%'),
        worded AS (
          SELECT * FROM started
          UNION ALL SELECT 3, {UploadedColumns} AND search_words @@ {Asked} AND (SELECT count(DISTINCT code) FROM started) < {Read}
          UNION ALL SELECT 3, {CmsColumns} AND c.search_words @@ {Asked} AND (SELECT count(DISTINCT code) FROM started) < {Read}),
        -- Words such as "with" alone are in too many descriptions to be like one of them.
        room AS (
          SELECT count(DISTINCT code) < {Read} AND numnode({Asked}) > 0 AS roomy FROM worded),
        candidate AS (
          SELECT * FROM worded
          UNION ALL SELECT 4, {UploadedColumns} AND body %> @opening AND (SELECT roomy FROM room)
          UNION ALL SELECT 4, {CmsColumns} AND {CmsText} %> @opening AND (SELECT roomy FROM room)),
        best AS (
          SELECT code, min(tier) AS tier, max({Score("search_words", "body")}) AS score,
            bool_or(ama) FILTER (WHERE tier > 2) AS ama
          FROM candidate GROUP BY code ORDER BY 2, 3 DESC, 1 LIMIT {Read})
        SELECT b.code AS Code, a.long AS AmaLong, a.medium AS AmaMedium, a.short AS AmaShort, c.long AS CmsLong, c.short AS CmsShort,
          (ARRAY['exact', 'prefix', 'words', 'similar'])[b.tier] AS Matched, b.score::float8 AS Score, m.body AS Best, {Files}
        FROM best b {LevelOneDescriptions}
          -- The description that matched best, an uploaded one where any did.
          CROSS JOIN LATERAL (
            SELECT d.body FROM (VALUES (a.long, true), (a.medium, true), (a.short, true), (c.long, false), (c.short, false)) d(body, ama)
            WHERE d.body IS NOT NULL AND (b.ama IS NULL OR d.ama = b.ama)
            ORDER BY ts_rank(to_tsvector('english', d.body), {Asked}) + word_similarity(@opening, d.body) DESC, length(d.body) DESC LIMIT 1) m
        ORDER BY b.tier, b.score DESC, b.code
        """;

    // The codes CMS's service groups give the search, the groups of an everyday name in its order. The groups are those of the
    // release serving the date, else of the earliest one after it: a group only finds a code, and whether the code is in
    // effect on the date is asked of the code itself.
    private const string Grouped =
        $"""
        named AS (
          SELECT g.code, coalesce(g.family, g.subcategory) AS name,
            coalesce((SELECT min(m.place) FROM unnest(@groups) WITH ORDINALITY m(part, place) WHERE strpos(lower(coalesce(g.family, g.subcategory)), lower(m.part)) > 0), 1000) AS place
          FROM ref.service_group g
          WHERE g.release_id = (
              SELECT id FROM release.active_releases() WHERE dataset_id = '{ServiceGroups.Dataset}' ORDER BY serves @> @date::date DESC, lower(serves) LIMIT 1)
            AND g.search_words @@ websearch_to_tsquery('english', @words))
        """;

    // Whether a description has the words beside the everyday name; always, when there are none or only words such as "with".
    // The text search keeps the stem of a word, "elast" for "elastic", which "elasti" does not begin: the word being typed is
    // therefore also looked for as it is, at the start of a word that is not one of those either.
    private static string Narrowed(string words, string text) =>
        $"""
        (@besides::text IS NULL OR numnode(to_tsquery('english', @besides)) = 0 OR {words} @@ to_tsquery('english', @besides)
          OR (@typing::text IS NOT NULL AND numnode(to_tsquery('english', @typing)) > 0
            AND (@settled::text IS NULL OR numnode(to_tsquery('english', @settled)) = 0 OR {words} @@ to_tsquery('english', @settled))
            AND {text} ~* ('\m(?!(and|any|are|at|both|by|each|for|from|in|into|is|more|not|of|on|only|or|other|over|same|some|than|that|the|this|to|under|up|with)\M)' || @typing)))
        """;

    /// <summary>The Level II codes of the service groups a search names (SRCH-01, ADR 0073).</summary>
    internal static readonly string GroupSql =
        $"""
        WITH release AS (
          SELECT id FROM release.active_releases() WHERE dataset_id = 'hcpcs' AND serves @> @date::date),
        {Grouped}
        SELECT c.code AS Code, c.long_description AS Long, c.short_description AS Short, 'group' AS Matched, 0::float8 AS Score, true AS LongMatched,
          n.name AS MedicareGroup, {Narrowed("c.search_words", "concat_ws(' ', c.long_description, c.short_description)")} AS Narrowed
        FROM named n JOIN ref.hcpcs_code c ON c.code = n.code AND c.release_id = ANY (ARRAY(SELECT id FROM release)) AND c.service_dates @> @date::date
        WHERE @about::text IS NULL OR concat_ws(' ', c.long_description, c.short_description) ~* @about
        ORDER BY Narrowed DESC, n.place, coalesce(concat_ws(' ', c.long_description, c.short_description) ~* @usual::text, false) DESC, n.name, c.code LIMIT {Read}
        """;

    /// <summary>The Level I ones, for a caller served them, with the descriptions of <see cref="LevelOneSql"/>; a code without one is not in effect.</summary>
    internal static readonly string LevelOneGroupSql =
        $"""
        WITH {LevelOneOnDate},
        {Grouped}
        SELECT b.code AS Code, a.long AS AmaLong, a.medium AS AmaMedium, a.short AS AmaShort, c.long AS CmsLong, c.short AS CmsShort,
          'group' AS Matched, 0::float8 AS Score, NULL::text AS Best, {Files}, b.name AS MedicareGroup,
          {Narrowed("to_tsvector('english', concat_ws(' ', a.long, a.medium, a.short, c.long, c.short))", "concat_ws(' ', a.long, a.medium, a.short, c.long, c.short)")} AS Narrowed
        FROM (SELECT * FROM named WHERE code < 'A') b {LevelOneDescriptions}
        WHERE coalesce(a.long, a.medium, a.short, c.long, c.short) IS NOT NULL
          AND (@about::text IS NULL OR concat_ws(' ', a.long, a.medium, a.short, c.long, c.short) ~* @about)
        ORDER BY Narrowed DESC, b.place, coalesce(concat_ws(' ', a.long, a.medium, a.short, c.long, c.short) ~* @usual::text, false) DESC, b.name, b.code LIMIT {Read}
        """;

    /// <summary>The parameters of <see cref="GroupSql"/>.</summary>
    internal static object GroupParameters(string q, DateOnly date) =>
        new { words = ServiceGroups.Asked(string.Join(" or ", Joined(q).Select(j => j.Said).Prepend(q))), groups = ServiceGroups.Of(q).ToArray(), about = ServiceGroups.About(q), usual = ServiceGroups.UsualOf(q), besides = ServiceGroups.Besides(q), settled = ServiceGroups.Settled(q), typing = ServiceGroups.Typing(q), date, levelOne = LevelOneDatasets };

    /// <summary>The datasets whose files describe Level I codes (CPT-02).</summary>
    public static readonly string[] LevelOneDatasets = ["clinical-lab", "physician-fee-schedule"];

    /// <summary>
    /// The uploaded files that describe codes on <c>@date</c>: those of its year's edition, else of the newest edition before
    /// it, else of the oldest. A code of another year's edition takes no place, so none shows a wording it did not have (CPT-03).
    /// </summary>
    public static string EditionSql => EditionOn("@date::date");

    private static string EditionOn(string date) =>
        "SELECT id FROM ops.cpt_upload WHERE edition_year = (SELECT coalesce("
        + $"max(edition_year) FILTER (WHERE edition_year <= extract(year FROM {date})), min(edition_year)) FROM ops.cpt_upload)";

    private static string LevelOneOnDate =>
        "release AS (SELECT id, dataset_id FROM release.active_releases() WHERE dataset_id = ANY (@levelOne) AND serves @> @date::date), "
        + "edition AS (" + EditionSql + ")";

    private const string UploadedColumns =
        "code, body, search_words, true AS ama FROM search.cpt_description WHERE upload_id = ANY (ARRAY(SELECT id FROM edition))";

    private const string Files = "a.long_file AS LongFile, a.medium_file AS MediumFile, a.short_file AS ShortFile, a.edition AS Edition";

    // Every description of code b: the edition's newest upload with each type (upload IDs are UUIDv7, so they sort by time),
    // and CMS's. The same code's rows for its modifiers read the same; the physician file's come first where both have it.
    private static string LevelOneDescriptions => DescriptionsOf("ARRAY(SELECT id FROM edition)", "release", "@date::date");

    private static string DescriptionsOf(string edition, string release, string date) =>
        $"""
        CROSS JOIN LATERAL (
            SELECT max(body) FILTER (WHERE type = 'long') AS long, max(body) FILTER (WHERE type = 'medium') AS medium, max(body) FILTER (WHERE type = 'short') AS short,
              max(file_name) FILTER (WHERE type = 'long') AS long_file, max(file_name) FILTER (WHERE type = 'medium') AS medium_file,
              max(file_name) FILTER (WHERE type = 'short') AS short_file, max(edition_year)::int AS edition
            FROM (
              SELECT DISTINCT ON (d.type) d.type, d.body, u.file_name, u.edition_year
              FROM search.cpt_description d JOIN ops.cpt_upload u ON u.id = d.upload_id
              WHERE d.code = b.code AND d.upload_id = ANY ({edition}) ORDER BY d.type, d.upload_id DESC) newest) a
          CROSS JOIN LATERAL (
            SELECT (array_agg(c.long_description ORDER BY r.dataset_id DESC, c.modifier) FILTER (WHERE c.long_description IS NOT NULL))[1] AS long,
              (array_agg(c.short_description ORDER BY r.dataset_id DESC, c.modifier) FILTER (WHERE c.short_description IS NOT NULL))[1] AS short
            FROM ref.level_one_description c JOIN {release} r ON r.id = c.release_id WHERE c.code = b.code AND c.service_dates @> {date}) c
        """;

    // Texts found by meaning, as codes and text hashes: only those that describe the code on the date count, so a vector of
    // another year's text, or of a deleted file's, finds nothing.
    private static readonly string LevelOneNearSql =
        $"""
        WITH {LevelOneOnDate},
        near AS (SELECT * FROM unnest(@codes, @hashes, @distances) n(code, hash, distance)),
        held AS (
          SELECT n.code, n.distance, d.body FROM near n CROSS JOIN LATERAL (
            SELECT body FROM search.cpt_description WHERE code = n.code AND upload_id = ANY (ARRAY(SELECT id FROM edition))
            UNION ALL
            SELECT t.body FROM ref.level_one_description c, LATERAL (VALUES (c.long_description), (c.short_description)) t(body)
            WHERE c.code = n.code AND c.release_id = ANY (ARRAY(SELECT id FROM release)) AND c.service_dates @> @date::date) d
          WHERE encode(sha256(convert_to(d.body, 'UTF8')), 'hex') = n.hash),
        nearest AS (SELECT DISTINCT ON (code) code, distance, body FROM held ORDER BY code, distance)
        SELECT b.code AS Code, a.long AS AmaLong, a.medium AS AmaMedium, a.short AS AmaShort, c.long AS CmsLong, c.short AS CmsShort,
          'meaning' AS Matched, b.distance AS Score, b.body AS Best, {Files}
        FROM nearest b {LevelOneDescriptions}
        ORDER BY b.distance, b.code LIMIT @most
        """;

    /// <summary>
    /// The Level I codes whose descriptions on the date are among texts found by meaning (CODE-05), each a code, the text's
    /// hash and its distance; the closest first.
    /// </summary>
    public static async Task<IReadOnlyList<(SearchItem Item, double Distance)>> LevelOneNearAsync(
        NpgsqlConnection connection, DateOnly date, IReadOnlyList<(string Code, string Hash, double Distance)> near, int most)
    {
        var rows = await connection.QueryAsync<LevelOne>(
            LevelOneNearSql,
            new
            {
                date,
                levelOne = LevelOneDatasets,
                codes = near.Select(n => n.Code).ToArray(),
                hashes = near.Select(n => n.Hash).ToArray(),
                distances = near.Select(n => n.Distance).ToArray(),
                most,
            });
        return [.. rows.Select(r => (Item(r), r.Score))];
    }

    private const string CmsText = "(coalesce(c.long_description, '') || ' ' || coalesce(c.short_description, ''))";

    private const string CmsColumns =
        "c.code, " + CmsText + " AS body, c.search_words, false AS ama FROM ref.level_one_description c "
        + "WHERE c.release_id = ANY (ARRAY(SELECT id FROM release)) AND c.service_dates @> @date::date";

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
              WHEN to_tsvector('english', description) @@ {Asked} THEN 3
              WHEN description %> @opening THEN 4 END AS tier,
            {Score("to_tsvector('english', description)", "description")} AS score
          FROM dental)
        SELECT code AS Code, NULL AS Long, description AS Short, (ARRAY['exact', 'prefix', 'words', 'similar'])[tier] AS Matched,
          score::float8 AS Score, false AS LongMatched
        FROM candidate WHERE tier IS NOT NULL ORDER BY tier, score DESC, code LIMIT {Read}
        """;

    /// <summary>The dataset whose relative value file gives the dental descriptions (CPT-11).</summary>
    public const string DentalDataset = "physician-fee-schedule";

    /// <summary>Who holds the copyright of a dental code's description (CPT-11).</summary>
    public const string Ada = "ADA";

    /// <summary>The parameters of <see cref="Sql"/>; a prefix search treats LIKE's wildcards as absent.</summary>
    internal static object Parameters(string q, DateOnly date)
    {
        var joined = Joined(q);
        return new
        {
            q,
            opening = Pasted(q) ? q[..LongestOpening] : q,
            joined = joined.Count > 0 ? string.Join(" | ", joined.Select(j => $"({j.Query})")) : null,
            said = joined.Select(j => j.Said).ToArray(),
            queries = joined.Select(j => j.Query).ToArray(),
            prefix = q.Replace("%", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal),
            date,
            levelOne = LevelOneDatasets,
        };
    }

    // The search with two of its words written as one, each way: CMS writes "wheelchair", people "wheel chair" too. The query
    // takes the last word, from its third letter, as still being typed. Only for a few plain words, so nothing with an
    // operator of the text search is changed; a word that stands alone is joined to none: "flu sh" is no "flush", "for ear"
    // no "forearm".
    internal static IReadOnlyList<(string Said, string Query)> Joined(string q)
    {
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var named = ServiceGroups.NameWords(q);
        return words.Length is < 2 or > 6 || words.Any(w => !w.All(char.IsLetter) || w.Equals("or", StringComparison.OrdinalIgnoreCase))
            ? []
            : [.. Enumerable.Range(1, words.Length - 1).Where(i => !Alone(words[i - 1]) && !Alone(words[i])).Select(i => string.Join(' ', words[..i]) + string.Join(' ', words[i..]))
                .Select(said => (said, said.Replace(" ", " & ", StringComparison.Ordinal) + (words[^1].Length > 2 ? ":*" : string.Empty)))];

        bool Alone(string word) => Small.Contains(word) || named.Contains(word, StringComparer.OrdinalIgnoreCase);
    }

    // Every description writes "X-ray", so a search that writes it as one word, or as two, says that.
    [GeneratedRegex(@"\bx ?rays?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XRay();

    private static readonly HashSet<string> Small = new(["a", "and", "for", "of", "the", "with"], StringComparer.OrdinalIgnoreCase);

    // CMS publishes a long and a short description; the long one leads (DESC-01).
    private static SearchItem Item(Found row) => Item(row.Code, row.Long, row.Short, row.Matched, row.LongMatched);

    // An uploaded file's descriptions, labeled AMA, the most complete first (DESC-01); CMS's, which abbreviate the same
    // descriptions, only for a code no upload has (ADR 0068).
    private static SearchItem Item(LevelOne row)
    {
        var uploaded = row.AmaLong is not null || row.AmaMedium is not null || row.AmaShort is not null;
        var descriptions = Descriptions.Distinct(uploaded
            ? [Uploaded(row.AmaLong, "long", row.LongFile), Uploaded(row.AmaMedium, "medium", row.MediumFile), Uploaded(row.AmaShort, "short", row.ShortFile)]
            : [new(row.CmsLong ?? string.Empty, "long", Cms), new(row.CmsShort ?? string.Empty, "short", Cms)]);
        var primary = descriptions.Count > 0 ? descriptions[0].Text : null;

        // The text that matched is named unless the primary says it, even one not listed, so the person sees why (DESC-03).
        var says = primary is null || row.Best is null || Descriptions.Distinct([new(primary, "long", Ama), new(row.Best, "short", Ama)]).Count == 1;
        return new SearchItem(row.Code, primary, uploaded ? row.AmaShort : row.CmsShort, row.Matched)
        {
            Descriptions = descriptions,
            MatchedDescription = row.Matched is "words" or "similar" or "meaning" && !says ? row.Best : null,
        };

        DescriptionItem Uploaded(string? text, string type, string? file) => new(text ?? string.Empty, type, Ama) { File = file, Edition = row.Edition };
    }

    /// <summary>Who published a description from CMS's files. A Level I one is the AMA's content, used under its license.</summary>
    public const string Cms = "CMS";

    /// <summary>Who published an uploaded description.</summary>
    public const string Ama = "AMA";

    /// <summary>A result from a code's descriptions; <paramref name="longMatched"/> says whether the long one matched.</summary>
    public static SearchItem Item(string code, string? longDescription, string? shortDescription, string matched, bool longMatched)
    {
        var row = new Found(code, longDescription, shortDescription, matched, 0, longMatched);
        var descriptions = Descriptions.Distinct([new(row.Long ?? string.Empty, "long", Cms), new(row.Short ?? string.Empty, "short", Cms)]);
        var matchedOther = row.Matched is "words" or "similar" or "meaning" && row.Long is not null && !row.LongMatched && descriptions.Count > 1;
        return new SearchItem(row.Code, row.Long ?? row.Short, row.Short, row.Matched)
        {
            Descriptions = descriptions,
            MatchedDescription = matchedOther ? row.Short : null,
        };
    }

    // A dental code's description from CMS's relative value file: an abbreviation, labeled with the ADA as its holder.
    private static SearchItem DentalItem(Found row) => DentalItem(row.Code, row.Short, row.Matched);

    /// <summary>A result from a dental code's description (CPT-11).</summary>
    public static SearchItem DentalItem(string code, string? description, string matched) =>
        new(code, description, description, matched) { Descriptions = description is { } text ? [new(text, "short", Ada)] : [] };

    private sealed record Found(string Code, string? Long, string? Short, string Matched, double Score, bool LongMatched);

    private sealed record LevelOne(
        string Code, string? AmaLong, string? AmaMedium, string? AmaShort, string? CmsLong, string? CmsShort, string Matched, double Score, string? Best,
        string? LongFile, string? MediumFile, string? ShortFile, int? Edition);
}
