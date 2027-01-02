using System.Collections.Frozen;
using System.Globalization;
using BreakingB.Engine;
using BreakingB.Ingestion.Documents;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Tests;
using BreakingB.Pricing;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Licensed tier (TST-04, PS-07): made-up hospital outpatient claims of HCPCS Level II codes on November 17, 2026, each line
/// compared with what CMS's own two programs make of it: the Integrated Outpatient Code Editor V27.3, which decides what is
/// packaged, denied and discounted, and the OPPS Pricer 2026.2 v2.16.0, which pays it and takes the deductible and the
/// coinsurance. Both were run on 2027-01-01 (https://www.cms.gov/medicare/coding-billing/outpatient-code-editor-oce/quarterly-release-files
/// and https://www.cms.gov/pricersourcecodesoftware); opps-2026-10-claims.csv holds the claims and their results. The
/// hospitals are real ones of the 2026 impact file, rural sole community hospitals and ones with the 340B remedy offset
/// among them, taken to have met quality reporting. A line whose result is a status indicator is one the Pricer does not
/// pay, such as a drug, so only that the claim does not package it is compared. Claims CMS returns are left out. The data
/// files are the real ones, loaded under accepted licenses.
/// </summary>
public sealed class OppsProgramLicensedTests
{
    private const string Terms = "Made-up terms.";
    private const string Opps = "https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates";
    private const string Rules = "https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices";
    private const string Editor = "https://www.cms.gov/medicare/coding-billing/outpatient-code-editor-oce/quarterly-release-files";
    private const string AddendumB = "October-2026-OPPS-Addendum-B.zip";
    private const string AddendumA = "October-2026-OPPS-Addendum.zip";
    private const string RuleAddenda = "2026-nfrm-opps-addenda.zip";
    private const string NextAddenda = "2027-fr-opps-addenda-updated-11-10-2026.zip";
    private const string NextHospitals = "2027-fr-opps-facility-specific-impacts.zip";
    private const string Hospitals = "2026-nfrm-opps-facility-specific-impacts.zip";
    private const string CodeEditor = "i-oce-quarterly-data-files-v273-r0.zip";

    private static readonly string Folder = Path.Combine(Repository.Root, "data", "licensed");

