using System.Collections.Frozen;
using System.Globalization;

namespace BreakingB.Engine;

/// <summary>Physician fee schedule (PS-PFS). See docs/payment-systems/physician-fee-schedule.md.</summary>
public sealed class PhysicianSystem : PaymentSystem
{
    internal const string AssistantRule = "physician-fee-schedule.assistant";
    internal const string BilateralRule = "physician-fee-schedule.bilateral";
    internal const string CoSurgeons = "physician-fee-schedule.co-surgeons";
    internal const string ContractorFee = "physician-fee-schedule.contractor-fee";
    internal const string Formula = "physician-fee-schedule.formula";
    internal const string GlobalPackage = "physician-fee-schedule.global-package";
    internal const string GlobalSurgery = "physician-fee-schedule.global-surgery";
    internal const string Hpsa = "physician-fee-schedule.hpsa";
    internal const string ImagingCap = "physician-fee-schedule.imaging-cap";
    internal const string Injection = "physician-fee-schedule.injection";
    internal const string LesserOf = "physician-fee-schedule.lesser-of";
    internal const string Limiting = "physician-fee-schedule.limiting-charge";
    internal const string HospitalPatients = "physician-fee-schedule.hospital-patients";
    internal const string CriticalAccessShare = "physician-fee-schedule.critical-access";
    internal const string Mips = "physician-fee-schedule.mips";
    internal const string Modifiers = "physician-fee-schedule.modifiers";
    internal const string MultipleProcedures = "physician-fee-schedule.multiple-procedures";
    internal const string OlderImaging = "physician-fee-schedule.older-imaging";
    internal const string SameDayReduction = "physician-fee-schedule.same-day-reduction";
    internal const string ParticipationRule = "physician-fee-schedule.participation";
    internal const string Practitioner = "physician-fee-schedule.practitioner";
    internal const string QualifyingRule = "physician-fee-schedule.qualifying";
    internal const string Status = "physician-fee-schedule.status";
    internal const string TherapyAssistant = "physician-fee-schedule.therapy-assistant";
    internal const string TherapyThreshold = "physician-fee-schedule.therapy-threshold";
    internal const string VisitComplexity = "physician-fee-schedule.visit-complexity";

    public const string Facility = "facility";
    public const string NonFacility = "nonFacility";

    internal const string TechnicalComponent = "TC";
    internal const string Right = "RT";
    internal const string Left = "LT";
    private const string AssistantModifier = "AS";
    private const string ShortageModifier = "AQ";

    // HCPCS pricing indicator: "Price established using national RVU's" (HCPCS record layout).
    private const string PricedByRvus = "11";

    // Status codes this fee schedule owns (RVU file layout, attachment A). E and X are other systems' services,
    // J anesthesia's.
    private static readonly FrozenSet<string> Own = new[] { "A", "B", "C", "I", "M", "N", "P", "R", "T" }.ToFrozenSet();

    // Paid from the relative values.
    internal static readonly FrozenSet<string> Priced = new[] { "A", "R", "T" }.ToFrozenSet();

    // Paid as part of another service.
    internal const string PartOfVisit = "P";

    private static readonly FrozenSet<string> Bundled = new[] { "B", "P" }.ToFrozenSet();

    // Physical and occupational therapy furnished in whole or in part by an assistant (Claims Processing Manual, chapter 5, 20.1).
    private static readonly FrozenSet<string> TherapyAssistants = new[] { "CO", "CQ" }.ToFrozenSet();

    // Plans of care for therapy (chapter 5, 20.1); they change no amount.
    private static readonly FrozenSet<string> TherapyPlans = new[] { "GN", "GO", "GP" }.ToFrozenSet();

    private static readonly FrozenSet<string> KnownModifiers =
        new[] { AssistantModifier, Left, PreventiveServices.BecameDiagnostic, Right, ShortageModifier, TechnicalComponent }.Concat(TherapyAssistants).Concat(TherapyPlans).ToFrozenSet();

    // Practitioners whose claims are always assigned (chapter 12, 110.4, 120.3, 130.1, 150, 170.1, 240 and 250).
    private static readonly FrozenSet<ProviderType> AlwaysAssigned = Enum.GetValues<ProviderType>().Where(t => t != ProviderType.Physician).ToFrozenSet();

    public override string Id => "physician-fee-schedule";

    public override bool ReadsLevelOneModifiers => true;

    // A ZIP code is optional: without one, the amount is national.
    public override IReadOnlyList<string> BaseDatasets { get; } = ["hcpcs", "physician-fee-schedule", "zip-locality"];

    protected override IReadOnlyList<string> OtherDatasets { get; } = ["contractor-fees-first-coast", "hpsa-mental-health", "hpsa-primary-care"];

    public override IReadOnlyList<Adjustment> Adjustments { get; } =
    [
        new GlobalPackageRule(0),
        new InjectionRule(1),
        new OlderImagingRule(2),
        new BilateralRule(3),

        // Multiple surgeries are ranked by their fee schedule amounts (chapter 12, 40.6.C.10), so before the shares of
        // split care and of two surgeons, which each surgeon is paid of that amount (40.4, 40.8.C).
        new MultipleProcedureRule(4),
        new VisitComplexityRule(5),
        new GlobalShareRule(6),
        new CoSurgeryRule(7),
        new ImagingCapRule(8),
        new AssistantRule(9),
        new PractitionerRule(10),
        new ParticipationRule(11),
        // Both sides of a bilateral procedure pay the lesser of their total charge and its amount, except under
        // indicator 3, which pays each side on its own (RVU file layout, bilateral surgery indicator).
        new ChargeCap(LesserOf, 12, otherSide: (line, encounter) => RateOf(line)?.Bilateral is "0" or "1" or "2" ? PhysicianLines.OtherSide(line, encounter) : null),
        new TherapyThresholdRule(13),
    ];

