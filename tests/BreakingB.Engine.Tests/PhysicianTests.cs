using System.Collections.Frozen;
using System.Globalization;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// Physician fee schedule (PS-PFS). The codes are real HCPCS Level II codes; every relative value, index, factor and
/// ZIP code is made up, so these test how the rules in docs/payment-systems/physician-fee-schedule.md are applied.
/// The shares (95 percent, 16 percent and so on) are the built-in policy values; deductible, coinsurance and
/// sequestration are the synthetic ones. Expected amounts are worked out in the comments.
/// </summary>
public sealed class PhysicianTests
{
    private const string Visit = "G0245";
    private const string Restricted = "G0127";
    private const string Injection = "G0259";
    private const string Bundled = "G0181";
    private const string ByContractor = "G0068";

    // Synthetic status C rows the contractor's fees price (PS-09): a surgery, a code it lists no fee for, and an imaging service.
    private const string ContractorSurgery = "G0069";
    private const string NoContractorFee = "G0070";
    private const string ContractorImaging = "G0071";

    // Synthetic status C rows: a bilateral surgery the contractor lists only for a facility, and the base of an endoscopy
    // family, with two of its members priced from relative values.
    private const string FacilityOnly = "G0072";
    private const string ContractorBase = "G0073";
    private const string OnContractorBase = "G0074";
    private const string LargeOnContractorBase = "G0075";

    // Synthetic: a status C code with the shape of a Level I code, built at runtime as the other tests build theirs.
    private static readonly string LevelOneByContractor = new('9', 5);
    private const string NotCovered = "G0428";
    private const string Excluded = "A0428";
    private const string Surgery = "G0268";
    private const string SmallSurgery = "G0269";
    private const string NoAssistant = "G0289";
    private const string Imaging = "G0278";
    private const string LargeImaging = "G0279";
    private const string Therapy = "G0283";

    // Synthetic endoscopy family (the rows, not the codes, are made up): a base whose row names itself, and two members.
    private const string EndoscopyBase = "G0276";
    private const string Endoscopy = "G0277";
    private const string LargeEndoscopy = "G0281";

    // Synthetic imaging rows (the rows, not the codes, are made up) under bilateral indicators 0, 2 and 3, each (0.2 + 1 +
    // 0.05) x 30 = 37.50 with a technical component of (0.9 + 0.03) x 30 = 27.90, and a therapy row under 0.
    private const string ImagingOneCode = "G0202";
    private const string ImagingBothSides = "G0204";
    private const string ImagingEachSide = "G0206";
    private const string TherapyOneCode = "G0151";

    // Synthetic rows for the other bilateral indicators: 0, 2 and 3.
    private const string OneSideOnly = "G0247";
    private const string BothSidesPriced = "G0186";
    private const string EachSide = "G0168";

    // Synthetic row whose amount for both sides, rounded once, is an odd cent.
    private const string OddCentSides = "G0128";

    // Synthetic rows for a laboratory physician's interpretation: the global row excluded, the interpretation's row paid.
    private const string LabInterpretation = "G0131";

    // Synthetic rows for the diagnostic cardiovascular (6) and ophthalmology (7) reductions.
    private const string Cardiovascular = "G0403";
    private const string Ophthalmology = "G0117";

    // Synthetic cardiovascular rows by PC/TC indicator: technical only (3), professional only (2), global only (4), and
    // a global row (1) with no TC row to split it by.
    private const string CardiovascularTechnical = "G0404";
    private const string CardiovascularProfessional = "G0405";
    private const string CardiovascularGlobalOnly = "G0406";
    private const string CardiovascularUnsplit = "G0407";

    // Synthetic: a technical-only cardiovascular row worth twice the others, 2 x 30 = 60.00.
    private const string CardiovascularLarge = "G0408";

    // Synthetic: the shape of a Level I modifier, which no Level II code set has.
    private const string LevelOneShaped = "9Z";

    // Synthetic rows for the payment modifiers (ADR 0021): a major surgery with a 90-day period and shares of 10, 70 and
    // 20 percent, one whose second surgeon or team needs documentation or is not paid, and a minor procedure without shares.
    private const string MajorSurgery = "G0339";
    private const string DocumentedSurgery = "G0102";
    private const string MinorProcedure = "G0340";
    private const string LargeMinorProcedure = "G0129";

    // Synthetic: a minor procedure with a 10-day global period.
    private const string TenDayProcedure = "G0130";

    // Synthetic 0-day rows: a bilateral procedure, and a status C surgery the contractor lists no fee for.
    private const string ZeroDayPair = "G0106";
    private const string ContractorZeroDay = "G0076";

    // A synthetic status R row without relative values, which the contractor prices (RVU27A.pdf, status R), and a
    // dental-shaped code built at run time: CMS's relative value files give every dental row status R and no relative values.
    private const string RestrictedByContractor = "G0077";
    private static readonly string Dental = "D" + new string('0', 3) + "1";

    // Synthetic modifiers in the Level I shape, each confirmed for one payment rule as an Admin would (ADR 0021). The
    // return to the operating room is also paid apart from the global package, as the manual lists it among those.
    private const string Bilaterally = "9A";
    private const string Assisting = "9C";
    private const string TwoSurgeons = "9D";
    private const string AsTeam = "9E";
    private const string NoChange = "9F";
    private const string PreoperativeOnly = "9G";
    private const string SurgicalOnly = "9H";
    private const string PostoperativeOnly = "9J";
    private const string Reduced = "9K";
    private const string Returned = "9L";
    private const string Apart = "9M";
    private const string Unusual = "9N";
    private const string Multiple = "9Q";

    private static readonly Dictionary<string, IReadOnlyList<string>> Confirmed = new()
    {
        ["assistant-at-surgery"] = ["AS", Assisting],
        ["bilateral"] = [Bilaterally],
        ["co-surgeons"] = [TwoSurgeons],
        ["multiple-procedures"] = [Multiple],
        ["no-adjustment"] = [NoChange],
        ["postoperative-only"] = [PostoperativeOnly],
        ["preoperative-only"] = [PreoperativeOnly],
        ["reduced-services"] = [Reduced],
        ["return-to-operating-room"] = [Returned],
        ["separate-payment"] = [Apart, Returned],
        ["surgical-care-only"] = [SurgicalOnly],
        ["team-surgeons"] = [AsTeam],
        ["unusual-services"] = [Unusual],
    };

    private static readonly string Listed = Zip(1);
    private static readonly string Unlisted = Zip(2);
    private static readonly string Split = Zip(3);
    private static readonly string MentalHealthOnly = Zip(4);

    private static readonly OppsValues NoCap = new(0, 0, 0);

    // Locality 01: work 1.2, practice expense 0.9, malpractice 0.5. Locality 02: 1.0, 1.2, 0.8.
    private static readonly (string Code, string Modifier, PhysicianRate Rate)[] Rates =
        [
            (Visit, "", Rate("A", 2, 1.5m, 0.5m, 0.1m)),
            (Restricted, "", Rate("R", 2, 1.5m, 0.5m, 0.1m)),
            (RestrictedByContractor, "", Rate("R", 0, 0, 0, 0)),
            (Dental, "", Rate("R", 0, 0, 0, 0)),
            (Injection, "", Rate("T", 0.1m, 0.4m, 0.4m, 0.01m)),
            (Bundled, "", Rate("B", 1, 1, 1, 0.1m)),
            (ByContractor, "", Rate("C", 0, 0, 0, 0, pctc: "1")),
            (ByContractor, "TC", Rate("C", 0, 0, 0, 0, pctc: "1")),
            (ContractorSurgery, "", Rate("C", 0, 0, 0, 0, multiple: "2", bilateral: "1", assistant: "2")),
            (NoContractorFee, "", Rate("C", 0, 0, 0, 0)),
            (ContractorImaging, "", Rate("C", 0, 0, 0, 0, multiple: "4")),
            (FacilityOnly, "", Rate("C", 0, 0, 0, 0, multiple: "2", bilateral: "1", assistant: "2")),
            (ContractorBase, "", Rate("C", 0, 0, 0, 0, multiple: "3", endoscopyBase: ContractorBase)),
            (OnContractorBase, "", Rate("A", 2, 2, 2, 0, multiple: "3", endoscopyBase: ContractorBase)),
            (LargeOnContractorBase, "", Rate("A", 3, 2, 2, 0, multiple: "3", endoscopyBase: ContractorBase)),
            (LevelOneByContractor, "", Rate("C", 0, 0, 0, 0)),
            (NotCovered, "", Rate("N", 1, 1, 1, 0.1m)),
            (Excluded, "", Rate("X", 0, 0, 0, 0)),
            (Surgery, "", Rate("A", 5, 4, 3, 1, multiple: "2", bilateral: "1", assistant: "2")),
            (SmallSurgery, "", Rate("A", 2, 1, 1, 0.5m, multiple: "2", assistant: "0")),
            (NoAssistant, "", Rate("A", 2, 1, 1, 0.5m, multiple: "2", assistant: "1")),
            (Imaging, "", Rate("A", 0.2m, 1, 1, 0.05m, pctc: "1", multiple: "4")),
            (Imaging, "TC", Rate("A", 0, 0.9m, 0.9m, 0.03m, pctc: "1", multiple: "4")),
            (LargeImaging, "", Rate("A", 0.5m, 2, 2, 0.1m, pctc: "1", multiple: "4")),
            (LargeImaging, "TC", Rate("A", 0, 1.8m, 1.8m, 0.05m, pctc: "1", multiple: "4", opps: new OppsValues(1.5m, 1.5m, 0.05m))),
            (Therapy, "", Rate("A", 0.2m, 0.3m, 0.3m, 0.01m, multiple: "5")),
            (TherapyOneCode, "", Rate("A", 0.2m, 0.3m, 0.3m, 0.01m, multiple: "5", bilateral: "0")),
            (ImagingOneCode, "", Rate("A", 0.2m, 1, 1, 0.05m, pctc: "1", multiple: "4", bilateral: "0")),
            (ImagingOneCode, "TC", Rate("A", 0, 0.9m, 0.9m, 0.03m, pctc: "1", multiple: "4", bilateral: "0")),
            (ImagingBothSides, "", Rate("A", 0.2m, 1, 1, 0.05m, pctc: "1", multiple: "4", bilateral: "2")),
            (ImagingBothSides, "TC", Rate("A", 0, 0.9m, 0.9m, 0.03m, pctc: "1", multiple: "4", bilateral: "2")),
            (ImagingEachSide, "", Rate("A", 0.2m, 1, 1, 0.05m, pctc: "1", multiple: "4", bilateral: "3")),
            (ImagingEachSide, "TC", Rate("A", 0, 0.9m, 0.9m, 0.03m, pctc: "1", multiple: "4", bilateral: "3")),
            (EndoscopyBase, "", Rate("A", 1, 1, 1, 0, multiple: "3", endoscopyBase: EndoscopyBase)),
            (Endoscopy, "", Rate("A", 2, 2, 2, 0, multiple: "3", endoscopyBase: EndoscopyBase)),
            (LargeEndoscopy, "", Rate("A", 3, 2, 2, 0, multiple: "3", endoscopyBase: EndoscopyBase)),
            (OneSideOnly, "", Rate("A", 1, 1, 1, 0, multiple: "2", bilateral: "0")),
            (BothSidesPriced, "", Rate("A", 1, 1, 1, 0, multiple: "2", bilateral: "2")),
            (EachSide, "", Rate("A", 1, 1, 1, 0, multiple: "2", bilateral: "3")),
            (OddCentSides, "", Rate("A", 1.17m, 0, 0, 0, multiple: "2", bilateral: "1")),
            (LabInterpretation, "", Rate("X", 0, 0, 0, 0, pctc: "9")),
            (LabInterpretation, LevelOneShaped, Rate("A", 0.36m, 0.15m, 0.15m, 0.01m, pctc: "6")),
            (Cardiovascular, "", Rate("A", 0.2m, 1.2m, 1.2m, 0, pctc: "1", multiple: "6")),
            (Cardiovascular, "TC", Rate("A", 0, 1, 1, 0, pctc: "1", multiple: "6")),
            (CardiovascularTechnical, "", Rate("A", 0, 1, 1, 0, pctc: "3", multiple: "6")),
            (CardiovascularProfessional, "", Rate("A", 0.2m, 0.2m, 0.2m, 0, pctc: "2", multiple: "6")),
            (CardiovascularGlobalOnly, "", Rate("A", 0.2m, 1.2m, 1.2m, 0, pctc: "4", multiple: "6")),
            (CardiovascularUnsplit, "", Rate("A", 0.2m, 1.2m, 1.2m, 0, pctc: "1", multiple: "6")),
            (CardiovascularLarge, "", Rate("A", 0, 2, 2, 0, pctc: "3", multiple: "6")),
            (Ophthalmology, "", Rate("A", 0.2m, 1.2m, 1.2m, 0, pctc: "1", multiple: "7")),
            (Ophthalmology, "TC", Rate("A", 0, 1, 1, 0, pctc: "1", multiple: "7")),
            (MajorSurgery, "", Rate("A", 5, 4, 3, 1, multiple: "2", bilateral: "1", assistant: "2", coSurgeons: "2", team: "2", globalDays: "090", shares: new(0.10m, 0.70m, 0.20m))),
            (DocumentedSurgery, "", Rate("A", 5, 4, 3, 1, multiple: "2", assistant: "2", coSurgeons: "1", team: "0", globalDays: "090", shares: new(0.10m, 0.70m, 0.20m))),
            (MinorProcedure, "", Rate("A", 2, 1, 1, 0.5m, multiple: "2", coSurgeons: "0", globalDays: "000", shares: new(0, 0, 0))),
            (LargeMinorProcedure, "", Rate("A", 5, 4, 3, 1, multiple: "2", globalDays: "000", shares: new(0, 0, 0))),
            (TenDayProcedure, "", Rate("A", 2, 1, 1, 0.5m, multiple: "2", globalDays: "010", shares: new(0, 0, 0))),
            (ZeroDayPair, "", Rate("A", 1, 1, 1, 0, multiple: "2", bilateral: "1", globalDays: "000", shares: new(0, 0, 0))),
            (ContractorZeroDay, "", Rate("C", 0, 0, 0, 0, multiple: "2", globalDays: "000")),
        ];

    private static readonly (string Contractor, string Locality, Gpci Gpci)[] Indices =
        [
            ("00001", "01", new Gpci(1.2m, 0.9m, 0.5m, Row("pfs_gpci", 1))),
            ("00001", "02", new Gpci(1.0m, 1.2m, 0.8m, Row("pfs_gpci", 2))),
        ];

    private static readonly PhysicianRelease Fees = new(
        Rates,
        [
            (Visit, "", Qp()),
            (Restricted, "", Qp()),
            (Injection, "", Qp()),
            (Surgery, "", Qp()),
            (SmallSurgery, "", Qp()),
            (NoAssistant, "", Qp()),
            (Imaging, "", Qp()),
            (Imaging, "TC", Qp()),
            (LargeImaging, "", Qp()),
            (LargeImaging, "TC", Qp(new OppsValues(1.5m, 1.5m, 0.05m))),
            (Therapy, "", Qp()),
        ],
        Indices);

