using System.Globalization;
using BreakingB.Admin;
using BreakingB.Ingestion.Reading;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>A check's outcome. A measurement of change always passes and carries a <see cref="Findings"/> severity instead.</summary>
public sealed record CheckResult(string Name, bool Passed, string Detail, string? Severity = null);

/// <summary>
/// Compares a staged release with its neighbors (ING-05, ING-13). Dates, references and formulas that do not fit hold the
/// release; how much it changes is reported with a severity and never holds it (ADR 0060). These checks detect anomalies;
/// they do not prove that a column still means the same thing.
/// </summary>
internal static class Validation
{
    public static async Task<IReadOnlyList<CheckResult>> RunAsync(
        NpgsqlConnection connection, string dataset, Guid release, IReadOnlyList<StagingTable> tables, DateSpan dates, PublicationBounds bounds)
    {
        var results = new List<CheckResult> { await DatesAsync(connection, dataset, release, dates) };

        // A revision is compared with the revision of the same release in use, whole or part; any other release with the
        // whole it belongs to, if any.
        var earlier = await EarlierRevisionAsync(connection, release);
        var baseline = earlier is { } previous ? [previous] : await BaselineAsync(connection, dataset, release, dates);
        // An earlier year loaded after a later one is compared with that later release, the other way round.
        var later = earlier is null && baseline.Length > 0 && await connection.ExecuteScalarAsync<bool>(
            "SELECT bool_or(lower(service_dates) > @From) FROM release.release WHERE id = ANY(@baseline)", new { baseline, dates.From });
        foreach (var table in tables)
        {
            results.AddRange(table.Target.IsShortList ? [] : baseline.Length > 0
                ? await ChangesAsync(connection, table, baseline, earlier is null ? await PartRows.ReadAsync(connection, release, table.Target, table.Name) : null, later, bounds)
                : [new CheckResult($"{table.Target.Table}: change", true, "The first release; nothing to compare with.")]);
            if (table.Target.Reference is { } reference)
            {
                var own = reference.Dataset == dataset ? tables.FirstOrDefault(t => t.Target.Table == reference.Table) : null;
                results.Add(await ReferencesAsync(connection, table, reference, own, dates));
            }
        }

        results.AddRange(await FormulaChecks.RunAsync(connection, dataset, tables, dates));
        return results;
    }

    /// <summary>
    /// The release to compare with: the one in use nearest the dates (<see cref="NearestAsync"/>), with the other parts of its
    /// whole, if it is one part of several. The release's own unfinished whole is not in use, so it is never the baseline.
    /// </summary>
    private static async Task<Guid[]> BaselineAsync(NpgsqlConnection connection, string dataset, Guid release, DateSpan dates)
    {
        if (await NearestAsync(connection, dataset, dates) is not { } nearest)
        {
            return [];
        }

        return [.. await connection.QueryAsync<Guid>(
            """
            SELECT a.id FROM release.active_releases() a JOIN release.release r USING (id)
            WHERE a.id = @nearest OR (r.dataset_id, r.part_of) = (SELECT dataset_id, part_of FROM release.release WHERE id = @nearest)
            """,
            new { nearest })];
    }

    /// <summary>The earlier revision of the release that is in use, if any.</summary>
    private static Task<Guid?> EarlierRevisionAsync(NpgsqlConnection connection, Guid release) =>
        connection.QueryFirstOrDefaultAsync<Guid?>(
            """
            SELECT a.id FROM release.active_releases() a JOIN release.release before USING (id)
            JOIN release.release r ON (r.dataset_id, r.name) = (before.dataset_id, before.name) AND before.revision < r.revision
            WHERE r.id = @release ORDER BY before.revision DESC LIMIT 1
            """,
            new { release });

    /// <summary>The release in use that starts last by then, or else first after.</summary>
    private static Task<Guid?> NearestAsync(NpgsqlConnection connection, string dataset, DateSpan dates) =>
        connection.QueryFirstOrDefaultAsync<Guid?>(
            """
            SELECT id FROM release.active_releases() WHERE dataset_id = @dataset
            ORDER BY (lower(service_dates) <= @From) DESC, abs(lower(service_dates) - @From), id DESC LIMIT 1
            """,
            new { dataset, dates.From });

