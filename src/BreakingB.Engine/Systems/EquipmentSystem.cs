using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>Durable medical equipment, prosthetics, orthotics and supplies (PS-DME). See docs/payment-systems/dmepos.md.</summary>
public sealed class EquipmentSystem : PaymentSystem
{
    internal const string CappedRental = "dmepos.capped-rental";
    internal const string FormerArea = "dmepos.former-area";
    internal const string LesserOf = "dmepos.lesser-of";
    internal const string Location = "dmepos.location";
    internal const string MailOrder = "dmepos.mail-order";
    internal const string Maintenance = "dmepos.maintenance";
    internal const string Modifiers = "dmepos.modifiers";
    internal const string NerveStimulatorRental = "dmepos.tens-rental";

    /// <summary>42 CFR 414.226(a)(1): oxygen equipment's rent is paid for at most 36 months of continuous use.</summary>
    internal const string OxygenRental = "dmepos.oxygen-rental";
    internal const string Nutrition = "dmepos.nutrition";
    internal const string OxygenContents = "dmepos.oxygen-contents";
    internal const string OxygenFlow = "dmepos.oxygen-flow";
    internal const string PortableOxygen = "dmepos.portable-oxygen";
    internal const string RentalHistory = "dmepos.rental-history";
    internal const string UnitsRule = "dmepos.units";
    internal const string WheelchairPurchase = "dmepos.wheelchair-purchase";

    private const int NerveStimulatorMonths = 2;
    private const int RentalMonths = 13;

    // Chapter 20, 30.7.1.
    private const int PumpMonths = 15;
    private const int OxygenMonths = 36;
    private const string Oxygen = "OX";
    private const string FrequentlyServiced = "FS";
    private const string KneeMotion = "E0935";
    private const string NerveStimulator = "TE";
    private const string NutritionIndicator = "39";
    private const string Rental = "RR";
    private const string ByMouth = "BO";

    private static readonly string[] Conditions = ["NU", Rental, "UE"];

    // What Medicare's modifier list calls them, in a word (HCPCS Level II).
    private static string Named(string modifier) => modifier switch
    {
        "NU" => "NU (new)",
        Rental => "RR (rental)",
        "UE" => "UE (used)",
        "AU" => "AU (with a urological, ostomy or tracheostomy supply)",
        "AV" => "AV (with a prosthetic or orthotic)",
        "AW" => "AW (with a surgical dressing)",
        "KC" => "KC (replacement power wheelchair interface)",
        "KF" => "KF (FDA class III device)",
        "KL" => "KL (delivered by mail)",
        "KM" => "KM (new impression)",
        "BA" => "BA (with parenteral or enteral nutrition)",
        "KN" => "KN (previous master model)",
        _ => modifier,
    };

    // KH marks the first month, KI the second and third, KJ the rest.
    private static readonly FrozenDictionary<string, (int First, int Last)> MonthModifiers =
        new Dictionary<string, (int, int)> { ["KH"] = (1, 1), ["KI"] = (2, 3), ["KJ"] = (4, int.MaxValue) }.ToFrozenDictionary();

    // The pumps for enteral and parenteral nutrition.
    private static readonly FrozenSet<string> Pumps = new[] { "B9002", "B9004", "B9006" }.ToFrozenSet();

    internal static readonly FrozenSet<string> StationaryOxygen = new[] { "E0424", "E0439", "E1390", "E1391" }.ToFrozenSet();

    // Below 1 liter a minute, and above 4 liters.
    private static readonly FrozenDictionary<string, decimal> Flows =
        new Dictionary<string, decimal> { ["QA"] = 0.5m, ["QE"] = 0.5m, ["QG"] = 1.5m, ["QR"] = 1.5m }.ToFrozenDictionary();

    // The HCPCS pricing indicators of what this fee schedule can pay for (record layout in the October 2026 file):
    // equipment and supplies, nutrition, splints and casts, and lenses inserted in an office.
    private static readonly FrozenSet<string> PricingIndicators =
        new[] { "31", "32", "33", "34", "35", "36", "37", "38", NutritionIndicator, "40", "45", "46", "55", "56" }.ToFrozenSet();

    // Fees that CMS's list of who takes each DMEPOS code (October 2026) leaves out, so an A/B MAC alone takes them, though
    // the supplier table has a limit for them or no row: implants, parts of heart pumps, a vaginal insert and a sling.
    private static readonly FrozenSet<string> NotSuppliers = new[]
    {
        "A4563", "A4565", "E0782", "E0783", "E0785", "E0786", "L8603", "L8605", "L8606", "L8607", "L8625", "L8627", "L8628",
        "L8629", "L8678", "L8679", "L8694", "Q0477", "Q0481", "Q0506",
    }.ToFrozenSet();

