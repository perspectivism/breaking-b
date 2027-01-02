using System.Collections.Frozen;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// Ambulatory surgical center payment (PS-ASC). The codes are real HCPCS Level II codes; every rate, indicator, mark,
/// wage index and area is made up, so these test how the rules in docs/payment-systems/asc.md are applied: 42 CFR
/// 416.172 and the Medicare Claims Processing Manual, chapter 14, 30 and 40.
/// </summary>
public sealed class AscTests
{
    private const string Surgery = "C9600";
    private const string Smaller = "C9601";
    private const string NotDiscounted = "C9602";
    private const string Other = "C9603";
    private const string Screening = "G0105";
    private const string Drug = "J1100";
    private const string Lowered = "J9035";
    private const string Skin = "Q4100";
    private const string Packaged = "C1713";

    // Synthetic: a code with a payment indicator Medicare does not pay.
    private const string NotPaid = "C9611";
    private const string PassThrough = "C1882";
    private const string Unclassified = "J3490";
    private const string Implant = "C9604";
    private const string NonOpioid = "C9290";
    private const string Asc = AscSystem.Setting;

    // A drug that prevents HIV.
    private const string Prevention = "J0739";

    // A made-up urban area, built at run time, and a made-up state code for a state's rural areas.
    private static readonly string Urban = new('7', 5);
    private const string Rural = "98";
    private const string NoRural = "96";

    private static readonly AscRelease Rates = new(new Dictionary<string, AscRate>
    {
        [Surgery] = Surgical("G2", 1000),
        [Smaller] = Surgical("A2", 500),
        [NotDiscounted] = Surgical("G2", 400) with { Discounted = false },
        [Other] = Surgical("G2", 820),
        [Screening] = Surgical("A2", 600) with { Marks = AscRate.Preventive },
        [Drug] = Ancillary("K2", 50),
        [Lowered] = Ancillary("K2", 100) with { IraCopayment = 10 },
        [Prevention] = Ancillary("K2", 7.28m),
        [Skin] = Ancillary("S2", 30),
        [Packaged] = Ancillary("N1", null),
        [NotPaid] = Ancillary("D5", null),
        [PassThrough] = Ancillary("J7", null),
        [Unclassified] = Ancillary("K7", null),
        [NonOpioid] = Ancillary("K2", 80) with { Marks = AscRate.NonOpioid },
        [Implant] = Surgical("J8", 2000.01m) with { Device = new(800.01m, Row("asc_device", 5)) },
    }.ToFrozenDictionary());

