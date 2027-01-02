using System.Collections.Frozen;
using System.Globalization;

namespace BreakingB.Engine;

/// <summary>
/// Ambulatory surgical center (ASC) payment system (PS-ASC): the facility payment to an ASC, beside the physician fee
/// schedule's professional payment, never added to it (PS-04). See docs/payment-systems/asc.md.
/// </summary>
public sealed class AscSystem : PaymentSystem
{
    /// <summary>The setting of an ASC, place of service 24.</summary>
    public const string Setting = "asc";

    internal const string Ancillary = "asc.ancillary";
    internal const string CostSharing = "asc.cost-sharing";
    internal const string DeviceCredit = "asc.device-credit";
    internal const string DeviceOffset = "asc.device-offset";
    internal const string LesserOf = "asc.lesser-of";
    internal const string Modifiers = "asc.modifiers";
    internal const string MultipleProcedures = "asc.multiple-procedures";
    internal const string Quality = "asc.quality-reporting";
    internal const string Rate = "asc.rate";
    internal const string WageIndex = "asc.wage-index";

    internal const string LaborShare = "asc-labor-share";
    internal const string DiscountShare = "asc-multiple-procedure";
    internal const string PartialCreditShare = "asc-partial-device-credit";
    internal const string Factor = "asc-conversion-factor";
    internal const string ReducedFactor = "asc-conversion-factor-reduced";

    // ASC payment indicators (addendum DD1). Wage adjusted: surgical procedures, and radiology and diagnostic services.
    private static readonly FrozenSet<string> Adjusted = FrozenSet.Create("A2", "D2", "G2", "J8", "P2", "P3", "R2", "Z2", "Z3");

    // Worked out from the conversion factor, which is lower for a center that missed quality reporting (77 FR 68500).
    private static readonly FrozenSet<string> ByFactor = FrozenSet.Create("A2", "D2", "G2", DeviceIntensive, "P2", "R2", "Z2");

    // Paid at the national rate everywhere: brachytherapy sources, separately paid drugs and biologicals (42 CFR
    // 416.172(c)(2), chapter 14, 40.2), and skin substitutes (CY 2026 OPPS/ASC final rule, 90 FR 53843).
    private static readonly FrozenSet<string> Unadjusted = FrozenSet.Create("H2", "K2", "S2");

    // Priced by the contractor: corneal tissue and the hepatitis B vaccine, pass-through devices, unclassified drugs.
    private const string PassThroughDevice = "J7";
    private static readonly FrozenSet<string> ByContractor = FrozenSet.Create("F4", PassThroughDevice, "K7");

    // Packaged into the procedure they go with: no separate payment.
    private static readonly FrozenSet<string> Packaged = FrozenSet.Create("D1", "L1", "N1");

    // No payment: an alternative code, a deleted code, or no pricing information.
    private static readonly FrozenSet<string> NotPayable = FrozenSet.Create("B5", "D5", "K5");

    // A device the manufacturer gave free or with full credit, or with credit for half its cost or more (chapter 14, 40.8), on
    // a device-intensive procedure; and the colorectal screening modifier (chapter 18).
    private const string DeviceIntensive = "J8";
    private const string FullCredit = "FB";
    private const string PartialCredit = "FC";
    private static readonly FrozenSet<string> Credits = FrozenSet.Create(FullCredit, PartialCredit);
    private const string ScreeningBecameDiagnostic = PreventiveServices.BecameDiagnostic;

    // The sides of a bilateral procedure, each billed on its own line and paid as a procedure (chapter 14, 40.5; NCCI
    // Policy Manual, chapter III).
    private static readonly FrozenSet<string> Sides = FrozenSet.Create("LT", "RT");

    public override string Id => "asc";

    /// <summary>A surgical center takes what Medicare allows as payment in full.</summary>
    public override bool MayCollectMore(LineContext line) => false;

    // The wage index is no base for the rates paid everywhere alike, so a missing year is reported where it is needed.
    public override IReadOnlyList<string> BaseDatasets { get; } = ["asc", "hcpcs"];

    protected override IReadOnlyList<string> OtherDatasets { get; } = ["asc-code-pairs", "asc-rule", "asc-wage-index", "zcta-county"];

    // The cut beside a pass-through device, in the payment rate (chapter 14, 40.7); the lesser of the charge and the rate,
    // line by line (40); the multiple procedure discount last (40.5).
    public override IReadOnlyList<Adjustment> Adjustments { get; } = [new AscDeviceRule(0), new ChargeCap(LesserOf, 1, "Lesser of the charge and the ASC payment amount"), new AscMultipleProcedureRule(2), new AscAncillaryRule(3)];

