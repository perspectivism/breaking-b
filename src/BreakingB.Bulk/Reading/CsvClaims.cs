using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CsvHelper;
using CsvHelper.Configuration;

namespace BreakingB.Bulk.Reading;

/// <summary>
/// Reads a CSV upload: one row per service line, the first row naming the columns (docs/bulk-and-edi.md). Columns
/// are named as the worksheet's import names them, plus a claim and a state; every other column is ignored and never
/// kept. Rows with the same claim are priced together, numbered in row order; without a claim column, each row is its
/// own claim.
/// </summary>
public static class CsvClaims
{
    private enum Column
    {
        Charge,
        Claim,
        Code,
        Date,
        Modifier,
        State,
        Units,
        Zip,
    }

    // Header names, compared in lowercase with punctuation as spaces, as the worksheet's import compares them.
    private static readonly Dictionary<string, Column> Headers = new(StringComparer.Ordinal)
    {
        ["billed"] = Column.Charge,
        ["billed amount"] = Column.Charge,
        ["charge"] = Column.Charge,
        ["charges"] = Column.Charge,
        ["claim"] = Column.Claim,
        ["claim control number"] = Column.Claim,
        ["claim id"] = Column.Claim,
        ["claim number"] = Column.Claim,
        ["code"] = Column.Code,
        ["cpt"] = Column.Code,
        ["cpt code"] = Column.Code,
        ["cpt hcpcs"] = Column.Code,
        ["cpt hcpcs code"] = Column.Code,
        ["date"] = Column.Date,
        ["date of service"] = Column.Date,
        ["dateofservice"] = Column.Date,
        ["dos"] = Column.Date,
        ["hcpcs"] = Column.Code,
        ["hcpcs code"] = Column.Code,
        ["hcpcs cpt"] = Column.Code,
        ["hcpcs cpt code"] = Column.Code,
        ["mod"] = Column.Modifier,
        ["mod 1"] = Column.Modifier,
        ["mod 2"] = Column.Modifier,
        ["mod 3"] = Column.Modifier,
        ["mod 4"] = Column.Modifier,
        ["mod1"] = Column.Modifier,
        ["mod2"] = Column.Modifier,
        ["mod3"] = Column.Modifier,
        ["mod4"] = Column.Modifier,
        ["modifier"] = Column.Modifier,
        ["modifier 1"] = Column.Modifier,
        ["modifier 2"] = Column.Modifier,
        ["modifier 3"] = Column.Modifier,
        ["modifier 4"] = Column.Modifier,
        ["modifier1"] = Column.Modifier,
        ["modifier2"] = Column.Modifier,
        ["modifier3"] = Column.Modifier,
        ["modifier4"] = Column.Modifier,
        ["modifiers"] = Column.Modifier,
        ["postal code"] = Column.Zip,
        ["proc code"] = Column.Code,
        ["procedure"] = Column.Code,
        ["procedure code"] = Column.Code,
        ["qty"] = Column.Units,
        ["quantity"] = Column.Units,
        ["service date"] = Column.Date,
        ["state"] = Column.State,
        ["submitted charge"] = Column.Charge,
        ["unit"] = Column.Units,
        ["units"] = Column.Units,
        ["zip"] = Column.Zip,
        ["zip code"] = Column.Zip,
        ["zipcode"] = Column.Zip,
    };

