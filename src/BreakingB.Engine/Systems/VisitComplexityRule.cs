using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>
/// The visit complexity modifiers that replaced G2211 in 2027 (CY 2027 physician fee schedule final rule, 91 FR 71098): B1
/// adds 16 percent to an office, outpatient, home or residence visit, and B2 adds 32 percent when the practitioner takes
/// part in a Medicare Accountable Care Organization. Neither adds anything to a visit billed as separate from another
/// service of the day, unless that service is a preventive one or the giving of a vaccine. The visits and those services
/// come from CMS's instruction on G2211, whose circumstances the rule keeps, and an Admin's confirmation (ADR 0021).
/// </summary>
/// <remarks>
/// It follows the multiple procedure rule, which ranks a visit by its fee schedule amount (R14071OTN, requirement 1.1),
/// so the increase never changes a visit's place among the day's surgeries.
/// </remarks>
internal sealed class VisitComplexityRule(int position) : Adjustment
{
    private const string Complex = "B1";
    private const string InOrganization = "B2";
    private const string AddOn = "G2211";

    private static readonly DateOnly Start = new(2027, 1, 1);

    // From when a preventive service or a vaccine of the day keeps the add-on code paid.
    private static readonly DateOnly Excepted = new(2025, 1, 1);

    // The Level II codes in attachment 1 of Transmittal R13753CP that are not among the built-in preventive services,
    // because the patient shares their cost.
    private static readonly FrozenSet<string> AlsoListed = FrozenSet.Create("G0102", "G0108", "G0109", "G0136", "G0403", "G0404", "G0405");

    public override string Rule => PhysicianSystem.VisitComplexity;

    public override int Position => position;

    /// <summary>Why the add-on code the modifiers replaced is not paid: from 2027 the visit's own line has the modifier.</summary>
    public static Reason? Replaced(string code, DateOnly day) =>
        code == AddOn && day >= Start ? new Reason(ReasonCodes.VisitComplexityReplaced, ("code", code), ("field", "code")) : null;

    /// <summary>
    /// Whether Medicare pays the add-on code beside the visits of its date, until 2027: not when each is billed as separate
    /// from another service, unless one of those is a preventive service or the giving of a vaccine (Claims Processing
    /// Manual, chapter 12, 30.6.19, for 2025 and later; before 2025, not even then). Null when nothing limits it; its Paid is
    /// null when only a list no Admin confirmed could tell.
    /// </summary>
    public static (bool? Paid, string Modifier, string Visit)? AddOnPaid(LineContext line, IReadOnlyList<LineContext> visits)
    {
        if (line.Line.Code != AddOn || visits.Count == 0 || visits.Any(v => Separate(v) == false))
        {
            return null;
        }

        var visit = visits[0];
        var separate = PaymentModifierRoles.On(visit, PaymentModifierRoles.SameDayVisitModifier) ?? PaymentModifierRoles.On(visit, PaymentModifierRoles.SeparatePayment)!;
        var kept = line.Line.DateOfService >= Excepted ? Keeps(line) : false;
        return kept == true ? null : (visits.Any(v => Separate(v) is null) || kept is null ? null : false, separate, visit.Line.Id);
    }

    /// <summary>Whether the modifier is one of the two.</summary>
    public static bool Is(string modifier) => modifier is Complex or InOrganization;

    /// <summary>What keeps a line with one of the modifiers from being priced: both at once, or a service that is no such visit.</summary>
    public static Reason? Invalid(LineContext line)
    {
        if (ModifierOf(line) is not { } modifier)
        {
            return null;
        }

        if (line.Line.Modifiers.Contains(Complex) && line.Line.Modifiers.Contains(InOrganization))
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", "The set of modifiers"), ("problem", $"enter only one of {Complex} and {InOrganization}"), ("field", "modifiers"));
        }

