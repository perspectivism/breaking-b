using System.Globalization;

namespace BreakingB.Engine;

/// <summary>Splits allowed amounts between Medicare and the patient (ADJ-05 to ADJ-08).</summary>
internal static class CostSharing
{
    /// <summary>
    /// What is left of a deductible. Settings, or qualifying Alternative Payment Model participant statuses, that exclude each other can leave different amounts to a
    /// later line: the least and the most. What a line draws can only grow with it, so the two ends
    /// tell whether the difference matters.
    /// </summary>
    private sealed record Balance(TraceValue Least, TraceValue Most);

    private sealed record Key(int Year, int DataYear, string? Setting, bool? Qualifying);

    // A monthly coinsurance limit's rule, month and alternative.
    private sealed record MonthKey(string Rule, int Year, int Month, string? Setting, bool? Qualifying);

    // A day's coinsurance for blood, for one alternative.
    private sealed record DayKey(DateOnly Date, string? Setting, bool? Qualifying);

    /// <summary>What counts against a day's limit on the coinsurance for its blood.</summary>
    private sealed class DayOf
    {
        /// <summary>The day's procedures and visits, with their coinsurance.</summary>
        public List<Draft> Services { get; } = [];

        /// <summary>The coinsurance of the blood before the line.</summary>
        public Dictionary<DeductibleCase, List<TraceValue>> Blood { get; } = [];

        /// <summary>The largest coinsurance of a procedure or visit, as the blood's estimate cites it; null for none.</summary>
        public TraceValue? Largest(DeductibleCase when) =>
            Services.Select(d => (Draft: d, Value: d.Coinsured.GetValueOrDefault(when)))
                .Where(o => o.Value is { Value: > 0 })
                .Select(o => o.Value! with { Name = "Largest coinsurance of a procedure or visit that day", Source = Elsewhere(o.Draft, o.Value) })
                .MaxBy(v => v.Value);
    }

    // What the lines of a request share, as it is drawn on.
    private sealed record Shared(Dictionary<MonthKey, TraceValue> Months, Dictionary<DayKey, DayOf> Days)
    {
        public Shared Copy() => new(new(Months), Days);
    }

    public static void Apply(IReadOnlyList<EvaluatedLine> lines, PricingRequest request)
    {
        var shares = lines.SelectMany(l => l.Drafts).Where(d => d is { Denied: null, PaysNothing: null, Running: not null } && !request.Reported.ContainsKey(d.Line.Line.Id))
            .ToDictionary(d => d, d => d.System.CostShare(d.Line));

        // A limit on a day's blood counts the day's procedures and visits first, and the deductible may reach them last. Blood
        // changes nothing of theirs, so a first pass on copies gives their coinsurance.
        var days = new Dictionary<DayKey, DayOf>();
        if (shares.Values.Any(s => s.Daily is { Blood: true }))
        {
            var copies = lines.Select(l => new EvaluatedLine(l.Request, l.Basis) { Drafts = [.. l.Drafts.Select(Copy)] }).ToList();
            Share(copies, request, copies.SelectMany(l => l.Drafts).Zip(lines.SelectMany(l => l.Drafts)).Where(o => shares.ContainsKey(o.Second)).ToDictionary(o => o.First, o => shares[o.Second] with { Daily = shares[o.Second].Daily is { Blood: false } kept ? kept : null }), new([], []));
            foreach (var draft in copies.SelectMany(l => l.Drafts).Where(d => d.Coinsured.Count > 0))
            {
                var key = DayKeyOf(draft);
                (days.TryGetValue(key, out var day) ? day : days[key] = new()).Services.Add(draft);
            }
        }

        Label(lines, request, Share(lines, request, shares, new([], days)));
        if (request.MedicareSecondary)
        {
            foreach (var draft in lines.SelectMany(l => l.Drafts).Where(d => d.Running is not null))
            {
                draft.Label(new Reason(ReasonCodes.MedicareSecondary));
            }
        }

        static Draft Copy(Draft draft)
        {
            var copy = draft.Shadow();
            (copy.Ceiling, copy.Discount) = (draft.Ceiling, draft.Discount);
            return copy;
        }
    }

