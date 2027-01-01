using System.Collections.Frozen;
using System.Globalization;

namespace BreakingB.Engine;

/// <summary>
/// Anesthesia (PS-ANE): base and time units times the locality's anesthesia conversion factor (Claims Processing Manual,
/// chapter 12, 50 and 140). See docs/payment-systems/anesthesia.md.
/// </summary>
public sealed class AnesthesiaSystem : PaymentSystem
{
    internal const string Formula = "anesthesia.formula";
    internal const string Hpsa = "anesthesia.hpsa";
    internal const string LesserOf = "anesthesia.lesser-of";
    internal const string MedicalDirection = "anesthesia.medical-direction";
    internal const string CriticalAccessShare = "anesthesia.critical-access";
    internal const string Mips = "anesthesia.mips";
    internal const string Modifiers = "anesthesia.modifiers";
    internal const string QualifyingRule = "anesthesia.qualifying";
    internal const string Supervision = "anesthesia.supervision";
    internal const string TimeUnits = "anesthesia.time-units";

    // The payment modifiers (chapter 12, 50.I and 140.3.3).
    private const string Personal = "AA";
    private const string Supervised = "AD";
    private const string DirectsMany = "QK";
    private const string DirectedAnesthetist = "QX";
    private const string DirectsOne = "QY";
    private const string Undirected = "QZ";

    // PFS status J: anesthesia services (RVU file layout, attachment A).
    private const string AnesthesiaStatus = "J";

    // What every factor in the 2026 and 2027 files was found to follow. A release's own check (ING-05) may not have
    // recomputed it, as with a file without its shares, so the note claims no check. Neither
    // 42 CFR 414.46 (2024 edition, read 2026-12-18), which names only "an anesthesia-specific CF", nor chapter 12 states
    // how it is adjusted for a locality, so the note says what the file shows.
    internal const string FactorMethod =
        "CMS publishes one factor per locality. Each equals one national factor times the locality's work, practice expense and malpractice geographic indexes, weighted by the shares CMS publishes with the factors and rounded to the cent, as Breaking B found in the 2026 and 2027 files.";

    private static readonly FrozenSet<string> Payment = new[] { Personal, Supervised, DirectsMany, DirectedAnesthetist, DirectsOne, Undirected }.ToFrozenSet();

    // Paid at the medically directed rate (50.C and 140.4.2).
    internal static readonly FrozenSet<string> Directed = new[] { DirectsMany, DirectedAnesthetist, DirectsOne }.ToFrozenSet();

    // For information only: monitored anesthesia care (50.H and 50.I) and the teaching physician (50.I); AQ claims the
    // shortage area bonus (90.4.5.B), which Bonuses reads.
    private static readonly FrozenSet<string> Informational = new[] { "AQ", "G8", "G9", "GC", "QS" }.ToFrozenSet();

    // Furnished by a physician, so the shortage area bonus is payable (chapter 12, 90.4.5.B).
    private static readonly FrozenSet<string> ByPhysician = new[] { Personal, Supervised, DirectsMany, DirectsOne }.ToFrozenSet();

    /// <summary>
    /// Whether the line has an anesthesia payment modifier, so it belongs to whoever gave the anesthesia and never to the
    /// operating physician (Claims Processing Manual, chapter 12, sections 50.I and 140.3.3).
    /// </summary>
    internal static bool ByAnesthetist(LineRequest line) => line.Modifiers.Any(Payment.Contains);

    public override string Id => "anesthesia";

    public override bool ReadsLevelOneModifiers => true;

    public override IReadOnlyList<string> BaseDatasets { get; } = ["anesthesia", "anesthesia-base-units", "zip-locality"];

    public override bool CountsMinutes => true;

    protected override IReadOnlyList<string> OtherDatasets { get; } = ["physician-fee-schedule"];

    public override IReadOnlyList<Adjustment> Adjustments { get; } = [new MedicalDirectionRule(1), new ChargeCap(LesserOf, 2)];

    /// <summary>The payment modifiers on the line.</summary>
    internal static IReadOnlyList<string> PaymentModifiers(LineContext line) => [.. line.Line.Modifiers.Where(Payment.Contains).Distinct()];

    // An anesthesiologist's or anesthetist's service is billed apart from the facility's (chapter 14, 10.4).
    public override Payee? PayeeOf(LineContext line) => base.PayeeOf(line) is null ? null : Payee.Clinician;

    // A critical access hospital that bills for it takes assignment, and its claim, type of bill 85x, is held to the hospital
    // unit limits (NCCI policy manual, chapter 1, V).
    public override bool AssignmentRequired(LineContext line) => CriticalAccess.At(line);