        return Visit(line) switch
        {
            true => null,
            false => new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {modifier}"), ("problem", "Medicare takes it only on an office, outpatient, home or residence visit"), ("field", "modifiers")),
            null => new Reason(ReasonCodes.ModifierRuleUnconfirmed, ("modifier", modifier), ("field", "modifiers")),
        };
    }

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) => ModifierOf(line) is null ? null : line.Line.Id;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (ModifierOf(line) is not { } modifier)
        {
            return null;
        }

        if (Parameter(line) is null)
        {
            return PhysicianLines.NoParameter(line, "Visit complexity share");
        }

        // Whether the visit is billed as a separate one, or another service of the day is one CMS lists, is not known.
        return Separate(line) is null || (Separate(line) == true && Keeps(line) is null)
            ? new Reason(ReasonCodes.ModifierRuleUnconfirmed, ("modifier", modifier), ("field", "modifiers"))
            : null;
    }

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            var modifier = ModifierOf(draft.Line)!;
            if (Separate(draft.Line) == true && Keeps(draft.Line) == false)
            {
                draft.Label(new Reason(
                    ReasonCodes.VisitComplexityNotPaid,
                    ("modifier", modifier),
                    ("separate", PaymentModifierRoles.On(draft.Line, PaymentModifierRoles.SameDayVisitModifier)!)));
                continue;
            }

            draft.Change(Rule, "With the visit complexity increase", Operation.Multiply, Parameter(draft.Line)!, true);
            if (modifier == InOrganization)
            {
                draft.Label(new Reason(ReasonCodes.Assumes, ("what", "the practitioner takes part in a Medicare Accountable Care Organization, as B2 requires; others use B1, which adds 16 percent")));
            }
        }
    }

    private static string? ModifierOf(LineContext line) => line.Line.Modifiers.FirstOrDefault(Is);

    private static TraceValue? Parameter(LineContext line)
    {
        var modifier = ModifierOf(line);
        return PhysicianLines.Percent(line, modifier == InOrganization ? "pfs-visit-complexity-aco" : "pfs-visit-complexity", $"Share with modifier {modifier}");
    }

    // Whether the line is a visit CMS lists, all by Level I codes; null until an Admin confirmed them.
    private static bool? Visit(LineContext line) =>
        !CodeShape.IsLevelOne(line.Line.Code) && !Confirmed(line, PaymentModifierRoles.VisitComplexityCodes).Contains(line.Line.Code) ? false
        : Confirmed(line, PaymentModifierRoles.VisitComplexityCodes) is { Count: > 0 } visits ? visits.Contains(line.Line.Code)
        : null;

    // Whether the visit is billed as separate from another service of the day. CMS names one modifier for that; until an
    // Admin confirmed it, one paid apart from the global package may be it.
    private static bool? Separate(LineContext line) =>
        Confirmed(line, PaymentModifierRoles.SameDayVisitModifier) is { Count: > 0 } separate ? line.Line.Modifiers.Any(separate.Contains)
        : PaymentModifierRoles.Has(line, PaymentModifierRoles.SeparatePayment) ? null
        : false;

    // Whether the same practitioner's claim has a service of the day that keeps the increase, held out of pricing or not;
    // null when only a Level I code no Admin confirmed could be one.
    private static bool? Keeps(LineContext line)
    {
        var day = line.Line.DateOfService;
        var others = line.Claim.Where(o => o.Id != line.Line.Id && o.DateOfService == day && PhysicianLines.SamePractitioner(line, line with { Line = o })).Select(o => Lists(line, o.Code))
            .Concat(line.HeldOut.Where(o => o.DateOfService == day).Select(o => Lists(line, o.Code))).ToList();
        return others.Contains(true) ? true : others.Contains(null) ? null : false;
    }

    private static bool? Lists(LineContext line, string code)
    {
        if (AlsoListed.Contains(code) || PreventiveServices.Lists(line, code) == true)
        {
            return true;
        }

        return !CodeShape.IsLevelOne(code) ? false
            : Confirmed(line, PaymentModifierRoles.VisitComplexityServices) is { Count: > 0 } services ? services.Contains(code)
            : null;
    }

    private static IReadOnlyList<string> Confirmed(LineContext line, string role) => line.Data.PaymentModifiers.GetValueOrDefault(role) ?? [];
}
