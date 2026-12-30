using System.Text.Json;
using BreakingB.Ai;
using BreakingB.Catalog;
using Dapper;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Codes found by the everyday name of a kind of service, through CMS's service groups (SRCH-01, ADR 0073). The Level II
/// codes are in the groups CMS puts them in; the descriptions, and every code in the Level I shape, are made up.
/// </summary>
public sealed class ServiceGroupTests(ServiceGroupTests.Factory api) : IClassFixture<ServiceGroupTests.Factory>
{
    private const string New = "Office E&M - New", Established = "Office E&M - Established", Emergency = "Emergency Department E&M";

    [Theory]
    [Trait("Req", "SRCH-01")]
    [InlineData("office visit")]
    [InlineData("Office visits")]
    [InlineData("doctor's visit")]
    [InlineData("E/M office")]
    public async Task An_office_visit_lists_the_office_groups(string q)
    {
        var found = await SearchAsync(q);
        Assert.Equal([("G2212", "group", Established), ("G2082", "group", Established)], found.Where(i => i.Matched == "group").OrderByDescending(i => i.Code));
    }

    [Theory]
    [Trait("Req", "SRCH-01")]
    [InlineData("e/m")]
    [InlineData("E&M")]
    [InlineData("e & m codes")]
    [InlineData("E and M")]
    [InlineData("evaluation and management")]
    public async Task Every_way_to_write_EM_lists_office_visits_first_then_the_other_groups_each_together(string q) =>
        Assert.Equal(
            [("G2082", Established), ("G2212", Established), ("G0380", Emergency), ("G0463", "Hospital Outpatient E&M - Facility Fee")],
            (await SearchAsync(q)).Where(i => i.Matched == "group").Select(i => (i.Code, i.Group!)));

    // The words of a group's own name find its codes too, after the descriptions that have the words.
    [Fact]
    [Trait("Req", "SRCH-01")]
    [Trait("Req", "SRCH-02")]
    public async Task A_groups_own_words_come_after_descriptions_with_them_and_everyday_names_before()
    {
        Assert.Equal([("G0463", "words", null), ("G2212", "words", null), ("G2082", "group", Established)], await SearchAsync("office"));
        Assert.Equal([("G2082", "group", Established), ("G2212", "group", Established), ("G0463", "words", null)], await SearchAsync("office visit"));
        Assert.Equal(("G0380", "group", Emergency), Assert.Single(await SearchAsync("ER visit")));

        // A date before the only release of the groups reads them too; the code itself is what must be in effect.
        Assert.Empty(await SearchAsync("office visit", "2025-05-01"));
        Assert.Equal(("E0100", "exact", null), Assert.Single(await SearchAsync("E0100")));
    }

    // Another word beside the name chooses among its codes, also half typed; one no description has takes none away.
    [Theory]
    [Trait("Req", "SRCH-01")]
    [Trait("Req", "SRCH-02")]
    [InlineData("office visit prolonged", new[] { "G2212" })]
    [InlineData("office visit prol", new[] { "G2212" })]
    [InlineData("supervised drug office visits", new[] { "G2082" })]
    // Half a word beyond its stem, "inject", and beside a whole one.
    [InlineData("office visit injectab", new[] { "G2082" })]
    [InlineData("office visit supervised injectabl", new[] { "G2082" })]
    [InlineData("office visit prolonged injectabl", new[] { "G2082", "G2212" })]
    [InlineData("office visit wit", new[] { "G2082", "G2212" })]
    [InlineData("er visit level 1", new[] { "G0380" })]
    [InlineData("er visit level 10", new[] { "G0380" })]
    [InlineData("office visit with the", new[] { "G2082", "G2212" })]
    [InlineData("office visit quixotic", new[] { "G2082", "G2212" })]
    [InlineData("flu shot giving", new[] { "G0008" })]
    [InlineData("flu shot high dose", new[] { "G0008", "Q2039" })]
    [InlineData("tablet er", new string[0])]
    [InlineData("flu test", new string[0])]
    [InlineData("flu shto", new[] { "G0008", "Q2039" })]
    public async Task A_word_beside_an_everyday_name_narrows_its_codes_and_never_to_none(string q, string[] codes) =>
        Assert.Equal(codes, (await SearchAsync(q)).Where(i => i.Matched == "group").Select(i => i.Code));

