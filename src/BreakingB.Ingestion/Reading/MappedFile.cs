using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BreakingB.Engine;
using BreakingB.Ingestion.Documents;
using BreakingB.Ingestion.Sources;
using BreakingB.Ingestion.Storage;

namespace BreakingB.Ingestion.Reading;

/// <summary>Reads one file of a release through its mapping.</summary>
public sealed class MappedFile
{
    // Titles and notes come first in some files; the column names are never far below.
    private const int DeepestHeader = 50;
    private const int Samples = 3;

    private static readonly FieldMapping SpreadAmount = new() { Type = FieldType.Money };

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Encoding Fallback = CreateFallback();

    private readonly SourceArchive _archive;
    private readonly FileMapping _mapping;
    private readonly Encoding _encoding = StrictUtf8;
    private readonly bool _keepLevelOne;
    private readonly bool _keepDental;
    private readonly List<string[]> _top = [];
    private readonly Dictionary<string, int> _columns = [];
    private readonly List<(string Name, int Column)> _spread = [];

    // Columns a spread names by a Level I code, left out without a license (CPT-09).
    private readonly List<int> _withheld = [];
    private readonly bool _spreadsCodes;

    // The column of the mapping's row condition.
    private int? _where;
    private readonly int _headerRow;
    private readonly bool _mayHoldLevelOne;
    private readonly IReadOnlyList<string[]>? _sheet;

    // The sentences a document's values were read from.
    private readonly List<string> _sentences = [];
    private char _separator = ',';

    /// <summary>Opens the file and matches its structure.</summary>
    /// <param name="keepLevelOne">Whether an accepted license lets Level I rows through (CPT-09).</param>
    /// <param name="mayHoldLevelOne">Whether the file may hold Level I content, so that no values of unknown columns are shown.</param>
    /// <param name="keepDental">Whether the ADA license lets rows with a dental code through (CPT-11).</param>
    /// <exception cref="LayoutException">The structure is not the mapped one.</exception>
    /// <exception cref="ContentException">The file is missing or cannot be read.</exception>
    public MappedFile(SourceArchive archive, FileMapping mapping, bool keepLevelOne, bool mayHoldLevelOne, bool keepDental = false)
    {
        _archive = archive;
        _mapping = mapping;
        _keepLevelOne = keepLevelOne;
        _keepDental = keepDental;
        _mayHoldLevelOne = mayHoldLevelOne;
        _spreadsCodes = mapping.Spread is { } byCode && LoadTarget.Find(mapping.Table).Columns.Any(c => c.Name == byCode.Name && c.Kind == ColumnKind.Code);
        Member = archive.Find(mapping.Member);
        if (mapping.Format == MappedFormat.Words)
        {
            var fields = mapping.Fields.Where(f => f.Value.Pattern is not null).ToList();
            _sheet = [Stated([.. fields.Select(f => f.Value)])];
            foreach (var (index, (name, _)) in fields.Index())
            {
                _columns[name] = index;
            }

            Positions = [.. fields.Select((f, i) => new FieldPosition(f.Key, f.Value.Column!, i + 1, null, false))];
            return;
        }

        if (mapping.Format is MappedFormat.Excel or MappedFormat.Parquet)
        {
            using var member = archive.Open(Member);
            _sheet = mapping.Format == MappedFormat.Excel ? Workbook.Read(member, Member, mapping.Sheet) : Columnar.Read(member, Member);
        }
        else
        {
            _encoding = DetectEncoding();
        }

        if (mapping.Format == MappedFormat.Fixed)
        {
            CheckPublishedLayout();
            Positions = [.. mapping.Fields.Where(f => f.Value.Start > 0).Select(f => new FieldPosition(f.Key, f.Value.Column ?? f.Key, f.Value.Start, f.Value.Length, false))];
        }
        else if (mapping.HeaderRows == 0)
        {
            _separator = Separator();
            foreach (var (name, field) in mapping.Fields.Where(f => f.Value.Start > 0))
            {
                _columns[name] = field.Start - 1;
            }

            Positions = [.. mapping.Fields.Where(f => f.Value.Start > 0).Select(f => new FieldPosition(f.Key, f.Value.Column ?? f.Key, f.Value.Start, null, false))];
        }
        else
        {
            _headerRow = FindHeader();
            Positions = MatchColumns(keepLevelOne || !mayHoldLevelOne);
        }
    }

    public string Member { get; }

    public IReadOnlyList<FieldPosition> Positions { get; }

    /// <summary>The rows without the licensed ones; complete once <see cref="Read"/> has been read through.</summary>
    public int LevelOneRowsDropped { get; private set; }

    /// <summary>The rows with a dental code, kept or not (CPT-11); complete once <see cref="Read"/> has been read through.</summary>
    public int DentalRows { get; private set; }

