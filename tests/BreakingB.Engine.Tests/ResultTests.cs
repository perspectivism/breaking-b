using System.Reflection;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>Charge review, reference amounts and the catalogs, by made-up rates and rules.</summary>
public sealed class ResultTests
{
    private static SyntheticSystem Capped(bool capped = true) => new((A, 100, Always), (B, 80, Span("2026-01-01", "2026-02-01"))) { Rules = capped ? [new ChargeCap("synthetic.cap", 1)] : [] };

    private static LineEstimate Review(decimal? charge, SyntheticSystem system, string code = A) =>
        Price(Request(Line("1", code, charge: charge)).With(DeductibleStatus.Met), Data(), system).Requested.Estimate();

    [Theory]
    [Trait("Req", "ADJ-09")]
    [Trait("Req", "CHG-01")]
    [InlineData(70, true, ChargeStatus.BelowFeeSchedule, ReasonCodes.ChargeBelow, -30, "70.00")]
    [InlineData(70, false, ChargeStatus.BelowFeeSchedule, ReasonCodes.ChargeBelowUncapped, -30, "100.00")]
    [InlineData(100, true, ChargeStatus.EqualToFeeSchedule, ReasonCodes.ChargeEqual, 0, "100.00")]
    [InlineData(130, true, ChargeStatus.AboveFeeSchedule, ReasonCodes.ChargeAbove, 30, "100.00")]
    public void Charge_is_compared_with_the_fee_before_any_cap(int charge, bool capped, ChargeStatus status, string reason, int difference, string allowed)
    {
        var estimate = Review(charge, Capped(capped));
        var review = estimate.Facts.ChargeReview;
        Assert.Equal((status, reason, (decimal?)charge, (decimal?)100, (decimal?)difference), (review.Status, review.Reason.Code, review.Charge, review.FeeSchedule, review.Difference));
        Assert.Equal(estimate.Amounts[AmountKind.Allowed].Value, review.Allowed);
        Assert.Equal(allowed, estimate.Amounts[AmountKind.Allowed].Show());
        Assert.Equal(capped ? ["lesser of $100.00 and $" + charge + ".00"] : [], estimate.Trace.Where(s => s.Rule == "synthetic.cap").Select(s => s.Substituted));
    }

    [Fact]
    [Trait("Req", "ADJ-09")]
    [Trait("Req", "CHG-02")]
    public void Missing_charge_is_assumed_not_to_matter()
    {
        var estimate = Review(null, Capped());
        Assert.Equal("100.00", estimate.Amounts[AmountKind.Allowed].Show());
        Assert.Contains("Fee schedule amount; assumes the charge is at least this amount.", estimate.Facts.Labels.Select(l => l.Text));
        Assert.Equal((ChargeStatus.NotCompared, ReasonCodes.NoCharge), (estimate.Facts.ChargeReview.Status, estimate.Facts.ChargeReview.Reason.Code));
        Assert.DoesNotContain(ReasonCodes.DefaultCharge, Review(null, Capped(false)).Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.DefaultCharge, Review(5, Capped()).Facts.Labels.Codes());
    }

    [Fact]
    [Trait("Req", "CHG-02")]
    public void Charge_of_zero_is_flagged_and_never_the_price()
    {
        var estimate = Review(0, Capped());
        Assert.Equal("100.00", estimate.Amounts[AmountKind.Allowed].Show());
        Assert.Equal((ChargeStatus.NotCompared, ReasonCodes.ChargeZero), (estimate.Facts.ChargeReview.Status, estimate.Facts.ChargeReview.Reason.Code));
    }

    [Fact]
    [Trait("Req", "CHG-01")]
    public void Charge_is_not_compared_with_nothing()
    {
        var unavailable = Review(70, Capped(), B).Facts.ChargeReview;
        Assert.Equal((ChargeStatus.NotCompared, ReasonCodes.AmountUnavailable), (unavailable.Status, unavailable.Reason.Code));
        Assert.Null(unavailable.Difference);
        var contractor = Review(70, new SyntheticSystem((A, 1, Always)) { Status = (_, d) => Says(d, d => d.Unavailable(new Reason(ReasonCodes.ContractorPriced))) }).Facts.ChargeReview;
        Assert.Equal(ReasonCodes.ContractorPriced, contractor.Reason.Code);
    }

