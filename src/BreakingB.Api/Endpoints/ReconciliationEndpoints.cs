using System.ComponentModel;
using BreakingB.Api.Hosting;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Jobs;
using BreakingB.Bulk.Reading;
using BreakingB.Bulk.Results;
using BreakingB.Identity;
using BreakingB.Pricing.Contract;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace BreakingB.Api.Endpoints;

/// <summary>
/// Payment reconciliation over REST (RCN-01, RCN-05): 835 files attached to the owner's 837 job, and the report made
/// from them. Never over MCP (BULK-09). Every answer is <c>no-store</c>, as for the job itself (BULK-05).
/// </summary>
public static class ReconciliationEndpoints
{
    /// <summary>Whether a path is a job's remittances, whose upload has the job upload's body limit (BULK-03).</summary>
    public static bool IsRemittance(PathString path) =>
        path.StartsWithSegments(JobEndpoints.Path, StringComparison.OrdinalIgnoreCase, out var rest)
        && rest.Value?.Split('/') is ["", var id, var tail]
        && Guid.TryParse(id, out _)
        && string.Equals(tail, "remittances", StringComparison.OrdinalIgnoreCase);

    public static void MapReconciliation(this RouteGroupBuilder jobs)
    {
        jobs.MapPost("/{id:guid}/remittances", AttachAsync).AddEndpointFilter(ApiEndpoints.Limit(LimitKind.Creations))
            .Accepts<Stream>(JobEndpoints.UploadTypes[0], JobEndpoints.UploadTypes[1..])
            .Produces<ReconciliationSummary>(StatusCodes.Status202Accepted).Produces<ReconciliationSummary>()
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Attach an 835 remittance file to an 837 job, for payment reconciliation")
            .WithDescription(
                $"The body is the 835 file itself, streamed: at most 100 MB and 50,000 claims, read once and never stored; only the fields reconciliation uses are kept, until the job is deleted. "
                + $"Up to {ReconciliationStore.MostFiles} files per job, attached while it is in review, queued, running or complete. The reconciliation runs once the job is complete, and again after each file; if the job fails, it fails too, with the reason. "
                + "Attaching a file whose bytes match one already attached keeps one copy and returns 200. A file that cannot be read gets 422, with the reason.");
        jobs.MapGet("/{id:guid}/reconciliation", GetAsync).Produces<ReconciliationSummary>().ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The payment reconciliation's state, what it comes to, counts by status, attached files and provider-level adjustments");
        jobs.MapPut("/{id:guid}/reconciliation", RequeueAsync).Produces<ReconciliationSummary>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Compare again, with the releases published by a cutoff (ING-19) or with the job's own data");
        jobs.MapDelete("/{id:guid}/reconciliation", DeleteAsync).ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Delete the attached 835 files and the report at once; the job stays");
        jobs.MapGet("/{id:guid}/reconciliation/lines", LinesAsync).Produces<ReconciliationLinesBody>()
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Report rows, the most money to check first, a page at a time, filtered by status, kind or code")
            .WithDescription("Lines paid less or more than estimated or denied come first, by the size of the difference, then those not compared, then those that match. Where a line has several estimates, the one closest to what was reported comes first, and the totals count it. With trace=true each estimate comes with its steps.");
        jobs.MapGet("/{id:guid}/reconciliation.csv", (Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock) =>
                DownloadAsync(id, context, database, clock, "reconciliation.csv", "text/csv; charset=utf-8", (rows, _, output, ct) => ReconciliationFiles.WriteCsvAsync(rows, output, ct)))
            .Produces<string>(StatusCodes.Status200OK, "text/csv").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Report rows as CSV, values escaped so spreadsheets do not run them as formulas");
        jobs.MapGet("/{id:guid}/reconciliation-summary.csv", (Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock) =>
                DownloadAsync(id, context, database, clock, "reconciliation-summary.csv", "text/csv; charset=utf-8", async (_, summary, output, ct) =>
                {
                    await using var writer = new StreamWriter(output, new System.Text.UTF8Encoding(false), leaveOpen: true);
                    await writer.WriteAsync(ReconciliationFiles.SummaryCsv(summary).AsMemory(), ct);
                }))
            .Produces<string>(StatusCodes.Status200OK, "text/csv").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("The report's summary as CSV, to go with reconciliation.csv");
        jobs.MapGet("/{id:guid}/reconciliation.json", (Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock, [FromQuery] bool? trace) =>
                DownloadAsync(id, context, database, clock, "reconciliation.json", "application/json", (rows, summary, output, ct) => ReconciliationFiles.WriteJsonAsync(summary, rows, output, trace == true, ct)))
            .Produces<string>(StatusCodes.Status200OK, "application/json").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("The full report as JSON: the summary and every row, with each estimate's steps when trace=true");
        jobs.MapGet("/{id:guid}/reconciliation.ndjson", (Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock, [FromQuery] bool? trace) =>
                DownloadAsync(id, context, database, clock, "reconciliation.ndjson", "application/x-ndjson", (rows, _, output, ct) => ReconciliationFiles.WriteNdjsonAsync(rows, output, trace == true, ct)))
            .Produces<string>(StatusCodes.Status200OK, "application/x-ndjson").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("One report row per line as newline-delimited JSON, with each estimate's steps when trace=true");
    }

