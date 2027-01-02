using System.Collections.Frozen;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// Hospital outpatient prospective payment system (PS-OPPS). The codes are real HCPCS Level II codes; their rows, the
/// hospitals and the APCs are made up, except where a test cites CMS's own worked example. They test how the rules in
/// docs/payment-systems/opps.md apply the Medicare Claims Processing Manual, chapter 4, and the CY 2026 OPPS/ASC final
/// rule (90 FR 53448).
/// </summary>
public sealed class OppsTests
{
    private const string Hospital = OppsSystem.Setting;

    // Made-up hospitals, by a CCN no real hospital has.
    private const string Urban = "SYN001";
    private const string RuralSch = "SYN002";
    private const string Offset = "SYN003";
    private const string Failed = "SYN004";
    private const string Example = "SYN005";
    private const string Plain = "SYN006";
    private const string RuralExample = "SYN007";

    // A made-up urban area, built at run time.
    private static readonly string Area = new('7', 5);

    // The shape of a Level I code, built at run time; no real code.
    private static readonly string LevelOne = new('9', 5);

    private const string Procedure = "C9600";
    private const string Smaller = "C9601";
    private const string NewTechnology = "C9603";
    private const string Brachytherapy = "C9604";
    private const string Service = "C9602";
    private const string Example5071 = "C9605";
    private const string Packaged = "C1713";
    private const string Excluded = "A9270";
    private const string Inpatient = "G0341";
    private const string PassThroughDevice = "C1882";
    private const string PerDiem = "G0129";
    private const string Cornea = "V2785";
    private const string Drug = "J1100";
    private const string Lowered = "J9035";
    private const string Stv = "G0101";
    private const string HigherStv = "G0102";
    private const string TPackaged = "G0103";
    private const string Lab = "G0105";
    private const string Primary = "C9764";
    private const string Ranked = "C9765";
    private const string AddOn = "C9767";
    private const string Preventive = "G0008";

    // Synthetic: a service without a copayment that CMS does not list as preventive.
    private const string NoCopayment = "C9768";

    // A drug that prevents HIV, and synthetic: a new drug, both with no copayment listed and a minimum of zero, and one
    // whose rate is too low for its minimum to have a cent.
    private const string Prevention = "J0739";
    private const string NewDrug = "C9611";
    private const string Pennies = "C9612";
    private const string Angiography = "C8900";
    private const string OtherAngiography = "C8901";
    private const string WithContrast = "C8902";
    private const string Therapy = "G0410";
    private const string OtherTherapy = "G0411";
    private const string Observation = "G0378";
    private const string Visit = "G0463";
    private const string Admission = "G0379";
    private const string Copay300 = "C9606";
    private const string Copay2000 = "C9607";
    private const string Trauma = "G0390";
    private const string Ancillary = "C9608";
    private const string PaidLab = "G0306";
    private const string Costly = "C9609";
    private const string Clinic = "C9610";
    private const string SkinSubstitute = "Q4101";

    // Synthetic codes for what only the code editor's files say of a service.
    private const string Critical = "C9613";
    private const string Monitoring = "C9614";
    private const string SeparateInpatient = "C9615";
    private const string SometimesTherapy = "C9616";
    private const string CarePlanning = "C9617";
    private const string Wellness = "C9618";
    private const string Software = "C9619";
    private const string Radiosurgery = "C9620";
    private const string RadiosurgeryPlan = "C9621";
    private const string NewProcedure = "C9622";
    private const string Device = "C9623";
    private const string ConditionalProcedure = "C9624";
    private const string Sided = "C9625";

    // Training and education for mental health, always packaged.
    private const string Training = "G0177";

    private static readonly Dictionary<string, OppsRate> Rows = new()
    {
        [Procedure] = Rate("T", "5112", 1000),
        [Smaller] = Rate("T", "5111", 500),
        [NewTechnology] = Rate("T", "1520", 2000),
        [Brachytherapy] = Rate("U", "2632", 50),
        [SkinSubstitute] = Rate("S1", "6000", 80),
        [Service] = Rate("S", "5521", 200),

        // CY 2026 final rule, section II.H: APC 5071's national rate.
        [Example5071] = Rate("S", "5071", 723.47m),
        [Packaged] = Rate("N", null, null),
        [Excluded] = Rate("E1", null, null),
        [Inpatient] = Rate("C", null, null),
        [PassThroughDevice] = Rate("H", null, null),
        [PerDiem] = Rate("P", "5864", null),
        [Cornea] = Rate("F", null, null),
        [Drug] = Rate("K", "9001", 50),
        [Lowered] = Rate("G", "9002", 100) with { AdjustedCopayment = 10 },
        [Stv] = Rate("Q1", "5733", 100),
        [HigherStv] = Rate("Q1", "5734", 150),
        [TPackaged] = Rate("Q2", "5735", 80),
        [Lab] = Rate("Q4", null, null),
        [Primary] = Rate("J1", "5192", 5000),
        [Ranked] = Rate("J1", "5193", 8000),
        [AddOn] = Rate("N", null, null),
        [Preventive] = Rate("S", "5691", 40) with { Copayment = 0, MinimumCopayment = 0 },
        [NoCopayment] = Rate("S", "5691", 40) with { Copayment = 0, MinimumCopayment = 0 },
        [Prevention] = Rate("K", "9003", 7.278m) with { MinimumCopayment = 0 },
        [NewDrug] = Rate("G", "9004", 300) with { MinimumCopayment = 0 },
        [Pennies] = Rate("K", "9005", 0.01m) with { MinimumCopayment = 0 },
        [Angiography] = Rate("Q3", "5572", 400),
        [OtherAngiography] = Rate("Q3", "5571", 300),
        [WithContrast] = Rate("Q3", "5572", 450),
        [Therapy] = Rate("Q3", "5822", 120),
        [OtherTherapy] = Rate("Q3", "5821", 100),
        [Observation] = Rate("N", null, null),
        [Visit] = Rate("J2", "5012", 136.02m),
        [Admission] = Rate("J2", "5025", 608.43m),

        // Chapter 4, 30.2, examples 1 and 2: a 70 percent and a 55 percent program payment percentage.
        [Copay300] = Rate("S", "5301", 300) with { Copayment = 90 },
        [Copay2000] = Rate("S", "5302", 2000) with { Copayment = 900 },
        [Trauma] = Rate("S", "5045", 500),
        [Ancillary] = Rate("S", "5521", 200),
        [PaidLab] = Rate("A", null, null),
        [Costly] = Rate("T", "5303", 5000) with { Copayment = 2500 },
        [Clinic] = Rate("V", "5013", 100),
        [Critical] = Rate("J2", "5041", 800),
        [Monitoring] = Rate("Q3", "5734", 150),
        [SeparateInpatient] = Rate("C", null, null),
        [SometimesTherapy] = Rate("Q1", "5733", 100),
        [CarePlanning] = Rate("Q1", "5822", 120),
        [Wellness] = Rate("A", null, null),
        [Software] = Rate("S", "5521", 200),
        [Radiosurgery] = Rate("J1", "5627", 7000),
        [RadiosurgeryPlan] = Rate("S", "5521", 200),
        [NewProcedure] = Rate("J1", "5195", 15000),
        [Device] = Rate("T", "5303", 5000),
        [ConditionalProcedure] = Rate("Q2", "5196", 6000),
        [Sided] = Rate("J1", "5192", 5000),
        [Training] = Rate("N", null, null),
    };

