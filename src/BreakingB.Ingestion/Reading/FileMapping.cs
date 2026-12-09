namespace BreakingB.Ingestion.Reading;

/// <summary>How one kind of file in a release becomes rows of a table (ING-04, ING-12).</summary>
public sealed class FileMapping
{
    /// <summary>The target, one of <see cref="Storage.LoadTarget"/>'s tables.</summary>
    public required string Table { get; init; }

    /// <summary>Pattern for the archive member's whole name.</summary>
    public required string Member { get; init; }

    /// <summary>Releases for earlier dates lack the file.</summary>
    public DateOnly? AbsentBefore { get; init; }

    public required MappedFormat Format { get; init; }

    /// <summary>The record layout published beside a fixed-width file, which its fields must agree with.</summary>
    public LayoutRule? Layout { get; init; }

    /// <summary>For a fixed-width file with several kinds of record: which ones hold this table's rows.</summary>
    public RecordRule? Records { get; init; }

    public required DateRule Dates { get; init; }

    public required Dictionary<string, FieldMapping> Fields { get; init; }

    /// <summary>For a grid with a column for each place: how every other column becomes rows of its own.</summary>
    public SpreadRule? Spread { get; init; }

    /// <summary>Columns known and not used. Any other unmapped column is a layout change.</summary>
    public List<string> Ignore { get; init; } = [];

    /// <summary>Pattern for how the notes below the last row begin.</summary>
    public string? Notes { get; init; }

    internal void Check()
    {
        _ = Sources.SourceDefinition.Pattern(Member);
        if (Ignore.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidDataException($"The mapping for {Table} ignores a blank name.");
        }

        if (Notes is not null)
        {
            _ = Sources.SourceDefinition.Pattern(Notes);
        }

        if ((Spread is not null || Notes is not null) && Format == MappedFormat.Fixed)
        {
            throw new InvalidDataException($"The mapping for {Table}: spread and notes are for files with column names.");
        }

        if (Spread is not null && (Fields.ContainsKey(Spread.Name) || Fields.ContainsKey(Spread.Value) || Spread.Name == Spread.Value))
        {
            throw new InvalidDataException($"The mapping for {Table} fills a column twice.");
        }

        if (Fields.Count == 0)
        {
            throw new InvalidDataException($"The mapping for {Table} has no fields.");
        }

        if (Layout is not null)
        {
            _ = Sources.SourceDefinition.Pattern(Layout.Member);
        }

        if ((Layout is not null || Records is not null) && Format != MappedFormat.Fixed)
        {
            throw new InvalidDataException($"The mapping for {Table}: layout and records are for fixed-width files.");
        }

        if (AbsentBefore is not null && !Dates.OtherFiles)
        {
            throw new InvalidDataException($"The mapping for {Table}: absentBefore needs dates.otherFiles.");
        }

        Records?.Check(Table);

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

            if (field.Type == FieldType.Description && !field.BlankIsMissing)
            {
                throw new InvalidDataException($"{Table}.{name}: a description needs blankIsMissing, because it can be left out.");
            }

            if (field.BlankIsNone && (field.Type != FieldType.Modifier || field.BlankIsMissing))
            {
                throw new InvalidDataException($"{Table}.{name}: blankIsNone is for a modifier, instead of blankIsMissing.");
            }

            if (field.Continues && (Records?.Next is null || field.Type is not (FieldType.Description or FieldType.Text)))
            {
                throw new InvalidDataException($"{Table}.{name}: only text continues, and only with records.next.");
            }

            if (Format == MappedFormat.Fixed ? !positioned : positioned || field.Column is null)
            {
                throw new InvalidDataException($"{Table}.{name} needs {(Format == MappedFormat.Fixed ? "start and length" : "column only")}.");
            }
        }

        if (Fields.Values.Count(f => f.Type is FieldType.Year or FieldType.YearQuarter) > 1)
        {
            throw new InvalidDataException($"{Table} has more than one year.");
        }

        Dates.Check(this);
        Storage.LoadTarget.Find(Table).Check(this);
    }
}

public enum MappedFormat
{
    /// <summary>Separated by commas or tabs.</summary>
    Csv,

    /// <summary>A workbook with one sheet.</summary>
    Excel,
    Fixed,
}

public sealed class LayoutRule
{
    public required string Member { get; init; }

    /// <summary>How the layout orders each field's numbers.</summary>
    public LayoutOrder Order { get; init; }

