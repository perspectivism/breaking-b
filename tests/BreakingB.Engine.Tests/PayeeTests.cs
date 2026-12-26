using System.Collections.Frozen;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// Who Medicare pays for a facility's patient (PS-04): the hospital or the ambulatory surgical center, the clinician and any
/// other supplier, each on a claim of its own. The codes are real HCPCS Level II codes; every rate, the hospital and the
/// status indicators given to the codes are made up. The rules are chapter 4, 10.1 and 10.1.1, and chapter 14, 10.3 and
/// 10.4, of the Medicare Claims Processing Manual, and the status indicators of the OPPS's Addendum D1.
/// </summary>
public sealed class PayeeTests
{
    private const string Hospital = "SYN001";
    private const string Surgery = "G0105";
    private const string Visit = "G0463";
    private const string Therapy = "G0283";
    private const string Interpretation = "G0102";
    private const string Equipment = "E0100";
    private const string Brace = "L1830";
    private const string Test = "G0306";

    // A made-up urban area, built at run time.
    private static readonly string Area = new('7', 5);

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet(new[] { Surgery, Visit, Therapy, Interpretation, Equipment, Brace, Test }.Select(c => Code(c)), [Code("NU")]))),
        Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate>
        {
            [Visit] = new("V", "5012", 100, null, 20, null, Row("rate_opps", 1)),
            [Therapy] = new("A", null, null, null, null, null, Row("rate_opps", 2)),
            [Interpretation] = new("A", null, null, null, null, null, Row("rate_opps", 3)),
            [Equipment] = new("Y", null, null, null, null, null, Row("rate_opps", 4)),
            [Brace] = new("A", null, null, null, null, null, Row("rate_opps", 5)),
            [Test] = new("A", null, null, null, null, null, Row("rate_opps", 6)),
        }.ToFrozenDictionary()))),
        OppsApc = Dataset("opps-apc", Release(new Dictionary<string, OppsApc> { ["5012"] = new("5012", "Synthetic Visits", "V", 100, null, 20, null, Row("opps_apc", 1)) }.ToFrozenDictionary())),
        OppsRule = Dataset("opps-rule", Release(new OppsRule(
            FrozenDictionary<string, OppsRank>.Empty, FrozenDictionary<(string, string), OppsComplexity>.Empty, FrozenDictionary<string, OppsComposite>.Empty, FrozenDictionary<string, FileRow>.Empty))),
        OppsHospitals = Dataset("opps-hospitals", Release(new[] { Hospital }.ToFrozenDictionary(c => c, c => new OppsHospital(c, "Synthetic hospital", new('9', 5), false, 1, false, Row("opps_hospital", 1))))),
        Asc = Dataset("asc", Release(new AscRelease(new Dictionary<string, AscRate> { [Surgery] = new(true, "A2", "none", 1000, true, null, Row("rate_asc", 1)) }.ToFrozenDictionary()))),
        Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease(
            [(Surgery, "", Rate(5)), (Visit, "", Rate(2)), (Therapy, "", Rate(1)), (Interpretation, "", Rate(3) with { Pctc = "2" })], [], [("0", "0", new Gpci(1, 1, 1, Row("gpci", 1)))]))),
        Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(Test, string.Empty)] = new(On("2025-01-01"), "N", 12, Row("rate_lab", 1)) }.ToFrozenDictionary()))),
        Equipment = Dataset("dmepos", Release(new EquipmentRelease(
            new EquipmentRates(new[] { Equipment, Brace }.ToFrozenDictionary(c => c, _ => new Dictionary<string, EquipmentPrices>
            {
                [EquipmentRates.Key(EquipmentRates.Split("NU"))] = new() { Category = "IN", States = FrozenDictionary<string, EquipmentPrice>.Empty, Areas = FrozenDictionary<string, EquipmentPrice>.Empty },
            }.ToFrozenDictionary())),
            new EquipmentAreas([], [])))),
        Policy = new Policy(
        [
            .. Policy().Parameters,
            Parameter("asc-labor-share", 0.5m),
            Parameter("asc-multiple-procedure", 0.5m),
            Parameter("opps-copayment-cap", 1736),
            Parameter("opps-labor-share", 0.6m),
            Parameter("opps-multiple-procedure", 0.5m),
            Parameter("opps-reporting-ratio", 0.9805m),
            Parameter("opps-rural-adjustment", 1.071m),
        ]),
    }.WithEmptyEdits();

    private static PolicyParameter Parameter(string name, decimal value) => new(name, On("2006-01-01"), null, null, value, Source);

    // The work alone, so the amount is its relative value times the conversion factor of 30.
    private static PhysicianRate Rate(decimal work) => new()
    {
        Status = "A",
        Work = work,
        PeNonfacility = 0,
        NonfacilityNa = false,
        PeFacility = 0,
        FacilityNa = false,
        Malpractice = 0,
        Pctc = "0",
        GlobalDays = "XXX",
        MultipleProcedure = "0",
        Bilateral = "0",
        Assistant = "0",
        CoSurgeons = "0",
        Team = "0",
        ImagingFamily = "99",
        ConversionFactor = 30,
        Opps = new OppsValues(0, 0, 0),
        Row = Row("rate_pfs", 1),
    };

    private static LineRequest At(string? setting, string code, string id, params string[] modifiers) =>
        Line(id, code, modifiers: modifiers) with { Setting = setting, Ccn = setting == OppsSystem.Setting ? Hospital : null, Cbsa = setting == AscSystem.Setting ? Area : null };

    private static Encounter Priced(params LineRequest[] lines)
    {
        var result = PricingEngine.Standard.Price(Request(lines), World);
        Invariants.Hold(result);
        return Assert.IsType<Encounter>(result.Requested);
    }

    private static (string System, Payee? Payee)[] Paid(Encounter result, string line) => [.. result.Line(line).Estimates.Select(e => (e.System, e.Payee))];

    private static (string System, Payee? Payee, string Allowed)[] Totals(Encounter result) =>
        [.. result.Totals.Where(t => t.Kind == AmountKind.Allowed).Select(t => (t.System, t.Payee, t.Amount.Show())).OrderBy(t => t.Payee).ThenBy(t => t.System, StringComparer.Ordinal)];

    // The visit is paid to both. Therapy, which the OPPS leaves to the physician fee schedule, is the hospital's, so the two
    // amounts of that fee schedule are never one total: 2 x 30 and 1 x 30.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Req", "ENG-09")]
    public void What_a_fee_schedule_pays_the_hospital_and_the_clinician_are_two_totals()
    {
        var result = Priced(At(OppsSystem.Setting, Visit, "1"), At(OppsSystem.Setting, Therapy, "2"));
        Assert.Equal([("opps", Payee.Facility), ("physician-fee-schedule", Payee.Clinician)], Paid(result, "1"));
        Assert.Equal([("physician-fee-schedule", Payee.Facility)], Paid(result, "2"));
        Assert.Equal(
            [("physician-fee-schedule", Payee.Clinician, "60.00"), ("opps", Payee.Facility, "100.00"), ("physician-fee-schedule", Payee.Facility, "30.00")],
            Totals(result));
    }

    // A professional component stays the clinician's where the OPPS leaves the code to the fee schedule. A laboratory test
    // and a brace are on the hospital's claim; equipment that is not implanted is a supplier's.
    [Fact]
    [Trait("Req", "PS-04")]
    public void At_a_hospital_its_tests_and_braces_are_its_own_and_equipment_a_suppliers()
    {
        var result = Priced(At(OppsSystem.Setting, Interpretation, "1"), At(OppsSystem.Setting, Test, "2"), At(OppsSystem.Setting, Equipment, "3", "NU"), At(OppsSystem.Setting, Brace, "4", "NU"));
        Assert.Equal([("physician-fee-schedule", Payee.Clinician)], Paid(result, "1"));
        Assert.Equal([("clinical-lab", Payee.Facility)], Paid(result, "2"));
        Assert.Equal([("dmepos", Payee.Supplier)], Paid(result, "3"));
        Assert.Equal([("dmepos", Payee.Facility)], Paid(result, "4"));
    }

    [Fact]
    [Trait("Req", "PS-04")]
    public void At_a_surgical_center_tests_and_equipment_are_another_suppliers()
    {
        var result = Priced(At(AscSystem.Setting, Surgery, "1"), At(AscSystem.Setting, Test, "2"), At(AscSystem.Setting, Brace, "3", "NU"));
        Assert.Equal([("asc", Payee.Facility), ("physician-fee-schedule", Payee.Clinician)], Paid(result, "1"));
        Assert.Equal([("clinical-lab", Payee.Supplier)], Paid(result, "2"));
        Assert.Equal([("dmepos", Payee.Supplier)], Paid(result, "3"));
    }

    // Anywhere else there is one claim, so nothing is told apart.
    [Theory]
    [InlineData(null)]
    [InlineData("facility")]
    [InlineData("nonFacility")]
    [Trait("Req", "PS-04")]
    public void In_another_setting_no_payee_is_named(string? setting)
    {
        var result = Priced(At(setting, Therapy, "1"), At(setting, Test, "2"));
        Assert.All(result.Lines.SelectMany(l => l.Estimates), e => Assert.Null(e.Payee));
        Assert.All(result.Totals, t => Assert.Null(t.Payee));
    }
}
