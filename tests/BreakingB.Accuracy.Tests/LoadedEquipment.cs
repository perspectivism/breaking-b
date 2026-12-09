using System.Globalization;
using System.Text;
using BreakingB.Accuracy.Tests;
using BreakingB.Engine;
using BreakingB.Ingestion.Tests;
using BreakingB.Pricing;
using Npgsql;
using Xunit;

[assembly: AssemblyFixture(typeof(LoadedEquipment))]

namespace BreakingB.Accuracy.Tests;

/// <summary>A sample of DME26-D, loaded as ingestion loads it. The ZIP codes are made up.</summary>
public sealed class LoadedEquipment : IAsyncLifetime
{
    private const string Page = "https://www.cms.gov/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule";

    private readonly Dictionary<string, string> _zips = [];
    private Snapshot _data = null!;

    public async ValueTask InitializeAsync()
    {
        var states = Report.Rows("dme26-d-grid.csv").Select(r => r["State"]).Distinct().ToList();
        var areas = Report.Rows("dme26-d-area-expected.csv").Select(r => r["Area"]).Distinct().ToList();
        foreach (var place in states.Concat(states.Select(s => $"{s} rural")).Concat(areas))
        {
            _zips.Add(place, (_zips.Count + 1).ToString("D5", CultureInfo.InvariantCulture));
        }

        await using var bench = await Bench.CreateAsync("dmepos");
        bench.Cms.File("/files/zip/dme26-d.zip", Files.Zip(
            ("padding", new byte[100_000]),
            Member("DMEPOS_OCT.txt", Report.Read("dme26-d-text.txt")),
            Member("Former CBA Fee Schedule File - OCT2026.csv", Report.Read("dme26-d-area.csv")),
            Member("Former CBA National Mail-Order DTS Fee Schedule - OCT2026.csv", Report.Read("dme26-d-mail-order.csv")),
            Member("DME Rural Zip Code Quarter 4 2026.csv", Lines("STATE,DMEPOS RURAL ZIP CODE,YEAR/QTR", states.Select(s => $"{s},{_zips[$"{s} rural"]},202604"))),
            Member("Former CBA ZIP Code File - OCT2026.csv", Lines(
                "CBA State,CBA ZIP Code,CBA Name Short,CBA Name,Year/Qtr", areas.Select(a => $"{a[^2..]},{_zips[a]},\"{a}\",\"{a}\",202604")))));
        bench.Cms.Links(Page, ("DME26-D", "/files/zip/dme26-d.zip"));
        await bench.CheckAsync();
        Assert.Equal("published", await bench.StatusAsync("DME26-D"));
        await using var connection = await bench.Database.Source.OpenConnectionAsync();
        _data = Complete(await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle")));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The amount for one unit, in the first month if it is rented; null when Breaking B gives none.</summary>
    /// <param name="place">A state, a state's rural ZIP codes ("AL rural"), or a former bidding area.</param>
    public decimal? Price(string code, IEnumerable<string> modifiers, string place)
    {
        var line = new LineRequest
        {
            Id = "1",
            Code = code,
            Modifiers = [.. modifiers.Where(m => m.Length > 0)],
            DateOfService = new DateOnly(2026, 11, 15),
            RentalMonth = modifiers.Contains("RR") ? 1 : null,
            Units = 1,
            Zip = _zips[place],
        };
        var result = PricingEngine.Standard.Price(new PricingRequest { Lines = [line] }, _data);
        Assert.Empty(result.Problems);
        return Assert.Single(Assert.Single(result.Requested!.Lines).Estimates).Amounts[AmountKind.FeeSchedule].Value;
    }

    private static (string Name, byte[] Content) Member(string name, string content) => (name, Encoding.UTF8.GetBytes(content));

    private static string Lines(string header, IEnumerable<string> rows) => string.Join("\r\n", rows.Prepend(header)) + "\r\n";

    // The code set and ZIP codes are other datasets: here, every code and modifier of the sample is valid.
    private Snapshot Complete(Snapshot data)
    {
        var rates = data.Equipment.Releases.Single().Data.Rates;
        IReadOnlyList<DateRange> dates = [new(new DateOnly(2026, 10, 1), new DateOnly(2027, 1, 1))];
        var row = new FileRow(new SourceFile(Guid.Empty, "made_up", "made up"), 1);
        var codes = new CodeSet(rates.Items.Keys.Select(Entry), rates.Modifiers.Select(Entry));
        var places = new Places(_zips.Select(z => (z.Value, new Place(State(z.Key), string.Empty, string.Empty, "urban"), false, row)), []);
        return data with
        {
            Codes = data.Codes with { Releases = [new(Guid.Empty, "made up", dates, codes)] },
            Places = data.Places with { Releases = [new(Guid.Empty, "made up", dates, places)] },
        };

        CodeEntry Entry(string code) => new() { Code = code, Added = DateOnly.MinValue, Row = row };

        static string State(string place) => place.Contains(',', StringComparison.Ordinal) ? place[^2..] : place[..2];
    }
}
