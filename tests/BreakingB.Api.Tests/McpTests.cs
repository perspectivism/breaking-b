using System.Net;
using System.Text.Json;
using BreakingB.Identity;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;

namespace BreakingB.Api.Tests;

/// <summary>
/// The MCP server (MCP-01 to MCP-03) through the MCP client library, against <see cref="TestWorld"/>'s synthetic
/// data: the same services as REST, so the same amounts.
/// </summary>
public sealed class McpTests(McpTests.Factory api) : IClassFixture<McpTests.Factory>
{
    private static readonly string[] LineOne = ["1"];
    private static readonly string[] WithTrace = ["trace"];

    private static readonly object DrugLate = new { id = "1", code = Drug, dateOfService = "2026-12-10", units = 3 };

    [Fact]
    [Trait("Req", "MCP-01")]
    [Trait("Req", "BULK-09")]
    [Trait("Req", "RCN-05")]
    public async Task Tools_are_the_deterministic_capabilities_and_nothing_else()
    {
        await using var client = await ConnectAsync("mcp-lister");
        var tools = await client.ListToolsAsync(cancellationToken: Http.Cancel);
        Assert.Equal(
            ["explain_price", "get_dataset_status", "get_glossary", "get_load_status", "get_required_inputs", "list_catalog", "price", "request_load", "search_codes", "search_modifiers", "web_lookup"],
            tools.Select(t => t.Name).Order());
        Assert.All(tools, t => Assert.NotNull(t.ProtocolTool.OutputSchema));
        Assert.All(tools.Where(t => t.Name is not ("request_load" or "web_lookup")), t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint));

        // Web lookup asks for an approval; nothing in it lets the agent confirm one (MCP-01).
        var lookup = tools.Single(t => t.Name == "web_lookup").ProtocolTool.InputSchema;
        Assert.Equal(["approvalId", "items", "lines", "settings"], lookup.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());

        // Who is asking comes from the sign-in, never from the arguments.
        var price = tools.Single(t => t.Name == "price").ProtocolTool.InputSchema;
        Assert.Equal(["bundleId", "compareDates", "dateRange", "include", "lines", "publishedAsOf", "referenceDates", "settings"], price.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
    }

