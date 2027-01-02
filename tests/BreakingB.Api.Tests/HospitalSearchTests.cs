using System.Net;
using System.Text.Json;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;

namespace BreakingB.Api.Tests;

/// <summary>Finding the hospital whose CCN sets the OPPS wage index (PS-06). The hospitals are synthetic.</summary>
public sealed class HospitalSearchTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    [Theory]
    [Trait("Req", "PS-06")]
    [InlineData("synthetic gen", "name")]
    [InlineData("General Synth", "name")]
    [InlineData("syn001", "ccn")]
    public async Task Finds_a_hospital_by_name_words_or_ccn(string q, string matched)
    {
        var first = (await SearchAsync(q)).GetProperty("items")[0];
        Assert.Equal(GeneralCcn, first.GetProperty("ccn").GetString());
        Assert.Equal("SYNTHETIC GENERAL HOSPITAL", first.GetProperty("name").GetString());
        Assert.Equal(matched, first.GetProperty("matched").GetString());
    }

    [Fact]
    [Trait("Req", "PS-06")]
    public async Task Finds_a_hospital_by_its_npi_in_the_provider_specific_file()
    {
        var item = Assert.Single((await SearchAsync(GeneralNpi)).GetProperty("items").EnumerateArray());
        Assert.Equal(GeneralCcn, item.GetProperty("ccn").GetString());
        Assert.Equal("npi", item.GetProperty("matched").GetString());
    }

    [Fact]
    [Trait("Req", "PS-06")]
    public async Task Words_match_the_start_of_name_words_and_list_alphabetically()
    {
        var items = (await SearchAsync("synthetic")).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["SYN001", "SYN002"], items.Select(i => i.GetProperty("ccn").GetString()));
        Assert.True(items[1].GetProperty("ruralSoleCommunity").GetBoolean());
        Assert.Empty((await SearchAsync("ospital")).GetProperty("items").EnumerateArray());
    }

    [Theory]
    [Trait("Req", "PS-06")]
    [Trait("Req", "DSN-09")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("HOSPITAL HOSPITAL HOSPITAL HOSPITAL HOSPITAL HOSPITAL HOSPITAL HOSPITAL HOSPITAL HOSPITAL HOSPITAL HOSPITAL")]
    public async Task An_empty_or_too_long_search_names_the_field(string? q)
    {
        var response = await api.As("searcher").Post("/api/v1/hospitals/search", new { q, date = "2026-05-01" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = Assert.Single((await response.JsonAsync()).GetProperty("errors").EnumerateArray());
        Assert.Equal("q", error.GetProperty("field").GetString());
    }

    // The synthetic visit at the synthetic hospital, wage index 1: 100 x 0.6 x 1 + 100 x 0.4 = $100.00 allowed. Its
    // copayment, $20.00, is the patient's share once the deductible is met; Medicare pays the rest less 2 percent sequestration.
    [Fact]
    [Trait("Req", "PS-06")]
    public async Task A_visit_is_priced_at_the_hospital_its_ccn_names()
    {
        var response = await api.As("searcher").Post("/api/v1/price", new
        {
            lines = new[] { new { id = "1", code = Visit, dateOfService = "2026-05-01", setting = "outpatientHospital", location = new { ccn = "syn001" } } },
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var estimate = Assert.Single((await response.JsonAsync()).GetProperty("lines")[0].GetProperty("estimates").EnumerateArray());
        Assert.Equal("opps", estimate.GetProperty("paymentSystem").GetString());
        var amounts = estimate.GetProperty("amounts");
        Assert.Equal("100.00", amounts.GetProperty("allowed").GetProperty("value").GetString());
        Assert.Equal(
            ["met 78.40", "notMet 0.00"],
            amounts.GetProperty("medicarePayment").GetProperty("scenarios").EnumerateArray().Select(s => $"{s.GetProperty("deductible").GetString()} {s.GetProperty("value").GetString()}"));
    }

    // The impact file leaves out a children's hospital; the Provider Specific File places it, and the enrollments name it.
    [Fact]
    [Trait("Req", "PS-06")]
    public async Task Finds_a_hospital_the_impact_file_leaves_out_by_the_name_it_is_enrolled_under()
    {
        var item = Assert.Single((await SearchAsync("madeup child")).GetProperty("items").EnumerateArray());
        Assert.Equal(
            (ChildrensCcn, "MADEUP CHILDRENS HOSPITAL", new string('9', 5), false, "name"),
            (item.GetProperty("ccn").GetString(), item.GetProperty("name").GetString(), item.GetProperty("cbsa").GetString(), item.GetProperty("ruralSoleCommunity").GetBoolean(), item.GetProperty("matched").GetString()));
        Assert.Equal("ccn", (await SearchAsync(ChildrensCcn)).GetProperty("items")[0].GetProperty("matched").GetString());
    }

    // A hospital only the Provider Specific File has, without a name in any list, is still one the OPPS pays: its CCN or NPI
    // is taken, and no word finds it.
    [Fact]
    [Trait("Req", "PS-06")]
    public async Task A_hospital_no_list_names_is_found_by_its_identifiers_only()
    {
        foreach (var (q, matched) in new[] { (UnnamedCcn, "ccn"), (UnnamedNpi, "npi") })
        {
            var item = Assert.Single((await SearchAsync(q)).GetProperty("items").EnumerateArray());
            Assert.Equal(
                (UnnamedCcn, "CMS lists no name for this hospital", matched),
                (item.GetProperty("ccn").GetString(), item.GetProperty("name").GetString(), item.GetProperty("matched").GetString()));
        }

        Assert.DoesNotContain((await SearchAsync("hospital")).GetProperty("items").EnumerateArray(), i => i.GetProperty("ccn").GetString() == UnnamedCcn);
    }

    // Its wage index is its area's in the inpatient table, 1.2: 100 x 0.6 x 1.2 + 100 x 0.4 = $112.00, labeled as worked
    // out from its record, and leaving out what Medicare pays it through its cost report.
    [Fact]
    [Trait("Req", "PS-06")]
    public async Task A_visit_at_a_hospital_the_impact_file_leaves_out_is_priced_from_its_record()
    {
        var response = await api.As("searcher").Post("/api/v1/price", new
        {
            lines = new[] { new { id = "1", code = Visit, dateOfService = "2026-05-01", setting = "outpatientHospital", location = new { ccn = ChildrensCcn } } },
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var estimate = Assert.Single((await response.JsonAsync()).GetProperty("lines")[0].GetProperty("estimates").EnumerateArray());
        Assert.Equal("112.00", estimate.GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
        var labels = estimate.GetProperty("facts").GetProperty("defaults").EnumerateArray().Select(l => l.GetProperty("reason").GetString()).ToList();
        Assert.Contains("psf_wage_index", labels);
        Assert.Contains("cost_report_payments", labels);
    }

    private async Task<JsonElement> SearchAsync(string q)
    {
        var response = await api.As("searcher").Post("/api/v1/hospitals/search", new { q, date = "2026-05-01" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.JsonAsync();
    }
}