    // They say which side an item is for, or that its documentation is on file (HCPCS file), and the fee file has no amount by them.
    private static readonly FrozenSet<string> Stated = new[] { "KX", "LT", "RT" }.ToFrozenSet();

    private static readonly FrozenSet<string> FlowModifiers = new[] { "QA", "QB", "QE", "QF", "QG", "QR" }.ToFrozenSet();

    /// <summary>
    /// Whether a code that the HCPCS file leaves to the contractor to price is equipment, a brace or a supply: by its pricing
    /// indicator or, with one that says only that the contractor sets the price, by its HCPCS section: enteral and parenteral
    /// therapy (B), durable medical equipment (E, K), orthotics and prosthetics (L).
    /// </summary>
    internal static bool ForContractor(LineContext line) => line.Code?.Pricing is "45" or "46" || line.Line.Code[0] is 'B' or 'E' or 'K' or 'L';

    public override string Id => "dmepos";

    // The fee schedule, and the ZIP code's state.
    public override IReadOnlyList<string> BaseDatasets { get; } = ["dmepos", "hcpcs", "zip-locality"];

    public override IReadOnlyList<Adjustment> Adjustments { get; } = [new PortableOxygenRule(1), new OxygenContentsRule(2), new ChargeCap(LesserOf, 3)];

    /// <summary>DMEPOS claims go to a DME MAC, which tests them against the DME supplier MUEs (ENG-10).</summary>
    public override EditSetting? EditSetting => Engine.EditSetting.Supplier;

    // The practitioner and hospital tables, for the lines EditSettingOf sends to them.
    protected override IReadOnlyList<string> OtherDatasets { get; } =
        ["ncci-add-on", "ncci-mue-outpatient-hospital", "ncci-mue-practitioner", "ncci-ptp-outpatient-hospital", "ncci-ptp-practitioner"];

    /// <summary>
    /// A hospital's own claim is held to the hospital tables, and so is a critical access hospital's (chapter 20, 110.2:
    /// type of bill 85X goes to the A/B MAC). A supplier limit of none on an item that practitioners may bill, such as a
    /// cast, a pessary or a lens, says that no DME MAC takes it: the practitioner's A/B MAC does, as it does an implant.
    /// </summary>
    public override EditSetting? EditSettingOf(LineContext line) =>
        PayeeOf(line) == Payee.Facility || (CriticalAccess.At(line) && !IsSuppliers(line)) ? Engine.EditSetting.OutpatientHospital
        : ForPractitioners(line) || NotSuppliers.Contains(line.Line.Code) ? Engine.EditSetting.Practitioner
        : Engine.EditSetting.Supplier;

    // Without a place of service, a supplier may be the one billing.
    public override EditSetting? OtherEditSetting(LineContext line) =>
        line.Line.Setting is null && ForPractitioners(line) ? Engine.EditSetting.Supplier : null;

    private static bool ForPractitioners(LineContext line) =>
        line.Data.SupplierUnitLimits.On(line.Day)?.Data.Find(line.Line.Code) is { Units: 0 }
        && line.Data.PractitionerUnitLimits.On(line.Day)?.Data.Find(line.Line.Code) is not { Units: 0 };

    // A hospital bills prosthetics, orthotics and take-home dressings (status indicator A) on its own claim (chapter 4,
    // 10.1; chapter 20, 10); equipment that is not implanted (Y) is a supplier's, billed to a DME MAC.
    public override Payee? PayeeOf(LineContext line) => IsSuppliers(line) && base.PayeeOf(line) is not null ? Payee.Supplier : base.PayeeOf(line);

    private static bool IsSuppliers(LineContext line) => OppsSystem.RowOf(line) is { Indicator: "Y" };

    // In a hospital outpatient department, an item the OPPS decides, such as one a comprehensive service packages, is the
    // hospital's. An implanted device on the ASC's lists is the ASC's: Medicare denies one billed apart (chapter 14, 10.4).
    public override bool Applies(LineContext line) => Covers(line);

    internal static bool Covers(LineContext line) => !OppsSystem.Pays(line) && !AscSystem.PaidToCenter(line) && (line.Data.Equipment.On(line.Day) is { } release
        ? release.Data.Rates.Items.ContainsKey(line.Line.Code) || LacksNutrition(line, release.Data.Rates)
        : line.Data.Equipment.Releases.Any(r => r.Data.Rates.Items.ContainsKey(line.Line.Code)));

    public override Reason? NoData(LineContext line) =>
        line.Data.Equipment.On(line.Day) is not { } release ? line.Data.Missing(line.Data.Equipment, line.Day)
        : LacksNutrition(line, release.Data.Rates) ? new Reason(ReasonCodes.NoDataForDate, ("source", "fees for parenteral and enteral nutrition"), ("date", Reason.Day(line.Day)))
        : null;

