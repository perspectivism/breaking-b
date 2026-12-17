using System.Globalization;
using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Ingestion.Download;
using BreakingB.Pricing;
using Npgsql;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// Coding edit releases through the pipeline: a directly linked table that needs a license, and a table published in
/// parts. Codes are HCPCS Level II; every unit limit and date is made up.
/// </summary>
public sealed class CodingEditLoadTests : IAsyncDisposable
{
    private const string MueFile = "/files/zip/medicare-ncci-q1-2027-practitioner-services-mue-table.zip";
    private const string MueLicense = "https://www.cms.gov/license/ama?file=" + MueFile;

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
    public async Task A_directly_linked_table_with_cpt_content_waits_for_the_license_cms_shows_for_its_path()
    {
        _bench = await Bench.CreateAsync("ncci-mue-practitioner");
        _bench.Cms.Page(CodingEditSourceTests.MuePage, CodingEditSourceTests.MueLinks(MueFile));
        _bench.Cms.Page(CodingEditSourceTests.MueArchive, "<p><a href=\"/files/zip/medicare-ncci-2026-q4-practitioner-services-mue-table.zip\">Effective Oct. 1, 2026 (ZIP)</a></p>");
        _bench.Cms.Page(MueLicense, "<h1>The terms.</h1><form action=\"" + MueFile + "\"><button>Accept</button></form>");
        _bench.Cms.File(MueFile, Files.Zip(
            (CodingEditSourceTests.MueMember, CodingEditSourceTests.MueCsv(CodingEditSourceTests.MueRow("G0471", "2", "2 Date of Service Edit: Policy"))),
            ("padding", new byte[100_000])));
        const string name = "Practitioner Services MUE Table 2027 Q1";

        await _bench.CheckAsync();
        Assert.Equal("held license", await _bench.StatusAsync(name));
        Assert.Equal(0, _bench.Cms.FilesSent);
        Assert.Contains(MueLicense, _bench.Cms.Requests);

        // Pricing knows why the table is missing (EXP-08).
        var waiting = await SnapshotAsync(PricingData.ReadAsync);
        Assert.Equal((true, false), (waiting.AwaitingLicense.Contains("ncci-mue-practitioner"), waiting.CptContent));

        await AcceptAsync("The terms.");
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(name));
        Assert.Equal(["G0471|2|2|CMS Policy|[2027-01-01,2027-04-01)"], await _bench.ListAsync<string>("SELECT concat_ws('|', code, units, indicator, rationale, service_dates) FROM ref.edit_mue"));

