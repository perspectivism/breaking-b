using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BreakingB.Identity;
using BreakingB.Pricing;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;

namespace BreakingB.Api.Tests;

/// <summary>
/// The published contract (API-01, API-02, API-05, MCP-04): the OpenAPI document, the MCP tool schemas and an
/// executed example of every endpoint and tool, compared with the copies in docs/reference. With
/// BREAKINGB_WRITE_CONTRACTS=1, as <c>make docs</c> sets it, the test writes them instead. The examples run on
/// <see cref="TestWorld"/>'s synthetic data, so their amounts are not Medicare's.
/// </summary>
public sealed partial class ContractTests(ContractTests.Factory api) : IClassFixture<ContractTests.Factory>
{
    private static readonly string[] AcrossJuly = ["2026-05-01", "2026-08-01"];
    private static readonly string[] CodeField = ["code"];
    private static readonly string[] RateField = ["rate"];
    private static readonly string[] FirstStep = ["S1"];
    private static readonly string[] LineOne = ["1"];
    private static readonly string[] NewEquipment = ["NU"];
    private static readonly string[] MovedPages = ["https://www.cms.gov/medicare/payment/fee-schedules/ambulance"];

    private static readonly bool Write = Environment.GetEnvironmentVariable("BREAKINGB_WRITE_CONTRACTS") == "1";

    private static readonly JsonSerializerOptions Indented = new(ApiFactory.Json) { WriteIndented = true };

