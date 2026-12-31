using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// The NCCI edits (ENG-10) and how complete their checks are (EXP-08). The codes, rates and edits are made up, so a
/// pair or limit here says nothing about CMS's tables; what an edit does follows the Medicare NCCI Policy Manual, 2027
/// (introduction; chapter I, section E) and CMS's MUE and add-on code edit pages.
/// </summary>
public sealed class CodingEditTests
{
    // Built here, so no file holds a Level I code (CPT-09).
    private static readonly string LevelOne = new('9', 5);

    private static readonly SyntheticSystem Rates = new((A, 100, Always), (B, 200, Always), (C, 50, Always), (LevelOne, 70, Always)) { Edits = EditSetting.Practitioner };

    private static readonly PairEdits NoPairs = Pairs();

    private static readonly UnitLimits NoLimits = Limits();

    private static readonly AddOnEdits NoAddOns = AddOns();

    private static readonly string[] Families = ["common.ptp-edits", "common.mue", "common.add-on-edits"];

    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "common.ptp-edits")]
    public void Column_two_line_is_denied_when_no_modifier_bypasses_the_edit()
    {
        var data = Edits(Pairs(edits: (A, B, '0')));
        var result = Price(Request(Line("1", A), Line("2", B, charge: 300)).With(DeductibleStatus.Met), data, Rates).Requested;

        // Column one is paid; column two is allowed nothing, and the patient cannot be billed for it.
        Assert.Equal(["100.00", "100.00", "78.40", "20.00"], result.Estimate("1").Show());
        var denied = result.Estimate("2");
        Assert.Equal(["200.00", "0.00", "0.00", "0.00"], denied.Show());

        var check = Assert.Single(denied.Checks, c => c.Rule == "common.ptp-edits");
        Assert.Equal(CheckStatus.Checked, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal(ReasonCodes.PtpDenied, finding.Reason.Code);
        Assert.Equal(
            "Procedure-to-procedure edit: TEST-0002 is not paid with TEST-0001 on line 1, and no modifier bypasses this edit. The patient cannot be billed for it (Synthetic PTP part 1).",
            finding.Reason.Text);
        Assert.Equal(["2", "1"], finding.Lines);
        Assert.Equal(("ncci-ptp-practitioner", 1, "column_two"), (finding.Source!.Dataset, finding.Source.Row.Number, finding.Source.Field));

        // The step that takes it to zero, the label at the top and the charge review all say why.
        var step = Assert.Single(denied.Trace, s => s.Rule == "common.ptp-edits");
        Assert.Equal(0, step.Result.Value);
        Assert.Equal(finding.Source, step.Facts[0].Source);
        Assert.Contains(denied.Attention, a => a.Reason == finding.Reason);
        Assert.Equal((ChargeStatus.NotCompared, ReasonCodes.PtpDenied), (denied.Facts.ChargeReview.Status, denied.Facts.ChargeReview.Reason.Code));
        Assert.Equal(ReasonCodes.NoEditMatched, Assert.Single(Assert.Single(result.Estimate("1").Checks, c => c.Rule == "common.ptp-edits").Findings).Reason.Code);
    }

    // Claims Processing Manual, chapter 23, 20.9.1, part 1.A: an associated modifier on either code bypasses an edit that
    // allows one; the same anatomic modifier on both does not, unless one of them has another associated modifier too.
    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    [InlineData(new string[0], new string[0], ReasonCodes.PtpDeniedWithoutModifier, "0.00")]
    [InlineData(new string[0], new[] { "XU" }, ReasonCodes.PtpBypassed, "200.00")]
    [InlineData(new string[0], new[] { "LT" }, ReasonCodes.PtpBypassed, "200.00")]
    [InlineData(new[] { "XU" }, new string[0], ReasonCodes.PtpBypassed, "200.00")]
    [InlineData(new[] { "LT" }, new string[0], ReasonCodes.PtpBypassed, "200.00")]
    [InlineData(new[] { "LT" }, new[] { "LT" }, ReasonCodes.PtpDeniedSameModifier, "0.00")]
    [InlineData(new[] { "LT" }, new[] { "RT" }, ReasonCodes.PtpBypassed, "200.00")]
    [InlineData(new[] { "LT" }, new[] { "LT", "XS" }, ReasonCodes.PtpBypassed, "200.00")]
    [InlineData(new[] { "LT", "XS" }, new[] { "LT" }, ReasonCodes.PtpBypassed, "200.00")]
    [InlineData(new[] { "XS" }, new[] { "XS" }, ReasonCodes.PtpBypassed, "200.00")]
    [InlineData(new string[0], new[] { "ZA" }, ReasonCodes.PtpDeniedWithoutModifier, "0.00")]
    public void Associated_modifier_bypasses_an_edit_that_allows_one(string[] one, string[] two, string finding, string allowed)
    {
        var data = Edits(Pairs(edits: (A, B, '1')));
        var estimate = Price(Request(Line("1", A, modifiers: one), Line("2", B, modifiers: two)), data, Rates).Requested.Estimate("2");
        var check = Assert.Single(estimate.Checks, c => c.Rule == "common.ptp-edits");
        Assert.Equal(finding, Assert.Single(check.Findings).Reason.Code);
        Assert.Equal(allowed, estimate.Amounts[AmountKind.Allowed].Show());
        Assert.Equal(CheckStatus.Checked, check.Status);
        Assert.Empty(estimate.Amounts[AmountKind.Allowed].BeforeEdits);
    }

    // An edit an earlier quarter listed already is cited from that quarter's file, and the source says so (EXP-03, ADR 0086).
    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Rule", "common.ptp-edits")]
    public void An_edit_unchanged_since_an_earlier_file_says_which_file_its_row_is_from()
    {
        var rows = new PairTable.Builder();
        rows.Add(A, B, rows.Terms(new PairTerms(On("2025-01-01"), null, '1', "Synthetic rationale", 1, null)), 7);
        var file = new SourceFile(Guid.Empty, "edit_ptp", "earlier.txt");
        var table = new PairTable(new Dictionary<int, (SourceFile, string)> { [1] = (file, "Synthetic earlier list"), [2] = (new SourceFile(Guid.Empty, "edit_ptp", "later.txt"), "Synthetic later list") }, rows);
        var again = new PairTable.Builder();
        again.Add(A, B, again.Terms(new PairTerms(On("2025-01-01"), null, '1', "Synthetic rationale", 1, null)), 7);
        var reread = new PairTable(new Dictionary<int, (SourceFile, string)> { [1] = (file, "Synthetic PTP part 1"), [2] = (file, "Synthetic PTP part 1") }, again);

        RowSource Source(int list, PairTable? of = null) => (RowSource)Assert.Single(Assert.Single(
            Price(Request(Line("1", A), Line("2", B)), Edits(new PairEdits(of ?? table, list, false)), Rates).Requested.Estimate("2").Checks, c => c.Rule == "common.ptp-edits").Findings).Source!;

        Assert.Equal((new FileRow(file, 7), null), (Source(1).Row, Source(1).Method));
        Assert.Equal(
            (new FileRow(file, 7), "The row is from Synthetic earlier list, the first file loaded with this pair. This release lists it unchanged."),
            (Source(2).Row, Source(2).Method));

        // A file read again keeps its release's name, so naming it would say nothing.
        Assert.Equal("The row is from an earlier copy of this file, the first one loaded with this pair. The current copy lists it unchanged.", Source(2, reread).Method);
    }

    // Transmittal 2259: XE, XP, XS and XU bypass an edit from the column one code too, for dates of service from July 1,
    // 2019; until then they had to be on the column two code. Chapter 23, 20.9.1, part 1.A, says the same of an anatomic
    // modifier, and what the same one on both codes does, from June 3, 2025. Before, a modifier whose effect is not settled
    // leaves the edit undetermined: the amounts are before edits.
    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    [InlineData("2019-06-30", "XS", null, ReasonCodes.PtpUndetermined)]
    [InlineData("2019-07-01", "XS", null, ReasonCodes.PtpBypassed)]
    [InlineData("2025-06-02", "LT", null, ReasonCodes.PtpUndetermined)]
    [InlineData("2025-06-03", "LT", null, ReasonCodes.PtpBypassed)]
    [InlineData("2025-06-02", "LT", "LT", ReasonCodes.PtpUndetermined)]
    [InlineData("2025-06-03", "LT", "LT", ReasonCodes.PtpDeniedSameModifier)]
    public void What_a_modifier_on_column_one_does_depends_on_the_date(string day, string one, string? two, string expected)
    {
        var years = Span("2018-01-01", "2028-01-01");
        var pairs = new PairEdits(new SourceFile(Guid.Empty, "edit_ptp", "ptp.txt"), [(A, B, years.From, null, '1', "Synthetic rationale", 1)], false);
        var data = Data(codes: years, policy: Policy(years));
        data = data with { Codes = Dataset("hcpcs", Release(new CodeSet(data.Codes.Releases[0].Data.Codes.Values, [Code("LT"), Code("XS")]), years)) };
        var rates = new SyntheticSystem((A, 100, years), (B, 200, years)) { Edits = EditSetting.Practitioner };
        var result = Price(Request(Line("1", A, On(day), modifiers: one), Line("2", B, On(day), modifiers: two is null ? [] : [two])), data.WithEdits(pairs, NoLimits, NoLimits, NoAddOns, years), rates).Requested;
        var estimate = result.Estimate("2");
        var check = Assert.Single(estimate.Checks, c => c.Rule == "common.ptp-edits");
        Assert.Equal(expected, Assert.Single(check.Findings).Reason.Code);

        var undetermined = expected == ReasonCodes.PtpUndetermined;
        Assert.Equal(undetermined ? CheckStatus.PartiallyChecked : CheckStatus.Checked, check.Status);
        Assert.Equal(undetermined ? [ReasonCodes.ModifierRuleUnconfirmed] : [], check.Reasons.Codes());
        Assert.Equal(undetermined ? ["Procedure-to-procedure edits"] : [], estimate.Amounts[AmountKind.Allowed].BeforeEdits);
    }

    // Chapter 23, 20.9.1, part 1: the CPT modifiers among the associated ones bypass an edit as the others do, the same one
    // on both codes too, since none is anatomic; one that is not associated does not. The one for a distinct service
    // counts from either code from July 1, 2019 (Transmittal 2259 and MLN1783722). Here each is a synthetic modifier
    // in a shape no real one has, listed as an Admin confirms it (ADR 0021).
    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    [InlineData("2026-07-01", null, Distinct, ReasonCodes.PtpBypassed)]
    [InlineData("2026-07-01", Distinct, null, ReasonCodes.PtpBypassed)]
    [InlineData("2026-07-01", Distinct, Distinct, ReasonCodes.PtpBypassed)]
    [InlineData("2019-07-01", Distinct, null, ReasonCodes.PtpBypassed)]
    [InlineData("2019-06-30", Distinct, null, ReasonCodes.PtpUndetermined)]
    [InlineData("2019-06-30", null, Distinct, ReasonCodes.PtpBypassed)]
    [InlineData("2026-07-01", null, Associated, ReasonCodes.PtpBypassed)]
    [InlineData("2026-07-01", Associated, Associated, ReasonCodes.PtpBypassed)]
    [InlineData("2025-06-03", Associated, null, ReasonCodes.PtpBypassed)]
    [InlineData("2025-06-02", Associated, null, ReasonCodes.PtpUndetermined)]
    [InlineData("2026-07-01", null, NotAssociated, ReasonCodes.PtpDeniedWithoutModifier)]
    [InlineData("2026-07-01", NotAssociated, null, ReasonCodes.PtpDeniedWithoutModifier)]
    public void A_confirmed_cpt_modifier_bypasses_an_edit_and_one_cms_does_not_list_does_not(string day, string? one, string? two, string expected)
    {
        var check = PairCheck(Listed, day, one, two);
        Assert.Equal(expected, Assert.Single(check.Findings).Reason.Code);
        Assert.Equal(expected == ReasonCodes.PtpUndetermined ? CheckStatus.PartiallyChecked : CheckStatus.Checked, check.Status);
    }

    // Until an Admin confirmed both lists, whether a CPT modifier in neither bypasses an edit is not known.
    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    [InlineData("distinct-service")]
    [InlineData("edit-associated")]
    public void A_cpt_modifier_leaves_an_edit_undetermined_until_both_lists_are_confirmed(string missing)
    {
        var lists = Listed.Where(l => l.Key != missing).ToDictionary();
        Assert.Equal(ReasonCodes.PtpUndetermined, Assert.Single(PairCheck(lists, "2026-07-01", null, NotAssociated).Findings).Reason.Code);
        lists[missing] = [];
        Assert.Equal(ReasonCodes.PtpUndetermined, Assert.Single(PairCheck(lists, "2026-07-01", null, NotAssociated).Findings).Reason.Code);
    }

    private const string Distinct = "9P";
    private const string Associated = "9R";
    private const string NotAssociated = "9S";

    private static readonly Dictionary<string, IReadOnlyList<string>> Listed = new() { ["distinct-service"] = [Distinct], ["edit-associated"] = [Associated] };

    // The pair check of the column two line, on a system that prices whatever its modifiers.
    private static CheckResult PairCheck(IReadOnlyDictionary<string, IReadOnlyList<string>> lists, string day, string? one, string? two)
    {
        var years = Span("2018-01-01", "2028-01-01");
        var pairs = new PairEdits(new SourceFile(Guid.Empty, "edit_ptp", "ptp.txt"), [(A, B, years.From, null, '1', "Synthetic rationale", 1)], false);
        var data = Data(codes: years, policy: Policy(years)).WithEdits(pairs, NoLimits, NoLimits, NoAddOns, years) with { PaymentModifiers = lists };
        var rates = new SyntheticSystem((A, 100, years), (B, 200, years)) { Edits = EditSetting.Practitioner, LevelOneModifiers = true };
        var request = Request(Line("1", A, On(day), modifiers: one is null ? [] : [one]), Line("2", B, On(day), modifiers: two is null ? [] : [two]));
        return Assert.Single(Price(request, data, rates).Requested.Estimate("2").Checks, c => c.Rule == "common.ptp-edits");
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    public void Denied_line_takes_no_part_in_rules_across_lines()
    {
        // Of one session, every line but the highest is paid at half: line 2 would rank first, but it is denied.
        var rates = new SyntheticSystem((A, 100, Always), (B, 200, Always)) { Edits = EditSetting.Practitioner, Rules = [new HalfAfterFirst()] };
        var result = Price(Request(Line("1", A, session: "x"), Line("2", B, session: "x")).With(DeductibleStatus.Met), Edits(Pairs(edits: (A, B, '0'))), rates).Requested;
        Assert.Equal("100.00", result.Estimate("1").Amounts[AmountKind.Allowed].Show());
        Assert.Equal("0.00", result.Estimate("2").Amounts[AmountKind.Allowed].Show());
        Assert.DoesNotContain(result.Estimate("2").Checks, c => c.Rule == "synthetic.half");
    }

    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    [InlineData(2, "100.00", CheckStatus.Checked, null)]
    [InlineData(3, "0.00", CheckStatus.Checked, ReasonCodes.MueLineDenied)]
    public void Line_mue_denies_every_unit_of_a_line_above_it(int units, string allowed, CheckStatus status, string? finding)
    {
        var data = Edits(practitioner: Limits(limits: (A, 2, 1)));
        var estimate = Price(Request(Line("1", A, units: units)), data, new SyntheticSystem((A, 50, Always)) { Edits = EditSetting.Practitioner }).Requested.Estimate();
        var check = Assert.Single(estimate.Checks, c => c.Rule == "common.mue");
        Assert.Equal(status, check.Status);
        Assert.Equal(finding ?? ReasonCodes.NoEditMatched, Assert.Single(check.Findings).Reason.Code);
        Assert.Equal(allowed, estimate.Amounts[AmountKind.Allowed].Show());
    }

    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    public void A_pair_whose_modifier_indicator_is_9_does_not_apply()
    {
        // Medicare NCCI Policy Manual, chapter I, section E: indicator 9 is used for pairs deleted on their effective date.
        var result = Price(Request(Line("1", A), Line("2", B)).With(DeductibleStatus.Met), Edits(Pairs(edits: (A, B, '9'))), Rates).Requested;
        Assert.Equal("200.00", result.Estimate("2").Amounts[AmountKind.Allowed].Show());
        var check = Assert.Single(result.Estimate("2").Checks, c => c.Rule == "common.ptp-edits");
        Assert.Equal((CheckStatus.Checked, ReasonCodes.NoEditMatched), (check.Status, Assert.Single(check.Findings).Reason.Code));
    }

    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    [Trait("Rule", "common.mue")]
    public void Edits_apply_to_one_providers_lines_and_not_across_practitioners()
    {
        // NCCI edits are for one provider's services (Medicare NCCI Policy Manual, introduction): the nurse practitioner's
        // and the social worker's lines are other providers', so neither the pair nor the day's units join them with
        // the physician's.
        var data = Edits(Pairs(edits: (A, B, '0')), practitioner: Limits(limits: (A, 1, 2)));
        var other = new[] { Line("1", A), Line("2", B) with { ProviderType = ProviderType.NursePractitioner }, Line("3", A) with { ProviderType = ProviderType.ClinicalSocialWorker } };
        var result = Price(Request(other).With(DeductibleStatus.Met), data, Rates).Requested;
        Assert.All(["1", "2", "3"], id => Assert.NotEqual("0.00", result.Estimate(id).Amounts[AmountKind.Allowed].Show()));
        Assert.All(["1", "2", "3"], id => Assert.All(result.Estimate(id).Checks.Where(c => c.Rule is "common.ptp-edits" or "common.mue"), c => Assert.All(c.Findings, f => Assert.Equal(ReasonCodes.NoEditMatched, f.Reason.Code))));

        // The same lines as one practitioner's: line 2 is column two to line 1, and lines 1 and 3 add up to 2 units.
        var one = Price(Request(Line("1", A), Line("2", B), Line("3", A)).With(DeductibleStatus.Met), data, Rates).Requested;
        Assert.All(["1", "2", "3"], id => Assert.Equal("0.00", one.Estimate(id).Amounts[AmountKind.Allowed].Show()));
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    public void Date_of_service_mue_sums_the_units_of_the_code_that_day()
    {
        var data = Edits(practitioner: Limits(limits: (A, 2, 2)));
        var above = Price(Request(Line("1", A), Line("2", A, units: 2), Line("3", A, on: On("2026-08-11"), units: 2)), data, Rates).Requested;
        foreach (var id in new[] { "1", "2" })
        {
            var finding = Assert.Single(Assert.Single(above.Estimate(id).Checks, c => c.Rule == "common.mue").Findings);
            Assert.Equal(ReasonCodes.MueDayDenied, finding.Reason.Code);
            Assert.Equal(["1", "2"], finding.Lines.Order(StringComparer.Ordinal));
            Assert.Equal("0.00", above.Estimate(id).Amounts[AmountKind.Allowed].Show());
        }

        // Another day is its own: within the limit, though claims Breaking B cannot see may add units.
        var other = Assert.Single(above.Estimate("3").Checks, c => c.Rule == "common.mue");
        Assert.Equal((CheckStatus.PartiallyChecked, ReasonCodes.RequiresClaimHistory), (other.Status, Assert.Single(other.Reasons).Code));
        Assert.Empty(other.Affects);
        Assert.Equal("200.00", above.Estimate("3").Amounts[AmountKind.Allowed].Show());
        Assert.Empty(above.Estimate("3").Attention);
    }

    // NCCI Policy Manual, 2027, chapter I, section V: contractors "divide the UOS reported on the claim line by the number of
    // days in the date span and round to the nearest whole number", and compare that with the MUE.
    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    [InlineData(1, 30, 30, null)]
    [InlineData(3, 30, 30, null)]
    [InlineData(1, 6, 90, null)]
    [InlineData(1, 30, 21, null)]
    [InlineData(1, 30, 20, ReasonCodes.MueDaysDenied)]
    [InlineData(3, 60, 30, ReasonCodes.MueDaysDenied)]
    [InlineData(1, 2, 1, ReasonCodes.MueDaysDenied)]
    public void Units_of_a_range_of_dates_are_compared_for_each_day(int indicator, int units, int days, string? denied)
    {
        var rates = new SyntheticSystem(("B4035", 100, Always)) { Edits = EditSetting.Supplier };
        var estimate = Price(Request(Line("1", "B4035", units: units) with { Days = days }), Edits(supplier: Limits(limits: ("B4035", 1, indicator))), rates).Requested.Estimate();
        Assert.Equal(denied is null ? $"{units * 100}.00" : "0.00", estimate.Amounts[AmountKind.Allowed].Show());
        Assert.Equal(denied is null ? 0 : 1, estimate.Attention.Count);
        Assert.All(estimate.Attention, a => Assert.Equal(denied, a.Reason.Code));
    }

    // Date Span Requirements on Claims, DME MACs: nutrition, its supply kits, test strips and lancets need a first and a last
    // date. A line that does not say them is not denied for it; other supplies are.
    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    [InlineData("B4035", 1, 30, "30")]
    [InlineData("A4253", 3, 2, "2")]
    [InlineData("A4259", 3, 1, null)]
    [InlineData("B9002", 1, 2, ReasonCodes.MueLineDenied)]
    [InlineData(A, 1, 2, ReasonCodes.MueLineDenied)]
    public void Supplies_billed_for_a_range_of_dates_say_what_the_claim_needs(string code, int indicator, int units, string? expected)
    {
        var rates = new SyntheticSystem((code, 100, Always)) { Edits = EditSetting.Supplier };
        var data = Edits(supplier: Limits(limits: (code, 1, indicator)));
        var estimate = Price(Request(Line("1", code, units: units)), data, rates).Requested.Estimate();
        var denied = expected == ReasonCodes.MueLineDenied;
        Assert.Equal(denied ? "0.00" : $"{units * 100}.00", estimate.Amounts[AmountKind.Allowed].Show());
        Assert.Empty(estimate.Amounts[AmountKind.Allowed].BeforeEdits);
        if (expected is null)
        {
            Assert.Empty(estimate.Attention);
            return;
        }

        var reason = Assert.Single(estimate.Attention).Reason;
        Assert.Equal(denied ? expected : ReasonCodes.MueDaysNeeded, reason.Code);
        Assert.Contains(denied ? "on one line" : $"cover at least {expected} days, or Medicare denies all {units} units", reason.Text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "EDI-14")]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "common.mue")]
    public void Date_of_service_mue_counts_earlier_linked_claims_and_denies_the_units_on_this_claim()
    {
        // A supplier's claims: the billing provider is the supplier. Two units on an earlier claim and two here, the
        // same day, above a limit of three: every unit on this claim is denied (CMS MUE question 4).
        var rates = new SyntheticSystem((A, 100, Always)) { Edits = EditSetting.Supplier };
        var data = Edits(supplier: Limits(limits: (A, 3, 2)));
        LinkedLine[] earlier = [new(1, 1, A, Day, 2), new(1, 2, B, Day, 5), new(1, 3, A, On("2026-08-11"), 4)];
        var result = Price(Request(Line("1", A, units: 2)) with { Linked = earlier }, data, rates).Requested;
        var check = Assert.Single(result.Estimate().Checks, c => c.Rule == "common.mue");
        var finding = Assert.Single(check.Findings);
        Assert.Equal(ReasonCodes.MueDayDeniedWithClaims, finding.Reason.Code);
        Assert.Contains("4 units", finding.Reason.Text, StringComparison.Ordinal);
        Assert.Contains("claim 1 line 1", finding.Reason.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("line 2", finding.Reason.Text, StringComparison.Ordinal);
        Assert.Equal(["1"], finding.Lines);
        Assert.Equal("0.00", result.Estimate().Amounts[AmountKind.Allowed].Show());

        // Within the limit with them: the check names the claims it counted, and still needs claims outside the file.
        var within = Price(Request(Line("1", A, units: 1)) with { Linked = earlier }, data, rates).Requested;
        var counted = Assert.Single(within.Estimate().Checks, c => c.Rule == "common.mue");
        Assert.Equal((CheckStatus.PartiallyChecked, ReasonCodes.RequiresClaimHistory), (counted.Status, Assert.Single(counted.Reasons).Code));
        Assert.Equal(ReasonCodes.MueDayLinked, Assert.Single(counted.Findings).Reason.Code);
        Assert.Equal("100.00", within.Estimate().Amounts[AmountKind.Allowed].Show());

        // An assistant at surgery's line on an earlier claim is another provider's, so it is not counted.
        var assisted = Price(Request(Line("1", A, units: 2)) with { Linked = [new(1, 1, A, Day, 2) { Modifiers = ["AS"] }] }, data, rates).Requested;
        var apart = Assert.Single(assisted.Estimate().Checks, c => c.Rule == "common.mue");
        Assert.DoesNotContain(apart.Findings, f => f.Reason.Code is ReasonCodes.MueDayDeniedWithClaims or ReasonCodes.MueDayLinked);
        Assert.Equal("200.00", assisted.Estimate().Amounts[AmountKind.Allowed].Show());
    }

    [Fact]
    [Trait("Req", "EDI-14")]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "common.mue")]
    public void Practitioner_claims_linked_only_by_billing_provider_are_not_denied_across_claims()
    {
        // A group's billing provider bills for several clinicians, and the rendering provider is not read: above the
        // limit with an earlier claim, nothing is denied and the amounts are before edits.
        var data = Edits(practitioner: Limits(limits: (A, 3, 2)));
        var result = Price(Request(Line("1", A, units: 2)) with { Linked = [new(1, 1, A, Day, 2)] }, data, Rates).Requested;
        var check = Assert.Single(result.Estimate().Checks, c => c.Rule == "common.mue");
        Assert.Equal(CheckStatus.PartiallyChecked, check.Status);
        Assert.Equal(ReasonCodes.MueDayLinkedUndetermined, Assert.Single(check.Findings).Reason.Code);
        Assert.Equal("200.00", result.Estimate().Amounts[AmountKind.Allowed].Show());
        Assert.Equal(["Medically unlikely edits"], result.Estimate().Amounts[AmountKind.Allowed].BeforeEdits);

        // Units on this claim alone above the limit are still denied.
        var alone = Price(Request(Line("1", A, units: 4)) with { Linked = [new(1, 1, A, Day, 2)] }, data, Rates).Requested;
        Assert.Equal(ReasonCodes.MueDayDenied, Assert.Single(Assert.Single(alone.Estimate().Checks, c => c.Rule == "common.mue").Findings).Reason.Code);
    }

    [Fact]
    [Trait("Req", "EDI-14")]
    [Trait("Rule", "common.mue")]
    public void A_claim_that_could_not_be_linked_says_so_on_its_date_of_service_mue()
    {
        var data = Edits(practitioner: Limits(false, (A, 3, 2), (B, 3, 1)));
        var result = Price(Request(Line("1", A), Line("2", B)) with { Unlinked = true }, data, Rates).Requested;
        var perDay = Assert.Single(result.Estimate("1").Checks, c => c.Rule == "common.mue");
        Assert.Equal([ReasonCodes.RequiresClaimHistory, ReasonCodes.ClaimsNotLinked], perDay.Reasons.Select(r => r.Code));

        // A per-line limit does not depend on other claims.
        Assert.Empty(Assert.Single(result.Estimate("2").Checks, c => c.Rule == "common.mue").Reasons);
    }

    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    [Trait("Rule", "common.ptp-edits")]
    public void Equipment_lines_are_tested_against_the_dme_supplier_table()
    {
        var rates = new SyntheticSystem((A, 100, Always), (B, 200, Always)) { Edits = EditSetting.Supplier };
        var data = Edits(Pairs(edits: (A, B, '0')), practitioner: Limits(limits: (A, 5, 1)), supplier: Limits(limits: (A, 1, 1)));
        var result = Price(Request(Line("1", A, units: 2), Line("2", B)), data, rates).Requested;
        Assert.Equal(ReasonCodes.MueLineDenied, Assert.Single(Assert.Single(result.Estimate("1").Checks, c => c.Rule == "common.mue").Findings).Reason.Code);

        // DME MACs use no PTP or add-on code edits, so those checks are not listed, and none ran.
        Assert.DoesNotContain(result.Estimate("2").Checks, c => c.Rule is "common.ptp-edits" or "common.add-on-edits");
        Assert.Equal("200.00", result.Estimate("2").Amounts[AmountKind.Allowed].Show());
    }

    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "common.add-on-edits")]
    public void Add_on_code_without_a_primary_code_is_a_finding_that_changes_no_amount()
    {
        var data = Edits(addOns: AddOns((C, 1, A), (B, 2, null)));
        var alone = Price(Request(Line("1", C)).With(DeductibleStatus.Met), data, Rates).Requested.Estimate();
        var check = Assert.Single(alone.Checks, c => c.Rule == "common.add-on-edits");
        Assert.Equal((CheckStatus.Checked, ReasonCodes.AddOnWithoutPrimary), (check.Status, Assert.Single(check.Findings).Reason.Code));
        Assert.Equal(["50.00", "50.00", "39.20", "10.00"], alone.Show());

        // Said with what could change the amount, not only among the checks: billed alone, Medicare pays nothing.
        Assert.Contains(alone.Attention, a => a.Reason.Code == ReasonCodes.AddOnWithoutPrimary);

        var paired = Price(Request(Line("1", C), Line("2", A)), data, Rates).Requested.Estimate("1");
        var found = Assert.Single(Assert.Single(paired.Checks, c => c.Rule == "common.add-on-edits").Findings);
        Assert.Equal(ReasonCodes.AddOnWithPrimary, found.Reason.Code);
        Assert.Equal(["1", "2"], found.Lines);

        // Type 2: the contractor decides the primary codes, so the check is undetermined, not a match or a pass.
        var contractor = Assert.Single(Price(Request(Line("1", B)), data, Rates).Requested.Estimate().Checks, c => c.Rule == "common.add-on-edits");
        Assert.Equal((CheckStatus.PartiallyChecked, ReasonCodes.ContractorDependent), (contractor.Status, contractor.Reasons[0].Code));
        Assert.Equal(ReasonCodes.AddOnContractorPrimary, Assert.Single(contractor.Findings).Reason.Code);
    }

    // NCCI Policy Manual, chapter I, section R: "if an edit prevents payment of the primary procedure code, the AOC shall not
    // be paid". A and B are C's primary codes; two units of B, above its limit of 1, are denied.
    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.add-on-edits")]
    [InlineData(1, false, 2, "0.00", ReasonCodes.AddOnPrimaryDenied)]
    [InlineData(1, false, 1, "50.00", ReasonCodes.AddOnWithPrimary)]
    [InlineData(1, true, 2, "50.00", ReasonCodes.AddOnWithPrimary)]
    [InlineData(3, false, 2, "50.00", ReasonCodes.AddOnContractorPrimary)]
    public void Add_on_code_is_not_paid_when_an_edit_denies_its_primary_codes(int type, bool anotherPrimary, int units, string allowed, string expected)
    {
        var data = Edits(practitioner: Limits(limits: (B, 1, 1)), addOns: AddOns((C, type, A), (C, type, B)));
        // The add-on code comes first, so the order of the lines does not matter.
        LineRequest[] lines = [Line("1", C), Line("2", B, units: units), .. anotherPrimary ? [Line("3", A)] : Array.Empty<LineRequest>()];
        var estimate = Price(Request(lines), data, Rates).Requested.Estimate("1");
        var finding = Assert.Single(Assert.Single(estimate.Checks, c => c.Rule == "common.add-on-edits").Findings);
        Assert.Equal((allowed, expected), (estimate.Amounts[AmountKind.Allowed].Show(), finding.Reason.Code));
        if (expected == ReasonCodes.AddOnPrimaryDenied)
        {
            Assert.Equal(
                "Add-on code TEST-0003 is not paid, because a coding edit denies its primary code TEST-0002 on line 2 (Synthetic release).",
                finding.Reason.Text);
            Assert.Equal((2, "primary_code"), (finding.Source!.Row.Number, finding.Source.Field));
            Assert.Contains(estimate.Attention, a => a.Reason.Code == finding.Reason.Code && a.Reason.Text == finding.Reason.Text);
        }
    }

    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.add-on-edits")]
    public void Add_on_code_is_not_paid_when_its_primary_code_is_an_add_on_code_that_is_denied()
    {
        // C's primary code is B, whose primary code is A; two units of A, above its limit of 1, are denied.
        var data = Edits(practitioner: Limits(limits: (A, 1, 1)), addOns: AddOns((C, 1, B), (B, 1, A)));
        var result = Price(Request(Line("1", C), Line("2", B), Line("3", A, units: 2)), data, Rates).Requested;
        Assert.All(["1", "2", "3"], id => Assert.Equal("0.00", result.Estimate(id).Amounts[AmountKind.Allowed].Show()));
    }

    [Theory]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "common.add-on-edits")]
    [InlineData(false, "0.00")]
    [InlineData(true, "50.00")]
    public void Add_on_code_is_not_denied_when_another_primary_code_may_be_missing_from_the_table(bool levelOne, string allowed)
    {
        // Built at run time: a Level I-shaped code whose row a filtered table leaves out.
        var other = new string('9', 4) + "8";
        var data = Edits(practitioner: Limits(limits: (B, 1, 1)), addOns: AddOns((C, 1, B)) with { Filtered = true });
        LineRequest[] lines = [Line("1", C), Line("2", B, units: 2), .. levelOne ? [Line("3", other)] : Array.Empty<LineRequest>()];
        var estimate = Price(Request(lines), data, Rates).Requested.Estimate("1");
        var check = Assert.Single(estimate.Checks, c => c.Rule == "common.add-on-edits");
        Assert.Equal((allowed, CheckStatus.PartiallyChecked), (estimate.Amounts[AmountKind.Allowed].Show(), check.Status));
        Assert.Equal(levelOne ? 0 : 1, check.Findings.Count);
        Assert.Equal(levelOne, estimate.Amounts[AmountKind.Allowed].BeforeEdits.Contains("Add-on code edits"));
    }

    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "common.mue")]
    public void Code_without_a_published_mue_is_never_reported_as_unlimited()
    {
        var check = Assert.Single(Price(Request(Line("1", A, units: 40)), Edits(), Rates).Requested.Estimate().Checks, c => c.Rule == "common.mue");
        Assert.Equal(CheckStatus.PartiallyChecked, check.Status);
        Assert.Equal([ReasonCodes.NotPublishedByCms, ReasonCodes.MueNotPublished], check.Reasons.Codes());
        Assert.Equal("No published MUE was found for this code; CMS keeps some MUE values confidential.", check.Reasons[1].Text);
        Assert.Empty(check.Findings);
    }

    [Theory]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "EXP-08")]
    [Trait("Req", "ING-20")]
    [Trait("Rule", "common.ptp-edits")]
    [Trait("Rule", "common.mue")]
    [Trait("Rule", "common.add-on-edits")]
    [InlineData(false, false, ReasonCodes.NoDatasetForDateOrSetting)]
    [InlineData(true, false, ReasonCodes.CptContentDisabled)]
    [InlineData(true, true, ReasonCodes.SourceAuthorizationMissing)]
    public void Edits_without_data_are_skipped_and_the_amounts_are_before_edits(bool awaiting, bool cptContent, string reason)
    {
        var data = awaiting ? Data().AwaitingLicense(cptContent) : Data();
        var estimate = Price(Request(Line("1", A, charge: 120)).With(DeductibleStatus.Met), data, Rates).Requested.Estimate();
        Assert.All(Families, rule =>
        {
            var check = Assert.Single(estimate.Checks, c => c.Rule == rule);
            Assert.Equal((CheckStatus.Skipped, reason), (check.Status, Assert.Single(check.Reasons).Code));
        });

        // The fee schedule amount stands; what an edit could deny is before edits. Add-on code edits only inform.
        Assert.Equal(["100.00", "100.00", "78.40", "20.00"], estimate.Show());
        Assert.Empty(estimate.Amounts[AmountKind.FeeSchedule].BeforeEdits);
        Assert.Equal(["Procedure-to-procedure edits", "Medically unlikely edits"], estimate.Amounts[AmountKind.PatientResponsibility].BeforeEdits);
        Assert.Equal(ReasonCodes.BeforeEdits, estimate.Facts.ChargeReview.Reason.Code);
        Assert.Equal([ReasonCodes.BeforeEdits], estimate.Attention.Select(a => a.Reason).Codes());
    }

    [Fact]
    [Trait("Req", "CPT-09")]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "common.ptp-edits")]
    [Trait("Rule", "common.mue")]
    public void Data_without_its_level_one_rows_checks_level_two_lines_in_full()
    {
        var data = Edits(Pairs(filtered: true, edits: (A, B, '0')), practitioner: Limits(filtered: true, limits: (A, 3, 1)));
        var levelTwo = Price(Request(Line("1", A), Line("2", B)), data, Rates).Requested;
        Assert.Equal(CheckStatus.Checked, Assert.Single(levelTwo.Estimate("2").Checks, c => c.Rule == "common.ptp-edits").Status);
        Assert.Equal("0.00", levelTwo.Estimate("2").Amounts[AmountKind.Allowed].Show());

        // With a Level I line on the claim, the pairs it is in are not loaded: partly checked, and before edits.
        var mixed = Price(Request(Line("1", A), Line("2", LevelOne)), data, Rates).Requested;
        var pairs = Assert.Single(mixed.Estimate("1").Checks, c => c.Rule == "common.ptp-edits");
        Assert.Equal((CheckStatus.PartiallyChecked, ReasonCodes.LevelOneRowsFiltered), (pairs.Status, Assert.Single(pairs.Reasons).Code));
        Assert.Equal(["Procedure-to-procedure edits"], mixed.Estimate("1").Amounts[AmountKind.Allowed].BeforeEdits);
        var units = Assert.Single(mixed.Estimate("2").Checks, c => c.Rule == "common.mue");
        Assert.Equal((CheckStatus.PartiallyChecked, ReasonCodes.LevelOneRowsFiltered), (units.Status, Assert.Single(units.Reasons).Code));
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "common.ptp-edits")]
    [Trait("Rule", "common.mue")]
    [Trait("Rule", "common.add-on-edits")]
    public void Estimate_as_of_a_reference_date_uses_the_edits_of_that_date()
    {
        // The rates and the edits end with June; the estimate for August uses June's, and says so on every check.
        var june = Span("2026-01-01", "2026-07-01");
        var rates = new SyntheticSystem((A, 100, june), (B, 200, june)) { Edits = EditSetting.Practitioner };
        var data = Data().WithEdits(Pairs(edits: (A, B, '0')), Limits(), Limits(), AddOns(), june);
        var result = Price(Request(Line("1", A), Line("2", B)).Accept("2026-06-30"), data, rates).Provisional;
        Assert.Equal("0.00", result.Estimate("2").Amounts[AmountKind.Allowed].Show());
        Assert.All(Families, rule =>
        {
            var check = Assert.Single(result.Estimate("1").Checks, c => c.Rule == rule);
            Assert.Equal(CheckStatus.PartiallyChecked, check.Status);
            Assert.Contains(ReasonCodes.NearestPriorRelease, check.Reasons.Codes());
        });
    }

    [Fact]
    [Trait("Req", "CODE-07")]
    [Trait("Rule", "common.mue")]
    [Trait("Rule", "common.add-on-edits")]
    public void A_code_shows_its_own_unit_limit_and_add_on_edit_with_their_rows_before_pricing()
    {
        var data = Edits(practitioner: Limits(limits: [(A, 2, 2), (B, 3, 1), (C, 4, 3)]), addOns: AddOns((B, 1, A), (B, 1, C), (C, 2, null)));
        var engine = new PricingEngine([Rates]);

        // Per day, from the adjudication indicator, with CMS's rationale and the row (Medicare NCCI Policy Manual, 2027,
        // chapter I, section V). Pricing nothing, it changes no amount.
        var a = Assert.Single(engine.Inputs(Line("1", A), data).Edits);
        Assert.Equal(("common.mue", "The ncci-mue-practitioner data", ReasonCodes.MueLimitDay), (a.Rule, a.Table, a.Text.Code));
        Assert.Equal(
            "Up to 2 units of TEST-0001 a day for the patient, from all its lines and claims. A policy limit that is not overridden (adjudication indicator 2). CMS's rationale: Synthetic rationale.",
            a.Text.Text);
        Assert.Equal(("ncci-mue-practitioner", 1, "units"), (a.Source!.Dataset, a.Source.Row.Number, a.Source.Field));

        // An add-on code: its type, and the primary codes CMS lists (chapter I, section W).
        var b = engine.Inputs(Line("1", B), data).Edits;
        Assert.Equal([ReasonCodes.MueLimitLine, ReasonCodes.AddOnCodeListed], b.Select(f => f.Text.Code));
        Assert.Equal([A, C], b[1].Primaries);
        Assert.Equal(("ncci-add-on", 1, "add_on"), (b[1].Source!.Dataset, b[1].Source!.Row.Number, b[1].Source!.Field));

        // Type 2: the Medicare contractor decides the primary codes; the clinical limit per day may be paid above.
        var c = engine.Inputs(Line("1", C), data).Edits;
        Assert.Equal([ReasonCodes.MueLimitDayClinical, ReasonCodes.AddOnCodeContractor], c.Select(f => f.Text.Code));
        Assert.Empty(c[1].Primaries);
    }

    [Fact]
    [Trait("Req", "CODE-07")]
    [Trait("Req", "CPT-09")]
    [Trait("Rule", "common.mue")]
    [Trait("Rule", "common.add-on-edits")]
    public void A_code_says_why_its_edits_are_not_known_and_shows_no_level_i_content_without_cpt_content()
    {
        var engine = new PricingEngine([Rates]);

        // No MUE row: CMS keeps some confidential. Not an add-on code: nothing to say.
        Assert.Equal([ReasonCodes.MueNotPublished], engine.Inputs(Line("1", A), Edits()).Edits.Select(f => f.Text.Code));

        // No tables for the date, or tables that wait for their license.
        Assert.All(engine.Inputs(Line("1", A), Data()).Edits, f => Assert.Equal(ReasonCodes.NoDatasetForDateOrSetting, f.Text.Code));
        Assert.Equal(2, engine.Inputs(Line("1", A), Data()).Edits.Count);
        Assert.All(engine.Inputs(Line("1", A), Data().AwaitingLicense(cptContent: true)).Edits, f => Assert.Equal(ReasonCodes.SourceAuthorizationMissing, f.Text.Code));

        // Loaded without Level I rows: an add-on code's Level I rows may be the ones missing.
        var filtered = Edits(practitioner: Limits(filtered: true), addOns: AddOns((B, 1, A)) with { Filtered = true });
        Assert.Equal([ReasonCodes.MueNotPublished, ReasonCodes.LevelOneRowsFiltered], engine.Inputs(Line("1", A), filtered).Edits.Select(f => f.Text.Code));
        Assert.Equal([ReasonCodes.LevelOneRowsFiltered], engine.Inputs(Line("1", B), filtered).Edits[1].Notes.Codes());

        // A Level I code's edits and Level I primary codes are CPT content (CPT-09).
        var levelOne = Edits(practitioner: Limits(limits: (LevelOne, 1, 1)), addOns: AddOns((B, 1, LevelOne), (B, 1, A))) with { CptContent = false };
        Assert.Empty(engine.Inputs(Line("1", LevelOne), levelOne).Edits);
        Assert.Equal([A], engine.Inputs(Line("1", B), levelOne).Edits[1].Primaries);
        Assert.Equal([LevelOne, A], engine.Inputs(Line("1", B), levelOne with { CptContent = true }).Edits[1].Primaries);
    }

    [Fact]
    [Trait("Req", "CODE-07")]
    [Trait("Rule", "common.mue")]
    public void A_supplier_code_shows_the_suppliers_unit_limit_and_no_add_on_edit()
    {
        var supplier = new SyntheticSystem((A, 100, Always)) { Edits = EditSetting.Supplier };
        var data = Edits(practitioner: Limits(limits: (A, 9, 1)), supplier: Limits(limits: (A, 1, 1)), addOns: AddOns((A, 1, B)));
        var fact = Assert.Single(new PricingEngine([supplier]).Inputs(Line("1", A), data).Edits);
        Assert.Equal(("The ncci-mue-dme-supplier data", "Up to 1 unit of TEST-0001 on each claim line (adjudication indicator 1). CMS's rationale: Synthetic rationale."), (fact.Table, fact.Text.Text));
    }

    private static Snapshot Edits(PairEdits? pairs = null, UnitLimits? practitioner = null, UnitLimits? supplier = null, AddOnEdits? addOns = null)
    {
        var data = Data().WithEdits(pairs ?? NoPairs, practitioner ?? NoLimits, supplier ?? NoLimits, addOns ?? NoAddOns);
        var codes = data.Codes.Releases[0].Data;
        return data with
        {
            Codes = Dataset("hcpcs", Release(new CodeSet([.. codes.Codes.Values, Code("A4253"), Code("A4259"), Code("B4035"), Code("B9002")], [.. codes.Modifiers.Values, Code("LT"), Code("RT"), Code("XS"), Code("XU")]))),
        };
    }
}