    /// <summary>The release and the row that price the line, or why there is none.</summary>
    internal static (Served<PhysicianRelease>? Release, PhysicianRate? Rate, string Modifier, Reason? Problem) Find(LineContext line)
    {
        if (line.Data.Physician.On(line.Day) is not { } release)
        {
            return (null, null, string.Empty, line.Data.Missing(line.Data.Physician, line.Day));
        }

        // A modifier that has a row of its own picks it, such as the technical component.
        var code = line.Line.Code;
        var picking = line.Line.Modifiers.Distinct().Where(m => release.Data.Find(code, m) is not null).ToList();
        if (picking.Count > 1)
        {
            return (release, null, string.Empty, new Reason(
                ReasonCodes.InputInvalid, ("input", "The set of modifiers"), ("problem", $"enter only one of {string.Join(", ", picking)}"), ("field", "modifiers")));
        }

        if (picking is [var modifier])
        {
            return (release, release.Data.Find(code, modifier), modifier, null);
        }

        if (line.Line.Modifiers.Contains(TechnicalComponent) || release.Data.Find(code) is null)
        {
            return (release, null, string.Empty, new Reason(ReasonCodes.ModifiersNotPublished, ("code", code), ("modifiers", string.Join(" ", line.Line.Modifiers.DefaultIfEmpty("no modifier"))), ("field", "modifiers")));
        }

        var component = line.Component switch
        {
            ServiceComponent.Technical => TechnicalComponent,
            ServiceComponent.Professional => release.Data.Professional(code),
            _ => string.Empty,
        };

        // Without the professional component's row, which a release loaded without its Level I rows leaves out, the whole
        // service's amount would be too much.
        return component is null && line.Data.WithoutLevelOne.Contains(release.Release)
            ? (release, null, string.Empty, new Reason(ReasonCodes.LevelOneRowsFiltered))
            : component is { Length: > 0 } && release.Data.Find(code, component) is { } row ? (release, row, component, null)
            : (release, release.Data.Find(code), string.Empty, null);
    }

    /// <summary>
    /// At a hospital outpatient department, a service the OPPS leaves to this fee schedule (status indicator A), such as therapy
    /// or a screening mammogram, is the hospital's to bill (chapter 4, 10.1 and 10.1.1), and what was entered about the
    /// clinician changes nothing the hospital is paid. Where Medicare pays the hospital or the ASC for a test with both
    /// components, billing it whole is not allowed: the facility bills the technical component, here or under its own payment
    /// system, and the clinician the professional one (chapter 13, 20.2.1; chapter 14, 60.2; chapter 18, 20.3).
    /// </summary>
    public override IReadOnlyList<LineContext> Parts(LineContext line)
    {
        var hospital = line.Line.Setting == OppsSystem.Setting;
        if (!hospital && !CriticalAccess.At(line) && !AscSystem.PaidToCenter(line))
        {
            return [line];
        }

        var (_, rate, modifier, _) = Find(line);
        var both = rate?.Pctc == "1" && modifier.Length == 0;
        var clinician = both ? line with { Component = ServiceComponent.Professional } : line;
        if (!hospital || !(OppsSystem.RowOf(line) is { Indicator: "A" } || OppsSystem.PaidByPhysicianSchedule(line, line.Line)) || OppsSystem.Pays(line) || modifier is not ("" or TechnicalComponent) || rate?.Pctc is "2" or "6" or "8")
        {
            return [clinician];
        }

        var own = line with
        {
            ForHospital = true,
            Component = both ? ServiceComponent.Technical : ServiceComponent.AsEntered,
            Line = line.Line with { MipsPercent = null, Participation = null, ProviderType = null, Qualifying = null },
        };
        return both ? [own, clinician] : [own];
    }

    /// <summary>
    /// Whether a modifier picks a laboratory physician's interpretation, PC/TC indicator 6, with a status this schedule
    /// owns: the physician fee schedule pays it, while the code's global row is excluded because the clinical laboratory
    /// fee schedule pays the test itself (RVU file layout, PC/TC indicator 6).
    /// </summary>
    internal static bool PaysInterpretation(LineContext line) =>
        line.Data.Physician.On(line.Day) is { } release
        && line.Line.Modifiers.Any(m => release.Data.Find(line.Line.Code, m) is { Pctc: "6" } row && Own.Contains(row.Status));

    /// <summary>
    /// Whether the line's modifier names the professional component of a test, or the interpretation of a laboratory test (PC/TC
    /// indicator 6): the clinician's to bill, never the facility's (chapter 13, 20.1 and 20.2.1).
    /// </summary>
    internal static bool ReadsOnly(LineRequest line, Snapshot data, DateOnly day) =>
        line.Modifiers.Count > 0 && data.Physician.On(day) is { } release && line.Modifiers.Any(m => m == release.Data.Professional(line.Code) || release.Data.Find(line.Code, m) is { Pctc: "6" });

    /// <summary>Why a rate for a test that the facility and the clinician each bill a part of is refused: whose part it is comes from the modifier.</summary>
    internal static Reason PartUnknown(LineContext line) =>
        new(ReasonCodes.RatePartUnknown, ("facility", line.Line.Setting == AscSystem.Setting ? "surgery center" : "hospital"), ("field", "modifiers"));

    /// <summary>Whether the code is a supply that Medicare pays for as part of a visit when a physician uses it there (status P).</summary>
    internal static bool IsPartOfVisit(LineContext line) => line.Data.Physician.On(line.Day)?.Data.Find(line.Line.Code) is { Status: PartOfVisit };

    /// <summary>The row a line is priced from, when it has one with a payment status.</summary>
    internal static PhysicianRate? RateOf(LineContext line) => Find(line).Rate;

    /// <summary>The clinician, except for what the hospital bills (<see cref="Parts"/>).</summary>
    public override Payee? PayeeOf(LineContext line) => base.PayeeOf(line) is null ? null : line.ForHospital ? Payee.Facility : Payee.Clinician;

    // Every line on a hospital's claim is tested with the claim's other lines (IOCE specification, 4.1). A critical access
    // hospital's claim, type of bill 85x, is held to the hospital unit limits (NCCI policy manual, chapter 1, V).
    public override EditSetting? EditSettingOf(LineContext line) => line.ForHospital || CriticalAccess.At(line) ? Engine.EditSetting.OutpatientHospital : EditSetting;

    // A hospital takes assignment; participation is the clinician's.
    public override bool AssignmentRequired(LineContext line) => line.ForHospital || CriticalAccess.At(line);

    /// <summary>
    /// Whether the line is an item the patient got at a hospital or surgery center, which Medicare pays that facility for,
    /// on its own or packaged, and nobody else, though this schedule lists it for an office (42 CFR 410.42(a), critical
    /// access hospitals included; 416.164(a) and (b)).
    /// </summary>
    private static bool IsFacilitysItem(LineContext line) =>
        (line.Line.Setting == OppsSystem.Setting || CriticalAccess.At(line) || AscSystem.PaidToCenter(line)) && OppsSystem.IsItem(line);

