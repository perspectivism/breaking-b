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
/// Reads interchanges one segment at a time, without an X12 library (EDI-06, ADR 0010). Every rule here cites
/// the public sources in docs/bulk-and-edi.md (EDI-04):
/// <list type="bullet">
/// <item>The delimiters are whatever the submitter set in fixed positions of the interchange header (S1 section 6.1).</item>
/// <item>The character after "ISA" separates elements; the header's last element is the component separator, and the
/// character after it ends every segment (S4, ISA segment notes).</item>
/// <item>Every header element has a fixed size, so every position is filled (S3, ISA01 to ISA16; S4); ISA11 is the
/// repetition separator (S1 Table 3).</item>
/// </list>
/// Line breaks are no part of the data unless one is itself a delimiter: after a segment's terminator, and anywhere in a file
/// that a program wrapped at a fixed width.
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

    private readonly bool _oneFile;

    private X12Segments(TextReader reader, UploadLimits limits, bool oneFile) => (_reader, _limits, _oneFile) = (reader, limits, oneFile);

    /// <summary>The delimiters of the interchange being read.</summary>
    public Delimiters Delimiters { get; private set; } = null!;

    /// <summary>The header of the interchange being read, already checked.</summary>
    public Segment Header { get; private set; } = null!;

    /// <summary>
    /// Which file the interchange being read starts in, from 1. One file can hold several interchanges, which only the
    /// files' sizes tell (<see cref="FilesReader"/>); without them each interchange counts as a file, unless the reader was
    /// opened on one file.
    /// </summary>
    public int File { get; private set; }

    /// <summary>Segments read so far, every interchange's and its header included.</summary>
    public long Read { get; private set; }

    /// <summary>The segments read before the file being read, so a segment's place is told within its own file.</summary>
    private long _start;

    /// <summary>Reads and checks the interchange header, which sets the delimiters for the rest.</summary>
    /// <param name="oneFile">Whether what is read is one file, whose segments are counted through all its interchanges.</param>
    public static async Task<X12Segments> OpenAsync(TextReader reader, UploadLimits limits, CancellationToken cancellationToken, bool oneFile = false)
    {
        var segments = new X12Segments(reader, limits, oneFile);
        // Blank lines before the header, as some programs and editors leave, are no part of the interchange.
        while (await segments.FillAsync(cancellationToken) && char.IsWhiteSpace(segments._buffer[segments._bufferAt]))
        {
            segments._bufferAt++;
        }

        await segments.HeaderAsync(cancellationToken);
        return segments;
    }

    /// <summary>
    /// After an interchange's trailer: opens the interchange that follows, with its own delimiters, or returns false at the
    /// end of the file. Line breaks, spaces and byte order marks between two interchanges, as where files were joined, are
    /// passed over; anything else is refused.
    /// </summary>
    public async Task<bool> NextInterchangeAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            if (!await FillAsync(cancellationToken))
            {
                return false;
            }

            if (char.IsWhiteSpace(_buffer[_bufferAt]) || _buffer[_bufferAt] == '\uFEFF')
            {
                _bufferAt++;
                continue;
            }

            if (_buffer[_bufferAt] != 'I')
            {
                // At the start of another file, that file is the one at fault.
                Enter(_reader is FilesReader files ? files.File : File);
                throw new UploadRejectedException($"Segment {Read - _start + 1} follows the interchange trailer (IEA), where only another interchange (ISA) may.");
            }

            await HeaderAsync(cancellationToken);
            return true;
        }
    }

    private void Enter(int file)
    {
        if (file != File)
        {
            (File, _start) = (file, Read);
        }
    }

    private async Task HeaderAsync(CancellationToken cancellationToken)
    {
        await FillAsync(cancellationToken);
        Enter(_reader is FilesReader files ? files.File : _oneFile ? 1 : File + 1);
        var header = new char[HeaderLength + 1];
        var read = 0;
        var wrapped = false;
        while (read < header.Length && await FillAsync(cancellationToken))
        {
            // A line break inside the header, whose elements have none, is where the file was wrapped; the last character
            // can be the terminator of a file that is not.
            var c = _buffer[_bufferAt++];
            if (c is '\r' or '\n' && (read < HeaderLength || wrapped))
            {
                wrapped = true;
                continue;
            }

            header[read++] = c;
        }

        var text = new string(header, 0, read);
        if (!text.StartsWith("ISA", StringComparison.Ordinal) || read < header.Length)
        {
            throw new UploadRejectedException("The file does not start with a whole interchange header (ISA), so it is not an EDI claim or payment file, or it is cut off.");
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

        Delimiters = new Delimiters(element, repetition, component, terminator);
        CountSegment();
        Header = new Segment(parts, Read - _start, component);
    }

    /// <summary>Whether a character waits in the buffer, reading more when it is used up; false at the end of the file.</summary>
    private async Task<bool> FillAsync(CancellationToken cancellationToken)
    {
        if (_bufferAt == _bufferLength)
        {
            _bufferLength = await _reader.ReadAsync(_buffer.AsMemory(), cancellationToken);
            _bufferAt = 0;
        }

        return _bufferLength > 0;
    }

    private void CountSegment()
    {
        if (++Read > _limits.MostSegments)
        {
            throw new UploadRejectedException(File > 1 ? $"The files together have more than {_limits.MostSegments} segments." : $"The file has more than {_limits.MostSegments} segments.") { Together = File > 1 };
        }
    }

    /// <summary>The next segment, or null at the end of the file.</summary>
    public async Task<Segment?> NextAsync(CancellationToken cancellationToken)
    {
        _segment.Clear();
        var breaks = new[] { Delimiters.Element, Delimiters.Repetition, Delimiters.Component, Delimiters.Segment }.Any(d => d is '\r' or '\n');
        while (true)
        {
            if (!await FillAsync(cancellationToken))
            {
                if (_segment.ToString().Trim().Length > 0)
                {
                    throw new UploadRejectedException($"The file is cut off in the middle of segment {Read - _start + 1}. Export or download it again, then add the whole file.");
                }

                return null;
            }

            var c = _buffer[_bufferAt++];
            if (c == Delimiters.Segment)
            {
                return Finish();
            }

            if (c is '\r' or '\n' && (!breaks || _segment.Length == 0))
            {
                continue;
            }

            _segment.Append(c);
            if (_segment.Length > _limits.MostSegmentCharacters)
            {
                throw new UploadRejectedException($"Segment {Read - _start + 1} is longer than {_limits.MostSegmentCharacters} characters.");
            }
        }
    }

    private Segment Finish()
    {
        CountSegment();

        // A terminator of a line feed may follow a carriage return that belongs to it.
        var text = Delimiters.Segment == '\n' && _segment.Length > 0 && _segment[^1] == '\r' ? _segment.ToString(0, _segment.Length - 1) : _segment.ToString();
        var parts = text.Split(Delimiters.Element);
        if (parts[0].Length is < 2 or > 3 || !parts[0].All(char.IsAsciiLetterOrDigit))
        {
            throw new UploadRejectedException($"Segment {Read - _start} does not start with a segment identifier.");
        }

        return new Segment(parts, Read - _start, Delimiters.Component);
    }
}
