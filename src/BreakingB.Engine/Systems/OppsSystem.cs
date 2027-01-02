using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace BreakingB.Engine;

/// <summary>
/// Hospital outpatient prospective payment system (OPPS, PS-OPPS): the facility payment to a hospital for an
/// outpatient's services, beside the physician fee schedule's professional payment, never added to it (PS-04). See
/// docs/payment-systems/opps.md.
/// </summary>
public sealed class OppsSystem : PaymentSystem
{
    /// <summary>The setting of a hospital outpatient department, on a 13x claim.</summary>
    public const string Setting = "outpatientHospital";

    internal const string CodingEdits = "opps.coding-edits";
    internal const string CostOfLiving = "opps.cost-of-living";
    internal const string CostSharing = "opps.cost-sharing";
    internal const string Modifiers = "opps.modifiers";
    internal const string MultipleProcedures = "opps.multiple-procedures";
    internal const string OffCampus = "opps.off-campus";
    internal const string OlderImaging = "opps.older-imaging";
    internal const string Outliers = "opps.outliers";
    internal const string Packaging = "opps.packaging";
    internal const string Quality = "opps.quality-reporting";
    internal const string Rate = "opps.rate";
    internal const string RemedyOffset = "opps.remedy-offset";
    internal const string RuralAdjustment = "opps.rural-adjustment";
    internal const string WageIndex = "opps.wage-index";

    internal const string CopaymentCap = "opps-copayment-cap";
    internal const string LaborShare = "opps-labor-share";
    internal const string DiscountShare = "opps-multiple-procedure";
    internal const string TerminatedShare = "opps-terminated-procedure";
    internal const string OffsetRatio = "opps-remedy-offset";
    internal const string ReportingRatio = "opps-reporting-ratio";
    internal const string RuralFactor = "opps-rural-adjustment";

    // Whole blood and packed red cells, which the blood deductible covers when the hospital charges for the blood itself
    // (chapter 4, 231.2): the codes the CY 2026 OPPS Pricer applies it to (blood-rank-2026.csv, read 2026-12-19).
    private static readonly FrozenSet<string> DeductibleBlood =
        FrozenSet.Create("P9010", "P9016", "P9021", "P9022", "P9027", "P9038", "P9039", "P9040", "P9051", "P9054", "P9056", "P9057", "P9058");

    // Status indicators (addendum D1) whose rate a hospital is paid, adjusted as the final rule's steps say.
    internal static readonly FrozenSet<string> Priced = FrozenSet.Create("G", "J1", "J2", "K", "O1", "Q1", "Q2", "Q3", "R", "S", "S1", "T", "U", "V");

    // Wage adjusted: R, U, drugs and skin substitutes are not (CY 2026 final rule, 90 FR 53448, steps 1 to 7). Software as a
    // medical service (O1), from 2027, is paid as S is (91 FR 70284, sections X.B and X.C).
    private static readonly FrozenSet<string> Wage = FrozenSet.Create("J1", "J2", "O1", "P", "Q1", "Q2", "Q3", "S", "T", "V");

    // The reduction for failing quality reporting: not for New Technology APCs, drugs or skin substitutes (chapter 4, 10.6.2.2; 90 FR 53448).
    private static readonly FrozenSet<string> Reduced = FrozenSet.Create("J1", "J2", "P", "Q1", "Q2", "Q3", "R", "S", "T", "U", "V");

    // The 340B remedy offset, for the hospitals in addendum R (addendum B's notes).
    private static readonly FrozenSet<string> Offset = FrozenSet.Create("J1", "J2", "P", "Q1", "Q2", "Q3", "R", "S", "S1", "T", "U", "V");

    // Not raised for a rural sole community hospital: separately paid drugs and biologicals, items paid at charges reduced
    // to cost and pass-through devices (chapter 4, 10.6.1; 42 CFR 419.43(g)(4)). The yearly rules add brachytherapy sources
    // (90 FR 53448), which neither of those names and CMS's OPPS Pricer 2026.2 raises (BloodProductAndBrachytherapy2026):
    // what CMS pays is followed here, and the estimate says so.
    private static readonly FrozenSet<string> NotRural = FrozenSet.Create("F", "G", "H", "H1", "K", "K1");

    // Raised for a rural sole community hospital: not the indicators above, nor skin substitutes (S1), which CMS's OPPS
    // Pricer 2026.2 leaves out of the adjustment (calculateWageAdjustedPaymentAndSchAdj).
    private static bool RuralRaises(string indicator) => !NotRural.Contains(indicator) && indicator != "S1";

    // Not packaged into a comprehensive APC, by status indicator (addendum J, C-APC exclusions; chapter 4, 10.2.3). O1 is
    // always a New Technology APC, which addendum J excludes (91 FR 70284, section X.B).
    internal static readonly FrozenSet<string> Excluded = FrozenSet.Create("F", "G", "H", "H1", "K1", "L", "O1", "U");

    // Unclassified drugs and biologicals, excluded from comprehensive APC packaging by code.
    internal const string UnclassifiedDrug = "C9399";

