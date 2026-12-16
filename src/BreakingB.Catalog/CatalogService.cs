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
    string? Reason,
    [property: Description("Which revision of the release this is, from 1.")] int Revision,
    [property: Description("The date the publisher gives for the release, when it gives one.")] DateOnly? PublishedOn,
    [property: Description("What Load asks for: the releases it needs to price the same dates, then this one. Empty when there is nothing to load.")] IReadOnlyList<Guid> Load);

public sealed record CatalogResponse(
    IReadOnlyList<CatalogItem> Items,
    [property: Description("The dates of service each dataset can price now.")] IReadOnlyList<ReadySpan> Ready,
    [property: Description("For each year listed, newest first, what Load all of it loads: every release of the year still to load, with those each needs, each once. Ask for it with the year in a load request.")] IReadOnlyList<YearLoad> Years);

public sealed record YearLoad(int Year, [property: Description("Empty when the year has nothing to load.")] IReadOnlyList<Guid> Load);

public sealed record ReadySpan(string Dataset, [property: Description("The first day.")] DateOnly From, [property: Description("The last day.")] DateOnly To);

public sealed record LoadRequestBody
{
    [Description("From 1 to 50 releases, such as a price result's load step names. Send this or year.")]
    public IReadOnlyList<Guid> ReleaseIds { get; init; } = [];

    [Description("Load all of a calendar year: every release of it the catalog lists as still to load, with those each needs, however many, joining those of it already loading (ADR 0045). Send this or releaseIds.")]
    public int? Year { get; init; }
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
    [property: Description("download, or import for a file an Admin supplied (ING-21), which has no download address.")] string SuppliedBy,
    Guid ReleaseId,
    string Release,
    string Dataset,
    [property: Description("The dataset's name.")] string DatasetTitle,
    [property: Description("Each loaded field's published name and position in the file (EXP-03).")] IReadOnlyList<SourceField> Fields,
    [property: Description("Whether GET /api/v1/sources/{id}/file serves the archived copy, and if not, why.")] ArchivedCopy ArchivedCopy);

/// <summary>Where a loaded field sits in the file as published.</summary>
public sealed record SourceField(
    [property: Description("The file, or the member of an archive.")] string Member,
    [property: Description("The loaded field, as trace sources name it.")] string Field,
    [property: Description("The field's name in the file.")] string PublishedName,
    [property: Description("The spreadsheet column letter, for a file with columns.")] string? Column,
    [property: Description("The first character, from 1, for a fixed-width file.")] int? Start,
    [property: Description("The number of characters, for a fixed-width file.")] int? Length);

public sealed record ArchivedCopy(
    bool Available,
    [property: Description("terms_do_not_permit, level_i_content, dental_content or not_archived; null when available.")] string? Reason,
    [property: Description("Why, in plain language; null when available.")] string? Text)
{
    public static readonly ArchivedCopy Served = new(true, null, null);

    public static readonly ArchivedCopy TermsDoNotPermit = new(
        false, "terms_do_not_permit", "The publisher's terms recorded for this file do not permit serving it. Use the publisher's link, and match the file by its checksum.");

    public static readonly ArchivedCopy LevelIContent = new(
        false, "level_i_content", "This copy holds CPT content, which this instance does not serve as files. Use the publisher's link, and match the file by its checksum.");

    public static readonly ArchivedCopy DentalContent = new(
        false, "dental_content", "This copy holds dental codes, which this instance serves only while an Admin confirms the ADA license. Use the publisher's link, and match the file by its checksum.");

    public static readonly ArchivedCopy NotArchived = new(
        false, "not_archived", "This instance has no archived copy of this file. Use the publisher's link, and match the file by its checksum.");
}

