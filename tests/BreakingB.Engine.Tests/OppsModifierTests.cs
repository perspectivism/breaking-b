using System.Collections.Frozen;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// The Level II modifiers that change a hospital outpatient payment (MOD-03). Codes are real HCPCS Level II codes or the
/// shape of a Level I code built at run time; the rates, APC titles, hospitals and code lists are made up. Amounts are
/// worked by hand from the shares in the Medicare Claims Processing Manual, chapter 4, 20.6.11 to 20.6.15 (Rev. 13594),
/// and the CY 2027 OPPS/ASC final rule (91 FR 70284, section X.A), in the order of CMS's OPPS Pricer 2026.2.
/// </summary>
public sealed class OppsModifierTests
{
    private const string Plain = "SYN001";
    private const string RuralSch = "SYN002";
    private const string Failed = "SYN003";
    private const string Hawaii = "12SYN1";

    private const string Visit = "G0463";
    private const string Infusion = "C8957";
    private const string PlainScan = "C8901";
    private const string OtherScan = "C8910";
    private const string ContrastScan = "C8900";
    private const string InFull = "G0422";
    private const string Radiation = "C9794";
    private const string Blood = "P9016";
    private const string Procedure = "C9600";
    private const string Comprehensive = "C9764";
    private const string Drug = "J1100";
    private const string EmergencyTypeB = "G0380";
    private const string Lab = "G0306";
    private const string Observation = "G0378";

    private static readonly DateOnly Later = On("2027-02-01");

    // The shape of a Level I code, built at run time; no real code.
    private static readonly string LevelOne = new('9', 5);

    private static readonly Dictionary<string, OppsRate> Rows = new()
    {
        [Visit] = Rate("J2", "5012", 136.02m),
        [Infusion] = Rate("S", "5693", 200),
        [PlainScan] = Rate("Q3", "5523", 250),
        [OtherScan] = Rate("Q3", "5523", 240),
        [ContrastScan] = Rate("Q3", "5572", 400),
        [InFull] = Rate("S", "5771", 120),
        [Radiation] = Rate("S", "5621", 130),
        [Blood] = Rate("R", "9500", 220),
        [Procedure] = Rate("T", "5112", 1000),
        [Comprehensive] = Rate("J1", "5194", 30000),
        [Drug] = Rate("K", "9001", 50),
        [EmergencyTypeB] = Rate("J2", "5031", 90),
        [LevelOne] = Rate("V", "5023", 300),
        [Lab] = Rate("A", null, null),
        [Observation] = Rate("N", null, null),
    };

