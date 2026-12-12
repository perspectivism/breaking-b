using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>First Coast's contractor-priced fees through the pipeline (PS-09). Every amount is made up.</summary>
public sealed class ContractorLoadTests : IAsyncLifetime
{
    private const string Name = "First Coast contractor-priced fees 2026, Florida locality 04";

    private Bench _bench = null!;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("contractor-fees-first-coast");
        _bench.Cms.Page(ContractorSourceTests.Page, """<main><p>Loc 04 <a href="/data/fees/2026/mpfsdb-fl04-c-2026.zip">Download</a></p></main>""");
        _bench.Cms.Page(ContractorSourceTests.Terms, ContractorSourceTests.TermsText);
        _bench.Cms.File("https://medicare.fcso.com/data/fees/2026/mpfsdb-fl04-c-2026.zip", Files.Zip(
            (ContractorSourceTests.Member, ContractorSourceTests.Text(
                ContractorSourceTests.Row("", "G0480", "", "12.34"),
                ContractorSourceTests.Row("#", "G0480", "", "10"),
                ContractorSourceTests.Row("C", "R0070", "TC", "2323.9"),
                ContractorSourceTests.Row("", Files.LevelOneShape, "", "1.00"))),
            ("padding", new byte[100_000])));
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "CPT-09")]
    public async Task A_locality_loads_for_its_year_without_level_one_rows_and_names_each_column()
    {
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Name));
        Assert.Equal(
            [
                "09102|04|none|G0480||12.34|11.72|13.48|[2026-01-01,2027-01-01)|1",
                "09102|04|facility|G0480||10|11.72|13.48|[2026-01-01,2027-01-01)|2",
                "09102|04|opps_cap|R0070|TC|2323.9|11.72|13.48|[2026-01-01,2027-01-01)|3",
            ],
            await _bench.ListAsync<string>(
                "SELECT concat_ws('|', contractor, locality, note, code, modifier, par, nonpar, limiting_charge, service_dates, source_row) FROM ref.rate_contractor ORDER BY source_row"));
        Assert.Equal(
            ["limiting_charge|LIMITING CHARGE|6", "nonpar|NON-PAR AMOUNT|5", "par|PAR AMOUNT|4"],
            await _bench.ListAsync<string>(
                "SELECT concat_ws('|', field, published_name, position) FROM release.source_field WHERE table_name = 'rate_contractor' AND field IN ('par', 'nonpar', 'limiting_charge') ORDER BY field"));
    }
}
