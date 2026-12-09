namespace BreakingB.Engine;

/// <summary>Splits allowed amounts between Medicare and the patient (ADJ-05 to ADJ-08).</summary>
internal static class CostSharing
{
    /// <summary>
    /// What is left of a deductible. Settings that exclude each other can leave different amounts to a
    /// later line: the least and the most. What a line draws can only grow with it, so the two ends
    /// tell whether the difference matters.
    /// </summary>
    private sealed record Balance(TraceValue Least, TraceValue Most);

    private sealed record Key(int Year, int DataYear, string? Setting);

    public static void Apply(IReadOnlyList<EvaluatedLine> lines, PricingRequest request)
    {
        // One balance for each year and alternative.
        var settings = lines.SelectMany(l => l.Drafts).Select(d => d.Setting).OfType<string>().Distinct().Cast<string?>().DefaultIfEmpty().ToList();
        var balances = new Dictionary<Key, Balance>();
        var drawn = new Dictionary<int, HashSet<string>>();

        // The assumed order: by date of service, then as entered.
        foreach (var line in lines.OrderBy(l => l.Request.DateOfService))
        {
            var left = new Dictionary<Key, List<Balance>>();
            foreach (var draft in line.Drafts)
            {
                var keys = settings.Where(s => draft.Setting is null || draft.Setting == s || line.Drafts.All(d => d.Setting != s))
                    .Select(s => new Key(line.Request.DateOfService.Year, draft.Line.Day.Year, s)).ToList();
                foreach (var (key, balance) in Split(draft, request, keys, balances))
                {
                    (left.TryGetValue(key, out var found) ? found : left[key] = []).Add(balance);
                    (drawn.TryGetValue(key.Year, out var ids) ? ids : drawn[key.Year] = []).Add(line.Request.Id);
                }
            }

            foreach (var (key, ends) in left)
            {
                balances[key] = new Balance(ends.Select(e => e.Least).MinBy(v => v.Value)!, ends.Select(e => e.Most).MaxBy(v => v.Value)!);
            }
        }

        Label(lines, request, drawn);
    }

    /// <summary>What the caller entered for the line's year, as far as it applies to the estimate.</summary>
    private static Deductible Entered(LineContext line, PricingRequest request) =>
        line.Basis.Provisional && line.Day.Year != line.Line.DateOfService.Year
            ? new Deductible(DeductibleStatus.Unknown)
            : request.Deductibles.GetValueOrDefault(line.Line.DateOfService.Year, new Deductible(DeductibleStatus.Unknown));

    // Returns what it leaves of each balance it draws on.
    private static List<(Key Key, Balance Left)> Split(Draft draft, PricingRequest request, List<Key> keys, Dictionary<Key, Balance> balances)
    {
        if (draft.PaysNothing is not null)
        {
            draft.Medicare = Amount.Of(0);
            draft.Patient = Amount.None(new Reason(ReasonCodes.PatientResponsibilityUnknown));
            return [];
        }

        if (draft.Running is not { } allowed)
        {
            draft.Medicare = draft.Patient = Amount.None((draft.AllowedGap ?? draft.FeeGap)!);
            return [];
        }

        var share = draft.System.CostShare(draft.Line);
        var entered = Entered(draft.Line, request);
        if (share.Unknown is { } unknown)
        {
            draft.Medicare = draft.Patient = Amount.None(unknown);
        }

        if (!share.Deductible || entered.Status == DeductibleStatus.Met)
        {
            if (share.Unknown is null)
            {
                Calculate(draft, allowed, share, null, null);
            }

            return [];
        }

        if (Start(draft.Line, entered) is not { } start)
        {
            draft.Medicare = draft.Patient = Amount.None(share.Unknown ?? NoParameter("Part B deductible", draft.Line.Day));
            return [];
        }

        var available = keys.Select(k => balances.GetValueOrDefault(k, start)).ToList();
        if (share.Unknown is not null)
        {
            // It may draw all it can, or nothing.
            return [.. keys.Zip(available, (k, b) => (k, b with { Least = Less(b.Least) }))];
        }

        var (least, most) = (available.Select(b => b.Least).MinBy(v => v.Value)!, available.Select(b => b.Most).MaxBy(v => v.Value)!);
        if (Math.Min(allowed.Value, least.Value) != Math.Min(allowed.Value, most.Value))
        {
            draft.Medicare = draft.Patient = Amount.None(new Reason(ReasonCodes.DeductibleNotTheSame));
            return [.. keys.Zip(available, (k, b) => (k, new Balance(Less(b.Least), Less(b.Most))))];
        }

        DeductibleCase? when = null;
        if (entered.Status == DeductibleStatus.Unknown)
        {
            Calculate(draft, allowed, share, null, DeductibleCase.Met);
            when = DeductibleCase.NotMet;
        }

        var left = Calculate(draft, allowed, share, least, when)!;
        var shown = left with { Source = new StepSource(((StepSource)left.Source).Step, draft.Line.Line.Id) };
        return [.. keys.Zip(available, (k, b) => (k, new Balance(Same(b.Least), Same(b.Most))))];

        TraceValue Less(TraceValue balance) => balance with { Value = Math.Max(0, balance.Value - allowed.Value) };
        TraceValue Same(TraceValue balance) => shown with { Value = Math.Max(0, balance.Value - allowed.Value) };
    }