    private static async Task<IResult> AttachAsync(Guid id, HttpContext context, Intake intake, NpgsqlDataSource database, TimeProvider clock)
    {
        // A compressed body is never expanded, so no small upload can grow past the limits (SEC-04).
        if (context.Request.Headers.ContentEncoding is { Count: > 0 } encoding && encoding.Any(e => !string.Equals(e, "identity", StringComparison.OrdinalIgnoreCase)))
        {
            return TypedResults.Problem(
                title: "Unsupported media type", detail: "Send the file uncompressed, without a Content-Encoding.",
                statusCode: StatusCodes.Status415UnsupportedMediaType, type: "/problems/unsupported-media-type");
        }

        var owner = Caller.From(context.User).Id;
        await using (var connection = await database.OpenConnectionAsync(context.RequestAborted))
        {
            if (await JobStore.FindAsync(connection, id, owner, clock.GetUtcNow()) is not { } job)
            {
                return TypedResults.NotFound();
            }

            if (job.Format == "csv" || job.State is not ("review" or "queued" or "running" or "complete"))
            {
                return TypedResults.Problem(
                    title: "Cannot attach",
                    detail: job.Format == "csv" ? "An 835 answers 837 claims: attach it to the job of an 837 file." : $"An 835 is attached to a job that was read; this one is {job.State}.",
                    statusCode: StatusCodes.Status409Conflict,
                    type: "/problems/remittance-not-attachable");
            }
        }

        var attached = await intake.AttachAsync(context.Request.Body, id, owner, UploadLimits.Standard, context.RequestAborted);
        switch (attached.Outcome)
        {
            case "notOpen":
                return TypedResults.NotFound();
            case "full":
                return TypedResults.Problem(
                    title: "Cannot attach", detail: $"A job takes at most {ReconciliationStore.MostFiles} 835 files. Delete them, or start a new job.",
                    statusCode: StatusCodes.Status409Conflict, type: "/problems/remittance-not-attachable");
            case "rejected":
                return TypedResults.Problem(
                    title: "The file cannot be read", detail: attached.Rejection, statusCode: StatusCodes.Status422UnprocessableEntity, type: "/problems/upload-rejected");
        }

        var location = $"{JobEndpoints.Path}/{id}/reconciliation";
        context.Response.Headers.Location = location;
        context.Response.Headers.RetryAfter = "5";
        await using var read = await database.OpenConnectionAsync(CancellationToken.None);
        if (await SummaryAsync(read, id, owner, clock) is not { } summary)
        {
            // Delete reconciliation, or Delete job, while the file was read.
            return TypedResults.NotFound();
        }

        return attached.Outcome == "repeated" ? TypedResults.Ok(summary) : TypedResults.Accepted(location, summary);
    }

    private static async Task<Results<Ok<ReconciliationSummary>, NotFound>> GetAsync(Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock)
    {
        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        if (await SummaryAsync(connection, id, Caller.From(context.User).Id, clock) is not { } summary)
        {
            return TypedResults.NotFound();
        }

        if (summary.State is "queued" or "running")
        {
            context.Response.Headers.RetryAfter = "5";
        }

        return TypedResults.Ok(summary);
    }

    private static async Task<IResult> RequeueAsync(Guid id, ReconciliationRequestBody body, HttpContext context, NpgsqlDataSource database, TimeProvider clock)
    {
        // A cutoff after today names releases not yet published (ING-19).
        if (body.PublishedAsOf is { } cutoff && cutoff > BreakingB.Pricing.FutureCutoffException.Latest(clock.GetUtcNow()))
        {
            return Problems.Invalid([new FieldError("publishedAsOf", "Use today or an earlier day: data published after today doesn't exist yet.")]);
        }

        var owner = Caller.From(context.User).Id;
        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        if (!await ReconciliationStore.RequeueAsync(connection, id, owner, body.PublishedAsOf, clock.GetUtcNow()))
        {
            return TypedResults.NotFound();
        }

        context.Response.Headers.RetryAfter = "5";
        var location = $"{JobEndpoints.Path}/{id}/reconciliation";
        return TypedResults.Accepted(location, await SummaryAsync(connection, id, owner, clock));
    }

    private static async Task<Results<NoContent, NotFound>> DeleteAsync(Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock)
    {
        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        return await ReconciliationStore.DeleteAsync(connection, id, Caller.From(context.User).Id, clock.GetUtcNow()) ? TypedResults.NoContent() : TypedResults.NotFound();
    }

