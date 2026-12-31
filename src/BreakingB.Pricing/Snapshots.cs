using BreakingB.Catalog;
using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Pricing;

/// <summary>Not ready to price: the first snapshot has not loaded, or the database is unavailable.</summary>
public sealed class SnapshotUnavailableException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Breaking B has just started and still reads its data, which takes seconds.</summary>
    public bool Starting { get; private init; }

    internal static SnapshotUnavailableException AtStart() => new("Breaking B is still starting. Try again in a few seconds.") { Starting = true };
}

/// <summary>
/// The data each pod prices with, held in memory (ENG-08, ADR 0008). The newest bundle is swapped in
/// whole, so a request sees one bundle or the next, never a mix. Older bundles, for replay, and what was
/// published by a cutoff day are read once and kept, two at a time; at most two are read at once,
/// an unknown bundle never takes a place, and cutoff days that resolve to the same releases share one read.
/// </summary>
public sealed class Snapshots(NpgsqlDataSource database, TimeProvider clock) : IDisposable
{
    // Each holds about 450 MiB of 2026's data, and the bundle in use and a newer one being read are held besides
    // (measured 2026-12-31): two older ones fit the memory limit the chart sets.
    private const int OlderKept = 2;
    private const int ReadsAtOnce = 2;
    private const int ReleasesAtStart = 4;

    private readonly Lock _gate = new();
    private readonly LinkedList<(string Key, Task<Snapshot> Snapshot)> _older = [];
    private readonly SemaphoreSlim _reads = new(ReadsAtOnce);
    private State? _state;

    /// <summary>The newest bundle, or no data while nothing is published; null until the database is first read.</summary>
    public Snapshot? Current => Volatile.Read(ref _state)?.Snapshot;

    /// <summary>The database was read and holds no published bundle yet: ready, with nothing to price.</summary>
    public bool Empty => Volatile.Read(ref _state) is { Empty: true };

    /// <summary>The newest bundle, or why there is none.</summary>
    public Snapshot Require() => Current ?? throw SnapshotUnavailableException.AtStart();

    /// <summary>
    /// Refuses a job while files are still loading (ENG-14): it is priced with the data in use when it is queued, so lines
    /// whose files came later would stay without a price.
    /// </summary>
    public void RequireLoaded()
    {
        if (Current?.Loading.Count > 0)
        {
            throw new SnapshotUnavailableException("Medicare's files are still loading, so some lines would get no price. Try again once they are ready.");
        }
    }

    /// <summary>The catalog as of the last refresh, for next steps: a hint, so it may be a little old.</summary>
    public DataCatalog? Catalog => Volatile.Read(ref _state)?.Catalog;

    /// <summary>Loads the newest bundle if it is not the one held. True when it swapped.</summary>
    public async Task<bool> RefreshAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var newest = await connection.ExecuteScalarAsync<long?>("SELECT max(id) FROM release.bundle");
        var catalog = await DataCatalog.ReadAsync(connection);
        var held = Volatile.Read(ref _state);
        if (newest is null || newest == held?.Snapshot?.Bundle)
        {
            // With nothing published, requests price against no data, so they are told what to load rather than to retry.
            var state = newest is null ? new State(new Snapshot(), catalog, Empty: true) : held! with { Catalog = catalog };

            // An accepted or withdrawn license applies at this refresh, not at the next bundle (CPT-10, CPT-11).
            if (newest is not null && state.Snapshot is { } priced
                && await connection.QuerySingleAsync<(bool Cpt, bool Dental, bool Taxonomy)>(
                    "SELECT (SELECT enabled FROM release.cpt_content), (SELECT enabled FROM release.dental_content), (SELECT enabled FROM release.taxonomy_content)") is var now
                && (priced.CptContent, priced.DentalContent, priced.TaxonomyContent) != now)
            {
                state = state with { Snapshot = priced with { CptContent = now.Cpt, DentalContent = now.Dental, TaxonomyContent = now.Taxonomy } };
            }

            if (newest is not null && state.Snapshot is { } current && await PricingData.ReadAcceptedTermsAsync(connection) is var accepted
                && !accepted.SetEquals(current.AcceptedTerms))
            {
                state = state with { Snapshot = current with { AcceptedTerms = accepted } };
            }

            // What is still loading changes without a new bundle, and matters most while there is none (ENG-14).
            if (state.Snapshot is { } data && await PricingData.ReadLoadingAsync(connection) is var loading && !loading.SetEquals(data.Loading))
            {
                state = state with { Snapshot = data with { Loading = loading } };
            }

            Volatile.Write(ref _state, state);
            if (newest is not null)
            {
                await RefreshListsAsync(connection);
            }

            return false;
        }