    public override EditSetting? EditSettingOf(LineContext line) => CriticalAccess.At(line) ? Engine.EditSetting.OutpatientHospital : EditSetting;

    public override bool Applies(LineContext line)
    {
        var code = line.Line.Code;
        return line.Data.BaseUnits.Releases.Any(r => r.Data.Find(code) is not null)
            || line.Data.Physician.Releases.Any(r => r.Data.Find(code)?.Status == AnesthesiaStatus);
    }

    public override Reason? NoData(LineContext line) =>
        line.Data.BaseUnits.On(line.Day) is null && Applies(line) ? line.Data.Missing(line.Data.BaseUnits, line.Day) : null;

    // Two factors only where the loaded release publishes one for qualifying participants: from 2026 (ADJ-10).
    public override IReadOnlyList<bool?> Qualifying(LineContext line) =>
        Factor(line)?.Qualifying is null ? [null]
        : line.Line.Qualifying is { } entered ? [entered]
        : [false, true];

    private static AnesthesiaFactor? Factor(LineContext line) =>
        line.Line.Zip is { } zip && PhysicianSystem.PlaceOf(line, zip).Place is { } place ? line.Data.Anesthesia.On(line.Day)?.Data.Find(place) : null;

    /// <summary>The fee schedule amount of the whole line: its units are minutes, not multiples of a rate.</summary>
    public override TraceValue? FindRate(LineContext line, Draft draft)
    {
        if (NotPriced(line) is { } why)
        {
            draft.Unavailable(why);
            return null;
        }

        if (line.Data.BaseUnits.On(line.Day) is not { } unitsRelease)
        {
            draft.Unavailable(line.Data.Missing(line.Data.BaseUnits, line.Day));
            return null;
        }

        if (unitsRelease.Data.Find(line.Line.Code) is not { } baseUnits)
        {
            draft.Unavailable(new Reason(ReasonCodes.NoDataForDate, ("source", "Anesthesia base units"), ("date", Reason.Day(line.Day))));
            return null;
        }

        var (place, placeFacts, missing) = PhysicianSystem.PlaceOf(line, line.Line.Zip!);
        if (missing is not null)
        {
            draft.Unavailable(missing);
            return null;
        }

        if (line.Data.Anesthesia.On(line.Day) is not { } release)
        {
            draft.Unavailable(line.Data.Missing(line.Data.Anesthesia, line.Day));
            return null;
        }

        if (release.Data.Find(place!) is not { } factor)
        {
            draft.Unavailable(new Reason(ReasonCodes.LocationNotPublished, ("location", $"contractor {place!.Contractor}, locality {place.Locality}")));
            return null;
        }

        var policy = line.Data.Policy;
        var modifier = PaymentModifiers(line)[0];
        var timed = modifier != Supervised && HasTime(line) != false;
        var parameter = modifier == Supervised ? "anesthesia-supervision-base-units" : "anesthesia-time-unit-minutes";
        if (policy.Find(parameter, line.Day) is not { } stated)
        {
            draft.Unavailable(PhysicianLines.NoParameter(line, modifier == Supervised ? "Base units for medical supervision" : "Minutes per time unit"));
            return null;
        }

        var conversion = draft.Qualifying == true && factor.Qualifying is { } qualifyingFactor
            ? new TraceValue("Anesthesia conversion factor for qualifying Alternative Payment Model participants", qualifyingFactor, line.Data.Anesthesia.Source(release, factor.Row, "qp_conversion_factor", line.Day) with { Method = FactorMethod }, ValueFormat.Number)
            : new TraceValue("Anesthesia conversion factor", factor.Standard, line.Data.Anesthesia.Source(release, factor.Row, "conversion_factor", line.Day) with { Method = FactorMethod }, ValueFormat.Number);
        if (line.Line.Qualifying is null && draft.Qualifying is { } qualifying)
        {
            draft.Label(new Reason(qualifying ? ReasonCodes.QpEstimate : ReasonCodes.NotQpEstimate, ("factor", conversion.Value.ToString(CultureInfo.InvariantCulture))));
        }

        draft.Geography = Geography.Local;
        draft.RateSource = line.Data.Anesthesia.Rate(release, line.Day);
        var trace = draft.Trace;
        var facts = new List<TraceFact> { new("Payment modifier", modifier, new EntrySource("modifiers")) };
        facts.AddRange(placeFacts);
        var published = new TraceValue("Base units", baseUnits.Units, line.Data.BaseUnits.Source(unitsRelease, baseUnits.Row, "base_units", line.Day), ValueFormat.Number);
        TraceValue units;
        if (modifier == Supervised)
        {
            // Three base units, without time units (50.D).
            draft.Label(new Reason(ReasonCodes.AnesthesiaSupervised, ("units", stated.Value.ToString("0.##", CultureInfo.InvariantCulture))));
            units = trace.AddNumber(Supervision, "Allowable units", Operation.Take, [new TraceValue("Base units for medical supervision", stated.Value, new PolicySource(stated), ValueFormat.Number)]);
        }
        else if (!timed)
        {
            draft.Label(new Reason(ReasonCodes.AnesthesiaWithoutTime));
            units = trace.AddNumber(TimeUnits, "Allowable units, without time units", Operation.Take, [published]);
        }
        else
        {
            // Anesthesia minutes divided by 15, rounded to one decimal (50.G).
            var minutes = new TraceValue("Anesthesia time in minutes", line.Line.Units!.Value, new EntrySource("units"), ValueFormat.Number);
            var time = trace.AddRoundedToTenths(TimeUnits, "Time units", Operation.Divide, [minutes, new TraceValue("Minutes per time unit", stated.Value, new PolicySource(stated), ValueFormat.Number)]);
            units = trace.AddNumber(Formula, "Allowable units", Operation.Add, [published, time]);
        }

        // Rounded to the cent once, as the physician fee schedule's amounts are (an assumption, see the payment system doc).
        return trace.Add(Formula, "Anesthesia fee schedule amount", Operation.Multiply, [units, conversion], true, facts);
    }