    private static readonly Dictionary<string, OppsApc> Groups = new()
    {
        ["1520"] = Group("1520", "New Technology - Level 20", "T", 2000),
        ["5012"] = Group("5012", "Synthetic Clinic Visits", "V", 136.02m),
        ["5025"] = Group("5025", "Synthetic Level 5 Visits", "V", 608.43m),
        ["5041"] = Group("5041", "Synthetic Critical Care", "V", 800),
        ["5194"] = Group("5194", "Synthetic Level 5 Procedures", "J1", 12000),
        ["5196"] = Group("5196", "Synthetic Level 6 Procedures", "J1", 6000),
        ["5864"] = Group("5864", "Synthetic Partial Hospitalization", "P", 418.45m),
        ["8007"] = Group("8007", "Synthetic Imaging Without Contrast Composite", "S", 700),
        ["8008"] = Group("8008", "Synthetic Imaging With Contrast Composite", "S", 900),
        ["8010"] = Group("8010", "Synthetic Mental Health Composite", "S", 418.45m),
        ["8011"] = Group("8011", "Synthetic Observation Comprehensive", "J2", 2672.15m),
    };

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet(Rows.Keys.Select(c => Code(c)), new[] { "ET", "FB", "GP", "GY", "GZ", "JW", "JZ", "KX", "PN", "PO", "PT", "XE" }.Select(m => Code(m))))),
        Opps = Dataset("opps", Release(new OppsRelease(Rows.ToFrozenDictionary()), Span("2026-01-01", "2028-01-01"))),
        OppsApc = Dataset("opps-apc", Release(AllGroups().ToFrozenDictionary())),
        OppsRule = Dataset("opps-rule", Release(new OppsRule(
            new Dictionary<string, OppsRank> { [Ranked] = new(1, Row("opps_rank", 2)), [Primary] = new(2, Row("opps_rank", 3)) }.ToFrozenDictionary(),
            new Dictionary<(string, string), OppsComplexity> { [(Ranked, AddOn)] = new("5194", Row("opps_complexity", 2)) }.ToFrozenDictionary(),
            new Dictionary<string, OppsComposite>
            {
                [Angiography] = new("8007 or 8008", Row("opps_composite", 2)),
                [OtherAngiography] = new("8007 or 8008", Row("opps_composite", 3)),
                [WithContrast] = new("8008", Row("opps_composite", 4)),
                [Therapy] = new("8010", Row("opps_composite", 5)),
                [OtherTherapy] = new("8010", Row("opps_composite", 6)),
                [Ancillary] = new("5041 or 5045", Row("opps_composite", 7)),
                [Monitoring] = new("5041 or 5045", Row("opps_composite", 8)),
            }.ToFrozenDictionary(),
            new Dictionary<string, FileRow> { [Offset] = Row("opps_remedy_offset", 2) }.ToFrozenDictionary()))),
        OppsHospitals = Dataset("opps-hospitals", Release(new Dictionary<string, OppsHospital>
        {
            [Urban] = Place(Urban, 1.2m),
            [RuralSch] = Place(RuralSch, 0.8m) with { RuralSch = true },
            [Offset] = Place(Offset, 1),
            [Failed] = Place(Failed, 1),

            // CY 2026 final rule, section II.H: a hospital with a wage index of 1.3697.
            [Example] = Place(Example, 1.3697m),
            [Plain] = Place(Plain, 1),
            [RuralExample] = Place(RuralExample, 1.3697m) with { RuralSch = true },
        }.ToFrozenDictionary())),
        OppsProviders = Dataset("opsf", Release(new Dictionary<string, OppsProvider>
        {
            [Urban] = Provider(Urban, "1"),
            [Failed] = Provider(Failed, null),
        }.ToFrozenDictionary())),
        Policy = new Policy(
        [
            .. Policy().Parameters,
            Parameter("opps-labor-share", 0.6m),
            Parameter("opps-reporting-ratio", 0.9805m),
            Parameter("opps-remedy-offset", 0.9951m),
            Parameter("opps-rural-adjustment", 1.071m),
            Parameter("opps-copayment-cap", 1736),
            Parameter("opps-multiple-procedure", 0.5m),
        ]),
    }.WithEmptyEdits().WithZips(new Dictionary<string, AscWageIndex> { [Area] = new(Area, "Synthetic Urban", 1.1m, Row("asc_wage_index", 2)) }.ToFrozenDictionary(), Area);

    // Synthetic modifiers in a shape no real modifier has, each confirmed for a role (ADR 0021) or flagged by the code editor.
    private const string Bilaterally = "9A";
    private const string BeforeAnesthesia = "9B";
    private const string AfterAnesthesia = "9C";
    private const string Reduced = "9D";
    private const string Repeated = "9E";
    private const string RepeatedByAnother = "9F";
    private const string Exempt = "9G";
    private const string Unread = "9Z";

    // A code editor release: version 104 serves the third quarter of 2026; the rows' versions span it.
    private static readonly CodeEditorData Editor = new(
        [new(104, On("2026-07-01"), On("2026-09-30"), "27.2.1")],
        new Dictionary<string, EditorCode[]>
        {
            [Angiography] = [new(90, 104, BilateralKind.Conditional, false, Row("ioce_code", 9))],
            [Clinic] = [new(90, 104, BilateralKind.Inherent, false, Row("ioce_code", 7))],
            [Costly] = [new(90, 104, BilateralKind.Inherent, false, Row("ioce_code", 2))],
            [NewTechnology] = [new(90, 104, BilateralKind.Conditional, true, Row("ioce_code", 3))],
            [Procedure] = [new(90, 104, BilateralKind.Conditional, false, Row("ioce_code", 4))],
            [Service] = [new(90, 104, BilateralKind.Conditional, false, Row("ioce_code", 5))],
            [Smaller] = [new(90, 104, BilateralKind.Independent, false, Row("ioce_code", 6))],
            [Stv] = [new(90, 104, BilateralKind.Conditional, false, Row("ioce_code", 8))],
            [Ancillary] = [Flagged() with { CriticalCareAncillary = true }],
            [CarePlanning] = [Flagged() with { AdvanceCarePlanning = true }],
            [Device] = [Flagged() with { TerminatedDevice = true }],
            [Monitoring] = [Flagged() with { CriticalCareAncillary = true, StvPackaged = true }],
            [Preventive] = [Flagged() with { NoCostSharing = true, OutsideComprehensive = true }],
            [RadiosurgeryPlan] = [Flagged() with { RadiosurgeryPlanning = true }],
            [Sided] = [Flagged() with { Bilateral = BilateralKind.Inherent }],
            [SeparateInpatient] = [Flagged() with { SeparateProcedure = true }],
            [Software] = [Flagged() with { SoftwareAddOn = true }],
            [SometimesTherapy] = [Flagged() with { TherapyConditional = true }],
            [Wellness] = [Flagged() with { AnnualWellnessVisit = true }],
        }.ToFrozenDictionary(),
        new Dictionary<string, EditorModifier[]>
        {
            [Exempt] = [new(90, 104, true, Row("ioce_modifier", 4))],
            [Repeated] = [new(90, 104, true, Row("ioce_modifier", 2))],
            [RepeatedByAnother] = [new(90, 104, true, Row("ioce_modifier", 3))],
        }.ToFrozenDictionary(),
        false)
    {
        DeviceOffsets = Values((Device, 1000)),
        Ranks = Values((NewProcedure, 1), (Ranked, 2), (Primary, 3), (Sided, 4)),
        SoftwareAddOns = new Dictionary<string, EditorAddOn[]> { [Software] = [new(90, 104, Service, Row("ioce_addon_software", 2))] }.ToFrozenDictionary(),
    };

    private static FrozenDictionary<string, EditorValue[]> Values(params (string Code, decimal Value)[] rows) =>
        rows.ToFrozenDictionary(r => r.Code, r => new EditorValue[] { new(90, 104, r.Value, Row("ioce_comprehensive", 2)) });

    private static EditorCode Flagged() => new(90, 104, BilateralKind.None, false, Row("ioce_code", 10));

    private static readonly Snapshot Editing = World with
    {
        PaymentModifiers = new Dictionary<string, IReadOnlyList<string>>
        {
            ["bilateral"] = [Bilaterally],
            ["reduced-services"] = [Reduced],
            ["repeat-by-other-practitioner"] = [RepeatedByAnother],
            ["repeat-by-same-practitioner"] = [Repeated],
            ["terminated-after-anesthesia"] = [AfterAnesthesia],
            ["terminated-before-anesthesia"] = [BeforeAnesthesia],
        },
        CodeEditor = Dataset("ioce", Release(Editor)),
        Policy = new Policy([.. World.Policy.Parameters, Parameter("opps-terminated-procedure", 0.5m)]),
    };

    // Chapter 4, 30.2's examples leave out sequestration, here a rate of 0, and example 2 caps the copayment at $776.
    private static readonly Snapshot Manual = World with
    {
        Policy = new Policy(
        [
            .. Policy(without: Engine.Policy.Sequestration).Parameters,
            Parameter(Engine.Policy.Sequestration, 0),
            Parameter("opps-labor-share", 0.6m),
            Parameter("opps-copayment-cap", 776),
            Parameter("opps-multiple-procedure", 0.5m),
        ]),
    };

    // 90 FR 53448, section II.H: APC 5071's $723.47 at a wage index of 1.3697 is $883.95; for a hospital that failed
    // quality reporting, the national rate reduced by the reporting ratio of 0.9805 and rounded, $709.36, gives $866.71.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.wage-index")]
    [Trait("Rule", "opps.quality-reporting")]
    [Trait("Rule", "opps.rate")]
    public void The_final_rules_worked_example_is_matched()
    {
        var estimate = Estimate(Done(Example5071, ccn: Example));
        Assert.Equal("883.95", estimate.Show()[0]);
        Assert.Equal(Geography.Local, estimate.Facts.Geography);

        var failed = World with
        {
            OppsProviders = Dataset("opsf", Release(new Dictionary<string, OppsProvider> { [Example] = Provider(Example, null) }.ToFrozenDictionary())),
        };
        estimate = Estimate(Done(Example5071, ccn: Example), data: failed);
        Assert.Equal("866.71", estimate.Show()[0]);
        Assert.Contains(estimate.Trace, s => s.Rule == "opps.quality-reporting" && s.Result.Value == 709.36m);
        Assert.Equal(CheckStatus.Checked, Assert.Single(estimate.Checks, c => c.Rule == "opps.quality-reporting").Status);
    }

    // Chapter 4, 10.7: an outlier payment needs the hospital's charges and cost-to-charge ratio, and each estimate says so.
    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "opps.outliers")]
    public void Outlier_payments_are_said_not_to_be_worked_out()
    {
        var checks = Estimate(Done(Procedure, ccn: Plain)).Checks;
        var outliers = Assert.Single(checks, c => c.Rule == "opps.outliers");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.NeedsClaimInformation), (outliers.Status, Assert.Single(outliers.Reasons).Code));
    }

    // Without a Provider Specific File record, the hospital is taken to have met the requirements, and the check says so.
    // A New Technology APC is never reduced (chapter 4, 10.6.2.2).
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "opps.quality-reporting")]
    public void An_unknown_quality_status_is_assumed_met_and_new_technology_is_never_reduced()
    {
        var unknown = Estimate(Done(Procedure, ccn: Plain));
        Assert.Equal("1000.00", unknown.Show()[0]);
        Assert.Equal(CheckStatus.Skipped, Assert.Single(unknown.Checks, c => c.Rule == "opps.quality-reporting").Status);

        Assert.Equal("980.50", Estimate(Done(Procedure, ccn: Failed)).Show()[0]);
        Assert.Equal("2000.00", Estimate(Done(NewTechnology, ccn: Failed)).Show()[0]);
    }

    // 60 percent wage adjusted: 1000 x 0.6 x 1.2 + 400 = 1120.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.wage-index")]
    public void Sixty_percent_of_the_rate_is_adjusted_by_the_hospitals_wage_index() =>
        Assert.Equal("1120.00", Estimate(Done(Procedure)).Show()[0]);

    // WS-01: a national rate is never shown where the hospital is part of the calculation; drugs need no hospital.
    [Fact]
    [Trait("Req", "WS-01")]
    [Trait("Req", "ENG-06")]
    [Trait("Rule", "opps.wage-index")]
    public void Without_a_hospital_the_rate_is_not_shown_and_the_hospital_is_asked_for()
    {
        Assert.Equal(ReasonCodes.MissingInput, Estimate(Done(Procedure, ccn: null)).Show()[0]);
        var ccn = Assert.Single(PricingEngine.Standard.Inputs(Done(Procedure, ccn: null), World).Inputs, i => i.Input == "ccn");
        Assert.True(ccn.Required);
        Assert.Equal("T", ccn.Indicator!.Value);
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Done(Procedure, ccn: "SYN999")).Show()[0]);

        // The impact file leaves out children's and cancer hospitals (its layout), which the Provider Specific File lists:
        // without the inpatient wage index tables for the year, their wage index cannot be worked out.
        var held = World with { OppsProviders = Dataset("opsf", Release(new Dictionary<string, OppsProvider> { ["SYN998"] = Provider("SYN998", "1") }.ToFrozenDictionary())) };
        var exempt = Price(Request(Done(Procedure, ccn: "SYN998")), held, new OppsSystem()).Requested.Estimate();
        Assert.Equal(ReasonCodes.NoDataForDate, exempt.Show()[0]);

        var drug = Estimate(Done(Drug, ccn: null) with { Units = 2 });
        Assert.Equal("100.00", drug.Show()[0]);
        Assert.Equal(Geography.Uniform, drug.Facts.Geography);
    }

    // Hospitals the impact file leaves out, priced from their Provider Specific File records as CMS's OPPS Pricer 2026.2
    // prices them (ADR 0044), each value worked by hand from the Pricer's rules: DetermineCbsa, WageIndexLookupAndFloor2023,
    // WageIndexImputedFloorAdjustment, WageIndexOutmigrationAdjustment and WageIndexTransitionAdjustment2026.
    private const string Children = "SYN010";
    private const string Cancer = "SYN011";
    private const string Imputed = "SYN012";
    private const string Capped = "SYN013";
    private const string RuralSole = "SYN014";
    private const string Reclassified = "SYN015";
    private const string Waived = "SYN016";
    private const string MentalHealth = "SYN017";
    private const string Stale = "SYN018";

    // Made-up areas: one urban in state 01, one urban in state 40, and a county with an out-migration adjustment.
    private static readonly string LowArea = new('6', 5);
    private static readonly string IslandArea = new('4', 5);
    private static readonly string OutCounty = new('1', 5);

    private static readonly Snapshot Unlisted = World with
    {
        OppsProviders = Dataset("opsf", Release(new Dictionary<string, OppsProvider>
        {
            [Children] = Unlisted05(Children) with { CountyCode = OutCounty },
            [Cancer] = Unlisted05(Cancer) with { ProviderType = "13", SpecialPayment = "1", SpecialWageIndex = 0.95m, Effective = On("2026-01-01"), SupplementalFlag = "1", SupplementalWageIndex = 1.2m },
            [Imputed] = Unlisted05(Imputed) with { ProviderType = "00", CbsaActual = IslandArea, StateCode = "40" },
            [Capped] = Unlisted05(Capped) with { Effective = On("2026-01-01"), SupplementalFlag = "1", SupplementalWageIndex = 0.9123m },
            [RuralSole] = Unlisted05(RuralSole) with { ProviderType = "16", CbsaActual = "01" },
            [Reclassified] = Unlisted05(Reclassified) with { SpecialPayment = "Y", CbsaWage = LowArea },
            [Waived] = Unlisted05(Waived) with { Waiver = "Y" },
            [MentalHealth] = Unlisted05(MentalHealth) with { ProviderType = "47" },
            [Stale] = Unlisted05(Stale) with { SpecialPayment = "2", SpecialWageIndex = 0.9m },
        }.ToFrozenDictionary())),
        IppsWageIndex = Dataset("ipps-wage-index", Release(new IppsWageIndexRelease(
            new Dictionary<(string, string), IppsWageIndex>
            {
                [("01", "01")] = new("01", "01", 0.7393m, 0.7393m, null, Row("ipps_wage_index", 3)),
                [(Area, "01")] = new(Area, "01", 0.8512m, 0.8601m, null, Row("ipps_wage_index", 4)),
                [(LowArea, "01")] = new(LowArea, "01", 0.7m, 0.7m, null, Row("ipps_wage_index", 5)),
                [("40", "40")] = new("40", "40", 0.2382m, 0.2382m, 0.3142m, Row("ipps_wage_index", 6)),
                [(IslandArea, "40")] = new(IslandArea, "40", 0.29m, 0.29m, null, Row("ipps_wage_index", 7)),
            }.ToFrozenDictionary(),
            new Dictionary<string, IppsOutmigration> { [IppsWageIndexRelease.County(OutCounty)] = new(OutCounty, 0.0065m, Row("ipps_outmigration", 3)) }.ToFrozenDictionary()))),
        HospitalEnrollments = Dataset("hospital-enrollments", Release(new Dictionary<string, HospitalEnrollment>
        {
            [Children] = new(Children, "SYNTHETIC CHILDRENS HOSPITAL CORPORATION", "SYNTHETIC CHILDRENS HOSPITAL", "00-09", "AL", Row("hospital_enrollment", 2)),
        }.ToFrozenDictionary())),
        Policy = new Policy([.. World.Policy.Parameters, Parameter("opps-wage-index-cap", 0.95m)]),
    };

    // A children's hospital in an urban area of state 01, its record from before the year, without an indicator.
    private static OppsProvider Unlisted05(string ccn) =>
        new(ccn, null, On("2020-01-01"), null, "05", "1", Row("opps_provider", 3)) { CbsaActual = Area, StateCode = "01", SpecialPayment = null };

    // The area's 0.8512 is above the state's rural floor of 0.7393, and the county's out-migration adjustment of 0.0065
    // makes 0.8577: 1000 x 0.6 x 0.8577 + 400 = 914.62.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.wage-index")]
    public void A_childrens_hospital_the_impact_file_leaves_out_is_priced_with_the_wage_index_the_pricer_works_out()
    {
        var estimate = Estimate(Done(Procedure, ccn: Children), data: Unlisted);
        Assert.Equal("914.62", estimate.Show()[0]);
        Assert.Equal(Geography.Local, estimate.Facts.Geography);
        Assert.Contains(estimate.Facts.Labels, l => l.Code == ReasonCodes.PsfWageIndex);
        var held = Assert.Single(estimate.Facts.Labels, l => l.Code == ReasonCodes.CostReportPayments);
        Assert.Contains("a children's hospital", held.Text, StringComparison.Ordinal);

        var floors = Assert.Single(estimate.Trace, s => s.Operation == Operation.GreaterOf);
        Assert.Equal((0.8512m, "greater of Area wage index and State's rural floor"), (floors.Result.Value, floors.Formula));
        Assert.All(floors.Inputs, i => Assert.Equal("ipps-wage-index", Assert.IsType<RowSource>(i.Source).Dataset));
        Assert.Contains(floors.Facts, f => f is { Name: "CBSA" } && f.Value == Area);
        var migration = Assert.Single(estimate.Trace, s => s.Result.Name == "Wage index with the county's out-migration adjustment");
        Assert.Equal(0.8577m, migration.Result.Value);
        Assert.Contains(estimate.Trace.SelectMany(s => s.Facts), f => f is { Name: "Hospital" } && f.Value == $"{Children} SYNTHETIC CHILDRENS HOSPITAL");
    }

    // A special wage index (indicator 1) from a record of the year is the wage index, and no cap applies to it:
    // 1000 x 0.6 x 0.95 + 400 = 970. A cancer hospital's adjustment is paid through its cost report.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.wage-index")]
    public void A_cancer_hospitals_special_wage_index_is_used_as_it_is()
    {
        var estimate = Estimate(Done(Procedure, ccn: Cancer), data: Unlisted);
        Assert.Equal("970.00", estimate.Show()[0]);
        Assert.DoesNotContain(estimate.Trace, s => s.Operation == Operation.GreaterOf || s.RoundedToPlaces is not null);
        Assert.Contains("cancer hospital payment adjustment", Assert.Single(estimate.Facts.Labels, l => l.Code == ReasonCodes.CostReportPayments).Text, StringComparison.Ordinal);
        Assert.Contains(estimate.Trace.SelectMany(s => s.Inputs), i => i is { Name: "Special wage index" } && i.Source is RowSource { Field: "special_wage_index" });

        // Without a name in the enrollments, the hospital is named by its CCN.
        Assert.Contains(estimate.Trace.SelectMany(s => s.Facts), f => f is { Name: "Hospital" } && f.Value == Cancer);

        // One from an earlier year is not the year's: the Pricer returns the claim (return code 52), and the line, which the
        // wage index adjusts, is not priced.
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Procedure, ccn: Stale), data: Unlisted).Show()[0]);
    }

    // The area's 0.29 is raised to state 40's imputed floor of 0.3142, above its rural floor of 0.2382:
    // 1000 x 0.6 x 0.3142 + 400 = 588.52.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.wage-index")]
    public void A_wage_index_is_raised_to_the_states_imputed_floor() =>
        Assert.Equal("588.52", Estimate(Done(Procedure, ccn: Imputed), data: Unlisted).Show()[0]);

    // 0.8512 is (0.8512 - 0.9123) / 0.9123 = -0.0670 from the prior year's 0.9123, more than a 5 percent decrease, so it
    // is 0.9123 x 0.95 = 0.866685, rounded half up to 0.8667: 1000 x 0.6 x 0.8667 + 400 = 920.02.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.wage-index")]
    public void A_wage_index_decrease_of_more_than_5_percent_is_capped_and_rounded_to_four_places()
    {
        var estimate = Estimate(Done(Procedure, ccn: Capped), data: Unlisted);
        Assert.Equal("920.02", estimate.Show()[0]);
        var cap = Assert.Single(estimate.Trace, s => s.RoundedToPlaces == 4);
        Assert.Equal(0.8667m, cap.Result.Value);
        Assert.Contains(cap.Facts, f => f.Name == "Change from the prior year's wage index" && f.Value == "-6.7 percent");

        // Without the year's cap, the hospital is not priced.
        var uncapped = Unlisted with { Policy = World.Policy };
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Procedure, ccn: Capped), data: uncapped).Show()[0]);
    }

    // ADR 0090: a record from before the year of service does not have the year's special or prior-year wage index, and CMS's
    // list for the year does. The special one is used as it is: 1000 x 0.6 x 0.95 + 400 = 970. The prior year's 0.9123 caps
    // the area's 0.8512 at 0.8667, as above: 920.02.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.wage-index")]
    public void CMS_list_of_wage_indexes_stands_in_until_the_hospitals_record_for_the_year_is_out()
    {
        var older = On("2025-07-01");
        var listed = Of(OppsProvidersOf(Capped) with { Effective = older }, prior: 0.9123m);
        var capped = Estimate(Done(Procedure, ccn: Capped), data: listed);
        Assert.Equal("920.02", capped.Show()[0]);
        Assert.Contains(capped.Trace.SelectMany(s => s.Inputs), i => i is { Name: "Prior year's wage index", Source: RowSource { Dataset: "opps-wage-index" } });

        // The hospital's own flag for the year may not be set yet, or may be last year's.
        Assert.Equal("920.02", Estimate(Done(Procedure, ccn: Capped), data: Of(OppsProvidersOf(Capped) with { Effective = older, SupplementalFlag = null, SupplementalWageIndex = null }, prior: 0.9123m)).Show()[0]);

        var special = Estimate(Done(Procedure, ccn: Capped), data: Of(OppsProvidersOf(Capped) with { Effective = older }, prior: 0.9123m, special: 0.95m));
        Assert.Equal("970.00", special.Show()[0]);
        Assert.Contains(special.Trace.SelectMany(s => s.Inputs), i => i is { Name: "Special wage index", Source: RowSource { Dataset: "opps-wage-index" } });
        Assert.Equal("970.00", Estimate(Done(Procedure, ccn: Stale), data: Of(OppsProvidersOf(Stale), prior: 0.9123m, special: 0.95m)).Show()[0]);

        // A hospital the year's list leaves out has no cap: 1000 x 0.6 x 0.8512 + 400 = 910.72. Without the list, whether it
        // has one is not known.
        Assert.Equal("910.72", Estimate(Done(Procedure, ccn: Capped), data: Of(OppsProvidersOf(Capped) with { Effective = older })).Show()[0]);
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Procedure, ccn: Capped), data: listed with { OppsWageIndex = Dataset<OppsWageIndexRelease>("opps-wage-index") }).Show()[0]);

        // Last year's special wage index is not this year's, and a record for the year decides over the list.
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Procedure, ccn: Stale), data: Of(OppsProvidersOf(Stale), prior: 0.9123m)).Show()[0]);
        Assert.Equal("920.02", Estimate(Done(Procedure, ccn: Capped), data: Of(OppsProvidersOf(Capped), prior: 0.5m, special: 0.99m)).Show()[0]);

        static OppsProvider OppsProvidersOf(string ccn) => Unlisted.OppsProviders.Releases[0].Data[ccn];

        static Snapshot Of(OppsProvider provider, decimal? prior = null, decimal? special = null) => Unlisted with
        {
            OppsProviders = Dataset("opsf", Release(new Dictionary<string, OppsProvider> { [provider.Ccn] = provider }.ToFrozenDictionary())),
            OppsWageIndex = Dataset("opps-wage-index", Release(new OppsWageIndexRelease(List(provider.Ccn, prior, "opps_prior_wage_index"), List(provider.Ccn, special, "opps_special_wage_index")))),
        };

        static FrozenDictionary<string, OppsListedWageIndex> List(string ccn, decimal? index, string table) =>
            (index is { } value ? new Dictionary<string, OppsListedWageIndex> { [ccn] = new(value, Row(table, 2)) } : []).ToFrozenDictionary();
    }

    // Provider type 16 in rural area 01: 7.1 percent more, 1071.00, then 1071 x 0.6 x 0.7393 + 428.40 = 903.47.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.rural-adjustment")]
    [Trait("Rule", "opps.wage-index")]
    public void A_sole_community_hospital_in_a_rural_area_is_raised_as_the_pricer_decides()
    {
        var estimate = Estimate(Done(Procedure, ccn: RuralSole), data: Unlisted);
        Assert.Equal("903.47", estimate.Show()[0]);
        Assert.Contains(estimate.Trace.SelectMany(s => s.Facts), f => f is { Name: "Rural sole community hospital" } && f.Value == "provider type 16, CBSA 01");
        Assert.DoesNotContain(estimate.Facts.Labels, l => l.Code == ReasonCodes.CostReportPayments);
    }

    // A reclassified hospital's, a waived provider's and another provider type's are not worked out.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.wage-index")]
    public void A_reclassified_waived_or_other_provider_is_not_priced_from_its_record()
    {
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Procedure, ccn: Reclassified), data: Unlisted).Show()[0]);
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Done(Procedure, ccn: Waived), data: Unlisted).Show()[0]);
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Procedure, ccn: MentalHealth), data: Unlisted).Show()[0]);

        // A drug is paid at the national rate, whatever the hospital; so is a rate the wage index does not adjust, such
        // as a brachytherapy source's (U), at a hospital whose wage index is not worked out: quality reporting met, no
        // 340B remedy offset and no rural adjustment leave its rate of 50.00.
        Assert.Equal("50.00", Estimate(Done(Drug, ccn: Children), data: Unlisted).Show()[0]);
        foreach (var ccn in new[] { Reclassified, Stale })
        {
            var source = Estimate(Done(Brachytherapy, ccn: ccn), data: Unlisted);
            Assert.Equal("50.00", source.Show()[0]);
            Assert.Contains(source.Trace.SelectMany(s => s.Facts), f => f is { Name: "Hospital" } && f.Value == ccn);
            Assert.Contains(source.Facts.Labels, l => l.Code == ReasonCodes.CostReportPayments);
            Assert.DoesNotContain(source.Facts.Labels, l => l.Code == ReasonCodes.PsfWageIndex);
        }

        // Without the inpatient wage index tables, only the line the wage index adjusts lacks data, and says which.
        var untabled = Unlisted with { IppsWageIndex = Dataset<IppsWageIndexRelease>("ipps-wage-index") };
        Assert.Equal("50.00", Estimate(Done(Brachytherapy, ccn: Children), data: untabled).Show()[0]);
        var waiting = Estimate(Done(Procedure, ccn: Children), data: untabled);
        Assert.Equal(ReasonCodes.NoDataForDate, waiting.Show()[0]);
        Assert.Equal("The ipps-wage-index data", waiting.Amounts[Enum.GetValues<AmountKind>()[0]].Reason!.Details["source"]);

        // A special wage index is the record's own, and a reclassified hospital's is not worked out with or without them.
        Assert.Equal("970.00", Estimate(Done(Procedure, ccn: Cancer), data: untabled).Show()[0]);
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Procedure, ccn: Reclassified), data: untabled).Show()[0]);
    }

    // A code only the OPPS pays here offers its setting, which no physician fee schedule rate asks for.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Req", "WS-03")]
    public void A_code_the_opps_lists_offers_the_hospital_outpatient_setting()
    {
        var setting = Assert.Single(PricingEngine.Standard.Inputs(Done(Visit) with { Setting = null, Ccn = null }, World).Inputs, i => i.Input == "setting");
        Assert.Equal(["outpatientHospital"], setting.Choices);
        Assert.DoesNotContain(PricingEngine.Standard.Inputs(Done(Visit), World).Inputs, i => i.Input == "setting");
    }

    // The hospital's estimate and the physician's facility estimate for the same line both draw on the one Part B
    // deductible, though only the physician's has a setting (ADJ-05, ADJ-10). A plumbing test: the physician fee
    // schedule row is made up and only that each estimate is split is checked.
    [Fact]
    [Trait("Req", "ADJ-05")]
    [Trait("Req", "ADJ-10")]
    public void A_line_with_a_hospital_and_a_physician_estimate_splits_both()
    {
        var physician = World with
        {
            Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease(
                [(Visit, "", new PhysicianRate
                {
                    Status = "A", Work = 1, PeNonfacility = 1, NonfacilityNa = false, PeFacility = 1, FacilityNa = false, Malpractice = 0, Pctc = "0",
                    GlobalDays = "XXX", MultipleProcedure = "0", Bilateral = "0", Assistant = "0", CoSurgeons = "0", Team = "0", ImagingFamily = "99",
                    ConversionFactor = 30, Opps = new OppsValues(0, 0, 0), Row = Row("rate_pfs", 1),
                })],
                [],
                [("0", "0", new Gpci(1, 1, 1, Row("pfs_gpci", 1)))]))),
        };

        foreach (var status in new[] { DeductibleStatus.Met, DeductibleStatus.NotMet, DeductibleStatus.Unknown })
        {
            var line = Price(Request(Done(Visit)).With(status, year: Day.Year), physician, new OppsSystem(), new PhysicianSystem()).Requested.Line();
            Assert.Equal(2, line.Estimates.Count);
            Assert.All(line.Estimates, e => Assert.NotEqual(AmountStatus.Unavailable, e.Amounts[AmountKind.PatientResponsibility].Status));
        }
    }

    // A bulk job withholds a hospital estimate it cannot stand behind (EDI-02, EDI-07): withheld before cost sharing, it
    // draws none of the deductible, so the next line's split is the same as when that line is priced alone (ADJ-07).
    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "EDI-07")]
    public void A_withheld_estimate_draws_none_of_the_deductible()
    {
        var drug = Done(Drug, "2") with { Units = 2 };
        var claim = Request(Done(Procedure), drug).With(DeductibleStatus.NotMet, year: Day.Year);
        var why = new Reason(ReasonCodes.MissingInput, ("input", "the hospital's CMS Certification Number (CCN)"));
        var lines = Price(claim with { Withheld = new Dictionary<string, Reason> { ["1"] = why } }, World, new OppsSystem()).Requested!.Lines;
        var withheld = Assert.Single(lines[0].Estimates).Amounts[AmountKind.Allowed];
        Assert.Equal((AmountStatus.Unavailable, ReasonCodes.MissingInput), (withheld.Status, withheld.Reason!.Code));

        // Priced, the procedure uses up the deductible the drug would otherwise draw.
        var alone = Estimate(drug with { Id = "1" }, DeductibleStatus.NotMet).Show();
        Assert.Equal(alone, Assert.Single(lines[1].Estimates).Show());
        Assert.NotEqual(alone, Assert.Single(Price(claim, World, new OppsSystem()).Requested!.Lines[1].Estimates).Show());
    }

    // PS-06: without a hospital, an area's wage index gives a labeled fallback estimate, 1000 x 0.6 x 1.1 + 400, which
    // applies none of the hospital's own adjustments and says so.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.wage-index")]
    public void Without_a_hospital_an_areas_wage_index_gives_a_labeled_estimate()
    {
        var estimate = Estimate(Done(Procedure, ccn: null) with { Cbsa = Area });
        Assert.Equal("1060.00", estimate.Show()[0]);
        Assert.Contains(estimate.Facts.Labels, l => l.Code == ReasonCodes.AreaWageIndex);
        Assert.Equal(CheckStatus.Skipped, Assert.Single(estimate.Checks, c => c.Rule == "opps.rural-adjustment").Status);
        Assert.False(Assert.Single(PricingEngine.Standard.Inputs(Done(Procedure, ccn: null) with { Cbsa = Area }, World).Inputs, i => i.Input == "ccn").Required);
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Done(Procedure, ccn: null) with { Cbsa = "97" }).Show()[0]);
    }

    // PS-06: without a hospital or a CBSA, the CBSA the ZIP code lies in, by the Census Bureau's ZCTA of the same digits
    // and CMS's county to CBSA crosswalk, gives the same estimate as entering it, labeled as approximate. A ZIP code that
    // places the line in no single CBSA asks for the hospital or the CBSA.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Req", "WS-01")]
    [Trait("Rule", "opps.wage-index")]
    public void Without_a_hospital_or_an_area_the_zip_codes_area_gives_a_labeled_estimate()
    {
        foreach (var zip in new[] { Zip('1') + "1234", Zip('2') })
        {
            var estimate = Estimate(Done(Procedure, ccn: null) with { Zip = zip });
            Assert.Equal("1060.00", estimate.Show()[0]);
            Assert.Equal([ReasonCodes.AreaWageIndex, ReasonCodes.CbsaFromZip], estimate.Facts.Labels.Select(l => l.Code).Where(c => c is ReasonCodes.AreaWageIndex or ReasonCodes.CbsaFromZip));
            var facts = estimate.Trace.SelectMany(s => s.Facts).ToList();
            Assert.Contains(facts, f => f is { Name: "ZIP Code Tabulation Area" } && f.Value == zip[..5] && f.Source is RowSource { Dataset: "zcta-county" });
            Assert.Contains(facts, f => f.Name == $"County, in CBSA {Area}" && f.Source is RowSource { Field: "cbsa" } source && source.Row.File.Table == "asc_county_cbsa");
            Assert.False(Assert.Single(PricingEngine.Standard.Inputs(Done(Procedure, ccn: null) with { Zip = zip }, World).Inputs, i => i.Input == "ccn").Required);

            // As with a CBSA entered, the hospital's own adjustments are reported as skipped.
            Assert.Equal(CheckStatus.Skipped, Assert.Single(estimate.Checks, c => c.Rule == "opps.remedy-offset").Status);
            Assert.Equal(CheckStatus.Skipped, Assert.Single(estimate.Checks, c => c.Rule == "opps.rural-adjustment").Status);

            // The hospital is not known, not missing from the Provider Specific File.
            var quality = Assert.Single(estimate.Checks, c => c.Rule == "opps.quality-reporting");
            Assert.Equal(CheckStatus.Skipped, quality.Status);
            Assert.Equal("It depends on whether the hospital met the quality reporting requirements (the rate assumes it did), which the line does not say.", Assert.Single(quality.Reasons).Text);
        }

        // An entered CBSA is used over the ZIP code's, without the label.
        Assert.DoesNotContain(Estimate(Done(Procedure, ccn: null) with { Zip = Zip('3'), Cbsa = Area }).Facts.Labels, l => l.Code == ReasonCodes.CbsaFromZip);

        foreach (var (zip, why) in new[] { (Zip('3'), "more than one CBSA"), (Zip('4'), "does not list"), (Zip('5'), "not a Census ZIP Code Tabulation Area") })
        {
            var reason = Estimate(Done(Procedure, ccn: null) with { Zip = zip }).Amounts.Values.First().Reason!;
            Assert.Equal(ReasonCodes.MissingInput, reason.Code);
            Assert.Contains(why, reason.Text, StringComparison.Ordinal);
            Assert.True(Assert.Single(PricingEngine.Standard.Inputs(Done(Procedure, ccn: null) with { Zip = zip }, World).Inputs, i => i.Input == "ccn").Required);
        }

        // A rate paid without a wage adjustment is national in any area, but still without the hospital's own
        // adjustments, so it is labeled; without an area, the hospital is asked for.
        foreach (var located in new[] { Done(Brachytherapy, ccn: null) with { Cbsa = Area }, Done(Brachytherapy, ccn: null) with { Zip = Zip('1') } })
        {
            var national = Estimate(located);
            Assert.Equal("50.00", national.Show()[0]);
            Assert.Contains(national.Facts.Labels, l => l.Code == ReasonCodes.HospitalNotKnown);
            Assert.DoesNotContain(national.Facts.Labels, l => l.Code is ReasonCodes.AreaWageIndex or ReasonCodes.CbsaFromZip);
            Assert.Equal(CheckStatus.Skipped, Assert.Single(national.Checks, c => c.Rule == "opps.remedy-offset").Status);

            // A rural sole community hospital's sources are raised, so an unknown hospital's could be.
            Assert.Equal(CheckStatus.Skipped, Assert.Single(national.Checks, c => c.Rule == "opps.rural-adjustment").Status);
        }

        Assert.Equal(ReasonCodes.MissingInput, Estimate(Done(Brachytherapy, ccn: null)).Show()[0]);

        var unloaded = Price(Request(Done(Procedure, ccn: null) with { Zip = Zip('1') }), World with { ZipCounties = Dataset<FrozenDictionary<string, IReadOnlyList<ZctaCounty>>>("zcta-county") }, new OppsSystem()).Requested.Estimate();
        Assert.Equal(ReasonCodes.MissingInput, unloaded.Show()[0]);
    }

    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.wage-index")]
    public void A_ccn_must_have_six_digits_or_capital_letters() =>
        Assert.Equal("ccn", Assert.Single(Price(Request(Done(Procedure, ccn: "syn01")), World, new OppsSystem()).Problems).Details["field"]);

    // The 340B remedy offset for a hospital in addendum R: 1000 x 0.9951. Not for drugs, nor for a New Technology APC's
    // fixed rate (90 FR 53721), here 2000 at a wage index of 1.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.remedy-offset")]
    public void A_hospital_in_addendum_r_takes_the_remedy_offset()
    {
        Assert.Equal("995.10", Estimate(Done(Procedure, ccn: Offset)).Show()[0]);
        Assert.Equal("50.00", Estimate(Done(Drug, ccn: Offset)).Show()[0]);
        Assert.Equal("2000.00", Estimate(Done(NewTechnology, ccn: Offset)).Show()[0]);

        // Without the APC file, whether the APC is a New Technology one is not known, so the rate is not shown.
        var noApcs = World with { OppsApc = Dataset<FrozenDictionary<string, OppsApc>>("opps-apc") };
        Assert.Equal(ReasonCodes.NoDataForDate, Estimate(Done(Procedure, ccn: Offset), data: noApcs).Show()[0]);

        // A loaded APC file that does not list the APC says so.
        var unlisted = World with { OppsApc = Dataset("opps-apc", Release(AllGroups().Where(g => g.Key != "5112").ToFrozenDictionary())) };
        Assert.Equal(ReasonCodes.NoRateListed, Estimate(Done(Procedure, ccn: Offset), data: unlisted).Show()[0]);
    }

    // Step 3: a rural sole community hospital's rate times 1.071, rounded to the cent before the wage adjustment, as CMS's
    // OPPS Pricer 2026.2 computes it (calculateWageAdjustedPaymentAndSchAdj): 1000 x 1.071 = 1071.00, then 1071 x 0.6 x 0.8
    // + 1071 x 0.4 = 942.48. With CMS's APC 5071 example rate and wage index (90 FR 53448, section II.H, full text on
    // federalregister.gov retrieved 2026-12-17: $723.47 and 1.3697), 723.47 x 1.071 = 774.84, then 774.84 x 0.6 x 1.3697
    // + 774.84 x 0.4 = 946.715..., so 946.72, where rounding only once after the wage adjustment would give 946.71.
    // Not for drugs, nor skin substitutes. The Pricer raises brachytherapy sources too (BloodProductAndBrachytherapy2026),
    // though chapter 4, 10.6.1, and the yearly rule leave them out, so the estimate says what it follows: 50 x 1.071.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.rural-adjustment")]
    public void A_rural_sole_community_hospital_is_paid_more_for_most_services()
    {
        Assert.Equal("942.48", Estimate(Done(Procedure, ccn: RuralSch)).Show()[0]);
        Assert.Equal("946.72", Estimate(Done(Example5071, ccn: RuralExample)).Show()[0]);
        Assert.Equal("50.00", Estimate(Done(Drug, ccn: RuralSch)).Show()[0]);
        var source = Estimate(Done(Brachytherapy, ccn: RuralSch));
        Assert.Equal("53.55", source.Show()[0]);
        Assert.Contains(ReasonCodes.Assumes, source.Facts.Labels.Codes());

        // Nor for skin substitutes, which the Pricer leaves out of it; S1 is not wage adjusted either.
        Assert.Equal("80.00", Estimate(Done(SkinSubstitute, ccn: RuralSch)).Show()[0]);
    }

    // Addendum D1: what each status indicator without a rate of its own means.
    [Theory]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "opps.rate")]
    [InlineData(Packaged, ReasonCodes.NoSeparatePayment)]
    [InlineData(Excluded, ReasonCodes.MedicareDoesNotPay)]
    [InlineData(Inpatient, ReasonCodes.OppsNotPaid)]
    [InlineData(PassThroughDevice, ReasonCodes.PaidAtCost)]
    [InlineData(Cornea, ReasonCodes.PaidAtCost)]
    [InlineData(PerDiem, ReasonCodes.NotImplementedInRelease)]
    public void Indicators_without_a_rate_of_their_own_are_not_priced(string code, string reason)
    {
        var estimate = Estimate(Done(code));
        Assert.Equal(reason, estimate.Show()[0]);
        if (reason is ReasonCodes.NoSeparatePayment or ReasonCodes.MedicareDoesNotPay)
        {
            Assert.Equal("0.00", estimate.Show()[2]);

            // 42 CFR 419.2(b): the payment for other services covers a packaged one, so the patient's share of that is all.
            Assert.Equal(reason == ReasonCodes.NoSeparatePayment ? "0.00" : ReasonCodes.PatientResponsibilityUnknown, estimate.Show()[3]);
        }
    }

    // What the claim packages adds nothing to what the patient owes, so the claim's share is known.
    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Req", "RES-04")]
    [Trait("Rule", "opps.packaging")]
    public void A_packaged_service_adds_nothing_to_the_patients_share()
    {
        var claim = Price(Request(Done(Primary), Done(Service, "2"), Done(Packaged, "3")).With(DeductibleStatus.Met), World, new OppsSystem()).Requested;
        Assert.Equal(["0.00", "0.00"], [claim.Estimate("2").Show()[3], claim.Estimate("3").Show()[3]]);
        Assert.Equal(claim.Estimate("1").Show()[3], claim.Total(AmountKind.PatientResponsibility).Amount.Show());
    }

    [Fact]
    [Trait("Rule", "opps.modifiers")]
    public void Other_modifiers_are_partly_checked()
    {
        Assert.Equal(CheckStatus.PartiallyChecked, Assert.Single(Estimate(Done(Procedure, modifiers: "ET")).Checks, c => c.Rule == "opps.modifiers").Status);
    }

    // PS-04: the OPPS pays only in the outpatient hospital setting, so a code only it lists asks for that setting.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "opps.rate")]
    public void Only_the_outpatient_hospital_setting_is_priced()
    {
        var reason = Price(Request(Done(Procedure) with { Setting = null }), World, new OppsSystem()).Requested.Line().Unavailable!;
        Assert.Equal(ReasonCodes.SettingNeeded, reason.Code);
        Assert.Equal("a hospital outpatient department", reason.Details["settings"]);
        Assert.Equal("Hospital outpatient", reason.Details["choice"]);
        Assert.Equal("setting", reason.Details["field"]);
    }

    // PS-04: with another setting entered, the line says the code is listed only for the outpatient hospital setting.
    [Theory]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "opps.rate")]
    [InlineData("nonFacility")]
    [InlineData("facility")]
    public void Another_setting_entered_is_named_as_not_the_one_listed(string setting) =>
        Assert.Equal(ReasonCodes.SettingNotListed, Price(Request(Done(Procedure) with { Setting = setting }), World, new OppsSystem()).Requested.Line().Unavailable!.Code);

    // PS-04: a status indicator the OPPS does not pay an amount for, such as an inpatient procedure's, a packaged service's
    // or a device paid at cost, is no reason to choose the outpatient hospital setting; the line names the status instead.
    [Theory]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "opps.rate")]
    [InlineData(Inpatient, "status indicator C, an inpatient procedure")]
    [InlineData(Packaged, "status indicator N, packaged into the payment for other services")]
    [InlineData(PassThroughDevice, "status indicator H, a pass-through device paid at charges reduced to cost")]
    public void A_code_the_OPPS_lists_but_does_not_pay_names_its_status(string code, string status)
    {
        var reason = Price(Request(Done(code) with { Setting = null }), World, new OppsSystem()).Requested.Line().Unavailable!;
        Assert.Equal(ReasonCodes.FacilityListOnly, reason.Code);
        Assert.Equal($"Breaking B has no fee schedule amount to estimate for {code}. The hospital outpatient list gives it {status}.", reason.Text);
    }

    // PS-04: status indicator A is paid under another fee schedule, so the line keeps the general reason.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "opps.rate")]
    public void A_code_paid_under_another_fee_schedule_keeps_the_general_reason() =>
        Assert.Equal(ReasonCodes.NoPaymentSystem, Price(Request(Done(PaidLab) with { Setting = null }), World, new OppsSystem()).Requested.Line().Unavailable!.Code);

    // Chapter 4, 30.2, example 1: a $300 rate, a 70 percent program payment percentage and $100 of deductible left:
    // Medicare pays $140 and the patient $160; with the deductible met, $210 and $90.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    public void The_manuals_first_copayment_example_is_matched()
    {
        Assert.Equal(["300.00", "300.00", "140.00", "160.00"], Estimate(Done(Copay300, ccn: Plain), DeductibleStatus.NotMet, Manual).Show());
        Assert.Equal(["300.00", "300.00", "210.00", "90.00"], Estimate(Done(Copay300, ccn: Plain), DeductibleStatus.Met, Manual).Show());
    }

    // Example 2: a $2,000 rate, 55 percent, $100 of deductible left and the copayment capped at an inpatient deductible of
    // $776: Medicare pays $1,124, the patient $100 and $776.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    public void The_copayment_is_capped_at_the_inpatient_deductible() =>
        Assert.Equal(["2000.00", "2000.00", "1124.00", "876.00"], Estimate(Done(Copay2000, ccn: Plain), DeductibleStatus.NotMet, Manual).Show());

    // Chapter 4, 30.2: the cap is for each procedure or service, so two units of example 2's service, with the deductible
    // met, are capped at 2 x $776 = $1,552 rather than 45 percent of $4,000, $1,800; Medicare pays $4,000 - $1,552.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    public void Each_service_of_a_line_has_its_own_copayment_cap() =>
        Assert.Equal(["4000.00", "4000.00", "2448.00", "1552.00"], Estimate(Done(Copay2000, ccn: Plain) with { Units = 2 }, DeductibleStatus.Met, Manual).Show());

    // CMS's OPPS Pricer 2026.2 (AdjustMaximumNationalReducedCoinsurance) caps a line at the inpatient deductible times its
    // units times its discount rate. Two units of a synthetic $5,000 T procedure with a 50 percent copayment, deductible
    // met, at example 2's $776 cap: paid 5,000 x 2 x 0.75 = $7,500, coinsurance $3,750 capped at 776 x 2 x 0.75 = $1,164,
    // so Medicare pays $6,336.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void A_discounted_lines_copayment_cap_is_discounted_with_it()
    {
        var shown = Estimate(Done(Costly, ccn: Plain) with { Units = 2 }, DeductibleStatus.Met, Manual).Show();
        Assert.Equal(["7500.00", "6336.00", "1164.00"], shown[^3..]);
    }

    // Chapter 4, 50.2: the deductible goes first to the line with the largest coinsurance as a percent of its payment,
    // whatever its date or place on the claim. The 30 percent service draws the $100: 100 + 200 x 0.3 = 160, and the 20
    // percent one owes 40. Equal shares keep the order of the lines.
    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Rule", "opps.cost-sharing")]
    public void The_hospitals_deductible_goes_to_the_largest_coinsurance_share_first()
    {
        LineRequest[] lines = [Done(Service, ccn: Plain), Done(Copay300, "2", Plain) with { DateOfService = Day.AddDays(1) }, Done(Ancillary, "3", Plain)];
        var claim = Price(Request(lines).With(DeductibleStatus.NotMet), Manual, new OppsSystem()).Requested;
        Assert.Equal(["40.00", "160.00", "40.00"], lines.Select(l => claim.Estimate(l.Id).Show()[3]));
        Assert.Contains(ReasonCodes.HospitalDeductibleOrder, claim.Estimate("1").Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.DefaultDeductibleOrder, claim.Estimate("1").Facts.Labels.Codes());

        claim = Price(Request(lines[0], lines[2]).With(DeductibleStatus.NotMet), Manual, new OppsSystem()).Requested;
        Assert.Equal(["120.00", "40.00"], lines.Where(l => l.Id != "2").Select(l => claim.Estimate(l.Id).Show()[3]));

        // Equal shares of one APC go as entered, whatever their dates: with $50 left at CCN 100007, G0463 on the second day,
        // entered first, costs the patient $67.67, and G0463 on the first day $27.68 (the Pricer, 2027-01-02).
        claim = Price(Request(lines[0] with { DateOfService = Day.AddDays(1) }, lines[2]).With(DeductibleStatus.NotMet), Manual, new OppsSystem()).Requested;
        Assert.Equal(["120.00", "40.00"], lines.Where(l => l.Id != "2").Select(l => claim.Estimate(l.Id).Show()[3]));

        // CMS's OPPS Pricer 2026.2 (OrderDeductibleTable) orders equal shares by APC, here 5111 before 5521, and the hospital's
        // drugs, which another program prices, come after its services, whatever their share.
        LineRequest[] tied = [Done(Drug, ccn: Plain), Done(Service, "2", Plain), Done(Smaller, "3", Plain)];
        claim = Price(Request(tied).With(DeductibleStatus.NotMet), Manual, new OppsSystem()).Requested;
        Assert.Equal(["10.00", "40.00", "180.00"], tied.Select(l => claim.Estimate(l.Id).Show()[3]));
    }

    // CMS's OPPS Pricer 2026.2 (CalculateBloodCoinsuranceToBePaid, AdjustBloodCoinsuranceForInpatientLimit): a day's most
    // costly procedure or visit and its blood together have at most the inpatient deductible as coinsurance, $776 in the
    // manual's example, and Medicare pays the cut. Synthetic rates: four units of blood at $200 have $160 of coinsurance.
    // Beside a $1,400 procedure at 50 percent, $76 is left for them; beside a capped one, nothing; on another day, all.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    public void A_days_blood_adds_to_the_coinsurance_only_up_to_the_inpatient_deductible()
    {
        const string blood = "P9016";
        var data = Manual with
        {
            Codes = Dataset("hcpcs", Release(new CodeSet([.. Rows.Keys.Append(blood).Select(c => Code(c))], []))),
            Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate>(Rows) { [blood] = Rate("R", "9512", 200), [Smaller] = Rate("T", "5111", 1400) with { Copayment = 700 } }.ToFrozenDictionary()))),
        };
        var given = Done(blood, ccn: Plain) with { Units = 4 };

        Assert.Equal(["800.00", "800.00", "724.00", "76.00"], Claim(DeductibleStatus.Met, given, Done(Smaller, "2", Plain)).Estimate("1").Show());
        Assert.Equal(["800.00", "800.00", "800.00", "0.00"], Claim(DeductibleStatus.Met, given, Done(Copay2000, "2", Plain)).Estimate("1").Show());
        Assert.Equal(["800.00", "800.00", "640.00", "160.00"], Claim(DeductibleStatus.Met, given, Done(Copay2000, "2", Plain) with { DateOfService = Day.AddDays(1) }).Estimate("1").Show());

        // Two lines of two units: the first takes the $76 of its $80, and the second nothing.
        var two = Claim(DeductibleStatus.Met, given with { Units = 2 }, given with { Id = "3", Units = 2 }, Done(Smaller, "2", Plain));
        Assert.Equal(("76.00", "0.00", "700.00"), (two.Estimate("1").Show()[3], two.Estimate("3").Show()[3], two.Estimate("2").Show()[3]));

        // The procedure draws the $100 deductible and then owes 50 percent of $1,300: $650, which leaves the blood $126.
        Assert.Equal(["800.00", "800.00", "674.00", "126.00"], Claim(DeductibleStatus.NotMet, given, Done(Smaller, "2", Plain)).Estimate("1").Show());
        var open = Claim(DeductibleStatus.Unknown, given, Done(Smaller, "2", Plain)).Estimate("1").Amounts[AmountKind.PatientResponsibility];
        Assert.Equal((76m, 126m), (open.IfMet, open.IfNotMet));

        Encounter Claim(DeductibleStatus deductible, params LineRequest[] lines) => Price(Request(lines).With(deductible), data, new OppsSystem()).Requested!;
    }

    // Where addendum B lists only a minimum, the copayment is 20 percent (90 FR 53448, section II.I.3); an adjusted
    // copayment below it is the Inflation Reduction Act's, 10 of 100. Without a copayment, a service CMS lists as preventive
    // has no deductible either, and for any other the deductible is unknown.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    public void The_copayment_share_follows_what_the_addenda_list()
    {
        Assert.Equal(["1120.00", "1120.00", "878.08", "224.00"], Estimate(Done(Procedure), DeductibleStatus.Met).Show());
        Assert.Equal(["100.00", "100.00", "88.20", "10.00"], Estimate(Done(Lowered), DeductibleStatus.Met).Show());
        var preventive = Estimate(Done(Preventive), DeductibleStatus.NotMet);
        Assert.Equal("0.00", preventive.Show()[3]);
        Assert.Contains(ReasonCodes.PreventiveService, preventive.Facts.Labels.Codes());
        Assert.Contains(ReasonCodes.NoCostSharing, preventive.Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.NoCostSharing, Estimate(Done(Procedure), DeductibleStatus.Met).Facts.Labels.Codes());

        // The clinician's assignment changes nothing on the hospital's own claim.
        Assert.Contains(ReasonCodes.NoCostSharing, Estimate(Done(Preventive) with { Participation = Participation.NonAssigned }).Facts.Labels.Codes());
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(NoCopayment), DeductibleStatus.NotMet).Show()[3]);

        // With the code editor's files, what Medicare pays in full is what they list, and the deductible is owed on the rest.
        var listed = Estimate(Done(Preventive), DeductibleStatus.NotMet, Editing);
        Assert.Equal("0.00", listed.Show()[3]);
        Assert.Contains(ReasonCodes.NoCostSharing, listed.Facts.Labels.Codes());
        Assert.Equal("44.80", Estimate(Done(NoCopayment), DeductibleStatus.NotMet, Editing).Show()[3]);
    }

    // CMS's OPPS Pricer 2026.2 (ApcRateHistoryEntry, calculateReimbursementRate; CalculateLineReimbursement2026): Medicare
    // pays 1 - 27.21 / 136.02 = 0.799956 of a rate whose listed minimum is not 20 percent to the cent (27.20), as addendum B
    // of October 2026 lists for APC 5012, and the patient the rest: 136.02 x 0.799956 = 108.81, which leaves 27.21.
    [Theory]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    [InlineData(136.02, 27.21, "27.21")]
    [InlineData(136.02, 27.20, "27.20")]
    [InlineData(136.02, 27.19, "27.19")]
    public void The_patient_pays_the_listed_minimum_copayments_share_of_the_rate(decimal rate, decimal minimum, string patient)
    {
        var data = World with
        {
            Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate> { [Service] = Rate("S", "5012", rate) with { MinimumCopayment = minimum } }.ToFrozenDictionary()))),
        };
        Assert.Equal(("136.02", patient), (Estimate(Done(Service, ccn: Plain), DeductibleStatus.Met, data).Show()[1], Estimate(Done(Service, ccn: Plain), DeductibleStatus.Met, data).Show()[3]));
    }

    // October 2026 addendum B lists no national copayment and a minimum of $0.00 for drugs that prevent HIV, which have no
    // deductible either (chapter 18, 250.3), and for new drugs that would otherwise be packaged. The minimum is 20 percent
    // to the cent, so for a drug at $0.01 it is $0.00 too: 100 units at 20 percent are $0.20.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    public void A_minimum_copayment_of_zero_is_no_copayment()
    {
        // 600 x 7.278 = 4,366.80, less 2 percent.
        var prevention = Estimate(Done(Prevention) with { Units = 600 }, DeductibleStatus.NotMet);
        Assert.Equal(["4366.80", "4366.80", "4279.46", "0.00"], prevention.Show());
        Assert.Contains(ReasonCodes.NoCostSharing, prevention.Facts.Labels.Codes());

        // Whether the deductible applies to the other is not known without the code editor's files, which matters only while
        // some of it is left; they list the services without one, so for any other it applies.
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(NewDrug), DeductibleStatus.NotMet).Show()[3]);
        Assert.Equal("100.00", Estimate(Done(NewDrug), DeductibleStatus.NotMet, Editing).Show()[3]);
        Assert.Equal(["300.00", "300.00", "294.00", "0.00"], Estimate(Done(NewDrug), DeductibleStatus.Met).Show());
        Assert.Equal("0.20", Estimate(Done(Pennies) with { Units = 100 }, DeductibleStatus.Met).Show()[3]);

        // A comprehensive service packages it unless the code editor lists it among those it leaves out.
        Assert.Equal(ReasonCodes.NoDataForDate, Encounter(Done(Primary), Done(Prevention, "2")).Estimate("2").Show()[1]);
        Assert.Equal("0.00", Edited(Done(Primary), Done(Prevention, "2")).Estimate("2").Show()[2]);
    }

    // IOCE specification, 5.11 (payment adjustment flag 25): with PT on the claim, every service of the date paid under
    // status indicator J1 or T has no deductible and the lower coinsurance, 15 percent here: 1120 x 0.15 = 168 and, after
    // the discount, 280 x 0.15 = 42. One paid under S, and one on another date, keep theirs: 224 x 0.2 and 560 x 0.2.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    [Trait("Rule", "opps.modifiers")]
    public void A_screening_that_became_a_procedure_lowers_the_coinsurance_of_the_days_procedures()
    {
        foreach (var marked in new[] { "1", "3" })
        {
            LineRequest[] lines = [Done(Procedure), Done(Smaller, "2"), Done(Service, "3"), Done(Smaller, "4") with { DateOfService = Day.AddDays(1) }];
            lines = [.. lines.Select(l => l.Id == marked ? l with { Modifiers = ["PT"] } : l)];
            var encounter = Price(Request(lines).With(DeductibleStatus.Met), Screened(0.15m), new OppsSystem()).Requested;
            Assert.Equal(["168.00", "42.00", "44.80", "112.00"], lines.Select(l => encounter.Estimate(l.Id).Show()[3]));
            Assert.Contains(ReasonCodes.PreventiveBecameDiagnostic, encounter.Estimate("2").Facts.Labels.Codes());
            Assert.Equal(CheckStatus.Checked, Assert.Single(encounter.Estimate(marked).Checks, c => c.Rule == "opps.modifiers").Status);
        }

        Assert.Equal("168.00", Marked(Procedure, Screened(0.15m)));
        Assert.Equal("0.00", Marked(Procedure, Screened(0)));
        Assert.Equal("840.00", Marked(Primary, Screened(0.15m)));

        // The OPPS Pricer takes the lower of the two shares, and caps the copayment as any other: 1120 x 0.05, and 22400 x
        // 0.15 = 3360 at the inpatient deductible.
        Assert.Equal("56.00", Marked(Procedure, With(Rate("T", "5112", 1000) with { Copayment = 50 })));
        Assert.Equal("1736.00", Marked(Procedure, With(Rate("T", "5112", 20000))));

        string Marked(string code, Snapshot data) => Estimate(Done(code, "1", Urban, "PT"), DeductibleStatus.NotMet, data).Show()[3];

        Snapshot With(OppsRate rate) => Screened(0.15m) with { Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate>(Rows) { [Procedure] = rate }.ToFrozenDictionary()))) };

        Snapshot Screened(decimal share) => World with
        {
            Policy = new Policy([.. World.Policy.Parameters.Where(p => p.Name != "screening-became-diagnostic"), Parameter("screening-became-diagnostic", share)]),
        };
    }

    // Chapter 4, 231.2: whole blood and packed red cells may carry the blood deductible, which needs the charges for the blood.
    [Theory]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    [InlineData("P9010", true)] // Whole blood.
    [InlineData("P9016", true)] // Red blood cells.
    [InlineData("P9017", false)] // Plasma.
    public void Blood_the_deductible_may_cover_says_so(string code, bool says)
    {
        var data = World with
        {
            Codes = Dataset("hcpcs", Release(new CodeSet([Code(code)], [Code("BL")]))),
            Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate> { [code] = Rate("R", "9510", 200) }.ToFrozenDictionary()))),
        };
        Assert.Equal(says, Estimate(Done(code), data: data).Facts.Labels.Codes().Contains(ReasonCodes.BloodDeductible));
    }

    // A part of a unit is not a service, whatever its status indicator; a drug's is rounded up (chapter 4, 20.4; JW and JZ
    // FAQ, answer 11).
    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "opps.rate")]
    public void Units_are_whole()
    {
        Assert.All([Procedure, Service, Primary, Brachytherapy], c => Assert.Equal("The number of units is not valid: each unit is one service, so it must be a whole number.", Half(c)));
        Assert.Equal("The number of units is not valid: round it up to a whole unit.", Half(Drug));

        static string Half(string code) => Estimate(Done(code) with { Units = 1.5m }).Amounts[AmountKind.Allowed].Reason!.Text;
    }

    // Chapter 4, 10.1.1: with addendum B loaded for other dates only, a drug it does not list is not priced as Part B's.
    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "opps.rate")]
    public void Without_addendum_B_for_the_date_a_drug_has_no_price_from_another_system()
    {
        var data = World with
        {
            Opps = Dataset("opps", Release(new OppsRelease(Rows.Where(r => r.Key != Drug).ToFrozenDictionary()), Span("2025-01-01", "2026-01-01"))),
            Drugs = Dataset("part-b-drugs", Release(new DrugRelease(new Dictionary<string, DrugLimit> { [Drug] = new(null, 40, 0.2m, Row("drug_limit", 2)) }.ToFrozenDictionary(), FrozenDictionary<string, FileRow>.Empty))),
        };
        var estimate = Assert.Single(PricingEngine.Standard.Price(Request(Done(Drug)), data).Requested!.Lines[0].Estimates);
        Assert.Equal(("opps", ReasonCodes.NoDataForDate), (estimate.System, estimate.Amounts[AmountKind.Allowed].Reason!.Code));
    }

    // Chapter 4, 10.4: a Q1 service is packaged with S, T or V on the claim, a Q2 service with T; 200 x 0.6 x 1.2 + 80.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void Conditionally_packaged_services_are_packaged_with_the_services_that_package_them()
    {
        var encounter = Encounter(Done(Stv), Done(Service, "2"));
        Assert.Equal([ReasonCodes.NoSeparatePayment, "0.00"], encounter.Estimate("1").Show()[1..3]);
        Assert.Contains(encounter.Estimate("1").Attention, a => a.Reason.Code == ReasonCodes.NoSeparatePayment);
        Assert.Equal("224.00", encounter.Estimate("2").Show()[1]);

        Assert.Equal("0.00", Encounter(Done(TPackaged), Done(Procedure, "2")).Estimate("1").Show()[2]);
        Assert.Equal("89.60", Encounter(Done(TPackaged), Done(Service, "2")).Estimate("1").Show()[1]);
    }

    // ENG-09: the whole claim is the scope, so a T procedure two days later packages the Q1 service, and each keeps its date.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void Packaging_spans_a_claim_of_several_days_and_each_line_keeps_its_date()
    {
        var encounter = Encounter(Done(Stv), Done(Procedure, "2") with { DateOfService = Day.AddDays(2) });
        Assert.Equal("0.00", encounter.Estimate("1").Show()[2]);
        Assert.Equal("1120.00", encounter.Estimate("2").Show()[1]);
        Assert.Equal(Day.AddDays(2), encounter.Line("2").Line.DateOfService);
        Assert.Equal(Day, encounter.Line("1").Line.DateOfService);

        // Another hospital's claim packages nothing.
        encounter = Encounter(Done(Stv), Done(Procedure, "2", ccn: Plain));
        Assert.Equal("112.00", encounter.Estimate("1").Show()[1]);
        encounter = Encounter(Done(Stv, "3", ccn: Plain), Done(Stv), Done(Procedure, "2"));
        Assert.Equal(["100.00", "0.00"], [encounter.Estimate("3").Show()[1], encounter.Estimate("1").Show()[2]]);
    }

    // Chapter 4, 10.4.1: of several conditionally packaged services and nothing that packages them, the highest paid
    // is paid and the others are packaged into it: 150 x 0.6 x 1.2 + 60 = 168.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void Only_the_highest_paid_conditionally_packaged_service_is_paid()
    {
        var encounter = Encounter(Done(Stv), Done(HigherStv, "2"));
        Assert.Equal("0.00", encounter.Estimate("1").Show()[2]);
        Assert.Equal("168.00", encounter.Estimate("2").Show()[1]);
        Assert.Contains(encounter.Estimate("2").Facts.Labels, l => l.Code == ReasonCodes.ConditionallyPackagedKept);

        // Of equal rates CMS's code editor (V27.3) pays the Q1 service, whichever is entered first.
        var tied = World with { Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate>(Rows) { [TPackaged] = Rate("Q2", "5735", 150) }.ToFrozenDictionary()), Span("2026-01-01", "2028-01-01"))) };
        var even = Price(Request(Done(TPackaged), Done(HigherStv, "2")), tied, new OppsSystem()).Requested;
        Assert.Equal(["0.00", "168.00"], [even.Estimate("1").Show()[2], even.Estimate("2").Show()[1]]);
    }

    // Chapter 4, 10.2.3: the primary J1 service, ranked 1 in addendum J, is paid once at its comprehensive APC,
    // 8000 x 0.6 x 1.2 + 3200; everything else is packaged but the exclusions, here a brachytherapy source.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void A_comprehensive_service_packages_the_claim_but_the_exclusions()
    {
        var encounter = Encounter(Done(Primary), Done(Ranked, "2"), Done(Service, "3"), Done(Drug, "4"), Done(Brachytherapy, "5"));
        Assert.Equal("0.00", encounter.Estimate("1").Show()[2]);
        Assert.Equal("8960.00", encounter.Estimate("2").Show()[1]);
        Assert.Contains(encounter.Estimate("2").Facts.Labels, l => l.Code == ReasonCodes.PaidThroughApc);
        Assert.Equal("0.00", encounter.Estimate("3").Show()[2]);
        Assert.Equal("0.00", encounter.Estimate("4").Show()[2]);
        Assert.Equal("50.00", encounter.Estimate("5").Show()[1]);
        Assert.Equal(CheckStatus.PartiallyChecked, Assert.Single(encounter.Estimate("2").Checks, c => c.Rule == "opps.packaging").Status);

        // Two units of the primary service are paid once.
        Assert.Equal("8960.00", Encounter(Done(Ranked) with { Units = 2 }).Estimate().Show()[1]);
    }

    // From 2027 the ranks are in a workbook read only under the CPT license (CPT-09): without it, that is what is missing.
    [Fact]
    [Trait("Req", "CPT-09")]
    [Trait("Rule", "opps.packaging")]
    public void Without_the_license_the_ranks_need_two_comprehensive_services_say_so()
    {
        var rule = Release(World.OppsRule.Releases[0].Data with { Ranks = FrozenDictionary<string, OppsRank>.Empty });
        var world = World with { OppsRule = Dataset("opps-rule", rule) };
        var lines = Request(Done(Primary), Done(Ranked, "2"));
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Price(lines, world, new OppsSystem()).Requested!.Estimate("1").Show()[1]);
        var unlicensed = world with { WithoutLevelOne = new HashSet<Guid> { world.OppsRule.Releases[0].Release } };
        Assert.Equal(ReasonCodes.SourceAuthorizationMissing, Price(lines, unlicensed, new OppsSystem()).Requested!.Estimate("1").Show()[1]);
    }

    // A complexity adjustment: the primary service with an add-on code addendum J pairs it with is paid at the next APC,
    // 12000 x 0.6 x 1.2 + 4800; a service without a copayment, which may be one a comprehensive APC leaves out, is withheld
    // without the code editor's files.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void A_complexity_adjustment_promotes_the_primary_service()
    {
        var encounter = Encounter(Done(Ranked), Done(AddOn, "2"), Done(Preventive, "3"));
        Assert.Equal("13440.00", encounter.Estimate("1").Show()[1]);
        Assert.Equal(ReasonCodes.NoDataForDate, encounter.Estimate("3").Show()[1]);
        Assert.Equal("44.80", encounter.Estimate("3").Show()[0]);
    }

    // 90 FR 53448, section II.A.2.b(1): no T procedure, 8 or more hours of observation and a visit the same day or the
    // day before give comprehensive APC 8011, paid on the visit: 2672.15 x 0.6 x 1.2 + 1068.86 = 2992.81.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void Observation_with_a_visit_is_paid_through_apc_8011()
    {
        var hours = Done(Observation, "1") with { Units = 8 };
        var encounter = Encounter(hours, Done(Visit, "2") with { DateOfService = Day.AddDays(-1) });
        Assert.Equal("2992.81", encounter.Estimate("2").Show()[1]);

        // With a T procedure, or fewer than 8 hours, the visit is paid as itself: 136.02 x 0.6 x 1.2 + 54.408.
        Assert.Equal("152.34", Encounter(hours, Done(Visit, "2"), Done(Procedure, "3")).Estimate("2").Show()[1]);
        Assert.Equal("152.34", Encounter(hours with { Units = 7 }, Done(Visit, "2")).Estimate("2").Show()[1]);

        // A direct admission counts only on the day of observation.
        Assert.Equal("2992.81", Encounter(hours, Done(Admission, "2")).Estimate("2").Show()[1]);
    }

    // Chapter 4, 290.5.2: a direct referral for observation is paid only with observation on its date and no service with
    // status indicator T or V, or critical care, that day; otherwise it is status indicator N, packaged. Paid as itself:
    // 608.43 x 0.6 x 1.2 + 243.372 = 681.44.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void A_direct_referral_for_observation_is_paid_only_with_observation_that_day()
    {
        var hours = Done(Observation, "1") with { Units = 2 };
        Assert.Equal("681.44", Encounter(hours, Done(Admission, "2")).Estimate("2").Show()[1]);
        Assert.Equal("0.00", Encounter(Done(Admission, "2")).Estimate("2").Show()[2]);
        Assert.Equal("0.00", Encounter(hours with { DateOfService = Day.AddDays(1) }, Done(Admission, "2")).Estimate("2").Show()[2]);
        Assert.Equal("0.00", Encounter(hours, Done(Admission, "2"), Done(Procedure, "3")).Estimate("2").Show()[2]);

        // Another visit that day is status indicator V when not paid through APC 8011 (IOCE specification, 5.6.4 part 1, item 6);
        // one the day before does not count, and a second referral is packaged.
        var encounter = Encounter(hours, Done(Admission, "2"), Done(Visit, "3"));
        Assert.Equal(["0.00", "152.34"], [encounter.Estimate("2").Show()[2], encounter.Estimate("3").Show()[1]]);
        Assert.Equal("681.44", Encounter(hours, Done(Admission, "2"), Done(Visit, "3") with { DateOfService = Day.AddDays(-1) }).Estimate("2").Show()[1]);
        encounter = Encounter(hours, Done(Admission, "2"), Done(Admission, "3"));
        Assert.Equal(["681.44", "0.00"], [encounter.Estimate("2").Show()[1], encounter.Estimate("3").Show()[2]]);

        // Without addendum A, the other visit's status indicator is not known.
        var noApcs = World with { OppsApc = Dataset<FrozenDictionary<string, OppsApc>>("opps-apc") };
        Assert.Equal(ReasonCodes.NoDataForDate, Price(Request(hours, Done(Admission, "2"), Done(Visit, "3")), noApcs, new OppsSystem()).Requested.Estimate("2").Show()[1]);
        Assert.Equal("681.44", Price(Request(hours, Done(Admission, "2")), noApcs, new OppsSystem()).Requested.Estimate("2").Show()[1]);
    }

    // IOCE specification, 5.6.4 part 1, item 7: a visit not paid through APC 8011 takes its standard APC and status indicator, V,
    // which packages a Q1 service on the claim (5.4.1). A referral packaged itself packages nothing.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void A_visit_packages_a_conditionally_packaged_service()
    {
        var encounter = Encounter(Done(Visit), Done(Stv, "2"), Done(TPackaged, "3"));
        Assert.Equal(["152.34", "89.60"], [encounter.Estimate("1").Show()[1], encounter.Estimate("3").Show()[1]]);
        Assert.Equal("0.00", encounter.Estimate("2").Show()[2]);

        var hours = Done(Observation, "1") with { Units = 2 };
        Assert.Equal("0.00", Encounter(hours, Done(Admission, "2"), Done(Stv, "3")).Estimate("3").Show()[2]);
        Assert.Equal("112.00", Encounter(Done(Admission, "2"), Done(Stv, "3")).Estimate("3").Show()[1]);

        var noApcs = World with { OppsApc = Dataset<FrozenDictionary<string, OppsApc>>("opps-apc") };
        Assert.Equal(ReasonCodes.NoDataForDate, Price(Request(Done(Visit), Done(Stv, "2")), noApcs, new OppsSystem()).Requested.Estimate("2").Show()[1]);
    }

    // IOCE specification, 5.6.4 part 1, item 3, and edit 51: all the hours are on one line, and CMS returns a claim with more. The
    // estimate says so where it matters; with fewer than 8 hours in all, or a T procedure, APC 8011 is not at stake.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void Observation_hours_on_two_lines_are_not_added_up()
    {
        LineRequest[] hours = [Done(Observation, "1") with { Units = 5 }, Done(Observation, "2") with { Units = 4, DateOfService = Day.AddDays(1) }];
        Assert.Equal(ReasonCodes.ObservationLines, Encounter([.. hours, Done(Visit, "3")]).Estimate("3").Show()[1]);

        Assert.Equal("152.34", Encounter(hours[0], hours[1] with { Units = 2 }, Done(Visit, "3")).Estimate("3").Show()[1]);
        Assert.Equal("152.34", Encounter([.. hours, Done(Visit, "3"), Done(Procedure, "4")]).Estimate("3").Show()[1]);
    }

    // 90 FR 53448, section II.A.2.c(2): more than one imaging procedure of a family on one date is one payment at the
    // composite APC, with contrast if any was: 700 x 0.6 x 1.2 + 280 and 900 x 0.6 x 1.2 + 360.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void Imaging_of_one_family_on_one_date_is_paid_through_a_composite_apc()
    {
        var encounter = Encounter(Done(Angiography), Done(OtherAngiography, "2"));
        Assert.Equal("784.00", encounter.Estimate("1").Show()[1]);
        Assert.Equal("0.00", encounter.Estimate("2").Show()[2]);

        // The code editor pays it on the first line entered, whichever that is.
        encounter = Encounter(Done(Angiography), Done(WithContrast, "2"));
        Assert.Equal(["1008.00", "0.00"], [encounter.Estimate("1").Show()[1], encounter.Estimate("2").Show()[2]]);

        Assert.Equal("784.00", Encounter(Done(Angiography) with { Units = 2 }).Estimate().Show()[1]);
        Assert.Equal("448.00", Encounter(Done(Angiography), Done(OtherAngiography, "2") with { DateOfService = Day.AddDays(1) }).Estimate().Show()[1]);

        // A composite packages the claim's conditionally packaged services (10.4.1).
        Assert.Equal("0.00", Encounter(Done(Stv, "3"), Done(Angiography), Done(OtherAngiography, "2")).Estimate("3").Show()[2]);
    }

    // Section II.A.2.c(1): mental health services on one date whose rates add up to more than APC 5864's, here
    // 2 x 120 + 2 x 100 > 418.45, are paid at composite APC 8010: 418.45 x 0.6 x 1.2 + 167.38.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void Mental_health_services_above_the_daily_cap_are_paid_through_apc_8010()
    {
        var encounter = Encounter(Done(Therapy) with { Units = 2 }, Done(OtherTherapy, "2") with { Units = 2 });
        Assert.Equal("468.66", encounter.Estimate("1").Show()[1]);
        Assert.Equal("0.00", encounter.Estimate("2").Show()[2]);
        Assert.Equal("134.40", Encounter(Done(Therapy), Done(OtherTherapy, "2")).Estimate("1").Show()[1]);
    }

    // CMS's code editor V27.3 and OPPS Pricer 2026.2, run on 2027-01-02: training and education for mental health, always
    // packaged, carries the day's composite payment when it is entered first, once whatever its units (G0177, then five units
    // of G0451, at CCN 100007: $425.61 and nothing), and nothing when it is not or when there is no composite.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void Training_entered_first_carries_the_mental_health_composite()
    {
        var first = Encounter(Done(Training) with { Units = 2 }, Done(Therapy, "2") with { Units = 4 });
        Assert.Equal(["468.66", "0.00"], Paid(first));
        Assert.Equal("468.66", first.Estimate("1").Show()[0]);
        Assert.Contains(ReasonCodes.PaidThroughApc, first.Estimate("1").Facts.Labels.Codes());
        Assert.Equal(["468.66", "0.00"], Paid(Encounter(Done(Therapy) with { Units = 4 }, Done(Training, "2"))));
        Assert.Equal(["0.00", "134.40"], Paid(Encounter(Done(Training), Done(Therapy, "2"))));
        Assert.Equal(["0.00", "468.66"], Paid(Encounter(Done(Training) with { DateOfService = Day.AddDays(1) }, Done(Therapy, "2") with { Units = 4 })));
    }

    // Chapter 4, 10.5: T procedures on one date, the highest in full and the others at 50 percent: 560 x 0.5; units count.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void Other_t_procedures_on_the_date_are_paid_at_half()
    {
        var encounter = Encounter(Done(Smaller), Done(Procedure, "2"));
        Assert.Equal("280.00", encounter.Estimate("1").Show()[1]);
        Assert.Equal("1120.00", encounter.Estimate("2").Show()[1]);
        Assert.Equal("560.00", Encounter(Done(Smaller), Done(Procedure, "2") with { DateOfService = Day.AddDays(1) }).Estimate("1").Show()[1]);
        Assert.Equal("1680.00", Encounter(Done(Procedure) with { Units = 2 }).Estimate().Show()[1]);
    }

    // IOCE specification v27.3, 5.4.1: a service with status indicator Q1 or Q2 paid on its own is paid for one unit
    // (payment adjustment flag 11): 100 x 1.12, and of two, the higher, 150 x 1.12. A composite candidate paid on its own
    // takes its APC's status indicator, here T, so it is ranked with the day's procedures, 400 x 1.12 x 0.5, and packages a
    // Q1 service; without addendum A, which gives it, neither is priced. A Q1 service alone needs no APC's indicator.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void A_conditionally_packaged_service_paid_on_its_own_is_paid_as_its_apc()
    {
        Assert.Equal("112.00", Encounter(Done(Stv) with { Units = 3 }).Estimate().Show()[1]);
        Assert.Equal("168.00", Encounter(Done(Stv) with { Units = 2 }, Done(HigherStv, "2") with { Units = 2 }).Estimate("2").Show()[1]);
        Assert.Equal("89.60", Encounter(Done(TPackaged) with { Units = 2 }, Done(Service, "2")).Estimate("1").Show()[1]);
        Assert.Equal("448.00", Encounter(Done(Service) with { Units = 2 }).Estimate().Show()[1]);

        var standard = World with
        {
            OppsApc = Dataset("opps-apc", Release(AllGroups().Select(g => g.Key is "5572" or "5735" or "5822" ? KeyValuePair.Create(g.Key, g.Value with { Indicator = "T" }) : g).ToFrozenDictionary())),
        };
        var ranked = Price(Request(Done(Angiography), Done(Procedure, "2")), standard, new OppsSystem()).Requested;
        Assert.Equal(["224.00", "1120.00"], [ranked.Estimate("1").Show()[1], ranked.Estimate("2").Show()[1]]);
        var alone = standard with { OppsRule = Dataset("opps-rule", Release(World.OppsRule.Releases[0].Data with { Composites = FrozenDictionary<string, OppsComposite>.Empty })) };
        Assert.Equal(ReasonCodes.InputInvalid, Price(Request(Done(Angiography) with { Units = 1.5m }), alone, new OppsSystem()).Requested.Estimate().Show()[0]);
        Assert.Equal("0.00", Price(Request(Done(Angiography), Done(Stv, "2")), standard, new OppsSystem()).Requested.Estimate("2").Show()[2]);
        Assert.Equal("112.00", Encounter(Done(Angiography), Done(Stv, "2")).Estimate("2").Show()[1]);

        // Paid for one unit, a Q2 service under a T APC is not discounted across its units: 80 x 1.12.
        Assert.Equal("89.60", Price(Request(Done(TPackaged) with { Units = 2 }, Done(Service, "2")), standard, new OppsSystem()).Requested.Estimate("1").Show()[1]);

        // On a conditional bilateral code with the bilateral modifier, it is paid for both sides: 448 x (1 + 0.5).
        var edited = Editing with { OppsApc = alone.OppsApc, OppsRule = alone.OppsRule };
        Assert.Equal("672.00", Price(Request(Done(Angiography, modifiers: Bilaterally)), edited, new OppsSystem()).Requested.Estimate().Show()[1]);

        // Without its APC's indicator, the day's procedures wait for it; so they do for one the claim withholds, here a
        // mental health service whose composite cannot be decided without APC 5864's rate.
        var unlisted = alone with { OppsApc = Dataset("opps-apc", Release(AllGroups().Where(g => g.Key != "5572").ToFrozenDictionary())) };
        var waiting = Price(Request(Done(Angiography), Done(Procedure, "2")), unlisted, new OppsSystem()).Requested;
        Assert.Equal([ReasonCodes.NotImplementedInRelease, ReasonCodes.LinkedLineUnavailable], [waiting.Estimate("1").Show()[1], waiting.Estimate("2").Show()[1]]);
        var uncapped = standard with { OppsApc = Dataset("opps-apc", Release(standard.OppsApc.Releases[0].Data.Where(g => g.Key != "5864").ToFrozenDictionary())) };
        Assert.Equal(ReasonCodes.LinkedLineUnavailable, Price(Request(Done(Therapy), Done(Procedure, "2")), uncapped, new OppsSystem()).Requested.Estimate("2").Show()[1]);

        var unloaded = World with { OppsApc = Dataset<FrozenDictionary<string, OppsApc>>("opps-apc") };
        var unknown = Price(Request(Done(Angiography), Done(Stv, "2")), unloaded, new OppsSystem()).Requested;
        Assert.Equal(ReasonCodes.NoDataForDate, unknown.Estimate("2").Show()[1]);
        Assert.Equal("112.00", Price(Request(Done(Stv)), unloaded, new OppsSystem()).Requested.Estimate().Show()[1]);

        // One unit is one service under the copayment cap (chapter 4, 30.2): 11200 x 0.5 is capped once, whatever the units.
        var dear = World with { Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate>(Rows) { [Stv] = Rate("Q1", "5733", 10000) with { Copayment = 5000 } }.ToFrozenDictionary()), Span("2026-01-01", "2028-01-01"))) };
        Assert.Equal(Price(Request(Done(Stv)), dear, new OppsSystem()).Requested.Estimate().Show()[3], Price(Request(Done(Stv) with { Units = 3 }), dear, new OppsSystem()).Requested.Estimate().Show()[3]);
    }

    // IOCE specification v27.3, the tables in 5.3.1 and 5.3.2: the bilateral modifier on a conditional or independent bilateral
    // code pays the highest T procedure at (1 + D) / U (formula 4), another T procedure at 2D / U (formula 9) and an S or
    // V service at 2 (formula 8); on an inherently bilateral code it changes nothing (formula 2). D is 0.5.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void The_bilateral_modifier_pays_by_the_code_editors_bilateral_kind()
    {
        Assert.Equal("1680.00", Edited(Done(Procedure, modifiers: Bilaterally)).Estimate().Show()[1]);

        var both = Edited(Done(Procedure, modifiers: Bilaterally), Done(Smaller, "2", modifiers: Bilaterally));
        Assert.Equal(["1680.00", "560.00"], [both.Estimate("1").Show()[1], both.Estimate("2").Show()[1]]);
        Assert.Equal("280.00", Edited(Done(Procedure, modifiers: Bilaterally), Done(Smaller, "2")).Estimate("2").Show()[1]);

        Assert.Equal("448.00", Edited(Done(Service, modifiers: Bilaterally)).Estimate().Show()[1]);
        Assert.Equal(Edited(Done(Costly)).Estimate().Show()[1], Edited(Done(Costly, modifiers: Bilaterally)).Estimate().Show()[1]);

        // 5.4.1: on a conditionally packaged service paid on its own, the modifier is ignored: 100 x 1.12.
        Assert.Equal("112.00", Edited(Done(Stv, modifiers: Bilaterally)).Estimate().Show()[1]);
    }

    // IOCE specification v27.3, 5.3.1 and edits 37 and 74: CMS returns a claim with a discontinued procedure billed for
    // more than one unit or with the bilateral modifier on a conditional or independent bilateral code, or with that
    // modifier and more than one unit. On an inherently bilateral code the bilateral modifier changes nothing: T / U.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void The_code_editor_returns_a_discontinued_or_bilateral_procedure_billed_inconsistently()
    {
        Assert.Equal(ReasonCodes.InputInvalid, Edited(Done(Procedure, modifiers: BeforeAnesthesia) with { Units = 2 }).Estimate().Show()[0]);
        Assert.Equal(ReasonCodes.InputInvalid, Edited(Done(Service, modifiers: Reduced) with { Units = 2 }).Estimate().Show()[0]);
        Assert.Equal(ReasonCodes.ModifiersConflict, Edited(Done(Procedure, modifiers: [Bilaterally, BeforeAnesthesia])).Estimate().Show()[0]);
        Assert.Equal(ReasonCodes.ModifiersConflict, Edited(Done(NewTechnology, modifiers: [Bilaterally, BeforeAnesthesia])).Estimate().Show()[1]);
        Assert.Equal(ReasonCodes.InputInvalid, Edited(Done(Smaller, modifiers: Bilaterally) with { Units = 2 }).Estimate().Show()[0]);
        Assert.Equal("2800.00", Edited(Done(Costly, modifiers: [Bilaterally, BeforeAnesthesia])).Estimate().Show()[1]);

        // The edit is on the claim as billed, so a packaged line is returned too, and a supplied rate cannot stand in.
        Assert.Equal(ReasonCodes.InputInvalid, Edited(Done(Stv, modifiers: Bilaterally) with { Units = 2 }, Done(Service, "2")).Estimate("1").Show()[0]);
    }

    // IOCE specification v27.3, 5.3.1 and edit 17: the same inherently bilateral code more than once on a date, by lines
    // or units, rejects every such line unless each repeat carries a repeat procedure modifier; for a visit (status
    // indicator V), condition code G0, which Breaking B does not take, lifts the edit. A repeat is not discounted:
    // 5000 x 1.12 each.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.coding-edits")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void The_code_editor_rejects_an_inherently_bilateral_procedure_billed_twice_without_a_repeat_modifier()
    {
        var twice = Edited(Done(Costly), Done(Costly, "2"));
        Assert.Equal([ReasonCodes.LinesConflict, ReasonCodes.LinesConflict], [twice.Estimate("1").Show()[0], twice.Estimate("2").Show()[0]]);
        Assert.Equal(ReasonCodes.InputInvalid, Edited(Done(Costly) with { Units = 2 }).Estimate().Show()[0]);
        Assert.Equal("5600.00", Edited(Done(Costly), Done(Costly, "2") with { DateOfService = Day.AddDays(1) }).Estimate("2").Show()[1]);

        var repeated = Edited(Done(Costly), Done(Costly, "2", modifiers: Repeated), Done(Costly, "3", modifiers: RepeatedByAnother));
        Assert.Equal(["5600.00", "5600.00", "5600.00"], [repeated.Estimate("1").Show()[1], repeated.Estimate("2").Show()[1], repeated.Estimate("3").Show()[1]]);
        Assert.Equal("11200.00", Edited(Done(Costly, modifiers: Repeated) with { Units = 2 }).Estimate().Show()[1]);
        Assert.Equal(ReasonCodes.LinesConflict, Edited(Done(Costly, modifiers: Repeated), Done(Costly, "2")).Estimate("1").Show()[0]);

        // Until an Admin confirms the repeat procedure modifiers, one the editor exempts from the discount could be either.
        var unconfirmed = Editing with { PaymentModifiers = Editing.PaymentModifiers.Where(p => !p.Key.StartsWith("repeat", StringComparison.Ordinal)).ToDictionary() };
        Assert.Equal(ReasonCodes.ModifierRuleUnconfirmed, Price(Request(Done(Costly), Done(Costly, "2", modifiers: Repeated)), unconfirmed, new OppsSystem()).Requested.Estimate("1").Show()[0]);

        Assert.Equal(ReasonCodes.NotImplementedInRelease, Edited(Done(Clinic), Done(Clinic, "2")).Estimate("1").Show()[0]);
        Assert.Equal("112.00", Edited(Done(Clinic)).Estimate().Show()[1]);

        // Without the editor's files, the edit is not made, and the check says so.
        var unloaded = Price(Request(Done(Costly) with { Units = 2 }), Editing with { CodeEditor = Dataset<CodeEditorData>("ioce") }, new OppsSystem()).Requested.Estimate();
        var edits = Assert.Single(unloaded.Checks, c => c.Rule == "opps.coding-edits");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.NotImplementedInRelease), (edits.Status, Assert.Single(edits.Reasons).Code));
        Assert.Equal(CheckStatus.Checked, Assert.Single(Edited(Done(Costly, modifiers: Repeated) with { Units = 2 }).Estimate().Checks, c => c.Rule == "opps.coding-edits").Status);
        Assert.DoesNotContain(Edited(Done(Costly)).Estimate().Checks, c => c.Rule == "opps.coding-edits");
    }

    // IOCE specification v27.3, 5.5: a procedure discontinued before anesthesia or reduced is no composite candidate, so
    // it is paid at its own APC at the terminated share, 400 x 1.12 x 0.5, and the other at its own, 300 x 1.12; mental
    // health services left below APC 5864's rate, 4 x 100 < 418.45, are paid as themselves, 4 x 100 x 1.12. 5.5.5 C: a
    // conditional bilateral imaging procedure with the bilateral modifier counts as two units, so it alone is paid
    // through composite APC 8007, 700 x 1.12; without the editor's files, whether it does is not known.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void A_composite_counts_the_code_editors_bilateral_units_and_leaves_out_discontinued_procedures()
    {
        var imaging = Edited(Done(Angiography, modifiers: BeforeAnesthesia), Done(OtherAngiography, "2"));
        Assert.Equal(["224.00", "336.00"], [imaging.Estimate("1").Show()[1], imaging.Estimate("2").Show()[1]]);
        var mental = Edited(Done(Therapy, modifiers: Reduced), Done(OtherTherapy, "2") with { Units = 4 });
        Assert.Equal(["67.20", "448.00"], [mental.Estimate("1").Show()[1], mental.Estimate("2").Show()[1]]);

        Assert.Equal("784.00", Edited(Done(Angiography, modifiers: Bilaterally)).Estimate().Show()[1]);
        var unloaded = Editing with { CodeEditor = Dataset<CodeEditorData>("ioce") };
        Assert.Equal(ReasonCodes.NoDataForDate, Price(Request(Done(Angiography, modifiers: Bilaterally)), unloaded, new OppsSystem()).Requested.Estimate().Show()[1]);
        Assert.Equal("784.00", Price(Request(Done(Angiography, modifiers: Bilaterally), Done(OtherAngiography, "2")), unloaded, new OppsSystem()).Requested.Estimate("1").Show()[1]);
    }

    // IOCE specification v27.3, 5.6.3 C and E: a discontinued comprehensive procedure leaves the claim without a complexity
    // adjustment, and one discontinued before anesthesia is paid at the terminated share of its APC, 8000 x 1.12 x 0.5;
    // the bilateral modifier on the primary service pairs it with itself as a second unit does, 12000 x 1.12. A service
    // paid through comprehensive observation is not discounted for it, which the specification does not describe.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void A_comprehensive_service_follows_the_code_editors_modifier_rules()
    {
        Assert.Equal("4480.00", Edited(Done(Ranked, modifiers: BeforeAnesthesia), Done(AddOn, "2")).Estimate("1").Show()[1]);
        Assert.Equal("8960.00", Edited(Done(Ranked, modifiers: AfterAnesthesia), Done(AddOn, "2")).Estimate("1").Show()[1]);
        Assert.Equal("8960.00", Edited(Done(Ranked), Done(AddOn, "2"), Done(Primary, "3", modifiers: AfterAnesthesia)).Estimate("1").Show()[1]);
        Assert.Equal("13440.00", Edited(Done(Ranked), Done(AddOn, "2")).Estimate("1").Show()[1]);

        var rule = Editing.OppsRule.Releases[0].Data;
        var paired = Editing with
        {
            OppsRule = Dataset("opps-rule", Release(rule with { Complexity = new Dictionary<(string, string), OppsComplexity>(rule.Complexity) { [(Ranked, Ranked)] = new("5194", Row("opps_complexity", 3)) }.ToFrozenDictionary() })),
        };
        Assert.Equal("13440.00", Price(Request(Done(Ranked, modifiers: Bilaterally)), paired, new OppsSystem()).Requested.Estimate().Show()[1]);
        Assert.Equal("8960.00", Price(Request(Done(Ranked)), paired, new OppsSystem()).Requested.Estimate().Show()[1]);

        var hours = Done(Observation, "1") with { Units = 8 };
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Edited(hours, Done(Visit, "2", modifiers: BeforeAnesthesia)).Estimate("2").Show()[1]);
    }

    // IOCE specification v27.3, 5.3 and 5.4.1: the discount ignores lines the code editor rejects, so a T procedure is not
    // ranked below them, while its V27.3, run on 2027-01-02, still packages a Q2 service with them (C9733 beside one
    // rejected on two lines, or for two units: nothing is paid). A Q2 service paid on its own takes its APC's status
    // indicator: a comprehensive one packages the claim, 6000 x 1.12.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void The_discount_ignores_rejected_lines_and_a_q2_service_can_make_the_claim_comprehensive()
    {
        Assert.Equal("0.00", Paid(Edited(Done(Costly), Done(Costly, "2"), Done(TPackaged, "3")))[2]);
        Assert.Equal("0.00", Paid(Edited(Done(Costly) with { Units = 2 }, Done(TPackaged, "3")))[1]);
        Assert.Equal("1120.00", Edited(Done(Costly), Done(Costly, "2"), Done(Procedure, "3")).Estimate("3").Show()[1]);

        var claim = Edited(Done(ConditionalProcedure), Done(Service, "2"));
        Assert.Equal(["6720.00", "0.00"], [claim.Estimate("1").Show()[1], claim.Estimate("2").Show()[2]]);
        Assert.Equal("89.60", Encounter(Done(TPackaged), Done(Service, "2")).Estimate("1").Show()[1]);

        // Beside a T procedure it is packaged itself, so nothing else is.
        claim = Edited(Done(ConditionalProcedure), Done(Service, "2"), Done(Procedure, "3"));
        Assert.Equal(["0.00", "224.00", "1120.00"], Paid(claim));
    }

    // IOCE specification v27.3, 5.3: a procedure discontinued before anesthesia, or with reduced services, is paid at T / U
    // (formula 3), T being 0.5, whatever its rank; ranking takes the terminated share first. Chapter 4, 20.6.4: one
    // discontinued after anesthesia is paid in full.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void A_discontinued_procedure_is_paid_at_the_terminated_share_and_ranked_at_it()
    {
        Assert.Equal("560.00", Edited(Done(Procedure, modifiers: BeforeAnesthesia)).Estimate().Show()[1]);
        Assert.Equal("560.00", Edited(Done(Procedure, modifiers: Reduced)).Estimate().Show()[1]);
        Assert.Equal("1120.00", Edited(Done(Procedure, modifiers: AfterAnesthesia)).Estimate().Show()[1]);

        // 1000 x 0.5 ranks below 600, so the 600 procedure is paid in full: 600 x (0.6 x 1.2 + 0.4) = 672.
        var dearer = Price(Request(Done(Procedure, modifiers: BeforeAnesthesia), Done(Smaller, "2")), Editing with
        {
            Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate>(Rows) { [Smaller] = Rate("T", "5111", 600) }.ToFrozenDictionary()), Span("2026-01-01", "2028-01-01"))),
        }, new OppsSystem()).Requested!;
        Assert.Equal(["560.00", "672.00"], [dearer.Estimate("1").Show()[1], dearer.Estimate("2").Show()[1]]);

        // Ranked first, it still takes only its own share, and the other procedure is discounted.
        var first = Edited(Done(Costly, modifiers: BeforeAnesthesia), Done(Procedure, "2"));
        Assert.Equal(["2800.00", "560.00"], [first.Estimate("1").Show()[1], first.Estimate("2").Show()[1]]);

        // 5.3.2: a discontinued service with another status indicator is paid at the terminated share too: 200 x 1.12 x 0.5.
        Assert.Equal("112.00", Edited(Done(Service, modifiers: BeforeAnesthesia)).Estimate().Show()[1]);

        // Repeated but discontinued, it still takes the terminated share.
        Assert.Equal("560.00", Edited(Done(Procedure, modifiers: [Repeated, BeforeAnesthesia])).Estimate().Show()[1]);
    }

    // IOCE specification v27.3, 5.3.1: a modifier the code editor flags as not discounted, such as a repeat procedure's,
    // keeps the line out of the ranking, so it is paid in full; without the editor's files the modifier is not read.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void A_line_the_code_editor_does_not_discount_is_paid_in_full()
    {
        var repeated = Edited(Done(Procedure), Done(Smaller, "2", modifiers: Repeated));
        Assert.Equal(["1120.00", "560.00"], [repeated.Estimate("1").Show()[1], repeated.Estimate("2").Show()[1]]);
        var exempt = Edited(Done(Procedure), Done(Smaller, "2", modifiers: Exempt));
        Assert.Equal(["1120.00", "560.00"], [exempt.Estimate("1").Show()[1], exempt.Estimate("2").Show()[1]]);

        // A repeat procedure modifier an Admin confirmed is read without the files; another the editor exempts is not.
        var unloaded = Editing with { CodeEditor = Dataset<CodeEditorData>("ioce") };
        Assert.Equal("560.00", Price(Request(Done(Procedure), Done(Smaller, "2", modifiers: Repeated)), unloaded, new OppsSystem()).Requested.Estimate("2").Show()[1]);
        Assert.Equal(ReasonCodes.NoDataForDate, Price(Request(Done(Procedure), Done(Smaller, "2", modifiers: Exempt)), unloaded, new OppsSystem()).Requested.Estimate("2").Show()[0]);
        var filtered = Editing with { CodeEditor = Dataset("ioce", Release(Editor with { Modifiers = FrozenDictionary<string, EditorModifier[]>.Empty, Filtered = true })) };
        Assert.Equal(ReasonCodes.LevelOneRowsFiltered, Price(Request(Done(Smaller, modifiers: Exempt)), filtered, new OppsSystem()).Requested.Estimate().Show()[0]);
        Assert.Equal(ReasonCodes.ModifierRuleUnconfirmed, Edited(Done(Procedure, modifiers: Unread)).Estimate().Show()[0]);

        // The specification gives no formula for both sides of a repeat procedure, which is not discounted.
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Edited(Done(Procedure, modifiers: [Repeated, Bilaterally])).Estimate().Show()[1]);

        // Of two procedures with the same rate, the first entered is paid in full.
        var tie = Edited(Done(Procedure), Done(Procedure, "2"));
        Assert.Equal(["1120.00", "560.00"], [tie.Estimate("1").Show()[1], tie.Estimate("2").Show()[1]]);
    }

    // The bilateral kind and the device-intensive flag come from the code editor's version for the date of service; a line
    // that needs them has no estimate without it, and a discontinued device-intensive procedure needs an offset not loaded.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void A_line_the_code_editor_decides_needs_its_files()
    {
        var unloaded = Editing with { CodeEditor = Dataset<CodeEditorData>("ioce") };
        Assert.Equal(ReasonCodes.NoDataForDate, Price(Request(Done(Procedure, modifiers: Bilaterally)), unloaded, new OppsSystem()).Requested.Estimate().Show()[1]);
        var held = Price(Request(Done(Procedure, modifiers: Bilaterally)), unloaded with { Held = new Dictionary<string, DateOnly> { ["ioce"] = On("2026-07-01") } }, new OppsSystem()).Requested.Estimate();
        Assert.Equal(ReasonCodes.SourceHeld, held.Show()[1]);
        Assert.Equal("280.00", Price(Request(Done(Procedure), Done(Smaller, "2")), unloaded, new OppsSystem()).Requested.Estimate("2").Show()[1]);

        // The day's other procedures are ranked with the one that lacks its files, so they wait for it.
        var waiting = Price(Request(Done(Procedure), Done(Smaller, "2", modifiers: Bilaterally)), unloaded, new OppsSystem()).Requested;
        Assert.Equal([ReasonCodes.LinkedLineUnavailable, ReasonCodes.NoDataForDate], [waiting.Estimate("1").Show()[1], waiting.Estimate("2").Show()[1]]);
        var device = Edited(Done(Procedure), Done(NewTechnology, "2", modifiers: BeforeAnesthesia));
        Assert.Equal([ReasonCodes.LinkedLineUnavailable, ReasonCodes.NotImplementedInRelease], [device.Estimate("1").Show()[1], device.Estimate("2").Show()[1]]);
        Assert.Equal("1120.00", Edited(Done(Procedure), Done(NewTechnology, "2", modifiers: BeforeAnesthesia) with { DateOfService = Day.AddDays(1) }).Estimate("1").Show()[1]);

        Assert.Equal(ReasonCodes.NoDataForDate, Edited(Done(Procedure, modifiers: Bilaterally) with { DateOfService = On("2026-10-05") }).Estimate().Show()[1]);
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Edited(Done(NewTechnology, modifiers: BeforeAnesthesia)).Estimate().Show()[1]);
        Assert.Equal(ReasonCodes.NoDataForDate, Price(Request(Done(Procedure, modifiers: BeforeAnesthesia)), Editing with { Policy = World.Policy }, new OppsSystem()).Requested.Estimate().Show()[1]);

        var filtered = Editing with
        {
            Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate>(Rows) { [LevelOne] = Rate("T", "5112", 1000) }.ToFrozenDictionary()), Span("2026-01-01", "2028-01-01"))),
            CodeEditor = Dataset("ioce", Release(Editor with { Filtered = true })),
        };
        Assert.Equal(ReasonCodes.LevelOneRowsFiltered, Price(Request(Done(LevelOne, modifiers: Bilaterally)), filtered, new OppsSystem()).Requested.Estimate().Show()[1]);
    }

    // IOCE specification v27.3, 4.1: the modifiers that can bypass a code pair edit, which change neither the rate nor the
    // discount: 1000 x 1.12 in full, 500 x 1.12 x 0.5 for the second procedure. One in no list leaves its line unpriced.
    [Theory]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.multiple-procedures")]
    [InlineData("distinct-service", "280.00")]
    [InlineData("edit-associated", "280.00")]
    [InlineData("no-adjustment", ReasonCodes.ModifierRuleUnconfirmed)]
    public void A_modifier_that_can_bypass_an_edit_changes_no_hospital_rate(string role, string expected)
    {
        var data = Editing with { PaymentModifiers = new Dictionary<string, IReadOnlyList<string>>(Editing.PaymentModifiers) { [role] = [Unread] } };
        Assert.Equal(expected, Price(Request(Done(Procedure), Done(Smaller, "2", modifiers: Unread)), data, new OppsSystem()).Requested.Estimate("2").Show()[expected == "280.00" ? 1 : 0]);
    }

    // ENG-13: a supplied rate stands in for a missing rate, not for a rule: a date no addendum B release reaches takes one,
    // but not with a modifier the system does not read, or billed as the code editor returns it.
    [Fact]
    [Trait("Req", "ENG-13")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void A_supplied_rate_does_not_stand_in_for_a_modifier_rule_or_an_edit()
    {
        var ended = Editing with { Opps = Dataset("opps", Release(new OppsRelease(Rows.ToFrozenDictionary()), Span("2026-01-01", "2026-07-01"))) };
        var rate = new SuppliedRate { Amount = 100, System = "opps" };
        LineRequest Supplied(params string[] modifiers) => Done(Procedure, modifiers: modifiers) with { SuppliedRate = rate };
        Assert.Empty(Price(Request(Supplied()), ended, new OppsSystem()).RefusedRates);
        Assert.Equal(ReasonCodes.RateRulesMissing, Price(Request(Supplied(Unread)), ended, new OppsSystem()).RefusedRates["1"].Code);
        Assert.Equal(ReasonCodes.RateRulesMissing, Price(Request(Supplied(BeforeAnesthesia) with { Units = 2 }), ended, new OppsSystem()).RefusedRates["1"].Code);
    }

    // ADR 0021: a modifier whose role an Admin confirmed otherwise than CMS's manual names it is labeled.
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void A_modifier_an_admin_confirmed_otherwise_than_the_manual_is_labeled_in_the_opps()
    {
        var changed = Editing with { PaymentModifiersChanged = new HashSet<string> { "bilateral" } };
        Assert.Contains(ReasonCodes.ModifierChangedByAdmin, Price(Request(Done(Procedure, modifiers: Bilaterally)), changed, new OppsSystem()).Requested.Estimate().Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.ModifierChangedByAdmin, Edited(Done(Procedure, modifiers: Bilaterally)).Estimate().Facts.Labels.Codes());
    }

    // Chapter 4, 10.4: a Q4 test is packaged with a J1, J2, S, T, V, Q1, Q2 or Q3 service on the claim; otherwise the
    // laboratory fee schedule pays it.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "opps.packaging")]
    public void A_conditionally_packaged_test_is_the_opps_only_when_the_claim_packages_it()
    {
        var lab = World with { Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(Lab, "")] = new(On("2026-01-01"), "N", 12, Row("clfs", 2)) }.ToFrozenDictionary()))) };
        var packaged = Price(Request(Done(Lab), Done(Service, "2")), lab, new OppsSystem(), new LabSystem()).Requested;
        Assert.Equal(("opps", ReasonCodes.NoSeparatePayment), (packaged.Estimate("1").System, packaged.Estimate("1").Show()[0]));

        var alone = Price(Request(Done(Lab)), lab, new OppsSystem(), new LabSystem()).Requested.Estimate();
        Assert.Equal(("clinical-lab", "12.00"), (alone.System, alone.Show()[0]));
        // The claim says a hospital bills it, so nothing assumes that a practice or a laboratory does (RES-06).
        Assert.DoesNotContain(alone.Checks, c => c.Rule == "clinical-lab.hospital-outpatient");
        Assert.DoesNotContain(ReasonCodes.Assumes, alone.Facts.Labels.Codes());
    }

    // EDI-07, MOD-03: a line of the claim with an invalid modifier has no estimate, so nothing that depends on it does.
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.packaging")]
    public void A_line_without_an_estimate_withholds_what_it_could_package()
    {
        var encounter = Encounter(Done(Service), Done(Stv, "2", modifiers: "ZZ"));
        Assert.Equal(ReasonCodes.ModifierUnknown, encounter.Line("2").Unavailable!.Code);
        Assert.Equal(["224.00", ReasonCodes.LinkedLineUnavailable], encounter.Estimate("1").Show()[..2]);

        // A test is not taken to be packaged with a line that has no estimate.
        var lab = World with { Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(Lab, "")] = new(On("2026-01-01"), "N", 12, Row("clfs", 2)) }.ToFrozenDictionary()))) };
        var test = Price(Request(Done(Lab), Done(Stv, "2", modifiers: "ZZ")), lab, new OppsSystem(), new LabSystem()).Requested.Estimate("1");
        Assert.Equal(("opps", ReasonCodes.LinkedLineUnavailable), (test.System, test.Show()[0]));
    }

    // With earlier rates a hospital's claim is planned as on a date with rates: a service the OPPS does not pay, or whose code
    // ended since, takes nothing off it, and one with an invalid modifier withholds what it could package.
    [Theory]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "ENG-12")]
    [Trait("Rule", "opps.packaging")]
    [InlineData(Excluded, null, Service, "224.00")]
    [InlineData(Clinic, null, Service, "224.00")]
    [InlineData(Stv, "ZZ", Service, ReasonCodes.LinkedLineUnavailable)]
    [InlineData(Stv, "ZZ", HigherStv, ReasonCodes.LinkedLineUnavailable)]
    [InlineData(Stv, "ZZ", Lab, ReasonCodes.LinkedLineUnavailable)]
    public void With_earlier_rates_a_claim_is_planned_as_on_a_date_with_rates(string first, string? modifier, string second, string expected)
    {
        var data = World with
        {
            // The clinic visit's code ends on the last day with rates.
            Codes = Dataset("hcpcs", Release(new CodeSet([.. World.Codes.Releases[0].Data.Codes.Keys.Select(c => Code(c, last: c == Clinic ? $"{LastDay:O}" : null))], []))),
            Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(Lab, "")] = new(On("2026-01-01"), "N", 12, Row("clfs", 2)) }.ToFrozenDictionary()))),
        };
        var line = Done(first) with { Modifiers = modifier is null ? [] : [modifier] };
        var engine = new PricingEngine([new OppsSystem(), new LabSystem()]);
        var (loaded, earlier) = LastDayAndAfter(engine, data, line, Done(second, "2"));
        Assert.Equal(expected, loaded[1]);
        Assert.Equal(expected, earlier[1]);
    }

    // EDI-07: a line the plan cannot rate (a Level I code while CPT content is off, a device credit) could package the
    // claim, so the services that depend on it are withheld, and so is a test it could package; a drug is not packaged.
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Rule", "opps.packaging")]
    public void A_line_the_claim_cannot_rate_withholds_what_it_could_package()
    {
        var filtered = World with { WithoutLevelOne = new HashSet<Guid> { World.Opps.Releases[0].Release } };
        var lab = filtered with { Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(Lab, "")] = new(On("2026-01-01"), "N", 12, Row("clfs", 2)) }.ToFrozenDictionary()))) };
        var encounter = Price(Request(Done(LevelOne), Done(Stv, "2"), Done(Cornea, "3")), filtered, new OppsSystem()).Requested;
        Assert.Equal(ReasonCodes.LevelOneRowsFiltered, encounter.Estimate("1").Show()[0]);
        Assert.Equal(ReasonCodes.LinkedLineUnavailable, encounter.Estimate("2").Show()[1]);
        Assert.Equal(ReasonCodes.PaidAtCost, encounter.Estimate("3").Show()[0]);

        // Alone, the test goes to the laboratory fee schedule; with a line the claim cannot see, nobody can say who pays it.
        var test = Price(Request(Done(LevelOne), Done(Lab, "2")), lab, new OppsSystem(), new LabSystem()).Requested.Estimate("2");
        Assert.Equal(("opps", ReasonCodes.LinkedLineUnavailable), (test.System, test.Show()[0]));

        var credit = Edited(Done(Primary, modifiers: Unread), Done(Visit, "2"), Done(Drug, "3"));
        Assert.Equal(ReasonCodes.ModifierRuleUnconfirmed, credit.Estimate("1").Show()[0]);
        Assert.Equal(ReasonCodes.LinkedLineUnavailable, credit.Estimate("2").Show()[1]);
        Assert.Equal(ReasonCodes.LinkedLineUnavailable, credit.Estimate("3").Show()[1]);
    }

    // EDI-07: a line held out of a bulk job could be a comprehensive service, which packages every service but its
    // exclusions (chapter 4, 10.2.3; 90 FR 53448, II.A.2.b), or an inpatient-only procedure, which leaves every other
    // service on its date unpaid (chapter 4, 180.7). So on another date the exclusions stand, and on the same date only
    // what the OPPS never pays, such as a packaged (N) or cost-paid (F, H) item.
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Rule", "opps.packaging")]
    public void A_held_line_decides_what_a_comprehensive_service_or_an_inpatient_only_procedure_would()
    {
        string[] decided = [Procedure, Service, Stv, Lab, PaidLab, Drug];
        string[] excluded = [Brachytherapy, Lowered];
        string[] standing = [Packaged, PassThroughDevice, Cornea];
        Assert.All(decided, c => Assert.True(OppsSystem.ClaimDecides(World, c, Day, sameDate: false), c));

        // A code addendum B does not list is another system's, as in the engine, unless it is a Level I code a release
        // left out without CPT content, which the OPPS prices.
        var filtered = World with { WithoutLevelOne = new HashSet<Guid> { World.Opps.Releases[0].Release } };
        Assert.False(OppsSystem.ClaimDecides(World, LevelOne, Day, sameDate: true));
        Assert.False(OppsSystem.ClaimDecides(World, "E0100", Day, sameDate: true));
        Assert.True(OppsSystem.ClaimDecides(filtered, LevelOne, Day, sameDate: false));
        Assert.All(excluded, c => Assert.False(OppsSystem.ClaimDecides(World, c, Day, sameDate: false), c));
        Assert.All(excluded, c => Assert.True(OppsSystem.ClaimDecides(World, c, Day, sameDate: true), c));
        Assert.All(standing, c => Assert.False(OppsSystem.ClaimDecides(World, c, Day, sameDate: true), c));
    }

    // EDI-07: in the engine, a line the claim cannot see withholds the same services: a status A test and a drug it
    // could package, and on its date an excluded drug too; an excluded drug on another date is priced.
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Rule", "opps.packaging")]
    public void A_line_the_claim_cannot_see_withholds_what_a_comprehensive_or_inpatient_only_service_would()
    {
        var filtered = World with { WithoutLevelOne = new HashSet<Guid> { World.Opps.Releases[0].Release } };
        var lab = filtered with { Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(PaidLab, "")] = new(On("2026-01-01"), "N", 12, Row("clfs", 2)) }.ToFrozenDictionary()))) };
        var later = Day.AddDays(1);
        var encounter = Price(
            Request(Done(LevelOne), Done(PaidLab, "2") with { DateOfService = later }, Done(Drug, "3") with { DateOfService = later }, Done(Lowered, "4"), Done(Lowered, "5") with { DateOfService = later }),
            lab, new OppsSystem(), new LabSystem()).Requested;
        Assert.Equal(("opps", ReasonCodes.LinkedLineUnavailable), (encounter.Estimate("2").System, encounter.Estimate("2").Show()[0]));
        Assert.Contains(ReasonCodes.LinkedLineUnavailable, encounter.Estimate("3").Show());
        Assert.Contains(ReasonCodes.LinkedLineUnavailable, encounter.Estimate("4").Show());
        Assert.DoesNotContain(ReasonCodes.LinkedLineUnavailable, encounter.Estimate("5").Show());

        // With modifier CA, an inpatient-only procedure pays one amount for every service on the claim (180.7).
        var expired = Price(Request(Done(LevelOne, modifiers: "CA"), Done(Lowered, "2") with { DateOfService = later }), lab, new OppsSystem(), new LabSystem()).Requested;
        Assert.Contains(ReasonCodes.LinkedLineUnavailable, expired.Estimate("2").Show());
        Assert.True(OppsSystem.ChangesEveryDate(["CA"]));
        Assert.False(OppsSystem.ChangesEveryDate(["RT"]));
    }

    // IOCE specification v27.3, 5.4 and edit 76: critical care packages the services the code editor lists with it, on any
    // date of the claim, unless a line has a modifier for a distinct service; the monitoring it packages with other
    // services too stays packaged. Without the code editor's files, every service it could package or rank is withheld; the
    // drug stands. Checked against the code editor's own answers for claims of the same shape on 2027-01-01.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.packaging")]
    public void Critical_care_packages_the_services_the_code_editor_lists_with_it()
    {
        LineRequest[] lines = [Done(Critical), Done(Ancillary, "2") with { DateOfService = Day.AddDays(1) }, Done(Monitoring, "3"), Done(Procedure, "4"), Done(Drug, "5")];
        string[] Medicare(Encounter claim) => [.. claim.Lines.Select(l => l.Estimates[0].Show()[1])];
        Assert.Equal(["896.00", "0.00", "0.00", "1120.00", "50.00"], Paid(Edited(lines)));
        Assert.Equal(["896.00", "224.00", "0.00", "1120.00", "50.00"], Paid(Edited([.. lines[..3], Done(Procedure, "4", modifiers: "XE"), lines[4]])));

        var unlisted = Encounter(lines);
        Assert.Equal([ReasonCodes.NoDataForDate, ReasonCodes.NoDataForDate, ReasonCodes.NoDataForDate, ReasonCodes.NoDataForDate, "50.00"], Medicare(unlisted));
        Assert.Equal(["896.00", "1120.00"], Paid(Encounter(Done(Critical), Done(Procedure, "2"))));
    }

    // Code editor edit 76: trauma activation is paid only with critical care on its date, 500 x 1.12.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.packaging")]
    public void Trauma_activation_is_paid_only_with_critical_care_that_day()
    {
        Assert.Equal(["896.00", "560.00"], Paid(Edited(Done(Critical), Done(Trauma, "2"))));
        foreach (var claim in new[] { Edited(Done(Trauma)), Edited(Done(Trauma), Done(Critical, "2") with { DateOfService = Day.AddDays(1) }) })
        {
            Assert.Equal([ReasonCodes.MedicareDoesNotPay, "0.00"], claim.Estimate("1").Show()[1..3]);
        }
    }

    // IOCE specification v27.3, 4.2.2 and edit 106: an add-on code for software is paid only with its primary procedure on
    // the claim, whatever its date.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.packaging")]
    public void A_software_add_on_is_paid_only_with_its_primary_procedure()
    {
        Assert.Equal([ReasonCodes.MedicareDoesNotPay, "0.00"], Edited(Done(Software), Done(Procedure, "2")).Estimate("1").Show()[1..3]);
        Assert.Equal(["224.00", "224.00"], Paid(Edited(Done(Software), Done(Service, "2") with { DateOfService = Day.AddDays(1) })));
    }

    // IOCE specification v27.3, 5.6.3: a comprehensive APC packages everything but what the code editor lists, such as a
    // preventive service: drugs, and the tests and supplies another fee schedule would pay, included. Of several
    // comprehensive procedures where addendum J does not rank every one, the code editor's own ranks decide: 15000 x 1.12.
    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "opps.packaging")]
    public void A_comprehensive_claim_follows_the_code_editors_lists()
    {
        var lab = Editing with { Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(PaidLab, "")] = new(On("2026-01-01"), "N", 12, Row("clfs", 2)) }.ToFrozenDictionary()))) };
        var claim = Price(Request(Done(Ranked), Done(PaidLab, "2"), Done(Preventive, "3"), Done(Drug, "4"), Done(Ancillary, "5")), lab, new OppsSystem(), new LabSystem()).Requested!;
        Assert.Equal("opps", claim.Estimate("2").System);
        Assert.Equal(["8960.00", "44.80"], [claim.Estimate("1").Show()[1], claim.Estimate("3").Show()[1]]);
        Assert.All(["2", "4", "5"], id => Assert.Equal("0.00", claim.Estimate(id).Show()[2]));
        Assert.Equal(CheckStatus.Checked, Assert.Single(claim.Estimate("1").Checks, c => c.Rule == "opps.packaging").Status);

        Assert.Equal(["0.00", "16800.00"], Paid(Edited(Done(Ranked), Done(NewProcedure, "2"))));
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Encounter(Done(Ranked), Done(NewProcedure, "2")).Estimate("2").Show()[1]);
    }

    // IOCE specification v27.3, 5.6.3: the planning for cranial radiosurgery in one session is paid apart from it, 200 x 1.12
    // beside 7000 x 1.12; beside another comprehensive procedure it is packaged.
    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "opps.packaging")]
    public void Planning_is_paid_apart_from_radiosurgery()
    {
        Assert.Equal(["7840.00", "224.00", "0.00"], Paid(Edited(Done(Radiosurgery), Done(RadiosurgeryPlan, "2"), Done(Service, "3"))));
        Assert.Equal(["8960.00", "0.00"], Paid(Edited(Done(Ranked), Done(RadiosurgeryPlan, "2"))));
    }

    // Code editor edits 20, 40 and 47: a comprehensive procedure a code pair edit denies is paid nothing and still packages
    // the claim. Checked against the code editor's own answer for a claim of the same shape on 2027-01-01.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "opps.packaging")]
    public void A_comprehensive_procedure_denied_by_a_pair_edit_still_packages_the_claim()
    {
        var data = Editing.WithHospitalEdits(pairs: Pairs(edits: (Procedure, Ranked, '1')));
        var claim = Price(Request(Done(Ranked), Done(Procedure, "2"), Done(Service, "3")), data, new OppsSystem()).Requested!;
        Assert.Equal(["0.00", "0.00", "0.00"], Paid(claim));
        Assert.Contains(claim.Estimate("2").Facts.Labels.Concat([claim.Estimate("2").Amounts[AmountKind.Allowed].Reason!]), r => r?.Code == ReasonCodes.NoSeparatePayment);
    }

    // Code editor edits 47 and 49, run with CMS's V27.3 and OPPS Pricer 2026.2 on 2027-01-02: what the date of an inpatient-only
    // procedure leaves unpaid still packages the claim's other dates. G0341 and C9600 on one day with C9725, or G0463, the
    // next: nothing is paid. The same for a visit that day with observation the next.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "opps.packaging")]
    public void A_comprehensive_service_on_an_inpatient_only_date_still_packages_the_claim()
    {
        LineRequest Next(string code, string id, decimal units = 1) => Done(code, id) with { Units = units, DateOfService = Day.AddDays(1) };

        // Without a procedure or a comprehensive service the next day is paid.
        Assert.Equal("1120.00", Edited(Done(Inpatient), Done(Service, "2"), Next(Procedure, "3")).Estimate("3").Show()[1]);

        var claim = Edited(Done(Inpatient), Done(Primary, "2"), Next(Procedure, "3"), Next(Service, "4"));
        Assert.Equal(ReasonCodes.MedicareDoesNotPay, claim.Estimate("2").Show()[1]);
        Assert.Equal(["0.00", "0.00"], Paid(claim)[2..]);
        Assert.Contains("of line 2, which is not paid on the date of an inpatient-only procedure", claim.Estimate("3").Amounts[AmountKind.Allowed].Reason!.Text, StringComparison.Ordinal);

        // The higher ranked of two comprehensive procedures decides, paid or not (C9604 denied, C9600 the next day: nothing).
        Assert.Equal("0.00", Paid(Edited(Done(Inpatient), Done(Ranked, "2"), Next(Primary, "3")))[2]);
        Assert.Equal("8960.00", Paid(Edited(Done(Inpatient), Done(Primary, "2"), Next(Ranked, "3")))[2]);

        // A visit that day qualifies the observation the next, and a procedure that day rules it out: the visit is then
        // paid as itself (G0341, C9725, then G0463 with G0378: $138.35).
        Assert.Equal("0.00", Paid(Edited(Done(Inpatient), Done(Visit, "2"), Next(Observation, "3", 8), Next(Service, "4")))[3]);
        Assert.Equal("152.34", Paid(Edited(Done(Inpatient), Done(Procedure, "2"), Next(Observation, "3", 8), Next(Visit, "4")))[3]);
        Assert.Equal("2992.81", Paid(Edited(Done(Inpatient), Done(Service, "2"), Next(Observation, "3", 8), Next(Visit, "4")))[3]);
    }

    // Code editor edits 17 and 47, run the same day: an inherently bilateral comprehensive procedure billed for two units is
    // rejected and still packages the claim (G0276 for two units with G0463: nothing is paid).
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "opps.packaging")]
    public void A_comprehensive_procedure_rejected_as_billed_twice_still_packages_the_claim()
    {
        var claim = Edited(Done(Sided) with { Units = 2 }, Done(Visit, "2"), Done(Procedure, "3") with { DateOfService = Day.AddDays(1) });
        Assert.Equal(ReasonCodes.InputInvalid, claim.Estimate("1").Show()[1]);
        Assert.Equal(["0.00", "0.00"], Paid(claim)[1..]);
        Assert.Contains("of line 1, which the code editor rejects as billed more than once on its date", claim.Estimate("2").Amounts[AmountKind.Allowed].Reason!.Text, StringComparison.Ordinal);

        // Any rejected procedure packages as if it were paid (a T procedure for two units with G0127 or C9733: nothing is
        // paid), and the discount does not count it.
        claim = Edited(Done(Costly) with { Units = 2 }, Done(Stv, "2"), Done(TPackaged, "3"), Done(Procedure, "4"));
        Assert.Equal(["0.00", "0.00", "1120.00"], Paid(claim)[1..]);
        Assert.Equal(["0.00", "0.00"], Paid(Edited(Done(Costly) with { Units = 2 }, Done(Stv, "2"), Done(TPackaged, "3")))[1..]);
    }

    // Edit 37 returns the whole claim, so the other lines wait for the correction, also when the procedure is inherently
    // bilateral and edit 17 would reject it as well, or a unit limit would deny it: corrected, it is within the limit.
    [Theory]
    [Trait("Req", "EDI-07")]
    [Trait("Rule", "opps.packaging")]
    [InlineData(Sided, false)]
    [InlineData(Primary, false)]
    [InlineData(Primary, true)]
    public void Lines_wait_for_a_discontinued_procedure_billed_for_more_than_one_unit(string code, bool limited)
    {
        var data = limited ? Editing.WithHospitalEdits(limits: Limits(false, (code, 1, 2))) : Editing;
        var claim = Price(Request(Done(code, modifiers: BeforeAnesthesia) with { Units = 2 }, Done(Ranked, "2"), Done(Procedure, "3"), Done(Drug, "4")), data, new OppsSystem()).Requested!;
        Assert.Contains("edit 37", claim.Estimate("1").Amounts[AmountKind.Allowed].Reason!.Text, StringComparison.Ordinal);
        Assert.All(["2", "3", "4"], id =>
        {
            var reason = claim.Estimate(id).Amounts[AmountKind.Allowed].Reason;
            Assert.Equal((ReasonCodes.LinkedLineUnavailable, true), (reason?.Code, reason?.Text.Contains('1', StringComparison.Ordinal)));
        });
    }

    // IOCE specification v27.3, 5.4: a service the code editor marks is the physician fee schedule's when billed under a
    // therapy plan of care, and advance care planning is on the date of an annual wellness visit, so neither packages nor is
    // packaged by the hospital's services.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.packaging")]
    public void Therapy_and_advance_care_planning_can_be_the_physician_fee_schedules()
    {
        bool Leaves(params LineRequest[] claim) => !new OppsSystem().Applies(new LineContext(claim[0], new DateBasis(Day, false), Editing) { Claim = claim });
        Assert.True(Leaves(Done(SometimesTherapy, modifiers: "GP"), Done(Procedure, "2")));
        Assert.False(Leaves(Done(SometimesTherapy), Done(Procedure, "2")));
        Assert.False(Leaves(Done(Stv, modifiers: "GP"), Done(Procedure, "2")));
        Assert.True(Leaves(Done(CarePlanning), Done(Wellness, "2")));
        Assert.False(Leaves(Done(CarePlanning), Done(Wellness, "2") with { DateOfService = Day.AddDays(1) }));

        // A Q1 service of 150 would otherwise package the lower one.
        var claim = Edited(Done(Stv), Done(CarePlanning, "2"), Done(Wellness, "3"));
        Assert.Equal("112.00", claim.Estimate("1").Show()[1]);
        Assert.Equal("0.00", Edited(Done(Stv), Done(CarePlanning, "2")).Estimate("1").Show()[2]);
    }

    // IOCE specification v27.3, payer value code QQ, and CMS's OPPS Pricer 2026.2: a device-intensive procedure discontinued
    // before anesthesia is paid without its device, (5000 - 1000) x 1.12 x 0.5. Beside another paid service the Pricer takes
    // only the procedure's share of the device off, by rate: 5000 / 5200 = 0.9615, so (5000 - 961.50) x 1.12 x 0.5. Run with
    // CMS's Pricer on 2027-01-01: October 2026's C9782 with an offset of $9,289.27 at CCN 100007 pays $4,196.51 alone, and
    // $4,266.78 beside a clinic visit and a skin substitute, which are paid in full.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.multiple-procedures")]
    public void A_procedure_discontinued_before_anesthesia_is_paid_without_its_device()
    {
        Assert.Equal(["2240.00"], Paid(Edited(Done(Device, modifiers: BeforeAnesthesia))));
        Assert.Equal(["2261.56", "224.00"], Paid(Edited(Done(Device, modifiers: BeforeAnesthesia), Done(Service, "2"))));
        Assert.Equal(["2240.00", "2240.00"], Paid(Edited(Done(Device, modifiers: BeforeAnesthesia), Done(Device, "2", modifiers: [BeforeAnesthesia, Repeated]))));

        // A packaged service has no rate to share by, and one discontinued after anesthesia, or reduced, keeps its device.
        Assert.Equal(["2240.00", "0.00"], Paid(Edited(Done(Device, modifiers: BeforeAnesthesia), Done(Packaged, "2"))));

        // A drug (G or K) takes no share either: the Pricer does not price it (C9758 before anesthesia with J9039: $4,643.71).
        Assert.Equal("2240.00", Edited(Done(Device, modifiers: BeforeAnesthesia), Done(Drug, "2")).Estimate("1").Show()[1]);
        Assert.Equal(["5600.00"], Paid(Edited(Done(Device, modifiers: AfterAnesthesia))));
        Assert.Equal(["2800.00"], Paid(Edited(Done(Device, modifiers: Reduced))));

        var unread = Editing with { CodeEditor = Dataset("ioce", Release(Editor with { ReadsPackagingLists = false, DeviceOffsets = FrozenDictionary<string, EditorValue[]>.Empty })) };
        var waiting = Price(Request(Done(Device, modifiers: BeforeAnesthesia)), unread, new OppsSystem()).Requested.Estimate();
        Assert.Contains("read again", waiting.Amounts[AmountKind.Allowed].Reason!.Details["what"], StringComparison.Ordinal);
    }

    // CMS's OPPS Pricer 2026.2 (CalculateLineReimbursement2026) multiplies the unrounded rate, the units and the discount and
    // rounds once, then applies the 340B remedy offset and rounds again: 33 units at 80.01 x 1.12 = 89.6112 are 2,957.17, not
    // 33 x 89.61 = 2,957.13; at the hospital with the offset, 33 x 80.01 = 2,640.33, times 0.9951 is 2,627.39.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.rate")]
    public void A_lines_amount_is_rounded_once_after_its_units()
    {
        var data = World with { Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate>(Rows) { [Service] = Rate("S", "5521", 80.01m) }.ToFrozenDictionary()))) };
        Assert.Equal("2957.17", Estimate(Done(Service) with { Units = 33 }, data: data).Show()[1]);
        Assert.Equal("2627.39", Estimate(Done(Service, ccn: Offset) with { Units = 33 }, data: data).Show()[1]);
    }

    // A claim is planned with one quarter's rows; one whose dates fall in two quarters is not, apart from its drugs.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void A_claim_across_two_quarters_is_not_planned()
    {
        var rows = new OppsRelease(Rows.ToFrozenDictionary());
        var quarters = World with
        {
            Opps = new Dataset<OppsRelease>("opps", "The opps data", [new(Guid.NewGuid(), "Third quarter", [Span("2026-07-01", "2026-10-01")], rows), new(Guid.NewGuid(), "Fourth quarter", [Span("2026-10-01", "2027-01-01")], rows)]),
        };
        var encounter = Price(Request(Done(Stv) with { DateOfService = On("2026-09-30") }, Done(Service, "2") with { DateOfService = On("2026-10-01") }, Done(Cornea, "3")), quarters, new OppsSystem()).Requested;
        Assert.Equal(ReasonCodes.NotImplementedInRelease, encounter.Estimate("1").Show()[1]);
        Assert.Equal(ReasonCodes.NotImplementedInRelease, encounter.Estimate("2").Show()[1]);
        Assert.Equal(ReasonCodes.PaidAtCost, encounter.Estimate("3").Show()[0]);

        // Chapter 4, 180.7: a drug packaging leaves alone is not paid on the date of an inpatient-only procedure either.
        var procedure = Price(Request(Done(Inpatient) with { DateOfService = On("2026-09-30") }, Done(Lowered, "2") with { DateOfService = On("2026-09-30") }, Done(Service, "3") with { DateOfService = On("2026-10-01") }), quarters, new OppsSystem()).Requested;
        Assert.Equal(ReasonCodes.NotImplementedInRelease, procedure.Estimate("2").Show()[1]);
    }

    // 90 FR 53448, II.A.2.b: a comprehensive APC packages adjunctive services, laboratory tests among them, apart from those
    // the code editor lists; so without its files a status A test on a J1 claim is withheld.
    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "opps.packaging")]
    public void A_status_a_test_on_a_comprehensive_claim_is_withheld()
    {
        var lab = World with { Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(PaidLab, "")] = new(On("2026-01-01"), "N", 12, Row("clfs", 2)) }.ToFrozenDictionary()))) };
        var withheld = Price(Request(Done(Primary), Done(PaidLab, "2")), lab, new OppsSystem(), new LabSystem()).Requested.Estimate("2");
        Assert.Equal(("opps", ReasonCodes.NoDataForDate), (withheld.System, withheld.Show()[0]));

        var alone = Price(Request(Done(Service), Done(PaidLab, "2")), lab, new OppsSystem(), new LabSystem()).Requested.Estimate("2");
        Assert.Equal(("clinical-lab", "12.00"), (alone.System, alone.Show()[0]));
    }

    // Chapter 4, 180.7: the OPPS pays nothing for an inpatient-only procedure (status indicator C) or for the other
    // services on its date; those on other dates are paid. Code editor edit 45: where every such procedure that day is a
    // separate procedure, and a T service that day or a comprehensive one is on the claim, only the procedure is not paid.
    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "opps.packaging")]
    public void Services_on_the_date_of_an_inpatient_only_procedure_are_not_paid()
    {
        var encounter = Encounter(Done(Inpatient), Done(Visit, "2"), Done(Service, "3") with { DateOfService = Day.AddDays(1) });
        Assert.Equal(ReasonCodes.OppsNotPaid, encounter.Estimate("1").Show()[0]);
        Assert.Equal([ReasonCodes.MedicareDoesNotPay, "0.00"], encounter.Estimate("2").Show()[1..3]);
        Assert.Equal("224.00", encounter.Estimate("3").Show()[1]);

        Assert.Equal(ReasonCodes.NoDataForDate, Encounter(Done(Inpatient), Done(Procedure, "2")).Estimate("2").Show()[1]);
        Assert.Equal(ReasonCodes.MedicareDoesNotPay, Edited(Done(Inpatient), Done(Procedure, "2")).Estimate("2").Show()[1]);
        Assert.Equal(ReasonCodes.MedicareDoesNotPay, Edited(Done(SeparateInpatient), Done(Inpatient, "3"), Done(Procedure, "2")).Estimate("2").Show()[1]);
        Assert.Equal(ReasonCodes.MedicareDoesNotPay, Edited(Done(SeparateInpatient), Done(Service, "2")).Estimate("2").Show()[1]);

        var separate = Edited(Done(SeparateInpatient), Done(Procedure, "2"), Done(Service, "3"));
        Assert.Equal(ReasonCodes.OppsNotPaid, separate.Estimate("1").Show()[0]);
        Assert.Equal(["1120.00", "224.00"], [separate.Estimate("2").Show()[1], separate.Estimate("3").Show()[1]]);

        // A test the laboratory fee schedule would pay on another date is not paid on that date either.
        var lab = World with { Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(Lab, "")] = new(On("2026-01-01"), "N", 12, Row("clfs", 2)) }.ToFrozenDictionary()))) };
        var test = Price(Request(Done(Inpatient), Done(Lab, "2")), lab, new OppsSystem(), new LabSystem()).Requested.Estimate("2");
        Assert.Equal("opps", test.System);
        Assert.Contains(ReasonCodes.MedicareDoesNotPay, test.Show());
        var later = Price(Request(Done(Inpatient), Done(Lab, "2") with { DateOfService = Day.AddDays(1) }), lab, new OppsSystem(), new LabSystem()).Requested.Estimate("2");
        Assert.Equal(("clinical-lab", "12.00"), (later.System, later.Show()[0]));
    }

    // EDI-07, MOD-03, chapter 4, 180.7: an inpatient-only procedure with an invalid modifier has no estimate, so it leaves
    // nothing unpaid: what it could leave unpaid is withheld. Its corrected modifiers could include CA, which changes the
    // services on every date, so a drug on another date is withheld too.
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "MOD-03")]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "opps.packaging")]
    public void An_inpatient_only_procedure_without_an_estimate_leaves_nothing_unpaid()
    {
        var lab = World with { Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(Lab, "")] = new(On("2026-01-01"), "N", 12, Row("clfs", 2)), [(PaidLab, "")] = new(On("2026-01-01"), "N", 12, Row("clfs", 3)) }.ToFrozenDictionary()))) };
        var encounter = Price(Request(Done(Inpatient, modifiers: "ZZ"), Done(Lowered, "2"), Done(Lab, "3"), Done(PaidLab, "4"), Done(Drug, "5") with { DateOfService = Day.AddDays(1) }), lab, new OppsSystem(), new LabSystem()).Requested;
        Assert.Equal(ReasonCodes.ModifierUnknown, encounter.Line("1").Unavailable!.Code);
        foreach (var id in new[] { "2", "3", "4", "5" })
        {
            Assert.Equal("opps", encounter.Estimate(id).System);
            Assert.Contains(ReasonCodes.LinkedLineUnavailable, encounter.Estimate(id).Show());
            Assert.DoesNotContain(ReasonCodes.MedicareDoesNotPay, encounter.Estimate(id).Show());
        }
    }

    // EDI-07, chapter 4, 180.7: a line the claim cannot see could be the service that lets an inpatient-only procedure's
    // date be paid, so a drug on that date is withheld though the unseen line is on another date.
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "opps.packaging")]
    public void A_line_the_claim_cannot_see_withholds_what_an_inpatient_only_procedure_on_another_date_decides()
    {
        var filtered = World with { WithoutLevelOne = new HashSet<Guid> { World.Opps.Releases[0].Release } };
        var encounter = Price(Request(Done(LevelOne) with { DateOfService = Day.AddDays(1) }, Done(Inpatient, "2"), Done(Lowered, "3"), Done(Lowered, "4") with { DateOfService = Day.AddDays(2) }), filtered, new OppsSystem()).Requested;
        Assert.Contains(ReasonCodes.LinkedLineUnavailable, encounter.Estimate("3").Show());
        Assert.DoesNotContain(ReasonCodes.LinkedLineUnavailable, encounter.Estimate("4").Show());
    }

    // The drug and lab systems leave the hospital's codes to the OPPS, and the physician fee schedule takes the facility rate.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "opps.rate")]
    public void Other_systems_leave_the_hospitals_services_to_the_opps()
    {
        var line = new LineContext(Done(Drug), new DateBasis(Day, false), World with { Drugs = Dataset("part-b-drugs", Release(new DrugRelease(new Dictionary<string, DrugLimit> { [Drug] = new(null, 5, null, Row("asp", 2)) }.ToFrozenDictionary(), FrozenDictionary<string, FileRow>.Empty))) });
        Assert.False(new DrugSystem().Applies(line));
        Assert.True(new DrugSystem().Applies(line with { Line = line.Line with { Setting = null } }));
        Assert.Equal(PhysicianSystem.Facility, new PhysicianSystem().EnteredSetting(line));

        // Without addendum B loaded, whether the OPPS pays the line, or packages it (status indicator N), is not known, so
        // no other system takes it (chapter 4, 10.1.1): the line has no estimate until it is loaded.
        var unknown = line with { Data = line.Data with { Opps = Dataset<OppsRelease>("opps") } };
        Assert.False(new DrugSystem().Applies(unknown));
        var result = PricingEngine.Standard.Price(Request(unknown.Line), unknown.Data);
        Invariants.Hold(result);
        Assert.Equal(["opps"], result.Requested.Line("1").Estimates.Select(e => e.System));
        Assert.Equal(ReasonCodes.NoDataForDate, result.Requested.Estimate().Show()[0]);
    }

    private static OppsRate Rate(string indicator, string? apc, decimal? rate) =>
        new(indicator, apc, rate, null, rate * 0.2m, null, Row("rate_opps", 2));

    private static OppsApc Group(string apc, string title, string indicator, decimal rate) =>
        new(apc, title, indicator, rate, null, rate * 0.2m, null, Row("opps_apc", 2));

    // Addendum A: an APC for each row's, at its rate, and the others.
    private static IEnumerable<KeyValuePair<string, OppsApc>> AllGroups() =>
        Rows.Values.Where(r => r.Apc is not null && !Groups.ContainsKey(r.Apc))
            .DistinctBy(r => r.Apc)
            .Select(r => KeyValuePair.Create(r.Apc!, new OppsApc(r.Apc!, "Synthetic APC", r.Indicator, r.Rate, r.Copayment, r.MinimumCopayment, r.AdjustedCopayment, Row("opps_apc", 3))))
            .Concat(Groups);

    private static OppsHospital Place(string ccn, decimal index) => new(ccn, $"Synthetic Hospital {ccn}", new('7', 5), false, index, false, Row("opps_hospital", 2));

    private static OppsProvider Provider(string ccn, string? quality) => new(ccn, null, On("2020-01-01"), null, "00", quality, Row("opps_provider", 2));

    private static PolicyParameter Parameter(string name, decimal value) => new(name, On("2006-01-01"), null, null, value, Source);

    // JW and JZ FAQ, answer 21: the modifiers apply to separately payable drugs with status indicator G or K; answer 23:
    // not to those with N. Answers 15 and 16: a discarded amount (JW) is billed beside a line for the amount given, with
    // neither modifier, and from October 1, 2023 a claim without one is returned unprocessed (answer 5).
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.modifiers")]
    public void A_discarded_amount_of_a_separately_paid_drug_is_billed_beside_the_amount_given_never_with_JZ()
    {
        Assert.Equal(ReasonCodes.ModifiersConflict, Estimate(Done(Lowered, "1", Urban, "JW", "JZ")).Show()[0]);
        Assert.Equal(ReasonCodes.DiscardedDrugUnpaired, Estimate(Done(Drug, "1", Urban, "JW")).Show()[0]);
        Assert.Equal(ReasonCodes.DiscardedDrugUnpaired, Encounter(Done(Drug, "1", Urban, "JZ"), Done(Drug, "2", Urban, "JW")).Estimate("2").Show()[0]);

        var paired = Encounter(Done(Drug), Done(Drug, "2", Urban, "JW"));
        Assert.Equal(paired.Estimate("1").Show()[0], paired.Estimate("2").Show()[0]);
        Assert.Equal(CheckStatus.Checked, Assert.Single(paired.Estimate("2").Checks, c => c.Rule == "opps.modifiers").Status);
        Assert.Equal(CheckStatus.Checked, Assert.Single(Estimate(Done(Drug, "1", Urban, "JZ")).Checks, c => c.Rule == "opps.modifiers").Status);
    }

    private static string[] Paid(Encounter claim) =>
        [.. claim.Lines.Select(l => Assert.Single(l.Estimates)).Select(e => e.Amounts[AmountKind.Allowed] is { Value: 0 } || e.Amounts[AmountKind.MedicarePayment] is { Value: 0 } ? "0.00" : e.Show()[1])];

    private static LineRequest Done(string code, string id = "1", string? ccn = Urban, params string[] modifiers) =>
        new() { Id = id, Code = code, Modifiers = modifiers, DateOfService = Day, Units = 1, Setting = Hospital, Ccn = ccn };

    private static Encounter Encounter(params LineRequest[] lines) => Price(Request(lines), World, new OppsSystem()).Requested!;

    private static Encounter Edited(params LineRequest[] lines) => Price(Request(lines), Editing, new OppsSystem()).Requested!;

    private static LineEstimate Estimate(LineRequest line, DeductibleStatus? deductible = null, Snapshot? data = null)
    {
        var request = deductible is { } status ? Request(line).With(status, year: line.DateOfService.Year) : Request(line);
        return Price(request, data ?? World, new OppsSystem()).Requested.Estimate();
    }
}
