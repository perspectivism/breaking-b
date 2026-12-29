using System.Globalization;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// Preventive services without a deductible or coinsurance (42 CFR 410.152(l) and 410.160(b)). The codes of the built-in
/// list are real; their rates, the deductible of $100, the 20 percent and the 2 percent of sequestration are synthetic.
/// Every rate is 108.00: (work 2 + practice expense 1.5 + malpractice 0.1) x 30. Medicare's Level I codes are made up
/// at run time.
/// </summary>
public sealed class PreventiveServiceTests
{
    private const string Wellness = "G0438";
    private const string Training = "G0108";
    private const string Polypectomy = "G0339";
    private const string Sedation = "G0500";

    private static readonly string Mammogram = new('9', 5);
    private static readonly string OfficeVisit = new('8', 5);
    private static readonly string Surgery = new('6', 5);

    private static readonly string[] Roles =
    [
        "preventive-aortic-aneurysm", "preventive-bone-mass", "preventive-bone-strength", "preventive-colorectal", "preventive-lung-cancer",
        "preventive-mammography", "preventive-nutrition-therapy", "preventive-tobacco",
    ];

    // Each role confirmed, with a made-up code of its own.
    private static readonly Dictionary<string, IReadOnlyList<string>> Confirmed =
        Roles.Select((r, i) => (r, Code: (70000 + i).ToString("D5", CultureInfo.InvariantCulture))).ToDictionary(p => p.r, p => (IReadOnlyList<string>)[p.r == "preventive-mammography" ? Mammogram : p.Code]);