    public override bool Applies(LineContext line)
    {
        if (IsFacilitysItem(line))
        {
            return false;
        }

        var code = line.Line.Code;
        return PaysInterpretation(line) || (line.Data.Physician.On(line.Day) is { } release ? Owns(release) : line.Code?.Pricing == PricedByRvus || line.Data.Physician.Releases.Any(Owns));

        // Status P is a supply that is part of a visit, or else "paid under the other payment provision" (RVU file layout,
        // attachment A): where the equipment fee schedule lists it, that is the one.
        bool Owns(Served<PhysicianRelease> r) => r.Data.Find(code) is { } global ? Own.Contains(global.Status) && !(global.Status == PartOfVisit && EquipmentSystem.Covers(line)) : r.Data.Codes.Contains(code) && line.Code?.Pricing == PricedByRvus;
    }

    public override Reason? NoData(LineContext line) =>
        line.Code?.Pricing == PricedByRvus && line.Data.Physician.On(line.Day) is null ? line.Data.Missing(line.Data.Physician, line.Day) : null;

    public override IReadOnlyList<string?> Settings(LineContext line)
    {
        // The hospital has one rate, which no setting of the clinician's excludes.
        if (line.ForHospital)
        {
            return [null];
        }

        if (SettingOf(line) is { } entered)
        {
            return [entered];
        }

        // Both, even where they are the same, so that every priced line of an encounter has an estimate in each; for the
        // contractor's fees, where it lists an amount for a facility apart.
        return (RateOf(line) is { } rate && Priced.Contains(rate.Status)) || ContractorFacilityFee(line) ? [NonFacility, Facility] : [null];
    }

    // Whether the settings have different rates.
    private static bool SettingsDiffer(LineContext line) =>
        (RateOf(line) is { } rate && Priced.Contains(rate.Status) && (rate.PeFacility != rate.PeNonfacility || rate.Opps.PeFacility != rate.Opps.PeNonfacility))
        || ContractorSettingsDiffer(line);

    // The contractor lists an amount for a facility apart, so each setting has an estimate of its own.
    private static bool ContractorFacilityFee(LineContext line) => Contractor(line, Facility).Fee is { Facility: true };

    // The facility amount differs from the one for other settings, or the contractor lists none for them.
    private static bool ContractorSettingsDiffer(LineContext line) =>
        Contractor(line, Facility) is { Release: { } release, Fee: { Facility: true } fee, Place: { } place }
        && release.Data.Find(place, line.Line.Code, Find(line).Modifier, false)?.Par != fee.Par;

    // Two factors only where the loaded release publishes one for qualifying participants: from 2026 (ADJ-10). A hospital is
    // no such participant, so it is paid at the other (42 U.S.C. 1395w-4(d)(1)(A)).
    public override IReadOnlyList<bool?> Qualifying(LineContext line) =>
        line.ForHospital || Find(line) is not { Release: { } release, Rate: { } rate } || !Priced.Contains(rate.Status) || !release.Data.HasQualifying ? [null]
        : line.Line.Qualifying is { } entered ? [entered]
        : [false, true];

    public override TraceValue? FindRate(LineContext line, Draft draft)
    {
        var (release, rate, _, problem) = Find(line);
        if (problem is not null)
        {
            draft.Unavailable(problem);
            return null;
        }

        var served = release!;
        var row = rate!;
        if (NotPriced(line) is { } why)
        {
            draft.Unavailable(why);
            return null;
        }

        var status = new TraceFact("Payment status", row.Status, Source(line, served, row.Row, "status"));
        if (NeverPaid(row))
        {
            draft.Trace.Add(Status, "Estimated Medicare payment", Operation.Take, [new TraceValue("Under this payment status", 0, Source(line, served, row.Row, "status"))], facts: [status]);
            var meaning = StatusMeaning(row.Status);
            draft.NotPaid(new Reason(Bundled.Contains(row.Status) ? ReasonCodes.NoSeparatePayment : ReasonCodes.MedicareDoesNotPay, ("status", meaning)));
            draft.Reference(new ReferenceAmount(new Reason(ReasonCodes.ReferenceNonePublished), row.Status, null, false, Source(line, served, row.Row, "status")));
            return null;
        }

        if (HospitalPatient(line, draft.Setting) is { } patient)
        {
            if (patient.Unpaid)
            {
                var component = Source(line, served, row.Row, "pctc");
                draft.Trace.Add(HospitalPatients, "Estimated Medicare payment", Operation.Take, [new TraceValue("Under this PC/TC indicator", 0, component)], facts: [status, new TraceFact("PC/TC indicator", row.Pctc, component)]);
                draft.NotPaid(new Reason(ReasonCodes.MedicareDoesNotPay, ("status", patient.Why)));
                return null;
            }

            draft.Label(new Reason(ReasonCodes.HospitalPatient, ("whose", line.Line.Setting == AscSystem.Setting ? "a surgery center's" : "a hospital's"), ("what", patient.Why)));
        }

        if (row.ContractorPriced)
        {
            if (row.Status == "R")
            {
                draft.Label(new Reason(ReasonCodes.RestrictedCoverage));
            }

            return ContractorRate(line, draft, status);
        }

        if (Locate(line) is { Missing: { } missing })
        {
            draft.Unavailable(missing);
            return null;
        }

        var factor = ConversionFactor(line, draft, served, row);
        if (factor is null)
        {
            draft.Unavailable(new Reason(ReasonCodes.NoDataForDate, ("source", "Conversion factor for qualifying Alternative Payment Model participants"), ("date", Reason.Day(line.Day))));
            return null;
        }

        if (row.Status == "R")
        {
            draft.Label(new Reason(ReasonCodes.RestrictedCoverage));
        }

        if (draft.Setting == Facility ? row.FacilityNa : draft.Setting == NonFacility && row.NonfacilityNa)
        {
            draft.Label(new Reason(ReasonCodes.SettingRarelyPerformed));
        }

        if (line.Line.Qualifying is null && draft.Qualifying is { } qualifying)
        {
            draft.Label(new Reason(qualifying ? ReasonCodes.QpEstimate : ReasonCodes.NotQpEstimate, ("factor", factor.Value.ToString(CultureInfo.InvariantCulture))));
        }

        Labels(line, draft);
        draft.RateSource = line.Data.Physician.Rate(served, line.Day);
        var (work, practice, malpractice) = (Rvu(line, served, row, "Work RVU", row.Work, "work"), PracticeRvu(line, draft, served, row), Rvu(line, served, row, "Malpractice RVU", row.Malpractice, "malpractice"));
        return Amount(line, draft, work, practice, malpractice, factor, "Amount for one unit", [status]);
    }