    private static async Task<CheckResult> ReferencesAsync(NpgsqlConnection connection, StagingTable table, Reference reference, StagingTable? own, DateSpan dates)
    {
        var name = $"{table.Target.Table}: {string.Join(" and ", reference.Columns)}";
        var release = own is null ? await NearestAsync(connection, reference.Dataset, dates) : null;
        if (own is null && release is null)
        {
            return new CheckResult(name, true, $"{reference.Dataset} is not loaded; nothing to compare with.");
        }

        var unknown = await connection.ExecuteScalarAsync<long>(
            $"""
            SELECT count(*) FROM {table.Name} n WHERE NOT EXISTS (
              SELECT FROM {own?.Name ?? $"ref.{reference.Table}"} r WHERE (@release IS NULL OR r.release_id = @release) AND {string.Join(" AND ", reference.Columns.Select(c => $"r.{c} = n.{c}"))})
            """,
            new { release },
            commandTimeout: 0);
        return new CheckResult(name, unknown == 0, $"{unknown} rows not in {reference.Dataset}.");
    }

    private static async Task<CheckResult> DatesAsync(NpgsqlConnection connection, string dataset, Guid release, DateSpan dates)
    {
        // Containing or contained is a correction; crossing is neither that nor the next period.
        var (crossing, before, after) = await connection.QuerySingleAsync<(string?, DateOnly?, DateOnly?)>(
            """
            SELECT min(name) FILTER (WHERE service_dates && d AND NOT service_dates @> d AND NOT service_dates <@ d),
              max(upper(service_dates)) FILTER (WHERE lower(service_dates) < @From),
              min(lower(service_dates)) FILTER (WHERE upper(service_dates) > @Until)
            FROM release.active_releases(), daterange(@From, @Until) d WHERE dataset_id = @dataset
            """,
            new { dataset, dates.From, dates.Until });
        if (crossing is not null)
        {
            return new CheckResult("dates", false, $"The dates partly overlap those of {crossing}.");
        }

        // A revision that starts later than the revision in use leaves it the days between, since a revision takes back no
        // dates; whether that is meant is for a person to say.
        var earlierFrom = await connection.QueryFirstOrDefaultAsync<DateOnly?>(
            """
            SELECT lower(a.service_dates) FROM release.active_releases() a JOIN release.release before USING (id)
            JOIN release.release r ON (r.dataset_id, r.name) = (before.dataset_id, before.name) AND before.revision < r.revision
            WHERE r.id = @release ORDER BY before.revision DESC LIMIT 1
            """,
            new { release });
        if (earlierFrom is { } start && start < dates.From)
        {
            return new CheckResult("dates", false, string.Create(CultureInfo.InvariantCulture, $"It starts on {dates.From:yyyy-MM-dd}, but the revision it corrects serves from {start:yyyy-MM-dd} and keeps the days between."));
        }

        // Whether the correction is meant for those dates too is for a person to say. Another part of the same whole is not a
        // later release, and a revision that reads again only files an earlier revision had, such as one loaded once a license
        // is accepted (ADR 0047), corrects nothing.
        var later = await connection.ExecuteScalarAsync<string?>(
            """
            SELECT min(a.name) FROM release.release r JOIN release.release original ON (original.dataset_id, original.name, original.revision) = (r.dataset_id, r.name, 1)
            JOIN release.active_releases() a ON a.dataset_id = r.dataset_id AND a.listed > original.id AND a.service_dates && daterange(@From, @Until)
            JOIN release.release later ON later.id = a.id
            WHERE r.id = @release AND r.revision > 1 AND (original.part_of IS NULL OR later.part_of IS DISTINCT FROM original.part_of)
              AND EXISTS (SELECT FROM release.artifact f WHERE f.release_id = r.id AND NOT EXISTS (
                SELECT FROM release.artifact e JOIN release.release er ON er.id = e.release_id
                WHERE (er.dataset_id, er.name) = (r.dataset_id, r.name) AND er.revision < r.revision AND e.sha256 = f.sha256))
            """,
            new { release, dates.From, dates.Until });
        if (later is not null)
        {
            return new CheckResult("dates", false, $"It corrects a release that {later} has since replaced for some dates. {later} will keep them.");
        }

        foreach (var (from, until) in new[] { (before, (DateOnly?)dates.From), (dates.Until, after) })
        {
            // A gap that a release not loaded yet could fill is only the loading order.
            if (from < until && !await connection.ExecuteScalarAsync<bool>(
                """
                SELECT EXISTS (SELECT FROM release.release
                  WHERE dataset_id = @dataset AND id <> @release AND published_at IS NULL AND status <> 'rejected'
                    AND coalesce(stated_year, year) BETWEEN @first AND @last)
                """,
                new { dataset, release, first = from.Value.Year, last = until.Value.AddDays(-1).Year }))
            {
                return new CheckResult("dates", false, string.Create(CultureInfo.InvariantCulture, $"Nothing covers {from:yyyy-MM-dd} up to {until:yyyy-MM-dd}."));
            }
        }

        return new CheckResult("dates", true, "No gap or partial overlap.");
    }

