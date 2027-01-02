using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Jobs;
using BreakingB.Bulk.Pricing;
using BreakingB.Engine;
using BreakingB.Pricing.Contract;

namespace BreakingB.Bulk.Results;

/// <summary>
/// A job's results as files (BULK-11): line items as CSV with a companion summary CSV, the full result as JSON, and
/// NDJSON for streaming. The CSV columns are named as the job screen's table names them. CSV cells that a spreadsheet
/// would run as a formula are escaped (BULK-07).
/// </summary>
public static class ResultFiles
{
    /// <summary>The line-items columns, in order: the same names as the results table.</summary>
    public static readonly IReadOnlyList<string> Columns =
    [
        "Claim", "Line", "Claim control number", "Code", "Description", "Modifiers", "Units", "Date of service", "ZIP code", "State", "Charge",
        "Status", "Reason code", "Reason", "Flagged", "Edited before pricing", "Payment system", "Setting", "Qualifying Alternative Payment Model participant", "Priced as of",
        "Allowed", "Medicare payment, deductible met", "Medicare payment, deductible not met",
        "Patient responsibility, deductible met", "Patient responsibility, deductible not met", "Cost sharing", "Charge review", "Charge review reason", "Coverage indicator", "Attention", "Bundle",
    ];

    /// <summary>
    /// Escapes a cell for CSV, and keeps a spreadsheet from running it: a value starting with =, +, -, @, a tab or a
    /// carriage return gets a leading apostrophe. A plain number, such as -5.00, is left as it is.
    /// </summary>
    public static string Cell(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' && !IsNumber(text))
        {
            text = "'" + text;
        }

        return text.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }

    public static string Row(IEnumerable<string?> cells) => string.Join(',', cells.Select(Cell)) + "\r\n";

    /// <summary>One CSV row for a stored line result.</summary>
    public static string LineRow(JobLineResult line)
    {
        var used = line.Status == "provisional" ? line.Provisional : line.Requested;
        var estimate = JobLines.Shown(line);
        string? Amount(string kind, string? deductible = null)
        {
            if (estimate?.Amounts.TryGetValue(kind, out var amount) != true)
            {
                return null;
            }

            return deductible is null ? amount!.Value : amount!.Scenarios?.FirstOrDefault(s => s.Deductible == deductible)?.Value ?? amount.Value;
        }

        return Row(
        [
            line.Claim.ToString(CultureInfo.InvariantCulture),
            line.Line.ToString(CultureInfo.InvariantCulture),
            line.ControlNumber,
            line.Input.Code,
            line.Description,
            string.Join(' ', line.Input.Modifiers),
            line.Input.Units,
            line.Input.DateOfService?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            line.Input.Zip,
            line.Input.State,
            line.Input.Charge,
            line.Status,
            line.Reason?.Reason,
            line.Reason?.Text,
            line.Flag is null ? "no" : "yes",
            line.EditedBeforePricing ? "yes" : "no",
            estimate?.PaymentSystem,
            // A critical access hospital's lines are priced at the facility rate, and paid otherwise.
            estimate is not null && line.Input.Setting == CriticalAccess.Setting ? line.Input.Setting : estimate?.Setting,
            estimate?.QpStatus,
            line.Status == "provisional" ? used?.DateBasis.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
            Amount("allowed"),
            Amount("medicarePayment", "met"),
            Amount("medicarePayment", "notMet"),
            Amount("patientResponsibility", "met"),
            Amount("patientResponsibility", "notMet"),
            estimate?.Facts.Defaults.FirstOrDefault(d => d.Reason is ReasonCodes.NoCostSharing or ReasonCodes.NoCostSharingUnassigned)?.Text,
            estimate?.Facts.ChargeReview.Status,
            estimate?.Facts.ChargeReview.Reason.Text,
            used?.Coverage?.Text,
            Attention(used, estimate, line.Reason?.Text),
            line.BundleId,
        ]);
    }

