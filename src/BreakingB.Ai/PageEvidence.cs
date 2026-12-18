using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BreakingB.Ai;

/// <summary>What a part of a page says about one qualifier of an amount, such as its state.</summary>
internal enum Says
{
    Nothing,

    /// <summary>The qualifier asked for, and nothing against it.</summary>
    Same,

    /// <summary>Something that does not settle it, such as several states.</summary>
    Unclear,

    /// <summary>Another value: another state, other dates, a copayment.</summary>
    Other,
}

/// <summary>
/// Where one quote stands on a page: its own row, without the parts that belong to another code; the heading of the
/// amount's column or its key in a JSON file, where the page has one; whether the row is a table's; what the line holds
/// before an earlier code; and the place to look upward from.
/// </summary>
internal sealed record Spot(string Quote, string Row, string? Column, bool Tabular, string Before, int First)
{
    /// <summary>What the page says of the amount itself, when its column says it: the row's other cells are about others.</summary>
    public Spot OfAmount => Column is null ? this : this with { Quote = Column, Row = Column, Column = null };
}

/// <summary>What the page says about a qualifier in the amount's own row, and in the nearest heading above it.</summary>
internal readonly record struct Verdict(Says Own, Says Above)
{
    /// <summary>The row decides when it speaks of it at all.</summary>
    public Says Row => Own == Says.Nothing ? Above : Own;

    /// <summary>A row that leaves it open, such as one with only the year, is settled by the heading.</summary>
    public Says Both => Own is Says.Nothing or Says.Unclear && Above != Says.Nothing ? Above : Own;
}

/// <summary>
/// A fetched page as rows, so a fact counts for an amount only where the page ties them (AI-04): in the amount's own
/// row, in its column's heading, or in the nearest heading above that speaks of it. The same words elsewhere on the
/// page are about something else.
/// </summary>
internal sealed partial class PageEvidence
{
    private const int MostOccurrences = 5;
    private const int MostCells = 400;
    private readonly List<(int Start, int End, int Line)> _parts = [];
    private readonly List<string> _lines = [];
    private readonly Dictionary<int, List<int>> _headings = [];
    private readonly Dictionary<string, List<int>> _mentions = new(StringComparer.Ordinal);

    /// <summary>The page's words, with single spaces.</summary>
    public string Flat { get; }

    private PageEvidence(string text)
    {
        var flat = new StringBuilder(text.Length);
        foreach (var line in text.Split('\n'))
        {
            var clean = WebFindings.Clean(line);
            if (clean.Length == 0)
            {
                continue;
            }

            _lines.Add(line);

            // A sentence is a part of its own: prose that names a place and then another amount does not tie them.
            foreach (var part in SentenceEnd().Split(clean))
            {
                if (flat.Length > 0)
                {
                    flat.Append(' ');
                }

                var start = flat.Length;
                flat.Append(part);
                _parts.Add((start, flat.Length, _lines.Count - 1));
            }
        }

        Flat = flat.ToString();
    }

    public static PageEvidence Read(string text) => new(text);

    /// <summary>Each place the page has the quote as whole words and numbers: a quote cut inside an amount is not one.</summary>
    public IReadOnlyList<Spot> Find(string quote, decimal? amount)
    {
        var spots = new List<Spot>();
        for (var at = 0; spots.Count < MostOccurrences && quote.Length > 0; at++)
        {
            at = Flat.IndexOf(quote, at, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                break;
            }

            if (Whole(at, at + quote.Length))
            {
                spots.Add(At(at, at + quote.Length, amount));
            }
        }

        return spots;
    }

    private bool Whole(int start, int end) =>
        !(start > 0 && ((char.IsLetterOrDigit(Flat[start]) && char.IsLetterOrDigit(Flat[start - 1]))
            || (char.IsDigit(Flat[start]) && start > 1 && Flat[start - 1] is '.' or ',' && char.IsDigit(Flat[start - 2]))))
        && !(end < Flat.Length && char.IsLetterOrDigit(Flat[end - 1])
            && (char.IsLetterOrDigit(Flat[end]) || (char.IsDigit(Flat[end - 1]) && Flat[end] is '.' or ',' && end + 1 < Flat.Length && char.IsDigit(Flat[end + 1]))));

    private Spot At(int start, int end, decimal? amount)
    {
        var first = PartAt(start);
        var last = PartAt(end - 1);
        var (from, to) = (_parts[first].Start, _parts[last].End);
        if (amount is { } value && _parts[first].Line == _parts[last].Line && Column(_parts[first].Line, value) is { } heading)
        {
            // A row of a table: the whole line is about the one item, and the column heading says which amount it is.
            return new Spot(Flat[start..end], WebFindings.Clean(_lines[_parts[first].Line]), heading, true, "", FirstOfLine(first));
        }

        // Without columns, what stands beyond the next code on either side may be that code's.
        var earlier = "";
        var left = Flat[from..start];
        var right = Flat[end..to];
        if (WebFindings.Codes(left).LastOrDefault() is { } before)
        {
            earlier = left[..(before.Index + before.Length)];
            from += before.Index + before.Length;
        }

        if (WebFindings.Codes(right).FirstOrDefault() is { } after)
        {
            to = end + after.Index;
        }

        // A layout with one cell a line can leave a row's place and year on the line after its amount.
        var row = Flat[from..to];
        if (last + 1 < _parts.Count && _parts[last + 1] is var next && next.Line != _parts[last].Line && to == _parts[last].End
            && Bare().Replace(WebFindings.StateMention.Replace(Flat[next.Start..next.End], " "), " ").All(c => !char.IsLetterOrDigit(c)))
        {
            row += " " + Flat[next.Start..next.End];
        }

        var keys = amount is null ? [] : Keyed().Matches(row).Where(m => Number(m.Groups[2].Value.TrimEnd('.', ',')) == amount).Select(m => m.Groups[1].Value).Distinct().ToList();
        return new Spot(Flat[start..end], row, keys.Count == 1 ? keys[0] : null, false, earlier, first);
    }