    [Fact]
    [Trait("Req", "API-03")]
    public async Task Results_are_never_cached()
    {
        using var content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/mcp", UriKind.Relative)) { Content = content };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        var response = await api.As("mcp-cache").SendAsync(request, Http.Cancel);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    [Trait("Req", "MCP-01")]
    [Trait("Req", "LIC-07")]
    public async Task Server_names_itself_and_its_version()
    {
        await using var client = await ConnectAsync("mcp-namer");
        Assert.Equal("breaking-b", client.ServerInfo!.Name);

        // A build without an exported commit says so, as /api/about does (LIC-07).
        Assert.EndsWith("(local build)", client.ServerInfo.Version, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "CODE-07")]
    [Trait("Req", "ENG-06")]
    public async Task Required_inputs_return_the_same_edits_as_rest()
    {
        var lines = new[] { new { id = "1", code = Cane, modifiers = new[] { "NU" }, dateOfService = "2026-05-01" } };
        await using var client = await ConnectAsync("mcp-pricer");
        var result = await CallAsync(client, "get_required_inputs", new { lines });

        using var rest = api.As("mcp-pricer");
        var expected = await (await rest.Post("/api/v1/required-inputs", new { lines })).JsonAsync();
        Assert.True(JsonElement.DeepEquals(expected.GetProperty("lines")[0].GetProperty("edits"), result.GetProperty("lines")[0].GetProperty("edits")));
        Assert.NotEmpty(result.GetProperty("lines")[0].GetProperty("edits").EnumerateArray());
    }

    // MCP-01: the tool takes the request REST takes, so an agent can ask what a replayed or cutoff result needed.
    [Fact]
    [Trait("Req", "MCP-01")]
    [Trait("Req", "ING-19")]
    public async Task Required_inputs_take_the_settings_cutoff_and_bundle_rest_takes()
    {
        var lines = new[] { new { id = "1", code = Cane, modifiers = new[] { "NU" }, dateOfService = "2026-05-01" } };
        string? bundleId;
        await using (var status = await ConnectAsync("mcp-inputs"))
        {
            bundleId = (await CallAsync(status, "get_dataset_status", new { })).GetProperty("bundleId").GetString();
        }

        object[] requests =
        [
            new { lines, publishedAsOf = "2026-01-02" },
            new { lines, bundleId },
            new { lines, settings = new { deductible = new Dictionary<string, object> { ["2026"] = new { status = "met" } } } },
        ];
        var answers = new List<JsonElement>();
        foreach (var (request, n) in requests.Select((r, n) => (r, n)))
        {
            // Each request as its own identity, below the rate limit.
            await using var client = await ConnectAsync($"mcp-inputs-{n}");
            using var rest = api.As($"mcp-inputs-{n}");
            var expected = await (await rest.Post("/api/v1/required-inputs", request)).JsonAsync();
            answers.Add(await CallAsync(client, "get_required_inputs", request));
            Assert.True(JsonElement.DeepEquals(expected, answers[^1]), JsonSerializer.Serialize(request, ApiFactory.Json));
        }

        // Before anything was published, the line had no data to price it with.
        Assert.NotEqual(JsonValueKind.Null, answers[0].GetProperty("lines")[0].GetProperty("unavailable").ValueKind);

        // A bundle that was never published, and a setting out of range, are refused as REST refuses them.
        await using var other = await ConnectAsync("mcp-inputs-refused");
        using var restOther = api.As("mcp-inputs-refused");
        object[] refused = [new { lines, bundleId = "999999" }, new { lines, settings = new { mipsPercent = "51" } }];
        foreach (var request in refused)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await restOther.Post("/api/v1/required-inputs", request)).StatusCode);
            Assert.True((await other.CallToolAsync("get_required_inputs", Arguments(request), cancellationToken: Http.Cancel)).IsError, JsonSerializer.Serialize(request, ApiFactory.Json));
        }
    }

    [Fact]
    [Trait("Req", "MCP-01")]
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "ING-23")]
    public async Task Code_search_offers_the_code_set_to_load_as_rest_does()
    {
        await using var client = await ConnectAsync("mcp-searcher");
        using var rest = api.As("mcp-searcher");
        var unloaded = await CallAsync(client, "search_codes", new { q = "E0100", date = "2025-05-01", byCode = true });
        Assert.Equal([Factory.ListedCodes], unloaded.GetProperty("load").EnumerateArray().Select(r => r.GetGuid()));
        var expected = await (await rest.Post("/api/v1/codes/search", new { q = "E0100", date = "2025-05-01", byCode = true })).JsonAsync();
        Assert.True(JsonElement.DeepEquals(expected.GetProperty("load"), unloaded.GetProperty("load")));
        Assert.Equal(JsonValueKind.Null, (await CallAsync(client, "search_codes", new { q = "E0100", date = "2026-05-01" })).GetProperty("load").ValueKind);

        // While the code set itself is loading there is nothing to ask for, over either (ENG-14).
        var snapshots = api.Services.GetRequiredService<BreakingB.Pricing.Snapshots>();
        var (current, catalog) = (snapshots.Current!, snapshots.Catalog);
        snapshots.Use(current with { Loading = new HashSet<string> { "dmepos", "part-b-drugs" } }, catalog);
        try
        {
            // Another person, who has requests left this minute.
            await using var second = await ConnectAsync("mcp-searcher-while-loading");
            var waiting = await CallAsync(second, "search_codes", new { q = "E0100", date = "2025-05-01", byCode = true });
            Assert.True(waiting.GetProperty("stillLoading").GetBoolean());
            Assert.Equal(JsonValueKind.Null, waiting.GetProperty("load").ValueKind);
        }
        finally
        {
            snapshots.Use(current, catalog);
        }
    }

    [Fact]
    [Trait("Req", "CODE-07")]
    [Trait("Req", "CPT-10")]
    public async Task A_level_two_add_on_codes_level_one_primary_codes_are_left_out_where_the_channel_does_not_serve_them()
    {
        // CPT content is enabled on the instance, but neither channel here serves it. A Level I shape built here. Synthetic.
        var levelOne = 1.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + "Z";
        var snapshots = api.Services.GetRequiredService<BreakingB.Pricing.Snapshots>();
        var catalog = snapshots.Catalog;
        snapshots.Use(WithAddOnPrimaries(levelOne), catalog);
        try
        {
            var lines = new[] { new { id = "1", code = Drug, dateOfService = "2026-08-01" } };
            await using var client = await ConnectAsync("mcp-add-on");
            var result = await CallAsync(client, "get_required_inputs", new { lines });
            using var rest = api.As("mcp-add-on");
            var expected = await (await rest.Post("/api/v1/required-inputs", new { lines })).JsonAsync();
            foreach (var response in new[] { result, expected })
            {
                var edit = response.GetProperty("lines")[0].GetProperty("edits").EnumerateArray().Single(e => e.GetProperty("rule").GetString() == "common.add-on-edits");
                Assert.Equal([Cane], edit.GetProperty("primaries").EnumerateArray().Select(p => p.GetString()));
                Assert.Contains("level_i_not_served", edit.GetProperty("notes").EnumerateArray().Select(n => n.GetProperty("reason").GetString()));
            }

            Assert.DoesNotContain(levelOne, result.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain(levelOne, expected.GetRawText(), StringComparison.Ordinal);
        }
        finally
        {
            // With the catalog the factory read: the tests share it, in any order.
            snapshots.Use(TestWorld.Snapshot, catalog);
        }
    }

    [Fact]
    [Trait("Req", "MCP-01")]
    [Trait("Req", "RES-06")]
    [Trait("Req", "CODE-06")]
    public async Task Price_returns_the_same_estimate_as_rest()
    {
        var line = new { id = "1", code = Cane, modifiers = new[] { "NU" }, dateOfService = "2026-05-01", location = new { zip = Zip } };
        await using var client = await ConnectAsync("mcp-pricer");
        var result = await CallAsync(client, "price", new { lines = new[] { line } });
        Assert.Equal("priced", result.GetProperty("outcome").GetString());

        using var rest = api.As("mcp-pricer");
        var expected = await (await rest.Post("/api/v1/price", new { lines = new[] { line } })).JsonAsync();
        Assert.True(JsonElement.DeepEquals(expected, result.GetProperty("estimate")));
        Assert.Equal("No CMS coverage indicator is published for this code.", result.GetProperty("estimate").GetProperty("lines")[0].GetProperty("coverage").GetProperty("text").GetString());
    }

    [Fact]
    [Trait("Req", "CHG-03")]
    public async Task Charge_review_comes_with_the_same_fields_and_status_as_REST()
    {
        var line = new { id = "1", code = Cane, modifiers = new[] { "NU" }, dateOfService = "2026-05-01", location = new { zip = Zip }, charge = "80.00" };
        await using var client = await ConnectAsync("mcp-charge");
        var result = await CallAsync(client, "price", new { lines = new[] { line } });

        using var rest = api.As("mcp-charge");
        var expected = await (await rest.Post("/api/v1/price", new { lines = new[] { line } })).JsonAsync();
        static JsonElement Review(JsonElement estimate) => estimate.GetProperty("lines")[0].GetProperty("estimates")[0].GetProperty("facts").GetProperty("chargeReview");
        var review = Review(result.GetProperty("estimate"));
        Assert.Equal("chargeBelowFeeSchedule", review.GetProperty("status").GetString());
        Assert.True(JsonElement.DeepEquals(Review(expected), review));
    }

    [Fact]
    [Trait("Req", "EXP-05")]
    [Trait("Req", "MCP-01")]
    public async Task Explain_price_gives_the_trace_rest_gives()
    {
        var line = new { id = "1", code = Cane, modifiers = new[] { "NU" }, dateOfService = "2026-05-01", location = new { zip = Zip } };
        using var rest = api.As("mcp-explainer");
        var priced = await (await rest.Post("/api/v1/price", new { lines = new[] { line }, include = WithTrace })).JsonAsync();
        var expected = priced.GetProperty("lines")[0].GetProperty("estimates")[0].GetProperty("trace");

        await using var client = await ConnectAsync("mcp-explainer");
        var explained = await CallAsync(client, "explain_price", new { lines = new[] { line }, bundleId = priced.GetProperty("bundleId").GetString() });
        Assert.True(JsonElement.DeepEquals(expected, explained.GetProperty("lines")[0].GetProperty("estimates")[0].GetProperty("trace")));
        Assert.NotEqual(0, expected.GetArrayLength());
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "RES-04")]
    [Trait("Req", "MCP-01")]
    public async Task Agent_reprices_as_of_the_offered_reference_date()
    {
        await using var client = await ConnectAsync("mcp-agent");
        var first = await CallAsync(client, "price", new { lines = new[] { DrugLate } });
        Assert.Equal("unpriced", first.GetProperty("outcome").GetString());
        var unpriced = first.GetProperty("unpriced");
        Assert.Equal("no_data_for_date", unpriced.GetProperty("reason").GetString());
        // The code's coverage indicator comes with it, as on a priced line (CODE-06).
        Assert.Equal(DrugCoverage, unpriced.GetProperty("coverage").GetProperty("label").GetString());
        Assert.False(unpriced.GetProperty("coverage").GetProperty("notCovered").GetBoolean());
        var offered = unpriced.GetProperty("nextSteps").EnumerateArray().First(s => s.GetProperty("action").GetString() == "referenceDate");
        Assert.Equal("referenceDates", offered.GetProperty("parameter").GetString());

        var second = await CallAsync(client, "price", new
        {
            lines = new[] { DrugLate },
            referenceDates = new[] { new { lines = LineOne, date = offered.GetProperty("value").GetString() } },
        });
        var provisional = second.GetProperty("estimate").GetProperty("provisional").GetProperty("lines")[0].GetProperty("estimates")[0];
        Assert.Equal("30.00", provisional.GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
        Assert.Equal("2026-09-30", provisional.GetProperty("facts").GetProperty("dateBasis").GetProperty("date").GetString());
    }

    [Fact]
    [Trait("Req", "MCP-01")]
    public async Task More_lines_than_the_cap_are_refused()
    {
        await using var client = await ConnectAsync("mcp-bulk");
        var lines = Enumerable.Range(1, 51).Select(i => new { id = i.ToString(System.Globalization.CultureInfo.InvariantCulture), code = Drug, dateOfService = "2026-08-01", units = 1 });
        var result = await client.CallToolAsync("price", Arguments(new { lines }), cancellationToken: Http.Cancel);
        Assert.True(result.IsError);
        Assert.Contains("at most 50 lines", Text(result), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "CPT-10")]
    public async Task A_level_one_code_is_refused_while_mcp_does_not_serve_cpt_content()
    {
        // A code in the Level I shape, built here so no file holds one. Synthetic.
        var code = 1.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + "Z";
        await using var client = await ConnectAsync("mcp-level-one");
        var result = await client.CallToolAsync("price", Arguments(new { lines = new[] { new { id = "1", code, dateOfService = "2026-08-01" } } }), cancellationToken: Http.Cancel);
        Assert.True(result.IsError);
        Assert.Contains("lines[0].code: " + BreakingB.Pricing.Contract.LevelOneGate.NotEnabled, Text(result), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "MCP-02")]
    [Trait("Req", "DESC-05")]
    public async Task Publisher_text_is_delimited_as_source_text()
    {
        await using var client = await ConnectAsync("mcp-searcher");
        var found = await CallAsync(client, "search_codes", new { q = "folding walker", date = "2026-05-01" });
        var item = found.GetProperty("items")[0];
        Assert.Equal(["code", "matched", "medicareGroup", "notPricedByMedicare", "sourceText"], item.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("E0135", item.GetProperty("code").GetString());
        Assert.False(item.GetProperty("notPricedByMedicare").GetBoolean());
        Assert.Equal("Synthetic walker, folding", item.GetProperty("sourceText").GetProperty("description").GetString());

        // The primary description, then each different one once, with its type and source, as REST returns them.
        var transport = (await CallAsync(client, "search_codes", new { q = "A0428", date = "2026-05-01" })).GetProperty("items")[0].GetProperty("sourceText");
        Assert.Equal("Synthetic ground transport", transport.GetProperty("description").GetString());
        Assert.Equal(
            ["Synthetic ground transport long CMS", "Synthetic transport short CMS"],
            transport.GetProperty("descriptions").EnumerateArray().Select(d => $"{d.GetProperty("text").GetString()} {d.GetProperty("type").GetString()} {d.GetProperty("source").GetString()}"));

        var refused = await client.CallToolAsync("search_codes", Arguments(new { q = new string('x', 12_001) }), cancellationToken: Http.Cancel);
        Assert.True(refused.IsError);
    }

    [Fact]
    [Trait("Req", "MCP-01")]
    [Trait("Req", "GLOS-02")]
    public async Task Reference_tools_answer_as_rest_does()
    {
        await using var client = await ConnectAsync("mcp-reader");
        using var rest = api.As("mcp-reader");
        foreach (var (tool, arguments, path) in new (string, object, string)[]
        {
            ("get_glossary", new { term = "GPCI" }, "/api/v1/glossary?term=GPCI"),
            ("get_dataset_status", new { }, "/api/v1/datasets"),
            ("list_catalog", new { year = 2026 }, "/api/v1/catalog?year=2026"),
        })
        {
            var expected = await (await rest.Get(path)).JsonAsync();
            Assert.True(JsonElement.DeepEquals(expected, await CallAsync(client, tool, arguments)), tool);
        }
    }

    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "MCP-03")]
    public async Task Another_identity_cannot_follow_a_load()
    {
        await using var client = await ConnectAsync("mcp-stranger");
        var result = await client.CallToolAsync("get_load_status", Arguments(new { id = Guid.NewGuid() }), cancellationToken: Http.Cancel);
        Assert.True(result.IsError);
        Assert.Contains("No load", Text(result), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "MCP-01")]
    public async Task Every_message_counts_and_over_the_limit_is_429_with_a_retry_hint()
    {
        // Listing tools is cheap to ask and large to answer, so it counts like any call; only a tool call gets a tool error.
        using var http = api.As("mcp-flood");
        HttpResponseMessage? last = null;
        for (var i = 0; i < (2 * Limit) + 1 && last?.StatusCode != HttpStatusCode.TooManyRequests; i++)
        {
            using var content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/mcp", UriKind.Relative)) { Content = content };
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Accept.ParseAdd("text/event-stream");
            last = await http.SendAsync(request, Http.Cancel);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, last!.StatusCode);
        Assert.InRange(int.Parse(last.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture), 1, 60);
    }

    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "MCP-01")]
    public async Task A_tool_call_over_the_limit_is_a_tool_error_with_a_retry_hint()
    {
        await using var client = await ConnectAsync("mcp-caller-flood");
        CallToolResult? last = null;
        for (var i = 0; i < (2 * Limit) + 1 && last?.IsError != true; i++)
        {
            last = await client.CallToolAsync("get_glossary", Arguments(new { term = "GPCI" }), cancellationToken: Http.Cancel);
        }

        Assert.True(last!.IsError);
        var error = last.StructuredContent!.Value;
        Assert.Equal("rateLimited", error.GetProperty("error").GetString());
        Assert.InRange(error.GetProperty("retryAfterSeconds").GetInt32(), 1, 60);
    }

    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "MCP-01")]
    public async Task Over_the_load_limit_is_a_tool_error_with_a_retry_hint()
    {
        await using var client = await ConnectAsync("mcp-loader");
        CallToolResult? last = null;
        for (var i = 0; i <= LoadLimit && last?.StructuredContent?.TryGetProperty("error", out _) != true; i++)
        {
            last = await client.CallToolAsync("request_load", Arguments(new { releaseIds = new[] { Guid.NewGuid() } }), cancellationToken: Http.Cancel);
        }

        Assert.True(last!.IsError);
        var error = last.StructuredContent!.Value;
        Assert.Equal("rateLimited", error.GetProperty("error").GetString());
        Assert.InRange(error.GetProperty("retryAfterSeconds").GetInt32(), 1, 3600);
    }

    // One rule behind every channel: the REST API and MCP refuse the same field with the same message.
    [Fact]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "TST-03")]
    public async Task A_synthetic_test_code_is_refused_alike_by_REST_and_MCP()
    {
        // Built here so no file holds the synthetic code: the application as built has no family for it.
        var synthetic = string.Concat("TEST", "-", "0001");
        object[] lines = [new { id = "1", code = synthetic, dateOfService = "2026-05-01" }];
        using var rest = api.As("shape-rest");
        var problem = await (await rest.Post("/api/v1/price", new { lines })).JsonAsync();
        var error = Assert.Single(problem.GetProperty("errors").EnumerateArray());
        Assert.Equal("lines[0].code", error.GetProperty("field").GetString());
        var message = error.GetProperty("message").GetString()!;
        Assert.Equal("Enter the five-character procedure code.", message);

        await using var client = await ConnectAsync("shape-mcp");
        var result = await client.CallToolAsync("price", Arguments(new { lines }), cancellationToken: Http.Cancel);
        Assert.True(result.IsError);
        Assert.EndsWith($"Invalid request. lines[0].code: {message}", Text(result), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "MCP-01")]
    public async Task Request_load_takes_release_ids_or_a_year_and_not_both()
    {
        // Each call counts toward the low load limit here, so each signs in as its own identity.
        foreach (var (arguments, expected, n) in new (object, string, int)[]
        {
            (new { }, "releaseIds: Send releaseIds or year.", 1),
            (new { releaseIds = new[] { Guid.NewGuid() }, year = 2025 }, "releaseIds: Send releaseIds or year, not both.", 2),
            (new { year = 1950 }, "year: Nothing listed for 1950 is left to load.", 3),
        })
        {
            await using var client = await ConnectAsync($"load-shape-{n}");
            var result = await client.CallToolAsync("request_load", Arguments(arguments), cancellationToken: Http.Cancel);
            Assert.True(result.IsError);
            Assert.EndsWith($"Invalid request. {expected}", Text(result), StringComparison.Ordinal);
        }
    }

    // An agent can mend a call only when the answer says what was wrong with it: the field, never its value.
    [Fact]
    [Trait("Req", "MCP-01")]
    public async Task A_value_of_the_wrong_type_or_a_missing_argument_is_named()
    {
        await using var client = await ConnectAsync("mcp-types");
        foreach (var (arguments, expected) in new (object, string)[]
        {
            (new { lines = new[] { new { id = "1", code = Cane, dateOfService = "2026-05-01", charge = 400 } } }, "lines[0].charge: Its value has the wrong type"),
            (new { lines = new[] { new { id = "1", code = Cane, dateOfService = "next week" } } }, "lines[0].dateOfService: Its value has the wrong type"),
            (new { }, "lines: Required."),
            (new { lines = (object?)null }, "lines: Required."),
            (new { lines = new object?[] { null } }, "lines[0]: It needs a value"),
            (new { lines = new[] { new { id = "1", code = Cane, modifiers = new string?[] { null } } } }, "lines[0].modifiers[0]: It needs a value"),
        })
        {
            var result = await client.CallToolAsync("price", Arguments(arguments), cancellationToken: Http.Cancel);
            Assert.True(result.IsError);
            Assert.Contains($"Invalid request. {expected}", Text(result), StringComparison.Ordinal);
            Assert.DoesNotContain("next week", Text(result), StringComparison.Ordinal);
        }
    }

    private async Task<McpClient> ConnectAsync(string identity, params string[] roles)
    {
        var http = api.As(identity, roles.Length == 0 ? [Roles.User] : roles);
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp") }, http, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, Http.Mcp, cancellationToken: Http.Cancel);
    }

    private static Dictionary<string, object?> Arguments(object arguments) =>
        JsonSerializer.SerializeToElement(arguments, ApiFactory.Json).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);

    private static async Task<JsonElement> CallAsync(McpClient client, string tool, object arguments)
    {
        var result = await client.CallToolAsync(tool, Arguments(arguments), cancellationToken: Http.Cancel);
        Assert.False(result.IsError == true, Text(result));
        return result.StructuredContent!.Value;
    }

    private static string Text(CallToolResult result) => string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    /// <summary>A person's requests a minute here: low, so one test can pass it. Each test signs in as its own identity.</summary>
    private const int Limit = 8;

    /// <summary>Loads an hour here: below the requests a minute, so the load limit is reached first.</summary>
    private const int LoadLimit = 2;

    public sealed class Factory : ApiFactory
    {
        /// <summary>A synthetic 2025 code set the publisher lists and nobody has loaded.</summary>
        public static readonly Guid ListedCodes = new("00000000-0000-7000-8000-000000000041");

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
            await using var connection = await Database.Source.OpenConnectionAsync();
            await Dapper.SqlMapper.ExecuteAsync(connection, """
                UPDATE release.dataset SET loadable = true, may_retrieve = true WHERE id = 'hcpcs';
                INSERT INTO release.release (id, dataset_id, name, year, month, landing_url, link)
                VALUES (@ListedCodes, 'hcpcs', 'Synthetic codes January 2025', 2025, 1, 'https://www.cms.gov/c', 'https://www.cms.gov/c2025.zip');
                """, new { ListedCodes });

            // The test world prices; the catalog read from the database offers the listed release.
            Services.GetRequiredService<BreakingB.Pricing.Snapshots>().Use(TestWorld.Snapshot, await BreakingB.Catalog.DataCatalog.ReadAsync(connection));
        }

        protected override IReadOnlyDictionary<string, string?> Settings =>
            new Dictionary<string, string?>
            {
                ["RateLimits:CreationsPerHour"] = LoadLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["RateLimits:PersonPerMinute"] = Limit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
    }
}

