using System.Globalization;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// Ambulance services (PS-AMB). The codes are real HCPCS Level II codes; every amount, place and ZIP
/// code is made up, so these test how the rules in docs/payment-systems/ambulance.md are applied.
/// </summary>
public sealed class AmbulanceTests
{
    private const string Miles = "A0425";
    private const string Advanced = "A0427";
    private const string Basic = "A0428";
    private const string BasicEmergency = "A0429";
    private const string Intercept = "A0432";
    private const string Helicopter = "A0431";
    private const string AirMiles = "A0436";

    private static readonly string Urban = Zip(1);
    private static readonly string Rural = Zip(2);
    private static readonly string SuperRural = Zip(3);
    private static readonly string Elsewhere = Zip(4);
    private static readonly string RuralElsewhere = Zip(5);

    private static readonly AmbulanceRates Rates = new(
    [
        Rate(Miles, 9, 10, null, 15),
        Rate(Advanced, 700, 710, 870, null),
        Rate(Basic, 400, 410, 500, null),
        Rate(BasicEmergency, 600, 610, 750, null),
        Rate(Intercept, 450, 460, null, null),
        Rate(Helicopter, 5000, 7500, null, 7500),
        Rate(AirMiles, 30.05m, 45.05m, null, 45.05m),
    ]);

    private static readonly Snapshot World = new Snapshot
    {
        Ambulance = Dataset("ambulance", Release(Rates)),
        Codes = Dataset("hcpcs", Release(new CodeSet(Rates.Codes.Append("E0100").Select(c => Code(c, pricing: "52")), new[] { "GJ", "GM", "ET", "GY", "GZ", "KX", "TQ", "QL", "QN" }.Select(m => Code(m))))),
        Places = Dataset("zip-locality", Release(new Places(
            new[] { (Urban, "urban", "01"), (Rural, "rural", "01"), (SuperRural, "super_rural", "01"), (Elsewhere, "urban", "99"), (RuralElsewhere, "rural", "99") }
                .Select((z, i) => (z.Item1, new Place("XX", "00001", z.Item3, z.Item2), false, Row("zip_locality", i + 1))), []))),
        Policy = Policy(),
    }.WithEmptyEdits();