    private static DayKey DayKeyOf(Draft draft) => new(draft.Line.Line.DateOfService, draft.Setting, draft.Qualifying);

    // Returns the lines that draw on each year's deductible.
    private static Dictionary<int, HashSet<(string Line, Payee? Payee)>> Share(IReadOnlyList<EvaluatedLine> lines, PricingRequest request, Dictionary<Draft, CostShare> shares, Shared shared)
    {
        // One balance for each year and alternative: each setting with each qualifying APM participant status (ADJ-10).
        var drafts = lines.SelectMany(l => l.Drafts).ToList();
        var byLine = drafts.GroupBy(d => d.Line.Line.Id).ToList();
        var settings = Alternatives.Settings(byLine, d => d.Setting);
        var statuses = Alternatives.Statuses(byLine, d => d.Qualifying);
        var balances = new Dictionary<Key, Balance>();
        var drawn = new Dictionary<int, HashSet<(string Line, Payee? Payee)>>();

        // The assumed order: the facility's claim, then the others, each by date of service, then as entered. Medicare
        // processes a claim whole, and the patient has one deductible for the year: what the facility's claim takes is not
        // left to the others, and no answer about the clinician changes what the facility's claim comes to. The estimates of
        // one payee are alternatives, which draw on the same balance. On a hospital outpatient claim CMS says which line goes
        // first: the one with the largest coinsurance share, and no other service before those (chapter 4, 50.2). Equal shares
        // go by APC number and then as entered, whatever their dates, the order CMS's OPPS Pricer keeps them in; drugs, which it
        // does not price, follow in an order of their own that does not depend on how the claim was entered.
        foreach (var (line, _, own) in lines
            .SelectMany(l => l.Drafts.GroupBy(d => d.System.PayeeOf(d.Line)).OrderBy(g => g.Key).Select(g => (Line: l, Payee: g.Key, Own: g.ToList())))
            .OrderBy(o => o.Payee == Payee.Facility ? 0 : 1)
            .ThenBy(o => Place(o.Own, o.Payee))
            .ThenByDescending(o => Ranks(o.Own, o.Payee).Max(r => (decimal?)r.Share))
            .ThenBy(o => Ranks(o.Own, o.Payee).Min(r => (int?)r.Apc))
            .ThenBy(o => Place(o.Own, o.Payee) == 1 ? o.Line.Request.Code : "", StringComparer.Ordinal)
            .ThenBy(o => Place(o.Own, o.Payee) == 0 ? DateOnly.MinValue : o.Line.Request.DateOfService))
        {
            var left = new Dictionary<Key, List<Balance>>();
            foreach (var draft in own)
            {
                // A line without an estimate for an alternative draws on its balance with those it has.
                var keys = (from s in settings
                            where Alternatives.Fits(draft, own, d => d.Setting, s)
                            from q in statuses
                            where Alternatives.Fits(draft, own, d => d.Qualifying, q)
                            select new Key(line.Request.DateOfService.Year, draft.Line.Day.Year, s, q)).ToList();
                foreach (var (key, balance) in Split(draft, request, shares.GetValueOrDefault(draft), keys, balances, shared))
                {
                    (left.TryGetValue(key, out var found) ? found : left[key] = []).Add(balance);
                    (drawn.TryGetValue(key.Year, out var ids) ? ids : drawn[key.Year] = []).Add((line.Request.Id, draft.System.PayeeOf(draft.Line)));
                }
            }

            foreach (var (key, ends) in left)
            {
                balances[key] = new Balance(ends.Select(e => e.Least).MinBy(v => v.Value)!, ends.Select(e => e.Most).MaxBy(v => v.Value)!);
            }
        }

        return drawn;

        IEnumerable<DeductibleRank> Ranks(List<Draft> own, Payee? payee) => payee == Payee.Facility ? own.Select(d => shares.GetValueOrDefault(d)?.Rank).OfType<DeductibleRank>() : [];

        // The services CMS's OPPS Pricer ranks, then the hospital's drugs, then what other schedules pay.
        int Place(List<Draft> own, Payee? payee) => Ranks(own, payee).Any() ? 0 : payee == Payee.Facility && own.Exists(d => d.System.DeductibleByShare) ? 1 : 2;
    }

