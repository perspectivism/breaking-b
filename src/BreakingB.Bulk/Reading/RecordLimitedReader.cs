namespace BreakingB.Bulk.Reading;

/// <summary>
/// Refuses a CSV record longer than the limit while it streams, so no record is ever held whole however many fields
/// it has (BULK-03, SEC-04). A record ends at a line break outside double quotes, as in RFC 4180; a doubled quote
/// inside a quoted field turns quoting off and on again, which leaves the count right.
/// </summary>
public sealed class RecordLimitedReader(TextReader inner, int most) : TextReader
{
    private int _length;
    private bool _quoted;
    private int _records = 1;

    public override int Peek() => inner.Peek();

    public override int Read()
    {
        var c = inner.Read();
        if (c >= 0)
        {
            Count([(char)c]);
        }

        return c;
    }

    public override int Read(char[] buffer, int index, int count) => Read(buffer.AsSpan(index, count));

    public override int Read(Span<char> buffer)
    {
        var read = inner.Read(buffer);
        Count(buffer[..read]);
        return read;
    }

    public override Task<int> ReadAsync(char[] buffer, int index, int count) => ReadAsync(buffer.AsMemory(index, count)).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken);
        Count(buffer.Span[..read]);
        return read;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    private void Count(ReadOnlySpan<char> chars)
    {
        foreach (var c in chars)
        {
            if (c == '"')
            {
                _quoted = !_quoted;
            }
            else if (c == '\n' && !_quoted)
            {
                _length = 0;
                _records++;
                continue;
            }

            if (++_length > most)
            {
                throw new UploadRejectedException($"Row {_records} is longer than {most:N0} characters.");
            }
        }
    }
}
