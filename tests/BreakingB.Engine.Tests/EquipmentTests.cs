using System.Collections.Frozen;
using System.Globalization;
using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>
/// Equipment (PS-DME). The codes are real HCPCS Level II codes; every amount, place and ZIP code is
/// made up, so these test how the rules in docs/payment-systems/dmepos.md are applied. Comparisons
/// with amounts CMS publishes are in the accuracy tests.
/// </summary>
public sealed class EquipmentTests
{
    private const string Cane = "E0100";
    private const string Bed = "E0250";
    private const string PowerChair = "K0823";
    private const string ComplexChair = "K0861";
    private const string Concentrator = "E1390";
    private const string Portable = "E0431";
    private const string Strips = "A4253";
    private const string Lens = "V2630";
    private const string Stimulator = "E0720";
    private const string Implant = "L8606";
    private const string Ventilator = "E0465";
    private const string KneeMotion = "E0935";
    private const string Formula = "B4150";
    private const string Pump = "B9002";

    // In state XX: plain, rural, in a former bidding area, and both. In state GG, for which there are no amounts.
    private static readonly string Plain = Zip(1);
    private static readonly string RuralZip = Zip(2);
    private static readonly string AreaZip = Zip(3);
    private static readonly string BothZip = Zip(4);
    private static readonly string Elsewhere = Zip(5);

    // Each end of every range of power wheelchairs, and their neighbors.
    private static readonly string[] Chairs = ["K0009", "K0010", "K0012", "K0813", "K0835", "K0843", "K0848", "K0864", "K0829", "K0831", "K0868"];

    private static readonly string[] Conditions = ["NU", "RR", "UE"];

    private static readonly EquipmentRates Rates = Build(
    [
        Item(Cane, "NU", "IN", 10, 14, area: 9),
        Item(Cane, "UE", "IN", 8),
        Item(Cane, "RR", "IN", 2),
        Item(Bed, "RR", "CR", 100),
        Item(Bed, "RR KU", "CR", 120),
        Item(PowerChair, "RR", "CR", 200),
        Item(ComplexChair, "RR", "CR", 150),
        Item(Concentrator, "RR", "OX", 80),
        Item(Concentrator, "RR QF", "OX", 130),
        Item(Ventilator, "RR", "FS", 900),
        Item(KneeMotion, "RR", "FS", 25),
        Item(Portable, "RR", "OX", 20),
        Item(Portable, "RR QF", "OX", 40),
        .. new[] { "E0424", "E0439", "E1391" }.Select(c => Item(c, "RR", "OX", 80)),

        // Synthetic stationary gaseous contents.
        Item("E0441", string.Empty, "OX", 70),
        Item("E0442", string.Empty, "OX", 75),
        Item("E0443", string.Empty, "OX", 30),

        // Synthetic: CMS publishes no QG row; this one tests that a published flow amount is not adjusted again.
        Item("E0424", "QG RR", "OX", 125),
        .. Chairs.Select(c => Item(c, "RR", "CR", 150)),
        Item(Formula, string.Empty, "PE", 1.20m, 1.50m),
        Item(Pump, "NU", "PE", 1000),
        Item(Pump, "RR", "PE", 90, 110),
        Item("E0776", "NU BA", "PE", 130),
        Item(Strips, "NU", "SU", 3),
        Item(Strips, "KL NU", "SU", null, mail: 2),
        Item(Lens, string.Empty, "IL", 105, same: true),
        Item(Implant, string.Empty, "PO", 200),
        Item(Stimulator, "NU", "TE", 100, 300, area: 80.55m),
        Item("E0110", "NU", "IN", null, gapFill: true),
        Item("E0601", "MS", "CR", 30),
        Item("E0112", "NU", "IN", null),
        Item("A4216", string.Empty, "OS", 0.5m),
    ]);

    private static readonly Snapshot World = new Snapshot
    {
        Codes = Dataset("hcpcs", Release(new CodeSet(
            Rates.Items.Keys.Append("E1399").Append("E0170").Append("B9998").Append("J0120").Select(c => Code(c, pricing: c is "E1399" or "B9998" ? "46" : c == "J0120" ? "51" : null)),
            new[] { "BA", "BO", "KF", "KH", "KI", "KJ", "KL", "KU", "KX", "MS", "NU", "QA", "QE", "QF", "QG", "QR", "RR", "UE" }.Select(m => Code(m))))),
        Places = Dataset("zip-locality", Release(new Places(
            new[] { (Plain, "XX"), (RuralZip, "XX"), (AreaZip, "XX"), (BothZip, "XX"), (Elsewhere, "GG") }.Select((z, i) => (z.Item1, new Place(z.Item2, "0", "0", string.Empty), false, Row("zip_locality", i + 1))), []))),
        Equipment = Dataset("dmepos", Release(new EquipmentRelease(
            Rates,
            new EquipmentAreas([(RuralZip, Row("dmepos_rural_zip", 1)), (BothZip, Row("dmepos_rural_zip", 2))], [(AreaZip, new EquipmentArea("Near, XX", "Nearby"), Row("dmepos_area_zip", 1)), (BothZip, new EquipmentArea("Near, XX", "Nearby"), Row("dmepos_area_zip", 2))])))),
        Policy = Policy(),
    }.WithEmptyEdits();

