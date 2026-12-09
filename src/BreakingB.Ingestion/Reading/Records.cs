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

/// <summary>What differs from the mapping (ING-14). Samples are present only where they may be shown.</summary>
public sealed record LayoutDiff(
    IReadOnlyList<string> Missing, IReadOnlyList<string> Unexpected, IReadOnlyDictionary<string, IReadOnlyList<string>> Samples);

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

/// <summary>
/// HCPCS code and modifier shapes. Level I is licensed, so without a license only what is surely Level II is kept;
/// nothing is kept for not looking like Level I (CPT-09).
/// </summary>
public static partial class CodeShape
{
    public static bool IsLevelTwo(string code) =>
        code.Length == 5 && code[0] is >= 'A' and <= 'V' && code.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;

    public static bool IsLevelOne(string code) => code.Length == 5 && char.IsAsciiDigit(code[0]);

    public static bool IsLevelTwoModifier(string modifier) =>
        modifier.Length == 2 && char.IsAsciiLetterUpper(modifier[0]) && (char.IsAsciiLetterUpper(modifier[1]) || char.IsAsciiDigit(modifier[1]));

    public static bool IsLevelOneModifier(string modifier) => modifier.Length == 2 && char.IsAsciiDigit(modifier[0]);

    /// <summary>Whether a word in the text could be a Level I code. Quantities such as 10000 count too.</summary>
    public static bool MayQuoteLevelOne(string text) => LevelOneWord().IsMatch(text);

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![0-9A-Za-z])[0-9]{4}[0-9A-Za-z](?![0-9A-Za-z])")]
    private static partial System.Text.RegularExpressions.Regex LevelOneWord();
}
