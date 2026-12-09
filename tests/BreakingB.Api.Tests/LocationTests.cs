using System.Globalization;
using System.Net;
using System.Text.Json;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;

namespace BreakingB.Api.Tests;

/// <summary>A ZIP code looked up as pricing reads it (GEO-04). The ZIP codes are made up.</summary>
public sealed class LocationTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    [Theory]
    [Trait("Req", "GEO-04")]
    [InlineData("")]
    [InlineData("-")]
    public async Task A_listed_zip_code_gives_its_state_and_locality(string separator)
    {
        var found = await ResolveAsync(Zip + separator + "1234", "2026-05-01");
        Assert.Equal("found", found.GetProperty("status").GetString());
        Assert.Equal(Zip, found.GetProperty("zip").GetString());
        Assert.Equal(State, found.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, found.GetProperty("reason").ValueKind);
    }

    [Fact]
    [Trait("Req", "GEO-04")]
    public async Task A_well_formed_zip_code_cms_does_not_list_says_so_and_nothing_replaces_it()
    {
        var missing = 20.ToString("D5", CultureInfo.InvariantCulture);
        var found = await ResolveAsync(missing, "2026-05-01");
        Assert.Equal("notFound", found.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, found.GetProperty("state").ValueKind);
        Assert.Equal("zip_unknown", found.GetProperty("reason").GetProperty("reason").GetString());
        Assert.Equal(
            $"CMS's ZIP code file for 2026-05-01 does not list {missing}. New ZIP codes can be missing from it.",
            found.GetProperty("reason").GetProperty("text").GetString());
        Assert.Empty(found.GetProperty("nearby").EnumerateArray());
    }

    [Fact]
    [Trait("Req", "GEO-04")]
    public async Task A_date_without_zip_code_data_is_not_a_missing_zip_code()
    {
        var found = await ResolveAsync(Zip, "2024-05-01");
        Assert.Equal("noData", found.GetProperty("status").GetString());
        Assert.Equal("no_data_for_date", found.GetProperty("reason").GetProperty("reason").GetString());
    }

    [Theory]
    [Trait("Req", "GEO-04")]
    [Trait("Req", "DSN-09")]
    [InlineData("1234")]
    [InlineData("12345-12")]
    [InlineData("ABCDE")]
    public async Task A_malformed_zip_code_names_the_field(string zip)
    {
        var response = await api.As("locator").Post("/api/v1/locations/resolve", new { zip, date = "2026-05-01" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = Assert.Single((await response.JsonAsync()).GetProperty("errors").EnumerateArray());
        Assert.Equal("zip", error.GetProperty("field").GetString());
        Assert.Equal("Enter five digits, or nine.", error.GetProperty("message").GetString());
    }

    private async Task<JsonElement> ResolveAsync(string zip, string date)
    {
        var response = await api.As("locator").Post("/api/v1/locations/resolve", new { zip, date });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.JsonAsync();
    }
}