    public override void Calculate(LineContext line, Draft draft, TraceValue rate) =>
        draft.Found(draft.Trace.Add(Formula, "Fee schedule amount", Operation.Take, [rate]));

    public override void Check(LineContext line, Draft draft)
    {
        CheckModifiers(Modifiers, line, draft, line.Line.Modifiers.Where(m => !Payment.Contains(m) && !Informational.Contains(m) && !CriticalAccess.Reads(line, m) && m != PreventiveServices.BecameDiagnostic && !CodeShape.IsLevelOneModifier(m) && !OnlyForEdits(line, m)));

        if (PaymentModifiers(line) is [not Supervised] && HasTime(line) is null)
        {
            draft.Check(TimeUnits, CheckStatus.PartiallyChecked, new Reason(ReasonCodes.AnesthesiaTimeUnconfirmed), Draft.AfterFee);
        }

        PreventiveServices.Check(draft, CostShare(line));
    }

    public override CostShare CostShare(LineContext line) => PreventiveServices.CostShare(line, base.CostShare(line), surgical: false);

    public override IEnumerable<PaymentFactor> PaymentFactors(Draft draft)
    {
        if (CriticalAccess.Factor(draft.Line, CriticalAccessShare) is { } optional)
        {
            yield return optional;
        }

        if (PhysicianSystem.MipsFactor(draft, Mips) is { } mips)
        {
            yield return mips;
        }
    }

    public override IEnumerable<BonusRule> Bonuses(Draft draft)
    {
        if (draft.PaysNothing is null && draft.Fee is not null && PaymentModifiers(draft.Line) is [var modifier] && ByPhysician.Contains(modifier))
        {
            yield return PhysicianSystem.Shortage(draft.Line, true, Hpsa);
        }
    }

    public override IEnumerable<InputNeed> Inputs(LineContext line)
    {
        yield return new InputNeed("zip", true, "The anesthesia conversion factor depends on the locality where the service was provided.", []) { Rule = Formula };
        yield return new InputNeed("modifiers", true, "A payment modifier says who furnished the service and whether a physician directed it.", [.. Payment.Order(StringComparer.Ordinal)]) { Rule = Formula };
        yield return PaymentModifiers(line).Contains(Supervised)
            ? new InputNeed("units", false, "Medical supervision is paid in base units, so the anesthesia time is not used.", []) { Rule = Supervision }
            : HasTime(line) == false
            ? new InputNeed("units", false, "Medicare pays this service in base units, so the anesthesia time is not used.", []) { Rule = TimeUnits }
            : new InputNeed("units", true, "The anesthesia time in minutes; Medicare counts a time unit for each 15.", []) { Rule = TimeUnits };
        yield return new InputNeed("participation", false, "Only payment to a provider who participates is implemented for anesthesia.", ["participating"]) { Rule = Formula };

        // Asked with the first answers, before a location picks the factor.
        if (line.Line.Qualifying is null && (Factor(line) is { } factor ? factor.Qualifying is not null : line.Data.Anesthesia.On(line.Day)?.Data.HasQualifying == true))
        {
            yield return new InputNeed("qpStatus", false, "Qualifying Alternative Payment Model participants have a different anesthesia conversion factor.", ["qp", "notQp"]) { Rule = QualifyingRule };
        }
    }

