using System.Collections.Frozen;
using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Catalog;

/// <summary>The codes and places of some releases, read into memory. Releases never change, so this does not either.</summary>
public sealed class ReferenceData
{
    private ReferenceData()
    {
    }

    public required Dataset<CodeSet> Codes { get; init; }

    public required Dataset<Places> Places { get; init; }

    public required Dataset<EquipmentAreas> Equipment { get; init; }

    /// <summary>ZIP codes that earn a physician the primary care bonus, and where CMS lists them.</summary>
    public required Dataset<FrozenDictionary<string, FileRow>> PrimaryCareShortage { get; init; }

    /// <summary>ZIP codes that earn a psychiatrist the mental health bonus, and where CMS lists them.</summary>
    public required Dataset<FrozenDictionary<string, FileRow>> MentalHealthShortage { get; init; }

    /// <summary>The newest bundle; null before anything is published.</summary>
    public static async Task<long?> NewestAsync(NpgsqlConnection connection) =>
        await connection.ExecuteScalarAsync<long?>("SELECT max(id) FROM release.bundle");

    public static async Task<ReferenceData> ReadAsync(BundledReleases releases)
    {
        // The ZIP codes take longest, so at a start of Breaking B they go first and the rest is read beside them.
        var places = await releases.StartAsync("zip-locality", ReadPlacesAsync);
        var codes = await releases.StartAsync("hcpcs", ReadCodesAsync);
        var equipment = await releases.StartAsync("dmepos", ReadEquipmentAsync);
        var mentalHealth = await releases.StartAsync("hpsa-mental-health", ReadShortageAsync);
        var primaryCare = await releases.StartAsync("hpsa-primary-care", ReadShortageAsync);
        return new()
        {
            Codes = await codes,
            Equipment = await equipment,
            MentalHealthShortage = await mentalHealth,
            Places = await places,
            PrimaryCareShortage = await primaryCare,
        };
    }

    private static async Task<CodeSet> ReadCodesAsync(NpgsqlConnection connection, Guid release)
    {
        var codes = await connection.QueryAsync<CodeRow>(
            """
            SELECT code AS Code, short_description AS ShortDescription, long_description AS LongDescription, coverage AS Coverage,
              pricing AS Pricing, multiple_pricing AS MultiplePricing, added AS Added, last_day AS LastDay,
              artifact_id AS Artifact, source_member AS Member, source_row AS Row
            FROM ref.hcpcs_code WHERE release_id = @release
            """,
            new { release });
        var modifiers = await connection.QueryAsync<CodeRow>(
            """
            SELECT modifier AS Code, short_description AS ShortDescription, long_description AS LongDescription, coverage AS Coverage,
              added AS Added, last_day AS LastDay, artifact_id AS Artifact, source_member AS Member, source_row AS Row
            FROM ref.hcpcs_modifier WHERE release_id = @release
            """,
            new { release });
        return new CodeSet(Entries("hcpcs_code", codes), Entries("hcpcs_modifier", modifiers));

        static IEnumerable<CodeEntry> Entries(string table, IEnumerable<CodeRow> rows)
        {
            var files = new SourceFiles(table);
            return rows.Select(r => new CodeEntry
            {
                Code = r.Code,
                ShortDescription = r.ShortDescription,
                LongDescription = r.LongDescription,
                Coverage = r.Coverage,
                Pricing = r.Pricing,
                MultiplePricing = r.MultiplePricing,
                Added = r.Added,
                LastDay = r.LastDay,
                Row = files.Row(r.Artifact, r.Member, r.Row),
            });
        }
    }

    private static async Task<EquipmentAreas> ReadEquipmentAsync(NpgsqlConnection connection, Guid release)
    {
        var rural = await connection.QueryAsync<(string Zip, Guid Artifact, string Member, int Row)>(
            "SELECT zip, artifact_id, source_member, source_row FROM ref.dmepos_rural_zip WHERE release_id = @release", new { release });
        var areas = await connection.QueryAsync<(string Zip, string Name, string FullName, Guid Artifact, string Member, int Row)>(
            "SELECT zip, area, area_name, artifact_id, source_member, source_row FROM ref.dmepos_area_zip WHERE release_id = @release", new { release });
        var (ruralFiles, areaFiles) = (new SourceFiles("dmepos_rural_zip"), new SourceFiles("dmepos_area_zip"));
        return new EquipmentAreas(
            rural.Select(r => (r.Zip, ruralFiles.Row(r.Artifact, r.Member, r.Row))),
            areas.Select(a => (a.Zip, new EquipmentArea(a.Name, a.FullName), areaFiles.Row(a.Artifact, a.Member, a.Row))));
    }

