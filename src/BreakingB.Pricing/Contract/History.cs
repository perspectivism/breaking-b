using System.ComponentModel;
using BreakingB.Engine;

namespace BreakingB.Pricing.Contract;

public sealed record ComparisonBody(
    [property: Description("dates, for two dates, or range.")] string Kind,
    [property: Description("Each date, or each span of days over which the estimate stays the same, in order.")] IReadOnlyList<ComparisonPoint> Points,
    [property: Description("For two dates: each allowed amount on both, the difference and the percentage change.")] IReadOnlyList<DifferenceBody> Differences,
    [property: Description("For two dates: what changed in the inputs of each estimate, from its math.")] IReadOnlyList<ChangeBody> Changes);

/// <param name="From">The first day.</param>
/// <param name="To">The last day; the same as From for a single date.</param>
public sealed record ComparisonPoint(DateOnly From, DateOnly To, IReadOnlyList<PointLine> Lines, IReadOnlyList<PointTotal> Totals);

public sealed record PointLine(
    string Line,
    [property: Description("Null when the line has no estimate at all.")] string? PaymentSystem,
    [property: Description("available or unavailable: the allowed amount's status.")] string Status,
    [property: Description("The allowed amount; null when unavailable, never 0.")] string? Allowed,
    ReasonBody? Reason,
    [property: Description("The releases its math used.")] IReadOnlyList<string> Releases,
    [property: Description("The setting, when the payment system has several (PS-04).")] string? Setting = null,
    [property: Description("qp or notQp, when the status changes the amount (ADJ-10).")] string? QpStatus = null,
    [property: Description("clinician, facility or supplier: who is paid it at a facility with a claim of its own (PS-04).")] string? Payee = null);

public sealed record PointTotal(
    string PaymentSystem,
    [property: Description("complete, subtotal or unavailable.")] string Status,
    string? Allowed,
    [property: Description("The setting, when the payment system has several (PS-04).")] string? Setting = null,
    [property: Description("qp or notQp, when the status changes the amount (ADJ-10).")] string? QpStatus = null,
    [property: Description("clinician, facility or supplier: who is paid it at a facility with a claim of its own (PS-04).")] string? Payee = null);

public sealed record DifferenceBody(
    string Line, string PaymentSystem, string From, string To, string Difference,
    [property: Description("The change as a percentage of the first amount, to one decimal place; null when that is 0.")] string? Percent,
    [property: Description("The setting, when the payment system has several (PS-04).")] string? Setting = null,
    [property: Description("qp or notQp, when the status changes the amount on either date; a date with one rate for both is compared with each (ADJ-10).")] string? QpStatus = null,
    [property: Description("clinician, facility or supplier: who is paid it at a facility with a claim of its own (PS-04).")] string? Payee = null);

public sealed record ChangeBody(
    string Line,
    string PaymentSystem,
    [property: Description("From the two estimates' math, never from AI.")] string Text,
    [property: Description("The setting, when the payment system has several (PS-04).")] string? Setting = null,
    [property: Description("qp or notQp, when the status changes the amount on either date (ADJ-10).")] string? QpStatus = null,
    [property: Description("clinician, facility or supplier: who is paid it at a facility with a claim of its own (PS-04).")] string? Payee = null)
{
    /// <summary>The value that changed, for an answer in words (AI-01).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ChangedValue? Value { get; init; }
}

/// <summary>A named value of the math, on two dates.</summary>
public sealed record ChangedValue(string Name, string From, string To);

/// <summary>The same inputs priced on other dates (EXP-07), from the data the request was priced with.</summary>
internal static class History
{
    /// <summary>The most points a range may have; a longer one is refused, so one request stays small.</summary>
    public const int MostPoints = 60;

    /// <summary>The longest range, in days: ten years.</summary>
    public const int LongestRange = 3653;

