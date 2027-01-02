using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BreakingB.Admin;
using BreakingB.Api.Hosting;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Jobs;
using BreakingB.Bulk.Pricing;
using BreakingB.Bulk.Reading;
using BreakingB.Bulk.Results;
using BreakingB.Identity;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace BreakingB.Api.Endpoints;

/// <summary>
/// Bulk jobs over REST (BULK-01, BULK-09, BULK-11): each identity reaches only its own jobs, and every answer is
/// <c>no-store</c>, since inputs and results may hold PHI (BULK-05).
/// </summary>
public static class JobEndpoints
{
    public const string Path = "/api/v1/jobs";

    /// <summary>The most lines a results page holds.</summary>
    public const int MostPerPage = 500;

    /// <summary>The most claims a review page or one review edit holds.</summary>
    public const int MostClaimsPerPage = 100;

    /// <summary>The longest text a reviewed field may hold; every real value is far shorter.</summary>
    /// <summary>Whether a request is an upload, which has its own body limit (BULK-03).</summary>
    public static bool IsUpload(HttpRequest request) =>
        HttpMethods.IsPost(request.Method) && (request.Path.Equals(Path, StringComparison.OrdinalIgnoreCase) || ReconciliationEndpoints.IsRemittance(request.Path));

    /// <summary>The media types an upload may declare; the file is read by its content, never by its type (SEC-04).</summary>
    public static readonly string[] UploadTypes = ["application/edi-x12", "application/octet-stream", "text/csv", "text/plain"];

    /// <summary>An upload whose declared media type is not one of <see cref="UploadTypes"/>, which routing leaves unmatched.</summary>
    public static IResult UnsupportedType() => TypedResults.Problem(
        title: "Unsupported media type",
        detail: $"Send the file as {string.Join(", ", UploadTypes)}.",
        statusCode: StatusCodes.Status415UnsupportedMediaType,
        type: "/problems/unsupported-media-type");

    public static void MapJobs(this WebApplication app)
    {
        var jobs = app.MapGroup(Path)
            .RequireAuthorization(Policies.Jobs)
            .WithTags("Batch jobs")
            .AddEndpointFilter(ApiEndpoints.Guard)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        jobs.MapPost(string.Empty, UploadAsync).AddEndpointFilter(ApiEndpoints.Limit(LimitKind.Creations))
            .Accepts<Stream>(UploadTypes[0], UploadTypes[1..])
            .Produces<JobBody>(StatusCodes.Status202Accepted).Produces<JobBody>()
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Upload a CSV batch, an 837P file or an 837I outpatient file as a job")
            .WithDescription(
                "The body is the file itself, streamed: at most 100 MB and 50,000 claims. Several 837P files, or several 837I files, can be sent one after another in one body, so an 835 that answers them all is compared in one job. It is read once and never stored; only the pricing inputs are kept. "
                + "With priceAll, the job is queued at once, unless it is an 837I file with CCNs to confirm; otherwise it waits in review. Accepts an Idempotency-Key header: an identical retry returns the same job, "
                + "the key with other options or other bytes gets 422. A file that cannot be read gets 422, with the reason.");
        jobs.MapGet(string.Empty, ListAsync).WithSummary("Your jobs, newest first");
        jobs.MapGet("/{id:guid}", GetAsync).ProducesProblem(StatusCodes.Status404NotFound).WithSummary("A job's state and progress");
        jobs.MapPatch("/{id:guid}", ReviewAsync).Produces<JobBody>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Save review edits, or price all")
            .WithDescription("While the job is in review: each edited field keeps the value first read, and the line is checked again. priceAll queues the job with the data in use now. qpStatus is sent alone, also once the job is priced: it is then priced again with the same data, and its payments are compared again.");
        jobs.MapDelete("/{id:guid}", DeleteAsync).ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Delete job: its inputs and results go at once, and pricing stops");
        jobs.MapGet("/{id:guid}/claims", ClaimsAsync).Produces<JobClaimsBody>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The claims read, a page at a time, with each line's flag");
        jobs.MapGet("/{id:guid}/skipped", SkippedAsync).Produces<JobSkippedBody>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Claims that could not be used, by position and reason, a page at a time");
        jobs.MapGet("/{id:guid}/skipped.csv", SkippedCsvAsync)
            .Produces<string>(StatusCodes.Status200OK, "text/csv").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Every skipped claim as CSV, by position and reason");
        jobs.MapGet("/{id:guid}/summary", SummaryAsync).ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Counts by status, reason code and charge review, and totals by payment system and date basis");
        jobs.MapGet("/{id:guid}/results", ResultsAsync).Produces<JobResultsBody>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Result lines, flagged claims first, a page at a time")
            .WithDescription("Send next from one page as after to get the next. Lines carry no trace here; the JSON and NDJSON downloads do on request.");
        jobs.MapGet("/{id:guid}/results.csv", (Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock) =>
                DownloadAsync(id, context, database, clock, "results.csv", "text/csv; charset=utf-8", (results, _, output, ct) => ResultFiles.WriteCsvAsync(results, output, ct)))
            .Produces<string>(StatusCodes.Status200OK, "text/csv").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Line items as CSV, values escaped so spreadsheets do not run them as formulas");
        jobs.MapGet("/{id:guid}/summary.csv", SummaryCsvAsync)
            .Produces<string>(StatusCodes.Status200OK, "text/csv").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("The summary as CSV, to go with results.csv");
        jobs.MapGet("/{id:guid}/results.json", (Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock, [FromQuery] bool? trace) =>
                DownloadAsync(id, context, database, clock, "results.json", "application/json", (results, summary, output, ct) => ResultFiles.WriteJsonAsync(summary, results, output, trace == true, ct), trace == true))
            .Produces<string>(StatusCodes.Status200OK, "application/json").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("The full result as JSON: the summary and every line, with traces when trace=true");
        jobs.MapGet("/{id:guid}/results.ndjson", (Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock, [FromQuery] bool? trace) =>
                DownloadAsync(id, context, database, clock, "results.ndjson", "application/x-ndjson", (results, _, output, ct) => ResultFiles.WriteNdjsonAsync(results, output, trace == true, ct), trace == true))
            .Produces<string>(StatusCodes.Status200OK, "application/x-ndjson").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("One line per row as newline-delimited JSON, with traces when trace=true");
        jobs.MapReconciliation();

        app.MapGet(AdminEndpoints.Path + "/jobs", HealthAsync)
            .RequireAuthorization(Policies.Admin)
            .WithMetadata(new ChannelMetadata(Channel.WebApp))
            .WithTags("Administration")
            .AddEndpointFilter(ApiEndpoints.Guard)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Job health for every owner: state, timing, counts and failure reasons, never inputs or results (BULK-09)");
    }

