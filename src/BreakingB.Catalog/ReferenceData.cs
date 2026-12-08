using System.Collections.Frozen;
using Dapper;
using Npgsql;

namespace BreakingB.Catalog;

/// <summary>A release in a bundle, with what was read from it.</summary>
/// <param name="Serves">The dates of service it prices, each from the first up to, not including, the second.</param>
public sealed record Served<T>(Guid Release, string Name, IReadOnlyList<(DateOnly From, DateOnly Until)> Serves, T Data);

/// <summary>The codes and places of one bundle, read into memory. A bundle never changes, so this does not either.</summary>
public sealed class ReferenceData
{
    private ReferenceData(long bundle) => Bundle = bundle;

    public long Bundle { get; }

    public IReadOnlyList<Served<CodeSet>> Codes { get; private init; } = [];

    public IReadOnlyList<Served<Places>> Places { get; private init; } = [];

    public IReadOnlyList<Served<EquipmentAreas>> Equipment { get; private init; } = [];

    /// <summary>ZIP codes that earn a physician the primary care bonus.</summary>
    public IReadOnlyList<Served<FrozenSet<string>>> PrimaryCareShortage { get; private init; } = [];

    /// <summary>ZIP codes that earn a psychiatrist the mental health bonus.</summary>
    public IReadOnlyList<Served<FrozenSet<string>>> MentalHealthShortage { get; private init; } = [];

    /// <summary>The release that prices the date, if one is loaded.</summary>
    public static Served<T>? On<T>(IEnumerable<Served<T>> releases, DateOnly day) =>
        releases.FirstOrDefault(r => r.Serves.Any(s => s.From <= day && day < s.Until));

    /// <summary>The newest bundle; null before anything is published.</summary>
    public static async Task<long?> NewestAsync(NpgsqlConnection connection) =>
        await connection.ExecuteScalarAsync<long?>("SELECT max(id) FROM release.bundle");

    /// <param name="bundle">From <see cref="NewestAsync"/>.</param>
    public static async Task<ReferenceData> ReadAsync(NpgsqlConnection connection, long bundle)
    {
        var served = (await connection.QueryAsync<(string Dataset, Guid Id, string Name, DateOnly From, DateOnly Until)>(
            """
            SELECT r.dataset_id, r.id, r.name, lower(span), upper(span)
            FROM release.bundle_release b JOIN release.release r ON r.id = b.release_id CROSS JOIN LATERAL unnest(b.serves) span
            WHERE b.bundle_id = @bundle ORDER BY lower(span)
            """,
            new { bundle })).ToList();
        return new ReferenceData(bundle)
        {
            Codes = await EachAsync("hcpcs", ReadCodesAsync),
            Equipment = await EachAsync("dmepos", ReadEquipmentAsync),
            MentalHealthShortage = await EachAsync("hpsa-mental-health", ReadShortageAsync),
            Places = await EachAsync("zip-locality", ReadPlacesAsync),
            PrimaryCareShortage = await EachAsync("hpsa-primary-care", ReadShortageAsync),
        };

        async Task<IReadOnlyList<Served<T>>> EachAsync<T>(string dataset, Func<NpgsqlConnection, Guid, Task<T>> read)
        {
            var releases = new List<Served<T>>();
            foreach (var spans in served.Where(s => s.Dataset == dataset).GroupBy(s => (s.Id, s.Name)))
            {
                releases.Add(new(spans.Key.Id, spans.Key.Name, [.. spans.Select(s => (s.From, s.Until))], await read(connection, spans.Key.Id)));
            }

            return releases;
        }
    }

    private static async Task<CodeSet> ReadCodesAsync(NpgsqlConnection connection, Guid release)
    {
        var codes = await connection.QueryAsync<CodeEntry>(
            """
            SELECT code AS Code, short_description AS ShortDescription, long_description AS LongDescription, coverage AS Coverage,
              pricing AS Pricing, multiple_pricing AS MultiplePricing, added AS Added, last_day AS LastDay
            FROM ref.hcpcs_code WHERE release_id = @release
            """,
            new { release });
        var modifiers = await connection.QueryAsync<CodeEntry>(
            """
            SELECT modifier AS Code, short_description AS ShortDescription, long_description AS LongDescription, coverage AS Coverage,
              added AS Added, last_day AS LastDay
            FROM ref.hcpcs_modifier WHERE release_id = @release
            """,
            new { release });
        return new CodeSet(codes, modifiers);
    }

    private static async Task<EquipmentAreas> ReadEquipmentAsync(NpgsqlConnection connection, Guid release)
    {
        var rural = await connection.QueryAsync<string>("SELECT zip FROM ref.dmepos_rural_zip WHERE release_id = @release", new { release });
        var areas = await connection.QueryAsync<(string Zip, string Name, string FullName)>(
            "SELECT zip, area, area_name FROM ref.dmepos_area_zip WHERE release_id = @release", new { release });
        return new EquipmentAreas(rural, areas.Select(a => (a.Zip, new EquipmentArea(a.Name, a.FullName))));
    }

    private static async Task<Places> ReadPlacesAsync(NpgsqlConnection connection, Guid release)
    {
        // The same few thousand places over and over.
        var known = new Dictionary<Place, Place>();
        Place Same(Place place) => known.TryGetValue(place, out var same) ? same : known[place] = place;

        var zips = await connection.QueryAsync<(string Zip, string State, string Contractor, string Locality, string Area, bool Split)>(
            "SELECT zip, state, contractor, locality, area, extension = 'used' FROM ref.zip_locality WHERE release_id = @release", new { release });
        var extended = connection.Query<(string Zip, string PlusFour, string State, string Contractor, string Locality, string Area)>(
            "SELECT zip, plus_four, state, contractor, locality, area FROM ref.zip_plus_four WHERE release_id = @release",
            new { release },
            buffered: false,
            commandTimeout: 0);
        return new Places(
            zips.Select(z => (z.Zip, Same(new Place(State(z.State), z.Contractor, z.Locality, z.Area)), z.Split)),
            extended.Select(s => (s.Zip, s.PlusFour, Same(new Place(State(s.State), s.Contractor, s.Locality, s.Area)))));
    }

    // The ZIP code files divide two states between contractors. CMS's other files do not: the equipment
    // files have the same ZIP codes under KS and MO.
    private static string State(string published) => published switch
    {
        "EK" or "WK" => "KS",
        "EM" or "WM" => "MO",
        _ => published,
    };

    private static async Task<FrozenSet<string>> ReadShortageAsync(NpgsqlConnection connection, Guid release) =>
        (await connection.QueryAsync<string>("SELECT zip FROM ref.hpsa_zip WHERE release_id = @release", new { release })).ToFrozenSet();
}