    /// <summary>The records, in order. The first bad value throws <see cref="ContentException"/>.</summary>
    public IEnumerable<SourceRecord> Read()
    {
        LevelOneRowsDropped = 0;
        DentalRows = 0;
        var placeholder = _mapping.Placeholder is null ? null : WholeName(_mapping.Placeholder);
        var marks = _mapping.UnnamedMarks is null ? null : WholeName(_mapping.UnnamedMarks);
        var seen = _mapping.RepeatedRowsOnce ? new HashSet<string>(StringComparer.Ordinal) : null;
        var unlabeled = false;
        foreach (var (row, cells) in Records())
        {
            if (seen is not null && !seen.Add(string.Join('\u001f', cells.Select(c => c.Trim()))))
            {
                continue;
            }

            if (_mapping.Where is { } where && !Meets(cells))
            {
                if (!where.Others.Contains(Condition(cells)))
                {
                    throw new ContentException($"{Member}, row {row}: {where.Column} is neither {where.Is} nor {string.Join(" nor ", where.Others)}.");
                }

                continue;
            }

            if (placeholder is not null && Codes(cells).Any(c => c.Type is FieldType.Code or FieldType.Modifier && !IsLevelOne(c.Type, c.Text) && !IsLevelTwo(c.Type, c.Text) && placeholder.IsMatch(c.Text)))
            {
                continue;
            }

            // Dental first: a dental row not kept is not counted as a Level I one, such as one with a Level I modifier.
            var dental = IsDental(cells);
            if (dental)
            {
                DentalRows++;
            }

            if (!Takes(cells))
            {
                continue;
            }

            if (IsLevelOne(cells))
            {
                LevelOneRowsDropped++;
                if (!_keepLevelOne)
                {
                    continue;
                }
            }

            if (_mapping.Format is not (MappedFormat.Fixed or MappedFormat.Words) && Enumerable.Range(0, cells.Length).Any(i => IsUnnamed(i) && !string.IsNullOrWhiteSpace(cells[i]) && marks?.IsMatch(cells[i].Trim()) != true))
            {
                throw new ContentException($"{Member}, row {row}: a value has no column name.");
            }

            if (_mapping.Spread?.UnlabeledRow == true && _columns.Values.All(c => c >= cells.Length || string.IsNullOrWhiteSpace(cells[c])))
            {
                if (unlabeled)
                {
                    throw new ContentException($"{Member}, row {row}: a second row has amounts and nothing that says what they are for.");
                }

                unlabeled = true;
                continue;
            }

            var fields = _mapping.Fields.ToDictionary(f => f.Key, f => Parse(f.Key, f.Value, Cell(cells, f.Key), row));
            if (_mapping.Spread is not { } spread)
            {
                yield return new SourceRecord(row, fields);
                continue;
            }

            LevelOneRowsDropped += _withheld.Count;
            foreach (var (name, column) in _spread)
            {
                var text = column < cells.Length ? cells[column].Trim() : string.Empty;
                if (text.Length > 0 ? text == spread.None : spread.BlankIsNone)
                {
                    continue;
                }

                var amount = Parse(spread.Value, SpreadAmount, text, row);
                if (_spreadsCodes && CodeShape.IsLevelOne(name))
                {
                    LevelOneRowsDropped++;
                }

                yield return new SourceRecord(row, new Dictionary<string, FieldValue>(fields) { [spread.Name] = FieldValue.Of(name), [spread.Value] = amount });
            }
        }
    }

    /// <summary>The service dates the file covers; null when the release's other files state them.</summary>
    /// <summary>The end of dates that last until a later release replaces them.</summary>
    public static readonly DateOnly Onward = new(9999, 12, 31);

    public DateSpan? ServiceDates(LinkDates link)
    {
        if (_mapping.Dates.OtherFiles)
        {
            return null;
        }

        if (_mapping.Dates.LinkYear)
        {
            var full = new DateSpan(new DateOnly(link.Year, 1, 1), new DateOnly(link.Year + 1, 1, 1));
            return _mapping.Dates.Until is not { } end ? full
                : end > full.From && end < full.Until ? full with { Until = end }
                : throw new ContentException($"{Member}: its dates end on a day outside {link.Year}.");
        }

        if (_mapping.Dates.LinkYearOnward)
        {
            return new DateSpan(new DateOnly(link.Year, 1, 1), Onward);
        }

        if (_mapping.Dates.LinkMonthOnward)
        {
            return link.Month is { } month
                ? new DateSpan(new DateOnly(link.Year, month, 1), Onward)
                : throw new ContentException($"The link to {Member} does not name a month.");
        }

        if (_mapping.Dates.LinkQuarter || _mapping.Dates.LinkQuarterOnward)
        {
            return link.Month is 1 or 4 or 7 or 10
                ? new DateSpan(new DateOnly(link.Year, link.Month.Value, 1), _mapping.Dates.LinkQuarterOnward ? Onward : new DateOnly(link.Year, link.Month.Value, 1).AddMonths(3))
                : throw new ContentException($"The link to {Member} does not name the first month of a quarter.");
        }

        if (_mapping.Dates.Text is not null)
        {
            return StatedDates();
        }

        var field = _mapping.Fields.Single(f => f.Value.Type == FieldType.YearQuarter).Key;
        var quarters = Read().Select(r => (int?)r.Fields[field].Value).Distinct().Take(2).ToList();
        if (quarters is not [int quarter])
        {
            throw new ContentException($"{Member}: the rows do not agree on one year and quarter.");
        }

        var year = quarter / 10;
        if (link.Stated is { } stated && stated != year)
        {
            throw new ContentException($"{Member} holds {year}, but its link says {stated}.");
        }

        var until = new DateOnly(year, 1, 1).AddMonths(3 * (quarter % 10));
        return new DateSpan(_mapping.Dates.Quarter ? until.AddMonths(-3) : new DateOnly(year, 1, 1), until);
    }