    /// <summary>
    /// What Medicare does not pay a practitioner for a hospital's patient, and whether the line is known to be such a
    /// service; null when nothing (RVU file layout, PC/TC indicators; Claims Processing Manual, chapter 13, 20.2.1). In a
    /// facility that may be a hospital, the estimate stays and says so.
    /// </summary>
    internal static (bool Unpaid, string Why)? HospitalPatient(LineContext line, string? setting)
    {
        var (_, rate, modifier, _) = Find(line);

        // The amount of a code for the whole test, which has other codes for its parts, is too much for either side.
        if (rate?.Pctc == "4" && (line.ForHospital || AscSystem.PaidToCenter(line)))
        {
            return (false, line.ForHospital
                ? "Medicare pays the hospital only the technical component, which has a code of its own, and this amount includes the professional one"
                : "Medicare pays a practitioner only the professional component, which has a code of its own, and this amount includes the technical one");
        }

        // An interpretation of an abnormal smear is paid for a hospital's inpatients alone.
        var outpatient = line.Line.Setting == OppsSystem.Setting || CriticalAccess.At(line);
        if (rate?.Pctc == "8")
        {
            return outpatient || setting == NonFacility || line.Line.Setting == AscSystem.Setting
                ? (true, "a physician's interpretation paid only for an abnormal smear of a hospital inpatient (PC/TC indicator 8)")
                : (false, "Medicare pays this interpretation only when a physician reads an inpatient's abnormal smear");
        }

        // Chapter 14, 60.2: denied when anyone but the ASC bills it for a service on the ASC's lists.
        if (line.Line.Setting == AscSystem.Setting)
        {
            return AscSystem.PaidToCenter(line) && (modifier == TechnicalComponent || (rate?.Pctc == "3" && modifier.Length == 0))
                ? (true, "the technical component at a surgery center, which Medicare pays the center for")
                : null;
        }

        if (setting != Facility)
        {
            return null;
        }

        // Where the OPPS leaves a service to this fee schedule (status indicator A), the hospital is paid its amount.
        var hospitals = outpatient && OppsSystem.RowOf(line) is { Indicator: not "A" } && !OppsSystem.PaidByPhysicianSchedule(line, line.Line);
        return (rate?.Pctc, modifier) switch
        {
            ("3", _) or (_, TechnicalComponent) => hospitals
                ? (true, "the technical component for a hospital's patient, which Medicare pays the hospital for")
                : (false, "Medicare pays the hospital, not a practitioner, for the technical component"),
            ("5", _) => hospitals
                ? (true, "a service incident to a physician's for a hospital's patient, which Medicare pays the hospital for (PC/TC indicator 5)")
                : (false, "Medicare pays the hospital, not a practitioner, for a service incident to a physician's"),
            ("7", _) => (false, "Medicare pays the hospital, not a therapist in independent practice, for this service"),
            ("1", "") or ("4", _) => (false, "Medicare pays a practitioner only the professional component, and this amount includes the technical one"),
            _ => null,
        };
    }

    // What every priced line says about its modifiers and practitioner.
    private static void Labels(LineContext line, Draft draft)
    {
        foreach (var changed in PaymentModifierRoles.ChangedByAdmin(line))
        {
            draft.Label(new Reason(ReasonCodes.ModifierChangedByAdmin, ("modifier", changed)));
        }

        // Unusual services are priced at the fee schedule amount without the documentation (chapter 12, 40.4.A).
        if (PaymentModifierRoles.On(line, PaymentModifierRoles.UnusualServices) is { } unusual)
        {
            draft.Label(new Reason(ReasonCodes.UnusualServices, ("modifier", unusual)));
        }

        if (MultipleProcedureRule.OwnSession(line) is { } session)
        {
            draft.Label(new Reason(ReasonCodes.SeparateImagingSession, ("modifier", session)));
        }

        if (line.Line.ProviderType is null && !line.ForHospital && !line.Line.Modifiers.Contains(AssistantModifier) && CriticalAccess.Practitioner(line) is null)
        {
            draft.Label(new Reason(ReasonCodes.DefaultPractitioner, ("field", "providerType")));
        }
    }

    /// <summary>
    /// The contractor's amount for a participating provider, for a code whose status leaves the price to it (PS-03,
    /// PS-09). The rules across lines then apply to it as to any fee schedule amount, except those that need the
    /// relative values it has none of (docs/payment-systems/contractor-fees.md).
    /// </summary>
    private static TraceValue? ContractorRate(LineContext line, Draft draft, TraceFact status)
    {
        var (release, fee, _, facts, problem) = Contractor(line, draft.Setting);
        if (problem is not null)
        {
            draft.Unavailable(problem);
            return null;
        }

        Labels(line, draft);
        if (fee!.CappedAtOpps)
        {
            draft.Label(new Reason(ReasonCodes.ContractorOppsCap));
        }

        var dataset = line.Data.ContractorFees;
        draft.Geography = Geography.Local;
        draft.RateSource = dataset.Rate(release!, line.Day, RateOrigin.ContractorDataset);
        var amount = new TraceValue(fee.Facility ? "Contractor's amount in a facility" : "Contractor's amount", fee.Par, dataset.Source(release!, fee.Row, "par", line.Day));
        return draft.Trace.Add(ContractorFee, "Amount for one unit", Operation.Take, [amount], facts: [status, .. facts]);
    }