    /// <summary>What the caller entered for the line's year, as far as it applies to the estimate.</summary>
    private static Deductible Entered(LineContext line, PricingRequest request) =>
        line.Basis.Provisional && line.Day.Year != line.Line.DateOfService.Year
            ? new Deductible(DeductibleStatus.Unknown)
            : request.Deductibles.GetValueOrDefault(line.Line.DateOfService.Year, new Deductible(DeductibleStatus.Unknown));

    // Returns what it leaves of each balance it draws on.
    private static List<(Key Key, Balance Left)> Split(Draft draft, PricingRequest request, CostShare? found, List<Key> keys, Dictionary<Key, Balance> balances, Shared shared)
    {
        if (draft.Denied is not null)
        {
            // Neither Medicare nor the patient pays for a line a coding edit denies (Medicare NCCI Policy Manual, introduction).
            draft.Medicare = Amount.Of(0);
            draft.Patient = (draft.Owes, draft.Line.Line.Charge) switch
            {
                (Owes.Patient, { } charge) => Amount.Of(charge),
                (Owes.Patient, null) => Amount.None(new Reason(ReasonCodes.ChargeOwed, ("field", "charge"))),
                (Owes.NotSaid, _) => Amount.None(new Reason(ReasonCodes.PatientResponsibilityUnknown)),
                _ => Amount.Of(0),
            };
            return [];
        }

        if (draft.PaysNothing is not null)
        {
            draft.Medicare = Amount.Of(0);
            draft.Patient = draft.Packaged ? Amount.Of(0) : Amount.None(new Reason(ReasonCodes.PatientResponsibilityUnknown));
            return [];
        }

        if (draft.Running is not { } allowed)
        {
            draft.Medicare = draft.Patient = Amount.None((draft.AllowedGap ?? draft.FeeGap)!);
            return [];
        }

        if (request.Reported.TryGetValue(draft.Line.Line.Id, out var reported))
        {
            Report(draft, allowed, reported);
            return [];
        }

        var share = found!;
        var entered = Entered(draft.Line, request);
        if (share.IfMet && entered is { Status: DeductibleStatus.Met } or { Remaining: 0 })
        {
            share = share with { Unknown = null };
        }

        if (share.Unknown is { } unknown)
        {
            draft.Medicare = draft.Patient = Amount.None(unknown);
        }
        else if (share.Label is { } label)
        {
            draft.Label(label);
        }

        if (!share.Deductible || entered.Status == DeductibleStatus.Met)
        {
            if (share.Unknown is null)
            {
                if (share is { Deductible: false, Coinsurance.Value: 0 } && allowed.Value > 0)
                {
                    // On a claim that is not assigned, the patient can still owe more than Medicare allows: up to the
                    // limiting charge where there is one, and otherwise the charge itself.
                    var more = draft.Ceiling is not null || (draft.Line.Line.Participation == Participation.NonAssigned && draft.System.MayCollectMore(draft.Line));
                    draft.Label(new Reason(more ? ReasonCodes.NoCostSharingUnassigned : ReasonCodes.NoCostSharing));
                }

                Calculate(draft, allowed, share, null, null, shared);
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
            draft.Medicare = draft.Patient = Amount.None(new Reason(ReasonCodes.DeductibleNotTheSame, ("what", Undecided(keys, available))));
            draft.Answers = [.. keys.Zip(available, Answered).OfType<AnsweredShare>()];
            return [.. keys.Zip(available, (k, b) => (k, new Balance(Less(b.Least), Less(b.Most))))];
        }

        if (Settle(draft, new Balance(least, most), shared) is not { } left)
        {
            return [.. keys.Zip(available)];
        }

        var shown = left with { Source = Elsewhere(draft, left) };
        return [.. keys.Zip(available, (k, b) => (k, new Balance(Same(b.Least), Same(b.Most))))];

        // The shares with what is left of the deductible, in both cases where it was not entered. Returns what the line
        // leaves of it; null where earlier lines take all of it, so there is one amount, met or not.
        TraceValue? Settle(Draft to, Balance balance, Shared drawn)
        {
            if (entered.Status != DeductibleStatus.Unknown)
            {
                return Calculate(to, allowed, share, balance.Least, null, drawn);
            }

            if (balance.Most.Value == 0)
            {
                // The day's other services may leave the blood less of its limit in one case than in the other.
                if (share.Daily is { Blood: true } && drawn.Days.GetValueOrDefault(DayKeyOf(to)) is { } day && day.Largest(DeductibleCase.Met)?.Value != day.Largest(DeductibleCase.NotMet)?.Value)
                {
                    Calculate(to, allowed, share, null, DeductibleCase.Met, drawn);
                    Calculate(to, allowed, share, null, DeductibleCase.NotMet, drawn);
                    return null;
                }

                Calculate(to, allowed, share, null, null, drawn);
                return null;
            }

            Calculate(to, allowed, share, null, DeductibleCase.Met, drawn);
            return Calculate(to, allowed, share, balance.Least, DeductibleCase.NotMet, drawn);
        }

        // The shares once the open answer is given; null where even that does not settle them.
        AnsweredShare? Answered(Key key, Balance balance)
        {
            if (Math.Min(allowed.Value, balance.Least.Value) != Math.Min(allowed.Value, balance.Most.Value))
            {
                return null;
            }

            var copy = draft.Shadow();
            (copy.Ceiling, copy.Discount) = (draft.Ceiling, draft.Discount);
            Settle(copy, balance, shared.Copy());
            if (copy is not { Medicare: { Reason: null } medicare, Patient: { Reason: null } patient })
            {
                return null;
            }

            decimal Cut(DeductibleCase? when) => copy.Trace.Steps.Where(s => s.Rule == CommonRules.Sequestration && s.Operation == Operation.Multiply && s.Case == when).Sum(s => s.Result.Value);
            var cut = medicare.Status == AmountStatus.Scenarios ? Amount.Either(Cut(DeductibleCase.Met), Cut(DeductibleCase.NotMet)) : Amount.Of(Cut(null));
            return new AnsweredShare(key.Setting, key.Qualifying, medicare, cut, patient);
        }

        // No step of the line shows it, since the line has no split.
        TraceValue Less(TraceValue balance) => balance with { Value = Math.Max(0, balance.Value - allowed.Value), Source = new StatedByRule(CommonRules.Deductible) };
        TraceValue Same(TraceValue balance) => shown with { Value = Math.Max(0, balance.Value - allowed.Value) };
    }

    /// <summary>What decides how much is left: the answers that leave different amounts, or else an earlier line's own share.</summary>
    private static string Undecided(List<Key> keys, List<Balance> available)
    {
        var all = keys.Zip(available).ToList();
        string[] what =
        [
            .. Differ(k => k with { Setting = null }) ? ["where the patient was seen"] : Array.Empty<string>(),
            .. Differ(k => k with { Qualifying = null }) ? ["whether the clinician is a qualifying Alternative Payment Model participant"] : Array.Empty<string>(),
        ];
        return what.Length > 0 ? string.Join(" and ", what) : "an earlier line whose cost sharing is not certain";

        bool Differ(Func<Key, Key> without) => all.GroupBy(o => without(o.First)).Any(g => g.Select(o => (o.Second.Least.Value, o.Second.Most.Value)).Distinct().Count() > 1);
    }

    /// <summary>A value's step, as another estimate cites it.</summary>
    private static StepSource Elsewhere(Draft draft, TraceValue value) =>
        new(((StepSource)value.Source).Step, draft.Line.Line.Id, new EstimateKey(draft.System.Id, draft.System.PayeeOf(draft.Line), draft.Setting, draft.Qualifying));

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
    private static TraceValue? Calculate(Draft draft, TraceValue allowed, CostShare share, TraceValue? remaining, DeductibleCase? when, Shared shared)
    {
        var months = shared.Months;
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
            // A discounted line's cap is discounted with it, as CMS's OPPS Pricer computes its maximum coinsurance.
            List<TraceValue> factors = [cap.Each];
            if (cap.Count != 1)
            {
                factors.Add(new TraceValue(cap.Counted, cap.Count, new EntrySource(cap.Field), ValueFormat.Number));
            }

            if (draft.Discount is { } discount)
            {
                factors.Add(discount);
            }

            var most = factors.Count == 1 ? cap.Each : trace.Add(cap.Rule, "Most for the line", Operation.Multiply, factors, true, when: when);

            // A monthly limit counts what earlier lines drew on it in each month the line is for: a supply of several
            // months is for its date of service's month and the months after it (ADJ-06, CR 13014.5).
            var day = draft.Line.Line.DateOfService;
            List<MonthKey> keys = cap.Monthly
                ? [.. Enumerable.Range(0, cap.Count).Select(day.AddMonths).Select(d => new MonthKey(cap.Rule, d.Year, d.Month, draft.Setting, draft.Qualifying))]
                : [];
            List<TraceValue> drawn = [.. keys.Select(months.GetValueOrDefault).OfType<TraceValue>()];
            var earlier = drawn.Count switch
            {
                0 => null,
                1 => drawn[0],
                _ => trace.Add(cap.Rule, "Coinsurance under the limit in these months", Operation.Add, drawn, when: when),
            };
            if (earlier is not null)
            {
                most = trace.Add(cap.Rule, CommonRules.LimitLeft, Operation.Subtract, [most, earlier], when: when);
                most = most.Value >= 0 ? most : trace.Add(cap.Rule, CommonRules.LimitLeft, Operation.GreaterOf, [most, new TraceValue("None", 0, new StatedByRule(cap.Rule))], when: when);
            }

            coinsurance = trace.Add(cap.Rule, CommonRules.LimitedCoinsurance, Operation.LesserOf, [coinsurance, most], when: when);
            if (cap.Monthly && when != DeductibleCase.Met)
            {
                Count(draft, cap, coinsurance, keys, months, when);
            }
        }

        if (share.Daily is { } daily)
        {
            coinsurance = LimitDay(draft, daily, coinsurance, when, shared.Days);
        }

        // Not assigned, what the patient owes comes later, from the limiting charge.
        var owed = draft.Ceiling is null ? "Estimated patient responsibility" : "Deductible and coinsurance";
        var patient = applied is null
            ? trace.Add(CommonRules.Coinsurance, owed, Operation.Take, [coinsurance], when: when)
            : trace.Add(CommonRules.Coinsurance, owed, Operation.Add, [applied, coinsurance], when: when);
        if (draft.Ceiling is null)
        {
            draft.Patient = Join(draft.Patient, patient.Value, when);
        }

        Pay(draft, after, coinsurance, when);
        return left;
    }

