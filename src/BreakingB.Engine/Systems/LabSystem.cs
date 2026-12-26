using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>Clinical laboratory fee schedule (PS-CLFS). See docs/payment-systems/clinical-lab.md.</summary>
public sealed class LabSystem : PaymentSystem
{
    internal const string BloodMatching = "clinical-lab.blood-matching";
    internal const string CostSharing = "clinical-lab.cost-sharing";
    internal const string LesserOf = "clinical-lab.lesser-of";
    internal const string Modifiers = "clinical-lab.modifiers";
    internal const string Outpatient = "clinical-lab.hospital-outpatient";
    internal const string Panels = "clinical-lab.panels";
    internal const string Rate = "clinical-lab.rate";
    internal const string SpecimenCollection = "clinical-lab.specimen-collection";

    // The Level II specimen collection codes (chapter 16, 60.1.2), priced from the file like tests.
    private static readonly FrozenSet<string> CollectionCodes = FrozenSet.Create("G0471", "P9612", "P9615");

    // The travel allowance for collecting a specimen, by the mile and at a flat rate (chapter 16, 60.2).
    private static readonly FrozenSet<string> TravelCodes = FrozenSet.Create("P9603", "P9604");

    // What the codes of whole blood and blood products start with.
    private const string BloodProduct = "P90";

    // A test waived under the Clinical Laboratory Improvement Amendments: the file lists it as a row of its own.
    private const string Waived = "QW";

    // HCPCS pricing indicator: "Price subject to national limitation amount", under "Clinical Lab Fee Schedule" (HCPCS record layout).
    private const string LabSchedule = "21";

    public override string Id => "clinical-lab";

    // The rates are national, so no location is needed.
    public override IReadOnlyList<string> BaseDatasets { get; } = ["clinical-lab", "hcpcs"];

    public override IReadOnlyList<Adjustment> Adjustments { get; } = [new ChargeCap(LesserOf, 1)];

    // A code the code set puts on this fee schedule, or one the file lists, on the date or, without a release for the
    // date, in any loaded one; so a missing or held release is reported as such.
    // In a hospital outpatient department, a test the claim packages is the OPPS's (status indicator Q4).
    public override bool Applies(LineContext line) =>
        !OppsSystem.Pays(line) && !PhysicianSystem.PaysInterpretation(line) && (line.Code?.Pricing == LabSchedule
        || TravelCodes.Contains(line.Line.Code)
        || (line.Data.Lab.On(line.Day) is { } release ? release.Data.Lists(line.Line.Code) : line.Data.Lab.Releases.Any(r => r.Data.Lists(line.Line.Code))));

    // A test on a hospital's outpatient claim is tested with the claim's other lines (IOCE specification, 4.1).
    public override EditSetting? EditSettingOf(LineContext line) => line.Line.Setting == OppsSystem.Setting ? Engine.EditSetting.OutpatientHospital : EditSetting;

    // Assignment is mandatory; an unassigned claim is processed as assigned (chapter 16, 30.1).
    public override bool AssignmentRequired(LineContext line) => true;

