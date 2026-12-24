using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>Why a dataset has nothing in use for a day once the load has ended (ADM-10), so the app can say what happens next.</summary>
public static class MissingPrices
{
    public const string License = "license";
    public const string Paused = "paused";
    public const string Retrying = "retrying";
    public const string Unchecked = "unchecked";
    public const string Review = "review";
    public const string Saving = "saving";
    public const string Unpublished = "unpublished";

    // What waits for a person comes before what comes by itself: a service with both needs the person first.
    private static readonly string[] Order = [License, Review, Paused, Retrying, Unchecked, Saving, Unpublished];

    /// <summary>The reason to say for a service that misses several datasets; one that misses none only waits to be read.</summary>
    public static string Of(IEnumerable<string> reasons) => reasons.OrderBy(r => Array.IndexOf(Order, r)).FirstOrDefault() ?? Saving;

    /// <summary>The reason for every dataset, from its newest release whose period has begun by the day.</summary>
    public static async Task<IReadOnlyDictionary<string, string>> ReadAsync(NpgsqlConnection connection, DateOnly day)
    {
        var settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
        var rows = await connection.QueryAsync<Row>(
            """
            SELECT d.id AS Id, d.failed_runs > 0 AS Failed, r.status AS Status, r.held_reason AS HeldReason, r.held_detail AS HeldDetail,
              coalesce(r.service_dates @> @day, false) AS Covers,
              EXISTS (SELECT FROM release.artifact a WHERE a.release_id = r.id) AS Downloaded,
              EXISTS (SELECT FROM ops.release_command c WHERE c.release_id = r.id AND c.action IN ('approve', 'load', 'retry')
                AND NOT EXISTS (SELECT FROM release.command_outcome o WHERE o.command_id = c.id)) AS Asked
            FROM release.dataset d
            LEFT JOIN LATERAL (
              SELECT * FROM release.release n
              WHERE n.dataset_id = d.id AND n.duplicate_of IS NULL
                AND make_date(coalesce(n.stated_year, n.year), coalesce(n.month, 1), 1) <= @day
              ORDER BY coalesce(n.stated_year, n.year) DESC, coalesce(n.month, 1) DESC, n.revision DESC, n.id DESC LIMIT 1) r ON true
            """,
            new { day });
        return rows.ToDictionary(r => r.Id, r => settings.For(r.Id).Paused ? Paused : Why(r), StringComparer.Ordinal);
    }

    private static string Why(Row row) => row.Status switch
    {
        _ when row.Asked => Saving,
        "held" when row.HeldReason == "license" || row.HeldDetail?.Contains("kept without a license", StringComparison.Ordinal) == true => License,
        // A file never retrieved, or one that failed unexpectedly, is tried again at each check.
        "held" when row.HeldReason == "error" || (row.HeldReason == "file" && !row.Downloaded) => Retrying,
        "held" or "rejected" or "rolled_back" => Review,
        _ when row.Failed => Unchecked,
        "downloaded" or "parsed" or "validated" or "staged" => Saving,
        "published" when row.Covers => Saving,
        "discovered" => Review,
        _ => Unpublished,
    };

    private sealed record Row(string Id, bool Failed, string? Status, string? HeldReason, string? HeldDetail, bool Covers, bool Downloaded, bool Asked);
}
