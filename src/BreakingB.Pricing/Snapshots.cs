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
/// and an unknown bundle never takes a place.
/// </summary>
public sealed class Snapshots(NpgsqlDataSource database) : IDisposable
{
    private const int OlderKept = 4;
    private const int ReadsAtOnce = 2;

    private readonly Lock _gate = new();
    private readonly LinkedList<(string Key, Task<Snapshot> Snapshot)> _older = [];
    private readonly SemaphoreSlim _reads = new(ReadsAtOnce);
    private State? _state;

    /// <summary>The newest bundle; null until the first one loads, or while nothing is published.</summary>
    public Snapshot? Current => Volatile.Read(ref _state)?.Snapshot;

    /// <summary>The database was read and holds no published bundle yet: ready, with nothing to price.</summary>
    public bool Empty => Volatile.Read(ref _state) is { Snapshot: null };

    /// <summary>The newest bundle, or why there is none.</summary>
    public Snapshot Require() => Current ?? throw new SnapshotUnavailableException(Empty ? "No data has been published yet." : "Data is still loading.");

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
            Volatile.Write(ref _state, (held ?? new State(null, catalog)) with { Catalog = catalog });
            return false;
        }

        var snapshot = await PricingData.ReadAsync(connection, newest.Value);
        Volatile.Write(ref _state, new State(snapshot, catalog));
        return true;
    }

    /// <summary>Prices with this snapshot from now on, as a refresh would.</summary>
    public void Use(Snapshot snapshot, DataCatalog? catalog = null) => Volatile.Write(ref _state, new State(snapshot, catalog));

    /// <summary>The snapshot a request names: a bundle to replay, a cutoff day, or neither for the newest.</summary>
    public async Task<Snapshot> ForAsync(long? bundle, DateOnly? cutoff)
    {
        var current = Require();
        if ((bundle is null || bundle == current.Bundle) && cutoff is null)
        {
            return current;
        }

        if (bundle is { } id && !await ExistsAsync(id))
        {
            throw new UnknownBundleException();
        }

        var key = bundle is { } b ? $"bundle {b}" : $"cutoff {cutoff:yyyy-MM-dd}";
        Task<Snapshot> task;
        lock (_gate)
        {
            var found = _older.FirstOrDefault(o => o.Key == key);
            if (found.Snapshot is not null && !found.Snapshot.IsFaulted)
            {
                _older.Remove(found);
                task = found.Snapshot;
            }
            else
            {
                task = ReadAsync(bundle, cutoff);
                if (found.Snapshot is not null)
                {
                    _older.Remove(found);
                }
            }

            _older.AddFirst((key, task));
            while (_older.Count > OlderKept)
            {
                _older.RemoveLast();
            }
        }

        return await task;
    }

    private async Task<bool> ExistsAsync(long id)
    {
        await using var connection = await database.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT FROM release.bundle WHERE id = @id)", new { id });
    }

    private async Task<Snapshot> ReadAsync(long? bundle, DateOnly? cutoff)
    {
        await _reads.WaitAsync();
        try
        {
            await using var connection = await database.OpenConnectionAsync();
            return bundle is { } id
                ? await PricingData.ReadAsync(connection, id)
                : await PricingData.PublishedByAsync(connection, cutoff!.Value);
        }
        finally
        {
            _reads.Release();
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _reads.Dispose();

    private sealed record State(Snapshot? Snapshot, DataCatalog? Catalog);
}

/// <summary>A bundle ID that names no bundle.</summary>
public sealed class UnknownBundleException() : Exception("No bundle has this ID.");
