using BreakingB.Ingestion.Reading;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>
/// The procedure-to-procedure edits, each stored once with the lists that have it (ADR 0086). A quarter's file is nearly all
/// the last one's again, so publishing it writes only the edits CMS added and marks those it no longer lists; taking a
/// release out of use writes none. <c>ref.edit_ptp</c> shows each release its own rows.
/// </summary>
internal static class PairLists
{
    /// <summary>Where the edits are.</summary>
    public const string Table = "ref.edit_ptp_pair";

    /// <summary>Whether an edit is of <c>@dataset</c>.</summary>
    public const string OfDataset = "series_id IN (SELECT id FROM ref.edit_ptp_series WHERE dataset_id = @dataset)";

    // A missing value matches a missing value. As a date, so the join stays one PostgreSQL can hash.
    private const string SameTerms =
        "(t.effective, coalesce(t.deletion, 'infinity'), t.modifier_indicator, t.rationale, t.not_applicable) = (s.effective, coalesce(s.deletion, 'infinity'), s.modifier_indicator, s.rationale, s.not_applicable)";

    /// <summary>What a view cannot pass on to a staging table made like it.</summary>
    public static string ConstraintsSql(string staging) =>
        $"""
        ALTER TABLE {staging} ALTER column_one SET NOT NULL, ALTER column_two SET NOT NULL, ALTER effective SET NOT NULL,
          ALTER modifier_indicator SET NOT NULL, ALTER rationale SET NOT NULL,
          ADD CHECK (deletion >= effective), ADD CHECK (modifier_indicator IN ('0', '1', '9'));
        """;

    /// <summary>Publishes a release's list, in the caller's transaction, which holds the lock that publishes one release at a time.</summary>
    public static async Task PublishAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string staging, Guid release, Guid artifact, string member, DateSpan dates)
    {
        // A file is compared with the last one loaded in its place, whichever quarter that was: any order gives the right
        // rows, and the order of the quarters the fewest.
        var (series, number) = await connection.QuerySingleAsync<(short, int)>(
            """
            INSERT INTO ref.edit_ptp_series (dataset_id, part)
              SELECT dataset_id, trim(replace(name, coalesce(part_of, name), '')) FROM release.release WHERE id = @release
              EXCEPT SELECT dataset_id, part FROM ref.edit_ptp_series;
            INSERT INTO ref.edit_ptp_list (release_id, series_id, number, service_dates, artifact_id, source_member)
              SELECT r.id, s.id, coalesce((SELECT max(number) FROM ref.edit_ptp_list l WHERE l.series_id = s.id), 0) + 1, daterange(@From, @Until), @artifact, @member
              FROM release.release r JOIN ref.edit_ptp_series s ON (s.dataset_id, s.part) = (r.dataset_id, trim(replace(r.name, coalesce(r.part_of, r.name), '')))
              WHERE r.id = @release
              RETURNING series_id, number;
            """,
            new { release, artifact, member, dates.From, dates.Until },
            transaction);
        await connection.ExecuteAsync(
            $"""
            INSERT INTO ref.edit_ptp_terms (effective, deletion, modifier_indicator, rationale, not_applicable)
              SELECT effective, deletion, modifier_indicator, rationale, not_applicable FROM {staging}
              EXCEPT SELECT effective, deletion, modifier_indicator, rationale, not_applicable FROM ref.edit_ptp_terms;
            CREATE UNLOGGED TABLE {staging}_pair AS
              SELECT s.column_one, s.column_two, t.id AS terms_id, s.source_row FROM {staging} s JOIN ref.edit_ptp_terms t ON {SameTerms};
            ANALYZE {staging}_pair;
            UPDATE {Table} p SET listed_until = @number WHERE series_id = @series AND listed_until IS NULL
              AND NOT EXISTS (SELECT FROM {staging}_pair n WHERE (n.column_one, n.column_two, n.terms_id) = (p.column_one, p.column_two, p.terms_id));
            INSERT INTO {Table} (series_id, terms_id, listed_from, source_row, column_one, column_two)
              SELECT @series, terms_id, @number, source_row, column_one, column_two FROM {staging}_pair n
              WHERE NOT EXISTS (SELECT FROM {Table} p WHERE series_id = @series AND listed_until IS NULL
                AND (p.column_one, p.column_two, p.terms_id) = (n.column_one, n.column_two, n.terms_id))
              ORDER BY source_row;
            DROP TABLE {staging}, {staging}_pair;
            """,
            new { series, number },
            transaction,
            commandTimeout: 0);
    }
}
