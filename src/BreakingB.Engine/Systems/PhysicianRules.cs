using System.Globalization;

namespace BreakingB.Engine;

/// <summary>What the physician fee schedule's rules across lines share: the row of a line and its other side.</summary>
internal static class PhysicianLines
{
    /// <summary>The row of a line that is priced from the relative values, if it is.</summary>
    public static PhysicianRate? Priced(LineContext line) => PhysicianSystem.RateOf(line) is { } rate && PhysicianSystem.Priced.Contains(rate.Status) ? rate : null;

    /// <summary>
    /// The row whose indicators the rules across lines follow: that of a line priced from the relative values, or of one
    /// priced from its Medicare contractor's fees, whose amount they change as any fee schedule amount (ADR 0037).
    /// </summary>
    public static PhysicianRate? Indicated(LineContext line) => Priced(line) ?? (ContractorPriced(line) ? PhysicianSystem.RateOf(line) : null);

    /// <summary>
    /// Whether the line is priced from its Medicare contractor's fees (PS-09): in the setting entered, or, with none, in
    /// one of them.
    /// </summary>
    public static bool ContractorPriced(LineContext line) =>
        PhysicianSystem.RateOf(line)?.ContractorPriced == true && PhysicianSystem.Contractor(line, PhysicianSystem.SettingOf(line) ?? PhysicianSystem.Facility).Fee is not null;

    /// <summary>RT or LT, when the line has one of them only.</summary>
    public static string? Side(LineContext line) =>
        (line.Line.Modifiers.Contains(PhysicianSystem.Right), line.Line.Modifiers.Contains(PhysicianSystem.Left)) switch
        {
            (true, false) => PhysicianSystem.Right,
            (false, true) => PhysicianSystem.Left,
            _ => null,
        };

    /// <summary>
    /// The line for the other side of a bilateral procedure: the same code on the same day by the same practitioner, one
    /// unit each, once with RT and once with LT (Claims Processing Manual, chapter 12, 40.7.C). Several lines for one
    /// side pair with nothing.
    /// </summary>
    public static LineContext? OtherSide(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (Side(line) is not { } side || line.Units != 1)
        {
            return null;
        }

        var same = encounter.Where(o => o.Line.Code == line.Line.Code && o.Line.DateOfService == line.Line.DateOfService && o.Units == 1 && SamePractitioner(o, line)).ToList();
        var other = side == PhysicianSystem.Right ? PhysicianSystem.Left : PhysicianSystem.Right;
        return same.Count(o => Side(o) == side) == 1 && same.Where(o => Side(o) == other).ToList() is [var found] ? found : null;
    }

    /// <summary>
    /// Whether two lines are one practitioner's: the lines entered are taken as one practitioner's, except that an
    /// assistant's modifier marks an assistant's, which the surgeon's reductions never count.
    /// </summary>
    public static bool SamePractitioner(LineContext a, LineContext b) => Practitioner(a) == Practitioner(b);

    /// <summary>Whose a line is, for the rules across lines: the practitioner type, and whether as an assistant.</summary>
    public static string Practitioner(LineContext line) => $"{PractitionerRule.Of(line)}{(Assists(line) ? "|assistant" : string.Empty)}";

    /// <summary>Whether the line is an assistant at surgery's: modifier AS, or one an Admin confirmed for an assistant (ADR 0021).</summary>
    public static bool Assists(LineContext line) => AssistantRule.ModifierOf(line) is not null;

    /// <summary>A 2 in the units field and no side reports both sides (RVU file layout, bilateral surgery indicator).</summary>
    public static bool BothSides(LineContext line) => line.Units == 2 && Side(line) is null;

    /// <summary>
    /// The bilateral modifier an Admin confirmed (ADR 0021), which reports both sides on one line (Claims Processing
    /// Manual, chapter 12, 40.7.B).
    /// </summary>
    public static string? BilateralModifier(LineContext line) => PaymentModifierRoles.On(line, PaymentModifierRoles.Bilateral);

    public static TraceValue? Percent(LineContext line, string parameter, string name) =>
        line.Data.Policy.Find(parameter, line.Day) is { } found ? new TraceValue(name, found.Value, new PolicySource(found), ValueFormat.Percent) : null;

    /// <summary>The row of a whole service's technical component: its TC row (indicator 1), or its technical-only code's (indicator 4).</summary>
    public static PhysicianRate? Technical(PhysicianRelease release, string code, PhysicianRate whole) => whole.Pctc switch
    {
        "1" => release.Find(code, PhysicianSystem.TechnicalComponent),
        "4" => release.TechnicalOnly(code)?.Rate,
        _ => null,
    };

    /// <summary>The amount of the technical component of one unit of a line billed whole, from the component's own row.</summary>
    public static TraceValue TechnicalUnit(Draft draft, Served<PhysicianRelease> served, PhysicianRate row, TraceValue factor)
    {
        var line = draft.Line;
        return PhysicianSystem.Amount(
            line,
            draft,
            PhysicianSystem.Rvu(line, served, row, "Technical component work RVU", row.Work, "work"),
            draft.Setting == PhysicianSystem.Facility
                ? PhysicianSystem.Rvu(line, served, row, "Technical component facility practice expense RVU", row.PeFacility, "pe_facility")
                : PhysicianSystem.Rvu(line, served, row, "Technical component non-facility practice expense RVU", row.PeNonfacility, "pe_nonfacility"),
            PhysicianSystem.Rvu(line, served, row, "Technical component malpractice RVU", row.Malpractice, "malpractice"),
            factor,
            "Technical component for one unit",
            []);
    }

    public static Reason NoParameter(LineContext line, string name) => new(ReasonCodes.NoDataForDate, ("source", name), ("date", Reason.Day(line.Day)));

    public static TraceValue Count(string name, decimal value, ValueSource source) => new(name, value, source, ValueFormat.Number);
}

/// <summary>
/// Status T: injections, and a few other services such as glaucoma screening, are paid only when the same provider bills no
/// other service payable under the fee schedule that day (RVU file layout, attachment A). Another one with status T does not
/// count as such a service here.
/// </summary>
internal sealed class InjectionRule(int position) : Adjustment
{
    public override string Rule => PhysicianSystem.Injection;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) => IsInjection(line) && Others(line, encounter) ? line.Line.Id : null;

    public override Reason? Assumes(LineContext line, IReadOnlyList<LineContext> encounter) =>
        IsInjection(line) && !Others(line, encounter) ? new Reason(ReasonCodes.AssumedAlone, ("field", "lines")) : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            draft.Trace.Add(Rule, "Estimated Medicare payment", Operation.Take, [new TraceValue("With another fee schedule service that day", 0, new StatedByRule(Rule))]);
            draft.NotPaid(new Reason(ReasonCodes.NoSeparatePayment, ("status", "status T, paid only when the same provider bills no other fee schedule service that day")));
        }
    }

    private static bool IsInjection(LineContext line) => PhysicianLines.Priced(line)?.Status == "T";

    private static bool Others(LineContext line, IReadOnlyList<LineContext> encounter) =>
        encounter.Any(o => o.Line.Id != line.Line.Id && o.Line.DateOfService == line.Line.DateOfService && PhysicianLines.SamePractitioner(o, line) && PhysicianSystem.RateOf(o)?.Status is "A" or "C" or "R");
}

/// <summary>
/// Imaging on older equipment: the technical component is 15 percent less for a CT scan (CT), 20 percent less for an X-ray
/// on film (FX) and 10 percent less for one by computed radiography (FY), billed alone or as part of the whole service
/// (Claims Processing Manual, chapter 13, 20.2.4 to 20.2.6). It comes before every other adjustment (section 1848(b)(9) of
/// the Act, quoted in 20.2.6). The modifier says what the image is, so the code is not checked against a list.
/// </summary>
internal sealed class OlderImagingRule(int position) : Adjustment
{
    private static readonly (string Modifier, string Parameter, string Name)[] Shares =
    [
        ("CT", "pfs-older-scanner-share", "Share paid with modifier CT"),
        ("FX", "pfs-film-xray-share", "Share paid with modifier FX"),
        ("FY", "pfs-computed-radiography-share", "Share paid with modifier FY"),
    ];

    public override string Rule => PhysicianSystem.OlderImaging;

    public override int Position => position;

    /// <summary>Whether the rule reads the modifier on the line: it cuts the technical component, or the line has none to cut.</summary>
    internal static bool Reads(LineContext line, string modifier) => Shares.Any(s => s.Modifier == modifier) && Part(line) is not null;

    /// <summary>A technical component on the line, less what its modifier takes off; unchanged without one.</summary>
    internal static TraceValue Reduced(LineContext line, Draft draft, TraceValue technical) =>
        Of(line) is [var only] && PhysicianLines.Percent(line, only.Parameter, only.Name) is { } share
            ? draft.Trace.Add(PhysicianSystem.OlderImaging, "Technical component on older equipment", Operation.Multiply, [technical, share], true)
            : technical;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        Of(line).Count > 0 && Part(line) is "technical" or "whole" ? line.Line.Id : null;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) =>
        Link(line, encounter) is null ? null
        : Of(line) is not [var only] ? new Reason(ReasonCodes.ModifiersConflict, ("modifiers", string.Join(" and ", Of(line).Select(s => s.Modifier))), ("field", "modifiers"))
        : PhysicianLines.Percent(line, only.Parameter, only.Name) is null ? PhysicianLines.NoParameter(line, only.Name)
        : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            var line = draft.Line;
            var (release, rate, _, _) = PhysicianSystem.Find(line);
            if (Part(line) == "technical")
            {
                var only = Of(line)[0];
                draft.Change(Rule, "Technical component on older equipment", Operation.Multiply, PhysicianLines.Percent(line, only.Parameter, only.Name)!, true);
                continue;
            }

            var row = PhysicianLines.Technical(release!.Data, line.Line.Code, rate!)!;
            if (PhysicianSystem.ConversionFactor(line, draft, release, row) is not { } factor)
            {
                draft.Incomplete(PhysicianLines.NoParameter(line, "Conversion factor for the technical component"));
                continue;
            }

            var unit = PhysicianLines.TechnicalUnit(draft, release, row, factor);
            var less = draft.Trace.Add(Rule, "Taken off the technical component of one unit", Operation.Subtract, [unit, Reduced(line, draft, unit)]);
            draft.Change(Rule, "Amount with the technical component on older equipment", Operation.Subtract, line.Units == 1 ? less : draft.Trace.Add(Rule, "Taken off the line", Operation.Multiply, [less, line.UnitsValue], true));
        }
    }

    private static List<(string Modifier, string Parameter, string Name)> Of(LineContext line) => [.. Shares.Where(s => line.Line.Modifiers.Contains(s.Modifier))];

    // Which part of a test the line is for; null for a service without a technical component, or one whose own part CMS's
    // file does not give.
    private static string? Part(LineContext line)
    {
        if (PhysicianLines.Indicated(line) is not { } rate || PhysicianSystem.Find(line) is not { Release: { } release } found)
        {
            return null;
        }

        return (found.Modifier, rate.Pctc) switch
        {
            (PhysicianSystem.TechnicalComponent, _) or ("", "3") => "technical",
            ({ Length: > 0 }, _) or (_, "2") => "professional",
            _ => PhysicianLines.Priced(line) is not null && PhysicianLines.Technical(release.Data, line.Line.Code, rate) is { } row && PhysicianSystem.Priced.Contains(row.Status) ? "whole" : null,
        };
    }
}