    // CMS publishes the fees for nutrition in January and when it corrects them, so a year whose first releases are not
    // loaded, or were loaded before their file was read, has none.
    private static bool LacksNutrition(LineContext line, EquipmentRates rates) => !rates.HasNutrition && line.Code?.Pricing == NutritionIndicator;

    public override TraceValue? FindRate(LineContext line, Draft draft)
    {
        if (NotPriced(line) is { } why)
        {
            draft.Unavailable(why);
            return null;
        }

        if (NoData(line) is { } noData)
        {
            draft.Unavailable(noData);
            return null;
        }

        var release = line.Data.Equipment.On(line.Day)!;
        var (prices, derived, missing) = Match(line, release.Data.Rates);
        if (prices is null)
        {
            draft.Unavailable(missing!);
            return null;
        }

        draft.RateSource = line.Data.Equipment.Rate(release, line.Day);
        var rate = Locate(line, draft, release, prices);
        return (rate, derived) switch
        {
            (null, _) or (_, null) => rate,
            (_, WheelchairPurchase) => draft.Trace.Add(WheelchairPurchase, "Purchase amount", Operation.Divide, [rate, new TraceValue("Rental share of the purchase amount", 0.15m, new StatedByRule(WheelchairPurchase), ValueFormat.Percent)], true),
            _ => draft.Trace.Add(derived, "Rental for a month", Operation.Multiply, [rate, new TraceValue("Rental share of the purchase amount", 0.1m, new StatedByRule(derived), ValueFormat.Percent)], true),
        };
    }

    public override void Calculate(LineContext line, Draft draft, TraceValue rate)
    {
        if (IsByMouth(line))
        {
            draft.NotPaid(new Reason(ReasonCodes.MedicareDoesNotPay, ("status", "nutrition taken by mouth is not covered, and modifier BO says it was")));
            return;
        }

        var unmonthed = false;
        var capped = IsCappedRental(line) == true;
        if (RentalLimit(line) is { } months)
        {
            var (month, problem) = Month(line.Line, months);
            if (problem is not null)
            {
                draft.Unavailable(problem);
                return;
            }

            if (month > months)
            {
                draft.NotPaid(new Reason(ReasonCodes.RentalEnded, ("months", months.ToString(System.Globalization.CultureInfo.InvariantCulture))));
                return;
            }

            // KI marks the second month or the third, which is not paid. A unit is a month.
            if (months == NerveStimulatorMonths && month == 2 && line.Line.RentalMonth is null)
            {
                draft.Unavailable(Missing("the rental month", "rentalMonth"));
                return;
            }

            if (!capped && (month ?? 1) + line.Units - 1 > months)
            {
                draft.Unavailable(new Reason(ReasonCodes.InputInvalid, ("input", "The number of units"), ("problem", $"Medicare pays rent for at most {months} months"), ("field", "units")));
                return;
            }

            // Every month of a nerve stimulator or a nutrition pump pays the same.
            unmonthed = capped && month is null;
            if (capped && month > 3)
            {
                rate = draft.Trace.Add(CappedRental, "Rental from month 4", Operation.Multiply, [rate, new TraceValue("Share from month 4", IsPowerWheelchair(line.Line.Code) ? 0.4m : 0.75m, new StatedByRule(CappedRental), ValueFormat.Percent)], true, [CappedMonthFact(line.Line)]);
            }
        }

        // The equipment's rent ends after month 36; its contents, billed without RR, are paid while needed (414.226(a)(2)).
        if (IsOxygenRental(line) && line.Line.RentalMonth > OxygenMonths)
        {
            draft.Trace.Add(OxygenRental, "Rent for the oxygen equipment", Operation.Take, [new TraceValue("Rent after month 36", 0, new StatedByRule(OxygenRental))], facts: [new TraceFact("Rental month", line.Line.RentalMonth.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), new EntrySource("rentalMonth"))]);
            draft.NotPaid(new Reason(ReasonCodes.RentalEnded, ("months", OxygenMonths.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            return;
        }

        if (ContentsProblem(line) is { } contents)
        {
            draft.Unavailable(contents);
            return;
        }

        var flows = line.Line.Modifiers.Where(FlowModifiers.Contains).Distinct().ToList();
        if (flows.Count > 1)
        {
            draft.Unavailable(Together(flows));
            return;
        }

        // CMS's files publish no row for these modifiers (2026 and 2027 releases); should one appear, its amount already
        // reflects the flow, so the share is not applied again.
        if (flows.Count == 1 && Flows.TryGetValue(flows[0], out var share) && !Published(line, flows[0]))
        {
            if (!StationaryOxygen.Contains(line.Line.Code) || !line.Line.Modifiers.Contains(Rental))
            {
                draft.Unavailable(new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"modifier {flows[0]} on this item")));
                return;
            }

            rate = draft.Trace.Add(OxygenFlow, "Amount for the oxygen flow", Operation.Multiply, [rate, new TraceValue("Share for the oxygen flow", share, new StatedByRule(OxygenFlow), ValueFormat.Percent)], true, [Entered("Modifier", flows[0])]);
        }

        draft.Found(draft.Trace.Add(UnitsRule, "Fee schedule amount", Operation.Multiply, [rate, line.UnitsValue], true));
        if (PhysicianSystem.IsPartOfVisit(line))
        {
            draft.Label(new Reason(ReasonCodes.PartOfVisit));
        }

        if (unmonthed)
        {
            draft.Label(new Reason(ReasonCodes.FirstRentalMonths, ("field", "rentalMonth")));
            draft.Incomplete(Missing("the rental month", "rentalMonth"));
        }
    }