/// <summary>The database down, with the snapshot in memory: both channels say to try again (API-03, ADR 0008).</summary>
public sealed class DatabaseDownTests(DatabaseDownTests.Factory api) : IClassFixture<DatabaseDownTests.Factory>
{
    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "MCP-01")]
    public async Task Rest_and_mcp_answer_503_with_a_retry_hint()
    {
        using var rest = api.As("outage");
        var response = await rest.Get("/api/v1/glossary?term=GPCI");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("5", Assert.Single(response.Headers.GetValues("Retry-After")));

        // The rate limit is counted in the database before any MCP message is read.
        using var agent = api.As("outage-agent");
        using var content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/mcp", UriKind.Relative)) { Content = content };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        var mcp = await agent.SendAsync(request, Http.Cancel);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, mcp.StatusCode);
        Assert.Equal("5", Assert.Single(mcp.Headers.GetValues("Retry-After")));
    }

    public sealed class Factory : ApiFactory
    {
        // Nothing listens on the discard port, so every connection fails at once.
        protected override IReadOnlyDictionary<string, string?> Settings =>
            new Dictionary<string, string?> { ["ConnectionStrings:Database"] = "Host=127.0.0.1;Port=9;Timeout=1;Pooling=false" };
    }
}

/// <summary>Before the first snapshot loads, a tool says when to try again (API-03, ADR 0008).</summary>
public sealed class LoadingTests(LoadingTests.Factory api) : IClassFixture<LoadingTests.Factory>
{
    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "MCP-01")]
    public async Task While_data_loads_a_tool_error_says_when_to_retry()
    {
        var http = api.As("early-agent");
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp") }, http, ownsHttpClient: true);
        await using var client = await McpClient.CreateAsync(transport, Http.Mcp, cancellationToken: Http.Cancel);
        var line = new Dictionary<string, object?> { ["id"] = "1", ["code"] = Cane, ["dateOfService"] = "2026-05-01" };
        var result = await client.CallToolAsync("price", new Dictionary<string, object?> { ["lines"] = new[] { line } }, cancellationToken: Http.Cancel);
        Assert.True(result.IsError);
        Assert.Equal("unavailable", result.StructuredContent!.Value.GetProperty("error").GetString());
        Assert.Equal(2, result.StructuredContent!.Value.GetProperty("retryAfterSeconds").GetInt32());
    }

    public sealed class Factory : ApiFactory
    {
        protected override bool Priced => false;
    }
}
