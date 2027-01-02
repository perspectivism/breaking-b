using System.Net;
using System.Text.Json;
using BreakingB.Api.Hosting;
using BreakingB.Catalog;
using BreakingB.Identity;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;

namespace BreakingB.Api.Tests;

/// <summary>
/// The pricing contract (RES-04, RES-06, ENG-12). Every amount comes from <see cref="TestWorld"/>'s synthetic
/// data, so the expected amounts are arithmetic, never CMS values.
/// </summary>
public sealed class PricingApiTests(PricingApiTests.Factory api) : IClassFixture<PricingApiTests.Factory>, IDisposable
{
    private static readonly string[] AcrossJuly = ["2026-05-01", "2026-08-01"];
    private static readonly string[] AmountFields = ["allowed", "medicarePayment", "patientResponsibility"];
    private static readonly string[] BasisFields = ["kind", "date", "reason"];
    private static readonly string[] DifferenceFields = ["from", "to", "difference", "percent"];
    private static readonly string[] OneDate = ["2026-05-01"];
    private static readonly string[] LineOne = ["1"];
    private static readonly string[] NewEquipment = ["NU"];
    private static readonly string[] ReviewFields = ["charge", "feeSchedule", "allowed", "difference"];
    private static readonly string[] SourceFields = ["kind", "dataset", "title", "field", "file"];
    private static readonly string[] UnknownGroup = ["everything"];
    private static readonly string[] WithTrace = ["trace"];