    /// <summary>Checks the year in the rows, if they have one, against the release's dates.</summary>
    public void CheckYear(DateSpan dates)
    {
        if (_mapping.Fields.FirstOrDefault(f => f.Value.Type == FieldType.Year).Key is { } field
            && Read().Any(r => r.Fields[field].Value is not int year || year != dates.From.Year))
        {
            throw new ContentException($"{Member} is for another year.");
        }
    }

    /// <summary>
    /// Writes a copy for archiving without a license (CPT-09): the column names, the dates, and from
    /// Level II rows the mapped fields. Rows keep their numbers. A row that is neither level is left
    /// out too, so read the file through first, which refuses such a row.
    /// </summary>
    /// <param name="sameMember">Every mapping of the file, opened.</param>
    public static void WriteFiltered(IReadOnlyList<MappedFile> sameMember, Stream destination)
    {
        // A table of Level I rows has none here.
        sameMember = [.. sameMember.Where(f => f._mapping.Only != RowSet.LevelOne)];

        if (sameMember is [{ _mapping.Format: MappedFormat.Words } document])
        {
            document.WriteSentences(destination);
            return;
        }

        // The copy is text.
        if (sameMember.Any(f => f._sheet is not null))
        {
            throw new ContentException("A workbook has no copy without its Level I content.");
        }

        using var writer = new StreamWriter(destination, new UTF8Encoding(false), leaveOpen: true);
        if (sameMember.All(f => f._mapping.Format == MappedFormat.Fixed))
        {
            foreach (var line in sameMember.Select(f => f.FilteredLines()).Aggregate(Merge))
            {
                writer.Write(line.TrimEnd());
                writer.Write('\n');
            }
        }
        else if (sameMember is [var only])
        {
            only.WriteFilteredCsv(writer);
        }
        else
        {
            throw new NotSupportedException("A CSV file that may hold Level I content fills one table.");
        }
    }

    /// <summary>The parts of a published layout that are checked, for the filtered archive.</summary>
    public (string Member, IReadOnlyList<string> Lines)? PublishedLayout =>
        _mapping.Layout is { } rule ? (_archive.Find(rule.Member), LayoutLines(rule)) : null;

    private static List<string> Merge(List<string> one, List<string> other) =>
        [.. one.Zip(other, (a, b) => string.Concat(Enumerable.Range(0, Math.Max(a.Length, b.Length)).Select(i => i < a.Length && a[i] != ' ' ? a[i] : i < b.Length ? b[i] : ' ')))];

    private List<string> FilteredLines()
    {
        var lines = Rows().Select(_ => string.Empty).ToList();
        foreach (var (row, cells) in Records().Where(r => IsLevelTwo(r.Cells) && Takes(r.Cells)))
        {
            var fields = _mapping.Fields.Where(f => !IsWithheld(f.Value, Cell(cells, f.Key))).Select(f => f.Value).ToList();
            for (var i = 0; i < cells.Length; i++)
            {
                var kept = new char[cells[i].Length];
                Array.Fill(kept, ' ');
                var spans = fields.Where(f => i == 0 || f.Continues || f.Type is FieldType.Code or FieldType.Modifier).Select(f => (f.Start, f.Length));
                foreach (var (start, length) in _mapping.Records is { } rule ? spans.Append((rule.Start, rule.Length)) : spans)
                {
                    var first = Math.Min(start - 1, kept.Length);
                    cells[i].AsSpan(first, Math.Min(length, kept.Length - first)).CopyTo(kept.AsSpan(first));
                }

                lines[row - 1 + i] = new string(kept);
            }
        }

        return lines;
    }

