using System.Globalization;
using System.IO.Compression;
using System.Text;
using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Storage;
using BreakingB.Pricing;
using Npgsql;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// CMS's yearly vaccine administration rates through the pipeline, read for pricing (PS-VAX): the layouts of its 2026 and
/// 2027 files, with made-up localities and amounts, and a made-up string in the Level I shape for the COVID-19 code.
/// </summary>
public sealed class VaccineAdministrationTests : IAsyncLifetime
{
    public const string Page = "https://www.cms.gov/medicare/payment/part-b-drugs/vaccine-pricing";
    public const string Link = "2027 Geographically-Adjusted Payment Rates for Influenza, Pneumococcal, Hepatitis B & In-Home Additional Payment (ZIP) [For claims with dates of service 1/1/2027 - 12/31/2027]";
    public const string CovidLink = "2027 Geographically-Adjusted Payment Rates for COVID-19 Vaccine Administration & In Home Additional Payment (ZIP)";
    public const string License = "https://www.cms.gov/license/ama?file=/files/zip/covid.zip";
    private const string Covid2026 = "2026 Geographically-Adjusted Payment Rates for COVID-19 Vaccine Administration & In-Home Additional Payment (ZIP)";
    private const string License2026 = "https://www.cms.gov/license/ama?file=/files/zip/covid26.zip";
    private const string Title = "GEOGRAPHICALLY-ADJUSTED PAYMENT AMOUNTS";
    private const string Columns = "Medicare Administrative Contractor (MAC),State,Locality Number,Locality Name";

    private Bench _bench = null!;

    // National amounts of 30 and 40 (synthetic), times each locality's factor.
    public static byte[] Rates(string rows = "CONTR,XX,01,SOMEWHERE*,0.950,$28.50 ,$28.50 ,$28.50 ,$38.00 ,,\nCONTR,XX,02,ELSEWHERE,1.100,$33.00 ,$33.00 ,$33.00 ,$44.00 ,,\n", string codes = "\"G0008\n\",\"G0009\n\",\"G0010\n\",\"M0201\n\"", string national = "$30.00 , $30.00 , $30.00 , $40.00 ") =>
        Files.Zip(
            ("2027_Geo_Adj.xlsx", [1]),
            ("Section 508 version of 2027_Geo_Adj_Admin_Payment_Rates.csv", Encoding.UTF8.GetBytes(
                $"\"2027 {Title}\n& IN-HOME ADDITIONAL PAYMENT \",,,,,,,,,,\nEffective for Claims with Dates of Service 01/01/2027 - 12/31/2027,,,,,,,,,,\n{Columns},2027 GAF (with 1.0 Work Floor),{codes},,\n,,,,, {national},,\n{rows},,,,,,,,,,\nMAC Assignments as of 12/1/2026,,,,,,,,,,\n\"Note:  The work GPCI floor\",,,,,,,,,,\n")),
            ("padding", new byte[10_000]));

