using BreakingB.Admin;
using BreakingB.Ingestion.Documents;
using BreakingB.Ingestion.Reading;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>The CMS documents that answers can cite, and the passages that are kept of them.</summary>
public sealed class DocumentTests : IAsyncLifetime
{
    private const string Manual = "/manuals/manual.pdf";
    private const string Article = "/files/document/article.pdf";

    private static readonly string[] ManualPage =
    [
        "Chapter 15 - Ambulance",
        "Table of Contents",
        "(Rev. 13464; Issued: 11-14-25)",
        "10 - Overview",
        "10.1 - A Heading on",
        "Two Lines",
        "20 - Payment",
        "10 - Overview",
        "(Rev. 1696; Issued:  03-06-09; Effective/Implementation Date:  04-06-09)",
        "10.1 - A Heading on",
        "Two Lines",
        "(Rev. 1, 10-01-03)",
        "The first rule.",
    ];

    private static readonly string[] SecondPage =
    [
        "Its second line, under section 13456 of the Act.",
        "20 - Payment",
        "(Rev. 10; Issued: 11-13-26; Effective: Upon",
        "Implementation)",
        "Issued before the review, but put in the manual since.",
        "20.1 - Codes",
        "(Rev. 9, 10-01-03)",
        $"Like {Files.LevelOneShape}.",
        "30 - Listed",
        "(Rev. 9, 10-01-03)",
        "The review found some here.",
        "30.1 - Below It",
        "(Rev. 9, 10-01-03)",
        "And here.",
        "Transmittals Issued for this Chapter",
        "40 - Not a Section",
        "(Rev. 9, 10-01-03)",
        "Not a passage.",
    ];

    // Chapter 12's words, with synthetic modifiers; unusual services' words are missing, so it is not found.
    private static readonly string[] ModifierPage =
    [
        "Chapter 12 - Physicians",
        "Table of Contents",
        "(Rev. 13464; Issued: 11-14-25)",
        "20.5 - Adjustments",
        "40.2 - Modifiers",
        "40.4 - Payment",
        "20.5 - Adjustments",
        "(Rev. 1, 10-01-03)",
        "No adjustments are made for CPT modifiers -QA (one), -QB (two",
        "words), and -QC (three); and",
        "40.2 - Modifiers",
        "(Rev. 1, 10-01-03)",
        "A service that is significantly less than usually required may be billed with the \"-QE\" modifier.",
        "For these, physicians use CPT modifier \"-QF\" for these return trips.",
        "40.4 - Payment",
        "(Rev. 1, 10-01-03)",
        "Separate payment is allowed for visits and procedures billed with modifier \"-QF\" or \"-QG.\"",
    ];

    private Bench _bench = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private FakeCms Cms => _bench.Cms;

