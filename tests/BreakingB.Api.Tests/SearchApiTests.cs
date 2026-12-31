using System.Net;
using System.Text.Json;
using BreakingB.Catalog;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>Search of loaded codes and modifiers (SRCH-01, SRCH-03). The descriptions are synthetic.</summary>
public sealed class SearchApiTests(SearchApiTests.Factory api) : IClassFixture<SearchApiTests.Factory>
{
    private static readonly string[] ItemFields = ["code", "matched"];
    private static readonly string[] DescriptionFields = ["text", "type", "source"];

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

    // Synthetic matches, each kind out of place: a person reads the closest kind first, and a family of codes together.
    [Fact]
    [Trait("Req", "SRCH-02")]
    public void Matches_read_by_kind_then_by_code()
    {
        static SearchItem Match(string code, string text, string matched) =>
            new(code, text, null, matched) { Descriptions = [new(text, "long", "CMS")] };
        SearchItem[] best =
        [
            Match("E0149", "Rolling walker", "words"), Match("E0100", "Cane", "meaning"), Match("E0143", "Folding walker", "words"),
            Match("E0135", "Walker, folding", "words"), Match("E0130", "WALKER rigid", "words"), Match("E0105", "Walkers", "similar"), Match("E0101", "Synthetic wakler", "similar"),
            Match("A0001", "Crutches", "meaning"), Match("WALKER1", "Synthetic", "prefix"), Match("WALKER", "Synthetic", "exact"),
        ];

        Assert.Equal(
            ["WALKER", "WALKER1", "E0130", "E0135", "E0143", "E0149", "E0105", "E0101", "E0100", "A0001"],
            SearchService.InReadingOrder(best, "walker").Select(i => i.Code));
    }