    [Fact]
    [Trait("Req", "CHG-01")]
    [Trait("Req", "ENG-12")]
    public void Provisional_estimate_gives_a_provisional_review()
    {
        var estimate = Price(Request(Line("1", B, charge: 100)).Accept("2026-01-31"), Data(), Capped()).Provisional.Estimate();
        Assert.Equal((20m, true), (estimate.Facts.ChargeReview.Difference, estimate.Facts.DateBasis.Provisional));
    }

    [Theory]
    [Trait("Req", "PS-08")]
    [Trait("Req", "PS-10")]
    [InlineData("published", "12.34", "CMS reference amount · Medicare does not pay for this service · Reference only, excluded from Medicare totals")]
    [InlineData("calculated", "24.68", "CMS reference amount · Medicare does not pay for this service · Reference only, excluded from Medicare totals")]
    [InlineData("no formula", null, "CMS reference amount unavailable: CMS documents no formula.")]
    [InlineData("none", null, "CMS publishes no reference value for this service.")]
    public void Reference_amount_stays_out_of_everything(string kind, string? amount, string label)
    {
        var system = new SyntheticSystem((A, 100, Always), (B, 0, Always))
        {
            Status = (line, draft) => line.Line.Code == B && Says(draft, d =>
            {
                d.NotPaid(new Reason(ReasonCodes.MedicareDoesNotPay, ("status", "synthetic status")));
                d.Reference(kind switch
                {
                    "published" => new ReferenceAmount(new Reason(ReasonCodes.ReferenceAmount), "synthetic status", 12.34m, false, new RowSource("synthetic", Guid.Empty, "Synthetic release", Row("rates", 1), "reference")),
                    "calculated" => new ReferenceAmount(new Reason(ReasonCodes.ReferenceAmount), "synthetic status", 24.68m, true, new StatedByRule("synthetic.reference")),
                    "no formula" => new ReferenceAmount(new Reason(ReasonCodes.ReferenceUnavailable, ("why", "CMS documents no formula.")), "synthetic status", null, false, null),
                    _ => new ReferenceAmount(new Reason(ReasonCodes.ReferenceNonePublished), "synthetic status", null, false, null),
                });
            }),
        };
        var result = Price(Request(Line("1", A), Line("2", B, charge: 70)).With(DeductibleStatus.Met), Data(), system).Requested;
        var estimate = result.Estimate("2");
        var reference = Assert.Single(estimate.References);
        Assert.Equal((amount, label), (reference.Amount?.ToString(System.Globalization.CultureInfo.InvariantCulture), reference.Label.Text));
        Assert.Equal(kind == "calculated", reference.Calculated);
        Assert.Equal([ReasonCodes.MedicareDoesNotPay, ReasonCodes.MedicareDoesNotPay, "0.00", ReasonCodes.PatientResponsibilityUnknown], estimate.Show());
        Assert.Equal("100.00", Assert.Single(result.Total(AmountKind.Allowed).Subtotals).Amount.Show());
        Assert.Equal("78.40", result.Total(AmountKind.MedicarePayment).Amount.Show());
        var review = estimate.Facts.ChargeReview;
        Assert.Equal((ChargeStatus.NotCompared, ReasonCodes.MedicareDoesNotPay, (decimal?)null), (review.Status, review.Reason.Code, review.Difference));
    }

    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Req", "EXP-06")]
    public void Defaults_are_labeled()
    {
        var estimate = Price(Request(Line("1") with { Units = null }), Data(), Capped()).Requested.Estimate();
        Assert.Equal([ReasonCodes.DefaultUnits, ReasonCodes.DefaultCharge, ReasonCodes.DefaultAssignment, ReasonCodes.DefaultDeductible], estimate.Facts.Labels.Codes());
        Assert.Empty(estimate.Attention);
    }

