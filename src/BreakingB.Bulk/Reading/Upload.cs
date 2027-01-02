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

    /// <summary>
    /// For an 837P line, whether SV103 says the units are anesthesia minutes (EDI-12); null for any other file, which does
    /// not say. An edit keeps it.
    /// </summary>
    public bool? CountsMinutes { get; init; }

    public DateOnly? DateOfService { get; init; }

    /// <summary>
    /// For an 837P line, the days its dates cover, 1 for one date: Medicare's unit limits are for each of them (ENG-10); null
    /// for any other file. An edit keeps it.
    /// </summary>
    public int? Days { get; init; }

    /// <summary>The ZIP code that prices the line, five or nine digits.</summary>
    public string? Zip { get; init; }

    /// <summary>A two-letter state, when the line is priced by state.</summary>
    public string? State { get; init; }

    /// <summary>The charge as written, a decimal; null when the file has none (CHG-02).</summary>
    public string? Charge { get; init; }

    /// <summary>The rental month, a pricing choice entered in review (ADR 0009); never read from a file.</summary>
    public int? RentalMonth { get; init; }

    /// <summary>The rule that says how many months of rent Medicare pays for the line's code; null when it is not rented by the month.</summary>
    [System.ComponentModel.Description("The rule that says how many months of rent Medicare pays for the line's code; null when it is not rented by the month. Set by Breaking B and ignored when sent.")]
    public string? RentalRule { get; init; }

    /// <summary>How many patients shared the trip, a pricing choice entered in review (ADR 0009); never read from a file.</summary>
    public int? Patients { get; init; }

    /// <summary>The place of service code: the line's, else the claim's (S12 item 24B, S13); decides where a home service is priced.</summary>
    public string? PlaceOfService { get; init; }

    /// <summary>
    /// outpatientHospital for a line of an 837I outpatient claim, type of bill 13x, or criticalAccessHospital for one of
    /// type of bill 85x (EDI-02); null otherwise, as no other file gives a setting.
    /// </summary>
    public string? Setting { get; init; }

    /// <summary>
    /// True for a critical access hospital's own service, by its revenue code (EDI-02): Medicare pays its cost, so no line
    /// of the claim depends on it and it has no price. False for one the equipment fee schedule pays for all the same,
    /// or whose code or modifier review must correct first; null for any other line. Read from the file; an edit keeps whose service it is.
    /// </summary>
    public bool? PaidAtCost { get; init; }

    /// <summary>
    /// For an 837P line: the provider type CMS's taxonomy crosswalk gives the rendering provider's taxonomy on the line's
    /// date (EDI-01), as the API names it; null when the file names none or the crosswalk gives no one type. An edit keeps it.
    /// </summary>
    public string? ProviderType { get; init; }

    /// <summary>
    /// For an 837P line: true when the file names the rendering provider's taxonomy and it gave no provider type, so the line
    /// is priced as a physician's and a payment check says so (RCN-02). The taxonomy itself is not kept. An edit keeps it.
    /// </summary>
    public bool? ProviderTypeUnread { get; init; }

    /// <summary>
    /// For an 837 line: true when the claim names Medicare as a later payer (SBR01 S or T, S1 Table 14), so its estimate, which
    /// is for Medicare paying first, says so. An edit keeps it.
    /// </summary>
    public bool? MedicareSecondary { get; init; }

    /// <summary>
    /// The hospital's CMS Certification Number (PS-06): for an 837I line, the one CMS's outpatient Provider Specific File
    /// lists for the billing provider's NPI, which review can change (EDI-02); null when none or several match. An edit
    /// replaces it like every other field, so one that leaves it out clears it.
    /// </summary>
    public string? Ccn { get; init; }
}

/// <summary>Why a line waits for review before pricing (EDI-07): its reason code and plain text, never a value from the file.</summary>
/// <param name="Input">The pricing input the line still needs, such as rentalMonth or patients, when that is the reason; unitBasis when the line counts minutes and its code is not paid by them, or the reverse.</param>
/// <param name="Rule">The rule that asks for the rental month, when that is the input: it says how many months Medicare pays for.</param>
public sealed record LineFlag(string Reason, string Text, string? Input = null, string? Rule = null);

/// <summary>A service line as read, before any check against the catalogs.</summary>
/// <param name="Places">For 837P: the line's own service facility and pickup ZIP codes, which take precedence over the claim's.</param>
public sealed record ReadLine(int Number, LineFields Fields, LineFlag? Flag = null, LinePlaces? Places = null)
{
    /// <summary>
    /// For 837P: the rendering provider's taxonomy code, the line's own or else the claim's, read as the provider type when
    /// the file is taken in (EDI-01) and never kept.
    /// </summary>
    public string? Taxonomy { get; init; }
}

