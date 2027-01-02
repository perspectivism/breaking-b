using System.Text.Json;
using BreakingB.Admin;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Releases;
using BreakingB.Ingestion.Sources;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>The release records in the database. Every status change is recorded with its cause and actor.</summary>
internal sealed class ReleaseStore(NpgsqlConnection connection)
{
    private const string Columns =
        """
        id AS Id, dataset_id AS DatasetId, name AS Name, revision AS Revision, status AS Status, held_reason AS HeldReason,
        held_detail AS HeldDetail, year AS Year, month AS Month, stated_year AS StatedYear, starts_on AS StartsOn, replaces AS Replaces, publisher_date AS PublisherDate,
        landing_url AS LandingUrl, link AS Link, file_url AS FileUrl, needs_license AS NeedsLicense,
        definition_version AS DefinitionVersion, duplicate_of AS DuplicateOf
        """;

    public NpgsqlConnection Connection => connection;

    public Task RecordDatasetAsync(SourceDefinition definition) =>
        connection.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title, depends_on, loadable, may_retrieve) VALUES (@Dataset, @Title, @dependsOn, @loadable, @mayRetrieve)
            ON CONFLICT (id) DO UPDATE SET title = excluded.title, depends_on = excluded.depends_on,
              loadable = excluded.loadable, may_retrieve = excluded.may_retrieve
            """,
            new
            {
                definition.Dataset,
                definition.Title,
                dependsOn = definition.DependsOn.ToArray(),
                loadable = definition.Files.Count > 0,
                mayRetrieve = definition.Terms.Permits,
            });

    /// <summary>Records what a page lists. A known release keeps its identity when its link moves (ING-11).</summary>
    public async Task RecordListedAsync(string dataset, ListedRelease listed, DateTimeOffset now)
    {
        var values = new
        {
            dataset,
            listed.Name,
            listed.Year,
            listed.Month,
            listed.StatedYear,
            listed.Published,
            landing = listed.LandingPage.AbsoluteUri,
            link = listed.Link.AbsoluteUri,
            file = listed.File?.AbsoluteUri,
            listed.NeedsLicense,
            listed.PartOf,
            listed.StartsOn,
            listed.Replaces,
            now = now.UtcDateTime,
        };
        var known = await connection.ExecuteAsync(
            """
            UPDATE release.release r SET landing_url = @landing, link = @link, file_url = @file, needs_license = @NeedsLicense, part_of = @PartOf, last_listed_at = @now,
              starts_on = CASE WHEN published_at IS NULL THEN @StartsOn ELSE starts_on END,
              publisher_date = CASE
                WHEN published_at IS NULL AND (revision = 1 OR @Published IS DISTINCT FROM (
                  SELECT before.publisher_date FROM release.release before
                  WHERE before.dataset_id = @dataset AND before.name = @Name AND before.revision < r.revision AND before.publisher_date IS NOT NULL
                  ORDER BY before.revision DESC LIMIT 1))
                THEN @Published ELSE publisher_date END
            WHERE id = (SELECT id FROM release.release WHERE dataset_id = @dataset AND name = @Name ORDER BY revision DESC LIMIT 1)
            """,
            values);
        if (known == 0)
        {
            await connection.ExecuteAsync(
                """
                WITH added AS (
                  INSERT INTO release.release (dataset_id, name, year, month, stated_year, starts_on, replaces, publisher_date, landing_url, link, file_url, needs_license, part_of, last_listed_at)
                  VALUES (@dataset, @Name, @Year, @Month, @StatedYear, @StartsOn, @Replaces, @Published, @landing, @link, @file, @NeedsLicense, @PartOf, @now) RETURNING id)
                INSERT INTO release.release_event (release_id, to_status, cause, actor) SELECT id, 'discovered', 'listed by the publisher', 'system' FROM added
                """,
                values);
        }
    }

    /// <param name="state">The CPT license state the check ran under, from <see cref="CptStateAsync"/> as it began.</param>
    /// <param name="definition">The version of the source definition the check read the pages with.</param>
    public Task MarkCheckedAsync(string dataset, DateTimeOffset now, string state, int definition) =>
        connection.ExecuteAsync(
            "UPDATE release.dataset SET checked_at = @now, checked_under = @state, checked_definition = @definition, failed_runs = 0 WHERE id = @dataset",
            new { dataset, now = now.UtcDateTime, state, definition });

    /// <summary>The CPT license state: the newest acceptance and withdrawal, and the last change of the CPT content mode.</summary>
    public Task<string> CptStateAsync() =>
        connection.QuerySingleAsync<string>(BreakingB.Database.Queues.LicenseState);

    /// <summary>Counts a check of the dataset that failed; the next one that succeeds clears the count (OBS-05).</summary>
    public Task MarkFailedAsync(string dataset) =>
        connection.ExecuteAsync("UPDATE release.dataset SET failed_runs = failed_runs + 1 WHERE id = @dataset", new { dataset });

    /// <summary>
    /// Whether the dataset is due for a check: last checked at or before a time; or under another CPT license state, since
    /// an Admin's acceptance can let in held files and the Level I rows of filtered ones (CPT-04); or with another version
    /// of its definition, since that can read what the last check could not (ING-20).
    /// </summary>
    /// <param name="checkedBy">Null for a dataset checked before, only under other licenses: what a newly accepted license changes.</param>
    public async Task<bool> DueAsync(string dataset, DateTimeOffset? checkedBy, string state, int definition) =>
        checkedBy is { } by
            ? await connection.QuerySingleOrDefaultAsync<bool?>(
                """
                SELECT checked_at IS NULL OR checked_at <= @checkedBy OR checked_under IS DISTINCT FROM @state OR checked_definition IS DISTINCT FROM @definition
                FROM release.dataset WHERE id = @dataset
                """,
                new { dataset, checkedBy = by.UtcDateTime, state, definition }) ?? true
            : await connection.QuerySingleOrDefaultAsync<bool?>(
                "SELECT checked_at IS NOT NULL AND checked_under IS DISTINCT FROM @state FROM release.dataset WHERE id = @dataset",
                new { dataset, state }) ?? false;

    /// <summary>The newest revision of every release of the dataset that its pages listed at a time.</summary>
    public async Task<IReadOnlyList<Release>> ListedAsync(string dataset, DateTimeOffset listedAt) =>
        [.. await connection.QueryAsync<Release>(
            $"""
            SELECT * FROM (SELECT DISTINCT ON (name) {Columns} FROM release.release
              WHERE dataset_id = @dataset AND last_listed_at = @listedAt ORDER BY name, revision DESC) newest
            """,
            new { dataset, listedAt = listedAt.UtcDateTime })];

    /// <summary>What became of the releases the dataset's pages have listed for a year.</summary>
    public async Task<IReadOnlyList<string>> StatusesOfAsync(string dataset, int year) =>
        [.. await connection.QueryAsync<string>("SELECT DISTINCT status FROM release.release WHERE dataset_id = @dataset AND year = @year", new { dataset, year })];

    /// <summary>
    /// The releases whose newest published revision an earlier version of the definition read; with a time, only those not
    /// listed then.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReadBelowAsync(string dataset, int version, DateTimeOffset? listedAt) =>
        [.. await connection.QueryAsync<string>(
            """
            SELECT name FROM (SELECT DISTINCT ON (name) name, definition_version FROM release.release
              WHERE dataset_id = @dataset AND status = 'published' ORDER BY name, revision DESC) newest
            WHERE definition_version < @version AND NOT EXISTS (SELECT FROM release.release listed
              WHERE listed.dataset_id = @dataset AND listed.name = newest.name AND listed.last_listed_at = @listedAt) ORDER BY name
            """,
            new { dataset, version, listedAt = listedAt?.UtcDateTime })];

    /// <summary>The releases the dataset's pages listed at its last check that nothing has loaded yet.</summary>
    public async Task<IReadOnlyList<Release>> NotLoadedAsync(string dataset) =>
        [.. await connection.QueryAsync<Release>(
            $"""
            SELECT {Columns} FROM release.release r
            WHERE dataset_id = @dataset AND status = 'discovered' AND last_listed_at = (SELECT checked_at FROM release.dataset WHERE id = @dataset) ORDER BY id
            """,
            new { dataset })];

    public async Task<IReadOnlyList<Release>> InterruptedAsync(string dataset) =>
        [.. await connection.QueryAsync<Release>(
            $"""
            SELECT {Columns} FROM release.release
            WHERE dataset_id = @dataset AND status IN ('downloaded', 'parsed', 'validated', 'staged') ORDER BY id
            """,
            new { dataset })];

    /// <summary>The oldest release whose checks failed against releases that have changed since.</summary>
    public Task<Release?> FailedBeforeChangeAsync(string dataset) =>
        connection.QueryFirstOrDefaultAsync<Release>(
            $"""
            SELECT {Columns} FROM release.release r WHERE dataset_id = @dataset AND status = 'held' AND held_reason = 'validation'
              AND (SELECT max(e.id) FROM release.release_event e WHERE e.release_id = r.id) < (
                SELECT max(e.id) FROM release.release_event e JOIN release.release o ON o.id = e.release_id
                WHERE e.to_status IN ('published', 'rolled_back')
                  AND (o.dataset_id = @dataset OR o.dataset_id = ANY (SELECT unnest(depends_on) FROM release.dataset WHERE id = @dataset)))
            ORDER BY id LIMIT 1
            """,
            new { dataset });

    public Task<Release?> FindAsync(Guid id) =>
        connection.QuerySingleOrDefaultAsync<Release>($"SELECT {Columns} FROM release.release WHERE id = @id", new { id });

    public async Task<Release> GetAsync(Guid id) => await FindAsync(id) ?? throw new InvalidOperationException($"There is no release {id}.");

    /// <summary>A new revision of a release whose publisher replaced the file (ING-22).</summary>
    /// <param name="published">The date on the page now. One that did not change with the file is the old file's.</param>
    /// <param name="startsOn">The day the page says it takes effect now, for a replacing release.</param>
    public Task<Guid> AddRevisionAsync(Release release, DateOnly? published, DateOnly? startsOn, string cause = "the publisher replaced the file") =>
        connection.QuerySingleAsync<Guid>(
            """
            WITH added AS (
              INSERT INTO release.release (dataset_id, name, revision, year, month, stated_year, starts_on, replaces, publisher_date, landing_url, link, file_url, needs_license, part_of, last_listed_at)
              SELECT dataset_id, name, revision + 1, year, month, stated_year, @startsOn, replaces,
                nullif(@published, (SELECT before.publisher_date FROM release.release before
                  WHERE before.dataset_id = r.dataset_id AND before.name = r.name AND before.revision <= r.revision AND before.publisher_date IS NOT NULL
                  ORDER BY before.revision DESC LIMIT 1)),
                landing_url, link, file_url, needs_license, part_of, last_listed_at
              FROM release.release r WHERE id = @Id RETURNING id),
            recorded AS (
              INSERT INTO release.release_event (release_id, to_status, cause, actor)
              SELECT id, 'discovered', @cause, 'system' FROM added)
            SELECT id FROM added
            """,
            new { release.Id, published, startsOn, cause });

    /// <summary>
    /// Records a step. A notice that the release is held stays open until the release is settled, since it may be held again;
    /// one of critical findings, until it is kept or rolled back.
    /// </summary>
    public Task MoveAsync(Guid release, string status, string cause, string actor, NpgsqlTransaction? transaction = null) =>
        connection.ExecuteAsync(
            """
            WITH old AS (SELECT status FROM release.release WHERE id = @release),
            moved AS (UPDATE release.release SET status = @status, held_stage = NULL, held_reason = NULL, held_detail = NULL WHERE id = @release),
            resolved AS (UPDATE release.notice SET resolved_at = now()
              WHERE release_id = @release AND resolved_at IS NULL
                AND (kind = 'held' AND @status IN ('published', 'rejected', 'rolled_back') OR kind = 'findings' AND @status = 'rolled_back'))
            INSERT INTO release.release_event (release_id, from_status, to_status, cause, actor) SELECT @release, old.status, @status, @cause, @actor FROM old
            """,
            new { release, status, cause, actor },
            transaction);

    /// <summary>Holds a release and tells the Admins, once per reason (ING-14).</summary>
    public Task HoldAsync(Release release, string stage, string reason, string detail, string actor) =>
        connection.ExecuteAsync(
            """
            WITH old AS (SELECT status, held_reason, held_detail FROM release.release WHERE id = @Id),
            said AS (SELECT title || ', ' || @message AS message FROM release.dataset WHERE id = @DatasetId),
            held AS (UPDATE release.release SET status = 'held', held_stage = @stage, held_reason = @reason, held_detail = @detail WHERE id = @Id),
            resolved AS (UPDATE release.notice SET resolved_at = now() WHERE release_id = @Id AND kind = 'held' AND resolved_at IS NULL AND message <> (SELECT message FROM said)),
            told AS (INSERT INTO release.notice (kind, dataset_id, release_id, message)
              SELECT 'held', @DatasetId, @Id, said.message FROM said
              WHERE NOT EXISTS (SELECT FROM release.notice WHERE release_id = @Id AND kind = 'held' AND resolved_at IS NULL AND notice.message = said.message))
            INSERT INTO release.release_event (release_id, from_status, to_status, cause, actor)
            SELECT @Id, old.status, 'held', @reason || ': ' || @detail, @actor FROM old
            WHERE (old.status, old.held_reason, old.held_detail) IS DISTINCT FROM ('held', @reason, @detail)
            """,
            new { release.Id, release.DatasetId, stage, reason, detail, actor, message = $"{release.Name}, is held: {detail}" });

    public Task RejectAsync(Guid release, string cause, string actor) => MoveAsync(release, ReleaseStatus.Rejected, cause, actor);

    public Task MarkDuplicateAsync(Guid release, Guid original) =>
        connection.ExecuteAsync("UPDATE release.release SET duplicate_of = @original WHERE id = @release", new { release, original });

    public Task MarkReadWithAsync(Guid release, int definitionVersion) =>
        connection.ExecuteAsync("UPDATE release.release SET definition_version = @definitionVersion WHERE id = @release", new { release, definitionVersion });

    public Task<Artifact?> ArtifactAsync(Guid release) =>
        connection.QueryFirstOrDefaultAsync<Artifact>(
            """
            SELECT id AS Id, sha256 AS Sha256, filtered_sha256 AS FilteredSha256, etag AS Etag, last_modified AS LastModified, retrieved_at AS RetrievedAt,
              dental_rows AS DentalRows, filtered_dental AS FilteredDental, dental_published AS DentalPublished,
              level_one_descriptions AS LevelOneDescriptions
            FROM release.artifact WHERE release_id = @release ORDER BY id DESC LIMIT 1
            """,
            new { release });

    /// <summary>A release of the dataset under another name, for which the same file was retrieved first (ING-02).</summary>
    public Task<Release?> WithFileAsync(Release release, Artifact artifact) =>
        connection.QueryFirstOrDefaultAsync<Release>(
            $"""
            SELECT {Columns} FROM release.release r WHERE dataset_id = @DatasetId AND name <> @Name AND duplicate_of IS NULL
              AND EXISTS (SELECT FROM release.artifact a WHERE a.release_id = r.id AND a.sha256 = @Sha256 AND a.id < @artifact) ORDER BY id LIMIT 1
            """,
            new { release.DatasetId, release.Name, artifact.Sha256, artifact = artifact.Id });

    /// <summary>The record of these terms, made if there is none yet.</summary>
    public static Task<Guid> TermsIdAsync(NpgsqlConnection connection, TermsRule terms, bool needsLicense, NpgsqlTransaction? transaction = null) =>
        connection.QuerySingleAsync<Guid>(
            """
            WITH known AS (SELECT id FROM release.terms WHERE source_url = @Source AND verified_on = @VerifiedOn
              AND (may_retrieve, may_store, may_use, may_serve_file, needs_license) = (@MayRetrieve, @MayStore, @MayUse, @MayServeFile, @needsLicense) LIMIT 1),
            added AS (INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
              SELECT @Source, @VerifiedOn, 'source definition', @MayRetrieve, @MayStore, @MayUse, @MayServeFile, @needsLicense WHERE NOT EXISTS (SELECT FROM known) RETURNING id)
            SELECT id FROM known UNION ALL SELECT id FROM added
            """,
            new { terms.Source, terms.VerifiedOn, terms.MayRetrieve, terms.MayStore, terms.MayUse, terms.MayServeFile, needsLicense },
            transaction);

    /// <param name="importedName">The name of the file an Admin supplied (ING-21); it has no download address.</param>
    public async Task<Artifact> RecordArtifactAsync(Release release, DownloadedFile file, TermsRule terms, string? importedName = null)
    {
        var termsId = await TermsIdAsync(connection, terms, release.NeedsLicense);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.artifact (release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at, etag, last_modified)
            VALUES (@Id, @name, @LandingUrl, @address, @Sha256, @Length, @suppliedBy, @termsId, @retrieved, @ETag, @modified)
            ON CONFLICT (release_id, sha256) DO UPDATE SET etag = excluded.etag, last_modified = excluded.last_modified
            """,
            new
            {
                release.Id,
                name = importedName ?? file.Address.Segments[^1],
                release.LandingUrl,
                address = importedName is null ? file.Address.AbsoluteUri : null,
                suppliedBy = importedName is null ? "download" : "import",
                file.Sha256,
                file.Length,
                termsId,
                retrieved = file.RetrievedAt.UtcDateTime,
                file.ETag,
                modified = file.LastModified?.UtcDateTime,
            });
        return (await ArtifactAsync(release.Id))!;
    }

    /// <param name="dentalRows">The rows with a dental code in the file, kept or not (CPT-11).</param>
    /// <param name="dental">Whether the filtered copy keeps them.</param>
    public Task RecordFilteredAsync(Guid artifact, string sha256, int dentalRows, bool dental) =>
        connection.ExecuteAsync(
            "UPDATE release.artifact SET filtered_sha256 = @sha256, dental_rows = @dentalRows, filtered_dental = @dental WHERE id = @artifact",
            new { artifact, sha256, dentalRows, dental });

    public Task RecordLayoutDiffAsync(Guid release, LayoutDiff diff) =>
        connection.ExecuteAsync(
            "INSERT INTO release.layout_diff (release_id, diff) VALUES (@release, @json::jsonb)",
            new { release, json = JsonSerializer.Serialize(diff, JsonSerializerOptions.Web) });

    public Task RecordChecksAsync(Guid release, IEnumerable<CheckResult> results) =>
        connection.ExecuteAsync(
            "INSERT INTO release.validation_result (release_id, check_name, passed, detail, severity) VALUES (@release, @Name, @Passed, @Detail, @Severity)",
            results.Select(r => new { release, r.Name, r.Passed, r.Detail, r.Severity }));

    /// <summary>Tells the Admins that far more of a release in use changed than usual, until one dismisses it or rolls the release back (ADR 0072).</summary>
    public Task NoticeFindingsAsync(Release release, NpgsqlTransaction? transaction = null) =>
        connection.ExecuteAsync(
            """
            INSERT INTO release.notice (kind, dataset_id, release_id, message) SELECT 'findings', @DatasetId, @Id, @message
            WHERE NOT EXISTS (SELECT FROM release.notice WHERE release_id = @Id AND kind = 'findings' AND resolved_at IS NULL)
            """,
            new
            {
                release.Id,
                release.DatasetId,
                message = $"{release.Name} is in use, and far more of it changed than usual. It is not on hold: see the biggest changes on the Releases page, and roll it back only if they look wrong.",
            },
            transaction);

    /// <summary>A revision replaces the one before: the earlier revision's findings no longer wait for anyone.</summary>
    public Task ResolveEarlierFindingsAsync(Release release, NpgsqlTransaction transaction) =>
        connection.ExecuteAsync(
            """
            UPDATE release.notice SET resolved_at = now() WHERE kind = 'findings' AND resolved_at IS NULL
              AND release_id IN (SELECT id FROM release.release WHERE dataset_id = @DatasetId AND name = @Name AND revision < @Revision)
            """,
            new { release.DatasetId, release.Name, release.Revision },
            transaction);

    /// <summary>An Admin dismissed the note: its critical findings need no more attention.</summary>
    public Task ResolveFindingsAsync(Guid release) =>
        connection.ExecuteAsync(
            "UPDATE release.notice SET resolved_at = now() WHERE release_id = @release AND kind = 'findings' AND resolved_at IS NULL", new { release });

    public Task<long> LastEventAsync(Guid release) =>
        connection.QuerySingleAsync<long>("SELECT max(id) FROM release.release_event WHERE release_id = @release", new { release });

    public Task RecordAdaptationsAsync(Guid release, string mappingVersion, IEnumerable<(string Source, string? ApprovedBy, string Detail)> adaptations) =>
        connection.ExecuteAsync(
            "INSERT INTO release.adaptation (release_id, source, mapping_version, approved_by, detail) VALUES (@release, @Source, @mappingVersion, @ApprovedBy, @Detail)",
            adaptations.Select(a => new { release, a.Source, mappingVersion, a.ApprovedBy, a.Detail }));

    /// <summary>The checks the release failed the last time it was validated, and how.</summary>
    public async Task<HashSet<(string Name, string Detail)>> FailedChecksAsync(Guid release) =>
        [.. await connection.QueryAsync<(string, string)>(
            """
            SELECT check_name, detail FROM (SELECT DISTINCT ON (check_name) check_name, passed, detail FROM release.validation_result
              WHERE release_id = @release ORDER BY check_name, id DESC) latest WHERE NOT passed
            """,
            new { release })];

    /// <summary>
    /// Whether every check that failed is one that now only reports how much a release changes (ADR 0060): a version before
    /// that decision held the release for it, and nothing else holds it.
    /// </summary>
    public Task<bool> FailedOnlyReportedChecksAsync(Guid release) =>
        connection.QuerySingleAsync<bool>(
            """
            SELECT coalesce(bool_and(severity IS NULL AND check_name ~ ': (amounts|extreme amounts|rows)$'), false)
            FROM (SELECT DISTINCT ON (check_name) check_name, passed, severity FROM release.validation_result
              WHERE release_id = @release ORDER BY check_name, id DESC) latest WHERE NOT passed
            """,
            new { release });

    /// <summary>
    /// Whether an acceptance of the text stands: not withdrawn, and before any end date the license states (CPT-10). One of a
    /// text that differs only in the years of its copyright notice counts (ADR 0089).
    /// </summary>
    /// <param name="license">The license the text is of: ama, or a contractor dataset whose terms are its license (CPT-12).</param>
    public Task<bool> IsAcceptedAsync(string licenseSha256, string license = LicenseIds.Ama) =>
        connection.QuerySingleAsync<bool>(
            """
            SELECT EXISTS (SELECT FROM ops.license_acceptance WHERE release.same_terms(license, text_sha256, @licenseSha256) AND license = @license AND withdrawn_at IS NULL
              AND (ends_on IS NULL OR ends_on >= (now() AT TIME ZONE 'UTC')::date))
            """,
            new { licenseSha256, license });

    /// <summary>
    /// Whether dental rows are kept: an Admin confirmed the ADA notice Breaking B shows now, and it has not ended (CPT-11).
    /// Read from the view pricing and search read, so every part of Breaking B agrees.
    /// </summary>
    public Task<bool> KeepsDentalAsync() =>
        connection.QuerySingleAsync<bool>("SELECT enabled FROM release.dental_content");

    /// <summary>Whether an Admin confirmed the NUCC notice this version shows, for the datasets that need it (ADR 0047).</summary>
    public async Task<bool> HoldsRequiredLicenseAsync(Sources.SourceDefinition definition) =>
        definition.RequiresLicense is null || await connection.QuerySingleAsync<bool>("SELECT enabled FROM release.taxonomy_content");

    /// <summary>Marks a file archived only as published, under a license, because it could not be filtered: it is never served, and a removal deletes it.</summary>
    public Task RecordUnfilteredLicensedAsync(Guid artifact) =>
        connection.ExecuteAsync("UPDATE release.artifact SET unfiltered_licensed = true WHERE id = @artifact", new { artifact });

    /// <summary>Whether an acceptance of the AMA license holds: not withdrawn, and before any end date it states (CPT-10, CPT-12).</summary>
    public Task<bool> HoldsAmaLicenseAsync() =>
        connection.QuerySingleAsync<bool>(
            """
            SELECT EXISTS (SELECT FROM ops.license_acceptance WHERE license = 'ama' AND withdrawn_at IS NULL
              AND (ends_on IS NULL OR ends_on >= (now() AT TIME ZONE 'UTC')::date))
            """);

    /// <summary>The checksum of the license text last read at a page, for when the page cannot be read now.</summary>
    public Task<string?> LastLicenseTextAsync(string sourceUrl, string license) =>
        connection.QuerySingleOrDefaultAsync<string?>(
            "SELECT sha256 FROM release.license_text WHERE source_url = @sourceUrl AND license = @license ORDER BY last_read_at DESC LIMIT 1",
            new { sourceUrl, license });

    /// <summary>Whether Level I rows are kept: with CPT codes from CMS files (CPT-02) and with CPT codes from CMS files and your own AMA file, where pricing still uses CMS files (CPT-03); otherwise they are dropped (CPT-09).</summary>
    public Task<bool> KeepsLevelOneAsync() =>
        connection.QuerySingleAsync<bool>("SELECT EXISTS (SELECT FROM ops.setting WHERE key = 'cpt' AND value->>'mode' IN ('download', 'upload'))");

    /// <summary>The licenses whose text has been read at least once.</summary>
    public async Task<IReadOnlySet<string>> LicensesReadAsync() =>
        (await connection.QueryAsync<string>("SELECT DISTINCT license FROM release.license_text")).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Keeps a license page's text verbatim, once per version, with the license it is of. A new version under which an
    /// acceptance goes on, since only the years of its copyright notice changed, is noted in the audit log (ADR 0089).
    /// </summary>
    public async Task RecordLicenseTextAsync(string sha256, string sourceUrl, string body, string license = LicenseIds.Ama)
    {
        var added = await connection.QuerySingleAsync<bool>(
            """
            INSERT INTO release.license_text (sha256, source_url, body, license) VALUES (@sha256, @sourceUrl, @body, @license)
            ON CONFLICT (sha256, license) DO UPDATE SET last_read_at = now() RETURNING xmax = 0
            """,
            new { sha256, sourceUrl, body, license });
        if (added)
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO ops.audit_entry (actor, action, subject, old_value, new_value)
                  SELECT 'system', 'keep license acceptance: only the copyright year changed', license, jsonb_build_object('license', text_sha256), jsonb_build_object('license', @sha256)
                  FROM ops.license_acceptance WHERE license = @license AND withdrawn_at IS NULL AND text_sha256 <> @sha256 AND release.same_terms(license, text_sha256, @sha256)
                  ORDER BY accepted_at DESC LIMIT 1
                """,
                new { sha256, license });
        }
    }

    /// <summary>Tells the Admins that a dataset's pages cannot be used, until they can be again.</summary>
    public Task NoticePageAsync(string dataset, string? problem) =>
        connection.ExecuteAsync(
            """
            UPDATE release.notice SET resolved_at = now()
              WHERE dataset_id = @dataset AND kind = 'landing_page' AND resolved_at IS NULL AND message IS DISTINCT FROM @problem;
            INSERT INTO release.notice (kind, dataset_id, message) SELECT 'landing_page', @dataset, @problem
              WHERE @problem IS NOT NULL AND NOT EXISTS (
                SELECT FROM release.notice WHERE dataset_id = @dataset AND kind = 'landing_page' AND resolved_at IS NULL);
            """,
            new { dataset, problem });
}
