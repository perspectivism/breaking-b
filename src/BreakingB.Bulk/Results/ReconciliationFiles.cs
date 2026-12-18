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
    IReadOnlyList<ReconciliationStatusCount> Counts,
    IReadOnlyList<RemittanceFileSummary> Files)
{
    /// <summary>What every report says about itself (RCN-02).</summary>
    public const string ReviewNote =
        "This report supports a person's review; it never concludes that a payment was wrong. Provider-level adjustments are shown apart and never allocated to claims.";

    /// <summary>What a report compared with a publication cutoff says about it (ING-19).</summary>
    public const string CutoffNote =
        " Compared with the releases CMS had published by the publication cutoff: an effective date, a publication date and the date a contractor put a release in place can differ, so these are not necessarily the rates the contractor used.";

    public static ReconciliationSummary Of(ReconciliationRow row, IReadOnlyList<RemittanceFileRow> files, IReadOnlyList<ReconciliationCount> counts) => new(
        row.State,
        row.PublishedAsOf,
        Utc(row.QueuedAt),
        row.FinishedAt is { } finished ? Utc(finished) : null,
        row.Failure,
        ReviewNote + (row.PublishedAsOf is null ? string.Empty : CutoffNote),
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
        "Kind", "Status", "Status text", "Reasons", "Claim", "Line", "Claim control number", "Code", "Modifiers", "Date of service", "Charge",
        "Remittance file", "Remittance claim", "Remittance line", "Claim status code", "Paid code", "Paid modifiers", "Submitted code", "Submitted modifiers",
        "Service from", "Service through", "Units paid", "Units submitted", "Reported charge",
        "Payment system", "Setting", "Qualifying Alternative Payment Model participant",
        "Estimated allowed", "Reported allowed", "Allowed difference", "Estimated Medicare payment", "Reported payment", "Payment difference", "Payment not compared",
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

    /// <summary>Stored rows as JSON, as they may be served now.</summary>
    public static async IAsyncEnumerable<string> Served(IAsyncEnumerable<string> rows, bool levelOne)
    {
        await foreach (var json in rows)
        {
            yield return levelOne ? json : JsonSerializer.Serialize(Served(Read(json), levelOne), JobStore.Json);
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
        row.Comparisons.Count == 0 ? LineRow(row, null) : string.Concat(row.Comparisons.Select(c => LineRow(row, c)));

    private static string LineRow(ReconciliationResult row, Comparison? comparison)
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
            Number(priced?.Line),
            row.ControlNumber,
            priced?.Code,
            priced is null ? null : string.Join(' ', priced.Modifiers),
            Day(priced?.DateOfService),
            priced?.Charge,
            Number(remittance?.File),
            Number(remittance?.Claim),
            Number(remittance?.Line),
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
            comparison?.PaymentNotCompared?.Text,
            remittance is null ? null : Adjustments(remittance.Adjustments),
            remittance is null ? null : string.Join(' ', remittance.Remarks),
            remittance is null ? null : Adjustments(remittance.ClaimAdjustments),
            remittance is null ? null : string.Join(' ', remittance.ClaimRemarks),
            Day(row.PublishedAsOf),
            row.BundleId,
        ]);
    }

    public static async Task WriteCsvAsync(IAsyncEnumerable<string> rows, Stream output, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteAsync(ResultFiles.Row(Columns));
        await foreach (var json in rows.WithCancellation(cancellationToken))
        {
            await writer.WriteAsync(LineRows(Read(json)));
        }
    }

    public static async Task WriteNdjsonAsync(IAsyncEnumerable<string> rows, Stream output, bool traces, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        await foreach (var json in rows.WithCancellation(cancellationToken))
        {
            await writer.WriteAsync(traces ? json : JsonSerializer.Serialize(WithoutTraces(Read(json)), JobStore.Json));
            await writer.WriteAsync('\n');
        }
    }

    public static async Task WriteJsonAsync(ReconciliationSummary summary, IAsyncEnumerable<string> rows, Stream output, bool traces, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteAsync("{\"summary\":");
        await writer.WriteAsync(JsonSerializer.Serialize(summary, JobStore.Json));
        await writer.WriteAsync(",\"lines\":[");
        var first = true;
        await foreach (var json in rows.WithCancellation(cancellationToken))
        {
            await writer.WriteAsync(first ? string.Empty : ",");
            await writer.WriteAsync(traces ? json : JsonSerializer.Serialize(WithoutTraces(Read(json)), JobStore.Json));
            first = false;
        }

        await writer.WriteAsync("]}");
    }

    /// <summary>The summary as CSV: counts by kind and status, then each file's claims and payments, then provider-level adjustments.</summary>
    public static string SummaryCsv(ReconciliationSummary summary)
    {
        var text = new StringBuilder(ResultFiles.Row(["Measure", "Group", "Unit", "Value"]));
        text.Append(ResultFiles.Row(["Publication cutoff", null, "date", Day(summary.PublishedAsOf) ?? "none"]));
        foreach (var count in summary.Counts)
        {
            text.Append(ResultFiles.Row(["Rows", $"{count.Kind}, {count.Status}", count.Kind == "skipped" ? "claims" : "lines", Number(count.Lines)]));
        }

        foreach (var file in summary.Files)
        {
            text.Append(ResultFiles.Row(["Remittance claims read", $"file {file.File}", "claims", Number(file.ClaimsRead)]));
            text.Append(ResultFiles.Row(["Remittance claims skipped", $"file {file.File}", "claims", Number(file.ClaimsSkipped)]));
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
