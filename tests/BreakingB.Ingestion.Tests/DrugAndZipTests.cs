using System.IO.Compression;
using BreakingB.Admin;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Storage;
using BreakingB.Pricing;
using Dapper;
using Npgsql;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>What sets the drug and ZIP code files apart: Level I rows, license pages, and files that date themselves.</summary>
public sealed class DrugAndZipTests : IAsyncLifetime
{
    private const string October = "October 2026 Medicare Part B Payment Limit Files";
    private const string Revised = "October 2026 Medicare Part B Payment Limit Files - Revised";
    private const string LicenseLink = "/license/ama?file=/files/zip/october.zip";
    private const string CurrentZip = "Zip Code to Carrier Locality File - Updated 11/19/2026 (ZIP)";

    private Bench _bench = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private FakeCms Cms => _bench.Cms;

    public async ValueTask InitializeAsync() => _bench = await Bench.CreateAsync("part-b-drugs", "zip-locality");

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "CPT-09")]
    public async Task Without_a_license_no_level_one_row_is_stored_anywhere()
    {
        Drugs("/files/zip/october.zip", $"J0001,d,1 MG,10.5,20\n{Files.LevelOneShape},secret,1 MG,9.5,20\n");
        Cms.Links(FakeCms.DrugPage, (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();

        Assert.Equal(["J0001"], await _bench.ListAsync<string>("SELECT code FROM ref.rate_drug"));
        var (original, filtered) = await _bench.QueryAsync<(string, string)>("SELECT sha256, filtered_sha256 FROM release.artifact");
        var archived = Assert.Single(_bench.Archived);
        Assert.EndsWith(filtered, archived, StringComparison.Ordinal);
        Assert.NotEqual(original, filtered);
        await using var zip = await ZipFile.OpenReadAsync(archived, Cancel);
        using var reader = new StreamReader(await Assert.Single(zip.Entries, e => e.Name == Files.DrugMember).OpenAsync(Cancel));
        var text = await reader.ReadToEndAsync(Cancel);
        Assert.Contains("J0001", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Files.LevelOneShape, text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);

        // Pricing says a Level I code the release lacks was filtered out, not that it has no rate.
        Assert.Single(await WithoutLevelOneAsync());
    }

    // CMS's file writes 1 beside a clotting factor, whose limit includes the furnishing fee.
    [Fact]
    [Trait("Req", "ING-01")]
    public async Task Clotting_factors_are_read_from_the_price_file()
    {
        Cms.File("/files/zip/october.zip", Files.DrugRelease(Files.Drugs("J0001,d,1 MG,10.5,20,,,,,1,\nJ0002,d,1 MG,11.5,20\n")));
        Cms.Links(FakeCms.DrugPage, (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        await using var connection = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        var release = Assert.Single((await PricingData.ReadAsync(connection, await _bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"))).Drugs.Releases).Data;
        Assert.True(release.ReadsClottingFactors);
        Assert.Equal((true, false), (release.Limits["J0001"].ClottingFactor, release.Limits["J0002"].ClottingFactor));
    }

    [Fact]
    [Trait("Req", "CPT-07")]
    [Trait("Req", "CPT-09")]
    public async Task Layout_diff_shows_no_level_one_sample()
    {
        Cms.File("/files/zip/october.zip", Files.DrugRelease(Files.Drugs(
            $"{Files.LevelOneShape},d,1 MG,9.5,20,,,,,,,secret\nJ0001,d,1 MG,10.5,20,,,,,,,as {Files.LevelOneShape}\n", Files.DrugHeader.Replace("Notes,,", "Notes,New", StringComparison.Ordinal))));
        Cms.Links(FakeCms.DrugPage, (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        Assert.Equal("held layout", await _bench.StatusAsync(October));
        Assert.Equal(("New", "{}"), await _bench.QueryAsync<(string, string)>("SELECT diff->'unexpected'->>0, diff->>'samples' FROM release.layout_diff"));
        Assert.Empty(_bench.Archived);
    }

    [Fact]
    [Trait("Req", "CPT-09")]
    [Trait("Req", "ING-05")]
    public async Task List_of_drugs_not_paid_is_loaded_and_may_change_entirely()
    {
        Cms.File("/files/zip/july.zip", Files.DrugRelease(Files.Drugs("J0001,d,1 MG,10.5,20\n", dates: "Effective July 1, 2026 through September 30, 2026"), $"J0002,d,x\n{Files.LevelOneShape},secret,x\nJ0003,d,x\n"));
        Cms.File("/files/zip/october.zip", Files.DrugRelease(Files.Drugs("J0001,d,1 MG,10.5,20\n"), "J0004,d,x\n"));
        Cms.Links(FakeCms.DrugPage, ("July 2026 Medicare Part B Payment Limit Files", "/files/zip/july.zip"), (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(October));
        Assert.Equal(["J0002", "J0003", "J0004"], await _bench.ListAsync<string>("SELECT code FROM ref.drug_not_payable ORDER BY code"));
        Assert.Equal(["J0001"], await _bench.ListAsync<string>("SELECT DISTINCT code FROM ref.rate_drug"));
    }

    // Each is compared with the release right after it: the first of the year with one a year later would raise a false alarm.
    [Fact]
    [Trait("Req", "ING-08")]
    [Trait("Req", "ING-22")]
    public async Task Last_years_quarters_load_newest_first()
    {
        List<(string, string)> listed = [];
        foreach (var (name, dates) in new[]
        {
            ("January 2025", "Effective January 1, 2025 through March 31, 2025"),
            ("April 2025", "Effective April 1, 2025 through June 30, 2025"),
            ("July 2025", "Effective July 1, 2025 through September 30, 2025"),
            ("October 2025", "Effective October 1, 2025 through December 31, 2025"),
            ("January 2026", "Effective January 1, 2026 through March 31, 2026"),
        })
        {
            var path = $"/files/zip/{name.Replace(' ', '-')}.zip";
            Cms.File(path, Files.DrugRelease(Files.Drugs("J0001,d,1 MG,10.5,20\n", dates: dates), null));
            // As CMS named the first of 2025.
            listed.Add((name == "January 2025" ? $"{name} ASP Pricing File" : $"{name} Medicare Part B Payment Limit Files", path));
        }

        Cms.Links(FakeCms.DrugPage, [.. listed]);
        await _bench.SetAsync(new BreakingB.Admin.IngestionSettings());
        await _bench.CheckAsync();
        Assert.Equal(["January 2026", "October 2025", "July 2025", "April 2025", "January 2025"], (await _bench.ListAsync<string>(
            "SELECT r.name FROM release.release_event e JOIN release.release r ON r.id = e.release_id WHERE e.to_status = 'published' ORDER BY e.id")).Select(n => string.Join(' ', n.Split(' ')[..2])));
    }

    [Theory]
    [Trait("Req", "ING-06")]
    [InlineData("Effective January 1, 2026 through March 31, 2026", "January", "published")]
    [InlineData("Effective April 1, 2026 through June 30, 2026", "April", "held file")]
    public async Task List_of_drugs_not_paid_may_be_absent_only_before_it_began(string dates, string month, string status)
    {
        var name = $"{month} 2026 Medicare Part B Payment Limit Files";
        Cms.File("/files/zip/early.zip", Files.DrugRelease(Files.Drugs("J0001,d,1 MG,10.5,20\n", dates: dates), null));
        Cms.Links(FakeCms.DrugPage, (name, "/files/zip/early.zip"));
        await _bench.CheckAsync();
        Assert.Equal(status, await _bench.StatusAsync(name));
    }

    // The filtered copy has only the files the definition named, so a missing one is not archived.
    [Fact]
    [Trait("Req", "CPT-09")]
    [Trait("Req", "ING-17")]
    public async Task Renamed_list_publishes_once_the_mapping_names_it()
    {
        Cms.File("/files/zip/october.zip", Files.DrugRelease(Files.Drugs($"J0001,d,1 MG,10.5,20\n{Files.LevelOneShape},secret,1 MG,9.5,20\n"), "J0004,d,x\n", listMember: "Drugs Without a Rebate Agreement.csv"));
        Cms.Links(FakeCms.DrugPage, (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        Assert.Equal("held file", await _bench.QueryAsync<string>("SELECT status || ' ' || held_reason FROM release.release"));
        Assert.Empty(_bench.Archived);

        var yaml = Repository.Source("part-b-drugs").Replace("version: 5", "version: 6", StringComparison.Ordinal)
            .Replace("Drugs Not Payable Under Part B.*", "(Drugs Not Payable Under Part B|Drugs Without a Rebate Agreement).*", StringComparison.Ordinal);
        await using (var connection = await _bench.Database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync("SET ROLE ops_writer");
            await DefinitionStore.ApproveAsync(connection, await DefinitionStore.SaveEditAsync(connection, yaml, "ann"), "bob");
            await connection.ExecuteAsync("RESET ROLE");
        }

        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(October));
        Assert.Equal(["J0004"], await _bench.ListAsync<string>("SELECT code FROM ref.drug_not_payable"));
    }

    [Theory]
    [Trait("Req", "CPT-09")]
    [InlineData("{0}*")]
    [InlineData("{0}-{0}")]
    [InlineData("{0}X")]
    [InlineData("X{0}")]
    [InlineData("")]
    public async Task Row_of_an_unknown_kind_is_refused_and_nothing_is_kept(string form)
    {
        foreach (var code in new[] { string.Format(null, form, Files.LevelOneShape), Files.LevelOneShape[1..] })
        {
            Drugs("/files/zip/october.zip", $"J0001,d,1 MG,10.5,20\n{code},secret,secret,9.5,20\n");
            Cms.Links(FakeCms.DrugPage, (October, "/files/zip/october.zip"));
            await _bench.CheckAsync();
            Assert.StartsWith("held file", await _bench.QueryAsync<string>("SELECT status || ' ' || held_reason FROM release.release ORDER BY id DESC LIMIT 1"), StringComparison.Ordinal);
            Assert.Empty(_bench.Archived);
            Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM ref.rate_drug"));
        }
    }

    [Fact]
    [Trait("Req", "ING-06")]
    public async Task Value_the_database_cannot_hold_holds_one_release_until_it_is_replaced()
    {
        Drugs("/files/zip/july.zip", "J0001,d,1 MG,10.5,20\n", "Effective July 1, 2026 through September 30, 2026");
        Drugs("/files/zip/october.zip", "J0001,d,1\0MG,10.5,20\n");
        Cms.Links(FakeCms.DrugPage, ("July 2026 Medicare Part B Payment Limit Files", "/files/zip/july.zip"), (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        Assert.Equal("held file", await _bench.StatusAsync(October));
        Assert.Single(await _bench.InUseAsync());

        Drugs("/files/zip/october.zip", "J0001,d,1 MG,10.5,20\n");
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(October, 2));
    }

    [Theory]
    [Trait("Req", "ING-19")]
    [InlineData("10/20/2026", "2026-10-20")]
    [InlineData("10/05/2026", null)]
    public async Task Correction_has_the_publishers_date_if_it_changed(string shown, string? recorded)
    {
        void List(string date) => Cms.Page(FakeCms.DrugPage, $"<ul><li><a href=\"/files/zip/october.zip\">{October}</a> {date}</li></ul>");
        Drugs("/files/zip/october.zip", "J0001,d,1 MG,10.5,20\n");
        List("10/05/2026");
        await _bench.CheckAsync();
        Drugs("/files/zip/october.zip", "J0001,d,1 MG,11.5,20\n");
        List(shown);
        await _bench.CheckAsync();
        Assert.Equal(["2026-10-05", recorded], await _bench.ListAsync<string?>("SELECT publisher_date::text FROM release.release ORDER BY revision"));
    }

    [Fact]
    [Trait("Req", "ING-19")]
    public async Task Later_corrections_do_not_take_the_date_of_the_first_file()
    {
        Cms.Page(FakeCms.DrugPage, $"<ul><li><a href=\"/files/zip/october.zip\">{October}</a> 10/05/2026</li></ul>");
        foreach (var limit in new[] { "10.5", "10.6", "99" })
        {
            // The last waits for approval, so it is not in use yet.
            if (limit == "99")
            {
                await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
            }

            Drugs("/files/zip/october.zip", $"J0001,d,1 MG,{limit},20\n");
            await _bench.CheckAsync();
        }

        // Nor when the page is read again before the last one is in use.
        await _bench.CheckAsync();
        Assert.Equal("held approval", await _bench.StatusAsync(October, 3));
        Assert.Equal(["2026-10-05", null, null], await _bench.ListAsync<string?>("SELECT publisher_date::text FROM release.release ORDER BY revision"));
    }

    [Fact]
    [Trait("Req", "CPT-09")]
    [Trait("Req", "ING-21")]
    public async Task Withdrawn_license_and_moved_licensed_file_are_not_downloaded()
    {
        // The file turns out to be behind a license while it is being fetched.
        License("The terms.");
        Cms.Links(FakeCms.DrugPage, (October, "/files/zip/old.zip"));
        Cms.Before("https://www.cms.gov/files/zip/old.zip", () => Cms.Links(FakeCms.DrugPage, (October, LicenseLink)));
        Drugs("/files/zip/october.zip", "J0001,d,1 MG,10.5,20\n");
        await _bench.CheckAsync();
        Assert.Equal("held license", await _bench.StatusAsync(October));

        await AcceptAsync("The terms.");
        await _bench.ExecuteAsync("UPDATE ops.license_acceptance SET withdrawn_at = now()");
        await _bench.CheckAsync();
        Assert.Equal("held license", await _bench.StatusAsync(October));
        Assert.Equal(0, Cms.FilesSent);
    }

    [Fact]
    [Trait("Req", "CPT-09")]
    [Trait("Req", "ING-21")]
    public async Task License_page_file_waits_for_acceptance_of_the_text_it_shows()
    {
        Drugs("/files/zip/october.zip", $"J0001,d,1 MG,10.5,20\n{Files.LevelOneShape},d,1 MG,9.5,20\n");
        License("The terms.");
        Cms.Links(FakeCms.DrugPage, (October, LicenseLink));
        await _bench.CheckAsync();
        Assert.Equal("held license", await _bench.StatusAsync(October));
        Assert.Equal(0, Cms.FilesSent);

        // The text changed after it was accepted.
        await AcceptAsync("The terms.");
        License("The new terms.");
        await _bench.CheckAsync();
        Assert.Equal("held license", await _bench.StatusAsync(October));
        Assert.Equal(0, Cms.FilesSent);

        License("The terms.", "another button");
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(October));
        Assert.Equal([Files.LevelOneShape, "J0001"], await _bench.ListAsync<string>("SELECT code FROM ref.rate_drug ORDER BY code COLLATE \"C\""));
    }

    // CMS's page states a new copyright year every January. Nobody is asked again for that, or for it alone (ADR 0089).
    [Theory]
    [Trait("Req", "CPT-10")]
    [Trait("Req", "ING-21")]
    [InlineData("Codes copyright © 1995 - 2026 Synthetic Association. The terms.", true)]
    [InlineData("Codes copyright 2026 Synthetic Association. The terms.", false)]
    [InlineData("Codes copyright © 1995 - 2026 Synthetic Association. The new terms.", false)]
    [InlineData("Codes copyright © 1995 - 2025 Another Association. The terms.", false)]
    public Task A_new_copyright_year_alone_keeps_the_acceptance(string shown, bool kept) =>
        KeepsAsync("Codes copyright © 1995 - 2025 Synthetic Association. The terms.", shown, kept);

    // "(c)" also labels a clause, so only the word or the sign starts a copyright notice.
    [Theory]
    [Trait("Req", "CPT-10")]
    [InlineData("Codes copyright (c) 2025 Synthetic Association. The terms.", "Codes copyright (c) 2026 Synthetic Association. The terms.", true)]
    [InlineData("The terms: (a) use, (b) notice, (c) 2025 pages at most.", "The terms: (a) use, (b) notice, (c) 2026 pages at most.", false)]
    public Task A_year_after_a_clause_label_is_a_term(string accepted, string shown, bool kept) => KeepsAsync(accepted, shown, kept);

    private async Task KeepsAsync(string accepted, string shown, bool kept)
    {
        Drugs("/files/zip/october.zip", $"J0001,d,1 MG,10.5,20\n{Files.LevelOneShape},d,1 MG,9.5,20\n");
        Cms.Links(FakeCms.DrugPage, (October, LicenseLink));
        License(accepted);
        await _bench.CheckAsync();
        await AcceptAsync(accepted);

        License(shown);
        await _bench.CheckAsync();
        await _bench.CheckAsync();
        Assert.Equal(kept ? "published" : "held license", await _bench.StatusAsync(October));
        Assert.Equal(
            kept ? ["ama t t"] : [],
            await _bench.ListAsync<string>(
                """
                SELECT concat_ws(' ', e.subject, e.old_value ->> 'license' = a.text_sha256, e.new_value ->> 'license' <> a.text_sha256)
                FROM ops.audit_entry e CROSS JOIN ops.license_acceptance a WHERE e.action LIKE 'keep license acceptance%'
                """));
    }

    [Theory]
    [Trait("Req", "CPT-02")]
    [Trait("Req", "CPT-03")]
    [Trait("Req", "CPT-04")]
    [InlineData("download", true)]
    [InlineData("none", false)]
    [InlineData("upload", true)]
    public async Task An_accepted_license_keeps_level_one_rows_in_download_and_upload_modes(string mode, bool kept)
    {
        Drugs("/files/zip/october.zip", $"J0001,d,1 MG,10.5,20\n{Files.LevelOneShape},d,1 MG,9.5,20\n");
        License("The terms.");
        Cms.Links(FakeCms.DrugPage, (October, LicenseLink));
        await AcceptAsync("The terms.", mode);
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(October));
        Assert.Equal(kept ? [Files.LevelOneShape, "J0001"] : ["J0001"], await _bench.ListAsync<string>("SELECT code FROM ref.rate_drug ORDER BY code COLLATE \"C\""));

        // The text the Admin accepted is kept as the page showed it.
        Assert.Equal(["The terms."], await _bench.ListAsync<string>("SELECT body FROM release.license_text"));
    }

    [Fact]
    [Trait("Req", "CPT-06")]
    [Trait("Req", "CPT-09")]
    public async Task Removing_cpt_content_deletes_level_one_rows_and_licensed_originals_and_keeps_the_filtered_copy()
    {
        Drugs("/files/zip/october.zip", $"J0001,d,1 MG,10.5,20\n{Files.LevelOneShape},d,1 MG,9.5,20\n");
        License("The terms.");
        Cms.Links(FakeCms.DrugPage, (October, LicenseLink));
        await AcceptAsync("The terms.");
        await _bench.CheckAsync();
        var (original, filtered) = await _bench.QueryAsync<(string, string?)>("SELECT sha256, filtered_sha256 FROM release.artifact");
        Assert.NotNull(filtered);
        Assert.Contains(_bench.Archived, f => f.EndsWith(original, StringComparison.Ordinal));

        // The filtered copy beside the licensed original does not make pricing take the loaded Level I rows as filtered.
        Assert.Empty(await WithoutLevelOneAsync());
        var bundles = await _bench.QueryAsync<long>("SELECT count(*) FROM release.bundle");

        Assert.False(await _bench.Ingestor.RemoveCptContentAsync(TestContext.Current.CancellationToken));
        await _bench.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by) VALUES ('admin')");
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(TestContext.Current.CancellationToken));

        Assert.Equal(["J0001"], await _bench.ListAsync<string>("SELECT code FROM ref.rate_drug"));
        Assert.DoesNotContain(_bench.Archived, f => f.EndsWith(original, StringComparison.Ordinal));
        Assert.Contains(_bench.Archived, f => f.EndsWith(filtered, StringComparison.Ordinal));
        Assert.Equal(bundles + 1, await _bench.QueryAsync<long>("SELECT count(*) FROM release.bundle"));
        Assert.Equal("Deleted 1 Level I rows and 1 archived original files.", await _bench.QueryAsync<string>("SELECT detail FROM release.cpt_removal_outcome"));
        Assert.Single(await WithoutLevelOneAsync());
        Assert.False(await _bench.Ingestor.RemoveCptContentAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "ING-22")]
    public async Task Change_in_the_middle_of_a_quarter_keeps_its_own_dates()
    {
        Drugs("/files/zip/october.zip", "J0001,d,1 MG,10.5,20\n");
        Drugs("/files/zip/november.zip", "J0001,d,1 MG,11.5,20\n", "Effective November 15, 2026 through December 31, 2026");
        Cms.Links(FakeCms.DrugPage, (Revised, "/files/zip/november.zip"), (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        Assert.Equal([October, Revised], (await _bench.InUseAsync()).Order(StringComparer.Ordinal));
        Assert.Equal([10.5m], await _bench.PricesAsync("rate_drug", "payment_limit", "J0001", "2026-11-14"));
        Assert.Equal([11.5m], await _bench.PricesAsync("rate_drug", "payment_limit", "J0001", "2026-11-15"));
        Assert.Equal("[2026-11-15,2027-01-01)", await _bench.QueryAsync<string>("SELECT service_dates::text FROM release.release WHERE name = @Revised", new { Revised }));
    }

    [Fact]
    [Trait("Req", "ING-22")]
    public async Task Correction_to_a_release_since_replaced_waits_for_an_admin_and_takes_back_no_dates()
    {
        Drugs("/files/zip/october.zip", "J0001,d,1 MG,10.5,20\n");
        Drugs("/files/zip/november.zip", "J0001,d,1 MG,11.5,20\n", "Effective November 15, 2026 through December 31, 2026");
        Cms.Links(FakeCms.DrugPage, (Revised, "/files/zip/november.zip"), (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        Drugs("/files/zip/october.zip", "J0001,d,1 MG,10.6,20\n");
        await _bench.CheckAsync();
        Assert.Equal("held validation", await _bench.StatusAsync(October, 2));

        var sha256 = await _bench.QueryAsync<string>("SELECT a.sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id WHERE r.revision = 2");
        Assert.Equal("Done.", await _bench.CommandAsync("approve", October, sha256, revision: 2));
        Assert.Equal([10.6m], await _bench.PricesAsync("rate_drug", "payment_limit", "J0001", "2026-11-14"));
        Assert.Equal([11.5m], await _bench.PricesAsync("rate_drug", "payment_limit", "J0001", "2026-11-15"));
    }

    [Fact]
    [Trait("Req", "ING-22")]
    public async Task Correction_to_the_later_release_replaces_it()
    {
        Drugs("/files/zip/october.zip", "J0001,d,1 MG,10.5,20\n");
        Drugs("/files/zip/november.zip", "J0001,d,1 MG,11.5,20\n", "Effective November 15, 2026 through December 31, 2026");
        Cms.Links(FakeCms.DrugPage, (Revised, "/files/zip/november.zip"), (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        Drugs("/files/zip/november.zip", "J0001,d,1 MG,11.6,20\n", "Effective November 15, 2026 through December 31, 2026");
        await _bench.CheckAsync();
        Assert.Equal([10.5m], await _bench.PricesAsync("rate_drug", "payment_limit", "J0001", "2026-11-14"));
        Assert.Equal([11.6m], await _bench.PricesAsync("rate_drug", "payment_limit", "J0001", "2026-11-15"));
    }

    [Fact]
    [Trait("Req", "ING-22")]
    public async Task Release_loaded_late_takes_only_the_dates_left()
    {
        Cms.Fail("https://www.cms.gov/files/zip/october.zip", System.Net.HttpStatusCode.Forbidden);
        Drugs("/files/zip/november.zip", "J0001,d,1 MG,11.5,20\n", "Effective November 15, 2026 through December 31, 2026");
        Cms.Links(FakeCms.DrugPage, (Revised, "/files/zip/november.zip"), (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        Drugs("/files/zip/october.zip", "J0001,d,1 MG,10.5,20\n");
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(October));
        Assert.Equal([10.5m], await _bench.PricesAsync("rate_drug", "payment_limit", "J0001", "2026-11-14"));
        Assert.Equal([11.5m], await _bench.PricesAsync("rate_drug", "payment_limit", "J0001", "2026-11-15"));
    }

    [Fact]
    [Trait("Req", "ING-22")]
    public async Task Correction_for_the_same_dates_replaces_the_original()
    {
        Drugs("/files/zip/october.zip", "J0001,d,1 MG,10.5,20\n");
        Drugs("/files/zip/revised.zip", "J0001,d,1 MG,11.5,20\n");
        Cms.Links(FakeCms.DrugPage, (Revised, "/files/zip/revised.zip"), (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        Assert.Equal([Revised], await _bench.InUseAsync());
        Assert.Equal("published", await _bench.StatusAsync(October));
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public async Task Dates_that_cross_another_release_wait_for_an_admin()
    {
        Drugs("/files/zip/october.zip", "J0001,d,1 MG,10.5,20\n");
        Drugs("/files/zip/odd.zip", "J0001,d,1 MG,11.5,20\n", "Effective December 1, 2026 through January 31, 2027");
        Cms.Links(FakeCms.DrugPage, (Revised, "/files/zip/odd.zip"), (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        Assert.Equal("held validation", await _bench.StatusAsync(Revised));
    }

    [Fact]
    [Trait("Req", "ING-13")]
    public async Task Drug_prices_may_move_as_much_as_they_have_before()
    {
        string Rows(int high) => string.Concat(Enumerable.Range(1, 100).Select(i => $"J{i:0000},d,1 MG,{(i <= high ? 30 : 10)},20\n"));
        Drugs("/files/zip/july.zip", Rows(0), "Effective July 1, 2026 through September 30, 2026");
        Drugs("/files/zip/october.zip", Rows(4));
        Cms.Links(FakeCms.DrugPage, (October, "/files/zip/october.zip"), ("July 2026 Medicare Part B Payment Limit Files", "/files/zip/july.zip"));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(October));
        Assert.Equal("info", await ExtremeAsync(1));

        Drugs("/files/zip/october.zip", Rows(5));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(October, 2));
        Assert.Equal("info", await ExtremeAsync(2));

        // With the default bounds, any amount that moves by more than a factor of 2 is critical; the release is published all the same.
        await _bench.SetAsync(new IngestionSettings { Datasets = new Dictionary<string, DatasetSettings> { ["part-b-drugs"] = new() { Bounds = new PublicationBounds() } } });
        Drugs("/files/zip/october.zip", Rows(1));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(October, 3));
        Assert.Equal("critical", await ExtremeAsync(3));

        Task<string> ExtremeAsync(int revision) =>
            _bench.QueryAsync<string>(
                """
                SELECT v.severity FROM release.validation_result v JOIN release.release r ON r.id = v.release_id
                WHERE r.name = @October AND r.revision = @revision AND v.check_name = 'rate_drug: extreme amounts'
                """,
                new { October, revision });
    }

    [Fact]
    [Trait("Req", "GEO-01")]
    [Trait("Req", "ING-22")]
    public async Task Current_zip_file_is_dated_by_its_rows_not_its_link()
    {
        Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow(quarter: "20271")));
        Cms.Links(FakeCms.ZipPage, (CurrentZip, "/files/zip/zip.zip"));
        _bench.Time.Advance(TimeSpan.FromDays(60));
        await _bench.CheckAsync();
        Assert.Equal("[2027-01-01,2027-04-01)", await _bench.QueryAsync<string>("SELECT service_dates::text FROM release.release"));
        Assert.Equal([CurrentZip], await _bench.InUseAsync());
    }

    [Fact]
    [Trait("Req", "GEO-01")]
    public async Task Newer_zip_file_prices_its_whole_year_so_far()
    {
        const string First = "Zip Code to Carrier Locality File - Updated 02/19/2026 (ZIP)";
        const string Second = "Zip Code to Carrier Locality File - Updated 05/19/2026 (ZIP)";
        Cms.File("/files/zip/first.zip", Files.Zips(1_000_000, Files.ZipRow(quarter: "20261")));
        Cms.Links(FakeCms.ZipPage, (First, "/files/zip/first.zip"));
        await _bench.CheckAsync();
        Cms.File("/files/zip/second.zip", Files.Zips(1_000_000, Files.ZipRow(quarter: "20262")));
        Cms.Links(FakeCms.ZipPage, (Second, "/files/zip/second.zip"));
        await _bench.CheckAsync();
        Assert.Equal([Second], await _bench.InUseAsync());
        Assert.Equal("{[2026-01-01,2026-07-01)}", await _bench.QueryAsync<string>("SELECT serves::text FROM release.active_releases()"));
    }

    [Theory]
    [Trait("Req", "GEO-01")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Past_year_is_priced_with_its_end_of_year_file(bool foundTogether)
    {
        const string Current = "Zip Code to Carrier Locality File - Updated 12/01/2026 (ZIP)";
        const string YearEnd = "2026 End of Year Zip Code File (ZIP)";
        Cms.File("/files/zip/current.zip", Files.Zips(1_000_000, Files.ZipRow(quarter: "20264")));
        Cms.File("/files/zip/end.zip", Files.Zips(1_000_000, Files.ZipRow("R", "20264")));
        if (!foundTogether)
        {
            Cms.Links(FakeCms.ZipPage, (YearEnd, "/files/zip/end.zip"));
            await _bench.CheckAsync();
        }

        Cms.Links(FakeCms.ZipPage, (Current, "/files/zip/current.zip"), (YearEnd, "/files/zip/end.zip"));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Current));
        Assert.Equal([YearEnd], await _bench.InUseAsync());
    }

    [Fact]
    [Trait("Req", "GEO-01")]
    public async Task Year_end_zip_file_that_holds_another_year_is_held()
    {
        const string Name = "2026 End of Year Zip Code File (ZIP)";
        Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow(quarter: "20254")));
        Cms.Links(FakeCms.ZipPage, (Name, "/files/zip/zip.zip"));
        await _bench.CheckAsync();
        Assert.Equal("held file", await _bench.StatusAsync(Name));
    }

    [Fact]
    [Trait("Req", "CPT-11")]
    public async Task Dental_rows_load_only_under_the_ADA_license_and_withdrawing_it_removes_them_with_the_copy_that_kept_them()
    {
        const string Rows = "SELECT code FROM ref.rate_drug WHERE release_id IN (SELECT id FROM release.active_releases()) ORDER BY code COLLATE \"C\"";
        const string Latest = "SELECT dental_rows, filtered_dental, dental_published, filtered_sha256 FROM release.artifact ORDER BY retrieved_at DESC LIMIT 1";
        Drugs("/files/zip/october.zip", $"J0001,d,1 MG,10.5,20\n{Dental},d,1 MG,9.5,20\n");
        License("The terms.");
        Cms.Links(FakeCms.DrugPage, (October, LicenseLink));
        await AcceptAsync("The terms.", "none");
        await _bench.CheckAsync();

        // Without the ADA license the dental row is counted, and neither loaded nor kept in the archived copy.
        Assert.Equal(["J0001"], await _bench.ListAsync<string>(Rows));
        var before = await _bench.QueryAsync<(int?, bool, bool, string?)>(Latest);
        Assert.Equal((1, false, false), (before.Item1, before.Item2, before.Item3));

        // Accepted: the next check of the licensed datasets loads the file again with it.
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @Sha256, 'x', 'admin');
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'licenses');
            """,
            new { DentalNotice.Sha256 });
        await _bench.Ingestor.CheckLicensedAsync(Cancel);
        Assert.Equal([Dental, "J0001"], await _bench.ListAsync<string>(Rows));
        var kept = await _bench.QueryAsync<(int?, bool, bool, string?)>(Latest);
        Assert.Equal((1, true, true), (kept.Item1, kept.Item2, kept.Item3));
        Assert.Contains(_bench.Archived, f => f.EndsWith(kept.Item4!, StringComparison.Ordinal));

        // A CMS passage with a dental code was embedded under the license, beside one without.
        await _bench.ExecuteAsync(
            """
            INSERT INTO release.document (id, title) VALUES ('synthetic-manual', 'Synthetic manual');
            INSERT INTO release.document_version (id, document_id, url, sha256, byte_length, retrieved_at, terms_id, list_version, level_one)
            VALUES ('00000000-0000-7000-8000-000000000091', 'synthetic-manual', 'https://www.cms.gov/synthetic.pdf', repeat('c', 64), 10, now(),
              (SELECT id FROM release.terms LIMIT 1), 1, 'absent');
            INSERT INTO search.document_chunk (version_id, ordinal, first_page, last_page, level_one, text) VALUES
              ('00000000-0000-7000-8000-000000000091', 1, 1, 1, 'absent', 'Synthetic passage about ' || @Dental),
              ('00000000-0000-7000-8000-000000000091', 2, 2, 2, 'absent', 'Synthetic passage about canes');
            INSERT INTO search.embedding_index (id, deployment, model, dimensions, state, created_at)
            VALUES ('00000000-0000-7000-8000-000000000092', 'synthetic', 'synthetic', 1536, 'active', now());
            INSERT INTO search.chunk_embedding (index_id, version_id, ordinal, embedding)
            SELECT '00000000-0000-7000-8000-000000000092', '00000000-0000-7000-8000-000000000091', o, array_fill(0.1::real, ARRAY[1536])::vector
            FROM generate_series(1, 2) o;
            INSERT INTO search.licensed_code_embedding (index_id, code, text_sha256, embedding)
            VALUES ('00000000-0000-7000-8000-000000000092', @Dental, repeat('d', 64), array_fill(0.1::real, ARRAY[1536])::halfvec);
            """,
            new { Dental });

        // Withdrawn: the rows go from every release, and so does the copy that kept them; the rest stays.
        await _bench.ExecuteAsync(
            """
            UPDATE ops.license_acceptance SET withdrawn_at = now() WHERE license = 'ada';
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'dental');
            """);
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(Cancel));
        Assert.Equal(["J0001"], await _bench.ListAsync<string>(Rows));
        Assert.Equal(0, await _bench.QueryAsync<long>("SELECT count(*) FROM ref.rate_drug WHERE code = @Dental", new { Dental }));
        Assert.DoesNotContain(_bench.Archived, f => f.EndsWith(kept.Item4!, StringComparison.Ordinal));
        Assert.Equal((false, false), await _bench.QueryAsync<(bool, bool)>("SELECT bool_or(filtered_dental), bool_or(dental_published) FROM release.artifact"));
        Assert.Equal([2], await _bench.ListAsync<int>("SELECT ordinal FROM search.chunk_embedding"));
        Assert.Equal(0, await _bench.QueryAsync<long>("SELECT count(*) FROM search.licensed_code_embedding"));
        Assert.StartsWith("Deleted 1 dental rows", await _bench.QueryAsync<string>(
            "SELECT o.detail FROM release.cpt_removal_outcome o JOIN ops.cpt_removal r ON r.id = o.removal_id WHERE r.scope = 'dental'"), StringComparison.Ordinal);

        // The published release gets its archived copy back at the next check, without its dental row, once.
        await _bench.CheckAsync();
        var restored = await _bench.QueryAsync<(int?, bool, bool, string?)>(Latest);
        Assert.Equal((1, false, false), (restored.Item1, restored.Item2, restored.Item3));
        Assert.Contains(_bench.Archived, f => f.EndsWith(restored.Item4!, StringComparison.Ordinal));
        Assert.Equal(["J0001"], await _bench.ListAsync<string>(Rows));
        var revisions = await _bench.QueryAsync<long>("SELECT count(*) FROM release.release");
        await _bench.CheckAsync();
        Assert.Equal(revisions, await _bench.QueryAsync<long>("SELECT count(*) FROM release.release"));
    }

    [Fact]
    [Trait("Req", "CPT-11")]
    public async Task A_held_release_is_left_for_its_Admin_when_the_ADA_license_changes()
    {
        await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
        Drugs("/files/zip/october.zip", $"J0001,d,1 MG,10.5,20\n{Dental},d,1 MG,9.5,20\n");
        License("The terms.");
        Cms.Links(FakeCms.DrugPage, (October, LicenseLink));
        await AcceptAsync("The terms.", "none");
        await _bench.CheckAsync();
        Assert.Equal("held approval", await _bench.StatusAsync(October));
        var revisions = await _bench.QueryAsync<long>("SELECT count(*) FROM release.release");

        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @Sha256, 'x', 'admin');
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'licenses');
            """,
            new { DentalNotice.Sha256 });
        await _bench.Ingestor.CheckLicensedAsync(Cancel);
        await _bench.CheckAsync();
        Assert.Equal("held approval", await _bench.StatusAsync(October));
        Assert.Equal(revisions, await _bench.QueryAsync<long>("SELECT count(*) FROM release.release"));
    }

    [Fact]
    [Trait("Req", "CPT-11")]
    public async Task A_dental_removal_asked_for_before_the_ADA_license_is_accepted_again_removes_nothing()
    {
        Drugs("/files/zip/october.zip", $"J0001,d,1 MG,10.5,20\n{Dental},d,1 MG,9.5,20\n");
        License("The terms.");
        Cms.Links(FakeCms.DrugPage, (October, LicenseLink));
        await AcceptAsync("The terms.", "none");
        await _bench.ExecuteAsync(
            "INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @Sha256, 'x', 'admin')",
            new { DentalNotice.Sha256 });
        await _bench.CheckAsync();
        Assert.Equal(1, await _bench.QueryAsync<long>("SELECT count(*) FROM ref.rate_drug WHERE code = @Dental", new { Dental }));

        await _bench.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'dental')");
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(Cancel));
        Assert.Equal(1, await _bench.QueryAsync<long>("SELECT count(*) FROM ref.rate_drug WHERE code = @Dental", new { Dental }));
        Assert.Equal("The ADA license was accepted again; nothing was removed.", await _bench.QueryAsync<string>("SELECT detail FROM release.cpt_removal_outcome"));
    }

    [Fact]
    [Trait("Req", "CPT-06")]
    [Trait("Req", "CPT-11")]
    public async Task Removals_read_every_code_column_and_never_a_text_column_with_a_similar_name()
    {
        Drugs("/files/zip/october.zip", "J0001,d,1 MG,10.5,20\n");
        License("The terms.");
        Cms.Links(FakeCms.DrugPage, (October, LicenseLink));
        await AcceptAsync("The terms.", "none");
        await _bench.CheckAsync();
        var (release, artifact) = await _bench.QueryAsync<(Guid, Guid)>("SELECT release_id, id FROM release.artifact");

        // Pairs of coding edits: a Level I or dental code in either column makes the row licensed content; the modifier
        // indicator (0, 1 or 9) is not a modifier.
        foreach (var (row, one, two, indicator) in new[] { (1, "J0001", Files.LevelOneShape, "1"), (2, Dental, "J0001", "1"), (3, "J0001", "J0002", "1"), (4, "J0001", "J0002", "9") })
        {
            await _bench.ExecuteAsync(
                """
                INSERT INTO ref.edit_ptp_series (dataset_id, part) VALUES ('part-b-drugs', '') ON CONFLICT DO NOTHING;
                INSERT INTO ref.edit_ptp_list (release_id, series_id, number, service_dates, artifact_id, source_member)
                  SELECT @release, id, 1, '[2026-10-01,2027-01-01)', @artifact, 'm' FROM ref.edit_ptp_series ON CONFLICT DO NOTHING;
                INSERT INTO ref.edit_ptp_terms (effective, modifier_indicator, rationale, not_applicable) VALUES ('2026-10-01', @indicator, 'r', '{}') ON CONFLICT DO NOTHING;
                INSERT INTO ref.edit_ptp_pair (series_id, terms_id, listed_from, source_row, column_one, column_two)
                  SELECT s.id, t.id, 1, @row, @one, @two FROM ref.edit_ptp_series s, ref.edit_ptp_terms t WHERE t.modifier_indicator = @indicator;
                """,
                new { release, artifact, one, two, indicator, row });
        }

        await _bench.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by) VALUES ('admin'); INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'dental')");
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(Cancel));
        Assert.Equal([3, 4], await _bench.ListAsync<int>("SELECT source_row FROM ref.edit_ptp ORDER BY source_row"));
    }

    private static readonly string Dental = "D" + new string('0', 3) + "1";

    private void Drugs(string path, string rows, string dates = "Effective October 1, 2026 through December 31, 2026") =>
        Cms.File(path, Files.DrugRelease(Files.Drugs(rows, dates: dates)));

    private void License(string text, string button = "Accept") =>
        Cms.Page("https://www.cms.gov" + LicenseLink, $"<h1>{text}</h1><form action=\"/files/zip/october.zip\"><button>{button}</button></form>");

    // The releases whose Level I rows pricing lacks, as the pricing role reads them (ENG-08).
    private async Task<IReadOnlySet<Guid>> WithoutLevelOneAsync()
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench.Database.ConnectionString) { Options = "-c role=app_reader" });
        await using var connection = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return (await PricingData.ReadAsync(connection, await Catalog.BundledReleases.PublishedByAsync(connection, DateOnly.MaxValue))).WithoutLevelOne;
    }

    /// <summary>An Admin accepts the text and chooses the CPT content mode (CPT-01 to CPT-04).</summary>
    private Task AcceptAsync(string text, string mode = "download") =>
        _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', @mode), 'admin')
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            """,
            new { sha = PageText.Sha256(text), mode });
}
