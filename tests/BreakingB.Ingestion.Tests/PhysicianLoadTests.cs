using BreakingB.Admin;
using BreakingB.Ingestion.Download;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>Physician fee schedule releases through the pipeline. Every amount and index is made up.</summary>
public sealed class PhysicianLoadTests : IAsyncLifetime
{
    internal const string Page = "https://www.cms.gov/medicare/payment/fee-schedules/physician/pfs-relative-value-files";
    internal const string AnesthesiaPage = "https://www.cms.gov/medicare/payment/fee-schedules/physician/anesthesiologists-center";
    private const string Rvu27A = "RVU27A";
    private const string Rvu27AR = "RVU27AR";

    private Bench _bench = null!;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("physician-fee-schedule", "zip-locality");
        _bench.Cms.Links(FakeCms.ZipPage, ("Zip Code to Carrier Locality File - Updated 11/19/2026 (ZIP)", "/files/zip/zip.zip"));
        _bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow(), Files.ZipRow().Replace("ZIPCDCONTR01", "ZIPCECONTR02", StringComparison.Ordinal)));
        _bench.Cms.Links(Page, (Rvu27A, "/medicare/payment/fee-schedules/physician/pfs-relative-value-files/rvu27a"));
        _bench.Cms.Links($"{Page}/rvu27a", ("RVU27A - Updated 11/24/2026 (ZIP)", "/files/zip/rvu27a-updated-11-24-2026.zip"));
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "ING-04")]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "EXP-03")]
    public async Task A_release_fills_the_rates_both_factors_and_the_indices_for_its_quarter()
    {
        Release(PhysicianSourceTests.Rate2027("G0130"), PhysicianSourceTests.Rate2027("G0130", "TC", work: "0.00"));
        await _bench.CheckAsync();

        Assert.Equal("", await _bench.QueryAsync<string>("SELECT coalesce(held_detail, '') FROM release.release WHERE name = @name", new { name = Rvu27A }));
        Assert.Equal("published", await _bench.StatusAsync(Rvu27A));
        Assert.Equal(
            ["G0130||A|0.25|30.1234|[2027-01-01,2027-04-01)|3", "G0130|TC|A|0.00|30.1234|[2027-01-01,2027-04-01)|4"],
            await _bench.ListAsync<string>("SELECT concat_ws('|', code, modifier, status, work, conversion_factor, service_dates, source_row) FROM ref.rate_pfs ORDER BY source_row"));
        Assert.Equal(
            ["G0130||30.5678|0.80", "G0130|TC|30.5678|0.80"],
            await _bench.ListAsync<string>("SELECT concat_ws('|', code, modifier, conversion_factor, opps_pe_nonfacility) FROM ref.rate_pfs_qp ORDER BY source_row"));
        Assert.Equal(
            ["CONTR|01|1.025|0.950|0.600", "CONTR|02|1.000|1.000|1.100"],
            await _bench.ListAsync<string>("SELECT concat_ws('|', contractor, locality, work, practice_expense, malpractice) FROM ref.pfs_gpci ORDER BY 1"));
    }

    [Fact]
    [Trait("Req", "CPT-02")]
    [Trait("Req", "CPT-04")]
    [Trait("Req", "CPT-09")]
    public async Task Level_one_rows_load_as_a_revision_once_the_license_shown_for_the_files_path_is_accepted()
    {
        // CMS links the file directly; its license page for the file's path shows the text an Admin accepts.
        Release(PhysicianSourceTests.Rate2027("G0130"), PhysicianSourceTests.Rate2027(Files.LevelOneShape));
        _bench.Cms.Page("https://www.cms.gov/license/ama?file=/files/zip/rvu27a-updated-11-24-2026.zip", "<h1>The terms.</h1>");
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Rvu27A));
        Assert.Equal(["G0130"], await _bench.ListAsync<string>("SELECT code FROM ref.rate_pfs ORDER BY source_row"));

        // Accepted, but with Level I content off: the rows stay out. No time passes; the change alone makes a check due.
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'none'), 'admin');
            """,
            new { sha = PageText.Sha256("The terms.") });
        await _bench.Ingestor.CheckAsync(TestContext.Current.CancellationToken);
        Assert.Null(await _bench.StatusAsync(Rvu27A, revision: 2));

        var sent = _bench.Cms.FilesSent;
        await _bench.ExecuteAsync("UPDATE ops.setting SET value = jsonb_build_object('mode', 'download'), updated_at = now() WHERE key = 'cpt'");
        await _bench.Ingestor.CheckAsync(TestContext.Current.CancellationToken);
        Assert.Equal("published", await _bench.StatusAsync(Rvu27A, revision: 2));
        Assert.Equal(sent + 1, _bench.Cms.FilesSent);
        Assert.Equal(
            ["G0130", Files.LevelOneShape],
            await _bench.ListAsync<string>(
                "SELECT code FROM ref.rate_pfs WHERE release_id = (SELECT id FROM release.release WHERE name = 'RVU27A' AND revision = 2) ORDER BY source_row"));
        Assert.Equal(
            "a license now covers its Level I rows",
            await _bench.QueryAsync<string>(
                "SELECT cause FROM release.release_event e JOIN release.release r ON r.id = e.release_id WHERE r.revision = 2 AND e.to_status = 'discovered'"));

        // Checked under this state, the dataset waits for its interval again.
        await _bench.Ingestor.CheckAsync(TestContext.Current.CancellationToken);
        Assert.Equal(sent + 1, _bench.Cms.FilesSent);
    }

    [Fact]
    [Trait("Req", "CPT-02")]
    [Trait("Req", "CPT-04")]
    public async Task A_file_read_again_from_the_archive_keeps_its_level_one_rows_while_its_license_page_is_down()
    {
        const string License = "https://www.cms.gov/license/ama?file=/files/zip/rvu27a-updated-11-24-2026.zip";
        await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
        Release(PhysicianSourceTests.Rate2027("G0130"), PhysicianSourceTests.Rate2027(Files.LevelOneShape));
        _bench.Cms.Page(License, "<h1>The terms.</h1>");
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin');
            """,
            new { sha = PageText.Sha256("The terms.") });
        await _bench.CheckAsync();
        Assert.Equal("held approval", await _bench.StatusAsync(Rvu27A));

        // Approved while the license page is down: the release loads from the archive under the text last read there.
        _bench.Cms.Fail(License, System.Net.HttpStatusCode.ServiceUnavailable);
        var sent = _bench.Cms.FilesSent;
        await _bench.ApproveAsync(Rvu27A);
        Assert.Equal("published", await _bench.StatusAsync(Rvu27A));
        Assert.Equal(sent, _bench.Cms.FilesSent);
        Assert.Equal(["G0130", Files.LevelOneShape], await _bench.ListAsync<string>("SELECT code FROM ref.rate_pfs ORDER BY source_row"));
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public async Task A_release_with_the_files_of_two_years_is_held()
    {
        _bench.Cms.File("/files/zip/rvu27a-updated-11-24-2026.zip", Files.Zip(
            [
                .. Unzipped(PhysicianSourceTests.Rvu(PhysicianSourceTests.Member2027, PhysicianSourceTests.Rate2027("G0130"))),
                (PhysicianSourceTests.NonQpp2026, System.Text.Encoding.Latin1.GetBytes("HDR\r\n" + PhysicianSourceTests.Rate2026("G0130") + "\r\n")),
            ]));
        await _bench.CheckAsync();

        Assert.Equal("held file", await _bench.StatusAsync(Rvu27A));
        Assert.Contains("Two files fill rate_pfs", await _bench.QueryAsync<string>("SELECT held_detail FROM release.release WHERE name = @name", new { name = Rvu27A }), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public async Task A_2027_release_without_its_relative_value_file_is_held()
    {
        _bench.Cms.File("/files/zip/rvu27a-updated-11-24-2026.zip", Files.Zip(
            [.. Unzipped(PhysicianSourceTests.Rvu(PhysicianSourceTests.Member2027)).Where(m => m.Name != PhysicianSourceTests.Member2027)]));
        await _bench.CheckAsync();

        Assert.Equal("held file", await _bench.StatusAsync(Rvu27A));
        Assert.Contains("no file named like", await _bench.QueryAsync<string>("SELECT held_detail FROM release.release WHERE name = @name", new { name = Rvu27A }), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-04")]
    [Trait("Req", "ING-22")]
    [Trait("Req", "CPT-09")]
    public async Task Anesthesia_factors_load_by_locality_and_base_units_hold_from_their_year_on()
    {
        await using var bench = await Bench.CreateAsync("anesthesia", "anesthesia-base-units", "zip-locality");
        bench.Cms.Links(FakeCms.ZipPage, ("Zip Code to Carrier Locality File - Updated 11/19/2026 (ZIP)", "/files/zip/zip.zip"));
        bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow(), Files.ZipRow().Replace("ZIPCDCONTR01", "ZIPCECONTR02", StringComparison.Ordinal)));
        bench.Cms.Links(
            AnesthesiaPage,
            ("2027 Anesthesia Conversion Factors", "/files/zip/2027-anesthesia-conversion-factors.zip"),
            ("2022 Anesthesia base units by CPT code\u00a0(ZIP)", "/files/zip/2022-anesthesia-base-units-cpt-code.zip"));
        bench.Cms.File("/files/zip/2027-anesthesia-conversion-factors.zip", AnesthesiaRelease());
        bench.Cms.File("/files/zip/2022-anesthesia-base-units-cpt-code.zip", Files.Zip(
            ("Section 508 compliant version of CY_2022_Anesthesia_Base_Units_110921.txt", System.Text.Encoding.UTF8.GetBytes($"CODE\t2022\n\tBASE\n\tUNIT\n{Files.LevelOneShape}\t5\n")),
            ("padding", new byte[10_000])));
        await bench.CheckAsync();

        Assert.Equal(
            ["CONTR|01|20.10|20.30|[2027-01-01,2027-04-01)", "CONTR|02|19.76|19.95|[2027-01-01,2027-04-01)"],
            await bench.ListAsync<string>("SELECT concat_ws('|', contractor, locality, conversion_factor, qp_conversion_factor, service_dates) FROM ref.anesthesia_conversion ORDER BY source_row"));
        Assert.Equal(["0.500|0.300|0.200"], await bench.ListAsync<string>("SELECT concat_ws('|', work, pe, mp) FROM ref.anesthesia_share"));
        Assert.Equal(
            "All 2 localities fit the national factors in their columns' names: 20.1000, between 20.0966 and 20.1050, and 20.3000, between 20.2950 and 20.3001, for qualifying APM participants.",
            await bench.QueryAsync<string>("SELECT detail FROM release.validation_result WHERE check_name = 'anesthesia_conversion: formula'"));

        // Named for 2022 and read, since it holds until the next; without a license no row is kept, and the Admin is told why.
        Assert.Equal("held file", await bench.StatusAsync("2022 Anesthesia base units by CPT code (ZIP)"));
        Assert.Contains(
            "no rows that are kept without a license",
            await bench.QueryAsync<string>("SELECT held_detail FROM release.release WHERE dataset_id = 'anesthesia-base-units'"),
            StringComparison.Ordinal);
        Assert.Equal(0, await bench.QueryAsync<long>("SELECT count(*) FROM ref.anesthesia_base_units"));

        // Once a license covers its rows, the file is retrieved again and loads as a revision (CPT-04).
        bench.Cms.Page("https://www.cms.gov/license/ama?file=/files/zip/2022-anesthesia-base-units-cpt-code.zip", "<h1>The terms.</h1>");
        await bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin');
            """,
            new { sha = PageText.Sha256("The terms.") });
        await bench.Ingestor.CheckAsync(TestContext.Current.CancellationToken);
        Assert.Equal("published", await bench.StatusAsync("2022 Anesthesia base units by CPT code (ZIP)", revision: 2));
        Assert.Equal(1, await bench.QueryAsync<long>("SELECT count(*) FROM ref.anesthesia_base_units"));
    }

    // CMS never moved the base units before 2022, whose addresses are under /medicare/. They were read without their license
    // for good: the license page of such an address was not recognized, and another try read the same filtered copy again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "CPT-04")]
    [Trait("Req", "ING-14")]
    public async Task Base_units_at_an_older_address_load_once_their_license_is_accepted(bool retried)
    {
        const string Folder = "/medicare/medicare-fee-for-service-payment/physicianfeesched/downloads/";
        await using var bench = await Bench.CreateAsync("anesthesia-base-units");
        (string Name, string Path, string Member)[] years =
        [
            ("2022 Anesthesia base units by CPT code (ZIP)", "/files/zip/2022.zip", "Section 508 compliant version of CY_2022_Anesthesia_Base_Units_110921.txt"),
            ("2018 Anesthesia Base Units by CPT Code (ZIP)", $"{Folder}2018-anesthesia-baseunits-cpt.zip", "cms1676f_cy_2018_anesthesia_base_units.txt"),
            ("2011 Anesthesia Base Units by CPT Code (ZIP)", $"{Folder}2011anesbasefin.zip", "2011anesBASEfin.txt"),
        ];
        bench.Cms.Links(AnesthesiaPage, [.. years.Select(y => (y.Name, y.Path))]);
        foreach (var (name, path, member) in years)
        {
            bench.Cms.File(path, Files.Zip(
                (member, System.Text.Encoding.UTF8.GetBytes($"CODE\t{name[..4]}\n\tBASE\n\tUNIT\n{Files.LevelOneShape}\t5\n")), ("padding", new byte[10_000])));
            bench.Cms.Page($"https://www.cms.gov/license/ama?file={path}", "<h1>The terms.</h1>");
        }

        await bench.CheckAsync();
        foreach (var (name, _, _) in years)
        {
            Assert.Equal("held file", await bench.StatusAsync(name));
        }

        await bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin');
            """,
            new { sha = PageText.Sha256("The terms.") });
        if (retried)
        {
            foreach (var (name, _, _) in years)
            {
                Assert.Equal("Done.", await bench.CommandAsync("retry", name));
            }
        }
        else
        {
            await bench.CheckAsync();
        }

        foreach (var (name, _, _) in years)
        {
            Assert.Equal("rejected", await bench.StatusAsync(name));
            Assert.Equal("published", await bench.StatusAsync(name, revision: 2));
        }

        Assert.Equal(3, await bench.QueryAsync<long>("SELECT count(*) FROM ref.anesthesia_base_units"));
    }

    // The law gives the increase and the work floor in CMS's CY 2027 file only to services before April 1, 2027 (H.R. 1520,
    // sections 301 and 304), so no later day takes its factors, and the next file for 2027 waits for a person.
    [Fact]
    [Trait("Req", "ING-22")]
    public async Task The_2027_anesthesia_factors_end_with_the_increase_and_the_next_file_waits()
    {
        await using var bench = await Bench.CreateAsync("anesthesia", "zip-locality");
        bench.Cms.Links(FakeCms.ZipPage, ("Zip Code to Carrier Locality File - Updated 11/19/2026 (ZIP)", "/files/zip/zip.zip"));
        bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow(), Files.ZipRow().Replace("ZIPCDCONTR01", "ZIPCECONTR02", StringComparison.Ordinal)));
        bench.Cms.Links(AnesthesiaPage, ("2027 Anesthesia Conversion Factors", "/files/zip/2027-anesthesia-conversion-factors.zip"));
        bench.Cms.File("/files/zip/2027-anesthesia-conversion-factors.zip", AnesthesiaRelease());
        await bench.CheckAsync();
        Assert.Equal([20.10m, 19.76m], await Factors("2027-03-31"));
        Assert.Empty(await Factors("2027-04-01"));

        bench.Cms.File("/files/zip/2027-anesthesia-conversion-factors.zip", AnesthesiaRelease(update: "04.01.27", factors: PhysicianSourceTests.Anesthesia(2027, "").Replace("19.76 ,19.95", "19.78 ,19.97", StringComparison.Ordinal)));
        await bench.CheckAsync();
        Assert.StartsWith("held", await bench.StatusAsync("2027 Anesthesia Conversion Factors", revision: 2), StringComparison.Ordinal);
        Assert.Equal([20.10m, 19.76m], await Factors("2027-03-31"));

        Task<IReadOnlyList<decimal>> Factors(string day) => bench.ListAsync<decimal>(
            $"""
            SELECT f.conversion_factor FROM ref.anesthesia_conversion f JOIN release.bundle_release b ON b.release_id = f.release_id
            WHERE bundle_id = (SELECT max(id) FROM release.bundle) AND b.serves @> '{day}'::date ORDER BY f.source_row
            """);
    }

    // CMS lists a replacing release after the one it replaces (RVU24A, RVU24B, RVU24AR, ... on the relative value files page),
    // though older years list it first (RVU12AR above RVU12A); its page states the day it takes effect: "Medicare Physician
    // Fee Schedule rates effective March 9, 2024."
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "ING-22")]
    public async Task A_release_that_replaces_the_quarters_takes_over_from_the_day_its_page_states(bool listedFirst)
    {
        Release(PhysicianSourceTests.Rate2027("G0130"));
        Replacing(listedFirst, (Rvu27AR, "February 15, 2027", ["0.30"]));
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Rvu27A));
        Assert.Equal("published", await _bench.StatusAsync(Rvu27AR));
        Assert.Equal("[2027-02-15,2027-04-01)", await _bench.QueryAsync<string>("SELECT service_dates::text FROM release.release WHERE name = @Rvu27AR", new { Rvu27AR }));
        Assert.Equal([0.25m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-02-14"));
        Assert.Equal([0.30m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-02-15"));
        Assert.Equal([0.30m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-03-31"));
    }

    // As a law that changes the quarter's payment from its first day would: the replacing release is listed by a later check.
    [Fact]
    [Trait("Req", "ING-22")]
    public async Task A_release_that_replaces_the_quarters_from_its_first_day_replaces_all_of_it()
    {
        Release(PhysicianSourceTests.Rate2027("G0130"));
        await _bench.CheckAsync();
        Replacing(false, (Rvu27AR, "January 1, 2027", ["0.30"]));
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Rvu27AR));
        Assert.Equal([0.30m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-01-01"));
        Assert.Equal([0.30m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-03-31"));
    }

    // As CMS listed RVU18AR and then RVU18AR1: the second replacement serves from its own day.
    [Fact]
    [Trait("Req", "ING-22")]
    public async Task A_second_replacement_serves_from_its_day_whatever_the_page_order()
    {
        Release(PhysicianSourceTests.Rate2027("G0130"));
        Replacing(true, (Rvu27AR, "February 1, 2027", ["0.30"]), ("RVU27AR1", "March 1, 2027", ["0.35"]));
        await _bench.CheckAsync();

        Assert.Equal([0.25m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-01-31"));
        Assert.Equal([0.30m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-02-28"));
        Assert.Equal([0.35m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-03-01"));
    }

    // A second replacement listed before the first, on an earlier check: the ranks decide, not the order of listing.
    [Fact]
    [Trait("Req", "ING-22")]
    public async Task A_second_replacement_listed_before_the_first_still_serves_from_its_day()
    {
        Release(PhysicianSourceTests.Rate2027("G0130"));
        Replacing(false, ("RVU27AR1", "March 1, 2027", ["0.35"]));
        await _bench.CheckAsync();
        Replacing(false, (Rvu27AR, "February 1, 2027", ["0.30"]), ("RVU27AR1", "March 1, 2027", ["0.35"]));
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Rvu27AR));
        Assert.Equal([0.30m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-02-28"));
        Assert.Equal([0.35m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-03-01"));
    }

    // The day is part of what CMS publishes: a page that now states another day, with the same file, makes a revision.
    // An earlier day takes back the days between; a later one is held for a person, as a corrected file's would be.
    [Fact]
    [Trait("Req", "ING-22")]
    public async Task A_replacing_release_whose_page_now_states_another_day_is_revised()
    {
        Release(PhysicianSourceTests.Rate2027("G0130"));
        Replacing(false, (Rvu27AR, "February 15, 2027", ["0.30"]));
        await _bench.CheckAsync();
        Replacing(false, (Rvu27AR, "February 1, 2027", ["0.30"]));
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Rvu27AR, revision: 2));
        Assert.Equal([0.30m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-02-10"));

        Replacing(false, (Rvu27AR, "February 20, 2027", ["0.30"]));
        await _bench.CheckAsync();
        Assert.Equal("held validation", await _bench.StatusAsync(Rvu27AR, revision: 3));
        Assert.Equal([0.30m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-02-10"));

        // Checked again with nothing new, nothing changes.
        await _bench.CheckAsync();
        Assert.Equal(3, await _bench.QueryAsync<int>("SELECT max(revision) FROM release.release WHERE name = @Rvu27AR", new { Rvu27AR }));
    }

    [Theory]
    [InlineData("April 2, 2027", "2027-04-02")]
    [InlineData(null, "no day")]
    [Trait("Req", "ING-22")]
    public async Task A_replacing_release_without_a_day_in_its_quarter_is_held(string? day, string detail)
    {
        Release(PhysicianSourceTests.Rate2027("G0130"));
        Replacing(false, (Rvu27AR, day, ["0.30"]));
        await _bench.CheckAsync();

        Assert.StartsWith("held", await _bench.StatusAsync(Rvu27AR), StringComparison.Ordinal);
        Assert.Contains(detail, await _bench.QueryAsync<string>("SELECT held_detail FROM release.release WHERE name = @Rvu27AR", new { Rvu27AR }), StringComparison.Ordinal);
        Assert.Equal([0.25m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-03-31"));
    }

    // A corrected file with a later day: the revision takes the day its page states now, and since a revision takes back no
    // dates, a person says whether the first revision should keep the days between.
    [Fact]
    [Trait("Req", "ING-22")]
    public async Task A_revision_of_a_replacing_release_takes_the_day_its_page_states_now()
    {
        Release(PhysicianSourceTests.Rate2027("G0130"));
        Replacing(false, (Rvu27AR, "February 15, 2027", ["0.30"]));
        await _bench.CheckAsync();
        Replacing(false, (Rvu27AR, "February 20, 2027", ["0.31"]));
        await _bench.CheckAsync();

        Assert.Equal("held validation", await _bench.StatusAsync(Rvu27AR, revision: 2));
        Assert.Contains("serves from 2027-02-15", await _bench.QueryAsync<string>(
            "SELECT detail FROM release.validation_result v JOIN release.release r ON r.id = v.release_id WHERE r.name = @Rvu27AR AND r.revision = 2 AND NOT v.passed", new { Rvu27AR }), StringComparison.Ordinal);
        var sha256 = await _bench.QueryAsync<string>("SELECT a.sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id WHERE r.name = @Rvu27AR AND r.revision = 2", new { Rvu27AR });
        Assert.Equal("Done.", await _bench.CommandAsync("approve", Rvu27AR, sha256, revision: 2));
        Assert.Equal("[2027-02-20,2027-04-01)", await _bench.QueryAsync<string>("SELECT service_dates::text FROM release.release WHERE name = @Rvu27AR AND revision = 2", new { Rvu27AR }));
        Assert.Equal([0.30m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-02-17"));
        Assert.Equal([0.31m], await _bench.PricesAsync("rate_pfs", "work", "G0130", "2027-02-20"));
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_anesthesia_factor_the_shares_do_not_reproduce_waits_for_an_admin(bool withShares)
    {
        await using var bench = await Bench.CreateAsync("anesthesia", "zip-locality");
        bench.Cms.Links(FakeCms.ZipPage, ("Zip Code to Carrier Locality File - Updated 11/19/2026 (ZIP)", "/files/zip/zip.zip"));
        bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow(), Files.ZipRow().Replace("ZIPCDCONTR01", "ZIPCECONTR02", StringComparison.Ordinal)));
        bench.Cms.Links(AnesthesiaPage, ("2027 Anesthesia Conversion Factors", "/files/zip/2027-anesthesia-conversion-factors.zip"));
        bench.Cms.File("/files/zip/2027-anesthesia-conversion-factors.zip", AnesthesiaRelease(withShares, PhysicianSourceTests.Anesthesia(2027, "").Replace("19.76 ,19.95", "19.78 ,19.97", StringComparison.Ordinal)));
        await bench.CheckAsync();

        if (withShares)
        {
            Assert.Equal("held validation", await bench.StatusAsync("2027 Anesthesia Conversion Factors"));
            Assert.Contains(
                "1 of 2 factors for qualifying APM participants do not fit the national factor",
                await bench.QueryAsync<string>("SELECT held_detail FROM release.release WHERE dataset_id = 'anesthesia'"),
                StringComparison.Ordinal);
        }
        else
        {
            // Without its own shares sheet, as the 2026 file, the factors are not recomputed, and the result says so.
            Assert.Equal("published", await bench.StatusAsync("2027 Anesthesia Conversion Factors"));
            Assert.Equal(
                "The factors follow the national factors in their columns' names. The release has no shares sheet of its own, so they were not recomputed.",
                await bench.QueryAsync<string>("SELECT detail FROM release.validation_result WHERE check_name = 'anesthesia_conversion: formula'"));
        }
    }

    // The national factors come from the names of the file's own columns, so swapped columns wait for an Admin even where
    // the release has no shares to recompute the factors with.
    [Fact]
    [Trait("Req", "ING-05")]
    [Trait("Req", "ADJ-10")]
    public async Task Swapped_anesthesia_factors_wait_for_an_admin()
    {
        await using var bench = await Bench.CreateAsync("anesthesia", "zip-locality");
        bench.Cms.Links(FakeCms.ZipPage, ("Zip Code to Carrier Locality File - Updated 11/19/2026 (ZIP)", "/files/zip/zip.zip"));
        bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow(), Files.ZipRow().Replace("ZIPCDCONTR01", "ZIPCECONTR02", StringComparison.Ordinal)));
        bench.Cms.Links(AnesthesiaPage, ("2027 Anesthesia Conversion Factors", "/files/zip/2027-anesthesia-conversion-factors.zip"));
        bench.Cms.File("/files/zip/2027-anesthesia-conversion-factors.zip", AnesthesiaRelease(withShares: false, PhysicianSourceTests.Anesthesia(2027, "")
            .Replace("20.10 ,20.30", "20.30 ,20.10", StringComparison.Ordinal).Replace("19.76 ,19.95", "19.95 ,19.76", StringComparison.Ordinal)));
        await bench.CheckAsync();

        Assert.Equal("held validation", await bench.StatusAsync("2027 Anesthesia Conversion Factors"));
        Assert.Contains("2 of 2 localities have factors that do not follow", await bench.QueryAsync<string>("SELECT held_detail FROM release.release WHERE dataset_id = 'anesthesia'"), StringComparison.Ordinal);
    }

    internal static byte[] AnesthesiaRelease(bool withShares = true, string? factors = null, string update = "12.16.26") => Files.Zip(
    [
        ($"Anesthesia CY 2027 locality adjusted CF with work floor and update {update}_508 sheet 1.csv", System.Text.Encoding.UTF8.GetBytes(factors ?? PhysicianSourceTests.Anesthesia(2027, ""))),
        .. withShares ? new[] { ($"Anesthesia CY 2027 locality adjusted CF with work floor and update {update}_508 sheet 2.csv", System.Text.Encoding.UTF8.GetBytes("Anesthesia Shares,,\n,,\nWork,PE,MP\n0.500,0.300,0.200\n")) } : [],
        ("padding", new byte[10_000]),
    ]);

    // RVU27A and the releases that replace it, below it as CMS's 2024 page lists them or above it as older years do, each
    // with the sentence its page states the day in, if any.
    private void Replacing(bool listedFirst, params (string Name, string? Day, string[] Work)[] replacing)
    {
        var links = replacing.Select(r => (r.Name, $"/medicare/payment/fee-schedules/physician/pfs-relative-value-files/{r.Name.ToLowerInvariant()}")).ToList();
        (string, string) original = (Rvu27A, "/medicare/payment/fee-schedules/physician/pfs-relative-value-files/rvu27a");
        _bench.Cms.Links(Page, [.. listedFirst ? [.. links, original] : new[] { original }.Concat(links)]);
        foreach (var (name, day, work) in replacing)
        {
            var file = $"/files/zip/{name.ToLowerInvariant()}-posted-02-16-2027.zip";
            var sentence = day is null ? "<p>Medicare Physician Fee Schedule rates.</p>" : $"<p>Medicare Physician Fee Schedule rates effective {day}.</p>";
            _bench.Cms.Page($"{Page}/{name.ToLowerInvariant()}", $"{sentence}<ul><li><a href=\"{file}\">{name} - Posted 02/16/2027</a></li></ul>");
            _bench.Cms.File(file, PhysicianSourceTests.Rvu(PhysicianSourceTests.Member2027, [.. work.Select(w => PhysicianSourceTests.Rate2027("G0130", work: w))]));
        }
    }

    private void Release(params string[] lines) =>
        _bench.Cms.File("/files/zip/rvu27a-updated-11-24-2026.zip", PhysicianSourceTests.Rvu(PhysicianSourceTests.Member2027, lines));

    private static (string Name, byte[] Content)[] Unzipped(byte[] zip)
    {
        using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(zip));
        return [.. archive.Entries.Select(e =>
        {
            using var content = new MemoryStream();
            using (var member = e.Open())
            {
                member.CopyTo(content);
            }

            return (e.FullName, content.ToArray());
        })];
    }
}