    // What could change the line's amounts or leave them incomplete, such as a coding edit not checked (RES-04), and that
    // Medicare does not cover the code (CODE-06), as the worksheet's own CSV says it. Each is a whole sentence; the one the
    // Reason column says already is left out.
    private static string Attention(LineBodyResult? line, EstimateBody? estimate, string? reason)
    {
        var items = (line?.Attention ?? []).Concat(estimate?.Attention ?? []).Where(a => a.Text != reason).Select(Named);
        return string.Join(' ', line?.Coverage is { NotCovered: true } && estimate is null ? items.Prepend("Not covered.") : items);
    }

    // The sentence after the names of the checks it is about, unless it says them itself, as the screens show it.
    private static string Named(AttentionBody item) =>
        string.Join(": ", item.Checks.Select(c => RuleCatalog.All[c].Name).Where(n => !item.Text.Contains(n, StringComparison.OrdinalIgnoreCase)).Append(item.Text));

    /// <summary>The line items, streamed.</summary>
    public static async Task WriteCsvAsync(IAsyncEnumerable<JobLineResult> results, Stream output, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteAsync(Row(Columns));
        await foreach (var line in results.WithCancellation(cancellationToken))
        {
            await writer.WriteAsync(LineRow(line));
        }
    }

    /// <summary>Every skipped claim as CSV, by position and reason, read a page at a time (BULK-02).</summary>
    public static async Task WriteSkippedCsvAsync(Func<int, Task<IReadOnlyList<SkippedRow>>> after, Stream output, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteAsync(Row(["Claim", "Where", "Why"]));
        for (var last = 0; ;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await after(last);
            foreach (var row in page)
            {
                await writer.WriteAsync(Row([Number(row.Claim), row.Position, row.Reason]));
            }

            if (page.Count == 0)
            {
                return;
            }

            last = page[^1].Claim;
        }
    }

    /// <summary>One JSON object a line, without traces unless asked for (NDJSON).</summary>
    public static async Task WriteNdjsonAsync(IAsyncEnumerable<JobLineResult> results, Stream output, bool traces, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        await foreach (var line in results.WithCancellation(cancellationToken))
        {
            await writer.WriteAsync(JsonSerializer.Serialize(traces ? line : WithoutTraces(line), JobStore.Json));
            await writer.WriteAsync('\n');
        }
    }

    /// <summary>The full structured result: the summary, then every line, with traces when asked for.</summary>
    public static async Task WriteJsonAsync(JobSummary summary, IAsyncEnumerable<JobLineResult> results, Stream output, bool traces, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteAsync("{\"summary\":");
        await writer.WriteAsync(JsonSerializer.Serialize(summary, JobStore.Json));
        await writer.WriteAsync(",\"lines\":[");
        var first = true;
        await foreach (var line in results.WithCancellation(cancellationToken))
        {
            await writer.WriteAsync(first ? string.Empty : ",");
            await writer.WriteAsync(JsonSerializer.Serialize(traces ? line : WithoutTraces(line), JobStore.Json));
            first = false;
        }

        await writer.WriteAsync("]}");
    }

    /// <summary>The summary as CSV: one row per count or total, each labeled with what it counts (BULK-11).</summary>
    public static string SummaryCsv(JobSummary summary)
    {
        var text = new StringBuilder(Row(["Measure", "Group", "Unit", "Value", "Lines included", "Lines excluded", "Complete"]));
        foreach (var count in summary.Counts)
        {
            text.Append(Row(["Status", count.Status, count.Of, Number(count.Count), null, null, null]));
        }

        foreach (var total in summary.Totals)
        {
            var basis = total.ReferenceDate is { } day ? $"as of {day:yyyy-MM-dd}" : "requested date";
            var place = total.Geography is { } geography ? $", {geography} amounts" : string.Empty;
            text.Append(Row(["Allowed total", $"{total.PaymentSystem}{place}, {basis}", "dollars", total.Allowed, Number(total.Included), Number(total.Excluded), total.Complete ? "yes" : "no"]));
        }

        text.Append(Row(["Lines without an estimate", "left out of every total", "lines", Number(summary.LinesWithoutEstimate), null, null, null]));

        foreach (var reason in summary.Reasons)
        {
            text.Append(Row(["Reason code", $"{reason.Reason}: {reason.Text}", "lines", Number(reason.Lines), null, null, null]));
        }

        foreach (var review in summary.ChargeReviews)
        {
            text.Append(Row(["Charge review", review.Status, "lines", Number(review.Lines), null, null, null]));
        }

        return text.ToString();
    }

