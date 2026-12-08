using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BreakingB.Ingestion.Sources;

namespace BreakingB.Ingestion.Reading;

/// <summary>Reads one file of a release through its mapping.</summary>
public sealed class MappedFile
{
    // Titles and notes come first in some files; the column names are never far below.
    private const int DeepestHeader = 50;
    private const int Samples = 3;

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Encoding Fallback = CreateFallback();

    private readonly SourceArchive _archive;
    private readonly FileMapping _mapping;
    private readonly Encoding _encoding;
    private readonly bool _keepLevelOne;
    private readonly List<string[]> _top = [];
    private readonly Dictionary<string, int> _columns = [];
    private readonly int _headerRow;
    private char _separator = ',';

    /// <summary>Opens the file and matches its structure.</summary>
    /// <param name="keepLevelOne">Whether an accepted license lets Level I rows through (CPT-09).</param>
    /// <param name="mayHoldLevelOne">Whether the file may hold Level I content, so that no values of unknown columns are shown.</param>
    /// <exception cref="LayoutException">The structure is not the mapped one.</exception>
    /// <exception cref="ContentException">The file is missing or cannot be read.</exception>
    public MappedFile(SourceArchive archive, FileMapping mapping, bool keepLevelOne, bool mayHoldLevelOne)
    {
        _archive = archive;
        _mapping = mapping;
        _keepLevelOne = keepLevelOne;
        Member = archive.Find(mapping.Member);
        _encoding = DetectEncoding();
        if (mapping.Format == MappedFormat.Fixed)
        {
            CheckPublishedLayout();
            Positions = [.. mapping.Fields.Select(f => new FieldPosition(f.Key, f.Value.Column ?? f.Key, f.Value.Start, f.Value.Length, false))];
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

    /// <summary>The records, in order. The first bad value throws <see cref="ContentException"/>.</summary>
    public IEnumerable<SourceRecord> Read()
    {
        LevelOneRowsDropped = 0;
        var row = 0;
        foreach (var cells in Rows())
        {
            row++;
            if (row <= _headerRow || cells.All(string.IsNullOrWhiteSpace))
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

            if (_mapping.Format == MappedFormat.Csv && Enumerable.Range(0, cells.Length).Any(i => IsUnnamed(i) && !string.IsNullOrWhiteSpace(cells[i])))
            {
                throw new ContentException($"{Member}, row {row}: a value has no column name.");
            }

            yield return new SourceRecord(row, _mapping.Fields.ToDictionary(f => f.Key, f => Parse(f.Key, f.Value, Cell(cells, f.Key), row)));
        }
    }

    /// <summary>The service dates the file covers.</summary>
    /// <param name="linkYear">The year in the release's link.</param>
    /// <param name="statedYear">The year the link says the data is for, when it says so.</param>
    public DateSpan ServiceDates(int linkYear, int? statedYear)
    {
        if (_mapping.Dates.LinkYear)
        {
            return new DateSpan(new DateOnly(linkYear, 1, 1), new DateOnly(linkYear + 1, 1, 1));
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
        if (statedYear is { } stated && stated != year)
        {
            throw new ContentException($"{Member} holds {year}, but its link says {stated}.");
        }

        return new DateSpan(new DateOnly(year, 1, 1), new DateOnly(year, 1, 1).AddMonths(3 * (quarter % 10)));
    }

    /// <summary>
    /// Writes a copy for archiving without a license (CPT-09): the column names, the dates, and from
    /// Level II rows the mapped columns. Records keep their numbers. A row that is neither level is left
    /// out too, so read the file through first, which refuses such a row.
    /// </summary>
    public void WriteFiltered(Stream destination)
    {
        if (_mapping.Format != MappedFormat.Csv)
        {
            throw new NotSupportedException("Only CSV files are filtered.");
        }

        var keep = _columns.Values.ToHashSet();
        var dates = _mapping.Dates.Text is { } text ? SourceDefinition.Pattern(text) : null;
        IEnumerable<string> Keep(string[] cells, int i) =>
            i == _headerRow - 1 ? cells
            : i < _headerRow ? cells.Select(c => dates?.Match(Clean(c)) is { Success: true } match ? match.Value : string.Empty)
            : IsLevelTwo(cells) ? cells.Select((c, column) => keep.Contains(column) ? c : string.Empty)
            : [];

        using var writer = new StreamWriter(destination, new UTF8Encoding(false), leaveOpen: true);
        Csv.Write(writer, Rows().Select(Keep));
    }

    private static Encoding CreateFallback()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }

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

    private IEnumerable<string[]> Rows()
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

    private string Cell(string[] cells, string field)
    {
        if (_mapping.Format == MappedFormat.Csv)
        {
            return _columns.TryGetValue(field, out var column) && column < cells.Length ? cells[column].Trim() : string.Empty;
        }

        var (start, length) = (_mapping.Fields[field].Start - 1, _mapping.Fields[field].Length);
        return start < cells[0].Length ? cells[0].Substring(start, Math.Min(length, cells[0].Length - start)).Trim() : string.Empty;
    }

    private IEnumerable<string> Codes(string[] cells) =>
        _mapping.Fields.Where(f => f.Value.Type == FieldType.Code).Select(f => Cell(cells, f.Key));

    private bool IsLevelOne(string[] cells) => Codes(cells).Any(CodeShape.IsLevelOne);

    private bool IsLevelTwo(string[] cells) => Codes(cells).All(CodeShape.IsLevelTwo);

    private bool IsUnnamed(int column) => column >= _top[_headerRow - 1].Length || string.IsNullOrWhiteSpace(_top[_headerRow - 1][column]);

    private int FindHeader()
    {
        // The row with the most mapped column names is the header, whole or damaged.
        var names = _mapping.Fields.Values.SelectMany(f => f.Aliases.Prepend(f.Column!)).Select(Normalize).ToHashSet();
        var best = (Separator: ',', Row: 0, Hits: 0);
        ContentException? malformed = null;
        foreach (var separator in ",\t")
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
                new LayoutDiff([.. _mapping.Fields.Values.Select(f => f.Column!)], [], new Dictionary<string, IReadOnlyList<string>>()));

        (int Row, int Hits) Best(char separator)
        {
            _separator = separator;
            return Rows().Take(DeepestHeader).Select((cells, i) => (Row: i + 1, Hits: cells.Select(Normalize).Distinct().Count(names.Contains))).MaxBy(x => x.Hits);
        }
    }

    private List<FieldPosition> MatchColumns(bool maySample)
    {
        var header = _top[_headerRow - 1];
        var normalized = header.Select(Normalize).ToArray();
        var positions = new List<FieldPosition>();
        var missing = new List<string>();
        var used = new HashSet<int>();
        foreach (var (name, field) in _mapping.Fields)
        {
            var candidates = field.Aliases.Prepend(field.Column!)
                .Select(n => (Name: n, Found: Indexes(normalized, Normalize(n)).ToList()))
                .Where(x => x.Found.Count > 0).ToList();
            if (candidates is [{ Found: [var index] } only] && used.Add(index))
            {
                _columns[name] = index;
                positions.Add(new FieldPosition(name, Clean(header[index]), index + 1, null, only.Name != field.Column));
            }
            else if (candidates.Count > 0 || field.AbsentBefore is not { } day || StatedDates().From >= day)
            {
                // Absent, or ambiguous: two columns that could each be it.
                missing.Add(field.Column!);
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

        var unexpected = Enumerable.Range(0, header.Length).Where(i => normalized[i].Length > 0 && !used.Contains(i)).ToList();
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

        var diff = new LayoutDiff(missing, [.. unexpected.Select(i => Clean(header[i]))], samples);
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
        var missing = _mapping.Fields.Values
            .Select(f =>
            {
                var end = f.Start + f.Length - 1;
                return rule.Order == LayoutOrder.BeginEndLength ? $"{f.Column} {f.Start} {end} {f.Length}" : $"{f.Column} {f.Length} {f.Start} {end}";
            })
            .Where(expected => !layout.Contains(expected, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (missing.Count > 0)
        {
            throw new LayoutException(
                $"{Member}: the published layout no longer says what the mapping expects.",
                new LayoutDiff(missing, [], new Dictionary<string, IReadOnlyList<string>>()));
        }
    }

    private FieldValue Parse(string name, FieldMapping field, string text, int row)
    {
        if (field.Type == FieldType.Choice)
        {
            return field.Values.TryGetValue(text, out var chosen) ? FieldValue.Of(chosen) : throw Bad("is not a listed value");
        }

        if (text.Length == 0)
        {
            return field.BlankIsMissing ? FieldValue.Missing : throw Bad("is blank");
        }

        if (field.NotApplicable is { } marker && text.Equals(marker, StringComparison.OrdinalIgnoreCase))
        {
            return FieldValue.NotApplicable;
        }

        switch (field.Type)
        {
            case FieldType.Text:
                return FieldValue.Of(text);
            case FieldType.Code:
                return CodeShape.IsLevelTwo(text) || CodeShape.IsLevelOne(text) ? FieldValue.Of(text) : throw Bad("is not a code");
            case FieldType.YearQuarter:
                return text.Length == 5 && text[4] is >= '1' and <= '4' && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var quarter)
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
