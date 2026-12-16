using System.Globalization;
using BreakingB.Engine;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Tests;
using BreakingB.Pricing;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Licensed tier (TST-04): CMS's October 2026 ASC addenda, loaded under an accepted license, with the 2026 ASC wage index,
/// priced against First Coast's October 2026 ASC fee schedule for Florida: every row, at its CBSA. Skipped where the
/// maintainer's copies are not in data/licensed/, as in CI; it writes nothing, and reports counts and row positions only,
/// never codes. Expected amounts: asc-fl-oct-2026.xlsx, from https://medicare.fcso.com/data/fees/2026/asc-fl-oct-2026.xlsx,
/// retrieved 2026-12-12 (the Medicare contractor's published ASC amounts, column Price). Inputs: the addenda from
/// https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-payment-rates-addenda
/// and the 2026 and 2027 wage indexes from the CY 2026 and CY 2027 final rule pages, all retrieved 2026-12-12.
/// </summary>
public sealed class AscLicensedTests
{
    private const string Addenda = "october-2026-asc-approved-hcpcs-code-payment-rates.zip";
    private const string WageIndex = "2026-asc-wage-index.zip";
    private const string NextWageIndex = "2027-asc-wage-index.zip";
    private const string Contractor = "asc-fl-oct-2026.xlsx";
    private const string Page = "https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-payment-rates-addenda";
    private const string RulePage = "https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-regulations-and-notices/cms-1834-fc";
    private const string Terms = "Made-up terms.";

    private static readonly string Folder = Path.Combine(Repository.Root, "data", "licensed");

    private static readonly DateOnly Day = new(2026, 10, 15);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "asc.rate")]
    [Trait("Rule", "asc.wage-index")]
    public async Task Every_row_prices_as_the_contractor_lists_it()
    {
        LicensedFiles.Require(new[] { Addenda, WageIndex, NextWageIndex, Contractor }.Select(f => Path.Combine(Folder, f)));
        var rows = Rows(Path.Combine(Folder, Contractor)).ToList();
        var data = await LoadAsync(rows.Select(r => r.Code));

        var mismatched = new List<string>();
        foreach (var row in rows)
        {
            var line = new LineRequest { Id = "1", Code = row.Code, DateOfService = Day, Units = 1, Setting = AscSystem.Setting, Cbsa = row.Cbsa };
            var result = new PricingEngine([new AscSystem()]).Price(new PricingRequest { Lines = [line] }, data);
            var estimate = result.Requested?.Lines.Single().Estimates.SingleOrDefault();
            var fee = estimate?.Amounts[AmountKind.FeeSchedule];
            if (fee?.Value != row.Price)
            {
                // Reason codes and row positions only: a reason's text could quote a code.
                mismatched.Add($"row {row.Position}: {fee?.Reason?.Code ?? (fee is null ? "no estimate" : "amount differs")}");
            }
        }

        TestContext.Current.SendDiagnosticMessage($"ASC: {rows.Count} rows compared, {rows.Count(r => CodeShape.IsDental(r.Code))} of them dental, {mismatched.Count} differ");
        Assert.True(rows.Count > 400, $"{rows.Count} rows compared");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {rows.Count} differ, such as {string.Join(", ", mismatched.Take(20))}");
    }

    private static async Task<Snapshot> LoadAsync(IEnumerable<string> codes)
    {
        await using var bench = await Bench.CreateAsync("asc", "asc-wage-index");
        var addenda = "/files/zip/" + Addenda;
        bench.Cms.Page(Page, $"<p><a href=\"/license/ama?file={addenda}\">October 2026 ASC Approved HCPCS Code and Payment Rates</a></p>");
        bench.Cms.Page("https://www.cms.gov/license/ama?file=" + addenda, $"<h1>{Terms}</h1><form action=\"{addenda}\"><button>Accept</button></form>");
        bench.Cms.File(addenda, await File.ReadAllBytesAsync(Path.Combine(Folder, Addenda), Cancel));
        bench.Cms.Page(RulePage, "<p><a href=\"/files/zip/fy-2026-pre-reclass-wage-index.zip\">FY 2026 Pre-reclass Wage Index for Use in Calculating Payments Effective for Services Furnished Beginning January 1, 2026 Under the Revised ASC Payment System</a></p>");
        bench.Cms.Page(RulePage.Replace("cms-1834-fc", "cms-1850-fc", StringComparison.Ordinal), "<p><a href=\"/files/zip/fy-2027-pre-reclass-wage-index.zip\">FY 2027 Pre-reclass Wage Index for Use in Calculating Payments Effective for Services Furnished Beginning January 1, 2027 Under the Revised ASC Payment System</a></p>");
        bench.Cms.File("/files/zip/fy-2027-pre-reclass-wage-index.zip", await File.ReadAllBytesAsync(Path.Combine(Folder, NextWageIndex), Cancel));
        bench.Cms.File("/files/zip/fy-2026-pre-reclass-wage-index.zip", await File.ReadAllBytesAsync(Path.Combine(Folder, WageIndex), Cancel));
        await bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            -- The ADA notice confirmed, so the dental rows load and are compared too (CPT-11).
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @ada, 'x', 'admin');
            """,
            new { sha = PageText.Sha256(Terms), ada = BreakingB.Admin.DentalNotice.Sha256 });
        await bench.CheckAsync();
        var held = await bench.ListAsync<string>("SELECT concat_ws(': ', dataset_id, name, status, held_detail) FROM release.release WHERE status <> 'published' UNION ALL SELECT n::text FROM release.notice n");
        Assert.True(await bench.QueryAsync<long>("SELECT count(*) FROM release.release WHERE status = 'published'") == 3, string.Join("; ", held));
        await using var connection = await bench.Database.Source.OpenConnectionAsync(Cancel);
        var data = await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"));
        return data with { Codes = Sample.Codes(codes.Distinct(), []) };
    }

    // The workbook: four title rows, the header (HCPCS, Effective Date, MOD, Procedure Ind, Price, the reduced and penalty
    // prices, CBSA), then a row for each code and area.
    private static IEnumerable<ContractorRow> Rows(string path)
    {
        using var file = File.OpenRead(path);
        var table = Workbook.Read(file, Contractor);
        var header = table.Select((r, i) => (r, i)).First(x => x.r.Length > 10 && x.r[0] == "HCPCS" && x.r[4] == "Price" && x.r[10] == "CBSA").i;
        foreach (var (row, index) in table.Select((r, i) => (r, i)).Skip(header + 1))
        {
            if (row.Length > 10 && row[0].Length == 5 && row[2].Length == 0)
            {
                yield return new ContractorRow(index + 1, row[0], row[10].Length == 1 ? "0" + row[10] : row[10], decimal.Parse(row[4], NumberStyles.Number, CultureInfo.InvariantCulture));
            }
        }
    }

    private sealed record ContractorRow(int Position, string Code, string Cbsa, decimal Price);
}