    private static readonly Snapshot World = new Snapshot
    {
        // 2025's release has no values for qualifying participants, as CMS's releases before 2026 have none.
        Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease(Rates, [], Indices), Span("2025-01-01", "2026-01-01")), Release(Fees, Span("2026-01-01", "2028-01-01"))),
        Codes = Dataset("hcpcs", Release(new CodeSet(
            new[] { Visit, Restricted, Injection, Bundled, ByContractor, ContractorSurgery, NoContractorFee, ContractorImaging, FacilityOnly, ContractorBase, OnContractorBase, LargeOnContractorBase, NotCovered, Excluded, Surgery, SmallSurgery, NoAssistant, Imaging, LargeImaging, Therapy, TherapyOneCode, ImagingOneCode, ImagingBothSides, ImagingEachSide, EndoscopyBase, Endoscopy, LargeEndoscopy, OneSideOnly, BothSidesPriced, EachSide, OddCentSides, LabInterpretation, CardiovascularTechnical, CardiovascularProfessional, CardiovascularGlobalOnly, CardiovascularUnsplit, CardiovascularLarge, Cardiovascular, Ophthalmology, MajorSurgery, DocumentedSurgery, MinorProcedure, LargeMinorProcedure, TenDayProcedure, ZeroDayPair, ContractorZeroDay, RestrictedByContractor }.Select(c => Code(c, pricing: "11")),
            new[] { "AQ", "AS", "CQ", "CT", "ET", "EY", "FX", "FY", "GA", "GL", "GP", "GX", "GY", "GZ", "KX", "LT", "RT", "TC", LevelOneShaped, Bilaterally, Assisting, TwoSurgeons, AsTeam, NoChange, PreoperativeOnly, SurgicalOnly, PostoperativeOnly, Reduced, Returned, Apart, Unusual, Multiple }
                .Select(m => Code(m))))),
        Places = Dataset("zip-locality", Release(new Places(
            [
                (Listed, new Place("XX", "00001", "01", "urban"), false, Row("zip_locality", 1)),
                (Unlisted, new Place("XX", "00001", "01", "urban"), false, Row("zip_locality", 2)),
                (Split, new Place("XX", "00001", "01", "urban"), true, Row("zip_locality", 3)),
                (MentalHealthOnly, new Place("XX", "00001", "01", "urban"), false, Row("zip_locality", 4)),
            ],
            [(Split, "0001", new Place("XX", "00001", "02", "urban"), Row("zip_plus_four", 1))]))),
        AcceptedTerms = new HashSet<string> { "contractor-fees-first-coast" },

        // Locality 01 of contractor 00001 in 2026 only; locality 02 has none. Each non-participating amount is 95 percent of
        // the participating one, rounded, and each limiting charge 115 percent of that, as First Coast's are.
        ContractorFees = Dataset("contractor-fees-first-coast", Release(
            new ContractorFees(
            [
                ("00001", "01", ByContractor, "", "none", 100m, 95m, 109.25m, Row("rate_contractor", 1)),
                ("00001", "01", ByContractor, "", "facility", 80m, 76m, 87.40m, Row("rate_contractor", 2)),
                ("00001", "01", ByContractor, "TC", "opps_cap", 40m, 38m, 43.70m, Row("rate_contractor", 3)),
                ("00001", "01", ContractorSurgery, "", "none", 200m, 190m, 218.50m, Row("rate_contractor", 4)),
                ("00001", "01", ContractorImaging, "", "none", 50m, 47.50m, 54.63m, Row("rate_contractor", 5)),
                ("00001", "01", FacilityOnly, "", "facility", 70m, 66.50m, 76.48m, Row("rate_contractor", 6)),
                ("00001", "01", RestrictedByContractor, "", "none", 60m, 57m, 65.55m, Row("rate_contractor", 7)),
            ]),
            Span("2026-01-01", "2027-01-01"))),
        PrimaryCareShortage = Dataset("hpsa-primary-care", Release(new Dictionary<string, FileRow> { [Listed] = Row("hpsa_zip", 1) }.ToFrozenDictionary())),
        MentalHealthShortage = Dataset("hpsa-mental-health", Release(new Dictionary<string, FileRow> { [MentalHealthOnly] = Row("hpsa_zip", 2) }.ToFrozenDictionary())),
        Policy = new Policy([.. Policy().Parameters, .. Engine.Policy.BuiltIn.Parameters.Where(p => p.Name.StartsWith("pfs-", StringComparison.Ordinal))]),
    }.WithEmptyEdits();

    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Req", "ADJ-10")]
    [Trait("Rule", "physician-fee-schedule.formula")]
    public void Settings_and_qualifying_statuses_are_shown_side_by_side_each_with_its_totals()
    {
        // National: non-facility (2 + 1.5 + 0.1) x 30 = 108.00, facility (2 + 0.5 + 0.1) x 30 = 78.00; x 31 for qualifying participants.
        var encounter = Price(Request(Service(Visit))).Requested;
        var estimates = encounter.Line().Estimates;
        Assert.Equal(
            [("nonFacility", false, "108.00"), ("nonFacility", true, "111.60"), ("facility", false, "78.00"), ("facility", true, "80.60")],
            estimates.Select(e => (e.Setting!, e.Qualifying!.Value, e.Amounts[AmountKind.FeeSchedule].Show())));
        Assert.All(estimates, e => Assert.Equal(Geography.National, e.Facts.Geography));
        Assert.Contains(ReasonCodes.NationalAmount, estimates[0].Facts.Labels.Codes());
        Assert.Equal("For a qualifying Alternative Payment Model participant: conversion factor 31.", Assert.Single(estimates[1].Facts.Labels, l => l.Code == ReasonCodes.QpEstimate).Text);

        var totals = Assert.IsType<Encounter>(encounter).Totals.Where(t => t.Kind == AmountKind.Allowed).ToList();
        Assert.Equal([("nonFacility", false), ("nonFacility", true), ("facility", false), ("facility", true)], totals.Select(t => (t.Setting!, t.Qualifying!.Value)));
    }

    // Place of service 24 is a facility: the professional service in an ASC takes the facility rate, (2 + 0.5 + 0.1) x 30.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "physician-fee-schedule.formula")]
    public void In_an_ambulatory_surgical_center_the_facility_rate_applies()
    {
        var estimate = Single(Service(Visit) with { Setting = AscSystem.Setting, Qualifying = false });
        Assert.Equal(("facility", "78.00"), (estimate.Setting, estimate.Amounts[AmountKind.FeeSchedule].Show()));
    }

    [Theory]
    [Trait("Req", "ADJ-10")]
    [Trait("Rule", "physician-fee-schedule.qualifying")]
    [InlineData(true, "111.60")]
    [InlineData(false, "108.00")]
    public void An_entered_status_gives_one_estimate(bool qualifying, string expected)
    {
        var estimate = Single(Service(Visit) with { Qualifying = qualifying, Setting = "nonFacility" });
        Assert.Equal(expected, estimate.Amounts[AmountKind.FeeSchedule].Show());
        Assert.Equal(qualifying, estimate.Qualifying);
        Assert.DoesNotContain(estimate.Facts.Labels, l => l.Code is ReasonCodes.QpEstimate or ReasonCodes.NotQpEstimate);
    }

    [Fact]
    [Trait("Req", "ADJ-10")]
    [Trait("Rule", "physician-fee-schedule.qualifying")]
    public void Before_2026_one_conversion_factor_applies()
    {
        var estimate = Single(Service(Visit) with { DateOfService = On("2025-08-10"), Setting = "nonFacility" });
        Assert.Null(estimate.Qualifying);
        Assert.Equal("108.00", estimate.Amounts[AmountKind.FeeSchedule].Show());
    }

    [Fact]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "ADJ-07")]
    public void Each_qualifying_estimate_carries_its_own_deductible_scenarios()
    {
        var estimates = Price(Request(Service(Visit) with { Setting = "nonFacility" })).Requested.Line().Estimates;
        Assert.Equal(2, estimates.Count);
        Assert.All(estimates, e => Assert.Equal(AmountStatus.Scenarios, e.Amounts[AmountKind.MedicarePayment].Status));
        Assert.NotEqual(estimates[0].Amounts[AmountKind.MedicarePayment].IfNotMet, estimates[1].Amounts[AmountKind.MedicarePayment].IfNotMet);
    }

    [Fact]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "CHG-01")]
    public void Each_qualifying_estimate_has_its_own_charge_review()
    {
        // A 110.00 charge: above the 108.00 for others, below the 111.60 for qualifying participants, which it caps.
        var estimates = Price(Request(Service(Visit, charge: 110) with { Setting = "nonFacility" }).With(DeductibleStatus.Met)).Requested.Line().Estimates;
        Assert.Equal(
            [(false, ChargeStatus.AboveFeeSchedule, 2m, "108.00"), (true, ChargeStatus.BelowFeeSchedule, -1.6m, "110.00")],
            estimates.Select(e => (e.Qualifying!.Value, e.Facts.ChargeReview.Status, e.Facts.ChargeReview.Difference!.Value, e.Amounts[AmountKind.Allowed].Show())));
    }

    [Theory]
    [Trait("Req", "GEO-03")]
    [Trait("Rule", "physician-fee-schedule.formula")]
    [InlineData(1, null, "114.00")]
    [InlineData(3, "0001", "116.40")]
    [InlineData(3, null, ReasonCodes.ZipNeedsPlusFour)]
    [InlineData(3, "0002", ReasonCodes.ZipPlusFourUnknown)]
    [InlineData(9, null, ReasonCodes.ZipUnknown)]
    public void Locality_decides_the_indices(int zip, string? plusFour, string expected)
    {
        // Locality 01: (2 x 1.2 + 1.5 x 0.9 + 0.1 x 0.5) x 30 = 3.8 x 30 = 114.00.
        // Locality 02: (2 x 1.0 + 1.5 x 1.2 + 0.1 x 0.8) x 30 = 3.88 x 30 = 116.40.
        var estimate = Single(Service(Visit) with { Zip = Zip(zip) + plusFour, Setting = "nonFacility", Qualifying = false });
        Assert.Equal(expected, estimate.Amounts[AmountKind.FeeSchedule].Show());

        // The trace cites the row that placed the line: for a ZIP code that spans localities, its nine digits' (chapter 1, 10.1.1).
        if (estimate.Amounts[AmountKind.FeeSchedule].Status == AmountStatus.Available)
        {
            var locality = estimate.Trace.SelectMany(s => s.Facts).First(f => f.Name == "Locality");
            Assert.Equal(plusFour is null ? Row("zip_locality", 1) : Row("zip_plus_four", 1), Assert.IsType<RowSource>(locality.Source).Row);
        }
    }

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Rule", "physician-fee-schedule.formula")]
    public void Each_value_is_traced_to_its_row_and_rounded_once()
    {
        var estimate = Single(Service(Visit) with { Zip = Listed, Setting = "facility", Qualifying = false });

        // (2 x 1.2 + 0.5 x 0.9 + 0.1 x 0.5) x 30 = 2.9 x 30 = 87.00.
        Assert.Equal("87.00", estimate.Amounts[AmountKind.FeeSchedule].Show());
        var inputs = estimate.Trace.SelectMany(s => s.Inputs).Select(i => i.Source).OfType<RowSource>().Select(s => (s.Row.File.Table, s.Field)).ToList();
        Assert.Contains(("rate_pfs", "pe_facility"), inputs);
        Assert.Contains(("pfs_gpci", "practice_expense"), inputs);
        Assert.Contains(("rate_pfs", "conversion_factor"), inputs);
        Assert.Single(estimate.Trace, s => s.RoundedToCents && s.Rule == "physician-fee-schedule.formula");
        Assert.Contains(estimate.Trace.SelectMany(s => s.Facts), f => f is { Name: "Locality", Value: "01" });
    }

    [Theory]
    [Trait("Req", "PS-08")]
    [Trait("Req", "PS-10")]
    [Trait("Rule", "physician-fee-schedule.status")]
    [InlineData(Bundled, ReasonCodes.NoSeparatePayment)]
    [InlineData(NotCovered, ReasonCodes.MedicareDoesNotPay)]
    public void A_status_Medicare_does_not_pay_is_a_known_zero_with_no_reference_value(string code, string reason)
    {
        var estimate = Single(Service(code, charge: 50));
        Assert.Equal("0.00", estimate.Amounts[AmountKind.MedicarePayment].Show());
        Assert.Equal(reason, estimate.Facts.ChargeReview.Reason.Code);
        var reference = Assert.Single(estimate.References);
        Assert.Equal((ReasonCodes.ReferenceNonePublished, null), (reference.Label.Code, reference.Amount));
    }

    [Fact]
    [Trait("Req", "PS-03")]
    [Trait("Rule", "physician-fee-schedule.status")]
    public void Status_C_is_left_to_the_contractor() =>
        Assert.Equal(ReasonCodes.ContractorPriced, Single(Service(ByContractor)).Amounts[AmountKind.FeeSchedule].Show());

    [Fact]
    [Trait("Req", "PS-03")]
    [Trait("Req", "PS-09")]
    [Trait("Req", "EXP-09")]
    [Trait("Rule", "physician-fee-schedule.contractor-fee")]
    public void Status_C_is_priced_from_the_contractors_fees_for_the_place_and_setting()
    {
        // The facility row in a facility, the other row elsewhere: 100.00 and 80.00, as listed.
        var estimates = Assert.IsType<Encounter>(Price(Request(Service(ByContractor) with { Zip = Listed })).Requested).Line().Estimates;
        Assert.Equal([("nonFacility", "100.00"), ("facility", "80.00")], estimates.Select(e => (e.Setting!, e.Amounts[AmountKind.FeeSchedule].Show())));
        var estimate = estimates[0];
        Assert.Equal(Geography.Local, estimate.Facts.Geography);
        Assert.Equal(new RateSource(RateOrigin.ContractorDataset, "contractor-fees-first-coast", "Synthetic release", true), estimate.Facts.RateSource! with { Title = null, Effective = null });
        var step = Assert.Single(estimate.Trace, s => s.Rule == "physician-fee-schedule.contractor-fee");
        Assert.Equal(("rate_contractor", "par", 1), Assert.IsType<RowSource>(Assert.Single(step.Inputs).Source) is var source ? (source.Row.File.Table, source.Field, source.Row.Number) : default);
        Assert.Contains(step.Facts, f => f is { Name: "Locality", Value: "01" });
        Assert.Contains(step.Facts, f => f is { Name: "Payment status", Value: "C" });
        Assert.Equal(("facility", 2), (estimates[1].Setting!, Assert.IsType<RowSource>(Assert.Single(estimates[1].Trace, s => s.Rule == "physician-fee-schedule.contractor-fee").Inputs[0].Source).Row.Number));
    }

    [Theory]
    [Trait("Req", "PS-03")]
    [Trait("Req", "PS-09")]
    [Trait("Rule", "physician-fee-schedule.contractor-fee")]
    [InlineData(ByContractor, null, "2026-08-10", ReasonCodes.ContractorPriced)]
    [InlineData(ByContractor, "split", "2026-08-10", ReasonCodes.ContractorPriced)]
    [InlineData(ByContractor, "listed", "2027-03-01", ReasonCodes.NoDataForDate)]
    [InlineData(NoContractorFee, "listed", "2026-08-10", ReasonCodes.IndividualConsideration)]
    public void Status_C_without_a_fee_for_the_place_date_and_code_is_unpriced_with_the_reason(string code, string? zip, string day, string reason)
    {
        // No ZIP code; a locality the fees do not cover; a date they do not cover; a code they list no fee for.
        var line = Service(code) with { Zip = zip switch { "listed" => Listed, "split" => Split + "0001", _ => null }, DateOfService = On(day) };
        Assert.All(Assert.IsType<Encounter>(Price(Request(line)).Requested).Line().Estimates, e => Assert.Equal(reason, e.Amounts[AmountKind.FeeSchedule].Show()));
    }

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Rule", "physician-fee-schedule.contractor-fee")]
    public void A_code_the_contractor_lists_only_for_a_facility_has_no_fee_elsewhere_and_asks_for_the_setting()
    {
        var estimates = Assert.IsType<Encounter>(Price(Request(Service(FacilityOnly) with { Zip = Listed })).Requested).Line().Estimates;
        Assert.Equal([("nonFacility", ReasonCodes.IndividualConsideration), ("facility", "70.00")], estimates.Select(e => (e.Setting!, e.Amounts[AmountKind.FeeSchedule].Show())));
        var needs = new PricingEngine([new PhysicianSystem()]).Inputs(Service(FacilityOnly) with { Zip = Listed }, World).Inputs;
        Assert.Contains(needs, n => n is { Input: "setting", Rule: "physician-fee-schedule.contractor-fee" });

        // The same amount in both settings needs no setting.
        Assert.DoesNotContain(new PricingEngine([new PhysicianSystem()]).Inputs(Service(ContractorSurgery) with { Zip = Listed }, World).Inputs, n => n.Input == "setting");
    }

    // Nothing about the place or the clinician changes a payment Medicare never makes, so nobody is asked (WS-02).
    [Theory]
    [Trait("Req", "WS-02")]
    [InlineData(Bundled)]
    [InlineData(NotCovered)]
    public void A_code_Medicare_never_pays_asks_for_no_place_or_clinician(string code) =>
        Assert.Empty(new PricingEngine([new PhysicianSystem()]).Inputs(Service(code), World).Inputs.Select(n => n.Input)
            .Intersect(["zip", "setting", "providerType", "participation", "qpStatus", "mipsPercent"]));

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Rule", "physician-fee-schedule.contractor-fee")]
    public void A_status_C_line_asks_for_a_ZIP_code_without_requiring_one()
    {
        var zip = Assert.Single(new PricingEngine([new PhysicianSystem()]).Inputs(Service(ByContractor), World).Inputs, n => n.Input == "zip");
        Assert.Equal((false, "physician-fee-schedule.contractor-fee"), (zip.Required, zip.Rule));
    }

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Req", "CPT-09")]
    [Trait("Rule", "physician-fee-schedule.contractor-fee")]
    public void A_level_one_code_in_contractor_fees_loaded_without_level_one_rows_is_unpriced_for_that_reason()
    {
        var line = Service(LevelOneByContractor) with { Zip = Listed };
        Assert.Equal(ReasonCodes.IndividualConsideration, Single(line).Amounts[AmountKind.FeeSchedule].Show());
        var filtered = World with { WithoutLevelOne = new HashSet<Guid> { World.ContractorFees.Releases[0].Release } };
        Assert.Equal(ReasonCodes.LevelOneRowsFiltered, Assert.IsType<Encounter>(Price(Request(line), filtered).Requested).Estimate().Amounts[AmountKind.FeeSchedule].Show());
    }

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Req", "CPT-12")]
    [Trait("Rule", "physician-fee-schedule.contractor-fee")]
    public void Contractor_fees_price_only_while_the_contractors_terms_are_accepted()
    {
        var line = Service(ByContractor) with { Zip = Listed };
        string[] Fees(Snapshot data) => [.. Assert.IsType<Encounter>(Price(Request(line), data).Requested).Line().Estimates.Select(e => e.Amounts[AmountKind.FeeSchedule].Show())];
        Assert.Equal(["100.00", "80.00"], Fees(World));
        Assert.Equal([ReasonCodes.SourceAuthorizationMissing], Fees(World with { AcceptedTerms = new HashSet<string>() }).Distinct());
    }

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    [Trait("Rule", "physician-fee-schedule.assistant")]
    public void Bilateral_and_assistant_rules_change_a_contractors_amount_as_any_fee()
    {
        // Indicator 1: the facility amount 70.00 x 150 percent = 105.00; an assistant's 16 percent of 200.00 = 32.00.
        Assert.Equal(["105.00"], AllowedConfirming(Surgical(FacilityOnly, "1", Bilaterally) with { Zip = Listed }));
        Assert.Equal(["200.00", "32.00"], AllowedConfirming(Surgical(ContractorSurgery, "1") with { Zip = Listed }, Surgical(ContractorSurgery, "2", Assisting) with { Zip = Listed }));
    }

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void An_endoscopy_whose_base_the_contractor_prices_is_not_reduced_by_an_invented_base()
    {
        // The highest member, (3 + 2 + 0) x 30 = 150.00, pays in full; the next would pay what it adds to a base that has
        // no relative values.
        var lines = Assert.IsType<Encounter>(Price(Request(Surgical(OnContractorBase, "1"), Surgical(LargeOnContractorBase, "2"))).Requested).Lines;
        Assert.Equal([ReasonCodes.NotImplementedInRelease, "150.00"], lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));

        // With another surgery, the family cannot be ranked against it, and the rule says it was not applied.
        lines = Assert.IsType<Encounter>(Price(Request(Surgical(OnContractorBase, "1"), Surgical(LargeOnContractorBase, "2"), Surgical(Surgery, "3"))).Requested).Lines;
        Assert.All(lines, l => Assert.Equal(ReasonCodes.NotImplementedInRelease, l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
        Assert.All(lines, l => Assert.NotEqual(CheckStatus.Checked, Assert.Single(l.Estimates[0].Checks, c => c.Rule == "physician-fee-schedule.multiple-procedures").Status));
    }

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Rule", "physician-fee-schedule.contractor-fee")]
    [Trait("Rule", "physician-fee-schedule.imaging-cap")]
    public void A_technical_component_the_contractor_capped_is_labeled_and_not_capped_again()
    {
        var estimate = Single(Service(ByContractor, modifiers: "TC") with { Zip = Listed });
        Assert.Null(estimate.Setting);
        Assert.Equal("40.00", estimate.Amounts[AmountKind.FeeSchedule].Show());
        Assert.Contains(ReasonCodes.ContractorOppsCap, estimate.Facts.Labels.Codes());
        Assert.DoesNotContain(estimate.Trace, s => s.Rule == "physician-fee-schedule.imaging-cap");
    }

    [Theory]
    [Trait("Req", "PS-09")]
    [Trait("Req", "ADJ-01")]
    [Trait("Req", "ADJ-02")]
    [Trait("Rule", "physician-fee-schedule.participation")]
    [Trait("Rule", "physician-fee-schedule.limiting-charge")]
    [InlineData(Participation.NonParticipating, null, "95.00", null)]
    [InlineData(Participation.NonAssigned, null, "95.00", "109.25")]
    [InlineData(Participation.Participating, ProviderType.NursePractitioner, "85.00", null)]
    public void A_contractors_amount_is_adjusted_for_participation_and_practitioner_as_any_fee(Participation participation, ProviderType? provider, string allowed, string? limiting)
    {
        // 95 percent of 100.00, and 115 percent of that, are the amounts the contractor lists beside it; 85 percent for a
        // nurse practitioner (chapter 12, 120.1).
        var estimate = Single(Service(ByContractor, charge: 120) with { Zip = Listed, Setting = "nonFacility", Participation = participation, ProviderType = provider });
        Assert.Equal(allowed, estimate.Amounts[AmountKind.Allowed].Show());
        Assert.Equal(limiting, estimate.Facts.ChargeReview.LimitingCharge?.ToString("0.00", CultureInfo.InvariantCulture));
    }

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Req", "ENG-05")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void A_contractor_priced_surgery_ranks_with_the_others_by_its_amount()
    {
        // Surgery: (5 x 1.2 + 3 x 0.9 + 1 x 0.5) x 30 = 276.00 ranks first; the contractor's 200.00 then pays 50 percent.
        var lines = Assert.IsType<Encounter>(Price(Request(Surgical(Surgery, "1") with { Zip = Listed }, Surgical(ContractorSurgery, "2") with { Zip = Listed })).Requested).Lines;
        Assert.Equal(["276.00", "100.00"], lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
    }

    // CMS Transmittal R14071OTN (change request 14517, 2026-12-07), section II.B and requirements 1 to 1.1.4: from
    // 2027-01-01, an office or outpatient visit billed with its modifier on the day of a 0-day global surgery of the same
    // practitioner is ranked with the surgeries. The highest pays in full; other surgeries half; visits 20 percent less;
    // a single surgery below a single visit 20 percent less. Here the visit code and modifier are synthetic stand-ins an
    // Admin confirmed (ADR 0021). Non-facility: the visit (2 + 1.5 + 0.1) x 30 = 108.00, the small surgery
    // (2 + 1 + 0.5) x 30 = 105.00, the large (5 + 4 + 1) x 30 = 300.00.
    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.same-day-reduction")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    [InlineData(new[] { MinorProcedure, MinorProcedure }, new[] { "108.00", "52.50", "52.50" })] // Example 1: the visit highest.
    [InlineData(new[] { LargeMinorProcedure, MinorProcedure }, new[] { "86.40", "300.00", "52.50" })] // Example 2.
    [InlineData(new[] { LargeMinorProcedure }, new[] { "86.40", "300.00" })] // Example 3: 108.00 x 80 percent.
    [InlineData(new[] { MinorProcedure }, new[] { "108.00", "84.00" })] // Example 4 (1.1.4): 105.00 x 80 percent.
    public void From_2027_a_visit_is_ranked_with_the_days_zero_day_surgeries(string[] surgeries, string[] expected) =>
        Assert.Equal(expected, SameDay("2027-01-15", [Apart], surgeries));

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "physician-fee-schedule.same-day-reduction")]
    public void The_same_day_reduction_applies_only_where_CMS_says()
    {
        // Before 2027 nothing is reduced. Without a modifier for separate payment the visit is in the surgery's global
        // package (chapter 12, 40.1.C), so it is not paid apart at all.
        Assert.Equal(["108.00", "105.00"], SameDay("2026-12-31", [Apart], [MinorProcedure]));
        Assert.Equal([ReasonCodes.InGlobalPackage, "105.00"], SameDay("2027-01-15", [], [MinorProcedure]));

        // Two units of the visit: the first in full, the second 20 percent less, 108.00 + 86.40; the surgery half.
        Assert.Equal(["194.40", "52.50"], SameDay("2027-01-15", [Apart], [MinorProcedure], visitUnits: 2));

        // A surgery of another global period that day: CMS does not say how to rank, so nothing is priced.
        Assert.All(SameDay("2027-01-15", [Apart], [MinorProcedure, SmallSurgery]), a => Assert.Equal(ReasonCodes.NotImplementedInRelease, a));

        // Until the visits CMS names are confirmed, the visit and the surgery are not priced in full.
        Assert.Equal([ReasonCodes.ModifierRuleUnconfirmed, ReasonCodes.ModifierRuleUnconfirmed], SameDay("2027-01-15", [Apart], [MinorProcedure], confirmed: false));
        Assert.Equal(["108.00", "105.00"], SameDay("2026-12-31", [Apart], [MinorProcedure], confirmed: false));
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "physician-fee-schedule.same-day-reduction")]
    public void Until_the_same_day_visits_are_confirmed_no_amount_they_could_change_is_priced()
    {
        string[] unconfirmed = [ReasonCodes.ModifierRuleUnconfirmed, ReasonCodes.ModifierRuleUnconfirmed, ReasonCodes.ModifierRuleUnconfirmed];

        // A surgery of another global period that day ranks with the visit and the 0-day surgery.
        Assert.Equal(unconfirmed, SameDay("2027-01-15", [Apart], [LargeMinorProcedure, SmallSurgery], confirmed: false));

        // A second visit of the day may be one too.
        Assert.Equal(unconfirmed, Allowed(SameDayLines("2027-01-15", [Apart], [Line("2", Visit, On("2027-01-15"), modifiers: [Apart])], confirmed: false, surgeries: [MinorProcedure])));

        // So may a visit with a Level I modifier no Admin confirmed.
        Assert.Equal([ReasonCodes.ModifierRuleUnconfirmed, ReasonCodes.ModifierRuleUnconfirmed], SameDay("2027-01-15", [LevelOneShaped], [MinorProcedure], confirmed: false));

        // A surgery paid apart from its own global package is no visit: the return to the operating room, nonfacility
        // (5 + 4 + 1) x 30 = 300.00 at its intraoperative 70 percent, 210.00, is not ranked; the 0-day procedure pays in full.
        var returned = Price(
            Request(Line("1", MajorSurgery, On("2027-01-15"), modifiers: [Returned]) with { Setting = "nonFacility", Qualifying = false }, Line("2", MinorProcedure, On("2027-01-15")) with { Setting = "nonFacility", Qualifying = false }),
            World with { PaymentModifiers = Confirmed }).Requested;
        Assert.Equal(["210.00", "105.00"], Allowed(returned!));

        // Beside a visit, the return to the operating room is still not ranked, so it is priced; the others wait.
        var withVisit = Allowed(SameDayLines("2027-01-15", [Apart], [Line("2", MajorSurgery, On("2027-01-15"), modifiers: [Returned])], confirmed: false, surgeries: [MinorProcedure]));
        Assert.Equal([ReasonCodes.ModifierRuleUnconfirmed, "210.00", ReasonCodes.ModifierRuleUnconfirmed], withVisit);

        // Imaging (multiple procedure indicator 4) is no visit, whatever its modifiers: the visit without one, nonfacility
        // 108.00, and the 0-day procedure, 105.00, are priced as before 2027.
        var imaging = Allowed(SameDayLines("2027-01-15", [], [Line("2", Imaging, On("2027-01-15"), modifiers: [LevelOneShaped])], confirmed: false, surgeries: [MinorProcedure]));
        Assert.Equal(["108.00", "105.00"], [imaging[0], imaging[2]]);
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.same-day-reduction")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    public void A_bilateral_zero_day_procedure_ranks_at_its_bilateral_amount()
    {
        // Nonfacility: (1 + 1 + 0) x 30 = 60.00 a side; both sides 90.00, below the visit's 108.00. The visit pays in full;
        // the procedure, the only surgery, 20 percent less (R14071OTN, 1.1.4): 72.00 on one line, or 36.00 a side.
        Assert.Equal(["108.00", "72.00"], Allowed(SameDayLines("2027-01-15", [Apart], [Line("2", ZeroDayPair, On("2027-01-15"), modifiers: [Bilaterally])])));
        Assert.Equal(["108.00", "36.00", "36.00"], Allowed(SameDayLines("2027-01-15", [Apart], [Line("2", ZeroDayPair, On("2027-01-15"), modifiers: ["RT"]), Line("3", ZeroDayPair, On("2027-01-15"), modifiers: ["LT"])])));
    }

    // The visit, then the surgeries, by one practitioner on one day, in the non-facility setting.
    private static string[] SameDay(string day, string[] visitModifiers, string[] surgeries, int visitUnits = 1, bool confirmed = true) =>
        Allowed(SameDayLines(day, visitModifiers, [], visitUnits, confirmed, surgeries));

    private static Encounter SameDayLines(string day, string[] visitModifiers, LineRequest[] others, int visitUnits = 1, bool confirmed = true, string[]? surgeries = null)
    {
        var modifiers = confirmed
            ? new Dictionary<string, IReadOnlyList<string>>(Confirmed) { ["same-day-visit-codes"] = [Visit], ["same-day-visit-modifier"] = [Apart] }
            : Confirmed;
        LineRequest[] lines =
        [
            Line("1", Visit, On(day), modifiers: visitModifiers) with { Units = visitUnits },
            .. others,
            .. (surgeries ?? []).Select((c, i) => Line((i + 2 + others.Length).ToString(CultureInfo.InvariantCulture), c, On(day))),
        ];
        return Assert.IsType<Encounter>(Price(Request([.. lines.Select(l => l with { Setting = "nonFacility", Qualifying = false })]), World with { PaymentModifiers = modifiers }).Requested);
    }

    [Fact]
    [Trait("Req", "PS-05")]
    [Trait("Rule", "physician-fee-schedule.global-package")]
    public void A_visit_in_a_surgerys_global_package_is_not_paid_apart()
    {
        // Chapter 12, 40.1.A and C: the surgeon's visits from the day before a 90-day surgery, or the day of a 0- or 10-day
        // one, through its global period, are paid with the surgery unless billed with a modifier for separate payment
        // (40.4). Nonfacility: the visit is (2 + 1.5 + 0.1) x 30 = 108.00; the 0- and 10-day procedures (2 + 1 + 0.5) x 30
        // = 105.00, the 90-day surgery (5 + 4 + 1) x 30 = 300.00. In 2026, before the same-day reduction.
        string[] Visit(string visit, string code, string surgery, params string[] modifiers) => Allowed(VisitAndSurgery(visit, code, surgery, modifiers));
        const string InPackage = ReasonCodes.InGlobalPackage;

        Assert.Equal([InPackage, "105.00"], Visit("2026-06-01", MinorProcedure, "2026-06-01"));
        Assert.Equal(["108.00", "105.00"], Visit("2026-06-02", MinorProcedure, "2026-06-01"));
        Assert.Equal(["108.00", "105.00"], Visit("2026-06-01", MinorProcedure, "2026-06-01", Apart));

        Assert.Equal([InPackage, "105.00"], Visit("2026-06-11", TenDayProcedure, "2026-06-01"));
        Assert.Equal(["108.00", "105.00"], Visit("2026-06-12", TenDayProcedure, "2026-06-01"));
        Assert.Equal(["108.00", "105.00"], Visit("2026-05-31", TenDayProcedure, "2026-06-01"));

        Assert.Equal([InPackage, "300.00"], Visit("2026-05-31", MajorSurgery, "2026-06-01"));
        Assert.Equal([InPackage, "300.00"], Visit("2026-08-30", MajorSurgery, "2026-06-01"));
        Assert.Equal(["108.00", "300.00"], Visit("2026-08-31", MajorSurgery, "2026-06-01"));
        Assert.Equal(["108.00", "300.00"], Visit("2026-05-30", MajorSurgery, "2026-06-01"));

        // The reason names the surgery, and the check says the package was decided by the lines entered.
        var held = VisitAndSurgery("2026-06-01", MinorProcedure, "2026-06-01").Lines[0];
        Assert.Equal("It is part of the global surgical package of line 2, a surgery by the same practitioner: CMS pays a visit on the surgery's day, and in its global period, with the surgery, unless the visit is billed with a modifier for separate payment.", held.Estimates[0].Amounts[AmountKind.Allowed].Reason!.Text);
        Assert.Equal(CheckStatus.Skipped, Assert.Single(held.Estimates[0].Checks, c => c.Rule == "physician-fee-schedule.global-package").Status);
    }

    [Fact]
    [Trait("Req", "PS-05")]
    [Trait("Rule", "physician-fee-schedule.global-package")]
    [Trait("Rule", "physician-fee-schedule.therapy-threshold")]
    public void What_needs_earlier_claims_is_said_on_the_line()
    {
        // Until an Admin confirms which codes are visits, a visit beside a surgery cannot be told and is priced, as is any
        // service an earlier surgery's package might hold: the check is partly done, for want of earlier claims.
        var unconfirmed = Assert.IsType<Encounter>(Price(Request(
            Line("1", Visit, On("2026-06-01")) with { Setting = "nonFacility", Qualifying = false },
            Line("2", MinorProcedure, On("2026-06-01")) with { Setting = "nonFacility", Qualifying = false }), World with { PaymentModifiers = Confirmed }).Requested);
        Assert.Equal(["108.00", "105.00"], Allowed(unconfirmed));
        Assert.All(unconfirmed.Lines, l => Assert.Equal(
            (CheckStatus.PartiallyChecked, ReasonCodes.RequiresClaimHistory),
            Assert.Single(l.Estimates[0].Checks, c => c.Rule == "physician-fee-schedule.global-package") is var check ? (check.Status, check.Reasons[0].Code) : default));

        // A diagnostic test is never in the package (40.1.B); a therapy service needs the year's earlier therapy for the
        // KX modifier threshold (chapter 5, 10.3).
        Assert.DoesNotContain(Single(Imaged(Imaging, "1")).Checks, c => c.Rule == "physician-fee-schedule.global-package");
        var therapy = Assert.Single(Single(Imaged(Therapy, "1")).Checks, c => c.Rule == "physician-fee-schedule.therapy-threshold");
        Assert.Equal((CheckStatus.PartiallyChecked, ReasonCodes.RequiresClaimHistory), (therapy.Status, therapy.Reasons[0].Code));
        Assert.DoesNotContain(Single(Imaged(Visit, "1")).Checks, c => c.Rule == "physician-fee-schedule.therapy-threshold");
    }

    // A visit and a surgery of the same practitioner, with the visits an Admin confirmed from CMS's same-day instruction.
    private static Encounter VisitAndSurgery(string visit, string code, string surgery, params string[] modifiers) => Assert.IsType<Encounter>(Price(
        Request(
            Line("1", Visit, On(visit), modifiers: modifiers) with { Setting = "nonFacility", Qualifying = false },
            Line("2", code, On(surgery)) with { Setting = "nonFacility", Qualifying = false }),
        World with { PaymentModifiers = new Dictionary<string, IReadOnlyList<string>>(Confirmed) { ["same-day-visit-codes"] = [Visit], ["same-day-visit-modifier"] = [Apart] } }).Requested);

    private static string[] Allowed(Encounter encounter) => [.. encounter.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show())];

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void A_diagnostic_reduction_with_a_contractor_priced_service_is_not_estimated()
    {
        // The reduction takes the technical component apart from relative values, which the contractor's amount has none of.
        var lines = Assert.IsType<Encounter>(Price(Request(Imaged(Imaging, "1") with { Zip = Listed }, Imaged(ContractorImaging, "2") with { Zip = Listed })).Requested).Lines;
        Assert.All(lines, l => Assert.Equal(ReasonCodes.NotImplementedInRelease, l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
        Assert.Equal("50.00", Single(Imaged(ContractorImaging, "1") with { Zip = Listed }).Amounts[AmountKind.Allowed].Show());
    }

    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "physician-fee-schedule.status")]
    public void Status_X_is_not_this_fee_schedule() =>
        Assert.Equal(ReasonCodes.NoPaymentSystem, Assert.IsType<Encounter>(Price(Request(Service(Excluded))).Requested).Line().Unavailable!.Code);

    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "physician-fee-schedule.status")]
    public void Status_R_is_priced_and_labeled()
    {
        var estimate = Single(Service(Restricted) with { Setting = "nonFacility", Qualifying = false });
        Assert.Equal("108.00", estimate.Amounts[AmountKind.FeeSchedule].Show());
        Assert.Contains(ReasonCodes.RestrictedCoverage, estimate.Facts.Labels.Codes());
    }

    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Req", "PS-09")]
    [Trait("Rule", "physician-fee-schedule.status")]
    [Trait("Rule", "physician-fee-schedule.contractor-fee")]
    public void Status_R_without_relative_values_is_priced_by_the_contractor_not_at_zero()
    {
        // CMS's layout: a covered status R service is contractor priced; the national payment amount file has no row for
        // an R row without relative values. The contractor's 60.00 is the fixture's.
        var estimates = Assert.IsType<Encounter>(Price(Request(Service(RestrictedByContractor) with { Zip = Listed })).Requested).Line().Estimates;
        Assert.All(estimates, e => Assert.Equal("60.00", e.Amounts[AmountKind.FeeSchedule].Show()));
        Assert.All(estimates, e => Assert.Contains(ReasonCodes.RestrictedCoverage, e.Facts.Labels.Codes()));
        Assert.Contains(Assert.Single(estimates[0].Trace, s => s.Rule == "physician-fee-schedule.contractor-fee").Facts, f => f is { Name: "Payment status", Value: "R" });

        // Without a ZIP code, no contractor is known: left to the contractor, never 0.00.
        Assert.All(
            Assert.IsType<Encounter>(Price(Request(Service(RestrictedByContractor))).Requested).Line().Estimates,
            e => Assert.Equal(ReasonCodes.ContractorPriced, e.Amounts[AmountKind.FeeSchedule].Show()));
    }

    [Fact]
    [Trait("Req", "CPT-11")]
    [Trait("Req", "PS-09")]
    [Trait("Rule", "physician-fee-schedule.status")]
    public void A_dental_code_is_refused_until_the_ADA_license_is_held_and_then_left_to_the_contractor()
    {
        var refused = Assert.IsType<Encounter>(Price(Request(Service(Dental) with { Zip = Listed })).Requested).Line();
        Assert.Equal(ReasonCodes.DentalContentDisabled, refused.Unavailable!.Code);

        var held = World with { DentalContent = true };
        Assert.All(
            Assert.IsType<Encounter>(Price(Request(Service(Dental)), held).Requested).Line().Estimates,
            e => Assert.Equal(ReasonCodes.ContractorPriced, e.Amounts[AmountKind.FeeSchedule].Show()));
        Assert.All(
            Assert.IsType<Encounter>(Price(Request(Service(Dental) with { Zip = Listed }), held).Requested).Line().Estimates,
            e => Assert.Equal(ReasonCodes.IndividualConsideration, e.Amounts[AmountKind.FeeSchedule].Show()));
    }

    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "physician-fee-schedule.injection")]
    public void An_injection_is_paid_only_without_another_service_that_day()
    {
        // (0.1 + 0.4 + 0.01) x 30 = 15.30.
        var alone = Single(Service(Injection) with { Qualifying = false, Setting = "nonFacility" });
        Assert.Equal("15.30", alone.Amounts[AmountKind.Allowed].Show());
        Assert.Contains(alone.Checks, c => c.Rule == "physician-fee-schedule.injection" && c.Status == CheckStatus.Skipped && c.Reasons[0].Code == ReasonCodes.AssumedAlone);

        var encounter = Price(Request(Service(Injection, charge: 50) with { Qualifying = false, Setting = "nonFacility" }, Service(Visit, "2") with { Qualifying = false, Setting = "nonFacility" })).Requested;
        Assert.Equal("0.00", encounter.Estimate().Amounts[AmountKind.MedicarePayment].Show());
        Assert.Equal(ReasonCodes.NoSeparatePayment, encounter.Estimate().Facts.ChargeReview.Reason.Code);
    }

    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.modifiers")]
    [InlineData(Imaging, "TC", "27.90")]
    [InlineData(Visit, "TC", ReasonCodes.ModifiersNotPublished)]
    [InlineData(Visit, LevelOneShaped, ReasonCodes.ModifierRuleUnconfirmed)]
    public void A_modifier_picks_its_row_or_needs_a_confirmed_rule(string code, string modifier, string expected) =>
        Assert.Equal(expected, Single(Service(code, modifiers: [modifier]) with { Qualifying = false, Setting = "nonFacility" }).Amounts[AmountKind.FeeSchedule].Show());

    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.modifiers")]
    [InlineData(NoChange)]
    [InlineData(Apart)]
    [InlineData(Multiple)]
    public void A_confirmed_modifier_that_changes_nothing_prices_the_line_and_an_unconfirmed_one_does_not(string modifier)
    {
        // Facility: (5 + 3 + 1) x 30 = 270.00 (synthetic row).
        Assert.Equal("270.00", Confirming(Surgical(MajorSurgery, "1", modifier)).Amounts[AmountKind.Allowed].Show());
        Assert.Equal(ReasonCodes.ModifierRuleUnconfirmed, Single(Surgical(MajorSurgery, "1", modifier)).Amounts[AmountKind.Allowed].Show());
        Assert.Equal(ReasonCodes.ModifierRuleUnconfirmed, Confirming(Surgical(MajorSurgery, "1", modifier, LevelOneShaped)).Amounts[AmountKind.Allowed].Show());
    }

    // ADR 0021: a modifier an Admin confirmed only for a role chapter 4 gives the hospital outpatient system, such as a
    // discontinued or repeat procedure's, is not a physician payment rule, nor is one that can bypass a code pair edit, so
    // the physician line is not priced.
    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.modifiers")]
    [InlineData("edit-associated")]
    [InlineData("repeat-by-other-practitioner")]
    [InlineData("repeat-by-same-practitioner")]
    [InlineData("terminated-after-anesthesia")]
    [InlineData("terminated-before-anesthesia")]
    public void A_modifier_confirmed_only_for_the_hospital_outpatient_system_or_the_edits_leaves_a_physician_line_unpriced(string role)
    {
        var world = World with { PaymentModifiers = new Dictionary<string, IReadOnlyList<string>>(Confirmed) { [role] = [LevelOneShaped] } };
        var estimate = Assert.IsType<Encounter>(Price(Request(Surgical(MajorSurgery, "1", LevelOneShaped)), world).Requested).Estimate();
        Assert.Equal(ReasonCodes.ModifierRuleUnconfirmed, estimate.Amounts[AmountKind.Allowed].Show());
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.modifiers")]
    public void A_modifier_an_admin_confirmed_otherwise_than_the_manual_is_labeled()
    {
        var world = World with { PaymentModifiers = Confirmed, PaymentModifiersChanged = new HashSet<string> { "no-adjustment" } };
        var estimate = Assert.IsType<Encounter>(Price(Request(Surgical(MajorSurgery, "1", NoChange)), world).Requested).Estimate();
        Assert.Equal("270.00", estimate.Amounts[AmountKind.Allowed].Show());
        Assert.Contains(ReasonCodes.ModifierChangedByAdmin, estimate.Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.ModifierChangedByAdmin, Confirming(Surgical(MajorSurgery, "1", NoChange)).Facts.Labels.Codes());
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.modifiers")]
    public void Unusual_services_pay_the_fee_schedule_amount_and_reduced_services_are_priced_by_report()
    {
        var unusual = Confirming(Surgical(MajorSurgery, "1", Unusual));
        Assert.Equal("270.00", unusual.Amounts[AmountKind.Allowed].Show());
        Assert.Contains(ReasonCodes.UnusualServices, unusual.Facts.Labels.Codes());
        Assert.Equal(ReasonCodes.PricedByReport, Confirming(Surgical(MajorSurgery, "1", Reduced)).Amounts[AmountKind.FeeSchedule].Show());
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.co-surgeons")]
    public void Two_surgeons_are_paid_by_the_co_surgeons_indicator_and_a_team_by_report()
    {
        // Indicator 2: 270.00 x 62.5 percent = 168.75 each; 1: the same, with documentation.
        Assert.Equal("168.75", Confirming(Surgical(MajorSurgery, "1", TwoSurgeons)).Amounts[AmountKind.Allowed].Show());
        var documented = Confirming(Surgical(DocumentedSurgery, "1", TwoSurgeons));
        Assert.Equal("168.75", documented.Amounts[AmountKind.Allowed].Show());
        Assert.Contains(ReasonCodes.CoSurgeryDocumentation, documented.Facts.Labels.Codes());

        // Indicator 0: the first claim in full, (2 + 1 + 0.5) x 30 = 105.00; 9: the concept does not apply.
        var first = Confirming(Surgical(MinorProcedure, "1", TwoSurgeons));
        Assert.Equal("105.00", first.Amounts[AmountKind.Allowed].Show());
        Assert.Contains(ReasonCodes.SurgeonsFirstClaim, first.Facts.Labels.Codes());
        Assert.Equal(ReasonCodes.InputInvalid, Confirming(Surgical(Surgery, "1", TwoSurgeons)).Amounts[AmountKind.FeeSchedule].Show());

        // A team: by report under 1 and 2, the first claim under 0, never under 9.
        Assert.Equal(ReasonCodes.PricedByReport, Confirming(Surgical(MajorSurgery, "1", AsTeam)).Amounts[AmountKind.FeeSchedule].Show());
        Assert.Equal("270.00", Confirming(Surgical(DocumentedSurgery, "1", AsTeam)).Amounts[AmountKind.Allowed].Show());
        Assert.Equal(ReasonCodes.InputInvalid, Confirming(Surgical(MinorProcedure, "1", AsTeam)).Amounts[AmountKind.FeeSchedule].Show());
        Assert.Equal(ReasonCodes.InputInvalid, Confirming(Surgical(MajorSurgery, "1", TwoSurgeons, AsTeam)).Amounts[AmountKind.FeeSchedule].Show());
    }

    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.global-surgery")]
    [InlineData(PreoperativeOnly, "27.00")] // 270.00 x 10 percent
    [InlineData(SurgicalOnly, "216.00")] // 270.00 x (10 + 70) percent
    [InlineData(PostoperativeOnly, "54.00")] // 270.00 x 20 percent
    [InlineData(Returned, "189.00")] // 270.00 x 70 percent, the intraoperative share
    public void Split_care_and_a_return_to_the_operating_room_pay_their_shares_of_the_package(string modifier, string expected) =>
        Assert.Equal(expected, Confirming(Surgical(MajorSurgery, "1", modifier)).Amounts[AmountKind.Allowed].Show());

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.global-surgery")]
    public void Shares_apply_only_where_the_file_has_them()
    {
        // Postoperative care may be shared by days; a code without shares is paid in full on a return, and has no split care.
        Assert.Contains(ReasonCodes.PostoperativeShared, Confirming(Surgical(MajorSurgery, "1", PostoperativeOnly)).Facts.Labels.Codes());
        var full = Confirming(Surgical(MinorProcedure, "1", Returned));
        Assert.Equal("105.00", full.Amounts[AmountKind.Allowed].Show());
        Assert.Contains(ReasonCodes.ReturnFullValue, full.Facts.Labels.Codes());
        Assert.Equal(ReasonCodes.InputInvalid, Confirming(Surgical(MinorProcedure, "1", SurgicalOnly)).Amounts[AmountKind.FeeSchedule].Show());
        Assert.Equal(ReasonCodes.InputInvalid, Confirming(Surgical(MajorSurgery, "1", Returned, SurgicalOnly)).Amounts[AmountKind.FeeSchedule].Show());

        // A row loaded before the shares were read has none: the fee schedule amount, and no allowed amount.
        var unread = Confirming(Surgical(Surgery, "1", SurgicalOnly));
        Assert.Equal(["270.00", ReasonCodes.NoDataForDate], [unread.Amounts[AmountKind.FeeSchedule].Show(), unread.Amounts[AmountKind.Allowed].Show()]);
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    public void The_bilateral_modifier_reports_both_sides_on_one_line()
    {
        // Indicator 1: 270.00 x 150 percent = 405.00; 3: 60.00 for each side; 0 and 2: the amount for one code, 60.00.
        Assert.Equal(["405.00"], AllowedConfirming(Surgical(MajorSurgery, "1", Bilaterally)));
        Assert.Equal(["120.00"], AllowedConfirming(Surgical(EachSide, "1", Bilaterally)));
        Assert.Equal(["60.00"], AllowedConfirming(Surgical(OneSideOnly, "1", Bilaterally)));
        Assert.Equal(["60.00"], AllowedConfirming(Surgical(BothSidesPriced, "1", Bilaterally)));
        Assert.Equal([ReasonCodes.InputInvalid], AllowedConfirming(Surgical(MajorSurgery, "1", Bilaterally, "RT")));
        Assert.Equal([ReasonCodes.InputInvalid], AllowedConfirming(Surgical(MajorSurgery, "1", Bilaterally) with { Units = 2 }));
    }

    // Chapter 12, 40.4.C: a return to the operating room "not on the same day of the original surgery, for bilateral
    // procedures ... the complication rules would apply. The bilateral rules would not apply." Without the original
    // surgery on its date, the return is taken as a later day's: 270.00 at its intraoperative 70 percent, 189.00. With
    // one entered for the same day, the bilateral rules apply: 270.00 x 150 percent x 70 percent = 283.50.
    [Fact]
    [Trait("Req", "ADJ-01")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    public void A_bilateral_return_to_the_operating_room_on_a_later_day_is_paid_for_one_side()
    {
        var later = Price(Request(Surgical(MajorSurgery, "1", Returned, Bilaterally)), World with { PaymentModifiers = Confirmed }).Requested!;
        var line = later.Estimate("1");
        Assert.Equal("189.00", line.Amounts[AmountKind.Allowed].Show());
        var check = Assert.Single(line.Checks, c => c.Rule == "physician-fee-schedule.bilateral");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.ReturnLaterDay), (check.Status, check.Reasons[0].Code));

        Assert.Equal("283.50", AllowedConfirming(Surgical(MajorSurgery, "1", Returned, Bilaterally), Surgical(MinorProcedure, "2"))[0]);

        // An original surgery of another practitioner, or another day, is not this return's.
        Assert.Equal("189.00", AllowedConfirming(Surgical(MajorSurgery, "1", Returned, Bilaterally), Surgical(MinorProcedure, "2", "AS"))[0]);
        Assert.Equal("189.00", AllowedConfirming(Surgical(MajorSurgery, "1", Returned, Bilaterally), Surgical(MinorProcedure, "2") with { DateOfService = Day.AddDays(-1) })[0]);
    }

    [Fact]
    [Trait("Req", "ADJ-01")]
    [Trait("Rule", "physician-fee-schedule.assistant")]
    public void A_physician_assisting_at_surgery_is_paid_16_percent_apart_from_the_surgeon()
    {
        // The surgeon's 270.00; the assisting physician's 270.00 x 16 percent = 43.20, with no practitioner's share and
        // not ranked as the surgeon's second surgery.
        Assert.Equal(["270.00", "43.20"], AllowedConfirming(Surgical(MajorSurgery, "1"), Surgical(MajorSurgery, "2", Assisting)));
        Assert.Equal(
            [ReasonCodes.InputInvalid],
            AllowedConfirming(Surgical(MajorSurgery, "1", Assisting) with { ProviderType = ProviderType.NursePractitioner, Participation = Participation.Participating }));
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    public void Both_sides_pay_150_percent()
    {
        // Facility: (5 + 3 + 1) x 30 = 270.00 for one side; 150 percent is 405.00, half of it each line's.
        var pair = Price(Request(Surgical(Surgery, "1", "RT"), Surgical(Surgery, "2", "LT"))).Requested;
        Assert.Equal(["202.50", "202.50"], pair!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));

        var units = Single(Surgical(Surgery, "1") with { Units = 2 });
        Assert.Equal(["540.00", "405.00"], [units.Amounts[AmountKind.FeeSchedule].Show(), units.Amounts[AmountKind.Allowed].Show()]);
    }

    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    [InlineData("RT", "LT", "26.33", "26.32")]
    [InlineData("LT", "RT", "26.32", "26.33")]
    public void Both_sides_add_up_to_150_percent_rounded_once(string first, string second, string firstAmount, string secondAmount)
    {
        // Facility: 1.17 x 30 = 35.10 for one side; 150 percent is 52.65 (chapter 12, 40.7.C). Halved, 26.325 rounds to
        // 26.33 for the right side; the left is paid the rest, 26.32, not a second 26.33.
        var pair = Price(Request(Surgical(OddCentSides, "1", first), Surgical(OddCentSides, "2", second))).Requested;
        Assert.Equal([firstAmount, secondAmount], pair!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
    }

    [Fact]
    [Trait("Req", "PS-03")]
    [Trait("Rule", "physician-fee-schedule.formula")]
    public void A_laboratory_physicians_interpretation_is_paid_here_and_not_as_the_test()
    {
        // PC/TC indicator 6 (RVU file layout): the clinical laboratory fee schedule pays the test, which the global row
        // excludes; the interpretation's row is paid here, (0.36 + 0.15 + 0.01) x 30 = 15.60 (synthetic rows).
        var world = World with
        {
            Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate>
            {
                [(LabInterpretation, "")] = new(new DateOnly(2026, 1, 1), "N", 12.34m, Row("rate_clfs", 1)),
            }.ToFrozenDictionary()))),
        };
        var interpretation = Service(LabInterpretation) with { Modifiers = [LevelOneShaped], Setting = PhysicianSystem.NonFacility, Qualifying = false };
        var line = Synthetic.Price(Request(interpretation), world, new PhysicianSystem(), new LabSystem()).Requested.Line();
        var estimate = Assert.Single(line.Estimates);
        Assert.Equal(("physician-fee-schedule", "15.60"), (estimate.System, estimate.Amounts[AmountKind.FeeSchedule].Show()));

        // Without the interpretation's modifier, the line is the test.
        Assert.Equal(["clinical-lab"], Synthetic.Price(Request(Service(LabInterpretation)), world, new PhysicianSystem(), new LabSystem()).Requested.Line().Estimates.Select(e => e.System));
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    public void Each_bilateral_indicator_pays_as_the_layout_says()
    {
        // Facility: (1 + 1 + 0) x 30 = 60.00 for one side (synthetic rows).
        string[] Allowed(params LineRequest[] lines) => [.. Price(Request(lines)).Requested!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show())];

        // 0: both sides share the amount for one; 2: the amount is for both already; 3: each side pays in full.
        Assert.Equal(["30.00", "30.00"], Allowed(Surgical(OneSideOnly, "1", "RT"), Surgical(OneSideOnly, "2", "LT")));
        Assert.Equal(["60.00"], Allowed(Surgical(BothSidesPriced, "1") with { Units = 2 }));
        Assert.Equal(["60.00", "60.00"], Allowed(Surgical(EachSide, "1", "RT"), Surgical(EachSide, "2", "LT")));

        // Under 3, both sides on one line are one procedure of 120.00, priced before the multiple surgery rule:
        // the other surgery, (2 + 1 + 0.5) x 30 = 105.00, is the one halved.
        Assert.Equal(["120.00", "52.50"], Allowed(Surgical(EachSide, "1") with { Units = 2 }, Surgical(SmallSurgery, "2")));
    }

    [Fact]
    [Trait("Req", "ADJ-10")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    public void A_side_entered_with_its_own_status_still_pairs_and_counts_in_each_total()
    {
        // The right side is not a qualifying participant's; the left side's status is unknown. Facility: 202.50 a side
        // at factor 30; the left side's qualifying estimate is 9 x 31 = 279.00 x 150 percent / 2 = 209.25.
        var encounter = Assert.IsType<Encounter>(Price(Request(Surgical(Surgery, "1", "RT"), Surgical(Surgery, "2", "LT") with { Qualifying = null })).Requested);
        Assert.Equal(
            [("1", false, "202.50"), ("2", false, "202.50"), ("2", true, "209.25")],
            encounter.Lines.SelectMany(l => l.Estimates.Select(e => (l.Line.Id, e.Qualifying!.Value, e.Amounts[AmountKind.Allowed].Show()))));

        // The right side counts in both totals, as it draws on both deductible balances.
        Assert.Equal(
            [(false, "405.00"), (true, "411.75")],
            encounter.Totals.Where(t => t.Kind == AmountKind.Allowed).Select(t => (t.Qualifying!.Value, t.Amount.Show())));
    }

    [Fact]
    [Trait("Req", "ADJ-01")]
    [Trait("Rule", "physician-fee-schedule.assistant")]
    public void An_assistants_lines_are_not_ranked_or_paired_with_the_surgeons()
    {
        // The surgeon's 270.00 in full; the assistant's 270.00 x 16 percent x 85 percent = 36.72, not halved as a second surgery.
        var one = Price(Request(Surgical(Surgery, "1"), Surgical(Surgery, "2", "AS"))).Requested;
        Assert.Equal(["270.00", "36.72"], one!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));

        // Both sides by each: the surgeon's 202.50 a side; the assistant's 202.50 x 16 percent x 85 percent = 27.54 a side.
        var both = Price(Request(Surgical(Surgery, "1", "RT"), Surgical(Surgery, "2", "LT"), Surgical(Surgery, "3", "RT", "AS"), Surgical(Surgery, "4", "LT", "AS"))).Requested;
        Assert.Equal(["202.50", "202.50", "27.54", "27.54"], both!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
    }

    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Req", "ENG-09")]
    public void Each_setting_total_counts_every_line()
    {
        // A line entered as facility, and one contractor priced in any setting: each setting's total names both.
        var encounter = Assert.IsType<Encounter>(Price(Request(
            Service(Visit) with { Qualifying = false },
            Service(Visit, "2") with { Qualifying = false, Setting = "facility" },
            Service(ByContractor, "3") with { Qualifying = false })).Requested);
        Assert.Equal(
            [("nonFacility", "1, 2", "3"), ("facility", "1, 2", "3")],
            encounter.Totals.Where(t => t.Kind == AmountKind.Allowed)
                .Select(t => (t.Setting!, string.Join(", ", t.Lines.Included), string.Join(", ", t.Lines.Excluded.Select(e => e.Line)))));
    }

    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    public void A_side_entered_with_its_own_setting_still_pairs()
    {
        // Non-facility, (5 + 4 + 1) x 30 = 300.00 x 150 percent / 2 = 225.00 for the left side.
        var encounter = Price(Request(Surgical(Surgery, "1", "RT"), Surgical(Surgery, "2", "LT") with { Setting = null })).Requested;
        Assert.Equal(["nonFacility 225.00", "facility 202.50", "facility 202.50"], encounter!.Lines[1].Estimates.Select(e => $"{e.Setting} {e.Amounts[AmountKind.Allowed].Show()}").Concat([$"facility {encounter.Lines[0].Estimates[0].Amounts[AmountKind.Allowed].Show()}"]));
    }

    [Theory]
    [Trait("Req", "CHG-01")]
    [Trait("Rule", "physician-fee-schedule.lesser-of")]
    // Each side's amount is 202.50 (Both_sides_pay_150_percent); the pair pays the lesser of 405.00 and the total charge.
    [InlineData(100, 250, "147.50", "202.50")] // 350.00 in all: the right side uses the left's 47.50 above its amount.
    [InlineData(150, 300, "202.50", "202.50")] // 450.00 is above 405.00.
    [InlineData(100, 100, "100.00", "100.00")]
    public void Both_sides_pay_the_lesser_of_their_total_charge(int right, int left, string rightAllowed, string leftAllowed)
    {
        var encounter = Price(Request(Surgical(Surgery, "1", "RT") with { Charge = right }, Surgical(Surgery, "2", "LT") with { Charge = left })).Requested;
        Assert.Equal([rightAllowed, leftAllowed], encounter!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Every_surgery_after_the_highest_pays_half()
    {
        // 270.00 in full; (2 + 1 + 0.5) x 30 = 105.00 halved to 52.50.
        var two = Price(Request(Surgical(SmallSurgery, "1"), Surgical(Surgery, "2"))).Requested;
        Assert.Equal(["52.50", "270.00"], two!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));

        // Three units: 105.00 + 52.50 + 52.50.
        Assert.Equal("210.00", Single(Surgical(SmallSurgery, "1") with { Units = 3 }).Amounts[AmountKind.Allowed].Show());

        // A bilateral pair ranks as one procedure of 405.00.
        var bilateral = Price(Request(Surgical(Surgery, "1", "RT"), Surgical(Surgery, "2", "LT"), Surgical(SmallSurgery, "3"))).Requested;
        Assert.Equal(["202.50", "202.50", "52.50"], bilateral!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
    }

    // Surgeries are ranked by their fee schedule amounts (chapter 12, 40.6.C.10), not by the share of split care or of two
    // surgeons that is paid of them (40.4, 40.8.C).
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    [Trait("Rule", "physician-fee-schedule.co-surgeons")]
    [Trait("Rule", "physician-fee-schedule.global-surgery")]
    public void Surgeries_rank_by_fee_schedule_amount_before_shares()
    {
        // 270.00 ranks above 105.00, so its postoperative share is paid in full, 270.00 x 20 percent = 54.00, and the other
        // is halved to 52.50. Ranked by the 54.00 share, the order would reverse: 105.00 and 27.00.
        Assert.Equal(["54.00", "52.50"], AllowedConfirming(Surgical(MajorSurgery, "1", PostoperativeOnly), Surgical(SmallSurgery, "2")));

        // Two surgeries of 270.00 tie, so the first entered pays in full: 270.00 x 62.5 percent = 168.75, and the other
        // 135.00. Ranked by the 168.75 share, the second would pay in full and the first 84.38.
        Assert.Equal(["168.75", "135.00"], AllowedConfirming(Surgical(MajorSurgery, "1", TwoSurgeons), Surgical(Surgery, "2")));
    }

    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    // Facility: the base (1 + 1 + 0) x 30 = 60.00, G0277 (2 + 2) x 30 = 120.00, G0281 (3 + 2) x 30 = 150.00 (synthetic rows).
    [InlineData(new[] { EndoscopyBase }, new[] { "60.00" })] // A base alone pays in full.
    [InlineData(new[] { EndoscopyBase, Endoscopy }, new[] { "0.00", "120.00" })] // With a member of its family, the base pays nothing (40.6.C.14).
    [InlineData(new[] { Endoscopy, LargeEndoscopy }, new[] { "60.00", "150.00" })] // The highest in full; the other what it adds to the base: 120.00 - 60.00.
    [InlineData(new[] { Endoscopy }, new[] { "120.00" })]
    public void Endoscopies_of_one_family_pay_what_each_adds_to_the_base(string[] codes, string[] expected)
    {
        var encounter = Price(Request([.. codes.Select((c, i) => Surgical(c, (i + 1).ToString(CultureInfo.InvariantCulture)))])).Requested;
        Assert.Equal(expected, encounter!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
    }

    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    // Each unit is an endoscopy of its own (chapter 12, 40.6.C): the highest unit pays in full, each other what it adds to
    // the base of 60.00. Units: G0277 at 120.00, G0281 at 150.00 (synthetic rows, as above).
    [InlineData(1, 2, "150.00", "120.00")] // 150.00 in full; the member's two units each add 120.00 - 60.00.
    [InlineData(2, 1, "240.00", "60.00")] // The larger's first unit 150.00 and its second 90.00; the member adds 60.00.
    public void Each_unit_of_an_endoscopy_is_ranked_and_reduced_on_its_own(int largeUnits, int memberUnits, string large, string member)
    {
        var encounter = Price(Request(Surgical(LargeEndoscopy, "1") with { Units = largeUnits }, Surgical(Endoscopy, "2") with { Units = memberUnits })).Requested;
        Assert.Equal([large, member], encounter!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));

        // One line of two units is a family too: 120.00 and what the second adds to the base, 60.00.
        Assert.Equal("180.00", Single(Surgical(Endoscopy, "1") with { Units = 2 }).Amounts[AmountKind.Allowed].Show());
    }

    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    // A technical component of 1 x 30 = 30.00: the second unit keeps 75 percent (22.50) or 80 percent (24.00).
    [InlineData(Cardiovascular, "52.50")]
    [InlineData(Ophthalmology, "54.00")]
    public void Diagnostic_tests_reduce_the_lesser_technical_component(string code, string expected) =>
        Assert.Equal(expected, Single(Imaged(code, "1", "TC") with { Units = 2 }).Amounts[AmountKind.Allowed].Show());

    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    // CR 7848 (Transmittal 1149, 2012-11-06): the reduction applies to the technical component, so a technical-only code
    // (PC/TC indicator 3) is reduced as a TC row is, and a professional-only code (indicator 2) is not reduced at all.
    // Synthetic rows at a factor of 30: technical only 1 x 30 = 30.00, its second unit 75 percent (22.50); professional
    // only (0.2 + 0.2) x 30 = 12.00 a unit, two units 24.00.
    [InlineData(CardiovascularTechnical, "52.50")]
    [InlineData(CardiovascularProfessional, "24.00")]
    public void A_diagnostic_test_is_reduced_by_what_its_PC_TC_indicator_says_it_is(string code, string expected) =>
        Assert.Equal(expected, Single(Imaged(code, "1") with { Units = 2 }).Amounts[AmountKind.Allowed].Show());

    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Req", "PS-05")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    // A global-only code (indicator 4) counts as its professional-only and technical-only codes (CR 7848), here with none
    // beside it in the file; a global row with no TC row cannot be split either. Neither is reduced on a guess, and the other
    // lines of the family, whose rank depends on it, are not either; the fee schedule amounts stand.
    [InlineData(CardiovascularGlobalOnly)]
    [InlineData(CardiovascularUnsplit)]
    public void A_diagnostic_test_that_cannot_be_split_into_its_components_is_not_reduced_on_a_guess(string code)
    {
        var single = Single(Imaged(code, "1") with { Units = 2 });
        Assert.Equal(ReasonCodes.NotImplementedInRelease, single.Amounts[AmountKind.Allowed].Show());
        Assert.Equal(AmountStatus.Available, single.Amounts[AmountKind.FeeSchedule].Status);

        var encounter = Price(Request(Imaged(code, "1"), Imaged(Cardiovascular, "2", "TC"))).Requested;
        Assert.All(encounter!.Lines, l => Assert.Equal(ReasonCodes.NotImplementedInRelease, l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
        Assert.All(encounter.Lines, l => Assert.Equal(CheckStatus.Skipped, Assert.Single(l.Estimates[0].Checks, c => c.Rule == "physician-fee-schedule.multiple-procedures").Status));

        // A professional component alone is not reduced (T1149, 7848.6), so its amount stands: (0.2 + 0.2) x 30 = 12.00.
        var professional = Price(Request(Imaged(code, "1"), Imaged(CardiovascularProfessional, "2"))).Requested!.Lines[1].Estimates[0];
        Assert.Equal("12.00", professional.Amounts[AmountKind.Allowed].Show());
        Assert.Equal(CheckStatus.Checked, Assert.Single(professional.Checks, c => c.Rule == "physician-fee-schedule.multiple-procedures").Status);
    }

    // CR 7848 (Transmittal 1149, 2012-11-06), "Sample Cardiovascular Payment Reduction": tests billed whole at $504.00 and
    // $213.00, with technical components of $427.00 and $148.00, pay $142 + $427 + (.75 x $148) = $680.00 of $717.00. Here
    // each is a code of its own (PC/TC indicator 4), split as requirement 7848.13 says into its professional and technical
    // codes, which CMS's file lists right after it and which add up to it (RVU27A.pdf, attachment A). Synthetic rows whose
    // relative values are the example's dollars, at a factor of 1.
    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    [InlineData(148, 0, "504.00", "176.00")]
    [InlineData(147, 0, ReasonCodes.NotImplementedInRelease, ReasonCodes.NotImplementedInRelease)] // Its codes do not add up to it.
    [InlineData(100, 48, ReasonCodes.NotImplementedInRelease, ReasonCodes.NotImplementedInRelease)] // Two technical codes: CMS does not say how the test ranks.
    public void A_test_billed_whole_by_its_own_code_is_split_into_the_codes_listed_after_it(int technical, int second, string first, string other)
    {
        static PhysicianRate Listed(int row, decimal work, decimal practice, string pctc) =>
            Rate("A", work, practice, practice, 0, pctc: pctc, multiple: "6") with { ConversionFactor = 1, Row = Row("rate_pfs", row) };
        List<(string, string, PhysicianRate)> rates =
        [
            (CardiovascularGlobalOnly, "", Listed(1, 77, 427, "4")),
            (CardiovascularTechnical, "", Listed(2, 0, 427, "3")),
            (CardiovascularProfessional, "", Listed(3, 77, 0, "2")),
            (Cardiovascular, "", Listed(4, 65, 148, "4")),
            (CardiovascularLarge, "", Listed(5, 0, technical, "3")),
        ];
        if (second > 0)
        {
            rates.Add((CardiovascularUnsplit, "", Listed(6, 0, second, "3")));
        }

        rates.Add((Ophthalmology, "", Listed(7, 65, 0, "2")));
        var world = World with { Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease(rates, [], Indices))) };
        var encounter = Price(Request(Imaged(CardiovascularGlobalOnly, "1"), Imaged(Cardiovascular, "2")), world).Requested!;
        Assert.Equal([first, other], encounter.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));

        // Alone, a test billed whole has nothing to rank against.
        Assert.Equal("213.00", Price(Request(Imaged(Cardiovascular, "1")), world).Requested!.Lines[0].Estimates[0].Amounts[AmountKind.Allowed].Show());

        // On an earlier claim that day it ranks by its technical code: 427.00 there keeps this line's at 75 percent.
        var linked = new LinkedLine(3, 1, CardiovascularGlobalOnly, Day, 1);
        var later = Price(Request(Imaged(CardiovascularTechnical, "1")) with { Linked = [linked] }, world).Requested!.Lines[0].Estimates[0];
        Assert.Equal("320.25", later.Amounts[AmountKind.Allowed].Show());
    }

    // T1149, 7848.5: the cardiovascular and ophthalmology reductions apply to separate claims for the same beneficiary,
    // billing provider NPI and date of service; 7848.7 and 7848.7.1 pay the highest technical component in full and 75
    // percent of each other cardiovascular one. In an uploaded file, earlier claims with the same patient and billing
    // provider are linked (EDI-14). Both technical components are 1 x 30 = 30.00, and the earlier claim's line, priced
    // first, keeps the full amount on a tie: this line keeps 75 percent, 22.50, so the two are 52.50.
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Req", "EDI-14")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void A_cardiovascular_technical_component_ranks_with_earlier_claims_for_the_same_patient_and_provider()
    {
        LineEstimate Priced(LineRequest line, params LinkedLine[] linked) => Price(Request(line) with { Linked = linked }).Requested!.Lines[0].Estimates[0];
        var line = Imaged(CardiovascularTechnical, "1");
        var earlier = new LinkedLine(3, 1, Cardiovascular, line.DateOfService, 1) { Modifiers = ["TC"] };

        var reduced = Priced(line, earlier);
        Assert.Equal("22.50", reduced.Amounts[AmountKind.Allowed].Show());
        Assert.Contains(reduced.Trace, s => s.Result.Name == "Technical component for one unit, claim 3 line 1" && s.Result.Value == 30m);
        Assert.Equal(CheckStatus.Checked, Assert.Single(reduced.Checks, c => c.Rule == "physician-fee-schedule.multiple-procedures").Status);

        // Another day, or a professional component only, is not ranked with it.
        Assert.Equal("30.00", Priced(line, earlier with { DateOfService = line.DateOfService.AddDays(1) }).Amounts[AmountKind.Allowed].Show());
        Assert.Equal("30.00", Priced(line, new LinkedLine(3, 1, CardiovascularProfessional, line.DateOfService, 1)).Amounts[AmountKind.Allowed].Show());

        // Ranking first, this line is paid in full; the earlier claim's line, priced before it, would be the one reduced.
        var first = Priced(Imaged(CardiovascularLarge, "1"), earlier);
        Assert.Equal("60.00", first.Amounts[AmountKind.Allowed].Show());
        var check = Assert.Single(first.Checks, c => c.Rule == "physician-fee-schedule.multiple-procedures");
        Assert.Equal(CheckStatus.PartiallyChecked, check.Status);
        Assert.Equal(
            "This line ranks above claim 3 line 1 in this file, on the same day: CMS would reduce the technical component there instead, which was estimated before this claim, in full.",
            Assert.Single(check.Reasons).Text);
    }

    // CR 7442 (Transmittal 995): the imaging reduction ranks services of the same rendering physician in the same session.
    // The file gives neither for an earlier claim, so an imaging line on its date is not ranked with it: said, not guessed.
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Req", "EDI-14")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Imaging_on_an_earlier_claim_the_same_day_is_said_never_ranked_on_a_guess()
    {
        var line = Imaged(Imaging, "1", "TC");
        var estimate = Price(Request(line) with { Linked = [new LinkedLine(3, 1, LargeImaging, line.DateOfService, 1) { Modifiers = ["TC"] }] }).Requested!.Lines[0].Estimates[0];
        Assert.Equal("27.90", estimate.Amounts[AmountKind.Allowed].Show());
        var check = Assert.Single(estimate.Checks, c => c.Rule == "physician-fee-schedule.multiple-procedures");
        Assert.Equal(CheckStatus.PartiallyChecked, check.Status);
        Assert.Equal(
            "Claim 3 line 1 in this file also had diagnostic imaging for this patient on this date. CMS ranks imaging only for the same rendering practitioner and session, which the file does not give, so this line is not ranked against earlier claims.",
            Assert.Single(check.Reasons).Text);
    }

    [Fact]
    [Trait("Req", "ENG-06")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    public void The_indicators_that_make_a_modifier_matter_are_asked_for_with_the_value()
    {
        var engine = new PricingEngine([new PhysicianSystem()]);
        IEnumerable<(string, string?, string?)> Modifiers(string code) => engine.Inputs(Line("1", code), World).Inputs
            .Where(n => n.Input == "modifiers").Select(n => (n.Rule!, n.Indicator?.Name, n.Indicator?.Value));
        Assert.Equal([("physician-fee-schedule.bilateral", "Bilateral indicator", "1")], Modifiers(Surgery));
        Assert.Equal([("physician-fee-schedule.bilateral", "Bilateral indicator", "3")], Modifiers(EachSide));

        // Under 0 and 2 a side changes nothing, so none is asked for.
        Assert.Equal([("physician-fee-schedule.formula", "PC/TC indicator", "1")], Modifiers(LargeImaging));
        Assert.Empty(Modifiers(BothSidesPriced));
    }

    // NCCI Policy Manual, 2027, chapter I, section V: with bilateral indicator 1 "a bilateral surgical procedure must be reported with
    // '1' unit of service and modifier" for both sides. RT and LT lines are 2 units, which a limit of 1 a day denies.
    [Fact]
    [Trait("Req", "ENG-06")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    public void Both_sides_are_advised_the_way_a_unit_limit_lets_them_be_paid()
    {
        var engine = new PricingEngine([new PhysicianSystem()]);
        (string Reason, string Choices) Advice(Snapshot data)
        {
            var need = Assert.Single(engine.Inputs(Line("1", Surgery), data).Inputs, n => n.Input == "modifiers");
            return (need.Reason, string.Join(' ', need.Choices));
        }

        var confirmed = World with { PaymentModifiers = Confirmed };
        Assert.Equal(($"If it was done on both sides, enter one line of 1 unit with modifier {Bilaterally}. Medicare pays 150 percent of the amount for the two.", $"{Bilaterally} LT RT"), Advice(confirmed));
        Assert.Equal(("If it was done on both sides, enter one line with RT and one with LT. Medicare pays 150 percent of the amount for the two.", "LT RT"), Advice(World));

        var limits = new UnitLimits(new Dictionary<string, UnitLimit> { [Surgery] = new(1, 2, "Synthetic", Row("edit_mue", 1)) }.ToFrozenDictionary(), false);
        var limited = World with { PractitionerUnitLimits = Dataset("ncci-mue-practitioner", Release(limits)) };
        Assert.DoesNotContain("RT", Advice(limited).Reason, StringComparison.Ordinal);

        // What the advice says is paid, and what it warns about is denied.
        var both = limited with { PaymentModifiers = Confirmed };
        Assert.Equal(["405.00"], Allowed(Price(Request(Surgical(Surgery, "1", Bilaterally)), both).Requested!));
        Assert.Equal(["0.00", "0.00"], Allowed(Price(Request(Surgical(Surgery, "1", "RT"), Surgical(Surgery, "2", "LT")), both).Requested!));
    }

    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Surgeries_entered_with_different_settings_rank_together()
    {
        // The facility surgery, 270.00, ranks first; the non-facility one, (2 + 1 + 0.5) x 30 = 105.00, is halved to 52.50.
        var encounter = Assert.IsType<Encounter>(Price(Request(Surgical(Surgery, "1"), Surgical(SmallSurgery, "2") with { Setting = "nonFacility" })).Requested);
        Assert.Equal(["facility 270.00", "nonFacility 52.50"], encounter.Lines.Select(l => $"{l.Estimates[0].Setting} {l.Estimates[0].Amounts[AmountKind.Allowed].Show()}"));

        // Every setting was entered: one total, as entered.
        Assert.Equal(
            [((string?)null, "322.50")],
            encounter.Totals.Where(t => t.Kind == AmountKind.Allowed).Select(t => (t.Setting, t.Amount.Show())));
    }

    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Surgeries_of_equal_amount_in_different_settings_rank_in_the_order_entered()
    {
        // Both 105.00 in either setting, with no charge: line 1 pays in full and line 2 half in both totals.
        var encounter = Assert.IsType<Encounter>(Price(Request(Surgical(SmallSurgery, "1"), Surgical(SmallSurgery, "2") with { Setting = "nonFacility" })).Requested);
        Assert.Equal(["105.00", "52.50"], encounter.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
        Assert.Equal(["157.50"], encounter.Totals.Where(t => t.Kind == AmountKind.Allowed).Select(t => t.Amount.Show()));
    }

    // "same individual NPI or the same Group NPI" (CR 7848), and for therapy the billing provider (CR 7050): a claim's lines
    // rank together whichever practitioner gave each. The other practitioner's share comes after the reduction. A surgery is
    // ranked with the same practitioner's only.
    [Theory]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    [InlineData(Therapy, Therapy)]
    [InlineData(CardiovascularLarge, CardiovascularTechnical)]
    public void Therapy_and_heart_tests_of_two_practitioners_on_one_claim_rank_together(string first, string second)
    {
        var one = AllowedOf(Imaged(first, "1"), Imaged(second, "2"));
        var two = AllowedOf(Imaged(first, "1") with { ProviderType = ProviderType.NursePractitioner }, Imaged(second, "2"));
        Assert.Equal(one[1], two[1]);
        Assert.True(decimal.Parse(two[1], CultureInfo.InvariantCulture) < decimal.Parse(AllowedOf(Imaged(second, "1"))[0], CultureInfo.InvariantCulture));
        Assert.Equal("270.00", AllowedOf(Surgical(Surgery, "1") with { ProviderType = ProviderType.NursePractitioner }, Surgical(Surgery, "2"))[1]);

        static string[] AllowedOf(params LineRequest[] lines) =>
            [.. Price(Request(lines)).Requested!.Lines.Select(l => Assert.Single(l.Estimates).Amounts[AmountKind.Allowed].Show())];
    }

    // Medicare pays the hospital for a test's technical component, so nothing of the clinician's lines is left to rank.
    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "physician-fee-schedule.hospital-patients")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Tests_with_nothing_for_the_clinician_rank_nothing()
    {
        var data = World with
        {
            Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate> { [Cardiovascular] = new("S", "5521", 100, 20, 20, null, Row("opps_rate", 1)) }.ToFrozenDictionary()))),
        };
        var line = Imaged(Cardiovascular, "1", "TC") with { Setting = "outpatientHospital" };
        Assert.Equal([ReasonCodes.MedicareDoesNotPay], Allowed(line));
        Assert.Equal([ReasonCodes.MedicareDoesNotPay, ReasonCodes.MedicareDoesNotPay], Allowed(line, line with { Id = "2" }));

        string[] Allowed(params LineRequest[] lines) =>
            [.. Price(Request(lines), data).Requested!.Lines.Select(l => Assert.Single(l.Estimates).Amounts[AmountKind.Allowed].Show())];
    }

    // With earlier rates the lines see what they see on a date with rates: a service whose price is the contractor's, or
    // whose ZIP code is not listed, still ranks with the others, so none of those has an amount.
    [Theory]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "ENG-12")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    [InlineData(false)]
    [InlineData(true)]
    public void A_line_earlier_rates_cannot_price_still_ranks_with_the_others(bool unlisted)
    {
        var engine = new PricingEngine([new PhysicianSystem()]);
        var other = unlisted ? Surgical(SmallSurgery, "2") with { Zip = Zip('9') } : Surgical(ContractorZeroDay, "2");
        var (loaded, earlier) = LastDayAndAfter(engine, World, Surgical(SmallSurgery, "1") with { Zip = Listed }, other);
        Assert.Equal(ReasonCodes.LinkedLineUnavailable, loaded[0]);
        Assert.Equal(loaded[0], earlier[0]);

        // On its own it has its amount.
        var alone = LastDayAndAfter(engine, World, Surgical(SmallSurgery, "1") with { Zip = Listed });
        Assert.Equal(["106.50"], alone.Loaded);
        Assert.Equal(alone.Loaded, alone.Earlier);
    }

    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void A_surgery_whose_rank_depends_on_another_lines_unentered_setting_is_not_priced()
    {
        // Facility, both 270.00: line 1, billed higher, ranks first and line 2 is halved to 135.00. Non-facility, line 2's
        // 300.00 ranks first, so line 1 would be halved: its amount depends on line 2's setting, not on the visit's.
        var encounter = Assert.IsType<Encounter>(Price(Request(
            Surgical(Surgery, "1") with { Charge = 500 },
            Surgical(Surgery, "2") with { Setting = null, Charge = 400 },
            Service(Visit, "3") with { Qualifying = false })).Requested);
        var first = encounter.Lines[0].Estimates[0].Amounts[AmountKind.Allowed];
        Assert.Equal(AmountStatus.Unavailable, first.Status);
        Assert.Equal((ReasonCodes.DependsOnLines, "line 2"), (first.Reason!.Code, first.Reason.Details["lines"]));
        Assert.Equal(["nonFacility 300.00", "facility 135.00"], encounter.Lines[1].Estimates.Select(e => $"{e.Setting} {e.Amounts[AmountKind.Allowed].Show()}"));

        // Nothing from one combination stands for the line: its charge is not compared, and no limiting charge is shown.
        var unassigned = Assert.IsType<Encounter>(Price(Request(
            Surgical(Surgery, "1") with { Charge = 500, Participation = Participation.NonAssigned },
            Surgical(Surgery, "2") with { Setting = null, Charge = 400, Participation = Participation.NonAssigned })).Requested).Lines[0].Estimates[0];
        Assert.Equal(ChargeStatus.NotCompared, unassigned.Facts.ChargeReview.Status);
        Assert.Null(unassigned.Facts.ChargeReview.LimitingCharge);
        Assert.DoesNotContain(ReasonCodes.LimitingCharge, unassigned.Facts.Labels.Codes());

        // Capped at its charge of 100.00 either way, the amount stands; what the charge is compared with does not.
        var capped = Assert.IsType<Encounter>(Price(Request(
            Surgical(Surgery, "1") with { Charge = 100, Participation = Participation.NonAssigned },
            Surgical(Surgery, "2") with { Setting = null, Charge = 90, Participation = Participation.NonAssigned })).Requested).Lines[0].Estimates[0];
        Assert.Equal(AmountStatus.Available, capped.Amounts[AmountKind.Allowed].Status);
        Assert.Equal((ChargeStatus.NotCompared, ReasonCodes.DependsOnLines), (capped.Facts.ChargeReview.Status, capped.Facts.ChargeReview.Reason.Code));
        Assert.DoesNotContain(ReasonCodes.LimitingCharge, capped.Facts.Labels.Codes());
        Assert.Contains(ReasonCodes.DependsOnLines, capped.Facts.Labels.Codes());
    }

    [Fact]
    [Trait("Req", "PS-04")]
    public void A_setting_entered_on_one_line_alone_is_not_a_combination_of_its_own()
    {
        // Line 2's setting is not one of the fee schedule's: it is not priced, and the totals stay those of line 1.
        var encounter = Assert.IsType<Encounter>(Price(Request(Service(Visit) with { Qualifying = false }, Service(Visit, "2") with { Qualifying = false, Setting = "office" })).Requested);
        Assert.Equal(["nonFacility", "facility"], encounter.Totals.Where(t => t.Kind == AmountKind.Allowed).Select(t => t.Setting!));
        Assert.All(encounter.Totals, t => Assert.DoesNotContain("1, 1", string.Join(", ", t.Lines.Included)));
    }

    [Fact]
    [Trait("Req", "ADJ-10")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void A_surgery_whose_status_is_unknown_ranks_with_one_whose_status_was_entered()
    {
        // The second surgery's qualifying estimate, (2 + 1 + 0.5) x 31 = 108.50, ranks after the first's 270.00 and is halved.
        var encounter = Assert.IsType<Encounter>(Price(Request(Surgical(Surgery, "1"), Surgical(SmallSurgery, "2") with { Qualifying = null })).Requested);
        Assert.Equal(
            [("1", false, "270.00"), ("2", false, "52.50"), ("2", true, "54.25")],
            encounter.Lines.SelectMany(l => l.Estimates.Select(e => (l.Line.Id, e.Qualifying!.Value, e.Amounts[AmountKind.Allowed].Show()))));
        Assert.Equal(
            [(false, "322.50"), (true, "324.25")],
            encounter.Totals.Where(t => t.Kind == AmountKind.Allowed).Select(t => (t.Qualifying!.Value, t.Amount.Show())));
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Surgeries_of_equal_amount_rank_by_charge()
    {
        // Both 105.00; the one billed higher pays in full (chapter 12, 40.6.C.15), the other 52.50.
        var encounter = Price(Request(Surgical(SmallSurgery, "1") with { Charge = 100 }, Surgical(SmallSurgery, "2") with { Charge = 200 })).Requested;
        Assert.Equal(["52.50", "105.00"], encounter!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    [Trait("Rule", "physician-fee-schedule.global-surgery")]
    public void Surgeries_on_one_day_rank_together_in_any_session_except_a_return_to_the_operating_room()
    {
        // Chapter 12, 40.6.A: the same session or the same day. 270.00 in full; 105.00 halved to 52.50.
        var apart = Price(Request(Surgical(SmallSurgery, "1") with { Session = "a" }, Surgical(Surgery, "2") with { Session = "b" })).Requested;
        Assert.Equal(["52.50", "270.00"], apart!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));

        // 40.4.C and 40.6.D: a return the same day for complications is priced by the complications rule alone, 270.00 x 70 percent,
        // and the multiple surgery rule does not also apply, to it or to the first surgery.
        Assert.Equal(["105.00", "189.00"], AllowedConfirming(Surgical(SmallSurgery, "1") with { Session = "a" }, Surgical(MajorSurgery, "2", Returned) with { Session = "b" }));
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void A_missing_multiple_surgery_share_withholds_only_the_amounts_it_reduces()
    {
        var world = World with { Policy = new Policy([.. World.Policy.Parameters.Where(p => p.Name != "pfs-multiple-surgery")]) };
        var two = Assert.IsType<Encounter>(Price(Request(Surgical(SmallSurgery, "1"), Surgical(Surgery, "2")), world).Requested);
        Assert.Equal(["105.00", "270.00"], two.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.FeeSchedule].Show()));
        Assert.All(two.Lines, l => Assert.Equal(ReasonCodes.NoDataForDate, l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
        Assert.All(two.Lines, l => Assert.Equal(CheckStatus.Skipped, Assert.Single(l.Estimates[0].Checks, c => c.Rule == "physician-fee-schedule.multiple-procedures").Status));

        // One surgery alone is reduced by nothing, so it is priced in full, with its units entered or not.
        foreach (var units in new decimal?[] { 1, null })
        {
            var alone = Assert.IsType<Encounter>(Price(Request(Surgical(Surgery, "1") with { Units = units }), world).Requested).Estimate();
            Assert.Equal("270.00", alone.Amounts[AmountKind.Allowed].Show());
        }
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void The_sixth_surgery_is_paid_by_report()
    {
        var lines = Enumerable.Range(1, 6).Select(i => Surgical(SmallSurgery, i.ToString(CultureInfo.InvariantCulture))).ToArray();
        var encounter = Price(Request(lines)).Requested;
        Assert.Equal(ReasonCodes.ByReport, encounter.Estimate("6").Amounts[AmountKind.Allowed].Show());

        // A visit ranked with them from 2027 is no surgery (40.6.C.12): with five 0-day procedures, none is the sixth.
        // Nonfacility: the visit 108.00 in full, each procedure (2 + 1 + 0.5) x 30 = 105.00 at half.
        Assert.Equal(["108.00", "52.50", "52.50", "52.50", "52.50", "52.50"], SameDay("2027-01-15", [Apart], [.. Enumerable.Repeat(MinorProcedure, 5)]));
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Both_sides_on_one_line_rank_at_their_150_percent()
    {
        // Facility: 1.17 x 30 = 35.10 a side, 52.65 for both on one line (40.7.C), below the other surgery's
        // (2 + 1 + 0.5) x 30 = 105.00. That pays in full; both sides half, 26.325 rounded to 26.33 (40.6.C.16).
        Assert.Equal(["26.33", "105.00"], AllowedConfirming(Surgical(OddCentSides, "1", Bilaterally), Surgical(SmallSurgery, "2")));
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Without_a_contractor_fee_for_one_surgery_the_others_of_the_day_are_not_ranked()
    {
        // The status C surgery has no amount to rank by, so the other is withheld rather than paid in full.
        var lines = Assert.IsType<Encounter>(Price(Request(Surgical(ContractorZeroDay, "1") with { Zip = Listed }, Surgical(SmallSurgery, "2") with { Zip = Listed })).Requested).Lines;
        Assert.Equal(ReasonCodes.LinkedLineUnavailable, lines[1].Unavailable?.Code ?? lines[1].Estimates[0].Amounts[AmountKind.Allowed].Show());
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Imaging_reduces_the_lesser_technical_and_professional_components()
    {
        // G0279 is 2.6 x 30 = 78.00, its technical component 1.85 x 30 = 55.50 and so its professional one 22.50.
        // G0278 is 1.25 x 30 = 37.50: technical 0.93 x 30 = 27.90, less half (13.95); professional 9.60, less 5 percent (0.48).
        var encounter = Price(Request(Imaged(Imaging, "1"), Imaged(LargeImaging, "2"))).Requested;
        Assert.Equal(["23.07", "78.00"], encounter!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));

        // Different sessions reduce nothing.
        var apart = Price(Request(Imaged(Imaging, "1") with { Session = "a" }, Imaged(LargeImaging, "2") with { Session = "b" })).Requested;
        Assert.Equal(["37.50", "78.00"], apart!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
    }

    // Chapter 13, 20.2.4 to 20.2.6: 15, 20 and 10 percent less for the technical component, billed alone or within the whole
    // service. G0278 is 37.50 with a technical component of 27.90; G0279 is 78.00 with one of 55.50, capped at 1.55 x 30 =
    // 46.50 when billed alone. The reduction comes first, so the cap takes the lesser of it and the reduced amount.
    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.older-imaging")]
    [InlineData(Imaging, "FX", "31.92")] // 27.90 - 22.32 = 5.58 less.
    [InlineData(Imaging, "FY", "34.71")] // 27.90 - 25.11 = 2.79 less.
    [InlineData(Imaging, "CT", "33.32")] // 27.90 x 0.85 = 23.715, so 27.90 - 23.72 = 4.18 less.
    [InlineData(LargeImaging, "FX", "66.90")] // 55.50 - 44.40 = 11.10 less.
    [InlineData(Imaging, "FX,TC", "22.32")]
    [InlineData(Imaging, "FY,TC", "25.11")]
    [InlineData(LargeImaging, "FX,TC", "44.40")] // Below the cap.
    [InlineData(LargeImaging, "FY,TC", "46.50")] // 49.95, capped.
    [InlineData(Imaging, "FX,FY", ReasonCodes.ModifiersConflict)]
    public void Imaging_on_older_equipment_pays_less_for_its_technical_part(string code, string modifiers, string allowed)
    {
        var estimate = Single(Imaged(code, "1", modifiers.Split(',')));
        Assert.Equal(allowed, estimate.Amounts[AmountKind.Allowed].Show());
        Assert.Equal(CheckStatus.Checked, estimate.Checks.Single(c => c.Rule == "physician-fee-schedule.modifiers").Status);
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.older-imaging")]
    public void The_older_equipment_reduction_comes_before_the_one_for_several_images()
    {
        // G0278 with CT is 37.50 - 4.18 = 33.32: technical 23.72, less half (11.86); professional 9.60, less 5 percent (0.48).
        Assert.Equal(["20.98", "78.00"], Allowed(Imaged(Imaging, "1", "CT"), Imaged(LargeImaging, "2")));

        // Two units of the technical component: 2 x 27.90 x 0.8 = 44.64, 22.32 each, and half of the second.
        Assert.Equal("33.48", Allowed(Imaged(Imaging, "1", "FX", "TC") with { Units = 2 })[0]);
    }

    // The visit has no technical component: what the modifier means there is not known, and is said.
    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "physician-fee-schedule.older-imaging")]
    public void An_older_equipment_modifier_on_a_service_without_a_technical_part_is_reported()
    {
        var estimate = Single(Imaged(Visit, "1", "FX"));
        Assert.Equal(Single(Imaged(Visit, "1")).Show(), estimate.Show());
        Assert.Equal(CheckStatus.PartiallyChecked, estimate.Checks.Single(c => c.Rule == "physician-fee-schedule.modifiers").Status);
    }

    // Claims Processing Manual, chapter 1, 60.4.2 (GX and GY: denied, the patient liable) and 60.5 (GZ: denied, group code CO,
    // the provider liable).
    [Theory]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "common.coverage-modifiers")]
    [InlineData("GZ", 100, "0.00", "and the patient cannot be billed for it.")]
    [InlineData("GY", 100, "100.00", "and the patient owes your charge.")]
    [InlineData("GX", 100, "100.00", "and the patient owes your charge.")]
    [InlineData("GX,GY", 100, "100.00", "and the patient owes your charge.")]
    [InlineData("GY,GZ", 100, "0.00", "and the patient cannot be billed for it.")]
    [InlineData("GZ", null, "0.00", "and the patient cannot be billed for it.")]
    [InlineData("GY", null, ReasonCodes.ChargeOwed, "and the patient owes your charge.")]
    public void A_modifier_that_says_medicare_does_not_cover_a_line_denies_it(string modifiers, int? charge, string patient, string says)
    {
        var line = Imaged(Visit, "1", modifiers.Split(',')) with { Charge = charge };
        var estimate = Single(line);
        Assert.Equal([Single(Imaged(Visit, "1")).Show()[0], "0.00", "0.00", patient], estimate.Show());
        var why = Assert.Single(estimate.Attention, a => a.Reason.Code == ReasonCodes.ModifierDenied);
        Assert.EndsWith(says, why.Reason.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(estimate.Attention, a => a.Reason.Code == ReasonCodes.NotImplementedInRelease);
    }

    // Nothing the line lacks matters then: no ZIP code, contractor's price or paid status is asked for.
    [Theory]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "common.coverage-modifiers")]
    [InlineData(NotCovered)]
    [InlineData(ByContractor)]
    [InlineData(Bundled)]
    public void A_line_its_modifier_denies_needs_no_rate(string code)
    {
        var estimate = Single(Imaged(code, "1", "GY") with { Charge = 100 });
        Assert.Equal([ReasonCodes.ModifierDenied, "0.00", "0.00", "100.00"], estimate.Show());
        Assert.Equal([ReasonCodes.ModifierDenied], estimate.Attention.Select(a => a.Reason.Code).Distinct());
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "common.coverage-modifiers")]
    public void A_denied_line_is_in_no_rule_across_lines()
    {
        // The larger surgery is denied, so the smaller one ranks first and is paid in full.
        var alone = Single(Surgical(SmallSurgery, "1")).Amounts[AmountKind.Allowed].Show();
        Assert.Equal([alone, "0.00"], Allowed(Surgical(SmallSurgery, "1"), Surgical(MajorSurgery, "2", "GZ")));
    }

    // They identify the service or the notice, and no source gives them an amount (chapter 1, 60.4.2; chapter 5, 10.3).
    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "common.coverage-modifiers")]
    public void Modifiers_that_change_no_amount_are_read()
    {
        var plain = Single(Imaged(Visit, "1"));
        foreach (var modifier in (string[])["GA", "KX"])
        {
            var estimate = Single(Imaged(Visit, "1", modifier));
            Assert.Equal(plain.Show(), estimate.Show());
            Assert.Equal(CheckStatus.Checked, estimate.Checks.Single(c => c.Rule == "physician-fee-schedule.modifiers").Status);
            Assert.Equal(modifier == "GA", estimate.Attention.Any(a => a.Reason.Code == ReasonCodes.DenialExpected));
        }

        // GL and EY are read on equipment only.
        foreach (var modifier in (string[])["ET", "EY", "GL"])
        {
            var estimate = Single(Imaged(Visit, "1", modifier));
            Assert.Equal(plain.Show(), estimate.Show());
            Assert.Equal(CheckStatus.PartiallyChecked, estimate.Checks.Single(c => c.Rule == "physician-fee-schedule.modifiers").Status);
        }
    }

    // Change request 7747, requirement 7747.4: services of one day are taken as one session "unless the provider has used"
    // the modifier for a distinct service "to indicate multiple sessions, in which case the reduction does not apply".
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Imaging_with_the_confirmed_modifier_for_a_distinct_service_is_not_reduced_and_says_so()
    {
        var world = World with { PaymentModifiers = new Dictionary<string, IReadOnlyList<string>>(Confirmed) { ["distinct-service"] = [LevelOneShaped] } };
        var marked = Price(Request(Imaged(Imaging, "1", LevelOneShaped), Imaged(LargeImaging, "2")), world).Requested!;
        Assert.Equal(["37.50", "78.00"], marked.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
        Assert.Contains(ReasonCodes.SeparateImagingSession, marked.Estimate("1").Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.SeparateImagingSession, marked.Estimate("2").Facts.Labels.Codes());

        // The services without it are still one session: with a third, the lesser two of them rank as before.
        var three = Price(Request(Imaged(Imaging, "1"), Imaged(LargeImaging, "2"), Imaged(Imaging, "3", LevelOneShaped)), world).Requested!;
        Assert.Equal(["23.07", "78.00", "37.50"], three.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));

        // A surgery with it ranks with the day's others (chapter 12, 40.6.A), priced and without the label.
        var surgeries = Price(Request(Surgical(SmallSurgery, "1", LevelOneShaped), Surgical(MajorSurgery, "2")), world).Requested!;
        Assert.Equal(Allowed(Surgical(SmallSurgery, "1"), Surgical(MajorSurgery, "2")), surgeries.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
        Assert.DoesNotContain(ReasonCodes.SeparateImagingSession, surgeries.Estimate("1").Facts.Labels.Codes());
        Assert.Equal(CheckStatus.Checked, Assert.Single(surgeries.Estimate("1").Checks, c => c.Rule == "physician-fee-schedule.modifiers").Status);
    }

    // XE, XP, XS and XU only answer a code pair edit, which the edits check reads. For imaging, change request 7747 does not
    // name them, so whether the service was in a session of its own is said to be unchecked.
    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.modifiers")]
    [InlineData(MajorSurgery, CheckStatus.Checked)]
    [InlineData(Imaging, CheckStatus.PartiallyChecked)]
    public void A_level_ii_modifier_for_a_separate_service_leaves_the_modifiers_checked_except_for_imaging(string code, CheckStatus expected)
    {
        var codes = World.Codes.Releases[0].Data;
        var world = World with { Codes = Dataset("hcpcs", Release(new CodeSet(codes.Codes.Values, [.. codes.Modifiers.Values, Code("XS")]))) };
        var estimate = Price(Request(Imaged(code, "1", "XS")), world).Requested!.Estimate();
        Assert.Equal(expected, Assert.Single(estimate.Checks, c => c.Rule == "physician-fee-schedule.modifiers").Status);
    }

    // A line refused for its input is still billed: CR 7442 ranks every imaging service of the session, so a line whose
    // rank depends on it is withheld (ENG-11), as with any linked line that has no amount, rather than priced in full.
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void A_line_refused_for_its_input_withholds_the_lines_ranked_with_it()
    {
        var encounter = Price(Request(Imaged(LargeImaging, "1", "TC", "ZZ"), Imaged(Imaging, "2", "TC"))).Requested!;
        Assert.Equal(ReasonCodes.ModifierUnknown, encounter.Lines[0].Unavailable!.Code);
        var dependent = encounter.Lines[1].Estimates[0].Amounts[AmountKind.Allowed];
        Assert.Equal(ReasonCodes.LinkedLineUnavailable, dependent.Show());
        Assert.Equal("It depends on line 1, which is unavailable.", dependent.Reason!.Text);

        // Not ranked with it, as in another session, the line stands: 0.93 x 30 = 27.90.
        var apart = Price(Request(Imaged(LargeImaging, "1", "TC", "ZZ") with { Session = "a" }, Imaged(Imaging, "2", "TC") with { Session = "b" })).Requested!;
        Assert.Equal("27.90", apart.Lines[1].Estimates[0].Amounts[AmountKind.Allowed].Show());
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.imaging-cap")]
    public void The_OPPS_amount_caps_imaging()
    {
        // 55.50 against (0 + 1.5 + 0.05) x 30 = 46.50.
        var estimate = Single(Imaged(LargeImaging, "1", "TC"));
        Assert.Equal(["55.50", "46.50"], [estimate.Amounts[AmountKind.FeeSchedule].Show(), estimate.Amounts[AmountKind.Allowed].Show()]);

        // For a qualifying participant, both at its factor: 1.85 x 31 = 57.35 against 1.55 x 31 = 48.05.
        var qualifying = Single(Imaged(LargeImaging, "1", "TC") with { Qualifying = true });
        Assert.Equal(["57.35", "48.05"], [qualifying.Amounts[AmountKind.FeeSchedule].Show(), qualifying.Amounts[AmountKind.Allowed].Show()]);
    }

    [Fact]
    [Trait("Req", "ADJ-01")]
    [Trait("Rule", "physician-fee-schedule.imaging-cap")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Each_unit_of_an_imaging_line_is_capped_after_its_own_reduction()
    {
        // CR 7848, 7848.14: apply the reduction, then compare each reduced service with the OPPS amount. One unit is
        // 55.50, the next 50 percent of it, 27.75; each against (0 + 1.5 + 0.05) x 30 = 46.50 gives 46.50 + 27.75 = 74.25,
        // as two lines of one unit each do, not 83.25 against 93.00.
        var twoUnits = Single(Imaged(LargeImaging, "1", "TC") with { Units = 2 });
        Assert.Equal("74.25", twoUnits.Amounts[AmountKind.Allowed].Show());
        var twoLines = Assert.IsType<Encounter>(Price(Request(Imaged(LargeImaging, "1", "TC"), Imaged(LargeImaging, "2", "TC"))).Requested).Lines;
        Assert.Equal(["46.50", "27.75"], twoLines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Both_sides_paid_as_one_code_are_one_diagnostic_service()
    {
        // RVU file layout, bilateral surgery indicator: under 0 and 2 both sides are paid "100% of the fee schedule amount
        // for a single code", 37.50: technical component 27.90, professional 9.60. Alone, the pair is one service and
        // nothing of it is reduced.
        Assert.Equal(["18.75", "18.75"], Allowed(Imaged(ImagingOneCode, "1", "RT"), Imaged(ImagingOneCode, "2", "LT")));
        Assert.Equal(["18.75", "18.75"], Allowed(Imaged(ImagingBothSides, "1", "RT"), Imaged(ImagingBothSides, "2", "LT")));
        Assert.Equal(["37.50"], Allowed(Imaged(ImagingBothSides, "1") with { Units = 2 }));

        // Below G0279 (78.00, technical 55.50, professional 22.50), the pair is reduced once, as one service: the
        // technical 27.90 less half, 13.95, and the professional 9.60 less 5 percent, 0.48, leave 23.07 of 37.50. The right
        // side takes the rounded half of each reduction, 6.98 and 0.24; the left the rest, 6.97 and 0.24.
        Assert.Equal(["11.53", "11.54", "78.00"], Allowed(Imaged(ImagingBothSides, "1", "RT"), Imaged(ImagingBothSides, "2", "LT"), Imaged(LargeImaging, "3")));
        Assert.Equal(["11.53", "11.54", "78.00"], Allowed(Imaged(ImagingOneCode, "1", "RT"), Imaged(ImagingOneCode, "2", "LT"), Imaged(LargeImaging, "3")));
        Assert.Equal(["23.07", "78.00"], Allowed(Imaged(ImagingBothSides, "1") with { Units = 2 }, Imaged(LargeImaging, "2")));
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Each_side_paid_in_full_is_its_own_diagnostic_service()
    {
        // Under bilateral indicator 3 each side is paid in full (RVU file layout), so a line for both sides is two services:
        // below G0279, each loses 13.95 and 0.48, 75.00 - 28.86 = 46.14, as RT and LT lines of 23.07 each do.
        Assert.Equal(["46.14", "78.00"], AllowedConfirming(Imaged(ImagingEachSide, "1", Bilaterally), Imaged(LargeImaging, "2")));
        Assert.Equal(["23.07", "23.07", "78.00"], AllowedConfirming(Imaged(ImagingEachSide, "1", "RT"), Imaged(ImagingEachSide, "2", "LT"), Imaged(LargeImaging, "3")));
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Both_therapy_sides_paid_as_one_code_are_one_service()
    {
        // Under bilateral indicator 0, an RT and LT pair is paid as one code, (0.2 + 0.3 + 0.01) x 30 = 15.30, 7.65 a side.
        // Ranked first, nothing of it is reduced; G0283 after it pays (0.2 + 0.15 + 0.01) x 30 = 10.80.
        Assert.Equal(["7.65", "7.65", "10.80"], Allowed(Imaged(TherapyOneCode, "1", "RT"), Imaged(TherapyOneCode, "2", "LT"), Imaged(Therapy, "3")));

        // After G0283, the pair is reduced once: 15.30 - 10.80 = 4.50, 2.25 a side.
        Assert.Equal(["15.30", "5.40", "5.40"], Allowed(Imaged(Therapy, "1"), Imaged(TherapyOneCode, "2", "RT"), Imaged(TherapyOneCode, "3", "LT")));
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public void Therapy_units_after_the_first_pay_half_their_practice_expense()
    {
        // One unit: (0.2 + 0.3 + 0.01) x 30 = 15.30; another: (0.2 + 0.15 + 0.01) x 30 = 10.80.
        var estimate = Single(Service(Therapy) with { Units = 2, Qualifying = false, Setting = "nonFacility" });
        Assert.Equal(["30.60", "26.10"], [estimate.Amounts[AmountKind.FeeSchedule].Show(), estimate.Amounts[AmountKind.Allowed].Show()]);
    }

    [Theory]
    [Trait("Req", "ADJ-01")]
    [Trait("Rule", "physician-fee-schedule.practitioner")]
    [InlineData(ProviderType.NursePractitioner, "91.80")]
    [InlineData(ProviderType.ClinicalSocialWorker, "81.00")]
    [InlineData(ProviderType.CertifiedNurseMidwife, "108.00")]
    [InlineData(ProviderType.ClinicalPsychologist, "108.00")]
    [InlineData(ProviderType.MarriageAndFamilyTherapist, "81.00")]
    [InlineData(ProviderType.MentalHealthCounselor, "81.00")]
    public void Other_practitioners_are_paid_a_share(ProviderType type, string expected)
    {
        var estimate = Single(Service(Visit) with { ProviderType = type, Setting = "nonFacility", Qualifying = false });
        Assert.Equal(expected, estimate.Amounts[AmountKind.Allowed].Show());
        Assert.DoesNotContain(ReasonCodes.DefaultPractitioner, estimate.Facts.Labels.Codes());
    }

    [Fact]
    [Trait("Req", "ADJ-01")]
    [Trait("Rule", "physician-fee-schedule.assistant")]
    public void An_assistant_at_surgery_is_paid_16_percent_and_a_practitioner_85_percent_of_that()
    {
        // 270.00 x 16 percent = 43.20, x 85 percent = 36.72.
        Assert.Equal("36.72", Single(Surgical(Surgery, "1", "AS")).Amounts[AmountKind.Allowed].Show());

        var documented = Single(Surgical(SmallSurgery, "1", "AS"));
        Assert.Equal("14.28", documented.Amounts[AmountKind.Allowed].Show());
        Assert.Contains(ReasonCodes.AssistantDocumentation, documented.Facts.Labels.Codes());

        var never = Single(Surgical(NoAssistant, "1", "AS") with { Charge = 50 });
        Assert.Equal(["0.00", ReasonCodes.MedicareDoesNotPay], [never.Amounts[AmountKind.MedicarePayment].Show(), never.Facts.ChargeReview.Reason.Code]);
    }

    [Fact]
    [Trait("Req", "ADJ-02")]
    [Trait("Rule", "physician-fee-schedule.participation")]
    public void A_provider_who_does_not_participate_is_paid_95_percent()
    {
        var estimate = Single(Service(Visit) with { Participation = Participation.NonParticipating, Setting = "nonFacility", Qualifying = false });
        Assert.Equal("102.60", estimate.Amounts[AmountKind.Allowed].Show());
        Assert.DoesNotContain(ReasonCodes.DefaultAssignment, estimate.Facts.Labels.Codes());
    }

    [Fact]
    [Trait("Req", "ADJ-02")]
    [Trait("Req", "ADJ-08")]
    [Trait("Req", "CHG-01")]
    [Trait("Rule", "physician-fee-schedule.limiting-charge")]
    public void Not_assigned_the_patient_owes_up_to_the_limiting_charge()
    {
        // 102.60 allowed; limiting charge 102.60 x 115 percent = 117.99. Medicare: 102.60 less 20.52 coinsurance is 82.08,
        // less 1.64 sequestration is 80.44. The patient owes up to 117.99 - 80.44 = 37.55.
        var request = Request(Service(Visit, charge: 130) with { Participation = Participation.NonAssigned, Setting = "nonFacility", Qualifying = false }).With(DeductibleStatus.Met);
        var estimate = Assert.IsType<Encounter>(Price(request).Requested).Estimate();
        Assert.Equal(["108.00", "102.60", "80.44", "37.55"], estimate.Show());
        Assert.Equal((ChargeStatus.AboveLimitingCharge, 117.99m), (estimate.Facts.ChargeReview.Status, estimate.Facts.ChargeReview.LimitingCharge));
        Assert.Contains(ReasonCodes.LimitingCharge, estimate.Facts.Labels.Codes());

        var within = Assert.IsType<Encounter>(Price(request with { Lines = [request.Lines[0] with { Charge = 110 }] }).Requested).Estimate();
        Assert.Equal((ChargeStatus.AboveFeeSchedule, "29.56"), (within.Facts.ChargeReview.Status, within.Amounts[AmountKind.PatientResponsibility].Show()));
    }

    // The non-participating amount is rounded to the cent before the limiting charge is taken of it. CMS's payment amount
    // file layout describes one multiplication by 109.25 percent (PF27PA, retrieved 2026-12-16), but the limiting charges in
    // Medicare contractors' published fee schedules follow the rounded chain (WPS for Iowa and First Coast for Florida,
    // checked 2026-12-16).
    [Fact]
    [Trait("Req", "ADJ-02")]
    [Trait("Rule", "physician-fee-schedule.limiting-charge")]
    public void The_limiting_charge_is_taken_of_the_rounded_non_participating_amount()
    {
        // The right side of the bilateral pair above is 26.33: 95 percent is 25.0135, rounded 25.01, and 115 percent of that
        // is 28.7615, so 28.76. One multiplication, 26.33 x 109.25 percent = 28.765525, would give 28.77.
        var pair = Price(Request(Surgical(OddCentSides, "1", "RT") with { Participation = Participation.NonAssigned, Qualifying = false, Charge = 30 }, Surgical(OddCentSides, "2", "LT") with { Participation = Participation.NonAssigned, Qualifying = false, Charge = 30 })).Requested;
        var right = pair!.Lines[0].Estimates[0];
        Assert.Equal(("25.01", 28.76m), (right.Amounts[AmountKind.Allowed].Show(), right.Facts.ChargeReview.LimitingCharge));
    }

    [Fact]
    [Trait("Req", "ADJ-02")]
    [Trait("Rule", "physician-fee-schedule.participation")]
    public void A_practitioner_whose_claims_are_assigned_cannot_be_unassigned()
    {
        Assert.Equal(ReasonCodes.InputInvalid, Single(Service(Visit) with { ProviderType = ProviderType.NursePractitioner, Participation = Participation.NonAssigned, Setting = "nonFacility", Qualifying = false })
            .Amounts[AmountKind.FeeSchedule].Show());

        // Modifier AS alone names such a practitioner.
        Assert.Equal(ReasonCodes.InputInvalid, Single(Surgical(Surgery, "1", "AS") with { Participation = Participation.NonAssigned }).Amounts[AmountKind.FeeSchedule].Show());
    }

    [Fact]
    [Trait("Req", "ADJ-09")]
    [Trait("Req", "CHG-01")]
    [Trait("Rule", "physician-fee-schedule.lesser-of")]
    public void A_lower_charge_caps_the_allowed_amount()
    {
        var estimate = Single(Service(Visit, charge: 100) with { Setting = "nonFacility", Qualifying = false });
        Assert.Equal(["108.00", "100.00"], [estimate.Amounts[AmountKind.FeeSchedule].Show(), estimate.Amounts[AmountKind.Allowed].Show()]);
        Assert.Equal(ChargeStatus.BelowFeeSchedule, estimate.Facts.ChargeReview.Status);
    }

    [Fact]
    [Trait("Req", "ADJ-05")]
    [Trait("Rule", "physician-fee-schedule.therapy-assistant")]
    public void A_therapy_assistant_reduces_Medicare_payment_only()
    {
        // 15.30 allowed, 3.06 coinsurance; 12.24 x 85 percent = 10.40, less 0.21 sequestration = 10.19.
        var request = Request(Service(Therapy, modifiers: ["CQ", "GP"]) with { Qualifying = false, Setting = "nonFacility" }).With(DeductibleStatus.Met);
        Assert.Equal(["15.30", "15.30", "10.19", "3.06"], Assert.IsType<Encounter>(Price(request).Requested).Estimate().Show());

        // Without GP, Medicare returns the claim as unprocessable (chapter 5, 20.1).
        Assert.Equal(ReasonCodes.InputInvalid, Single(Service(Therapy, modifiers: ["CQ"]) with { Qualifying = false, Setting = "nonFacility" }).Amounts[AmountKind.FeeSchedule].Show());
    }

    [Fact]
    [Trait("Req", "ADJ-04")]
    [Trait("Rule", "physician-fee-schedule.mips")]
    public void An_entered_MIPS_adjustment_changes_Medicare_payment_and_not_for_a_qualifying_participant()
    {
        // 108.00 allowed, 21.60 coinsurance; 86.40 x 98 percent = 84.67, less 1.69 sequestration = 82.98.
        var request = Request(Service(Visit) with { MipsPercent = -2, Setting = "nonFacility" }).With(DeductibleStatus.Met);
        var estimates = Assert.IsType<Encounter>(Price(request).Requested).Line().Estimates;
        Assert.Equal(["108.00", "108.00", "82.98", "21.60"], estimates.Single(e => e.Qualifying == false).Show());
        Assert.Contains(ReasonCodes.MipsEntered, estimates.Single(e => e.Qualifying == false).Facts.Labels.Codes());
        // For one the adjustment does not apply (42 CFR 414.1310(b)(1)(i)), and the estimate says that it was left out.
        var qualifying = estimates.Single(e => e.Qualifying == true);
        Assert.DoesNotContain(qualifying.Trace, s => s.Rule == "physician-fee-schedule.mips");
        Assert.Contains(ReasonCodes.MipsNotApplied, qualifying.Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.MipsEntered, qualifying.Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.MipsNotApplied, Single(Service(Visit) with { MipsPercent = 0, Setting = "nonFacility", Qualifying = true }).Facts.Labels.Codes());
    }

    [Theory]
    [Trait("Req", "ADJ-03")]
    [Trait("Rule", "physician-fee-schedule.hpsa")]
    [InlineData(1, "", ReasonCodes.HpsaBonus, "8.94")]
    [InlineData(2, "AQ", ReasonCodes.HpsaBonusClaimed, "8.94")]
    [InlineData(2, "", ReasonCodes.HpsaBonusUndetermined, ReasonCodes.HpsaBonusUndetermined)]
    [InlineData(4, "", ReasonCodes.HpsaBonusUndetermined, ReasonCodes.HpsaBonusUndetermined)]
    public void The_shortage_area_bonus_is_shown_apart(int zip, string modifier, string label, string expected)
    {
        // Medicare pays 114.00 - 22.80 - 1.82 = 89.38; 10 percent is 8.94.
        var request = Request(Service(Visit, modifiers: modifier.Length > 0 ? [modifier] : []) with { Zip = Zip(zip), Setting = "nonFacility", Qualifying = false }).With(DeductibleStatus.Met);
        var encounter = Assert.IsType<Encounter>(Price(request).Requested);
        var bonus = Assert.Single(encounter.Estimate().Bonuses);
        Assert.Equal((label, expected), (bonus.Label.Code, bonus.Amount.Show()));
        Assert.Equal("89.38", encounter.Total(AmountKind.MedicarePayment).Amount.Show());
    }

    [Fact]
    [Trait("Req", "ADJ-03")]
    [Trait("Rule", "physician-fee-schedule.hpsa")]
    public void A_technical_component_earns_no_bonus() => Assert.Empty(Single(Imaged(LargeImaging, "1", "TC") with { Zip = Listed }).Bonuses);

    [Fact]
    [Trait("Req", "ADJ-03")]
    [Trait("Rule", "physician-fee-schedule.hpsa")]
    public void A_global_service_with_components_leaves_the_bonus_undetermined() =>
        Assert.Equal(ReasonCodes.HpsaBonusUndetermined, Assert.Single(Single(Imaged(Imaging, "1") with { Zip = Listed }).Bonuses).Label.Code);

    [Fact]
    [Trait("Req", "ADJ-03")]
    [Trait("Rule", "physician-fee-schedule.hpsa")]
    public void The_bonus_cites_the_row_that_lists_the_place()
    {
        var estimate = Price(Request(Service(Visit) with { Zip = Listed, Setting = "nonFacility", Qualifying = false }).With(DeductibleStatus.Met)).Requested.Estimate();
        var fact = Assert.Single(estimate.Trace.Where(s => s.Rule == "physician-fee-schedule.hpsa").SelectMany(s => s.Facts));
        Assert.Equal("hpsa-primary-care", Assert.IsType<RowSource>(fact.Source).Dataset);
    }

    [Fact]
    [Trait("Req", "ADJ-03")]
    [Trait("Rule", "physician-fee-schedule.hpsa")]
    public void An_assistant_at_surgery_who_is_not_a_physician_earns_no_bonus() =>
        Assert.Empty(Single(Surgical(Surgery, "1", "AS") with { Zip = Listed }).Bonuses);

    // RVU file layout, PC/TC indicators, and chapter 13, 20.2.1: for a hospital's patient, the hospital is paid for a technical
    // component (TC, or indicator 3) and a service incident to a physician's (5), not a practitioner. Elsewhere in a facility
    // the estimate says so. Every amount is synthetic, 1 x 30.
    [Theory]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "physician-fee-schedule.hospital-patients")]
    [InlineData("3", "", "S", null, "30.00", "0.00")]
    [InlineData("1", "TC", "S", null, "30.00", "0.00")]
    [InlineData("5", "", "Q1", null, "30.00", "0.00")]
    [InlineData("3", "", "A", null, "30.00", "30.00")] // Paid to the hospital under this schedule.
    [InlineData("1", "", "S", null, "30.00", "30.00")] // The professional component within it is the practitioner's.
    [InlineData("4", "", "S", null, "30.00", "30.00")]
    [InlineData("7", "", "A", null, "30.00", "30.00")]
    [InlineData("8", "", "S", "0.00", "30.00", "0.00")] // Only for an inpatient's abnormal smear.
    public void What_a_practitioner_is_not_paid_for_a_hospitals_patient(string component, string modifier, string indicator, string? office, string facility, string hospital)
    {
        const string code = CardiovascularTechnical;
        var data = World with
        {
            Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease([(code, modifier, Rate("A", 0, 1, 1, 0, pctc: component))], [], []))),
            Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate> { [code] = new(indicator, "5521", 100, 20, 20, null, Row("opps_rate", 1)) }.ToFrozenDictionary()))),
        };
        LineEstimate In(string setting) => Price(Request(Service(code, modifiers: modifier.Length == 0 ? [] : [modifier]) with { Setting = setting, Qualifying = false }).With(DeductibleStatus.Met), data).Requested.Estimate();

        string Paid(string setting) => In(setting) is var estimate && estimate.Show() is var shown && shown[1] == ReasonCodes.MedicareDoesNotPay ? shown[2] : shown[1];
        Assert.Equal([office ?? "30.00", facility, hospital], [Paid("nonFacility"), Paid("facility"), Paid("outpatientHospital")]);
        Assert.Contains(ReasonCodes.HospitalPatient, In("facility").Facts.Labels.Codes());
        // What the hospital bills itself (status indicator A) is not a practitioner's service.
        Assert.Equal(hospital != "0.00" && indicator != "A", In("outpatientHospital").Facts.Labels.Codes().Contains(ReasonCodes.HospitalPatient));
        Assert.DoesNotContain(ReasonCodes.HospitalPatient, In("nonFacility").Facts.Labels.Codes().Concat(In("asc").Facts.Labels.Codes()));
    }

    internal static PhysicianRate Rate(
        string status,
        decimal work,
        decimal peNonfacility,
        decimal peFacility,
        decimal malpractice,
        string pctc = "0",
        string multiple = "0",
        string bilateral = "0",
        string assistant = "9",
        OppsValues? opps = null,
        string? endoscopyBase = null,
        string coSurgeons = "9",
        string team = "9",
        string globalDays = "XXX",
        GlobalShares? shares = null) => new()
        {
            Status = status,
            Work = work,
            PeNonfacility = peNonfacility,
            NonfacilityNa = false,
            PeFacility = peFacility,
            FacilityNa = false,
            Malpractice = malpractice,
            Pctc = pctc,
            GlobalDays = globalDays,
            Shares = shares,
            MultipleProcedure = multiple,
            Bilateral = bilateral,
            Assistant = assistant,
            CoSurgeons = coSurgeons,
            Team = team,
            EndoscopyBase = endoscopyBase,
            ImagingFamily = multiple == "4" ? "88" : "99",
            ConversionFactor = 30,
            Opps = opps ?? NoCap,
            Row = Row("rate_pfs", 1),
        };

    private static QpRate Qp(OppsValues? opps = null) => new(31, opps ?? NoCap, Row("rate_pfs_qp", 1));

    private static string Zip(int number) => number.ToString("D5", CultureInfo.InvariantCulture);

    private static LineRequest Service(string code, string id = "1", decimal? charge = null, params string[] modifiers) => Line(id, code, charge: charge) with { Modifiers = modifiers };

    private static LineRequest Surgical(string code, string id, params string[] modifiers) => Service(code, id, modifiers: modifiers) with { Setting = "facility", Qualifying = false };

    private static LineRequest Imaged(string code, string id, params string[] modifiers) => Service(code, id, modifiers: modifiers) with { Qualifying = false, Setting = "nonFacility" };

    private static PricingResult Price(PricingRequest request, Snapshot? world = null) => Synthetic.Price(request, world ?? World, new PhysicianSystem());

    // As an Admin confirmed the payment modifiers (ADR 0021).
    private static LineEstimate Confirming(params LineRequest[] lines) => Assert.IsType<Encounter>(Price(Request(lines), World with { PaymentModifiers = Confirmed }).Requested).Estimate();

    private static string[] AllowedConfirming(params LineRequest[] lines) =>
        [.. Assert.IsType<Encounter>(Price(Request(lines), World with { PaymentModifiers = Confirmed }).Requested).Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show())];

    private static string[] Allowed(params LineRequest[] lines) =>
        [.. Assert.IsType<Encounter>(Price(Request(lines)).Requested).Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show())];

    private static LineEstimate Single(LineRequest line) => Assert.IsType<Encounter>(Price(Request(line)).Requested).Estimate();
}
