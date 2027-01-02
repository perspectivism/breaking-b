using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>One line of an <see cref="Evaluation"/>.</summary>
internal sealed class EvaluatedLine(LineRequest request, DateBasis basis)
{
    public LineRequest Request => request;

    public DateBasis Basis => basis;

    /// <summary>Why there is no estimate at all.</summary>
    public Reason? Gap { get; set; }

    /// <summary>Whether the code set for the date of service is missing, so validity on it is unknown.</summary>
    public bool Unverified { get; set; }

    public List<Draft> Drafts { get; set; } = [];

    public IEnumerable<Reason> Gaps => Gap is null ? Drafts.SelectMany(d => d.Gaps) : [Gap];

    /// <summary>Whether every base input is there (ENG-11). An input the caller can still enter is no gap in the data.</summary>
    public bool HasBase => Gap is null && Drafts.Any(d => d.HasBase || d.FeeGap!.Code is ReasonCodes.LinesConflict or ReasonCodes.MissingInput);

    /// <summary>Whether another date's data could fill a gap.</summary>
    public bool NeedsAnotherDate => Gaps.Any(g => g.Definition.AnotherDate);

    /// <summary>Whether the data supports the full result.</summary>
    public bool HasAll => HasBase && !NeedsAnotherDate;

    /// <summary>Whether nothing of it can take part in cost sharing.</summary>
    public bool LeftOut => Gap is not null || Drafts.All(d => d.Running is null && d.PaysNothing is null);
}

/// <summary>How to evaluate: the dates and rates that are not the default.</summary>
internal sealed record EvaluationOptions
{
    public static EvaluationOptions Default { get; } = new();

    /// <summary>By line, the reference date to use instead of the date of service.</summary>
    public IReadOnlyDictionary<string, DateOnly> ReferenceDates { get; init; } = FrozenDictionary<string, DateOnly>.Empty;

    /// <summary>The lines to leave out, and why.</summary>
    public IReadOnlyDictionary<string, Reason> LeftOut { get; init; } = FrozenDictionary<string, Reason>.Empty;

    /// <summary>
    /// By line, the days to see it on beside the others, and why it has no estimate: the rules across lines count it as on a
    /// date with rates, and only the reason is shown (ENG-12). A line priced on one of the days has it beside it on that day,
    /// any other on the first.
    /// </summary>
    public IReadOnlyDictionary<string, (IReadOnlyList<DateOnly> Days, Reason Why)> Beside { get; init; } = FrozenDictionary<string, (IReadOnlyList<DateOnly>, Reason)>.Empty;

    /// <summary>The lines to price with the rate supplied for them.</summary>
    public IReadOnlySet<string> Supplied { get; init; } = FrozenSet<string>.Empty;
}

/// <summary>An encounter worked out one way, before it is presented.</summary>
internal sealed class Evaluation
{
    // HCPCS pricing indicators that leave the price to the contractor: 13 and 57 "price established by
    // carriers", 22 the same for laboratory tests, 45 customized equipment, 46 "carrier priced"
    // (HCPCS record layout in the October 2026 file).
    private static readonly FrozenSet<string> ContractorPriced = new[] { "13", "22", "45", "46", "57" }.ToFrozenSet();

    private readonly IReadOnlyList<PaymentSystem> _systems;
    private readonly Snapshot _data;
    private readonly EvaluationOptions _options;
    private readonly IReadOnlyList<LineRequest> _claim;
    private readonly IReadOnlyList<LinkedLine> _linked;
    private readonly IReadOnlyList<HeldLine> _heldOut;
    private readonly DateOnly? _day;

    private Evaluation(IReadOnlyList<PaymentSystem> systems, PricingRequest request, Snapshot data, EvaluationOptions options, DateOnly? day)
    {
        (_systems, _data, _options, _claim, _linked, _heldOut, _day) = (systems, data, options, request.Lines, request.Linked, request.HeldOut, day);
        Lines = [.. request.Lines.Select(Start)];
    }

    public IReadOnlyList<EvaluatedLine> Lines { get; private set; }