    private static readonly Snapshot World = new Snapshot
    {
        Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease(
            [.. new[] { Wellness, Training, Sedation, Mammogram, OfficeVisit }.Select(c => (c, "", Rate("XXX"))), (Polypectomy, "", Rate("000"))], [], []), Always)),
        Codes = Dataset("hcpcs", Release(new CodeSet([.. new[] { Wellness, Training, Polypectomy, Sedation, Mammogram, OfficeVisit }.Select(c => Code(c, pricing: "11"))], [Code("PT")]))),
        Policy = new Policy(
        [
            .. Policy().Parameters,
            .. Engine.Policy.BuiltIn.Parameters.Where(p => p.Name is "preventive-coinsurance" or "screening-became-diagnostic" || p.Name.StartsWith("pfs-", StringComparison.Ordinal)),
        ]),
    }.WithEmptyEdits();

    private static Snapshot Claims => With(World) with { PaymentModifiers = new Dictionary<string, IReadOnlyList<string>>(Confirmed) { ["screening-support"] = [new string('9', 4) + "1"] } };

    // Medicare pays 108.00 x 0.98 = 105.84, and the next line still has the whole deductible to meet: 100 + 8 x 0.2.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "common.preventive-services")]
    public void A_listed_service_has_no_deductible_or_coinsurance_and_leaves_the_deductible_alone()
    {
        var encounter = Encounter(World, DeductibleStatus.NotMet, Of(Wellness), Of(Training, "2"));
        var wellness = encounter.Estimate("1");
        Assert.Equal(["108.00", "108.00", "105.84", "0.00"], wellness.Show());
        Assert.Contains(ReasonCodes.PreventiveService, wellness.Facts.Labels.Codes());
        Assert.Contains(ReasonCodes.NoCostSharing, wellness.Facts.Labels.Codes());
        Assert.Contains(wellness.Checks, c => c.Rule == "common.preventive-services" && c.Status == CheckStatus.Checked);
        var none = Assert.Single(wellness.Trace.SelectMany(s => s.Inputs), v => v.Name == "Coinsurance for a preventive service");
        Assert.Equal("preventive-coinsurance", Assert.IsType<PolicySource>(none.Source).Parameter.Name);

        Assert.Equal("101.60", encounter.Estimate("2").Show()[3]);
        Assert.DoesNotContain(encounter.Estimate("2").Facts.Labels.Codes(), c => c is ReasonCodes.PreventiveService or ReasonCodes.NoCostSharing);
    }

    [Fact]
    [Trait("Req", "ENG-06")]
    [Trait("Rule", "common.preventive-services")]
    public void The_deductible_is_asked_for_only_where_it_applies()
    {
        Assert.DoesNotContain(new PricingEngine([new PhysicianSystem()]).Inputs(Of(Wellness), World).Inputs, i => i.Input == "deductible");
        Assert.Contains(new PricingEngine([new PhysicianSystem()]).Inputs(Of(Training), World).Inputs, i => i.Input == "deductible");
    }

    // CMS's pages state a deductible and coinsurance for these (MLN006559, October 2026): the digital rectal exam,
    // self-management training, glaucoma screening, the electrocardiograms of the first visit, and the risk assessment.
    [Theory]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "common.preventive-services")]
    [InlineData("G0102")]
    [InlineData("G0108")]
    [InlineData("G0109")]
    [InlineData("G0117")]
    [InlineData("G0118")]
    [InlineData("G0136")]
    [InlineData("G0403")]
    [InlineData("G0404")]
    [InlineData("G0405")]
    public void Screenings_with_cost_sharing_are_not_listed(string code) =>
        Assert.True(new PhysicianSystem().CostShare(new LineContext(Of(code), new DateBasis(Of(code).DateOfService, false), World)) is { Deductible: true, Unknown: null, Coinsurance.Value: 0.2m });

    // ADR 0052: a Level I code could be one of those CMS lists until every list is confirmed and none has it.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Req", "CPT-07")]
    [Trait("Rule", "common.preventive-services")]
    public void A_Level_I_code_has_a_split_only_once_every_list_is_confirmed()
    {
        Assert.Equal(["108.00", "108.00", "105.84", "0.00"], Met(Mammogram, Confirmed).Show());
        Assert.Equal(["108.00", "108.00", "84.67", "21.60"], Met(OfficeVisit, Confirmed).Show());

        // Found in a confirmed list, the others do not matter.
        Assert.Equal("0.00", Met(Mammogram, new() { ["preventive-mammography"] = [Mammogram] }).Show()[3]);
        foreach (var role in Roles)
        {
            var missing = Confirmed.Where(c => c.Key != role).ToDictionary();
            Unconfirmed(Met(OfficeVisit, missing));
            Unconfirmed(Met(OfficeVisit, new(missing) { [role] = [] }));
        }

        static void Unconfirmed(LineEstimate estimate)
        {
            Assert.Equal(["108.00", "108.00", "preventive_codes_unconfirmed", "preventive_codes_unconfirmed"], estimate.Show());
            Assert.Contains(estimate.Checks, c => c.Rule == "common.preventive-services" && c.Status == CheckStatus.Skipped);
        }
    }

    // The fee stays, and the line may have drawn on the deductible or not, so a later line that this changes is unknown too.
    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Rule", "common.preventive-services")]
    public void An_unconfirmed_code_leaves_a_later_lines_deductible_unknown()
    {
        var encounter = Encounter(World, DeductibleStatus.NotMet, Of(OfficeVisit), Of(Training, "2"));
        Assert.Equal(ReasonCodes.DeductibleNotTheSame, encounter.Estimate("2").Show()[3]);
        Assert.Equal("21.60", Encounter(World, DeductibleStatus.Met, Of(OfficeVisit), Of(Training, "2")).Estimate("2").Show()[3]);
    }

    // 42 CFR 410.152(l)(5)(i): Medicare pays 85 percent in 2026, 90 percent from 2027 and all of it from 2030, without
    // the deductible (410.160(b)(8)). 108 x 0.15 = 16.20 and 108 x 0.1 = 10.80.
    [Theory]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "common.preventive-services")]
    [InlineData("2026-12-31", "16.20")]
    [InlineData("2027-01-01", "10.80")]
    public void A_procedure_a_screening_became_has_a_lower_coinsurance_and_no_deductible(string day, string patient)
    {
        var encounter = Encounter(World, DeductibleStatus.NotMet, Of(Polypectomy, modifiers: "PT") with { DateOfService = On(day) });
        Assert.Equal(patient, encounter.Estimate("1").Show()[3]);
        Assert.Contains(ReasonCodes.PreventiveBecameDiagnostic, encounter.Estimate("1").Facts.Labels.Codes());
        Assert.Contains(encounter.Estimate("1").Checks, c => c.Rule == "physician-fee-schedule.modifiers" && c.Status == CheckStatus.Checked);
    }

    // 42 CFR 410.152(l)(5)(i)(B) to (D): each step of the reduction, from the built-in policy values.
    [Theory]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "common.preventive-services")]
    [InlineData("2026-12-31", "0.15")]
    [InlineData("2027-01-01", "0.1")]
    [InlineData("2029-12-31", "0.1")]
    [InlineData("2030-01-01", "0")]
    public void The_lower_coinsurance_steps_down_to_none_in_2030(string day, string rate) =>
        Assert.Equal(decimal.Parse(rate, CultureInfo.InvariantCulture), Engine.Policy.BuiltIn.Find("screening-became-diagnostic", On(day))!.Value);

    // Transmittal 11772: with PT on a line it lists, every service it lists that was performed that day and is on the claim has no
    // deductible and the lower coinsurance: the sedation G0500, and surgery, Level I codes that start with 1 to 6. 108 x 0.15
    // = 16.20. Another service keeps the standard one, and the whole deductible: 100 + 8 x 0.2. So does another day's.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "common.preventive-services")]
    public void The_modifier_on_a_listed_service_lowers_the_coinsurance_of_every_listed_service_of_the_day()
    {
        LineRequest[] lines = [Of(Surgery, "1", "PT"), Of(Sedation, "2"), Of(Surgery, "3"), Of(Training, "4"), Of(OfficeVisit, "5"), Of(Surgery, "6") with { DateOfService = Of(Surgery).DateOfService.AddDays(1) }];
        var encounter = Encounter(Claims, DeductibleStatus.NotMet, lines);
        Assert.Equal(["16.20", "16.20", "16.20", "101.60", "21.60", "21.60"], lines.Select(l => encounter.Estimate(l.Id).Show()[3]));
        Assert.Equal(["108.00", "108.00", "89.96", "16.20"], Encounter(World, DeductibleStatus.NotMet, Of(Sedation, modifiers: "PT")).Estimate("1").Show());

        // An assistant's claim is another one.
        Assert.Equal("21.60", Beside(Of(Surgery, "2", "PT", "AS")));
    }

    // The transmittal: "at least one of the listed codes" has the modifier. On a Level II procedure, it covers that line alone.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "common.preventive-services")]
    public void The_modifier_on_a_service_CMS_does_not_list_covers_no_other()
    {
        Assert.Equal("21.60", Beside(Of(Training, "2", "PT")));
        Assert.Equal("21.60", Beside(Of(Polypectomy, "2", "PT")));
        Assert.Equal("16.20", Encounter(Claims, DeductibleStatus.Met, Of(Polypectomy, modifiers: "PT")).Estimate("1").Show()[3]);

        // What it means on a service that is neither listed nor a procedure is not settled.
        Assert.Equal(["preventive_support_unsettled", "preventive_support_unsettled"], Encounter(World, DeductibleStatus.NotMet, Of(Training, modifiers: "PT")).Estimate("1").Show()[2..]);
    }

    // A line of the claim held out of pricing is on it; one whose date could not be read may be of that day.
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Rule", "common.preventive-services")]
    public void A_held_line_with_the_modifier_counts_on_its_date()
    {
        var day = Of(Surgery).DateOfService;
        Assert.Equal("16.20", Held(Surgery, day));
        Assert.Equal("21.60", Held(Surgery, day.AddDays(1)));
        Assert.Equal("21.60", Held(Training, null));
        Assert.Equal(ReasonCodes.LinkedLineUnavailable, Held(Surgery, null));

        static string Held(string code, DateOnly? on) =>
            Price(Request(Of(Surgery)).With(DeductibleStatus.Met) with { HeldOut = [new HeldLine("2", code, ["PT"], on)] }, Claims, new PhysicianSystem()).Requested.Estimate().Show()[3];
    }

    // The transmittal lists one anesthesia and one other sedation code by number, which only an Admin's confirmation brings
    // in. Until then a code with the shape of either may be one; after, a visit is not.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Req", "CPT-07")]
    [Trait("Rule", "common.preventive-services")]
    public void Anesthesia_and_sedation_are_covered_once_their_codes_are_confirmed()
    {
        var (sedation, visit) = (new string('9', 4) + "1", new string('9', 4) + "2");
        var unread = With(World, sedation, visit);
        var confirmed = unread with { PaymentModifiers = new Dictionary<string, IReadOnlyList<string>>(Confirmed) { ["screening-support"] = [sedation] } };

        Assert.Equal(["16.20", "21.60"], Shares(confirmed, Of(Surgery, "3", "PT")));
        Assert.Equal([ReasonCodes.PreventiveSupportUnconfirmed, ReasonCodes.PreventiveSupportUnconfirmed], Shares(unread, Of(Surgery, "3", "PT")));
        Assert.Equal(["21.60", "21.60"], Shares(unread));

        // On the line itself.
        Assert.Equal("16.20", Own(confirmed, sedation));
        Assert.Equal(ReasonCodes.PreventiveSupportUnsettled, Own(confirmed, visit));
        Assert.Equal(ReasonCodes.PreventiveSupportUnconfirmed, Own(unread, visit));

        // As the only line with the modifier, it covers the procedure once it is known to be listed.
        Assert.Equal("16.20", Encounter(confirmed, DeductibleStatus.Met, Of(Surgery), Of(sedation, "2", "PT")).Estimate("1").Show()[3]);
        Assert.Equal("21.60", Encounter(confirmed, DeductibleStatus.Met, Of(Surgery), Of(visit, "2", "PT")).Estimate("1").Show()[3]);
        Assert.Equal(ReasonCodes.PreventiveSupportUnconfirmed, Encounter(unread, DeductibleStatus.Met, Of(Surgery), Of(visit, "2", "PT")).Estimate("1").Show()[3]);

        static string Own(Snapshot data, string code) => Encounter(data, DeductibleStatus.Met, Of(code, modifiers: "PT")).Estimate("1").Show()[3];

        string[] Shares(Snapshot data, params LineRequest[] others)
        {
            var encounter = Encounter(data, DeductibleStatus.Met, [Of(sedation), Of(visit, "2"), .. others]);
            return [encounter.Estimate("1").Show()[3], encounter.Estimate("2").Show()[3]];
        }
    }

    // CMS's list was read for 2026 on; before, a listed service's cost sharing is not claimed either way.
    [Fact]
    [Trait("Req", "ENG-12")]
    [Trait("Rule", "common.preventive-services")]
    public void Before_the_list_begins_the_split_is_unknown()
    {
        var earlier = Encounter(World, DeductibleStatus.Met, Of(Wellness) with { DateOfService = On("2025-12-31") }).Estimate("1");
        Assert.Equal(["108.00", "108.00", ReasonCodes.NoDataForDate, ReasonCodes.NoDataForDate], earlier.Show());
    }

    // A provider who does not accept assignment may bill 115 percent of 95 percent of the fee, 102.60 x 1.15 = 117.99.
    // Medicare pays all of the 102.60 less 2 percent, 100.55, and the patient owes up to 117.99 - 100.55 = 17.44, without
    // the 20.52 of coinsurance another service would add.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Req", "PS-07")]
    [Trait("Rule", "common.preventive-services")]
    public void Not_assigned_the_patient_owes_no_coinsurance_within_the_limiting_charge()
    {
        var estimate = Encounter(World, DeductibleStatus.NotMet, Of(Wellness) with { Participation = Participation.NonAssigned }).Estimate("1");
        Assert.Equal(["102.60", "100.55", "17.44"], estimate.Show()[1..]);
        Assert.Contains(ReasonCodes.NoCostSharingUnassigned, estimate.Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.NoCostSharing, estimate.Facts.Labels.Codes());
    }

    private static LineRequest Of(string code, string id = "1", params string[] modifiers) =>
        Line(id, code) with { Modifiers = modifiers, Setting = "nonFacility", Qualifying = false, ProviderType = ProviderType.Physician };

    private static Snapshot With(Snapshot data, params string[] codes)
    {
        string[] all = [Training, Sedation, OfficeVisit, Surgery, .. codes];
        return data with
        {
            Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease([.. all.Select(c => (c, "", Rate("XXX"))), (Polypectomy, "", Rate("000"))], [], []), Always)),
            Codes = Dataset("hcpcs", Release(new CodeSet([.. all.Append(Polypectomy).Select(c => Code(c, pricing: "11"))], [Code("AS"), Code("PT")]))),
            PaymentModifiers = Confirmed,
        };
    }

    // What the patient owes for surgery without the modifier, beside another line.
    private static string Beside(LineRequest other) => Encounter(Claims, DeductibleStatus.Met, Of(Surgery), other).Estimate("1").Show()[3];

    private static LineEstimate Met(string code, Dictionary<string, IReadOnlyList<string>> confirmed) =>
        Encounter(World with { PaymentModifiers = confirmed }, DeductibleStatus.Met, Of(code)).Estimate("1");

    private static Encounter Encounter(Snapshot world, DeductibleStatus deductible, params LineRequest[] lines) =>
        Assert.IsType<Encounter>(Price(lines.Select(l => l.DateOfService.Year).Distinct().Aggregate(Request(lines), (r, _) => r.With(deductible)), world, new PhysicianSystem()).Requested);

    private static PhysicianRate Rate(string global) => new()
    {
        Status = "A",
        Work = 2,
        PeNonfacility = 1.5m,
        NonfacilityNa = false,
        PeFacility = 0.5m,
        FacilityNa = false,
        Malpractice = 0.1m,
        Pctc = "0",
        GlobalDays = global,
        Shares = null,
        MultipleProcedure = "0",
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
