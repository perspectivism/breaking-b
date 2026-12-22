using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>Lines priced together (ENG-09), by made-up rates and rules.</summary>
public sealed class EncounterTests
{
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Req", "ENG-09")]
    public void Rule_links_only_the_lines_in_its_scope()
    {
        var rates = new SyntheticSystem((A, 100, Always), (B, 80, Always), (C, 60, Always)) { Rules = [new HalfAfterFirst()] };
        var result = Price(
            Request(Line("1", B, session: "morning"), Line("2", A, session: "morning"), Line("3", C, session: "evening"), Line("4", C, Day.AddDays(1), session: "morning"), Line("5", C)), Data(), rates).Requested;
        Assert.Equal(["40.00", "100.00", "60.00", "60.00", "60.00"], result!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
        Assert.Equal("80.00", result.Estimate("1").Amounts[AmountKind.FeeSchedule].Show());

        // The line shows its rank, the rule, and where each number is from.
        var step = Assert.Single(result.Estimate("1").Trace, s => s.Rule == "synthetic.half");
        Assert.Equal("2", Assert.Single(step.Facts).Value);
        Assert.Equal("$80.00 × 50%", step.Substituted);
        Assert.Contains(result.Estimate("2").Checks, c => c is { Rule: "synthetic.half", Status: CheckStatus.Checked });
        Assert.DoesNotContain(result.Estimate("5").Checks, c => c.Rule == "synthetic.half");
    }

    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Req", "ENG-09")]
    public void Session_is_asked_for_and_never_assumed()
    {
        var rates = new SyntheticSystem((A, 100, Always), (B, 80, Always)) { Rules = [new HalfAfterFirst(asks: true)] };
        var result = Price(Request(Line("1", A), Line("2", B)), Data(), rates).Requested;
        Assert.Equal(["100.00", "missing_input", "missing_input", "missing_input"], result.Estimate("1").Show());
        var item = Assert.Single(result.Estimate("1").Attention);
        Assert.Equal([AmountKind.Allowed, AmountKind.MedicarePayment, AmountKind.PatientResponsibility], item.Affects);
        Assert.Equal([new NextStep(NextAction.EnterInput, "session")], item.NextSteps);
        Assert.Equal("100.00", Price(Request(Line("1", A)), Data(), rates).Requested.Estimate().Amounts[AmountKind.Allowed].Show());
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    public void Claim_over_several_days_keeps_each_date()
    {
        var rates = new SyntheticSystem((A, 100, Span("2026-01-01", "2026-08-11")), (A, 110, Span("2026-08-11", "2027-01-01")));
        var result = Price(Request(Line("1"), Line("2", on: Day.AddDays(1))), Data(), rates).Requested;
        Assert.Equal(["100.00", "110.00"], result!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.FeeSchedule].Show()));
        Assert.Equal([Day, Day.AddDays(1)], result.Lines.Select(l => l.Estimates[0].Facts.DateOfService));
        Assert.Equal("210.00", result.Total(AmountKind.FeeSchedule).Amount.Show());
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "RES-04")]
    public void Amounts_that_depend_on_an_unavailable_line_are_withheld()
    {
        var rates = new SyntheticSystem((A, 100, Always), (B, 80, Span("2026-01-01", "2026-02-01")), (C, 60, Always)) { Rules = [new HalfAfterFirst()] };
        var result = Price(Request(Line("1", A, session: "x"), Line("2", B, session: "x"), Line("3", C)), Data(), rates).Requested;
        Assert.Equal(["100.00", ReasonCodes.LinkedLineUnavailable, ReasonCodes.LinkedLineUnavailable, ReasonCodes.LinkedLineUnavailable], result.Estimate("1").Show());
        Assert.Equal("It depends on line 2, which is unavailable.", result.Estimate("1").Amounts[AmountKind.Allowed].Reason!.Text);
        Assert.Equal("60.00", result.Estimate("3").Amounts[AmountKind.Allowed].Show());
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    public void Total_with_an_unavailable_line_becomes_a_subtotal()
    {
        var rates = new SyntheticSystem((A, 100, Always), (B, 80, Span("2026-01-01", "2026-02-01")));
        var total = Price(Request(Line("1", A), Line("2", B), Line("3", "TEST-9999")), Data(), rates).Requested.Total(AmountKind.Allowed);
        Assert.Equal(ReasonCodes.LineUnavailable, total.Amount.Show());
        Assert.Equal("Lines 2 and 3: unavailable.", total.Amount.Reason!.Text);
        var subtotal = Assert.Single(total.Subtotals);
        Assert.Equal("100.00", subtotal.Amount.Show());
        Assert.Equal(["1"], subtotal.Lines.Included);
        Assert.Equal(3, subtotal.Lines.Of);
        Assert.Equal([("2", ReasonCodes.NoDataForDate), ("3", ReasonCodes.CodeUnknown)], subtotal.Lines.Excluded.Select(e => (e.Line, e.Reason.Code)));
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "PS-04")]
    public void Settings_that_exclude_each_other_are_never_added()
    {
        var rates = new SyntheticSystem((A, 100, Always), (B, 80, Always)) { Within = l => l.Line.Setting is { } s ? [s] : ["facility", "elsewhere"], SettingRates = { ["elsewhere"] = 0.5m } };
        var result = Price(Request(Line("1", A), Line("2", B)), Data(), rates).Requested!;
        Assert.Equal(
            [("facility", "180.00"), ("elsewhere", "90.00")],
            result.Totals.Where(t => t.Kind == AmountKind.Allowed).Select(t => (t.Setting!, t.Amount.Show())));
    }

    [Fact]
    [Trait("Req", "ENG-05")]
    [Trait("Req", "ENG-09")]
    public void Every_system_that_pays_is_shown_and_added_apart()
    {
        var one = new SyntheticSystem((A, 100, Always)) { Name = "one" };
        var two = new SyntheticSystem((A, 40, Always), (B, 7, Always)) { Name = "two" };
        var result = Price(Request(Line("1", A), Line("2", B)), Data(), one, two).Requested!;
        Assert.Equal(["one", "two"], result.Line("1").Estimates.Select(e => e.System));
        Assert.Equal([("one", "100.00", 1), ("two", "47.00", 2)], result.Totals.Where(t => t.Kind == AmountKind.FeeSchedule).Select(t => (t.System, t.Amount.Show(), t.Lines.Of)));
    }

    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "WS-01")]
    public void National_and_local_amounts_are_never_added()
    {
        var rates = new SyntheticSystem((A, 100, Always), (B, 80, Always), (C, 5, Always))
        {
            Where = l => l.Line.Code == C ? Geography.Uniform : l.Line.State is null ? Geography.National : Geography.Local,
        };
        var result = Price(Request(Line("1", A), Line("2", B) with { State = "XX" }, Line("3", C)), Data(), rates).Requested;
        Assert.Contains("National fee schedule amount. Add a service location for a local estimate.", result.Estimate("1").Facts.Labels.Select(l => l.Text));
        Assert.DoesNotContain(ReasonCodes.NationalAmount, result.Estimate("2").Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.NationalAmount, result.Estimate("3").Facts.Labels.Codes());
        var total = result.Total(AmountKind.Allowed);
        Assert.Equal(ReasonCodes.MixedLocations, total.Amount.Show());
        Assert.Equal([(Geography.National, "100.00"), (Geography.Local, "80.00"), (Geography.Uniform, "5.00")], total.Subtotals.Select(s => (s.Geography, s.Amount.Show())));

        // An amount that is the same everywhere goes with either.
        Assert.Equal("105.00", Price(Request(Line("1", A), Line("3", C)), Data(), rates).Requested.Total(AmountKind.Allowed).Amount.Show());
        Assert.Equal("85.00", Price(Request(Line("2", B) with { State = "XX" }, Line("3", C)), Data(), rates).Requested.Total(AmountKind.Allowed).Amount.Show());
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "PS-08")]
    [Trait("Req", "RES-04")]
    public void Known_zero_completes_the_payment_total_but_not_the_patient_total()
    {
        var rates = new SyntheticSystem((A, 100, Always), (B, 0, Always))
        {
            Status = (line, draft) =>
            {
                if (line.Line.Code == B)
                {
                    draft.NotPaid(new Reason(ReasonCodes.NoSeparatePayment, ("status", "packaged, synthetic")));
                }

                return line.Line.Code == B;
            },
        };
        var result = Price(Request(Line("1", A), Line("2", B)).With(DeductibleStatus.Met), Data(), rates).Requested;
        Assert.Equal([ReasonCodes.NoSeparatePayment, ReasonCodes.NoSeparatePayment, "0.00", ReasonCodes.PatientResponsibilityUnknown], result.Estimate("2").Show());
        var paid = result.Total(AmountKind.MedicarePayment);
        Assert.Equal("78.40", paid.Amount.Show());
        Assert.Equal((2, 2), (paid.Lines.Included.Count, paid.Lines.Of));
        var owed = result.Total(AmountKind.PatientResponsibility);
        Assert.Equal(ReasonCodes.LineUnavailable, owed.Amount.Show());
        var subtotal = Assert.Single(owed.Subtotals);
        Assert.Equal(("20.00", 1, 2), (subtotal.Amount.Show(), subtotal.Lines.Included.Count, subtotal.Lines.Of));
        Assert.Equal(("2", ReasonCodes.PatientResponsibilityUnknown), (subtotal.Lines.Excluded[0].Line, subtotal.Lines.Excluded[0].Reason.Code));
        Assert.DoesNotContain(ReasonCodes.PricedLinesOnly, result.Estimate("1").Facts.Labels.Codes());
        Assert.Null(result.Line("2").Unavailable);
        Assert.Null(Price(Request(Line("2", B)), Data(), rates).Offer);
    }

    [Fact]
    [Trait("Req", "CODE-06")]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "RES-06")]
    public void Coverage_indicator_changes_no_amount()
    {
        var data = Data(entries: Code(A, coverage: "Non-covered by Medicare"));
        var estimate = Price(Request(Line("1")).With(DeductibleStatus.Met), data, SyntheticSystem.Of(100)).Requested.Estimate();
        Assert.Equal(["100.00", "100.00", "78.40", "20.00"], estimate.Show());
        Assert.Equal(
            "CMS's code file says: Non-covered by Medicare. This is general information, not a coverage decision.",
            Assert.Single(estimate.Attention, a => a.Reason.Code == ReasonCodes.NotCoveredIndicator).Reason.Text);
        Assert.Empty(Price(Request(Line("1")), Data(), SyntheticSystem.Of(100)).Requested.Estimate().Attention);

        // Nor is a code with an indicator and no rate a known zero.
        Assert.Equal(ReasonCodes.NoPaymentSystem, Price(Request(Line("1", B)), Data(entries: Code(B, coverage: "Non-covered by Medicare")), SyntheticSystem.Of(100)).Requested.Line().Unavailable!.Code);
    }

    [Fact]
    [Trait("Req", "CODE-06")]
    [Trait("Req", "EXP-03")]
    public void Coverage_indicator_carries_its_source_and_effective_dates()
    {
        var data = Data(entries: Code(A, coverage: "Non-covered by Medicare"));
        var coverage = Price(Request(Line("1")), data, SyntheticSystem.Of(100)).Requested.Line().Coverage!;
        Assert.Equal("Non-covered by Medicare", coverage.Label);
        Assert.Equal(("hcpcs", "The hcpcs data", "coverage", 1), (coverage.Source!.Dataset, coverage.Source.Title, coverage.Source.Field, coverage.Source.Row.Number));
        Assert.Equal(Always, coverage.Source.Effective);
        Assert.Equal(coverage, new PricingEngine([SyntheticSystem.Of(100)]).Inputs(Line("1"), data).Coverage);

        // No label: the indicator says so, without a source. An unknown code has none at all.
        Assert.Equal(new CodeCoverage(null, null), Price(Request(Line("1")), Data(), SyntheticSystem.Of(100)).Requested.Line().Coverage);
        Assert.Null(new PricingEngine([SyntheticSystem.Of(100)]).Inputs(Line("1", "TEST-0009"), Data()).Coverage);
    }

    [Theory]
    [Trait("Req", "ENG-03")]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_rules_at_one_position_need_a_declared_relation(bool apart)
    {
        var first = new HalfAfterFirst(dates: Span("2026-01-01", "2026-07-01"));
        var second = new HalfAfterFirst(dates: apart ? Span("2026-07-01", "2027-01-01") : Always);
        var system = new SyntheticSystem { Rules = [first, second] };
        Assert.Equal(apart, Record.Exception(() => new PricingEngine([system])) is null);
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    public void Rules_apply_in_their_order()
    {
        // 100, halved to 50 only after the reduction to 90: 45 either way, but the trace tells.
        var rates = new SyntheticSystem((A, 100, Always), (B, 200, Always)) { Rules = [new ChargeCap("synthetic.cap", 9), new Reduction(Always), new HalfAfterFirst()] };
        var estimate = Price(Request(Line("1", A, charge: 30, session: "x"), Line("2", B, session: "x")), Data(), rates).Requested.Estimate("1");
        Assert.Equal(["synthetic.half", "synthetic.reduction", "synthetic.cap"], estimate.Trace.Select(s => s.Rule).Where(r => r is "synthetic.half" or "synthetic.reduction" or "synthetic.cap"));
        Assert.Equal("30.00", estimate.Amounts[AmountKind.Allowed].Show());
    }

    [Fact]
    [Trait("Req", "TST-01")]
    public void Reduction_never_increases_a_price()
    {
        var random = new Random(17);
        var rates = new SyntheticSystem((A, 73.19m, Always), (B, 41.05m, Always), (C, 0.03m, Always)) { Rules = [new HalfAfterFirst(), new Reduction(Always), new ChargeCap("synthetic.cap", 9)] };
        for (var i = 0; i < 200; i++)
        {
            var lines = Enumerable.Range(1, random.Next(1, 6))
                .Select(n => Line($"{n}", new[] { A, B, C }[random.Next(3)], charge: random.Next(2) == 0 ? null : random.Next(1, 9000) / 100m, session: random.Next(2) == 0 ? "x" : null)).ToArray();
            Assert.All(
                Price(Request(lines), Data(), rates).Requested!.Lines,
                l => Assert.True(l.Estimates[0].Amounts[AmountKind.Allowed].Value <= l.Estimates[0].Amounts[AmountKind.FeeSchedule].Value));
        }
    }
}