    public static (ComparisonBody? Comparison, FieldError? Error) Compare(PricingEngine engine, PricingRequest request, Snapshot data, IReadOnlyList<DateOnly> dates, DateRangeBody? range)
    {
        if (range is null)
        {
            var (first, second) = (Price(engine, request, data, dates[0]), Price(engine, request, data, dates[1]));
            return (new ComparisonBody("dates", [Point(dates[0], dates[0], first), Point(dates[1], dates[1], second)], Differences(first, second), Changes(first, second)), null);
        }

        var days = data.ChangesFor(request.Lines.Select(l => l.Code), request.Lines.SelectMany(l => l.Modifiers), range.From, range.To);
        if (days.Count > MostPoints)
        {
            return (null, new FieldError("dateRange", $"The estimate can change on more than {MostPoints} days in this range; choose a shorter one."));
        }

        // Neighbouring days whose estimates are the same join into one span.
        var points = new List<ComparisonPoint>();
        for (var i = 0; i < days.Count; i++)
        {
            var point = Point(days[i], i + 1 < days.Count ? days[i + 1].AddDays(-1) : range.To, Price(engine, request, data, days[i]));
            if (points.Count > 0 && Same(points[^1], point))
            {
                points[^1] = points[^1] with { To = point.To };
            }
            else
            {
                points.Add(point);
            }
        }

        return (new ComparisonBody("range", points, [], []), null);
    }

    // Every line on the day, as if it were its date of service; no reference date or supplied rate.
    private static Encounter? Price(PricingEngine engine, PricingRequest request, Snapshot data, DateOnly day) =>
        engine.Price(request with { Lines = [.. request.Lines.Select(l => l with { DateOfService = day, SuppliedRate = null })], ReferenceDates = [] }, data).Requested;

    private static ComparisonPoint Point(DateOnly from, DateOnly to, Encounter? priced) => new(
        from,
        to,
        [.. (priced?.Lines ?? []).SelectMany(Lines)],
        [.. (priced?.Totals ?? []).Where(t => t.Kind == AmountKind.Allowed).Select(t => new PointTotal(
            t.System,
            t.Amount.Status == AmountStatus.Unavailable ? "unavailable" : t.Lines.Included.Count == t.Lines.Of ? "complete" : "subtotal",
            Value(t.Amount),
            t.Setting,
            ResultWriter.QpStatus(t.Qualifying),
            ResultWriter.PayeeName(t.Payee)))]);

    private static IEnumerable<PointLine> Lines(LineResult line)
    {
        if (line.Unavailable is not null || line.Estimates.Count == 0)
        {
            yield return new PointLine(line.Line.Id, null, "unavailable", null, line.Unavailable is { } r ? ResultWriter.Reason(r) : null, []);
            yield break;
        }

        foreach (var estimate in line.Estimates)
        {
            var allowed = estimate.Amounts[AmountKind.Allowed];
            yield return new PointLine(
                line.Line.Id,
                estimate.System,
                Value(allowed) is null ? "unavailable" : "available",
                Value(allowed),
                allowed.Reason is { } why && Value(allowed) is null ? ResultWriter.Reason(why) : null,
                [.. Sources(estimate).Select(s => s.ReleaseName).Distinct().Order(StringComparer.Ordinal)],
                estimate.Setting,
                ResultWriter.QpStatus(estimate.Qualifying),
                ResultWriter.PayeeName(estimate.Payee));
        }
    }

    private static bool Same(ComparisonPoint a, ComparisonPoint b) =>
        a.Lines.SequenceEqual(b.Lines, LineComparer.Instance) && a.Totals.SequenceEqual(b.Totals);

    private static string? Value(Amount amount) => amount.Value is { } value ? ResultWriter.Money(value) : null;

    // Each line's estimates on both dates that are the same amount to compare. A year with one rate for every clinician, as
    // before 2026, is compared with each rate of a year that has two (ADJ-10).
    private static IEnumerable<(string Line, LineEstimate First, LineEstimate Second, string? QpStatus)> Pairs(Encounter? first, Encounter? second) =>
        from a in first?.Lines ?? []
        from b in second?.Lines ?? []
        where a.Line.Id == b.Line.Id
        from ea in a.Estimates
        from eb in b.Estimates
        where ea.System == eb.System && ea.Payee == eb.Payee && ea.Setting == eb.Setting
            && (ea.Qualifying == eb.Qualifying || ea.Qualifying is null || eb.Qualifying is null)
        select (a.Line.Id, ea, eb, ResultWriter.QpStatus(ea.Qualifying ?? eb.Qualifying));

