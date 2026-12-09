using System.Text;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>The HCPCS file: fixed-width records of two kinds, some on several lines, that may quote licensed text.</summary>
public sealed class HcpcsTests : IAsyncLifetime
{
    internal const string Page = "https://www.cms.gov/medicare/coding-billing/healthcare-common-procedure-system/quarterly-update";
    private const string January = "January 2027 Alpha-Numeric HCPCS File (ZIP)";
    private const string Member = "HCPC2027_JAN_ANWEB_v2.txt";

    private const string Layout = """
          1.   Healthcare Common Procedure Coding System Code
                                         5      1      5    CHAR
          4.   HCPCS Modifier Code
                                         2      4      5    CHAR
          6.   HCPCS Record Identification Code
                                         1     11     11    CHAR
          7.   HCPCS Long Description
                                        80     12     91    CHAR
          8.   HCPCS Short Description
                                        28     92    119    CHAR
          9.   HCPCS Pricing Indicator Code
                                         2    120    121    CHAR
          10.  HCPCS Multiple Pricing Indicator Code
                                         1    128    128    CHAR
          16.  HCPCS Coverage Code
                                         1    230    230    CHAR
                                                            C = Carrier judgment
                                                            D = Special coverage instructions apply
                                                            I = Not payable by Medicare
                                                            M = Non-covered by Medicare
                                                            S = Non-covered by Medicare statute
          27.  HCPCS Code Added Date
                                         8    269    276    NUM
          29.  HCPCS Termination Date
                                         8    285    292    NUM
        """;

    private Bench _bench = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    internal static string[] Typical { get; } =
    [
        Line("A0428", '3', "First part of a description,", "Short text", coverage: 'D'),
        Line("A0428", '4', "and the rest of it."),
        Line("E0100", '3', "One line", "One", added: "19860101", last: "20201231"),
        Line("   NU", '7', "New", "New item"),
        Line("   NU", '8', "equipment"),
        string.Empty,
    ];

