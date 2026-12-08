using System.Globalization;
using System.Text.RegularExpressions;

namespace BreakingB.Ingestion.Documents;

/// <summary>A passage of a document, short enough to search and quote.</summary>
/// <param name="Section">The number of the section it is in, where sections have numbers.</param>
/// <param name="Revised">The day CMS last revised that section.</param>
public sealed partial record Chunk(string? Section, string? Heading, DateOnly? Revised, int FirstPage, int LastPage, string Text)
{
    // About a thousand tokens: far below what an embedding model takes, and enough to stand alone.
    private const int MaximumLength = 4000;

    // A heading and its revision note can each take up several lines.
    private const int HeadingLines = 4;

    /// <summary>Splits a document at its numbered sections, or else by length alone.</summary>
    public static IReadOnlyList<Chunk> Split(IReadOnlyList<DocumentLine> lines, bool sections)
    {
        if (!sections)
        {
            return [.. Parts(null, null, null, lines)];
        }

        var chunks = new List<Chunk>();
        (string Section, string Heading, DateOnly? Revised, int Start)? open = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var end = EndOfSections().IsMatch(lines[i].Text);
            var next = end ? null : HeadingAt(lines, i);
            if (open is { } section && (end || next is not null))
            {
                chunks.AddRange(Parts(section.Section, section.Heading, section.Revised, lines.Skip(section.Start).Take(i - section.Start)));
                open = null;
            }

            if (end && chunks.Count > 0)
            {
                return chunks;
            }

            open = next ?? open;
        }

        if (open is { } last)
        {
            chunks.AddRange(Parts(last.Section, last.Heading, last.Revised, lines.Skip(last.Start)));
        }

        return chunks;
    }

    // Only a revision note tells a heading from its line in the table of contents.
    private static (string Section, string Heading, DateOnly? Revised, int Start)? HeadingAt(IReadOnlyList<DocumentLine> lines, int i)
    {
        var match = Numbered().Match(lines[i].Text);
        if (!match.Success)
        {
            return null;
        }

        for (var j = i + 1; j < lines.Count && j <= i + HeadingLines && !Numbered().IsMatch(lines[j].Text); j++)
        {
            if (!lines[j].Text.StartsWith("(Rev", StringComparison.Ordinal))
            {
                continue;
            }

            var last = j;
            while (!lines[last].Text.Contains(')', StringComparison.Ordinal) && last + 1 < lines.Count && last < j + HeadingLines)
            {
                last++;
            }

            var heading = string.Join(' ', lines.Skip(i + 1).Take(j - i - 1).Select(l => l.Text).Prepend(match.Groups["title"].Value));
            return (match.Groups["number"].Value, heading, Date(string.Join(' ', lines.Skip(j).Take(last - j + 1).Select(l => l.Text))), last + 1);
        }

        return null;
    }

    // The first date in a revision note is the day it was issued.
    private static DateOnly? Date(string note)
    {
        var match = IssueDate().Match(note);
        if (!match.Success)
        {
            return null;
        }

        var parts = match.Groups.Values.Skip(1).Select(g => int.Parse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();
        var year = parts[2] < 100 ? 2000 + parts[2] : parts[2];
        return DateOnly.TryParseExact($"{year:0000}-{parts[0]:00}-{parts[1]:00}", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    private static IEnumerable<Chunk> Parts(string? section, string? heading, DateOnly? revised, IEnumerable<DocumentLine> lines)
    {
        var part = new List<DocumentLine>();
        var length = 0;
        foreach (var line in lines)
        {
            if (part.Count > 0 && length + line.Text.Length >= MaximumLength)
            {
                yield return Join(part);
                part.Clear();
                length = 0;
            }

            part.Add(line);
            length += line.Text.Length + 1;
        }

        if (part.Count > 0)
        {
            yield return Join(part);
        }

        Chunk Join(List<DocumentLine> part) => new(section, heading, revised, part[0].Page, part[^1].Page, string.Join('\n', part.Select(l => l.Text)));
    }

    [GeneratedRegex(@"^(?<number>[0-9]+(\.[0-9]+)*)\s*[-–—]\s*(?<title>\S.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Numbered();

    [GeneratedRegex(@"^Transmittals Issued for this Chapter", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndOfSections();

    [GeneratedRegex(@"([0-9]{1,2})[-/]([0-9]{1,2})[-/]([0-9]{4}|[0-9]{2})\b", RegexOptions.CultureInvariant)]
    private static partial Regex IssueDate();
}