    public static Evaluation Of(IReadOnlyList<PaymentSystem> systems, PricingRequest request, Snapshot data, EvaluationOptions? options = null)
    {
        options ??= EvaluationOptions.Default;

        // Lines priced on different earlier days each have the lines without an estimate beside them on their own day.
        var days = options.ReferenceDates.Values.Distinct().ToList();
        var evaluation = Across(systems, request, data, options, days.Count == 1 ? days[0] : null);
        if (days.Count > 1 && (options.Beside.Count > 0 || options.LeftOut.Count > 0))
        {
            var on = days.ToDictionary(d => d, d => Across(systems, request, data, options, d).Lines.ToDictionary(l => l.Request.Id));
            evaluation.Lines = [.. evaluation.Lines.Select(l => options.ReferenceDates.TryGetValue(l.Request.Id, out var day) ? on[day][l.Request.Id] : l)];
        }

        // A line that keeps its date of service is paid what it is with the whole claim on that date, where that is known: a
        // line beside it that moved to an earlier day may be paid otherwise there, and would no longer count.
        var kept = evaluation.Lines.Where(l => !l.Basis.Provisional && l.Drafts.Count > 0).ToList();
        if (days.Count > 0 && kept.Count > 0)
        {
            Replace(kept, Across(systems, request, data, EvaluationOptions.Default, null), _ => true);
        }

        // One that goes with a line on another earlier day is paid what it is with both on its own day, where that is known.
        foreach (var apart in evaluation.Lines.Where(l => days.Count > 1 && l.Basis.Provisional && l.Drafts.Exists(Withheld)).GroupBy(l => l.Basis.Day).ToList())
        {
            var together = options.ReferenceDates.ToDictionary(r => r.Key, r => request.Lines.Any(l => l.Id == r.Key && l.DateOfService > apart.Key) ? apart.Key : r.Value);
            Replace(apart, Across(systems, request, data, options with { ReferenceDates = together }, apart.Key), Withheld);
        }

        static bool Withheld(Draft draft) => draft.Gaps.Any(g => g.Code == ReasonCodes.NoCommonDate);

        static void Replace(IEnumerable<EvaluatedLine> lines, Evaluation other, Func<Draft, bool> which)
        {
            var known = other.Lines.SelectMany(l => l.Drafts).Where(d => !d.Gaps.Any()).ToDictionary(Key);
            foreach (var line in lines)
            {
                line.Drafts = [.. line.Drafts.Select(d => which(d) ? known.GetValueOrDefault(Key(d), d) : d)];
            }
        }

        static (string, PaymentSystem, bool, string?, bool?) Key(Draft d) => (d.Line.Line.Id, d.System, d.Line.ForHospital, d.Setting, d.Qualifying);

        foreach (var draft in evaluation.Lines.SelectMany(l => l.Drafts).Where(d => d.Denied is null && (d.System is not PhysicianSystem || d.Line.ForHospital)))
        {
            if (request.Withheld.TryGetValue(draft.Line.Line.Id, out var why))
            {
                draft.Unavailable(why);
            }
        }

        CostSharing.Apply(evaluation.Lines, request);
        evaluation.Lines = [.. evaluation.Lines.Select(evaluation.Shown)];
        return evaluation;
    }

    // The lines with the rules across them, for the lines priced on one earlier day, or for all.
    private static Evaluation Across(IReadOnlyList<PaymentSystem> systems, PricingRequest request, Snapshot data, EvaluationOptions options, DateOnly? day)
    {
        var evaluation = new Evaluation(systems, request, data, options, day);

        foreach (var draft in evaluation.Lines.SelectMany(l => l.Drafts))
        {
            if (CoverageModifiers.Denial(draft.System, draft.Line.Line) is { } denial)
            {
                draft.Deny(denial.Reason, denial.Owes);
            }

            if (OtherState(draft) is { } other)
            {
                draft.Label(other);
            }
        }

        // Claims processing applies the coding edits before pricing across lines: a denied line is in no other rule.
        CodingEdits.Apply(evaluation.Lines, data, request);
        var refused = evaluation.Refused();
        var elsewhere = evaluation.Elsewhere();
        foreach (var claim in evaluation.Lines.SelectMany(l => l.Drafts).Where(d => d.Denied is null).GroupBy(d => (d.System, d.Line.ForHospital)))
        {
            var (system, hospital) = claim.Key;
            Adjust([.. claim], evaluation.Encounter(system, hospital), Of(refused), Of(elsewhere));

            IReadOnlyList<LineContext> Of(IReadOnlyList<LineContext> lines) => [.. lines.Where(system.Applies).SelectMany(system.Parts).Where(l => l.ForHospital == hospital)];
        }

        return evaluation;
    }

