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
/// retrieved 2026-12-12 (the Medicare contractor's published ASC amounts: column Price, and the reduced prices for a
/// manufacturer's credit, columns FB Mod Reduced Price and FC Mod Reduced Price, zero where there is none; and the Penalty
/// columns, the same three for a center that missed quality reporting). Inputs: the addenda from
/// https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-payment-rates-addenda
/// and the 2026 and 2027 wage indexes from the CY 2026 and CY 2027 final rule pages, all retrieved 2026-12-12. For 2027,
/// before any contractor's amounts exist, the CY 2027 final rule's addenda are priced against the conversion factor its
/// text states.
/// </summary>
public sealed class AscLicensedTests
{
    private const string Addenda = "october-2026-asc-approved-hcpcs-code-payment-rates.zip";
    private const string WageIndex = "2026-asc-wage-index.zip";
    private const string NextAddenda = "2027-fr-addendum-aa-bb-dd1-dd2-ee-ff-updated-11-10-2026.zip";
    private const string NextWageIndex = "2027-asc-wage-index.zip";
    private const string Pairs = "january-2026-asc-code-pairs.zip";
    private const string PairAddenda = "january-2026-asc-approved-hcpcs-code-payment-rates.zip";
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
    [Trait("Rule", "asc.device-credit")]
    [Trait("Rule", "asc.quality-reporting")]
    [Trait("Rule", "asc.rate")]
    [Trait("Rule", "asc.wage-index")]
    public async Task Every_row_prices_as_the_contractor_lists_it()
    {
        LicensedFiles.Require(new[] { Addenda, WageIndex, NextWageIndex, Contractor }.Select(f => Path.Combine(Folder, f)));
        var rows = Rows(Path.Combine(Folder, Contractor)).ToList();
        var data = await LoadAsync(rows.Select(r => r.Code));

        var mismatched = new List<string>();
        foreach (var (row, met, modifier, expected) in rows.SelectMany(r => new[] { (Met: true, Prices: r.Prices), (Met: false, Prices: r.Penalties) }.SelectMany(p => new[] { (r, p.Met, "", p.Prices.Whole), (r, p.Met, "FB", p.Prices.Full > 0 ? p.Prices.Full : p.Prices.Whole), (r, p.Met, "FC", p.Prices.Partial > 0 ? p.Prices.Partial : p.Prices.Whole) })))
        {
            var line = new LineRequest { Id = "1", Code = row.Code, Modifiers = modifier.Length > 0 ? [modifier] : [], DateOfService = Day, Units = 1, Setting = AscSystem.Setting, Cbsa = row.Cbsa, MetQualityReporting = met };
            var result = new PricingEngine([new AscSystem()]).Price(new PricingRequest { Lines = [line] }, data);
            var estimate = result.Requested?.Lines.Single().Estimates.SingleOrDefault();
            var fee = estimate?.Amounts[AmountKind.FeeSchedule];
            // CMS works the penalty prices out from weights more exact than it publishes: of 260 lowered prices, 103 are a cent off.
            if (fee?.Value is not { } amount || Math.Abs(amount - expected) > (met ? 0 : 0.01m))
            {
                // Reason codes and row positions only: a reason's text could quote a code.
                mismatched.Add($"row {row.Position} {modifier}{(met ? "" : " penalty")}: {fee?.Reason?.Code ?? (fee is null ? "no estimate" : "amount differs")}");
            }
        }

        TestContext.Current.SendDiagnosticMessage($"ASC: {rows.Count} rows compared, {rows.Count(r => CodeShape.IsDental(r.Code))} of them dental, {rows.Count(r => r.Prices.Full > 0)} with reduced prices, {rows.Count(r => r.Penalties.Whole < r.Prices.Whole)} with a lower penalty price, {mismatched.Count} differ");
        Assert.True(rows.Count > 400 && rows.Count(r => r.Prices.Full > 0 && r.Prices.Partial > 0) > 70 && rows.Count(r => r.Penalties.Whole < r.Prices.Whole) > 250, $"{rows.Count} rows compared, {rows.Count(r => r.Prices.Full > 0)} with reduced prices");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {rows.Count * 6} differ, such as {string.Join(", ", mismatched.Take(20))}");
    }

