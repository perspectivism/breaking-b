namespace BreakingB.Ingestion.Reading;

public enum ValueKind
{
    Missing,
    NotApplicable,
    Present,
}

/// <summary>A field's value. Missing, not applicable and zero stay apart (ING-05).</summary>
public readonly record struct FieldValue(ValueKind Kind, object? Value)
{
    public static FieldValue Missing => new(ValueKind.Missing, null);

    public static FieldValue NotApplicable => new(ValueKind.NotApplicable, null);

    public static FieldValue Of(object value) => new(ValueKind.Present, value);
}

/// <summary>One row, with its place in the source: the record's number in its file, from 1 (EXP-03).</summary>
public sealed record SourceRecord(int Row, IReadOnlyDictionary<string, FieldValue> Fields);

/// <summary>Where a field was found: its published name, and its column or first character, from 1.</summary>
public sealed record FieldPosition(string Field, string PublishedName, int Position, int? Length, bool ByAlias)
{
    /// <summary>The field's name for one of the columns that a <see cref="SpreadRule"/> spreads.</summary>
    public static string Spread(string field, string column) => $"{field}: {column}";
}

/// <summary>
/// What differs from the mapping (ING-14). Samples are present only where they may be shown. Types give, for a missing
/// column, the type the mapping expects, and for a new column with samples, the type its samples look like.
/// </summary>
public sealed record LayoutDiff(
    IReadOnlyList<string> Missing, IReadOnlyList<string> Unexpected, IReadOnlyDictionary<string, IReadOnlyList<string>> Samples)
{
    public IReadOnlyDictionary<string, string> Types { get; init; } = new Dictionary<string, string>();

    /// <summary>A field type as source definitions spell it, such as money or year_quarter.</summary>
    public static string Spelled(FieldType type) =>
        System.Text.RegularExpressions.Regex.Replace(type.ToString(), "(?<=[a-z])(?=[A-Z])", "_").ToLowerInvariant();

    /// <summary>What sample values look like: date, money, number or text.</summary>
    public static string LooksLike(IReadOnlyList<string> samples) =>
        samples.Count == 0 ? "text"
        : samples.All(v => System.Text.RegularExpressions.Regex.IsMatch(v, @"^((19|20)\d{6}|\d{4}-\d{2}-\d{2}|\d{1,2}/\d{1,2}/\d{4})$")) ? "date"
        : samples.All(v => System.Text.RegularExpressions.Regex.IsMatch(v, @"^\$?-?[\d,]*\.?\d+$"))
            ? (samples.Any(v => v.Contains('$', StringComparison.Ordinal)) ? "money" : "number")
        : "text";
}

/// <summary>The file's structure is not the one mapped.</summary>
public sealed class LayoutException(string message, LayoutDiff diff) : Exception(message)
{
    public LayoutDiff Diff { get; } = diff;
}

/// <summary>The structure is as mapped, but the content cannot be trusted.</summary>
public sealed class ContentException(string message) : Exception(message);

/// <summary>What a release's link says about its dates.</summary>
/// <param name="Stated">The year the link says the data is for, when it says so.</param>
public readonly record struct LinkDates(int Year, int? Month = null, int? Stated = null);
