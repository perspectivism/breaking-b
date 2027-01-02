using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BreakingB.Api.Hosting;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Jobs;
using BreakingB.Bulk.Reading;
using BreakingB.Bulk.Results;
using BreakingB.Engine;
using BreakingB.Identity;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Bulk jobs over REST on SYNTHETIC files: upload, review, pricing by a worker, results, downloads, deletion, ownership
/// and idempotency (BULK-01 to BULK-11). Amounts come from <see cref="TestWorld"/>, so they are arithmetic only.
/// </summary>
public sealed class JobApiTests(JobApiTests.Factory api) : IClassFixture<JobApiTests.Factory>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>One drug line on August 1, 2026: 3 units at $10.00 (synthetic) is $30.00.</summary>
    private static readonly string DrugCsv = $"claim,code,units,date,charge\nTESTCLAIM1,{TestWorld.Drug},3,2026-08-01,45\n";

    // GEO-04: the ZIP code prices the line, so a state it is not in is said beside the amount.
    [Fact]
    [Trait("Req", "GEO-04")]
    [Trait("Req", "BULK-01")]
    public async Task A_row_whose_ZIP_code_is_in_another_state_says_so()
    {
        var client = api.As("owner-other-state");
        var csv = $"code,modifiers,units,date,zip,state\n{TestWorld.Cane},NU,1,2026-05-01,{TestWorld.Zip},GA\n{TestWorld.Cane},NU,1,2026-05-01,{TestWorld.Zip},{TestWorld.State}\n";
        var location = (await UploadAsync(client, csv, "?priceAll=true")).Headers.Location!.ToString();
        await api.RunJobsAsync();
        var lines = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().OrderBy(l => l.GetProperty("claim").GetInt32()).ToList();
        var estimates = lines.Select(l => l.GetProperty("requested").GetProperty("estimates")[0]).ToList();
        Assert.Equal(estimates[1].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString(), estimates[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
        Assert.Contains($"ZIP code {TestWorld.Zip} is in {TestWorld.State}, not GA. This estimate is for the ZIP code: correct whichever is wrong.", estimates[0].GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("zip_state_differs", estimates[1].GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "BULK-11")]
    [Trait("Req", "EDI-01")]
    [Trait("Req", "EDI-03")]
    public async Task An_837P_priced_at_once_reaches_complete_with_a_summary_and_results()
    {
        var client = api.As("owner-837");
        var upload = await UploadAsync(client, Synthetic837.File(Synthetic837.OneDrugClaim()), "?priceAll=true");
        Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
        Assert.Equal("no-store", upload.Headers.CacheControl?.ToString());
        var job = await upload.JsonAsync();
        Assert.Equal("837p", job.GetProperty("format").GetString());
        Assert.Equal("queued", job.GetProperty("state").GetString());
        Assert.Equal(upload.Headers.Location!.ToString(), $"/api/v1/jobs/{job.GetProperty("id").GetString()}");

        await api.RunJobsAsync();
        var done = await (await client.Get(upload.Headers.Location.ToString())).JsonAsync();
        Assert.Equal("complete", done.GetProperty("state").GetString());
        Assert.Equal(1, done.GetProperty("progress").GetProperty("linesPriced").GetInt32());

        var summary = await (await client.Get(upload.Headers.Location + "/summary")).JsonAsync();
        var total = Assert.Single(summary.GetProperty("totals").EnumerateArray());
        Assert.Equal("30.00", total.GetProperty("allowed").GetString());
        Assert.True(total.GetProperty("complete").GetBoolean());

        // The submitted charge is reviewed against the allowed amount; the claim is never called underpaid or overpaid.
        var review = Assert.Single(summary.GetProperty("chargeReviews").EnumerateArray());
        Assert.Equal(1, review.GetProperty("lines").GetInt32());
        Assert.False(string.IsNullOrEmpty(review.GetProperty("status").GetString()));
        Assert.DoesNotMatch("(?i)underpaid|overpaid", summary.GetRawText());

        var page = await (await client.Get(upload.Headers.Location + "/results")).JsonAsync();
        var line = Assert.Single(page.GetProperty("lines").EnumerateArray());
        Assert.Equal("priced", line.GetProperty("status").GetString());
        Assert.Equal("TESTCLAIM1", line.GetProperty("controlNumber").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);
    }

    [Fact]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "EXP-09")]
    public async Task A_flagged_claim_is_edited_in_review_keeps_its_original_and_is_then_priced()
    {
        var client = api.As("owner-review");
        // A cane is priced in a state, so a line without a ZIP code waits for review.
        var csv = $"claim,code,modifier,units,date\nTESTCLAIM1,{TestWorld.Cane},NU,1,2026-05-01\n";
        var location = (await UploadAsync(client, csv)).Headers.Location!.ToString();
        var job = await (await client.Get(location)).JsonAsync();
        Assert.Equal("review", job.GetProperty("state").GetString());
        Assert.Equal(1, job.GetProperty("progress").GetProperty("claimsFlagged").GetInt32());

        var claims = await (await client.Get(location + "/claims?flagged=true")).JsonAsync();
        var line = Assert.Single(Assert.Single(claims.GetProperty("claims").EnumerateArray()).GetProperty("lines").EnumerateArray());
        Assert.Equal("missing_input", line.GetProperty("flag").GetProperty("reason").GetString());

        var edit = new { claims = new[] { new { claim = 1, lines = new[] { new { line = 1, fields = new { code = TestWorld.Cane, modifiers = new[] { "NU" }, units = "1", dateOfService = "2026-05-01", zip = TestWorld.Zip } } } } } };
        var edited = await (await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), edit, ApiFactory.Json, Cancel)).JsonAsync();
        Assert.Equal(0, edited.GetProperty("progress").GetProperty("claimsFlagged").GetInt32());
        var reviewed = Assert.Single(Assert.Single((await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, reviewed.GetProperty("original").GetProperty("zip").ValueKind);
        Assert.Equal(TestWorld.Zip, reviewed.GetProperty("fields").GetProperty("zip").GetString());

        var queued = await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        Assert.Equal("queued", (await queued.JsonAsync()).GetProperty("state").GetString());
        var again = await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), edit, ApiFactory.Json, Cancel);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        await api.RunJobsAsync();
        var result = Assert.Single((await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray());
        Assert.True(result.GetProperty("editedBeforePricing").GetBoolean());
    }

    // One request is saved as a whole or not at all: a claim that does not exist leaves the first claim's edit unsaved and
    // the job in review.
    [Fact]
    [Trait("Req", "BULK-01")]
    public async Task A_review_that_names_a_missing_line_saves_and_prices_nothing()
    {
        var client = api.As("owner-review-whole");
        var csv = $"claim,code,modifier,units,date\nTESTCLAIM1,{TestWorld.Cane},NU,1,2026-05-01\n";
        var location = (await UploadAsync(client, csv)).Headers.Location!.ToString();
        var lines = new[] { new { line = 1, fields = new { code = TestWorld.Cane, modifiers = new[] { "NU" }, units = "2", dateOfService = "2026-05-01", zip = TestWorld.Zip } } };
        var answer = await client.PatchAsJsonAsync(
            new Uri(location, UriKind.Relative), new { priceAll = true, claims = new[] { new { claim = 1, lines }, new { claim = 2, lines } } }, ApiFactory.Json, Cancel);
        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);

        var job = await (await client.Get(location)).JsonAsync();
        Assert.Equal(("review", 1), (job.GetProperty("state").GetString(), job.GetProperty("progress").GetProperty("claimsFlagged").GetInt32()));
        var kept = Assert.Single(Assert.Single((await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines").EnumerateArray());
        Assert.Equal("1", kept.GetProperty("fields").GetProperty("units").GetString());
    }

    [Fact]
    [Trait("Req", "EDI-07")]
    public async Task A_line_counting_minutes_for_a_code_not_paid_by_them_stays_unpriced_whatever_count_review_types()
    {
        var client = api.As("owner-restriction");

        // The second line counts minutes (S1 SV103 MJ) for a drug, which is paid by the unit; it waits in review.
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug),
            .. Synthetic837.Line(2, TestWorld.Drug, units: "30", unitBasis: "MJ"),
        ];
        var location = (await UploadAsync(client, Synthetic837.File(body))).Headers.Location!.ToString();
        var read = Assert.Single((await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines")[1];
        Assert.Equal("input_invalid", read.GetProperty("flag").GetProperty("reason").GetString());

        // The review page sends every line of the claim, here with a unit typed on the minutes line.
        var edit = new
        {
            claims = new[]
            {
                new
                {
                    claim = 1,
                    lines = new[]
                    {
                        new { line = 1, fields = new { code = TestWorld.Drug, units = "3", charge = "50", dateOfService = "2026-08-01" } },
                        new { line = 2, fields = new { code = TestWorld.Drug, units = "1", charge = "45", dateOfService = "2026-08-01" } },
                    },
                },
            },
        };
        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), edit, ApiFactory.Json, Cancel)).StatusCode);
        var edited = Assert.Single((await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines")[1];
        Assert.Equal("input_invalid", edited.GetProperty("flag").GetProperty("reason").GetString());

        // The page is told, so opening the claim in the worksheet leaves the line out (WS-05).
        Assert.Equal("input_invalid", edited.GetProperty("restriction").GetProperty("reason").GetString());
        var first = Assert.Single((await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines")[0];
        Assert.Equal(JsonValueKind.Null, first.GetProperty("restriction").ValueKind);

        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();
        var results = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(["priced", "unavailable"], results.Select(l => l.GetProperty("status").GetString()));
    }

    [Fact]
    [Trait("Req", "EDI-12")]
    public async Task An_837_equipment_line_is_priced_at_the_patients_address_never_the_billing_providers()
    {
        var client = api.As("owner-equipment");
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(billingZip: Synthetic837.LineFacilityZip), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Cane, units: "1", modifiers: "NU", date: "20260501"),
            "HL*3*1*22*0", "SBR*P*18*******MB", "NM1*IL*1*TESTPATIENT*BETA****MI*TEST0000002",
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Cane, units: "1", modifiers: "NU", date: "20260501"),
        ];
        var location = (await UploadAsync(client, Synthetic837.File(body))).Headers.Location!.ToString();
        var claims = (await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray().ToList();

        var known = Assert.Single(claims[0].GetProperty("lines").EnumerateArray());
        Assert.Equal(TestWorld.Zip, known.GetProperty("fields").GetProperty("zip").GetString());
        Assert.Equal(TestWorld.State, known.GetProperty("fields").GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, known.GetProperty("flag").ValueKind);

        // The second patient's address gives no state: the line waits for one, and no other location stands in.
        var unknown = Assert.Single(claims[1].GetProperty("lines").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, unknown.GetProperty("fields").GetProperty("zip").ValueKind);
        Assert.StartsWith("Needs the patient's state", unknown.GetProperty("flag").GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "BULK-05")]
    [Trait("Req", "BULK-07")]
    [Trait("Req", "BULK-11")]
    [Trait("Req", "CODE-06")]
    [Trait("Req", "DESC-05")]
    [Trait("Req", "EXP-05")]
    public async Task Downloads_come_in_several_formats_escape_formulas_and_delete_nothing()
    {
        // The code set, with a synthetic description for the drug; the rest of this class needs none.
        await TestCatalog.CodesAsync(api.Database.Source);
        await using (var codes = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await codes.ExecuteAsync("UPDATE ref.hcpcs_code SET code = @Drug, long_description = 'Synthetic drug, 1 mg' WHERE code = 'A0428'", new { TestWorld.Drug });
        }

        var client = api.As("owner-downloads");
        var csv = $"claim,code,units,date,charge\n=HYPERLINK(1),{TestWorld.Drug},3,2026-08-01,45\n";
        var location = (await UploadAsync(client, csv, "?priceAll=true")).Headers.Location!.ToString();
        Assert.Equal(HttpStatusCode.Conflict, (await client.Get(location + "/results.csv")).StatusCode);
        await api.RunJobsAsync();

        var lines = await client.Get(location + "/results.csv");
        Assert.Equal("text/csv", lines.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", lines.Content.Headers.ContentDisposition?.DispositionType);
        var text = await lines.Content.ReadAsStringAsync(Cancel);
        Assert.StartsWith("Claim,Line,Claim control number,Code,Description,", text, StringComparison.Ordinal);
        Assert.Contains(",'=HYPERLINK(1),", text, StringComparison.Ordinal);
        Assert.Contains(",30.00,", text, StringComparison.Ordinal);

        var summary = await (await client.Get(location + "/summary.csv")).Content.ReadAsStringAsync(Cancel);
        Assert.Contains("Allowed total", summary, StringComparison.Ordinal);

        var json = await (await client.Get(location + "/results.json?trace=true")).JsonAsync();
        Assert.Contains("trace", Assert.Single(json.GetProperty("lines").EnumerateArray()).GetProperty("requested").GetProperty("estimates")[0].EnumerateObject().Select(p => p.Name));
        var ndjson = await (await client.Get(location + "/results.ndjson")).Content.ReadAsStringAsync(Cancel);
        var row = JsonDocument.Parse(Assert.Single(ndjson.Split('\n', StringSplitOptions.RemoveEmptyEntries))).RootElement;
        Assert.Equal(JsonValueKind.String, row.GetProperty("input").GetProperty("code").ValueKind);

        // Each names its code (DESC-05) and what CMS says about coverage (CODE-06); JobsTests checks what could change its amounts.
        var found = (await (await client.Post("/api/v1/codes/search", new { q = TestWorld.Drug, date = "2026-08-01" })).JsonAsync()).GetProperty("items")[0];
        var description = found.GetProperty("description").GetString()!;
        Assert.Equal((description, "CMS"), (row.GetProperty("description").GetString(), row.GetProperty("descriptionSource").GetString()));
        Assert.Contains($",{TestWorld.Drug},{ResultFiles.Cell(description)},", text, StringComparison.Ordinal);
        Assert.Contains("," + ResultFiles.Cell(row.GetProperty("requested").GetProperty("coverage").GetProperty("text").GetString()) + ",", text, StringComparison.Ordinal);
        await using (var stored = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            // Never stored with the job, so licensed words leave with their license (CPT-06).
            Assert.Equal(0, await stored.ExecuteScalarAsync<int>("SELECT count(*) FROM job.job_result WHERE result->>'description' IS NOT NULL"));
        }
        Assert.Equal(JsonValueKind.Null, row.GetProperty("requested").GetProperty("estimates")[0].GetProperty("trace").ValueKind);

        // Downloads delete nothing: the job and its results are all still there.
        Assert.Equal(HttpStatusCode.OK, (await client.Get(location + "/results.csv")).StatusCode);
        Assert.Equal(1, await api.CountAsync("job.job_result", location));
    }

    [Fact]
    [Trait("Req", "BULK-05")]
    public async Task Delete_job_hides_it_at_once_and_the_cleanup_removes_all_of_it_a_part_at_a_time()
    {
        var client = api.As("owner-delete");
        var location = (await UploadAsync(client, DrugCsv, "?priceAll=true")).Headers.Location!.ToString();
        await api.RunJobsAsync();
        Assert.Equal(1, await api.CountAsync("job.job_result", location));
        await using var connection = await api.Database.Source.OpenConnectionAsync(Cancel);

        // More lines than one transaction deletes, and a row in every table a job has.
        var job = Guid.Parse(location.Split('/')[^1]);
        await connection.ExecuteAsync(
            """
            INSERT INTO job.job_input (job_id, claim, line, fields) SELECT @job, 1 + n, 1, '{}' FROM generate_series(1, @rows) n;
            INSERT INTO job.job_claim (job_id, claim, service_at_billing) VALUES (@job, 1, true);
            INSERT INTO job.job_skipped (job_id, claim, position, reason) VALUES (@job, 9, 'row 9', 'synthetic');
            INSERT INTO job.job_tally (job_id, level_one, tally) VALUES (@job, true, '{}') ON CONFLICT DO NOTHING;
            INSERT INTO job.remittance_file (job_id, file, attached_at, payments, claims_read, claims_skipped) VALUES (@job, 1, now(), '[]', 1, 0);
            INSERT INTO job.remittance_claim (job_id, file, claim, skipped) VALUES (@job, 1, 1, '{}');
            INSERT INTO job.reconciliation (job_id, state, queued_at) VALUES (@job, 'complete', now());
            INSERT INTO job.reconciliation_line (job_id, row_number, kind, status, result) VALUES (@job, 1, 'priced', 'unmatched', '{}')
            """,
            new { job, rows = JobStore.DeletedTogether + 1 });
        var tables = (await connection.QueryAsync<string>(
            "SELECT DISTINCT table_name FROM information_schema.columns WHERE table_schema = 'job' AND column_name = 'job_id' AND table_name IN (SELECT relname FROM pg_class WHERE relkind = 'r')")).ToList();
        foreach (var table in tables)
        {
            Assert.NotEqual(0, await api.CountAsync("job." + table, location));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(new Uri(location, UriKind.Relative), Cancel)).StatusCode);
        foreach (var path in new[] { string.Empty, "/summary", "/results.csv", "/skipped", "/reconciliation" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.Get(location + path)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(new Uri(location, UriKind.Relative), Cancel)).StatusCode);

        await api.CleanUpAsync();
        foreach (var table in tables)
        {
            Assert.Equal(0, await api.CountAsync("job." + table, location));
        }

        Assert.Equal(0, await api.CountJobsAsync("owner-delete"));
    }

    [Fact]
    [Trait("Req", "BULK-06")]
    [Trait("Req", "BULK-09")]
    public async Task One_identity_never_reaches_anothers_job_and_Admins_see_health_only()
    {
        var batch = api.As("program-one", Roles.BatchClient);
        var location = (await UploadAsync(batch, DrugCsv)).Headers.Location!.ToString();
        Assert.Equal(HttpStatusCode.OK, (await batch.Get(location)).StatusCode);

        var other = api.As("program-two", Roles.BatchClient);
        foreach (var path in new[] { string.Empty, "/claims", "/summary", "/results", "/results.csv" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await other.Get(location + path)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(new Uri(location, UriKind.Relative), Cancel)).StatusCode);
        Assert.Empty((await (await other.Get("/api/v1/jobs")).JsonAsync()).GetProperty("jobs").EnumerateArray());

        // API clients price lines; batch jobs are for people and Batch clients (BULK-09).
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(api.As("program-three", Roles.ApiClient), DrugCsv)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.As("program-three", Roles.ApiClient).Get("/api/v1/jobs")).StatusCode);

        var admin = api.As("admin-health", Roles.Admin);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Get(location)).StatusCode);
        var health = await (await admin.Get("/api/v1/admin/jobs")).JsonAsync();
        var seen = health.GetProperty("jobs").EnumerateArray().Single(j => location.EndsWith(j.GetProperty("id").GetString()!, StringComparison.Ordinal));
        Assert.Equal("review", seen.GetProperty("state").GetString());
        Assert.DoesNotContain("TESTCLAIM1", health.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "BULK-01")]
    public async Task An_idempotency_key_returns_the_same_job_for_the_same_bytes_only()
    {
        var client = api.As("owner-keys");
        var first = await UploadAsync(client, DrugCsv, key: "upload-1");
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);

        var retry = await UploadAsync(client, DrugCsv, key: "upload-1");
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(first.Headers.Location, retry.Headers.Location);

        var otherBytes = await UploadAsync(client, DrugCsv + $"TESTCLAIM2,{TestWorld.Drug},1,2026-08-01,\n", key: "upload-1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, otherBytes.StatusCode);
        Assert.Equal("/problems/key-reused", (await otherBytes.JsonAsync()).GetProperty("type").GetString());
        var otherOptions = await UploadAsync(client, DrugCsv, "?priceAll=true", key: "upload-1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, otherOptions.StatusCode);

        // The key belongs to its identity: another identity's same key makes its own job.
        Assert.Equal(HttpStatusCode.Accepted, (await UploadAsync(api.As("owner-keys-2"), DrugCsv, key: "upload-1")).StatusCode);
    }

    [Fact]
    [Trait("Req", "API-03")]
    public async Task A_second_identical_upload_waits_while_the_first_is_read_then_gets_its_job()
    {
        var client = api.Streaming("owner-together");
        var bytes = Encoding.UTF8.GetBytes(DrugCsv);
        var paused = new PausedContent(bytes, bytes.Length / 2);
        using var first = KeyedUpload(paused);
        var sending = client.SendAsync(first, Cancel);
        for (var waited = 0; !await api.KeyHeldAsync("owner-together", "together-1"); waited++)
        {
            if (sending.IsCompleted)
            {
                using var ended = await sending;
                Assert.Fail($"The first upload ended: {ended.StatusCode} {await ended.Content.ReadAsStringAsync(Cancel)}");
            }

            Assert.True(waited < 600, "The first upload never claimed its key.");
            await Task.Delay(50, Cancel);
        }

        // The first upload holds the key until it is read: the same submission is told to wait.
        using var during = await client.SendAsync(KeyedUpload(new ByteArrayContent(bytes)), Cancel);
        Assert.Equal(HttpStatusCode.Conflict, during.StatusCode);
        Assert.NotNull(during.Headers.RetryAfter);

        paused.Resume.SetResult();
        using var created = await sending;
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        using var after = await client.SendAsync(KeyedUpload(new ByteArrayContent(bytes)), Cancel);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.Equal(created.Headers.Location, after.Headers.Location);
        Assert.Equal(1, await api.CountJobsAsync("owner-together"));
    }

    [Fact]
    [Trait("Req", "API-03")]
    public async Task An_upload_whose_reservation_a_retry_took_over_leaves_the_retrys_job_the_only_one()
    {
        var client = api.Streaming("owner-takeover");
        var bytes = Encoding.UTF8.GetBytes(DrugCsv);
        var paused = new PausedContent(bytes, bytes.Length / 2);
        using var first = KeyedUpload(paused);
        var sending = client.SendAsync(first, Cancel);
        await HeldAsync("owner-takeover", sending);

        // The first upload stalls past its reservation, as when its instance stops between reading and recording; a
        // retry with the key takes it and makes its job.
        await api.LapseKeyAsync("owner-takeover", "together-1");
        using var retry = await client.SendAsync(KeyedUpload(new ByteArrayContent(bytes)), Cancel);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);

        // The first upload then finishes reading: its job is dropped, never made reviewable beside the retry's.
        paused.Resume.SetResult();
        using var stalled = await sending;
        Assert.Equal(HttpStatusCode.Conflict, stalled.StatusCode);
        Assert.Equal(1, await api.CountJobsAsync("owner-takeover"));
        using var again = await client.SendAsync(KeyedUpload(new ByteArrayContent(bytes)), Cancel);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(retry.Headers.Location, again.Headers.Location);
    }

    [Theory]
    [Trait("Req", "API-03")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stalled_upload_never_fills_or_frees_the_reservation_a_retry_took(bool cut)
    {
        var owner = cut ? "owner-takeover-cut" : "owner-takeover-done";
        var client = api.Streaming(owner);
        var bytes = Encoding.UTF8.GetBytes(DrugCsv);
        var stalled = new PausedContent(bytes, bytes.Length / 2);
        using var first = KeyedUpload(stalled);
        using var dropped = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var firstSending = client.SendAsync(first, dropped.Token);
        await HeldAsync(owner, firstSending);
        await api.LapseKeyAsync(owner, "together-1");

        // The retry takes the key and is still being read when the first upload finishes, or is cut off.
        var retried = new PausedContent(bytes, bytes.Length / 2);
        using var retry = KeyedUpload(retried);
        var retrySending = client.SendAsync(retry, Cancel);
        for (var waited = 0; await api.CountJobsAsync(owner) < 2; waited++)
        {
            Assert.True(waited < 600, "The retry never started its job.");
            await Task.Delay(50, Cancel);
        }

        if (cut)
        {
            await dropped.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstSending);
            for (var waited = 0; await api.CountJobsAsync(owner) > 1; waited++)
            {
                Assert.True(waited < 600, "The cut-off upload kept its job.");
                await Task.Delay(50, Cancel);
            }

            // Its key release, which follows the job's removal, has had time to run.
            await Task.Delay(500, Cancel);
        }
        else
        {
            stalled.Resume.SetResult();
            using var finished = await firstSending;
            Assert.Equal(HttpStatusCode.Conflict, finished.StatusCode);
        }

        // The retry still holds the key: the same upload is told to wait, never given the first upload's job or a new one.
        using (var during = await client.SendAsync(KeyedUpload(new ByteArrayContent(bytes)), Cancel))
        {
            Assert.Equal(HttpStatusCode.Conflict, during.StatusCode);
        }

        retried.Resume.SetResult();
        using var made = await retrySending;
        Assert.Equal(HttpStatusCode.Accepted, made.StatusCode);
        using var after = await client.SendAsync(KeyedUpload(new ByteArrayContent(bytes)), Cancel);
        Assert.Equal(made.Headers.Location, after.Headers.Location);
        Assert.Equal(1, await api.CountJobsAsync(owner));
    }

    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "BULK-05")]
    public async Task An_upload_whose_job_is_deleted_before_it_is_recorded_leaves_its_key_free()
    {
        const string owner = "owner-deleted-reading";
        var client = api.Streaming(owner);
        var file = Encoding.UTF8.GetBytes(Synthetic837.File(Synthetic837.OneDrugClaim()));

        // The file is read and its job is about to be made reviewable when the job is deleted.
        var paused = new PausedContent(file, file.Length / 2);
        using var first = KeyedUpload(paused);
        var sending = client.SendAsync(first, Cancel);
        await using var connection = await api.Database.Source.OpenConnectionAsync(Cancel);
        for (var waited = 0; await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM job.job WHERE owner = @owner AND format = '837p'", new { owner }) == 0; waited++)
        {
            Assert.True(waited < 600, "The upload never started its job.");
            await Task.Delay(50, Cancel);
        }

        await using (var deleting = await connection.BeginTransactionAsync(Cancel))
        {
            await connection.ExecuteAsync("SELECT FROM job.job WHERE owner = @owner FOR NO KEY UPDATE", new { owner }, deleting);
            paused.Resume.SetResult();
            await using (var watcher = await api.Database.Source.OpenConnectionAsync(Cancel))
            {
                for (var waited = 0; await watcher.ExecuteScalarAsync<int>(
                    "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") == 0; waited++)
                {
                    Assert.True(waited < 600, "The upload never waited for its job.");
                    await Task.Delay(50, Cancel);
                }
            }

            await connection.ExecuteAsync("DELETE FROM job.job WHERE owner = @owner", new { owner }, deleting);
            await deleting.CommitAsync(Cancel);
        }

        using var gone = await sending;
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal("/problems/job-gone", (await gone.JsonAsync()).GetProperty("type").GetString());

        // Nothing was recorded under the key: the same upload again makes a job.
        using var again = await client.SendAsync(KeyedUpload(new ByteArrayContent([.. file, .. "\n\n"u8])), Cancel);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
    }

    private async Task HeldAsync(string owner, Task<HttpResponseMessage> sending)
    {
        for (var waited = 0; !await api.KeyHeldAsync(owner, "together-1"); waited++)
        {
            Assert.False(sending.IsCompleted, "The upload ended before it claimed its key.");
            Assert.True(waited < 600, "The upload never claimed its key.");
            await Task.Delay(50, Cancel);
        }
    }

    private static HttpRequestMessage KeyedUpload(HttpContent content)
    {
        content.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/jobs", UriKind.Relative)) { Content = content };
        request.Headers.Add("Idempotency-Key", "together-1");
        return request;
    }

    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "BULK-01")]
    public async Task An_upload_cut_off_leaves_no_job_and_frees_its_key()
    {
        var client = api.As("owner-cut");
        var before = await api.CountJobsAsync("owner-cut");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/jobs", UriKind.Relative)) { Content = new StreamContent(new BreakingStream(Encoding.UTF8.GetBytes(DrugCsv + DrugCsv))) };
        request.Headers.Add("Idempotency-Key", "cut-1");
        await Assert.ThrowsAnyAsync<Exception>(() => client.SendAsync(request, Cancel));
        Assert.Equal(before, await api.CountJobsAsync("owner-cut"));

        Assert.Equal(HttpStatusCode.Accepted, (await UploadAsync(client, DrugCsv, key: "cut-1")).StatusCode);
    }

    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "BULK-01")]
    public async Task A_file_that_cannot_be_read_is_refused_and_keeps_nothing_from_it()
    {
        var client = api.As("owner-rejected");
        var refused = await UploadAsync(client, "TESTPATIENT,TEST0000001\n1,2\n", key: "bad-1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        var problem = await refused.JsonAsync();
        Assert.Equal("/problems/upload-rejected", problem.GetProperty("type").GetString());
        Assert.DoesNotContain("TESTPATIENT", problem.GetRawText(), StringComparison.Ordinal);
        var job = await (await client.Get(refused.Headers.Location!.ToString())).JsonAsync();
        Assert.Equal("rejected", job.GetProperty("state").GetString());
        Assert.Equal(0, await api.CountAsync("job.job_input", refused.Headers.Location.ToString()));

        // The key is free for the fixed file.
        Assert.Equal(HttpStatusCode.Accepted, (await UploadAsync(client, DrugCsv, key: "bad-1")).StatusCode);
    }

    /// <summary>What people add by mistake, with what the refusal has to say.</summary>
    public static TheoryData<byte[], string> Other_files() => new()
    {
        { [.. "PK\u0003\u0004"u8, .. new byte[100]], "save it as CSV UTF-8" },
        { [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, .. new byte[100]], "Excel workbook" },
        { [.. "%PDF-1.7\n1 0 obj\n"u8], "This is a PDF" },
        { [.. "\r\n<!DOCTYPE html><html></html>"u8], "web page" },
        { Encoding.UTF8.GetBytes("\uFEFF" + new string('\n', 40) + "ISA*00*"), "interchange header" },
        { [0x89, .. "PNG\r\n"u8, 0x1A, 0x0A, 0, 0, 0, 13], "not a text file" },
    };

    [Theory]
    [MemberData(nameof(Other_files))]
    [Trait("Req", "EDI-07")]
    public async Task A_file_that_is_no_claim_file_is_refused_as_what_it_is(byte[] bytes, string says)
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/jobs") { Content = content };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var refused = await api.As($"owner-other-{Guid.NewGuid():N}").SendAsync(request, Cancel);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains(says, (await refused.JsonAsync()).GetProperty("detail").GetString()!, StringComparison.Ordinal);
    }

    // A spreadsheet's Unicode text has a mark, and zero bytes that are part of its letters.
    [Fact]
    [Trait("Req", "EDI-07")]
    public async Task A_CSV_file_in_UTF_16_is_read()
    {
        using var content = new ByteArrayContent([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(DrugCsv)]);
        content.Headers.ContentType = new("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/jobs") { Content = content };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Accepted, (await api.As("owner-utf16").SendAsync(request, Cancel)).StatusCode);
    }

    // The trailer is read last, after a batch of 1,000 lines and their claims has been saved: a refusal there removes
    // them too, with the claims' ZIP codes.
    [Fact]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "EDI-14")]
    public async Task A_file_refused_at_its_trailer_keeps_nothing_saved_before()
    {
        var client = api.As("owner-rejected-late");
        var file = string.Concat(Synthetic837.Large(claims: 1_001, linesPerClaim: 1)).Replace("IEA*1*000000001", "IEA*1*000000002", StringComparison.Ordinal);
        var refused = await UploadAsync(client, file);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        var location = refused.Headers.Location!.ToString();
        Assert.Equal("rejected", (await (await client.Get(location)).JsonAsync()).GetProperty("state").GetString());
        Assert.Equal((0, 0, 0), (await api.CountAsync("job.job_input", location), await api.CountAsync("job.job_claim", location), await api.CountAsync("job.job_skipped", location)));
    }

    [Fact]
    [Trait("Req", "BULK-03")]
    public async Task A_declared_body_over_the_limit_is_refused_before_it_is_read()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/jobs", UriKind.Relative)) { Content = new ByteArrayContent([]) };
        request.Content.Headers.ContentLength = 100_000_001;
        var response = await api.As("owner-large").SendAsync(request, Cancel);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("Upload at most 100 MB; split a larger file into several jobs.", (await response.JsonAsync()).GetProperty("detail").GetString());

        // An 835 is attached to a job, so its refusal says so.
        using var remittance = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/jobs/{Guid.Empty}/remittances", UriKind.Relative)) { Content = new ByteArrayContent([]) };
        remittance.Content.Headers.ContentLength = 100_000_001;
        var attached = await api.As("owner-large").SendAsync(remittance, Cancel);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, attached.StatusCode);
        Assert.Equal("Attach a file of at most 100 MB.", (await attached.JsonAsync()).GetProperty("detail").GetString());
    }

    [Fact]
    [Trait("Req", "BULK-05")]
    [Trait("Req", "BULK-08")]
    [Trait("Req", "RES-04")]
    public async Task Nothing_from_an_upload_reaches_the_logs()
    {
        var client = api.As("owner-logs");
        // A claim that prices, and one whose line has no amount, so the sentinel is stored, priced, unpriced and downloaded.
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTSENTINEL7"), .. Synthetic837.Line(1, TestWorld.Drug),
            Synthetic837.Claim("TESTSENTINEL8"), .. Synthetic837.Line(1, TestWorld.Unpriced, units: "1", modifiers: "NU", date: "20260501"),
        ];
        var location = (await UploadAsync(client, Synthetic837.File(body), "?priceAll=true")).Headers.Location!.ToString();
        await api.RunJobsAsync();
        var page = await (await client.Get(location + "/results")).JsonAsync();
        Assert.Equal(["priced", "unavailable"], page.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("status").GetString()).Order());
        foreach (var path in new[] { "/claims", "/summary", "/summary.csv", "/results.csv", "/results.json?trace=true", "/results.ndjson" })
        {
            Assert.Equal(HttpStatusCode.OK, (await client.Get(location + path)).StatusCode);
        }

        await UploadAsync(client, "TESTSENTINEL7\n");
        Assert.DoesNotContain(api.Logs, l => l.Contains("TESTSENTINEL", StringComparison.Ordinal) || l.Contains("TESTPATIENT", StringComparison.Ordinal) || l.Contains(Synthetic837.FakeNpi, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "EDI-14")]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    public async Task Units_for_a_range_of_dates_are_compared_with_the_limit_for_each_day()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForLinkedClaims);
        try
        {
            var client = api.As("owner-ranges");
            static string[] Cane(string units, string dates) =>
                ["LX*1", $"SV1*HC:{TestWorld.Cane}:NU*1000*UN*{units}***1", $"DTP*472*{(dates.Contains('-', StringComparison.Ordinal) ? "RD8" : "D8")}*{dates}"];
            // A limit of 3 a day (synthetic): 6 units for 3 days are 2 a day, 8 for 2 days are 4, and 2 a day with one more
            // unit on another claim are 3.
            var body = (IEnumerable<string>)
            [
                .. Synthetic837.Parties(), .. Synthetic837.Member(3, Synthetic837.Beneficiaries[0], "19400101"), Synthetic837.Claim("TESTCLAIM1"), .. Cane("6", "20260501-20260503"),
                Synthetic837.Claim("TESTCLAIM2"), .. Cane("1", "20260501"),
                .. Synthetic837.Member(4, Synthetic837.Beneficiaries[1], "19400101"), Synthetic837.Claim("TESTCLAIM3"), .. Cane("8", "20260501-20260502"),
            ];
            var location = (await UploadAsync(client, Synthetic837.File(body), "?priceAll=true")).Headers.Location!.ToString();
            await api.RunJobsAsync();
            var lines = (await (await client.Get(location + "/results.json?trace=true")).JsonAsync()).GetProperty("lines").EnumerateArray().ToList();
            Assert.NotEqual("0.00", Allowed(lines[0]));
            Assert.NotEqual("0.00", Allowed(lines[1]));
            Assert.Equal("0.00", Allowed(lines[2]));
            Assert.Equal(ReasonCodes.MueDaysDenied, lines[2].GetProperty("reason").GetProperty("reason").GetString());
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    [Fact]
    [Trait("Req", "EDI-14")]
    [Trait("Req", "BULK-05")]
    [Trait("Rule", "common.mue")]
    public async Task Units_on_claims_for_the_same_patient_and_supplier_are_summed_and_uncertain_matches_are_not_linked()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForLinkedClaims);
        try
        {
            var client = api.As("owner-linked");
            var (one, two, three) = (Synthetic837.Beneficiaries[0], Synthetic837.Beneficiaries[1], Synthetic837.Beneficiaries[2]);
            // Two units of the cane a claim, on one day, under a limit of 3 a day (synthetic).
            var cane = Synthetic837.Line(1, TestWorld.Cane, units: "2", charge: "1000", modifiers: "NU", date: "20260501").ToList();
            var body = (IEnumerable<string>)
            [
                // The same patient and supplier on two claims: 4 units that day.
                .. Synthetic837.Parties(), .. Synthetic837.Member(3, one, "19400101"), Synthetic837.Claim("TESTCLAIM1"), .. cane, Synthetic837.Claim("TESTCLAIM2"), .. cane,
                // Another patient: not linked.
                .. Synthetic837.Member(4, two, "19400101"), Synthetic837.Claim("TESTCLAIM3"), .. cane,
                // One identifier with two birth dates: uncertain, so neither claim is linked, and both say so.
                .. Synthetic837.Member(5, three, "19400101"), Synthetic837.Claim("TESTCLAIM4"), .. cane,
                .. Synthetic837.Member(6, three, "19410101"), Synthetic837.Claim("TESTCLAIM5"), .. cane,
            ];
            var location = (await UploadAsync(client, Synthetic837.File(body), "?priceAll=true")).Headers.Location!.ToString();
            await api.RunJobsAsync();
            var lines = (await (await client.Get(location + "/results.json?trace=true")).JsonAsync()).GetProperty("lines").EnumerateArray().ToList();
            var mue = lines.ToDictionary(
                l => l.GetProperty("claim").GetInt32(),
                l => l.GetProperty("requested").GetProperty("estimates")[0].GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("check").GetString() == "common.mue"));
            string Finding(int claim) => mue[claim].GetProperty("findings")[0].GetProperty("reason").GetString()!;
            string[] Reasons(int claim) => [.. mue[claim].GetProperty("reasons").EnumerateArray().Select(r => r.GetProperty("reason").GetString()!)];

            // The earlier claim is priced; the later one's units are denied, and its check names the claim it counted.
            Assert.Equal(ReasonCodes.NoEditMatched, Finding(1));
            Assert.Equal(ReasonCodes.MueDayDeniedWithClaims, Finding(2));
            Assert.Contains("claim 1 line 1", mue[2].GetProperty("findings")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
            Assert.Equal("0.00", Allowed(lines, 2));
            Assert.NotEqual("0.00", Allowed(lines, 1));

            // Different patients, and an uncertain match: nothing summed, the uncertain claims reported.
            Assert.All([3, 4, 5], claim => Assert.Equal(ReasonCodes.NoEditMatched, Finding(claim)));
            Assert.Equal([ReasonCodes.RequiresClaimHistory], Reasons(3));
            Assert.All([4, 5], claim => Assert.Equal([ReasonCodes.RequiresClaimHistory, ReasonCodes.ClaimsNotLinked], Reasons(claim)));

            // The identifiers are never stored or logged: only the numbers that link the claims.
            var stored = await api.StoredAsync(location);
            Assert.All(new[] { one, two, three, Synthetic837.FakeNpi, "19400101", "19410101" }, value =>
            {
                Assert.DoesNotContain(value, stored, StringComparison.Ordinal);
                Assert.DoesNotContain(api.Logs, l => l.Contains(value, StringComparison.Ordinal));
            });
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }

        static string Allowed(List<JsonElement> lines, int claim) =>
            lines.Single(l => l.GetProperty("claim").GetInt32() == claim).GetProperty("requested").GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString()!;
    }

    [Fact]
    [Trait("Req", "CPT-10")]
    public async Task A_Level_I_line_priced_while_exports_were_on_is_withheld_once_they_are_off()
    {
        var client = api.As("owner-exports-off");
        var location = (await UploadAsync(client, DrugCsv, "?priceAll=true")).Headers.Location!.ToString();
        await api.RunJobsAsync();

        // Stands for a line priced while an Admin served CPT content in exports, which is now off: the stored result
        // keeps its estimate and trace. A CPT-shaped code, built here so no file holds one; synthetic.
        var levelOne = string.Concat("9", "9", "9", "9", "9");
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync(
                """
                UPDATE job.job_result SET result = jsonb_set(result, '{input,code}', to_jsonb(@levelOne::text)) WHERE job_id = @job;
                DELETE FROM job.job_tally WHERE job_id = @job;
                """,
                new { levelOne, job = Guid.Parse(location.Split('/')[^1]) });
        }

        var line = Assert.Single((await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray());
        Assert.Equal("unavailable", line.GetProperty("status").GetString());
        Assert.Equal(ReasonCodes.CptContentDisabled, line.GetProperty("reason").GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, line.GetProperty("requested").ValueKind);
        Assert.Empty((await (await client.Get(location + "/summary")).JsonAsync()).GetProperty("totals").EnumerateArray());

        foreach (var file in new[] { "results.csv", "results.json?trace=true", "results.ndjson?trace=true" })
        {
            var text = await (await client.Get($"{location}/{file}")).Content.ReadAsStringAsync(Cancel);
            Assert.Contains(ReasonCodes.CptContentDisabled, text, StringComparison.Ordinal);
            Assert.DoesNotContain("30.00", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"steps\"", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Req", "CPT-06")]
    public async Task Removing_CPT_content_deletes_jobs_with_a_Level_I_line()
    {
        var client = api.As("owner-level-one");

        // A CPT-shaped code, built here so no file holds one; synthetic, it names no real service.
        var levelOne = string.Concat("9", "9", "9", "9", "9");
        var location = (await UploadAsync(client, $"code,date\n{levelOne},2026-08-01\n")).Headers.Location!.ToString();
        var kept = (await UploadAsync(client, DrugCsv)).Headers.Location!.ToString();

        // An 835 keeps the code Medicare adjudicated and, when it changed them, the code and modifiers submitted: a job
        // whose remittance holds a Level I one goes too. A HIPPS code (qualifier HP) can start with a digit and stays.
        var changed = (await UploadAsync(client, DrugCsv)).Headers.Location!.ToString();
        var modified = (await UploadAsync(client, DrugCsv)).Headers.Location!.ToString();
        var hipps = (await UploadAsync(client, DrugCsv)).Headers.Location!.ToString();
        var paid = new RemittanceLine { Number = 1, Qualifier = "HC", Code = TestWorld.Drug, Charge = 45m, Payment = 30m };
        await AttachAsync(changed, paid with { OriginalQualifier = "HC", OriginalCode = levelOne });
        await AttachAsync(modified, paid with { OriginalQualifier = "HC", OriginalCode = TestWorld.Drug, OriginalModifiers = [string.Concat("9", "9")] });
        await AttachAsync(hipps, paid with { Qualifier = "HP", Code = string.Concat("1", "A", "A", "A", "1") });

        var removed = await api.As("admin-removal", Roles.Admin).Post("/api/v1/admin/cpt/removal", new { confirmation = "remove all CPT content" });
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.Get(location)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.Get(kept)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.Get(changed)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.Get(modified)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.Get(hipps)).StatusCode);
        await api.CleanUpAsync();
        Assert.Equal(0, await api.CountAsync("job.job_input", location) + await api.CountAsync("job.remittance_claim", changed));

        async Task AttachAsync(string job, RemittanceLine line)
        {
            var id = Guid.Parse(job[(job.LastIndexOf('/') + 1)..]);
            await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
            await connection.ExecuteAsync("INSERT INTO job.remittance_file (job_id, file, attached_at, payments, claims_read, claims_skipped) VALUES (@id, 1, now(), '[]', 1, 0)", new { id });
            await ReconciliationStore.AddClaimsAsync(connection, id, 1, [new RemittanceClaim(1, "1", "TESTCLAIM1", "1", 45m, 30m, null, [], [], [line])], Http.Cancel);
        }
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "BULK-11")]
    public async Task A_total_is_not_complete_while_a_line_whose_payment_system_is_unknown_has_no_amount_counted_once_apart()
    {
        var client = api.As("owner-subtotal");
        // The drug line prices; the cane without a ZIP code is held, so its payment system is never reached.
        var csv = $"claim,code,modifier,units,date\nTESTCLAIM1,{TestWorld.Drug},,3,2026-08-01\nTESTCLAIM2,{TestWorld.Cane},NU,1,2026-05-01\n";
        var location = (await UploadAsync(client, csv, "?priceAll=true")).Headers.Location!.ToString();
        await api.RunJobsAsync();
        // The held line is counted once, apart, not in the drug total's lines; the total still is not complete.
        var summary = await (await client.Get(location + "/summary")).JsonAsync();
        var total = Assert.Single(summary.GetProperty("totals").EnumerateArray());
        Assert.Equal("30.00", total.GetProperty("allowed").GetString());
        Assert.Equal((1, 0), (total.GetProperty("included").GetInt32(), total.GetProperty("excluded").GetInt32()));
        Assert.False(total.GetProperty("complete").GetBoolean());
        Assert.Equal(1, summary.GetProperty("linesWithoutEstimate").GetInt32());
        var summaryCsv = await (await client.Get(location + "/summary.csv")).Content.ReadAsStringAsync(Cancel);
        Assert.Contains("Lines without an estimate,left out of every total,lines,1,,,", summaryCsv, StringComparison.Ordinal);
        Assert.EndsWith(",dollars,30.00,1,0,no", Assert.Single(summaryCsv.Split("\r\n"), r => r.StartsWith("Allowed total,", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    // SV103 is MJ on a line with an anesthesia modifier and UN on any other (S1 Table 35). Anesthesia is priced from its
    // minutes: 5 base units + 30 / 15 = 7 units x $20.00 = $140.00 (synthetic). A line that does not count minutes is
    // never priced as if it did, nor minutes as a drug's units, until review changes the code to one its count fits.
    [Fact]
    [Trait("Req", "EDI-12")]
    [Trait("Rule", "anesthesia.time-units")]
    public async Task Anesthesia_minutes_are_priced_and_a_count_the_code_is_not_paid_by_is_not()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForAnesthesia);
        try
        {
            var client = api.As("owner-anesthesia");
            var body = (IEnumerable<string>)
            [
                .. Synthetic837.Parties(billingZip: TestWorld.Zip), Synthetic837.Claim("TESTCLAIM1"),
                .. Synthetic837.Line(1, TestWorld.Timed, units: "30", charge: "900", modifiers: "AA", unitBasis: "MJ"),
                .. Synthetic837.Line(2, TestWorld.Timed, units: "2", charge: "900", modifiers: "AA"),
                .. Synthetic837.Line(3, TestWorld.Drug, units: "30", charge: "900", unitBasis: "MJ"),
            ];
            var location = (await UploadAsync(client, Synthetic837.File(body))).Headers.Location!.ToString();
            async Task<List<JsonElement>> LinesAsync() =>
                [.. Assert.Single((await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines").EnumerateArray()];
            var lines = await LinesAsync();
            Assert.Equal(JsonValueKind.Null, lines[0].GetProperty("flag").ValueKind);
            Assert.Equal("30", lines[0].GetProperty("fields").GetProperty("units").GetString());
            Assert.Equal("The line does not count minutes, and Medicare pays anesthesia by the minute.", lines[1].GetProperty("restriction").GetProperty("text").GetString());
            Assert.Equal("The line counts minutes, and Medicare pays only anesthesia by the minute.", lines[2].GetProperty("restriction").GetProperty("text").GetString());

            // Review finds the third line's code was wrong: its minutes then fit.
            var edit = new { claims = new[] { new { claim = 1, lines = new[] { new { line = 3, fields = new { code = TestWorld.Timed, modifiers = new[] { "AA" }, units = "30", charge = "900", dateOfService = "2026-08-01", zip = TestWorld.Zip } } } } } };
            Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), edit, ApiFactory.Json, Cancel)).StatusCode);
            Assert.Equal(JsonValueKind.Null, (await LinesAsync())[2].GetProperty("restriction").ValueKind);

            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            var results = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("line").GetInt32());
            string? Fee(int line) => results[line].GetProperty("requested").GetProperty("estimates")[0].GetProperty("amounts").GetProperty("feeSchedule").GetProperty("value").GetString();
            Assert.Equal(("140.00", "140.00"), (Fee(1), Fee(3)));
            Assert.Equal(("unavailable", ReasonCodes.InputInvalid), (results[2].GetProperty("status").GetString(), results[2].GetProperty("reason").GetProperty("reason").GetString()));
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // JW and JZ FAQ, answers 15 and 16: a discarded amount (JW) needs a line for the amount given on its claim. One held
    // out of pricing, here for counting minutes, is still on the claim, so the discarded amount is priced: 3 units at the
    // synthetic $10.00 limit; alone on its claim, it is not.
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Rule", "part-b-drugs.modifiers")]
    public async Task A_discarded_drug_amount_counts_the_line_given_even_when_that_line_is_held()
    {
        var client = api.As("owner-discarded");
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"),
            .. Synthetic837.Line(1, TestWorld.Drug, unitBasis: "MJ"), .. Synthetic837.Line(2, TestWorld.Drug, modifiers: "JW"),
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug, modifiers: "JW"),
        ];
        var location = (await UploadAsync(client, Synthetic837.File(body), "?priceAll=true")).Headers.Location!.ToString();
        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();
        var lines = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray()
            .ToDictionary(l => (l.GetProperty("claim").GetInt32(), l.GetProperty("line").GetInt32()));
        Assert.Equal("unavailable", lines[(1, 1)].GetProperty("status").GetString());
        Assert.Equal("30.00", lines[(1, 2)].GetProperty("requested").GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
        Assert.Equal(("unavailable", ReasonCodes.DiscardedDrugUnpaired), (lines[(2, 1)].GetProperty("status").GetString(), lines[(2, 1)].GetProperty("reason").GetProperty("reason").GetString()));
    }

    // ENG-09, WS-01: a visit without a ZIP code is priced at the national amount, every GPCI 1, $60.00; with one, at its
    // locality's, here also $60.00 (synthetic). The two are never added into one total, as a single request's are not.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "BULK-11")]
    public async Task A_jobs_totals_keep_national_and_local_amounts_apart()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForZipAreas);
        try
        {
            var client = api.As("owner-places");
            // A ZIP code no locality lists leaves its line without an amount or a payment system: it is counted once, apart, and no total is complete.
            var unknown = 41.ToString("D5", System.Globalization.CultureInfo.InvariantCulture);
            var visits = $"claim,code,units,date,zip\nTESTCLAIM2,{TestWorld.Visit},1,2026-08-01,\nTESTCLAIM3,{TestWorld.Visit},1,2026-08-01,\nTESTCLAIM4,{TestWorld.Visit},1,2026-08-01,{unknown}\n";
            async Task<List<(string?, string?, int, int)>> TotalsAsync(string csv)
            {
                var job = (await UploadAsync(client, csv, "?priceAll=true")).Headers.Location!.ToString();
                await api.RunJobsAsync();
                var summary = await (await client.Get(job + "/summary")).JsonAsync();
                Assert.Equal(1, summary.GetProperty("linesWithoutEstimate").GetInt32());
                Assert.All(summary.GetProperty("totals").EnumerateArray(), t => Assert.False(t.GetProperty("complete").GetBoolean()));
                return [.. summary.GetProperty("totals").EnumerateArray()
                    .Where(t => t.GetProperty("paymentSystem").GetString() == "physician-fee-schedule")
                    .Select(t => (t.GetProperty("geography").GetString(), t.GetProperty("allowed").GetString(), t.GetProperty("included").GetInt32(), t.GetProperty("excluded").GetInt32()))];
            }

            Assert.Equal([("local", "60.00", 1, 0), ("national", "120.00", 2, 0)], await TotalsAsync(visits + $"TESTCLAIM1,{TestWorld.Visit},1,2026-08-01,{TestWorld.Zip}\n"));

            // Only national amounts priced: one total, not complete.
            Assert.Equal([(null, "120.00", 2, 0)], await TotalsAsync(visits));

            var csv = $"claim,code,units,date,zip\nTESTCLAIM1,{TestWorld.Visit},1,2026-08-01,{TestWorld.Zip}\nTESTCLAIM2,{TestWorld.Visit},1,2026-08-01,\n";
            var location = (await UploadAsync(client, csv, "?priceAll=true")).Headers.Location!.ToString();
            await api.RunJobsAsync();
            var csvSummary = await (await client.Get(location + "/summary.csv")).Content.ReadAsStringAsync(Cancel);
            Assert.Contains("physician-fee-schedule, national amounts, requested date", csvSummary, StringComparison.Ordinal);
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "MOD-03")]
    public async Task An_837P_line_with_a_modifier_not_in_the_code_set_waits_for_review_and_the_rest_of_the_claim_is_priced()
    {
        var client = api.As("owner-modifier");
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug, modifiers: "KX"), .. Synthetic837.Line(2, TestWorld.Drug),
        ];
        var location = (await UploadAsync(client, Synthetic837.File(body))).Headers.Location!.ToString();
        Assert.Equal("review", (await (await client.Get(location)).JsonAsync()).GetProperty("state").GetString());
        var lines = Assert.Single((await (await client.Get(location + "/claims?flagged=true")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal("modifier_unknown", lines[0].GetProperty("flag").GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, lines[1].GetProperty("flag").ValueKind);

        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();
        var results = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().OrderBy(l => l.GetProperty("line").GetInt32()).ToList();
        Assert.Equal("unavailable", results[0].GetProperty("status").GetString());
        Assert.Empty(results[0].GetProperty("requested").GetProperty("estimates").EnumerateArray());
        Assert.Equal("priced", results[1].GetProperty("status").GetString());
        Assert.Equal("30.00", results[1].GetProperty("requested").GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
    }

    // The synthetic visit at the hospital CMS's provider file names for the billing NPI: $100.00 (TestWorld).
    [Fact]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "PS-06")]
    public async Task An_837I_outpatient_claim_is_priced_at_the_hospital_its_billing_NPI_names()
    {
        var client = api.As("owner-837i");
        var upload = await UploadAsync(client, Synthetic837.File(Synthetic837.OneVisitClaim(), version: Synthetic837.Institutional), "?priceAll=true");
        var job = await upload.JsonAsync();
        Assert.Equal("837i", job.GetProperty("format").GetString());

        // The CCN found for the NPI is the user's to confirm, so the job waits in review all the same (EDI-02).
        Assert.Equal("review", job.GetProperty("state").GetString());
        var line1 = Assert.Single(Assert.Single((await (await client.Get(upload.Headers.Location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines").EnumerateArray());
        Assert.Equal(TestWorld.GeneralCcn, line1.GetProperty("fields").GetProperty("ccn").GetString());
        await client.PatchAsJsonAsync(upload.Headers.Location, new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();
        var line = Assert.Single((await (await client.Get(upload.Headers.Location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray());
        Assert.Equal("priced", line.GetProperty("status").GetString());
        var estimate = line.GetProperty("requested").GetProperty("estimates")[0];
        Assert.Equal("opps", estimate.GetProperty("paymentSystem").GetString());
        Assert.Equal("100.00", estimate.GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
        var input = line.GetProperty("input");
        Assert.Equal([TestWorld.GeneralCcn, "outpatientHospital"], new[] { input.GetProperty("ccn").GetString(), input.GetProperty("setting").GetString() });

        // The NPI found the CCN and is kept nowhere (ADR 0039).
        var kept = await (await client.Get(upload.Headers.Location + "/results.json?trace=true")).Content.ReadAsStringAsync(Cancel)
            + await (await client.Get(upload.Headers.Location + "/claims")).Content.ReadAsStringAsync(Cancel);
        Assert.DoesNotContain(Synthetic837.FakeNpi, kept, StringComparison.Ordinal);
        Assert.DoesNotContain(api.Logs, l => l.Contains(Synthetic837.FakeNpi, StringComparison.Ordinal));
    }

    // EDI-07, MOD-03: the line with a modifier the code set does not list waits for review; the other visit, which the
    // OPPS packages across the claim, has no estimate; the drug, which no claim-level rule links, is priced: 3 x $10.00.
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "MOD-03")]
    [Trait("Req", "EDI-02")]
    public async Task An_837I_line_with_a_modifier_not_in_the_code_set_waits_for_review_and_nothing_depending_on_it_is_priced()
    {
        var client = api.As("owner-837i-modifier");
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1"),
            .. Synthetic837.OutpatientLine(1, TestWorld.Visit, modifiers: "KX"), .. Synthetic837.OutpatientLine(2, TestWorld.Visit),
            .. Synthetic837.OutpatientLine(3, TestWorld.Drug, units: "3", revenue: "0636"),
        ];
        var location = (await UploadAsync(client, Synthetic837.File(body, version: Synthetic837.Institutional))).Headers.Location!.ToString();
        var lines = Assert.Single((await (await client.Get(location + "/claims?flagged=true")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal("modifier_unknown", lines[0].GetProperty("flag").GetProperty("reason").GetString());
        Assert.Equal(["KX"], lines[0].GetProperty("fields").GetProperty("modifiers").EnumerateArray().Select(m => m.GetString()));

        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();
        var results = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().OrderBy(l => l.GetProperty("line").GetInt32()).ToList();
        Assert.Equal("unavailable", results[0].GetProperty("status").GetString());
        var visit = results[1].GetProperty("requested").GetProperty("estimates")[0];
        Assert.Equal(JsonValueKind.Null, visit.GetProperty("amounts").GetProperty("allowed").GetProperty("value").ValueKind);
        Assert.Contains("linked_line_unavailable", visit.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("It depends on line 1, which is unavailable.", visit.GetRawText(), StringComparison.Ordinal);
        Assert.Equal("30.00", results[2].GetProperty("requested").GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
    }

    // ENG-10, EDI-14: an 837I file's claims are tested against CMS's tables for hospitals, within a claim for code pairs and
    // with the same patient's earlier claims for a day's units. The rates and edits are made up: the visit is $100.00, the
    // drug $50.00 a unit with a limit of 3 units a day.
    [Fact]
    [Trait("Req", "ENG-10")]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "EDI-14")]
    [Trait("Rule", "common.mue")]
    [Trait("Rule", "common.ptp-edits")]
    public async Task An_837I_files_lines_are_denied_by_the_hospital_edits_within_a_claim_and_by_a_days_units_across_claims()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForHospitalEdits);
        try
        {
            var client = api.As("owner-837i-edits");
            string[] drug(int line, string date = "20260801") => [.. Synthetic837.OutpatientLine(line, TestWorld.OutpatientDrug, units: "2", revenue: "0636", date: date)];
            var body = (IEnumerable<string>)
            [
                // The visit is denied beside the drug; then a second claim takes the same patient's day to 4 units.
                .. Synthetic837.Parties(), .. Synthetic837.Member(3, Synthetic837.Beneficiaries[0], "19400101"),
                Synthetic837.InstitutionalClaim("TESTCLAIM1"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit), .. drug(2),
                Synthetic837.InstitutionalClaim("TESTCLAIM2"), .. drug(1),
                // The same patient on another day, where a modifier marks the visit as separate; and another patient.
                Synthetic837.InstitutionalClaim("TESTCLAIM3"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit, modifiers: "XU", date: "20260802"), .. drug(2, "20260802"),
                .. Synthetic837.Member(4, Synthetic837.Beneficiaries[1], "19400101"), Synthetic837.InstitutionalClaim("TESTCLAIM4"), .. drug(1),
            ];
            var location = (await UploadAsync(client, Synthetic837.File(body, version: Synthetic837.Institutional), "?priceAll=true")).Headers.Location!.ToString();
            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            var lines = (await (await client.Get(location + "/results.json?trace=true")).JsonAsync()).GetProperty("lines").EnumerateArray()
                .ToDictionary(l => (l.GetProperty("claim").GetInt32(), l.GetProperty("line").GetInt32()), l => l.GetProperty("requested").GetProperty("estimates")[0]);
            string? Paid(int claim, int line) => lines[(claim, line)].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString();
            JsonElement Found(int claim, int line, string rule) =>
                lines[(claim, line)].GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("check").GetString() == rule).GetProperty("findings")[0];

            Assert.All(lines.Values, e => Assert.Equal("opps", e.GetProperty("paymentSystem").GetString()));
            Assert.Equal(("0.00", "100.00"), (Paid(1, 1), Paid(1, 2)));
            Assert.Equal(ReasonCodes.PtpDeniedWithoutModifier, Found(1, 1, "common.ptp-edits").GetProperty("reason").GetString());
            Assert.Equal("0.00", Paid(2, 1));
            Assert.Equal(ReasonCodes.MueDayDeniedWithClaims, Found(2, 1, "common.mue").GetProperty("reason").GetString());
            Assert.Contains("claim 1 line 2", Found(2, 1, "common.mue").GetProperty("text").GetString(), StringComparison.Ordinal);
            Assert.Equal(("100.00", "100.00"), (Paid(3, 1), Paid(3, 2)));
            Assert.Equal("100.00", Paid(4, 1));
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // EDI-07: a line held out of pricing, here a Level I code while CPT content is off, could be a comprehensive or
    // inpatient-only service, so the claim's hospital estimates that depend on it are withheld. The drug, which addendum B
    // does not list in this test world, is the drug fee schedule's, as when the claim is priced whole: 3 x $10.00, on
    // this claim and on the hospital's other claim.
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "EDI-02")]
    public async Task An_837I_line_held_out_of_pricing_withholds_the_claims_outpatient_estimates()
    {
        var client = api.As("owner-837i-held");
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1"),
            .. Synthetic837.OutpatientLine(1, new string('9', 5)), .. Synthetic837.OutpatientLine(2, TestWorld.Visit),
            .. Synthetic837.OutpatientLine(3, TestWorld.Drug, units: "3", revenue: "0636"),
            Synthetic837.InstitutionalClaim("TESTCLAIM2"), .. Synthetic837.OutpatientLine(1, TestWorld.Drug, units: "3", revenue: "0636"),
        ];
        var location = (await UploadAsync(client, Synthetic837.File(body, version: Synthetic837.Institutional), "?priceAll=true")).Headers.Location!.ToString();
        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();
        var results = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray()
            .OrderBy(l => l.GetProperty("claim").GetInt32()).ThenBy(l => l.GetProperty("line").GetInt32()).ToList();
        Assert.Equal(["unavailable", "unavailable", "priced", "priced"], results.Select(l => l.GetProperty("status").GetString()));
        Assert.Contains("linked_line_unavailable", results[1].GetRawText(), StringComparison.Ordinal);
        Assert.Equal("30.00", results[2].GetProperty("requested").GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
        Assert.Equal("30.00", results[3].GetProperty("requested").GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
    }

    // EDI-07, chapter 4, 180.7: a held line could be the comprehensive service that lets the services on an inpatient-only
    // procedure's date be paid, so a separately paid drug on that date is withheld though the held line is on another
    // date; the same drug on a third date, which neither could change, is priced: $50.00 at a wage index of 1 (synthetic).
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "PS-08")]
    public async Task An_837I_line_held_out_of_pricing_withholds_what_an_inpatient_only_procedure_on_another_date_decides()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForInpatientOnly);
        try
        {
            var client = api.As("owner-837i-inpatient-only");
            var body = (IEnumerable<string>)
            [
                .. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1"),
                .. Synthetic837.OutpatientLine(1, new string('9', 5), date: "20260802"), .. Synthetic837.OutpatientLine(2, TestWorld.InpatientOnly),
                .. Synthetic837.OutpatientLine(3, TestWorld.OutpatientDrug, revenue: "0636"),
                .. Synthetic837.OutpatientLine(4, TestWorld.OutpatientDrug, revenue: "0636", date: "20260803"),
            ];
            var location = (await UploadAsync(client, Synthetic837.File(body, version: Synthetic837.Institutional))).Headers.Location!.ToString();
            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            var results = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().OrderBy(l => l.GetProperty("line").GetInt32()).ToList();
            Assert.Equal("unavailable", results[2].GetProperty("status").GetString());
            Assert.Contains("linked_line_unavailable", results[2].GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain("medicare_does_not_pay", results[2].GetRawText(), StringComparison.Ordinal);
            Assert.Equal("50.00", results[3].GetProperty("requested").GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // EDI-07: a line held out of an 837I claim withholds the hospital's estimates of the lines it could change, never
    // the practitioner's, which the hospital's claim does not decide; a line with no practitioner's estimate has none.
    [Fact]
    [Trait("Req", "EDI-07")]
    public async Task Withholding_a_hospital_line_keeps_the_practitioners_estimate()
    {
        var client = api.As("owner-837i-practitioner");
        var location = (await UploadAsync(client, Synthetic837.File(Synthetic837.OneVisitClaim(), version: Synthetic837.Institutional))).Headers.Location!.ToString();
        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();
        var line = Assert.Single((await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray());
        var requested = JsonSerializer.Deserialize<LineBodyResult>(line.GetProperty("requested").GetRawText(), ApiFactory.Json)!;
        var hospital = Assert.Single(requested.Estimates);
        var practitioner = hospital with { PaymentSystem = "physician-fee-schedule", Payee = ResultWriter.Clinician };
        var reason = ResultWriter.Reason(Reason.LinkedUnavailable(["2"]));

        var withheld = Bulk.Pricing.JobLines.WithholdHospital(requested with { Estimates = [hospital, practitioner] }, reason);
        Assert.Null(withheld.Unavailable);
        Assert.All(withheld.Estimates[0].Amounts.Values, a => Assert.Equal(("unavailable", null, reason), (a.Status, a.Value, a.Reason)));
        Assert.Equal("opps", withheld.Estimates[0].PaymentSystem);
        Assert.Same(practitioner, withheld.Estimates[1]);

        // The line's row and the job's totals show what the hospital is paid, whichever estimate comes first (PS-04).
        Assert.Equal("facility", hospital.Payee);
        Assert.Same(hospital, Bulk.Pricing.JobLines.Shown([practitioner, hospital]));

        var alone = Bulk.Pricing.JobLines.WithholdHospital(requested, reason);
        Assert.Equal(reason, alone.Unavailable);
        Assert.Empty(alone.Estimates);
    }

    // EDI-02: an 837I file of inpatient claims only is refused, and its job says it was an 837I file.
    [Fact]
    [Trait("Req", "EDI-02")]
    public async Task An_837I_file_of_inpatient_claims_is_refused_as_an_837I_file()
    {
        var client = api.As("owner-837i-inpatient");
        var body = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1", "11"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit)];
        var refused = await UploadAsync(client, Synthetic837.File(body, version: Synthetic837.Institutional));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("13x", (await refused.JsonAsync()).GetRawText(), StringComparison.Ordinal);
        var job = await (await client.Get(refused.Headers.Location!.ToString())).JsonAsync();
        Assert.Equal(("rejected", "837i"), (job.GetProperty("state").GetString(), job.GetProperty("format").GetString()));
    }

    // EDI-02: a billing NPI the Provider Specific File does not list gives no CCN, so the line waits for review; the
    // reviewer's CCN prices it, and an edit without one clears it again, like any other field.
    [Fact]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "PS-06")]
    public async Task An_837I_line_without_a_matched_ccn_waits_for_the_reviewers()
    {
        var client = api.As("owner-837i-ccn");
        var other = TestWorld.FailingNpi("987654321");
        var body = (IEnumerable<string>)[.. Synthetic837.OneVisitClaim().Select(s => s.Replace(Synthetic837.FakeNpi, other, StringComparison.Ordinal)), .. Synthetic837.OutpatientLine(2, TestWorld.Drug, revenue: "0636")];
        var location = (await UploadAsync(client, Synthetic837.File(body, version: Synthetic837.Institutional))).Headers.Location!.ToString();
        var line = Assert.Single(Assert.Single((await (await client.Get(location + "/claims?flagged=true")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines").EnumerateArray(), l => l.GetProperty("line").GetInt32() == 1);
        Assert.Equal("missing_input", line.GetProperty("flag").GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, line.GetProperty("fields").GetProperty("ccn").ValueKind);
        Assert.EndsWith("Without it the line gets no estimate: enter it when you review the claims.", line.GetProperty("flag").GetProperty("text").GetString(), StringComparison.Ordinal);

        object Edit(string? ccn, string? other) => new
        {
            claims = new[]
            {
                new
                {
                    claim = 1,
                    lines = new[]
                    {
                        new { line = 1, fields = new { code = TestWorld.Visit, units = "1", charge = "100", dateOfService = "2026-08-01", ccn } },
                        new { line = 2, fields = new { code = TestWorld.Drug, units = "1", charge = "100", dateOfService = "2026-08-01", ccn = other } },
                    },
                },
            },
        };

        // One hospital bills the claim: its lines take one CCN.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), Edit(TestWorld.GeneralCcn, null), ApiFactory.Json, Cancel)).StatusCode);

        var edited = await (await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), Edit(TestWorld.GeneralCcn, TestWorld.GeneralCcn), ApiFactory.Json, Cancel)).JsonAsync();
        Assert.Equal(0, edited.GetProperty("progress").GetProperty("claimsFlagged").GetInt32());
        var fields = Assert.Single(Assert.Single((await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines").EnumerateArray(), l => l.GetProperty("line").GetInt32() == 1).GetProperty("fields");
        Assert.Equal((TestWorld.GeneralCcn, "outpatientHospital"), (fields.GetProperty("ccn").GetString(), fields.GetProperty("setting").GetString()));

        // An edit of one line is checked against the CCN the claim's other lines keep.
        var oneLine = new { claims = new[] { new { claim = 1, lines = new[] { new { line = 1, fields = new { code = TestWorld.Visit, units = "1", charge = "100", dateOfService = "2026-08-01", ccn = "SYN002" } } } } } };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), oneLine, ApiFactory.Json, Cancel)).StatusCode);

        // So is one that waits while another edit changes the claim's lines: it is checked against what that one saved.
        oneLine = new { claims = new[] { new { claim = 1, lines = new[] { new { line = 1, fields = new { code = TestWorld.Visit, units = "1", charge = "100", dateOfService = "2026-08-01", ccn = TestWorld.GeneralCcn } } } } } };
        var job = new { job = Guid.Parse(location.Split('/')[^1]) };
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await using var held = await connection.BeginTransactionAsync(Cancel);
            await connection.ExecuteAsync("SELECT FROM job.job WHERE id = @job FOR UPDATE", job, held);
            await connection.ExecuteAsync("""UPDATE job.job_input SET fields = fields || '{"ccn":"SYN002"}' WHERE job_id = @job""", job, held);
            var waiting = client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), oneLine, ApiFactory.Json, Cancel);
            await using (var watcher = await api.Database.Source.OpenConnectionAsync(Cancel))
            {
                for (var waited = 0; await watcher.ExecuteScalarAsync<int>(
                    "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") == 0; waited++)
                {
                    Assert.True(waited < 600 && !waiting.IsCompleted, "The edit never waited for the other.");
                    await Task.Delay(50, Cancel);
                }
            }

            await held.CommitAsync(Cancel);
            Assert.Equal(HttpStatusCode.BadRequest, (await waiting).StatusCode);
        }

        var cleared = await (await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), Edit(null, null), ApiFactory.Json, Cancel)).JsonAsync();
        Assert.Equal(1, cleared.GetProperty("progress").GetProperty("claimsFlagged").GetInt32());

        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), Edit(TestWorld.GeneralCcn, TestWorld.GeneralCcn), ApiFactory.Json, Cancel);
        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();
        var result = Assert.Single((await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray(), l => l.GetProperty("line").GetInt32() == 1);
        Assert.Equal("100.00", result.GetProperty("requested").GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
    }

    // EDI-02, ADR 0041: an 837I line whose billing NPI gives no CCN waits for the reviewer's, even where the ZIP code it
    // takes for the physician fee schedule would place the hospital in an area.
    [Fact]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "PS-06")]
    [Trait("Req", "ENG-09")]
    public async Task An_837I_line_without_a_matched_ccn_is_never_priced_by_its_zip_codes_area()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForZipAreas);
        try
        {
            var client = api.As("owner-837i-zip-area");
            var other = TestWorld.FailingNpi("987654321");
            var body = Synthetic837.OneVisitClaim().Select(s => s.Replace(Synthetic837.FakeNpi, other, StringComparison.Ordinal));
            var location = (await UploadAsync(client, Synthetic837.File(body, version: Synthetic837.Institutional))).Headers.Location!.ToString();
            var line = Assert.Single(Assert.Single((await (await client.Get(location + "/claims?flagged=true")).JsonAsync()).GetProperty("claims").EnumerateArray()).GetProperty("lines").EnumerateArray());
            Assert.Equal(("missing_input", "ccn"), (line.GetProperty("flag").GetProperty("reason").GetString(), line.GetProperty("flag").GetProperty("input").GetString()));
            Assert.Equal(TestWorld.Zip, line.GetProperty("fields").GetProperty("zip").GetString());

            // Priced as it stands, the hospital's estimate is withheld with the flag; the practitioner's is kept.
            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            var result = Assert.Single((await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray());
            var estimates = result.GetProperty("requested").GetProperty("estimates").EnumerateArray().ToList();
            var allowed = Assert.Single(estimates, e => e.GetProperty("paymentSystem").GetString() == "opps").GetProperty("amounts").GetProperty("allowed");
            Assert.Equal(("unavailable", "missing_input"), (allowed.GetProperty("status").GetString(), allowed.GetProperty("reason").GetProperty("reason").GetString()));
            Assert.Contains(estimates, e => e.GetProperty("paymentSystem").GetString() == "physician-fee-schedule");

            // The row gives the reason its shown estimate has no allowed amount, so the reason counts find it.
            Assert.Equal("missing_input", result.GetProperty("reason").GetProperty("reason").GetString());

            // Its total has no amount, never $0.00 (ENG-09, BULK-11).
            var total = Assert.Single((await (await client.Get(location + "/summary")).JsonAsync()).GetProperty("totals").EnumerateArray());
            Assert.Equal(("opps", JsonValueKind.Null), (total.GetProperty("paymentSystem").GetString(), total.GetProperty("allowed").ValueKind));
            Assert.Equal((0, 1, false), (total.GetProperty("included").GetInt32(), total.GetProperty("excluded").GetInt32(), total.GetProperty("complete").GetBoolean()));
            var summary = await (await client.Get(location + "/summary.csv")).Content.ReadAsStringAsync(Cancel);
            Assert.EndsWith(",dollars,,0,1,no", Assert.Single(summary.Split("\r\n"), r => r.StartsWith("Allowed total,", StringComparison.Ordinal)), StringComparison.Ordinal);
            var kept = await (await client.Get(location + "/results.json?trace=true")).Content.ReadAsStringAsync(Cancel);
            Assert.DoesNotContain(ReasonCodes.CbsaFromZip, kept, StringComparison.Ordinal);
            Assert.DoesNotContain(ReasonCodes.AreaWageIndex, kept, StringComparison.Ordinal);
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // ADJ-07, EDI-07: a withheld hospital estimate draws none of the deductible, so a later line's share is worked out
    // without it. The visit's estimate by its ZIP code's area, about $106, would use up the $100 deductible where its
    // physician fee schedule estimate, $60, leaves $40; the drug's $50 could then not be split either way (synthetic).
    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "EDI-07")]
    public async Task An_837I_hospital_estimate_withheld_for_its_ccn_draws_none_of_the_deductible()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForZipAreas);
        try
        {
            var client = api.As("owner-837i-zip-deductible");
            var other = TestWorld.FailingNpi("987654322");
            var body = Synthetic837.OneVisitClaim().Concat(Synthetic837.OutpatientLine(2, TestWorld.OutpatientDrug, revenue: "0636"))
                .Select(s => s.Replace(Synthetic837.FakeNpi, other, StringComparison.Ordinal));
            var location = (await UploadAsync(client, Synthetic837.File(body, version: Synthetic837.Institutional))).Headers.Location!.ToString();
            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            var results = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().OrderBy(l => l.GetProperty("line").GetInt32()).ToList();
            var drug = Assert.Single(results[1].GetProperty("requested").GetProperty("estimates").EnumerateArray());
            Assert.Equal("50.00", drug.GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
            Assert.Equal("scenarios", drug.GetProperty("amounts").GetProperty("medicarePayment").GetProperty("status").GetString());
            Assert.DoesNotContain(ReasonCodes.DeductibleNotTheSame, results[1].GetRawText(), StringComparison.Ordinal);
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // EDI-01, ADJ-01: an 837P rendering provider's taxonomy is read as the provider type CMS's crosswalk lists for it on
    // the line's date, and kept through an edit. The visit's physician fee schedule amount is $60.00; a nurse
    // practitioner is paid 85 percent of it, $51.00 (data/rules/policy.json, Claims Processing Manual chapter 12). A
    // taxonomy listed for two types, or none, leaves the physician default (synthetic codes and amounts).
    [Fact]
    [Trait("Req", "EDI-01")]
    [Trait("Req", "ADJ-01")]
    public async Task An_837P_rendering_providers_taxonomy_prices_the_line_as_its_provider_type()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForZipAreas);
        try
        {
            var client = api.As("owner-837p-taxonomy");
            var body = (IEnumerable<string>)
            [
                .. Synthetic837.Parties(billingZip: TestWorld.Zip),
                Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Rendering(TestWorld.NurseTaxonomy),
                .. Synthetic837.Line(1, TestWorld.Visit, units: "1", charge: "100"),
                .. Synthetic837.Line(2, TestWorld.Visit, units: "1", charge: "100", date: "20260802"), .. Synthetic837.Rendering(TestWorld.PhysicianTaxonomy),
                Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Rendering(TestWorld.PsychologistTaxonomy), .. Synthetic837.Line(1, TestWorld.Visit, units: "1", charge: "100"),
                Synthetic837.Claim("TESTCLAIM3"), .. Synthetic837.Rendering(TestWorld.NurseTaxonomy, qualifier: "BI"), .. Synthetic837.Line(1, TestWorld.Visit, units: "1", charge: "100"),
            ];
            var location = (await UploadAsync(client, Synthetic837.File(body))).Headers.Location!.ToString();
            var claims = (await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray().ToList();
            string? TypeOf(int claim, int line) => claims.Single(c => c.GetProperty("claim").GetInt32() == claim).GetProperty("lines").EnumerateArray()
                .Single(l => l.GetProperty("line").GetInt32() == line).GetProperty("fields") is var f && f.TryGetProperty("providerType", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            Assert.Equal(["nursePractitioner", "physician", null, null], [TypeOf(1, 1), TypeOf(1, 2), TypeOf(2, 1), TypeOf(3, 1)]);

            // An edit that sends the lines back without it keeps the provider type the file gave.
            var edit = new
            {
                claims = new[]
                {
                    new
                    {
                        claim = 1,
                        lines = new[]
                        {
                            new { line = 1, fields = new { code = TestWorld.Visit, units = "1", charge = "100", dateOfService = "2026-08-01", zip = TestWorld.Zip } },
                            new { line = 2, fields = new { code = TestWorld.Visit, units = "1", charge = "100", dateOfService = "2026-08-02", zip = TestWorld.Zip } },
                        },
                    },
                },
            };
            Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), edit, ApiFactory.Json, Cancel)).StatusCode);
            claims = (await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray().ToList();
            Assert.Equal(["nursePractitioner", "physician"], [TypeOf(1, 1), TypeOf(1, 2)]);

            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            var allowed = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray()
                .OrderBy(l => l.GetProperty("claim").GetInt32()).ThenBy(l => l.GetProperty("line").GetInt32())
                .Select(l => l.GetProperty("requested").GetProperty("estimates").EnumerateArray().Single(e => e.GetProperty("paymentSystem").GetString() == "physician-fee-schedule" && e.GetProperty("setting").GetString() == "nonFacility")
                    .GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString())
                .ToList();
            Assert.Equal(["51.00", "60.00", "60.00", "60.00"], allowed);

            // The taxonomy itself is never kept.
            var kept = await (await client.Get(location + "/results.json?trace=true")).Content.ReadAsStringAsync(Cancel);
            Assert.DoesNotContain(TestWorld.NurseTaxonomy, kept, StringComparison.Ordinal);
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    [Fact]
    [Trait("Req", "CHG-02")]
    [Trait("Req", "CHG-03")]
    [Trait("Req", "EDI-03")]
    public async Task A_missing_or_zero_charge_never_stops_pricing_and_its_review_is_the_same_in_every_download()
    {
        var client = api.As("owner-charges");
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug, charge: ""),
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug, charge: "0"),
        ];
        var csv = $"claim,code,units,date,charge\nTESTCLAIM1,{TestWorld.Drug},3,2026-08-01,\nTESTCLAIM2,{TestWorld.Drug},3,2026-08-01,0\n";
        foreach (var file in new[] { Synthetic837.File(body), csv })
        {
            var location = (await UploadAsync(client, file, "?priceAll=true")).Headers.Location!.ToString();
            await api.RunJobsAsync();

            var lines = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().OrderBy(l => l.GetProperty("claim").GetInt32()).ToList();
            Assert.All(lines, l => Assert.Equal("priced", l.GetProperty("status").GetString()));
            var reviews = lines.Select(l => l.GetProperty("requested").GetProperty("estimates")[0].GetProperty("facts").GetProperty("chargeReview")).ToList();
            Assert.All(reviews, r => Assert.Equal("notCompared", r.GetProperty("status").GetString()));
            Assert.Equal(["no_charge", "charge_zero"], reviews.Select(r => r.GetProperty("reason").GetProperty("reason").GetString()));

            var text = await (await client.Get(location + "/results.csv")).Content.ReadAsStringAsync(Cancel);
            Assert.Contains(",notCompared,Not compared: no charge supplied.,", text, StringComparison.Ordinal);
            Assert.Contains(",notCompared,The charge is zero. Check it. The amounts do not use it.,", text, StringComparison.Ordinal);

            var summary = await (await client.Get(location + "/summary")).JsonAsync();
            var review = Assert.Single(summary.GetProperty("chargeReviews").EnumerateArray());
            Assert.Equal(("notCompared", 2), (review.GetProperty("status").GetString(), review.GetProperty("lines").GetInt32()));
        }
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "RES-04")]
    [Trait("Req", "BULK-11")]
    public async Task A_line_past_the_data_is_priced_as_of_a_reference_date_only_when_the_owner_asks()
    {
        var client = api.As("owner-provisional");
        // The test world's drug data ends September 30, 2026.
        var csv = $"claim,code,units,date,charge\nTESTCLAIM1,{TestWorld.Drug},3,2026-11-02,45\n";

        var plain = (await UploadAsync(client, csv, "?priceAll=true")).Headers.Location!.ToString();
        Assert.False((await (await client.Get(plain)).JsonAsync()).GetProperty("provisional").GetBoolean());
        await api.RunJobsAsync();
        var unpriced = Assert.Single((await (await client.Get(plain + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray());
        Assert.Equal("unavailable", unpriced.GetProperty("status").GetString());
        var reason = unpriced.GetProperty("reason");
        var text = await (await client.Get(plain + "/results.csv")).Content.ReadAsStringAsync(Cancel);
        Assert.Contains($",unavailable,{reason.GetProperty("reason").GetString()},", text, StringComparison.Ordinal);
        Assert.Contains(reason.GetProperty("text").GetString()!.Split(',')[0], text, StringComparison.Ordinal);
        var unpricedSummary = await (await client.Get(plain + "/summary")).JsonAsync();
        Assert.Empty(unpricedSummary.GetProperty("totals").EnumerateArray());

        // The summary counts lines by reason with the catalog's general text, not one line's details.
        var counted = Assert.Single(unpricedSummary.GetProperty("reasons").EnumerateArray());
        Assert.Equal(ReasonCatalog.All[reason.GetProperty("reason").GetString()!].Summary, counted.GetProperty("text").GetString());

        var asked = (await UploadAsync(client, csv, "?priceAll=true&provisional=true")).Headers.Location!.ToString();
        await api.RunJobsAsync();
        var line = Assert.Single((await (await client.Get(asked + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray());
        Assert.Equal("provisional", line.GetProperty("status").GetString());
        var basis = line.GetProperty("provisional").GetProperty("dateBasis");
        Assert.Equal("referenceDate", basis.GetProperty("kind").GetString());
        var day = basis.GetProperty("date").GetString()!;
        Assert.True(string.CompareOrdinal(day, "2026-10-01") < 0, $"Priced as of {day}, after the data.");

        var row = (await (await client.Get(asked + "/results.csv")).Content.ReadAsStringAsync(Cancel)).Split("\r\n")[1];
        Assert.Contains($",provisional,", row, StringComparison.Ordinal);
        Assert.Contains($",{day},30.00,", row, StringComparison.Ordinal);
        var total = Assert.Single((await (await client.Get(asked + "/summary")).JsonAsync()).GetProperty("totals").EnumerateArray());
        Assert.Equal(("referenceDate", day), (total.GetProperty("dateBasis").GetString(), total.GetProperty("referenceDate").GetString()));
        Assert.Contains($"as of {day}", await (await client.Get(asked + "/summary.csv")).Content.ReadAsStringAsync(Cancel), StringComparison.Ordinal);
    }

    // A line's status is what it came to, whatever else its claim holds: asked for, earlier rates price every line of a
    // claim, and a line with no amount at all is not priced beside one that has one (RES-04).
    [Fact]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "RES-04")]
    [Trait("Req", "BULK-11")]
    public async Task A_line_is_called_the_same_alone_and_beside_other_lines()
    {
        var client = api.As("owner-claims-of-two");
        // The test world's rates end in 2026, the drug's on September 30.
        var late = $"claim,code,modifier,units,date,zip,charge\n1,{TestWorld.Drug},,3,2026-11-02,,45\n2,{TestWorld.Drug},,3,2026-11-02,,45\n2,{TestWorld.Drug},,1,2026-11-02,,45\n";
        var asked = (await UploadAsync(client, late, "?priceAll=true&provisional=true")).Headers.Location!.ToString();
        var rented = $"claim,code,modifier,units,date,zip,charge\n1,{TestWorld.Cane},RR,1,2026-05-01,{TestWorld.Zip},45\n2,{TestWorld.Cane},NU,1,2026-05-01,{TestWorld.Zip},45\n2,{TestWorld.Cane},RR,1,2026-05-01,{TestWorld.Zip},45\n";
        var mixed = (await UploadAsync(client, rented, "?priceAll=true")).Headers.Location!.ToString();
        await api.RunJobsAsync();

        var csv = (await (await client.Get(asked + "/results.csv")).Content.ReadAsStringAsync(Cancel)).Split("\r\n");
        Assert.Equal(3, csv.Count(r => r.Contains(",provisional,", StringComparison.Ordinal)));
        Assert.Equal(2, csv.Count(r => r.Contains(",30.00,", StringComparison.Ordinal)));
        Assert.Single(csv, r => r.Contains(",10.00,", StringComparison.Ordinal));
        var total = Assert.Single((await (await client.Get(asked + "/summary")).JsonAsync()).GetProperty("totals").EnumerateArray());
        Assert.Equal(("referenceDate", 70m, 3, 0), (total.GetProperty("dateBasis").GetString(), total.GetProperty("allowed").GetMoney(), total.GetProperty("included").GetInt32(), total.GetProperty("excluded").GetInt32()));

        var lines = (await (await client.Get(mixed + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(["unavailable", "priced", "unavailable"], lines.Select(l => l.GetProperty("status").GetString()));
        Assert.Equal(lines[0].GetProperty("reason").GetProperty("reason").GetString(), lines[2].GetProperty("reason").GetProperty("reason").GetString());
        var summary = await (await client.Get(mixed + "/summary")).JsonAsync();
        Assert.Equal((1, 0), (Assert.Single(summary.GetProperty("totals").EnumerateArray()).GetProperty("included").GetInt32(), summary.GetProperty("totals")[0].GetProperty("excluded").GetInt32()));
    }

    // Asked for, earlier rates that a line does not get are explained, as on the worksheet: a line for the discarded amount
    // of a drug is not priced without the amount given, whatever the rates.
    [Theory]
    [InlineData(false, "no_data_for_date")]
    [InlineData(true, "discarded_drug_unpaired")]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "RES-04")]
    public async Task A_line_earlier_rates_leave_out_says_why(bool earlier, string reason)
    {
        var client = api.As("owner-left-out");
        var late = $"claim,code,modifier,units,date,zip,charge\n1,{TestWorld.Drug},JW,3,2026-11-02,,45\n2,{TestWorld.Drug},,3,2026-11-02,,45\n";
        var asked = (await UploadAsync(client, late, $"?priceAll=true&provisional={(earlier ? "true" : "false")}")).Headers.Location!.ToString();
        await api.RunJobsAsync();
        var lines = (await (await client.Get(asked + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(["unavailable", earlier ? "provisional" : "unavailable"], lines.Select(l => l.GetProperty("status").GetString()));
        Assert.Equal([reason, "no_data_for_date"], lines.Select(l => l.GetProperty("reason").GetProperty("reason").GetString()));
        var summary = await (await client.Get(asked + "/summary")).JsonAsync();
        Assert.Contains(summary.GetProperty("reasons").EnumerateArray(), r => r.GetProperty("reason").GetString() == reason);
    }

    [Fact]
    [Trait("Req", "API-03")]
    public async Task A_retry_after_the_response_is_lost_gets_the_job_the_first_upload_made()
    {
        // The first response never reaches the client, as when the connection drops after the job is made.
        var lost = api.CreateDefaultClient(new LostResponse());
        lost.DefaultRequestHeaders.Add(DevelopmentSignIn.IdentityHeader, "owner-lost");
        lost.DefaultRequestHeaders.Add(DevelopmentSignIn.RolesHeader, Roles.User);
        using (var first = KeyedUpload(new ByteArrayContent(Encoding.UTF8.GetBytes(DrugCsv))))
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => lost.SendAsync(first, Cancel));
        }

        var retry = await UploadAsync(api.As("owner-lost"), DrugCsv, key: "together-1");
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var only = Assert.Single((await (await api.As("owner-lost").Get("/api/v1/jobs")).JsonAsync()).GetProperty("jobs").EnumerateArray());
        Assert.Equal($"/api/v1/jobs/{only.GetProperty("id").GetString()}", retry.Headers.Location!.ToString());
    }

    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "DSN-09")]
    public async Task A_review_edit_with_a_value_pricing_would_refuse_is_refused_field_by_field()
    {
        var client = api.As("owner-bad-edit");
        var csv = $"claim,code,modifier,units,date\nTESTCLAIM1,{TestWorld.Cane},NU,1,2026-05-01\n";
        var location = (await UploadAsync(client, csv)).Headers.Location!.ToString();
        var edit = new { claims = new[] { new { claim = 1, lines = new[] { new { line = 1, fields = new { code = TestWorld.Cane, modifiers = new[] { "NU" }, units = "0", dateOfService = "2026-05-01", zip = "1234" } } } } } };
        var refused = await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), edit, ApiFactory.Json, Cancel);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var fields = (await refused.JsonAsync()).GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString()).Order().ToList();
        Assert.Equal(["claims[0].lines[0].fields.units", "claims[0].lines[0].fields.zip"], fields);
        Assert.Equal(1, (await (await client.Get(location)).JsonAsync()).GetProperty("progress").GetProperty("claimsFlagged").GetInt32());
    }

    [Fact]
    [Trait("Req", "BULK-02")]
    public async Task A_file_in_which_every_claim_is_skipped_names_their_positions_and_reasons()
    {
        var csv = string.Concat(Enumerable.Range(1, 7).Select(i => $"TESTCLAIM{i},{TestWorld.Drug},TESTVALUE,2026-05-01\n"));
        var refused = await UploadAsync(api.As("owner-all-skipped"), "claim,code,units,date\n" + csv);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        var detail = (await refused.JsonAsync()).GetProperty("detail").GetString()!;
        Assert.StartsWith("No claim in the file can be used. Row 2 has malformed units.", detail, StringComparison.Ordinal);
        Assert.Contains("Row 6 has", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Row 7 has", detail, StringComparison.Ordinal);
        Assert.EndsWith("2 more claims are skipped.", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("TESTVALUE", detail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "BULK-03")]
    [Trait("Req", "BULK-09")]
    [Trait("Req", "API-03")]
    public async Task Job_uploads_are_limited_per_identity_people_and_applications_alike()
    {
        foreach (var (identity, role) in new[] { ("owner-limited", Roles.User), ("program-limited", Roles.BatchClient) })
        {
            var client = api.As(identity, role);
            Assert.Equal(HttpStatusCode.Accepted, (await UploadAsync(client, DrugCsv)).StatusCode);
            await api.SpendCreationsAsync(identity);
            var limited = await UploadAsync(client, DrugCsv);
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.NotNull(limited.Headers.RetryAfter);
            Assert.Equal(HttpStatusCode.Accepted, (await UploadAsync(api.As(identity + "-other", role), DrugCsv)).StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "ADM-09")]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "BULK-05")]
    [Trait("Req", "API-04")]
    public async Task At_the_end_of_retention_a_job_and_its_links_are_gone_and_a_stopped_upload_is_cleaned_up()
    {
        var client = api.As("owner-expiry");
        var expired = (await UploadAsync(client, DrugCsv, "?priceAll=true")).Headers.Location!.ToString();
        var kept = (await UploadAsync(client, DrugCsv)).Headers.Location!.ToString();
        await api.RunJobsAsync();
        var stopped = await api.StoppedUploadAsync("owner-expiry");
        await api.ExpireAsync(expired);

        foreach (var path in new[] { string.Empty, "/summary", "/results", "/results.csv" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.Get(expired + path)).StatusCode);
        }

        Assert.True(await api.CleanUpAsync() >= 2);
        Assert.Equal(0, await api.CountAsync("job.job_input", expired));
        Assert.Equal(0, await api.CountAsync("job.job_result", expired));
        Assert.Equal(0, await api.CountAsync("job.job_input", $"/api/v1/jobs/{stopped}"));
        Assert.Equal(HttpStatusCode.OK, (await client.Get(kept)).StatusCode);
    }

    [Fact]
    [Trait("Req", "API-04")]
    [Trait("Req", "BULK-11")]
    public async Task Results_come_a_page_at_a_time_with_flagged_claims_first()
    {
        var client = api.As("owner-pages");
        var csv = $"claim,code,modifier,units,date,zip\nTESTCLAIM1,{TestWorld.Drug},,3,2026-08-01,\nTESTCLAIM2,{TestWorld.Drug},,3,2026-08-01,\nTESTCLAIM3,{TestWorld.Cane},NU,1,2026-05-01,\n";
        var location = (await UploadAsync(client, csv, "?priceAll=true")).Headers.Location!.ToString();
        await api.RunJobsAsync();

        // The last page says so, also when it is full: no page after it is empty.
        foreach (var full in new[] { "/results?count=3", "/claims?count=3" })
        {
            Assert.Equal(JsonValueKind.Null, (await (await client.Get(location + full)).JsonAsync()).GetProperty("next").ValueKind);
        }

        var seen = new List<int>();
        var pages = 0;
        var next = location + "/results?count=1";
        while (next is not null)
        {
            var page = await (await client.Get(next)).JsonAsync();
            // How many there are in all comes with the first page.
            Assert.Equal(pages == 0 ? "3" : "null", page.GetProperty("total").GetRawText());
            seen.AddRange(page.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("claim").GetInt32()));
            next = page.GetProperty("next").GetString() is { } after ? $"{location}/results?count=1&after={after}" : null;
            pages++;
        }

        Assert.Equal(3, pages);
        Assert.Equal([3, 1, 2], seen);

        // Of those a filter leaves, also when they all fit.
        foreach (var (filter, count) in new[] { ("status=priced&count=1", 2), ("flagged=true", 1), ("status=priced&flagged=true", 0), ("count=3", 3) })
        {
            Assert.Equal(count, (await (await client.Get($"{location}/results?{filter}")).JsonAsync()).GetProperty("total").GetInt32());
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await client.Get(location + "/results?after=TESTVALUE")).StatusCode);
    }

    [Fact]
    [Trait("Req", "ADM-06")]
    public async Task The_Status_page_counts_the_job_queue()
    {
        var admin = api.As("admin-queue", Roles.Admin);
        async Task<int> QueuedAsync() => (await (await admin.Get("/api/v1/admin/status")).JsonAsync()).GetProperty("jobs").GetProperty("queued").GetInt32();
        var before = await QueuedAsync();
        await UploadAsync(api.As("owner-queue"), DrugCsv, "?priceAll=true");
        Assert.Equal(before + 1, await QueuedAsync());
        await api.RunJobsAsync();
        Assert.Equal(0, await QueuedAsync());
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("application/zip")]
    [InlineData("multipart/form-data")]
    [Trait("Req", "SEC-04")]
    public async Task An_upload_with_another_media_type_is_refused(string mediaType)
    {
        var response = await UploadAsync(api.As("owner-type"), DrugCsv, mediaType: mediaType);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal("/problems/unsupported-media-type", (await response.JsonAsync()).GetProperty("type").GetString());
        Assert.Equal(0, await api.CountJobsAsync("owner-type"));
    }

    [Fact]
    [Trait("Req", "SEC-04")]
    public async Task A_compressed_upload_is_refused_and_never_expanded()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/jobs", UriKind.Relative)) { Content = new StringContent(DrugCsv, Encoding.UTF8, "text/csv") };
        request.Content.Headers.ContentEncoding.Add("gzip");
        var response = await api.As("owner-gzip").SendAsync(request, Cancel);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(0, await api.CountJobsAsync("owner-gzip"));
    }

    [Fact]
    [Trait("Req", "BULK-03")]
    [Trait("Req", "SEC-04")]
    public async Task A_body_without_a_declared_length_is_stopped_at_the_byte_limit()
    {
        // Rows with no pricing column filled are passed over, so only the byte limit can stop this body.
        var row = Encoding.ASCII.GetBytes(",," + new string('x', 4_000) + "\n");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/jobs", UriKind.Relative))
        {
            Content = new StreamContent(new EndlessStream(Encoding.ASCII.GetBytes("code,date,note\n"), row), 65_536),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        var response = await api.Streaming("owner-endless").SendAsync(request, Cancel);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("The file is larger than 100 MB.", (await response.JsonAsync()).GetProperty("detail").GetString());
        Assert.Equal(0, await api.CountAsync("job.job_input", response.Headers.Location!.ToString()));
    }

    [Theory]
    [InlineData("application/edi-x12")]
    [InlineData("application/octet-stream")]
    [InlineData("text/csv")]
    [InlineData("text/plain")]
    [Trait("Req", "BULK-01")]
    public async Task A_file_is_read_by_its_content_under_any_upload_media_type(string mediaType)
    {
        var client = api.As("owner-media-" + mediaType.Replace('/', '-'));
        var response = await UploadAsync(client, Synthetic837.File(Synthetic837.OneDrugClaim()), mediaType: mediaType);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("837p", (await response.JsonAsync()).GetProperty("format").GetString());
    }

    // In the patient's home with no service facility address, only the state is known, and no physician amount is for a
    // state: the line waits for the ZIP code of the home instead of taking a national amount (ADR 0027).
    [Fact]
    [Trait("Req", "EDI-12")]
    public async Task A_home_service_whose_claim_does_not_say_where_waits_for_its_ZIP_code()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForQualifyingStatus);
        try
        {
            var client = api.As("owner-837-home");
            var location = (await UploadAsync(client, Synthetic837.File(
            [
                .. Synthetic837.Parties(),
                Synthetic837.Claim("TESTCLAIM1", "12"), .. Synthetic837.Line(1, TestWorld.PhysicianService, units: "1"),
                Synthetic837.Claim("TESTCLAIM2", "12"), .. Synthetic837.Address("77", TestWorld.Zip), .. Synthetic837.Line(1, TestWorld.PhysicianService, units: "1"),
                Synthetic837.Claim("TESTCLAIM3", "12"), .. Synthetic837.Line(1, TestWorld.Drug),
            ]))).Headers.Location!.ToString();
            var flagged = Assert.Single((await (await client.Get(location + "/claims?flagged=true")).JsonAsync()).GetProperty("claims").EnumerateArray());
            Assert.Equal(1, flagged.GetProperty("claim").GetInt32());
            Assert.StartsWith("Needs the ZIP code of the patient's home, where the service was performed", flagged.GetProperty("lines")[0].GetProperty("flag").GetProperty("text").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    [Fact]
    [Trait("Req", "EDI-12")]
    [Trait("Req", "BULK-01")]
    public async Task An_837_equipment_line_is_priced_where_the_patient_lives_rural_or_not_and_on_the_state_alone_only_where_that_changes_nothing()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForLocations);
        try
        {
            var client = api.As("owner-837-patients");
            // Charged above every amount, so the allowed amount is the fee schedule's.
            var cane = Synthetic837.Line(1, TestWorld.Cane, units: "1", charge: "1000", modifiers: "NU", date: "20260501").ToList();
            var body = (IEnumerable<string>)
            [
                // The service facility's ZIP code is never where equipment is priced.
                .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Address("77", Synthetic837.FacilityZip), .. cane,
                // Two patients in the state with a rural amount, one at a ZIP code the data lists as rural.
                .. Synthetic837.Subscriber(3, TestWorld.RuralState, TestWorld.RuralStateZip), Synthetic837.Claim("TESTCLAIM2"), .. cane,
                .. Synthetic837.Subscriber(4, TestWorld.RuralState, TestWorld.RuralZip), Synthetic837.Claim("TESTCLAIM3"), .. cane,
                // No ZIP code: where the state has a rural amount the line waits for it; elsewhere the state prices it.
                .. Synthetic837.Subscriber(5, TestWorld.RuralState, string.Empty), Synthetic837.Claim("TESTCLAIM4"), .. cane,
                .. Synthetic837.Subscriber(6, TestWorld.State, string.Empty), Synthetic837.Claim("TESTCLAIM5"), .. cane,
            ];
            var location = (await UploadAsync(client, Synthetic837.File(body))).Headers.Location!.ToString();
            var flagged = Assert.Single((await (await client.Get(location + "/claims?flagged=true")).JsonAsync()).GetProperty("claims").EnumerateArray());
            Assert.Equal(4, flagged.GetProperty("claim").GetInt32());
            Assert.StartsWith("Needs the ZIP code where the patient lives", flagged.GetProperty("lines")[0].GetProperty("flag").GetProperty("text").GetString(), StringComparison.Ordinal);

            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            var results = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("claim").GetInt32());
            Assert.Equal(TestWorld.Zip, results[1].GetProperty("input").GetProperty("zip").GetString());
            Assert.Equal(["100.00", "100.00", "110.00", null, "100.00"], Enumerable.Range(1, 5).Select(c => Allowed(results[c])));
            Assert.NotEqual("priced", results[4].GetProperty("status").GetString());

            // Priced on the state alone, the result says the location was not confirmed.
            Assert.Contains(ReasonCodes.StateAmount, results[5].GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain(ReasonCodes.StateAmount, results[1].GetRawText(), StringComparison.Ordinal);
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    [Fact]
    [Trait("Req", "EDI-12")]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "EXP-09")]
    public async Task Review_locates_a_corrected_line_again_for_its_new_payment_system_and_date_and_keeps_a_location_the_reviewer_typed()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForLocations);
        try
        {
            var client = api.As("owner-837-corrections");
            IEnumerable<string> Claim(int number, string code, string date) =>
            [
                Synthetic837.Claim($"TESTCLAIM{number}"), .. Synthetic837.Address("PW", Synthetic837.PickupZip),
                .. Synthetic837.Line(1, code, units: "1", charge: "1000", modifiers: code == TestWorld.Cane ? "NU" : string.Empty, date: date),
            ];
            var body = (IEnumerable<string>)
            [
                .. Synthetic837.Parties(),
                .. Claim(1, TestWorld.Cane, "20260501"), // corrected to an ambulance trip
                .. Claim(2, TestWorld.Ambulance, "20260501"), // corrected to a cane
                .. Claim(3, TestWorld.Ambulance, "20260601"), // its date corrected past the July ZIP code file
                .. Claim(4, TestWorld.Ambulance, "20260601"), // left alone
                .. Claim(5, TestWorld.Cane, "20260501"), // the reviewer types where the patient lives
            ];
            var location = (await UploadAsync(client, Synthetic837.File(body))).Headers.Location!.ToString();
            Assert.Equal([(TestWorld.Zip, TestWorld.State), (Synthetic837.PickupZip, null)], (await PlacesAsync()).Take(2));

            object Fields(string code, string date, string? zip, string? state) =>
                new { code, modifiers = code == TestWorld.Cane ? new[] { "NU" } : [], units = "1", dateOfService = date, zip, state, charge = "1000" };
            object Edit(int claim, object fields) => new { claim, lines = new[] { new { line = 1, fields } } };
            var edit = new
            {
                claims = new[]
                {
                    // Sent back with the location shown, which the reviewer did not change.
                    Edit(1, Fields(TestWorld.Ambulance, "2026-05-01", TestWorld.Zip, TestWorld.State)),
                    Edit(2, Fields(TestWorld.Cane, "2026-05-01", Synthetic837.PickupZip, null)),
                    Edit(3, Fields(TestWorld.Ambulance, "2026-08-01", Synthetic837.PickupZip, null)),
                    Edit(5, Fields(TestWorld.Cane, "2026-05-01", TestWorld.RuralStateZip, TestWorld.RuralState)),
                },
            };
            var edited = await (await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), edit, ApiFactory.Json, Cancel)).JsonAsync();
            Assert.Equal(0, edited.GetProperty("progress").GetProperty("claimsFlagged").GetInt32());
            Assert.Equal(
                [(Synthetic837.PickupZip, null), (TestWorld.Zip, TestWorld.State), (Synthetic837.PickupZip, null), (Synthetic837.PickupZip, null), (TestWorld.RuralStateZip, TestWorld.RuralState)],
                await PlacesAsync());

            // The same edit sent again, as a retry, keeps the location the reviewer typed: it differs from the one read.
            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), edit, ApiFactory.Json, Cancel);
            Assert.Equal(
                [(Synthetic837.PickupZip, null), (TestWorld.Zip, TestWorld.State), (Synthetic837.PickupZip, null), (Synthetic837.PickupZip, null), (TestWorld.RuralStateZip, TestWorld.RuralState)],
                await PlacesAsync());

            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            var results = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("claim").GetInt32());

            // The pickup ZIP code is in locality 0 until June 30 and locality 1 from July 1, 2026 (synthetic).
            Assert.Equal(["400.00", "100.00", "500.00", "400.00", "100.00"], Enumerable.Range(1, 5).Select(c => Allowed(results[c])));

            async Task<List<(string?, string?)>> PlacesAsync() =>
                [.. (await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray()
                    .Select(c => c.GetProperty("lines")[0].GetProperty("fields"))
                    .Select(f => (f.GetProperty("zip").GetString(), f.GetProperty("state").GetString()))];
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // Chapter 12, 20.4.2: outpatient therapy, which its plan of care modifier marks, takes the non-facility rate wherever
    // it is furnished, and other services at an outpatient hospital (22) the facility rate. Removing the modifier in
    // review takes the setting from the place of service again, as reading the line would.
    [Fact]
    [Trait("Req", "EDI-12")]
    [Trait("Req", "BULK-01")]
    public async Task Review_takes_the_physician_setting_again_from_the_place_of_service_and_the_corrected_modifiers()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForQualifyingStatus);
        try
        {
            var client = api.As("owner-837-setting");
            var location = (await UploadAsync(client, Synthetic837.File(
            [
                .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1", "22"), .. Synthetic837.Line(1, TestWorld.PhysicianService, units: "1", charge: "100", modifiers: "GP"),
            ]))).Headers.Location!.ToString();
            var edit = new { claims = new[] { new { claim = 1, lines = new[] { new { line = 1, fields = new { code = TestWorld.PhysicianService, modifiers = Array.Empty<string>(), units = "1", dateOfService = "2026-08-01", charge = "100" } } } } } };
            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), edit, ApiFactory.Json, Cancel);
            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            var line = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines")[0];

            // In a facility, (1 + 0.5) x 30.00 = 45.00, or 46.50 with QP status (1.5 x 31.00); not 60.00 outside one.
            Assert.Equal(
                ["45.00", "46.50"],
                line.GetProperty("requested").GetProperty("estimates").EnumerateArray().Select(e => e.GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString()).Order(StringComparer.Ordinal));
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // The allowed amount of a line's first estimate, or null when the line was not estimated.
    private static string? Allowed(JsonElement line) =>
        line.GetProperty("requested") is { ValueKind: JsonValueKind.Object } requested
            ? requested.GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString()
            : null;

    // Nothing is wrong with another insurer's claim: it is counted apart from those to correct, and listed apart when asked.
    [Fact]
    [Trait("Req", "BULK-02")]
    [Trait("Req", "EDI-02")]
    public async Task Claims_for_other_insurers_are_counted_apart_from_those_to_correct()
    {
        var client = api.As("owner-other-insurers");
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug), Synthetic837.Claim("TESTCLAIM2"),
            "HL*3*1*22*0", "SBR*P*18*******CI", Synthetic837.Claim("TESTCLAIM3"), .. Synthetic837.Line(1, TestWorld.Drug),
            "HL*4*3*23*0", "PAT*19", Synthetic837.Claim("TESTCLAIM4"), .. Synthetic837.Line(1, TestWorld.Drug),
        ];
        var location = (await UploadAsync(client, Synthetic837.File(body), "?priceAll=true")).Headers.Location!.ToString();
        await api.RunJobsAsync();
        var summary = await (await client.Get(location + "/summary")).JsonAsync();
        Assert.Equal((4, 1, 2), (Number("claimsRead"), Number("claimsSkipped"), Number("claimsOtherInsurer")));
        Assert.Equal(2, (await (await client.Get(location)).JsonAsync()).GetProperty("progress").GetProperty("claimsOtherInsurer").GetInt32());
        Assert.Contains(summary.GetProperty("counts").EnumerateArray(), c => c.GetProperty("status").GetString() == "otherInsurer" && c.GetProperty("count").GetInt32() == 2);
        foreach (var (query, claims) in new[] { ("", (int[])[2, 3, 4]), ("?otherInsurer=false", [2]), ("?otherInsurer=true", [3, 4]) })
        {
            Assert.Equal(claims, (await (await client.Get(location + "/skipped" + query)).JsonAsync()).GetProperty("skipped").EnumerateArray().Select(s => s.GetProperty("claim").GetInt32()));
        }

        int Number(string name) => summary.GetProperty(name).GetInt32();
    }

    [Fact]
    [Trait("Req", "BULK-02")]
    [Trait("Req", "EDI-07")]
    public async Task Every_skipped_claim_is_listed_a_page_at_a_time_and_downloads_in_review_and_once_complete()
    {
        var client = api.As("owner-skipped");
        var rows = Enumerable.Range(2, 101).Select(i => $"TESTCLAIM{i},{TestWorld.Drug},1,not-a-date");
        var csv = $"claim,code,units,date\nTESTCLAIM1,{TestWorld.Drug},1,2026-08-01\n" + string.Join('\n', rows) + "\n";
        var location = (await UploadAsync(client, csv)).Headers.Location!.ToString();
        Assert.Equal(101, (await (await client.Get(location)).JsonAsync()).GetProperty("progress").GetProperty("claimsSkipped").GetInt32());

        async Task<List<string>> ListAsync()
        {
            var first = await (await client.Get(location + "/skipped")).JsonAsync();
            var second = await (await client.Get($"{location}/skipped?after={first.GetProperty("next").GetInt32()}")).JsonAsync();
            Assert.Equal(1, second.GetProperty("skipped").GetArrayLength());
            Assert.Equal(JsonValueKind.Null, second.GetProperty("next").ValueKind);
            var last = await (await client.Get($"{location}/skipped?count=1&after={first.GetProperty("next").GetInt32()}")).JsonAsync();
            Assert.Equal(JsonValueKind.Null, last.GetProperty("next").ValueKind);
            return [.. first.GetProperty("skipped").EnumerateArray().Concat(second.GetProperty("skipped").EnumerateArray()).Select(s => s.GetProperty("position").GetString()!)];
        }

        async Task<string[]> DownloadAsync() => (await (await client.Get(location + "/skipped.csv")).Content.ReadAsStringAsync(Cancel)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        var listed = await ListAsync();
        Assert.Equal(101, listed.Count);
        Assert.Equal("row 3", listed[0]);
        Assert.Equal("row 103", listed[^1]);
        Assert.Equal(102, (await DownloadAsync()).Length);
        Assert.Equal("Claim,Where,Why", (await DownloadAsync())[0]);

        await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
        await api.RunJobsAsync();
        Assert.Equal(listed, await ListAsync());
        Assert.Equal(102, (await DownloadAsync()).Length);
    }

    // A line Medicare's edits deny is priced at $0.00 and says why in the results and the download (ENG-10). The cane's limit is
    // 10 units on a line (synthetic).
    [Fact]
    [Trait("Req", "BULK-07")]
    [Trait("Req", "ENG-10")]
    public async Task A_line_an_edit_denies_says_why()
    {
        var client = api.As("owner-denied");
        var csv = $"claim,code,modifiers,units,date,zip\nTESTCLAIM1,{TestWorld.Cane},NU,11,2026-05-01,{TestWorld.Zip}\nTESTCLAIM2,{TestWorld.Cane},NU,10,2026-05-01,{TestWorld.Zip}\n";
        var location = (await UploadAsync(client, csv, "?priceAll=true")).Headers.Location!.ToString();
        await api.RunJobsAsync();

        var lines = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("claim").GetInt32());
        Assert.Equal("priced", lines[1].GetProperty("status").GetString());
        Assert.Equal(ReasonCodes.MueLineDenied, lines[1].GetProperty("reason").GetProperty("reason").GetString());
        Assert.False(lines[2].TryGetProperty("reason", out var none) && none.ValueKind != JsonValueKind.Null);
        var rows = (await (await client.Get(location + "/results.csv")).Content.ReadAsStringAsync(Cancel)).Split("\r\n");
        // Counted apart from the priced lines on the screen, where a filter finds it; the status the downloads have stays (BULK-11).
        var summary = await (await client.Get(location + "/summary")).JsonAsync();
        Assert.Equal(["priced 1", "denied 1"], summary.GetProperty("outcomes").EnumerateArray().Select(o => $"{o.GetProperty("outcome").GetString()} {o.GetProperty("lines").GetInt32()}"));
        Assert.Contains(summary.GetProperty("counts").EnumerateArray(), c => c.GetProperty("status").GetString() == "priced" && c.GetProperty("count").GetInt32() == 2);
        var found = Assert.Single((await (await client.Get(location + "/results?outcome=denied")).JsonAsync()).GetProperty("lines").EnumerateArray());
        Assert.Equal(1, found.GetProperty("claim").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Get(location + "/results?outcome=TESTVALUE")).StatusCode);
        Assert.Contains($",priced,{ReasonCodes.MueLineDenied},", rows.Single(r => r.Contains("TESTCLAIM1", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "BULK-01")]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "EXP-09")]
    public async Task Review_asks_for_the_rental_month_patients_or_ZIP_code_only_where_pricing_needs_them_and_marks_only_edited_lines()
    {
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.ForReview);
        try
        {
            var client = api.As("owner-choices");
            var zip = TestWorld.Zip;
            var csv = string.Join('\n',
                "claim,code,modifiers,units,date,zip,state",
                $"TESTCLAIM1,{TestWorld.Bed},RR,1,2026-05-01,{zip},", // a capped rental without its month
                $"TESTCLAIM1,{TestWorld.Cane},NU,1,2026-05-01,{zip},",
                $"TESTCLAIM2,{TestWorld.Bed},RR KH,1,2026-05-01,{zip},", // the month modifier gives the month
                $"TESTCLAIM3,{TestWorld.Ambulance},GM,1,2026-05-01,{zip},", // a shared trip without its patients
                $"TESTCLAIM4,{TestWorld.Cane},NU,1,2026-05-01,,{TestWorld.RuralState}", // the state has a rural amount
                $"TESTCLAIM5,{TestWorld.Cane},NU,1,2026-05-01,,{TestWorld.State}", // the state alone prices it
                $"TESTCLAIM6,{TestWorld.Stimulator},RR KI,1,2026-05-01,{zip},", // KI is month 2, which is paid, or 3, which is not
                string.Empty);
            var location = (await UploadAsync(client, csv)).Headers.Location!.ToString();
            var flagged = (await (await client.Get(location + "/claims?flagged=true")).JsonAsync()).GetProperty("claims").EnumerateArray()
                .ToDictionary(c => c.GetProperty("claim").GetInt32(), c => c.GetProperty("lines").EnumerateArray().First().GetProperty("flag"));
            Assert.Equal(new Dictionary<int, string?> { [1] = "rentalMonth", [3] = "patients", [4] = "zip", [6] = "rentalMonth" }, flagged.ToDictionary(f => f.Key, f => f.Value.GetProperty("input").GetString()));

            // The rule that asks says which months there are to choose from.
            Assert.Equal([(1, "dmepos.capped-rental"), (6, "dmepos.tens-rental")], flagged.Where(f => f.Value.TryGetProperty("rule", out var rule) && rule.ValueKind == JsonValueKind.String).Select(f => (f.Key, f.Value.GetProperty("rule").GetString()!)));

            // It stays once the month is given, and is there for a month a modifier gives; a purchase has none.
            var rules = (await (await client.Get(location + "/claims")).JsonAsync()).GetProperty("claims").EnumerateArray()
                .ToDictionary(c => c.GetProperty("claim").GetInt32(), c => c.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("fields").GetProperty("rentalRule").GetString()).ToList());
            Assert.Equal(["dmepos.capped-rental", null], rules[1]);
            Assert.Equal(["dmepos.capped-rental", null], [.. rules[2], .. rules[3]]);

            // Both lines of claim 1 are sent back; only the first changes.
            var bed = new { line = 1, fields = (object)new { code = TestWorld.Bed, modifiers = new[] { "RR" }, units = "1", dateOfService = "2026-05-01", zip, rentalMonth = 2 } };
            var cane = new { line = 2, fields = (object)new { code = TestWorld.Cane, modifiers = new[] { "NU" }, units = "1", dateOfService = "2026-05-01", zip } };
            var trip = new { line = 1, fields = (object)new { code = TestWorld.Ambulance, modifiers = new[] { "GM" }, units = "1", dateOfService = "2026-05-01", zip, patients = 2 } };
            var rural = new { line = 1, fields = (object)new { code = TestWorld.Cane, modifiers = new[] { "NU" }, units = "1", dateOfService = "2026-05-01", state = TestWorld.State } };
            var stimulator = new { line = 1, fields = (object)new { code = TestWorld.Stimulator, modifiers = new[] { "RR", "KI" }, units = "1", dateOfService = "2026-05-01", zip, rentalMonth = 2 } };
            var edit = new { claims = new[] { new { claim = 1, lines = new[] { bed, cane } }, new { claim = 3, lines = new[] { trip } }, new { claim = 4, lines = new[] { rural } }, new { claim = 6, lines = new[] { stimulator } } } };
            var edited = await (await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), edit, ApiFactory.Json, Cancel)).JsonAsync();
            Assert.Equal(0, edited.GetProperty("progress").GetProperty("claimsFlagged").GetInt32());

            await client.PatchAsJsonAsync(new Uri(location, UriKind.Relative), new { priceAll = true }, ApiFactory.Json, Cancel);
            await api.RunJobsAsync();
            var results = (await (await client.Get(location + "/results")).JsonAsync()).GetProperty("lines").EnumerateArray()
                .ToDictionary(l => (l.GetProperty("claim").GetInt32(), l.GetProperty("line").GetInt32()));
            Assert.All(results.Values, l => Assert.Equal("priced", l.GetProperty("status").GetString()));
            Assert.Equal(2, results[(1, 1)].GetProperty("input").GetProperty("rentalMonth").GetInt32());
            Assert.True(results[(1, 1)].GetProperty("editedBeforePricing").GetBoolean());
            Assert.False(results[(1, 2)].GetProperty("editedBeforePricing").GetBoolean());
            Assert.False(results[(2, 1)].GetProperty("editedBeforePricing").GetBoolean());
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string file, string query = "", string? key = null, string mediaType = "text/csv")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/jobs" + query, UriKind.Relative))
        {
            Content = new StringContent(file, Encoding.UTF8, new MediaTypeHeaderValue(mediaType)),
        };
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request, Cancel);
    }

    /// <summary>Sends and flushes the first part of the bytes, then waits for <see cref="Resume"/> before the rest.</summary>
    private sealed class PausedContent(byte[] bytes, int half) : HttpContent
    {
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(bytes.AsMemory(0, half));
            await stream.FlushAsync();
            await Resume.Task;
            await stream.WriteAsync(bytes.AsMemory(half));
        }

        protected override bool TryComputeLength(out long length)
        {
            length = bytes.Length;
            return true;
        }
    }
    /// <summary>A header, then one row again and again, never ending and never declaring its length.</summary>
    private sealed class EndlessStream(byte[] header, byte[] row) : Stream
    {
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            for (var i = 0; i < count; i++, _position++)
            {
                buffer[offset + i] = _position < header.Length ? header[_position] : row[(_position - header.Length) % row.Length];
            }

            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Drops every response, as a connection that closes after the request is sent does.</summary>
    private sealed class LostResponse : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            (await base.SendAsync(request, cancellationToken)).Dispose();
            throw new HttpRequestException("The connection closed before the response.");
        }
    }

    /// <summary>A body that stops part way, as a dropped connection does.</summary>
    private sealed class BreakingStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position > 10 ? throw new IOException("The connection dropped.") : await base.ReadAsync(buffer[..Math.Min(buffer.Length, 8)], cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public sealed class Factory : ApiFactory
    {
        private readonly ConcurrentQueue<string> _logs = new();

        public IEnumerable<string> Logs => _logs;

        /// <summary>The identity that owns the jobs the lease tests make.</summary>
        public const string Owner = "lease-owner";

        protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
        {
            ["Jobs:Cleanup"] = "false",
            ["RateLimits:CreationsPerHour"] = "1000",
        };

        protected override bool Jobs => true;

        public async Task<long> CountAsync(string table, string location)
        {
            await using var command = Database.Source.CreateCommand($"SELECT count(*) FROM {table} WHERE job_id = @id");
            command.Parameters.AddWithValue("id", Guid.Parse(location.Split('/')[^1]));
            return (long)(await command.ExecuteScalarAsync(Cancel))!;
        }

        /// <summary>Every row kept for a job, as text: the job, its inputs, claims, skipped claims and results.</summary>
        public async Task<string> StoredAsync(string location)
        {
            await using var command = Database.Source.CreateCommand(
                """
                SELECT concat_ws('|',
                  (SELECT string_agg(t::text, '|') FROM job.job t WHERE id = @id),
                  (SELECT string_agg(t::text, '|') FROM job.job_input t WHERE job_id = @id),
                  (SELECT string_agg(t::text, '|') FROM job.job_claim t WHERE job_id = @id),
                  (SELECT string_agg(t::text, '|') FROM job.job_skipped t WHERE job_id = @id),
                  (SELECT string_agg(t::text, '|') FROM job.job_result t WHERE job_id = @id))
                """);
            command.Parameters.AddWithValue("id", Guid.Parse(location.Split('/')[^1]));
            return (string)(await command.ExecuteScalarAsync(Cancel))!;
        }

        /// <summary>Whether an upload holds the key now.</summary>
        public async Task<bool> KeyHeldAsync(string identity, string key)
        {
            await using var command = Database.Source.CreateCommand("SELECT EXISTS (SELECT 1 FROM ops.idempotency_key WHERE identity = @identity AND key = @key)");
            command.Parameters.AddWithValue("identity", identity);
            command.Parameters.AddWithValue("key", key);
            return (bool)(await command.ExecuteScalarAsync(Cancel))!;
        }

        /// <summary>Ends the reservation an upload holds on the key, as if its lease ran out.</summary>
        public async Task LapseKeyAsync(string identity, string key)
        {
            await using var command = Database.Source.CreateCommand(
                "UPDATE ops.idempotency_key SET lease_until = now() - interval '1 second' WHERE identity = @identity AND key = @key AND location IS NULL");
            command.Parameters.AddWithValue("identity", identity);
            command.Parameters.AddWithValue("key", key);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Cancel));
        }

        /// <summary>A client that sends a body as it is written: without redirects, the test client does not buffer it first.</summary>
        public HttpClient Streaming(string identity)
        {
            var client = CreateClient(new() { AllowAutoRedirect = false });
            client.DefaultRequestHeaders.Add(DevelopmentSignIn.IdentityHeader, identity);
            client.DefaultRequestHeaders.Add(DevelopmentSignIn.RolesHeader, Roles.User);
            return client;
        }

        /// <summary>Uses up the identity's job uploads for this hour.</summary>
        public async Task SpendCreationsAsync(string identity)
        {
            await using var command = Database.Source.CreateCommand("UPDATE ops.rate_window SET requests = 1000 WHERE identity = @identity AND kind = 'Creations'");
            command.Parameters.AddWithValue("identity", identity);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Cancel));
        }

        /// <summary>What the clean-up does when it is woken or every few minutes; these tests run it themselves.</summary>
        public Task<int> CleanUpAsync() => Services.GetRequiredService<JobCleanup>().RunAsync(Cancel);

        /// <summary>Ends a job's retention now.</summary>
        public async Task ExpireAsync(string location)
        {
            await using var command = Database.Source.CreateCommand("UPDATE job.job SET expires_at = now() - interval '1 second' WHERE id = @id");
            command.Parameters.AddWithValue("id", Guid.Parse(location.Split('/')[^1]));
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Cancel));
        }

        /// <summary>A job left being read by an instance that stopped, longer ago than any upload takes, with one input.</summary>
        public async Task<Guid> StoppedUploadAsync(string owner)
        {
            await using var command = Database.Source.CreateCommand(
                """
                WITH j AS (
                  INSERT INTO job.job (owner, format, state, created_at, expires_at, upload_key)
                  VALUES (@owner, 'csv', 'validating', now() - interval '2 hours', now() + interval '1 day', decode(repeat('cd', 32), 'hex'))
                  RETURNING id)
                INSERT INTO job.job_input (job_id, claim, line, fields) SELECT id, 1, 1, '{"code": "TEST1"}' FROM j RETURNING job_id
                """);
            command.Parameters.AddWithValue("owner", owner);
            return (Guid)(await command.ExecuteScalarAsync(Cancel))!;
        }

        public async Task<long> CountJobsAsync(string owner)
        {
            await using var command = Database.Source.CreateCommand("SELECT count(*) FROM job.job WHERE owner = @owner");
            command.Parameters.AddWithValue("owner", owner);
            return (long)(await command.ExecuteScalarAsync(Cancel))!;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(new Capture(_logs)));
        }

        private sealed class Capture(ConcurrentQueue<string> logs) : ILoggerProvider, ILogger
        {
            public ILogger CreateLogger(string categoryName) => this;

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                logs.Enqueue(formatter(state, exception) + " " + exception);

            public void Dispose()
            {
            }
        }
    }
}