    private static readonly DateOnly Day = new(2026, 11, 17);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private sealed record Expected(string Claim, string Ccn, decimal Deductible, string Line, string Code, string Modifier, decimal Units, string Paid, string Owed, string Coinsurance);

    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "PS-07")]
    [Trait("Rule", "opps.cost-sharing")]
    [Trait("Rule", "opps.multiple-procedures")]
    [Trait("Rule", "opps.packaging")]
    [Trait("Rule", "opps.rate")]
    [Trait("Rule", "opps.remedy-offset")]
    [Trait("Rule", "opps.rural-adjustment")]
    [Trait("Rule", "opps.wage-index")]
    public async Task Claims_are_packaged_discounted_and_paid_as_CMSs_own_programs_do()
    {
        var manual = Path.Combine(Folder, "manuals", "clm104c04.pdf");
        LicensedFiles.Require([.. new[] { AddendumB, AddendumA, RuleAddenda, Hospitals, NextAddenda, NextHospitals, CodeEditor }.Select(f => Path.Combine(Folder, f)), manual]);
        var rows = Report.Read("opps-2026-10-claims.csv").Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(Read).ToList();
        var roles = PaymentModifierReader.Read("claims-manual-04", Chunk.Split(DocumentText.Read(await File.ReadAllBytesAsync(manual, Cancel), "clm104c04.pdf"), true))
            .Where(r => r.Modifiers.Count > 0).ToDictionary(r => r.Role, r => (IReadOnlyList<string>)[.. r.Modifiers]);
        var data = await LoadAsync() with
        {
            Codes = Sample.Codes(rows.Select(r => r.Code).Distinct(), []),
            OppsProviders = Sample.MadeUp("opsf", rows.Select(r => r.Ccn).Distinct().ToFrozenDictionary(c => c, c => new OppsProvider(c, null, new DateOnly(2020, 1, 1), null, "00", "1", Sample.MadeUpRow))),
            PaymentModifiers = roles,
        };

        var differ = new List<string>();
        foreach (var claim in rows.GroupBy(r => r.Claim))
        {
            var request = new PricingRequest
            {
                Lines = [.. claim.Select(r => new LineRequest { Id = r.Line, Code = r.Code, Modifiers = r.Modifier.Length == 0 ? [] : roles[r.Modifier], DateOfService = Day, Units = r.Units, Setting = OppsSystem.Setting, Ccn = r.Ccn })],
                Deductibles = new Dictionary<int, Deductible> { [Day.Year] = claim.First().Deductible == 0 ? new(DeductibleStatus.Met) : new(DeductibleStatus.PartlyMet, claim.First().Deductible) },
            };
            var result = PricingEngine.Standard.Price(request, data).Requested!;
            foreach (var row in claim)
            {
                var estimates = result.Lines.Single(l => l.Line.Id == row.Line).Estimates;
                var opps = estimates.SingleOrDefault(e => e.System == "opps");
                var (allowed, patient) = (opps?.Amounts[AmountKind.Allowed], opps?.Amounts[AmountKind.PatientResponsibility]);
                var packaged = allowed?.Reason?.Code is ReasonCodes.NoSeparatePayment or ReasonCodes.MedicareDoesNotPay || allowed?.Value == 0;
                var matches = row.Paid switch
                {
                    "0.00" => opps is not null && packaged,
                    _ when !char.IsAsciiDigit(row.Paid[0]) => !packaged || allowed?.Reason?.Code == ReasonCodes.MedicareDoesNotPay,
                    _ => allowed?.Value == Money(row.Paid) && patient?.Value == Money(row.Owed) + Money(row.Coinsurance),
                };
                if (!matches)
                {
                    differ.Add($"claim {row.Claim} line {row.Line} ({row.Code}): CMS {row.Paid}, {row.Owed} + {row.Coinsurance}; here {Shown(allowed)}, {Shown(patient)}");
                }
            }
        }

        TestContext.Current.SendDiagnosticMessage($"OPPS programs: {rows.Select(r => r.Claim).Distinct().Count()} claims, {rows.Count} lines, {differ.Count} differ");
        Assert.True(differ.Count == 0, $"{differ.Count} of {rows.Count} differ:\n{string.Join("\n", differ.Take(30))}");
    }

    private static string Shown(Amount? amount) => amount is null ? "no estimate" : amount.Value?.ToString("0.00", CultureInfo.InvariantCulture) ?? amount.Reason?.Code ?? "a range";

    private static decimal Money(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);

    private static Expected Read(string line) =>
        line.TrimEnd('\r').Split(',') is [var claim, var ccn, var deductible, var id, var code, var modifier, var units, var paid, var owed, var coinsurance]
            ? new(claim, ccn, Money(deductible), id, code, modifier, Money(units), paid, owed, coinsurance)
            : throw new InvalidDataException(line);

    private static async Task<Snapshot> LoadAsync()
    {
        await using var bench = await Bench.CreateAsync("opps", "opps-apc", "opps-rule", "opps-hospitals", "ioce");
        await bench.SetAsync(new() { Bounds = new() { ExtremeShare = 100, LargeChangeShare = 100, RowChangePercent = 100 } });
        async Task File(string name, string license)
        {
            var path = "/files/zip/" + name;
            if (license.Length > 0)
            {
                bench.Cms.Page(license + path, $"<h1>{Terms}</h1><form action=\"{path}\"><button>Accept</button></form>");
            }

            bench.Cms.File(path, await System.IO.File.ReadAllBytesAsync(Path.Combine(Folder, name), Cancel));
        }

        const string Ama = "https://www.cms.gov/license/ama?file=";
        const string Aha = "https://www.cms.gov/apps/aha/license.asp?file=";
        await File(AddendumB, Ama);
        await File(AddendumA, Ama);
        await File(RuleAddenda, Ama);
        await File(Hospitals, "");
        await File(NextAddenda, Ama);
        await File(NextHospitals, "");
        await File(CodeEditor, Aha);
        var quarter = new Uri(Opps).AbsolutePath + "/october-2026-addendum";
        bench.Cms.Page(Opps, $"<p><a href=\"{quarter}-b\">October 2026</a></p><p><a href=\"{quarter}\">October 2026</a></p>");
        bench.Cms.Page(Opps + "/october-2026-addendum-b", $"<p><a href=\"/license/ama?file=/files/zip/{AddendumB}\">Addendum B</a></p>");
        bench.Cms.Page(Opps + "/october-2026-addendum", $"<p><a href=\"/license/ama?file=/files/zip/{AddendumA}\">Addendum A</a></p>");
        bench.Cms.Page(Rules + "/cms-1834-fc", $"<p><a href=\"/license/ama?file=/files/zip/{RuleAddenda}\">2026 NFRM OPPS Addenda</a></p><p><a href=\"/files/zip/{Hospitals}\">2026 NFRM OPPS Facility Specific Impacts</a></p>");
        bench.Cms.Page(Rules + "/cms-1850-fc", $"<p><a href=\"/license/ama?file=/files/zip/{NextAddenda}\">2027 FR OPPS Addenda - Updated 11/10/2026</a></p><p><a href=\"/files/zip/{NextHospitals}\">2027 FR OPPS Facility Specific Impacts</a></p>");
        bench.Cms.Page(Editor, $"<h2>October 2026</h2><ul><li><a href=\"/apps/aha/license.asp?file=/files/zip/{CodeEditor}\">I/OCE Quarterly Data Files V273.R0</a></li></ul>");
        await bench.CheckAsync();
        await bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ioce', 'use', @sha, 'x', 'admin');
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            """,
            new { sha = PageText.Sha256(Terms) });
        await bench.CheckAsync();
        var states = await bench.ListAsync<string>("SELECT concat_ws(': ', dataset_id, name, status, held_detail) FROM release.release");
        Assert.True(await bench.QueryAsync<long>("SELECT count(*) FROM release.release WHERE status = 'published'") == 7, string.Join("; ", states));
        await using var connection = await bench.Database.Source.OpenConnectionAsync(Cancel);
        return await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"));
    }
}
