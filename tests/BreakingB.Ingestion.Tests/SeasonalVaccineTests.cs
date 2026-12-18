using System.Text;
using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Ingestion.Download;
using BreakingB.Pricing;
using Npgsql;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// The seasonal vaccine file through the pipeline, read for pricing: the layout of CMS's 2026-2027 file, with a made-up
/// string in the Level I shape and made-up amounts.
/// </summary>
public sealed class SeasonalVaccineTests
{
    private const string Archive = "/files/zip/2026-2027-seasonal-vaccine-price-file.zip";
    private const string Dates = "Effective August 1, 2026 through July 31, 2027 Unless Otherwise Noted in Notes Column";

    [Fact]
    [Trait("Req", "ING-04")]
    [Trait("Req", "CPT-09")]
    [Trait("Rule", "part-b-drugs.seasonal-vaccines")]
    public async Task A_seasons_limits_load_under_a_license_with_the_day_each_starts()
    {
        await using var bench = await Bench.CreateAsync("seasonal-vaccines");
        // The quarterly files and the season's crosswalk are on the same page.
        bench.Cms.Links(
            FakeCms.DrugPage,
            ("October 2026 Medicare Part B Payment Limit Files", "/files/zip/drugs.zip"),
            ("2026-2027 NDC-HCPCS Crosswalk for Seasonal Vaccines", "/files/zip/crosswalk.zip"),
            ("2026-2027 Seasonal Vaccine Price File", Archive));
        var other = Files.LevelOneShape[..4] + "8";
        bench.Cms.File(Archive, Files.Zip(
            ("2026-2027 Seasonal Vaccine Price File (Issue Date 08_27_2026).xlsx", new byte[2_000]),
            ("Section 508 Version of 2026-2027 Seasonal Vaccine Price File (Issue Date 08_27_2026).csv", Encoding.UTF8.GetBytes(Files.Drugs(
                $"{Files.LevelOneShape},Synthetic,0.5 ML,12.345,0.000,95,12.345,,,,\n{other},Synthetic,0.5 ML,20.000,0.000,95,20.000,,,,Effective 08/27/2026\n",
                "HCPCS Code,Short Description,HCPCS Code Dosage,Payment Limit,Co-insurance Percentage,Vaccine AWP%, Vaccine Limit,Blood AWP%,Blood limit,Clotting Factor,Notes",
                Dates)))));
        await bench.CheckAsync();
        Assert.Equal(["seasonal-vaccines held file"], await bench.ListAsync<string>("SELECT concat_ws(' ', dataset_id, status, held_reason) FROM release.release"));

        bench.Cms.Page($"https://www.cms.gov/license/ama?file={Archive}", "<h1>The terms.</h1>");
        await bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin');
            """,
            new { sha = PageText.Sha256("The terms.") });
        await bench.CheckAsync();

        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(bench.Database.ConnectionString) { Options = "-c role=app_reader" });
        await using var connection = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        var snapshot = await PricingData.ReadAsync(connection, await BundledReleases.PublishedByAsync(connection, DateOnly.MaxValue));
        var release = Assert.Single(snapshot.SeasonalVaccines.Releases);
        Assert.Equal([new DateRange(new(2026, 8, 1), new(2027, 8, 1))], release.Serves);
        var season = release.Serves[0].From;
        Assert.Equal((12.345m, 0m, season), (release.Data.Limits[Files.LevelOneShape].Limit, release.Data.Limits[Files.LevelOneShape].Coinsurance, release.Data.Limits[Files.LevelOneShape].Starts(season)));
        Assert.Equal((20m, new DateOnly(2026, 8, 27)), (release.Data.Limits[other].Limit, release.Data.Limits[other].Starts(season)));
        Assert.Null((release.Data.Limits[other] with { Notes = "Withdrawn" }).Starts(season));
        Assert.Empty(snapshot.Drugs.Releases);
    }
}