    // Not paid under the OPPS; packaged; or paid at the hospital's cost.
    private static readonly FrozenDictionary<string, string> NotOpps = new Dictionary<string, string>
    {
        ["B"] = "status indicator B, a code the OPPS does not recognize on an outpatient hospital claim; another code may be",
        ["C"] = "status indicator C, an inpatient procedure",
        ["M"] = "status indicator M, not billable to the Medicare contractor",
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, string> AtCost = new Dictionary<string, string>
    {
        ["F"] = "status indicator F, paid at reasonable cost",
        ["H"] = "status indicator H, a pass-through device paid at charges reduced to cost",
        ["H1"] = "status indicator H1, a non-opioid device paid at charges reduced to cost",
        ["L"] = "status indicator L, a vaccine paid at reasonable cost",
    }.ToFrozenDictionary();

    // Not priced by this version: a per diem, and a payment limited by the outpatient amount of what it goes with.
    private static readonly FrozenDictionary<string, string> Unpriced = new Dictionary<string, string>
    {
        ["K1"] = "status indicator K1, the payment limit of a non-opioid drug for post-surgical pain relief",
        ["P"] = "status indicator P, partial hospitalization and intensive outpatient per diem payment",
    }.ToFrozenDictionary();

    // Packaged services, and those Medicare does not pay (addendum D1).
    private static readonly FrozenSet<string> NotPayable = FrozenSet.Create("D", "E1", "E2");

    /// <summary>Whether the indicator says that a hospital provides the service to its outpatients, however it is paid.</summary>
    internal static bool IsHospitals(string indicator) =>
        Priced.Contains(indicator) || AtCost.ContainsKey(indicator) || Unpriced.ContainsKey(indicator) || indicator is "N" or "Q4";

    // Drugs, brachytherapy sources, blood, devices, skin substitutes and vaccines: things, which are no clinician's service.
    private static readonly FrozenSet<string> Items = FrozenSet.Create("F", "G", "H", "H1", "K", "K1", "L", "R", "S1", "U");

    /// <summary>
    /// Whether the OPPS pays or packages the code as an item rather than a service. Of the packaged codes, which hold both,
    /// the supplies and radiopharmaceuticals (A codes) and the skin substitutes (Q4 codes) are.
    /// </summary>
    internal static bool IsItem(LineContext line) =>
        RowOf(line) is { Indicator: var indicator }
        && (Items.Contains(indicator)
            || (indicator == "N" && !CodeShape.IsLevelOne(line.Line.Code) && (line.Line.Code.StartsWith('A') || line.Line.Code.StartsWith("Q4", StringComparison.Ordinal))));

    /// <summary>What a status indicator the OPPS does not price means, as the result says it.</summary>
    internal static string StatusText(string indicator) =>
        NotOpps.TryGetValue(indicator, out var notOpps) ? notOpps
        : AtCost.TryGetValue(indicator, out var atCost) ? atCost
        : Unpriced.TryGetValue(indicator, out var unpriced) ? unpriced
        : indicator == "N" ? "status indicator N, packaged into the payment for other services"
        : indicator == "Q4" ? "status indicator Q4, a laboratory test packaged with a service on the claim with status indicator J1, J2, S, T, V, Q1, Q2 or Q3"
        : NotPayable.Contains(indicator) ? $"status indicator {indicator}, which Medicare does not pay"
        : $"status indicator {indicator}";

    public override string Id => "opps";

    /// <summary>A hospital takes what Medicare allows as payment in full.</summary>
    public override bool MayCollectMore(LineContext line) => false;

    // Chapter 4, 250.2: a critical access hospital's outpatient services are paid at cost, not under the OPPS.
    public override string? PaidAtCost => "its own services";

    // The Level I modifiers it reads: those an Admin confirmed for a role the outpatient discount applies (ADR 0021) or as
    // able to bypass a code pair edit, which changes no rate (IOCE specification, 4.1; beside critical care one does, and
    // that packaging is not priced), and those the code editor excludes from the discount. Any other leaves the line
    // unpriced, as elsewhere.
    public override bool ReadsLevelOneModifiers => true;

    /// <summary>
    /// The code editor's files for the line's date with the lists packaging needs, or why the line cannot use them: what
    /// <see cref="EditorOf"/> says, or the files were loaded before this version read those lists.
    /// </summary>
    internal static (CodeEditorData? Data, Reason? Problem) PackagingLists(LineContext line)
    {
        var (editor, problem) = EditorOf(line);
        return editor is { ReadsPackagingLists: false }
            ? (null, new Reason(ReasonCodes.NotImplementedInRelease, ("what", "telling what the claim packages until CMS's code editor files are read again for their packaging lists")))
            : (editor, problem);
    }

    /// <summary>The code's row on those lists; null when they cannot be used or do not have it.</summary>
    internal static EditorCode? Packages(LineContext line, LineRequest other) =>
        PackagingLists(line with { Line = other }).Data?.Code(other.Code, line.Day);

    private static readonly FrozenSet<string> TherapyPlans = FrozenSet.Create("GN", "GO", "GP");

    /// <summary>
    /// Whether the physician fee schedule pays the hospital for a service the OPPS pays or packages otherwise: a wound care
    /// or similar service under a therapy plan, and advance care planning on the date of an annual wellness visit. The code
    /// editor gives the line status indicator A, and no service on the claim packages it.
    /// </summary>
    internal static bool PaidByPhysicianSchedule(LineContext line, LineRequest other) =>
        Packages(line, other) is { } code
        && ((code.TherapyConditional && other.Modifiers.Any(TherapyPlans.Contains))
            || (code.AdvanceCarePlanning && ClaimOf(line).Any(l => l.DateOfService == other.DateOfService && Packages(line, l) is { AnnualWellnessVisit: true })));

    private static readonly string[] OwnRoles =
    [
        PaymentModifierRoles.Bilateral, PaymentModifierRoles.DistinctService, PaymentModifierRoles.EditAssociated, PaymentModifierRoles.ReducedServices, PaymentModifierRoles.RepeatByOtherPractitioner, PaymentModifierRoles.RepeatBySamePractitioner,
        PaymentModifierRoles.TerminatedAfterAnesthesia, PaymentModifierRoles.TerminatedBeforeAnesthesia,
    ];

    /// <summary>A Level I modifier on the line that the system does not read on the day, if any.</summary>
    internal static string? UnreadLevelOne(Snapshot data, LineRequest line, DateOnly day) =>
        line.Modifiers.FirstOrDefault(m => CodeShape.IsLevelOneModifier(m)
            && !PaymentModifierRoles.Listed(data, m, OwnRoles)
            && data.CodeEditor.On(day)?.Data.Modifier(m, day) is not { NonDiscount: true });

    /// <summary>
    /// The code editor's files for the line's date, or why the line cannot use them: none are loaded for the date, or they
    /// were loaded without the Level I rows a Level I code or modifier on the line needs.
    /// </summary>
    internal static (CodeEditorData? Data, Reason? Problem) EditorOf(LineContext line)
    {
        if (line.Data.CodeEditor.On(line.Day) is not { } editor || editor.Data.Version(line.Day) is null)
        {
            return (null, line.Data.Missing(line.Data.CodeEditor, line.Day));
        }

        return editor.Data.Filtered && (CodeShape.IsLevelOne(line.Line.Code) || line.Line.Modifiers.Any(CodeShape.IsLevelOneModifier))
            ? (null, new Reason(ReasonCodes.LevelOneRowsFiltered))
            : (editor.Data, null);
    }

    /// <summary>
    /// The status indicator a line paid on its own is paid under: a conditionally packaged service takes its APC's standard
    /// one (IOCE specification, 5.4.1). Null when addendum A, which gives it, is not loaded for the date or lacks the APC.
    /// </summary>
    internal static string? PaidIndicator(LineContext line, OppsRate row) =>
        row.Indicator is not ("Q1" or "Q2" or "Q3") ? row.Indicator
        : row.Apc is { } apc ? line.Data.OppsApc.On(line.Day)?.Data.GetValueOrDefault(apc)?.Indicator
        : null;

    /// <summary>
    /// Whether the line is a service with status indicator Q1 or Q2 paid on its own, which the code editor pays for one unit
    /// whatever the units billed (IOCE specification, 5.4.1; payment adjustment flag 11).
    /// </summary>
    internal static bool OneUnit(LineContext line) =>
        line.Units > 1 && RowOf(line)?.Indicator is "Q1" or "Q2" && OppsClaim.Of(line).Outcome(line.Line.Id) is null or OppsClaim.Kept;

    /// <summary>The units the line is paid for.</summary>
    internal static decimal PaidUnits(LineContext line) => OneUnit(line) ? 1 : line.Units;

    /// <summary>Whether the line is a procedure discontinued before anesthesia, or reduced, by the modifiers confirmed for those roles (IOCE specification, 5.3).</summary>
    internal static bool Terminated(LineContext line) =>
        PaymentModifierRoles.Has(line, PaymentModifierRoles.TerminatedBeforeAnesthesia) || PaymentModifierRoles.Has(line, PaymentModifierRoles.ReducedServices);

    /// <summary>Whether the line is a procedure discontinued before or after anesthesia, or reduced.</summary>
    internal static bool Discontinued(LineContext line) => Terminated(line) || PaymentModifierRoles.Has(line, PaymentModifierRoles.TerminatedAfterAnesthesia);

    /// <summary>
    /// Whether the line carries the bilateral modifier on a conditionally or independently bilateral code, which is paid for
    /// both sides; null when the code editor's files cannot tell.
    /// </summary>
    internal static bool? BothSides(LineContext line) =>
        !PaymentModifierRoles.Has(line, PaymentModifierRoles.Bilateral) ? false
        : EditorOf(line).Data is not { } editor ? null
        : editor.Code(line.Line.Code, line.Day)?.Bilateral is BilateralKind.Conditional or BilateralKind.Independent;

    /// <summary>
    /// Whether a coding edit denies the line, or the code editor rejects it: an inherently bilateral procedure billed more
    /// than once on its date without a repeat procedure modifier (edit 17). The discount ignores it (IOCE specification, 5.3).
    /// A line that makes CMS return the whole claim is not rejected: what it would do once corrected is not known, so the
    /// lines that depend on it wait (EDI-07).
    /// </summary>
    internal static bool Rejected(LineContext line) =>
        Engine.CodingEdits.DeniedOnHospitalClaim(line).Contains(line.Line.Id) || InherentlyBilateralTwice(line);

    internal static bool InherentlyBilateralTwice(LineContext line) =>
        EditorOf(line).Data?.Code(line.Line.Code, line.Day) is { Bilateral: BilateralKind.Inherent }
        && Returned(line, RowOf(line)) is null
        && Repeated(line, RowOf(line))?.Code is ReasonCodes.LinesConflict or ReasonCodes.InputInvalid;

    // The hospitals, the final rule's addenda and the Provider Specific File are no base: a missing one is reported where needed.
    public override IReadOnlyList<string> BaseDatasets { get; } = ["hcpcs", "opps"];

    protected override IReadOnlyList<string> OtherDatasets { get; } = ["asc-wage-index", "hospital-enrollments", "ioce", "ipps-wage-index", "opps-apc", "opps-drug-costs", "opps-hospitals", "opps-rule", "opps-wage-index", "opsf", "part-b-drugs", "zcta-county"];

    // Packaging across the claim first, then the multiple procedure discount on what is still paid (chapter 4, 10.4, 10.5).
    public override IReadOnlyList<Adjustment> Adjustments { get; } = [new OppsPackagingRule(1), new OppsMultipleProcedureRule(2)];

    public override EditSetting? EditSetting => Engine.EditSetting.OutpatientHospital;

    // The CY 2027 final rule (91 FR 70284, sections V.C, X.A and X.C).
    private static readonly DateOnly CostOfLivingStart = new(2027, 1, 1);

    public override IReadOnlyList<MethodChange> MethodChanges { get; } =
    [
        new(CostOfLivingStart, "the calendar year 2027 OPPS changes: 340B drug payment, imaging without contrast in off-campus departments, and the cost-of-living adjustment in Alaska and Hawaii", true),
    ];

    /// <summary>The OPPS row of the code: on the date, or, without a release for it, in the latest loaded one.</summary>
    internal static OppsRate? RowOf(LineContext line, string code) =>
        line.Data.Opps.On(line.Day) is { } release ? release.Data.Find(code) : line.Data.Opps.Releases.Select(r => r.Data.Find(code)).LastOrDefault(r => r is not null);

    internal static OppsRate? RowOf(LineContext line) => RowOf(line, line.Line.Code);

    // In a hospital outpatient department, for a code addendum B lists and another system does not pay, or a Level I code
    // a release left out without CPT content. A conditionally packaged laboratory test is the OPPS's only when the claim
    // packages it; otherwise the laboratory fee schedule pays it (chapter 4, 10.4).
    public override bool Applies(LineContext line) => Pays(line);

    /// <summary>Whether the OPPS pays the line, so no other system pays the hospital for it.</summary>
    public static bool Pays(LineContext line)
    {
        if (line.Line.Setting != Setting || PhysicianSystem.ReadsOnly(line.Line, line.Data, line.Day))
        {
            return false;
        }

        // Without addendum B, whether the OPPS pays the line or packages it is not known, so no other system takes it:
        // the OPPS says what is missing (chapter 4, 10.1.1).
        if (line.Data.Opps.On(line.Day) is null && RowOf(line) is null)
        {
            return true;
        }

        if (RowOf(line) is { } row)
        {
            // What the claim decides for a line is the OPPS's, whoever would pay it on another claim: a comprehensive APC
            // packages a service another fee schedule pays elsewhere (90 FR 53448, II.A.2.b), and no other service on the
            // date of an inpatient-only procedure is paid (chapter 4, 180.7).
            if (OppsClaim.Of(line).Outcome(line.Line.Id) is not null || (line.Data.Opps.On(line.Day) is null && CouldDecide(line, row)))
            {
                return true;
            }

            if (PaidByPhysicianSchedule(line, line.Line))
            {
                return false;
            }

            if (row.Indicator is "A" or "Y")
            {
                return Unseen(line).Count > 0;
            }

            return row.Indicator != "Q4" || PackagesLab(line) || Unseen(line).Count > 0;
        }

        return CodeShape.IsLevelOne(line.Line.Code) && line.Data.Opps.On(line.Day) is { } release && line.Data.WithoutLevelOne.Contains(release.Release);
    }

    /// <summary>
    /// Whether an unseen line with these modifiers could change the services on every date of its claim: with modifier
    /// CA, an inpatient-only procedure makes one payment for all of them (chapter 4, 180.7).
    /// </summary>
    public static bool ChangesEveryDate(IEnumerable<string> modifiers) => modifiers.Contains(OppsClaim.Expired);

    /// <summary>
    /// Whether a line of its claim the engine is not given could change a hospital outpatient service's estimate
    /// (ENG-09, EDI-07), as <see cref="OppsClaim.DependsOnUnseen"/> decides.
    /// </summary>
    /// <param name="sameDate">
    /// Whether such a line may share the service's date of service, or the service is on the date of an inpatient-only
    /// procedure, where such a line could be the one that lets it be paid.
    /// </param>
    public static bool ClaimDecides(Snapshot data, string code, DateOnly day, bool sameDate)
    {
        if (data.Opps.On(day) is not { } release)
        {
            return false;
        }

        // A code addendum B does not list is another system's, unless it is a Level I code a release left out without CPT
        // content, which the OPPS prices as the engine does (Pays).
        var row = release.Data.Find(code);
        return (row is not null || (CodeShape.IsLevelOne(code) && data.WithoutLevelOne.Contains(release.Release)))
            && OppsClaim.DependsOnUnseen(data, day, row, code, sameDate);
    }

    /// <summary>Whether addendum B gives the code status indicator C, an inpatient-only procedure, on the date.</summary>
    public static bool IsInpatientOnly(Snapshot data, string code, DateOnly day) =>
        data.Opps.On(day)?.Data.Find(code)?.Indicator == OppsClaim.InpatientOnlyIndicator;

    /// <summary>Whether the system finds a rate of the line's own for the row, from the data alone.</summary>
    internal static bool Prices(LineContext context, LineRequest line, OppsRate? row) =>
        row is { Rate: not null } && Priced.Contains(row.Indicator) && UnreadLevelOne(context.Data, line, context.Day) is null;

    /// <summary>
    /// The lines of the line's claim to the same hospital, itself included, in the order entered. A line for reading a test's
    /// results is on the clinician's claim.
    /// </summary>
    internal static IReadOnlyList<LineRequest> ClaimOf(LineContext line) =>
        line.Claim.Count == 0 ? [line.Line] : [.. line.Claim.Where(l => SameClaim(l, line.Line with { Setting = Setting }) && !PhysicianSystem.ReadsOnly(l, line.Data, l.DateOfService) && !Ended(line, l))];

    /// <summary>Whether two lines of a request are one hospital's outpatient claim.</summary>
    internal static bool SameClaim(LineRequest a, LineRequest b) => a.Setting == Setting && b.Setting == Setting && a.Ccn == b.Ccn;

    // Without the hospital's rates for the date, the claim is not planned, and the newest rates show whether it could have
    // decided the line: a comprehensive service for one another schedule pays, or an inpatient-only procedure on its date.
    private static bool CouldDecide(LineContext line, OppsRate row) =>
        OppsClaim.Considered(line).Any(l => l.Id != line.Line.Id && RowOf(line, l.Code)?.Indicator is var other
            && ((other == "J1" && row.Indicator is "A" or "Y") || (other == OppsClaim.InpatientOnlyIndicator && row.Indicator != OppsClaim.InpatientOnlyIndicator && l.DateOfService == line.Line.DateOfService)));

    // A valid service on the claim with a status indicator that packages a laboratory test with status indicator Q4, or a
    // comprehensive APC that packages the claim though an edit denies its procedure.
    private static bool PackagesLab(LineContext line) =>
        OppsClaim.Considered(line).Any(l => PackagingLab(line, l) && !Invalid(line, l) && !PaidByPhysicianSchedule(line, l)) || OppsClaim.Of(line).Comprehensive;

    private static bool PackagingLab(LineContext line, LineRequest other) =>
        RowOf(line, other.Code)?.Indicator is "J1" or "J2" or "S" or "T" or "V" or "Q1" or "Q2" or "Q3";

    // A line whose code or a modifier is not valid on its date has no estimate, so nothing may rest on it (EDI-07, MOD-03).
    internal static bool Invalid(LineContext line, LineRequest other) =>
        CodesFor(line, other) is { } codes && Evaluation.Invalid(other, codes, other.DateOfService, line.Data.DentalContent) is not null;

    // Whether a line's code ended before its date: it is on no claim with this one, though the release of an earlier day, which
    // stands in where the date has none or earlier rates are used, still has a row for it (ENG-12).
    private static bool Ended(LineContext line, LineRequest other) =>
        CodesFor(line, other)?.Check(other.Code, other.DateOfService) == CodeValidity.Ended;

    // The code set for a line's date or, with earlier rates, the last one loaded before it, which can still say that a code
    // or modifier is not valid (ENG-12).
    private static CodeSet? CodesFor(LineContext line, LineRequest other) =>
        (line.Data.Codes.On(other.DateOfService) ?? (line.Basis.Provisional ? line.Data.Codes.Before(other.DateOfService) : null))?.Data;

    // The lines that could decide whether a Q4 test is packaged but that the claim cannot see.
    private static List<string> Unseen(LineContext line) =>
        [.. OppsClaim.Blind(line).Union(ClaimOf(line).Where(l => PackagingLab(line, l) && Invalid(line, l)).Select(l => l.Id))];

    public override TraceValue? FindRate(LineContext line, Draft draft)
    {
        if (line.Data.Opps.On(line.Day) is not { } release)
        {
            draft.Unavailable(line.Data.Missing(line.Data.Opps, line.Day));
            return null;
        }

        if (release.Data.Find(line.Line.Code) is not { } row)
        {
            draft.Unavailable(CodeShape.IsLevelOne(line.Line.Code) && line.Data.WithoutLevelOne.Contains(release.Release)
                ? new Reason(ReasonCodes.LevelOneRowsFiltered)
                : new Reason(ReasonCodes.NoRateListed, ("source", line.Data.Opps.Title), ("code", line.Line.Code), ("date", Reason.Day(line.Day))));
            return null;
        }

        if (UnreadLevelOne(line.Data, line.Line, line.Day) is { } unread)
        {
            // Without the code editor's files, whether it exempts the modifier from the discount is not known.
            draft.Unavailable(EditorOf(line).Problem ?? new Reason(ReasonCodes.ModifierRuleUnconfirmed, ("modifier", unread), ("field", "modifiers")));
            return null;
        }

        if (Edited(line, row) is { } edited)
        {
            draft.Unavailable(edited);
            return null;
        }

        foreach (var changed in PaymentModifierRoles.ChangedByAdmin(line))
        {
            draft.Label(new Reason(ReasonCodes.ModifierChangedByAdmin, ("modifier", changed)));
        }

        var indicator = new TraceFact("OPPS status indicator", row.Indicator, Source(line, release, row.Row, "indicator"));

        // A service with no rate of its own on the date of an inpatient-only procedure: the claim decides it here.
        if (!Prices(line, line.Line, row))
        {
            switch (OppsClaim.Of(line).Outcome(line.Line.Id))
            {
                case OppsClaim.Denied denied:
                    draft.Trace.Add(Rate, "OPPS payment amount", Operation.Take, [new TraceValue("No payment", 0, new StatedByRule(Packaging))], facts: [indicator]);
                    draft.NotPaid(denied.Reason);
                    return null;
                case OppsClaim.Packaged packaged:
                    draft.Trace.Add(Rate, "OPPS payment amount", Operation.Take, [new TraceValue("No separate payment", 0, new StatedByRule(Packaging))], facts: [indicator]);
                    draft.NotPaid(packaged.Label, packaged: true);
                    return null;
                case OppsClaim.Withheld withheld:
                    draft.Unavailable(withheld.Reason);
                    return null;
                case OppsClaim.PaidAs paid:
                    return Through(line, draft, paid, [indicator]);
                default:
                    break;
            }
        }

        if (row.Indicator is "A" or "Y" || (row.Indicator == "Q4" && !PackagesLab(line)))
        {
            // Whether a line the claim cannot see packages the service decides who pays it (EDI-07).
            draft.Unavailable(OppsClaim.Linked(Unseen(line)));
            return null;
        }

        if (row.Indicator is "N" or "Q4")
        {
            draft.Trace.Add(Rate, "OPPS payment amount", Operation.Take, [new TraceValue("No separate payment", 0, new StatedByRule(Rate))], facts: [indicator]);
            draft.NotPaid(new Reason(ReasonCodes.NoSeparatePayment, ("status", StatusText(row.Indicator))), packaged: true);
            return null;
        }

        if (NotPayable.Contains(row.Indicator))
        {
            draft.Trace.Add(Rate, "OPPS payment amount", Operation.Take, [new TraceValue("No payment", 0, new StatedByRule(Rate))], facts: [indicator]);
            draft.NotPaid(new Reason(ReasonCodes.MedicareDoesNotPay, ("status", $"status indicator {row.Indicator}")));
            return null;
        }

        if (NotOpps.TryGetValue(row.Indicator, out var notOpps))
        {
            draft.Unavailable(new Reason(ReasonCodes.OppsNotPaid, ("status", notOpps)));
            return null;
        }

        if (AtCost.TryGetValue(row.Indicator, out var atCost))
        {
            draft.Unavailable(new Reason(ReasonCodes.PaidAtCost, ("status", atCost)));
            return null;
        }

        if (Unpriced.TryGetValue(row.Indicator, out var unpriced))
        {
            draft.Unavailable(new Reason(ReasonCodes.NotImplementedInRelease, ("what", unpriced)));
            return null;
        }

        if (!Priced.Contains(row.Indicator))
        {
            draft.Unavailable(new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"OPPS status indicator {row.Indicator}")));
            return null;
        }

        if (row.Rate is not { } amount)
        {
            draft.Unavailable(new Reason(ReasonCodes.NoRateListed, ("source", line.Data.Opps.Title), ("code", line.Line.Code), ("date", Reason.Day(line.Day))));
            return null;
        }

        var drug = OppsDrug340B.Decide(line, row);
        if (drug.Problem is { } acquired)
        {
            draft.Unavailable(acquired);
            return null;
        }

        draft.RateSource = line.Data.Opps.Rate(release, line.Day);
        if (line.Data.OppsFinalRule.Contains(release.Release))
        {
            draft.Label(new Reason(ReasonCodes.OppsFinalRuleRates, ("year", line.Day.Year.ToString(CultureInfo.InvariantCulture))));
        }

        if (DeductibleBlood.Contains(line.Line.Code))
        {
            draft.Label(new Reason(ReasonCodes.BloodDeductible));
        }

        if (drug.Label is { } assumed)
        {
            draft.Label(assumed);
        }

        var national = new TraceValue("National unadjusted OPPS rate", amount, Source(line, release, row.Row, "rate"));
        var apc = row.Apc is { } group ? new TraceFact("APC", group, Source(line, release, row.Row, "apc")) : null;
        var hospital = HospitalOf(line, row.Indicator, row.Apc);

        // A line the claim packages or pays through another APC is not paid this rate, so its modifiers change nothing here.
        var modifiers = OppsClaim.Of(line).Outcome(line.Line.Id) is null or OppsClaim.Kept ? OppsModifiers.Of(line, row.Indicator, row.Apc, hospital.RuralSch) : OppsModifiers.Reading.None;
        if ((hospital.Problem ?? modifiers.Problem) is { } problem)
        {
            draft.Unavailable(problem);
            return null;
        }

        IReadOnlyList<TraceFact> facts = [indicator, .. apc is null ? Array.Empty<TraceFact>() : [apc], .. drug.AtCost is null ? Array.Empty<TraceFact>() : [drug.AtCost]];
        if (drug.Reduced)
        {
            if (line.Data.Policy.Find(OppsDrug340B.AddOn, line.Day) is not { } addOn || line.Data.Policy.Find(OppsDrug340B.Share, line.Day) is not { } share)
            {
                draft.Unavailable(new Reason(ReasonCodes.NoDataForDate, ("source", "340B drug payment share"), ("date", Reason.Day(line.Day))));
                return null;
            }

            // The final rule's rates are the October limits of the year before (all 458 of CY 2027's are October 2026's), so they
            // hold that year's fee.
            var feeDay = line.Data.OppsFinalRule.Contains(release.Release) ? new DateOnly(line.Day.Year, 1, 1).AddDays(-1) : line.Day;
            var fee = drug.ClottingFactor ? line.Data.Policy.Find(OppsDrug340B.FurnishingFee, feeDay) : null;
            if (drug.ClottingFactor && fee is null)
            {
                draft.Unavailable(new Reason(ReasonCodes.NoDataForDate, ("source", "Clotting factor furnishing fee"), ("date", Reason.Day(feeDay))));
                return null;
            }

            national = OppsDrug340B.Reduce(line, draft, national, addOn, share, fee, facts);
            facts = [];
        }

