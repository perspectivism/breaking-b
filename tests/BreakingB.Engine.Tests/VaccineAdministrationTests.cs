using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// Giving a preventive vaccine (PS-VAX). The codes are real HCPCS Level II codes, with a made-up one in the Level I shape
/// for COVID-19 vaccines; every rate, factor and ZIP code is made up, so these test how the rules in
/// docs/payment-systems/vaccine-administration.md are applied.
/// </summary>
public sealed class VaccineAdministrationTests
{
    private const string Influenza = "G0008";
    private const string Pneumococcal = "G0009";
    private const string HepatitisB = "G0010";
    private const string Home = "M0201";
    private const string Flu = "Q2036";
    private const string Vaccine = "Q2039";
    private const string Visit = "G0463";

    private static readonly string Covid = new('9', 5);
    private static readonly string Local = Zip('1');
    private static readonly string Unpublished = Zip('2');

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet(
            [Code(Influenza), Code(Pneumococcal), Code(HepatitisB), Code(Home), Code(Visit), Code(Vaccine, pricing: "51"), Code(Flu, pricing: "54")], new[] { "ET", "GY", "GZ", "KX" }.Select(m => Code(m))))),
        CovidVaccineAdministration = Dataset("covid-vaccine-administration", Release(Rates((Covid, 47.50m)))),
        Places = Dataset("zip-locality", Release(new Places(
            [
                (Local, new Place("XX", "00001", "01", "urban"), false, Row("zip_locality", 1)),
                (Unpublished, new Place("XX", "00001", "99", "urban"), false, Row("zip_locality", 2)),
            ],
            []))),
        Policy = new Policy([.. Policy().Parameters, .. Engine.Policy.BuiltIn.Parameters.Where(p => p.Name == "preventive-coinsurance")]),
        VaccineAdministration = Dataset("vaccine-administration", Release(Rates((Influenza, 28.51m), (Pneumococcal, 28.51m), (HepatitisB, 28.51m), (Home, 38m)), Span("2026-01-01", "2027-01-01"))),
    }.WithEmptyEdits();

    // 42 CFR 410.152(h) and (l): the locality's rate, all of it Medicare's; sequestration takes 2 percent.
    [Theory]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "vaccine-administration.rate")]
    [Trait("Rule", "vaccine-administration.cost-sharing")]
    [InlineData(Influenza, DeductibleStatus.Met)]
    [InlineData(Pneumococcal, DeductibleStatus.NotMet)]
    [InlineData(HepatitisB, DeductibleStatus.Unknown)]
    public void A_dose_is_paid_at_the_localitys_rate_and_costs_the_patient_nothing(string code, DeductibleStatus deductible)
    {
        var estimate = Estimate(Given(code), deductible);
        Assert.Equal(["28.51", "28.51", "27.94", "0.00"], estimate.Show());
        Assert.Equal(Geography.Local, estimate.Facts.Geography);
        Assert.Contains(ReasonCodes.PreventiveService, estimate.Facts.Labels.Codes());
        Assert.Contains(ReasonCodes.NoCostSharing, estimate.Facts.Labels.Codes());
        Assert.Equal(CheckStatus.Checked, Assert.Single(estimate.Checks, c => c.Rule == "vaccine-administration.cost-sharing").Status);
    }

    // Without assignment the provider may collect its charge from the patient, so nothing says the patient pays nothing; a
    // critical access hospital's clinician, whose claims are always assigned, may not.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "vaccine-administration.cost-sharing")]
    public void Not_assigned_the_patient_is_not_said_to_pay_nothing()
    {
        var estimate = Estimate(Given(Influenza) with { Participation = Participation.NonAssigned });
        Assert.Contains(ReasonCodes.NoCostSharingUnassigned, estimate.Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.NoCostSharing, estimate.Facts.Labels.Codes());
        Assert.Contains(ReasonCodes.NoCostSharing, Estimate(Given(Influenza) with { Participation = Participation.NonParticipating }).Facts.Labels.Codes());
        Assert.Contains(
            ReasonCodes.NoCostSharing, Estimate(Given(Influenza) with { Participation = Participation.NonAssigned, Setting = CriticalAccess.Setting }).Facts.Labels.Codes());
    }

    // Chapter 18, 10.2.2.1: a critical access hospital's professional revenue codes are paid the fee schedule rate, with no
    // addition stated; what its own staff gives is paid at cost.
    [Fact]
    [Trait("Req", "PS-01")]
    [Trait("Rule", "vaccine-administration.facilities")]
    public void A_critical_access_hospitals_clinician_is_paid_the_localitys_rate()
    {
        var estimate = Estimate(Given(Influenza) with { Setting = CriticalAccess.Setting });
        Assert.Equal(["28.51", "28.51", "27.94", "0.00"], estimate.Show());
        Assert.Contains(estimate.Facts.Labels, l => l.Text.Contains("a vaccine its own staff gives", StringComparison.Ordinal));
    }

    // Two vaccines of a kind, or of different kinds, on one day: each dose has its own payment.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "vaccine-administration.rate")]
    public void Every_dose_is_paid()
    {
        Assert.Equal("57.02", Estimate(Given(Influenza) with { Units = 2 }).Show()[0]);
        var both = Price(Request(Given(Influenza), Given(Pneumococcal, "2")).With(DeductibleStatus.NotMet), World, new VaccineAdministrationSystem()).Requested;
        Assert.Equal("57.02", both.Total(AmountKind.Allowed).Amount.Show());
        Assert.Equal("0.00", both.Total(AmountKind.PatientResponsibility).Amount.Show());
    }

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "EXP-04")]
    [Trait("Rule", "vaccine-administration.rate")]
    public void The_rate_says_its_row_its_locality_and_how_cms_sets_it()
    {
        var step = Estimate(Given(Influenza)).Trace[0];
        var source = Assert.IsType<RowSource>(step.Inputs[0].Source);
        Assert.Equal(("vaccine-administration", "rate"), (source.Dataset, source.Field));
        Assert.Contains("geographic adjustment factor", source.Method, StringComparison.Ordinal);
        Assert.Contains(step.Facts!, f => f is { Name: "Geographic adjustment factor", Value: "0.950" });
    }

    [Fact]
    [Trait("Req", "CPT-09")]
    [Trait("Rule", "vaccine-administration.rate")]
    public void Covid_vaccines_are_priced_from_their_own_file()
    {
        var estimate = Estimate(Given(Covid));
        Assert.Equal(["47.50", "47.50", "46.55", "0.00"], estimate.Show());
        Assert.Equal("covid-vaccine-administration", Assert.IsType<RowSource>(estimate.Trace[0].Inputs[0].Source).Dataset);

        // Without the file, nothing says what the code is for.
        Assert.Empty(Price(Request(Given(Covid)), World with { CovidVaccineAdministration = Dataset<VaccineAdministrationRates>("covid-vaccine-administration") }, new VaccineAdministrationSystem()).Requested.Line().Estimates);
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "vaccine-administration.rate")]
    public void Without_a_place_a_rate_or_whole_doses_there_is_no_price()
    {
        Assert.Equal(ReasonCodes.MissingInput, Estimate(Given(Influenza) with { Zip = null }).Show()[0]);
        Assert.Equal(ReasonCodes.LocationNotPublished, Estimate(Given(Influenza) with { Zip = Unpublished }).Show()[0]);
        Assert.Equal(ReasonCodes.NoDataForDate, Estimate(Given(Influenza) with { DateOfService = On("2027-02-01") }).Show()[0]);
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Given(Influenza) with { Units = 1.5m }).Show()[0]);
        Assert.Equal(["zip"], PricingEngine.Standard.Inputs(Given(Influenza), World).Inputs.Where(i => i.Required).Select(i => i.Input));
    }

    [Theory]
    [Trait("Req", "ADJ-09")]
    [Trait("Rule", "vaccine-administration.lesser-of")]
    [InlineData(20, "20.00")]
    [InlineData(40, "28.51")]
    public void Medicare_pays_on_the_lesser_of_the_charge_and_the_rate(int charge, string allowed) =>
        Assert.Equal(["28.51", allowed], Estimate(Given(Influenza) with { Charge = charge }).Show()[..2]);

    // Medicare Benefit Policy Manual, chapter 15, 50.4.4, part 2.E: once for a home visit, however many vaccines are given.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "vaccine-administration.home-payment")]
    public void The_home_payment_is_made_once_a_day_beside_each_dose()
    {
        var claim = Price(Request(Given(Influenza), Given(Pneumococcal, "2"), Given(Home, "3"), Given(Home, "4")).With(DeductibleStatus.NotMet), World, new VaccineAdministrationSystem()).Requested;
        Assert.Equal(["28.51", "28.51", "38.00", ReasonCodes.InputInvalid], Assert.IsType<Encounter>(claim).Lines.Select(l => Assert.Single(l.Estimates).Show()[0]));
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Given(Home) with { Units = 2 }).Show()[0]);

        // Another day is another visit.
        var days = Price(Request(Given(Home), Given(Home, "2") with { DateOfService = Day.AddDays(30) }), World, new VaccineAdministrationSystem()).Requested;
        Assert.Equal("38.00", days.Estimate("2").Show()[0]);
    }

    // A rate the caller supplies replaces only the rate (ENG-13).
    [Fact]
    [Trait("Req", "ENG-13")]
    [Trait("Rule", "vaccine-administration.home-payment")]
    public void A_supplied_rate_does_not_pay_the_home_payment_twice()
    {
        var estimate = Estimate(Given(Home) with { Units = 2, SuppliedRate = new SuppliedRate { Amount = 50m, System = "vaccine-administration" } });
        Assert.Equal(ReasonCodes.InputInvalid, estimate.Show()[0]);
    }

    // 42 CFR 410.152(h)(3)(iii): the patient, the visit and the home all matter, and a line shows none of them.
    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "vaccine-administration.home-payment")]
    public void The_conditions_of_a_home_visit_are_reported_and_name_what_the_claim_shows()
    {
        // Without a line for giving a vaccine, it is asked for; with one, nothing is left to act on.
        Assert.StartsWith("Medicare won't pay M0201 on its own", What(Given(Home)), StringComparison.Ordinal);
        Assert.Null(What(Given(Home), Given(Influenza, "2")));

        // The vaccine itself is no other service; a visit is one, and leaves no home payment.
        Assert.Null(What(Given(Home), Given(Influenza, "2"), Given(Vaccine, "3")));
        Assert.Null(What(Given(Home), Given(Influenza, "2"), Given(Flu, "3")));
        Assert.Contains("whether line 3 was furnished at the same home visit", What(Given(Home), Given(Influenza, "2"), Given(Visit, "3")), StringComparison.Ordinal);
        Assert.Contains("whether lines 3 and 4 were furnished", What(Given(Home), Given(Influenza, "2"), Given(Visit, "3"), Given(Visit, "4")), StringComparison.Ordinal);

        static string? What(params LineRequest[] lines)
        {
            var estimate = Price(Request(lines), World, new VaccineAdministrationSystem()).Requested.Estimate();
            Assert.Contains(estimate.Facts.Labels, l => l.Text.Contains("the patient has difficulty leaving home", StringComparison.Ordinal));
            var check = Assert.Single(estimate.Checks, c => c.Rule == "vaccine-administration.home-payment");
            var note = estimate.Attention.SingleOrDefault(a => a.Checks.Contains(check.Rule) && a.Reason.Code != ReasonCodes.Assumes)?.Reason.Text;
            Assert.Equal(note is null ? CheckStatus.Skipped : CheckStatus.PartiallyChecked, check.Status);
            return note;
        }
    }

    // Chapter 18, 10.2.2.1: who bills decides how it is paid. A hospital the OPPS pays has the OPPS estimate instead.
    [Fact]
    [Trait("Req", "PS-05")]
    [Trait("Rule", "vaccine-administration.facilities")]
    public void Facilities_paid_another_way_are_named_and_a_hospital_is_left_to_the_opps()
    {
        var estimate = Estimate(Given(Influenza));
        var check = Assert.Single(estimate.Checks, c => c.Rule == "vaccine-administration.facilities");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.Assumes), (check.Status, Assert.Single(check.Reasons).Code));
        // An assumption of every such line, not something to look at: nothing on the worksheet answers it (RES-06).
        Assert.Contains(ReasonCodes.Assumes, estimate.Facts.Labels.Codes());
        Assert.DoesNotContain(estimate.Attention, a => a.Reason.Code == ReasonCodes.Assumes);
        Assert.Empty(Price(Request(Given(Influenza) with { Setting = OppsSystem.Setting }), World, new VaccineAdministrationSystem()).Requested.Line().Estimates);
    }

    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "vaccine-administration.modifiers")]
    public void Modifiers_are_reported_not_evaluated()
    {
        Assert.Equal(CheckStatus.Checked, Modifiers(Given(Influenza)));
        Assert.Equal(CheckStatus.PartiallyChecked, Modifiers(Given(Influenza) with { Modifiers = ["ET"] }));

        static CheckStatus Modifiers(LineRequest line) => Assert.Single(Estimate(line).Checks, c => c.Rule == "vaccine-administration.modifiers").Status;
    }

    // Without the parameter for the date, the patient's share is unknown rather than 20 percent.
    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "vaccine-administration.cost-sharing")]
    public void Without_the_cost_sharing_rule_the_patients_share_is_unknown()
    {
        var estimate = Estimate(Given(Influenza), data: World with { Policy = Policy() });
        Assert.Equal(CheckStatus.Skipped, Assert.Single(estimate.Checks, c => c.Rule == "vaccine-administration.cost-sharing").Status);
        Assert.Null(estimate.Amounts[AmountKind.PatientResponsibility].Value);
    }

    private static VaccineAdministrationRates Rates(params (string Code, decimal Rate)[] rates) =>
        new(rates.Select((r, i) => ("00001", "01", r.Code, new VaccineAdministrationRate(r.Rate, 0.950m, Row("rate_vaccine_administration", i + 1)))));

    private static LineRequest Given(string code, string id = "1") => new() { Id = id, Code = code, DateOfService = Day, Units = 1, Zip = Local };

    private static LineEstimate Estimate(LineRequest line, DeductibleStatus? deductible = null, Snapshot? data = null)
    {
        var request = deductible is { } status ? Request(line).With(status, year: line.DateOfService.Year) : Request(line);
        return Price(request, data ?? World, new VaccineAdministrationSystem()).Requested.Estimate();
    }
}
