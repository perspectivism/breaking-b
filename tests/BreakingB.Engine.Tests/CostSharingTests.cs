using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>What Medicare and the patient pay, by made-up rates and policy. The steps are those of ADJ-08.</summary>
public sealed class CostSharingTests
{
    [Theory]
    [Trait("Req", "ADJ-05")]
    [Trait("Req", "ADJ-06")]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "ADJ-08")]
    [Trait("Rule", "common.coinsurance")]
    [Trait("Rule", "common.deductible")]
    [Trait("Rule", "common.sequestration")]
    [InlineData(DeductibleStatus.Met, null, "156.80", "40.00")]
    [InlineData(DeductibleStatus.NotMet, null, "78.40", "120.00")]
    [InlineData(DeductibleStatus.PartlyMet, 30, "133.28", "64.00")]
    [InlineData(DeductibleStatus.PartlyMet, 0, "156.80", "40.00")]
    [InlineData(DeductibleStatus.Unknown, null, "met 156.80, not met 78.40", "met 40.00, not met 120.00")]
    public void Allowed_amount_is_split(DeductibleStatus status, int? remaining, string medicare, string patient)
    {
        var result = Price(Request(Line("1")).With(status, remaining), Data(), SyntheticSystem.Of(200));
        Assert.Equal(["200.00", "200.00", medicare, patient], result.Requested.Estimate().Show());
    }

    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "ENG-07")]
    public void Unknown_deductible_is_a_labeled_default()
    {
        var unknown = Price(Request(Line("1")), Data(), SyntheticSystem.Of(200)).Requested.Estimate();
        Assert.Contains(ReasonCodes.DefaultDeductible, unknown.Facts.Labels.Codes());
        Assert.Equal([DeductibleCase.Met, DeductibleCase.NotMet], unknown.Trace.Select(s => s.Case).OfType<DeductibleCase>().Distinct());
        var met = Price(Request(Line("1")).With(DeductibleStatus.Met), Data(), SyntheticSystem.Of(200)).Requested.Estimate();
        Assert.DoesNotContain(ReasonCodes.DefaultDeductible, met.Facts.Labels.Codes());
        Assert.All(met.Trace, s => Assert.Null(s.Case));
    }

    [Fact]
    [Trait("Req", "ADJ-07")]
    public void Remaining_deductible_cannot_be_more_than_the_annual()
    {
        var refused = Price(Request(Line("1")).With(DeductibleStatus.PartlyMet, 100.01m), Data(), SyntheticSystem.Of(200));
        var problem = Assert.Single(refused.Problems);
        Assert.Equal(ReasonCodes.DeductibleTooLarge, problem.Code);
        Assert.Equal("The remaining deductible for 2026 cannot be more than the annual $100.00.", problem.Text);
        Assert.Empty(Price(Request(Line("1")).With(DeductibleStatus.PartlyMet, 100), Data(), SyntheticSystem.Of(200)).Problems);
        Assert.Equal([ReasonCodes.InputInvalid], Price(Request(Line("1")).With(DeductibleStatus.PartlyMet, 9.999m), Data(), SyntheticSystem.Of(200)).Problems.Codes());

        // Without the annual amount there is nothing to check it against, so it is not used.
        Assert.Equal("no_data_for_date", Price(Request(Line("1")).With(DeductibleStatus.PartlyMet, 5000), Data(policy: Policy(null, Policy.Deductible)), SyntheticSystem.Of(200)).Requested.Estimate().Show()[3]);
        Assert.Equal([ReasonCodes.InputInvalid], Price(Request(Line("1")).With(DeductibleStatus.PartlyMet), Data(), SyntheticSystem.Of(200)).Problems.Codes());
    }

    // Payment reconciliation (RCN-02) prices a line again with the deductible and coinsurance its remittance reports: the
    // same steps as Allowed_amount_is_split with 30 of deductible left, (200 - 30 - 34) x 0.98 = 133.28.
    [Fact]
    [Trait("Req", "RCN-02")]
    [Trait("Rule", "common.coinsurance")]
    [Trait("Rule", "common.deductible")]
    [Trait("Rule", "common.sequestration")]
    public void Reported_deductible_and_coinsurance_replace_the_estimated_ones()
    {
        var reported = Request(Line("1")) with { Reported = new Dictionary<string, ReportedShare> { ["1"] = new(30m, 34m) } };
        var estimate = Price(reported, Data(), SyntheticSystem.Of(200)).Requested.Estimate();
        Assert.Equal(["200.00", "200.00", "133.28", "64.00"], estimate.Show());
        Assert.Contains(estimate.Trace.SelectMany(s => s.Inputs), i => i.Source is EntrySource { Input: "reportedCoinsurance" } && i.Value == 34m);
        Assert.All(estimate.Trace, s => Assert.Null(s.Case));

        // More than the allowed amount leaves no Medicare payment to compare.
        var over = Request(Line("1")) with { Reported = new Dictionary<string, ReportedShare> { ["1"] = new(150m, 60m) } };
        Assert.Equal(["200.00", "200.00", ReasonCodes.ReportedShareExceedsAllowed, "210.00"], Price(over, Data(), SyntheticSystem.Of(200)).Requested.Estimate().Show());
    }

    // The remittance allowed less than the estimate: its coinsurance, a fifth of that, is a fifth of the estimate too, so the
    // difference is Medicare's alone. 200 - 30 = 170, of which 34 is the patient's: (170 - 34) x 0.98 = 133.28.
    [Fact]
    [Trait("Req", "RCN-02")]
    [Trait("Rule", "common.coinsurance")]
    public void A_reported_coinsurance_is_the_same_share_of_an_estimate_that_allows_another_amount()
    {
        LineEstimate Reported(decimal deductible, decimal coinsurance, decimal allowed) =>
            Price(Request(Line("1")) with { Reported = new Dictionary<string, ReportedShare> { ["1"] = new(deductible, coinsurance, allowed) } }, Data(), SyntheticSystem.Of(200)).Requested.Estimate();

        Assert.Equal(["200.00", "200.00", "133.28", "64.00"], Reported(30m, 24m, 150m).Show());
        Assert.Contains(Reported(30m, 24m, 150m).Trace.SelectMany(s => s.Inputs), i => i.Source is EntrySource { Input: "reportedAllowed" } && i.Value == 150m);
        Assert.Equal(["200.00", "200.00", "133.28", "64.00"], Reported(30m, 34m, 200m).Show());

        // The deductible took all Medicare allowed: what more it would have taken is not known.
        Assert.Equal(["200.00", "200.00", ReasonCodes.ReportedDeductibleTookAll, ReasonCodes.ReportedDeductibleTookAll], Reported(150m, 0m, 150m).Show());
    }

    // A draws 60 of 100, B the other 40: 80 - 40 = 40, of which the patient owes 8.
    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "common.deductible")]
    public void Balance_is_drawn_down_across_lines()
    {
        var result = Price(Request(Line("1", A), Line("2", B)).With(DeductibleStatus.NotMet), Data(), SyntheticSystem.Of(60, 80)).Requested;
        Assert.Equal(["60.00", "60.00", "0.00", "60.00"], result.Estimate("1").Show());
        Assert.Equal(["80.00", "80.00", "31.36", "48.00"], result.Estimate("2").Show());
        Assert.Equal("31.36", result.Total(AmountKind.MedicarePayment).Amount.Show());
        Assert.Equal("108.00", result.Total(AmountKind.PatientResponsibility).Amount.Show());
        Assert.Contains(ReasonCodes.DefaultDeductibleOrder, result.Estimate("1").Facts.Labels.Codes());

        // The second line's balance comes from the first line's trace.
        var applied = Assert.Single(result.Estimate("2").Trace, s => s.Result.Name == "Deductible applied");
        var source = Assert.IsType<StepSource>(applied.Inputs[1].Source);
        Assert.Equal("1", source.Line);
        Assert.Equal(applied.Inputs[1].Value, Assert.Single(result.Estimate("1").Trace, s => s.Number == source.Step).Result.Value);
    }

    [Fact]
    [Trait("Req", "ADJ-07")]
    public void Balance_goes_to_the_earlier_date_first()
    {
        var result = Price(Request(Line("1", A), Line("2", B, Day.AddDays(-1))).With(DeductibleStatus.NotMet), Data(), SyntheticSystem.Of(60, 80)).Requested;
        Assert.Equal("80.00", result.Estimate("2").Amounts[AmountKind.PatientResponsibility].Show());
        Assert.Equal("28.00", result.Estimate("1").Amounts[AmountKind.PatientResponsibility].Show());
    }

    [Fact]
    [Trait("Req", "ADJ-07")]
    public void Each_case_has_its_own_balance()
    {
        var result = Price(Request(Line("1", A), Line("2", B)), Data(), SyntheticSystem.Of(60, 80)).Requested;
        Assert.Equal("met 12.00, not met 60.00", result.Estimate("1").Amounts[AmountKind.PatientResponsibility].Show());
        Assert.Equal("met 16.00, not met 48.00", result.Estimate("2").Amounts[AmountKind.PatientResponsibility].Show());
        Assert.Equal("met 28.00, not met 108.00", result.Total(AmountKind.PatientResponsibility).Amount.Show());
    }

    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Req", "ADJ-07")]
    [Trait("Rule", "common.deductible")]
    public void Line_exempt_from_the_deductible_leaves_it_alone()
    {
        var rates = new SyntheticSystem((A, 60, Always), (B, 80, Always)) { NoDeductible = [A] };
        var result = Price(Request(Line("1", A), Line("2", B)).With(DeductibleStatus.NotMet), Data(), rates).Requested;
        Assert.Equal("12.00", result.Estimate("1").Amounts[AmountKind.PatientResponsibility].Show());
        Assert.Equal("80.00", result.Estimate("2").Amounts[AmountKind.PatientResponsibility].Show());
    }

    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Rule", "common.deductible")]
    public void Each_calendar_year_has_its_own_balance()
    {
        var request = Request(Line("1", A, On("2026-12-30")), Line("2", A, On("2027-01-02")));
        var both = Price(request.With(DeductibleStatus.NotMet).With(DeductibleStatus.NotMet, year: 2027), Data(), SyntheticSystem.Of(60)).Requested;
        Assert.Equal("60.00", both.Estimate("1").Amounts[AmountKind.PatientResponsibility].Show());
        Assert.Equal("60.00", both.Estimate("2").Amounts[AmountKind.PatientResponsibility].Show());

        // What was entered for one year says nothing about another.
        var one = Price(request.With(DeductibleStatus.Met), Data(), SyntheticSystem.Of(60)).Requested;
        Assert.Equal("12.00", one.Estimate("1").Amounts[AmountKind.PatientResponsibility].Show());
        Assert.Equal("met 12.00, not met 60.00", one.Estimate("2").Amounts[AmountKind.PatientResponsibility].Show());
    }

    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "ENG-09")]
    public void Lines_left_out_of_the_drawdown_are_named()
    {
        var rates = new SyntheticSystem((A, 60, Always), (B, 80, Span("2026-01-01", "2026-02-01")));
        var result = Price(Request(Line("1", A), Line("2", B)).With(DeductibleStatus.NotMet), Data(), rates).Requested;
        var label = Assert.Single(result.Estimate("1").Facts.Labels, l => l.Code == ReasonCodes.PricedLinesOnly);
        Assert.Equal("For priced lines only. Not included: line 2.", label.Text);
        Assert.Contains(label, result!.Labels);
        Assert.Equal("60.00", result.Estimate("1").Amounts[AmountKind.PatientResponsibility].Show());
        Assert.Contains(label, Assert.Single(result.Total(AmountKind.PatientResponsibility).Subtotals).Labels);
        Assert.DoesNotContain(label, Assert.Single(result.Total(AmountKind.Allowed).Subtotals).Labels);
    }

    // Facility: 200. Elsewhere: 50. Whatever comes next finds 0 or 50 of the 100 left.
    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "ENG-09")]
    public void Several_lines_left_out_are_named_in_words()
    {
        var rates = new SyntheticSystem((A, 60, Always), (B, 80, Span("2026-01-01", "2026-02-01")));
        var result = Price(Request(Line("1", A), Line("2", B), Line("3", B)).With(DeductibleStatus.NotMet), Data(), rates).Requested;
        var label = Assert.Single(result.Estimate("1").Facts.Labels, l => l.Code == ReasonCodes.PricedLinesOnly);
        Assert.Equal("For priced lines only. Not included: lines 2 and 3.", label.Text);
    }

    // Lines left out in two years, one of them a year with no priced line: each year's label names all of them, in order.
    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "ENG-09")]
    public void Each_years_balance_names_its_own_lines_left_out_and_the_estimate_names_every_one()
    {
        var rates = new SyntheticSystem((A, 60, Always), (B, 80, Span("2026-01-01", "2026-02-01")));
        var result = Price(Request(Line("1", A), Line("4", B, On("2027-03-01")), Line("2", B), Line("3", A, On("2027-03-01"))).With(DeductibleStatus.NotMet), Data(), rates).Requested!;
        Assert.Equal("For priced lines only. Not included: line 2.", Assert.Single(result.Estimate("1").Facts.Labels, l => l.Code == ReasonCodes.PricedLinesOnly).Text);
        Assert.Equal("For priced lines only. Not included: line 4.", Assert.Single(result.Estimate("3").Facts.Labels, l => l.Code == ReasonCodes.PricedLinesOnly).Text);
        const string Every = "For priced lines only. Not included: lines 2 and 4.";
        Assert.Equal(Every, Assert.Single(result.Labels, l => l.Code == ReasonCodes.PricedLinesOnly).Text);
        var split = result.Totals.Where(t => t.Kind is AmountKind.MedicarePayment or AmountKind.PatientResponsibility).SelectMany(t => t.Subtotals.SelectMany(s => s.Labels).Concat(t.Labels)).Where(l => l.Code == ReasonCodes.PricedLinesOnly).ToList();
        Assert.NotEmpty(split);
        Assert.All(split, l => Assert.Equal(Every, l.Text));
    }

    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "ENG-09")]
    public void A_year_with_every_line_priced_is_not_labeled_for_priced_lines_only()
    {
        // Line 2, in 2027, has no rate: it cannot change the 2026 balance, so line 1 keeps its estimate unlabeled; the
        // estimate as a whole still names line 2.
        var rates = new SyntheticSystem((A, 60, Always), (B, 80, Span("2026-01-01", "2026-02-01")));
        var result = Price(Request(Line("1", A), Line("2", B, On("2027-03-01"))).With(DeductibleStatus.NotMet), Data(), rates).Requested!;
        Assert.DoesNotContain(result.Estimate("1").Facts.Labels, l => l.Code == ReasonCodes.PricedLinesOnly);
        Assert.Equal("For priced lines only. Not included: line 2.", Assert.Single(result.Labels, l => l.Code == ReasonCodes.PricedLinesOnly).Text);
    }

    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "PS-04")]
    public void Settings_that_exclude_each_other_do_not_share_a_balance()
    {
        var rates = new SyntheticSystem((A, 200, Always), (B, 100, Always))
        {
            Within = l => l.Line.Code == A ? ["facility", "elsewhere"] : [null],
            SettingRates = { ["elsewhere"] = 0.25m },
        };
        var result = Price(Request(Line("1", A), Line("2", B)).With(DeductibleStatus.NotMet), Data(), rates).Requested;
        Assert.Equal(["120.00", "50.00"], result.Line("1").Estimates.Select(e => e.Amounts[AmountKind.PatientResponsibility].Show()));
        Assert.Equal(["100.00", "100.00", ReasonCodes.DeductibleNotTheSame, ReasonCodes.DeductibleNotTheSame], result.Estimate("2").Show());
        Assert.Equal("How much of the deductible is left for this line depends on where the patient was seen.", result.Estimate("2").Amounts[AmountKind.MedicarePayment].Reason!.Text);

        // What each answer comes to, of the 100.00 the synthetic deductible has: line 1 takes all of it, or 50.00 (ADJ-07).
        Assert.Equal(
            ["facility: 78.40, 1.60, 20.00", "elsewhere: 39.20, 0.80, 60.00"],
             result.Estimate("2").Answers.Select(a => $"{a.Setting}: {a.MedicarePayment.Show()}, {a.Sequestration.Show()}, {a.PatientResponsibility.Show()}"));
        var open = Price(Request(Line("1", A), Line("2", B)), Data(), rates).Requested;
        Assert.Equal(
            ["facility: 78.40, 1.60, 20.00", "elsewhere: met 78.40, not met 39.20, met 1.60, not met 0.80, met 20.00, not met 60.00"],
            open.Estimate("2").Answers.Select(a => $"{a.Setting}: {a.MedicarePayment.Show()}, {a.Sequestration.Show()}, {a.PatientResponsibility.Show()}"));
        Assert.All(result.Line("1").Estimates, e => Assert.Empty(e.Answers));

        // Line 2 has no step that shows what it leaves, so a later line cites the rule, not line 1's step with another amount.
        var third = Price(Request(Line("1", A), Line("2", B), Line("3", A)).With(DeductibleStatus.NotMet), Data(), rates).Requested!.Line("3").Estimates;
        Assert.All(third, e => Assert.IsType<StatedByRule>(Assert.Single(e.Trace, s => s.Result.Name == "Deductible applied").Inputs[1].Source));

        // It makes no difference once nothing is left either way.
        var little = Price(Request(Line("1", A), Line("2", B)).With(DeductibleStatus.PartlyMet, 50), Data(), rates).Requested;
        Assert.Equal("20.00", little.Estimate("2").Amounts[AmountKind.PatientResponsibility].Show());
    }

    [Theory]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "RES-04")]
    [InlineData(Policy.Coinsurance, ReasonCodes.NoDataForDate, ReasonCodes.NoDataForDate)]
    [InlineData(Policy.Deductible, ReasonCodes.NoDataForDate, ReasonCodes.NoDataForDate)]
    [InlineData(Policy.Sequestration, ReasonCodes.NoDataForDate, "met 40.00, not met 120.00")]
    public void Missing_parameter_withholds_what_depends_on_it(string parameter, string medicare, string patient)
    {
        var result = Price(Request(Line("1")), Data(policy: Policy(null, parameter)), SyntheticSystem.Of(200));
        Assert.Equal(["200.00", "200.00", medicare, patient], result.Requested.Estimate().Show());
    }

    // 20 percent of 0.13 is 0.026, and 2 percent of 0.10 is 0.002.
    [Fact]
    [Trait("Req", "ENG-04")]
    [Trait("Rule", "common.coinsurance")]
    [Trait("Rule", "common.sequestration")]
    public void Rounding_shows_in_the_trace()
    {
        var estimate = Price(Request(Line("1")).With(DeductibleStatus.Met), Data(), SyntheticSystem.Of(0.13m)).Requested.Estimate();
        Assert.Equal(["0.13", "0.13", "0.10", "0.03"], estimate.Show());
        Assert.Equal(["Coinsurance", "Sequestration"], estimate.Trace.Where(s => s.RoundedToCents).Select(s => s.Result.Name));
    }

    [Theory]
    [Trait("Req", "ENG-04")]
    [InlineData("0.125", "0.13")]
    [InlineData("0.135", "0.14")]
    [InlineData("0.1249", "0.12")]
    public void Half_a_cent_rounds_up(string value, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Trace.Calculate(Operation.Take, [decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture)], true));

    [Fact]
    [Trait("Req", "ADJ-05")]
    [Trait("Req", "TST-01")]
    public void Shares_always_add_up()
    {
        foreach (var cents in Enumerable.Range(1, 400).Select(i => i * 137))
        {
            var allowed = cents / 100m;
            var estimate = Price(Request(Line("1")).With(DeductibleStatus.PartlyMet, 55.55m), Data(), SyntheticSystem.Of(allowed)).Requested.Estimate();
            var cut = Assert.Single(estimate.Trace, s => s.Result.Name == "Sequestration").Result.Value;
            Assert.Equal(allowed, estimate.Amounts[AmountKind.MedicarePayment].Value + estimate.Amounts[AmountKind.PatientResponsibility].Value + cut);
            Assert.All(estimate.Amounts.Values, a => Assert.True(a.Value >= 0));
        }
    }
}