    [Fact]
    [Trait("Req", "MOD-03")]
    public void A_Level_I_modifier_waits_for_a_confirmed_rule_where_the_system_does_not_read_them()
    {
        // Synthetic: the shape of a Level I modifier, which no Level II code set has, so the code set cannot refuse it.
        var estimate = Price(Request(Line("1") with { Modifiers = ["9Z"] }), Data(), Capped()).Requested.Estimate();
        Assert.Equal(ReasonCodes.ModifierRuleUnconfirmed, estimate.Amounts[AmountKind.Allowed].Show());
    }

    [Fact]
    [Trait("Req", "ENG-07")]
    public void An_entered_participation_the_system_does_not_read_leaves_the_assumption_labeled()
    {
        // The synthetic system asks for no participation, so it still prices the line as assigned.
        var estimate = Price(Request(Line("1") with { Participation = Participation.NonAssigned }), Data(), Capped()).Requested.Estimate();
        Assert.Contains(ReasonCodes.DefaultAssignment, estimate.Facts.Labels.Codes());
    }

    [Fact]
    [Trait("Req", "RES-05")]
    public void Every_result_carries_the_note() =>
        Assert.Equal("Original Medicare Part B estimate, not a payment decision. Medicare decides coverage and medical necessity from the claim and the patient's record.", PricingResult.Note);

    [Fact]
    [Trait("Req", "EXP-01")]
    [Trait("Req", "EXP-02")]
    [Trait("Req", "EXP-03")]
    public void Trace_shows_every_step_and_source()
    {
        var estimate = Price(Request(Line("1") with { Units = 2, Charge = 150 }).With(DeductibleStatus.PartlyMet, 30), Data(), Capped()).Requested.Estimate();
        Assert.Equal(
            [
                "Rate = Published rate = $100.00 = $100.00",
                "Fee schedule amount = Rate × Units = $100.00 × 2 = $200.00",
                "Lesser of the charge and the fee schedule amount = lesser of Fee schedule amount and Charge = lesser of $200.00 and $150.00 = $150.00",
                "Deductible applied = lesser of Lesser of the charge and the fee schedule amount and Remaining deductible = lesser of $150.00 and $30.00 = $30.00",
                "Remaining deductible = Remaining deductible − Deductible applied = $30.00 − $30.00 = $0.00",
                "After the deductible = Lesser of the charge and the fee schedule amount − Deductible applied = $150.00 − $30.00 = $120.00",
                "Coinsurance = After the deductible × Coinsurance = $120.00 × 20% = $24.00",
                "Estimated patient responsibility = Deductible applied + Coinsurance = $30.00 + $24.00 = $54.00",
                "Medicare payment before sequestration = After the deductible − Coinsurance = $120.00 − $24.00 = $96.00",
                "Sequestration = Medicare payment before sequestration × Sequestration = $96.00 × 2% = $1.92",
                "Estimated Medicare payment = Medicare payment before sequestration − Sequestration = $96.00 − $1.92 = $94.08",
            ],
            estimate.Trace.Select(s => $"{s.Result.Name} = {s.Formula} = {s.Substituted} = {s.Result}"));
        Assert.Equal(new RowSource("synthetic", Guid.Empty, "Synthetic release", Row("rates", 1), "rate"), estimate.Trace[0].Inputs[0].Source);
        Assert.Equal(new EntrySource("charge"), estimate.Trace[2].Inputs[1].Source);
        Assert.Equal(new EntrySource("deductible"), estimate.Trace[3].Inputs[1].Source);
        Assert.IsType<PolicySource>(estimate.Trace[6].Inputs[1].Source);
    }

