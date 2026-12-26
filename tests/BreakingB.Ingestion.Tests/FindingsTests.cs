using BreakingB.Ingestion.Releases;
using BreakingB.Ingestion.Storage;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// How much a release changes is reported with a severity and never holds it (ING-13, ADR 0060). The bounds are the
/// defaults: a warning above 10 percent of rows removed or 5 percent of amounts moved more than 25 percent; critical above
/// 50 percent of rows removed or any amount moved by more than a factor of 2. Plumbing tests: the fee schedule amounts are
/// made up, consistent with the formula check.
/// </summary>
[Trait("Req", "ING-13")]
public sealed class FindingsTests : IAsyncLifetime
{
    private const string Cy2026 = "CY 2026 File (ZIP)";
    private const string Cy2027 = "CY 2027 File (ZIP)";
    private static readonly string[] Ground = ["A0426", "A0427", "A0428", "A0429", "A0432"];

    private Bench _bench = null!;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("ambulance");
        _bench.Cms.Links(FakeCms.AmbulancePage, (Cy2027, "/files/zip/cy-2027-file.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"));
        Publish(2026, "$1,000.00", ["A0428", "A0429"]);
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    public async Task A_fuller_file_is_published_and_its_new_rows_are_only_reported()
    {
        Publish(2027, "$1,000.00", Ground);
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Equal(("3 rows added and 0 removed, of 2.", "info"), await FindingAsync(Cy2027, "rate_ambulance: rows"));
        Assert.Empty(await _bench.NoticesAsync());
    }

    [Fact]
    public async Task Removing_more_than_half_the_rows_is_critical_and_noted_until_an_Admin_dismisses_it()
    {
        Publish(2026, "$1,000.00", Ground);
        Publish(2027, "$1,000.00", ["A0428", "A0429"]);
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Equal(("0 rows added and 3 removed, of 5.", "critical"), await FindingAsync(Cy2027, "rate_ambulance: rows"));
        var notice = Assert.Single(await _bench.NoticesAsync());
        Assert.StartsWith($"{Cy2027} is in use, and far more of it changed than usual. It is not on hold: ", notice, StringComparison.Ordinal);

        // A later check tells no one again.
        await _bench.CheckAsync();
        Assert.Single(await _bench.NoticesAsync());

        Assert.Equal("Done.", await _bench.CommandAsync("keep", Cy2027));
        Assert.Empty(await _bench.NoticesAsync());
        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
    }

    // What is gone is said and named, and a file with only a later one to compare with says that it is later (ADM-04).
    [Fact]
    public async Task What_a_release_no_longer_has_is_named_and_a_later_release_compared_with_is_said_to_be_later()
    {
        Publish(2026, "$1,000.00", Ground);
        Publish(2027, "$9,000.00", ["A0428", "A0429"]);
        await _bench.CheckAsync();
        await using var connection = await _bench.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        async Task<ReleaseChanges> ChangesAsync(string name) =>
            (await ReleaseChanges.ReadAsync(connection, await _bench.QueryAsync<Guid>("SELECT id FROM release.release WHERE name = @name", new { name }), levelOne: false))!;

        var after = await ChangesAsync(Cy2027);
        Assert.Equal((Cy2026, false), (after.ComparedWith, after.ComparedWithLater));
        Assert.Equal((3, 5), (after.Removed!.Count, after.Removed.Of));
        Assert.Equal(["A0426", "A0427", "A0432"], after.Removed.Items.Select(i => i[..5]));
        Assert.Equal("A0426, contractor CONTR, locality 01", after.Removed.Items[0]);

        // Before is the later file's amount: the page puts this file's first.
        var before = await ChangesAsync(Cy2026);
        Assert.Equal((Cy2027, true), (before.ComparedWith, before.ComparedWithLater));
        Assert.Null(before.Removed);
    }