/// <summary>
/// Bilateral procedures (RVU file layout, bilateral surgery indicator; Claims Processing Manual, chapter 12, 40.7):
/// indicator 1 pays 150 percent of one side for both, 0 and 2 pay 100 percent for both, and 3 pays each side in full.
/// </summary>
internal sealed class BilateralRule(int position) : Adjustment
{
    public override string Rule => PhysicianSystem.BilateralRule;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        LaterReturn(line, encounter) ? null : Pairs(line, encounter);

    public override Reason? Assumes(LineContext line, IReadOnlyList<LineContext> encounter) =>
        LaterReturn(line, encounter) && Pairs(line, encounter) is not null ? new Reason(ReasonCodes.ReturnLaterDay) : null;

    // Chapter 12, 40.4.C: a return to the operating room "not on the same day of the original surgery, for bilateral
    // procedures ... the complication rules would apply. The bilateral rules would not apply." The original surgery's date
    // is known only when it is entered: a surgery of the same practitioner on the return's date, not itself a return.
    private static bool LaterReturn(LineContext line, IReadOnlyList<LineContext> encounter) =>
        PaymentModifierRoles.Has(line, PaymentModifierRoles.ReturnToOperatingRoom)
        && !encounter.Any(o => o.Line.Id != line.Line.Id && o.Line.DateOfService == line.Line.DateOfService && PhysicianLines.SamePractitioner(o, line)
            && !PaymentModifierRoles.Has(o, PaymentModifierRoles.ReturnToOperatingRoom) && PhysicianSystem.RateOf(o)?.MultipleProcedure is "2" or "3");

    private static string? Pairs(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (PhysicianLines.Indicated(line) is not { } rate)
        {
            return null;
        }

        // The modifier says both sides on this line alone.
        if (PhysicianLines.BilateralModifier(line) is not null)
        {
            return line.Line.Id;
        }

        if (rate.Bilateral is "0" or "1" or "2" && PhysicianLines.OtherSide(line, encounter) is not null)
        {
            return $"{line.Line.DateOfService:yyyy-MM-dd}|{PhysicianLines.Practitioner(line)}|{line.Line.Code}";
        }

        return rate.Bilateral is "1" or "2" && PhysicianLines.BothSides(line) ? line.Line.Id : null;
    }

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (Link(line, encounter) is null)
        {
            return null;
        }

        var rate = PhysicianLines.Indicated(line)!;
        return rate.Bilateral == "1" && PhysicianLines.Percent(line, "pfs-bilateral", "Bilateral share") is null ? PhysicianLines.NoParameter(line, "Bilateral share") : null;
    }

    /// <summary>What is wrong with the bilateral modifier on the line, if anything.</summary>
    internal static Reason? Invalid(LineContext line)
    {
        if (PhysicianLines.BilateralModifier(line) is not { } modifier || PhysicianLines.Indicated(line) is not { } rate)
        {
            return null;
        }

        if (line.Units != 1 || line.Line.Modifiers.Contains(PhysicianSystem.Right) || line.Line.Modifiers.Contains(PhysicianSystem.Left))
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {modifier}"), ("problem", "it reports both sides on one line of 1 unit, without RT or LT"), ("field", "modifiers"));
        }

        return rate.Bilateral == "9"
            ? new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {modifier}"), ("problem", "CMS says the concept of bilateral surgery does not apply to this code"), ("field", "modifiers"))
            : null;
    }

    // By the line itself, not by how many estimates are linked: a side that lacks this rule's data is not linked.
    public override void Apply(IReadOnlyList<Draft> linked)
    {
        var sides = PhysicianLines.Count("Sides", 2, new StatedByRule(Rule));
        foreach (var draft in linked)
        {
            var line = draft.Line;
            var rate = PhysicianLines.Indicated(line)!;

            // One line for both sides: 150 percent under indicator 1, each side in full under 3, and the amount for one
            // code under 0 and 2 (RVU file layout, bilateral surgery indicator).
            if (PhysicianLines.BilateralModifier(line) is not null)
            {
                if (rate.Bilateral == "1")
                {
                    draft.Change(Rule, "Amount for both sides", Operation.Multiply, PhysicianLines.Percent(line, "pfs-bilateral", "Bilateral share")!, true);
                }
                else if (rate.Bilateral == "3")
                {
                    draft.Change(Rule, "Amount for both sides", Operation.Multiply, sides);
                }

                continue;
            }

            var both = PhysicianLines.BothSides(line);
            if (both)
            {
                draft.Change(Rule, "Amount for one side", Operation.Divide, line.UnitsValue);
            }

            if (rate.Bilateral == "1")
            {
                draft.Change(Rule, "Amount for both sides", Operation.Multiply, PhysicianLines.Percent(line, "pfs-bilateral", "Bilateral share")!, true);
            }

            if (!both && draft.Running is { } whole)
            {
                // CMS rounds the payment for both sides once (chapter 12, 40.7.C): the right side takes the rounded half
                // and the left the rest, so the two lines add up to it and an odd cent is not paid twice.
                draft.Change(Rule, "Share of this side", Operation.Divide, sides, true);
                var over = draft.Running!.Value * sides.Value - whole.Value;
                if (over != 0 && line.Line.Modifiers.Contains(PhysicianSystem.Left))
                {
                    draft.Change(Rule, "Cent left over when the amount for both sides was halved", Operation.Subtract, new TraceValue("Rounding difference", over, new StatedByRule(Rule)));
                }
            }
        }
    }
}

/// <summary>
/// Multiple procedure reductions, by the multiple procedure indicator (RVU file layout; Claims Processing Manual,
/// chapter 12, 40.6): surgeries and endoscopies, diagnostic imaging, therapy, and diagnostic cardiovascular and
/// ophthalmology services. Units of one code count as procedures too. Surgeries on one day rank together whatever their
/// session (40.6.A), except a return to the operating room for complications, which the complications rule alone prices
/// (40.4.C, and 40.6.D).
/// </summary>
internal sealed class MultipleProcedureRule(int position) : Adjustment
{
    private const string Surgery = "surgery";
    private const string Imaging = "imaging";
    private const string Therapy = "therapy";
    private const string Cardiovascular = "cardiovascular";
    private const string Ophthalmology = "ophthalmology";

    // The most surgeries ranked; later ones are paid by report.
    private const int Ranked = 5;

    // From this date of service, an office or outpatient visit billed with the modifier CMS names is ranked with the
    // same day's 0-day global surgeries (Transmittal R14071OTN, change request 14517).
    private static readonly DateOnly SameDayStart = new(2027, 1, 1);

    public override string Rule => PhysicianSystem.MultipleProcedures;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (SameDayVisit(line))
        {
            return encounter.Any(o => o.Line.Id != line.Line.Id && o.Line.DateOfService == line.Line.DateOfService && PhysicianLines.SamePractitioner(o, line) && ZeroDaySurgery(o))
                ? Key(line, Surgery)
                : null;
        }