    /// <summary>
    /// The coinsurance of a day's blood after the limit it shares with the day's most costly procedure or visit. The first
    /// line of blood takes what is left first; CMS's OPPS Pricer spreads the cut over the day's lines, to the same total.
    /// </summary>
    private static TraceValue LimitDay(Draft draft, DailyLimit daily, TraceValue coinsurance, DeductibleCase? when, Dictionary<DayKey, DayOf> days)
    {
        DeductibleCase[] cases = when is { } one ? [one] : [DeductibleCase.Met, DeductibleCase.NotMet];
        if (!daily.Blood)
        {
            foreach (var c in cases)
            {
                draft.Coinsured[c] = coinsurance;
            }

            return coinsurance;
        }

        var key = DayKeyOf(draft);
        var day = days.TryGetValue(key, out var found) ? found : days[key] = new();
        var before = day.Blood.GetValueOrDefault(cases[0]) ?? [];
        List<TraceValue> counted = [.. day.Largest(cases[0]) is { } largest ? [largest] : Array.Empty<TraceValue>(), .. before];
        if (counted.Count > 0 && counted.Sum(v => v.Value) + coinsurance.Value > daily.Most.Value)
        {
            var trace = draft.Trace;
            var used = counted.Count == 1 ? counted[0] : trace.Add(daily.Rule, "Coinsurance counted that day", Operation.Add, counted, when: when);
            var left = trace.Add(daily.Rule, CommonRules.LimitLeft, Operation.Subtract, [daily.Most, used], when: when);
            left = left.Value >= 0 ? left : trace.Add(daily.Rule, CommonRules.LimitLeft, Operation.GreaterOf, [left, new TraceValue("None", 0, new StatedByRule(daily.Rule))], when: when);
            coinsurance = trace.Add(daily.Rule, CommonRules.LimitedCoinsurance, Operation.LesserOf, [coinsurance, left], when: when);
        }

        foreach (var c in cases)
        {
            (day.Blood.TryGetValue(c, out var list) ? list : day.Blood[c] = []).Add(coinsurance with { Name = "Coinsurance of blood that day", Source = Elsewhere(draft, coinsurance) });
        }

        return coinsurance;
    }

