using System.ComponentModel;
using System.Text.Json;
using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Catalog;

public sealed record CatalogItem(
    Guid ReleaseId,
    string Dataset,
    string Title,
    string Name,
    int Year,
    int? Month,
    [property: Description("The first date of service it prices, once known.")] DateOnly? From,
    [property: Description("The last date of service it prices, once known.")] DateOnly? To,
    [property: Description("readyToPrice, loading, availableToLoad, awaitingLicense or needsAdminReview.")] string Status,
    string? Stage,
    string? Reason);

public sealed record CatalogResponse(IReadOnlyList<CatalogItem> Items);

public sealed record LoadRequestBody
{
    public IReadOnlyList<Guid> ReleaseIds { get; init; } = [];
}

public sealed record LoadedRelease(
    Guid ReleaseId,
    [property: Description("loading, loaded, failed or refused.")] string Status,
    [property: Description("Why it was refused or failed: notPermitted, termsUnverified, tooOld, needsAdminReview, notFound, or the job's detail.")] string? Reason);

public sealed record LoadStatusBody(
    Guid Id,
    [property: Description("loading, complete, partial or failed.")] string Status,
    IReadOnlyList<LoadedRelease> Releases);

public sealed record GlossaryResponse(IReadOnlyList<GlossaryTerm> Items);

public sealed record RuleCoverageItem(string Id, string System, string Name, string Status, string Evidence, string? Limits, IReadOnlyList<RuleCitation> Sources);

public sealed record RuleCitation(string Title, Uri Url, string? Section, DateOnly Retrieved);

public sealed record RuleCoverageResponse(IReadOnlyList<RuleCoverageItem> Rules);

public sealed record DatasetsResponse(
    [property: Description("The bundle being priced with.")] string? BundleId,
    IReadOnlyList<DatasetItem> Items);

public sealed record DatasetItem(
    string Dataset,
    string Title,
    [property: Description("When Breaking B last checked the publisher for a new release.")] DateTimeOffset? CheckedAt,
    [property: Description("Since when the newest release is held for an Admin, if it is.")] DateOnly? HeldSince,
    IReadOnlyList<DatasetRelease> Releases);

public sealed record DatasetRelease(Guid ReleaseId, string Name, IReadOnlyList<DateSpan> PricingDates);

public sealed record DateSpan([property: Description("The first day.")] DateOnly From, [property: Description("The last day.")] DateOnly To);

public sealed record SourceResponse(
    Guid SourceId,
    [property: Description("CMS, or the host of the page it came from.")] string Publisher,
    string File,
    Uri? Url,
    Uri LandingPage,
    string Sha256,
    [property: Description("The archived copy's checksum, when Level I rows were removed before archiving (CPT-09).")] string? FilteredSha256,
    DateTimeOffset Retrieved,
    Guid ReleaseId,
    string Release,
    string Dataset);