    private static async Task<IResult> UploadAsync(
        HttpContext context, Intake intake, IdempotencyKeys keys, InstanceGates gates, NpgsqlDataSource database, Snapshots snapshots, TimeProvider clock,
        [FromQuery][Description("Queue the job at once, without review. An 837I file whose CCNs were suggested from the billing provider's NPI waits in review all the same, for the user to confirm them.")] bool? priceAll,
        [FromQuery][Description("Price a line as of a reference date when its own date cannot be priced (ENG-12).")] bool? provisional,
        [FromQuery][Description("When the body holds several 837 files one after another, the size of each in bytes, in order, so positions, refusals and results name the right file. Without them, each interchange counts as a file.")] long[]? fileSize,
        [FromQuery][Description("Whether the clinicians who bill the claims are qualifying Alternative Payment Model (APM) participants, from 2026 (ADJ-10), which no file says: unknown (the default, which prices both), qp or notQp.")] string? qpStatus,
        [FromHeader(Name = "Idempotency-Key")][Description("1 to 255 characters. Send the same key only to retry the same upload.")] string? key)
    {
        // A compressed body is never expanded, so no small upload can grow past the limits (SEC-04).
        if (context.Request.Headers.ContentEncoding is { Count: > 0 } encoding && encoding.Any(e => !string.Equals(e, "identity", StringComparison.OrdinalIgnoreCase)))
        {
            return TypedResults.Problem(
                title: "Unsupported media type", detail: "Send the file uncompressed, without a Content-Encoding.",
                statusCode: StatusCodes.Status415UnsupportedMediaType, type: "/problems/unsupported-media-type");
        }

        snapshots.RequireLoaded();
        var caller = Caller.From(context.User);
        if (fileSize?.Any(s => s < 1) == true)
        {
            return Problems.Invalid([new FieldError("fileSize", "Give the size of each file in bytes, 1 or more.")]);
        }

        if (qpStatus is not (null or "unknown" or "qp" or "notQp"))
        {
            return Problems.Invalid([new FieldError("qpStatus", "Enter unknown, qp or notQp, or leave it out.")]);
        }

        var options = new UploadOptions(priceAll == true, provisional == true, fileSize, qpStatus is "unknown" ? null : qpStatus);
        if (key is { Length: > 255 } or { Length: 0 })
        {
            return Problems.Invalid([new FieldError("Idempotency-Key", "Use a key of 1 to 255 characters.")]);
        }

        var attempt = Guid.Empty;
        if (key is not null)
        {
            // The key's fingerprint covers the options only: the bytes are compared with the job's own keyed digest,
            // so nothing derived from an upload is kept outside its job (ADR 0009).
            var fingerprint = IdempotencyKeys.Fingerprint("POST", Path, Encoding.UTF8.GetBytes($"priceAll={options.PriceAll};provisional={options.Provisional};fileSize={string.Join(',', fileSize ?? [])};qpStatus={options.QpStatus}"));
            var claim = await keys.ClaimAsync(caller.Id, key, fingerprint, await RetentionAsync(database), context.RequestAborted);
            switch (claim.State)
            {
                case KeyState.InProgress:
                    return Problems.WithRetry(context, claim.RetryAfter!.Value, StatusCodes.Status409Conflict, "/problems/request-in-progress", "Request in progress", "The first upload with this key has not finished.");
                case KeyState.Mismatch:
                    return KeyReused();
                case KeyState.Done:
                    return await ReplayAsync(Guid.Parse(claim.Location!.Split('/')[^1]));
            }

            attempt = claim.Attempt;
        }

        IntakeResult made;
        try
        {
            var levelOne = await gates.ServesLevelOneAsync(caller, context.RequestAborted);
            made = await intake.ReadAsync(
                context.Request.Body, caller.Id, options, levelOne, await RetentionAsync(database),
                key is null ? null : () => keys.ExtendAsync(caller.Id, key, attempt),
                key is null ? null : (connection, transaction, job) => IdempotencyKeys.CompleteAsync(connection, transaction, caller.Id, key, attempt, $"{Path}/{job}"),
                UploadLimits.Standard, context.RequestAborted);
        }
        catch
        {
            if (key is not null)
            {
                await keys.ReleaseAsync(caller.Id, key, attempt);
            }

            throw;
        }

        if (made.State == "superseded")
        {
            // This upload's reservation lapsed and a retry with the key took it: that retry's job is the one kept.
            return Problems.WithRetry(
                context, TimeSpan.FromSeconds(1), StatusCodes.Status409Conflict, "/problems/request-in-progress", "Request in progress",
                "Another upload with this key took over while this one was read. Send it again to get that upload's job.");
        }

        await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
        if (made.State == "deleted" || await JobStore.FindAsync(connection, made.Job, caller.Id, clock.GetUtcNow()) is not { } job)
        {
            // The job was deleted while its file was read: nothing is kept, and the key is free for the upload again.
            if (key is not null)
            {
                await keys.ReleaseAsync(caller.Id, key, attempt);
            }

            return TypedResults.Problem(
                title: "Job deleted", detail: "The job was deleted while its file was read. Upload the file again.",
                statusCode: StatusCodes.Status404NotFound, type: "/problems/job-gone");
        }

        var location = $"{Path}/{made.Job}";
        context.Response.Headers.Location = location;
        if (made.State == "rejected")
        {
            // A file that cannot be read made nothing to return: the key is free for the fixed file.
            if (key is not null)
            {
                await keys.ReleaseAsync(caller.Id, key, attempt);
            }

            return TypedResults.Problem(
                title: "The file cannot be read",
                detail: job.Rejection,
                statusCode: StatusCodes.Status422UnprocessableEntity,
                type: "/problems/upload-rejected",
                extensions: new Dictionary<string, object?> { ["job"] = made.Job });
        }

        if (made.State == "queued")
        {
            context.Response.Headers.RetryAfter = "5";
        }

        return TypedResults.Accepted(location, JobBody.Of(job));

        // A retry with the key returns the job when its bytes match the first upload's, read to the end the same way.
        async Task<IResult> ReplayAsync(Guid id)
        {
            await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
            if (await JobStore.UploadDigestAsync(connection, id, caller.Id) is not var (uploadKey, digest)
                || await JobStore.FindAsync(connection, id, caller.Id, clock.GetUtcNow()) is not { } job)
            {
                return TypedResults.Problem(
                    title: "Job deleted", detail: "The job this key made was deleted or has expired. Upload with a new key.",
                    statusCode: StatusCodes.Status404NotFound, type: "/problems/job-gone");
            }

            byte[] retried;
            try
            {
                retried = await Intake.DigestAsync(context.Request.Body, uploadKey, UploadLimits.Standard.MostBytes, context.RequestAborted);
            }
            catch (UploadRejectedException)
            {
                return KeyReused();
            }

            if (digest is null || !CryptographicOperations.FixedTimeEquals(retried, digest))
            {
                return KeyReused();
            }

            context.Response.Headers.Location = $"{Path}/{id}";
            return TypedResults.Ok(JobBody.Of(job));
        }
    }