    /// <summary>
    /// Adds a line's coinsurance to what each month it is for has drawn on the limit. A supply of several months fills each
    /// month's limit in turn, from the first: CMS does not say how its coinsurance splits across its months (Breaking B's
    /// reading, in known limitations).
    /// </summary>
    private static void Count(Draft draft, CoinsuranceCap cap, TraceValue coinsurance, List<MonthKey> keys, Dictionary<MonthKey, TraceValue> months, DeductibleCase? when)
    {
        var trace = draft.Trace;
        TraceValue Mark(TraceValue total) => total with { Source = Elsewhere(draft, total) };
        if (keys.Count == 1)
        {
            var earlier = months.GetValueOrDefault(keys[0]);
            months[keys[0]] = Mark(earlier is null ? coinsurance : trace.Add(cap.Rule, "Coinsurance under the limit this month", Operation.Add, [earlier, coinsurance], when: when));
            return;
        }

        var left = coinsurance;
        for (var i = 0; i < keys.Count && left.Value > 0; i++)
        {
            var name = $"{keys[i].Year:D4}-{keys[i].Month:D2}";
            var earlier = months.GetValueOrDefault(keys[i]);
            var asked = earlier is null ? left : trace.Add(cap.Rule, $"Coinsurance asked of {name}", Operation.Add, [earlier, left], when: when);
            var total = trace.Add(cap.Rule, $"Coinsurance under the limit in {name}", Operation.LesserOf, [asked, cap.Each], when: when);
            months[keys[i]] = Mark(total);
            if (i < keys.Count - 1)
            {
                left = trace.Add(cap.Rule, $"Coinsurance left for the months after {name}", Operation.Subtract, [asked, total], when: when);
            }
        }
    }

