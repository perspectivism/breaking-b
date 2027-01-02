using System.Security.Cryptography;
using System.Text;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Pricing;
using BreakingB.Bulk.Reading;
using BreakingB.Engine;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Npgsql;

namespace BreakingB.Bulk.Jobs;

/// <summary>What the caller chose when uploading (BULK-01, ENG-12).</summary>
/// <param name="FileSizes">The size in bytes of each file the body holds, in order, when the caller said (RCN-01).</param>
public sealed record UploadOptions(bool PriceAll, bool Provisional, IReadOnlyList<long>? FileSizes = null, string? QpStatus = null);

/// <summary>
/// How an upload ended: its job's state (review, queued or rejected), superseded when its job was dropped, or deleted
/// when the job was deleted while its file was read.
/// </summary>
public sealed record IntakeResult(Guid Job, string State);

/// <summary>How attaching an 835 ended (RCN-01): attached, repeated (the same file was already attached), rejected, notOpen or full.</summary>
public sealed record AttachResult(string Outcome, int? File = null, string? Rejection = null);

/// <summary>
/// Reads an upload into a job while it streams (BULK-01, BULK-05): the raw bytes pass through memory once, only the
/// approved fields are kept, and a keyed digest of the bytes lets a retry be told from other inputs (API-03).
/// </summary>
public sealed class Intake(NpgsqlDataSource database, PricingService pricing, Snapshots snapshots, TimeProvider clock)
{
    /// <summary>Lines written to the database at a time.</summary>
    private const int Batch = 1_000;

    /// <summary>How many skipped claims a refused file's message names.</summary>
    private const int ShownSkips = 5;

    public static byte[] NewUploadKey() => RandomNumberGenerator.GetBytes(32);

    /// <summary>The digest a retry's bytes must match: HMAC-SHA256 with the job's own random key.</summary>
    public static async Task<byte[]> DigestAsync(Stream body, byte[] key, long most, CancellationToken cancellationToken)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        var buffer = new byte[81_920];
        var limited = new LimitedStream(body, most);
        while (await limited.ReadAsync(buffer, cancellationToken) is var read and > 0)
        {
            hmac.AppendData(buffer, 0, read);
        }

