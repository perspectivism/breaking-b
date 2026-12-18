using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Catalog;

/// <summary>The releases to price with, and the dates each one prices (ING-19).</summary>
public sealed class BundledReleases
{
    private readonly NpgsqlConnection _connection;
    private readonly IReadOnlyList<Entry> _entries;
    private readonly IReadOnlyDictionary<string, string> _titles;

    private BundledReleases(NpgsqlConnection connection, IReadOnlyList<Entry> entries, IReadOnlyDictionary<string, string> titles) =>
        (_connection, _entries, _titles) = (connection, entries, titles);

    /// <summary>The releases of a bundle.</summary>
    public static Task<BundledReleases> ReadAsync(NpgsqlConnection connection, long bundle) => ReadAsync(
        connection,
        """
        SELECT r.dataset_id AS Dataset, r.id AS Id, r.name AS Name, lower(span) AS From, upper(span) AS Until
        FROM release.bundle_release b JOIN release.release r ON r.id = b.release_id CROSS JOIN LATERAL unnest(b.serves) span
        WHERE b.bundle_id = @bundle ORDER BY lower(span)
        """,
        new { bundle });

    /// <summary>The loaded releases their publishers had published by a day.</summary>
    public static Task<BundledReleases> PublishedByAsync(NpgsqlConnection connection, DateOnly cutoff) => ReadAsync(
        connection,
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
        foreach (var spans in _entries.Where(e => e.Dataset == dataset).GroupBy(e => (e.Id, e.Name)))
        {
            releases.Add(new(spans.Key.Id, spans.Key.Name, [.. spans.Select(s => new DateRange(s.From, s.Until))], await read(_connection, spans.Key.Id)));
        }

        return new Dataset<T>(dataset, _titles.GetValueOrDefault(dataset, dataset), releases);
    }

    /// <summary>Reads one of the releases again, as another dataset's data.</summary>
    public Task<T> ReadAsync<T>(Guid release, Func<NpgsqlConnection, Guid, Task<T>> read) => read(_connection, release);

    private static async Task<BundledReleases> ReadAsync(NpgsqlConnection connection, string query, object parameters)
    {
        var entries = await connection.QueryAsync<Entry>(query, parameters);
        var titles = await connection.QueryAsync<(string Id, string Title)>("SELECT id, title FROM release.dataset");
        return new BundledReleases(connection, [.. entries], titles.ToDictionary(t => t.Id, t => t.Title));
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