    public async ValueTask InitializeAsync() => _bench = await Bench.CreateAsync("zip-locality");

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "DOC-01")]
    [Trait("Req", "ING-03")]
    public async Task Manual_is_split_at_its_sections_with_its_origin_recorded()
    {
        Cms.Pdf(Manual, Pdf(ManualPage, SecondPage[..1]));
        await CheckAsync(ManualList());
        Assert.Equal(
            ["10.1|A Heading on Two Lines|1|2|The first rule.\nIts second line, under section 13456 of the Act."],
            await _bench.ListAsync<string>("SELECT concat_ws('|', section, heading, first_page, last_page, text) FROM search.document_chunk ORDER BY ordinal"));
        Assert.Equal(
            "manual|https://www.cms.gov/manuals/manual.pdf|Rev. 13464; Issued: 11-14-25|absent|64|t|t",
            await _bench.QueryAsync<string>(
                "SELECT concat_ws('|', document_id, url, publisher_version, level_one, length(sha256), byte_length > 0, retrieved_at IS NOT NULL) FROM release.document_version"));
    }

    [Fact]
    [Trait("Req", "CPT-09")]
    [Trait("Req", "DOC-02")]
    public async Task Only_passages_surely_free_of_licensed_content_keep_their_words()
    {
        Cms.Pdf(Manual, Pdf(ManualPage, SecondPage));
        await CheckAsync(ManualList());
        Assert.Equal(
            ["10.1 absent t t", "20 unknown f f", "20.1 unknown f f", "30 unknown f f", "30.1 unknown f f"],
            await _bench.ListAsync<string>(
                "SELECT concat_ws(' ', section, level_one, text IS NOT NULL, heading IS NOT NULL) FROM search.document_chunk ORDER BY ordinal"));
        Assert.Equal("unknown", await _bench.QueryAsync<string>("SELECT level_one FROM release.document_version"));
        Assert.Empty(_bench.Archived);
    }

    [Fact]
    [Trait("Req", "CPT-06")]
    [Trait("Req", "DOC-02")]
    public async Task Passages_that_may_hold_Level_I_content_keep_their_words_while_CPT_content_is_kept_and_lose_them_on_removal()
    {
        const string Passages = "SELECT concat_ws(' ', section, level_one, text IS NOT NULL) FROM search.document_chunk ORDER BY ordinal";
        await _bench.ExecuteAsync("INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')");
        Cms.Pdf(Manual, Pdf(ManualPage, SecondPage));
        await CheckAsync(ManualList());
        Assert.Equal(["10.1 absent t", "20 unknown t", "20.1 unknown t", "30 unknown t", "30.1 unknown t"], await _bench.ListAsync<string>(Passages));
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM search.document_chunk WHERE heading IS NULL"));

        // Embedded under the AI use of CPT; the removal takes the words and vectors of all but the passage free of it.
        await _bench.ExecuteAsync(
            """
            INSERT INTO search.embedding_index (id, deployment, model, dimensions, state, created_at)
            VALUES ('00000000-0000-7000-8000-000000000092', 'synthetic', 'synthetic', 1536, 'active', now());
            INSERT INTO search.chunk_embedding (index_id, version_id, ordinal, embedding)
            SELECT '00000000-0000-7000-8000-000000000092', version_id, ordinal, array_fill(0.1::real, ARRAY[1536])::vector FROM search.document_chunk;
            INSERT INTO ops.cpt_removal (requested_by) VALUES ('admin');
            """);
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["10.1 absent t", "20 unknown f", "20.1 unknown f", "30 unknown f", "30.1 unknown f"], await _bench.ListAsync<string>(Passages));
        Assert.Equal(1, await _bench.QueryAsync<int>("SELECT count(*) FROM search.document_chunk WHERE heading IS NOT NULL"));
        Assert.Equal(["10.1"], await _bench.ListAsync<string>("SELECT c.section FROM search.chunk_embedding e JOIN search.document_chunk c USING (version_id, ordinal)"));
    }

    [Fact]
    [Trait("Req", "DOC-02")]
    public async Task Document_nobody_reviewed_counts_as_holding_licensed_content()
    {
        Cms.Pdf(Manual, Pdf(ManualPage));
        Cms.Pdf(Article, Pdf(Words()));
        await CheckAsync(ManualList(review: ""), ArticleList($"review: {{ on: 2026-12-08, sha256: {new string('0', 64)} }}"));
        Assert.Equal(["unknown", "unknown"], await _bench.ListAsync<string>("SELECT level_one FROM search.document_chunk WHERE text IS NULL"));
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public async Task Changed_document_replaces_its_passages_and_keeps_its_record()
    {
        Cms.Pdf(Manual, Pdf(ManualPage));
        await CheckAsync(ManualList());
        await CheckAsync(ManualList());
        Assert.Equal(1, Cms.FilesSent);
        Assert.Equal(1, await _bench.QueryAsync<int>("SELECT count(*) FROM release.document_version"));

        Cms.Pdf(Manual, Pdf([.. ManualPage[..^1], "Another rule."]));
        await CheckAsync(ManualList());
        Assert.Equal(["Another rule."], await _bench.ListAsync<string>("SELECT text FROM search.document_chunk"));
        Assert.Equal([true, false], await _bench.ListAsync<bool>("SELECT replaced_at IS NOT NULL FROM release.document_version ORDER BY id"));

        // A new review of the same file.
        await CheckAsync(ManualList(review: "", version: 2));
        Assert.Equal(["unknown"], await _bench.ListAsync<string>("SELECT level_one FROM search.document_chunk"));
        await CheckAsync(ManualList());
        Assert.Equal(["absent"], await _bench.ListAsync<string>("SELECT level_one FROM search.document_chunk"));

        await CheckAsync(ArticleList(string.Empty));
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM search.document_chunk"));
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM release.document_version WHERE replaced_at IS NULL"));
    }

    [Theory]
    [Trait("Req", "DOC-02")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Review_that_is_withdrawn_takes_effect_before_the_document_is_read_again(bool autoDownload)
    {
        Cms.Pdf(Manual, Pdf(ManualPage));
        await CheckAsync(ManualList());
        Assert.Equal(["absent"], await _bench.ListAsync<string>("SELECT level_one FROM search.document_chunk"));

        await _bench.SetAsync(new IngestionSettings { AutoDownload = autoDownload });
        Cms.Fail("https://www.cms.gov" + Manual, System.Net.HttpStatusCode.NotFound);
        await _bench.Ingestor.CheckDocumentsAsync(Parse(2, ManualList(review: "")), Cancel);
        Assert.Equal(
            ["10.1 unknown f f"],
            await _bench.ListAsync<string>("SELECT concat_ws(' ', section, level_one, text IS NOT NULL, heading IS NOT NULL) FROM search.document_chunk"));
        Assert.Equal("unknown", await _bench.QueryAsync<string>("SELECT level_one FROM release.document_version"));
    }

    [Fact]
    [Trait("Req", "DOC-02")]
    public async Task Section_with_a_heading_of_another_form_in_it_counts_as_unreviewed()
    {
        Cms.Pdf(Manual, Pdf([.. ManualPage, "Exhibit 2", "(Rev. 10, 11-13-26)", "Changed since the review."]));
        await CheckAsync(ManualList());
        Assert.Equal(["10.1 unknown f"], await _bench.ListAsync<string>("SELECT concat_ws(' ', section, level_one, text IS NOT NULL) FROM search.document_chunk"));
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public async Task New_list_is_applied_at_the_next_run()
    {
        Cms.Pdf(Manual, Pdf(ManualPage));
        await CheckAsync(ManualList(review: ""));
        await _bench.Ingestor.CheckDocumentsAsync(Parse(2, ManualList()), Cancel);
        Assert.Equal(["absent"], await _bench.ListAsync<string>("SELECT level_one FROM search.document_chunk"));
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public async Task Document_inside_a_release_is_read_from_the_newest()
    {
        const string Old = "2026 End of Year Zip Code File (ZIP)";
        Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow()));
        Cms.File("/files/zip/old.zip", Files.Zips(1_000_000, Files.ZipRow(quarter: "20264")));
        Cms.Links(FakeCms.ZipPage, (LocationTests.ZipLink, "/files/zip/zip.zip"), (Old, "/files/zip/old.zip"));
        await _bench.CheckAsync();
        Assert.Equal(2, (await _bench.InUseAsync()).Count);
        await CheckAsync("""
              - { id: layout, title: Layout, dataset: zip-locality, member: 'ZIP5lyout\.txt' }
            """);
        Assert.Equal(LocationTests.ZipLink, await _bench.QueryAsync<string>("SELECT publisher_version FROM release.document_version"));
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public async Task Document_inside_a_release_is_read_from_the_archive()
    {
        Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow()));
        Cms.Links(FakeCms.ZipPage, (LocationTests.ZipLink, "/files/zip/zip.zip"));
        var layout = """
              - { id: layout, title: Layout, dataset: zip-locality, member: 'ZIP5lyout\.txt' }
            """;
        await CheckAsync(layout);
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM release.document_version"));

        await _bench.CheckAsync();
        await CheckAsync(layout);
        Assert.Equal(
            $"https://www.cms.gov/files/zip/zip.zip|ZIP5lyout.txt|{LocationTests.ZipLink}",
            await _bench.QueryAsync<string>("SELECT concat_ws('|', url, member, publisher_version) FROM release.document_version"));
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public async Task Problem_with_one_document_leaves_its_last_version_and_the_others()
    {
        Cms.Pdf(Manual, Pdf(ManualPage));
        Cms.Pdf(Article, Pdf(Words()));
        await CheckAsync(ManualList(), ArticleList(string.Empty));

        foreach (var broken in new Action[]
        {
            () => Cms.Fail("https://www.cms.gov" + Manual, System.Net.HttpStatusCode.NotFound),
            () => Cms.Pdf(Manual, Pdf(["No sections."])),
            () => Cms.Pdf(Manual, [.. "%PDF-1.7 "u8, .. new byte[2000]]),
            () => Cms.Page("https://www.cms.gov" + Manual, "A page instead."),
        })
        {
            broken();
            Cms.Pdf(Article, Pdf(Words()));
            await CheckAsync(ManualList(), ArticleList(string.Empty));
            Assert.Equal(["manual"], await _bench.ListAsync<string>("SELECT document_id FROM release.notice WHERE resolved_at IS NULL AND kind = 'document'"));
            Assert.Equal(1, await _bench.QueryAsync<int>("SELECT count(*) FROM search.document_chunk WHERE section = '10.1'"));
        }

        Assert.Equal(5, await _bench.QueryAsync<int>("SELECT count(*) FROM release.document_version WHERE document_id = 'article'"));
        Cms.Pdf(Manual, Pdf(ManualPage));
        await CheckAsync(ManualList(), ArticleList(string.Empty));
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM release.notice WHERE resolved_at IS NULL AND kind = 'document'"));
    }

    [Fact]
    [Trait("Req", "ING-20")]
    public async Task Nothing_is_downloaded_once_the_terms_have_changed()
    {
        Cms.Page(FakeCms.Terms, "All rights reserved.");
        Cms.Pdf(Manual, Pdf(ManualPage));
        await CheckAsync(ManualList());
        Assert.Equal(0, Cms.FilesSent);
        Assert.Contains("have changed", await _bench.QueryAsync<string>("SELECT message FROM release.notice"), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public void Long_passage_is_split_at_a_line()
    {
        var lines = Enumerable.Range(1, 100).Select(i => new DocumentLine(i, new string('x', 99))).ToList();
        var chunks = Chunk.Split(lines, sections: false);
        Assert.Equal([(1, 40), (41, 80), (81, 100)], chunks.Select(c => (c.FirstPage, c.LastPage)));
        Assert.All(chunks, c => Assert.InRange(c.Text.Length, 1, 4000));
        Assert.Single(Chunk.Split([new DocumentLine(1, new string('x', 9999))], sections: false));
    }

    [Theory]
    [Trait("Req", "DOC-02")]
    [InlineData("Plain words about A0428 in 2027, $1,234.56 and 1234.", false)]
    [InlineData("Section 13456 of the Act, CR 14683, Transmittal 13464 and 58 FR 34919", false)]
    [InlineData("Change Request (CR) Information\nNumber: 14683", false)]
    [InlineData("AMAZING modifiers NU and RR", false)]
    [InlineData("a CPT code", true)]
    [InlineData("the American Medical\nAssociation", true)]
    [InlineData("code {0}", true)]
    [InlineData("({0})", true)]
    [InlineData("code {1}T", true)]
    [InlineData("modifier -{2}", true)]
    [InlineData("modifiers “{2}”", true)]
    [InlineData("the -{2} modifier", true)]
    public void Signs_of_licensed_content_are_found(string text, bool found) =>
        Assert.Equal(found, LevelOneScan.Finds(string.Format(null, text, Files.LevelOneShape, Files.LevelOneShape[1..], Files.LevelOneShape[3..])));

    [Fact]
    [Trait("Req", "DOC-01")]
    public void Built_in_list_is_sound()
    {
        var list = DocumentList.BuiltIn;
        Assert.Equal(list.Documents.Count, list.Documents.Select(d => d.Id).Distinct().Count());
        Assert.All(list.Documents, d => Assert.True(d.Url is null ? Sources.Definitions.BuiltIn.Any(s => s.Dataset == d.Dataset) : Sources.Definitions.Hosts.Allows(new Uri(d.Url))));
    }

    [Theory]
    [InlineData("  - { id: a, title: A }")]
    [InlineData("  - { id: a, title: A, url: https://www.cms.gov/a.pdf, member: a }")]
    [InlineData("  - { id: a, title: A, dataset: a }")]
    [InlineData("  - { id: a, title: A, url: https://www.cms.gov/a.pdf, sections: true, review: { on: 2026-12-08, sha256: a } }")]
    [InlineData("  - { id: a, title: A, url: https://www.cms.gov/a.pdf, sections: true, review: { on: 2026-12-08, except: [a] } }")]
    [InlineData("  - { id: a, title: A, url: https://www.cms.gov/a.pdf, review: { on: 2026-12-08, sha256: a, revisions: a } }")]
    [InlineData("  - { id: a, title: A, url: https://www.cms.gov/a.pdf, review: { on: 2026-12-08 } }")]
    [InlineData("  - { id: a, title: A, url: https://www.cms.gov/a.html, part: main, sections: true }")]
    [InlineData("  - { id: a, title: A, dataset: a, member: a, part: main }")]
    public void List_that_makes_no_sense_is_refused(string document) => Assert.Throws<InvalidDataException>(() => Parse(1, document));

    [Fact]
    [Trait("Req", "CPT-06")]
    [Trait("Req", "DOC-01")]
    public async Task Payment_modifiers_are_read_only_while_cpt_content_is_enabled_and_once_for_a_version_in_use()
    {
        // Synthetic: the manual's words around modifiers of a shape no real modifier has here, labeled as such (ADR 0021).
        Cms.Pdf(Manual, Pdf(ModifierPage));
        var list = $"#1\n  - id: claims-manual-12\n    title: Chapter 12\n    url: https://www.cms.gov{Manual}\n    sections: true\n";
        await CheckAsync(list);
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM release.payment_modifier_reading"));
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM search.document_chunk WHERE text IS NOT NULL"));

        await _bench.ExecuteAsync("INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')");
        await CheckAsync(list);
        Assert.Equal(2, Cms.FilesSent);
        Assert.Equal(1, await _bench.QueryAsync<int>("SELECT count(*) FROM release.document_version"));

        // Its passages, which may hold Level I content, now keep their words (DOC-02).
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM search.document_chunk WHERE text IS NULL OR heading IS NULL AND section IS NOT NULL"));
        Assert.Equal(
            [
                "anesthesia-without-time||50", "no-adjustment|QA,QB,QC|20.5|1", "reduced-services|QE|40.2|1", "return-to-operating-room|QF|40.2|1",
                "separate-payment|QF,QG|40.4|1", "unusual-services||40.2",
            ],
            await _bench.ListAsync<string>(
                "SELECT concat_ws('|', role, array_to_string(modifiers, ','), section, page) FROM release.payment_modifier_reading ORDER BY role"));
        Assert.Contains("CPT modifiers -QA", await _bench.QueryAsync<string>("SELECT words FROM release.payment_modifier_reading WHERE role = 'no-adjustment'"), StringComparison.Ordinal);

        Assert.Equal(
            ["Chapter 12: 4 payment lists wait for an Admin, new or changed by Medicare. On the CPT content page, see what each says and choose Use Medicare's lists and save."],
            await _bench.ListAsync<string>("SELECT message FROM release.notice WHERE resolved_at IS NULL AND document_id = 'claims-manual-12'"));

        // Read once: the next check asks only whether the file changed. Once confirmed as read, the notice is resolved.
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.payment_modifier (role, modifiers, cms_modifiers, confirmed_by)
            SELECT role, modifiers, modifiers, 'admin' FROM release.payment_modifier_reading
            """);
        await CheckAsync(list);
        Assert.Equal(2, Cms.FilesSent);
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM release.notice WHERE resolved_at IS NULL"));
    }

    // Chosen at setup: CMS's lists are used as soon as they are read, in that Admin's name, with nothing left to press. What
    // CMS changes later waits for an Admin, and a list already confirmed is never touched.
    [Fact]
    [Trait("Req", "ADM-10")]
    [Trait("Req", "CPT-07")]
    [Trait("Req", "DOC-01")]
    public async Task Lists_chosen_at_setup_are_confirmed_when_first_read_and_a_later_change_waits()
    {
        Cms.Pdf(Manual, Pdf(ModifierPage));
        var list = $"#1\n  - id: claims-manual-12\n    title: Chapter 12\n    url: https://www.cms.gov{Manual}\n    sections: true\n";
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.setting (key, value, updated_by) VALUES
              ('cpt', jsonb_build_object('mode', 'download'), 'admin'),
              ('setup', jsonb_build_object('completedAt', now(), 'completedBy', 'jane', 'useMedicareLists', true), 'jane');
            INSERT INTO ops.payment_modifier (role, modifiers, cms_modifiers, confirmed_by) VALUES ('reduced-services', '{QZ}', '{QE}', 'someone');
            """);
        await CheckAsync(list);
        const string Lists = "SELECT concat_ws('|', role, array_to_string(modifiers, ','), confirmed_by) FROM ops.payment_modifier ORDER BY role";
        string[] expected = ["no-adjustment|QA,QB,QC|jane", "reduced-services|QZ|someone", "return-to-operating-room|QF|jane", "separate-payment|QF,QG|jane"];
        Assert.Equal(expected, await _bench.ListAsync<string>(Lists));
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM release.notice WHERE resolved_at IS NULL"));

        // The audit log names the roles, never a code or modifier: they are CPT content.
        var audit = await _bench.QueryAsync<string>("SELECT actor || ' ' || new_value::text FROM ops.audit_entry WHERE action = 'use the lists chosen at setup'");
        Assert.StartsWith("jane", audit, StringComparison.Ordinal);
        Assert.Contains("no-adjustment", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("QA", audit, StringComparison.Ordinal);

        Cms.Pdf(Manual, Pdf([.. ModifierPage.Select(l => l.Replace("-QE", "-QH", StringComparison.Ordinal))]));
        await CheckAsync(list);
        Assert.Equal(expected, await _bench.ListAsync<string>(Lists));
        Assert.Equal(1, await _bench.QueryAsync<int>("SELECT count(*) FROM release.notice WHERE resolved_at IS NULL AND message LIKE 'Chapter 12: 1 payment list waits%'"));
    }

    // Synthetic: a web page in the form of CMS's preventive services pages, with a made-up code shape (ADR 0052).
    [Fact]
    [Trait("Req", "DOC-01")]
    [Trait("Req", "CPT-06")]
    [Trait("Req", "ADJ-06")]
    public async Task Part_of_a_web_page_is_read_as_a_document_and_gives_its_codes()
    {
        const string Address = "https://www.cms.gov/services/TOBACCO.html";
        var list = $"#1\n  - id: preventive-tobacco\n    title: A page\n    url: {Address}\n    part: '#WRAPPER'\n";
        var padding = string.Concat(Enumerable.Repeat("<li>menu</li>", 100));
        string Page(string pays) =>
            $"<ul>{padding}</ul><div id=\"WRAPPER\"><h2>CPT Codes</h2><dl><dt><b>{Files.LevelOneShape}</b></dt><dd>— A service</dd></dl><h2>ICD-10 Codes</h2><h2>Patient Pays</h2><ul><li>{pays}</li></ul><script>x</script></div>";

        await _bench.ExecuteAsync("INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')");
        Cms.Page(Address, Page("No copayment, coinsurance, or deductible"));
        await CheckAsync(list);
        Assert.Equal(
            $"CPT Codes\n{Files.LevelOneShape}\n— A service\nICD-10 Codes\nPatient Pays\nNo copayment, coinsurance, or deductible",
            await _bench.QueryAsync<string>("SELECT text FROM search.document_chunk"));
        Assert.Equal("unknown", await _bench.QueryAsync<string>("SELECT level_one::text FROM search.document_chunk"));
        Assert.Equal([Files.LevelOneShape], await _bench.QueryAsync<string[]>("SELECT modifiers FROM release.payment_modifier_reading WHERE role = 'preventive-tobacco'"));

        // A page without the part, or a file that is no page, leaves the last version and says so.
        foreach (var broken in new Action[] { () => Cms.Page(Address, padding), () => Cms.Pdf("/services/TOBACCO.html", Pdf(Words())) })
        {
            broken();
            await CheckAsync(list);
            Assert.Equal(1, await _bench.QueryAsync<int>("SELECT count(*) FROM release.notice WHERE resolved_at IS NULL AND kind = 'document' AND document_id = 'preventive-tobacco'"));
            Assert.Equal(1, await _bench.QueryAsync<int>("SELECT count(*) FROM release.document_version"));
        }
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public void Web_page_text_has_a_line_for_each_block_and_none_of_the_site_around_it()
    {
        var page = "<nav>Menu</nav><div id='a'>One <b>and\n the</b> same<br>Two<ul><li>Three</li></ul><button>Print</button><style>x{}</style></div>"u8.ToArray();
        Assert.Equal(["One and the same", "Two", "Three"], DocumentText.Page(page, "#a", "x").Select(l => l.Text));
        Assert.Throws<ContentException>(() => DocumentText.Page(page, "#b", "x"));
        Assert.Throws<ContentException>(() => DocumentText.Page("<div id='a'><script>x</script></div>"u8.ToArray(), "#a", "x"));
    }

    [Fact]
    public void Text_is_read_without_characters_that_cannot_be_stored()
    {
        Assert.Equal([new DocumentLine(1, "a"), new DocumentLine(1, "b")], DocumentText.Read("a\0\r\n\r\n b "u8.ToArray(), "x"));
        Assert.Throws<ContentException>(() => DocumentText.Read(" \r\n"u8.ToArray(), "x"));
    }

    private static string ManualList(string review = "review: { on: 2026-12-08, except: [\"30\"], revisions: 1 9 }", int version = 1) =>
        $"#{version}\n  - id: manual\n    title: Manual\n    url: https://www.cms.gov{Manual}\n    sections: true\n    {review}\n";

    private static string ArticleList(string review) => $"  - id: article\n    title: Article\n    url: https://www.cms.gov{Article}\n    {review}\n";

    private static DocumentList Parse(int version, params string[] documents) => DocumentList.Parse($$"""
        version: {{version}}
        terms: { source: {{FakeCms.Terms}}, quote: It is a public domain web site., verifiedOn: 2026-12-08, mayRetrieve: true, mayStore: true, mayUse: true }
        documents:

        """ + string.Concat(documents));

    // Different each time, and long enough to be plausible.
    private static string[] Words() => [.. Enumerable.Range(0, 20).Select(_ => $"Plain words {Guid.NewGuid()}")];

    private static byte[] Pdf(params string[][] pages)
    {
        using var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var lines in pages)
        {
            var page = builder.AddPage(PageSize.A4);
            for (var i = 0; i < lines.Length; i++)
            {
                page.AddText(lines[i], 10, new PdfPoint(40, 800 - (20 * i)), font);
            }
        }

        return builder.Build();
    }

    /// <summary>A day later, checks the documents.</summary>
    private Task CheckAsync(params string[] documents)
    {
        _bench.Time.Advance(TimeSpan.FromDays(1));
        return _bench.Ingestor.CheckDocumentsAsync(Parse(documents[0].StartsWith("#2", StringComparison.Ordinal) ? 2 : 1, documents), Cancel);
    }
}
