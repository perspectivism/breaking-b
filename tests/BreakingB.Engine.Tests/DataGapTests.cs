using System.Collections.Frozen;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>What missing data withholds, and what it does not (ENG-11), by made-up rates and rules.</summary>
public sealed class DataGapTests
{
    private static readonly DateRange First = Span("2026-01-01", "2026-04-01");
    private static readonly DateRange Third = Span("2026-07-01", "2026-10-01");

    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "RES-04")]
    public void Base_input_missing_makes_the_estimate_unavailable()
    {
        var result = Price(Request(Line("1", on: On("2026-05-01"))), Data(), new SyntheticSystem((A, 100, First), (A, 110, Third)));
        Assert.Equal([ReasonCodes.NoDataForDate, ReasonCodes.NoDataForDate, ReasonCodes.NoDataForDate, ReasonCodes.NoDataForDate], result.Requested.Estimate().Show());

        // The gap between the two is a gap.
        Assert.Equal([First, Third], result.Requested.Line().AvailableDates);
        var item = Assert.Single(result.Requested.Estimate().Attention);
        Assert.Equal("Medicare's rates for 2026-05-01 are not loaded: The synthetic rates.", item.Reason.Text);
        Assert.Equal([new(NextAction.ReferenceDate, Date: On("2026-03-31")), new(NextAction.OtherDate), new NextStep(NextAction.SuppliedRate, System: "synthetic")], item.NextSteps);
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    public void Code_set_is_a_base_input()
    {
        var result = Price(Request(Line("1")), Data(codes: First), SyntheticSystem.Of(100));
        Assert.Equal(ReasonCodes.NoDataForDate, result.Requested.Line().Unavailable!.Code);
        Assert.Equal([First], result.Requested.Line().AvailableDates);

        // A rate would not help: nothing says the code was valid.
        Assert.Equal([NextAction.ReferenceDate, NextAction.OtherDate], Assert.Single(result.Requested.Line().Attention).NextSteps.Select(s => s.Action));
    }

    // What a cutoff left out is loaded: the line says why it is not used, not that it is missing.
    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "ING-19")]
    public void Data_left_out_by_a_publication_cutoff_is_said_to_be()
    {
        var data = Data(codes: First) with
        {
            Bundle = null,
            Cutoff = On("2026-04-15"),
            LeftOut = [new LeftOutRelease("hcpcs", "HCPCS codes, April 2026", On("2026-04-20"), Span("2026-04-01", "2026-07-01"))],
        };
        var gap = Price(Request(Line("1", on: On("2026-05-01"))), data, SyntheticSystem.Of(100)).Requested.Line().Unavailable!;
        Assert.Equal(
            (ReasonCodes.ObservedAfterCutoff, "HCPCS codes, April 2026 has no publication date, and Breaking B first saw it on 2026-04-20. It cannot tell whether CMS had published it by 2026-04-15, so it left it out."),
            (gap.Code, gap.Text));

        // It is for no other day.
        Assert.Equal(ReasonCodes.NoDataForDate, Price(Request(Line("1", on: On("2026-07-01"))), data, SyntheticSystem.Of(100)).Requested.Line().Unavailable!.Code);
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    public void Adjustment_without_data_withholds_what_depends_on_it()
    {
        var rates = new SyntheticSystem((A, 100, Always)) { Rules = [new Reduction(First)] };
        var estimate = Price(Request(Line("1")), Data(), rates).Requested.Estimate();
        Assert.Equal(["100.00", ReasonCodes.NoDataForDate, ReasonCodes.NoDataForDate, ReasonCodes.NoDataForDate], estimate.Show());
        Assert.Equal("The synthetic reductions", estimate.Amounts[AmountKind.Allowed].Reason!.Details["source"]);
        var check = Assert.Single(estimate.Checks, c => c.Rule == "synthetic.reduction");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.NoDatasetForDateOrSetting), (check.Status, Assert.Single(check.Reasons).Code));
        Assert.Equal("90.00", Price(Request(Line("1", on: On("2026-02-01"))), Data(), rates).Requested.Estimate().Amounts[AmountKind.Allowed].Show());
    }

    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "RES-04")]
    public void Edit_that_could_change_an_amount_is_named_on_it()
    {
        // Line 1's system is tested against the NCCI edits, whose data waits for a license; line 2's is not.
        var rates = new SyntheticSystem((A, 100, Always)) { Edits = EditSetting.Practitioner };
        var other = new SyntheticSystem((B, 80, Always)) { Name = "other" };
        var result = Price(Request(Line("1", A, charge: 5), Line("2", B)), Data().AwaitingLicense(cptContent: false), rates, other).Requested;
        var estimate = result.Estimate("1");
        string[] edits = ["Procedure-to-procedure edits", "Medically unlikely edits"];
        Assert.Empty(estimate.Amounts[AmountKind.FeeSchedule].BeforeEdits);
        Assert.All([AmountKind.Allowed, AmountKind.MedicarePayment, AmountKind.PatientResponsibility], k => Assert.Equal(edits, estimate.Amounts[k].BeforeEdits));
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.CptContentDisabled), estimate.Checks.Where(c => c.Rule == "common.ptp-edits").Select(c => (c.Status, c.Reasons[0].Code)).Single());
        Assert.Equal((ChargeStatus.NotCompared, ReasonCodes.BeforeEdits), (estimate.Facts.ChargeReview.Status, estimate.Facts.ChargeReview.Reason.Code));
        Assert.Equal([ReasonCodes.BeforeEdits], estimate.Attention.Select(a => a.Reason).Codes());

        // Only on the line, its total and the heading.
        Assert.All(result.Estimate("2").Amounts.Values, a => Assert.Empty(a.BeforeEdits));
        Assert.Equal(edits.Order(StringComparer.Ordinal), Assert.Single(result!.Totals, t => t is { System: "synthetic", Kind: AmountKind.Allowed }).Amount.BeforeEdits);
        Assert.Empty(Assert.Single(result.Totals, t => t is { System: "synthetic", Kind: AmountKind.FeeSchedule }).Amount.BeforeEdits);
        Assert.Contains(ReasonCodes.BeforeEdits, result!.Labels.Codes());
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "EXP-08")]
    public void Edit_that_only_informs_is_reported_skipped()
    {
        // Add-on code edits only inform; the PTP edits and MUEs are loaded, with nothing for the code.
        var rates = new SyntheticSystem((A, 100, Always)) { Edits = EditSetting.Practitioner };
        var data = Data().WithEdits(pairs: Pairs(), practitioner: Limits());
        var estimate = Price(Request(Line("1")).With(DeductibleStatus.Met), data, rates).Requested.Estimate();
        Assert.Equal(["100.00", "100.00", "78.40", "20.00"], estimate.Show());
        Assert.All(estimate.Amounts.Values, a => Assert.Empty(a.BeforeEdits));
        Assert.Contains(estimate.Checks, c => c is { Rule: "common.add-on-edits", Status: CheckStatus.Skipped } && c.Reasons[0].Code == ReasonCodes.NoDatasetForDateOrSetting);
        Assert.Empty(estimate.Attention);
    }

    [Theory]
    [Trait("Req", "CODE-04")]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "common.validity")]
    [InlineData("2026-05-15", null, ReasonCodes.CodeNotYet, "2026-05-01")]
    [InlineData(null, "2026-03-15", ReasonCodes.CodeEnded, "2026-05-01")]
    [InlineData("2026-05-01", "2026-05-01", null, "2026-05-01")]
    public void Code_must_be_valid_on_the_date(string? added, string? last, string? reason, string day)
    {
        var line = Price(Request(Line("1", on: On(day))), Data(entries: Code(A, added, last)), SyntheticSystem.Of(100)).Requested.Line();
        Assert.Equal(reason, line.Unavailable?.Code);
        Assert.Equal(reason is null ? [] : [new DateRange(added is null ? Always.From : On(added), last is null ? Always.Until : On(last).AddDays(1))], line.AvailableDates);
    }

    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "common.validity")]
    public void Modifier_must_be_valid_on_the_date()
    {
        string? Reason(string modifier, string day) =>
            Price(Request(Line("1", on: On(day)) with { Modifiers = [modifier] }), Data(), SyntheticSystem.Of(100)).Requested.Line().Unavailable?.Text;
        Assert.Null(Reason("ZA", "2026-02-01"));
        Assert.Equal("Modifier ZB starts on 2026-03-01, after the date of service.", Reason("ZB", "2026-02-01"));
        Assert.Null(Reason("ZB", "2026-03-01"));
        Assert.Equal("Modifier ZZ is not in the code set for 2026-03-01.", Reason("ZZ", "2026-03-01"));
    }

    [Fact]
    [Trait("Req", "PS-03")]
    [Trait("Req", "RES-04")]
    public void Contractor_priced_code_is_not_estimated()
    {
        var line = Price(Request(Line("1", B)), Data(entries: Code(B, pricing: "46")), SyntheticSystem.Of(100)).Requested.Line();
        Assert.Equal("No national price; set by the Medicare contractor.", line.Unavailable!.Text);
        Assert.Equal([NextAction.SuppliedRate], Assert.Single(line.Attention).NextSteps.Select(s => s.Action));
        Assert.Empty(line.AvailableDates);
    }

    [Fact]
    [Trait("Req", "ENG-06")]
    [Trait("Req", "ENG-11")]
    public void Inputs_and_dates_are_known_before_pricing()
    {
        var engine = new PricingEngine([new SyntheticSystem((A, 100, First), (A, 110, Third)) { Rules = [new ChargeCap("synthetic.cap", 1)] }]);
        var inputs = engine.Inputs(Line("1", on: On("2026-02-01")), Data());
        Assert.Equal(["units", "charge", "deductible"], inputs.Inputs.Select(i => i.Input));
        Assert.Equal([First, Third], inputs.AvailableDates);
        Assert.Equal(inputs.AvailableDates, engine.Price(Request(Line("1", on: On("2026-05-01"))), Data()).Requested.Line().AvailableDates);
        Assert.Equal(ReasonCodes.CodeUnknown, engine.Inputs(Line("1", "TEST-9999"), Data()).Unavailable!.Code);
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Method_that_is_not_implemented_is_not_priced()
    {
        var rates = new SyntheticSystem((A, 100, Always)) { Methods = [new MethodChange(On("2026-06-01"), "the synthetic method", false)] };
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Price(Request(Line("1")), Data(), rates).Requested.Estimate().Show()[0]);
        Assert.Equal("100.00", Price(Request(Line("1", on: On("2026-05-31"))), Data(), rates).Requested.Estimate().Show()[0]);
    }

    [Theory]
    [Trait("Req", "RES-04")]
    [InlineData("units", "0")]
    [InlineData("units", "1000000000")]
    [InlineData("units", "0.0001")]
    [InlineData("charge", "-1")]
    [InlineData("charge", "9.999")]
    [InlineData("charge", "1000000000")]
    [InlineData("zip")]
    [InlineData("rentalMonth")]
    [InlineData("suppliedRate")]
    [InlineData("code")]
    [InlineData("id")]
    [InlineData("lines")]
    public void Request_that_makes_no_sense_is_refused(string field, string number = "0")
    {
        var value = decimal.Parse(number, System.Globalization.CultureInfo.InvariantCulture);
        var line = Line("1");
        LineRequest[] lines = field switch
        {
            "units" => [line with { Units = value }],
            "charge" => [line with { Charge = value }],
            "zip" => [line with { Zip = "1234x" }],
            "rentalMonth" => [line with { RentalMonth = 0 }],
            "suppliedRate" => [line with { SuppliedRate = new SuppliedRate { Amount = 0, System = "synthetic" } }],
            "code" => [line with { Code = " " }],
            "id" => [line, line],
            _ => [],
        };
        var problem = Assert.Single(Price(Request(lines), Data(), SyntheticSystem.Of(100)).Problems);
        Assert.Equal((ReasonCodes.InputInvalid, field), (problem.Code, problem.Details["field"]));
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Reference_date_must_name_its_lines() =>
        Assert.Equal([ReasonCodes.InputInvalid], Price(Request(Line("1")) with { ReferenceDates = [new AcceptedDate([], On("2026-01-01"))] }, Data(), SyntheticSystem.Of(100)).Problems.Codes());

    [Fact]
    [Trait("Req", "ENG-07")]
    public void First_day_there_is_has_no_earlier_one() =>
        Assert.Empty(Price(Request(Line("1", on: DateOnly.MinValue)), Data(), SyntheticSystem.Of(100)).Offer!.Sets);

    // Available pricing dates and the Status page's Data in use come from this one list, so every dataset must be in it.
    [Fact]
    [Trait("Req", "ENG-11")]
    public void Every_dataset_of_a_snapshot_is_listed_once()
    {
        var data = new Snapshot();
        var properties = typeof(Snapshot).GetProperties()
            .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(Dataset<>))
            .Select(p => (string)p.PropertyType.GetProperty(nameof(Dataset<int>.Id))!.GetValue(p.GetValue(data))!)
            .Order(StringComparer.Ordinal);
        Assert.Equal(properties, data.Datasets.Select(d => d.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    public void A_systems_available_dates_are_those_of_its_datasets()
    {
        var data = new Snapshot
        {
            Codes = Dataset("hcpcs", Release(new CodeSet([], []), Span("2026-01-01", "2027-01-01"))),
            Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate>().ToFrozenDictionary()), Span("2026-04-01", "2026-10-01"))),
        };
        var lab = Assert.Single(new PricingEngine([new LabSystem()]).PricingDates(data));
        Assert.Equal([Span("2026-04-01", "2026-10-01")], lab.Ranges);
    }

    // A change of method this version does not implement ends the dates a system can price, whatever data is loaded.
    [Fact]
    [Trait("Req", "ENG-11")]
    public void A_systems_available_dates_end_at_a_change_it_does_not_implement()
    {
        var data = new Snapshot
        {
            Codes = Dataset("hcpcs", Release(new CodeSet([], []), Span("2026-01-01", "2028-01-01"))),
        };
        List<DateRange> Dates(bool implemented) =>
            [.. Assert.Single(new PricingEngine([new SyntheticSystem { Methods = [new(On("2027-01-01"), "a synthetic change", implemented)] }]).PricingDates(data)).Ranges];
        Assert.Equal([Span("2026-01-01", "2027-01-01")], Dates(implemented: false));
        Assert.Equal([Span("2026-01-01", "2028-01-01")], Dates(implemented: true));
    }

    // One load brings every dataset a line's payment system reads for its date (ING-23): each named is one the engine
    // has, and each the engine prices with is some system's, but for the provider taxonomy, which bulk intake reads, and the
    // yearly amounts, which no line waits for since the engine has them built in.
    [Fact]
    [Trait("Req", "ING-23")]
    public void Every_dataset_the_engine_prices_with_belongs_to_a_payment_system()
    {
        var known = new Snapshot().Datasets.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        var named = PricingEngine.Standard.Datasets.Values.SelectMany(d => d).ToHashSet(StringComparer.Ordinal);
        Assert.Subset(known, named);
        Assert.Equal(["lab-travel-rate", "part-b-deductible", "provider-taxonomy"], known.Except(named).Order(StringComparer.Ordinal));
        // Only a system's own: a hospital's wage index for the OPPS, a supplier's unit limits for equipment.
        Assert.Contains("ipps-wage-index", PricingEngine.Standard.Datasets["opps"]);
        Assert.All(PricingEngine.Standard.Datasets.Values, d => Assert.Contains("hcpcs", d));
        Assert.DoesNotContain("ncci-mue-dme-supplier", PricingEngine.Standard.Datasets["opps"]);
        Assert.Contains("ncci-mue-dme-supplier", PricingEngine.Standard.Datasets["dmepos"]);
        Assert.DoesNotContain("opsf", PricingEngine.Standard.Datasets["dmepos"]);
    }
}
