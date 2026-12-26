using BreakingB.Ingestion.Reading;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>
/// The rows of another whole that one part of a release is compared with (ING-13). Where a table's rows are by place and then
/// by code, as in a contractor's file for each locality, they are those of the places the part has. CMS splits its tables of
/// code pairs by their first code instead: they are those in the part's range, and once the other parts are in use, every row
/// outside those parts' ranges. So rows cut from the end of any part are missed by the part that comes last, and rows that
/// only moved to another part are missed by none.
/// </summary>
internal sealed class PartRows
{
    private readonly string _rows;
    private readonly LoadTarget _target;
    private readonly string[] _places;

    private PartRows(LoadTarget target, string rows, string[] places, bool isLast) =>
        (_target, _rows, _places, IsLast) = (target, rows, places, isLast);

    /// <summary>Whether it is split by codes and every other part is in use, so it answers for rows that no part has.</summary>
    public bool IsLast { get; }

    /// <summary>The other parts in use, by the first and the last code of each.</summary>
    public Guid[] Sisters { get; private init; } = [];

    public string[] Firsts { get; private init; } = [];

    public string[] Lasts { get; private init; } = [];

    /// <summary>This part's own first and last code.</summary>
    public string? First { get; private init; }

    public string? Last { get; private init; }

    private string Key => _target.Keys.First();

    /// <summary>What the release is compared with; null when it is no part of several.</summary>
    /// <param name="rows">Its rows, as they follow FROM.</param>
    public static async Task<PartRows?> ReadAsync(NpgsqlConnection connection, Guid release, LoadTarget target, string rows)
    {
        // The other parts as they were when this one was published, or as they are now: one listed or rolled back since
        // changes nothing about what this one was compared with.
        var parts = (await connection.QueryAsync<(string Name, Guid? Id)>(
            """
            SELECT DISTINCT ON (s.name) s.name, CASE WHEN used.in_use THEN s.id END
            FROM release.release t JOIN release.release s ON (s.dataset_id, s.part_of) = (t.dataset_id, t.part_of)
              CROSS JOIN LATERAL (SELECT coalesce(t.published_at, 'infinity') AS at) checked
              CROSS JOIN LATERAL (SELECT s.published_at <= checked.at AND NOT EXISTS (
                SELECT FROM release.release_event e WHERE e.release_id = s.id AND e.to_status = 'rolled_back' AND e.at <= checked.at) AS in_use) used
            WHERE t.id = @release AND s.created_at <= checked.at
            ORDER BY s.name, used.in_use DESC NULLS LAST, s.revision DESC
            """,
            new { release })).ToList();
        if (parts.Count == 0)
        {
            return null;
        }

        string[] places = [.. target.Columns.TakeWhile(c => c.Kind != ColumnKind.Code).Where(c => c is { Key: true, Window: false, Optional: false }).Select(c => c.Name)];
        if (places.Length > 0 && target.Keys.Contains("code"))
        {
            return new PartRows(target, rows, places, isLast: false);
        }

        var own = await connection.QuerySingleAsync<string>("SELECT name FROM release.release WHERE id = @release", new { release });
        var others = parts.Where(p => p.Name != own).ToList();
        var key = target.Keys.First();
        var ranges = (await connection.QueryAsync<(Guid Id, string First, string Last)>(
            $"SELECT release_id, min({key}), max({key}) FROM ref.{target.Table} WHERE release_id = ANY (@ids) GROUP BY release_id",
            new { ids = others.Select(o => o.Id).OfType<Guid>().ToArray() },
            commandTimeout: 0)).ToList();
        var (first, last) = await connection.QuerySingleAsync<(string?, string?)>($"SELECT min({key}), max({key}) FROM {rows}", new { release }, commandTimeout: 0);
        return new PartRows(target, rows, [], isLast: ranges.Count == others.Count)
        {
            Sisters = [.. ranges.Select(r => r.Id)],
            Firsts = [.. ranges.Select(r => r.First)],
            Lasts = [.. ranges.Select(r => r.Last)],
            First = first,
            Last = last,
        };
    }

    /// <summary>Whether a row <c>o</c> of the other whole is one to compare with. It and <see cref="Elsewhere"/> take this object's properties as parameters.</summary>
    public string Compared() =>
        _places.Length > 0 ? $"({string.Join(", ", _places.Select(p => $"o.{p}"))}) IN (SELECT {string.Join(", ", _places)} FROM {_rows})"
        // At the ends of another part's range, where a code's rows may be split between two, only the rows it has are its own.
        : IsLast ? $"{string.Concat(Enumerable.Range(1, Firsts.Length).Select(i => $"NOT (o.{Key} > (@Firsts)[{i}] AND o.{Key} < (@Lasts)[{i}]) AND "))}NOT (o.{Key} = ANY (@Firsts || @Lasts) AND {InSister()})"
        : Within();

    /// <summary>Whether a row <c>o</c> is in this part's own range.</summary>
    public string Within() => $"o.{Key} BETWEEN @First AND @Last";

    /// <summary>
    /// Whether a row <c>o</c> to compare with that this part lacks may be in another part: it is there, or it has this part's
    /// first or last code, whose rows may go on in a part not in use yet.
    /// </summary>
    public string Elsewhere() => _places.Length > 0 || IsLast ? "false" : $"o.{Key} IN (@First, @Last) OR {InSister()}";

    private string InSister() => $"EXISTS (SELECT FROM ref.{_target.Table} s WHERE s.release_id = ANY (@Sisters) AND {Validation.Same(_target, "s")})";
}
