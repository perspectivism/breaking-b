namespace BreakingB.Ingestion.Reading;

/// <summary>How one kind of file in a release becomes rows of a table (ING-04, ING-12).</summary>
public sealed class FileMapping
{
    /// <summary>The target, one of <see cref="Storage.LoadTarget"/>'s tables.</summary>
    public required string Table { get; init; }

    /// <summary>Pattern for the archive member's whole name.</summary>
    public required string Member { get; init; }

    /// <summary>
    /// Releases for earlier dates lack the file, or, where another mapping of the table has the same <see cref="Member"/>,
    /// read it as that one says.
    /// </summary>
    public DateOnly? AbsentBefore { get; init; }

    /// <summary>Releases for this date and later lack the file, because another one replaced it.</summary>
    public DateOnly? AbsentFrom { get; init; }

    /// <summary>Whether releases for the day have the file.</summary>
    public bool Holds(DateOnly day) => (AbsentBefore ?? DateOnly.MinValue) <= day && day < (AbsentFrom ?? DateOnly.MaxValue);

    /// <summary>
    /// Some releases have the file and some do not, with no date to tell; it is read when there. Only for a table no price
    /// reads, such as the inputs a check recomputes published amounts from; <see cref="Storage.LoadTarget"/> refuses any other.
    /// </summary>
    public bool Optional { get; init; }

    /// <summary>
    /// The file is read only while an accepted license lets its Level I rows in, and left out of the filtered copy (CPT-09): a
    /// workbook has no copy without those rows. Without the license the release has no rows of the table.
    /// </summary>
    public bool LicensedOnly { get; init; }

    public required MappedFormat Format { get; init; }

    /// <summary>The sheet to read of a workbook that has several; without it, the workbook must have one.</summary>
    public string? Sheet { get; init; }

    /// <summary>The record layout published beside a fixed-width file, which its fields must agree with.</summary>
    public LayoutRule? Layout { get; init; }

    /// <summary>For a fixed-width file with several kinds of record: which ones hold this table's rows.</summary>
    public RecordRule? Records { get; init; }

    public required DateRule Dates { get; init; }

    public required Dictionary<string, FieldMapping> Fields { get; init; }

    /// <summary>For a grid with a column for each place: how every other column becomes rows of its own.</summary>
    public SpreadRule? Spread { get; init; }

    /// <summary>
    /// How many rows the column names take: the row with the names, and those below it that go on with them. Zero for
    /// a separated file without names, whose fields then each give their column's position as <c>start</c>.
    /// </summary>
    public int HeaderRows { get; init; } = 1;

    /// <summary>Columns known and not used. Any other unmapped column is a layout change.</summary>
    public List<string> Ignore { get; init; } = [];

    /// <summary>Patterns for the whole names of columns known and not used, for names that change with each release.</summary>
    public List<string> IgnoreLike { get; init; } = [];

    /// <summary>Columns known and not used that only some releases have, such as a mark CMS adds in later quarters.</summary>
    public List<string> IgnoreIfPresent { get; init; } = [];

    /// <summary>
    /// Pattern for the marks a column without a name may hold, such as an asterisk a note explains. Any other value in one is
    /// a layout change.
    /// </summary>
    public string? UnnamedMarks { get; init; }

    /// <summary>
    /// Whether a row that repeats an earlier one in every cell is read once, for a file known to repeat a row. Rows with
    /// one key and any other difference are still refused, and without this any repeated key is (DB-02).
    /// </summary>
    public bool RepeatedRowsOnce { get; init; }

    /// <summary>Pattern for how the notes below the last row begin.</summary>
    public string? Notes { get; init; }

    /// <summary>
    /// Pattern for a stand-in the file lists where a code or modifier is not yet assigned or not real, such as a G
    /// followed by letters or the code editor's internal "#0". Rows holding one are skipped; a value shaped like a Level I
    /// or Level II code or modifier is never taken for one.
    /// </summary>
    public string? Placeholder { get; init; }

    /// <summary>Set for a file that keeps superseded rows beside the current ones: which rows are read.</summary>
    public RowCondition? Where { get; init; }

    /// <summary>Which rows the table takes: all, or only those with a dental code (CPT-11) or a Level I one (CPT-02), for a table of them.</summary>
    public RowSet Only { get; init; }

