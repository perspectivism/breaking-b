using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>
/// Finds the days that the loaded data can price lines on (ENG-11, ENG-12), for the lines of the request given, with the
/// rest of it as it is: the earlier claims linked to it, the lines held out of it, and the estimates withheld (EDI-07,
/// EDI-14).
/// </summary>
internal sealed class ReferenceDates(IReadOnlyList<PaymentSystem> systems, Snapshot data, PricingRequest? request = null)
{
    // The reasons that hold whatever the reference date.
    private static readonly FrozenSet<string> Refusals = new[]
    {
        ReasonCodes.CodeEnded, ReasonCodes.CodeNotYet, ReasonCodes.CodeUnknown, ReasonCodes.ContractorPriced, ReasonCodes.ModifierEnded,
        ReasonCodes.ModifierNotYet, ReasonCodes.ModifierUnknown, ReasonCodes.NotImplementedInRelease,
        ReasonCodes.VisitComplexityReplaced,
    }.ToFrozenSet();

    /// <summary>The dates of service that have every base input of the line.</summary>
    public IReadOnlyList<DateRange> Available(LineRequest line)
    {
        var ranges = new List<DateRange>();
        var days = Changes([line]).ToList();
        foreach (var (from, until) in days.Zip(days.Skip(1).Append(DateOnly.MaxValue)))
        {
            if (!Evaluate([line with { DateOfService = from }], EvaluationOptions.Default).Lines[0].HasBase)
            {
                continue;
            }

            if (ranges.Count > 0 && ranges[^1].Until == from)
            {
                ranges[^1] = new DateRange(ranges[^1].From, until);
            }
            else
            {
                ranges.Add(new DateRange(from, until));
            }
        }

        return ranges;
    }

    /// <summary>What to offer instead of the dates of service; null when no data is missing for them.</summary>
    /// <param name="requested">The lines on their dates of service.</param>
    public ReferenceOffer? Offer(Evaluation requested)
    {
        var lines = requested.Lines.Where(l => l.HasBase || l.NeedsAnotherDate).ToList();
        if (!lines.Any(l => l.NeedsAnotherDate))
        {
            return null;
        }

        // One date for the encounter, if it supports everything.
        if (Find(lines, l => l.HasAll) is { } common)
        {
            return Useful(requested, [new OfferedSet(Ids(lines), common, true, Why(lines))], []);
        }

        var own = lines.Where(l => l.NeedsAnotherDate).Select(l => (l.Request, Best: Search([l]))).Where(l => l.Best is not null)
            .ToDictionary(l => l.Request.Id, l => l.Best!.Value.Day);
        var sets = new List<OfferedSet>();
        var refused = new Dictionary<string, Reason>();
        foreach (var linked in Evaluate([.. lines.Select(l => l.Request)], new EvaluationOptions { ReferenceDates = own }).LinkedSets())
        {
            var set = lines.Where(l => linked.Any(m => m.Request.Id == l.Request.Id)).ToList();
            if (!set.Any(l => l.NeedsAnotherDate))
            {
                continue;
            }

            if (Search(set) is { } best)
            {
                sets.Add(new OfferedSet(Ids(set), best.Day, best.Split is null, best.Split ?? Why(set)));
            }
            else
            {
                // Each line's own amounts, without those that depend on the others.
                foreach (var line in set.Where(l => l.NeedsAnotherDate))
                {
                    if (set.Count > 1 && own.TryGetValue(line.Request.Id, out var day))
                    {
                        sets.Add(new OfferedSet([line.Request.Id], day, false, new Reason(ReasonCodes.NoCommonDate)));
                    }
                    else
                    {
                        refused.Add(line.Request.Id, WhyNot(line));
                    }
                }
            }
        }

        return Useful(requested, sets, refused);
    }

    // The offer without the sets that would give nothing on the whole claim, where a line left out of them can hold back their
    // amounts, as with a service paid only beside another.
    private ReferenceOffer Useful(Evaluation requested, IReadOnlyList<OfferedSet> sets, Dictionary<string, Reason> refused)
    {
        var before = requested.Lines.ToDictionary(l => l.Request.Id);
        var chosen = sets.SelectMany(s => s.Lines.Select(l => (Line: l, s.Date))).ToDictionary(c => c.Line, c => c.Date);
        var after = Evaluate([.. requested.Lines.Select(l => l.Request)], new EvaluationOptions { ReferenceDates = chosen }).Lines.ToDictionary(l => l.Request.Id);
        var useful = sets.Where(s => s.Lines.Any(l => before[l].NeedsAnotherDate && after[l].HasBase && (after[l].HasAll || !before[l].HasBase))).ToList();
        foreach (var line in sets.Except(useful).SelectMany(s => s.Lines).Where(l => before[l].NeedsAnotherDate))
        {
            refused[line] = new Reason(ReasonCodes.NoReferenceDate);
        }

        return new ReferenceOffer(useful, refused);
    }