    public async ValueTask InitializeAsync() => _bench = await Bench.CreateAsync("hcpcs");

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "CODE-01")]
    [Trait("Req", "CODE-03")]
    [Trait("Req", "CODE-05")]
    [Trait("Req", "CODE-06")]
    [Trait("Req", "MOD-01")]
    public async Task Codes_and_modifiers_are_loaded()
    {
        await LoadAsync(Release(Typical));
        Assert.Equal("published", await _bench.StatusAsync(January));
        Assert.Equal("[2027-01-01,2027-04-01)", await _bench.QueryAsync<string>("SELECT service_dates::text FROM release.release"));
        Assert.Equal(
            ["A0428|Short text|First part of a description, and the rest of it.|Special coverage instructions apply|46|A|2001-01-01||1", "E0100|One|One line|Carrier judgment|46|A|1986-01-01|2020-12-31|3"],
            await _bench.ListAsync<string>(
                "SELECT concat_ws('|', code, short_description, long_description, coverage, pricing, multiple_pricing, added, coalesce(last_day::text, ''), source_row) FROM ref.hcpcs_code ORDER BY code"));
        Assert.Equal(
            ["NU|New item|New equipment|4"],
            await _bench.ListAsync<string>("SELECT concat_ws('|', modifier, short_description, long_description, source_row) FROM ref.hcpcs_modifier"));
    }

    [Fact]
    [Trait("Req", "ING-02")]
    public async Task Day_cms_updated_the_file_is_recorded()
    {
        _bench.Cms.File("/files/zip/january.zip", Release(Typical));
        _bench.Cms.Page(Page, $"<ul><li><a href='/files/zip/january.zip'>{January}</a> - <span>Updated </span>11/24/2026</li></ul>");
        await _bench.CheckAsync();
        Assert.Equal("2026-11-24", await _bench.QueryAsync<string>("SELECT publisher_date::text FROM release.release"));
    }

    [Fact]
    [Trait("Req", "CODE-02")]
    [Trait("Req", "CPT-09")]
    public async Task Licensed_content_is_neither_loaded_nor_archived()
    {
        await LoadAsync(Release(
            Line(Files.LevelOneShape, '3', "secret", "secret"),
            Line(Files.LevelOneShape, '4', "secret"),
            Line("A0428", '3', "secret, such", "Kept"),
            Line("A0428", '4', $"as {Files.LevelOneShape}."),
            Line("E0100", '3', "Kept too", $"see {Files.LevelOneShape[1..]}T") + "secret",
            Line($"   {Files.LevelOneShape[3..]}", '7', "secret", "secret"),
            Line("   NU", '7', "New equipment", "New") + "secret"));
        Assert.Equal("published", await _bench.StatusAsync(January));
        Assert.Equal(
            ["A0428|Kept|", "E0100||Kept too"],
            await _bench.ListAsync<string>("SELECT code || '|' || coalesce(short_description, '') || '|' || coalesce(long_description, '') FROM ref.hcpcs_code ORDER BY code"));
        Assert.Equal(["NU"], await _bench.ListAsync<string>("SELECT modifier FROM ref.hcpcs_modifier"));

        var archived = await File.ReadAllBytesAsync(Assert.Single(_bench.Archived), Cancel);
        using var zip = new SourceArchive(new MemoryStream(archived));
        using var reader = new StreamReader(zip.Open(Member));
        var text = await reader.ReadToEndAsync(Cancel);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Files.LevelOneShape[1..], text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "CPT-09")]
    public async Task Filtered_copy_reads_the_same()
    {
        var original = Release([Line(Files.LevelOneShape, '3', "secret"), .. Typical, Line("G0001", '3', $"about {Files.LevelOneShape}", "Kept")]);
        await LoadAsync(original);
        var archived = await File.ReadAllBytesAsync(Assert.Single(_bench.Archived), Cancel);
        foreach (var table in new[] { "hcpcs_code", "hcpcs_modifier" })
        {
            Assert.Equal(Records(table, original), Records(table, archived));
        }
    }

    [Theory]
    [Trait("Req", "CODE-03")]
    [InlineData("128    128", "129    129")]
    [InlineData("1     11     11", "1     10     10")]
    [InlineData("C = Carrier judgment", "C = Something else")]
    public async Task Layout_that_no_longer_fits_holds_the_release(string from, string to)
    {
        await LoadAsync(Release(Layout.Replace(from, to, StringComparison.Ordinal), Typical));
        Assert.Equal("held layout", await _bench.StatusAsync(January));
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void Records_out_of_place_are_refused()
    {
        Refused("the kind of record is unknown", [.. Typical, Line("E0110", '9', "New kind")]);
        Refused("the record continues no other", Line("A0428", '4', "and the rest of it."));
        Refused("the record continues no other", Line("A0428", '3', "One"), Line("E0100", '4', "another"));
        Refused("the record continues no other", Line("A0428", '3', "One"), string.Empty, Line("A0428", '4', "after a gap"));
        Refused("the record continues no other", Line("A0428", '3', "One"), Line("   NU", '7', "New"), Line("A0428", '4', "after a modifier"));
        Refused("is not a listed value", Line("A0428", '3', "One", coverage: 'X'));
        Refused("is not a date", Line("A0428", '3', "One", added: "20011301"));
        Refused("is blank", Line("A0428", '3', "One", added: "        "));

        static void Refused(string why, params string[] lines) =>
            Assert.Contains(why, Assert.Throws<ContentException>(() => Records("hcpcs_code", Release(lines))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Link_must_name_the_first_month_of_a_quarter()
    {
        var file = Open("hcpcs_code", Release(Typical));
        Assert.Throws<ContentException>(() => file.ServiceDates(new(2027, 2)));
        Assert.Throws<ContentException>(() => file.ServiceDates(new(2027)));
    }

    [Theory]
    [InlineData("first: \"3\"", "first: \"\"")]
    [InlineData("next: \"4\"", "next: \"3\"")]
    [InlineData("next: \"4\"", "next: \"44\"")]
    [InlineData("next: \"4\"\n", "")]
    [InlineData("type: description\n        blankIsMissing: true", "type: description")]
    [InlineData("type: date\n        blankIsMissing: true", "type: date\n        blankIsMissing: true\n        continues: true")]
    [InlineData("type: modifier", "type: text")]
    public void Definition_that_makes_no_sense_is_refused(string from, string to)
    {
        var yaml = Repository.Source("hcpcs");
        Assert.Contains(from, yaml, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => SourceDefinition.Parse(yaml.Replace(from, to, StringComparison.Ordinal)));
    }

    /// <summary>A line in the published layout.</summary>
    internal static string Line(string code, char kind, string description, string shortDescription = "", char coverage = 'C', string added = "20010101", string last = "") =>
        $"{code,-5}00100{kind}{description,-80}{shortDescription,-28}46".PadRight(127) + "A" + "".PadRight(101) + coverage + "".PadRight(38) + $"{added,-8}{"",-8}{last,-8}N";

    internal static byte[] Release(params string[] lines) => Release(Layout, lines);

    private static byte[] Release(string layout, string[] lines) => Files.Zip(
        ("padding", new byte[100_000]),
        (Member, Encoding.UTF8.GetBytes(string.Join("\r\n", lines) + "\r\n")),
        ("HCPC2027_recordlayout.txt", Encoding.UTF8.GetBytes(layout)));

    private static MappedFile Open(string table, byte[] zip) =>
        new(new SourceArchive(new MemoryStream(zip)), SourceDefinition.Parse(Repository.Source("hcpcs")).Files.Single(f => f.Table == table), false, true);

    private static List<string> Records(string table, byte[] zip) =>
        [.. Open(table, zip).Read().Select(r => $"{r.Row}: {string.Join(", ", r.Fields.OrderBy(f => f.Key).Select(f => $"{f.Key} {f.Value}"))}")];

    private async Task LoadAsync(byte[] release)
    {
        _bench.Cms.File("/files/zip/january.zip", release);
        _bench.Cms.Links(Page, (January, "/files/zip/january.zip"));
        await _bench.CheckAsync();
    }
}
