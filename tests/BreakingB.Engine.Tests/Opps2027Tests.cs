using System.Collections.Frozen;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// What changes for hospital outpatient services in 2027 (CY 2027 OPPS/ASC final rule, 91 FR 70284; ADR 0053): drugs
/// acquired under the 340B program, the cost of living in Alaska and Hawaii, and software as a medical service. The codes
/// are real HCPCS Level II codes; their rows, the hospitals and the drug limits are made up, except where a test cites the
/// rule's worked example.
/// </summary>
public sealed class Opps2027Tests
{
    private const string Plain = "SYN001";
    private const string RuralSch = "SYN002";
    private const string Children = "SYN003";
    private const string Example = "SYN004";
    private const string Failed = "SYN005";

    // The first two characters are the CCN's state: 02 Alaska, 12 Hawaii. No real hospital has the rest.
    private const string Alaska = "02SYN1";
    private const string Hawaii = "12SYN1";
    private const string HawaiiUnlisted = "12SYN9";

    private const string Service = "C9602";
    private const string Example5071 = "C9605";
    private const string Software = "C9606";
    private const string Primary = "C9764";
    private const string Brachytherapy = "C9604";

    private const string Drug = "J1100";
    private const string PassThrough = "J9035";
    private const string Biosimilar = "Q5101";
    private const string BiosimilarWithoutNote = "Q5103";
    private const string ReferenceDrug = "J1745";
    private const string ManufacturerPrice = "J0120";
    private const string Unpriced = "J0130";
    private const string Prep = "J0739";
    private const string Lowered = "J0897";
    private const string ClottingFactor = "J7190";

    private static readonly string LevelOne = new('9', 5);
    private static readonly string Mainland = new('7', 5);
    private static readonly string Far = new('6', 5);

    private static readonly DateOnly NewYear = On("2027-01-04");

    private static readonly Dictionary<string, OppsRate> Rows = new()
    {
        [Service] = Rate("S", "5521", 1000),

        // Section II.H: APC 5071's national rate.
        [Example5071] = Rate("S", "5071", 796.21m),
        [Software] = Rate("O1", "1509", 1000),
        [Primary] = Rate("J1", "5192", 5000),
        [Brachytherapy] = Rate("U", "2632", 50),
        [Drug] = Rate("K", "9001", 106),
        [PassThrough] = Rate("G", "9002", 106),
        [Biosimilar] = Rate("K", "9003", 106),
        [BiosimilarWithoutNote] = Rate("K", "9004", 106),
        [ReferenceDrug] = Rate("K", "9005", 106),
        [ManufacturerPrice] = Rate("K", "9006", 106),
        [Unpriced] = Rate("K", "9007", 106),
        [Prep] = Rate("K", "9008", 106),
        [Lowered] = Rate("K", "9009", 106) with { AdjustedCopayment = 10.6m },
        [LevelOne] = Rate("K", "9010", 106),
        [ClottingFactor] = Rate("K", "9011", 106.27m),
    };