    /// <summary>Why a date the caller accepted can no longer be used for the lines; null when it can.</summary>
    public IReadOnlyDictionary<string, Reason>? Ineligible(AcceptedDate accepted, IReadOnlyList<LineRequest> lines)
    {
        var evaluated = On(lines, accepted.Date);
        return evaluated.All(l => l.HasBase)
            ? null
            : evaluated.ToDictionary(
                l => l.Request.Id,
                l => l.Gaps.FirstOrDefault(g => Refusals.Contains(g.Code)) ?? new Reason(ReasonCodes.ReferenceDateNotEligible, ("reference", Reason.Day(accepted.Date))));
    }

    private static List<string> Ids(IEnumerable<EvaluatedLine> lines) => [.. lines.Select(l => l.Request.Id)];

    private static Reason Why(IEnumerable<EvaluatedLine> lines) => lines.SelectMany(l => l.Gaps).First(g => g.Definition.AnotherDate);

    // The latest day that supports everything, or else, where the dates of service do not, the base amounts.
    private (DateOnly Day, Reason? Split)? Search(IReadOnlyList<EvaluatedLine> set) =>
        Find(set, l => l.HasAll) is { } all ? (all, null)
        : set.All(l => l.HasBase) || Find(set, l => l.HasBase) is not { } some ? null
        : (some, Why(On([.. set.Select(l => l.Request)], some)));

    private DateOnly? Find(IReadOnlyList<EvaluatedLine> set, Func<EvaluatedLine, bool> supports)
    {
        var lines = set.Select(l => l.Request).ToList();
        return Days(lines).Where(day => On(lines, day).All(supports)).Cast<DateOnly?>().FirstOrDefault();
    }

    // The last day of every stretch over which nothing changes, newest first.
    private IEnumerable<DateOnly> Days(IReadOnlyList<LineRequest> lines)
    {
        var before = lines.Min(l => l.DateOfService);
        return Changes(lines).Append(before).Where(day => day <= before && day > DateOnly.MinValue).Select(day => day.AddDays(-1)).Distinct().OrderDescending();
    }

    private Reason WhyNot(EvaluatedLine line)
    {
        foreach (var day in Days([line.Request]))
        {
            var gap = On([line.Request], day)[0].Gaps.FirstOrDefault(g => g.Code is ReasonCodes.ContractorPriced or ReasonCodes.NotImplementedInRelease);
            if (gap is not null)
            {
                return gap;
            }
        }

        return new Reason(ReasonCodes.NoReferenceDate);
    }

    private IReadOnlyList<EvaluatedLine> On(IReadOnlyList<LineRequest> lines, DateOnly day) =>
        Evaluate(lines, new EvaluationOptions { ReferenceDates = lines.ToDictionary(l => l.Id, _ => day) }).Lines;

    private Evaluation Evaluate(IReadOnlyList<LineRequest> lines, EvaluationOptions options) =>
        Evaluation.Of(systems, request is null ? new PricingRequest { Lines = lines } : request with { Lines = lines }, data, options);

    private IEnumerable<DateOnly> Changes(IReadOnlyList<LineRequest> lines)
    {
        var rules = systems.SelectMany(s => s.Changes
            .Concat(s.MethodChanges.Select(m => m.From))
            .Concat(s.Adjustments.SelectMany(a => new[] { a.Dates.From, a.Dates.Until })));
        var codes = data.Codes.Releases.SelectMany(r => lines
            .SelectMany(l => l.Modifiers.Select(m => r.Data.Modifiers.GetValueOrDefault(m)).Append(r.Data.Codes.GetValueOrDefault(l.Code)))
            .OfType<CodeEntry>()
            .SelectMany(e => e.LastDay is { } last ? new[] { e.Added, last.AddDays(1) } : [e.Added]));
        return data.Changes.Concat(rules).Concat(codes).Concat(data.RowStarts(lines.Select(l => l.Code))).Where(d => d > DateOnly.MinValue && d < DateOnly.MaxValue).Distinct().Order();
    }
}