    // Medicare prices by the ZIP code (chapter 1, 10.1.1), so a state entered beside it changes nothing: said where CMS
    // lists the ZIP code in another state and the amount depends on the place (GEO-04).
    private static Reason? OtherState(Draft draft) =>
        draft.Geography == Geography.Local && draft.Line is { Line: { Zip: { } zip, State: { } entered, Cbsa: null, Ccn: null } line } context
            && context.Data.Places.On(context.Day)?.Data.FindByFiveDigits(zip[..5]) is { } place && place.State != entered
            ? new Reason(ReasonCodes.ZipStateDiffers, ("zip", zip[..5]), ("found", place.State), ("entered", entered), ("field", "zip"))
            : null;

    /// <summary>Whether a code or modifier of the line is known not to be valid on a day; null when all are.</summary>
    /// <remarks>
    /// The code set is HCPCS Level II (CODE-02), so it cannot show that a Level I code or modifier is unknown: the
    /// payment systems' own files, which list Level I rows only under a license (CPT-02, CPT-09), decide those. CMS's code
    /// file leaves out the dental codes too: under the ADA license (CPT-11) the fee schedule's files decide them, and
    /// without it they are not used.
    /// </remarks>
    public static Reason? Invalid(LineRequest line, CodeSet codes, DateOnly day, bool dental)
    {
        if (VisitComplexityRule.Replaced(line.Code, day) is { } replaced)
        {
            return replaced;
        }

        var check = codes.Check(line.Code, day);
        if (check == CodeValidity.Unknown && CodeShape.IsDental(line.Code))
        {
            return dental ? null : new Reason(ReasonCodes.DentalContentDisabled, ("code", line.Code), ("field", "code"));
        }

        if (check is not CodeValidity.Valid and var code && !(code == CodeValidity.Unknown && CodeShape.IsLevelOne(line.Code)))
        {
            var entry = codes.Codes.GetValueOrDefault(line.Code);
            return code switch
            {
                CodeValidity.NotYet => new Reason(ReasonCodes.CodeNotYet, ("code", line.Code), ("day", Reason.Day(entry!.Added))),
                CodeValidity.Ended => new Reason(ReasonCodes.CodeEnded, ("code", line.Code), ("day", Reason.Day(entry!.LastDay!.Value))),
                _ => new Reason(ReasonCodes.CodeUnknown, ("code", line.Code), ("date", Reason.Day(day)), ("field", "code")),
            };
        }

        foreach (var modifier in line.Modifiers.Where(m => !AmbulanceSystem.IsTrip(line.Code, m)))
        {
            var entry = codes.Modifiers.GetValueOrDefault(modifier);
            switch (codes.CheckModifier(modifier, day))
            {
                case CodeValidity.NotYet:
                    return new Reason(ReasonCodes.ModifierNotYet, ("modifier", modifier), ("day", Reason.Day(entry!.Added)), ("field", "modifiers"));
                case CodeValidity.Ended:
                    return new Reason(ReasonCodes.ModifierEnded, ("modifier", modifier), ("day", Reason.Day(entry!.LastDay!.Value)), ("field", "modifiers"));
                case CodeValidity.Unknown when !CodeShape.IsLevelOneModifier(modifier):
                    return new Reason(ReasonCodes.ModifierUnknown, ("modifier", modifier), ("date", Reason.Day(day)), ("field", "modifiers"));
                default:
                    break;
            }
        }

        return null;
    }