    private static ProblemHttpResult KeyReused() => TypedResults.Problem(
        title: "Key reused", detail: "This idempotency key was used for a different upload.",
        statusCode: StatusCodes.Status422UnprocessableEntity, type: "/problems/key-reused");

    private static async Task<TimeSpan> RetentionAsync(NpgsqlDataSource database)
    {
        await using var connection = await database.OpenConnectionAsync();
        return TimeSpan.FromHours((await Settings.ReadAsync<RetentionSettings>(connection, RetentionSettings.Key)).BulkJobHours);
    }

    private static async Task<Ok<JobListBody>> ListAsync(HttpContext context, NpgsqlDataSource database, TimeProvider clock)
    {
        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        var jobs = await JobStore.ListAsync(connection, Caller.From(context.User).Id, clock.GetUtcNow());
        return TypedResults.Ok(new JobListBody([.. jobs.Select(JobBody.Of)]));
    }

    private static async Task<Results<Ok<JobBody>, NotFound>> GetAsync(Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock)
    {
        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        if (await JobStore.FindAsync(connection, id, Caller.From(context.User).Id, clock.GetUtcNow()) is not { } job)
        {
            return TypedResults.NotFound();
        }

        if (job.State is "queued" or "running")
        {
            context.Response.Headers.RetryAfter = "5";
        }

        return TypedResults.Ok(JobBody.Of(job));
    }