        return Ranking(line) is { } rate && Category(rate) is { } category && !(category == Surgery && PaymentModifierRoles.Has(line, PaymentModifierRoles.ReturnToOperatingRoom))
            ? Key(line, category)
            : null;
    }

    // The row a line ranks by: that of a line with an amount, or a status C surgery whose contractor fee is missing. That
    // one has no amount, so the day's other surgeries are withheld with it rather than ranked without it (ENG-11).
    private static PhysicianRate? Ranking(LineContext line) =>
        PhysicianLines.Indicated(line) ?? (PhysicianSystem.RateOf(line) is { ContractorPriced: true, MultipleProcedure: "2" or "3" } rate ? rate : null);

    private static string Key(LineContext line, string category) =>
        $"{line.Line.DateOfService:yyyy-MM-dd}|{Billed(line, category)}|{category}{(category != Imaging ? string.Empty : OwnSession(line) is null ? $"|{line.Line.Session}" : $"|{line.Line.Session}|{line.Line.Id}")}";

    // Whose lines rank together: for therapy and for cardiovascular and ophthalmology tests the billing provider's, whichever
    // practitioner gave each (change requests 7050 and 7848), and a request is one billing provider's; else the practitioner's.
    private static string Billed(LineContext line, string category) =>
        category is Therapy or Cardiovascular or Ophthalmology ? (PhysicianLines.Assists(line) ? "assistant" : string.Empty) : PhysicianLines.Practitioner(line);

    /// <summary>
    /// The modifier that says an imaging service was in a session of its own: CMS takes the services of one day as one
    /// session "unless the provider has used" it, "in which case the reduction does not apply" (change request 7747).
    /// </summary>
    internal static string? OwnSession(LineContext line) =>
        PhysicianSystem.RateOf(line) is { } rate && Category(rate) == Imaging ? PaymentModifierRoles.On(line, PaymentModifierRoles.DistinctService) : null;

    /// <summary>
    /// From 2027, an office or outpatient visit, by the codes and modifier an Admin confirmed from CMS's instruction
    /// (ADR 0021): such a visit on the day of a 0-day global surgery of the same practitioner is ranked with it.
    /// </summary>
    internal static bool SameDayVisit(LineContext line) =>
        line.Line.DateOfService >= SameDayStart
        && line.Data.PaymentModifiers.TryGetValue(PaymentModifierRoles.SameDayVisitCodes, out var codes) && codes.Contains(line.Line.Code)
        && PaymentModifierRoles.Has(line, PaymentModifierRoles.SameDayVisitModifier);

    // When the 2027 reduction may apply and the visits or modifier CMS names are not confirmed: the modifier of a line
    // that may be such a visit, for every line whose amount the ranking could change, every possible visit and every
    // surgery the multiple surgery rules rank that day.
    private static string? Unsure(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (line.Line.DateOfService < SameDayStart || (Confirmed(line, PaymentModifierRoles.SameDayVisitCodes) && Confirmed(line, PaymentModifierRoles.SameDayVisitModifier)))
        {
            return null;
        }

        var day = encounter.Where(o => o.Line.DateOfService == line.Line.DateOfService && PhysicianLines.SamePractitioner(o, line)).ToList();
        if (!day.Any(ZeroDaySurgery) || day.FirstOrDefault(o => Doubt(o) is not null) is not { } visit)
        {
            return null;
        }

        return Doubt(line) is not null || (Surgical(line) && !PaymentModifierRoles.Has(line, PaymentModifierRoles.ReturnToOperatingRoom)) ? Doubt(visit) : null;

        static bool Confirmed(LineContext line, string role) => line.Data.PaymentModifiers.TryGetValue(role, out var listed) && listed.Count > 0;
    }

    // Of a line whose row has a visit's shape, the modifier that may make it a visit the 2027 reduction applies to: the
    // one paid apart from the global package, or a Level I modifier no Admin confirmed. Every visit R14071OTN names has
    // global period XXX and multiple procedure indicator 0 in the January 2027 relative value file (checked 2026-12-16).
    private static string? Doubt(LineContext line) =>
        PhysicianSystem.RateOf(line) is not { GlobalDays: "XXX", MultipleProcedure: "0" } ? null
        : PaymentModifierRoles.On(line, PaymentModifierRoles.SeparatePayment) ?? line.Line.Modifiers.FirstOrDefault(m => CodeShape.IsLevelOneModifier(m) && !PaymentModifierRoles.Confirmed(line, m));

    private static bool Surgical(LineContext line) => PhysicianSystem.RateOf(line)?.MultipleProcedure is "2" or "3";

    // A surgery the multiple surgery rules rank, with a global surgery indicator of 000 (R14071OTN, requirement 1).
    private static bool ZeroDaySurgery(LineContext line) =>
        Ranking(line) is { GlobalDays: "000", MultipleProcedure: "2" or "3" } && !PaymentModifierRoles.Has(line, PaymentModifierRoles.ReturnToOperatingRoom);

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        // Until the visits and modifier CMS names are confirmed, a visit paid apart from the global package cannot be told
        // from one the 2027 reduction applies to: neither it nor the 0-day surgery beside it is priced in full.
        if (Unsure(line, encounter) is { } modifier)
        {
            return new Reason(ReasonCodes.ModifierRuleUnconfirmed, ("modifier", modifier), ("field", "modifiers"));
        }

        // A single procedure, with nothing to rank against, is reduced by nothing and needs no share (ENG-11).
        if (Link(line, encounter) is not { } key || (line.Units <= 1 && !encounter.Any(o => o != line && Link(o, encounter) == key) && !RanksWithEarlier(line)))
        {
            return null;
        }

        // CMS ranks a visit with 0-day surgeries; with a surgery of another global period that day, its instruction does
        // not say how, so none of them is priced.
        var group = encounter.Where(o => Link(o, encounter) == key).ToList();
        if (group.Any(SameDayVisit) && group.Any(o => !SameDayVisit(o) && !ZeroDaySurgery(o)))
        {
            return new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the 2027 same-day reduction when a visit is billed with surgeries of more than one global period"));
        }

        if (SameDayVisit(line))
        {
            return PhysicianLines.Percent(line, "pfs-same-day-visit", "Share after the same-day reduction") is null ? PhysicianLines.NoParameter(line, "Share after the same-day reduction") : null;
        }

        // The diagnostic and therapy reductions take apart relative values, which a contractor's fee has none of.
        var category = Category(Ranking(line)!)!;
        if (category != Surgery && encounter.Any(o => Link(o, encounter) == key && PhysicianLines.ContractorPriced(o)))
        {
            return new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the multiple procedure reduction of a diagnostic or therapy service whose amount the Medicare contractor sets"));
        }

        // An endoscopy family is ranked by what its members add to the base: with a base the contractor prices, it has no
        // amount to rank against the encounter's other surgeries.
        if (category == Surgery && ContractorBaseFamily(encounter.Where(o => Link(o, encounter) == key).ToList()))
        {
            return new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the multiple procedure reduction of an endoscopy whose base amount the Medicare contractor sets"));
        }

        return Parameters(category).Where(p => line.Data.Policy.Find(p.Parameter, line.Day) is null).Select(p => PhysicianLines.NoParameter(line, p.Name)).FirstOrDefault();
    }

    // Whether the surgeries hold an endoscopy family whose base is status C, and another surgery besides.
    private static bool ContractorBaseFamily(List<LineContext> group) =>
        group.Select(o => PhysicianLines.Indicated(o) is { MultipleProcedure: "3", EndoscopyBase: { Length: > 0 } code } ? code : null).OfType<string>().Distinct().Any(code =>
        {
            var members = group.Where(o => o.Line.Code != code && PhysicianLines.Indicated(o)?.EndoscopyBase == code).ToList();
            var family = members.Count + group.Count(o => o.Line.Code == code);
            return (members.Count > 1 || (members.Count == 1 && family > 1)) && group.Count > family
                && group[0].Data.Physician.On(group[0].Day)?.Data.Find(code)?.ContractorPriced == true;
        });

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        if (linked.Any(d => SameDayVisit(d.Line)))
        {
            Surgeries(linked);
            return;
        }

        switch (Category(PhysicianLines.Indicated(linked[0].Line)!))
        {
            case Surgery:
                Surgeries(linked);
                break;
            case Therapy:
                Therapies(linked);
                break;
            case var category:
                Diagnostic(linked, category!);
                break;
        }
    }

    private static string? Category(PhysicianRate rate) => rate.MultipleProcedure switch
    {
        "2" or "3" => Surgery,
        "4" => Imaging,
        "5" => Therapy,
        "6" => Cardiovascular,
        "7" => Ophthalmology,
        _ => null,
    };

    private static (string Parameter, string Name)[] Parameters(string category) => category switch
    {
        Surgery => [("pfs-multiple-surgery", "Multiple surgery share")],
        Imaging => [("pfs-imaging-tc", "Imaging technical component share"), ("pfs-imaging-pc", "Imaging professional component share")],
        Therapy => [("pfs-therapy-pe", "Therapy practice expense share")],
        Cardiovascular => [("pfs-cardiovascular-tc", "Cardiovascular technical component share")],
        _ => [("pfs-ophthalmology-tc", "Ophthalmology technical component share")],
    };

    // Ranked by amount; of equal amounts, by charge, then as entered (chapter 12, 40.6.C.15).
    private static List<T> Rank<T>(IEnumerable<T> items, Func<T, decimal> amount, Func<T, Draft> draft) =>
        [.. items.Select((item, i) => (item, i)).OrderByDescending(x => amount(x.item)).ThenByDescending(x => draft(x.item).Line.Line.Charge ?? 0).ThenBy(x => x.i).Select(x => x.item)];

    // One procedure: a unit of a line, both lines of a bilateral pair, or an endoscopy family, with its amount. A visit
    // ranked with the surgeries (R14071OTN) is one too.
    private sealed record Procedure(IReadOnlyList<Draft> Drafts, decimal Amount, bool WholeLines, bool Visit = false);

    private static void Surgeries(IReadOnlyList<Draft> linked)
    {
        var encounter = linked.Select(d => d.Line).ToList();
        var share = PhysicianLines.Percent(linked[0].Line, "pfs-multiple-surgery", "Multiple surgery share")!;
        var procedures = new List<Procedure>();
        var done = new HashSet<Draft>();

        // Endoscopies with the same base form one family, paid before ranking with the rest (chapter 12, 40.6.C.13 and 14):
        // two members, counting each unit, or a member and its base. A base alone is no family, even where its row names
        // itself as the base.
        foreach (var family in linked.Where(d => Base(d) is not null).GroupBy(d => Base(d)!).Where(f => f.Where(d => d.Line.Line.Code != f.Key).Sum(d => (int)decimal.Ceiling(d.Line.Units)) switch
        {
            0 => false,
            1 => linked.Any(o => o.Line.Line.Code == f.Key),
            _ => true,
        }))
        {
            var members = linked.Where(d => Base(d) == family.Key || d.Line.Line.Code == family.Key).ToList();
            Endoscopies(members, family.Key);
            done.UnionWith(members);
            if (members.FirstOrDefault(d => d.Running is null) is { AllowedGap: { } gap })
            {
                // A family without the amount of one of its members has none to rank by: with other surgeries, none is ranked.
                if (linked.Any(d => !members.Contains(d)))
                {
                    foreach (var draft in linked)
                    {
                        draft.Incomplete(gap);
                    }
                }

                return;
            }

            procedures.Add(new Procedure(members, members.Sum(d => d.Running!.Value), true));
        }

        // Each unit of a visit is ranked by its own amount, as a surgery's is.
        foreach (var draft in linked.Where(d => SameDayVisit(d.Line)))
        {
            var units = (int)decimal.Ceiling(draft.Line.Units);
            procedures.AddRange(Enumerable.Repeat(new Procedure([draft], draft.Running!.Value / units, units == 1, true), units));
            done.Add(draft);
        }

        foreach (var draft in linked.Where(d => !done.Contains(d)))
        {
            if (PhysicianLines.OtherSide(draft.Line, encounter) is { } other && linked.FirstOrDefault(d => d.Line == other) is { } pair && !done.Contains(pair))
            {
                procedures.Add(new Procedure([draft, pair], draft.Running!.Value + pair.Running!.Value, true));
                done.UnionWith([draft, pair]);
            }
            else if (!done.Contains(draft))
            {
                // A bilateral line is one procedure, under indicator 3 too (RVU file layout); otherwise each unit is.
                var bilateral = draft.Trace.Steps.Any(s => s.Rule == PhysicianSystem.BilateralRule) || (PhysicianLines.Indicated(draft.Line)?.Bilateral == "3" && PhysicianLines.BothSides(draft.Line));
                var units = bilateral ? 1 : (int)decimal.Ceiling(draft.Line.Units);

                // One side whose other side is not ranked with it, as when that side lacks this rule's data, ranks as the pair it is half of.
                var half = draft.Trace.Steps.Any(s => s.Rule == PhysicianSystem.BilateralRule) && PhysicianLines.Side(draft.Line) is not null;
                var amount = half ? draft.Running!.Value * 2 : draft.Running!.Value / units;
                procedures.AddRange(Enumerable.Repeat(new Procedure([draft], amount, units == 1), units));
                done.Add(draft);
            }
        }

        var ranked = Rank(procedures, p => p.Amount, p => p.Drafts[0]);

        // With visits ranked in (R14071OTN): each visit but the highest-valued service is paid 20 percent less. A single
        // 0-day surgery below a single visit is too (requirement 1.1.4); with two or more surgeries, each pays half as usual.
        var visits = procedures.Count(p => p.Visit);
        var surgeries = procedures.Where(p => !p.Visit).ToList();
        var sameDay = visits > 0 ? PhysicianLines.Percent(linked[0].Line, "pfs-same-day-visit", "Share after the same-day reduction")! : null;
        // A surgery of two drafts is a bilateral pair or an endoscopy family; only the pair is one code (R14071OTN, 1.1.4).
        IReadOnlyList<Draft> lone = visits == 1 && ranked[0].Visit && surgeries is [{ WholeLines: true, Drafts: var only }]
            && (only is [_] || (only is [var right, var left] && PhysicianLines.OtherSide(right.Line, encounter)?.Line.Id == left.Line.Line.Id))
            ? only
            : [];

        // The sixth and later surgeries are counted among surgeries only: a visit has no multiple surgery indicator.
        var bySurgery = ranked.Where(p => !p.Visit).ToList();
        foreach (var draft in linked)
        {
            var places = ranked.Select((p, i) => (p, i)).Where(x => x.p.Drafts.Contains(draft)).Select(x => x.i).ToList();
            if (sameDay is not null && (SameDayVisit(draft.Line) || lone.Contains(draft)))
            {
                var lower = places.Count(i => i > 0);
                if (lower == 0)
                {
                    continue;
                }

                if (lower == places.Count && places.Count == 1)
                {
                    draft.Change(PhysicianSystem.SameDayReduction, "After the same-day reduction", Operation.Multiply, sameDay, true, [Place(places[0])]);
                }
                else
                {
                    ReduceUnits(draft, lower, sameDay, "same-day", PhysicianSystem.SameDayReduction);
                }

                continue;
            }

            if (bySurgery.Select((p, i) => (p, i)).Any(x => x.p.Drafts.Contains(draft) && x.i >= Ranked))
            {
                draft.Incomplete(new Reason(ReasonCodes.ByReport, ("why", "the sixth and later surgeries on a day")));
                continue;
            }

            var reduced = places.Count(i => i > 0);
            if (reduced == 0)
            {
                continue;
            }

            var procedure = ranked[places[0]];
            if (procedure.WholeLines)
            {
                draft.Change(PhysicianSystem.MultipleProcedures, "After the multiple surgery reduction", Operation.Multiply, share, true, [Place(places[0])]);
            }
            else
            {
                ReduceUnits(draft, reduced, share, "multiple surgery");
            }
        }
    }

    // The highest procedure pays in full; each other pays what it adds to the base, and the base alone nothing. Each unit
    // of a line is a procedure of its own, ranked by its own amount (chapter 12, 40.6.C).
    private static void Endoscopies(List<Draft> members, string baseCode)
    {
        static int Units(Draft d) => (int)decimal.Ceiling(d.Line.Units);
        var top = Rank(members.Where(d => d.Line.Line.Code != baseCode).SelectMany(d => Enumerable.Repeat(d, Units(d))), d => d.Running!.Value / Units(d), d => d).FirstOrDefault();
        var ranked = members.Where(d => d.Line.Line.Code != baseCode && Units(d) - (d == top ? 1 : 0) > 0).ToList();
        foreach (var draft in members.Where(d => d.Line.Line.Code == baseCode))
        {
            draft.Change(PhysicianSystem.MultipleProcedures, "Base endoscopy billed with others of its family", Operation.Multiply, new TraceValue("Share", 0, new StatedByRule(PhysicianSystem.MultipleProcedures), ValueFormat.Percent));
        }

        foreach (var draft in ranked)
        {
            var basis = BaseAmount(draft, baseCode);
            if (basis is null)
            {
                var line = draft.Line;
                draft.Incomplete(line.Data.Physician.On(line.Day)!.Data.Find(baseCode)?.ContractorPriced == true
                    ? new Reason(ReasonCodes.NotImplementedInRelease, ("what", "the multiple procedure reduction of an endoscopy whose base amount the Medicare contractor sets"))
                    : new Reason(ReasonCodes.ModifiersNotPublished, ("code", baseCode), ("modifiers", "no modifier"), ("field", "code")));
                continue;
            }

            var source = new StatedByRule(PhysicianSystem.MultipleProcedures);
            var units = Units(draft);
            var reduced = units - (draft == top ? 1 : 0);
            var unit = draft.Running!.Value / units;
            if (unit < basis.Value)
            {
                // A unit worth less than the base adds nothing: only the unit paid in full keeps its amount.
                var kept = draft == top ? draft.Trace.Add(PhysicianSystem.MultipleProcedures, "Amount for one unit", Operation.Divide, [draft.Running!, draft.Line.UnitsValue]) : new TraceValue("Least", 0, source);
                draft.Change(PhysicianSystem.MultipleProcedures, "Amount beyond the base endoscopy", Operation.LesserOf, kept);
                continue;
            }

            draft.Change(PhysicianSystem.MultipleProcedures, "Amount beyond the base endoscopy", Operation.Subtract,
                reduced == 1 ? basis : draft.Trace.Add(PhysicianSystem.MultipleProcedures, "Base amount for each unit not paid in full", Operation.Multiply, [basis, PhysicianLines.Count("Units", reduced, source)]));
        }
    }

    // One service for the diagnostic and therapy reductions: a unit of a line, or what the bilateral rule paid as one
    // code, either a line or an RT and LT pair, listed right side first. Under bilateral indicators 0 and 2 CMS pays the
    // two sides "100% of the fee schedule amount for a single code" and under 1 150 percent of it; under 3 each side is
    // paid in full as its own service (RVU file layout, bilateral surgery indicator; chapter 12, 40.7.C).
    private sealed record Service(IReadOnlyList<Draft> Drafts)
    {
        // One side whose other side is not ranked with it counts as the pair it is half of.
        public decimal Whole => Drafts is [var only] && Paired(only) ? 2 : 1;
    }

    private static bool Bilateral(Draft draft) => draft.Trace.Steps.Any(s => s.Rule == PhysicianSystem.BilateralRule);

    private static bool Paired(Draft draft) => Bilateral(draft) && PhysicianLines.Side(draft.Line) is not null;

    // How many services a line holds, and what one of them is of its amount: each unit, by default; a line the bilateral
    // rule paid as one code under indicators 0 to 2 is one service, and a line for both sides under 3 is two.
    private static (int Services, int Divisor) Shape(Draft draft)
    {
        var units = (int)decimal.Ceiling(draft.Line.Units);
        if (!Bilateral(draft) || PhysicianLines.Indicated(draft.Line) is not { } rate)
        {
            return (units, units);
        }

        return rate.Bilateral == "3" ? (2, 2) : (1, 1);
    }

    // How much of one code's amount one service of the line holds, when not all of it: 150 percent for both sides under
    // bilateral indicator 1, and half the amount for both sides on each line of an RT and LT pair.
    private static TraceValue? Times(Draft draft)
    {
        var line = draft.Line;
        if (!Bilateral(draft) || PhysicianLines.Indicated(line) is not { } rate || rate.Bilateral == "3")
        {
            return null;
        }

        var both = rate.Bilateral == "1" ? PhysicianLines.Percent(line, "pfs-bilateral", "Bilateral share")! : null;
        if (PhysicianLines.Side(line) is null)
        {
            return both;
        }

        var sides = PhysicianLines.Count("Sides", 2, new StatedByRule(PhysicianSystem.BilateralRule));
        return both is null
            ? new TraceValue("Share of one code for one side", 0.5m, new StatedByRule(PhysicianSystem.BilateralRule), ValueFormat.Percent)
            : draft.Trace.AddNumber(PhysicianSystem.MultipleProcedures, "Share of one code for one side", Operation.Divide, [both, sides], format: ValueFormat.Percent);
    }

    // The line's amount for one of its services.
    private static TraceValue PerService(Draft draft)
    {
        var (_, divisor) = Shape(draft);
        if (divisor == (int)decimal.Ceiling(draft.Line.Units))
        {
            return draft.Trace.Add(PhysicianSystem.MultipleProcedures, "Amount for one unit", Operation.Divide, [draft.Running!, draft.Line.UnitsValue]);
        }

        return divisor == 1
            ? draft.Running!
            : draft.Trace.Add(PhysicianSystem.MultipleProcedures, "Amount for one side", Operation.Divide, [draft.Running!, PhysicianLines.Count("Sides", divisor, new StatedByRule(PhysicianSystem.BilateralRule))]);
    }

    private static List<Service> Services(IReadOnlyList<Draft> linked)
    {
        var encounter = linked.Select(d => d.Line).ToList();
        var services = new List<Service>();
        var done = new HashSet<Draft>();
        foreach (var draft in linked)
        {
            if (!done.Add(draft))
            {
                continue;
            }

            if (Paired(draft) && PhysicianLines.OtherSide(draft.Line, encounter) is { } other && linked.FirstOrDefault(d => d.Line == other) is { } pair
                && Paired(pair) && done.Add(pair))
            {
                services.Add(new Service(PhysicianLines.Side(draft.Line) == PhysicianSystem.Right ? [draft, pair] : [pair, draft]));
                continue;
            }

            services.AddRange(Enumerable.Repeat(new Service([draft]), Shape(draft).Services));
        }

        return services;
    }

    // An RT and LT pair's reduction, worked out once for both sides on each side's trace, as LESS gives it: the right side
    // takes the rounded half and the left the rest, as the bilateral rule shares the payment (chapter 12, 40.7.C).
    private static void ReducePair(Service pair, Func<Draft, Draft, TraceValue> less, string name, bool units)
    {
        var (right, left) = (pair.Drafts[0], pair.Drafts[1]);
        var source = new StatedByRule(PhysicianSystem.MultipleProcedures);
        var share = right.Trace.Add(PhysicianSystem.MultipleProcedures, "This side's share of the reduction", Operation.Divide,
            [less(right, left), PhysicianLines.Count("Sides", 2, source)], true);
        var rest = left.Trace.Add(PhysicianSystem.MultipleProcedures, "This side's share of the reduction: what the right side's leaves", Operation.Subtract,
            [less(left, right), new TraceValue("The right side's share", share.Value, source)]);
        foreach (var (draft, mine) in new[] { (right, share), (left, rest) })
        {
            if (mine.Value == 0)
            {
                continue;
            }

            if (units)
            {
                draft.UnitReductions ??= new decimal[(int)decimal.Ceiling(draft.Line.Units)];
                draft.UnitReductions[0] += mine.Value;
            }

            draft.Change(PhysicianSystem.MultipleProcedures, $"After the {name} reduction", Operation.Subtract, mine);
        }
    }

    // Therapy: every service but the one with the highest practice expense pays half its practice expense (S8, 10.7; S11).
    private static void Therapies(IReadOnlyList<Draft> linked)
    {
        var services = Services(linked);
        var first = Rank(services, s => s.Drafts.Sum(d => PracticeExpense(d) * (Times(d)?.Value ?? 1)) * s.Whole, s => s.Drafts[0]).First();
        var source = new StatedByRule(PhysicianSystem.MultipleProcedures);
        foreach (var pair in services.Where(s => s.Drafts.Count == 2 && s != first))
        {
            ReducePair(pair, (draft, other) =>
            {
                var both = draft.Trace.Add(PhysicianSystem.MultipleProcedures, "Amount for both sides", Operation.Add, [draft.Running!, new TraceValue("Amount for the other side", other.Running!.Value, source)]);
                var reduced = TherapyReduced(draft);
                if (PhysicianLines.Indicated(draft.Line)!.Bilateral == "1")
                {
                    reduced = draft.Trace.Add(PhysicianSystem.MultipleProcedures, "Reduced amount for both sides", Operation.Multiply, [reduced, PhysicianLines.Percent(draft.Line, "pfs-bilateral", "Bilateral share")!], true);
                }

                return draft.Trace.Add(PhysicianSystem.MultipleProcedures, "Reduction for both sides", Operation.Subtract, [both, reduced]);
            }, "therapy", false);
        }

        foreach (var draft in linked.Where(d => !services.Any(s => s.Drafts.Count == 2 && s.Drafts.Contains(d))))
        {
            var reduced = services.Count(s => s.Drafts is [var only] && only == draft) - (first.Drafts is [var top] && top == draft ? 1 : 0);
            if (reduced == 0)
            {
                continue;
            }

            var perService = TherapyReduced(draft);
            if (Times(draft) is { } times)
            {
                perService = draft.Trace.Add(PhysicianSystem.MultipleProcedures, "Reduced amount for this line", Operation.Multiply, [perService, times], true);
            }

            var less = draft.Trace.Add(PhysicianSystem.MultipleProcedures, "Reduction for one unit", Operation.Subtract, [PerService(draft), perService]);
            draft.Change(PhysicianSystem.MultipleProcedures, "After the therapy reduction", Operation.Subtract, draft.Trace.Add(
                PhysicianSystem.MultipleProcedures, "Reduction", Operation.Multiply, [less, PhysicianLines.Count("Units reduced", reduced, source)], true));
        }
    }

    // One unit of a therapy line at the reduced practice expense.
    private static TraceValue TherapyReduced(Draft draft)
    {
        var line = draft.Line;
        var (release, rate, _, _) = PhysicianSystem.Find(line);
        var share = PhysicianLines.Percent(line, "pfs-therapy-pe", "Therapy practice expense share")!;
        var full = PhysicianSystem.Rvu(line, release!, rate!, draft.Setting == PhysicianSystem.Facility ? "Facility practice expense RVU" : "Non-facility practice expense RVU", PracticeExpense(draft), draft.Setting == PhysicianSystem.Facility ? "pe_facility" : "pe_nonfacility");
        var practice = draft.Trace.AddNumber(PhysicianSystem.MultipleProcedures, "Reduced practice expense RVU", Operation.Multiply, [full, share]);
        return PhysicianSystem.Amount(
            line,
            draft,
            PhysicianSystem.Rvu(line, release!, rate!, "Work RVU", rate!.Work, "work"),
            practice,
            PhysicianSystem.Rvu(line, release!, rate!, "Malpractice RVU", rate!.Malpractice, "malpractice"),
            PhysicianSystem.ConversionFactor(line, draft, release!, rate!)!,
            "Reduced amount for one unit",
            []);
    }

    // Diagnostic tests: the technical components rank apart from the professional ones (S9, S10).
    private static void Diagnostic(IReadOnlyList<Draft> linked, string category)
    {
        var line0 = linked[0].Line;
        var (technical, professional) = category switch
        {
            Imaging => (PhysicianLines.Percent(line0, "pfs-imaging-tc", "Imaging technical component share")!, PhysicianLines.Percent(line0, "pfs-imaging-pc", "Imaging professional component share")),
            Cardiovascular => (PhysicianLines.Percent(line0, "pfs-cardiovascular-tc", "Cardiovascular technical component share")!, null),
            _ => (PhysicianLines.Percent(line0, "pfs-ophthalmology-tc", "Ophthalmology technical component share")!, null),
        };

        // The day's lines of earlier claims in an uploaded file (EDI-14). CMS ranks the cardiovascular and ophthalmology
        // technical components across claims for the same beneficiary, billing provider and date (T1149, 7848.5). Imaging
        // it ranks for the same rendering physician and session (CR 7442), which the file does not give: said, not ranked.
        var earlier = Earlier(line0, category);
        if (category == Imaging)
        {
            if (earlier.Count > 0 && OwnSession(line0) is null)
            {
                var unseen = new Reason(ReasonCodes.ImagingLinkedUndetermined, ("lines", Named(earlier, true)));
                foreach (var draft in linked)
                {
                    draft.Unseen(PhysicianSystem.MultipleProcedures, unseen);
                }
            }

            earlier = [];
        }

        // One service in all has nothing to reduce, whatever its components.
        var services = Services(linked);
        if (services.Count + earlier.Sum(e => decimal.Ceiling(e.Line.Units)) <= 1)
        {
            return;
        }

        var found = linked.ToDictionary(d => d, Components);
        var before = earlier.Select(e => (e.Line, Technical: EarlierTechnical(linked[0], e.Context, e.Line))).ToList();
        if (found.Values.Any(p => p is null) || before.Any(e => e.Technical is null))
        {
            // Every line's rank depends on every other's technical component: none is reduced on a guess.
            var reason = new Reason(ReasonCodes.NotImplementedInRelease, ("what", "reducing several diagnostic tests of one day when CMS's file does not give the technical part of one of them on its own"));
            foreach (var draft in linked)
            {
                // A professional component alone is not reduced by the cardiovascular or ophthalmology reduction (T1149,
                // 7848.6): its amount stands whatever the others' rank.
                if (professional is null && found[draft] is { Technical.Value: 0 })
                {
                    continue;
                }

                draft.Incomplete(reason);
                draft.Unseen(PhysicianSystem.MultipleProcedures, reason, CheckStatus.Skipped);
            }

            return;
        }

        var parts = found.ToDictionary(p => p.Key, p => p.Value!.Value);
        decimal Technical(Service s) => s.Drafts.Sum(d => parts[d].Technical.Value) * s.Whole;
        decimal Professional(Service s) => s.Drafts.Sum(d => parts[d].Professional.Value) * s.Whole;
        var firstTechnical = Rank(services.Where(s => Technical(s) > 0), Technical, s => s.Drafts[0]).FirstOrDefault();

        // An earlier claim's line, priced first, keeps the full amount on a tie. Ranking below this claim's first, CMS
        // would reduce it instead; its estimate, made before this claim, is in full, as said on the line ranked first.
        var ranked = before.Where(e => e.Technical!.Value > 0).ToList();
        if (ranked.Count > 0)
        {
            if (firstTechnical is null || ranked.Max(e => e.Technical!.Value) >= Technical(firstTechnical))
            {
                firstTechnical = null;
            }
            else
            {
                foreach (var draft in firstTechnical.Drafts)
                {
                    draft.Unseen(PhysicianSystem.MultipleProcedures, new Reason(ReasonCodes.DiagnosticLinkedRankedLower, ("lines", Named([.. ranked.Select(e => e.Line)], false))));
                }
            }
        }

        var firstProfessional = Rank(services.Where(s => Professional(s) > 0), Professional, s => s.Drafts[0]).FirstOrDefault();
        foreach (var pair in services.Where(s => s.Drafts.Count == 2))
        {
            if (pair != firstTechnical)
            {
                ReducePair(pair, (draft, other) => Less(draft, other, p => p.Technical, technical, "Technical component"), "technical component", true);
            }

            if (professional is not null && pair != firstProfessional)
            {
                ReducePair(pair, (draft, other) => Less(draft, other, p => p.Professional, professional, "Professional component"), "professional component", true);
            }
        }

        foreach (var draft in linked.Where(d => !services.Any(s => s.Drafts.Count == 2 && s.Drafts.Contains(d))))
        {
            var count = services.Count(s => s.Drafts is [var only] && only == draft);
            var (tc, pc) = parts[draft];
            Reduce(draft, tc, count - (firstTechnical?.Drafts is [var t] && t == draft ? 1 : 0), technical, "technical component");
            if (professional is not null)
            {
                Reduce(draft, pc, count - (firstProfessional?.Drafts is [var p] && p == draft ? 1 : 0), professional, "professional component");
            }
        }

        // What reducing both sides' component takes off the pair, worked out on DRAFT's trace.
        TraceValue Less(Draft draft, Draft other, Func<(TraceValue Technical, TraceValue Professional), TraceValue> pick, TraceValue share, string name)
        {
            var source = new StatedByRule(PhysicianSystem.MultipleProcedures);
            var both = draft.Trace.Add(PhysicianSystem.MultipleProcedures, $"{name} for both sides", Operation.Add, [pick(parts[draft]), new TraceValue($"{name} for the other side", pick(parts[other]).Value, source)]);
            var kept = draft.Trace.Add(PhysicianSystem.MultipleProcedures, $"Reduced {name.ToLowerInvariant()} for both sides", Operation.Multiply, [both, share], true);
            return draft.Trace.Add(PhysicianSystem.MultipleProcedures, $"Reduction of the {name.ToLowerInvariant()} for both sides", Operation.Subtract, [both, kept]);
        }

        static void Reduce(Draft draft, TraceValue component, int reduced, TraceValue share, string name)
        {
            if (reduced <= 0 || component.Value == 0)
            {
                return;
            }

            var kept = draft.Trace.Add(PhysicianSystem.MultipleProcedures, $"Reduced {name} for one unit", Operation.Multiply, [component, share], true);
            var less = draft.Trace.Add(PhysicianSystem.MultipleProcedures, $"Reduction of the {name} for one unit", Operation.Subtract, [component, kept]);

            // The units it reduces are the line's last ones: the first is whole when the line ranks first. A line the
            // bilateral rule paid as one code, or as two sides on one unit, shares its reduction across its units.
            var units = (int)decimal.Ceiling(draft.Line.Units);
            draft.UnitReductions ??= new decimal[units];
            var (services, _) = Shape(draft);
            for (var i = 0; i < units; i++)
            {
                draft.UnitReductions[i] += services == units ? (i >= units - reduced ? less.Value : 0) : less.Value * reduced / units;
            }

            draft.Change(PhysicianSystem.MultipleProcedures, $"After the {name} reduction", Operation.Subtract, draft.Trace.Add(
                PhysicianSystem.MultipleProcedures, "Reduction", Operation.Multiply, [less, PhysicianLines.Count(services == units ? "Units reduced" : "Services reduced", reduced, new StatedByRule(PhysicianSystem.MultipleProcedures))]));
        }
    }

    // The day's lines of earlier claims for the same patient and billing provider in an uploaded file (EDI-14) that rank in
    // the category, each as this line would be at the same place and setting. An assistant's line is another provider's.
    private static List<(LinkedLine Line, LineContext Context)> Earlier(LineContext line, string category) =>
        [.. line.Linked
            .Where(l => l.DateOfService == line.Line.DateOfService)
            .Select(l => (Line: l, Context: line with { Line = line.Line with { Id = $"{l.Claim}.{l.Line}", Code = l.Code, Modifiers = l.Modifiers, Units = l.Units, Charge = null, SuppliedRate = null } }))
            .Where(e => Ranking(e.Context) is { } rate && Category(rate) == category && Billed(e.Context, category) == Billed(line, category))];

    private static bool RanksWithEarlier(LineContext line) =>
        Ranking(line) is { } rate && Category(rate) is Cardiovascular or Ophthalmology && Earlier(line, Category(rate)!).Count > 0;

    private static string Named(IReadOnlyList<LinkedLine> lines, bool first)
    {
        var named = string.Join(", ", lines.Select(l => $"claim {l.Claim} line {l.Line}"));
        return first ? char.ToUpperInvariant(named[0]) + named[1..] : named;
    }

    private static string Named(IReadOnlyList<(LinkedLine Line, LineContext Context)> lines, bool first) => Named([.. lines.Select(l => l.Line)], first);

    // The technical component of one unit of an earlier claim's line, from its rows at this line's place, setting and
    // factor; none for a professional component. Null when it cannot be told, as for a global-only code (indicator 4) with
    // several technical codes, one the contractor prices, or a global row with no TC row.
    private static TraceValue? EarlierTechnical(Draft draft, LineContext other, LinkedLine linked)
    {
        var (release, rate, modifier, problem) = PhysicianSystem.Find(other);
        if (problem is not null || release is null || rate is null)
        {
            return null;
        }

        var technicalOnly = modifier == PhysicianSystem.TechnicalComponent || (modifier.Length == 0 && rate.Pctc == "3");
        if (modifier.Length > 0 ? !technicalOnly : rate.Pctc == "2")
        {
            return new TraceValue("None", 0, new StatedByRule(PhysicianSystem.MultipleProcedures));
        }

        var row = technicalOnly ? rate : PhysicianLines.Technical(release.Data, other.Line.Code, rate);
        if (row is null || !PhysicianSystem.Priced.Contains(row.Status) || PhysicianSystem.ConversionFactor(draft.Line, draft, release, row) is not { } factor)
        {
            return null;
        }

        var name = $"claim {linked.Claim} line {linked.Line}";
        return OlderImagingRule.Reduced(other, draft, PhysicianSystem.Amount(
            draft.Line,
            draft,
            PhysicianSystem.Rvu(other, release, row, $"Technical component work RVU, {name}", row.Work, "work"),
            draft.Setting == PhysicianSystem.Facility
                ? PhysicianSystem.Rvu(other, release, row, $"Technical component facility practice expense RVU, {name}", row.PeFacility, "pe_facility")
                : PhysicianSystem.Rvu(other, release, row, $"Technical component non-facility practice expense RVU, {name}", row.PeNonfacility, "pe_nonfacility"),
            PhysicianSystem.Rvu(other, release, row, $"Technical component malpractice RVU, {name}", row.Malpractice, "malpractice"),
            factor,
            $"Technical component for one unit, {name}",
            []));
    }

    // The technical and professional components of one unit, by modifier, else by PC/TC indicator. A service billed whole
    // (indicator 1) is priced as its two components (S9). CR 7848 (Transmittal 1149) reduces the technical component of
    // technical-only codes (indicator 3) and takes a global-only code (indicator 4) as its professional-only and
    // technical-only codes. Null for one with several technical codes, for any other indicator or for a missing TC row.
    private static (TraceValue Technical, TraceValue Professional)? Components(Draft draft)
    {
        var line = draft.Line;
        var zero = new TraceValue("None", 0, new StatedByRule(PhysicianSystem.MultipleProcedures));
        var (release, rate, modifier, _) = PhysicianSystem.Find(line);
        var technicalOnly = modifier == PhysicianSystem.TechnicalComponent || (modifier.Length == 0 && rate!.Pctc == "3");
        var professionalOnly = modifier.Length > 0 ? !technicalOnly : rate!.Pctc == "2";
        var tc = technicalOnly || professionalOnly ? null : PhysicianLines.Technical(release!.Data, line.Line.Code, rate!);
        var factor = tc is null ? null : PhysicianSystem.ConversionFactor(line, draft, release!, tc);
        if (!technicalOnly && !professionalOnly && factor is null)
        {
            return null;
        }

        var unit = PerService(draft);
        if (technicalOnly)
        {
            return (unit, zero);
        }

        if (professionalOnly)
        {
            return (zero, unit);
        }

        var technical = OlderImagingRule.Reduced(line, draft, PhysicianLines.TechnicalUnit(draft, release!, tc!, factor!));
        if (Times(draft) is { } times)
        {
            technical = draft.Trace.Add(PhysicianSystem.MultipleProcedures, "Technical component for this line", Operation.Multiply, [technical, times]);
        }

        technical = draft.Trace.Add(PhysicianSystem.MultipleProcedures, "Technical component for one unit", Operation.LesserOf, [technical, unit]);
        return (technical, draft.Trace.Add(PhysicianSystem.MultipleProcedures, "Professional component for one unit", Operation.Subtract, [unit, technical]));
    }

    private static decimal PracticeExpense(Draft draft) =>
        PhysicianLines.Priced(draft.Line) is { } rate ? draft.Setting == PhysicianSystem.Facility ? rate.PeFacility : rate.PeNonfacility : 0;

    private static string? Base(Draft draft) => PhysicianLines.Indicated(draft.Line) is { MultipleProcedure: "3", EndoscopyBase: { Length: > 0 } code } ? code : null;

    // The base endoscopy's amount, at the same place, setting and factor.
    private static TraceValue? BaseAmount(Draft draft, string code)
    {
        var line = draft.Line;
        var release = line.Data.Physician.On(line.Day)!;
        if (release.Data.Find(code) is not { } rate || !PhysicianSystem.Priced.Contains(rate.Status) || PhysicianSystem.ConversionFactor(line, draft, release, rate) is not { } factor)
        {
            return null;
        }

        return PhysicianSystem.Amount(
            line,
            draft,
            PhysicianSystem.Rvu(line, release, rate, "Base endoscopy work RVU", rate.Work, "work"),
            draft.Setting == PhysicianSystem.Facility
                ? PhysicianSystem.Rvu(line, release, rate, "Base endoscopy facility practice expense RVU", rate.PeFacility, "pe_facility")
                : PhysicianSystem.Rvu(line, release, rate, "Base endoscopy non-facility practice expense RVU", rate.PeNonfacility, "pe_nonfacility"),
            PhysicianSystem.Rvu(line, release, rate, "Base endoscopy malpractice RVU", rate.Malpractice, "malpractice"),
            factor,
            "Base endoscopy amount",
            []);
    }

    private static void ReduceUnits(Draft draft, int reduced, TraceValue share, string name, string rule = PhysicianSystem.MultipleProcedures)
    {
        var unit = draft.Trace.Add(rule, "Amount for one unit", Operation.Divide, [draft.Running!, draft.Line.UnitsValue]);
        var kept = draft.Trace.Add(rule, $"Reduced amount for one unit, by the {name} reduction", Operation.Multiply, [unit, share], true);
        var less = draft.Trace.Add(rule, "Reduction for one unit", Operation.Subtract, [unit, kept]);
        draft.Change(rule, $"After the {name} reduction", Operation.Subtract, draft.Trace.Add(
            rule, "Reduction", Operation.Multiply, [less, PhysicianLines.Count("Units reduced", reduced, new StatedByRule(rule))]));
    }

    private static TraceFact Place(int index) => new("Rank by amount", (index + 1).ToString(CultureInfo.InvariantCulture), new StatedByRule(PhysicianSystem.MultipleProcedures));
}

