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

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "CPT-09")]
    public async Task A_locality_loads_for_its_year_without_level_one_rows_and_names_each_column()
    {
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
    public async Task Accepting_the_terms_with_the_AMA_license_loads_the_level_one_rows_at_once_and_withdrawing_them_removes_them()
    {
        var cancel = TestContext.Current.CancellationToken;
        await _bench.CheckAsync();
        Assert.Equal(3, await _bench.QueryAsync<long>("SELECT count(*) FROM ref.rate_contractor"));

        // The terms page is the license, recorded as the contractor's when the files were checked.
        var terms = await _bench.QueryAsync<string>("SELECT sha256 FROM release.license_text WHERE license = 'contractor-fees-first-coast'");

        // The terms alone do not let the rows in, even with CPT content set to download: they need a held AMA license too.
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('contractor-fees-first-coast', 'use', @terms, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin');
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'licenses');
            """,
            new { terms });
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

        // Withdrawn: the rows and the original go; the Level II rows stay, and pricing takes the Level I rows as filtered.
        await _bench.ExecuteAsync(
            """
            UPDATE ops.license_acceptance SET withdrawn_at = now() WHERE license = 'contractor-fees-first-coast';
            INSERT INTO ops.cpt_removal (requested_by, scope, dataset) VALUES ('admin', 'contractor', 'contractor-fees-first-coast');
            """);
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(cancel));
        Assert.Equal(3, await _bench.QueryAsync<long>(InUse));
        Assert.Equal(0, await _bench.QueryAsync<long>("SELECT count(*) FROM ref.rate_contractor WHERE code ~ '^[0-9]'"));
        Assert.DoesNotContain(_bench.Archived, f => f.EndsWith(original, StringComparison.Ordinal));
        Assert.False(await _bench.QueryAsync<bool>(Published, new { Name }));
        Assert.Equal("Deleted 1 Level I rows and 1 archived originals.", await _bench.QueryAsync<string>(
            "SELECT o.detail FROM release.cpt_removal_outcome o JOIN ops.cpt_removal r ON r.id = o.removal_id WHERE r.scope = 'contractor'"));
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
        await _bench.CheckAsync();
        Assert.Equal(5, await _bench.QueryAsync<long>(InUse));
        var terms = await _bench.QueryAsync<string>("SELECT sha256 FROM release.license_text WHERE license = 'contractor-fees-first-coast'");
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('contractor-fees-first-coast', 'use', @terms, 'x', 'admin');
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (repeat('1', 64), 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin');
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'licenses');
            """,
            new { terms });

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
            new { terms = PageText.Sha256(PageText.Main(ContractorSourceTests.TermsText, "article")!) });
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