        return Adjust(line, draft, national, row.Indicator, row.Apc, modifiers, facts);
    }

    /// <summary>The rate at the hospital of the APC the claim pays the line through, once; null, saying why, when it cannot be worked out.</summary>
    internal static TraceValue? Through(LineContext line, Draft draft, OppsClaim.PaidAs paid, IReadOnlyList<TraceFact> facts)
    {
        // The APC's indicator, not the line's own, decides what the hospital must supply, such as its wage index. CMS's
        // payers (J1, J2, V and Q3) are all wage adjusted, so this only guards the rule's order.
        var hospital = HospitalOf(line, paid.Apc.Indicator, paid.Apc.Apc);
        var modifiers = OppsModifiers.Of(line, paid.Apc.Indicator, paid.Apc.Apc, hospital.RuralSch);
        if ((hospital.Problem ?? modifiers.Problem) is { } problem)
        {
            draft.Unavailable(problem);
            return null;
        }

        var apcs = line.Data.OppsApc.On(line.Day)!;
        var national = new TraceValue($"National unadjusted rate of APC {paid.Apc.Apc}", paid.Apc.Rate!.Value, line.Data.OppsApc.Source(apcs, paid.Apc.Row, "rate", line.Day));
        var title = new TraceFact("APC", $"{paid.Apc.Apc} {paid.Apc.Title}", line.Data.OppsApc.Source(apcs, paid.Apc.Row, "title", line.Day));
        return Adjust(line, draft, national, paid.Apc.Indicator, paid.Apc.Apc, modifiers, [.. facts, title]);
    }

    /// <summary>What the hospital's rate is adjusted with, or why it cannot be.</summary>
    internal sealed record Hospital(OppsHospital? Row, Served<FrozenDictionary<string, OppsHospital>>? Release, bool? Met, bool? NewTechnology, bool RemedyOffset, Served<OppsRule>? Rule)
    {
        public Reason? Problem { get; init; }

        /// <summary>Without a hospital, the area's wage index the fallback estimate uses (PS-06).</summary>
        public (AscWageIndex Index, Served<AscWageIndexRelease> Release)? Area { get; init; }

        /// <summary>Where the area was found from the ZIP code, when no CBSA was entered.</summary>
        public ZipAreas.Placed? Zip { get; init; }

        /// <summary>A hospital the impact file does not list, priced from its Provider Specific File record (ADR 0044).</summary>
        public OppsProviderHospital? Psf { get; init; }

        /// <summary>Whether the hospital's rate is adjusted for it, from the impact file or its Provider Specific File record.</summary>
        public bool Known => Row is not null || Psf is not null;

        /// <summary>Whether it is known to be a rural sole community hospital.</summary>
        public bool RuralSch => Row?.RuralSch ?? Psf?.RuralSch ?? false;
    }

    /// <summary>The hospital and the facts a rate with the status indicator is adjusted by, or the reason they are missing.</summary>
    internal static Hospital HospitalOf(LineContext line, string indicator, string? apc)
    {
        // Drugs are paid at the national rate everywhere but, from 2027, in Alaska and Hawaii.
        var (living, unknown) = LivingFactor(line);
        if (indicator is "G" or "K")
        {
            var none = new Hospital(null, null, null, null, false, null) { Problem = unknown };
            return living is null ? none : none with { Row = line.Data.OppsHospitals.On(line.Day)!.Data[line.Line.Ccn!], Release = line.Data.OppsHospitals.On(line.Day) };
        }

        if (line.Line.Ccn is not { } ccn)
        {
            return AreaOf(line);
        }

        if (line.Data.OppsHospitals.On(line.Day) is not { } hospitals)
        {
            return new Hospital(null, null, null, null, false, null) { Problem = line.Data.Missing(line.Data.OppsHospitals, line.Day) };
        }

        // The impact file leaves out children's and cancer hospitals, which the OPPS holds harmless, and hospitals without
        // claims in its base year (its layout), so a hospital the Provider Specific File lists may be missing from it:
        // such a hospital is priced from its record, as CMS's OPPS Pricer prices it (ADR 0044).
        var hospital = hospitals.Data.GetValueOrDefault(ccn);
        OppsProviderHospital? psf = null;
        if (hospital is null)
        {
            if (line.Data.OppsProviders.On(line.Day) is not { } providers || providers.Data.GetValueOrDefault(ccn) is not { } provider)
            {
                return new Hospital(null, hospitals, null, null, false, null) { Problem = UnknownHospital(line, ccn) };
            }

            (psf, var problem) = OppsProviderHospital.Find(line, providers, provider);
            problem ??= (Wage.Contains(indicator) ? psf!.Unworkable(line) : null) ?? unknown;
            if (problem is not null)
            {
                return new Hospital(null, hospitals, null, null, false, null) { Problem = problem };
            }
        }

        if (unknown is not null)
        {
            return new Hospital(hospital, hospitals, null, null, false, null) { Psf = psf, Problem = unknown };
        }

        if (line.Data.OppsRule.On(line.Day) is not { } rule)
        {
            return new Hospital(hospital, hospitals, null, null, false, null) { Psf = psf, Problem = line.Data.Missing(line.Data.OppsRule, line.Day) };
        }

        var met = Met(line);
        bool? newTechnology = apc is null ? false : line.Data.OppsApc.On(line.Day)?.Data.GetValueOrDefault(apc)?.NewTechnology;
        var result = new Hospital(hospital, hospitals, met, newTechnology, rule.Data.RemedyOffset.ContainsKey(ccn), rule) { Psf = psf };

        // Whether the APC is a New Technology one decides the quality reduction and, for S and T, the 340B remedy offset.
        if (newTechnology is null && ((met == false && Reduced.Contains(indicator)) || (result.RemedyOffset && indicator is "S" or "T")))
        {
            return result with
            {
                Problem = line.Data.OppsApc.On(line.Day) is null
                    ? line.Data.Missing(line.Data.OppsApc, line.Day)
                    : new Reason(ReasonCodes.NoRateListed, ("source", line.Data.OppsApc.Title), ("code", $"APC {apc}"), ("date", Reason.Day(line.Day))),
            };
        }

        return result;
    }

    internal static Reason UnknownHospital(LineContext line, string ccn) =>
        new(ReasonCodes.InputInvalid, ("input", "The CCN"), ("problem", $"neither CMS's outpatient Provider Specific File nor its OPPS impact file for {line.Day.Year} lists hospital {ccn}"), ("field", "ccn"));

    // What the CCNs of the hospitals with a factor in the 2027 impact file begin with, and how CMS's ASC wage index
    // names their areas.
    private static readonly string[] FarStates = ["02", "12"];
    private static readonly string[] FarAreas = [", AK", ", HI", "ALASKA", "HAWAII"];

    /// <summary>
    /// From 2027, the cost-of-living factor of a hospital in Alaska or Hawaii, which the impact file lists (91 FR 70284,
    /// section X.C; 42 CFR 419.43(l)); nothing for any other; or why it is not known.
    /// </summary>
    internal static (TraceValue? Factor, Reason? Problem) LivingFactor(LineContext line)
    {
        if (line.Day < CostOfLivingStart || line.Line.Ccn is not { } ccn)
        {
            return (null, null);
        }

        var far = FarStates.Any(s => ccn.StartsWith(s, StringComparison.Ordinal));
        if (line.Data.OppsHospitals.On(line.Day) is not { } hospitals)
        {
            return (null, far ? line.Data.Missing(line.Data.OppsHospitals, line.Day) : null);
        }

        return hospitals.Data.GetValueOrDefault(ccn) is { CostOfLiving: { } factor } row
            ? (factor == 1 ? null : new TraceValue("Cost-of-living factor", factor, line.Data.OppsHospitals.Source(hospitals, row.Row, "cost_of_living", line.Day), ValueFormat.Number), null)
            : (null, far ? new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"the cost-of-living factor of hospital {ccn} in Alaska or Hawaii, which CMS's OPPS impact file for {line.Day.Year} does not list")) : null);
    }

    // Without a hospital, a labeled fallback estimate from the wage index of the area entered, or else of the area the
    // ZIP code lies in (PS-06): CMS's ASC wage index, the inpatient wage index of the area before reclassification. A
    // national rate is never shown as an amount where the hospital is part of the calculation (WS-01).
    private static Hospital AreaOf(LineContext line)
    {
        var none = new Hospital(null, null, null, null, false, null);
        if (line.Line.Cbsa is null && line.Line.Zip is null)
        {
            return none with { Problem = new Reason(ReasonCodes.MissingInput, ("input", "the hospital's CMS Certification Number (CCN)"), ("field", "ccn")) };
        }

        if (line.Data.AscWageIndex.On(line.Day) is not { } release)
        {
            return none with { Problem = line.Data.Missing(line.Data.AscWageIndex, line.Day) };
        }

        if (line.Line.Cbsa is { } area)
        {
            return release.Data.Areas.GetValueOrDefault(area) is { Value: > 0 } index
                ? none with { Area = (index, release) }
                : none with { Problem = new Reason(ReasonCodes.InputInvalid, ("input", "The CBSA"), ("problem", $"CMS's wage index for {line.Day.Year} has no wage index for {area}"), ("field", "cbsa")) };
        }

        var (placed, why) = ZipAreas.Find(line, release);
        why ??= placed is not null && release.Data.Areas.GetValueOrDefault(placed.Area) is not { Value: > 0 }
            ? $"ZIP code {placed.Zip} lies in CBSA {placed.Area}, which CMS's wage index for {line.Day.Year} lists with no wage index"
            : null;
        return why is null
            ? none with { Area = (release.Data.Areas[placed!.Area], release), Zip = placed }
            : none with { Problem = new Reason(ReasonCodes.MissingInput, ("input", $"the hospital's CMS Certification Number (CCN), or the CBSA it is in: {why}"), ("field", "ccn")) };
    }

    /// <summary>
    /// For a children's or cancer hospital, by its Provider Specific File record, what Medicare also pays it through its
    /// cost report, which no estimate includes: the hold-harmless transitional outpatient payments both get permanently
    /// (Medicare Claims Processing Manual, chapter 4, 70), and a cancer hospital's payment adjustment (10.6.3).
    /// </summary>
    private static (string Kind, string What)? CostReport(LineContext line, string ccn) =>
        line.Data.OppsProviders.On(line.Day)?.Data.GetValueOrDefault(ccn) is { } provider && provider.InEffect(line.Day)
        && OppsProviderHospital.CostReportKind(provider.ProviderType) is { } kind
            ? (kind, provider.ProviderType == "13" ? "hold-harmless transitional outpatient payments and the cancer hospital payment adjustment" : "hold-harmless transitional outpatient payments")
            : null;

    /// <summary>Whether the hospital met the quality reporting requirements, by the Provider Specific File; null when unknown.</summary>
    internal static bool? Met(LineContext line) =>
        line.Line.Ccn is { } ccn && line.Data.OppsProviders.On(line.Day)?.Data.GetValueOrDefault(ccn) is { } provider && provider.InEffect(line.Day)
            ? provider.Quality switch { "1" => true, null => false, _ => null }
            : null;

    /// <summary>
    /// The rate for one unit at the hospital (90 FR 53448, section II.H, steps 1 to 7): the national rate at the shares its
    /// modifiers leave (<see cref="OppsModifiers"/>); reduced for failing quality reporting and rounded; less the device a
    /// procedure discontinued before anesthesia did not use; raised for a rural sole community hospital; and 60 percent of
    /// it adjusted by the hospital's wage index. Not rounded: CMS's OPPS Pricer rounds the line's amount, after the units
    /// and any discount, and then applies the 340B remedy offset, which the draft keeps for <see cref="Total"/>. The inputs
    /// are those <see cref="HospitalOf"/> found.
    /// </summary>
    internal static TraceValue Adjust(LineContext line, Draft draft, TraceValue national, string indicator, string? apc, OppsModifiers.Reading modifiers, IReadOnlyList<TraceFact> facts)
    {
        foreach (var cut in modifiers.Cuts)
        {
            national = draft.Trace.Add(cut.Rule, cut.Step, Operation.Multiply, [national, new TraceValue(cut.Label, cut.Share.Value, new PolicySource(cut.Share), ValueFormat.Percent)], true, facts);
            facts = [];
        }

        draft.AfterRounding = null;
        var hospital = HospitalOf(line, indicator, apc);
        if (!hospital.Known)
        {
            national = LessDevice(national);
        }

        if (hospital is { Area: var (area, areas) } && Wage.Contains(indicator) && line.Data.Policy.Find(LaborShare, line.Day) is { } areaShare)
        {
            draft.Geography = Geography.Local;
            draft.Label(new Reason(ReasonCodes.AreaWageIndex, ("area", $"{area.Area} {area.Name}")));
            IReadOnlyList<TraceFact> located = [];
            if (hospital.Zip is { } placed)
            {
                located = ZipAreas.Facts(line, placed, areas);
                draft.Label(new Reason(ReasonCodes.CbsaFromZip, ("area", $"{area.Area} {area.Name}"), ("zip", placed.Zip)));
            }

            var place = new TraceFact("CBSA", $"{area.Area} {area.Name}", line.Data.AscWageIndex.Source(areas, area.Row, "cbsa", line.Day));
            var index = new TraceValue("Area wage index, before reclassification", area.Value, line.Data.AscWageIndex.Source(areas, area.Row, "wage_index", line.Day), ValueFormat.Number);
            var labor = draft.Trace.Add(WageIndex, "Labor-related portion", Operation.Multiply, [national, new TraceValue("Labor-related share", areaShare.Value, new PolicySource(areaShare), ValueFormat.Percent)], facts: [.. facts, .. located, place]);
            var adjusted = draft.Trace.Add(WageIndex, "Labor-related portion, wage adjusted", Operation.Multiply, [labor, index]);
            var other = draft.Trace.Add(WageIndex, "Other portion", Operation.Multiply, [national, new TraceValue("Other share", 1 - areaShare.Value, new PolicySource(areaShare), ValueFormat.Percent)]);
            return draft.Trace.Add(Rate, "OPPS rate for one unit in the area", Operation.Add, [adjusted, other]);
        }

        if (!hospital.Known)
        {
            // An area changes nothing for an indicator paid without a wage adjustment, but the hospital's own adjustments
            // still apply to it, so the estimate says it leaves them out.
            if (hospital.Area is not null)
            {
                draft.Label(new Reason(ReasonCodes.HospitalNotKnown));
            }

            draft.Geography = hospital.Area is null ? Geography.Uniform : Geography.Local;
            return draft.Trace.Add(Rate, "OPPS rate for one unit, not adjusted by hospital", Operation.Take, [national], facts: facts);
        }

        draft.Geography = Geography.Local;
        var living = LivingFactor(line).Factor;
        var policy = line.Data.Policy;
        var rate = national;
        var row = hospital.Row;
        var psf = hospital.Psf;
        var ccn = row?.Ccn ?? psf!.Provider.Ccn;
        var named = row is not null ? new TraceFact("Hospital", $"{row.Ccn} {row.Name}", line.Data.OppsHospitals.Source(hospital.Release!, row.Row, "name", line.Day)) : psf!.Named(line);
        if (CostReport(line, ccn) is { } kind)
        {
            draft.Label(new Reason(ReasonCodes.CostReportPayments, ("ccn", ccn), ("kind", kind.Kind), ("what", kind.What)));
        }

        if (!modifiers.Nonexcepted && hospital.Met == false && Reduced.Contains(indicator) && hospital.NewTechnology == false && policy.Find(ReportingRatio, line.Day) is { } ratio)
        {
            rate = draft.Trace.Add(Quality, "Reduced national rate, for failing quality reporting", Operation.Multiply, [rate, new TraceValue("Reporting ratio", ratio.Value, new PolicySource(ratio), ValueFormat.Number)], true, facts);
            facts = [];
        }

        rate = LessDevice(rate);

        // CMS's OPPS Pricer raises the national rate for a rural sole community hospital and rounds it to the cent before
        // the wage adjustment, and applies the 340B remedy offset after it (calculateWageAdjustedPaymentAndSchAdj).
        if (!modifiers.Nonexcepted && hospital.RuralSch && RuralRaises(indicator) && policy.Find(RuralFactor, line.Day) is { } rural)
        {
            var listed = row is not null ? new TraceFact("Rural sole community hospital", "Y", line.Data.OppsHospitals.Source(hospital.Release!, row.Row, "rural_sch", line.Day)) : psf!.RuralFact(line);
            rate = draft.Trace.Add(RuralAdjustment, "Rate raised for a rural sole community hospital", Operation.Multiply, [rate, new TraceValue("Rural adjustment", rural.Value, new PolicySource(rural), ValueFormat.Number)], true, [.. facts, listed]);
            facts = [];
            if (indicator == "U")
            {
                draft.Assume(RuralAdjustment, "the adjustment for a rural sole community hospital applies to brachytherapy sources, as CMS's own pricing program applies it, though CMS's yearly payment rule leaves them out of it");
            }
        }

        if (Wage.Contains(indicator) && policy.Find(LaborShare, line.Day) is { } share)
        {
            IReadOnlyList<TraceFact> worked = [];
            TraceValue index;
            if (row is not null)
            {
                index = new TraceValue("Hospital wage index", row.WageIndex, line.Data.OppsHospitals.Source(hospital.Release!, row.Row, "wage_index", line.Day), ValueFormat.Number);
            }
            else
            {
                draft.Label(new Reason(ReasonCodes.PsfWageIndex, ("ccn", ccn), ("year", line.Day.Year.ToString(CultureInfo.InvariantCulture))));
                (index, worked) = psf!.WageIndex(line, draft.Trace, WageIndex, []);
            }

            var labor = draft.Trace.Add(WageIndex, "Labor-related portion", Operation.Multiply, [rate, new TraceValue("Labor-related share", share.Value, new PolicySource(share), ValueFormat.Percent)], facts: [.. facts, named, .. worked]);
            var adjusted = draft.Trace.Add(WageIndex, "Labor-related portion, wage adjusted", Operation.Multiply, [labor, index]);
            var other = draft.Trace.Add(WageIndex, "Other portion", Operation.Multiply, [rate, new TraceValue("Other share", 1 - share.Value, new PolicySource(share), ValueFormat.Percent)]);
            other = living is null ? other : draft.Trace.Add(CostOfLiving, "Other portion, raised for the cost of living", Operation.Multiply, [other, living]);
            rate = draft.Trace.Add(WageIndex, "OPPS rate for one unit at the hospital", Operation.Add, [adjusted, other]);
            facts = [];
        }
        else if (living is not null)
        {
            // A payment with no wage-adjusted portion is raised whole (91 FR 70284, section X.C).
            rate = draft.Trace.Add(CostOfLiving, "Rate raised for the cost of living", Operation.Multiply, [rate, living], facts: facts);
            facts = [];
        }

        // Not for New Technology APCs, whose fixed rates the offset to the conversion factor leaves alone (90 FR 53721), as
        // the Pricer excludes them (isEligibleAPCFor340B).
        if (hospital.RemedyOffset && Offset.Contains(indicator) && !(indicator is "S" or "T" && hospital.NewTechnology == true)
            && policy.Find(OffsetRatio, line.Day) is { } offset)
        {
            var listed = new TraceFact("Listed in addendum R", ccn, line.Data.OppsRule.Source(hospital.Rule!, hospital.Rule!.Data.RemedyOffset[ccn], "ccn", line.Day));
            draft.AfterRounding = (new TraceValue("Remedy offset ratio", offset.Value, new PolicySource(offset), ValueFormat.Number), listed);
        }

        return Wage.Contains(indicator) ? rate : draft.Trace.Add(Rate, "OPPS rate for one unit at the hospital", Operation.Take, [rate], facts: [.. facts, named]);

        // CMS's OPPS Pricer takes the device's part off the national rate, before it is adjusted for the hospital
        // (CalculateTerminatedProcedureDeviceOffset).
        TraceValue LessDevice(TraceValue before)
        {
            if (DeviceNotUsed(line) is not { } device)
            {
                return before;
            }

            before = draft.Trace.Add(MultipleProcedures, "Rate without the device, not used before anesthesia", Operation.Subtract, [before, device with { Value = Math.Min(device.Value, before.Value) }], facts: facts);
            facts = [];
            return before;
        }
    }

    /// <summary>
    /// What CMS takes off the rate of a device-intensive procedure discontinued before anesthesia, for the device not used:
    /// the code editor's amount for the code (IOCE specification, payer value code QQ). Nothing for a reduced service.
    /// CMS's OPPS Pricer 2026.2 spreads the claim's amounts over every line it pays, by their rates, and takes only the
    /// procedure's own part off (CalculateTotalsStep2, CalculateTerminatedProcedureDeviceOffset).
    /// </summary>
    internal static TraceValue? DeviceNotUsed(LineContext line)
    {
        if (OwnDevice(line) is not { } own || EditorOf(line).Data is not { } editor)
        {
            return null;
        }

        var source = line.Data.CodeEditor.Source(line.Data.CodeEditor.On(line.Day)!, own.Row, "offset_amount", line.Day);
        var lines = OppsClaim.Considered(line).Where(l => !Rejected(line with { Line = l })).ToList();
        var total = Math.Round(lines.Where(l => TakesDeviceOff(line, l) && OppsClaim.Of(line).Outcome(l.Id) is not (OppsClaim.Packaged or OppsClaim.Denied)).Sum(l => editor.DeviceOffset(l.Code, line.Day)?.Value ?? 0), 2, MidpointRounding.AwayFromZero);
        var part = Math.Round(NationalRate(line) / lines.Sum(l => NationalRate(line with { Line = l })), 4, MidpointRounding.AwayFromZero);
        return new TraceValue(part == 1 ? "Device part of the rate" : "Device part of the rate, shared over the claim's paid lines by rate", Math.Round(total * part, 2, MidpointRounding.AwayFromZero), source);
    }

    /// <summary>The device part of the procedure's own rate, where CMS takes it off; null otherwise.</summary>
    internal static EditorValue? OwnDevice(LineContext line) =>
        TakesDeviceOff(line, line.Line) ? EditorOf(line).Data?.DeviceOffset(line.Line.Code, line.Day) : null;

    // The national rate for one unit CMS's OPPS Pricer counts for a line: zero when packaged or not paid, and after the cuts
    // for a modifier and for failing quality reporting (PerformApcAdjustments2026). It counts no drug (G or K), which it does
    // not price.
    private static decimal NationalRate(LineContext line)
    {
        var row = RowOf(line);
        var (indicator, apc, rate) = OppsClaim.Of(line).Outcome(line.Line.Id) switch
        {
            OppsClaim.Packaged or OppsClaim.Denied => (null, null, 0),
            OppsClaim.PaidAs paid => (paid.Apc.Indicator, paid.Apc.Apc, paid.Apc.Rate ?? 0),
            _ => PaidByPhysicianSchedule(line, line.Line) ? (null, null, 0) : (row?.Indicator, row?.Apc, row?.Rate ?? 0),
        };
        if (rate == 0 || indicator is "G" or "K")
        {
            return 0;
        }

        var hospital = HospitalOf(line, indicator!, apc);
        var modifiers = OppsModifiers.Of(line, indicator!, apc, hospital.RuralSch);
        rate = modifiers.Cuts.Aggregate(rate, (value, cut) => Math.Round(value * cut.Share.Value, 2, MidpointRounding.AwayFromZero));
        return !modifiers.Nonexcepted && hospital.Met == false && Reduced.Contains(indicator!) && hospital.NewTechnology == false && line.Data.Policy.Find(ReportingRatio, line.Day) is { } ratio
            ? Math.Round(rate * ratio.Value, 2, MidpointRounding.AwayFromZero)
            : rate;
    }

    private static bool TakesDeviceOff(LineContext line, LineRequest other)
    {
        var context = line with { Line = other };
        return PaymentModifierRoles.Has(context, PaymentModifierRoles.TerminatedBeforeAnesthesia) && EditorOf(context).Data?.Code(other.Code, line.Day) is { TerminatedDevice: true };
    }

    /// <summary>
    /// The line's amount as CMS's OPPS Pricer 2026.2 works it out: the unrounded rate, the units and any discount multiplied
    /// and rounded once, then the 340B remedy offset, rounded again (CalculateLineReimbursement2026).
    /// </summary>
    internal static TraceValue Total(Draft draft, string rule, string step, TraceValue? discount = null, IReadOnlyList<TraceFact>? facts = null)
    {
        var (rate, units) = draft.Unrounded!.Value;
        var amount = draft.Trace.Add(rule, step, Operation.Multiply, [rate, .. units is null ? Array.Empty<TraceValue>() : [units], .. discount is null ? Array.Empty<TraceValue>() : [discount]], true, facts);
        return draft.AfterRounding is var (factor, why)
            ? draft.Trace.Add(RemedyOffset, "Amount after the 340B remedy offset", Operation.Multiply, [amount, factor], true, [why])
            : amount;
    }

    public override void Calculate(LineContext line, Draft draft, TraceValue rate)
    {
        // Units are the number of times a service was performed (chapter 4, 20.4), or multiples of a drug's dosage, rounded up.
        if ((RowOf(line)?.Indicator is "G" or "K" ? DrugSystem.PartOfUnit(line) : PartOfService(line)) is { } part)
        {
            draft.Unavailable(part);
            return;
        }

        // A line with no rate of its own is paid its composite APC's rate, once.
        if (!Prices(line, line.Line, RowOf(line)) && OppsClaim.Of(line).Outcome(line.Line.Id) is OppsClaim.PaidAs paid)
        {
            draft.Unrounded = (rate, null);
            draft.Found(Total(draft, Packaging, $"Paid once, through APC {paid.Apc.Apc}"));
            return;
        }

        var units = OneUnit(line)
            ? new TraceValue("Units paid: one, as the code editor pays a conditionally packaged service paid on its own", 1, new StatedByRule(Packaging), ValueFormat.Number)
            : line.UnitsValue;
        draft.Unrounded = (rate, units);
        draft.Found(Total(draft, Rate, "OPPS payment amount"));
    }

    // The code editor's edits on a discontinued or bilateral procedure (IOCE specification, 5.3.1; edits 17, 37 and 74):
    // CMS returns such a claim to the hospital, or rejects the lines, so they have no estimate as billed.
    internal static Reason? Edited(LineContext line, OppsRate? row) =>
        Returned(line, row)
        ?? (EditorOf(line).Data?.Code(line.Line.Code, line.Day) is { Bilateral: BilateralKind.Inherent } ? Repeated(line, row) : null);

    // Why CMS returns the claim for the line as billed.
    private static Reason? Returned(LineContext line, OppsRate? row)
    {
        if (OppsModifiers.Returned(line, row) is { } returned)
        {
            return returned;
        }

        // JW and JZ FAQ, answer 21: the discarded drug modifiers apply to separately paid drugs, status indicator G or K.
        if (row?.Indicator is "G" or "K" && DrugSystem.Waste(line, ClaimOf(line), l => l.Units is not { } units || decimal.IsInteger(units)) is { } waste)
        {
            return waste;
        }

        return ReturnedForUnits(line)
            ?? (StoppedOrReduced(line) is { } stopped && BilledForBothSides(line) is { } bilateral
                ? new Reason(ReasonCodes.ModifiersConflict, ("modifiers", $"{bilateral} and {stopped}"), ("field", "modifiers"))
                : null);
    }

    /// <summary>Why CMS returns the claim for the line's units, if it does: more than one of a discontinued, reduced or bilateral procedure.</summary>
    internal static Reason? ReturnedForUnits(LineContext line)
    {
        const string Input = "The number of units";
        return line.Units is not > 1 ? null
            : StoppedOrReduced(line) is not null
                ? new Reason(ReasonCodes.InputInvalid, ("input", Input), ("problem", "a discontinued or reduced procedure is billed as one unit, and CMS returns a claim that bills more (code editor edit 37)"), ("field", "units"))
            : BilledForBothSides(line) is not null
                ? new Reason(ReasonCodes.InputInvalid, ("input", Input), ("problem", "a bilateral procedure billed with the bilateral modifier is billed as one unit, and CMS returns a claim that bills more (code editor edit 74)"), ("field", "units"))
            : null;
    }

    private static string? StoppedOrReduced(LineContext line) =>
        PaymentModifierRoles.On(line, PaymentModifierRoles.TerminatedBeforeAnesthesia) ?? PaymentModifierRoles.On(line, PaymentModifierRoles.ReducedServices);

    private static string? BilledForBothSides(LineContext line) =>
        EditorOf(line).Data?.Code(line.Line.Code, line.Day)?.Bilateral is BilateralKind.Conditional or BilateralKind.Independent
            ? PaymentModifierRoles.On(line, PaymentModifierRoles.Bilateral) : null;

    // Edit 17: the same inherently bilateral code more than once on a date, by lines or units, rejects every such line,
    // unless each repeat carries a repeat procedure modifier. For a visit (status indicator V), condition code G0 lifts it.
    private static Reason? Repeated(LineContext line, OppsRate? row)
    {
        var same = ClaimOf(line).Where(l => l.Code == line.Line.Code && l.DateOfService == line.Line.DateOfService).ToList();
        if (same.Sum(l => l.Units ?? 1) < 2)
        {
            return null;
        }

        var roles = new[] { PaymentModifierRoles.RepeatBySamePractitioner, PaymentModifierRoles.RepeatByOtherPractitioner };
        bool Repeat(LineRequest l) => roles.Any(r => line.Data.PaymentModifiers.TryGetValue(r, out var listed) && l.Modifiers.Any(listed.Contains));
        if (same.Select((l, i) => (l, i)).All(x => (x.i == 0 && (x.l.Units ?? 1) <= 1) || Repeat(x.l)))
        {
            return null;
        }

        // A modifier the editor exempts from the discount could be a repeat whose role the Admin has not confirmed.
        if (!roles.All(line.Data.PaymentModifiers.ContainsKey)
            && same.SelectMany(l => l.Modifiers).FirstOrDefault(m => line.Data.CodeEditor.On(line.Day)?.Data.Modifier(m, line.Day) is { NonDiscount: true }) is { } unconfirmed)
        {
            return new Reason(ReasonCodes.ModifierRuleUnconfirmed, ("modifier", unconfirmed), ("field", "modifiers"));
        }

        if (row?.Indicator == "V")
        {
            return new Reason(ReasonCodes.NotImplementedInRelease, ("what", "telling whether condition code G0, distinct visits on the same day, was reported, which lifts the code editor's rejection of an inherently bilateral visit billed more than once a day"));
        }

        const string Why = "an inherently bilateral procedure covers both sides, and CMS rejects it billed more than once on a date without a repeat procedure modifier (code editor edit 17)";
        return same.Count == 1
            ? new Reason(ReasonCodes.InputInvalid, ("input", "The number of units"), ("problem", Why), ("field", "units"))
            : new Reason(ReasonCodes.LinesConflict, ("lines", Reason.Ids(same.Select(l => l.Id))), ("why", Why), ("field", "modifiers"));
    }

    // A check an estimate by area skips: without the hospital's CCN, what the check needs is not known.
    private static Reason ByArea(string what) => new(ReasonCodes.NeedsClaimInformation, ("what", what));

    public override void Check(LineContext line, Draft draft)
    {
        var row = RowOf(line);
        var byArea = line.Line.Ccn is null && AreaOf(line).Area is not null;
        var nonexcepted = row is not null && OppsModifiers.IsNonexcepted(line, IndicatorPaid(line, row));
        if (row is not null && Priced.Contains(row.Indicator) && byArea)
        {
            // The area fallback knows nothing of the hospital's own adjustments, each checked only where it could apply.
            if (Offset.Contains(row.Indicator))
            {
                draft.Check(RemedyOffset, CheckStatus.Skipped, ByArea("whether addendum R lists the hospital for the 340B remedy offset"), [AmountKind.FeeSchedule, .. Draft.AfterFee]);
            }

            if (RuralRaises(row.Indicator) && !nonexcepted)
            {
                draft.Check(RuralAdjustment, CheckStatus.Skipped, ByArea("whether the hospital is a rural sole community hospital"), [AmountKind.FeeSchedule, .. Draft.AfterFee]);
            }
        }

        if (nonexcepted)
        {
            // Paid under the physician fee schedule: neither the quality reduction nor an outlier payment applies.
        }
        else if (row is not null && Reduced.Contains(row.Indicator) && byArea)
        {
            draft.Check(Quality, CheckStatus.Skipped, ByArea("whether the hospital met the quality reporting requirements (the rate assumes it did)"), [AmountKind.FeeSchedule, .. Draft.AfterFee]);
        }
        else if (row is not null && Reduced.Contains(row.Indicator) && line.Line.Ccn is not null)
        {
            if (Met(line) is null)
            {
                draft.Check(
                    Quality,
                    CheckStatus.Skipped,
                    new Reason(ReasonCodes.NeedsClaimInformation, ("what", "whether the hospital met the quality reporting requirements, which the Provider Specific File loaded for the date does not say: the rate assumes it did")),
                    [AmountKind.FeeSchedule, .. Draft.AfterFee]);
            }
            else
            {
                draft.Check(Quality, CheckStatus.Checked);
            }
        }

        CheckDrugAndLiving(line, draft, row);

        // An outlier payment needs the hospital's charges and cost-to-charge ratio (chapter 4, 10.7; PS-06).
        if (!nonexcepted)
        {
            draft.Check(Outliers, CheckStatus.Skipped, new Reason(ReasonCodes.NeedsClaimInformation, ("what", "the hospital's charges and cost-to-charge ratio, which decide an outlier payment")), Draft.AfterFee);
        }

        // The code editor's own edit on an inherently bilateral procedure billed more than once a day needs its files.
        if (row is not null && Priced.Contains(row.Indicator) && row.Indicator is not ("G" or "K" or "R" or "U")
            && ClaimOf(line).Where(l => l.Code == line.Line.Code && l.DateOfService == line.Line.DateOfService).Sum(l => l.Units ?? 1) > 1)
        {
            if (EditorOf(line).Problem is not null)
            {
                draft.Check(CodingEdits, CheckStatus.Skipped, new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the code editor's edit on an inherently bilateral procedure billed more than once a day, whose files are not loaded for the date")), Draft.AfterFee);
            }
            else if (EditorOf(line).Data?.Code(line.Line.Code, line.Day) is { Bilateral: BilateralKind.Inherent })
            {
                draft.Check(CodingEdits, CheckStatus.Checked);
            }
        }

        if (CostShare(line).Unknown is { } unknownShare)
        {
            draft.Check(CostSharing, CheckStatus.Skipped, unknownShare);
        }
        else
        {
            draft.Check(CostSharing, CheckStatus.Checked);
        }

        // Answers 21 and 23: JW and JZ apply to drugs with status indicator G or K, not to packaged ones (N), and change no rate.
        var drug = RowOf(line)?.Indicator is "G" or "K" or "N";
        CheckModifiers(Modifiers, line, draft, line.Line.Modifiers.Where(m => !OppsModifiers.Reads(m) && m != PreventiveServices.BecameDiagnostic && !CodeShape.IsLevelOneModifier(m) && !OnlyForEdits(line, m) && !(drug && (DrugSystem.IsWaste(m) || OppsDrug340B.Reads(line, m)))));
    }

    // The 2027 rules: the 340B modifier of a separately paid drug, and the cost of living in Alaska and Hawaii.
    private static void CheckDrugAndLiving(LineContext line, Draft draft, OppsRate? row)
    {
        if (row is null || !Priced.Contains(row.Indicator) || line.Day < CostOfLivingStart)
        {
            return;
        }

        if (OppsDrug340B.Covers(line, row.Indicator))
        {
            if (OppsDrug340B.Decide(line, row).Unchecked is { } exempt)
            {
                draft.Check(OppsDrug340B.Rule, CheckStatus.Skipped, exempt, [AmountKind.FeeSchedule, .. Draft.AfterFee]);
            }
            else
            {
                draft.Check(OppsDrug340B.Rule, CheckStatus.Checked);
            }
        }

        if (line.Line.Ccn is not null)
        {
            draft.Check(CostOfLiving, CheckStatus.Checked);
        }
        else if (AreaOf(line).Area is not { } area || FarAreas.Any(a => area.Index.Name.Contains(a, StringComparison.OrdinalIgnoreCase)))
        {
            draft.Check(CostOfLiving, CheckStatus.Skipped, ByArea("whether the hospital is in Alaska or Hawaii, and its cost-of-living factor, which raises the rate there"), [AmountKind.FeeSchedule, .. Draft.AfterFee]);
        }
        else
        {
            draft.Check(CostOfLiving, CheckStatus.Checked);
        }
    }

    // Chapter 4, 50.2: the deductible goes to the line "with the largest national unadjusted coinsurance as a percent of the
    // APC payment", then to the next largest; the contractor applies what is left to the claim's other services.
    public override bool DeductibleByShare => true;

    // The beneficiary payment percentage: the national copayment over the national rate, or the minimum copayment's share
    // where addendum A or B lists only that. It applies to the hospital's adjusted rate, so the copayment follows every
    // adjustment (90 FR 53448, section II.I.3; chapter 4, 30.2), and is capped at the inpatient deductible.
    public override CostShare CostShare(LineContext line) => Share(line) with { Rank = RankOf(line) };

    // As CMS's OPPS Pricer 2026.2 ranks the APCs for the deductible (ApcRateHistoryEntry, getReimbursementRanking): exactly 20
    // percent where the copayment is 20 percent of the rate rounded to the cent, and otherwise the copayment over the rate
    // to nine decimals. It does not price drugs (G and K).
    private static DeductibleRank? RankOf(LineContext line)
    {
        var apc = OppsClaim.Of(line).Outcome(line.Line.Id) is OppsClaim.PaidAs paid ? paid.Apc : null;
        var row = line.Data.Opps.On(line.Day)?.Data.Find(line.Line.Code);
        var (group, rate, listed, indicator) = apc is null ? (row?.Apc, row?.Rate, row?.Copayment ?? row?.MinimumCopayment, row?.Indicator) : (apc.Apc, apc.Rate, apc.Copayment ?? apc.MinimumCopayment, apc.Indicator);
        return indicator is null or "G" or "K" || rate is not > 0 || listed is not { } copayment || !int.TryParse(group, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? null
            : new DeductibleRank(copayment == Math.Round(rate.Value * 0.2m, 2, MidpointRounding.AwayFromZero) ? 0.2m : Math.Round(copayment / rate.Value, 9, MidpointRounding.AwayFromZero), number);
    }

    private CostShare Share(LineContext line)
    {
        var paidAs = OppsClaim.Of(line).Outcome(line.Line.Id) is OppsClaim.PaidAs paid && line.Data.OppsApc.On(line.Day) is not null ? paid.Apc : null;
        var row = line.Data.Opps.On(line.Day)?.Data.Find(line.Line.Code);
        if (paidAs is null && !Prices(line, line.Line, row))
        {
            return base.CostShare(line);
        }

        // The code editor's list of what Medicare pays in full, whatever copayment the addenda list (IOCE specification, 5.11;
        // payment adjustment flag 9): preventive services, and others such as giving a COVID-19 antibody.
        if (paidAs is null && Packages(line, line.Line) is { NoCostSharing: true } full)
        {
            return new CostShare(
                false,
                new TraceValue("Coinsurance, for a service Medicare pays in full", 0, line.Data.CodeEditor.Source(line.Data.CodeEditor.On(line.Day)!, full.Row, "deductible_coinsurance_na", line.Day), ValueFormat.Percent),
                Label: PreventiveServices.Lists(line) == true ? new Reason(ReasonCodes.PreventiveService) : null);
        }

        var standard = base.CostShare(line);
        var cap = line.Data.Policy.Find(CopaymentCap, line.Day);
        var (rate, copayment, minimum, adjusted, source) = paidAs is { } apc
            ? (apc.Rate, apc.Copayment, apc.MinimumCopayment, apc.AdjustedCopayment, (Func<string, RowSource>)(field => line.Data.OppsApc.Source(line.Data.OppsApc.On(line.Day)!, apc.Row, field, line.Day)))
            : (row!.Rate, row.Copayment, row.MinimumCopayment, row.AdjustedCopayment, field => line.Data.Opps.Source(line.Data.Opps.On(line.Day)!, row.Row, field, line.Day));
        if (rate is not > 0 || (copayment ?? minimum) is not { } listed)
        {
            return standard with { Unknown = new Reason(ReasonCodes.NoAmountPublished, ("location", "the copayment")) };
        }

        // Below the copayment and other than the cap, the adjusted copayment is the one the Inflation Reduction Act lowers;
        // equal to the cap, it is the national copayment capped, which the cap below applies to the hospital's amount instead.
        // A final rule's own addenda cap it at the year before's deductible, the one known when they were made. A drug at the
        // 340B rate does not take the lowered one (91 FR 70284, section V.C.7).
        // CMS's OPPS Pricer 2026.2 pays the listed copayment's share of the rate, not 20 percent, also where the addenda list only
        // a minimum, whose rounding to the cent makes it slightly more or less. Medicare's share is 80 percent when the copayment
        // is 20 percent of the rate rounded to the cent, and otherwise what the copayment leaves, to six decimals
        // (ApcRateHistoryEntry, calculateReimbursementRate). It does not price drugs (G and K), though its tables list their APCs.
        TraceValue share;
        var ofRate = (paidAs?.Indicator ?? row!.Indicator) is not ("G" or "K") && listed > 0 && listed != Math.Round(rate.Value * 0.2m, 2, MidpointRounding.AwayFromZero);
        decimal Listed() => 1 - Math.Round(1 - Math.Round(listed / rate!.Value, 9, MidpointRounding.AwayFromZero), 6, MidpointRounding.AwayFromZero);
        var reduced = paidAs is null && OppsDrug340B.Decide(line, row!).Reduced;
        if (!reduced && adjusted is { } lower && lower < listed && lower != cap?.Value && lower != line.Data.Policy.Find(CopaymentCap, line.Day.AddYears(-1))?.Value)
        {
            share = new TraceValue("Coinsurance, as the adjusted copayment's share of the rate", lower / rate.Value, source("adjusted_copayment"), ValueFormat.Percent);
        }
        else if (paidAs is null && copayment is null && row!.NoCopayment)
        {
            share = new TraceValue("Coinsurance, as the minimum copayment's share of the rate", 0, source("minimum_copayment"), ValueFormat.Percent);
        }
        else if (!reduced && copayment is { } national)
        {
            share = new TraceValue("Coinsurance, as the national copayment's share of the rate", ofRate ? Listed() : national / rate.Value, source("copayment"), ValueFormat.Percent);
        }
        else if (!reduced && copayment is null && ofRate)
        {
            share = new TraceValue("Coinsurance, as the minimum copayment's share of the rate", Listed(), source("minimum_copayment"), ValueFormat.Percent);
        }
        else if (standard.Coinsurance is { } twenty)
        {
            share = twenty;
        }
        else
        {
            return standard with { Unknown = new Reason(ReasonCodes.NoDataForDate, ("source", "Coinsurance"), ("date", Reason.Day(line.Day))) };
        }

        if (share.Value == 0)
        {
            // No copayment: most such services are preventive, for which the deductible is waived, as CMS's own list of them
            // or the code editor says. For any other, such as a drug paid only because it is new, the deductible applies.
            if (PreventiveServices.Lists(line) == true && paidAs is null)
            {
                return new CostShare(false, share, Label: new Reason(ReasonCodes.PreventiveService));
            }

            return PackagingLists(line).Data is not null
                ? new CostShare(true, share)
                : new CostShare(true, share, Unknown: new Reason(ReasonCodes.NotImplementedInRelease, ("what", "telling whether the deductible applies to a service without a copayment")), IfMet: true);
        }

        if (cap is null)
        {
            return new CostShare(true, share, Unknown: new Reason(ReasonCodes.NoDataForDate, ("source", "OPPS copayment cap"), ("date", Reason.Day(line.Day))));
        }

        // A nonexcepted off-campus department is paid under the physician fee schedule: 20 percent, without the cap (OPPS
        // Pricer 2026.2, CalculateLineReimbursement2026).
        var nonexcepted = OppsModifiers.IsNonexcepted(line, paidAs?.Indicator ?? row!.Indicator);
        if (nonexcepted && standard.Coinsurance is { } fifth)
        {
            share = fifth;
        }

        // The cap is for each procedure or service (chapter 4, 30.2): CMS's OPPS Pricer caps a line at the inpatient
        // deductible times its units times its discount rate (AdjustMaximumNationalReducedCoinsurance), drugs included.
        // A composite is one service.
        // A part of a unit has no amount.
        var most = nonexcepted ? null : new CoinsuranceCap(CostSharing, new TraceValue("Inpatient hospital deductible", cap.Value, new PolicySource(cap)), paidAs is not null ? 1 : (int)PaidUnits(line), "Procedures or services", "units");

        // With modifier PT on the claim, the code editor waives the deductible and lowers the coinsurance of every service of
        // the date it pays under status indicator J1 or T (IOCE specification, 5.11; payment adjustment flag 25), and the
        // OPPS Pricer takes the lower of the two (ColonialProcedureCoinsuranceCheck).
        var indicator = paidAs?.Indicator ?? PaidIndicator(line, row!);
        var (screening, unread) = indicator is "J1" or "T"
            ? Screening(line)
            : (false, null);

        // A day's blood adds to the coinsurance of the day's most costly procedure or visit only up to the inpatient
        // deductible, and Medicare pays the rest (OPPS Pricer 2026.2, CalculateBloodCoinsuranceToBePaid and
        // AdjustBloodCoinsuranceForInpatientLimit).
        var daily = !nonexcepted && indicator is "R" or "S" or "T" or "V"
            ? new DailyLimit(CostSharing, new TraceValue("Inpatient hospital deductible", cap.Value, new PolicySource(cap)), indicator == "R")
            : null;
        if (unread is not null)
        {
            return new CostShare(true, share, most, unread);
        }

        if (screening)
        {
            var became = PreventiveServices.Lower(line, standard);
            return became with { Coinsurance = became.Coinsurance is { } reducedShare && reducedShare.Value < share.Value ? reducedShare : share, Cap = most, Daily = daily };
        }

        return new CostShare(true, share, most, Daily: daily);
    }

    /// <summary>Whether a colorectal cancer screening on the claim and date became diagnostic or therapeutic (modifier PT), or why that is not known.</summary>
    internal static (bool On, Reason? Unknown) Screening(LineContext line) =>
        PreventiveServices.OnClaim(line, o => o.Setting == Setting && o.Ccn == line.Line.Ccn, _ => true);

    // The status indicator the line is paid under: its own, or that of the APC the claim pays it through.
    private static string IndicatorPaid(LineContext line, OppsRate row) =>
        OppsClaim.Of(line).Outcome(line.Line.Id) is OppsClaim.PaidAs paid ? paid.Apc.Indicator : row.Indicator;

    public override IEnumerable<InputNeed> Inputs(LineContext line)
    {
        if (RowOf(line) is not { } row || !Priced.Contains(row.Indicator) || row.Indicator is "G" or "K")
        {
            yield break;
        }

        var indicator = line.Data.Opps.On(line.Day) is { } release ? new TraceFact("OPPS status indicator", row.Indicator, Source(line, release, row.Row, "indicator")) : null;
        yield return new InputNeed(
            "ccn",
            line.Line.Cbsa is null && !ZipAreas.Places(line),
            "The rate is adjusted by the hospital's wage index, and by its quality reporting, 340B and rural status. Without it, the wage index of the CBSA entered, or of the one the ZIP code lies in, gives a labeled estimate.",
            [])
        { Rule = WageIndex, Indicator = indicator };
    }

    // A supplied rate replaces the rate, not the rules: a modifier the system does not read, or an edit that returns or
    // rejects the line, leaves it without an estimate all the same, even where addendum B lists no rate for the code.
    public override Reason? Refuses(SuppliedRate rate, LineContext line)
    {
        if (base.Refuses(rate, line) is { } refused)
        {
            return refused;
        }

        if (!Applies(line))
        {
            return new Reason(ReasonCodes.RateMismatch, ("what", "payment system"));
        }

        var why = UnreadLevelOne(line.Data, line.Line, line.Day) is { } unread
            ? EditorOf(line).Problem ?? new Reason(ReasonCodes.ModifierRuleUnconfirmed, ("modifier", unread), ("field", "modifiers"))
            : Edited(line, RowOf(line));
        return why is null ? null : new Reason(ReasonCodes.RateRulesMissing, ("what", why.Text), ("field", why.Details.GetValueOrDefault("field", "suppliedRate")));
    }

    internal static RowSource Source(LineContext line, Served<OppsRelease> release, FileRow row, string field) => line.Data.Opps.Source(release, row, field, line.Day);
}

/// <summary>
/// What packaging does to each line of one hospital's claim (chapter 4, 10.2 to 10.4.1; CY 2026 final rule, 90 FR
/// 53448): a comprehensive APC packages the claim into its primary service; observation services into APC 8011; imaging
/// and mental health services on one date into a composite APC; and conditionally packaged services into the services
/// that package them. Worked out from the codes alone, so every line of the claim sees the same result.
/// </summary>
internal sealed class OppsClaim
{
    internal abstract record Result;

    /// <summary>Paid at its own rate, as the one of its kind the claim pays separately.</summary>
    internal sealed record Kept(Reason Label) : Result;

    /// <summary>No separate payment.</summary>
    internal sealed record Packaged(Reason Label) : Result;

    /// <summary>Paid once, at the rate of another APC.</summary>
    /// <param name="OlderScanner">Lowered because a CT scan it pays was done on older equipment (modifier CT).</param>
    internal sealed record PaidAs(OppsApc Apc, Reason Label, string Rule, bool OlderScanner = false) : Result;

    /// <summary>Cannot be worked out.</summary>
    internal sealed record Withheld(Reason Reason) : Result;

    /// <summary>Not paid at all.</summary>
    /// <param name="Step">Why, as the trace's step says it.</param>
    internal sealed record Denied(Reason Reason, string Step) : Result;

    internal const string InpatientOnlyIndicator = "C";
    internal const string Expired = "CA";

    // The status indicators packaging and the multiple procedure discount decide by (10.2 to 10.5).
    internal static readonly FrozenSet<string> Planned = FrozenSet.Create("J1", "J2", "Q1", "Q2", "Q3", "S", "T", "V");

    private const string Observation = "G0378";
    private const string DirectAdmission = "G0379";
    private const string TraumaActivation = "G0390";

    // The one service the code editor's daily mental health list has with no rate of its own (status indicator N), as of V27.3.
    private const string MentalHealthTraining = "G0177";
    private const string CriticalCareApc = "5041";

    // Cranial stereotactic radiosurgery in one session, whose planning is paid apart from it (IOCE specification, 5.6.3).
    private const string RadiosurgeryApc = "5627";

    // The modifiers for a distinct service that a code pair edit reads from any code, beside the one an Admin confirms.
    private static readonly FrozenSet<string> Distinct = FrozenSet.Create("XE", "XP", "XS", "XU");

    // The imaging families' composite APCs: without contrast, and with it.
    private static readonly (string Without, string? With)[] Imaging = [("8004", null), ("8005", "8006"), ("8007", "8008")];
    private const string MentalHealth = "8010";
    private const string MentalHealthCap = "5864";
    private const string ObservationApc = "8011";

    private readonly Dictionary<string, Result> _results = [];

    private OppsClaim()
    {
    }

    /// <summary>What packaging does to a line; null when it is paid as it stands.</summary>
    public Result? Outcome(string line) => _results.GetValueOrDefault(line);

    /// <summary>The lines whose payment packaging decides, apart from those it leaves as they stand.</summary>
    public IReadOnlyCollection<string> Decided => _results.Keys;

    /// <summary>Whether a comprehensive APC packages the claim.</summary>
    public bool Comprehensive { get; private set; }

    // Each line of a claim asks for the same plan, which depends only on the claim, the data, the date and the hospital.
    private static readonly ConditionalWeakTable<IReadOnlyList<LineRequest>, ConditionalWeakTable<Snapshot, ConcurrentDictionary<(DateBasis Basis, string? Ccn), OppsClaim>>> Plans = new();

    public static OppsClaim Of(LineContext line) =>
        line.Claim.Count == 0 ? Make(line) : Plans.GetOrCreateValue(line.Claim).GetOrCreateValue(line.Data).GetOrAdd((line.Basis, line.Line.Ccn), _ => Make(line));

    /// <summary>
    /// The lines of the line's claim the plan considers: all but those a coding edit denies. A procedure the code editor
    /// rejects as billed twice (edit 17) is paid nothing, and packages as if it were paid, as CMS's V27.3 answers (edit 47).
    /// </summary>
    internal static IReadOnlyList<LineRequest> Considered(LineContext line)
    {
        var denied = CodingEdits.DeniedOnHospitalClaim(line);
        return [.. OppsSystem.ClaimOf(line).Where(l => !denied.Contains(l.Id))];
    }

    private static OppsClaim Make(LineContext line)
    {
        var claim = new OppsClaim();
        if (line.Data.Opps.On(line.Day) is not { } release)
        {
            return claim;
        }

        var lines = Considered(line);
        var rows = OppsSystem.ClaimOf(line).ToDictionary(l => l.Id, l => release.Data.Find(l.Code));
        var priced = lines.Where(l => OppsSystem.Prices(line, l, rows[l.Id])).ToList();
        var others = lines.Where(l => OppsSystem.PaidByPhysicianSchedule(line, l)).ToList();

        // An inpatient-only procedure with no estimate, because its code or a modifier is not valid, decides nothing: every
        // service it could leave unpaid is withheld (EDI-07, MOD-03). Its corrected modifiers could include CA, which
        // changes every date, so the services on every date are.
        var invalid = lines.Where(l => rows[l.Id]?.Indicator == InpatientOnlyIndicator && OppsSystem.Invalid(line, l)).ToList();
        List<string> procedures = [.. invalid.Select(c => c.Id)];

        // A line the plan cannot see, because it has no rate of its own, could change what happens to every other (EDI-07).
        // On the date of an inpatient-only procedure it could be the service that lets the others be paid, or be paid
        // with them.
        var blind = Blind(line, lines, rows);
        if (blind.Count > 0)
        {
            var unseen = lines.Where(l => blind.Contains(l.Id)).ToList();
            var days = unseen.Concat(lines.Where(l => rows[l.Id]?.Indicator == InpatientOnlyIndicator)).Select(l => l.DateOfService).ToHashSet();
            var everyDate = invalid.Count > 0 || unseen.Any(l => OppsSystem.ChangesEveryDate(l.Modifiers));
            lines.Where(l => !blind.Contains(l.Id) && !invalid.Contains(l) && (everyDate || days.Contains(l.DateOfService) || !others.Contains(l))
                    && DependsOnUnseen(line.Data, line.Day, rows[l.Id], l.Code, everyDate || days.Contains(l.DateOfService))).ToList()
                .ForEach(l => claim._results[l.Id] = new Withheld(Linked([.. blind, .. procedures])));
            return claim;
        }

        // Every line is planned with the rows of one release; a claim whose dates fall in two is not planned. Nothing on the
        // date of an inpatient-only procedure is planned either, exclusions included (chapter 4, 180.7).
        if (lines.Select(l => line.Data.Opps.On(l.DateOfService)?.Release).Distinct().Count() > 1)
        {
            var inpatientDays = lines.Where(l => rows[l.Id]?.Indicator == InpatientOnlyIndicator).Select(l => l.DateOfService).ToHashSet();
            var quarters = new Withheld(new Reason(ReasonCodes.NotImplementedInRelease, ("what", "a claim whose dates of service fall in two OPPS quarters, which this version does not plan across")));
            lines.Where(l => rows[l.Id] is { } row && row.Indicator != InpatientOnlyIndicator
                    && (inpatientDays.Contains(l.DateOfService) || (priced.Contains(l) && !others.Contains(l) && !NeverPackaged(line.Data, line.Day, l.Code, row)))).ToList()
                .ForEach(l => claim._results[l.Id] = quarters);
            return claim;
        }

        if (claim.InpatientOnly(line, lines, rows, priced, invalid))
        {
            return claim;
        }

        if (invalid.Count > 0)
        {
            lines.Where(l => !invalid.Contains(l) && !claim._results.ContainsKey(l.Id) && DependsOnUnseen(line.Data, line.Day, rows[l.Id], l.Code, true)).ToList()
                .ForEach(l => claim._results[l.Id] = new Withheld(Linked(procedures)));
            priced.RemoveAll(l => claim._results.ContainsKey(l.Id));
        }

        // What the physician fee schedule pays is no part of the OPPS's claim (IOCE specification, 5.4: status indicator A).
        priced.RemoveAll(others.Contains);
        claim.Plan(line, [.. lines.Except(others)], rows, priced);
        return claim;
    }

    /// <summary>
    /// The lines of the line's claim the OPPS would plan with but cannot rate: a Level I code whose row a release left out
    /// without CPT content, a code no file lists, or a service packaging decides by with a modifier or no rate of its own.
    /// </summary>
    internal static IReadOnlyList<string> Blind(LineContext line) =>
        line.Data.Opps.On(line.Day) is { } release && Considered(line) is var lines
            ? Blind(line, lines, lines.ToDictionary(l => l.Id, l => release.Data.Find(l.Code)))
            : [];

    private static List<string> Blind(LineContext line, IReadOnlyList<LineRequest> lines, Dictionary<string, OppsRate?> rows) =>
        [.. lines.Where(l => rows[l.Id] is { } row
                ? Planned.Contains(row.Indicator) && !OppsSystem.Prices(line, l, row)
                : CodeShape.IsLevelOne(l.Code) || line.Data.Codes.On(line.Day)?.Data.Codes.ContainsKey(l.Code) != true)
            .Select(l => l.Id)];

    internal static Reason Linked(IReadOnlyList<string> lines) => Reason.LinkedUnavailable(lines);

    /// <summary>
    /// Whether a line of the claim the plan cannot see could change a service's estimate. It could be a comprehensive
    /// service, which packages every service on the claim but its exclusions (chapter 4, 10.2.3; 90 FR 53448, section
    /// II.A.2.b), or an inpatient-only procedure, which leaves every other service on its date unpaid (chapter 4,
    /// 180.7). A service with no OPPS row is taken to depend on it; one the OPPS never pays (N, C and the like) is not.
    /// </summary>
    /// <param name="sameDate">Whether the unseen line may share the service's date.</param>
    internal static bool DependsOnUnseen(Snapshot data, DateOnly day, OppsRate? row, string code, bool sameDate)
    {
        if (row is null)
        {
            return true;
        }

        if (!OppsSystem.Priced.Contains(row.Indicator) && row.Indicator is not ("A" or "Q4" or "Y"))
        {
            return false;
        }

        return sameDate || !NeverPackaged(data, day, code, row);
    }

    /// <summary>
    /// Whether no comprehensive APC packages the service: by its status indicator or code, because a New Technology APC
    /// pays it, which addendum A tells, or because the code editor lists it, such as a preventive service or an ambulance
    /// trip (addendum J, C-APC exclusions; IOCE specification, 5.6.3).
    /// </summary>
    internal static bool NeverPackaged(Snapshot data, DateOnly day, string code, OppsRate row) =>
        OppsSystem.Excluded.Contains(row.Indicator) || code == OppsSystem.UnclassifiedDrug
        || (row.Apc is { } apc && data.OppsApc.On(day)?.Data.GetValueOrDefault(apc)?.NewTechnology == true)
        || data.CodeEditor.On(day)?.Data.Code(code, day) is { OutsideComprehensive: true };

    // CMS does not pay for the other services on the date of an inpatient-only procedure (chapter 4, 180.7), unless the
    // patient died before admission (modifier CA) or every such procedure that day is a separate procedure on a claim with a
    // T service that date or a J1 service: then only the procedure is rejected (code editor edit 45). A procedure that is
    // not valid decides nothing here. Whether it decided.
    private bool InpatientOnly(LineContext line, IReadOnlyList<LineRequest> lines, Dictionary<string, OppsRate?> rows, List<LineRequest> priced, List<LineRequest> invalid)
    {
        var days = lines.Where(l => rows[l.Id]?.Indicator == InpatientOnlyIndicator && !invalid.Contains(l)).Select(l => (l.DateOfService, l.Id)).ToList();
        if (days.Count == 0)
        {
            return false;
        }

        // The services on those dates the OPPS gives no rate of their own, such as a laboratory test, which another fee
        // schedule would pay on another date.
        var unrated = lines.Where(l => rows[l.Id] is { } row && row.Indicator != InpatientOnlyIndicator && !priced.Contains(l)
            && days.Any(d => d.DateOfService == l.DateOfService)).ToList();
        if (lines.Any(l => l.Modifiers.Contains(Expired)))
        {
            Each([.. priced, .. unrated], new Withheld(new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the single payment through APC 5881 when the patient dies before admission (modifier CA)"))));
            return true;
        }

        foreach (var day in days.GroupBy(d => d.DateOfService).ToList())
        {
            if (!lines.Any(l => rows[l.Id] is { Indicator: "J1" } || (rows[l.Id] is { Indicator: "T" } && l.DateOfService == day.Key)))
            {
                continue;
            }

            var procedures = lines.Where(l => day.Any(d => d.Id == l.Id)).ToList();
            if (procedures.Select(l => OppsSystem.PackagingLists(line with { Line = l }).Problem).FirstOrDefault(p => p is not null) is { } problem)
            {
                Each([.. priced, .. unrated], new Withheld(problem));
                return true;
            }

            if (procedures.TrueForAll(l => OppsSystem.Packages(line, l) is { SeparateProcedure: true }))
            {
                days.RemoveAll(d => d.DateOfService == day.Key);
            }
        }

        foreach (var other in priced.Concat(unrated))
        {
            if (days.FirstOrDefault(d => d.DateOfService == other.DateOfService) is { Id: { } procedure })
            {
                _results[other.Id] = new Denied(new Reason(ReasonCodes.MedicareDoesNotPay, ("status", $"a service on the date of the inpatient-only procedure (status indicator C) on line {procedure}")), "Not paid: on the date of an inpatient-only procedure");
            }
        }

        // The services on other dates are planned without those not paid.
        priced.RemoveAll(l => _results.ContainsKey(l.Id));
        return false;
    }

    private void Each(List<LineRequest> lines, Result result) => lines.ForEach(l => _results[l.Id] = result);

    private void Plan(LineContext line, IReadOnlyList<LineRequest> lines, Dictionary<string, OppsRate?> rows, List<LineRequest> priced)
    {
        var apcs = line.Data.OppsApc.On(line.Day)?.Data;
        var rule = line.Data.OppsRule.On(line.Day);

        // Lines the code editor denies, and why: by a code pair edit, on the date of an inpatient-only procedure, or as an
        // inherently bilateral procedure billed twice, which packages in every way. A comprehensive procedure among the
        // others still packages the claim, and a visit can still qualify it for observation (edit 47). Any denied critical
        // care still packages its services.
        var whole = OppsSystem.ClaimOf(line);
        var byPair = CodingEdits.DeniedByPairOnHospitalClaim(line);
        var denied = new Dictionary<string, string>();
        foreach (var other in whole.Where(l => OppsSystem.Prices(line, l, rows[l.Id])))
        {
            var why = byPair.Contains(other.Id) ? "which a code pair edit denies"
                : _results.GetValueOrDefault(other.Id) is Denied ? "which is not paid on the date of an inpatient-only procedure"
                : OppsSystem.InherentlyBilateralTwice(line with { Line = other }) ? "which the code editor rejects as billed more than once on its date (edit 17)"
                : null;
            if (why is not null)
            {
                denied[other.Id] = why;
            }
        }

        // A composite candidate counts under its APC's status indicator (IOCE specification, 5.4.1), and so does a visit not
        // paid through APC 8011 (5.6.4 part 1, item 7). A line packaged or not paid counts as none, and so does a monitoring
        // service the code editor packages only into critical care.
        string? Standard(LineRequest l) => rows[l.Id] is not { } row ? null
            : _results.GetValueOrDefault(l.Id) is Packaged or Denied ? "N"
            : row.Indicator is not ("J2" or "Q3") ? row.Indicator
            : row.Indicator == "Q3" && OppsSystem.Packages(line, l) is { StvPackaged: true } ? "N"
            : row.Apc is { } own ? apcs?.GetValueOrDefault(own)?.Indicator : null;
        bool Has(params string[] indicators) => lines.Any(l => Standard(l) is { } standard && indicators.Contains(standard));
        string Si(LineRequest l) => rows[l.Id]!.Indicator;
        LineRequest? Highest(IEnumerable<LineRequest> of) => of.OrderByDescending(l => rows[l.Id]!.Rate).ThenBy(Si, StringComparer.Ordinal).FirstOrDefault();

        foreach (var (alone, why) in priced.Select(l => (Line: l, Why: Alone(line, l, lines, whole, rows))).Where(l => l.Why is not null).ToList())
        {
            _results[alone.Id] = new Denied(new Reason(ReasonCodes.MedicareDoesNotPay, ("status", why!)), "Not paid: billed without the service it goes with");
            priced.Remove(alone);
        }

        // A J1 service makes the claim one comprehensive service (10.2.3).
        var comprehensive = whole.Where(l => (priced.Contains(l) || denied.ContainsKey(l.Id)) && Si(l) == "J1").ToList();
        if (comprehensive.Count > 0)
        {
            PackageProcedures(line, comprehensive, denied, lines, priced, rows, apcs, rule);
            return;
        }

        // Direct referral for observation (chapter 4, 290.5.2): paid only with observation (G0378) on its date and no service
        // with status indicator T or V, another visit among them, or critical care (APC 5041), that day; otherwise status
        // indicator N, packaged. Only the first on the claim is paid (IOCE specification, 5.6.4 part 1, item 6). Observation
        // of eight hours pays it through APC 8011, which is decided first.
        void Referrals()
        {
            var referrals = priced.Where(l => l.Code == DirectAdmission && !_results.ContainsKey(l.Id)).ToList();
            foreach (var referral in referrals)
            {
                var day = lines.Where(l => l.DateOfService == referral.DateOfService && l.Code != DirectAdmission).ToList();
                if (!day.Any(l => l.Code == Observation) || day.Any(l => Standard(l) is "T" or "V" || rows[l.Id]?.Apc == CriticalCareApc))
                {
                    _results[referral.Id] = Packed("status indicator N: a direct referral for observation without observation on its date, or with another visit, a service with status indicator T or V, or critical care that day");
                }
                else if (apcs is null && day.Any(l => rows[l.Id]?.Indicator is "J2" or "Q3"))
                {
                    // The status indicator of another visit or a composite candidate comes from addendum A.
                    _results[referral.Id] = new Withheld(line.Data.Missing(line.Data.OppsApc, line.Day));
                }
                else if (referrals.Any(l => l != referral && _results.GetValueOrDefault(l.Id) is null && referrals.IndexOf(l) < referrals.IndexOf(referral)))
                {
                    _results[referral.Id] = Packed("status indicator N: another direct referral for observation on the claim is paid");
                }
            }
        }

        // Conditionally packaged services (10.4, 10.4.1) that no other service packages: Q1 by S, T or V, Q2 by T. Of them only
        // the one with the highest rate is paid; of equal rates, Q1 before Q2 (as CMS's code editor V27.3 does), then the first entered.
        bool Open(LineRequest l) => !_results.ContainsKey(l.Id) && (Si(l) == "Q1" ? !Has("S", "T", "V") : Si(l) == "Q2" && !Has("T"));

        // Paid on its own, it takes its APC's status indicator (5.4.1): a comprehensive one packages the claim, and a procedure
        // leaves no observation stay to pay for.
        var alonePaid = apcs is null ? null : Highest(priced.Where(Open)) is { } highest && rows[highest.Id]!.Apc is { } paidApc && apcs.GetValueOrDefault(paidApc) is { } own ? (Line: highest, Apc: own) : ((LineRequest Line, OppsApc Apc)?)null;
        if (alonePaid is { Apc.Indicator: "J1" } through)
        {
            Package(line, through.Line, denied.GetValueOrDefault(through.Line.Id), through.Apc.Apc, lines, priced, rows, apcs, $"comprehensive APC {through.Apc.Apc}");
            return;
        }

        // Observation: C-APC 8011 (90 FR 53448, section II.A.2.b(1)), paid on the visit with the highest rate. All the hours
        // are on one line; the code editor returns a claim with more (IOCE specification, 5.6.4 part 1, items 3 and 5; edit 51).
        // A procedure the code editor denies still rules it out, as CMS's code editor V27.3 answers, though it packages no
        // conditionally packaged service.
        if (!Has("T") && !whole.Any(l => denied.ContainsKey(l.Id) && Si(l) == "T") && alonePaid is not { Apc.Indicator: "T" } && lines.Where(l => l.Code == Observation).Sum(l => l.Units ?? 1) >= 8)
        {
            var observed = lines.Where(l => l.Code == Observation).Select(l => l.DateOfService).ToList();
            var visit = Highest(whole.Where(l => (priced.Contains(l) || denied.ContainsKey(l.Id)) && Si(l) == "J2"
                && (observed.Contains(l.DateOfService) || (l.Code != DirectAdmission && observed.Contains(l.DateOfService.AddDays(1))))));
            if (visit is not null && observed.Count > 1)
            {
                Withhold(line, lines, priced, rows, new Reason(ReasonCodes.ObservationLines, ("code", Observation)));
                return;
            }

            if (visit is not null)
            {
                Package(line, visit, denied.GetValueOrDefault(visit.Id), ObservationApc, lines, priced, rows, apcs, "comprehensive APC 8011, observation services");
                return;
            }
        }

        Referrals();
        CriticalCare(line, lines, whole, rows, priced, rule);
        var composite = Composites(line, lines, priced.Where(l => Si(l) != "Q2" || !Has("T")), rows, apcs, rule);
        var open = new List<LineRequest>();
        foreach (var other in priced.Where(l => Si(l) is "Q1" or "Q2" && !_results.ContainsKey(l.Id)).ToList())
        {
            if (Si(other) == "Q1" && (composite || Has("S", "T", "V")))
            {
                _results[other.Id] = Packed("status indicator Q1, packaged with a service on the claim with status indicator S, T or V");
            }
            else if (Si(other) == "Q2" && Has("T"))
            {
                _results[other.Id] = Packed("status indicator Q2, packaged with a service on the claim with status indicator T");
            }
            else if (apcs is null && lines.Any(l => rows[l.Id]?.Indicator is "J2" or "Q3" && _results.GetValueOrDefault(l.Id) is not Packaged))
            {
                // The status indicator of a visit or a composite candidate, which could package this service, comes from addendum A.
                _results[other.Id] = new Withheld(line.Data.Missing(line.Data.OppsApc, line.Day));
            }
            else
            {
                open.Add(other);
            }
        }

        if (open.Count > 1)
        {
            var kept = Highest(open)!;
            _results[kept.Id] = new Kept(new Reason(ReasonCodes.ConditionallyPackagedKept));
            foreach (var other in open.Where(l => l != kept))
            {
                _results[other.Id] = Packed($"status indicator {Si(other)}, packaged into the payment for {kept.Code} on line {kept.Id}, the highest paid of the conditionally packaged services{(denied.TryGetValue(kept.Id, out var why) ? $", {why}" : "")}");
            }
        }
    }

    // Why a hospital is not paid for a service billed without the one it goes with; null when it is not such a service, or has
    // it. Trauma activation needs critical care on its date (code editor edit 76; it also needs a trauma revenue code, which
    // the estimate does not see). A software add-on code needs its primary procedure on the claim (edit 106; 4.2.2): other
    // add-on codes do not on this type of claim.
    private static string? Alone(LineContext line, LineRequest other, IReadOnlyList<LineRequest> lines, IReadOnlyList<LineRequest> whole, Dictionary<string, OppsRate?> rows)
    {
        if (other.Code == TraumaActivation)
        {
            return whole.Any(l => l.DateOfService == other.DateOfService && rows[l.Id]?.Apc == CriticalCareApc) ? null
                : "trauma activation is paid only with critical care on the same date (code editor edit 76)";
        }

        return OppsSystem.Packages(line, other) is { SoftwareAddOn: true }
            && OppsSystem.EditorOf(line with { Line = other }).Data!.SoftwarePrimaries(other.Code, line.Day).ToList() is { Count: > 0 } primaries
            && !lines.Any(l => primaries.Contains(l.Code))
                ? "an add-on code for software is paid only with its primary procedure on the claim (code editor edit 106)"
                : null;
    }

    private void PackageProcedures(LineContext line, List<LineRequest> comprehensive, Dictionary<string, string> denied, IReadOnlyList<LineRequest> lines, List<LineRequest> priced, Dictionary<string, OppsRate?> rows, FrozenDictionary<string, OppsApc>? apcs, Served<OppsRule>? rule)
    {
        // One primary service, by addendum J's rank: 1 first; of equal ranks, the first entered.
        if (rule is null)
        {
            Withhold(line, lines, priced, rows, line.Data.Missing(line.Data.OppsRule, line.Day));
            return;
        }

        // The code editor's files rank a procedure that is new since the final rule.
        decimal? Rank(LineRequest l, bool addendum) => addendum ? rule.Data.Ranks.GetValueOrDefault(l.Code)?.Rank : OppsSystem.PackagingLists(line with { Line = l }).Data?.Rank(l.Code, line.Day)?.Value;
        var addendum = comprehensive.TrueForAll(l => Rank(l, true) is not null);
        if (comprehensive.Count > 1 && !addendum && comprehensive.Exists(l => Rank(l, false) is null))
        {
            // From 2027 CMS has the ranks in a workbook that is read only under the CPT license (CPT-09).
            Withhold(line, lines, priced, rows, rule.Data.Ranks.Count == 0 && line.Data.WithoutLevelOne.Contains(rule.Release)
                ? new Reason(ReasonCodes.SourceAuthorizationMissing)
                : new Reason(ReasonCodes.NotImplementedInRelease, ("what", "choosing the primary comprehensive service when neither addendum J nor the code editor's files rank every one on the claim")));
            return;
        }

        var primary = comprehensive.OrderBy(l => Rank(l, addendum) ?? 0).First();

        // A complexity adjustment: the primary service with another J1 service or an add-on code that addendum J pairs it with,
        // or with itself when billed for more than one unit or with the bilateral modifier (IOCE specification, 5.6.3 C). A
        // discontinued comprehensive procedure leaves the claim without one (5.6.3 E).
        var others = lines.Where(l => l.Id != primary.Id).Select(l => l.Code);
        if ((primary.Units ?? 1) > 1 || PaymentModifierRoles.Has(line with { Line = primary }, PaymentModifierRoles.Bilateral))
        {
            others = others.Append(primary.Code);
        }

        var discontinued = comprehensive.Any(l => OppsSystem.Discontinued(line with { Line = l }));
        var promoted = discontinued ? [] : others.Distinct().Select(code => rule.Data.Complexity.GetValueOrDefault((primary.Code, code))?.Apc).OfType<string>().Distinct().ToList();
        if (promoted.Count > 1)
        {
            Withhold(line, lines, priced, rows, new Reason(ReasonCodes.NotImplementedInRelease, ("what", "a claim whose services qualify the primary comprehensive service for complexity adjustments to different APCs")));
            return;
        }

        var apc = promoted.Count == 1 ? promoted[0] : rows[primary.Id]!.Apc!;
        Package(line, primary, denied.GetValueOrDefault(primary.Id), apc, lines, priced, rows, apcs, promoted.Count == 1 ? $"comprehensive APC {apc}, after a complexity adjustment" : $"comprehensive APC {apc}");

        // Planning for radiosurgery is paid apart from it, its imaging through a composite APC as on any claim.
        if (apc == RadiosurgeryApc)
        {
            Composites(line, lines, priced, rows, apcs, rule);
        }
    }

    // One line pays the claim at an APC's rate, once; every other service is packaged into it, apart from the exclusions. A
    // payer that the code editor denies, for the reason given, is paid nothing, and still packages the others.
    private void Package(LineContext line, LineRequest payer, string? denied, string apc, IReadOnlyList<LineRequest> lines, List<LineRequest> priced, Dictionary<string, OppsRate?> rows, FrozenDictionary<string, OppsApc>? apcs, string what)
    {
        if (apcs is null)
        {
            Withhold(line, lines, priced, rows, line.Data.Missing(line.Data.OppsApc, line.Day));
            return;
        }

        if (apcs.GetValueOrDefault(apc) is not { Rate: not null } row)
        {
            Withhold(line, lines, priced, rows, new Reason(ReasonCodes.NoRateListed, ("source", line.Data.OppsApc.Title), ("code", $"APC {apc}"), ("date", Reason.Day(line.Day))));
            return;
        }

        Comprehensive = true;
        if (denied is null)
        {
            _results[payer.Id] = new PaidAs(row, new Reason(ReasonCodes.PaidThroughApc, ("apc", what)), OppsSystem.Packaging);
        }

        foreach (var other in Packable(line, lines, priced, rows).Where(l => l != payer))
        {
            var (editor, problem) = OppsSystem.PackagingLists(line with { Line = other });
            if (apc == RadiosurgeryApc && editor?.Code(other.Code, line.Day) is { RadiosurgeryPlanning: true })
            {
                continue;
            }

            // Without the code editor's lists: a service another schedule pays, or one without a copayment, such as a
            // preventive service, may be one a comprehensive APC leaves out.
            _results[other.Id] = problem is not null && (rows[other.Id] is { NoCopayment: true } || !priced.Contains(other))
                ? new Withheld(problem)
                : Packed($"status indicator {rows[other.Id]!.Indicator}, packaged into {what}, {(denied is null ? $"paid on line {payer.Id}" : $"of line {payer.Id}, {denied}")}");
        }
    }

    // The services a comprehensive APC could package: those the OPPS prices, and those it leaves to another fee schedule.
    private List<LineRequest> Packable(LineContext line, IReadOnlyList<LineRequest> lines, List<LineRequest> priced, Dictionary<string, OppsRate?> rows) =>
        [.. lines.Where(l => !_results.ContainsKey(l.Id) && rows[l.Id] is { } row && (priced.Contains(l) || row.Indicator is "A" or "Y") && !NeverPackaged(line.Data, line.Day, l.Code, row))];

    private void Withhold(LineContext line, IReadOnlyList<LineRequest> lines, List<LineRequest> priced, Dictionary<string, OppsRate?> rows, Reason reason) =>
        Each(Packable(line, lines, priced, rows), new Withheld(reason));

    // Critical care packages the services the code editor lists with it, on any date of the claim, unless a line of the claim
    // has a modifier for a distinct service; the monitoring service that it also packages with others stays packaged even then.
    // Trauma activation packages nothing of its own.
    private void CriticalCare(LineContext line, IReadOnlyList<LineRequest> lines, IReadOnlyList<LineRequest> whole, Dictionary<string, OppsRate?> rows, List<LineRequest> priced, Served<OppsRule>? rule)
    {
        if (!whole.Any(l => rows[l.Id]?.Apc == CriticalCareApc))
        {
            return;
        }

        var distinct = whole.Any(l => l.Modifiers.Any(Distinct.Contains) || PaymentModifierRoles.Has(line with { Line = l }, PaymentModifierRoles.DistinctService));
        foreach (var other in priced.Where(l => !_results.ContainsKey(l.Id)).ToList())
        {
            if (OppsSystem.PackagingLists(line with { Line = other }).Problem is { } problem)
            {
                // Addendum M names the services that could be packaged, and the rest of the claim is ranked with them.
                if (rule?.Data.Composites.GetValueOrDefault(other.Code)?.Apcs.Contains(CriticalCareApc) == true)
                {
                    Each([.. priced.Where(l => Planned.Contains(rows[l.Id]!.Indicator))], new Withheld(problem));
                    return;
                }
            }
            else if (OppsSystem.Packages(line, other) is { CriticalCareAncillary: true } listed && (!distinct || listed.StvPackaged))
            {
                _results[other.Id] = Packed($"status indicator {rows[other.Id]!.Indicator}, packaged into the critical care on the claim");
            }
        }
    }

    // Composite APCs on each date (10.2.1; 90 FR 53448, section II.A.2.c). A procedure discontinued before anesthesia or
    // reduced is no composite candidate (IOCE specification, 5.5). Whether one is paid.
    private bool Composites(LineContext line, IReadOnlyList<LineRequest> lines, IEnumerable<LineRequest> candidates, Dictionary<string, OppsRate?> rows, FrozenDictionary<string, OppsApc>? apcs, Served<OppsRule>? rule)
    {
        var assigned = candidates
            .Where(l => !_results.ContainsKey(l.Id) && !OppsSystem.Terminated(line with { Line = l }))
            .Select(l => (Line: l, Apcs: rule?.Data.Composites.GetValueOrDefault(l.Code)?.Apcs ?? []))
            .Where(l => l.Apcs.Count > 0)
            .ToList();
        if (assigned.Count == 0)
        {
            return false;
        }

        if (apcs is null)
        {
            assigned.ForEach(l => _results[l.Line.Id] = new Withheld(line.Data.Missing(line.Data.OppsApc, line.Day)));
            return false;
        }

        var paid = false;
        foreach (var day in assigned.GroupBy(l => l.Line.DateOfService))
        {
            // More than one imaging procedure of one family on the date: one payment, with contrast if any was.
            foreach (var (without, with) in Imaging)
            {
                // A conditionally or independently bilateral procedure with the bilateral modifier counts as two units (IOCE specification, 5.5.5 C).
                var members = day.Where(l => l.Apcs.All(a => a == without || a == with)).ToList();
                decimal Counted(LineRequest l, decimal unknown) => OppsSystem.BothSides(line with { Line = l }) switch { true => 2, false => l.Units ?? 1, null => unknown };
                if (members.Sum(l => Counted(l.Line, 2)) <= 1)
                {
                    continue;
                }

                if (members.Sum(l => Counted(l.Line, 1)) <= 1)
                {
                    var unknown = members.First(l => OppsSystem.BothSides(line with { Line = l.Line }) is null).Line;
                    members.ForEach(l => _results[l.Line.Id] = new Withheld(OppsSystem.EditorOf(line with { Line = unknown }).Problem!));
                    continue;
                }

                var apc = with is not null && members.Any(l => l.Apcs is [var only] && only == with) ? with : without;
                paid |= Composite(line, [.. members.Select(m => m.Line)], apc, rows, apcs, $"composite APC {apc}");
            }

            // Mental health services whose rates add up to more than APC 5864's are paid at composite APC 8010.
            var mental = day.Where(l => l.Apcs is [MentalHealth]).Select(l => l.Line).ToList();
            if (mental.Count > 0)
            {
                if (apcs.GetValueOrDefault(MentalHealthCap)?.Rate is not { } cap)
                {
                    mental.ForEach(l => _results[l.Id] = new Withheld(new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"telling whether mental health services are paid through composite APC {MentalHealth} without APC {MentalHealthCap}'s rate, which addendum A does not list for the date"))));
                }
                else if (mental.Sum(l => rows[l.Id]!.Rate!.Value * (l.Units ?? 1)) > cap)
                {
                    // Training and education for mental health, always packaged, still carries the payment when it is the day's first.
                    var first = lines.FirstOrDefault(l => l.DateOfService == day.Key && !_results.ContainsKey(l.Id) && (l.Code == MentalHealthTraining || mental.Contains(l)))!;
                    paid |= Composite(line, mental.Contains(first) ? mental : [first, .. mental], MentalHealth, rows, apcs, "composite APC 8010, mental health services");
                }
            }
        }

        return paid;
    }

    // The first member entered pays the composite, as the code editor assigns it.
    private bool Composite(LineContext line, List<LineRequest> members, string apc, Dictionary<string, OppsRate?> rows, FrozenDictionary<string, OppsApc> apcs, string what)
    {
        if (apcs.GetValueOrDefault(apc) is not { Rate: not null } row)
        {
            members.ForEach(l => _results[l.Id] = new Withheld(new Reason(ReasonCodes.NoRateListed, ("source", line.Data.OppsApc.Title), ("code", $"APC {apc}"), ("date", Reason.Day(line.Day)))));
            return false;
        }

        var (older, problem) = OppsModifiers.Composite(line, members, apc);
        if (problem is not null)
        {
            Each(members, new Withheld(problem));
            return false;
        }

        var payer = members[0];
        _results[payer.Id] = new PaidAs(row, new Reason(ReasonCodes.PaidThroughApc, ("apc", what)), OppsSystem.Packaging, older);
        foreach (var other in members.Where(l => l != payer))
        {
            _results[other.Id] = Packed($"status indicator {rows[other.Id]!.Indicator}, paid through {what} on line {payer.Id}");
        }

        return true;
    }

    private static Packaged Packed(string status) => new(new Reason(ReasonCodes.NoSeparatePayment, ("status", status)));
}

/// <summary>
/// Packaging across one hospital's claim (chapter 4, 10.2 to 10.4.1): its whole claim is the scope, whatever the dates of
/// service, and each line keeps its own date (ENG-09).
/// </summary>
internal sealed class OppsPackagingRule(int position) : Adjustment
{
    public override string Rule => OppsSystem.Packaging;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        OppsClaim.Of(line).Outcome(line.Line.Id) is { } and not OppsClaim.Withheld ? $"claim|{line.Line.Ccn}" : null;

    // A line of the claim to the hospital that no estimate prices could change what packaging does (EDI-07).
    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        var outcome = OppsClaim.Of(line).Outcome(line.Line.Id);
        if (outcome is OppsClaim.Withheld withheld)
        {
            return withheld.Reason;
        }

        var row = OppsSystem.RowOf(line);
        if (!OppsSystem.Prices(line, line.Line, row) || OppsClaim.NeverPackaged(line.Data, line.Day, line.Line.Code, row!))
        {
            return null;
        }

        var seen = encounter.Select(l => l.Line.Id).ToHashSet();
        var unseen = OppsClaim.Considered(line).Where(l => !seen.Contains(l.Id) && Unpriced(line, l) && !OppsSystem.Rejected(line with { Line = l })).Select(l => l.Id).ToList();
        return unseen.Count > 0 ? Reason.LinkedUnavailable(unseen) : null;
    }

    // A line the OPPS would price, or whose code nothing shows, which has no estimate.
    private static bool Unpriced(LineContext line, LineRequest other) =>
        OppsSystem.RowOf(line, other.Code) is { } row
            ? row.Indicator is not ("A" or "Y" or "Q4") && !OppsSystem.PaidByPhysicianSchedule(line, other)
            : CodeShape.IsLevelOne(other.Code) || line.Data.Codes.On(line.Day)?.Data.Codes.ContainsKey(other.Code) != true;

    // Every service the claim could package, as entered, is taken to be the whole claim.
    public override Reason? Assumes(LineContext line, IReadOnlyList<LineContext> encounter) =>
        OppsSystem.RowOf(line) is { } row && OppsSystem.Prices(line, line.Line, row) && !OppsClaim.NeverPackaged(line.Data, line.Day, line.Line.Code, row)
            ? new Reason(ReasonCodes.NeedsClaimInformation, ("what", "the other services on the hospital's claim, which can package this one: the estimate takes the claim to be the lines entered"))
            : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            // Without the code editor's lists, whether the comprehensive APC leaves a service out is known only in part.
            if (OppsClaim.Of(draft.Line).Comprehensive && OppsSystem.PackagingLists(draft.Line).Problem is { } unlisted)
            {
                draft.Unseen(Rule, unlisted.Definition.AnotherDate ? new Reason(ReasonCodes.NoDatasetForDateOrSetting) : unlisted);
            }

            switch (OppsClaim.Of(draft.Line).Outcome(draft.Line.Line.Id))
            {
                case OppsClaim.Kept kept:
                    draft.Label(kept.Label);
                    break;
                case OppsClaim.Denied denied:
                    draft.Change(Rule, denied.Step, Operation.Multiply, new TraceValue("Share paid", 0, new StatedByRule(Rule), ValueFormat.Percent));
                    draft.NotPaid(denied.Reason);
                    break;
                case OppsClaim.Packaged packaged:
                    // A known $0, after the fee schedule amount (PS-08).
                    draft.Change(Rule, "No separate payment: packaged", Operation.Multiply, new TraceValue("Share paid", 0, new StatedByRule(Rule), ValueFormat.Percent));
                    draft.NotPaid(packaged.Label, packaged: true);
                    break;
                case OppsClaim.PaidAs paid when !OppsSystem.Prices(draft.Line, draft.Line.Line, OppsSystem.RowOf(draft.Line)):
                    // A line with no rate of its own has the composite's already.
                    draft.Label(paid.Label);
                    break;
                case OppsClaim.PaidAs paid when OppsSystem.Through(draft.Line, draft, paid, []) is { } rate:
                    draft.Unrounded = (rate, null);
                    draft.Becomes(OppsSystem.Total(draft, paid.Rule, $"Paid once, through APC {paid.Apc.Apc}"));
                    draft.Label(paid.Label);
                    break;
                default:
                    break;
            }
        }
    }
}

