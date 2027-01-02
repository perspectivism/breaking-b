using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>
/// How far the load of Medicare's files is (ADM-10, ADR 0065): each dataset an Admin has not paused is done once checked
/// under the licenses accepted now, or once its check failed, which the next one repeats.
/// </summary>
/// <param name="Files">Files loaded and in use.</param>
/// <param name="Percent">The part of the work done, from 0 to 100, by how long each dataset takes.</param>
/// <param name="MinutesLeft">About how many minutes are left at this instance's own speed so far; null while that is not known.</param>
/// <param name="Current">The dataset being loaded for the first time.</param>
/// <param name="Saving">Whether its file has arrived and is being checked and saved, rather than downloaded.</param>
/// <param name="Checking">Whether any dataset's check has begun.</param>
/// <param name="EarlierYears">The years before this one whose files are still to come: they load after everything for this year.</param>
/// <param name="EarlierPercent">The part of those years' files that is in, from 0 to 100.</param>
/// <param name="NextYear">Next year, once Medicare has published prices for it; null before.</param>
/// <param name="Year">This year, in UTC as every date here, whose prices load first.</param>
/// <param name="Left">The datasets not done yet, with about how many minutes until each is; null while that is not known.</param>
public sealed record LoadProgress(
    int Files, int Done, int Total, int Percent, int? MinutesLeft, (string Id, string Title)? Current, bool Saving, bool Checking, IReadOnlyList<int> EarlierYears, int EarlierPercent, int? NextYear, int Year, IReadOnlyDictionary<string, int?> Left)
{
    // What payment systems price from (ENG-11), that of most claims first, which every other dataset is checked against: a
    // first load makes each system ready as early as it can.
    private static readonly string[] First =
    [
        "hcpcs", "zip-locality", "physician-fee-schedule", "part-b-drugs", "clinical-lab", "dmepos", "ambulance", "opps", "asc",
        "anesthesia-base-units", "anesthesia", "vaccine-administration",
    ];

    /// <summary>The datasets that load before the rules and edits.</summary>
    public static IReadOnlyList<string> LoadedFirst => First;

    // The outpatient hospital pair edits, over a million rows a quarter, decide only a hospital's claims with several services.
    private const string Last = "ncci-ptp-outpatient-hospital";

    // How long each dataset took of one first load from CMS, in seconds (2026-12-23): only their proportions matter, since
    // the time left is worked out from this instance's own speed. One not listed counts as an ordinary one.
    private static readonly Dictionary<string, int> Shares = new(StringComparer.Ordinal)
    {
        ["ambulance"] = 4,
        ["anesthesia"] = 6,
        ["anesthesia-base-units"] = 23,
        ["asc"] = 16,
        ["asc-code-pairs"] = 10,
        ["asc-rule"] = 6,
        ["asc-wage-index"] = 6,
        ["clinical-lab"] = 21,
        ["contractor-fees-first-coast"] = 11,
        ["covid-vaccine-administration"] = 6,
        ["dmepos"] = 141,
        ["hcpcs"] = 21,
        ["hospital-enrollments"] = 22,
        ["hpsa-mental-health"] = 3,
        ["hpsa-primary-care"] = 3,
        ["ioce"] = 33,
        ["ipps-wage-index"] = 10,
        ["ncci-add-on"] = 7,
        ["ncci-mue-dme-supplier"] = 5,
        ["ncci-mue-outpatient-hospital"] = 29,
        ["ncci-mue-practitioner"] = 17,
        ["ncci-ptp-outpatient-hospital"] = 200,
        ["ncci-ptp-practitioner"] = 313,
        ["opps"] = 22,
        ["opps-apc"] = 21,
        ["opps-drug-costs"] = 6,
        ["opps-hospitals"] = 7,
        ["opps-rule"] = 10,
        ["opps-wage-index"] = 6,
        ["opsf"] = 26,
        ["part-b-drugs"] = 15,
        ["physician-fee-schedule"] = 44,
        ["provider-taxonomy"] = 2,
        ["seasonal-vaccines"] = 4,
        ["vaccine-administration"] = 5,
        ["zcta-county"] = 8,
        ["zip-locality"] = 108,
    };

    private const int OrdinaryShare = 10;

    // The measured speed counts as this many seconds of evidence, so the first small files do not make the estimate jump.
    private const int Prior = 60;

    // A first load this long ago, or longer, says nothing about how long the rest takes.
    private static readonly TimeSpan Recent = TimeSpan.FromHours(6);

    /// <summary>Where a dataset comes in a load: what prices most claims, then the rules and edits.</summary>
    public static int OrderOf(string dataset) => Array.IndexOf(First, dataset) is var at and >= 0 ? at : First.Length + (dataset == Last ? 1 : 0);

    public static async Task<LoadProgress> ReadAsync(NpgsqlConnection connection, DateTimeOffset now)
    {
        var datasets = (await DatasetsAsync(connection)).OrderBy(d => OrderOf(d.Id)).ThenBy(d => d.Id, StringComparer.Ordinal).ToList();
        var (files, saving) = await connection.QuerySingleAsync<(int, bool)>(
            """
            SELECT (SELECT count(*)::int FROM release.release WHERE status = 'published'),
              EXISTS (SELECT FROM release.release WHERE status IN ('downloaded', 'parsed', 'validated', 'staged'))
            """);

        // A dataset's files are listed as its first check begins, so one listed and not yet checked is being loaded.
        var current = datasets.FirstOrDefault(d => d.Listed is not null && !d.Checked);
        var started = datasets.Min(d => d.Listed);
        var pace = started is { } from && now - from < Recent ? new Pace((current.Listed ?? now) - from, current.Listed is { } since ? now - since : TimeSpan.Zero) : (Pace?)null;
        var (percent, left) = Estimate([.. datasets.Select(d => (d.Id, d.Done))], current.Id, pace, datasets.Where(d => d.Checked).Sum(d => (double)Share(d.Id)));
        var (earlier, earlierPercent) = await EarlierYearsAsync(connection, now.Year);
        return new LoadProgress(
            files, datasets.Count(d => d.Done), datasets.Count, percent, left.Count == 0 ? null : left.Values.Max(), current.Id is null ? null : (current.Id, current.Title), saving,
            datasets.Any(d => d.Checked || d.Listed is not null), earlier, earlierPercent, await NextYearAsync(connection, now.Year + 1), now.Year, left);
    }

    // Only what prices are read from says so: a fiscal year's wage index comes out months before.
    private static async Task<int?> NextYearAsync(NpgsqlConnection connection, int year) =>
        await connection.ExecuteScalarAsync<bool>(
            """
            SELECT EXISTS (SELECT FROM release.release
              WHERE dataset_id = ANY (@First) AND coalesce(stated_year, year) = @year AND status NOT IN ('rejected', 'rolled_back'))
            """,
            new { First, year }) ? year : null;

    private static async Task<(IReadOnlyList<int> Years, int Percent)> EarlierYearsAsync(NpgsqlConnection connection, int year)
    {
        var settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
        var listed = await connection.QueryAsync<(string Dataset, int Year, bool Waits)>(
            """
            SELECT r.dataset_id, coalesce(r.stated_year, r.year), r.status IN ('discovered', 'downloaded', 'parsed', 'validated', 'staged')
            FROM release.release r JOIN release.dataset d ON d.id = r.dataset_id
            WHERE d.loadable AND r.last_listed_at = d.checked_at AND coalesce(r.stated_year, r.year) < @year
            """,
            new { year });
        var covered = listed.Where(r => settings.AutoDownload && settings.For(r.Dataset) is { Paused: false } own && r.Year >= year - own.YearsBack).ToList();
        return ([.. covered.Where(r => r.Waits).Select(r => r.Year).Distinct().Order()], covered.Count == 0 ? 100 : 100 * covered.Count(r => !r.Waits) / covered.Count);
    }

    /// <summary>
    /// The part done, never 100 before all is, and the whole minutes until each dataset left is done, never less than one. The
    /// dataset being loaded counts as far as its usual time has passed, at most nearly all of it, so the part done never
    /// stands still nor the time left grows while a long one loads as usual.
    /// </summary>
    /// <param name="datasets">In the order they load.</param>
    /// <param name="passed">
    /// The shares of what the time so far went into; null for those done. A license accepted since has some to do again, whose
    /// first check took time all the same.
    /// </param>
    internal static (int Percent, IReadOnlyDictionary<string, int?> Left) Estimate(IReadOnlyList<(string Id, bool Done)> datasets, string? current, Pace? pace, double? passed = null)
    {
        double all = datasets.Sum(d => Share(d.Id)), done = datasets.Where(d => d.Done).Sum(d => Share(d.Id));
        var left = datasets.Where(d => !d.Done).Select(d => d.Id).ToList();
        if (left.Count == 0)
        {
            return (all == 0 ? 0 : 100, new Dictionary<string, int?>());
        }

        var speed = pace is { } p ? (p.Before.TotalSeconds + Prior) / ((passed ?? done) + Prior) : 1;
        var part = current is not null && pace is { } q ? Math.Min(q.Running.TotalSeconds, 0.9 * speed * Share(current)) : 0;
        var minutes = new Dictionary<string, int?>(StringComparer.Ordinal);
        var ahead = -part;
        foreach (var dataset in left)
        {
            ahead += speed * Share(dataset);
            minutes[dataset] = pace is null ? null : Math.Max(1, (int)Math.Ceiling(ahead / 60));
        }

        return (Math.Min(99, (int)(100 * (done + (part / speed)) / all)), minutes);
    }

    /// <param name="Before">How long everything before the dataset being loaded took.</param>
    /// <param name="Running">How long that one has been loading.</param>
    internal readonly record struct Pace(TimeSpan Before, TimeSpan Running);

    private static int Share(string dataset) => Shares.GetValueOrDefault(dataset, OrdinaryShare);

    internal static async Task<IReadOnlyList<(string Id, string Title, bool Checked, bool Done, DateTimeOffset? Listed)>> DatasetsAsync(NpgsqlConnection connection)
    {
        var settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
        return [.. (await connection.QueryAsync<(string Id, string Title, bool Checked, bool Done, DateTime? Listed)>(
            $"""
            SELECT d.id, d.title, d.checked_at IS NOT NULL OR d.failed_runs > 0,
              d.failed_runs > 0 OR (d.checked_at IS NOT NULL AND split_part(coalesce(d.checked_under, ''), '|', 1) = ({BreakingB.Database.Queues.AcceptanceState})),
              (SELECT min(r.created_at) FROM release.release r WHERE r.dataset_id = d.id)
            FROM release.dataset d ORDER BY d.title
            """)).Where(d => !settings.For(d.Id).Paused)
            .Select(d => (d.Id, d.Title, d.Checked, d.Done, d.Listed is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : (DateTimeOffset?)null))];
    }
}
