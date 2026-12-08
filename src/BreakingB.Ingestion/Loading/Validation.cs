using System.Globalization;
using BreakingB.Admin;
using BreakingB.Ingestion.Reading;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Loading;

public sealed record CheckResult(string Name, bool Passed, string Detail);

/// <summary>
/// Compares a staged release with its neighbors (ING-05, ING-13). These checks detect anomalies;
/// they do not prove that a column still means the same thing.
/// </summary>
internal static class Validation
{
    public static async Task<IReadOnlyList<CheckResult>> RunAsync(
        NpgsqlConnection connection, string dataset, Guid release, IReadOnlyList<StagingTable> tables, DateSpan dates, PublicationBounds bounds)
    {
        var results = new List<CheckResult> { await DatesAsync(connection, dataset, release, dates) };

        // The release before it by service date, or the one after when it is the oldest.
        var baseline = await connection.QueryFirstOrDefaultAsync<Guid?>(
            """
            SELECT id FROM release.active_releases() WHERE dataset_id = @dataset
            ORDER BY (lower(service_dates) <= @From) DESC, abs(lower(service_dates) - @From), id DESC LIMIT 1
            """,
            new { dataset, dates.From });
        foreach (var table in tables)
        {
            results.AddRange(baseline is { } id
                ? await ChangesAsync(connection, table, id, bounds)
                : [new CheckResult($"{table.Target.Table}: change", true, "The first release; nothing to compare with.")]);
        }

        return results;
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

    private static async Task<IEnumerable<CheckResult>> ChangesAsync(
        NpgsqlConnection connection, StagingTable table, Guid baseline, PublicationBounds bounds)
    {
        var target = table.Target;
        var (now, before) = await connection.QuerySingleAsync<(long, long)>(
            $"SELECT (SELECT count(*) FROM {table.Name}), (SELECT count(*) FROM ref.{target.Table} WHERE release_id = @baseline)", new { baseline });
        var rows = new CheckResult(
            $"{target.Table}: rows",
            before > 0 && Math.Abs(now - before) * 100 <= before * bounds.RowChangePercent,
            $"{now} rows, {before} before.");
        if (!target.Amounts.Any())
        {
            return [rows];
        }

        // An amount that appears or disappears counts as a large change.
        var pairs = string.Join(" UNION ALL ", target.Amounts.Select(a =>
            $"SELECT n.{a} AS new, o.{a} AS old FROM {table.Name} n JOIN ref.{target.Table} o USING ({string.Join(", ", target.Keys)}) WHERE o.release_id = @baseline"));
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
                $"{target.Table}: extreme amounts", extreme * 100 <= total * bounds.ExtremeShare, $"{extreme} of {total} amounts moved by more than a factor of {bounds.ExtremeRatio:0.##}."),
            new CheckResult(
                $"{target.Table}: amounts", large * 100 <= total * bounds.LargeChangeShare, $"{large} of {total} amounts moved more than {bounds.LargeChangePercent:0.##} percent."),
        ];
    }
}
