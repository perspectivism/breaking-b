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

    public List<Draft> Drafts { get; } = [];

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

    private Evaluation(IReadOnlyList<PaymentSystem> systems, IReadOnlyList<LineRequest> lines, Snapshot data, EvaluationOptions options)
    {
        (_systems, _data, _options) = (systems, data, options);
        Lines = [.. lines.Select(Start)];
    }

    public IReadOnlyList<EvaluatedLine> Lines { get; }

    public static Evaluation Of(IReadOnlyList<PaymentSystem> systems, PricingRequest request, Snapshot data, EvaluationOptions? options = null)
    {
        var evaluation = new Evaluation(systems, request.Lines, data, options ?? EvaluationOptions.Default);
        foreach (var group in evaluation.Groups())
        {
            Adjust(group);
        }

        foreach (var draft in evaluation.Lines.SelectMany(l => l.Drafts))
        {
            Edit(draft);
        }

        CostSharing.Apply(evaluation.Lines, request);
        return evaluation;
    }

    /// <summary>Whether a code or modifier of the line is known not to be valid on a day; null when all are.</summary>
    public static Reason? Invalid(LineRequest line, CodeSet codes, DateOnly day)
    {
        if (codes.Check(line.Code, day) is not CodeValidity.Valid and var code)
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
                case CodeValidity.Unknown:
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
            var all = group.Select(d => d.Line).ToList();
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

    private static void Adjust(IReadOnlyList<Draft> group)
    {
        var all = group.Select(d => d.Line).ToList();
        foreach (var adjustment in group[0].System.Adjustments.OrderBy(a => a.Position))
        {
            var links = new List<(Draft Draft, string Key)>();
            foreach (var draft in group.Where(d => adjustment.Dates.Contains(d.Line.Day)))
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
                Apply(adjustment, [.. linked]);
            }
        }
    }

    private static void Apply(Adjustment adjustment, List<Draft> linked)
    {
        var missing = linked.Where(d => d.Running is null && d.PaysNothing is null).ToList();
        if (linked.Select(d => d.Line.Basis.ReferenceDate).Distinct().Count() > 1)
        {
            Withhold(linked, new Reason(ReasonCodes.NoCommonDate));
        }
        else if (missing.Count > 0)
        {
            var ids = string.Join(", ", missing.Select(d => d.Line.Line.Id));
            Withhold(linked.Except(missing), new Reason(ReasonCodes.LinkedLineUnavailable, ("lines", ids)));
        }
        else
        {
            adjustment.Apply([.. linked.Where(d => d.Running is not null)]);
            var unseen = adjustment.Unseen;
            linked.ForEach(d => d.Check(adjustment.Rule, unseen is null ? CheckStatus.Checked : CheckStatus.PartiallyChecked, unseen, unseen is null ? [] : Draft.AfterFee));
        }

        void Withhold(IEnumerable<Draft> drafts, Reason reason)
        {
            foreach (var draft in drafts)
            {
                draft.Incomplete(reason);
                draft.Check(adjustment.Rule, CheckStatus.Skipped, reason, Draft.AfterFee);
            }
        }
    }

    private static void Edit(Draft draft)
    {
        foreach (var edit in draft.System.Edits.Where(e => e.Applies(draft.Line)))
        {
            var lacks = edit.Lacks(draft.Line);
            draft.Check(edit.Rule, lacks is null ? CheckStatus.Checked : CheckStatus.Skipped, lacks, lacks is not null && edit.ChangesAmounts ? Draft.AfterFee : []);
            if (lacks is not null && edit.ChangesAmounts)
            {
                draft.BeforeEdits.Add(edit.Name);
            }
        }
    }

    // The estimates that adjustments see together.
    private IEnumerable<IReadOnlyList<Draft>> Groups() => Lines.SelectMany(l => l.Drafts).GroupBy(d => (d.System, d.Setting)).Select(g => g.ToList());

    private EvaluatedLine Start(LineRequest request)
    {
        var basis = _options.ReferenceDates.TryGetValue(request.Id, out var reference) ? new DateBasis(reference, true) : new DateBasis(request.DateOfService, false);
        var line = new EvaluatedLine(request, basis);
        if (_options.LeftOut.TryGetValue(request.Id, out var why))
        {
            line.Gap = why;
            return line;
        }

        var codes = _data.Codes.On(basis.Day)?.Data;
        line.Gap = codes is null ? _data.Missing(_data.Codes, basis.Day) : Invalid(request, codes, basis.Day);
        if (basis.Provisional)
        {
            var then = _data.Codes.On(request.DateOfService)?.Data;
            line.Unverified = then is null;
            line.Gap = (then is null ? null : Invalid(request, then, request.DateOfService)) ?? line.Gap;
        }

        if (line.Gap is null)
        {
            Estimate(line, new LineContext(request, basis, _data));
        }

        return line;
    }

    private void Estimate(EvaluatedLine line, LineContext context)
    {
        var supplied = _options.Supplied.Contains(context.Line.Id) ? context.Line.SuppliedRate : null;
        foreach (var system in _systems.Where(s => s.Id == supplied?.System || s.Applies(context)))
        {
            foreach (var setting in system.Settings(context))
            {
                line.Drafts.Add(Estimate(system, setting, context, system.Id == supplied?.System ? supplied : null));
            }
        }

        if (line.Drafts.Count == 0)
        {
            line.Gap = context.Code?.Pricing is { } pricing && ContractorPriced.Contains(pricing)
                ? new Reason(ReasonCodes.ContractorPriced)
                : _systems.Select(s => s.NoData(context)).FirstOrDefault(r => r is not null) ?? new Reason(ReasonCodes.NoPaymentSystem, ("code", context.Line.Code));
        }
    }

    private static Draft Estimate(PaymentSystem system, string? setting, LineContext context, SuppliedRate? supplied)
    {
        var draft = new Draft(system, setting, context);
        system.Check(context, draft);
        if (Unimplemented(system, context.Line) is { } change)
        {
            draft.Unavailable(change);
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
