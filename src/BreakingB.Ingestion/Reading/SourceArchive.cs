using System.IO.Compression;
using BreakingB.Ingestion.Sources;

namespace BreakingB.Ingestion.Reading;

/// <summary>
/// A downloaded ZIP file, read without trusting it: members are streamed, never extracted. A ZIP file inside it, as CMS
/// sometimes publishes, is read only when no member at the top matches the name asked for, one level deep, held in
/// memory up to a limit for all of them together; its members are named by the path of the ZIP file, a "!" and their
/// own path.
/// </summary>
public sealed class SourceArchive : IDisposable
{
    private const int MaximumMembers = 200;
    private const long MaximumMemberBytes = 512L * 1024 * 1024;
    private const long MaximumInnerBytes = 64L * 1024 * 1024;

    private readonly long _maximumMemberBytes;
    private readonly long _maximumInnerBytes;
    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = [];
    private readonly List<ZipArchive> _inner = [];
    private bool _innerRead;

    public SourceArchive(Stream stream, long maximumMemberBytes = MaximumMemberBytes, long maximumInnerBytes = MaximumInnerBytes)
    {
        _maximumMemberBytes = maximumMemberBytes;
        _maximumInnerBytes = maximumInnerBytes;
        try
        {
            _zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        }
        catch (InvalidDataException e)
        {
            stream.Dispose();
            throw new ContentException($"The archive is damaged: {e.Message}");
        }

        try
        {
            if (_zip.Entries.Count > MaximumMembers)
            {
                throw new ContentException("The archive has too many files.");
            }

            foreach (var entry in _zip.Entries)
            {
                _entries[entry.FullName] = entry;
            }
        }
        catch (InvalidDataException e)
        {
            _zip.Dispose();
            throw new ContentException($"The archive is damaged: {e.Message}");
        }
        catch (ContentException)
        {
            _zip.Dispose();
            throw;
        }
    }

    public bool Has(string pattern) => Matching(pattern).Count > 0;

    /// <summary>
    /// The one member whose name, without folders, matches the whole pattern. Copies of one file in two folders, with the
    /// same name, size and checksum, count as one, the first.
    /// </summary>
    public string Find(string pattern)
    {
        var found = Matching(pattern);
        return found.Count switch
        {
            0 => throw new ContentException($"The archive has no file named like {pattern}."),
            _ when found.DistinctBy(f => (f.Entry.Name, f.Entry.Length, f.Entry.Crc32)).Count() == 1 => found[0].Name,
            _ => throw new ContentException($"The archive has {found.Count} files named like {pattern}."),
        };
    }

    /// <summary>Opens a member. A damaged or oversized member throws <see cref="ContentException"/> while reading.</summary>
    public Stream Open(string member) => Open(member, _maximumMemberBytes);

    private LimitedStream Open(string member, long limit)
    {
        var entry = _entries.GetValueOrDefault(member) ?? throw new ContentException($"The archive has no {member}.");
        try
        {
            return new LimitedStream(entry.Open(), member, limit);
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
        foreach (var name in _entries.Keys)
        {
            using var member = Open(name);
            for (int read; total <= limit && (read = member.Read(buffer)) > 0;)
            {
                total += read;
            }
        }

        return total;
    }

    public void Dispose()
    {
        _inner.ForEach(z => z.Dispose());
        _zip.Dispose();
    }

    private List<(string Name, ZipArchiveEntry Entry)> Matching(string pattern)
    {
        var regex = SourceDefinition.Pattern(pattern);
        var found = Match();
        if (found.Count == 0 && !_innerRead)
        {
            ReadInner();
            found = Match();
        }

        return found;

        List<(string, ZipArchiveEntry)> Match() =>
            [.. _entries.Where(e => regex.Match(e.Value.Name) is { Success: true, Index: 0 } m && m.Length == e.Value.Name.Length).Select(e => (e.Key, e.Value))];
    }

    // Each ZIP file at the top, into memory, counted against one limit for all of them and the limit on members.
    private void ReadInner()
    {
        _innerRead = true;
        var left = _maximumInnerBytes;
        foreach (var entry in _zip.Entries.Where(e => e.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            var copy = new MemoryStream();
            try
            {
                using (var member = Open(entry.FullName, left))
                {
                    member.CopyTo(copy);
                }

                left -= copy.Length;
                copy.Position = 0;
                _inner.Add(new ZipArchive(copy, ZipArchiveMode.Read, leaveOpen: false));
            }
            catch (InvalidDataException e)
            {
                copy.Dispose();
                throw new ContentException($"{entry.FullName} is damaged: {e.Message}");
            }
            catch
            {
                copy.Dispose();
                throw;
            }

            var inner = _inner[^1];
            if (_entries.Count + inner.Entries.Count > MaximumMembers)
            {
                throw new ContentException("The archive has too many files.");
            }

            foreach (var nested in inner.Entries)
            {
                _entries[$"{entry.FullName}!{nested.FullName}"] = nested;
            }
        }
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
