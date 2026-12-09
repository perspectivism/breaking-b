using System.IO.Compression;
using BreakingB.Ingestion.Sources;

namespace BreakingB.Ingestion.Reading;

/// <summary>A downloaded ZIP file, read without trusting it: members are streamed, never extracted.</summary>
public sealed class SourceArchive : IDisposable
{
    private const int MaximumMembers = 200;
    private const long MaximumMemberBytes = 512L * 1024 * 1024;

    private readonly long _maximumMemberBytes;
    private readonly ZipArchive _zip;

    public SourceArchive(Stream stream, long maximumMemberBytes = MaximumMemberBytes)
    {
        _maximumMemberBytes = maximumMemberBytes;
        try
        {
            _zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            if (_zip.Entries.Count > MaximumMembers)
            {
                throw new ContentException("The archive has too many files.");
            }
        }
        catch (InvalidDataException e)
        {
            throw new ContentException($"The archive is damaged: {e.Message}");
        }
    }

    public bool Has(string pattern) => Matching(pattern).Count > 0;

    /// <summary>The one member whose name, without folders, matches the whole pattern.</summary>
    public string Find(string pattern)
    {
        var found = Matching(pattern);
        return found.Count switch
        {
            1 => found[0].FullName,
            0 => throw new ContentException($"The archive has no file named like {pattern}."),
            _ => throw new ContentException($"The archive has {found.Count} files named like {pattern}."),
        };
    }

    /// <summary>Opens a member. A damaged or oversized member throws <see cref="ContentException"/> while reading.</summary>
    public Stream Open(string member)
    {
        var entry = _zip.GetEntry(member) ?? throw new ContentException($"The archive has no {member}.");
        try
        {
            return new LimitedStream(entry.Open(), member, _maximumMemberBytes);
        }
        catch (InvalidDataException e)
        {
            throw new ContentException($"{member} is damaged: {e.Message}");
        }
    }

    /// <summary>The size of all members together, expanded; counted no further than just past the limit.</summary>
    public long ExpandedSize(long limit)
    {
        var buffer = new byte[81920];
        var total = 0L;
        foreach (var entry in _zip.Entries)
        {
            using var member = Open(entry.FullName);
            for (int read; total <= limit && (read = member.Read(buffer)) > 0;)
            {
                total += read;
            }
        }

        return total;
    }

    public void Dispose() => _zip.Dispose();

    private List<ZipArchiveEntry> Matching(string pattern)
    {
        var regex = SourceDefinition.Pattern(pattern);
        return [.. _zip.Entries.Where(e => regex.Match(e.Name) is { Success: true, Index: 0 } m && m.Length == e.Name.Length)];
    }

    // The declared size can lie, so the bytes are counted as they come out.
    private sealed class LimitedStream(Stream inner, string member, long limit) : Stream
    {
        private long _read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            try
            {
                var read = inner.Read(buffer, offset, count);
                _read += read;
                return _read <= limit ? read : throw new ContentException($"{member} is too large.");
            }
            catch (InvalidDataException e)
            {
                throw new ContentException($"{member} is damaged: {e.Message}");
            }
        }

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
