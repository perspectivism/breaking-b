using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Reading;
using BreakingB.Engine;
using BreakingB.Pricing;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Payment reconciliation over REST on SYNTHETIC 837 and 835 files (RCN-01 to RCN-05). Amounts come from
/// <see cref="TestWorld"/>, so they are arithmetic only: one drug line is 3 units at $10.00 (synthetic), $30.00 allowed,
/// and its Medicare payment is the allowed amount less the deductible and coinsurance the remittance reports, less 2%
/// sequestration (the steps CostSharingTests checks).
/// </summary>
public sealed class ReconciliationApiTests(JobApiTests.Factory api) : IClassFixture<JobApiTests.Factory>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // Charge 45 - 15 - 6 - 0.48 = 23.52 paid; (30 - 6) x 0.98 = 23.52 estimated.
    private static readonly Adjustment[] AsEstimated = [new("CO", "45", 15m), new("PR", "2", 6m), new("CO", "253", 0.48m)];

    // A first payment on 25.00 allowed, then the same amounts taken back: 45 - 20 - 5 - 0.40 = 19.60.
    private static readonly Adjustment[] First = [new("CO", "45", 20m), new("PR", "2", 5m), new("CO", "253", 0.40m)];

    private static IEnumerable<string> Paid(string claim) => [.. Synthetic835.Claim(claim, 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated)];

    private static IEnumerable<string> PaidFirst(string claim) => [.. Synthetic835.Claim(claim, 45m, 19.60m, 5m), .. Synthetic835.Line(TestWorld.Drug, 45m, 19.60m, 25m, First)];

    private static IEnumerable<string> TakenBack(string claim) =>
        [.. Synthetic835.Claim(claim, -45m, -19.60m, -5m, "22"), .. Synthetic835.Line(TestWorld.Drug, -45m, -19.60m, -25m, First.Select(a => a with { Amount = -a.Amount }))];

    /// <summary>The claim sent again with a cane, denied, beside the drug: 45 + 80 = 125 billed.</summary>
    private static IEnumerable<string> Changed(string claim) => [.. Synthetic835.Claim(claim, 125m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated), .. Cane];

    private static IEnumerable<string> Cane => Synthetic835.Line(TestWorld.Cane, 80m, 0m, 0m, [new("CO", "TEST1", 80m)], modifiers: "NU");

    /// <summary>CMS: a claim with status 22 negates the original, and another gives the corrected amounts (docs/bulk-and-edi.md, S28).</summary>
    [Fact]
    [Trait("Req", "RCN-02")]
    public async Task A_payment_taken_back_says_so_once_and_the_one_that_replaced_it_is_compared()
    {
        var client = api.As("owner-taken-back");
        string[] names = ["TESTBACK", "TESTFIXED", "TESTLATER", "TESTPAIDTHENBACK", "TESTTWICE", "TESTSHARED", "TESTUNREAD", "TESTSAMEDAY", "TESTSTANDS", "TESTOTHERCHARGE"];
        var location = await PricedJobAsync(client,
        [
            .. names.SelectMany(n => (IEnumerable<string>)[Synthetic837.Claim(n), .. Synthetic837.Line(1, TestWorld.Drug)]),

            // Sent again with a line added, so its charge is another.
            Synthetic837.Claim("TESTCHANGED"), .. Synthetic837.Line(1, TestWorld.Drug), .. Synthetic837.Line(2, TestWorld.Cane, units: "1", charge: "80", modifiers: "NU"),
        ]);

        // The later file is added first: the day each was paid orders them, not the order they were added in.
        await AttachAsync(client, location, Synthetic835.File(
            7.84m,
            [
                .. TakenBack("TESTBACK"),
                .. TakenBack("TESTFIXED"), .. Paid("TESTFIXED"),
                .. TakenBack("TESTLATER"),
                .. TakenBack("TESTPAIDTHENBACK"),
                .. TakenBack("TESTTWICE"), .. Paid("TESTTWICE"), .. Paid("TESTTWICE"),

                // Another claim with the same number and charge was never taken back: neither is certain.
                .. TakenBack("TESTSHARED"), .. Paid("TESTSHARED"),

                .. TakenBack("TESTCHANGED"), .. Changed("TESTCHANGED"),

                // All on one day: the charge tells the payment taken back from the one that replaced it.
                .. PaidFirst("TESTSAMEDAY"), .. TakenBack("TESTSAMEDAY"), .. Changed("TESTSAMEDAY"),

                .. Paid("TESTUNREAD"),

                // One of two payments of the same charge is taken back, so the other still stands.
                .. TakenBack("TESTSTANDS"),

                // The payment taken back was for the claim sent again with another line, all in one new charge.
                .. Synthetic835.Claim("TESTOTHERCHARGE", -125m, -23.52m, -6m, "22"), .. Synthetic835.Line(TestWorld.Cane, -125m, -23.52m, -30m, [new("CO", "45", -95m), new("PR", "2", -6m), new("CO", "253", -0.48m)], modifiers: "NU"),
            ],
            paid: "20261110"));
        await AttachAsync(client, location, Synthetic835.File(
            121.52m,
            [
                .. PaidFirst("TESTSTANDS"), .. Paid("TESTSTANDS"),
                .. PaidFirst("TESTFIXED"), .. PaidFirst("TESTPAIDTHENBACK"), .. PaidFirst("TESTCHANGED"), .. PaidFirst("TESTUNREAD"),
                .. Synthetic835.Claim("TESTSHARED", 80m, 0m), .. Cane,
            ],
            paid: "20261010"));
        await AttachAsync(client, location, Synthetic835.File(23.52m, Paid("TESTLATER"), paid: "20261210"));

        // A file whose reading did not finish counts for nothing, what it takes back included.
        var job = Guid.Parse(location[(location.LastIndexOf('/') + 1)..]);
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync("INSERT INTO job.remittance_file (job_id, file, attached_at, payments, claims_read, claims_skipped) VALUES (@job, 9, now(), '[]', 1, 0)", new { job });
            await ReconciliationStore.AddClaimsAsync(connection, job, 9, [new RemittanceClaim(1, "1", "TESTUNREAD", RemittanceClaim.Reversal, -45m, -19.60m, null, [], [], []) { Paid = new DateOnly(2026, 11, 10) }], Cancel);
        }

        await api.RunJobsAsync();
        var rows = await RowsAsync(client, location);

        foreach (var name in (string[])["TESTBACK", "TESTPAIDTHENBACK"])
        {
            var back = Row(rows, name);
            Assert.Equal(("matched", "needs_review"), (back.GetProperty("kind").GetString(), Status(back)));
            Assert.Equal(["payment_taken_back"], Reasons(back));
            Assert.Equal(-19.60m, back.GetProperty("remittance").GetProperty("payment").GetMoney());
        }

        foreach (var name in (string[])["TESTFIXED", "TESTLATER"])
        {
            var replaced = Row(rows, name);
            Assert.Equal("matches_estimate", Status(replaced));
            Assert.Equal(["payment_corrected"], Reasons(replaced));
            Assert.Equal((23.52m, 23.52m, 0m), Amounts(replaced, "Payment"));
        }

        // The same drug line, and in the claim sent again the line it added, which Medicare denied.
        foreach (var name in (string[])["TESTCHANGED", "TESTSAMEDAY"])
        {
            var changed = rows.Where(r => r.GetProperty("controlNumber").GetString() == name).ToList();
            Assert.Equal(2, changed.Count);
            Assert.All(changed, r => Assert.Contains("payment_corrected", Reasons(r)));
            Assert.Equal((23.52m, 23.52m, 0m), Amounts(changed.Single(r => Status(r) == "matches_estimate"), "Payment"));
        }

        Assert.Contains(rows, r => r.GetProperty("controlNumber").GetString() == "TESTCHANGED" && Status(r) == "denied");

        // No line of it answers the job's, and both sides still say it was taken back.
        var other = rows.Where(r => r.GetProperty("controlNumber").GetString() == "TESTOTHERCHARGE").ToList();
        Assert.Equal(2, other.Count);
        Assert.All(other, r => Assert.Equal(("unmatched", "payment_taken_back"), (Status(r), Reasons(r)[^1])));

        foreach (var name in (string[])["TESTTWICE", "TESTSHARED", "TESTUNREAD", "TESTSTANDS"])
        {
            Assert.All(rows.Where(r => r.GetProperty("controlNumber").GetString() == name), r => Assert.Equal(("needs_review", "match_uncertain"), (Status(r), Assert.Single(Reasons(r)))));
        }

        // One row for each certain claim, then the uncertain ones: a priced line and every remittance line of its number.
        Assert.Equal(4 + 2 + 2 + 2 + (1 + 3) + (1 + 3) + (1 + 2) + (1 + 3), rows.Count);
    }

    /// <summary>What Medicare pays after another insurer is not estimated (spec, Explicit exclusions), so only the allowed amount is compared.</summary>
    [Fact]
    [Trait("Req", "RCN-02")]
    [Trait("Req", "RCN-03")]
    public async Task A_payment_after_another_insurers_is_not_compared_and_says_why()
    {
        var client = api.As("owner-other-insurer");
        string[] names = ["TESTPART", "TESTWHOLE", "TESTNOTHING", "TESTCLAIMWIDE", "TESTMORE", "TESTDENIED"];
        var location = await PricedJobAsync(client, names.SelectMany(n => (IEnumerable<string>)[Synthetic837.Claim(n), .. Synthetic837.Line(1, TestWorld.Drug)]));
        await AttachAsync(client, location, Synthetic835.File(
            37.92m,
            [
                .. Synthetic835.Claim("TESTPART", 45m, 9.80m, 0m, "2"), .. Synthetic835.Line(TestWorld.Drug, 45m, 9.80m, 30m, [new("CO", "45", 15m), new("OA", "23", 20m), new("CO", "253", 0.20m)]),
                .. Synthetic835.Claim("TESTWHOLE", 45m, 0m, 0m, "2"), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 30m, [new("CO", "45", 15m), new("OA", "23", 30m)]),
                .. Synthetic835.Claim("TESTNOTHING", 45m, 0m, 0m, "2"), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [new("OA", "23", 45m)]),
                .. Synthetic835.Claim("TESTCLAIMWIDE", 45m, 13.52m, 6m, "2", [new("OA", "23", 10m)]), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated),
                .. Synthetic835.Claim("TESTMORE", 45m, 4.80m, 0m, "2"), .. Synthetic835.Line(TestWorld.Drug, 45m, 4.80m, 30m, [new("CO", "45", 15m), new("OA", "23", 20m), new("CO", "253", 0.20m), new("CO", "TEST1", 5m)]),
                .. Synthetic835.Claim("TESTDENIED", 45m, 0m, 0m, "2", [new("OA", "23", 10m)]), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [new("CO", "TEST1", 45m)]),
            ]));
        await api.RunJobsAsync();
        var rows = await RowsAsync(client, location);
        foreach (var name in (string[])["TESTPART", "TESTWHOLE", "TESTCLAIMWIDE"])
        {
            var row = Row(rows, name);
            Assert.Equal("needs_review", Status(row));
            Assert.Equal(["another_insurer_paid_first"], Reasons(row));
            var compared = Assert.Single(row.GetProperty("comparisons").EnumerateArray());
            Assert.Equal(0m, compared.GetProperty("allowedDifference").GetMoney());
            Assert.Equal(JsonValueKind.Null, compared.GetProperty("paymentDifference").ValueKind);
        }

        // Nothing allowed because the other insurer paid it all is not a denial, nor less than the estimate.
        var nothing = Row(rows, "TESTNOTHING");
        Assert.Equal(("needs_review", "another_insurer_paid_first"), (Status(nothing), Assert.Single(Reasons(nothing))));
        Assert.Equal(JsonValueKind.Null, Assert.Single(nothing.GetProperty("comparisons").EnumerateArray()).GetProperty("allowedDifference").ValueKind);

        // Another adjustment that also lowers Medicare's payment is still named, without the one it now explains.
        var more = Row(rows, "TESTMORE");
        Assert.Equal(["another_insurer_paid_first", "adjustments_not_interpreted"], Reasons(more));
        Assert.Contains("(CO-TEST1)", more.GetProperty("reasons")[1].GetProperty("text").GetString(), StringComparison.Ordinal);

        // A line Medicare denied on such a claim is denied, and says so too.
        var denied = Row(rows, "TESTDENIED");
        Assert.Equal(("denied", "another_insurer_paid_first"), (Status(denied), Assert.Single(Reasons(denied))));

        // What the adjustment took off Medicare's payment, not what the other insurer paid.
        Assert.Contains("Less because another insurer paid first", Row(rows, "TESTPART").GetProperty("remittance").GetProperty("adjustments").EnumerateArray().Select(a => a.GetProperty("meaning").GetString()));
    }

    [Fact]
    [Trait("Req", "BULK-05")]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "RCN-02")]
    [Trait("Req", "RCN-03")]
    [Trait("Req", "RCN-05")]
    public async Task Each_line_of_an_attached_835_is_compared_with_the_estimate_recalculated_with_what_it_reports()
    {
        var client = api.As("owner-reconcile");
        var location = await PricedJobAsync(client, Enumerable.Range(1, 6).SelectMany(n => n == 5
            ? (IEnumerable<string>)[Synthetic837.Claim("TESTCLAIM5"), .. Synthetic837.Line(1, TestWorld.Unpriced, units: "1", modifiers: "NU", date: "20260501")]
            : [Synthetic837.Claim($"TESTCLAIM{n}"), .. Synthetic837.Line(1, TestWorld.Drug)]));
        var remittance = Synthetic835.File(
            97.83m,
            [
                .. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated, units: "3"),

                // Charge 45 - 20 - 5 - 0.40 = 19.60 paid on 25 allowed; (30 - 5) x 0.98 = 24.50 estimated.
                .. Synthetic835.Claim("TESTCLAIM2", 45m, 19.60m, 5m), .. Synthetic835.Line(TestWorld.Drug, 45m, 19.60m, 25m, [new("CO", "45", 20m), new("PR", "2", 5m), new("CO", "253", 0.40m)]),

                // Charge 45 - 10 - 7 - 0.56 = 27.44 paid on 35 allowed; (30 - 7) x 0.98 = 22.54 estimated.
                .. Synthetic835.Claim("TESTCLAIM3", 45m, 27.44m, 7m), .. Synthetic835.Line(TestWorld.Drug, 45m, 27.44m, 35m, [new("CO", "45", 10m), new("PR", "2", 7m), new("CO", "253", 0.56m)]),

                // A synthetic reason code takes 5.00 more than the deductible, coinsurance and sequestration explain.
                .. Synthetic835.Claim("TESTCLAIM4", 45m, 18.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 18.52m, 30m, [.. AsEstimated, new("CO", "TEST1", 5m)]),
                .. Synthetic835.Claim("TESTCLAIM5", 45m, 10m), .. Synthetic835.Line(TestWorld.Unpriced, 45m, 10m, 10m, [new("CO", "TEST2", 35m)], modifiers: "NU", date: "20260501"),
                .. Synthetic835.Claim("TESTCLAIM8", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [new("CO", "TEST2", 45m)]),
                "CLP*TESTCLAIM9*99*45.00*0.00*0.00*MB*TESTICN0001",
            ],
            [Synthetic835.ProviderAdjustment("WO", 1.25m)]);

        // A download leaves the job as it is, so an 835 can still be attached after it (BULK-05).
        Assert.Equal(HttpStatusCode.OK, (await client.Get(location + "/results.csv")).StatusCode);
        var attached = await AttachAsync(client, location, remittance);
        Assert.Equal(HttpStatusCode.Accepted, attached.StatusCode);
        Assert.Equal("no-store", attached.Headers.CacheControl?.ToString());
        Assert.Equal("queued", (await attached.JsonAsync()).GetProperty("state").GetString());

        await api.RunJobsAsync();
        var summary = await (await client.Get(location + "/reconciliation")).JsonAsync();
        Assert.Equal("complete", summary.GetProperty("state").GetString());
        Assert.Contains("never concludes that a payment was wrong", summary.GetProperty("note").GetString(), StringComparison.Ordinal);
        var file = Assert.Single(summary.GetProperty("files").EnumerateArray());
        Assert.Equal((7, 1), (file.GetProperty("claimsRead").GetInt32(), file.GetProperty("claimsSkipped").GetInt32()));

        // Provider-level adjustments stay with the transaction's payment, never allocated to a claim (RCN-02).
        var payment = Assert.Single(file.GetProperty("payments").EnumerateArray());
        Assert.Equal(97.83m, payment.GetProperty("totalPayment").GetMoney());
        var provider = Assert.Single(payment.GetProperty("providerAdjustments").EnumerateArray());
        Assert.Equal(("WO", 1.25m), (provider.GetProperty("reason").GetString(), provider.GetProperty("amount").GetMoney()));

        var counts = summary.GetProperty("counts").EnumerateArray().ToDictionary(c => (c.GetProperty("kind").GetString(), c.GetProperty("status").GetString()), c => c.GetProperty("lines").GetInt32());
        Assert.Equal(
            new Dictionary<(string?, string?), int>
            {
                [("matched", "matches_estimate")] = 1,
                [("matched", "needs_review")] = 1,
                [("matched", "no_comparable_estimate")] = 1,
                [("matched", "potential_overpayment")] = 1,
                [("matched", "potential_underpayment")] = 1,
                [("priced", "unmatched")] = 1,
                [("remittance", "unmatched")] = 1,
                [("skipped", "unmatched")] = 1,
            },
            counts);

        var rows = await RowsAsync(client, location);
        var matches = Row(rows, "TESTCLAIM1");
        Assert.Equal((30m, 30m, 0m), Amounts(matches, "Allowed"));
        Assert.Equal((23.52m, 23.52m, 0m), Amounts(matches, "Payment"));
        Assert.Equal(
            [("CO", "45", null), ("CO", "253", "Sequestration"), ("PR", "2", "Coinsurance")],
            matches.GetProperty("remittance").GetProperty("adjustments").EnumerateArray().Select(a => (a.GetProperty("group").GetString(), a.GetProperty("reason").GetString(), a.GetProperty("meaning").GetString())));
        Assert.Equal(JsonValueKind.Null, Assert.Single(matches.GetProperty("comparisons").EnumerateArray()).GetProperty("estimate").GetProperty("trace").ValueKind);
        var claimSide = matches.GetProperty("remittance");
        Assert.Equal((45m, 23.52m, 6m), (claimSide.GetProperty("claimCharge").GetMoney(), claimSide.GetProperty("claimPayment").GetMoney(), claimSide.GetProperty("claimPatientResponsibility").GetMoney()));

        var under = Row(rows, "TESTCLAIM2");
        Assert.Equal("potential_underpayment", Status(under));
        Assert.Equal((30m, 25m, -5m), Amounts(under, "Allowed"));
        // The remittance's coinsurance is 20 percent of what it allowed, so of $30.00 it is $6.00: 24 x 0.98.
        Assert.Equal((23.52m, 19.60m, -3.92m), Amounts(under, "Payment"));
        var over = Row(rows, "TESTCLAIM3");
        Assert.Equal("potential_overpayment", Status(over));
        Assert.Equal((23.52m, 27.44m, 3.92m), Amounts(over, "Payment"));

        // An adjustment Breaking B cannot interpret keeps the payment from being compared; the allowed amount still is.
        var uninterpreted = Row(rows, "TESTCLAIM4");
        Assert.Equal("needs_review", Status(uninterpreted));
        Assert.Equal(["adjustments_not_interpreted"], Reasons(uninterpreted));
        Assert.Contains("(CO-TEST1)", uninterpreted.GetProperty("reasons")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, uninterpreted.GetProperty("comparisons")[0].GetProperty("paymentDifference").ValueKind);
        Assert.Equal(0m, uninterpreted.GetProperty("comparisons")[0].GetProperty("allowedDifference").GetMoney());

        Assert.Equal("no_comparable_estimate", Status(Row(rows, "TESTCLAIM5")));
        Assert.NotEmpty(Row(rows, "TESTCLAIM5").GetProperty("reasons")[0].GetProperty("text").GetString()!);
        Assert.Equal(["priced_claim_unanswered"], Reasons(Row(rows, "TESTCLAIM6")));
        Assert.Equal(["remittance_claim_unmatched"], Reasons(Row(rows, "TESTCLAIM8")));
        var skipped = Assert.Single(rows, r => r.GetProperty("kind").GetString() == "skipped");
        Assert.Equal(["remittance_claim_skipped"], Reasons(skipped));
        Assert.Equal("TESTCLAIM9", skipped.GetProperty("controlNumber").GetString());

        // Filters, downloads, and nothing from either file in the logs or kept beyond the fields reconciliation uses.
        var filtered = await (await client.Get(location + "/reconciliation/lines?status=potential_underpayment")).JsonAsync();
        Assert.Equal("TESTCLAIM2", Assert.Single(filtered.GetProperty("lines").EnumerateArray()).GetProperty("controlNumber").GetString());
        var csv = await (await client.Get(location + "/reconciliation.csv")).Content.ReadAsStringAsync(Cancel);
        Assert.Contains("PR-2 6.00 (Coinsurance)", csv, StringComparison.Ordinal);
        Assert.Contains("CO-45 15.00;", csv, StringComparison.Ordinal);
        var json = await (await client.Get(location + "/reconciliation.json?trace=true")).JsonAsync();
        Assert.Equal(8, json.GetProperty("lines").GetArrayLength());
        Assert.Contains(json.GetProperty("lines").EnumerateArray().SelectMany(r => r.GetProperty("comparisons").EnumerateArray()), c => c.GetProperty("estimate").GetProperty("trace").GetArrayLength() > 0);
        Assert.Equal(8, (await (await client.Get(location + "/reconciliation.ndjson")).Content.ReadAsStringAsync(Cancel)).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(HttpStatusCode.OK, (await client.Get(location + "/reconciliation-summary.csv")).StatusCode);

        var kept = await KeptAsync(location);
        foreach (var never in new[] { "TESTPATIENT", "TESTICN", "TESTPROVIDER", "TESTREF", "TESTLINE", "TESTPAYER", Synthetic837.FakeNpi })
        {
            Assert.DoesNotContain(never, kept, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(api.Logs, l => l.Contains("TESTCLAIM", StringComparison.Ordinal) || l.Contains("TESTPATIENT", StringComparison.Ordinal) || l.Contains("TESTICN", StringComparison.Ordinal));
    }

    // RCN-02, RCN-05: a line Medicare allowed nothing and paid nothing for is denied, not underpaid. The report adds up what
    // was paid less, paid more and denied, each apart, and lists the most money to check first. Every line is 3 units of
    // the drug at $10.00 (synthetic), $30.00 allowed, billed at $45.00, but claim 5's, which has no estimate.
    [Fact]
    [Trait("Req", "RCN-02")]
    [Trait("Req", "RCN-05")]
    [Trait("Req", "DESC-05")]
    public async Task Denied_lines_are_told_apart_and_the_report_adds_up_and_leads_with_the_largest_differences()
    {
        // The code set, with a synthetic description for the drug.
        await TestCatalog.CodesAsync(api.Database.Source);
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync("UPDATE ref.hcpcs_code SET code = @Drug, long_description = 'Synthetic drug, 1 mg' WHERE code = 'A0428'", new { TestWorld.Drug });
        }

        var client = api.As("owner-reconcile-totals");
        var location = await PricedJobAsync(client, Enumerable.Range(1, 9).SelectMany(n => n == 5
            ? (IEnumerable<string>)[Synthetic837.Claim("TESTCLAIM5"), .. Synthetic837.Line(1, TestWorld.Unpriced, units: "1", modifiers: "NU", date: "20260501")]
            : [Synthetic837.Claim($"TESTCLAIM{n}"), .. Synthetic837.Line(1, TestWorld.Drug)]));
        await AttachAsync(client, location, Synthetic835.File(78.40m,
        [
            // As estimated.
            .. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated),

            // $5.00 less allowed, with a coinsurance of 20 percent: 30 x 0.8 x 0.98 = 23.52 estimated, 19.60 paid: $3.92 less.
            .. Synthetic835.Claim("TESTCLAIM2", 45m, 19.60m, 5m), .. Synthetic835.Line(TestWorld.Drug, 45m, 19.60m, 25m, [new("CO", "45", 20m), new("PR", "2", 5m), new("CO", "253", 0.40m)]),

            // Denied, with an allowed amount of 0, and denied with none reported.
            .. Synthetic835.Claim("TESTCLAIM3", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [new("OA", "TEST2", 45m)]),
            .. Synthetic835.Claim("TESTCLAIM4", 45m, 0m, 30m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, null, [new("CO", "TEST2", 15m), new("PR", "TEST3", 30m)]),

            // Denied, with no estimate to compare.
            .. Synthetic835.Claim("TESTCLAIM5", 45m, 0m), .. Synthetic835.Line(TestWorld.Unpriced, 45m, 0m, null, [new("CO", "TEST2", 45m)], modifiers: "NU", date: "20260501"),

            // $20.00 less allowed: 23.52 estimated, 7.84 paid: $15.68 less.
            .. Synthetic835.Claim("TESTCLAIM6", 45m, 7.84m, 2m), .. Synthetic835.Line(TestWorld.Drug, 45m, 7.84m, 10m, [new("CO", "45", 35m), new("PR", "2", 2m), new("CO", "253", 0.16m)]),

            // $5.00 more allowed: 23.52 estimated, 27.44 paid: $3.92 more.
            .. Synthetic835.Claim("TESTCLAIM7", 45m, 27.44m, 7m), .. Synthetic835.Line(TestWorld.Drug, 45m, 27.44m, 35m, [new("CO", "45", 10m), new("PR", "2", 7m), new("CO", "253", 0.56m)]),

            // Paid nothing, but not denied for certain: it all went to the deductible, or to something no group explains.
            .. Synthetic835.Claim("TESTCLAIM8", 45m, 0m, 30m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, null, [new("CO", "45", 15m), new("PR", "1", 30m)]),
            .. Synthetic835.Claim("TESTCLAIM9", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, null, [new("CO", "45", 15m), new("OA", "TEST4", 30m)]),
        ]));
        await api.RunJobsAsync();

        var rows = await RowsAsync(client, location);
        Assert.Equal(
            [
                ("TESTCLAIM3", "denied"), ("TESTCLAIM4", "denied"), ("TESTCLAIM5", "denied"),
                ("TESTCLAIM6", "potential_underpayment"), ("TESTCLAIM2", "potential_underpayment"), ("TESTCLAIM7", "potential_overpayment"),
                ("TESTCLAIM8", "needs_review"), ("TESTCLAIM9", "needs_review"), ("TESTCLAIM1", "matches_estimate"),
            ],
            rows.Select(r => (r.GetProperty("controlNumber").GetString()!, Status(r)!)));
        foreach (var number in new[] { "TESTCLAIM3", "TESTCLAIM4" })
        {
            // The estimate of a denied line has no deductible or coinsurance from the remittance, so its payment is not compared.
            var comparison = Assert.Single(Row(rows, number).GetProperty("comparisons").EnumerateArray());
            Assert.Equal((30m, -30m), (comparison.GetProperty("estimatedAllowed").GetMoney(), comparison.GetProperty("allowedDifference").GetMoney()));
            Assert.Equal(JsonValueKind.Null, comparison.GetProperty("paymentDifference").ValueKind);
            Assert.Equal("denied_share_unknown", comparison.GetProperty("paymentNotCompared").GetProperty("reason").GetString());
            Assert.Empty(Reasons(Row(rows, number)));
        }

        // Paid nothing, with no deductible or coinsurance reported: that does not say the patient owes nothing, so no payment is estimated.
        var unexplained = Row(rows, "TESTCLAIM9").GetProperty("comparisons")[0];
        Assert.Equal((30m, JsonValueKind.Null), (unexplained.GetProperty("estimatedAllowed").GetMoney(), unexplained.GetProperty("estimatedPayment").ValueKind));
        // With a deductible reported, it is.
        Assert.Equal(0m, Row(rows, "TESTCLAIM8").GetProperty("comparisons")[0].GetProperty("estimatedPayment").GetMoney());

        Assert.Empty(Row(rows, "TESTCLAIM5").GetProperty("comparisons").EnumerateArray());
        Assert.Equal(("0.00", JsonValueKind.Null), (
            Row(rows, "TESTCLAIM3").GetProperty("comparisons")[0].GetProperty("reportedAllowed").GetString(),
            Row(rows, "TESTCLAIM4").GetProperty("comparisons")[0].GetProperty("reportedAllowed").ValueKind));
        Assert.All(rows.Where(r => r.GetProperty("priced").GetProperty("code").GetString() == TestWorld.Drug), r => Assert.Equal(
            ("Synthetic drug, 1 mg", "CMS"), (r.GetProperty("description").GetString(), r.GetProperty("descriptionSource").GetString())));

        var totals = (await (await client.Get(location + "/reconciliation")).JsonAsync()).GetProperty("totals");
        Assert.Equal((7, 1, 2, 0), (Count(totals, "compared"), Count(totals, "matches"), Count(totals, "notCompared"), Count(totals, "claimsNotRead")));
        var under = totals.GetProperty("underpaid");
        Assert.Equal((2, -19.60m, 2, -25m, 2), (Count(under, "lines"), under.GetProperty("payment").GetMoney(), Count(under, "paymentLines"), under.GetProperty("allowed").GetMoney(), Count(under, "allowedLines")));
        var over = totals.GetProperty("overpaid");
        Assert.Equal((1, 3.92m, 5m), (Count(over, "lines"), over.GetProperty("payment").GetMoney(), over.GetProperty("allowed").GetMoney()));
        var denied = totals.GetProperty("denied");
        Assert.Equal((3, 135m, 60m, 2), (Count(denied, "lines"), denied.GetProperty("charge").GetMoney(), denied.GetProperty("estimatedAllowed").GetMoney(), Count(denied, "estimatedLines")));

        // Each code's part of the same totals, the most money to check first, with every line of the code counted.
        var codes = (await (await client.Get(location + "/reconciliation")).JsonAsync()).GetProperty("codes").EnumerateArray().ToList();
        Assert.Equal([(TestWorld.Drug, 8), (TestWorld.Unpriced, 1)], codes.Select(c => (c.GetProperty("code").GetString()!, Count(c, "lines"))));
        Assert.Equal("Synthetic drug, 1 mg", codes[0].GetProperty("description").GetString());
        Assert.Equal((2, -19.60m, 1, 3.92m), (
            Count(codes[0].GetProperty("underpaid"), "lines"), codes[0].GetProperty("underpaid").GetProperty("payment").GetMoney(),
            Count(codes[0].GetProperty("overpaid"), "lines"), codes[0].GetProperty("overpaid").GetProperty("payment").GetMoney()));
        Assert.Equal([(2, 90m), (1, 45m)], codes.Select(c => (Count(c.GetProperty("denied"), "lines"), c.GetProperty("denied").GetProperty("charge").GetMoney())));

        // One code's lines, in the same order.
        var one = await (await client.Get($"{location}/reconciliation/lines?code={TestWorld.Unpriced}")).JsonAsync();
        Assert.Equal("TESTCLAIM5", Assert.Single(one.GetProperty("lines").EnumerateArray()).GetProperty("controlNumber").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Get(location + "/reconciliation/lines?code=TEST")).StatusCode);

        // The next page goes on from the first in the same order, and a filter keeps it.
        var page = await (await client.Get(location + "/reconciliation/lines?count=2&after=2")).JsonAsync();
        Assert.Equal(["TESTCLAIM5", "TESTCLAIM6"], page.GetProperty("lines").EnumerateArray().Select(r => r.GetProperty("controlNumber").GetString()));
        Assert.Equal(JsonValueKind.Number, page.GetProperty("next").ValueKind);
        var filtered = await (await client.Get(location + "/reconciliation/lines?status=denied&count=3")).JsonAsync();
        Assert.Equal(JsonValueKind.Null, filtered.GetProperty("next").ValueKind);
        Assert.Equal(["TESTCLAIM3", "TESTCLAIM4", "TESTCLAIM5"], filtered.GetProperty("lines").EnumerateArray().Select(r => r.GetProperty("controlNumber").GetString()));

        // The downloads say the same: the rows with their descriptions, the summary with its totals.
        var csv = (await (await client.Get(location + "/reconciliation.csv")).Content.ReadAsStringAsync(Cancel)).Split("\r\n");
        Assert.Contains(",Code,Description,Modifiers,", csv[0], StringComparison.Ordinal);
        Assert.StartsWith("matched,denied,", csv[1], StringComparison.Ordinal);
        Assert.Contains($",{TestWorld.Drug},\"Synthetic drug, 1 mg\",", csv[1], StringComparison.Ordinal);
        var summary = await (await client.Get(location + "/reconciliation-summary.csv")).Content.ReadAsStringAsync(Cancel);
        Assert.Contains("Potential underpayment,\"Medicare payment, reported less estimated, 2 lines\",dollars,-19.60\r\n", summary, StringComparison.Ordinal);
        Assert.Contains("Denied,billed,dollars,135.00\r\n", summary, StringComparison.Ordinal);
        Assert.Contains($"Potential underpayment by code,\"{TestWorld.Drug}, 2 lines\",dollars,-19.60\r\n", summary, StringComparison.Ordinal);
        Assert.Contains($"Denied by code,\"{TestWorld.Unpriced}, 1 line, billed\",dollars,45.00\r\n", summary, StringComparison.Ordinal);
        Assert.DoesNotContain(", 0 lines\"", summary, StringComparison.Ordinal);

        static int Count(JsonElement of, string name) => of.GetProperty(name).GetInt32();
    }

    // CPT-10: what a line compared with a Level I code came to leaves the totals with the comparison.
    [Fact]
    [Trait("Req", "CPT-10")]
    [Trait("Req", "RCN-05")]
    public async Task A_total_leaves_out_a_Level_I_line_once_exports_no_longer_serve_it()
    {
        var client = api.As("owner-reconcile-totals-off");
        var location = await PricedJobAsync(client, [Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug)]);
        await AttachAsync(client, location, Synthetic835.File(19.60m,
            [.. Synthetic835.Claim("TESTCLAIM1", 45m, 19.60m, 5m), .. Synthetic835.Line(TestWorld.Drug, 45m, 19.60m, 25m, [new("CO", "45", 20m), new("PR", "2", 5m), new("CO", "253", 0.40m)])]));
        await api.RunJobsAsync();
        var levelOne = string.Concat("9", "9", "9", "9", "9");
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync(
                "UPDATE job.reconciliation_line SET code = @levelOne, result = jsonb_set(result, '{priced,code}', to_jsonb(@levelOne::text)) WHERE job_id = @job",
                new { levelOne, job = Guid.Parse(location.Split('/')[^1]) });
        }

        var report = await (await client.Get(location + "/reconciliation")).JsonAsync();
        Assert.Empty(report.GetProperty("codes").EnumerateArray());
        var totals = report.GetProperty("totals");
        Assert.Equal((0, 1), (totals.GetProperty("compared").GetInt32(), totals.GetProperty("notCompared").GetInt32()));
        Assert.Equal(JsonValueKind.Null, totals.GetProperty("underpaid").GetProperty("payment").ValueKind);
        var summary = await (await client.Get(location + "/reconciliation-summary.csv")).Content.ReadAsStringAsync(Cancel);
        Assert.DoesNotContain("-4.90", summary, StringComparison.Ordinal);
        Assert.DoesNotContain(levelOne, summary, StringComparison.Ordinal);
    }

    // An 835 often answers claims sent in several files: added together, they are one job, and the report has them all.
    [Fact]
    [Trait("Req", "RCN-01")]
    public async Task One_835_answers_the_claims_of_several_837_files_added_together()
    {
        var client = api.As("owner-reconcile-files");
        var files = Synthetic837.File(Synthetic837.OneDrugClaim()) + Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug)]);
        var uploaded = await UploadAsync(client, files);
        var location = uploaded.Headers.Location!.ToString();
        var before = await uploaded.JsonAsync();
        Assert.Equal((2, 0), (before.GetProperty("progress").GetProperty("claimsRead").GetInt32(), before.GetProperty("remittances").GetInt32()));

        var remittance = Synthetic835.File(
            47.04m,
            [.. Enumerable.Range(1, 2).SelectMany(n => Synthetic835.Claim($"TESTCLAIM{n}", 45m, 23.52m, 6m).Concat(Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated)))]);
        Assert.Equal(HttpStatusCode.Accepted, (await AttachAsync(client, location, remittance)).StatusCode);
        Assert.Equal(1, (await (await client.Get(location)).JsonAsync()).GetProperty("remittances").GetInt32());
        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();
        Assert.Equal(["matches_estimate", "matches_estimate"], (await RowsAsync(client, location)).Select(Status));
    }

    // RCN-01: one file can hold several interchanges. With each file's size said, a claim, a refusal and the CSV name the
    // file it is in; without, each interchange counts as a file.
    [Fact]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "RCN-05")]
    public async Task A_claim_says_the_file_it_is_in_when_a_file_holds_several_interchanges()
    {
        var client = api.As("owner-reconcile-interchanges");
        static string File(params string[] numbers) => Synthetic837.File([.. Synthetic837.Parties(), .. numbers.SelectMany(n => new[] { Synthetic837.Claim(n) }.Concat(Synthetic837.Line(1, TestWorld.Drug)))]);
        var first = File("TESTCLAIM1") + File("TESTCLAIM2");
        var second = File("TESTCLAIM3");
        string[] numbers = ["TESTCLAIM1", "TESTCLAIM2", "TESTCLAIM3"];
        async Task<IReadOnlyList<(int, int?, int?)>> PlacesAsync(string query)
        {
            var location = (await UploadAsync(client, first + second, "?priceAll=true" + query)).Headers.Location!.ToString();
            await api.RunJobsAsync();
            await AttachAsync(client, location, Synthetic835.File(
                70.56m,
                [.. numbers.SelectMany(n => Synthetic835.Claim(n, 45m, 23.52m, 6m).Concat(Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated)))]));
            await api.RunJobsAsync();
            var csv = (await (await client.Get(location + "/reconciliation.csv")).Content.ReadAsStringAsync(Cancel)).Split("\r\n");
            var columns = csv[0].TrimStart('\uFEFF').Split(',');
            var places = (await RowsAsync(client, location)).Select(r => r.GetProperty("priced"))
                .Select(p => (p.GetProperty("claim").GetInt32(), p.GetProperty("file").Deserialize<int?>(), p.GetProperty("fileClaim").Deserialize<int?>())).OrderBy(p => p.Item1).ToList();
            Assert.All(places, p => Assert.Contains(csv, row => row.Split(',') is { Length: > 6 } cells
                && cells[Array.IndexOf(columns, "Claim")] == p.Item1.ToString(CultureInfo.InvariantCulture)
                && cells[Array.IndexOf(columns, "Claim file")] == p.Item2?.ToString(CultureInfo.InvariantCulture)
                && cells[Array.IndexOf(columns, "Claim in file")] == p.Item3?.ToString(CultureInfo.InvariantCulture)));
            return places;
        }

        Assert.Equal([(1, 1, 1), (2, 1, 2), (3, 2, 1)], await PlacesAsync($"&fileSize={first.Length}&fileSize={second.Length}"));
        Assert.Equal([(1, 1, 1), (2, 2, 1), (3, 3, 1)], await PlacesAsync(string.Empty));

        // The broken file is named, not the one its interchange would count as.
        var broken = second.Replace("SE*", "SE*9", StringComparison.Ordinal);
        var refused = await UploadAsync(client, first + broken + second, $"?fileSize={first.Length}&fileSize={broken.Length}&fileSize={second.Length}");
        Assert.StartsWith("File 2: A transaction trailer (SE)", (await refused.JsonAsync()).GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(client, first, "?fileSize=0")).StatusCode);
    }

    // A claim sent again is in two of the files: which one Medicare answered is not known, so neither is compared, and each
    // says which file it is in. A payment that answers one claim twice is told apart from it (RCN-02).
    [Fact]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "RCN-02")]
    public async Task A_claim_in_two_files_is_not_matched_and_each_says_its_file()
    {
        var client = api.As("owner-reconcile-resent");
        static string File(params string[] numbers) => Synthetic837.File([.. Synthetic837.Parties(), .. numbers.SelectMany(n => new[] { Synthetic837.Claim(n) }.Concat(Synthetic837.Line(1, TestWorld.Drug)))]);
        var location = (await UploadAsync(client, File("TESTCLAIM1", "TESTCLAIM2") + File("TESTCLAIM3", "TESTCLAIM1"))).Headers.Location!.ToString();
        string[] answered = ["TESTCLAIM1", "TESTCLAIM2", "TESTCLAIM3", "TESTCLAIM3"];
        await AttachAsync(client, location, Synthetic835.File(
            94.08m,
            [.. answered.SelectMany(n => Synthetic835.Claim(n, 45m, 23.52m, 6m).Concat(Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated)))]));
        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();

        var rows = await RowsAsync(client, location);
        Assert.Equal(
            [(1, 1, 1, "TESTCLAIM1", "claim_repeated"), (2, 1, 2, "TESTCLAIM2", ""), (3, 2, 1, "TESTCLAIM3", "match_uncertain"), (4, 2, 2, "TESTCLAIM1", "claim_repeated")],
            rows.Where(r => r.GetProperty("kind").GetString() != "remittance")
                .Select(r => (Claim: r.GetProperty("priced").GetProperty("claim").GetInt32(), r.GetProperty("priced").GetProperty("file").GetInt32(), r.GetProperty("priced").GetProperty("fileClaim").GetInt32(), r.GetProperty("controlNumber").GetString()!, string.Join(',', Reasons(r))))
                .OrderBy(r => r.Claim));
        Assert.Equal(
            ["claim_repeated", "match_uncertain", "match_uncertain"],
            rows.Where(r => r.GetProperty("kind").GetString() == "remittance").Select(r => Assert.Single(Reasons(r))).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "RCN-05")]
    [Trait("Req", "ING-19")]
    public async Task An_835_attached_in_review_waits_for_pricing_is_kept_once_and_can_be_compared_as_of_a_cutoff()
    {
        var client = api.As("owner-reconcile-review");
        var location = (await UploadAsync(client, Synthetic837.File(Synthetic837.OneDrugClaim()))).Headers.Location!.ToString();
        var remittance = Synthetic835.File(23.52m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated)]);
        Assert.Equal(HttpStatusCode.Accepted, (await AttachAsync(client, location, remittance)).StatusCode);

        // The same bytes again are kept once.
        var again = await AttachAsync(client, location, remittance);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Single((await again.JsonAsync()).GetProperty("files").EnumerateArray());

        // Nothing is compared until the job is priced.
        await api.RunJobsAsync();
        Assert.Equal("queued", (await (await client.Get(location + "/reconciliation")).JsonAsync()).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await client.Get(location + "/reconciliation/lines")).StatusCode);
        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();
        Assert.Equal("matches_estimate", Status(Assert.Single(await RowsAsync(client, location))));

        // Compared again as of a publication cutoff: each row says so, and so does the note.
        var future = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(new Uri(location + "/reconciliation", UriKind.Relative), new { publishedAsOf = future }, ApiFactory.Json, Cancel)).StatusCode);
        var cutoff = await client.PutAsJsonAsync(new Uri(location + "/reconciliation", UriKind.Relative), new { publishedAsOf = "2026-03-01" }, ApiFactory.Json, Cancel);
        Assert.Equal(HttpStatusCode.Accepted, cutoff.StatusCode);
        await api.RunJobsAsync();
        var summary = await (await client.Get(location + "/reconciliation")).JsonAsync();
        Assert.Equal(("complete", "2026-03-01"), (summary.GetProperty("state").GetString(), summary.GetProperty("publishedAsOf").GetString()));
        Assert.Contains("publication cutoff", summary.GetProperty("note").GetString(), StringComparison.Ordinal);
        var row = Assert.Single(await RowsAsync(client, location));
        Assert.Equal("2026-03-01", row.GetProperty("publishedAsOf").GetString());

        // Another owner sees nothing; deleting removes the files and the report, and leaves the job.
        var other = api.As("owner-reconcile-other");
        Assert.Equal(HttpStatusCode.NotFound, (await other.Get(location + "/reconciliation")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AttachAsync(other, location, remittance)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(new Uri(location + "/reconciliation", UriKind.Relative), Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(new Uri(location + "/reconciliation", UriKind.Relative), Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.Get(location + "/reconciliation")).StatusCode);
        Assert.Equal(0, await api.CountAsync("job.remittance_file", location));
        Assert.Equal(HttpStatusCode.OK, (await client.Get(location)).StatusCode);
    }

    [Fact]
    [Trait("Req", "RCN-01")]
    public async Task An_835_answers_an_837_job_only_and_an_unreadable_one_is_refused()
    {
        var client = api.As("owner-reconcile-csv");
        var csv = (await UploadAsync(client, $"claim,code,units,date,charge\nTESTCLAIM1,{TestWorld.Drug},3,2026-08-01,45\n", "?priceAll=true", "text/csv")).Headers.Location!.ToString();
        var remittance = Synthetic835.File(0m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [new("CO", "TEST2", 45m)])]);
        var refused = await AttachAsync(client, csv, remittance);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("/problems/remittance-not-attachable", (await refused.JsonAsync()).GetProperty("type").GetString());

        var location = (await UploadAsync(client, Synthetic837.File(Synthetic837.OneDrugClaim()))).Headers.Location!.ToString();
        var claims = await AttachAsync(client, location, Synthetic837.File(Synthetic837.OneDrugClaim()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, claims.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.Get(location + "/reconciliation")).StatusCode);

        // A file whose every claim is skipped is refused, naming where.
        var unreadable = await AttachAsync(client, location, Synthetic835.File(0m, ["CLP*TESTCLAIM1*99*45.00*0.00*0.00*MB"]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unreadable.StatusCode);
        Assert.Contains("remittance claim 1", (await unreadable.JsonAsync()).GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(0, await api.CountAsync("job.remittance_file", location));

        // The first file kept is file 1, whatever was refused before it.
        var kept = await (await AttachAsync(client, location, remittance)).JsonAsync();
        Assert.Equal(1, Assert.Single(kept.GetProperty("files").EnumerateArray()).GetProperty("file").GetInt32());
    }

    [Fact]
    [Trait("Req", "RCN-02")]
    public async Task Claims_and_lines_that_could_match_more_than_one_are_listed_without_a_comparison()
    {
        var client = api.As("owner-reconcile-uncertain");
        var location = await PricedJobAsync(client,
        [
            Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug),
            Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug),
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug), .. Synthetic837.Line(2, TestWorld.Drug),
        ]);
        await AttachAsync(client, location, Synthetic835.File(47.04m,
        [
            .. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated),
            .. Synthetic835.Claim("TESTCLAIM2", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated),
        ]));
        await api.RunJobsAsync();
        var rows = await RowsAsync(client, location);
        Assert.Equal(6, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal("needs_review", Status(r));
            Assert.Equal([r.GetProperty("controlNumber").GetString() == "TESTCLAIM1" ? "claim_repeated" : "match_uncertain"], Reasons(r));
            Assert.Empty(r.GetProperty("comparisons").EnumerateArray());
        });
        Assert.Equal(
            ["priced line", "remittance line", "remittance line"],
            rows.Where(r => Reasons(r)[0] == "match_uncertain").Select(r => r.GetProperty("reasons")[0].GetProperty("text").GetString()!.Split("More than one ")[1].Split(" could")[0]).Order(StringComparer.Ordinal));
    }

    // Medicare keeps and returns the first 20 characters of a claim control number (CMS 837P companion guide, CLM01). A
    // payer that returns all of it is matched on all of it.
    [Fact]
    [Trait("Req", "RCN-02")]
    public async Task A_control_number_longer_than_Medicare_returns_matches_on_its_first_20_characters()
    {
        const string alone = "TESTCLAIM-ALONE-0001-LONGER";
        const string whole = "TESTCLAIM-WHOLE-0001-LONGER";
        const string shared = "TESTCLAIM-SHARE-0001";
        var client = api.As("owner-reconcile-long");
        var location = await PricedJobAsync(client, [.. new[] { alone, whole, shared + "-A", shared + "-B" }.SelectMany(n => (string[])[Synthetic837.Claim(n), .. Synthetic837.Line(1, TestWorld.Drug)])]);
        await AttachAsync(client, location, Synthetic835.File(94.08m,
            [.. new[] { alone[..20], whole, shared, whole[..20] + "-OTHER" }.SelectMany(n => Synthetic835.Claim(n, 45m, 23.52m, 6m).Concat(Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated)))]));
        await api.RunJobsAsync();

        var rows = await RowsAsync(client, location);
        Assert.Equal(
            [
                (shared, "remittance", "needs_review"), (shared + "-A", "priced", "needs_review"), (shared + "-B", "priced", "needs_review"),
                (alone, "matched", "matches_estimate"), (whole, "matched", "matches_estimate"), (whole[..20] + "-OTHER", "remittance", "unmatched"),
            ],
            rows.Select(r => (r.GetProperty("controlNumber").GetString()!, r.GetProperty("kind").GetString()!, Status(r)!)).OrderBy(r => !r.Item1.StartsWith(shared, StringComparison.Ordinal)).ThenBy(r => r.Item1, StringComparer.Ordinal));
    }

    // With or without the $0 allowed amount, which a contractor can leave out of a line it packages.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "RCN-02")]
    [Trait("Req", "EDI-02")]
    public async Task A_packaged_837I_line_paid_nothing_matches_its_estimate_of_nothing(bool allowed)
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForReconciliation);
        try
        {
            var client = api.As("owner-reconcile-837i");
            var body = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit), .. Synthetic837.OutpatientLine(2, TestWorld.Packaged)];
            var location = (await UploadAsync(client, Synthetic837.File(body, version: Synthetic837.Institutional))).Headers.Location!.ToString();
            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            await AttachAsync(client, location, Synthetic835.File(0m, [.. Synthetic835.Claim("TESTCLAIM1", 200m, 0m), .. Synthetic835.Line(TestWorld.Packaged, 100m, 0m, allowed ? 0m : null, [new("CO", "TEST2", 100m)])]));
            await api.RunJobsAsync();

            var rows = await RowsAsync(client, location);
            var packaged = Assert.Single(rows, r => r.GetProperty("kind").GetString() == "matched");
            Assert.Equal("matches_estimate", Status(packaged));
            Assert.Equal((0m, 0m, 0m), Amounts(packaged, "Payment"));

            // Medicare allows no separate amount for it, so there is no allowed amount to compare.
            var comparison = Assert.Single(packaged.GetProperty("comparisons").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, comparison.GetProperty("estimatedAllowed").ValueKind);
            Assert.Equal(JsonValueKind.Null, comparison.GetProperty("allowedDifference").ValueKind);
            Assert.Equal("opps", comparison.GetProperty("paymentSystem").GetString());
            Assert.Equal(["priced_line_unmatched"], Reasons(Assert.Single(rows, r => r.GetProperty("kind").GetString() == "priced")));
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // PS-04: Medicare pays a hospital for therapy from the physician fee schedule, so that estimate answers the hospital's
    // remittance: $30.00 allowed, and (30 - 6) x 0.98 = $23.52 paid. The clinician's $60.00 for the visit never does.
    [Fact]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "PS-04")]
    [Trait("Req", "RCN-02")]
    public async Task A_hospitals_therapy_is_compared_with_the_physician_fee_schedule_and_its_visit_with_the_outpatient_rate()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForPayees);
        try
        {
            var client = api.As("owner-reconcile-therapy");
            var body = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit), .. Synthetic837.OutpatientLine(2, TestWorld.Therapy)];
            var location = (await UploadAsync(client, Synthetic837.File(body, version: Synthetic837.Institutional))).Headers.Location!.ToString();
            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            await AttachAsync(client, location, Synthetic835.File(101.92m,
            [
                .. Synthetic835.Claim("TESTCLAIM1", 200m, 101.92m, 26m),
                .. Synthetic835.Line(TestWorld.Visit, 100m, 78.40m, 100m, [new("PR", "2", 20m), new("CO", "253", 1.60m)]),
                .. Synthetic835.Line(TestWorld.Therapy, 100m, 23.52m, 30m, [new("CO", "45", 70m), new("PR", "2", 6m), new("CO", "253", 0.48m)]),
            ]));
            await api.RunJobsAsync();

            var rows = await RowsAsync(client, location);
            Assert.Equal(2, rows.Count(r => r.GetProperty("kind").GetString() == "matched"));
            Assert.All(rows, r => Assert.Equal("matches_estimate", Status(r)));
            Assert.Equal(["opps", "physician-fee-schedule"], rows.Select(r => Assert.Single(r.GetProperty("comparisons").EnumerateArray()).GetProperty("paymentSystem").GetString()).Order());
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // PS-04: of a test billed without a modifier, the hospital is paid the technical component, so $90.00 allowed answers its
    // remittance, (90 - 18) x 0.98 = $70.56 paid; the whole test's $150.00 does not.
    [Fact]
    [Trait("Req", "PS-04")]
    [Trait("Req", "RCN-02")]
    public async Task A_hospitals_test_is_compared_with_its_part_of_the_physician_fee_schedule_amount()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForPayees);
        try
        {
            var client = api.As("owner-reconcile-test");
            var body = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1"), .. Synthetic837.OutpatientLine(1, TestWorld.Mammogram)];
            var location = (await UploadAsync(client, Synthetic837.File(body, version: Synthetic837.Institutional))).Headers.Location!.ToString();
            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            await AttachAsync(client, location, Synthetic835.File(70.56m,
            [
                .. Synthetic835.Claim("TESTCLAIM1", 100m, 70.56m, 18m),
                .. Synthetic835.Line(TestWorld.Mammogram, 100m, 70.56m, 90m, [new("CO", "45", 10m), new("PR", "2", 18m), new("CO", "253", 1.44m)]),
            ]));
            await api.RunJobsAsync();

            var row = Assert.Single(await RowsAsync(client, location));
            Assert.Equal("matches_estimate", Status(row));
            Assert.Equal(90m, Assert.Single(row.GetProperty("comparisons").EnumerateArray()).GetProperty("estimatedAllowed").GetMoney());
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // A place of service, 18 (place of employment), that chapter 12 (20.4.2) lists for neither the facility nor the non-facility rate.
    private const string WorkSite = "18";

    [Fact]
    [Trait("Req", "RCN-02")]
    [Trait("Req", "ADJ-10")]
    public async Task Both_qualifying_status_comparisons_are_shown_and_a_verdict_that_depends_on_it_needs_review()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForQualifyingStatus);
        try
        {
            var client = api.As("owner-reconcile-qp");
            var location = await PricedJobAsync(client,
            [
                Synthetic837.Claim("TESTCLAIM1", WorkSite), .. Synthetic837.Line(1, TestWorld.PhysicianService, units: "1", charge: "100"),
                Synthetic837.Claim("TESTCLAIM2", WorkSite), .. Synthetic837.Line(1, TestWorld.PhysicianService, units: "1", charge: "100"),
            ]);

            // The file gives no QP status, and a place of service that chapter 12 (20.4.2) lists for neither rate, so each line has four estimates: outside a facility $60.00,
            // or $62.00 with QP status; in one, 1.5 units, $45.00 or $46.50.
            // Each pays 80 percent after the coinsurance, less sequestration: 47.04, 48.61, 35.28 and 36.46.
            // Allowed 60: 47.04 matches the estimate outside a facility without QP status, is 1.57 below the one with it, and
            // above both in a facility. Allowed 70: 54.88 paid is above all four.
            await AttachAsync(client, location, Synthetic835.File(101.92m,
            [
                .. Synthetic835.Claim("TESTCLAIM1", 100m, 47.04m, 12m), .. Synthetic835.Line(TestWorld.PhysicianService, 100m, 47.04m, 60m, [new("CO", "45", 40m), new("PR", "2", 12m), new("CO", "253", 0.96m)]),
                .. Synthetic835.Claim("TESTCLAIM2", 100m, 54.88m, 14m), .. Synthetic835.Line(TestWorld.PhysicianService, 100m, 54.88m, 70m, [new("CO", "45", 30m), new("PR", "2", 14m), new("CO", "253", 1.12m)]),
            ]));
            await api.RunJobsAsync();
            var rows = await RowsAsync(client, location);

            var depends = Row(rows, "TESTCLAIM1");
            Assert.Equal("needs_review", Status(depends));
            Assert.Equal(["between_alternatives"], Reasons(depends));
            Assert.Equal(
                [("facility", "notQp", 45m, 35.28m, 11.76m), ("facility", "qp", 46.50m, 36.46m, 10.58m), ("nonFacility", "notQp", 60m, 47.04m, 0m), ("nonFacility", "qp", 62m, 48.61m, -1.57m)],
                depends.GetProperty("comparisons").EnumerateArray()
                    .Select(c => (c.GetProperty("setting").GetString(), c.GetProperty("qpStatus").GetString(), c.GetProperty("estimatedAllowed").GetMoney(), c.GetProperty("estimatedPayment").GetMoney(), c.GetProperty("paymentDifference").GetMoney()))
                    .OrderBy(c => c.Item1, StringComparer.Ordinal).ThenBy(c => c.Item2, StringComparer.Ordinal));

            var over = Row(rows, "TESTCLAIM2");
            Assert.Equal("potential_overpayment", Status(over));
            // The estimate closest to what was reported comes first, and is the one the totals count: 54.88 - 48.61 = 6.27.
            Assert.Equal([48.61m, 47.04m, 36.46m, 35.28m], over.GetProperty("comparisons").EnumerateArray().Select(c => c.GetProperty("estimatedPayment").GetMoney()));
            Assert.Equal(6.27m, (await (await client.Get(location + "/reconciliation")).JsonAsync()).GetProperty("totals").GetProperty("overpaid").GetProperty("payment").GetMoney());

            // The CSV has a row for each comparison, each naming its QP status.
            var csv = (await (await client.Get(location + "/reconciliation.csv")).Content.ReadAsStringAsync(Cancel)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(9, csv.Length);
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // Chapter 4, 250.2: of a critical access hospital's bill, only the clinicians' services are priced: at the facility rate,
    // 1.5 x 30.00 = 45.00, less 20 percent and times 1.15 is 41.40, less 2 percent 40.57. Its own are paid at cost, with
    // nothing for review to fix, and no other line waits for them.
    [Fact]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "PS-01")]
    [Trait("Req", "RCN-02")]
    public async Task A_critical_access_hospitals_claim_prices_its_clinicians_and_says_its_own_services_are_paid_at_cost()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForQualifyingStatus);
        try
        {
            var client = api.As("owner-critical-access");
            var file = Synthetic837.File(
            [
                .. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1", "85"),
                .. Synthetic837.OutpatientLine(1, TestWorld.PhysicianService, revenue: "0983"), .. Synthetic837.OutpatientLine(2, TestWorld.Visit, revenue: "0510"),
            ], version: Synthetic837.Institutional);

            // No CCN prices it, so nothing waits to be confirmed.
            var upload = await UploadAsync(client, file, "?priceAll=true&qpStatus=notQp");
            var location = upload.Headers.Location!.ToString();
            await AttachAsync(client, location, Synthetic835.File(90.57m,
            [
                .. Synthetic835.Claim("TESTCLAIM1", 200m, 90.57m, 9m),
                .. Synthetic835.Line(TestWorld.PhysicianService, 100m, 40.57m, 45m, [new("CO", "45", 50.43m), new("PR", "2", 9m)]),
                .. Synthetic835.Line(TestWorld.Visit, 100m, 50m, null, [new("CO", "45", 50m)]),
            ]));
            await api.RunJobsAsync();
            var job = await (await client.Get(location)).JsonAsync();
            Assert.Equal(("complete", "837i", 0), (job.GetProperty("state").GetString(), job.GetProperty("format").GetString(), job.GetProperty("progress").GetProperty("claimsFlagged").GetInt32()));

            var lines = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().OrderBy(l => l.GetProperty("line").GetInt32()).ToList();
            var estimate = Assert.Single(lines[0].GetProperty("requested").GetProperty("estimates").EnumerateArray());
            Assert.Equal(("physician-fee-schedule", "45.00"), (estimate.GetProperty("paymentSystem").GetString(), estimate.GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString()));
            Assert.Contains("40.57", estimate.GetProperty("amounts").GetProperty("medicarePayment").GetRawText(), StringComparison.Ordinal);
            Assert.Equal(("unavailable", "cost_based", JsonValueKind.Null), (lines[1].GetProperty("status").GetString(), lines[1].GetProperty("reason").GetProperty("reason").GetString(), lines[1].GetProperty("flag").ValueKind));

            var rows = await RowsAsync(client, location);
            Assert.Equal(40.57m, Assert.Single(rows.Single(r => r.GetProperty("comparisons").GetArrayLength() > 0).GetProperty("comparisons").EnumerateArray()).GetProperty("estimatedPayment").GetMoney());
            var own = rows.Single(r => r.GetProperty("comparisons").GetArrayLength() == 0);
            Assert.Equal(("no_comparable_estimate", "cost_based"), (Status(own), Assert.Single(Reasons(own))));

            // Neither is opened in a worksheet as a clinician's service.
            var read = Assert.Single((await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines").EnumerateArray().ToList();
            Assert.Equal([JsonValueKind.Null, JsonValueKind.Object], read.Select(l => l.GetProperty("restriction").ValueKind));
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // Chapter 20, 110.2: equipment, braces and supplies on such a hospital's bill are "subject to fee schedule", under
    // whichever of its own revenue codes; a line that turns out to be another service of its own is paid at cost again.
    [Fact]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "PS-01")]
    public async Task Equipment_on_a_critical_access_hospitals_claim_is_priced_from_its_fee_schedule()
    {
        var client = api.As("owner-critical-access-equipment");
        var file = Synthetic837.File(
        [
            .. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1", "85"),
            .. Synthetic837.OutpatientLine(1, TestWorld.Cane, revenue: "0274", modifiers: "NU", date: "20260501"),
        ], version: Synthetic837.Institutional);
        var location = (await UploadAsync(client, file)).Headers.Location!.ToString();
        async Task<JsonElement> LineAsync() =>
            Assert.Single((await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims")[0].GetProperty("lines").EnumerateArray());

        var read = await LineAsync();
        Assert.Equal((false, JsonValueKind.Null), (read.GetProperty("fields").GetProperty("paidAtCost").GetBoolean(), read.GetProperty("restriction").ValueKind));
        async Task<JsonElement> EditAsync(string code, params string[] modifiers)
        {
            var fields = new { code, modifiers, units = "1", dateOfService = "2026-05-01", charge = "100" };
            var edit = new { claims = new[] { new { claim = 1, lines = new[] { new { line = 1, fields } } } } };
            Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), edit, ApiFactory.Json, Cancel)).StatusCode);
            return (await LineAsync()).GetProperty("fields");
        }

        Assert.True((await EditAsync(TestWorld.Visit)).GetProperty("paidAtCost").GetBoolean());
        Assert.False((await EditAsync(TestWorld.Cane, "NU")).GetProperty("paidAtCost").GetBoolean());

        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();
        var line = Assert.Single((await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray());
        var estimate = Assert.Single(line.GetProperty("requested").GetProperty("estimates").EnumerateArray());
        Assert.Equal(("dmepos", "100.00"), (estimate.GetProperty("paymentSystem").GetString(), estimate.GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString()));
    }

    // Without a code set for its date, a cane is still the fee schedule's, so it says its rates are missing and gets the
    // estimate with earlier ones; a visit is the hospital's own whatever the date. A code or modifier no list has is flagged.
    [Fact]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "PS-01")]
    public async Task A_critical_access_hospitals_line_past_the_loaded_rates_or_with_an_unknown_code_is_not_said_to_be_paid_at_cost()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        var codes = TestWorld.Snapshot.Codes;
        snapshots.Use(TestWorld.Snapshot with { Codes = codes with { Releases = [codes.Releases[0] with { Serves = [TestWorld.Span("2026-01-01", "2026-07-01")] }] } });
        try
        {
            var client = api.As("owner-critical-access-late");
            var file = Synthetic837.File(
            [
                .. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1", "85"),
                .. Synthetic837.OutpatientLine(1, TestWorld.Cane, revenue: "0274", modifiers: "NU", date: "20260815"),
                .. Synthetic837.OutpatientLine(2, TestWorld.Visit, revenue: "0510", date: "20260815"),
                .. Synthetic837.OutpatientLine(3, "Z9999", revenue: "0274", date: "20260501"),
                .. Synthetic837.OutpatientLine(4, TestWorld.Cane, revenue: "0274", modifiers: "ZZ", date: "20260501"),
                .. Synthetic837.OutpatientLine(5, TestWorld.Cane, revenue: "0274", date: "20260815"),
                .. Synthetic837.OutpatientLine(6, TestWorld.Cane, revenue: "0274", modifiers: "NU", date: "20250615"),
                .. Synthetic837.OutpatientLine(7, TestWorld.Visit, revenue: "0510", date: "20250615"),
            ], version: Synthetic837.Institutional);
            var location = (await UploadAsync(client, file, "?provisional=true")).Headers.Location!.ToString();
            var read = (await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims")[0].GetProperty("lines").EnumerateArray().ToList();
            Assert.Equal([false, true, false, false, false, false, true], read.Select(l => l.GetProperty("fields").GetProperty("paidAtCost").GetBoolean()));
            Assert.Equal([null, null, "code_unknown", "modifier_unknown", "missing_input", null, null], read.Select(l => l.GetProperty("flag") is { ValueKind: JsonValueKind.Object } flag ? flag.GetProperty("reason").GetString() : null));

            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            var lines = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().OrderBy(l => l.GetProperty("line").GetInt32()).ToList();
            Assert.Equal(["provisional", "unavailable", "unavailable", "unavailable"], lines.Take(4).Select(l => l.GetProperty("status").GetString()));
            Assert.Equal(["no_data_for_date", "cost_based", "code_unknown", "modifier_unknown"], lines.Take(4).Select(l => l.GetProperty("reason").GetProperty("reason").GetString()));
            var estimate = Assert.Single(lines[0].GetProperty("provisional").GetProperty("estimates").EnumerateArray());
            Assert.Equal(("dmepos", "100.00"), (estimate.GetProperty("paymentSystem").GetString(), estimate.GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString()));
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // The payment check compares nothing with earlier rates, and says of a line without an estimate what the job's results
    // say of it: the discarded amount of a drug is not priced without the amount given, whatever the rates.
    [Theory]
    [InlineData(false, "no_data_for_date")]
    [InlineData(true, "discarded_drug_unpaired")]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "RCN-02")]
    public async Task A_line_without_an_estimate_has_the_reason_the_jobs_results_give(bool earlier, string reason)
    {
        var client = api.As("owner-reconcile-left-out");
        var file = Synthetic837.File(
        [
            .. Synthetic837.Parties(),
            Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug, modifiers: "JW", date: "20261102"),
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug, date: "20261102"),
        ]);
        var location = (await UploadAsync(client, file, $"?priceAll=true&provisional={(earlier ? "true" : "false")}")).Headers.Location!.ToString();
        await api.RunJobsAsync();
        var results = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().OrderBy(l => l.GetProperty("claim").GetInt32());
        Assert.Equal([reason, "no_data_for_date"], results.Select(l => l.GetProperty("reason").GetProperty("reason").GetString()));
        await AttachAsync(client, location, Synthetic835.File(47.04m,
        [
            .. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated, modifiers: "JW", date: "20261102"),
            .. Synthetic835.Claim("TESTCLAIM2", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated, date: "20261102"),
        ]));
        await api.RunJobsAsync();
        var rows = await RowsAsync(client, location);
        Assert.All(rows, r => Assert.Equal("no_comparable_estimate", Status(r)));
        Assert.Equal([reason], Reasons(Row(rows, "TESTCLAIM1")));
        Assert.Equal(["no_data_for_date"], Reasons(Row(rows, "TESTCLAIM2")));
    }

    // Said once for the job, the status prices every line, so one paid to the cent is not left to review (ADR 0070): outside a
    // facility $60.00, or $62.00 with QP status; (60 - 12) x 0.98 = 47.04 paid.
    [Theory]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "RCN-02")]
    [InlineData(null, null, "needs_review", 2)]
    [InlineData("unknown", null, "needs_review", 2)]
    [InlineData("notQp", "notQp", "matches_estimate", 1)]
    [InlineData("qp", "qp", "potential_underpayment", 1)]
    public async Task The_jobs_qualifying_status_decides_every_comparison(string? asked, string? kept, string verdict, int comparisons)
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForQualifyingStatus);
        try
        {
            var client = api.As("owner-reconcile-job-qp");
            var file = Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1", "11"), .. Synthetic837.Line(1, TestWorld.PhysicianService, units: "1", charge: "100")]);
            var location = (await UploadAsync(client, file, "?priceAll=true" + (asked is null ? string.Empty : $"&qpStatus={asked}"))).Headers.Location!.ToString();
            Assert.Equal(kept, (await (await client.Get(location)).JsonAsync()).GetProperty("qpStatus").GetString());
            await AttachAsync(client, location, Synthetic835.File(47.04m,
                [.. Synthetic835.Claim("TESTCLAIM1", 100m, 47.04m, 12m), .. Synthetic835.Line(TestWorld.PhysicianService, 100m, 47.04m, 60m, [new("CO", "45", 40m), new("PR", "2", 12m), new("CO", "253", 0.96m)])]));
            await api.RunJobsAsync();
            async Task ExpectAsync()
            {
                var row = Assert.Single(await RowsAsync(client, location));
                Assert.Equal((verdict, comparisons), (Status(row), row.GetProperty("comparisons").GetArrayLength()));
                Assert.Equal(verdict == "needs_review" ? ["between_qualifying_rates"] : [], Reasons(row));
            }

            await ExpectAsync();
            var line = Assert.Single((await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray());
            Assert.Equal(comparisons, line.GetProperty("requested").GetProperty("estimates").GetArrayLength());

            // Compared again, the answer still holds.
            await client.PutAsJsonAsync(new Uri(location + "/reconciliation", UriKind.Relative), new { publishedAsOf = (string?)null }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            await ExpectAsync();
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // Only what the physician and anesthesia fee schedules pay depends on the answer, whether it was given or not; a line
    // denied, here for more units than the 5 allowed, is $0.00 either way.
    [Theory]
    [Trait("Req", "ADJ-10")]
    [InlineData(null, null, false)]
    [InlineData("qp", null, false)]
    [InlineData(null, "1", true)]
    [InlineData("qp", "1", true)]
    [InlineData(null, "6", false)]
    [InlineData("qp", "6", false)]
    public async Task A_job_says_whether_any_line_depends_on_the_qualifying_status(string? asked, string? units, bool depends)
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForQualifyingStatusWithLimit);
        try
        {
            var client = api.As("owner-reconcile-depends");
            var file = Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1", "11"), .. Synthetic837.Line(1, TestWorld.Drug), .. units is not null ? Synthetic837.Line(2, TestWorld.PhysicianService, units: units, charge: "100") : []]);
            var location = (await UploadAsync(client, file, "?priceAll=true" + (asked is null ? string.Empty : $"&qpStatus={asked}"))).Headers.Location!.ToString();
            async Task<JsonElement> DependsAsync() => (await (await client.Get(location)).JsonAsync()).GetProperty("dependsOnQpStatus");
            Assert.Equal(JsonValueKind.Null, (await DependsAsync()).ValueKind);
            await api.RunJobsAsync();
            Assert.Equal(depends, (await DependsAsync()).GetBoolean());
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // The question can wait until the payment is there: an answer to a job already priced prices it again with the same data and
    // compares again, and can be taken back. The amounts are those above.
    [Fact]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "RCN-01")]
    public async Task An_answer_after_pricing_prices_and_compares_the_job_again()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForQualifyingStatus);
        try
        {
            var client = api.As("owner-reconcile-answers");
            var file = Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1", "11"), .. Synthetic837.Line(1, TestWorld.PhysicianService, units: "1", charge: "100")]);
            var location = (await UploadAsync(client, file, "?priceAll=true")).Headers.Location!.ToString();
            await api.RunJobsAsync();
            Task<HttpResponseMessage> AnswerAsync(HttpClient who, object body) => who.PatchAsJsonAsync(new Uri(location, UriKind.Relative), body, ApiFactory.Json, Cancel);
            async Task<bool?> DependsAsync() => (await (await client.Get(location)).JsonAsync()).GetProperty("dependsOnQpStatus") is { ValueKind: not JsonValueKind.Null } value ? value.GetBoolean() : null;
            Assert.True(await DependsAsync());
            async Task<(string? State, string? Status, int Done)> JobAsync()
            {
                var job = await (await client.Get(location)).JsonAsync();
                return (job.GetProperty("state").GetString(), job.GetProperty("qpStatus").GetString(), job.GetProperty("progress").GetProperty("linesPriced").GetInt32());
            }

            // Without a payment, the job alone is priced again.
            Assert.Equal(HttpStatusCode.OK, (await AnswerAsync(client, new { qpStatus = "qp" })).StatusCode);
            Assert.Equal(("queued", "qp", 0), await JobAsync());
            Assert.Null(await DependsAsync());
            Assert.Equal(HttpStatusCode.NotFound, (await client.Get(location + "/reconciliation")).StatusCode);
            await api.RunJobsAsync();
            var bundle = (await (await client.Get(location)).JsonAsync()).GetProperty("bundleId").GetString();

            await AttachAsync(client, location, Synthetic835.File(47.04m,
                [.. Synthetic835.Claim("TESTCLAIM1", 100m, 47.04m, 12m), .. Synthetic835.Line(TestWorld.PhysicianService, 100m, 47.04m, 60m, [new("CO", "45", 40m), new("PR", "2", 12m), new("CO", "253", 0.96m)])]));
            await api.RunJobsAsync();
            Assert.Equal("potential_underpayment", Status(Assert.Single(await RowsAsync(client, location))));

            foreach (var (answer, verdict, estimates) in new[] { ("notQp", "matches_estimate", 1), ("unknown", "needs_review", 2) })
            {
                Assert.Equal(HttpStatusCode.OK, (await AnswerAsync(client, new { qpStatus = answer })).StatusCode);
                Assert.Equal("queued", (await JobAsync()).State);
                await api.RunJobsAsync();
                Assert.Equal(("complete", answer == "unknown" ? null : answer, 1), await JobAsync());
                Assert.True(await DependsAsync());
                Assert.Equal(verdict, Status(Assert.Single(await RowsAsync(client, location))));
                var line = Assert.Single((await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray());
                Assert.Equal(estimates, line.GetProperty("requested").GetProperty("estimates").GetArrayLength());
            }

            // The same answer again changes nothing, and the data stays the job's own.
            Assert.Equal(HttpStatusCode.OK, (await AnswerAsync(client, new { qpStatus = "unknown" })).StatusCode);
            Assert.Equal("complete", (await JobAsync()).State);
            Assert.Equal(bundle, (await (await client.Get(location)).JsonAsync()).GetProperty("bundleId").GetString());

            foreach (var wrong in new object[] { new { qpStatus = "yes" }, new { qpStatus = "qp", priceAll = true } })
            {
                Assert.Equal(HttpStatusCode.BadRequest, (await AnswerAsync(client, wrong)).StatusCode);
            }

            Assert.Equal(HttpStatusCode.NotFound, (await AnswerAsync(api.As("owner-reconcile-other"), new { qpStatus = "qp" })).StatusCode);
            await using var connection = await api.Database.Source.OpenConnectionAsync(Cancel);
            await using var running = connection.CreateCommand();
            running.CommandText = "UPDATE job.job SET state = 'running', lease_expires = now() + interval '1 hour' WHERE id = @id";
            running.Parameters.AddWithValue("id", Guid.Parse(location.Split('/')[^1]));
            Assert.Equal(1, await running.ExecuteNonQueryAsync(Cancel));
            Assert.Equal(HttpStatusCode.Conflict, (await AnswerAsync(client, new { qpStatus = "qp" })).StatusCode);
            Assert.Null((await JobAsync()).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(new Uri(location, UriKind.Relative), Cancel)).StatusCode);
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    [Fact]
    [Trait("Req", "ADJ-10")]
    public async Task An_unknown_word_for_the_qualifying_status_is_refused()
    {
        var refused = await UploadAsync(api.As("owner-reconcile-qp-word"), Synthetic837.File(Synthetic837.OneDrugClaim()), "?qpStatus=yes");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("qpStatus", await refused.Content.ReadAsStringAsync(Cancel), StringComparison.Ordinal);
    }

    // A skipped 837 claim keeps its control number (ADR 0009), so a remittance that answers it says so, and a number it
    // shares, whole or as its first 20 characters, is never matched as certain (RCN-02). The number is not listed.
    [Fact]
    [Trait("Req", "RCN-02")]
    [Trait("Req", "BULK-02")]
    public async Task A_remittance_answering_a_skipped_claim_says_so_and_a_number_shared_with_one_is_uncertain()
    {
        const string shared = "TESTCLAIM-SHARE-0004";
        const string longSkipped = "TESTCLAIM-SKIP-00005-LONGER";
        var client = api.As("owner-reconcile-skipped");
        string[] Claim(string number, string frequency = "1") => [Synthetic837.Claim(number, frequency: frequency), .. Synthetic837.Line(1, TestWorld.Drug)];
        var location = await PricedJobAsync(client,
        [
            // A priced original and a skipped replacement with its number.
            .. Claim("TESTCLAIM1"), .. Claim("TESTCLAIM1", "7"),
            // Only a skipped claim has the number; two remittance claims answer it.
            .. Claim("TESTCLAIM2", "7"),
            // Two skipped claims share a number.
            .. Claim("TESTCLAIM3", "8"), .. Claim("TESTCLAIM3", "7"),
            // A priced claim and a skipped one share their first 20 characters, all Medicare returns.
            .. Claim(shared + "-A"), .. Claim(shared + "-B", "7"),
            // A skipped claim answered by its first 20 characters.
            .. Claim(longSkipped, "7"),
        ]);
        await AttachAsync(client, location, Synthetic835.File(0m,
            [.. new[] { "TESTCLAIM1", "TESTCLAIM2", "TESTCLAIM2", "TESTCLAIM3", shared, longSkipped[..20] }
                .SelectMany(n => Synthetic835.Claim(n, 45m, 0m).Concat(Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [new("CO", "TEST2", 45m)])))]));
        await api.RunJobsAsync();

        var rows = await RowsAsync(client, location);
        Assert.Equal(
            [
                (shared, "remittance", "needs_review", "claim_numbers_shortened"), (shared + "-A", "priced", "needs_review", "claim_numbers_shortened"),
                (longSkipped[..20], "remittance", "unmatched", "remittance_answers_skipped_claim"),
                ("TESTCLAIM1", "priced", "needs_review", "claim_repeated_skipped"), ("TESTCLAIM1", "remittance", "needs_review", "claim_repeated_skipped"),
                ("TESTCLAIM2", "remittance", "unmatched", "remittance_answers_skipped_claim"), ("TESTCLAIM2", "remittance", "unmatched", "remittance_answers_skipped_claim"),
                ("TESTCLAIM3", "remittance", "unmatched", "remittance_answers_skipped_claim"),
            ],
            rows.Select(r => (r.GetProperty("controlNumber").GetString()!, r.GetProperty("kind").GetString()!, Status(r)!, Assert.Single(Reasons(r))))
                .OrderBy(r => r.Item1, StringComparer.Ordinal).ThenBy(r => r.Item2, StringComparer.Ordinal));

        // The reason names the skipped claim by position and says why it was skipped.
        var answered = rows.First(r => r.GetProperty("controlNumber").GetString() == "TESTCLAIM2").GetProperty("reasons")[0].GetProperty("text").GetString()!;
        Assert.Contains("claim 3, segment ", answered, StringComparison.Ordinal);
        Assert.Contains("claim frequency code 7", answered, StringComparison.Ordinal);

        // The report lists the priced original alone, so it says where the skipped claim with its number is.
        var repeated = rows.First(r => r.GetProperty("controlNumber").GetString() == "TESTCLAIM1").GetProperty("reasons")[0].GetProperty("text").GetString()!;
        Assert.Contains("The skipped one is at claim 2, segment ", repeated, StringComparison.Ordinal);

        // The skipped-claims list and its download show positions and reasons, never the numbers kept for matching.
        var listed = (await (await client.Get(location + "/skipped")).Content.ReadAsStringAsync(Cancel)) + await (await client.Get(location + "/skipped.csv")).Content.ReadAsStringAsync(Cancel);
        Assert.Contains("claim 2, segment ", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("TESTCLAIM", listed, StringComparison.Ordinal);
    }

    private async Task<string> PricedJobAsync(HttpClient client, IEnumerable<string> claims)
    {
        var location = (await UploadAsync(client, Synthetic837.File([.. Synthetic837.Parties(), .. claims]), "?priceAll=true")).Headers.Location!.ToString();
        await api.RunJobsAsync();
        Assert.Equal("complete", (await (await client.Get(location)).JsonAsync()).GetProperty("state").GetString());
        return location;
    }

    [Fact]
    [Trait("Req", "CPT-10")]
    public async Task A_row_compared_with_a_Level_I_line_has_no_estimate_once_exports_no_longer_serve_it()
    {
        var client = api.As("owner-reconcile-exports-off");
        var location = (await UploadAsync(client, Synthetic837.File(Synthetic837.OneDrugClaim()), "?priceAll=true")).Headers.Location!.ToString();
        var remittance = Synthetic835.File(23.52m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated)]);
        await AttachAsync(client, location, remittance);
        await api.RunJobsAsync();
        Assert.Equal("matches_estimate", Status(Assert.Single(await RowsAsync(client, location))));

        // Stands for a row compared while an Admin served CPT content in exports, which is now off. A CPT-shaped code,
        // built here so no file holds one; synthetic.
        var levelOne = string.Concat("9", "9", "9", "9", "9");
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync(
                "UPDATE job.reconciliation_line SET result = jsonb_set(result, '{priced,code}', to_jsonb(@levelOne::text)) WHERE job_id = @job",
                new { levelOne, job = Guid.Parse(location.Split('/')[^1]) });
        }

        var row = Assert.Single(await RowsAsync(client, location));
        Assert.Equal(ReasonCodes.NoComparableEstimate, Status(row));
        Assert.Equal(ReasonCodes.CptContentDisabled, Assert.Single(row.GetProperty("reasons").EnumerateArray()).GetProperty("reason").GetString());
        Assert.Empty(row.GetProperty("comparisons").EnumerateArray());
        Assert.Single((await (await client.Get(location + "/reconciliation/lines?status=" + ReasonCodes.NoComparableEstimate)).JsonAsync()).GetProperty("lines").EnumerateArray());
        Assert.Empty((await (await client.Get(location + "/reconciliation/lines?status=matches_estimate")).JsonAsync()).GetProperty("lines").EnumerateArray());
        var count = Assert.Single((await (await client.Get(location + "/reconciliation")).JsonAsync()).GetProperty("counts").EnumerateArray());
        Assert.Equal(ReasonCodes.NoComparableEstimate, count.GetProperty("status").GetString());

        foreach (var file in new[] { "reconciliation.csv", "reconciliation.json?trace=true", "reconciliation.ndjson?trace=true" })
        {
            var text = await (await client.Get($"{location}/{file}")).Content.ReadAsStringAsync(Cancel);
            Assert.Contains(BreakingB.Bulk.Pricing.JobLines.LevelOneOff.Text, text, StringComparison.Ordinal);
            Assert.DoesNotContain("matches_estimate", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"steps\"", text, StringComparison.Ordinal);
        }
    }

    // RCN-01: a reconciliation waiting for a job whose pricing failed fails with it, rather than waiting for ever.
    [Fact]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "BULK-10")]
    public async Task A_reconciliation_waiting_for_a_job_that_fails_fails_with_it()
    {
        var client = api.As("owner-reconcile-failed");
        var location = (await UploadAsync(client, Synthetic837.File(Synthetic837.OneDrugClaim()))).Headers.Location!.ToString();
        await AttachAsync(client, location, Synthetic835.File(23.52m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated)]));

        // The job's lease expired on its last attempt.
        var database = api.Services.GetRequiredService<Npgsql.NpgsqlDataSource>();
        var job = Guid.Parse(location[(location.LastIndexOf('/') + 1)..]);
        await using (var command = database.CreateCommand("UPDATE job.job SET state = 'running', lease_expires = now() - interval '1 minute', attempts = 3 WHERE id = @job"))
        {
            command.Parameters.AddWithValue("job", job);
            await command.ExecuteNonQueryAsync(Cancel);
        }

        await api.RunJobsAsync();
        Assert.Equal("failed", (await (await client.Get(location)).JsonAsync()).GetProperty("state").GetString());
        var summary = await (await client.Get(location + "/reconciliation")).JsonAsync();
        Assert.Equal("failed", summary.GetProperty("state").GetString());
        Assert.Contains("The job failed before it was priced", summary.GetProperty("failure").GetString(), StringComparison.Ordinal);

        // Comparing again cannot wait for pricing that never comes either.
        var again = await client.PutAsJsonAsync(new Uri(location + "/reconciliation", UriKind.Relative), new { publishedAsOf = (string?)null }, ApiFactory.Json, Cancel);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        Assert.Equal("failed", (await again.JsonAsync()).GetProperty("state").GetString());
    }

    // RCN-01: a reconciliation left queued on a job that failed, by a race with the job failing, is failed by the next
    // worker to look for one.
    [Fact]
    [Trait("Req", "RCN-01")]
    public async Task A_queued_reconciliation_of_a_failed_job_is_failed_by_the_next_worker()
    {
        var client = api.As("owner-reconcile-swept");
        var location = (await UploadAsync(client, Synthetic837.File(Synthetic837.OneDrugClaim()))).Headers.Location!.ToString();
        await AttachAsync(client, location, Synthetic835.File(23.52m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated)]));
        await using (var command = api.Services.GetRequiredService<Npgsql.NpgsqlDataSource>().CreateCommand("UPDATE job.job SET state = 'failed' WHERE id = @job"))
        {
            command.Parameters.AddWithValue("job", Guid.Parse(location[(location.LastIndexOf('/') + 1)..]));
            await command.ExecuteNonQueryAsync(Cancel);
        }

        Assert.Equal("queued", (await (await client.Get(location + "/reconciliation")).JsonAsync()).GetProperty("state").GetString());
        await api.RunJobsAsync();
        var summary = await (await client.Get(location + "/reconciliation")).JsonAsync();
        Assert.Equal("failed", summary.GetProperty("state").GetString());
        Assert.Contains("The job failed before it was priced", summary.GetProperty("failure").GetString(), StringComparison.Ordinal);
    }

    // RCN-02: Medicare reports the units submitted (SVC07) only when it paid a different number, so otherwise the units
    // paid (SVC05) are the units billed (CMS Claims Processing Manual, chapter 22, section 40.5.2). Billed units other
    // than the claim line's are a discrepancy, whatever the amounts.
    [Fact]
    [Trait("Req", "RCN-02")]
    public async Task A_remittance_reporting_other_units_than_the_claim_line_needs_review()
    {
        var client = api.As("owner-reconcile-units");
        var location = await PricedJobAsync(client, Enumerable.Range(1, 3).SelectMany(n => (IEnumerable<string>)[Synthetic837.Claim($"TESTCLAIM{n}"), .. Synthetic837.Line(1, TestWorld.Drug)]));
        Assert.Equal(HttpStatusCode.Accepted, (await AttachAsync(client, location, Synthetic835.File(
            70.56m,
            [
                .. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated, units: "3"),
                .. Synthetic835.Claim("TESTCLAIM2", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated, units: "1"),
                .. Synthetic835.Claim("TESTCLAIM3", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated, units: "3", originalUnits: "2"),
            ]))).StatusCode);
        await api.RunJobsAsync();

        var rows = await RowsAsync(client, location);
        Assert.Equal("matches_estimate", Status(Row(rows, "TESTCLAIM1")));
        var paid = Row(rows, "TESTCLAIM2");
        Assert.Equal("needs_review", Status(paid));
        Assert.Equal(["units_differ"], Reasons(paid));
        Assert.Contains("reports 1 unit billed, and the claim's line has 3 units, which the estimate prices.", paid.GetProperty("reasons")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        var submitted = Row(rows, "TESTCLAIM3");
        Assert.Equal("needs_review", Status(submitted));
        Assert.Equal(["changed_in_adjudication", "units_differ"], Reasons(submitted));
    }

    // BULK-10: deleting a reconciliation ends every hold on it. A worker still comparing it, or a reader still reading
    // one of its files, writes nothing into the reconciliation and files attached after it.
    [Fact]
    [Trait("Req", "BULK-10")]
    [Trait("Req", "RCN-01")]
    public async Task A_worker_or_reader_of_a_deleted_reconciliation_writes_nothing_into_the_next()
    {
        var client = api.As("owner-reconcile-replaced");
        var location = await PricedJobAsync(client, [Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug)]);
        var job = Guid.Parse(location.Split('/')[^1]);
        await using var connection = await api.Database.Source.OpenConnectionAsync(Cancel);
        var now = DateTimeOffset.UtcNow;

        // A reader is still reading the first file, and a worker holds the reconciliation of the second, when it is deleted.
        var reading = await ReconciliationStore.StartFileAsync(connection, job, "owner-reconcile-replaced", now);
        var first = Synthetic835.File(23.52m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated)]);
        Assert.Equal(HttpStatusCode.Accepted, (await AttachAsync(client, location, first)).StatusCode);
        var stale = await HoldAsync(connection, job);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(new Uri(location + "/reconciliation", UriKind.Relative), Cancel)).StatusCode);

        // Another 835 is attached, and another worker holds its reconciliation.
        var second = Synthetic835.File(19.60m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 19.60m, 5m), .. Synthetic835.Line(TestWorld.Drug, 45m, 19.60m, 25m, [new("CO", "45", 20m), new("PR", "2", 5m), new("CO", "253", 0.40m)])]);
        var attached = await AttachAsync(client, location, second);
        Assert.Equal(HttpStatusCode.Accepted, attached.StatusCode);
        var file = Assert.Single((await attached.JsonAsync()).GetProperty("files").EnumerateArray()).GetProperty("file").GetInt32();
        var current = await HoldAsync(connection, job);

        // The first worker can neither keep its hold nor publish; the reader's file is gone, so it finishes nothing.
        Assert.False(await ReconciliationStore.RenewAsync(connection, stale, now, TimeSpan.FromMinutes(5)));
        Assert.False(await ReconciliationStore.PublishAsync(connection, stale, 0, [new("matched", "matches_estimate", "{}")], now, complete: true));
        Assert.NotEqual(reading, file);
        Assert.Equal("notOpen", await ReconciliationStore.FinishFileAsync(connection, job, reading!.Value, new byte[32], [], 0, 0, now));
        Assert.Equal(0, await api.CountAsync("job.reconciliation_line", location));

        // The current worker still can.
        Assert.True(await ReconciliationStore.PublishAsync(connection, current, 0, [new("matched", "matches_estimate", "{}")], now, complete: true));
    }

    /// <summary>Holds the job's queued reconciliation as a worker would, whichever other test's is queued first.</summary>
    private static async Task<ReconciliationLease> HoldAsync(Npgsql.NpgsqlConnection connection, Guid job) =>
        await connection.QuerySingleAsync<ReconciliationLease>(
            """
            UPDATE job.reconciliation r SET state = 'running', lease_number = r.lease_number + 1, lease_expires = now() + interval '1 hour', attempts = 1
            FROM job.job j WHERE j.id = r.job_id AND r.job_id = @job AND r.state = 'queued'
            RETURNING r.job_id AS Job, r.run AS Run, r.lease_number AS Number, j.bundle_id AS BundleId, j.qp_status AS QpStatus, r.published_as_of AS PublishedAsOf, r.lease_expires AS Expires
            """,
            new { job });

    // RCN-02: with no allowed amount, or adjustments that do not add up to the charge less the payment, the amounts that
    // cannot be relied on are not compared, and each reason is given.
    [Fact]
    [Trait("Req", "RCN-02")]
    public async Task Amounts_the_remittance_does_not_support_are_not_compared()
    {
        var client = api.As("owner-reconcile-unsupported");
        var location = await PricedJobAsync(client, Enumerable.Range(1, 2).SelectMany(n => (IEnumerable<string>)[Synthetic837.Claim($"TESTCLAIM{n}"), .. Synthetic837.Line(1, TestWorld.Drug)]));
        await AttachAsync(client, location, Synthetic835.File(
            43.52m,
            [
                // No allowed amount (AMT B6), though the line balances: 45 - 15 - 6 - 0.48 = 23.52.
                .. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, null, AsEstimated),

                // 45 - 15 - 6 - 0.48 = 23.52 adjusted, yet 20.00 paid.
                .. Synthetic835.Claim("TESTCLAIM2", 45m, 20m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 20m, 30m, AsEstimated),
            ]));
        await api.RunJobsAsync();

        var rows = await RowsAsync(client, location);
        var unreported = Row(rows, "TESTCLAIM1");
        Assert.Equal("needs_review", Status(unreported));
        Assert.Equal(["allowed_not_reported"], Reasons(unreported));
        var comparison = unreported.GetProperty("comparisons")[0];
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (comparison.GetProperty("allowedDifference").ValueKind, comparison.GetProperty("paymentDifference").ValueKind));
        Assert.Equal("allowed_not_reported", comparison.GetProperty("paymentNotCompared").GetProperty("reason").GetString());

        var unbalanced = Row(rows, "TESTCLAIM2");
        Assert.Equal("needs_review", Status(unbalanced));
        Assert.Contains("line_not_balanced", Reasons(unbalanced));
        comparison = unbalanced.GetProperty("comparisons")[0];
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (comparison.GetProperty("allowedDifference").ValueKind, comparison.GetProperty("paymentDifference").ValueKind));
        Assert.Equal(30m, comparison.GetProperty("reportedAllowed").GetMoney());
    }

    private static readonly string[] Visits = ["20260801", "20260815", "20260820"];

    private static IEnumerable<string> PaidOn(string date, string claim = "TESTCLAIM1") =>
        [.. Synthetic835.Claim(claim, 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated, date: date)];

    private static IEnumerable<string> Refused(string claim) => [.. Synthetic835.Claim(claim, 45m, 0m, status: "4"), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [new("CO", "TEST1", 45m)])];

    private async Task<List<JsonElement>> ComparedAsync(HttpClient client, string location, params string[] files)
    {
        foreach (var file in files)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await AttachAsync(client, location, file)).StatusCode);
        }

        await api.RunJobsAsync();
        return await RowsAsync(client, location);
    }

    // A practice can send the patient's account number with every visit: each remittance claim then answers the visit its
    // lines are of, and one for a visit the job does not have answers none.
    [Fact]
    [Trait("Req", "RCN-02")]
    public async Task Claims_that_share_a_number_are_told_apart_by_their_lines()
    {
        var client = api.As("owner-reconcile-account");
        var location = await PricedJobAsync(client, Visits.SelectMany(d => (string[])[Synthetic837.Claim("TESTACCOUNT1"), .. Synthetic837.Line(1, TestWorld.Drug, date: d)]));
        var rows = await ComparedAsync(client, location, Synthetic835.File(66.64m,
        [
            .. Synthetic835.Claim("TESTACCOUNT1", 45m, 19.60m, 5m), .. Synthetic835.Line(TestWorld.Drug, 45m, 19.60m, 25m, First, date: "20260815"),
            .. PaidOn("20260801", "TESTACCOUNT1"),
            .. PaidOn("20260829", "TESTACCOUNT1"),
        ]));
        Assert.Equal(
            [("2026-08-15", "potential_underpayment", ""), ("2026-08-20", "unmatched", "priced_line_unmatched"), ("2026-08-29", "unmatched", "remittance_line_unmatched"), ("2026-08-01", "matches_estimate", "")],
            rows.Select(r => (
                (r.GetProperty("priced") is { ValueKind: JsonValueKind.Object } priced ? priced.GetProperty("dateOfService") : r.GetProperty("remittance").GetProperty("from")).GetString()!,
                Status(r)!,
                string.Join(",", Reasons(r)))));
    }

    [Fact]
    [Trait("Req", "RCN-02")]
    public async Task A_claim_denied_and_then_paid_or_answered_in_parts_is_compared()
    {
        var client = api.As("owner-reconcile-again");
        var location = await PricedJobAsync(client,
        [
            Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug),
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug), .. Synthetic837.Line(2, TestWorld.Cane, units: "1", charge: "80", modifiers: "NU"),
            Synthetic837.Claim("TESTCLAIM3"), .. Synthetic837.Line(1, TestWorld.Drug),
        ]);

        // Claim 1 is denied, then paid. Claim 2's two lines come in two remittance claims. Claim 3 is paid twice, with
        // nothing taken back: which payment stands is not known.
        var rows = await ComparedAsync(client, location,
            Synthetic835.File(47.04m, [.. Refused("TESTCLAIM1"), .. Paid("TESTCLAIM2"), .. Paid("TESTCLAIM3")]),
            Synthetic835.File(47.04m, [.. Paid("TESTCLAIM1"), .. Synthetic835.Claim("TESTCLAIM2", 80m, 0m), .. Cane, .. Paid("TESTCLAIM3")], paid: "20261224"));

        var again = Row(rows, "TESTCLAIM1");
        Assert.Equal(("matches_estimate", "2026-12-24"), (Status(again), again.GetProperty("remittance").GetProperty("paid").GetString()));
        Assert.Equal(["claim_answered_again"], Reasons(again));
        Assert.Contains("2026-12-24", again.GetProperty("reasons")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal(
            [(1, "matched", "matches_estimate"), (2, "matched", "denied")],
            rows.Where(r => r.GetProperty("controlNumber").GetString() == "TESTCLAIM2").Select(r => (r.GetProperty("priced").GetProperty("line").GetInt32(), r.GetProperty("kind").GetString()!, Status(r)!)).OrderBy(r => r.Item1));
        Assert.Equal(["needs_review", "needs_review", "needs_review"], rows.Where(r => r.GetProperty("controlNumber").GetString() == "TESTCLAIM3").Select(Status));
    }

    // Medicare takes a payment back before it changes one (S28), so a later denial, as of a claim sent twice, leaves the first
    // answer standing, whichever file it is in; also one that allowed the service and put all of it to the deductible. Two
    // answers that each allowed something stay uncertain.
    [Fact]
    [Trait("Req", "RCN-02")]
    public async Task A_claim_answered_and_then_denied_again_keeps_its_first_answer()
    {
        var client = api.As("owner-reconcile-duplicate");
        var location = await PricedJobAsync(client, Enumerable.Range(1, 4).SelectMany(n => (string[])[Synthetic837.Claim($"TESTCLAIM{n}"), .. Synthetic837.Line(1, TestWorld.Drug)]));
        IEnumerable<string> Duplicate(string claim) => [.. Synthetic835.Claim(claim, 45m, 0m, status: "4"), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, null, [new("OA", "TEST1", 45m)])];
        IEnumerable<string> Deductible(string claim) => [.. Synthetic835.Claim(claim, 45m, 0m, 30m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 30m, [new("CO", "45", 15m), new("PR", "1", 30m)])];
        var rows = await ComparedAsync(client, location,
            Synthetic835.File(0m, [.. Duplicate("TESTCLAIM1"), .. Duplicate("TESTCLAIM2"), .. Deductible("TESTCLAIM4")], paid: "20261224"),
            Synthetic835.File(43.12m, [.. PaidFirst("TESTCLAIM1"), .. Deductible("TESTCLAIM2"), .. Refused("TESTCLAIM3"), .. Paid("TESTCLAIM4")]));

        var paid = Row(rows, "TESTCLAIM1");
        Assert.Equal(("potential_underpayment", "19.60"), (Status(paid), paid.GetProperty("remittance").GetProperty("payment").GetString()));
        Assert.Contains("claim_denied_again", Reasons(paid));
        var allowed = Row(rows, "TESTCLAIM2");
        Assert.NotEqual("denied", Status(allowed));
        Assert.Equal("30.00", allowed.GetProperty("remittance").GetProperty("allowed").GetString());
        Assert.Contains("claim_denied_again", Reasons(allowed));
        Assert.Equal("denied", Status(Row(rows, "TESTCLAIM3")));
        Assert.All(rows.Where(r => r.GetProperty("controlNumber").GetString() == "TESTCLAIM4"), r => Assert.Equal("needs_review", Status(r)));
    }

    // A line billed at $0, such as a code reported for information, comes back with no charge and no payment: it says nothing
    // about whether the others were denied.
    [Fact]
    [Trait("Req", "RCN-02")]
    public async Task A_denial_that_lists_a_line_without_a_charge_is_still_a_denial()
    {
        var client = api.As("owner-reconcile-nocharge");
        var location = await PricedJobAsync(client, [Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug), .. Synthetic837.Line(2, TestWorld.Cane, units: "1", charge: "0", modifiers: "NU")]);
        string[] free = [.. Synthetic835.Line(TestWorld.Cane, 0m, 0m, null, [], modifiers: "NU")];
        var rows = await ComparedAsync(client, location,
            Synthetic835.File(0m, [.. Refused("TESTCLAIM1"), .. free]),
            Synthetic835.File(23.52m, [.. Paid("TESTCLAIM1"), .. free], paid: "20261224"));
        var again = rows.Single(r => r.GetProperty("kind").GetString() == "matched" && r.GetProperty("priced").GetProperty("line").GetInt32() == 1);
        Assert.Equal(("matches_estimate", "2026-12-24"), (Status(again), again.GetProperty("remittance").GetProperty("paid").GetString()));
        Assert.Contains("claim_answered_again", Reasons(again));
    }

    [Fact]
    [Trait("Req", "RCN-02")]
    public async Task A_claim_denied_as_a_whole_or_answered_unreadably_says_so_on_its_lines()
    {
        var client = api.As("owner-reconcile-whole");
        var location = await PricedJobAsync(client, Enumerable.Range(1, 2).SelectMany(n => (string[])[Synthetic837.Claim($"TESTCLAIM{n}"), .. Synthetic837.Line(1, TestWorld.Drug)]));
        var rows = await ComparedAsync(client, location, Synthetic835.File(0m,
        [
            .. Synthetic835.Claim("TESTCLAIM1", 45m, 0m, status: "4", adjustments: [new("CO", "TEST1", 45m)]),
            .. Synthetic835.Claim("TESTCLAIM2", 45m, 20m),
            .. Synthetic835.Claim("TESTCLAIM3", 45m, 0m, status: "4", adjustments: [new("PR", "TEST2", 45m)]),
        ]));

        var denied = Row(rows, "TESTCLAIM1");
        Assert.Equal("denied", Status(denied));
        Assert.Equal(["claim_denied_whole"], Reasons(denied));
        Assert.Contains("CO-TEST1", denied.GetProperty("reasons")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal((JsonValueKind.Null, -30m), (denied.GetProperty("remittance").GetProperty("line").ValueKind, Assert.Single(denied.GetProperty("comparisons").EnumerateArray()).GetProperty("allowedDifference").GetMoney()));

        // The one not read has a row of its own too, with its number.
        var unread = rows.Where(r => r.GetProperty("controlNumber").GetString() == "TESTCLAIM2").ToDictionary(r => r.GetProperty("kind").GetString()!, r => Assert.Single(Reasons(r)));
        Assert.Equal(new Dictionary<string, string?> { ["priced"] = "remittance_claim_unread", ["skipped"] = "remittance_claim_skipped" }, unread);
        Assert.Contains("no service lines", rows.Single(r => r.GetProperty("kind").GetString() == "priced").GetProperty("reasons")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal(["remittance_claim_unmatched"], Reasons(Row(rows, "TESTCLAIM3")));

        var totals = (await (await client.Get(location + "/reconciliation")).JsonAsync()).GetProperty("totals");
        Assert.Equal((1, 45m, 30m), (totals.GetProperty("denied").GetProperty("lines").GetInt32(), totals.GetProperty("denied").GetProperty("charge").GetMoney(), totals.GetProperty("denied").GetProperty("estimatedAllowed").GetMoney()));
    }

    // CLP06 is MA or MB for Medicare (S19): another payer's claim is never compared with Medicare's prices.
    [Fact]
    [Trait("Req", "RCN-02")]
    public async Task A_claim_another_payer_paid_is_not_compared_and_modifiers_may_come_in_another_order()
    {
        var client = api.As("owner-reconcile-payer");
        var location = await PricedJobAsync(client,
        [
            Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug),
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug, modifiers: "JW:GP"),
        ]);
        var rows = await ComparedAsync(client, location, Synthetic835.File(47.04m,
        [
            .. Paid("TESTCLAIM1").Select(s => s.Replace("*MB*", "*12*", StringComparison.Ordinal)),
            .. Synthetic835.Claim("TESTCLAIM2", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, AsEstimated, modifiers: "GP:JW"),
        ]));
        Assert.Equal(("needs_review", "not_original_medicare"), (Status(Row(rows, "TESTCLAIM1")), Assert.Single(Reasons(Row(rows, "TESTCLAIM1")))));
        Assert.Empty(Row(rows, "TESTCLAIM1").GetProperty("comparisons").EnumerateArray());
        Assert.Equal("matched", Row(rows, "TESTCLAIM2").GetProperty("kind").GetString());
    }

    // 85 percent of the $60.00 a physician is paid, a nurse practitioner's rate (Claims Processing Manual chapter 12, 120).
    [Theory]
    [InlineData(false, "51.00", "needs_review", "provider_type_may_differ")]
    [InlineData(true, "51.00", "needs_review", "provider_type_may_differ")]
    [InlineData(true, "40.00", "needs_review", "provider_type_not_read")]
    [InlineData(false, "40.00", "potential_underpayment", null)]
    [InlineData(true, "60.00", "matches_estimate", null)]
    [Trait("Req", "RCN-02")]
    public async Task A_payment_at_another_clinicians_rate_is_no_underpayment(bool named, string amount, string status, string? reason)
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForQualifyingStatus);
        try
        {
            var client = api.As($"owner-reconcile-clinician-{named}-{amount}");
            var body = (string[])[.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. named ? Synthetic837.Rendering("TEST00000X") : [], .. Synthetic837.Line(1, TestWorld.PhysicianService, units: "1", charge: "100")];
            var location = (await UploadAsync(client, Synthetic837.File(body), "?priceAll=true&qpStatus=notQp")).Headers.Location!.ToString();
            await api.RunJobsAsync();
            var allowed = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);
            var (share, kept) = (allowed * 0.2m, allowed * 0.016m);
            var paid = allowed - share - kept;
            var row = Assert.Single(await ComparedAsync(client, location, Synthetic835.File(paid,
                [.. Synthetic835.Claim("TESTCLAIM1", 100m, paid, share), .. Synthetic835.Line(TestWorld.PhysicianService, 100m, paid, allowed, [new("CO", "45", 100m - allowed), new("PR", "2", share), new("CO", "253", kept)])])));
            Assert.Equal((status, reason), (Status(row), Reasons(row).SingleOrDefault()));
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    [Fact]
    [Trait("Req", "RCN-05")]
    public async Task A_row_with_several_estimates_marks_the_one_the_totals_count()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForQualifyingStatus);
        try
        {
            var client = api.As("owner-reconcile-counted");
            var location = await PricedJobAsync(client, [Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.PhysicianService, units: "1", charge: "100")]);

            // The payment is not explained, so only the allowed amounts differ: 10.00 and 8.00 above the estimates.
            await ComparedAsync(client, location, Synthetic835.File(54.88m,
                [.. Synthetic835.Claim("TESTCLAIM1", 100m, 54.88m, 14m), .. Synthetic835.Line(TestWorld.PhysicianService, 100m, 54.88m, 70m, [new("CO", "45", 30m), new("PR", "2", 14m), new("CO", "253", 1.12m)])]));
            var csv = (await (await client.Get(location + "/reconciliation.csv")).Content.ReadAsStringAsync(Cancel)).Split("\r\n");
            var counted = csv[0].Split(',').ToList().IndexOf("Counted in totals");
            Assert.Equal(["yes", "no"], csv.Skip(1).Where(l => l.Length > 0).Select(l => l.Split(',')[counted]));
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string file, string query = "", string mediaType = "application/edi-x12")
    {
        using var content = new StringContent(file, Encoding.UTF8, new MediaTypeHeaderValue(mediaType));
        return await client.PostAsync(new Uri("/api/v1/jobs" + query, UriKind.Relative), content, Cancel);
    }

    private static async Task<HttpResponseMessage> AttachAsync(HttpClient client, string location, string file)
    {
        using var content = new StringContent(file, Encoding.UTF8, new MediaTypeHeaderValue("application/edi-x12"));
        return await client.PostAsync(new Uri(location + "/remittances", UriKind.Relative), content, Cancel);
    }

    private static async Task<List<JsonElement>> RowsAsync(HttpClient client, string location)
    {
        var response = await client.Get(location + "/reconciliation/lines?count=500");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.JsonAsync()).GetProperty("lines").EnumerateArray()];
    }

    private static JsonElement Row(IEnumerable<JsonElement> rows, string controlNumber) =>
        Assert.Single(rows, r => r.GetProperty("controlNumber").ValueKind == JsonValueKind.String && r.GetProperty("controlNumber").GetString() == controlNumber);

    private static string? Status(JsonElement row) => row.GetProperty("status").GetProperty("reason").GetString();

    private static List<string?> Reasons(JsonElement row) => [.. row.GetProperty("reasons").EnumerateArray().Select(r => r.GetProperty("reason").GetString())];

    /// <summary>Estimated, reported and difference, of the allowed amount or the payment.</summary>
    private static (decimal, decimal, decimal) Amounts(JsonElement row, string amount)
    {
        var comparison = Assert.Single(row.GetProperty("comparisons").EnumerateArray());
        return (comparison.GetProperty($"estimated{amount}").GetMoney(), comparison.GetProperty($"reported{amount}").GetMoney(), comparison.GetProperty($"{char.ToLowerInvariant(amount[0])}{amount[1..]}Difference").GetMoney());
    }

    /// <summary>Every row kept for a job's reconciliation, as text.</summary>
    private async Task<string> KeptAsync(string location)
    {
        await using var command = api.Database.Source.CreateCommand(
            """
            SELECT concat_ws('|',
              (SELECT string_agg(t::text, '|') FROM job.remittance_file t WHERE job_id = @id),
              (SELECT string_agg(t::text, '|') FROM job.remittance_claim t WHERE job_id = @id),
              (SELECT string_agg(t::text, '|') FROM job.reconciliation_line t WHERE job_id = @id))
            """);
        command.Parameters.AddWithValue("id", Guid.Parse(location.Split('/')[^1]));
        return (string)(await command.ExecuteScalarAsync(Cancel))!;
    }
}

/// <summary>Amounts in the API are strings, as in every result.</summary>
internal static class MoneyJson
{
    public static decimal GetMoney(this JsonElement amount) => decimal.Parse(amount.GetString()!, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
}
