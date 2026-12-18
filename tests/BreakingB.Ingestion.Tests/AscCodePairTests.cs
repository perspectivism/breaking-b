using System.Text;
using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Ingestion.Download;
using BreakingB.Pricing;
using Npgsql;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// CMS's files of device and procedure pairs at ambulatory surgical centers through the pipeline, read for pricing: the
/// layout of its 2026 files, with made-up pairs and shares, and a made-up string in the Level I shape.
/// </summary>
public sealed class AscCodePairTests : IAsyncLifetime
{
    public const string Page = "https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc-payment/asc-code-pairs";
    private const string Header = "Device HCPCS,Procedure HCPCS,Procedure Percent Multiplier,Effective Date,End Date\r\n";

    private Bench _bench = null!;

    public static string License(string month) => $"https://www.cms.gov/license/ama?file=/files/zip/{month}-2026-asc-code-pairs.zip";

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("asc-code-pairs");
        // As published, with a space before each address, an earlier year's files below, and April's in a folder.
        List(("July 2026 ASC Code Pairs", " " + License("july")), ("April 2026 ASC Code Pairs", " " + License("april")), ("January 2026 ASC Code Pairs", " " + License("january")), ("January 2025 ASC Code Pairs", " https://www.cms.gov/license/ama?file=/files/zip/january-2025-asc-code-pairs.zip"));
        foreach (var month in new[] { "january", "april", "july" })
        {
            _bench.Cms.Page(License(month), "<h1>The terms.</h1>");
        }

        File("january", "508 Version of January 2026 ASC Code Pair File.csv", $"C1882,{Files.LevelOneShape},0.4000,20260101,20261231\r\nC1882,C9600,0.0000,20260101,20261231\r\n");
        File("april", "508 Version of April 2026 ASC Code Pair/April 2026 ASC Code Pair File.04.06.2026.csv", "C1889,C9601,0.2500,20260401,20261231\r\n");
        File("july", "508 Version of July 2026 ASC Code Pair/July 2026 ASC Code Pair File.07.02.26.csv", "C1890,C9602,0.7500,20260701,20261231\r\n");
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "ING-04")]
    [Trait("Req", "ING-20")]
    [Trait("Rule", "asc.device-offset")]
    public async Task A_years_files_wait_for_the_license_and_then_price_together()
    {
        await _bench.CheckAsync();
        Assert.Equal(["held license", "held license", "held license"], await _bench.ListAsync<string>("SELECT concat_ws(' ', status, held_reason) FROM release.release"));

        await AcceptAsync();
        await _bench.CheckAsync();
        var pairs = (await SnapshotAsync()).AscCodePairs;
        Assert.Equal(3, pairs.AllOn(new(2026, 2, 1)).Count);
        Assert.Equal(
            [(Files.LevelOneShape, 0.4m, new DateOnly(2026, 1, 1)), ("C9600", 0m, new(2026, 1, 1)), ("C9601", 0.25m, new(2026, 4, 1)), ("C9602", 0.75m, new(2026, 7, 1))],
            pairs.AllOn(new(2026, 2, 1)).SelectMany(r => r.Data.Pairs).OrderBy(p => p.Effective).Select(p => (p.Procedure, p.Share, p.Effective)));
        Assert.Null(pairs.On(new(2027, 1, 1)));
    }

    // Without the quarter that adds pairs, the year's list is incomplete, so none of it prices and the estimate says so.
    [Fact]
    [Trait("Req", "ING-20")]
    [Trait("Rule", "asc.device-offset")]
    public async Task A_year_with_a_file_that_cannot_be_read_is_not_used()
    {
        File("july", "July 2026 ASC Code Pair File.csv", "C1890,C9602,1.7500,20260701,20261231\r\n");
        await AcceptAsync();
        await _bench.CheckAsync();
        Assert.Equal(2, await _bench.QueryAsync<long>("SELECT count(*) FROM release.release WHERE status = 'published'"));
        Assert.Empty((await SnapshotAsync()).AscCodePairs.Releases);
    }

    private void List(params (string Text, string Address)[] links) => _bench.Cms.Links(Page, links);

    private void File(string month, string member, string rows) =>
        _bench.Cms.File($"/files/zip/{month}-2026-asc-code-pairs.zip", Files.Zip((member, Encoding.UTF8.GetBytes(Header + rows)), (member.Replace(".csv", ".xlsx", StringComparison.Ordinal), new byte[5_000])));

    private Task AcceptAsync() => _bench.ExecuteAsync(
        """
        INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
        INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')
        ON CONFLICT (key) DO UPDATE SET value = excluded.value;
        """,
        new { sha = PageText.Sha256("The terms.") });

    private async Task<Snapshot> SnapshotAsync()
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench.Database.ConnectionString) { Options = "-c role=app_reader" });
        await using var connection = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return await PricingData.ReadAsync(connection, await BundledReleases.PublishedByAsync(connection, DateOnly.MaxValue));
    }
}
