using System.Net;
using BreakingB.Admin;
using BreakingB.Ingestion.Sources;
using BreakingB.Ingestion.Storage;
using Dapper;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>Releases from the publisher's page to the prices in use. Today is December 2026.</summary>
public sealed class PipelineTests : IAsyncLifetime
{
    private const string Cy2026 = "CY 2026 File (ZIP)";
    private const string Cy2027 = "CY 2027 File (ZIP)";

    private Bench _bench = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private FakeCms Cms => _bench.Cms;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("ambulance");
        Cms.File("/files/zip/cy-2026-file.zip", Ambulance());
        Cms.File("/files/zip/cy-2027-file.zip", Ambulance("$1,250.00"));
        List();
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "ING-08")]
    [Trait("Req", "ING-22")]
    public async Task Fresh_install_loads_this_year_and_the_next_and_prices_each_date_with_its_own()
    {
        Cms.File("/files/zip/cy-2025-file.zip", Ambulance("$1,240.00"));
        Cms.Links(FakeCms.AmbulancePage, (Cy2027, "/files/zip/cy-2027-file.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"), ("CY 2025 File (ZIP)", "/files/zip/cy-2025-file.zip"));
        await _bench.CheckAsync();

        Assert.Equal([Cy2026, Cy2027], await _bench.InUseAsync());
        Assert.Equal("discovered", await _bench.StatusAsync("CY 2025 File (ZIP)"));
        Assert.Equal(1234.50m, await UrbanAsync("2026-12-31"));
        Assert.Equal(1250.00m, await UrbanAsync("2027-01-01"));

        // Last year's too, as an instance does unless an Admin chose otherwise; no new check of the pages is due for it.
        await _bench.SetAsync(new IngestionSettings());
        await _bench.Ingestor.CheckAsync(TestContext.Current.CancellationToken);
        Assert.Contains("CY 2025 File (ZIP)", await _bench.InUseAsync());
    }

    [Fact]
    [Trait("Req", "ING-14")]
    public async Task A_full_disk_is_named_and_the_next_check_loads_what_it_kept_out()
    {
        using (_bench.FillDisk())
        {
            await Assert.ThrowsAnyAsync<Exception>(_bench.CheckAsync);
        }

        Assert.Empty(await _bench.InUseAsync());
        const string Why = "Its file could not be saved: the disk is full, or Breaking B may not write to it. Make room or fix the folder's permissions. Breaking B tries again at the next check.";
        // Each names its price list, as another's release may have the same name.
        Assert.Equal(
            [$"Ambulance fee schedule, {Cy2026}, is held: {Why}", $"Ambulance fee schedule, {Cy2027}, is held: {Why}"],
            (await _bench.NoticesAsync()).Order(StringComparer.Ordinal));

        await _bench.CheckAsync();
        Assert.Equal([Cy2026, Cy2027], await _bench.InUseAsync());
        Assert.Empty(await _bench.NoticesAsync());
    }

    [Fact]
    [Trait("Req", "ING-08")]
    [Trait("Req", "ING-22")]
    public async Task Last_year_loads_after_every_dataset_has_this_years()
    {
        await using var bench = await Bench.CreateAsync("ambulance", "anesthesia");
        await bench.SetAsync(new IngestionSettings());
        bench.Cms.File("/files/zip/cy-2025-file.zip", Ambulance("$1,240.00"));
        bench.Cms.Links(FakeCms.AmbulancePage, ("CY 2025 File (ZIP)", "/files/zip/cy-2025-file.zip"), (Cy2027, "/files/zip/cy-2027-file.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"));

        // When the second dataset is looked at, the first has this year's files and not yet last year's.
        List<string> during = [];
        bench.Time.Advance(TimeSpan.FromDays(1));
        await bench.Ingestor.CheckAsync(TestContext.Current.CancellationToken, answer: async () =>
        {
            await using var connection = await bench.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
            var progress = await BreakingB.Admin.LoadProgress.ReadAsync(connection, bench.Time.GetUtcNow());
            during.Add($"{progress.Done}/{progress.Total} {await bench.StatusAsync("CY 2025 File (ZIP)")} {string.Join(",", progress.EarlierYears)}");
        });
        await using var after = await bench.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2027, (await BreakingB.Admin.LoadProgress.ReadAsync(after, bench.Time.GetUtcNow())).NextYear);
        // The next year is named only once its files are there: right after New Year there are none for the one after.
        Assert.Null((await BreakingB.Admin.LoadProgress.ReadAsync(after, new DateTimeOffset(2027, 1, 5, 0, 0, 0, TimeSpan.Zero))).NextYear);
        Assert.Equal(["1/1 discovered 2025", "2/2 discovered 2025", "2/2 published "], during.Distinct().Where(d => d[0] != '0'));
    }

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "ING-02")]
    public async Task Every_price_leads_back_to_its_file_row_and_field()
    {
        await _bench.CheckAsync();
        var (member, row, field, position, url, landing, sha) = await _bench.QueryAsync<(string, int, string, int, string, string, string)>(
            """
            SELECT p.source_member, p.source_row, f.published_name, f.position, a.download_url, a.landing_url, a.sha256
            FROM ref.rate_ambulance p JOIN release.artifact a ON a.id = p.artifact_id
            JOIN release.source_field f ON f.artifact_id = a.id AND f.table_name = 'rate_ambulance' AND f.field = 'urban'
            JOIN release.release r ON r.id = p.release_id WHERE r.name = @Cy2027 AND p.code = 'A0429'
            """,
            new { Cy2027 });
        Assert.Equal((Files.AmbulanceMember, 3, "URBAN BASE RATE / URBAN MILEAGE", 7), (member, row, field, position));
        Assert.Equal("https://www.cms.gov/files/zip/cy-2027-file.zip", url);
        Assert.Equal(FakeCms.AmbulancePage, landing);
        Assert.Contains(_bench.Archived, f => f.EndsWith(sha, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "ING-06")]
    [Trait("Req", "ING-09")]
    public async Task Checking_again_changes_nothing_and_downloads_nothing()
    {
        await _bench.CheckAsync();
        var before = await _bench.ListAsync<string>("SELECT to_status FROM release.release_event ORDER BY id");
        await _bench.CheckAsync();
        await _bench.Ingestor.ReprocessAsync(await IdAsync(Cy2027), Cancel);

        Assert.Equal(before, await _bench.ListAsync<string>("SELECT to_status FROM release.release_event ORDER BY id"));
        Assert.Equal(2, Cms.FilesSent);
        Assert.Equal(["discovered", "downloaded", "parsed", "validated", "staged", "published"], before.Distinct());
    }

    [Fact]
    [Trait("Req", "ING-07")]
    public async Task Checks_wait_until_they_are_due()
    {
        await _bench.CheckAsync();
        var requests = Cms.Requests.Count;
        _bench.Time.Advance(TimeSpan.FromHours(23));
        await _bench.Ingestor.CheckAsync(Cancel);
        Assert.Equal(requests, Cms.Requests.Count);
    }

    [Fact]
    [Trait("Req", "ING-07")]
    [Trait("Req", "ING-20")]
    public async Task A_check_made_with_another_version_of_the_definition_is_due_at_once()
    {
        await _bench.CheckAsync();
        await _bench.ExecuteAsync("INSERT INTO release.notice (kind, dataset_id, message) VALUES ('landing_page', 'ambulance', 'Synthetic: an earlier version could not read this page.')");
        await _bench.ExecuteAsync("UPDATE release.dataset SET checked_definition = checked_definition - 1 WHERE id = 'ambulance'");
        _bench.Time.Advance(TimeSpan.FromMinutes(1));
        await _bench.Ingestor.CheckAsync(Cancel);
        Assert.Empty(await _bench.NoticesAsync());

        // Once only.
        var requests = Cms.Requests.Count;
        _bench.Time.Advance(TimeSpan.FromMinutes(1));
        await _bench.Ingestor.CheckAsync(Cancel);
        Assert.Equal(requests, Cms.Requests.Count);
    }

    [Fact]
    [Trait("Req", "ING-07")]
    public async Task Without_automatic_downloads_releases_are_only_listed()
    {
        await _bench.SetAsync(new IngestionSettings { AutoDownload = false });
        await _bench.CheckAsync();
        Assert.Equal("discovered", await _bench.StatusAsync(Cy2027));
        Assert.Equal(0, Cms.FilesSent);
        Assert.Equal("Done.", await _bench.CommandAsync("load", Cy2027));
        Assert.Equal([Cy2027], await _bench.InUseAsync());
    }

    [Fact]
    [Trait("Req", "ING-19")]
    [Trait("Req", "ING-22")]
    public async Task File_replaced_at_the_same_address_becomes_a_new_release_beside_the_old()
    {
        await _bench.CheckAsync();
        Cms.File("/files/zip/cy-2027-file.zip", Ambulance("$1,260.00"));
        await _bench.CheckAsync();

        Assert.Equal([Cy2026, $"{Cy2027} #2"], await _bench.InUseAsync());
        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Equal(1260.00m, await UrbanAsync("2027-01-01"));
        Assert.Equal(1, await _bench.QueryAsync<int>(
            "SELECT count(*) FROM release.bundle b WHERE EXISTS (SELECT FROM release.bundle_release JOIN release.release r ON r.id = release_id WHERE bundle_id = b.id AND r.name = @Cy2027 AND r.revision = 1)",
            new { Cy2027 }));
    }

    [Fact]
    [Trait("Req", "ING-11")]
    [Trait("Req", "ING-21")]
    public async Task File_moved_after_the_page_was_read_is_found_again()
    {
        Cms.Fail("https://www.cms.gov/files/zip/cy-2027-file.zip", HttpStatusCode.NotFound);
        Cms.Before("https://www.cms.gov/files/zip/cy-2027-file.zip", () =>
        {
            Cms.File("/files/zip/moved.zip", Ambulance("$1,250.00"));
            Cms.Links(FakeCms.AmbulancePage, (Cy2027, "/files/zip/moved.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"));
        });
        await _bench.CheckAsync();
        Assert.Equal([Cy2026, Cy2027], await _bench.InUseAsync());
    }

    [Fact]
    [Trait("Req", "ING-11")]
    public async Task Renamed_file_is_the_same_release()
    {
        await _bench.CheckAsync();
        Cms.File("/files/zip/renamed.zip", Ambulance("$1,250.00"));
        Cms.Links(FakeCms.AmbulancePage, (Cy2027, "/files/zip/renamed.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"));
        await _bench.CheckAsync();
        Assert.Equal(2, await _bench.QueryAsync<int>("SELECT count(*) FROM release.release"));
        Assert.EndsWith("renamed.zip", await _bench.QueryAsync<string>("SELECT file_url FROM release.release WHERE name = @Cy2027", new { Cy2027 }), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-02")]
    public async Task Same_file_under_a_new_name_is_a_duplicate()
    {
        await _bench.CheckAsync();
        Cms.Links(FakeCms.AmbulancePage, ("CY 2027 File - Updated 12/09/2026 (ZIP)", "/files/zip/cy-2027-file.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"));
        await _bench.CheckAsync();
        await _bench.CheckAsync();
        Assert.Equal("rejected", await _bench.StatusAsync("CY 2027 File - Updated 12/09/2026 (ZIP)"));
        Assert.Equal([Cy2026, Cy2027], await _bench.InUseAsync());
        Assert.Empty(await _bench.NoticesAsync());
    }

    [Fact]
    [Trait("Req", "ING-02")]
    public async Task Duplicate_is_still_one_after_a_run_that_stopped_before_saying_so()
    {
        Cms.File("/files/zip/cy-2027-file.zip", Ambulance());
        await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
        await _bench.ExecuteAsync("ALTER TABLE release.release ADD CONSTRAINT broken CHECK (duplicate_of IS NULL)");
        await Assert.ThrowsAsync<AggregateException>(_bench.CheckAsync);
        Assert.Equal("held error", await _bench.StatusAsync(Cy2027));

        // The original is read again in the meantime; it is not the duplicate.
        await _bench.ExecuteAsync("ALTER TABLE release.release DROP CONSTRAINT broken");
        await _bench.SetAsync(new IngestionSettings { YearsBack = 0 });
        Assert.Equal("Done.", await _bench.ApproveAsync(Cy2026));
        await _bench.CheckAsync();
        Assert.Equal("rejected", await _bench.StatusAsync(Cy2027));
        Assert.Equal([Cy2026], await _bench.InUseAsync());
    }

    [Theory]
    [Trait("Req", "ING-23")]
    [InlineData("/files/zip/cy-2025-file.zip")]
    [InlineData(FakeCms.Terms)]
    public async Task Load_on_request_that_failed_is_tried_again(string address)
    {
        const string Cy2025 = "CY 2025 File (ZIP)";
        Cms.Links(FakeCms.AmbulancePage, (Cy2026, "/files/zip/cy-2026-file.zip"), (Cy2025, "/files/zip/cy-2025-file.zip"));
        await _bench.CheckAsync();
        Cms.Fail(address.StartsWith('/') ? "https://www.cms.gov" + address : address, HttpStatusCode.Forbidden);
        await _bench.CommandAsync("load", Cy2025);
        Assert.StartsWith("held", await _bench.StatusAsync(Cy2025), StringComparison.Ordinal);

        Cms.Page(FakeCms.Terms, "<p>It is a public domain web site.</p>");
        Cms.File("/files/zip/cy-2025-file.zip", Ambulance("$1,240.00"));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Cy2025));
    }

    [Fact]
    [Trait("Req", "ING-21")]
    public async Task A_file_an_Admin_supplies_gets_the_checks_validation_and_provenance_of_a_download()
    {
        const string Cy2025 = "CY 2025 File (ZIP)";
        Cms.Links(FakeCms.AmbulancePage, (Cy2026, "/files/zip/cy-2026-file.zip"), (Cy2025, "/files/zip/cy-2025-file.zip"));
        await _bench.CheckAsync();
        Cms.Fail("https://www.cms.gov/files/zip/cy-2025-file.zip", HttpStatusCode.Forbidden);
        await _bench.CommandAsync("load", Cy2025);
        Assert.Equal("held file", await _bench.StatusAsync(Cy2025));

        // A web page is turned away as it would be from CMS, and the release waits for another file.
        Assert.Equal(
            "The file was not used: a web page was returned instead of the file.",
            await _bench.ImportAsync(Cy2025, [.. "<!DOCTYPE html><p>Sign in to continue</p>"u8, .. new byte[20000]]));
        Assert.Equal("held file", await _bench.StatusAsync(Cy2025));

        // The terms are read again, as for a download: changed terms hold it, and it takes no file until they are verified.
        Cms.Page(FakeCms.Terms, "<p>Use of these files needs an agreement.</p>");
        Assert.StartsWith("It needs an Admin: The publisher's terms of use,", await _bench.ImportAsync(Cy2025, Ambulance("$1,240.00")), StringComparison.Ordinal);
        Assert.Equal("held terms", await _bench.StatusAsync(Cy2025));
        await Assert.ThrowsAsync<AdminException>(() => _bench.ImportAsync(Cy2025, Ambulance("$1,240.00")));
        Cms.Page(FakeCms.Terms, "<p>CMS.gov is a site of HHS. &nbsp;It is a public domain web site.</p>");
        await _bench.CommandAsync("load", Cy2025);
        Assert.Equal("held file", await _bench.StatusAsync(Cy2025));

        Assert.Equal("Done.", await _bench.ImportAsync(Cy2025, Ambulance("$1,240.00"), "cy-2025-file.zip"));
        Assert.Equal("published", await _bench.StatusAsync(Cy2025));
        var artifacts = await _bench.ListAsync<(string, string, string?, Guid, string)>(
            """
            SELECT r.name, a.supplied_by, a.download_url, a.terms_id, a.sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id
            ORDER BY r.name
            """);
        var (imported, downloaded) = (artifacts.Single(a => a.Item1 == Cy2025), artifacts.Single(a => a.Item1 == Cy2026));
        Assert.Equal(("import", null), (imported.Item2, imported.Item3));
        Assert.Equal(downloaded.Item4, imported.Item4);
        Assert.Contains(_bench.Archived, f => f.EndsWith(imported.Item5, StringComparison.Ordinal));
        var checks = await _bench.ListAsync<(string, string, bool)>(
            "SELECT r.name, v.check_name, v.passed FROM release.validation_result v JOIN release.release r ON r.id = v.release_id ORDER BY v.check_name");
        // Compared with the release in use, as a downloaded one would be.
        Assert.Contains((Cy2025, "rate_ambulance: amounts", true), checks);
        Assert.All(checks.Where(c => c.Item1 == Cy2025), c => Assert.True(c.Item3));
        Assert.Contains(1240.00m, await _bench.PricesAsync("rate_ambulance", "urban", "A0428", "2025-06-01"));
        Assert.Equal(0, await _bench.QueryAsync<long>("SELECT count(*) FROM ops.release_import"));
    }

    [Fact]
    [Trait("Req", "ING-20")]
    public async Task Release_already_retrieved_waits_until_its_terms_are_verified_again()
    {
        Cms.Links(FakeCms.AmbulancePage, (Cy2026, "/files/zip/cy-2026-file.zip"));
        await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
        await _bench.CheckAsync();
        await _bench.EditAsync("ambulance", "mayUse: true", "mayUse: false");
        await _bench.CommandAsync("retry", Cy2026);
        await _bench.CheckAsync();
        Assert.Equal("held terms", await _bench.StatusAsync(Cy2026));
        Assert.Single(await _bench.NoticesAsync());

        await _bench.EditAsync("ambulance", "mayUse: true", "mayUse: true", version: 4);
        await _bench.CheckAsync();
        Assert.Equal("held approval", await _bench.StatusAsync(Cy2026));
    }

    // Before ADR 0060 a check of how much a release changes held it. One held then is checked again as now: it only reports.
    [Theory]
    [InlineData("rate_ambulance: rows", "published")]
    [InlineData("dates", "held validation")]
    [Trait("Req", "ING-13")]
    public async Task A_release_an_earlier_version_held_for_how_much_it_changes_is_checked_again(string failed, string then)
    {
        Cms.Links(FakeCms.AmbulancePage, (Cy2026, "/files/zip/cy-2026-file.zip"));
        await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
        await _bench.CheckAsync();
        await _bench.ExecuteAsync(
            """
            UPDATE release.release SET held_reason = 'validation', held_stage = 'validated', held_detail = 'x' WHERE name = @Cy2026;
            INSERT INTO release.validation_result (release_id, check_name, passed, detail)
              SELECT id, @failed, false, '22 rows added and 22 removed, of 205.' FROM release.release WHERE name = @Cy2026;
            """,
            new { Cy2026, failed });
        await _bench.SetAsync(new IngestionSettings { YearsBack = 0 });
        await _bench.CheckAsync();
        Assert.Equal(then, await _bench.StatusAsync(Cy2026));
    }

    [Fact]
    [Trait("Req", "ING-22")]
    public async Task Wrong_file_linked_by_mistake_is_replaced_when_the_publisher_corrects_it()
    {
        Cms.File("/files/zip/cy-2027-file.zip", Ambulance());
        await _bench.CheckAsync();
        Assert.Equal("rejected", await _bench.StatusAsync(Cy2027));
        Cms.File("/files/zip/cy-2027-file.zip", Ambulance("$1,250.00"));
        await _bench.CheckAsync();
        Assert.Equal([Cy2026, $"{Cy2027} #2"], await _bench.InUseAsync());
    }

    [Theory]
    [Trait("Req", "ING-14")]
    [Trait("Req", "ING-21")]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.OK)]
    public async Task Broken_landing_page_alerts_admins_while_the_last_release_serves(HttpStatusCode status)
    {
        await _bench.CheckAsync();
        if (status == HttpStatusCode.OK)
        {
            Cms.Page(FakeCms.AmbulancePage, "<p>We have moved.</p>");
        }
        else
        {
            Cms.Fail(FakeCms.AmbulancePage, status);
        }

        await _bench.CheckAsync();
        await _bench.CheckAsync();
        Assert.Contains("cannot be checked", Assert.Single(await _bench.NoticesAsync()), StringComparison.Ordinal);
        Assert.Equal([Cy2026, Cy2027], await _bench.InUseAsync());

        List();
        await _bench.CheckAsync();
        Assert.Empty(await _bench.NoticesAsync());
    }

    [Fact]
    [Trait("Req", "ING-21")]
    public async Task Unfamiliar_license_link_is_held_never_guessed()
    {
        Cms.Links(FakeCms.AmbulancePage, (Cy2027, "/license/new?target=/files/zip/cy-2027-file.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"));
        await _bench.CheckAsync();
        Assert.Equal("held link", await _bench.StatusAsync(Cy2027));
        Assert.Contains("unknown form", Assert.Single(await _bench.NoticesAsync()), StringComparison.Ordinal);
        Assert.Equal(1, Cms.FilesSent);
    }

    [Fact]
    [Trait("Req", "ING-02")]
    public async Task A_file_on_another_official_site_is_held_never_fetched()
    {
        Cms.Links(FakeCms.AmbulancePage, (Cy2027, "https://medicare.fcso.com/files/zip/cy-2027-file.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"));
        await _bench.CheckAsync();
        Assert.Equal("held link", await _bench.StatusAsync(Cy2027));
        Assert.Contains("not on the site", Assert.Single(await _bench.NoticesAsync()), StringComparison.Ordinal);
        Assert.Equal(1, Cms.FilesSent);
    }

    [Fact]
    [Trait("Req", "ING-21")]
    public async Task Page_instead_of_the_file_is_never_parsed_and_the_next_check_tries_again()
    {
        Cms.Page("https://www.cms.gov/files/zip/cy-2027-file.zip", "Please accept our terms.");
        await _bench.CheckAsync();
        Assert.Equal("held file", await _bench.StatusAsync(Cy2027));
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM release.artifact a JOIN release.release r ON r.id = release_id WHERE r.name = @Cy2027", new { Cy2027 }));
        Assert.Equal([Cy2026], await _bench.InUseAsync());

        Cms.File("/files/zip/cy-2027-file.zip", Ambulance("$1,250.00"));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Empty(await _bench.NoticesAsync());
    }

    [Fact]
    [Trait("Req", "ING-20")]
    public async Task Changed_terms_stop_the_download()
    {
        Cms.Page(FakeCms.Terms, "All rights reserved.");
        await _bench.CheckAsync();
        Assert.Equal("held terms", await _bench.StatusAsync(Cy2027));
        Assert.Equal(0, Cms.FilesSent);
    }

    [Fact]
    [Trait("Req", "ING-12")]
    [Trait("Req", "ING-13")]
    [Trait("Req", "ING-18")]
    public async Task Reordered_and_known_renamed_columns_publish_and_are_recorded()
    {
        var header = "HCPCS," + Files.AmbulanceHeader.Replace("HCPCS,", string.Empty, StringComparison.Ordinal).TrimEnd('*');
        Cms.File("/files/zip/cy-2027-file.zip", Files.Release(Files.AmbulanceMember, $"{header}\nA0428,CONTR,01,1.00,1.000,$1210.29,$1234.50,$1246.60,n/a,n/a\nA0429,CONTR,01,1.00,1.000,$1210.29,$1234.50,$1246.60,n/a,n/a\n"));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Equal(("alias", "rural_miles_1_to_17 as \"RURAL GROUND MILES 1-17\""), await _bench.QueryAsync<(string, string)>("SELECT source, detail FROM release.adaptation"));
    }

    [Fact]
    [Trait("Req", "ING-14")]
    [Trait("Req", "ING-17")]
    [Trait("Req", "ING-18")]
    public async Task Unknown_column_is_held_with_its_diff_until_an_admin_fixes_the_mapping()
    {
        Cms.File("/files/zip/cy-2027-file.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance().Replace("URBAN BASE RATE / URBAN MILEAGE", "CITY RATE", StringComparison.Ordinal)));
        await _bench.CheckAsync();
        Assert.Equal("held layout", await _bench.StatusAsync(Cy2027));
        Assert.Equal([Cy2026], await _bench.InUseAsync());
        Assert.Equal(("URBAN BASE RATE / URBAN MILEAGE", "CITY RATE", "$1,234.50"), await _bench.QueryAsync<(string, string, string)>(
            "SELECT diff->'missing'->>0, diff->'unexpected'->>0, diff->'samples'->'CITY RATE'->>0 FROM release.layout_diff"));
        Assert.Single(await _bench.NoticesAsync());

        // The same definition is not tried again and again.
        await _bench.CheckAsync();
        Assert.Equal(1, await _bench.QueryAsync<int>("SELECT count(*) FROM release.layout_diff"));

        var yaml = Repository.Source("ambulance").Replace("version: 2", "version: 4", StringComparison.Ordinal)
            .Replace("{ column: URBAN BASE RATE / URBAN MILEAGE, type: money }", "{ column: URBAN BASE RATE / URBAN MILEAGE, aliases: [City Rate], type: money }", StringComparison.Ordinal);
        await using (var connection = await _bench.Database.Source.OpenConnectionAsync(Cancel))
        {
            // As the api: it reads releases and writes requests and definitions.
            await connection.ExecuteAsync(
                """
                DO $$ BEGIN CREATE ROLE test_api IN ROLE app_reader, ops_reader, ops_writer;
                EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL; END $$;
                SET ROLE test_api
                """);
            var unchanged = await DefinitionStore.SaveEditAsync(connection, Repository.Source("ambulance").Replace("version: 2", "version: 3", StringComparison.Ordinal), "ann");
            var draft = await DefinitionStore.SaveEditAsync(connection, yaml, "ann");
            Assert.Equal("It needs an Admin", (await _bench.CommandAsync("retry", Cy2027))?.Split(':')[0]);

            // Each is tried on the held release before a decision, and nothing about the release changes.
            var tried = await _bench.TrialAsync(connection, unchanged, Cy2027);
            Assert.False(tried.Passed);
            Assert.Contains("columns missing", tried.Detail, StringComparison.Ordinal);
            var fixedOne = await _bench.TrialAsync(connection, draft, Cy2027);
            Assert.True(fixedOne.Passed);
            Assert.StartsWith("The layout matches and all", fixedOne.Detail, StringComparison.Ordinal);
            Assert.Equal("held layout", await _bench.StatusAsync(Cy2027));
            Assert.Equal([Cy2026], await _bench.InUseAsync());
            Assert.Equal(
                [("CY 2027 File (ZIP)", true), ("CY 2027 File (ZIP)", false)],
                (await DefinitionStore.WaitingAsync(connection)).Select(w => (w.TrialRelease, w.TrialPassed)).OrderBy(t => t.TrialPassed == false).Select(t => (t.TrialRelease!, t.TrialPassed!.Value)));

            await DefinitionStore.RejectAsync(connection, unchanged, "bob");
            await DefinitionStore.ApproveAsync(connection, draft, "bob");
            await connection.ExecuteAsync("RESET ROLE");
        }

        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Equal("bob", await _bench.QueryAsync<string>("SELECT approved_by FROM release.adaptation WHERE source = 'manual' AND release_id = @id", new { id = await IdAsync(Cy2027) }));
    }

    [Theory]
    [Trait("Req", "ING-17")]
    [InlineData("version: 2", "version: 2", "version must be above 2")]
    [InlineData("version: 2\n", "version: 3\nsurprise: 1\n", "not valid")]
    public async Task Bad_edit_is_refused(string from, string to, string message)
    {
        await using var connection = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        var yaml = Repository.Source("ambulance").Replace(from, to, StringComparison.Ordinal);
        Assert.Contains(message, (await Assert.ThrowsAsync<InvalidDataException>(() => DefinitionStore.SaveEditAsync(connection, yaml, "ann"))).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-17")]
    [Trait("Req", "CPT-09")]
    public async Task An_edit_cannot_turn_level_one_filtering_off()
    {
        await using var connection = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        var yaml = Repository.Source("hcpcs");
        var version = System.Text.RegularExpressions.Regex.Match(yaml, @"^version: (\d+)$", System.Text.RegularExpressions.RegexOptions.Multiline).Groups[1].Value;
        yaml = yaml.Replace($"version: {version}\n", $"version: {int.Parse(version, System.Globalization.CultureInfo.InvariantCulture) + 1}\n", StringComparison.Ordinal)
            .Replace("levelOne: unknown", "levelOne: absent", StringComparison.Ordinal);
        Assert.Contains("Level I", (await Assert.ThrowsAsync<InvalidDataException>(() => DefinitionStore.SaveEditAsync(connection, yaml, "ann"))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "ING-17")]
    [InlineData("value: \"09102\"", "value: \"00001\"")]
    [InlineData("fromMember: locality, type: text", "column: LOCALITY, start: 7, type: text")]
    [InlineData("limiting_charge: { column: LIMITING CHARGE, start: 6", "limiting_charge: { column: LIMITING CHARGE, start: 7")]
    public async Task An_edit_cannot_change_what_no_column_name_confirms(string from, string to)
    {
        // A constant, a part of the file name, or a position in a file without column names: a mapping pack's to set.
        await using var connection = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        var yaml = Repository.Source("contractor-fees-first-coast");
        Assert.Contains(from, yaml, StringComparison.Ordinal);
        yaml = yaml.Replace("version: 3\n", "version: 4\n", StringComparison.Ordinal).Replace(from, to, StringComparison.Ordinal);
        Assert.Contains("mapping pack", (await Assert.ThrowsAsync<InvalidDataException>(() => DefinitionStore.SaveEditAsync(connection, yaml, "ann"))).Message, StringComparison.Ordinal);
    }

    // A release that could go without a table prices use would replace a whole one and take the table's rows out of use.
    [Theory]
    [Trait("Req", "ING-17")]
    [Trait("Req", "ING-19")]
    [InlineData("optional: true", "only a table that a check reads, or whose rows are carried through the year, can have an optional file")]
    [InlineData("absentFrom: 2027-01-01", "An edit cannot leave rate_asc_ancillary without a file")]
    [InlineData(null, "An edit cannot leave rate_asc_ancillary without a file")]
    public async Task An_edit_cannot_let_a_release_go_without_a_table_that_prices_use(string? added, string message)
    {
        await using var connection = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        var yaml = Repository.Source("asc");
        var version = System.Text.RegularExpressions.Regex.Match(yaml, @"(?m)^version: (\d+)$").Groups[1].Value;
        yaml = yaml.Replace($"version: {version}\n", "version: 99\n", StringComparison.Ordinal);
        const string File = "  - table: rate_asc_ancillary\n";
        Assert.Contains(File, yaml, StringComparison.Ordinal);
        yaml = added is not null ? yaml.Replace(File, $"{File}    {added}\n", StringComparison.Ordinal)
            : System.Text.RegularExpressions.Regex.Replace(yaml, @"(?ms)^  - table: rate_asc_ancillary\n.*?(?=^  - table: |\z)", string.Empty);
        Assert.Contains(message, (await Assert.ThrowsAsync<InvalidDataException>(() => DefinitionStore.SaveEditAsync(connection, yaml, "ann"))).Message, StringComparison.Ordinal);
    }

    // It would let Level I rows in without the license page of the file (ADR 0073).
    [Fact]
    [Trait("Req", "CPT-09")]
    [Trait("Req", "ING-17")]
    public async Task An_edit_cannot_put_a_datasets_Level_I_rows_under_the_license_of_other_files()
    {
        await using var connection = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        var yaml = System.Text.RegularExpressions.Regex.Replace(Repository.Source("part-b-drugs"), @"(?m)^version: \d+$", "version: 99")
            .Replace("  levelOne: present\n", "  levelOne: present\n  amaLicense: true\n", StringComparison.Ordinal);
        Assert.Contains("amaLicense", yaml, StringComparison.Ordinal);
        Assert.Contains("amaLicense", (await Assert.ThrowsAsync<InvalidDataException>(() => DefinitionStore.SaveEditAsync(connection, yaml, "ann"))).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-17")]
    public async Task Edit_to_an_unofficial_page_is_refused()
    {
        await using var connection = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        var yaml = Repository.Source("ambulance").Replace("version: 2", "version: 3", StringComparison.Ordinal).Replace("- https://www.cms.gov", "- https://example.com", StringComparison.Ordinal);
        Assert.Contains("official", (await Assert.ThrowsAsync<InvalidDataException>(() => DefinitionStore.SaveEditAsync(connection, yaml, "ann"))).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-17")]
    public async Task A_moved_landing_page_is_read_from_its_new_address_after_an_admin_moves_it()
    {
        const string Moved = "https://www.cms.gov/medicare/payment/fee-schedules/ambulance/moved";
        await _bench.CheckAsync();
        Cms.Links(FakeCms.AmbulancePage);
        Cms.Links(Moved, ("CY 2028 File (ZIP)", "/files/zip/cy-2028-file.zip"), (Cy2027, "/files/zip/cy-2027-file.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"));
        await using var connection = await _bench.Database.Source.OpenConnectionAsync(Cancel);

        foreach (var page in new[] { "https://example.com/ambulance", "http://www.cms.gov/x", "https://medicare.fcso.com/ambulance" })
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => DefinitionStore.MoveLandingPagesAsync(connection, "ambulance", [page], "ann"));
        }

        var before = (await DefinitionStore.ActiveAsync(connection)).Single(a => a.Definition.Dataset == "ambulance").Definition;
        await DefinitionStore.MoveLandingPagesAsync(connection, "ambulance", [Moved], "ann");
        var after = (await DefinitionStore.ActiveAsync(connection)).Single(a => a.Definition.Dataset == "ambulance");

        Assert.Equal([Moved], after.Definition.LandingPages);
        Assert.Equal(before.Version + 1, after.Definition.Version);
        Assert.Equal(before.Files.Count, after.Definition.Files.Count);
        Assert.Equal("ann", after.ApprovedBy);
        await _bench.CheckAsync();

        // Only the new page lists it.
        Assert.NotNull(await _bench.StatusAsync("CY 2028 File (ZIP)"));
    }

    [Fact]
    [Trait("Req", "AI-15")]
    [Trait("Req", "ING-17")]
    public async Task A_located_landing_page_is_read_only_after_approval_and_its_files_published_only_after_validation()
    {
        const string Located = "https://www.cms.gov/medicare/payment/fee-schedules/ambulance/located";
        const string Cy2028 = "CY 2028 File (ZIP)";
        await _bench.CheckAsync();
        Cms.Links(FakeCms.AmbulancePage);
        Cms.Links(Located, (Cy2028, "/files/zip/cy-2028-file.zip"), (Cy2027, "/files/zip/cy-2027-file.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"));
        Cms.File("/files/zip/cy-2028-file.zip", Ambulance("not a number"));
        await _bench.CheckAsync();
        await using var connection = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        Assert.NotNull(await DefinitionStore.PageProblemAsync(connection, "ambulance"));

        // A proposal changes nothing until an Admin approves it.
        var proposal = await DefinitionStore.ProposeLandingPagesAsync(connection, "ambulance", [Located], "source-search");
        await _bench.CheckAsync();
        Assert.Null(await _bench.StatusAsync(Cy2028));

        await DefinitionStore.ApproveAsync(connection, proposal, "ann");
        await _bench.CheckAsync();
        Assert.Null(await DefinitionStore.PageProblemAsync(connection, "ambulance"));
        Assert.Equal("held file", await _bench.StatusAsync(Cy2028));
        Assert.DoesNotContain(Cy2028, await _bench.InUseAsync());
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [Trait("Req", "ING-14")]
    [InlineData("not a number")]
    [InlineData("")]
    public async Task Malformed_value_is_held(string urban)
    {
        Cms.File("/files/zip/cy-2027-file.zip", Ambulance(urban));
        await _bench.CheckAsync();
        Assert.Equal("held file", await _bench.StatusAsync(Cy2027));
        Assert.Equal([Cy2026], await _bench.InUseAsync());
    }

    [Fact]
    [Trait("Req", "ING-14")]
    public async Task Corrupted_archive_is_held_until_the_publisher_replaces_it()
    {
        var whole = Ambulance("$1,250.00");
        Cms.File("/files/zip/cy-2027-file.zip", whole[..^200]);
        await _bench.CheckAsync();
        Assert.Equal("held file", await _bench.StatusAsync(Cy2027));

        Cms.File("/files/zip/cy-2027-file.zip", whole);
        await _bench.CheckAsync();
        Assert.Equal("rejected", await _bench.StatusAsync(Cy2027));
        Assert.Equal([Cy2026, $"{Cy2027} #2"], await _bench.InUseAsync());
    }

    [Fact]
    [Trait("Req", "DB-02")]
    public async Task Two_rates_for_one_key_are_held()
    {
        Cms.File("/files/zip/cy-2027-file.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance(Files.AmbulanceRow("A0428"), Files.AmbulanceRow("A0429"), Files.AmbulanceRow("A0429"))));
        await _bench.CheckAsync();
        Assert.Contains("same key", Assert.Single(await _bench.NoticesAsync()), StringComparison.Ordinal);
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM pg_tables WHERE schemaname = 'staging'"));
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [Trait("Req", "ING-13")]
    [InlineData("$2,470.00", "extreme amounts", "critical")]
    [InlineData("$600.00", "extreme amounts", "critical")]
    [InlineData("$1,600.00", "amounts", "warning")]
    public async Task Implausible_amount_is_published_and_reported(string urban, string check, string severity)
    {
        Cms.File("/files/zip/cy-2027-file.zip", Ambulance(urban));
        await _bench.CheckAsync();
        Assert.Equal([Cy2026, Cy2027], await _bench.InUseAsync());
        Assert.Equal(severity, await _bench.QueryAsync<string>(
            """
            SELECT v.severity FROM release.validation_result v JOIN release.release r ON r.id = v.release_id
            WHERE r.name = @Cy2027 AND v.check_name = @name
            """,
            new { Cy2027, name = $"rate_ambulance: {check}" }));
        Assert.Equal(severity == "critical", (await _bench.NoticesAsync()).Any(n => n.StartsWith($"{Cy2027} is in use, and far more of it changed than usual. ", StringComparison.Ordinal)));
    }

    [Fact]
    [Trait("Req", "ING-13")]
    public async Task Held_release_can_be_rejected()
    {
        var row = Files.AmbulanceRow("A0429").Replace("\"$1,234.50\"", "\"$1,234.60\"", StringComparison.Ordinal);
        Cms.File("/files/zip/cy-2027-file.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance(Files.AmbulanceRow("A0428"), row)));
        await _bench.CheckAsync();
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));
        Assert.Equal("Done.", await _bench.CommandAsync("reject", Cy2027));
        await _bench.CheckAsync();
        Assert.Equal("rejected", await _bench.StatusAsync(Cy2027));
        Assert.Empty(await _bench.NoticesAsync());
        Assert.Equal("The release is rejected.", await _bench.CommandAsync("load", Cy2027));
    }

    [Fact]
    [Trait("Req", "ING-13")]
    public async Task Releases_out_of_line_with_the_one_in_use_are_published_with_findings()
    {
        Cms.File("/files/zip/cy-2028-file.zip", Ambulance("$2,600.00"));
        Cms.File("/files/zip/cy-2027-file.zip", Ambulance("$2,500.00"));
        List("CY 2028 File (ZIP)");
        await _bench.CheckAsync();
        Assert.Equal([Cy2026, Cy2027, "CY 2028 File (ZIP)"], await _bench.InUseAsync());
        Assert.Contains(await _bench.NoticesAsync(), n => n.StartsWith($"{Cy2027} is in use, and far more of it changed than usual. ", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public async Task Gap_in_the_dates_waits_for_an_admin()
    {
        Cms.Links(FakeCms.AmbulancePage, ("CY 2028 File (ZIP)", "/files/zip/cy-2027-file.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"));
        await _bench.CheckAsync();
        Assert.Equal("held validation", await _bench.StatusAsync("CY 2028 File (ZIP)"));
        Assert.Contains("Nothing covers 2027-01-01 up to 2028-01-01", Assert.Single(await _bench.NoticesAsync()), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-13")]
    public async Task Amount_that_appears_waits_for_an_admin()
    {
        var row = Files.AmbulanceRow("A0428");
        Cms.File("/files/zip/cy-2027-file.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance(row[..^"n/a".Length] + "$5.00", Files.AmbulanceRow("A0429"))));
        await _bench.CheckAsync();
        Assert.Contains("1 of", await HeldDetailAsync(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public async Task Amount_the_fee_schedule_formula_does_not_reproduce_waits_for_an_admin()
    {
        var row = Files.AmbulanceRow("A0429").Replace("\"$1,234.50\"", "\"$1,234.60\"", StringComparison.Ordinal);
        Cms.File("/files/zip/cy-2027-file.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance(Files.AmbulanceRow("A0428"), row)));
        await _bench.CheckAsync();
        Assert.Contains("rate_ambulance: formula: 1 of 4 amounts differ from the fee schedule formula, such as CONTR 01 A0429 urban: 1234.60, formula 1234.50", await HeldDetailAsync(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-13")]
    public async Task Release_with_nothing_in_common_is_published_and_tells_the_admins()
    {
        Cms.File("/files/zip/cy-2027-file.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance(Files.AmbulanceRow("A0430", "$99,999.00"), Files.AmbulanceRow("A0431", "$0.01"))));
        await _bench.CheckAsync();
        Assert.Equal([Cy2026, Cy2027], await _bench.InUseAsync());
        Assert.Contains("far more of it changed than usual", Assert.Single(await _bench.NoticesAsync()), StringComparison.Ordinal);
        Assert.Contains("2 rows added and 2 removed, of 2.", await _bench.ListAsync<string>("SELECT detail FROM release.validation_result WHERE severity = 'critical'"));
    }

    [Fact]
    [Trait("Req", "ING-07")]
    public async Task One_dataset_can_wait_for_approval()
    {
        await _bench.SetAsync(new IngestionSettings { Datasets = new Dictionary<string, DatasetSettings> { ["ambulance"] = new() { AutoPublish = false } } });
        await _bench.CheckAsync();
        Assert.Equal("held approval", await _bench.StatusAsync(Cy2027));
    }

    [Fact]
    [Trait("Req", "ING-22")]
    public async Task Correction_to_a_year_outside_the_window_is_found_once_loaded()
    {
        const string Cy2025 = "CY 2025 File (ZIP)";
        Cms.File("/files/zip/cy-2025-file.zip", Ambulance("$1,200.00"));
        Cms.Links(FakeCms.AmbulancePage, (Cy2026, "/files/zip/cy-2026-file.zip"), (Cy2025, "/files/zip/cy-2025-file.zip"));
        await _bench.CheckAsync();
        await _bench.CommandAsync("load", Cy2025);
        Cms.File("/files/zip/cy-2025-file.zip", Ambulance("$1,210.00"));
        await _bench.CheckAsync();
        Assert.Equal(1210.00m, await UrbanAsync("2025-06-01"));

        // A run can stop between recording a correction and loading it.
        await _bench.ExecuteAsync(
            """
            INSERT INTO release.release (dataset_id, name, revision, year, month, stated_year, landing_url, link, file_url, needs_license, last_listed_at)
            SELECT dataset_id, name, 3, year, month, stated_year, landing_url, link, file_url, needs_license, last_listed_at FROM release.release WHERE year = 2025 AND revision = 2
            """);
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Cy2025, 3));
    }

    [Fact]
    [Trait("Req", "ING-15")]
    public async Task Renamed_member_is_held_until_a_definition_knows_it()
    {
        // Loaded on request, so outside the window of automatic loads.
        const string Cy2025 = "CY 2025 File (ZIP)";
        Cms.File("/files/zip/cy-2025-file.zip", Files.Release("renamed.csv", Files.Ambulance()));
        Cms.Links(FakeCms.AmbulancePage, (Cy2026, "/files/zip/cy-2026-file.zip"), (Cy2025, "/files/zip/cy-2025-file.zip"));
        await _bench.CheckAsync();
        await _bench.CommandAsync("load", Cy2025);
        Assert.Equal("held file", await _bench.StatusAsync(Cy2025));
        await _bench.EditAsync("ambulance", @"'.*AFS\d{4}_+PUF(_ext|_rev)?\.(csv|txt)'", @"'(renamed|.*_ext)\.csv'");
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Cy2025));
    }

    [Fact]
    [Trait("Req", "ING-07")]
    public async Task Publication_can_always_wait_for_approval()
    {
        await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
        await _bench.CheckAsync();
        Assert.Equal("held approval", await _bench.StatusAsync(Cy2027));
        Assert.Empty(await _bench.InUseAsync());
        Assert.Equal("Done.", await _bench.ApproveAsync(Cy2027));
        Assert.Equal([Cy2027], await _bench.InUseAsync());
    }

    [Fact]
    [Trait("Req", "DB-04")]
    [Trait("Req", "ING-06")]
    public async Task Rollback_returns_to_the_release_before()
    {
        await _bench.CheckAsync();
        Cms.File("/files/zip/cy-2027-file.zip", Ambulance("$1,260.00"));
        await _bench.CheckAsync();
        Assert.Equal("Done.", await _bench.CommandAsync("roll_back", Cy2027, revision: 2));
        Assert.Equal([Cy2026, Cy2027], await _bench.InUseAsync());
        await _bench.CheckAsync();
        Assert.Equal([Cy2026, Cy2027], await _bench.InUseAsync());
    }

    [Fact]
    [Trait("Req", "DB-04")]
    [Trait("Req", "ING-06")]
    public async Task Failed_publication_leaves_nothing_behind_and_the_next_run_finishes_it()
    {
        await _bench.ExecuteAsync("ALTER TABLE release.bundle ADD CONSTRAINT broken CHECK (false) NOT VALID");
        await Assert.ThrowsAsync<AggregateException>(_bench.CheckAsync);
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM ref.rate_ambulance"));
        Assert.Equal("held error", await _bench.StatusAsync(Cy2026));

        await _bench.ExecuteAsync("ALTER TABLE release.bundle DROP CONSTRAINT broken");
        await _bench.CheckAsync();
        Assert.Equal([Cy2026, Cy2027], await _bench.InUseAsync());
        Assert.Equal(2, Cms.FilesSent);
    }

    [Fact]
    [Trait("Req", "ING-14")]
    public async Task Release_that_fails_again_and_again_gives_one_notice()
    {
        await _bench.ExecuteAsync("ALTER TABLE release.bundle ADD CONSTRAINT broken CHECK (false) NOT VALID");
        for (var i = 0; i < 3; i++)
        {
            await Assert.ThrowsAsync<AggregateException>(_bench.CheckAsync);
        }

        Assert.Equal(2, await _bench.QueryAsync<int>("SELECT count(*) FROM release.notice"));
        await _bench.ExecuteAsync("ALTER TABLE release.bundle DROP CONSTRAINT broken");
        await _bench.CheckAsync();
        Assert.Empty(await _bench.NoticesAsync());
    }

    [Fact]
    [Trait("Req", "ING-14")]
    public async Task Unexpected_failure_of_a_request_is_reported()
    {
        await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
        await _bench.CheckAsync();
        await _bench.ExecuteAsync("ALTER TABLE release.bundle ADD CONSTRAINT broken CHECK (false) NOT VALID");
        await Assert.ThrowsAsync<AggregateException>(() => _bench.ApproveAsync(Cy2026));
        Assert.Equal("It needs an Admin: It could not be loaded (PostgresException).", await _bench.QueryAsync<string>("SELECT detail FROM release.command_outcome"));

        // The same when an operator reads it again.
        await _bench.SetAsync(new IngestionSettings { YearsBack = 0 });
        var id = await _bench.QueryAsync<Guid>("SELECT id FROM release.release WHERE name = @Cy2026", new { Cy2026 });
        await Assert.ThrowsAsync<AggregateException>(() => _bench.Ingestor.ReprocessAsync(id, Cancel));
    }

    [Fact]
    [Trait("Req", "ING-14")]
    public async Task Failed_request_does_not_stop_the_check()
    {
        await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
        await _bench.CheckAsync();
        await _bench.ExecuteAsync("ALTER TABLE release.bundle ADD CONSTRAINT broken CHECK (false) NOT VALID");
        await _bench.ExecuteAsync("INSERT INTO ops.release_command (release_id, action, requested_by) SELECT id, 'retry', 'admin' FROM release.release WHERE name = @Cy2026", new { Cy2026 });
        await _bench.SetAsync(new IngestionSettings { YearsBack = 0 });
        List("CY 2028 File (ZIP)");
        Cms.File("/files/zip/cy-2028-file.zip", Ambulance("$1,260.00"));
        _bench.Time.Advance(TimeSpan.FromDays(1));
        await Assert.ThrowsAsync<AggregateException>(() => _bench.Ingestor.RunAllAsync(
            new Download.Downloader(new HttpClient(Cms, disposeHandler: false), Sources.MappingPack.Hosts, _bench.Time), new Version(1, 0), Cancel));
        Assert.Equal("held error", await _bench.StatusAsync("CY 2028 File (ZIP)"));
    }

    [Fact]
    [Trait("Req", "ING-10")]
    public async Task Request_that_fails_does_not_stop_the_next()
    {
        await _bench.CheckAsync();
        await _bench.ExecuteAsync("ALTER TABLE release.bundle ADD CONSTRAINT broken CHECK (cause NOT LIKE '%2026%') NOT VALID");
        await QueueAsync("roll_back", Cy2026, Cy2027);
        await Assert.ThrowsAsync<AggregateException>(() => _bench.Ingestor.RunCommandsAsync(Cancel));
        Assert.Equal(["It failed unexpectedly.", "Done."], await _bench.ListAsync<string>("SELECT detail FROM release.command_outcome ORDER BY command_id"));
        Assert.Equal([Cy2026], await _bench.InUseAsync());
    }

    [Fact]
    [Trait("Req", "ING-10")]
    public async Task Requests_wait_for_the_database_to_return()
    {
        await _bench.CheckAsync();
        await _bench.LoseConnectionAsync();
        await QueueAsync("roll_back", Cy2026, Cy2027);
        await Assert.ThrowsAnyAsync<Npgsql.NpgsqlException>(() => _bench.Ingestor.RunCommandsAsync(Cancel));
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM release.command_outcome"));
        Assert.Equal([Cy2026, Cy2027], await _bench.InUseAsync());

        await _bench.Ingestor.RunCommandsAsync(Cancel);
        Assert.Equal(["Done.", "Done."], await _bench.ListAsync<string>("SELECT detail FROM release.command_outcome"));
        Assert.Empty(await _bench.InUseAsync());
    }

    [Fact]
    [Trait("Req", "ING-10")]
    public async Task Approval_waits_for_the_database_to_return()
    {
        await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
        await _bench.CheckAsync();
        await _bench.LoseConnectionAsync();
        await Assert.ThrowsAnyAsync<Npgsql.NpgsqlException>(() => _bench.ApproveAsync(Cy2026));
        Assert.Equal("staged", await _bench.StatusAsync(Cy2026));

        // Another process could have the lock by now, and be filling the same table.
        Assert.Equal(1, await _bench.QueryAsync<int>("SELECT count(*) FROM pg_tables WHERE schemaname = 'staging'"));
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM release.command_outcome"));
    }

    [Fact]
    [Trait("Req", "ING-10")]
    public async Task Lost_connection_stops_one_dataset_until_the_next_check()
    {
        await using var bench = await Bench.CreateAsync("ambulance", "part-b-drugs");
        bench.Cms.Links(FakeCms.AmbulancePage, (Cy2026, "/files/zip/cy-2026-file.zip"));
        bench.Cms.File("/files/zip/cy-2026-file.zip", Ambulance());
        bench.Cms.Links(FakeCms.DrugPage, ("October 2026 Medicare Part B Payment Limit Files", "/files/zip/october.zip"));
        bench.Cms.File("/files/zip/october.zip", Files.DrugRelease(Files.Drugs("J0001,d,1 MG,10.5,20\n")));
        await bench.LoseConnectionAsync();
        await Assert.ThrowsAsync<AggregateException>(bench.CheckAsync);
        Assert.Equal(["published", "staged"], await bench.ListAsync<string>("SELECT status FROM release.release ORDER BY status"));

        await bench.CheckAsync();
        Assert.Equal(2, (await bench.InUseAsync()).Count);
    }

    [Fact]
    [Trait("Req", "ING-10")]
    public async Task Lock_needs_a_connection_that_stays()
    {
        await using var connection = _bench.Database.Source.CreateConnection();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Storage.DatasetLock.TakeAsync(connection, "ambulance", TimeSpan.Zero, Cancel));
    }

    [Fact]
    [Trait("Req", "ING-10")]
    public async Task Two_processes_at_once_load_each_release_once()
    {
        _bench.Time.Advance(TimeSpan.FromDays(1));
        await Task.WhenAll(_bench.Ingestor.CheckAsync(Cancel), _bench.NewIngestor().CheckAsync(Cancel));
        Assert.Equal([Cy2026, Cy2027], await _bench.InUseAsync());
        Assert.Equal(2, Cms.FilesSent);
        // This database's locks only: pg_locks lists the whole server, where other test runs may hold their own.
        Assert.Equal(0, await _bench.QueryAsync<int>(
            "SELECT count(*) FROM pg_locks l JOIN pg_database d ON d.oid = l.database WHERE d.datname = current_database() AND locktype = 'advisory'"));
    }

    private async Task QueueAsync(string action, params string[] releases)
    {
        foreach (var name in releases)
        {
            await _bench.ExecuteAsync(
                "INSERT INTO ops.release_command (release_id, action, requested_by) SELECT id, @action, 'admin' FROM release.release WHERE name = @name", new { action, name });
        }
    }

    private static byte[] Ambulance(string urban = "$1,234.50") =>
        Files.Release(Files.AmbulanceMember, Files.Ambulance(Files.AmbulanceRow("A0428", urban), Files.AmbulanceRow("A0429")));

    private void List(params string[] more) =>
        Cms.Links(
            FakeCms.AmbulancePage,
            [.. more.Select(m => (m, "/files/zip/cy-2028-file.zip")), (Cy2027, "/files/zip/cy-2027-file.zip"), (Cy2026, "/files/zip/cy-2026-file.zip")]);

    private async Task<decimal> UrbanAsync(string date) => Assert.Single(await _bench.PricesAsync("rate_ambulance", "urban", "A0428", date));

    private async Task<string> HeldDetailAsync()
    {
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));
        return await _bench.QueryAsync<string>("SELECT held_detail FROM release.release WHERE name = @Cy2027", new { Cy2027 });
    }

    private Task<Guid> IdAsync(string name) => _bench.QueryAsync<Guid>("SELECT id FROM release.release WHERE name = @name", new { name });

}
