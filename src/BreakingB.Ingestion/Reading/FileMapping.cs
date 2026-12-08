namespace BreakingB.Ingestion.Reading;

/// <summary>How one kind of file in a release becomes rows of a table (ING-04, ING-12).</summary>
public sealed class FileMapping
{
    /// <summary>The target, one of <see cref="Storage.LoadTarget"/>'s tables.</summary>
    public required string Table { get; init; }

    /// <summary>Pattern for the archive member's whole name.</summary>
    public required string Member { get; init; }

    public required MappedFormat Format { get; init; }

    /// <summary>The record layout published beside a fixed-width file, which its fields must agree with.</summary>
    public LayoutRule? Layout { get; init; }

    public required DateRule Dates { get; init; }

    public required Dictionary<string, FieldMapping> Fields { get; init; }

    /// <summary>Columns known and not used. Any other unmapped column is a layout change.</summary>
    public List<string> Ignore { get; init; } = [];

    internal void Check()
    {
        _ = Sources.SourceDefinition.Pattern(Member);
        if (Ignore.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidDataException($"The mapping for {Table} ignores a blank name.");
        }

        if (Fields.Count == 0)
        {
            throw new InvalidDataException($"The mapping for {Table} has no fields.");
        }

        if (Layout is not null)
        {
            _ = Sources.SourceDefinition.Pattern(Layout.Member);
        }

        foreach (var (name, field) in Fields)
        {
            if (field is null || field.Aliases.Any(string.IsNullOrWhiteSpace) || field.Values.Values.Any(string.IsNullOrWhiteSpace)
                || (field.Column is not null && string.IsNullOrWhiteSpace(field.Column)))
            {
                throw new InvalidDataException($"{Table}.{name} has a blank part.");
            }

            var positioned = field.Start > 0 && field.Length > 0;
            if (field.AbsentBefore is not null && (Dates.Text is null || !field.BlankIsMissing))
            {
                throw new InvalidDataException($"{Table}.{name}: absentBefore needs dates.text and blankIsMissing.");
            }

            if (Format == MappedFormat.Fixed ? !positioned : positioned || field.Column is null)
            {
                throw new InvalidDataException($"{Table}.{name} needs {(Format == MappedFormat.Fixed ? "start and length" : "column only")}.");
            }
        }

        if (Fields.Values.Count(f => f.Type == FieldType.YearQuarter) > 1)
        {
            throw new InvalidDataException($"{Table} has more than one year and quarter.");
        }

        Dates.Check(this);
        Storage.LoadTarget.Find(Table).Check(this);
    }
}

public enum MappedFormat
{
    /// <summary>Separated by commas or tabs.</summary>
    Csv,
    Fixed,
}

public sealed class LayoutRule
{
    public required string Member { get; init; }

    /// <summary>How the layout orders each field's numbers.</summary>
    public LayoutOrder Order { get; init; }
}

public enum LayoutOrder
{
    BeginEndLength,
    LengthBeginEnd,
}

/// <summary>Where the service dates come from; exactly one is set. Never assumed (ING-22).</summary>
public sealed class DateRule
{
    /// <summary>Pattern with <c>from</c> and <c>to</c> dates, in the rows above the column names.</summary>
    public string? Text { get; init; }

    /// <summary>The year in the release's link: the file covers that calendar year.</summary>
    public bool LinkYear { get; init; }

    /// <summary>Every row's year and quarter; the file covers that year up to the quarter's end (GEO-01).</summary>
    public bool YearToQuarter { get; init; }

    internal void Check(FileMapping mapping)
    {
        if ((Text is null ? 0 : 1) + (LinkYear ? 1 : 0) + (YearToQuarter ? 1 : 0) != 1)
        {
            throw new InvalidDataException($"{mapping.Table} needs exactly one rule for its dates.");
        }

        if (Text is not null)
        {
            var groups = Sources.SourceDefinition.Pattern(Text).GetGroupNames();
            if (mapping.Format != MappedFormat.Csv || !groups.Contains("from") || !groups.Contains("to"))
            {
                throw new InvalidDataException("dates.text needs (?<from>) and (?<to>) groups, in a CSV file.");
            }
        }

        if (YearToQuarter && mapping.Fields.Values.All(f => f.Type != FieldType.YearQuarter))
        {
            throw new InvalidDataException("dates.yearToQuarter needs a yearQuarter field.");
        }
    }
}

public sealed class FieldMapping
{
    /// <summary>The column's name, or the field's name in a fixed-width layout.</summary>
    public string? Column { get; init; }

    /// <summary>Other names the column is known to have had.</summary>
    public List<string> Aliases { get; init; } = [];

    /// <summary>First character, from 1.</summary>
    public int Start { get; init; }

    public int Length { get; init; }

    public required FieldType Type { get; init; }

    /// <summary>Files for dates before this day lack the column, so its values are missing.</summary>
    public DateOnly? AbsentBefore { get; init; }

    /// <summary>Whether a blank is a missing value; otherwise a blank is an error (ING-05).</summary>
    public bool BlankIsMissing { get; init; }

    /// <summary>Whether a zero is a missing value, because the layout does not define it as an amount.</summary>
    public bool ZeroIsMissing { get; init; }

    /// <summary>Text the layout uses for "not applicable".</summary>
    public string? NotApplicable { get; init; }

    /// <summary>For a <see cref="FieldType.Choice"/>: each published value, with what to store.</summary>
    public Dictionary<string, string> Values { get; init; } = [];
}

public enum FieldType
{
    /// <summary>One of the listed values.</summary>
    Choice,

    /// <summary>A HCPCS code.</summary>
    Code,

    /// <summary>A number with decimals, such as a percentage.</summary>
    Number,

    /// <summary>An amount, with or without a dollar sign and commas.</summary>
    Money,

    Text,

    /// <summary>YYYYQ.</summary>
    YearQuarter,
}
