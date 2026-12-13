using System.Net;
using BreakingB.Pricing.Contract;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;

namespace BreakingB.Api.Tests;

/// <summary>
/// Finding a county, and the CBSA CMS's county to CBSA crosswalk places it in (WS-01). The county and CBSA are the
/// synthetic ones of <see cref="TestWorld.ForZipAreas"/>.
/// </summary>
public sealed class CountySearchTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private static readonly DateOnly Day = new(2026, 5, 1);

    [Theory]
    [Trait("Req", "WS-01")]
    [Trait("Req", "GEO-03")]
    [InlineData("somewhere")]
    [InlineData("Some XX")]
    [InlineData("xx")]
    public void Finds_a_county_by_the_start_of_its_name_and_state_words(string q)
    {
        var item = Assert.Single(CountyService.Search(ForZipAreas, q, Day).Items);
        Assert.Equal(new CountyItem(County(), "SOMEWHERE", State, new string('7', 5), "Synthetic Urban"), item);
    }

    [Fact]
    [Trait("Req", "WS-01")]
    public void Finds_a_county_by_its_fips_code_and_nothing_by_the_middle_of_a_word()
    {
        Assert.Equal(County(), Assert.Single(CountyService.Search(ForZipAreas, County(), Day).Items).Fips);
        Assert.Empty(CountyService.Search(ForZipAreas, "omewhere", Day).Items);
        Assert.Empty(CountyService.Search(ForZipAreas, "somewhere yy", Day).Items);
    }

    [Fact]
    [Trait("Req", "WS-01")]
    public void Without_a_crosswalk_for_the_date_the_latest_loaded_is_searched_and_without_any_nothing_is_found()
    {
        Assert.Single(CountyService.Search(ForZipAreas, "somewhere", new DateOnly(2031, 1, 1)).Items);
        Assert.Empty(CountyService.Search(Snapshot, "somewhere", Day).Items);
    }

    [Theory]
    [Trait("Req", "WS-01")]
    [Trait("Req", "DSN-09")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("COUNTY COUNTY COUNTY COUNTY COUNTY COUNTY COUNTY COUNTY COUNTY COUNTY COUNTY COUNTY COUNTY COUNTY COUNTY COUNTY")]
    public async Task An_empty_or_too_long_search_names_the_field(string? q)
    {
        var response = await api.As("searcher").Post("/api/v1/counties/search", new { q, date = "2026-05-01" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = Assert.Single((await response.JsonAsync()).GetProperty("errors").EnumerateArray());
        Assert.Equal("q", error.GetProperty("field").GetString());
    }

    // The synthetic county's FIPS code, built at run time.
    private static string County() => 1001.ToString("D5", System.Globalization.CultureInfo.InvariantCulture);
}
