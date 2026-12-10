using System.Text;

namespace BreakingB.Bulk.Reading;

/// <summary>The four delimiters an interchange header sets (EDI-06).</summary>
public sealed record Delimiters(char Element, char Repetition, char Component, char Segment);

/// <summary>One segment: its identifier, its elements and its position in the file.</summary>
public sealed class Segment(string[] parts, long number, char component)
{
    public string Id => parts[0];

    public long Number => number;

    /// <summary>Element <paramref name="position"/>, counted from 1 as the guides count it, or empty when absent.</summary>
    public string this[int position] => position < parts.Length ? parts[position] : string.Empty;

    public int Count => parts.Length - 1;

    /// <summary>Component <paramref name="component"/> of element <paramref name="position"/>, both counted from 1.</summary>
    public string Part(int position, int componentNumber)
    {
        var components = this[position].Split(component);
        return componentNumber <= components.Length ? components[componentNumber - 1] : string.Empty;
    }

    public int Parts(int position) => this[position].Length == 0 ? 0 : this[position].Split(component).Length;
}

/// <summary>
/// Reads an interchange one segment at a time, without an X12 library (EDI-06, ADR 0010). Every rule here cites
/// the public sources in docs/bulk-and-edi.md (EDI-04):
/// <list type="bullet">
/// <item>The delimiters are whatever the submitter set in fixed positions of the interchange header (S1 section 6.1).</item>
/// <item>The character after "ISA" separates elements; the header's last element is the component separator, and the
/// character after it ends every segment (S4, ISA segment notes).</item>
/// <item>Every header element has a fixed size, so every position is filled (S3, ISA01 to ISA16; S4); ISA11 is the
/// repetition separator (S1 Table 3).</item>
/// </list>
/// Line breaks after a segment terminator are tolerated unless a line break is itself a delimiter.
/// </summary>
public sealed class X12Segments
{
    /// <summary>The fixed size of each interchange header element, ISA01 to ISA16 (S3).</summary>
    private static readonly int[] HeaderSizes = [2, 10, 2, 10, 2, 15, 2, 15, 6, 4, 1, 5, 9, 1, 1, 1];

    /// <summary>"ISA", then each element with the separator before it; the terminator follows.</summary>
    public static readonly int HeaderLength = 3 + HeaderSizes.Length + HeaderSizes.Sum();

    private readonly TextReader _reader;
    private readonly UploadLimits _limits;
    private readonly StringBuilder _segment = new();
    private readonly char[] _buffer = new char[16_384];
    private int _bufferLength;
    private int _bufferAt;

    private X12Segments(TextReader reader, UploadLimits limits, Delimiters delimiters, Segment header)
    {
        _reader = reader;
        _limits = limits;
        Delimiters = delimiters;
        Header = header;
    }

    public Delimiters Delimiters { get; }

    /// <summary>The interchange header, already checked.</summary>
    public Segment Header { get; }

    /// <summary>Segments read so far, the header included.</summary>
    public long Read { get; private set; } = 1;

    /// <summary>Reads and checks the interchange header, which sets the delimiters for the rest.</summary>
    public static async Task<X12Segments> OpenAsync(TextReader reader, UploadLimits limits, CancellationToken cancellationToken)
    {
        var header = new char[HeaderLength + 1];
        var read = 0;
        while (read < header.Length && await reader.ReadAsync(header.AsMemory(read), cancellationToken) is var n and > 0)
        {
            read += n;
        }

        var text = new string(header, 0, read);
        if (!text.StartsWith("ISA", StringComparison.Ordinal) || read < header.Length)
        {
            throw new UploadRejectedException("The file does not start with an interchange header (ISA) of the right length.");
        }

        var element = text[3];
        var component = text[HeaderLength - 1];
        var terminator = text[HeaderLength];
        var parts = text[..HeaderLength].Split(element);
        if (parts.Length != HeaderSizes.Length + 1 || parts.Skip(1).Select(p => p.Length).Where((length, i) => length != HeaderSizes[i]).Any())
        {
            throw new UploadRejectedException("The interchange header (ISA) does not have its 16 elements at their fixed sizes.");
        }

        var repetition = parts[11][0];
        char[] all = [element, repetition, component, terminator];
        if (all.Distinct().Count() != all.Length || all.Any(c => char.IsAsciiLetterOrDigit(c) || c == ' '))
        {
            throw new UploadRejectedException("The interchange header (ISA) sets delimiters that are not distinct, or that are letters, digits or spaces.");
        }

        var delimiters = new Delimiters(element, repetition, component, terminator);
        return new X12Segments(reader, limits, delimiters, new Segment(parts, 1, component));
    }

    /// <summary>The next segment, or null at the end of the file.</summary>
    public async Task<Segment?> NextAsync(CancellationToken cancellationToken)
    {
        _segment.Clear();
        var started = false;
        while (true)
        {
            if (_bufferAt == _bufferLength)
            {
                _bufferLength = await _reader.ReadAsync(_buffer.AsMemory(), cancellationToken);
                _bufferAt = 0;
                if (_bufferLength == 0)
                {
                    if (_segment.ToString().Trim().Length > 0)
                    {
                        throw new UploadRejectedException($"The file ends inside segment {Read + 1}, without a segment terminator.");
                    }

                    return null;
                }
            }

            var c = _buffer[_bufferAt++];
            if (c == Delimiters.Segment)
            {
                return Finish();
            }

            // Line breaks between segments are not part of them, unless the file uses one as a delimiter.
            if (!started && c is '\r' or '\n')
            {
                continue;
            }

            started = true;
            _segment.Append(c);
            if (_segment.Length > _limits.MostSegmentCharacters)
            {
                throw new UploadRejectedException($"Segment {Read + 1} is longer than {_limits.MostSegmentCharacters} characters.");
            }
        }
    }

    private Segment Finish()
    {
        Read++;
        if (Read > _limits.MostSegments)
        {
            throw new UploadRejectedException($"The file has more than {_limits.MostSegments} segments.");
        }

        // A terminator of a line feed may follow a carriage return that belongs to it.
        var text = Delimiters.Segment == '\n' && _segment.Length > 0 && _segment[^1] == '\r' ? _segment.ToString(0, _segment.Length - 1) : _segment.ToString();
        var parts = text.Split(Delimiters.Element);
        if (parts[0].Length is < 2 or > 3 || !parts[0].All(char.IsAsciiLetterOrDigit))
        {
            throw new UploadRejectedException($"Segment {Read} does not start with a segment identifier.");
        }

        return new Segment(parts, Read, Delimiters.Component);
    }
}
