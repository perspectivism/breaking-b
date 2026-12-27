using System.Collections.Frozen;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// Part B drugs (PS-ASP). The codes are real HCPCS Level II codes; every limit and percentage is made
/// up, so these test how the rules in docs/payment-systems/part-b-drugs.md are applied.
/// </summary>
public sealed class DrugTests
{
    private const string Drug = "J0129";
    private const string Inflated = "J0178";
    private const string Preventive = "J0738";
    private const string NoLimit = "A9606";
    private const string NoShare = "J0180";
    private const string NotPayable = "J9202";
    private const string Unlisted = "J0135";
    private const string Pump = "J1817";
    private const string InsulinRule = "part-b-drugs.insulin";

    private static readonly DateRange Years = Span("2023-01-01", "2028-01-01");

    private static readonly DrugRelease Drugs = new(
        new Dictionary<string, DrugLimit>
        {
            [Drug] = Limit(10.125m, 0.2m),
            [Inflated] = Limit(100, 0.18613m),
            [NoLimit] = Limit(null, 0.2m),
            [NoShare] = Limit(100, null),
            [Preventive] = Limit(100, 0),
            [Pump] = Limit(4, 0.2m),
        }.ToFrozenDictionary(),
        new[] { NotPayable }.ToFrozenDictionary(c => c, _ => Row("drug_not_payable", 7)));

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet([.. Drugs.Limits.Keys.Append(NotPayable).Append(Unlisted).Select(c => Code(c, pricing: "51")), Code("E0100", pricing: "32")], new[] { "EY", "JK", "JL", "JW", "JZ", "KX" }.Select(m => Code(m))), Years)),
        Drugs = Dataset("part-b-drugs", Release(Drugs, Years)),
        Policy = new Policy([.. Policy(Years).Parameters, new PolicyParameter(Engine.Policy.InsulinCoinsurance, On("2023-07-01"), null, null, 35, Source)]),
    }.WithEmptyEdits();

    // Claims Processing Manual, chapter 17, 20.1: three decimals for the line, then two.
    [Theory]
    [Trait("Req", "ENG-04")]
    [Trait("Rule", "part-b-drugs.limit")]
    [InlineData(1, "10.13")]
    [InlineData(2, "20.25")]
    [InlineData(3, "30.38")]
    [InlineData(40, "405.00")]
    public void Limit_is_rounded_only_for_the_line(int units, string expected) => Assert.Equal([expected, expected], Estimate(Dose(Drug) with { Units = units }).Show()[..2]);

    // Chapter 17, 10 and 70: multiples of the dosage, rounded up.
    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "part-b-drugs.limit")]
    public void Units_are_whole()
    {
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Dose(Drug) with { Units = 1.5m }).Show()[0]);
        Assert.Equal("20.25", Estimate(Dose(Drug) with { Units = 2.0m }).Show()[0]);

        var unlisted = Dose(Unlisted) with { Units = 1.5m, SuppliedRate = new SuppliedRate { Amount = 5, System = "part-b-drugs" } };
        Assert.Equal(ReasonCodes.RateRulesMissing, PricingEngine.Standard.Price(Request(unlisted), World).RefusedRates["1"].Code);

        // Without the drug file for the date a rate can be supplied, and it replaces only the rate (ENG-13): half a unit
        // is still not priced.
        var data = World with { Drugs = Dataset("part-b-drugs", Release(Drugs, Span("2026-08-11", "2027-01-01"))) };
        var supplied = Dose(Drug) with { Units = 1.5m, SuppliedRate = new SuppliedRate { Amount = 20, System = "part-b-drugs" } };
        var result = PricingEngine.Standard.Price(Request(supplied, Dose(Drug) with { Id = "2", DateOfService = Day.AddDays(1) }), data);
        Assert.Equal(ReasonCodes.InputInvalid, result.Supplied.Estimate("1").Show()[0]);
    }

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Rule", "part-b-drugs.limit")]
    public void Limit_is_traced_to_its_row()
    {
        var estimate = Estimate(Dose(Drug));
        var source = Assert.IsType<RowSource>(estimate.Trace[0].Inputs[0].Source);
        Assert.Equal(("part-b-drugs", "rate_drug", "payment_limit"), (source.Dataset, source.Row.File.Table, source.Field));
        Assert.Equal(("One unit", "10 MG"), (Assert.Single(estimate.Trace[0].Facts).Name, estimate.Trace[0].Facts[0].Value));
        Assert.Equal("$10.125 × 1", estimate.Trace[1].Substituted);
        Assert.Equal(Geography.Uniform, estimate.Facts.Geography);
    }

    [Theory]
    [Trait("Req", "PS-03")]
    [Trait("Rule", "part-b-drugs.limit")]
    [InlineData(Unlisted)]
    [InlineData(NoLimit)]
    public void Drug_without_a_limit_is_priced_by_the_contractor(string code)
    {
        Assert.Equal(ReasonCodes.ContractorPriced, Estimate(Dose(code)).Show()[0]);

        var result = PricingEngine.Standard.Price(Request(Dose(code) with { Units = 3, SuppliedRate = new SuppliedRate { Amount = 16.015m, System = "part-b-drugs" } }).With(DeductibleStatus.Met), World);
        Invariants.Hold(result);
        Assert.Equal(["48.05", "48.05", "37.67", "9.61"], result.Supplied.Estimate().Show());
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    public void Supplied_rate_is_for_a_drug_without_one()
    {
        var rate = new SuppliedRate { Amount = 5, System = "part-b-drugs" };
        string Refusal(string code) => PricingEngine.Standard.Price(Request(Dose(code) with { SuppliedRate = rate }), World).RefusedRates["1"].Code;
        Assert.Equal(ReasonCodes.RateNotNeeded, Refusal(Drug));
        Assert.Equal(ReasonCodes.RateNotNeeded, Refusal(NotPayable));
        Assert.Equal(ReasonCodes.RateMismatch, Refusal("E0100"));
    }

    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "part-b-drugs.not-payable")]
    public void Drug_without_a_rebate_agreement_is_not_paid()
    {
        var estimate = Estimate(Dose(NotPayable) with { Charge = 50 });
        Assert.Equal([ReasonCodes.DrugNotPayable, "0.00", ReasonCodes.PatientResponsibilityUnknown], [estimate.Show()[0], .. estimate.Show()[2..]]);
        Assert.Equal(ChargeStatus.NotCompared, estimate.Facts.ChargeReview.Status);

        var step = Assert.Single(estimate.Trace);
        var source = Assert.IsType<RowSource>(Assert.Single(step.Inputs).Source);
        Assert.Equal(("part-b-drugs.not-payable", 0m), (step.Rule, step.Result.Value));
        Assert.Equal(("part-b-drugs", "drug_not_payable", 7, "code"), (source.Dataset, source.Row.File.Table, source.Row.Number, source.Field));

        // Whatever its pricing indicator, and even if it has a limit.
        var data = World with { Codes = Dataset("hcpcs", Release(new CodeSet([Code(NotPayable, pricing: "57"), Code(Drug)], []))), Drugs = Dataset("part-b-drugs", Release(Drugs with { NotPayable = new[] { NotPayable, Drug }.ToFrozenDictionary(c => c, _ => Row("drug_not_payable", 7)) })) };
        Assert.Equal("0.00", Estimate(Dose(NotPayable), data).Show()[2]);
        Assert.Equal("0.00", Estimate(Dose(Drug), data).Show()[2]);
    }

    // 42 CFR 414.904(a).
    [Theory]
    [Trait("Req", "ADJ-09")]
    [Trait("Req", "CHG-01")]
    [Trait("Rule", "part-b-drugs.lesser-of")]
    [InlineData(15, "15.00", ReasonCodes.ChargeBelow)]
    [InlineData(25, "20.25", ReasonCodes.ChargeAbove)]
    public void Medicare_pays_on_the_lesser_of_the_charge_and_the_limit(int charge, string allowed, string review)
    {
        var estimate = Estimate(Dose(Drug) with { Units = 2, Charge = charge });
        Assert.Equal(["20.25", allowed], estimate.Show()[..2]);
        Assert.Equal(review, estimate.Facts.ChargeReview.Reason.Code);
    }

    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "part-b-drugs.coinsurance")]
    public void Coinsurance_is_the_published_one()
    {
        var estimate = Estimate(Dose(Inflated), deductible: DeductibleStatus.Met);
        Assert.Equal(["100.00", "100.00", "79.76", "18.61"], estimate.Show());
        var step = Assert.Single(estimate.Trace, s => s.Result.Name == "Coinsurance");
        Assert.Equal("$100.00 × 18.613%", step.Substituted);
        Assert.Equal("coinsurance_percent", Assert.IsType<RowSource>(step.Inputs[1].Source).Field);
    }

    // 42 CFR 410.160(b).
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "part-b-drugs.coinsurance")]
    public void Preventive_drug_costs_the_patient_nothing()
    {
        Assert.Equal(["100.00", "100.00", "98.00", "0.00"], Estimate(Dose(Preventive), deductible: DeductibleStatus.NotMet).Show());
        Assert.DoesNotContain("deductible", PricingEngine.Standard.Inputs(Dose(Preventive), World).Inputs.Select(i => i.Input));

        // It draws nothing from a deductible that a later line does.
        var result = PricingEngine.Standard.Price(Request(Dose(Preventive), Dose(Drug) with { Id = "2" }).With(DeductibleStatus.PartlyMet, 5), World);
        Invariants.Hold(result);
        Assert.Equal("6.03", result.Requested.Estimate("2").Show()[3]);
    }

    [Theory]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "part-b-drugs.coinsurance")]
    [InlineData("2023-03-31", "20.00")]
    [InlineData("2023-04-01", ReasonCodes.NoDataForDate)]
    public void Missing_coinsurance_is_the_standard_only_before_cms_published_it(string day, string patient) =>
        Assert.Equal(patient, Estimate(Dose(NoShare) with { DateOfService = On(day) }, deductible: DeductibleStatus.Met).Show()[3]);

    // Without the file for the date, neither the drug's coinsurance is known nor whether the deductible applies.
    [Theory]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "ENG-13")]
    [Trait("Rule", "part-b-drugs.coinsurance")]
    [InlineData(DeductibleStatus.Met, null, "4.05")]
    [InlineData(DeductibleStatus.NotMet, null, "20.25")]
    [InlineData(DeductibleStatus.PartlyMet, 10, ReasonCodes.DeductibleNotTheSame)]
    [InlineData(DeductibleStatus.PartlyMet, 50, "20.25")]
    public void Supplied_rate_without_the_drug_file_has_no_cost_sharing(DeductibleStatus status, int? remaining, string later)
    {
        var data = World with { Drugs = Dataset("part-b-drugs", Release(Drugs, Span("2026-08-11", "2027-01-01"))) };
        var supplied = Dose(Drug) with { SuppliedRate = new SuppliedRate { Amount = 20, System = "part-b-drugs" } };
        var result = PricingEngine.Standard.Price(Request(supplied, Dose(Drug) with { Id = "2", DateOfService = Day.AddDays(1), Units = 2 }).With(status, remaining), data);
        Invariants.Hold(result);
        Assert.Equal(["20.00", "20.00", ReasonCodes.NoDataForDate, ReasonCodes.NoDataForDate], result.Supplied.Estimate("1").Show());
        Assert.Equal(later, result.Supplied.Estimate("2").Show()[3]);
    }

    // Claims Processing Manual, chapter 20, 140.1.1.
    [Theory]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "part-b-drugs.insulin")]
    [InlineData("JK", 10, "2026-08-10", "8.00")]
    [InlineData("JK", 100, "2026-08-10", "35.00")]
    [InlineData("JL", 100, "2026-08-10", "80.00")]
    [InlineData("JL", 200, "2026-08-10", "105.00")]
    [InlineData("JK", 100, "2023-07-01", "35.00")]
    [InlineData("JK", 100, "2023-06-30", "160.00")]
    public void Insulin_for_a_pump_costs_the_patient_at_most_35_dollars_a_month(string modifier, int units, string day, string patient) =>
        Assert.Equal(patient, Estimate(Dose(Pump, modifier) with { Units = units, DateOfService = On(day) }, deductible: DeductibleStatus.NotMet).Show()[3]);

    [Fact]
    [Trait("Req", "EXP-01")]
    [Trait("Rule", "part-b-drugs.insulin")]
    public void Medicare_pays_what_the_insulin_limit_takes_off()
    {
        var estimate = Estimate(Dose(Pump, "JK") with { Units = 100 }, deductible: DeductibleStatus.NotMet);
        Assert.Equal(["400.00", "400.00", "357.70", "35.00"], estimate.Show());
        Assert.Equal("lesser of $80.00 and $35.00", Assert.Single(estimate.Trace, s => s.Rule == "part-b-drugs.insulin").Substituted);
        Assert.DoesNotContain("deductible", PricingEngine.Standard.Inputs(Dose(Pump, "JK"), World).Inputs.Select(i => i.Input));

        var months = Estimate(Dose(Pump, "JL") with { Units = 200 }, deductible: DeductibleStatus.NotMet);
        var most = Assert.Single(months.Trace, s => s.Result.Name == "Most for the line");
        Assert.Equal(("$35.00 × 3", Engine.Policy.InsulinCoinsurance), (most.Substituted, Assert.IsType<PolicySource>(most.Inputs[0].Source).Parameter.Name));
    }

    // MLN4443820, February 2026, page 3: "For more than 1 claim in the same month, we apply the coinsurance cap to the first
    // claim we process", and the coinsurance does not exceed $35 a month or $105 for a 3-month supply.
    [Theory]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "part-b-drugs.insulin")]
    [InlineData("JK", 0, "35.00", "0.00")]
    [InlineData("JK", 31, "35.00", "35.00")]
    [InlineData("JL", 0, "35.00", "70.00")]
    public void Lines_of_one_month_share_the_insulin_limit(string later, int days, string first, string second)
    {
        var result = PricingEngine.Standard.Price(
            Request(Dose(Pump, "JK") with { Units = 100, DateOfService = On("2026-08-03") }, Dose(Pump, later) with { Id = "2", Units = 200, DateOfService = On("2026-08-03").AddDays(days) }),
            World);
        Invariants.Hold(result);
        Assert.Equal([first, second], [result.Requested.Estimate("1").Show()[3], result.Requested.Estimate("2").Show()[3]]);
    }

    // CR 13014, 13014.5 and 13014.6: the from date of service and the modifier establish the month or months the
    // coinsurance is applied, at most $35 a month or $105 for a 3-month supply. A JL line on 2026-08-03 is for August,
    // September and October, so a later line in one of them finds that month's limit drawn on. 200 units at $4.00 is
    // $800.00, and 20% of it $160.00; 100 units, $80.00; 60 units, $48.00.
    [Theory]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "part-b-drugs.insulin")]
    [InlineData(200, "2026-09-10", "105.00", "0.00")]
    [InlineData(200, "2026-10-31", "105.00", "0.00")]
    [InlineData(200, "2026-11-02", "105.00", "35.00")]
    // Breaking B's reading, as CMS does not say how a supply's coinsurance splits across its months: from the first
    // month on, so $48.00 is $35.00 of August and $13.00 of September, leaving $22.00 of September.
    [InlineData(60, "2026-09-10", "48.00", "22.00")]
    public void A_three_month_supply_draws_on_each_of_its_months(int units, string later, string first, string second)
    {
        var result = PricingEngine.Standard.Price(
            Request(Dose(Pump, "JL") with { Units = units, DateOfService = On("2026-08-03") }, Dose(Pump, "JK") with { Id = "2", Units = 100, DateOfService = On(later) }),
            World);
        Invariants.Hold(result);
        Assert.Equal([first, second], [result.Requested.Estimate("1").Show()[3], result.Requested.Estimate("2").Show()[3]]);
    }

    // The limit is the patient's for the month across every claim (MLN4443820, page 3). Claims Breaking B cannot see may
    // have drawn on it, and an uploaded file's earlier claims carry only code, date and units (EDI-14): the amounts stand,
    // with what they leave out said.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Req", "PS-05")]
    [Trait("Req", "EDI-14")]
    [Trait("Rule", "part-b-drugs.insulin")]
    public void What_other_claims_drew_on_the_insulin_limit_is_said_never_guessed()
    {
        var alone = Assert.Single(Estimate(Dose(Pump, "JK") with { Units = 100 }).Checks, c => c.Rule == InsulinRule);
        Assert.Equal(CheckStatus.PartiallyChecked, alone.Status);
        Assert.Equal([ReasonCodes.RequiresClaimHistory], alone.Reasons.Codes());
        Assert.Equal([AmountKind.MedicarePayment, AmountKind.PatientResponsibility], alone.Affects);
        Assert.DoesNotContain(Estimate(Dose(Drug)).Checks, c => c.Rule == InsulinRule);

        // Only insulin for a pump in the same calendar month, on earlier claims in the file, is named.
        var request = Request(Dose(Pump, "JK") with { Units = 100, DateOfService = On("2026-08-10") }) with
        {
            Linked =
            [
                new LinkedLine(3, 1, Pump, On("2026-08-01"), 50),
                new LinkedLine(3, 2, Pump, On("2026-08-31"), 50),
                new LinkedLine(4, 1, Pump, On("2026-07-31"), 50),
                new LinkedLine(5, 1, Drug, On("2026-08-02"), 1),
            ],
        };
        var estimate = PricingEngine.Standard.Price(request, World).Requested.Estimate("1");
        var shared = Assert.Single(estimate.Checks, c => c.Rule == InsulinRule);
        Assert.Equal([ReasonCodes.InsulinLimitShared, ReasonCodes.RequiresClaimHistory], shared.Reasons.Codes());
        Assert.Equal(
            "Claim 3 in this file also had insulin for a pump in 2026-08. The part of the monthly coinsurance limit used there is not taken off this line, so the patient may owe less and Medicare pay more.",
            shared.Reasons[0].Text);
        Assert.Equal("35.00", estimate.Show()[3]);
        Assert.Contains(estimate.Attention, a => a.Reason.Code == ReasonCodes.InsulinLimitShared && a.Checks.Contains(InsulinRule));

        var several = request with { Linked = [.. request.Linked, new LinkedLine(6, 1, Pump, On("2026-08-20"), 50)] };
        Assert.StartsWith("Claims 3, 6 in this file", PricingEngine.Standard.Price(several, World).Requested.Estimate("1").Checks.Single(c => c.Rule == InsulinRule).Reasons[0].Text, StringComparison.Ordinal);

        // A three-month supply is for its month and the two after it (CR 13014.5): an earlier claim's JL line in June
        // reaches August, and this line's JL reaches a claim in October.
        string[] Named(LineRequest line, params LinkedLine[] linked) =>
            [.. PricingEngine.Standard.Price(Request(line) with { Linked = linked }, World).Requested.Estimate("1").Checks.Single(c => c.Rule == InsulinRule).Reasons.Codes()];
        var august = Dose(Pump, "JK") with { Units = 100, DateOfService = On("2026-08-10") };
        Assert.Equal([ReasonCodes.InsulinLimitShared, ReasonCodes.RequiresClaimHistory], Named(august, new LinkedLine(7, 1, Pump, On("2026-06-30"), 50) { Modifiers = ["JL"] }));
        Assert.Equal([ReasonCodes.RequiresClaimHistory], Named(august, new LinkedLine(7, 1, Pump, On("2026-05-31"), 50) { Modifiers = ["JL"] }));
        Assert.Equal([ReasonCodes.InsulinLimitShared, ReasonCodes.RequiresClaimHistory], Named(august with { Modifiers = ["JL"] }, new LinkedLine(8, 1, Pump, On("2026-10-01"), 50)));
        Assert.StartsWith(
            "Claim 8 in this file also had insulin for a pump in 2026-08 to 2026-10.",
            PricingEngine.Standard.Price(Request(august with { Modifiers = ["JL"] }) with { Linked = [new LinkedLine(8, 1, Pump, On("2026-10-01"), 50)] }, World)
                .Requested.Estimate("1").Checks.Single(c => c.Rule == InsulinRule).Reasons[0].Text,
            StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "part-b-drugs.insulin")]
    public void Insulin_for_a_pump_needs_to_say_for_how_long()
    {
        Assert.Equal(["4.00", ReasonCodes.MissingInput, ReasonCodes.MissingInput, ReasonCodes.MissingInput], Estimate(Dose(Pump)).Show());
        Assert.Equal(ReasonCodes.MissingInput, Estimate(Dose(Pump, "JK", "JL")).Show()[1]);
        Assert.Equal("4.00", Estimate(Dose(Pump) with { DateOfService = On("2023-04-30") }).Show()[1]);
        Assert.True(PricingEngine.Standard.Inputs(Dose(Pump), World).Inputs.Single(i => i.Input == "modifiers").Required);
        Assert.DoesNotContain("modifiers", PricingEngine.Standard.Inputs(Dose(Pump, "JL"), World).Inputs.Select(i => i.Input));
    }

    // CR 13014 (Transmittal 12013): for a from date of service in May or June 2023, suppliers bill a month of insulin or
    // less and append JK; a claim with JL is returned as unprocessable, and so is one with neither (13014.3.1).
    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "part-b-drugs.insulin")]
    public void Insulin_for_a_pump_in_May_or_June_2023_is_a_month_or_less_with_JK()
    {
        var june = Dose(Pump) with { DateOfService = On("2023-06-30") };
        Assert.Equal(["4.00", ReasonCodes.MissingInput, ReasonCodes.MissingInput, ReasonCodes.MissingInput], Estimate(june).Show());
        Assert.True(PricingEngine.Standard.Inputs(june, World).Inputs.Single(i => i.Input == "modifiers").Required);
        Assert.Equal("4.00", Estimate(june with { Modifiers = ["JK"] }).Show()[1]);
        foreach (var day in new[] { "2023-05-01", "2023-06-30" })
        {
            var three = Estimate(june with { DateOfService = On(day), Modifiers = ["JL"] });
            Assert.Equal(ReasonCodes.InputInvalid, three.Show()[0]);
            Assert.Equal(
                "Modifier JL is not valid: for May or June 2023, insulin for a pump is billed a month or less at a time, with JK; CMS returns a claim with JL as unprocessable.",
                three.Amounts[AmountKind.Allowed].Reason!.Text);
        }
    }

    // JZ attests that nothing was discarded (JW and JZ FAQ, answer 2); a modifier without a rule is reported.
    [Theory]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "part-b-drugs.modifiers")]
    [InlineData("JZ", CheckStatus.Checked)]
    [InlineData("KX", CheckStatus.Checked)]
    [InlineData("EY", CheckStatus.PartiallyChecked)]
    public void Modifiers_without_a_rule_are_reported(string modifier, CheckStatus expected)
    {
        var estimate = Estimate(Dose(Drug, modifier) with { Units = 2 });
        Assert.Equal("20.25", estimate.Show()[1]);
        Assert.Equal(expected, Assert.Single(estimate.Checks, c => c.Rule == "part-b-drugs.modifiers").Status);
    }

    // Chapter 17, 40, and the JW and JZ FAQ, answers 15 and 16: a discarded amount (JW) is a line of its own, paid like the
    // rest, beside a line for the amount given with the same code and neither JW nor JZ; 2 units at the synthetic limit are
    // $20.25. From October 1, 2023, a claim without that line is returned unprocessed (answers 5 and 13), even with a JZ
    // line for the same drug (answer 16). JW with JZ on one line says both that an amount was discarded and that none
    // was (answers 1 and 2), so it is never priced.
    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "part-b-drugs.modifiers")]
    public void A_discarded_amount_is_priced_beside_the_amount_given_never_alone_or_with_JZ()
    {
        var given = Dose(Drug) with { Units = 2 };
        var discarded = Dose(Drug, "JW") with { Id = "2", Units = 2 };
        var paired = Price(given, discarded);
        Assert.Equal(["20.25", "20.25"], [paired.Estimate("1").Show()[1], paired.Estimate("2").Show()[1]]);
        Assert.Equal(CheckStatus.Checked, Assert.Single(paired.Estimate("2").Checks, c => c.Rule == "part-b-drugs.modifiers").Status);

        // Both come from one container, so the amount given on another day is another's; and a surgical center's or a
        // hospital's line is on its own claim.
        Assert.Equal(ReasonCodes.DiscardedDrugUnpaired, Price(given with { DateOfService = Day.AddDays(1) }, discarded).Estimate("2").Show()[1]);
        Assert.Equal(ReasonCodes.DiscardedDrugUnpaired, Price(given with { Setting = AscSystem.Setting }, discarded).Estimate("2").Show()[1]);

        // Another modifier on the line for the amount given still pairs it.
        Assert.Equal("20.25", Price(Dose(Drug, "KX") with { Units = 2 }, discarded).Estimate("2").Show()[1]);

        // A line refused for its units bills no amount given (FAQ, answer 15: "the number of units administered").
        foreach (var others in new[] { Array.Empty<LineRequest>(), [Dose(Drug, "JZ") with { Units = 2 }], [Dose(Pump) with { Units = 2 }], [Dose(Drug) with { Units = 1.5m }] })
        {
            var alone = Price([.. others, discarded]).Estimate("2").Amounts[AmountKind.Allowed].Reason!;
            Assert.Equal(ReasonCodes.DiscardedDrugUnpaired, alone.Code);
            Assert.Contains(Drug, alone.Text, StringComparison.Ordinal);
        }

        var before = On("2023-09-30");
        Assert.Equal("20.25", Price(discarded with { DateOfService = before }).Estimate("2").Show()[1]);

        foreach (var day in new[] { Day, before })
        {
            var both = Price(given with { DateOfService = day }, Dose(Drug, "JW", "JZ") with { Id = "2", Units = 2, DateOfService = day }).Estimate("2");
            Assert.Equal(ReasonCodes.ModifiersConflict, both.Show()[1]);
            Assert.Contains("JW and JZ", both.Amounts[AmountKind.Allowed].Reason!.Text, StringComparison.Ordinal);
        }

        static Encounter? Price(params LineRequest[] lines)
        {
            var result = PricingEngine.Standard.Price(Request(lines), World);
            Invariants.Hold(result);
            return result.Requested;
        }
    }

    // MLN4443820: insulin for a pump is supplied as durable medical equipment and billed to a DME MAC, and the NCCI Policy
    // Manual's introduction applies MUEs to claims sent to DME MACs: the DME supplier table, not the practitioner edits.
    // Other drugs go to the A/B MAC, against the practitioner tables. The edits are made up, so the two tables differ:
    // 100 units of pump insulin at the synthetic $4.00 are $400.00, within the supplier's 300 and above the practitioner's 1.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    [Trait("Rule", "common.ptp-edits")]
    public void Insulin_for_a_pump_is_tested_against_the_supplier_edits_and_other_drugs_against_the_practitioners()
    {
        var data = World.WithEdits(
            pairs: Pairs(edits: (Drug, Pump, '0')),
            practitioner: Limits(limits: [(Drug, 1, 1), (Pump, 1, 1)]),
            supplier: Limits(limits: [(Drug, 300, 1), (Pump, 300, 1)]));
        var result = PricingEngine.Standard.Price(Request(Dose(Drug) with { Units = 2 }, Dose(Pump, "JK") with { Id = "2", Units = 100 }), data);
        Invariants.Hold(result);

        var pump = result.Requested.Estimate("2");
        Assert.Equal("400.00", pump.Amounts[AmountKind.Allowed].Show());
        Assert.Equal(ReasonCodes.NoEditMatched, Assert.Single(Assert.Single(pump.Checks, c => c.Rule == "common.mue").Findings).Reason.Code);
        Assert.DoesNotContain(pump.Checks, c => c.Rule is "common.ptp-edits" or "common.add-on-edits");

        var drug = result.Requested.Estimate("1");
        Assert.Equal("0.00", drug.Amounts[AmountKind.Allowed].Show());
        var mue = Assert.Single(drug.Checks, c => c.Rule == "common.mue");
        Assert.Equal(ReasonCodes.MueLineDenied, Assert.Single(mue.Findings).Reason.Code);
        Assert.Contains("ncci-mue-dme-supplier", PricingEngine.Standard.Datasets["part-b-drugs"]);

        // A supplier can bill other drugs to a DME MAC too, such as immune globulin given at home (MLN3191598), whose
        // claims the supplier table tests. The request does not say which contractor is billed, so where the tables
        // differ, the check says which it took.
        Assert.Equal(CheckStatus.PartiallyChecked, mue.Status);
        Assert.Equal(
            "Checked against the practitioner table, as for a claim to an A/B MAC. A supplier's claim to a DME MAC, such as one for a drug given at home, is checked against the DME supplier table, which would allow these units.",
            Assert.Single(mue.Reasons, r => r.Code == ReasonCodes.MueTableAssumed).Text);

        // Where both tables decide alike, it is checked.
        var alike = PricingEngine.Standard.Price(Request(Dose(Drug)), data).Requested.Estimate();
        Assert.Equal(CheckStatus.Checked, Assert.Single(alike.Checks, c => c.Rule == "common.mue").Status);
    }

    // A refusal of the line's own inputs by its payment system is said with its inputs, as one the request makes, so a
    // bulk job's review flags it before pricing (EDI-07, MOD-03).
    [Fact]
    [Trait("Req", "ENG-06")]
    [Trait("Req", "EDI-07")]
    public void Inputs_say_when_the_payment_system_refuses_the_line_as_entered()
    {
        Assert.Equal(ReasonCodes.ModifiersConflict, PricingEngine.Standard.Inputs(Dose(Drug, "JW", "JZ"), World, dates: false).Unavailable?.Code);
        Assert.Equal(ReasonCodes.InputInvalid, PricingEngine.Standard.Inputs(Dose(Drug) with { Units = 1.5m }, World, dates: false).Unavailable?.Code);
        Assert.Null(PricingEngine.Standard.Inputs(Dose(Drug, "JZ"), World, dates: false).Unavailable);
    }

    [Fact]
    [Trait("Req", "ENG-06")]
    public void Inputs_say_what_one_unit_is()
    {
        var inputs = PricingEngine.Standard.Inputs(Dose(Drug), World).Inputs;
        Assert.Equal(["units", "charge", "deductible"], inputs.Select(i => i.Input));
        Assert.Equal("One unit is 10 MG.", inputs[0].Reason);
        Assert.Equal("1", inputs[0].Default);
    }

    [Fact]
    [Trait("Req", "WS-02")]
    public void Units_cite_the_dosage_in_the_file()
    {
        var units = PricingEngine.Standard.Inputs(Dose(Drug), World).Inputs[0];
        Assert.Equal(("part-b-drugs.limit", "One unit", "10 MG"), (units.Rule, units.Indicator!.Name, units.Indicator.Value));
        Assert.Equal("dosage", Assert.IsType<RowSource>(units.Indicator.Source).Field);
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    public void Without_a_release_for_the_date_there_is_no_amount()
    {
        var data = World with { Drugs = Dataset("part-b-drugs", Release(Drugs, Span("2026-04-01", "2026-07-01"))) };
        foreach (var code in new[] { Drug, Unlisted, NotPayable })
        {
            Assert.Equal(ReasonCodes.NoDataForDate, Estimate(Dose(code), data).Show()[0]);
        }

        Assert.Equal(On("2026-06-30"), Assert.Single(PricingEngine.Standard.Price(Request(Dose(Drug)), data).Offer!.Sets).Date);
    }

    // A reference date is offered for the claim as it is (ENG-12): a line held out of it still gives the discarded amount
    // its line for the amount given (EDI-07; JW and JZ FAQ, answers 15 and 16).
    [Fact]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "EDI-07")]
    public void A_reference_date_is_offered_for_the_claim_with_its_held_lines()
    {
        var data = World with { Drugs = Dataset("part-b-drugs", Release(Drugs, Span("2026-04-01", "2026-07-01"))) };
        foreach (var day in new DateOnly?[] { null, Day })
        {
            var result = PricingEngine.Standard.Price(Held(day), data);
            Invariants.Hold(result);
            Assert.Equal(On("2026-06-30"), Assert.Single(result.Offer!.Sets).Date);
        }

        // Held out without a date, it may be the one; on another date, it is not.
        Assert.NotEqual(ReasonCodes.DiscardedDrugUnpaired, PricingEngine.Standard.Price(Held(null), World).Requested.Estimate().Show()[1]);
        Assert.Equal(ReasonCodes.DiscardedDrugUnpaired, PricingEngine.Standard.Price(Held(Day.AddDays(1)), World).Requested.Estimate().Show()[1]);

        static PricingRequest Held(DateOnly? day) => Request(Dose(Drug, "JW")) with { HeldOut = [new HeldLine("2", Drug, [], day)] };
    }

    // Chapter 17, 50: from February 1, 2001, "payment for any drug or biological covered under Part B of Medicare may be
    // made only on an assignment-related basis", so assignment is no assumption.
    [Fact]
    [Trait("Req", "ENG-07")]
    public void Assignment_is_not_assumed()
    {
        Assert.DoesNotContain(ReasonCodes.DefaultAssignment, Estimate(Dose(Drug)).Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.DefaultAssignment, Estimate(Dose(Drug) with { Participation = Participation.NonAssigned }).Facts.Labels.Codes());
    }

    // CMS's 2026-2027 seasonal vaccine file: limits from August 1, 2026 "Unless Otherwise Noted in Notes Column", where a
    // row has "Effective 08/27/2026". The July file has the last season's, with a note to see the seasonal page; October's
    // has the new ones. The codes are made-up strings in the Level I shape; so are the amounts.
    private const string InfluenzaNote = "see the Seasonal Influenza Vaccines Pricing webpage for current payment limits and effective dates";
    private const string CovidNote = "See COVID-19 vaccine pricing webpage for payment effective dates";

    private static readonly string Influenza = LevelOne('1');
    private static readonly string LateInfluenza = LevelOne('2');
    private static readonly string Covid = LevelOne('3');
    private static readonly string NewInfluenza = LevelOne('4');
    private static readonly string Dropped = LevelOne('5');
    private const string Antibody = "Q0224";

    private static string LevelOne(char last) => new string('0', 4) + last;

    private static Snapshot Season(bool seasonal = true)
    {
        static DrugLimit Vaccine(decimal limit, string? note) => Limit(limit, 0) with { Notes = note };
        var july = new Dictionary<string, DrugLimit>
        {
            [Antibody] = Vaccine(500, CovidNote),
            [Covid] = Vaccine(100, CovidNote),
            [Dropped] = Vaccine(15, InfluenzaNote),
            [Influenza] = Vaccine(20, InfluenzaNote),
            [LateInfluenza] = Vaccine(30, InfluenzaNote),
        };
        var october = new Dictionary<string, DrugLimit>
        {
            [Covid] = Vaccine(111, CovidNote),
            [Influenza] = Vaccine(23, InfluenzaNote),
            [LateInfluenza] = Vaccine(34, InfluenzaNote),
            [NewInfluenza] = Vaccine(45, InfluenzaNote),
        };
        var season = new Dictionary<string, DrugLimit>
        {
            [Covid] = Vaccine(110, "Effective 08/27/2026"),
            [Influenza] = Vaccine(22, null),
            [LateInfluenza] = Vaccine(33, "Effective 08/24/2026"),
            [NewInfluenza] = Vaccine(44, "Effective 08/05/2026"),
        };
        DrugRelease Of(Dictionary<string, DrugLimit> limits) => Drugs with { Limits = limits.ToFrozenDictionary() };
        return World with
        {
            CptContent = true,
            Codes = Dataset("hcpcs", Release(new CodeSet([.. july.Keys.Append(NewInfluenza).Select(c => Code(c))], []), Years)),
            Drugs = Dataset("part-b-drugs", Release(Of(july), Span("2026-07-01", "2026-10-01")), Release(Of(october), Span("2026-10-01", "2027-01-01"))),
            SeasonalVaccines = seasonal ? Dataset("seasonal-vaccines", Release(Of(season), Span("2026-08-01", "2027-08-01"))) : World.SeasonalVaccines,
        };
    }

    [Theory]
    [Trait("Req", "PS-08")]
    [Trait("Req", "ENG-08")]
    [Trait("Rule", "part-b-drugs.seasonal-vaccines")]
    [InlineData('1', "2026-07-31", "20.00", "part-b-drugs")]
    [InlineData('1', "2026-08-01", "22.00", "seasonal-vaccines")]
    [InlineData('1', "2026-09-30", "22.00", "seasonal-vaccines")]
    [InlineData('1', "2026-10-01", "23.00", "part-b-drugs")]
    [InlineData('2', "2026-07-31", "30.00", "part-b-drugs")]
    [InlineData('2', "2026-08-23", ReasonCodes.CodeNotYet, null)]
    [InlineData('2', "2026-08-24", "33.00", "seasonal-vaccines")]
    [InlineData('3', "2026-08-26", "100.00", "part-b-drugs")]
    [InlineData('3', "2026-08-27", "110.00", "seasonal-vaccines")]
    [InlineData('3', "2026-10-01", "111.00", "part-b-drugs")]
    [InlineData('4', "2026-08-04", ReasonCodes.CodeNotYet, null)]
    [InlineData('4', "2026-08-05", "44.00", "seasonal-vaccines")]
    [InlineData('5', "2026-07-31", "15.00", "part-b-drugs")]
    [InlineData('5', "2026-08-01", ReasonCodes.NoRateListed, null)]
    public void A_seasons_vaccines_are_priced_from_the_day_their_limits_start(char code, string day, string expected, string? dataset)
    {
        var estimate = Estimate(Dose(LevelOne(code)) with { DateOfService = On(day) }, Season(), DeductibleStatus.NotMet);
        Assert.Equal((expected, dataset), (estimate.Show()[1], estimate.Facts.RateSource?.Dataset));
        if (dataset is not null)
        {
            // Preventive, so the patient pays nothing, from the same row as the limit.
            Assert.Equal("0.00", estimate.Show()[3]);
            Assert.Equal((dataset, dataset == "part-b-drugs" ? "part-b-drugs.limit" : "part-b-drugs.seasonal-vaccines"), (Assert.IsType<RowSource>(estimate.Trace[0].Inputs[0].Source).Dataset, estimate.Trace[0].Rule));
        }
    }

    // Without the seasonal file, the July file's limit for a vaccine may be out of date, so it is not used (ENG-11). An
    // antibody with the same note has no seasonal limit.
    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "part-b-drugs.seasonal-vaccines")]
    public void Without_the_seasonal_file_last_seasons_limit_is_not_used()
    {
        var data = Season(seasonal: false);
        string[] Show(string code, string day) => Estimate(Dose(code) with { DateOfService = On(day) }, data, DeductibleStatus.Met).Show();
        Assert.Equal(["20.00", "111.00", "500.00"], [Show(Influenza, "2026-07-31")[1], Show(Covid, "2026-10-01")[1], Show(Antibody, "2026-08-01")[1]]);
        foreach (var code in new[] { Influenza, Covid })
        {
            var gap = Estimate(Dose(code) with { DateOfService = On("2026-08-01") }, data).Amounts[AmountKind.Allowed].Reason!;
            Assert.Equal(ReasonCodes.NoDataForDate, gap.Code);
            Assert.Contains("easonal vaccine", gap.Text, StringComparison.Ordinal);
        }

        // With the file, an antibody keeps its quarterly limit, and comparing dates finds the day each limit starts.
        Assert.Equal("500.00", Estimate(Dose(Antibody) with { DateOfService = On("2026-09-01") }, Season()).Show()[1]);
        Assert.Contains(On("2026-08-27"), Season().ChangesFor([Covid], [], On("2026-07-01"), On("2026-12-31")));
    }

    // Claims Processing Manual, chapter 17, 80.7, effective January 1, 2006: the fees CMS states. 20 percent of each is the
    // patient's, and Medicare pays the rest less 2 percent.
    [Theory]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "part-b-drugs.pharmacy-fees")]
    [InlineData("G0333", 1, "57.00", "44.69", "11.40")]
    [InlineData("Q0510", 1, "50.00", "39.20", "10.00")]
    [InlineData("Q0511", 1, "24.00", "18.82", "4.80")]
    [InlineData("Q0512", 2, "32.00", "25.09", "6.40")]
    [InlineData("Q0513", 1, "33.00", "25.87", "6.60")]
    [InlineData("Q0514", 1, "66.00", "51.74", "13.20")]
    public void A_pharmacys_fee_is_the_one_cms_sets(string code, int units, string allowed, string medicare, string patient)
    {
        var estimate = Estimate(Dose(code) with { Units = units }, Pharmacy, DeductibleStatus.Met);
        Assert.Equal([allowed, allowed, medicare, patient], estimate.Show());
        Assert.Equal($"pharmacy-fee-{code.ToLowerInvariant()}", Assert.IsType<PolicySource>(estimate.Trace[0].Inputs[0].Source).Parameter.Name);
        Assert.Null(estimate.Facts.RateSource);
        // The manual requires assignment for drugs, not for these fees.
        Assert.Contains(estimate.Facts.Labels, l => l.Code == ReasonCodes.DefaultAssignment);

        var history = Assert.Single(estimate.Checks, c => c.Rule == "part-b-drugs.pharmacy-fees");
        Assert.Equal((CheckStatus.PartiallyChecked, ReasonCodes.RequiresClaimHistory), (history.Status, Assert.Single(history.Reasons).Code));
    }

    // 80.7: one first prescription, and one fee for inhalation drugs, for the same 30 or 90 days, with a refill's paid from
    // 7 days before their end; one fee after a transplant; and G0333 once, for a patient's first inhalation drugs, so never
    // after another fee for them.
    [Theory]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "part-b-drugs.pharmacy-fees")]
    [InlineData("Q0511", "Q0511", 22, ReasonCodes.InputInvalid)]
    [InlineData("Q0511", "Q0511", 23, "24.00")]
    [InlineData("Q0511", "Q0511", -22, ReasonCodes.InputInvalid)]
    [InlineData("Q0511", "Q0512", 0, "16.00")]
    [InlineData("G0333", "Q0513", 22, ReasonCodes.InputInvalid)]
    [InlineData("G0333", "Q0513", 23, "33.00")]
    [InlineData("G0333", "G0333", 300, ReasonCodes.InputInvalid)]
    [InlineData("Q0513", "G0333", 300, ReasonCodes.InputInvalid)]
    [InlineData("Q0514", "G0333", 0, ReasonCodes.InputInvalid)]
    [InlineData("G0333", "G0333", -300, "57.00")]
    [InlineData("Q0513", "G0333", -23, "57.00")]
    [InlineData("Q0514", "Q0513", 82, ReasonCodes.InputInvalid)]
    [InlineData("Q0514", "Q0513", 83, "33.00")]
    [InlineData("Q0514", "Q0513", -23, "33.00")]
    [InlineData("Q0510", "Q0510", 300, ReasonCodes.InputInvalid)]
    [InlineData("Q0510", "Q0511", 0, "24.00")]
    public void A_second_fee_for_the_same_days_is_refused(string first, string second, int days, string expected)
    {
        var result = PricingEngine.Standard.Price(Request(Dose(first), Dose(second) with { Id = "2", DateOfService = Day.AddDays(days) }), Pharmacy);
        Invariants.Hold(result);
        Assert.Equal(expected, result.Requested.Estimate("2").Show()[1]);
    }

    // A first fee refused for an earlier one pays for no days, so it takes none from a later refill.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "part-b-drugs.pharmacy-fees")]
    public void A_refused_first_fee_blocks_no_other()
    {
        var lines = new[] { Dose("Q0513"), Dose("G0333") with { Id = "2", DateOfService = Day.AddDays(10) }, Dose("Q0513") with { Id = "3", DateOfService = Day.AddDays(30) } };
        var result = PricingEngine.Standard.Price(Request(lines), Pharmacy).Requested;
        Assert.Equal(["33.00", ReasonCodes.InputInvalid, "33.00"], lines.Select(l => result.Estimate(l.Id).Show()[1]));
    }

    [Theory]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "part-b-drugs.pharmacy-fees")]
    [InlineData("Q0513", "The number of units is not valid: Medicare pays Q0513 once for each 30 days.")]
    [InlineData("Q0510", "The number of units is not valid: Medicare pays Q0510 once.")]
    public void A_fee_is_one_unit(string code, string expected) =>
        Assert.Equal(expected, Estimate(Dose(code) with { Units = 2 }, Pharmacy).Amounts[AmountKind.Allowed].Reason!.Text);

    private static readonly string[] PharmacyFees = ["G0333", "Q0510", "Q0511", "Q0512", "Q0513", "Q0514"];

    private static Snapshot Pharmacy => World with
    {
        Codes = Dataset("hcpcs", Release(new CodeSet([.. PharmacyFees.Select(c => Code(c, pricing: "46"))], []), Years)),
        Policy = Engine.Policy.BuiltIn,
    };

    private static DrugLimit Limit(decimal? limit, decimal? coinsurance) => new("10 MG", limit, coinsurance, Row("rate_drug", 1));

    private static LineRequest Dose(string code, params string[] modifiers) => new() { Id = "1", Code = code, Modifiers = modifiers, DateOfService = Day, Units = 1 };

    private static LineEstimate Estimate(LineRequest line, Snapshot? data = null, DeductibleStatus? deductible = null)
    {
        var request = deductible is { } status ? Request(line).With(status, year: line.DateOfService.Year) : Request(line);
        var result = PricingEngine.Standard.Price(request, data ?? World);
        Invariants.Hold(result);
        return result.Requested.Estimate();
    }
}