    // The practitioner tables (NCCI Policy Manual, introduction; How to Use NCCI Tools), for the ASC's own lines.
    public override EditSetting? EditSetting => Engine.EditSetting.AmbulatorySurgicalCenter;

    /// <summary>Whether CMS's ASC lists have the code: on the date, or, without a release for it, in any loaded one.</summary>
    public static bool Lists(LineContext line) =>
        line.Data.Asc.On(line.Day) is { } release ? release.Data.Find(line.Line.Code) is not null : line.Data.Asc.Releases.Any(r => r.Data.Find(line.Line.Code) is not null);

    public override Payee? PayeeOf(LineContext line) => line.Line.Setting == Setting ? Payee.Facility : base.PayeeOf(line);

    public override bool Applies(LineContext line) => Takes(line);

    /// <summary>
    /// Whether the line is the ASC's, so no other system pays it as a drug: in an ASC, a code on CMS's lists, or one that
    /// may be, because the lists for the date are not loaded or leave out Level I codes. The ASC then says what is missing.
    /// </summary>
    internal static bool Takes(LineContext line) =>
        line.Line.Setting == Setting && !PhysicianSystem.ReadsOnly(line.Line, line.Data, line.Day) && (line.Data.Asc.On(line.Day) is not { } release || release.Data.Find(line.Line.Code) is not null
            || (CodeShape.IsLevelOne(line.Line.Code) && line.Data.WithoutLevelOne.Contains(release.Release)));

    /// <summary>
    /// Whether the ASC is paid for the line, on its own or within the procedure it goes with. Medicare then denies anyone else's
    /// claim for its technical component, for the service billed whole and for an implanted device (chapter 14, 60.2).
    /// </summary>
    internal static bool PaidToCenter(LineContext line) => line.Line.Setting == Setting && ListedRate(line) is { } row && !NotPayable.Contains(row.Indicator);

    public override TraceValue? FindRate(LineContext line, Draft draft)
    {
        if (line.Data.Asc.On(line.Day) is not { } release)
        {
            draft.Unavailable(line.Data.Missing(line.Data.Asc, line.Day));
            return null;
        }

        if (release.Data.Find(line.Line.Code) is not { } row)
        {
            draft.Unavailable(CodeShape.IsLevelOne(line.Line.Code) && line.Data.WithoutLevelOne.Contains(release.Release)
                ? new Reason(ReasonCodes.LevelOneRowsFiltered)
                : new Reason(ReasonCodes.NoRateListed, ("source", line.Data.Asc.Title), ("code", line.Line.Code), ("date", Reason.Day(line.Day))));
            return null;
        }

        var indicator = new TraceFact("ASC payment indicator", row.Indicator, Source(line, release, row.Row, "indicator"));
        if (Credits.All(line.Line.Modifiers.Contains))
        {
            draft.Unavailable(new Reason(ReasonCodes.ModifiersConflict, ("modifiers", $"{FullCredit} and {PartialCredit}"), ("field", "modifiers")));
            return null;
        }

        if (Packaged.Contains(row.Indicator) || NotPayable.Contains(row.Indicator))
        {
            draft.Trace.Add(Rate, "ASC payment amount", Operation.Take, [new TraceValue("No separate payment", 0, new StatedByRule(Rate))], facts: [indicator]);
            draft.NotPaid(Packaged.Contains(row.Indicator)
                ? new Reason(ReasonCodes.NoSeparatePayment, ("status", StatusText(row.Indicator)))
                : new Reason(ReasonCodes.MedicareDoesNotPay, ("status", $"ASC payment indicator {row.Indicator}")), Packaged.Contains(row.Indicator));
            return null;
        }

        if (ByContractor.Contains(row.Indicator))
        {
            draft.Unavailable(new Reason(ReasonCodes.ContractorPriced));
            return null;
        }

        // A non-opioid alternative's payment is limited by the outpatient amount of the procedure it goes with.
        if (row.Marks == AscRate.NonOpioid || row.Indicator == "L6")
        {
            draft.Unavailable(new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the payment of a non-opioid alternative or a new technology intraocular lens")));
            return null;
        }

        if (!Adjusted.Contains(row.Indicator) && !Unadjusted.Contains(row.Indicator))
        {
            draft.Unavailable(new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"ASC payment indicator {row.Indicator}")));
            return null;
        }

        if (row.Rate is not { } amount)
        {
            draft.Unavailable(new Reason(ReasonCodes.NoRateListed, ("source", line.Data.Asc.Title), ("code", line.Line.Code), ("date", Reason.Day(line.Day))));
            return null;
        }