    // Medical supervision is paid in base units alone (chapter 12, 50.D), and so is the one code without time units (50.G).
    public override bool UsesUnits(LineContext line) => !PaymentModifiers(line).Contains(Supervised) && HasTime(line) != false;

    // Whether the code is paid for its time: the manual names one that is not, which an Admin confirms; null until then.
    private static bool? HasTime(LineContext line) =>
        line.Data.PaymentModifiers.TryGetValue(PaymentModifierRoles.AnesthesiaWithoutTime, out var codes) && codes.Count > 0 ? !codes.Contains(line.Line.Code) : null;

    // A supplied rate is for one unit, and the units of an anesthesia line are minutes.
    public override Reason? Refuses(SuppliedRate rate, LineContext line) => new(ReasonCodes.RateMismatch, ("what", "type of amount"));

    // Why a line has no price whatever its data.
    private static Reason? NotPriced(LineContext line)
    {
        if (line.Line.Zip is null)
        {
            return new Reason(ReasonCodes.MissingInput, ("input", "the ZIP code where the service was provided"), ("field", "zip"));
        }

        var modifiers = PaymentModifiers(line);
        if (modifiers.Count == 0)
        {
            return new Reason(ReasonCodes.MissingInput, ("input", $"a payment modifier: {string.Join(", ", Payment.Order(StringComparer.Ordinal))}"), ("field", "modifiers"));
        }

        if (modifiers.Count > 1)
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", "The set of modifiers"), ("problem", $"enter only one of {string.Join(", ", modifiers)}"), ("field", "modifiers"));
        }

        if (modifiers[0] != Supervised && HasTime(line) != false)
        {
            if (line.Line.Units is not { } minutes)
            {
                return new Reason(ReasonCodes.MissingInput, ("input", "the anesthesia time in minutes, as the units"), ("field", "units"));
            }

            if (decimal.Round(minutes) != minutes)
            {
                return new Reason(ReasonCodes.InputInvalid, ("input", "The anesthesia time"), ("problem", "enter whole minutes"), ("field", "units"));
            }
        }

        if (line.Line.Participation is Participation.NonParticipating or Participation.NonAssigned || CriticalAccess.SaysNonParticipating(line))
        {
            return new Reason(ReasonCodes.NotImplementedInRelease, ("what", "anesthesia payment to a provider who does not participate"));
        }

        // A modifier that CMS's manual ties to a payment rule needs an Admin's confirmation first (ADR 0021). Of those,
        // anesthesia takes only the ones that change no amount (chapter 12, 20.5) and the one for a distinct service.
        return line.Line.Modifiers.FirstOrDefault(m => CodeShape.IsLevelOneModifier(m) && !PaymentModifierRoles.Listed(line.Data, m, PaymentModifierRoles.NoAdjustment, PaymentModifierRoles.DistinctService)) is { } levelOne
            ? new Reason(ReasonCodes.ModifierRuleUnconfirmed, ("modifier", levelOne), ("field", "modifiers"))
            : null;
    }
}

/// <summary>
/// The medically directed rate: 50 percent of the amount for the physician alone, for the physician's direction (QK, QY)
/// and for the directed anesthetist (QX) (Claims Processing Manual, chapter 12, 50.C and 140.4.2).
/// </summary>
internal sealed class MedicalDirectionRule(int position) : Adjustment
{
    public override string Rule => AnesthesiaSystem.MedicalDirection;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        AnesthesiaSystem.PaymentModifiers(line) is [var modifier] && AnesthesiaSystem.Directed.Contains(modifier) ? line.Line.Id : null;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) =>
        Link(line, encounter) is not null && Share(line) is null ? PhysicianLines.NoParameter(line, "Medically directed share") : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            var modifier = AnesthesiaSystem.PaymentModifiers(draft.Line)[0];
            draft.Change(Rule, "Amount at the medically directed rate", Operation.Multiply, Share(draft.Line)!, true, [new TraceFact("Payment modifier", modifier, new EntrySource("modifiers"))]);
        }
    }

    private static TraceValue? Share(LineContext line) => PhysicianLines.Percent(line, "anesthesia-medical-direction", "Medically directed share");
}