    /// <summary>The lines that share a date basis because a rule links them, directly or through others (ENG-09).</summary>
    public IReadOnlyList<IReadOnlyList<EvaluatedLine>> LinkedSets()
    {
        var set = Lines.ToDictionary(l => l.Request.Id, l => l.Request.Id);
        foreach (var group in Groups())
        {
            var all = Encounter(group[0].System, group[0].Line.ForHospital);
            foreach (var adjustment in group[0].System.Adjustments)
            {
                foreach (var linked in all.Select(l => (l.Line.Id, Key: adjustment.Link(l, all))).Where(l => l.Key is not null).GroupBy(l => l.Key))
                {
                    var joined = linked.Select(l => set[l.Id]).ToHashSet();
                    foreach (var id in set.Where(s => joined.Contains(s.Value)).Select(s => s.Key).ToList())
                    {
                        set[id] = joined.First();
                    }
                }
            }
        }

        return [.. Lines.GroupBy(l => set[l.Request.Id]).Select(g => g.ToList())];
    }

    // Rules see every line of the system, whatever its setting or status. Each combination of setting and status that
    // the totals show (Alternatives) is worked out from start to finish over every line's estimate that it counts: an
    // estimate on itself in its own combination, on a copy taken before any rule in each other one. Where a copy ends
    // different, the estimate depends on the setting or status of a linked line that was not entered.
    private static void Adjust(IReadOnlyList<Draft> drafts, IReadOnlyList<LineContext> all, IReadOnlyList<LineContext> refused, IReadOnlyList<LineContext> elsewhere)
    {
        var lines = drafts.GroupBy(d => d.Line.Line.Id).ToList();
        var settings = Alternatives.Settings(lines, d => d.Setting);
        var statuses = Alternatives.Statuses(lines, d => d.Qualifying);
        (string?, bool?) Own(Draft d) => (settings.Contains(d.Setting) ? d.Setting : settings[0], statuses.Contains(d.Qualifying) ? d.Qualifying : statuses[0]);
        var runs =
            (from setting in settings
             from status in statuses
             select lines
                 .Select(line => line.FirstOrDefault(d =>
                     Alternatives.Fits(d, line, o => o.Setting, setting) && Alternatives.Fits(d, line, o => o.Qualifying, status)))
                 .OfType<Draft>()
                 .Select(d => (Draft: d, Run: Own(d) == (setting, status) ? d : d.Shadow()))
                 .ToList()).ToList();
        var order = all.Select((line, index) => (line.Line.Id, index)).ToDictionary(l => l.Id, l => l.index);
        var adjustments = drafts[0].System.Adjustments.OrderBy(a => a.Position).ToList();
        foreach (var run in runs)
        {
            foreach (var adjustment in adjustments)
            {
                Adjust(adjustment, [.. run.Select(r => r.Run)], all, order, refused, elsewhere);
            }
        }

        var open = lines.Where(l => l.Count() > 1).Select(l => l.Key).ToHashSet();
        foreach (var (draft, copies) in runs.SelectMany(r => r).Where(r => r.Draft != r.Run).GroupBy(r => r.Draft, r => r.Run).Select(g => (g.Key, g.ToList())))
        {
            // The amounts the patient's share comes from must agree; what the charge is compared with only explains.
            var amounts = copies.Any(c => c.Running?.Value != draft.Running?.Value || c.Ceiling?.Value != draft.Ceiling?.Value);
            if (!amounts && copies.All(c => c.BeforeCap == draft.BeforeCap && c.LimitingCharge == draft.LimitingCharge))
            {
                continue;
            }

            var linked = all
                .Where(l => l.Line.Id != draft.Line.Line.Id && open.Contains(l.Line.Id)
                    && adjustments.Any(a => a.Link(draft.Line, all) is { } key && a.Link(l, all) == key))
                .Select(l => l.Line.Id)
                .ToList();
            var reason = new Reason(ReasonCodes.DependsOnLines, ("lines", Reason.Lines(linked.Count > 0 ? linked : open.Where(id => id != draft.Line.Line.Id))));
            if (!amounts)
            {
                draft.Unsettle(reason);
                draft.Label(reason);
            }
            else if (draft.Running is not null)
            {
                draft.Depends(reason);
            }
            else
            {
                draft.Label(reason);
            }
        }
    }