        // Priced from memory, with its row.
        var snapshot = await SnapshotAsync(PricingData.ReadAsync);
        var limit = snapshot.PractitionerUnitLimits.On(new DateOnly(2027, 2, 1))!.Data.Find("G0471")!;
        Assert.Equal((2m, true, 3, true), (limit.Units, limit.PerDay, limit.Row.Number, snapshot.CptContent)); // After the notice and the header.
        Assert.Empty(snapshot.AwaitingLicense);
    }

    [Fact]
    [Trait("Req", "ING-20")]
    [Trait("Req", "ING-05")]
    public async Task The_parts_of_a_table_price_only_together_and_each_part_is_compared_with_its_own_range()
    {
        _bench = await Bench.CreateAsync("ncci-ptp-practitioner");
        Parts("v330r0", "January 1, 2027");
        Part("v330r0", 1, "The terms.", PartOne());
        Part("v330r0", 2, "Other terms.", PartTwo());
        await AcceptAsync("The terms.");

        // The second part waits for its own license, so the first does not serve alone.
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync("Practitioner PTP Edits v330r0 part 1"));
        Assert.Equal("held license", await _bench.StatusAsync("Practitioner PTP Edits v330r0 part 2"));
        Assert.Empty(await ServingAsync());

        await AcceptAsync("Other terms.");
        await _bench.CheckAsync();
        Assert.Equal(["Practitioner PTP Edits v330r0 part 1", "Practitioner PTP Edits v330r0 part 2"], await ServingAsync());

        // Loaded after a cutoff, the table still serves for it: the parts it needs are those CMS had published by then (ING-19).
        await _bench.ExecuteAsync("UPDATE release.release SET publisher_date = '2026-12-01', created_at = '2026-12-10' WHERE name LIKE 'Practitioner PTP Edits v330r0%'");
        Assert.Equal(
            ["Practitioner PTP Edits v330r0 part 1", "Practitioner PTP Edits v330r0 part 2"],
            await _bench.ListAsync<string>("SELECT name FROM release.active_releases('2026-12-05') ORDER BY name"));

        // A part listed by the cutoff but not yet observed counts from its listing, so the other part does not serve alone.
        await _bench.ExecuteAsync("UPDATE release.release SET publisher_date = NULL, first_observed_at = NULL, created_at = '2026-12-03' WHERE name = 'Practitioner PTP Edits v330r0 part 2'");
        Assert.Empty(await _bench.ListAsync<string>("SELECT name FROM release.active_releases('2026-12-05') ORDER BY name"));
        await _bench.ExecuteAsync("UPDATE release.release SET publisher_date = '2026-12-01', first_observed_at = now() WHERE name = 'Practitioner PTP Edits v330r0 part 2'");

        // Both parts price a day; each pair is found in its own.
        var day = new DateOnly(2027, 2, 1);
        var parts = (await SnapshotAsync(PricingData.ReadAsync)).PractitionerPairs.AllOn(day);
        Assert.Equal(["Practitioner PTP Edits v330r0 part 1", "Practitioner PTP Edits v330r0 part 2"], parts.Select(p => p.Name).Order(StringComparer.Ordinal));
        var edit = parts.Select(p => p.Data.Find("J0003", "G0471", day)).OfType<PairEdit>().Single();
        Assert.Equal(('0', 9, null), (edit.Modifier, edit.Row.Number, edit.Deletion)); // The third row, after six title lines.
        Assert.Null(parts.Select(p => p.Data.Find("G0471", "J0003", day)).OfType<PairEdit>().FirstOrDefault());

        // The next table: until its second part is published, the whole before it keeps pricing. Its first part matches
        // the earlier first part; compared with the whole earlier table, it would lose three rows in four.
        Parts("v331r0", "April 1, 2027", "v330r0");
        Part("v331r0", 1, "The terms.", PartOne());
        Part("v331r0", 2, "Third terms.", PartTwo());
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync("Practitioner PTP Edits v331r0 part 1"));
        Assert.Equal(["Practitioner PTP Edits v330r0 part 1", "Practitioner PTP Edits v330r0 part 2"], await ServingAsync());

        await AcceptAsync("Third terms.");
        await _bench.CheckAsync();
        Assert.Equal(
            [
                "Practitioner PTP Edits v330r0 part 1|{[2027-01-01,2027-04-01)}",
                "Practitioner PTP Edits v330r0 part 2|{[2027-01-01,2027-04-01)}",
                "Practitioner PTP Edits v331r0 part 1|{[2027-04-01,2027-07-01)}",
                "Practitioner PTP Edits v331r0 part 2|{[2027-04-01,2027-07-01)}",
            ],
            await _bench.ListAsync<string>("SELECT name || '|' || serves::text FROM release.active_releases() ORDER BY name"));
    }

    private static string[] PartOne() =>
        [.. Enumerable.Range(1, 10).Select(i => CodingEditSourceTests.PtpRow(string.Create(CultureInfo.InvariantCulture, $"G{i:0000}"), "J2001", "", "20260101", "*", "1"))];

    private static string[] PartTwo() =>
        [.. Enumerable.Range(1, 30).Select(i => CodingEditSourceTests.PtpRow(string.Create(CultureInfo.InvariantCulture, $"J{i:0000}"), "G0471", "", "20260101", "*", "0"))];

    private void Parts(string version, string effective, params string[] earlier) =>
        _bench!.Cms.Page(
            CodingEditSourceTests.PtpPage,
            string.Concat(new[] { (version, effective) }.Concat(earlier.Select(e => (e, "January 1, 2027")))
                .SelectMany(v => Enumerable.Range(1, 2).Select(p => CodingEditSourceTests.PtpLink("Practitioner", "ccipra", v.Item1, p, v.Item2)))));

    private void Part(string version, int part, string terms, string[] rows)
    {
        var path = $"/files/zip/medicare-ncci-q1-2027-practitioner-ptp-edits-ccipra-{version}-f{part}.zip";
        _bench!.Cms.Page("https://www.cms.gov/license/ama?file=" + path, $"<h1>{terms}</h1><form action=\"{path}\"><button>Accept</button></form>");
        _bench.Cms.File(path, Files.Zip(($"ccipra-{version}-f{part}.TXT", CodingEditSourceTests.PtpText(rows)), ("padding", new byte[1_000_000])));
    }

    private Task AcceptAsync(string terms) =>
        _bench!.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            """,
            new { sha = PageText.Sha256(terms) });

    // As the pricing role reads it: no more than it needs (ENG-08).
    private async Task<Snapshot> SnapshotAsync(Func<NpgsqlConnection, BundledReleases, Task<Snapshot>> read)
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench!.Database.ConnectionString) { Options = "-c role=app_reader" });
        await using var connection = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return await read(connection, await BundledReleases.PublishedByAsync(connection, DateOnly.MaxValue));
    }

    private Task<IReadOnlyList<string>> ServingAsync() => _bench!.ListAsync<string>("SELECT name FROM release.active_releases() ORDER BY name");
}