    internal void Check()
    {
        _ = Sources.SourceDefinition.Pattern(Member);
        if (Ignore.Concat(IgnoreIfPresent).Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidDataException($"The mapping for {Table} ignores a blank name.");
        }

        foreach (var pattern in IgnoreLike.Append(Notes).Append(Placeholder).Append(UnnamedMarks).OfType<string>())
        {
            _ = Sources.SourceDefinition.Pattern(pattern);
        }

        if (Placeholder is not null && !Fields.Values.Any(f => f.Type is FieldType.Code or FieldType.Modifier))
        {
            throw new InvalidDataException($"The mapping for {Table} has a placeholder and no code or modifier.");
        }

        if ((Spread is not null || Notes is not null || UnnamedMarks is not null || IgnoreLike.Count > 0 || IgnoreIfPresent.Count > 0) && Format == MappedFormat.Fixed)
        {
            throw new InvalidDataException($"The mapping for {Table}: spread, notes and ignoreLike are for files with column names.");
        }

        if (Format == MappedFormat.Words && (Spread is not null || Notes is not null || UnnamedMarks is not null || Placeholder is not null || Where is not null || HeaderRows != 1
            || Ignore.Count + IgnoreLike.Count + IgnoreIfPresent.Count > 0 || !Dates.LinkYear
            || Fields.Values.OfType<FieldMapping>().Any(f => f.Value is null && (f.Pattern is null || f.Aliases.Count > 0 || !Sources.SourceDefinition.Pattern(f.Pattern).GetGroupNames().Contains("value")))))
        {
            throw new InvalidDataException($"The mapping for {Table}: a document read by its words takes dates.linkYear and, for each field, a constant or a pattern with a (?<value>) group, and nothing about columns.");
        }

        if (Spread is not null && (Fields.ContainsKey(Spread.Name) || Fields.ContainsKey(Spread.Value) || Spread.Name == Spread.Value))
        {
            throw new InvalidDataException($"The mapping for {Table} fills a column twice.");
        }

        if (Where is not null && (Format == MappedFormat.Fixed || HeaderRows == 0 || Where.Others.Contains(Where.Is)
            || new[] { Where.Column, Where.Is }.Concat(Where.Others).Any(string.IsNullOrWhiteSpace)))
        {
            throw new InvalidDataException($"The mapping for {Table}: where is for a file with column names, and needs a column, the value of the rows to read, and the different values of the others.");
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

        if (Sheet is not null && Format != MappedFormat.Excel)
        {
            throw new InvalidDataException($"The mapping for {Table}: sheet is for workbooks.");
        }

        if (HeaderRows < 0 || (HeaderRows != 1 && Format == MappedFormat.Fixed) || (HeaderRows == 0 && Format != MappedFormat.Csv))
        {
            throw new InvalidDataException($"The mapping for {Table}: headerRows is at least 1 for a file with column names, or 0 for a separated file without them.");
        }

        if (HeaderRows == 0 && (Spread is not null || Notes is not null || UnnamedMarks is not null || IgnoreLike.Count > 0 || Ignore.Count > 0 || IgnoreIfPresent.Count > 0))
        {
            throw new InvalidDataException($"The mapping for {Table}: spread, notes, ignore and ignoreLike are for files with column names.");
        }

        // A file that may be absent cannot be the one that states the dates.
        if ((AbsentBefore is not null || AbsentFrom is not null) && (Dates.Text is not null || Dates.Quarter || Dates.YearToQuarter))
        {
            throw new InvalidDataException($"The mapping for {Table}: absentBefore and absentFrom need dates from the link or the other files.");
        }

        if (Optional && (AbsentBefore is not null || AbsentFrom is not null || Dates.Text is not null || Dates.Quarter || Dates.YearToQuarter))
        {
            throw new InvalidDataException($"The mapping for {Table}: an optional file has no absentBefore or absentFrom, and takes its dates from the link or the other files.");
        }

        if (AbsentBefore >= AbsentFrom)
        {
            throw new InvalidDataException($"The mapping for {Table}: absentBefore must come before absentFrom.");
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
            if (field.Value is not null || field.FromMember is not null)
            {
                // A fact the file states only in its name, or not at all: it has no column.
                if ((field.Value is null) == (field.FromMember is null) || field.Column is not null || field.Start > 0 || field.Length > 0
                    || field.Pattern is not null || field.Aliases.Count > 0 || field.Type != FieldType.Text || string.IsNullOrWhiteSpace(field.Value ?? field.FromMember))
                {
                    throw new InvalidDataException($"{Table}.{name}: value or fromMember, one of them alone, is for a text field without a column.");
                }

                if (field.FromMember is { } group && !Sources.SourceDefinition.Pattern(Member).GetGroupNames().Contains(group))
                {
                    throw new InvalidDataException($"{Table}.{name}: the member pattern has no ({group}) group.");
                }

                continue;
            }

            if (field.AbsentBefore is not null && ((Dates.Text is null && !NeverHolds(field)) || !field.BlankIsMissing))
            {
                throw new InvalidDataException($"{Table}.{name}: absentBefore needs blankIsMissing, and dates.text or a file whose absentFrom is no later.");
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

            if (field.After is not null && (HeaderRows == 0 || Format == MappedFormat.Fixed || field.Column is null || field.Pattern is not null
                || field.Aliases.Count > 0 || string.IsNullOrWhiteSpace(field.After) || !Fields.Values.Any(f => f.Column == field.After && f.After is null)))
            {
                throw new InvalidDataException($"{Table}.{name}: after is for a separated file or workbook with column names, beside a label, and names another field's column.");
            }

            if (field.Pattern is not null)
            {
                if (Format == MappedFormat.Fixed || field.Column is null)
                {
                    throw new InvalidDataException($"{Table}.{name}: a pattern is for a named column, beside its column name.");
                }

                _ = Sources.SourceDefinition.Pattern(field.Pattern);
            }

            if (HeaderRows == 0)
            {
                if (field.Start < 1 || field.Length > 0 || field.Pattern is not null || field.Aliases.Count > 0)
                {
                    throw new InvalidDataException($"{Table}.{name} needs start only: its column's position, from 1.");
                }
            }
            else if (Format == MappedFormat.Fixed ? !positioned : positioned || field.Column is null)
            {
                throw new InvalidDataException($"{Table}.{name} needs {(Format == MappedFormat.Fixed ? "start and length" : "column only")}.");
            }
        }

        if (HeaderRows == 0 && Fields.Values.Where(f => f.Start > 0).GroupBy(f => f.Start).Any(g => g.Count() > 1))
        {
            throw new InvalidDataException($"The mapping for {Table} reads one column twice.");
        }

        if (Fields.Values.Count(f => f.Type is FieldType.Year or FieldType.YearQuarter) > 1)
        {
            throw new InvalidDataException($"{Table} has more than one year.");
        }

        Dates.Check(this);
        Storage.LoadTarget.Find(Table).Check(this);
    }

    /// <summary>Whether a later file replaced this one before CMS added the field's column, so this one never has it.</summary>
    internal bool NeverHolds(FieldMapping field) => AbsentFrom <= field.AbsentBefore;
}

/// <summary>The rows to read, by the value of a column that is not loaded.</summary>
public sealed class RowCondition
{
    /// <summary>The column's name.</summary>
    public required string Column { get; init; }

    /// <summary>Its value on the rows to read.</summary>
    public required string Is { get; init; }

    /// <summary>Its values on the rows to leave out. Any other value is an error.</summary>
    public required List<string> Others { get; init; }
}

/// <summary>The rows of a file a table takes.</summary>
public enum RowSet
{
    All,

    /// <summary>Rows whose code is a dental code (CPT-11), kept only while the ADA license holds.</summary>
    Dental,

    /// <summary>Rows whose code is a Level I code (CPT-02), kept only while a CPT license covers the file.</summary>
    LevelOne,
}

public enum MappedFormat
{
    /// <summary>Separated by commas or tabs.</summary>
    Csv,

    /// <summary>A workbook with one sheet, or whose sheet is named.</summary>
    Excel,
    Fixed,

    /// <summary>An Apache Parquet file of flat columns, their names the header.</summary>
    Parquet,

    /// <summary>
    /// A document whose sentences state the values, such as a notice in the Federal Register (ADR 0078): it makes one row. Each
    /// field has a pattern with a <c>value</c> group, and every place the document matches it must state the same value.
    /// </summary>
    Words,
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

    /// <summary>Whether an empty cell also means there is no amount; otherwise it is refused, as a shifted column could be.</summary>
    public bool BlankIsNone { get; init; }

    /// <summary>
    /// Whether one row has amounts and nothing else, such as the national amounts above each locality's. It is left out;
    /// a second one is refused.
    /// </summary>
    public bool UnlabeledRow { get; init; }
}

/// <summary>What the text at one place of each line says about the line.</summary>
public sealed class RecordRule
{
    /// <summary>The place's name in the layout.</summary>
    public required string Column { get; init; }

    /// <summary>Its first character, from 1.</summary>
    public required int Start { get; init; }

    /// <summary>On the first line of a row. When not set, every line the rule does not skip is a row of its own.</summary>
    public string? First { get; init; }

    /// <summary>On a line that continues the row above.</summary>
    public string? Next { get; init; }

    /// <summary>On lines that are not for this table. Anything else is an error.</summary>
    public List<string> Skip { get; init; } = [];

    internal int Length => (First ?? Skip.FirstOrDefault() ?? string.Empty).Length;

    internal void Check(string table)
    {
        var kinds = Skip.Concat(First is null ? [] : [First]).Concat(Next is null ? [] : [Next]).ToList();
        if (Start < 1 || Length == 0 || (First is null && (Next is not null || Skip.Count == 0))
            || kinds.Any(k => k is null || k.Length != Length) || kinds.Distinct().Count() != kinds.Count)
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

    /// <summary>
    /// With <see cref="LinkYear"/>: the day in that year the file's values end before, for a file a law makes right for only
    /// part of the year its link names.
    /// </summary>
    public DateOnly? Until { get; init; }

    /// <summary>
    /// The year in the release's link: the file covers that year and every later one, until a later release does. For
    /// data the publisher posts again only when it changes, as CMS does anesthesia base units.
    /// </summary>
    public bool LinkYearOnward { get; init; }

    /// <summary>The month and year in the release's link: the file covers the quarter they start.</summary>
    public bool LinkQuarter { get; init; }

    /// <summary>
    /// The month and year in the release's link: the file covers the quarter they start and every later one, until a later
    /// release does. For data the publisher posts in a quarter only when it changes, as CMS does add-on code edits.
    /// </summary>
    public bool LinkQuarterOnward { get; init; }

    /// <summary>
    /// The month and year in the release's link: the file covers that month and every later one, until a later release
    /// does. For data published at no fixed interval, as CMS does its provider taxonomy crosswalk.
    /// </summary>
    public bool LinkMonthOnward { get; init; }

    /// <summary>Every row's year and quarter: the file covers that quarter.</summary>
    public bool Quarter { get; init; }

    /// <summary>Every row's year and quarter; the file covers that year up to the quarter's end (GEO-01).</summary>
    public bool YearToQuarter { get; init; }

    /// <summary>The release's other files: this one has no dates, or only their year.</summary>
    public bool OtherFiles { get; init; }

    internal void Check(FileMapping mapping)
    {
        if ((Text is null ? 0 : 1) + (LinkQuarter ? 1 : 0) + (LinkQuarterOnward ? 1 : 0) + (LinkMonthOnward ? 1 : 0) + (LinkYear ? 1 : 0) + (LinkYearOnward ? 1 : 0) + (OtherFiles ? 1 : 0) + (Quarter ? 1 : 0) + (YearToQuarter ? 1 : 0) != 1)
        {
            throw new InvalidDataException($"{mapping.Table} needs exactly one rule for its dates.");
        }

        if (Until is not null && !LinkYear)
        {
            throw new InvalidDataException($"The mapping for {mapping.Table}: dates.until needs dates.linkYear.");
        }

        if (Text is not null)
        {
            var groups = Sources.SourceDefinition.Pattern(Text).GetGroupNames();
            if (mapping.Format == MappedFormat.Fixed || !groups.Contains("from") || !groups.Contains("to"))
            {
                throw new InvalidDataException("dates.text needs (?<from>) and (?<to>) groups, in a file with column names.");
            }
        }

        if (!OtherFiles && mapping.Format != MappedFormat.Words && mapping.Fields.Values.Any(f => f.Type == FieldType.Year))
        {
            throw new InvalidDataException("A year field needs dates.otherFiles, or a document read by its words.");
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

    /// <summary>
    /// Pattern for the column's whole name, for a name that states a value that changes with each release, such as
    /// a year or a national rate; in a document read by its words, for the sentence that states the value, in a <c>value</c>
    /// group. <see cref="Column"/> stays its name in messages.
    /// </summary>
    public string? Pattern { get; init; }

    /// <summary>First character, from 1; in a separated file without column names, the column, from 1.</summary>
    public int Start { get; init; }

    /// <summary>
    /// For a column whose name is blank, such as one of marks beside the codes: the named column it follows. Its own
    /// name must stay blank; <see cref="Column"/> then only labels it.
    /// </summary>
    public string? After { get; init; }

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

    /// <summary>
    /// For a code column saved from a spreadsheet as numbers: a code of three or four digits lost its leading zeros and
    /// is read as five digits, before anything else reads it, so a Level I code is still recognized.
    /// </summary>
    public bool LeadingZerosDropped { get; init; }

    /// <summary>Whether a zero is a missing value, because the layout does not define it as an amount.</summary>
    public bool ZeroIsMissing { get; init; }

    /// <summary>Text the layout uses for "not applicable".</summary>
    public string? NotApplicable { get; init; }

    /// <summary>For a <see cref="FieldType.Choice"/>: each published value, with what to store.</summary>
    public Dictionary<string, string> Values { get; init; } = [];

    /// <summary>The same text on every row, for a fact the file does not state, such as which contractor a file is from.</summary>
    public string? Value { get; init; }

    /// <summary>A named group of the mapping's member pattern, for a fact the file states only in its name, such as a locality.</summary>
    public string? FromMember { get; init; }
}

public enum FieldType
{
    /// <summary>One of the listed values.</summary>
    Choice,

    /// <summary>A HCPCS code.</summary>
    Code,

    /// <summary>YYYYMMDD.</summary>
    Date,

    /// <summary>YYYYDDD: the year and the day of the year, from 1.</summary>
    JulianDate,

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