/// <summary>
/// The multiple procedure discount and its formulas, as the Integrated Outpatient Code Editor (IOCE) assigns them (IOCE
/// specification v27.3, sections 3.1.1, 5.3 and 5.4.1; chapter 4, 10.5 and 20.6). On one claim and one calendar day, of
/// the procedures with status indicator T that packaging leaves paid and that no modifier excludes from the discount, such
/// as a repeat procedure, the one with the highest payment is paid in full and each other at the discount share; units
/// count as procedures, as CMS's OPPS Pricer discounts them (CalculateDiscountRate). A conditionally packaged service paid
/// on its own takes its APC's status indicator. A procedure discontinued before anesthesia, or a reduced service, is paid
/// at the terminated share of one procedure, whatever its rank or status indicator, and is ranked at that share. A
/// procedure on a conditional or independent bilateral code with the bilateral modifier is paid for both sides: one and a
/// half procedures if it ranks highest, twice the discount share if not, and twice the rate on a line with status
/// indicator S or V. Ranked by the national rate. When any procedure of a day lacks what its formula needs, the others of
/// that day wait for it.
/// </summary>
internal sealed class OppsMultipleProcedureRule(int position) : Adjustment
{
    public override string Rule => OppsSystem.MultipleProcedures;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (!Paid(line))
        {
            return null;
        }

