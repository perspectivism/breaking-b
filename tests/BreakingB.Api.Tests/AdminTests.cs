using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BreakingB.Admin;
using BreakingB.Api.Endpoints;
using BreakingB.Api.Hosting;
using BreakingB.Catalog;
using BreakingB.Identity;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Administration (spec section 11) through the API, signed in by development sign-in; the web app's token rule for
/// these paths is in <see cref="EntraTests"/>. Each test starts with no CPT content and the synthetic license text.
/// </summary>
public sealed class AdminTests(AdminTests.Factory api) : IClassFixture<AdminTests.Factory>, IAsyncLifetime
{
    private const string Admin = "/api/v1/admin";
    private const string LicenseSha = "1111111111111111111111111111111111111111111111111111111111111111";

    private readonly HttpClient _admin = api.As("admin-one", Roles.Admin);

    public async ValueTask InitializeAsync()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            """
            DELETE FROM search.cpt_description; DELETE FROM ops.cpt_upload; DELETE FROM ops.ai_attestation; DELETE FROM ops.license_acceptance;
            DELETE FROM release.cpt_removal_outcome; DELETE FROM ops.cpt_removal; DELETE FROM ops.setting WHERE key IN ('ai', 'cpt', 'ingestion', 'retention');
            DELETE FROM release.license_text;
            INSERT INTO release.license_text (sha256, source_url, body, first_read_at, last_read_at)
            VALUES (@LicenseSha, 'https://www.cms.gov/l', 'Synthetic license text.', '2026-12-01T00:00:00Z', '2026-12-01T00:00:00Z');
            """,
            new { LicenseSha });
        await api.Services.GetRequiredService<InstanceGates>().RefreshAsync(Http.Cancel);
    }

    public ValueTask DisposeAsync()
    {
        _admin.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [Trait("Req", "ADM-01")]
    [Trait("Req", "IAM-02")]
    [InlineData(Roles.User)]
    [InlineData(Roles.ApiClient)]
    [InlineData(Roles.BatchClient)]
    public async Task Only_admins_reach_administration(string role)
    {
        using var client = api.As("not-an-admin", role);
        foreach (var path in new[] { "/setup", "/status", "/settings", "/audit", "/releases", "/roles", "/cpt" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.Get(Admin + path)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(Admin + "/settings/retention", new { bulkJobHours = 2 }, Http.Cancel)).StatusCode);
    }

    [Fact]
    [Trait("Req", "ADM-01")]
    [Trait("Req", "ADM-08")]
    public async Task A_saved_setting_is_audited_with_who_and_the_old_and_new_values()
    {
        await Ok(await Put("/settings/retention", new { bulkJobHours = 12 }));
        await Ok(await Put("/settings/retention", new { bulkJobHours = 48 }));

        var sections = (await Ok(await _admin.Get(Admin + "/settings"))).GetProperty("sections");
        Assert.Equal(48, sections.GetProperty("retention").GetProperty("bulkJobHours").GetInt32());
        var entry = (await Ok(await _admin.Get(Admin + "/audit?action=change%20setting"))).GetProperty("entries")[0];
        Assert.Equal("admin-one", entry.GetProperty("actor").GetString());
        Assert.Equal("retention", entry.GetProperty("subject").GetString());
        Assert.Equal(12, entry.GetProperty("oldValue").GetProperty("bulkJobHours").GetInt32());
        Assert.Equal(48, entry.GetProperty("newValue").GetProperty("bulkJobHours").GetInt32());
    }

    [Fact]
    [Trait("Req", "ADM-08")]
    public async Task The_audit_log_offers_an_older_page_only_where_there_is_one()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync("INSERT INTO ops.audit_entry (actor, action, subject) SELECT 'admin-pages', 'change setting', n::text FROM generate_series(1, 100) n");
        async Task<JsonElement> Page() => await Ok(await _admin.Get(Admin + "/audit?actor=admin-pages"));

        var full = await Page();
        Assert.Equal((100, JsonValueKind.Null), (full.GetProperty("entries").GetArrayLength(), full.GetProperty("next").ValueKind));

        await connection.ExecuteAsync("INSERT INTO ops.audit_entry (actor, action, subject) VALUES ('admin-pages', 'change setting', '101')");
        var newest = await Page();
        Assert.Equal((100, "101"), (newest.GetProperty("entries").GetArrayLength(), newest.GetProperty("entries")[0].GetProperty("subject").GetString()));
        var older = await Ok(await _admin.Get($"{Admin}/audit?actor=admin-pages&before={newest.GetProperty("next").GetInt64()}"));
        Assert.Equal("1", Assert.Single(older.GetProperty("entries").EnumerateArray()).GetProperty("subject").GetString());
        Assert.Equal(JsonValueKind.Null, older.GetProperty("next").ValueKind);
    }

    [Theory]
    [Trait("Req", "ADM-01")]
    [InlineData("retention", """{"bulkJobHours": 0}""")]
    [InlineData("retention", """{"bulkJobHours": 24, "unknown": true}""")]
    [InlineData("ingestion", """{"checkEvery": "00:10:00"}""")]
    [InlineData("ingestion", """{"datasets": {"no-such-dataset": {"paused": true}}}""")]
    [InlineData("ai", """{"enabled": false, "webLookup": true}""")]
    [InlineData("ai", """{"enabled": true}""")]
    [InlineData("cpt", """{"mode": "download"}""")]
    [InlineData("unknown", "{}")]
    public async Task A_section_that_fails_its_rules_is_refused_and_nothing_changes(string section, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        var response = await _admin.PutAsync(new Uri($"{Admin}/settings/{section}", UriKind.Relative), content, Http.Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("/problems/admin-refused", (await response.JsonAsync()).GetProperty("type").GetString());
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.setting WHERE key = @section", new { section }));
    }

    [Fact]
    [Trait("Req", "ADM-03")]
    public async Task Settings_of_single_datasets_name_datasets_that_exist()
    {
        await Refused(await Put("/settings/ingestion", new { datasets = new Dictionary<string, object> { ["zz-unknown"] = new { paused = true }, ["aa-unknown"] = new { paused = true } } }), "No dataset has the ID aa-unknown, zz-unknown.");
        await Ok(await Put("/settings/ingestion", new { datasets = new Dictionary<string, object> { ["ambulance"] = new { paused = true } } }));
    }

    [Fact]
    [Trait("Req", "ADM-01")]
    public async Task Settings_export_and_import_but_never_the_cpt_license()
    {
        await Ok(await Put("/settings/retention", new { bulkJobHours = 72 }));
        var exported = await Ok(await _admin.Get(Admin + "/settings/export"));
        Assert.Equal(SettingsFile.Kind, exported.GetProperty("format").GetString());

        // Someone edits the file to turn CPT content on; the import keeps it off and says why.
        var edited = JsonSerializer.SerializeToNode(exported)!;
        edited["sections"]!["retention"]!["bulkJobHours"] = 96;
        edited["sections"]!["cpt"] = JsonSerializer.SerializeToNode(new { mode = "download", channels = new { web = true } }, ApiFactory.Json);
        var imported = await Ok(await _admin.Post(Admin + "/settings/import", edited));

        Assert.DoesNotContain("cpt", imported.GetProperty("applied").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal(2, imported.GetProperty("notes").GetArrayLength());
        var cpt = await Ok(await _admin.Get(Admin + "/cpt"));
        Assert.Equal("none", cpt.GetProperty("mode").GetString());
        Assert.False(cpt.GetProperty("channels").GetProperty("web").GetBoolean());
        var sections = (await Ok(await _admin.Get(Admin + "/settings"))).GetProperty("sections");
        Assert.Equal(96, sections.GetProperty("retention").GetProperty("bulkJobHours").GetInt32());
        Assert.Equal("import settings", (await Ok(await _admin.Get(Admin + "/audit"))).GetProperty("entries")[0].GetProperty("action").GetString());
    }

    [Theory]
    [Trait("Req", "ADM-01")]
    [InlineData("""{"format": "other", "version": 1, "sections": {}}""")]
    [InlineData("""{"format": "breaking-b-settings", "version": 2, "sections": {}}""")]
    [InlineData("""{"format": "breaking-b-settings", "version": 1, "sections": {"retention": {"bulkJobHours": 24}, "ai": {"enabled": true}}}""")]
    [InlineData("""{"format": "breaking-b-settings", "version": 1, "sections": {"retention": {"bulkJobHours": 24}, "ingestion": {"datasets": {"no-such-dataset": {}}}}}""")]
    public async Task An_import_that_cannot_be_read_whole_changes_nothing(string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        var response = await _admin.PostAsync(new Uri(Admin + "/settings/import", UriKind.Relative), content, Http.Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.setting WHERE key = 'retention'"));
    }

    [Fact]
    [Trait("Req", "CPT-04")]
    [Trait("Req", "CPT-10")]
    public async Task The_license_is_accepted_only_for_the_text_shown_with_every_statement()
    {
        var page = await Ok(await _admin.Get(Admin + "/cpt"));
        Assert.Equal("Synthetic license text.", page.GetProperty("license").GetProperty("body").GetString());
        string[] statements = [.. page.GetProperty("statements").GetProperty("download").EnumerateArray().Select(s => s.GetString()!)];

        await Refused(await Accept("download", new string('2', 64), statements), "changed");
        await Refused(await Accept("download", LicenseSha, statements[..1]), "Confirm each statement");
        await Refused(await Accept("download", LicenseSha, [.. statements.Reverse()]), "Confirm each statement");
        await Refused(await Accept("none", LicenseSha, statements), "No CPT codes needs no license");

        var accepted = await Ok(await Accept("download", LicenseSha, statements));
        Assert.Equal("download", accepted.GetProperty("mode").GetString());
        Assert.Equal("admin-one", accepted.GetProperty("accepted").GetProperty("acceptedBy").GetString());
        Assert.Equal(LicenseSha, accepted.GetProperty("accepted").GetProperty("textSha256").GetString());
        Assert.Equal("accept license", (await Ok(await _admin.Get(Admin + "/audit"))).GetProperty("entries")[0].GetProperty("action").GetString());
    }

    [Fact]
    [Trait("Req", "CPT-10")]
    public async Task Channels_serve_only_under_the_license_and_stop_when_it_is_withdrawn()
    {
        await Refused(await Put("/cpt/channels", new { web = true }), "Accept the CPT license first");
        await AcceptDownloadAsync();
        await Ok(await Put("/cpt/channels", new { web = true, rest = true, mcp = true }));

        // MCP serves only with its own AI use line, as its clients are AI agents.
        var status = await Ok(await api.As("someone").Get("/api/v1/cpt-status"));
        Assert.Equal("download", status.GetProperty("mode").GetString());
        Assert.Equal(["rest", "web"], status.GetProperty("channels").EnumerateArray().Select(c => c.GetString()));
        var page = await Ok(await _admin.Get(Admin + "/cpt"));
        await Ok(await _admin.Post(Admin + "/cpt/ai", new { destination = "mcp", confirmed = page.GetProperty("aiStatements").GetProperty("mcp").GetString() }));
        status = await Ok(await api.As("someone").Get("/api/v1/cpt-status"));
        Assert.Equal(["mcp", "rest", "web"], status.GetProperty("channels").EnumerateArray().Select(c => c.GetString()));
        Assert.True((await Ok(await api.As("someone").Get("/api/v1/mcp-connection"))).GetProperty("cptCodes").GetBoolean());

        // Web lookup's line is recorded like the others (CPT-05).
        var attested = await Ok(await _admin.Post(Admin + "/cpt/ai", new { destination = "web_search", confirmed = page.GetProperty("aiStatements").GetProperty("web_search").GetString() }));
        Assert.Contains("web_search", attested.GetProperty("ai").EnumerateArray().Select(l => l.GetProperty("destination").GetString()));
        Assert.False(page.GetProperty("foundryConnected").GetBoolean());
        Assert.False(page.GetProperty("webLookupOn").GetBoolean());

        var withdrawn = await Ok(await _admin.DeleteAsync(new Uri(Admin + "/cpt/acceptance", UriKind.Relative), Http.Cancel));
        Assert.Equal("none", withdrawn.GetProperty("mode").GetString());
        Assert.Empty(withdrawn.GetProperty("ai").EnumerateArray());
        status = await Ok(await api.As("someone").Get("/api/v1/cpt-status"));
        Assert.Equal("none", status.GetProperty("mode").GetString());
        Assert.Empty(status.GetProperty("channels").EnumerateArray());
    }

    [Theory]
    [Trait("Req", "CPT-10")]
    [InlineData("text")]
    [InlineData("end date")]
    public async Task New_license_text_or_a_passed_end_date_withdraws_the_permission(string cause)
    {
        await AcceptDownloadAsync(endsOn: cause == "end date" ? DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1) : null);
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        if (cause == "text")
        {
            await connection.ExecuteAsync(
                "INSERT INTO release.license_text (sha256, source_url, body, first_read_at, last_read_at) VALUES (repeat('3', 64), 'https://www.cms.gov/l', 'Changed.', now(), now())");
        }
        else
        {
            await connection.ExecuteAsync("UPDATE ops.license_acceptance SET ends_on = DATE '2000-01-01'");
        }

        var page = await Ok(await _admin.Get(Admin + "/cpt"));
        Assert.Equal("none", page.GetProperty("mode").GetString());
        Assert.Equal("download", page.GetProperty("chosen").GetString());
        Assert.False(string.IsNullOrEmpty(page.GetProperty("withdrawn").GetString()));
        // The payment lists are CPT content: not shown, nor saved, under a license no longer in force.
        Assert.False((await Ok(await _admin.Get(Admin + "/cpt/payment-modifiers"))).GetProperty("enabled").GetBoolean());
        Assert.Contains(
            (await Ok(await _admin.Get(Admin + "/status"))).GetProperty("warnings").EnumerateArray(),
            w => w.GetProperty("kind").GetString() == "cpt_withdrawn");
    }

    // CMS changes the year of the copyright notice every January: the same terms, so CPT codes stay on (ADR 0089).
    [Fact]
    [Trait("Req", "CPT-10")]
    public async Task A_license_text_with_only_a_new_copyright_year_keeps_the_permission()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync("UPDATE release.license_text SET body = 'Codes copyright 1995 - 2025 Synthetic Association. ' || body WHERE license = 'ama'");
        await AcceptDownloadAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO release.license_text (sha256, source_url, body, first_read_at, last_read_at)
            SELECT repeat('3', 64), source_url, replace(body, '- 2025', '- 2026'), now(), now() FROM release.license_text WHERE license = 'ama'
            """);
        var page = await Ok(await _admin.Get(Admin + "/cpt"));
        Assert.Equal("download", page.GetProperty("mode").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("withdrawn").ValueKind);
        var ama = (await Ok(await _admin.Get(Admin + "/licenses"))).GetProperty("licenses").EnumerateArray().Single(l => l.GetProperty("id").GetString() == "ama");
        Assert.True(ama.GetProperty("holds").GetBoolean());
    }

    // One cause, one message: the files that wait for the license are counted in it, not listed one by one.
    [Fact]
    [Trait("Req", "ADM-06")]
    public async Task Files_that_only_wait_for_the_license_are_counted_in_its_message()
    {
        await AcceptDownloadAsync();
        await CountAsync(
            """
            INSERT INTO release.notice (kind, message)
            SELECT 'landing_page', 'Synthetic file ' || n || ' could not be checked for a correction. The version loaded stays in use, and the next check tries again. An Admin has not accepted its license.' FROM generate_series(1, 2) n RETURNING 1::bigint
            """);
        try
        {
            Assert.Equal(
                ["notice: 2 files could not be checked for corrections: no one had accepted the license. What is loaded stays in use, and the next check tries again."],
                await AboutLicenseAsync());
            await CountAsync("INSERT INTO release.license_text (sha256, source_url, body, first_read_at, last_read_at) VALUES (repeat('3', 64), 'https://www.cms.gov/l', 'Changed.', now(), now()) RETURNING 1::bigint");
            Assert.Equal(
                ["cpt_withdrawn: CMS changed its license text. CPT codes are turned off until you accept it. 2 files can't be checked for corrections until then."],
                await AboutLicenseAsync());
        }
        finally
        {
            await CountAsync("UPDATE release.notice SET resolved_at = now() WHERE message LIKE 'Synthetic file %' RETURNING 1::bigint");
        }

        async Task<IReadOnlyList<string>> AboutLicenseAsync() =>
            [.. (await Ok(await _admin.Get(Admin + "/status"))).GetProperty("warnings").EnumerateArray()
                .Select(w => $"{w.GetProperty("kind").GetString()}: {w.GetProperty("text").GetString()}")
                .Where(w => w.Contains("license", StringComparison.Ordinal) && !w.StartsWith("setup", StringComparison.Ordinal))];
    }

    // Files on hold for different reasons are counted in one sentence, not one for each reason.
    [Fact]
    [Trait("Req", "ADM-06")]
    public async Task Files_on_hold_are_counted_once()
    {
        await CountAsync("INSERT INTO release.dataset (id, title, loadable, may_retrieve, failed_runs) VALUES ('on-hold', 'Synthetic on hold', true, true, 1) RETURNING 1::bigint");
        try
        {
            async Task<IReadOnlyList<string>> OnHoldAsync() =>
                [.. (await Ok(await _admin.Get(Admin + "/status"))).GetProperty("warnings").EnumerateArray()
                    .Where(w => w.GetProperty("kind").GetString() == "held").Select(w => w.GetProperty("text").GetString()!)];
            await CountAsync(
                """
                INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
                SELECT 'on-hold', 'Synthetic hold ' || r, 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/hold-' || r || '.zip', 'held', 'parsed', r, 'Synthetic.'
                FROM unnest(ARRAY['approval', 'layout', 'validation']) r RETURNING 1::bigint
                """);
            var said = Assert.Single(await OnHoldAsync());
            Assert.Matches("^[0-9]+ of Medicare's files are on hold and may need you\\.$", said);

            // Each is named, so the Medicare files row counts the same ones.
            var held = (await Ok(await _admin.Get(Admin + "/status"))).GetProperty("onHold").EnumerateArray().Where(h => h.GetProperty("dataset").GetString() == "on-hold").ToList();
            Assert.Equal(["Synthetic hold approval", "Synthetic hold layout", "Synthetic hold validation"], held.Select(h => h.GetProperty("release").GetString()));
            Assert.All(held, h => Assert.False(h.GetProperty("waitsForLicense").GetBoolean()));
        }
        finally
        {
            await CountAsync("WITH gone AS (DELETE FROM release.release WHERE dataset_id = 'on-hold') SELECT 1::bigint");
            await CountAsync("DELETE FROM release.dataset WHERE id = 'on-hold' RETURNING 1::bigint");
        }
    }

    // The load's message sends people to Status for a failed check, so Status says which, whatever made it fail.
    [Fact]
    [Trait("Req", "ADM-06")]
    [Trait("Req", "ING-14")]
    public async Task A_failed_check_is_on_the_status_page_unless_its_own_notice_says_why()
    {
        await CountAsync("INSERT INTO release.dataset (id, title, loadable, may_retrieve, failed_runs) VALUES ('failed-check', 'Synthetic failed check', true, true, 1) RETURNING 1::bigint");
        try
        {
            Assert.Contains(await WarningsAsync(), w => w.Contains("The last check for new files failed for:", StringComparison.Ordinal) && w.Contains("Synthetic failed check", StringComparison.Ordinal));
            await CountAsync("INSERT INTO release.notice (kind, dataset_id, message) VALUES ('landing_page', 'failed-check', 'Synthetic: this page did not answer.') RETURNING 1::bigint");
            var warnings = await WarningsAsync();
            Assert.Contains("Synthetic: this page did not answer.", warnings);
            Assert.DoesNotContain(warnings, w => w.Contains("Synthetic failed check", StringComparison.Ordinal));
        }
        finally
        {
            await CountAsync("WITH gone AS (DELETE FROM release.notice WHERE dataset_id = 'failed-check') SELECT 1::bigint");
            await CountAsync("DELETE FROM release.dataset WHERE id = 'failed-check' RETURNING 1::bigint");
        }

        async Task<IReadOnlyList<string>> WarningsAsync() =>
            [.. (await Ok(await _admin.Get(Admin + "/status"))).GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("text").GetString()!)];
    }

    // A dataset whose pages cannot be read holds no file: its notice opens where the pages are, not the Releases page.
    [Fact]
    [Trait("Req", "ADM-06")]
    public async Task A_notice_about_a_source_page_opens_the_sources()
    {
        await CountAsync("INSERT INTO release.notice (kind, message) VALUES ('landing_page', 'Synthetic: the page did not answer.') RETURNING 1::bigint");
        var notice = Assert.Single(
            (await Ok(await _admin.Get(Admin + "/status"))).GetProperty("warnings").EnumerateArray(), w => w.GetProperty("text").GetString() == "Synthetic: the page did not answer.");
        Assert.Equal("sources", notice.GetProperty("screen").GetString());
        await CountAsync("UPDATE release.notice SET resolved_at = now() WHERE message = 'Synthetic: the page did not answer.' RETURNING 1::bigint");
    }

    [Fact]
    [Trait("Req", "CPT-10")]
    public async Task Level_one_lines_are_priced_only_on_a_channel_that_serves_them()
    {
        var line = new { lines = new[] { new { id = "1", code = Code(1), modifiers = new[] { "TC" }, dateOfService = "2026-05-01" } } };
        using var user = api.As("someone");

        var refused = await user.Post("/api/v1/price", line);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains(
            (await refused.JsonAsync()).GetProperty("errors").EnumerateArray(),
            e => e.GetProperty("field").GetString() == "lines[0].code" && e.GetProperty("message").GetString() == LevelOneGate.NotEnabled);

        // The REST API's channel is not the web app's: development sign-in acts as the web app.
        await AcceptDownloadAsync();
        await Ok(await Put("/cpt/channels", new { rest = true }));
        Assert.Equal(HttpStatusCode.BadRequest, (await user.Post("/api/v1/required-inputs", line)).StatusCode);
        await Ok(await Put("/cpt/channels", new { web = true }));
        var served = await user.Post("/api/v1/required-inputs", line);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
    }

    [Fact]
    [Trait("Req", "CPT-03")]
    [Trait("Req", "CPT-06")]
    public async Task An_uploaded_file_adds_descriptions_until_all_cpt_content_is_removed()
    {
        var page = await Ok(await _admin.Get(Admin + "/cpt"));
        string[] statements = [.. page.GetProperty("statements").GetProperty("upload").EnumerateArray().Select(s => s.GetString()!)];

        await Refused(await Upload(File(2), 2026), "Choose CPT codes from CMS files and your own AMA file");
        await Ok(await Accept("upload", LicenseSha, statements));
        await Refused(await Upload("code,description\n", 2026), "first line");
        await Refused(await Upload($"code,type,description\n{Code(1)},long\n", 2026), "Line 2");
        await Refused(await Upload(File(2), 1900), "edition year");

        var uploaded = await Ok(await Upload(File(2), 2026));
        var upload = uploaded.GetProperty("uploads")[0];
        Assert.Equal(4, upload.GetProperty("descriptions").GetInt32());
        Assert.Equal(2026, upload.GetProperty("editionYear").GetInt32());
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        Assert.Equal(4, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM search.cpt_description"));

        await Refused(await _admin.Post(Admin + "/cpt/removal", new { confirmation = "remove" }), "cannot be undone");
        var removed = await Ok(await _admin.Post(Admin + "/cpt/removal", new { confirmation = AdminEndpoints.RemovalConfirmation }));
        Assert.Equal("none", removed.GetProperty("mode").GetString());
        Assert.Empty(removed.GetProperty("uploads").EnumerateArray());
        Assert.NotEqual(JsonValueKind.Null, removed.GetProperty("removalPending").ValueKind);
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM search.cpt_description"));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.cpt_removal WHERE scope = 'cpt'"));
    }

    [Fact]
    [Trait("Req", "CPT-03")]
    [Trait("Req", "CODE-05")]
    [Trait("Req", "DESC-01")]
    public async Task Uploaded_descriptions_are_searched_and_a_code_no_pricing_file_lists_is_not_priced_by_medicare()
    {
        // The drug file lists the first synthetic code; no CMS file lists the second. Every dataset serves May 1.
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(TestWorld.WithDrugCode(Code(1)));
        try
        {
            await AcceptUploadAsync();
            await Ok(await Upload(File(2), 2026));
            using var user = api.As("searcher");
            var words = new { q = "synthetic long description", date = "2026-05-01" };

            // Not served on this channel yet: left out (CPT-10).
            Assert.Empty((await Ok(await user.Post("/api/v1/codes/search", words))).GetProperty("items").EnumerateArray());

            await Ok(await Put("/cpt/channels", new { web = true }));
            var items = (await Ok(await user.Post("/api/v1/codes/search", words))).GetProperty("items").EnumerateArray().ToList();
            Assert.Equal([Code(1), Code(2)], items.Select(i => i.GetProperty("code").GetString()));
            Assert.Equal("Synthetic long description 1", items[0].GetProperty("description").GetString());
            Assert.Equal(
                [("long", SearchService.Ama), ("short", SearchService.Ama)],
                items[0].GetProperty("descriptions").EnumerateArray().Select(d => (d.GetProperty("type").GetString(), d.GetProperty("source").GetString())));
            Assert.False(items[0].GetProperty("notPricedByMedicare").GetBoolean());
            Assert.True(items[1].GetProperty("notPricedByMedicare").GetBoolean());

            // By code, exactly; a match on the short description says which.
            var exact = Assert.Single((await Ok(await user.Post("/api/v1/codes/search", new { q = Code(2), date = "2026-05-01" }))).GetProperty("items").EnumerateArray());
            Assert.Equal("exact", exact.GetProperty("matched").GetString());
            var shortly = (await Ok(await user.Post("/api/v1/codes/search", new { q = "Synthetic 2", date = "2026-05-01" }))).GetProperty("items")[0];
            Assert.Equal(Code(2), shortly.GetProperty("code").GetString());

            // A fee schedule loaded without its Level I rows cannot tell: nothing is marked.
            snapshots.Use(TestWorld.WithDrugCode(Code(1)) with { WithoutLevelOne = new HashSet<Guid> { Guid.Empty } });
            Assert.All(
                (await Ok(await user.Post("/api/v1/codes/search", words))).GetProperty("items").EnumerateArray(),
                i => Assert.False(i.GetProperty("notPricedByMedicare").GetBoolean()));
        }
        finally
        {
            snapshots.Use(TestWorld.Snapshot);
        }
    }

    // An uploaded file's descriptions stand in for CMS's, code by code; CMS's words still find the code (ADR 0068).
    [Fact]
    [Trait("Req", "CPT-02")]
    [Trait("Req", "CPT-10")]
    [Trait("Req", "CODE-05")]
    [Trait("Req", "DESC-01")]
    [Trait("Req", "DESC-03")]
    public async Task Cms_descriptions_are_shown_for_the_codes_an_uploaded_file_lacks_and_searched_for_all()
    {
        await TestCatalog.LevelOneAsync(api.Database.Source, Code(1), Code(2), Code(3));
        try
        {
            await AcceptUploadAsync();
            using var user = api.As("searcher");
            async Task<List<JsonElement>> SearchAsync(string q, string date = "2026-05-01") =>
                [.. (await Ok(await user.Post("/api/v1/codes/search", new { q, date }))).GetProperty("items").EnumerateArray()];
            static (string?, string?, string?)[] Descriptions(JsonElement item) =>
                [.. item.GetProperty("descriptions").EnumerateArray().Select(d => (d.GetProperty("text").GetString(), d.GetProperty("type").GetString(), d.GetProperty("source").GetString()))];

            // Not served on this channel yet: left out (CPT-10).
            Assert.Empty(await SearchAsync("abbrev"));
            await Ok(await Put("/cpt/channels", new { web = true }));

            // No upload: CMS's own, the long one first where the laboratory file has one, each once.
            var found = await SearchAsync("abbrev");
            Assert.Equal([Code(1), Code(2), Code(3)], found.Select(i => i.GetProperty("code").GetString()).Order(StringComparer.Ordinal));
            Assert.Equal([("Synth abbrev proc 1", "short", "CMS")], Descriptions(found.Single(i => i.GetProperty("code").GetString() == Code(1))));
            var lab = Assert.Single(await SearchAsync(Code(3)));
            Assert.Equal([("Synthetic measurement of a made-up substance", "long", "CMS"), ("Synth abbrev proc 3", "short", "CMS")], Descriptions(lab));
            Assert.Equal("Synthetic measurement of a made-up substance", lab.GetProperty("description").GetString());
            Assert.Equal("Synth abbrev proc 3", (await SearchAsync("abbrev")).Single(i => i.GetProperty("code").GetString() == Code(3)).GetProperty("matchedDescription").GetString());
            Assert.Empty(await SearchAsync(Code(3), "2025-05-01"));

            // An upload with the first two codes: theirs are the AMA's only, and CMS's words still find them.
            await Ok(await Upload(File(2), 2026));
            found = await SearchAsync("abbrev");
            Assert.Equal(3, found.Count);
            var first = found.Single(i => i.GetProperty("code").GetString() == Code(1));
            Assert.All(Descriptions(first), d => Assert.Equal("AMA", d.Item3));
            Assert.Equal("Synthetic long description 1", first.GetProperty("description").GetString());
            Assert.Equal("Synth abbrev proc 1", first.GetProperty("matchedDescription").GetString());
            Assert.All(Descriptions(found.Single(i => i.GetProperty("code").GetString() == Code(3))), d => Assert.Equal("CMS", d.Item3));
        }
        finally
        {
            await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
            await connection.ExecuteAsync(
                """
                DELETE FROM ref.level_one_description; DELETE FROM release.artifact WHERE terms_id = '00000000-0000-7000-8000-000000000050';
                DELETE FROM release.release WHERE link IN ('https://www.cms.gov/Synthetic-RVU.zip', 'https://www.cms.gov/Synthetic-lab.zip');
                """);
        }
    }

    [Fact]
    [Trait("Req", "CPT-06")]
    [Trait("Req", "CPT-10")]
    public async Task Payment_modifiers_are_confirmed_all_at_once_while_cpt_content_is_enabled_and_removed_with_it()
    {
        // What ingestion read from a version of chapter 12: synthetic modifiers in letter-first shapes (ADR 0021).
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            """
            DELETE FROM ops.payment_modifier; DELETE FROM release.payment_modifier_reading;
            INSERT INTO release.document (id, title) VALUES ('claims-manual-12', 'Chapter 12') ON CONFLICT DO NOTHING;
            WITH terms AS (
              INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
              VALUES ('https://www.cms.gov/m', '2026-12-01', 'test', true, true, true, true, false) RETURNING id),
            version AS (
              INSERT INTO release.document_version (document_id, url, publisher_version, sha256, byte_length, retrieved_at, terms_id, list_version, level_one)
              SELECT 'claims-manual-12', 'https://www.cms.gov/c12.pdf', 'Rev. 1', repeat('e', 64), 10, now(), terms.id, 1, 'unknown' FROM terms RETURNING id)
            INSERT INTO release.payment_modifier_reading (version_id, role, modifiers, words, section, page)
            SELECT version.id, r.role, r.modifiers, r.words, r.section, 7 FROM version, (VALUES
              ('no-adjustment', '{QA,QB}'::text[], 'CPT modifiers -QA (a) and -QB (b)', '20.5'),
              ('unusual-services', '{QC}', 'billed with the "-QC" modifier', '40.2')) AS r (role, modifiers, words, section);
            """);

        var hidden = await Ok(await _admin.Get(Admin + "/cpt/payment-modifiers"));
        Assert.False(hidden.GetProperty("enabled").GetBoolean());
        Assert.DoesNotContain("QA", hidden.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(PaymentModifiers.Roles.Count, hidden.GetProperty("roles").GetArrayLength());
        var seen = new Dictionary<string, string[]>();
        await Refused(await Put("/cpt/payment-modifiers", new { seen, modifiers = All() }), "Accept the CPT license first");

        await AcceptDownloadAsync();
        var read = await Ok(await _admin.Get(Admin + "/cpt/payment-modifiers"));
        var unusual = Role(read, "unusual-services");
        Assert.Equal(["QC"], unusual.GetProperty("found").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal("toConfirm", unusual.GetProperty("status").GetString());
        Assert.Equal("https://www.cms.gov/c12.pdf", unusual.GetProperty("url").GetString());
        Assert.Equal(7, unusual.GetProperty("page").GetInt32());
        Assert.Equal("notRead", Role(read, "bilateral").GetProperty("status").GetString());

        // A page opened before the documents were read has blank boxes: confirming them saves nothing.
        await Refused(await Put("/cpt/payment-modifiers", new { seen, modifiers = All() }), "did not show 2 of the lists");
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.payment_modifier"));

        // A caller of the first API version says nothing of what it saw: it may confirm, but leave no list blank that CMS names.
        await Refused(await Put("/cpt/payment-modifiers", new { modifiers = All(("no-adjustment", ["QA", "QB"])) }), "which this leaves blank");
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.payment_modifier"));
        seen = new() { ["no-adjustment"] = ["QA", "QB"], ["unusual-services"] = ["QC"] };

        // Every role at once, each modifier two letters or digits, one where the role takes one.
        await Refused(await Put("/cpt/payment-modifiers", new { seen, modifiers = new Dictionary<string, string[]> { ["unusual-services"] = ["QC"] } }), "every role is confirmed at once");
        await Refused(await Put("/cpt/payment-modifiers", new { seen, modifiers = All(("unusual-services", ["QC", "QD"])) }), "Unusual services takes one modifier");
        await Refused(await Put("/cpt/payment-modifiers", new { seen, modifiers = All(("unusual-services", ["Q"])) }), "two letters or digits");
        await Refused(await Put("/cpt/payment-modifiers", new { seen, modifiers = All(("no-adjustment", ["QA", "QA"])) }), "given twice");

        var confirmed = await Ok(await Put("/cpt/payment-modifiers", new { seen, modifiers = All(("no-adjustment", ["QA", "QB"]), ("unusual-services", ["QA"])) }));

        // Another Admin's page, opened before that save, does not write over it unseen (ADR 0021).
        await Refused(await Put("/cpt/payment-modifiers", new { seen, version = "", modifiers = All(("no-adjustment", ["QA"]), ("unusual-services", ["QC"])) }), "Someone else saved these lists");
        Assert.Equal("confirmed", Role(confirmed, "no-adjustment").GetProperty("status").GetString());

        // Pricing has them at once, not when the next data loads, and so does a request that names an older bundle.
        var priced = api.Services.GetRequiredService<Snapshots>().Current!;
        Assert.Equal(["QA", "QB"], priced.PaymentModifiers["no-adjustment"]);
        Assert.Contains("unusual-services", priced.PaymentModifiersChanged);
        Assert.True(Role(confirmed, "unusual-services").GetProperty("changedByAdmin").GetBoolean());
        Assert.Equal(["No change to the fee schedule amount and Unusual services share a modifier."], confirmed.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
        var audit = await connection.QuerySingleAsync<string>("SELECT new_value::text FROM ops.audit_entry WHERE action = 'confirm payment modifiers' ORDER BY id DESC LIMIT 1");
        Assert.DoesNotContain("QA", audit, StringComparison.Ordinal);
        Assert.Contains("Unusual services", audit, StringComparison.Ordinal);
        Assert.Equal(["QA"], await connection.QuerySingleAsync<string[]>("SELECT modifiers FROM release.payment_modifier WHERE role = 'unusual-services'"));

        // A role no document names yet, left blank, is not confirmed; once read, its list waits, and nothing says CMS changed it.
        Assert.Equal("notRead", Role(confirmed, "bilateral").GetProperty("status").GetString());
        await connection.ExecuteAsync(
            """
            INSERT INTO ops.payment_modifier (role, modifiers, cms_modifiers, confirmed_by) VALUES ('bilateral', '{}', '{}', 'admin');
            INSERT INTO release.payment_modifier_reading (version_id, role, modifiers, words) SELECT id, 'bilateral', '{QE}', 'x' FROM release.document_version WHERE sha256 = repeat('e', 64);
            """);
        Assert.Equal("toConfirm", Role(await Ok(await _admin.Get(Admin + "/cpt/payment-modifiers")), "bilateral").GetProperty("status").GetString());

        // CMS names otherwise than when confirmed: what came, what went and the document confirmed against are said.
        await connection.ExecuteAsync("DELETE FROM release.payment_modifier_reading WHERE role = 'no-adjustment'");
        await connection.ExecuteAsync(
            "INSERT INTO release.payment_modifier_reading (version_id, role, modifiers, words) SELECT id, 'no-adjustment', '{QB,QF}', 'x' FROM release.document_version WHERE sha256 = repeat('e', 64)");
        var changed = Role(await Ok(await _admin.Get(Admin + "/cpt/payment-modifiers")), "no-adjustment");
        Assert.Equal("changedByCms", changed.GetProperty("status").GetString());
        Assert.Equal(["QF"], changed.GetProperty("added").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(["QA"], changed.GetProperty("removed").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal("Rev. 1", changed.GetProperty("confirmedRevision").GetString());
        Assert.Equal(JsonValueKind.String, changed.GetProperty("confirmedReadOn").ValueKind);

        await Ok(await _admin.Post(Admin + "/cpt/removal", new { confirmation = AdminEndpoints.RemovalConfirmation }));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT (SELECT count(*) FROM ops.payment_modifier) + (SELECT count(*) FROM release.payment_modifier_reading)"));

        static JsonElement Role(JsonElement body, string role) => body.GetProperty("roles").EnumerateArray().Single(r => r.GetProperty("role").GetString() == role);

        // Every role with no modifier, but those given.
        static Dictionary<string, string[]> All(params (string Role, string[] Modifiers)[] given) =>
            PaymentModifiers.Roles.ToDictionary(r => r.Role, r => given.FirstOrDefault(g => g.Role == r.Role).Modifiers ?? []);
    }

    [Fact]
    [Trait("Req", "CPT-03")]
    public async Task An_upload_has_its_own_body_limit()
    {
        var large = new string('x', 2 * 1024 * 1024);
        await AcceptUploadAsync();

        // Over the JSON limit, the upload is read and refused for its content; anywhere else, for its size.
        await Refused(await Upload(large, 2026), "first line");
        using var content = new StringContent($"{{\"x\":\"{large}\"}}", Encoding.UTF8, "application/json");
        var other = await _admin.PostAsync(new Uri(Admin + "/settings/import", UriKind.Relative), content, Http.Cancel);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, other.StatusCode);
    }

    [Fact]
    [Trait("Req", "ADM-04")]
    public async Task Release_commands_are_queued_for_ingestion_only_where_they_apply()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        var (held, listed) = await SeedReleasesAsync(connection);

        await Refused(await _admin.Post($"{Admin}/releases/{listed}/commands", new { action = "reject" }), "Only a held release");
        await Refused(await _admin.Post($"{Admin}/releases/{held}/commands", new { action = "approve" }), "names the file");
        await Refused(await _admin.Post($"{Admin}/releases/{held}/commands", new { action = "publish" }), "Approve, keep, reject");
        var queued = await _admin.Post($"{Admin}/releases/{held}/commands", new { action = "reject" });

        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        Assert.Equal("admin-one", await connection.ExecuteScalarAsync<string>("SELECT requested_by FROM ops.release_command WHERE release_id = @held", new { held }));
        var release = (await Ok(await _admin.Get($"{Admin}/releases?status=held"))).GetProperty("releases").EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == held);
        Assert.Equal("reject", release.GetProperty("pending").GetString());
    }

    [Fact]
    [Trait("Req", "ING-13")]
    public async Task Keep_dismisses_the_note_about_large_changes_at_once_and_nothing_else()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        var (held, _) = await SeedReleasesAsync(connection);
        var published = await connection.QuerySingleAsync<Guid>(
            """
            INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, service_dates, publisher_date, published_at)
            VALUES ('ambulance', 'Synthetic published', 2027, 'https://www.cms.gov/a', 'https://www.cms.gov/p.zip', 'published', '[2027-01-01,2028-01-01)', '2026-11-02', now())
            RETURNING id
            """);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.validation_result (release_id, check_name, passed, detail, severity)
            VALUES (@published, 'rate_ambulance: rows', true, '0 rows added and 3 removed, of 5.', 'critical')
            """,
            new { published });

        await Refused(await _admin.Post($"{Admin}/releases/{published}/commands", new { action = "keep" }), "no note about large changes");
        await Refused(await _admin.Post($"{Admin}/releases/{held}/commands", new { action = "keep" }), "Only a published release");

        await connection.ExecuteAsync(
            "INSERT INTO release.notice (kind, dataset_id, release_id, message) VALUES ('findings', 'ambulance', @published, 'Synthetic published is in use, but it changed far more than usual.')",
            new { published });
        var listed = Assert.Single((await Ok(await _admin.Get($"{Admin}/releases?findings=true"))).GetProperty("releases").EnumerateArray(), r => r.GetProperty("id").GetGuid() == published);
        Assert.Equal(published, listed.GetProperty("id").GetGuid());
        Assert.True(listed.GetProperty("findingsOpen").GetBoolean());
        Assert.Equal("critical", Assert.Single(listed.GetProperty("checks").EnumerateArray()).GetProperty("severity").GetString());
        var finding = Assert.Single((await Ok(await _admin.Get($"{Admin}/status"))).GetProperty("findings").EnumerateArray(), f => f.GetProperty("release").GetString() == "Synthetic published");
        Assert.Equal(("Synthetic published", "critical", true), (finding.GetProperty("release").GetString(), finding.GetProperty("severity").GetString(), finding.GetProperty("waitsForDecision").GetBoolean()));

        Assert.Equal(HttpStatusCode.Accepted, (await _admin.Post($"{Admin}/releases/{published}/commands", new { action = "keep" })).StatusCode);
        Assert.Equal("keep", await connection.ExecuteScalarAsync<string>("SELECT action FROM ops.release_command WHERE release_id = @published", new { published }));

        // Done for everyone at once, though ingestion closes the notice only at its next run; the release stays in use.
        listed = Assert.Single((await Ok(await _admin.Get($"{Admin}/releases?findings=true"))).GetProperty("releases").EnumerateArray(), r => r.GetProperty("id").GetGuid() == published);
        Assert.Equal((false, JsonValueKind.Null, "published"), (listed.GetProperty("findingsOpen").GetBoolean(), listed.GetProperty("pending").ValueKind, listed.GetProperty("status").GetString()));
        var status = await Ok(await _admin.Get($"{Admin}/status"));
        Assert.False(Assert.Single(status.GetProperty("findings").EnumerateArray(), f => f.GetProperty("release").GetString() == "Synthetic published").GetProperty("waitsForDecision").GetBoolean());
        Assert.DoesNotContain(status.GetProperty("warnings").EnumerateArray(), w => w.GetProperty("text").GetString()!.Contains("Synthetic published", StringComparison.Ordinal));
        await Refused(await _admin.Post($"{Admin}/releases/{published}/commands", new { action = "keep" }), "no note about large changes");
    }

    // Synthetic releases and amounts: which changes are shown, not what CMS paid.
    [Fact]
    [Trait("Req", "ADM-04")]
    [Trait("Req", "CPT-10")]
    [Trait("Req", "ING-13")]
    public async Task A_published_release_shows_the_amounts_it_changed_the_most_and_where_to_check_them()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        var (held, _) = await SeedReleasesAsync(connection);
        await connection.ExecuteAsync("INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('part-b-drugs', 'Part B drug payment limits', true, true) ON CONFLICT DO NOTHING");
        var terms = await connection.QuerySingleAsync<Guid>(
            """
            INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
            VALUES ('https://www.cms.gov/drugs', '2026-12-01', 'test', true, true, true, true, false) RETURNING id
            """);
        async Task<Guid> PublishAsync(string name, string dates, params (string Code, decimal Limit)[] rows)
        {
            var id = await connection.QuerySingleAsync<Guid>(
                """
                INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, service_dates, publisher_date, published_at)
                VALUES ('part-b-drugs', @name, 2031, 'https://www.cms.gov/drugs', 'https://www.cms.gov/' || @name, 'published', @dates::daterange, '2030-11-02', now()) RETURNING id
                """,
                new { name, dates });
            await connection.ExecuteAsync(
                """
                INSERT INTO release.artifact (release_id, file_name, landing_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
                  VALUES (@id, 'd.zip', 'https://www.cms.gov/drugs', repeat('0', 64), 1, 'import', @terms, now());
                INSERT INTO release.validation_result (release_id, check_name, passed, detail, severity) VALUES (@id, 'rate_drug: extreme amounts', true, 'Synthetic.', 'critical');
                INSERT INTO ref.rate_drug (release_id, service_dates, code, payment_limit, not_applicable, artifact_id, source_member, source_row)
                  SELECT @id, @dates::daterange, r.code, r.amount, '{}', a.id, 'd.csv', r.n FROM release.artifact a, unnest(@codes, @limits) WITH ORDINALITY r(code, amount, n) WHERE a.release_id = @id
                """,
                new { id, dates, terms, codes = rows.Select(r => r.Code).ToArray(), limits = rows.Select(r => r.Limit).ToArray() });
            return id;
        }

        // Twelve codes moved far, by 11 to 22 dollars; one that doubled exactly did not, and a dental and a CPT-shaped code moved the most.
        var dental = "D" + "0001";
        (string, decimal)[] Rows(decimal factor) =>
            [.. Enumerable.Range(1, 12).Select(i => ($"J90{i:00}", (10m + i) * factor / 2)), ("J9100", 50m * Math.Min(factor, 4) / 2), (dental, 500m * factor), (Code(1), 400m * factor)];
        var first = await PublishAsync("Synthetic July 2031", "[2031-07-01,2031-10-01)", Rows(2));
        var second = await PublishAsync("Synthetic October 2031", "[2031-10-01,2032-01-01)", [.. Rows(4.2m).Select(r => r.Item1 == "J9100" ? ("J9100", 100m) : r)]);

        var changes = await Ok(await _admin.Get($"{Admin}/releases/{second}/changes"));
        Assert.Equal("Synthetic July 2031", changes.GetProperty("comparedWith").GetString());
        Assert.False(changes.GetProperty("comparedWithLater").GetBoolean());
        Assert.Equal(JsonValueKind.Null, changes.GetProperty("removed").ValueKind);
        Assert.Equal("https://www.cms.gov/drugs", changes.GetProperty("page").GetString());
        var largest = changes.GetProperty("largest").EnumerateArray().ToList();
        Assert.Equal(Enumerable.Range(3, 10).Reverse().Select(i => $"J90{i:00}"), largest.Select(c => c.GetProperty("item").GetString()));
        Assert.Equal(("Payment limit", "22.00", "46.20"), (largest[0].GetProperty("amount").GetString(), largest[0].GetProperty("before").GetString(), largest[0].GetProperty("now").GetString()));
        Assert.True(changes.GetProperty("withoutCpt").GetBoolean());

        // Once CPT codes are shown in the web app, so are theirs; dental codes never are.
        await AcceptUploadAsync();
        await Ok(await Put("/cpt/channels", new { web = true }));
        changes = await Ok(await _admin.Get($"{Admin}/releases/{second}/changes"));
        Assert.Equal(Code(1), changes.GetProperty("largest")[0].GetProperty("item").GetString());
        Assert.DoesNotContain(changes.GetProperty("largest").EnumerateArray(), c => c.GetProperty("item").GetString() == dental);
        Assert.False(changes.GetProperty("withoutCpt").GetBoolean());

        // Rows gone, where the checks warn of it, are counted and named; a dental one never is, and the first file is compared
        // with the later one, which is said.
        await connection.ExecuteAsync(
            """
            INSERT INTO release.validation_result (release_id, check_name, passed, detail, severity) VALUES (@second, 'rate_drug: rows', true, 'Synthetic.', 'critical');
            DELETE FROM ref.rate_drug WHERE release_id = @second AND (code IN ('J9001', 'J9002', @levelOne) OR code = @dental);
            """,
            new { second, dental, levelOne = Code(1) });
        var removed = (await Ok(await _admin.Get($"{Admin}/releases/{second}/changes"))).GetProperty("removed");
        string Named() => string.Join(',', removed.GetProperty("items").EnumerateArray().Select(i => i.GetString()));
        Assert.Equal((3, 14, $"{Code(1)},J9001,J9002", false), (removed.GetProperty("count").GetInt32(), removed.GetProperty("of").GetInt32(), Named(), removed.GetProperty("withoutCpt").GetBoolean()));

        // A CPT code the web app does not show is counted, and said to be among them.
        await Ok(await Put("/cpt/channels", new { web = false }));
        removed = (await Ok(await _admin.Get($"{Admin}/releases/{second}/changes"))).GetProperty("removed");
        Assert.Equal((3, "J9001,J9002", true), (removed.GetProperty("count").GetInt32(), Named(), removed.GetProperty("withoutCpt").GetBoolean()));
        Assert.True((await Ok(await _admin.Get($"{Admin}/releases/{first}/changes"))).GetProperty("comparedWithLater").GetBoolean());

        // One that is not in use has none to show, and only an Admin may ask.
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.Get($"{Admin}/releases/{held}/changes")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.As("someone").Get($"{Admin}/releases/{first}/changes")).StatusCode);
    }

    // After an Admin accepts licenses, what was held is checked again by itself: until then it is no problem to report, and
    // the progress says how many datasets are left (ADM-10).
    [Fact]
    [Trait("Req", "ADM-10")]
    [Trait("Req", "ING-14")]
    public async Task A_held_release_that_waits_to_be_checked_again_asks_nothing_of_an_admin()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title, loadable, may_retrieve, checked_at, checked_under) VALUES ('synthetic-queued', 'Synthetic queued', true, true, now(), 'before');
            WITH held AS (
              INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
              VALUES ('synthetic-queued', 'Synthetic queued', 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/q.zip', 'held', 'discovered', 'license', 'An Admin has not accepted its license.') RETURNING id)
            INSERT INTO release.notice (kind, dataset_id, release_id, message) SELECT 'held', 'synthetic-queued', id, 'Synthetic queued is held.' FROM held;
            """);
        try
        {
            var (progress, account, waiting) = await ReadAsync();
            Assert.True(progress.GetProperty("done").GetInt32() < progress.GetProperty("total").GetInt32());
            Assert.True(progress.GetProperty("checking").GetBoolean());
            Assert.True(await QueuedAsync());
            Assert.DoesNotContain(waiting, w => w!.Contains("Synthetic queued", StringComparison.Ordinal));

            // Checked under the licenses accepted now and still held: it needs an Admin.
            await connection.ExecuteAsync($"UPDATE release.dataset SET checked_under = ({BreakingB.Database.Queues.LicenseState}) WHERE id = 'synthetic-queued'");
            var after = await ReadAsync();
            Assert.Equal(progress.GetProperty("done").GetInt32() + 1, after.Progress.GetProperty("done").GetInt32());
            Assert.Equal(account.GetProperty("heldReleases").GetInt32() + 1, after.Account.GetProperty("heldReleases").GetInt32());
            Assert.Equal(account.GetProperty("openNotices").GetInt32(), after.Account.GetProperty("openNotices").GetInt32());
            Assert.False(await QueuedAsync());
            Assert.Contains("Synthetic queued is held.", after.Warnings);
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM release.notice WHERE dataset_id = 'synthetic-queued'; DELETE FROM release.release WHERE dataset_id = 'synthetic-queued'; DELETE FROM release.dataset WHERE id = 'synthetic-queued'");
        }

        async Task<(JsonElement Progress, JsonElement Account, List<string?> Warnings)> ReadAsync() => (
            await Ok(await _admin.Get($"{Admin}/setup/progress")),
            await Ok(await _admin.Get("/api/v1/account")),
            [.. (await Ok(await _admin.Get($"{Admin}/status"))).GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("text").GetString())]);

        async Task<bool> QueuedAsync() =>
            Assert.Single((await Ok(await _admin.Get($"{Admin}/releases?dataset=synthetic-queued"))).GetProperty("releases").EnumerateArray()).GetProperty("queued").GetBoolean();
    }

    // The bar tells a price list whose claims may still wait for edits or rules from one that can be priced (ADM-10, ENG-14).
    [Fact]
    [Trait("Req", "ADM-10")]
    [Trait("Req", "ENG-14")]
    public void A_price_list_whose_rules_are_still_loading_says_so()
    {
        BreakingB.Engine.SystemDates[] systems = [new("dmepos", ["dmepos"], []), new("opps", ["opps"], []), new("asc", ["asc"], [])];
        var reads = new Dictionary<string, IReadOnlyList<string>> { ["dmepos"] = ["dmepos"], ["opps"] = ["opps", "ioce", "opsf"], ["asc"] = ["asc", "ioce"] };
        var load = new LoadProgress(
            2, 2, 5, 40, 9, ("asc", "Synthetic"), false, true, [2025], 0, null, 2026, new Dictionary<string, int?> { ["asc"] = 2, ["ioce"] = 5, ["opsf"] = 9 });

        var bar = Endpoints.SetupProgress.Of(load, systems, new HashSet<string> { "dmepos", "opps" }, reads, _ => "retrying");

        Assert.Equal(
            [new("dmepos", "ready", null, null, false), new("opps", "ready", 9, null, true), new("asc", "loading", 2, null, false)],
            bar.Systems);
    }

    // Grafana's address is linked only over https, or on this computer, where Docker Compose publishes it (ADM-06).
    [Theory]
    [Trait("Req", "ADM-06")]
    [InlineData("https://grafana.example.com/", true)]
    [InlineData("http://127.0.0.1:3000/grafana/", true)]
    [InlineData("http://grafana.example.com/", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData(null, false)]
    public void Grafana_is_linked_over_https_or_on_this_computer(string? address, bool linked)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        (context.Request.Scheme, context.Request.Host) = ("http", new Microsoft.AspNetCore.Http.HostString("localhost", 8080));
        var settings = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection([new("Status:GrafanaUrl", address), new("Authentication:Mode", "Development")]).Build();

        var addresses = Endpoints.Addresses.Of(context, settings);

        Assert.Equal(linked ? address : null, addresses.Grafana?.AbsoluteUri);
        Assert.Equal("http://localhost:8080/api/v1", addresses.Api.AbsoluteUri);
        Assert.False(addresses.SignIn);
    }

    // PostgreSQL's address is shown only where a tool on this computer can reach it (ADM-06).
    [Theory]
    [Trait("Req", "ADM-06")]
    [InlineData("127.0.0.1:5432", true)]
    [InlineData("127.0.0.1:15433", true)]
    [InlineData("192.0.2.1:5432", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("postgres", false)]
    [InlineData(null, false)]
    public void The_database_address_is_given_only_on_this_computer(string? address, bool given)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        (context.Request.Scheme, context.Request.Host) = ("http", new Microsoft.AspNetCore.Http.HostString("localhost", 8080));
        var settings = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection([new("Status:Database", address)]).Build();
        Assert.Equal(given ? address : null, Endpoints.Addresses.Of(context, settings).Database);
    }

    // What the bar says once the load has ended: why each file is missing, and so whether anyone must do something (ADM-10).
    [Fact]
    [Trait("Req", "ADM-10")]
    public async Task A_dataset_without_prices_says_why()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        (string Id, string? Status, string? Reason, string Detail, bool File, string Expected)[] cases =
        [
            ("approval", "held", "approval", "It waits for approval.", true, "review"),
            ("asked", "held", "validation", "A check failed.", true, "saving"),
            ("failed", null, null, "", false, "unchecked"),
            ("kept", "held", "file", "It has no rows that are kept without a license.", true, "license"),
            ("license", "held", "license", "An Admin has not accepted its license.", false, "license"),
            ("none", null, null, "", false, "unpublished"),
            ("offline", "held", "file", "The website did not answer.", false, "retrying"),
            ("unreadable", "held", "file", "It could not be read.", true, "review"),
        ];
        await using var transaction = await connection.BeginTransactionAsync(Http.Cancel);
        foreach (var (id, status, reason, detail, file, _) in cases)
        {
            await connection.ExecuteAsync(
                "INSERT INTO release.dataset (id, title, loadable, may_retrieve, checked_at, failed_runs) VALUES ('why-' || @id, 'Why', true, true, now(), CASE WHEN @id = 'failed' THEN 1 ELSE 0 END)", new { id });
            if (status is null)
            {
                continue;
            }

            var release = await connection.QuerySingleAsync<Guid>(
                """
                INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
                VALUES ('why-' || @id, 'Why', 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/w.zip', @status, 'downloaded', @reason, @detail) RETURNING id
                """,
                new { id, status, reason, detail });
            if (file)
            {
                await connection.ExecuteAsync(
                    """
                    WITH terms AS (
                      INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
                      VALUES ('https://www.cms.gov/a', '2026-12-01', 'test', true, true, true, true, false) RETURNING id)
                    INSERT INTO release.artifact (release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
                    SELECT @release, 'w.zip', 'https://www.cms.gov/a', 'https://www.cms.gov/w.zip', repeat('a', 64), 1, 'download', id, now() FROM terms
                    """,
                    new { release });
            }

            if (id == "asked")
            {
                await connection.ExecuteAsync("INSERT INTO ops.release_command (release_id, action, requested_by) VALUES (@release, 'retry', 'test')", new { release });
            }
        }

        var why = await BreakingB.Admin.MissingPrices.ReadAsync(connection, new DateOnly(2026, 6, 1));
        Assert.Equal(cases.Select(c => (c.Id, c.Expected)), cases.Select(c => (c.Id, why["why-" + c.Id])));

        // What waits for a person is said before what comes by itself.
        Assert.Equal("license", BreakingB.Admin.MissingPrices.Of(["unpublished", "retrying", "license", "review"]));
        Assert.Equal("saving", BreakingB.Admin.MissingPrices.Of([]));
    }

    // Only an accepted license lets more of a file in: withdrawing one, or showing CPT content elsewhere, makes nothing wait (ENG-14).
    [Fact]
    [Trait("Req", "ENG-14")]
    [Trait("Req", "CPT-10")]
    public async Task Prices_wait_for_files_after_a_license_is_accepted_and_never_after_channels_change_or_one_is_withdrawn()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await AcceptDownloadAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title, loadable, may_retrieve, checked_at, checked_under) VALUES ('synthetic-waits', 'Synthetic waits', true, true, now(), 'before');
            INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
            VALUES ('synthetic-waits', 'Synthetic waits', 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/w.zip', 'held', 'discovered', 'license', 'An Admin has not accepted its license.');
            """);
        try
        {
            Assert.True(await WaitsAsync());
            await connection.ExecuteAsync($"UPDATE release.dataset SET checked_under = ({BreakingB.Database.Queues.LicenseState}) WHERE id = 'synthetic-waits'");
            Assert.False(await WaitsAsync());

            await Ok(await Put("/cpt/channels", new { web = true, rest = true }));
            Assert.False(await WaitsAsync());
            await Ok(await _admin.DeleteAsync(new Uri(Admin + "/cpt/acceptance", UriKind.Relative), Http.Cancel));
            Assert.False(await WaitsAsync());
            await AcceptDownloadAsync();
            Assert.True(await WaitsAsync());
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM release.release WHERE dataset_id = 'synthetic-waits'; DELETE FROM release.dataset WHERE id = 'synthetic-waits'");
        }

        Task<bool> WaitsAsync() => connection.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT FROM release.still_loading WHERE dataset_id = 'synthetic-waits')");
    }

    // Check for new files now: asked twice while one waits, it is one request; its outcome shows on the Status page (ADM-06).
    [Fact]
    [Trait("Req", "ADM-06")]
    public async Task A_check_for_new_files_is_asked_once_followed_and_audited()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        // Two sets of files of its own, whatever other tests added before.
        await connection.ExecuteAsync("INSERT INTO release.dataset (id, title) VALUES ('synthetic-check-1', 'Synthetic check 1'), ('synthetic-check-2', 'Synthetic check 2')");
        var asked = await _admin.Post(Admin + "/checks", new { });
        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);
        await _admin.Post(Admin + "/checks", new { });
        Assert.Equal(1, await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM ops.cpt_removal WHERE scope = 'check'"));
        var waiting = (await Ok(await _admin.Get(Admin + "/status"))).GetProperty("fileCheck");
        Assert.Equal(JsonValueKind.Null, waiting.GetProperty("finishedAt").ValueKind);
        // How far it is, in the order datasets are checked: one that failed has no time of its own, so it counts once a later one is done.
        var order = (await connection.QueryAsync<string>("SELECT id FROM release.dataset")).OrderBy(LoadProgress.OrderOf).ThenBy(id => id, StringComparer.Ordinal).ToList();
        Assert.Equal((0, order.Count, (string?)null), Progress(waiting));
        await connection.ExecuteAsync("UPDATE release.dataset SET failed_runs = 1 WHERE id = @first; UPDATE release.dataset SET checked_at = now() WHERE id = @second", new { first = order[0], second = order[1] });
        waiting = (await Ok(await _admin.Get(Admin + "/status"))).GetProperty("fileCheck");
        Assert.Equal((2, order.Count, await connection.ExecuteScalarAsync<string?>("SELECT title FROM release.dataset WHERE id = @id", new { id = order.ElementAtOrDefault(2) })), Progress(waiting));
        await connection.ExecuteAsync("UPDATE release.dataset SET failed_runs = 0 WHERE id = @first", new { first = order[0] });
        static (int, int, string?) Progress(JsonElement check) => check.GetProperty("progress") is var p
            ? (p.GetProperty("done").GetInt32(), p.GetProperty("total").GetInt32(), p.GetProperty("current").GetString()) : default;
        Assert.Contains((await Ok(await _admin.Get(Admin + "/audit"))).GetProperty("entries").EnumerateArray(), e => e.GetProperty("action").GetString() == "check for new files");
        Assert.Equal(HttpStatusCode.Forbidden, (await api.As("someone").Post(Admin + "/checks", new { })).StatusCode);

        await connection.ExecuteAsync("INSERT INTO release.cpt_removal_outcome (removal_id, detail) SELECT id, 'No new files.' FROM ops.cpt_removal WHERE scope = 'check'");
        Assert.Equal("No new files.", (await Ok(await _admin.Get(Admin + "/status"))).GetProperty("fileCheck").GetProperty("detail").GetString());
        await _admin.Post(Admin + "/checks", new { });
        Assert.Equal(2, await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM ops.cpt_removal WHERE scope = 'check'"));
    }

    // A license whose website did not answer during setup: once an hourly check has read it, every Admin is told (ADM-10).
    [Fact]
    [Trait("Req", "ADM-10")]
    [Trait("Req", "CPT-04")]
    public async Task A_license_first_read_after_setup_is_offered_to_admins_until_someone_accepts_it()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        async Task<int> OfferedAsync(HttpClient client) => (await Ok(await client.Get("/api/v1/account"))).GetProperty("licensesToAccept").GetInt32();
        var before = await OfferedAsync(_admin);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.license_text (sha256, source_url, body, license, first_read_at, last_read_at)
            VALUES (repeat('7', 64), 'https://license.example.com/late', 'Synthetic late license.', 'synthetic-late', now() + interval '1 day', now() + interval '1 day')
            """);
        Assert.Equal((before + 1, 0), (await OfferedAsync(_admin), await OfferedAsync(api.As("someone"))));
        await connection.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by, withdrawn_at, withdrawn_by)
            VALUES ('synthetic-late', 'use', repeat('7', 64), 'https://license.example.com/late', 'admin', now(), 'admin')
            """);
        Assert.Equal(before, await OfferedAsync(_admin));
    }

    [Fact]
    [Trait("Req", "ING-07")]
    [Trait("Req", "ING-14")]
    public async Task An_admins_account_counts_held_releases_and_open_notices_and_no_one_elses_does()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        async Task<(int Held, int Notices)> CountsAsync(HttpClient client)
        {
            var account = await Ok(await client.Get("/api/v1/account"));
            return (account.GetProperty("heldReleases").GetInt32(), account.GetProperty("openNotices").GetInt32());
        }

        // Other tests leave releases and notices behind, so this one counts only what it adds.
        await connection.ExecuteAsync("INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('synthetic-counted', 'Synthetic counted', true, true)");
        try
        {
            await connection.ExecuteAsync($"UPDATE release.dataset SET checked_at = now(), checked_under = ({BreakingB.Database.Queues.LicenseState})");
            var (held, notices) = await CountsAsync(_admin);
            await connection.ExecuteAsync(
                """
                INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
                  VALUES ('synthetic-counted', 'held', 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/c-held.zip', 'held', 'validated', 'approval', 'Needs approval.');
                INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, service_dates, publisher_date, published_at)
                  SELECT 'synthetic-counted', n, y, 'https://www.cms.gov/a', 'https://www.cms.gov/c-' || n || '.zip', 'published', daterange(make_date(y, 1, 1), make_date(y + 1, 1, 1)), '2025-11-02', now()
                  FROM (VALUES ('noted', 2026), ('dismissed', 2027)) r(n, y);
                INSERT INTO release.notice (kind, dataset_id, release_id, message)
                  SELECT CASE name WHEN 'held' THEN 'held' ELSE 'findings' END, dataset_id, id, 'Synthetic counted: ' || name FROM release.release WHERE dataset_id = 'synthetic-counted';
                INSERT INTO release.notice (kind, dataset_id, message) VALUES ('landing_page', 'synthetic-counted', 'Synthetic counted: the page did not answer.');
                """);
            // The held release once, not again for its notice; the page and both notes about large changes.
            Assert.Equal((held + 1, notices + 3), await CountsAsync(_admin));

            var dismissed = await connection.QuerySingleAsync<Guid>("SELECT id FROM release.release WHERE dataset_id = 'synthetic-counted' AND name = 'dismissed'");
            Assert.Equal(HttpStatusCode.Accepted, (await _admin.Post($"{Admin}/releases/{dismissed}/commands", new { action = "keep" })).StatusCode);
            Assert.Equal((held + 1, notices + 2), await CountsAsync(_admin));
            Assert.Equal((0, 0), await CountsAsync(api.As("someone")));
        }
        finally
        {
            await connection.ExecuteAsync(
                """
                DELETE FROM ops.release_command WHERE release_id IN (SELECT id FROM release.release WHERE dataset_id = 'synthetic-counted');
                DELETE FROM release.notice WHERE dataset_id = 'synthetic-counted';
                DELETE FROM release.release WHERE dataset_id = 'synthetic-counted';
                DELETE FROM release.dataset WHERE id = 'synthetic-counted';
                """);
        }
    }

    [Fact]
    [Trait("Req", "ING-21")]
    [Trait("Req", "CPT-09")]
    public async Task A_supplied_cms_file_is_queued_only_for_a_held_release_without_one()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        var (approval, listed) = await SeedReleasesAsync(connection);
        var held = await connection.QuerySingleAsync<Guid>(
            """
            INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
            VALUES ('ambulance', 'Synthetic unreachable', 2025, 'https://www.cms.gov/a', 'https://www.cms.gov/u.zip', 'held', 'discovered', 'file', 'Forbidden.') RETURNING id
            """);
        byte[] zip = [.. "PK\u0003\u0004"u8, .. new byte[100]];

        await Refused(await Supply(listed, zip), "Only a release held because its file");
        await Refused(await Supply(approval, zip), "Only a release held because its file");
        await Refused(await Supply(held, [.. "<!DOCTYPE html><p>Sign in</p>"u8]), "a web page was returned");

        // Without a CPT license, a file that may hold Level I content is never stored (CPT-09).
        await connection.ExecuteAsync("INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('part-b-drugs', 'Part B drugs', true, true) ON CONFLICT DO NOTHING");
        var drugs = await connection.QuerySingleAsync<Guid>(
            """
            INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
            VALUES ('part-b-drugs', 'Synthetic unreachable drugs', 2025, 'https://www.cms.gov/d', 'https://www.cms.gov/d.zip', 'held', 'discovered', 'file', 'Forbidden.') RETURNING id
            """);
        await Refused(await Supply(drugs, zip), "may hold CPT content");
        Assert.Equal(0, await connection.ExecuteScalarAsync<long>(
            "SELECT count(*) FROM ops.release_command WHERE release_id = @drugs", new { drugs }));
        var queued = await Supply(held, zip);

        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        Assert.Equal(
            ("import", "file.zip", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(zip))),
            await connection.QuerySingleAsync<(string, string, string)>(
                "SELECT c.action, i.file_name, i.sha256 FROM ops.release_command c JOIN ops.release_import i ON i.command_id = c.id WHERE c.release_id = @held",
                new { held }));
        Assert.Equal("Synthetic unreachable", await connection.ExecuteScalarAsync<string>("SELECT subject FROM ops.audit_entry WHERE action = 'import a file'"));
        var over = new ByteArrayContent([]);
        over.Headers.ContentLength = AdminEndpoints.ImportMostBytes + (1024 * 1024);
        Assert.Equal(
            HttpStatusCode.RequestEntityTooLarge,
            (await _admin.PostAsync(new Uri($"{Admin}/releases/{held}/import", UriKind.Relative), over, Http.Cancel)).StatusCode);
    }

    [Fact]
    [Trait("Req", "ADM-05")]
    [Trait("Req", "ING-17")]
    public async Task An_edited_source_definition_waits_for_an_admin_to_approve_or_reject_it()
    {
        var yaml = await (await _admin.Get($"{Admin}/sources/ambulance/definition")).Content.ReadAsStringAsync(Http.Cancel);
        var version = int.Parse(System.Text.RegularExpressions.Regex.Match(yaml, @"(?m)^version: (\d+)$").Groups[1].Value, CultureInfo.InvariantCulture);
        string Edit(int v) => yaml.Replace($"version: {version}\n", $"version: {v}\n", StringComparison.Ordinal);

        await Refused(await _admin.Post($"{Admin}/mappings", new { yaml = Edit(version) }), "must be above");
        await Refused(await _admin.Post($"{Admin}/mappings", new { yaml = "dataset: [" }), "not valid");
        var waiting = (await Ok(await _admin.Post($"{Admin}/mappings", new { yaml = Edit(version + 1) }))).GetProperty("waiting").EnumerateArray().Single();
        Assert.Equal(("ambulance", version + 1, "manual", "admin-one"), (waiting.GetProperty("dataset").GetString(), waiting.GetProperty("version").GetInt32(), waiting.GetProperty("origin").GetString(), waiting.GetProperty("createdBy").GetString()));
        var rejected = waiting.GetProperty("id").GetGuid();

        Assert.Empty((await Ok(await _admin.Post($"{Admin}/mappings/{rejected}/decision", new { action = "reject" }))).GetProperty("waiting").EnumerateArray());
        await Refused(await _admin.Post($"{Admin}/mappings/{rejected}/decision", new { action = "approve" }), "already decided");
        await Refused(await _admin.Post($"{Admin}/mappings/{rejected}/decision", new { action = "publish" }), "Approve or reject");

        var approved = (await Ok(await _admin.Post($"{Admin}/mappings", new { yaml = Edit(version + 1) }))).GetProperty("waiting").EnumerateArray().Single().GetProperty("id").GetGuid();

        // Tried first on a held release that has its file (ING-17); ingestion runs the trial.
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        var (withoutFile, _) = await SeedReleasesAsync(connection);
        var withFile = await connection.QuerySingleAsync<Guid>(
            """
            WITH terms AS (
              INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
              VALUES ('https://www.cms.gov/a', '2026-12-01', 'test', true, true, true, true, false) RETURNING id),
            release AS (
              INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
              VALUES ('ambulance', 'Synthetic layout', 2027, 'https://www.cms.gov/a', 'https://www.cms.gov/layout.zip', 'held', 'parsed', 'layout', 'Columns changed.')
              RETURNING id),
            artifact AS (
              INSERT INTO release.artifact (release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
              SELECT release.id, 'layout.zip', 'https://www.cms.gov/a', 'https://www.cms.gov/layout.zip', repeat('a', 64), 10, 'download', terms.id, now() FROM release, terms)
            SELECT id FROM release
            """);
        await Refused(await _admin.Post($"{Admin}/mappings/{approved}/trial", new { releaseId = withoutFile }), "has its file");
        var tried = (await Ok(await _admin.Post($"{Admin}/mappings/{approved}/trial", new { releaseId = withFile }))).GetProperty("waiting").EnumerateArray().Single();
        Assert.Equal(("Synthetic layout", JsonValueKind.Null), (tried.GetProperty("trialRelease").GetString(), tried.GetProperty("trialPassed").ValueKind));
        Assert.Equal("trial", await connection.ExecuteScalarAsync<string>("SELECT action FROM ops.release_command WHERE definition_id = @approved", new { approved }));

        await Ok(await _admin.Post($"{Admin}/mappings/{approved}/decision", new { action = "approve" }));
        var source = (await Ok(await _admin.Get($"{Admin}/sources"))).GetProperty("sources").EnumerateArray().Single(x => x.GetProperty("dataset").GetString() == "ambulance");
        Assert.Equal((version + 1, "manual", "admin-one"), (source.GetProperty("version").GetInt32(), source.GetProperty("origin").GetString(), source.GetProperty("approvedBy").GetString()));
        var audit = (await Ok(await _admin.Get($"{Admin}/audit"))).GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("action").GetString()).ToList();
        Assert.Contains("reject source definition", audit);
        Assert.Contains("approve source definition", audit);
        Assert.Contains("try source definition", audit);
    }

    [Fact]
    [Trait("Req", "ADM-07")]
    [Trait("Req", "IAM-06")]
    public async Task Without_entra_the_roles_cannot_be_listed_and_no_one_is_warned()
    {
        var roles = await Ok(await _admin.Get(Admin + "/roles"));
        Assert.False(string.IsNullOrEmpty(roles.GetProperty("unavailable").GetString()));
        Assert.Equal(JsonValueKind.Null, roles.GetProperty("hasAdmin").ValueKind);
        Assert.False((await Ok(await api.As("someone").Get("/api/v1/account"))).GetProperty("noAdmin").GetBoolean());
    }

    private async Task AcceptDownloadAsync(DateOnly? endsOn = null)
    {
        var page = await Ok(await _admin.Get(Admin + "/cpt"));
        await Ok(await Accept("download", LicenseSha, [.. page.GetProperty("statements").GetProperty("download").EnumerateArray().Select(s => s.GetString()!)], endsOn));
    }

    [Fact]
    [Trait("Req", "CPT-04")]
    [Trait("Req", "CPT-11")]
    [Trait("Req", "CPT-12")]
    public async Task The_checklist_accepts_every_fully_confirmed_license_at_once_and_asks_ingestion_to_load_what_they_add()
    {
        const string Contractor = "contractor-fees-first-coast";
        using var admin = api.As("admin-licenses", Roles.Admin);
        const string TermsSha = "3333333333333333333333333333333333333333333333333333333333333333";
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO release.license_text (sha256, source_url, body, first_read_at, last_read_at, license)
                VALUES (@TermsSha, 'https://contractor.example.com/terms', 'Synthetic contractor terms.', '2026-12-01T00:00:00Z', '2026-12-01T00:00:00Z', @Contractor)
                """,
                new { TermsSha, Contractor });
        }

        var page = await Ok(await admin.Get(Admin + "/licenses"));
        var items = page.GetProperty("licenses").EnumerateArray().ToDictionary(l => l.GetProperty("id").GetString()!);
        Assert.Equal(["ama", "ada", "nucc", Contractor], items.Keys.Take(4));
        Assert.All(items.Values, l => Assert.Equal(JsonValueKind.Null, l.GetProperty("held").ValueKind));
        Assert.Equal(JsonValueKind.Null, items[Contractor].GetProperty("requires").ValueKind);
        Choice Of(string id) => new(id, items[id].GetProperty("textSha256").GetString()!, [.. items[id].GetProperty("statements").EnumerateArray().Select(s => s.GetString()!)]);

        // Each statement, as shown; the text as shown. Nothing is accepted.
        await Refused(await Choose(admin, Of("ada") with { Confirmed = Of("ada").Confirmed[..1] }), "confirm each statement");
        await Refused(await Choose(admin, Of("ada") with { TextSha256 = new string('4', 64) }), "the text has changed");
        await Refused(await admin.Post(Admin + "/licenses/acceptances", new { choices = Array.Empty<Choice>() }), "Choose at least one");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post(Admin + "/licenses/acceptances", new { })).StatusCode);
        // The places and AI use sent with it are saved with it or not at all (CPT-05, CPT-10).
        await Refused(await admin.Post(Admin + "/licenses/acceptances", new { choices = new[] { Of("ama") }, channels = new { web = true }, aiUse = new[] { new { destination = "mcp", confirmed = "Yes" } } }), "Confirm the statement");
        await Refused(await admin.Post(Admin + "/licenses/acceptances", new { choices = Array.Empty<Choice>(), channels = new { web = true } }), "Accept the CPT license first");
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM ops.ai_attestation"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM ops.license_acceptance"));

        var accepted = await Ok(await Choose(admin, Of("ama"), Of("ada"), Of("nucc"), Of(Contractor)));
        Assert.All(accepted.GetProperty("licenses").EnumerateArray().Take(4), l => Assert.True(l.GetProperty("holds").GetBoolean(), l.GetProperty("id").GetString()));
        Assert.Equal(
            ["ada use", "ama download", $"{Contractor} use", "nucc use"],
            await QueryAsync<string>("SELECT license || ' ' || purpose FROM ops.license_acceptance WHERE withdrawn_at IS NULL ORDER BY license"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM release.dental_content WHERE enabled"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM release.taxonomy_content WHERE enabled"));
        // One request to load what they let in, whichever licenses were chosen together.
        Assert.Equal(1, await CountAsync(
            "SELECT count(*) FROM ops.cpt_removal WHERE scope = 'licenses' AND requested_by = (SELECT accepted_by FROM ops.license_acceptance WHERE license = 'ada' AND withdrawn_at IS NULL)"));

        // Under the license in force, places and AI use are saved alone, and nothing has to load again for them.
        var lines = (await Ok(await admin.Get(Admin + "/cpt"))).GetProperty("aiStatements");
        await Ok(await admin.Post(Admin + "/licenses/acceptances", new { choices = Array.Empty<Choice>(), channels = new { web = true, mcp = true }, aiUse = new[] { new { destination = "mcp", confirmed = lines.GetProperty("mcp").GetString() } } }));
        var serving = (await Ok(await admin.Get(Admin + "/cpt"))).GetProperty("serving");
        Assert.True(serving.GetProperty("web").GetBoolean() && serving.GetProperty("mcp").GetBoolean() && !serving.GetProperty("rest").GetBoolean());
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM ops.cpt_removal WHERE scope = 'licenses' AND requested_by = (SELECT accepted_by FROM ops.license_acceptance WHERE license = 'ada' AND withdrawn_at IS NULL)"));

        // Pricing takes the license as it stands at its next refresh, without waiting for a new bundle.
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        await CountAsync("INSERT INTO release.bundle (cause) VALUES ('synthetic license test') RETURNING id");
        await snapshots.RefreshAsync(Http.Cancel);
        Assert.True(snapshots.Current!.DentalContent);
        Assert.True(snapshots.Current!.TaxonomyContent);
        Assert.Contains(Contractor, snapshots.Current!.AcceptedTerms);
        Assert.Equal("download", (await Ok(await admin.Get(Admin + "/cpt"))).GetProperty("mode").GetString());

        // Withdrawing the ADA notice turns dental content off at once and asks ingestion to remove it.
        var withdrawn = await Ok(await admin.DeleteAsync(new Uri(Admin + "/licenses/ada/acceptance", UriKind.Relative), Http.Cancel));
        Assert.NotEqual(JsonValueKind.Null, withdrawn.GetProperty("dentalRemovalPending").ValueKind);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM release.dental_content WHERE enabled"));
        var bundle = snapshots.Current!.Bundle;
        await snapshots.RefreshAsync(Http.Cancel);
        Assert.Equal(bundle, snapshots.Current!.Bundle);
        Assert.False(snapshots.Current!.DentalContent);

        // Withdrawing the NUCC notice stops bulk jobs reading the taxonomy crosswalk at once and asks ingestion to remove it.
        await Ok(await admin.DeleteAsync(new Uri(Admin + "/licenses/nucc/acceptance", UriKind.Relative), Http.Cancel));
        await snapshots.RefreshAsync(Http.Cancel);
        Assert.False(snapshots.Current!.TaxonomyContent);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM ops.cpt_removal WHERE scope = 'taxonomy'"));
        await CountAsync("DELETE FROM release.bundle WHERE cause = 'synthetic license test' RETURNING id");
        await snapshots.RefreshAsync(Http.Cancel);

        // A contractor's terms stay in use without the AMA license: they alone let its files in (ADR 0050).
        await Ok(await admin.DeleteAsync(new Uri(Admin + "/licenses/ama/acceptance", UriKind.Relative), Http.Cancel));
        var terms = (await Ok(await admin.Get(Admin + "/licenses"))).GetProperty("licenses").EnumerateArray().Single(l => l.GetProperty("id").GetString() == Contractor);
        Assert.True(terms.GetProperty("holds").GetBoolean());

        // An older bundle, replayed and kept in the cache while the terms hold.
        var older = await CountAsync("INSERT INTO release.bundle (cause) VALUES ('synthetic replay test') RETURNING id");
        await CountAsync("INSERT INTO release.bundle (cause) VALUES ('synthetic replay test') RETURNING id");
        await snapshots.RefreshAsync(Http.Cancel);
        Assert.NotEqual(older, snapshots.Current!.Bundle);
        Assert.Contains(Contractor, (await snapshots.ForAsync(older, null)).AcceptedTerms);

        // Withdrawing them stops pricing with its fees at once, a replayed bundle's too, and asks ingestion to remove its files.
        await Ok(await admin.DeleteAsync(new Uri($"{Admin}/licenses/{Contractor}/acceptance", UriKind.Relative), Http.Cancel));
        await snapshots.RefreshAsync(Http.Cancel);
        Assert.DoesNotContain(Contractor, snapshots.Current!.AcceptedTerms);
        Assert.DoesNotContain(Contractor, (await snapshots.ForAsync(older, null)).AcceptedTerms);
        await CountAsync("DELETE FROM release.bundle WHERE cause = 'synthetic replay test' RETURNING id");
        await snapshots.RefreshAsync(Http.Cancel);
        Assert.Equal([Contractor], await QueryAsync<string>("SELECT dataset FROM ops.cpt_removal WHERE scope = 'contractor'"));
        await Refused(await admin.DeleteAsync(new Uri($"{Admin}/licenses/{Contractor}/acceptance", UriKind.Relative), Http.Cancel), "not accepted");
        Assert.Equal(
            ["ada accept license", "ada withdraw license", $"{Contractor} accept license", $"{Contractor} withdraw license"],
            await QueryAsync<string>($"SELECT subject || ' ' || action FROM ops.audit_entry WHERE subject IN ('ada', '{Contractor}') ORDER BY subject, id"));
    }

    [Fact]
    [Trait("Req", "ING-21")]
    [Trait("Req", "CPT-04")]
    public async Task A_license_cms_shows_for_one_datasets_files_is_accepted_on_its_own()
    {
        const string Dataset = "ioce";
        using var admin = api.As("admin-page-license", Roles.Admin);
        JsonElement Item(JsonElement page) => page.GetProperty("licenses").EnumerateArray().Single(l => l.GetProperty("id").GetString() == Dataset);

        // Listed from the definition, waiting until ingestion first reads the text CMS's license page shows.
        var waiting = Item(await Ok(await admin.Get(Admin + "/licenses")));
        Assert.Equal("Integrated Outpatient Code Editor data files: CMS's license", waiting.GetProperty("name").GetString());
        Assert.StartsWith("Breaking B reads this license", waiting.GetProperty("waiting").GetString(), StringComparison.Ordinal);

        const string TextSha = "6666666666666666666666666666666666666666666666666666666666666666";
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO release.license_text (sha256, source_url, body, first_read_at, last_read_at, license)
                VALUES (@TextSha, 'https://www.cms.gov/license/aha?file=/files/zip/synthetic.zip', 'Synthetic page license.', '2026-12-01T00:00:00Z', '2026-12-01T00:00:00Z', @Dataset)
                """,
                new { TextSha, Dataset });
        }

        // It needs no other license: without the AMA license its files load without their Level I rows.
        var shown = Item(await Ok(await admin.Get(Admin + "/licenses")));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, TextSha), (shown.GetProperty("requires").ValueKind, shown.GetProperty("waiting").ValueKind, shown.GetProperty("textSha256").GetString()));
        var statements = shown.GetProperty("statements").EnumerateArray().Select(s => s.GetString()!).ToArray();
        Assert.Equal(DatasetLicenseStatements.All, statements);
        Assert.True(Item(await Ok(await Choose(admin, new Choice(Dataset, TextSha, statements))))!.GetProperty("holds").GetBoolean());
        Assert.Equal([$"{Dataset} use"], await QueryAsync<string>($"SELECT license || ' ' || purpose FROM ops.license_acceptance WHERE withdrawn_at IS NULL AND license = '{Dataset}'"));

        // A new text from CMS must be accepted again; withdrawing asks ingestion to remove the files' Level I rows.
        await CountAsync($"UPDATE release.license_text SET last_read_at = '2026-12-01T00:00:00Z' WHERE license = '{Dataset}' RETURNING 1");
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync(
                "INSERT INTO release.license_text (sha256, source_url, body, license) VALUES (@sha, 'https://www.cms.gov/license/aha', 'Changed synthetic page license.', @Dataset)",
                new { sha = new string('7', 64), Dataset });
        }

        Assert.StartsWith("CMS changed the license text", Item(await Ok(await admin.Get(Admin + "/licenses"))).GetProperty("withdrawn").GetString(), StringComparison.Ordinal);
        await Ok(await admin.DeleteAsync(new Uri($"{Admin}/licenses/{Dataset}/acceptance", UriKind.Relative), Http.Cancel));
        Assert.Equal([Dataset], await QueryAsync<string>($"SELECT dataset FROM ops.cpt_removal WHERE scope = 'contractor' AND dataset = '{Dataset}'"));
    }

    [Fact]
    [Trait("Req", "CPT-11")]
    public async Task Only_the_notice_this_version_shows_turns_dental_content_on()
    {
        // A migration writes the notice's checksum into the view; a changed notice fails here until another one does.
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            "INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @other, 'x', 'admin-one')",
            new { other = new string('5', 64) });
        Assert.False(await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.dental_content"));
        await connection.ExecuteAsync(
            """
            UPDATE ops.license_acceptance SET withdrawn_at = now(), withdrawn_by = 'admin-one' WHERE license = 'ada';
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @Sha256, 'x', 'admin-one');
            """,
            new { DentalNotice.Sha256 });
        Assert.True(await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.dental_content"));
    }

    [Fact]
    [Trait("Req", "EDI-01")]
    public async Task Only_the_notice_this_version_shows_turns_taxonomy_content_on()
    {
        // A migration writes the notice's checksum into the view; a changed notice fails here until another one does.
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            "INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('nucc', 'use', @other, 'x', 'admin-one')",
            new { other = new string('5', 64) });
        Assert.False(await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.taxonomy_content"));
        await connection.ExecuteAsync(
            """
            UPDATE ops.license_acceptance SET withdrawn_at = now(), withdrawn_by = 'admin-one' WHERE license = 'nucc';
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('nucc', 'use', @Sha256, 'x', 'admin-one');
            """,
            new { TaxonomyNotice.Sha256 });
        Assert.True(await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.taxonomy_content"));
    }

    // Admins who accept at once take turns: the first one's choices are saved whole, and the other is told, with nothing
    // of theirs saved. A use confirmed later is never blocked by one left from before (CPT-04, CPT-05).
    [Fact]
    [Trait("Req", "CPT-04")]
    [Trait("Req", "CPT-05")]
    public async Task Two_admins_who_accept_the_license_at_once_take_turns()
    {
        using var one = api.As("admin-turn-one", Roles.Admin);
        using var two = api.As("admin-turn-two", Roles.Admin);
        var ama = (await Ok(await one.Get(Admin + "/licenses"))).GetProperty("licenses").EnumerateArray().Single(l => l.GetProperty("id").GetString() == "ama");
        var choice = new Choice("ama", ama.GetProperty("textSha256").GetString()!, [.. ama.GetProperty("statements").EnumerateArray().Select(s => s.GetString()!)]);
        var lines = (await Ok(await one.Get(Admin + "/cpt"))).GetProperty("aiStatements");
        Task<HttpResponseMessage> Send(HttpClient admin, string use) => admin.Post(
            Admin + "/licenses/acceptances", new { choices = new[] { choice }, channels = new { web = true }, aiUse = new[] { new { destination = use, confirmed = lines.GetProperty(use).GetString() } } });
        for (var i = 0; i < 6; i++)
        {
            await one.DeleteAsync(new Uri(Admin + "/licenses/ama/acceptance", UriKind.Relative), Http.Cancel);
            var answers = await Task.WhenAll(Send(one, "mcp"), Send(two, "foundry"));
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], answers.Select(a => a.StatusCode).Order());
            await Refused(answers.Single(a => a.StatusCode != HttpStatusCode.OK), "another Admin has accepted it since you opened this page");
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM ops.license_acceptance WHERE license = 'ama' AND withdrawn_at IS NULL"));
            var use = answers[0].StatusCode == HttpStatusCode.OK ? "mcp" : "foundry";
            Assert.Equal([use], await QueryAsync<string>("SELECT t.destination FROM ops.ai_attestation t JOIN ops.license_acceptance a ON a.id = t.acceptance_id WHERE t.withdrawn_at IS NULL AND a.withdrawn_at IS NULL"));
        }

        // One that a withdrawn acceptance left behind.
        await CountAsync("UPDATE ops.ai_attestation SET withdrawn_at = now(), withdrawn_by = 'test' WHERE withdrawn_at IS NULL RETURNING 1::bigint");
        await CountAsync("INSERT INTO ops.ai_attestation (acceptance_id, destination, statement, accepted_by) SELECT id, 'mcp', 'x', 'test' FROM ops.license_acceptance WHERE license = 'ama' AND withdrawn_at IS NOT NULL ORDER BY withdrawn_at LIMIT 1 RETURNING 1::bigint");
        await Ok(await one.Post(Admin + "/cpt/ai", new { destination = "mcp", confirmed = lines.GetProperty("mcp").GetString() }));
        Assert.Equal(["mcp"], (await Ok(await one.Get(Admin + "/cpt"))).GetProperty("ai").EnumerateArray().Select(a => a.GetProperty("destination").GetString()));
        await one.DeleteAsync(new Uri(Admin + "/licenses/ama/acceptance", UriKind.Relative), Http.Cancel);
    }

    private sealed record Choice(string License, string TextSha256, string[] Confirmed);

    private static Task<HttpResponseMessage> Choose(HttpClient admin, params Choice[] choices) => admin.Post(Admin + "/licenses/acceptances", new { choices });

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        return await connection.ExecuteScalarAsync<long>(sql);
    }

    private async Task<List<string>> QueryAsync<T>(string sql)
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        return [.. (await connection.QueryAsync<T>(sql)).Select(v => v!.ToString()!)];
    }

    private async Task AcceptUploadAsync()
    {
        var page = await Ok(await _admin.Get(Admin + "/cpt"));
        await Ok(await Accept("upload", LicenseSha, [.. page.GetProperty("statements").GetProperty("upload").EnumerateArray().Select(s => s.GetString()!)]));
    }

    private Task<HttpResponseMessage> Accept(string mode, string sha256, string[] confirmed, DateOnly? endsOn = null) =>
        _admin.Post(Admin + "/cpt/acceptance", new { mode, textSha256 = sha256, confirmed, endsOn });

    private Task<HttpResponseMessage> Put(string path, object body) =>
        _admin.PutAsJsonAsync(new Uri(Admin + path, UriKind.Relative), body, ApiFactory.Json, Http.Cancel);

    private async Task<HttpResponseMessage> Supply(Guid release, byte[] file)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(file), "file", "file.zip");
        return await _admin.PostAsync(new Uri($"{Admin}/releases/{release}/import", UriKind.Relative), form, Http.Cancel);
    }

    private async Task<HttpResponseMessage> Upload(string file, int editionYear)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(file)), "file", "descriptions.csv");
        form.Add(new StringContent(editionYear.ToString(CultureInfo.InvariantCulture)), "editionYear");
        return await _admin.PostAsync(new Uri(AdminEndpoints.UploadPath, UriKind.Relative), form, Http.Cancel);
    }

    // Codes in the Level I shape, built here so no file holds one: four digits and a letter no AMA format uses. Synthetic.
    private static string File(int codes)
    {
        var file = new StringBuilder("code,type,description\n");
        for (var i = 1; i <= codes; i++)
        {
            var code = Code(i);
            file.Append(CultureInfo.InvariantCulture, $"{code},long,Synthetic long description {i}\n{code},short,Synthetic {i}\n");
        }

        return file.ToString();
    }

    private static string Code(int n) => n.ToString("D4", CultureInfo.InvariantCulture) + "Z";

    private static async Task<(Guid Held, Guid Listed)> SeedReleasesAsync(Npgsql.NpgsqlConnection connection)
    {
        await connection.ExecuteAsync("INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('ambulance', 'Ambulance fee schedule', true, true) ON CONFLICT DO NOTHING");
        var held = await connection.QuerySingleAsync<Guid>(
            """
            INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
            VALUES ('ambulance', 'Synthetic held', 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/held.zip', 'held', 'validated', 'approval', 'Needs approval.')
            ON CONFLICT (dataset_id, name, revision) DO UPDATE SET name = excluded.name RETURNING id
            """);
        var listed = await connection.QuerySingleAsync<Guid>(
            """
            INSERT INTO release.release (dataset_id, name, year, landing_url, link) VALUES ('ambulance', 'Synthetic listed', 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/l.zip')
            ON CONFLICT (dataset_id, name, revision) DO UPDATE SET name = excluded.name RETURNING id
            """);
        return (held, listed);
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Http.Cancel);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task Refused(HttpResponseMessage response, string reason)
    {
        var body = await response.JsonAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(reason, body.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-07")]
    public async Task A_webhook_address_is_written_once_and_shown_audited_and_exported_only_by_its_host()
    {
        const string Secret = "T000-secret-part";
        foreach (var address in new[] { "http://hooks.example.com/x", "https://localhost/x", "https://10.0.0.1/x", "https://hooks.example.com:8443/x", "https://user@hooks.example.com/x", "https://hooks/x" })
        {
            await Refused(await _admin.Post(Admin + "/webhooks", new { address }), "");
        }

        await Refused(await _admin.Post(Admin + "/webhooks", new { address = "https://[2001:db8::1]/x" }), "Use a host name or an IPv4 address.");
        await Refused(await _admin.Post(Admin + "/webhooks", new { address = "https://198.51.100.7/x" }), "Use a public address");

        var added = await Ok(await _admin.Post(Admin + "/webhooks", new { address = $"https://hooks.example.com/services/{Secret}" }));
        var webhook = added.GetProperty("webhooks")[0];
        Assert.Equal("https://hooks.example.com/…", webhook.GetProperty("address").GetString());

        var test = await Ok(await _admin.Post($"{Admin}/webhooks/{webhook.GetProperty("id").GetGuid()}/test", new { }));
        Assert.True(test.GetProperty("delivered").GetBoolean());
        var (to, sent) = Assert.Single(api.Hooks.Sent);
        Assert.EndsWith(Secret, to.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal("test", sent.GetProperty("type").GetString());

        Assert.Equal(HttpStatusCode.OK, (await _admin.DeleteAsync(new Uri($"{Admin}/webhooks/{webhook.GetProperty("id").GetGuid()}", UriKind.Relative), Http.Cancel)).StatusCode);
        var audit = await (await _admin.Get(Admin + "/audit")).Content.ReadAsStringAsync(Http.Cancel);
        var export = await (await _admin.Get(Admin + "/settings/export")).Content.ReadAsStringAsync(Http.Cancel);
        Assert.Contains("remove webhook", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, audit, StringComparison.Ordinal);
        Assert.DoesNotContain("hooks.example.com", export, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SEC-06")]
    public void Webhooks_reach_public_addresses()
    {
        // Built from numbers: committed files never hold a public address as text (the personal-information guard).
        Assert.True(PublicAddress.Is(new System.Net.IPAddress([8, 8, 8, 8])));
        Assert.True(PublicAddress.Is(new System.Net.IPAddress([0x26, 0x06, 0x47, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x11, 0x11])));
    }

    [Theory]
    [Trait("Req", "SEC-06")]
    [InlineData("10.1.2.3")]
    [InlineData("100.64.0.1")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("172.20.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("198.51.100.7")]
    [InlineData("::1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("fd00::1")]
    [InlineData("fe80::1")]
    public void Webhooks_never_reach_other_addresses(string address) =>
        Assert.False(PublicAddress.Is(System.Net.IPAddress.Parse(address)));

    public sealed class Factory : ApiFactory
    {
        public Recorder Hooks { get; } = new();

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(s => s.AddSingleton(new WebhookSender(Hooks)));
        }
    }

    /// <summary>Records what a webhook would have received, and answers 204.</summary>
    public sealed class Recorder : HttpMessageHandler
    {
        public List<(Uri To, JsonElement Body)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent.Add((request.RequestUri!, JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement.Clone()));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}

/// <summary>First-run setup (ADM-10): until an Admin finishes it, only administration, the account and About answer.</summary>
public sealed class SetupTests(SetupTests.Factory api) : IClassFixture<SetupTests.Factory>
{
    [Fact]
    [Trait("Req", "ADM-10")]
    public async Task Breaking_b_waits_for_an_admin_to_finish_setup()
    {
        using var user = api.As("someone");
        using var admin = api.As("admin-one", Roles.Admin);

        var blocked = await user.Get("/api/v1/glossary");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
        Assert.Equal("/problems/setup-required", (await blocked.JsonAsync()).GetProperty("type").GetString());
        Assert.False((await (await user.Get("/api/v1/account")).JsonAsync()).GetProperty("setupComplete").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await user.Get("/api/about")).StatusCode);
        Assert.Contains(
            (await (await admin.Get("/api/v1/admin/status")).JsonAsync()).GetProperty("warnings").EnumerateArray(),
            w => w.GetProperty("kind").GetString() == "setup");

        Assert.Equal(HttpStatusCode.Forbidden, (await user.Post("/api/v1/admin/setup", new { cptMode = "none" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post("/api/v1/admin/setup", new { cptMode = "download" })).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await user.Get("/api/v1/glossary")).StatusCode);

        // Setup is saved whole or not at all: a refused AI line leaves no license accepted.
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync(
                "INSERT INTO release.license_text (sha256, source_url, body) VALUES (repeat('4', 64), 'https://www.cms.gov/l', 'Synthetic license text.') ON CONFLICT DO NOTHING");
            var setup = await (await admin.Get("/api/v1/admin/setup")).JsonAsync();
            string[] statements = [.. setup.GetProperty("cpt").GetProperty("statements").GetProperty("download").EnumerateArray().Select(x => x.GetString()!)];
            var acceptance = new { mode = "download", textSha256 = new string('4', 64), confirmed = statements };
            var refused = await admin.Post(
                "/api/v1/admin/setup", new { cptMode = "download", acceptance, aiUse = new[] { new { destination = "foundry", confirmed = "Not the statement." } } });
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.license_acceptance"));
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post("/api/v1/admin/setup", new { cptMode = "none", webhook = "http://hooks.example.com/x" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post("/api/v1/admin/setup", new { cptMode = "none", ai = new { enabled = false, webLookup = true } })).StatusCode);
        }

        // Two Admins finishing at once: one wins, the other is refused, and nothing is saved twice.
        var both = await Task.WhenAll(
            admin.Post("/api/v1/admin/setup", new { cptMode = "none", ingestion = new { checkEvery = "2.00:00:00" }, webhook = "https://hooks.example.com/notices" }),
            admin.Post("/api/v1/admin/setup", new { cptMode = "none", ingestion = new { checkEvery = "2.00:00:00" }, webhook = "https://hooks.example.com/notices" }));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], both.Select(r => r.StatusCode).Order());
        var finished = both.Single(r => r.StatusCode == HttpStatusCode.OK);
        var body = await finished.JsonAsync();
        Assert.True(body.GetProperty("complete").GetBoolean());
        Assert.Equal("admin-one", body.GetProperty("completedBy").GetString());
        Assert.Equal("2.00:00:00", body.GetProperty("ingestion").GetProperty("checkEvery").GetString());
        Assert.Equal(HttpStatusCode.OK, (await user.Get("/api/v1/glossary")).StatusCode);
        Assert.Single((await (await admin.Get("/api/v1/admin/webhooks")).JsonAsync()).GetProperty("webhooks").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post("/api/v1/admin/setup", new { cptMode = "none" })).StatusCode);
    }

    public sealed class Factory : ApiFactory
    {
        protected override bool SetUp => false;
    }
}