/// <summary>
/// The OPPS imaging cap (Deficit Reduction Act of 2005, section 5102(b)): the lesser of the fee schedule amount and the
/// same formula with the OPPS practice expense and malpractice values, after the multiple procedure reduction (S10).
/// </summary>
internal sealed class ImagingCapRule(int position) : Adjustment
{
    public override string Rule => PhysicianSystem.ImagingCap;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) => PhysicianLines.Priced(line) is { } rate && rate.Opps.Caps ? line.Line.Id : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            var line = draft.Line;
            var (release, rate, modifier, _) = PhysicianSystem.Find(line);
            var qualifying = draft.Qualifying == true ? release!.Data.Qualifying(line.Line.Code, modifier) : null;
            if (draft.Qualifying == true && qualifying is null)
            {
                continue;
            }

            var opps = qualifying?.Opps ?? rate!.Opps;
            var row = qualifying?.Row ?? rate!.Row;
            var facility = draft.Setting == PhysicianSystem.Facility;
            var practice = new TraceValue(
                facility ? "OPPS facility practice expense RVU" : "OPPS non-facility practice expense RVU",
                facility ? opps.PeFacility : opps.PeNonfacility,
                PhysicianSystem.Source(line, release!, row, facility ? "opps_pe_facility" : "opps_pe_nonfacility"),
                ValueFormat.Number);
            var malpractice = new TraceValue("OPPS malpractice RVU", opps.Malpractice, PhysicianSystem.Source(line, release!, row, "opps_malpractice"), ValueFormat.Number);
            var unit = PhysicianSystem.Amount(
                line, draft, PhysicianSystem.Rvu(line, release!, rate!, "Work RVU", rate!.Work, "work"), practice, malpractice, PhysicianSystem.ConversionFactor(line, draft, release!, rate!)!, "OPPS amount for one unit", []);
            if (draft.UnitReductions is { } reductions && reductions.Any(r => r > 0))
            {
                // Each service after its reduction is compared with the OPPS amount, then the lesser amounts are added
                // (CR 7848, requirement 7848.14: "first apply the MPPR, compare the reduced amount with the OPPS cap").
                var source = new StatedByRule(PhysicianSystem.MultipleProcedures);
                var whole = draft.Trace.Add(Rule, "Amount for one unit before the multiple procedure reduction", Operation.Divide,
                    [draft.Trace.Add(Rule, "Amount before the multiple procedure reduction", Operation.Add, [draft.Running!, new TraceValue("Multiple procedure reductions", reductions.Sum(), source)]), line.UnitsValue]);
                var parts = reductions.GroupBy(r => r).OrderBy(g => g.Key).Select(g =>
                {
                    var one = g.Key == 0 ? whole : draft.Trace.Add(Rule, "Reduced amount for one unit", Operation.Subtract, [whole, new TraceValue("Reduction for one unit", g.Key, source)]);
                    var lesser = draft.Trace.Add(Rule, "Lesser of the unit's amount and the OPPS amount", Operation.LesserOf, [one, unit]);
                    return draft.Trace.Add(Rule, "For these units", Operation.Multiply, [lesser, PhysicianLines.Count("Units", g.Count(), source)], true);
                }).ToList();
                var capped = parts.Count == 1 ? parts[0] : draft.Trace.Add(Rule, "Units each at the lesser amount", Operation.Add, parts);
                draft.Change(Rule, "Lesser of the fee schedule amount and the OPPS amount, unit by unit", Operation.LesserOf, capped);
                continue;
            }

            var cap = line.Units == 1 ? unit : draft.Trace.Add(Rule, "OPPS amount", Operation.Multiply, [unit, line.UnitsValue], true);
            draft.Change(Rule, "Lesser of the fee schedule amount and the OPPS amount", Operation.LesserOf, cap);
        }
    }
}