    [Theory]
    [Trait("Req", "GEO-02")]
    [Trait("Rule", "dmepos.former-area")]
    [Trait("Rule", "dmepos.location")]
    [InlineData(1, Cane, "NU", "10.00")]
    [InlineData(2, Cane, "NU", "14.00")]
    [InlineData(3, Cane, "NU", "9.00")]
    [InlineData(4, Cane, "NU", "9.00")]
    [InlineData(2, Cane, "UE", "8.00")]
    [InlineData(3, Cane, "UE", "8.00")]
    public void Place_decides_the_amount(int zip, string code, string modifier, string expected) =>
        Assert.Equal(expected, Fee(Item(code, modifier) with { Zip = Zip(zip) }));

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "EXP-09")]
    [Trait("Rule", "dmepos.location")]
    [Trait("Rule", "dmepos.units")]
    public void Amount_is_traced_to_its_row_and_so_is_the_place()
    {
        var estimate = Estimate(Item(Cane, "NU") with { Zip = RuralZip, Units = 3 });
        Assert.Equal("42.00", estimate.Show()[0]);
        var step = estimate.Trace[0];
        var source = Assert.IsType<RowSource>(step.Inputs[0].Source);
        Assert.Equal(("dmepos", "Synthetic release", "rate_dme", "base_fee"), (source.Dataset, source.ReleaseName, source.Row.File.Table, source.Field));
        Assert.Equal(
            [("State", "XX", "zip_locality", 2), ("Rural", "yes", "dmepos_rural_zip", 1)],
            step.Facts.Select(f => (f.Name, f.Value, ((RowSource)f.Source).Row.File.Table, ((RowSource)f.Source).Row.Number)));
        Assert.Equal(
            new RateSource(RateOrigin.CmsDataset, "dmepos", "Synthetic release", true) { Title = "The dmepos data", Effective = Always },
            estimate.Facts.RateSource);
        Assert.Equal(("The dmepos data", Always), (source.Title, source.Effective));
        Assert.Equal("$14.00 × 3", estimate.Trace[1].Substituted);
        Assert.Equal("fee: Near, XX", Assert.IsType<RowSource>(Estimate(Item(Cane, "NU") with { Zip = AreaZip }).Trace[0].Inputs[0].Source).Field);
    }

    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Req", "WS-01")]
    [Trait("Rule", "dmepos.location")]
    public void Place_is_asked_for_where_it_matters()
    {
        Assert.Equal(ReasonCodes.MissingInput, Fee(Item(Cane, "NU") with { Zip = null }));
        Assert.Equal([new NextStep(NextAction.EnterInput, "zip")], Estimate(Item(Cane, "NU") with { Zip = null }).Attention[0].NextSteps);

        // A state will do where nothing in it depends on the ZIP code, and the result says the location was not confirmed.
        Assert.Equal("8.00", Fee(Item(Cane, "UE") with { Zip = null, State = "XX" }));
        Assert.Contains(ReasonCodes.StateAmount, Estimate(Item(Cane, "UE") with { Zip = null, State = "XX" }).Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.StateAmount, Estimate(Item(Cane, "UE")).Facts.Labels.Codes());
        Assert.Equal(ReasonCodes.MissingInput, Fee(Item(Cane, "NU") with { Zip = null, State = "XX" }));

        // A state without amounts might have a former bidding area with one.
        Assert.Equal(ReasonCodes.MissingInput, Fee(Item(Cane, "NU") with { Zip = null, State = "GG" }));

        // The same everywhere: no location, and no label that it is national.
        var lens = Estimate(Item(Lens) with { Zip = null });
        Assert.Equal(("105.00", Geography.Uniform), (lens.Show()[0], lens.Facts.Geography));
        Assert.DoesNotContain(ReasonCodes.NationalAmount, lens.Facts.Labels.Codes());
        Assert.Equal(Geography.Local, Estimate(Item(Cane, "NU")).Facts.Geography);
    }

    [Fact]
    [Trait("Req", "GEO-04")]
    [Trait("Rule", "dmepos.location")]
    public void Unknown_place_is_never_replaced()
    {
        Assert.Equal(ReasonCodes.ZipUnknown, Fee(Item(Cane, "UE") with { Zip = Zip(99) }));
        Assert.Equal("8.00", Fee(Item(Cane, "UE") with { Zip = Zip(99), State = "XX" }));
        Assert.Equal(ReasonCodes.LocationNotPublished, Fee(Item(Cane, "UE") with { Zip = Elsewhere }));
        Assert.Equal(ReasonCodes.LocationNotPublished, Fee(Item(Lens) with { Zip = Elsewhere }));
    }

    // The ZIP code decides the amount, so a state that is not the ZIP code's is named instead of passed over.
    [Fact]
    [Trait("Req", "GEO-04")]
    [Trait("Rule", "dmepos.location")]
    public void A_state_the_ZIP_code_is_not_in_is_named()
    {
        var line = Item(Cane, "UE");
        var estimate = Estimate(line with { State = "GG" });
        var differs = Assert.Single(estimate.Attention, a => a.Reason.Code == ReasonCodes.ZipStateDiffers);
        Assert.Equal($"ZIP code {line.Zip![..5]} is in XX, not GG. This estimate is for the ZIP code: correct whichever is wrong.", differs.Reason.Text);
        Assert.Equal([new NextStep(NextAction.EnterInput, "zip")], differs.NextSteps);
        Assert.Equal(Fee(line), Fee(line with { State = "GG" }));
        Assert.DoesNotContain(ReasonCodes.ZipStateDiffers, Estimate(line with { State = "XX" }).Facts.Labels.Codes());

        // An amount that is the same everywhere does not depend on it.
        Assert.DoesNotContain(ReasonCodes.ZipStateDiffers, Estimate(Item(Lens) with { State = "GG" }).Facts.Labels.Codes());
    }

    [Fact]
    [Trait("Rule", "dmepos.mail-order")]
    public void Mail_order_amount_is_the_same_everywhere()
    {
        Assert.Equal("2.00", Fee(Item(Strips, "NU", "KL") with { Zip = Elsewhere }));
        Assert.Equal("2.00", Fee(Item(Strips, "KL", "NU") with { Zip = null }));
        Assert.Equal("3.00", Fee(Item(Strips, "NU")));
    }

    // An amount without a modifier is a choice too: naming only the mail-order modifier would lead to the wrong price.
    [Fact]
    [Trait("Req", "RES-04")]
    [Trait("Rule", "dmepos.modifiers")]
    public void The_modifiers_to_enter_instead_include_none()
    {
        var data = World with
        {
            Equipment = Dataset("dmepos", Release(new EquipmentRelease(
                new EquipmentRates(new Dictionary<string, FrozenDictionary<string, EquipmentPrices>>
                {
                    [Strips] = new Dictionary<string, EquipmentPrices> { [""] = Uniform(3), ["KL"] = Uniform(2) }.ToFrozenDictionary(),
                    [Cane] = new Dictionary<string, EquipmentPrices> { ["NU"] = Uniform(3) }.ToFrozenDictionary(),
                }.ToFrozenDictionary()),
                new EquipmentAreas([], [])))),
        };
        var reason = Price(Request(Item(Strips, "NU")), data, new EquipmentSystem()).Requested.Estimate().Amounts[AmountKind.FeeSchedule].Reason!;
        Assert.Equal("Medicare's price list has A4253 with no modifier or with KL (delivered by mail), not with NU (new).", reason.Text);

        static EquipmentPrices Uniform(decimal fee) =>
            new() { Category = "SU", MailOrder = new EquipmentPrice("", fee, null, false, Row("rate_dme", 1)), States = FrozenDictionary<string, EquipmentPrice>.Empty, Areas = FrozenDictionary<string, EquipmentPrice>.Empty };
    }

    [Theory]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "dmepos.maintenance")]
    [Trait("Rule", "dmepos.modifiers")]
    [InlineData(Cane, "", ReasonCodes.MissingInput)]
    [InlineData(Bed, "KU", ReasonCodes.MissingInput)]
    [InlineData(Cane, "NU RR", ReasonCodes.ModifiersConflict)]
    [InlineData(Cane, "NU KJ", ReasonCodes.ModifiersConflict)]
    [InlineData(ComplexChair, "NU KJ", ReasonCodes.ModifiersConflict)]
    [InlineData("A4216", "MS", ReasonCodes.NotImplementedInRelease)]
    [InlineData(Cane, "NU KU", ReasonCodes.OtherModifiersPublished)]
    [InlineData(Bed, "NU", ReasonCodes.OtherModifiersPublished)]
    [InlineData(Cane, "MS", ReasonCodes.NotImplementedInRelease)]
    [InlineData("E0601", "MS", "30.00")]
    [InlineData("A4216", "", "0.50")]
    [InlineData(Cane, "KX NU", "10.00")]
    public void Modifiers_must_match_a_published_amount(string code, string modifiers, string expected) =>
        Assert.Equal(expected, Fee(Item(code, modifiers.Split(' ', StringSplitOptions.RemoveEmptyEntries))));

    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "dmepos.modifiers")]
    public void Modifier_without_a_payment_rule_is_reported()
    {
        // One the code file has and no rule reads, and those that only state a side or that the documentation is on file.
        var world = World with { Codes = Dataset("hcpcs", Release(new CodeSet([Code(Cane)], [Code("ET"), Code("EY"), Code("GK"), Code("GL"), Code("KX"), Code("LT"), Code("NU"), Code("RT")]))) };
        var estimate = Estimate(Item(Cane, "NU", "ET"), world);
        Assert.Equal(CheckStatus.PartiallyChecked, Check(estimate, "dmepos.modifiers").Status);
        Assert.Contains(estimate.Attention, a => a.Reason.Text.Contains("payment rules for modifier ET", StringComparison.Ordinal));
        foreach (var stated in (string[])["KX", "LT", "RT"])
        {
            Assert.Equal(CheckStatus.Checked, Check(Estimate(Item(Cane, "NU", stated), world), "dmepos.modifiers").Status);
        }

        Assert.Equal(CheckStatus.Checked, Check(Estimate(Item(Cane, "NU")), "dmepos.modifiers").Status);

        // Chapter 20, 120 and 120.1: GL is on the item Medicare covers when an upgrade was free, and GK on the covered item
        // beside an upgrade: both are paid as usual.
        foreach (var upgrade in (string[])["GK", "GL"])
        {
            Assert.Equal(Estimate(Item(Cane, "NU"), world).Show(), Estimate(Item(Cane, "NU", upgrade), world).Show());
        }

        // Chapter 20, 100.4: an item without an order is billed with EY "to secure a Medicare denial".
        var unordered = Estimate(Item(Cane, "NU", "EY"), world);
        Assert.Equal(["0.00", "0.00", ReasonCodes.PatientResponsibilityUnknown], unordered.Show()[1..]);
        Assert.Contains(unordered.Attention, a => a.Reason.Code == ReasonCodes.ModifierDenied);
    }

    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Req", "EXP-08")]
    [Trait("Req", "PS-05")]
    [Trait("Req", "RES-06")]
    [Trait("Rule", "common.mue")]
    [Trait("Rule", "dmepos.rental-history")]
    public void Checks_that_did_not_run_are_listed()
    {
        var bought = Estimate(Item(Cane, "NU"));
        var mue = Check(bought, "common.mue");
        Assert.Equal(CheckStatus.PartiallyChecked, mue.Status);
        Assert.Equal([ReasonCodes.NotPublishedByCms, ReasonCodes.MueNotPublished], mue.Reasons.Codes());
        Assert.Empty(bought.Amounts[AmountKind.Allowed].BeforeEdits);
        Assert.DoesNotContain(bought.Attention, a => a.Reason == mue.Reasons[0]);
        Assert.Equal(ReasonCodes.RequiresClaimHistory, Check(Estimate(Item(Cane, "RR")), "dmepos.rental-history").Reasons[0].Code);

        // Chapter 20, 30.1.1 and its Used Rental Equipment subsection: buying an inexpensive or routinely purchased item, new or used, after renting it
        // is paid with the rent already paid in mind; a supply bought new has no rent behind it.
        Assert.Equal(ReasonCodes.RequiresClaimHistory, Check(bought, "dmepos.rental-history").Reasons[0].Code);

        // The attention item names the check it is about, so it reads as more than "It needs earlier claims" (RES-06).
        Assert.Equal(["dmepos.rental-history"], Assert.Single(bought.Attention, i => i.Reason.Code == ReasonCodes.RequiresClaimHistory).Checks);
        Assert.All(bought.Attention.Where(i => i.Reason.Code != ReasonCodes.RequiresClaimHistory), i => Assert.DoesNotContain("dmepos.rental-history", i.Checks));
        Assert.Equal(ReasonCodes.RequiresClaimHistory, Check(Estimate(Item(Cane, "UE")), "dmepos.rental-history").Reasons[0].Code);
        Assert.DoesNotContain(Estimate(Item(Strips, "NU")).Checks, c => c.Rule == "dmepos.rental-history");
        Assert.Equal(CheckStatus.Checked, Check(Estimate(Item(Cane, "NU") with { Charge = 5 }), "dmepos.lesser-of").Status);
    }

    // Chapter 20, 30.2 and 30.2.1: rent for an item that needs frequent servicing lasts as long as the need does, except a
    // knee motion device's, which ends 21 days after surgery.
    [Fact]
    [Trait("Req", "PS-05")]
    [Trait("Rule", "dmepos.rental-history")]
    public void Rent_without_a_limit_needs_no_history()
    {
        Assert.DoesNotContain(Estimate(Item(Ventilator, "RR")).Checks, c => c.Rule == "dmepos.rental-history");
        Assert.Equal(CheckStatus.Skipped, Check(Estimate(Item(KneeMotion, "RR")), "dmepos.rental-history").Status);
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [Trait("Req", "PS-03")]
    [InlineData("E0110", ReasonCodes.ContractorPriced)]
    [InlineData("E0112", ReasonCodes.NoAmountPublished)]
    public void Missing_amount_is_never_zero(string code, string reason) => Assert.Equal(reason, Fee(Item(code, "NU")));

    // 42 CFR 414.105: enteral items are paid by state, with rural amounts, as other equipment is.
    [Theory]
    [Trait("Req", "PS-01")]
    [Trait("Rule", "dmepos.nutrition")]
    [InlineData(Formula, "", 1, "36.00")]
    [InlineData(Formula, "", 2, "45.00")]
    [InlineData(Pump, "NU", 1, "30000.00")]
    [InlineData("E0776", "NU BA", 1, "3900.00")]
    public void Nutrition_is_priced_by_state(string code, string modifiers, int zip, string expected) =>
        Assert.Equal(expected, Fee(Item(code, modifiers.Split(' ', StringSplitOptions.RemoveEmptyEntries)) with { Zip = Zip(zip), Units = 30 }));

    // Chapter 20, 30.7.1: a pump's rent is paid for 15 months. Each month pays the same.
    [Theory]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "dmepos.nutrition")]
    [InlineData(null, "", 1, "90.00")]
    [InlineData(1, "", 1, "90.00")]
    [InlineData(4, "", 1, "90.00")]
    [InlineData(15, "", 1, "90.00")]
    [InlineData(16, "", 1, ReasonCodes.RentalEnded)]
    [InlineData(null, "KH", 1, "90.00")]
    [InlineData(null, "KJ", 1, "90.00")]
    [InlineData(2, "KJ", 1, "90.00")]
    [InlineData(16, "KJ", 1, ReasonCodes.RentalEnded)]
    [InlineData(16, "KH", 1, ReasonCodes.InputInvalid)]
    [InlineData(null, "KH KJ", 1, ReasonCodes.ModifiersConflict)]
    [InlineData(null, "", 3, "270.00")]
    [InlineData(14, "", 2, "180.00")]
    [InlineData(14, "", 3, ReasonCodes.InputInvalid)]
    public void A_pump_is_rented_for_at_most_fifteen_months(int? month, string modifiers, int units, string expected)
    {
        var estimate = Estimate(Item(Pump, ["RR", .. modifiers.Split(' ', StringSplitOptions.RemoveEmptyEntries)]) with { RentalMonth = month, Units = units });
        Assert.Equal(expected, estimate.Show()[1]);
        Assert.DoesNotContain(ReasonCodes.FirstRentalMonths, estimate.Facts.Labels.Codes());
        Assert.Equal(ReasonCodes.RequiresClaimHistory, Assert.Single(Check(estimate, "dmepos.rental-history").Reasons).Code);
    }

    [Fact]
    [Trait("Req", "ENG-06")]
    [Trait("Rule", "dmepos.nutrition")]
    public void A_pumps_rental_month_is_asked_for_and_not_required()
    {
        var month = PricingEngine.Standard.Inputs(Item(Pump, "RR"), World).Inputs.Single(i => i.Input == "rentalMonth");
        Assert.Equal((false, "dmepos.nutrition"), (month.Required, month.Rule));
        Assert.DoesNotContain(PricingEngine.Standard.Inputs(Item(Pump, "NU"), World).Inputs, i => i.Input == "rentalMonth");
    }

    // Policy article A58833: nutrition taken by mouth "will be denied non-covered, no benefit", and modifier BO says it was.
    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "dmepos.nutrition")]
    public void Nutrition_taken_by_mouth_is_not_paid()
    {
        var estimate = Estimate(Item(Formula, "BO"));
        Assert.Equal([ReasonCodes.MedicareDoesNotPay, "0.00"], [estimate.Show()[1], estimate.Show()[2]]);
        Assert.Equal(CheckStatus.Checked, Check(estimate, "dmepos.modifiers").Status);

        // Nothing is paid, so how many days the line must cover for its units is not said.
        var data = World.WithEdits(supplier: Limits(false, (Formula, 1, 2)));
        Assert.Contains(Check(Estimate(Item(Formula) with { Units = 5 }, data), "common.mue").Findings, f => f.Reason.Code == ReasonCodes.MueDaysNeeded);
        Assert.Empty(Check(Estimate(Item(Formula, "BO") with { Units = 5 }, data), "common.mue").Findings);
    }

    // A supplier limit of none says that no DME MAC takes the lens: a practitioner bills it to an A/B MAC, whose table allows
    // one here, and a hospital on its own claim, by its own table. An item that a supplier may bill keeps the supplier's.
    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    [InlineData(Lens, "nonFacility", 1, null, false)]
    [InlineData(Lens, null, 1, null, true)]
    [InlineData(Lens, "nonFacility", 2, "2 units of V2630 on one line are more than the 1 allowed", false)]
    [InlineData(Lens, "outpatientHospital", 2, null, false)]
    [InlineData(Lens, "outpatientHospital", 3, "3 units of V2630 on one line are more than the 2 allowed", false)]
    [InlineData(Cane, "nonFacility", 1, "1 unit of E0100 on one line is more than the 0 allowed", false)]
    [InlineData(Strips, "nonFacility", 2, null, false)]
    public void A_supplier_limit_of_none_leaves_a_practitioners_item_to_the_practitioner_limit(string code, string? setting, int units, string? denied, bool assumed)
    {
        var data = World
            .WithEdits(practitioner: Limits(false, (Lens, 1, 1), (Cane, 0, 1), (Strips, 1, 1)), supplier: Limits(false, (Lens, 0, 1), (Cane, 0, 1), (Strips, 2, 1)))
            .WithHospitalEdits(limits: Limits(false, (Lens, 2, 1)));
        var estimate = Estimate(Item(code, code == Lens ? [] : ["NU"]) with { Setting = setting, Units = units }, data);
        var mue = Check(estimate, "common.mue");
        Assert.Equal(denied is not null, mue.Findings.Any(f => f.Reason.Code == ReasonCodes.MueLineDenied));
        Assert.Contains(denied ?? "No published edit", Assert.Single(mue.Findings).Reason.Text, StringComparison.Ordinal);

        // No hospital data is loaded, so a hospital's line has no amount.
        if (setting != "outpatientHospital")
        {
            Assert.Equal(denied is not null, estimate.Show()[1] == "0.00");
        }

        Assert.Equal(assumed, mue.Reasons.Any(r => r.Code == ReasonCodes.MueTableAssumed));
    }

    // CMS's list of who takes each code leaves an implant out, so no DME MAC does, though the supplier table has no row for it.
    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    [InlineData("nonFacility", 4, null)]
    [InlineData("nonFacility", 5, "5 units of L8606 on one line are more than the 4 allowed")]
    [InlineData(null, 5, "5 units of L8606 on one line are more than the 4 allowed")]
    public void An_implant_no_supplier_bills_is_held_to_the_practitioner_limit(string? setting, int units, string? denied)
    {
        var data = World.WithEdits(practitioner: Limits(false, (Implant, 4, 1)), supplier: Limits(false, (Cane, 1, 1)));
        var estimate = Estimate(Item(Implant) with { Setting = setting, Units = units }, data);
        var mue = Check(estimate, "common.mue");
        Assert.Equal(denied is not null, estimate.Show()[1] == "0.00");
        Assert.Contains(denied ?? "No published edit", Assert.Single(mue.Findings).Reason.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(mue.Reasons, r => r.Code == ReasonCodes.MueTableAssumed);
    }

    // Chapter 20, 110.2: a hospital's claim, 85X included, goes to an A/B MAC, which has the hospital limits. Equipment that is
    // not implanted (status indicator Y) goes to a DME MAC whoever supplies it.
    [Theory]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    [InlineData(null, 2, null)]
    [InlineData(null, 3, "3 units of V2630 on one line are more than the 2 allowed")]
    [InlineData("A", 3, "3 units of V2630 on one line are more than the 2 allowed")]
    [InlineData("Y", 3, null)]
    [InlineData("Y", 5, "5 units of V2630 on one line are more than the 4 allowed")]
    public void An_item_from_a_critical_access_hospital_is_held_to_the_hospital_limit(string? indicator, int units, string? denied)
    {
        var data = (World with
        {
            Opps = Dataset("opps", Release(new OppsRelease((indicator is null ? [] : new Dictionary<string, OppsRate> { [Lens] = new(indicator, null, null, null, null, null, Row("rate_opps", 2)) }).ToFrozenDictionary()))),
        }).WithEdits(practitioner: Limits(false, (Lens, 1, 1)), supplier: Limits(false, (Lens, 4, 1))).WithHospitalEdits(limits: Limits(false, (Lens, 2, 1)));
        var estimate = Estimate(Item(Lens) with { Setting = "criticalAccessHospital", Units = units }, data);
        Assert.Contains(denied ?? "No published edit", Assert.Single(Check(estimate, "common.mue").Findings).Reason.Text, StringComparison.Ordinal);
    }

    // CMS publishes these fees in some of a year's releases: with none loaded, the estimate says which data is missing.
    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "dmepos.nutrition")]
    public void Without_the_years_fees_for_nutrition_the_line_says_so()
    {
        var code = "B4149";
        LineEstimate Without(params (string Code, string Key, EquipmentPrices Prices)[] items) => Estimate(Item(code), World with
        {
            Codes = Dataset("hcpcs", Release(new CodeSet([Code(code, pricing: "39")], [Code("NU")]))),
            Equipment = Dataset("dmepos", Release(new EquipmentRelease(Build(items), World.Equipment.Releases[0].Data.Areas))),
        });
        var reason = Without(Item(Cane, "NU", "IN", 10)).Amounts[AmountKind.FeeSchedule].Reason!;
        Assert.Equal(ReasonCodes.NoDataForDate, reason.Code);
        Assert.Contains("parenteral and enteral nutrition", reason.Text, StringComparison.Ordinal);
    }

    // The fees set in January serve the year's later releases, and the estimate cites the release they were published in.
    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Rule", "dmepos.nutrition")]
    public void A_fee_from_an_earlier_release_of_the_year_cites_that_release()
    {
        var january = new LoadedRelease(Guid.NewGuid(), "January release", [Span("2026-01-01", "2026-04-01")]);
        var (_, key, prices) = Item(Formula, string.Empty, "PE", 1.20m);
        var carried = new EquipmentPrices { Category = "PE", States = prices.States.Values.Select(p => p with { PublishedIn = january }).ToFrozenDictionary(p => p.Area), Areas = prices.Areas };
        var estimate = Estimate(Item(Formula), World with { Equipment = Dataset("dmepos", Release(new EquipmentRelease(Build((Formula, key, carried)), World.Equipment.Releases[0].Data.Areas), Span("2026-07-01", "2026-10-01"))) });
        Assert.Equal("1.20", estimate.Show()[0]);
        var source = Assert.IsType<RowSource>(estimate.Trace[0].Inputs[0].Source);
        Assert.Equal(("January release", On("2026-01-01")), (source.ReleaseName, source.Effective!.Value.From));
        Assert.Equal("January release", estimate.Facts.RateSource!.Release);
    }

    [Fact]
    [Trait("Req", "PS-03")]
    public void Contractor_priced_item_is_not_estimated() =>
        Assert.Equal(ReasonCodes.ContractorPriced, PricingEngine.Standard.Price(Request(Item("E1399", "NU")), World).Requested.Line().Unavailable!.Code);

    // 42 CFR 414.229(b)(2) and (b)(3): the fee for months 1 to 3, then 75 percent of it (7.5 of 10 percent of the purchase
    // price), or 40 percent for power wheelchairs (6 of 15 percent); (f)(1): 13 months in all.
    [Theory]
    [Trait("Rule", "dmepos.capped-rental")]
    [InlineData(Bed, 1, "", "100.00")]
    [InlineData(Bed, 3, "", "100.00")]
    [InlineData(Bed, 4, "", "75.00")]
    [InlineData(Bed, 13, "", "75.00")]
    [InlineData(Bed, null, "KH", "100.00")]
    [InlineData(Bed, null, "KI", "100.00")]
    [InlineData(Bed, null, "KJ", "75.00")]
    [InlineData(Bed, 12, "KJ", "75.00")]
    [InlineData(Bed, 3, "KU", "120.00")]
    [InlineData(Bed, 4, "KU", "90.00")]
    [InlineData(PowerChair, 3, "", "200.00")]
    [InlineData(PowerChair, 4, "", "80.00")]
    [InlineData(ComplexChair, 4, "", "60.00")]
    [InlineData(Cane, 4, "", "2.00")]
    [InlineData(Bed, 2, "KH", "100.00")]
    [InlineData(Bed, 1, "KI", "100.00")]
    [InlineData(Bed, 4, "KI", ReasonCodes.InputInvalid)]
    [InlineData(Bed, 3, "KJ", ReasonCodes.InputInvalid)]
    [InlineData(Bed, null, "KH KI", ReasonCodes.ModifiersConflict)]
    public void Rent_falls_after_the_third_month(string code, int? month, string modifiers, string expected)
    {
        var estimate = Estimate(Item(code, ["RR", .. modifiers.Split(' ', StringSplitOptions.RemoveEmptyEntries)]) with { RentalMonth = month });
        Assert.Equal(expected, estimate.Show()[0]);
        Assert.Equal(expected, estimate.Show()[1]);
    }

    [Fact]
    [Trait("Req", "ENG-07")]
    [Trait("Req", "PS-05")]
    [Trait("Rule", "dmepos.capped-rental")]
    public void Rent_without_a_month_is_incomplete()
    {
        var estimate = Estimate(Item(Bed, "RR"));
        Assert.Equal(["100.00", ReasonCodes.MissingInput, ReasonCodes.MissingInput, ReasonCodes.MissingInput], estimate.Show());
        Assert.Contains(ReasonCodes.FirstRentalMonths, estimate.Facts.Labels.Codes());
        Assert.Contains(estimate.Attention, a => a.NextSteps.Contains(new NextStep(NextAction.EnterInput, "rentalMonth")));
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "dmepos.capped-rental")]
    public void Rent_ends_after_thirteen_months()
    {
        var estimate = Estimate(Item(Bed, "RR") with { RentalMonth = 14 });
        Assert.Equal([ReasonCodes.RentalEnded, ReasonCodes.RentalEnded, "0.00", ReasonCodes.PatientResponsibilityUnknown], estimate.Show());
    }

    // 42 CFR 414.226(a)(1): oxygen equipment's rent is paid for at most 36 months of continuous use.
    [Theory]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "dmepos.oxygen-rental")]
    [InlineData(36, "80.00")]
    [InlineData(37, ReasonCodes.RentalEnded)]
    public void Oxygen_equipment_rent_ends_after_thirty_six_months(int month, string fee)
    {
        Assert.Equal(fee, Estimate(Item(Concentrator, "RR") with { RentalMonth = month }).Show()[0]);
    }

    // A52514, Oxygen contents: "No payment can be made for oxygen contents in a month in which payment is made for
    // stationary equipment." A rent billed on August 10 covers the month to September 10; its 37th month is not paid.
    [Theory]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "dmepos.oxygen-contents")]
    [InlineData(Concentrator, 0, null, ReasonCodes.MedicareDoesNotPay)]
    [InlineData("E0424", 30, 36, ReasonCodes.MedicareDoesNotPay)]
    [InlineData(Concentrator, 31, null, "70.00")]
    [InlineData(Concentrator, 0, 37, "70.00")]
    [InlineData(Portable, 0, null, "70.00")]
    public void Oxygen_contents_are_not_paid_in_a_month_the_stationary_equipment_is_rented(string equipment, int days, int? month, string allowed)
    {
        var result = PricingEngine.Standard.Price(Request(Rental("1", equipment, string.Empty, Day) with { RentalMonth = month }, Item("E0441") with { Id = "2", DateOfService = Day.AddDays(days) }), World);
        Invariants.Hold(result);
        var contents = result.Requested.Estimate("2");
        Assert.Equal(["70.00", allowed], contents.Show()[..2]);
        var alone = PricingEngine.Standard.Price(Request(Rental("1", equipment, string.Empty, Day) with { RentalMonth = month }), World);
        Assert.Equal(alone.Requested.Estimate("1").Show()[1], result.Requested.Estimate("1").Show()[1]);
        var check = Check(contents, "dmepos.oxygen-contents");
        Assert.Equal(allowed == ReasonCodes.MedicareDoesNotPay ? (CheckStatus.Checked, null) : (CheckStatus.Skipped, ReasonCodes.RequiresClaimHistory), (check.Status, check.Reasons.Count > 0 ? check.Reasons[0].Code : null));
    }

    // A52514 withholds the contents only "in a month in which payment is made for stationary equipment": a rent that
    // cannot be estimated, for conflicting modifiers or a missing ZIP code, says nothing either way.
    [Theory]
    [Trait("Req", "EDI-07")]
    [Trait("Rule", "dmepos.oxygen-contents")]
    [InlineData(true)]
    [InlineData(false)]
    public void Oxygen_contents_beside_a_rent_that_cannot_be_estimated_are_withheld(bool conflict)
    {
        var rental = conflict ? Item(Concentrator, "RR", "NU") : Item(Concentrator, "RR") with { Zip = null };
        var result = PricingEngine.Standard.Price(Request(rental, Item("E0441") with { Id = "2" }), World);
        Invariants.Hold(result);
        Assert.DoesNotContain(result.Requested.Line("1").Estimates, e => decimal.TryParse(e.Show()[1], out _));
        var contents = result.Requested.Estimate("2");
        Assert.Equal(ReasonCodes.LinkedLineUnavailable, contents.Show()[1]);
        Assert.DoesNotContain(contents.Checks, c => c.Rule == "dmepos.oxygen-contents" && c.Status == CheckStatus.Checked);
    }

    // The rent does not depend on the contents, so a mistake on their line leaves it as it is.
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Rule", "dmepos.oxygen-contents")]
    public void A_rent_beside_oxygen_contents_that_cannot_be_estimated_stands()
    {
        var alone = Estimate(Item(Concentrator, "RR"));
        var result = PricingEngine.Standard.Price(Request(Item(Concentrator, "RR"), Item("E0441") with { Id = "2", Units = 2 }), World);
        Invariants.Hold(result);
        Assert.Equal(alone.Show()[..2], result.Requested.Estimate("1").Show()[..2]);
        Assert.Equal(ReasonCodes.InputInvalid, result.Requested.Estimate("2").Show()[1]);
    }

    // A52514, Oxygen contents: "No more than 1 unit of service (UOS) for stationary contents and/or 1 UOS for portable
    // contents per month are billable." A unit is a month's supply, billed on the equipment's anniversary date.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "dmepos.oxygen-contents")]
    public void Oxygen_contents_are_billed_one_unit_a_month_of_each_kind()
    {
        var two = Estimate(Item("E0441") with { Units = 2 });
        Assert.Equal(ReasonCodes.InputInvalid, two.Show()[0]);
        Assert.Equal("The number of units is not valid: Medicare pays for 1 unit of stationary oxygen contents a month.", two.Amounts[AmountKind.Allowed].Reason!.Text);

        // Gaseous and liquid stationary contents are one kind; portable contents another.
        var result = PricingEngine.Standard.Price(Request(Item("E0441"), Item("E0442") with { Id = "2", DateOfService = Day.AddDays(20) }, Item("E0443") with { Id = "3" }, Item("E0442") with { Id = "4", DateOfService = Day.AddDays(20).AddMonths(1) }), World);
        Invariants.Hold(result);
        Assert.Equal(["70.00", ReasonCodes.InputInvalid, "30.00", "75.00"], [.. result.Requested!.Lines.Select(l => l.Estimates[0].Show()[0])]);
        Assert.Equal("This line is not valid: line 1 bills stationary oxygen contents for a month this line falls in, and Medicare pays for 1 unit a month.", result.Requested.Estimate("2").Amounts[AmountKind.Allowed].Reason!.Text);
    }

    // Only a rent includes the contents: stationary equipment billed otherwise leaves them to claims history.
    [Fact]
    [Trait("Rule", "dmepos.oxygen-contents")]
    public void Oxygen_contents_beside_stationary_equipment_not_rented_are_priced()
    {
        var result = PricingEngine.Standard.Price(Request(Item(Concentrator, "NU"), Item("E0441") with { Id = "2" }), World);
        Assert.Equal("70.00", result.Requested.Estimate("2").Show()[1]);
    }

    // Standard power wheelchairs and groups 1 to 3 in the October 2026 HCPCS file. Group 4 has no amounts in the fee schedule.
    [Theory]
    [Trait("Rule", "dmepos.capped-rental")]
    [InlineData("K0009", "112.50")]
    [InlineData("K0010", "60.00")]
    [InlineData("K0012", "60.00")]
    [InlineData("K0813", "60.00")]
    [InlineData("K0864", "60.00")]
    [InlineData("K0868", "112.50")]
    public void Power_wheelchairs_are_known_by_their_codes(string code, string expected) => Assert.Equal(expected, Fee(Item(code, "RR") with { RentalMonth = 4 }));

    // 15 percent of the purchase amount is the monthly fee, so 150 / 0.15 = 1000.
    [Theory]
    [Trait("Rule", "dmepos.wheelchair-purchase")]
    [InlineData(ComplexChair, "1000.00")]
    [InlineData("K0829", ReasonCodes.OtherModifiersPublished)]
    [InlineData("K0831", ReasonCodes.OtherModifiersPublished)]
    [InlineData("K0835", "1000.00")]
    [InlineData("K0843", "1000.00")]
    [InlineData("K0848", "1000.00")]
    [InlineData("K0864", "1000.00")]
    [InlineData("K0868", ReasonCodes.OtherModifiersPublished)]
    [InlineData(PowerChair, ReasonCodes.OtherModifiersPublished)]
    public void Only_a_complex_power_wheelchair_can_be_bought(string code, string expected) => Assert.Equal(expected, Fee(Item(code, "NU")));

    // Claims Processing Manual, chapter 20, 130.6: half below 1 liter a minute, half as much again above 4. Where the fee
    // file publishes the flow row itself, its amount is taken as published.
    [Theory]
    [Trait("Rule", "dmepos.oxygen-flow")]
    [InlineData(Concentrator, "QE", "40.00")]
    [InlineData(Concentrator, "QA", "40.00")]
    [InlineData(Concentrator, "QG", "120.00")]
    [InlineData("E0439", "QG", "120.00")]
    [InlineData("E1391", "QG", "120.00")]
    [InlineData("E0424", "QG", "125.00")]
    [InlineData("E0424", "QE", "40.00")]
    [InlineData(Concentrator, "QR", "120.00")]
    [InlineData(Concentrator, "QF", "130.00")]
    [InlineData(Concentrator, "QE QG", ReasonCodes.ModifiersConflict)]
    [InlineData(Portable, "QG", ReasonCodes.NotImplementedInRelease)]
    [InlineData(Portable, "", "20.00")]
    public void Oxygen_flow_changes_the_amount(string code, string modifiers, string expected) =>
        Assert.Equal(expected, Fee(Item(code, ["RR", .. modifiers.Split(' ', StringSplitOptions.RemoveEmptyEntries)])));

    // Chapter 20, 130.6: with portable equipment in the same 30 days, QF or QB on both; anything else is returned.
    [Theory]
    [Trait("Req", "ENG-03")]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "dmepos.portable-oxygen")]
    [InlineData("QG", "", 0, false)]
    [InlineData("QR", "", 0, false)]
    [InlineData("QG", "QF", 0, false)]
    [InlineData("QF", "", 0, false)]
    [InlineData("", "QF", 0, false)]
    [InlineData("QG", "", 30, false)]
    [InlineData("QG", "", -30, false)]
    [InlineData("QG", "", 31, true)]
    [InlineData("QF", "QF", 0, true)]
    [InlineData("QE", "", 0, true)]
    [InlineData("", "", 0, true)]
    public void High_flow_and_portable_oxygen_are_not_both_paid(string stationary, string portable, int days, bool paid)
    {
        var result = PricingEngine.Standard.Price(Request(Rental("1", Concentrator, stationary, Day), Rental("2", Portable, portable, Day.AddDays(days)), Item(Cane, "NU") with { Id = "3" }), World);
        Invariants.Hold(result);
        foreach (var id in new[] { "1", "2" })
        {
            var estimate = result.Requested.Estimate(id);
            Assert.Equal(paid, estimate.Show().All(a => a != ReasonCodes.LinesConflict));
            Assert.Equal(!paid, estimate.Show().All(a => a == ReasonCodes.LinesConflict));
        }

        Assert.Equal("10.00", result.Requested.Estimate("3").Show()[0]);
        Assert.Equal(paid, result.Requested.Total(AmountKind.FeeSchedule).Lines.Excluded.Count == 0);
    }

    // The flow changes from one month to the next: each month's lines agree with each other.
    [Theory]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "dmepos.portable-oxygen")]
    [InlineData("", "QF", true)]
    [InlineData("QF", "", true)]
    [InlineData("QF", "QF", true)]
    [InlineData("QG", "QF", false)]
    public void Oxygen_flow_may_change_between_months(string first, string second, bool paid)
    {
        var result = PricingEngine.Standard.Price(
            Request(
                Rental("1", Concentrator, first, Day),
                Rental("2", Portable, first == "QG" ? "" : first, first == "QG" ? Day.AddDays(60) : Day),
                Rental("3", Concentrator, second, Day.AddDays(30)),
                Rental("4", Portable, second, Day.AddDays(30))),
            World);
        Invariants.Hold(result);
        Assert.Equal(paid ? [] : ["1", "4"], Conflicts(result));
    }

    [Fact]
    [Trait("Rule", "dmepos.portable-oxygen")]
    public void Oxygen_lines_go_with_the_nearest_that_agrees()
    {
        // Line 3 is nearer to line 2, though line 1 has no other.
        Assert.Empty(Conflicts(PricingEngine.Standard.Price(Request(Rental("1", Concentrator, "", Day), Rental("2", Portable, "QF", Day.AddDays(30)), Rental("3", Concentrator, "QF", Day.AddDays(30))), World)));
        Assert.Empty(Conflicts(PricingEngine.Standard.Price(Request(Rental("1", Portable, "", Day), Rental("2", Concentrator, "QF", Day.AddDays(30)), Rental("3", Portable, "QF", Day.AddDays(30))), World)));

        // Lines 2 and 3 are as near to each other as to the lines they agree with.
        Assert.Empty(Conflicts(PricingEngine.Standard.Price(
            Request(Rental("1", Concentrator, "QF", Day), Rental("2", Portable, "QF", Day.AddDays(15)), Rental("3", Concentrator, "", Day.AddDays(30)), Rental("4", Portable, "", Day.AddDays(45))), World)));
    }

    // Billed for the same month on different days.
    [Theory]
    [Trait("Rule", "dmepos.portable-oxygen")]
    [InlineData("QF", "", 10, false)]
    [InlineData("", "QF", -10, false)]
    [InlineData("QF", "QF", 10, true)]
    [InlineData("QF", "", 31, true)]
    public void Oxygen_lines_nearest_in_date_agree(string stationary, string portable, int days, bool paid)
    {
        var result = PricingEngine.Standard.Price(Request(Rental("1", Concentrator, stationary, Day), Rental("2", Portable, portable, Day.AddDays(days))), World);
        Assert.Equal(paid ? [] : ["1", "2"], Conflicts(result));
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "dmepos.portable-oxygen")]
    public void Only_oxygen_lines_that_contradict_each_other_are_linked()
    {
        LineRequest[] lines =
        [
            Rental("1", Concentrator, "QG", Day), Rental("2", Portable, "", Day),
            Rental("3", Concentrator, "QG", Day.AddDays(100)), Rental("4", Portable, "", Day.AddDays(100)),
        ];
        var result = PricingEngine.Standard.Price(Request(lines), World);
        Invariants.Hold(result);
        Assert.StartsWith("Lines 1 and 2 cannot", result.Requested.Estimate("1").Amounts[AmountKind.FeeSchedule].Reason!.Text, StringComparison.Ordinal);
        Assert.StartsWith("Lines 3 and 4 cannot", result.Requested.Estimate("4").Amounts[AmountKind.FeeSchedule].Reason!.Text, StringComparison.Ordinal);
        Assert.Empty(result.Requested.Estimate("1").Trace);

        // What one pair lacks is nothing to the other.
        result = PricingEngine.Standard.Price(Request([.. lines[..3], lines[3] with { Zip = null }]), World);
        Invariants.Hold(result);
        Assert.Equal(["1", "2"], Conflicts(result));
        Assert.Equal(ReasonCodes.LinkedLineUnavailable, result.Requested.Estimate("3").Show()[1]);

        // On the same day, each portable unit goes with the stationary one.
        result = PricingEngine.Standard.Price(Request(Rental("1", Concentrator, "QF", Day), Rental("2", Portable, "QF", Day), Rental("3", Portable, "", Day)), World);
        Assert.Equal(["1", "3"], Conflicts(result));

        // Through another line: 1 and 3 are 40 days apart, and 2 is between them.
        result = PricingEngine.Standard.Price(Request(Rental("1", Concentrator, "QG", Day), Rental("2", Portable, "", Day.AddDays(20)), Rental("3", Concentrator, "QG", Day.AddDays(40))), World);
        Assert.StartsWith("Lines 1, 2 and 3 cannot", result.Requested.Estimate("3").Amounts[AmountKind.FeeSchedule].Reason!.Text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "dmepos.portable-oxygen")]
    public void Portable_oxygen_without_data_for_its_date_still_counts()
    {
        var data = World with { Equipment = Dataset("dmepos", World.Equipment.Releases[0] with { Serves = [Span("2025-01-01", "2026-07-01")] }) };
        var (june, july) = (On("2026-06-20"), On("2026-07-05"));
        var result = PricingEngine.Standard.Price(Request(Rental("1", Concentrator, "QG", june), Rental("2", Portable, "", july)), data);
        Invariants.Hold(result);
        Assert.Equal(["120.00", ReasonCodes.LinkedLineUnavailable], result.Requested.Estimate("1").Show()[..2]);

        result = PricingEngine.Standard.Price(Request(Rental("1", Concentrator, "QG", july), Rental("2", Portable, "", july)).Accept("2026-06-30", "1"), data);
        Invariants.Hold(result);
        Assert.Equal(["120.00", ReasonCodes.LinkedLineUnavailable], result.Provisional.Estimate("1").Show()[..2]);
    }

    [Fact]
    [Trait("Req", "EXP-08")]
    [Trait("Req", "PS-05")]
    [Trait("Rule", "dmepos.portable-oxygen")]
    public void Portable_oxygen_on_other_claims_is_not_seen()
    {
        var check = Check(Estimate(Item(Concentrator, "RR", "QG")), "dmepos.portable-oxygen");
        Assert.Equal((CheckStatus.PartiallyChecked, ReasonCodes.RequiresClaimHistory), (check.Status, check.Reasons[0].Code));
        Assert.Equal(CheckStatus.PartiallyChecked, Check(Estimate(Item(Portable, "RR")), "dmepos.portable-oxygen").Status);
        Assert.Equal(CheckStatus.PartiallyChecked, Check(Estimate(Item(Concentrator, "RR", "QF")), "dmepos.portable-oxygen").Status);
        Assert.DoesNotContain(Estimate(Item(Concentrator, "RR")).Checks, c => c.Rule == "dmepos.portable-oxygen");
    }

    // CMS's October 2026 file pairs KE with NU, RR and UE for A4636, beside each alone, and has KF with each for E0747 but none
    // alone: the line asks for the fewest modifiers that give an amount, and each choice is one or two modifiers, never "KE NU".
    [Theory]
    [Trait("Req", "RES-04")]
    [Trait("Rule", "dmepos.modifiers")]
    [InlineData("A4636", "", "Enter modifier NU (new), RR (rental) or UE (used).")]
    [InlineData("A4636", "KE", "Enter modifier NU (new), RR (rental) or UE (used).")]
    [InlineData("A4636", "KX", "Enter modifier NU (new), RR (rental) or UE (used).")]
    [InlineData("A4636", "NU", "10.00")]
    [InlineData("A4636", "KE NU", "9.00")]
    [InlineData("A4636", "NU KE", "9.00")]
    [InlineData("A4636", "KE KE NU", "9.00")]
    [InlineData("E0747", "", "Enter modifier KF (FDA class III device) with NU (new), RR (rental) or UE (used).")]
    [InlineData("E0747", "NU", "Enter modifier KF (FDA class III device).")]
    [InlineData("E0747", "KF", "Enter modifier NU (new), RR (rental) or UE (used).")]
    [InlineData("E0747", "KF RR", "20.00")]
    public void Modifiers_a_line_lacks_are_asked_for_one_by_one(string code, string modifiers, string expected)
    {
        var rates = Build([
            .. Conditions.Select(c => Item("A4636", c, "IN", 10)),
            .. Conditions.Select(c => Item("A4636", $"KE {c}", "IN", 9)),
            .. Conditions.Select(c => Item("E0747", $"KF {c}", "IN", 20)),
        ]);
        var release = World.Equipment.Releases[0];
        var world = World with
        {
            Codes = Dataset("hcpcs", Release(new CodeSet(rates.Items.Keys.Select(c => Code(c)), Conditions.Concat(["KE", "KF", "KX"]).Select(m => Code(m))))),
            Equipment = Dataset("dmepos", Release(new EquipmentRelease(rates, release.Data.Areas))),
        };
        var line = Item(code, modifiers.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var fee = Estimate(line, world).Amounts[AmountKind.FeeSchedule];
        Assert.Equal(expected, fee.Reason?.Text ?? fee.Show());
        var choices = PricingEngine.Standard.Inputs(line, world).Inputs[0].Choices;
        Assert.Equal(code == "A4636" ? ["NU", "RR", "UE", "KE NU", "KE RR", "KE UE"] : ["KF NU", "KF RR", "KF UE"], choices);
    }

    // A line with a modifier the item has no amount for says which ones it has.
    [Fact]
    [Trait("Req", "RES-04")]
    [Trait("Rule", "dmepos.modifiers")]
    public void What_the_price_list_has_is_said_beside_what_it_does_not()
    {
        Assert.Equal("Medicare's price list has E0250 with RR (rental), not with NU (new).", Estimate(Item(Bed, "NU")).Amounts[AmountKind.FeeSchedule].Reason!.Text);
        Assert.Equal("Medicare's price list has E0720 with NU (new) or RR (rental), not with UE (used).", Estimate(Item(Stimulator, "UE")).Amounts[AmountKind.FeeSchedule].Reason!.Text);
    }

    // dmepos.md, open question 1: the file has a rural amount alone, so a line elsewhere has none, and says so.
    [Fact]
    [Trait("Req", "PS-03")]
    [Trait("Rule", "dmepos.location")]
    public void An_amount_for_rural_places_alone_is_not_given_elsewhere()
    {
        var world = World with
        {
            Codes = Dataset("hcpcs", Release(new CodeSet([Code(Cane)], [Code("KE"), Code("NU")]))),
            Equipment = Dataset("dmepos", Release(new EquipmentRelease(Build([Item(Cane, "KE NU", "IN", null, 14, gapFill: true)]), World.Equipment.Releases[0].Data.Areas))),
        };
        Assert.Equal("14.00", Estimate(Item(Cane, "KE", "NU") with { Zip = RuralZip }, world).Amounts[AmountKind.FeeSchedule].Show());
        Assert.Equal(ReasonCodes.RuralAmountOnly, Estimate(Item(Cane, "KE", "NU"), world).Amounts[AmountKind.FeeSchedule].Reason!.Code);
    }

    // RVU file layout, attachment A, status P: a supply is part of a visit, or else "excluded from the fee schedule (i.e.,
    // colostomy supplies) and should be paid under the other payment provision of the Act".
    [Theory]
    [Trait("Req", "PS-08")]
    [Trait("Rule", "physician-fee-schedule.status")]
    [InlineData(Strips, "P", "dmepos")]
    [InlineData(Strips, "N", "physician-fee-schedule dmepos")]
    [InlineData("E1399", "P", "physician-fee-schedule")]
    public void A_supply_that_equipment_prices_is_not_also_a_part_of_a_visit(string code, string status, string systems)
    {
        var world = World with { Physician = Dataset("physician-fee-schedule", Release(new PhysicianRelease([(code, "", PhysicianTests.Rate(status, 0, 0, 0, 0))], [], []))) };
        var line = PricingEngine.Standard.Price(Request(Item(code, "NU")), world).Requested.Line();
        Assert.Equal(systems.Split(' '), line.Estimates.Select(e => e.System).Distinct().OrderDescending());
        Assert.Equal(systems == "dmepos", line.Estimates.Any(e => e.Facts.Labels.Codes().Contains(ReasonCodes.PartOfVisit)));
    }

    // Adding a modifier does not help a line whose own no set has: a bed is only rented, so NU is what is wrong.
    [Theory]
    [Trait("Req", "RES-04")]
    [InlineData("", true)]
    [InlineData("KU", true)]
    [InlineData("RR", true)]
    [InlineData("NU", false)]
    [InlineData("NU KU", false)]
    public void No_modifier_is_asked_for_beside_one_the_item_has_no_amount_for(string modifiers, bool asked) =>
        Assert.Equal(asked, PricingEngine.Standard.Inputs(Item(Bed, modifiers.Split(' ', StringSplitOptions.RemoveEmptyEntries)), World).Inputs[0].Required);

    // An item with an amount of its own beside those for a modifier lists the modifier alone, never an empty choice.
    [Fact]
    [Trait("Req", "MOD-02")]
    public void No_choice_of_modifiers_is_empty()
    {
        var world = World with
        {
            Equipment = Dataset("dmepos", Release(new EquipmentRelease(Build([Item("A4216", string.Empty, "OS", 0.5m), Item("A4216", "AU", "OS", 0.6m)]), World.Equipment.Releases[0].Data.Areas))),
        };
        var need = PricingEngine.Standard.Inputs(Item("A4216"), world).Inputs[0];
        Assert.False(need.Required);
        Assert.Equal(["AU"], need.Choices);
    }

    // Chapter 20, 30.1.2: 10 percent of the purchase price for each of 2 months.
    [Theory]
    [Trait("Rule", "dmepos.tens-rental")]
    [InlineData("RR", null, 1, "10.00")]
    [InlineData("RR", 1, 1, "10.00")]
    [InlineData("RR", 2, 1, "10.00")]
    [InlineData("RR KH", null, 1, "10.00")]
    [InlineData("RR KI", 2, 1, "10.00")]
    [InlineData("RR KI", null, 1, ReasonCodes.MissingInput)]
    [InlineData("RR KI", 1, 1, ReasonCodes.InputInvalid)]
    [InlineData("NU", 3, 1, "100.00")]
    [InlineData("RR KH KI", null, 1, ReasonCodes.ModifiersConflict)]
    [InlineData("RR", null, 2, "30.00")]
    [InlineData("RR", null, 3, "8.06")]
    [InlineData("NU", null, 1, "100.00")]
    [InlineData("UE", null, 1, ReasonCodes.OtherModifiersPublished)]
    public void Nerve_stimulator_rents_for_a_tenth_of_its_price(string modifiers, int? month, int zip, string expected) =>
        Assert.Equal(expected, Fee(Item(Stimulator, modifiers.Split(' ')) with { RentalMonth = month, Zip = Zip(zip) }));

    // KI marks month 2 or month 3, and only the second is paid, so a job's review asks which.
    [Theory]
    [Trait("Req", "ENG-06")]
    [Trait("Rule", "dmepos.tens-rental")]
    [InlineData("RR", false)]
    [InlineData("RR KH", false)]
    [InlineData("RR KI", true)]
    public void The_month_of_a_nerve_stimulator_is_required_with_KI(string modifiers, bool required) =>
        Assert.Equal(required, PricingEngine.Standard.Inputs(Item(Stimulator, modifiers.Split(' ')), World).Inputs.Single(i => i.Input == "rentalMonth").Required);

    [Fact]
    [Trait("Req", "ENG-06")]
    [Trait("Rule", "dmepos.tens-rental")]
    public void Nerve_stimulator_rents_for_two_months()
    {
        var third = Estimate(Item(Stimulator, "RR") with { RentalMonth = 3 });
        Assert.Equal("0.00", third.Amounts[AmountKind.MedicarePayment].Show());
        Assert.Contains(third.Attention, a => a.Reason.Text == "Medicare pays rent for at most 2 months.");
        Assert.Equal("16.12", Fee(Item(Stimulator, "RR") with { Zip = AreaZip, Units = 2 }));
        Assert.Equal(ReasonCodes.InputInvalid, Fee(Item(Stimulator, "RR") with { Units = 3 }));
        Assert.Equal(ReasonCodes.InputInvalid, Fee(Item(Stimulator, "RR") with { Units = 2, RentalMonth = 2 }));
        Assert.Equal("300.00", Fee(Item(Stimulator, "NU") with { Units = 3 }));
        Assert.Equal("$100.00 × 10%", Estimate(Item(Stimulator, "RR")).Trace.Single(s => s.Rule == "dmepos.tens-rental").Substituted);
        Assert.NotEqual(AmountStatus.Unavailable, Estimate(Item(Stimulator, "RR")).Amounts[AmountKind.Allowed].Status);

        var inputs = PricingEngine.Standard.Inputs(Item(Stimulator, "RR"), World).Inputs;
        Assert.Equal(["NU", "RR"], inputs[0].Choices);
        Assert.False(inputs.Single(i => i.Input == "rentalMonth").Required);
        // Nothing else rents for a share of its price.
        Assert.Equal(ReasonCodes.OtherModifiersPublished, Fee(Item("E0112", "RR")));
        Assert.Equal(["NU"], PricingEngine.Standard.Inputs(Item("E0112", "NU"), World).Inputs[0].Choices);
        Assert.Equal("Enter modifier NU (new) or RR (rental).", Estimate(Item(Stimulator)).Amounts[AmountKind.FeeSchedule].Reason!.Text);
    }

    [Fact]
    [Trait("Req", "ENG-04")]
    [Trait("Rule", "dmepos.units")]
    public void Amounts_are_in_cents()
    {
        var estimate = Estimate(Item("A4216") with { Units = 0.333m });
        Assert.Equal(0.17m, estimate.Amounts[AmountKind.FeeSchedule].Value);
        Assert.True(estimate.Trace.Single(s => s.Rule == "dmepos.units").RoundedToCents);
    }

    [Fact]
    [Trait("Req", "CHG-01")]
    public void Charge_after_the_rental_ended_is_not_compared()
    {
        var review = Estimate(Item(Bed, "RR") with { RentalMonth = 14, Charge = 50 }).Facts.ChargeReview;
        Assert.Equal((ChargeStatus.NotCompared, ReasonCodes.RentalEnded), (review.Status, review.Reason.Code));
    }

    [Fact]
    [Trait("Req", "ADJ-09")]
    [Trait("Req", "CHG-01")]
    [Trait("Req", "CHG-03")]
    [Trait("Rule", "dmepos.lesser-of")]
    [Trait("Rule", "dmepos.units")]
    public void Lower_charge_caps_the_payment()
    {
        var estimate = Estimate(Item(Cane, "NU") with { Units = 2, Charge = 15 });
        Assert.Equal(["20.00", "15.00", "met 11.76, not met 0.00", "met 3.00, not met 15.00"], estimate.Show());
        Assert.Equal("lesser of $20.00 and $15.00", Assert.Single(estimate.Trace, s => s.Rule == "dmepos.lesser-of").Substituted);
        Assert.Equal("The charge is below the fee schedule amount. Medicare pays based on your charge.", estimate.Facts.ChargeReview.Reason.Text);
        Assert.Equal(-5, estimate.Facts.ChargeReview.Difference);
        Assert.Equal(["20.00", "20.00"], Estimate(Item(Cane, "NU") with { Units = 2, Charge = 25 }).Show()[..2]);
        Assert.Equal(["20.00", "20.00"], Estimate(Item(Cane, "NU") with { Units = 2, Charge = 0 }).Show()[..2]);
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "RES-04")]
    public void Missing_and_held_updates_are_told_apart()
    {
        var before = World with { Equipment = World.Equipment with { Releases = [World.Equipment.Releases[0] with { Serves = [Span("2026-01-01", "2026-07-01")] }] } };
        var line = Request(Item(Cane, "NU"));
        var missing = PricingEngine.Standard.Price(line, before).Requested.Line();
        Assert.Equal("Medicare's rates for 2026-08-10 are not loaded: The dmepos data.", missing.Estimates[0].Amounts[AmountKind.FeeSchedule].Reason!.Text);
        Assert.Equal([Span("2026-01-01", "2026-07-01")], missing.AvailableDates);

        var held = PricingEngine.Standard.Price(line, before with { Held = new Dictionary<string, DateOnly> { ["dmepos"] = On("2026-06-20") } }).Requested.Line();
        Assert.Equal("The latest update of this source is held, since 2026-06-20: The dmepos data.", held.Estimates[0].Amounts[AmountKind.FeeSchedule].Reason!.Text);

        // Between two releases is a gap, whatever is held after them.
        var gap = before with { Equipment = before.Equipment with { Releases = [.. before.Equipment.Releases, World.Equipment.Releases[0] with { Serves = [Span("2027-01-01", "2027-04-01")] }] }, Held = new Dictionary<string, DateOnly> { ["dmepos"] = On("2027-03-20") } };
        Assert.Equal(ReasonCodes.NoDataForDate, Estimate(Item(Cane, "NU"), gap).Show()[0]);

        // What could not be checked for want of data is not called unknown.
        Assert.Equal(ReasonCodes.NoDatasetForDateOrSetting, Check(missing.Estimates[0], "dmepos.modifiers").Reasons[0].Code);

        // A code no release has ever listed could be in the one that is missing.
        Assert.Equal(ReasonCodes.NoDataForDate, PricingEngine.Standard.Price(Request(Item("E0170", "NU")), before).Requested.Line().Unavailable!.Code);
        Assert.Equal(ReasonCodes.NoPaymentSystem, PricingEngine.Standard.Price(Request(Item("E0170", "NU")), World).Requested.Line().Unavailable!.Code);
    }

    // Without rates for the date of service, what the code needs is still asked for, since an estimate with earlier rates needs
    // it (ENG-12); it is not required, as it gives no amount on the date itself.
    [Fact]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "WS-02")]
    public void A_date_without_rates_still_asks_for_what_an_earlier_estimate_needs()
    {
        var world = World with { Equipment = Dataset("dmepos", Release(World.Equipment.Releases[0].Data, new DateRange(new DateOnly(2026, 1, 1), new DateOnly(2027, 4, 1)))) };
        var after = Item(Bed, "RR") with { DateOfService = new DateOnly(2027, 4, 6) };
        var inputs = PricingEngine.Standard.Inputs(after, world);
        Assert.False(Assert.Single(inputs.Inputs, i => i.Input == "rentalMonth").Required);
        Assert.True(Assert.Single(PricingEngine.Standard.Inputs(after with { DateOfService = new DateOnly(2027, 3, 1) }, world).Inputs, i => i.Input == "rentalMonth").Required);
        Assert.Contains(Assert.Single(PricingEngine.Standard.Price(Request(after), world).Offer!.Sets).Lines, l => l == after.Id);
    }

    // While files load for the first time, no answer says that there is no price, no such code or no edit: each says that
    // its files are still loading, and the result names what the claim waits for.
    [Fact]
    [Trait("Req", "ENG-14")]
    public void What_is_still_loading_is_never_called_missing_unknown_or_unpriced()
    {
        var cane = Request(Item(Cane, "NU"));
        var empty = World with { Equipment = World.Equipment with { Releases = [] }, Loading = new HashSet<string> { "dmepos" } };
        var result = PricingEngine.Standard.Price(cane, empty);
        Assert.Equal(ReasonCodes.StillLoading, result.Requested.Line().Unavailable?.Code ?? result.Requested.Line().Estimates[0].Amounts[AmountKind.FeeSchedule].Reason!.Code);
        Assert.Equal([ReasonCodes.StillLoading], result.Notes.Select(n => n.Code));
        Assert.Contains("The dmepos data", result.Notes[0].Text, StringComparison.Ordinal);
        Assert.Null(result.Offer);

        // A code on no list yet may be on one that is not in.
        var unlisted = Request(Item("E0170", "NU"));
        Assert.Equal(ReasonCodes.NoPaymentSystem, PricingEngine.Standard.Price(unlisted, World).Requested.Line().Unavailable!.Code);
        Assert.Equal(ReasonCodes.StillLoading, PricingEngine.Standard.Price(unlisted, World with { Loading = new HashSet<string> { "part-b-drugs" } }).Requested.Line().Unavailable!.Code);

        // Priced, but the edits that could change the claim are not in: the amount stands and the result says so. Files that
        // no line's payment system reads hold nothing back.
        var edits = PricingEngine.Standard.Price(cane, World with { SupplierUnitLimits = World.SupplierUnitLimits with { Releases = [] }, Loading = new HashSet<string> { "ncci-mue-dme-supplier", "asc-rule" } });
        Assert.NotNull(edits.Requested.Line().Estimates[0].Amounts[AmountKind.FeeSchedule].Value);
        Assert.Equal([ReasonCodes.StillLoading], edits.Notes.Select(n => n.Code));
        Assert.Empty(PricingEngine.Standard.Price(cane, World with { Loading = new HashSet<string> { "asc-rule" } }).Notes);
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    public void Place_is_a_base_input()
    {
        var without = World with { Places = Dataset<Places>("zip-locality") };
        Assert.Equal(ReasonCodes.NoDataForDate, Estimate(Item(Cane, "NU"), without).Show()[0]);
        Assert.Equal("8.00", Estimate(Item(Cane, "UE") with { Zip = null, State = "XX" }, without).Show()[0]);
    }

    [Fact]
    [Trait("Req", "ENG-06")]
    public void Inputs_follow_the_item()
    {
        string[] Inputs(LineRequest line) => [.. PricingEngine.Standard.Inputs(line, World).Inputs.Select(i => i.Required ? i.Input + "!" : i.Input)];
        Assert.Equal(["modifiers!", "zip!", "units", "charge", "deductible"], Inputs(Item(Cane)));
        Assert.Equal(["modifiers!", "zip!", "rentalMonth!", "units", "charge", "deductible"], Inputs(Item(Bed, "RR")));

        // A month modifier gives the rental month (KH is the first month).
        Assert.Equal(["modifiers!", "zip!", "rentalMonth", "units", "charge", "deductible"], Inputs(Item(Bed, "RR", "KH")));

        // A state alone prices an item only where the state has no rural amount and no former bidding area.
        Assert.Equal(["modifiers!", "zip", "units", "charge", "deductible"], Inputs(Item(Cane, "UE") with { Zip = null, State = "XX" }));
        Assert.Equal(["modifiers!", "zip!", "units", "charge", "deductible"], Inputs(Item(Cane, "NU") with { Zip = null, State = "XX" }));
        Assert.Equal(["units", "charge", "deductible"], Inputs(Item(Lens)));
        Assert.Equal(["NU", "RR"], PricingEngine.Standard.Inputs(Item(ComplexChair), World).Inputs[0].Choices);
        Assert.Equal(ReasonCodes.InputInvalid, PricingEngine.Standard.Inputs(Item(Cane) with { Zip = "12" }, World).Unavailable!.Code);
        Assert.Equal(["NU", "RR", "UE"], PricingEngine.Standard.Inputs(Item(Cane), World).Inputs[0].Choices);
    }

    [Fact]
    [Trait("Req", "WS-02")]
    public void Each_input_cites_the_rule_and_the_indicator_that_ask_for_it()
    {
        var inputs = PricingEngine.Standard.Inputs(Item(Bed, "RR"), World).Inputs;
        Assert.Equal(
            ["modifiers dmepos.modifiers", "zip dmepos.location", "rentalMonth dmepos.capped-rental", "units ", "charge dmepos.lesser-of", "deductible common.deductible"],
            inputs.Select(i => $"{i.Input} {i.Rule}"));

        // The rental month is asked for because the fee schedule file puts the item in the capped rental category.
        var indicator = inputs.Single(i => i.Input == "rentalMonth").Indicator!;
        Assert.Equal(("Category", "CR"), (indicator.Name, indicator.Value));
        var source = Assert.IsType<RowSource>(indicator.Source);
        Assert.Equal(("dmepos", "category"), (source.Dataset, source.Field));
        Assert.Equal(World.Equipment.Title, source.Title);
        Assert.NotNull(source.Effective);

        var stimulator = PricingEngine.Standard.Inputs(Item(Stimulator, "RR"), World).Inputs.Single(i => i.Input == "rentalMonth");
        Assert.Equal(("dmepos.tens-rental", "TE"), (stimulator.Rule, stimulator.Indicator!.Value));
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    public void Supplied_rate_needs_what_the_rules_need()
    {
        var rate = new SuppliedRate { Amount = 40, System = "dmepos" };
        PricingResult Priced(LineRequest line, string? state = "XX") => PricingEngine.Standard.Price(Request(line with { SuppliedRate = rate with { State = state } }), World);
        Assert.Equal("40.00", Priced(Item("E1399", "NU")).Supplied.Estimate().Show()[0]);
        Assert.Equal("dmepos.lesser-of", Priced(Item("E1399", "NU") with { Charge = 30 }).Supplied.Estimate().Trace.First(s => s.Operation == Operation.LesserOf).Rule);
        Assert.Contains(Priced(Item("E1399", "NU")).Supplied.Estimate().Checks, c => c.Rule == "common.mue");

        // It replaces a missing rate, not an input, a rule or another payment system.
        Assert.Equal(ReasonCodes.RateRulesMissing, Priced(Item(Cane, "NU") with { Zip = null }, null).RefusedRates["1"].Code);
        Assert.Equal(ReasonCodes.RateRulesMissing, Priced(Item(Cane, "NU") with { Zip = Zip(99) }, null).RefusedRates["1"].Code);
        Assert.Equal("The supplied rate was not used: Enter modifier NU (new), RR (rental) or UE (used).", Priced(Item(Cane)).RefusedRates["1"].Text);
        Assert.Equal("The supplied rate was not used: Modifiers NU (new) and RR (rental) cannot be used together. Keep only the one that applies.", Priced(Item(Cane, "NU", "RR")).RefusedRates["1"].Text);
        Assert.Equal(ReasonCodes.RateRulesMissing, Priced(Item(Bed, "NU")).RefusedRates["1"].Code);
        Assert.Equal(ReasonCodes.RateMismatch, Priced(Item("J0120")).RefusedRates["1"].Code);
        Assert.Equal("40.00", Priced(Item("E0112", "NU")).Supplied.Estimate().Show()[0]);

        // Nor may it get around the rules when the contractor prices the code.
        Assert.Equal("The supplied rate was not used: Modifiers NU (new) and UE (used) cannot be used together. Keep only the one that applies.", Priced(Item("E1399", "NU", "UE")).RefusedRates["1"].Text);
        Assert.Equal(ReasonCodes.RateRulesMissing, Priced(Item("E1399", "NU", "KJ")).RefusedRates["1"].Code);
        Assert.Equal(ReasonCodes.RateRulesMissing, Priced(Item("E1399", "MS")).RefusedRates["1"].Code);
        Assert.Equal("40.00", Priced(Item("B9998")).Supplied.Estimate().Show()[0]);
        Assert.Equal(ReasonCodes.MedicareDoesNotPay, Priced(Item("B9998", "BO")).Supplied.Estimate().Show()[1]);

        // Whether the rental of an item without a category is capped is unknown.
        Assert.Equal(ReasonCodes.RateRulesMissing, Priced(Item("E1399", "RR")).RefusedRates["1"].Code);
        Assert.Equal(ReasonCodes.RateMismatch, Priced(Item("E1399", "NU") with { Zip = Elsewhere }).RefusedRates["1"].Code);
    }

    private static string Zip(int number) => number.ToString("D5", CultureInfo.InvariantCulture);

    private static LineRequest Item(string code, params string[] modifiers) => new() { Id = "1", Code = code, Modifiers = modifiers, DateOfService = Day, Units = 1, Zip = Plain };

    private static LineRequest Rental(string id, string code, string modifier, DateOnly on) =>
        Item(code, [.. new[] { "RR", modifier }.Where(m => m.Length > 0)]) with { Id = id, DateOfService = on };

    // The lines withheld because they contradict others.
    private static string[] Conflicts(PricingResult result) =>
        [.. result.Requested!.Lines.Where(l => l.Estimates.Any(e => e.Show()[0] == ReasonCodes.LinesConflict)).Select(l => l.Line.Id)];

    private static LineEstimate Estimate(LineRequest line, Snapshot? data = null)
    {
        var result = PricingEngine.Standard.Price(Request(line), data ?? World);
        Invariants.Hold(result);
        return result.Requested.Estimate();
    }

    private static string Fee(LineRequest line) => Estimate(line).Show()[0];

    private static CheckResult Check(LineEstimate estimate, string rule) => Assert.Single(estimate.Checks, c => c.Rule == rule);

    private static (string Code, string Key, EquipmentPrices Prices) Item(
        string code, string modifiers, string category, decimal? fee, decimal? rural = null, decimal? area = null, decimal? mail = null, bool same = false, bool gapFill = false)
    {
        EquipmentPrice Price(string place, decimal? amount, string table, decimal? ruralAmount = null) => new(place, amount, ruralAmount, gapFill, Row(table, 1));
        return (code, EquipmentRates.Key(EquipmentRates.Split(modifiers)), new EquipmentPrices
        {
            Category = category,
            States = (mail is null ? new[] { Price("XX", fee, "rate_dme", rural), Price("YY", same ? fee : fee + 1, "rate_dme") } : []).ToFrozenDictionary(p => p.Area),
            Areas = (area is null ? Array.Empty<EquipmentPrice>() : [Price("Near, XX", area, "rate_dme_area")]).ToFrozenDictionary(p => p.Area),
            MailOrder = mail is null ? null : Price("Mail order", mail, "rate_dme_mail_order"),
        });
    }

    private static EquipmentRates Build(params (string Code, string Key, EquipmentPrices Prices)[] items) =>
        new(items.GroupBy(i => i.Code).ToFrozenDictionary(g => g.Key, g => g.ToFrozenDictionary(i => i.Key, i => i.Prices)));
}
