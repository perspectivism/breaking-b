using System.Globalization;
using System.Text;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// The two files that place a ZIP code in a CBSA (PS-06): CMS's county to CBSA crosswalk, published with each year's ASC
/// wage index, and the Census Bureau's ZCTA to county relationship file, read from synthetic files in their published
/// layouts as the 2026 and 2027 archives and the 2020 relationship file have them. Every code and county is made up, and
/// every five-digit value is built at run time.
/// </summary>
public sealed class ZipCbsaSourceTests
{
    private const string CrosswalkHeader =
        "FIPS Code,,County Name,State,CY 2025 CBSA,CY 2025 CBSA Name,Final CY 2026 CBSA,Final CY 2026 CBSA Name,CY 2025 ASC Wage Index,Unadjusted CY 2026 ASC Wage Index,Final CY 2026 ASC Wage Index with 5% Cap";

    private const string CensusHeader =
        "OID_ZCTA5_20|GEOID_ZCTA5_20|NAMELSAD_ZCTA5_20|AREALAND_ZCTA5_20|AREAWATER_ZCTA5_20|MTFCC_ZCTA5_20|CLASSFP_ZCTA5_20|FUNCSTAT_ZCTA5_20|OID_COUNTY_20|GEOID_COUNTY_20|NAMELSAD_COUNTY_20|AREALAND_COUNTY_20|AREAWATER_COUNTY_20|MTFCC_COUNTY_20|CLASSFP_COUNTY_20|FUNCSTAT_COUNTY_20|AREALAND_PART|AREAWATER_PART";

    internal const string CensusFile = "tab20_zcta520_county20_natl.txt";

    internal const string CensusFolder = "https://www2.census.gov/geo/docs/maps-data/data/rel2020/zcta520/";

    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Req", "GEO-03")]
    public void The_crosswalk_gives_each_county_its_final_cbsa_and_stops_at_the_notes()
    {
        var file = Crosswalk(
            $"{Five(1001)},*,SOMEWHERE,AL,{Five(10000)},\"Somewhere, AL\",{Five(10000)},\"Somewhere, AL\",0.8,0.7,0.8",
            $"{Five(1005)},,ELSEWHERE,AL,01,ALABAMA,01,ALABAMA,0.6,0.6,0.6",
            $"{Five(1129)},**,TRANSITIONAL,AL,{Five(50001)},Transitional County,{Five(50001)},Transitional County,0.7,0.6,0.68",
            $"{Five(9110)},,PLANNING REGION ,CT,{Five(20000)},\"Region, CT\",{Five(20000)},\"Region, CT\",1.1,1.1,1.1");
        using var archive = new SourceArchive(new MemoryStream(Files.Zip(("508 Version 2026 NFRM ASC Wage Index/2026 NFRM ASC Wage Index County to CBSA Crosswalk - ASC Wage Index.11.20.2025.csv", file))));
        var mapped = new MappedFile(archive, Definition("asc-wage-index").Files[1], keepLevelOne: false, mayHoldLevelOne: false);
        Assert.Equal(
            [
                $"{Five(1001)}|capped|SOMEWHERE|AL|{Five(10000)}",
                $"{Five(1005)}|none|ELSEWHERE|AL|01",
                $"{Five(1129)}|transition|TRANSITIONAL|AL|{Five(50001)}",
                $"{Five(9110)}|none|PLANNING REGION|CT|{Five(20000)}",
            ],
            mapped.Read().Select(Flat));
    }