/// <summary>
/// Assistants at surgery billed with AS, for physician assistants, nurse practitioners and clinical nurse specialists:
/// 16 percent of the surgical amount, to which the practitioner's 85 percent then applies (Claims Processing Manual,
/// chapter 12, 20.4.3, 110.2 and 120.1). The assistant at surgery indicator says whether Medicare pays one.
/// </summary>
internal sealed class AssistantRule(int position) : Adjustment
{
    internal const string Modifier = "AS";

    public override string Rule => PhysicianSystem.AssistantRule;

    public override int Position => position;

    /// <summary>
    /// AS, for a physician assistant, nurse practitioner or clinical nurse specialist; or a modifier an Admin confirmed
    /// for an assistant at surgery (ADR 0021), for a physician, paid 16 percent too (chapter 12, 20.4.3).
    /// </summary>
    internal static string? ModifierOf(LineContext line) =>
        line.Line.Modifiers.Contains(Modifier) ? Modifier : PaymentModifierRoles.On(line, PaymentModifierRoles.AssistantAtSurgery);

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        ModifierOf(line) is not null && PhysicianLines.Indicated(line) is not null ? line.Line.Id : null;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (Link(line, encounter) is null)
        {
            return null;
        }

        return PhysicianLines.Percent(line, "pfs-assistant", "Assistant at surgery share") is null ? PhysicianLines.NoParameter(line, "Assistant at surgery share") : null;
    }

    /// <summary>What is wrong with the line's assistant modifier, if anything.</summary>
    internal static Reason? Invalid(LineContext line)
    {
        if (ModifierOf(line) is not { } modifier || PhysicianLines.Indicated(line) is not { } rate)
        {
            return null;
        }

        if (modifier == Modifier && line.Line.ProviderType is { } type && type is not (ProviderType.PhysicianAssistant or ProviderType.NursePractitioner or ProviderType.ClinicalNurseSpecialist))
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {Modifier}"), ("problem", "it is for a physician assistant, nurse practitioner or clinical nurse specialist"), ("field", "modifiers"));
        }

        if (modifier != Modifier && line.Line.ProviderType is { } other && other != ProviderType.Physician)
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {modifier}"), ("problem", $"it is for a physician who assists; other practitioners use {Modifier}"), ("field", "modifiers"));
        }

        return rate.Assistant == "9"
            ? new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {modifier}"), ("problem", "CMS says the concept of an assistant at surgery does not apply to this code"), ("field", "modifiers"))
            : null;
    }

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            var line = draft.Line;
            var indicator = PhysicianLines.Indicated(line)!.Assistant;
            if (indicator == "1")
            {
                draft.Trace.Add(Rule, "Estimated Medicare payment", Operation.Take, [new TraceValue("Assistant at surgery for this procedure", 0, new StatedByRule(Rule))]);
                draft.NotPaid(new Reason(ReasonCodes.MedicareDoesNotPay, ("status", "the law bars paying an assistant at surgery for this procedure")));
                continue;
            }

            if (indicator == "0")
            {
                draft.Label(new Reason(ReasonCodes.AssistantDocumentation));
            }

            draft.Change(Rule, "Amount for an assistant at surgery", Operation.Multiply, PhysicianLines.Percent(line, "pfs-assistant", "Assistant at surgery share")!, true);
        }
    }
}

