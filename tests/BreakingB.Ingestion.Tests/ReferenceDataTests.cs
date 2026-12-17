using BreakingB.Catalog;
using BreakingB.Engine;
using Npgsql;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>Codes and places as the application reads them: by date of service, from one bundle.</summary>
public sealed class ReferenceDataTests : IAsyncLifetime
{
    private const string October = "October 2026 Alpha-Numeric HCPCS File (ZIP)";
    private const string January = "January 2027 Alpha-Numeric HCPCS File (ZIP)";

    private static readonly DateOnly Autumn = new(2026, 11, 15);
    private static readonly DateOnly Winter = new(2027, 1, 15);

    private Bench _bench = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("dmepos", "hcpcs", "hpsa-mental-health", "hpsa-primary-care", "zip-locality");
        _bench.Cms.File("/files/zip/october.zip", HcpcsTests.Release(
            HcpcsTests.Line("A0428", '3', "Old words", "Old", coverage: 'D'),
            HcpcsTests.Line("E0100", '3', "Ends in November", added: "20200101", last: "20261115"),
            HcpcsTests.Line("G0001", '3', "Starts in December", added: "20261201"),
            HcpcsTests.Line("   NU", '7', "New equipment", last: "20261231")));
        _bench.Cms.File("/files/zip/january.zip", HcpcsTests.Release(
            HcpcsTests.Line("A0428", '3', "New words", "New", coverage: ' '), HcpcsTests.Line("   RR", '7', "Rental")));
        _bench.Cms.Links(HcpcsTests.Page, (January, "/files/zip/january.zip"), (October, "/files/zip/october.zip"));
        await _bench.SetAsync(new() { Bounds = new() { RowChangePercent = 1000 } });
        await _bench.CheckAsync();
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "CODE-04")]
    [Trait("Req", "CODE-05")]
    [Trait("Req", "CODE-06")]
    public async Task Codes_are_those_in_effect_on_the_date()
    {
        var data = await ReadAsync();
        var autumn = data.Codes.On(Autumn)!;
        var winter = data.Codes.On(Winter)!;
        Assert.Equal((October, January), (autumn.Name, winter.Name));
        Assert.Null(data.Codes.On(new DateOnly(2027, 4, 1)));
        Assert.Null(data.Codes.On(new DateOnly(2026, 9, 30)));

        Assert.Equal(("Old", "Old words", "Special coverage instructions apply"), Describe(autumn));
        Assert.Equal(("New", "New words", null), Describe(winter));
        Assert.Equal(
            [CodeValidity.Valid, CodeValidity.Ended, CodeValidity.NotYet, CodeValidity.Valid, CodeValidity.Unknown],
            [Check("E0100", 11, 15), Check("E0100", 11, 16), Check("G0001", 11, 30), Check("G0001", 12, 1), Check("E9999", 12, 1)]);

        static (string?, string?, string?) Describe(Served<CodeSet> release) =>
            release.Data.Codes["A0428"] is var c ? (c.ShortDescription, c.LongDescription, c.Coverage) : default;
        CodeValidity Check(string code, int month, int day) => autumn.Data.Check(code, new DateOnly(2026, month, day));
    }

    [Fact]
    [Trait("Req", "MOD-01")]
    public async Task Modifiers_are_those_in_effect_on_the_date()
    {
        var data = await ReadAsync();
        Assert.Equal(CodeValidity.Valid, data.Codes.On(Autumn)!.Data.CheckModifier("NU", Autumn));
        Assert.Equal(CodeValidity.Unknown, data.Codes.On(Autumn)!.Data.CheckModifier("RR", Autumn));
        Assert.Equal(CodeValidity.Valid, data.Codes.On(Winter)!.Data.CheckModifier("RR", Winter));
        Assert.Equal("Rental", data.Codes.On(Winter)!.Data.Modifiers["RR"].LongDescription);
    }

    [Fact]
    [Trait("Req", "GEO-01")]
    [Trait("Req", "GEO-02")]
    public async Task Places_are_found_by_zip_code_and_date()
    {
        // The fake ZIP+4 file repeats the rows.
        var split = Files.ZipRow("R").Replace("ZIPCD", "ZIPSP", StringComparison.Ordinal).Replace("  0 A", "  1 A", StringComparison.Ordinal);
        _bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, Files.ZipRow("B"), split));
        _bench.Cms.Links(FakeCms.ZipPage, (LocationTests.ZipLink, "/files/zip/zip.zip"));
        _bench.Cms.File("/files/zip/d.zip", LocationTests.Equipment());
        _bench.Cms.Links(LocationTests.EquipmentPage, ("DME26-D", "/files/zip/d.zip"));
        _bench.Cms.File("/files/zip/p.zip", LocationTests.Shortage("FullyPriCare_HPSA_2026.xlsx", "ZIPPC"));
        _bench.Cms.File("/files/zip/m.zip", LocationTests.Shortage("FullyMentalHealth_HPSA_2026.xlsx", "ZIPMH"));
        _bench.Cms.Links(LocationTests.ShortagePage, ("2026 Primary Care HPSA (ZIP)", "/files/zip/p.zip"), ("2026 Mental Health HPSA (ZIP)", "/files/zip/m.zip"));

        var before = await ReadAsync();
        await _bench.CheckAsync();
        var data = await ReadAsync();
        Assert.Empty(before.Places.Releases);

        Assert.Null(data.Places.On(Autumn));
        var places = data.Places.On(Winter)!.Data;
        var (outcome, place, row) = places.Find("ZIPSP", "0001");
        Assert.Equal((PlaceOutcome.Found, new Place("XX", "CONTR", "01", "rural")), (outcome, place));

        // A ZIP code that spans localities is placed by the row of its nine digits, which the trace cites (chapter 1, 10.1.1).
        Assert.Equal(("zip_plus_four", Files.ZipMember.Replace('5', '9'), 2), (row!.Value.File.Table, row.Value.File.Member, row.Value.Number));
        Assert.Equal(("zip_locality", 1), (places.Find("ZIPCD", "0001").Row!.Value.File.Table, places.Find("ZIPCD", "0001").Row!.Value.Number));
        Assert.Equal((PlaceOutcome.NeedsPlusFour, null, null), places.Find("ZIPSP"));
        Assert.All(["0002", "1", "00001", "-001", "x"], p => Assert.Equal((PlaceOutcome.UnknownPlusFour, null, null), places.Find("ZIPSP", p)));
        Assert.Equal((PlaceOutcome.Unknown, null, null), places.Find("OTHER", "0001"));

        var equipment = data.Equipment.On(Autumn)!.Data;
        Assert.Equal(2, equipment.Rural("ZIPCD")?.Number);
        Assert.Null(equipment.Rural("ZIPCB"));
        Assert.Equal(new EquipmentArea("Near, XX", "Nearby, XX"), equipment.FormerBiddingArea("ZIPCB")?.Area);
        Assert.Equal((1, "zip_locality", Files.ZipMember), (places.RowOf("ZIPCD").Number, places.RowOf("ZIPCD").File.Table, places.RowOf("ZIPCD").File.Member));
        Assert.Null(equipment.FormerBiddingArea("ZIPCD"));

        Assert.Equal(["ZIPPC"], data.PrimaryCareShortage.On(Autumn)!.Data.Keys);
        Assert.Equal("hpsa_zip", data.PrimaryCareShortage.On(Autumn)!.Data["ZIPPC"].File.Table);
        Assert.Equal(["ZIPMH"], data.MentalHealthShortage.On(Autumn)!.Data.Keys);
    }

    [Theory]
    [Trait("Req", "GEO-01")]
    [InlineData("EK", "KS")]
    [InlineData("WK", "KS")]
    [InlineData("EM", "MO")]
    [InlineData("WM", "MO")]
    [InlineData("XX", "XX")]
    public async Task State_is_the_one_other_files_use(string published, string state)
    {
        _bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, published + Files.ZipRow()[2..].Replace("  0 A", "  1 A", StringComparison.Ordinal)));
        _bench.Cms.Links(FakeCms.ZipPage, (LocationTests.ZipLink, "/files/zip/zip.zip"));
        await _bench.CheckAsync();
        var places = (await ReadAsync()).Places.On(Winter)!.Data;
        Assert.Equal(state, places.FindByFiveDigits("ZIPCD")!.State);
        Assert.Equal(state, places.Find("ZIPCD", "0001").Place!.State);
    }

    [Fact]
    [Trait("Req", "GEO-01")]
    public void Zip_code_in_one_locality_needs_no_more_digits()
    {
        var place = new Place("XX", "CONTR", "01", "urban");
        var other = place with { Locality = "02" };
        var file = new SourceFile(Guid.Empty, "zip_plus_four", "ZIP9");
        var places = new Places([("ZIPCD", place, false, default), ("ZIPSP", place, true, default)], [("ZIPCD", "1234", other, new FileRow(file, 1)), ("ZIPSP", "1234", other, new FileRow(file, 2))]);
        Assert.Equal((PlaceOutcome.Found, place), Placed(places.Find("ZIPCD")));
        Assert.Equal((PlaceOutcome.Found, place), Placed(places.Find("ZIPCD", "1234")));
        Assert.Equal((PlaceOutcome.Found, other, new FileRow(file, 2)), places.Find("ZIPSP", "1234"));

        static (PlaceOutcome, Place?) Placed((PlaceOutcome Outcome, Place? Place, FileRow? Row) found) => (found.Outcome, found.Place);

        // Most payment systems never use them.
        Assert.Equal(place, places.FindByFiveDigits("ZIPSP"));
        Assert.Null(places.FindByFiveDigits("OTHER"));
    }

    [Fact]
    [Trait("Req", "GLOS-01")]
    public void Glossary_is_built_in()
    {
        Assert.True(Glossary.BuiltIn.Version > 0);
        Assert.All(Glossary.BuiltIn.Terms, t => Assert.NotEmpty(t.Sources));
        var term = Glossary.BuiltIn.Terms.Single(t => t.Term == "HCPCS");
        Assert.Equal("Healthcare Common Procedure Coding System", term.FullName);
        Assert.All(term.Sources, s => Assert.True(s.Title.Length > 0 && s.Url.Scheme == "https" && DateOnly.TryParse(s.Retrieved, out _)));
    }

    private async Task<ReferenceData> ReadAsync()
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench.Database.ConnectionString) { Options = "-c role=app_reader" });
        await using var connection = await source.OpenConnectionAsync(Cancel);
        return await ReferenceData.ReadAsync(await BundledReleases.ReadAsync(connection, (await ReferenceData.NewestAsync(connection))!.Value));
    }
}
