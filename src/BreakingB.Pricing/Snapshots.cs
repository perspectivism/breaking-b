using BreakingB.Catalog;
using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Pricing;

/// <summary>Not ready to price: the first snapshot has not loaded, or the database is unavailable.</summary>
public sealed class SnapshotUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The data each pod prices with, held in memory (ENG-08, ADR 0008). The newest bundle is swapped in
/// whole, so a request sees one bundle or the next, never a mix. Older bundles, for replay, and what was
/// published by a cutoff day are read once and kept, a few at a time; at most two are read at once,
/// an unknown bundle never takes a place, and cutoff days that resolve to the same releases share one read.
/// </summary>
public sealed class Snapshots(NpgsqlDataSource database, TimeProvider clock) : IDisposable
{
    private const int OlderKept = 4;
    private const int ReadsAtOnce = 2;

    private readonly Lock _gate = new();
    private readonly LinkedList<(string Key, Task<Snapshot> Snapshot)> _older = [];
    private readonly SemaphoreSlim _reads = new(ReadsAtOnce);
    private State? _state;

    /// <summary>The newest bundle, or no data while nothing is published; null until the database is first read.</summary>
    public Snapshot? Current => Volatile.Read(ref _state)?.Snapshot;

    /// <summary>The database was read and holds no published bundle yet: ready, with nothing to price.</summary>
    public bool Empty => Volatile.Read(ref _state) is { Empty: true };

    /// <summary>The newest bundle, or why there is none.</summary>
    public Snapshot Require() => Current ?? throw new SnapshotUnavailableException("Data is still loading.");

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
            Volatile.Write(ref _state, newest is null ? new State(new Snapshot(), catalog, Empty: true) : held! with { Catalog = catalog });
            return false;
        }

        var releases = await BundledReleases.ReadAsync(connection, newest.Value);
        var snapshot = await PricingData.ReadAsync(connection, releases) with { Bundle = newest.Value };
        Volatile.Write(ref _state, new State(snapshot, catalog) { Releases = releases.Key });
        return true;
    }

    /// <summary>Prices with this snapshot from now on, as a refresh would.</summary>
    public void Use(Snapshot snapshot, DataCatalog? catalog = null) => Volatile.Write(ref _state, new State(snapshot, catalog));

    /// <summary>The snapshot a request names: a bundle to replay, a cutoff day, or neither for the newest.</summary>
    public async Task<Snapshot> ForAsync(long? bundle, DateOnly? cutoff)
    {
        var state = Volatile.Read(ref _state);
        var current = Require();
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

            return await task;
        }

        if (cutoff > DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))
        {
            throw new FutureCutoffException();
        }

        // Days that resolve to the same releases share their data, so each new day costs a query, not a read.
        await using var reading = await database.OpenConnectionAsync();
        return await PricingData.PublishedByAsync(reading, cutoff!.Value, releases =>
            releases.Key == state?.Releases ? Task.FromResult(current)
            : Cached($"releases {releases.Key}") ?? Add($"releases {releases.Key}", () => PricingData.ReadAsync(reading, releases)));
    }

    private Task<Snapshot>? Cached(string key)
    {
        lock (_gate)
        {
            var found = _older.FirstOrDefault(o => o.Key == key);
            if (found.Snapshot is null || found.Snapshot.IsFaulted)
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
            if (found.Snapshot is { IsFaulted: false })
            {
                return found.Snapshot;
            }

            if (found.Snapshot is not null)
            {
                _older.Remove(found);
            }

            var task = ReadLimitedAsync(read);
            _older.AddFirst((key, task));
            while (_older.Count > OlderKept)
            {
                _older.RemoveLast();
            }

            return task;
        }
    }

    private async Task<bool> ExistsAsync(long id)
    {
        await using var connection = await database.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT FROM release.bundle WHERE id = @id)", new { id });
    }

    // Refused rather than queued when both places are reading, so waiting requests never pile up.
    private async Task<Snapshot> ReadLimitedAsync(Func<Task<Snapshot>> read)
    {
        if (!await _reads.WaitAsync(0))
        {
            throw new SnapshotUnavailableException("Older data is being read for other requests. Try again shortly.");
        }

        try
        {
            return await read();
        }
        finally
        {
            _reads.Release();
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
public sealed class FutureCutoffException() : Exception("Use a day no later than today.");

/// <summary>A bundle ID that names no bundle.</summary>
public sealed class UnknownBundleException() : Exception("No bundle has this ID.");