    public override TraceValue? FindRate(LineContext line, Draft draft)
    {
        // CMS sets a rate per mile each year, which the file does not list. The laboratory divides the allowance among the
        // patients it collected from, and a line does not say how many (chapter 16, 60.2).
        if (TravelCodes.Contains(line.Line.Code))
        {
            draft.Unavailable(new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the travel allowance for collecting a specimen, which Medicare sets by the mile and the laboratory divides among the patients it collected from")));
            return null;
        }

        if (line.Data.Lab.On(line.Day) is not { } release)
        {
            draft.Unavailable(line.Data.Missing(line.Data.Lab, line.Day));
            return null;
        }

        var waived = line.Line.Modifiers.Contains(Waived) ? release.Data.Find(line.Line.Code, Waived) : null;
        // The code set may put a code on the schedule that the quarter's file has no rate for; no source says who prices it.
        if ((waived ?? release.Data.Find(line.Line.Code)) is not { } rate)
        {
            draft.Unavailable(new Reason(ReasonCodes.NoRateListed, ("source", line.Data.Lab.Title.ToLowerInvariant()), ("code", line.Line.Code), ("date", Reason.Day(line.Day))));
            return null;
        }

        if (rate.Effective > line.Day)
        {
            draft.Unavailable(new Reason(ReasonCodes.CodeNotYet, ("code", line.Line.Code), ("day", Reason.Day(rate.Effective))));
            return null;
        }

        if (!rate.National)
        {
            draft.Unavailable(new Reason(ReasonCodes.ContractorPriced));
            return null;
        }

        draft.Geography = Geography.Uniform;
        draft.RateSource = line.Data.Lab.Rate(release, line.Day);
        return draft.Trace.Add(Rate, "Amount for one test", Operation.Take, [new TraceValue("Fee schedule rate", rate.Rate, Source(line, release, rate.Row, "rate"))]);
    }

    // CMS names two CPT modifiers for a test done more than once in a day, each paid as a test (chapter 16, 100.5.1): the
    // one for a distinct service, and one of those that can bypass a code pair edit. No other of these changes a test's rate.
    protected override IReadOnlyList<string> NeutralRoles { get; } = [PaymentModifierRoles.DistinctService, PaymentModifierRoles.EditAssociated];

    public override void Calculate(LineContext line, Draft draft, TraceValue rate) =>
        draft.Found(draft.Trace.Add(Rate, "Fee schedule amount", Operation.Multiply, [rate, line.UnitsValue], true));

    public override void Check(LineContext line, Draft draft)
    {
        // A hospital's outpatient test is packaged, paid at another rate or with cost sharing, depending on the hospital
        // and the other services that day (chapter 16, 30.3), which a line cannot show. On a hospital's claim the OPPS decided
        // that already: this fee schedule prices only the tests it does not package.
        if (line.Line.Setting != OppsSystem.Setting)
        {
            draft.Assume(Outpatient, "a practice or an independent laboratory bills the test. Medicare pays a hospital's outpatient tests another way");
        }

        // Without the parameter for the date, the patient's share is unknown, as the amounts say.
        if (line.Data.Policy.Find(Policy.LabCostSharing, line.Day) is not null)
        {
            draft.Check(CostSharing, CheckStatus.Checked);
        }
        else
        {
            draft.Check(CostSharing, CheckStatus.Skipped, new Reason(ReasonCodes.NotImplementedInRelease, ("what", "cost sharing for dates before the earliest one its rules record")));
        }

        // A collection fee is paid only for some patients and specimens, and once a type for an encounter (60.1); the
        // travel allowance, only with one (60.2).
        if (CollectionCodes.Contains(line.Line.Code) || TravelCodes.Contains(line.Line.Code))
        {
            draft.Check(
                SpecimenCollection,
                CheckStatus.Skipped,
                new Reason(ReasonCodes.NeedsClaimInformation, ("what", "whether the patient, the specimen and the encounter qualify for a collection fee")),
                Draft.AfterFee);
        }

        // From 2019, a chemistry panel whose parts were all performed is billed by its own code, or the claim is returned;
        // before, it was paid at the lesser of its rate and its parts' (chapter 16, 90.2, 90.3). The panels and their parts
        // are Level I codes, and which parts make a panel is not read, so a Level I test says the rule was not applied.
        if (CodeShape.IsLevelOne(line.Line.Code))
        {
            draft.Check(Panels, CheckStatus.Skipped, new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the chemistry panel rules, under which a claim billing all of a panel's parts on separate lines is returned")), Draft.AfterFee);
        }

        // Some tests billed with blood products are taken to match the blood, and are not paid on the fee schedule
        // (chapter 16, 100.3). They are Level I codes, so a Level I test beside a blood product says so.
        if (CodeShape.IsLevelOne(line.Line.Code) && line.Claim.Any(l => l.Code.StartsWith(BloodProduct, StringComparison.Ordinal)))
        {
            draft.Check(BloodMatching, CheckStatus.Skipped, new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the rule that some tests billed with blood products are taken to match the blood and are not paid on this fee schedule")), [AmountKind.FeeSchedule, .. Draft.AfterFee]);
        }

        var unknown = line.Line.Modifiers.Where(m => m != Waived && !NamesDepartment(line, m) && !OnlyForEdits(line, m)).Distinct().ToList();
        if (unknown.Count == 0)
        {
            draft.Check(Modifiers, CheckStatus.Checked);
        }
        else
        {
            draft.Check(Modifiers, CheckStatus.PartiallyChecked, new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"payment rules for modifier {string.Join(", ", unknown)}")), Draft.AfterFee);
        }
    }

    // Neither the deductible nor coinsurance applies to tests paid on the fee schedule; assignment is mandatory (S2, 30.1, 30.2).
    public override CostShare CostShare(LineContext line) =>
        line.Data.Policy.Find(Policy.LabCostSharing, line.Day) is { } none
            ? new CostShare(false, new TraceValue("Coinsurance", none.Value, new PolicySource(none), ValueFormat.Percent))
            : base.CostShare(line) with { Unknown = new Reason(ReasonCodes.NoDataForDate, ("source", "Coinsurance"), ("date", Reason.Day(line.Day))) };

    public override Reason? Refuses(SuppliedRate rate, LineContext line) =>
        base.Refuses(rate, line) ?? (Applies(line) ? null : new Reason(ReasonCodes.RateMismatch, ("what", "payment system")));

    private static RowSource Source(LineContext line, Served<LabRelease> release, FileRow row, string field) => line.Data.Lab.Source(release, row, field, line.Day);
}