    // "Per visit" is spelled like "er visit" and is no emergency visit; the word CMS writes as one is found written as two.
    [Fact]
    [Trait("Req", "SRCH-01")]
    [Trait("Req", "SRCH-02")]
    public async Task Near_spellings_stay_out_of_an_everyday_name_and_wheel_chair_finds_wheelchairs()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            """
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
            SELECT c.release_id, c.service_dates, v.code, NULL, v.long, c.added, '{}', c.artifact_id, 'h.txt', v.n
            FROM ref.hcpcs_code c, (VALUES ('V9001', 'Synthetic infusion, per visit', 9001), ('V9002', 'Synthetic standard wheelchair', 9002),
              ('V9003', 'Synthetic chair with a wheel', 9003), ('V9004', 'Wheelchair, synthetic', 9004), ('V9005', 'Wheel chair part, for a wheel or a chair', 9005)) v(code, long, n) WHERE c.code = 'E0100'
            """);
        try
        {
            Assert.Equal(("G0380", "group", Emergency), Assert.Single(await SearchAsync("er visit")));
            Assert.Contains(("V9001", "words", null), await SearchAsync("per visit"));
            // Those CMS writes as one word are listed as that word finds them, and so they are before it is all typed.
            string[] asOne = [.. (await SearchAsync("wheelchair")).Select(i => i.Code)];
            Assert.Equal(["V9004", "V9002"], asOne);
            Assert.Equal(["V9004", "V9005", "V9002", "V9003"], (await SearchAsync("wheel chair")).Select(i => i.Code));
            Assert.Equal(asOne, (await SearchAsync("wheel chai")).Where(i => i.Matched == "words").Select(i => i.Code));
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM ref.hcpcs_code WHERE code LIKE 'V900_'");
        }
    }

    [Theory]
    [Trait("Req", "SRCH-02")]
    [InlineData("wheel chair", new[] { "wheelchair:*" })]
    [InlineData("wheel ch", new[] { "wheelch" })]
    [InlineData("power wheel  chair", new[] { "powerwheel & chair:*", "power & wheelchair:*" })]
    [InlineData("wheelchair", new string[0])]
    [InlineData("wheel or chair", new string[0])]
    [InlineData("\"wheel chair\"", new string[0])]
    [InlineData("level 3 care", new string[0])]
    // A word that stands alone is joined to none: no "flush", "flutemetamol" or "forearm" on the way to these.
    [InlineData("flu sh", new string[0])]
    [InlineData("Flu tes", new string[0])]
    [InlineData("for ear", new string[0])]
    [InlineData("cane for wheel chair", new[] { "cane & for & wheelchair:*" })]
    public void Two_plain_words_are_also_looked_for_as_one(string q, string[] looked) => Assert.Equal(looked, SearchService.Joined(q).Select(j => j.Query));

    // CMS groups every vaccine together, so a shot is the codes of those groups that name it: giving it, then the vaccines.
    [Theory]
    [Trait("Req", "SRCH-01")]
    [InlineData("flu shot", new[] { "G0008", "Q2039" })]
    [InlineData("Flu shots", new[] { "G0008", "Q2039" })]
    [InlineData("flu vaccine", new[] { "G0008", "Q2039" })]
    [InlineData("pneumonia shot", new[] { "G0009" })]
    [InlineData("hepatitis B vaccine", new string[0])]
    public async Task A_shot_lists_giving_it_then_the_vaccine_and_no_other_vaccine(string q, string[] codes) =>
        Assert.Equal(codes, (await SearchAsync(q)).Where(i => i.Matched == "group").Select(i => i.Code));

    // Level I codes of a group are listed only for a caller served them (CPT-10), with CMS's descriptions, new patients first.
    [Fact]
    [Trait("Req", "SRCH-04")]
    [Trait("Req", "CPT-10")]
    public async Task Level_I_codes_of_a_group_are_only_for_a_caller_served_them()
    {
        var search = new SearchService(api.Database.Source);
        var day = new DateOnly(2026, 5, 1);
        Assert.DoesNotContain((await search.CodesAsync("office visit", day, levelOne: false)).Items, i => char.IsAsciiDigit(i.Code[0]));

        var served = await search.CodesAsync("office visit", day, levelOne: true);
        Assert.Equal([Factory.Code(2), Factory.Code(1), "G2082", "G2212", "G0463"], SearchService.InReadingOrder(served.Items, "office visit").Select(i => i.Code));
        Assert.Equal([New, Established], served.Items.Take(2).Select(i => i.MedicareGroup));
        Assert.All(served.Items.Take(2).SelectMany(i => i.Descriptions), d => Assert.Equal("CMS", d.Source));

        // A word only a Level II description has leaves the Level I codes listed: their descriptions abbreviate.
        Assert.Equal(
            [Factory.Code(1), Factory.Code(2), "G2212"],
            (await search.CodesAsync("office visit prolonged", day, levelOne: true)).Items.Select(i => i.Code).Order(StringComparer.Ordinal));
        Assert.Equal("level & 3", ServiceGroups.Besides("er visit level 3"));
        Assert.Null(ServiceGroups.Besides("flu sh"));
        Assert.Equal("high:*", ServiceGroups.Besides("flu high"));

        // The third is in a group and has no description on the date, so it is not in effect.
        Assert.DoesNotContain(served.Items, i => i.Code == Factory.Code(3));
    }

    // Beside matches by meaning, the codes of a group asked for by its everyday name stay first.
    [Fact]
    [Trait("Req", "SRCH-03")]
    public void An_everyday_name_keeps_its_group_ahead_of_matches_by_meaning()
    {
        static SearchItem Item(string code, string matched, string? group = null) => SearchService.Item(code, $"Synthetic {code}", null, matched, true) with { MedicareGroup = group };
        SearchItem[] text = [Item("G2212", "group", Established), Item("E0135", "words")];
        SemanticSearch.Near[] near = [new(Item("A0428", "meaning"), 0.1), new(Item("E0135", "meaning"), 0.2)];
        Assert.Equal("G2212", SemanticSearch.Fuse(text, near, "office visit")[0].Code);
        Assert.Equal("E0135", SemanticSearch.Fuse(text, near, "office")[0].Code);
    }

    // CMS's groups hold every part of the spine and its descriptions abbreviate the part, so a name says how they write it.
    [Theory]
    [Trait("Req", "SRCH-01")]
    [InlineData("cervical rfa", new[] { "V9101" })]
    [InlineData("RFA cervical facet", new[] { "V9101" })]
    [InlineData("cervical radiofrequency ablation", new[] { "V9101" })]
    [InlineData("thoracic medial branch rfa", new[] { "V9101" })]
    [InlineData("low back nerve ablation", new[] { "V9102" })]
    [InlineData("rfa", new[] { "V9101", "V9102" })]
    [InlineData("facet denervation", new[] { "V9101", "V9102" })]
    [InlineData("medial branch block", new[] { "V9103", "V9104" })]
    [InlineData("cervical medial branch block", new[] { "V9103" })]
    [InlineData("lumbar mbb", new[] { "V9104" })]
    [InlineData("esi", new[] { "V9105" })]
    [InlineData("lumbar epidural steroid injection", new[] { "V9105" })]
    [InlineData("partial nail avulsion", new[] { "V9106" })]
    [InlineData("ingrown toenail", new[] { "V9106", "V9107" })]
    [InlineData("tsh", new[] { "V9108" })]
    [InlineData("liver rfa", new string[0])]
    [InlineData("mri knee", new[] { "V9111" })]
    [InlineData("left knee mri", new[] { "V9111" })]
    [InlineData("shoulder mri", new[] { "V9112" })]
    [InlineData("cervical spine mri", new[] { "V9113" })]
    [InlineData("ekg", new[] { "V9115", "V9114" })]
    [InlineData("stitches", new[] { "V9116" })]
    [InlineData("suture removal", new string[0])]
    [InlineData("cervical fusion", new[] { "V9117" })]
    public async Task Everyday_names_of_procedures_and_tests_list_the_codes_as_CMS_describes_them(string q, string[] codes)
    {
        const string Release = "SELECT release_id FROM ref.service_group LIMIT 1";
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            $"""
            CREATE TEMP TABLE named_codes AS SELECT * FROM (VALUES
              ('V9101', 'Synthetic destroy cerv/thor facet', 'Destruction by Neurolytic Agent - Back'), ('V9102', 'Synthetic destroy lumb/sac facet', 'Destruction by Neurolytic Agent - Back'),
              ('V9103', 'Synthetic inj f jnt c/t', 'Nerve Block Injection - Back'), ('V9104', 'Synthetic inj f jnt l/s', 'Nerve Block Injection - Back'),
              ('V9105', 'Synthetic interlaminar lmbr/sac', 'Nerve Block Injection - Back'), ('V9106', 'Synthetic avulsion of a nail', 'Nail Procedure'),
              ('V9107', 'Synthetic wedge of a nail fold', 'Nail Procedure'), ('V9108', 'Synthetic thyroid stim hormone', 'Clinical Chemistry'),
              ('V9109', 'Synthetic assay of iron', 'Clinical Chemistry'), ('V9111', 'Synthetic mri jnt lwr', 'MRI/MRA - Lower Extremity'),
              ('V9112', 'Synthetic mri joint upr', 'MRI/MRA - Other'), ('V9113', 'Synthetic mri neck spine', 'MRI/MRA - Spine'),
              ('V9114', 'Synthetic ecg algorithm', 'Electrocardiogram'), ('V9115', 'Synthetic electrocardiogram tracing', 'Electrocardiogram'),
              ('V9116', 'Synthetic rpr of a wound', 'Wound Repair - All Levels'), ('V9117', 'Synthetic arthrd crv', 'Arthrodesis - Spine'),
              ('V9118', 'Synthetic revision of a cerv disc', 'Arthrodesis - Spine')) v(code, long, family);
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
            SELECT c.release_id, c.service_dates, v.code, NULL, v.long, c.added, '{"{}"}', c.artifact_id, 'h.txt', substr(v.code, 2)::int FROM ref.hcpcs_code c, named_codes v WHERE c.code = 'E0100';
            INSERT INTO ref.service_group (release_id, service_dates, code, category, subcategory, family, not_applicable, artifact_id, source_member, source_row)
            SELECT g.release_id, g.service_dates, v.code, 'Synthetic', 'Synthetic Subcategory', v.family, '{"{}"}', g.artifact_id, 'g.csv', substr(v.code, 2)::int
            FROM ref.service_group g, named_codes v WHERE g.code = 'G0380' AND g.release_id = ({Release});
            DROP TABLE named_codes;
            """);
        try
        {
            Assert.Equal(codes, (await SearchAsync(q)).Where(i => i.Matched == "group").Select(i => i.Code));
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM ref.service_group WHERE code LIKE 'V91%'; DELETE FROM ref.hcpcs_code WHERE code LIKE 'V91%'");
        }
    }

    // An everyday name alone is answered by its group; another word beside it, or a name of no loaded code, may still need meaning.
    [Fact]
    [Trait("Req", "SRCH-03")]
    public void An_everyday_name_that_found_its_group_needs_no_matches_by_meaning()
    {
        var found = new SearchResponse([SearchService.Item("G2212", "Synthetic", null, "group", true) with { MedicareGroup = Established }], null) { More = false };
        Assert.True(SearchService.Answered(found, "office visit"));
        Assert.False(SearchService.Answered(found, "office visit prolonged"));
        Assert.False(SearchService.Answered(found, "office"));
        Assert.False(SearchService.Answered(found with { Items = [] }, "office visit"));
    }

    // "Cervical rfa" is spelled like every neck brace; what means the same as all its words comes first.
    [Fact]
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "SRCH-03")]
    public void Near_spellings_of_several_words_come_after_matches_by_meaning()
    {
        static SearchItem Item(string code, string matched) => SearchService.Item(code, $"Synthetic {code}", null, matched, true);
        SearchItem[] text = [Item("L0140", "similar"), Item("E0849", "similar")];
        SemanticSearch.Near[] near = [new(Item("G2212", "meaning"), 0.1)];
        Assert.Equal(["G2212", "E0849", "L0140"], SearchService.InReadingOrder(SemanticSearch.Fuse(text, near, "neck burn"), "neck burn").Select(i => i.Code));
        // One word may be a slip of the finger, so its near spellings stay first.
        Assert.Equal(["E0849", "L0140", "G2212"], SearchService.InReadingOrder(SemanticSearch.Fuse(text, near, "cervicl"), "cervicl").Select(i => i.Code));
    }

    [Fact]
    [Trait("Req", "SRCH-01")]
    public void A_search_that_is_no_everyday_name_is_looked_for_in_the_groups_names()
    {
        Assert.Empty(ServiceGroups.Of("wheelchair"));
        Assert.Empty(ServiceGroups.Of("the"));
        Assert.Equal("MRI MRA", ServiceGroups.Asked("MRI/MRA"));
        Assert.Equal("\"Knee Orthosis\"", ServiceGroups.Asked("knee brace"));
        Assert.Equal(New, ServiceGroups.Of("new patient visit")[0]);
    }

    private async Task<IReadOnlyList<(string Code, string Matched, string? Group)>> SearchAsync(string q, string date = "2026-05-01") =>
        [.. (await (await api.As("searcher").Post("/api/v1/codes/search", new { q, date })).JsonAsync()).GetProperty("items").EnumerateArray().Select(i =>
            (i.GetProperty("code").GetString()!, i.GetProperty("matched").GetString()!, i.GetProperty("medicareGroup").GetString()))];

    public sealed class Factory : ApiFactory
    {
        /// <summary>A code in the Level I shape, built here (synthetic).</summary>
        public static string Code(int n) => new string('9', 4) + (char)('T' + n);

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
            await TestCatalog.LevelOneAsync(Database.Source, Code(1), Code(2));
            await TestCatalog.ServiceGroupsAsync(Database.Source, (Code(1), Established), (Code(2), New), (Code(3), New));
        }
    }
}
