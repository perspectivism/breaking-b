using System.Text;

namespace BreakingB.Bulk.Reading;

/// <summary>
/// Reads files sent one after another in one body, given the size of each, and says which file its characters come from: no
/// read crosses from one file into the next (RCN-01). The last file takes whatever follows it, whatever its size was said
/// to be.
/// </summary>
public sealed class FilesReader : TextReader
{
    private readonly Stream _bytes;
    private readonly IReadOnlyList<long> _sizes;
    private StreamReader _reader;

    public FilesReader(Stream bytes, IReadOnlyList<long> sizes)
    {
        (_bytes, _sizes) = (bytes, sizes);
        _reader = Open();
    }

    /// <summary>The file the last characters read came from, from 1.</summary>
    public int File { get; private set; } = 1;

    public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            var read = await _reader.ReadAsync(buffer, cancellationToken);
            if (read > 0 || File >= _sizes.Count)
            {
                return read;
            }

            File++;
            _reader.Dispose();
            _reader = Open();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _reader.Dispose();
        }

        base.Dispose(disposing);
    }

    private StreamReader Open() =>
        new(File < _sizes.Count ? new Part(_bytes, _sizes[File - 1]) : _bytes, new UTF8Encoding(false, false), detectEncodingFromByteOrderMarks: true, bufferSize: 16_384, leaveOpen: true);

    /// <summary>The next bytes of a stream, up to a size, read forward only.</summary>
    private sealed class Part(Stream inner, long left) : Stream
    {
        private long _left = left;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Uploads are read asynchronously.");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _left)], cancellationToken);
            _left -= read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
