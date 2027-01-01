using System.Collections.Frozen;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// Clinicians a critical access hospital bills for under the optional method (PS-01, chapter 4, 250.2). The codes are real
/// HCPCS Level II codes; every relative value, factor and ZIP code is made up, so these test how the rules in
/// docs/payment-systems/critical-access.md are applied. Expected amounts are worked out in the comments.
/// </summary>
public sealed class CriticalAccessTests
{
    private const string Visit = "G0245";
    private const string Test = "G0278";

    // Synthetic: the shape of a Level I modifier, on the row of the interpretation alone.
    private const string Interpretation = "9Z";
    private const string Training = "G0108";
    private const string TechnicalOnly = "G0404";
    private const string GlobalOnly = "G0406";
    private const string LabTest = "G0103";
    private const string Drug = "J0120";
    private const string ClinicVisit = "G0463";

    private static readonly string[] Clinicians = ["AE", "AH", "AJ", "AK", "GF", "SB"];

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet(
            [Code(Visit), Code(Test), Code(TechnicalOnly), Code(Training), Code(GlobalOnly), Code(LabTest), Code(Drug, pricing: "51"), Code(ClinicVisit)],
            [.. new[] { "AS", "GT", "KX", "TC" }.Concat(Clinicians).Select(m => Code(m))]))),
        Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease(
            [
                // At a facility (2 + 0.5 + 0.1) x 30 = 78.00; elsewhere 108.00.
                (Visit, "", PhysicianTests.Rate("A", 2, 1.5m, 0.5m, 0.1m)),
                // The whole test 3 x 30, its interpretation 1 x 30 and the test itself 2 x 30.
                (Test, "", PhysicianTests.Rate("A", 1, 2, 2, 0, pctc: "1")),
                (Test, Interpretation, PhysicianTests.Rate("A", 1, 0, 0, 0, pctc: "1")),
                (Test, "TC", PhysicianTests.Rate("A", 0, 2, 2, 0, pctc: "1")),
                (Training, "", PhysicianTests.Rate("A", 1, 1, 1, 0)),
                (TechnicalOnly, "", PhysicianTests.Rate("A", 0, 1, 1, 0, pctc: "3")),
                (GlobalOnly, "", PhysicianTests.Rate("A", 1, 1, 1, 0, pctc: "4")),
            ],
            [],
            []))),
        Policy = new Policy([.. Policy().Parameters, .. Engine.Policy.BuiltIn.Parameters.Where(p => p.Name.StartsWith("pfs-", StringComparison.Ordinal) || p.Name == Engine.Policy.CriticalAccessShare)]),
    }.WithEmptyEdits();

    // "[(facility-specific MPFS amount) minus (deductible and coinsurance)] times 1.15": 78.00 less 15.60 is 62.40, times
    // 1.15 is 71.76, less 2 percent is 70.32. The patient owes the coinsurance of the fee schedule amount.
    [Fact]
    [Trait("Req", "PS-01")]
    [Trait("Rule", "physician-fee-schedule.critical-access")]
    public void The_hospital_is_paid_115_percent_of_Medicares_share_at_the_facility_rate()
    {
        var estimate = Estimate(Service(Visit));
        Assert.Equal(["78.00", "78.00", "70.32", "15.60"], estimate.Show());
        Assert.Equal(["78.00", "78.00", "61.15", "15.60"], Estimate(Service(Visit) with { Setting = "facility" }).Show());
        Assert.Contains(estimate.Trace, s => s.Rule == "physician-fee-schedule.critical-access" && s.Substituted.Contains("115%", StringComparison.Ordinal));
        Assert.DoesNotContain(ReasonCodes.DefaultAssignment, estimate.Facts.Labels.Codes());
    }

    // Telehealth is paid "at 80 percent of the MPFS amount for the distant site service" (chapter 12, 190.6.1), so 62.40
    // less 2 percent, with nothing added, whoever gives it.
    [Fact]
    [Trait("Req", "PS-01")]
    [Trait("Rule", "physician-fee-schedule.critical-access")]
    public void Telehealth_is_paid_without_the_15_percent()
    {
        var estimate = Estimate(Service(Visit, "GT"));
        Assert.Equal(["78.00", "78.00", "61.15", "15.60"], estimate.Show());
        Assert.Contains(ReasonCodes.CriticalAccessTelehealth, estimate.Facts.Labels.Codes());
        Assert.Equal(CheckStatus.Checked, estimate.Checks.Single(c => c.Rule == "physician-fee-schedule.modifiers").Status);
        Assert.Equal("66.30", Estimate(Service(Visit, "GF", "GT")).Show()[1]);
        Assert.DoesNotContain(ReasonCodes.CriticalAccessTelehealth, Estimate(Service(Visit, "GT") with { Setting = "facility" }).Facts.Labels.Codes());
    }

    // The modifiers of 250.2 and 250.14: the practitioner's share of the fee schedule amount comes first. AK is 95 percent.
    [Theory]
    [Trait("Req", "PS-01")]
    [Trait("Rule", "physician-fee-schedule.critical-access")]
    [InlineData("", "78.00")]
    [InlineData("AE", "66.30")]
    [InlineData("AH", "78.00")]
    [InlineData("AJ", "58.50")]
    [InlineData("AK", "74.10")]
    [InlineData("GF", "66.30")]
    [InlineData("SB", "78.00")]
    public void A_modifier_says_who_provided_the_service(string modifier, string allowed)
    {
        var estimate = Estimate(Service(Visit, modifier));
        Assert.Equal(allowed, estimate.Show()[1]);
        Assert.Equal(CheckStatus.Checked, estimate.Checks.Single(c => c.Rule == "physician-fee-schedule.modifiers").Status);
        Assert.Equal(modifier is "" or "AK", estimate.Facts.Labels.Codes().Contains(ReasonCodes.DefaultPractitioner));

        // Elsewhere they say nothing about the amount, and the estimate says no rule here reads them.
        if (modifier.Length > 0)
        {
            var elsewhere = Estimate(Service(Visit, modifier) with { Setting = "facility" });
            Assert.Equal("78.00", elsewhere.Show()[1]);
        }
    }

    // What was entered wins over the modifier, as the modifiers for assistants do.
    [Fact]
    [Trait("Rule", "physician-fee-schedule.practitioner")]
    public void An_entered_practitioner_is_used_instead_of_the_modifier() =>
        Assert.Equal("78.00", Estimate(Service(Visit, "GF") with { ProviderType = ProviderType.Physician }).Show()[1]);

    // Only the clinician's part of a test is paid by the fee schedule; the test itself is the hospital's, paid at cost.
    [Theory]
    [Trait("Req", "PS-01")]
    [Trait("Rule", "physician-fee-schedule.critical-access")]
    [InlineData(Test, "", "30.00")]
    [InlineData(Test, "TC", ReasonCodes.CostBased)]
    [InlineData(TechnicalOnly, "", ReasonCodes.CostBased)]
    [InlineData(GlobalOnly, "", ReasonCodes.CostBased)]
    [InlineData(Training, "", ReasonCodes.CostBased)] // Chapter 18, 120.1.
    public void Only_the_clinicians_part_of_a_test_is_priced(string code, string modifier, string expected) =>
        Assert.Equal(expected, Estimate(Service(code, modifier)).Show()[0]);

    // Tests, drugs and a hospital's own codes are paid at 101 percent of reasonable cost: never a fee schedule amount.
    [Fact]
    [Trait("Req", "PS-01")]
    [Trait("Req", "PS-03")]
    public void What_the_hospital_provides_itself_has_no_amount()
    {
        var data = World with
        {
            Lab = Dataset("clinical-lab", Release(new LabRelease(new Dictionary<(string, string), LabRate> { [(LabTest, "")] = new(On("2026-01-01"), "N", 12.34m, Row("rate_clfs", 1)) }.ToFrozenDictionary()))),
            Ambulance = Dataset("ambulance", Release(new AmbulanceRates([]))),
            Equipment = Dataset("dmepos", Release(new EquipmentRelease(new EquipmentRates(FrozenDictionary<string, FrozenDictionary<string, EquipmentPrices>>.Empty), new EquipmentAreas([], [])))),
        };
        Assert.Equal("12.34", Estimate(Service(LabTest) with { Setting = "facility" }, data).Show()[0]);
        var test = Estimate(Service(LabTest), data).Amounts[AmountKind.FeeSchedule].Reason!;

        // Two lines of a test are over the practitioner's limit of 1, and within the hospital's, which is the one that applies.
        var limited = data.WithEdits(practitioner: Limits(false, (LabTest, 1, 2))).WithHospitalEdits(limits: Limits(false, (LabTest, 5, 2)));
        var tests = PricingEngine.Standard.Price(Request(Service(LabTest) with { Id = "1" }, Service(LabTest) with { Id = "2" }), limited).Requested!.Lines;
        Assert.All(tests, l => Assert.Equal(ReasonCodes.NoEditMatched, Assert.Single(l.Estimates.Single().Checks, c => c.Rule == "common.mue").Findings.Single().Reason.Code));
        Assert.Equal((ReasonCodes.CostBased, "Medicare pays a critical access hospital 101 percent of its reasonable cost for its outpatients' laboratory tests, and publishes no amount."), (test.Code, test.Text));

        // The hospital list says which services are a hospital's: a clinic visit (V) or a packaged one (N), not one it
        // sends to another fee schedule (A) or does not take (B), nor a code it lacks.
        string? Unlisted(string? indicator) => PricingEngine.Standard.Price(Request(Service(ClinicVisit)), data with
        {
            Opps = Dataset("opps", Release(new OppsRelease((indicator is null ? [] : new Dictionary<string, OppsRate> { [ClinicVisit] = new(indicator, null, null, null, null, null, Row("rate_opps", 2)) }).ToFrozenDictionary()))),
        }).Requested.Line().Unavailable?.Code;
        Assert.Equal([ReasonCodes.CostBased, ReasonCodes.CostBased], [Unlisted("V"), Unlisted("N")]);
        Assert.Equal([ReasonCodes.NoPaymentSystem, ReasonCodes.FacilityListOnly, ReasonCodes.NoPaymentSystem], [Unlisted("A"), Unlisted("B"), Unlisted(null)]);
    }

    // HCPCS pricing indicators 45 and 46 leave equipment, braces and supplies to the contractor; 13 and 57 any service, whose
    // section then tells: E is durable medical equipment.
    [Theory]
    [Trait("Req", "PS-01")]
    [InlineData(A, "45", true)]
    [InlineData(A, "46", true)]
    [InlineData(A, "13", false)]
    [InlineData(A, "57", false)]
    [InlineData("E-TEST-0001", "57", true)]
    public void Equipment_the_contractor_prices_is_told_from_other_services(string code, string pricing, bool equipment) =>
        Assert.Equal(equipment, PricingEngine.Standard.Inputs(Line("1", code) with { Setting = "criticalAccessHospital" }, Data(entries: Code(code, pricing: pricing))).MayBeEquipment);

    [Fact]
    [Trait("Req", "ADJ-08")]
    [Trait("Rule", "physician-fee-schedule.participation")]
    public void Its_claims_are_always_assigned() =>
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Service(Visit) with { Participation = Participation.NonAssigned }).Show()[0]);

    // Its claims are held to the hospital outpatient limits, not the practitioner ones.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    public void The_hospital_unit_limits_apply()
    {
        var data = World.WithEdits(practitioner: Limits(false, (Visit, 9, 2))).WithHospitalEdits(limits: Limits(false, (Visit, 1, 2)));
        Assert.Contains(ReasonCodes.MueDayDenied, Estimate(Service(Visit) with { Units = 2 }, data).Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.MueDayDenied, Estimate(Service(Visit) with { Units = 2, Setting = "facility" }, data).Facts.Labels.Codes());
    }

    // One claim, so the units of one clinician's lines with a code add up, and its code pairs meet. Another practitioner's
    // service, and the hospital's own part of a test, which Medicare pays at cost, are not the same service twice.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    [Trait("Rule", "common.ptp-edits")]
    public void A_claims_lines_are_seen_together()
    {
        var limited = World.WithHospitalEdits(limits: Limits(false, (Visit, 1, 2), (Test, 1, 2)));
        string[] Allowed(Snapshot data, params LineRequest[] lines)
        {
            var result = PricingEngine.Standard.Price(Request([.. lines.Select((l, i) => l with { Id = $"{i + 1}" })]).With(DeductibleStatus.Met), data);
            Invariants.Hold(result);
            return [.. result.Requested!.Lines.Select(l => l.Unavailable?.Code ?? l.Estimates.Single().Show()[1])];
        }

        Assert.Equal(["0.00", "0.00"], Allowed(limited, Service(Visit), Service(Visit)));
        Assert.Equal(["78.00", "66.30"], Allowed(limited, Service(Visit), Service(Visit, "GF")));
        Assert.Equal(["30.00", ReasonCodes.CostBased], Allowed(limited, Service(Test, Interpretation), Service(Test, "TC")));
        Assert.Equal(["78.00", "78.00"], Allowed(limited, Service(Visit) with { Ccn = "151300" }, Service(Visit) with { Ccn = "151301" }));
        Assert.Equal(["78.00", "0.00"], Allowed(World.WithHospitalEdits(pairs: Pairs(edits: (Visit, Test, '0'))), Service(Visit), Service(Test)));

        // What the hospital is paid its cost for is counted with its own lines only.
        string[] Units(params LineRequest[] lines) =>
            [.. PricingEngine.Standard.Price(Request([.. lines.Select((l, i) => l with { Id = $"{i + 1}" })]).With(DeductibleStatus.Met), limited).Requested!.Lines
                .Select(l => Assert.Single(l.Estimates.Single().Checks, c => c.Rule == "common.mue").Findings.Single().Reason.Code)];
        Assert.Equal([ReasonCodes.NoEditMatched, ReasonCodes.NoEditMatched], Units(Service(Test, "TC"), Service(Test, Interpretation)));
        Assert.Equal([ReasonCodes.MueDayDenied, ReasonCodes.MueDayDenied], Units(Service(Test, "TC"), Service(Test, "TC")));
    }

    // The hospital's own part of a test is paid at cost on any date, so with earlier rates too it is counted with its own
    // lines only: it denies no clinician's service.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Req", "ENG-12")]
    [Trait("Rule", "common.ptp-edits")]
    public void Its_own_services_deny_no_clinicians_line_with_earlier_rates()
    {
        var data = World.WithHospitalEdits(pairs: Pairs(edits: (Test, Visit, '0')));
        var (loaded, earlier) = LastDayAndAfter(PricingEngine.Standard, data, Service(Test, "TC"), Service(Visit) with { Id = "2" });
        Assert.Equal([ReasonCodes.CostBased, "78.00"], loaded);
        Assert.Equal(loaded, earlier);
    }

    [Fact]
    [Trait("Req", "ENG-06")]
    public void The_setting_is_offered_with_the_others()
    {
        var setting = PricingEngine.Standard.Inputs(Service(Visit) with { Setting = null }, World).Inputs.Single(i => i.Input == "setting");
        Assert.Contains(CriticalAccess.Setting, setting.Choices);
    }

    private static LineRequest Service(string code, params string[] modifiers) =>
        Line("1", code) with { Modifiers = [.. modifiers.Where(m => m.Length > 0)], Setting = CriticalAccess.Setting, Qualifying = false };

    private static LineEstimate Estimate(LineRequest line, Snapshot? data = null)
    {
        var result = PricingEngine.Standard.Price(Request(line).With(DeductibleStatus.Met), data ?? World);
        Invariants.Hold(result);
        return result.Requested.Estimate();
    }
}
