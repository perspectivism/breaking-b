using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Pricing;
using Npgsql;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// The hospital outpatient addenda through the pipeline, read for pricing. Codes are HCPCS Level II; every amount is made
/// up.
/// </summary>
public sealed class OppsLoadTests : IAsyncDisposable
{
    private const string Terms = "The terms.";
    private const string Quarters = "https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates";
    private const string Rules = "https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices";

    private static readonly DateOnly NewYear = new(2027, 1, 4);

    private Bench? _bench;

    public async ValueTask DisposeAsync()
    {
        if (_bench is not null)
        {
            await _bench.DisposeAsync();
        }
    }

    // ADR 0053: CMS posts January's addenda around the turn of the year; until then the final rule's own price January to
    // March, and no later.
    // The 2027 download has the ranks in a workbook only, or, as CMS first posted it, as a CSV beside it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "ENG-08")]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "ING-05")]
    public async Task The_final_rules_rates_price_january_to_march_until_that_quarters_are_posted(bool ranksAsCsv)
    {
        _bench = await Bench.CreateAsync("opps", "opps-apc", "opps-rule");
        await _bench.SetAsync(new() { Bounds = new() { ExtremeShare = 100, LargeChangeShare = 100, RowChangePercent = 1000 } });
        Post("October 2026", "october-2026", "2026_October_Web_Addendum_B.txt", "100.00");
        foreach (var (rule, year, rate) in new[] { ("cms-1834-fc", "2026", "90.00"), ("cms-1850-fc", "2027", "200.00") })
        {
            var addenda = $"/files/zip/{year}-fr-opps-addenda.zip";
            _bench.Cms.Page($"https://www.cms.gov/license/ama?file={addenda}", $"<h1>{Terms}</h1>");
            _bench.Cms.Links($"{Rules}/{rule}", ($"{year} FR OPPS Addenda", $"/license/ama?file={addenda}"));
            _bench.Cms.File(addenda, OppsSourceTests.RuleAddenda(year, rate, ranksAsCsv));
        }

        await _bench.CheckAsync();
        await AcceptAsync();
        await _bench.CheckAsync();
        Assert.Equal(["opps published", "opps-rule published", "opps-rule published"], await _bench.ListAsync<string>("SELECT concat_ws(' ', dataset_id, status) FROM release.release ORDER BY dataset_id"));

        var interim = await SnapshotAsync();
        var served = interim.Opps.On(NewYear)!;
        Assert.Equal((200m, "2027 FR OPPS Addenda"), (served.Data.Find("G0463")!.Rate, served.Name));
        Assert.Contains(served.Release, interim.OppsFinalRule);
        Assert.Equal(200m, interim.OppsApc.On(NewYear)!.Data["5012"].Rate);
        Assert.Equal(100m, interim.Opps.On(new DateOnly(2026, 12, 31))!.Data.Find("G0463")!.Rate);
        Assert.NotNull(interim.Opps.On(new DateOnly(2027, 3, 31)));
        Assert.Null(interim.Opps.On(new DateOnly(2027, 4, 1)));

        // Once January's addendum B is loaded, it alone prices the quarter.
        Post("January 2027", "january-2027", "2027_January_Web_Addendum_B.txt", "201.00");
        await _bench.CheckAsync();
        var quarterly = await SnapshotAsync();
        Assert.Equal(201m, quarterly.Opps.On(NewYear)!.Data.Find("G0463")!.Rate);
        Assert.DoesNotContain(served.Release, quarterly.OppsFinalRule);
        Assert.Null(quarterly.OppsApc.On(NewYear));
    }

    private void Post(string quarter, string slug, string member, string rate)
    {
        var file = $"/files/zip/{slug}-opps-addendum-b.zip";
        _bench!.Cms.Links(Quarters, (quarter, $"{Quarters}/{slug}-addendum-b"));
        _bench.Cms.Links($"{Quarters}/{slug}-addendum-b", ("Addendum B", $"/apps/ama/license.asp?file={file}"));
        _bench.Cms.Page($"https://www.cms.gov/apps/ama/license.asp?file={file}", $"<h1>{Terms}</h1>");
        _bench.Cms.File(file, Files.Zip((member, OppsSourceTests.Codes($"G0463\tSynthetic\tJ2\t5012\t1\t${rate}\t.\t$20.00\t\t\t\t\t")), ("padding", new byte[200_000])));
    }

    private Task AcceptAsync() =>
        _bench!.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ama', 'download', @sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin');
            """,
            new { sha = Download.PageText.Sha256(Terms) });

    private async Task<Snapshot> SnapshotAsync()
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench!.Database.ConnectionString) { Options = "-c role=app_reader" });
        await using var connection = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return await PricingData.ReadAsync(connection, await BundledReleases.PublishedByAsync(connection, DateOnly.MaxValue));
    }
}
