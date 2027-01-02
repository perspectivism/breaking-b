using System.Text.Json;
using BreakingB.Bulk.Pricing;
using BreakingB.Bulk.Reading;
using BreakingB.Engine;
using BreakingB.Pricing.Contract;
using Dapper;
using Npgsql;
using NpgsqlTypes;

namespace BreakingB.Bulk.Data;

/// <summary>A job as its owner and Admins see it. Never holds a value from the upload.</summary>
public sealed record JobRow(
    Guid Id,
    string Owner,
    string Format,
    string State,
    bool Provisional,
    string? QpStatus,
    bool? DependsOnQpStatus,
    long? BundleId,
    DateTime CreatedAt,
    DateTime? QueuedAt,
    DateTime? StartedAt,
    DateTime? FinishedAt,
    DateTime ExpiresAt,
    int Attempts,
    string? Rejection,
    string? Failure,
    int ClaimsRead,
    int LinesRead,
    int ClaimsSkipped,
    int ClaimsOtherInsurer,
    int ClaimsFlagged,
    int LinesDone,
    int Remittances);

/// <summary>A worker's hold on a job (BULK-10): its writes count only while the lease number is current and unexpired.</summary>
/// <param name="QpStatus">qp or notQp, when the job says it for all its claims (ADJ-10).</param>
public sealed record Lease(Guid Job, int Number, long? BundleId, bool Provisional, string? QpStatus, DateTime Expires)
{
    /// <summary>Whether a line that earlier rates leave out says why (ENG-12), also where no estimate is made with them.</summary>
    public bool SaysWhyLeftOut { get; init; } = Provisional;
}

/// <summary>An 837P claim's places (ADR 0027) and the per-job numbers of its patient and billing provider (EDI-14).</summary>
public sealed record ClaimRow(int Claim, ClaimPlaces Places, int? Patient, int? Provider);

/// <summary>A stored line: its position, inputs, any original values, why it waits for review, and its own 837P addresses' ZIP codes.</summary>
/// <param name="Restriction">Why the line cannot be priced as it was read; kept through every edit.</param>
public sealed record InputRow(int Claim, int Line, string? ControlNumber, LineFields Fields, LineFields? Original, LineFlag? Flag, LinePlaces? Places = null, LineFlag? Restriction = null);

/// <summary>What became of a review: everything was saved when the job was in review, no line was missing and no claim was split.</summary>
/// <param name="InReview">Whether the job was still in review.</param>
/// <param name="Missing">The claim without one of the lines edited; null when every line was found.</param>
/// <param name="Split">The claim whose lines would name two hospitals; null when none would (EDI-02).</param>
public sealed record ReviewOutcome(bool InReview, int? Missing, int? Split = null);

/// <summary>What a line priced to, ready to store.</summary>
/// <param name="Traces">The steps of its estimates, kept apart from <paramref name="Result"/>, which has none.</param>
public sealed record ResultRow(
    int Claim, int Line, string Status, bool Flagged, string? Reason, string? PaymentSystem, string? ChargeReview, string DateBasis, DateOnly? ReferenceDate, decimal? Allowed, string Result,
    string? Geography = null, bool DependsOnQpStatus = false, string? Traces = null);

/// <summary>What was read from a file: its claims, each in one of skipped, another insurer's and the rest, its lines, and the claims flagged.</summary>
public sealed record ReadCounts(int Claims, int Lines, int Skipped, int OtherInsurer, int Flagged);

/// <summary>A claim skipped while reading, by position and reason, as the owner sees it: never with its control number.</summary>
/// <param name="OtherInsurer">Whether another insurer pays it, so nothing in it needs a correction.</param>
public sealed record SkippedRow(int Claim, string Position, string Reason, bool OtherInsurer);

/// <summary>
/// A skipped claim as stored: also an 837 claim's control number, kept only to match remittances (RCN-02, ADR 0009). A
/// separate type from <see cref="SkippedRow"/>, so the number never reaches the skipped-claims list, its CSV or the API.
/// </summary>
public sealed record SkippedToStore(int Claim, string Position, string Reason, string? ControlNumber, bool OtherInsurer);