    private static readonly object CaneLine = new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip } };

    private readonly HttpClient _client = api.As("pricing-tester");

    public void Dispose()
    {
        _client.Dispose();
        api.Use(Snapshot);
    }

    [Fact]
    [Trait("Req", "RES-06")]
    [Trait("Req", "RES-05")]
    [Trait("Req", "API-01")]
    public async Task Result_has_the_six_groups_in_every_estimate()
    {
        var result = await PriceAsync(new { lines = new[] { CaneLine } });
        Assert.Equal("1", result.GetProperty("bundleId").GetString());
        Assert.Equal("Original Medicare Part B estimate, not a payment decision. Medicare decides coverage and medical necessity from the claim and the patient's record.", result.GetProperty("note").GetString());
        var estimate = Estimate(result.GetProperty("lines"));
        Assert.Equal(["amounts", "attention", "bonuses", "checks", "facts", "ifAnswered", "payee", "paymentSystem", "qpStatus", "references", "setting", "trace"], estimate.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(JsonValueKind.Null, estimate.GetProperty("trace").ValueKind);

        // Deductible unknown: $100.00 allowed; met, Medicare pays 80 percent less 2 percent sequestration.
        var amounts = estimate.GetProperty("amounts");
        Assert.Equal("100.00", amounts.GetProperty("allowed").GetProperty("value").GetString());
        Assert.Equal(["met 78.40", "notMet 0.00"], Scenarios(amounts.GetProperty("medicarePayment")));
        Assert.Equal(["met 20.00", "notMet 100.00"], Scenarios(amounts.GetProperty("patientResponsibility")));

        var facts = estimate.GetProperty("facts");
        Assert.Equal("local", facts.GetProperty("geographicBasis").GetString());
        Assert.Equal("requested_date", facts.GetProperty("dateBasis").GetProperty("reason").GetString());
        Assert.Equal("Calculated for the requested date.", facts.GetProperty("dateBasis").GetProperty("text").GetString());
        Assert.Equal("cmsDataset", facts.GetProperty("rateSource").GetProperty("kind").GetString());
        Assert.Equal("dmepos", facts.GetProperty("rateSource").GetProperty("dataset").GetString());
        Assert.Equal("Synthetic dmepos data", facts.GetProperty("rateSource").GetProperty("title").GetString());
        Assert.Equal(["2026-01-01", "2026-06-30"], Effective(facts.GetProperty("rateSource")));
    }

    [Fact]
    [Trait("Req", "CODE-06")]
    [Trait("Req", "EXP-03")]
    public async Task Coverage_indicator_is_quoted_with_its_source_or_said_to_be_unpublished()
    {
        var lines = (await PriceAsync(new { lines = new[] { CaneLine, DrugLine("2", "2026-08-01") } })).GetProperty("lines");
        var none = lines[0].GetProperty("coverage");
        Assert.Equal(JsonValueKind.Null, none.GetProperty("label").ValueKind);
        Assert.Equal("No CMS coverage indicator is published for this code.", none.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, none.GetProperty("source").ValueKind);

        var quoted = lines[1].GetProperty("coverage");
        Assert.Equal(DrugCoverage, quoted.GetProperty("label").GetString());
        Assert.Equal(
            $"CMS coverage indicator: {DrugCoverage}. General CMS reference information, not a coverage decision for any patient.",
            quoted.GetProperty("text").GetString());
        var source = quoted.GetProperty("source");
        Assert.Equal(["file", "hcpcs", "Synthetic hcpcs data", "coverage", "hcpcs_code.txt"], SourceFields.Select(f => source.GetProperty(f).GetString()));
        Assert.Equal(["2025-01-01", "2027-12-31"], Effective(source));
        Assert.False(none.GetProperty("notCovered").GetBoolean());
        Assert.False(quoted.GetProperty("notCovered").GetBoolean());

        // The worksheet shows the same indicator before pricing.
        var inputs = await (await _client.Post("/api/v1/required-inputs", new { lines = new[] { DrugLine("2", "2026-08-01") } })).JsonAsync();
        Assert.Equal(quoted.GetRawText(), inputs.GetProperty("lines")[0].GetProperty("coverage").GetRawText());

        // A code with no amount still carries its indicator, here one that says Medicare does not cover it (synthetic assignment).
        var response = await _client.Post("/api/v1/price", new { lines = new[] { new { id = "1", code = Unpriced, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip } } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var unpriced = (await response.JsonAsync()).GetProperty("coverage");
        Assert.Equal(NotCoveredLabel, unpriced.GetProperty("label").GetString());
        Assert.True(unpriced.GetProperty("notCovered").GetBoolean());
    }

    // A code with no amount yet is expected while a person types: the live rate's answer is no error, and gives the same reason.
    [Fact]
    [Trait("Req", "WS-08")]
    public async Task A_rate_shown_while_typing_says_why_there_is_none_without_an_error()
    {
        var body = new { lines = new[] { new { id = "1", code = Unpriced, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip } } } };
        var refused = await _client.Post("/api/v1/price", body);
        var shown = await _client.Post("/api/v1/price?preview=true", body);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, HttpStatusCode.OK), (refused.StatusCode, shown.StatusCode));
        var line = Assert.Single((await shown.JsonAsync()).GetProperty("lines").EnumerateArray());
        var reason = line.TryGetProperty("unavailable", out var none) && none.ValueKind == JsonValueKind.Object
            ? none
            : Assert.Single(line.GetProperty("estimates").EnumerateArray()).GetProperty("amounts").GetProperty("feeSchedule").GetProperty("reason");
        Assert.Equal((await refused.JsonAsync()).GetProperty("detail").GetString(), reason.GetProperty("text").GetString());
        Assert.True(line.GetProperty("coverage").GetProperty("notCovered").GetBoolean());

        // Input that is wrong stays an error.
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.Post("/api/v1/price?preview=true", new { lines = new[] { new { id = "1", code = "?" } } })).StatusCode);
    }

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "EXP-01")]
    public async Task Trace_cites_the_file_and_row_of_each_published_value()
    {
        var result = await PriceAsync(new { lines = new[] { CaneLine }, include = WithTrace });
        var steps = Estimate(result.GetProperty("lines")).GetProperty("trace").EnumerateArray().ToList();
        var fee = steps.SelectMany(s => s.GetProperty("inputs").EnumerateArray()).First(i => i.GetProperty("source").GetProperty("kind").GetString() == "file");
        var source = fee.GetProperty("source");
        Assert.Equal("rate_dme.txt", source.GetProperty("file").GetString());
        Assert.Equal(1, source.GetProperty("row").GetInt32());
        Assert.Equal("dmepos", source.GetProperty("dataset").GetString());
        Assert.Equal("Synthetic dmepos data", source.GetProperty("title").GetString());
        Assert.Equal(["2026-01-01", "2026-06-30"], Effective(source));
        Assert.Equal(Guid.Empty, source.GetProperty("sourceId").GetGuid());
        Assert.All(steps, s => Assert.False(string.IsNullOrEmpty(s.GetProperty("formula").GetString())));
    }

    [Fact]
    [Trait("Req", "CHG-01")]
    [Trait("Req", "CHG-03")]
    public async Task Charge_review_has_its_fields()
    {
        var result = await PriceAsync(new { lines = new[] { Line(CaneLine, charge: "80.00") } });
        var review = Estimate(result.GetProperty("lines")).GetProperty("facts").GetProperty("chargeReview");
        Assert.Equal("chargeBelowFeeSchedule", review.GetProperty("status").GetString());
        Assert.Equal("charge_below", review.GetProperty("reason").GetProperty("reason").GetString());
        Assert.Equal(["80.00", "100.00", "80.00", "-20.00"], ReviewFields.Select(f => review.GetProperty(f).GetString()));
    }

    [Fact]
    [Trait("Req", "ADJ-02")]
    [Trait("Req", "CHG-01")]
    public void A_charge_above_the_limiting_charge_is_shown_with_the_limit()
    {
        // The engine's review of an unassigned claim (synthetic amounts); the API writes its own status for it.
        var review = ResultWriter.Review(new Engine.ChargeReview(
            Engine.ChargeStatus.AboveLimitingCharge, new Engine.Reason(Engine.ReasonCodes.ChargeAboveLimiting, ("amount", "$117.99")), 130, 108, 102.6m, 22, 117.99m));
        Assert.Equal(("chargeAboveLimitingCharge", "117.99"), (review.Status, review.LimitingCharge));
        Assert.Equal("The charge is above the limiting charge of $117.99.", review.Reason.Text);
    }

    [Fact]
    [Trait("Req", "EXP-09")]
    [Trait("Req", "PS-09")]
    public void A_rate_from_a_contractors_fees_names_its_dataset_and_release()
    {
        // The writer both the REST API and the MCP tools use; synthetic release and dates.
        var source = ResultWriter.RateSource(new Engine.RateSource(Engine.RateOrigin.ContractorDataset, "contractor-fees-first-coast", "Synthetic release", true)
        {
            Title = "Synthetic contractor fees",
            Effective = new Engine.DateRange(new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1)),
        });
        Assert.Equal(("contractorDataset", "contractor-fees-first-coast", "Synthetic release", true, "Synthetic contractor fees"), (source.Kind, source.Dataset, source.Release, source.Verified, source.Title));
        Assert.Equal(new DateOnly(2026, 12, 31), source.Effective!.To);
    }

    [Fact]
    [Trait("Req", "WS-01")]
    public async Task Geographic_basis_says_whose_amounts_these_are()
    {
        var result = await PriceAsync(new { lines = new[] { CaneLine, DrugLine("2", "2026-08-01") } });
        Assert.Equal("local", Estimate(result.GetProperty("lines")).GetProperty("facts").GetProperty("geographicBasis").GetString());
        Assert.Equal("uniform", Estimate(result.GetProperty("lines"), "2").GetProperty("facts").GetProperty("geographicBasis").GetString());
    }

    [Fact]
    [Trait("Req", "API-03")]
    public async Task Body_of_the_wrong_shape_is_a_bad_request_in_problem_details()
    {
        // A number where the contract has a string: the server answered 500 until the host test's smoke run found it.
        using var content = new StringContent("{\"lines\":[{\"id\":1}]}", System.Text.Encoding.UTF8, "application/json");
        var response = await _client.PostAsync(new Uri("/api/v1/price", UriKind.Relative), content, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.JsonAsync();
        Assert.Equal(400, problem.GetProperty("status").GetInt32());
        // The field, so that the caller can mend it, and never its value.
        Assert.Equal("lines[0].id", problem.GetProperty("errors")[0].GetProperty("field").GetString());
        Assert.StartsWith("lines[0].id: Its value has the wrong type", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    // Many programs write null for a list with nothing in it: it reads as the field left out.
    [Fact]
    [Trait("Req", "API-03")]
    public async Task Null_for_a_field_with_a_default_is_the_field_left_out()
    {
        var priced = await _client.PostAsync(
            new Uri("/api/v1/price", UriKind.Relative), Body($"{{\"lines\":[{{\"id\":\"1\",\"code\":\"{Cane}\",\"modifiers\":null,\"dateOfService\":\"2026-05-01\",\"uploadMarked\":null}}],\"include\":null,\"compareDates\":null}}"), Http.Cancel);
        Assert.NotEqual(HttpStatusCode.InternalServerError, priced.StatusCode);
        Assert.NotEqual(HttpStatusCode.BadRequest, priced.StatusCode);

        var none = await _client.PostAsync(new Uri("/api/v1/price", UriKind.Relative), Body("{\"lines\":null}"), Http.Cancel);
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Equal("lines", (await none.JsonAsync()).GetProperty("errors")[0].GetProperty("field").GetString());
    }

    // Each is the caller's error, named by field; the server answered 500, or that the database was unavailable.
    [Theory]
    [Trait("Req", "API-03")]
    [Trait("Req", "SEC-07")]
    [InlineData("/api/v1/price", "{\"lines\":[null]}", "lines[0]")]
    [InlineData("/api/v1/required-inputs", "{\"lines\":[null]}", "lines[0]")]
    [InlineData("/api/v1/policy-evaluation", "{\"lines\":[{\"code\":null}]}", "lines[0].code")]
    [InlineData("/api/v1/explanations", "{\"lines\":[{\"modifiers\":[null]}]}", "lines[0].modifiers[0]")]
    [InlineData("/api/v1/questions", "{\"question\":\"Why?\",\"request\":{\"lines\":[null]}}", "request.lines[0]")]
    [InlineData("/api/v1/codes/search", "{\"q\":null}", "q")]
    [InlineData("/api/v1/codes/search", "{\"q\":\"cane\",\"step\":\"later\"}", "step")]
    [InlineData("/api/v1/codes/search", "{\"q\":\"\\u0000\"}", "q")]
    [InlineData("/api/v1/modifiers/search", "{\"q\":\"a\\u0000\"}", "q")]
    [InlineData("/api/v1/codes/explain", "{\"code\":null}", "code")]
    [InlineData("/api/v1/catalog/loads", "{\"releaseIds\":null}", "releaseIds")]
    [InlineData("/api/v1/admin/webhooks", "{}", "address")]
    [InlineData("/api/v1/admin/webhooks", "{\"address\":null}", "address")]
    public async Task Nothing_where_a_value_is_needed_is_a_bad_request_that_names_the_field(string path, string body, string field)
    {
        using var admin = api.As("nulls", Roles.Admin);
        var response = await admin.PostAsync(new Uri(path, UriKind.Relative), Body(body), Http.Cancel);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Http.Cancel)}");
        Assert.Contains(field, (await response.JsonAsync()).GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString()));
    }

    [Theory]
    [Trait("Req", "API-03")]
    [InlineData("{\"claims\":[null]}", "claims[0]")]
    [InlineData("{\"claims\":[{\"claim\":1,\"lines\":null}]}", "claims[0].lines")]
    [InlineData("{\"claims\":[{\"claim\":1,\"lines\":[null]}]}", "claims[0].lines[0]")]
    [InlineData("{\"claims\":[{\"claim\":1,\"lines\":[{\"line\":1,\"fields\":null}]}]}", "claims[0].lines[0].fields")]
    [InlineData("{\"claims\":[{\"claim\":1,\"lines\":[{\"line\":1,\"fields\":{\"code\":\"E0100\",\"units\":\"1\\u0000\"}}]}]}", "claims[0].lines[0].fields.units")]
    public async Task A_jobs_edits_name_what_is_missing_too(string body, string field)
    {
        var response = await _client.PatchAsync(new Uri($"/api/v1/jobs/{Guid.NewGuid()}", UriKind.Relative), Body(body), Http.Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(field, (await response.JsonAsync()).GetProperty("errors")[0].GetProperty("field").GetString());
    }

    [Fact]
    [Trait("Req", "SEC-07")]
    public async Task A_NUL_character_in_an_address_is_refused_before_anything_reads_it()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.Get("/api/v1/counties?q=a%00")).StatusCode);
    }

    private static StringContent Body(string json) => new(json, System.Text.Encoding.UTF8, "application/json");

    [Fact]
    [Trait("Req", "API-03")]
    public async Task A_request_without_a_body_is_told_so()
    {
        using var content = new StringContent(string.Empty, System.Text.Encoding.UTF8, "application/json");
        var response = await _client.PostAsync(new Uri("/api/v1/price", UriKind.Relative), content, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("The request has no body. Send it as JSON.", (await response.JsonAsync()).GetProperty("detail").GetString());
    }

    [Fact]
    [Trait("Req", "SCL-10")]
    public async Task Api_answers_carry_the_server_time_and_nothing_else_about_the_server()
    {
        var response = await _client.Post("/api/v1/price", new { lines = new[] { DrugLine("1", "2026-12-10") } });
        var timing = Assert.Single(response.Headers.GetValues("Server-Timing"));
        Assert.Matches(@"^app;dur=\d+\.\d$", timing);
        var page = await _client.GetAsync(new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.False(page.Headers.Contains("Server-Timing"));
    }

    [Fact]
    [Trait("Req", "RES-04")]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "API-03")]
    public async Task Single_unpriced_request_is_problem_details_with_next_steps()
    {
        var response = await _client.Post("/api/v1/price", new { lines = new[] { DrugLine("1", "2026-12-10") } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.JsonAsync();
        Assert.Equal("/problems/estimate-unavailable", problem.GetProperty("type").GetString());
        Assert.Equal("no_data_for_date", problem.GetProperty("reason").GetString());
        Assert.Equal("2026-12-10", problem.GetProperty("dateOfService").GetString());
        Assert.Equal(["2026-07-01 2026-09-30"], Ranges(problem.GetProperty("availablePricingDates")));
        Assert.All(problem.GetProperty("amounts").EnumerateObject(), a => Assert.Equal(JsonValueKind.Null, a.Value.ValueKind));
        Assert.Equal(4, problem.GetProperty("amounts").EnumerateObject().Count());
        var steps = problem.GetProperty("nextSteps").EnumerateArray().ToList();
        Assert.Equal(["referenceDate 2026-09-30", "otherDate ", "suppliedRate part-b-drugs"], steps.Select(s => $"{s.GetProperty("action").GetString()} {Value(s)}"));
        Assert.All(steps, s => Assert.Equal(["rate"], s.GetProperty("fills").EnumerateArray().Select(f => f.GetString())));
    }

    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "RES-04")]
    public async Task Missing_data_offers_its_load_first_to_those_who_may_start_it()
    {
        api.Use(Snapshot, TestWorld.Catalog);
        var problem = await (await _client.Post("/api/v1/price", new { lines = new[] { DrugLine("1", "2026-12-10") } })).JsonAsync();
        Assert.Equal(["load", OctoberDrugs.ToString()], new[] { problem.GetProperty("data").GetProperty("outcome").GetString() }.Concat(Ids(problem.GetProperty("data").GetProperty("releaseIds"))));
        var load = problem.GetProperty("nextSteps")[0];
        Assert.Equal("load", load.GetProperty("action").GetString());
        var request = load.GetProperty("request");
        Assert.Equal(["POST", "/api/v1/catalog/loads"], new[] { request.GetProperty("method").GetString(), request.GetProperty("path").GetString() });
        Assert.Equal([OctoberDrugs.ToString()], Ids(request.GetProperty("body").GetProperty("releaseIds")));

        // An application an Admin has not let load is told to ask one, with no load step.
        using var program = api.As("program", Identity.Roles.ApiClient);
        var refused = await (await program.Post("/api/v1/price", new { lines = new[] { DrugLine("1", "2026-12-10") } })).JsonAsync();
        Assert.Equal("askAdmin", refused.GetProperty("data").GetProperty("outcome").GetString());
        Assert.DoesNotContain("load", refused.GetProperty("nextSteps").EnumerateArray().Select(s => s.GetProperty("action").GetString()));

        static string?[] Ids(JsonElement ids) => [.. ids.EnumerateArray().Select(i => i.GetString())];
    }

    // One step loads everything the line's payment system reads for the date that the caller may load: here the code
    // set and the unit limits beside the drug rates. A held edit table does not stop it; the reprice reports it.
    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "ENG-11")]
    public async Task One_load_step_brings_every_dataset_the_payment_system_reads()
    {
        Guid codes = new("00000000-0000-7000-8000-000000000041"), limits = new("00000000-0000-7000-8000-000000000042"), pairs = new("00000000-0000-7000-8000-000000000043");
        var catalog = new DataCatalog(
            [
                .. TestWorld.Catalog.Releases,
                Listed(codes, "hcpcs", CatalogStatus.AvailableToLoad),
                Listed(limits, "ncci-mue-practitioner", CatalogStatus.AvailableToLoad),
                Listed(pairs, "ncci-ptp-practitioner", CatalogStatus.NeedsAdminReview),
            ],
            TestWorld.Catalog.Ready,
            new Dictionary<string, string[]>());
        api.Use(Snapshot, catalog);
        var problem = await (await _client.Post("/api/v1/price", new { lines = new[] { DrugLine("1", "2026-12-10") } })).JsonAsync();
        Assert.Equal("load", problem.GetProperty("data").GetProperty("outcome").GetString());
        var load = problem.GetProperty("nextSteps")[0].GetProperty("request").GetProperty("body").GetProperty("releaseIds");
        Assert.Equal([OctoberDrugs, codes, limits], load.EnumerateArray().Select(i => i.GetGuid()));

        static CatalogRelease Listed(Guid id, string dataset, CatalogStatus status) => new()
        {
            Id = id,
            Dataset = dataset,
            Title = $"Synthetic {dataset} data",
            Name = $"Synthetic {dataset} October 2026",
            Year = 2026,
            Month = 10,
            Status = status,
            TermsVerified = true,
        };
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "RES-04")]
    public async Task Agent_reprices_as_of_the_offered_reference_date()
    {
        var problem = await (await _client.Post("/api/v1/price", new { lines = new[] { DrugLine("1", "2026-12-10") } })).JsonAsync();
        var offered = problem.GetProperty("nextSteps").EnumerateArray().First(s => s.GetProperty("action").GetString() == "referenceDate");
        var parameter = offered.GetProperty("parameter").GetString();
        Assert.Equal("referenceDates", parameter);

        var result = await PriceAsync(new { lines = new[] { DrugLine("1", "2026-12-10") }, referenceDates = new[] { new { lines = LineOne, date = Value(offered) } } });
        var provisional = Estimate(result.GetProperty("provisional").GetProperty("lines"));
        Assert.Equal("30.00", provisional.GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
        var basis = provisional.GetProperty("facts").GetProperty("dateBasis");
        Assert.Equal(["referenceDate", "2026-09-30", "provisional"], BasisFields.Select(f => basis.GetProperty(f).GetString()));
        Assert.Equal("Estimate with earlier rates, as of 2026-09-30, not your date of service 2026-12-10.", basis.GetProperty("text").GetString());
        Assert.Equal("no_data_for_date", Estimate(result.GetProperty("lines")).GetProperty("amounts").GetProperty("allowed").GetProperty("reason").GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("offer").ValueKind);
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public async Task Accepted_date_is_joined_by_a_newly_priceable_requested_date()
    {
        api.Use(Complete);
        var result = await PriceAsync(new { lines = new[] { DrugLine("1", "2026-12-10") }, referenceDates = new[] { new { lines = LineOne, date = "2026-09-30" } } });
        Assert.Equal("3", result.GetProperty("bundleId").GetString());
        Assert.Equal("30.00", Allowed(Estimate(result.GetProperty("lines"))));
        Assert.Equal("30.00", Allowed(Estimate(result.GetProperty("provisional").GetProperty("lines"))));
        Assert.Equal(JsonValueKind.Null, result.GetProperty("offer").ValueKind);
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public async Task Accepted_date_no_longer_eligible_is_reported_not_replaced()
    {
        api.Use(RolledBack);
        var response = await _client.Post("/api/v1/price", new { lines = new[] { DrugLine("1", "2026-12-10") }, referenceDates = new[] { new { lines = LineOne, date = "2026-09-30" } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.JsonAsync();
        Assert.Equal("reference_date_not_eligible", problem.GetProperty("reason").GetString());
        Assert.Equal("2026-09-30 can no longer be used for this estimate.", problem.GetProperty("detail").GetString());
        Assert.Equal(["1"], problem.GetProperty("offer").GetProperty("refused").EnumerateArray().Select(r => r.GetProperty("line").GetString()));
    }

    // The deductible is drawn down by date of service: line 1 comes first. Synthetic: a $100 deductible with $50.00 left.
    [Fact]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "ENG-09")]
    public async Task Multi_date_offer_is_honored_set_by_set_and_a_dropped_set_frees_the_deductible()
    {
        object[] lines = [DrugLine("1", "2026-12-10"), Line(CaneLine, id: "2", date: "2026-12-15")];
        var deductible = new { deductible = new Dictionary<string, object> { ["2026"] = new { status = "partlyMet", remaining = "50.00" } } };
        var offered = await PriceAsync(new { lines, settings = deductible });
        var sets = offered.GetProperty("offer").GetProperty("sets").EnumerateArray().Select(s => $"{string.Join('+', s.GetProperty("lines").EnumerateArray().Select(l => l.GetString()))} {s.GetProperty("date").GetString()}");
        Assert.Equal(["1 2026-09-30", "2 2026-06-30"], sets.Order());

        object[] accepted = [new { lines = LineOne, date = "2026-09-30" }, new { lines = new[] { "2" }, date = "2026-06-30" }];
        var both = (await PriceAsync(new { lines, settings = deductible, referenceDates = accepted })).GetProperty("provisional");

        // Line 1: $30.00 allowed, all of it deductible. Line 2: $100.00 allowed, $20.00 deductible left; Medicare pays 80 percent of $80.00, less 2 percent.
        Assert.Equal(["30.00", "0.00", "30.00"], Split(Estimate(both.GetProperty("lines"), "1")));
        Assert.Equal(["100.00", "62.72", "36.00"], Split(Estimate(both.GetProperty("lines"), "2")));

        // Before acceptance, the drug release for line 1's date was rolled back: line 2 now meets all $50.00 itself.
        api.Use(RolledBack);
        var result = await PriceAsync(new { lines, settings = deductible, referenceDates = accepted });
        var one = result.GetProperty("provisional");
        Assert.Equal("reference_date_not_eligible", Line(one.GetProperty("lines"), "1").GetProperty("unavailable").GetProperty("reason").GetString());
        var two = Estimate(one.GetProperty("lines"), "2");
        Assert.Equal(["100.00", "39.20", "60.00"], Split(two));
        Assert.Contains("priced_lines_only", two.GetProperty("facts").GetProperty("defaults").EnumerateArray().Select(d => d.GetProperty("reason").GetString()));
        var label = Assert.Single(one.GetProperty("labels").EnumerateArray(), d => d.GetProperty("reason").GetString() == "priced_lines_only");
        Assert.Equal("For priced lines only. Not included: line 1.", label.GetProperty("text").GetString());
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    [Trait("Req", "EXP-09")]
    public async Task Supplied_rate_is_a_labeled_estimate_beside_the_default()
    {
        var line = new { id = "1", code = Unpriced, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip }, suppliedRate = new { amount = "12.50", paymentSystem = "dmepos", state = State } };
        var result = await PriceAsync(new { lines = new object[] { line, Line(CaneLine, id: "2") } });
        var refused = result.GetProperty("refusedRates").EnumerateArray().Select(r => r.GetProperty("reason").GetString()).ToList();
        if (refused.Count > 0)
        {
            Assert.Fail($"The supplied rate was refused: {string.Join(", ", refused)}");
        }

        var supplied = Estimate(result.GetProperty("supplied").GetProperty("lines"), "1");
        Assert.Equal("12.50", Allowed(supplied));
        var rate = supplied.GetProperty("facts").GetProperty("rateSource");
        Assert.Equal("user", rate.GetProperty("kind").GetString());
        Assert.False(rate.GetProperty("verified").GetBoolean());
    }

    // A rate for another payment system is refused; with no estimate at all, the problem still says why (ENG-13).
    [Fact]
    [Trait("Req", "ENG-13")]
    [Trait("Req", "RES-04")]
    public async Task A_refused_rate_on_an_unpriced_request_is_named_in_the_problem()
    {
        var line = new { id = "1", code = Unpriced, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip }, suppliedRate = new { amount = "12.50", paymentSystem = "physician-fee-schedule", state = State } };
        var response = await _client.Post("/api/v1/price", new { lines = new[] { line } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var refused = Assert.Single((await response.JsonAsync()).GetProperty("refusedRates").EnumerateArray());
        Assert.Equal(("1", "rate_mismatch"), (refused.GetProperty("line").GetString(), refused.GetProperty("reason").GetString()));
    }

    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "MCP-01")]
    public async Task Invalid_fields_are_each_named()
    {
        var lines = Enumerable.Range(1, 51).Select(i => Line(CaneLine, id: i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        Assert.Equal(["lines"], await ErrorsAsync(new { lines }));
        Assert.Contains("at most 50 lines", (await (await _client.Post("/api/v1/price", new { lines })).JsonAsync()).GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(["lines[0].charge", "lines[0].code"], await ErrorsAsync(new { lines = new[] { new { id = "1", code = "E01-00", dateOfService = "2026-05-01", charge = "12.345" } } }));
        Assert.Equal(["include[0]"], await ErrorsAsync(new { lines = new[] { CaneLine }, include = UnknownGroup }));
        Assert.Equal(["lines"], await ErrorsAsync(new { lines = Array.Empty<object>() }));
        Assert.Equal(["bundleId"], await ErrorsAsync(new { lines = new[] { CaneLine }, bundleId = "999" }));
        Assert.Equal(["publishedAsOf"], await ErrorsAsync(new { lines = new[] { CaneLine }, publishedAsOf = "2999-01-01" }));
    }

    // DSN-09: surrounding spaces are trimmed, codes and modifiers stored in uppercase, and a ZIP code's leading zero kept.
    [Fact]
    [Trait("Req", "DSN-09")]
    public async Task Typed_values_are_trimmed_and_stored_in_uppercase()
    {
        var typed = new { id = "1", code = $" {Cane.ToLowerInvariant()} ", modifiers = new[] { " nu" }, dateOfService = "2026-05-01", location = new { zip = $" {Zip} " } };
        Assert.StartsWith("0", Zip, StringComparison.Ordinal);

        // Synthetic: $100.00 only for the cane with NU in the ZIP code's state, so each value was read as stored.
        var estimate = Estimate((await PriceAsync(new { lines = new[] { typed } })).GetProperty("lines"));
        Assert.Equal("100.00", Allowed(estimate));
        Assert.Equal("local", estimate.GetProperty("facts").GetProperty("geographicBasis").GetString());
    }

    [Fact]
    [Trait("Req", "API-03")]
    public async Task Many_errors_are_listed_up_to_a_limit()
    {
        var include = Enumerable.Repeat("everything", 1000).ToArray();
        var errors = await ErrorsAsync(new { lines = new[] { CaneLine }, include });
        Assert.Equal(FieldError.MaxListed, errors.Length);
        Assert.Contains("request", errors);
    }

    [Theory]
    [Trait("Req", "API-03")]
    [Trait("Req", "MCP-01")]
    [InlineData("/api/v1/price")]
    [InlineData("/mcp")]
    public async Task A_body_over_the_limit_is_refused_unread(string path)
    {
        using var content = new ByteArrayContent(new byte[RequestLimits.MaxBody + 1]);
        content.Headers.ContentType = new("application/json");
        var response = await _client.PostAsync(new Uri(path, UriKind.Relative), content, Http.Cancel);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    [Trait("Req", "WS-03")]
    [Trait("Req", "ADJ-01")]
    [Trait("Req", "ADJ-02")]
    [Trait("Req", "ADJ-04")]
    [Trait("Req", "ADJ-10")]
    public async Task Clinician_settings_are_checked_by_name()
    {
        var wrong = new { providerType = "nurse", participation = "maybe", qpStatus = "yes", mipsPercent = "0.5%" };
        Assert.Equal(
            ["lines[0].qpStatus", "settings.mipsPercent", "settings.participation", "settings.providerType", "settings.qpStatus"],
            await ErrorsAsync(new { lines = new[] { Line(CaneLine, qpStatus: "maybe") }, settings = wrong }));
        // The most a clinician can lose is 9 percent, and the most it can gain is that times a scaling factor of 3 (42 CFR
        // 414.1405(b)(3) and (c), read 2027-01-02).
        foreach (var percent in (string[])["-9.01", "-20", "27.01"])
        {
            Assert.Equal(["settings.mipsPercent"], await ErrorsAsync(new { lines = new[] { CaneLine }, settings = new { mipsPercent = percent } }));
        }

        foreach (var percent in (string[])["-9", "27"])
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.Post("/api/v1/price", new { lines = new[] { CaneLine }, settings = new { mipsPercent = percent } })).StatusCode);
        }


        var miscased = Line(CaneLine);
        miscased["setting"] = "Facility";
        Assert.Equal(["lines[0].setting"], await ErrorsAsync(new { lines = new[] { miscased } }));

        var right = new { providerType = "nursePractitioner", participation = "nonAssigned", qpStatus = "qp", mipsPercent = "-2.25" };
        var response = await _client.Post("/api/v1/price", new { lines = new[] { Line(CaneLine, qpStatus: "notQp") }, settings = right });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // $1,000 by a conversion factor of 50, and $980 by the lower one of 49 for a center that missed quality reporting; half of it by
    // the area's wage index of 1.1 (synthetic).
    [Theory]
    [Trait("Req", "API-03")]
    [Trait("Req", "PS-06")]
    [InlineData(null, "1050.00")]
    [InlineData("unknown", "1050.00")]
    [InlineData("met", "1050.00")]
    [InlineData("notMet", "1029.00")]
    public async Task A_surgery_center_says_whether_it_met_quality_reporting(string? said, string rate)
    {
        api.Use(ForSurgeryCenters);
        var line = new { id = "1", code = Visit, dateOfService = "2026-05-01", setting = "asc", location = new { zip = Zip } };
        var response = await _client.Post("/api/v1/price", new { lines = new[] { line }, settings = new { ascQualityReporting = said } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Http.Cancel);
        Assert.Contains($"\"{rate}\"", body, StringComparison.Ordinal);

        Assert.Equal(["settings.ascQualityReporting"], await ErrorsAsync(new { lines = new[] { line }, settings = new { ascQualityReporting = "missed" } }));
    }

    [Fact]
    [Trait("Req", "ADJ-07")]
    [Trait("Req", "DSN-09")]
    [Trait("Req", "ENG-12")]
    public async Task Input_the_engine_refuses_is_invalid_with_its_field_never_unpriced()
    {
        // The synthetic deductible is $100, so $150 left cannot be; in a request of several lines too.
        var tooLarge = new { deductible = new Dictionary<string, object> { ["2026"] = new { status = "partlyMet", remaining = "150.00" } } };
        Assert.Equal(["settings.deductible.2026.remaining"], await ErrorsAsync(new { lines = new[] { CaneLine }, settings = tooLarge }));
        Assert.Equal(["settings.deductible.2026.remaining"], await ErrorsAsync(new { lines = new[] { CaneLine, Line(CaneLine, id: "2") }, settings = tooLarge }));

        // The engine's bounds on amounts are checked as the request is read, so each names its field.
        Assert.Equal(["lines[0].charge"], await ErrorsAsync(new { lines = new[] { Line(CaneLine, charge: "999999999.50") } }));
        Assert.Equal(["lines[0].suppliedRate.amount"], await ErrorsAsync(new { lines = new[] { new { id = "1", code = Cane, dateOfService = "2026-05-01", suppliedRate = new { amount = "0.00", paymentSystem = "dmepos" } } } }));

        Assert.Equal(["lines[0].units"], await ErrorsAsync(new { lines = new[] { new { id = "1", code = Drug, dateOfService = "2026-08-01", units = 1.2345m } } }));
        Assert.Equal(["referenceDates[0].date"], await ErrorsAsync(new { lines = new[] { DrugLine("1", "2026-12-10") }, referenceDates = new[] { new { lines = LineOne, date = "2026-12-10" } } }));
        Assert.Equal(["referenceDates"], await ErrorsAsync(new
        {
            lines = new[] { DrugLine("1", "2026-12-10") },
            referenceDates = new[] { new { lines = LineOne, date = "2026-09-30" }, new { lines = LineOne, date = "2026-09-29" } },
        }));
    }

    [Fact]
    [Trait("Req", "API-03")]
    public async Task Errors_never_repeat_free_text_from_the_request()
    {
        const string Marker = "zz-caller-text";
        var response = await _client.Post("/api/v1/price", new
        {
            lines = new[] { CaneLine },
            include = new[] { Marker },
            settings = new { deductible = new Dictionary<string, object> { [Marker] = new { status = "met" } } },
        });
        var body = await response.Content.ReadAsStringAsync(Http.Cancel);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(Marker, body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-19")]
    public async Task Published_as_of_prices_with_what_was_published_then()
    {
        var result = await PriceAsync(new { lines = new[] { CaneLine, Line(CaneLine, id: "2") }, publishedAsOf = "2026-03-01" });
        Assert.Equal("2026-03-01", result.GetProperty("publishedAsOf").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("bundleId").ValueKind);
        Assert.Contains("published_as_of", result.GetProperty("notes").EnumerateArray().Select(n => n.GetProperty("reason").GetString()));
    }

    [Fact]
    [Trait("Req", "ENG-06")]
    [Trait("Req", "WS-02")]
    public async Task Required_inputs_say_why()
    {
        var response = await _client.Post("/api/v1/required-inputs", new { lines = new[] { new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01" } } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var line = (await response.JsonAsync()).GetProperty("lines")[0];
        Assert.Equal(["dmepos"], line.GetProperty("paymentSystems").EnumerateArray().Select(s => s.GetString()));
        Assert.All(line.GetProperty("optional").EnumerateArray().Concat(line.GetProperty("required").EnumerateArray()), i => Assert.False(string.IsNullOrEmpty(i.GetProperty("reason").GetString())));
        Assert.Equal("dmepos.location", line.GetProperty("required").EnumerateArray().Single(i => i.GetProperty("input").GetString() == "zip").GetProperty("rule").GetString());

        // Every deductible choice it offers is one pricing accepts.
        var deductible = line.GetProperty("optional").EnumerateArray().Single(i => i.GetProperty("input").GetString() == "deductible");
        foreach (var choice in deductible.GetProperty("choices").EnumerateArray().Select(c => c.GetString()!))
        {
            var settings = new { deductible = new Dictionary<string, object> { ["2026"] = new { status = choice, remaining = choice == "partlyMet" ? "50.00" : null } } };
            await PriceAsync(new { lines = new[] { CaneLine }, settings });
        }
    }

    [Fact]
    [Trait("Req", "CODE-07")]
    [Trait("Req", "EXP-03")]
    public async Task Required_inputs_carry_the_codes_own_edits_with_their_rows()
    {
        var response = await _client.Post("/api/v1/required-inputs", new { lines = new[] { new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01" } } });
        var edit = Assert.Single((await response.JsonAsync()).GetProperty("lines")[0].GetProperty("edits").EnumerateArray());
        Assert.Equal(("common.mue", "Synthetic ncci-mue-dme-supplier data", "mue_limit_line"), (edit.GetProperty("rule").GetString(), edit.GetProperty("table").GetString(), edit.GetProperty("text").GetProperty("reason").GetString()));
        Assert.Equal(
            $"Up to 10 units of {Cane} on each claim line (adjudication indicator 1). CMS's rationale: Synthetic rationale.",
            edit.GetProperty("text").GetProperty("text").GetString());
        Assert.Equal(1, edit.GetProperty("source").GetProperty("row").GetInt32());
        Assert.Empty(edit.GetProperty("primaries").EnumerateArray());
    }

    [Fact]
    [Trait("Req", "EXP-08")]
    public async Task Policy_evaluation_returns_the_checks_alone()
    {
        var result = await (await _client.Post("/api/v1/policy-evaluation", new { lines = new[] { CaneLine } })).JsonAsync();
        var estimate = result.GetProperty("lines")[0].GetProperty("estimates")[0];
        Assert.NotEmpty(estimate.GetProperty("checks").EnumerateArray());
        Assert.False(estimate.TryGetProperty("amounts", out _));
    }

    [Fact]
    [Trait("Req", "EXP-01")]
    public async Task Explanation_of_a_replayed_bundle_gives_the_same_trace()
    {
        var priced = await PriceAsync(new { lines = new[] { CaneLine }, include = WithTrace });
        var explained = await (await _client.Post("/api/v1/explanations", new { lines = new[] { CaneLine }, bundleId = priced.GetProperty("bundleId").GetString() })).JsonAsync();
        Assert.Equal(
            Estimate(priced.GetProperty("lines")).GetProperty("trace").GetRawText(),
            explained.GetProperty("lines")[0].GetProperty("estimates")[0].GetProperty("trace").GetRawText());
    }

    // Synthetic: the cane is $100.00 to June 30 and $110.00 from July 1, 2026, in a release that replaces the first.
    [Fact]
    [Trait("Req", "EXP-07")]
    public async Task Two_dates_give_both_amounts_the_difference_and_what_changed()
    {
        api.Use(Repriced);
        var comparison = (await PriceAsync(new { lines = new[] { CaneLine }, compareDates = AcrossJuly })).GetProperty("comparison");
        Assert.Equal("dates", comparison.GetProperty("kind").GetString());
        Assert.Equal(["2026-05-01 2026-05-01 100.00", "2026-08-01 2026-08-01 110.00"], Points(comparison));
        var difference = Assert.Single(comparison.GetProperty("differences").EnumerateArray());
        Assert.Equal(["100.00", "110.00", "10.00", "10.0"], DifferenceFields.Select(f => difference.GetProperty(f).GetString()));
        var change = Assert.Single(comparison.GetProperty("changes").EnumerateArray());
        Assert.Equal("Synthetic equipment July 2026 replaced Synthetic equipment January 2026: Published amount $100.00 to $110.00", change.GetProperty("text").GetString());
    }

    // PS-04: one fee schedule pays the hospital for the test and the clinician for reading it, so each has its own amount and
    // its own difference, and neither is compared with the other.
    [Fact]
    [Trait("Req", "EXP-07")]
    [Trait("Req", "PS-04")]
    public async Task Two_dates_compare_the_hospitals_and_the_clinicians_part_each_with_its_own()
    {
        api.Use(ForPayees);
        var lines = new[] { new { id = "1", code = Mammogram, dateOfService = "2026-05-01", zip = Zip, setting = "outpatientHospital", ccn = GeneralCcn } };
        var comparison = (await PriceAsync(new { lines, compareDates = AcrossJuly })).GetProperty("comparison");
        Assert.All(comparison.GetProperty("points").EnumerateArray(), p => Assert.Equal(
            [("clinician", "60.00"), ("facility", "90.00")],
            p.GetProperty("lines").EnumerateArray().Select(l => (l.GetProperty("payee").GetString(), l.GetProperty("allowed").GetString())).Order()));
        Assert.Equal(
            [("clinician", "60.00", "0.00"), ("facility", "90.00", "0.00")],
            comparison.GetProperty("differences").EnumerateArray().Select(d => (d.GetProperty("payee").GetString(), d.GetProperty("to").GetString(), d.GetProperty("difference").GetString())).Order());
    }

    // ADJ-10: a year with one rate for every clinician is compared with each rate of a year that has two, both ways round.
    // Synthetic: 2 x $29.00 in 2025, then 2 x $30.00, or 2 x $31.00 for a qualifying APM participant.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "EXP-07")]
    public async Task Two_dates_compare_one_rate_for_every_clinician_with_each_of_two(bool backwards)
    {
        api.Use(AcrossTheFirstQualifyingYear);
        string[] dates = backwards ? ["2026-05-01", "2025-05-01"] : ["2025-05-01", "2026-05-01"];
        var lines = new[] { new { id = "1", code = PhysicianService, dateOfService = "2026-05-01", setting = "nonFacility", location = new { zip = Zip } } };
        var comparison = (await PriceAsync(new { lines, compareDates = dates })).GetProperty("comparison");
        Assert.Equal(
            backwards ? [("notQp", "60.00", "58.00", "-2.00", "-3.3"), ("qp", "62.00", "58.00", "-4.00", "-6.5")] : [("notQp", "58.00", "60.00", "2.00", "3.4"), ("qp", "58.00", "62.00", "4.00", "6.9")],
            comparison.GetProperty("differences").EnumerateArray().Select(d => (d.GetProperty("qpStatus").GetString(), d.GetProperty("from").GetString(), d.GetProperty("to").GetString(), d.GetProperty("difference").GetString(), d.GetProperty("percent").GetString())).Order());
        var changes = comparison.GetProperty("changes").EnumerateArray().Select(c => (Qp: c.GetProperty("qpStatus").GetString(), Text: c.GetProperty("text").GetString()!)).ToList();
        foreach (var (qp, name, factor) in new[] { ("notQp", "Conversion factor", 30), ("qp", "Conversion factor for qualifying Alternative Payment Model participants", 31) })
        {
            var (from, to) = backwards ? (factor, 29) : (29, factor);
            Assert.Contains(changes, c => c.Qp == qp && c.Text.EndsWith($": {name} {from} to {to}", StringComparison.Ordinal));
        }
    }

    // Synthetic: the cane is priced to June 30, the drug from its code's start on July 1 to September 30, 2026.
    [Fact]
    [Trait("Req", "EXP-07")]
    [Trait("Req", "ENG-11")]
    public async Task Range_is_priced_wherever_an_estimate_can_change_with_gaps_where_none_exists()
    {
        object[] lines = [CaneLine, DrugLine("2", "2026-05-01")];
        var comparison = (await PriceAsync(new { lines, dateRange = new { from = "2026-01-01", to = "2026-12-31" } })).GetProperty("comparison");
        Assert.Equal("range", comparison.GetProperty("kind").GetString());
        Assert.Equal(
            ["2026-01-01 2026-06-30 100.00 -", "2026-07-01 2026-09-30 - 30.00", "2026-10-01 2026-12-31 - -"],
            comparison.GetProperty("points").EnumerateArray().Select(p => $"{p.GetProperty("from").GetString()} {p.GetProperty("to").GetString()} {string.Join(' ', p.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("allowed").GetString() ?? "-"))}"));
        var gap = comparison.GetProperty("points")[2].GetProperty("lines")[0];
        Assert.Equal("unavailable", gap.GetProperty("status").GetString());
        Assert.Equal("no_data_for_date", gap.GetProperty("reason").GetProperty("reason").GetString());
        Assert.Empty(comparison.GetProperty("differences").EnumerateArray());

        // The drug data ends on October 1, which changes nothing for the cane alone: one gap from July.
        var cane = (await PriceAsync(new { lines = new[] { CaneLine }, dateRange = new { from = "2026-01-01", to = "2026-12-31" } })).GetProperty("comparison");
        Assert.Equal(["2026-01-01 2026-06-30 100.00", "2026-07-01 2026-12-31 "], Points(cane));
    }

    [Fact]
    [Trait("Req", "EXP-07")]
    [Trait("Req", "API-03")]
    public async Task Comparison_fields_are_checked()
    {
        Assert.Equal(["compareDates"], await ErrorsAsync(new { lines = new[] { CaneLine }, compareDates = OneDate }));
        Assert.Equal(["dateRange"], await ErrorsAsync(new { lines = new[] { CaneLine }, compareDates = AcrossJuly, dateRange = new { from = "2026-01-01", to = "2026-02-01" } }));
        Assert.Equal(["dateRange"], await ErrorsAsync(new { lines = new[] { CaneLine }, dateRange = new { from = "2026-02-01", to = "2026-01-01" } }));
        Assert.Equal(["dateRange"], await ErrorsAsync(new { lines = new[] { CaneLine }, dateRange = new { from = "2016-01-01", to = "2026-01-01" } }));

        // Synthetic: a sequestration rate that changes every month, so five years have more than 60 points.
        api.Use(Snapshot with
        {
            Policy = new Engine.Policy([.. Enumerable.Range(0, 61).Select(m => new Engine.PolicyParameter(
                Engine.Policy.Sequestration, On("2026-01-01").AddMonths(m), On("2026-01-01").AddMonths(m + 1), null, 0.02m, Source))]),
        });
        Assert.Equal(["dateRange"], await ErrorsAsync(new { lines = new[] { CaneLine }, dateRange = new { from = "2026-01-01", to = "2031-01-31" } }));
    }

    private static string[] Points(JsonElement comparison) =>
        [.. comparison.GetProperty("points").EnumerateArray().Select(p => $"{p.GetProperty("from").GetString()} {p.GetProperty("to").GetString()} {p.GetProperty("lines")[0].GetProperty("allowed").GetString()}")];

    private static string?[] Effective(JsonElement source) => [source.GetProperty("effective").GetProperty("from").GetString(), source.GetProperty("effective").GetProperty("to").GetString()];

    private static object DrugLine(string id, string date) => new { id, code = Drug, dateOfService = date, units = 3 };

    private static Dictionary<string, object?> Line(object line, string? id = null, string? date = null, string? charge = null, string? qpStatus = null)
    {
        var fields = JsonSerializer.SerializeToElement(line, ApiFactory.Json).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        if (qpStatus is not null)
        {
            fields["qpStatus"] = qpStatus;
        }

        fields["id"] = id ?? fields["id"];
        fields["dateOfService"] = date ?? fields["dateOfService"];
        if (charge is not null)
        {
            fields["charge"] = charge;
        }

        return fields;
    }

    private static JsonElement Line(JsonElement lines, string id) => lines.EnumerateArray().Single(l => l.GetProperty("id").GetString() == id);

    private static JsonElement Estimate(JsonElement lines, string id = "1") => Assert.Single(Line(lines, id).GetProperty("estimates").EnumerateArray());

    private static string? Allowed(JsonElement estimate) => estimate.GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString();

    private static string?[] Split(JsonElement estimate) =>
        [.. AmountFields.Select(a => estimate.GetProperty("amounts").GetProperty(a).GetProperty("value").GetString())];

    private static string[] Scenarios(JsonElement amount) =>
        [.. amount.GetProperty("scenarios").EnumerateArray().Select(s => $"{s.GetProperty("deductible").GetString()} {s.GetProperty("value").GetString()}")];

    private static string[] Ranges(JsonElement ranges) =>
        [.. ranges.EnumerateArray().Select(r => $"{r.GetProperty("from").GetString()} {r.GetProperty("to").GetString()}")];

    private static string? Value(JsonElement step) => step.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : string.Empty;

    private async Task<JsonElement> PriceAsync(object body)
    {
        var response = await _client.Post("/api/v1/price", body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Http.Cancel));
        return await response.JsonAsync();
    }

    private async Task<string[]> ErrorsAsync(object body)
    {
        var response = await _client.Post("/api/v1/price", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return [.. (await response.JsonAsync()).GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString()!).Order()];
    }

    public sealed class Factory : ApiFactory
    {
        public void Use(Engine.Snapshot snapshot, Catalog.DataCatalog? catalog = null) => Services.GetRequiredService<Snapshots>().Use(snapshot, catalog);
    }
}
