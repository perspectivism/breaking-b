using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>Data that must agree with another dataset's.</summary>
[Trait("Req", "ING-05")]
public sealed class ReferenceTests : IAsyncLifetime
{
    private const string Cy2027 = "CY 2027 File (ZIP)";

    private Bench _bench = null!;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("ambulance", "zip-locality");
        _bench.Cms.Links(FakeCms.ZipPage, ("Zip Code to Carrier Locality File - Updated 11/19/2026 (ZIP)", "/files/zip/zip.zip"));
        _bench.Cms.Links(FakeCms.AmbulancePage, (Cy2027, "/files/zip/cy-2027-file.zip"));
        Zips("01");
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    public async Task Rates_for_known_localities_are_published()
    {
        Ambulance("01");
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
        Assert.Equal(
            "0 rows not in zip-locality.", await _bench.QueryAsync<string>("SELECT detail FROM release.validation_result WHERE check_name = 'rate_ambulance: contractor and locality'"));
    }

    [Fact]
    public async Task Rates_for_an_unknown_locality_wait_until_it_is_known()
    {
        Ambulance("02");
        await _bench.CheckAsync();
        Assert.Equal("held validation", await _bench.StatusAsync(Cy2027));

        Zips("02");
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Cy2027));
    }

    [Fact]
    [Trait("Req", "ING-23")]
    public async Task Rates_loaded_first_are_released_by_the_places_loaded_next()
    {
        const string Cy2025 = "CY 2025 File (ZIP)";
        const string Zips2025 = "2025 End of Year Zip Code File (ZIP)";
        const string Zips2026 = "2026 End of Year Zip Code File (ZIP)";
        _bench.Cms.Links(FakeCms.ZipPage, (Zips2026, "/files/zip/zip-2026.zip"), (Zips2025, "/files/zip/zip-2025.zip"));
        _bench.Cms.Links(FakeCms.AmbulancePage, (Cy2025, "/files/zip/cy-2025-file.zip"));
        _bench.Cms.File("/files/zip/cy-2025-file.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance(Files.AmbulanceRow("A0428", locality: "02"))));
        _bench.Cms.File("/files/zip/zip-2026.zip", Files.Zips(1_000_000, Files.ZipRow(quarter: "20264")));
        _bench.Cms.File("/files/zip/zip-2025.zip", Files.Zips(1_000_000, Files.ZipRow(quarter: "20254").Replace("CONTR01", "CONTR02", StringComparison.Ordinal)));
        await _bench.CheckAsync();

        Assert.Contains("needs an Admin", await _bench.CommandAsync("load", Cy2025), StringComparison.Ordinal);
        Assert.Equal("Done.", await _bench.CommandAsync("load", Zips2025));
        Assert.Equal("published", await _bench.StatusAsync(Cy2025));
    }

    private void Ambulance(string locality) =>
        _bench.Cms.File("/files/zip/cy-2027-file.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance(Files.AmbulanceRow("A0428", locality: locality))));

    private void Zips(string locality) =>
        _bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow().Replace("CONTR01", "CONTR" + locality, StringComparison.Ordinal)));
}
