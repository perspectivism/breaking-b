using System.Collections.Frozen;
using System.Globalization;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// Clinical laboratory tests (PS-CLFS). The codes are real HCPCS Level II codes; every rate and date is made up, so
/// these test how the rules in docs/payment-systems/clinical-lab.md are applied.
/// </summary>
public sealed class LabTests
{
    private const string Test = "G0103";
    private const string Waivable = "G0328";
    private const string Local = "G0327";
    private const string Later = "G0567";
    private const string Collection = "G0471";
    private const string Travel = "P9603";
    private const string FlatTravel = "P9604";
    private const string RedCells = "P9016";
    private const string Unlisted = "G0144";
    private const string Elsewhere = "G0145";

    // A synthetic test with a Level I code's shape; no real code has it.
    private static readonly string LevelOne = new('9', 5);

    private static readonly LabRelease Lab = new(new Dictionary<(string, string), LabRate>
    {
        [(Test, "")] = Rate(12.34m),
        [(Waivable, "")] = Rate(18),
        [(Waivable, "QW")] = Rate(17),
        [(Local, "")] = new(On("2026-01-01"), "L", 0, Row("rate_clfs", 4)),
        [(Later, "")] = Rate(30) with { Effective = On("2026-09-01") },
        [(Collection, "")] = Rate(9),
        [(LevelOne, "")] = Rate(15),
    }.ToFrozenDictionary());

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet([Code(Test), Code(Waivable), Code(Local), Code(Later), Code(Collection), Code(Unlisted, pricing: "21"), Code(Elsewhere), Code(Travel, pricing: "22"), Code(FlatTravel, pricing: "22"), Code(RedCells)], new[] { "QW", "ET", "GY", "GZ", "KX" }.Select(m => Code(m))))),
        Lab = Dataset("clinical-lab", Release(Lab)),
        Policy = new Policy([.. Policy().Parameters, new PolicyParameter(Engine.Policy.LabCostSharing, On("2013-04-01"), null, null, 0, Source), .. Engine.Policy.BuiltIn.Parameters.Where(p => p.Name == Engine.Policy.LabMileageRate)]),
    }.WithEmptyEdits();

    // Chapter 16, 30.2: neither the deductible nor coinsurance; sequestration takes 2 percent of Medicare's payment.
    [Theory]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "clinical-lab.cost-sharing")]
    [InlineData(DeductibleStatus.Met)]
    [InlineData(DeductibleStatus.NotMet)]
    public void A_test_costs_the_patient_nothing(DeductibleStatus deductible) =>
        Assert.Equal(["37.02", "37.02", "36.28", "0.00"], Estimate(Ordered(Test) with { Units = 3 }, deductible).Show());

    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Rule", "clinical-lab.cost-sharing")]
    public void A_test_draws_nothing_from_the_deductible()
    {
        var result = Price(Request(Ordered(Test), Ordered(Waivable) with { Id = "2" }).With(DeductibleStatus.NotMet), World, new LabSystem());
        Assert.All(Assert.IsType<Encounter>(result.Requested).Lines, l => Assert.Equal("0.00", Assert.Single(l.Estimates).Show()[3]));
    }

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Rule", "clinical-lab.rate")]
    public void The_rate_is_traced_to_its_row_and_a_waived_test_to_its_own()
    {
        var estimate = Estimate(Ordered(Waivable, "QW"));
        Assert.Equal("17.00", estimate.Show()[0]);
        var rate = Assert.IsType<RowSource>(estimate.Trace[0].Inputs[0].Source);
        Assert.Equal(("clinical-lab", "rate"), (rate.Dataset, rate.Field));
        Assert.Equal("18.00", Estimate(Ordered(Waivable)).Show()[0]);

        // A waived test the file lists only once uses that row.
        Assert.Equal("12.34", Estimate(Ordered(Test, "QW")).Show()[0]);
    }

    [Fact]
    [Trait("Req", "PS-03")]
    [Trait("Rule", "clinical-lab.rate")]
    public void A_test_priced_locally_is_left_to_the_contractor() =>
        Assert.Equal(ReasonCodes.ContractorPriced, Estimate(Ordered(Local)).Show()[0]);

    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "clinical-lab.rate")]
    public void A_row_that_starts_after_the_date_of_service_does_not_price_it()
    {
        Assert.Equal(ReasonCodes.CodeNotYet, Estimate(Ordered(Later) with { DateOfService = On("2026-08-31") }).Show()[0]);
        Assert.Equal("30.00", Estimate(Ordered(Later) with { DateOfService = On("2026-09-01") }).Show()[0]);
    }

    [Fact]
    [Trait("Req", "EXP-07")]
    [Trait("Rule", "clinical-lab.rate")]
    public void The_day_a_row_takes_effect_is_a_day_the_estimate_changes()
    {
        Assert.Contains(On("2026-09-01"), World.ChangesFor([Later], [], On("2026-01-01"), On("2026-12-31")));
        Assert.Equal(On("2026-09-01"), Assert.Single(PricingEngine.Standard.Inputs(Ordered(Later), World).AvailableDates).From);
    }

    // Chapter 16, 30.3: the lesser of the actual charge and the fee schedule amount.
    [Theory]
    [Trait("Req", "ADJ-09")]
    [Trait("Rule", "clinical-lab.lesser-of")]
    [InlineData(10, "10.00")]
    [InlineData(20, "12.34")]
    public void Medicare_pays_on_the_lesser_of_the_charge_and_the_rate(int charge, string allowed) =>
        Assert.Equal(["12.34", allowed], Estimate(Ordered(Test) with { Charge = charge }).Show()[..2]);

    [Theory]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "clinical-lab.modifiers")]
    [InlineData("QW", CheckStatus.Checked)]
    [InlineData("ET", CheckStatus.PartiallyChecked)]
    [InlineData("KX", CheckStatus.Checked)]
    public void Modifiers_other_than_qw_are_not_read(string modifier, CheckStatus expected) =>
        Assert.Equal(expected, Assert.Single(Estimate(Ordered(Waivable, modifier)).Checks, c => c.Rule == "clinical-lab.modifiers").Status);

    // Chapter 16, 100.5.1: two CPT modifiers "indicate that a test was performed more than once on the same day", so each
    // such line is a test at its rate. Synthetic modifiers, listed as an Admin confirms them (ADR 0021).
    [Theory]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "clinical-lab.modifiers")]
    [InlineData("distinct-service", "12.34")]
    [InlineData("edit-associated", "12.34")]
    [InlineData("no-adjustment", ReasonCodes.ModifierRuleUnconfirmed)]
    public void A_test_repeated_that_day_is_paid_at_its_rate_once_its_modifier_is_confirmed(string role, string expected)
    {
        var estimate = Estimate(Ordered(Test, "9Z"), data: World with { PaymentModifiers = new Dictionary<string, IReadOnlyList<string>> { [role] = ["9Z"] } });
        Assert.Equal(expected, estimate.Show()[0]);
        Assert.Equal(expected == "12.34", estimate.Checks.Any(c => c.Rule == "clinical-lab.modifiers" && c.Status == CheckStatus.Checked));
    }

    // Chapter 16, 90.1.1 to 90.3: the panel edit is not applied; tests on several lines are each priced alone. The panels
    // and their parts are Level I codes, so a Level I test says the rule was skipped, with the amounts it could change; a
    // Level II test is never part of one.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "clinical-lab.panels")]
    public void Tests_on_several_lines_are_each_priced_alone_and_a_level_one_test_says_panels_were_not_checked()
    {
        var both = Price(Request(Ordered(Test), Ordered(Waivable) with { Id = "2" }, Ordered(LevelOne) with { Id = "3" }), World, new LabSystem()).Requested;
        Assert.Equal(Estimate(Ordered(Test)).Show(), both.Estimate("1").Show());
        Assert.Equal(Estimate(Ordered(Waivable)).Show(), both.Estimate("2").Show());
        Assert.Equal("15.00", both.Estimate("3").Amounts[AmountKind.Allowed].Show());

        var panels = Assert.Single(both.Estimate("3").Checks, c => c.Rule == "clinical-lab.panels");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.NotImplementedInRelease), (panels.Status, Assert.Single(panels.Reasons).Code));
        Assert.Equal([AmountKind.Allowed, AmountKind.MedicarePayment, AmountKind.PatientResponsibility], panels.Affects);
        Assert.DoesNotContain(both.Estimate("1").Checks, c => c.Rule == "clinical-lab.panels");
    }

    // Chapter 16, 30.3: a hospital's test is packaged unless it is the only outpatient service that day.
    [Fact]
    [Trait("Req", "PS-05")]
    [Trait("Rule", "clinical-lab.hospital-outpatient")]
    public void The_test_is_taken_as_no_hospitals_and_says_so()
    {
        var estimate = Estimate(Ordered(Test));
        var check = Assert.Single(estimate.Checks, c => c.Rule == "clinical-lab.hospital-outpatient");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.Assumes), (check.Status, Assert.Single(check.Reasons).Code));
        Assert.Contains(ReasonCodes.Assumes, estimate.Facts.Labels.Codes());
        Assert.DoesNotContain(estimate.Attention, a => a.Reason.Code == ReasonCodes.Assumes);
    }

    // Chapter 16, 60.1 and 60.1.2: a collection fee is priced from the file, for some patients and specimens only.
    [Fact]
    [Trait("Req", "PS-05")]
    [Trait("Rule", "clinical-lab.specimen-collection")]
    public void A_collection_fee_is_priced_like_a_test_and_its_conditions_need_claim_information()
    {
        var estimate = Estimate(Ordered(Collection));
        Assert.Equal("9.00", estimate.Show()[0]);
        var check = Assert.Single(estimate.Checks, c => c.Rule == "clinical-lab.specimen-collection");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.NeedsClaimInformation), (check.Status, Assert.Single(check.Reasons).Code));
        Assert.DoesNotContain(Estimate(Ordered(Test)).Checks, c => c.Rule == "clinical-lab.specimen-collection");
    }

    // Chapter 16, 60.2: CMS sets the allowance, so the contractor does not, whatever the code set's pricing indicator says;
    // the number of patients that divides it is not on the line.
    [Theory]
    [Trait("Req", "PS-03")]
    [Trait("Req", "PS-05")]
    [Trait("Rule", "clinical-lab.travel-allowance")]
    [InlineData(Travel)]
    [InlineData(FlatTravel)]
    public void The_travel_allowance_needs_the_patients_on_the_trip(string code)
    {
        var estimate = Estimate(Ordered(code));
        Assert.Equal(["missing_input", "missing_input"], estimate.Show()[..2]);
        Assert.Contains(estimate.Attention, a => a.NextSteps.Contains(new NextStep(NextAction.EnterInput, "patients")));
        Assert.Equal(CheckStatus.Skipped, Assert.Single(estimate.Checks, c => c.Rule == "clinical-lab.specimen-collection").Status);
        var asked = PricingEngine.Standard.Inputs(Ordered(code), World).Inputs.Single(i => i.Input == "patients");
        Assert.Equal((true, "clinical-lab.travel-allowance"), (asked.Required, asked.Rule));
    }

    // Chapter 16, 60.2: "the total miles x the per mile rate", or the flat rate of ten miles, divided by the patients with a
    // collection fee, and rounded to the cent once.
    [Theory]
    [Trait("Req", "PS-05")]
    [Trait("Rule", "clinical-lab.travel-allowance")]
    [InlineData(Travel, "2026-08-10", "60.5", 1, "75.63")]
    [InlineData(Travel, "2026-08-10", "40", 3, "16.67")]
    [InlineData(Travel, "2026-08-10", "100", 1, "125.00")]
    [InlineData(Travel, "2026-08-10", "100.5", 1, ReasonCodes.InputInvalid)]
    [InlineData(Travel, "2026-08-10", "10.25", 1, ReasonCodes.InputInvalid)]
    [InlineData(Travel, "2026-03-31", "10.25", 1, "12.81")]
    [InlineData(FlatTravel, "2026-08-10", "1", 1, "12.50")]
    [InlineData(FlatTravel, "2026-08-10", "1", 4, "3.13")]
    [InlineData(FlatTravel, "2027-02-01", "1", 1, ReasonCodes.NoDataForDate)]
    public void The_travel_allowance_is_divided_among_the_patients(string code, string day, string units, int patients, string expected)
    {
        var line = Ordered(code) with { DateOfService = On(day), Units = decimal.Parse(units, CultureInfo.InvariantCulture), Patients = patients };
        var estimate = Estimate(line);
        Assert.Equal(expected, estimate.Show()[0]);

        // No deductible or coinsurance, as for the tests (chapter 16, 30.2).
        Assert.True(!decimal.TryParse(expected, CultureInfo.InvariantCulture, out _) || estimate.Show()[3] == "0.00");
    }

    // Chapter 16, 100.3: some Level I tests on a bill with blood products are for matching, and off the fee schedule.
    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "clinical-lab.blood-matching")]
    public void A_level_one_test_beside_a_blood_product_says_the_matching_rule_was_not_applied()
    {
        var beside = Price(Request(Ordered(LevelOne), Ordered(Test) with { Id = "2" }, Ordered(RedCells) with { Id = "3" }), World, new LabSystem()).Requested;
        var check = Assert.Single(beside.Estimate("1").Checks, c => c.Rule == "clinical-lab.blood-matching");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.NotImplementedInRelease), (check.Status, Assert.Single(check.Reasons).Code));
        Assert.Contains(AmountKind.FeeSchedule, check.Affects);
        Assert.DoesNotContain(beside.Estimate("2").Checks, c => c.Rule == "clinical-lab.blood-matching");
        Assert.DoesNotContain(Estimate(Ordered(LevelOne)).Checks, c => c.Rule == "clinical-lab.blood-matching");
    }

    // HCPCS record layout: pricing indicator 21 puts a code on the clinical laboratory fee schedule.
    [Fact]
    [Trait("Req", "PS-03")]
    [Trait("Rule", "clinical-lab.rate")]
    public void A_code_the_code_set_puts_on_the_fee_schedule_and_the_file_omits_has_no_rate()
    {
        Assert.Equal(ReasonCodes.NoRateListed, Estimate(Ordered(Unlisted)).Show()[0]);
        Assert.Equal(ReasonCodes.NoPaymentSystem, Price(Request(Ordered(Elsewhere)), World, new LabSystem()).Requested.Line().Unavailable!.Code);
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "clinical-lab.rate")]
    public void With_no_release_loaded_a_code_on_the_fee_schedule_says_the_data_is_missing() =>
        Assert.Equal(ReasonCodes.NoDataForDate, Estimate(Ordered(Unlisted), data: World with { Lab = Dataset<LabRelease>("clinical-lab") }).Show()[0]);

    // Chapter 16, 30.1: assignment is mandatory, so it is no assumption; 30.2: the cost sharing rule is reported.
    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "clinical-lab.cost-sharing")]
    public void Assignment_is_not_assumed_and_the_cost_sharing_rule_is_reported()
    {
        var estimate = Estimate(Ordered(Test));
        Assert.DoesNotContain(ReasonCodes.DefaultAssignment, estimate.Facts.Labels.Codes());
        Assert.Equal(CheckStatus.Checked, Assert.Single(estimate.Checks, c => c.Rule == "clinical-lab.cost-sharing").Status);

        // Without the parameter for the date, the patient's share is unknown and the rule is reported as skipped.
        var unknown = Estimate(Ordered(Test), data: World with { Policy = Policy() });
        var skipped = Assert.Single(unknown.Checks, c => c.Rule == "clinical-lab.cost-sharing");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.NotImplementedInRelease), (skipped.Status, Assert.Single(skipped.Reasons).Code));
        Assert.Null(unknown.Amounts[AmountKind.PatientResponsibility].Value);
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "clinical-lab.rate")]
    public void Without_a_release_for_the_date_the_test_is_not_priced() =>
        Assert.Equal(
            ReasonCodes.NoDataForDate,
            Estimate(Ordered(Test), data: World with { Lab = Dataset("clinical-lab", Release(Lab, Span("2026-10-01", "2027-01-01"))) }).Show()[0]);

    private static LabRate Rate(decimal rate) => new(On("2026-01-01"), "N", rate, Row("rate_clfs", 3));

    private static LineRequest Ordered(string code, params string[] modifiers) => new() { Id = "1", Code = code, Modifiers = modifiers, DateOfService = Day, Units = 1 };

    private static LineEstimate Estimate(LineRequest line, DeductibleStatus? deductible = null, Snapshot? data = null)
    {
        var request = deductible is { } status ? Request(line).With(status, year: line.DateOfService.Year) : Request(line);
        return Price(request, data ?? World, new LabSystem()).Requested.Estimate();
    }
}