    private static Balance? Start(LineContext line, Deductible entered)
    {
        // Without the annual amount, what was entered cannot be checked against it.
        if (line.Data.Policy.Find(Policy.Deductible, line.Day) is not { } annual)
        {
            return null;
        }

        var value = entered.Status == DeductibleStatus.PartlyMet
            ? new TraceValue("Remaining deductible", entered.Remaining!.Value, new EntrySource("deductible"))
            : new TraceValue("Remaining deductible", annual.Value, new PolicySource(annual));
        return new Balance(value, value);
    }

    // Returns what is left of the deductible, when there is one.
    private static TraceValue? Calculate(Draft draft, TraceValue allowed, CostShare share, TraceValue? remaining, DeductibleCase? when)
    {
        var trace = draft.Trace;
        var (after, applied, left) = (allowed, (TraceValue?)null, (TraceValue?)null);
        if (remaining is not null)
        {
            applied = trace.Add(CommonRules.Deductible, "Deductible applied", Operation.LesserOf, [allowed, remaining], when: when);
            left = trace.Add(CommonRules.Deductible, "Remaining deductible", Operation.Subtract, [remaining, applied], when: when);
            after = trace.Add(CommonRules.Deductible, "After the deductible", Operation.Subtract, [allowed, applied], when: when);
        }

        if (share.Coinsurance is not { } rate)
        {
            draft.Medicare = draft.Patient = Amount.None(NoParameter("Coinsurance", draft.Line.Day));
            return left;
        }

        var coinsurance = trace.Add(CommonRules.Coinsurance, "Coinsurance", Operation.Multiply, [after, rate], true, when: when);
        if (share.Cap is { } cap)
        {
            var most = cap.Months == 1 ? cap.Monthly : trace.Add(cap.Rule, "Most for the line", Operation.Multiply, [cap.Monthly, new TraceValue("Months", cap.Months, new EntrySource("modifiers"), ValueFormat.Number)], when: when);
            coinsurance = trace.Add(cap.Rule, "Coinsurance after its limit", Operation.LesserOf, [coinsurance, most], when: when);
        }

        var patient = applied is null
            ? trace.Add(CommonRules.Coinsurance, "Estimated patient responsibility", Operation.Take, [coinsurance], when: when)
            : trace.Add(CommonRules.Coinsurance, "Estimated patient responsibility", Operation.Add, [applied, coinsurance], when: when);
        draft.Patient = Join(draft.Patient, patient.Value, when);

        if (draft.Line.Data.Policy.Find(Policy.Sequestration, draft.Line.Day) is not { } sequestration)
        {
            draft.Medicare = Amount.None(NoParameter("Sequestration", draft.Line.Day));
            return left;
        }

        var before = trace.Add(CommonRules.Coinsurance, "Medicare payment before sequestration", Operation.Subtract, [after, coinsurance], when: when);
        var cut = trace.Add(
            CommonRules.Sequestration, "Sequestration", Operation.Multiply, [before, new TraceValue("Sequestration", sequestration.Value, new PolicySource(sequestration), ValueFormat.Percent)], true, when: when);
        draft.Medicare = Join(draft.Medicare, trace.Add(CommonRules.Sequestration, "Estimated Medicare payment", Operation.Subtract, [before, cut], when: when).Value, when);
        return left;
    }

    private static Amount Join(Amount? met, decimal value, DeductibleCase? when) => when switch
    {
        null => Amount.Of(value),
        DeductibleCase.Met => Amount.Either(value, value),
        _ => Amount.Either(met!.IfMet!.Value, value),
    };

    private static Reason NoParameter(string name, DateOnly day) => new(ReasonCodes.NoDataForDate, ("source", name), ("date", Reason.Day(day)));

    private static void Label(IReadOnlyList<EvaluatedLine> lines, PricingRequest request, Dictionary<int, HashSet<string>> drawn)
    {
        foreach (var year in lines.GroupBy(l => l.Request.DateOfService.Year))
        {
            var leftOut = string.Join(", ", year.Where(l => l.LeftOut).Select(l => l.Request.Id));
            foreach (var draft in year.SelectMany(l => l.Drafts).Where(d => d.Running is not null && drawn.GetValueOrDefault(year.Key)?.Contains(d.Line.Line.Id) == true))
            {
                if (leftOut.Length > 0)
                {
                    draft.Label(new Reason(ReasonCodes.PricedLinesOnly, ("lines", leftOut)));
                }

                if (drawn[year.Key].Count > 1)
                {
                    draft.Label(new Reason(ReasonCodes.DefaultDeductibleOrder));
                }

                if (Entered(draft.Line, request).Status == DeductibleStatus.Unknown)
                {
                    draft.Label(new Reason(ReasonCodes.DefaultDeductible, ("field", "deductible")));
                }
            }

            foreach (var draft in year.SelectMany(l => l.Drafts).Where(d => d.Line.Basis.Provisional))
            {
                if (draft.Line.Day.Year != year.Key)
                {
                    draft.Label(new Reason(ReasonCodes.ReferenceYear));
                }
                else if (Entered(draft.Line, request).Status != DeductibleStatus.Unknown)
                {
                    draft.Label(new Reason(ReasonCodes.ReferenceStatusAsEntered));
                }
            }
        }
    }
}
