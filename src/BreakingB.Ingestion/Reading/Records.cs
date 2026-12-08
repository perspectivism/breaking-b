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
public sealed record FieldPosition(string Field, string PublishedName, int Position, int? Length, bool ByAlias);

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

/// <summary>HCPCS code shapes. Level I is licensed; only its shape is known here (CPT-09).</summary>
public static class CodeShape
{
    public static bool IsLevelTwo(string code) =>
        code.Length == 5 && code[0] is >= 'A' and <= 'V' && code.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;

    /// <summary>Anything that starts like Level I counts, so an unknown form is never let through.</summary>
    public static bool IsLevelOne(string code) => code.Length == 5 && char.IsAsciiDigit(code[0]);
}