    private static async Task<IResult> LinesAsync(
        Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock,
        [FromQuery][Description("The next value of the page before.")] int? after,
        [FromQuery][Description("Rows per page, 1 to 500; 100 when left out.")] int? count,
        [FromQuery][Description("matches_estimate, potential_underpayment, potential_overpayment, denied, needs_review, no_comparable_estimate or unmatched.")] string? status,
        [FromQuery][Description("matched, priced (a priced line alone), remittance (a remittance line alone) or skipped (a remittance claim not read).")] string? kind,
        [FromQuery][Description("Only lines with this code, as priced; as paid for a remittance line alone.")] string? code,
        [FromQuery][Description("Whether each estimate comes with its steps.")] bool? trace)
    {
        if (count is < 1 or > JobEndpoints.MostPerPage)
        {
            return Problems.Invalid([new FieldError("count", $"Ask for 1 to {JobEndpoints.MostPerPage} rows.")]);
        }

        var knownStatus = status is null or "matches_estimate" or "potential_underpayment" or "potential_overpayment" or "denied" or "needs_review" or "no_comparable_estimate" or "unmatched";
        if (!knownStatus || kind is not (null or "matched" or "priced" or "remittance" or "skipped"))
        {
            return Problems.Invalid([new FieldError(knownStatus ? "kind" : "status", "Use a status or kind this API returns.")]);
        }

        if (code is { Length: not 5 })
        {
            return Problems.Invalid([new FieldError("code", "Use a five-character HCPCS code.")]);
        }

        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        if (await ReconciliationStore.FindAsync(connection, id, Caller.From(context.User).Id, clock.GetUtcNow()) is not var (report, _))
        {
            return TypedResults.NotFound();
        }

        if (report.State != "complete")
        {
            return NotComplete(report.State);
        }

        var size = count ?? 100;
        var levelOne = await JobEndpoints.ExportsServeLevelOneAsync(connection, clock);
        var (rows, more) = JobEndpoints.Page(await ReconciliationStore.LinesAsync(connection, id, Math.Max(after ?? 0, 0), size + 1, status, kind, code, levelOne), size);
        var lines = await new LineDescriptions(connection, levelOne)
            .AddAsync([.. rows.Select(r => ReconciliationFiles.Served(ReconciliationFiles.Read(r.Result), levelOne)).Select(r => trace == true ? r : ReconciliationFiles.WithoutTraces(r))]);
        return TypedResults.Ok(new ReconciliationLinesBody(lines, more ? rows[^1].Row : null));
    }

    // Downloads stream from the database a page at a time, and never change or delete anything (BULK-05).
    private static async Task<IResult> DownloadAsync(
        Guid id, HttpContext context, NpgsqlDataSource database, TimeProvider clock, string name, string contentType,
        Func<IAsyncEnumerable<ReconciliationResult>, ReconciliationSummary, Stream, CancellationToken, Task> write)
    {
        ReconciliationSummary summary;
        bool levelOne;
        await using (var connection = await database.OpenConnectionAsync(context.RequestAborted))
        {
            if (await SummaryAsync(connection, id, Caller.From(context.User).Id, clock) is not { } found)
            {
                return TypedResults.NotFound();
            }

            if (found.State != "complete")
            {
                return NotComplete(found.State);
            }

            summary = found;
            levelOne = await JobEndpoints.ExportsServeLevelOneAsync(connection, clock);
        }

        return TypedResults.Stream(
            async output =>
            {
                await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
                var descriptions = new LineDescriptions(connection, levelOne);
                await write(ReconciliationFiles.Served(ReconciliationStore.AllLinesAsync(connection, id, levelOne), levelOne, descriptions.AddAsync), summary, output, context.RequestAborted);
            },
            contentType,
            $"job-{id}-{name}");
    }

    private static async Task<ReconciliationSummary?> SummaryAsync(NpgsqlConnection connection, Guid id, string owner, TimeProvider clock)
    {
        if (await ReconciliationStore.FindAsync(connection, id, owner, clock.GetUtcNow()) is not var (row, files))
        {
            return null;
        }

        var levelOne = await JobEndpoints.ExportsServeLevelOneAsync(connection, clock);
        var counts = await ReconciliationStore.CountsAsync(connection, id, levelOne);
        var codes = await new LineDescriptions(connection, levelOne).AddAsync(ReconciliationCode.Of(await ReconciliationStore.CodesAsync(connection, id, levelOne)));
        return ReconciliationSummary.Of(row, files, counts, codes);
    }

    private static ProblemHttpResult NotComplete(string state) => TypedResults.Problem(
        title: "Not complete", detail: $"The report is ready when the reconciliation is complete; this one is {state}.",
        statusCode: StatusCodes.Status409Conflict, type: "/problems/reconciliation-not-complete");
}

/// <summary>How to compare again (ING-19).</summary>
public sealed record ReconciliationRequestBody(
    [property: Description("Compare with the releases CMS had published by this day; null for the data the job was priced with.")] DateOnly? PublishedAsOf);

public sealed record ReconciliationLinesBody(
    IReadOnlyList<ReconciliationResult> Lines,
    [property: Description("Send as after for the next page; null on the last.")] int? Next);