    [Theory]
    [Trait("Req", "ADM-06")]
    [InlineData(0, 0, 0, "No new files.")]
    [InlineData(0, 0, 1, "No new files. 1 set could not be checked.")]
    [InlineData(1, 0, 0, "1 new file is in use.")]
    [InlineData(2, 0, 2, "2 new files are in use. 2 sets could not be checked.")]
    [InlineData(0, 1, 0, "1 new file is on hold.")]
    [InlineData(-1, 3, 0, "3 new files are on hold.")]
    [InlineData(1, 1, 0, "1 new file is in use and 1 is on hold.")]
    [InlineData(4, 2, 1, "4 new files are in use and 2 are on hold. 1 set could not be checked.")]
    [InlineData(0, -2, 0, "No new files.")]
    public void A_check_says_in_few_words_what_it_came_to(long added, long held, long failed, string said) => Assert.Equal(said, Ingestor.Outcome(added, held, failed));

    [Fact]
    public async Task Rolling_back_a_release_with_critical_findings_answers_its_notice()
    {
        Publish(2027, "$9,000.00", ["A0428", "A0429"]);
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Equal("critical", (await FindingAsync(Cy2027, "rate_ambulance: extreme amounts")).Severity);
        Assert.Single(await _bench.NoticesAsync());

        // What to compare with the publisher's file: each row once, with the amount that moved the most.
        await using (var connection = await _bench.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            var id = await _bench.QueryAsync<Guid>("SELECT id FROM release.release WHERE name = @Cy2027", new { Cy2027 });
            var changes = (await ReleaseChanges.ReadAsync(connection, id, levelOne: false))!;
            Assert.Equal(Cy2026, changes.ComparedWith);
            Assert.Equal(["A0428", "A0429"], changes.Largest.Select(c => c.Code).Order());
            Assert.All(changes.Largest, c => Assert.Equal(("Rural", 1009.80m, 9088.24m), (c.Amount, c.Before, c.Now)));
            Assert.All(changes.Largest, c => Assert.Equal($"{c.Code}, contractor CONTR, locality 01", c.Item));
        }

        Assert.Equal("Done.", await _bench.CommandAsync("roll_back", Cy2027));
        Assert.Equal("rolled_back", await _bench.StatusAsync(Cy2027));
        Assert.Empty(await _bench.NoticesAsync());
    }

    [Fact]
    public async Task Removing_more_rows_than_the_setting_allows_is_a_warning_without_a_notice()
    {
        Publish(2026, "$1,000.00", Ground);
        Publish(2027, "$1,000.00", Ground[..4]);
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Equal(("0 rows added and 1 removed, of 5.", "warning"), await FindingAsync(Cy2027, "rate_ambulance: rows"));
        Assert.Empty(await _bench.NoticesAsync());
    }

    [Fact]
    public async Task Amounts_that_move_more_than_the_setting_allows_are_a_warning()
    {
        Publish(2027, "$1,500.00", ["A0428", "A0429"]);
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Equal("warning", (await FindingAsync(Cy2027, "rate_ambulance: amounts")).Severity);
        Assert.Equal("info", (await FindingAsync(Cy2027, "rate_ambulance: extreme amounts")).Severity);
        Assert.Empty(await _bench.NoticesAsync());
    }

    [Fact]
    public async Task A_release_is_never_published_without_the_notice_of_its_critical_findings()
    {
        Publish(2026, "$1,000.00", Ground);
        Publish(2027, "$1,000.00", ["A0428", "A0429"]);

        // The notice cannot be written: the release is not published either, as when the run stops between the two.
        await _bench.ExecuteAsync(
            """
            CREATE FUNCTION release.refuse_findings() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'refused'; END $$;
            CREATE TRIGGER refuse_findings BEFORE INSERT ON release.notice FOR EACH ROW WHEN (NEW.kind = 'findings') EXECUTE FUNCTION release.refuse_findings();
            """);
        await Assert.ThrowsAnyAsync<Exception>(_bench.CheckAsync);
        Assert.NotEqual("published", await _bench.StatusAsync(Cy2027));
        Assert.Empty(await FindingsNoticesAsync());

        // Loading it again, once the notice can be written, publishes the release with its notice.
        await _bench.ExecuteAsync("DROP TRIGGER refuse_findings ON release.notice; DROP FUNCTION release.refuse_findings()");
        Assert.Equal("Done.", await _bench.CommandAsync("load", Cy2027));
        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Single(await FindingsNoticesAsync());
    }