    // What a list shows without a heading has the words typed: near spellings come after, whatever their descriptions start with.
    [Fact]
    [Trait("Req", "SRCH-02")]
    public async Task A_near_spelling_never_comes_before_a_code_that_has_the_words()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            """
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
            SELECT c.release_id, c.service_dates, v.code, NULL, v.words, c.added, '{}', c.artifact_id, 'h.txt', 9000 + v.n
            FROM ref.hcpcs_code c, (VALUES ('V8001', 'Walker, rigid, synthetic height', 1), ('V8002', 'Walking boot, synthetic', 2), ('V8000', 'Synthetic crutch used to walk', 3)) v(code, words, n)
            WHERE c.code = 'E0100'
            """);
        try
        {
            foreach (var step in new[] { null, "first" })
            {
                var found = await (await api.As("searcher").Post("/api/v1/codes/search", new { q = "walk", date = "2026-05-01", step })).JsonAsync();
                var matched = found.GetProperty("items").EnumerateArray().Select(i => (Code: i.GetProperty("code").GetString(), Close: i.GetProperty("matched").GetString() is "similar" or "meaning")).ToList();
                Assert.Equal(["V8002", "V8000"], matched.TakeWhile(m => !m.Close).Select(m => m.Code));
                Assert.All(matched.Skip(2), m => Assert.True(m.Close, m.Code));
            }
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM ref.hcpcs_code WHERE code LIKE 'V800%'");
        }
    }

    [Fact]
    [Trait("Req", "SRCH-02")]
    public async Task A_search_says_whether_more_matched_than_it_lists()
    {
        async Task<JsonElement> SearchAsync(string q) => await (await api.As("searcher").Post("/api/v1/codes/search", new { q, date = "2026-05-01" })).JsonAsync();
        Assert.False((await SearchAsync("E0100")).GetProperty("more").GetBoolean());
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            """
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
            SELECT c.release_id, c.service_dates, 'V' || lpad(i::text, 4, '0'), 'Synthetic', 'Quixotic item ' || i, c.added, '{}', c.artifact_id, 'h.txt', 9000 + i
            FROM ref.hcpcs_code c, generate_series(1, 21) i WHERE c.code = 'E0100';
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
            SELECT c.release_id, c.service_dates, 'V9999', 'Synthetic', 'Quixotic cannula', c.added, '{}', c.artifact_id, 'h.txt', 9999 FROM ref.hcpcs_code c WHERE c.code = 'E0100'
            """);
        try
        {
            var found = await SearchAsync("quixotic");
            Assert.True(found.GetProperty("more").GetBoolean());
            Assert.Equal(20, found.GetProperty("items").GetArrayLength());

            // Beside real matches a spelling must be near: a cannula is no cane.
            Assert.DoesNotContain((await SearchAsync("cane")).GetProperty("items").EnumerateArray(), i => i.GetProperty("code").GetString() == "V9999");
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM ref.hcpcs_code WHERE long_description LIKE 'Quixotic%'");
        }
    }

    [Fact]
    [Trait("Req", "SRCH-04")]
    public async Task Searches_only_what_is_loaded_for_the_date()
    {
        var found = await (await api.As("searcher").Post("/api/v1/codes/search", new { q = "E0100", date = "2024-05-01" })).JsonAsync();
        Assert.Empty(found.GetProperty("items").EnumerateArray());
    }

    [Fact]
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "ING-23")]
    public async Task Code_search_offers_the_listed_code_set_for_a_date_not_loaded()
    {
        var unloaded = await (await api.As("searcher").Post("/api/v1/codes/search", new { q = "E0100", date = "2025-05-01" })).JsonAsync();
        Assert.Equal([Factory.ListedCodes], unloaded.GetProperty("load").EnumerateArray().Select(r => r.GetGuid()));
        var loaded = await (await api.As("searcher").Post("/api/v1/codes/search", new { q = "E0100", date = "2026-05-01" })).JsonAsync();
        Assert.Equal(JsonValueKind.Null, loaded.GetProperty("load").ValueKind);
    }

    [Fact]
    [Trait("Req", "SRCH-01")]
    public async Task Finds_modifiers()
    {
        var found = await (await api.As("searcher").Post("/api/v1/modifiers/search", new { q = "new equipment", date = "2026-05-01" })).JsonAsync();
        Assert.Equal("NU", found.GetProperty("items")[0].GetProperty("code").GetString());
    }

    // CMS's code file lists Level II modifiers only, so those of CPT come from the confirmed payment rules and the fee schedule's
    // own rows, and only while the channel serves CPT content (CPT-10). The modifiers are built from their shape.
    [Fact]
    [Trait("Req", "MOD-02")]
    [Trait("Req", "CPT-10")]
    public async Task Finds_the_modifiers_of_cpt_only_while_the_channel_serves_them()
    {
        var (professional, stopped, bilateral, listed) = ("0" + "Y", "0" + "X", "0" + "Z", "0" + "W");
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title, checked_at) VALUES ('physician-fee-schedule', 'Synthetic physician data', now()) ON CONFLICT DO NOTHING;
            INSERT INTO release.release (id, dataset_id, name, year, landing_url, link, status, service_dates, published_at, first_observed_at)
            VALUES ('00000000-0000-7000-8000-000000000071', 'physician-fee-schedule', 'Synthetic modifiers', 2026, 'https://www.cms.gov/m', 'https://www.cms.gov/m.zip', 'published', '[2026-01-01,2027-01-01)', now(), now());
            INSERT INTO release.artifact (id, release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
            VALUES ('00000000-0000-7000-8000-000000000072', '00000000-0000-7000-8000-000000000071', 'm.zip', 'https://www.cms.gov/m', 'https://www.cms.gov/m.zip', repeat('8', 64), 10, 'download',
              '00000000-0000-7000-8000-000000000010', now());
            INSERT INTO ref.rate_pfs (release_id, service_dates, code, modifier, status, work, pe_nonfacility, pe_facility, malpractice, pctc, global_days, multiple_procedure, bilateral, assistant,
              co_surgeons, team, imaging_family, conversion_factor, opps_pe_nonfacility, opps_pe_facility, opps_malpractice, not_applicable, artifact_id, source_member, source_row)
            SELECT '00000000-0000-7000-8000-000000000071', '[2026-01-01,2027-01-01)', code, modifier, 'A', 1, 1, 1, 1, '1', 'XXX', '0', '0', '0', '0', '0', '99', 30, 0, 0, 0, '{}',
              '00000000-0000-7000-8000-000000000072', 'm.txt', n
            FROM (VALUES ('G0101', '', 1), ('G0101', 'TC', 2), ('G0101', @professional, 3), ('G0105', '', 4), ('G0105', @stopped, 5)) v(code, modifier, n);
            INSERT INTO release.document (id, title) VALUES ('synthetic-manual', 'Synthetic manual');
            INSERT INTO release.document_version (id, document_id, url, sha256, byte_length, retrieved_at, terms_id, list_version, level_one)
            VALUES ('00000000-0000-7000-8000-000000000073', 'synthetic-manual', 'https://www.cms.gov/synthetic.pdf', repeat('9', 64), 10, now(), '00000000-0000-7000-8000-000000000010', 1, 'unknown');
            INSERT INTO release.payment_modifier_reading (version_id, role, modifiers, words) VALUES
              ('00000000-0000-7000-8000-000000000073', 'separate-payment', ARRAY[@listed, @bilateral], 'Synthetic: ' || @listed || ' (staged work by the same physician), or ' || @bilateral || '.');
            INSERT INTO ops.payment_modifier (role, modifiers, cms_modifiers, confirmed_by) VALUES
              ('bilateral', ARRAY[@bilateral], ARRAY[@bilateral], 'admin'), ('separate-payment', ARRAY[@listed, @bilateral], ARRAY[@listed, @bilateral], 'admin'),
              ('preventive-bone-mass', ARRAY['G0130'], ARRAY['G0130'], 'admin');
            INSERT INTO release.license_text (sha256, source_url, body) VALUES (repeat('1', 64), 'https://www.cms.gov/l', 'Synthetic license text.');
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by, purpose) VALUES (repeat('1', 64), 'https://www.cms.gov/l', 'admin', 'download');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', '{"mode": "download", "channels": {"rest": false, "web": false}}', 'admin');
            """,
            new { professional, stopped, bilateral, listed });
        var gates = api.Services.GetRequiredService<BreakingB.Api.Hosting.InstanceGates>();
        async Task<List<(string? Code, string? Text, string? Source, string? Matched)>> SearchAsync(string q) =>
        [
            .. (await (await api.As("searcher").Post("/api/v1/modifiers/search", new { q, date = "2026-05-01" })).JsonAsync()).GetProperty("items").EnumerateArray().Select(i =>
                (i.GetProperty("code").GetString(), i.GetProperty("description").GetString(), i.GetProperty("descriptions")[0].GetProperty("source").GetString(), i.GetProperty("matched").GetString())),
        ];
        try
        {
            await gates.RefreshAsync(Http.Cancel);
            Assert.Empty(await SearchAsync(bilateral));
            Assert.Empty(await SearchAsync("bilateral"));

            await connection.ExecuteAsync("""UPDATE ops.setting SET value = '{"mode": "download", "channels": {"rest": true, "web": true}}' WHERE key = 'cpt'""");
            await gates.RefreshAsync(Http.Cancel);

            // By the modifier, its start, or words of what it does; a role that names one modifier says more than a list it is in.
            Assert.Equal([(bilateral, "Bilateral procedure", "Breaking B", "exact")], await SearchAsync(bilateral));
            Assert.Equal([(bilateral, "Bilateral procedure", "Breaking B", "words")], await SearchAsync("bilat proc"));
            Assert.Equal([(professional, "Professional component", "Breaking B", "exact")], await SearchAsync(professional));
            Assert.Equal([(stopped, "Procedure started but stopped early", "Breaking B", "exact")], await SearchAsync(stopped));
            Assert.Equal([(listed, "Staged work by the same physician", "CMS", "exact")], await SearchAsync(listed));
            Assert.Equal([listed, stopped, professional, bilateral], (await SearchAsync("0")).Select(i => i.Code));

            // A role that lists codes gives no modifier, and Level II's are found as before.
            Assert.DoesNotContain(await SearchAsync("G0"), i => i.Code == "G0130");
            Assert.Equal("NU", (await SearchAsync("new equipment"))[0].Code);
        }
        finally
        {
            await connection.ExecuteAsync(
                """
                DELETE FROM ops.setting WHERE key = 'cpt'; DELETE FROM ops.license_acceptance; DELETE FROM release.license_text;
                DELETE FROM ops.payment_modifier; DELETE FROM release.payment_modifier_reading; DELETE FROM release.document_version WHERE id = '00000000-0000-7000-8000-000000000073'; DELETE FROM release.document WHERE id = 'synthetic-manual';
                DELETE FROM ref.rate_pfs WHERE release_id = '00000000-0000-7000-8000-000000000071'; DELETE FROM release.artifact WHERE id = '00000000-0000-7000-8000-000000000072';
                DELETE FROM release.release WHERE id = '00000000-0000-7000-8000-000000000071';
                """);
            await gates.RefreshAsync(Http.Cancel);
        }
    }

    // Every confirmed payment rule that lists modifiers has words for them, so none is left out of the search (MOD-02).
    [Fact]
    [Trait("Req", "MOD-02")]
    public void Every_payment_modifier_role_is_named_in_the_search() =>
        Assert.Equal(BreakingB.Admin.PaymentModifiers.Roles.Where(r => !r.Codes).Select(r => r.Role), CptModifiers.Names.Keys.Order(StringComparer.Ordinal));

    [Theory]
    [Trait("Req", "SEC-03")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Empty_or_long_search_is_refused(string q)
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await api.As("searcher").Post("/api/v1/codes/search", new { q })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.As("searcher").Post("/api/v1/codes/search", new { q = new string('a', 12_001) })).StatusCode);
    }

    // CMS's descriptions run to thousands of characters, and a person may paste one whole.
    [Theory]
    [Trait("Req", "SRCH-01")]
    [InlineData(400)]
    [InlineData(10_000)]
    public async Task A_whole_description_finds_its_code(int length)
    {
        var description = string.Concat(Enumerable.Range(0, length).Select(i => $"synthetic part{i % 400} "))[..length].Trim();
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            """
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
            SELECT release_id, service_dates, 'V9201', NULL, @description, added, '{}', artifact_id, 'h.txt', 9201 FROM ref.hcpcs_code WHERE code = 'E0100'
            """,
            new { description });
        try
        {
            var response = await api.As("searcher").Post("/api/v1/codes/search", new { q = description, date = "2026-05-01" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("V9201", (await response.JsonAsync()).GetProperty("items")[0].GetProperty("code").GetString());
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM ref.hcpcs_code WHERE code = 'V9201'");
        }
    }

    [Fact]
    [Trait("Req", "DESC-01")]
    [Trait("Req", "DESC-02")]
    [Trait("Req", "DESC-05")]
    public async Task Each_description_appears_once_with_its_source_the_primary_first()
    {
        // The short description only cuts the long one short, so it is not repeated.
        var cane = (await (await api.As("searcher").Post("/api/v1/codes/search", new { q = "E0100", date = "2026-05-01" })).JsonAsync()).GetProperty("items")[0];
        Assert.Equal("Synthetic cane, any material", cane.GetProperty("description").GetString());
        var only = Assert.Single(cane.GetProperty("descriptions").EnumerateArray());
        Assert.Equal(["Synthetic cane, any material", "long", "CMS"], DescriptionFields.Select(f => only.GetProperty(f).GetString()));

        // Different words are two descriptions, the long one first.
        var transport = (await (await api.As("searcher").Post("/api/v1/codes/search", new { q = "A0428", date = "2026-05-01" })).JsonAsync()).GetProperty("items")[0];
        Assert.Equal(
            ["Synthetic ground transport", "Synthetic transport"],
            transport.GetProperty("descriptions").EnumerateArray().Select(d => d.GetProperty("text").GetString()));
        Assert.Equal(JsonValueKind.Null, transport.GetProperty("matchedDescription").ValueKind);
    }

    [Fact]
    [Trait("Req", "DESC-03")]
    public async Task A_match_on_another_description_names_it()
    {
        var found = (await (await api.As("searcher").Post("/api/v1/codes/search", new { q = "rollator", date = "2026-05-01" })).JsonAsync()).GetProperty("items")[0];
        Assert.Equal(["E0149", "words"], ItemFields.Select(p => found.GetProperty(p).GetString()));
        Assert.Equal("Synthetic rollator", found.GetProperty("matchedDescription").GetString());
    }

    [Theory]
    [Trait("Req", "DESC-02")]
    [InlineData("Walker, folding", "walker folding", 1)]
    [InlineData("Walker, folding, with wheels", "Walker, fold", 1)]
    [InlineData("Walker, folding", "Rollator", 2)]
    [InlineData("Walker", "Walker, folding", 2)]
    public void Duplicates_and_cut_short_descriptions_are_shown_once(string first, string second, int count) =>
        Assert.Equal(count, Descriptions.Distinct([new(first, "long", "CMS"), new(second, "short", "CMS")]).Count);

    [Fact]
    [Trait("Req", "CPT-11")]
    [Trait("Req", "SRCH-01")]
    public async Task A_dental_code_is_found_with_its_ADA_description_only_while_the_ADA_license_is_confirmed()
    {
        var code = await TestCatalog.DentalAsync(api.Database.Source, licensed: false);
        async Task<JsonElement> SearchAsync(string q) =>
            (await (await api.As("searcher").Post("/api/v1/codes/search", new { q, date = "2026-05-01" })).JsonAsync()).GetProperty("items");

        Assert.Empty((await SearchAsync(code)).EnumerateArray());
        Assert.Empty((await SearchAsync("tooth care")).EnumerateArray());

        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await Dapper.SqlMapper.ExecuteAsync(
            connection,
            "INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @sha, 'x', 'admin')",
            new { sha = BreakingB.Admin.DentalNotice.Sha256 });
        try
        {
            var found = (await SearchAsync(code))[0];
            Assert.Equal((code, "exact"), (found.GetProperty("code").GetString(), found.GetProperty("matched").GetString()));
            var description = found.GetProperty("descriptions")[0];
            Assert.Equal(["Synthetic tooth care", "short", "ADA"], DescriptionFields.Select(p => description.GetProperty(p).GetString()));
            Assert.Equal(code, (await SearchAsync("tooth care"))[0].GetProperty("code").GetString());
        }
        finally
        {
            await Dapper.SqlMapper.ExecuteAsync(connection, "UPDATE ops.license_acceptance SET withdrawn_at = now() WHERE license = 'ada'");
        }

        Assert.Empty((await SearchAsync(code)).EnumerateArray());
    }

    public sealed class Factory : ApiFactory
    {
        /// <summary>A synthetic 2025 code set the publisher lists and nobody has loaded.</summary>
        public static readonly Guid ListedCodes = new("00000000-0000-7000-8000-000000000041");

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);

            // A code whose short description has a word its long one lacks (synthetic).
            await using var connection = await Database.Source.OpenConnectionAsync();
            await Dapper.SqlMapper.ExecuteAsync(connection, """
                INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
                VALUES ('00000000-0000-7000-8000-000000000011', '[2026-01-01,2027-01-01)', 'E0149', 'Synthetic rollator', 'Synthetic walker with seat and wheels',
                  '2000-01-01', '{}', '00000000-0000-7000-8000-000000000012', 'h.txt', 5)
                """);
            await Dapper.SqlMapper.ExecuteAsync(connection, """
                UPDATE release.dataset SET loadable = true, may_retrieve = true WHERE id = 'hcpcs';
                INSERT INTO release.release (id, dataset_id, name, year, month, landing_url, link)
                VALUES (@ListedCodes, 'hcpcs', 'Synthetic codes January 2025', 2025, 1, 'https://www.cms.gov/c', 'https://www.cms.gov/c2025.zip');
                """, new { ListedCodes });
            await Services.GetRequiredService<BreakingB.Pricing.Snapshots>().RefreshAsync(CancellationToken.None);
        }
    }
}