/// <summary>
/// Shares of the global surgical package (Claims Processing Manual, chapter 12, 40.4.B and C), by the modifiers an Admin
/// confirmed (ADR 0021): preoperative care only, surgical care only (which includes preoperative care), postoperative
/// care only, and a return to the operating room for complications, paid its intraoperative share. Each multiplies the
/// fee schedule amount by the relative value file's percentages and rounds to the nearest cent.
/// </summary>
internal sealed class GlobalShareRule(int position) : Adjustment
{
    private static readonly string[] Split = [PaymentModifierRoles.PreoperativeOnly, PaymentModifierRoles.SurgicalCareOnly, PaymentModifierRoles.PostoperativeOnly];

    public override string Rule => PhysicianSystem.GlobalSurgery;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        PhysicianLines.Indicated(line) is not null && (Returns(line) is not null || SplitModifiers(line).Count > 0) ? line.Line.Id : null;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (Link(line, encounter) is null)
        {
            return null;
        }

        return PhysicianLines.Indicated(line)!.Shares is null ? PhysicianLines.NoParameter(line, "Shares of the global surgical package") : null;
    }

    /// <summary>What is wrong with the line's split care or return modifiers, if anything.</summary>
    internal static Reason? Invalid(LineContext line)
    {
        if (PhysicianLines.Indicated(line) is not { } rate)
        {
            return null;
        }

        var split = SplitModifiers(line);
        if (Returns(line) is { } returns && split.Count > 0)
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", "The set of modifiers"), ("problem", $"enter either {returns} or {string.Join(", ", split)}"), ("field", "modifiers"));
        }

        // Codes without a postoperative period have no shares: split care does not apply (40.4.B).
        return split.Count > 0 && rate.Shares is { } shares && shares.Preoperative + shares.Intraoperative + shares.Postoperative == 0
            ? new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {split[0]}"), ("problem", $"split care does not apply to a code with global period {rate.GlobalDays}"), ("field", "modifiers"))
            : null;
    }

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            var line = draft.Line;
            var (release, rate, _, _) = PhysicianSystem.Find(line);
            var shares = rate!.Shares!;
            TraceValue Share(string name, decimal value, string field) => new(name, value, PhysicianSystem.Source(line, release!, rate.Row, field), ValueFormat.Percent);

            if (Returns(line) is { } returns)
            {
                // A procedure without shares, such as one with a "000" global period, is paid in full (40.4.C).
                if (shares.Intraoperative == 0)
                {
                    draft.Label(new Reason(ReasonCodes.ReturnFullValue));
                    continue;
                }

                draft.Change(Rule, $"Intraoperative share, for a return to the operating room ({returns})", Operation.Multiply, Share("Intraoperative share", shares.Intraoperative, "intra_op"), true);
                continue;
            }

            // Surgical care only is paid its preoperative and intraoperative shares together (40.4.B).
            var parts = new List<TraceValue>();
            if (Has(line, PaymentModifierRoles.PreoperativeOnly) || Has(line, PaymentModifierRoles.SurgicalCareOnly))
            {
                parts.Add(Share("Preoperative share", shares.Preoperative, "pre_op"));
            }

            if (Has(line, PaymentModifierRoles.SurgicalCareOnly))
            {
                parts.Add(Share("Intraoperative share", shares.Intraoperative, "intra_op"));
            }

            if (Has(line, PaymentModifierRoles.PostoperativeOnly))
            {
                parts.Add(Share("Postoperative share", shares.Postoperative, "post_op"));
                draft.Label(new Reason(ReasonCodes.PostoperativeShared));
            }

            var share = parts is [var one] ? one : draft.Trace.AddNumber(Rule, "Share of the global surgical package", Operation.Add, parts, format: ValueFormat.Percent);
            draft.Change(Rule, $"Amount for split care ({string.Join(", ", SplitModifiers(line))})", Operation.Multiply, share, true);
        }
    }

    private static string? Returns(LineContext line) => PaymentModifierRoles.On(line, PaymentModifierRoles.ReturnToOperatingRoom);

    private static bool Has(LineContext line, string role) => PaymentModifierRoles.Has(line, role);

    private static List<string> SplitModifiers(LineContext line) => [.. Split.Select(r => PaymentModifierRoles.On(line, r)).OfType<string>().Distinct()];
}