    /// <summary>
    /// For a line the contractor prices, its fee for the place and setting, or why there is none: no ZIP code, a place no
    /// loaded release covers on the day, or a service the contractor lists no fee for, which it prices from the claim.
    /// </summary>
    internal static (Served<ContractorFees>? Release, ContractorFee? Fee, Place? Place, IReadOnlyList<TraceFact> Facts, Reason? Problem) Contractor(LineContext line, string? setting)
    {
        if (line.Line.Zip is not { } zip)
        {
            return (null, null, null, [], new Reason(ReasonCodes.ContractorPriced));
        }

        var (place, facts, missing) = PlaceOf(line, zip);
        if (missing is not null)
        {
            return (null, null, null, [], missing);
        }

        var dataset = line.Data.ContractorFees;
        if (dataset.AllOn(line.Day).FirstOrDefault(r => r.Data.Covers(place!)) is not { } release)
        {
            // Fees for the place on other dates only: the day has none loaded.
            return (null, null, place, facts, dataset.Releases.Any(r => r.Data.Covers(place!)) ? line.Data.Missing(dataset, line.Day) : new Reason(ReasonCodes.ContractorPriced));
        }

        // The contractor's files are used only while an Admin accepts its terms (CPT-12, ADR 0050).
        if (!line.Data.AcceptedTerms.Contains(dataset.Id))
        {
            return (null, null, place, facts, new Reason(ReasonCodes.SourceAuthorizationMissing));
        }

        var (code, modifier) = (line.Line.Code, Find(line).Modifier);
        if (release.Data.Find(place!, code, modifier, setting == Facility) is { } fee)
        {
            return (release, fee, place, facts, null);
        }

        // A release loaded without its Level I rows says nothing about a Level I code (CPT-09).
        var filtered = line.Data.WithoutLevelOne.Contains(release.Release) && (CodeShape.IsLevelOne(code) || CodeShape.IsLevelOneModifier(modifier));
        return (release, null, place, facts, filtered ? new Reason(ReasonCodes.LevelOneRowsFiltered) : new Reason(ReasonCodes.IndividualConsideration));
    }

    public override void Calculate(LineContext line, Draft draft, TraceValue rate) =>
        draft.Found(line.Units == 1 ? draft.Trace.Add(Formula, "Fee schedule amount", Operation.Take, [rate]) : draft.Trace.Add(Formula, "Fee schedule amount", Operation.Multiply, [rate, line.UnitsValue], true));

    public override void Check(LineContext line, Draft draft)
    {
        // Which part of a test the amount is for, whether its rate is found or supplied.
        if (line.Component != ServiceComponent.AsEntered && Find(line) is { Modifier.Length: > 0, Rate: { } row } && !NeverPaid(row))
        {
            draft.Label(new Reason(line.Component == ServiceComponent.Technical ? ReasonCodes.TechnicalComponentOnly : ReasonCodes.ProfessionalComponentOnly,
                ("facility", line.Line.Setting == AscSystem.Setting ? "surgery center" : "hospital")));
        }

        if (CriticalAccess.IsTelehealth(line))
        {
            draft.Label(new Reason(ReasonCodes.CriticalAccessTelehealth));
        }

        // Of the modifiers for a separate service, only the CPT one is in CMS's instruction on imaging sessions.
        CheckModifiers(Modifiers, line, draft, line.Line.Modifiers.Where(m => !KnownModifiers.Contains(m) && !OlderImagingRule.Reads(line, m) && !VisitComplexityRule.Is(m) && !NamesDepartment(line, m) && !CriticalAccess.Reads(line, m) && !CodeShape.IsLevelOneModifier(m) && Find(line).Modifier != m && !(OnlyForEdits(line, m) && RateOf(line)?.MultipleProcedure != "4")));

        PreventiveServices.Check(draft, CostShare(line));
    }

    // A surgical procedure has a global period of days (RVU file layout, global surgery).
    public override CostShare CostShare(LineContext line) =>
        PreventiveServices.CostShare(line, base.CostShare(line), RateOf(line)?.GlobalDays is "000" or "010" or "090");

    // The therapy assistant's 15 percent "is taken last ... right before sequestration" (chapter 5, 20.1).
    public override IEnumerable<PaymentFactor> PaymentFactors(Draft draft)
    {
        var line = draft.Line;
        if (CriticalAccess.Factor(line, CriticalAccessShare) is { } optional)
        {
            yield return optional;
        }

        if (MipsFactor(draft, Mips) is { } mips)
        {
            yield return mips;
        }

        if (line.Line.Modifiers.FirstOrDefault(TherapyAssistants.Contains) is { } assistant && line.Data.Policy.Find("pfs-therapy-assistant", line.Day) is { } share)
        {
            yield return new PaymentFactor(TherapyAssistant, "Payment for a therapy assistant's service", new TraceValue($"Share with modifier {assistant}", share.Value, new PolicySource(share), ValueFormat.Percent));
        }
    }

    /// <summary>
    /// The entered MIPS payment adjustment, applied to the Medicare paid amount (CMS, 2019). A qualifying APM participant
    /// is not a MIPS eligible clinician, so none applies (42 CFR 414.1310(b)(1)(i) and (d)).
    /// </summary>
    internal static PaymentFactor? MipsFactor(Draft draft, string rule)
    {
        if (draft.Line.Line.MipsPercent is not { } percent || percent == 0)
        {
            return null;
        }

        if (draft.Qualifying == true)
        {
            draft.Label(new Reason(ReasonCodes.MipsNotApplied, ("percent", percent.ToString("0.##", CultureInfo.InvariantCulture))));
            return null;
        }

        draft.Label(new Reason(ReasonCodes.MipsEntered, ("percent", percent.ToString("0.##", CultureInfo.InvariantCulture))));
        return new PaymentFactor(rule, "Payment after the Merit-based Incentive Payment System adjustment", new TraceValue("Merit-based Incentive Payment System adjustment", 1 + (percent / 100), new EntrySource("mipsPercent"), ValueFormat.Percent));
    }

    public override IEnumerable<BonusRule> Bonuses(Draft draft)
    {
        var line = draft.Line;
        if (line.ForHospital || draft.PaysNothing is not null || draft.Fee is null || PractitionerRule.Of(line) != ProviderType.Physician || Find(line) is not { Rate: { } rate } found)
        {
            yield break;
        }

        // Professional services earn it, by the PC/TC indicator (chapter 12, 90.4.5): a global service only for its
        // professional component, which the claim does not show apart.
        if (found.Modifier == TechnicalComponent || rate.Pctc is "3" or "5" or "7" or "9")
        {
            yield break;
        }

        var professional = found.Modifier.Length > 0 || rate.Pctc is "0" or "2" or "6" or "8";

        yield return Shortage(line, professional);
    }

