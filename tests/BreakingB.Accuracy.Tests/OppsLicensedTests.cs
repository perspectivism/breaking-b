using System.Collections.Frozen;
using BreakingB.Engine;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Tests;
using BreakingB.Pricing;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Licensed tier (TST-04): CMS's October 2026 OPPS Addendum B, loaded under an accepted license, priced for every row the
/// OPPS pays on its own, one line at a time, at a made-up hospital whose wage index is 1, which met quality reporting
/// and is neither in addendum R nor rural. The CY 2026 final rule's steps (90 FR 53448, section II.H) then leave the
/// national unadjusted rate as it is, so each estimate must equal the rate Addendum B publishes: the testing strategy's
/// "published rates before wage adjustment". Comprehensive (J1) rows need addendum A and are left out; drugs (G and K),
/// whose rates have three decimals, are priced for a thousand units. Skipped where the
/// maintainer's copy is not in data/licensed/, as in CI; it writes nothing, and reports counts and row positions only,
/// never codes. Expected amounts: October-2026-OPPS-Addendum-B.zip, column Payment Rate, through the license page of
/// https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates,
/// retrieved 2026-12-12.
/// </summary>
public sealed class OppsLicensedTests
{
    private const string Addendum = "October-2026-OPPS-Addendum-B.zip";
    private const string Page = "https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates";
    private const string Terms = "Made-up terms.";
    private const string Hospital = "SYN001";

    private static readonly string Folder = Path.Combine(Repository.Root, "data", "licensed");

    private static readonly DateOnly Day = new(2026, 10, 15);

    // Paid at a rate of their own when alone on a claim (addendum D1).
    private static readonly FrozenSet<string> Alone = FrozenSet.Create("G", "J2", "K", "Q1", "Q2", "Q3", "R", "S", "S1", "T", "U", "V");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Rule", "opps.rate")]
    [Trait("Rule", "opps.wage-index")]
    public async Task Every_row_paid_alone_prices_at_its_published_rate_where_the_wage_index_is_1()
    {
        LicensedFiles.Require(Path.Combine(Folder, Addendum));
        var data = await LoadAsync();
        var rows = data.Opps.Releases.Single().Data.Codes.Where(r => Alone.Contains(r.Value.Indicator) && r.Value.Rate is not null).ToList();
        data = data with
        {
            Codes = Sample.Codes(data.Opps.Releases.Single().Data.Codes.Keys, []),
            OppsHospitals = Sample.MadeUp("opps-hospitals", new Dictionary<string, OppsHospital> { [Hospital] = new(Hospital, "Made-up hospital", "99", false, 1, false, Sample.MadeUpRow) }.ToFrozenDictionary()),
            OppsProviders = Sample.MadeUp("opsf", new Dictionary<string, OppsProvider> { [Hospital] = new(Hospital, null, new DateOnly(2020, 1, 1), null, "00", "1", Sample.MadeUpRow) }.ToFrozenDictionary()),
            OppsRule = Sample.MadeUp("opps-rule", new OppsRule(
                FrozenDictionary<string, OppsRank>.Empty,
                FrozenDictionary<(string, string), OppsComplexity>.Empty,
                FrozenDictionary<string, OppsComposite>.Empty,
                FrozenDictionary<string, FileRow>.Empty)),
        };

        var mismatched = new List<string>();
        foreach (var (code, row) in rows)
        {
            // A drug's rate has three decimals: a thousand units show them all, as for Part B drugs.
            var units = row.Indicator is "G" or "K" ? 1000 : 1;
            var line = new LineRequest { Id = "1", Code = code, DateOfService = Day, Units = units, Setting = OppsSystem.Setting, Ccn = Hospital };
            var estimate = Sample.Price(line, data);
            var fee = estimate.Amounts[AmountKind.FeeSchedule];
            if (estimate.System != "opps" || fee.Value != row.Rate * units)
            {
                // Reason codes and row positions only: a reason's text could quote a code.
                mismatched.Add($"row {row.Row.Number}: {fee.Reason?.Code ?? (estimate.System != "opps" ? estimate.System : "amount differs")}");
            }
        }

        // Dental rows, under the ADA notice, priced like the others: the addendum publishes rates for some of them.
        var dental = rows.Count(r => CodeShape.IsDental(r.Key));
        TestContext.Current.SendDiagnosticMessage($"OPPS: {rows.Count} rows compared, {dental} of them dental, {mismatched.Count} differ");
        Assert.True(dental > 0, "No dental row was compared.");
        Assert.True(rows.Count > 2000, $"{rows.Count} rows compared");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {rows.Count} differ, such as {string.Join(", ", mismatched.Take(20))}");
    }

    private static async Task<Snapshot> LoadAsync()
    {
        await using var bench = await Bench.CreateAsync("opps");
        var file = "/files/zip/" + Addendum;
        bench.Cms.Page(Page, "<p><a href=\"/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates/october-2026-addendum-b\">October 2026 - Updated 10/15/2026</a></p>");
        bench.Cms.Page(Page + "/october-2026-addendum-b", $"<p><a href=\"/license/ama?file={file}\">Addendum B - Updated 10/15/2026</a></p>");
        bench.Cms.Page("https://www.cms.gov/license/ama?file=" + file, $"<h1>{Terms}</h1><form action=\"{file}\"><button>Accept</button></form>");
        bench.Cms.File(file, await File.ReadAllBytesAsync(Path.Combine(Folder, Addendum), Cancel));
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
        Assert.True(await bench.QueryAsync<long>("SELECT count(*) FROM release.release WHERE status = 'published'") == 1, string.Join("; ", held));
        await using var connection = await bench.Database.Source.OpenConnectionAsync(Cancel);
        return await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"));
    }
}
