using BreakingB.Admin;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// An approval covers what the Admin saw, and nothing else. The failures are rates for a locality the ZIP code file does
/// not list, a check that holds a release (ING-05); how much a release changes never holds one (ADR 0060).
/// </summary>
[Trait("Req", "ING-13")]
public sealed class ApprovalTests : IAsyncLifetime
{
    private const string Cy2027 = "CY 2027 File (ZIP)";
    private const string Zips = "Zip Code to Carrier Locality File - Updated 11/19/2026 (ZIP)";
    private const string Reference = "rate_ambulance: contractor and locality";

    private Bench _bench = null!;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("ambulance", "zip-locality");
        _bench.Cms.Links(FakeCms.ZipPage, (Zips, "/files/zip/zip.zip"));
        _bench.Cms.Links(FakeCms.AmbulancePage, (Cy2027, "/files/zip/cy-2027-file.zip"));
        Places("01");
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    public async Task Approval_overrules_the_failure_the_Admin_saw()
    {
        Rates("01", "02");
        await _bench.CheckAsync();
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));

        // The approval is for the file that was reviewed.
        Assert.Equal("It has changed since it was reviewed.", await _bench.CommandAsync("approve", Cy2027, new string('0', 64)));
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));
        Assert.Equal("Done.", await _bench.ApproveAsync(Cy2027));
        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Equal("admin", await _bench.QueryAsync<string>("SELECT actor FROM release.release_event WHERE to_status = 'published' ORDER BY id DESC LIMIT 1"));
    }

    [Fact]
    public async Task Check_that_failed_after_the_approval_is_not_overruled()
    {
        Rates("01", "02");
        await _bench.CheckAsync();
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));

        // A new ZIP code file lists neither locality, and the release is checked again against it.
        var outcome = await _bench.ApproveAsync(Cy2027, async () =>
        {
            Places("03");
            await _bench.CheckAsync();
        });
        Assert.Equal("It has changed since it was reviewed.", outcome);
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));
    }

    [Fact]
    public async Task Approval_of_a_release_that_passed_overrules_no_failure()
    {
        Rates("02");
        await _bench.SetAsync(new IngestionSettings { AutoPublish = false });
        await _bench.CheckAsync();

        // With no ZIP code file in use there was nothing to compare with.
        Assert.Equal("held approval", await _bench.StatusAsync(Cy2027));
        Assert.Equal("Done.", await _bench.ApproveAsync(Zips));
        Assert.Contains(Reference, await _bench.ApproveAsync(Cy2027), StringComparison.Ordinal);
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));
    }

    [Fact]
    public async Task Check_that_fails_by_more_is_not_overruled()
    {
        Rates("01", "02");
        await _bench.CheckAsync();
        await _bench.ExecuteAsync("UPDATE ref.zip_locality SET locality = '03'");
        Assert.Contains(Reference, await _bench.ApproveAsync(Cy2027), StringComparison.Ordinal);
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));
    }

    [Fact]
    public async Task New_definition_needs_a_new_review()
    {
        Rates("01", "02");
        await _bench.CheckAsync();
        var outcome = await _bench.ApproveAsync(Cy2027, () => _bench.EditAsync("ambulance", "urban: { column: URBAN BASE RATE / URBAN MILEAGE", "urban: { column: RURAL BASE RATE / RURAL MILEAGE"));
        Assert.Equal("It has changed since it was reviewed.", outcome);
    }

    private void Rates(params string[] localities) =>
        _bench.Cms.File("/files/zip/cy-2027-file.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance([.. localities.Select(l => Files.AmbulanceRow("A0428", locality: l))])));

    private void Places(string locality) =>
        _bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow().Replace("CONTR01", "CONTR" + locality, StringComparison.Ordinal)));
}
