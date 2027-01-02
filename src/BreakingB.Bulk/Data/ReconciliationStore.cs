using System.Text.Json;
using BreakingB.Bulk.Reading;
using BreakingB.Engine;
using Dapper;
using Npgsql;
using NpgsqlTypes;

namespace BreakingB.Bulk.Data;

/// <summary>A job's reconciliation as its owner sees it (RCN-01). Never holds a value from a file.</summary>
public sealed record ReconciliationRow(
    string State, DateOnly? PublishedAsOf, DateTime QueuedAt, DateTime? StartedAt, DateTime? FinishedAt, int Attempts, string? Failure);

/// <summary>An attached 835 file: when, how many claims were read and skipped, and each transaction's payment.</summary>
public sealed record RemittanceFileRow(int File, DateTime AttachedAt, int ClaimsRead, int ClaimsSkipped, IReadOnlyList<RemittancePayment> Payments);

/// <summary>
/// A worker's hold on a reconciliation (BULK-10), with the data it compares with (ING-19). <paramref name="Run"/> names
/// the reconciliation itself: one created after a delete numbers its leases from the start again.
/// </summary>
public sealed record ReconciliationLease(Guid Job, Guid Run, int Number, long? BundleId, string? QpStatus, DateOnly? PublishedAsOf, DateTime Expires)
{
    /// <summary>The number of the first claim of each claim file after the first; null for a job of one file.</summary>
    public int[]? ClaimFiles { get; init; }

    /// <summary>Whether the job was asked for estimates with earlier rates, so its results say why a line gets none.</summary>
    public bool EarlierRates { get; init; }

    /// <summary>
    /// The job lease shape the claim pricer takes; a reconciliation never prices provisional estimates, but gives the same
    /// reason for a line without an estimate as the job's results.
    /// </summary>
    public Lease AsJobLease() => new(Job, Number, BundleId, false, QpStatus, Expires) { SaysWhyLeftOut = EarlierRates };
}

/// <summary>A stored remittance claim: where it is, and its fields or why it was skipped.</summary>
public sealed record StoredRemittance(int File, int Claim, string? ControlNumber, RemittanceClaim? Fields, RemittanceSkipped? Skipped);

/// <summary>A report row ready to store, with what the report adds up and sorts by (RCN-05), for the rows that have it.</summary>
public sealed record ReconciliationRowToStore(
    string Kind, string Status, string Result, string? Code = null, DateOnly? ServiceDate = null, decimal? PaymentDifference = null, decimal? AllowedDifference = null, decimal? Charge = null);

/// <summary>
/// Counts of report rows by kind and status (DSN-08, RCN-05), with the sums of their differences, reported less
/// estimated, and of their charges, and how many rows have each difference.
/// </summary>
public sealed record ReconciliationCount(
    string Kind, string Status, int Lines, decimal? PaymentDifference, int PaymentLines, decimal? AllowedDifference, int AllowedLines, decimal? Charge);

/// <summary>The same of the rows of one code, and the latest date of service among them.</summary>
public sealed record ReconciliationCodeCount(
    string Code, DateOnly? LatestService, string Kind, string Status, int Lines, decimal? PaymentDifference, int PaymentLines, decimal? AllowedDifference, int AllowedLines, decimal? Charge)
{
    public ReconciliationCount Count => new(Kind, Status, Lines, PaymentDifference, PaymentLines, AllowedDifference, AllowedLines, Charge);
}

/// <summary>
/// How many claims share each control number: priced claims, skipped 837 claims and remittance claims (RCN-02); and, for
/// each number with a payment taken back, every remittance claim that has it. A remittance claim that could not be used
/// counts as none, and is told apart.
/// </summary>
public sealed record ControlNumberCounts(
    IReadOnlyDictionary<string, int> Job,
    IReadOnlyDictionary<string, SkippedNumber> Skipped,
    IReadOnlyDictionary<string, int> Remittance,
    IReadOnlyDictionary<string, IReadOnlyList<PaidClaim>> TakenBack,
    IReadOnlyDictionary<string, SkippedNumber> Unread);

