using System.Net;
using Dapper;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>Search of loaded codes and modifiers (SRCH-01, SRCH-03). The descriptions are synthetic.</summary>
public sealed class SearchApiTests(SearchApiTests.Factory api) : IClassFixture<SearchApiTests.Factory>
{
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
        Assert.Equal([code, matched], new[] { "code", "matched" }.Select(p => first.GetProperty(p).GetString()));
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
            await using var connection = await Database.Source.OpenConnectionAsync();
            await connection.ExecuteAsync(
                """
                INSERT INTO release.dataset (id, title) VALUES ('hcpcs', 'HCPCS codes');
                INSERT INTO release.terms (id, source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
                VALUES ('00000000-0000-7000-8000-000000000010', 'https://www.cms.gov/h', '2026-12-01', 'test', true, true, true, true, false);
                INSERT INTO release.release (id, dataset_id, name, year, landing_url, link, status, service_dates, published_at, first_observed_at)
                VALUES ('00000000-0000-7000-8000-000000000011', 'hcpcs', 'Synthetic', 2026, 'https://www.cms.gov/h', 'https://www.cms.gov/h.zip',
                  'published', '[2026-01-01,2027-01-01)', now(), now());
                INSERT INTO release.artifact (id, release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
                VALUES ('00000000-0000-7000-8000-000000000012', '00000000-0000-7000-8000-000000000011', 'h.zip', 'https://www.cms.gov/h',
                  'https://www.cms.gov/h.zip', repeat('b', 64), 10, 'download', '00000000-0000-7000-8000-000000000010', now());
                INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
                SELECT '00000000-0000-7000-8000-000000000011', '[2026-01-01,2027-01-01)', code, short, long, '2000-01-01', '{}', '00000000-0000-7000-8000-000000000012', 'h.txt', n
                FROM (VALUES ('E0100', 'Synthetic cane', 'Synthetic cane, any material', 1), ('E0135', 'Synthetic walker', 'Synthetic walker, folding', 2),
                  ('A0428', 'Synthetic transport', 'Synthetic ground transport', 3)) v(code, short, long, n);
                INSERT INTO ref.hcpcs_modifier (release_id, service_dates, modifier, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
                VALUES ('00000000-0000-7000-8000-000000000011', '[2026-01-01,2027-01-01)', 'NU', 'Synthetic new equipment', 'Synthetic: new equipment', '2000-01-01', '{}',
                  '00000000-0000-7000-8000-000000000012', 'h.txt', 4);
                """);
        }
    }
}