    private void WriteFilteredCsv(TextWriter writer)
    {
        var keep = _columns.Values.Concat(_spread.Select(s => s.Column)).ToHashSet();
        if (_where is { } condition)
        {
            keep.Add(condition);
        }

        var dates = _mapping.Dates.Text is { } text ? SourceDefinition.Pattern(text) : null;
        IEnumerable<string> Keep(string[] cells, int i) =>
            i == _headerRow - 1 ? cells.Select((c, column) => _withheld.Contains(column) ? string.Empty : c)
            : i < _headerRow ? cells.Select(c => dates?.Match(Clean(c)) is { Success: true } match ? match.Value : string.Empty)
            : IsLevelTwo(cells) && Takes(cells) && Meets(cells) ? cells.Select((c, column) => keep.Contains(column) ? c : string.Empty)
            : [];

        Csv.Write(writer, Rows().Select(Keep));
    }

    // What a document's sentences state, in the order of the fields. A field no sentence states is a change of the document's
    // wording; two values for one leave it to a person to say which is meant.
    private string[] Stated(IReadOnlyList<FieldMapping> fields)
    {
        byte[] content;
        using (var member = _archive.Open(Member))
        using (var copy = new MemoryStream())
        {
            member.CopyTo(copy);
            content = copy.ToArray();
        }

        var isPage = Encoding.Latin1.GetString(content, 0, Math.Min(content.Length, 512)).TrimStart('\u00ef', '\u00bb', '\u00bf', ' ', '\r', '\n', '\t').StartsWith('<');
        var text = Clean(string.Join(' ', (isPage ? DocumentText.Page(content, "body", Member) : DocumentText.Read(content, Member)).Select(l => l.Text)));
        var missing = new List<FieldMapping>();
        var values = new List<string>();
        foreach (var field in fields)
        {
            var found = SourceDefinition.Pattern(field.Pattern!).Matches(text).ToList();
            var stated = found.Select(m => m.Groups["value"].Value).DistinctBy(v => Same(field, v), StringComparer.Ordinal).ToList();
            if (stated.Count > 1)
            {
                throw new ContentException($"{Member} states different values for {field.Column}: {string.Join(" and ", stated.Take(3))}.");
            }

            if (stated.Count == 0)
            {
                missing.Add(field);
                continue;
            }

            values.Add(stated[0]);
            _sentences.AddRange(found.Select(m => m.Value).Distinct(StringComparer.Ordinal).Except(_sentences));
        }

        return missing.Count == 0 ? [.. values] : throw new LayoutException(
            $"{Member} does not state {string.Join(" or ", missing.Select(f => f.Column))} in the words expected.",
            new LayoutDiff([.. missing.Select(f => f.Column!)], [], new Dictionary<string, IReadOnlyList<string>>())
            {
                Types = missing.DistinctBy(f => f.Column).ToDictionary(f => f.Column!, f => LayoutDiff.Spelled(f.Type)),
            });
    }

    // $301 and $301.00 are one amount.
    private static string Same(FieldMapping field, string value) =>
        field.Type == FieldType.Money && decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            ? amount.ToString("0.####", CultureInfo.InvariantCulture)
            : value;

    // The sentences read, which the same patterns read again, and nothing else of the document.
    private void WriteSentences(Stream destination)
    {
        if (_sentences.Any(CodeShape.MayQuoteLevelOne))
        {
            throw new ContentException($"{Member}: a sentence its values are read from may quote Level I content.");
        }

        using var writer = new StreamWriter(destination, new UTF8Encoding(false), leaveOpen: true);
        writer.Write(string.Join('\n', _sentences) + "\n");
    }

