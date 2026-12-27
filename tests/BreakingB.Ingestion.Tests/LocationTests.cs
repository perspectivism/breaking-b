using System.IO.Compression;
using System.Text;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>What ZIP codes decide: localities, equipment areas and shortage areas. The ZIP codes are made up.</summary>
public sealed class LocationTests : IAsyncLifetime
{
    internal const string EquipmentPage = "https://www.cms.gov/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule";
    internal const string ShortagePage = "https://www.cms.gov/medicare/payment/physician-bonuses-health-professional-shortage-areas-hpsas";
    internal const string ZipLink = "Zip Code to Carrier Locality File - Updated 11/19/2026 (ZIP)";

    private Bench _bench = null!;

    private FakeCms Cms => _bench.Cms;

    public async ValueTask InitializeAsync() => _bench = await Bench.CreateAsync("dmepos", "hpsa-mental-health", "hpsa-primary-care", "zip-locality");

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "GEO-01")]
    public async Task Zip_codes_with_four_more_digits_have_their_own_locality()
    {
        Cms.File("/files/zip/zip.zip", Files.Zips(
            1_000_000, Files.ZipRow(), Files.ZipRow().Replace("ZIPCD", "ZIPSP", StringComparison.Ordinal).Replace("  0 A", "  1 A", StringComparison.Ordinal)));
        Cms.Links(FakeCms.ZipPage, (ZipLink, "/files/zip/zip.zip"));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(ZipLink));
        Assert.Equal(["ZIPCD", "ZIPSP"], await _bench.ListAsync<string>("SELECT zip FROM ref.zip_locality ORDER BY zip"));
        Assert.Equal(
            ["ZIPCD 0001 CONTR 01 urban [2027-01-01,2027-04-01)", "ZIPSP 0001 CONTR 01 urban [2027-01-01,2027-04-01)"],
            await _bench.ListAsync<string>("SELECT concat_ws(' ', zip, plus_four, contractor, locality, area, service_dates) FROM ref.zip_plus_four ORDER BY zip"));
    }

    [Fact]
    [Trait("Req", "GEO-02")]
    [Trait("Req", "ING-11")]
    public async Task Equipment_areas_are_found_through_each_releases_page()
    {
        Cms.File("/files/zip/dme26-d.zip", Equipment());
        Cms.Links(EquipmentPage, ("DME26-D", "/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule/dme26-d"));
        Cms.Links($"{EquipmentPage}/dme26-d", ("DME26-D (Updated 10/02/2026)", "/files/zip/dme26-d.zip"), ("All releases", "/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule"));
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync("DME26-D"));
        Assert.Equal((10, "[2026-10-01,2027-01-01)"), await _bench.QueryAsync<(int, string)>("SELECT month, service_dates::text FROM release.release"));
        Assert.Equal("XX ZIPCD", await _bench.QueryAsync<string>("SELECT state || ' ' || zip FROM ref.dmepos_rural_zip"));
        Assert.Equal("XX ZIPCB|Near, XX|Nearby, XX", await _bench.QueryAsync<string>("SELECT state || ' ' || zip || '|' || area || '|' || area_name FROM ref.dmepos_area_zip"));
    }

    [Theory]
    [InlineData("<a href='/files/zip/a.zip'>DME26-D</a><a href='/files/zip/b.zip'>DME26-D (Updated)</a>")]
    [InlineData("<a href='/files/zip/a.zip'>Something else</a>")]
    [InlineData("<a href='/license/ama?file=/files/zip/a.zip'>DME26-D</a>")]
    [InlineData(null)]
    public async Task Release_page_without_one_known_file_holds_that_release(string? page)
    {
        Cms.File("/files/zip/c.zip", Equipment());
        Cms.Links(EquipmentPage, ("DME26-D", "/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule/dme26-d"), ("DME26-C", "/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule/dme26-c"));
        Cms.Links($"{EquipmentPage}/dme26-c", ("DME26-C", "/files/zip/c.zip"));
        if (page is not null)
        {
            Cms.Page($"{EquipmentPage}/dme26-d", page);
        }

        await _bench.CheckAsync();
        Assert.Equal("held link", await _bench.StatusAsync("DME26-D"));
        Assert.Equal("published", await _bench.StatusAsync("DME26-C"));
    }

    [Fact]
    [Trait("Req", "GEO-02")]
    [Trait("Req", "ING-03")]
    public async Task Shortage_areas_are_read_from_workbooks()
    {
        Cms.File("/files/zip/p.zip", Shortage("FullyPriCare_HPSA20251105_DwPW.xlsx", "ZIPPC"));
        Cms.File("/files/zip/m.zip", Shortage("FullyMentalHealth_HPSA_2026.xlsx", "ZIPMH"));
        Cms.Links(ShortagePage, ("2026 Primary Care HPSA (ZIP)", "/files/zip/p.zip"), ("2026 Mental Health HPSA (ZIP)", "/files/zip/m.zip"));
        await _bench.CheckAsync();
        Assert.Equal(
            ["hpsa-mental-health ZIPMH XX 3 [2026-01-01,2027-01-01)", "hpsa-primary-care ZIPPC XX 3 [2026-01-01,2027-01-01)"],
            await _bench.ListAsync<string>(
                "SELECT concat_ws(' ', r.dataset_id, z.zip, z.state, z.source_row, z.service_dates) FROM ref.hpsa_zip z JOIN release.release r ON r.id = z.release_id ORDER BY 1"));
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void Workbook_that_is_wrong_is_refused()
    {
        string[] header = ["ZIP", "STATE"];
        Assert.Contains("2 sheets", Refused(Files.Workbook(2, header, ["ZIPCD", "XX"])), StringComparison.Ordinal);
        Refused(Encoding.UTF8.GetBytes("not a workbook"));
        Refused(Files.Zip("xl/workbook.xml", "<workbook"));
        Refused(Files.Workbook(header, ["ZIPCD", "XX"])[..^60]);
        Assert.Contains("has no column name", Refused(Files.Workbook(header, ["ZIPCD", "XX", "surplus"])), StringComparison.Ordinal);

        static string Refused(byte[] workbook) =>
            Assert.Throws<ContentException>(() => Open(workbook).Read().ToList()).Message;
    }

    [Fact]
    [Trait("Req", "ING-14")]
    public void New_column_of_a_workbook_is_a_layout_change() =>
        Assert.Equal(["COUNTY"], Assert.Throws<LayoutException>(() => Open(Files.Workbook(["ZIP", "STATE", "COUNTY"], ["ZIPCD", "XX", "Y"]))).Diff.Unexpected);

    [Fact]
    [Trait("Req", "SEC-05")]
    public void Workbook_with_a_cell_in_the_far_corner_is_refused()
    {
        // Every cell before it counts, though the file is tiny.
        var workbook = Files.Workbook(["ZIP", "STATE"], ["ZIPCD", "XX"], ["FAR", "OFF"]);
        using var stream = new MemoryStream();
        stream.Write(workbook);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.GetEntry("xl/worksheets/sheet1.xml")!;
            using var reader = new StreamReader(entry.Open());
            var sheet = reader.ReadToEnd().Replace("\"A3\"", "\"XFC1048576\"", StringComparison.Ordinal).Replace("\"B3\"", "\"XFD1048576\"", StringComparison.Ordinal).Replace("row r=\"3\"", "row r=\"1048576\"", StringComparison.Ordinal);
            reader.Close();
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("xl/worksheets/sheet1.xml").Open());
            writer.Write(sheet);
        }

        Assert.Contains("too large", Assert.Throws<ContentException>(() => Open(stream.ToArray()).Read().ToList()).Message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "ING-11")]
    [InlineData("/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule/dme26-d")]
    [InlineData("/medicaremedicare-fee-service-paymentdmeposfeescheddmepos-fee-schedule/dme22")]
    [InlineData("/medicare/medicare-fee-for-service-payment/dmeposfeesched/dmepos-fee-schedule-items/dme19-a")]
    public void Page_of_an_equipment_release_is_not_taken_for_its_file(string path)
    {
        var release = Assert.Single(Discovery.Read(SourceDefinition.Read(Repository.Source("dmepos")), new Uri(EquipmentPage), $"<a href='{path}'>DME22-A</a>"));
        Assert.Null(release.File);
    }

    [Fact]
    [Trait("Req", "SEC-05")]
    public void Workbook_that_expands_too_far_is_refused()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var sheet = zip.CreateEntry("xl/workbook.xml", CompressionLevel.Fastest).Open();
            var block = new byte[1 << 20];
            for (var i = 0; i < 501; i++)
            {
                sheet.Write(block);
            }
        }

        Assert.Contains("too large", Assert.Throws<ContentException>(() => Open(stream.ToArray())).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "CPT-09")]
    public void Workbook_that_may_hold_licensed_content_is_refused() =>
        Assert.Throws<InvalidDataException>(() => SourceDefinition.Read(
            Repository.Source("hpsa-primary-care").Replace("levelOne: absent", "levelOne: unknown", StringComparison.Ordinal)));

    private static MappedFile Open(byte[] workbook) => new(
        new SourceArchive(new MemoryStream(Files.Zip(("FullyPriCare_HPSA_2026.xlsx", workbook)))),
        SourceDefinition.Read(Repository.Source("hpsa-primary-care")).Files[0],
        keepLevelOne: false,
        mayHoldLevelOne: false);

    internal static byte[] Shortage(string name, string zip) => Files.Zip(
        ("padding", new byte[10_000]), (name, Files.Workbook(["ZIP", "STATE"], ["", ""], [zip, "XX"])));

    /// <summary>Another quarter's release, with these fees for nutrition when it has any.</summary>
    internal static byte[] EquipmentOf(string month, int quarter, params string[] nutrition)
    {
        var year = month[3..];
        (string, byte[]) File(string name, string content) => (name, Encoding.UTF8.GetBytes(content + "\r\n"));
        return Files.Zip([
            ("padding", new byte[100_000]),
            File($"DMEPOS_{month[..3]}.txt", EquipmentRateTests.Rate("E0100", "NU", fee: "000012.34", year: year)),
            File($"Former CBA Fee Schedule File - {month}.csv", EquipmentRateTests.Areas("E0100,NU,,,IN,11.22,Made up").TrimEnd()),
            File($"Former CBA National Mail-Order DTS Fee Schedule - {month}.csv", EquipmentRateTests.MailOrder.TrimEnd()),
            File($"DME Rural Zip Code Quarter {quarter} {year}.csv", $"STATE,DMEPOS RURAL ZIP CODE,YEAR/QTR\r\nXX,ZIPCD,{year}0{quarter}"),
            File($"Former CBA ZIP Code File - {month}.csv", $"CBA State,CBA ZIP Code,CBA Name Short,CBA Name,Year/Qtr\r\nXX,ZIPCB,\"Near, XX\",\"Nearby, XX\",{year}0{quarter}"),
            .. nutrition.Length == 0 ? Array.Empty<(string, byte[])>() : [File($"DMEPEN{year[2..]}_{month[..3]}.txt", string.Join("\r\n", nutrition))],
        ]);
    }

    internal static byte[] Equipment(params string[] rates) => Files.Zip(
        ("padding", new byte[100_000]),
        ("DMEPOS_OCT.txt", Encoding.UTF8.GetBytes(string.Join("\r\n", rates.Length > 0 ? rates : [EquipmentRateTests.Rate("E0100", "NU", fee: "000012.34")]) + "\r\n")),
        ("Former CBA Fee Schedule File - OCT2026.csv", Encoding.UTF8.GetBytes(EquipmentRateTests.Areas("E0100,NU,,,IN,11.22,Made up"))),
        ("Former CBA National Mail-Order DTS Fee Schedule - OCT2026.csv", Encoding.UTF8.GetBytes(EquipmentRateTests.MailOrder)),
        ("DME Rural Zip Code Quarter 4 2026.csv", Encoding.UTF8.GetBytes("STATE,DMEPOS RURAL ZIP CODE,YEAR/QTR\r\nXX,ZIPCD,202604\r\n")),
        ("Former CBA ZIP Code File  - OCT2026.csv", Encoding.UTF8.GetBytes(
            "\"Equipment,\",,,,\r\n,,,,\r\nCBA State,CBA ZIP Code,CBA Name Short,CBA Name,Year/Qtr\r\nXX,ZIPCB,\"Near, XX\",\"Nearby, XX\",202604\r\n")));
}