    public override void Check(LineContext line, Draft draft)
    {
        // Earlier rent limits a rental, and the purchase of an inexpensive or routinely purchased item rented before: used,
        // the purchase fee less the rent paid; new, at least the new purchase fee in all (S5, 30.1.1 and its Used Rental Equipment subsection).
        // An item that needs frequent servicing is rented for as long as it is needed (30.2), so only the 21 days of a knee
        // motion device (30.2.1) depend on earlier rent.
        // Rent paid for a nutrition pump counts toward its 15 months and comes off its later purchase, and its servicing is
        // paid only some months after the last rent (30.7.1, 40.3).
        if (Pumps.Contains(line.Line.Code) || (line.Line.Modifiers.Contains(Rental) && (line.Line.Code == KneeMotion || !Is(line, FrequentlyServiced))) || (line.Line.Modifiers.Any(m => m is "NU" or "UE") && IsInexpensive(line)))
        {
            draft.Check(RentalHistory, CheckStatus.Skipped, new Reason(ReasonCodes.RequiresClaimHistory), Draft.AfterFee);
        }

        if (line.Data.Equipment.On(line.Day)?.Data.Rates is not { } rates)
        {
            draft.Check(Modifiers, CheckStatus.Skipped, new Reason(ReasonCodes.NoDatasetForDateOrSetting), Draft.AfterFee);
            return;
        }

        var unknown = line.Line.Modifiers.Where(m => !rates.Modifiers.Contains(m) && !MonthModifiers.ContainsKey(m) && !FlowModifiers.Contains(m) && !Stated.Contains(m) && !(m == ByMouth && IsNutrition(line))).Distinct().ToList();
        if (unknown.Count == 0)
        {
            draft.Check(Modifiers, CheckStatus.Checked);
        }
        else
        {
            draft.Check(Modifiers, CheckStatus.PartiallyChecked, new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"payment rules for modifier {string.Join(", ", unknown)}")), Draft.AfterFee);
        }
    }

    public override IEnumerable<InputNeed> Inputs(LineContext line)
    {
        if (line.Data.Equipment.On(line.Day) is not { } release || !release.Data.Rates.Items.TryGetValue(line.Line.Code, out var item))
        {
            yield break;
        }

        var rates = release.Data.Rates;

        if (Sets(line.Line.Code, item) is { Count: > 0 } sets)
        {
            // Where no set has the line's modifiers together, such as NU on an item only rented, adding one would not help.
            var entered = line.Line.Modifiers.Where(rates.Modifiers.Contains).ToList();
            var needed = !item.ContainsKey(string.Empty) && (sets.Contains(EquipmentRates.Key(entered)) || ModifierChoices.ToAdd(sets, entered).Count > 0);
            yield return new InputNeed("modifiers", needed, needed ? "Medicare's rate depends on which one applies." : "Medicare has another rate where one of these applies.", sets) { Rule = Modifiers };
        }

        var prices = Match(line, rates).Prices;
        if (prices is null || prices.Uniform is null)
        {
            yield return new InputNeed("zip", !StateSuffices(line, prices), "The amount depends on where the patient lives.", []) { Rule = Location };
        }

        if (IsCappedRental(line) == true)
        {
            // A month modifier marks the month itself (Month).
            yield return new InputNeed("rentalMonth", !line.Line.Modifiers.Any(MonthModifiers.ContainsKey), "Medicare pays the full monthly fee for months 1 to 3, less for months 4 to 13, and nothing after that. KH, KI or KJ on the line answers this.", [])
            {
                Rule = CappedRental,
                Indicator = Category(item.First(i => i.Value.Category == "CR" && EquipmentRates.Split(i.Key).Contains(Rental)).Value),
            };
        }
        else if (IsNerveStimulatorRental(line))
        {
            // KI marks the second month or the third, and only the second is paid.
            yield return new InputNeed("rentalMonth", line.Line.Modifiers.Contains("KI"), "Medicare pays for at most 2 months.", [])
            {
                Rule = NerveStimulatorRental,
                Indicator = Category(item.Values.First(p => p.Category == NerveStimulator)),
            };
        }

        else if (IsPumpRental(line))
        {
            yield return new InputNeed("rentalMonth", false, "Medicare pays rent for at most 15 months.", []) { Rule = Nutrition };
        }

        TraceFact Category(EquipmentPrices prices) =>
            new("Category", prices.Category, line.Data.Equipment.Source(release, (prices.States.Values.Concat(prices.Areas.Values).FirstOrDefault() ?? prices.MailOrder!).Row, "category", line.Day));
    }

    public override Reason? Refuses(SuppliedRate rate, LineContext line)
    {
        if (base.Refuses(rate with { State = null }, line) is { } refused)
        {
            return refused;
        }

        if (!Applies(line) && (line.Code?.Pricing is not { } pricing || !PricingIndicators.Contains(pricing)))
        {
            return new Reason(ReasonCodes.RateMismatch, ("what", "payment system"));
        }

        if (rate.State is { } state && state != State(line).State)
        {
            return new Reason(ReasonCodes.RateMismatch, ("what", "state"));
        }

        // A code the contractor prices has not been through these.
        if (NotPriced(line) is { } why)
        {
            return new Reason(ReasonCodes.RateRulesMissing, ("what", why.Text), ("field", why.Details.GetValueOrDefault("field", "suppliedRate")));
        }

        // Rules that the category decides need the category.
        return IsCappedRental(line) is null ? new Reason(ReasonCodes.RateRulesMissing, ("what", "whether the rental is capped is unknown.")) : null;
    }

    // A52514, Oxygen contents: "No more than 1 unit of service (UOS) for stationary contents and/or 1 UOS for portable
    // contents per month are billable." A unit is a month's supply from its date of service, so a line of the same kind
    // entered before this one, whose month this line's date falls in or which falls in this line's, bills it already.
    private static Reason? ContentsProblem(LineContext line)
    {
        var kind = ContentsKind(line.Line.Code);
        if (kind is null)
        {
            return null;
        }

        if (line.Line.Units > 1)
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", "The number of units"), ("problem", $"Medicare pays for 1 unit of {kind} a month"), ("field", "units"));
        }

        var day = line.Line.DateOfService;
        var earlier = line.Claim.TakeWhile(o => o.Id != line.Line.Id).FirstOrDefault(o =>
            ContentsKind(o.Code) == kind && o.DateOfService < day.AddMonths(1) && day < o.DateOfService.AddMonths(1));
        return earlier is null ? null
            : new Reason(ReasonCodes.InputInvalid, ("input", "This line"), ("problem", $"line {earlier.Id} bills {kind} for a month this line falls in, and Medicare pays for 1 unit a month"), ("field", "dateOfService"));
    }

    private static string? ContentsKind(string code) => code switch
    {
        "E0441" or "E0442" => "stationary oxygen contents",
        "E0443" or "E0444" or "E0447" => "portable oxygen contents",
        _ => null,
    };

    private static Reason Missing(string input, string field) => new(ReasonCodes.MissingInput, ("input", input), ("field", field));

    private static TraceFact Entered(string name, string value) => new(name, value, new EntrySource("modifiers"));

    // Why a line has no price whatever its rate.
    private static Reason? NotPriced(LineContext line) =>
        Conflict(line.Line) is { } conflict ? conflict
        : line.Line.Modifiers.Contains("MS") && !PublishesMaintenance(line) ? NotImplemented(Maintenance)
        : null;

    private static Reason NotImplemented(string rule) => new(ReasonCodes.NotImplementedInRelease, ("what", RuleCatalog.All[rule].Name));

    // Without data for the day, whether CMS publishes it for any other.
    private static bool PublishesMaintenance(LineContext line) =>
        (line.Data.Equipment.On(line.Day) is { } release ? [release] : line.Data.Equipment.Releases)
            .Any(r => r.Data.Rates.Items.GetValueOrDefault(line.Line.Code)?.Keys.Any(k => EquipmentRates.Split(k).Contains("MS")) == true);

    // Modifiers that contradict each other on any item.
    private static Reason? Conflict(LineRequest line)
    {
        var conditions = line.Modifiers.Where(Conditions.Contains).Distinct().ToList();
        var later = line.Modifiers.Where(m => m is "KI" or "KJ").Distinct().ToList();
        return conditions.Count > 1 ? Together(conditions)
            : conditions.Count == 1 && conditions[0] != Rental && later.Count > 0 ? Together([conditions[0], later[0]])
            : null;
    }

    private static Reason Together(IEnumerable<string> modifiers) =>
        new(ReasonCodes.ModifiersConflict, ("modifiers", string.Join(" and ", modifiers.Select(Named))), ("field", "modifiers"));

    // The modifiers for buying what these are for renting, and the other way around.
    private static string Bought(string rented) => Swap(rented, Rental, "NU");

    private static string Rented(string bought) => Swap(bought, "NU", Rental);

    private static string Swap(string key, string from, string to) => EquipmentRates.Key(EquipmentRates.Split(key).Select(m => m == from ? to : m));

    // Whether an entered state prices the line without a ZIP code: no rural amount in the state and no former bidding area (Locate).
    private static bool StateSuffices(LineContext line, EquipmentPrices? prices) =>
        prices is not null && line.Line is { Zip: null, State: { } state } && prices.Areas.Count == 0 && prices.States.GetValueOrDefault(state) is { RuralFee: null };

    // Whether capped rental rules apply; null when the item's category is unknown.
    private static bool? IsCappedRental(LineContext line) =>
        !line.Line.Modifiers.Contains(Rental) ? false
        : line.Data.Equipment.On(line.Day)?.Data.Rates.Items.TryGetValue(line.Line.Code, out var item) == true
            ? item.Any(i => i.Value.Category == "CR" && EquipmentRates.Split(i.Key).Contains(Rental))
            : null;

    private static bool IsInexpensive(LineContext line) => Is(line, "IN");

    private static bool IsOxygenRental(LineContext line) => line.Line.Modifiers.Contains(Rental) && Is(line, Oxygen);

    private static bool IsNerveStimulatorRental(LineContext line) => line.Line.Modifiers.Contains(Rental) && Is(line, NerveStimulator);

    private static bool Is(LineContext line, string category) =>
        line.Data.Equipment.On(line.Day)?.Data.Rates.Items.GetValueOrDefault(line.Line.Code)?.Values.Any(p => p.Category == category) == true;

    // K0010 to K0012 and K0813 to K0864 are the power wheelchairs.
    private static bool IsPowerWheelchair(string code) => Between(code, "K0010", "K0012") || Between(code, "K0813", "K0864");

    // Group 2 with power options, and group 3 (42 CFR 414.202).
    private static bool IsComplexWheelchair(string code) => Between(code, "K0835", "K0843") || Between(code, "K0848", "K0864");

    private static bool Between(string code, string first, string last) =>
        code.Length == first.Length && string.CompareOrdinal(first, code) <= 0 && string.CompareOrdinal(code, last) <= 0;

    // The months the rent of an item is paid for; null where nothing here limits them.
    private static int? RentalLimit(LineContext line) =>
        IsCappedRental(line) == true ? RentalMonths
        : IsPumpRental(line) ? PumpMonths
        : IsNerveStimulatorRental(line) ? NerveStimulatorMonths
        : null;

    /// <summary>
    /// Whether a supply's claim gives a first and a last date, so its unit limit is for each day between them: nutrition and
    /// its supply kits, test strips and lancets (Date Span Requirements on Claims, DME MACs; docs/payment-systems/coding-edits.md).
    /// </summary>
    internal static bool CoversDays(string code) => code is "A4253" or "A4259" || (code.StartsWith('B') && !Pumps.Contains(code));

    private static bool IsPumpRental(LineContext line) => line.Line.Modifiers.Contains(Rental) && Pumps.Contains(line.Line.Code);

    // HCPCS codes for nutrition start with B.
    private static bool IsNutrition(LineContext line) => line.Line.Code.StartsWith('B');

    // BO: "Orally administered nutrition, not by feeding tube". Policy article A58833: "will be denied non-covered".
    private static bool IsByMouth(LineContext line) => IsNutrition(line) && line.Line.Modifiers.Contains(ByMouth);

    // Months 1 to 3 of a capped rental pay the same, and every month of a nutrition pump, so any of them agrees with a
    // modifier for one of them.
    private static (int? Month, Reason? Problem) Month(LineRequest line, int months)
    {
        var marked = line.Modifiers.Where(MonthModifiers.ContainsKey).Distinct().ToList();
        if (marked.Count > 1)
        {
            return (null, Together(marked));
        }

        if (marked.Count == 0)
        {
            return (line.RentalMonth, null);
        }

        var (first, last) = MonthModifiers[marked[0]];
        var words = first == last ? "1" : first == 2 ? "2 or 3" : months == NerveStimulatorMonths ? "4 or later" : $"4 to {months}";
        var alike = months switch { RentalMonths => last <= 3 ? 3 : 0, PumpMonths => PumpMonths, _ => 0 };
        return line.RentalMonth is not { } month || month <= alike || (first <= month && month <= last) ? (line.RentalMonth ?? first, null)
            : (null, new Reason(ReasonCodes.InputInvalid, ("input", "The rental month"), ("problem", $"modifier {marked[0]} means month {words}, so change one of them"), ("field", "rentalMonth")));
    }

    // Whether the item's fee file row is keyed by the flow modifier, so its amount is CMS's for that flow.
    private static bool Published(LineContext line, string flow) =>
        line.Data.Equipment.On(line.Day)?.Data.Rates is { } rates && rates.Modifiers.Contains(flow)
        && rates.Items[line.Line.Code].ContainsKey(EquipmentRates.Key(line.Line.Modifiers.Where(rates.Modifiers.Contains)));

    // The share is the same for every month from the fourth, and the worksheet asks only for that much.
    private static TraceFact CappedMonthFact(LineRequest line) =>
        line.Modifiers.FirstOrDefault(MonthModifiers.ContainsKey) is { } marked ? Entered("Rental month", marked)
            : new TraceFact("Rental month", $"4 to {RentalMonths}", new EntrySource("rentalMonth"));

    // The amounts for exactly the modifiers on the line that any amount depends on, and the rule that derives the line's from them.
    private static (EquipmentPrices? Prices, string? Derived, Reason? Missing) Match(LineContext line, EquipmentRates rates)
    {
        var item = rates.Items[line.Line.Code];
        var modifiers = line.Line.Modifiers.Where(rates.Modifiers.Contains).ToList();
        if (item.TryGetValue(EquipmentRates.Key(modifiers), out var prices))
        {
            return (prices, null, null);
        }

        // A flow modifier that CMS publishes for other items only: the share is applied to this item's amount.
        if (modifiers.Any(Flows.ContainsKey))
        {
            modifiers.RemoveAll(Flows.ContainsKey);
            if (item.TryGetValue(EquipmentRates.Key(modifiers), out prices))
            {
                return (prices, null, null);
            }
        }

        if (modifiers.Contains("NU") && IsComplexWheelchair(line.Line.Code) && item.TryGetValue(Rented(EquipmentRates.Key(modifiers)), out prices))
        {
            return (prices, WheelchairPurchase, null);
        }

        if (modifiers.Contains(Rental) && BoughtStimulator(modifiers) is { } bought)
        {
            return (bought, NerveStimulatorRental, null);
        }

        if (ModifierChoices.ToAdd(Sets(line.Line.Code, item), modifiers) is { Count: > 0 } ways)
        {
            return (null, null, Missing($"modifier {ModifierChoices.Words(ways, Named)}", "modifiers"));
        }

        // Such as NU on an item that is only rented: what there is an amount for is what to enter instead.
        if (modifiers.Count > 0 && ModifierChoices.ToAdd(Sets(line.Line.Code, item), []) is { Count: > 0 } others)
        {
            // An amount for the item without a modifier is a choice too, such as for test strips not sent by mail.
            var words = $"{(item.ContainsKey(string.Empty) ? "no modifier or with " : string.Empty)}{ModifierChoices.Words(others, Named)}";
            return (null, null, new Reason(
                ReasonCodes.OtherModifiersPublished,
                ("code", line.Line.Code), ("modifiers", string.Join(" and ", modifiers.Select(Named))), ("others", words), ("field", "modifiers")));
        }

        var shown = modifiers.Count == 0 ? "no modifier that sets the amount" : string.Join(" and ", modifiers.Select(Named));
        return (null, null, new Reason(ReasonCodes.ModifiersNotPublished, ("code", line.Line.Code), ("modifiers", shown), ("field", "modifiers")));

        EquipmentPrices? BoughtStimulator(IEnumerable<string> rented) =>
            item.GetValueOrDefault(Bought(EquipmentRates.Key(rented))) is { Category: NerveStimulator } found ? found : null;
    }

    // Every set of modifiers with an amount for the item, published or derived from one; those of the fewest modifiers first.
    private static List<string> Sets(string code, FrozenDictionary<string, EquipmentPrices> item) =>
        [.. item.Keys
            .Concat(IsComplexWheelchair(code) ? item.Keys.Select(Bought) : [])
            .Concat(item.Where(i => i.Value.Category == NerveStimulator).Select(i => Rented(i.Key)))
            .Where(s => s.Length > 0).Distinct().OrderBy(s => EquipmentRates.Split(s).Length).ThenBy(s => s, StringComparer.Ordinal)];

    // The state, from the ZIP code where CMS lists it and else as entered.
    private static (string? State, ValueSource? Source, Reason? Missing) State(LineContext line)
    {
        var entered = line.Line.State;
        if (line.Line.Zip is null)
        {
            return entered is null ? (null, null, Missing("the ZIP code where the patient lives", "zip")) : (entered, new EntrySource("state"), null);
        }

        var zip = line.Line.Zip[..5];
        if (line.Data.Places.On(line.Day) is not { } places)
        {
            return (null, null, line.Data.Missing(line.Data.Places, line.Day));
        }

        if (places.Data.FindByFiveDigits(zip) is { } place)
        {
            return (place.State, line.Data.Places.Source(places, places.Data.RowOf(zip), "state", line.Day), null);
        }

        return entered is null
            ? (null, null, new Reason(ReasonCodes.ZipUnknown, ("zip", zip), ("date", Reason.Day(line.Day)), ("field", "zip")))
            : (entered, new EntrySource("state"), null);
    }

    // The rate for the place: by mail, in a former bidding area, in a rural ZIP code, or in the state.
    private static TraceValue? Locate(LineContext line, Draft draft, Served<EquipmentRelease> release, EquipmentPrices prices)
    {
        if (prices.MailOrder is { } byMail)
        {
            draft.Geography = Geography.Uniform;
            return Take(byMail, byMail.Fee, "fee", MailOrder, []);
        }

        var (state, source, missing) = State(line);
        if (prices.Uniform is { } same && line.Line is { Zip: null, State: null })
        {
            draft.Geography = Geography.Uniform;
            return Take(same, same.Fee, "fee", Location, []);
        }

        if (missing is not null)
        {
            draft.Unavailable(missing);
            return null;
        }

        draft.Geography = prices.Uniform is null ? Geography.Local : Geography.Uniform;
        var facts = new List<TraceFact> { new("State", state!, source!) };
        var zip = line.Line.Zip?[..5];
        if (zip is not null && release.Data.Areas.FormerBiddingArea(zip) is { } found && prices.Areas.TryGetValue(found.Area.Name, out var inArea))
        {
            facts.Add(new TraceFact("Former competitive bidding area", found.Area.Name, Row(found.Row, "area")));
            return Take(inArea, inArea.Fee, $"fee: {found.Area.Name}", FormerArea, facts);
        }

        var inState = prices.States.GetValueOrDefault(state!);
        if (zip is null && (inState?.RuralFee is not null || prices.Areas.Count > 0))
        {
            draft.Unavailable(Missing("the ZIP code where the patient lives", "zip"));
            return null;
        }

        if (inState is null)
        {
            draft.Unavailable(new Reason(ReasonCodes.LocationNotPublished, ("location", state!)));
            return null;
        }

        if (inState.RuralFee is { } rural && release.Data.Areas.Rural(zip!) is { } row)
        {
            facts.Add(new TraceFact("Rural", "yes", Row(row, "zip")));
            return Take(inState, rural, "base_fee", Location, facts);
        }

        // Without a ZIP code, the state priced the line only because every ZIP code in it has the same amount
        // (StateSuffices): the result says the exact location was not confirmed.
        if (zip is null && prices.Uniform is null)
        {
            draft.Label(new Reason(ReasonCodes.StateAmount, ("location", state!), ("field", "zip")));
        }

        return Take(inState, inState.Fee, "fee", Location, facts);

        RowSource Row(FileRow row, string field) => line.Data.Equipment.Source(release, row, field, line.Day);

        // From the first day the earlier release priced to the last day this one does.
        RowSource Origin(EquipmentPrice price, string field) => Row(price.Row, field) is var source && price.PublishedIn is { } earlier
            ? source with { Release = earlier.Release, ReleaseName = earlier.Name, Effective = source.Effective is { } now ? now with { From = earlier.Serves.Min(s => s.From) } : null }
            : source;

        TraceValue? Take(EquipmentPrice price, decimal? amount, string field, string rule, IReadOnlyList<TraceFact> facts)
        {
            if (amount is null)
            {
                draft.Unavailable(price.RuralFee is not null ? new Reason(ReasonCodes.RuralAmountOnly, ("code", line.Line.Code)) : price.GapFill ? new Reason(ReasonCodes.ContractorPriced) : new Reason(ReasonCodes.NoAmountPublished, ("location", price.Area)));
                return null;
            }

            var source = Origin(price, field);
            draft.RateSource = draft.RateSource! with { Release = source.ReleaseName, Effective = source.Effective };
            return draft.Trace.Add(rule, "Amount for one unit", Operation.Take, [new TraceValue("Published amount", amount.Value, source)], facts: facts);
        }
    }
}
