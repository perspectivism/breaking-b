using BreakingB.Admin;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>An approval covers what the Admin saw, and nothing else.</summary>
[Trait("Req", "ING-13")]
public sealed class ApprovalTests : IAsyncLifetime
{
    private const string Cy2026 = "CY 2026 File (ZIP)";
    private const string Cy2027 = "CY 2027 File (ZIP)";

    private Bench _bench = null!;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("ambulance");
        _bench.Cms.Links(FakeCms.AmbulancePage, (Cy2027, "/files/zip/cy-2027-file.zip"), (Cy2026, "/files/zip/cy-2026-file.zip"));
        Publish(2026, "$1,000.00", "A0428", "A0429");
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    public async Task Check_that_failed_after_the_approval_is_not_overruled()
    {
        Publish(2027, "$1,000.00", "A0428");
        await _bench.CheckAsync();
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));

        // A correction to the release before it makes its amounts implausible, too.
        var outcome = await _bench.ApproveAsync(Cy2027, async () =>
        {
            Publish(2026, "$1,200.00", "A0428", "A0429");
            await _bench.CheckAsync();
        });
        Assert.Equal("It has changed since it was reviewed.", outcome);
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));
    }

    [Fact]
    public async Task Approval_of_a_release_that_passed_overrules_no_failure()
    {
        Publish(2027, "$9,000.00", "A0428", "A0429");
        await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
        await _bench.CheckAsync();

        // With nothing in use there was nothing to compare with.
        Assert.Equal("held approval", await _bench.StatusAsync(Cy2027));
        Assert.Equal("Done.", await _bench.ApproveAsync(Cy2026));
        Assert.Contains("extreme amounts", await _bench.ApproveAsync(Cy2027), StringComparison.Ordinal);
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));
    }

    [Fact]
    public async Task Check_that_fails_by_more_is_not_overruled()
    {
        // Large changes, not extreme ones, until the rural amounts it is compared with drop to $1.
        Publish(2027, "$1,500.00", "A0428", "A0429");
        await _bench.CheckAsync();
        await _bench.ExecuteAsync("UPDATE ref.rate_ambulance SET rural = 1");
        Assert.Contains("extreme amounts", await _bench.ApproveAsync(Cy2027), StringComparison.Ordinal);
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));
    }

    [Fact]
    public async Task New_definition_needs_a_new_review()
    {
        Publish(2027, "$9,000.00", "A0428", "A0429");
        await _bench.CheckAsync();
        var outcome = await _bench.ApproveAsync(Cy2027, () => _bench.EditAsync("ambulance", "urban: { column: URBAN BASE RATE / URBAN MILEAGE", "urban: { column: RURAL BASE RATE / RURAL MILEAGE"));
        Assert.Equal("It has changed since it was reviewed.", outcome);
    }

    private void Publish(int year, string urban, params string[] codes) =>
        _bench.Cms.File($"/files/zip/cy-{year}-file.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance([.. codes.Select(c => Files.AmbulanceRow(c, urban))])));
}