    /// <summary>
    /// Payment reconciliation (RCN-02): the Medicare payment recalculated with the deductible and coinsurance a
    /// remittance reports for the line, with the same payment factors and sequestration as any estimate.
    /// </summary>
    private static void Report(Draft draft, TraceValue allowed, ReportedShare reported)
    {
        var trace = draft.Trace;
        var deductible = new TraceValue("Deductible the remittance reports", reported.Deductible, new EntrySource("reportedDeductible"));
        var coinsurance = new TraceValue("Coinsurance the remittance reports", reported.Coinsurance, new EntrySource("reportedCoinsurance"));
        TraceValue? after = null;
        Reason? unknown = null;
        if (reported.Allowed is { } said && said != allowed.Value && allowed.Value > reported.Deductible)
        {
            // The coinsurance is a share of what Medicare allows. At the estimated amount it is the same share of that, so the
            // patient's part of an allowed amount that differs is not taken for Medicare's.
            if (said == reported.Deductible && said < allowed.Value)
            {
                unknown = new Reason(ReasonCodes.ReportedDeductibleTookAll);
            }
            else if (reported.Coinsurance > 0 && said > reported.Deductible)
            {
                var based = trace.Add(CommonRules.Deductible, "Reported allowed amount after the deductible", Operation.Subtract, [new TraceValue("Allowed amount the remittance reports", said, new EntrySource("reportedAllowed")), deductible]);
                var rate = trace.AddNumber(CommonRules.Coinsurance, "Coinsurance rate the remittance reports", Operation.Divide, [coinsurance, based], format: ValueFormat.Percent);
                after = trace.Add(CommonRules.Deductible, "After the deductible", Operation.Subtract, [allowed, deductible]);
                coinsurance = trace.Add(CommonRules.Coinsurance, "Coinsurance of the estimated allowed amount", Operation.Multiply, [after, rate], round: true);
            }
        }

        var owed = trace.Add(CommonRules.Coinsurance, draft.Ceiling is null ? "Estimated patient responsibility" : "Deductible and coinsurance", Operation.Add, [deductible, coinsurance]);
        if (draft.Ceiling is null)
        {
            draft.Patient = Amount.Of(owed.Value);
        }

        if (owed.Value > allowed.Value)
        {
            draft.Medicare = Amount.None(new Reason(ReasonCodes.ReportedShareExceedsAllowed));
            draft.Patient = draft.Ceiling is null ? draft.Patient : draft.Medicare;
            return;
        }

        if (unknown is not null)
        {
            draft.Medicare = draft.Patient = Amount.None(unknown);
            return;
        }

        Pay(draft, after ?? trace.Add(CommonRules.Deductible, "After the deductible", Operation.Subtract, [allowed, deductible]), coinsurance, null);
    }

