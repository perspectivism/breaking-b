using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using BreakingB.Admin;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using BreakingB.Ingestion.Storage;

namespace BreakingB.Ingestion.Releases;

/// <summary>A file just downloaded, or supplied by an Admin (ING-21), not yet archived.</summary>
/// <param name="ImportedName">The name of the file an Admin supplied; null for a download.</param>
/// <param name="Again">Why the same file was retrieved again, when it was.</param>
internal sealed record Fetched(DownloadedFile File, Stream Content, string? ImportedName = null, string? Again = null) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

/// <summary>
/// Takes one release through its lifecycle (ING-06). Whatever goes wrong with the release holds it,
/// and the releases in use keep serving. The caller has the dataset's lock; without the connection
/// that keeps it, the release stays where it is and the next check resumes it.
/// </summary>
internal sealed class Pipeline(Downloader downloader, FileArchive archive)
{
    /// <summary>What went wrong that nothing here accounts for, for the caller to report.</summary>
    public List<Exception> Unexpected { get; } = [];

    /// <summary>Loads a release from where it stands: its archived file if there is one, else the publisher's.</summary>
    /// <param name="approval">Overrules the wait for approval, and checks that fail again just as the Admin saw.</param>
    /// <param name="fetched">The file, when the caller has just downloaded it.</param>
    public async Task<Release> LoadAsync(
        ReleaseStore store,
        ActiveDefinition active,
        DatasetSettings settings,
        Release release,
        string actor,
        CancellationToken cancellationToken,
        Approval? approval = null,
        Fetched? fetched = null)
    {
        var run = new Run(store, active, settings, release, actor, approval);
        try
        {
            await LoadAsync(run, fetched, cancellationToken);
        }
        catch (HoldException e)
        {
            await store.HoldAsync(run.Release, e.Stage, e.Reason, e.Message, actor);
        }
        catch (DownloadException e)
        {
            await store.HoldAsync(run.Release, run.Stage, HeldReason.File, e.Message, actor);
        }
        catch (ContentException e)
        {
            await store.HoldAsync(run.Release, run.Stage, HeldReason.File, e.Message, actor);
        }
        catch (LayoutException e)
        {
            await store.RecordLayoutDiffAsync(release.Id, e.Diff);
            await store.HoldAsync(run.Release, run.Stage, HeldReason.Layout, e.Message, actor);
        }
        catch (Exception e) when (DatasetLock.IsPossibleOn(store.Connection) && (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            // Whatever it is, it must not stop the other releases. Its message may quote licensed content. The network's and the
            // database's failures have types of their own, so one of these is the disk's.
            await store.HoldAsync(run.Release, run.Stage, HeldReason.Error, e is StorageException or IOException or UnauthorizedAccessException
                ? "Its file could not be saved: the disk is full, or Breaking B may not write to it. Make room or fix the folder's permissions. Breaking B tries again at the next check."
                : $"It could not be loaded ({e.GetType().Name}).", actor);
            Unexpected.Add(e);
        }

        return await store.GetAsync(release.Id);
    }

    /// <summary>
    /// The file if it is not the one last retrieved (ING-22), else null; or the same file again when the day a published
    /// replacing release takes effect, <paramref name="startsOn"/> as its page states it now, is not the day it was loaded
    /// with (ADR 0048), so the day is part of what CMS published.
    /// </summary>
    public async Task<Fetched?> FetchIfReplacedAsync(
        ReleaseStore store, SourceDefinition definition, Release release, Artifact artifact, CancellationToken cancellationToken, DateOnly? startsOn = null)
    {
        var licensed = await EnsurePermittedAsync(store, definition, release, fetching: true, cancellationToken);

        // A file kept without its Level I rows is retrieved again once a license covers them (CPT-04). A published one is
        // also retrieved again when its dental rows, or rows not yet counted in a file that has codes, are published
        // otherwise than the ADA license now says (CPT-11), when it was read before Breaking B read descriptions of Level I
        // codes from it (CPT-02), when its definition now reads more of it, and when its archived copy was removed with them. A held
        // release is left for its Admin: loading it again would take away what they are deciding on.
        var published = release.Status == ReleaseStatus.Published;
        var hasCodes = definition.Files.Any(f => f.Fields.Values.Any(v => v.Type == FieldType.Code));
        var again = licensed && artifact.FilteredSha256 is not null && !archive.Has(artifact.Sha256) ? "a license now covers its Level I rows"
            : published && hasCodes && (artifact.DentalRows ?? 1) > 0 && await store.KeepsDentalAsync() != artifact.DentalPublished ? "the ADA license changed what it keeps"
            : published && licensed && !artifact.LevelOneDescriptions && definition.Files.Any(f => f.Only == RowSet.LevelOne) ? "it was read without its descriptions of CPT codes"
            : published && release.DefinitionVersion < definition.ReadAgainBelow ? "Breaking B now reads more of it"
            : published && !archive.Has(artifact.ArchivedSha256) ? "its archived copy was removed"
            : published && release.Replaces > 0 && startsOn is { } day && day != release.StartsOn
                ? string.Create(CultureInfo.InvariantCulture, $"its page now says it takes effect on {day:yyyy-MM-dd}")
            : null;
        var refill = again is not null;
        var content = Temporary();
        DownloadedFile? file = null;
        try
        {
            file = await downloader.DownloadIfChangedAsync(
                new Uri(release.FileUrl!), Expected(definition), content, refill ? null : artifact.Etag, refill ? null : artifact.LastModified, cancellationToken);
            return file is null || (file.Sha256 == artifact.Sha256 && !refill) ? null : new Fetched(file, content, Again: again);
        }
        finally
        {
            if (file is null || (file.Sha256 == artifact.Sha256 && !refill))
            {
                await content.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Reads a held release's archived file with a definition that waits for an Admin, and runs every check, changing nothing
    /// (ING-17, ADM-05): the Admin sees whether it fixes the release before approving it. Level I rows are left out, as without a license.
    /// </summary>
    public async Task<(bool Passed, string Detail)> TrialAsync(
        ReleaseStore store, ActiveDefinition trial, DatasetSettings settings, Release release, CancellationToken cancellationToken)
    {
        var artifact = await store.ArtifactAsync(release.Id);
        if (artifact is null || !archive.Has(artifact.ArchivedSha256))
        {
            return (false, "The release has no archived file to try it on.");
        }

        var run = new Run(store, trial, settings, release, "system", null);
        var loaded = new List<StagingTable>();
        try
        {
            using var source = Source(trial.Definition, release, archive.Open(artifact.ArchivedSha256));
            var (opened, dates) = Open(run, source, keepLevelOne: false, trial.Definition.Terms.LevelOne != LevelOneContent.Absent);
            opened.ForEach(o => o.File.CheckYear(dates));
            foreach (var (mapping, file) in opened)
            {
                var table = await StagingTable.CreateAsync(store.Connection, LoadTarget.Find(mapping.Table), release.Id);
                loaded.Add(table);
                if (await table.CopyAsync(file, artifact.Id, dates, cancellationToken) == 0 && !table.Target.IsShortList)
                {
                    return (false, $"{file.Member} has no rows.");
                }
            }

            var checks = await Validation.RunAsync(store.Connection, trial.Definition.Dataset, release.Id, loaded, dates, settings.Bounds!);
            return checks.Where(c => !c.Passed).ToList() is { Count: > 0 } failed
                ? (false, "Checks failed: " + string.Join(" ", failed.Select(f => $"{f.Name}: {f.Detail}")))
                : (true, $"The layout matches and all {checks.Count} checks pass.");
        }
        catch (Exception e) when (e is LayoutException or ContentException or HoldException)
        {
            return (false, e.Message);
        }
        finally
        {
            foreach (var table in loaded)
            {
                await table.DropAsync();
            }
        }
    }

    private static ExpectedFile Expected(SourceDefinition definition) =>
        new(
            definition.Download.Format switch
            {
                DownloadFormat.Text => FileFormat.Text,
                DownloadFormat.Page => FileFormat.Html,
                DownloadFormat.Pdf => FileFormat.Pdf,
                _ => FileFormat.Zip,
            },
            definition.Download.MinimumBytes,
            definition.Download.MaximumBytes);

    /// <summary>The release's file; one published as itself, not in a ZIP file, is read by the name in its address, or as the ZIP file an Admin supplied.</summary>
    private static SourceArchive Source(SourceDefinition definition, Release release, Stream content) =>
        new(content, plainName: definition.Download.Format != DownloadFormat.Zip && release.FileUrl is { } file
            ? Uri.UnescapeDataString(new Uri(file).Segments[^1])
            : null);

    public static FileStream Temporary() =>
        new(Path.Combine(Path.GetTempPath(), $"breaking-b-{Guid.NewGuid():N}"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);

    private async Task LoadAsync(Run run, Fetched? fetched, CancellationToken cancellationToken)
    {
        var (store, definition) = (run.Store, run.Active.Definition);
        var artifact = await store.ArtifactAsync(run.Release.Id);
        var fetching = fetched is null && (artifact is null || !archive.Has(artifact.ArchivedSha256));
        // A file an Admin supplied is used only under terms read again now, as a download is (ING-20, ING-21).
        var licensed = await EnsurePermittedAsync(store, definition, run.Release, fetching, cancellationToken, readTerms: fetched?.ImportedName is not null);
        // Only the original holds Level I rows: read again from the copy without them, the file is read as without a license.
        licensed = licensed && (fetching || fetched is not null || archive.Has(artifact!.Sha256));
        var keepDental = await store.KeepsDentalAsync();
        if (fetching)
        {
            (fetched, run.Release) = await FetchAsync(run, cancellationToken);
        }

        await using (fetched)
        {
            artifact = fetched is null ? artifact! : await store.RecordArtifactAsync(run.Release, fetched.File, definition.Terms, fetched.ImportedName);

            // Also when reading again: the run that retrieved the file may have stopped before this.
            if (await store.WithFileAsync(run.Release, artifact) is { } original)
            {
                await store.MarkDuplicateAsync(run.Release.Id, original.Id);
                await store.RejectAsync(run.Release.Id, $"the same file as {original.Name}", "system");
                return;
            }

            await run.ReachAsync(
                ReleaseStatus.Downloaded,
                fetched is null ? "read again from the archive" : fetched.ImportedName is null ? $"downloaded {artifact.Sha256}" : $"imported {artifact.Sha256}");
            await store.MarkReadWithAsync(run.Release.Id, definition.Version);
            if (fetched is not null)
            {
                await ArchiveAsync(run, artifact, fetched, licensed, keepDental, cancellationToken);
                artifact = (await store.ArtifactAsync(run.Release.Id))!;
            }
        }

        await PublishAsync(run, artifact, licensed, keepDental, cancellationToken);
    }

    private async Task PublishAsync(Run run, Artifact artifact, bool licensed, bool keepDental, CancellationToken cancellationToken)
    {
        var (store, definition, id) = (run.Store, run.Active.Definition, run.Release.Id);
        // A license lets the original be read while it is archived; otherwise the filtered copy is (CPT-09). Dental rows
        // are read under the ADA license from the original, or from a filtered copy written under it (CPT-11).
        var original = licensed && archive.Has(artifact.Sha256);
        using var source = Source(definition, run.Release, archive.Open(original ? artifact.Sha256 : artifact.ArchivedSha256));
        var mayHoldLevelOne = definition.Terms.LevelOne != LevelOneContent.Absent;
        keepDental = keepDental && (original || artifact.FilteredSha256 is null || artifact.FilteredDental);
        var (opened, dates) = Open(run, source, licensed, mayHoldLevelOne, keepDental);
        opened.ForEach(o => o.File.CheckYear(dates));

        var loaded = new List<(StagingTable Table, MappedFile File)>();
        try
        {
            foreach (var (mapping, file) in opened)
            {
                var table = await StagingTable.CreateAsync(store.Connection, LoadTarget.Find(mapping.Table), id);
                loaded.Add((table, file));
                if (await table.CopyAsync(file, artifact.Id, dates, cancellationToken) == 0 && !table.Target.IsShortList)
                {
                    // A file of Level I rows only, such as the anesthesia base units, is of use only under a license.
                    throw new ContentException(mayHoldLevelOne && !licensed
                        ? $"{file.Member} has no rows that are kept without a license: each is a CPT code. It is read again once a license covers it."
                        : $"{file.Member} has no rows.");
                }
            }

            await run.ReachAsync(ReleaseStatus.Parsed, "read");
            var approved = run.Approval?.Sha256 == artifact.Sha256;
            var overruled = approved ? await store.FailedChecksAsync(id) : [];
            var checks = await Validation.RunAsync(store.Connection, definition.Dataset, id, [.. loaded.Select(l => l.Table)], dates, run.Settings.Bounds!);
            await store.RecordChecksAsync(id, checks);
            foreach (var check in checks.Where(c => !c.Passed))
            {
                IngestionMetrics.Failed(definition.Dataset, check.Name);
            }

            foreach (var finding in checks.Where(c => c.Severity is Findings.Critical or Findings.Warning))
            {
                IngestionMetrics.Found(definition.Dataset, finding.Name, finding.Severity!);
            }

            if (checks.Where(c => !c.Passed && !overruled.Contains((c.Name, c.Detail))).ToList() is { Count: > 0 } failed)
            {
                throw new HoldException(ReleaseStatus.Validated, HeldReason.Validation, string.Join(" ", failed.Select(f => $"{f.Name}: {f.Detail}")));
            }

            await run.ReachAsync(ReleaseStatus.Validated, "every check passed or overruled");
            foreach (var (table, _) in loaded)
            {
                await table.IndexAsync();
            }

            await run.ReachAsync(ReleaseStatus.Staged, "indexed");
            // An Admin who approves has seen the critical findings, so approving is their decision and asks no second one.
            var critical = checks.Where(c => c.Severity == Findings.Critical).ToList();
            if (!approved && run.Settings.AutoPublish == false)
            {
                throw new HoldException(ReleaseStatus.Staged, HeldReason.Approval, critical.Count == 0
                    ? "Every check passed. Publication waits for approval."
                    : $"Every check passed, with critical findings: {string.Join(" ", critical.Select(c => $"{c.Name}: {c.Detail}"))} Publication waits for approval; approving keeps them.");
            }

            await RecordAdaptationsAsync(run, [.. loaded.Select(l => l.File)]);
            // The file's dental rows are counted whenever the original was read; a filtered copy may lack some, such as
            // those with a Level I modifier, so its count stands as written.
            var counted = original || artifact.FilteredSha256 is null;
            await Publisher.PublishAsync(
                store, run.Release, artifact, loaded, dates, run.Actor,
                new LicensedContent(
                    original && mayHoldLevelOne, keepDental, original && definition.Terms.License ? definition.Dataset : null,
                    counted ? loaded.Select(l => l.File.DentalRows).DefaultIfEmpty().Max() : null, definition.RequiresLicense is not null),
                approved ? [] : critical);
        }
        finally
        {
            foreach (var (table, _) in loaded)
            {
                await table.DropAsync();
            }
        }
    }

    /// <summary>Whether a license covers the file; holds the release when its terms do not let it be used (ING-20, ING-21).</summary>
    /// <param name="readTerms">Read the terms page even when nothing is fetched: the file was supplied.</param>
    private async Task<bool> EnsurePermittedAsync(
        ReleaseStore store, SourceDefinition definition, Release release, bool fetching, CancellationToken cancellationToken, bool readTerms = false)
    {
        if (!definition.Terms.Permits)
        {
            throw new HoldException(ReleaseStatus.Discovered, HeldReason.Terms, "The source's terms have not been verified.");
        }

        if (!await store.HoldsRequiredLicenseAsync(definition))
        {
            throw new HoldException(ReleaseStatus.Discovered, HeldReason.License, "An Admin has not accepted its license on the Licenses page.");
        }

        if (fetching && release.FileUrl is null)
        {
            throw new HoldException(ReleaseStatus.Discovered, HeldReason.Link, $"The link has an unknown form: {release.Link}");
        }

        // A dataset's files come from the site it is published on, never another official one (ING-02).
        if (fetching && !SourceLocations.OwnSite(definition, new Uri(release.FileUrl!)))
        {
            throw new HoldException(ReleaseStatus.Discovered, HeldReason.Link, $"The file is not on the site {definition.Title} is published on: {release.FileUrl}");
        }

        string? terms = null;
        if (fetching || readTerms)
        {
            // Terms an Admin accepts are kept word for word, so only the part that holds them will do.
            terms = await ReadTermsAsync(definition.Terms.Source, HeldReason.Terms, cancellationToken, definition.Terms.Part, definition.Terms.License ? null : definition.Terms.Quote);
            if (!PageText.States(terms, definition.Terms.Quote))
            {
                throw new HoldException(ReleaseStatus.Discovered, HeldReason.Terms, NotStated(definition.Terms.Source));
            }

            // Terms that are a license are kept as read, for an Admin to accept on the license checklist (CPT-12).
            if (definition.Terms.License)
            {
                await store.RecordLicenseTextAsync(PageText.Sha256(terms), definition.Terms.Source, terms, definition.Dataset);
            }
        }

        if (!release.NeedsLicense)
        {
            if (!definition.Terms.License)
            {
                return await CoveredAsync(store, definition, release, cancellationToken);
            }

            // A contractor's terms are accepted before its files are used at all (ADR 0050), and cover their Level I rows
            // only beside a held AMA license (CPT-12).
            if (!await TermsAcceptedAsync(store, definition, terms, cancellationToken))
            {
                throw new HoldException(ReleaseStatus.Discovered, HeldReason.License, "An Admin has not accepted the contractor's terms on the Licenses page.");
            }

            return await store.KeepsLevelOneAsync() && await store.HoldsAmaLicenseAsync();
        }

        // A direct link does not establish permission: where the terms say a license is needed, the license page CMS
        // shows for the file's path is the one to accept.
        var page = Discovery.LooksLikeLicensePage(new Uri(release.Link)) ? release.Link
            : release.FileUrl is { } file && LicensePageLink.For(definition.LicensePages[0], new Uri(file)) is { } shown ? shown.AbsoluteUri
            : throw new HoldException(ReleaseStatus.Discovered, HeldReason.Link, $"No license page has a form for {release.Link}.");

        // The text is kept so an Admin reads exactly what they accept (CPT-04); one acceptance releases every file showing it.
        // A license of the dataset's own is kept and accepted under the dataset's id (ING-21).
        var license = await ReadTermsAsync(page, HeldReason.License, cancellationToken);
        var sha256 = PageText.Sha256(license);
        var id = definition.Terms.OwnLicense ? definition.Dataset : LicenseIds.Ama;
        await store.RecordLicenseTextAsync(sha256, page, license, id);
        return await store.IsAcceptedAsync(sha256, id)
            ? await store.KeepsLevelOneAsync()
            : throw new HoldException(ReleaseStatus.Discovered, HeldReason.License, "An Admin has not accepted its license.");
    }

    /// <summary>
    /// Whether a license covers the Level I rows of a file that is used without one (CPT-02, CPT-04): CMS links the file
    /// directly, and its definition names the license page CMS shows for the file's path. The rows are kept only while
    /// Level I content is kept and an Admin has accepted that page's text; otherwise, or when the page cannot be read,
    /// they are dropped as without a license, and a later check loads the file again once they are covered. A file whose
    /// publisher shows no license page for it needs the AMA license accepted for CMS's other files (ADR 0073).
    /// </summary>
    private async Task<bool> CoveredAsync(ReleaseStore store, SourceDefinition definition, Release release, CancellationToken cancellationToken)
    {
        if (definition.Terms.AmaLicense)
        {
            return await store.KeepsLevelOneAsync() && await store.HoldsAmaLicenseAsync();
        }

        if (definition.LicensePages.Count == 0 || definition.Terms.LevelOne == LevelOneContent.Absent || release.FileUrl is not { } file
            || LicensePageLink.For(definition.LicensePages[0], new Uri(file)) is not { } page || !await store.KeepsLevelOneAsync())
        {
            return false;
        }

        string license;
        try
        {
            license = await ReadTermsAsync(page.AbsoluteUri, HeldReason.License, cancellationToken);
        }
        catch (HoldException)
        {
            // The text last read at the page stands while it is down, so a file read again from the archive keeps its rows.
            return await store.LastLicenseTextAsync(page.AbsoluteUri, LicenseIds.Ama) is { } last && await store.IsAcceptedAsync(last);
        }

        var sha256 = PageText.Sha256(license);
        await store.RecordLicenseTextAsync(sha256, page.AbsoluteUri, license);
        return await store.IsAcceptedAsync(sha256);
    }

    /// <summary>
    /// Whether an Admin has accepted a contractor's terms (CPT-12, ADR 0050) as the page shows them now, or, when the page
    /// cannot be read, as it showed them last.
    /// </summary>
    private async Task<bool> TermsAcceptedAsync(ReleaseStore store, SourceDefinition definition, string? terms, CancellationToken cancellationToken)
    {
        if (terms is null)
        {
            try
            {
                terms = await ReadTermsAsync(definition.Terms.Source, HeldReason.Terms, cancellationToken, definition.Terms.Part);
            }
            catch (HoldException)
            {
                // Read again from the archive while the page is down: the text last read stands, so the rows are not dropped.
                return await store.LastLicenseTextAsync(definition.Terms.Source, definition.Dataset) is { } last
                    && await store.IsAcceptedAsync(last, definition.Dataset);
            }

            if (!PageText.States(terms, definition.Terms.Quote))
            {
                return false;
            }
        }

        var sha256 = PageText.Sha256(terms);
        await store.RecordLicenseTextAsync(sha256, definition.Terms.Source, terms, definition.Dataset);
        return await store.IsAcceptedAsync(sha256, definition.Dataset);
    }

    /// <summary>
    /// Reads and keeps the text of a dataset's license, from its terms or from the license page CMS shows for one of its
    /// files, without downloading the file. False when no page answers.
    /// </summary>
    public async Task<bool> ReadLicenseAsync(ReleaseStore store, SourceDefinition definition, CancellationToken cancellationToken)
    {
        try
        {
            if (definition.Terms.License)
            {
                var terms = await ReadTermsAsync(definition.Terms.Source, HeldReason.Terms, cancellationToken, definition.Terms.Part);
                await store.RecordLicenseTextAsync(PageText.Sha256(terms), definition.Terms.Source, terms, definition.Dataset);
                return true;
            }

            var page = (await Listing.ReadAsync(downloader, definition, cancellationToken))
                .Select(r => Discovery.LooksLikeLicensePage(r.Link) ? r.Link : r.File is { } file ? LicensePageLink.For(definition.LicensePages[0], file) : null)
                .FirstOrDefault(p => p is not null);
            if (page is null)
            {
                return false;
            }

            var text = await ReadTermsAsync(page.AbsoluteUri, HeldReason.License, cancellationToken);
            await store.RecordLicenseTextAsync(PageText.Sha256(text), page.AbsoluteUri, text, definition.Terms.OwnLicense ? definition.Dataset : LicenseIds.Ama);
            return true;
        }
        catch (Exception e) when (e is DownloadException or HoldException)
        {
            return false;
        }
    }

    private static string NotStated(string address) => $"The publisher's terms of use, {address}, no longer state the permission this version relies on.";

    /// <param name="quote">The words relied on, which count wherever the page has them; null where its main part is kept as read.</param>
    private async Task<string> ReadTermsAsync(string address, string reason, CancellationToken cancellationToken, string part = "main", string? quote = null)
    {
        try
        {
            var page = await downloader.ReadPageAsync(new Uri(address), cancellationToken);
            return (quote is null ? PageText.Main(page, part) : PageText.Stating(page, part, quote))
                ?? throw new HoldException(ReleaseStatus.Discovered, reason, quote is null ? $"The page {address} has a layout this version does not read." : NotStated(address));
        }
        catch (DownloadException e)
        {
            throw new HoldException(ReleaseStatus.Discovered, reason, $"The terms cannot be read. {e.Message}");
        }
    }

    private async Task<(Fetched, Release)> FetchAsync(Run run, CancellationToken cancellationToken)
    {
        var release = run.Release;
        try
        {
            return (await FetchAsync(run.Active.Definition, release, cancellationToken), release);
        }
        catch (DownloadException e) when (e.Failure == DownloadFailure.Gone)
        {
            // The publisher may have moved the file since the page was read.
            var now = (await Listing.ReadAsync(downloader, run.Active.Definition, cancellationToken)).FirstOrDefault(l => l.Name == release.Name);
            if (now?.File is null || now.File.AbsoluteUri == release.FileUrl)
            {
                throw;
            }

            await run.Store.RecordListedAsync(release.DatasetId, now, DateTimeOffset.UtcNow);
            release = await run.Store.GetAsync(release.Id);
            await EnsurePermittedAsync(run.Store, run.Active.Definition, release, fetching: true, cancellationToken);
            return (await FetchAsync(run.Active.Definition, release, cancellationToken), release);
        }
    }

    private async Task<Fetched> FetchAsync(SourceDefinition definition, Release release, CancellationToken cancellationToken)
    {
        var content = Temporary();
        try
        {
            return new Fetched(await downloader.DownloadAsync(new Uri(release.FileUrl!), Expected(definition), content, cancellationToken), content);
        }
        catch
        {
            await content.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Archives the file without Level I rows (CPT-09), and also the original when a license covers it, so removing CPT
    /// content (CPT-06) deletes the original and keeps the filtered copy.
    /// </summary>
    private async Task ArchiveAsync(Run run, Artifact artifact, Fetched fetched, bool licensed, bool keepDental, CancellationToken cancellationToken)
    {
        fetched.Content.Position = 0;
        if (licensed || run.Active.Definition.Terms.LevelOne == LevelOneContent.Absent)
        {
            await archive.SaveAsync(artifact.Sha256, fetched.Content, cancellationToken);
        }

        if (run.Active.Definition.Terms.LevelOne == LevelOneContent.Absent)
        {
            return;
        }

        if (!licensed)
        {
            await SaveFilteredAsync(run, artifact, fetched, keepDental, cancellationToken);
            return;
        }

        try
        {
            fetched.Content.Position = 0;
            await SaveFilteredAsync(run, artifact, fetched, keepDental, cancellationToken);
        }
        catch (ContentException)
        {
            // The license covers the file as it is. Without a filtered copy its original is never served, and a removal deletes it.
            await run.Store.RecordUnfilteredLicensedAsync(artifact.Id);
        }
    }

    /// <param name="keepDental">Whether the copy keeps the rows with a dental code, as it does under the ADA license (CPT-11).</param>
    private async Task SaveFilteredAsync(Run run, Artifact artifact, Fetched fetched, bool keepDental, CancellationToken cancellationToken)
    {
        var dentalRows = 0;
        await using var filtered = Temporary();
        using (var source = Source(run.Active.Definition, run.Release, fetched.Content))
        using (var zip = new ZipArchive(filtered, ZipArchiveMode.Create, leaveOpen: true))
        {
            // Read through first: nothing is archived of a file with a row that cannot be told apart, or without a file it should have.
            var files = Open(run, source, keepLevelOne: false, mayHoldLevelOne: true, keepDental).Files.Select(f => f.File).ToList();
            files.ForEach(f => _ = f.Read().Count());
            dentalRows = files.Select(f => f.DentalRows).DefaultIfEmpty().Max();
            foreach (var same in files.GroupBy(f => f.Member))
            {
                await using var member = await EntryAsync(zip, same.Key, cancellationToken);
                MappedFile.WriteFiltered([.. same], member);
            }

            foreach (var layout in files.Select(f => f.PublishedLayout).OfType<(string Member, IReadOnlyList<string> Lines)>().GroupBy(l => l.Member, l => l.Lines))
            {
                await using var member = new StreamWriter(await EntryAsync(zip, layout.Key, cancellationToken));
                await member.WriteAsync(string.Join('\n', layout.SelectMany(l => l).Distinct()));
            }
        }

        filtered.Position = 0;
        var sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(filtered, cancellationToken));
        filtered.Position = 0;
        await archive.SaveAsync(sha256, filtered, cancellationToken);
        await run.Store.RecordFilteredAsync(artifact.Id, sha256, dentalRows, keepDental);
    }

    /// <summary>Opens the files, without those an older release may lack, and finds the dates they are for.</summary>
    private static (List<(FileMapping Mapping, MappedFile File)> Files, DateSpan Dates) Open(
        Run run, SourceArchive source, bool keepLevelOne, bool mayHoldLevelOne, bool keepDental = false)
    {
        // Of the mappings for one file of a table, the one for the release's period reads it. A workbook read only under a
        // license is a second copy where the plain file is there too, as in CMS's 2026 rule addenda and the first of 2027's, and
        // is left alone.
        var period = new DateOnly(run.Release.Year, run.Release.Month ?? 1, 1);
        var mappings = run.Active.Definition.Files.Where(m => !m.LicensedOnly
                || (keepLevelOne && m.Holds(period) && !run.Active.Definition.Files.Any(o => o.Table == m.Table && !o.LicensedOnly && source.Has(o.Member))))
            .Where(m => m.Holds(period) || !run.Active.Definition.Files.Any(o => o != m && (o.Table, o.Member) == (m.Table, m.Member))).ToList();
        var files = mappings.Where(m => (m.AbsentBefore is null && m.AbsentFrom is null && !m.Optional) || source.Has(m.Member))
            .Select(m => (Mapping: m, File: new MappedFile(source, m, keepLevelOne, mayHoldLevelOne, keepDental))).ToList();
        if (files.GroupBy(f => f.Mapping.Table).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new ContentException($"Two files fill {twice.Key}.");
        }

        var link = new LinkDates(run.Release.Year, run.Release.Month, run.Release.StatedYear);
        if (files.Select(f => f.File.ServiceDates(link)).OfType<DateSpan>().Distinct().ToList() is not [var dates])
        {
            throw new ContentException("The files do not agree on their dates.");
        }

        // A replacing release whose page says it takes effect within its period, as CMS's RVU24AR did on March 9, 2024, covers
        // it from that day; the release it replaces keeps the days before. Without that day, the days it replaces are unknown.
        if (run.Release.Replaces > 0 && run.Active.Definition.Links.StartsOn is not null && run.Release.StartsOn is null)
        {
            throw new ContentException("It replaces a release for the same period, but its page states no day it takes effect that Breaking B can read.");
        }

        if (run.Release.StartsOn is { } starts && starts != dates.From)
        {
            dates = starts > dates.From && starts < dates.Until
                ? dates with { From = starts }
                : throw new ContentException(string.Create(CultureInfo.InvariantCulture, $"Its page says it takes effect on {starts:yyyy-MM-dd}, outside {dates.From:yyyy-MM-dd} up to {dates.Until:yyyy-MM-dd}."));
        }

        // A file that comes and goes with the dates must be there for the dates it is for.
        return mappings.FirstOrDefault(m => !m.Optional && m.Holds(dates.From)
            && files.All(f => f.Mapping != m)) is { } absent
            ? throw new ContentException($"The archive has no file named like {absent.Member}.")
            : (files, dates);
    }

    private static Task<Stream> EntryAsync(ZipArchive zip, string name, CancellationToken cancellationToken)
    {
        var entry = zip.CreateEntry(name);

        // A constant time gives the same file the same checksum.
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        return entry.OpenAsync(cancellationToken);
    }

    private static async Task RecordAdaptationsAsync(Run run, IReadOnlyList<MappedFile> files)
    {
        var definition = run.Active.Definition;
        var aliases = files.SelectMany(f => f.Positions).Where(p => p.ByAlias).Select(p => $"{p.Field} as \"{p.PublishedName}\"").ToList();
        var adaptations = new List<(string Source, string? ApprovedBy, string Detail)>();
        if (aliases.Count > 0)
        {
            adaptations.Add(("alias", null, string.Join(", ", aliases)));
        }

        if (run.Active.Origin is { } origin)
        {
            adaptations.Add((origin, run.Active.ApprovedBy, run.Active.OriginDetail!));
        }

        await run.Store.RecordAdaptationsAsync(run.Release.Id, $"{definition.Dataset} {definition.Version}", adaptations);
    }

    private sealed class Run(ReleaseStore store, ActiveDefinition active, DatasetSettings settings, Release release, string actor, Approval? approval)
    {
        private static readonly string[] Stages =
            [ReleaseStatus.Discovered, ReleaseStatus.Downloaded, ReleaseStatus.Parsed, ReleaseStatus.Validated, ReleaseStatus.Staged];

        private int _reached;

        public ReleaseStore Store => store;

        public ActiveDefinition Active => active;

        public DatasetSettings Settings => settings;

        public string Actor => actor;

        public Approval? Approval => approval;

        public Release Release { get; set; } = release;

        /// <summary>The stage being worked on: the one to return to after a fix.</summary>
        public string Stage => Stages[Math.Min(_reached + (_reached > 0 ? 1 : 0), Stages.Length - 1)];

        public Task ReachAsync(string status, string cause)
        {
            _reached = Array.IndexOf(Stages, status);
            return store.MoveAsync(Release.Id, status, cause, actor);
        }
    }
}