/// <summary>
/// Every query on the job schema. Time comes from the caller, so lease expiry is tested with a fake clock. Every
/// owner-facing read and change names the owner, so one identity never reaches another's job (BULK-06, BULK-09).
/// </summary>
public static class JobStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const string Columns = """
        id AS Id, owner AS Owner, format AS Format, state AS State, provisional AS Provisional, qp_status AS QpStatus,
        depends_on_qp_status AS DependsOnQpStatus, bundle_id AS BundleId,
        created_at AS CreatedAt, queued_at AS QueuedAt, started_at AS StartedAt, finished_at AS FinishedAt, expires_at AS ExpiresAt,
        attempts AS Attempts, rejection AS Rejection, failure AS Failure, claims_read AS ClaimsRead, lines_read AS LinesRead,
        claims_skipped AS ClaimsSkipped, claims_other_insurer AS ClaimsOtherInsurer, claims_flagged AS ClaimsFlagged, lines_done AS LinesDone,
        (SELECT count(*)::int FROM job.remittance_file f WHERE f.job_id = job.job.id AND f.digest IS NOT NULL) AS Remittances
        """;

    public static async Task<Guid> CreateAsync(
        NpgsqlConnection connection, string owner, string format, bool provisional, string? qpStatus, byte[] uploadKey, DateTimeOffset now, DateTimeOffset expires) =>
        await connection.QuerySingleAsync<Guid>(
            """
            INSERT INTO job.job (owner, format, state, provisional, qp_status, upload_key, created_at, expires_at)
            VALUES (@owner, @format, 'validating', @provisional, @qpStatus, @uploadKey, @now, @expires) RETURNING id
            """,
            new { owner, format, provisional, qpStatus, uploadKey, now, expires });

    /// <summary>Adds lines read, many at once.</summary>
    public static async Task AddInputsAsync(NpgsqlConnection connection, Guid job, IReadOnlyList<InputRow> rows, CancellationToken cancellationToken)
    {
        await using var copy = await connection.BeginBinaryImportAsync(
            "COPY job.job_input (job_id, claim, line, control_number, fields, flag, service_zip, pickup_zip, restriction) FROM STDIN (FORMAT BINARY)", cancellationToken);
        foreach (var row in rows)
        {
            await copy.StartRowAsync(cancellationToken);
            await copy.WriteAsync(job, NpgsqlDbType.Uuid, cancellationToken);
            await copy.WriteAsync(row.Claim, NpgsqlDbType.Integer, cancellationToken);
            await copy.WriteAsync(row.Line, NpgsqlDbType.Integer, cancellationToken);
            await (row.ControlNumber is null ? copy.WriteNullAsync(cancellationToken) : copy.WriteAsync(row.ControlNumber, NpgsqlDbType.Text, cancellationToken));
            await copy.WriteAsync(JsonSerializer.Serialize(row.Fields, Json), NpgsqlDbType.Jsonb, cancellationToken);
            await (row.Flag is null ? copy.WriteNullAsync(cancellationToken) : copy.WriteAsync(JsonSerializer.Serialize(row.Flag, Json), NpgsqlDbType.Jsonb, cancellationToken));
            await (row.Places?.ServiceZip is { } service ? copy.WriteAsync(service, NpgsqlDbType.Text, cancellationToken) : copy.WriteNullAsync(cancellationToken));
            await (row.Places?.PickupZip is { } pickup ? copy.WriteAsync(pickup, NpgsqlDbType.Text, cancellationToken) : copy.WriteNullAsync(cancellationToken));
            await (row.Restriction is null ? copy.WriteNullAsync(cancellationToken) : copy.WriteAsync(JsonSerializer.Serialize(row.Restriction, Json), NpgsqlDbType.Jsonb, cancellationToken));
        }

        await copy.CompleteAsync(cancellationToken);
    }

    /// <summary>
    /// Adds where 837P claims' lines can be priced (ADR 0027), and the per-job numbers of their patient and billing
    /// provider (EDI-14), many at once.
    /// </summary>
    public static async Task AddClaimsAsync(NpgsqlConnection connection, Guid job, IReadOnlyList<ClaimRow> claims) =>
        await connection.ExecuteAsync(
            """
            INSERT INTO job.job_claim (job_id, claim, patient_state, patient_zip, service_zip, service_at_billing, pickup_zip, patient, provider)
            SELECT @job, c.* FROM unnest(@numbers, @states, @patientZips, @serviceZips, @atBilling, @pickupZips, @patients, @providers) AS c
            """,
            new
            {
                job,
                numbers = claims.Select(c => c.Claim).ToArray(),
                states = claims.Select(c => c.Places.PatientState).ToArray(),
                patientZips = claims.Select(c => c.Places.PatientZip).ToArray(),
                serviceZips = claims.Select(c => c.Places.ServiceZip).ToArray(),
                atBilling = claims.Select(c => c.Places.ServiceAtBilling).ToArray(),
                pickupZips = claims.Select(c => c.Places.PickupZip).ToArray(),
                patients = claims.Select(c => c.Patient).ToArray(),
                providers = claims.Select(c => c.Provider).ToArray(),
            });

    /// <summary>
    /// Once the file is read (EDI-14): claims whose patient number turned out uncertain lose it, and when the file has
    /// more than one claim, every claim without a patient or provider number is marked as not linked, to be reported.
    /// </summary>
    public static async Task SettleLinksAsync(NpgsqlConnection connection, Guid job, IReadOnlyCollection<int> uncertain, bool severalClaims) =>
        await connection.ExecuteAsync(
            """
            UPDATE job.job_claim SET patient = NULL, unlinked = true WHERE job_id = @job AND patient = ANY(@uncertain);
            UPDATE job.job_claim SET unlinked = true WHERE job_id = @job AND @severalClaims AND (patient IS NULL OR provider IS NULL);
            """,
            new { job, uncertain = uncertain.ToArray(), severalClaims });

    /// <summary>
    /// The lines of earlier claims for a page's patients. OFFSET 0 keeps each part apart, so that it is looked up by all it is
    /// given: joined, the planner takes a job missing from the statistics for one row, and read all of it for each claim.
    /// </summary>
    public const string LinksSql = """
        SELECT c.claim, i.claim, i.line, i.fields::text, i.flag::text
        FROM job.job_claim c
        CROSS JOIN LATERAL (
          SELECT o.claim FROM job.job_claim o WHERE o.job_id = c.job_id AND o.patient = c.patient AND o.provider = c.provider AND o.claim < c.claim OFFSET 0) o
        CROSS JOIN LATERAL (SELECT i.* FROM job.job_input i WHERE i.job_id = c.job_id AND i.claim = o.claim OFFSET 0) i
        WHERE c.job_id = @job AND c.claim > @afterClaim AND c.claim <= @lastClaim
        ORDER BY c.claim, i.claim, i.line
        """;

    /// <summary>
    /// For each claim after <paramref name="afterClaim"/> up to <paramref name="lastClaim"/>, the lines of earlier claims
    /// with the same patient and billing provider numbers, and whether it could not be linked (EDI-14). Lines as they
    /// stand, edits included; lines counting minutes, kept out of pricing, or without a date of service are left out.
    /// </summary>
    public static async Task<IReadOnlyDictionary<int, ClaimLinks>> LinksAsync(NpgsqlConnection connection, Guid job, int afterClaim, int lastClaim)
    {
        var claims = (await connection.QueryAsync<(int Claim, bool Unlinked)>(
            "SELECT claim, unlinked FROM job.job_claim WHERE job_id = @job AND claim > @afterClaim AND claim <= @lastClaim",
            new { job, afterClaim, lastClaim })).ToList();
        if (claims.Count == 0)
        {
            return new Dictionary<int, ClaimLinks>();
        }

        var lines = (await connection.QueryAsync<(int Current, int Claim, int Line, string Fields, string? Flag)>(
            LinksSql,
            new { job, afterClaim, lastClaim }))
            .Select(r => (r.Current, r.Claim, r.Line, Fields: JsonSerializer.Deserialize<LineFields>(r.Fields, Json)!, Flag: r.Flag is null ? null : JsonSerializer.Deserialize<LineFlag>(r.Flag, Json)))
            .Where(r => r.Fields.DateOfService is not null && r.Fields.CountsMinutes != true && r.Fields.PaidAtCost != true && !JobLines.KeepsOut(r.Flag))
            .ToLookup(r => r.Current);
        return claims.ToDictionary(c => c.Claim, c => new ClaimLinks(
            [.. lines[c.Claim].Select(l => new LinkedLine(l.Claim, l.Line, l.Fields.Code, l.Fields.DateOfService!.Value, Units(l.Fields.Units)) { Days = l.Fields.Days ?? 1, Modifiers = l.Fields.Modifiers })],
            c.Unlinked));

        // As reported; a line that gives none counts one unit, as pricing does.
        static decimal Units(string? units) =>
            decimal.TryParse(units, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var count) ? count : 1;
    }

    /// <summary>
    /// Where an 837P claim's lines can be priced, with each line's stored inputs, its inputs as read, and its own ZIP codes,
    /// for review; null for a claim with no places kept, such as a CSV's.
    /// </summary>
    public static async Task<(ClaimPlaces Claim, IReadOnlyDictionary<int, (LineFields Fields, LineFields Read, LinePlaces? Places, LineFlag? Restriction)> Lines)?> PlacesAsync(NpgsqlConnection connection, Guid job, int claim)
    {
        var found = (await connection.QueryAsync<(string? PatientState, string? PatientZip, string? ServiceZip, bool ServiceAtBilling, string? PickupZip)>(
            "SELECT patient_state, patient_zip, service_zip, service_at_billing, pickup_zip FROM job.job_claim WHERE job_id = @job AND claim = @claim",
            new { job, claim })).ToList();
        if (found.Count == 0)
        {
            return null;
        }

        var lines = await connection.QueryAsync<(int Line, string Fields, string Read, string? ServiceZip, string? PickupZip, string? Restriction)>(
            "SELECT line, fields::text, coalesce(original_fields, fields)::text, service_zip, pickup_zip, restriction::text FROM job.job_input WHERE job_id = @job AND claim = @claim",
            new { job, claim });
        var at = found[0];
        return (
            new ClaimPlaces(at.PatientState, at.PatientZip, at.ServiceZip, at.ServiceAtBilling, at.PickupZip),
            lines.ToDictionary(
                l => l.Line,
                l => (
                    JsonSerializer.Deserialize<LineFields>(l.Fields, Json)!,
                    JsonSerializer.Deserialize<LineFields>(l.Read, Json)!,
                    l.ServiceZip is null && l.PickupZip is null ? null : new LinePlaces(l.ServiceZip, l.PickupZip),
                    l.Restriction is null ? null : JsonSerializer.Deserialize<LineFlag>(l.Restriction, Json))));
    }

    public static async Task AddSkippedAsync(NpgsqlConnection connection, Guid job, IReadOnlyList<SkippedToStore> rows) =>
        await connection.ExecuteAsync(
            """
            INSERT INTO job.job_skipped (job_id, claim, position, reason, control_number, other_insurer)
            SELECT @job, s.* FROM unnest(@numbers, @positions, @reasons, @controlNumbers, @others) AS s
            """,
            new
            {
                job,
                numbers = rows.Select(r => r.Claim).ToArray(),
                positions = rows.Select(r => r.Position).ToArray(),
                reasons = rows.Select(r => r.Reason).ToArray(),
                controlNumbers = rows.Select(r => r.ControlNumber).ToArray(),
                others = rows.Select(r => r.OtherInsurer).ToArray(),
            });

    public static async Task SetFormatAsync(NpgsqlConnection connection, Guid job, string format) =>
        await connection.ExecuteAsync("UPDATE job.job SET format = @format WHERE id = @job", new { format, job });

    /// <summary>Keeps where each claim file after the first begins, for a job of several (RCN-01).</summary>
    public static async Task SetFilesAsync(NpgsqlConnection connection, Guid job, IReadOnlyList<int> starts) =>
        await connection.ExecuteAsync("UPDATE job.job SET claim_files = @starts WHERE id = @job", new { starts = starts.ToArray(), job });

    /// <summary>
    /// The file was read: the job waits for review, or is queued at once with the data then in use pinned. False when
    /// the job is no longer being read, as when it was deleted meanwhile.
    /// </summary>
    public static async Task<bool> FinishReadingAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid job, byte[] digest, ReadCounts read, bool queue, long? bundle, DateTimeOffset now) =>
        await connection.ExecuteAsync(
            """
            UPDATE job.job SET upload_digest = @digest, claims_read = @Claims, lines_read = @Lines, claims_skipped = @Skipped,
              claims_other_insurer = @OtherInsurer, claims_flagged = @Flagged, state = CASE WHEN @queue THEN 'queued' ELSE 'review' END,
              bundle_id = CASE WHEN @queue THEN @bundle END, queued_at = CASE WHEN @queue THEN @now END
            WHERE id = @job AND state = 'validating' AND expires_at > @now
            """,
            new { job, digest, read.Claims, read.Lines, read.Skipped, read.OtherInsurer, read.Flagged, queue, bundle, now },
            transaction) == 1;

    /// <summary>
    /// The file was refused: nothing read from it stays (BULK-01), including the batches saved before the refusal: lines,
    /// skipped claims, and claims with their patient, service and pickup ZIP codes.
    /// </summary>
    public static async Task RejectAsync(NpgsqlConnection connection, Guid job, string rejection)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var table in (string[])["job_input", "job_claim", "job_skipped"])
        {
            await connection.ExecuteAsync($"DELETE FROM job.{table} WHERE job_id = @job", new { job }, transaction, commandTimeout: 0);
        }

        await connection.ExecuteAsync("UPDATE job.job SET state = 'rejected', rejection = @rejection WHERE id = @job", new { job, rejection }, transaction);
        await transaction.CommitAsync();
    }

    /// <summary>Removes a job that was still being read when its upload stopped (BULK-01).</summary>
    public static async Task AbandonAsync(NpgsqlConnection connection, Guid job) =>
        await connection.ExecuteAsync("DELETE FROM job.job WHERE id = @job AND state = 'validating'", new { job }, commandTimeout: 0);

    public static async Task<JobRow?> FindAsync(NpgsqlConnection connection, Guid id, string owner, DateTimeOffset now) =>
        await connection.QuerySingleOrDefaultAsync<JobRow>(
            $"SELECT {Columns} FROM job.job WHERE id = @id AND owner = @owner AND expires_at > @now", new { id, owner, now });

    /// <summary>The upload's keyed digest and its key, to tell a retry from other inputs (API-03).</summary>
    public static async Task<(byte[] Key, byte[]? Digest)?> UploadDigestAsync(NpgsqlConnection connection, Guid id, string owner) =>
        await connection.QuerySingleOrDefaultAsync<(byte[], byte[]?)?>(
            "SELECT upload_key, upload_digest FROM job.job WHERE id = @id AND owner = @owner", new { id, owner });

    public static async Task<IReadOnlyList<JobRow>> ListAsync(NpgsqlConnection connection, string owner, DateTimeOffset now) =>
        [.. await connection.QueryAsync<JobRow>(
            $"SELECT {Columns} FROM job.job WHERE owner = @owner AND expires_at > @now ORDER BY created_at DESC LIMIT 100", new { owner, now })];

    /// <summary>Job health for Admins (BULK-09): state, timing, counts and failure reasons, never inputs or results.</summary>
    public static async Task<IReadOnlyList<JobRow>> HealthAsync(NpgsqlConnection connection, DateTimeOffset now) =>
        [.. await connection.QueryAsync<JobRow>(
            $"SELECT {Columns} FROM job.job WHERE expires_at > @now ORDER BY created_at DESC LIMIT 200", new { now })];

    /// <summary>Jobs waiting and running, for the Status page (ADM-06).</summary>
    public static async Task<(int Queued, int Running)> CountsAsync(NpgsqlConnection connection, DateTimeOffset now) =>
        await connection.QuerySingleAsync<(int, int)>(
            "SELECT count(*) FILTER (WHERE state = 'queued')::int, count(*) FILTER (WHERE state = 'running')::int FROM job.job WHERE expires_at > @now",
            new { now });

    /// <summary>
    /// Deletes the job for its owner (BULK-05): it ends now, so nothing shows it or writes to it again, and
    /// <see cref="DeleteExpiredAsync"/> removes what is kept for it. Removing a large job takes longer than a request may.
    /// </summary>
    public static async Task<bool> DeleteAsync(NpgsqlConnection connection, Guid id, string owner, DateTimeOffset now) =>
        await connection.ExecuteAsync("UPDATE job.job SET expires_at = @now WHERE id = @id AND owner = @owner AND expires_at > @now", new { id, owner, now }) == 1;

    /// <summary>What is kept for a job, each table before the one it refers to.</summary>
    private static readonly string[] Kept =
        ["job_result", "job_tally", "job_input", "job_claim", "job_skipped", "reconciliation_line", "reconciliation", "remittance_claim", "remittance_file"];

    /// <summary>How many rows of a job one transaction deletes (design value), so that none of them is long.</summary>
    public const int DeletedTogether = 5_000;

    /// <summary>
    /// Deletes an expired job (ADM-09), one its owner deleted (BULK-05), or an upload still being read after
    /// <paramref name="staleBefore"/>, which an instance stopped while reading leaves behind (BULK-01): a part at a time, the
    /// job itself last. False when none is left, or another instance is deleting the last of them.
    /// </summary>
    public static async Task<bool> DeleteExpiredAsync(NpgsqlConnection connection, DateTimeOffset now, DateTimeOffset staleBefore, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            var job = await connection.QuerySingleOrDefaultAsync<Guid?>(
                """
                SELECT id FROM job.job WHERE expires_at <= @now OR (state = 'validating' AND created_at <= @staleBefore)
                ORDER BY expires_at LIMIT 1 FOR UPDATE SKIP LOCKED
                """,
                new { now, staleBefore },
                transaction);
            if (job is null)
            {
                return false;
            }

            var left = DeletedTogether;
            foreach (var table in Kept)
            {
                left -= await connection.ExecuteAsync(
                    $"DELETE FROM job.{table} WHERE ctid = ANY (ARRAY(SELECT ctid FROM job.{table} WHERE job_id = @job LIMIT @left))", new { job, left }, transaction, commandTimeout: 0);
                if (left == 0)
                {
                    break;
                }
            }

            if (left > 0)
            {
                await connection.ExecuteAsync("DELETE FROM job.job WHERE id = @job", new { job }, transaction, commandTimeout: 0);
            }

            await transaction.CommitAsync(cancellationToken);
            if (left > 0)
            {
                return true;
            }
        }
    }

    /// <summary>Deletes every job, with its lines and results: a restored database may hold jobs their owners deleted.</summary>
    public static async Task<int> DeleteAllAsync(NpgsqlConnection connection) => await connection.ExecuteAsync("DELETE FROM job.job", commandTimeout: 0);

    /// <summary>
    /// Deletes, as <see cref="DeleteAsync"/> does, every job with a Level I code or modifier in a line, as read or as edited, or in an attached 835's service
    /// line, as adjudicated or as submitted (CPT-06): its results may quote CPT content. A remittance line's code is a
    /// HCPCS code only with qualifier HC; a HIPPS code can start with a digit too. The shapes are
    /// <see cref="BreakingB.Engine.CodeShape"/>'s.
    /// </summary>
    public static async Task<int> DeleteLevelOneAsync(NpgsqlConnection connection, DateTimeOffset now) =>
        await connection.ExecuteAsync(
            """
            UPDATE job.job SET expires_at = @now WHERE expires_at > @now AND id IN (
              SELECT i.job_id FROM job.job_input i, LATERAL (VALUES (i.fields), (i.original_fields)) AS f(line)
              WHERE f.line IS NOT NULL AND (f.line->>'code' ~ '^[0-9].{4}$'
                OR EXISTS (SELECT FROM jsonb_array_elements_text(f.line->'modifiers') m WHERE m ~ '^[0-9].$'))
              UNION
              SELECT c.job_id FROM job.remittance_claim c, jsonb_array_elements(c.fields->'lines') l,
                LATERAL (VALUES (l->>'qualifier', l->>'code', l->'modifiers'),
                  (coalesce(l->>'originalQualifier', l->>'qualifier'), l->>'originalCode', l->'originalModifiers')) AS s(qualifier, code, modifiers)
              WHERE c.fields IS NOT NULL AND ((s.qualifier = 'HC' AND s.code ~ '^[0-9].{4}$')
                OR EXISTS (SELECT FROM jsonb_array_elements_text(CASE WHEN jsonb_typeof(s.modifiers) = 'array' THEN s.modifiers ELSE '[]' END) m WHERE m ~ '^[0-9].$')))
            """,
            new { now },
            commandTimeout: 0);

    /// <summary>
    /// A page of claims' lines. The page's first and last claim bound what it reads by the primary key. A file just uploaded is
    /// missing from the table's statistics, so the planner takes it for one row, and a page found with IN read all of the
    /// job's lines, each time.
    /// </summary>
    public static string InputsSql(bool flaggedOnly) =>
        $"""
        SELECT claim, line, control_number, fields::text, original_fields::text, flag::text, restriction::text
        FROM (
          SELECT *, count(flag) OVER (PARTITION BY claim) AS flags FROM job.job_input
          WHERE job_id = @job AND claim > @afterClaim AND claim <= (
            SELECT max(claim) FROM (
              SELECT DISTINCT claim FROM job.job_input WHERE job_id = @job AND claim > @afterClaim {(flaggedOnly ? "AND flag IS NOT NULL" : string.Empty)}
              ORDER BY claim LIMIT @claims) page)) i
        {(flaggedOnly ? "WHERE flags > 0" : string.Empty)}
        ORDER BY claim, line
        """;

    /// <summary>Lines in claim order, a page at a time, after a claim; for review and for pricing.</summary>
    public static async Task<IReadOnlyList<InputRow>> InputsAsync(NpgsqlConnection connection, Guid job, int afterClaim, int claims, bool flaggedOnly = false) =>
        [.. (await connection.QueryAsync<(int Claim, int Line, string? ControlNumber, string Fields, string? Original, string? Flag, string? Restriction)>(
            InputsSql(flaggedOnly),
            new { job, afterClaim, claims })).Select(Input)];

    /// <summary>The lines of every claim with one of these control numbers, those with one number together and each claim's in order.</summary>
    public static async IAsyncEnumerable<InputRow> InputsWithAsync(NpgsqlConnection connection, Guid job, IReadOnlyCollection<string> controlNumbers)
    {
        await foreach (var row in connection.QueryUnbufferedAsync<(int Claim, int Line, string? ControlNumber, string Fields, string? Original, string? Flag, string? Restriction)>(
            """
            SELECT claim, line, control_number, fields::text, original_fields::text, flag::text, restriction::text FROM job.job_input
            WHERE job_id = @job AND control_number = ANY(@controlNumbers) ORDER BY control_number, claim, line
            """,
            new { job, controlNumbers = controlNumbers.ToArray() }))
        {
            yield return Input(row);
        }
    }

    /// <summary>Claims that could not be used, a page at a time in file order (BULK-02).</summary>
    /// <param name="otherInsurer">Only those another insurer pays, or only the others; null for both.</param>
    public static async Task<IReadOnlyList<SkippedRow>> SkippedAsync(NpgsqlConnection connection, Guid job, int afterClaim, int count, bool? otherInsurer = null) =>
        [.. await connection.QueryAsync<SkippedRow>(
            """
            SELECT claim AS Claim, position AS Position, reason AS Reason, other_insurer AS OtherInsurer FROM job.job_skipped
            WHERE job_id = @job AND claim > @afterClaim AND (@otherInsurer::boolean IS NULL OR other_insurer = @otherInsurer) ORDER BY claim LIMIT @count
            """,
            new { job, afterClaim, count, otherInsurer })];

    /// <summary>
    /// Saves review edits to claims' lines and, when asked, queues the job (BULK-01, EXP-09, ING-19): all of it or none.
    /// The place of service stays as read. A line keeps the values first read while its values differ from them, so a line
    /// sent back unchanged is not marked edited; the line's flag is replaced. Queueing freezes the inputs and pins the
    /// data then in use. Only while the job is in review.
    /// </summary>
    /// <param name="queue">Whether to queue the job, with <paramref name="bundle"/>, the data then in use.</param>
    public static async Task<ReviewOutcome> ReviewAsync(
        NpgsqlConnection connection, Guid job, string owner, IReadOnlyList<(int Claim, int Line, LineFields Fields, LineFlag? Flag)> lines, bool queue, long? bundle, DateTimeOffset now)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        var inReview = await connection.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT FROM job.job WHERE id = @job AND owner = @owner AND state = 'review' AND expires_at > @now FOR UPDATE)",
            new { job, owner, now },
            transaction);
        if (!inReview)
        {
            return new(false, null);
        }

        foreach (var (claim, line, fields, flag) in lines)
        {
            var updated = await connection.ExecuteAsync(
                """
                WITH edit AS (
                    SELECT job_id, claim, line, @fields::jsonb || jsonb_build_object('placeOfService', fields -> 'placeOfService', 'providerType', fields -> 'providerType') AS fields
                    FROM job.job_input WHERE job_id = @job AND claim = @claim AND line = @line)
                UPDATE job.job_input i
                SET original_fields = CASE WHEN edit.fields = coalesce(i.original_fields, i.fields) THEN NULL ELSE coalesce(i.original_fields, i.fields) END,
                    fields = edit.fields, flag = @flag::jsonb
                FROM edit WHERE i.job_id = edit.job_id AND i.claim = edit.claim AND i.line = edit.line
                """,
                new { job, claim, line, fields = JsonSerializer.Serialize(fields, Json), flag = flag is null ? null : JsonSerializer.Serialize(flag, Json) },
                transaction);
            if (updated != 1)
            {
                return new(true, claim);
            }
        }

        if (lines.Count > 0)
        {
            // One hospital bills an 837I claim, which the OPPS prices as a whole. An edit may send only some lines of it, so
            // the lines as they now stand are compared, with the job's row locked against another edit.
            var split = await connection.ExecuteScalarAsync<int?>(
                """
                SELECT claim FROM job.job_input WHERE job_id = @job AND claim = ANY(@claims)
                GROUP BY claim HAVING bool_or(fields ->> 'setting' IS NOT NULL) AND count(DISTINCT coalesce(upper(btrim(fields ->> 'ccn')), '')) > 1
                ORDER BY claim LIMIT 1
                """,
                new { job, claims = lines.Select(l => l.Claim).Distinct().ToArray() },
                transaction);
            if (split is not null)
            {
                return new(true, null, split);
            }

            await connection.ExecuteAsync(
                """
                UPDATE job.job SET claims_flagged = (SELECT count(DISTINCT claim) FROM job.job_input WHERE job_id = @job AND flag IS NOT NULL)
                WHERE id = @job
                """,
                new { job },
                transaction);
        }

        if (queue)
        {
            await connection.ExecuteAsync(
                "UPDATE job.job SET state = 'queued', bundle_id = @bundle, queued_at = @now WHERE id = @job", new { job, bundle, now }, transaction);
        }

        await transaction.CommitAsync();
        return new(true, null);
    }

    /// <summary>
    /// Says for all the job's claims whether their clinicians are qualifying APM participants, or that it is not known (ADJ-10).
    /// A job already priced is priced again with the data it was priced with, and its payment reconciliation follows. False
    /// while it is being read or priced, and for a job that will not be priced.
    /// </summary>
    public static async Task<bool> AnswerAsync(NpgsqlConnection connection, Guid job, string owner, string? qpStatus, DateTimeOffset now)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        var found = await connection.QuerySingleOrDefaultAsync<(string? State, string? QpStatus)>(
            "SELECT state, qp_status FROM job.job WHERE id = @job AND owner = @owner AND expires_at > @now FOR UPDATE", new { job, owner, now }, transaction);
        if (found.State is not ("review" or "queued" or "complete"))
        {
            return false;
        }

        if (found.QpStatus == qpStatus)
        {
            return true;
        }

        await connection.ExecuteAsync("UPDATE job.job SET qp_status = @qpStatus WHERE id = @job", new { job, qpStatus }, transaction);
        if (found.State == "complete")
        {
            await connection.ExecuteAsync("DELETE FROM job.job_tally WHERE job_id = @job; DELETE FROM job.job_result WHERE job_id = @job", new { job }, transaction, commandTimeout: 0);
            await connection.ExecuteAsync(
                "UPDATE job.job SET state = 'queued', queued_at = @now, started_at = NULL, finished_at = NULL, attempts = 0, lines_done = 0, depends_on_qp_status = NULL WHERE id = @job",
                new { job, now },
                transaction);
            await ReconciliationStore.FollowAsync(connection, transaction, job, now);
        }

        await transaction.CommitAsync();
        return true;
    }

    /// <summary>
    /// Takes the oldest job that waits, or whose lease expired with attempts left, with a new lease (BULK-10). A job
    /// whose lease expired on its last attempt fails with a reason Admins see, and so does a payment reconciliation
    /// waiting for it (RCN-01), which would otherwise wait for pricing that never comes.
    /// </summary>
    public static async Task<Lease?> TakeAsync(NpgsqlConnection connection, DateTimeOffset now, TimeSpan length, int attempts)
    {
        await connection.ExecuteAsync(
            """
            WITH failed AS (
              UPDATE job.job SET state = 'failed', finished_at = @now, lease_expires = NULL,
                failure = 'Pricing stopped before the job finished, ' || attempts || ' times. Upload the file again.'
              WHERE state = 'running' AND lease_expires <= @now AND attempts >= @attempts
              RETURNING id)
            UPDATE job.reconciliation r SET state = 'failed', finished_at = @now, failure = @failure
            FROM failed WHERE r.job_id = failed.id AND r.state = 'queued'
            """,
            new { now, attempts, failure = ReconciliationStore.JobFailed });
        return await connection.QuerySingleOrDefaultAsync<Lease>(
            """
            UPDATE job.job SET state = 'running', lease_number = lease_number + 1, lease_expires = @expires, attempts = attempts + 1,
              started_at = coalesce(started_at, @now)
            WHERE id = (
              SELECT id FROM job.job
              WHERE expires_at > @now AND (state = 'queued' OR (state = 'running' AND lease_expires <= @now AND attempts < @attempts))
              ORDER BY queued_at LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING id AS Job, lease_number AS Number, bundle_id AS BundleId, provisional AS Provisional, qp_status AS QpStatus, lease_expires AS Expires
            """,
            new { now, expires = now + length, attempts });
    }

    /// <summary>Extends a lease that still holds; false when it was lost, expired or the job ended.</summary>
    public static async Task<bool> RenewAsync(NpgsqlConnection connection, Lease lease, DateTimeOffset now, TimeSpan length) =>
        await connection.ExecuteAsync(
            """
            UPDATE job.job SET lease_expires = @expires
            WHERE id = @Job AND lease_number = @Number AND state = 'running' AND lease_expires > @now AND expires_at > @now
            """,
            new { lease.Job, lease.Number, now, expires = now + length }) == 1;

    /// <summary>
    /// Stores results under the lease, in one transaction that first locks the job row and checks that the lease is
    /// current, unexpired and the job still running (BULK-10); otherwise nothing is written. A line priced again keeps
    /// one row.
    /// </summary>
    public static async Task<bool> PublishAsync(NpgsqlConnection connection, Lease lease, IReadOnlyList<ResultRow> results, DateTimeOffset now, bool complete)
    {
        // A claim's results are written together, so its flag is known here.
        var flaggedClaims = results.Where(r => r.Flagged).Select(r => r.Claim).ToHashSet();
        await using var transaction = await connection.BeginTransactionAsync();
        if (!await HoldsAsync(connection, transaction, lease, now))
        {
            return false;
        }

        // In one statement; a row that was already there, priced again, has a transaction that replaced it (xmax).
        var added = await connection.ExecuteScalarAsync<int>(
            """
            WITH written AS (
              INSERT INTO job.job_result (job_id, claim, line, status, flagged, claim_flagged, reason, payment_system, charge_review, date_basis, reference_date, allowed, result, geography, traces)
              SELECT @job, r.claim, r.line, r.status, r.flagged, r.claim_flagged, r.reason, r.payment_system, r.charge_review, r.date_basis, r.reference_date, r.allowed, r.result::jsonb, r.geography, r.traces
              FROM unnest(@claims, @lines, @statuses, @flagged, @claimFlagged, @reasons, @systems, @reviews, @bases, @dates, @allowed, @stored, @geographies, @traces)
                AS r (claim, line, status, flagged, claim_flagged, reason, payment_system, charge_review, date_basis, reference_date, allowed, result, geography, traces)
              ON CONFLICT (job_id, claim, line) DO UPDATE SET status = excluded.status, flagged = excluded.flagged, claim_flagged = excluded.claim_flagged,
                reason = excluded.reason,
                payment_system = excluded.payment_system, charge_review = excluded.charge_review, date_basis = excluded.date_basis,
                reference_date = excluded.reference_date, allowed = excluded.allowed, result = excluded.result, geography = excluded.geography, traces = excluded.traces
              RETURNING (xmax = 0) AS fresh)
            SELECT count(*) FILTER (WHERE fresh)::int FROM written
            """,
            new
            {
                job = lease.Job,
                claims = results.Select(r => r.Claim).ToArray(),
                lines = results.Select(r => r.Line).ToArray(),
                statuses = results.Select(r => r.Status).ToArray(),
                flagged = results.Select(r => r.Flagged).ToArray(),
                claimFlagged = results.Select(r => flaggedClaims.Contains(r.Claim)).ToArray(),
                reasons = results.Select(r => r.Reason).ToArray(),
                systems = results.Select(r => r.PaymentSystem).ToArray(),
                reviews = results.Select(r => r.ChargeReview).ToArray(),
                bases = results.Select(r => r.DateBasis).ToArray(),
                dates = results.Select(r => r.ReferenceDate).ToArray(),
                allowed = results.Select(r => r.Allowed).ToArray(),
                stored = results.Select(r => r.Result).ToArray(),
                geographies = results.Select(r => r.Geography).ToArray(),
                traces = results.Select(r => r.Traces).ToArray(),
            },
            transaction);
        await connection.ExecuteAsync(
            """
            UPDATE job.job SET lines_done = lines_done + @added,
              depends_on_qp_status = coalesce(depends_on_qp_status, false) OR @depends,
              state = CASE WHEN @complete THEN 'complete' ELSE state END,
              finished_at = CASE WHEN @complete THEN @now ELSE finished_at END,
              lease_expires = CASE WHEN @complete THEN NULL ELSE lease_expires END
            WHERE id = @Job
            """,
            new { lease.Job, now, complete, added, depends = results.Any(r => r.DependsOnQpStatus) },
            transaction);
        await transaction.CommitAsync();
        return true;
    }

    /// <summary>The claim results are written after; pricing resumes from there on a retry.</summary>
    public static async Task<int> LastPricedClaimAsync(NpgsqlConnection connection, Guid job) =>
        await connection.ExecuteScalarAsync<int?>("SELECT max(claim) FROM job.job_result WHERE job_id = @job", new { job }) ?? 0;

    /// <summary>Results in claim and line order, flagged claims first when asked, a page at a time after a cursor.</summary>
    public static async Task<IReadOnlyList<(int Claim, int Line, bool Flagged, string Result)>> ResultsAsync(
        NpgsqlConnection connection, Guid job, (bool Flagged, int Claim, int Line)? after, int count, string? status, bool? flagged, string? reason, string? outcome, bool flaggedFirst, bool levelOne)
    {
        var order = flaggedFirst ? "NOT r.claim_flagged, r.claim, r.line" : "r.claim, r.line";
        var cursor = after is null ? "true"
            : flaggedFirst ? "(NOT r.claim_flagged, r.claim, r.line) > (NOT @afterFlagged, @afterClaim, @afterLine)"
            : "(r.claim, r.line) > (@afterClaim, @afterLine)";
        return [.. await connection.QueryAsync<(int, int, bool, string)>(
            $"""
            {Served}
            SELECT r.claim, r.line, r.claim_flagged, r.result::text FROM r
            WHERE {cursor} AND {Matching}
            ORDER BY {order} LIMIT @count
            """,
            new { job, levelOne, afterFlagged = after?.Flagged ?? false, afterClaim = after?.Claim ?? 0, afterLine = after?.Line ?? 0, count, status, flagged, reason, outcome, denials = Denied })];
    }

    /// <summary>How many results the same filters leave.</summary>
    public static async Task<long> CountResultsAsync(NpgsqlConnection connection, Guid job, string? status, bool? flagged, string? reason, string? outcome, bool levelOne) =>
        (await TallyAsync(connection, job, levelOne)).Cells
            .Where(c => (status is null || c.Status == status) && (flagged is null || c.Flagged == flagged) && (reason is null || c.Reason == reason) && (outcome is null || c.Outcome == outcome))
            .Sum(c => (long)c.Lines);

    private static readonly string[] Denied = [.. Denials.Reasons];

    private const string Matching =
        "(@status::text IS NULL OR r.status = @status) AND (@flagged::boolean IS NULL OR r.flagged = @flagged) AND (@reason::text IS NULL OR r.reason = @reason) AND (@outcome::text IS NULL OR r.outcome = @outcome)";

    /// <summary>
    /// A job's stored results as they may be served now (CPT-10), as <c>r</c>: while exports do not serve CPT content, a
    /// line priced with a Level I code or modifier is unavailable, as if it had been held when the job was priced, so the
    /// filters, counts and totals leave its amounts out. Its <c>outcome</c> tells apart what the status calls priced: a line
    /// Medicare's edits deny, and one with an estimate but no allowed amount; and, of the unavailable ones, what a critical
    /// access hospital is paid its cost for. Takes <c>@job</c>, <c>@levelOne</c>, whether
    /// exports serve it, and <c>@denials</c>, the reasons that deny a line.
    /// </summary>
    private const string Served = $$"""
        WITH served AS (
          SELECT claim, line, claim_flagged, result,
            CASE WHEN hidden THEN 'unavailable' ELSE status END AS status,
            flagged OR hidden AS flagged,
            CASE WHEN hidden THEN '{{ReasonCodes.CptContentDisabled}}' ELSE reason END AS reason,
            CASE WHEN hidden THEN NULL ELSE payment_system END AS payment_system,
            CASE WHEN hidden THEN NULL ELSE charge_review END AS charge_review,
            CASE WHEN hidden THEN 'requestedDate' ELSE date_basis END AS date_basis,
            CASE WHEN hidden THEN NULL ELSE reference_date END AS reference_date,
            CASE WHEN hidden THEN NULL ELSE allowed END AS allowed,
            CASE WHEN hidden THEN NULL ELSE geography END AS geography
          FROM (
            SELECT *, NOT @levelOne AND level_one AS hidden
            FROM job.job_result WHERE job_id = @job) stored),
        r AS (
          SELECT *, CASE WHEN status = 'unavailable' AND reason = '{{ReasonCodes.CostBased}}' THEN 'paidAtCost' WHEN status = 'unavailable' THEN status WHEN allowed IS NULL THEN 'noAllowedAmount'
            WHEN allowed = 0 AND reason = ANY(@denials) THEN 'denied' ELSE status END AS outcome
          FROM served)
        """;

    private static readonly string[] OutcomeOrder = ["priced", "provisional", "denied", "noAllowedAmount", "paidAtCost", "unavailable"];

    /// <summary>The counts and totals a job's summary shows (BULK-11), from its tally.</summary>
    public static async Task<SummaryRows> SummaryAsync(NpgsqlConnection connection, Guid job, bool levelOne)
    {
        var tally = await TallyAsync(connection, job, levelOne);
        return new SummaryRows(
            [.. tally.Cells.GroupBy(c => c.Status).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new StatusCount(g.Key, g.Sum(c => c.Lines)))],
            tally.FlaggedClaims,
            [
                .. tally.Cells.Where(c => c.Reason is not null).GroupBy(c => c.Reason!).OrderBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => new ReasonCount(g.Key, ReasonCatalog.All.TryGetValue(g.Key, out var known) ? known.Summary ?? known.Text : string.Empty, g.Sum(c => c.Lines))),
            ],
            [.. tally.Cells.GroupBy(c => c.ChargeReview).OrderBy(g => g.Key is null).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => new ChargeReviewCount(g.Key ?? string.Empty, g.Sum(c => c.Lines)))],
            ByPlace(
            [
                .. tally.Cells.Where(c => c.PaymentSystem is not null)
                    .GroupBy(c => (System: c.PaymentSystem!, c.DateBasis, c.ReferenceDate, Geography: c.Geography is "local" or "national" ? c.Geography : null))
                    .OrderBy(g => g.Key.System, StringComparer.Ordinal).ThenBy(g => g.Key.DateBasis, StringComparer.Ordinal)
                    .ThenBy(g => g.Key.ReferenceDate ?? DateOnly.MaxValue).ThenBy(g => g.Key.Geography is null).ThenBy(g => g.Key.Geography, StringComparer.Ordinal)
                    .Select(g => new TotalRow(
                        g.Key.System, g.Key.DateBasis, g.Key.ReferenceDate, g.Any(c => c.Allowed is not null) ? g.Sum(c => c.Allowed ?? 0) : null, g.Sum(c => c.Included), g.Sum(c => c.Lines - c.Included), g.Key.Geography)),
            ]),
            tally.Cells.Where(c => c.PaymentSystem is null).Sum(c => c.Lines - c.Included),
            [.. tally.Cells.GroupBy(c => c.Outcome).OrderBy(g => Array.IndexOf(OutcomeOrder, g.Key)).Select(g => new OutcomeCount(g.Key, g.Sum(c => c.Lines)))]);
    }

    /// <summary>
    /// A job's lines counted by everything its summary and filters group them by. Counting reads every line, which takes
    /// seconds on a job at the upload limits, so a complete job's tally is kept; while it is being priced it is counted anew.
    /// </summary>
    public static async Task<Tally> TallyAsync(NpgsqlConnection connection, Guid job, bool levelOne)
    {
        if (await connection.ExecuteScalarAsync<string?>("SELECT tally::text FROM job.job_tally WHERE job_id = @job AND level_one = @levelOne", new { job, levelOne }) is { } kept)
        {
            return JsonSerializer.Deserialize<Tally>(kept, Json)!;
        }

        // Kept only if the job has not been priced again since this count began.
        var finished = await connection.ExecuteScalarAsync<DateTime?>("SELECT finished_at FROM job.job WHERE id = @job AND state = 'complete'", new { job });
        using var grid = await connection.QueryMultipleAsync(
            $"""
            {Served}
            SELECT status AS Status, flagged AS Flagged, reason AS Reason, charge_review AS ChargeReview, payment_system AS PaymentSystem, date_basis AS DateBasis,
              reference_date AS ReferenceDate, geography AS Geography, outcome AS Outcome, count(*)::int AS Lines, sum(allowed) AS Allowed, count(allowed)::int AS Included
            FROM r GROUP BY 1, 2, 3, 4, 5, 6, 7, 8, 9;
            {Served}
            SELECT count(DISTINCT claim)::int FROM r WHERE flagged;
            """,
            new { job, levelOne, denials = Denied },
            commandTimeout: CountSeconds);
        var tally = new Tally([.. await grid.ReadAsync<TallyCell>()], await grid.ReadSingleAsync<int>());
        if (finished is not null)
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO job.job_tally (job_id, level_one, tally)
                SELECT id, @levelOne, @tally::jsonb FROM job.job WHERE id = @job AND state = 'complete' AND finished_at = @finished
                ON CONFLICT DO NOTHING
                """,
                new { job, levelOne, finished, tally = JsonSerializer.Serialize(tally, Json) });
        }

        return tally;
    }

    /// <summary>The longest a count of a job's lines may take (design value): a job at the upload limits is read whole.</summary>
    private const int CountSeconds = 120;

    // National and local amounts of a payment system stay apart only where it prices lines of both; one that is the same
    // everywhere then stands on its own, and otherwise goes with either. Apart, each subtotal counts every line of its
    // date basis without an amount, as a request's subtotals list them (ENG-09, WS-01). A total no line has an amount
    // for has no amount either, never a zero: a line priced at $0.00 is included and counts.
    public static List<TotalRow> ByPlace(IReadOnlyList<TotalRow> rows) =>
    [
        .. rows.GroupBy(r => r.PaymentSystem).SelectMany(system =>
        {
            var mixed = system.Any(r => r is { Geography: "national", Included: > 0 }) && system.Any(r => r is { Geography: "local", Included: > 0 });
            return system.GroupBy(r => (r.DateBasis, r.ReferenceDate)).SelectMany(d => mixed && d.Any(r => r.Included > 0)
                ? d.Where(r => r.Included > 0).Select(r => r with { Excluded = d.Sum(o => o.Excluded) })
                : [new TotalRow(system.Key, d.Key.DateBasis, d.Key.ReferenceDate, d.Any(r => r.Included > 0) ? d.Sum(r => r.Allowed ?? 0) : null, d.Sum(r => r.Included), d.Sum(r => r.Excluded))]);
        }),
    ];

    /// <summary>Every result, in claim and line order, for downloads; streamed a page at a time.</summary>
    /// <param name="traces">Whether to read the steps of each estimate too, several times the size of the rest.</param>
    public static async IAsyncEnumerable<(string Result, string? Traces)> AllResultsAsync(NpgsqlConnection connection, Guid job, bool traces)
    {
        var after = (Claim: 0, Line: 0);
        while (true)
        {
            var page = (await connection.QueryAsync<(int Claim, int Line, string Result, string? Traces)>(
                $"""
                SELECT claim, line, result::text, {(traces ? "traces" : "NULL::text")} FROM job.job_result WHERE job_id = @job AND (claim, line) > (@claim, @line)
                ORDER BY claim, line LIMIT 500
                """,
                new { job, claim = after.Claim, line = after.Line })).ToList();
            foreach (var row in page)
            {
                yield return (row.Result, row.Traces);
            }

            if (page.Count < 500)
            {
                yield break;
            }

            after = (page[^1].Claim, page[^1].Line);
        }
    }

    private static async Task<bool> HoldsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Lease lease, DateTimeOffset now) =>
        await connection.ExecuteScalarAsync<bool>(
            """
            SELECT EXISTS (
              SELECT FROM job.job WHERE id = @Job AND lease_number = @Number AND state = 'running' AND lease_expires > @now AND expires_at > @now FOR UPDATE)
            """,
            new { lease.Job, lease.Number, now },
            transaction);

    private static InputRow Input((int Claim, int Line, string? ControlNumber, string Fields, string? Original, string? Flag, string? Restriction) row) => new(
        row.Claim,
        row.Line,
        row.ControlNumber,
        JsonSerializer.Deserialize<LineFields>(row.Fields, Json)!,
        row.Original is null ? null : JsonSerializer.Deserialize<LineFields>(row.Original, Json),
        row.Flag is null ? null : JsonSerializer.Deserialize<LineFlag>(row.Flag, Json),
        Restriction: row.Restriction is null ? null : JsonSerializer.Deserialize<LineFlag>(row.Restriction, Json));
}

public sealed record StatusCount(string Status, int Lines);

/// <summary>A job's lines counted by everything its summary and filters group them by.</summary>
public sealed record Tally(IReadOnlyList<TallyCell> Cells, int FlaggedClaims);

/// <summary>The lines that share all of this, how many have an allowed amount, and those amounts added up.</summary>
public sealed record TallyCell(
    string Status, bool Flagged, string? Reason, string? ChargeReview, string? PaymentSystem, string DateBasis, DateOnly? ReferenceDate, string? Geography, string Outcome,
    int Lines, decimal? Allowed, int Included);

/// <summary>Lines with a reason code (RES-04).</summary>
/// <param name="Text">The text most of those lines carry, filled in from the catalog for them.</param>
/// <param name="Text">The catalog's general text for the reason, since lines with one reason differ in detail (RES-04).</param>
public sealed record ReasonCount(string Reason, string Text, int Lines);

/// <summary>Lines by what came of them, each line in one count.</summary>
public sealed record OutcomeCount(string Outcome, int Lines);

public sealed record ChargeReviewCount(string Status, int Lines);

/// <summary>The allowed amounts of a payment system on a date basis; incomplete when some lines have none (ENG-09).</summary>
/// <param name="Geography">national or local where the payment system has both, which are never added together; otherwise null.</param>
public sealed record TotalRow(string PaymentSystem, string DateBasis, DateOnly? ReferenceDate, decimal? Allowed, int Included, int Excluded, string? Geography = null);

/// <param name="Unplaced">Lines with no allowed amount and no payment system: any total could need them, so none is complete, and they are counted once, apart (ENG-09).</param>
public sealed record SummaryRows(
    IReadOnlyList<StatusCount> Statuses, int FlaggedClaims, IReadOnlyList<ReasonCount> Reasons, IReadOnlyList<ChargeReviewCount> ChargeReviews, IReadOnlyList<TotalRow> Totals,
    int Unplaced, IReadOnlyList<OutcomeCount> Outcomes);