    /// <summary>Whether Medicare pays nothing of its own under this payment status, whatever else is known.</summary>
    private static bool NeverPaid(PhysicianRate rate) => Bundled.Contains(rate.Status) || rate.Status is "I" or "M" or "N";

    public override IEnumerable<InputNeed> Inputs(LineContext line)
    {
        // Nothing about the place or the clinician changes a payment that is never made.
        if (RateOf(line) is { } unpaid && NeverPaid(unpaid))
        {
            yield break;
        }

        yield return RateOf(line)?.ContractorPriced == true
            ? new InputNeed("zip", false, "The Medicare contractor for the place where the service was provided sets the amount. Without a ZIP code there is none.", []) { Rule = ContractorFee }
            : new InputNeed("zip", false, "The amount depends on the locality where the service was provided. Without a ZIP code it is national.", []) { Rule = Formula };

        // The indicators that make a modifier change the amount (ENG-06; RVU file layout).
        if (Find(line) is { Release: { } release, Rate: { } rate } && line.Line.Modifiers.Count == 0)
        {
            // Under 0 and 2 the amount is the same for one side or both, so a side changes nothing.
            if (rate.Bilateral is "1" or "3")
            {
                var pays = rate.Bilateral == "1" ? "Medicare pays 150 percent of the amount for the two." : "Medicare pays each side in full.";
                // Surgery on both sides is one line of 1 unit with the bilateral modifier, and a diagnostic procedure may be
                // (NCCI Policy Manual, 2027, chapter I, section V; Claims Processing Manual, chapter 12, 40.7.B). An RT and an LT
                // line are 2 units, which a limit of one a day denies, both of them.
                var both = line.Data.PaymentModifiers.TryGetValue(PaymentModifierRoles.Bilateral, out var confirmed) ? confirmed.Order(StringComparer.Ordinal).FirstOrDefault() : null;
                var one = line.Data.PractitionerUnitLimits.On(line.Day)?.Data.Find(line.Line.Code) is { PerDay: true, Units: < 2 };
                yield return new InputNeed(
                    "modifiers",
                    false,
                    (both, one) switch
                    {
                        ({ } modifier, _) => $"If it was done on both sides, enter one line of 1 unit with modifier {modifier}. {pays}",
                        (null, true) => $"If it was done on both sides, Medicare takes one line of 1 unit with the modifier for both sides. {pays}",
                        _ => $"If it was done on both sides, enter one line with RT and one with LT. {pays}",
                    },
                    both is null ? [Left, Right] : [both, Left, Right])
                {
                    Rule = BilateralRule,
                    Indicator = new TraceFact("Bilateral indicator", rate.Bilateral, Source(line, release, rate.Row, "bilateral")),
                };
            }

            if (rate.Pctc is "1" or "6" && line.Component == ServiceComponent.AsEntered && release.Data.Find(line.Line.Code, TechnicalComponent) is not null)
            {
                yield return new InputNeed("modifiers", false, "The technical component alone has its own amount.", [TechnicalComponent])
                {
                    Rule = Formula,
                    Indicator = new TraceFact("PC/TC indicator", rate.Pctc, Source(line, release, rate.Row, "pctc")),
                };
            }
        }
        if (line.Line.Setting is null && SettingsDiffer(line))
        {
            // Where CMS's ASC lists or OPPS addendum B have the code, an ambulatory surgical center (place of service 24) or a
            // hospital outpatient department is a setting of its own, which takes the facility rate.
            var asc = AscSystem.Lists(line);
            var hospital = OppsSystem.RowOf(line) is { Indicator: not ("A" or "Y") };
            var why = (asc, hospital) switch
            {
                (true, true) => "Facilities and offices have different rates. An ambulatory surgical center or a hospital outpatient department takes the facility rate, and is paid an amount of its own besides.",
                (true, false) => "Facilities and offices have different rates. An ambulatory surgical center takes the facility rate, and is paid an amount of its own besides.",
                (false, true) => "Facilities and offices have different rates. A hospital outpatient department takes the facility rate, and is paid an amount of its own besides.",
                _ => "Facilities and offices have different rates.",
            };
            string[] options = [Facility, NonFacility, .. asc ? [AscSystem.Setting] : Array.Empty<string>(), .. hospital ? [OppsSystem.Setting] : Array.Empty<string>(), CriticalAccess.Setting];
            yield return new InputNeed("setting", false, why, options) { Rule = RateOf(line)?.ContractorPriced == true ? ContractorFee : Formula };
        }

        if (line.Line.Qualifying is null && Qualifying(line).Count > 1)
        {
            yield return new InputNeed("qpStatus", false, "Qualifying Alternative Payment Model participants have a different conversion factor.", ["qp", "notQp"]) { Rule = QualifyingRule };
        }

        if (line.ForHospital)
        {
            yield break;
        }

        yield return new InputNeed("providerType", false, "Other practitioners are paid a share of the physician amount.", [.. Enum.GetValues<ProviderType>().Select(ProviderName)]) { Rule = Practitioner };
        yield return new InputNeed("participation", false, "A provider who does not participate is paid less, and can charge up to the limiting charge.", ["participating", "nonParticipating", "nonAssigned"]) { Rule = ParticipationRule };
    }

    // The hospital has one rate, so one given for any setting fits.
    public override Reason? Refuses(SuppliedRate rate, LineContext line) =>
        base.Refuses(line.ForHospital ? rate with { Setting = null } : rate, line) ?? (Applies(line) ? null : new Reason(ReasonCodes.RateMismatch, ("what", "payment system")));

    /// <summary>
    /// The rate's setting as entered: a clinician's at an ambulatory surgical center (place of service 24) or a hospital
    /// outpatient department is the facility rate. The hospital's own is the non-facility rate, which contractors pay "on
    /// institutional claims for services performed in the provider's facility" (chapter 5, 10).
    /// </summary>
    public override string? EnteredSetting(LineContext line) => line.ForHospital ? null : SettingOf(line);

    internal static string? SettingOf(LineContext line) => line.ForHospital ? NonFacility : line.Line.Setting is AscSystem.Setting or CriticalAccess.Setting or OppsSystem.Setting ? Facility : line.Line.Setting;

    /// <summary>How the API names a practitioner type.</summary>
    public static string ProviderName(ProviderType type) => JsonNamingPolicyLike(type.ToString());

    internal static RowSource Source(LineContext line, Served<PhysicianRelease> release, FileRow row, string field) => line.Data.Physician.Source(release, row, field, line.Day);

