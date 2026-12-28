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
public sealed record ResultRow(
    int Claim, int Line, string Status, bool Flagged, string? Reason, string? PaymentSystem, string? ChargeReview, string DateBasis, DateOnly? ReferenceDate, decimal? Allowed, string Result,
    string? Geography = null, bool DependsOnQpStatus = false);

/// <summary>A claim skipped while reading, by position and reason, as the owner sees it: never with its control number.</summary>
public sealed record SkippedRow(int Claim, string Position, string Reason);

/// <summary>
/// A skipped claim as stored: also an 837 claim's control number, kept only to match remittances (RCN-02, ADR 0009). A
/// separate type from <see cref="SkippedRow"/>, so the number never reaches the skipped-claims list, its CSV or the API.
/// </summary>
public sealed record SkippedToStore(int Claim, string Position, string Reason, string? ControlNumber);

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
        claims_skipped AS ClaimsSkipped, claims_flagged AS ClaimsFlagged, lines_done AS LinesDone,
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
            VALUES (@job, @Claim, @PatientState, @PatientZip, @ServiceZip, @ServiceAtBilling, @PickupZip, @Patient, @Provider)
            """,
            claims.Select(c => new
            {
                job,
                c.Claim,
                c.Places.PatientState,
                c.Places.PatientZip,
                c.Places.ServiceZip,
                c.Places.ServiceAtBilling,
                c.Places.PickupZip,
                c.Patient,
                c.Provider,
            }));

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
            """
            SELECT c.claim, i.claim, i.line, i.fields::text, i.flag::text
            FROM job.job_claim c
            JOIN job.job_claim o ON o.job_id = c.job_id AND o.patient = c.patient AND o.provider = c.provider AND o.claim < c.claim
            JOIN job.job_input i ON i.job_id = o.job_id AND i.claim = o.claim
            WHERE c.job_id = @job AND c.claim > @afterClaim AND c.claim <= @lastClaim
            ORDER BY c.claim, i.claim, i.line
            """,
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
            "INSERT INTO job.job_skipped (job_id, claim, position, reason, control_number) VALUES (@job, @Claim, @Position, @Reason, @ControlNumber)",
            rows.Select(r => new { job, r.Claim, r.Position, r.Reason, r.ControlNumber }));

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
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid job, byte[] digest, int claims, int lines, int skipped, int flagged, bool queue, long? bundle, DateTimeOffset now) =>
        await connection.ExecuteAsync(
            """
            UPDATE job.job SET upload_digest = @digest, claims_read = @claims, lines_read = @lines, claims_skipped = @skipped,
              claims_flagged = @flagged, state = CASE WHEN @queue THEN 'queued' ELSE 'review' END,
              bundle_id = CASE WHEN @queue THEN @bundle END, queued_at = CASE WHEN @queue THEN @now END
            WHERE id = @job AND state = 'validating'
            """,
            new { job, digest, claims, lines, skipped, flagged, queue, bundle, now },
            transaction) == 1;

    /// <summary>
    /// The file was refused: nothing read from it stays (BULK-01), including the batches saved before the refusal: lines,
    /// skipped claims, and claims with their patient, service and pickup ZIP codes.
    /// </summary>
    public static async Task RejectAsync(NpgsqlConnection connection, Guid job, string rejection)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("DELETE FROM job.job_input WHERE job_id = @job", new { job }, transaction);
        await connection.ExecuteAsync("DELETE FROM job.job_claim WHERE job_id = @job", new { job }, transaction);
        await connection.ExecuteAsync("DELETE FROM job.job_skipped WHERE job_id = @job", new { job }, transaction);
        await connection.ExecuteAsync("UPDATE job.job SET state = 'rejected', rejection = @rejection WHERE id = @job", new { job, rejection }, transaction);
        await transaction.CommitAsync();
    }

    /// <summary>Removes a job that was still being read when its upload stopped (BULK-01).</summary>
    public static async Task AbandonAsync(NpgsqlConnection connection, Guid job) =>
        await connection.ExecuteAsync("DELETE FROM job.job WHERE id = @job AND state = 'validating'", new { job });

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

    /// <summary>Deletes the job and everything kept for it, in one statement (BULK-05).</summary>
    public static async Task<bool> DeleteAsync(NpgsqlConnection connection, Guid id, string owner) =>
        await connection.ExecuteAsync("DELETE FROM job.job WHERE id = @id AND owner = @owner", new { id, owner }) == 1;

    /// <summary>
    /// Deletes expired jobs (ADM-09), and uploads still being read after <paramref name="staleBefore"/>, which an
    /// instance stopped while reading leaves behind (BULK-01); a batch at a time. Returns how many went.
    /// </summary>
    public static async Task<int> DeleteExpiredAsync(NpgsqlConnection connection, DateTimeOffset now, DateTimeOffset staleBefore) =>
        await connection.ExecuteAsync(
            """
            DELETE FROM job.job WHERE id IN (
              SELECT id FROM job.job WHERE expires_at <= @now OR (state = 'validating' AND created_at <= @staleBefore) LIMIT 100)
            """,
            new { now, staleBefore });

    /// <summary>Deletes every job, with its lines and results: a restored database may hold jobs their owners deleted.</summary>
    public static async Task<int> DeleteAllAsync(NpgsqlConnection connection) => await connection.ExecuteAsync("DELETE FROM job.job");

    /// <summary>
    /// Deletes every job with a Level I code or modifier in a line, as read or as edited, or in an attached 835's service
    /// line, as adjudicated or as submitted (CPT-06): its results may quote CPT content. A remittance line's code is a
    /// HCPCS code only with qualifier HC; a HIPPS code can start with a digit too. The shapes are
    /// <see cref="BreakingB.Engine.CodeShape"/>'s.
    /// </summary>
    public static async Task<int> DeleteLevelOneAsync(NpgsqlConnection connection) =>
        await connection.ExecuteAsync(
            """
            DELETE FROM job.job WHERE id IN (
              SELECT i.job_id FROM job.job_input i, LATERAL (VALUES (i.fields), (i.original_fields)) AS f(line)
              WHERE f.line IS NOT NULL AND (f.line->>'code' ~ '^[0-9].{4}$'
                OR EXISTS (SELECT FROM jsonb_array_elements_text(f.line->'modifiers') m WHERE m ~ '^[0-9].$'))
              UNION
              SELECT c.job_id FROM job.remittance_claim c, jsonb_array_elements(c.fields->'lines') l,
                LATERAL (VALUES (l->>'qualifier', l->>'code', l->'modifiers'),
                  (coalesce(l->>'originalQualifier', l->>'qualifier'), l->>'originalCode', l->'originalModifiers')) AS s(qualifier, code, modifiers)
              WHERE c.fields IS NOT NULL AND ((s.qualifier = 'HC' AND s.code ~ '^[0-9].{4}$')
                OR EXISTS (SELECT FROM jsonb_array_elements_text(CASE WHEN jsonb_typeof(s.modifiers) = 'array' THEN s.modifiers ELSE '[]' END) m WHERE m ~ '^[0-9].$')))
            """);

    /// <summary>Lines in claim order, a page at a time, after a claim; for review and for pricing.</summary>
    public static async Task<IReadOnlyList<InputRow>> InputsAsync(NpgsqlConnection connection, Guid job, int afterClaim, int claims, bool flaggedOnly = false) =>
        [.. (await connection.QueryAsync<(int Claim, int Line, string? ControlNumber, string Fields, string? Original, string? Flag, string? Restriction)>(
            $"""
            SELECT claim, line, control_number, fields::text, original_fields::text, flag::text, restriction::text FROM job.job_input
            WHERE job_id = @job AND claim IN (
              SELECT DISTINCT claim FROM job.job_input WHERE job_id = @job AND claim > @afterClaim {(flaggedOnly ? "AND flag IS NOT NULL" : string.Empty)}
              ORDER BY claim LIMIT @claims)
            ORDER BY claim, line
            """,
            new { job, afterClaim, claims })).Select(Input)];

    /// <summary>Claims that could not be used, a page at a time in file order (BULK-02).</summary>
    public static async Task<IReadOnlyList<SkippedRow>> SkippedAsync(NpgsqlConnection connection, Guid job, int afterClaim, int count) =>
        [.. await connection.QueryAsync<SkippedRow>(
            "SELECT claim AS Claim, position AS Position, reason AS Reason FROM job.job_skipped WHERE job_id = @job AND claim > @afterClaim ORDER BY claim LIMIT @count",
            new { job, afterClaim, count })];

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
            await connection.ExecuteAsync("DELETE FROM job.job_result WHERE job_id = @job", new { job }, transaction);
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
            WHERE id = @Job AND lease_number = @Number AND state = 'running' AND lease_expires > @now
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

        await connection.ExecuteAsync(
            """
            INSERT INTO job.job_result (job_id, claim, line, status, flagged, claim_flagged, reason, payment_system, charge_review, date_basis, reference_date, allowed, result, geography)
            VALUES (@job, @Claim, @Line, @Status, @Flagged, @ClaimFlagged, @Reason, @PaymentSystem, @ChargeReview, @DateBasis, @ReferenceDate, @Allowed, @Result::jsonb, @Geography)
            ON CONFLICT (job_id, claim, line) DO UPDATE SET status = excluded.status, flagged = excluded.flagged, claim_flagged = excluded.claim_flagged,
              reason = excluded.reason,
              payment_system = excluded.payment_system, charge_review = excluded.charge_review, date_basis = excluded.date_basis,
              reference_date = excluded.reference_date, allowed = excluded.allowed, result = excluded.result, geography = excluded.geography
            """,
            results.Select(r => new { job = lease.Job, r.Claim, r.Line, r.Status, r.Flagged, ClaimFlagged = flaggedClaims.Contains(r.Claim), r.Reason, r.PaymentSystem, r.ChargeReview, r.DateBasis, r.ReferenceDate, r.Allowed, r.Result, r.Geography }),
            transaction);
        await connection.ExecuteAsync(
            """
            UPDATE job.job SET lines_done = (SELECT count(*) FROM job.job_result WHERE job_id = @Job),
              depends_on_qp_status = coalesce(depends_on_qp_status, false) OR @depends,
              state = CASE WHEN @complete THEN 'complete' ELSE state END,
              finished_at = CASE WHEN @complete THEN @now ELSE finished_at END,
              lease_expires = CASE WHEN @complete THEN NULL ELSE lease_expires END
            WHERE id = @Job
            """,
            new { lease.Job, now, complete, depends = results.Any(r => r.DependsOnQpStatus) },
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
            new { job, levelOne, afterFlagged = after?.Flagged ?? false, afterClaim = after?.Claim ?? 0, afterLine = after?.Line ?? 0, count, status, flagged, reason, outcome, denials = Denials })];
    }

    /// <summary>How many results the same filters leave.</summary>
    public static Task<long> CountResultsAsync(NpgsqlConnection connection, Guid job, string? status, bool? flagged, string? reason, string? outcome, bool levelOne) =>
        connection.ExecuteScalarAsync<long>($"{Served} SELECT count(*) FROM r WHERE {Matching}", new { job, levelOne, status, flagged, reason, outcome, denials = Denials });

    private static readonly string[] Denials = [.. JobLines.Denials];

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
            SELECT *, NOT @levelOne AND (result->'input'->>'code' ~ '^[0-9].{4}$'
              OR EXISTS (SELECT FROM jsonb_array_elements_text(CASE WHEN jsonb_typeof(result->'input'->'modifiers') = 'array' THEN result->'input'->'modifiers' ELSE '[]' END) m
                WHERE m ~ '^[0-9].$')) AS hidden
            FROM job.job_result WHERE job_id = @job) stored),
        r AS (
          SELECT *, CASE WHEN status = 'unavailable' AND reason = '{{ReasonCodes.CostBased}}' THEN 'paidAtCost' WHEN status = 'unavailable' THEN status WHEN allowed IS NULL THEN 'noAllowedAmount'
            WHEN allowed = 0 AND reason = ANY(@denials) THEN 'denied' ELSE status END AS outcome
          FROM served)
        """;

    /// <summary>The counts and totals a job's summary shows (BULK-11), computed from the stored results.</summary>
    public static async Task<SummaryRows> SummaryAsync(NpgsqlConnection connection, Guid job, bool levelOne)
    {
        using var grid = await connection.QueryMultipleAsync(
            $"""
            {Served}
            SELECT status AS Status, flagged AS Flagged, count(*)::int AS Lines, count(DISTINCT claim)::int AS Claims
            FROM r GROUP BY status, flagged ORDER BY status, flagged;
            {Served}
            SELECT count(DISTINCT claim)::int FROM r WHERE flagged;
            {Served}
            SELECT reason AS Reason, count(*)::int AS Lines
            FROM r WHERE reason IS NOT NULL GROUP BY reason ORDER BY reason;
            {Served}
            SELECT coalesce(charge_review, '') AS Status, count(*)::int AS Lines FROM r GROUP BY charge_review ORDER BY charge_review;
            {Served}
            SELECT payment_system AS PaymentSystem, date_basis AS DateBasis, reference_date AS ReferenceDate, sum(allowed) AS Allowed,
              count(allowed)::int AS Included, count(*) FILTER (WHERE allowed IS NULL)::int AS Excluded,
              CASE WHEN geography IN ('local', 'national') THEN geography END AS Geography
            FROM r WHERE payment_system IS NOT NULL
            GROUP BY 1, 2, 3, 7 ORDER BY 1, 2, 3, 7;
            {Served}
            SELECT count(*)::int FROM r WHERE payment_system IS NULL AND allowed IS NULL;
            {Served}
            SELECT outcome AS Outcome, count(*)::int AS Lines FROM r GROUP BY outcome
            ORDER BY array_position(ARRAY['priced', 'provisional', 'denied', 'noAllowedAmount', 'paidAtCost', 'unavailable'], outcome);
            """,
            new { job, levelOne, denials = Denials });
        return new SummaryRows(
            [.. await grid.ReadAsync<StatusCount>()],
            await grid.ReadSingleAsync<int>(),
            [.. (await grid.ReadAsync<(string Reason, int Lines)>()).Select(r => new ReasonCount(r.Reason, ReasonCatalog.All.TryGetValue(r.Reason, out var known) ? known.Summary ?? known.Text : string.Empty, r.Lines))],
            [.. await grid.ReadAsync<ChargeReviewCount>()],
            ByPlace([.. await grid.ReadAsync<TotalRow>()]),
            await grid.ReadSingleAsync<int>(),
            [.. await grid.ReadAsync<OutcomeCount>()]);
    }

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
    public static async IAsyncEnumerable<string> AllResultsAsync(NpgsqlConnection connection, Guid job)
    {
        var after = (Claim: 0, Line: 0);
        while (true)
        {
            var page = (await connection.QueryAsync<(int Claim, int Line, string Result)>(
                """
                SELECT claim, line, result::text FROM job.job_result WHERE job_id = @job AND (claim, line) > (@claim, @line)
                ORDER BY claim, line LIMIT 500
                """,
                new { job, claim = after.Claim, line = after.Line })).ToList();
            foreach (var row in page)
            {
                yield return row.Result;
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
              SELECT FROM job.job WHERE id = @Job AND lease_number = @Number AND state = 'running' AND lease_expires > @now FOR UPDATE)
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

public sealed record StatusCount(string Status, bool Flagged, int Lines, int Claims);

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
