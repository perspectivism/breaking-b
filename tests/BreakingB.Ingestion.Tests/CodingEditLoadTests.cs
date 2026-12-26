using System.Globalization;
using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Storage;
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

    // CMS splits its pairs by their first code, so a part cut short at an end is seen by the part that comes last, whichever it
    // is, while pairs that only moved to the other part are missing from none (ING-13, ADM-04).
    [Theory]
    [Trait("Req", "ING-13")]
    [Trait("Req", "ADM-04")]
    [InlineData(1, 3, 1, 30, 1, 30, "7 removed, of 10.", "critical")]
    [InlineData(8, 10, 1, 30, 1, 30, "7 removed, of 10.", "critical")]
    [InlineData(1, 10, 1, 8, 1, 8, "22 removed, of 32.", "critical")]
    [InlineData(1, 10, 20, 30, 1, 11, "19 removed, of 29.", "critical")]
    [InlineData(1, 10, 1, 30, 1, 30, "0 removed, of 10.", "info")]
    // The first part comes last, or the second: seven rows are then a third of a part's twenty.
    [InlineData(1, 3, 1, 30, 2, 3, "7 removed, of 37.", "warning")]
    [InlineData(1, 10, 1, 8, 2, 10, "22 removed, of 30.", "critical")]
    public async Task A_part_cut_short_at_an_end_is_noticed_once_every_part_is_in(int g, int toG, int j, int toJ, int lastPart, int first, string last, string severity)
    {
        await TwoVersionsAsync(PartOne()[(g - 1)..toG], PartTwo()[(j - 1)..toJ], later: lastPart);

        last = "0 rows added and " + last;
        Assert.Equal(($"0 rows added and 0 removed, of {first}.", "info"), await RowsAsync(3 - lastPart));
        Assert.Equal((last, severity), await RowsAsync(lastPart));
        // What Releases lists is what the check counted.
        var changes = await ChangesAsync(lastPart);
        Assert.Equal(("Practitioner PTP Edits v330r0", true, false), (changes.ComparedWith, changes.AsPart, changes.WithOwnEarlierCopy));
        Assert.Equal(severity == "info" ? "" : last, changes.Removed is { } gone ? $"0 rows added and {gone.Count} removed, of {gone.Of}." : "");
    }

    // What a file was compared with when it was loaded stays so, whatever becomes of the other files later (ADM-04).
    [Theory]
    [Trait("Req", "ADM-04")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_a_part_lacked_stays_named_when_another_part_is_rolled_back_or_listed_later(bool rolledBack)
    {
        await TwoVersionsAsync(PartOne()[..3], PartTwo(), later: 2);
        if (rolledBack)
        {
            Assert.Equal("Done.", await _bench!.CommandAsync("roll_back", $"{NewPart} 1"));
        }
        else
        {
            await _bench!.ExecuteAsync(
                "INSERT INTO release.release (dataset_id, name, year, landing_url, link, part_of) SELECT dataset_id, 'A third part', year, landing_url, link, part_of FROM release.release WHERE name = @name",
                new { name = $"{NewPart} 1" });
        }

        var gone = (await ChangesAsync(2)).Removed!;
        Assert.Equal((7, 37, 7, true), (gone.Count, gone.Of, gone.Named, gone.FromNoPart));
        // A pair is named by its two codes.
        Assert.Equal(Enumerable.Range(4, 7).Select(i => string.Create(CultureInfo.InvariantCulture, $"G{i:0000} with J2001")), gone.Items);
    }

    // Rows gone from the middle of a file are judged by that file's own size, whichever file comes last (ING-13).
    [Theory]
    [Trait("Req", "ING-13")]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Pairs_gone_inside_a_part_have_one_severity_in_any_order(int lastPart)
    {
        await TwoVersionsAsync(PartOne(), [PartTwo()[0], .. PartTwo()[14..]], later: lastPart);
        Assert.Equal(("0 rows added and 13 removed, of 30.", "warning"), await RowsAsync(2));
        Assert.Equal(("0 rows added and 0 removed, of 10.", "info"), await RowsAsync(1));
        Assert.Equal(lastPart == 2, (await ChangesAsync(2)).Removed!.FromNoPart);
    }

    // The split may move, even inside one code's pairs: they are then in the other part, and missing from none.
    [Theory]
    [Trait("Req", "ING-13")]
    [InlineData(4)]
    [InlineData(10)]
    [InlineData(15)]
    public async Task Pairs_that_moved_to_the_other_part_are_not_missing(int split)
    {
        string[] all = [.. PartOne(), .. PartTwo()];
        await TwoVersionsAsync(all[..split], all[split..]);
        Assert.EndsWith(" and 0 removed, of " + split + ".", (await RowsAsync(1)).Detail, StringComparison.Ordinal);
        Assert.EndsWith(" and 0 removed, of " + (40 - split) + ".", (await RowsAsync(2)).Detail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-13")]
    public async Task A_code_whose_pairs_go_on_in_the_other_part_misses_none()
    {
        string[] shared = [.. Enumerable.Range(1, 20).Select(i => CodingEditSourceTests.PtpRow("G0010", string.Create(CultureInfo.InvariantCulture, $"J{i:0000}"), "", "20260101", "*", "1"))];
        await TwoVersionsAsync([.. PartOne(), .. shared[..4]], [.. shared[4..], .. PartTwo()], [.. PartOne(), .. shared]);
        Assert.Equal(("0 rows added and 0 removed, of 51.", "info"), await RowsAsync(2));
        Assert.Equal(("0 rows added and 0 removed, of 14.", "info"), await RowsAsync(1));

        // One of them gone from both is missing.
        await _bench!.DisposeAsync();
        await TwoVersionsAsync([.. PartOne(), .. shared[..4]], [.. shared[5..], .. PartTwo()], [.. PartOne(), .. shared]);
        Assert.Equal("0 rows added and 0 removed, of 51.", (await RowsAsync(2)).Detail);
        Assert.Equal("0 rows added and 1 removed, of 15.", (await RowsAsync(1)).Detail);
    }

    private const string NewPart = "Practitioner PTP Edits v331r0 part";

    private async Task TwoVersionsAsync(string[] one, string[] two, string[]? oneBefore = null, int later = 1)
    {
        _bench = await Bench.CreateAsync("ncci-ptp-practitioner");
        Parts("v330r0", "January 1, 2027");
        Part("v330r0", 1, "The terms.", oneBefore ?? PartOne());
        Part("v330r0", 2, "The terms.", PartTwo());
        await AcceptAsync("The terms.");
        await _bench.CheckAsync();
        Parts("v331r0", "April 1, 2027", "v330r0");
        // The part that waits for its own license is loaded last.
        Part("v331r0", 1, later == 1 ? "Third terms." : "The terms.", one);
        Part("v331r0", 2, later == 2 ? "Third terms." : "The terms.", two);
        await _bench.CheckAsync();
        await AcceptAsync("Third terms.");
        await _bench.CheckAsync();
    }

    private async Task<ReleaseChanges> ChangesAsync(int part)
    {
        await using var connection = await _bench!.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return (await ReleaseChanges.ReadAsync(connection, await _bench.QueryAsync<Guid>("SELECT id FROM release.release WHERE name = @name", new { name = $"{NewPart} {part}" }), levelOne: false))!;
    }

    private Task<(string Detail, string Severity)> RowsAsync(int part) => _bench!.QueryAsync<(string, string)>(
        "SELECT v.detail, v.severity FROM release.validation_result v JOIN release.release r ON r.id = v.release_id WHERE r.name = @name AND v.check_name = 'edit_ptp: rows'",
        new { name = $"{NewPart} {part}" });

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