    // One rule over one alternative's estimates. Linked estimates are taken in the order the lines were entered, which
    // breaks the rules' remaining ties the same way in every alternative.
    private static void Adjust(Adjustment adjustment, IReadOnlyList<Draft> group, IReadOnlyList<LineContext> all, Dictionary<string, int> order, IReadOnlyList<LineContext> refused, IReadOnlyList<LineContext> elsewhere)
    {
        var links = new List<(Draft Draft, string Key)>();
        foreach (var draft in group.Where(d => adjustment.Dates.Contains(d.Line.Day)).OrderBy(d => order[d.Line.Line.Id]))
        {
            if (adjustment.Lacks(draft.Line, all) is { } lacks)
            {
                draft.Incomplete(lacks);
                draft.Check(adjustment.Rule, CheckStatus.Skipped, lacks.Definition.AnotherDate ? new Reason(ReasonCodes.NoDatasetForDateOrSetting) : lacks, Draft.AfterFee);
            }
            else if (adjustment.Link(draft.Line, all) is { } key)
            {
                links.Add((draft, key));
            }
            else if (adjustment.Assumes(draft.Line, all) is { } assumes)
            {
                draft.Check(adjustment.Rule, CheckStatus.Skipped, assumes, Draft.AfterFee);
            }
        }

        foreach (var linked in links.GroupBy(l => l.Key, l => l.Draft))
        {
            // A line on another earlier day that goes with these on theirs would change them there.
            var apart = elsewhere.Any(o => linked.All(d => d.Line.Line.Id != o.Line.Id) && linked.Any(d => d.Line.Basis == o.Basis) && adjustment.Dates.Contains(o.Day) && adjustment.Link(o, all) == linked.Key);
            Apply(adjustment, [.. linked], [.. refused.Where(r => adjustment.Link(r, all) == linked.Key).Select(r => r.Line.Id).Distinct()], apart, all);
        }
    }

    private static void Apply(Adjustment adjustment, List<Draft> linked, List<string> refused, bool apart, IReadOnlyList<LineContext> all)
    {
        var missing = linked.Where(d => d.Running is null && d.PaysNothing is null).ToList();

        // Only lines with an amount are estimated as of a date: one without is why, whatever the day it was looked up on.
        if (linked.Except(missing).Select(d => d.Line.Basis.ReferenceDate).Distinct().Count() > 1)
        {
            Withhold(linked, new Reason(ReasonCodes.NoCommonDate));
        }
        else if (missing.Count > 0 || refused.Count > 0)
        {
            Withhold(linked.Except(missing), Reason.LinkedUnavailable(missing.Select(d => d.Line.Line.Id).Concat(refused)));
        }
        else if (apart)
        {
            Withhold(linked, new Reason(ReasonCodes.NoCommonDate));
        }
        else
        {
            // Where Medicare pays nothing for any of them, such as a clinician's part that a hospital is paid for, there is
            // nothing to change.
            if (linked.Exists(d => d.Running is not null))
            {
                adjustment.Apply([.. linked.Where(d => d.Running is not null)], all);
            }

            foreach (var draft in linked)
            {
                var (unseen, status) = draft.UnseenBy(adjustment.Rule) is { } own
                    ? (own.Reason, own.Status)
                    : (adjustment.Unseen, adjustment.Unseen is null ? CheckStatus.Checked : CheckStatus.PartiallyChecked);
                draft.Check(adjustment.Rule, status, unseen, unseen is null ? [] : Draft.AfterFee);
            }
        }

        void Withhold(IEnumerable<Draft> drafts, Reason reason)
        {
            foreach (var draft in drafts)
            {
                if (adjustment.StandsAlone(draft.Line))
                {
                    draft.Check(adjustment.Rule, CheckStatus.Checked);
                    continue;
                }

                draft.Incomplete(reason);
                draft.Check(adjustment.Rule, CheckStatus.Skipped, reason, Draft.AfterFee);
            }
        }
    }