/// <summary>What orders the remittance claims of one number: where each is, its status, its charge and the day it was paid.</summary>
public sealed record PaidClaim(int File, int Claim, string Status, decimal Charge, DateOnly? Paid);

/// <summary>How many skipped claims, or remittance claims not read, have a control number, and the position and reason of the first.</summary>
public sealed record SkippedNumber(int Count, string Position, string Reason);

/// <summary>
/// Every query on remittances and reconciliations. Each owner-facing read and change names the owner, so one identity
/// never reaches another's job (BULK-06, BULK-09).
/// </summary>
public static class ReconciliationStore
{
    /// <summary>The most 835 files one job takes, a design value.</summary>
    public const int MostFiles = 10;

    /// <summary>
    /// Starts attaching a file to the owner's 837 job: null when the job is not the owner's, not an 837 job, refused,
    /// failed or still being read; 0 when it already holds <see cref="MostFiles"/> files; else the file's number, never
    /// one another file of the job was kept or is still being read under, so a reader of a deleted file writes into no other (BULK-10).
    /// </summary>
    public static async Task<int?> StartFileAsync(NpgsqlConnection connection, Guid job, string owner, DateTimeOffset now)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        var open = await connection.ExecuteScalarAsync<bool>(
            """
            SELECT EXISTS (
              SELECT FROM job.job WHERE id = @job AND owner = @owner AND expires_at > @now AND format IN ('837p', '837i')
                AND state IN ('review', 'queued', 'running', 'complete') FOR UPDATE)
            """,
            new { job, owner, now },
            transaction);
        if (!open)
        {
            return null;
        }

        var files = await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM job.remittance_file WHERE job_id = @job", new { job }, transaction);
        if (files >= MostFiles)
        {
            return 0;
        }