    /// <summary>The three indices of the place the service was provided, and the facts that name it; national ones without a ZIP code.</summary>
    internal static (TraceValue Work, TraceValue Practice, TraceValue Malpractice, IReadOnlyList<TraceFact> Facts, Reason? Missing) Locate(LineContext line)
    {
        var national = new StatedByRule(Formula);
        if (line.Line.Zip is not { } zip)
        {
            return (new("Work GPCI", 1, national, ValueFormat.Number), new("Practice expense GPCI", 1, national, ValueFormat.Number), new("Malpractice GPCI", 1, national, ValueFormat.Number), [], null);
        }

        var none = (new TraceValue("Work GPCI", 0, national), new TraceValue("Practice expense GPCI", 0, national), new TraceValue("Malpractice GPCI", 0, national), Array.Empty<TraceFact>());
        var (place, facts, missing) = PlaceOf(line, zip);
        if (missing is not null)
        {
            return (none.Item1, none.Item2, none.Item3, none.Item4, missing);
        }

        var release = line.Data.Physician.On(line.Day)!;
        if (release.Data.Indices(place!) is not { } gpci)
        {
            return (none.Item1, none.Item2, none.Item3, none.Item4, new Reason(ReasonCodes.LocationNotPublished, ("location", $"contractor {place!.Contractor}, locality {place.Locality}")));
        }

        return (
            new("Work GPCI", gpci.Work, Source(line, release, gpci.Row, "work"), ValueFormat.Number),
            new("Practice expense GPCI", gpci.PracticeExpense, Source(line, release, gpci.Row, "practice_expense"), ValueFormat.Number),
            new("Malpractice GPCI", gpci.Malpractice, Source(line, release, gpci.Row, "malpractice"), ValueFormat.Number),
            facts,
            null);
    }

    /// <summary>The fee schedule area of a ZIP code, which needs the last four digits where the code spans two.</summary>
    internal static (Place? Place, IReadOnlyList<TraceFact> Facts, Reason? Missing) PlaceOf(LineContext line, string zip)
    {
        if (line.Data.Places.On(line.Day) is not { } places)
        {
            return (null, [], line.Data.Missing(line.Data.Places, line.Day));
        }

        var (five, plusFour) = (zip[..5], zip.Length == 9 ? zip[5..] : null);
        var (outcome, place, row) = places.Data.Find(five, plusFour);
        Reason? missing = outcome switch
        {
            PlaceOutcome.NeedsPlusFour => new Reason(ReasonCodes.ZipNeedsPlusFour, ("zip", five), ("field", "zip")),
            PlaceOutcome.UnknownPlusFour => new Reason(ReasonCodes.ZipPlusFourUnknown, ("zip", five), ("plusFour", plusFour ?? string.Empty), ("field", "zip")),
            PlaceOutcome.Unknown => new Reason(ReasonCodes.ZipUnknown, ("zip", five), ("date", Reason.Day(line.Day)), ("field", "zip")),
            _ => null,
        };
        if (missing is not null)
        {
            return (null, [], missing);
        }

        // The row that placed the line: for a ZIP code that spans localities, its nine digits' (chapter 1, 10.1.1).
        TraceFact Fact(string name, string value, string field) => new(name, value, line.Data.Places.Source(places, row!.Value, field, line.Day));
        return (place, [Fact("Contractor", place!.Contractor, "contractor"), Fact("Locality", place.Locality, "locality")], null);
    }

    /// <summary>The conversion factor for the estimate's qualifying APM participant status (ADJ-10); null when there is none.</summary>
    internal static TraceValue? ConversionFactor(LineContext line, Draft draft, Served<PhysicianRelease> release, PhysicianRate rate)
    {
        if (draft.Qualifying != true)
        {
            return new TraceValue("Conversion factor", rate.ConversionFactor, Source(line, release, rate.Row, "conversion_factor"), ValueFormat.Number);
        }

        var modifier = Find(line).Modifier;
        return release.Data.Qualifying(line.Line.Code, modifier) is { } qp
            ? new TraceValue("Conversion factor for qualifying Alternative Payment Model participants", qp.ConversionFactor, line.Data.Physician.Source(release, qp.Row, "conversion_factor", line.Day), ValueFormat.Number)
            : null;
    }

    /// <summary>The formula of chapter 12, 20.1, rounded once, to the cent (checked against CMS's payment amount file).</summary>
    internal static TraceValue Amount(LineContext line, Draft draft, TraceValue work, TraceValue practice, TraceValue malpractice, TraceValue factor, string name, IReadOnlyList<TraceFact> facts)
    {
        var (workIndex, practiceIndex, malpracticeIndex, place, _) = Locate(line);
        draft.Geography = line.Line.Zip is null ? Geography.National : Geography.Local;
        var trace = draft.Trace;
        var adjusted = trace.AddNumber(
            Formula,
            "Geographically adjusted RVUs",
            Operation.Add,
            [
                trace.AddNumber(Formula, "Adjusted work RVU", Operation.Multiply, [work, workIndex]),
                trace.AddNumber(Formula, "Adjusted practice expense RVU", Operation.Multiply, [practice, practiceIndex]),
                trace.AddNumber(Formula, "Adjusted malpractice RVU", Operation.Multiply, [malpractice, malpracticeIndex]),
            ],
            facts: [.. facts, .. place]);
        return trace.Add(Formula, name, Operation.Multiply, [adjusted, factor], true);
    }

    internal static TraceValue Rvu(LineContext line, Served<PhysicianRelease> release, PhysicianRate rate, string name, decimal value, string field) =>
        new(name, value, Source(line, release, rate.Row, field), ValueFormat.Number);

    private static TraceValue PracticeRvu(LineContext line, Draft draft, Served<PhysicianRelease> release, PhysicianRate rate) => draft.Setting == Facility
        ? Rvu(line, release, rate, "Facility practice expense RVU", rate.PeFacility, "pe_facility")
        : Rvu(line, release, rate, "Non-facility practice expense RVU", rate.PeNonfacility, "pe_nonfacility");

    // The status, in the words of the file layout's attachment A.
    private static string StatusMeaning(string status) => status switch
    {
        "B" => "status B, bundled into the payment for other services",
        "P" => "status P, bundled or excluded",
        "I" => "status I, not valid for Medicare, which uses another code",
        "M" => "status M, a measurement code for reporting only",
        _ => "status N, not covered by Medicare",
    };