    [Theory]
    [Trait("Req", "GEO-02")]
    [Trait("Rule", "ambulance.location")]
    [InlineData(1, Basic, "400.00")]
    [InlineData(2, Basic, "410.00")]
    [InlineData(3, Basic, "500.00")]
    [InlineData(1, Helicopter, "5000.00")]
    [InlineData(2, Helicopter, "7500.00")]
    [InlineData(3, Helicopter, "7500.00")]
    [InlineData(4, Basic, ReasonCodes.LocationNotPublished)]
    [InlineData(9, Basic, ReasonCodes.ZipUnknown)]
    public void Pickup_point_decides_the_amount(int zip, string code, string expected) => Assert.Equal(expected, Fee(Trip(code) with { Zip = Zip(zip) }));

    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "ambulance.location")]
    public void Pickup_point_is_asked_for()
    {
        Assert.Equal("Enter the ZIP code where the patient is picked up.", Estimate(Trip(Basic) with { Zip = null }).Amounts[AmountKind.FeeSchedule].Reason!.Text);
        Assert.Equal(ReasonCodes.MissingInput, Fee(Trip(Basic) with { Zip = null, State = "XX" }));
    }

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Rule", "ambulance.location")]
    public void Amount_is_traced_to_its_row_and_so_is_the_place()
    {
        var estimate = Estimate(Trip(Basic) with { Zip = SuperRural });
        var source = Assert.IsType<RowSource>(estimate.Trace[0].Inputs[0].Source);
        Assert.Equal(("ambulance", "rate_ambulance", "super_rural"), (source.Dataset, source.Row.File.Table, source.Field));
        Assert.Equal([("Contractor", "00001"), ("Locality", "01"), ("Area", "super rural")], estimate.Trace[0].Facts.Select(f => (f.Name, f.Value)));
        Assert.Equal(Geography.Local, estimate.Facts.Geography);
        Assert.Contains(ReasonCodes.InformationalAmounts, estimate.Facts.Labels.Codes());
    }

    // Only ground base rates rise in a super rural area (chapter 15, 20.1.4 A.7), so an amount a file gives there for
    // mileage or an air transport never prices one. Made up: 777 in that column.
    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "ambulance.location")]
    [InlineData(Miles, 18, "265.00")]
    [InlineData(AirMiles, 1, "45.05")]
    [InlineData(Helicopter, 1, "7500.00")]
    public void A_super_rural_amount_for_mileage_or_air_is_never_used(string code, int units, string expected)
    {
        // Ground miles: 17 x 15 + 1 x 10 = 265.00.
        var world = World with { Ambulance = Dataset("ambulance", Release(new AmbulanceRates([Rate(Miles, 9, 10, 777, 15), Rate(AirMiles, 30.05m, 45.05m, 777, 45.05m), Rate(Helicopter, 5000, 7500, 777, 7500)]))) };
        var estimate = PricingEngine.Standard.Price(Request(Trip(code) with { Zip = SuperRural, Units = units }), world).Requested.Line().Estimates.Single();
        Assert.Equal(expected, estimate.Amounts[AmountKind.FeeSchedule].Show());
    }

    // The note on how CMS sets each kind of amount (claims manual chapter 15, 20.1.4); the price still uses the amount.
    [Theory]
    [Trait("Req", "EXP-01")]
    [Trait("Rule", "ambulance.location")]
    [InlineData(Basic, "national conversion factor times the service's relative value, with 70 percent")]
    [InlineData(Intercept, "national conversion factor times the service's relative value, with 70 percent")]
    [InlineData(Miles, "national ground mileage rate, not adjusted for the locality")]
    [InlineData(Helicopter, "national base rate for the aircraft, with half of it adjusted")]
    [InlineData(AirMiles, "national air mileage rate, not adjusted for the locality")]
    public void Published_amount_says_how_CMS_sets_it(string code, string expected)
    {
        var source = Assert.IsType<RowSource>(Estimate(Trip(code) with { Zip = Rural }).Trace[0].Inputs[0].Source);
        Assert.Contains(expected, source.Method, StringComparison.Ordinal);
        Assert.Contains("chapter 15, 20.1.4", source.Method, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "EXP-01")]
    [Trait("Rule", "ambulance.mileage")]
    public void Rural_miles_1_to_17_say_how_CMS_sets_them() =>
        Assert.All(
            Estimate(Trip(Miles) with { Zip = Rural, Units = 20 }).Trace.Where(s => s.Rule == "ambulance.mileage" && s.Inputs[0].Source is RowSource),
            s => Assert.Contains("miles 1 to 17 get half again", ((RowSource)s.Inputs[0].Source).Method, StringComparison.Ordinal));

    // 42 CFR 414.610(c)(5): half as much again for each of the first 17 rural ground miles.
    [Theory]
    [Trait("Rule", "ambulance.mileage")]
    [InlineData(1, Miles, "20", "180.00")]
    [InlineData(2, Miles, "10", "150.00")]
    [InlineData(2, Miles, "17", "255.00")]
    [InlineData(2, Miles, "17.1", "256.00")]
    [InlineData(2, Miles, "20.5", "290.00")]
    [InlineData(3, Miles, "20", "285.00")]
    [InlineData(2, AirMiles, "20", "901.00")]
    [InlineData(1, AirMiles, "10.1", "303.51")]
    [InlineData(1, Miles, "99.9", "899.10")]
    [InlineData(1, Miles, "101", "909.00")]
    [InlineData(1, Miles, "12.34", ReasonCodes.InputInvalid)]
    [InlineData(1, Miles, "100.5", ReasonCodes.InputInvalid)]
    [InlineData(1, Miles, null, ReasonCodes.MissingInput)]
    public void Miles_pay_by_area(int zip, string code, string? miles, string expected) =>
        Assert.Equal(expected, Fee(Trip(code) with { Zip = Zip(zip), Units = miles is null ? null : decimal.Parse(miles, CultureInfo.InvariantCulture) }));

    [Fact]
    [Trait("Req", "EXP-01")]
    [Trait("Rule", "ambulance.mileage")]
    public void Long_rural_trip_shows_both_rates() =>
        Assert.Equal(["$15.00 × 17", "$10.00 × 3", "$255.00 + $30.00"], Estimate(Trip(Miles) with { Zip = Rural, Units = 20 }).Trace.Where(s => s.Rule == "ambulance.mileage").Select(s => s.Substituted));

    // Claims Processing Manual, chapter 15, 30 A: with an ambulance code, such pairs mean only where it went.
    [Theory]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "ambulance.modifiers")]
    [InlineData(Basic, "RH", "400.00")]
    [InlineData(Basic, "HX", "400.00")]
    [InlineData(Basic, "XH", ReasonCodes.ModifierUnknown)]
    [InlineData(Basic, "AB", ReasonCodes.ModifierUnknown)]
    [InlineData("E0100", "RH", ReasonCodes.ModifierUnknown)]
    public void Origin_and_destination_are_modifiers(string code, string modifier, string expected)
    {
        var line = PricingEngine.Standard.Price(Request(Trip(code, modifier)), World).Requested.Line();
        Assert.Equal(expected, line.Unavailable?.Code ?? line.Estimates[0].Show()[0]);
    }

    // Chapter 15, 30 A: with an ambulance code, a pair can only say where the trip went from and to, even GJ, which the
    // code set also lists; so RH with GJ is two trips.
    [Theory]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "ambulance.modifiers")]
    [InlineData(ReasonCodes.InputInvalid, "RH", "GJ")]
    [InlineData("308.00", "GJ", "GJ")]
    [InlineData("308.00", "GJ")]
    [InlineData(ReasonCodes.InputInvalid, "RH", "HR")]
    public void Line_is_for_one_trip(string allowed, params string[] modifiers) => Assert.Equal(allowed, Estimate(Trip(Basic, modifiers)).Show()[allowed == ReasonCodes.InputInvalid ? 0 : 1]);

    // Chapter 15, 30.2: a transport is always one unit.
    [Theory]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "ambulance.location")]
    [InlineData(1, "400.00")]
    [InlineData(null, "400.00")]
    [InlineData(2, ReasonCodes.InputInvalid)]
    public void Transport_is_one_unit(int? units, string expected) => Assert.Equal(expected, Fee(Trip(Basic) with { Units = units }));

    [Theory]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "ambulance.modifiers")]
    [InlineData("RH", CheckStatus.Checked)]
    [InlineData("QN", CheckStatus.Checked)]
    [InlineData("ET", CheckStatus.PartiallyChecked)]
    [InlineData("KX", CheckStatus.Checked)]
    public void Modifiers_without_a_rule_are_reported(string modifier, CheckStatus expected) => Assert.Equal(expected, Check(Estimate(Trip(Basic, modifier)), "ambulance.modifiers").Status);

    // Claims Processing Manual, chapter 1, 60.4.2: TQ, a volunteer ambulance's transport, is denied with the provider liable.
    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "common.coverage-modifiers")]
    public void A_volunteer_ambulances_transport_is_denied_and_the_patient_owes_nothing() =>
        Assert.Equal(["400.00", "0.00", "0.00", "0.00"], Estimate(Trip(Basic, "TQ")).Show());

    // Claims Processing Manual, chapter 15, 30 A: on a trip, GX says where it began and ended, not that it is not covered.
    // From a dialysis facility, the trip pays 77 percent of the made-up rate of $400.00 (20.6).
    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "common.coverage-modifiers")]
    public void A_trips_origin_and_destination_never_deny_it() =>
        Assert.Equal("308.00", Estimate(Trip(Basic, "GX")).Show()[1]);

    // Medicare Benefit Policy Manual, chapter 10, 10.2.6 and 10.4.9: the basic life support or air base rate, with no mileage or rural adjustment.
    [Theory]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "ambulance.death")]
    [InlineData(Basic, 3, "400.00")]
    [InlineData(BasicEmergency, 2, "600.00")]
    [InlineData(Helicopter, 2, "5000.00")]
    [InlineData(Advanced, 1, ReasonCodes.InputInvalid)]
    [InlineData(Miles, 1, ReasonCodes.NoMileageAfterDeath)]
    [InlineData(AirMiles, 2, ReasonCodes.NoMileageAfterDeath)]
    public void Death_before_loading_pays_only_the_base(string code, int zip, string expected) => Assert.Equal(expected, Fee(Trip(code, "QL") with { Zip = Zip(zip) }));

    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "ambulance.death")]
    public void Mileage_after_death_is_a_known_zero() => Assert.Equal("0.00", Estimate(Trip(Miles, "QL")).Show()[2]);

    // The trip on which the patient died has no mileage, whether or not that line says so.
    [Theory]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "ambulance.death")]
    [InlineData(Miles, new string[0], ReasonCodes.MissingInput)]
    [InlineData(Miles, new[] { "RH" }, ReasonCodes.MissingInput)]
    [InlineData(Miles, new[] { "HR" }, "90.00")]
    [InlineData(AirMiles, new string[0], "300.50")]
    public void Mileage_beside_a_death_says_which_trip_it_is_for(string code, string[] modifiers, string allowed)
    {
        var result = PricingEngine.Standard.Price(Request(Trip(Basic, "QL", "RH") with { Id = "2" }, Trip(code, modifiers) with { Units = 10 }), World);
        Invariants.Hold(result);
        Assert.Equal(allowed, result.Requested.Estimate("1").Show()[1]);
        Assert.Equal(["400.00", "400.00"], result.Requested.Estimate("2").Show()[..2]);
    }

    // Nothing is shared or reduced: the patient was not transported.
    [Theory]
    [Trait("Rule", "ambulance.death")]
    [InlineData("GM")]
    [InlineData("RJ")]
    public void Death_pays_the_whole_base(string modifier) => Assert.Equal("400.00", Estimate(Trip(Basic, "QL", modifier) with { Patients = 2 }).Show()[1]);

    // 42 CFR 414.610(c)(6).
    [Theory]
    [Trait("Rule", "ambulance.shared-trip")]
    [InlineData(Basic, 2, "400.00", "300.00")]
    [InlineData(Basic, 3, "400.00", "240.00")]
    [InlineData(Basic, 5, "400.00", "240.00")]
    [InlineData(Miles, 2, "90.00", "45.00")]
    [InlineData(Miles, 3, "90.00", "30.00")]
    [InlineData(Miles, 7, "90.00", "12.86")]
    [InlineData(Basic, 1, "400.00", ReasonCodes.MissingInput)]
    [InlineData(Basic, null, "400.00", ReasonCodes.MissingInput)]
    public void Patients_share_a_trip(string code, int? patients, string fee, string allowed) =>
        Assert.Equal([fee, allowed], Estimate(Trip(code, "GM") with { Patients = patients, Units = code == Miles ? 10 : 1 }).Show()[..2]);

    // The base and the mileage of one trip are shared alike.
    [Theory]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "ambulance.shared-trip")]
    [InlineData(null, null, ReasonCodes.MissingInput)]
    [InlineData(1, null, "90.00")]
    [InlineData(2, null, "45.00")]
    [InlineData(null, "HR", "90.00")]
    [InlineData(null, "RH", ReasonCodes.MissingInput)]
    public void Mileage_beside_a_shared_trip_says_how_many_were_on_board(int? patients, string? trip, string allowed)
    {
        var result = PricingEngine.Standard.Price(Request(Trip(Basic, "GM", "RH") with { Id = "2", Patients = 2 }, Trip(Miles, trip is null ? [] : [trip]) with { Units = 10, Patients = patients }), World);
        Invariants.Hold(result);
        Assert.Equal(allowed, result.Requested.Estimate("1").Show()[1]);
    }

    [Fact]
    [Trait("Rule", "ambulance.shared-trip")]
    public void One_patient_shares_nothing()
    {
        Assert.Equal("400.00", Estimate(Trip(Basic)).Show()[1]);
        Assert.Equal("400.00", Estimate(Trip(Basic) with { Patients = 1 }).Show()[1]);
        Assert.Equal("300.00", Estimate(Trip(Basic) with { Patients = 2 }).Show()[1]);
        Assert.Equal(ReasonCodes.InputInvalid, Assert.Single(PricingEngine.Standard.Price(Request(Trip(Basic) with { Patients = 0 }), World).Problems).Code);
    }

    // Claims Processing Manual, chapter 15, 20.6: 23 percent less since October 1, 2018.
    [Theory]
    [Trait("Rule", "ambulance.dialysis")]
    [InlineData(Basic, "RJ", "308.00")]
    [InlineData(Basic, "GR", "308.00")]
    [InlineData(Basic, "GJ", "308.00")]
    [InlineData(Basic, "RH", "400.00")]
    [InlineData(BasicEmergency, "RJ", "600.00")]
    [InlineData(Advanced, "RJ", "700.00")]
    [InlineData(Miles, "RJ", ReasonCodes.MissingInput)]
    [InlineData(Miles, "RH", "90.00")]
    public void Dialysis_trips_pay_less(string code, string modifier, string allowed) =>
        Assert.Equal(allowed, Estimate(Trip(code, modifier) with { Units = code == Miles ? 10 : 1 }).Show()[1]);

    [Theory]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "ambulance.dialysis")]
    [InlineData(Basic, "RJ", 0, "69.30")]
    [InlineData(BasicEmergency, "RJ", 0, "90.00")]
    [InlineData(Basic, "JR", 0, ReasonCodes.MissingInput)]
    [InlineData(Basic, "RJ", 1, ReasonCodes.MissingInput)]
    public void Dialysis_mileage_goes_with_its_transport(string code, string modifier, int days, string allowed)
    {
        var result = PricingEngine.Standard.Price(Request(Trip(code, modifier) with { Id = "2", DateOfService = Day.AddDays(days) }, Trip(Miles, "RJ") with { Units = 10 }), World);
        Invariants.Hold(result);
        Assert.Equal(allowed, result.Requested.Estimate("1").Show()[1]);
    }

    // Without where it went, a trip is taken not to be for dialysis, and the check says so.
    [Theory]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "ambulance.dialysis")]
    [InlineData(Basic, 1, "400.00", CheckStatus.Skipped)]
    [InlineData(Miles, 10, "90.00", CheckStatus.Skipped)]
    [InlineData(BasicEmergency, 1, "600.00", null)]
    public void Trip_without_origin_and_destination_is_reported(string code, int units, string allowed, CheckStatus? status)
    {
        var estimate = Estimate(Trip(code) with { Units = units });
        Assert.Equal(allowed, estimate.Show()[1]);
        Assert.Equal(status, estimate.Checks.SingleOrDefault(c => c.Rule == "ambulance.dialysis")?.Status);
        Assert.Equal(status is null ? null : ReasonCodes.MissingInput, estimate.Checks.SingleOrDefault(c => c.Rule == "ambulance.dialysis")?.Reasons[0].Code);
    }

    // 42 CFR 414.610: whether CMS notified the organization of a reduction is not known here, so the estimate says what it assumes, among its
    // assumptions: on every trip, a note to look at would hide the ones that matter.
    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "ambulance.data-reporting")]
    public void The_estimate_assumes_that_cost_data_was_reported()
    {
        var estimate = Estimate(Trip(Basic));
        var check = Assert.Single(estimate.Checks, c => c.Rule == "ambulance.data-reporting");
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.Assumes), (check.Status, Assert.Single(check.Reasons).Code));
        Assert.Contains(estimate.Facts.Labels, l => l.Text.Contains("cost data", StringComparison.Ordinal));
        Assert.DoesNotContain(estimate.Attention, a => a.Reason.Text.Contains("cost data", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "ambulance.dialysis")]
    public void Mileage_of_an_emergency_is_not_for_dialysis()
    {
        var result = PricingEngine.Standard.Price(Request(Trip(BasicEmergency) with { Id = "2" }, Trip(Miles) with { Units = 10 }), World);
        Assert.DoesNotContain(result.Requested.Estimate("1").Checks, c => c.Rule == "ambulance.dialysis");
    }

    [Theory]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "ambulance.dialysis")]
    [InlineData(new string[0], ReasonCodes.MissingInput)]
    [InlineData(new[] { "RH" }, "90.00")]
    [InlineData(new[] { "RJ" }, "69.30")]
    public void Mileage_beside_a_dialysis_trip_says_where_it_went(string[] modifiers, string allowed)
    {
        var result = PricingEngine.Standard.Price(Request(Trip(Basic, "RJ") with { Id = "2" }, Trip(Miles, modifiers) with { Units = 10 }), World);
        Invariants.Hold(result);
        Assert.Equal(allowed, result.Requested.Estimate("1").Show()[1]);
        Assert.Equal("308.00", result.Requested.Estimate("2").Show()[1]);
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "ambulance.dialysis")]
    public void Dialysis_mileage_goes_with_transports_of_one_kind()
    {
        var result = PricingEngine.Standard.Price(Request(Trip(Basic, "RJ") with { Id = "2" }, Trip(Basic, "RJ") with { Id = "3" }, Trip(Miles, "RJ") with { Units = 10 }), World);
        Assert.Equal("69.30", result.Requested.Estimate("1").Show()[1]);
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "ambulance.dialysis")]
    public void Dialysis_mileage_of_two_kinds_of_transport_is_unknown()
    {
        var result = PricingEngine.Standard.Price(Request(Trip(Basic, "RJ") with { Id = "2" }, Trip(BasicEmergency, "RJ") with { Id = "3" }, Trip(Miles, "RJ") with { Units = 10 }), World);
        Assert.Equal(["90.00", ReasonCodes.MissingInput], result.Requested.Estimate("1").Show()[..2]);
        Assert.Equal("308.00", result.Requested.Estimate("2").Show()[1]);
    }

    [Theory]
    [Trait("Rule", "ambulance.intercept-mileage")]
    [InlineData(null, null, 0, ReasonCodes.MedicareDoesNotPay)]
    [InlineData(null, "RH", 0, ReasonCodes.MedicareDoesNotPay)]
    [InlineData(BasicEmergency, null, 0, "90.00")]
    [InlineData(null, null, 1, "90.00")]
    public void Paramedic_intercept_has_no_mileage(string? other, string? trip, int days, string allowed)
    {
        // Chapter 15, 20.1.4 A.4: "The mileage rate per statute mile applies for all types of ground ambulance services, except Paramedic Intercept".
        LineRequest[] transports = other is null ? [Trip(Intercept, trip is null ? [] : [trip]) with { Id = "2", DateOfService = Day.AddDays(days) }]
            : [Trip(Intercept) with { Id = "2" }, Trip(other) with { Id = "3" }];
        var result = PricingEngine.Standard.Price(Request([.. transports, Trip(Miles, trip is null ? [] : [trip]) with { Units = 10 }]), World);
        Invariants.Hold(result);
        Assert.Equal(allowed, result.Requested.Estimate("1").Show()[1]);
        Assert.Equal("450.00", result.Requested.Estimate("2").Show()[1]);
    }

    // Chapter 15, 20.3: "Air ambulance services may be paid only for ambulance services to a hospital."
    [Theory]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "ambulance.air-destination")]
    [InlineData("SH", "SH", "5000.00", "300.50", null)]
    [InlineData("SI", "SI", "5000.00", "300.50", null)]
    [InlineData("SX", "SX", "5000.00", "300.50", null)]
    [InlineData("HN", "HN", ReasonCodes.MedicareDoesNotPay, ReasonCodes.MedicareDoesNotPay, null)]
    [InlineData("HR", null, ReasonCodes.MedicareDoesNotPay, ReasonCodes.MedicareDoesNotPay, null)]
    [InlineData("SH", null, "5000.00", "300.50", null)]
    [InlineData(null, null, "5000.00", "300.50", ReasonCodes.MissingInput)]
    public void An_air_ambulance_is_paid_only_to_a_hospital(string? transport, string? mileage, string flight, string miles, string? asks)
    {
        var result = PricingEngine.Standard.Price(Request(Trip(Helicopter, transport is null ? [] : [transport]), Trip(AirMiles, mileage is null ? [] : [mileage]) with { Id = "2", Units = 10 }), World);
        Invariants.Hold(result);
        Assert.Equal([flight, miles], [result.Requested.Estimate("1").Show()[1], result.Requested.Estimate("2").Show()[1]]);
        Assert.Equal(asks, result.Requested.Estimate("1").Checks.SingleOrDefault(c => c.Rule == "ambulance.air-destination" && c.Status == CheckStatus.Skipped)?.Reasons.Single().Code);
        Assert.Equal("0.00", Estimate(Trip(Helicopter, "SP")).Show()[2]);

        // A ground ambulance may go elsewhere, and a patient who died was taken nowhere.
        Assert.Equal("400.00", Estimate(Trip(Basic, "HN")).Show()[1]);
        Assert.Equal("5000.00", Estimate(Trip(Helicopter, "QL")).Show()[1]);
    }

    [Fact]
    [Trait("Rule", "ambulance.dialysis")]
    public void Dialysis_reduction_was_smaller_before_october_2018()
    {
        var data = World with
        {
            Ambulance = Dataset("ambulance", Release(Rates, Span("2018-01-01", "2019-01-01"))),
            Codes = Dataset("hcpcs", Release(World.Codes.Releases[0].Data, Span("2018-01-01", "2019-01-01"))),
            Places = Dataset("zip-locality", Release(World.Places.Releases[0].Data, Span("2018-01-01", "2019-01-01"))),
        };
        Assert.Equal("360.00", Estimate(Trip(Basic, "RJ") with { DateOfService = On("2018-09-30") }, data).Show()[1]);
        Assert.Equal("308.00", Estimate(Trip(Basic, "RJ") with { DateOfService = On("2018-10-01") }, data).Show()[1]);
    }

    [Fact]
    [Trait("Req", "ADJ-09")]
    [Trait("Req", "CHG-01")]
    [Trait("Rule", "ambulance.lesser-of")]
    public void Medicare_pays_on_the_lesser_of_the_charge_and_the_amount_for_each_line()
    {
        var result = PricingEngine.Standard.Price(Request(Trip(Basic) with { Charge = 350 }, Trip(Miles) with { Id = "2", Units = 10, Charge = 200 }).With(DeductibleStatus.Met), World);
        Invariants.Hold(result);
        Assert.Equal(["400.00", "350.00", "274.40", "70.00"], result.Requested.Estimate("1").Show());
        Assert.Equal(["90.00", "90.00", "70.56", "18.00"], result.Requested.Estimate("2").Show());
        Assert.Equal(ReasonCodes.ChargeBelow, result.Requested.Estimate("1").Facts.ChargeReview.Reason.Code);
        Assert.Equal(ReasonCodes.ChargeAbove, result.Requested.Estimate("2").Facts.ChargeReview.Reason.Code);
    }

    // The charge is compared with what the reductions leave, the amount the cap compares it with (42 CFR 414.610(c)(6) and (c)(8)).
    [Theory]
    [Trait("Req", "ADJ-09")]
    [Trait("Req", "CHG-01")]
    [Trait("Rule", "ambulance.lesser-of")]
    [InlineData(Basic, "RJ", null, 350, "308.00", ReasonCodes.ChargeAbove)]
    [InlineData(Basic, "RJ", null, 300, "300.00", ReasonCodes.ChargeBelow)]
    [InlineData(Basic, "RJ", null, 308, "308.00", ReasonCodes.ChargeEqual)]
    [InlineData(Basic, "GM", 2, 350, "300.00", ReasonCodes.ChargeAbove)]
    [InlineData(Basic, "GM", 2, 250, "250.00", ReasonCodes.ChargeBelow)]
    [InlineData(Basic, "GM", null, 350, ReasonCodes.MissingInput, ReasonCodes.AmountUnavailable)]
    [InlineData(Miles, "GM", 2, 60, "45.00", ReasonCodes.ChargeAbove)]
    [InlineData(Miles, "GM", 2, 40, "40.00", ReasonCodes.ChargeBelow)]
    public void Charge_review_compares_with_the_amount_before_the_cap(string code, string modifier, int? patients, int charge, string allowed, string review)
    {
        var estimate = Estimate(Trip(code, modifier) with { Units = code == Miles ? 10 : 1, Patients = patients, Charge = charge });
        Assert.Equal(allowed, estimate.Show()[1]);
        var facts = estimate.Facts.ChargeReview;
        Assert.Equal(review, facts.Reason.Code);
        if (facts.Status != ChargeStatus.NotCompared)
        {
            Assert.Equal(facts.Charge - facts.FeeSchedule, facts.Difference);
            Assert.Equal(Math.Min(facts.Charge!.Value, facts.FeeSchedule!.Value), facts.Allowed);
        }
    }

    [Fact]
    [Trait("Req", "ENG-06")]
    public void Inputs_are_those_that_matter()
    {
        Assert.Equal(["zip", "modifiers", "patients", "units", "charge", "deductible"], Inputs(Trip(Basic)));
        Assert.Equal(["zip", "patients", "units", "charge", "deductible"], Inputs(Trip(Basic, "RH")));
        Assert.Equal(["zip", "patients", "units", "charge", "deductible"], Inputs(Trip(BasicEmergency)));
        Assert.Equal(["zip", "units", "modifiers", "patients", "charge", "deductible"], Inputs(Trip(Miles)));
        Assert.True(PricingEngine.Standard.Inputs(Trip(Miles), World).Inputs.Single(i => i.Input == "units").Required);
        Assert.True(PricingEngine.Standard.Inputs(Trip(Basic, "GM"), World).Inputs.Single(i => i.Input == "patients").Required);

        static string[] Inputs(LineRequest line) => [.. PricingEngine.Standard.Inputs(line, World).Inputs.Select(i => i.Input)];
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    public void Without_a_release_for_the_date_there_is_no_amount()
    {
        var data = World with { Ambulance = Dataset("ambulance", Release(Rates, Span("2025-01-01", "2026-08-01"))) };
        var result = PricingEngine.Standard.Price(Request(Trip(Basic)), data);
        Invariants.Hold(result);
        Assert.Equal(ReasonCodes.NoDataForDate, result.Requested.Estimate().Show()[0]);
        Assert.Equal(On("2026-07-31"), Assert.Single(result.Offer!.Sets).Date);

        // Before the miles are entered too, and whether or not the patient died.
        foreach (var line in new[] { Trip(Miles) with { Units = null }, Trip(Miles, "QL") })
        {
            Assert.Equal(ReasonCodes.NoDataForDate, PricingEngine.Standard.Price(Request(line), data).Requested.Estimate().Show()[0]);
        }
    }

    [Fact]
    [Trait("Req", "ENG-06")]
    public void Miles_are_never_assumed()
    {
        Assert.DoesNotContain(ReasonCodes.DefaultUnits, Estimate(Trip(Miles) with { Units = null }).Facts.Labels.Codes());
        Assert.Contains(ReasonCodes.DefaultUnits, Estimate(Trip(Basic) with { Units = null }).Facts.Labels.Codes());
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    public void Missing_data_is_blamed_only_for_ambulance_codes()
    {
        var data = World with { Ambulance = Dataset<AmbulanceRates>("ambulance"), Codes = Dataset("hcpcs", Release(new CodeSet([Code(Basic, pricing: "52"), Code("E0100", pricing: "32")], []))) };
        Assert.Equal(ReasonCodes.NoDataForDate, PricingEngine.Standard.Price(Request(Trip(Basic)), data).Requested.Line().Unavailable!.Code);
        Assert.Equal(ReasonCodes.NoPaymentSystem, new PricingEngine([new AmbulanceSystem()]).Price(Request(Trip("E0100")), data).Requested.Line().Unavailable!.Code);
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    public void Supplied_rate_needs_what_the_rules_need()
    {
        var rate = new SuppliedRate { Amount = 40, System = "ambulance" };
        PricingResult Priced(LineRequest line) => PricingEngine.Standard.Price(Request(line with { SuppliedRate = rate }), World);
        Assert.Equal("40.00", Priced(Trip(Basic) with { Zip = Elsewhere }).Supplied.Estimate().Show()[0]);
        Assert.Equal("400.00", Priced(Trip(Miles) with { Zip = Elsewhere, Units = 10 }).Supplied.Estimate().Show()[0]);
        Assert.Equal(ReasonCodes.RateRulesMissing, Priced(Trip(Miles) with { Zip = Zip(9), Units = 10 }).RefusedRates["1"].Code);
        Assert.Equal(ReasonCodes.RateRulesMissing, Priced(Trip(Miles) with { Zip = RuralElsewhere, Units = 10 }).RefusedRates["1"].Code);
        Assert.Equal(ReasonCodes.RateRulesMissing, Priced(Trip(Miles) with { Zip = RuralElsewhere, Units = 20 }).RefusedRates["1"].Code);
        Assert.Equal(ReasonCodes.RateRulesMissing, Priced(Trip(Miles) with { Zip = Elsewhere, Units = null }).RefusedRates["1"].Code);
        Assert.Equal(ReasonCodes.RateRulesMissing, Priced(Trip(Basic, "QL") with { Zip = Elsewhere }).RefusedRates["1"].Code);
        Assert.Equal(ReasonCodes.RateNotNeeded, Priced(Trip(Basic)).RefusedRates["1"].Code);
        Assert.Equal(ReasonCodes.RateMismatch, Priced(Trip("E0100")).RefusedRates["1"].Code);
    }

    private static string Zip(int number) => number.ToString("D5", CultureInfo.InvariantCulture);

    private static (string Contractor, string Locality, string Code, AmbulanceRate Rate) Rate(string code, decimal urban, decimal rural, decimal? superRural, decimal? first) =>
        ("00001", "01", code, new AmbulanceRate(urban, rural, superRural, first, Row("rate_ambulance", 1)));

    // Chapter 15, 10.4: "Payment for ambulance services may be made only on an assignment related basis", so assignment
    // is no assumption.
    [Fact]
    [Trait("Req", "ENG-07")]
    public void Assignment_is_not_assumed() =>
        Assert.DoesNotContain(ReasonCodes.DefaultAssignment, Estimate(Trip(Basic, "RH")).Facts.Labels.Codes());

    private static LineRequest Trip(string code, params string[] modifiers) => new() { Id = "1", Code = code, Modifiers = modifiers, DateOfService = Day, Units = 1, Zip = Urban };

    private static LineEstimate Estimate(LineRequest line, Snapshot? data = null)
    {
        var result = PricingEngine.Standard.Price(Request(line), data ?? World);
        Invariants.Hold(result);
        return result.Requested.Estimate();
    }

    private static string Fee(LineRequest line) => Estimate(line).Show()[0];

    private static CheckResult Check(LineEstimate estimate, string rule) => Assert.Single(estimate.Checks, c => c.Rule == rule);
}