        return hmac.GetHashAndReset();
    }

    /// <summary>
    /// Creates the job and reads the upload into it. A file that cannot be read is rejected and nothing from it kept;
    /// an upload that stops part way leaves no job (BULK-01).
    /// </summary>
    /// <param name="heartbeat">Called now and then while bytes arrive, to keep an idempotency reservation alive.</param>
    /// <param name="record">
    /// Called with the job in the transaction that makes it reviewable or queued, to record the result with it (API-03),
    /// so both are kept or neither. When it returns false, the job is dropped and the result is superseded.
    /// </param>
    public async Task<IntakeResult> ReadAsync(
        Stream body, string owner, UploadOptions options, bool levelOneServed, TimeSpan retention,
        Func<Task>? heartbeat, Func<NpgsqlConnection, NpgsqlTransaction, Guid, Task<bool>>? record, UploadLimits limits, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var key = NewUploadKey();
        Guid job;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            job = await JobStore.CreateAsync(connection, owner, "csv", options.Provisional, options.QpStatus, key, now, now + retention);
        }

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        var hashed = new HashingStream(new LimitedStream(body, limits.MostBytes), hmac, heartbeat, clock);
        try
        {
            var (read, suggested) = await ReadIntoAsync(job, hashed, options, levelOneServed, limits, cancellationToken);

            // The user confirms a CCN suggested from the billing provider's NPI (EDI-02), so such a job waits in review.
            var queue = options.PriceAll && !suggested;

            // Bytes after the last record count toward the digest, so a retry must match all of them.
            await hashed.DrainAsync(cancellationToken);
            await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
            await using var transaction = await connection.BeginTransactionAsync(CancellationToken.None);
            if (record is not null && !await record(connection, transaction, job))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                await JobStore.AbandonAsync(connection, job);
                return new IntakeResult(job, "superseded");
            }

            // A job deleted meanwhile is not recorded under the key either.
            if (!await JobStore.FinishReadingAsync(
                connection, transaction, job, hmac.GetHashAndReset(), read, queue, snapshots.Current?.Bundle, clock.GetUtcNow()))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return new IntakeResult(job, "deleted");
            }

            await transaction.CommitAsync(CancellationToken.None);
            return new IntakeResult(job, queue ? "queued" : "review");
        }
        catch (UploadRejectedException e)
        {
            await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
            await JobStore.RejectAsync(connection, job, e.Message);
            return new IntakeResult(job, "rejected");
        }
        catch
        {
            // The upload stopped, or reading failed: no job is left half made.
            await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
            await JobStore.AbandonAsync(connection, job);
            throw;
        }
    }

    /// <summary>
    /// Reads an 835 file into the owner's 837 job while it streams (RCN-01, RCN-04): only the fields reconciliation
    /// uses are kept, and the job's reconciliation is queued. A file that cannot be read keeps nothing.
    /// </summary>
    public async Task<AttachResult> AttachAsync(Stream body, Guid job, string owner, UploadLimits limits, CancellationToken cancellationToken)
    {
        int? file;
        byte[] key;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            if (await JobStore.UploadDigestAsync(connection, job, owner) is not var (uploadKey, _))
            {
                return new AttachResult("notOpen");
            }

            key = uploadKey;
            file = await ReconciliationStore.StartFileAsync(connection, job, owner, clock.GetUtcNow());
        }

        if (file is not { } number || number == 0)
        {
            return new AttachResult(file is null ? "notOpen" : "full");
        }

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        var hashed = new HashingStream(new LimitedStream(body, limits.MostBytes), hmac, null, clock);
        try
        {
            using var reader = new StreamReader(hashed, new UTF8Encoding(false, false), detectEncodingFromByteOrderMarks: true, bufferSize: 16_384, leaveOpen: true);
            var batch = new List<RemittanceItem>();
            var payments = new List<RemittancePayment>();
            var firstSkips = new List<RemittanceSkipped>();
            int read = 0, skipped = 0;
            await foreach (var item in RemittanceAdvice.ReadAsync(reader, limits, cancellationToken))
            {
                switch (item)
                {
                    case RemittancePayment payment:
                        payments.Add(payment);
                        continue;
                    case RemittanceSkipped skip:
                        skipped++;
                        if (firstSkips.Count < ShownSkips)
                        {
                            firstSkips.Add(skip);
                        }

                        break;
                }

                read++;
                batch.Add(item);
                if (batch.Count >= Batch)
                {
                    await FlushAsync();
                }
            }

            await FlushAsync();
            if (read == 0)
            {
                throw new UploadRejectedException("The file holds no remittance claims.");
            }

            if (skipped == read)
            {
                throw new UploadRejectedException("No remittance claim could be used: " + string.Join("; ", firstSkips.Select(s => $"{s.Position}: {s.Reason}")));
            }

            await hashed.DrainAsync(cancellationToken);
            await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
            var outcome = await ReconciliationStore.FinishFileAsync(connection, job, number, hmac.GetHashAndReset(), payments, read, skipped, clock.GetUtcNow());
            return new AttachResult(outcome, outcome == "attached" ? number : null);

            async Task FlushAsync()
            {
                if (batch.Count == 0)
                {
                    return;
                }

                await using var connection = await database.OpenConnectionAsync(cancellationToken);
                await ReconciliationStore.AddClaimsAsync(connection, job, number, batch, cancellationToken);
                batch.Clear();
            }
        }
        catch (UploadRejectedException e)
        {
            await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
            await ReconciliationStore.AbandonFileAsync(connection, job, number);
            return new AttachResult("rejected", Rejection: e.Message);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            // Delete reconciliation, or Delete job, while the file was read: its row, and so its claims, are gone.
            return new AttachResult("notOpen");
        }
        catch
        {
            await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
            await ReconciliationStore.AbandonFileAsync(connection, job, number);
            throw;
        }
    }

    private async Task<(ReadCounts Read, bool Suggested)> ReadIntoAsync(
        Guid job, Stream bytes, UploadOptions options, bool levelOneServed, UploadLimits limits, CancellationToken cancellationToken)
    {
        var (format, all) = await FormatAsync(bytes, cancellationToken);
        using TextReader reader = format != "csv" && options.FileSizes is { Count: > 0 } sizes
            ? new FilesReader(all, sizes)
            : new StreamReader(all, new UTF8Encoding(false, false), detectEncodingFromByteOrderMarks: true, bufferSize: 16_384, leaveOpen: true);
        if (format != "csv")
        {
            await using var connection = await database.OpenConnectionAsync(cancellationToken);
            await JobStore.SetFormatAsync(connection, job, format);
        }

        var items = format == "837p" ? ProfessionalClaims.ReadAsync(reader, limits, cancellationToken) : CsvClaims.ReadAsync(reader, limits, cancellationToken);
        var inputs = new List<InputRow>();
        var places = new List<ClaimRow>();
        var linker = new ClaimLinker();
        var skips = new List<SkippedToStore>();
        var firstSkips = new List<SkippedToStore>();
        int claims = 0, lines = 0, skipped = 0, others = 0, flagged = 0;
        var suggested = false;
        var starts = new List<int>();
        await foreach (var item in items)
        {
            claims++;
            while (starts.Count < item.File - 1)
            {
                starts.Add(item.Claim);
            }

            switch (item)
            {
                case SkippedClaim skip:
                    if (skip.Institutional)
                    {
                        await InstitutionalAsync();
                    }

                    if (skip.OtherInsurer)
                    {
                        others++;
                    }
                    else
                    {
                        skipped++;
                    }

                    skips.Add(new SkippedToStore(skip.Claim, skip.Position, skip.Reason, skip.ControlNumber, skip.OtherInsurer));
                    if (firstSkips.Count < ShownSkips)
                    {
                        firstSkips.Add(skips[^1]);
                    }

                    break;
                case ReadClaim read:
                    var claim = read.Institutional ? await HospitalAsync(read) : Practitioners(read);
                    var checkedLines = await JobLines.CheckAsync(pricing, claim.Lines, claim.Places, levelOneServed, earlier: options.Provisional);
                    flagged += checkedLines.Any(l => l.Flag is not null) ? 1 : 0;
                    lines += claim.Lines.Count;
                    inputs.AddRange(claim.Lines.Select((l, i) => new InputRow(claim.Claim, l.Number, claim.ControlNumber, checkedLines[i].Fields, null, checkedLines[i].Flag, l.Places, l.Flag)));
                    if (claim.Places is { } at)
                    {
                        var (patient, provider) = linker.Number(claim.Parties);
                        places.Add(new ClaimRow(claim.Claim, at, patient, provider));
                    }

                    break;
            }

            if (inputs.Count >= Batch || skips.Count >= Batch)
            {
                await FlushAsync();
            }
        }

        await FlushAsync();
        if (format is "837p" or "837i")
        {
            await using var connection = await database.OpenConnectionAsync(cancellationToken);
            await JobStore.SettleLinksAsync(connection, job, linker.Uncertain, claims - skipped - others > 1);
            if (starts.Count > 0)
            {
                await JobStore.SetFilesAsync(connection, job, starts);
            }
        }

        if (claims == skipped + others)
        {
            // A refused job keeps nothing from the file, so the first positions and reasons go in the message (BULK-02).
            throw new UploadRejectedException(claims == 0 ? "The file holds no claims."
                : $"No claim in the file can be used. {string.Join(" ", firstSkips.Select(s => s.Reason.StartsWith(s.Position, StringComparison.OrdinalIgnoreCase) ? s.Reason : $"At {s.Position}: {s.Reason}"))}"
                    + (claims > firstSkips.Count ? $" {claims - firstSkips.Count:N0} more claims are skipped." : string.Empty));
        }

        return (new ReadCounts(claims, lines, skipped, others, flagged), suggested);

        // An 837I outpatient claim (EDI-02): the job's format says so from its first claim, and each line takes the CCN
        // the outpatient Provider Specific File lists for the billing provider's NPI on the line's date, which review
        // can change. The NPI itself is never kept (BULK-05).
        async Task<ReadClaim> HospitalAsync(ReadClaim claim)
        {
            await InstitutionalAsync();

            // Only the OPPS prices by the hospital; a critical access hospital's clinicians are paid by location.
            if (claim.Lines.All(l => l.Fields.Setting != OppsSystem.Setting))
            {
                return claim;
            }

            // One hospital bills the claim, which the OPPS prices as a whole: its lines take the one CCN every date of
            // the claim matches, or none, so review gives one (EDI-02).
            var npi = claim.Parties?.Provider;
            var found = claim.Lines.Select(l => npi is not null && l.Fields.DateOfService is { } day && snapshots.Current is { } data ? HospitalService.CcnOf(data, npi, day) : null).Distinct().ToList();
            var ccn = found is [{ } only] ? only : null;
            suggested |= ccn is not null;
            return claim with { Lines = [.. claim.Lines.Select(l => l with { Fields = l.Fields with { Ccn = ccn } })] };
        }

        // An 837P line's rendering provider, by the taxonomy the file gives, as the provider type CMS's crosswalk lists for
        // it on the line's date (EDI-01). The taxonomy itself is not kept.
        ReadClaim Practitioners(ReadClaim claim) => claim with
        {
            Lines = [.. claim.Lines.Select(l => l.Taxonomy is not { } taxonomy ? l
                : l.Fields.DateOfService is { } day && snapshots.Current is { } data && TaxonomyService.TypeOf(data, taxonomy, day) is { } type
                    ? l with { Fields = l.Fields with { ProviderType = PhysicianSystem.ProviderName(type) } }
                    : l with { Fields = l.Fields with { ProviderTypeUnread = true } })],
        };

        // A file of 837I claims is an 837I job, even when every claim in it is skipped, such as an inpatient one (EDI-02).
        async Task InstitutionalAsync()
        {
            if (format != "837i")
            {
                format = "837i";
                await using var connection = await database.OpenConnectionAsync(cancellationToken);
                await JobStore.SetFormatAsync(connection, job, format);
            }
        }

        async Task FlushAsync()
        {
            await using var connection = await database.OpenConnectionAsync(cancellationToken);
            if (inputs.Count > 0)
            {
                await JobStore.AddInputsAsync(connection, job, inputs, cancellationToken);
                inputs.Clear();
            }

            if (places.Count > 0)
            {
                await JobStore.AddClaimsAsync(connection, job, places);
                places.Clear();
            }

            if (skips.Count > 0)
            {
                await JobStore.AddSkippedAsync(connection, job, skips);
                skips.Clear();
            }
        }
    }

    /// <summary>
    /// Reads the first bytes to tell the format: an 837 starts with its interchange header (ISA), after any byte order
    /// mark and blank lines; any other text is read as CSV. A workbook, a PDF, a picture or a web page is refused as what it is. The bytes
    /// read stay in front of the rest.
    /// </summary>
    private static async Task<(string Format, Stream Bytes)> FormatAsync(Stream bytes, CancellationToken cancellationToken)
    {
        // Enough for the interchange header's name after a mark, and more where it is there already: a slow upload is not
        // waited for.
        var start = new byte[512];
        var read = await bytes.ReadAtLeastAsync(start, 6, throwOnEndOfStream: false, cancellationToken);
        while (read < start.Length && Text(start.AsSpan(0, read)).TrimStart(Blank).Length < 3)
        {
            var more = await bytes.ReadAsync(start.AsMemory(read), cancellationToken);
            if (more == 0)
            {
                break;
            }

            read += more;
        }

        if (read == 0)
        {
            throw new UploadRejectedException("The file is empty.");
        }

        var text = Text(start.AsSpan(0, read));
        if (NotClaims(text) is { } what)
        {
            throw new UploadRejectedException(what);
        }

        return (text.TrimStart(Blank).StartsWith("ISA"u8) ? "837p" : "csv", new PrefixStream(start[..read], bytes));
    }

    private static ReadOnlySpan<byte> Blank => " \t\r\n"u8;

    // The first bytes without a byte order mark.
    private static ReadOnlySpan<byte> Text(ReadOnlySpan<byte> start) => start.StartsWith("\uFEFF"u8) ? start[3..] : start;

    /// <summary>What a file that is no text of claims is, and what to add in its place; null for one that can be read.</summary>
    private static string? NotClaims(ReadOnlySpan<byte> start) =>
        start.StartsWith("PK\u0003\u0004"u8) || start.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0]) ? "This is an Excel workbook or a ZIP file, not a CSV file. In Excel, save it as CSV UTF-8 (comma delimited), then add that file."
        : start.StartsWith("%PDF"u8) ? "This is a PDF, which Breaking B can't read claims from. Export the claims as a CSV or 837 file."
        : start.TrimStart(Blank) is [(byte)'<', ..] ? "This is a web page or an XML file, not claims. Export the claims as a CSV or 837 file."
        // Text has no zero bytes, but for UTF-16, which starts with a mark of its own.
        : start.Contains((byte)0) && start is not [0xFF, 0xFE, ..] and not [0xFE, 0xFF, ..] ? "This is not a text file, so it holds no claims Breaking B can read. Add a CSV or 837 file."
        : null;

    /// <summary>A few bytes already read, then the rest of the stream.</summary>
    private sealed class PrefixStream(byte[] prefix, Stream rest) : Stream
    {
        private int _at;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Uploads are read asynchronously.");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_at < prefix.Length)
            {
                var n = Math.Min(buffer.Length, prefix.Length - _at);
                prefix.AsSpan(_at, n).CopyTo(buffer.Span);
                _at += n;
                return n;
            }

            return await rest.ReadAsync(buffer, cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Feeds every byte read to the digest, and calls the heartbeat at most once a minute.</summary>
    private sealed class HashingStream(Stream inner, IncrementalHash hash, Func<Task>? heartbeat, TimeProvider clock) : Stream
    {
        private DateTimeOffset _beat = clock.GetUtcNow();

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Uploads are read asynchronously.");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            hash.AppendData(buffer.Span[..read]);
            if (heartbeat is not null && clock.GetUtcNow() - _beat > TimeSpan.FromMinutes(1))
            {
                _beat = clock.GetUtcNow();
                await heartbeat();
            }

            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public async Task DrainAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[81_920];
            while (await ReadAsync(buffer, cancellationToken) > 0)
            {
            }
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
