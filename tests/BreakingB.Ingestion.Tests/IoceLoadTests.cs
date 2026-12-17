using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Ingestion.Download;
using BreakingB.Pricing;
using Npgsql;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// The Integrated Outpatient Code Editor's data files through the pipeline (open item 93): held until an Admin accepts
/// the license CMS shows for the file, then loaded and read for pricing. Codes are HCPCS Level II or the shape of a
/// Level I code built at run time; every version and flag is made up.
/// </summary>
public sealed class IoceLoadTests : IAsyncDisposable
{
    private const string Terms = "The terms.";

    // A digit, then a letter other than P: a shape no Level I modifier has, but one the reader takes as Level I.
    private static readonly string DigitFirst = string.Concat("9", "Z");

    private Bench? _bench;

    public async ValueTask DisposeAsync()
    {
        if (_bench is not null)
        {
            await _bench.DisposeAsync();
        }
    }

    [Fact]
    [Trait("Req", "ING-20")]
    [Trait("Req", "ING-21")]
    [Trait("Req", "ENG-09")]
    public async Task The_data_files_wait_for_the_license_and_then_price_from_their_version_for_the_date()
    {
        _bench = await Bench.CreateAsync("ioce");
        const string path = "/files/zip/i-oce-quarterly-data-files-v273-r0.zip";
        _bench.Cms.Page(IoceSourceTests.Page, IoceSourceTests.Links(("October 2026", "V273.R0")));
        _bench.Cms.Page(IoceSourceTests.License("V273.R0"), $"<h1>{Terms}</h1><form action=\"{path}\"><button>Accept</button></form>");
        _bench.Cms.File(path, IoceSourceTests.Release(
            IoceSourceTests.Codes(["G0186", "100", "105", "1", "0", "0", "0"], ["C9758", "102", "105", "0", "0", "0", "1"], ["C9725", "100", "105", "0", "0", "0", "0"], [Files.LevelOneShape, "100", "105", "0", "1", "0", "0"]),
            IoceSourceTests.Modifiers(["RT", "100", "105", "0"], ["#0", "100", "105", "0"], [DigitFirst, "100", "105", "1"])));
        const string name = "I/OCE Quarterly Data Files V273.R0";

        // Another dataset's page showed the same words as the AMA's license.
        await _bench.ExecuteAsync("INSERT INTO release.license_text (sha256, source_url, body, license) VALUES (@sha, 'https://www.cms.gov/x', @Terms, 'ama')", new { sha = PageText.Sha256(Terms), Terms });

        await _bench.CheckAsync();
        Assert.Equal("held license", await _bench.StatusAsync(name));
        Assert.Equal(0, _bench.Cms.FilesSent);

        // Pricing knows the files wait for their license, so a line that needs them says the source is held (EXP-08).
        var waiting = await SnapshotAsync();
        Assert.Equal((true, true), (waiting.AwaitingLicense.Contains("ioce"), waiting.Held.ContainsKey("ioce")));

        // CMS's page shows its own license for these files, kept under the dataset's id for the checklist (ING-21), even
        // when the same words are the AMA's. The AMA license, with CPT content set to download, does not let them in.
        Assert.Equal(["ama", "ioce"], await _bench.ListAsync<string>("SELECT license FROM release.license_text ORDER BY license"));
        await AcceptAsync("ama", Terms);
        await _bench.CheckAsync();
        Assert.Equal("held license", await _bench.StatusAsync(name));

        await AcceptAsync("ioce", Terms);
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(name));
        Assert.Equal(
            ["105|2026-10-01|2036-09-30|27.3.0|[2026-10-01,infinity)", "104|2026-07-01|2026-09-30|27.2.1|[2026-10-01,infinity)"],
            await _bench.ListAsync<string>("SELECT concat_ws('|', version, date_started, date_ended, version_id, service_dates) FROM ref.ioce_version ORDER BY version DESC"));
        Assert.Equal(["4"], await _bench.ListAsync<string>("SELECT count(*)::text FROM ref.ioce_code"));

        // Only the codes and modifiers that change the discount are read, from the version for the date of service.
        var snapshot = await SnapshotAsync();
        var day = new DateOnly(2026, 11, 2);
        var editor = snapshot.CodeEditor.On(day)!.Data;
        Assert.Equal(("27.3.0", false), (editor.Version(day)!.Name, editor.Filtered));
        Assert.Equal((BilateralKind.Conditional, false), (editor.Code("G0186", day)!.Bilateral, editor.Code("G0186", day)!.TerminatedDevice));
        Assert.Equal((BilateralKind.None, true, 3), (editor.Code("C9758", day)!.Bilateral, editor.Code("C9758", day)!.TerminatedDevice, editor.Code("C9758", day)!.Row.Number));
        Assert.Equal(BilateralKind.Independent, editor.Code(Files.LevelOneShape, day)!.Bilateral);
        Assert.Null(editor.Code("C9725", day));
        Assert.True(editor.Modifier(DigitFirst, day)!.NonDiscount);
        Assert.Null(editor.Modifier("RT", day));
        Assert.DoesNotContain("ioce", snapshot.AwaitingLicense);

        // The archive keeps a filtered copy beside the licensed original; once an Admin removes CPT content (CPT-06), only
        // the Level II rows are left, and the release says Level I rows were filtered out.
        await _bench.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'cpt')");
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(TestContext.Current.CancellationToken));
        var removed = (await SnapshotAsync()).CodeEditor.On(day)!.Data;
        Assert.True(removed.Filtered);
        Assert.Null(removed.Code(Files.LevelOneShape, day));
        Assert.NotNull(removed.Code("G0186", day));
    }

    private Task AcceptAsync(string license, string terms) =>
        _bench!.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES (@license, CASE WHEN @license = 'ama' THEN 'download' ELSE 'use' END, @sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            """,
            new { license, sha = PageText.Sha256(terms) });

    // As the pricing role reads it: no more than it needs (ENG-08).
    private async Task<Snapshot> SnapshotAsync()
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench!.Database.ConnectionString) { Options = "-c role=app_reader" });
        await using var connection = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return await PricingData.ReadAsync(connection, await BundledReleases.PublishedByAsync(connection, DateOnly.MaxValue));
    }
}
