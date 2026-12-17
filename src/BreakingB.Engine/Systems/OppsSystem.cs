using System.Collections.Frozen;
using System.Globalization;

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
    internal const string CostSharing = "opps.cost-sharing";
    internal const string Modifiers = "opps.modifiers";
    internal const string MultipleProcedures = "opps.multiple-procedures";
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
    internal const string OffsetRatio = "opps-remedy-offset";
    internal const string ReportingRatio = "opps-reporting-ratio";
    internal const string RuralFactor = "opps-rural-adjustment";

    // Status indicators (addendum D1) whose rate a hospital is paid, adjusted as the final rule's steps say.
    internal static readonly FrozenSet<string> Priced = FrozenSet.Create("G", "J1", "J2", "K", "Q1", "Q2", "Q3", "R", "S", "S1", "T", "U", "V");

    // Wage adjusted: R, U, drugs and skin substitutes are not (CY 2026 final rule, 90 FR 53448, steps 1 to 7).
    private static readonly FrozenSet<string> Wage = FrozenSet.Create("J1", "J2", "P", "Q1", "Q2", "Q3", "S", "T", "V");

    // The reduction for failing quality reporting: not for New Technology APCs, drugs or skin substitutes (chapter 4, 10.6.2.2; 90 FR 53448).
    private static readonly FrozenSet<string> Reduced = FrozenSet.Create("J1", "J2", "P", "Q1", "Q2", "Q3", "R", "S", "T", "U", "V");

    // The 340B remedy offset, for the hospitals in addendum R (addendum B's notes).
    private static readonly FrozenSet<string> Offset = FrozenSet.Create("J1", "J2", "P", "Q1", "Q2", "Q3", "R", "S", "S1", "T", "U", "V");

    // Not raised for a rural sole community hospital: separately paid drugs and biologicals, brachytherapy sources, items
    // paid at charges reduced to cost and pass-through devices (chapter 4, 10.6.1; 90 FR 53448).
    private static readonly FrozenSet<string> NotRural = FrozenSet.Create("F", "G", "H", "H1", "K", "K1", "U");

    // Raised for a rural sole community hospital: not the indicators above, nor skin substitutes (S1), which CMS's OPPS
    // Pricer 2026.2 leaves out of the adjustment (calculateWageAdjustedPaymentAndSchAdj).
    private static bool RuralRaises(string indicator) => !NotRural.Contains(indicator) && indicator != "S1";

    // Not packaged into a comprehensive APC, by status indicator (addendum J, C-APC exclusions; chapter 4, 10.2.3).
    internal static readonly FrozenSet<string> Excluded = FrozenSet.Create("F", "G", "H", "H1", "K1", "L", "U");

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
        ["K1"] = "the payment limit of a non-opioid drug for post-surgical pain relief (status indicator K1)",
        ["P"] = "partial hospitalization and intensive outpatient per diem payment (status indicator P)",
    }.ToFrozenDictionary();

    // Packaged services, and those Medicare does not pay (addendum D1).
    private static readonly FrozenSet<string> NotPayable = FrozenSet.Create("D", "E1", "E2");

    // The device credit modifiers (chapter 4, 20.6.9 and 20.6.10).
    private static readonly FrozenSet<string> DeviceCredit = FrozenSet.Create("FB", "FC");

    // Modifiers that change what the line is paid, which this version does not apply (chapter 4, 20.6.9 to 20.6.15): the
    // device credits, an excepted or non-excepted off-campus department, and imaging on older equipment or film.
    private static readonly FrozenSet<string> PaymentChanging = FrozenSet.Create("CT", "FB", "FC", "FX", "FY", "PN", "PO");

    public override string Id => "opps";

    // The hospitals, the final rule's addenda and the Provider Specific File are no base: a missing one is reported where needed.
    public override IReadOnlyList<string> BaseDatasets { get; } = ["hcpcs", "opps"];

    protected override IReadOnlyList<string> OtherDatasets { get; } = ["asc-wage-index", "hospital-enrollments", "ipps-wage-index", "opps-apc", "opps-hospitals", "opps-rule", "opsf", "zcta-county"];

    // Packaging across the claim first, then the multiple procedure discount on what is still paid (chapter 4, 10.4, 10.5).
    public override IReadOnlyList<Adjustment> Adjustments { get; } = [new OppsPackagingRule(1), new OppsMultipleProcedureRule(2)];

    // The NCCI tables for outpatient hospital claims are not loaded; see Check.
    public override EditSetting? EditSetting => null;

    // CMS's fact sheet for the CY 2027 final rule lists changes whose inputs this version does not ask for.
    public override IReadOnlyList<MethodChange> MethodChanges { get; } =
    [
        new(new DateOnly(2027, 1, 1), "the calendar year 2027 OPPS changes: 340B drug payment, off-campus imaging, the cost-of-living adjustment in Alaska and Hawaii, and the conversion factor by hospital enrollment", false),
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
        if (line.Line.Setting != Setting)
        {
            return false;
        }

        if (RowOf(line) is { } row)
        {
            // Chapter 4, 180.7: no other service on the date of an inpatient-only procedure is paid, whoever would pay it.
            if (row.Indicator != OppsClaim.InpatientOnlyIndicator && OnInpatientOnlyDate(line))
            {
                return true;
            }

            // A comprehensive APC may package a service another fee schedule pays elsewhere (90 FR 53448, II.A.2.b).
            if (row.Indicator is "A" or "Y")
            {
                return HasComprehensive(line) || Unseen(line).Count > 0;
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
            && OppsClaim.DependsOnUnseen(row, code, sameDate, data.OppsApc.On(day)?.Data);
    }

    /// <summary>Whether addendum B gives the code status indicator C, an inpatient-only procedure, on the date.</summary>
    public static bool IsInpatientOnly(Snapshot data, string code, DateOnly day) =>
        data.Opps.On(day)?.Data.Find(code)?.Indicator == OppsClaim.InpatientOnlyIndicator;

    /// <summary>Whether the system finds a rate of the line's own for the row, from the data alone.</summary>
    internal static bool Prices(LineRequest line, OppsRate? row) =>
        row is { Rate: not null } && Priced.Contains(row.Indicator) && !line.Modifiers.Any(m => PaymentChanging.Contains(m) || CodeShape.IsLevelOneModifier(m));

    /// <summary>The lines of the line's claim to the same hospital, itself included, in the order entered.</summary>
    internal static IReadOnlyList<LineRequest> ClaimOf(LineContext line) =>
        line.Claim.Count == 0 ? [line.Line] : [.. line.Claim.Where(l => l.Setting == Setting && l.Ccn == line.Line.Ccn)];

    // Whether the line's claim has a comprehensive service (status indicator J1).
    private static bool HasComprehensive(LineContext line) => ClaimOf(line).Any(l => RowOf(line, l.Code)?.Indicator == "J1");

    // Whether another line of the claim on the line's date is an inpatient-only procedure.
    private static bool OnInpatientOnlyDate(LineContext line) =>
        ClaimOf(line).Any(l => l.Id != line.Line.Id && l.DateOfService == line.Line.DateOfService && RowOf(line, l.Code)?.Indicator == OppsClaim.InpatientOnlyIndicator);

    // A valid service on the claim with a status indicator that packages a laboratory test with status indicator Q4.
    private static bool PackagesLab(LineContext line) => ClaimOf(line).Any(l => PackagingLab(line, l) && !Invalid(line, l));

    private static bool PackagingLab(LineContext line, LineRequest other) =>
        RowOf(line, other.Code)?.Indicator is "J1" or "J2" or "S" or "T" or "V" or "Q1" or "Q2" or "Q3";

    // A line whose code or a modifier is not valid on its date has no estimate, so nothing may rest on it (EDI-07, MOD-03).
    internal static bool Invalid(LineContext line, LineRequest other) =>
        line.Data.Codes.On(other.DateOfService) is { } codes && Evaluation.Invalid(other, codes.Data, other.DateOfService, line.Data.DentalContent) is not null;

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

        var indicator = new TraceFact("OPPS status indicator", row.Indicator, Source(line, release, row.Row, "indicator"));

        // A service with no rate of its own on the date of an inpatient-only procedure: the claim decides it here.
        if (!Prices(line.Line, row))
        {
            switch (OppsClaim.Of(line).Outcome(line.Line.Id))
            {
                case OppsClaim.Denied denied:
                    draft.Trace.Add(Rate, "OPPS payment amount", Operation.Take, [new TraceValue("No payment", 0, new StatedByRule(Packaging))], facts: [indicator]);
                    draft.NotPaid(denied.Reason);
                    return null;
                case OppsClaim.Withheld withheld:
                    draft.Unavailable(withheld.Reason);
                    return null;
                default:
                    break;
            }
        }

        if (row.Indicator is "A" or "Y")
        {
            draft.Unavailable(Unseen(line) is { Count: > 0 } unseen ? OppsClaim.Linked(unseen) : new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"telling whether the comprehensive APC on the claim packages a service with status indicator {row.Indicator}, which no file this version reads shows")));
            return null;
        }

        if (row.Indicator == "Q4" && !PackagesLab(line))
        {
            // Whether a line the claim cannot see packages the test decides who pays it (EDI-07).
            draft.Unavailable(OppsClaim.Linked(Unseen(line)));
            return null;
        }

        if (row.Indicator is "N" or "Q4")
        {
            draft.Trace.Add(Rate, "OPPS payment amount", Operation.Take, [new TraceValue("No separate payment", 0, new StatedByRule(Rate))], facts: [indicator]);
            draft.NotPaid(new Reason(ReasonCodes.NoSeparatePayment, ("status", row.Indicator == "N"
                ? "status indicator N, packaged into the payment for other services"
                : "status indicator Q4, a laboratory test packaged with a service on the claim with status indicator J1, J2, S, T, V, Q1, Q2 or Q3")));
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

        if (line.Line.Modifiers.FirstOrDefault(PaymentChanging.Contains) is { } changing)
        {
            draft.Unavailable(new Reason(ReasonCodes.NotImplementedInRelease, ("what", DeviceCredit.Contains(changing) ? $"the device credit of modifier {changing}" : $"the payment change of modifier {changing}")));
            return null;
        }

        if (row.Rate is not { } amount)
        {
            draft.Unavailable(new Reason(ReasonCodes.NoRateListed, ("source", line.Data.Opps.Title), ("code", line.Line.Code), ("date", Reason.Day(line.Day))));
            return null;
        }

        draft.RateSource = line.Data.Opps.Rate(release, line.Day);
        var national = new TraceValue("National unadjusted OPPS rate", amount, Source(line, release, row.Row, "rate"));
        var apc = row.Apc is { } group ? new TraceFact("APC", group, Source(line, release, row.Row, "apc")) : null;
        if (HospitalOf(line, row.Indicator, row.Apc) is { Problem: { } problem })
        {
            draft.Unavailable(problem);
            return null;
        }

        return Adjust(line, draft, national, row.Indicator, row.Apc, [indicator, .. apc is null ? Array.Empty<TraceFact>() : [apc]]);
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
    }

    /// <summary>The hospital and the facts a rate with the status indicator is adjusted by, or the reason they are missing.</summary>
    internal static Hospital HospitalOf(LineContext line, string indicator, string? apc)
    {
        // Drugs are paid at the national rate everywhere.
        if (indicator is "G" or "K")
        {
            return new Hospital(null, null, null, null, false, null);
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
                return new Hospital(null, hospitals, null, null, false, null)
                {
                    Problem = new Reason(ReasonCodes.InputInvalid, ("input", "The CCN"), ("problem", $"neither CMS's outpatient Provider Specific File nor its OPPS impact file for {line.Day.Year} lists hospital {ccn}"), ("field", "ccn")),
                };
            }

            (psf, var problem) = OppsProviderHospital.Find(line, providers, provider);
            problem ??= Wage.Contains(indicator) ? psf!.Unworkable(line) : null;
            if (problem is not null)
            {
                return new Hospital(null, hospitals, null, null, false, null) { Problem = problem };
            }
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
    /// The rate for one unit at the hospital (90 FR 53448, section II.H, steps 1 to 7): the national rate reduced for failing quality
    /// reporting and rounded, times the 340B remedy offset; 60 percent of it adjusted by the hospital's wage index; raised
    /// for a rural sole community hospital. The inputs are those <see cref="HospitalOf"/> found.
    /// </summary>
    internal static TraceValue Adjust(LineContext line, Draft draft, TraceValue national, string indicator, string? apc, IReadOnlyList<TraceFact> facts)
    {
        var hospital = HospitalOf(line, indicator, apc);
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
            return draft.Trace.Add(Rate, "OPPS rate for one unit in the area", Operation.Add, [adjusted, other], true);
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

        if (hospital.Met == false && Reduced.Contains(indicator) && hospital.NewTechnology == false && policy.Find(ReportingRatio, line.Day) is { } ratio)
        {
            rate = draft.Trace.Add(Quality, "Reduced national rate, for failing quality reporting", Operation.Multiply, [rate, new TraceValue("Reporting ratio", ratio.Value, new PolicySource(ratio), ValueFormat.Number)], true, facts);
            facts = [];
        }

        // CMS's OPPS Pricer raises the national rate for a rural sole community hospital and rounds it to the cent before
        // the wage adjustment, and applies the 340B remedy offset after it (calculateWageAdjustedPaymentAndSchAdj).
        if ((row?.RuralSch ?? psf!.RuralSch) && RuralRaises(indicator) && policy.Find(RuralFactor, line.Day) is { } rural)
        {
            var listed = row is not null ? new TraceFact("Rural sole community hospital", "Y", line.Data.OppsHospitals.Source(hospital.Release!, row.Row, "rural_sch", line.Day)) : psf!.RuralFact(line);
            rate = draft.Trace.Add(RuralAdjustment, "Rate raised for a rural sole community hospital", Operation.Multiply, [rate, new TraceValue("Rural adjustment", rural.Value, new PolicySource(rural), ValueFormat.Number)], true, [.. facts, listed]);
            facts = [];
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
            rate = draft.Trace.Add(WageIndex, "Wage-adjusted rate", Operation.Add, [adjusted, other]);
            facts = [];
        }

        // Not for New Technology APCs, whose fixed rates the offset to the conversion factor leaves alone (90 FR 53721), as
        // the Pricer excludes them (isEligibleAPCFor340B).
        if (hospital.RemedyOffset && Offset.Contains(indicator) && !(indicator is "S" or "T" && hospital.NewTechnology == true)
            && policy.Find(OffsetRatio, line.Day) is { } offset)
        {
            var listed = new TraceFact("Listed in addendum R", ccn, line.Data.OppsRule.Source(hospital.Rule!, hospital.Rule!.Data.RemedyOffset[ccn], "ccn", line.Day));
            rate = draft.Trace.Add(RemedyOffset, "Rate after the 340B remedy offset", Operation.Multiply, [rate, new TraceValue("Remedy offset ratio", offset.Value, new PolicySource(offset), ValueFormat.Number)], facts: [.. facts, listed]);
            facts = [];
        }

        return draft.Trace.Add(Rate, "OPPS rate for one unit at the hospital", Operation.Take, [rate], true, [.. facts, named]);
    }

    public override void Calculate(LineContext line, Draft draft, TraceValue rate)
    {
        // Each unit of a discounted procedure is one procedure, as CMS's OPPS Pricer discounts the units after the first
        // (CalculateDiscountRate), so only whole ones can be ranked.
        if (RowOf(line)?.Indicator == "T" && decimal.Truncate(line.Units) != line.Units)
        {
            draft.Unavailable(new Reason(ReasonCodes.InputInvalid, ("input", "The number of units"), ("problem", "each unit of this procedure is one procedure, so it must be a whole number"), ("field", "units")));
            return;
        }

        draft.Found(draft.Trace.Add(Rate, "OPPS payment amount", Operation.Multiply, [rate, line.UnitsValue], true));
    }

    // A check an estimate by area skips: without the hospital's CCN, what the check needs is not known.
    private static Reason ByArea(string what) => new(ReasonCodes.NeedsClaimInformation, ("what", what));

    public override void Check(LineContext line, Draft draft)
    {
        var row = RowOf(line);
        var byArea = line.Line.Ccn is null && AreaOf(line).Area is not null;
        if (row is not null && Priced.Contains(row.Indicator) && byArea)
        {
            // The area fallback knows nothing of the hospital's own adjustments, each checked only where it could apply.
            if (Offset.Contains(row.Indicator))
            {
                draft.Check(RemedyOffset, CheckStatus.Skipped, ByArea("whether addendum R lists the hospital for the 340B remedy offset"), [AmountKind.FeeSchedule, .. Draft.AfterFee]);
            }

            if (RuralRaises(row.Indicator))
            {
                draft.Check(RuralAdjustment, CheckStatus.Skipped, ByArea("whether the hospital is a rural sole community hospital"), [AmountKind.FeeSchedule, .. Draft.AfterFee]);
            }
        }

        if (row is not null && Reduced.Contains(row.Indicator) && byArea)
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

        // An outlier payment needs the hospital's charges and cost-to-charge ratio (chapter 4, 10.7; PS-06).
        draft.Check(Outliers, CheckStatus.Skipped, new Reason(ReasonCodes.NeedsClaimInformation, ("what", "the hospital's charges and cost-to-charge ratio, which decide an outlier payment")), Draft.AfterFee);

        // The outpatient hospital NCCI tables are not loaded (ENG-10).
        draft.Check(CodingEdits, CheckStatus.Skipped, new Reason(ReasonCodes.NotImplementedInRelease, ("what", "NCCI edits for outpatient hospital claims")), Draft.AfterFee);

        if (CostShare(line).Unknown is { } unknownShare)
        {
            draft.Check(CostSharing, CheckStatus.Skipped, unknownShare);
        }
        else
        {
            draft.Check(CostSharing, CheckStatus.Checked);
        }

        var unknown = line.Line.Modifiers.Where(m => !PaymentChanging.Contains(m) && !CodeShape.IsLevelOneModifier(m)).Distinct().ToList();
        if (unknown.Count == 0)
        {
            draft.Check(Modifiers, CheckStatus.Checked);
        }
        else
        {
            draft.Check(Modifiers, CheckStatus.PartiallyChecked, new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"payment rules for modifier {string.Join(", ", unknown)}")), Draft.AfterFee);
        }
    }

    // The beneficiary payment percentage: the national copayment over the national rate, or 20 percent where addendum A or
    // B lists only a minimum copayment. It applies to the hospital's adjusted rate, so the copayment follows every
    // adjustment (90 FR 53448, section II.I.3; chapter 4, 30.2), and is capped at the inpatient deductible.
    public override CostShare CostShare(LineContext line)
    {
        var paidAs = OppsClaim.Of(line).Outcome(line.Line.Id) is OppsClaim.PaidAs paid && line.Data.OppsApc.On(line.Day) is not null ? paid.Apc : null;
        var row = line.Data.Opps.On(line.Day)?.Data.Find(line.Line.Code);
        if (paidAs is null && !Prices(line.Line, row))
        {
            return base.CostShare(line);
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
        TraceValue share;
        if (adjusted is { } lower && lower < listed && lower != cap?.Value)
        {
            share = new TraceValue("Coinsurance, as the adjusted copayment's share of the rate", lower / rate.Value, source("adjusted_copayment"), ValueFormat.Percent);
        }
        else if (copayment is { } national)
        {
            share = new TraceValue("Coinsurance, as the national copayment's share of the rate", national / rate.Value, source("copayment"), ValueFormat.Percent);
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
            // No copayment: most such services are preventive, for which the deductible is waived, but the addenda do not say which.
            return new CostShare(true, share, Unknown: new Reason(ReasonCodes.NotImplementedInRelease, ("what", "telling whether the deductible applies to a service without a copayment")));
        }

        if (cap is null)
        {
            return new CostShare(true, share, Unknown: new Reason(ReasonCodes.NoDataForDate, ("source", "OPPS copayment cap"), ("date", Reason.Day(line.Day))));
        }

        // The cap is for each procedure or service (chapter 4, 30.2): CMS's OPPS Pricer caps a line at the inpatient
        // deductible times its units times its discount rate (AdjustMaximumNationalReducedCoinsurance), drugs included.
        // A composite is one service.
        var services = paidAs is not null ? 1 : line.Units;
        if (decimal.Truncate(services) != services)
        {
            return new CostShare(true, share, Unknown: new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the copayment cap for part of a procedure or service")));
        }

        return new CostShare(true, share, new CoinsuranceCap(CostSharing, new TraceValue("Inpatient hospital deductible", cap.Value, new PolicySource(cap)), (int)services, "Procedures or services", "units"));
    }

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

    public override Reason? Refuses(SuppliedRate rate, LineContext line) =>
        base.Refuses(rate, line) ?? (Applies(line) ? null : new Reason(ReasonCodes.RateMismatch, ("what", "payment system")));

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
    internal sealed record PaidAs(OppsApc Apc, Reason Label, string Rule) : Result;

    /// <summary>Cannot be worked out.</summary>
    internal sealed record Withheld(Reason Reason) : Result;

    /// <summary>Not paid at all.</summary>
    internal sealed record Denied(Reason Reason) : Result;

    internal const string InpatientOnlyIndicator = "C";
    internal const string Expired = "CA";

    // The status indicators packaging and the multiple procedure discount decide by (10.2 to 10.5).
    internal static readonly FrozenSet<string> Planned = FrozenSet.Create("J1", "J2", "Q1", "Q2", "Q3", "S", "T", "V");

    private const string Observation = "G0378";
    private const string DirectAdmission = "G0379";
    private const string CriticalCareApc = "5041";
    private static readonly FrozenSet<string> Visits = FrozenSet.Create("G0380", "G0381", "G0382", "G0383", "G0384", "G0463");

    // The imaging families' composite APCs: without contrast, and with it.
    private static readonly (string Without, string? With)[] Imaging = [("8004", null), ("8005", "8006"), ("8007", "8008")];
    private const string MentalHealth = "8010";
    private const string MentalHealthCap = "5864";
    private const string ObservationApc = "8011";
    private static readonly FrozenSet<string> CriticalCare = FrozenSet.Create("5041", "5045");

    private readonly Dictionary<string, Result> _results = [];

    private OppsClaim()
    {
    }

    /// <summary>What packaging does to a line; null when it is paid as it stands.</summary>
    public Result? Outcome(string line) => _results.GetValueOrDefault(line);

    /// <summary>The lines whose payment packaging decides, apart from those it leaves as they stand.</summary>
    public IReadOnlyCollection<string> Decided => _results.Keys;

    /// <summary>The services the claim's estimate depends on that no line estimates, by line.</summary>
    public IReadOnlyList<string> Unseen { get; private set; } = [];

    public static OppsClaim Of(LineContext line)
    {
        var claim = new OppsClaim();
        if (line.Data.Opps.On(line.Day) is not { } release)
        {
            return claim;
        }

        var lines = OppsSystem.ClaimOf(line);
        var rows = lines.ToDictionary(l => l.Id, l => release.Data.Find(l.Code));
        var priced = lines.Where(l => OppsSystem.Prices(l, rows[l.Id])).ToList();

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
            var apcs = line.Data.OppsApc.On(line.Day)?.Data;
            var unseen = lines.Where(l => blind.Contains(l.Id)).ToList();
            var days = unseen.Concat(lines.Where(l => rows[l.Id]?.Indicator == InpatientOnlyIndicator)).Select(l => l.DateOfService).ToHashSet();
            var everyDate = invalid.Count > 0 || unseen.Any(l => OppsSystem.ChangesEveryDate(l.Modifiers));
            lines.Where(l => !blind.Contains(l.Id) && !invalid.Contains(l) && DependsOnUnseen(rows[l.Id], l.Code, everyDate || days.Contains(l.DateOfService), apcs)).ToList()
                .ForEach(l => claim._results[l.Id] = new Withheld(Linked([.. blind, .. procedures])));
            return claim;
        }

        // Every line is planned with the rows of one release; a claim whose dates fall in two is not planned. Nothing on the
        // date of an inpatient-only procedure is planned either, exclusions included (chapter 4, 180.7).
        if (lines.Select(l => line.Data.Opps.On(l.DateOfService)?.Release).Distinct().Count() > 1)
        {
            var apcs = line.Data.OppsApc.On(line.Day)?.Data;
            var inpatientDays = lines.Where(l => rows[l.Id]?.Indicator == InpatientOnlyIndicator).Select(l => l.DateOfService).ToHashSet();
            var quarters = new Withheld(new Reason(ReasonCodes.NotImplementedInRelease, ("what", "a claim whose dates of service fall in two OPPS quarters, which this version does not plan across")));
            lines.Where(l => rows[l.Id] is { } row && row.Indicator != InpatientOnlyIndicator
                    && (inpatientDays.Contains(l.DateOfService) || (priced.Contains(l) && !Excluded(l, rows, apcs)))).ToList()
                .ForEach(l => claim._results[l.Id] = quarters);
            return claim;
        }

        if (claim.InpatientOnly(lines, rows, priced, invalid))
        {
            return claim;
        }

        if (invalid.Count > 0)
        {
            var apcs = line.Data.OppsApc.On(line.Day)?.Data;
            lines.Where(l => !invalid.Contains(l) && !claim._results.ContainsKey(l.Id) && DependsOnUnseen(rows[l.Id], l.Code, true, apcs)).ToList()
                .ForEach(l => claim._results[l.Id] = new Withheld(Linked(procedures)));
            priced.RemoveAll(l => claim._results.ContainsKey(l.Id));
        }

        claim.Plan(line, lines, rows, priced);

        return claim;
    }

    /// <summary>
    /// The lines of the line's claim the OPPS would plan with but cannot rate: a Level I code whose row a release left out
    /// without CPT content, a code no file lists, or a service packaging decides by with a modifier or no rate of its own.
    /// </summary>
    internal static IReadOnlyList<string> Blind(LineContext line) =>
        line.Data.Opps.On(line.Day) is { } release && OppsSystem.ClaimOf(line) is var lines
            ? Blind(line, lines, lines.ToDictionary(l => l.Id, l => release.Data.Find(l.Code)))
            : [];

    private static List<string> Blind(LineContext line, IReadOnlyList<LineRequest> lines, Dictionary<string, OppsRate?> rows) =>
        [.. lines.Where(l => rows[l.Id] is { } row
                ? Planned.Contains(row.Indicator) && !OppsSystem.Prices(l, row)
                : CodeShape.IsLevelOne(l.Code) || line.Data.Codes.On(line.Day)?.Data.Codes.ContainsKey(l.Code) != true)
            .Select(l => l.Id)];

    internal static Reason Linked(IReadOnlyList<string> lines) => new(ReasonCodes.LinkedLineUnavailable, ("lines", string.Join(", ", lines)));

    /// <summary>
    /// Whether a line of the claim the plan cannot see could change a service's estimate. It could be a comprehensive
    /// service, which packages every service on the claim but its exclusions (chapter 4, 10.2.3; 90 FR 53448, section
    /// II.A.2.b), or an inpatient-only procedure, which leaves every other service on its date unpaid (chapter 4,
    /// 180.7). A service with no OPPS row is taken to depend on it; one the OPPS never pays (N, C and the like) is not.
    /// </summary>
    /// <param name="sameDate">Whether the unseen line may share the service's date.</param>
    internal static bool DependsOnUnseen(OppsRate? row, string code, bool sameDate, FrozenDictionary<string, OppsApc>? apcs)
    {
        if (row is null)
        {
            return true;
        }

        if (!OppsSystem.Priced.Contains(row.Indicator) && row.Indicator is not ("A" or "Q4" or "Y"))
        {
            return false;
        }

        return sameDate || !(OppsSystem.Excluded.Contains(row.Indicator) || code == OppsSystem.UnclassifiedDrug
            || (row.Apc is { } apc && apcs?.GetValueOrDefault(apc)?.NewTechnology == true));
    }

    // CMS does not pay for the other services on the date of an inpatient-only procedure (chapter 4, 180.7), unless the
    // patient died before admission (modifier CA) or the procedure is a separate procedure on a claim with a T service
    // that date or a J1 service, whose list the Integrated Outpatient Code Editor documentation gives. A procedure that is not
    // valid decides nothing here. Whether it decided.
    private bool InpatientOnly(IReadOnlyList<LineRequest> lines, Dictionary<string, OppsRate?> rows, List<LineRequest> priced, List<LineRequest> invalid)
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

        if (lines.Any(l => rows[l.Id] is { Indicator: "J1" } || (rows[l.Id] is { Indicator: "T" } && days.Any(d => d.DateOfService == l.DateOfService))))
        {
            Each([.. priced, .. unrated], new Withheld(new Reason(ReasonCodes.NotImplementedInRelease, ("what", "telling whether the inpatient-only procedure is a separate procedure, which the Integrated Outpatient Code Editor lists and which lets the claim's other services be paid"))));
            return true;
        }

        foreach (var other in priced.Concat(unrated))
        {
            if (days.FirstOrDefault(d => d.DateOfService == other.DateOfService) is { Id: { } procedure })
            {
                _results[other.Id] = new Denied(new Reason(ReasonCodes.MedicareDoesNotPay, ("status", $"a service on the date of the inpatient-only procedure (status indicator C) on line {procedure}")));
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
        bool Has(params string[] indicators) => lines.Any(l => rows[l.Id] is { } row && indicators.Contains(row.Indicator));
        string Si(LineRequest l) => rows[l.Id]!.Indicator;

        // A J1 service makes the claim one comprehensive service (10.2.3).
        var comprehensive = priced.Where(l => Si(l) == "J1").ToList();
        if (comprehensive.Count > 0)
        {
            Comprehensive(line, comprehensive, priced, rows, apcs, rule);
            return;
        }

        // Observation: C-APC 8011 (90 FR 53448, section II.A.2.b(1)).
        if (!Has("T") && lines.Where(l => l.Code == Observation).Sum(l => l.Units ?? 1) >= 8)
        {
            var observed = lines.Where(l => l.Code == Observation).Select(l => l.DateOfService).ToList();
            var visit = priced.FirstOrDefault(l =>
                (l.Code == DirectAdmission && observed.Contains(l.DateOfService)) || (Visits.Contains(l.Code) && observed.Any(d => l.DateOfService == d || l.DateOfService == d.AddDays(-1))));
            if (visit is not null)
            {
                Package(line, visit, ObservationApc, priced, rows, apcs, "comprehensive APC 8011, observation services");
                return;
            }

            // A Level I emergency department or critical care visit can qualify the claim too, which only CPT content shows.
            if (lines.Any(l => CodeShape.IsLevelOne(l.Code)))
            {
                var reason = new Reason(ReasonCodes.NotImplementedInRelease, ("what", "telling whether a Level I visit on the claim qualifies it for comprehensive APC 8011, observation services"));
                priced.Where(l => !Excluded(l, rows, apcs)).ToList().ForEach(l => _results[l.Id] = new Withheld(reason));
                return;
            }
        }

        // Direct referral for observation (chapter 4, 290.5.2): paid only with observation (G0378) on its date and no service
        // with status indicator T or V, or critical care (APC 5041), that day; otherwise status indicator N, packaged.
        foreach (var referral in priced.Where(l => l.Code == DirectAdmission && !_results.ContainsKey(l.Id)))
        {
            var day = lines.Where(l => l.DateOfService == referral.DateOfService).ToList();
            if (!day.Any(l => l.Code == Observation) || day.Any(l => rows[l.Id] is { Indicator: "T" or "V" } or { Apc: CriticalCareApc }))
            {
                _results[referral.Id] = Packed("status indicator N: a direct referral for observation without observation on its date, or with a service with status indicator T or V or critical care that day");
            }
        }

        // Critical care or trauma response packages the services addendum M assigns to it on its date, which this version
        // does not decide; the rest of the claim is ranked and packaged with them, so the claim is not planned, and the
        // services planning decides are withheld.
        if (priced.Any(c => rows[c.Id]!.Apc is { } own && CriticalCare.Contains(own)
            && priced.Any(l => l.DateOfService == c.DateOfService && rule?.Data.Composites.GetValueOrDefault(l.Code)?.Apcs.Any(CriticalCare.Contains) == true)))
        {
            var reason = new Reason(ReasonCodes.NotImplementedInRelease, ("what", "packaging services into critical care or trauma response on the same date"));
            priced.Where(l => Planned.Contains(Si(l))).ToList().ForEach(l => _results[l.Id] = new Withheld(reason));
            return;
        }

        var composite = Composites(line, priced, rows, apcs, rule);

        // Conditionally packaged services (10.4, 10.4.1).
        var open = new List<LineRequest>();
        foreach (var other in priced.Where(l => Si(l) is "Q1" or "Q2" && !_results.ContainsKey(l.Id)))
        {
            if (Si(other) == "Q1" && Has("S", "T", "V"))
            {
                _results[other.Id] = Packed("status indicator Q1, packaged with a service on the claim with status indicator S, T or V");
            }
            else if (Si(other) == "Q2" && Has("T"))
            {
                _results[other.Id] = Packed("status indicator Q2, packaged with a service on the claim with status indicator T");
            }
            else if (composite)
            {
                _results[other.Id] = Packed($"status indicator {Si(other)}, packaged into the composite APC payment on the claim");
            }
            else
            {
                open.Add(other);
            }
        }

        // Of the rest, only the one with the highest rate is paid; of equal rates, the first entered.
        if (open.Count > 1)
        {
            var kept = open.OrderByDescending(l => rows[l.Id]!.Rate).First();
            _results[kept.Id] = new Kept(new Reason(ReasonCodes.ConditionallyPackagedKept));
            foreach (var other in open.Where(l => l != kept))
            {
                _results[other.Id] = Packed($"status indicator {Si(other)}, packaged into the payment for {kept.Code} on line {kept.Id}, the highest paid of the conditionally packaged services");
            }
        }
    }

    private void Comprehensive(LineContext line, List<LineRequest> comprehensive, List<LineRequest> priced, Dictionary<string, OppsRate?> rows, FrozenDictionary<string, OppsApc>? apcs, Served<OppsRule>? rule)
    {
        // One primary service, by addendum J's rank: 1 first; of equal ranks, the first entered.
        if (rule is null)
        {
            Withhold(priced, rows, apcs, line.Data.Missing(line.Data.OppsRule, line.Day));
            return;
        }

        if (comprehensive.Count > 1 && comprehensive.Any(l => !rule.Data.Ranks.ContainsKey(l.Code)))
        {
            Withhold(priced, rows, apcs, new Reason(ReasonCodes.NotImplementedInRelease, ("what", "choosing the primary comprehensive service when addendum J does not rank every one on the claim")));
            return;
        }

        var primary = comprehensive.OrderBy(l => rule.Data.Ranks.GetValueOrDefault(l.Code)?.Rank ?? 0).First();

        // A complexity adjustment: the primary service with another J1 service or an add-on code that addendum J pairs it with.
        var others = OppsSystem.ClaimOf(line).Where(l => l.Id != primary.Id).Select(l => l.Code);
        if ((primary.Units ?? 1) > 1)
        {
            others = others.Append(primary.Code);
        }

        var promoted = others.Distinct().Select(code => rule.Data.Complexity.GetValueOrDefault((primary.Code, code))?.Apc).OfType<string>().Distinct().ToList();
        if (promoted.Count > 1)
        {
            Withhold(priced, rows, apcs, new Reason(ReasonCodes.NotImplementedInRelease, ("what", "a claim whose services qualify the primary comprehensive service for complexity adjustments to different APCs")));
            return;
        }

        var apc = promoted.Count == 1 ? promoted[0] : rows[primary.Id]!.Apc!;
        Package(line, primary, apc, priced, rows, apcs, promoted.Count == 1 ? $"comprehensive APC {apc}, after a complexity adjustment" : $"comprehensive APC {apc}");
    }

    // One line pays the claim at an APC's rate, once; every other service is packaged into it, apart from the exclusions.
    private void Package(LineContext line, LineRequest payer, string apc, List<LineRequest> priced, Dictionary<string, OppsRate?> rows, FrozenDictionary<string, OppsApc>? apcs, string what)
    {
        if (apcs is null)
        {
            Withhold(priced, rows, apcs, line.Data.Missing(line.Data.OppsApc, line.Day));
            return;
        }

        if (apcs.GetValueOrDefault(apc) is not { Rate: not null } row)
        {
            Withhold(priced, rows, apcs, new Reason(ReasonCodes.NoRateListed, ("source", line.Data.OppsApc.Title), ("code", $"APC {apc}"), ("date", Reason.Day(line.Day))));
            return;
        }

        _results[payer.Id] = new PaidAs(row, new Reason(ReasonCodes.PaidThroughApc, ("apc", what)), OppsSystem.Packaging);
        foreach (var other in priced.Where(l => l != payer && !Excluded(l, rows, apcs)))
        {
            // Preventive services are not packaged, and a service without a copayment may be one.
            _results[other.Id] = rows[other.Id] is { Copayment: 0 }
                ? new Withheld(new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"telling whether a service without a copayment is a preventive service, which {what} does not package")))
                : Packed($"status indicator {rows[other.Id]!.Indicator}, packaged into {what}, paid on line {payer.Id}");
        }
    }

    private void Withhold(List<LineRequest> priced, Dictionary<string, OppsRate?> rows, FrozenDictionary<string, OppsApc>? apcs, Reason reason) =>
        priced.Where(l => !Excluded(l, rows, apcs)).ToList().ForEach(l => _results[l.Id] = new Withheld(reason));

    // Not packaged into a comprehensive APC (addendum J exclusions). A New Technology APC is known only from addendum A.
    private static bool Excluded(LineRequest line, Dictionary<string, OppsRate?> rows, FrozenDictionary<string, OppsApc>? apcs) =>
        rows[line.Id] is not { } row || OppsSystem.Excluded.Contains(row.Indicator) || line.Code == OppsSystem.UnclassifiedDrug
        || (row.Apc is { } apc && apcs?.GetValueOrDefault(apc)?.NewTechnology == true);

    // Composite APCs on each date (10.2.1; 90 FR 53448, section II.A.2.c). Whether one is paid.
    private bool Composites(LineContext line, List<LineRequest> priced, Dictionary<string, OppsRate?> rows, FrozenDictionary<string, OppsApc>? apcs, Served<OppsRule>? rule)
    {
        var assigned = priced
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
                var members = day.Where(l => l.Apcs.All(a => a == without || a == with)).ToList();
                if (members.Sum(l => l.Line.Units ?? 1) <= 1)
                {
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
                    mental.ForEach(l => _results[l.Id] = new Withheld(new Reason(ReasonCodes.NoRateListed, ("source", line.Data.OppsApc.Title), ("code", $"APC {MentalHealthCap}"), ("date", Reason.Day(line.Day)))));
                }
                else if (mental.Sum(l => rows[l.Id]!.Rate!.Value * (l.Units ?? 1)) > cap)
                {
                    paid |= Composite(line, mental, MentalHealth, rows, apcs, "composite APC 8010, mental health services");
                }
            }
        }

        return paid;
    }

    // The highest rate of the members pays the composite; of equal rates, the first entered.
    private bool Composite(LineContext line, List<LineRequest> members, string apc, Dictionary<string, OppsRate?> rows, FrozenDictionary<string, OppsApc> apcs, string what)
    {
        if (apcs.GetValueOrDefault(apc) is not { Rate: not null } row)
        {
            members.ForEach(l => _results[l.Id] = new Withheld(new Reason(ReasonCodes.NoRateListed, ("source", line.Data.OppsApc.Title), ("code", $"APC {apc}"), ("date", Reason.Day(line.Day)))));
            return false;
        }

        var payer = members.OrderByDescending(l => rows[l.Id]!.Rate).First();
        _results[payer.Id] = new PaidAs(row, new Reason(ReasonCodes.PaidThroughApc, ("apc", what)), OppsSystem.Packaging);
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

    // CMS describes some exclusions by kind, which no file lists.
    public override Reason? Unseen => new(ReasonCodes.NeedsClaimInformation, ("what", "which services on the claim are ambulance services, screenings, preventive services, self-administered drugs, cell and gene therapies or therapy on a separate claim, which a comprehensive APC does not package"));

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
        if (!OppsSystem.Prices(line.Line, row) || OppsSystem.Excluded.Contains(row!.Indicator) || line.Line.Code == OppsSystem.UnclassifiedDrug)
        {
            return null;
        }

        var seen = encounter.Select(l => l.Line.Id).ToHashSet();
        var unseen = OppsSystem.ClaimOf(line).Where(l => !seen.Contains(l.Id) && Unpriced(line, l)).Select(l => l.Id).ToList();
        return unseen.Count > 0 ? new Reason(ReasonCodes.LinkedLineUnavailable, ("lines", string.Join(", ", unseen))) : null;
    }

    // A line the OPPS would price, or whose code nothing shows, which has no estimate.
    private static bool Unpriced(LineContext line, LineRequest other) =>
        OppsSystem.RowOf(line, other.Code) is { } row
            ? row.Indicator is not ("A" or "Y" or "Q4")
            : CodeShape.IsLevelOne(other.Code) || line.Data.Codes.On(line.Day)?.Data.Codes.ContainsKey(other.Code) != true;

    // Every service the claim could package, as entered, is taken to be the whole claim.
    public override Reason? Assumes(LineContext line, IReadOnlyList<LineContext> encounter) =>
        OppsSystem.RowOf(line) is { } row && OppsSystem.Prices(line.Line, row) && !OppsSystem.Excluded.Contains(row.Indicator)
            ? new Reason(ReasonCodes.NeedsClaimInformation, ("what", "the other services on the hospital's claim, which can package this one: the estimate takes the claim to be the lines entered"))
            : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            switch (OppsClaim.Of(draft.Line).Outcome(draft.Line.Line.Id))
            {
                case OppsClaim.Kept kept:
                    draft.Label(kept.Label);
                    break;
                case OppsClaim.Denied denied:
                    draft.Change(Rule, "Not paid: on the date of an inpatient-only procedure", Operation.Multiply, new TraceValue("Share paid", 0, new StatedByRule(Rule), ValueFormat.Percent));
                    draft.NotPaid(denied.Reason);
                    break;
                case OppsClaim.Packaged packaged:
                    // A known $0, after the fee schedule amount (PS-08).
                    draft.Change(Rule, "No separate payment: packaged", Operation.Multiply, new TraceValue("Share paid", 0, new StatedByRule(Rule), ValueFormat.Percent));
                    draft.NotPaid(packaged.Label);
                    break;
                case OppsClaim.PaidAs paid:
                    var line = draft.Line;

                    // The APC's indicator, not the line's own, decides what the hospital must supply, such as its wage
                    // index. CMS's payers (J1, J2, V and Q3) are all wage adjusted, so this only guards the rule's order.
                    if (OppsSystem.HospitalOf(line, paid.Apc.Indicator, paid.Apc.Apc) is { Problem: { } problem })
                    {
                        draft.Unavailable(problem);
                        break;
                    }

                    var national = new TraceValue($"National unadjusted rate of APC {paid.Apc.Apc}", paid.Apc.Rate!.Value, line.Data.OppsApc.Source(line.Data.OppsApc.On(line.Day)!, paid.Apc.Row, "rate", line.Day));
                    var title = new TraceFact("APC", $"{paid.Apc.Apc} {paid.Apc.Title}", line.Data.OppsApc.Source(line.Data.OppsApc.On(line.Day)!, paid.Apc.Row, "title", line.Day));
                    var rate = OppsSystem.Adjust(line, draft, national, paid.Apc.Indicator, paid.Apc.Apc, [title]);
                    draft.Replace(paid.Rule, $"Paid once, through APC {paid.Apc.Apc}", rate);
                    draft.Label(paid.Label);
                    break;
                default:
                    break;
            }
        }
    }
}

