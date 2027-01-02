using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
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
            () => RemoveCptContentAsync(cancellationToken),
            () => RunCommandsAsync(cancellationToken),
            () => CheckMappingPackAsync(packs, application, cancellationToken),
            () => ReadLicensesAsync(cancellationToken),
            () => CheckAsync(cancellationToken, answer: () => AnswerAsync(cancellationToken)),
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

    /// <summary>
    /// Reads the text of each license that has none yet, before any file: first-run setup can then offer them all within
    /// moments of the first start, not when each one's dataset comes up (ADM-10, CPT-04). A page that cannot be read is
    /// tried again with its dataset and at the next check.
    /// </summary>
    public async Task ReadLicensesAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var store = new ReleaseStore(connection);
        var all = (await DefinitionStore.ActiveAsync(connection)).Select(a => a.Definition).ToList();

        // All at once, so the first load can say how many there are.
        foreach (var definition in all)
        {
            await store.RecordDatasetAsync(definition);
        }

        var definitions = all.Where(d => d.Terms.Permits).ToList();

        var known = await store.LicensesReadAsync();
        foreach (var own in definitions.Where(d => (d.Terms.License || d.Terms.OwnLicense) && !known.Contains(d.Dataset)))
        {
            await _pipeline.ReadLicenseAsync(store, own, cancellationToken);
        }

        // Every dataset's files of Level I content show the same text, so the first page that answers gives it.
        foreach (var definition in known.Contains(LicenseIds.Ama) ? [] : definitions.Where(d => d.LicensePages.Count > 0 && !d.Terms.OwnLicense))
        {
            if (await _pipeline.ReadLicenseAsync(store, definition, cancellationToken))
            {
                break;
            }
        }
    }

    /// <summary>
    /// Carries out what someone asked for while a long check runs, such as the licenses accepted at setup during the first
    /// load, between two datasets rather than after the last. Nothing asked is one quick query.
    /// </summary>
    public async Task AnswerAsync(CancellationToken cancellationToken)
    {
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            if (await Dapper.SqlMapper.ExecuteScalarAsync<long>(connection, BreakingB.Database.Queues.WaitingRequests) == 0)
            {
                return;
            }
        }

        await RemoveCptContentAsync(cancellationToken);
        await RunCommandsAsync(cancellationToken);
        await CheckLicensedAsync(cancellationToken);
    }

    /// <summary>
    /// Sends each notice not yet sent to every webhook (ADR 0017), at least once: a notice is marked sent when every
    /// webhook answered with success, so one that did may get it again, and after a day it is sent no more. Notices from
    /// before the first webhook was registered are not sent. Returns what failed, with each address masked.
    /// </summary>
    /// <param name="app">The web app's address, for the link to the admin page; none without it.</param>
    public async Task<IReadOnlyList<string>> SendNoticesAsync(WebhookSender sender, Uri? app, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var addresses = await Webhooks.AddressesAsync(connection);
        if (addresses.Count == 0)
        {
            await NoticeOutbox.MarkAllSentAsync(connection);
            return [];
        }

        var failures = new List<string>();
        foreach (var (id, when, kind, dataset, message) in await NoticeOutbox.UnsentAsync(connection, 100))
        {
            var link = app is null ? null : new Uri(app, kind switch { "held" => "admin/releases", "findings" => "admin/releases?show=findings", _ => "admin/status" });
            var all = true;
            foreach (var address in addresses)
            {
                var (delivered, outcome) = await sender.SendAsync(address, new WebhookEvent("notice", kind, dataset, message, when, link), cancellationToken);
                if (!delivered)
                {
                    all = false;
                    failures.Add($"{Webhooks.Mask(address)}: {outcome}");
                }
            }

            if (all || time.GetUtcNow() - when > TimeSpan.FromDays(1))
            {
                await NoticeOutbox.MarkSentAsync(connection, id);
            }
        }

        return failures;
    }

    /// <summary>
    /// Carries out a removal of all CPT content an Admin asked for (CPT-06), of dental content when the ADA license was
    /// withdrawn (CPT-11), of the taxonomy crosswalk when the NUCC notice was (EDI-01), and of a contractor's Level I rows
    /// when its terms were (CPT-12), before anything else.
    /// </summary>
    public async Task<bool> RemoveCptContentAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var cpt = await CptRemoval.RunAsync(connection, archive, cancellationToken);
        var dental = await CptRemoval.RunDentalAsync(connection, archive, cancellationToken);
        var taxonomy = await CptRemoval.RunTaxonomyAsync(connection, archive, cancellationToken);
        // A contractor's files are used only under its terms (ADR 0050), so withdrawing them removes all of each file.
        var whole = (await DefinitionStore.ActiveAsync(connection)).Where(d => d.Definition.Terms.License)
            .ToDictionary(d => d.Definition.Dataset, d => (IReadOnlyList<string>)[.. d.Definition.Files.Select(f => f.Table).Distinct()]);
        return await CptRemoval.RunContractorAsync(connection, archive, whole, cancellationToken) || cpt || dental || taxonomy;
    }

    /// <summary>
    /// Checks at once the datasets checked under other licenses than those accepted now (CPT-04, CPT-11, CPT-12), when an
    /// Admin asked by accepting one, so the content it lets in loads within a minute rather than at the next hourly check.
    /// </summary>
    public async Task CheckLicensedAsync(CancellationToken cancellationToken)
    {
        List<Guid> pending;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            pending = await CptRemoval.PendingChecksAsync(connection);
        }

        if (pending.Count == 0)
        {
            return;
        }

        await CheckAsync(cancellationToken, licensedOnly: true);
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            await CptRemoval.CloseChecksAsync(connection, pending, "Checked the datasets the licenses change.", cancellationToken);
        }
    }

    /// <summary>
    /// Checks every dataset for new files at once when an Admin asked for it (ADM-06), the licenses not read yet first. What
    /// was checked since the request is not checked again.
    /// </summary>
    public async Task CheckRequestedAsync(CancellationToken cancellationToken)
    {
        List<Guid> pending;
        DateTimeOffset asked;
        long before;
        int heldBefore;
        const string InUse = "SELECT count(*) FROM release.release WHERE status = 'published'";
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            pending = await CptRemoval.PendingChecksAsync(connection, "check");
            if (pending.Count == 0)
            {
                return;
            }

            asked = time.GetUtcNow();
            before = await Dapper.SqlMapper.ExecuteScalarAsync<long>(connection, InUse);
            heldBefore = (await StatusQueries.AttentionAsync(connection)).Held;
        }

        await ReadLicensesAsync(cancellationToken);
        Exception? failure = null;
        try
        {
            await CheckAsync(cancellationToken, answer: () => AnswerAsync(cancellationToken), since: asked);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Said to whoever asked, then reported as any check's failure is.
            failure = e;
        }

        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            var added = await Dapper.SqlMapper.ExecuteScalarAsync<long>(connection, InUse) - before;
            var failed = await Dapper.SqlMapper.ExecuteScalarAsync<long>(connection, "SELECT count(*) FROM release.dataset WHERE failed_runs > 0");
            var held = (await StatusQueries.AttentionAsync(connection)).Held - heldBefore;
            await CptRemoval.CloseChecksAsync(connection, pending, Outcome(added, held, failed), cancellationToken);
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
    }

    /// <summary>
    /// What a check came to, in few words, so the card that shows it keeps its height: the warnings above it say which files
    /// and what happens next (ADM-06).
    /// </summary>
    internal static string Outcome(long added, long held, long failed)
    {
        var found = (added, held) switch
        {
            ( <= 0, <= 0) => "No new files.",
            ( <= 0, 1) => "1 new file is on hold.",
            ( <= 0, _) => $"{held} new files are on hold.",
            (1, <= 0) => "1 new file is in use.",
            (_, <= 0) => $"{added} new files are in use.",
            _ => $"{added} new {(added == 1 ? "file is" : "files are")} in use and {held} {(held == 1 ? "is" : "are")} on hold.",
        };
        return failed switch { <= 0 => found, 1 => $"{found} 1 set could not be checked.", _ => $"{found} {failed} sets could not be checked." };
    }

    /// <summary>
    /// Checks every dataset that is due, or with <paramref name="licensedOnly"/> only those last checked under other
    /// licenses. A failure in one does not stop the others.
    /// </summary>
    /// <param name="answer">Carries out what was asked for meanwhile, after each dataset.</param>
    /// <param name="since">Every dataset not checked since this time is due, whatever the schedule.</param>
    public async Task CheckAsync(CancellationToken cancellationToken, bool licensedOnly = false, Func<Task>? answer = null, DateTimeOffset? since = null)
    {
        IngestionSettings settings;
        IReadOnlyList<ActiveDefinition> definitions;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
            definitions = await DefinitionStore.ActiveAsync(connection);
        }

        var failures = new List<Exception>();
        // A license accepted while this runs is answered from within it: what that leaves for later joins this run's.
        var outermost = !_checking;
        _checking = true;
        try
        {
            foreach (var active in definitions.OrderBy(a => LoadProgress.OrderOf(a.Definition.Dataset)).ThenBy(a => a.Definition.Dataset, StringComparer.Ordinal))
            {
                try
                {
                    // One each: what happens to a connection ends with its dataset.
                    await using var connection = await database.OpenConnectionAsync(cancellationToken);
                    await CheckAsync(new ReleaseStore(connection), active, settings, licensedOnly, since, cancellationToken);
                }
                catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    failures.Add(new DatasetCheckException(active.Definition.Dataset, e));
                    await MarkFailedAsync(active.Definition.Dataset);
                }

                await AnsweredAsync();
            }

            if (outermost)
            {
                await LoadEarlierYearsAsync(definitions, settings, failures, AnsweredAsync, cancellationToken);
            }
        }
        finally
        {
            if (outermost)
            {
                _checking = false;
                _earlier.Clear();
            }
        }

        Report(failures);

        async Task AnsweredAsync()
        {
            try
            {
                await (answer?.Invoke() ?? Task.CompletedTask);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                failures.Add(e);
            }
        }
    }

    // Releases of earlier years that a check found to load, which wait until every dataset has this year's.
    private readonly List<(string Dataset, Guid Release, int Period)> _earlier = [];
    private bool _checking;

    private static int PeriodOf(Release release) => ((release.StatedYear ?? release.Year) * 12) + (release.Month ?? 1);

    /// <summary>
    /// Loads the earlier years of the coverage window once every dataset has this year's, so that they never keep today's
    /// prices waiting (ING-22): what the checks just made left, and what an earlier run did not get to.
    /// </summary>
    private async Task LoadEarlierYearsAsync(
        IReadOnlyList<ActiveDefinition> definitions, IngestionSettings settings, List<Exception> failures, Func<Task> answer, CancellationToken cancellationToken)
    {
        if (settings.AutoDownload)
        {
            await using var connection = await database.OpenConnectionAsync(cancellationToken);
            var store = new ReleaseStore(connection);
            foreach (var definition in definitions.Select(d => d.Definition).Where(d => d.Files.Count > 0 && !settings.For(d.Dataset).Paused))
            {
                _earlier.AddRange((await store.NotLoadedAsync(definition.Dataset))
                    .Where(r => IsEarlier(definition, r) && IsCovered(definition, settings.For(definition.Dataset), r) && !_earlier.Any(e => e.Release == r.Id))
                    .Select(r => (definition.Dataset, r.Id, PeriodOf(r))));
            }
        }

        while (_earlier.Count > 0)
        {
            // Newest first: each is then compared with the one right after it (ADR 0060), not with one a year away.
            var next = _earlier.MinBy(e => (LoadProgress.OrderOf(e.Dataset), -e.Period));
            _earlier.Remove(next);
            try
            {
                await using var connection = await database.OpenConnectionAsync(cancellationToken);
                var store = new ReleaseStore(connection);
                await using var gate = await DatasetLock.TakeAsync(connection, next.Dataset, TimeSpan.Zero, cancellationToken);
                var release = await store.GetAsync(next.Release);
                // Someone may have asked for it meanwhile, or be loading it now.
                if (gate is not null && release.Status is ReleaseStatus.Discovered or ReleaseStatus.Held)
                {
                    var active = definitions.Single(d => d.Definition.Dataset == next.Dataset);
                    await _pipeline.LoadAsync(store, active, settings.For(next.Dataset), release, System, cancellationToken);
                    await RevalidateAsync(store, active, settings.For(next.Dataset), cancellationToken);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                failures.Add(new DatasetCheckException(next.Dataset, e));
            }

            await answer();
        }
    }

    // A failed check counts even when its own connection broke; when the database cannot be reached at all, the
    // Data stale alert is what notices.
    private async Task MarkFailedAsync(string dataset)
    {
        IngestionMetrics.Ran(dataset, ok: false);
        try
        {
            await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
            await new ReleaseStore(connection).MarkFailedAsync(dataset);
        }
        catch (Npgsql.NpgsqlException)
        {
            // Reported with the run's failures.
        }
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
            string? done = null;
            try
            {
                if (command.Action == "trial")
                {
                    (problem, done) = await TrialAsync(store, settings, command, cancellationToken);
                }
                else
                {
                    problem = await RunAsync(store, definitions.SingleOrDefault(d => d.Definition.Dataset == command.DatasetId), settings, command, cancellationToken);
                }
            }
            catch (Exception e) when (DatasetLock.IsPossibleOn(connection) && (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
            {
                problem = "It failed unexpectedly.";
                _pipeline.Unexpected.Add(e);
            }

            await CommandQueue.RecordAsync(connection, command, problem, cancellationToken, done);
            if (problem is null && command.Action != "trial")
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

            await DefinitionStore.PackReadAsync(connection);
        }
        catch (Exception e) when (e is not (Npgsql.NpgsqlException or OperationCanceledException))
        {
            await DefinitionStore.NoticePackAsync(connection, $"{DefinitionStore.PackRefused} {e.Message}");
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

    private async Task CheckAsync(ReleaseStore store, ActiveDefinition active, IngestionSettings settings, bool licensedOnly, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        var definition = active.Definition;
        var own = settings.For(definition.Dataset);
        var now = time.GetUtcNow();
        await store.RecordDatasetAsync(definition);
        await using var gate = await DatasetLock.TakeAsync(store.Connection, definition.Dataset, TimeSpan.Zero, cancellationToken);
        var state = await store.CptStateAsync();
        if (gate is null || own.Paused || !await store.DueAsync(definition.Dataset, licensedOnly ? null : since ?? now - settings.CheckEvery, state, definition.Version))
        {
            return;
        }

        // A dataset that needs a license on the checklist is not even listed until an Admin accepts it (ADR 0047).
        if (!await store.HoldsRequiredLicenseAsync(definition))
        {
            await store.MarkCheckedAsync(definition.Dataset, now, state, definition.Version);
            return;
        }

        foreach (var release in await store.InterruptedAsync(definition.Dataset))
        {
            await _pipeline.LoadAsync(store, active, own, release, System, cancellationToken);
        }

        IReadOnlyList<ListedRelease> listed;
        var unread = new List<Uri>();
        try
        {
            listed = await Listing.ReadAsync(downloader, definition, cancellationToken, unread);
        }
        catch (DownloadException e)
        {
            // What is loaded keeps serving; the next check tries again.
            await store.NoticePageAsync(definition.Dataset, $"{definition.Title} cannot be checked for new releases: {e.Message}");
            await store.MarkFailedAsync(definition.Dataset);
            IngestionMetrics.Ran(definition.Dataset, ok: false);
            return;
        }

        foreach (var release in listed)
        {
            await store.RecordListedAsync(definition.Dataset, release, now);
        }

        await store.NoticePageAsync(
            definition.Dataset,
            unread is [var page, ..]
                ? $"{definition.Title}: {Downloader.Named(page)} {DefinitionStore.ReleaseUnread}, so it was not loaded. What is loaded stays in use. Install the newest version of Breaking B, or correct this dataset's definition."
                : await OverdueAsync(store, definition, settings.AutoDownload, DateOnly.FromDateTime(now.UtcDateTime))
                    ?? await UnreadableAsync(store, definition, settings.AutoDownload, now));

        if (settings.AutoDownload && definition.Files.Count > 0)
        {
            var known = (await store.ListedAsync(definition.Dataset, now)).ToDictionary(r => r.Name);
            var serving = Serving(definition, known.Values);
            foreach (var release in listed)
            {
                await UpdateAsync(store, active, own, known[release.Name], known[release.Name].Id == serving, release.Published, release.StartsOn, cancellationToken);
            }
        }

        await RevalidateAsync(store, active, own, cancellationToken);
        await store.MarkCheckedAsync(definition.Dataset, now, state, definition.Version);
        IngestionMetrics.Ran(definition.Dataset, ok: true);
    }

    // A document under a new title is not found, which looks like one not published yet: once a year's is due, that nothing
    // gives the year's amount is said (ADR 0078), and so is a release of the year that nobody will load. One that is held
    // says so itself, and one just found is about to be loaded.
    private static async Task<string?> OverdueAsync(ReleaseStore store, SourceDefinition definition, bool loads, DateOnly today)
    {
        foreach (var year in new[] { today.Year, today.Year + 1 })
        {
            if (definition.ExpectedFor(year) is not { } due || today < due || Engine.Policy.BuiltIn.Find(definition.YearlyValue!, new DateOnly(year, 1, 1)) is not null)
            {
                continue;
            }

            var found = await store.StatusesOfAsync(definition.Dataset, year);
            var why = found.Count == 0
                ? $"nothing was found for {year}, though it is usually published by {due.ToString("MMMM d", CultureInfo.InvariantCulture)}. Its title may have changed: install the newest version of Breaking B, or correct this dataset's definition."
                : found.All(s => s is ReleaseStatus.Rejected or ReleaseStatus.RolledBack) ? $"an Admin took the release for {year} out of use, and no other was found."
                : !loads && found.All(s => s is ReleaseStatus.Discovered or ReleaseStatus.Rejected or ReleaseStatus.RolledBack) ? $"the release for {year} was found and is not loaded, because automatic downloads are off. Load it on the Releases page."
                : null;
            if (why is not null)
            {
                return $"{definition.Title}: {why} Until it is loaded, estimates for {year} that need it lack an amount.";
            }
        }

        return null;
    }

    // A release in use that this version reads more of is downloaded and read again, which cannot happen once the publisher's
    // page no longer lists it, or while automatic downloads are off: estimates that need what it lacks then stay without an
    // amount, so the Admins are told.
    private static async Task<string?> UnreadableAsync(ReleaseStore store, SourceDefinition definition, bool loads, DateTimeOffset now)
    {
        if (definition.ReadAgainBelow is not { } below || await store.ReadBelowAsync(definition.Dataset, below, loads ? now : null) is not { Count: > 0 } names)
        {
            return null;
        }

        var (it, they, are) = names.Count == 1 ? ("it", "It stays", "is") : ("them", "They stay", "are");
        return loads
            ? $"{definition.Title}: this version of Breaking B reads more from {string.Join(", ", names)}, but the publisher's page no longer lists {it}, so {it} cannot be read again. {they} in use. Estimates that need what {are} missing say so."
            : $"{definition.Title}: this version of Breaking B reads more from {string.Join(", ", names)}. {they} in use, and will be read again once automatic downloads are on. Estimates that need what {are} missing say so.";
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

    /// <param name="serving">Whether today is read from it, however old it is.</param>
    private async Task UpdateAsync(
        ReleaseStore store, ActiveDefinition active, DatasetSettings settings, Release release, bool serving, DateOnly? published, DateOnly? startsOn,
        CancellationToken cancellationToken)
    {
        var artifact = await store.ArtifactAsync(release.Id);
        var unpermitted = release.HeldReason is HeldReason.License or HeldReason.Terms;
        if (artifact is not null && !unpermitted
            && await ReplaceAsync(store, active, settings, release, artifact, published, startsOn, System, cancellationToken) is not null)
        {
            return;
        }

        var waiting = release.Status == ReleaseStatus.Discovered
            || (release.Status == ReleaseStatus.Held && (artifact is null || unpermitted || release.HeldReason == HeldReason.Error
                || (release.HeldReason is HeldReason.File or HeldReason.Layout && active.Definition.Version > release.DefinitionVersion)
                || (release.HeldReason == HeldReason.Validation && await store.FailedOnlyReportedChecksAsync(release.Id))));

        // Only a load someone asked for, or a correction, gets this far outside the window.
        var started = release.Status == ReleaseStatus.Held || artifact is not null || release.Revision > 1;
        if (waiting && (started || serving || IsCovered(active.Definition, settings, release)))
        {
            if (!serving && IsEarlier(active.Definition, release))
            {
                _earlier.Add((active.Definition.Dataset, release.Id, PeriodOf(release)));
                return;
            }

            await _pipeline.LoadAsync(store, active, settings, release, System, cancellationToken);
        }
    }

    /// <summary>
    /// The release today is read from, of a dataset whose releases each hold until the next: the newest one listed that has
    /// begun, whatever its year, since its publisher posts one only when something changes.
    /// </summary>
    private Guid? Serving(SourceDefinition definition, IEnumerable<Release> listed)
    {
        var now = time.GetUtcNow();
        return definition.Files.Any(f => f.Dates.LinkMonthOnward || f.Dates.LinkQuarterOnward)
            ? listed.Where(r => PeriodOf(r) <= (now.Year * 12) + now.Month).MaxBy(PeriodOf)?.Id
            : null;
    }

    /// <summary>Whether the release is in the coverage window (ING-22).</summary>
    private bool IsCovered(SourceDefinition definition, DatasetSettings settings, Release release) => IsCovered(definition, settings.YearsBack ?? 0, release);

    /// <summary>Whether it is only of a year before this one, which no price for today needs.</summary>
    private bool IsEarlier(SourceDefinition definition, Release release) => !IsCovered(definition, 0, release);

    private bool IsCovered(SourceDefinition definition, int yearsBack, Release release)
    {
        // A file that dates itself can be about a year its link does not name; one that holds until the next covers
        // every year after its own.
        var datesItself = release.StatedYear is null && definition.Files.Any(f => f.Dates.YearToQuarter);
        var onward = definition.Files.Any(f => f.Dates.LinkYearOnward);
        return datesItself || onward || (release.StatedYear ?? release.Year) >= time.GetUtcNow().Year - yearsBack;
    }

    /// <summary>
    /// Loads the file that replaced the one retrieved, if any, and returns its release. A duplicate's link may have been
    /// corrected, too.
    /// </summary>
    private async Task<Release?> ReplaceAsync(
        ReleaseStore store, ActiveDefinition active, DatasetSettings settings, Release release, Artifact artifact, DateOnly? published, DateOnly? startsOn,
        string actor, CancellationToken cancellationToken)
    {
        Fetched? fetched;
        try
        {
            fetched = await _pipeline.FetchIfReplacedAsync(store, active.Definition, release, artifact, cancellationToken, startsOn);
        }
        catch (Exception e) when (e is DownloadException or HoldException)
        {
            // Nothing is wrong with the release already retrieved. The next check looks again.
            await store.NoticePageAsync(active.Definition.Dataset, $"{release.Name} {DefinitionStore.CorrectionUnchecked} The version loaded stays in use, and the next check tries again. {e.Message}");
            return null;
        }

        if (fetched is null)
        {
            return null;
        }

        // The same file again: retrieved because a license changed what it keeps (CPT-04, CPT-11), or its archived copy was removed.
        var cause = fetched.File.Sha256 == artifact.Sha256 ? fetched.Again ?? "retrieved again" : "the publisher replaced the file";
        if (release.Status == ReleaseStatus.Held)
        {
            await store.RejectAsync(release.Id, cause, actor);
        }

        var revision = await store.GetAsync(await store.AddRevisionAsync(release, published, startsOn, cause));
        return await _pipeline.LoadAsync(store, active, settings, revision, actor, cancellationToken, fetched: fetched);
    }

    /// <summary>Tries a waiting definition on a held release (ING-17); returns the problem, or what passed.</summary>
    private async Task<(string? Problem, string? Done)> TrialAsync(
        ReleaseStore store, IngestionSettings settings, ReleaseCommand command, CancellationToken cancellationToken)
    {
        var release = await store.GetAsync(command.ReleaseId);
        if (release.Status != ReleaseStatus.Held)
        {
            return ($"The release is {release.Status.Replace('_', ' ')}.", null);
        }

        if (await DefinitionStore.WaitingYamlAsync(store.Connection, command.DefinitionId!.Value) is not { } yaml)
        {
            return ("The definition is no longer waiting.", null);
        }

        SourceDefinition definition;
        try
        {
            definition = SourceDefinition.Read(yaml);
        }
        catch (InvalidDataException e)
        {
            return ($"This version cannot read the definition: {e.Message}", null);
        }

        if (definition.Dataset != release.DatasetId || definition.Files.Count == 0)
        {
            return ("The definition is not for this release's dataset.", null);
        }

        var (passed, detail) = await _pipeline.TrialAsync(
            store, new ActiveDefinition(definition, null, null, null), settings.For(release.DatasetId), release, cancellationToken);
        return passed ? (null, detail) : (detail, null);
    }

    /// <summary>
    /// Loads a held release from a file an Admin supplied (ING-21): the checks a download gets, then the same pipeline,
    /// provenance and acceptance. Returns why it could not be done, or null.
    /// </summary>
    private async Task<string?> ImportAsync(
        ReleaseStore store, ActiveDefinition? active, IngestionSettings settings, Release release, ReleaseCommand command, CancellationToken cancellationToken)
    {
        if (release.Status != ReleaseStatus.Held || await store.ArtifactAsync(release.Id) is not null)
        {
            return $"Only a held release without its file takes one; it is {release.Status.Replace('_', ' ')}.";
        }

        if (active is null || active.Definition.Files.Count == 0)
        {
            return "This version cannot load the dataset.";
        }

        var content = Pipeline.Temporary();
        try
        {
            if (await ImportStore.ReadAsync(store.Connection, command.Id, content, cancellationToken) is not { } file)
            {
                await content.DisposeAsync();
                return "The file is no longer stored.";
            }

            content.Position = 0;
            var sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken));
            var head = new byte[FileFormats.HeadLength];
            content.Position = 0;
            var read = await content.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, cancellationToken);
            var download = active.Definition.Download;
            var problem = sha256 != file.Sha256 ? "it changed after it was uploaded"
                : content.Length < download.MinimumBytes || content.Length > download.MaximumBytes
                    ? $"its size is outside {download.MinimumBytes:N0} to {download.MaximumBytes:N0} bytes"
                : FileFormats.Mismatch(FileFormat.Zip, null, head.AsSpan(0, read));
            if (problem is not null)
            {
                await content.DisposeAsync();
                return $"The file was not used: {problem}.";
            }

            content.Position = 0;
            var fetched = new Fetched(
                new DownloadedFile(new Uri(release.LandingUrl), sha256, content.Length, time.GetUtcNow(), null, null), content, file.FileName);
            var after = await _pipeline.LoadAsync(
                store, active, settings.For(release.DatasetId), release, command.RequestedBy, cancellationToken, fetched: fetched);
            return after.Status == ReleaseStatus.Published ? null
                : after.Status == ReleaseStatus.Held ? $"It needs an Admin: {after.HeldDetail}"
                : "Its file is the same as another release's.";
        }
        catch
        {
            await content.DisposeAsync();
            throw;
        }
    }

    /// <summary>Carries out a command; returns why it could not be done, or null.</summary>
    private async Task<string?> RunAsync(
        ReleaseStore store, ActiveDefinition? active, IngestionSettings settings, ReleaseCommand command, CancellationToken cancellationToken)
    {
        var release = await store.GetAsync(command.ReleaseId);
        if (command.Action == "import")
        {
            try
            {
                return await ImportAsync(store, active, settings, release, command, cancellationToken);
            }
            finally
            {
                await ImportStore.DeleteAsync(store.Connection, command.Id);
            }
        }

        switch (command.Action)
        {
            case "reject" when release.Status == ReleaseStatus.Held:
                await store.RejectAsync(release.Id, "rejected", command.RequestedBy);
                return null;
            case "roll_back" when release.Status == ReleaseStatus.Published:
                await Publisher.RollBackAsync(store, release, command.RequestedBy);
                return null;
            case "keep" when release.Status == ReleaseStatus.Published:
                await store.ResolveFindingsAsync(release.Id);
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

                // Its archived copy may lack rows a license now covers, and CMS may have replaced the file: reading the same copy
                // again would end the same way, so another try looks for the file first (ING-14, CPT-04).
                var own = settings.For(release.DatasetId);
                var after = command.Action == "retry" && release.HeldReason is (HeldReason.Error or HeldReason.File or HeldReason.Layout)
                    && await store.ArtifactAsync(release.Id) is { } artifact
                    ? await ReplaceAsync(store, active, own, release, artifact, release.PublisherDate, release.StartsOn, command.RequestedBy, cancellationToken)
                    : null;
                after ??= await _pipeline.LoadAsync(store, active, own, release, command.RequestedBy, cancellationToken, command.Approval);
                return after.Status == ReleaseStatus.Published ? null
                    : after.Status == ReleaseStatus.Held ? $"It needs an Admin: {after.HeldDetail}"
                    : "Its file is the same as another release's.";
            default:
                return $"The release is {release.Status.Replace('_', ' ')}.";
        }
    }
}
