using System.Globalization;
using BreakingB.Accuracy.Tests;
using BreakingB.Engine;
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

        _data = Complete(await Sample.LoadAsync(
            "dmepos",
            Page,
            "DME26-D",
            ("DMEPOS_OCT.txt", Report.Read("dme26-d-text.txt")),
            ("Former CBA Fee Schedule File - OCT2026.csv", Report.Read("dme26-d-area.csv")),
            ("Former CBA National Mail-Order DTS Fee Schedule - OCT2026.csv", Report.Read("dme26-d-mail-order.csv")),
            ("DME Rural Zip Code Quarter 4 2026.csv", Lines("STATE,DMEPOS RURAL ZIP CODE,YEAR/QTR", states.Select(s => $"{s},{_zips[$"{s} rural"]},202604"))),
            ("Former CBA ZIP Code File - OCT2026.csv", Lines(
                "CBA State,CBA ZIP Code,CBA Name Short,CBA Name,Year/Qtr", areas.Select(a => $"{a[^2..]},{_zips[a]},\"{a}\",\"{a}\",202604")))));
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
        return Sample.Price(line, _data).Amounts[AmountKind.FeeSchedule].Value;
    }

    private static string Lines(string header, IEnumerable<string> rows) => string.Join("\r\n", rows.Prepend(header)) + "\r\n";

    private Snapshot Complete(Snapshot data)
    {
        var rates = data.Equipment.Releases.Single().Data.Rates;
        var places = new Places(_zips.Select(z => (z.Value, new Place(State(z.Key), string.Empty, string.Empty, "urban"), false, Sample.MadeUpRow)), []);
        return data with
        {
            Codes = Sample.Codes(rates.Items.Keys, rates.Modifiers),
            Places = Sample.MadeUp("zip-locality", places),
        };

        static string State(string place) => place.Contains(',', StringComparison.Ordinal) ? place[^2..] : place[..2];
    }
}