    private static readonly FrozenDictionary<string, AscWageIndex> Index = new Dictionary<string, AscWageIndex>
    {
        [Urban] = new(Urban, "Synthetic Urban", 1.2m, Row("asc_wage_index", 2)),
        [Rural] = new(Rural, "SYNTHETIC STATE", 0.8m, Row("asc_wage_index", 3)),
        [NoRural] = new(NoRural, "STATE WITHOUT RURAL AREAS", 0, Row("asc_wage_index", 4)),
    }.ToFrozenDictionary();

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet(Rates.Rates.Keys.Select(c => Code(c)), new[] { "FB", "FC", "JW", "JZ", "ET", "GY", "GZ", "KX", "LT", "PT", "RT" }.Select(m => Code(m))))),
        Asc = Dataset("asc", Release(Rates)),
        Policy = new Policy(
        [
            .. Policy().Parameters.Where(p => p.Name != "screening-became-diagnostic"),
            new PolicyParameter("asc-conversion-factor", On("2008-01-01"), null, null, 50, Source),
            new PolicyParameter("asc-conversion-factor-reduced", On("2008-01-01"), null, null, 49, Source),
            new PolicyParameter("asc-labor-share", On("2008-01-01"), null, null, 0.5m, Source),
            new PolicyParameter("asc-multiple-procedure", On("2008-01-01"), null, null, 0.5m, Source),
            new PolicyParameter("asc-partial-device-credit", On("2022-01-01"), null, null, 0.5m, Source),
            new PolicyParameter("screening-became-diagnostic", On("2023-01-01"), On("2027-01-01"), null, 0.15m, Source),
        ]),
    }.WithEmptyEdits().WithZips(Index, Urban);

    // Chapter 14, 40.2: half the rate is labor-related and wage adjusted; 30: Medicare pays 80 percent after the
    // deductible, and sequestration takes 2 percent of that. 1000 x 0.5 x 1.2 + 1000 x 0.5 = 1100; in the rural area,
    // 1000 x 0.5 x 0.8 + 1000 x 0.5 = 900.
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "asc.wage-index")]
    [Trait("Rule", "asc.rate")]
    public void Half_the_rate_is_adjusted_by_the_area_wage_index()
    {
        var estimate = Estimate(Done(Surgery), DeductibleStatus.Met);
        Assert.Equal(["1100.00", "1100.00", "862.40", "220.00"], estimate.Show());
        Assert.Equal(Geography.Local, estimate.Facts.Geography);
        Assert.Equal("900.00", Estimate(Done(Surgery) with { Cbsa = Rural }, DeductibleStatus.Met).Show()[1]);
    }

    // WS-01: a national base rate is never shown where location is part of the calculation.
    [Fact]
    [Trait("Req", "WS-01")]
    [Trait("Req", "ENG-06")]
    [Trait("Rule", "asc.wage-index")]
    public void Without_an_area_the_rate_is_not_shown_and_the_area_is_asked_for()
    {
        Assert.Equal(ReasonCodes.MissingInput, Estimate(Done(Surgery) with { Cbsa = null }).Show()[0]);
        var cbsa = Assert.Single(PricingEngine.Standard.Inputs(Done(Surgery) with { Cbsa = null }, World).Inputs, i => i.Input == "cbsa");
        Assert.True(cbsa.Required);
        Assert.Equal("G2", cbsa.Indicator!.Value);
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Done(Surgery) with { Cbsa = "97" }).Show()[0]);

        // CMS lists a state with no rural area at zero.
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Done(Surgery) with { Cbsa = NoRural }).Show()[0]);
    }

    // PS-06: without a CBSA, the one the ZIP code lies in, by the Census Bureau's ZCTA and CMS's county to CBSA
    // crosswalk, gives the same amount as entering it, 1000 x 0.5 x 1.2 + 500, labeled as approximate.
    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Req", "WS-01")]
    [Trait("Rule", "asc.wage-index")]
    public void Without_an_area_the_zip_codes_area_gives_a_labeled_estimate()
    {
        var estimate = Estimate(Done(Surgery) with { Cbsa = null, Zip = Zip('2') }, DeductibleStatus.Met);
        Assert.Equal("1100.00", estimate.Show()[1]);
        Assert.Contains(estimate.Facts.Labels, l => l.Code == ReasonCodes.CbsaFromZip && l.Text.Contains(Urban, StringComparison.Ordinal));
        Assert.Equal(2, estimate.Trace.SelectMany(s => s.Facts).Count(f => f.Name == $"County, in CBSA {Urban}"));
        Assert.False(Assert.Single(PricingEngine.Standard.Inputs(Done(Surgery) with { Cbsa = null, Zip = Zip('1') }, World).Inputs, i => i.Input == "cbsa").Required);

        var split = Estimate(Done(Surgery) with { Cbsa = null, Zip = Zip('3') }).Amounts.Values.First().Reason!;
        Assert.Equal((ReasonCodes.MissingInput, "cbsa"), (split.Code, split.Details["field"]));
        Assert.True(Assert.Single(PricingEngine.Standard.Inputs(Done(Surgery) with { Cbsa = null, Zip = Zip('5') }, World).Inputs, i => i.Input == "cbsa").Required);
    }

    // 42 CFR 416.172(c)(2), chapter 14, 40.2: drugs and brachytherapy sources are not wage adjusted; nor are skin
    // substitutes (90 FR 53843).
    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "asc.wage-index")]
    [InlineData(Drug, "100.00")]
    [InlineData(Skin, "60.00")]
    public void Drugs_and_skin_substitutes_are_paid_at_the_national_rate_anywhere(string code, string amount)
    {
        var estimate = Estimate(Done(code) with { Cbsa = null, Units = 2 });
        Assert.Equal(amount, estimate.Show()[0]);
        Assert.Equal(Geography.Uniform, estimate.Facts.Geography);
    }

    [Theory]
    [Trait("Req", "PS-08")]
    [Trait("Req", "PS-03")]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "asc.rate")]
    [InlineData(Packaged, ReasonCodes.NoSeparatePayment)]
    [InlineData(NotPaid, ReasonCodes.MedicareDoesNotPay)]
    [InlineData(PassThrough, ReasonCodes.ContractorPriced)]
    [InlineData(Unclassified, ReasonCodes.ContractorPriced)]
    [InlineData(NonOpioid, ReasonCodes.NotImplementedInRelease)]
    public void Indicators_without_a_rate_of_their_own_are_not_priced(string code, string reason)
    {
        var estimate = Estimate(Done(code));
        Assert.Equal(reason, estimate.Show()[0]);
        if (reason == ReasonCodes.NoSeparatePayment)
        {
            Assert.Equal("0.00", estimate.Show()[2]);
        }
    }

    // PS-04: the ASC's payment is only for a line in an ASC, so a code only it lists asks for that setting.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "asc.rate")]
    public void Outside_an_ambulatory_surgical_center_the_system_does_not_apply()
    {
        var reason = Price(Request(Done(Surgery) with { Setting = null }), World, new AscSystem()).Requested.Line().Unavailable!;
        Assert.Equal(ReasonCodes.SettingNeeded, reason.Code);
        Assert.Equal("an ambulatory surgical center", reason.Details["settings"]);
    }

    // PS-04: a payment indicator the ASC system pays no amount for is no reason to choose that setting; the line names it.
    [Theory]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "asc.rate")]
    [InlineData(Packaged, "ASC payment indicator N1, packaged into the procedure it goes with")]
    [InlineData(NotPaid, "ASC payment indicator D5, which Medicare does not pay")]
    public void A_code_the_ASC_system_lists_but_does_not_pay_names_its_status(string code, string status)
    {
        var reason = Price(Request(Done(code) with { Setting = null }), World, new AscSystem()).Requested.Line().Unavailable!;
        Assert.Equal(ReasonCodes.FacilityListOnly, reason.Code);
        Assert.Equal($"Breaking B has no fee schedule amount to estimate for {code}. The ambulatory surgical center list gives it {status}.", reason.Text);
    }

    // PS-04: an indicator the contractor prices asks for the ASC setting, where a typed rate can price it (ENG-13).
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "asc.rate")]
    public void A_contractor_priced_indicator_asks_for_the_setting() =>
        Assert.Equal(ReasonCodes.SettingNeeded, Price(Request(Done(PassThrough) with { Setting = null }), World, new AscSystem()).Requested.Line().Unavailable!.Code);

    // PS-04: on a date without an ASC release, no earlier release's status is given as the code's; the setting says what is missing.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "asc.rate")]
    public void A_date_without_an_ASC_release_states_no_earlier_status()
    {
        // The earlier release packaged the code: the ASC setting could not price it, so it is not asked for.
        var earlier = World with { Asc = Dataset("asc", Release(Rates, Span("2025-01-01", "2026-04-01"))) };
        Assert.Equal(ReasonCodes.NoPaymentSystem, Price(Request(Done(Packaged) with { Setting = null }), earlier, new AscSystem()).Requested.Line().Unavailable!.Code);

        // The hospital outpatient list has the code on the date: its status is named, and nothing of the earlier release.
        var outpatient = earlier with { Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate> { [Packaged] = new OppsRate("N", null, null, null, null, null, Row("rate_opps", 2)) }.ToFrozenDictionary()))) };
        Assert.Equal(
            $"Breaking B has no fee schedule amount to estimate for {Packaged}. The hospital outpatient list gives it status indicator N, packaged into the payment for other services.",
            Price(Request(Done(Packaged) with { Setting = null }), outpatient, new AscSystem(), new OppsSystem()).Requested.Line().Unavailable!.Text);
    }

    // PS-04: on a date no loaded ASC release covers, a code a loaded release pays still asks for the setting, which then
    // says what data is missing.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "asc.rate")]
    public void A_date_without_an_ASC_release_still_asks_for_the_setting()
    {
        var earlier = World with { Asc = Dataset("asc", Release(Rates, Span("2025-01-01", "2026-04-01"))) };
        Assert.Equal(ReasonCodes.SettingNeeded, Price(Request(Done(Surgery) with { Setting = null }), earlier, new AscSystem()).Requested.Line().Unavailable!.Code);
    }

    // PS-04: a code both facility lists have without an amount of its own names each list, not only one.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "asc.rate")]
    public void Both_facility_lists_are_named_when_both_have_the_code()
    {
        var both = World with { Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate> { [Packaged] = new OppsRate("N", null, null, null, null, null, Row("rate_opps", 2)) }.ToFrozenDictionary()))) };
        Assert.Equal(
            $"Breaking B has no fee schedule amount to estimate for {Packaged}. The hospital outpatient list gives it status indicator N, packaged into the payment for other services. The ambulatory surgical center list gives it ASC payment indicator N1, packaged into the procedure it goes with.",
            Price(Request(Done(Packaged) with { Setting = null }), both, new AscSystem(), new OppsSystem()).Requested.Line().Unavailable!.Text);
    }

    [Fact]
    [Trait("Req", "ADJ-09")]
    [Trait("Rule", "asc.lesser-of")]
    public void A_lower_charge_is_paid_instead() =>
        Assert.Equal(["1100.00", "900.00"], Estimate(Done(Surgery) with { Charge = 900 }).Show()[..2]);

    // 42 CFR 416.172(e), chapter 14, 40.5: the highest procedure in full, the others at 50 percent; 550 x 0.5 = 275.
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "asc.multiple-procedures")]
    public void Other_procedures_in_the_session_are_paid_at_half()
    {
        var encounter = Price(Request(Done(Smaller), Done(Surgery, "2")), World, new AscSystem()).Requested;
        Assert.Equal("275.00", encounter.Estimate("1").Show()[1]);
        Assert.Equal("1100.00", encounter.Estimate("2").Show()[1]);

        // The same center, with its CBSA entered on one line and found from its ZIP code on the other.
        encounter = Price(Request(Done(Smaller) with { Cbsa = null, Zip = Zip('2') }, Done(Surgery, "2")), World, new AscSystem()).Requested;
        Assert.Equal("275.00", encounter.Estimate("1").Show()[1]);

        // Another session, or a procedure CMS does not discount, is paid in full.
        encounter = Price(Request(Done(Smaller) with { Session = "morning" }, Done(Surgery, "2") with { Session = "afternoon" }), World, new AscSystem()).Requested;
        Assert.Equal("550.00", encounter.Estimate("1").Show()[1]);
        encounter = Price(Request(Done(NotDiscounted), Done(Surgery, "2")), World, new AscSystem()).Requested;
        Assert.Equal("440.00", encounter.Estimate("1").Show()[1]);
    }

    // Chapter 14, 40.5: ranked by the lower of the charge and the amount; units of one code count as procedures.
    // 1100 x (1 + 0.5) = 1650 for two units; with a charge of 300 the larger procedure ranks second: 300 x 0.5 = 150.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "asc.multiple-procedures")]
    public void Units_count_and_the_charge_decides_the_rank()
    {
        Assert.Equal("1650.00", Estimate(Done(Surgery) with { Units = 2 }).Show()[1]);
        var encounter = Price(Request(Done(Surgery) with { Charge = 300 }, Done(Smaller, "2")), World, new AscSystem()).Requested;
        Assert.Equal("150.00", encounter.Estimate("1").Show()[1]);
        Assert.Equal("550.00", encounter.Estimate("2").Show()[1]);
    }

    // Addendum AA, note 3: no deductible or coinsurance for most preventive services, which it marks.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "asc.cost-sharing")]
    public void A_preventive_service_costs_the_patient_nothing()
    {
        var estimate = Estimate(Done(Screening), DeductibleStatus.NotMet);
        Assert.Equal(["660.00", "660.00", "646.80", "0.00"], estimate.Show());
        Assert.Contains(ReasonCodes.NoCostSharing, estimate.Facts.Labels.Codes());

        // The surgeon's assignment changes nothing on the center's own claim.
        Assert.Contains(ReasonCodes.NoCostSharing, Estimate(Done(Screening) with { Participation = Participation.NonAssigned }).Facts.Labels.Codes());
    }

    // Addendum BB, note 1: the patient pays the copayment it lists, a share of the rate below 20 percent: 10 of 100.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "asc.cost-sharing")]
    public void A_drug_with_an_adjusted_copayment_costs_the_patient_that() =>
        Assert.Equal(["100.00", "100.00", "88.20", "10.00"], Estimate(Done(Lowered), DeductibleStatus.Met).Show());

    [Fact]
    [Trait("Req", "PS-05")]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "asc.ancillary")]
    public void An_ancillary_service_needs_a_surgical_procedure_the_same_day()
    {
        var alone = Assert.Single(Estimate(Done(Drug)).Checks, c => c.Rule == "asc.ancillary");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.NeedsClaimInformation), (alone.Status, alone.Reasons[0].Code));
        var encounter = Price(Request(Done(Drug), Done(Surgery, "2")), World, new AscSystem()).Requested;
        Assert.Equal(CheckStatus.Checked, Assert.Single(encounter.Estimate("1").Checks, c => c.Rule == "asc.ancillary").Status);

        // A procedure under another CBSA is another ASC's.
        var elsewhere = Price(Request(Done(Drug), Done(Surgery, "2") with { Cbsa = Rural }), World, new AscSystem()).Requested;
        Assert.Equal(CheckStatus.Skipped, Assert.Single(elsewhere.Estimate("1").Checks, c => c.Rule == "asc.ancillary").Status);

        // A drug paid at the national rate needs no CBSA, and without one it can be the same ASC's.
        var unplaced = Price(Request(Done(Drug) with { Cbsa = null }, Done(Surgery, "2")), World, new AscSystem()).Requested;
        Assert.Equal(CheckStatus.Checked, Assert.Single(unplaced.Estimate("1").Checks, c => c.Rule == "asc.ancillary").Status);
    }

    // Chapter 14, 40: a drug on the ASC lists is paid to the ASC there, not as a Part B drug as well.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "asc.rate")]
    public void In_an_ambulatory_surgical_center_a_listed_drug_is_the_centers_alone()
    {
        var drugs = new DrugRelease(
            new Dictionary<string, DrugLimit> { [Drug] = new("10 MG", 5, 0.2m, Row("rate_drug", 1)) }.ToFrozenDictionary(),
            new Dictionary<string, FileRow>().ToFrozenDictionary());
        var world = World with { Drugs = Dataset("part-b-drugs", Release(drugs)) };
        string[] Systems(LineRequest line) => [.. Price(Request(line), world, new DrugSystem(), new AscSystem()).Requested!.Lines[0].Estimates.Select(e => e.System)];
        Assert.Equal(["asc"], Systems(Done(Drug)));
        Assert.Equal(["part-b-drugs"], Systems(Done(Drug) with { Setting = null, Cbsa = null }));
    }

    // A rate typed for the contractor-priced device, with no setting, as ASC rates have none: 200 x 1.
    [Fact]
    [Trait("Req", "ENG-13")]
    [Trait("Req", "PS-03")]
    public void A_contractor_priced_service_takes_a_supplied_rate_without_a_setting()
    {
        var result = Price(Request(Done(PassThrough) with { SuppliedRate = new SuppliedRate { Amount = 200, System = "asc" } }), World, new AscSystem());
        Assert.Empty(result.RefusedRates);
        Assert.Equal("200.00", result.Supplied.Estimate().Show()[0]);
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "asc.multiple-procedures")]
    [Trait("Rule", "asc.rate")]
    public void Every_service_is_counted_in_whole_units()
    {
        foreach (var code in new[] { Surgery, NotDiscounted, Skin })
        {
            Assert.Equal("The number of units is not valid: each unit is one service, so it must be a whole number.", Estimate(Done(code) with { Units = 1.5m }).Amounts[AmountKind.Allowed].Reason!.Text);
        }

        // Chapter 17, 10 and 70, and JW and JZ FAQ, answer 11: "CMS does not use fractional billing units."
        Assert.Equal("The number of units is not valid: round it up to a whole unit.", Estimate(Done(Drug) with { Units = 1.5m }).Amounts[AmountKind.Allowed].Reason!.Text);
    }

    // Chapter 14, 40: what the lists do not show for the date, they may still have, so a drug is never priced as Part B's
    // in its place.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "asc.rate")]
    public void Without_the_lists_for_the_date_a_drug_has_no_price_from_another_system()
    {
        var limits = Dataset("part-b-drugs", Release(new DrugRelease(
            new Dictionary<string, DrugLimit> { [Drug] = new(null, 40, 0.2m, Row("drug_limit", 2)) }.ToFrozenDictionary(), FrozenDictionary<string, FileRow>.Empty)));
        Assert.Equal("40.00", Assert.Single(PricingEngine.Standard.Price(Request(Done(Drug) with { Setting = null }), World with { Drugs = limits }).Requested!.Lines[0].Estimates).Show()[1]);
        foreach (var lists in new[] { Dataset<AscRelease>("asc"), Dataset("asc", Release(Rates, Span("2025-01-01", "2026-01-01"))), Dataset("asc", Release(new AscRelease(FrozenDictionary<string, AscRate>.Empty), Span("2025-01-01", "2026-01-01"))) })
        {
            var estimate = Assert.Single(PricingEngine.Standard.Price(Request(Done(Drug)), World with { Asc = lists, Drugs = limits }).Requested!.Lines[0].Estimates);
            Assert.Equal((AscSystem.Setting, ReasonCodes.NoDataForDate), (estimate.System, estimate.Amounts[AmountKind.Allowed].Reason!.Code));
        }
    }

    // JW and JZ FAQ, answers 15 and 16: the discarded amount is billed beside the amount given from the same container, so
    // on the same center's claim and date.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "part-b-drugs.modifiers")]
    public void A_discarded_amount_needs_the_amount_given_by_the_same_center_on_the_same_day()
    {
        var discarded = Done(Drug, "2", "JW");
        Assert.Equal("50.00", Second(Done(Drug)));
        Assert.Equal(ReasonCodes.DiscardedDrugUnpaired, Second(Done(Drug) with { Cbsa = Rural }));
        Assert.Equal(ReasonCodes.DiscardedDrugUnpaired, Second(Done(Drug) with { DateOfService = Day.AddDays(1) }));
        Assert.Equal(ReasonCodes.DiscardedDrugUnpaired, Second(Done(Drug) with { Units = 1.5m }));

        string Second(LineRequest given) => Price(Request(given, discarded), World, new AscSystem()).Requested.Estimate("2").Show()[1];
    }

    // The drug's rate, 50, is not wage adjusted; the pass-through device beside it is contractor priced.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "asc.ancillary")]
    public void An_ancillary_service_that_cannot_be_priced_leaves_the_others_their_amounts()
    {
        var encounter = Price(Request(Done(Drug), Done(PassThrough, "2"), Done(Surgery, "3")), World, new AscSystem()).Requested;
        Assert.Equal(["50.00", "50.00"], encounter.Estimate("1").Show()[..2]);
        Assert.Equal(ReasonCodes.ContractorPriced, encounter.Estimate("2").Show()[0]);
    }

    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "asc.modifiers")]
    [Trait("Rule", "asc.cost-sharing")]
    [Trait("Rule", "asc.quality-reporting")]
    public void What_is_not_worked_out_is_said()
    {
        Assert.Equal(CheckStatus.PartiallyChecked, Assert.Single(Estimate(Done(Surgery, modifiers: "ET")).Checks, c => c.Rule == "asc.modifiers").Status);

        var checks = Estimate(Done(Surgery)).Checks;
        Assert.Equal(CheckStatus.Skipped, Assert.Single(checks, c => c.Rule == "asc.quality-reporting").Status);
    }

    // 42 CFR 416.171(a)(2) and 77 FR 68500: a center that missed quality reporting is paid by the reduced conversion factor,
    // here 49 instead of 50: 1000 x 49 / 50 = 980, x 1.1 = 1078. Of a device-intensive procedure only the service part:
    // (2000.01 - 800.01) x 49 / 50 = 1176, + 800.01 = 1976.01, x 1.1 = 2173.61; without its device (FB), 1176 x 1.1 = 1293.60.
    // A drug's rate does not come from the factor.
    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "asc.quality-reporting")]
    [InlineData(Surgery, null, "1078.00")]
    [InlineData(Implant, null, "2173.61")]
    [InlineData(Implant, "FB", "1293.60")]
    [InlineData(Drug, null, "50.00")]
    public void A_center_that_missed_quality_reporting_is_paid_by_the_reduced_factor(string code, string? modifier, string expected)
    {
        var line = Done(code, modifiers: modifier is null ? [] : [modifier]) with { MetQualityReporting = false };
        var estimate = Estimate(line);
        Assert.Equal(expected, estimate.Show()[0]);
        Assert.DoesNotContain(estimate.Facts.Labels, l => l.Code == ReasonCodes.Assumes && l.Text.Contains("quality reporting", StringComparison.Ordinal));
        Assert.Equal(code != Drug, estimate.Facts.Labels.Any(l => l.Code == ReasonCodes.AscQualityMissed));
        Assert.All(estimate.Trace.Where(s => s.Result.Name == "Relative weight"), s => Assert.Equal(ValueFormat.Number, s.Result.Format));
        Assert.Equal(code == Drug ? 0 : 1, estimate.Checks.Count(c => c is { Rule: "asc.quality-reporting", Status: CheckStatus.Checked }));
        Assert.Equal(Estimate(Done(code)).Show()[0], Estimate(Done(code) with { MetQualityReporting = true }).Show()[0]);
    }

    [Fact]
    [Trait("Req", "WS-01")]
    [Trait("Rule", "asc.quality-reporting")]
    public void Without_the_years_factors_the_lower_rate_is_not_shown()
    {
        var without = World with { Policy = new Policy([.. World.Policy.Parameters.Where(p => p.Name != "asc-conversion-factor-reduced")]) };
        var line = Done(Surgery) with { MetQualityReporting = false };
        Assert.Equal(ReasonCodes.NoDataForDate, PricingEngine.Standard.Price(new PricingRequest { Lines = [line] }, without).Requested.Estimate().Show()[0]);
    }

    // Chapter 14, 40.8, and 42 CFR 416.179: a free or fully credited device takes its part off the national rate, a partial
    // credit half of it, before the wage adjustment: (2000.01 - 800.01) x 1.1 = 1320; 2000.01 - 400.005 = 1600.005, rounded to
    // 1600.01, x 1.1 = 1760.01. The coinsurance follows, 20 percent of 1320 = 264.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "asc.device-credit")]
    public void A_manufacturers_credit_takes_the_device_or_half_of_it_off_a_device_intensive_procedure()
    {
        Assert.Equal("2200.01", Estimate(Done(Implant)).Show()[0]);
        var free = Estimate(Done(Implant, modifiers: "FB"), DeductibleStatus.Met);
        Assert.Equal(("1320.00", "264.00"), (free.Show()[0], free.Show()[3]));
        Assert.Equal(CheckStatus.Checked, Assert.Single(free.Checks, c => c.Rule == "asc.modifiers").Status);
        Assert.Equal("1760.01", Estimate(Done(Implant, modifiers: "FC")).Show()[0]);

        // No other procedure has a reduced price, and one line cannot have both.
        Assert.Equal("1100.00", Estimate(Done(Surgery, modifiers: "FB")).Show()[0]);
        Assert.Equal(ReasonCodes.ModifiersConflict, Estimate(Done(Implant, "1", "FB", "FC")).Show()[0]);

        // 40.8: the reduction comes before the multiple procedure discount: 1320 and half of 1100.
        var two = Price(Request(Done(Implant, "1", "FB"), Done(Surgery, "2")), World, new AscSystem()).Requested;
        Assert.Equal(["1320.00", "550.00"], new[] { two.Estimate("1").Show()[1], two.Estimate("2").Show()[1] });
    }

    // 40.8: neither modifier is for a device Medicare pays on its own; which device the credit was for, the line does not say.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "asc.device-credit")]
    public void A_credit_that_cannot_be_worked_out_is_said()
    {
        var beside = Price(Request(Done(Implant, "1", "FB"), Done(PassThrough, "2")), World, new AscSystem()).Requested.Estimate("1").Amounts[AmountKind.Allowed].Reason!;
        Assert.Equal(ReasonCodes.NotImplementedInRelease, beside.Code);
        Assert.Contains("remove the modifier", beside.Text, StringComparison.Ordinal);

        var before = World with { Asc = Dataset("asc", Release(Rates with { ReadsDevices = false })) };
        Assert.Contains("read again", Estimate(Done(Implant, modifiers: "FC"), data: before).Amounts[AmountKind.Allowed].Reason!.Text, StringComparison.Ordinal);
        Assert.Equal("2200.01", Estimate(Done(Implant), data: before).Show()[0]);
    }

    // Chapter 18, 250.3: 600 x 7.28 = 4,368.00, less 2 percent.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "asc.cost-sharing")]
    public void A_drug_that_prevents_HIV_has_no_cost_sharing_though_the_addendum_does_not_mark_it()
    {
        var data = World with { Policy = new Policy([.. World.Policy.Parameters, .. Policy.BuiltIn.Parameters.Where(p => p.Name == "preventive-coinsurance")]) };
        var estimate = Price(Request(Done(Prevention) with { Units = 600 }).With(DeductibleStatus.NotMet), data, new AscSystem()).Requested!.Estimate("1");
        Assert.Equal(["4368.00", "4368.00", "4280.64", "0.00"], estimate.Show());
        Assert.Contains(ReasonCodes.NoCostSharing, estimate.Facts.Labels.Codes());
    }

    // Chapter 14, 30 and 40.2, and 42 CFR 410.152(l)(5): no deductible, and 15 percent coinsurance through 2026, for a
    // procedure a colorectal screening became: 1100 x 0.15 = 165; Medicare pays 935 less 2 percent sequestration.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "asc.cost-sharing")]
    public void A_screening_that_became_a_procedure_has_no_deductible_and_the_lower_coinsurance()
    {
        Assert.Equal(["1100.00", "1100.00", "916.30", "165.00"], Estimate(Done(Surgery, modifiers: "PT"), DeductibleStatus.NotMet).Show());

        // Transmittal 11772: the modifier on one line covers the surgical procedures of the claim and date, whose codes
        // Level I's surgery section holds; a drug is none of them, and another center's claim is another. On a Level II
        // procedure, which the transmittal does not list, the modifier covers that line alone.
        var section = new string('2', 5);
        var data = World with
        {
            Codes = Dataset("hcpcs", Release(new CodeSet(Rates.Rates.Keys.Append(section).Select(c => Code(c)), [Code("PT")]))),
            Asc = Dataset("asc", Release(new AscRelease(new Dictionary<string, AscRate>(Rates.Rates) { [section] = Surgical("G2", 1000) with { Discounted = false } }.ToFrozenDictionary()))),
        };
        Assert.Equal(["165.00", "165.00", "10.00"], Patients(Done(section, "1", "PT"), Done(section, "2"), Done(Drug, "3")));
        Assert.Equal(["165.00", "220.00", "10.00"], Patients(Done(Surgery, "1", "PT"), Done(section, "2"), Done(Drug, "3")));
        Assert.Equal("220.00", Patients(Done(section, "1", "PT") with { Cbsa = Rural }, Done(section, "2"), Done(Drug, "3"))[1]);
        Assert.Equal("220.00", Patients(Done(section, "1", "PT") with { DateOfService = Day.AddDays(1) }, Done(section, "2"), Done(Drug, "3"))[1]);

        string[] Patients(params LineRequest[] lines)
        {
            var encounter = Price(Request(lines).With(DeductibleStatus.Met), data, new AscSystem()).Requested;
            return [.. lines.Select(l => encounter.Estimate(l.Id).Show()[3])];
        }

        // A drug or device billed with it: CMS does not say which coinsurance it has.
        Assert.Equal(ReasonCodes.PreventiveSupportUnsettled, Estimate(Done(Drug, modifiers: "PT"), DeductibleStatus.Met).Amounts[AmountKind.PatientResponsibility].Reason!.Code);
    }

    // NCCI Policy Manual, 2027, introduction: "NCCI PTP edits used for practitioner claims are also used for Ambulatory
    // Surgical Center (ASC) claims." The practitioner's own estimate and another center's lines are another provider's.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    public void The_practitioner_edits_apply_to_a_centers_own_lines()
    {
        var data = World.WithEdits(Pairs(edits: (Surgery, Smaller, '1')), Limits(), Limits(), AddOns());
        Assert.Equal("0.00", Price(Request(Done(Surgery), Done(Smaller, "2")), data, new AscSystem()).Requested.Estimate("2").Show()[1]);
        Assert.Equal("275.00", Price(Request(Done(Surgery), Done(Smaller, "2", "LT")), data, new AscSystem()).Requested.Estimate("2").Show()[1]);
        Assert.Equal("450.00", Price(Request(Done(Surgery), Done(Smaller, "2") with { Cbsa = Rural }), data, new AscSystem()).Requested.Estimate("2").Show()[1]);
        Assert.Equal("550.00", Price(Request(Done(Surgery) with { Setting = null }, Done(Smaller, "2")), data, new AscSystem()).Requested.Estimate("2").Show()[1]);
    }

    // Chapter 14, 40.5, and the NCCI Policy Manual, chapter III: an ASC bills the sides of a bilateral procedure on two
    // lines, or as two units, while the limit counts them as one unit. 1100 x (1 + 0.5) = 1650 for the two.
    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Units_that_may_be_the_two_sides_are_not_denied(int indicator)
    {
        var data = World.WithEdits(Pairs(), Limits(limits: [(Surgery, 1, indicator), (Drug, 1, indicator)]), Limits(), AddOns());
        CheckResult Units(LineEstimate estimate) => Assert.Single(estimate.Checks, c => c.Rule == "common.mue");

        var both = Estimate(Done(Surgery) with { Units = 2 }, data: data);
        Assert.Equal("1650.00", both.Show()[1]);
        Assert.Equal((CheckStatus.PartiallyChecked, ReasonCodes.MueBothSidesUndetermined), (Units(both).Status, Assert.Single(Units(both).Findings).Reason.Code));

        // More than two sides, and a drug, which has none, are denied as for a practitioner.
        Assert.Equal("0.00", Estimate(Done(Surgery) with { Units = 3 }, data: data).Show()[1]);
        Assert.Equal("0.00", Estimate(Done(Drug) with { Units = 2 }, data: data).Show()[1]);

        // One unit on each of two lines: within a limit per line, and the two sides of a limit per day.
        var sides = Price(Request(Done(Surgery, "1", "LT"), Done(Surgery, "2", "RT")), data, new AscSystem()).Requested;
        Assert.Equal(["1100.00", "550.00"], [sides.Estimate("1").Show()[1], sides.Estimate("2").Show()[1]]);
        Assert.Equal(indicator == 1 ? ReasonCodes.NoEditMatched : ReasonCodes.MueBothSidesUndetermined, Assert.Single(Units(sides.Estimate("2")).Findings).Reason.Code);
        Assert.Equal(CheckStatus.Checked, Assert.Single(sides.Estimate("1").Checks, c => c.Rule == "asc.modifiers").Status);
    }

    // Chapter 14, 40.7: a pass-through device is paid on its own, and the procedure's payment is cut by CMS's code pair file;
    // without one for the date, the estimate says the cut is missing.
    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "asc.device-offset")]
    public void A_procedure_beside_a_separately_paid_device_says_its_payment_may_be_cut()
    {
        var encounter = Price(Request(Done(Surgery), Done(PassThrough, "2"), Done(Drug, "3")), World, new AscSystem()).Requested;
        var cut = Cut(encounter.Estimate("1"))!;
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.DeviceOffsetNotApplied), (cut.Status, cut.Reasons[0].Code));
        Assert.Equal([AmountKind.Allowed, AmountKind.MedicarePayment, AmountKind.PatientResponsibility], cut.Affects);
        Assert.Null(Cut(encounter.Estimate("3")));
        Assert.Null(Cut(Estimate(Done(Surgery))));
        Assert.Null(Cut(Price(Request(Done(Surgery), Done(PassThrough, "2") with { Cbsa = Rural }), World, new AscSystem()).Requested.Estimate("1")));
    }

    // Chapter 14, 40.7: "contractors would remove 0.008 device offset amount from the payment rate", so a share of 0.4 pays
    // 0.6 of it: 1100 - 440 = 660.
    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Req", "EXP-03")]
    [Trait("Rule", "asc.device-offset")]
    public void A_procedure_beside_a_separately_paid_device_is_cut_by_the_pairs_share()
    {
        var encounter = Beside([(PassThrough, Surgery, 0.4m)], Done(Surgery), Done(PassThrough, "2"), Done(Drug, "3"));
        var estimate = encounter.Estimate("1");
        Assert.Equal(["1100.00", "660.00"], estimate.Show()[..2]);
        Assert.Equal(CheckStatus.Checked, Cut(estimate)!.Status);
        var share = estimate.Trace.SelectMany(s => s.Inputs).Select(i => i.Source).OfType<RowSource>().Single(s => s.Dataset == "asc-code-pairs");
        Assert.Equal(("share", 1), (share.Field, share.Row.Number));
        Assert.Equal(ReasonCodes.ContractorPriced, encounter.Estimate("2").Show()[0]);
        Assert.Equal("50.00", encounter.Estimate("3").Show()[1]);

        // Another center's device, or another day's, is not beside it.
        Assert.Equal("1100.00", Beside([(PassThrough, Surgery, 0.4m)], Done(Surgery), Done(PassThrough, "2") with { Cbsa = Rural }).Estimate("1").Show()[1]);
        Assert.Equal("1100.00", Beside([(PassThrough, Surgery, 0.4m)], Done(Surgery), Done(PassThrough, "2") with { DateOfService = Day.AddDays(1) }).Estimate("1").Show()[1]);
    }

    // A pair with no share, or a device with no pair for the procedure, takes nothing, and the rule was checked.
    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "asc.device-offset")]
    public void A_pair_without_a_share_and_a_procedure_without_a_pair_keep_their_payment()
    {
        foreach (var pair in new[] { (PassThrough, Surgery, 0m), (PassThrough, Smaller, 0.4m) })
        {
            var estimate = Beside([pair], Done(Surgery), Done(PassThrough, "2")).Estimate("1");
            Assert.Equal("1100.00", estimate.Show()[1]);
            Assert.Equal(CheckStatus.Checked, Cut(estimate)!.Status);
        }

        Assert.Null(Cut(Beside([(PassThrough, Surgery, 0.4m)], Done(Surgery)).Estimate("1")));
    }

    // Chapter 14, 40.7: one device that could pair with two procedures counts for the first pair in the file's order; with
    // more units, for one pair each, and no pair twice. 1100 x 0.6 = 660; 550 x 0.5 = 275. The higher is paid in full and
    // the other at half (40.5): with one unit, the smaller procedure's 275 and half of 1100; with two, 660 and 137.50.
    [Theory]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "asc.device-offset")]
    [InlineData(1, "1100.00", "137.50")]
    [InlineData(2, "660.00", "137.50")]
    [InlineData(3, "660.00", "137.50")]
    public void A_device_counts_for_as_many_pairs_as_it_has_units_in_the_files_order(int units, string surgery, string smaller)
    {
        var encounter = Beside([(PassThrough, Smaller, 0.5m), (PassThrough, Surgery, 0.4m)], Done(Surgery), Done(Smaller, "2"), Done(PassThrough, "3") with { Units = units });
        Assert.Equal((surgery, smaller), (encounter.Estimate("1").Show()[1], encounter.Estimate("2").Show()[1]));
    }

    // One pair, one cut: of two units of a procedure, one is cut, and the whole one is paid in full and the other at half
    // (40.5): 1100 + 660 x 0.5 = 1430. Two lines, one for each side, pay the same.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "asc.device-offset")]
    public void A_procedure_billed_twice_is_cut_once()
    {
        Assert.Equal("1430.00", Beside([(PassThrough, Surgery, 0.4m)], Done(Surgery) with { Units = 2 }, Done(PassThrough, "2") with { Units = 2 }).Estimate("1").Show()[1]);
        var sides = Beside([(PassThrough, Surgery, 0.4m)], Done(Surgery, "1", "LT"), Done(Surgery, "2", "RT"), Done(PassThrough, "3") with { Units = 2 });
        Assert.Equal(["330.00", "1100.00"], new[] { sides.Estimate("1"), sides.Estimate("2") }.Select(e => e.Show()[1]));

        // The whole unit, not the line's average, is ranked: 1100 in full beside a procedure of 820 x 1.1 = 902, and 660 and 902 at half.
        var other = Beside([(PassThrough, Surgery, 0.4m)], Done(Surgery) with { Units = 2 }, Done(PassThrough, "2"), Done(Other, "3"));
        Assert.Equal(["1430.00", "451.00"], new[] { other.Estimate("1"), other.Estimate("3") }.Select(e => e.Show()[1]));

        // A charge below the line's amount is the line's, shared equally: 1600 x 0.75. One above it changes nothing.
        Assert.Equal("1200.00", Charged(1600));
        Assert.Equal("1430.00", Charged(1760));

        // Two devices' cuts of 0.8 each take all of one procedure and nothing of the other: 1100 in full and half of 0.
        Assert.Equal("1100.00", Beside([(PassThrough, Surgery, 0.8m), (Skin, Surgery, 0.8m)], Done(Surgery) with { Units = 2 }, Done(PassThrough, "2"), Done(Skin, "3")).Estimate("1").Show()[1]);

        string Charged(decimal charge) => Beside([(PassThrough, Surgery, 0.4m)], Done(Surgery) with { Units = 2, Charge = charge }, Done(PassThrough, "2")).Estimate("1").Show()[1];
    }

    // The cut is of the payment rate, so the charge is compared with what is left; and two devices' pairs are two cuts,
    // which never take more than there is.
    [Fact]
    [Trait("Req", "ADJ-09")]
    [Trait("Rule", "asc.device-offset")]
    public void The_cut_comes_before_the_charge_and_each_device_has_its_own()
    {
        Assert.Equal("660.00", Beside([(PassThrough, Surgery, 0.4m)], Done(Surgery) with { Charge = 800 }, Done(PassThrough, "2")).Estimate("1").Show()[1]);
        Assert.Equal("600.00", Beside([(PassThrough, Surgery, 0.4m)], Done(Surgery) with { Charge = 600 }, Done(PassThrough, "2")).Estimate("1").Show()[1]);
        Assert.Equal("550.00", Beside([(PassThrough, Surgery, 0.4m), (Skin, Surgery, 0.1m)], Done(Surgery), Done(PassThrough, "2"), Done(Skin, "3")).Estimate("1").Show()[1]);
        Assert.Equal("0.00", Beside([(PassThrough, Surgery, 0.8m), (Skin, Surgery, 0.8m)], Done(Surgery), Done(PassThrough, "2"), Done(Skin, "3")).Estimate("1").Show()[1]);
    }

    // A later quarter's file adds pairs, which apply from their own first day, beside January's.
    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "asc.device-offset")]
    public void A_later_quarters_pairs_apply_from_their_own_first_day()
    {
        var january = Release(Pairings((PassThrough, Surgery, 0.4m)));
        var july = Release(new AscCodePairs([new AscCodePair(Skin, Smaller, 0.5m, On("2026-07-01"), On("2026-12-31"), Row("asc_code_pair", 1))]));
        var data = World with { AscCodePairs = Dataset("asc-code-pairs", july, january) };
        string Allowed(string day, string procedure, string device) =>
            Price(Request(Done(procedure) with { DateOfService = On(day) }, Done(device, "2") with { DateOfService = On(day) }), data, new AscSystem()).Requested.Estimate("1").Show()[1];

        Assert.Equal(("660.00", "660.00"), (Allowed("2026-06-30", Surgery, PassThrough), Allowed("2026-07-01", Surgery, PassThrough)));
        Assert.Equal(("550.00", "275.00"), (Allowed("2026-06-30", Smaller, Skin), Allowed("2026-07-01", Smaller, Skin)));
        Assert.Contains(On("2026-07-01"), data.ChangesFor([Smaller], [], On("2026-01-01"), On("2026-12-31")));
    }

    private static CheckResult? Cut(LineEstimate estimate) => estimate.Checks.SingleOrDefault(c => c.Rule == "asc.device-offset");

    private static AscCodePairs Pairings(params (string Device, string Procedure, decimal Share)[] pairs) =>
        new([.. pairs.Select((p, i) => new AscCodePair(p.Device, p.Procedure, p.Share, On("2026-01-01"), On("2026-12-31"), Row("asc_code_pair", i + 1)))]);

    private static Encounter? Beside((string Device, string Procedure, decimal Share)[] pairs, params LineRequest[] lines) =>
        Price(Request(lines), World with { AscCodePairs = Dataset("asc-code-pairs", Release(Pairings(pairs))) }, new AscSystem()).Requested;

    // ADR 0054: the final rule's rates price January to March until CMS posts that quarter's, and the estimate says so.
    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "asc.rate")]
    public void The_final_rules_rates_are_labeled()
    {
        var interim = World with { AscRule = World.Asc };
        Assert.Contains(Estimate(Done(Surgery), data: interim).Facts.Labels, l => l.Code == ReasonCodes.AscFinalRuleRates);
        Assert.DoesNotContain(Estimate(Done(Surgery)).Facts.Labels, l => l.Code == ReasonCodes.AscFinalRuleRates);
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "asc.wage-index")]
    public void Without_the_wage_index_for_the_year_an_adjusted_rate_is_unavailable() =>
        Assert.Equal(ReasonCodes.NoDataForDate, Estimate(Done(Surgery), data: World with { AscWageIndex = Dataset("asc-wage-index", Release(World.AscWageIndex.Releases[0].Data, Span("2027-01-01", "2028-01-01"))) }).Show()[0]);

    private static AscRate Surgical(string indicator, decimal rate) => new(true, indicator, "none", rate, true, null, Row("rate_asc_surgical", 5));

    private static AscRate Ancillary(string indicator, decimal? rate) => new(false, indicator, "none", rate, false, null, Row("rate_asc_ancillary", 5));

    // JW and JZ FAQ, answer 21: the modifiers apply to drugs with ASC payment indicator K2; answers 5, 15 and 16: a
    // discarded amount is billed beside the amount given, never with JZ.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "asc.modifiers")]
    public void A_discarded_amount_of_a_drug_is_billed_beside_the_amount_given_never_with_JZ()
    {
        Assert.Equal(ReasonCodes.ModifiersConflict, Estimate(Done(Drug, "1", "JW", "JZ")).Show()[0]);
        Assert.Equal(ReasonCodes.DiscardedDrugUnpaired, Estimate(Done(Drug, "1", "JW")).Show()[0]);

        var paired = Price(Request(Done(Drug), Done(Drug, "2", "JW"), Done(Surgery, "3")), World, new AscSystem()).Requested;
        Assert.Equal(paired.Estimate("1").Show()[0], paired.Estimate("2").Show()[0]);
        Assert.Equal(CheckStatus.Checked, Assert.Single(paired.Estimate("2").Checks, c => c.Rule == "asc.modifiers").Status);
    }

    private static LineRequest Done(string code, string id = "1", params string[] modifiers) =>
        new() { Id = id, Code = code, Modifiers = modifiers, DateOfService = Day, Units = 1, Setting = Asc, Cbsa = Urban };

    private static LineEstimate Estimate(LineRequest line, DeductibleStatus? deductible = null, Snapshot? data = null)
    {
        var request = deductible is { } status ? Request(line).With(status, year: line.DateOfService.Year) : Request(line);
        return Price(request, data ?? World, new AscSystem()).Requested.Estimate();
    }
}