    // Whether the claims' clinicians are qualifying APM participants (ADJ-10): neither file says it, and it is often known, or
    // asked for, only once the payment is there.
    private static async Task<IResult> AnswerAsync(Guid id, JobReviewBody body, HttpContext context, NpgsqlDataSource database, TimeProvider clock)
    {
        if (body.QpStatus is not ("unknown" or "qp" or "notQp") || body.Claims is { Count: > 0 } || body.PriceAll == true)
        {
            return Problems.Invalid([new FieldError("qpStatus", "Enter unknown, qp or notQp, without claims or priceAll.")]);
        }

        var caller = Caller.From(context.User);
        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        if (await JobStore.FindAsync(connection, id, caller.Id, clock.GetUtcNow()) is null)
        {
            return TypedResults.NotFound();
        }

        var saved = await JobStore.AnswerAsync(connection, id, caller.Id, body.QpStatus == "unknown" ? null : body.QpStatus, clock.GetUtcNow());
        if (await JobStore.FindAsync(connection, id, caller.Id, clock.GetUtcNow()) is not { } job)
        {
            return TypedResults.NotFound();
        }

        if (!saved)
        {
            return TypedResults.Problem(
                title: "The answer was not saved", detail: job.State is "validating" or "running" ? "The job is being priced. Try again once it is complete." : "This job has no prices, so there is nothing to answer for.",
                statusCode: StatusCodes.Status409Conflict, type: "/problems/job-not-complete");
        }

        if (job.State == "queued")
        {
            context.Response.Headers.RetryAfter = "5";
        }

        return TypedResults.Ok(JobBody.Of(job));
    }