    // Lines refused for a modifier that is not valid on the date: still billed with their code, so a rule that links one
    // with priced lines leaves those without an amount rather than priced as if it were not there (ENG-11).
    private List<LineContext> Refused()
    {
        // Seen on the days the others are priced on as well as on its own, which a line that earlier rates leave out has no
        // rates for: what it is there decides which of them it goes with.
        var earlier = (_day is { } day ? [day] : _options.ReferenceDates.Values.Distinct()).Select(d => new DateBasis(d, true)).ToList();
        return [.. Lines
            .Where(l => l.Gap?.Code is ReasonCodes.ModifierUnknown or ReasonCodes.ModifierUnknownBefore or ReasonCodes.ModifierNotYet or ReasonCodes.ModifierEnded && l.Drafts.Count == 0)
            .SelectMany(l => (_options.LeftOut.ContainsKey(l.Request.Id) && earlier.Count > 0 ? earlier : [l.Basis, .. earlier])
                .Select(b => new LineContext(l.Request, b, _data) { Claim = _claim, Linked = _linked, HeldOut = _heldOut }))];
    }

    // Lines priced on different earlier days, each as it is on the others' days: one can go with another on that one's day and
    // not on its own, such as a service Medicare pays a clinician for only from the later of the two.
    private List<LineContext> Elsewhere()
    {
        var days = _options.ReferenceDates.Values.Distinct().ToList();
        return days.Count < 2 ? [] :
        [
            .. from line in Lines
               where _options.ReferenceDates.ContainsKey(line.Request.Id) && line.Drafts.Any(d => d.Denied is null)
               from day in days
               where day != line.Basis.Day && day < line.Request.DateOfService
               select new LineContext(line.Request, new DateBasis(day, true), _data) { Claim = _claim, Linked = _linked, HeldOut = _heldOut },
        ];
    }

    // A line seen beside the others only has its reason.
    private EvaluatedLine Shown(EvaluatedLine line) =>
        _options.Beside.TryGetValue(line.Request.Id, out var beside)
            ? new EvaluatedLine(line.Request, new DateBasis(line.Request.DateOfService, false)) { Gap = beside.Why }
            : line;

    // Every line one payment system prices, once each, that no coding edit denies. What it pays a hospital and what it pays
    // the clinician are on two claims, whose rules never see each other's lines (PS-04).
    private List<LineContext> Encounter(PaymentSystem system, bool hospital) =>
        [.. Lines.SelectMany(l => l.Drafts).Where(d => d.System == system && d.Line.ForHospital == hospital && d.Denied is null).Select(d => d.Line).DistinctBy(l => l.Line.Id)];

    // The estimates that adjustments see together.
    private IEnumerable<IReadOnlyList<Draft>> Groups() =>
        Lines.SelectMany(l => l.Drafts).GroupBy(d => (d.System, d.Line.ForHospital, d.Setting, d.Qualifying)).Select(g => g.ToList());