/// <summary>
/// The multiple procedure discount (chapter 4, 10.5): of the procedures with status indicator T on one date that
/// packaging leaves paid, the highest rate is paid in full and each other at 50 percent. Units count as procedures, as
/// CMS's OPPS Pricer discounts them (CalculateDiscountRate, discounting formulas 2 and 5). Ranked by the national rate,
/// the APC's weight.
/// </summary>
internal sealed class OppsMultipleProcedureRule(int position) : Adjustment
{
    public override string Rule => OppsSystem.MultipleProcedures;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (!Discounted(line))
        {
            return null;
        }

        var key = $"{line.Line.DateOfService:yyyy-MM-dd}|{line.Line.Ccn}";
        return line.Units > 1 || encounter.Any(o => o != line && o.Line.DateOfService == line.Line.DateOfService && o.Line.Ccn == line.Line.Ccn && Discounted(o)) ? key : null;
    }

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) =>
        Link(line, encounter) is not null && line.Data.Policy.Find(OppsSystem.DiscountShare, line.Day) is null
            ? new Reason(ReasonCodes.NoDataForDate, ("source", "OPPS multiple procedure share"), ("date", Reason.Day(line.Day)))
            : null;

    private static bool Discounted(LineContext line) =>
        OppsSystem.RowOf(line) is { Indicator: "T", Rate: not null } && OppsClaim.Of(line).Outcome(line.Line.Id) is null or OppsClaim.Kept;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        var parameter = linked[0].Line.Data.Policy.Find(OppsSystem.DiscountShare, linked[0].Line.Day)!;
        var share = new TraceValue("Share paid for each procedure after the first", parameter.Value, new PolicySource(parameter), ValueFormat.Percent);
        var first = linked.Select((d, i) => (Draft: d, Index: i)).OrderByDescending(x => OppsSystem.RowOf(x.Draft.Line)!.Rate).ThenBy(x => x.Index).First().Draft;
        foreach (var draft in linked)
        {
            var units = draft.Line.Units;
            if (draft != first)
            {
                draft.Change(Rule, "After the multiple procedure discount", Operation.Multiply, share, true);
                draft.Discount = share;
            }
            else if (units > 1)
            {
                // CMS's OPPS Pricer, discounting formula 2: (1 + share x (units - 1)) / units, truncated to 8 places.
                var rate = decimal.Round((1 + (share.Value * (units - 1))) / units, 8, MidpointRounding.ToZero);
                var paid = new TraceValue("Share paid across the units: the first in full, the others at the discount", rate, new StatedByRule(Rule), ValueFormat.Percent);
                draft.Change(Rule, "After the multiple procedure discount", Operation.Multiply, paid, true);
                draft.Discount = paid;
            }
        }
    }
}