    private int PartAt(int position)
    {
        var (low, high) = (0, _parts.Count - 1);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            (low, high) = _parts[middle].Start <= position ? (middle, high) : (low, middle - 1);
        }

        return low;
    }

    private int FirstOfLine(int part)
    {
        while (part > 0 && _parts[part - 1].Line == _parts[part].Line)
        {
            part--;
        }

        return part;
    }

    /// <summary>
    /// What the page says about a qualifier at a spot: in its row or column heading, and in the nearest heading above that
    /// mentions one. A row of another code is no heading: one in between that says something else leaves it unclear whose
    /// value a silent row has.
    /// </summary>
    public Verdict Judge(Spot spot, string about, Regex mention, Func<string, Says> says)
    {
        // What the quote itself says stands, whatever the rest of its row adds.
        var own = says(spot.Quote) == Says.Other ? Says.Other : says(spot.Column is null ? spot.Row : $"{spot.Column} ; {spot.Row}");
        if (says(spot.Before) is Says.Other or Says.Unclear)
        {
            return new Verdict(own, Says.Unclear);
        }

        if (!_mentions.TryGetValue(about, out var parts))
        {
            _mentions[about] = parts = [.. Enumerable.Range(0, _parts.Count).Where(i => mention.IsMatch(Flat.AsSpan(_parts[i].Start, _parts[i].End - _parts[i].Start)))];
        }

        var at = parts.BinarySearch(spot.First);
        for (var i = (at < 0 ? ~at : at) - 1; i >= 0; i--)
        {
            var text = Flat[_parts[parts[i]].Start.._parts[parts[i]].End];
            var said = says(text);
            if (said == Says.Nothing)
            {
                continue;
            }

            if (!WebFindings.Codes(text).Any())
            {
                return new Verdict(own, said);
            }

            if (said != Says.Same && !spot.Tabular)
            {
                return new Verdict(own, Says.Unclear);
            }
        }

        return new Verdict(own, Says.Nothing);
    }

    /// <summary>
    /// The heading of the column that holds an amount: the line is a row of cells, exactly one of them is the amount, and
    /// the nearest line above with as many cells and no code is the heading row. Null when the page has no such columns.
    /// </summary>
    private string? Column(int line, decimal amount)
    {
        var cells = Cells(_lines[line]);
        if (cells.Count is < 3 or > MostCells)
        {
            return null;
        }

        var at = Enumerable.Range(0, cells.Count).Where(i => Number(cells[i]) == amount).ToList();
        if (at.Count != 1)
        {
            return null;
        }

        // Rows with as many cells and no code, found once for a page: a price file has thousands of rows under one heading.
        if (!_headings.TryGetValue(cells.Count, out var rows))
        {
            _headings[cells.Count] = rows = [.. Enumerable.Range(0, _lines.Count).Where(i => Cells(_lines[i]) is var row && row.Count == cells.Count && !row.Any(c => WebFindings.Codes(c).Any()))];
        }

        return rows.Where(i => i < line).Reverse().Select(i => Cells(_lines[i])[at[0]]).FirstOrDefault(h => Number(h) is null && h.Any(char.IsLetter)) is { } heading
            ? WebFindings.Clean(heading)
            : null;
    }

    private static decimal? Number(string cell) =>
        Amount().IsMatch(cell) && decimal.TryParse(cell.TrimStart('$', ' ').Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            ? decimal.Round(value, 2, MidpointRounding.AwayFromZero)
            : null;

    /// <summary>A line's cells: a web page's table cells, or the fields of a delimited row, quoted ones included.</summary>
    private static List<string> Cells(string line)
    {
        if (line.Contains('\t', StringComparison.Ordinal))
        {
            return [.. line.Split('\t').Select(c => c.Trim())];
        }

        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        foreach (var c in line)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ',' && !quoted)
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        cells.Add(cell.ToString().Trim());
        return cells;
    }

    [GeneratedRegex(@"(?<=[.!?])\s+(?=[A-Z0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"^\$?\s?[0-9][0-9,]*(\.[0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Amount();

    // Dates and years, which with a state's name are all a dangling cell of a row holds.
    [GeneratedRegex(@"[0-9]{1,4}([/-][0-9]{1,4}){1,2}|(?:19|20)[0-9]{2}|\bto\b|\bthrough\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Bare();

    // A number in a JSON price file, with its key.
    [GeneratedRegex(@"""([A-Za-z_]+)""\s*:\s*""?(\$?[0-9][0-9,.]*)", RegexOptions.CultureInvariant)]
    private static partial Regex Keyed();
}