    [Fact]
    public async Task An_earlier_year_loaded_after_a_later_one_counts_the_later_years_new_rows_as_its_own_lack()
    {
        Publish(2026, "$1,000.00", Ground[..4]);
        Publish(2027, "$1,000.00", Ground);
        _bench.Cms.Links(FakeCms.AmbulancePage, (Cy2027, "/files/zip/cy-2027-file.zip"));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Cy2027));

        // Loaded the other way round, the code CMS added in 2027 would be a removal above the 10 percent setting.
        _bench.Cms.Links(FakeCms.AmbulancePage, (Cy2027, "/files/zip/cy-2027-file.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Cy2026));
        Assert.Equal(
            ("Compared with the later release in use: 1 of its 5 rows are not in this one, and 0 are only in this one.", "info"),
            await FindingAsync(Cy2026, "rate_ambulance: rows"));
        Assert.Empty(await _bench.NoticesAsync());
    }

    [Fact]
    public async Task Approving_a_release_with_critical_findings_is_the_decision_and_asks_for_no_other()
    {
        Publish(2026, "$1,000.00", Ground);
        await _bench.CheckAsync();
        await _bench.SetAsync(new BreakingB.Admin.IngestionSettings { AutoPublish = false });
        Publish(2027, "$1,000.00", ["A0428", "A0429"]);
        await _bench.CheckAsync();

        Assert.Equal("held approval", await _bench.StatusAsync(Cy2027));
        var held = await _bench.QueryAsync<string>("SELECT held_detail FROM release.release WHERE name = @name", new { name = Cy2027 });
        Assert.Equal("Every check passed, with critical findings: rate_ambulance: rows: 0 rows added and 3 removed, of 5. Publication waits for approval; approving keeps them.", held);

        Assert.Equal("Done.", await _bench.ApproveAsync(Cy2027));
        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Empty(await _bench.NoticesAsync());
    }

    [Fact]
    public async Task A_corrected_revision_answers_the_findings_notice_of_the_revision_it_replaces()
    {
        Publish(2026, "$1,000.00", Ground);
        Publish(2027, "$1,000.00", ["A0428", "A0429"]);
        await _bench.CheckAsync();
        Assert.Single(await _bench.NoticesAsync());

        // CMS replaces the file with a whole one.
        Publish(2027, "$1,010.00", Ground);
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Cy2027, revision: 2));
        Assert.Empty(await _bench.NoticesAsync());

        // The earlier copy says that it was replaced, and is no longer among those in use that changed more than usual (ADM-04).
        await using var connection = await _bench.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        async Task<IEnumerable<(int, bool)>> CopiesAsync(bool findings) =>
            (await Admin.Releases.ListAsync(connection, "ambulance", "published", findings)).Where(r => r.Name == Cy2027).Select(r => (r.Revision, r.ReplacedAt is not null));
        Assert.Equal([(2, false), (1, true)], await CopiesAsync(findings: false));
        Assert.DoesNotContain((1, true), await CopiesAsync(findings: true));

        // Once the newer copy is rolled back, the earlier one is in use again.
        Assert.Equal("Done.", await _bench.CommandAsync("roll_back", Cy2027, revision: 2));
        Assert.Equal([(1, false)], await CopiesAsync(findings: true));
    }

    private Task<IReadOnlyList<string>> FindingsNoticesAsync() =>
        _bench.ListAsync<string>("SELECT message FROM release.notice WHERE kind = 'findings' AND resolved_at IS NULL");

    private Task<(string Detail, string Severity)> FindingAsync(string release, string check) =>
        _bench.QueryAsync<(string, string)>(
            """
            SELECT v.detail, v.severity FROM release.validation_result v JOIN release.release r ON r.id = v.release_id
            WHERE r.name = @release AND v.check_name = @check AND v.passed ORDER BY v.id DESC LIMIT 1
            """,
            new { release, check });

    private void Publish(int year, string urban, string[] codes) =>
        _bench.Cms.File($"/files/zip/cy-{year}-file.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance([.. codes.Select(c => Files.AmbulanceRow(c, urban))])));
}