    /// <summary>Medicare's payment from what is left after the deductible, less the coinsurance: payment factors, then sequestration.</summary>
    private static void Pay(Draft draft, TraceValue after, TraceValue coinsurance, DeductibleCase? when)
    {
        var trace = draft.Trace;
        if (draft.Line.Data.Policy.Find(Policy.Sequestration, draft.Line.Day) is not { } sequestration)
        {
            draft.Medicare = Amount.None(NoParameter("Sequestration", draft.Line.Day));
            draft.Patient = draft.Ceiling is null ? draft.Patient : draft.Medicare;
            return;
        }

        var before = trace.Add(CommonRules.Coinsurance, "Medicare payment before sequestration", Operation.Subtract, [after, coinsurance], when: when);
        foreach (var factor in draft.System.PaymentFactors(draft))
        {
            before = trace.Add(factor.Rule, factor.Name, Operation.Multiply, [before, factor.Factor], true, when: when);
        }

        var cut = trace.Add(
            CommonRules.Sequestration, "Sequestration", Operation.Multiply, [before, new TraceValue("Sequestration", sequestration.Value, new PolicySource(sequestration), ValueFormat.Percent)], true, when: when);
        var medicare = trace.Add(CommonRules.Sequestration, "Estimated Medicare payment", Operation.Subtract, [before, cut], when: when);
        draft.Medicare = Join(draft.Medicare, medicare.Value, when);

        // Not assigned: Medicare pays the patient, after sequestration ("Medicare's payment to beneficiaries for unassigned
        // claims is subject to the 2 percent reduction", CMS, March 8, 2013), and the patient can owe the provider up to the
        // limiting charge (ADJ-08; ADR 0035).
        if (draft.Ceiling is { } ceiling)
        {
            draft.Patient = Join(draft.Patient, trace.Add(PhysicianSystem.Limiting, "Estimated patient responsibility", Operation.Subtract, [ceiling, medicare], when: when).Value, when);
        }

        foreach (var bonus in draft.System.Bonuses(draft))
        {
            draft.BonusAmounts[bonus.Rule] = new BonusAmount(bonus.Rule, bonus.Label, bonus.Share is { } bonusShare
                ? Join(draft.BonusAmounts.GetValueOrDefault(bonus.Rule)?.Amount, trace.Add(bonus.Rule, "Bonus Medicare pays quarterly", Operation.Multiply, [medicare, bonusShare], true, bonus.Facts, when).Value, when)
                : Amount.None(bonus.Label));
        }
    }