    private static async Task<Places> ReadPlacesAsync(NpgsqlConnection connection, Guid release)
    {
        // The same few thousand places over and over.
        var known = new Dictionary<Place, Place>();
        Place Same(Place place) => known.TryGetValue(place, out var same) ? same : known[place] = place;

        var files = new SourceFiles("zip_locality");
        var zips = await connection.QueryAsync<ZipRow>(
            """
            SELECT zip AS Zip, state AS State, contractor AS Contractor, locality AS Locality, area AS Area, extension = 'used' AS Split,
              artifact_id AS Artifact, source_member AS Member, source_row AS Row
            FROM ref.zip_locality WHERE release_id = @release
            """,
            new { release });
        var extendedFiles = new SourceFiles("zip_plus_four");
        var extended = connection.Query<(string Zip, string PlusFour, string State, string Contractor, string Locality, string Area, Guid Artifact, string Member, int Row)>(
            "SELECT zip, plus_four, state, contractor, locality, area, artifact_id, source_member, source_row FROM ref.zip_plus_four WHERE release_id = @release",
            new { release },
            buffered: false,
            commandTimeout: 0);
        return new Places(
            zips.Select(z => (z.Zip, Same(new Place(State(z.State), z.Contractor, z.Locality, z.Area)), z.Split, files.Row(z.Artifact, z.Member, z.Row))),
            extended.Select(s => (s.Zip, s.PlusFour, Same(new Place(State(s.State), s.Contractor, s.Locality, s.Area)), extendedFiles.Row(s.Artifact, s.Member, s.Row))));
    }

    /// <summary>
    /// One ZIP code's place on a day by the newest bundle, from the database, for before that bundle is in memory: whether it
    /// has a file for the day, and the place, which is null when the file does not list the ZIP code.
    /// </summary>
    public static async Task<(bool HasFile, Place? Place)> LocateAsync(NpgsqlConnection connection, string zip, DateOnly day)
    {
        var release = await connection.ExecuteScalarAsync<Guid?>(
            """
            SELECT b.release_id FROM release.bundle_release b JOIN release.release r ON r.id = b.release_id
            WHERE b.bundle_id = (SELECT max(id) FROM release.bundle) AND r.dataset_id = 'zip-locality' AND b.serves @> @day::date
            """,
            new { day });
        if (release is null)
        {
            return (false, null);
        }

        var rows = await connection.QueryAsync<(string State, string Contractor, string Locality, string Area)>(
            "SELECT state, contractor, locality, area FROM ref.zip_locality WHERE release_id = @release AND zip = @zip", new { release, zip });
        return (true, rows.Select(z => new Place(State(z.State), z.Contractor, z.Locality, z.Area)).SingleOrDefault());
    }

    // The ZIP code files divide two states between contractors. CMS's other files do not: the equipment
    // files have the same ZIP codes under KS and MO.
    private static string State(string published) => published switch
    {
        "EK" or "WK" => "KS",
        "EM" or "WM" => "MO",
        _ => published,
    };

    private static async Task<FrozenDictionary<string, FileRow>> ReadShortageAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("hpsa_zip");
        var rows = await connection.QueryAsync<(string Zip, Guid Artifact, string Member, int Row)>(
            "SELECT zip, artifact_id, source_member, source_row FROM ref.hpsa_zip WHERE release_id = @release", new { release });
        return rows.ToFrozenDictionary(r => r.Zip, r => files.Row(r.Artifact, r.Member, r.Row));
    }

    private sealed class CodeRow
    {
        public string Code { get; init; } = string.Empty;

        public string? ShortDescription { get; init; }

        public string? LongDescription { get; init; }

        public string? Coverage { get; init; }

        public string? Pricing { get; init; }

        public string? MultiplePricing { get; init; }

        public DateOnly Added { get; init; }

        public DateOnly? LastDay { get; init; }

        public Guid Artifact { get; init; }

        public string Member { get; init; } = string.Empty;

        public int Row { get; init; }
    }

    private sealed class ZipRow
    {
        public string Zip { get; init; } = string.Empty;

        public string State { get; init; } = string.Empty;

        public string Contractor { get; init; } = string.Empty;

        public string Locality { get; init; } = string.Empty;

        public string Area { get; init; } = string.Empty;

        public bool Split { get; init; }

        public Guid Artifact { get; init; }

        public string Member { get; init; } = string.Empty;

        public int Row { get; init; }
    }
}