    private static string Number(int count) => count.ToString(CultureInfo.InvariantCulture);

    public static JobLineResult Read(string json) => JsonSerializer.Deserialize<JobLineResult>(json, JobStore.Json)!;

    /// <summary>
    /// A stored line as it may be served now (CPT-10): while exports do not serve CPT content, a line priced with a Level I
    /// code or modifier is unavailable, without its estimates and traces, as if it had been held when the job was priced.
    /// Its input stays: it is the caller's own.
    /// </summary>
    public static JobLineResult Served(JobLineResult line, bool levelOne) =>
        levelOne || !JobLines.IsLevelOne(line.Input) ? line : line with
        {
            Flag = line.Flag ?? JobLines.LevelOneOff,
            Status = "unavailable",
            Reason = new ReasonBody(JobLines.LevelOneOff.Reason, JobLines.LevelOneOff.Text),
            Requested = null,
            Provisional = null,
            BundleId = null,
        };

    /// <summary>How many lines are described at a time.</summary>
    private const int Described = 500;

    /// <summary>Stored lines as they may be served now, each with its code's description (DESC-05), read a few at a time.</summary>
    /// <param name="describe">Adds the descriptions to some lines.</param>
    public static async IAsyncEnumerable<JobLineResult> Served(
        IAsyncEnumerable<(string Result, string? Traces)> results, bool levelOne, Func<IReadOnlyList<JobLineResult>, Task<IReadOnlyList<JobLineResult>>> describe)
    {
        await foreach (var some in results.Chunk(Described))
        {
            foreach (var line in await describe([.. some.Select(stored => Served(WithTraces(Read(stored.Result), stored.Traces), levelOne))]))
            {
                yield return line;
            }
        }
    }

    /// <summary>A line without its traces, as pages and downloads show it unless traces are asked for.</summary>
    public static JobLineResult WithoutTraces(JobLineResult line) => line with
    {
        Requested = Strip(line.Requested),
        Provisional = Strip(line.Provisional),
    };

    private static LineBodyResult? Strip(LineBodyResult? line) =>
        line is null ? null : line with { Estimates = [.. line.Estimates.Select(e => e with { Trace = null })] };

    /// <summary>The steps of a line's estimates as the job stores them, apart from the result; null when it has none.</summary>
    public static string? Traces(JobLineResult line)
    {
        var traces = new StoredTraces(Of(line.Requested), Of(line.Provisional));
        return traces is { Requested: null, Provisional: null } ? null : JsonSerializer.Serialize(traces, JobStore.Json);

        static IReadOnlyList<IReadOnlyList<StepBody>?>? Of(LineBodyResult? line) =>
            line?.Estimates.Any(e => e.Trace is not null) == true ? [.. line.Estimates.Select(e => e.Trace)] : null;
    }

    /// <summary>A stored line with the steps of its estimates put back.</summary>
    public static JobLineResult WithTraces(JobLineResult line, string? traces)
    {
        if (traces is null)
        {
            return line;
        }

        var kept = JsonSerializer.Deserialize<StoredTraces>(traces, JobStore.Json)!;
        return line with { Requested = Put(line.Requested, kept.Requested), Provisional = Put(line.Provisional, kept.Provisional) };

        static LineBodyResult? Put(LineBodyResult? line, IReadOnlyList<IReadOnlyList<StepBody>?>? traces) =>
            line is null || traces is null ? line : line with { Estimates = [.. line.Estimates.Select((e, i) => e with { Trace = traces[i] })] };
    }