    private static Amount Join(Amount? met, decimal value, DeductibleCase? when) => when switch
    {
        null => Amount.Of(value),
        DeductibleCase.Met => Amount.Either(value, value),
        _ => Amount.Either(met!.IfMet!.Value, value),
    };

    private static Reason NoParameter(string name, DateOnly day) => new(ReasonCodes.NoDataForDate, ("source", name), ("date", Reason.Day(day)));


    private static void Label(IReadOnlyList<EvaluatedLine> lines, PricingRequest request, Dictionary<int, HashSet<(string Line, Payee? Payee)>> drawn)
    {
        // Each year's balance names the lines left out of it; the totals and the estimate name every line (Presentation).
        foreach (var year in lines.GroupBy(l => l.Request.DateOfService.Year))
        {
            var leftOut = Reason.Lines(year.Where(l => l.LeftOut).Select(l => l.Request.Id));
            var draws = drawn.GetValueOrDefault(year.Key) ?? [];
            var ranked = year.SelectMany(l => l.Drafts).Where(d => d.System.DeductibleByShare).Select(d => (Line: d.Line.Line.Id, Payee: d.System.PayeeOf(d.Line))).Where(draws.Contains).ToHashSet();
            var hospitals = draws.Where(d => d.Payee == Payee.Facility).Select(d => d.Line).Distinct().Count();
            var others = draws.Except(ranked).Select(d => d.Line).Distinct().Count();
            var facilityFirst = draws.Any(d => d.Payee == Payee.Facility) && draws.Any(d => d.Payee != Payee.Facility);
            foreach (var draft in year.SelectMany(l => l.Drafts).Where(d => d.Running is not null && draws.Any(o => o.Line == d.Line.Line.Id)))
            {
                if (leftOut.Length > 0)
                {
                    draft.Label(new Reason(ReasonCodes.PricedLinesOnly, ("lines", leftOut)));
                }

                if (ranked.Count > 0 && hospitals > 1 && draft.System.PayeeOf(draft.Line) == Payee.Facility)
                {
                    draft.Label(new Reason(ReasonCodes.HospitalDeductibleOrder));
                }
                else if (others > 1)
                {
                    draft.Label(new Reason(ReasonCodes.DefaultDeductibleOrder));
                }

                if (facilityFirst)
                {
                    draft.Label(new Reason(ReasonCodes.DefaultDeductiblePayee, ("facility", draft.Line.Line.Setting == AscSystem.Setting ? "surgery center" : "hospital")));
                }

                if (Entered(draft.Line, request).Status == DeductibleStatus.Unknown && draft.Medicare?.Status != AmountStatus.Available)
                {
                    // An answer is for the year of the service, and this estimate takes another year's amounts: asking again helps nobody.
                    draft.Label(draft.Line.Basis.Provisional && draft.Line.Day.Year != year.Key && request.Deductibles.TryGetValue(year.Key, out var answer) && answer.Status != DeductibleStatus.Unknown
                        ? new Reason(ReasonCodes.ReferenceYearDeductible, ("year", year.Key.ToString(CultureInfo.InvariantCulture)), ("reference", draft.Line.Day.Year.ToString(CultureInfo.InvariantCulture)))
                        : new Reason(ReasonCodes.DefaultDeductible, ("field", "deductible")));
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
