using System.Text;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>Equipment amounts. Every amount and place is made up.</summary>
public sealed class EquipmentRateTests : IAsyncLifetime
{
    internal const string MailOrder =
        "Title,,,,,,,\r\nHCPCS,Mod,Mod2,Mod3,CATG,National Mail-Order,Description,,\r\nA4253,NU,KL,,IN,1.50,Made up,,\r\n,,,,,,,,\r\nNote:  about the amounts,,,,,,,,\r\nmore of the note,,,,,,,,\r\n";

    private Bench _bench = null!;

    public async ValueTask InitializeAsync() => _bench = await Bench.CreateAsync("dmepos");

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "ING-04")]
    public async Task Amounts_are_loaded_with_their_places()
    {
        await LoadAsync(LocationTests.Equipment(
            Rate("E0100", "NU", fee: "000012.34"),
            Rate("E0100", "RR", "KU", fee: "000001.20", baseFee: "000001.30", rural: "R"),
            Rate("A4216", fee: "000000.52", state: "YY")));
        Assert.Equal("published", await _bench.StatusAsync("DME26-D"));
        Assert.Equal(
            ["A4216||YY|0.52||no|3", "E0100|NU||XX|12.34||no|1", "E0100|RR|KU|XX|1.20|1.30|yes|2"],
            await _bench.ListAsync<string>(
                "SELECT concat(code, '|', modifier, '|', CASE WHEN modifier_2 <> '' THEN modifier_2 || '|' WHEN modifier <> '' THEN '|' END, state, '|', fee, '|', base_fee, '|', rural, '|', source_row) FROM ref.rate_dme ORDER BY 1"));
        Assert.Equal(
            "E0100 NU Near, XX 11.22 DMEPOS26 [2026-10-01,2027-01-01)",
            await _bench.QueryAsync<string>("SELECT concat_ws(' ', code, modifier, area, fee, 'DMEPOS26', service_dates) FROM ref.rate_dme_area"));
        Assert.Equal("A4253 NU KL 1.50", await _bench.QueryAsync<string>("SELECT concat_ws(' ', code, modifier, modifier_2, fee) FROM ref.rate_dme_mail_order"));
        Assert.Equal((6, "Near, XX"), await _bench.QueryAsync<(int, string)>("SELECT position, published_name FROM release.source_field WHERE field = 'fee: Near, XX'"));
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("000000.00", null)]
    [InlineData("000000.01", "0.01")]
    public async Task Zero_is_no_amount(string published, string? expected)
    {
        await LoadAsync(LocationTests.Equipment(Rate("E0100", "NU", fee: published, gapFill: "1")));
        Assert.Equal(expected, await _bench.QueryAsync<string?>("SELECT fee::text FROM ref.rate_dme"));
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public async Task Same_item_twice_is_refused_even_without_a_modifier()
    {
        await LoadAsync(LocationTests.Equipment(Rate("A4216", fee: "000000.52"), Rate("A4216", fee: "000000.53")));
        Assert.Equal("held file", await _bench.StatusAsync("DME26-D"));
        Assert.Contains("have the same key", await _bench.QueryAsync<string>("SELECT held_detail FROM release.release"), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-22")]
    public async Task Amounts_of_another_year_are_refused()
    {
        await LoadAsync(LocationTests.Equipment(Rate("A4216", fee: "000000.52", year: "2025")));
        Assert.Equal("held file", await _bench.StatusAsync("DME26-D"));
        Assert.Contains("is for another year", await _bench.QueryAsync<string>("SELECT held_detail FROM release.release"), StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("2026 E0100")]
    [InlineData("A heading")]
    public async Task Line_without_its_separators_is_refused(string line)
    {
        await LoadAsync(LocationTests.Equipment(Rate("A4216", fee: "000000.52"), line));
        Assert.Equal("held file", await _bench.StatusAsync("DME26-D"));
        Assert.Contains("kind of record is unknown", await _bench.QueryAsync<string>("SELECT held_detail FROM release.release"), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-13")]
    public async Task Area_without_zip_codes_is_held()
    {
        var release = LocationTests.Equipment();
        await LoadAsync(Replace(release, "Near, XX\",\"Nearby", "Other, XX\",\"Nearby"));
        Assert.Equal("held validation", await _bench.StatusAsync("DME26-D"));
        Assert.Contains("1 rows not in dmepos", await _bench.QueryAsync<string>("SELECT held_detail FROM release.release"), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void Every_area_has_an_amount_or_says_it_has_none()
    {
        Assert.Equal(["Far, XX"], Area(AreaGrid("\"Near, XX\",\"Far, XX\"", "E0100,NU,,,IN,               .,33.44,Made up")).Read().Select(r => r.Fields["area"].Value));
        Assert.Equal(["Near, XX", "Far, XX"], Area(AreaGrid("\"Near, XX\",\"Far, XX\"", "E0100,NU,,,IN,11.22,33.44,Made up")).Read().Select(r => r.Fields["area"].Value));
        // The January 2027 file leaves the cell empty instead; without blankIsNone, an empty cell is refused.
        Assert.Equal(["Near, XX"], Area(AreaGrid("\"Near, XX\",\"Far, XX\"", "E0100,NU,,,IN,11.22,,Made up")).Read().Select(r => r.Fields["area"].Value));
        Assert.Contains("fee is blank", Assert.Throws<ContentException>(() => Area(AreaGrid("\"Near, XX\",\"Far, XX\"", "E0100,NU,,,IN,11.22,,Made up"), blankIsNone: false).Read().ToList()).Message, StringComparison.Ordinal);
        Assert.Contains("repeated", Assert.Throws<ContentException>(() => Area(AreaGrid("\"Near, XX\",\"NEAR,XX\"", "E0100,NU,,,IN,11.22,33.44,Made up"))).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-14")]
    public void Grid_without_a_known_column_is_a_layout_change() =>
        Assert.Equal(["CATG"], Assert.Throws<LayoutException>(() => Area("HCPCS,Mod,Mod2,Mod3,Near,Description\r\nE0100,NU,,,11.22,Made up\r\n")).Diff.Missing);

    [Theory]
    [Trait("Req", "ING-15")]
    [InlineData("spread: { name: area, value: fee, none: \".\", blankIsNone: true }", "spread: { name: code, value: fee }")]
    [InlineData("spread: { name: area, value: fee, none: \".\", blankIsNone: true }", "spread: { name: fee, value: area }")]
    [InlineData("spread: { name: area, value: fee, none: \".\", blankIsNone: true }", "spread: { name: area, value: elsewhere }")]
    [InlineData("state: { column: State, start: 28, length: 7, type: text }", "state: { column: State, start: 28, length: 7, type: text, blankIsNone: true }")]
    [InlineData("dates: { quarter: true }", "dates: { otherFiles: true }")]
    public void Definition_that_makes_no_sense_is_refused(string part, string replacement) =>
        Assert.Throws<InvalidDataException>(() => SourceDefinition.Parse(Repository.Source("dmepos").Replace(part, replacement, StringComparison.Ordinal)));

    /// <summary>One line of the fee schedule's text file.</summary>
    internal static string Rate(
        string code, string modifier = "  ", string second = "  ", string fee = "000000.00", string baseFee = "000000.00", string rural = " ", string state = "XX", string gapFill = "0", string year = "2026", string category = "IN") =>
        $"{year}~{code}~{modifier}~{second}~D~{category}~A~00~{state,-7}~{baseFee}~000000.00~000000.00~{fee}~{gapFill}~0~{rural}~Made up";

    internal static string Areas(params string[] rows) => AreaGrid("\"Near, XX\"", rows);

    private static string AreaGrid(string areas, params string[] rows) =>
        $"\"Equipment,\",,,,,,\r\nHCPCS,Mod,Mod2,Mod3,CATG,{areas},Description\r\n{string.Join("\r\n", rows)}\r\n";

    // With the real definition, or one whose grid refuses an empty cell.
    private static MappedFile Area(string content, bool blankIsNone = true)
    {
        var yaml = Repository.Source("dmepos");
        yaml = blankIsNone ? yaml : yaml.Replace("none: \".\", blankIsNone: true }", "none: \".\" }", StringComparison.Ordinal);
        return new(
            new SourceArchive(new MemoryStream(Files.Zip("Former CBA Fee Schedule File - OCT2026.csv", content))),
            SourceDefinition.Parse(yaml).Files.Single(f => f.Table == "rate_dme_area"),
            keepLevelOne: false,
            mayHoldLevelOne: false);
    }


    private static byte[] Replace(byte[] release, string part, string replacement)
    {
        using var source = new System.IO.Compression.ZipArchive(new MemoryStream(release));
        return Files.Zip([.. source.Entries.Select(e =>
        {
            using var reader = new StreamReader(e.Open(), Encoding.UTF8);
            return (e.FullName, Encoding.UTF8.GetBytes(reader.ReadToEnd().Replace(part, replacement, StringComparison.Ordinal)));
        })]);
    }

    private async Task LoadAsync(byte[] release)
    {
        _bench.Cms.File("/files/zip/dme26-d.zip", release);
        _bench.Cms.Links(LocationTests.EquipmentPage, ("DME26-D", "/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule/dme26-d"));
        _bench.Cms.Links($"{LocationTests.EquipmentPage}/dme26-d", ("DME26-D", "/files/zip/dme26-d.zip"));
        await _bench.CheckAsync();
    }
}
