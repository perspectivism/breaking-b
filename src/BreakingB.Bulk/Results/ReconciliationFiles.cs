using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Jobs;
using BreakingB.Bulk.Pricing;
using BreakingB.Bulk.Reading;
using BreakingB.Engine;
using BreakingB.Pricing.Contract;

namespace BreakingB.Bulk.Results;

/// <summary>A count of report rows, by kind and status, with the status's text from the catalog (DSN-08, RES-04).</summary>
public sealed record ReconciliationStatusCount(
    string Kind,
    string Status,
    string Text,
    [property: System.ComponentModel.Description("Rows of this kind and status: lines, or remittance claims not read for kind skipped.")] int Lines);

/// <summary>
/// What the report comes to (RCN-05): every line once, as compared (matching, possibly under- or overpaid, or denied) or
/// not. Differences are reported less estimated, and under- and overpayments are never set against each other.
/// </summary>
public sealed record ReconciliationTotals(
    [property: Description("Lines compared: those that match, may be underpaid or overpaid, or were denied.")] int Compared,
    [property: Description("Lines within a cent of the estimate.")] int Matches,
    [property: Description("Lines Medicare reported less for than estimated.")] ReconciliationDifference Underpaid,
    [property: Description("Lines Medicare reported more for than estimated.")] ReconciliationDifference Overpaid,
    [property: Description("Lines Medicare allowed nothing and paid nothing for.")] ReconciliationDenied Denied,
    [property: Description("Lines that need review, have no comparable estimate or answer nothing.")] int NotCompared,
    [property: Description("Remittance claims that could not be read.")] int ClaimsNotRead)
{
    public static ReconciliationTotals Of(IReadOnlyList<ReconciliationCount> counts)
    {
        var lines = counts.Where(c => c.Kind != "skipped").ToList();
        int Lines(string status) => lines.Where(c => c.Status == status).Sum(c => c.Lines);
        ReconciliationDifference Difference(string status)
        {
            var some = lines.Where(c => c.Status == status).ToList();
            var (paid, allowed) = (some.Sum(c => c.PaymentLines), some.Sum(c => c.AllowedLines));
            return new(
                Lines(status),
                paid == 0 ? null : ResultWriter.Money(some.Sum(c => c.PaymentDifference ?? 0)),
                paid,
                allowed == 0 ? null : ResultWriter.Money(some.Sum(c => c.AllowedDifference ?? 0)),
                allowed);
        }

        var (matches, under, over) = (Lines(ReasonCodes.MatchesEstimate), Difference(ReasonCodes.PotentialUnderpayment), Difference(ReasonCodes.PotentialOverpayment));
        var refused = lines.Where(c => c.Status == ReasonCodes.Denied).ToList();
        var estimated = refused.Sum(c => c.AllowedLines);
        var denied = new ReconciliationDenied(
            Lines(ReasonCodes.Denied),
            ResultWriter.Money(refused.Sum(c => c.Charge ?? 0)),
            estimated == 0 ? null : ResultWriter.Money(-refused.Sum(c => c.AllowedDifference ?? 0)),
            estimated);
        var compared = matches + under.Lines + over.Lines + denied.Lines;
        return new(compared, matches, under, over, denied, lines.Sum(c => c.Lines) - compared, counts.Where(c => c.Kind == "skipped").Sum(c => c.Lines));
    }
}

