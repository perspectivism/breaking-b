using System.Net;
using System.Text;
using System.Text.Json;
using BreakingB.Admin;
using ModelContextProtocol.Client;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;

namespace BreakingB.Api.Tests;

/// <summary>
/// Price references (PS-11) through the REST API, with synthetic search replies from <see cref="RecordedFoundry"/> and a
/// synthetic hospital site from <see cref="FakeWeb"/>: a landing page, its price file index and its price file. The
/// hospital, its pages and its prices are made up; the index follows the CMS layout PriceIndex cites.
/// </summary>
public sealed class PriceReferenceTests : IAsyncLifetime
{
    private const string Path = "/api/v1/lookups";
    private const string Landing = "https://www.sample-hospital.example/price-transparency";
    private const string File = "https://www.sample-hospital.example/standard-charges.csv";
    private const string Index = "https://www.sample-hospital.example/cms-hpt.txt";
    private const string Elsewhere = "https://www.price-list.example/sample-hospital.csv";
    private const string Unrelated = "https://www.price-list.example/about.html";
    private const string Hospital = "Sample Hospital East";
    private const string Row = Unpriced + ",Synthetic quad cane,outpatient,discounted_cash,45.00";
    private const string Label = Hospital + "'s published price · Reference only, excluded from Medicare totals";

    private static readonly string PriceFile = $"{Hospital}, {State}. Standard charges updated 2026-01-01.\n{Row}\n";
    private static readonly string[] PriceField = ["priceReference"];

    // The quad cane the test world labels not covered: Medicare does not pay for it (PS-08).
    private static readonly object NotPaid = new { id = "1", code = Unpriced, modifiers = new[] { "NU" }, dateOfService = "2026-05-01", location = new { zip = Zip } };

