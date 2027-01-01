using System.Collections.Frozen;
using System.Globalization;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// Anesthesia (PS-ANE). Every anesthesia code is HCPCS Level I, so the code here is synthetic, in a format no real code
/// has. Its base units, the conversion factors and the ZIP codes are made up; the time unit, the medically directed share
/// and the supervision base units are the built-in policy values (chapter 12, 50). Expected amounts are worked out in
/// the comments.
/// </summary>
public sealed class AnesthesiaTests
{
    // Synthetic: an anesthesia code with 5 base units.
    private const string Anesthesia = "TEST-0001";

    // Synthetic: the shape of a Level I modifier, which no Level II code set has.
    private const string LevelOneShaped = "9Z";

    private static readonly string[] Required = ["modifiers", "units", "zip"];

    private static readonly string Local = Zip(1);
    private static readonly string Unpublished = Zip(2);

    private static readonly Snapshot World = new Snapshot
    {
        BaseUnits = Dataset("anesthesia-base-units", Release(new BaseUnits([(Anesthesia, 5m, Row("anesthesia_base_units", 1))]))),
        // 2025's factors have none for qualifying participants, as before 2026.
        Anesthesia = Dataset(
            "anesthesia",
            Release(new AnesthesiaFactors([("00001", "01", new AnesthesiaFactor(20m, null, Row("anesthesia_conversion", 1)))]), Span("2025-01-01", "2026-01-01")),
            Release(new AnesthesiaFactors([("00001", "01", new AnesthesiaFactor(20m, 20.2m, Row("anesthesia_conversion", 1)))]), Span("2026-01-01", "2028-01-01"))),
        Codes = Dataset("hcpcs", Release(new CodeSet(
            [Code(Anesthesia, pricing: "12")],
            new[] { "AA", "AD", "AQ", "ET", "GY", "GZ", "KX", "QK", "QS", "QX", "QY", "QZ", LevelOneShaped, "9Y" }.Select(m => Code(m))))),
        Places = Dataset("zip-locality", Release(new Places(
            [
                (Local, new Place("XX", "00001", "01", "urban"), false, Row("zip_locality", 1)),
                (Unpublished, new Place("XX", "00001", "99", "urban"), false, Row("zip_locality", 2)),
            ],
            []))),
        PrimaryCareShortage = Dataset("hpsa-primary-care", Release(new Dictionary<string, FileRow> { [Local] = Row("hpsa_zip", 1) }.ToFrozenDictionary())),
        Policy = new Policy([
            .. Policy().Parameters,
            .. Engine.Policy.BuiltIn.Parameters.Where(p => p.Name.StartsWith("anesthesia-", StringComparison.Ordinal) || p.Name is "pfs-hpsa-bonus" or Engine.Policy.CriticalAccessShare),
        ]),
    }.WithEmptyEdits();

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "anesthesia.formula")]
    [Trait("Rule", "anesthesia.time-units")]
    public void Base_and_time_units_times_the_conversion_factor()
    {
        // 60 / 15 = 4 time units; (5 + 4) x 20 = 180.00.
        var estimate = Single(Case(60, "AA"));
        Assert.Equal("180.00", estimate.Amounts[AmountKind.FeeSchedule].Show());
        Assert.Equal(Geography.Local, estimate.Facts.Geography);
        Assert.Single(estimate.Trace, s => s.RoundedToTenths && s.Rule == "anesthesia.time-units");
        Assert.Single(estimate.Trace, s => s.RoundedToCents && s.Rule == "anesthesia.formula");
    }

    [Theory]
    [Trait("Req", "EXP-01")]
    [Trait("Rule", "anesthesia.qualifying")]
    [InlineData(false)]
    [InlineData(true)]
    public void Conversion_factor_says_what_the_file_shows_of_how_CMS_sets_it(bool qualifying)
    {
        var estimate = Single(Case(60, "AA") with { Qualifying = qualifying });
        var factor = Assert.Single(estimate.Trace.SelectMany(s => s.Inputs), v => v.Name.StartsWith("Anesthesia conversion factor", StringComparison.Ordinal));
        Assert.Contains("work, practice expense and malpractice geographic indexes, weighted by the shares CMS publishes with the factors", Assert.IsType<RowSource>(factor.Source).Method, StringComparison.Ordinal);
    }

    // A bulk file says what a line counts (S1 Table 35 of docs/bulk-and-edi.md); a worksheet's units are minutes.
    [Theory]
    [Trait("Req", "EDI-12")]
    [Trait("Rule", "anesthesia.time-units")]
    [InlineData(true, "180.00")]
    [InlineData(null, "180.00")]
    [InlineData(false, ReasonCodes.InputInvalid)]
    public void A_count_that_is_not_minutes_is_never_priced_as_minutes(bool? minutes, string expected)
    {
        var fee = Single(Case(60, "AA") with { CountsMinutes = minutes }).Amounts[AmountKind.FeeSchedule];
        Assert.Equal(expected, fee.Reason?.Code ?? fee.Show());
        Assert.True(minutes != false || fee.Reason!.Text.Contains("not in minutes", StringComparison.Ordinal), fee.Reason?.Text);
    }

    // Chapter 12, 50.G: Medicare does not recognize time units for one code. 5 base units x 20 = 100.00, whatever the time
    // or the kind of count, and half of it medically directed. Until an Admin confirms which code, the line says so.
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Req", "EDI-12")]
    [Trait("Rule", "anesthesia.time-units")]
    public void The_code_without_time_units_is_paid_in_base_units_alone()
    {
        static LineEstimate Priced(string code, LineRequest line) => Assert.IsType<Encounter>(Synthetic.Price(
            Request(line), World with { PaymentModifiers = new Dictionary<string, IReadOnlyList<string>> { ["anesthesia-without-time"] = [code] } }, new AnesthesiaSystem()).Requested).Estimate();

        foreach (var line in new[] { Case(null, "AA"), Case(60, "AA"), Case(1, "AA") with { CountsMinutes = false } })
        {
            var estimate = Priced(Anesthesia, line);
            Assert.Equal("100.00", estimate.Amounts[AmountKind.FeeSchedule].Show());
            Assert.Contains(ReasonCodes.AnesthesiaWithoutTime, estimate.Facts.Labels.Codes());
            Assert.DoesNotContain(ReasonCodes.DefaultUnits, estimate.Facts.Labels.Codes());
        }

        Assert.Equal("50.00", Priced(Anesthesia, Case(60, "QK")).Amounts[AmountKind.Allowed].Show());

        var other = Priced("TEST-0002", Case(60, "AA"));
        Assert.Equal("180.00", other.Amounts[AmountKind.FeeSchedule].Show());
        Assert.DoesNotContain(other.Checks, c => c.Rule == "anesthesia.time-units");

        var unconfirmed = Single(Case(60, "AA"));
        Assert.Equal("180.00", unconfirmed.Amounts[AmountKind.FeeSchedule].Show());
        Assert.Equal([ReasonCodes.AnesthesiaTimeUnconfirmed], unconfirmed.Checks.Single(c => c.Rule == "anesthesia.time-units").Reasons.Codes());
    }

    // A medically unlikely edit limits units of service, so minutes are not held to it (synthetic limit of 1 a day).
    [Fact]
    [Trait("Req", "ENG-10")]
    public void Minutes_are_not_compared_with_a_limit_on_units()
    {
        var world = World with
        {
            PractitionerUnitLimits = Dataset("ncci-mue-practitioner", Release(new UnitLimits(new Dictionary<string, UnitLimit> { [Anesthesia] = new(1, 2, "Synthetic rationale", Row("edit_mue", 1)) }.ToFrozenDictionary(), false))),
        };
        var estimate = PricingEngine.Standard.Price(Request(Case(60, "AA")), world).Requested.Line().Estimates.Single();
        Assert.Equal("180.00", estimate.Amounts[AmountKind.FeeSchedule].Show());
        Assert.Contains(estimate.Checks, c => c.Status == CheckStatus.Skipped && c.Reasons.Any(r => r.Text.Contains("anesthesia minutes", StringComparison.Ordinal)));
    }

    // NCCI Policy Manual, chapter II, sections A and E.1: the edits are for services of one physician, and the pair of an
    // operation and its anesthesia denies anesthesia the operating physician gave. Modifiers AA to QZ name someone else, so
    // the anesthesia is paid beside the operation: (5 + 4) x 20 = 180.00, half of it medically directed.
    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    [InlineData("AA", "180.00")]
    [InlineData("QZ", "180.00")]
    [InlineData("QK", "90.00")]
    [InlineData("QX", "90.00")]
    public void Anesthesia_is_paid_beside_the_operation_it_was_given_for(string modifier, string allowed)
    {
        foreach (var ofPair in new[] { '0', '1' })
        {
            var world = Operating((Operation, Anesthesia, ofPair));
            var both = Beside(world, Case(60, modifier), Work("2", Operation));
            Assert.Equal(allowed, both.Estimate("1").Amounts[AmountKind.Allowed].Show());
            Assert.Equal("93.00", both.Estimate("2").Amounts[AmountKind.Allowed].Show());
            Assert.DoesNotContain(both.Estimate("1").Checks.SelectMany(c => c.Findings), f => f.Reason.Code.StartsWith("ptp_", StringComparison.Ordinal));
        }
    }

    // A service in column two of anesthesia is included in it when one person gave both (chapter II). Beside an operation it
    // may be the surgeon's, whose own edits decide.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    public void A_service_included_in_anesthesia_is_denied_only_without_an_operation()
    {
        var world = Operating((Operation, Anesthesia, '0'), (Anesthesia, Visit, '0'));
        Assert.Equal("0.00", Beside(world, Case(60, "AA"), Work("2", Visit)).Estimate("2").Amounts[AmountKind.Allowed].Show());
        Assert.Equal("93.00", Beside(world, Case(60, "AA"), Work("2", Visit), Work("3", Operation)).Estimate("2").Amounts[AmountKind.Allowed].Show());

        // An operation CMS lists no pair for with this anesthesia is one all the same; a service CMS includes in it is not.
        Assert.Equal("93.00", Beside(Operating((Anesthesia, Visit, '0')), Case(60, "AA"), Work("2", Visit), Work("3", Operation)).Estimate("2").Amounts[AmountKind.Allowed].Show());
        Assert.Equal("0.00", Beside(Operating((Anesthesia, Visit, '0'), (Anesthesia, Operation, '0')), Case(60, "AA"), Work("2", Visit), Work("3", Operation)).Estimate("2").Amounts[AmountKind.Allowed].Show());

        // The surgeon's own edit still denies it.
        var own = Operating((Operation, Anesthesia, '0'), (Anesthesia, Visit, '0'), (Operation, Visit, '0'));
        Assert.Equal("0.00", Beside(own, Case(60, "AA"), Work("2", Visit), Work("3", Operation)).Estimate("2").Amounts[AmountKind.Allowed].Show());
    }

    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "anesthesia.time-units")]
    [InlineData(70, "194.00")]
    [InlineData(52, "170.00")]
    [InlineData(1, "102.00")]
    public void Time_units_are_rounded_to_one_decimal(int minutes, string expected)
    {
        // 70 / 15 = 4.67 -> 4.7, (5 + 4.7) x 20 = 194.00; 52 / 15 = 3.47 -> 3.5, 8.5 x 20 = 170.00; 1 / 15 = 0.07 -> 0.1, 5.1 x 20 = 102.00.
        Assert.Equal(expected, Single(Case(minutes, "AA")).Amounts[AmountKind.FeeSchedule].Show());
    }

    [Fact]
    [Trait("Req", "ADJ-10")]
    [Trait("Rule", "anesthesia.qualifying")]
    public void An_unknown_qualifying_status_gives_both_estimates()
    {
        // 9 units x 20 = 180.00; x 20.2 = 181.80.
        var estimates = Price(Request(Case(60, "AA") with { Qualifying = null })).Requested.Line().Estimates;
        Assert.Equal([(false, "180.00"), (true, "181.80")], estimates.Select(e => (e.Qualifying!.Value, e.Amounts[AmountKind.FeeSchedule].Show())));
        Assert.Equal("For a qualifying Alternative Payment Model participant: conversion factor 20.2.", Assert.Single(estimates[1].Facts.Labels, l => l.Code == ReasonCodes.QpEstimate).Text);
    }

    [Fact]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "ADJ-07")]
    [Trait("Rule", "anesthesia.qualifying")]
    public void Each_qualifying_estimate_carries_its_own_deductible_scenarios()
    {
        var estimates = Price(Request(Case(60, "AA") with { Qualifying = null })).Requested.Line().Estimates;
        Assert.Equal(2, estimates.Count);
        Assert.All(estimates, e => Assert.Equal(AmountStatus.Scenarios, e.Amounts[AmountKind.MedicarePayment].Status));
        Assert.NotEqual(estimates[0].Amounts[AmountKind.MedicarePayment].IfNotMet, estimates[1].Amounts[AmountKind.MedicarePayment].IfNotMet);
    }

    [Fact]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "CHG-01")]
    [Trait("Rule", "anesthesia.lesser-of")]
    public void Each_qualifying_estimate_has_its_own_charge_review()
    {
        // A 181.00 charge: above the 180.00 for others, below the 181.80 for qualifying participants, which it caps.
        var estimates = Price(Request(Case(60, "AA") with { Qualifying = null, Charge = 181 }).With(DeductibleStatus.Met)).Requested.Line().Estimates;
        Assert.Equal(
            [(false, ChargeStatus.AboveFeeSchedule, 1m, "180.00"), (true, ChargeStatus.BelowFeeSchedule, -0.8m, "181.00")],
            estimates.Select(e => (e.Qualifying!.Value, e.Facts.ChargeReview.Status, e.Facts.ChargeReview.Difference!.Value, e.Amounts[AmountKind.Allowed].Show())));
    }

    [Fact]
    [Trait("Req", "ADJ-10")]
    [Trait("Rule", "anesthesia.qualifying")]
    public void Before_2026_one_conversion_factor_applies()
    {
        var estimate = Single(Case(60, "AA") with { Qualifying = null, DateOfService = On("2025-08-10") });
        Assert.Null(estimate.Qualifying);
        Assert.Equal("180.00", estimate.Amounts[AmountKind.FeeSchedule].Show());
    }

    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "anesthesia.medical-direction")]
    [InlineData("AA", "180.00")]
    [InlineData("QZ", "180.00")]
    [InlineData("QK", "90.00")]
    [InlineData("QY", "90.00")]
    [InlineData("QX", "90.00")]
    public void The_medically_directed_rate_is_half(string modifier, string expected)
    {
        // 180.00 x 50% = 90.00 for the directing physician and for the directed anesthetist.
        var estimate = Single(Case(60, modifier, "QS"));
        Assert.Equal(expected, estimate.Amounts[AmountKind.Allowed].Show());
        Assert.Equal("180.00", estimate.Amounts[AmountKind.FeeSchedule].Show());
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "anesthesia.supervision")]
    public void Medical_supervision_allows_three_base_units()
    {
        // 3 x 20 = 60.00, with no time units, so no minutes are needed.
        var estimate = Single(Case(null, "AD"));
        Assert.Equal("60.00", estimate.Amounts[AmountKind.Allowed].Show());
        Assert.StartsWith("Medically supervised (modifier AD): 3 base units", Assert.Single(estimate.Facts.Labels, l => l.Code == ReasonCodes.AnesthesiaSupervised).Text);
        Assert.DoesNotContain(estimate.Trace, s => s.Rule == "anesthesia.time-units");
        Assert.DoesNotContain(ReasonCodes.DefaultUnits, estimate.Facts.Labels.Codes());
    }

    [Theory]
    [Trait("Req", "ADJ-03")]
    [Trait("Rule", "anesthesia.hpsa")]
    // Medicare pays 180.00 - 36.00 - 2.88 = 141.12; 10 percent is 14.11. Directed, 90.00 - 18.00 - 1.44 = 70.56; 7.06.
    [InlineData("AA", "14.11")]
    [InlineData("QK", "7.06")]
    [InlineData("QZ", null)] // An anesthetist's service earns none.
    public void A_physicians_anesthesia_in_a_shortage_area_earns_the_bonus(string modifier, string? expected)
    {
        var estimate = Price(Request(Case(60, modifier)).With(DeductibleStatus.Met)).Requested.Estimate();
        Assert.Equal(expected, estimate.Bonuses.SingleOrDefault()?.Amount.Show());
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "anesthesia.lesser-of")]
    public void The_charge_caps_the_allowed_amount()
    {
        var estimate = Single(Case(60, "AA") with { Charge = 100 });
        Assert.Equal(["180.00", "100.00"], [estimate.Amounts[AmountKind.FeeSchedule].Show(), estimate.Amounts[AmountKind.Allowed].Show()]);
    }

    [Theory]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "anesthesia.formula")]
    [InlineData(null, new string[0], ReasonCodes.MissingInput, "modifiers")]
    [InlineData(60.0, new[] { "AA", "QK" }, ReasonCodes.InputInvalid, "modifiers")]
    [InlineData(null, new[] { "AA" }, ReasonCodes.MissingInput, "units")]
    [InlineData(60.5, new[] { "AA" }, ReasonCodes.InputInvalid, "units")]
    [InlineData(60.0, new[] { "AA", LevelOneShaped }, ReasonCodes.ModifierRuleUnconfirmed, "modifiers")]
    public void What_the_line_lacks_is_named(double? minutes, string[] modifiers, string code, string field)
    {
        var reason = Single(Case(minutes is { } m ? (decimal)m : null, modifiers)).Amounts[AmountKind.FeeSchedule].Reason!;
        Assert.Equal((code, field), (reason.Code, reason.Details["field"]));
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "anesthesia.formula")]
    public void Of_the_confirmed_payment_modifiers_anesthesia_takes_only_those_that_change_no_amount()
    {
        // Synthetic: Level I-shaped modifiers an Admin confirmed as changing no amount, for a distinct service, and for another rule (ADR 0021).
        var world = World with { PaymentModifiers = new Dictionary<string, IReadOnlyList<string>> { ["distinct-service"] = ["9X"], ["no-adjustment"] = [LevelOneShaped], ["unusual-services"] = ["9Y"] } };
        LineEstimate Priced(params string[] modifiers) =>
            Assert.IsType<Encounter>(Synthetic.Price(Request(Case(60, modifiers)), world, new AnesthesiaSystem()).Requested).Estimate();
        Assert.Equal("180.00", Priced("AA", LevelOneShaped).Amounts[AmountKind.FeeSchedule].Show());
        Assert.Equal("180.00", Priced("AA", "9X").Amounts[AmountKind.FeeSchedule].Show());
        Assert.Equal(ReasonCodes.ModifierRuleUnconfirmed, Priced("AA", "9Y").Amounts[AmountKind.FeeSchedule].Show());
    }

    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "anesthesia.formula")]
    [InlineData(null, ReasonCodes.MissingInput)]
    [InlineData(2, ReasonCodes.LocationNotPublished)]
    public void The_locality_needs_a_published_factor(int? zip, string expected) =>
        Assert.Equal(expected, Single(Case(60, "AA") with { Zip = zip is { } z ? Zip(z) : null }).Amounts[AmountKind.FeeSchedule].Show());

    [Fact]
    [Trait("Req", "ADJ-01")]
    public void The_payment_modifier_not_the_provider_type_says_who_furnished_it() =>
        Assert.Equal("180.00", Single(Case(60, "QZ") with { ProviderType = ProviderType.Physician }).Amounts[AmountKind.FeeSchedule].Show());

    [Fact]
    [Trait("Req", "ADJ-04")]
    [Trait("Rule", "anesthesia.mips")]
    public void An_entered_MIPS_adjustment_changes_Medicare_payment_and_not_for_a_qualifying_participant()
    {
        // 180.00 allowed, 36.00 coinsurance; 144.00 x 98 percent = 141.12, less 2.82 sequestration = 138.30.
        var request = Request(Case(60, "AA") with { MipsPercent = -2, Qualifying = null }).With(DeductibleStatus.Met);
        var estimates = Assert.IsType<Encounter>(Price(request).Requested).Line().Estimates;
        Assert.Equal(["180.00", "180.00", "138.30", "36.00"], estimates.Single(e => e.Qualifying == false).Show());
        Assert.DoesNotContain(estimates.Single(e => e.Qualifying == true).Trace, s => s.Rule == "anesthesia.mips");
        Assert.Contains(ReasonCodes.MipsNotApplied, estimates.Single(e => e.Qualifying == true).Facts.Labels.Codes());
    }

    [Theory]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "anesthesia.modifiers")]
    [InlineData("QS", CheckStatus.Checked)]
    [InlineData("ET", CheckStatus.PartiallyChecked)]
    [InlineData("KX", CheckStatus.Checked)]
    public void Modifiers_without_a_rule_here_are_reported(string modifier, CheckStatus expected) =>
        Assert.Equal(expected, Single(Case(60, "AA", modifier)).Checks.Single(c => c.Rule == "anesthesia.modifiers").Status);

    // Chapter 12, 50.E: multiple procedures are billed as one line; Breaking B prices each line as entered. The lines
    // share the deductible, so only the fee schedule and allowed amounts are compared.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "anesthesia.multiple-procedures")]
    public void Each_of_several_anesthesia_lines_is_priced_as_entered()
    {
        var both = Price(Request(Case(60, "AA"), Case(30, "AA") with { Id = "2" })).Requested;
        Assert.Equal(Single(Case(60, "AA")).Show()[..2], both.Estimate("1").Show()[..2]);
        Assert.Equal(Single(Case(30, "AA")).Show()[..2], both.Estimate("2").Show()[..2]);
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    public void A_supplied_rate_does_not_fit_minutes()
    {
        var result = Price(Request(Case(60, "AA") with { Zip = Unpublished, SuppliedRate = new SuppliedRate { Amount = 50, System = "anesthesia" } }));
        Assert.Equal(ReasonCodes.RateMismatch, result.RefusedRates["1"].Code);
    }

    [Fact]
    [Trait("Req", "ENG-06")]
    public void It_asks_for_the_time_the_modifier_and_the_location()
    {
        var engine = new PricingEngine([new AnesthesiaSystem()]);
        var needs = engine.Inputs(Line("1", Anesthesia, on: Day), World).Inputs;
        Assert.All(Required, input => Assert.True(needs.Single(n => n.Input == input).Required));
        Assert.False(engine.Inputs(Line("1", Anesthesia, on: Day) with { Modifiers = ["AD"] }, World).Inputs.Single(n => n.Input == "units").Required);
    }

    // Asked with the first answers, as for the physician fee schedule: before the ZIP code picks the factor.
    [Fact]
    [Trait("Req", "ENG-06")]
    [Trait("Req", "ADJ-10")]
    [Trait("Rule", "anesthesia.qualifying")]
    public void It_asks_about_a_qualifying_participant_where_the_year_has_a_factor_for_one()
    {
        var line = Case(60, "AA") with { Qualifying = null };
        bool Asks(LineRequest asked) => new PricingEngine([new AnesthesiaSystem()]).Inputs(asked, World).Inputs.Any(n => n.Input == "qpStatus");
        Assert.True(Asks(line));
        Assert.True(Asks(line with { Zip = null }));
        Assert.False(Asks(line with { Zip = null, Qualifying = true }));
        Assert.False(Asks(line with { DateOfService = On("2025-08-10") }));
        Assert.False(Asks(line with { Zip = null, DateOfService = On("2025-08-10") }));
    }

    [Fact]
    [Trait("Req", "CODE-02")]
    public void The_level_two_code_set_does_not_decide_level_one_codes()
    {
        // Synthetic: a code with the shape of a Level I code, built at runtime; no fee schedule lists it.
        var shaped = string.Concat(Enumerable.Repeat("0", 4)) + "1";
        Assert.Equal(ReasonCodes.NoPaymentSystem, Assert.IsType<Encounter>(Price(Request(Line("1", shaped, on: Day))).Requested).Line().Unavailable!.Code);
    }

    // Chapter 4, 250.3: "(Sum of base units plus time) times conversion factor minus (deductible and coinsurance) times
    // 1.15". 180.00 less 36.00 is 144.00, times 1.15 is 165.60, less 2 percent is 162.29.
    [Theory]
    [Trait("Req", "PS-01")]
    [Trait("Rule", "anesthesia.critical-access")]
    [InlineData("AA", "180.00", "162.29", "36.00")]
    [InlineData("QZ", "180.00", "162.29", "36.00")]
    [InlineData("QK", "90.00", "81.14", "18.00")]
    public void A_critical_access_hospital_is_paid_115_percent_of_Medicares_share(string modifier, string allowed, string paid, string patient)
    {
        var estimate = Price(Request(Case(60, modifier) with { Setting = CriticalAccess.Setting }).With(DeductibleStatus.Met)).Requested.Estimate();
        Assert.Equal([allowed, paid, patient], estimate.Show()[1..]);
        Assert.Equal(CheckStatus.Checked, estimate.Checks.Single(c => c.Rule == "anesthesia.modifiers").Status);
    }

    // Synthetic: an operation with a 90-day global period and a visit, each at (2 + 1 + 0.1) x 30 = 93.00, national.
    private const string Operation = "TEST-0003";
    private const string Visit = "TEST-0004";

    private static Snapshot Operating(params (string One, string Two, char Modifier)[] pairs) => World.WithEdits(Pairs(edits: pairs)) with
    {
        Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease([(Operation, "", PhysicianTests.Rate("A", 2, 1, 1, 0.1m, globalDays: "090")), (Visit, "", PhysicianTests.Rate("A", 2, 1, 1, 0.1m))], [], []), Always)),
        Codes = Dataset("hcpcs", Release(new CodeSet(
            [Code(Anesthesia, pricing: "12"), Code(Operation, pricing: "11"), Code(Visit, pricing: "11")],
            World.Codes.On(Day)!.Data.Modifiers.Values))),
    };

    private static LineRequest Work(string id, string code) => Line(id, code, on: Day) with { Qualifying = false, Setting = PhysicianSystem.Facility };

    private static Encounter Beside(Snapshot world, params LineRequest[] lines) =>
        Synthetic.Price(Request(lines), world, new AnesthesiaSystem(), new PhysicianSystem()).Requested!;

    private static LineRequest Case(decimal? minutes, params string[] modifiers) =>
        Line("1", Anesthesia, on: Day) with { Units = minutes, Modifiers = modifiers, Zip = Local, Qualifying = false };

    private static string Zip(int number) => number.ToString("D5", CultureInfo.InvariantCulture);

    private static PricingResult Price(PricingRequest request) => Synthetic.Price(request, World, new AnesthesiaSystem());

    private static LineEstimate Single(LineRequest line) => Assert.IsType<Encounter>(Price(Request(line)).Requested).Estimate();
}