        draft.RateSource = line.Data.Asc.Rate(release, line.Day);
        if (line.Data.AscRule.Releases.Any(r => r.Release == release.Release))
        {
            draft.Label(new Reason(ReasonCodes.AscFinalRuleRates, ("year", line.Day.Year.ToString(CultureInfo.InvariantCulture))));
        }

        var national = new TraceValue("National unadjusted ASC rate", amount, Source(line, release, row.Row, "rate"));
        if (Unadjusted.Contains(row.Indicator))
        {
            draft.Geography = Geography.Uniform;
            return draft.Trace.Add(WageIndex, "ASC rate for one unit, not wage adjusted", Operation.Take, [national], facts: [indicator]);
        }

        return ForQuality(line, draft, release, row, national) is { } met && AfterCredit(line, draft, release, row, met) is { } rate
            ? Adjust(line, draft, rate, indicator)
            : null;
    }

    /// <summary>
    /// The national rate for a center that missed quality reporting, which the addenda do not list: the rate by the reduced
    /// conversion factor instead of the full one; of a device-intensive procedure, only the part for the service (42 CFR
    /// 416.171(a)(2); 77 FR 68500), to the cent. CMS works from a more exact weight than it publishes, so its own amount can
    /// differ by a cent. Null after telling the draft why it is not known.
    /// </summary>
    private static TraceValue? ForQuality(LineContext line, Draft draft, Served<AscRelease> release, AscRate row, TraceValue national)
    {
        if (line.Line.MetQualityReporting != false || !ByFactor.Contains(row.Indicator))
        {
            return national;
        }

        if (line.Data.Policy.Find(Factor, line.Day) is not { } full || line.Data.Policy.Find(ReducedFactor, line.Day) is not { } reduced)
        {
            draft.Unavailable(new Reason(ReasonCodes.NoDataForDate, ("source", "ASC conversion factors"), ("date", Reason.Day(line.Day))));
            return null;
        }

        TraceValue? device = null;
        if (row.Indicator == DeviceIntensive)
        {
            if (!release.Data.ReadsDevices)
            {
                draft.Unavailable(new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the lower rate for missing quality reporting until CMS's surgical center files are read again for their device amounts")));
                return null;
            }

            if (row.Device is not { } part)
            {
                draft.Unavailable(new Reason(ReasonCodes.NoDataForDate, ("source", "The device's part of the ASC rate"), ("date", Reason.Day(line.Day))));
                return null;
            }

            device = new TraceValue("Device's part of the rate", part.Amount, Source(line, release, part.Row, "amount"));
        }

        var service = device is null ? national : draft.Trace.Add(Quality, "Service part of the rate", Operation.Subtract, [national, device]);
        draft.Label(new Reason(ReasonCodes.AscQualityMissed));
        var weight = draft.Trace.AddNumber(Quality, "Relative weight", Operation.Divide, [service, new TraceValue("Conversion factor", full.Value, new PolicySource(full))]);
        const string label = "National rate for a center that missed quality reporting";
        var lower = draft.Trace.Add(Quality, device is null ? label : "Service part for a center that missed quality reporting", Operation.Multiply, [weight, new TraceValue("Conversion factor for missing quality reporting", reduced.Value, new PolicySource(reduced))], true);
        return device is null ? lower : draft.Trace.Add(Quality, label, Operation.Add, [lower, device], true);
    }

    /// <summary>
    /// The national rate less the device's part of it (modifier FB), or half that part (FC), before the wage adjustment, as
    /// CMS's ASC fee schedule lists the reduced prices (42 CFR 416.179; chapter 14, 40.8). Only a device-intensive procedure
    /// has a reduced price; on another the modifier changes nothing. Null after telling the draft why it is not known.
    /// </summary>
    private static TraceValue? AfterCredit(LineContext line, Draft draft, Served<AscRelease> release, AscRate row, TraceValue national)
    {
        if (row.Indicator != DeviceIntensive || line.Line.Modifiers.FirstOrDefault(Credits.Contains) is not { } credit)
        {
            return national;
        }

        if (!release.Data.ReadsDevices)
        {
            draft.Unavailable(new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"modifier {credit} until CMS's surgical center files are read again for their device amounts")));
            return null;
        }

        // A device paid on its own is not in the procedure's rate, so a credit for it takes neither modifier (chapter 14, 40.8).
        if (line.Claim.FirstOrDefault(l => l.DateOfService == line.Line.DateOfService && SameCenter(l, line.Line) && IsPassThrough(line, l.Code)) is { } device)
        {
            draft.Unavailable(new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"modifier {credit} beside a device Medicare pays on its own ({device.Code}, line {device.Id}). If the credit was for that device, remove the modifier: CMS does not want it reported for such a device")));
            return null;
        }

        var share = line.Data.Policy.Find(PartialCreditShare, line.Day);
        if (row.Device is not { } part || (credit == PartialCredit && share is null))
        {
            draft.Unavailable(new Reason(ReasonCodes.NoDataForDate, ("source", "The device's part of the ASC rate"), ("date", Reason.Day(line.Day))));
            return null;
        }

        var amount = new TraceValue("Device's part of the rate", part.Amount, Source(line, release, part.Row, "amount"));
        if (credit == PartialCredit)
        {
            amount = draft.Trace.Add(DeviceCredit, "Half the device's part", Operation.Multiply, [amount, new TraceValue("Share taken for a partial credit", share!.Value, new PolicySource(share), ValueFormat.Percent)]);
        }

        return draft.Trace.Add(DeviceCredit, $"National rate after the manufacturer's credit (modifier {credit})", Operation.Subtract, [national, amount], true);
    }

    // Half the rate is labor-related and adjusted by the area's wage index (chapter 14, 30 and 40.2; 42 CFR 416.172(c)).
    private static TraceValue? Adjust(LineContext line, Draft draft, TraceValue national, TraceFact indicator)
    {
        const string Located = "the core-based statistical area (CBSA) the ASC is in";
        if (line.Line.Cbsa is null && line.Line.Zip is null)
        {
            // A national rate is never shown as an amount where location is part of the calculation (WS-01).
            draft.Unavailable(new Reason(ReasonCodes.MissingInput, ("input", Located), ("field", "cbsa")));
            return null;
        }

        if (line.Data.AscWageIndex.On(line.Day) is not { } release)
        {
            draft.Unavailable(line.Data.Missing(line.Data.AscWageIndex, line.Day));
            return null;
        }

        AscWageIndex index;
        IReadOnlyList<TraceFact> located = [];
        if (line.Line.Cbsa is { } area)
        {
            // A state with no rural area is listed with a wage index of zero.
            if (release.Data.Areas.GetValueOrDefault(area) is not { Value: > 0 } entered)
            {
                draft.Unavailable(new Reason(ReasonCodes.InputInvalid, ("input", "The CBSA"), ("problem", $"CMS's ASC wage index for {line.Day.Year} has no wage index for {area}"), ("field", "cbsa")));
                return null;
            }

            index = entered;
        }
        else
        {
            // Without a CBSA, the one the ZIP code lies in, labeled as approximate (PS-06).
            var (placed, why) = ZipAreas.Find(line, release);
            why ??= placed is not null && release.Data.Areas.GetValueOrDefault(placed.Area) is not { Value: > 0 }
                ? $"ZIP code {placed.Zip} lies in CBSA {placed.Area}, which CMS's ASC wage index for {line.Day.Year} lists with no wage index"
                : null;
            if (why is not null)
            {
                draft.Unavailable(new Reason(ReasonCodes.MissingInput, ("input", $"{Located}: {why}"), ("field", "cbsa")));
                return null;
            }

            index = release.Data.Areas[placed!.Area];
            located = ZipAreas.Facts(line, placed, release);
            draft.Label(new Reason(ReasonCodes.CbsaFromZip, ("area", $"{index.Area} {index.Name}"), ("zip", placed.Zip)));
        }

        if (line.Data.Policy.Find(LaborShare, line.Day) is not { } share)
        {
            draft.Unavailable(new Reason(ReasonCodes.NoDataForDate, ("source", "ASC labor-related share"), ("date", Reason.Day(line.Day))));
            return null;
        }

        draft.Geography = Geography.Local;
        var source = line.Data.AscWageIndex.Source(release, index.Row, "wage_index", line.Day);
        var named = new TraceFact("CBSA", $"{index.Area} {index.Name}", line.Data.AscWageIndex.Source(release, index.Row, "cbsa", line.Day));
        var labor = draft.Trace.Add(WageIndex, "Labor-related portion", Operation.Multiply, [national, new TraceValue("Labor-related share", share.Value, new PolicySource(share), ValueFormat.Percent)], facts: [indicator]);
        var adjusted = draft.Trace.Add(WageIndex, "Labor-related portion, wage adjusted", Operation.Multiply, [labor, new TraceValue("ASC wage index", index.Value, source, ValueFormat.Number)], facts: [.. located, named]);
        var other = draft.Trace.Add(WageIndex, "Other portion", Operation.Multiply, [national, new TraceValue("Other share", 1 - share.Value, new PolicySource(share), ValueFormat.Percent)]);
        return draft.Trace.Add(WageIndex, "Wage-adjusted ASC rate for one unit", Operation.Add, [adjusted, other], true);
    }

    public override void Calculate(LineContext line, Draft draft, TraceValue rate)
    {
        // Whoever gave the rate: units are the number of times a service was performed (chapter 4, 20.4), or multiples of a
        // drug's dosage, rounded up.
        var drug = RateOf(line)?.Indicator == "K2";
        if ((drug ? DrugSystem.PartOfUnit(line) : PartOfService(line)) is { } part)
        {
            draft.Unavailable(part);
            return;
        }

        // JW and JZ FAQ, answer 21: the discarded drug modifiers apply to drugs with payment indicator K2.
        if (drug && DrugSystem.Waste(line, line.Claim.Where(l => SameCenter(l, line.Line)), l => l.Units is not { } units || decimal.IsInteger(units)) is { } waste)
        {
            draft.Unavailable(waste);
            return;
        }

        draft.Found(draft.Trace.Add(Rate, "ASC payment amount", Operation.Multiply, [rate, line.UnitsValue], true));
    }

    public override void Check(LineContext line, Draft draft)
    {
        // CMS's rates are for an ASC that met the quality reporting requirements; only rates worked out from the conversion
        // factor are lower for one that did not.
        if (RateOf(line) is { } listed && ByFactor.Contains(listed.Indicator))
        {
            if (line.Line.MetQualityReporting is null)
            {
                draft.Assume(Quality, "the surgical center met Medicare's quality reporting requirements. One that did not is paid less");
            }
            else
            {
                draft.Check(Quality, CheckStatus.Checked);
            }
        }

        // A pass-through device is paid on its own, so the procedure's payment is cut by the share CMS's code pair file
        // gives for the two (chapter 14, 40.7): AscDeviceRule takes it, when a file for the date is loaded.
        if (line.Data.AscCodePairs.On(line.Day) is null && RateOf(line) is { Surgical: true } procedure && Paid(procedure)
            && line.Claim.FirstOrDefault(l => l.DateOfService == line.Line.DateOfService && SameCenter(l, line.Line) && IsPassThrough(line, l.Code)) is { } device)
        {
            draft.Check(DeviceOffset, CheckStatus.Skipped, new Reason(ReasonCodes.DeviceOffsetNotApplied, ("device", device.Code), ("line", device.Id)), Draft.AfterFee);
        }

        if (CostShare(line).Unknown is { } unknownShare)
        {
            draft.Check(CostSharing, CheckStatus.Skipped, unknownShare);
        }
        else
        {
            draft.Check(CostSharing, CheckStatus.Checked);
        }

        // Answers 21 and 23: JW and JZ apply to drugs with payment indicator K2, not to packaged ones (N1), and change no rate.
        var drug = RateOf(line)?.Indicator is "K2" or "N1";
        CheckModifiers(Modifiers, line, draft, line.Line.Modifiers.Where(m => !Credits.Contains(m) && m != ScreeningBecameDiagnostic && m != PhysicianSystem.TechnicalComponent && !Sides.Contains(m) && !CodeShape.IsLevelOneModifier(m) && !OnlyForEdits(line, m) && !(drug && DrugSystem.IsWaste(m))));
    }

    // After the deductible, 20 percent (chapter 14, 30); none for most preventive services, which the addenda mark; for the
    // procedures of a colorectal cancer screening that became diagnostic or therapeutic, no deductible and the year's lower
    // coinsurance (chapter 14, 30 and 40.2); and for a drug whose coinsurance the Inflation Reduction Act lowers, the copayment the
    // addendum lists.
    public override CostShare CostShare(LineContext line)
    {
        var row = RateOf(line);
        if (row?.Marks == AscRate.Preventive && !line.Line.Modifiers.Contains(ScreeningBecameDiagnostic))
        {
            return new CostShare(false, new TraceValue("Coinsurance for a preventive service", 0, Source(line, line.Data.Asc.On(line.Day)!, row.Row, "marks"), ValueFormat.Percent));
        }

        if (PreventiveServices.Became(line, base.CostShare(line), row is { Surgical: true }, o => SameCenter(o, line.Line)) is { } became)
        {
            return became;
        }

        if (line.Data.Asc.On(line.Day) is not { } release || row is null)
        {
            return base.CostShare(line);
        }

        // The addendum does not mark the drugs that prevent HIV, which have neither (chapter 18, 250.3).
        if (PreventiveServices.Lists(line) == true && !line.Line.Modifiers.Contains(ScreeningBecameDiagnostic))
        {
            return PreventiveServices.CostShare(line, base.CostShare(line), surgical: false);
        }

        var standard = base.CostShare(line);
        if (standard.Coinsurance is null)
        {
            return standard with { Unknown = new Reason(ReasonCodes.NoDataForDate, ("source", "Coinsurance"), ("date", Reason.Day(line.Day))) };
        }

        if (row is { IraCopayment: { } copayment, Rate: { } rate } && rate > 0)
        {
            // The copayment for one unit, as a share of the rate: CMS states it as a percentage below 20 (addendum BB, note 1).
            return new CostShare(true, new TraceValue("Coinsurance, as the adjusted copayment's share of the rate", copayment / rate, Source(line, release, row.Row, "ira_copayment"), ValueFormat.Percent));
        }

        return standard;
    }

    public override IEnumerable<InputNeed> Inputs(LineContext line)
    {
        if (line.Data.Asc.On(line.Day) is not { } release || release.Data.Find(line.Line.Code) is not { } row)
        {
            yield break;
        }

        var indicator = new TraceFact("ASC payment indicator", row.Indicator, Source(line, release, row.Row, "indicator"));
        if (Adjusted.Contains(row.Indicator))
        {
            yield return new InputNeed("cbsa", !ZipAreas.Places(line), "Half of the ASC rate is adjusted by the wage index of the area the ASC is in. Without it, the CBSA the ZIP code lies in gives a labeled estimate.", []) { Rule = WageIndex, Indicator = indicator };
        }

        if (row is { Surgical: true, Discounted: true } && Adjusted.Contains(row.Indicator))
        {
            yield return new InputNeed("session", false, "Other surgical procedures in the same operative session are paid at half their amount, after the highest.", [])
            {
                Rule = MultipleProcedures,
                Indicator = new TraceFact("Multiple procedure discounting", "Y", Source(line, release, row.Row, "discounted")),
            };
        }
    }

    public override Reason? Refuses(SuppliedRate rate, LineContext line) =>
        base.Refuses(rate, line) ?? (Applies(line) ? null : new Reason(ReasonCodes.RateMismatch, ("what", "payment system")));

    /// <summary>Whether two lines can be one ASC's: both in the ASC setting; those with different CBSAs are not; one without a CBSA can be either's.</summary>
    internal static bool SameCenter(LineContext a, LineContext b) => SameCenter(a.Line, b.Line);

    private static bool SameCenter(LineRequest a, LineRequest b) => a.Setting == Setting && b.Setting == Setting && (a.Cbsa is null || b.Cbsa is null || a.Cbsa == b.Cbsa);

    /// <summary>Whether the code is a device CMS pays on its own for a while.</summary>
    internal static bool IsPassThrough(LineContext line, string code) => line.Data.Asc.On(line.Day)?.Data.Find(code)?.Indicator == PassThroughDevice;

    internal static AscRate? RateOf(LineContext line) => line.Data.Asc.On(line.Day)?.Data.Find(line.Line.Code);

    /// <summary>The code's row on the date, or, without a release for it, in the last loaded one that has it, as <see cref="Lists"/> reads them.</summary>
    internal static AscRate? ListedRate(LineContext line) =>
        line.Data.Asc.On(line.Day) is { } release
            ? release.Data.Find(line.Line.Code)
            : line.Data.Asc.Releases.Select(r => r.Data.Find(line.Line.Code)).LastOrDefault(r => r is not null);

    /// <summary>What a payment indicator the ASC system pays no amount of its own for means, as the result says it.</summary>
    internal static string StatusText(string indicator) =>
        Packaged.Contains(indicator) ? $"ASC payment indicator {indicator}, packaged into the procedure it goes with"
        : NotPayable.Contains(indicator) ? $"ASC payment indicator {indicator}, which Medicare does not pay"
        : ByContractor.Contains(indicator) ? $"ASC payment indicator {indicator}, priced by the Medicare contractor, with no national amount"
        : $"ASC payment indicator {indicator}, with no national amount";

    /// <summary>Whether a typed rate can price the line in an ASC: the contractor prices it, with no national amount.</summary>
    internal static bool ByContractorOnly(AscRate rate) => ByContractor.Contains(rate.Indicator);

    /// <summary>Whether CMS pays the line at a rate of its own, adjusted or not.</summary>
    internal static bool Paid(AscRate rate) => Adjusted.Contains(rate.Indicator) || Unadjusted.Contains(rate.Indicator);

    /// <summary>Whether the line is a surgical procedure the multiple procedure discount applies to.</summary>
    internal static bool Discounted(AscRate rate) => rate is { Surgical: true, Discounted: true } && Adjusted.Contains(rate.Indicator);

    private static RowSource Source(LineContext line, Served<AscRelease> release, FileRow row, string field) => line.Data.Asc.Source(release, row, field, line.Day);
}

