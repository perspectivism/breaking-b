using BreakingB.Admin;
using BreakingB.Ingestion.Documents;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Sources;
using BreakingB.Ingestion.Storage;
using Npgsql;

namespace BreakingB.Ingestion.Releases;

/// <summary>The scheduled check, the queue of people's requests, and reprocessing (ING-07, ING-10, ING-23).</summary>
public sealed class Ingestor(NpgsqlDataSource database, Downloader downloader, FileArchive archive, TimeProvider time)
{
    private const string System = "system";
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(10);

    private readonly Pipeline _pipeline = new(downloader, archive);

    /// <summary>Everything there is to do, requests first: someone is waiting for them. A failure in one part does not stop the others.</summary>
    public async Task RunAllAsync(Downloader packs, Version application, CancellationToken cancellationToken)
    {
        var failures = new List<Exception>();
        Func<Task>[] parts =
        [
            () => RunCommandsAsync(cancellationToken),
            () => CheckMappingPackAsync(packs, application, cancellationToken),
            () => CheckAsync(cancellationToken),
            () => CheckDocumentsAsync(DocumentList.BuiltIn, cancellationToken),
        ];
        foreach (var part in parts)
        {
            try
            {
                await part();
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                failures.Add(e);
            }
        }

        Report(failures);
    }