        var file = await connection.ExecuteScalarAsync<int>(
            """
            WITH started AS (
              UPDATE job.job SET remittance_files_started = remittance_files_started + 1 WHERE id = @job RETURNING remittance_files_started)
            INSERT INTO job.remittance_file (job_id, file, attached_at, payments, claims_read, claims_skipped)
            SELECT @job, remittance_files_started, @now, '[]', 0, 0 FROM started
            RETURNING file
            """,
            new { job, now },
            transaction);
        await transaction.CommitAsync();
        return file;
    }

    /// <summary>Adds remittance claims read, many at once.</summary>
    public static async Task AddClaimsAsync(NpgsqlConnection connection, Guid job, int file, IReadOnlyList<RemittanceItem> claims, CancellationToken cancellationToken)
    {
        await using var copy = await connection.BeginBinaryImportAsync(
            "COPY job.remittance_claim (job_id, file, claim, control_number, fields, skipped) FROM STDIN (FORMAT BINARY)", cancellationToken);
        foreach (var item in claims)
        {
            await copy.StartRowAsync(cancellationToken);
            await copy.WriteAsync(job, NpgsqlDbType.Uuid, cancellationToken);
            await copy.WriteAsync(file, NpgsqlDbType.Integer, cancellationToken);
            switch (item)
            {
                case RemittanceClaim claim:
                    await copy.WriteAsync(claim.Claim, NpgsqlDbType.Integer, cancellationToken);
                    await copy.WriteAsync(claim.ControlNumber, NpgsqlDbType.Text, cancellationToken);
                    await copy.WriteAsync(JsonSerializer.Serialize(claim, JobStore.Json), NpgsqlDbType.Jsonb, cancellationToken);
                    await copy.WriteNullAsync(cancellationToken);
                    break;
                case RemittanceSkipped skipped:
                    await copy.WriteAsync(skipped.Claim, NpgsqlDbType.Integer, cancellationToken);
                    await (skipped.ControlNumber is { } given ? copy.WriteAsync(given, NpgsqlDbType.Text, cancellationToken) : copy.WriteNullAsync(cancellationToken));
                    await copy.WriteNullAsync(cancellationToken);
                    await copy.WriteAsync(JsonSerializer.Serialize(skipped, JobStore.Json), NpgsqlDbType.Jsonb, cancellationToken);
                    break;
                default:
                    throw new ArgumentException("Only claims are stored.", nameof(claims));
            }
        }

        await copy.CompleteAsync(cancellationToken);
    }

    /// <summary>
    /// Finishes attaching a file: its payments and counts are stored, and the job's reconciliation is queued again,
    /// with its earlier report removed and its publication cutoff kept. A worker runs it once the job is complete. A
    /// file whose bytes match one already attached is removed instead: the job keeps one copy. Returns "attached",
    /// "repeated", or "notOpen" when the file's row is gone because its reconciliation or job was deleted meanwhile.
    /// </summary>
    public static async Task<string> FinishFileAsync(
        NpgsqlConnection connection, Guid job, int file, byte[] digest, IReadOnlyList<RemittancePayment> payments, int read, int skipped, DateTimeOffset now)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("SELECT FROM job.job WHERE id = @job FOR UPDATE", new { job }, transaction);
        if (await connection.ExecuteScalarAsync<bool>(
                "SELECT EXISTS (SELECT FROM job.remittance_file WHERE job_id = @job AND file <> @file AND digest = @digest)", new { job, file, digest }, transaction))
        {
            await connection.ExecuteAsync(Abandon, new { job, file }, transaction);
            await transaction.CommitAsync();
            return "repeated";
        }

        // Delete reconciliation while the file was read removed its row: nothing is queued for it.
        if (await connection.ExecuteAsync(
                "UPDATE job.remittance_file SET payments = @payments::jsonb, claims_read = @read, claims_skipped = @skipped, digest = @digest WHERE job_id = @job AND file = @file",
                new { job, file, payments = JsonSerializer.Serialize(payments, JobStore.Json), read, skipped, digest },
                transaction) == 0)
        {
            await transaction.RollbackAsync();
            return "notOpen";
        }

        await QueueAsync(connection, transaction, job, null, keepCutoff: true, now);
        await transaction.CommitAsync();
        return "attached";
    }

    // The number goes to the next file, unless another started meanwhile: this file's only reader is done, so it writes into
    // no other, and the first file a job keeps is file 1 to the person reading the report.
    private const string Abandon =
        """
        WITH gone AS (DELETE FROM job.remittance_file WHERE job_id = @job AND file = @file RETURNING file)
        UPDATE job.job SET remittance_files_started = remittance_files_started - 1
        WHERE id = @job AND remittance_files_started = @file AND EXISTS (SELECT FROM gone)
        """;

    /// <summary>Removes a file whose reading stopped or was refused, with its claims.</summary>
    public static async Task AbandonFileAsync(NpgsqlConnection connection, Guid job, int file) =>
        await connection.ExecuteAsync(Abandon, new { job, file });

    /// <summary>Queues the owner's reconciliation again with a new publication cutoff, or none; false when it has none.</summary>
    public static async Task<bool> RequeueAsync(NpgsqlConnection connection, Guid job, string owner, DateOnly? publishedAsOf, DateTimeOffset now)
    {
        // The job first, then its reconciliation, the order every path takes, so a job failing meanwhile is seen.
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("SELECT FROM job.job WHERE id = @job FOR UPDATE", new { job }, transaction);
        var owned = await connection.ExecuteScalarAsync<bool>(
            """
            SELECT EXISTS (
              SELECT FROM job.reconciliation r JOIN job.job j ON j.id = r.job_id
              WHERE r.job_id = @job AND j.owner = @owner AND j.expires_at > @now FOR UPDATE OF r)
            """,
            new { job, owner, now },
            transaction);
        if (!owned)
        {
            return false;
        }

        await QueueAsync(connection, transaction, job, publishedAsOf, keepCutoff: false, now);
        await transaction.CommitAsync();
        return true;
    }

    /// <summary>Queues the job's reconciliation again, if it has one, as the job is priced again.</summary>
    internal static async Task FollowAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid job, DateTimeOffset now)
    {
        if (await connection.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT FROM job.reconciliation WHERE job_id = @job FOR UPDATE)", new { job }, transaction))
        {
            await QueueAsync(connection, transaction, job, null, keepCutoff: true, now);
        }
    }

    /// <summary>Removes the owner's remittances and report at once; false when the job is not theirs.</summary>
    public static async Task<bool> DeleteAsync(NpgsqlConnection connection, Guid job, string owner, DateTimeOffset now)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        var owned = await connection.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT FROM job.job WHERE id = @job AND owner = @owner AND expires_at > @now FOR UPDATE)", new { job, owner, now }, transaction);
        if (!owned)
        {
            return false;
        }

        await connection.ExecuteAsync("DELETE FROM job.reconciliation WHERE job_id = @job; DELETE FROM job.remittance_file WHERE job_id = @job", new { job }, transaction, commandTimeout: 0);
        await transaction.CommitAsync();
        return true;
    }

    /// <summary>The owner's reconciliation and files, or null when the job has none or is not theirs.</summary>
    public static async Task<(ReconciliationRow Reconciliation, IReadOnlyList<RemittanceFileRow> Files)?> FindAsync(NpgsqlConnection connection, Guid job, string owner, DateTimeOffset now)
    {
        var row = await connection.QuerySingleOrDefaultAsync<ReconciliationRow>(
            """
            SELECT r.state AS State, r.published_as_of AS PublishedAsOf, r.queued_at AS QueuedAt, r.started_at AS StartedAt,
              r.finished_at AS FinishedAt, r.attempts AS Attempts, r.failure AS Failure
            FROM job.reconciliation r JOIN job.job j ON j.id = r.job_id
            WHERE r.job_id = @job AND j.owner = @owner AND j.expires_at > @now
            """,
            new { job, owner, now });
        if (row is null)
        {
            return null;
        }

        var files = await connection.QueryAsync<(int File, DateTime AttachedAt, int Read, int Skipped, string Payments)>(
            "SELECT file, attached_at, claims_read, claims_skipped, payments::text FROM job.remittance_file WHERE job_id = @job AND digest IS NOT NULL ORDER BY file",
            new { job });
        return (row, [.. files.Select(f => new RemittanceFileRow(f.File, f.AttachedAt, f.Read, f.Skipped, JsonSerializer.Deserialize<List<RemittancePayment>>(f.Payments, JobStore.Json)!))]);
    }

    /// <summary>
    /// Takes the oldest queued reconciliation of a complete job, or one whose lease expired with attempts left, with a
    /// new lease, and clears any report an earlier attempt left. One whose lease expired on its last attempt fails.
    /// </summary>
    public static async Task<ReconciliationLease?> TakeAsync(NpgsqlConnection connection, DateTimeOffset now, TimeSpan length, int attempts)
    {
        await connection.ExecuteAsync(
            """
            UPDATE job.reconciliation SET state = 'failed', finished_at = @now, lease_expires = NULL,
              failure = 'Reconciliation stopped before it finished, ' || attempts || ' times. Attach the file again.'
            WHERE state = 'running' AND lease_expires <= @now AND attempts >= @attempts;
            UPDATE job.reconciliation r SET state = 'failed', finished_at = @now, failure = @failure
            FROM job.job j WHERE j.id = r.job_id AND j.state = 'failed' AND r.state = 'queued';
            """,
            new { now, attempts, failure = JobFailed });
        await using var transaction = await connection.BeginTransactionAsync();
        var lease = await connection.QuerySingleOrDefaultAsync<ReconciliationLease>(
            """
            UPDATE job.reconciliation r SET state = 'running', lease_number = r.lease_number + 1, lease_expires = @expires, attempts = r.attempts + 1,
              started_at = coalesce(r.started_at, @now)
            FROM job.job j
            WHERE j.id = r.job_id AND r.job_id = (
              SELECT q.job_id FROM job.reconciliation q JOIN job.job k ON k.id = q.job_id
              WHERE k.state = 'complete' AND k.expires_at > @now
                AND (q.state = 'queued' OR (q.state = 'running' AND q.lease_expires <= @now AND q.attempts < @attempts))
              ORDER BY q.queued_at LIMIT 1 FOR UPDATE OF q SKIP LOCKED)
            RETURNING r.job_id AS Job, r.run AS Run, r.lease_number AS Number, j.bundle_id AS BundleId, j.qp_status AS QpStatus, r.published_as_of AS PublishedAsOf, r.lease_expires AS Expires
            """,
            new { now, expires = now + length, attempts },
            transaction);
        if (lease is not null)
        {
            await connection.ExecuteAsync("DELETE FROM job.reconciliation_line WHERE job_id = @Job", new { lease.Job }, transaction, commandTimeout: 0);
            var (files, earlier) = await connection.QuerySingleAsync<(int[]? Files, bool Earlier)>("SELECT claim_files, provisional FROM job.job WHERE id = @Job", new { lease.Job }, transaction);
            lease = lease with { ClaimFiles = files, EarlierRates = earlier };
        }

        await transaction.CommitAsync();
        return lease;
    }

    /// <summary>Extends a lease that still holds; false when it was lost, expired or the reconciliation ended.</summary>
    public static async Task<bool> RenewAsync(NpgsqlConnection connection, ReconciliationLease lease, DateTimeOffset now, TimeSpan length) =>
        await connection.ExecuteAsync(
            """
            UPDATE job.reconciliation SET lease_expires = @expires
            WHERE job_id = @Job AND run = @Run AND lease_number = @Number AND state = 'running' AND lease_expires > @now
              AND EXISTS (SELECT FROM job.job WHERE id = @Job AND expires_at > @now)
            """,
            new { lease.Job, lease.Run, lease.Number, now, expires = now + length }) == 1;

    /// <summary>Rows are numbered from here while the report is made, clear of the order they get when it is complete.</summary>
    private const int Unordered = 1_000_000_000;

    /// <summary>
    /// The order of a report (RCN-05): the lines paid less or more than estimated or denied, the most
    /// money first: the difference in payment, or else in the allowed amount, or a denied line's charge; then those not compared; then those that match. Each group is otherwise in the job's order.
    /// </summary>
    private const string OrderSql =
        $"""
        UPDATE job.reconciliation_line l SET row_number = o.place
        FROM (
          SELECT row_number AS stored, (row_number() OVER (ORDER BY
              CASE WHEN status IN ('{ReasonCodes.PotentialUnderpayment}', '{ReasonCodes.PotentialOverpayment}', '{ReasonCodes.Denied}') THEN 0
                WHEN status = '{ReasonCodes.NeedsReview}' THEN 1 WHEN status = '{ReasonCodes.NoComparableEstimate}' THEN 2
                WHEN status = '{ReasonCodes.Unmatched}' THEN 3 ELSE 4 END,
              CASE WHEN status = '{ReasonCodes.Denied}' THEN charge ELSE abs(coalesce(payment_difference, allowed_difference)) END DESC NULLS LAST, row_number))::int AS place
          FROM job.reconciliation_line WHERE job_id = @Job) o
        WHERE l.job_id = @Job AND l.row_number = o.stored
        """;

    /// <summary>
    /// Stores report rows under the lease, numbered after <paramref name="after"/>, in one transaction that first checks
    /// the lease is current, unexpired and the reconciliation still running (BULK-10); otherwise nothing is written. The
    /// last rows put the report in order, and nothing reads it before.
    /// </summary>
    public static async Task<bool> PublishAsync(NpgsqlConnection connection, ReconciliationLease lease, int after, IReadOnlyList<ReconciliationRowToStore> rows, DateTimeOffset now, bool complete)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        var holds = await connection.ExecuteScalarAsync<bool>(
            """
            SELECT EXISTS (
              SELECT FROM job.reconciliation
              WHERE job_id = @Job AND run = @Run AND lease_number = @Number AND state = 'running' AND lease_expires > @now
                AND EXISTS (SELECT FROM job.job WHERE id = @Job AND expires_at > @now) FOR UPDATE)
            """,
            new { lease.Job, lease.Run, lease.Number, now },
            transaction);
        if (!holds)
        {
            return false;
        }

        await connection.ExecuteAsync(
            """
            INSERT INTO job.reconciliation_line (job_id, row_number, kind, status, result, code, service_date, payment_difference, allowed_difference, charge)
            VALUES (@Job, @Row, @Kind, @Status, @Result::jsonb, @Code, @ServiceDate, @PaymentDifference, @AllowedDifference, @Charge)
            """,
            rows.Select((r, i) => new { lease.Job, Row = Unordered + after + i + 1, r.Kind, r.Status, r.Result, r.Code, r.ServiceDate, r.PaymentDifference, r.AllowedDifference, r.Charge }),
            transaction);
        if (complete)
        {
            await connection.ExecuteAsync(OrderSql, new { lease.Job }, transaction, commandTimeout: 0);
            await connection.ExecuteAsync(
                "UPDATE job.reconciliation SET state = 'complete', finished_at = @now, lease_expires = NULL WHERE job_id = @Job", new { lease.Job, now }, transaction);
        }

        await transaction.CommitAsync();
        return true;
    }

    /// <summary>
    /// How many priced claims, skipped claims and remittance claims share each control number (RCN-02: a match must be
    /// certain), counting only files whose reading finished: one still being read, refused or found to repeat another is
    /// not counted.
    /// </summary>
    public static async Task<ControlNumberCounts> ControlNumbersAsync(NpgsqlConnection connection, Guid job)
    {
        using var grid = await connection.QueryMultipleAsync(
            """
            SELECT control_number, count(DISTINCT claim)::int FROM job.job_input WHERE job_id = @job AND control_number IS NOT NULL GROUP BY control_number;
            SELECT control_number, position, reason FROM job.job_skipped WHERE job_id = @job AND control_number IS NOT NULL ORDER BY claim;
            SELECT c.control_number, count(*)::int FROM job.remittance_claim c JOIN job.remittance_file f ON f.job_id = c.job_id AND f.file = c.file
            WHERE c.job_id = @job AND c.fields IS NOT NULL AND f.digest IS NOT NULL GROUP BY c.control_number;
            SELECT c.control_number, c.file, c.claim, c.fields->>'status', (c.fields->>'charge')::numeric, (c.fields->>'paid')::date
            FROM job.remittance_claim c JOIN job.remittance_file f ON f.job_id = c.job_id AND f.file = c.file
            WHERE c.job_id = @job AND c.fields IS NOT NULL AND f.digest IS NOT NULL AND c.control_number IN (
              SELECT r.control_number FROM job.remittance_claim r JOIN job.remittance_file g ON g.job_id = r.job_id AND g.file = r.file
              WHERE r.job_id = @job AND g.digest IS NOT NULL AND r.fields->>'status' = @reversal);
            SELECT c.control_number, c.skipped->>'position', c.skipped->>'reason' FROM job.remittance_claim c JOIN job.remittance_file f ON f.job_id = c.job_id AND f.file = c.file
            WHERE c.job_id = @job AND c.skipped IS NOT NULL AND c.control_number IS NOT NULL AND f.digest IS NOT NULL ORDER BY c.file, c.claim;
            """,
            new { job, reversal = RemittanceClaim.Reversal });
        var claims = (await grid.ReadAsync<(string Number, int Count)>()).ToDictionary(c => c.Number, c => c.Count, StringComparer.Ordinal);
        var skipped = await SkippedAsync();
        var remittances = (await grid.ReadAsync<(string Number, int Count)>()).ToDictionary(c => c.Number, c => c.Count, StringComparer.Ordinal);
        var takenBack = (await grid.ReadAsync<(string Number, int File, int Claim, string Status, decimal Charge, DateOnly? Paid)>()).GroupBy(c => c.Number, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<PaidClaim>)[.. g.Select(c => new PaidClaim(c.File, c.Claim, c.Status, c.Charge, c.Paid))], StringComparer.Ordinal);
        return new ControlNumberCounts(claims, skipped, remittances, takenBack, await SkippedAsync());

        async Task<Dictionary<string, SkippedNumber>> SkippedAsync() =>
            (await grid.ReadAsync<(string Number, string Position, string Reason)>()).GroupBy(s => s.Number, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => new SkippedNumber(g.Count(), g.First().Position, g.First().Reason), StringComparer.Ordinal);
    }

    /// <summary>The remittance claims with these control numbers, from files whose reading finished.</summary>
    public static async Task<IReadOnlyList<StoredRemittance>> RemittancesAsync(NpgsqlConnection connection, Guid job, IReadOnlyCollection<string> controlNumbers) =>
        [.. (await connection.QueryAsync<(int File, int Claim, string? ControlNumber, string? Fields, string? Skipped)>(
            """
            SELECT c.file, c.claim, c.control_number, c.fields::text, c.skipped::text
            FROM job.remittance_claim c JOIN job.remittance_file f ON f.job_id = c.job_id AND f.file = c.file
            WHERE c.job_id = @job AND c.control_number = ANY(@controlNumbers) AND f.digest IS NOT NULL ORDER BY c.file, c.claim
            """,
            new { job, controlNumbers = controlNumbers.ToArray() })).Select(Stored)];

    /// <summary>Every remittance claim of the files whose reading finished, in file order, a page at a time after a cursor.</summary>
    public static async Task<IReadOnlyList<StoredRemittance>> AllRemittancesAsync(NpgsqlConnection connection, Guid job, (int File, int Claim) after, int count) =>
        [.. (await connection.QueryAsync<(int File, int Claim, string? ControlNumber, string? Fields, string? Skipped)>(
            """
            SELECT c.file, c.claim, c.control_number, c.fields::text, c.skipped::text
            FROM job.remittance_claim c JOIN job.remittance_file f ON f.job_id = c.job_id AND f.file = c.file
            WHERE c.job_id = @job AND (c.file, c.claim) > (@file, @claim) AND f.digest IS NOT NULL ORDER BY c.file, c.claim LIMIT @count
            """,
            new { job, file = after.File, claim = after.Claim, count })).Select(Stored)];

    /// <summary>Report rows in the report's order (RCN-05), filtered by status and kind, a page at a time after a row number.</summary>
    public static async Task<IReadOnlyList<(int Row, string Result)>> LinesAsync(NpgsqlConnection connection, Guid job, int after, int count, string? status, string? kind, string? code, bool levelOne) =>
        [.. await connection.QueryAsync<(int, string)>(LinesSql, new { job, after, count, status, kind, code, levelOne })];

    /// <summary>
    /// Whether a stored row compared a line priced with a Level I code or modifier: while exports do not serve CPT
    /// content (<c>@levelOne</c> false), it is served with no comparable estimate, as if the line had been held (CPT-10).
    /// </summary>
    private const string Hidden = "(NOT @levelOne AND level_one)";

    /// <summary>
    /// A page of report rows, filtered by status or kind through their indexes (DB-03, ReconciliationPlanTests). The
    /// status a row is served with decides: a hidden row matches only no_comparable_estimate. PostgreSQL plans each
    /// query with its values, so while exports serve Level I content the hidden test drops out of the plan.
    /// </summary>
    public const string LinesSql =
        $"""
        SELECT row_number, result::text FROM job.reconciliation_line
        WHERE job_id = @job AND row_number > @after AND (@kind::text IS NULL OR kind = @kind) AND (@code::text IS NULL OR code = @code)
          AND (@status::text IS NULL OR (status = @status AND NOT {Hidden})
            OR (NOT @levelOne AND @status = '{ReasonCodes.NoComparableEstimate}' AND {Hidden}))
        ORDER BY row_number LIMIT @count
        """;

    /// <summary>Counts and sums of report rows by kind and status; a hidden row counts, and adds nothing to the sums.</summary>
    public static async Task<IReadOnlyList<ReconciliationCount>> CountsAsync(NpgsqlConnection connection, Guid job, bool levelOne) =>
        [.. await connection.QueryAsync<ReconciliationCount>(
            $"""
            SELECT kind AS Kind, CASE WHEN {Hidden} THEN '{ReasonCodes.NoComparableEstimate}' ELSE status END AS Status, count(*)::int AS Lines,
              sum(payment_difference) FILTER (WHERE NOT {Hidden}) AS PaymentDifference, (count(payment_difference) FILTER (WHERE NOT {Hidden}))::int AS PaymentLines,
              sum(allowed_difference) FILTER (WHERE NOT {Hidden}) AS AllowedDifference, (count(allowed_difference) FILTER (WHERE NOT {Hidden}))::int AS AllowedLines,
              sum(charge) FILTER (WHERE NOT {Hidden}) AS Charge
            FROM job.reconciliation_line WHERE job_id = @job GROUP BY 1, 2 ORDER BY 1, 2
            """,
            new { job, levelOne })];

    /// <summary>What each code's rows come to, by status, for every code with a line paid less or more than estimated, or denied (RCN-05).</summary>
    public static async Task<IReadOnlyList<ReconciliationCodeCount>> CodesAsync(NpgsqlConnection connection, Guid job, bool levelOne) =>
        [.. await connection.QueryAsync<ReconciliationCodeCount>(
            $"""
            SELECT code AS Code, max(service_date) AS LatestService,
              kind AS Kind, CASE WHEN {Hidden} THEN '{ReasonCodes.NoComparableEstimate}' ELSE status END AS Status, count(*)::int AS Lines,
              sum(payment_difference) FILTER (WHERE NOT {Hidden}) AS PaymentDifference, (count(payment_difference) FILTER (WHERE NOT {Hidden}))::int AS PaymentLines,
              sum(allowed_difference) FILTER (WHERE NOT {Hidden}) AS AllowedDifference, (count(allowed_difference) FILTER (WHERE NOT {Hidden}))::int AS AllowedLines,
              sum(charge) FILTER (WHERE NOT {Hidden}) AS Charge
            FROM job.reconciliation_line
            WHERE job_id = @job AND code IN (
              SELECT code FROM job.reconciliation_line
              WHERE job_id = @job AND status IN ('{ReasonCodes.PotentialUnderpayment}', '{ReasonCodes.PotentialOverpayment}', '{ReasonCodes.Denied}') AND NOT {Hidden})
            GROUP BY code, 3, 4 ORDER BY code, 3, 4
            """,
            new { job, levelOne })];

    /// <summary>Every report row in order, for downloads; streamed a page at a time.</summary>
    public static async IAsyncEnumerable<string> AllLinesAsync(NpgsqlConnection connection, Guid job, bool levelOne)
    {
        var after = 0;
        while (true)
        {
            var page = await LinesAsync(connection, job, after, 500, null, null, null, levelOne);
            foreach (var row in page)
            {
                yield return row.Result;
            }

            if (page.Count < 500)
            {
                yield break;
            }

            after = page[^1].Row;
        }
    }

    /// <summary>Why a reconciliation of a job whose pricing failed ends at once, for its owner.</summary>
    public const string JobFailed = "The job failed before it was priced, so nothing was compared. Upload the 837 file again and attach the 835 to the new job.";

    /// <summary>
    /// Queues the job's reconciliation, or, when the job failed and so will never be priced, fails it with
    /// <see cref="JobFailed"/> (RCN-01).
    /// </summary>
    private static async Task QueueAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid job, DateOnly? publishedAsOf, bool keepCutoff, DateTimeOffset now)
    {
        // A new lease number ends any worker's hold on the earlier run, so nothing more of it is written (BULK-10).
        await connection.ExecuteAsync(
            $"""
            INSERT INTO job.reconciliation (job_id, state, published_as_of, queued_at) VALUES (@job, 'queued', @publishedAsOf, @now)
            ON CONFLICT (job_id) DO UPDATE SET state = 'queued', queued_at = @now, started_at = NULL, finished_at = NULL, failure = NULL,
              attempts = 0, lease_number = job.reconciliation.lease_number + 1, lease_expires = NULL
              {(keepCutoff ? string.Empty : ", published_as_of = @publishedAsOf")}
            """,
            new { job, publishedAsOf, now },
            transaction);
        await connection.ExecuteAsync("DELETE FROM job.reconciliation_line WHERE job_id = @job", new { job }, transaction, commandTimeout: 0);
        await connection.ExecuteAsync(
            """
            UPDATE job.reconciliation r SET state = 'failed', finished_at = @now, failure = @failure
            FROM job.job j WHERE j.id = r.job_id AND r.job_id = @job AND j.state = 'failed'
            """,
            new { job, now, failure = JobFailed },
            transaction);
    }

    private static StoredRemittance Stored((int File, int Claim, string? ControlNumber, string? Fields, string? Skipped) row) => new(
        row.File,
        row.Claim,
        row.ControlNumber,
        row.Fields is null ? null : JsonSerializer.Deserialize<RemittanceClaim>(row.Fields, JobStore.Json),
        row.Skipped is null ? null : JsonSerializer.Deserialize<RemittanceSkipped>(row.Skipped, JobStore.Json));
}