/// <summary>
/// The cut in a surgical procedure's payment beside a separately paid pass-through device (chapter 14, 40.7): CMS's code
/// pair file gives the share of the rate removed for a device and a procedure by the same ASC on the same day. A device
/// counts for the first pairs in the file's order that the claim has, one for each of its units, and each pair once. The
/// device's own payment does not change.
/// </summary>
internal sealed class AscDeviceRule(int position) : Adjustment
{
    public override string Rule => AscSystem.DeviceOffset;

    public override int Position => position;

    // Each procedure on its own, where a device is beside it: no other line's amount is in the cut.
    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        Procedure(line) && line.Data.AscCodePairs.On(line.Day) is not null
            && encounter.Any(o => Together(o, line) && (AscSystem.IsPassThrough(line, o.Line.Code) || Pairs(line).Any(p => p.Pair.Device == o.Line.Code)))
            ? line.Line.Id
            : null;

    public override void Apply(IReadOnlyList<Draft> linked, IReadOnlyList<LineContext> encounter)
    {
        // Each is linked alone, and one that Medicare pays nothing for has no amount to cut.
        var cuts = linked.Count == 0 ? [] : Cuts(linked[0].Line, encounter).Where(c => c.Pair.Share > 0).ToList();
        if (cuts.Count == 0)
        {
            return;
        }

        var draft = linked[0];

        // Each pair's share is of the rate for one procedure, before any other pair's cut.
        var before = draft.Running!;
        var rate = draft.Line.Units == 1 ? before : draft.Trace.Add(Rule, "Amount for one procedure", Operation.Divide, [before, draft.Line.UnitsValue]);
        // What is left of that one procedure, which its cuts together cannot exceed; the line's other units stay whole.
        var left = rate;
        foreach (var (release, pair, device) in cuts)
        {
            var share = new TraceValue("Share CMS removes for the device and the procedure", pair.Share, draft.Line.Data.AscCodePairs.Source(release, pair.Row, "share", draft.Line.Day), ValueFormat.Percent);
            var cut = draft.Trace.Add(Rule, "Cut for the separately paid device", Operation.Multiply, [rate, share], true, facts: [new TraceFact("Device", $"{pair.Device}, line {device}", new EntrySource("code"))]);
            if (cut.Value > left.Value)
            {
                cut = draft.Trace.Add(Rule, "Cut, no more than what is left of the procedure", Operation.LesserOf, [cut, left]);
            }

            draft.Change(Rule, "After the cut for the separately paid device", Operation.Subtract, cut, true);
            left = draft.Line.Units == 1 ? draft.Running! : cuts.Count == 1 ? left : draft.Trace.Add(Rule, "Left of the one procedure", Operation.Subtract, [left, cut]);
        }

        // The cuts are of one of the line's procedures, so the discount ranks the others at the whole rate.
        if (draft.Line.Units > 1)
        {
            draft.Whole = rate;
        }
    }

