using System.Collections.Frozen;
using BreakingB.Engine;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Expected amounts: the calculations CMS works through in the Medicare Claims Processing Manual, chapter 4, 250.3.2 and
/// chapter 16, 60.2 (https://www.cms.gov/regulations-and-guidance/guidance/manuals/internet-only-manuals-ioms-items/cms018912),
/// and in Transmittal 13037CP (https://www.cms.gov/files/document/r13037cp.pdf), retrieved 2026-12-27.
/// </summary>
public sealed class WorkedExampleTests
{
    // An anesthesia code is HCPCS Level I, so this one is synthetic, with the base units of the manual's example.
    private const string Anesthesia = "TEST-0001";

    private static readonly string[] TravelCodes = ["P9603", "P9604"];

    [Fact]
    [Trait("Req", "TST-02")]
    [Trait("Rule", "clinical-lab.travel-allowance")]
    public void Travel_allowances_match()
    {
        var codes = new CodeSet(TravelCodes.Select(c => new CodeEntry { Code = c, Added = DateOnly.MinValue, Pricing = "22", Row = Sample.MadeUpRow }), []);
        var data = new Snapshot
        {
            Codes = new("hcpcs", "made up", [new(Guid.Empty, "made up", [new(new DateOnly(2024, 1, 1), new DateOnly(2026, 1, 1))], codes)]),
            Policy = Policy.BuiltIn,
        };
        var compared = new Comparison("clinical-lab", "travel");
        compared.Add("2024, flat rate, 3 patients", 3.77m, Priced("P9604", 2024, 1, 3));
        compared.Add("2024, 90 miles, 6 patients", 16.95m, Priced("P9603", 2024, 90, 6));
        compared.Add("2025, flat rate, 3 patients", 4.00m, Priced("P9604", 2025, 1, 3));
        compared.Add("2025, 90 miles, 6 patients", 18.00m, Priced("P9603", 2025, 90, 6));
        compared.Check();

        decimal? Priced(string code, int year, decimal units, int patients) =>
            Sample.Price(new LineRequest { Id = "1", Code = code, DateOfService = new DateOnly(year, 6, 3), Units = units, Patients = patients }, data).Amounts[AmountKind.FeeSchedule].Value;
    }

    // 4 base units, 60 minutes, a conversion factor of $17.00, coinsurance of 20 percent and the deductible met. The examples
    // leave out sequestration, so it is 0 here.
    [Fact]
    [Trait("Req", "TST-02")]
    [Trait("Rule", "anesthesia.critical-access")]
    public void Anesthesia_at_a_critical_access_hospital_matches()
    {
        const string zip = "00001";
        var data = new Snapshot
        {
            Codes = Sample.Codes([Anesthesia], ["AA", "AQ", "QK"]),
            BaseUnits = Sample.MadeUp("anesthesia-base-units", new BaseUnits([(Anesthesia, 4m, Sample.MadeUpRow)])),
            Anesthesia = Sample.MadeUp("anesthesia", new AnesthesiaFactors([("00001", "01", new AnesthesiaFactor(17m, null, Sample.MadeUpRow))])),
            Places = Sample.MadeUp("zip-locality", new Places([(zip, new Place("XX", "00001", "01", "urban"), false, Sample.MadeUpRow)], [])),
            PrimaryCareShortage = Sample.MadeUp("hpsa-primary-care", new Dictionary<string, FileRow> { [zip] = Sample.MadeUpRow }.ToFrozenDictionary()),
            Policy = new Policy([.. Policy.BuiltIn.Parameters.Select(p => p.Name == Policy.Sequestration ? p with { Value = 0 } : p)]),
        };
        var compared = new Comparison("critical-access", "anesthesia");
        foreach (var (modifier, allowed, paid, bonus) in new[] { ("AA", 136.00m, 125.12m, 12.51m), ("QK", 68.00m, 62.56m, 6.26m) })
        {
            var estimate = Sample.Price(
                new LineRequest { Id = "1", Code = Anesthesia, Modifiers = [modifier], DateOfService = new DateOnly(2026, 6, 3), Units = 60, Zip = zip, Setting = CriticalAccess.Setting }, data);
            compared.Add($"{modifier} allowed", allowed, estimate.Amounts[AmountKind.Allowed].Value);
            compared.Add($"{modifier} Medicare payment", paid, estimate.Amounts[AmountKind.MedicarePayment].Value);
            compared.Add($"{modifier} shortage area bonus", bonus, estimate.Bonuses.SingleOrDefault()?.Amount.Value);
        }

        compared.Check();
    }
}