    /// <summary>
    /// Every 2027 row with a relative weight pays the weight times the ASC conversion factor, $57.721 for centers that met
    /// quality reporting (CY 2027 OPPS/ASC final rule, section XIII, the ASC conversion factor, FR Doc. 2026-22739,
    /// https://www.federalregister.gov/documents/2026/11/06/2026-22739, retrieved 2026-12-18), half of it wage adjusted
    /// (42 CFR 416.172(c)). The weights are addenda AA's and BB's own, which Breaking B does not read.
    /// </summary>
    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ENG-11")]
    [Trait("Rule", "asc.rate")]
    public async Task Every_weighted_row_of_the_2027_rule_pays_its_conversion_factor()
    {
        const decimal factor = 57.721m;
        var day = new DateOnly(2027, 1, 15);
        LicensedFiles.Require(new[] { Addenda, NextAddenda, WageIndex, NextWageIndex }.Select(f => Path.Combine(Folder, f)));
        var weights = Weights(Path.Combine(Folder, NextAddenda));
        var data = await LoadAsync(weights.Keys);
        var rates = data.Asc.On(day)!;
        Assert.Contains(data.AscRule.Releases, r => r.Release == rates.Release);

        // The area whose index is furthest from 1, so a rate left unadjusted would show.
        var area = data.AscWageIndex.On(day)!.Data.Areas.Values.MaxBy(a => a.Value)!;
        var (compared, mismatched) = (0, new List<string>());
        foreach (var (code, weight) in weights)
        {
            var line = new LineRequest { Id = "1", Code = code, DateOfService = day, Units = 1, Setting = AscSystem.Setting, Cbsa = area.Area };
            var estimate = new PricingEngine([new AscSystem()]).Price(new PricingRequest { Lines = [line] }, data).Requested!.Lines.Single().Estimates.Single();
            var national = decimal.Round(weight * factor, 2, MidpointRounding.AwayFromZero);
            var expected = decimal.Round((national * 0.5m * area.Value) + (national * 0.5m), 2, MidpointRounding.AwayFromZero);
            compared++;

            // The published weight has four decimals, so a rate in the thousands can differ by a few cents.
            if (estimate.Amounts[AmountKind.FeeSchedule].Value is not { } fee || Math.Abs(fee - expected) > 0.01m + (0.00005m * factor * area.Value))
            {
                mismatched.Add($"row {rates.Data.Find(code)?.Row.Number}: {estimate.Amounts[AmountKind.FeeSchedule].Reason?.Code ?? "amount differs"}");
            }
        }

        TestContext.Current.SendDiagnosticMessage($"ASC 2027: {compared} weighted rows compared, {mismatched.Count} differ");
        Assert.True(compared > 4000, $"{compared} rows compared");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {compared} differ, such as {string.Join(", ", mismatched.Take(20))}");
    }

    /// <summary>
    /// The code pair file's "Procedure Percent Multiplier" is the share removed, not the share paid (chapter 14, 40.7): every
    /// share above zero in January 2026's file is the procedure's device portion (addendum FF) over its rate (addendum AA).
    /// Both files are CMS's, retrieved 2026-12-18 and 2026-12-12; the addenda's addendum FF is one Breaking B does not read.
    /// </summary>
    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Rule", "asc.device-offset")]
    public void Every_pairs_share_is_the_device_portion_of_the_procedures_rate()
    {
        LicensedFiles.Require(new[] { Pairs, PairAddenda }.Select(f => Path.Combine(Folder, f)));
        var rates = Column(Path.Combine(Folder, PairAddenda), "Addendum AA", "Payment Rate");
        var devices = Column(Path.Combine(Folder, PairAddenda), "Addendum FF", "Device Portion");
        var shares = Records(Path.Combine(Folder, Pairs), "ASC Code Pair File").Where(r => r[0].Length == 5).Select((r, i) => (Position: i + 1, Procedure: r[1], Share: Number(r[2])!.Value)).Where(r => r.Share > 0).ToList();

        // The published share has four decimals.
        var mismatched = shares.Where(r => Math.Abs((devices[r.Procedure] / rates[r.Procedure]) - r.Share) > 0.0001m).Select(r => r.Position).ToList();

        TestContext.Current.SendDiagnosticMessage($"ASC code pairs: {shares.Count} shares compared, {mismatched.Count} differ");
        Assert.Equal(74, shares.Count);
        Assert.Empty(mismatched);
    }

    // The relative weight of each code in addenda AA and BB, from the archive's comma-separated copies.
    private static Dictionary<string, decimal> Weights(string path) =>
        new(Column(path, "Addenda AA", "Payment Weight").Concat(Column(path, "Addenda BB", "Payment Weight")));

    // Each code's number under a heading of one table of an archive, from its comma-separated copy.
    private static Dictionary<string, decimal> Column(string path, string table, string heading)
    {
        var values = new Dictionary<string, decimal>();
        var column = -1;
        foreach (var row in Records(path, table))
        {
            if (column < 0)
            {
                column = row[0] == "HCPCS Code" ? Array.FindIndex(row, c => c.Contains(heading, StringComparison.Ordinal)) : -1;
            }
            else if (row[0].Length == 5 && Number(row[column]) is { } value)
            {
                values[row[0]] = value;
            }
        }

        return values;
    }