        // At the start someone may be waiting, so releases are read side by side. Later the bundle in use still answers, and
        // reading one at a time keeps the memory of holding two bundles down (ENG-08).
        var releases = await BundledReleases.ReadAsync(connection, newest.Value, held?.Snapshot is null ? ReleasesAtStart : 1);
        var snapshot = await PricingData.ReadAsync(connection, releases) with { Bundle = newest.Value };
        Volatile.Write(ref _state, new State(snapshot, catalog) { Releases = releases.Key });
        return true;
    }

    /// <summary>
    /// Prices with the payment modifiers and code lists as an Admin confirmed them last, without waiting for the next bundle:
    /// they are no part of one (ADR 0021).
    /// </summary>
    public async Task RefreshListsAsync(NpgsqlConnection connection)
    {
        var (lists, changed) = await PricingData.ReadPaymentModifiersAsync(connection);
        if (Volatile.Read(ref _state) is { Snapshot: { } current } state && !Same(current, lists, changed))
        {
            Volatile.Write(ref _state, state with { Snapshot = current with { PaymentModifiers = lists, PaymentModifiersChanged = changed } });
        }
    }

    private static bool Same(Snapshot data, IReadOnlyDictionary<string, IReadOnlyList<string>> lists, IReadOnlySet<string> changed) =>
        data.PaymentModifiers.Count == lists.Count && data.PaymentModifiersChanged.SetEquals(changed)
        && lists.All(l => data.PaymentModifiers.TryGetValue(l.Key, out var held) && held.SequenceEqual(l.Value));

    /// <summary>Prices with this snapshot from now on, as a refresh would.</summary>
    public void Use(Snapshot snapshot, DataCatalog? catalog = null) => Volatile.Write(ref _state, new State(snapshot, catalog));

    /// <summary>The snapshot a request names: a bundle to replay, a cutoff day, or neither for the newest.</summary>
    public async Task<Snapshot> ForAsync(long? bundle, DateOnly? cutoff)
    {
        // One read of the state, so a refresh in between can never mix two bundles.
        var state = Volatile.Read(ref _state);
        var current = state?.Snapshot ?? throw SnapshotUnavailableException.AtStart();
        if ((bundle is null || bundle == current.Bundle) && cutoff is null)
        {
            return current;
        }

        if (bundle is { } id)
        {
            var key = $"bundle {id}";
            var task = Cached(key);
            if (task is null)
            {
                // An unknown bundle never takes a place in the cache.
                if (!await ExistsAsync(id))
                {
                    throw new UnknownBundleException();
                }

                task = Add(key, async () =>
                {
                    await using var connection = await database.OpenConnectionAsync();
                    return await PricingData.ReadAsync(connection, id);
                });
            }

            return LicensedAsNow(await task, current);
        }

        if (cutoff > FutureCutoffException.Latest(clock.GetUtcNow()))
        {
            throw new FutureCutoffException();
        }

        // Every cutoff request resolves its releases with a few small queries, and returns its connection before it
        // waits on anything. Only a set of releases not yet held is read in full, on the read's own connection, so the
        // requests sharing that read neither hold connections nor depend on the one that started it.
        var day = cutoff!.Value;
        PublishedBy published;
        await using (var resolving = await database.OpenConnectionAsync())
        {
            published = await PricingData.ResolveAsync(resolving, day);
        }

        var held = $"releases {published.Releases}";
        var data = published.Releases == state.Releases ? current : await (Cached(held) ?? Add(held, async () =>
        {
            await using var own = await database.OpenConnectionAsync();
            var same = await BundledReleases.PublishedByAsync(own, day);
            return same.Key == published.Releases
                ? await PricingData.ReadAsync(own, same)
                : throw new SnapshotUnavailableException("Data was published while it was read. Try again.");
        }));
        return published.Label(LicensedAsNow(data, current));
    }

    // Licenses and a contractor's terms apply as they stand now, whatever bundle or day is priced (CPT-10, CPT-11, CPT-12).
    private static Snapshot LicensedAsNow(Snapshot data, Snapshot current) =>
        (data.CptContent, data.DentalContent, data.TaxonomyContent) == (current.CptContent, current.DentalContent, current.TaxonomyContent)
        && data.AcceptedTerms.SetEquals(current.AcceptedTerms) && data.Loading.SetEquals(current.Loading) && Same(data, current.PaymentModifiers, current.PaymentModifiersChanged)
            ? data
            : data with
            {
                CptContent = current.CptContent,
                DentalContent = current.DentalContent,
                TaxonomyContent = current.TaxonomyContent,
                AcceptedTerms = current.AcceptedTerms,
                Loading = current.Loading,
                PaymentModifiers = current.PaymentModifiers,
                PaymentModifiersChanged = current.PaymentModifiersChanged,
            };

    private Task<Snapshot>? Cached(string key)
    {
        lock (_gate)
        {
            var found = _older.FirstOrDefault(o => o.Key == key);
            if (found.Snapshot is null || Failed(found.Snapshot))
            {
                return null;
            }

            _older.Remove(found);
            _older.AddFirst(found);
            return found.Snapshot;
        }
    }

    private Task<Snapshot> Add(string key, Func<Task<Snapshot>> read)
    {
        lock (_gate)
        {
            var found = _older.FirstOrDefault(o => o.Key == key);
            if (found.Snapshot is { } held && !Failed(held))
            {
                return held;
            }

            // Refused before it takes a place, so a refusal never pushes out a snapshot that works; never queued.
            if (!_reads.Wait(0))
            {
                throw new SnapshotUnavailableException("Older data is being read for other requests. Try again shortly.");
            }

            if (found.Snapshot is not null)
            {
                _older.Remove(found);
            }

            // Nothing is pushed out until the read succeeds, so a read that fails costs no snapshot that works.
            var task = ReadHeldAsync(key, read);
            _older.AddFirst((key, task));
            return task;
        }
    }

    private async Task<bool> ExistsAsync(long id)
    {
        await using var connection = await database.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT FROM release.bundle WHERE id = @id)", new { id });
    }

    // Faulted or canceled: never served, and never kept.
    private static bool Failed(Task<Snapshot> task) => task.IsCompleted && !task.IsCompletedSuccessfully;

    // Holds one of the read places until the read ends. A read that fails leaves the cache at once, so it never takes
    // the place of a snapshot that works.
    private async Task<Snapshot> ReadHeldAsync(string key, Func<Task<Snapshot>> read)
    {
        try
        {
            // Off the caller's stack, so the read never runs, or fails, inside the lock it was started under.
            await Task.Yield();
            var snapshot = await read();
            lock (_gate)
            {
                // Kept: the two most recently used that have been read, this one included. A read still running is
                // not counted, so one that later fails has pushed nothing out.
                var finished = _older.Count(o => o.Snapshot.IsCompleted) + 1;
                for (var last = _older.Last; finished > OlderKept && last is not null;)
                {
                    var before = last.Previous;
                    if (last.Value.Snapshot.IsCompleted)
                    {
                        _older.Remove(last);
                        finished--;
                    }

                    last = before;
                }
            }

            return snapshot;
        }
        catch
        {
            lock (_gate)
            {
                // While this read runs, it is the only entry for its key: Add replaces only a failed one.
                var found = _older.FirstOrDefault(o => o.Key == key);
                if (found.Snapshot is not null)
                {
                    _older.Remove(found);
                }
            }

            throw;
        }
        finally
        {
            // At shutdown the places may be gone before a read ends; its own outcome still stands.
            try
            {
                _reads.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _reads.Dispose();

    private sealed record State(Snapshot? Snapshot, DataCatalog? Catalog, bool Empty = false)
    {
        /// <summary>The releases the newest bundle holds, so a cutoff that resolves to them reuses it.</summary>
        public string? Releases { get; init; }
    }
}

/// <summary>A cutoff day after today: nothing can have been published by then that is not published now.</summary>
public sealed class FutureCutoffException() : Exception("Use today or an earlier day: data published after today doesn't exist yet.")
{
    /// <summary>
    /// The latest cutoff: the day it is somewhere on Earth, at UTC+14, so that a user's own today is never refused.
    /// The web app checks the same day (field-checks.ts).
    /// </summary>
    public static DateOnly Latest(DateTimeOffset now) => DateOnly.FromDateTime(now.ToUniversalTime().AddHours(14).UtcDateTime);
}

/// <summary>A bundle ID that names no bundle.</summary>
public sealed class UnknownBundleException() : Exception("No bundle has this ID.");