    private static async Task<IResult> ReviewAsync(
        Guid id, JobReviewBody body, HttpContext context, NpgsqlDataSource database, PricingService pricing, InstanceGates gates, Snapshots snapshots, TimeProvider clock)
    {
        if (body.QpStatus is not null)
        {
            return await AnswerAsync(id, body, context, database, clock);
        }

        if (body.PriceAll == true)
        {
            snapshots.RequireLoaded();
        }

        var caller = Caller.From(context.User);
        var claims = body.Claims ?? [];
        if (claims.Count > MostClaimsPerPage || claims.Sum(c => c.Lines.Count) > MostClaimsPerPage * UploadLimits.Standard.MostLinesPerClaim)
        {
            return Problems.Invalid([new FieldError("claims", $"Edit at most {MostClaimsPerPage} claims at once.")]);
        }

        var errors = claims.SelectMany((c, i) => c.Lines.SelectMany((l, j) => Problem(l.Fields, $"claims[{i}].lines[{j}].fields"))).ToList();

        // One hospital bills an 837I claim, which the OPPS prices as a whole, so its lines name one CCN or none (EDI-02). The
        // lines an edit leaves out count too, when it is saved.
        errors.AddRange(claims.Select((c, i) => (Claim: c, Index: i))
            .Where(c => c.Claim.Lines.Select(l => l.Fields.Ccn?.Trim().ToUpperInvariant()).Distinct().Count() > 1)
            .Select(c => TwoHospitals(c.Index)));
        if (errors.Count > 0)
        {
            return Problems.Invalid(errors);
        }

        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        if (await JobStore.FindAsync(connection, id, caller.Id, clock.GetUtcNow()) is not { } job)
        {
            return TypedResults.NotFound();
        }

        if (job.State != "review")
        {
            return NotInReview(job.State);
        }

        var stored = new Dictionary<int, (ClaimPlaces Claim, IReadOnlyDictionary<int, (LineFields Fields, LineFields Read, LinePlaces? Places, LineFlag? Restriction)> Lines)?>();
        foreach (var claim in claims.Where(c => job.Format != "csv").DistinctBy(c => c.Claim))
        {
            stored[claim.Claim] = await JobStore.PlacesAsync(connection, id, claim.Claim);
        }

        var levelOne = await gates.ServesLevelOneAsync(caller, context.RequestAborted);
        var edits = new List<(int Claim, int Line, LineFields Fields, LineFlag? Flag)>();
        foreach (var claim in claims)
        {
            // An 837 line is located again for its payment system from the ZIP codes kept for its claim (ADR 0027),
            // unless the reviewer typed a ZIP code or state other than the one read, so an edit sent again keeps it. An
            // 837P line takes its physician setting again from its place of service, date and modifiers, as reading it
            // did. An 837I line keeps its setting, and takes the CCN the edit gives, as every other field: the one
            // matched, another, or none (EDI-02). A line that cannot be priced as it was read stays so, whatever the
            // edit (EDI-07).
            var kept = stored.GetValueOrDefault(claim.Claim);
            var lines = claim.Lines.Select(l => kept?.Lines.TryGetValue(l.Line, out var stored) == true
                ? new ReadLine(
                    l.Line,
                    l.Fields with
                    {
                        CountsMinutes = stored.Fields.CountsMinutes,
                        Days = stored.Fields.Days,
                        PlaceOfService = stored.Fields.PlaceOfService,
                        ProviderType = stored.Fields.ProviderType,
                        ProviderTypeUnread = stored.Fields.ProviderTypeUnread,
                        MedicareSecondary = stored.Fields.MedicareSecondary,
                        Setting = JobLines.SettingOf(stored.Fields, l.Fields),
                        PaidAtCost = stored.Fields.PaidAtCost,
                        Ccn = stored.Fields.Setting == Engine.OppsSystem.Setting ? l.Fields.Ccn : null,
                    },
                    stored.Restriction,
                    stored.Places)
                : new ReadLine(l.Line, l.Fields with { CountsMinutes = null, Days = null, ProviderType = null, ProviderTypeUnread = null, MedicareSecondary = null, Setting = null, PaidAtCost = null, Ccn = null })).ToList();
            var entered = kept is { } k
                ? lines.Where(l => (l.Fields.Zip ?? l.Fields.State) is not null && k.Lines.TryGetValue(l.Number, out var stored)
                    && (l.Fields.Zip != stored.Read.Zip || l.Fields.State != stored.Read.State)).Select(l => l.Number).ToHashSet()
                : null;
            var checkedLines = await JobLines.CheckAsync(pricing, lines, kept?.Claim, levelOne, entered, job.Provisional);
            edits.AddRange(lines.Select((l, i) => (claim.Claim, l.Number, checkedLines[i].Fields, checkedLines[i].Flag)));
        }

        // Every edit and the move to pricing are saved together, or none is.
        var saved = await JobStore.ReviewAsync(connection, id, caller.Id, edits, body.PriceAll == true, snapshots.Current?.Bundle, clock.GetUtcNow());
        if (!saved.InReview)
        {
            return NotInReview("changed");
        }

        if (saved.Missing is { } missing)
        {
            return TypedResults.Problem(
                title: "No such line", detail: $"Claim {missing} has no line with one of these numbers. Nothing was saved.",
                statusCode: StatusCodes.Status409Conflict, type: "/problems/job-not-in-review");
        }

        if (saved.Split is { } split)
        {
            return Problems.Invalid([TwoHospitals(claims.ToList().FindIndex(c => c.Claim == split))]);
        }

        if (body.PriceAll == true)
        {
            context.Response.Headers.RetryAfter = "5";
        }

        return TypedResults.Ok(JobBody.Of((await JobStore.FindAsync(connection, id, caller.Id, clock.GetUtcNow()))!));
    }

    private static FieldError TwoHospitals(int claim) => new($"claims[{claim}].lines", "The lines of one claim are billed by one hospital: give them the same CCN.");

    private static ProblemHttpResult StillReading() => TypedResults.Problem(
        title: "Still reading", detail: "Skipped claims are listed once the whole file is read.",
        statusCode: StatusCodes.Status409Conflict, type: "/problems/job-not-read");

    private static ProblemHttpResult NotInReview(string state) => TypedResults.Problem(
        title: "Not in review", detail: $"Only a job in review can be edited or priced; this one is {state}.",
        statusCode: StatusCodes.Status409Conflict, type: "/problems/job-not-in-review");

    // Values a reviewer types follow the rules every channel shares, so one bad value is refused here rather than
    // stopping its whole claim when it is priced (EDI-07).
    private static IEnumerable<FieldError> Problem(LineFields? fields, string at)
    {
        if (fields is null)
        {
            yield return new FieldError(at, "Give the line's fields.");
            yield break;
        }

        foreach (var (field, message) in LineShapes.Problems(fields))
        {
            yield return new FieldError($"{at}.{field}", message);
        }
    }

    private static async Task<Results<NoContent, NotFound>> DeleteAsync(Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock, JobCleanup cleanup)
    {
        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        if (!await JobStore.DeleteAsync(connection, id, Caller.From(context.User).Id, clock.GetUtcNow()))
        {
            return TypedResults.NotFound();
        }

        cleanup.Wake();
        return TypedResults.NoContent();
    }

    /// <summary>A page of what was read with one more than the page holds, which says whether another page follows.</summary>
    internal static (IReadOnlyList<T> Rows, bool More) Page<T>(IReadOnlyList<T> read, int size) =>
        read.Count > size ? ([.. read.Take(size)], true) : (read, false);