    /// <summary>Checks every dataset that is due. A failure in one does not stop the others.</summary>
    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        IngestionSettings settings;
        IReadOnlyList<ActiveDefinition> definitions;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
            definitions = await DefinitionStore.ActiveAsync(connection);
        }

        var failures = new List<Exception>();

        // What other datasets are checked against comes first.
        foreach (var active in definitions.OrderByDescending(a => definitions.Any(d => d.Definition.DependsOn.Contains(a.Definition.Dataset))))
        {
            try
            {
                // One each: what happens to a connection ends with its dataset.
                await using var connection = await database.OpenConnectionAsync(cancellationToken);
                await CheckAsync(new ReleaseStore(connection), active, settings, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                failures.Add(new InvalidOperationException($"Checking {active.Definition.Dataset} failed.", e));
            }
        }

        Report(failures);
    }

    /// <summary>Checks the documents that answers can cite (DOC-01). Some are part of a release, so releases come first.</summary>
    public async Task CheckDocumentsAsync(DocumentList list, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
        await using var gate = await DatasetLock.TakeAsync(connection, "documents", TimeSpan.Zero, cancellationToken);
        if (gate is null)
        {
            return;
        }

        var store = new DocumentStore(connection);
        await store.RecordListAsync(list);
        if (settings.AutoDownload)
        {
            await new DocumentCheck(downloader, archive, time).RunAsync(store, list, settings.CheckEvery, cancellationToken);
        }
    }

    /// <summary>
    /// Carries out what people asked for, oldest first. Requests for the same thing are done once.
    /// Those not done when the connection is lost stay in the queue.
    /// </summary>
    public async Task RunCommandsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var store = new ReleaseStore(connection);
        var settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
        var definitions = await DefinitionStore.ActiveAsync(connection);
        var skipped = new List<Guid>();
        while (await CommandQueue.NextAsync(connection, skipped) is { } command)
        {
            await using var gate = await DatasetLock.TakeAsync(connection, command.DatasetId, Patience, cancellationToken);
            if (gate is null)
            {
                // Another process is busy with the dataset and will find the command.
                skipped.Add(command.Id);
                continue;
            }

            // Another process may have done it while this one waited.
            if (await CommandQueue.NextAsync(connection, skipped) is not { } current || current.Id != command.Id)
            {
                continue;
            }

            string? problem;
            try
            {
                problem = await RunAsync(store, definitions.SingleOrDefault(d => d.Definition.Dataset == command.DatasetId), settings, command, cancellationToken);
            }
            catch (Exception e) when (DatasetLock.IsPossibleOn(connection) && (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
            {
                problem = "It failed unexpectedly.";
                _pipeline.Unexpected.Add(e);
            }

            await CommandQueue.RecordAsync(connection, command, problem, cancellationToken);
            if (problem is null)
            {
                await RevalidateAsync(store, definitions, settings, command.DatasetId, cancellationToken);
            }
        }

        Report([]);
    }

    /// <summary>Loads a release that is not in use yet again, from its archived file (ING-10). Already done is no error.</summary>
    public async Task ReprocessAsync(Guid release, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var store = new ReleaseStore(connection);
        var found = await store.GetAsync(release);
        await using var gate = await DatasetLock.TakeAsync(connection, found.DatasetId, Patience, cancellationToken)
            ?? throw new TimeoutException($"Another process is busy with {found.DatasetId}.");
        found = await store.GetAsync(release);
        if (found.Status is not (ReleaseStatus.Published or ReleaseStatus.Rejected or ReleaseStatus.RolledBack))
        {
            var settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
            var active = (await DefinitionStore.ActiveAsync(connection)).Single(d => d.Definition.Dataset == found.DatasetId);
            await _pipeline.LoadAsync(store, active, settings.For(found.DatasetId), found, System, cancellationToken);
        }

        Report([]);
    }

    /// <summary>Looks for a newer mapping pack (ING-15). A bad one is reported and ignored.</summary>
    public async Task CheckMappingPackAsync(Downloader packs, Version application, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
        try
        {
            if (await MappingPack.FetchAsync(packs, application, cancellationToken) is { } pack)
            {
                await DefinitionStore.SavePackAsync(connection, pack, settings.ApplyMappingPacks);
            }
        }
        catch (Exception e) when (e is not (Npgsql.NpgsqlException or OperationCanceledException))
        {
            await DefinitionStore.NoticePackAsync(connection, $"The newest mapping pack cannot be used: {e.Message}");
        }
    }

    /// <summary>Throws what went wrong, if anything did, so that the process fails and is noticed.</summary>
    private void Report(IEnumerable<Exception> failures)
    {
        Exception[] all = [.. failures, .. _pipeline.Unexpected];
        _pipeline.Unexpected.Clear();
        if (all.Length > 0)
        {
            throw new AggregateException(all);
        }
    }

    private async Task CheckAsync(ReleaseStore store, ActiveDefinition active, IngestionSettings settings, CancellationToken cancellationToken)
    {
        var definition = active.Definition;
        var own = settings.For(definition.Dataset);
        var now = time.GetUtcNow();
        await store.RecordDatasetAsync(definition);
        await using var gate = await DatasetLock.TakeAsync(store.Connection, definition.Dataset, TimeSpan.Zero, cancellationToken);
        if (gate is null || own.Paused || await store.CheckedAtAsync(definition.Dataset) > now - settings.CheckEvery)
        {
            return;
        }

        foreach (var release in await store.InterruptedAsync(definition.Dataset))
        {
            await _pipeline.LoadAsync(store, active, own, release, System, cancellationToken);
        }

        IReadOnlyList<ListedRelease> listed;
        try
        {
            listed = await Listing.ReadAsync(downloader, definition, cancellationToken);
        }
        catch (DownloadException e)
        {
            // What is loaded keeps serving; the next check tries again.
            await store.NoticePageAsync(definition.Dataset, $"{definition.Title} cannot be checked for new releases: {e.Message}");
            return;
        }

        await store.NoticePageAsync(definition.Dataset, null);
        foreach (var release in listed)
        {
            await store.RecordListedAsync(definition.Dataset, release, now);
        }

        if (settings.AutoDownload && definition.Files.Count > 0)
        {
            var known = (await store.ListedAsync(definition.Dataset, now)).ToDictionary(r => r.Name);
            foreach (var release in listed)
            {
                await UpdateAsync(store, active, own, known[release.Name], release.Published, cancellationToken);
            }
        }

        await RevalidateAsync(store, active, own, cancellationToken);
        await store.MarkCheckedAsync(definition.Dataset, now);
    }

    /// <summary>Checks held releases again whose neighbors have changed: each publication can clear the next.</summary>
    private async Task RevalidateAsync(ReleaseStore store, ActiveDefinition active, DatasetSettings settings, CancellationToken cancellationToken)
    {
        while (await store.FailedBeforeChangeAsync(active.Definition.Dataset) is { } release)
        {
            await _pipeline.LoadAsync(store, active, settings, release, System, cancellationToken);
        }
    }

    /// <summary>The same, after a dataset has changed, for it and those compared with it. The caller has its lock.</summary>
    private async Task RevalidateAsync(
        ReleaseStore store, IReadOnlyList<ActiveDefinition> definitions, IngestionSettings settings, string changed, CancellationToken cancellationToken)
    {
        foreach (var active in definitions.Where(d => d.Definition.Files.Count > 0
            && (d.Definition.Dataset == changed || d.Definition.DependsOn.Contains(changed))))
        {
            // Whoever is busy with another dataset will do it.
            var dataset = active.Definition.Dataset;
            await using var gate = await DatasetLock.TakeAsync(store.Connection, dataset, TimeSpan.Zero, cancellationToken);
            if (gate is not null)
            {
                await RevalidateAsync(store, active, settings.For(dataset), cancellationToken);
            }
        }
    }

    private async Task UpdateAsync(
        ReleaseStore store, ActiveDefinition active, DatasetSettings settings, Release release, DateOnly? published, CancellationToken cancellationToken)
    {
        var artifact = await store.ArtifactAsync(release.Id);
        var unpermitted = release.HeldReason is HeldReason.License or HeldReason.Terms;
        if (artifact is not null && !unpermitted && await ReplaceAsync(store, active, settings, release, artifact, published, cancellationToken))
        {
            return;
        }

        var waiting = release.Status == ReleaseStatus.Discovered
            || (release.Status == ReleaseStatus.Held && (artifact is null || unpermitted || release.HeldReason == HeldReason.Error
                || (release.HeldReason is HeldReason.File or HeldReason.Layout && active.Definition.Version > release.DefinitionVersion)));

        // Only a load someone asked for, or a correction, gets this far outside the window.
        var started = release.Status == ReleaseStatus.Held || artifact is not null || release.Revision > 1;
        if (waiting && (started || IsCovered(active.Definition, settings, release)))
        {
            await _pipeline.LoadAsync(store, active, settings, release, System, cancellationToken);
        }
    }

    /// <summary>Whether the release is in the coverage window (ING-22).</summary>
    private bool IsCovered(SourceDefinition definition, DatasetSettings settings, Release release)
    {
        // A file that dates itself can be about a year its link does not name.
        var datesItself = release.StatedYear is null && definition.Files.Any(f => f.Dates.YearToQuarter);
        return datesItself || (release.StatedYear ?? release.Year) >= time.GetUtcNow().Year - settings.YearsBack;
    }

    /// <summary>Loads the file that replaced the one retrieved, if any. A duplicate's link may have been corrected, too.</summary>
    private async Task<bool> ReplaceAsync(
        ReleaseStore store, ActiveDefinition active, DatasetSettings settings, Release release, Artifact artifact, DateOnly? published, CancellationToken cancellationToken)
    {
        Fetched? fetched;
        try
        {
            fetched = await _pipeline.FetchIfReplacedAsync(store, active.Definition, release, artifact, cancellationToken);
        }
        catch (Exception e) when (e is DownloadException or HoldException)
        {
            // Nothing is wrong with the release already retrieved. The next check looks again.
            await store.NoticePageAsync(active.Definition.Dataset, $"{release.Name} cannot be checked for corrections: {e.Message}");
            return false;
        }

        if (fetched is null)
        {
            return false;
        }

        if (release.Status == ReleaseStatus.Held)
        {
            await store.RejectAsync(release.Id, "the publisher replaced the file", System);
        }

        var revision = await store.GetAsync(await store.AddRevisionAsync(release, published));
        await _pipeline.LoadAsync(store, active, settings, revision, System, cancellationToken, fetched: fetched);
        return true;
    }

    /// <summary>Carries out a command; returns why it could not be done, or null.</summary>
    private async Task<string?> RunAsync(
        ReleaseStore store, ActiveDefinition? active, IngestionSettings settings, ReleaseCommand command, CancellationToken cancellationToken)
    {
        var release = await store.GetAsync(command.ReleaseId);
        switch (command.Action)
        {
            case "reject" when release.Status == ReleaseStatus.Held:
                await store.RejectAsync(release.Id, "rejected", command.RequestedBy);
                return null;
            case "roll_back" when release.Status == ReleaseStatus.Published:
                await Publisher.RollBackAsync(store, release, command.RequestedBy);
                return null;
            case "load" when release.Status == ReleaseStatus.Published:
                return null;
            case "approve" when release is { Status: ReleaseStatus.Held, HeldReason: HeldReason.Approval or HeldReason.Validation }:
            case "load" when release.Status is not (ReleaseStatus.Rejected or ReleaseStatus.RolledBack):
            case "retry" when release.Status == ReleaseStatus.Held:
                if (active is null || active.Definition.Files.Count == 0)
                {
                    return "This version cannot load the dataset.";
                }

                if (command.Approval is { } approval
                    && (approval.Sha256 != (await store.ArtifactAsync(release.Id))?.Sha256
                        || approval.ReviewedEvent != await store.LastEventAsync(release.Id)
                        || active.Definition.Version != release.DefinitionVersion))
                {
                    return "It has changed since it was reviewed.";
                }

                var after = await _pipeline.LoadAsync(
                    store, active, settings.For(release.DatasetId), release, command.RequestedBy, cancellationToken, command.Approval);
                return after.Status == ReleaseStatus.Published ? null
                    : after.Status == ReleaseStatus.Held ? $"It needs an Admin: {after.HeldDetail}"
                    : "Its file is the same as another release's.";
            default:
                return $"The release is {release.Status.Replace('_', ' ')}.";
        }
    }
}