    public static byte[] Covid() =>
        Rates("CONTR,XX,01,SOMEWHERE*,0.950,$38.00 ,$47.50 ,,\nCONTR,XX,02,ELSEWHERE,1.100,$44.00 ,$55.00 ,,\n", $"\"M0201\n\",\"{Files.LevelOneShape}\n\"", "$40.00 , $50.00 ");

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("covid-vaccine-administration", "vaccine-administration", "zip-locality");
        _bench.Cms.Links(FakeCms.ZipPage, (LocationTests.ZipLink, "/files/zip/zip.zip"));
        _bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow(), Files.ZipRow().Replace("ZIPCDCONTR01", "ZIPCECONTR02", StringComparison.Ordinal)));
        // As published, the page lists each year's files twice, and other years' beside them.
        _bench.Cms.Links(
            Page,
            (Link, "/files/zip/flu.zip"),
            (CovidLink, "/files/zip/covid.zip"),
            (CovidLink.Replace("In Home", "In-Home", StringComparison.Ordinal), "/files/zip/covid.zip"),
            (Covid2026, "/files/zip/covid26.zip"),
            (Link.Replace("2027", "2025", StringComparison.Ordinal), "/files/zip/flu25.zip"));
        _bench.Cms.File("/files/zip/flu.zip", Rates());
        _bench.Cms.File("/files/zip/covid.zip", Covid());
        _bench.Cms.File("/files/zip/covid26.zip", Files.Zip(
            ("2026_Geo_Adj.xlsx", [1]),
            ("508 compliant version of 2026_Geo_Adj_Payment_Rates.xlsx", Files.Workbook(
                [$"2026 {Title}"],
                ["Effective for Claims with Dates of Service 1/1/2026 - 12/31/2026"],
                [.. Columns.Split(','), "2026 GAF", "M0201", Files.LevelOneShape],
                ["", "", "", "", "", "39", "49"],
                ["CONTR", "XX", "01", "SOMEWHERE", "0.9", "35.1", "44.1"],
                ["CONTR", "XX", "02", "ELSEWHERE", "1.1", "42.9", "53.9"])),
            ("padding", new byte[10_000])));
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "ING-04")]
    [Trait("Rule", "vaccine-administration.rate")]
    public async Task A_years_rates_load_by_locality_without_the_national_row()
    {
        await _bench.CheckAsync();
        Assert.Equal(
            ["01|G0008|0.950|28.50", "01|G0009|0.950|28.50", "01|G0010|0.950|28.50", "01|M0201|0.950|38.00", "02|G0008|1.100|33.00", "02|G0009|1.100|33.00", "02|G0010|1.100|33.00", "02|M0201|1.100|44.00"],
            await _bench.ListAsync<string>("SELECT concat_ws('|', locality, code, gaf, rate) FROM ref.rate_vaccine_administration ORDER BY locality, code"));
        Assert.Equal("Every one of 8 rates fits one national amount for its code times the locality's geographic adjustment factor.", await _bench.QueryAsync<string>(
            "SELECT detail FROM release.validation_result WHERE check_name = 'rate_vaccine_administration: formula'"));

        var snapshot = await SnapshotAsync();
        var release = Assert.Single(snapshot.VaccineAdministration.Releases);
        Assert.Equal([new DateRange(new(2027, 1, 1), new(2028, 1, 1))], release.Serves);
        var rate = release.Data.Find(new Place("XX", "CONTR", "02", "urban"), "G0009");
        Assert.Equal((33m, 1.1m), (rate!.Rate, rate.Factor));
        Assert.Empty(snapshot.CovidVaccineAdministration.Releases);
    }

    [Fact]
    [Trait("Req", "CPT-09")]
    [Trait("Req", "ING-20")]
    [Trait("Rule", "vaccine-administration.rate")]
    public async Task The_covid_rates_wait_for_the_license_and_leave_their_level_one_code_nowhere_else()
    {
        _bench.Cms.Page(License, "<h1>The terms.</h1>");
        _bench.Cms.Page(License2026, "<h1>The terms.</h1>");
        await _bench.CheckAsync();
        Assert.Equal(["held license", "held license"], await _bench.ListAsync<string>("SELECT concat_ws(' ', status, held_reason) FROM release.release WHERE dataset_id = 'covid-vaccine-administration'"));

        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            """,
            new { sha = PageText.Sha256("The terms.") });
        await _bench.CheckAsync();

        Assert.Empty(await _bench.NoticesAsync());
        // 2026 from the workbook, for want of a CSV; the home payment is the other dataset's.
        var releases = (await SnapshotAsync()).CovidVaccineAdministration;
        var place = new Place("XX", "CONTR", "01", "urban");
        Assert.Equal(44.1m, releases.On(new(2026, 6, 1))!.Data.Find(place, Files.LevelOneShape)!.Rate);
        Assert.Equal(47.5m, releases.On(new(2027, 6, 1))!.Data.Find(place, Files.LevelOneShape)!.Rate);
        Assert.All(releases.Releases, r => Assert.Equal([Files.LevelOneShape], r.Data.Codes));

        // The column is named after the code, so neither the record of where each value was nor the filtered copy says it.
        Assert.Empty(await _bench.ListAsync<string>($"SELECT to_jsonb(f)::text FROM release.source_field f WHERE to_jsonb(f)::text LIKE '%{Files.LevelOneShape}%'"));
        foreach (var sha in await _bench.ListAsync<string>("SELECT filtered_sha256 FROM release.artifact WHERE filtered_sha256 IS NOT NULL"))
        {
            await using var copy = await ZipFile.OpenReadAsync(Assert.Single(_bench.Archived, f => f.EndsWith(sha, StringComparison.Ordinal)), TestContext.Current.CancellationToken);
            foreach (var entry in copy.Entries)
            {
                using var reader = new StreamReader(await entry.OpenAsync(TestContext.Current.CancellationToken));
                Assert.DoesNotContain(Files.LevelOneShape, await reader.ReadToEndAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
            }
        }

        // Once an Admin removes CPT content, no COVID-19 rate is left.
        await _bench.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by) VALUES ('admin')");
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["G0008", "G0009", "G0010", "M0201"], await _bench.ListAsync<string>("SELECT DISTINCT code FROM ref.rate_vaccine_administration ORDER BY code"));
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [Trait("Req", "ING-11")]
    // A second row without a locality, a new column that is no code, and an amount of another locality.
    [InlineData(",,,,, $31.00 , $31.00 , $31.00 , $41.00 ,,\nCONTR,XX,01,SOMEWHERE,0.950,$28.50 ,$28.50 ,$28.50 ,$38.00 ,,\n", null)]
    [InlineData("CONTR,XX,01,SOMEWHERE,0.950,$28.50 ,$28.50 ,$28.50 ,$38.00 ,,\n", "\"G0008\n\",\"G0009\n\",\"G0010\n\",Notes")]
    [InlineData("CONTR,XX,01,SOMEWHERE,0.950,$28.50 ,$28.50 ,$28.50 ,$38.00 ,,\nCONTR,XX,02,ELSEWHERE,1.100,$28.50 ,$33.00 ,$33.00 ,$44.00 ,,\n", null)]
    public async Task A_file_that_is_not_as_expected_is_not_published(string rows, string? codes)
    {
        _bench.Cms.File("/files/zip/flu.zip", codes is null ? Rates(rows) : Rates(rows, codes));
        await _bench.CheckAsync();
        Assert.NotEqual("published", await _bench.QueryAsync<string>("SELECT status FROM release.release WHERE dataset_id = 'vaccine-administration'"));
        Assert.Equal(0, await _bench.QueryAsync<long>("SELECT count(*) FROM ref.rate_vaccine_administration"));
    }

    // Five of the 109 localities of CMS's 2027 influenza file (retrieved 2026-12-18): https://www.cms.gov/files/zip/2027-geographically-adjusted-payment-rates-influenza-pneumococcal-hepatitis-b-home-additional.zip
    [Fact]
    [Trait("Req", "ING-05")]
    public void Published_rates_fit_one_national_amount_and_a_misread_one_is_named()
    {
        VaccineAdministrationRow[] rows =
        [
            .. new (string Locality, decimal Gaf, decimal Dose, decimal Home)[] { ("00", 0.927m, 32.93m, 38.97m), ("01", 1.252m, 44.47m, 52.63m), ("13", 0.915m, 32.50m, 38.47m), ("54", 1.038m, 36.87m, 43.64m), ("55", 1.037m, 36.83m, 43.60m) }
                .SelectMany(r => new VaccineAdministrationRow[] { new("CONTR", r.Locality, "G0008", r.Gaf, r.Dose), new("CONTR", r.Locality, "M0201", r.Gaf, r.Home) }),
        ];
        var fits = FormulaChecks.VaccineAdministration(rows);
        Assert.True(fits.Passed, fits.Detail);
        var misread = FormulaChecks.VaccineAdministration([.. rows.Select(r => r.Locality == "54" && r.Code == "G0008" ? r with { Rate = 36.83m } : r)]);
        Assert.False(misread.Passed);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"1 of {rows.Length} rates"), misread.Detail, StringComparison.Ordinal);
        Assert.Contains("CONTR 54: 36.83, formula 36.87", misread.Detail, StringComparison.Ordinal);
    }

    private async Task<Snapshot> SnapshotAsync()
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench.Database.ConnectionString) { Options = "-c role=app_reader" });
        await using var connection = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return await PricingData.ReadAsync(connection, await BundledReleases.PublishedByAsync(connection, DateOnly.MaxValue));
    }
}