    /// <summary>The name a header is compared by: lowercase, punctuation and runs of spaces as one space.</summary>
    public static string Normalize(string header) =>
        string.Join(' ', new string([.. header.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Reads the rows. A claim's rows are held until the claim's last row is read, so with a claim column the rows of
    /// one claim must be together; a claim seen again after another claim is skipped with its position.
    /// </summary>
    public static async IAsyncEnumerable<ReadItem> ReadAsync(TextReader reader, UploadLimits limits, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var configuration = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            BadDataFound = null,
            DetectColumnCountChanges = false,
            MaxFieldSize = limits.MostSegmentCharacters,
            MissingFieldFound = null,
        };
        using var csv = new CsvReader(new RecordLimitedReader(reader, limits.MostSegmentCharacters), configuration);
        var row = 1;
        if (!await Read(csv))
        {
            throw new UploadRejectedException("The file is empty. Its first row names the columns.");
        }

        var columns = new List<(int Index, Column Column)>();
        // The header row's own cells: with missing fields allowed, reading past them would never stop.
        var headers = csv.Parser.Record ?? [];
        for (var i = 0; i < headers.Length; i++)
        {
            if (Headers.TryGetValue(Normalize(headers[i]), out var column))
            {
                columns.Add((i, column));
            }
        }

        if (!columns.Any(c => c.Column == Column.Code))
        {
            // Names that would do, but for what is between them.
            var between = new[] { (Text: ";", Name: "semicolons"), (Text: "\t", Name: "tabs") }
                .FirstOrDefault(d => (csv.Parser.RawRecord ?? string.Empty).Split(d.Text).Any(h => Headers.GetValueOrDefault(Normalize(h)) == Column.Code && Headers.ContainsKey(Normalize(h))));
            throw new UploadRejectedException(between.Name is { } name
                ? $"The columns are separated by {name}, not commas. Save the file as CSV (comma delimited), then add it again."
                : "The first row does not name the columns. Put their names in the first row, with one column named code.");
        }

        if (columns.GroupBy(c => c.Column).Any(g => g.Key != Column.Modifier && g.Count() > 1))
        {
            throw new UploadRejectedException("Two columns have names for the same input. Keep one of each, except modifiers.");
        }

        if (columns.Count(c => c.Column == Column.Modifier) > 4)
        {
            throw new UploadRejectedException("More than four columns name modifiers.");
        }

        var byClaimColumn = columns.Any(c => c.Column == Column.Claim);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var claim = 0;
        Pending? pending = null;
        while (await Read(csv))
        {
            cancellationToken.ThrowIfCancellationRequested();
            row++;
            var cells = columns.Select(c => (c.Column, Value: (csv.GetField(c.Index) ?? string.Empty).Trim())).ToList();
            if (cells.All(c => c.Value.Length == 0))
            {
                continue;
            }

            var key = byClaimColumn ? cells.First(c => c.Column == Column.Claim).Value : null;
            // A row with no claim number names no claim, so nothing says it belongs with the row before it.
            if (pending is not null && (key is null or "" || key != pending.Key))
            {
                yield return pending.Finish(limits);
                pending = null;
            }

            if (pending is null)
            {
                if (++claim > limits.MostClaims)
                {
                    throw new UploadRejectedException($"The file has more than {limits.MostClaims} claims.");
                }

                pending = new Pending(claim, row, key);
                if (key is { Length: > 0 } && !seen.Add(key))
                {
                    pending.Skip($"The claim's rows are not together: it appears again at row {row}.");
                }
            }

            pending.Add(row, cells);
        }

        if (pending is not null)
        {
            yield return pending.Finish(limits);
        }

        async Task<bool> Read(CsvReader r)
        {
            try
            {
                return await r.ReadAsync();
            }
            catch (CsvHelperException)
            {
                throw new UploadRejectedException($"The file is not CSV that Breaking B can read near row {row + 1}.");
            }
        }
    }

    /// <summary>A two-letter state.</summary>
    public static bool IsState(string state) => state.Length == 2 && state.All(char.IsAsciiLetterUpper);

    /// <summary>A five- or nine-digit ZIP code, with or without a hyphen.</summary>
    public static string? Zip(string text)
    {
        var digits = text.Replace("-", string.Empty, StringComparison.Ordinal);
        return digits.Length is 5 or 9 && digits.All(char.IsAsciiDigit) ? digits : null;
    }

    // The worksheet's import reads an amount the same way (worksheet/model.ts, money).
    private static string Amount(string text) => Plain(text.TrimStart('$').Trim());

    private static string Plain(string text)
    {
        // Commas go only where they group thousands: 12,50 is not 1250.
        var number = Grouped.IsMatch(text) ? text.Replace(",", string.Empty, StringComparison.Ordinal) : text;
        return number.Length < 2 ? number
            : number[0] == '.' ? $"0{number}"
            : number[^1] == '.' ? number[..^1]
            : number;
    }

    private static readonly Regex Grouped = new(@"^[1-9][0-9]{0,2}(,[0-9]{3})+(\.[0-9]*)?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>A date written as 2026-11-03, 11/03/2026 or 20261103.</summary>
    public static DateOnly? Day(string text) =>
        DateOnly.TryParseExact(text, ["yyyy-MM-dd", "M/d/yyyy", "MM/dd/yyyy", "yyyyMMdd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["charge"] = "a malformed charge",
        ["code"] = "a missing or malformed code",
        ["modifiers"] = "a malformed modifier, or more than four",
        ["state"] = "a malformed state",
        ["units"] = "malformed units",
        ["zip"] = "a malformed ZIP code",
    };

    private sealed class Pending(int claim, int firstRow, string? key)
    {
        private readonly List<ReadLine> _lines = [];
        private readonly int _firstRow = firstRow;
        private string? _skip;
        private int _lastRow = firstRow;

        public string? Key => key;

        public void Skip(string reason) => _skip ??= reason;

        public void Add(int row, List<(Column Column, string Value)> cells)
        {
            _lastRow = row;
            string Cell(Column column) => cells.FirstOrDefault(c => c.Column == column).Value ?? string.Empty;
            var code = Cell(Column.Code).ToUpperInvariant();
            var modifiers = cells.Where(c => c.Column == Column.Modifier).SelectMany(c => c.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)).Select(m => m.ToUpperInvariant()).ToList();
            var units = Plain(Cell(Column.Units));
            var charge = Amount(Cell(Column.Charge));
            var zip = Cell(Column.Zip);
            var state = Cell(Column.State).ToUpperInvariant();
            var date = Cell(Column.Date);

            var fields = new LineFields
            {
                Code = code,
                Modifiers = modifiers,
                Units = units.Length == 0 ? null : units,
                DateOfService = Day(date),
                Zip = zip.Length == 0 ? null : zip,
                State = state.Length == 0 ? null : state,
                Charge = charge.Length == 0 ? null : charge,
            };
            if (LineShapes.Problems(fields).FirstOrDefault() is { Field: { } field } problem)
            {
                Skip($"Row {row} has {Names[field]}. {problem.Message}");
            }
            else if (Day(date) is null)
            {
                Skip(date.Length == 0 ? $"Row {row} has no date of service." : $"Row {row} has a malformed date of service. Write it as 2026-11-03 or 11/3/2026.");
            }

            _lines.Add(new ReadLine(_lines.Count + 1, fields with { Zip = fields.Zip is null ? null : Zip(fields.Zip) }));
        }

        public ReadItem Finish(UploadLimits limits)
        {
            var position = _lastRow > _firstRow ? $"rows {_firstRow} to {_lastRow}" : $"row {_firstRow}";
            if (_skip is null && _lines.Count > limits.MostLinesPerClaim)
            {
                Skip($"The claim has more than {limits.MostLinesPerClaim} lines, the most Breaking B prices together.");
            }

            return _skip is { } why ? new SkippedClaim(claim, position, why) : new ReadClaim(claim, position, key is { Length: > 0 } ? key[..Math.Min(key.Length, 38)] : null, _lines);
        }
    }
}