    private static async Task<IResult> ClaimsAsync(
        Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock,
        [FromQuery][Description("The last claim number of the page before.")] int? after,
        [FromQuery][Description("Only claims with a flagged line.")] bool? flagged,
        [FromQuery][Description("Claims per page, 1 to 100; 100 when left out.")] int? count)
    {
        if (count is < 1 or > MostClaimsPerPage)
        {
            return Problems.Invalid([new FieldError("count", $"Ask for 1 to {MostClaimsPerPage} claims.")]);
        }

        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        if (await JobStore.FindAsync(connection, id, Caller.From(context.User).Id, clock.GetUtcNow()) is null)
        {
            return TypedResults.NotFound();
        }

        var size = count ?? MostClaimsPerPage;
        var rows = await JobStore.InputsAsync(connection, id, Math.Max(after ?? 0, 0), size + 1, flagged == true);
        var (claims, more) = Page(rows.GroupBy(r => r.Claim).Select(g => new JobClaimBody(
            g.Key, g.First().ControlNumber, [.. g.Select(r => new JobInputLine(r.Line, r.Fields, r.Original, r.Flag, r.Restriction ?? (JobLines.KeepsOut(r.Flag) ? r.Flag : r.Fields.PaidAtCost == true ? JobLines.HospitalsOwn : null)))])).ToList(), size);
        return TypedResults.Ok(new JobClaimsBody(claims, more ? claims[^1].Claim : null));
    }

    private static async Task<IResult> SkippedAsync(
        Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock,
        [FromQuery][Description("The last claim number of the page before.")] int? after,
        [FromQuery][Description("Claims per page, 1 to 100; 100 when left out.")] int? count,
        [FromQuery][Description("true for only the claims another insurer pays, false for only those that need a correction; both when left out.")] bool? otherInsurer)
    {
        if (count is < 1 or > MostClaimsPerPage)
        {
            return Problems.Invalid([new FieldError("count", $"Ask for 1 to {MostClaimsPerPage} claims.")]);
        }

        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        if (await JobStore.FindAsync(connection, id, Caller.From(context.User).Id, clock.GetUtcNow()) is not { } job)
        {
            return TypedResults.NotFound();
        }

        if (job.State == "validating")
        {
            return StillReading();
        }

        var size = count ?? MostClaimsPerPage;
        var (rows, more) = Page(await JobStore.SkippedAsync(connection, id, Math.Max(after ?? 0, 0), size + 1, otherInsurer), size);
        return TypedResults.Ok(new JobSkippedBody(rows, more ? rows[^1].Claim : null));
    }

    // Skipped claims are known once the file is read, so they download in review as well as once complete (BULK-02).
    private static async Task<IResult> SkippedCsvAsync(Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock)
    {
        await using (var connection = await database.OpenConnectionAsync(context.RequestAborted))
        {
            if (await JobStore.FindAsync(connection, id, Caller.From(context.User).Id, clock.GetUtcNow()) is not { } job)
            {
                return TypedResults.NotFound();
            }

            if (job.State == "validating")
            {
                return StillReading();
            }
        }

        return TypedResults.Stream(
            async output =>
            {
                await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
                await ResultFiles.WriteSkippedCsvAsync(after => JobStore.SkippedAsync(connection, id, after, 1000), output, context.RequestAborted);
            },
            "text/csv; charset=utf-8",
            $"job-{id}-skipped.csv");
    }

    private static async Task<Results<Ok<JobSummary>, NotFound>> SummaryAsync(Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock)
    {
        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        return await JobStore.FindAsync(connection, id, Caller.From(context.User).Id, clock.GetUtcNow()) is { } job
            ? TypedResults.Ok(JobSummary.Of(job, await JobStore.SummaryAsync(connection, id, await ExportsServeLevelOneAsync(connection, clock))))
            : TypedResults.NotFound();
    }

    private static async Task<IResult> ResultsAsync(
        Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock,
        [FromQuery][Description("The next value of the page before.")] string? after,
        [FromQuery][Description($"Lines per page, 1 to 500; 100 when left out.")] int? count,
        [FromQuery][Description("priced, provisional or unavailable.")] string? status,
        [FromQuery][Description("Only flagged lines, or only lines not flagged.")] bool? flagged,
        [FromQuery][Description("Only lines with this reason code.")] string? reason,
        [FromQuery][Description("Only lines that came to this: priced, provisional, denied, noAllowedAmount, paidAtCost or unavailable, as the summary counts them.")] string? outcome)
    {
        if (count is < 1 or > MostPerPage)
        {
            return Problems.Invalid([new FieldError("count", $"Ask for 1 to {MostPerPage} lines.")]);
        }

        (bool, int, int)? cursor = null;
        if (after is not null)
        {
            if (after.Split('.') is not [var f, var c, var l]
                || f is not ("0" or "1")
                || !int.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out var claim)
                || !int.TryParse(l, NumberStyles.None, CultureInfo.InvariantCulture, out var line))
            {
                return Problems.Invalid([new FieldError("after", "Send the next value a page returned.")]);
            }

            cursor = (f == "1", claim, line);
        }

