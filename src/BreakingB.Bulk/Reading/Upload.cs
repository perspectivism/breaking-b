using BreakingB.Pricing.Contract;

namespace BreakingB.Bulk.Reading;

/// <summary>The approved pricing inputs of one service line (ADR 0009). Nothing else from an upload is kept.</summary>
public sealed record LineFields
{
    public string Code { get; init; } = string.Empty;

    /// <summary>In the order the file gives them (MOD-03).</summary>
    public IReadOnlyList<string> Modifiers { get; init; } = [];

    /// <summary>Units as written, a decimal; null when the file has none.</summary>
    public string? Units { get; init; }

    public DateOnly? DateOfService { get; init; }

    /// <summary>The ZIP code that prices the line, five or nine digits.</summary>
    public string? Zip { get; init; }

    /// <summary>A two-letter state, when the line is priced by state.</summary>
    public string? State { get; init; }

    /// <summary>The charge as written, a decimal; null when the file has none (CHG-02).</summary>
    public string? Charge { get; init; }

    /// <summary>The rental month, a pricing choice entered in review (ADR 0009); never read from a file.</summary>
    public int? RentalMonth { get; init; }

    /// <summary>How many patients shared the trip, a pricing choice entered in review (ADR 0009); never read from a file.</summary>
    public int? Patients { get; init; }

    /// <summary>The place of service code, as the file gives it; shown, not used by R1 pricing.</summary>
    public string? PlaceOfService { get; init; }
}

/// <summary>Why a line waits for review before pricing (EDI-07): its reason code and plain text, never a value from the file.</summary>
/// <param name="Input">The pricing input the line still needs, such as rentalMonth or patients, when that is the reason.</param>
public sealed record LineFlag(string Reason, string Text, string? Input = null);

/// <summary>A service line as read, before any check against the catalogs.</summary>
public sealed record ReadLine(int Number, LineFields Fields, LineFlag? Flag = null);

/// <summary>Something read from an upload, in file order: a usable claim, or one skipped with its position.</summary>
public abstract record ReadItem(int Claim, string Position);

/// <summary>
/// A claim with its lines. The control number only matches results to claims and is treated as PHI (BULK-05).
/// </summary>
/// <param name="ResidenceState">For 837P: the subscriber's state, which is the patient's (S1 Table 6, S2 section 6).</param>
/// <param name="Professional">Read from an 837P, whose ZIP code is where the service was performed (EDI-12).</param>
public sealed record ReadClaim(int Claim, string Position, string? ControlNumber, IReadOnlyList<ReadLine> Lines, string? ResidenceState = null, bool Professional = false)
    : ReadItem(Claim, Position);

/// <summary>A claim that cannot be used: its position and why, with no value from it (BULK-02, EDI-07).</summary>
public sealed record SkippedClaim(int Claim, string Position, string Reason) : ReadItem(Claim, Position);

/// <summary>The whole file is refused (EDI-07 level 1). The message names the problem, never a value from the file.</summary>
public sealed class UploadRejectedException(string message) : Exception(message);

/// <summary>
/// Limits on what one upload may hold (BULK-03, EDI-10, SEC-04), applied while it streams. The bytes and claims are
/// design values; the segment limits are set from streaming large synthetic files, so a file within them is never
/// refused for its segments (UploadLimitTests, docs/bulk-and-edi.md).
/// </summary>
public sealed record UploadLimits
{
    public static UploadLimits Standard { get; } = new();

    public long MostBytes { get; init; } = 100_000_000;

    public int MostClaims { get; init; } = 50_000;

    /// <summary>The most lines priced together, as in any pricing request (MCP-01).</summary>
    public int MostLinesPerClaim { get; init; } = PriceRequestBody.MostLines;

    /// <summary>The longest segment or CSV record, in characters.</summary>
    public int MostSegmentCharacters { get; init; } = 4_096;

    /// <summary>Enough for a file of the most bytes whose segments average 10 characters; claim lines average more.</summary>
    public long MostSegments { get; init; } = 10_000_000;
}

/// <summary>Counts the bytes read and refuses a stream that grows past the limit, so nothing larger is ever read.</summary>
public sealed class LimitedStream(Stream inner, long most) : Stream
{
    public long BytesRead { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => BytesRead; set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Count(await inner.ReadAsync(buffer, cancellationToken));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int Count(int read)
    {
        BytesRead += read;
        return BytesRead > most ? throw new UploadRejectedException($"The file is larger than {most / 1_000_000} MB.") : read;
    }
}
