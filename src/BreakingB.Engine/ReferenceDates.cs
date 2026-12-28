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

        // A line that nearer data refuses, such as one with a code Medicare stopped paying, gets no older rates and moves no
        // other line's date.
        var refused = new Dictionary<string, Reason>();
        var on = new Dictionary<string, DateOnly>();
        foreach (var (id, last) in Nearest([.. lines.Where(l => l.NeedsAnotherDate).Select(l => l.Request)], [.. lines.Select(l => l.Request)]))
        {
            if (Refuses(last))
            {
                refused.Add(id, Why(last) ?? new Reason(ReasonCodes.NoReferenceDate));
                on.Add(id, last.Basis.Day);
            }
        }

        lines.RemoveAll(l => refused.ContainsKey(l.Request.Id));
        if (!lines.Any(l => l.NeedsAnotherDate))
        {
            return new ReferenceOffer([], refused) { RefusedOn = on };
        }

        // One date for the encounter, if it supports everything.
        if (Find(lines, l => l.HasAll) is { } common)
        {
            return Useful(requested, [new OfferedSet(Ids(lines), common, true, Why(lines))], refused, on);
        }

        var own = lines.Where(l => l.NeedsAnotherDate).Select(l => (l.Request, Best: Search([l]))).Where(l => l.Best is not null)
            .ToDictionary(l => l.Request.Id, l => l.Best!.Value.Day);
        var sets = new List<OfferedSet>();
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
                        refused.Add(line.Request.Id, new Reason(ReasonCodes.NoReferenceDate));
                    }
                }
            }
        }

        return Useful(requested, sets, refused, on);
    }

    // The offer without the sets that would give nothing on the whole claim, where a line left out of them can hold back their
    // amounts, as with a service paid only beside another.
    private ReferenceOffer Useful(Evaluation requested, IReadOnlyList<OfferedSet> sets, Dictionary<string, Reason> refused, Dictionary<string, DateOnly> on)
    {
        var before = requested.Lines.ToDictionary(l => l.Request.Id);
        var chosen = sets.SelectMany(s => s.Lines.Select(l => (Line: l, s.Date))).ToDictionary(c => c.Line, c => c.Date);
        IReadOnlyList<LineRequest> claim = [.. requested.Lines.Select(l => l.Request)];
        var offer = new ReferenceOffer(sets, refused) { RefusedOn = on };
        var after = Evaluate(claim, new EvaluationOptions { ReferenceDates = chosen, LeftOut = CodingEdits.NotValid(refused), Beside = Beside(claim, offer, chosen) }).Lines.ToDictionary(l => l.Request.Id);
        var useful = sets.Where(s => s.Lines.Any(l => before[l].NeedsAnotherDate && after[l].HasBase && (after[l].HasAll || !before[l].HasBase))).ToList();
        foreach (var (line, date) in sets.Except(useful).SelectMany(s => s.Lines.Select(l => (l, s.Date))).Where(l => before[l.l].NeedsAnotherDate))
        {
            // Another line that no date can price is said, since correcting that one is what helps.
            refused[line] = after[line].Gaps.FirstOrDefault(g => g.Code == ReasonCodes.LinkedLineUnavailable) ?? new Reason(ReasonCodes.NoReferenceDate);
            on[line] = date;
        }

        return new ReferenceOffer(useful, refused) { RefusedOn = on };
    }

    /// <summary>
    /// The days to see each refused line on beside the lines priced with earlier rates, so that the rules across lines count it
    /// as they do on a date with rates. One whose code or modifier is not valid is left out instead.
    /// </summary>
    /// <param name="chosen">By line, the earlier day it is priced on.</param>
    public IReadOnlyDictionary<string, (IReadOnlyList<DateOnly> Days, Reason Why)> Beside(IReadOnlyList<LineRequest> claim, ReferenceOffer? offer, IReadOnlyDictionary<string, DateOnly> chosen)
    {
        var beside = new Dictionary<string, (IReadOnlyList<DateOnly>, Reason)>();
        if (offer is null || chosen.Count == 0)
        {
            return beside;
        }

        var on = new Dictionary<DateOnly, Dictionary<string, EvaluatedLine>>();
        var invalid = CodingEdits.NotValid(offer.Refused);
        foreach (var line in claim.Where(l => !chosen.ContainsKey(l.Id) && !invalid.ContainsKey(l.Id)))
        {
            if (!offer.RefusedOn.TryGetValue(line.Id, out var last))
            {
                continue;
            }

            // The day of the lines at the same place first: a hospital's packaging and edits see its whole claim on one day,
            // which is an earlier one where its other fee schedules have newer rates. Then its own, and those of newer rates.
            var days = claim.Where(l => chosen.ContainsKey(l.Id)).Select(l => (Same: l.Setting == line.Setting, Day: chosen[l.Id])).ToList();
            List<DateOnly> seen =
            [
                .. days.Where(d => d.Day <= last).OrderByDescending(d => d.Same).ThenBy(d => line.Setting == OppsSystem.Setting ? d.Day.DayNumber : -d.Day.DayNumber).Select(d => d.Day)
                    .Append(last).Concat(days.Select(d => d.Day)).Distinct().Where(d => WithoutEstimate(line.Id, d)),
            ];
            if (seen.Count > 0)
            {
                beside.Add(line.Id, (seen, offer.Refused[line.Id]));
            }
        }

        return beside;

        // Whether the day's data has the line and gives it no amount.
        bool WithoutEstimate(string id, DateOnly day)
        {
            if (!on.TryGetValue(day, out var lines))
            {
                on[day] = lines = On(claim, day).ToDictionary(l => l.Request.Id);
            }

            return !lines[id].HasBase && !CodingEdits.IsInvalid(lines[id].Gap);
        }
    }

    /// <summary>Why a date the caller accepted can no longer be used for the lines; null when it can.</summary>
    public IReadOnlyDictionary<string, Reason>? Ineligible(AcceptedDate accepted, IReadOnlyList<LineRequest> lines)
    {
        var evaluated = On(lines, accepted.Date);
        var nearer = Nearest(lines, lines).Where(l => Refuses(l.Value) && l.Value.Basis.Day > accepted.Date).ToDictionary();
        return nearer.Count == 0 && evaluated.All(l => l.HasBase)
            ? null
            : evaluated.ToDictionary(
                l => l.Request.Id,
                l => nearer.GetValueOrDefault(l.Request.Id, l).Gaps.FirstOrDefault(g => Refusals.Contains(g.Code)) ?? new Reason(ReasonCodes.ReferenceDateNotEligible, ("reference", Reason.Day(accepted.Date))));
    }

    /// <summary>
    /// Each line on the last day before its date of service that has the data to say whether it is paid, whatever it says;
    /// none for a line no loaded day has the data for.
    /// </summary>
    /// <param name="claim">All the lines evaluated together, since some are paid only beside another.</param>
    public IReadOnlyDictionary<string, EvaluatedLine> Nearest(IReadOnlyList<LineRequest> lines, IReadOnlyList<LineRequest> claim)
    {
        var found = new Dictionary<string, EvaluatedLine>();
        var valid = new Dictionary<string, EvaluatedLine>();
        foreach (var day in Days(lines, [.. lines.Select(l => l.DateOfService)]))
        {
            var seen = On(claim, day).Where(l => day < l.Request.DateOfService && lines.Any(o => o.Id == l.Request.Id)).ToList();
            foreach (var line in seen.Where(l => !CodingEdits.IsInvalid(l.Gap) && data.Codes.On(day) is not null))
            {
                // The newest that says more than which rates are missing, else the newest.
                if (!valid.TryGetValue(line.Request.Id, out var newest) || (line.Drafts.Any(d => d.Gaps.Any(g => !g.Definition.AnotherDate)) && newest.Gaps.All(g => g.Definition.AnotherDate)))
                {
                    valid[line.Request.Id] = line;
                }
            }

            foreach (var line in seen.Where(l => l.HasBase || Refuses(l)))
            {
                // Older data that does not have the code says nothing of a line that newer data has it for.
                // So does older data without the row of a code that a newer fee schedule lists.
                found.TryAdd(line.Request.Id, valid.TryGetValue(line.Request.Id, out var newer) && (CodingEdits.IsInvalid(line.Gap) || (line.Gap?.Code == ReasonCodes.NoPaymentSystem && newer.Drafts.Count > 0)) ? Refused(newer) : line);
            }

            if (found.Count == lines.Count)
            {
                break;
            }
        }

        return found;
    }

    // A line the newest data has the code for but not every rate, and older data does not have at all: no day can price it,
    // for what the newest says besides the missing rates, such as of its ZIP code.
    private static EvaluatedLine Refused(EvaluatedLine line) =>
        new(line.Request, line.Basis) { Gap = line.Gaps.FirstOrDefault(g => !g.Definition.AnotherDate) ?? new Reason(ReasonCodes.NoReferenceDate) };

    /// <summary>Whether the data for the day is there and gives the line no amount.</summary>
    public static bool Refuses(EvaluatedLine line) =>
        !line.HasBase && line.Gaps.Any() && !line.Gaps.Any(g => g.Definition.AnotherDate || g.Code == ReasonCodes.StillLoading);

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
        return Days(lines, [lines.Min(l => l.DateOfService)]).Select(day => (Day: day, Lines: On(lines, day))).TakeWhile(d => !d.Lines.Any(Refuses))
            .Where(d => d.Lines.All(supports)).Select(d => (DateOnly?)d.Day).FirstOrDefault();
    }

    // The last day of every stretch over which nothing changes, and the day before each date given, newest first.
    private IEnumerable<DateOnly> Days(IReadOnlyList<LineRequest> lines, IReadOnlyList<DateOnly> before) =>
        Changes(lines).Concat(before).Where(day => before.Any(b => day <= b) && day > DateOnly.MinValue).Select(day => day.AddDays(-1)).Distinct().OrderDescending();

    /// <summary>
    /// Why the nearest data refuses a line, in words for its date of service; null where that data only has a code or modifier
    /// starting later, which may be good on that date.
    /// </summary>
    public static Reason? Why(EvaluatedLine refused) => refused.Gaps.First() switch
    {
        { Code: ReasonCodes.CodeNotYet or ReasonCodes.ModifierNotYet } => null,
        { Code: ReasonCodes.CodeUnknown } unknown => Before(ReasonCodes.CodeUnknownBefore, unknown),
        { Code: ReasonCodes.ModifierUnknown } unknown => Before(ReasonCodes.ModifierUnknownBefore, unknown),
        { Code: ReasonCodes.ZipUnknown } unknown => Before(ReasonCodes.ZipUnknownBefore, unknown),
        var gap => gap,
    };

    // The same, said of the day it was looked up on.
    private static Reason Before(string code, Reason unknown) => new(code, [.. unknown.Details.Select(d => (d.Key, d.Value))]);

    /// <summary>A line on the first later day with a code set, for what its code is; its rates are never used for an older date.</summary>
    public EvaluatedLine? Later(LineRequest line)
    {
        var days = data.Codes.Releases.SelectMany(r => r.Serves).Select(s => s.From).Where(d => d > line.DateOfService).ToList();
        return days.Count == 0 ? null : On([line], days.Min())[0];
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
