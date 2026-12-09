using System.Text.RegularExpressions;

namespace BreakingB.Ingestion.Documents;

/// <summary>A passage of a document, short enough to search and quote.</summary>
/// <param name="Section">The number of the section it is in, where sections have numbers.</param>
/// <param name="Revision">The number of the CMS transmittal that last revised that section.</param>
public sealed partial record Chunk(string? Section, string? Heading, string? Revision, int FirstPage, int LastPage, string Text)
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
        (string Section, string Heading, string? Revision, int Start)? open = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var end = EndOfSections().IsMatch(lines[i].Text);
            var next = end ? null : HeadingAt(lines, i);
            if (open is { } section && (end || next is not null))
            {
                chunks.AddRange(Parts(section.Section, section.Heading, section.Revision, lines.Skip(section.Start).Take(i - section.Start)));
                open = null;
            }

            if (end && chunks.Count > 0)
            {
                return chunks;
            }

            open = next ?? open;

            // A second note belongs to a heading of another form, and one section cannot have two revisions.
            if (open is { } current && i >= current.Start && lines[i].Text.StartsWith("(Rev", StringComparison.Ordinal))
            {
                open = current with { Revision = null };
            }
        }

        if (open is { } last)
        {
            chunks.AddRange(Parts(last.Section, last.Heading, last.Revision, lines.Skip(last.Start)));
        }

        return chunks;
    }

    // Only a revision note tells a heading from its line in the table of contents.
    private static (string Section, string Heading, string? Revision, int Start)? HeadingAt(IReadOnlyList<DocumentLine> lines, int i)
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
            return (match.Groups["number"].Value, heading, RevisionNumber().Match(lines[j].Text).Groups["number"] is { Success: true } number ? number.Value : null, last + 1);
        }

        return null;
    }

    private static IEnumerable<Chunk> Parts(string? section, string? heading, string? revision, IEnumerable<DocumentLine> lines)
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

        Chunk Join(List<DocumentLine> part) => new(section, heading, revision, part[0].Page, part[^1].Page, string.Join('\n', part.Select(l => l.Text)));
    }

    [GeneratedRegex(@"^(?<number>[0-9]+(\.[0-9]+)*)\s*[-–—]\s*(?<title>\S.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Numbered();

    [GeneratedRegex(@"^Transmittals Issued for this Chapter", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndOfSections();

    [GeneratedRegex(@"^\(Rev[^0-9]*(?<number>[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex RevisionNumber();
}