/// <summary>An archived file this instance may serve: its key in the archive, and the name to download it as.</summary>
public sealed record ServedFile(string Key, string FileName);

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
        return new DatasetsResponse(
            snapshot.Bundle?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [.. snapshot.Datasets.Select(Item).OrderBy(i => i.Dataset, StringComparer.Ordinal)]);

        DatasetItem Item(LoadedDataset dataset) => new(
            dataset.Id,
            dataset.Title,
            checkedAt.GetValueOrDefault(dataset.Id),
            snapshot.Held.TryGetValue(dataset.Id, out var since) ? since : null,
            [.. dataset.Releases.Select(r => new DatasetRelease(r.Release, r.Name, [.. r.Serves.Select(s => new DateSpan(s.From, s.Until.AddDays(-1)))]))]);
    }

    /// <summary>Where a value's file came from (EXP-03); null when no file has the ID.</summary>
    /// <param name="archived">Whether the archive holds a copy under a key.</param>
    public async Task<SourceResponse?> SourceAsync(Guid id, Func<string, bool> archived)
    {
        await using var connection = await database.OpenConnectionAsync();
        var row = await ReadSourceAsync(connection, id);
        if (row is null)
        {
            return null;
        }

        var fields = await connection.QueryAsync<(string Member, string Field, string PublishedName, int Position, int? Length)>(
            "SELECT member, field, published_name, position, length FROM release.source_field WHERE artifact_id = @id ORDER BY member, position, field",
            new { id });
        var landing = new Uri(row.LandingPage);
        var publisher = landing.Host == "cms.gov" || landing.Host.EndsWith(".cms.gov", StringComparison.Ordinal) ? "CMS" : landing.Host;
        return new SourceResponse(
            row.Id, publisher, row.File, row.Url is null ? null : new Uri(row.Url), landing, row.Sha256, row.FilteredSha256, row.Retrieved, row.SuppliedBy, row.ReleaseId, row.Release, row.Dataset, row.DatasetTitle,
            [.. fields.Select(f => f.Length is null
                ? new SourceField(f.Member, f.Field, f.PublishedName, ColumnLetter(f.Position), null, null)
                : new SourceField(f.Member, f.Field, f.PublishedName, null, f.Position, f.Length))],
            Copy(row, archived));
    }

    /// <summary>
    /// The archived copy, if this instance may serve it now: checked on every download, so a later change to the
    /// terms applies to an older link (EXP-03, ING-20).
    /// </summary>
    /// <param name="levelOne">Whether archived file downloads serve CPT content now (CPT-10): then the original of a licensed file is served.</param>
    public async Task<(ServedFile? File, ArchivedCopy Copy)?> FileAsync(Guid id, Func<string, bool> archived, bool levelOne = false)
    {
        await using var connection = await database.OpenConnectionAsync();
        var row = await ReadSourceAsync(connection, id);
        if (row is null)
        {
            return null;
        }

        // An original holds every dental row CMS published, so it is served under the ADA license, or when it has none (CPT-11).
        if (levelOne && row.MayServeFile && (row.NeedsLicense || row.UnfilteredLicensed) && (row.DentalEnabled || row.DentalRows == 0) && archived(row.Sha256))
        {
            return (new ServedFile(row.Sha256, row.File), ArchivedCopy.Served);
        }

        var copy = Copy(row, archived);
        return (copy.Available ? new ServedFile(row.FilteredSha256 ?? row.Sha256, row.File) : null, copy);
    }

    /// <summary>The spreadsheet column letter for a column number from 1: A to Z, then AA.</summary>
    public static string ColumnLetter(int position)
    {
        var letters = string.Empty;
        for (var n = position; n > 0; n = (n - 1) / 26)
        {
            letters = (char)('A' + ((n - 1) % 26)) + letters;
        }

        return letters;
    }

    // Level I rows are removed before archiving unless a license covered the file (CPT-09), so only an unfiltered
    // copy of a file that needed a license can hold them; serving those waits for the CPT file channel (CPT-10). Dental
    // rows stay in a filtered copy written under the ADA license, and in a file kept unfiltered (CPT-11).
    private static ArchivedCopy Copy(SourceRow row, Func<string, bool> archived) =>
        !row.MayServeFile ? ArchivedCopy.TermsDoNotPermit
        : row.FilteredSha256 is null && (row.NeedsLicense || row.UnfilteredLicensed) ? ArchivedCopy.LevelIContent
        : !row.DentalEnabled && (row.FilteredSha256 is null ? row.DentalRows > 0 : row.FilteredDental) ? ArchivedCopy.DentalContent
        : !archived(row.FilteredSha256 ?? row.Sha256) ? ArchivedCopy.NotArchived
        : ArchivedCopy.Served;

    private static Task<SourceRow?> ReadSourceAsync(NpgsqlConnection connection, Guid id) =>
        connection.QuerySingleOrDefaultAsync<SourceRow>(
            """
            SELECT a.id AS Id, a.file_name AS File, a.download_url AS Url, a.landing_url AS LandingPage, a.sha256 AS Sha256,
              a.filtered_sha256 AS FilteredSha256, a.retrieved_at AS Retrieved, a.supplied_by AS SuppliedBy, r.id AS ReleaseId, r.name AS Release, r.dataset_id AS Dataset,
              d.title AS DatasetTitle, t.may_serve_file AS MayServeFile, r.needs_license AS NeedsLicense,
              a.dental_rows AS DentalRows, a.filtered_dental AS FilteredDental, a.unfiltered_licensed AS UnfilteredLicensed, (SELECT enabled FROM release.dental_content) AS DentalEnabled
            FROM release.artifact a JOIN release.release r ON r.id = a.release_id JOIN release.dataset d ON d.id = r.dataset_id
              JOIN release.terms t ON t.id = a.terms_id
            WHERE a.id = @id
            """,
            new { id });

    public async Task<CatalogResponse> ListAsync(string? dataset, int? year)
    {
        await using var connection = await database.OpenConnectionAsync();
        var catalog = await DataCatalog.ReadAsync(connection);
        var items = catalog.Releases
            .Where(r => (dataset is null || r.Dataset == dataset) && (year is null || r.Year == year))
            .Select(r => new CatalogItem(
                r.Id, r.Dataset, r.Title, r.Name, r.Year, r.Month, r.From, r.Until?.AddDays(-1), Camel(r.Status.ToString()), r.Stage, r.Reason, r.Revision, r.PublisherDate,
                r.Status == CatalogStatus.AvailableToLoad ? [.. catalog.ToLoad(r).Where(n => n.Status == CatalogStatus.AvailableToLoad).Select(n => n.Id)] : []))
            .ToList();

        // One click for a whole year, of every dataset listed (ADR 0045).
        var years = items.GroupBy(i => i.Year).OrderByDescending(g => g.Key).Select(g => new YearLoad(g.Key, [.. g.SelectMany(i => i.Load).Distinct()]));
        return new CatalogResponse(
            items,
            [.. catalog.Ready.Where(s => dataset is null || s.Dataset == dataset).Select(s => new ReadySpan(s.Dataset, s.From, s.Until.AddDays(-1)))],
            [.. years]);
    }

    /// <summary>
    /// What Load all of a year asks for: every release of it still to load, with those each needs, and those of it
    /// already loading, so a second request joins the first (ADR 0045).
    /// </summary>
    public async Task<IReadOnlyList<Guid>> YearLoadAsync(int year)
    {
        var listed = await ListAsync(null, year);
        var loading = listed.Items.Where(i => i.Status == Camel(nameof(CatalogStatus.Loading))).Select(i => i.ReleaseId);
        return [.. (listed.Years.SingleOrDefault()?.Load ?? []).Concat(loading).Distinct()];
    }

    /// <summary>Whether a load request is well formed: it names from 1 to 50 releases, or a calendar year.</summary>
    public static (string Field, string Message)? CheckLoad(IReadOnlyList<Guid> releaseIds, int? year) => (year, releaseIds.Count) switch
    {
        (null, 0) => ("releaseIds", "Send releaseIds or year."),
        (not null, > 0) => ("releaseIds", "Send releaseIds or year, not both."),
        ( < 1900 or > 9999, _) => ("year", "Enter a calendar year."),
        (null, > 50) => ("releaseIds", "Name from 1 to 50 releases, or send year to load all of a year."),
        _ => null,
    };

    /// <summary>
    /// The releases a load request names, or, for a year, every release of it to load or join; null with the problem
    /// when the request is not a valid one. The rights are checked for each release when the load is asked for.
    /// </summary>
    public async Task<(IReadOnlyList<Guid>? Releases, (string Field, string Message)? Problem)> ReleasesOfAsync(IReadOnlyList<Guid> releaseIds, int? year)
    {
        if (CheckLoad(releaseIds, year) is { } problem)
        {
            return (null, problem);
        }

        if (year is not { } y)
        {
            return (releaseIds, null);
        }

        return await YearLoadAsync(y) is { Count: > 0 } all ? (all, null) : (null, ("year", $"Nothing listed for {y} is left to load."));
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

        public required string SuppliedBy { get; init; }

        public Guid ReleaseId { get; init; }

        public required string Release { get; init; }

        public required string Dataset { get; init; }

        public required string DatasetTitle { get; init; }

        public bool MayServeFile { get; init; }

        public bool NeedsLicense { get; init; }

        public int? DentalRows { get; init; }

        public bool FilteredDental { get; init; }

        public bool UnfilteredLicensed { get; init; }

        public bool DentalEnabled { get; init; }
    }
}
