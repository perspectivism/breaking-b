using System.Globalization;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// The visit complexity modifiers of 2027 (CY 2027 physician fee schedule final rule, 91 FR 71098 to 71104): B1 pays a
/// visit 16 percent more and B2 32 percent more. The visits CMS names are Level I codes, so one made up at run time stands
/// for them, as an Admin confirmed it; the rates are synthetic: the visit (2 + 1.5 + 0.1) x 30 = 108.00, non-facility.
/// </summary>
public sealed class VisitComplexityTests
{
    private const string Screening = "G0444";
    private const string Exam = "G0102";
    private const string Procedure = "G0339";
    private const string Other = "G0245";
    private const string Separate = "2A";

    private static readonly string Visit = new('9', 5);
    private static readonly string HospitalVisit = new('8', 5);
    private static readonly string Vaccine = new('7', 5);

    private static readonly Dictionary<string, IReadOnlyList<string>> Confirmed = new()
    {
        ["preventive-tobacco"] = [new string('7', 4) + "1"],
        ["same-day-visit-codes"] = [Visit],
        ["same-day-visit-modifier"] = [Separate],
        ["separate-payment"] = [Separate],
        ["visit-complexity-codes"] = [Visit],
        ["visit-complexity-services"] = [Vaccine],
    };

    private static readonly Snapshot World = new Snapshot
    {
        Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease(
            [
                .. new[] { Visit, HospitalVisit, Vaccine, Screening, Exam, Other }.Select(c => (c, "", Rate("XXX", "0", 2, 1.5m, 0.1m))),
                (Procedure, "", Rate("000", "2", 2, 1.7m, 0.1m)),
            ],
            [],
            []), Always)),
        Codes = Dataset("hcpcs", Release(new CodeSet(
            [.. new[] { Visit, HospitalVisit, Vaccine, Screening, Exam, Other, Procedure }.Select(c => Code(c, pricing: "11"))],
            [Code("B1", added: "2027-01-01"), Code("B2", added: "2027-01-01")]))),
        Policy = new Policy([.. Policy().Parameters, .. Engine.Policy.BuiltIn.Parameters.Where(p => p.Name.StartsWith("pfs-", StringComparison.Ordinal) || p.Name == "preventive-coinsurance")]),
        PaymentModifiers = Confirmed,
    }.WithEmptyEdits();

    // 108.00 x 1.16 = 125.28 and x 1.32 = 142.56; the patient's 20 percent rises with it.
    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.visit-complexity")]
    [InlineData("B1", "125.28", "25.06")]
    [InlineData("B2", "142.56", "28.51")]
    public void Each_modifier_raises_the_visits_payment_by_its_share(string modifier, string allowed, string patient)
    {
        var estimate = Priced(World, Of(Visit, "1", modifier)).Estimate();
        Assert.Equal(allowed, estimate.Amounts[AmountKind.Allowed].Show());
        Assert.Equal("108.00", estimate.Amounts[AmountKind.FeeSchedule].Show());
        Assert.Contains(estimate.Trace, s => s.Rule == "physician-fee-schedule.visit-complexity");
        Assert.Contains(estimate.Checks, c => c.Rule == "physician-fee-schedule.visit-complexity" && c.Status == CheckStatus.Checked);
        Assert.Contains(estimate.Checks, c => c.Rule == "physician-fee-schedule.modifiers" && c.Status == CheckStatus.Checked);

        // Only B2 rests on something the claim does not say: that the practitioner takes part in such an organization.
        Assert.Equal(modifier == "B2", estimate.Facts.Labels.Any(l => l.Code == ReasonCodes.Assumes && l.ToString().Contains("Accountable Care Organization", StringComparison.Ordinal)));
        Assert.Equal(patient, Shared(modifier));
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.visit-complexity")]
    public void The_increase_comes_before_the_practitioners_share_and_participation()
    {
        // 125.28 x 0.85 = 106.488, 106.49; and 125.28 x 0.95 = 119.016, 119.02.
        Assert.Equal("106.49", Allowed(World, Of(Visit, "1", "B1") with { ProviderType = ProviderType.NursePractitioner })[0]);
        Assert.Equal("119.02", Allowed(World, Of(Visit, "1", "B1") with { Participation = Participation.NonParticipating })[0]);
    }

    // The final rule keeps G2211's limit: nothing more for a visit billed as separate, except beside a preventive service
    // or a vaccine (91 FR 71104; Transmittal R13753CP, chapter 12, 30.6.19).
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.visit-complexity")]
    public void A_visit_billed_as_separate_has_the_increase_only_beside_a_preventive_service()
    {
        var marked = Of(Visit, "1", "B1", Separate);
        var alone = Priced(World, marked).Estimate();
        Assert.Equal("108.00", alone.Amounts[AmountKind.Allowed].Show());
        Assert.Contains(ReasonCodes.VisitComplexityNotPaid, alone.Facts.Labels.Codes());

        // A built-in preventive service, one the patient shares the cost of, and one read from CMS's attachment.
        foreach (var kept in new[] { Screening, Exam, Vaccine })
        {
            var beside = Priced(World, marked, Of(kept, "2")).Estimate();
            Assert.Equal("125.28", beside.Amounts[AmountKind.Allowed].Show());
            Assert.DoesNotContain(ReasonCodes.VisitComplexityNotPaid, beside.Facts.Labels.Codes());
        }

        // Not one of another day, of another practitioner, or that CMS does not list.
        Assert.Equal("108.00", Allowed(World, marked, Of(Screening, "2") with { DateOfService = On("2027-01-16") })[0]);
        Assert.Equal("108.00", Allowed(World, marked, Of(Screening, "2") with { ProviderType = ProviderType.NursePractitioner })[0]);
        Assert.Equal("108.00", Allowed(World, marked, Of(Other, "2"))[0]);

        // One held out of pricing was still given that day.
        Assert.Equal("125.28", Priced(World, [new HeldLine("2", Screening, [], On("2027-01-15"))], marked).Estimate().Amounts[AmountKind.Allowed].Show());
    }

    // The visit ranks by its fee schedule amount (R14071OTN, 1.1): 108.00 below the procedure's 114.00, though 125.28 is
    // above it. So the visit pays 108.00 x 0.8 = 86.40, x 1.16 = 100.22, and the procedure in full.
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.visit-complexity")]
    [Trait("Rule", "physician-fee-schedule.same-day-reduction")]
    public void The_increase_does_not_change_the_visits_place_among_the_days_procedures() =>
        Assert.Equal(["100.22", "114.00"], Allowed(World, Of(Visit, "1", "B1", Separate), Of(Procedure, "2"), Of(Screening, "3"))[..2]);

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "physician-fee-schedule.visit-complexity")]
    public void Only_a_confirmed_visit_takes_one_of_the_modifiers()
    {
        Assert.Equal([ReasonCodes.InputInvalid], Fee(World, Of(HospitalVisit, "1", "B1")));
        Assert.Equal([ReasonCodes.InputInvalid], Fee(World, Of(Other, "1", "B2")));
        Assert.Equal([ReasonCodes.InputInvalid], Fee(World, Of(Visit, "1", "B1", "B2")));

        // Before the visits are confirmed, a Level I code may be one and a Level II code is none.
        var unread = World with { PaymentModifiers = Confirmed.Where(c => c.Key != "visit-complexity-codes").ToDictionary() };
        Assert.Equal([ReasonCodes.ModifierRuleUnconfirmed], Fee(unread, Of(Visit, "1", "B1")));
        Assert.Equal([ReasonCodes.InputInvalid], Fee(unread, Of(Other, "1", "B1")));

        // Before the services are, a Level I one beside a separate visit may keep the increase; a preventive one does.
        var services = World with { PaymentModifiers = Confirmed.Where(c => c.Key != "visit-complexity-services").ToDictionary() };
        Assert.Equal(ReasonCodes.ModifierRuleUnconfirmed, Allowed(services, Of(Visit, "1", "B1", Separate), Of(HospitalVisit, "2"))[0]);
        Assert.Equal("125.28", Allowed(services, Of(Visit, "1", "B1", Separate), Of(HospitalVisit, "2"), Of(Screening, "3"))[0]);
        Assert.Equal("125.28", Allowed(services, Of(Visit, "1", "B1"), Of(HospitalVisit, "2"))[0]);

        // Before the modifier of a separate visit is, one paid apart from the global package may be it.
        var separate = World with { PaymentModifiers = Confirmed.Where(c => c.Key != "same-day-visit-modifier").ToDictionary() };
        Assert.Equal(ReasonCodes.ModifierRuleUnconfirmed, Allowed(separate, Of(Visit, "1", "B1", Separate))[0]);
    }

    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.visit-complexity")]
    public void Neither_modifier_is_valid_before_2027() =>
        Assert.Equal(ReasonCodes.ModifierNotYet, Assert.Single(Price(Request(Of(Visit, "1", "B1") with { DateOfService = On("2026-12-31") }), World, new PhysicianSystem()).Requested!.Lines).Unavailable?.Code);

    // Claims Processing Manual, chapter 12, 30.6.19: from 2025 the add-on code beside a visit billed as separate is paid
    // only on a day with a preventive service or a vaccine, and before 2025 not at all. Its synthetic rate is the visit's.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.add-on-edits")]
    [Trait("Rule", "physician-fee-schedule.visit-complexity")]
    public void Before_2027_the_add_on_code_is_denied_beside_a_visit_billed_as_separate()
    {
        const string addOn = "G2211";
        var physician = World.Physician.On(On("2026-11-17"))!.Data;
        var world = World with
        {
            Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease(
                [.. new[] { Visit, Screening, Exam, Vaccine, Other, addOn }.Select(c => (c, "", physician.Find(Visit, "")!))], [], []), Always)),
            Codes = Dataset("hcpcs", Release(new CodeSet([.. new[] { Visit, Screening, Exam, Vaccine, Other, addOn }.Select(c => Code(c, pricing: "11"))], []))),
            AddOnEdits = Dataset("ncci-add-on", Release(AddOns((addOn, 1, Visit)))),
        };

        // Beside the plain visit it is paid, and so with another visit that is not separate.
        Assert.Equal("108.00", Of2026(addOn, "2026-11-17", On2026(Visit, "2")));
        Assert.Equal("108.00", Of2026(addOn, "2026-11-17", On2026(Visit, "2", Separate), On2026(Visit, "3")));

        // Beside the separate one it is denied, whatever else CMS does not list, or a listed service on another day.
        Assert.Equal("0.00", Of2026(addOn, "2026-11-17", On2026(Visit, "2", Separate)));
        Assert.Equal("0.00", Of2026(addOn, "2026-11-17", On2026(Visit, "2", Separate), On2026(Other, "3")));
        Assert.Equal("0.00", Of2026(addOn, "2026-11-17", On2026(Visit, "2", Separate), On2026(Screening, "3") with { DateOfService = On("2026-11-18") }));
        foreach (var kept in new[] { Screening, Exam, Vaccine })
        {
            Assert.Equal("108.00", Of2026(addOn, "2026-11-17", On2026(Visit, "2", Separate), On2026(kept, "3")));
        }

        var denied = Encounter2026("2026-11-17", world, On2026(addOn, "1"), On2026(Visit, "2", Separate)).Estimate("1");
        var reason = Assert.Single(denied.Attention, a => a.Reason.Code == ReasonCodes.VisitComplexityAddOnNotPaid).Reason;
        Assert.Equal($"Medicare does not pay {addOn} with a visit billed with modifier {Separate} (line 2), unless the same practitioner also gave a vaccine or a preventive service that day. If there was one, add its line.", reason.Text);
        Assert.Equal("0.00", denied.Amounts[AmountKind.PatientResponsibility].Show());

        // Before an Admin confirmed the services, a Level I one may keep it: no amount is denied, and the check is open.
        var unread = world with { PaymentModifiers = Confirmed.Where(c => c.Key != "visit-complexity-services").ToDictionary() };
        var open = Encounter2026("2026-11-17", unread, On2026(addOn, "1"), On2026(Visit, "2", Separate), On2026(Vaccine, "3")).Estimate("1");
        Assert.Equal("108.00", open.Amounts[AmountKind.Allowed].Show());
        Assert.Equal(CheckStatus.PartiallyChecked, Assert.Single(open.Checks, c => c.Rule == "common.add-on-edits").Status);

        LineRequest On2026(string code, string id, params string[] modifiers) => Of(code, id, modifiers) with { DateOfService = On("2026-11-17") };
        string Of2026(string code, string day, params LineRequest[] others) => Encounter2026(day, world, [On2026(code, "1"), .. others]).Estimate("1").Amounts[AmountKind.Allowed].Show();
        static Encounter Encounter2026(string day, Snapshot data, params LineRequest[] lines) =>
            Assert.IsType<Encounter>(Price(Request(lines).With(DeductibleStatus.Met, year: On(day).Year), data, new PhysicianSystem()).Requested);
    }

    // The final rule deletes G2211 for 2027 (91 FR 71098 and 71103), whether or not the code file still has it.
    [Fact]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.visit-complexity")]
    public void From_2027_the_add_on_code_says_to_put_the_modifier_on_the_visit()
    {
        Assert.Equal(ReasonCodes.VisitComplexityReplaced, Unavailable("2027-01-01"));
        Assert.Equal(ReasonCodes.CodeUnknown, Unavailable("2026-12-31"));

        static string? Unavailable(string day) => Assert.Single(Price(Request(Of("G2211") with { DateOfService = On(day) }), World, new PhysicianSystem()).Requested!.Lines).Unavailable?.Code;
    }

    private static LineRequest Of(string code, string id = "1", params string[] modifiers) =>
        Line(id, code, On("2027-01-15"), modifiers: modifiers) with { Setting = PhysicianSystem.NonFacility, Qualifying = false };

    private static Encounter Priced(Snapshot world, params LineRequest[] lines) => Priced(world, [], lines);

    private static Encounter Priced(Snapshot world, HeldLine[] held, params LineRequest[] lines) =>
        Assert.IsType<Encounter>(Price(Request(lines).With(DeductibleStatus.Met, year: 2027) with { HeldOut = held }, world, new PhysicianSystem()).Requested);

    private static string[] Allowed(Snapshot world, params LineRequest[] lines) => [.. Priced(world, lines).Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show())];

    private static string[] Fee(Snapshot world, params LineRequest[] lines) => [.. Priced(world, lines).Lines.Select(l => l.Estimates[0].Amounts[AmountKind.FeeSchedule].Show())];

    // With every preventive list confirmed, the visit is none of those services and the patient's share is known.
    private static string Shared(string modifier)
    {
        string[] lists = ["preventive-aortic-aneurysm", "preventive-bone-mass", "preventive-bone-strength", "preventive-colorectal", "preventive-lung-cancer", "preventive-mammography", "preventive-nutrition-therapy", "preventive-tobacco"];
        var confirmed = new Dictionary<string, IReadOnlyList<string>>(Confirmed);
        foreach (var (list, index) in lists.Select((l, i) => (l, i)))
        {
            confirmed[list] = [(70000 + index).ToString("D5", CultureInfo.InvariantCulture)];
        }

        return Priced(World with { PaymentModifiers = confirmed }, Of(Visit, "1", modifier)).Estimate().Amounts[AmountKind.PatientResponsibility].Show();
    }

    private static PhysicianRate Rate(string global, string multiple, decimal work, decimal practice, decimal malpractice) => new()
    {
        Status = "A",
        Work = work,
        PeNonfacility = practice,
        NonfacilityNa = false,
        PeFacility = practice,
        FacilityNa = false,
        Malpractice = malpractice,
        Pctc = "0",
        GlobalDays = global,
        Shares = null,
        MultipleProcedure = multiple,
        Bilateral = "0",
        Assistant = "0",
        CoSurgeons = "0",
        Team = "0",
        EndoscopyBase = null,
        ImagingFamily = "99",
        ConversionFactor = 30,
        Opps = new OppsValues(0, 0, 0),
        Row = Row("rate_pfs", 1),
    };
}