    /// <summary>Other words the layout must contain, such as what a value means.</summary>
    public List<string> Says { get; init; } = [];
}

/// <summary>Each cell of the spread columns becomes a row, beside the mapped fields of its own row.</summary>
public sealed class SpreadRule
{
    /// <summary>The table's column for the name above the cell.</summary>
    public required string Name { get; init; }

    /// <summary>The table's column for the amount in it.</summary>
    public required string Value { get; init; }

    /// <summary>What a cell holds when there is no amount, so no row.</summary>
    public string? None { get; init; }
}

/// <summary>What the text at one place of each line says about the line.</summary>
public sealed class RecordRule
{
    /// <summary>The place's name in the layout.</summary>
    public required string Column { get; init; }

    /// <summary>Its first character, from 1.</summary>
    public required int Start { get; init; }

    /// <summary>On the first line of a row.</summary>
    public required string First { get; init; }

    /// <summary>On a line that continues the row above.</summary>
    public string? Next { get; init; }

    /// <summary>On lines that are not for this table. Anything else is an error.</summary>
    public List<string> Skip { get; init; } = [];

    internal int Length => First.Length;

    internal void Check(string table)
    {
        var kinds = Skip.Append(First).Concat(Next is null ? [] : [Next]).ToList();
        if (Start < 1 || First.Length == 0 || kinds.Any(k => k is null || k.Length != First.Length) || kinds.Distinct().Count() != kinds.Count)
        {
            throw new InvalidDataException($"The mapping for {table} needs different kinds of record, of one length.");
        }
    }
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

    /// <summary>The month and year in the release's link: the file covers the quarter they start.</summary>
    public bool LinkQuarter { get; init; }

    /// <summary>Every row's year and quarter: the file covers that quarter.</summary>
    public bool Quarter { get; init; }

    /// <summary>Every row's year and quarter; the file covers that year up to the quarter's end (GEO-01).</summary>
    public bool YearToQuarter { get; init; }

    /// <summary>The release's other files: this one has no dates, or only their year.</summary>
    public bool OtherFiles { get; init; }

    internal void Check(FileMapping mapping)
    {
        if ((Text is null ? 0 : 1) + (LinkQuarter ? 1 : 0) + (LinkYear ? 1 : 0) + (OtherFiles ? 1 : 0) + (Quarter ? 1 : 0) + (YearToQuarter ? 1 : 0) != 1)
        {
            throw new InvalidDataException($"{mapping.Table} needs exactly one rule for its dates.");
        }

        if (Text is not null)
        {
            var groups = Sources.SourceDefinition.Pattern(Text).GetGroupNames();
            if (mapping.Format == MappedFormat.Fixed || !groups.Contains("from") || !groups.Contains("to"))
            {
                throw new InvalidDataException("dates.text needs (?<from>) and (?<to>) groups, in a file with column names.");
            }
        }

        if (!OtherFiles && mapping.Fields.Values.Any(f => f.Type == FieldType.Year))
        {
            throw new InvalidDataException("A year field needs dates.otherFiles.");
        }

        if ((Quarter || YearToQuarter) && mapping.Fields.Values.All(f => f.Type != FieldType.YearQuarter))
        {
            throw new InvalidDataException("dates.quarter and dates.yearToQuarter need a yearQuarter field.");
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

    /// <summary>Whether the text goes on in the records that continue the row.</summary>
    public bool Continues { get; init; }

    /// <summary>Files for dates before this day lack the column, so its values are missing.</summary>
    public DateOnly? AbsentBefore { get; init; }

    /// <summary>Whether a blank is a missing value; otherwise a blank is an error (ING-05).</summary>
    public bool BlankIsMissing { get; init; }

    /// <summary>Whether a blank modifier means there is none. A row's key can hold that, but not a missing value.</summary>
    public bool BlankIsNone { get; init; }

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

    /// <summary>YYYYMMDD.</summary>
    Date,

    /// <summary>Text that could quote Level I content. Without a license it is left out if it seems to (CPT-09).</summary>
    Description,

    /// <summary>A HCPCS modifier.</summary>
    Modifier,

    /// <summary>A number with decimals, such as a percentage.</summary>
    Number,

    /// <summary>An amount, with or without a dollar sign and commas.</summary>
    Money,

    Text,

    /// <summary>YYYY.</summary>
    Year,

    /// <summary>YYYYQ or YYYY0Q.</summary>
    YearQuarter,
}
