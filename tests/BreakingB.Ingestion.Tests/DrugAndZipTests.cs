using System.IO.Compression;
using BreakingB.Admin;
using BreakingB.Ingestion.Download;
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
        using var reader = new StreamReader(await Assert.Single(zip.Entries).OpenAsync(Cancel));
        var text = await reader.ReadToEndAsync(Cancel);
        Assert.Contains("J0001", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Files.LevelOneShape, text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "CPT-07")]
    [Trait("Req", "CPT-09")]
    public async Task Layout_diff_shows_no_level_one_sample()
    {
        Cms.File("/files/zip/october.zip", Files.Release(Files.DrugMember, Files.Drugs(
            $"{Files.LevelOneShape},d,1 MG,9.5,20,,,,,,,secret\nJ0001,d,1 MG,10.5,20,,,,,,,shown\n", Files.DrugHeader.Replace("Notes,,", "Notes,New", StringComparison.Ordinal))));
        Cms.Links(FakeCms.DrugPage, (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        Assert.Equal("held layout", await _bench.StatusAsync(October));
        Assert.Equal("[\"shown\"]", await _bench.QueryAsync<string>("SELECT diff->'samples'->>'New' FROM release.layout_diff"));
        Assert.Empty(_bench.Archived);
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

    [Fact]
    [Trait("Req", "ING-22")]
    public async Task Change_in_the_middle_of_a_quarter_keeps_its_own_dates()
    {
        Drugs("/files/zip/october.zip", "J0001,d,1 MG,10.5,20\n");
        Drugs("/files/zip/november.zip", "J0001,d,1 MG,11.5,20\n", "Effective November 15, 2026 through December 31, 2026");
        Cms.Links(FakeCms.DrugPage, (Revised, "/files/zip/november.zip"), (October, "/files/zip/october.zip"));
        await _bench.CheckAsync();
        Assert.Equal([October, Revised], (await _bench.InUseAsync()).Order(StringComparer.Ordinal));
        Assert.Equal("[2026-11-15,2027-01-01)", await _bench.QueryAsync<string>("SELECT service_dates::text FROM release.release WHERE name = @Revised", new { Revised }));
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

        Drugs("/files/zip/october.zip", Rows(5));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(October, 2));
        await _bench.SetAsync(new IngestionSettings { Datasets = new Dictionary<string, DatasetSettings> { ["part-b-drugs"] = new() { Bounds = new PublicationBounds() } } });
        Drugs("/files/zip/october.zip", Rows(1));
        await _bench.CheckAsync();
        Assert.Equal("held validation", await _bench.StatusAsync(October, 3));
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
    public async Task Year_end_zip_file_that_holds_another_year_is_held()
    {
        const string Name = "2026 End of Year Zip Code File (ZIP)";
        Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow(quarter: "20254")));
        Cms.Links(FakeCms.ZipPage, (Name, "/files/zip/zip.zip"));
        await _bench.CheckAsync();
        Assert.Equal("held file", await _bench.StatusAsync(Name));
    }

    private void Drugs(string path, string rows, string dates = "Effective October 1, 2026 through December 31, 2026") =>
        Cms.File(path, Files.Release(Files.DrugMember, Files.Drugs(rows, dates: dates)));

    private void License(string text, string button = "Accept") =>
        Cms.Page("https://www.cms.gov" + LicenseLink, $"<h1>{text}</h1><form action=\"/files/zip/october.zip\"><button>{button}</button></form>");

    private Task AcceptAsync(string text) =>
        _bench.ExecuteAsync(
            "INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin')", new { sha = PageText.Sha256(text) });
}