    private static readonly object Cane80 = new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip }, charge = "80.00" };

    private static readonly string Unlisted = 20.ToString("D5", CultureInfo.InvariantCulture);

    private static readonly object DrugLate = new { id = "1", code = Drug, dateOfService = "2026-12-10", units = 3 };

    [Fact]
    [Trait("Req", "API-01")]
    [Trait("Req", "API-05")]
    public async Task OpenApi_document_is_the_committed_one()
    {
        var document = await (await api.As("contract-reader").Get("/openapi/v1.json")).JsonAsync();
        Compare("docs/reference/openapi.json", JsonNode.Parse(document.GetRawText())!);
    }

    [Fact]
    [Trait("Req", "MCP-04")]
    [Trait("Req", "API-05")]
    public async Task Mcp_tool_schemas_are_the_committed_ones()
    {
        await using var client = await ConnectAsync();
        var tools = await client.ListToolsAsync(cancellationToken: Http.Cancel);
        var schemas = new JsonArray([.. tools.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => JsonSerializer.SerializeToNode(t.ProtocolTool, ApiFactory.Json))]);
        Compare("docs/reference/mcp-tools.json", schemas);
    }

    [Fact]
    [Trait("Req", "API-02")]
    [Trait("Req", "MCP-05")]
    public async Task Every_endpoint_and_tool_has_an_executed_example()
    {
        using var rest = api.As("example-user");
        using var admin = api.As("example-admin", Roles.Admin);
        var examples = new JsonArray();
        var ids = new Ids();

        Task<JsonNode> RestAsync(string name, HttpMethod method, string path, object? body = null) => SendAsync(rest, name, method, path, body);

        async Task<JsonNode> SendAsync(HttpClient client, string name, HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            if (body is string file)
            {
                // A file sent as the body itself, as a bulk upload is.
                request.Content = new StringContent(file, System.Text.Encoding.UTF8, "text/csv");
            }
            else if (body is not null)
            {
                request.Content = JsonContent.Create(body, options: ApiFactory.Json);
            }

            var response = await client.SendAsync(request, Http.Cancel);
            var text = await response.Content.ReadAsStringAsync(Http.Cancel);
            var json = response.Content.Headers.ContentType?.MediaType is "application/json" or "application/problem+json";
            var result = text.Length == 0 ? null : json ? JsonNode.Parse(text) : JsonValue.Create(text);
            var headers = new JsonObject();
            foreach (var header in new[] { "Location", "Retry-After" })
            {
                if (response.Headers.TryGetValues(header, out var values))
                {
                    headers[header] = string.Join(',', values);
                }
            }

            examples.Add(ids.Normalize(new JsonObject
            {
                ["name"] = name,
                ["channel"] = "rest",
                ["request"] = new JsonObject { ["method"] = method.Method, ["path"] = path, ["body"] = body is null ? null : JsonSerializer.SerializeToNode(body, ApiFactory.Json) },
                ["response"] = new JsonObject { ["status"] = (int)response.StatusCode, ["headers"] = headers, ["body"] = result?.DeepClone() },
            }));
            return result!;
        }

        await RestAsync("Search codes", HttpMethod.Post, "/api/v1/codes/search", new { q = "folding walker", date = "2026-05-01" });
        await RestAsync("Search modifiers", HttpMethod.Post, "/api/v1/modifiers/search", new { q = "new equipment", date = "2026-05-01" });
        await RestAsync("Required inputs", HttpMethod.Post, "/api/v1/required-inputs", new { lines = new[] { new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01" } } });
        await RestAsync("Price a line, with charge review", HttpMethod.Post, "/api/v1/price", new { lines = new[] { Cane80 } });
        var unpriced = await RestAsync("A line that cannot be priced", HttpMethod.Post, "/api/v1/price", new { lines = new[] { DrugLate } });
        var offered = unpriced["nextSteps"]!.AsArray().First(s => (string?)s!["action"] == "referenceDate")!["value"]!.GetValue<string>();
        await RestAsync("Price as of the offered reference date", HttpMethod.Post, "/api/v1/price", new { lines = new[] { DrugLate }, referenceDates = new[] { new { lines = LineOne, date = offered } } });
        await RestAsync("Compare two dates", HttpMethod.Post, "/api/v1/price", new { lines = new[] { Cane80 }, compareDates = AcrossJuly });
        await RestAsync("Price over a date range", HttpMethod.Post, "/api/v1/price", new { lines = new[] { Cane80 }, dateRange = new { from = "2026-01-01", to = "2026-12-31" } });
        await RestAsync("Evaluate policy", HttpMethod.Post, "/api/v1/policy-evaluation", new { lines = new[] { Cane80 } });
        await RestAsync("Explain a price", HttpMethod.Post, "/api/v1/explanations", new { lines = new[] { Cane80 }, bundleId = "1" });
        await RestAsync("Glossary", HttpMethod.Get, "/api/v1/glossary?term=GPCI");
        await RestAsync("Datasets", HttpMethod.Get, "/api/v1/datasets");
        await RestAsync("Catalog", HttpMethod.Get, "/api/v1/catalog?dataset=ambulance&year=2026");
        var load = await RestAsync("Request a load", HttpMethod.Post, "/api/v1/catalog/loads", new { releaseIds = new[] { Factory.Listed } });
        await RestAsync("Follow a load", HttpMethod.Get, $"/api/v1/catalog/loads/{load["id"]}");
        await RestAsync("Source of a file", HttpMethod.Get, $"/api/v1/sources/{Factory.Artifact}");
        await RestAsync("Archived copy of a file this instance has not archived", HttpMethod.Get, $"/api/v1/sources/{Factory.Artifact}/file");
        await RestAsync("Resolve a ZIP code", HttpMethod.Post, "/api/v1/locations/resolve", new { zip = Zip, date = "2026-05-01" });
        // The synthetic county crosswalk is in the bundle with ZIP code areas.
        var snapshots = api.Services.GetRequiredService<Snapshots>();
        snapshots.Use(ForZipAreas);
        await RestAsync("Find a county", HttpMethod.Post, "/api/v1/counties/search", new { q = "somewhere xx", date = "2026-05-01" });
        snapshots.Use(TestWorld.Snapshot);
        await RestAsync("Find a hospital", HttpMethod.Post, "/api/v1/hospitals/search", new { q = "synthetic general", date = "2026-05-01" });
        await RestAsync("A ZIP code CMS does not list", HttpMethod.Post, "/api/v1/locations/resolve", new { zip = Unlisted, date = "2026-05-01" });
        await RestAsync("Rule coverage", HttpMethod.Get, "/api/v1/rule-coverage?paymentSystem=ambulance");
        await RestAsync("CPT content status", HttpMethod.Get, "/api/v1/cpt-status");
        await RestAsync("Connecting an AI assistant", HttpMethod.Get, "/api/v1/mcp-connection");
        await RestAsync("The signed-in account", HttpMethod.Get, "/api/v1/account");
        await RestAsync("About this build", HttpMethod.Get, "/api/about");

        // Bulk jobs (BULK-01, BULK-11), on a SYNTHETIC CSV batch, priced by a worker in between.
        const string Jobs = "/api/v1/jobs";
        var batch = $"claim,code,modifier,units,date,zip,charge\nTESTCLAIM1,{Drug},,3,2026-08-01,,45\nTESTCLAIM2,{Cane},NU,1,2026-05-01,{Zip},80\n";
        var priced = await RestAsync("Upload a CSV batch and price all", HttpMethod.Post, $"{Jobs}?priceAll=true", batch);
        var job = $"{Jobs}/{priced["id"]}";
        await RestAsync("Follow a job", HttpMethod.Get, job);
        await api.RunJobsAsync();
        await RestAsync("Your jobs", HttpMethod.Get, Jobs);
        await RestAsync("A job's summary", HttpMethod.Get, $"{job}/summary");
        await RestAsync("A page of results", HttpMethod.Get, $"{job}/results?count=1");
        await RestAsync("Results as CSV", HttpMethod.Get, $"{job}/results.csv");
        await RestAsync("Summary as CSV", HttpMethod.Get, $"{job}/summary.csv");
        await RestAsync("Results as JSON", HttpMethod.Get, $"{job}/results.json");
        await RestAsync("Results as NDJSON", HttpMethod.Get, $"{job}/results.ndjson");
        var review = await RestAsync("Upload for review", HttpMethod.Post, Jobs, $"claim,code,units,date\nTESTCLAIM3,{Cane},1,2026-05-01\n");
        var reviewed = $"{Jobs}/{review["id"]}";
        await RestAsync("Claims waiting for review", HttpMethod.Get, $"{reviewed}/claims?flagged=true");
        await RestAsync("Save review edits and price all", HttpMethod.Patch, reviewed, new
        {
            claims = new[] { new { claim = 1, lines = new[] { new { line = 1, fields = new { code = Cane, modifiers = NewEquipment, units = "1", dateOfService = "2026-05-01", zip = Zip } } } } },
            priceAll = true,
        });
        await RestAsync("Delete a job", HttpMethod.Delete, reviewed);

        // Administration, with the web app's token (ADR 0011). The CPT upload has no example: a valid file holds CPT codes.
        Task<JsonNode> AdminAsync(string name, HttpMethod method, string path, object? body = null) => SendAsync(admin, name, method, path, body);
        const string Admin = "/api/v1/admin";
        await AdminAsync("First-run setup", HttpMethod.Get, $"{Admin}/setup");
        await AdminAsync("Finish setup when it is finished", HttpMethod.Post, $"{Admin}/setup", new { cptMode = "none" });
        await AdminAsync("Instance status", HttpMethod.Get, $"{Admin}/status");
        await AdminAsync("Job health", HttpMethod.Get, $"{Admin}/jobs");
        await AdminAsync("Settings", HttpMethod.Get, $"{Admin}/settings");
        await AdminAsync("Save a settings section", HttpMethod.Put, $"{Admin}/settings/retention", new { bulkJobHours = 48 });
        var exported = await AdminAsync("Export settings", HttpMethod.Get, $"{Admin}/settings/export");
        await AdminAsync("Import settings", HttpMethod.Post, $"{Admin}/settings/import", exported);
        await AdminAsync("Releases of a dataset", HttpMethod.Get, $"{Admin}/releases?dataset=ambulance");
        await AdminAsync("Reject a held release", HttpMethod.Post, $"{Admin}/releases/{Factory.Held}/commands", new { action = "reject" });
        await AdminAsync("Role holders", HttpMethod.Get, $"{Admin}/roles");
        await AdminAsync("Source definitions", HttpMethod.Get, $"{Admin}/sources");
        await AdminAsync("Move a dataset's landing page", HttpMethod.Put, $"{Admin}/sources/ambulance/landing-pages", new { landingPages = MovedPages });
        var definition = (await AdminAsync("A source definition", HttpMethod.Get, $"{Admin}/sources/hpsa-primary-care/definition")).GetValue<string>();
        var edited = await AdminAsync("Save an edited source definition", HttpMethod.Post, $"{Admin}/mappings", new
        {
            yaml = definition.Replace("version: 1\n", "version: 2\n", StringComparison.Ordinal),
        });
        await AdminAsync("Source definitions waiting for an Admin", HttpMethod.Get, $"{Admin}/mappings");
        await AdminAsync("Approve a source definition", HttpMethod.Post, $"{Admin}/mappings/{edited["waiting"]![0]!["id"]!.GetValue<string>()}/decision", new { action = "approve" });
        var hooks = await AdminAsync("Register a webhook", HttpMethod.Post, $"{Admin}/webhooks", new { address = "https://hooks.example.com/services/T000/B000/synthetic" });
        var hook = hooks["webhooks"]![0]!["id"]!.GetValue<string>();
        await AdminAsync("Webhooks", HttpMethod.Get, $"{Admin}/webhooks");
        await AdminAsync("Send a test event", HttpMethod.Post, $"{Admin}/webhooks/{hook}/test");
        await AdminAsync("Remove a webhook", HttpMethod.Delete, $"{Admin}/webhooks/{hook}");
        var cpt = await AdminAsync("CPT content", HttpMethod.Get, $"{Admin}/cpt");
        await AdminAsync("Accept the license for CMS files", HttpMethod.Post, $"{Admin}/cpt/acceptance", new
        {
            mode = "download",
            textSha256 = cpt["license"]!["sha256"]!.GetValue<string>(),
            confirmed = cpt["statements"]!["download"]!.DeepClone(),
        });
        await AdminAsync("Choose the channels", HttpMethod.Put, $"{Admin}/cpt/channels", new { web = true, rest = true });
        await AdminAsync("Allow CPT content to go to Foundry", HttpMethod.Post, $"{Admin}/cpt/ai", new { destination = "foundry", confirmed = cpt["aiStatements"]!["foundry"]!.GetValue<string>() });
        await AdminAsync("Withdraw it", HttpMethod.Delete, $"{Admin}/cpt/ai/foundry");
        await AdminAsync("Withdraw the license", HttpMethod.Delete, $"{Admin}/cpt/acceptance");
        await AdminAsync("Remove all CPT content", HttpMethod.Post, $"{Admin}/cpt/removal", new { confirmation = "remove all CPT content" });
        await AdminAsync("Audit log", HttpMethod.Get, $"{Admin}/audit");

        // Ask about this price (AI-01), with AI on and synthetic model replies; the second needs no estimate (WS-05).
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await BreakingB.Admin.Settings.SaveAsync(connection, BreakingB.Admin.AiSettings.Key, new BreakingB.Admin.AiSettings { Enabled = true }, "example-admin");
        }

        api.Foundry.Answer(new
        {
            answer = new[] { new { text = "The cane is priced from the DMEPOS fee schedule for new equipment.", kind = "fact", citations = FirstStep } },
            noSource = false,
            priceAgain = (object?)null,
        });
        await RestAsync("Ask about a price", HttpMethod.Post, "/api/v1/questions", new { question = "Why this payment system?", request = new { lines = new[] { Cane80 } } });
        api.Foundry.Answer(new { answer = Array.Empty<object>(), noSource = true, priceAgain = (object?)null });
        await RestAsync("Ask a predefined question", HttpMethod.Post, "/api/v1/questions", new { questionId = "how-fee-schedules-work" });
        api.Foundry.Answer(new { text = "A synthetic walking cane, made of any material." });
        await RestAsync("Explain a code in plain language", HttpMethod.Post, "/api/v1/codes/explain", new { code = Cane, date = "2026-05-01" });

        // Proposals for an Admin (AI-05, AI-06), on a SYNTHETIC document with two versions.
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO release.document (id, title) VALUES ('synthetic-manual', 'Synthetic manual');
                INSERT INTO release.document_version (id, document_id, url, sha256, byte_length, retrieved_at, terms_id, list_version, level_one, replaced_at) VALUES
                  ('00000000-0000-7000-8000-000000000081', 'synthetic-manual', 'https://www.cms.gov/synthetic.pdf', repeat('a', 64), 10, '2026-11-01T12:00:00Z', '00000000-0000-7000-8000-000000000010', 1, 'unknown', '2026-12-01T12:00:00Z'),
                  ('00000000-0000-7000-8000-000000000082', 'synthetic-manual', 'https://www.cms.gov/synthetic.pdf', repeat('b', 64), 10, '2026-12-01T12:00:00Z', '00000000-0000-7000-8000-000000000010', 1, 'unknown', NULL);
                INSERT INTO search.document_chunk (version_id, ordinal, section, first_page, last_page, level_one, text) VALUES
                  ('00000000-0000-7000-8000-000000000081', 1, 'Synthetic 20', 2, 2, 'absent', 'Synthetic: rentals end after 13 months.'),
                  ('00000000-0000-7000-8000-000000000082', 1, 'Synthetic 20', 2, 2, 'absent', 'Synthetic: rentals end after 15 months.');
                """);
        }

        await AdminAsync("CMS documents", HttpMethod.Get, $"{Admin}/documents");
        api.Foundry.Answer(new
        {
            summary = "A synthetic rental period changed.",
            findings = new[] { new { passage = "P1", rule = (string?)null, effect = "unclear", change = "The synthetic rental period is now 15 months.", test = (string?)null } },
        });
        var analysis = await AdminAsync("Analyze a policy change", HttpMethod.Post, $"{Admin}/documents/synthetic-manual/analysis", new { });
        await AdminAsync("Policy analyses", HttpMethod.Get, $"{Admin}/policy-analyses");
        await AdminAsync("Set aside a policy analysis", HttpMethod.Post, $"{Admin}/policy-analyses/{analysis["id"]}/dismiss", new { });
        await AdminAsync("Propose a mapping for a release held for another reason", HttpMethod.Post, $"{Admin}/releases/{Factory.Held}/proposal", new { });

        // Web lookup previews (AI-04, AI-15): without approved, nothing is sent.
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await BreakingB.Admin.Settings.SaveAsync(
                connection, BreakingB.Admin.AiSettings.Key, new BreakingB.Admin.AiSettings { Enabled = true, WebLookup = true, WebLookupTerms = BreakingB.Admin.LookupTerms.Id }, "example-admin");
            await connection.ExecuteAsync(
                """
                INSERT INTO release.dataset (id, title) VALUES ('ambulance', 'Ambulance fee schedule') ON CONFLICT DO NOTHING;
                INSERT INTO release.notice (kind, dataset_id, message) VALUES ('landing_page', 'ambulance', 'Synthetic: the page lists no releases.');
                """);
        }

        await RestAsync("Preview a web lookup", HttpMethod.Post, "/api/v1/lookups", new
        {
            approved = false,
            items = new[] { new { line = "a", fields = CodeField, phrase = "synthetic folding walker", dateOfService = "2026-05-01" } },
        });
        await AdminAsync("Preview a search for a moved landing page", HttpMethod.Post, $"{Admin}/sources/ambulance/location-search", new { approved = false });
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await BreakingB.Admin.Settings.SaveAsync(connection, BreakingB.Admin.AiSettings.Key, new BreakingB.Admin.AiSettings(), "example-admin");
        }

        await RestAsync("Ask while AI is off", HttpMethod.Post, "/api/v1/questions", new { questionId = "how-fee-schedules-work" });

        await using var client = await ConnectAsync();

        async Task<JsonNode> ToolAsync(string tool, object arguments)
        {
            var values = JsonSerializer.SerializeToElement(arguments, ApiFactory.Json).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var result = await client.CallToolAsync(tool, values, cancellationToken: Http.Cancel);
            Assert.False(result.IsError == true, tool);
            var output = JsonNode.Parse(result.StructuredContent!.Value.GetRawText())!;
            examples.Add(ids.Normalize(new JsonObject
            {
                ["name"] = tool,
                ["channel"] = "mcp",
                ["request"] = new JsonObject { ["tool"] = tool, ["arguments"] = JsonSerializer.SerializeToNode(arguments, ApiFactory.Json) },
                ["response"] = new JsonObject { ["structuredContent"] = output.DeepClone() },
            }));
            return output;
        }

        await ToolAsync("search_codes", new { q = "folding walker", date = "2026-05-01" });
        await ToolAsync("search_modifiers", new { q = "new equipment", date = "2026-05-01" });
        await ToolAsync("get_required_inputs", new { lines = new[] { new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01" } } });
        await ToolAsync("price", new { lines = new[] { DrugLate } });
        await ToolAsync("explain_price", new { lines = new[] { Cane80 }, bundleId = "1" });
        await ToolAsync("get_glossary", new { term = "GPCI" });
        await ToolAsync("get_dataset_status", new { });
        await ToolAsync("list_catalog", new { dataset = "ambulance", year = 2026 });
        var loaded = await ToolAsync("request_load", new { releaseIds = new[] { Factory.Listed } });
        await ToolAsync("get_load_status", new { id = loaded["id"]!.GetValue<string>() });

        // An agent asks for a web lookup (AI-04): nothing is sent until its person confirms in the web app.
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await BreakingB.Admin.Settings.SaveAsync(
                connection, BreakingB.Admin.AiSettings.Key, new BreakingB.Admin.AiSettings { Enabled = true, WebLookup = true, WebLookupTerms = BreakingB.Admin.LookupTerms.Id }, "example-admin");
        }

        var asked = await ToolAsync("web_lookup", new { lines = new[] { DrugLate }, items = new[] { new { line = "1", fields = RateField } } });
        using var person = api.As("example-agent");
        await SendAsync(person, "An agent's lookup awaiting confirmation", HttpMethod.Get, $"/api/v1/lookup-approvals/{asked["approvalId"]}");

        Compare("docs/reference/examples.json", examples);
    }

    [Fact]
    [Trait("Req", "ADM-01")]
    [Trait("Req", "DOCS-03")]
    public void The_settings_reference_describes_every_settings_field()
    {
        var file = Path.Combine(Root, "docs/reference/settings.md");
        var expected = SettingsReference.Render();
        if (Write)
        {
            File.WriteAllText(file, expected);
            return;
        }

        Assert.True(File.Exists(file), "docs/reference/settings.md is missing: run make docs");
        Assert.True(File.ReadAllText(file).ReplaceLineEndings("\n") == expected, "docs/reference/settings.md is out of date: run make docs");
    }

    private static void Compare(string path, JsonNode actual)
    {
        var file = Path.Combine(Root, path);
        if (Write)
        {
            File.WriteAllText(file, actual.ToJsonString(Indented) + "\n");
            return;
        }

        Assert.True(File.Exists(file), $"{path} is missing: run make docs");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(file)), actual), $"{path} is out of date: run make docs, and check the change is backward compatible (API-05)");
    }

    private static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
            {
                directory = directory.Parent ?? throw new InvalidOperationException("The repository root was not found.");
            }

            return directory.FullName;
        }
    }

    private async Task<McpClient> ConnectAsync()
    {
        var http = api.As("example-agent");
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp") }, http, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, Http.Mcp, cancellationToken: Http.Cancel);
    }

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    private static partial Regex Guid();

    [GeneratedRegex(@"^(\d+\.\d+\.\d+)\+[0-9a-f]+$")]
    private static partial Regex BuildVersion();

    [GeneratedRegex("^00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}$")]
    private static partial Regex TraceParent();

    // A time the database set when a row was written, with its fractions of a second; the test clock has none.
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d+(Z|[+-]\d{2}:\d{2})?$")]
    private static partial Regex WrittenAt();

    /// <summary>
    /// Replaces what changes from run to run: IDs the database makes become numbered IDs in order of
    /// appearance, trace IDs become one, and build versions lose their commit.
    /// </summary>
    private sealed class Ids
    {
        private readonly Dictionary<string, string> _ids = [];

        public JsonNode Normalize(JsonNode node)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (var (key, value) in o.ToList())
                    {
                        if (value is not null)
                        {
                            o[key] = Normalize(value);
                        }
                    }

                    return o;
                case JsonArray a:
                    for (var i = 0; i < a.Count; i++)
                    {
                        if (a[i] is { } item)
                        {
                            a[i] = Normalize(item.DeepClone());
                        }
                    }

                    return a;
                case JsonValue v when v.TryGetValue<string>(out var text):
                    return JsonValue.Create(Text(text));
                default:
                    return node;
            }
        }

        private string Text(string text)
        {
            if (Guid().IsMatch(text))
            {
                return Id(text);
            }

            if (WrittenAt().IsMatch(text))
            {
                return "2026-12-09T12:00:00Z";
            }

            if (TraceParent().IsMatch(text))
            {
                return "00-00000000000000000000000000000001-0000000000000001-00";
            }

            if (BuildVersion().Match(text) is { Success: true } version)
            {
                return version.Groups[1].Value;
            }

            // A path with an ID in it, such as a Location header or a request path.
            return Regex.Replace(text, "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", m => Id(m.Value));
        }

        private string Id(string id)
        {
            if (!_ids.TryGetValue(id, out var normalized))
            {
                normalized = $"00000000-0000-4000-8000-{(_ids.Count + 1).ToString("D12", CultureInfo.InvariantCulture)}";
                _ids[id] = normalized;
            }

            return normalized;
        }
    }

    public sealed class Factory : ApiFactory
    {
        protected override bool Jobs => true;

        /// <summary>Synthetic model replies for the question examples (AI-09).</summary>
        public RecordedFoundry Foundry { get; } = new();

        public static readonly Guid Listed = new("00000000-0000-7000-8000-000000000021");

        public static readonly Guid Artifact = new("00000000-0000-7000-8000-000000000022");

        public static readonly Guid Held = new("00000000-0000-7000-8000-000000000023");

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
            await using var connection = await Database.Source.OpenConnectionAsync();
            await connection.ExecuteAsync(
                """
                INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('ambulance', 'Ambulance fee schedule', true, true);
                INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
                VALUES ('https://www.cms.gov/a', '2026-12-01', 'test', true, true, true, true, false);
                INSERT INTO release.release (id, dataset_id, name, year, landing_url, link)
                VALUES (@Listed, 'ambulance', 'Synthetic ambulance 2026', 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/a26.zip');
                INSERT INTO release.artifact (id, release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
                VALUES (@Artifact, '00000000-0000-7000-8000-000000000011', 'h.zip', 'https://www.cms.gov/h', 'https://www.cms.gov/h.zip', repeat('c', 64), 10,
                  'download', '00000000-0000-7000-8000-000000000010', '2026-12-01T12:00:00Z');
                INSERT INTO release.source_field (artifact_id, table_name, member, field, published_name, position, length)
                VALUES (@Artifact, 'ref.hcpcs_code', 'h.txt', 'code', 'HCPCS', 1, 5), (@Artifact, 'ref.hcpcs_code', 'h.txt', 'long_description', 'LONG DESCRIPTION', 12, 80);
                INSERT INTO release.release (id, dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
                VALUES (@Held, 'ambulance', 'Synthetic ambulance 2026 correction', 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/a26b.zip',
                  'held', 'validated', 'approval', 'Publishing needs an Admin''s approval.');
                INSERT INTO release.license_text (sha256, source_url, body, first_read_at, last_read_at)
                VALUES (repeat('d', 64), 'https://www.cms.gov/l', 'Synthetic license text: the terms CMS shows before its files.', '2026-12-01T12:00:00Z', '2026-12-08T12:00:00Z');
                """,
                new { Listed, Artifact, Held });
        }

        // One fixed moment, so dates, times and rate-limit windows are the same on every run.
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(s =>
            {
                s.AddSingleton<TimeProvider>(new Fixed());
                s.AddSingleton(new BreakingB.Admin.WebhookSender(new Answers()));
                s.AddSingleton(Foundry.Connect());
            });
        }

        // A webhook that takes every event, so no example depends on the network.
        private sealed class Answers : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
        }

        private sealed class Fixed : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        }
    }
}