    private static readonly CodeEditorData Editor = new(
        [new(104, On("2026-01-01"), On("2027-12-31"), "synthetic")],
        new Dictionary<string, EditorCode[]>
        {
            // Synthetic: no Level II code is on CMS's list of CT scans.
            [Infusion] = [Listed() with { CtScan = true }],
            [PlainScan] = [Listed() with { CtScan = true, XRay = true }],
            [OtherScan] = [Listed() with { CtScan = true, XRay = true }],
            [InFull] = [Listed() with { OffCampusInFull = true }],
            [Radiation] = [Listed() with { OtherOffCampusApc = true }],
        }.ToFrozenDictionary(),
        FrozenDictionary<string, EditorModifier[]>.Empty,
        false);

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet(Rows.Keys.Select(c => Code(c)), new[] { "CT", "ER", "FB", "FX", "FY", "PN", "PO", "PT" }.Select(m => Code(m))))),
        CodeEditor = Dataset("ioce", Release(Editor)),
        Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(Lab, "")] = new(On("2026-01-01"), "N", 12, Row("clfs", 2)) }.ToFrozenDictionary()))),
        Opps = Dataset("opps", Release(new OppsRelease(Rows.ToFrozenDictionary()))),
        OppsApc = Dataset("opps-apc", Release(Rows.Values.Where(r => r.Apc is not null).DistinctBy(r => r.Apc)
            .Select(r => new OppsApc(r.Apc!, "Synthetic APC", r.Indicator is "Q3" ? "S" : r.Indicator is "J2" ? "V" : r.Indicator, r.Rate, null, r.MinimumCopayment, null, Row("opps_apc", 2)))
            .Append(new("8007", "Synthetic Imaging Without Contrast Composite", "S", 700, null, 140, null, Row("opps_apc", 3)))
            .Append(new("8008", "Synthetic Imaging With Contrast Composite", "S", 900, null, 180, null, Row("opps_apc", 4)))
            .Append(new("8011", "Synthetic Observation Comprehensive", "J2", 2600, null, 520, null, Row("opps_apc", 5)))
            .ToFrozenDictionary(a => a.Apc))),
        OppsRule = Dataset("opps-rule", Release(new OppsRule(
            FrozenDictionary<string, OppsRank>.Empty,
            FrozenDictionary<(string, string), OppsComplexity>.Empty,
            new Dictionary<string, OppsComposite>
            {
                [PlainScan] = new("8007 or 8008", Row("opps_composite", 2)),
                [OtherScan] = new("8007 or 8008", Row("opps_composite", 3)),
                [ContrastScan] = new("8008", Row("opps_composite", 4)),
            }.ToFrozenDictionary(),
            FrozenDictionary<string, FileRow>.Empty))),
        OppsHospitals = Dataset("opps-hospitals", Release(new Dictionary<string, OppsHospital>
        {
            [Plain] = Place(Plain),
            [RuralSch] = Place(RuralSch) with { RuralSch = true },
            [Failed] = Place(Failed),
            [Hawaii] = Place(Hawaii) with { CostOfLiving = 1.25m },
        }.ToFrozenDictionary())),
        OppsProviders = Dataset("opsf", Release(new Dictionary<string, OppsProvider>
        {
            [Plain] = new(Plain, null, On("2020-01-01"), null, "00", "1", Row("opps_provider", 2)),
            [Failed] = new(Failed, null, On("2020-01-01"), null, "00", null, Row("opps_provider", 3)),
        }.ToFrozenDictionary())),
        Policy = new Policy(
        [
            .. Policy().Parameters,
            Parameter("opps-computed-radiography-share", 0.9m),
            Parameter("opps-copayment-cap", 1736),
            Parameter("opps-film-xray-share", 0.8m),
            Parameter("opps-labor-share", 0.6m),
            Parameter("opps-multiple-procedure", 0.5m),
            Parameter("opps-off-campus-share", 0.4m),
            Parameter("opps-older-scanner-share", 0.85m),
            Parameter("opps-reporting-ratio", 0.9805m),
            Parameter("opps-rural-adjustment", 1.071m),
            Parameter("screening-became-diagnostic", 0.15m),
        ]),
    }.WithEmptyEdits();

    // 20.6.12: a nonexcepted department is paid 40 percent of the OPPS rate, 136.02 x 0.4 = 54.41, with 20 percent
    // coinsurance; the rural adjustment and the quality reduction are not for it, nor an outlier payment.
    [Theory]
    [InlineData(Plain)]
    [InlineData(RuralSch)]
    [InlineData(Failed)]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.off-campus")]
    public void A_nonexcepted_department_is_paid_forty_percent_of_the_rate(string hospital)
    {
        var estimate = Estimate(Done(Visit, "PN") with { Ccn = hospital });
        Assert.Equal("54.41", estimate.Show()[0]);
        Assert.Equal(10.88m, estimate.Amounts[AmountKind.PatientResponsibility].Value);
        Assert.Contains(estimate.Trace, s => s.Rule == "opps.off-campus" && s.Result.Value == 54.41m);
        Assert.DoesNotContain(estimate.Checks, c => c.Rule is "opps.quality-reporting" or "opps.outliers");
        Assert.Equal(CheckStatus.Checked, Assert.Single(estimate.Checks, c => c.Rule == "opps.modifiers").Status);
    }

    // 20.6.11 and 87 FR 71748: an excepted department is paid 40 percent for a clinic visit, but a rural sole community hospital
    // the whole rate, 136.02 x 1.071 = 145.68. The quality reduction follows: 54.41 x 0.9805 = 53.35.
    [Theory]
    [InlineData(Plain, "54.41")]
    [InlineData(RuralSch, "145.68")]
    [InlineData(Failed, "53.35")]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.off-campus")]
    public void An_excepted_department_is_paid_forty_percent_for_a_clinic_visit_apart_from_rural_sole_community_hospitals(string hospital, string expected) =>
        Assert.Equal(expected, Estimate(Done(Visit, "PO") with { Ccn = hospital }).Show()[0]);

    // 20.6.11: drug administration APCs from 2026; 91 FR 70284, X.A: imaging without contrast, alone or through its composite
    // APC, from 2027. Everything else in an excepted department is paid in full.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.off-campus")]
    public void An_excepted_department_is_paid_the_share_for_drug_administration_and_from_2027_for_imaging_without_contrast()
    {
        Assert.Equal("80.00", Estimate(Done(Infusion, "PO")).Show()[0]);
        Assert.Equal("1000.00", Estimate(Done(Procedure, "PO")).Show()[0]);
        Assert.Equal("50.00", Estimate(Done(Drug, "PO")).Show()[0]);

        Assert.Equal("250.00", Estimate(Done(PlainScan, "PO")).Show()[0]);
        Assert.Equal("100.00", Estimate(Done(PlainScan, "PO") with { DateOfService = Later }).Show()[0]);
        Assert.Equal("400.00", Estimate(Done(ContrastScan, "PO") with { DateOfService = Later }).Show()[0]);

        LineRequest[] Two(DateOnly day, params string[] second) => [Done(PlainScan, "PO") with { DateOfService = day }, Done(OtherScan, second) with { Id = "2", DateOfService = day }];
        Assert.Equal(["700.00", ReasonCodes.NoSeparatePayment], Fees(Two(Day, "PO")));
        Assert.Equal(["280.00", ReasonCodes.NoSeparatePayment], Fees(Two(Later, "PO")));

        // One payment for scans in an off-campus department and elsewhere: no source says whose rate it is.
        Assert.Equal(["700.00", ReasonCodes.NoSeparatePayment], Fees(Two(Day)));
        Assert.All(Price(Request(Two(Later)), World, new OppsSystem()).Requested!.Lines, l => Assert.Equal(ReasonCodes.NotImplementedInRelease, Assert.Single(l.Estimates).Amounts[AmountKind.Allowed].Reason!.Code));
    }

    // IOCE specification, 5.24.1: paid in full at a nonexcepted department are the services the code editor lists, blood,
    // and drugs, which modifier PN does not reach; radiation treatment moves to an APC no file names. The coinsurance is 20
    // percent without the inpatient deductible as its cap: 30,000 x 0.4 = 12,000, 20 percent of which is 2,400.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.off-campus")]
    [Trait("Rule", "opps.cost-sharing")]
    public void A_nonexcepted_department_is_paid_in_full_only_for_what_the_code_editor_lists()
    {
        Assert.Equal("120.00", Estimate(Done(InFull, "PN")).Show()[0]);
        Assert.Equal("220.00", Estimate(Done(Blood, "PN")).Show()[0]);
        Assert.Equal("50.00", Estimate(Done(Drug, "PN")).Show()[0]);
        Assert.Equal("400.00", Estimate(Done(Procedure, "PN")).Show()[0]);
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Radiation, "PN")).Show()[0]);

        var comprehensive = Estimate(Done(Comprehensive, "PN"));
        Assert.Equal(("12000.00", 2400m), (Fee(comprehensive), comprehensive.Amounts[AmountKind.PatientResponsibility].Value));
        Assert.Equal(1736m, Estimate(Done(Comprehensive)).Amounts[AmountKind.PatientResponsibility].Value);

        // Payment adjustment flag 25: a colorectal screening that became a procedure is paid in full.
        Assert.Equal("1000.00", Estimate(Done(Procedure, "PN", "PT")).Show()[0]);

        // Whether the 2027 cost-of-living adjustment reaches such a department, the rule does not say.
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Visit, "PN") with { Ccn = Hawaii, DateOfService = Later }).Show()[0]);
    }

    // Edits 101 and 102: CMS returns the claim, so there is no estimate, and the reason names the modifier.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.modifiers")]
    public void Modifiers_cms_returns_a_claim_for_have_no_estimate()
    {
        Assert.Equal(ReasonCodes.ModifiersConflict, Estimate(Done(Visit, "PN", "PO")).Show()[0]);
        Assert.Equal(ReasonCodes.ModifiersConflict, Estimate(Done(Visit, "ER", "PO")).Show()[0]);
        Assert.Equal(ReasonCodes.ModifiersConflict, Estimate(Done(PlainScan, "FX", "CT")).Show()[0]);
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Done(LevelOne, "PN")).Show()[0]);
        Assert.Equal("300.00", Estimate(Done(LevelOne, "PO")).Show()[0]);

        // The specification does not say whether type B emergency visits are among those edit 101 returns.
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(EmergencyTypeB, "PN")).Show()[0]);

        // 20.6.9: hospitals report a device credit with value code FD.
        var credit = Estimate(Done(Procedure, "FB")).Amounts[AmountKind.Allowed].Reason!;
        Assert.Equal(ReasonCodes.InputInvalid, credit.Code);
        Assert.Contains("value code FD", credit.Text, StringComparison.Ordinal);
    }

    // 20.6.18: modifier ER changes no payment; 20.6.12: a laboratory test is paid the same whatever the department.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.modifiers")]
    public void A_department_modifier_that_changes_nothing_is_read()
    {
        var emergency = Estimate(Done(LevelOne, "ER"));
        Assert.Equal(("300.00", CheckStatus.Checked), (emergency.Show()[0], Assert.Single(emergency.Checks, c => c.Rule == "opps.modifiers").Status));

        var test = Price(Request(Done(Lab, "PN")), World, new OppsSystem(), new LabSystem()).Requested.Estimate();
        Assert.Equal(("clinical-lab", "12.00"), (test.System, test.Show()[0]));
        Assert.Equal(CheckStatus.Checked, Assert.Single(test.Checks, c => c.Rule.EndsWith(".modifiers", StringComparison.Ordinal)).Status);
    }

    // 20.6.13 to 20.6.15: 15, 20 and 10 percent less, only for the codes the code editor lists. The off-campus share comes
    // first: 200 x 0.4 = 80, x 0.85 = 68.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.older-imaging")]
    public void Imaging_on_older_equipment_is_paid_less_only_for_the_listed_codes()
    {
        Assert.Equal("212.50", Estimate(Done(PlainScan, "CT")).Show()[0]);
        Assert.Equal("200.00", Estimate(Done(PlainScan, "FX")).Show()[0]);
        Assert.Equal("225.00", Estimate(Done(PlainScan, "FY")).Show()[0]);
        Assert.Equal("68.00", Estimate(Done(Infusion, "PO", "CT")).Show()[0]);
        Assert.Equal("1000.00", Estimate(Done(Procedure, "CT")).Show()[0]);
        Assert.Equal("1000.00", Estimate(Done(Procedure, "FX")).Show()[0]);

        // A release loaded before the lists were read says so rather than paying in full.
        var before = World with { CodeEditor = Dataset("ioce", Release(Editor with { ReadsModifierLists = false })) };
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Price(Request(Done(PlainScan, "CT")), before, new OppsSystem()).Requested.Estimate().Show()[0]);
        Assert.Equal("54.41", Price(Request(Done(Visit, "PN")), before, new OppsSystem()).Requested.Estimate().Show()[0]);
    }

    // IOCE specification, 5.19.1: any listed CT scan on older equipment lowers a composite's one payment, 700 x 0.85 = 595,
    // whichever line is paid. X-ray modifiers on some of the scans only leave it unknown.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.older-imaging")]
    [Trait("Rule", "opps.packaging")]
    public void One_scan_on_older_equipment_lowers_the_composite_payment()
    {
        Assert.Equal(["595.00", ReasonCodes.NoSeparatePayment], Fees(Done(PlainScan), Done(OtherScan, "CT") with { Id = "2" }));
        Assert.Equal(["560.00", ReasonCodes.NoSeparatePayment], Fees(Done(PlainScan, "FX"), Done(OtherScan, "FX") with { Id = "2" }));
        var mixed = Price(Request(Done(PlainScan, "FX"), Done(OtherScan) with { Id = "2" }), World, new OppsSystem()).Requested!;
        Assert.All(mixed.Lines, l => Assert.Equal(ReasonCodes.NotImplementedInRelease, Assert.Single(l.Estimates).Amounts[AmountKind.Allowed].Reason!.Code));

        // A modifier on a scan the code editor does not list is no difference.
        Assert.Equal(["900.00", ReasonCodes.NoSeparatePayment], Fees(Done(ContrastScan, "FX"), Done(OtherScan) with { Id = "2" }));
    }

    // Observation: at a nonexcepted department the one payment takes the share (under 5.24.1); whether it does at an excepted
    // one, no source says.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.off-campus")]
    public void The_observation_payment_takes_the_share_at_a_nonexcepted_department()
    {
        Encounter Stay(string modifier) => Price(Request(Done(Visit, modifier), Done(Observation, modifier) with { Id = "2", Units = 8 }), World, new OppsSystem()).Requested!;
        Assert.Equal("1040.00", Fee(Stay("PN").Estimate("1")));
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Fee(Stay("PO").Estimate("1")));
    }

    private static string[] Fees(params LineRequest[] lines) => [.. Price(Request(lines), World, new OppsSystem()).Requested!.Lines.Select(l => Fee(Assert.Single(l.Estimates)))];

    private static string Fee(LineEstimate estimate) => estimate.Amounts[AmountKind.Allowed] is { Value: { } value } ? value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : estimate.Amounts[AmountKind.Allowed].Reason!.Code;

    private static LineEstimate Estimate(LineRequest line) => Price(Request(line).With(DeductibleStatus.Met, year: line.DateOfService.Year), World, new OppsSystem()).Requested.Estimate();

    private static LineRequest Done(string code, params string[] modifiers) =>
        new() { Id = "1", Code = code, Modifiers = modifiers, DateOfService = Day, Units = 1, Setting = OppsSystem.Setting, Ccn = Plain };

    private static OppsRate Rate(string indicator, string? apc, decimal? rate) => new(indicator, apc, rate, null, rate * 0.2m, null, Row("rate_opps", 2));

    private static OppsHospital Place(string ccn) => new(ccn, $"Synthetic Hospital {ccn}", new('7', 5), false, 1, false, Row("opps_hospital", 2));

    private static EditorCode Listed() => new(90, 104, BilateralKind.None, false, Row("ioce_code", 2));

    private static PolicyParameter Parameter(string name, decimal value) => new(name, On("2006-01-01"), null, null, value, Source);
}