/// <summary>The catalog, loads, glossary and rule coverage, for every channel (MCP-01, ING-23, TST-10).</summary>
public sealed class CatalogService(NpgsqlDataSource database)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static GlossaryResponse Glossary(string? term) => new([.. Catalog.Glossary.BuiltIn.Terms
        .Where(t => term is null || string.Equals(t.Term, term, StringComparison.OrdinalIgnoreCase) || string.Equals(t.FullName, term, StringComparison.OrdinalIgnoreCase))]);

    public static RuleCoverageResponse Rules(string? system) => new([.. RuleCatalog.All.Values
        .Where(r => system is null || r.System == system)
        .OrderBy(r => r.Id, StringComparer.Ordinal)
        .Select(r => new RuleCoverageItem(
            r.Id,
            r.System,
            r.Name,
            Camel(r.Status.ToString()),
            Camel(r.Evidence.ToString()),
            r.Limits,
            [.. r.Sources.Select(s => new RuleCitation(s.Document.Title, s.Document.Url, s.Section, s.Document.Retrieved))]))]);

    /// <summary>The releases being priced with, and when each source was last checked.</summary>
    public async Task<DatasetsResponse> DatasetsAsync(Snapshot snapshot)
    {
        await using var connection = await database.OpenConnectionAsync();
        var checkedAt = (await connection.QueryAsync<(string Id, DateTimeOffset? CheckedAt)>("SELECT id, checked_at FROM release.dataset"))
            .ToDictionary(d => d.Id, d => d.CheckedAt);
        DatasetItem[] items =
        [
            Item(snapshot.Codes), Item(snapshot.Places), Item(snapshot.Ambulance), Item(snapshot.Drugs), Item(snapshot.Equipment),
        ];
        return new DatasetsResponse(snapshot.Bundle?.ToString(System.Globalization.CultureInfo.InvariantCulture), [.. items.OrderBy(i => i.Dataset, StringComparer.Ordinal)]);

        DatasetItem Item<T>(Dataset<T> dataset) => new(
            dataset.Id,
            dataset.Title,
            checkedAt.GetValueOrDefault(dataset.Id),
            snapshot.Held.TryGetValue(dataset.Id, out var since) ? since : null,
            [.. dataset.Releases.Select(r => new DatasetRelease(r.Release, r.Name, [.. r.Serves.Select(s => new DateSpan(s.From, s.Until.AddDays(-1)))]))]);
    }

    /// <summary>Where a value's file came from (EXP-03); null when no file has the ID.</summary>
    public async Task<SourceResponse?> SourceAsync(Guid id)
    {
        await using var connection = await database.OpenConnectionAsync();
        var row = await connection.QuerySingleOrDefaultAsync<SourceRow>(
            """
            SELECT a.id AS Id, a.file_name AS File, a.download_url AS Url, a.landing_url AS LandingPage, a.sha256 AS Sha256,
              a.filtered_sha256 AS FilteredSha256, a.retrieved_at AS Retrieved, r.id AS ReleaseId, r.name AS Release, r.dataset_id AS Dataset
            FROM release.artifact a JOIN release.release r ON r.id = a.release_id WHERE a.id = @id
            """,
            new { id });
        if (row is null)
        {
            return null;
        }

        var landing = new Uri(row.LandingPage);
        var publisher = landing.Host == "cms.gov" || landing.Host.EndsWith(".cms.gov", StringComparison.Ordinal) ? "CMS" : landing.Host;
        return new SourceResponse(
            row.Id, publisher, row.File, row.Url is null ? null : new Uri(row.Url), landing, row.Sha256, row.FilteredSha256, row.Retrieved, row.ReleaseId, row.Release, row.Dataset);
    }

    public async Task<CatalogResponse> ListAsync(string? dataset, int? year)
    {
        await using var connection = await database.OpenConnectionAsync();
        var catalog = await DataCatalog.ReadAsync(connection);
        return new CatalogResponse([.. catalog.Releases
            .Where(r => (dataset is null || r.Dataset == dataset) && (year is null || r.Year == year))
            .Select(r => new CatalogItem(r.Id, r.Dataset, r.Title, r.Name, r.Year, r.Month, r.From, r.Until?.AddDays(-1), Camel(r.Status.ToString()), r.Stage, r.Reason))]);
    }

    /// <summary>Asks for the releases, joining any load already asked for.</summary>
    public async Task<LoadStatusBody> RequestLoadAsync(IReadOnlyList<Guid> releases, string requester, LoadRights rights, DateOnly today)
    {
        await using var connection = await database.OpenConnectionAsync();
        var tickets = await LoadRequests.AddAsync(connection, releases, requester, rights, today);
        var entries = tickets.Select(t => new Entry(t.Release, t.Job, t.Refusal is { } refusal ? Camel(refusal.ToString()) : null)).ToList();
        var id = await connection.ExecuteScalarAsync<Guid>(
            "INSERT INTO ops.load_request (requested_by, releases) VALUES (@requester, @releases::jsonb) RETURNING id",
            new { requester, releases = JsonSerializer.Serialize(entries, Json) });
        return await StatusAsync(connection, id, entries);
    }

    /// <summary>A load request's state, for whoever made it, or an Admin; null for anyone else.</summary>
    public async Task<LoadStatusBody?> LoadStatusAsync(Guid id, string requester, bool isAdmin)
    {
        await using var connection = await database.OpenConnectionAsync();
        var row = await connection.QuerySingleOrDefaultAsync<(string RequestedBy, string Releases)>(
            "SELECT requested_by, releases::text FROM ops.load_request WHERE id = @id", new { id });
        return row.RequestedBy is null || (row.RequestedBy != requester && !isAdmin)
            ? null
            : await StatusAsync(connection, id, JsonSerializer.Deserialize<List<Entry>>(row.Releases, Json)!);
    }

    private static async Task<LoadStatusBody> StatusAsync(NpgsqlConnection connection, Guid id, List<Entry> entries)
    {
        var jobs = (await LoadRequests.StatusAsync(connection, [.. entries.Select(e => e.Job).OfType<Guid>()])).ToDictionary(j => j.Job);
        var releases = entries.Select(e => e switch
        {
            { Refusal: { } refusal } => new LoadedRelease(e.Release, "refused", refusal),
            { Job: null } => new LoadedRelease(e.Release, "loaded", null),
            _ => jobs[e.Job.Value].Succeeded switch
            {
                null => new LoadedRelease(e.Release, "loading", null),
                true => new LoadedRelease(e.Release, "loaded", null),
                false => new LoadedRelease(e.Release, "failed", jobs[e.Job.Value].Detail),
            },
        }).ToList();
        var status = releases.Any(r => r.Status == "loading") ? "loading"
            : releases.All(r => r.Status == "loaded") ? "complete"
            : releases.Any(r => r.Status == "loaded") ? "partial"
            : "failed";
        return new LoadStatusBody(id, status, releases);
    }

    private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    private sealed record Entry(Guid Release, Guid? Job, string? Refusal);

    private sealed record SourceRow
    {
        public Guid Id { get; init; }

        public required string File { get; init; }

        public string? Url { get; init; }

        public required string LandingPage { get; init; }

        public required string Sha256 { get; init; }

        public string? FilteredSha256 { get; init; }

        public DateTimeOffset Retrieved { get; init; }

        public Guid ReleaseId { get; init; }

        public required string Release { get; init; }

        public required string Dataset { get; init; }
    }
}
