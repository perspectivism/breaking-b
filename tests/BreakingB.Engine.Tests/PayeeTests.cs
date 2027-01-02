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
    private const string Mammogram = "G0279";
    private const string Scan = "G0288";
    private const string Implant = "L8699";

    // The row of the professional component has a modifier the CPT license covers, so a made-up one stands for it.
    private const string Reading = "0" + "Y";

    // A made-up urban area, built at run time.
    private static readonly string Area = new('7', 5);

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet(new[] { Surgery, Visit, Therapy, Interpretation, Equipment, Brace, Test, Mammogram, Scan, Implant }.Select(c => Code(c)), [Code("NU"), Code("TC"), Code("GP")]))),
        Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate>
        {
            [Visit] = new("V", "5012", 100, null, 20, null, Row("rate_opps", 1)),
            [Therapy] = new("A", null, null, null, null, null, Row("rate_opps", 2)),
            [Interpretation] = new("A", null, null, null, null, null, Row("rate_opps", 3)),
            [Equipment] = new("Y", null, null, null, null, null, Row("rate_opps", 4)),
            [Brace] = new("A", null, null, null, null, null, Row("rate_opps", 5)),
            [Test] = new("A", null, null, null, null, null, Row("rate_opps", 6)),
            [Mammogram] = new("A", null, null, null, null, null, Row("rate_opps", 7)),
            [Scan] = new("S", "5522", 100, null, 20, null, Row("rate_opps", 8)),
        }.ToFrozenDictionary()))),
        OppsApc = Dataset("opps-apc", Release(new Dictionary<string, OppsApc> { ["5012"] = new("5012", "Synthetic Visits", "V", 100, null, 20, null, Row("opps_apc", 1)), ["5522"] = new("5522", "Synthetic Imaging", "S", 100, null, 20, null, Row("opps_apc", 2)) }.ToFrozenDictionary())),
        OppsRule = Dataset("opps-rule", Release(new OppsRule(
            FrozenDictionary<string, OppsRank>.Empty, FrozenDictionary<(string, string), OppsComplexity>.Empty, FrozenDictionary<string, OppsComposite>.Empty, FrozenDictionary<string, FileRow>.Empty))),
        OppsHospitals = Dataset("opps-hospitals", Release(new[] { Hospital }.ToFrozenDictionary(c => c, c => new OppsHospital(c, "Synthetic hospital", new('9', 5), false, 1, false, Row("opps_hospital", 1))))),
        Asc = Dataset("asc", Release(new AscRelease(new Dictionary<string, AscRate>
        {
            [Surgery] = new(true, "A2", "none", 1000, true, null, Row("rate_asc", 1)),
            [Scan] = new(false, "Z2", "none", 80, false, null, Row("rate_asc", 2)),
            [Implant] = new(false, "N1", "none", null, false, null, Row("rate_asc", 3)),
        }.ToFrozenDictionary()))),
        Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease(
            [
                (Surgery, "", Rate(5)), (Visit, "", Rate(2)), (Therapy, "", Rate(1) with { PeNonfacility = 1, PeFacility = 0.5m, Pctc = "7" }), (Interpretation, "", Rate(3) with { Pctc = "2" }),
                .. Tested(Mammogram), .. Tested(Scan),
            ],
            [(Visit, "", Qualifying), (Therapy, "", Qualifying), (Mammogram, "", Qualifying), (Mammogram, "TC", Qualifying), (Mammogram, Reading, Qualifying)],
            [("0", "0", new Gpci(1, 1, 1, Row("gpci", 1)))]))),
        Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(Test, string.Empty)] = new(On("2025-01-01"), "N", 12, Row("rate_lab", 1)) }.ToFrozenDictionary()))),
        Equipment = Dataset("dmepos", Release(new EquipmentRelease(
            new EquipmentRates(new[] { Equipment, Brace, Implant }.ToFrozenDictionary(c => c, _ => new Dictionary<string, EquipmentPrices>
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
            Parameter("pfs-nonparticipating", 0.95m),
            Parameter("pfs-practitioner-npp", 0.85m),
            .. Engine.Policy.BuiltIn.Parameters.Where(p => p.Name == "preventive-coinsurance"),
        ]),
    }.WithEmptyEdits();

    private static PolicyParameter Parameter(string name, decimal value) => new(name, On("2006-01-01"), null, null, value, Source);

    // Qualifying participants' factor is 33.
    private static QpRate Qualifying => new(33, new OppsValues(0, 0, 0), Row("rate_pfs_qp", 1));

    // A test with both components: a technical one of 2 in practice expense and a professional one of 1 in work, 3 in all.
    private static IEnumerable<(string, string, PhysicianRate)> Tested(string code) =>
    [
        (code, "", Rate(1) with { PeNonfacility = 2, PeFacility = 2, Pctc = "1" }),
        (code, "TC", Rate(0) with { PeNonfacility = 2, PeFacility = 2, Pctc = "1" }),
        (code, Reading, Rate(1) with { Pctc = "1" }),
    ];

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
        Line(id, code, modifiers: modifiers) with { Qualifying = false, Setting = setting, Ccn = setting == OppsSystem.Setting ? Hospital : null, Cbsa = setting == AscSystem.Setting ? Area : null };

    private static Encounter Priced(params LineRequest[] lines) => Priced(World, lines);

    private static Encounter Priced(Snapshot world, params LineRequest[] lines)
    {
        var result = PricingEngine.Standard.Price(Request([.. lines]), world);
        Invariants.Hold(result);
        return Assert.IsType<Encounter>(result.Requested);
    }

    // At a surgical center a laboratory test is another supplier's claim: the edits of one provider's services deny neither
    // the clinician's line for it nor it for the clinician's (chapter 14, 10.4; NCCI Policy Manual, introduction).
    [Theory]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "common.ptp-edits")]
    [InlineData(Test, Surgery)]
    [InlineData(Surgery, Test)]
    public void A_laboratorys_test_and_a_clinicians_service_at_a_surgical_center_deny_nothing_of_each_other(string one, string two)
    {
        var data = World.WithEdits(pairs: Pairs(edits: (one, two, '0')));
        var result = Priced(data, At(AscSystem.Setting, Surgery, "1"), At(AscSystem.Setting, Test, "2"));
        Assert.Equal("150.00", result.Line("1").Estimates.Single(e => e.Payee == Payee.Clinician).Amounts[AmountKind.Allowed].Show());
        Assert.Equal("12.00", result.Estimate("2").Amounts[AmountKind.Allowed].Show());

        // In an office they are one claim's.
        var office = Priced(data, At("nonFacility", Surgery, "1"), At("nonFacility", Test, "2"));
        Assert.Equal("0.00", office.Estimate(two == Test ? "2" : "1").Amounts[AmountKind.Allowed].Show());
    }

    // A comprehensive service (status indicator J1) can take in the claim's therapy, so without the hospital's rates for the
    // date neither payee is known. One whose code ended before the date is on no claim, though the newest hospital rates, from
    // before it ended, still have it: the therapy stays the hospital's (ENG-12).
    [Theory]
    [Trait("Req", "PS-04")]
    [Trait("Req", "ENG-12")]
    [InlineData(null, true)]
    [InlineData("2026-07-31", true)]
    [InlineData("2026-08-31", false)]
    public void An_ended_code_past_the_hospitals_rates_changes_no_payee(string? last, bool hospitals)
    {
        var data = World with
        {
            Codes = Dataset("hcpcs", Release(new CodeSet([Code(Visit, last: last), Code(Therapy)], [Code("GP")]))),
            Opps = Dataset("opps", Release(
                new OppsRelease(new Dictionary<string, OppsRate> { [Visit] = new("J1", "5012", 100, null, 20, null, Row("rate_opps", 1)), [Therapy] = new("A", null, null, null, null, null, Row("rate_opps", 2)) }.ToFrozenDictionary()),
                Span("2025-01-01", "2026-08-01"))),
        };
        var therapy = At(OppsSystem.Setting, Therapy, "1", "GP");
        var result = last is null ? Priced(data, therapy) : Priced(data, therapy, At(OppsSystem.Setting, Visit, "2"));
        Assert.Equal(hospitals ? [("physician-fee-schedule", Payee.Facility)] : [("opps", Payee.Facility), ("physician-fee-schedule", Payee.Clinician)], Paid(result, "1"));
    }

    // 42 CFR 410.42(a) and 416.164(a) and (b): what a patient is given at a hospital or surgery center is that facility's to
    // bill, paid on its own or packaged, though the physician fee schedule has the contractor price it for an office.
    [Theory]
    [Trait("Req", "PS-04")]
    [InlineData(OppsSystem.Setting, "K", "A9507")]
    [InlineData(OppsSystem.Setting, "N", "A9500")]
    [InlineData(AscSystem.Setting, "K", "A9507")]
    [InlineData(AscSystem.Setting, "N", "A9500")]
    [InlineData(CriticalAccess.Setting, "K", "A9507")]
    [InlineData(CriticalAccess.Setting, "N", "A9500")]
    public void An_imaging_drug_is_the_facilitys_and_never_the_clinicians(string setting, string indicator, string code)
    {
        var data = World with
        {
            Codes = Dataset("hcpcs", Release(new CodeSet([Code(code, pricing: "57")], []))),
            Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate> { [code] = new(indicator, null, indicator == "K" ? 700 : null, null, indicator == "K" ? 140 : null, null, Row("rate_opps", 1)) }.ToFrozenDictionary()))),
            Asc = Dataset("asc", Release(new AscRelease(new Dictionary<string, AscRate> { [code] = new(false, indicator == "K" ? "K2" : "N1", "none", indicator == "K" ? 700 : null, false, null, Row("rate_asc", 1)) }.ToFrozenDictionary()))),
            Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease([(code, "", Rate(0) with { Status = "C" })], [], [("0", "0", new Gpci(1, 1, 1, Row("gpci", 1)))]))),
        };
        var result = Priced(data, At(setting, code, "1"));
        if (setting == CriticalAccess.Setting)
        {
            Assert.Equal(ReasonCodes.CostBased, result.Line("1").Unavailable?.Code);
        }
        else
        {
            Assert.Equal([(setting == AscSystem.Setting ? "asc" : "opps", Payee.Facility)], Paid(result, "1"));
        }

        Assert.Equal([("physician-fee-schedule", Payee.Clinician)], Paid(Priced(data, At("nonFacility", code, "1")), "1").Select(p => (p.System, p.Payee ?? Payee.Clinician)));
    }

    // A Level I code new to the newest fee schedule is on no older one: what the newest says of it is why, never that no fee
    // schedule lists it. The code is made up.
    [Fact]
    [Trait("Req", "ENG-12")]
    public void A_code_only_the_newest_fee_schedule_lists_is_refused_for_what_that_one_says()
    {
        var code = new string('0', 5);
        var newest = World.Physician.Releases[0].Data;
        var data = World with
        {
            Opps = Dataset("opps", Release(World.Opps.Releases[0].Data, Span("2025-01-01", "2026-07-01"))),
            Physician = Dataset(
                "physician-fee-schedule",
                Release(newest, Span("2025-01-01", "2026-07-01")),
                Release(new PhysicianRelease([(code, "", Rate(0) with { Status = "C" })], [], [("0", "0", new Gpci(1, 1, 1, Row("gpci", 1)))]), Span("2026-07-01", "2026-08-01"))),
        };
        var offer = PricingEngine.Standard.Price(Request(At(OppsSystem.Setting, code, "1")), data).Offer!;
        Assert.Equal(ReasonCodes.ContractorPriced, offer.Refused["1"].Code);
    }

    private static (string System, Payee? Payee)[] Paid(Encounter result, string line) => [.. result.Line(line).Estimates.Select(e => (e.System, e.Payee))];

    private static (string System, Payee? Payee, string Allowed)[] Totals(Encounter result) =>
        [.. result.Totals.Where(t => t.Kind == AmountKind.Allowed).Select(t => (t.System, t.Payee, t.Amount.Show())).OrderBy(t => t.Payee).ThenBy(t => t.System, StringComparer.Ordinal)];

    private static string[] Labels(LineEstimate estimate) => [.. estimate.Facts.Labels.Select(l => l.Code)];

    // The visit is paid to both. Therapy, which the OPPS leaves to the physician fee schedule, is the hospital's, so the two
    // amounts of that fee schedule are never one total: 2 x 30, and (1 + 1) x 30 at the non-facility rate, which contractors
    // pay "on institutional claims for services performed in the provider's facility" (chapter 5, 10).
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Req", "ENG-09")]
    public void What_a_fee_schedule_pays_the_hospital_and_the_clinician_are_two_totals()
    {
        var result = Priced(At(OppsSystem.Setting, Visit, "1") with { Qualifying = false }, At(OppsSystem.Setting, Therapy, "2"));
        Assert.Equal([("opps", Payee.Facility), ("physician-fee-schedule", Payee.Clinician)], Paid(result, "1"));
        Assert.Equal([("physician-fee-schedule", Payee.Facility)], Paid(result, "2"));
        Assert.Equal(
            [("physician-fee-schedule", Payee.Clinician, "60.00"), ("opps", Payee.Facility, "100.00"), ("physician-fee-schedule", Payee.Facility, "60.00")],
            Totals(result));
    }

    // Who the clinician is, whether they participate and their payment adjustments change what the clinician is paid, not what
    // the hospital is: the visit is 2 x 33 x 85% x 95% = 53.30, and the therapy (1 + 1) x 30 whatever was entered.
    [Fact]
    [Trait("Req", "PS-04")]
    public void What_was_entered_about_the_clinician_never_changes_what_the_hospital_is_paid()
    {
        LineRequest By(LineRequest line) => line with { ProviderType = ProviderType.NursePractitioner, Participation = Participation.NonParticipating, MipsPercent = 9, Qualifying = true };
        var plain = Priced(At(OppsSystem.Setting, Visit, "1") with { Qualifying = null }, At(OppsSystem.Setting, Therapy, "2") with { Qualifying = null });
        var entered = Priced(By(At(OppsSystem.Setting, Visit, "1")), By(At(OppsSystem.Setting, Therapy, "2")));
        var (before, after) = (Assert.Single(plain.Line("2").Estimates), Assert.Single(entered.Line("2").Estimates));
        Assert.Equal(("60.00", "60.00"), (before.Amounts[AmountKind.Allowed].Show(), after.Amounts[AmountKind.Allowed].Show()));
        Assert.Equal((null, null), (after.Setting, after.Qualifying));
        Assert.DoesNotContain(ReasonCodes.DefaultPractitioner, Labels(before));
        Assert.DoesNotContain(ReasonCodes.DefaultAssignment, Labels(before));
        Assert.Equal("53.30", entered.Line("1").Estimates.Single(e => e.Payee == Payee.Clinician).Amounts[AmountKind.Allowed].Show());

        // Nor is the reader asked for them: only the clinician's visit needs them.
        string[] Asked(string code) => [.. PricingEngine.Standard.Inputs(At(OppsSystem.Setting, code, "1") with { Qualifying = null }, World, false).Inputs.Select(i => i.Input)];
        Assert.Empty(Asked(Therapy).Intersect(["providerType", "participation", "qpStatus", "setting"]));
        Assert.Contains("providerType", Asked(Visit));
    }

    // Chapter 18, 20.3: a service with both components may not be billed whole in a hospital's outpatient department. The
    // hospital is paid the technical component, 2 x 30, and the clinician the professional one, 1 x 30, less 15 percent for a
    // nurse practitioner.
    [Fact]
    [Trait("Req", "PS-04")]
    public void A_test_the_fee_schedule_pays_a_hospital_for_is_split_between_it_and_the_clinician()
    {
        var result = Priced(At(OppsSystem.Setting, Mammogram, "1") with { ProviderType = ProviderType.NursePractitioner });
        Assert.Equal([("physician-fee-schedule", Payee.Facility), ("physician-fee-schedule", Payee.Clinician)], Paid(result, "1"));
        Assert.Equal([("physician-fee-schedule", Payee.Clinician, "25.50"), ("physician-fee-schedule", Payee.Facility, "60.00")], Totals(result));
        Assert.Contains(ReasonCodes.TechnicalComponentOnly, Labels(result.Line("1").Estimates[0]));
        Assert.Contains(ReasonCodes.ProfessionalComponentOnly, Labels(result.Line("1").Estimates[1]));

        // With the technical component named, only the hospital bills it.
        Assert.Equal([("physician-fee-schedule", Payee.Facility)], Paid(Priced(At(OppsSystem.Setting, Mammogram, "1", "TC")), "1"));
    }

    // A release loaded without its Level I rows has no professional row: the clinician's part then has no amount, rather than
    // the whole service's.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Req", "CPT-09")]
    public void Without_the_professional_row_the_clinicians_part_has_no_amount()
    {
        var release = Release(new PhysicianRelease([.. Tested(Mammogram).Where(r => r.Item2 != Reading)], [], []));
        var result = Priced(World with { Physician = Dataset("physician-fee-schedule", release), WithoutLevelOne = new HashSet<Guid> { release.Release } }, At(OppsSystem.Setting, Mammogram, "1"));
        Assert.Equal([("physician-fee-schedule", Payee.Clinician, ReasonCodes.LineUnavailable), ("physician-fee-schedule", Payee.Facility, "60.00")], Totals(result));
        Assert.Equal(ReasonCodes.LevelOneRowsFiltered, result.Line("1").Estimates[1].Amounts[AmountKind.Allowed].Show());
    }

    // Where the hospital or the ASC is paid for the test under its own payment system, the clinician's claim has the reading
    // alone (chapter 13, 20.2.1; chapter 14, 60.2). Anywhere else the clinician bills it whole: 3 x 30.
    [Theory]
    [InlineData(OppsSystem.Setting, "30.00")]
    [InlineData(AscSystem.Setting, "30.00")]
    [InlineData("nonFacility", "90.00")]
    [InlineData("facility", "90.00")]
    [Trait("Req", "PS-04")]
    public void The_clinician_is_paid_for_reading_a_test_the_facility_is_paid_for(string setting, string expected)
    {
        var estimate = Priced(At(setting, Scan, "1")).Line("1").Estimates.Single(e => e.System == "physician-fee-schedule");
        Assert.Equal(expected, estimate.Amounts[AmountKind.Allowed].Show());
        Assert.Equal(expected == "30.00", Labels(estimate).Contains(ReasonCodes.ProfessionalComponentOnly));
        Assert.DoesNotContain(setting == "facility" ? ReasonCodes.ProfessionalComponentOnly : ReasonCodes.HospitalPatient, Labels(estimate));
    }

    // With the professional component named, only the clinician bills it, so the facility has no estimate for the line and
    // none that asks an Admin about the modifier.
    [Theory]
    [InlineData(OppsSystem.Setting, Scan)]
    [InlineData(OppsSystem.Setting, Mammogram)]
    [InlineData(AscSystem.Setting, Scan)]
    [Trait("Req", "PS-04")]
    public void A_reading_entered_with_its_modifier_is_the_clinicians_alone(string setting, string code)
    {
        var result = Priced(At(setting, code, "1", Reading), At(setting, code, "2", "TC"));
        Assert.Equal([("physician-fee-schedule", Payee.Clinician)], Paid(result, "1"));
        Assert.Equal("30.00", Assert.Single(result.Line("1").Estimates).Amounts[AmountKind.Allowed].Show());
        Assert.Equal(Payee.Facility, result.Line("2").Estimates[0].Payee);
    }

    // A rate given for the hospital's own service is the hospital's. One for a test both bill a part of does not say whose
    // part it is, so it is refused.
    [Fact]
    [Trait("Req", "PS-04")]
    public void A_supplied_rate_is_for_a_service_one_side_bills()
    {
        var priced = Release(new PhysicianRelease([.. Tested(Mammogram).Concat(Tested(Scan)).Append((Therapy, "", Rate(1))).Select(r => (r.Item1, r.Item2, r.Item3 with { Status = "C" }))], [], []));
        PricingResult With(string code, string? setting) => PricingEngine.Standard.Price(
            Request(At(OppsSystem.Setting, code, "1") with { SuppliedRate = new SuppliedRate { Amount = 41, System = "physician-fee-schedule", Setting = setting } }),
            World with { Physician = Dataset("physician-fee-schedule", priced) });
        foreach (var setting in new[] { null, "facility", "nonFacility" })
        {
            var estimate = Assert.Single(With(Therapy, setting).Supplied!.Line("1").Estimates);
            Assert.Equal((Payee.Facility, "41.00"), (estimate.Payee, estimate.Amounts[AmountKind.Allowed].Show()));
        }

        var refused = With(Mammogram, null).RefusedRates["1"];
        Assert.Equal(ReasonCodes.RatePartUnknown, refused.Code);
        Assert.Equal(
            "The supplied rate was not used: the hospital and the clinician are each paid for a part of this test. Add modifier TC if it is for the test itself, or the professional component's modifier if it is for reading the results.",
            refused.Text);

        // With a published rate for both parts, no rate is needed, whatever the modifier.
        var published = At(OppsSystem.Setting, Mammogram, "1") with { SuppliedRate = new SuppliedRate { Amount = 41, System = "physician-fee-schedule" } };
        Assert.Equal(ReasonCodes.RateNotNeeded, PricingEngine.Standard.Price(Request(published), World).RefusedRates["1"].Code);

        // Where the OPPS pays the hospital for the test, the rate is the clinician's, for reading it.
        Assert.Contains(ReasonCodes.ProfessionalComponentOnly, Labels(Assert.Single(With(Scan, "facility").Supplied!.Line("1").Estimates, e => e.Payee == Payee.Clinician)));
    }

    // PC/TC indicator 6: a physician's interpretation of a laboratory test, which is on the clinician's claim alone; the test
    // itself is the hospital's.
    [Fact]
    [Trait("Req", "PS-04")]
    public void An_interpretation_of_a_laboratory_test_is_the_clinicians_alone()
    {
        var release = Release(new PhysicianRelease([(Test, "", Rate(0) with { Status = "X", Pctc = "9" }), (Test, Reading, Rate(1) with { Pctc = "6" })], [], [("0", "0", new Gpci(1, 1, 1, Row("gpci", 1)))]));
        var result = Priced(World with { Physician = Dataset("physician-fee-schedule", release) }, At(OppsSystem.Setting, Test, "1", Reading), At(OppsSystem.Setting, Visit, "2"));
        Assert.Equal([("physician-fee-schedule", Payee.Clinician)], Paid(result, "1"));
    }

    // PC/TC indicator 4: one amount for the whole test, which has other codes for its parts. Neither the hospital nor the
    // clinician at a surgery center that is paid for the test may be paid all of it, so the estimate says it is too much.
    [Theory]
    [InlineData(OppsSystem.Setting, Mammogram, Payee.Facility, "For a hospital's patient, Medicare pays the hospital only the technical component,")]
    [InlineData(AscSystem.Setting, Scan, Payee.Clinician, "For a surgery center's patient, Medicare pays a practitioner only the professional component,")]
    [Trait("Req", "PS-04")]
    public void An_amount_for_a_whole_test_says_it_is_more_than_one_side_is_paid(string setting, string code, Payee payee, string says)
    {
        var release = Release(new PhysicianRelease([(code, "", Rate(3) with { Pctc = "4" })], [], [("0", "0", new Gpci(1, 1, 1, Row("gpci", 1)))]));
        var estimate = Assert.Single(Priced(World with { Physician = Dataset("physician-fee-schedule", release) }, At(setting, code, "1")).Line("1").Estimates, e => e.System == "physician-fee-schedule");
        Assert.Equal((payee, "90.00"), (estimate.Payee, estimate.Amounts[AmountKind.Allowed].Show()));
        Assert.StartsWith(says, Assert.Single(estimate.Facts.Labels, l => l.Code == ReasonCodes.HospitalPatient).Text, StringComparison.Ordinal);
    }

    // The patient has one deductible for the year, whoever bills, and Medicare processes a claim whole. On the hospital's, the
    // scan the OPPS pays comes first (Medicare Claims Processing Manual, chapter 4, 50.2) and takes all of the $100 left, so
    // the patient owes 60 x 20% = 12 of the first test; the clinician's claim takes none: 30 x 20% = 6 for each reading.
    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "common.deductible")]
    public void One_deductible_is_shared_by_the_hospitals_and_the_clinicians_claims()
    {
        var request = Request(At(OppsSystem.Setting, Mammogram, "1"), At(OppsSystem.Setting, Scan, "2")).With(DeductibleStatus.NotMet);
        var result = PricingEngine.Standard.Price(request, World).Requested!;
        (Payee?, string)[] Owed(string line) => [.. result.Line(line).Estimates.Select(e => (e.Payee, e.Amounts[AmountKind.PatientResponsibility].Show()))];
        Assert.Equal([(Payee.Facility, "12.00"), (Payee.Clinician, "6.00")], Owed("1"));
        Assert.Equal([(Payee.Facility, "100.00"), (Payee.Clinician, "6.00")], Owed("2"));
        Assert.All(result.Lines.SelectMany(l => l.Estimates), e => Assert.Contains(ReasonCodes.DefaultDeductiblePayee, Labels(e)));

        // What is left to the clinician's claim is a step of the hospital's last line.
        var (hospital, clinician) = (result.Line("1").Estimates[0], result.Line("1").Estimates[1]);
        var left = Assert.Single(clinician.Trace, s => s.Result.Name == "Deductible applied").Inputs[1];
        var source = Assert.IsType<StepSource>(left.Source);
        Assert.Equal(("1", new EstimateKey("physician-fee-schedule", Payee.Facility, null, null)), (source.Line, source.Of));
        Assert.Equal(left.Value, Assert.Single(hospital.Trace, s => s.Number == source.Step).Result.Value);
    }

    // Whether the clinician is a qualifying APM participant is not known: the reading takes 30 or 33 of the deductible, but
    // only of what the hospital's claim leaves, so the hospital's later therapy keeps its split: 60, then 40 + 20 x 20% = 44.
    [Theory]
    [InlineData(DeductibleStatus.NotMet, "44.00")]
    [InlineData(DeductibleStatus.Unknown, "met 12.00, not met 44.00")]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "common.deductible")]
    public void An_open_question_about_the_clinician_leaves_the_hospitals_claim_whole(DeductibleStatus status, string owed)
    {
        var lines = new[] { At(OppsSystem.Setting, Mammogram, "1"), At(OppsSystem.Setting, Therapy, "2", "GP") }.Select(l => l with { Qualifying = null });
        var result = PricingEngine.Standard.Price(Request([.. lines]).With(status), World).Requested!;
        Assert.Equal(owed, Assert.Single(result.Line("2").Estimates).Amounts[AmountKind.PatientResponsibility].Show());
    }

    // Not known, only a line that some of the deductible can be left for has both cases: the hospital's visit takes all of it,
    // so what the lines after it owe is one amount, without the note that both cases are shown.
    [Fact]
    [Trait("Req", "ADJ-07")]
    public void An_unknown_deductible_gives_both_cases_only_to_the_lines_it_can_reach()
    {
        var result = Priced(At(OppsSystem.Setting, Visit, "1"), At(OppsSystem.Setting, Therapy, "2", "GP"), At(OppsSystem.Setting, Mammogram, "3"));
        Assert.All(result.Lines.SelectMany(l => l.Estimates), e => Assert.Null(e.Amounts[AmountKind.MedicarePayment].Reason));
        Assert.Equal("met 20.00, not met 100.00", result.Line("1").Estimates[0].Amounts[AmountKind.PatientResponsibility].Show());
        Assert.Contains(ReasonCodes.DefaultDeductible, Labels(result.Line("1").Estimates[0]));
        foreach (var estimate in new[] { result.Line("1").Estimates[1], result.Line("2").Estimates[0] })
        {
            Assert.Equal("12.00", estimate.Amounts[AmountKind.PatientResponsibility].Show());
            Assert.DoesNotContain(ReasonCodes.DefaultDeductible, Labels(estimate));
            Assert.Contains(ReasonCodes.DefaultDeductiblePayee, Labels(estimate));
        }
    }

    // The hospital's therapy is tested against the hospital's coding edits, beside its other lines: here the visit's (NCCI
    // Policy Manual, introduction). The clinician's visit is not on that claim.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "common.ptp-edits")]
    public void The_hospitals_therapy_is_tested_against_the_hospitals_edits()
    {
        var pairs = new PairEdits(new SourceFile(Guid.Empty, "edit_ptp", "edit_ptp.txt"), [(Visit, Therapy, On("2026-01-01"), null, '0', "Synthetic rationale", 1)], false);
        var (visit, therapy) = (At(OppsSystem.Setting, Visit, "1"), At(OppsSystem.Setting, Therapy, "2", "GP"));
        var hospital = Priced(World.WithHospitalEdits(pairs), visit, therapy);
        Assert.Equal("0.00", Assert.Single(hospital.Line("2").Estimates).Amounts[AmountKind.Allowed].Show());
        Assert.All(hospital.Line("1").Estimates, e => Assert.NotEqual("0.00", e.Amounts[AmountKind.Allowed].Show()));
        Assert.Equal("60.00", Assert.Single(Priced(World.WithEdits(pairs), visit, therapy).Line("2").Estimates).Amounts[AmountKind.Allowed].Show());
    }

    // Chapter 14, 60.2: contractors deny the technical component of a service on the ASC's lists billed by anyone but the ASC,
    // and separately billed implantable devices.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Req", "PS-08")]
    public void At_a_surgical_center_its_tests_and_implants_are_paid_to_nobody_else()
    {
        var result = Priced(At(AscSystem.Setting, Scan, "1", "TC"), At(AscSystem.Setting, Implant, "2", "NU"));
        Assert.Equal([("asc", Payee.Facility), ("physician-fee-schedule", Payee.Clinician)], Paid(result, "1"));
        Assert.Equal("0.00", result.Line("1").Estimates[1].Amounts[AmountKind.MedicarePayment].Show());
        Assert.Equal([("asc", Payee.Facility)], Paid(result, "2"));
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