    private static Encoding CreateFallback()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }

    private static System.Text.RegularExpressions.Regex WholeName(string pattern) => Sources.SourceDefinition.Pattern($"^(?:{pattern})$");

    private static string Clean(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Names match without regard to case or spaces (ING-12).
    private static string Normalize(string name) =>
        string.Concat(name.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    private static bool TryDate(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text, ["MMMM d, yyyy", "M/d/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private DateSpan StatedDates()
    {
        var pattern = SourceDefinition.Pattern(_mapping.Dates.Text!);
        var match = _top.Take(_headerRow - 1).SelectMany(r => r).Select(c => pattern.Match(Clean(c))).FirstOrDefault(m => m.Success);
        return match is not null
            && TryDate(match.Groups["from"].Value, out var from)
            && TryDate(match.Groups["to"].Value, out var to)
            && to >= from
            ? new DateSpan(from, to.AddDays(1))
            : throw new ContentException($"{Member} does not state its dates as expected.");
    }

    private Encoding DetectEncoding()
    {
        using var reader = new StreamReader(_archive.Open(Member), StrictUtf8);
        try
        {
            var buffer = new char[8192];
            while (reader.Read(buffer, 0, buffer.Length) > 0)
            {
            }

            return StrictUtf8;
        }
        catch (DecoderFallbackException)
        {
            return Fallback;
        }
    }

    private IEnumerable<string[]> Rows() => _sheet ?? TextRows();

    private IEnumerable<string[]> TextRows()
    {
        using var reader = new StreamReader(_archive.Open(Member), _encoding);
        if (_mapping.Format == MappedFormat.Csv)
        {
            foreach (var cells in Csv.Read(reader, _separator))
            {
                yield return cells;
            }
        }
        else
        {
            while (reader.ReadLine() is { } line)
            {
                // Some files end with an old end-of-file mark.
                yield return [line.TrimEnd('\u001a')];
            }
        }
    }

    // The rows below the header, with their numbers; in a fixed-width file, each with all its lines.
    private IEnumerable<(int Row, string[] Cells)> Records()
    {
        var rule = _mapping.Records;
        var notes = _mapping.Notes is null ? null : SourceDefinition.Pattern(_mapping.Notes);
        var pending = new List<string>();
        var row = 0;
        foreach (var cells in Rows())
        {
            row++;
            if (row <= _headerRow + _mapping.HeaderRows - 1)
            {
                continue;
            }

            if (notes?.IsMatch(Clean(cells[0])) == true)
            {
                break;
            }

            var blank = cells.All(string.IsNullOrWhiteSpace);
            var kind = rule is null || blank ? null : Slice(cells[0], rule.Start, rule.Length);
            if (kind is not null && kind == rule!.Next)
            {
                if (pending.Count == 0 || !Codes(cells).SequenceEqual(Codes([pending[0]])))
                {
                    throw new ContentException($"{Member}, row {row}: the record continues no other.");
                }

                pending.Add(cells[0]);
                continue;
            }

            if (pending.Count > 0)
            {
                yield return (row - pending.Count, [.. pending]);
                pending.Clear();
            }

            if (blank || (kind is not null && rule!.Skip.Contains(kind)))
            {
                continue;
            }

            if (rule is null)
            {
                yield return (row, cells);
            }
            else if (rule.First is null || kind == rule.First)
            {
                pending.Add(cells[0]);
            }
            else
            {
                throw new ContentException($"{Member}, row {row}: the kind of record is unknown.");
            }
        }

        if (pending.Count > 0)
        {
            yield return (row - pending.Count + 1, [.. pending]);
        }
    }

    private static string Slice(string line, int start, int length) =>
        start <= line.Length ? line.Substring(start - 1, Math.Min(length, line.Length - start + 1)) : string.Empty;

    private string Cell(string[] cells, string field)
    {
        if (_mapping.Fields[field] is { Value: { } value })
        {
            return value;
        }

        if (_mapping.Fields[field] is { FromMember: { } group })
        {
            return WholeName(_mapping.Member).Match(Member).Groups[group].Value;
        }

        if (_mapping.Format != MappedFormat.Fixed)
        {
            var text = _columns.TryGetValue(field, out var column) && column < cells.Length ? cells[column].Trim() : string.Empty;

            // Three 2026 OPPS Addendum B files end two codes with a stray byte 0xFF, which no code has; Level I rows are
            // recognized by the code without it.
            text = _mapping.Fields[field].Type is FieldType.Code or FieldType.Modifier ? text.TrimEnd('\u00ff').TrimEnd() : text;
            return _mapping.Fields[field] is { Type: FieldType.Code, LeadingZerosDropped: true } && text.Length is 3 or 4 && text.All(char.IsAsciiDigit)
                ? text.PadLeft(5, '0')
                : text;
        }

        var (start, length) = (_mapping.Fields[field].Start, _mapping.Fields[field].Length);
        var parts = cells.Take(_mapping.Fields[field].Continues ? cells.Length : 1).Select(line => Slice(line, start, length).Trim());
        return string.Join(' ', parts.Where(p => p.Length > 0));
    }

    private IEnumerable<(FieldType Type, string Text)> Codes(string[] cells) =>
        _mapping.Fields.Where(f => f.Value.Type is FieldType.Code or FieldType.Modifier).Select(f => (f.Value.Type, Cell(cells, f.Key)));

    private static bool IsLevelOne(FieldType type, string text) => type == FieldType.Code ? CodeShape.IsLevelOne(text) : CodeShape.IsLevelOneModifier(text);

    private static bool IsLevelTwo(FieldType type, string text) => type == FieldType.Code ? CodeShape.IsLevelTwo(text) : CodeShape.IsLevelTwoModifier(text);

    private bool IsLevelOne(string[] cells) => Codes(cells).Any(c => IsLevelOne(c.Type, c.Text));

    private bool IsDental(string[] cells) => Codes(cells).Any(c => c.Type == FieldType.Code && CodeShape.IsDental(c.Text));

    // A dental row is taken only under the ADA license (CPT-11), and a table of dental or of Level I rows takes nothing else.
    private bool Takes(string[] cells) => _mapping.Only switch
    {
        RowSet.Dental => IsDental(cells) && _keepDental,
        RowSet.LevelOne => Codes(cells).Any(c => c.Type == FieldType.Code && CodeShape.IsLevelOne(c.Text)),
        _ => !IsDental(cells) || _keepDental,
    };

    private string Condition(string[] cells) => _where is { } column && column < cells.Length ? cells[column].Trim() : string.Empty;

    private bool Meets(string[] cells) => _mapping.Where is not { } where || Condition(cells) == where.Is;

    private bool IsLevelTwo(string[] cells) =>
        _mapping.Fields.Where(f => f.Value.Type is FieldType.Code or FieldType.Modifier)
            .All(f => Cell(cells, f.Key) is var text && (IsLevelTwo(f.Value.Type, text) || ((f.Value.BlankIsNone || f.Value.BlankIsMissing) && text.Length == 0)));

    private bool IsWithheld(FieldMapping field, string text) =>
        field.Type == FieldType.Description && _mayHoldLevelOne && !_keepLevelOne && CodeShape.MayQuoteLevelOne(text);

    private bool IsUnnamed(int column) => _mapping.HeaderRows == 0
        ? !_columns.ContainsValue(column)
        : (column >= _top[_headerRow - 1].Length || string.IsNullOrWhiteSpace(_top[_headerRow - 1][column])) && !_columns.ContainsValue(column);

    // Without column names: the separator that splits the first row with a value into the most cells.
    private char Separator()
    {
        var best = (Separator: ',', Cells: 0);
        foreach (var separator in "\t,|")
        {
            _separator = separator;
            var cells = Rows().FirstOrDefault(r => r.Any(c => c.Trim().Length > 0))?.Length ?? 0;
            best = cells > best.Cells ? (separator, cells) : best;
        }

        return best.Separator;
    }

    private int FindHeader()
    {
        // The row with the most mapped column names is the header, whole or damaged.
        var names = _mapping.Fields.Values.Where(f => f.Column is not null).SelectMany(f => f.Aliases.Prepend(f.Column!)).Select(Normalize).ToHashSet();
        var patterns = _mapping.Fields.Values.Where(f => f.Pattern is not null).Select(f => WholeName(f.Pattern!)).ToList();
        var best = (Separator: ',', Row: 0, Hits: 0);
        ContentException? malformed = null;
        foreach (var separator in _sheet is null ? ",\t|" : ",")
        {
            try
            {
                var (row, hits) = Best(separator);
                best = hits > best.Hits ? (separator, row, hits) : best;
            }
            catch (ContentException e)
            {
                // With the wrong separator, a good file can look malformed.
                malformed ??= separator == ',' ? e : null;
            }
        }

        if (best.Hits == 0 && malformed is not null)
        {
            throw malformed;
        }

        _separator = best.Separator;
        _top.AddRange(Rows().Take(DeepestHeader));
        return best.Hits > 0
            ? best.Row
            : throw new LayoutException(
                $"{Member}: none of the expected columns was found.",
                new LayoutDiff([.. _mapping.Fields.Values.Where(f => f.Column is not null).Select(f => f.Column!)], [], new Dictionary<string, IReadOnlyList<string>>())
                {
                    Types = _mapping.Fields.Values.Where(f => f.Column is not null).DistinctBy(f => f.Column).ToDictionary(f => f.Column!, f => LayoutDiff.Spelled(f.Type)),
                });

        (int Row, int Hits) Best(char separator)
        {
            _separator = separator;
            return Rows().Take(DeepestHeader)
                .Select((cells, i) => (Row: i + 1, Hits: cells.Select(Normalize).Distinct().Count(names.Contains) + patterns.Count(p => cells.Any(c => p.IsMatch(Clean(c))))))
                .DefaultIfEmpty((Row: 0, Hits: 0))
                .MaxBy(x => x.Hits);
        }
    }

    private List<FieldPosition> MatchColumns(bool maySample)
    {
        var header = _top[_headerRow - 1];
        var normalized = header.Select(Normalize).ToArray();
        var positions = new List<FieldPosition>();
        var missing = new List<string>();
        var used = new HashSet<int>();
        foreach (var (name, field) in _mapping.Fields.Where(f => f.Value.Value is null && f.Value.FromMember is null && f.Value.After is null))
        {
            var candidates = field.Pattern is { } pattern
                ? [(Name: field.Column!, Found: Enumerable.Range(0, header.Length).Where(i => WholeName(pattern).IsMatch(Clean(header[i]))).ToList())]
                : field.Aliases.Prepend(field.Column!)
                    .Select(n => (Name: n, Found: Indexes(normalized, Normalize(n)).ToList()))
                    .ToList();
            candidates = [.. candidates.Where(x => x.Found.Count > 0)];
            if (candidates is [{ Found: [var index] } only] && used.Add(index))
            {
                _columns[name] = index;
                positions.Add(new FieldPosition(name, Clean(header[index]), index + 1, null, only.Name != field.Column));
            }
            else if (candidates.Count > 0 || field.AbsentBefore is not { } day || (!_mapping.NeverHolds(field) && StatedDates().From >= day))
            {
                // Absent, or ambiguous: two columns that could each be it.
                missing.Add(field.Column!);
            }
        }

        // A column without a name, found by the named one before it; its name must stay blank.
        foreach (var (name, field) in _mapping.Fields.Where(f => f.Value.After is not null))
        {
            var before = _mapping.Fields.Values.First(f => f.Column == field.After && f.After is null);
            if (_columns.TryGetValue(_mapping.Fields.First(f => f.Value == before).Key, out var previous) && previous + 1 < header.Length
                && normalized[previous + 1].Length == 0 && used.Add(previous + 1))
            {
                _columns[name] = previous + 1;
                positions.Add(new FieldPosition(name, field.Column!, previous + 2, null, false));
            }
            else
            {
                missing.Add(field.Column!);
            }
        }

        if (_mapping.Where is { } where)
        {
            if (Indexes(normalized, Normalize(where.Column)).ToList() is [var condition] && used.Add(condition))
            {
                _where = condition;
            }
            else
            {
                missing.Add(where.Column);
            }
        }

        foreach (var name in _mapping.Ignore)
        {
            var found = Indexes(normalized, Normalize(name)).ToList();
            if (found.Count == 0)
            {
                missing.Add(name);
            }

            used.UnionWith(found);
        }

        foreach (var name in _mapping.IgnoreIfPresent)
        {
            used.UnionWith(Indexes(normalized, Normalize(name)));
        }

        foreach (var pattern in _mapping.IgnoreLike)
        {
            var found = Enumerable.Range(0, header.Length).Where(i => WholeName(pattern).IsMatch(Clean(header[i]))).ToList();
            if (found.Count == 0)
            {
                missing.Add(pattern);
            }

            used.UnionWith(found);
        }

        var unexpected = Enumerable.Range(0, header.Length).Where(i => normalized[i].Length > 0 && !used.Contains(i)).ToList();
        if (_mapping.Spread is { } spread)
        {
            // A column named by neither kind of code is not one of them.
            var spreads = unexpected.Where(i => !_spreadsCodes || CodeShape.IsLevelOne(Clean(header[i])) || CodeShape.IsLevelTwo(Clean(header[i]))).ToList();
            if (spreads.Count == 0 || spreads.DistinctBy(i => normalized[i]).Count() != spreads.Count)
            {
                throw new ContentException($"{Member}: the columns for each {spread.Name} are missing or repeated.");
            }

            foreach (var i in spreads)
            {
                // Where the column is gets recorded for everyone to see, so a Level I code in its name is not (CPT-09).
                var (name, levelOne) = (Clean(header[i]), _spreadsCodes && CodeShape.IsLevelOne(Clean(header[i])));
                if (levelOne && !_keepLevelOne)
                {
                    _withheld.Add(i);
                    continue;
                }

                _spread.Add((name, i));
                positions.Add(levelOne
                    ? new FieldPosition(FieldPosition.Spread(spread.Value, $"column {i + 1}"), "a Level I code", i + 1, null, false)
                    : new FieldPosition(FieldPosition.Spread(spread.Value, name), name, i + 1, null, false));
            }

            unexpected = [.. unexpected.Except(spreads)];
        }

        if (missing.Count == 0 && unexpected.Count == 0)
        {
            return positions;
        }

        // An unknown column can quote licensed text even in a Level II row.
        var samples = new Dictionary<string, IReadOnlyList<string>>();
        if (maySample)
        {
            foreach (var i in unexpected)
            {
                samples.TryAdd(Clean(header[i]), [.. Rows().Skip(_headerRow)
                    .Select(c => i < c.Length ? c[i].Trim() : string.Empty).Where(v => v.Length > 0).Take(Samples)]);
            }
        }

        var types = _mapping.Fields.Values.Where(f => missing.Contains(f.Column!)).DistinctBy(f => f.Column)
            .ToDictionary(f => f.Column!, f => LayoutDiff.Spelled(f.Type));
        foreach (var (column, values) in samples)
        {
            types.TryAdd(column, LayoutDiff.LooksLike(values));
        }

        var diff = new LayoutDiff(missing, [.. unexpected.Select(i => Clean(header[i]))], samples) { Types = types };
        throw new LayoutException($"{Member}: {missing.Count} columns missing, {unexpected.Count} unexpected.", diff);
    }

    private static IEnumerable<int> Indexes(string[] header, string name) =>
        Enumerable.Range(0, header.Length).Where(i => header[i] == name);

    private void CheckPublishedLayout()
    {
        if (_mapping.Layout is not { } rule)
        {
            return;
        }

        using var reader = new StreamReader(_archive.Open(_archive.Find(rule.Member)), Fallback);
        var layout = Clean(reader.ReadToEnd());
        var missing = LayoutLines(rule).Where(expected => !layout.Contains(expected, StringComparison.OrdinalIgnoreCase)).ToList();
        if (missing.Count > 0)
        {
            throw new LayoutException(
                $"{Member}: the published layout no longer says what the mapping expects.",
                new LayoutDiff(missing, [], new Dictionary<string, IReadOnlyList<string>>()));
        }
    }

    private List<string> LayoutLines(LayoutRule rule)
    {
        var places = _mapping.Fields.Values.Where(f => f.Start > 0).Select(f => (f.Column, f.Start, f.Length));
        if (_mapping.Records is { } records)
        {
            places = places.Append((records.Column, records.Start, records.Length));
        }

        return
        [
            .. places.Select(p =>
            {
                var end = p.Start + p.Length - 1;
                return rule.Order == LayoutOrder.BeginEndLength ? $"{p.Column} {p.Start} {end} {p.Length}" : $"{p.Column} {p.Length} {p.Start} {end}";
            }),
            .. rule.Says,
        ];
    }

    private FieldValue Parse(string name, FieldMapping field, string text, int row)
    {
        if (field.Type == FieldType.Choice && field.Values.TryGetValue(text, out var chosen))
        {
            return FieldValue.Of(chosen);
        }

        if (text.Length == 0)
        {
            return field.BlankIsMissing ? FieldValue.Missing : field.BlankIsNone ? FieldValue.Of(string.Empty) : throw Bad("is blank");
        }

        if (IsWithheld(field, text))
        {
            return FieldValue.Missing;
        }

        if (field.NotApplicable is { } marker && text.Equals(marker, StringComparison.OrdinalIgnoreCase))
        {
            return FieldValue.NotApplicable;
        }

        switch (field.Type)
        {
            case FieldType.Choice:
                throw Bad("is not a listed value");
            case FieldType.Description or FieldType.Text:
                return FieldValue.Of(text);
            case FieldType.Code or FieldType.Modifier:
                return IsLevelTwo(field.Type, text) || IsLevelOne(field.Type, text) ? FieldValue.Of(text) : throw Bad("is not a code");
            case FieldType.Date:
                return DateOnly.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    ? FieldValue.Of(date)
                    : throw Bad("is not a date");
            case FieldType.JulianDate:
                return text.Length == 7 && int.TryParse(text.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var julianYear)
                    && int.TryParse(text.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var day)
                    && julianYear is >= 1900 and <= 2100 && day >= 1 && day <= (DateTime.IsLeapYear(julianYear) ? 366 : 365)
                    ? FieldValue.Of(new DateOnly(julianYear, 1, 1).AddDays(day - 1))
                    : throw Bad("is not a year and day");
            case FieldType.Year:
                return text.Length == 4 && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var year) ? FieldValue.Of(year) : throw Bad("is not a year");
            case FieldType.YearQuarter:
                var digits = text.Length == 6 && text[4] == '0' ? text.Remove(4, 1) : text;
                return digits.Length == 5 && digits[4] is >= '1' and <= '4' && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var quarter)
                    && quarter / 10 is >= 2000 and <= 2100
                    ? FieldValue.Of(quarter)
                    : throw Bad("is not a year and quarter");
            default:
                var style = NumberStyles.AllowDecimalPoint
                    | (field.Type == FieldType.Money ? NumberStyles.AllowThousands | NumberStyles.AllowCurrencySymbol : NumberStyles.None);

                // The framework ignores commas wherever they stand, so 12,34 would be read as 1234.
                if ((text.Contains(',') && !Grouped.IsMatch(text)) || !decimal.TryParse(text, style, Dollars, out var number))
                {
                    throw Bad("is not a number");
                }

                return number == 0 && field.ZeroIsMissing ? FieldValue.Missing : FieldValue.Of(number);
        }

        // The value itself stays out: it could be licensed text in the wrong column.
        ContentException Bad(string problem) => new($"{Member}, row {row}: {name} {problem}.");
    }

    private static readonly Regex Grouped = new(@"^\$?[0-9]{1,3}(,[0-9]{3})+(\.[0-9]*)?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly CultureInfo Dollars = CreateDollars();

    private static CultureInfo CreateDollars()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.CurrencySymbol = "$";
        return culture;
    }
}

/// <summary>Dates from the first up to, not including, the second.</summary>
public readonly record struct DateSpan(DateOnly From, DateOnly Until);
