using System.Net;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>Search of loaded codes and modifiers (SRCH-01, SRCH-03). The descriptions are synthetic.</summary>
public sealed class SearchApiTests(SearchApiTests.Factory api) : IClassFixture<SearchApiTests.Factory>
{
    private static readonly string[] ItemFields = ["code", "matched"];

    [Theory]
    [Trait("Req", "SRCH-01")]
    [Trait("Req", "SRCH-03")]
    [InlineData("e0100", "E0100", "exact")]
    [InlineData("E01", "E0100", "prefix")]
    [InlineData("folding walkers", "E0135", "words")]
    [InlineData("walkr", "E0135", "similar")]
    public async Task Finds_by_code_words_or_likeness(string q, string code, string matched)
    {
        var found = await (await api.As("searcher").Post("/api/v1/codes/search", new { q, date = "2026-05-01" })).JsonAsync();
        var first = found.GetProperty("items")[0];
        Assert.Equal([code, matched], ItemFields.Select(p => first.GetProperty(p).GetString()));
    }

    [Fact]
    [Trait("Req", "SRCH-04")]
    public async Task Searches_only_what_is_loaded_for_the_date()
    {
        var found = await (await api.As("searcher").Post("/api/v1/codes/search", new { q = "E0100", date = "2024-05-01" })).JsonAsync();
        Assert.Empty(found.GetProperty("items").EnumerateArray());
    }

    [Fact]
    [Trait("Req", "SRCH-01")]
    public async Task Finds_modifiers()
    {
        var found = await (await api.As("searcher").Post("/api/v1/modifiers/search", new { q = "new equipment", date = "2026-05-01" })).JsonAsync();
        Assert.Equal("NU", found.GetProperty("items")[0].GetProperty("code").GetString());
    }

    [Theory]
    [Trait("Req", "SEC-03")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Empty_or_long_search_is_refused(string q)
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await api.As("searcher").Post("/api/v1/codes/search", new { q })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.As("searcher").Post("/api/v1/codes/search", new { q = new string('a', 101) })).StatusCode);
    }

    public sealed class Factory : ApiFactory
    {
        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
        }
    }
}