    private static IReadOnlyList<DifferenceBody> Differences(Encounter? first, Encounter? second) =>
    [
        .. from pair in Pairs(first, second)
           let a = pair.First.Amounts[AmountKind.Allowed].Value
           let b = pair.Second.Amounts[AmountKind.Allowed].Value
           where a is not null && b is not null
           let moved = b.Value - a.Value
           select new DifferenceBody(pair.Line, pair.First.System, ResultWriter.Money(a.Value), ResultWriter.Money(b.Value), ResultWriter.Money(moved),
               a == 0 ? null : decimal.Round(moved / a.Value * 100, 1, MidpointRounding.AwayFromZero).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
               pair.First.Setting, pair.QpStatus, ResultWriter.PayeeName(pair.First.Payee)),
    ];

    // Each named input whose value or release differs between the two estimates' math.
    private static List<ChangeBody> Changes(Encounter? first, Encounter? second)
    {
        var changes = new List<ChangeBody>();
        foreach (var (line, a, b, qpStatus) in Pairs(first, second))
        {
            var before = Inputs(a);
            foreach (var (own, after) in Inputs(b))
            {
                // A year with one conversion factor for every clinician names it without saying whose it is, so the one for
                // qualifying participants is compared with it, whichever date comes first.
                var plain = own.EndsWith(ForQualifying, StringComparison.Ordinal) ? own[..^ForQualifying.Length] : own;
                var name = before.ContainsKey(own) ? own : plain + ForQualifying;
                if (!before.TryGetValue(own, out var old) && !before.TryGetValue(own == plain ? name : plain, out old)
                    || old.Text == after.Text && old.Release == after.Release)
                {
                    continue;
                }

                var replaced = old.Release is not null && after.Release is not null && old.Release != after.Release ? $"{after.Release} replaced {old.Release}: " : string.Empty;
                changes.Add(new ChangeBody(line, a.System, $"{replaced}{name} {old.Text} to {after.Text}", a.Setting, qpStatus, ResultWriter.PayeeName(a.Payee))
                {
                    Value = new ChangedValue(name, old.Text, after.Text),
                });
            }
        }

        return changes;
    }

    // How the engine names a conversion factor for qualifying participants, after the name of the one for everyone else.
    private const string ForQualifying = " for qualifying Alternative Payment Model participants";

    private static Dictionary<string, (string Text, string? Release)> Inputs(LineEstimate estimate)
    {
        var inputs = new Dictionary<string, (string, string?)>();
        foreach (var step in estimate.Trace)
        {
            foreach (var value in step.Inputs.Where(v => v.Source is RowSource or PolicySource))
            {
                inputs.TryAdd(value.Name, (value.ToString(), (value.Source as RowSource)?.ReleaseName));
            }
        }

        return inputs;
    }

    private static IEnumerable<RowSource> Sources(LineEstimate estimate) =>
        estimate.Trace.SelectMany(s => s.Inputs.Select(i => i.Source).Concat(s.Facts.Select(f => f.Source))).OfType<RowSource>();

    private sealed class LineComparer : IEqualityComparer<PointLine>
    {
        public static readonly LineComparer Instance = new();

        public bool Equals(PointLine? x, PointLine? y) =>
            x is not null && y is not null && x.Line == y.Line && x.PaymentSystem == y.PaymentSystem && x.Payee == y.Payee && x.Setting == y.Setting && x.QpStatus == y.QpStatus
            && x.Status == y.Status && x.Allowed == y.Allowed
            && x.Reason?.Reason == y.Reason?.Reason && x.Releases.SequenceEqual(y.Releases);

        public int GetHashCode(PointLine obj) => HashCode.Combine(obj.Line, obj.PaymentSystem, obj.Allowed);
    }
}
