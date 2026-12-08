using Dapper;
using Npgsql;

namespace BreakingB.Catalog;

public enum CatalogStatus
{
    ReadyToPrice,
    AvailableToLoad,
    Loading,
    NeedsAdminReview,
    AwaitingLicense,
}

/// <summary>A release as the catalog shows it (ING-23).</summary>
public sealed record CatalogRelease
{
    public Guid Id { get; init; }

    public required string Dataset { get; init; }

    public required string Title { get; init; }

    public required string Name { get; init; }

    public int Revision { get; init; }

    /// <summary>The year it is for: from its dates once loaded, until then from its link.</summary>
    public int Year { get; init; }

    /// <summary>The month its link names, if any.</summary>
    public int? Month { get; init; }

    /// <summary>The first service date; known once loaded.</summary>
    public DateOnly? From { get; init; }

    /// <summary>The day after the last service date; known once loaded.</summary>
    public DateOnly? Until { get; init; }

    public DateOnly? PublisherDate { get; init; }

    public CatalogStatus Status { get; init; }

    /// <summary>How far a load has come, while <see cref="CatalogStatus.Loading"/>.</summary>
    public string? Stage { get; init; }

    /// <summary>Why it needs an Admin.</summary>
    public string? Reason { get; init; }

    /// <summary>Whether the source's terms are known to permit loading it.</summary>
    public bool TermsVerified { get; init; }

    internal DateOnly Start => From ?? new DateOnly(Year, Month ?? 1, 1);
}

/// <summary>Service dates from the first up to, not including, the second.</summary>
public sealed record ReadyDates(string Dataset, DateOnly From, DateOnly Until);

/// <summary>What the publishers list and what is loaded. Every channel shows this one view.</summary>
public sealed class DataCatalog
{
    private readonly IReadOnlyDictionary<string, string[]> _dependsOn;

    public DataCatalog(IReadOnlyList<CatalogRelease> releases, IReadOnlyList<ReadyDates> ready, IReadOnlyDictionary<string, string[]> dependsOn)
    {
        Releases = releases;
        Ready = ready;
        _dependsOn = dependsOn;
    }

    /// <summary>By dataset, newest first.</summary>
    public IReadOnlyList<CatalogRelease> Releases { get; }

    /// <summary>The dates of service each dataset can price.</summary>
    public IReadOnlyList<ReadyDates> Ready { get; }

    public static async Task<DataCatalog> ReadAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction = null)
    {
        var releases = await connection.QueryAsync<CatalogRelease>(
            """
            SELECT r.id AS Id, r.dataset_id AS Dataset, d.title AS Title, r.name AS Name, r.revision AS Revision,
              coalesce(extract(year FROM lower(r.service_dates))::int, r.stated_year, r.year) AS Year, r.month AS Month,
              lower(r.service_dates) AS From, upper(r.service_dates) AS Until, r.publisher_date AS PublisherDate,
              CASE WHEN r.status = 'published' THEN 'ReadyToPrice'
                WHEN s.working THEN 'Loading'
                WHEN r.held_reason = 'license' THEN 'AwaitingLicense'
                WHEN r.status = 'discovered' THEN 'AvailableToLoad'
                ELSE 'NeedsAdminReview' END AS Status,
              CASE WHEN s.working THEN r.status END AS Stage,
              CASE WHEN r.status = 'held' THEN r.held_detail
                WHEN r.status = 'rejected' THEN 'An Admin rejected it.'
                WHEN r.status = 'rolled_back' THEN 'An Admin rolled it back.' END AS Reason,
              d.may_retrieve AS TermsVerified
            FROM release.release r
            JOIN release.dataset d ON d.id = r.dataset_id
            CROSS JOIN LATERAL (SELECT r.status IN ('downloaded', 'parsed', 'validated', 'staged') OR EXISTS (
              SELECT FROM ops.release_command c WHERE c.release_id = r.id AND c.action IN ('approve', 'load', 'retry')
                AND NOT EXISTS (SELECT FROM release.command_outcome o WHERE o.command_id = c.id)) AS working) s
            WHERE d.loadable AND r.duplicate_of IS NULL
              AND NOT (r.status = 'rejected' AND EXISTS (
                SELECT FROM release.release n WHERE n.dataset_id = r.dataset_id AND n.name = r.name AND n.revision > r.revision))
              -- The publisher still lists it, or Breaking B already has it.
              AND (d.checked_at IS NULL OR r.last_listed_at >= d.checked_at OR EXISTS (SELECT FROM release.artifact a WHERE a.release_id = r.id))
            ORDER BY d.title, Year DESC, r.id DESC
            """,
            transaction: transaction);
        var ready = await connection.QueryAsync<ReadyDates>(
            """
            SELECT dataset_id AS Dataset, lower(span) AS From, upper(span) AS Until FROM (
              SELECT dataset_id, unnest(range_agg(service_dates)) AS span FROM release.active_releases() GROUP BY dataset_id) spans ORDER BY 1, 2
            """,
            transaction: transaction);
        var dependsOn = await connection.QueryAsync<(string Id, string[] DependsOn)>("SELECT id, depends_on FROM release.dataset", transaction: transaction);
        return new DataCatalog([.. releases], [.. ready], dependsOn.ToDictionary(d => d.Id, d => d.DependsOn));
    }

    /// <summary>The years up to the next one that a dataset's publisher has not listed yet.</summary>
    public IReadOnlyList<int> NotPublishedYet(string dataset, DateOnly today)
    {
        var listed = Releases.Where(r => r.Dataset == dataset).Select(r => r.Year).DefaultIfEmpty().Max();
        return [.. new[] { today.Year, today.Year + 1 }.Where(y => y > listed)];
    }

    /// <summary>The dataset and those needed to price with it.</summary>
    public List<string> Needed(string dataset)
    {
        var needed = new List<string> { dataset };
        for (var i = 0; i < needed.Count; i++)
        {
            needed.AddRange((_dependsOn.GetValueOrDefault(needed[i]) ?? []).Except(needed));
        }

        return needed;
    }

    /// <summary>The release, after the ones needed to price its year.</summary>
    public IReadOnlyList<CatalogRelease> ToLoad(CatalogRelease release) =>
        [.. LoadYear(release.Dataset, release.Year).Where(r => r.Dataset != release.Dataset), release];

    /// <summary>What a year of a dataset still needs to be loaded, the other datasets it is checked against first.</summary>
    public IReadOnlyList<CatalogRelease> LoadYear(string dataset, int year)
    {
        var needed = Needed(dataset);
        return [.. Releases.Where(r => needed.Contains(r.Dataset) && r.Year == year && r.Status != CatalogStatus.ReadyToPrice)
            .OrderByDescending(r => needed.IndexOf(r.Dataset))];
    }
}
