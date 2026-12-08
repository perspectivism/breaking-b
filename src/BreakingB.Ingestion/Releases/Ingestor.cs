using BreakingB.Admin;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Loading;
using BreakingB.Ingestion.Sources;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Releases;

/// <summary>The scheduled check, the queue of people's requests, and reprocessing (ING-07, ING-10, ING-23).</summary>
public sealed class Ingestor(NpgsqlDataSource database, Downloader downloader, FileArchive archive, TimeProvider time)
{
    private const string System = "system";
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(10);

    private readonly Pipeline _pipeline = new(downloader, archive);

    /// <summary>Checks every dataset that is due. A failure in one does not stop the others.</summary>
    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
        var failures = new List<Exception>();
        var definitions = await Definitions.ActiveAsync(connection);

        // What other datasets are checked against comes first.
        foreach (var active in definitions.OrderByDescending(a => definitions.Any(d => d.Definition.DependsOn.Contains(a.Definition.Dataset))))
        {
            try
            {
                await CheckAsync(new ReleaseStore(connection), active, settings, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                failures.Add(new InvalidOperationException($"Checking {active.Definition.Dataset} failed.", e));
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException(failures);
        }
    }

    /// <summary>Carries out what people asked for, oldest first. Requests for the same thing are done once.</summary>
    public async Task RunCommandsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var store = new ReleaseStore(connection);
        var settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
        var definitions = await Definitions.ActiveAsync(connection);
        var skipped = new List<Guid>();
        while (await NextCommandAsync(connection, skipped) is { } command)
        {
            await using var gate = await DatasetLock.TakeAsync(connection, command.DatasetId, Patience, cancellationToken);
            if (gate is null)
            {
                // Another process is busy with the dataset and will find the command.
                skipped.Add(command.Id);
                continue;
            }

            // Another process may have done it while this one waited.
            if (await NextCommandAsync(connection, skipped) is not { } current || current.Id != command.Id)
            {
                continue;
            }

            string? problem;
            try
            {
                problem = await RunAsync(store, definitions.SingleOrDefault(d => d.Definition.Dataset == command.DatasetId), settings, command, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                await RecordAsync(connection, command, "It failed unexpectedly.", cancellationToken);
                throw;
            }

            await RecordAsync(connection, command, problem, cancellationToken);
            if (problem is null && definitions.SingleOrDefault(d => d.Definition.Dataset == command.DatasetId) is { Definition.Files.Count: > 0 } active)
            {
                await RevalidateAsync(store, active, settings.For(command.DatasetId), cancellationToken);
            }
        }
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
            var active = (await Definitions.ActiveAsync(connection)).Single(d => d.Definition.Dataset == found.DatasetId);
            await _pipeline.LoadAsync(store, active, settings.For(found.DatasetId), found, System, cancellationToken);
        }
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
                await pack.StoreAsync(connection, settings.ApplyMappingPacks);
            }
        }
        catch (Exception e) when (e is DownloadException or InvalidDataException)
        {
            await MappingPack.NoticeAsync(connection, $"The newest mapping pack cannot be used: {e.Message}");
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
            var order = listed.Index().ToDictionary(x => x.Item.Name, x => x.Index);
            foreach (var release in (await store.ListedAsync(definition.Dataset, now)).OrderBy(r => order[r.Name]))
            {
                await UpdateAsync(store, active, own, release, cancellationToken);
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

    private async Task UpdateAsync(ReleaseStore store, ActiveDefinition active, DatasetSettings settings, Release release, CancellationToken cancellationToken)
    {
        // A duplicate may be a link the publisher has yet to correct.
        var artifact = await store.ArtifactAsync(release.DuplicateOf ?? release.Id);
        var waiting = release.Status == ReleaseStatus.Discovered
            || (release.Status == ReleaseStatus.Held && (artifact is null || release.HeldReason is HeldReason.License or HeldReason.Terms
                || (release.HeldReason == HeldReason.Layout && active.Definition.Version > release.DefinitionVersion)));
        if (waiting)
        {
            if (IsCovered(active.Definition, settings, release))
            {
                await _pipeline.LoadAsync(store, active, settings, release, System, cancellationToken);
            }
        }
        else if (artifact is not null)
        {
            await RecheckAsync(store, active, settings, release, artifact, cancellationToken);
        }
    }

    /// <summary>Whether the release is in the coverage window (ING-22).</summary>
    private bool IsCovered(SourceDefinition definition, DatasetSettings settings, Release release)
    {
        // A file that dates itself can be about a year its link does not name.
        var datesItself = release.StatedYear is null && definition.Files.Any(f => f.Dates.YearToQuarter);
        return datesItself || (release.StatedYear ?? release.Year) >= time.GetUtcNow().Year - settings.YearsBack;
    }

    private async Task RecheckAsync(
        ReleaseStore store, ActiveDefinition active, DatasetSettings settings, Release release, Artifact artifact, CancellationToken cancellationToken)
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
            return;
        }

        if (fetched is null)
        {
            return;
        }

        if (release.Status == ReleaseStatus.Held)
        {
            await store.RejectAsync(release.Id, "the publisher replaced the file", System);
        }

        var revision = await store.GetAsync(await store.AddRevisionAsync(release));
        await _pipeline.LoadAsync(store, active, settings, revision, System, cancellationToken, fetched: fetched);
    }

    private static Task<Command?> NextCommandAsync(NpgsqlConnection connection, List<Guid> skipped) =>
        connection.QueryFirstOrDefaultAsync<Command>(
            """
            SELECT c.id AS Id, c.release_id AS ReleaseId, r.dataset_id AS DatasetId, c.action AS Action, c.requested_by AS RequestedBy, c.sha256 AS Sha256
            FROM ops.release_command c JOIN release.release r ON r.id = c.release_id
            WHERE NOT EXISTS (SELECT FROM release.command_outcome o WHERE o.command_id = c.id) AND c.id <> ALL (@skipped)
            ORDER BY c.requested_at, c.id LIMIT 1
            """,
            new { skipped });

    private static Task<int> RecordAsync(NpgsqlConnection connection, Command command, string? problem, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO release.command_outcome (command_id, succeeded, detail)
            SELECT c.id, @succeeded, @detail FROM ops.release_command c
            WHERE (c.id = @Id OR (c.release_id = @ReleaseId AND c.action = 'load' AND @Action = 'load'))
              AND NOT EXISTS (SELECT FROM release.command_outcome o WHERE o.command_id = c.id)
            """,
            new { command.Id, command.ReleaseId, command.Action, succeeded = problem is null, detail = problem ?? "Done." },
            cancellationToken: cancellationToken));

    /// <summary>Carries out a command; returns why it could not be done, or null.</summary>
    private async Task<string?> RunAsync(
        ReleaseStore store, ActiveDefinition? active, IngestionSettings settings, Command command, CancellationToken cancellationToken)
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

                var after = await _pipeline.LoadAsync(
                    store, active, settings.For(release.DatasetId), release, command.RequestedBy, cancellationToken, command.Sha256);
                return after.Status == ReleaseStatus.Published ? null
                    : after.Status == ReleaseStatus.Held ? $"It needs an Admin: {after.HeldDetail}"
                    : "Its file is the same as another release's.";
            default:
                return $"The release is {release.Status.Replace('_', ' ')}.";
        }
    }

    private sealed class Command
    {
        public Guid Id { get; init; }

        public Guid ReleaseId { get; init; }

        public required string DatasetId { get; init; }

        public required string Action { get; init; }

        public required string RequestedBy { get; init; }

        public string? Sha256 { get; init; }
    }
}