    private static List<(Served<AscCodePairs> Release, AscCodePair Pair, string Device)> Cuts(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        var together = encounter.Where(o => Together(o, line)).ToList();
        var cuts = new List<(Served<AscCodePairs>, AscCodePair, string)>();
        foreach (var devices in together.GroupBy(o => o.Line.Code, StringComparer.Ordinal))
        {
            var units = devices.Sum(d => d.Units);
            foreach (var (release, pair) in Pairs(line).Where(p => p.Pair.Device == devices.Key))
            {
                // Billed on several lines, or in several units, a procedure is still one pair with the device.
                if (units < 1)
                {
                    break;
                }

                if (together.FirstOrDefault(o => o.Line.Code == pair.Procedure && Procedure(o)) is not { } procedure)
                {
                    continue;
                }

                units--;
                if (procedure.Line.Id == line.Line.Id)
                {
                    cuts.Add((release, pair, devices.First().Line.Id));
                }
            }
        }

        return cuts;
    }

    // In the file's order; a later quarter's file adds pairs after those before it.
    private static IEnumerable<(Served<AscCodePairs> Release, AscCodePair Pair)> Pairs(LineContext line) =>
        line.Data.AscCodePairs.AllOn(line.Day)
            .SelectMany(r => r.Data.Pairs.Where(p => p.On(line.Day)).Select(p => (Release: r, Pair: p)))
            .OrderBy(p => p.Pair.Effective).ThenBy(p => p.Pair.Row.Number);

