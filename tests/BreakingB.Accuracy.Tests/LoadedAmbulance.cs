using System.Globalization;
using BreakingB.Accuracy.Tests;
using BreakingB.Engine;
using BreakingB.Ingestion.Tests;
using Xunit;

[assembly: AssemblyFixture(typeof(LoadedAmbulance))]

namespace BreakingB.Accuracy.Tests;

/// <summary>A sample of the 2027 ambulance fee schedule. The ZIP codes are made up.</summary>
public sealed class LoadedAmbulance : IAsyncLifetime
{
    private readonly Dictionary<Place, string> _zips = [];
    private Snapshot _data = null!;

    public async ValueTask InitializeAsync()
    {
        var data = await Sample.LoadAsync("ambulance", FakeCms.AmbulancePage, "CY 2027 File (ZIP)", (Files.AmbulanceMember, Report.Read("ambulance-2027.csv")));
        foreach (var row in Report.Rows("ambulance-2027-expected.csv"))
        {
            foreach (var area in new[] { "rural", "super_rural", "urban" })
            {
                _zips.TryAdd(In(row, area), (_zips.Count + 1).ToString("D5", CultureInfo.InvariantCulture));
            }
        }

        _data = data with
        {
            Codes = Sample.Codes(data.Ambulance.Releases.Single().Data.Codes, []),
            Places = Sample.MadeUp("zip-locality", new Places(_zips.Select(z => (z.Value, z.Key, false, Sample.MadeUpRow)), [])),
        };
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The fee schedule amount for one transport, or some miles.</summary>
    public decimal? Price(IReadOnlyDictionary<string, string> row, string area, decimal units = 1) => Sample.Price(
        new LineRequest { Id = "1", Code = row["HCPCS"], DateOfService = new DateOnly(2027, 1, 15), Units = units, Zip = _zips[In(row, area)] }, _data).Amounts[AmountKind.FeeSchedule].Value;

    private static Place In(IReadOnlyDictionary<string, string> row, string area) => new("XX", row["Contractor"], row["Locality"], area);
}