/// <summary>
/// What the lines of one code come to (RCN-05), so a difference that repeats is raised once: the same totals as the
/// report's, which they add up to.
/// </summary>
public sealed record ReconciliationCode(
    string Code,
    [property: Description("The code's description on the latest date of service among its lines (DESC-05).")] string? Description,
    string? DescriptionSource,
    [property: Description("Every line with the code, whatever its status.")] int Lines,
    ReconciliationDifference Underpaid,
    ReconciliationDifference Overpaid,
    ReconciliationDenied Denied)
{
    /// <summary>Each code with a line paid less or more than estimated, or denied, the most money to check first: what was paid less, paid more and billed for denied lines.</summary>
    public static IReadOnlyList<(ReconciliationCode Code, DateOnly? Day)> Of(IReadOnlyList<ReconciliationCodeCount> counts) =>
    [
        .. counts.GroupBy(c => c.Code, StringComparer.Ordinal).Select(g =>
            {
                var totals = ReconciliationTotals.Of([.. g.Select(c => c.Count)]);
                return (Code: new ReconciliationCode(g.Key, null, null, g.Sum(c => c.Lines), totals.Underpaid, totals.Overpaid, totals.Denied), Day: g.Max(c => c.LatestService));
            })
            .OrderByDescending(c => Size(c.Code.Underpaid) + Size(c.Code.Overpaid) + Size(c.Code.Denied.Charge)).ThenBy(c => c.Code.Code, StringComparer.Ordinal),
    ];

    private static decimal Size(ReconciliationDifference difference) => Size(difference.Payment ?? difference.Allowed);

    private static decimal Size(string? amount) => amount is null ? 0 : Math.Abs(decimal.Parse(amount, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
}

/// <summary>Lines whose reported amounts differ from the estimate one way, and by how much in all.</summary>
public sealed record ReconciliationDifference(
    int Lines,
    [property: Description("The Medicare payments reported less those estimated, as a string; null when no line has a payment to compare.")] string? Payment,
    [property: Description("How many of the lines the payment total includes.")] int PaymentLines,
    [property: Description("The allowed amounts reported less those estimated, as a string; null when no line has one to compare.")] string? Allowed,
    [property: Description("How many of the lines the allowed total includes.")] int AllowedLines);

/// <summary>Denied lines: what was billed for them, and what they were estimated to be allowed.</summary>
public sealed record ReconciliationDenied(
    int Lines,
    string Charge,
    [property: Description("The estimated allowed amounts, as a string; null when no denied line has an estimate.")] string? EstimatedAllowed,
    [property: Description("How many of the lines the estimated total includes.")] int EstimatedLines);

/// <summary>An attached 835 file: when, how many claims were read and skipped, and each transaction's payment, as reported.</summary>
public sealed record RemittanceFileSummary(int File, DateTimeOffset AttachedAt, int ClaimsRead, int ClaimsSkipped, IReadOnlyList<ReportedPayment> Payments);

/// <summary>A transaction's total payment and provider-level adjustments, as reported, amounts as strings (RCN-02).</summary>
public sealed record ReportedPayment(int Transaction, string TotalPayment, IReadOnlyList<ReportedProviderAdjustment> ProviderAdjustments)
{
    public static ReportedPayment Of(RemittancePayment payment) => new(
        payment.Transaction,
        ResultWriter.Money(payment.TotalPayment),
        [.. payment.ProviderAdjustments.Select(a => new ReportedProviderAdjustment(a.FiscalPeriod, a.Reason, ResultWriter.Money(a.Amount)))]);
}

/// <summary>A provider-level adjustment as reported: never allocated to claims (RCN-02).</summary>
public sealed record ReportedProviderAdjustment(DateOnly FiscalPeriod, string Reason, string Amount);

/// <summary>A payment reconciliation's summary (RCN-02, RCN-05). Holds no value from a file but the reported payments.</summary>
public sealed record ReconciliationSummary(
    string State,
    DateOnly? PublishedAsOf,
    DateTimeOffset QueuedAt,
    DateTimeOffset? FinishedAt,
    string? Failure,
    string Note,
    ReconciliationTotals Totals,
    [property: Description("The totals of each code with a line paid less or more than estimated, or denied, the most money to check first.")] IReadOnlyList<ReconciliationCode> Codes,
    IReadOnlyList<ReconciliationStatusCount> Counts,
    IReadOnlyList<RemittanceFileSummary> Files)
{
    /// <summary>What every report says about itself (RCN-02).</summary>
    public const string ReviewNote =
        "These are possible differences for you to check: the report never concludes that a payment was wrong. Provider-level adjustments are listed apart and never counted in a claim's amounts.";

    /// <summary>What a report compared with a publication cutoff says about it (ING-19).</summary>
    public const string CutoffNote =
        " Compared with the releases CMS had published by the publication cutoff: an effective date, a publication date and the date a contractor put a release in place can differ, so these are not necessarily the rates the contractor used.";

    public static ReconciliationSummary Of(ReconciliationRow row, IReadOnlyList<RemittanceFileRow> files, IReadOnlyList<ReconciliationCount> counts, IReadOnlyList<ReconciliationCode> codes) => new(
        row.State,
        row.PublishedAsOf,
        Utc(row.QueuedAt),
        row.FinishedAt is { } finished ? Utc(finished) : null,
        row.Failure,
        ReviewNote + (row.PublishedAsOf is null ? string.Empty : CutoffNote),
        ReconciliationTotals.Of(counts),
        codes,
        [.. counts.Select(c => new ReconciliationStatusCount(c.Kind, c.Status, ReasonCatalog.All.TryGetValue(c.Status, out var known) ? known.Text : string.Empty, c.Lines))],
        [.. files.Select(f => new RemittanceFileSummary(f.File, Utc(f.AttachedAt), f.ClaimsRead, f.ClaimsSkipped, [.. f.Payments.Select(ReportedPayment.Of)]))]);

    private static DateTimeOffset Utc(DateTime at) => new(DateTime.SpecifyKind(at, DateTimeKind.Utc));
}

/// <summary>
/// A payment reconciliation report as files (RCN-05, BULK-11): rows as CSV with a companion summary CSV, the full
/// report as JSON, and NDJSON. Adjustment codes are shown as reported, with a meaning only where a CMS source
/// documents the code (RCN-03). CSV cells a spreadsheet would run as formulas are escaped (BULK-07).
/// </summary>
public static class ReconciliationFiles
{
    public static readonly IReadOnlyList<string> Columns =
    [
        "Kind", "Status", "Status text", "Reasons", "Claim", "Claim file", "Claim in file", "Line", "Claim control number", "Code", "Description", "Modifiers", "Date of service", "Charge",
        "Remittance file", "Remittance claim", "Remittance line", "Paid on", "Claim status code", "Paid code", "Paid modifiers", "Submitted code", "Submitted modifiers",
        "Service from", "Service through", "Units paid", "Units submitted", "Reported charge",
        "Payment system", "Setting", "Qualifying Alternative Payment Model participant",
        "Estimated allowed", "Reported allowed", "Allowed difference", "Estimated Medicare payment", "Reported payment", "Payment difference", "Counted in totals", "Payment not compared",
        "Adjustments", "Remark codes", "Claim adjustments", "Claim remark codes", "Published as of", "Bundle",
    ];

    public static ReconciliationResult Read(string json) => JsonSerializer.Deserialize<ReconciliationResult>(json, JobStore.Json)!;

    /// <summary>
    /// A stored row as it may be served now (CPT-10): while exports do not serve CPT content, a row that compared a line
    /// priced with a Level I code or modifier has no comparable estimate, as if the line had been held. The codes and
    /// amounts from the files stay: they are the caller's own.
    /// </summary>
    public static ReconciliationResult Served(ReconciliationResult row, bool levelOne) =>
        levelOne || row is not { Kind: "matched", Priced: { } priced } || !(CodeShape.IsLevelOne(priced.Code) || priced.Modifiers.Any(CodeShape.IsLevelOneModifier))
            ? row
            : row with
            {
                Status = ResultWriter.Reason(new Reason(ReasonCodes.NoComparableEstimate)),
                Reasons = [new ReasonBody(JobLines.LevelOneOff.Reason, JobLines.LevelOneOff.Text)],
                Comparisons = [],
                BundleId = null,
            };

    /// <summary>How many rows are described at a time.</summary>
    private const int Described = 500;

    /// <summary>Stored rows as they may be served now, each with its code's description (DESC-05), read a few at a time.</summary>
    /// <param name="describe">Adds the descriptions to some rows.</param>
    public static async IAsyncEnumerable<ReconciliationResult> Served(
        IAsyncEnumerable<string> rows, bool levelOne, Func<IReadOnlyList<ReconciliationResult>, Task<IReadOnlyList<ReconciliationResult>>> describe)
    {
        await foreach (var some in rows.Chunk(Described))
        {
            foreach (var row in await describe([.. some.Select(json => Served(Read(json), levelOne))]))
            {
                yield return row;
            }
        }
    }

    /// <summary>A row without the estimate's steps, as pages and downloads show it unless asked for.</summary>
    public static ReconciliationResult WithoutTraces(ReconciliationResult row) =>
        row with { Comparisons = [.. row.Comparisons.Select(c => c with { Estimate = c.Estimate is null ? null : c.Estimate with { Trace = null } })] };

    /// <summary>Adjustments as reported: group and reason code, amount, any quantity, and a meaning only where CMS documents one.</summary>
    public static string Adjustments(IEnumerable<ReportedAdjustment> adjustments) => string.Join("; ", adjustments.Select(a =>
        $"{a.Group}-{a.Reason} {a.Amount}"
        + (a.Quantity is { } quantity ? $" x{quantity}" : string.Empty)
        + (a.Meaning is { } meaning ? $" ({meaning})" : string.Empty)));

    /// <summary>A report row as CSV: one row for each comparison, each naming its estimate's setting and QP status, or one row with none.</summary>
    public static string LineRows(ReconciliationResult row) =>
        row.Comparisons.Count == 0 ? LineRow(row, null, true) : string.Concat(row.Comparisons.Select((c, i) => LineRow(row, c, i == 0)));

    /// <param name="counted">Whether the totals count this row: of a line with several estimates, only the first, so a column adds up to them.</param>
    private static string LineRow(ReconciliationResult row, Comparison? comparison, bool counted)
    {
        var priced = row.Priced;
        var remittance = row.Remittance;
        var submitted = remittance?.OriginalCode is not null;
        return ResultFiles.Row(
        [
            row.Kind,
            row.Status.Reason,
            row.Status.Text,
            string.Join(" ", row.Reasons.Select(r => r.Text)),
            Number(priced?.Claim),
            Number(priced?.File),
            Number(priced?.FileClaim),
            Number(priced?.Line),
            row.ControlNumber,
            priced?.Code,
            row.Description,
            priced is null ? null : string.Join(' ', priced.Modifiers),
            Day(priced?.DateOfService),
            priced?.Charge,
            Number(remittance?.File),
            Number(remittance?.Claim),
            Number(remittance?.Line),
            Day(remittance?.Paid),
            remittance?.ClaimStatus,
            remittance?.Code,
            remittance is null ? null : string.Join(' ', remittance.Modifiers),
            submitted ? remittance!.OriginalCode : null,
            submitted ? string.Join(' ', remittance!.OriginalModifiers ?? []) : null,
            Day(remittance?.From),
            Day(remittance?.Through),
            remittance?.UnitsPaid,
            remittance?.OriginalUnits,
            remittance?.Charge,
            comparison?.PaymentSystem,
            comparison?.Setting,
            comparison?.QpStatus,
            comparison?.EstimatedAllowed,
            comparison?.ReportedAllowed ?? remittance?.Allowed,
            comparison?.AllowedDifference,
            comparison?.EstimatedPayment,
            comparison?.ReportedPayment ?? remittance?.Payment,
            comparison?.PaymentDifference,
            counted ? "yes" : "no",
            comparison?.PaymentNotCompared?.Text,
            remittance is null ? null : Adjustments(remittance.Adjustments),
            remittance is null ? null : string.Join(' ', remittance.Remarks),
            remittance is null ? null : Adjustments(remittance.ClaimAdjustments),
            remittance is null ? null : string.Join(' ', remittance.ClaimRemarks),
            Day(row.PublishedAsOf),
            row.BundleId,
        ]);
    }

    public static async Task WriteCsvAsync(IAsyncEnumerable<ReconciliationResult> rows, Stream output, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteAsync(ResultFiles.Row(Columns));
        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            await writer.WriteAsync(LineRows(row));
        }
    }

    public static async Task WriteNdjsonAsync(IAsyncEnumerable<ReconciliationResult> rows, Stream output, bool traces, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            await writer.WriteAsync(JsonSerializer.Serialize(traces ? row : WithoutTraces(row), JobStore.Json));
            await writer.WriteAsync('\n');
        }
    }

    public static async Task WriteJsonAsync(ReconciliationSummary summary, IAsyncEnumerable<ReconciliationResult> rows, Stream output, bool traces, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteAsync("{\"summary\":");
        await writer.WriteAsync(JsonSerializer.Serialize(summary, JobStore.Json));
        await writer.WriteAsync(",\"lines\":[");
        var first = true;
        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            await writer.WriteAsync(first ? string.Empty : ",");
            await writer.WriteAsync(JsonSerializer.Serialize(traces ? row : WithoutTraces(row), JobStore.Json));
            first = false;
        }

        await writer.WriteAsync("]}");
    }

    private static string Lines(int count) => count == 1 ? "1 line" : $"{count} lines";

    /// <summary>The summary as CSV: what the report comes to, counts by kind and status, then each file's claims and payments, then provider-level adjustments.</summary>
    public static string SummaryCsv(ReconciliationSummary summary)
    {
        var text = new StringBuilder(ResultFiles.Row(["Measure", "Group", "Unit", "Value"]));
        text.Append(ResultFiles.Row(["Publication cutoff", null, "date", Day(summary.PublishedAsOf) ?? "none"]));
        var totals = summary.Totals;
        text.Append(ResultFiles.Row(["Compared", null, "lines", Number(totals.Compared)]));
        text.Append(ResultFiles.Row(["Matches estimate", null, "lines", Number(totals.Matches)]));
        foreach (var (name, difference) in new[] { ("Potential underpayment", totals.Underpaid), ("Potential overpayment", totals.Overpaid) })
        {
            text.Append(ResultFiles.Row([name, null, "lines", Number(difference.Lines)]));
            text.Append(ResultFiles.Row([name, $"Medicare payment, reported less estimated, {Lines(difference.PaymentLines)}", "dollars", difference.Payment]));
            text.Append(ResultFiles.Row([name, $"allowed amount, reported less estimated, {Lines(difference.AllowedLines)}", "dollars", difference.Allowed]));
        }

        text.Append(ResultFiles.Row(["Denied", null, "lines", Number(totals.Denied.Lines)]));
        text.Append(ResultFiles.Row(["Denied", "billed", "dollars", totals.Denied.Charge]));
        text.Append(ResultFiles.Row(["Denied", $"estimated allowed, {Lines(totals.Denied.EstimatedLines)}", "dollars", totals.Denied.EstimatedAllowed]));
        text.Append(ResultFiles.Row(["Not compared", null, "lines", Number(totals.NotCompared)]));
        foreach (var code in summary.Codes)
        {
            foreach (var (name, difference) in new[] { ("Potential underpayment by code", code.Underpaid), ("Potential overpayment by code", code.Overpaid) })
            {
                if (difference.Lines > 0)
                {
                    // Without a payment to compare, the allowed amounts are what differ, as on the page.
                    text.Append(ResultFiles.Row(difference.Payment is null
                        ? [name, $"{code.Code}, {Lines(difference.Lines)}, allowed amount", "dollars", difference.Allowed]
                        : [name, $"{code.Code}, {Lines(difference.Lines)}", "dollars", difference.Payment]));
                }
            }

            if (code.Denied.Lines > 0)
            {
                text.Append(ResultFiles.Row(["Denied by code", $"{code.Code}, {Lines(code.Denied.Lines)}, billed", "dollars", code.Denied.Charge]));
            }
        }

        foreach (var count in summary.Counts)
        {
            text.Append(ResultFiles.Row(["Rows", $"{count.Kind}, {count.Status}", count.Kind == "skipped" ? "claims" : "lines", Number(count.Lines)]));
        }

        foreach (var file in summary.Files)
        {
            text.Append(ResultFiles.Row(["Remittance claims in the file", $"file {file.File}", "claims", Number(file.ClaimsRead)]));
            text.Append(ResultFiles.Row(["Remittance claims not read", $"file {file.File}", "claims", Number(file.ClaimsSkipped)]));
            foreach (var payment in file.Payments)
            {
                text.Append(ResultFiles.Row(["Total payment reported", $"file {file.File}, transaction {payment.Transaction}", "dollars", payment.TotalPayment]));
                foreach (var adjustment in payment.ProviderAdjustments)
                {
                    text.Append(ResultFiles.Row([
                        "Provider-level adjustment", $"file {file.File}, transaction {payment.Transaction}, {adjustment.Reason}, fiscal period {Day(adjustment.FiscalPeriod)}",
                        "dollars", adjustment.Amount]));
                }
            }
        }

        return text.ToString();
    }

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string? Day(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

}