        // A service whose status indicator is not known is grouped with the day's procedures, which wait for it (Lacks).
        if (Ranked(line) || Si(line) is null)
        {
            var key = $"{line.Line.DateOfService:yyyy-MM-dd}|{line.Line.Ccn}";
            return Units(line) > 1 || Terminated(line) || Paired(line) || Si(line) is null
                || encounter.Any(o => o != line && o.Line.DateOfService == line.Line.DateOfService && o.Line.Ccn == line.Line.Ccn && Paid(o) && (Ranked(o) || Si(o) is null))
                ? key
                : null;
        }

        // Any other paid line takes only its own formula (5.3.2).
        return Terminated(line) || Paired(line) ? $"{line.Line.Id}|alone" : null;
    }

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (Link(line, encounter) is not { } key)
        {
            return null;
        }

        if (Own(line) is { } own)
        {
            return own;
        }

        // A day's procedures are ranked together: without one of them, none can be.
        var waiting = encounter.Where(o => o != line && Link(o, encounter) == key && Own(o) is not null).Select(o => o.Line.Id).ToList();
        return waiting.Count > 0 ? OppsClaim.Linked(waiting) : null;
    }

    // What the line's own formula needs and the data lacks. A line the code editor returns or rejects has no estimate for
    // that reason, which this one would hide.
    private static Reason? Own(LineContext line)
    {
        var row = OppsSystem.RowOf(line)!;
        if (OppsSystem.Edited(line, row) is not null)
        {
            return null;
        }

        if (Si(line) is null)
        {
            return line.Data.OppsApc.On(line.Day) is null
                ? line.Data.Missing(line.Data.OppsApc, line.Day)
                : new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"ranking a service whose APC {row.Apc} addendum A does not list for the date, which gives its status indicator"));
        }

        if (line.Data.Policy.Find(OppsSystem.DiscountShare, line.Day) is null)
        {
            return new Reason(ReasonCodes.NoDataForDate, ("source", "OPPS multiple procedure share"), ("date", Reason.Day(line.Day)));
        }

        if (Terminated(line) && line.Data.Policy.Find(OppsSystem.TerminatedShare, line.Day) is null)
        {
            return new Reason(ReasonCodes.NoDataForDate, ("source", "OPPS terminated procedure share"), ("date", Reason.Day(line.Day)));
        }

        if (!Terminated(line) && !Paired(line))
        {
            return null;
        }

        if (OppsClaim.Of(line).Outcome(line.Line.Id) is OppsClaim.PaidAs paid && OppsSystem.RowOf(line)!.Indicator != "J1" && paid.Apc.Apc != OppsSystem.RowOf(line)!.Apc)
        {
            return new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the terminated procedure discount on a service paid through an APC other than its own comprehensive APC"));
        }

        // The code's bilateral kind and whether it is device-intensive come from the code editor's files.
        if (OppsSystem.EditorOf(line) is { Problem: { } problem })
        {
            return problem;
        }

        if (PaymentModifierRoles.Has(line, PaymentModifierRoles.TerminatedBeforeAnesthesia) && Editor(line) is { TerminatedDevice: true })
        {
            if (OppsSystem.OwnDevice(line) is null)
            {
                return OppsSystem.PackagingLists(line).Problem
                    ?? new Reason(ReasonCodes.NotImplementedInRelease, ("what", "taking the device off the rate of a procedure discontinued before anesthesia when CMS's code editor files give no amount for it"));
            }

            // Its part is worked out with every line the claim pays.
            if (OppsClaim.Considered(line).Where(l => l.Id != line.Line.Id && OppsClaim.Of(line).Outcome(l.Id) is OppsClaim.Withheld).Select(l => l.Id).ToList() is { Count: > 0 } withheld)
            {
                return OppsClaim.Linked(withheld);
            }
        }

        // The specification's formulas do not say how a repeat procedure, which is not discounted, is paid for both sides.
        return !Terminated(line) && Both(line) && Si(line) == "T" && NonDiscount(line)
            ? new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the payment for both sides of a repeat procedure with status indicator T"))
            : null;
    }

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        var day = linked[0].Line.Day;
        var discount = linked[0].Line.Data.Policy.Find(OppsSystem.DiscountShare, day)!;
        var share = new TraceValue("Share paid for each procedure after the first", discount.Value, new PolicySource(discount), ValueFormat.Percent);
        var highest = linked.Select((d, i) => (Draft: d, Index: i)).Where(x => Ranked(x.Draft.Line))
            .OrderByDescending(x => Ranking(x.Draft.Line)).ThenBy(x => x.Index).Select(x => x.Draft).FirstOrDefault();
        foreach (var draft in linked)
        {
            var line = draft.Line;
            var units = Units(line);
            var paired = Both(line);
            if (Terminated(line))
            {
                // Formula 3: the terminated share of one procedure.
                var terminated = line.Data.Policy.Find(OppsSystem.TerminatedShare, day)!;
                var paid = new TraceValue("Share paid for a procedure discontinued before anesthesia", terminated.Value, new PolicySource(terminated), ValueFormat.Percent);
                Change(draft, units == 1 ? paid : Computed("Share paid: one procedure at the terminated share", terminated.Value / units));
            }
            else if (!Ranked(line))
            {
                // Formula 8: both sides at the full rate; 1 otherwise.
                if (paired)
                {
                    Change(draft, Computed("Share paid: both sides of a bilateral procedure", 2));
                }
            }
            else if (draft == highest)
            {
                // Formula 4 for both sides, 2 otherwise: the first procedure in full, the others at the discount.
                if (paired)
                {
                    Change(draft, Computed("Share paid: one side in full and the other at the discount", (1 + share.Value) / units));
                }
                else if (units > 1)
                {
                    Change(draft, Computed("Share paid across the units: the first in full, the others at the discount", (1 + (share.Value * (units - 1))) / units));
                }
            }
            else
            {
                // Formula 9 for both sides, 5 otherwise.
                Change(draft, paired ? Computed("Share paid: both sides at the discount", 2 * share.Value / units) : share);
            }
        }
    }

    // CMS's OPPS Pricer truncates each fraction to 8 places, and multiplies it by the unrounded rate and the units.
    private TraceValue Computed(string name, decimal value) =>
        new(name, decimal.Round(value, 8, MidpointRounding.ToZero), new StatedByRule(Rule), ValueFormat.Percent);

    private void Change(Draft draft, TraceValue share)
    {
        draft.Becomes(OppsSystem.Total(draft, Rule, "After the multiple procedure discount", share));
        draft.Discount = share;
    }

    // A line with a rate that packaging leaves paid, or could: one the claim withholds has no estimate,
    // so the day's procedures it is ranked with wait for it.
    // A discontinued comprehensive procedure paid through its APC takes the terminated share too (5.6.3 E). A line the code
    // editor rejects is ignored (5.3).
    private static bool Paid(LineContext line) =>
        OppsSystem.RowOf(line) is { Rate: not null } && !OppsSystem.Rejected(line) && OppsClaim.Of(line).Outcome(line.Line.Id) switch
        {
            null or OppsClaim.Kept or OppsClaim.Withheld => true,
            OppsClaim.PaidAs => Terminated(line),
            _ => false,
        };

    // The status indicator the paid line is paid under (5.4.1); null when not known. A service with status indicator Q1 or
    // Q2 is paid on its own only with no procedure that day to rank it with, since a T procedure or a composite candidate
    // packages it, so without addendum A it keeps its own.
    private static string? Si(LineContext line)
    {
        var row = OppsSystem.RowOf(line)!;
        return OppsSystem.PaidIndicator(line, row) ?? (row.Indicator is "Q1" or "Q2" ? row.Indicator : null);
    }

    private static decimal Units(LineContext line) => OppsSystem.PaidUnits(line);

    // A T procedure subject to the discount: no modifier excludes it, such as a repeat procedure (5.3.1).
    private static bool Ranked(LineContext line) => Paid(line) && Si(line) == "T" && !NonDiscount(line);

    // The code editor excludes a line with modifiers it flags from the discount, a repeat procedure's among them (5.3.1).
    private static bool NonDiscount(LineContext line) =>
        PaymentModifierRoles.Has(line, PaymentModifierRoles.RepeatBySamePractitioner) || PaymentModifierRoles.Has(line, PaymentModifierRoles.RepeatByOtherPractitioner)
        || line.Line.Modifiers.Any(m => line.Data.CodeEditor.On(line.Day)?.Data.Modifier(m, line.Day) is { NonDiscount: true });

    private static bool Terminated(LineContext line) => OppsSystem.Terminated(line);

    // The bilateral modifier on a line it can be paid for: a procedure with status indicator T, S or V, or a composite
    // candidate paid on its own under one. On a comprehensive or composite service, or a conditionally packaged one paid
    // on its own, it is ignored (5.3.1, 5.4.1).
    private static bool Paired(LineContext line) =>
        PaymentModifierRoles.Has(line, PaymentModifierRoles.Bilateral)
        && (OppsSystem.RowOf(line)!.Indicator is "T" or "S" or "V" || (OppsSystem.RowOf(line)!.Indicator == "Q3" && Si(line) is "T" or "S" or "V"));

    // Paired on a conditional or independent bilateral code, which is paid for both sides.
    private static bool Both(LineContext line) => Paired(line) && Editor(line) is { Bilateral: BilateralKind.Conditional or BilateralKind.Independent };

    private static EditorCode? Editor(LineContext line) => OppsSystem.EditorOf(line).Data?.Code(line.Line.Code, line.Day);

    // The payment that decides the highest: the national rate, at the terminated share where it applies, without a device
    // that was not used (5.3.1).
    private static decimal Ranking(LineContext line) =>
        (OppsSystem.RowOf(line)!.Rate!.Value - (OppsSystem.OwnDevice(line)?.Value ?? 0)) * (Terminated(line) ? line.Data.Policy.Find(OppsSystem.TerminatedShare, line.Day)!.Value : 1);
}