        if (status is not (null or "priced" or "provisional" or "unavailable") || reason is { Length: > 64 })
        {
            return Problems.Invalid([new FieldError(status is null ? "reason" : "status", "Use a status or reason code this API returns.")]);
        }

        if (outcome is not (null or "priced" or "provisional" or "denied" or "noAllowedAmount" or "paidAtCost" or "unavailable"))
        {
            return Problems.Invalid([new FieldError("outcome", "Use an outcome the summary returns.")]);
        }

        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        if (await JobStore.FindAsync(connection, id, Caller.From(context.User).Id, clock.GetUtcNow()) is null)
        {
            return TypedResults.NotFound();
        }

        var size = count ?? 100;
        var levelOne = await ExportsServeLevelOneAsync(connection, clock);

        // Every page has the same number, so the first page says it; a filter that leaves nothing needs no search for it.
        long? total = cursor is null ? await JobStore.CountResultsAsync(connection, id, status, flagged, reason, outcome, levelOne) : null;
        var (rows, more) = total == 0 ? ([], false) : Page(await JobStore.ResultsAsync(connection, id, cursor, size + 1, status, flagged, reason, outcome, flaggedFirst: true, levelOne), size);
        var next = more ? $"{(rows[^1].Flagged ? 1 : 0)}.{rows[^1].Claim}.{rows[^1].Line}" : null;
        var lines = await new LineDescriptions(connection, levelOne).AddAsync([.. rows.Select(r => ResultFiles.WithoutTraces(ResultFiles.Served(ResultFiles.Read(r.Result), levelOne)))]);
        return TypedResults.Ok(new JobResultsBody(lines, next, total));
    }

    private static async Task<IResult> SummaryCsvAsync(Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock)
    {
        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        if (await JobStore.FindAsync(connection, id, Caller.From(context.User).Id, clock.GetUtcNow()) is not { } job)
        {
            return TypedResults.NotFound();
        }

        if (job.State != "complete")
        {
            return NotComplete(job.State);
        }

        var csv = ResultFiles.SummaryCsv(JobSummary.Of(job, await JobStore.SummaryAsync(connection, id, await ExportsServeLevelOneAsync(connection, clock))));
        return TypedResults.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", $"job-{id}-summary.csv");
    }

    // Downloads stream from the database a page at a time, and never change or delete anything (BULK-05).
    private static async Task<IResult> DownloadAsync(
        Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock, string name, string contentType,
        Func<IAsyncEnumerable<JobLineResult>, JobSummary, Stream, CancellationToken, Task> write, bool traces = false)
    {
        var owner = Caller.From(context.User).Id;
        JobSummary summary;
        bool levelOne;
        await using (var connection = await database.OpenConnectionAsync(context.RequestAborted))
        {
            if (await JobStore.FindAsync(connection, id, owner, clock.GetUtcNow()) is not { } job)
            {
                return TypedResults.NotFound();
            }

            if (job.State != "complete")
            {
                return NotComplete(job.State);
            }

            levelOne = await ExportsServeLevelOneAsync(connection, clock);
            summary = JobSummary.Of(job, await JobStore.SummaryAsync(connection, id, levelOne));
        }

        return TypedResults.Stream(
            async output =>
            {
                await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
                var descriptions = new LineDescriptions(connection, levelOne);
                await write(ResultFiles.Served(JobStore.AllResultsAsync(connection, id, traces), levelOne, descriptions.AddAsync), summary, output, context.RequestAborted);
            },
            contentType,
            $"job-{id}-{name}");
    }

    /// <summary>
    /// Whether exports serve CPT content now, read when results are served and not only when the job was priced, so
    /// turning exports off withholds Level I lines already priced (CPT-10).
    /// </summary>
    internal static async Task<bool> ExportsServeLevelOneAsync(NpgsqlConnection connection, TimeProvider clock) =>
        (await CptState.ReadAsync(connection, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))).Serving.Exports;

    internal static ProblemHttpResult NotComplete(string state) => TypedResults.Problem(
        title: "Not complete", detail: $"Downloads are ready when the job is complete; this one is {state}.",
        statusCode: StatusCodes.Status409Conflict, type: "/problems/job-not-complete");

    private static async Task<Ok<JobHealthBody>> HealthAsync(NpgsqlDataSource database, TimeProvider clock, HttpContext context)
    {
        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        var jobs = await JobStore.HealthAsync(connection, clock.GetUtcNow());
        return TypedResults.Ok(new JobHealthBody([.. jobs.Select(j => JobBody.Of(j) with { Rejection = j.Rejection is null ? null : "The file could not be read." })]));
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}

