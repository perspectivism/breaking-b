using System.Text;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// The clinical laboratory fee schedule source, read from synthetic files in the published layout. Codes are HCPCS
/// Level II or the shape of a Level I code built at run time; every amount is made up.
/// </summary>
public sealed class LabSourceTests
{
    internal const string Member = "PUF_CLFS_CY2026_Q4V1.csv";
    internal const string FirstQuarterMember = "CLFS 2026 Q1V1.csv";

    [Theory]
    [Trait("Req", "ING-04")]
    [Trait("Req", "CPT-09")]
    [InlineData(Member)]
    [InlineData(FirstQuarterMember)]
    public void Rows_keep_the_code_modifier_date_indicator_and_rate_and_drop_level_one_without_a_license(string member)
    {
        var file = Csv(Row("G0480"), Row("G0480", "QW"), Row("G0476", effective: "20261101", indicator: "L", rate: "00000.00"), Row(Files.LevelOneShape));
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((member, file))));
        var mapped = new MappedFile(archive, Definition().Files[0], keepLevelOne: false, mayHoldLevelOne: true);

        Assert.Equal(
            ["G0480||2026-10-01|N|12.34", "G0480|QW|2026-10-01|N|12.34", "G0476||2026-11-01|L|0.00"],
            mapped.Read().Select(Flat));
        Assert.Equal(1, mapped.LevelOneRowsDropped);
    }

    [Fact]
    [Trait("Req", "CPT-02")]
    [Trait("Req", "CPT-09")]
    public void Level_I_rows_have_a_short_and_a_long_description_and_the_filtered_copy_has_neither()
    {
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((Member, Csv(Row("G0480"), Row(Files.LevelOneShape))))));
        var descriptions = Definition().Files[1];
        Assert.Equal([$"{Files.LevelOneShape}||MADE UP|MADE UP IN FULL"], new MappedFile(archive, descriptions, keepLevelOne: true, mayHoldLevelOne: true).Read().Select(Flat));
        Assert.Empty(new MappedFile(archive, descriptions, keepLevelOne: false, mayHoldLevelOne: true).Read());

        using var copy = new MemoryStream();
        MappedFile.WriteFiltered([.. Definition().Files.Select(f => new MappedFile(archive, f, keepLevelOne: false, mayHoldLevelOne: true))], copy);
        var text = Encoding.UTF8.GetString(copy.ToArray());
        Assert.Contains("G0480", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Files.LevelOneShape, text, StringComparison.Ordinal);
        Assert.DoesNotContain("IN FULL", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void An_indicator_outside_the_documented_values_is_refused()
    {
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((Member, Csv(Row("G0480", indicator: "X"))))));
        var file = new MappedFile(archive, Definition().Files[0], keepLevelOne: false, mayHoldLevelOne: true);
        Assert.Contains("is not a listed value", Assert.Throws<ContentException>(() => file.Read().ToList()).Message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "ING-21")]
    [Trait("Req", "ING-02")]
    [InlineData("http://www.cms.gov/apps/ama/license.asp?file=/files/zip/26clabq4.zip", "https://www.cms.gov/files/zip/26clabq4.zip")]
    [InlineData("https://www.cms.gov/apps/ama/license.asp?file=/files/zip/26clabq4.zip", "https://www.cms.gov/files/zip/26clabq4.zip")]
    [InlineData("http://example.com/apps/ama/license.asp?file=/files/zip/26clabq4.zip", null)]
    [InlineData("http://www.cms.gov:8080/apps/ama/license.asp?file=/files/zip/26clabq4.zip", null)]
    // User information in the link, split so no line reads as an email address.
    [InlineData("http://user" + "@" + "www.cms.gov/apps/ama/license.asp?file=/files/zip/26clabq4.zip", null)]
    public void A_release_page_license_link_on_its_own_host_is_read_over_https(string href, string? file)
    {
        var definition = Definition();
        var listed = Assert.Single(Discovery.Read(definition, new Uri(FakeCms.LabPage), "<main><a href='/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files/26clabq4'>26CLABQ4</a></main>"));
        Assert.Equal((2026, 10), (listed.Year, listed.Month));
        Assert.Null(listed.File);

        var release = Discovery.ReadReleasePage(definition, listed, $"<main><a href='{href}'>26CLABQ4</a></main>");
        Assert.True(release.NeedsLicense);
        Assert.Equal(file, release.File?.AbsoluteUri);
        Assert.Equal(file is null ? "http" : "https", release.Link.Scheme);
    }

    [Fact]
    [Trait("Req", "ING-02")]
    public void A_plain_http_page_does_not_make_its_links_https()
    {
        var listed = Assert.Single(Discovery.Read(
            Definition(),
            new Uri(FakeCms.LabPage.Replace("https:", "http:", StringComparison.Ordinal)),
            "<main><a href='http://www.cms.gov/apps/ama/license.asp?file=/files/zip/26clabq4.zip'>26CLABQ4</a></main>"));
        Assert.Equal("http", listed.Link.Scheme);
        Assert.Null(listed.File);
    }

    /// <summary>The comma-separated copy: a title line and a blank line above the column names.</summary>
    internal static byte[] Csv(params string[] rows) => Encoding.UTF8.GetBytes(string.Join(
        "\r\n",
        ["MADE UP CLINICAL LABORATORY FEE SCHEDULE TITLE,,,,,,,,", ",,,,,,,,", "YEAR,HCPCS,MOD,EFF_DATE,INDICATOR,RATE,SHORTDESC,LONGDESC,EXTENDEDLONGDESC", .. rows]) + "\r\n");

    internal static string Row(string code, string modifier = "", string effective = "20261001", string indicator = "N", string rate = "00012.34") =>
        $"2026,{code},{modifier},{effective},{indicator},{rate},MADE UP,MADE UP LONGER,MADE UP IN FULL";

    private static SourceDefinition Definition() => SourceDefinition.Parse(Repository.Source("clinical-lab"));

    private static string Flat(SourceRecord record) => string.Join('|', record.Fields.Values.Select(v => v.Kind == ValueKind.Present
        ? v.Value is DateOnly d ? d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : Convert.ToString(v.Value, System.Globalization.CultureInfo.InvariantCulture)
        : ""));
}
