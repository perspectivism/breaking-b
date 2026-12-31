using BreakingB.Admin;
using BreakingB.Ai;
using BreakingB.Catalog;
using BreakingB.Database.Tests;
using Dapper;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Embeddings and semantic search (AI-02, AI-13, DOC-01, DOC-02, SRCH-03, SRCH-05), with synthetic codes, passages and
/// vectors from <see cref="RecordedFoundry.Meaning"/>.
/// </summary>
public sealed class AiSearchTests : IAsyncLifetime
{
    private static readonly DateOnly Date = new(2026, 5, 1);

    private readonly ShiftingClock _clock = new(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
    private readonly RecordedFoundry _foundry = new();
    private TestDatabase _database = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await TestDatabase.CreateMigratedAsync();
        await TestCatalog.CodesAsync(_database.Source);
        await using var connection = await _database.Source.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO release.document (id, title) VALUES ('synthetic-manual', 'Synthetic manual');
            INSERT INTO release.document_version (id, document_id, url, sha256, byte_length, retrieved_at, terms_id, list_version, level_one)
            VALUES ('00000000-0000-7000-8000-000000000091', 'synthetic-manual', 'https://www.cms.gov/synthetic.pdf', repeat('c', 64), 10, now(),
              '00000000-0000-7000-8000-000000000010', 1, 'unknown');
            INSERT INTO search.document_chunk (version_id, ordinal, first_page, last_page, level_one, text) VALUES
              ('00000000-0000-7000-8000-000000000091', 1, 1, 1, 'absent', 'Synthetic passage about oxygen rental'),
              ('00000000-0000-7000-8000-000000000091', 2, 2, 2, 'absent', 'Synthetic passage about how payment works'),
              ('00000000-0000-7000-8000-000000000091', 3, 3, 3, 'unknown', NULL);
            """);
        await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings { Enabled = true }, "test-admin");
    }

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    private Gate Gate(Foundry foundry) => new(_database.Source, foundry, _clock) { Backoff = TimeSpan.Zero };

    private EmbeddingIndex Index(Foundry? foundry = null, TimeProvider? clock = null)
    {
        foundry ??= _foundry.Connect();
        return new EmbeddingIndex(_database.Source, Gate(foundry), foundry, clock ?? _clock) { LongestWait = TimeSpan.Zero };
    }

    private SemanticSearch Search(Foundry? foundry = null) => new(_database.Source, new SearchService(_database.Source), Gate(foundry ?? _foundry.Connect()));

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = await _database.Source.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<T>(sql) ?? throw new InvalidOperationException(sql);
    }

    [Fact]
    [Trait("Req", "CPT-10")]
    [Trait("Req", "DOC-02")]
    public async Task A_passage_that_may_hold_Level_I_content_is_embedded_only_under_the_AI_use_of_CPT_and_loses_its_vector_when_that_ends()
    {
        // Synthetic, built at run time so no file holds a CPT-shaped string: kept with its words, as while CPT content is kept.
        var levelOne = new string('9', 5);
        const string Vectors = "SELECT count(*) FROM search.chunk_embedding WHERE ordinal = 3";
        await using var connection = await _database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync("UPDATE search.document_chunk SET text = 'Synthetic passage billed with ' || @levelOne WHERE ordinal = 3", new { levelOne });

        Assert.Null((await Index().RunAsync(TestContext.Current.CancellationToken)).Problem);
        Assert.Equal(0, await ScalarAsync<int>(Vectors));
        Assert.DoesNotContain(_foundry.Requests, r => r.Body.Contains(levelOne, StringComparison.Ordinal));

        await Settings.SaveAsync(connection, CptSettings.Key, new CptSettings { Mode = CptSettings.Download }, "test-admin");
        await connection.ExecuteAsync(
            """
            WITH a AS (INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by, purpose) VALUES (repeat('1', 64), 'https://www.cms.gov/l', 'admin', 'download') RETURNING id)
            INSERT INTO ops.ai_attestation (acceptance_id, destination, statement, accepted_by) SELECT id, 'foundry', 'Synthetic statement.', 'admin' FROM a
            """);
        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, await ScalarAsync<int>(Vectors));
        Assert.Contains(_foundry.Requests, r => r.Body.Contains(levelOne, StringComparison.Ordinal));

        await connection.ExecuteAsync("UPDATE ops.ai_attestation SET withdrawn_at = now(), withdrawn_by = 'admin'");
        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, await ScalarAsync<int>(Vectors));
    }

    // Level I codes in the shape only, built at run time (AGENTS.md): four digits and a letter no AMA format uses.
    private static string Code(int n) => new string('9', 3) + n + "Z";

    private const string LicensedVectors = "SELECT count(*) FROM search.licensed_code_embedding";

    /// <summary>The CPT license, with uploaded files: each an edition year with its codes' long descriptions.</summary>
    private async Task UploadsAsync(params (int Year, (string Code, string Text)[] Descriptions)[] uploads)
    {
        await using var connection = await _database.Source.OpenConnectionAsync();
        await Settings.SaveAsync(connection, CptSettings.Key, new CptSettings { Mode = CptSettings.Upload }, "test-admin");
        var acceptance = await connection.ExecuteScalarAsync<Guid>(
            "INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by, purpose) VALUES (repeat('1', 64), 'https://www.cms.gov/l', 'admin', 'upload') RETURNING id");
        foreach (var (year, descriptions) in uploads)
        {
            await connection.ExecuteAsync(
                """
                WITH u AS (
                  INSERT INTO ops.cpt_upload (acceptance_id, file_name, sha256, edition_year, descriptions, uploaded_by)
                  VALUES (@acceptance, 'synthetic-' || @year || '.csv', repeat('7', 64), @year, 1, 'admin') RETURNING id)
                INSERT INTO search.cpt_description (upload_id, code, type, body) SELECT u.id, unnest(@codes), 'long', unnest(@texts) FROM u
                """,
                new { acceptance, year, codes = descriptions.Select(d => d.Code).ToArray(), texts = descriptions.Select(d => d.Text).ToArray() });
        }
    }

    private async Task AllowFoundryAsync()
    {
        await using var connection = await _database.Source.OpenConnectionAsync();
        await connection.ExecuteAsync("INSERT INTO ops.ai_attestation (acceptance_id, destination, statement, accepted_by) SELECT id, 'foundry', 'Synthetic statement.', 'admin' FROM ops.license_acceptance");
    }

    [Fact]
    [Trait("Req", "CODE-05")]
    [Trait("Req", "CPT-05")]
    [Trait("Req", "CPT-10")]
    [Trait("Req", "DESC-03")]
    public async Task Level_I_descriptions_are_found_by_meaning_only_under_the_AI_use_of_CPT()
    {
        await TestCatalog.LevelOneAsync(_database.Source, Code(1), Code(2), Code(3));
        await UploadsAsync((2026, [(Code(1), "Synthetic fitting for a cane")]));
        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, await ScalarAsync<int>(LicensedVectors));
        Assert.DoesNotContain(_foundry.Requests, r => r.Body.Contains("fitting", StringComparison.Ordinal) || r.Body.Contains("abbrev", StringComparison.Ordinal));

        await AllowFoundryAsync();
        await Index().RunAsync(TestContext.Current.CancellationToken);

        // The upload's one, and CMS's: three abbreviations, one of them written two ways, and one long description.
        Assert.Equal(6, await ScalarAsync<int>(LicensedVectors));
        async Task<IReadOnlyList<SearchItem>> FindAsync(string q, bool levelOne = true) =>
            [.. (await Search().CodesAsync(q, Date, levelOne, TestContext.Current.CancellationToken)).Items.Where(i => i.Code[0] == '9')];
        var found = Assert.Single(await FindAsync("stick"));
        Assert.Equal((Code(1), "meaning", "Synthetic fitting for a cane", "AMA"), (found.Code, found.Matched, found.Description, Assert.Single(found.Descriptions).Source));

        // An uploaded description cites its file and edition year (EXP-03).
        Assert.Equal(("synthetic-2026.csv", 2026), (found.Descriptions[0].File, found.Descriptions[0].Edition));

        // A caller who is not served Level I content gets none (CPT-10).
        Assert.Empty(await FindAsync("stick", levelOne: false));

        // CMS's words find a code the upload has: the upload's description is shown, and the words that matched with it.
        Assert.Contains(await FindAsync("abbrev proc one"), i => i.Code == Code(1) && i.MatchedDescription == "Synth abbrev proc 1");

        // Withdrawn: they count for nothing at once, and the next run deletes them.
        await using var connection = await _database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync("UPDATE ops.ai_attestation SET withdrawn_at = now(), withdrawn_by = 'admin'");
        Assert.Empty(await FindAsync("stick"));
        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, await ScalarAsync<int>(LicensedVectors));

        // Allowed again: embedded again; a deleted upload's go with the next run.
        await AllowFoundryAsync();
        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(6, await ScalarAsync<int>(LicensedVectors));
        await connection.ExecuteAsync("DELETE FROM ops.cpt_upload");
        Assert.Empty(await FindAsync("stick"));
        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(5, await ScalarAsync<int>(LicensedVectors));
    }

    [Fact]
    [Trait("Req", "CODE-05")]
    [Trait("Req", "CPT-03")]
    [Trait("Req", "DESC-02")]
    public async Task The_date_of_service_chooses_the_edition_of_an_uploaded_file()
    {
        await UploadsAsync(
            (2026, [(Code(1), "Synthetic fitting for a new cane"), (Code(3), "Synthetic added cane service")]),
            (2025, [(Code(1), "Synthetic fitting for an old cane"), (Code(2), "Synthetic ended cane service")]));
        await AllowFoundryAsync();
        await Index().RunAsync(TestContext.Current.CancellationToken);

        // By words and by meaning alike: the year's edition, the newest before it, or the oldest; each code once.
        foreach (var q in new[] { "cane", "stick" })
        {
            async Task<(string, string?)[]> FindAsync(int year) =>
                [.. (await Search().CodesAsync(q, new DateOnly(year, 5, 1), levelOne: true, TestContext.Current.CancellationToken)).Items
                    .Where(i => i.Code[0] == '9').Select(i => (i.Code, i.Description)).OrderBy(i => i.Code, StringComparer.Ordinal)];
            (string, string?)[] old = [(Code(1), "Synthetic fitting for an old cane"), (Code(2), "Synthetic ended cane service")];
            (string, string?)[] current = [(Code(1), "Synthetic fitting for a new cane"), (Code(3), "Synthetic added cane service")];
            Assert.Equal(old, await FindAsync(2024));
            Assert.Equal(old, await FindAsync(2025));
            Assert.Equal(current, await FindAsync(2026));
            Assert.Equal(current, await FindAsync(2027));
        }

        // A file that lists codes describes each from the same edition (DESC-05), and none to a caller not served them (CPT-10).
        await using var connection = await _database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        string[] codes = [Code(1), Code(2), Code(3)];
        var (before, after) = (new DateOnly(2025, 5, 1), new DateOnly(2026, 5, 1));
        (string, DateOnly)[] keys = [.. codes.SelectMany(c => new[] { (c, before), (c, after) })];
        var listed = await SearchService.PrimaryAsync(connection, keys, levelOne: true);
        var worded = listed[(Code(1), before)];
        Assert.Equal(("Synthetic fitting for an old cane", "AMA", "synthetic-2025.csv", 2025), (worded.Text, worded.Source, worded.File, worded.Edition));
        Assert.Equal("Synthetic fitting for a new cane", listed[(Code(1), after)].Text);
        Assert.Equal([(Code(1), before), (Code(1), after), (Code(2), before), (Code(3), after)], listed.Keys.Order());
        Assert.Empty(await SearchService.PrimaryAsync(connection, keys, levelOne: false));
    }

    [Fact]
    [Trait("Req", "CODE-05")]
    [Trait("Req", "CPT-11")]
    public async Task Dental_descriptions_are_found_by_meaning_only_under_the_ADA_license()
    {
        // Built at run time, so no file holds a dental code.
        var dental = "D" + new string('0', 3) + "1";
        await TestCatalog.LevelOneAsync(_database.Source, Code(1));
        await using var connection = await _database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync(
            """
            INSERT INTO ref.dental_description (release_id, service_dates, code, modifier, description, not_applicable, artifact_id, source_member, source_row)
            VALUES ('00000000-0000-7000-8000-000000000051', '[2026-01-01,2027-01-01)', @dental, '', 'Synth dental cane', '{}', '00000000-0000-7000-8000-000000000052', 'p.txt', 1)
            """,
            new { dental });
        async Task<bool> FoundAsync() => (await Search().CodesAsync("stick", Date, levelOne: false, TestContext.Current.CancellationToken)).Items
            .Any(i => i.Code == dental && i.Matched == "meaning" && i.Descriptions.Single().Source == "ADA");

        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, await ScalarAsync<int>(LicensedVectors));
        Assert.Empty(await SearchService.PrimaryAsync(connection, [(dental, Date)], levelOne: true));

        await connection.ExecuteAsync(
            "INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @Sha256, 'x', 'admin')",
            new { BreakingB.Admin.DentalNotice.Sha256 });
        Assert.Equal("ADA", (await SearchService.PrimaryAsync(connection, [(dental, Date)], levelOne: false))[(dental, Date)].Source);
        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, await ScalarAsync<int>(LicensedVectors));
        Assert.True(await FoundAsync());

        await connection.ExecuteAsync("UPDATE ops.license_acceptance SET withdrawn_at = now(), withdrawn_by = 'admin'");
        Assert.False(await FoundAsync());
        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, await ScalarAsync<int>(LicensedVectors));
    }

    [Fact]
    [Trait("Req", "AI-03")]
    [Trait("Req", "CPT-11")]
    public async Task A_passage_with_a_dental_code_is_embedded_and_grounds_answers_only_under_the_ADA_license()
    {
        // Built at run time, so no file holds a dental code.
        var dental = "D" + new string('0', 3) + "1";
        await using var connection = await _database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync(
            "INSERT INTO search.document_chunk (version_id, ordinal, first_page, last_page, level_one, text) VALUES ('00000000-0000-7000-8000-000000000091', 4, 4, 4, 'absent', @text)",
            new { text = $"Synthetic passage about periodic cleanings, {dental}" });
        var search = new DocumentSearch(_database.Source, Gate(_foundry.Connect()), _clock);

        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*) FROM search.chunk_embedding WHERE ordinal = 4"));
        Assert.DoesNotContain(await search.FindAsync("periodic cleanings", "question", false, false, TestContext.Current.CancellationToken), p => p.Ordinal == 4);
        Assert.DoesNotContain(_foundry.Requests, r => r.Body.Contains(dental, StringComparison.Ordinal));

        await connection.ExecuteAsync(
            "INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @Sha256, 'x', 'admin')",
            new { BreakingB.Admin.DentalNotice.Sha256 });
        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*) FROM search.chunk_embedding WHERE ordinal = 4"));
        Assert.Contains(await search.FindAsync("periodic cleanings", "question", false, false, TestContext.Current.CancellationToken), p => p.Ordinal == 4);
    }

    [Fact]
    [Trait("Req", "AI-02")]
    [Trait("Req", "DOC-02")]
    public async Task Passages_without_Level_I_content_and_each_description_are_embedded_once()
    {
        var first = await Index().RunAsync(TestContext.Current.CancellationToken);

        // Short and long descriptions each have their own vector (CODE-05).
        Assert.Equal((2, 6, "active"), (first.Passages, first.Descriptions, first.State));
        Assert.Equal("text-embedding-3-small-1", await ScalarAsync<string>("SELECT model_version FROM search.embedding_index WHERE state = 'active'"));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*) FROM search.chunk_embedding WHERE ordinal = 3"));
        Assert.Equal(2, await ScalarAsync<int>("SELECT count(*) FROM ops.ai_usage WHERE feature = 'embed_index' AND outcome = 'ok'"));

        var requests = _foundry.Requests.Count;
        var again = await Index().RunAsync(TestContext.Current.CancellationToken);

        // Only the one-text check of the model version is sent.
        Assert.Equal((0, 0, first.Index), (again.Passages, again.Descriptions, again.Index));
        Assert.Equal(requests + 1, _foundry.Requests.Count);
        Assert.Contains("version check", _foundry.Requests[^1].Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AI-02")]
    public async Task Nothing_is_embedded_while_AI_is_off()
    {
        await using (var connection = await _database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings(), "test-admin");
        }

        var report = await Index().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Unavailable.Off, report.Problem);
        Assert.Empty(_foundry.Requests);
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*) FROM search.embedding_index WHERE state = 'active'"));
    }

    [Fact]
    [Trait("Req", "AI-02")]
    public async Task A_search_finds_a_code_by_meaning_that_text_misses()
    {
        await Index().RunAsync(TestContext.Current.CancellationToken);

        var textOnly = await new SearchService(_database.Source).CodesAsync("stick", Date, levelOne: false);
        var found = await Search().CodesAsync("stick", Date, levelOne: true, TestContext.Current.CancellationToken);

        Assert.Empty(textOnly.Items);
        var cane = Assert.Single(found.Items);
        Assert.Equal(("E0100", "meaning"), (cane.Code, cane.Matched));
        Assert.Equal("Synthetic cane, any material", cane.Description);
    }

    // The search box's list fills in two steps, so the codes that have the words do not wait for Foundry (SRCH-02).
    [Fact]
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "SRCH-05")]
    public async Task The_first_step_waits_for_nothing_and_says_whether_more_is_to_come()
    {
        async Task<SearchResponse> StepAsync(string q, bool all, Foundry? foundry = null, SemanticSearch? search = null) =>
            await (search ?? Search(foundry)).StepAsync(q, Date, levelOne: false, all, TestContext.Current.CancellationToken);

        // No index yet: words are all there is.
        Assert.False((await StepAsync("cane", all: false)).MeaningLater);
        await Index().RunAsync(TestContext.Current.CancellationToken);
        var embedded = _foundry.Embeddings;

        var search = Search();
        var first = await StepAsync("stick", all: false, search: search);
        Assert.Empty(first.Items);
        Assert.True(first.MeaningLater);
        Assert.Equal(embedded, _foundry.Embeddings);

        var all = await StepAsync("stick", all: true, search: search);
        Assert.Equal(("E0100", "meaning"), (Assert.Single(all.Items).Code, all.Items[0].Matched));
        Assert.False(all.MeaningLater);

        // Typed again, it is remembered, so the first answer is the whole one.
        var again = await StepAsync("stick", all: false, search: search);
        Assert.Equal("E0100", Assert.Single(again.Items).Code);
        Assert.False(again.MeaningLater);
        Assert.Equal(embedded + 1, _foundry.Embeddings);

        // A code has nothing to find by meaning; signed out, or with AI off, nothing is to come either.
        Assert.False((await StepAsync("E0100", all: false)).MeaningLater);
        Assert.False((await StepAsync("cane", all: false, foundry: _foundry.Connect(signedIn: false))).MeaningLater);
        await using var connection = await _database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings { Enabled = false }, "test-admin");
        var off = await StepAsync("cane", all: false);
        Assert.Equal("E0100", Assert.Single(off.Items).Code);
        Assert.False(off.MeaningLater);
        Assert.Equal(["E0100"], (await StepAsync("cane", all: true)).Items.Select(i => i.Code));
    }

    // A common word has more codes than the list holds: the first ones stay where they are, and places are kept for others.
    [Fact]
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "SRCH-03")]
    public async Task The_second_step_adds_to_the_first_and_moves_nothing()
    {
        await using var connection = await _database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync(
            """
            INSERT INTO ref.hcpcs_code (release_id, service_dates, code, short_description, long_description, added, not_applicable, artifact_id, source_member, source_row)
            SELECT '00000000-0000-7000-8000-000000000011', '[2026-01-01,2027-01-01)', code, NULL, words, '2000-01-01', '{}', '00000000-0000-7000-8000-000000000012', 'h.txt', 100 + n
            FROM (SELECT 'V80' || n AS code, 'Synthetic cane' AS words, n FROM generate_series(10, 34) n
              UNION ALL SELECT 'V90' || n, 'Synthetic stick', n FROM generate_series(10, 14) n) v;
            """);
        await Index().RunAsync(TestContext.Current.CancellationToken);

        var search = Search();
        var first = await search.StepAsync("synthetic cane", Date, levelOne: false, all: false, TestContext.Current.CancellationToken);
        var all = await search.StepAsync("synthetic cane", Date, levelOne: false, all: true, TestContext.Current.CancellationToken);

        Assert.Equal(SemanticSearch.MostFirst, first.Items.Count);
        Assert.All(first.Items, i => Assert.Equal("words", i.Matched));
        Assert.Equal(first.Items.Select(i => i.Code), all.Items.Take(first.Items.Count).Select(i => i.Code));
        Assert.Equal(SearchService.Most, all.Items.Count);
        Assert.Equal(all.Items.Count, all.Items.DistinctBy(i => i.Code).Count());
        Assert.True(all.More);

        // Those that have the words say so, also when only their meaning found them, and stand before the close ones.
        var added = all.Items.Skip(first.Items.Count).ToList();
        Assert.All(added, i => Assert.Equal(i.Code.StartsWith("V90", StringComparison.Ordinal) ? "meaning" : "words", i.Matched));
        Assert.Equal(added.OrderBy(i => i.Matched == "meaning"), added);
        Assert.InRange(added.Count(i => i.Matched == "meaning"), 3, 5);
    }

    [Fact]
    [Trait("Req", "SRCH-02")]
    [Trait("Req", "SRCH-03")]
    public void Near_spellings_show_at_once_only_for_a_word_that_nothing_has()
    {
        static SearchItem Item(string code, string matched) => SearchService.Item(code, $"Synthetic {code}", null, matched, true);
        SemanticSearch.Near[] near = [new(Item("A0428", "meaning"), 0.1), new(Item("E0135", "meaning"), 0.2)];
        var none = new HashSet<string>();

        // Beside a match by words, a near spelling comes last.
        SearchItem[] both = [Item("E0100", "words"), Item("L0140", "similar"), Item("E0135", "similar")];
        Assert.Equal(["E0100"], SemanticSearch.First(both, "cane").Select(i => i.Code));
        Assert.Equal(["E0100", "A0428", "E0135", "L0140"], SemanticSearch.Together(both, near, none, "cane").Select(i => i.Code));

        // One word may be a slip of the finger: near spellings show at once, and the rest goes under them.
        SearchItem[] slip = [Item("L0140", "similar"), Item("E0849", "similar")];
        Assert.Equal(["E0849", "L0140"], SemanticSearch.First(slip, "cervicl").Select(i => i.Code));
        Assert.Equal(["E0849", "L0140", "A0428", "E0135"], SemanticSearch.Together(slip, near, none, "cervicl").Select(i => i.Code));

        // Several words may be like one of them alone, so what means the same as all of them comes first.
        Assert.Empty(SemanticSearch.First(slip, "neck burn"));
        Assert.Equal(["A0428", "E0135", "E0849", "L0140"], SemanticSearch.Together(slip, near, none, "neck burn").Select(i => i.Code));

        // Without an answer from Foundry, all that words found is there.
        Assert.Equal(["E0100", "E0135", "L0140"], SemanticSearch.Together(both, [], none, "cane").Select(i => i.Code));
    }

    [Fact]
    [Trait("Req", "AI-02")]
    public async Task A_code_keeps_its_exact_match_first_and_sends_nothing()
    {
        await Index().RunAsync(TestContext.Current.CancellationToken);
        var embedded = _foundry.Embeddings;

        var found = await Search().CodesAsync("E0100", Date, levelOne: true, TestContext.Current.CancellationToken);

        Assert.Equal(("E0100", "exact"), (found.Items[0].Code, found.Items[0].Matched));
        Assert.Equal(embedded, _foundry.Embeddings);
    }

    [Fact]
    [Trait("Req", "AI-02")]
    [Trait("Req", "WS-05")]
    public async Task A_code_looked_up_as_a_code_is_never_sent_to_the_model()
    {
        // The worksheet looks up the description of each code a line holds, typed or read from a file (DESC-01); a value
        // from a file may hold anything, so that lookup never reaches Foundry, however many letters it has.
        await Index().RunAsync(TestContext.Current.CancellationToken);
        var embedded = _foundry.Embeddings;

        var found = await Search().CodesAsync("TESTX", Date, levelOne: true, TestContext.Current.CancellationToken, byCode: true);

        Assert.Empty(found.Items);
        Assert.Equal(embedded, _foundry.Embeddings);
    }

    [Fact]
    [Trait("Req", "AI-13")]
    [Trait("Req", "SRCH-05")]
    public async Task Search_falls_back_to_text_without_AI_without_an_index_or_when_the_model_version_changes()
    {
        Assert.Empty((await Search().CodesAsync("stick", Date, levelOne: true, TestContext.Current.CancellationToken)).Items);

        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Empty((await Search(_foundry.Connect(signedIn: false)).CodesAsync("stick", Date, levelOne: true, TestContext.Current.CancellationToken)).Items);

        _foundry.EmbeddingModel = "text-embedding-3-small-2";
        Assert.Empty((await Search().CodesAsync("stick", Date, levelOne: true, TestContext.Current.CancellationToken)).Items);
    }

    [Fact]
    [Trait("Req", "AI-02")]
    [Trait("Req", "CPT-10")]
    public async Task A_typed_CPT_shaped_search_stays_local_without_the_attestation()
    {
        await Index().RunAsync(TestContext.Current.CancellationToken);
        var embedded = _foundry.Embeddings;

        // Built at runtime, so no file holds a CPT-shaped string (AGENTS.md).
        var shaped = new string('7', 5) + " stick";
        var found = await Search().CodesAsync(shaped, Date, levelOne: true, TestContext.Current.CancellationToken);

        Assert.Empty(found.Items);
        Assert.Equal(embedded, _foundry.Embeddings);
    }

    [Fact]
    [Trait("Req", "AI-13")]
    public async Task A_new_model_version_builds_a_new_index_beside_the_old_one_which_is_kept_for_rollback()
    {
        var old = await Index().RunAsync(TestContext.Current.CancellationToken);
        _foundry.EmbeddingModel = "text-embedding-3-small-2";

        var next = await Index().RunAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(old.Index, next.Index);
        Assert.Equal(("active", 2, 6), (next.State, next.Passages, next.Descriptions));
        Assert.Equal("text-embedding-3-small-2", await ScalarAsync<string>("SELECT model_version FROM search.embedding_index WHERE state = 'active'"));
        Assert.Equal("meaning", (await Search().CodesAsync("stick", Date, levelOne: true, TestContext.Current.CancellationToken)).Items.Single().Matched);

        Assert.True(await Index().RollBackAsync());
        Assert.Equal(old.Index, await ScalarAsync<Guid>("SELECT id FROM search.embedding_index WHERE state = 'active'"));

        _clock.Advance(EmbeddingIndex.RollbackWindow + TimeSpan.FromMinutes(1));
        _foundry.EmbeddingModel = "text-embedding-3-small-1";
        await Index().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*) FROM search.embedding_index"));
    }

    [Fact]
    [Trait("Req", "AI-13")]
    public async Task Another_embedding_model_is_built_in_full_before_queries_move_to_it()
    {
        var old = await Index().RunAsync(TestContext.Current.CancellationToken);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Foundry:Roles:embeddings:Model"] = "synthetic-embedding",
            ["Foundry:Roles:embeddings:Dimensions"] = "1536",
        }).Build();
        var other = _foundry.Connect(configuration: configuration);
        _foundry.Throttled(EmbeddingIndex.MostThrottled);

        var interrupted = await Index(other).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal((Unavailable.Busy, "building"), (interrupted.Problem, interrupted.State));
        Assert.Equal(old.Index, await ScalarAsync<Guid>("SELECT id FROM search.embedding_index WHERE state = 'active'"));
        Assert.Equal("text-embedding-3-small", Assert.Single(await DeploymentsQueriedAsync()));

        var finished = await Index(other).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal((interrupted.Index, "active"), (finished.Index, finished.State));
        Assert.Equal("synthetic-embedding", await ScalarAsync<string>("SELECT deployment FROM search.embedding_index WHERE state = 'active'"));
    }

    [Fact]
    [Trait("Req", "AI-02")]
    [Trait("Req", "AI-08")]
    public async Task A_run_waits_at_Foundrys_limit_and_carries_on_with_smaller_calls()
    {
        await using var connection = await _database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync("UPDATE search.document_chunk SET text = repeat('long synthetic text ', 199) || ordinal WHERE ordinal < 3");
        _foundry.Throttled(EmbeddingIndex.MostThrottled - 1);

        var report = await Index().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal((null, "active", 2, 6), (report.Problem, report.State, report.Passages, report.Descriptions));

        // Both passages at first; one at a time once that was throttled, and both kinds of text in the end.
        int Texts(int call) => System.Text.Json.JsonDocument.Parse(_foundry.Requests[call].Body).RootElement.GetProperty("input").GetArrayLength();
        Assert.Equal((2, 1), (Texts(0), Texts(1)));
        Assert.Equal(("done", 0L), await connection.QuerySingleAsync<(string, long)>("SELECT state, total - done FROM search.embedding_run"));
    }

    [Fact]
    [Trait("Req", "ADM-06")]
    public async Task An_Admin_sees_how_far_it_is_then_that_it_is_ready_or_why_it_stopped()
    {
        await using var connection = await _database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        Task<MeaningState> ReadAsync(bool signedIn = true) => MeaningState.ReadAsync(connection, _foundry.Connect(signedIn), _clock);
        Assert.Equal(new MeaningState(MeaningState.Starting, null, null, null, false), await ReadAsync());
        Assert.Equal((MeaningState.Stopped, "Sign in to Foundry again."), ((await ReadAsync(signedIn: false)).State, (await ReadAsync(signedIn: false)).Problem));

        // Read as each call arrives: the second one comes a minute after the passages went in.
        var seen = new List<MeaningState>();
        _foundry.Arriving = () =>
        {
            seen.Add(ReadAsync().GetAwaiter().GetResult());
            _clock.Advance(TimeSpan.FromMinutes(1));
        };
        await Index().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new MeaningState(MeaningState.Preparing, 0, null, null, false), seen[0]);
        Assert.Equal((MeaningState.Preparing, false), (seen[1].State, seen[1].Usable));
        Assert.InRange(seen[1].Percent!.Value, 1, 99);
        // A little less than half of the text took the first minute.
        Assert.Equal(2, seen[1].MinutesLeft);
        Assert.Equal(new MeaningState(MeaningState.Ready, null, null, null, true), await ReadAsync());

        // A new text: searches go on by meaning while it is added; at a limit that does not end, it says why it stopped.
        _foundry.Arriving = null;
        await connection.ExecuteAsync("UPDATE search.document_chunk SET level_one = 'absent', text = 'Synthetic new passage' WHERE ordinal = 3");
        _foundry.Throttled(EmbeddingIndex.MostThrottled);
        await Index().RunAsync(TestContext.Current.CancellationToken);

        var stopped = await ReadAsync();
        Assert.Equal((MeaningState.Stopped, true), (stopped.State, stopped.Usable));
        Assert.Equal(
            "Microsoft Foundry's limit was reached too many times in a row. Give the embeddings deployment more tokens per minute. Breaking B tries again every 10 minutes.",
            stopped.Problem);

        await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings(), "test-admin");
        Assert.Equal(MeaningState.Off, (await ReadAsync()).State);
    }

    [Fact]
    [Trait("Req", "ADM-06")]
    public void While_searches_use_it_new_texts_show_as_an_update_and_a_dead_run_as_waiting()
    {
        var now = _clock.GetUtcNow();
        MeaningState.Run Run(long done, int silentMinutes = 0) =>
            new("running", 200, done, 0, now.UtcDateTime.AddMinutes(-4 - silentMinutes), now.UtcDateTime.AddMinutes(-silentMinutes), null, true);
        MeaningState Of(bool usable, MeaningState.Run run) => MeaningState.Of(true, null, usable, run, now);

        Assert.Equal(new MeaningState(MeaningState.Updating, 50, 4, null, true), Of(usable: true, Run(100)));
        Assert.Equal(new MeaningState(MeaningState.Preparing, 25, 12, null, false), Of(usable: false, Run(50)));

        // The hourly look for a new model version, with nothing to add.
        Assert.Equal(MeaningState.Ready, Of(usable: true, Run(200)).State);
        Assert.Equal((MeaningState.Starting, 50), (Of(usable: false, Run(100, silentMinutes: 6)).State, Of(usable: false, Run(100, silentMinutes: 6)).Percent));
    }

    [Fact]
    [Trait("Req", "AI-02")]
    public async Task A_run_is_due_when_AI_is_turned_on_when_data_or_permissions_change_after_a_problem_and_hourly()
    {
        await using var connection = await _database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        var index = Index(clock: TimeProvider.System);
        Task<bool> DueAsync() => index.DueAsync(TestContext.Current.CancellationToken);
        Task AgeAsync(int minutes) => connection.ExecuteAsync("UPDATE search.embedding_run SET updated_at = now() - make_interval(mins => @minutes)", new { minutes });

        Assert.True(await DueAsync());
        await index.RunAsync(TestContext.Current.CancellationToken);
        Assert.False(await DueAsync());

        await connection.ExecuteAsync("INSERT INTO release.document (id, title) VALUES ('synthetic-new', 'Synthetic new document')");
        await connection.ExecuteAsync(
            """
            INSERT INTO release.document_version (document_id, url, sha256, byte_length, retrieved_at, terms_id, list_version, level_one)
            VALUES ('synthetic-new', 'https://www.cms.gov/synthetic-new.pdf', repeat('d', 64), 10, now(), '00000000-0000-7000-8000-000000000010', 1, 'absent')
            """);
        Assert.True(await DueAsync());
        await index.RunAsync(TestContext.Current.CancellationToken);
        Assert.False(await DueAsync());

        await AgeAsync(61);
        Assert.True(await DueAsync());

        // One that is going is left alone, unless it has said nothing for 5 minutes.
        await connection.ExecuteAsync("UPDATE search.embedding_run SET state = 'running'");
        await AgeAsync(1);
        Assert.False(await DueAsync());
        await AgeAsync(6);
        Assert.True(await DueAsync());

        await connection.ExecuteAsync("UPDATE search.embedding_run SET state = 'stopped', problem = 'busy'");
        await AgeAsync(9);
        Assert.False(await DueAsync());
        await AgeAsync(11);
        Assert.True(await DueAsync());

        // Turned off, only the hourly run that deletes what may no longer be kept; turned on again, at once.
        await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings(), "test-admin");
        await index.RunAsync(TestContext.Current.CancellationToken);
        Assert.False(await DueAsync());
        await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings { Enabled = true }, "test-admin");
        Assert.True(await DueAsync());
    }

    [Fact]
    [Trait("Req", "AI-02")]
    [Trait("Req", "ADM-06")]
    public async Task Before_any_data_loads_nothing_is_ready_and_the_first_data_makes_a_run_due()
    {
        await using var connection = await _database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync("UPDATE release.document_version SET replaced_at = now(); UPDATE release.release SET status = 'staged' WHERE status = 'published'");
        var index = Index(clock: TimeProvider.System);

        Assert.Equal("building", (await index.RunAsync(TestContext.Current.CancellationToken)).State);

        // Nothing is on its way, so it does not say that it is starting until something has loaded.
        async Task<string> StateAsync() => (await MeaningState.ReadAsync(connection, _foundry.Connect(), TimeProvider.System)).State;
        Assert.Equal(MeaningState.Empty, await StateAsync());
        Assert.False(await index.DueAsync(TestContext.Current.CancellationToken));
        await connection.ExecuteAsync("UPDATE release.document_version SET replaced_at = NULL");
        Assert.Equal(MeaningState.Starting, await StateAsync());
        Assert.True(await index.DueAsync(TestContext.Current.CancellationToken));
        Assert.Equal("active", (await index.RunAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    [Trait("Req", "AI-02")]
    public async Task Two_runs_never_go_at_once_and_one_stopped_with_its_process_is_due_at_once()
    {
        var index = Index(clock: TimeProvider.System);
        EmbedReport? second = null;
        using var stop = new CancellationTokenSource();
        _foundry.Arriving = () =>
        {
            second = Index().RunAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            stop.Cancel();
        };

        await Assert.ThrowsAnyAsync<Exception>(() => index.RunAsync(stop.Token));

        Assert.True(second!.Elsewhere);
        Assert.True(await index.DueAsync(TestContext.Current.CancellationToken));
        _foundry.Arriving = null;
        Assert.Equal("active", (await index.RunAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    [Trait("Req", "AI-02")]
    public async Task What_makes_a_run_due_covers_every_dataset_with_descriptions()
    {
        var view = await ScalarAsync<string>("SELECT pg_get_viewdef('search.embedding_inputs'::regclass)");

        Assert.All(["hcpcs", SearchService.DentalDataset, .. SearchService.LevelOneDatasets], d => Assert.Contains($"'{d}'", view, StringComparison.Ordinal));
    }

    [Fact]
    public void Fusion_keeps_code_matches_first_and_shows_each_code_once()
    {
        SearchItem Item(string code, string matched) => SearchService.Item(code, $"Synthetic {code}", null, matched, true);
        var fused = SemanticSearch.Fuse(
            [Item("E0100", "prefix"), Item("E0135", "similar")],
            [
                new(Item("E0135", "meaning"), 0.1),
                new(SearchService.Item("A0428", "Synthetic long text", "Synthetic other words", "meaning", longMatched: false), 0.2),
                new(Item("E0100", "meaning"), 0.3),
            ],
            "synthetic");

        Assert.Equal(["E0100", "E0135", "A0428"], fused.Select(i => i.Code));
        Assert.Equal(["prefix", "similar", "meaning"], fused.Select(i => i.Matched));

        // A short description closer in meaning than the long one is shown as the one that matched (CODE-05, DESC-03).
        Assert.Equal("Synthetic other words", fused[2].MatchedDescription);
    }

    // The deployments the active index's queries go to: the model that built it.
    private async Task<IReadOnlyList<string>> DeploymentsQueriedAsync()
    {
        await Search().CodesAsync("stick", Date, levelOne: true, TestContext.Current.CancellationToken);
        await using var connection = await _database.Source.OpenConnectionAsync();
        return [.. await connection.QueryAsync<string>("SELECT DISTINCT deployment FROM ops.ai_usage WHERE feature = 'search'")];
    }
}