/// <summary>A job, as its owner sees it (BULK-01). Holds no value from the upload.</summary>
public sealed record JobBody(
    Guid Id,
    [property: Description("csv, 837p or 837i.")] string Format,
    [property: Description("validating, rejected, review, queued, running, complete or failed.")] string State,
    [property: Description("Whether lines are priced as of a reference date when their own date cannot be (ENG-12).")] bool Provisional,
    [property: Description("Whether the claims' clinicians are qualifying Alternative Payment Model (APM) participants (ADJ-10): qp or notQp as the upload or a later answer said, or null when it is not known.")] string? QpStatus,
    [property: Description("Whether any line has an amount that depends on qpStatus, which is of use only then. Null until the job is priced.")] bool? DependsOnQpStatus,
    [property: Description("The data every line is priced with, pinned when the job is queued (ING-19).")] string? BundleId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? QueuedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    [property: Description("When the job, its inputs and its results are deleted (ADM-09).")] DateTimeOffset ExpiresAt,
    [property: Description("How many times pricing started (BULK-10).")] int Attempts,
    [property: Description("Why the file could not be read.")] string? Rejection,
    [property: Description("Why pricing failed.")] string? Failure,
    JobProgress Progress,
    [property: Description("835 files attached, whose payments are compared with the estimates (RCN-01).")] int Remittances)
{
    public static JobBody Of(JobRow job) => new(
        job.Id,
        job.Format,
        job.State,
        job.Provisional,
        job.QpStatus,
        // Before the last claim is priced, a later one may still depend on it.
        job.State == "complete" ? job.DependsOnQpStatus : null,
        job.BundleId?.ToString(CultureInfo.InvariantCulture),
        Utc(job.CreatedAt),
        job.QueuedAt is { } queued ? Utc(queued) : null,
        job.StartedAt is { } started ? Utc(started) : null,
        job.FinishedAt is { } finished ? Utc(finished) : null,
        Utc(job.ExpiresAt),
        job.Attempts,
        job.Rejection,
        job.Failure,
        new JobProgress(job.ClaimsRead, job.LinesRead, job.ClaimsSkipped, job.ClaimsOtherInsurer, job.ClaimsFlagged, job.LinesDone),
        job.Remittances);

    private static DateTimeOffset Utc(DateTime at) => new(DateTime.SpecifyKind(at, DateTimeKind.Utc));
}

/// <summary>How far a job got (BULK-01): read, flagged and priced.</summary>
public sealed record JobProgress(
    int ClaimsRead,
    int LinesRead,
    [property: Description("Claims that could not be used; each is listed with its position and reason.")] int ClaimsSkipped,
    [property: Description("Claims another insurer pays, which were not priced and need no correction; not among claimsSkipped.")] int ClaimsOtherInsurer,
    [property: Description("Claims with a line that needs review.")] int ClaimsFlagged,
    [property: Description("Lines priced so far.")] int LinesPriced);

public sealed record JobListBody(IReadOnlyList<JobBody> Jobs);

/// <summary>Job health for Admins (BULK-09); a rejection's reason is left out, since it may quote the file.</summary>
public sealed record JobHealthBody(IReadOnlyList<JobBody> Jobs);

/// <summary>Review edits and the choice to price (BULK-01, EXP-09).</summary>
public sealed record JobReviewBody(
    [property: Description("Claims to change, each with the lines whose fields replace the stored ones.")] IReadOnlyList<JobClaimEdit>? Claims,
    [property: Description("Queue the job after the edits are saved.")] bool? PriceAll,
    [property: Description("Whether the clinicians of all the job's claims are qualifying Alternative Payment Model (APM) participants (ADJ-10): unknown, qp or notQp. Sent without the others.")] string? QpStatus = null);

public sealed record JobClaimEdit(int Claim, IReadOnlyList<JobLineEdit> Lines);

public sealed record JobLineEdit(int Line, LineFields Fields);

public sealed record JobClaimsBody(
    IReadOnlyList<JobClaimBody> Claims,
    [property: Description("Send as after for the next page; null on the last.")] int? Next);

/// <summary>
/// Claims that could not be used, by position and reason (BULK-02). An 837 claim's control number is kept only to match
/// remittances (ADR 0009) and is not listed here.
/// </summary>
public sealed record JobSkippedBody(
    IReadOnlyList<SkippedRow> Skipped,
    [property: Description("Send as after for the next page; null on the last.")] int? Next);

public sealed record JobClaimBody(
    int Claim,
    [property: Description("The claim's own number from the file, to match results to it; treated as PHI.")] string? ControlNumber,
    IReadOnlyList<JobInputLine> Lines);

public sealed record JobInputLine(
    int Line,
    LineFields Fields,
    [property: Description("The values first read, when a review edit changed them.")] LineFields? Original,
    [property: Description("Why the line needs review, or null.")] LineFlag? Flag,
    [property: Description("Why the line stays out of pricing, or null (EDI-07): it cannot be priced as it was read, or it counts minutes for a code not paid by them, or the reverse, until review changes the code. The worksheet leaves such a line out.")] LineFlag? Restriction);

public sealed record JobResultsBody(
    IReadOnlyList<JobLineResult> Lines,
    [property: Description("Send as after for the next page; null on the last.")] string? Next,
    [property: Description("How many lines match the filters, on every page together. Given with the first page; null with the others.")] long? Total);
