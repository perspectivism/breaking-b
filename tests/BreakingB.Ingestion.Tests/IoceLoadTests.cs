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
            IoceSourceTests.Codes(["G0186", "100", "105", "1", "0", "0", "0"], ["C9758", "102", "105", "0", "0", "0", "1"], ["C9725", "100", "105", "0", "0", "0", "0"], [Files.LevelOneShape, "100", "105", "0", "1", "0", "0"],
                ["C8901", "100", "105", "0", "0", "0", "0", "1", "1"], ["G0422", "100", "105", "0", "0", "0", "0", "0", "0", "1"], ["G0101", "100", "105", "0", "0", "0", "0", "0", "0", "0", "0", "0", "1"], ["C9794", "100", "105", "0", "0", "0", "0", "0", "0", "0", "1"]),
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
        Assert.Equal(["8"], await _bench.ListAsync<string>("SELECT count(*)::text FROM ref.ioce_code"));

        // Only the codes and modifiers that change the discount are read, from the version for the date of service.
        var snapshot = await SnapshotAsync();
        var day = new DateOnly(2026, 11, 2);
        var editor = snapshot.CodeEditor.On(day)!.Data;
        Assert.Equal(("27.3.0", false), (editor.Version(day)!.Name, editor.Filtered));
        Assert.Equal((BilateralKind.Conditional, false), (editor.Code("G0186", day)!.Bilateral, editor.Code("G0186", day)!.TerminatedDevice));
        Assert.Equal((BilateralKind.None, true, 3), (editor.Code("C9758", day)!.Bilateral, editor.Code("C9758", day)!.TerminatedDevice, editor.Code("C9758", day)!.Row.Number));
        Assert.Equal(BilateralKind.Independent, editor.Code(Files.LevelOneShape, day)!.Bilateral);
        Assert.Null(editor.Code("C9725", day));

        // The lists the imaging and off-campus modifiers need (MOD-03); a preventive service is paid in full off campus.
        (bool Ct, bool XRay, bool InFull, bool OtherApc) Lists(string code) => editor.Code(code, day) is { } c ? (c.CtScan, c.XRay, c.OffCampusInFull, c.OtherOffCampusApc) : default;
        Assert.Equal((true, true, false, false), Lists("C8901"));
        Assert.Equal((false, false, true, false), Lists("G0422"));
        Assert.Equal((false, false, true, false), Lists("G0101"));
        Assert.Equal((false, false, false, true), Lists("C9794"));
        Assert.True(editor.ReadsModifierLists);

        // What packaging needs (ENG-09): a comprehensive procedure's rank, the device part of a rate in dollars, and the
        // procedures a software add-on code goes with.
        Assert.True(editor.ReadsPackagingLists);
        Assert.Equal((7m, 9289.27m, "G0186"), (editor.Rank("C9758", day)!.Value, editor.DeviceOffset("C9758", day)!.Value, Assert.Single(editor.SoftwarePrimaries("C9776", day))));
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

    // Files loaded by an earlier version of Breaking B lack the lists the imaging and off-campus modifiers need, or those
    // packaging needs: pricing knows, and the next check reads the same files again, once.
    [Theory]
    [Trait("Req", "ING-08")]
    [Trait("Req", "MOD-03")]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Files_read_before_the_newest_lists_are_read_again_at_the_next_check(int version)
    {
        _bench = await Bench.CreateAsync("ioce");
        const string path = "/files/zip/i-oce-quarterly-data-files-v273-r0.zip";
        _bench.Cms.Page(IoceSourceTests.Page, IoceSourceTests.Links(("October 2026", "V273.R0")));
        _bench.Cms.Page(IoceSourceTests.License("V273.R0"), $"<h1>{Terms}</h1><form action=\"{path}\"><button>Accept</button></form>");
        _bench.Cms.File(path, IoceSourceTests.Release(
            IoceSourceTests.Codes(["C8901", "100", "105", "0", "0", "0", "0", "1", "1", "0", "0", "0", "0", "0", "0", "0", "0", "1"]), IoceSourceTests.Modifiers(["RT", "100", "105", "0"])));
        await _bench.CheckAsync();
        await _bench.ExecuteAsync("INSERT INTO release.license_text (sha256, source_url, body, license) VALUES (@sha, 'https://www.cms.gov/x', @Terms, 'ama') ON CONFLICT DO NOTHING", new { sha = PageText.Sha256(Terms), Terms });
        await AcceptAsync("ama", Terms);
        await AcceptAsync("ioce", Terms);
        await _bench.CheckAsync();
        var day = new DateOnly(2026, 11, 2);
        Assert.True((await SnapshotAsync()).CodeEditor.On(day)!.Data.ReadsModifierLists);

        await _bench.ExecuteAsync(
            $"""
            UPDATE release.release SET definition_version = {version};
            UPDATE ref.ioce_code SET addon_software = NULL, advance_care_planning = NULL, annual_wellness_visit = NULL, comprehensive_exclusion = NULL, critical_care_ancillary = NULL, radiosurgery_planning = NULL, separate_procedure = NULL, stv_packaged = NULL, therapy_conditional = NULL;
            UPDATE ref.ioce_code SET ct_scan = NULL, film_xray = NULL, section_603_exclusion = NULL, section_603_override = NULL, deductible_na = NULL, deductible_coinsurance_na = NULL, coinsurance_na = NULL WHERE {version} = 1;
            """);
        var before = (await SnapshotAsync()).CodeEditor.On(day)!.Data;
        Assert.Equal((version > 1, false), (before.ReadsModifierLists, before.ReadsPackagingLists));

        await _bench.CheckAsync();
        var editor = (await SnapshotAsync()).CodeEditor.On(day)!.Data;
        Assert.Equal((true, true), (editor.ReadsModifierLists, editor.Code("C8901", day)!.CtScan));
        Assert.Equal((true, true), (editor.ReadsPackagingLists, editor.Code("C8901", day)!.OutsideComprehensive));
        Assert.Contains("Breaking B now reads more of it", string.Join('\n', await _bench.ListAsync<string>("SELECT cause FROM release.release_event")), StringComparison.Ordinal);

        var releases = await _bench.QueryAsync<long>("SELECT count(*) FROM release.release");
        await _bench.CheckAsync();
        Assert.Equal(releases, await _bench.QueryAsync<long>("SELECT count(*) FROM release.release"));
        const string notices = "SELECT message FROM release.notice WHERE kind = 'landing_page' AND resolved_at IS NULL AND message LIKE '%reads more from%'";
        Assert.Empty(await _bench.ListAsync<string>(notices));

        // Once CMS's page lists only a newer release, the older one cannot be read again: it stays in use, and a notice says so.
        await _bench.ExecuteAsync($"UPDATE release.release SET definition_version = {version}");
        _bench.Cms.Page(IoceSourceTests.Page, IoceSourceTests.Links(("January 2027", "V280.R0")));
        await _bench.CheckAsync();
        await _bench.CheckAsync();
        var notice = Assert.Single(await _bench.ListAsync<string>(notices));
        Assert.Contains("but the publisher's page no longer lists it, so it cannot be read again. It stays in use.", notice, StringComparison.Ordinal);
    }

    // First-run setup offers every license within moments (ADM-10): their texts are read before any file, every dataset is
    // known from the start, and an acceptance during the first load is acted on without waiting for its end.
    [Fact]
    [Trait("Req", "ADM-10")]
    [Trait("Req", "CPT-04")]
    public async Task License_texts_are_read_before_any_file_and_an_acceptance_is_acted_on_during_the_load()
    {
        _bench = await Bench.CreateAsync("ioce");
        const string path = "/files/zip/i-oce-quarterly-data-files-v273-r0.zip";
        _bench.Cms.Page(IoceSourceTests.Page, IoceSourceTests.Links(("October 2026", "V273.R0")));
        _bench.Cms.Page(IoceSourceTests.License("V273.R0"), $"<h1>{Terms}</h1><form action=\"{path}\"><button>Accept</button></form>");
        _bench.Cms.File(path, IoceSourceTests.Release(
            IoceSourceTests.Codes(["G0186", "100", "105", "1", "0", "0", "0"]), IoceSourceTests.Modifiers(["RT", "100", "105", "0"])));
        var cancel = TestContext.Current.CancellationToken;

        await _bench.Ingestor.ReadLicensesAsync(cancel);
        Assert.Equal(["ioce"], await _bench.ListAsync<string>("SELECT license FROM release.license_text WHERE license = 'ioce'"));
        Assert.Equal(Sources.Definitions.BuiltIn.Count, await _bench.QueryAsync<long>("SELECT count(*) FROM release.dataset"));
        Assert.Equal((0, 0L), (_bench.Cms.FilesSent, await _bench.QueryAsync<long>("SELECT count(*) FROM release.release")));

        // Pricing knows, by its own role, that the files are still to come (ENG-14).
        Assert.Contains("ioce", await LoadingAsync());

        // Read once: the next start does not ask for the page again.
        var asked = _bench.Cms.Requests.Count(r => r == IoceSourceTests.License("V273.R0"));
        await _bench.Ingestor.ReadLicensesAsync(cancel);
        Assert.Equal(asked, _bench.Cms.Requests.Count(r => r == IoceSourceTests.License("V273.R0")));

        // An Admin accepts while the first pass runs, right after this dataset was held for its license.
        const string name = "I/OCE Quarterly Data Files V273.R0";
        var accepted = false;
        await _bench.Ingestor.CheckAsync(cancel, answer: async () =>
        {
            if (!accepted && await _bench.ListAsync<string>("SELECT status FROM release.release") is ["held"])
            {
                accepted = true;
                await _bench.ExecuteAsync("INSERT INTO release.license_text (sha256, source_url, body, license) VALUES (@sha, 'https://www.cms.gov/x', @Terms, 'ama') ON CONFLICT DO NOTHING", new { sha = PageText.Sha256(Terms), Terms });
                await AcceptAsync("ama", Terms);
                await AcceptAsync("ioce", Terms);
                await _bench.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'licenses')");
                await _bench.Ingestor.AnswerAsync(cancel);
            }
        });
        Assert.True(accepted);
        Assert.Equal("published", await _bench.StatusAsync(name));
        Assert.Empty(await LoadingAsync());
    }

    // What a license accepted since lets in is still to come, until the dataset is checked under it.
    [Fact]
    [Trait("Req", "ENG-14")]
    public async Task Files_that_wait_for_a_license_are_loading_once_it_is_accepted_and_not_before()
    {
        _bench = await Bench.CreateAsync("ioce");
        const string path = "/files/zip/i-oce-quarterly-data-files-v273-r0.zip";
        _bench.Cms.Page(IoceSourceTests.Page, IoceSourceTests.Links(("October 2026", "V273.R0")));
        _bench.Cms.Page(IoceSourceTests.License("V273.R0"), $"<h1>{Terms}</h1><form action=\"{path}\"><button>Accept</button></form>");
        await _bench.CheckAsync();
        Assert.Empty(await LoadingAsync());
        await AcceptAsync("ioce", Terms);
        Assert.Equal(["ioce"], await LoadingAsync());
    }

    // Every quarter's files start each code's versions later, which is no change: the codes are compared, not where their
    // window starts, so an ordinary quarter raises no critical finding (ING-13).
    [Fact]
    [Trait("Req", "ING-13")]
    public async Task A_quarter_that_only_moves_the_window_of_versions_changes_no_rows()
    {
        _bench = await Bench.CreateAsync("ioce");
        _bench.Cms.Page(IoceSourceTests.Page, IoceSourceTests.Links(("October 2026", "V273.R0"), ("July 2026", "V272.R0")));
        foreach (var (version, start) in new[] { ("V272.R0", "99"), ("V273.R0", "100") })
        {
            var path = $"/files/zip/i-oce-quarterly-data-files-{version.ToLowerInvariant().Replace('.', '-')}.zip";
            _bench.Cms.Page(IoceSourceTests.License(version), $"<h1>{Terms}</h1><form action=\"{path}\"><button>Accept</button></form>");
            _bench.Cms.File(path, IoceSourceTests.Release(
                IoceSourceTests.Codes(["G0186", start, "105", "1", "0", "0", "0"], ["C9758", start, "105", "0", "0", "0", "1"]), IoceSourceTests.Modifiers(["RT", start, "105", "0"])));
        }

        await _bench.CheckAsync();
        await _bench.ExecuteAsync("INSERT INTO release.license_text (sha256, source_url, body, license) VALUES (@sha, 'https://www.cms.gov/x', @Terms, 'ama') ON CONFLICT DO NOTHING", new { sha = PageText.Sha256(Terms), Terms });
        await AcceptAsync("ama", Terms);
        await AcceptAsync("ioce", Terms);
        await _bench.CheckAsync();
        Assert.Equal(["published", "published"], await _bench.ListAsync<string>("SELECT status FROM release.release"));
        Assert.Contains("0 rows added and 0 removed, of 2.", await _bench.ListAsync<string>("SELECT detail FROM release.validation_result WHERE check_name = 'ioce_code: rows'"));
        Assert.Empty(await _bench.ListAsync<string>("SELECT message FROM release.notice WHERE kind = 'findings'"));
    }

    // A first load brings what payment systems price from before the rules and edits (ADM-10).
    [Fact]
    [Trait("Req", "ADM-10")]
    public void What_prices_a_claim_loads_first() =>
        Assert.Equal(PricingEngine.Standard.BaseDatasets.Order(StringComparer.Ordinal), BreakingB.Admin.LoadProgress.LoadedFirst.Order(StringComparer.Ordinal));

    private async Task<IReadOnlySet<string>> LoadingAsync()
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench!.Database.ConnectionString) { Options = "-c role=app_reader" });
        await using var connection = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return await PricingData.ReadLoadingAsync(connection);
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
