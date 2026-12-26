using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Pricing;
using Npgsql;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>The ambulatory surgical center addenda through the pipeline, read for pricing. Codes are HCPCS Level II; every amount is made up.</summary>
public sealed class AscLoadTests : IAsyncDisposable
{
    private const string Terms = "The terms.";
    private const string Root = "https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc";

    private static readonly DateOnly NewYear = new(2027, 1, 4);

    private Bench? _bench;

    public async ValueTask DisposeAsync()
    {
        if (_bench is not null)
        {
            await _bench.DisposeAsync();
        }
    }

    // ADR 0054: CMS posts January's rates around the turn of the year; until then the final rule's own price January to
    // March, and no later.
    [Fact]
    [Trait("Req", "ENG-08")]
    [Trait("Req", "ENG-11")]
    public async Task The_final_rules_rates_price_january_to_march_until_that_quarters_are_posted()
    {
        _bench = await Bench.CreateAsync("asc", "asc-rule");
        await _bench.SetAsync(new() { Bounds = new() { ExtremeShare = 100, LargeChangeShare = 100, RowChangePercent = 1000 } });
        var posted = new List<(string, string)>();
        Post(posted, "October", 2026, "100.00");
        const string rule = "/files/zip/2027-fr-asc.zip";
        _bench.Cms.Links($"{Root}/asc-regulations-and-notices/cms-1850-fc", ("2027 FR Addendum AA,BB, DD1, DD2, EE, and FF - Updated 11/19/2026", $"/license/ama?file={rule}"));
        _bench.Cms.Page($"https://www.cms.gov/license/ama?file={rule}", $"<h1>{Terms}</h1>");
        _bench.Cms.File(rule, Files.Zip(
            ("2027 FR ASC Addenda AA.csv", AscSourceTests.FinalSurgical("G0105,**,Synthetic,Y,,A2,1,$200.00")),
            ("2027 FR ASC Addenda BB.csv", AscSourceTests.FinalAncillary("J1100,,Synthetic,,,K2,0.01,$0.70 ,")),
            ("2027 FR ASC Addenda FF.csv", AscSourceTests.FinalDevices("G0105,,Synthetic,A2,5311,10%,$300.00,10%,$20.00")),
            ("padding", new byte[100_000])));

        await _bench.CheckAsync();
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ama', 'download', @sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin');
            """,
            new { sha = Download.PageText.Sha256(Terms) });
        await _bench.CheckAsync();
        Assert.Equal(["asc published", "asc-rule published"], await _bench.ListAsync<string>("SELECT concat_ws(' ', dataset_id, status) FROM release.release ORDER BY dataset_id"));

        var interim = await SnapshotAsync();
        var served = interim.Asc.On(NewYear)!;
        Assert.Equal((200m, "2027 final rule ASC addenda"), (served.Data.Find("G0105")!.Rate, served.Name));
        Assert.Contains(interim.AscRule.Releases, r => r.Release == served.Release);
        Assert.Equal((true, 20m), (served.Data.ReadsDevices, served.Data.Find("G0105")!.Device!.Amount));
        Assert.Equal(100m, interim.Asc.On(new DateOnly(2026, 12, 31))!.Data.Find("G0105")!.Rate);
        Assert.NotNull(interim.Asc.On(new DateOnly(2027, 3, 31)));
        Assert.Null(interim.Asc.On(new DateOnly(2027, 4, 1)));

        // Once January's rates are loaded, they alone price the quarter.
        Post(posted, "January", 2027, "201.00");
        await _bench.CheckAsync();
        var quarterly = await SnapshotAsync();
        Assert.Equal(201m, quarterly.Asc.On(NewYear)!.Data.Find("G0105")!.Rate);
        Assert.DoesNotContain(quarterly.AscRule.Releases, r => r.Release == quarterly.Asc.On(NewYear)!.Release);
    }

    // A quarter loaded by an earlier version of Breaking B has no device amounts: pricing knows, and the next check reads the
    // same file again, without a hold for the table that fills.
    [Fact]
    [Trait("Req", "ING-08")]
    [Trait("Req", "MOD-03")]
    public async Task Addenda_read_without_the_device_amounts_are_read_again_at_the_next_check()
    {
        _bench = await Bench.CreateAsync("asc");
        Post([], "October", 2026, "100.00");
        await _bench.CheckAsync();
        var day = new DateOnly(2026, 11, 2);
        Assert.Equal((true, 12.34m), ((await SnapshotAsync()).Asc.On(day)!.Data.ReadsDevices, (await SnapshotAsync()).Asc.On(day)!.Data.Find("G0105")!.Device!.Amount));

        await _bench.ExecuteAsync("UPDATE release.release SET definition_version = 3; DELETE FROM ref.asc_device;");
        var before = (await SnapshotAsync()).Asc.On(day)!.Data;
        Assert.Equal((false, null), (before.ReadsDevices, before.Find("G0105")!.Device));

        await _bench.CheckAsync();
        Assert.Equal(12.34m, (await SnapshotAsync()).Asc.On(day)!.Data.Find("G0105")!.Device!.Amount);
        Assert.DoesNotContain("held", await _bench.ListAsync<string>("SELECT status FROM release.release"));
    }

    private void Post(List<(string Text, string Href)> posted, string month, int year, string rate)
    {
        var file = $"/files/zip/{month}-{year}-asc.zip";
        posted.Insert(0, ($"{month} {year} ASC Approved HCPCS Code and Payment Rates", file));
        _bench!.Cms.Links($"{Root}/asc-payment-rates-addenda", [.. posted]);
        _bench.Cms.File(file, Files.Zip(
            ($"508-Version-{month[..3]}-{year}-ASC-AA.csv", AscSourceTests.Surgical($"G0105,**,Synthetic,Y,A2,1,${rate}")),
            ($"508-Version-{month[..3]}-{year}-ASC-BB.csv", AscSourceTests.Ancillary("J1100,,Synthetic,,K2,0.01,$0.69 ,")),
            ($"508-Version-{month[..3]}-{year}-ASC-FF.csv", AscSourceTests.Devices("G0105,,Synthetic,A2,5311,10%,$300.00,10%,$12.34")),
            ("padding", new byte[100_000])));
    }

    private async Task<Snapshot> SnapshotAsync()
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench!.Database.ConnectionString) { Options = "-c role=app_reader" });
        await using var connection = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return await PricingData.ReadAsync(connection, await BundledReleases.PublishedByAsync(connection, DateOnly.MaxValue));
    }
}
