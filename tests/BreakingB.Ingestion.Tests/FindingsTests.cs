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
    public async Task Removing_more_than_half_the_rows_is_critical_and_waits_for_an_Admin_to_keep_it()
    {
        Publish(2026, "$1,000.00", Ground);
        Publish(2027, "$1,000.00", ["A0428", "A0429"]);
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Equal(("0 rows added and 3 removed, of 5.", "critical"), await FindingAsync(Cy2027, "rate_ambulance: rows"));
        var notice = Assert.Single(await _bench.NoticesAsync());
        Assert.StartsWith($"{Cy2027} is published with critical findings: rate_ambulance: rows: 0 rows added and 3 removed, of 5.", notice, StringComparison.Ordinal);

        // A later check tells no one again.
        await _bench.CheckAsync();
        Assert.Single(await _bench.NoticesAsync());

        Assert.Equal("Done.", await _bench.CommandAsync("keep", Cy2027));
        Assert.Empty(await _bench.NoticesAsync());
        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
    }

    [Fact]
    public async Task Rolling_back_a_release_with_critical_findings_answers_its_notice()
    {
        Publish(2027, "$9,000.00", ["A0428", "A0429"]);
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Equal("critical", (await FindingAsync(Cy2027, "rate_ambulance: extreme amounts")).Severity);
        Assert.Single(await _bench.NoticesAsync());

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