    [Fact]
    [Trait("Req", "RES-04")]
    public void Catalog_has_every_reason_the_code_names()
    {
        var named = typeof(ReasonCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetRawConstantValue()!);
        Assert.Equal(ReasonCatalog.All.Keys.Order(StringComparer.Ordinal), named.Order(StringComparer.Ordinal));
        string[] kinds = ["amount", "bonus", "charge", "check", "fact", "finding", "label", "offer", "rate", "reconciliation", "reference", "request", "result", "total"];
        string[] steps = ["enterInput", "load", "lookUp", "otherDate", "referenceDate", "suppliedRate"];
        Assert.All(ReasonCatalog.All.Values, r =>
        {
            Assert.NotEmpty(r.Text);
            Assert.NotEmpty(r.AppliesTo);
            Assert.NotNull(r.NextSteps);
            Assert.All(r.AppliesTo, k => Assert.Contains(k, kinds));
            Assert.All(r.NextSteps, s => Assert.Contains(s, steps));
            Assert.Equal(r.AnotherDate, r.NextSteps.Contains("referenceDate") && r.Code != ReasonCodes.ReferenceDateNotEligible);

            // A text with details has a general one for counts of many lines, which itself has none (RES-04).
            Assert.Equal(r.Text.Contains('{', StringComparison.Ordinal), r.Summary is not null);
            Assert.DoesNotContain('{', r.Summary ?? string.Empty);
        });
    }

    [Fact]
    [Trait("Req", "TST-10")]
    public void Catalog_has_every_rule_the_code_names()
    {
        static IEnumerable<string> Constants(Type type) =>
            type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).Where(v => v.Contains('.', StringComparison.Ordinal));
        Assert.All(Constants(typeof(CommonRules)).Concat(Constants(typeof(EquipmentSystem))).Concat(Constants(typeof(LabSystem))), r => Assert.Contains(r, RuleCatalog.All.Keys));
        Assert.All(RuleCatalog.All.Values, r =>
        {
            Assert.StartsWith(r.System + ".", r.Id, StringComparison.Ordinal);
            Assert.True(r.Sources.Count > 0 || r.Id == CommonRules.SuppliedRate, $"{r.Id} has no source.");
            Assert.All(r.Sources, s => Assert.Equal("https", s.Document.Url.Scheme));
            Assert.True(r.Status != RuleStatus.Partial || r.Limits is not null);
        });
    }

    // Retrieved 2026-12-09; each parameter's own source is in data/rules/policy.json.
    [Theory]
    [Trait("Req", "ADJ-06")]
    [InlineData("2024-06-01", 240)]
    [InlineData("2025-06-01", 257)]
    [InlineData("2026-06-01", 283)]
    [InlineData("2027-06-01", 292)]
    public void Built_in_policy_follows_the_year(string day, int deductible)
    {
        Assert.Equal(deductible, Engine.Policy.BuiltIn.Find(Engine.Policy.Deductible, On(day))!.Value);
        Assert.Equal(0.2m, Engine.Policy.BuiltIn.Find(Engine.Policy.Coinsurance, On(day))!.Value);
        Assert.Equal(0.02m, Engine.Policy.BuiltIn.Find(Engine.Policy.Sequestration, On(day))!.Value);
        Assert.Null(Engine.Policy.BuiltIn.Find(Engine.Policy.Deductible, On("2028-01-01")));

        // H.R. 1520, section 308: the first 6 months of the order for fiscal year 2033, which begins April 1, 2033.
        Assert.Equal(0.02m, Engine.Policy.BuiltIn.Find(Engine.Policy.Sequestration, On("2033-09-30"))!.Value);
        Assert.Null(Engine.Policy.BuiltIn.Find(Engine.Policy.Sequestration, On("2033-10-01")));
    }

    [Fact]
    [Trait("Req", "ING-19")]
    public void Policy_published_after_a_cutoff_is_left_out()
    {
        Assert.Null(Engine.Policy.BuiltIn.PublishedBy(On("2026-11-18")).Find(Engine.Policy.Deductible, On("2027-01-01")));
        Assert.NotNull(Engine.Policy.BuiltIn.PublishedBy(On("2026-11-19")).Find(Engine.Policy.Deductible, On("2027-01-01")));
    }

    private static bool Says(Draft draft, Action<Draft> says)
    {
        says(draft);
        return true;
    }
}