    private EvaluatedLine Start(LineRequest request)
    {
        var basis = _options.ReferenceDates.TryGetValue(request.Id, out var reference) ? new DateBasis(reference, true)
            : _options.Beside.TryGetValue(request.Id, out var beside) ? new DateBasis(_day is { } day && beside.Days.Contains(day) ? day : beside.Days[0], true)
            : new DateBasis(request.DateOfService, false);
        var line = new EvaluatedLine(request, basis);
        if (_options.LeftOut.TryGetValue(request.Id, out var why))
        {
            line.Gap = why;
            return line;
        }

        var codes = _data.Codes.On(basis.Day)?.Data;
        line.Gap = codes is null ? _data.Missing(_data.Codes, basis.Day) : Invalid(request, codes, basis.Day, _data.DentalContent);
        if (basis.Provisional)
        {
            var then = _data.Codes.On(request.DateOfService)?.Data;
            line.Unverified = then is null;

            // Without a code set for the date of service, the earlier one can still say that the code or a modifier ended before it.
            var known = then ?? (line.Gap is null ? codes : null);
            line.Gap = (known is null ? null : Invalid(request, known, request.DateOfService, _data.DentalContent)) ?? line.Gap;
        }

        if (line.Gap is null)
        {
            Estimate(line, new LineContext(request, basis, _data) { Claim = _claim, Linked = _linked, HeldOut = _heldOut });
        }

        // "Not on any list" is only known once every list is in (ENG-14).
        if (line.Gap?.Code is ReasonCodes.CodeUnknown or ReasonCodes.ModifierUnknown or ReasonCodes.NoPaymentSystem
            && _data.LoadingOf(_systems.SelectMany(s => s.BaseDatasets).ToHashSet(StringComparer.Ordinal), basis.Day) is { Count: > 0 } left)
        {
            line.Gap = Snapshot.StillLoading(string.Join(", ", left));
        }

        return line;
    }

    private void Estimate(EvaluatedLine line, LineContext context)
    {
        var supplied = _options.Supplied.Contains(context.Line.Id) ? context.Line.SuppliedRate : null;
        line.Drafts.AddRange(
            from system in _systems
            where system.Id == supplied?.System || system.Applies(context)
            from part in system.Parts(context)
            from setting in system.Settings(part)
            from qualifying in system.Qualifying(part)
            select Estimate(system, setting, qualifying, part, system.Id == supplied?.System ? supplied : null));

        if (line.Drafts.Count == 0)
        {
            line.Gap = context.Code?.Pricing is { } pricing && ContractorPriced.Contains(pricing) && !HospitalsOwn(context)
                ? new Reason(ReasonCodes.ContractorPriced)
                : _systems.Where(s => s.PaidAtCost is null || !CriticalAccess.At(context)).Select(s => s.NoData(context)).FirstOrDefault(r => r is not null) ?? Unlisted(context);
        }
    }

    // At a critical access hospital, a service the hospital list pays or packages is the hospital's own, such as a clinic
    // visit or an imaging drug, whoever prices it elsewhere.
    private static bool HospitalsOwn(LineContext context) =>
        CriticalAccess.At(context) && OppsSystem.RowOf(context) is { } own && OppsSystem.IsHospitals(own.Indicator);

    // A code that only a facility setting's payment system lists and pays, such as a hospital clinic visit, asks for that
    // setting rather than saying no fee schedule lists it (PS-04, WS-03). One that system lists but does not pay an amount
    // for, such as an inpatient procedure or a packaged service, says so in any setting. Status indicators A and Y are
    // paid under other fee schedules, so they leave the general reason.
    private Reason Unlisted(LineContext context)
    {
        if (HospitalsOwn(context))
        {
            return CriticalAccess.AtCost("its own services");
        }

        var ascOn = _systems.OfType<AscSystem>().Any();
        var oppsOn = _systems.OfType<OppsSystem>().Any();
        // A paid row, or one the contractor prices, asks for the setting; so does such a row in an earlier release when no
        // release covers the date, since the setting then says what data is missing. Statuses come from the date's own
        // release only.
        var ascRow = ascOn ? AscSystem.RateOf(context) : null;
        var ascListed = (ascRow ?? (ascOn ? AscSystem.ListedRate(context) : null)) is { } asc && (AscSystem.Paid(asc) || AscSystem.ByContractorOnly(asc));
        var oppsRow = oppsOn ? OppsSystem.RowOf(context) : null;
        (string Setting, string Place, string Choice)[] settings =
        [
            .. ascListed ? [(AscSystem.Setting, "an ambulatory surgical center", "Ambulatory surgical center")] : Array.Empty<(string, string, string)>(),
            .. oppsRow is { } opps && OppsSystem.Priced.Contains(opps.Indicator) ? [(OppsSystem.Setting, "a hospital outpatient department", "Hospital outpatient")] : Array.Empty<(string, string, string)>(),
        ];
        settings = [.. settings.Where(s => s.Setting != context.Line.Setting)];
        if (settings.Length > 0)
        {
            return new Reason(
                context.Line.Setting is null ? ReasonCodes.SettingNeeded : ReasonCodes.SettingNotListed,
                ("code", context.Line.Code),
                ("settings", string.Join(" or ", settings.Select(s => s.Place))),
                ("choice", string.Join(" or ", settings.Select(s => s.Choice))),
                ("field", "setting"));
        }

        // Each facility list that has the code without an amount of its own says what it gives the code.
        string[] statuses =
        [
            .. oppsRow is { Indicator: not ("A" or "Y") } listed && !OppsSystem.Priced.Contains(listed.Indicator)
                ? [$"The hospital outpatient list gives it {OppsSystem.StatusText(listed.Indicator)}."] : Array.Empty<string>(),
            .. ascRow is { } unpaid && !AscSystem.Paid(unpaid) && !AscSystem.ByContractorOnly(unpaid)
                ? [$"The ambulatory surgical center list gives it {AscSystem.StatusText(unpaid.Indicator)}."] : Array.Empty<string>(),
        ];
        return statuses.Length > 0
            ? new Reason(ReasonCodes.FacilityListOnly, ("code", context.Line.Code), ("statuses", string.Join(" ", statuses)))
            : new Reason(ReasonCodes.NoPaymentSystem, ("code", context.Line.Code));
    }

