using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Catalog;

/// <summary>The releases to price with, and the dates each one prices (ING-19).</summary>
public sealed class BundledReleases
{
    // A dataset an update of Breaking B adds is not in the database until its first check.
    private static readonly Dictionary<string, string> BuiltInTitles = new Snapshot().Datasets.ToDictionary(d => d.Id, d => d.Title);

    private readonly NpgsqlConnection _connection;
    private readonly IReadOnlyList<Entry> _entries;
    private readonly IReadOnlyDictionary<string, string> _titles;

    // Null where releases are read one at a time, on the connection given.
    private readonly SemaphoreSlim? _turns;

    private BundledReleases(NpgsqlConnection connection, IReadOnlyList<Entry> entries, IReadOnlyDictionary<string, string> titles, SemaphoreSlim? turns) =>
        (_connection, _entries, _titles, _turns) = (connection, entries, titles, turns);

    /// <summary>
    /// The releases of a bundle. <paramref name="atOnce"/> of them are read side by side, each on one more
    /// connection, which is sooner and takes more memory while it lasts.
    /// </summary>
    public static Task<BundledReleases> ReadAsync(NpgsqlConnection connection, long bundle, int atOnce = 1) => ReadAsync(
        connection,
        atOnce,
        """
        SELECT r.dataset_id AS Dataset, r.id AS Id, r.name AS Name, lower(span) AS From, upper(span) AS Until
        FROM release.bundle_release b JOIN release.release r ON r.id = b.release_id CROSS JOIN LATERAL unnest(b.serves) span
        WHERE b.bundle_id = @bundle ORDER BY lower(span)
        """,
        new { bundle });

    /// <summary>The loaded releases their publishers had published by a day.</summary>
    public static Task<BundledReleases> PublishedByAsync(NpgsqlConnection connection, DateOnly cutoff) => ReadAsync(
        connection,
        1,
        """
        SELECT r.dataset_id AS Dataset, r.id AS Id, r.name AS Name, lower(span) AS From, upper(span) AS Until
        FROM release.active_releases(@cutoff) r CROSS JOIN LATERAL unnest(r.serves) span ORDER BY lower(span)
        """,
        new { cutoff });

    /// <summary>Names the releases and the dates each serves: two sets with one key price alike.</summary>
    public string Key => string.Join(';', _entries.Select(e => $"{e.Dataset}/{e.Id:N}/{e.From:yyyy-MM-dd}/{e.Until:yyyy-MM-dd}").Order(StringComparer.Ordinal));

    /// <summary>Every release of a dataset, with what <paramref name="read"/> makes of it.</summary>
    public async Task<Dataset<T>> EachAsync<T>(string dataset, Func<NpgsqlConnection, Guid, Task<T>> read)
    {
        var releases = new List<Served<T>>();
        foreach (var one in _entries.Where(e => e.Dataset == dataset).GroupBy(e => (e.Id, e.Name))
            .Select(spans => (spans.Key, Serves: spans.Select(s => new DateRange(s.From, s.Until)).ToList(), Data: _turns is null ? null : BesideAsync(_turns, spans.Key.Id, read)))
            .ToList())
        {
            releases.Add(new(one.Key.Id, one.Key.Name, one.Serves, await (one.Data ?? read(_connection, one.Key.Id))));
        }

        return new Dataset<T>(dataset, _titles.GetValueOrDefault(dataset) ?? BuiltInTitles.GetValueOrDefault(dataset, dataset), releases);
    }

    /// <summary>Starts to read a dataset and gives the read to wait for later. Where releases are read one at a time, it is done by then.</summary>
    public async Task<Task<Dataset<T>>> StartAsync<T>(string dataset, Func<NpgsqlConnection, Guid, Task<T>> read)
    {
        var reading = EachAsync(dataset, read);
        if (_turns is null)
        {
            await reading;
        }

        return reading;
    }

    // On a connection of its own, which shares the pool and the sign-in of the one it is copied from.
    private Task<T> BesideAsync<T>(SemaphoreSlim turns, Guid release, Func<NpgsqlConnection, Guid, Task<T>> read) => Task.Run(async () =>
    {
        await turns.WaitAsync();
        try
        {
            await using var own = (NpgsqlConnection)((ICloneable)_connection).Clone();
            await own.OpenAsync();
            return await read(own, release);
        }
        finally
        {
            turns.Release();
        }
    });

    /// <summary>Reads one of the releases again, as another dataset's data.</summary>
    public Task<T> ReadAsync<T>(Guid release, Func<NpgsqlConnection, Guid, Task<T>> read) => read(_connection, release);

    private static async Task<BundledReleases> ReadAsync(NpgsqlConnection connection, int atOnce, string query, object parameters)
    {
        var entries = await connection.QueryAsync<Entry>(query, parameters);
        var titles = await connection.QueryAsync<(string Id, string Title)>("SELECT id, title FROM release.dataset");
        return new BundledReleases(connection, [.. entries], titles.ToDictionary(t => t.Id, t => t.Title), atOnce > 1 ? new SemaphoreSlim(atOnce) : null);
    }

    private sealed record Entry
    {
        public required string Dataset { get; init; }

        public Guid Id { get; init; }

        public required string Name { get; init; }

        public DateOnly From { get; init; }

        public DateOnly Until { get; init; }
    }
}

/// <summary>Makes one object of each file, however many rows name it.</summary>
public sealed class SourceFiles(string table)
{
    private readonly Dictionary<(Guid, string), SourceFile> _known = [];

    public FileRow Row(Guid artifact, string member, int row)
    {
        if (!_known.TryGetValue((artifact, member), out var file))
        {
            _known[(artifact, member)] = file = new SourceFile(artifact, table, member);
        }

        return new FileRow(file, row);
    }
}