    // Why a line has no price whatever its rate.
    private static Reason? NotPriced(LineContext line)
    {
        if (SettingOf(line) is { } setting && setting is not (Facility or NonFacility))
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", "The setting"), ("problem", $"enter {Facility}, {NonFacility}, {AscSystem.Setting}, {CriticalAccess.Setting} or {OppsSystem.Setting}"), ("field", "setting"));
        }

        if (CriticalAccess.At(line))
        {
            // What the hospital bills of its own: the test itself, or its staff's service (PC/TC indicators; chapter 4, 250.2).
            var (_, row, component, _) = Find(line);
            if (component == TechnicalComponent || row?.Pctc is "3" or "5" or "7")
            {
                return CriticalAccess.AtCost(row?.Pctc switch
                {
                    "5" or "7" => "a service of its own staff",

                    // Some are no test, such as a skin substitute.
                    "3" => "an item or a test that has no clinician's part",
                    _ => "the technical component of a test",
                });
            }

            if (line.Line.Code is "G0108" or "G0109")
            {
                // Chapter 18, 120.1: 101 percent of reasonable cost under either method.
                return CriticalAccess.AtCost("diabetes self-management training");
            }

            if (row?.Pctc == "4")
            {
                return CriticalAccess.AtCost("part of this code, which has one code for the clinician's part and one for the hospital's");
            }

            if (line.Line.Participation == Participation.NonAssigned)
            {
                return new Reason(ReasonCodes.InputInvalid, ("input", "The participation"), ("problem", "a critical access hospital's claims for its clinicians are always assigned"), ("field", "participation"));
            }
        }

        // Modifier AS alone says a physician assistant, nurse practitioner or clinical nurse specialist assisted.
        if (line.Line.Participation == Participation.NonAssigned && AlwaysAssigned.Contains(PractitionerRule.Of(line)))
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", "The participation"), ("problem", "this practitioner's claims are always assigned"), ("field", "participation"));
        }

        // Medicare returns a claim whose CQ is not paired with GP, or CO with GO, as unprocessable (chapter 5, 20.1).
        if ((line.Line.Modifiers.Contains("CQ") && !line.Line.Modifiers.Contains("GP")) || (line.Line.Modifiers.Contains("CO") && !line.Line.Modifiers.Contains("GO")))
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {(line.Line.Modifiers.Contains("CQ") && !line.Line.Modifiers.Contains("GP") ? "CQ" : "CO")}"), ("problem", "CQ goes with GP and CO with GO, or Medicare returns the claim as unprocessable"), ("field", "modifiers"));
        }

        // A modifier that CMS's manual ties to a payment rule needs an Admin's confirmation first (ADR 0021).
        var picked = Find(line).Modifier;
        if (line.Line.Modifiers.FirstOrDefault(m => CodeShape.IsLevelOneModifier(m) && m != picked && !PaymentModifierRoles.Confirmed(line, m)) is { } modifier)
        {
            return new Reason(ReasonCodes.ModifierRuleUnconfirmed, ("modifier", modifier), ("field", "modifiers"));
        }

        // A modifier the code's indicators rule out, or one entered with another it excludes.
        if ((Engine.AssistantRule.Invalid(line) ?? Engine.BilateralRule.Invalid(line) ?? GlobalShareRule.Invalid(line) ?? CoSurgeryRule.Invalid(line) ?? VisitComplexityRule.Invalid(line)) is { } invalid)
        {
            return invalid;
        }

        // Priced by the contractor from the claim's documentation: reduced services (chapter 12, 40.4.A) and a team of
        // surgeons where CMS allows one (40.8.C).
        if (PaymentModifierRoles.On(line, PaymentModifierRoles.ReducedServices) is { } reduced)
        {
            return new Reason(ReasonCodes.PricedByReport, ("what", "a reduced service"), ("modifier", reduced));
        }

        return CoSurgeryRule.Team(line) is { } team && RateOf(line)?.Team is "1" or "2"
            ? new Reason(ReasonCodes.PricedByReport, ("what", "a team of surgeons"), ("modifier", team))
            : null;
    }

    // The shortage area bonus (ADJ-03): 10 percent of what Medicare pays, automatic for a listed ZIP code, claimed with
    // modifier AQ otherwise (chapter 12, 90.4.1 and 90.4.4).
    /// <summary>The shortage area bonus for a physician's service (chapter 12, 90.4.5), under the rule that grants it.</summary>
    internal static BonusRule Shortage(LineContext line, bool professional, string rule = Hpsa)
    {
        BonusRule Undetermined(string why) => new(rule, new Reason(ReasonCodes.HpsaBonusUndetermined, ("why", why), ("field", "zip")), null);
        if (!professional)
        {
            return Undetermined("only the professional component earns it, and a global service does not show that component's payment");
        }

        if (line.Line.Zip?[..5] is not { } zip)
        {
            return Undetermined("enter the ZIP code where the service was provided");
        }

        if (line.Data.PrimaryCareShortage.On(line.Day) is not { } listed || line.Data.Policy.Find("pfs-hpsa-bonus", line.Day) is not { } bonus)
        {
            return Undetermined($"Breaking B has no list of shortage areas for {Reason.Day(line.Day)}");
        }

        var share = new TraceValue("Bonus share", bonus.Value, new PolicySource(bonus), ValueFormat.Percent);
        if (listed.Data.TryGetValue(zip, out var row))
        {
            return new BonusRule(rule, new Reason(ReasonCodes.HpsaBonus), share, [new TraceFact("Primary care shortage area ZIP code", zip, line.Data.PrimaryCareShortage.Source(listed, row, "zip", line.Day))]);
        }

        if (line.Line.Modifiers.Contains(ShortageModifier))
        {
            return new BonusRule(rule, new Reason(ReasonCodes.HpsaBonusClaimed, ("zip", zip)), share);
        }

        return line.Data.MentalHealthShortage.On(line.Day)?.Data.ContainsKey(zip) == true
            ? Undetermined($"ZIP code {zip} is in a mental health shortage area, whose bonus is for psychiatrists")
            : Undetermined($"CMS does not list ZIP code {zip}; a location in a shortage area claims the bonus with modifier {ShortageModifier}");
    }

    private static string JsonNamingPolicyLike(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}