    [Theory]
    [Trait("Req", "PS-06")]
    [InlineData("2026 NFRM ASC Wage Index County to CBSA Crosswalk - ASC Wage Index.11.20.2025.csv", true)]
    [InlineData("2027 FR ASC Wage Index County to CBSA Crosswalk- FR 2027 ASC Wage Index.csv", true)]
    [InlineData("2027 FR ASC Wage Index County to CBSA Crosswalk- Transition CBSAs.csv", false)]
    [InlineData("2026 NFRM ASC Wage Index County to CBSA Crosswalk - Transition CBSAs.11.20.2025.csv", false)]
    public void The_crosswalk_is_found_by_the_names_each_year_gives_it(string name, bool found)
    {
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((name, Crosswalk()))));
        Assert.Equal(found, archive.Has(Definition("asc-wage-index").Files[1].Member));
    }

    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Req", "GEO-03")]
    [Trait("Req", "ING-04")]
    public void The_census_file_is_read_as_plain_text_separated_by_bars()
    {
        var file = Census(
            $"2|{Five(10001)}|ZCTA5 {Five(10001)}|1|0|G6350|B5|S|3|{Five(1001)}|Somewhere County|1|0|G4020|H1|A|1|0",
            $"4|{Five(10001)}|ZCTA5 {Five(10001)}|1|0|G6350|B5|S|5|{Five(1005)}|Elsewhere County|1|0|G4020|H1|A|1|0",
            $"||||||||5|{Five(1005)}|Elsewhere County|1|0|G4020|H1|A|1|0");
        using var archive = new SourceArchive(new MemoryStream(file), plainName: CensusFile);
        var mapped = new MappedFile(archive, Definition("zcta-county").Files[0], keepLevelOne: false, mayHoldLevelOne: false);
        Assert.Equal([$"{Five(10001)}|{Five(1001)}", $"{Five(10001)}|{Five(1005)}", $"|{Five(1005)}"], mapped.Read().Select(Flat));
    }

    [Fact]
    [Trait("Req", "ING-21")]
    public void A_plain_file_is_an_archive_of_one_file_and_a_zip_file_stays_one()
    {
        using (var plain = new SourceArchive(new MemoryStream(Census()), plainName: CensusFile))
        {
            Assert.Equal(CensusFile, plain.Find(@"tab20_zcta520_county20_natl\.txt"));
            Assert.False(plain.Has(@"other\.txt"));
            Assert.Contains("not named like", Assert.Throws<ContentException>(() => plain.Find(@"other\.txt")).Message, StringComparison.Ordinal);

            // Each reading starts from the top.
            using (var first = new StreamReader(plain.Open(CensusFile)))
            {
                Assert.StartsWith("OID", first.ReadLine()!.TrimStart('﻿'), StringComparison.Ordinal);
            }

            using var second = new StreamReader(plain.Open(CensusFile));
            Assert.StartsWith("OID", second.ReadLine()!.TrimStart('﻿'), StringComparison.Ordinal);
        }

        // An Admin may supply the file in a ZIP file (ING-21).
        using var zipped = new SourceArchive(new MemoryStream(Files.Zip((CensusFile, Census()))), plainName: "anything.txt");
        Assert.Equal(CensusFile, zipped.Find(@"tab20_zcta520_county20_natl\.txt"));

        // Without a name for it, a plain file is a damaged archive, as before.
        Assert.Throws<ContentException>(() => new SourceArchive(new MemoryStream(Census())));
    }

    [Fact]
    [Trait("Req", "ING-11")]
    public void The_relationship_file_is_found_in_its_census_folder()
    {
        // As the folder listed its files on 2026-12-12.
        const string html = """
            <pre><a href="/geo/docs/maps-data/data/rel2020/">Parent Directory</a>
            <a href="tab20_zcta510_zcta520_natl.txt">tab20_zcta510_zcta520_natl.txt</a>
            <a href="tab20_zcta520_county20_natl.txt">tab20_zcta520_county20_natl.txt</a>
            <a href="tab20_zcta520_cousub20_natl.txt">tab20_zcta520_cousub20_natl.txt</a></pre>
            """;
        var definition = Definition("zcta-county");
        var release = Assert.Single(Discovery.Read(definition, new Uri(definition.LandingPages[0]), html));
        Assert.Equal(
            ("ZIP code areas by county 2020", 2020, "https://www2.census.gov/geo/docs/maps-data/data/rel2020/zcta520/tab20_zcta520_county20_natl.txt"),
            (release.Name, release.Year, release.File?.AbsoluteUri));
        Assert.True(SourceLocations.OwnSite(definition, release.File!));
        Assert.Equal(DownloadFormat.Text, definition.Download.Format);
    }

    [Fact]
    [Trait("Req", "ING-20")]
    public void Terms_are_read_from_the_part_of_the_page_a_definition_names()
    {
        // The Census Bureau's pages have no main element; the definition names the part that states the terms.
        var definition = Definition("zcta-county");
        var html = $"""
            <html><body><nav>Menu</nav><div class="uscb-main-responsivegrid"><p>{definition.Terms.Quote} More.</p><form>Search</form></div></body></html>
            """;
        Assert.Null(PageText.Main(html));
        Assert.Equal($"{definition.Terms.Quote} More.", PageText.Main(html, definition.Terms.Part));
        Assert.Equal("main", Definition("asc-wage-index").Terms.Part);
    }

    [Fact]
    [Trait("Req", "ING-02")]
    public void The_census_hosts_are_official_and_a_census_file_stays_on_its_own_host()
    {
        Assert.True(Definitions.Hosts.Allows(new Uri("https://www2.census.gov/geo/docs/maps-data/data/rel2020/zcta520/tab20_zcta520_county20_natl.txt")));
        Assert.True(Definitions.Hosts.Allows(new Uri("https://www.census.gov/about/policies/open-gov.html")));
        Assert.False(Definitions.Hosts.AllowsRedirect(new Uri("https://www2.census.gov/a.txt"), new Uri("https://www.cms.gov/a.txt")));
        Assert.False(SourceLocations.OwnSite(Definition("zcta-county"), new Uri("https://www.cms.gov/files/zip/a.zip")));
    }

    /// <summary>The Census Bureau's open data page as it states its terms, in the part the definition names.</summary>
    internal static string CensusTerms => $"""<div class="uscb-main-responsivegrid"><p>{Definition("zcta-county").Terms.Quote}</p></div>""";

    /// <summary>A county in a CBSA, as a year's crosswalk lists it.</summary>
    internal static string County(string year) => $"{Five(1001)},,SOMEWHERE,AL,{Five(10000)},\"Somewhere, AL\",{Five(10000)},\"Somewhere, AL\",0.8,0.8,0.8";

    internal static string Five(int value) => value.ToString("D5", CultureInfo.InvariantCulture);

    /// <summary>The crosswalk as CMS writes it: a column of marks with no name, blank rows and notes below.</summary>
    internal static byte[] Crosswalk(params string[] rows) => Encoding.UTF8.GetBytes(
        string.Join("\r\n", [CrosswalkHeader, .. rows, ",,,,,,,,,,", "\"Notes: (*) Synthetic note.\",,,,,,,,,,", ",,,,,,,,,,"]) + "\r\n");

    /// <summary>The relationship file as the Census Bureau writes it: a byte order mark, and "|" between values.</summary>
    internal static byte[] Census(params string[] rows) => Encoding.UTF8.GetBytes("﻿" + string.Join("\r\n", [CensusHeader, .. rows]) + "\r\n");

    private static SourceDefinition Definition(string dataset) => SourceDefinition.Parse(Repository.Source(dataset));

    private static string Flat(SourceRecord record) => string.Join('|', record.Fields.Values.Select(v => v.Kind == ValueKind.Present
        ? Convert.ToString(v.Value, CultureInfo.InvariantCulture)
        : ""));
}
