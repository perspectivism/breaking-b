using System.Globalization;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Expected amounts: the calendar year 2027 file at
/// https://www.cms.gov/medicare/payment/fee-schedules/ambulance/ambulance-fee-schedule-public-use-files,
/// retrieved 2026-12-08, and the formula in 42 CFR 414.610(c).
/// </summary>
public sealed class AmbulanceAccuracyTests(LoadedAmbulance ambulance)
{
    private const string GroundMiles = "A0425";

    private static readonly string[] AirMiles = ["A0435", "A0436"];
    private static readonly string[] AirTransports = ["A0430", "A0431"];

    private static IEnumerable<IReadOnlyDictionary<string, string>> Rows => Report.Rows("ambulance-2027-expected.csv");

    [Fact]
    [Trait("Req", "TST-02")]
    [Trait("Req", "TST-07")]
    [Trait("Rule", "ambulance.location")]
    public void Published_amounts_match()
    {
        var compared = new Comparison("ambulance", "published");
        foreach (var row in Rows)
        {
            // One ground mile in a rural area is among the first 17.
            var rural = Amount(row, row["HCPCS"] == GroundMiles ? "FirstMiles" : "Rural");
            compared.Add(Name(row, "urban"), Amount(row, "Urban"), ambulance.Price(row, "urban"));
            compared.Add(Name(row, "rural"), rural, ambulance.Price(row, "rural"));
            compared.Add(Name(row, "super rural"), Amount(row, "SuperRural") ?? rural, ambulance.Price(row, "super_rural"), counts: Amount(row, "SuperRural") is not null);
        }

        compared.Check();
    }

    // (c)(1)(ii), (c)(3) and (c)(5), with the increases through 2027 (91 FR 71690): mileage has no geographic adjustment.
    [Fact]
    [Trait("Req", "TST-02")]
    [Trait("Req", "TST-07")]
    [Trait("Rule", "ambulance.location")]
    [Trait("Rule", "ambulance.mileage")]
    public void Mileage_and_super_rural_amounts_follow_the_regulation()
    {
        var compared = new Comparison("ambulance", "formula");
        foreach (var row in Rows.Where(r => Amount(r, "SuperRural") is not null))
        {
            compared.Add(Name(row, "super rural"), Cents(Amount(row, "Rural")!.Value * 1.226m), ambulance.Price(row, "super_rural"));
        }

        foreach (var row in Rows.Where(r => r["HCPCS"] == GroundMiles || AirMiles.Contains(r["HCPCS"])))
        {
            var mile = Amount(row, "Base")!.Value;
            if (row["HCPCS"] == GroundMiles)
            {
                var rural = Cents(mile * 1.03m);
                compared.Add(Name(row, "urban"), Cents(mile * 1.02m) * 30, ambulance.Price(row, "urban", 30));
                compared.Add(Name(row, "rural, 10 miles"), Cents(rural * 1.5m) * 10, ambulance.Price(row, "rural", 10));
                compared.Add(Name(row, "rural, 30 miles"), (Cents(rural * 1.5m) * 17) + (rural * 13), ambulance.Price(row, "rural", 30));
                compared.Add(Name(row, "super rural, 30 miles"), (Cents(rural * 1.5m) * 17) + (rural * 13), ambulance.Price(row, "super_rural", 30));
            }
            else
            {
                compared.Add(Name(row, "urban"), mile * 30, ambulance.Price(row, "urban", 30));
                compared.Add(Name(row, "rural"), Cents(mile * 1.5m) * 30, ambulance.Price(row, "rural", 30));
            }
        }

        compared.Check();
    }

    // (c)(1), (c)(2), (c)(4) and (c)(5). CMS publishes the base rate rounded to the cent, so the amount is between what that rounding allows, and a cent either way for its own.
    [Fact]
    [Trait("Req", "TST-02")]
    [Trait("Rule", "ambulance.location")]
    public void Transports_follow_the_regulation_as_closely_as_rounding_allows()
    {
        foreach (var row in Rows.Where(r => r["HCPCS"] != GroundMiles && !AirMiles.Contains(r["HCPCS"])))
        {
            var air = AirTransports.Contains(row["HCPCS"]);
            Within(row, "urban", air ? 1 : 1.02m);
            Within(row, "rural", air ? 1.5m : 1.03m);
            if (Amount(row, "SuperRural") is not null)
            {
                Within(row, "super_rural", 1.03m * 1.226m);
            }
        }
    }

    private static decimal? Amount(IReadOnlyDictionary<string, string> row, string column) => row[column].Length == 0 ? null : decimal.Parse(row[column], CultureInfo.InvariantCulture);

    private static decimal Cents(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    private static string Name(IReadOnlyDictionary<string, string> row, string area) => $"{row["HCPCS"]} {row["Contractor"]} {row["Locality"]} {area}";

    private void Within(IReadOnlyDictionary<string, string> row, string area, decimal factor)
    {
        decimal Formula(int direction)
        {
            var (@base, index) = (Amount(row, "Base")!.Value + (direction * 0.005m), Amount(row, "GPCI")!.Value);
            var adjusted = AirTransports.Contains(row["HCPCS"]) ? @base * ((0.5m * index) + 0.5m) : @base * Amount(row, "RVU")!.Value * ((0.7m * index) + 0.3m);
            return (adjusted * factor) + (direction * 0.01m);
        }

        Assert.InRange(ambulance.Price(row, area)!.Value, Formula(-1), Formula(1));
    }
}