    private static bool Procedure(LineContext line) => AscSystem.RateOf(line) is { Surgical: true } rate && AscSystem.Paid(rate);

    private static bool Together(LineContext other, LineContext line) => other.Line.DateOfService == line.Line.DateOfService && AscSystem.SameCenter(other, line);
}

/// <summary>
/// The multiple procedure discount (42 CFR 416.172(e); chapter 14, 40.5): of the surgical procedures in one operative
/// session that CMS marks for discounting, the highest is paid in full and each other at 50 percent, units of one code
/// counting as procedures. It is the last pricing step, and ranks by the lower of the charge and the amount, which the
/// running amount already is after the charge cap. Lines on one day with the same session label, or none, and the same
/// CBSA are one session at one ASC.
/// </summary>
internal sealed class AscMultipleProcedureRule(int position) : Adjustment
{
    public override string Rule => AscSystem.MultipleProcedures;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        AscSystem.RateOf(line) is { } rate && AscSystem.Discounted(rate) ? $"{line.Line.DateOfService:yyyy-MM-dd}|{line.Line.Session}|{Area(line)}" : null;

    // The center's CBSA as the line is priced in: entered, or the one its ZIP code lies in, so how a location was entered
    // never splits one center's procedures.
    private static string? Area(LineContext line) =>
        line.Line.Cbsa ?? (line.Data.AscWageIndex.On(line.Day) is { } release ? ZipAreas.Find(line, release).Placed?.Area : null) ?? line.Line.Zip;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) =>
        Link(line, encounter) is { } key && (line.Units > 1 || encounter.Any(o => o != line && Link(o, encounter) == key)) && line.Data.Policy.Find(AscSystem.DiscountShare, line.Day) is null
            ? new Reason(ReasonCodes.NoDataForDate, ("source", "ASC multiple procedure share"), ("date", Reason.Day(line.Day)))
            : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        var parameter = linked[0].Line.Data.Policy.Find(AscSystem.DiscountShare, linked[0].Line.Day)!;
        var share = new TraceValue("Share paid for each procedure after the first", parameter.Value, new PolicySource(parameter), ValueFormat.Percent);

        // Each unit is a procedure, at its line's amount for one unit. Of equal amounts, as entered.
        var first = linked.Select((d, i) => (Draft: d, Index: i)).OrderByDescending(x => Whole(x.Draft)?.Value ?? (x.Draft.Running!.Value / x.Draft.Line.Units)).ThenBy(x => x.Index).First().Draft;
        foreach (var draft in linked)
        {
            var units = draft.Line.Units;
            if (draft != first)
            {
                draft.Change(Rule, "After the multiple procedure discount", Operation.Multiply, share, true);
            }
            else if (Whole(draft) is { } whole)
            {
                // A procedure not cut for a device in full, the others, the cut one among them, at the discount.
                draft.Change(Rule, "Amount of the other procedures on the line", Operation.Subtract, whole);
                draft.Change(Rule, "The other procedures at the discount", Operation.Multiply, share, true);
                draft.Change(Rule, "After the multiple procedure discount", Operation.Add, whole, true);
            }
            else if (units > 1)
            {
                // The first unit in full, the others at the discount.
                var paid = new TraceValue("Share paid across the units: the first in full, the others at the discount", (1 + (share.Value * (units - 1))) / units, new StatedByRule(Rule), ValueFormat.Percent);
                draft.Change(Rule, "After the multiple procedure discount", Operation.Multiply, paid, true);
            }
        }
    }

    // The amount of one of the line's procedures beside another cut for a device. A charge below the line's amount is the
    // line's, not a procedure's, so it is shared equally.
    private static TraceValue? Whole(Draft draft) => draft.BeforeCap is { } amount && draft.Running!.Value < amount ? null : draft.Whole;
}