    private readonly FoundryApiFactory _api = new();
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        await _api.InitializeAsync();
        await using (var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings { Enabled = true, WebLookup = true, WebLookupTerms = LookupTerms.Id }, "test-admin");
        }

        _client = _api.As("price-tester");
        _api.Web
            .Serve(Landing, () => Html($"<main><p>{Hospital} price transparency.</p><a href=\"/standard-charges.csv\">Standard charges</a></main>"))
            .Serve(Index, () => Text($"location-name: {Hospital}\nsource-page-url: {Landing}\nmrf-url: {File}\ncontact-name: Price Team\ncontact-email: jane@example.com\n", "text/plain"))
            .Serve(File, () => Text(PriceFile, "text/csv"))
            .Serve(Elsewhere, () => Text(PriceFile, "text/csv"))
            .Page(Unrelated, "A synthetic page about nothing in particular.");
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _api.DisposeAsync();
    }

    private static HttpResponseMessage Html(string body) => Text($"<html><body>{body}</body></html>", "text/html");

    private static HttpResponseMessage Text(string body, string type) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, type) };

    private static object Lookup(bool approved, object line, string? provider = null) =>
        new { approved, request = new { lines = new[] { line } }, items = new[] { new { line = "1", fields = PriceField, provider } } };

    private static object Price(string state = State, string passage = "P1") => new
    {
        findings = new[]
        {
            new
            {
                passage, code = Unpriced, description = (string?)null, amount = "45.00", amountType = "selfPayPrice", unit = (string?)null,
                effectiveFrom = "2026-01-01", effectiveTo = (string?)null, state, locality = (string?)null, setting = (string?)null,
                modifiers = Array.Empty<string>(), provider = Hospital, quote = Row,
            },
        },
    };

    private async Task<JsonElement> LookUpAsync(object body) => await (await _client.Post(Path, body)).JsonAsync();

    private static JsonElement Field(JsonElement response) => response.GetProperty("lines")[0].GetProperty("fields")[0];

    private static JsonElement Finding(JsonElement response) => Assert.Single(response.GetProperty("externalFindings").EnumerateArray());

    [Fact]
    [Trait("Req", "PS-11")]
    [Trait("Req", "AI-04")]
    public async Task The_preview_offers_it_only_for_a_service_Medicare_does_not_pay_and_sends_no_ZIP_code()
    {
        var preview = await LookUpAsync(Lookup(false, NotPaid, Hospital));
        var field = Field(preview);
        Assert.Equal("eligible", field.GetProperty("status").GetString());
        Assert.Equal($"{{\"code\":\"{Unpriced}\",\"provider\":\"{Hospital}\",\"setting\":\"notApplicable\",\"state\":\"{State}\",\"year\":\"2026\"}}", field.GetProperty("sent").GetRawText());

        var paid = new { id = "1", code = Cane, modifiers = new[] { "NU" }, dateOfService = "2026-05-01", location = new { zip = Zip } };
        Assert.Equal("Price references are only for services Medicare does not pay.", Field(await LookUpAsync(Lookup(false, paid))).GetProperty("reason").GetString());

        var nowhere = new { id = "1", code = Unpriced, modifiers = new[] { "NU" }, dateOfService = "2026-05-01" };
        Assert.Equal("Enter a ZIP code or state to look for a provider's price.", Field(await LookUpAsync(Lookup(false, nowhere))).GetProperty("reason").GetString());
        Assert.Empty(_api.Foundry.Requests);
    }

    // The provider's name is the caller's own words, sent as written: a code in it needs the license its kind needs.
    [Fact]
    [Trait("Req", "CPT-05")]
    [Trait("Req", "CPT-11")]
    [Trait("Req", "PS-11")]
    public async Task A_code_in_the_providers_name_is_never_sent_without_its_license()
    {
        // Built at run time, so no file holds one.
        var levelOne = Hospital + " " + new string('9', 5);
        var response = await LookUpAsync(Lookup(true, NotPaid, levelOne));
        Assert.Equal("failed", Field(response).GetProperty("status").GetString());
        Assert.Contains("CPT", Field(response).GetProperty("reason").GetString(), StringComparison.Ordinal);

        // The same through MCP, whose person confirms it in the web app.
        var http = _api.As("price-tester");
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp") }, http, ownsHttpClient: true);
        await using var agent = await McpClient.CreateAsync(transport, Http.Mcp, cancellationToken: Http.Cancel);
        var asked = await agent.CallToolAsync(
            "web_lookup",
            new Dictionary<string, object?> { ["lines"] = new[] { NotPaid }, ["items"] = new[] { new { line = "1", fields = PriceField, provider = levelOne } } },
            cancellationToken: Http.Cancel);
        var id = asked.StructuredContent!.Value.GetProperty("approvalId").GetString();
        var confirmed = await (await _client.Post($"/api/v1/lookup-approvals/{id}", new { })).JsonAsync();
        Assert.Equal("failed", Field(confirmed).GetProperty("status").GetString());

        var dental = await _client.Post(Path, Lookup(true, NotPaid, Hospital + " D" + new string('0', 3) + "1"));
        Assert.Equal(HttpStatusCode.BadRequest, dental.StatusCode);
        Assert.Empty(_api.Foundry.Requests);
    }

    [Fact]
    [Trait("Req", "PS-11")]
    [Trait("Req", "AI-16")]
    public async Task A_price_the_hospitals_own_index_lists_is_verified_shared_and_never_in_an_estimate()
    {
        // The search cites the landing page; Breaking B finds the price file through the hospital's own index.
        _api.Foundry.Searched([Landing]).Answer(Price());
        var found = await LookUpAsync(Lookup(true, NotPaid, Hospital));

        var finding = Finding(found);
        Assert.Equal(("verified", Label, "45.00", Hospital, File, true, false), (finding.GetProperty("status").GetString(), finding.GetProperty("label").GetString(),
            finding.GetProperty("amount").GetString(), finding.GetProperty("provider").GetString(), finding.GetProperty("source").GetProperty("url").GetString(),
            finding.GetProperty("shared").GetBoolean(), finding.GetProperty("mayUse").GetBoolean()));

        // Shared through the lookup cache: another user's identical lookup costs nothing.
        var requests = _api.Foundry.Requests.Count;
        var again = await (await _api.As("someone-else").Post(Path, Lookup(true, NotPaid, Hospital))).JsonAsync();
        Assert.True(Field(again).GetProperty("cached").GetBoolean());
        Assert.Equal(requests, _api.Foundry.Requests.Count);

        // A price is never a supplied rate, and no estimate holds it.
        var line = new { id = "1", code = Unpriced, modifiers = new[] { "NU" }, dateOfService = "2026-05-01", location = new { zip = Zip }, suppliedRate = new { source = "web_lookup", findingId = finding.GetProperty("id").GetString() } };
        var refused = await _client.Post("/api/v1/price", new { lines = new[] { line } });
        Assert.Contains("no longer available", await refused.Content.ReadAsStringAsync(Http.Cancel));
        var priced = await _client.Post("/api/v1/price", new { lines = new[] { NotPaid } });
        Assert.DoesNotMatch(@"(?<![\d:.])45\.00(?!\d)", await priced.Content.ReadAsStringAsync(Http.Cancel));
    }

    [Fact]
    [Trait("Req", "PS-11")]
    public async Task The_same_price_on_another_site_is_an_unverified_lead_kept_for_its_user()
    {
        _api.Foundry.Searched([Elsewhere]).Answer(Price());
        var finding = Finding(await LookUpAsync(Lookup(true, NotPaid)));

        Assert.Equal(("unverified", "Unverified price lead. Check the source. · Reference only, excluded from Medicare totals", "45.00", false),
            (finding.GetProperty("status").GetString(), finding.GetProperty("label").GetString(), finding.GetProperty("amount").GetString(), finding.GetProperty("shared").GetBoolean()));
    }

    [Fact]
    [Trait("Req", "PS-11")]
    public async Task A_lead_whose_page_conflicts_with_a_qualifier_is_a_link_only_with_no_amount()
    {
        _api.Foundry.Searched([Elsewhere]).Answer(Price(state: "YY"));
        var finding = Finding(await LookUpAsync(Lookup(true, NotPaid)));

        Assert.Equal(("linkOnly", Elsewhere, JsonValueKind.Null, JsonValueKind.Null), (finding.GetProperty("status").GetString(),
            finding.GetProperty("source").GetProperty("url").GetString(), finding.GetProperty("amount").ValueKind, finding.GetProperty("quote").ValueKind));
        Assert.Contains("The amount is not for the state of service.", finding.GetProperty("unverifiedBecause").EnumerateArray().Select(r => r.GetString()));
        // The amount anywhere, but not inside a time such as 18:36:45.002.
        Assert.DoesNotMatch(@"(?<![\d:.])45\.00(?!\d)", finding.GetRawText());
    }

    [Fact]
    [Trait("Req", "PS-11")]
    [Trait("Req", "SEC-06")]
    public async Task A_price_file_over_the_size_limit_leaves_a_link_to_the_fetched_landing_page()
    {
        var huge = new string('x', 5 * 1024 * 1024) + Row;
        _api.Web.Serve(File, () => Text(huge, "text/csv"));
        _api.Foundry.Searched([Landing]);

        var found = await LookUpAsync(Lookup(true, NotPaid, Hospital));

        var finding = Finding(found);
        Assert.Equal(("linkOnly", Landing), (finding.GetProperty("status").GetString(), finding.GetProperty("source").GetProperty("url").GetString()));
        Assert.Contains("No page Breaking B fetched shows the amount.", finding.GetProperty("unverifiedBecause").EnumerateArray().Select(r => r.GetString()));
        Assert.DoesNotContain(File, found.GetRawText());
    }

    [Fact]
    [Trait("Req", "PS-11")]
    [Trait("Req", "AI-07")]
    public async Task With_no_eligible_fetched_page_the_price_reference_is_unavailable_and_nothing_unfetched_is_linked()
    {
        const string Gone = "https://www.price-list.example/gone.html";
        _api.Foundry.Searched([Gone, Unrelated]);

        var found = await LookUpAsync(Lookup(true, NotPaid));

        Assert.Equal(("noMatch", "Price reference unavailable"), (Field(found).GetProperty("status").GetString(), Field(found).GetProperty("reason").GetString()));
        Assert.Empty(found.GetProperty("externalFindings").EnumerateArray());
        Assert.DoesNotContain(Gone, found.GetRawText());
        Assert.DoesNotContain(Unrelated, found.GetRawText());
    }

    [Fact]
    [Trait("Req", "PS-11")]
    [Trait("Req", "BULK-08")]
    public async Task It_is_never_offered_for_uploaded_lines()
    {
        var marked = new { id = "1", code = Unpriced, dateOfService = "2026-05-01", location = new { zip = Zip }, uploadMarked = new[] { "code" } };

        var response = await _client.Post(Path, Lookup(false, marked));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("never used with uploaded data", await response.Content.ReadAsStringAsync(Http.Cancel));
    }

    [Fact]
    [Trait("Req", "PS-11")]
    public async Task A_provider_is_named_only_for_a_price_reference()
    {
        var body = new { approved = false, request = new { lines = new[] { NotPaid } }, items = new[] { new { line = "1", fields = new[] { "rate" }, provider = Hospital } } };

        var response = await _client.Post(Path, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("only for a price reference", await response.Content.ReadAsStringAsync(Http.Cancel));
    }
}
