using BreakingB.Admin;
using BreakingB.Ingestion.Download;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>First Coast's contractor-priced fees through the pipeline (PS-09). Every amount is made up.</summary>
public sealed class ContractorLoadTests : IAsyncLifetime
{
    private const string Name = "First Coast contractor-priced fees 2026, Florida locality 04";

    // The rows of the release in use: a file loaded again is a new revision, and the earlier one keeps its rows.
    private const string InUse = "SELECT count(*) FROM ref.rate_contractor WHERE release_id IN (SELECT id FROM release.active_releases())";

    // The terms as Breaking B reads them, which an Admin accepts before the files are used at all (ADR 0050).
    private static readonly string TermsSha256 = PageText.Sha256(PageText.Main(ContractorSourceTests.TermsText, "article")!);

    private Bench _bench = null!;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("contractor-fees-first-coast");
        _bench.Cms.Page(ContractorSourceTests.Page, """<main><p>Loc 04 <a href="/data/fees/2026/mpfsdb-fl04-c-2026.zip">Download</a></p></main>""");
        _bench.Cms.Page(ContractorSourceTests.Terms, ContractorSourceTests.TermsText);
        _bench.Cms.File("https://medicare.fcso.com/data/fees/2026/mpfsdb-fl04-c-2026.zip", Files.Zip(
            (ContractorSourceTests.Member, ContractorSourceTests.Text(
                ContractorSourceTests.Row("", "G0480", "", "12.34"),
                ContractorSourceTests.Row("#", "G0480", "", "10"),
                ContractorSourceTests.Row("C", "R0070", "TC", "2323.9"),
                ContractorSourceTests.Row("", Files.LevelOneShape, "", "1.00"))),
            ("padding", new byte[100_000])));
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    private Task AcceptTermsAsync() =>
        _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('contractor-fees-first-coast', 'use', @TermsSha256, 'x', 'admin');
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'licenses');
            """,
            new { TermsSha256 });

    [Fact]
    [Trait("Req", "CPT-12")]
    [Trait("Req", "ING-20")]
    public async Task Nothing_is_downloaded_or_loaded_until_an_Admin_accepts_the_terms_which_alone_let_in_the_level_two_rows()
    {
        await _bench.CheckAsync();
        Assert.Equal("held license", await _bench.StatusAsync(Name));
        Assert.Equal(0, _bench.Cms.FilesSent);
        Assert.Equal(0, await _bench.QueryAsync<long>("SELECT count(*) FROM ref.rate_contractor"));
        Assert.Equal(TermsSha256, await _bench.QueryAsync<string>("SELECT sha256 FROM release.license_text WHERE license = 'contractor-fees-first-coast'"));

        await AcceptTermsAsync();
        await _bench.Ingestor.CheckLicensedAsync(TestContext.Current.CancellationToken);
        Assert.Equal("published", await _bench.StatusAsync(Name));
        Assert.Equal(3, await _bench.QueryAsync<long>(InUse));
    }

    // Check for new files now: a website that was down at the last check is asked again at once, its terms are read, and
    // whoever asked is told what came of it; nothing asked checks nothing (ADM-06).
    [Fact]
    [Trait("Req", "ADM-06")]
    [Trait("Req", "ADM-10")]
    public async Task A_check_an_admin_asks_for_runs_at_once_and_says_what_it_found()
    {
        var cancel = TestContext.Current.CancellationToken;
        _bench.Cms.Fail(ContractorSourceTests.Terms, System.Net.HttpStatusCode.ServiceUnavailable);
        await _bench.CheckAsync();
        Assert.Equal(0, await _bench.QueryAsync<long>("SELECT count(*) FROM release.license_text"));
        var asked = _bench.Cms.Requests.Count;
        await _bench.Ingestor.CheckRequestedAsync(cancel);
        Assert.Equal(asked, _bench.Cms.Requests.Count);

        _bench.Cms.Page(ContractorSourceTests.Terms, ContractorSourceTests.TermsText);
        await _bench.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'check')");
        await _bench.Ingestor.CheckRequestedAsync(cancel);
        Assert.Equal(TermsSha256, await _bench.QueryAsync<string>("SELECT sha256 FROM release.license_text WHERE license = 'contractor-fees-first-coast'"));
        const string Outcome = "SELECT detail FROM release.cpt_removal_outcome ORDER BY finished_at DESC LIMIT 1";
        Assert.StartsWith("No new files", await _bench.QueryAsync<string>(Outcome), StringComparison.Ordinal);

        // Checked a moment ago, so not due by itself: asked for, it is checked all the same.
        await AcceptTermsAsync();
        await _bench.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'check')");
        await _bench.Ingestor.CheckRequestedAsync(cancel);
        Assert.Equal("published", await _bench.StatusAsync(Name));
        Assert.StartsWith("1 new file is in use", await _bench.QueryAsync<string>(Outcome), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "CPT-09")]
    public async Task A_locality_loads_for_its_year_without_level_one_rows_and_names_each_column()
    {
        await AcceptTermsAsync();
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Name));
        Assert.Equal(
            [
                "09102|04|none|G0480||12.34|11.72|13.48|[2026-01-01,2027-01-01)|1",
                "09102|04|facility|G0480||10|11.72|13.48|[2026-01-01,2027-01-01)|2",
                "09102|04|opps_cap|R0070|TC|2323.9|11.72|13.48|[2026-01-01,2027-01-01)|3",
            ],
            await _bench.ListAsync<string>(
                "SELECT concat_ws('|', contractor, locality, note, code, modifier, par, nonpar, limiting_charge, service_dates, source_row) FROM ref.rate_contractor ORDER BY source_row"));
        Assert.Equal(
            ["limiting_charge|LIMITING CHARGE|6", "nonpar|NON-PAR AMOUNT|5", "par|PAR AMOUNT|4"],
            await _bench.ListAsync<string>(
                "SELECT concat_ws('|', field, published_name, position) FROM release.source_field WHERE table_name = 'rate_contractor' AND field IN ('par', 'nonpar', 'limiting_charge') ORDER BY field"));
    }

    [Fact]
    [Trait("Req", "CPT-12")]
    [Trait("Req", "CPT-04")]
    public async Task Accepting_the_terms_with_the_AMA_license_loads_the_level_one_rows_at_once_and_withdrawing_the_terms_removes_every_row()
    {
        var cancel = TestContext.Current.CancellationToken;
        await AcceptTermsAsync();
        await _bench.CheckAsync();
        Assert.Equal(3, await _bench.QueryAsync<long>("SELECT count(*) FROM ref.rate_contractor"));

        // The terms alone do not let the Level I rows in, even with CPT content set to download: they need a held AMA license too.
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin');
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'licenses');
            """);
        await _bench.Ingestor.CheckLicensedAsync(cancel);
        Assert.Equal(3, await _bench.QueryAsync<long>(InUse));

        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (repeat('1', 64), 'x', 'admin');
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'licenses');
            """);
        await _bench.Ingestor.CheckLicensedAsync(cancel);
        Assert.Equal(4, await _bench.QueryAsync<long>(InUse));
        Assert.Equal([Files.LevelOneShape], await _bench.ListAsync<string>(InUse.Replace("count(*)", "code", StringComparison.Ordinal) + " AND code ~ '^[0-9]'"));
        Assert.Equal(0, await _bench.QueryAsync<long>(
            "SELECT count(*) FROM ops.cpt_removal r WHERE NOT EXISTS (SELECT FROM release.cpt_removal_outcome o WHERE o.removal_id = r.id)"));
        var original = await _bench.QueryAsync<string>("SELECT sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id WHERE r.name = @Name ORDER BY a.retrieved_at DESC LIMIT 1", new { Name });
        Assert.Contains(_bench.Archived, f => f.EndsWith(original, StringComparison.Ordinal));
        const string Published = "SELECT a.level_one_published FROM release.artifact a JOIN release.release r ON r.id = a.release_id WHERE r.name = @Name ORDER BY a.retrieved_at DESC LIMIT 1";
        Assert.True(await _bench.QueryAsync<bool>(Published, new { Name }));

        var filtered = await _bench.QueryAsync<string>("SELECT filtered_sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id WHERE r.name = @Name ORDER BY a.retrieved_at DESC LIMIT 1", new { Name });

        // Withdrawn: every row of the dataset goes, with its archived files (ADR 0050).
        await _bench.ExecuteAsync(
            """
            UPDATE ops.license_acceptance SET withdrawn_at = now() WHERE license = 'contractor-fees-first-coast';
            INSERT INTO ops.cpt_removal (requested_by, scope, dataset) VALUES ('admin', 'contractor', 'contractor-fees-first-coast');
            """);
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(cancel));
        Assert.Equal(0, await _bench.QueryAsync<long>("SELECT count(*) FROM ref.rate_contractor"));
        Assert.DoesNotContain(_bench.Archived, f => f.EndsWith(original, StringComparison.Ordinal) || f.EndsWith(filtered, StringComparison.Ordinal));
        Assert.False(await _bench.QueryAsync<bool>(Published, new { Name }));
        Assert.StartsWith("Deleted ", await _bench.QueryAsync<string>(
            "SELECT o.detail FROM release.cpt_removal_outcome o JOIN ops.cpt_removal r ON r.id = o.removal_id WHERE r.scope = 'contractor'"), StringComparison.Ordinal);

        // Accepted again: the files are downloaded again and loaded, with their Level I rows under the AMA license.
        await AcceptTermsAsync();
        await _bench.Ingestor.CheckLicensedAsync(cancel);
        Assert.Equal(4, await _bench.QueryAsync<long>(InUse));
    }

    // A new year's file for one locality is compared with that locality of the year before, not with all of them: the others'
    // rows are neither missing from it nor counted (ING-13, ADM-04).
    [Fact]
    [Trait("Req", "ING-13")]
    [Trait("Req", "ADM-04")]
    public async Task A_locality_of_a_new_year_is_compared_with_the_same_locality_only()
    {
        string[] codes = ["G0480", "G0481", "G0482", "R0070"];
        void Publish(int year, string locality, params string[] rows) =>
            _bench.Cms.File($"https://medicare.fcso.com/data/fees/{year}/mpfsdb-fl{locality}-c-{year}.zip", Files.Zip(
                ($"mpfsdb-fl{locality}-c-{year}.txt", ContractorSourceTests.Text([.. rows.Select(c => ContractorSourceTests.Row("", c, "", "12.34"))])),
                ("padding", new byte[100_000])));
        _bench.Cms.Page(ContractorSourceTests.Page, "<main>" + string.Concat(from year in Enumerable.Range(2026, 2)
                                                                             from locality in Enumerable.Range(3, 2)
                                                                             select $"""<p>Loc 0{locality} <a href="/data/fees/{year}/mpfsdb-fl0{locality}-c-{year}.zip">Download</a></p>""") + "</main>");
        Publish(2026, "03", codes);
        Publish(2026, "04", codes);
        Publish(2027, "03", "R0070");
        Publish(2027, "04", codes);
        await AcceptTermsAsync();
        await _bench.CheckAsync();

        async Task<(string, string)> RowsAsync(string locality) => await _bench.QueryAsync<(string, string)>(
            "SELECT v.detail, v.severity FROM release.validation_result v JOIN release.release r ON r.id = v.release_id WHERE r.name = @name AND v.check_name = 'rate_contractor: rows'",
            new { name = $"First Coast contractor-priced fees 2027, Florida locality {locality}" });
        Assert.Equal(("0 rows added and 0 removed, of 4.", "info"), await RowsAsync("04"));
        Assert.Equal(("0 rows added and 3 removed, of 4.", "critical"), await RowsAsync("03"));

        await using var connection = await _bench.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        var changes = (await BreakingB.Ingestion.Storage.ReleaseChanges.ReadAsync(
            connection, await _bench.QueryAsync<Guid>("SELECT id FROM release.release WHERE name LIKE '%2027%03'"), levelOne: false))!;
        Assert.Equal(("First Coast contractor-priced fees 2026, Florida", true, false), (changes.ComparedWith, changes.AsPart, changes.WithOwnEarlierCopy));
        Assert.Equal((3, 4), (changes.Removed!.Count, changes.Removed.Of));
        Assert.Equal(["G0480, contractor 09102, locality 03", "G0481, contractor 09102, locality 03", "G0482, contractor 09102, locality 03"], changes.Removed.Items);
    }

    // A year's localities are parts of one release: each locality's revision is compared with its own earlier revision,
    // not with the whole, and the localities listed after it do not replace it.
    [Fact]
    [Trait("Req", "CPT-12")]
    [Trait("Req", "ING-05")]
    public async Task Accepting_the_terms_loads_the_level_one_rows_of_every_locality()
    {
        _bench.Cms.Page(ContractorSourceTests.Page,
            """<main><p>Loc 04 <a href="/data/fees/2026/mpfsdb-fl04-c-2026.zip">Download</a></p><p>Loc 03 <a href="/data/fees/2026/mpfsdb-fl03-c-2026.zip">Download</a></p></main>""");
        _bench.Cms.File("https://medicare.fcso.com/data/fees/2026/mpfsdb-fl03-c-2026.zip", Files.Zip(
            ("mpfsdb-fl03-c-2026.txt", ContractorSourceTests.Text(
                ContractorSourceTests.Row("", "G0480", "", "12.00"),
                ContractorSourceTests.Row("C", "R0070", "TC", "2300"),
                ContractorSourceTests.Row("", Files.LevelOneShape, "", "1.10"))),
            ("padding", new byte[100_000])));
        await AcceptTermsAsync();
        await _bench.CheckAsync();
        Assert.Equal(5, await _bench.QueryAsync<long>(InUse));
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (repeat('1', 64), 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin');
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'licenses');
            """);

        await _bench.Ingestor.CheckLicensedAsync(TestContext.Current.CancellationToken);
        Assert.Equal(
            ["First Coast contractor-priced fees 2026, Florida locality 03 2 published", $"{Name} 2 published"],
            await _bench.ListAsync<string>("SELECT concat_ws(' ', name, revision, status) FROM release.release WHERE revision = 2 ORDER BY name"));
        Assert.Equal(7, await _bench.QueryAsync<long>(InUse));
    }

    [Fact]
    [Trait("Req", "CPT-12")]
    public async Task A_file_read_again_from_the_archive_keeps_its_level_one_rows_while_the_terms_page_is_down()
    {
        await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('contractor-fees-first-coast', 'use', @terms, 'x', 'admin');
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (repeat('1', 64), 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin');
            """,
            new { terms = TermsSha256 });
        await _bench.CheckAsync();
        Assert.Equal("held approval", await _bench.StatusAsync(Name));

        // Approved while the terms page is down: the release loads from the archive under the terms last read there.
        _bench.Cms.Fail(ContractorSourceTests.Terms, System.Net.HttpStatusCode.ServiceUnavailable);
        var sent = _bench.Cms.FilesSent;
        await _bench.ApproveAsync(Name);
        Assert.Equal("published", await _bench.StatusAsync(Name));
        Assert.Equal(sent, _bench.Cms.FilesSent);
        Assert.Equal(4, await _bench.QueryAsync<long>(InUse));
    }
}
