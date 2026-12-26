using System.Collections.Frozen;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// The NCCI edits on hospitals' outpatient claims (ENG-10) and what a denied line does to the rest of the claim (ENG-09).
/// The codes are real HCPCS Level II codes; their rates, the hospitals and the edits are made up. The rules are those of the
/// Integrated Outpatient Code Editor (IOCE) specification v27.3, 4.1, 5.3, 5.4.1 and 5.6, and the NCCI Policy Manual, chapter
/// I, sections E, R and V. Amounts are worked by hand: a wage index of 1 leaves each rate as it is.
/// </summary>
public sealed class HospitalEditTests
{
    private const string First = "SYN001";
    private const string Second = "SYN002";

    private const string Higher = "C9600";
    private const string Lower = "C9601";
    private const string Service = "C9602";
    private const string AddOn = "C9605";
    private const string Conditional = "G0101";
    private const string Comprehensive = "C9764";
    private const string Test = "G0306";
    private const string Supply = "C1713";

    private static readonly Dictionary<string, OppsRate> Rows = new()
    {
        [Higher] = Rate("T", "5112", 1000),
        [Lower] = Rate("T", "5111", 600),
        [Service] = Rate("S", "5521", 200),
        [AddOn] = Rate("S", "5522", 90),
        [Conditional] = Rate("Q1", "5733", 100),
        [Comprehensive] = Rate("J1", "5192", 5000),
        [Test] = Rate("Q4", null, null),
        [Supply] = Rate("N", null, null),
    };

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet(Rows.Keys.Select(c => Code(c)), new[] { "LT", "RT", "XU" }.Select(m => Code(m))))),
        Opps = Dataset("opps", Release(new OppsRelease(Rows.ToFrozenDictionary()))),
        OppsApc = Dataset("opps-apc", Release(new Dictionary<string, OppsApc>
        {
            ["5192"] = new("5192", "Synthetic Procedures", "J1", 5000, null, 1000, null, Row("opps_apc", 2)),
            ["5733"] = new("5733", "Synthetic Tests", "S", 100, null, 20, null, Row("opps_apc", 3)),
        }.ToFrozenDictionary())),
        OppsRule = Dataset("opps-rule", Release(new OppsRule(
            FrozenDictionary<string, OppsRank>.Empty, FrozenDictionary<(string, string), OppsComplexity>.Empty, FrozenDictionary<string, OppsComposite>.Empty, FrozenDictionary<string, FileRow>.Empty))),
        OppsHospitals = Dataset("opps-hospitals", Release(new[] { First, Second }.ToFrozenDictionary(c => c, c => new OppsHospital(c, "Synthetic hospital", new('9', 5), false, 1, false, Row("opps_hospital", 2))))),
        Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(Test, string.Empty)] = new(On("2025-01-01"), "N", 12, Row("rate_lab", 2)) }.ToFrozenDictionary()))),
        Policy = new Policy(
        [
            .. Policy().Parameters,
            Parameter("opps-labor-share", 0.6m),
            Parameter("opps-reporting-ratio", 0.9805m),
            Parameter("opps-rural-adjustment", 1.071m),
            Parameter("opps-copayment-cap", 1736),
            Parameter("opps-multiple-procedure", 0.5m),
        ]),
    }.WithEmptyEdits();

    private static OppsRate Rate(string indicator, string? apc, decimal? rate) => new(indicator, apc, rate, null, rate * 0.2m, null, Row("rate_opps", 2));

    private static PolicyParameter Parameter(string name, decimal value) => new(name, On("2006-01-01"), null, null, value, Source);

    private static LineRequest Done(string code, string id = "1", decimal units = 1, params string[] modifiers) =>
        Line(id, code, modifiers: modifiers, units: units) with { Setting = OppsSystem.Setting, Ccn = First };

    private static Encounter? Priced(Snapshot data, params LineRequest[] lines) => Price(Request(lines), data, new OppsSystem(), new LabSystem()).Requested;

    private static string Allowed(Encounter? result, string line = "1") => result.Estimate(line).Amounts[AmountKind.Allowed].Show();

    private static string[] Found(Encounter? result, string line, string rule) =>
        Assert.Single(result.Estimate(line).Checks, c => c.Rule == rule).Findings.Select(f => f.Reason).Codes();

    // Edits 20 and 40: the column two code is rejected, unless a modifier the edit allows is on either line. The discount
    // then ignores the rejected line, so the procedure left, the lower one, is paid in full; bypassed, it is paid at half.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void A_pair_edit_denies_the_column_two_code_and_the_discount_leaves_it_out()
    {
        var data = World.WithHospitalEdits(pairs: Pairs(edits: (Lower, Higher, '1')));
        var denied = Priced(data, Done(Higher), Done(Lower, "2"));
        Assert.Equal(["1000.00", "0.00", "0.00", "0.00"], denied.Estimate("1").Show());
        Assert.Equal("600.00", Allowed(denied, "2"));
        Assert.Equal([ReasonCodes.PtpDeniedWithoutModifier], Found(denied, "1", "common.ptp-edits"));
        Assert.Equal([ReasonCodes.NoEditMatched], Found(denied, "2", "common.ptp-edits"));

        foreach (var (one, two) in new[] { ("XU", null), (null, "XU"), ("LT", "RT") })
        {
            var bypassed = Priced(data, Done(Higher, modifiers: one is null ? [] : [one]), Done(Lower, "2", modifiers: two is null ? [] : [two]));
            Assert.Equal(("1000.00", "300.00"), (Allowed(bypassed), Allowed(bypassed, "2")));
            Assert.Equal([ReasonCodes.PtpBypassed], Found(bypassed, "1", "common.ptp-edits"));
        }

        var never = Priced(World.WithHospitalEdits(pairs: Pairs(edits: (Lower, Higher, '0'))), Done(Higher, modifiers: "XU"), Done(Lower, "2"));
        Assert.Equal(("0.00", "600.00"), (Allowed(never), Allowed(never, "2")));
    }

    // IOCE specification, 4.1: only lines of one claim with one date of service are compared, and only with the tables for
    // hospitals.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    public void Pair_edits_compare_the_lines_of_one_hospital_claim_on_one_date()
    {
        var data = World.WithHospitalEdits(pairs: Pairs(edits: (Service, Higher, '0')));
        Assert.Equal("0.00", Allowed(Priced(data, Done(Higher), Done(Service, "2"))));
        Assert.Equal("1000.00", Allowed(Priced(data, Done(Higher), Done(Service, "2") with { Ccn = Second })));
        Assert.Equal("1000.00", Allowed(Priced(data, Done(Higher), Done(Service, "2") with { DateOfService = Day.AddDays(1) })));
        Assert.Equal("1000.00", Allowed(Priced(data, Done(Higher), Done(Service, "2") with { Setting = "facility" })));

        var practitioners = World.WithEdits(pairs: Pairs(edits: (Service, Higher, '0')), practitioner: Limits(limits: (Higher, 0, 1)));
        Assert.Equal("1000.00", Allowed(Priced(practitioners, Done(Higher), Done(Service, "2"))));
    }

    // 5.4.1: a rejected line packages nothing, so a service with status indicator Q1 beside one is paid on its own, and a
    // laboratory test is paid by its fee schedule.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void A_denied_line_packages_nothing()
    {
        LineRequest[] claim = [Done(Conditional), Done(Service, "2"), Done(Supply, "3"), Done(Test, "4")];
        var packaged = Priced(World, claim);
        Assert.Equal((ReasonCodes.NoSeparatePayment, "200.00"), (Allowed(packaged), Allowed(packaged, "2")));

        var data = World.WithHospitalEdits(pairs: Pairs(edits: [(Supply, Service, '0'), (Supply, Conditional, '9')]));
        var alone = Priced(data, claim);
        Assert.Equal(("100.00", "0.00"), (Allowed(alone), Allowed(alone, "2")));

        // The test: packaged by the service, or, with both services denied, paid by its own fee schedule.
        Assert.Equal("opps", packaged.Estimate("4").System);
        var denied = World.WithHospitalEdits(pairs: Pairs(edits: [(Supply, Service, '0'), (Supply, Conditional, '0')]));
        var own = Priced(denied, claim);
        Assert.Equal(("clinical-lab", "12.00"), (own.Estimate("4").System, Allowed(own, "4")));
    }

    // 5.6: a comprehensive service whose line is denied does not make one payment of the claim.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "common.mue")]
    [Trait("Rule", "opps.packaging")]
    public void A_comprehensive_service_over_its_unit_limit_leaves_the_rest_of_the_claim_paid()
    {
        LineRequest[] claim = [Done(Comprehensive, units: 2), Done(Service, "2")];
        Assert.Equal(ReasonCodes.NoSeparatePayment, Allowed(Priced(World, claim), "2"));

        var result = Priced(World.WithHospitalEdits(limits: Limits(limits: (Comprehensive, 1, 2))), claim);
        Assert.Equal(("0.00", "200.00"), (Allowed(result), Allowed(result, "2")));
        Assert.Equal([ReasonCodes.MueDayDenied], Found(result, "1", "common.mue"));
        Assert.Contains(result.Estimate("1").Checks, c => c.Rule == "common.mue" && c.Findings.Any(f => f.Reason.Text.Contains("Synthetic hospital MUEs", StringComparison.Ordinal)));
    }

    // NCCI Policy Manual, chapter I, section V: by claim line (indicator 1) or by day (2 and 3). An earlier claim in the file
    // is the same hospital's: its claims name no rendering provider.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Req", "EDI-14")]
    [Trait("Rule", "common.mue")]
    public void Unit_limits_count_a_line_or_a_day_and_the_hospitals_earlier_claims()
    {
        var byLine = World.WithHospitalEdits(limits: Limits(limits: (Service, 2, 1)));
        Assert.Equal("400.00", Allowed(Priced(byLine, Done(Service, units: 2), Done(Service, "2", units: 2))));
        Assert.Equal("0.00", Allowed(Priced(byLine, Done(Service, units: 3))));

        var byDay = World.WithHospitalEdits(limits: Limits(limits: (Service, 2, 3)));
        var over = Priced(byDay, Done(Service, units: 2), Done(Service, "2"));
        Assert.Equal(("0.00", "0.00"), (Allowed(over), Allowed(over, "2")));

        LineRequest[] claim = [Done(Service), Done(Conditional, "2")];
        var request = Request(claim) with { Linked = [new LinkedLine(9, 1, Service, Day, 2)] };
        var linked = Price(request, byDay, new OppsSystem()).Requested;
        Assert.Equal([ReasonCodes.MueDayDeniedWithClaims], Found(linked, "1", "common.mue"));
        Assert.Equal(("0.00", "100.00"), (Allowed(linked), Allowed(linked, "2")));
    }

    // Section R: an add-on code is not paid when an edit denies its only primary code; alone, it is a finding only.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.add-on-edits")]
    public void An_add_on_code_whose_primary_code_is_denied_is_denied_too()
    {
        var data = World.WithEdits(addOns: AddOns((AddOn, 1, Service))).WithHospitalEdits(limits: Limits(limits: (Service, 1, 1)));
        Assert.Equal("90.00", Allowed(Priced(data, Done(AddOn), Done(Service, "2"))));

        var denied = Priced(data, Done(AddOn), Done(Service, "2", units: 2), Done(Conditional, "3"));
        Assert.Equal(("0.00", "0.00", "100.00"), (Allowed(denied), Allowed(denied, "2"), Allowed(denied, "3")));
        Assert.Equal([ReasonCodes.AddOnPrimaryDenied], Found(denied, "1", "common.add-on-edits"));

        var alone = Priced(data, Done(AddOn));
        Assert.Equal("90.00", Allowed(alone));
        Assert.Equal([ReasonCodes.AddOnWithoutPrimary], Found(alone, "1", "common.add-on-edits"));
    }

    // Without the hospital tables for the date, the amounts are before edits, and the line says so.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "common.ptp-edits")]
    [Trait("Rule", "common.mue")]
    public void Without_the_hospital_tables_the_amounts_are_before_edits()
    {
        var data = World with { HospitalPairs = Dataset<PairEdits>("ncci-ptp-outpatient-hospital"), HospitalUnitLimits = Dataset<UnitLimits>("ncci-mue-outpatient-hospital") };
        var estimate = Priced(data, Done(Service)).Estimate();
        Assert.Equal("200.00", estimate.Amounts[AmountKind.Allowed].Show());
        Assert.All(["common.ptp-edits", "common.mue"], rule => Assert.Equal(CheckStatus.Skipped, Assert.Single(estimate.Checks, c => c.Rule == rule).Status));
        Assert.Equal(["Medically unlikely edits", "Procedure-to-procedure edits"], estimate.Amounts[AmountKind.Allowed].BeforeEdits.Order(StringComparer.Ordinal));
    }

    // CODE-07: the code's own limit at a hospital comes from the hospital table.
    [Fact]
    [Trait("Req", "CODE-07")]
    public void A_code_lists_its_limit_at_a_hospital()
    {
        var data = World.WithEdits(practitioner: Limits(limits: (Service, 9, 2)), addOns: AddOns((Service, 1, Higher))).WithHospitalEdits(limits: Limits(limits: (Service, 3, 2)));
        var facts = new PricingEngine([new OppsSystem()]).Inputs(Done(Service), data).Edits;
        Assert.Equal([ReasonCodes.MueLimitDay, ReasonCodes.AddOnCodeListed], facts.Select(f => f.Text).Codes());
        Assert.Contains("3 units", facts[0].Text.Text, StringComparison.Ordinal);
    }
}