/// <summary>
/// Two surgeons and surgical teams (Claims Processing Manual, chapter 12, 40.8.C), by the modifiers an Admin confirmed
/// (ADR 0021) and the co-surgeons and team surgery indicators: each of two surgeons is paid 62.5 percent of the fee
/// schedule amount under indicator 2, and under 1 with documentation; under 0, only the first claim is paid, in full.
/// A team is priced by report, so such a line has no amount (see <see cref="PhysicianSystem"/>).
/// </summary>
internal sealed class CoSurgeryRule(int position) : Adjustment
{
    public override string Rule => PhysicianSystem.CoSurgeons;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        PhysicianLines.Indicated(line) is not null && (Co(line) is not null || Team(line) is not null) ? line.Line.Id : null;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (Link(line, encounter) is null)
        {
            return null;
        }

        var rate = PhysicianLines.Indicated(line)!;
        return Co(line) is not null && rate.CoSurgeons is "1" or "2" && PhysicianLines.Percent(line, "pfs-co-surgeons", "Co-surgeon share") is null
            ? PhysicianLines.NoParameter(line, "Co-surgeon share")
            : null;
    }

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            var line = draft.Line;
            var rate = PhysicianLines.Indicated(line)!;
            var indicator = Co(line) is not null ? rate.CoSurgeons : rate.Team;
            if (indicator == "0")
            {
                draft.Label(new Reason(ReasonCodes.SurgeonsFirstClaim));
                continue;
            }

            if (indicator == "1")
            {
                draft.Label(new Reason(ReasonCodes.CoSurgeryDocumentation));
            }

            draft.Change(Rule, $"Amount for each of two surgeons ({Co(line)})", Operation.Multiply, PhysicianLines.Percent(line, "pfs-co-surgeons", "Co-surgeon share")!, true);
        }
    }

    /// <summary>What is wrong with the line's co-surgeon or team modifier, if anything.</summary>
    internal static Reason? Invalid(LineContext line)
    {
        if (PhysicianLines.Indicated(line) is not { } rate || (Co(line) is null && Team(line) is null))
        {
            return null;
        }

        if (Co(line) is { } co && Team(line) is { } team)
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", "The set of modifiers"), ("problem", $"enter only one of {co}, {team}"), ("field", "modifiers"));
        }

        return (Co(line) is not null ? rate.CoSurgeons : rate.Team) == "9"
            ? new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {Co(line) ?? Team(line)}"), ("problem", "CMS says the concept of co-surgeons or a team does not apply to this code"), ("field", "modifiers"))
            : null;
    }

    private static string? Co(LineContext line) => PaymentModifierRoles.On(line, PaymentModifierRoles.CoSurgeons);

    internal static string? Team(LineContext line) => PaymentModifierRoles.On(line, PaymentModifierRoles.TeamSurgeons);
}