    private static readonly Dictionary<string, DrugLimit> Limits = new()
    {
        [Drug] = Limit(null),
        [PassThrough] = Limit(null),
        [Biosimilar] = Limit("8% of reference add-on applied"),
        [BiosimilarWithoutNote] = Limit(null),
        [ReferenceDrug] = Limit(null),
        [ManufacturerPrice] = Limit("AMP-based payment limit"),
        [Prep] = Limit("HIV PrEP drug"),
        [Lowered] = Limit(null),
        [LevelOne] = Limit(null),
        [ClottingFactor] = Limit(null) with { ClottingFactor = true },
    };

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet(Rows.Keys.Select(Named), new[] { "JG", "JZ", "ND", "PO", "TB" }.Select(m => Code(m))))),
        Opps = Dataset("opps", Release(new OppsRelease(Rows.ToFrozenDictionary()))),
        OppsApc = Dataset("opps-apc", Release(Rows.Values.DistinctBy(r => r.Apc).ToFrozenDictionary(r => r.Apc!, r => new OppsApc(r.Apc!, "Synthetic APC", r.Indicator, r.Rate, null, r.MinimumCopayment, null, Row("opps_apc", 2))))),
        OppsRule = Dataset("opps-rule", Release(new OppsRule(
            new Dictionary<string, OppsRank> { [Primary] = new(1, Row("opps_rank", 2)) }.ToFrozenDictionary(),
            FrozenDictionary<(string, string), OppsComplexity>.Empty,
            FrozenDictionary<string, OppsComposite>.Empty,
            FrozenDictionary<string, FileRow>.Empty))),
        OppsHospitals = Dataset("opps-hospitals", Release(new Dictionary<string, OppsHospital>
        {
            [Plain] = Place(Plain, 1),
            [RuralSch] = Place(RuralSch, 1) with { RuralSch = true },
            [Example] = Place(Example, 1.4267m),
            [Failed] = Place(Failed, 1.4267m),
            [Alaska] = Place(Alaska, 1.2m) with { CostOfLiving = 1.25m },
            [Hawaii] = Place(Hawaii, 1.2m) with { CostOfLiving = 1.25m, RuralSch = true },
        }.ToFrozenDictionary())),
        OppsProviders = Dataset("opsf", Release(new Dictionary<string, OppsProvider>
        {
            [Children] = Provider(Children, "05", "1"),
            [Failed] = Provider(Failed, "00", null),
            [HawaiiUnlisted] = Provider(HawaiiUnlisted, "00", "1"),
        }.ToFrozenDictionary())),
        Drugs = Dataset("part-b-drugs", Release(new DrugRelease(Limits.ToFrozenDictionary(), FrozenDictionary<string, FileRow>.Empty))),
        Policy = new Policy(
        [
            .. Policy().Parameters,
            Parameter("clotting-factor-furnishing-fee", 0.27m),
            Parameter("opps-copayment-cap", 1776),
            Parameter("opps-drug-340b-share", 0.72m),
            Parameter("opps-drug-add-on", 1.06m),
            Parameter("opps-labor-share", 0.6m),
            Parameter("opps-multiple-procedure", 0.5m),
            Parameter("opps-remedy-offset", 0.9804m),
            Parameter("opps-reporting-ratio", 0.9804m),
            Parameter("opps-rural-adjustment", 1.071m),
        ]),
    }.WithEmptyEdits().WithZips(
        new Dictionary<string, AscWageIndex>
        {
            [Mainland] = new(Mainland, "Somewhere, XX", 1, Row("asc_wage_index", 2)),
            [Far] = new(Far, "Somewhere, HI", 1, Row("asc_wage_index", 3)),
        }.ToFrozenDictionary(),
        Mainland);

    // 91 FR 70284, section II.H: APC 5071's $796.21 at a wage index of 1.4267 is $1,000.06; for a hospital that failed
    // quality reporting, the rate reduced by the reporting ratio of 0.9804, $780.60, gives $980.45.
    [Theory]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.rate")]
    [Trait("Rule", "opps.quality-reporting")]
    [Trait("Rule", "opps.wage-index")]
    [InlineData(Example, "1000.06")]
    [InlineData(Failed, "980.45")]
    public void The_2027_final_rules_worked_example_is_matched(string ccn, string expected) =>
        Assert.Equal(expected, Estimate(Done(Example5071, ccn)).Show()[0]);

    // Section V.C: 28 percent less than the average sales price. A $106 rate is a $100 price plus 6 percent: $72.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "opps.drug-340b")]
    public void A_drug_acquired_under_the_340b_program_is_paid_28_percent_below_its_price()
    {
        var estimate = Estimate(Done(Drug, modifiers: "JG") with { Units = 2 });
        Assert.Equal("144.00", estimate.Show()[0]);
        Assert.Equal([100m, 72m], estimate.Trace.Where(s => s.Rule == "opps.drug-340b").Select(s => s.Result.Value));
        Assert.Equal(CheckStatus.Checked, Drug340B(estimate).Status);
        Assert.Equal(CheckStatus.Checked, Assert.Single(estimate.Checks, c => c.Rule == "opps.modifiers").Status);
        Assert.DoesNotContain(estimate.Facts.Labels, l => l.Code == ReasonCodes.Drug340BModifierMissing);

        // Without the hospital, JG alone says what is paid; with JZ, which changes no rate, the same.
        Assert.Equal("72.00", Estimate(Done(Drug, ccn: null, "JG")).Show()[0]);
        Assert.Equal("72.00", Estimate(Done(Drug, Plain, "JG", "JZ")).Show()[0]);
    }

    // Section V.B.4: a clotting factor's rate includes the furnishing fee, $0.270 a unit in 2027, which is paid beside the drug
    // and not reduced. ($106.27 - $0.27) / 1.06 x 0.72 + $0.27 = $72.27; for two units $144.54.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "opps.drug-340b")]
    public void A_clotting_factors_furnishing_fee_is_not_reduced()
    {
        var estimate = Estimate(Done(ClottingFactor, modifiers: "JG") with { Units = 2 });
        Assert.Equal("144.54", estimate.Show()[0]);
        Assert.Equal([106m, 100m, 72m, 72.27m], estimate.Trace.Where(s => s.Rule == "opps.drug-340b").Select(s => s.Result.Value));
        Assert.Equal("106.27", Estimate(Done(ClottingFactor, modifiers: "ND")).Show()[0]);

        var withoutFee = World with { Policy = new Policy([.. World.Policy.Parameters.Where(p => p.Name != "clotting-factor-furnishing-fee")]) };
        Assert.Equal(ReasonCodes.NoDataForDate, Estimate(Done(ClottingFactor, modifiers: "JG"), withoutFee).Show()[0]);
        Assert.Equal("72.00", Estimate(Done(Drug, modifiers: "JG"), withoutFee).Show()[0]);
    }

    // The final rule's rates come from October 2026's limits, which hold that year's fee, $0.265 a unit (90 FR 53448, section
    // V.B.4): ($106.265 - $0.265) / 1.06 x 0.72 + $0.265 = $72.265, for a hundred units $7,226.50.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Rule", "opps.drug-340b")]
    public void A_clotting_factors_final_rule_rate_holds_the_fee_of_the_year_before()
    {
        var interim = World with
        {
            Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate> { [ClottingFactor] = Rate("K", "9011", 106.265m) }.ToFrozenDictionary()))),
            Policy = new Policy([.. World.Policy.Parameters.Select(p => p.Name == "clotting-factor-furnishing-fee" ? p with { From = On("2027-01-01") } : p), Parameter("clotting-factor-furnishing-fee", 0.265m) with { From = On("2026-01-01"), Until = On("2027-01-01") }]),
        };
        interim = interim with { OppsFinalRule = interim.Opps.Releases.Select(r => r.Release).ToHashSet() };
        Assert.Equal("7226.50", Estimate(Done(ClottingFactor, modifiers: "JG") with { Units = 100 }, interim).Show()[0]);
    }

    // A file read before its clotting factor marks were cannot say which drugs are ones.
    [Fact]
    [Trait("Req", "WS-01")]
    [Trait("Rule", "opps.drug-340b")]
    public void A_price_file_read_without_its_clotting_factors_gives_no_340b_rate()
    {
        var older = World with { Drugs = Dataset("part-b-drugs", Release(new DrugRelease(Limits.ToFrozenDictionary(), FrozenDictionary<string, FileRow>.Empty) { ReadsClottingFactors = false })) };
        var estimate = Estimate(Done(Drug, modifiers: "JG"), older);
        Assert.Equal(ReasonCodes.Drug340BRateUnknown, estimate.Show()[0]);
        Assert.Contains("read again", estimate.Amounts[AmountKind.FeeSchedule].Reason!.Text, StringComparison.Ordinal);
        Assert.Equal("106.00", Estimate(Done(Drug, modifiers: "ND"), older).Show()[0]);
    }

    // Section V.C.5: a drug paid hospitals' average cost is paid all of it, since their claims already hold what 340B
    // hospitals paid. Its rate is the one cost statistic it equals, and CMS's price file has no limit for it. A Level I
    // code is told apart the same way, but a drug with a limit is paid from its price, whatever its cost.
    [Fact]
    [Trait("Req", "PS-07")]
    [Trait("Rule", "opps.drug-340b")]
    public void A_drug_paid_at_hospitals_average_cost_keeps_its_rate_under_the_340b_program()
    {
        var limits = Limits.Where(l => l.Key != LevelOne).ToFrozenDictionary();
        var costs = World with
        {
            Drugs = Dataset("part-b-drugs", Release(new DrugRelease(limits, FrozenDictionary<string, FileRow>.Empty))),
            OppsDrugCosts = Dataset("opps-drug-costs", Release(new Dictionary<string, IReadOnlyList<OppsDrugCost>>
            {
                [Unpriced] = [Cost(41.5m, 2), Cost(106, 3)],
                [LevelOne] = [Cost(106, 4)],
                [Drug] = [Cost(106, 5)],
            }.ToFrozenDictionary())),
        };
        Assert.All([Unpriced, LevelOne], code =>
        {
            var estimate = Estimate(Done(code, modifiers: "JG"), costs, met: true);
            Assert.Equal(["106.00", "21.20"], [estimate.Show()[0], estimate.Show()[3]]);
            Assert.Equal(CheckStatus.Checked, Drug340B(estimate).Status);
            Assert.Contains(estimate.Facts.Labels, l => l.Code == ReasonCodes.Drug340BPaidAtCost);
            var shown = Assert.Single(estimate.Trace.SelectMany(s => s.Facts), f => f.Name.StartsWith("Hospitals' average cost", StringComparison.Ordinal));
            Assert.Equal("$106.00", shown.Value);
            Assert.Equal("opps-drug-costs", Assert.IsType<RowSource>(shown.Source).Dataset);
        });
        Assert.Equal("72.00", Estimate(Done(Drug, modifiers: "JG"), costs).Show()[0]);
        Assert.DoesNotContain(Estimate(Done(Unpriced, modifiers: "ND"), costs).Facts.Labels, l => l.Code == ReasonCodes.Drug340BPaidAtCost);

        // Another cost than the rate proves nothing, and neither does a file that is not loaded; each says which it is.
        var other = costs with { OppsDrugCosts = Dataset("opps-drug-costs", Release(new Dictionary<string, IReadOnlyList<OppsDrugCost>> { [Unpriced] = [Cost(105.99m, 2)] }.ToFrozenDictionary())) };
        Assert.Contains("is not hospitals' average cost", Estimate(Done(Unpriced, modifiers: "JG"), other).Amounts[AmountKind.FeeSchedule].Reason!.Text, StringComparison.Ordinal);
        Assert.Contains("is not loaded", Estimate(Done(Unpriced, modifiers: "JG")).Amounts[AmountKind.FeeSchedule].Reason!.Text, StringComparison.Ordinal);

        static OppsDrugCost Cost(decimal mean, int row) => new(mean, Row("opps_drug_cost", row));
    }

    // Section V.C.10: every separately paid drug line says whether the drug came through the program.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.drug-340b")]
    public void A_drug_without_a_340b_modifier_is_priced_in_full_with_a_label_and_one_with_two_is_refused()
    {
        var silent = Estimate(Done(Drug));
        Assert.Equal("106.00", silent.Show()[0]);
        Assert.Contains(silent.Facts.Labels, l => l.Code == ReasonCodes.Drug340BModifierMissing);

        var bought = Estimate(Done(Drug, modifiers: "ND"));
        Assert.Equal("106.00", bought.Show()[0]);
        Assert.DoesNotContain(bought.Facts.Labels, l => l.Code == ReasonCodes.Drug340BModifierMissing);

        Assert.Equal(ReasonCodes.ModifiersConflict, Estimate(Done(Drug, Plain, "JG", "ND")).Show()[0]);
        Assert.DoesNotContain(Estimate(Done(Service)).Facts.Labels, l => l.Code == ReasonCodes.Drug340BModifierMissing);
    }

    // Section V.C.8: rural sole community, children's and cancer hospitals keep the full rate and report TB; no other
    // hospital reports it for a drug with status indicator K.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.drug-340b")]
    public void An_exempt_hospital_keeps_the_full_rate_with_tb_and_no_other_may_report_it()
    {
        Assert.Equal("106.00", Estimate(Done(Drug, RuralSch, "TB")).Show()[0]);
        Assert.Equal("106.00", Estimate(Done(Drug, Children, "TB")).Show()[0]);
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Done(Drug, RuralSch, "JG")).Show()[0]);
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Done(Drug, Children, "JG")).Show()[0]);
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Done(Drug, Plain, "TB")).Show()[0]);
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Done(Drug, "SYN999", "TB")).Show()[0]);

        var unknown = Estimate(Done(Drug, ccn: null, "TB"));
        Assert.Equal("106.00", unknown.Show()[0]);
        Assert.Equal((CheckStatus.Skipped, ReasonCodes.NeedsClaimInformation), (Drug340B(unknown).Status, Assert.Single(Drug340B(unknown).Reasons).Code));
    }

    // Section V.C.6: pass-through drugs (G), reported with TB, and HIV prevention drugs are not reduced.
    [Fact]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.drug-340b")]
    public void Pass_through_and_hiv_prevention_drugs_are_not_reduced()
    {
        Assert.Equal("106.00", Estimate(Done(PassThrough, modifiers: "TB")).Show()[0]);
        Assert.Equal(ReasonCodes.InputInvalid, Estimate(Done(PassThrough, modifiers: "JG")).Show()[0]);
        Assert.Equal("106.00", Estimate(Done(Prep, modifiers: "JG")).Show()[0]);
        Assert.Equal("106.00", Estimate(Done(Prep, modifiers: "TB")).Show()[0]);
    }

    // Addendum B does not say what a rate was worked out from, so the reduced one is given only where CMS's drug price
    // file shows a limit of the price plus 6 percent. HCPCS describes a reference drug as "excludes biosimilar".
    [Fact]
    [Trait("Req", "WS-01")]
    [Trait("Rule", "opps.drug-340b")]
    public void A_drug_whose_340b_rate_cannot_be_worked_out_is_not_priced()
    {
        Assert.All([Biosimilar, BiosimilarWithoutNote, ManufacturerPrice, Unpriced, LevelOne], code =>
        {
            Assert.Equal(ReasonCodes.Drug340BRateUnknown, Estimate(Done(code, modifiers: "JG")).Show()[0]);
            Assert.Equal("106.00", Estimate(Done(code, modifiers: "ND")).Show()[0]);
        });
        Assert.Equal("72.00", Estimate(Done(ReferenceDrug, modifiers: "JG")).Show()[0]);

        var withoutLimits = World with { Drugs = Dataset<DrugRelease>("part-b-drugs") };
        Assert.Equal(ReasonCodes.NoDataForDate, Estimate(Done(Drug, modifiers: "JG"), withoutLimits).Show()[0]);
        Assert.Equal("106.00", Estimate(Done(Drug, modifiers: "ND"), withoutLimits).Show()[0]);

        var withoutShare = World with { Policy = new Policy([.. World.Policy.Parameters.Where(p => p.Name != "opps-drug-340b-share")]) };
        Assert.Equal(ReasonCodes.NoDataForDate, Estimate(Done(Drug, modifiers: "JG"), withoutShare).Show()[0]);
    }

    // Section V.C.7: the copayment is 20 percent of the reduced rate, not the copayment a price rising faster than
    // inflation lowers. $106 x 10 percent = $10.60; $72 x 20 percent = $14.40, less nothing with the deductible met.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    public void The_patient_pays_a_fifth_of_the_340b_rate()
    {
        Assert.Equal("10.60", Estimate(Done(Lowered, modifiers: "ND"), met: true).Show()[3]);
        Assert.Equal("14.40", Estimate(Done(Lowered, modifiers: "JG"), met: true).Show()[3]);
    }

    // A final rule's addenda cap copayments at the deductible of the year before, the one known when they are made. That is
    // no lowered copayment: a fifth of $10,000 is $2,000, capped at the year's own $1,776.
    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "opps.cost-sharing")]
    public void A_copayment_the_final_rule_capped_at_last_years_deductible_is_capped_at_this_years()
    {
        var costly = World with
        {
            Opps = Dataset("opps", Release(new OppsRelease(new Dictionary<string, OppsRate> { [Drug] = Rate("K", "9001", 10000) with { AdjustedCopayment = 1736 } }.ToFrozenDictionary()))),
            Policy = new Policy(
            [
                .. World.Policy.Parameters.Where(p => p.Name != "opps-copayment-cap"),
                new("opps-copayment-cap", On("2026-01-01"), On("2027-01-01"), null, 1736, Source),
                new("opps-copayment-cap", On("2027-01-01"), null, null, 1776, Source),
            ]),
        };
        Assert.Equal("1776.00", Estimate(Done(Drug, modifiers: "ND"), costly, met: true).Show()[3]);
    }

    // A comprehensive APC packages the drug at $0, whatever its modifier; none is asked of it.
    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "opps.drug-340b")]
    [Trait("Rule", "opps.packaging")]
    public void A_packaged_drug_needs_no_340b_modifier()
    {
        var packaged = Price(Request(Done(Primary), Done(Drug) with { Id = "2" }), World, new OppsSystem()).Requested.Estimate("2");
        Assert.Equal("0.00", packaged.Show()[2]);
        Assert.DoesNotContain(packaged.Facts.Labels, l => l.Code == ReasonCodes.Drug340BModifierMissing);
    }

    // Section X.C: the factor raises the portion the wage index does not: 1000 x 0.6 x 1.2 + 1000 x 0.4 x 1.25 = 1220, and
    // the rural adjustment follows; a rate with no wage-adjusted portion is raised whole, drugs included.
    [Theory]
    [Trait("Req", "PS-06")]
    [Trait("Rule", "opps.cost-of-living")]
    [InlineData(Service, Alaska, null, "1220.00")]
    [InlineData(Software, Alaska, null, "1220.00")]
    [InlineData(Service, Hawaii, null, "1306.62")]
    [InlineData(Brachytherapy, Alaska, null, "62.50")]
    [InlineData(Drug, Alaska, "ND", "132.50")]
    [InlineData(Drug, Alaska, "JG", "90.00")]
    [InlineData(Service, Plain, null, "1000.00")]
    public void The_cost_of_living_factor_raises_what_the_wage_index_does_not(string code, string ccn, string? modifier, string expected)
    {
        var estimate = Estimate(Done(code, ccn, modifier is null ? [] : [modifier]));
        Assert.Equal(expected, estimate.Show()[0]);
        Assert.Equal(CheckStatus.Checked, Assert.Single(estimate.Checks, c => c.Rule == "opps.cost-of-living").Status);
        Assert.Equal(ccn != Plain, estimate.Trace.Any(s => s.Rule == "opps.cost-of-living"));
    }

    // Without the hospital's own factor, an estimate in those states would be too low.
    [Fact]
    [Trait("Req", "WS-01")]
    [Trait("Rule", "opps.cost-of-living")]
    public void A_hospital_in_hawaii_without_a_published_factor_is_not_priced()
    {
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Brachytherapy, HawaiiUnlisted)).Show()[0]);
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Estimate(Done(Drug, HawaiiUnlisted, "ND")).Show()[0]);
        Assert.Equal(ReasonCodes.NoDataForDate, Estimate(Done(Drug, Hawaii, "ND"), World with { OppsHospitals = Dataset<FrozenDictionary<string, OppsHospital>>("opps-hospitals") }).Show()[0]);
    }

    // PS-06: an estimate by area cannot have the factor, which matters only in areas of those two states.
    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Rule", "opps.cost-of-living")]
    public void An_estimate_by_area_says_when_the_cost_of_living_factor_may_be_missing()
    {
        CheckStatus Status(LineRequest line) => Assert.Single(Estimate(line).Checks, c => c.Rule == "opps.cost-of-living").Status;
        Assert.Equal(CheckStatus.Checked, Status(Done(Service, ccn: null) with { Cbsa = Mainland }));
        Assert.Equal(CheckStatus.Skipped, Status(Done(Service, ccn: null) with { Cbsa = Far }));
        Assert.Equal(CheckStatus.Skipped, Status(Done(Drug, ccn: null, "ND")));
    }

    // The year before, none of it applies.
    [Fact]
    [Trait("Req", "ENG-12")]
    [Trait("Rule", "opps.drug-340b")]
    [Trait("Rule", "opps.cost-of-living")]
    public void Before_2027_nothing_changes()
    {
        var day = On("2026-12-31");
        var drug = Estimate(Done(Drug, Plain, "JG") with { DateOfService = day });
        Assert.Equal("106.00", drug.Show()[0]);
        Assert.Equal(CheckStatus.PartiallyChecked, Assert.Single(drug.Checks, c => c.Rule == "opps.modifiers").Status);
        Assert.Equal("1120.00", Estimate(Done(Service, Alaska) with { DateOfService = day }).Show()[0]);
        Assert.DoesNotContain(drug.Checks, c => c.Rule is "opps.drug-340b" or "opps.cost-of-living");
        Assert.DoesNotContain(drug.Facts.Labels, l => l.Code == ReasonCodes.Drug340BModifierMissing);
    }

    // ADR 0053: until CMS posts January's addenda, the final rule's own rates price January to March, and say so.
    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "opps.rate")]
    public void The_final_rules_own_rates_are_labeled()
    {
        var interim = World with { OppsFinalRule = World.Opps.Releases.Select(r => r.Release).ToHashSet() };
        Assert.Contains(Estimate(Done(Service), interim).Facts.Labels, l => l.Code == ReasonCodes.OppsFinalRuleRates);
        Assert.DoesNotContain(Estimate(Done(Service)).Facts.Labels, l => l.Code == ReasonCodes.OppsFinalRuleRates);
    }

    private static CheckResult Drug340B(LineEstimate estimate) => Assert.Single(estimate.Checks, c => c.Rule == "opps.drug-340b");

    private static CodeEntry Named(string code) => Code(code) with
    {
        LongDescription = code switch
        {
            BiosimilarWithoutNote => "Injection, made up, biosimilar, (synthetic), 10 mg",
            ReferenceDrug => "Injection, made up, excludes biosimilar, 10 mg",
            _ => null,
        },
    };

    private static DrugLimit Limit(string? notes) => new("10 MG", 106, 0.2m, Row("rate_drug", 2)) { Notes = notes };

    private static OppsRate Rate(string indicator, string apc, decimal rate) => new(indicator, apc, rate, null, rate * 0.2m, null, Row("rate_opps", 2));

    private static OppsHospital Place(string ccn, decimal index) => new(ccn, $"Synthetic Hospital {ccn}", Mainland, false, index, false, Row("opps_hospital", 2)) { CostOfLiving = 1 };

    private static OppsProvider Provider(string ccn, string type, string? quality) => new(ccn, null, On("2020-01-01"), null, type, quality, Row("opps_provider", 2));

    private static PolicyParameter Parameter(string name, decimal value) => new(name, On("2006-01-01"), null, null, value, Source);

    private static LineRequest Done(string code, string? ccn = Plain, params string[] modifiers) =>
        new() { Id = "1", Code = code, Modifiers = modifiers, DateOfService = NewYear, Units = 1, Setting = OppsSystem.Setting, Ccn = ccn };

    private static LineEstimate Estimate(LineRequest line, Snapshot? data = null, bool met = false)
    {
        var request = met ? Request(line).With(DeductibleStatus.Met, year: 2027) : Request(line);
        return Price(request, data ?? World, new OppsSystem()).Requested.Estimate();
    }
}