/// <summary>
/// Where an 837P claim's lines can be priced (ADR 0027): kept for the claim, so a line whose code changes in review is
/// located again for its new payment system. Nothing else from the addresses is kept (ADR 0009).
/// </summary>
/// <param name="PatientState">The subscriber's state, which is the patient's (S1 Table 6, S2 section 6).</param>
/// <param name="PatientZip">The subscriber's ZIP code, five or nine digits, which prices equipment (S6).</param>
/// <param name="ServiceZip">The claim's service facility ZIP code, or the billing provider's when the claim has none.</param>
/// <param name="ServiceAtBilling">Whether <paramref name="ServiceZip"/> is the billing provider's, for want of a service facility address.</param>
/// <param name="PickupZip">The claim's ambulance pickup ZIP code (S11).</param>
public sealed record ClaimPlaces(string? PatientState, string? PatientZip, string? ServiceZip, bool ServiceAtBilling, string? PickupZip)
{
    /// <summary>Where a line can be priced: its own service facility and pickup ZIP codes, else the claim's (S8, S11).</summary>
    public ClaimPlaces For(LinePlaces? line) => this with
    {
        ServiceZip = line?.ServiceZip ?? ServiceZip,
        ServiceAtBilling = line?.ServiceZip is null && ServiceAtBilling,
        PickupZip = line?.PickupZip ?? PickupZip,
    };
}

/// <summary>A line's own service facility (2420C) and ambulance pickup (2420G) ZIP codes, when it has them (S11).</summary>
public sealed record LinePlaces(string? ServiceZip, string? PickupZip);

/// <summary>Something read from an upload, in file order: a usable claim, or one skipped with its position.</summary>
public abstract record ReadItem(int Claim, string Position)
{
    /// <summary>Which of the files added together it is in, from 1 (RCN-01).</summary>
    public int File { get; init; } = 1;
}

/// <summary>
/// A claim with its lines. The control number only matches results to claims and is treated as PHI (BULK-05).
/// </summary>
/// <param name="Places">For 837P: where its lines can be priced (ADR 0027); null for a CSV, whose ZIP code column prices the line.</param>
/// <param name="Parties">For 837P: who the claim is for and from, to link claims while the file is read (EDI-14).</param>
public sealed record ReadClaim(int Claim, string Position, string? ControlNumber, IReadOnlyList<ReadLine> Lines, ClaimPlaces? Places = null, ClaimParties? Parties = null)
    : ReadItem(Claim, Position)
{
    /// <summary>Whether it is an 837I outpatient claim (EDI-02), type of bill 13x, whose lines take the hospital's CCN, or 85x.</summary>
    public bool Institutional { get; init; }

    /// <summary>Shows no value from the claim: its control number and parties are PHI (BULK-05).</summary>
    public override string ToString() => $"{nameof(ReadClaim)} {{ Claim = {Claim}, Position = {Position}, Lines = {Lines.Count} }}";
}

/// <summary>
/// An 837P claim's patient and billing provider, held in memory only while the file is read, to link claims (EDI-14).
/// Never stored or logged (BULK-05): only per-job numbers are kept, and <see cref="ToString"/> shows no value.
/// </summary>
/// <param name="Patient">The subscriber's Medicare Beneficiary Identifier, who for Medicare is the patient (S1 Tables 6 and 16).</param>
/// <param name="BirthDate">The subscriber's birth date, as CCYYMMDD (S1 Table 17).</param>
/// <param name="Provider">The billing provider's National Provider Identifier (S13 item 33A; S2 Figure 3).</param>
public sealed record ClaimParties(string? Patient, string? BirthDate, string? Provider)
{
    public override string ToString() => nameof(ClaimParties);
}

/// <summary>
/// A claim that cannot be used: its position and why (BULK-02, EDI-07), and for an 837 claim its control number, kept
/// only to match remittances (RCN-02, ADR 0009). No other value from it is kept.
/// </summary>
public sealed record SkippedClaim(int Claim, string Position, string Reason) : ReadItem(Claim, Position)
{
    /// <summary>Whether it comes from a group of 837I claims, whatever its type of bill (EDI-02).</summary>
    public bool Institutional { get; init; }

    /// <summary>Whether another insurer pays it, so that nothing in it needs a correction.</summary>
    public bool OtherInsurer { get; init; }

    /// <summary>An 837 claim's control number, cut to 38 characters as a priced claim's is; null for a CSV claim.</summary>
    public string? ControlNumber { get; init; }

    /// <summary>Shows no value from the claim: its control number is PHI (BULK-05). The reason names none.</summary>
    public override string ToString() => $"{nameof(SkippedClaim)} {{ Claim = {Claim}, Position = {Position}, Reason = {Reason} }}";
}

/// <summary>The whole file is refused (EDI-07 level 1). The message names the problem, never a value from the file.</summary>
public sealed class UploadRejectedException(string message) : Exception(message)
{
    /// <summary>Whether everything sent together is too much, so no single file of several is the one to name.</summary>
    public bool Together { get; init; }
}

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
        return BytesRead > most ? throw new UploadRejectedException($"The file is larger than {most / 1_000_000} MB.") { Together = true } : read;
    }
}
