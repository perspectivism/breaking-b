using System.Globalization;
using BreakingB.Admin;
using BreakingB.Ingestion.Reading;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>One amount that moved a lot between two releases.</summary>
/// <param name="Code">The code, where the table is by code.</param>
/// <param name="Item">What the amount is for: the code with its modifiers and place, or a payment group.</param>
/// <param name="Title">The publisher's own name for it, where its table has one.</param>
public sealed record AmountChange(string? Code, string Item, string? Title, string Amount, decimal Before, decimal Now);

/// <summary>The rows of the release before that a release no longer has, and the first of them.</summary>
public sealed record RemovedRows(long Count, long Of, IReadOnlyList<string> Items);

/// <summary>What a release in use changed, for the person deciding whether it looks right (ADM-04, ADR 0072).</summary>
/// <param name="ComparedWith">The release it is compared with; null when there is none.</param>
/// <param name="ComparedWithLater">Whether that release starts later, as when there is none before it.</param>
/// <param name="WithOwnEarlierCopy">Whether that release is this one's own file as it was before the publisher replaced it.</param>
/// <param name="AsPart">Whether the release is one part of several, compared with the same part only.</param>
/// <param name="WithoutLevelOne">Whether CPT codes changed as much and are left out, since they are not shown to the caller.</param>
/// <param name="Removed">What the release no longer has, where its checks warn that much is gone; null when they do not.</param>
public sealed record ReleaseChanges(
    string? ComparedWith, bool ComparedWithLater, bool WithOwnEarlierCopy, bool AsPart, IReadOnlyList<AmountChange> Largest, RemovedRows? Removed, bool WithoutLevelOne, DateOnly? From, string Page)
{
    /// <summary>The most amounts listed: enough to check against the publisher's file.</summary>
    public const int Most = 10;

    /// <summary>
    /// The amounts that moved by more than the extreme ratio since the release before, those that moved the most dollars
    /// first and one for each row, as the change checks compare them (ING-13). Null when the release is not published.
    /// </summary>
    /// <param name="levelOne">Whether the caller is shown Level I codes (CPT-10). Dental codes are never listed (CPT-11).</param>
    public static async Task<ReleaseChanges?> ReadAsync(NpgsqlConnection connection, Guid release, bool levelOne)
    {
        var known = await connection.QuerySingleOrDefaultAsync<(string Dataset, DateOnly? From, string Page, bool Part)?>(
            "SELECT dataset_id, lower(service_dates), landing_url, part_of IS NOT NULL FROM release.release WHERE id = @release AND status = 'published'", new { release });
        if (known is not { } r)
        {
            return null;
        }

        var before = (await connection.QueryAsync<(Guid Id, string Name, bool Later, bool Own)>(BeforeSql, new { release })).ToList();
        if (before.Count == 0)
        {
            return new ReleaseChanges(null, false, false, false, [], null, false, r.From, r.Page);
        }

        var ratio = (await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key)).For(r.Dataset).Bounds!.ExtremeRatio;
        // Its checks name the tables it filled.
        var tables = await connection.QueryAsync<string>(
            "SELECT DISTINCT split_part(check_name, ':', 1) FROM release.validation_result WHERE release_id = @release AND check_name LIKE '%: extreme amounts' ORDER BY 1",
            new { release });
        var moved = new List<(AmountChange Change, bool LevelOne)>();
        foreach (var target in tables.Select(LoadTarget.Find))
        {
            moved.AddRange((await connection.QueryAsync<Row>(Sql(target), new { release, before = before.Select(b => b.Id).ToArray(), ratio, most = Most }, commandTimeout: 0))
                .Select(row => (Change(target, row), row.LevelOne)));
        }

        var fewer = await connection.QueryAsync<string>(
            "SELECT DISTINCT split_part(check_name, ':', 1) FROM release.validation_result WHERE release_id = @release AND check_name LIKE '%: rows' AND severity IN ('critical', 'warning') ORDER BY 1",
            new { release });
        // Compared with a whole, a part misses only its own rows; an earlier revision of it is that part alone.
        var part = r.Part && !before[0].Own;
        RemovedRows? removed = null;
        foreach (var target in fewer.Select(LoadTarget.Find))
        {
            var rows = part ? await PartRows.ReadAsync(connection, release, target, $"ref.{target.Table} WHERE release_id = @release") : null;
            var asked = new { release, before = before.Select(b => b.Id).ToArray(), levelOne, most = Most, rows?.Sisters, rows?.Firsts, rows?.Lasts, rows?.First, rows?.Last };
            var gone = (await connection.QueryAsync<Gone>(GoneSql(target, rows), asked, commandTimeout: 0)).ToList();
            var (count, of) = await connection.QuerySingleAsync<(long, long)>(GoneCountSql(target, rows), asked, commandTimeout: 0);
            removed = new RemovedRows((removed?.Count ?? 0) + count, (removed?.Of ?? 0) + of, [.. (removed?.Items ?? []).Concat(gone.Select(g => Item(target, g.Keys))).Take(Most)]);
        }

        return new ReleaseChanges(
            before[0].Name,
            before[0].Later,
            before[0].Own,
            part,
            [.. moved.Where(m => levelOne || !m.LevelOne).Select(m => m.Change).OrderByDescending(c => Math.Abs(c.Now - c.Before)).ThenBy(c => c.Item, StringComparer.Ordinal).Take(Most)],
            removed,
            !levelOne && moved.Any(m => m.LevelOne),
            r.From,
            r.Page);
    }

    // The revision of the same release before it; else the other release in use that starts last by then, or else first
    // after, with the other parts of its whole.
    private const string BeforeSql =
        """
        WITH this AS (SELECT * FROM release.release WHERE id = @release),
        revision AS (
          SELECT e.id FROM release.release e JOIN this t ON (e.dataset_id, e.name) = (t.dataset_id, t.name) AND e.revision < t.revision
          WHERE e.published_at IS NOT NULL ORDER BY e.revision DESC LIMIT 1),
        nearest AS (
          SELECT a.id FROM release.active_releases() a JOIN release.release o USING (id) JOIN this t ON o.dataset_id = t.dataset_id
          WHERE o.name <> t.name AND (t.part_of IS NULL OR o.part_of IS DISTINCT FROM t.part_of)
          ORDER BY (lower(a.service_dates) <= lower(t.service_dates)) DESC, abs(lower(a.service_dates) - lower(t.service_dates)), a.id DESC LIMIT 1),
        chosen AS (SELECT id FROM revision UNION ALL SELECT id FROM nearest WHERE NOT EXISTS (SELECT FROM revision))
        SELECT o.id, coalesce(o.part_of, o.name), coalesce(lower(o.service_dates) > (SELECT lower(service_dates) FROM this), false), EXISTS (SELECT FROM revision) FROM release.release o JOIN chosen ON o.id = chosen.id
        UNION SELECT a.id, o.part_of, coalesce(lower(o.service_dates) > (SELECT lower(service_dates) FROM this), false), false FROM release.active_releases() a JOIN release.release o USING (id)
          JOIN release.release c ON (c.dataset_id, c.part_of) = (o.dataset_id, o.part_of) JOIN chosen ON chosen.id = c.id
          WHERE NOT EXISTS (SELECT FROM revision)
        """;

    /// <summary>Its tables and columns come from <see cref="LoadTarget"/>, never from a file or a request (SEC-03).</summary>
    private static string Sql(LoadTarget target)
    {
        var keys = Keys(target);
        var levelOne = target.Columns.Where(c => c.Key && c.Kind is ColumnKind.Code or ColumnKind.Modifier).Select(c => $"coalesce(n.{c.Name}, '') ~ '^[0-9]'").DefaultIfEmpty("false");
        var dental = target.Keys.Contains("code") ? "AND n.code !~ '^D[0-9]{4}$'" : "";
        return
            $"""
            WITH moved AS (
              SELECT DISTINCT ON (keys) ARRAY[{string.Join(", ", keys.Select(k => $"coalesce(n.{k.Name}::text, '')"))}] AS keys,
                {(target.Columns.Any(c => c.Name == "title") ? "n.title" : "NULL::text")} AS title, a.amount, a.old, a.new, {string.Join(" OR ", levelOne)} AS level_one
              FROM ref.{target.Table} n JOIN ref.{target.Table} o ON o.release_id = ANY (@before) AND {Validation.Same(target)}
                CROSS JOIN LATERAL (VALUES {string.Join(", ", target.Amounts.Select(a => $"('{a}', o.{a}, n.{a})"))}) a(amount, old, new)
              WHERE n.release_id = @release AND a.old > 0 AND a.new > 0 AND (a.new > a.old * @ratio OR a.new * @ratio < a.old) {dental}
              ORDER BY keys, abs(a.new - a.old) DESC),
            ranked AS (SELECT *, row_number() OVER (PARTITION BY level_one ORDER BY abs(new - old) DESC, keys) AS place FROM moved)
            SELECT keys AS Keys, title AS Title, amount AS Amount, old AS Before, new AS Now, level_one AS LevelOne FROM ranked WHERE place <= @most
            """;
    }

    // The rows of the release before that this one has no more, as the row check counts them. Where the release before was loaded
    // without CPT codes there are none of them to miss; dental codes are left out (CPT-11).
    private static string GoneFrom(LoadTarget target, PartRows? part) =>
        $"""
        FROM ref.{target.Table} o
        WHERE o.release_id = ANY (@before) {(target.Keys.Contains("code") ? "AND o.code !~ '^D[0-9]{4}$'" : "")}
          {(part is null ? "" : $"AND {part.Compared()}")}
        """;

    private static string Missing(LoadTarget target, PartRows? part) =>
        $"NOT EXISTS (SELECT FROM ref.{target.Table} n WHERE n.release_id = @release AND {Validation.Same(target)}){(part is null ? "" : $" AND NOT ({part.Elsewhere()})")}";

    private static string KeysOf(LoadTarget target) => string.Join(", ", Keys(target).Select(k => $"coalesce(o.{k.Name}::text, '')"));

    private static string GoneCountSql(LoadTarget target, PartRows? part) =>
        $"SELECT count(*) FILTER (WHERE gone), count(*) FROM (SELECT DISTINCT ON ({KeysOf(target)}) ({Missing(target, part)}) AS gone {GoneFrom(target, part)}) r";

    private static string GoneSql(LoadTarget target, PartRows? part)
    {
        var levelOne = target.Columns.Where(c => c.Key && c.Kind is ColumnKind.Code or ColumnKind.Modifier).Select(c => $"coalesce(o.{c.Name}, '') ~ '^[0-9]'").DefaultIfEmpty("false");
        return $"SELECT DISTINCT ARRAY[{KeysOf(target)}] AS Keys {GoneFrom(target, part)} AND {Missing(target, part)} AND (@levelOne OR NOT ({string.Join(" OR ", levelOne)})) ORDER BY 1 LIMIT @most";
    }

    private static List<TargetColumn> Keys(LoadTarget target) => [.. target.Columns.Where(c => c is { Key: true, Window: false })];

    private static AmountChange Change(LoadTarget target, Row row) =>
        new(
            Keys(target).Zip(row.Keys).FirstOrDefault(k => k.First.Name == "code" && k.Second.Length > 0).Second,
            Item(target, row.Keys),
            row.Title,
            row.Amount switch { "par" => "Participating rate", "nonpar" => "Nonparticipating rate", var name => string.Create(CultureInfo.InvariantCulture, $"{char.ToUpperInvariant(name[0])}{Words(name[1..])}") },
            row.Before,
            row.Now);

    // The code first, as a biller reads it, then its modifiers and where it applies.
    private static string Item(LoadTarget target, string[] keys) =>
        string.Join(", ", Keys(target).Zip(keys).Where(k => k.Second.Length > 0 && !(k.First.Name == "note" && k.Second == "none"))
            .OrderBy(k => k.First.Kind switch { ColumnKind.Code => 0, ColumnKind.Modifier => 1, _ => 2 })
            .Select(k => k.First.Kind switch
            {
                ColumnKind.Code => k.Second,
                ColumnKind.Modifier => $"modifier {k.Second}",
                _ when k.First.Name == "apc" => $"APC {k.Second}",
                _ when k.First.Name == "note" => k.Second switch { "facility" => "facility rate", "opps_cap" => "capped at the outpatient amount", var note => Words(note) },
                _ when k.First.Name == "state" => k.Second,
                _ => $"{Words(k.First.Name)} {k.Second}",
            }));

    private static string Words(string column) => column.Replace('_', ' ');

    // Set by property: Dapper cannot match an array to a constructor's parameter.
    private sealed record Gone
    {
        public string[] Keys { get; init; } = [];
    }

    private sealed record Row
    {
        public string[] Keys { get; init; } = [];

        public string? Title { get; init; }

        public string Amount { get; init; } = "";

        public decimal Before { get; init; }

        public decimal Now { get; init; }

        public bool LevelOne { get; init; }
    }
}
