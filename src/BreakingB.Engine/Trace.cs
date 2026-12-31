using System.Globalization;

namespace BreakingB.Engine;

public enum Operation
{
    /// <summary>The value as it is.</summary>
    Take,
    Add,
    Subtract,
    Multiply,
    Divide,
    LesserOf,
    GreaterOf,
}

/// <summary>Where a value came from (EXP-03).</summary>
public abstract record ValueSource;

/// <summary>A published value.</summary>
/// <param name="Field">The loaded field; the provenance store knows its published name and position.</param>
public sealed record RowSource(string Dataset, Guid Release, string ReleaseName, FileRow Row, string Field) : ValueSource
{
    /// <summary>What a person would call the dataset.</summary>
    public string? Title { get; init; }

    /// <summary>The dates of service the release prices around the day priced.</summary>
    public DateRange? Effective { get; init; }

    /// <summary>
    /// How CMS sets a published amount, in words, with its source, or why the row is of another release's file; null when
    /// there is nothing to say.
    /// </summary>
    public string? Method { get; init; }
}

/// <summary>Something the caller entered.</summary>
public sealed record EntrySource(string Input) : ValueSource;

/// <summary>The result of a step.</summary>
/// <param name="Line">The line whose trace it is in, when it is in another estimate's.</param>
/// <param name="Of">Which of that line's estimates.</param>
public sealed record StepSource(int Step, string? Line = null, EstimateKey? Of = null) : ValueSource;

/// <summary>Tells a line's estimates apart.</summary>
public sealed record EstimateKey(string System, Payee? Payee, string? Setting, bool? Qualifying);

/// <summary>An amount or percentage from law or CMS policy.</summary>
public sealed record PolicySource(PolicyParameter Parameter) : ValueSource;

/// <summary>A number that the step's rule states.</summary>
public sealed record StatedByRule(string Rule) : ValueSource;

/// <summary>A rate the caller supplied.</summary>
public sealed record SuppliedSource(SuppliedRate Rate) : ValueSource;

public enum ValueFormat
{
    Dollars,
    Number,
    Percent,
}

/// <param name="Name">What the value is.</param>
public sealed record TraceValue(string Name, decimal Value, ValueSource Source, ValueFormat Format = ValueFormat.Dollars)
{
    public override string ToString() => Format switch
    {
        ValueFormat.Dollars => Value.ToString("$0.00##", CultureInfo.InvariantCulture),
        ValueFormat.Percent => (Value * 100).ToString("0.####", CultureInfo.InvariantCulture) + "%",
        _ => Value.ToString("0.####", CultureInfo.InvariantCulture),
    };
}

/// <summary>Something that is not a number and decided a step, such as the state.</summary>
public sealed record TraceFact(string Name, string Value, ValueSource Source);

/// <summary>When the trace differs by whether the deductible is met, the case a step belongs to.</summary>
public enum DeductibleCase
{
    Met,
    NotMet,
}

/// <summary>One step of a calculation: one operation on the inputs, left to right (EXP-01).</summary>
/// <param name="Rule">Its ID in the <see cref="RuleCatalog"/>, which has its source.</param>
/// <param name="RoundedToCents">Whether the result was rounded, half a cent up (ENG-04).</param>
/// <param name="Case">The case it belongs to; null when both.</param>
public sealed record TraceStep(
    int Number, string Rule, Operation Operation, IReadOnlyList<TraceValue> Inputs, IReadOnlyList<TraceFact> Facts, TraceValue Result, bool RoundedToCents, DeductibleCase? Case)
{
    /// <summary>
    /// The decimal places the result was rounded to, half up, when not cents: one for anesthesia time units, four for a
    /// wage index CMS's OPPS Pricer caps.
    /// </summary>
    public int? RoundedToPlaces { get; init; }

    /// <summary>Whether the result was rounded to one decimal, half up, as CMS does with anesthesia time units.</summary>
    public bool RoundedToTenths => RoundedToPlaces == 1;

    /// <summary>With names: "Fee × Units".</summary>
    public string Formula => Write(Inputs.Select(i => i.Name));

    /// <summary>With numbers: "$10.00 × 2".</summary>
    public string Substituted => Write(Inputs.Select(i => i.ToString()));

    private string Write(IEnumerable<string> inputs) => Operation switch
    {
        Operation.LesserOf => $"lesser of {string.Join(" and ", inputs)}",
        Operation.GreaterOf => $"greater of {string.Join(" and ", inputs)}",
        _ => string.Join(Operation switch { Operation.Add => " + ", Operation.Subtract => " − ", Operation.Multiply => " × ", _ => " ÷ " }, inputs),
    };
}

