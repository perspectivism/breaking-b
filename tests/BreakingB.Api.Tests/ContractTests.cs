using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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
    private static readonly string[] LineOne = ["1"];
    private static readonly string[] NewEquipment = ["NU"];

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
        var examples = new JsonArray();
        var ids = new Ids();

        async Task<JsonNode> RestAsync(string name, HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            if (body is not null)
            {
                request.Content = JsonContent.Create(body, options: ApiFactory.Json);
            }

            var response = await rest.SendAsync(request, Http.Cancel);
            var text = await response.Content.ReadAsStringAsync(Http.Cancel);
            var result = text.Length == 0 ? null : JsonNode.Parse(text);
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
        await RestAsync("A ZIP code CMS does not list", HttpMethod.Post, "/api/v1/locations/resolve", new { zip = Unlisted, date = "2026-05-01" });
        await RestAsync("Rule coverage", HttpMethod.Get, "/api/v1/rule-coverage?paymentSystem=ambulance");
        await RestAsync("CPT content status", HttpMethod.Get, "/api/v1/cpt-status");
        await RestAsync("The signed-in account", HttpMethod.Get, "/api/v1/account");
        await RestAsync("About this build", HttpMethod.Get, "/api/about");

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

        Compare("docs/reference/examples.json", examples);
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
        return await McpClient.CreateAsync(transport, cancellationToken: Http.Cancel);
    }

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    private static partial Regex Guid();

    [GeneratedRegex(@"^(\d+\.\d+\.\d+)\+[0-9a-f]+$")]
    private static partial Regex BuildVersion();

    [GeneratedRegex("^00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}$")]
    private static partial Regex TraceParent();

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
        public static readonly Guid Listed = new("00000000-0000-7000-8000-000000000021");

        public static readonly Guid Artifact = new("00000000-0000-7000-8000-000000000022");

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
                """,
                new { Listed, Artifact });
        }

        // One fixed moment, so dates, times and rate-limit windows are the same on every run.
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(s => s.AddSingleton<TimeProvider>(new Fixed()));
        }

        private sealed class Fixed : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        }
    }
}
