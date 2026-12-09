using System.Collections.Frozen;
using BreakingB.Catalog;
using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Pricing;

/// <summary>Reads what the engine prices with.</summary>
public static class PricingData
{
    /// <summary>The releases of a bundle.</summary>
    public static async Task<Snapshot> ReadAsync(NpgsqlConnection connection, long bundle) =>
        await ReadAsync(connection, await BundledReleases.ReadAsync(connection, bundle)) with { Bundle = bundle };

    /// <summary>What CMS had published by a day, whenever Breaking B loaded it (ING-19).</summary>
    public static async Task<Snapshot> PublishedByAsync(NpgsqlConnection connection, DateOnly cutoff)
    {
        var first = await connection.ExecuteScalarAsync<DateOnly?>(
            "SELECT min(coalesce(publisher_date, (first_observed_at AT TIME ZONE 'UTC')::date)) FROM release.release WHERE status = 'published'");
        var leftOut = await connection.QueryAsync<(string Title, string Name, DateOnly FirstObserved, DateOnly From, DateOnly Until)>(
            """
            SELECT d.title, r.name, (r.first_observed_at AT TIME ZONE 'UTC')::date, lower(r.service_dates), upper(r.service_dates)
            FROM release.release r JOIN release.dataset d ON d.id = r.dataset_id
            WHERE r.status = 'published' AND r.publisher_date IS NULL AND (r.first_observed_at AT TIME ZONE 'UTC')::date > @cutoff
            ORDER BY d.title, r.id
            """,
            new { cutoff });
        var snapshot = await ReadAsync(connection, await BundledReleases.PublishedByAsync(connection, cutoff));
        return snapshot with
        {
            Cutoff = cutoff,
            FirstPublished = first > cutoff ? first : null,
            LeftOut = [.. leftOut.Select(l => new LeftOutRelease($"{l.Title}, {l.Name}", l.FirstObserved, new DateRange(l.From, l.Until)))],
            Policy = Policy.BuiltIn.PublishedBy(cutoff),
        };
    }

    private static async Task<Snapshot> ReadAsync(NpgsqlConnection connection, BundledReleases releases)
    {
        var reference = await ReferenceData.ReadAsync(releases);
        var areas = reference.Equipment.Releases.ToDictionary(r => r.Release, r => r.Data);
        return new Snapshot
        {
            Codes = reference.Codes,
            Equipment = await releases.EachAsync("dmepos", async (c, release) => new EquipmentRelease(await ReadEquipmentAsync(c, release), areas[release])),
            Held = await ReadHeldAsync(connection),
            Places = reference.Places,
        };
    }

    // The datasets with a held release at least as new as any published, and since when.
    private static async Task<IReadOnlyDictionary<string, DateOnly>> ReadHeldAsync(NpgsqlConnection connection)
    {
        var held = await connection.QueryAsync<(string Dataset, DateOnly Since)>(
            """
            SELECT r.dataset_id, min((e.at AT TIME ZONE 'UTC')::date)
            FROM release.release r
            CROSS JOIN LATERAL (SELECT max(at) AS at FROM release.release_event WHERE release_id = r.id AND to_status = 'held') e
            WHERE r.status = 'held' AND make_date(coalesce(r.stated_year, r.year), coalesce(r.month, 12), 1) >= coalesce(
              (SELECT max(lower(p.service_dates)) FROM release.release p WHERE p.dataset_id = r.dataset_id AND p.status = 'published'), '-infinity')
            GROUP BY r.dataset_id
            """);
        return held.ToDictionary(h => h.Dataset, h => h.Since);
    }

    private static async Task<EquipmentRates> ReadEquipmentAsync(NpgsqlConnection connection, Guid release)
    {
        var items = new Dictionary<(string Code, string Modifiers), Amounts>();
        var files = new SourceFiles("rate_dme");
        foreach (var r in await ReadAsync("modifier_2 AS Modifier2, state AS Place, category AS Category, CASE WHEN rural = 'yes' THEN base_fee END AS RuralFee, gap_fill = 'yes' AS GapFill", "rate_dme"))
        {
            var found = Item(r);
            found.Category = r.Category;
            found.States.Add(r.Place, Price(r, files));
        }

        files = new SourceFiles("rate_dme_area");
        foreach (var r in await ReadAsync("modifier_2 AS Modifier2, modifier_3 AS Modifier3, area AS Place", "rate_dme_area"))
        {
            Item(r).Areas.Add(r.Place, Price(r, files));
        }

        files = new SourceFiles("rate_dme_mail_order");
        foreach (var r in await ReadAsync("modifier_2 AS Modifier2, modifier_3 AS Modifier3, 'mail order' AS Place", "rate_dme_mail_order"))
        {
            Item(r).MailOrder = Price(r, files);
        }

        return new EquipmentRates(items.GroupBy(i => i.Key.Code).ToFrozenDictionary(
            code => code.Key,
            code => code.ToFrozenDictionary(i => i.Key.Modifiers, i => i.Value.Done(code.Select(o => o.Value.Category).FirstOrDefault(c => c is not null)))));

        Amounts Item(Row r)
        {
            var key = (r.Code, EquipmentRates.Key([r.Modifier, r.Modifier2, r.Modifier3]));
            return items.TryGetValue(key, out var found) ? found : items[key] = new Amounts();
        }

        static EquipmentPrice Price(Row r, SourceFiles files) => new(r.Place, r.Fee, r.RuralFee, r.GapFill, files.Row(r.Artifact, r.Member, r.Number));

        Task<IEnumerable<Row>> ReadAsync(string columns, string table) => connection.QueryAsync<Row>(
            $"SELECT code AS Code, modifier AS Modifier, {columns}, fee AS Fee, artifact_id AS Artifact, source_member AS Member, source_row AS Number FROM ref.{table} WHERE release_id = @release",
            new { release });
    }

    private sealed class Amounts
    {
        public string? Category { get; set; }

        public Dictionary<string, EquipmentPrice> States { get; } = [];

        public Dictionary<string, EquipmentPrice> Areas { get; } = [];

        public EquipmentPrice? MailOrder { get; set; }

        public EquipmentPrices Done(string? category) => new()
        {
            Category = Category ?? category ?? string.Empty,
            States = States.ToFrozenDictionary(),
            Areas = Areas.ToFrozenDictionary(),
            MailOrder = MailOrder,
        };
    }

    private sealed class Row
    {
        public string Code { get; init; } = string.Empty;

        public string Modifier { get; init; } = string.Empty;

        public string Modifier2 { get; init; } = string.Empty;

        public string Modifier3 { get; init; } = string.Empty;

        public string Place { get; init; } = string.Empty;

        public string? Category { get; init; }

        public decimal? Fee { get; init; }

        public decimal? RuralFee { get; init; }

        public bool GapFill { get; init; }

        public Guid Artifact { get; init; }

        public string Member { get; init; } = string.Empty;

        public int Number { get; init; }
    }
}