/// <summary>Calculates, and keeps every step.</summary>
public sealed class Trace
{
    private readonly List<TraceStep> _steps = [];

    public IReadOnlyList<TraceStep> Steps => _steps;

    /// <summary>Forgets the steps: what they led to does not stand.</summary>
    internal void Clear() => _steps.Clear();

    /// <summary>A copy whose later steps leave this one as it is.</summary>
    internal Trace Copy()
    {
        var copy = new Trace();
        copy._steps.AddRange(_steps);
        return copy;
    }

    /// <summary>Calculates a step and returns its result, for the next ones.</summary>
    public TraceValue Add(string rule, string name, Operation operation, IReadOnlyList<TraceValue> inputs, bool round = false, IReadOnlyList<TraceFact>? facts = null, DeductibleCase? when = null)
    {
        var result = new TraceValue(name, Calculate(operation, inputs.Select(i => i.Value), round), new StepSource(_steps.Count + 1));
        _steps.Add(new TraceStep(_steps.Count + 1, rule, operation, inputs, facts ?? [], result, round, when));
        return result;
    }

    /// <summary>Calculates a step whose result is rounded to one decimal, half up.</summary>
    public TraceValue AddRoundedToTenths(string rule, string name, Operation operation, IReadOnlyList<TraceValue> inputs) =>
        AddRounded(rule, name, operation, inputs, 1);

    /// <summary>Calculates a step whose result, a number, is rounded half up to the places given.</summary>
    public TraceValue AddRounded(string rule, string name, Operation operation, IReadOnlyList<TraceValue> inputs, int places, IReadOnlyList<TraceFact>? facts = null)
    {
        var result = new TraceValue(name, Math.Round(Calculate(operation, inputs.Select(i => i.Value), false), places, MidpointRounding.AwayFromZero), new StepSource(_steps.Count + 1), ValueFormat.Number);
        _steps.Add(new TraceStep(_steps.Count + 1, rule, operation, inputs, facts ?? [], result, false, null) { RoundedToPlaces = places });
        return result;
    }

    /// <summary>Calculates a step whose result is no amount of money, such as a wage index or a share, not rounded.</summary>
    public TraceValue AddNumber(string rule, string name, Operation operation, IReadOnlyList<TraceValue> inputs, IReadOnlyList<TraceFact>? facts = null, ValueFormat format = ValueFormat.Number)
    {
        var result = new TraceValue(name, Calculate(operation, inputs.Select(i => i.Value), false), new StepSource(_steps.Count + 1), format);
        _steps.Add(new TraceStep(_steps.Count + 1, rule, operation, inputs, facts ?? [], result, false, null));
        return result;
    }

    /// <summary>The one place where anything is calculated.</summary>
    public static decimal Calculate(Operation operation, IEnumerable<decimal> inputs, bool round)
    {
        var result = inputs.Aggregate((a, b) => operation switch
        {
            Operation.Add => a + b,
            Operation.Subtract => a - b,
            Operation.Multiply => a * b,
            Operation.Divide => a / b,
            Operation.LesserOf => Math.Min(a, b),
            Operation.GreaterOf => Math.Max(a, b),
            _ => throw new ArgumentException("A value taken as it is stands alone.", nameof(operation)),
        });
        return round ? Math.Round(result, 2, MidpointRounding.AwayFromZero) : result;
    }
}