    private static Draft Estimate(PaymentSystem system, string? setting, bool? qualifying, LineContext context, SuppliedRate? supplied)
    {
        var draft = new Draft(system, setting, context, qualifying);
        system.Check(context, draft);
        if (Unimplemented(system, context.Line) is { } change)
        {
            draft.Unavailable(change);
        }
        else if (CriticalAccess.At(context) && system.PaidAtCost is { } own)
        {
            draft.Unavailable(CriticalAccess.AtCost(own));
        }
        else if (!system.ReadsLevelOneModifiers && context.Line.Modifiers.FirstOrDefault(m => CodeShape.IsLevelOneModifier(m) && !system.IsNeutral(context, m)) is { } modifier)
        {
            draft.Unavailable(new Reason(ReasonCodes.ModifierRuleUnconfirmed, ("modifier", modifier), ("field", "modifiers")));
        }
        else if (context.Line.CountsMinutes is { } minutes && minutes != system.CountsMinutes && (minutes || system.UsesUnits(context)))
        {
            // Minutes are never priced as units, nor units as minutes. Anesthesia paid without its time takes either.
            draft.Unavailable(new Reason(
                ReasonCodes.InputInvalid, ("input", "The line's count"), ("problem", minutes ? "it is in minutes, and only anesthesia is paid by the minute" : "it is not in minutes, and anesthesia is paid by the minute"), ("field", "units")));
        }
        else if (supplied is not null)
        {
            draft.RateSource = new RateSource(supplied.Finding is null ? RateOrigin.User : RateOrigin.WebLookup, null, supplied.Finding, supplied.Verified);
            draft.Geography = Geography.Local;
            draft.Label(new Reason(ReasonCodes.SuppliedRate));
            system.Calculate(context, draft, draft.Trace.Add(CommonRules.SuppliedRate, "Supplied rate", Operation.Take, [new TraceValue("Supplied rate", supplied.Amount, new SuppliedSource(supplied))]));
        }
        else if (system.FindRate(context, draft) is { } rate)
        {
            system.Calculate(context, draft, rate);
        }

        return draft is { HasBase: false, FeeGap: null } ? throw new InvalidOperationException($"{system.Id} gave neither an amount nor a reason.") : draft;
    }

    /// <summary>A method that applies on the date of service and that this version does not calculate.</summary>
    internal static Reason? Unimplemented(PaymentSystem system, LineRequest line) =>
        system.MethodChanges.FirstOrDefault(m => !m.Implemented && m.From <= line.DateOfService) is { } change
            ? new Reason(ReasonCodes.NotImplementedInRelease, ("what", change.What))
            : null;
}