/// <summary>
/// An ancillary service is paid only with a covered surgical procedure by the same ASC on the same date (chapter 14,
/// 40): one in the encounter, or in claims history Breaking B cannot see. Lines with different CBSAs are different
/// ASCs; one without a CBSA, which a service paid at the national rate needs none of, can be either.
/// </summary>
internal sealed class AscAncillaryRule(int position) : Adjustment
{
    public override string Rule => AscSystem.Ancillary;

    public override int Position => position;

    // Each line on its own: the check changes no amount, so an ancillary service that cannot be priced takes nothing
    // from the others, and no line shares another's date basis.
    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        AscSystem.RateOf(line) is { Surgical: false } && encounter.Any(o => Surgery(o, line)) ? line.Line.Id : null;

    public override Reason? Assumes(LineContext line, IReadOnlyList<LineContext> encounter) =>
        AscSystem.RateOf(line) is { Surgical: false }
            ? new Reason(ReasonCodes.NeedsClaimInformation, ("what", "a covered surgical procedure by the same ASC on the same date, without which Medicare does not pay the ancillary service"))
            : null;

    // Nothing to change: the check is that the surgical procedure is there.
    public override void Apply(IReadOnlyList<Draft> linked)
    {
    }

    private static bool Surgery(LineContext other, LineContext line) =>
        AscSystem.RateOf(other) is { Surgical: true } rate && AscSystem.Paid(rate) && other.Line.DateOfService == line.Line.DateOfService
        && AscSystem.SameCenter(other, line);
}