    /// <param name="part">The baseline's rows to compare with, when the release is one part of several.</param>
    /// <param name="later">Whether the baseline starts after the release, which is then an earlier year loaded afterwards.</param>
    private static async Task<IEnumerable<CheckResult>> ChangesAsync(
        NpgsqlConnection connection, StagingTable table, Guid[] baseline, PartRows? part, bool later, PublicationBounds bounds)
    {
        var target = table.Target;
        var ofPart = part is null ? "" : $"AND {part.Compared()}";

        // A release that keeps the Level I rows its baseline was loaded without (CPT-04) is compared on its other rows.
        // Dental rows, kept only while the ADA license holds (CPT-11), are left out on both sides.
        var staged = table.Name;
        var dental = target.Keys.Contains("code") ? "AND code !~ '^D[0-9]{4}$'" : "";
        if (target.Keys.Contains("code") && !await connection.ExecuteScalarAsync<bool>(
            $"SELECT EXISTS (SELECT FROM ref.{target.Table} WHERE release_id = ANY(@baseline) AND code ~ '^[0-9]')", new { baseline }, commandTimeout: 0))
        {
            staged = $"(SELECT * FROM {table.Name} WHERE code !~ '^[0-9]' {dental})";
        }
        else if (dental.Length > 0)
        {
            staged = $"(SELECT * FROM {table.Name} WHERE true {dental})";
        }

        // Rows that differ only in where the release's own window starts are one row, neither added nor removed.
        var rowsOf = target.Columns.Any(c => c.Window)
            ? $"DISTINCT ON ({string.Join(", ", target.Columns.Where(c => c is { Key: true, Window: false }).Select(c => c.Name))}) *"
            : "*";
        // The part that comes last answers for its own range and for the rows that no part has.
        var isLast = part is { IsLast: true };
        var within = isLast ? $"{part!.Within()}" : "true";
        // By the release of the baseline that has the rows; those only in this one belong to none.
        var counts = (await connection.QueryAsync<(Guid? From, long Added, long Removed, long Before, long RemovedWithin, long BeforeWithin)>(
            $"""
            SELECT o.release_id, count(*) FILTER (WHERE o.release_id IS NULL), count(*) FILTER (WHERE n.release_id IS NULL{(part is null ? "" : $" AND NOT ({part.Elsewhere()})")}), count(o.release_id),
              count(*) FILTER (WHERE n.release_id IS NULL AND {within}), count(o.release_id) FILTER (WHERE {within})
            FROM (SELECT {rowsOf} FROM {staged} s) n
            FULL JOIN (SELECT {rowsOf} FROM ref.{target.Table} o WHERE release_id = ANY(@baseline) {ofPart} {dental}) o ON {Same(target)}
            GROUP BY o.release_id
            """,
            new { baseline, part?.Sisters, part?.Firsts, part?.Lasts, part?.First, part?.Last },
            commandTimeout: 0)).ToList();
        var (added, removed, before) = (counts.Sum(c => c.Added), counts.Sum(c => c.Removed), counts.Sum(c => c.Before));
        var (removedWithin, beforeWithin) = (counts.Sum(c => c.RemovedWithin), counts.Sum(c => c.BeforeWithin));
        var severity = Findings.ForRows(isLast ? removedWithin : removed, isLast ? beforeWithin : before, bounds.RowChangePercent, later);
        var cut = "";
        if (counts.Where(c => c.Removed > c.RemovedWithin).ToDictionary(c => c.From!.Value, c => c.Removed - c.RemovedWithin) is { Count: > 0 } missing && isLast)
        {
            // Those no part has may be any part's, cut short, so they are judged by the size of the file that had them:
            // the same whichever part comes last.
            var sizes = await connection.QueryAsync<(Guid Id, string Name, long Rows)>(
                $"SELECT r.id, r.name, (SELECT count(*) FROM ref.{target.Table} WHERE release_id = r.id {dental}) FROM release.release r WHERE r.id = ANY(@ids) ORDER BY r.name",
                new { ids = missing.Keys.ToArray() },
                commandTimeout: 0);
            foreach (var (id, name, size) in sizes)
            {
                var ofFile = Findings.ForRows(missing[id], size, bounds.RowChangePercent, later);
                severity = Findings.Worse(severity, ofFile);
                cut += ofFile == Findings.Info || (size == before && counts.Count(c => c.Before > 0) == 1) ? "" : string.Create(CultureInfo.InvariantCulture, $" No file has {missing[id]:N0} of the {size:N0} in {name}.");
            }
        }

        // A baseline with no rows here, such as one whose rows a license removal deleted (ADR 0047), has nothing to compare.
        // Added rows are new codes or a fuller file, and are reported only; removed rows may be codes CMS ended or a file
        // read wrong, so the share removed sets the severity.
        var rows = before == 0
            ? new CheckResult($"{target.Table}: rows", true, "The release it is compared with has no rows here.", Findings.Info)
            : new CheckResult(
                $"{target.Table}: rows",
                true,
                later
                    ? string.Create(CultureInfo.InvariantCulture, $"Compared with the later release in use: {removed:N0} of its {before:N0} rows are not in this one, and {added:N0} are only in this one.{cut}")
                    : string.Create(CultureInfo.InvariantCulture, $"{added:N0} rows added and {removed:N0} removed, of {before:N0}.{cut}"),
                severity);
        if (!target.Amounts.Any())
        {
            return [rows];
        }

        // An amount that appears or disappears counts as a large change.
        var pairs = string.Join(" UNION ALL ", target.Amounts.Select(a =>
            $"SELECT n.{a} AS new, o.{a} AS old FROM {table.Name} n JOIN ref.{target.Table} o ON {Same(target)} WHERE o.release_id = ANY(@baseline)"));
        var (total, extreme, large) = await connection.QuerySingleAsync<(long, long, long)>(
            $"""
            SELECT count(*), count(*) FILTER (WHERE new > old * @ExtremeRatio OR new * @ExtremeRatio < old),
              count(*) FILTER (WHERE (new IS NULL) <> (old IS NULL) OR abs(new - old) * 100 > old * @LargeChangePercent)
            FROM ({pairs}) pairs WHERE new IS NOT NULL OR old IS NOT NULL
            """,
            new { baseline, bounds.ExtremeRatio, bounds.LargeChangePercent },
            commandTimeout: 0);
        return
        [
            rows,
            new CheckResult(
                $"{target.Table}: extreme amounts",
                true,
                string.Create(CultureInfo.InvariantCulture, $"{extreme:N0} of {total:N0} amounts {(bounds.ExtremeRatio == 2 ? "more than doubled or halved" : $"became more than {bounds.ExtremeRatio:0.##} times larger or smaller")}."),
                Findings.ForShare(extreme, total, bounds.ExtremeShare, Findings.Critical)),
            new CheckResult(
                $"{target.Table}: amounts",
                true,
                string.Create(CultureInfo.InvariantCulture, $"{large:N0} of {total:N0} amounts moved more than {bounds.LargeChangePercent:0.##} percent."),
                Findings.ForShare(large, total, bounds.LargeChangeShare, Findings.Warning)),
        ];
    }

    // The same key. A key column that may be missing matches a missing value, as the staging table's unique index does;
    // as text, so the join stays one PostgreSQL can hash or merge.
    internal static string Same(LoadTarget target, string n = "n") => Same(target.Columns.Where(c => c is { Key: true, Window: false }), n);

    internal static string Same(IEnumerable<TargetColumn> columns, string n = "n") => string.Join(" AND ", columns.Select(c =>
        c.Optional ? $"coalesce({n}.{c.Name}::text, '') = coalesce(o.{c.Name}::text, '')" : $"{n}.{c.Name} = o.{c.Name}"));
}