    private static List<string[]> Records(string path, string table)
    {
        using var archive = System.IO.Compression.ZipFile.OpenRead(path);
        var entry = archive.Entries.Single(e => e.Name.Contains(table, StringComparison.Ordinal) && e.Name.EndsWith(".csv", StringComparison.Ordinal));
        using var reader = new CsvHelper.CsvReader(new StreamReader(entry.Open(), System.Text.Encoding.Latin1), new CsvHelper.Configuration.CsvConfiguration(CultureInfo.InvariantCulture) { HasHeaderRecord = false, BadDataFound = null });
        var rows = new List<string[]>();
        while (reader.Read())
        {
            rows.Add(reader.Parser.Record!);
        }

        return rows;
    }

    private static decimal? Number(string text) => decimal.TryParse(text.Replace("$", "", StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static async Task<Snapshot> LoadAsync(IEnumerable<string> codes)
    {
        // The 2027 rule's rates where the maintainer has them.
        var next = Path.Combine(Folder, NextAddenda);
        string[] datasets = File.Exists(next) ? ["asc", "asc-rule", "asc-wage-index"] : ["asc", "asc-wage-index"];
        await using var bench = await Bench.CreateAsync(datasets);
        var addenda = "/files/zip/" + Addenda;
        bench.Cms.Page(Page, $"<p><a href=\"/license/ama?file={addenda}\">October 2026 ASC Approved HCPCS Code and Payment Rates</a></p>");
        bench.Cms.Page("https://www.cms.gov/license/ama?file=" + addenda, $"<h1>{Terms}</h1><form action=\"{addenda}\"><button>Accept</button></form>");
        bench.Cms.File(addenda, await File.ReadAllBytesAsync(Path.Combine(Folder, Addenda), Cancel));
        bench.Cms.Page(RulePage, "<p><a href=\"/files/zip/fy-2026-pre-reclass-wage-index.zip\">FY 2026 Pre-reclass Wage Index for Use in Calculating Payments Effective for Services Furnished Beginning January 1, 2026 Under the Revised ASC Payment System</a></p>");
        if (datasets.Contains("asc-rule"))
        {
            bench.Cms.Page($"https://www.cms.gov/license/ama?file=/files/zip/{NextAddenda}", $"<h1>{Terms}</h1><form action=\"/files/zip/{NextAddenda}\"><button>Accept</button></form>");
            bench.Cms.File("/files/zip/" + NextAddenda, await File.ReadAllBytesAsync(next, Cancel));
        }

        bench.Cms.Page(RulePage.Replace("cms-1834-fc", "cms-1850-fc", StringComparison.Ordinal), $"<p><a href=\"/license/ama?file=/files/zip/{NextAddenda}\">2027 FR Addendum AA,BB, DD1, DD2, EE, and FF - Updated 11/19/2026</a></p>" + "<p><a href=\"/files/zip/fy-2027-pre-reclass-wage-index.zip\">FY 2027 Pre-reclass Wage Index for Use in Calculating Payments Effective for Services Furnished Beginning January 1, 2027 Under the Revised ASC Payment System</a></p>");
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
        Assert.True(await bench.QueryAsync<long>("SELECT count(*) FROM release.release WHERE status = 'published'") == datasets.Length + 1, string.Join("; ", held));
        await using var connection = await bench.Database.Source.OpenConnectionAsync(Cancel);
        var data = await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"));
        return data with { Codes = Sample.Codes(codes.Distinct(), ["FB", "FC"]) };
    }

    // The workbook: four title rows, the header (HCPCS, Effective Date, MOD, Procedure Ind, Price, the reduced and penalty
    // prices, CBSA), then a row for each code and area.
    private static IEnumerable<ContractorRow> Rows(string path)
    {
        using var file = File.OpenRead(path);
        var table = Workbook.Read(file, Contractor);
        var header = table.Select((r, i) => (r, i)).First(x => x.r.Length > 10 && x.r[0] == "HCPCS" && x.r[4] == "Price" && x.r[7] == "Penalty Price" && x.r[10] == "CBSA").i;
        foreach (var (row, index) in table.Select((r, i) => (r, i)).Skip(header + 1))
        {
            if (row.Length > 10 && row[0].Length == 5 && row[2].Length == 0)
            {
                yield return new ContractorRow(index + 1, row[0], row[10].Length == 1 ? "0" + row[10] : row[10], new(Amount(row[4]), Amount(row[5]), Amount(row[6])), new(Amount(row[7]), Amount(row[8]), Amount(row[9])));
            }
        }
    }

    private static decimal Amount(string text) => text.Length == 0 ? 0 : decimal.Round(decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);

    private sealed record ContractorRow(int Position, string Code, string Cbsa, Listed Prices, Listed Penalties);

    private sealed record Listed(decimal Whole, decimal Partial, decimal Full);
}