/// <summary>Practitioners other than physicians are paid a share of the physician amount (ADJ-01; Claims Processing Manual, chapter 12, 110 to 250).</summary>
internal sealed class PractitionerRule(int position) : Adjustment
{
    public override string Rule => PhysicianSystem.Practitioner;

    public override int Position => position;

    /// <summary>Who provided the service: as entered, or a nonphysician practitioner when AS says so.</summary>
    public static ProviderType Of(LineContext line) =>
        line.Line.ProviderType ?? (line.Line.Modifiers.Contains(AssistantRule.Modifier) ? ProviderType.PhysicianAssistant : CriticalAccess.Practitioner(line)?.Type ?? ProviderType.Physician);

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        PhysicianSystem.RateOf(line) is not null && Of(line) != ProviderType.Physician ? line.Line.Id : null;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) =>
        Link(line, encounter) is not null && Share(line) is null ? PhysicianLines.NoParameter(line, "Practitioner's share") : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            var facts = draft.Line.Line.ProviderType is null && !draft.Line.Line.Modifiers.Contains(AssistantRule.Modifier) && CriticalAccess.Practitioner(draft.Line) is { } named
                ? [new TraceFact("Practitioner", $"{named.Words}, by modifier {named.Modifier}", new EntrySource("modifiers"))]
                : draft.Line.Line.ProviderType is null
                ? [new TraceFact("Practitioner", $"physician assistant, nurse practitioner or clinical nurse specialist, by modifier {AssistantRule.Modifier}", new EntrySource("modifiers"))]
                : new[] { new TraceFact("Practitioner", PhysicianSystem.ProviderName(draft.Line.Line.ProviderType.Value), new EntrySource("providerType")) };
            draft.Change(Rule, "Amount for the practitioner", Operation.Multiply, Share(draft.Line)!, true, facts);
        }
    }

    private static TraceValue? Share(LineContext line) => Of(line) switch
    {
        ProviderType.PhysicianAssistant or ProviderType.NursePractitioner or ProviderType.ClinicalNurseSpecialist => PhysicianLines.Percent(line, "pfs-practitioner-npp", "Practitioner's share"),
        ProviderType.CertifiedNurseMidwife => PhysicianLines.Percent(line, "pfs-practitioner-cnm", "Practitioner's share"),
        ProviderType.ClinicalSocialWorker => PhysicianLines.Percent(line, "pfs-practitioner-csw", "Practitioner's share"),
        ProviderType.ClinicalPsychologist => PhysicianLines.Percent(line, "pfs-practitioner-cp", "Practitioner's share"),
        ProviderType.MarriageAndFamilyTherapist => PhysicianLines.Percent(line, "pfs-practitioner-mft", "Practitioner's share"),
        _ => PhysicianLines.Percent(line, "pfs-practitioner-mhc", "Practitioner's share"),
    };
}

/// <summary>
/// A provider who does not participate is paid 95 percent (Claims Processing Manual, chapter 12, 20.4.1); on a claim
/// that is not assigned, the patient can be charged up to the limiting charge, 115 percent of that (chapter 1, 30.3.12).
/// </summary>
internal sealed class ParticipationRule(int position) : Adjustment
{
    public override string Rule => PhysicianSystem.ParticipationRule;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        line.Line.Participation is Participation.NonParticipating or Participation.NonAssigned || CriticalAccess.SaysNonParticipating(line) ? line.Line.Id : null;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) =>
        Link(line, encounter) is null ? null
        : PhysicianLines.Percent(line, "pfs-nonparticipating", "Share for a provider who does not participate") is null ? PhysicianLines.NoParameter(line, "Share for a provider who does not participate")
        : line.Line.Participation == Participation.NonAssigned && PhysicianLines.Percent(line, "pfs-limiting-charge", "Limiting charge share") is null ? PhysicianLines.NoParameter(line, "Limiting charge share")
        : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            var line = draft.Line;
            draft.Change(Rule, "Amount for a provider who does not participate", Operation.Multiply, PhysicianLines.Percent(line, "pfs-nonparticipating", "Share for a provider who does not participate")!, true);
            if (line.Line.Participation != Participation.NonAssigned || draft.Running is not { } amount)
            {
                continue;
            }

            var limiting = draft.Trace.Add(PhysicianSystem.Limiting, "Limiting charge", Operation.Multiply, [amount, PhysicianLines.Percent(line, "pfs-limiting-charge", "Limiting charge share")!], true);
            draft.LimitingCharge = limiting.Value;
            draft.Ceiling = line.Line.Charge is > 0 and var charge
                ? draft.Trace.Add(PhysicianSystem.Limiting, "Most the patient can owe", Operation.LesserOf, [limiting, new TraceValue("Charge", charge, new EntrySource("charge"))])
                : limiting;
            draft.Label(new Reason(ReasonCodes.LimitingCharge, ("amount", limiting.Value.ToString("$0.00", CultureInfo.InvariantCulture))));
        }
    }
}

/// <summary>
/// The global surgical package (Claims Processing Manual, chapter 12, 40.1 and 40.4): a surgery's amount pays for the
/// surgeon's visits from the day before a major surgery (global period 090), or the day of a minor one (000 or 010),
/// through its postoperative period, and for other services related to it. A visit billed with a modifier for separate
/// payment (40.4) is paid apart. Diagnostic tests are not in the package (40.1.B). Breaking B sees only the lines entered:
/// a visit it can tell, one of the office and outpatient visits an Admin confirmed from CMS's same-day instruction
/// (ADR 0062), entered with such a surgery of the same practitioner, is left unpriced, as part of the package; whether a
/// surgery on an earlier claim covers a line needs claims history.
/// </summary>
internal sealed class GlobalPackageRule(int position) : Adjustment
{
    public override string Rule => PhysicianSystem.GlobalPackage;

    public override int Position => position;

    public override Reason? Unseen => new(ReasonCodes.RequiresClaimHistory);

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        PhysicianSystem.RateOf(line) is { } rate && !Diagnostic(rate) && Surgeries(line, encounter).Count == 0 ? line.Line.Id : null;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) =>
        PhysicianSystem.RateOf(line) is { } rate && !Diagnostic(rate) && Surgeries(line, encounter) is { Count: > 0 } surgeries
            ? new Reason(ReasonCodes.InGlobalPackage, ("lines", Reason.Lines(surgeries.Select(s => s.Line.Id))))
            : null;

    // A diagnostic test, by its PC/TC indicator (1 to 4, the diagnostic tests and their components) or its diagnostic
    // multiple procedure indicator (RVU file layout).
    private static bool Diagnostic(PhysicianRate rate) => rate.Pctc is "1" or "2" or "3" or "4" || rate.MultipleProcedure is "4" or "6" or "7";

    // For a visit an Admin confirmed, without a modifier for separate payment (or the 2027 same-day modifier, which is
    // one): the surgeries entered by the same practitioner whose package holds its date (40.1.E).
    private static List<LineContext> Surgeries(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (!line.Data.PaymentModifiers.TryGetValue(PaymentModifierRoles.SameDayVisitCodes, out var visits) || !visits.Contains(line.Line.Code)
            || PaymentModifierRoles.Has(line, PaymentModifierRoles.SeparatePayment) || PaymentModifierRoles.Has(line, PaymentModifierRoles.SameDayVisitModifier))
        {
            return [];
        }

        var day = line.Line.DateOfService;
        return [.. encounter.Where(o => o.Line.Id != line.Line.Id && PhysicianLines.SamePractitioner(o, line) && PhysicianSystem.RateOf(o)?.GlobalDays switch
        {
            "000" => day == o.Line.DateOfService,
            "010" => day >= o.Line.DateOfService && day <= o.Line.DateOfService.AddDays(10),
            "090" => day >= o.Line.DateOfService.AddDays(-1) && day <= o.Line.DateOfService.AddDays(90),
            _ => false,
        })];
    }
}

/// <summary>
/// The therapy KX modifier threshold (Claims Processing Manual, chapter 5, 10.2 and 10.3): above the year's threshold of
/// a beneficiary's therapy expenses, claims need the KX modifier, and targeted medical review starts at a higher one.
/// Both count earlier claims, so a therapy service (multiple procedure indicator 5) is only partly checked.
/// </summary>
internal sealed class TherapyThresholdRule(int position) : Adjustment
{
    public override string Rule => PhysicianSystem.TherapyThreshold;

    public override int Position => position;

    public override Reason? Unseen => new(ReasonCodes.RequiresClaimHistory);

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        PhysicianSystem.RateOf(line)?.MultipleProcedure == "5" ? line.Line.Id : null;
}
