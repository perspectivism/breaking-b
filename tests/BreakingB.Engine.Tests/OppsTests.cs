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
    private const string SkinSubstitute = "Q4101";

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
    };

    private static readonly Dictionary<string, OppsApc> Groups = new()
    {
        ["1520"] = Group("1520", "New Technology - Level 20", "T", 2000),
        ["5194"] = Group("5194", "Synthetic Level 5 Procedures", "J1", 12000),
        ["5864"] = Group("5864", "Synthetic Partial Hospitalization", "P", 418.45m),
        ["8007"] = Group("8007", "Synthetic Imaging Without Contrast Composite", "S", 700),
        ["8008"] = Group("8008", "Synthetic Imaging With Contrast Composite", "S", 900),
        ["8010"] = Group("8010", "Synthetic Mental Health Composite", "S", 418.45m),
        ["8011"] = Group("8011", "Synthetic Observation Comprehensive", "J2", 2672.15m),
    };

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet(Rows.Keys.Select(c => Code(c)), new[] { "FB", "KX", "PN", "PO" }.Select(m => Code(m))))),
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

    // Chapter 4, 10.7 and 20.6: an outlier payment needs the hospital's charges and cost-to-charge ratio, and the outpatient
    // hospital NCCI tables are not loaded; each estimate says so.
    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "opps.outliers")]
    [Trait("Rule", "opps.coding-edits")]
    public void Outlier_payments_and_coding_edits_are_said_not_to_be_worked_out()
    {
        var checks = Estimate(Done(Procedure, ccn: Plain)).Checks;
        var outliers = Assert.Single(checks, c => c.Rule == "opps.outliers");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.NeedsClaimInformation), (outliers.Status, Assert.Single(outliers.Reasons).Code));
        var edits = Assert.Single(checks, c => c.Rule == "opps.coding-edits");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.NotImplementedInRelease), (edits.Status, Assert.Single(edits.Reasons).Code));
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

            // Brachytherapy sources are never raised for a rural sole community hospital (chapter 4, 10.6.1).
            Assert.DoesNotContain(national.Checks, c => c.Rule == "opps.rural-adjustment");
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
    // Not for drugs or brachytherapy sources (chapter 4, 10.6.1), nor skin substitutes.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.rural-adjustment")]
    public void A_rural_sole_community_hospital_is_paid_more_for_most_services()
    {
        Assert.Equal("942.48", Estimate(Done(Procedure, ccn: RuralSch)).Show()[0]);
        Assert.Equal("946.72", Estimate(Done(Example5071, ccn: RuralExample)).Show()[0]);
        Assert.Equal("50.00", Estimate(Done(Drug, ccn: RuralSch)).Show()[0]);
        Assert.Equal("50.00", Estimate(Done(Brachytherapy, ccn: RuralSch)).Show()[0]);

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
        }
    }

    [Fact]
    [Trait("Rule", "opps.modifiers")]
    public void Device_credits_are_not_priced_and_other_modifiers_are_partly_checked()
    {
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Procedure, modifiers: "FB")).Show()[0]);
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Visit, modifiers: "PO")).Show()[0]);
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Visit, modifiers: "PN")).Show()[0]);
        Assert.Equal(CheckStatus.PartiallyChecked, Assert.Single(Estimate(Done(Procedure, modifiers: "KX")).Checks, c => c.Rule == "opps.modifiers").Status);
    }

    // PS-04: the OPPS pays only in the outpatient hospital setting; the CY 2027 changes are not priced (ENG-12).
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Req", "ENG-12")]
    [Trait("Rule", "opps.rate")]
    public void Only_the_outpatient_hospital_setting_and_dates_before_2027_are_priced()
    {
        Assert.Equal(ReasonCodes.NoPaymentSystem, Price(Request(Done(Procedure) with { Setting = null }), World, new OppsSystem()).Requested.Line().Unavailable!.Code);
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Procedure) with { DateOfService = On("2027-01-04") }).Show()[0]);
    }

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

    // Where addendum B lists only a minimum, the copayment is 20 percent (90 FR 53448, section II.I.3); an adjusted
    // copayment below it is the Inflation Reduction Act's, 10 of 100; without a copayment the deductible is unknown.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    public void The_copayment_share_follows_what_the_addenda_list()
    {
        Assert.Equal(["1120.00", "1120.00", "878.08", "224.00"], Estimate(Done(Procedure), DeductibleStatus.Met).Show());
        Assert.Equal(["100.00", "100.00", "88.20", "10.00"], Estimate(Done(Lowered), DeductibleStatus.Met).Show());
        var preventive = Estimate(Done(Preventive), DeductibleStatus.NotMet);
        Assert.Equal(ReasonCodes.NotImplementedInRelease, preventive.Show()[3]);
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

    // A complexity adjustment: the primary service with an add-on code addendum J pairs it with is paid at the next APC,
    // 12000 x 0.6 x 1.2 + 4800; a service without a copayment, which may be preventive, is withheld.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.packaging")]
    public void A_complexity_adjustment_promotes_the_primary_service()
    {
        var encounter = Encounter(Done(Ranked), Done(AddOn, "2"), Done(Preventive, "3"));
        Assert.Equal("13440.00", encounter.Estimate("1").Show()[1]);
        Assert.Equal(ReasonCodes.NotImplementedInRelease, encounter.Estimate("3").Show()[1]);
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

        encounter = Encounter(Done(Angiography), Done(WithContrast, "2"));
        Assert.Equal("0.00", encounter.Estimate("1").Show()[2]);
        Assert.Equal("1008.00", encounter.Estimate("2").Show()[1]);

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

        var credit = Encounter(Done(Primary, modifiers: "FB"), Done(Visit, "2"), Done(Drug, "3"));
        Assert.Equal(ReasonCodes.NotImplementedInRelease, credit.Estimate("1").Show()[0]);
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

    // 90 FR 53448, addendum M: critical care or trauma response packages services on its date, which this version does
    // not decide, so the claim is not planned: every service it could package or rank is withheld; the drug stands.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.packaging")]
    public void A_claim_with_critical_care_and_a_service_it_packages_is_not_planned()
    {
        var encounter = Encounter(Done(Trauma), Done(Ancillary, "2"), Done(Procedure, "3"), Done(Drug, "4"));
        Assert.All(["1", "2", "3"], id => Assert.Equal(ReasonCodes.NotImplementedInRelease, encounter.Estimate(id).Show()[1]));
        Assert.DoesNotContain(ReasonCodes.NotImplementedInRelease, encounter.Estimate("4").Show());

        // On another date, critical care packages nothing, so the claim is planned.
        var apart = Encounter(Done(Trauma), Done(Ancillary, "2") with { DateOfService = Day.AddDays(1) });
        Assert.All(["1", "2"], id => Assert.DoesNotContain(ReasonCodes.NotImplementedInRelease, apart.Estimate(id).Show()));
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

    // 90 FR 53448, II.A.2.b: a comprehensive APC packages adjunctive services, laboratory tests among them, which this
    // version cannot tell from those another fee schedule pays; so a status A test on a J1 claim is withheld.
    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "opps.packaging")]
    public void A_status_a_test_on_a_comprehensive_claim_is_withheld()
    {
        var lab = World with { Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(PaidLab, "")] = new(On("2026-01-01"), "N", 12, Row("clfs", 2)) }.ToFrozenDictionary()))) };
        var withheld = Price(Request(Done(Primary), Done(PaidLab, "2")), lab, new OppsSystem(), new LabSystem()).Requested.Estimate("2");
        Assert.Equal(("opps", ReasonCodes.NotImplementedInRelease), (withheld.System, withheld.Show()[0]));

        var alone = Price(Request(Done(Service), Done(PaidLab, "2")), lab, new OppsSystem(), new LabSystem()).Requested.Estimate("2");
        Assert.Equal(("clinical-lab", "12.00"), (alone.System, alone.Show()[0]));
    }

    // Chapter 4, 180.7: the OPPS pays nothing for an inpatient-only procedure (status indicator C) or for the other
    // services on its date; those on other dates are paid. A claim where an exception could apply is not priced.
    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "opps.packaging")]
    public void Services_on_the_date_of_an_inpatient_only_procedure_are_not_paid()
    {
        var encounter = Encounter(Done(Inpatient), Done(Visit, "2"), Done(Service, "3") with { DateOfService = Day.AddDays(1) });
        Assert.Equal(ReasonCodes.OppsNotPaid, encounter.Estimate("1").Show()[0]);
        Assert.Equal([ReasonCodes.MedicareDoesNotPay, "0.00"], encounter.Estimate("2").Show()[1..3]);
        Assert.Equal("224.00", encounter.Estimate("3").Show()[1]);

        var separate = Encounter(Done(Inpatient), Done(Procedure, "2"));
        Assert.Equal(ReasonCodes.NotImplementedInRelease, separate.Estimate("2").Show()[1]);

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

    private static LineRequest Done(string code, string id = "1", string? ccn = Urban, params string[] modifiers) =>
        new() { Id = id, Code = code, Modifiers = modifiers, DateOfService = Day, Units = 1, Setting = Hospital, Ccn = ccn };

    private static Encounter Encounter(params LineRequest[] lines) => Price(Request(lines), World, new OppsSystem()).Requested!;

    private static LineEstimate Estimate(LineRequest line, DeductibleStatus? deductible = null, Snapshot? data = null)
    {
        var request = deductible is { } status ? Request(line).With(status, year: line.DateOfService.Year) : Request(line);
        return Price(request, data ?? World, new OppsSystem()).Requested.Estimate();
    }
}
