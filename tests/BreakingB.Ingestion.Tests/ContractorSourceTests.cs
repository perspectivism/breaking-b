using System.Globalization;
using System.Text;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// First Coast's contractor-priced fees for Florida (PS-09), read from synthetic files in the published layout: a
/// tab-separated copy without column names, one file for each locality. Codes are HCPCS Level II or the shape of a
/// Level I code built at run time; every amount is made up.
/// </summary>
public sealed class ContractorSourceTests
{
    internal const string Page = "https://medicare.fcso.com/fees";
    internal const string Member = "mpfsdb-fl04-c-2026.txt";
    internal const string Terms = "https://medicare.fcso.com/help-and-references/terms-use";

    /// <summary>The words of First Coast's terms the source definition rests on, in the page's article as since July 2026.</summary>
    internal const string TermsText =
        "<article><p>You may download and make copies of the content and other downloadable items displayed on this site for personal, noncommercial use only, provided that you keep the notices.</p></article>";

    [Fact]
    [Trait("Req", "PS-09")]
    [Trait("Req", "CPT-09")]
    public void Rows_keep_the_contractor_locality_note_code_modifier_and_amounts_and_drop_level_one_without_a_license()
    {
        var file = Text(
            Row("", "G0480", "", "12.34"),
            Row("#", "G0480", "", "10"),
            Row("C", "R0070", "TC", "2323.9"),
            "",
            Row("", Files.LevelOneShape, "", "1.00"));
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((Member, file))));
        var mapped = new MappedFile(archive, Definition().Files[0], keepLevelOne: false, mayHoldLevelOne: true);

        Assert.Equal(
            [
                "09102|04|none|G0480||12.34|11.72|13.48",
                "09102|04|facility|G0480||10|11.72|13.48",
                "09102|04|opps_cap|R0070|TC|2323.9|11.72|13.48",
            ],
            mapped.Read().Select(Flat));
        Assert.Equal(1, mapped.LevelOneRowsDropped);
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("X", "is not a listed value")]
    [InlineData("##", "is not a listed value")]
    public void A_note_outside_the_legend_is_refused(string note, string message)
    {
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((Member, Text(Row(note, "G0480", "", "1.00"))))));
        var file = new MappedFile(archive, Definition().Files[0], keepLevelOne: false, mayHoldLevelOne: true);
        Assert.Contains(message, Assert.Throws<ContentException>(() => file.Read().ToList()).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_row_with_a_missing_amount_is_refused()
    {
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((Member, Encoding.UTF8.GetBytes("\tG0480\t\t1.00\t0.95\r\n")))));
        var file = new MappedFile(archive, Definition().Files[0], keepLevelOne: false, mayHoldLevelOne: true);
        Assert.Throws<ContentException>(() => file.Read().ToList());
    }

    [Fact]
    [Trait("Req", "ING-11")]
    [Trait("Req", "PS-09")]
    public void Each_locality_file_of_a_year_is_a_part_named_from_its_address()
    {
        // The page's layout: a year's heading, then a line for each locality with the archive and a PDF, both "Download";
        // earlier years have one Florida file, which names no locality.
        const string html = """
            <main>
            <h3>2026</h3>
            <p>Loc 03 <a href="/data/fees/2026/mpfsdb-fl03-c-2026.zip">Download</a> | <a href="/data/fees/2026/mpfsdb-fl03-c-2026.pdf">Download</a></p>
            <p>Loc 04 <a href="/data/fees/2026/mpfsdb-fl04-c-2026.zip">Download</a> | <a href="/data/fees/2026/mpfsdb-fl04-c-2026.pdf">Download</a></p>
            <p>Loc 99 <a href="/data/fees/2026/mpfsdb-fl99-c-2026.zip">Download</a> | <a href="/data/fees/2026/mpfsdb-fl99-c-2026.pdf">Download</a></p>
            <p>Puerto Rico <a href="/data/fees/2026/mpfsdb-pr-c-2026.zip">Download</a></p>
            <h3>2024</h3>
            <p>Florida <a href="/data/fees/2024/mpfsdb-fl-c-2024.zip">Download</a></p>
            </main>
            """;

        var listed = Discovery.Read(Definition(), new Uri(Page), html);

        Assert.Equal(
            [
                "First Coast contractor-priced fees 2026, Florida locality 03|2026|https://medicare.fcso.com/data/fees/2026/mpfsdb-fl03-c-2026.zip",
                "First Coast contractor-priced fees 2026, Florida locality 04|2026|https://medicare.fcso.com/data/fees/2026/mpfsdb-fl04-c-2026.zip",
                "First Coast contractor-priced fees 2026, Florida locality 99|2026|https://medicare.fcso.com/data/fees/2026/mpfsdb-fl99-c-2026.zip",
            ],
            listed.Select(r => $"{r.Name}|{r.Year}|{r.File?.AbsoluteUri}"));
        Assert.All(listed, r => Assert.Equal("First Coast contractor-priced fees 2026, Florida", r.PartOf));
        Assert.All(listed, r => Assert.Null(r.Month));
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("      locality: { fromMember: locality, type: text }", "      locality: { fromMember: county, type: text }", "has no (county) group")]
    [InlineData("      locality: { fromMember: locality, type: text }", "      locality: { fromMember: locality, value: \"04\", type: text }", "locality")]
    [InlineData("      contractor: { value: \"09102\", type: text }", "      contractor: { value: \"09102\", start: 7, type: text }", "contractor")]
    [InlineData("      par: { column: PAR AMOUNT, start: 4, type: money }", "      par: { column: PAR AMOUNT, type: money }", "needs start only")]
    [InlineData("      par: { column: PAR AMOUNT, start: 4, type: money }", "      par: { column: PAR AMOUNT, start: 5, type: money }", "reads one column twice")]
    public void A_headerless_mapping_that_does_not_say_where_each_field_is_is_refused(string from, string to, string message)
    {
        var yaml = Repository.Source("contractor-fees-first-coast");
        Assert.Contains(from, yaml, StringComparison.Ordinal);
        Assert.Contains(message, Assert.Throws<InvalidDataException>(() => SourceDefinition.Parse(yaml.Replace(from, to, StringComparison.Ordinal))).Message, StringComparison.Ordinal);
    }

    /// <summary>The tab-separated copy: no column names, lines ending in a carriage return and a line feed.</summary>
    internal static byte[] Text(params string[] rows) => Encoding.UTF8.GetBytes(string.Join("\r\n", rows) + "\r\n");

    internal static string Row(string note, string code, string modifier, string par, string nonpar = "11.72", string limitingCharge = "13.48") =>
        $"{note}\t{code}\t{modifier}\t{par}\t{nonpar}\t{limitingCharge}";

    private static SourceDefinition Definition() => SourceDefinition.Parse(Repository.Source("contractor-fees-first-coast"));

    private static string Flat(SourceRecord record) => string.Join('|', record.Fields.Values.Select(v => v.Kind == ValueKind.Present
        ? Convert.ToString(v.Value, CultureInfo.InvariantCulture)
        : ""));
}