    /// <param name="Requested">The steps of each estimate on the requested date, in the order of the estimates.</param>
    /// <param name="Provisional">The same for the estimates as of a reference date.</param>
    private sealed record StoredTraces(IReadOnlyList<IReadOnlyList<StepBody>?>? Requested, IReadOnlyList<IReadOnlyList<StepBody>?>? Provisional);

    private static bool IsNumber(string text) => decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _);
}

/// <summary>A count in the summary, labeled as claims or lines (BULK-11).</summary>
public sealed record SummaryCount(string Status, string Of, int Count);

/// <summary>
/// A total of allowed amounts for a payment system and date basis, marked complete or not (ENG-09). Provisional
/// estimates are totaled apart for each reference date, as the engine's subtotals are.
/// </summary>
/// <param name="ReferenceDate">The day a provisional total is priced as of; null for the requested date.</param>
/// <param name="Allowed">The sum of the included lines' allowed amounts; null when no line has one, never a zero.</param>
/// <param name="Included">Lines whose allowed amounts the total adds.</param>
/// <param name="Excluded">Lines the total leaves out: its own without an allowed amount, and every unpriced line whose payment system is not known.</param>
/// <param name="Geography">national or local where the payment system has lines of both, totaled apart; otherwise null.</param>
public sealed record SummaryTotal(string PaymentSystem, string DateBasis, DateOnly? ReferenceDate, string? Allowed, int Included, int Excluded, bool Complete, string? Geography = null);

/// <summary>
/// A job's summary (BULK-11): counts by status, totals, the lines with no estimate that every total leaves out, and
/// counts by reason code and charge review.
/// </summary>
public sealed record JobSummary(
    int ClaimsRead,
    int LinesRead,
    int ClaimsSkipped,
    [property: Description("Claims another insurer pays, which were not priced and need no correction; not among claimsSkipped.")] int ClaimsOtherInsurer,
    IReadOnlyList<SummaryCount> Counts,
    IReadOnlyList<SummaryTotal> Totals,
    IReadOnlyList<ReasonCount> Reasons,
    IReadOnlyList<ChargeReviewCount> ChargeReviews,
    int LinesWithoutEstimate,
    [property: Description("Every line once, by what came of it: priced, provisional, denied by a coding edit, noAllowedAmount for an estimate without one, paidAtCost for a critical access hospital's own service, or unavailable.")] IReadOnlyList<OutcomeCount> Outcomes)
{
    public static JobSummary Of(JobRow job, SummaryRows rows) => new(
        job.ClaimsRead,
        job.LinesRead,
        job.ClaimsSkipped,
        job.ClaimsOtherInsurer,
        [
            .. rows.Statuses.GroupBy(s => s.Status).Select(g => new SummaryCount(g.Key, "lines", g.Sum(s => s.Lines))),
            new SummaryCount("flagged", "claims", rows.FlaggedClaims),
            new SummaryCount("skipped", "claims", job.ClaimsSkipped),
            .. job.ClaimsOtherInsurer > 0 ? [new SummaryCount("otherInsurer", "claims", job.ClaimsOtherInsurer)] : Array.Empty<SummaryCount>(),
        ],
        // A total leaving out an unavailable line is not complete (ENG-09). A line with no estimate has no payment system,
        // so it could belong to any total: each stays incomplete, and the line is counted once, apart, as the worksheet
        // names it once, never in every total's lines.
        [.. rows.Totals.Select(t => new SummaryTotal(
            t.PaymentSystem, t.DateBasis, t.ReferenceDate, t.Allowed is { } allowed ? ResultWriter.Money(allowed) : null, t.Included, t.Excluded, t.Excluded + rows.Unplaced == 0, t.Geography))],
        rows.Reasons,
        rows.ChargeReviews,
        rows.Unplaced,
        rows.Outcomes);
}
