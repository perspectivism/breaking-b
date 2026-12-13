using System.Globalization;
using System.Text;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// What a hospital the OPPS impact file does not list is priced from (PS-06, ADR 0044): the inpatient final rule's wage
/// index tables 3 and 4A, in the tab-separated layout of FY 2026 and FY 2027 read on 2026-12-13, and CMS's monthly
/// hospital enrollments as data.cms.gov's catalog lists them. Areas, counties, values and hospitals are synthetic.
/// </summary>
public sealed class IppsSourceTests
{
    private static readonly string Area = $"1{new string('0', 4)}";
    private static readonly string County = 1013.ToString("D5", CultureInfo.InvariantCulture);
    private static readonly Encoding Latin1 = Encoding.Latin1;

    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Req", "ING-11")]
    public void Each_fiscal_years_tables_are_found_on_its_rule_page_for_the_calendar_year_of_its_number()
    {
        // As the two pages link them: the year's anchor texts differ in spacing and in naming the correction notice.
        const string fy2026 = """
            <main><p><a href="/files/zip/fy2026-ipps-fr-tables-2-3-4a-4b.zip"><strong>FY 2026 Tables 2, 3 and 4A and 4B (Wage Index Tables)(Final Rule)</strong> (ZIP)</a><strong>:</strong></p>
            <p><a href="/files/zip/fy2026-ipps-fr-table-5.zip">FY 2026 Table 5 (Final Rule) (ZIP)</a></p></main>
            """;
        const string fy2027 = """
            <main><a href="/files/zip/fy2027-ipps-fr-tables-2-3-4a-4b.zip"><strong>FY 2027 Tables 2, 3 and 4A and 4B (Wage Index Tables) (Final Rule and Correction Notice)</strong> (ZIP)</a></main>
            """;
        var definition = Definition("ipps-wage-index");
        var found = Discovery.Read(definition, new Uri(definition.LandingPages[0]), fy2026)
            .Concat(Discovery.Read(definition, new Uri(definition.LandingPages[1]), fy2027));
        Assert.Equal(
            [
                ("IPPS wage index tables FY 2026", 2026, "https://www.cms.gov/files/zip/fy2026-ipps-fr-tables-2-3-4a-4b.zip"),
                ("IPPS wage index tables FY 2027", 2027, "https://www.cms.gov/files/zip/fy2027-ipps-fr-tables-2-3-4a-4b.zip"),
            ],
            found.Select(r => (r.Name, r.Year, r.File!.AbsoluteUri)));

        // FY 2026's wage index is the OPPS's for calendar year 2026 (90 FR 53448, section II.C).
        using var archive = new SourceArchive(new MemoryStream(Tables2026()));
        var mapped = new MappedFile(archive, definition.Files[0], keepLevelOne: false, mayHoldLevelOne: false);
        Assert.Equal(new DateOnly(2026, 1, 1), mapped.ServiceDates(new LinkDates(2026, null))!.Value.From);
    }

    [Fact]
    [Trait("Req", "PS-06")]
    public void Table_3_gives_each_area_and_states_rows_with_the_floors_and_stops_at_its_notes()
    {
        using var archive = new SourceArchive(new MemoryStream(Tables2026()));
        var mapped = new MappedFile(archive, Definition("ipps-wage-index").Files[0], keepLevelOne: false, mayHoldLevelOne: false);
        Assert.Equal("CMS-1833-F Tables 3.txt", mapped.Member);
        Assert.Equal(
            ["01|01|0.7393|0.7393|", "04|19|||", "40|40|0.2382|0.2382|0.3142", $"{Area}|01|0.8512|0.8601|"],
            mapped.Read().Select(Flat));
    }

    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Req", "ING-05")]
    public void Table_4a_gives_each_countys_out_migration_adjustment_and_identical_copies_of_a_table_count_once()
    {
        using (var archive = new SourceArchive(new MemoryStream(Tables2026())))
        {
            var mapped = new MappedFile(archive, Definition("ipps-wage-index").Files[1], keepLevelOne: false, mayHoldLevelOne: false);
            Assert.Equal([$"{County}|0.0065"], mapped.Read().Select(Flat));
        }

        // FY 2027's archive holds each table under the final rule's name and the correction notice's, the same bytes.
        var table3 = Table3("FY 2027");
        var table4a = Table4A("FY 2027");
        var copies = Files.Zip(("CMS-1849-CN Table 3.txt", table3), ("CMS-1849-F Table 3.txt", table3), ("CMS-1849-CN Table 4A.txt", table4a), ("CMS-1849-F Table 4A.txt", table4a), ("CMS-1849-F Table 4B.txt", [1]));
        using (var archive = new SourceArchive(new MemoryStream(copies)))
        {
            Assert.Equal(4, new MappedFile(archive, Definition("ipps-wage-index").Files[0], keepLevelOne: false, mayHoldLevelOne: false).Read().Count());
            Assert.Single(new MappedFile(archive, Definition("ipps-wage-index").Files[1], keepLevelOne: false, mayHoldLevelOne: false).Read());
        }

        // Tables that differ are two, and neither is chosen.
        var differing = Files.Zip(("CMS-1849-CN Table 3.txt", table3), ("CMS-1849-F Table 3.txt", Table3("FY 2027", "0.8513")));
        using var other = new SourceArchive(new MemoryStream(differing));
        Assert.Contains("2 files named like", Assert.Throws<ContentException>(() => other.Find(Definition("ipps-wage-index").Files[0].Member)).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "PS-06")]
    [Trait("Req", "ING-11")]
    public void Hospital_enrollments_are_listed_by_month_from_the_catalog_and_read_by_ccn()
    {
        var definition = Definition("hospital-enrollments");
        Assert.Equal(CatalogFormat.Dcat, definition.Catalog);
        var releases = Discovery.ReadCatalog(definition, new Uri(ProviderTaxonomySourceTests.Catalog), ProviderTaxonomySourceTests.CatalogOf(
            ProviderTaxonomySourceTests.Entry("Hospital Enrollments : 2026-11-01", "2026-11-12", ProviderTaxonomySourceTests.Csv("2026-11/a/Hospital_Enrollments_2026.11.12.csv")),
            ProviderTaxonomySourceTests.Entry("Hospital Enrollments : 2022-11-21", "2022-12-01", ProviderTaxonomySourceTests.Csv("2022-12/b/Hospital_Enrollments.csv"))));
        Assert.Equal([("Hospital enrollments 2026-11", 2026, 11)], releases.Select(r => (r.Name, r.Year, r.Month ?? 0)));

        var file = Encoding.UTF8.GetBytes(string.Join("\r\n",
        [
            EnrollmentHeader,
            Enrollment("O20000000000001", "990005", "SYNTHETIC CHILDRENS HOSPITAL CORPORATION", "SYNTHETIC CHILDRENS HOSPITAL"),
            Enrollment("O20000000000002", "", "SYNTHETIC CLINIC GROUP", ""),
        ]) + "\r\n");
        using var archive = new SourceArchive(new MemoryStream(file), plainName: "Hospital_Enrollments_2026.11.12.csv");
        var mapped = new MappedFile(archive, definition.Files[0], keepLevelOne: false, mayHoldLevelOne: false);
        Assert.Equal(
            ["O20000000000001|990005|SYNTHETIC CHILDRENS HOSPITAL CORPORATION|SYNTHETIC CHILDRENS HOSPITAL|00-09|AL", "O20000000000002||SYNTHETIC CLINIC GROUP||00-09|AL"],
            mapped.Read().Select(Flat));
        Assert.Equal(new DateOnly(2026, 11, 1), mapped.ServiceDates(new LinkDates(2026, 11))!.Value.From);
    }

    /// <summary>The FY 2026 archive's members: tables 2 to 4B as text, and the workbook.</summary>
    internal static byte[] Tables2026(string wageIndex = "0.8512") => Files.Zip(
        ("CMS-1833-F Tables 2.txt", Latin1.GetBytes("Table 2\r\n")),
        ("CMS-1833-F Tables 3.txt", Table3("FY 2026", wageIndex)),
        ("CMS-1833-F Tables 4a.txt", Table4A("FY 2026")),
        ("CMS-1833-F Tables 4b.txt", Latin1.GetBytes("Table 4B\r\n")),
        ("CMS-1833-F Tables 2, 3, 4A, 4B.xlsx", [1]));

    /// <summary>
    /// Table 3 as CMS writes it: a title row, footnote marks before some column names, a state's rural row (01), the
    /// rural area of one state listed under another (04 in 19) with no values, a state with an imputed floor above its
    /// rural wage index (40), an urban area, and the notes below, one of them in Latin-1.
    /// </summary>
    internal static byte[] Table3(string year, string wageIndex = "0.8512")
    {
        var number = year[3..];
        string[] header =
        [
            "CBSA", "Area Name", "State", "State Code", $"2{year} Average Hourly Wage", $"\"23-Year Average Hourly Wage ({int.Parse(number, CultureInfo.InvariantCulture) - 2}, {int.Parse(number, CultureInfo.InvariantCulture) - 1}, {number})\"",
            "Wage Index", "GAF", "Reclassified Wage Index", "Reclassified GAF", "State Imputed Floor", "Eligible for Frontier Wage Index",
            "Eligible for Rural Floor Wage Index", "Eligible for Imputed Floor Wage Index", "3Pre-Frontier and/or Pre-Rural Floor and/or Pre-Imputed Floor Wage Index",
            "Reclassified Wage Index Eligible for Frontier Wage Index", "Reclassified Wage Index Eligible for Rural Floor Wage Index",
            "Reclassified Wage Index Eligible for Imputed Floor Wage Index", "3Reclassified Wage Index Pre-Frontier and/or Pre-Rural Floor",
        ];
        string[] rows =
        [
            $"\"Table 3- WAGE INDEX TABLE BY CBSA  - {year}  (CONTAINS THE FOLLOWING DATA: AVERAGE HOURLY WAGE, WAGE INDEXES AND THE GAF.)\"",
            string.Join('\t', header),
            "01\tALABAMA\tAL\t01\t36.9782\t35.2469\t0.7393\t0.8131\t0.7393\t0.8131\t\t\t\t\t\t\t\t\t",
            "04\tARKANSAS\tAR\t19\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t",
            "40\tPUERTO RICO\tPR\t40\t11.9\t11.4\t0.2382\t0.3740\t0.2382\t0.3740\t0.3142\t\t\t\t\t\t\t\t",
            $"{Area}\t\"Somewhere, AL\"\tAL\t01\t40.1\t39.2\t{wageIndex}\t0.8955\t0.8601\t0.9020\t\t\tY\t\t0.8\t\t\t\t0.86",
            new string('\t', 18),
            "\"1This area has no average hourly wage because there are no short-term, acute care hospital wage data for the area.\"",
            "\"2A blank indicates this area has no average hourly wage. Áreas\"",
            "3Wage index includes rural floor budget neutrality adjustment",
        ];
        return Latin1.GetBytes(string.Join("\r\n", rows) + "\r\n");
    }

    /// <summary>Table 4A as CMS writes it: a title row, then one row for each county.</summary>
    internal static byte[] Table4A(string year) => Latin1.GetBytes(string.Join("\r\n",
    [
        $"TABLE 4A- LIST OF COUNTIES ELIGIBLE FOR THE OUT-MIGRATION ADJUSTMENT UNDER SECTION 1886(d)(13) OF THE ACT - {year} FINAL RULE\t\t\t\t\t",
        $"FIPS County Code\tCounty Name\tState\tState Code\tFiscal Year Begin of Adjustment\t{year} Out Migration Adjustment",
        $"{County}\tSYNTHETIC\tAL\t01\t{year.Replace(" ", string.Empty, StringComparison.Ordinal)}\t0.0065",
    ]) + "\r\n");

    private const string EnrollmentHeader =
        "\"ENROLLMENT ID\",\"ENROLLMENT STATE\",\"PROVIDER TYPE CODE\",\"PROVIDER TYPE TEXT\",\"NPI\",\"MULTIPLE NPI FLAG\",\"CCN\",\"ASSOCIATE ID\",\"ORGANIZATION NAME\",\"DOING BUSINESS AS NAME\",\"INCORPORATION DATE\",\"INCORPORATION STATE\",\"ORGANIZATION TYPE STRUCTURE\",\"ORGANIZATION OTHER TYPE TEXT\",\"PROPRIETARY NONPROFIT\",\"ADDRESS LINE 1\",\"ADDRESS LINE 2\",\"CITY\",\"STATE\",\"ZIP CODE\",\"PRACTICE LOCATION TYPE\",\"LOCATION OTHER TYPE TEXT\",\"SUBGROUP - GENERAL\",\"SUBGROUP - ACUTE CARE\",\"SUBGROUP - ALCOHOL DRUG\",\"SUBGROUP - CHILDRENS\",\"SUBGROUP - LONG-TERM\",\"SUBGROUP - PSYCHIATRIC\",\"SUBGROUP - REHABILITATION\",\"SUBGROUP - SHORT-TERM\",\"SUBGROUP - SWING-BED APPROVED\",\"SUBGROUP - PSYCHIATRIC UNIT\",\"SUBGROUP - REHABILITATION UNIT\",\"SUBGROUP - SPECIALTY HOSPITAL\",\"SUBGROUP - OTHER\",\"SUBGROUP - OTHER TEXT\",\"REH CONVERSION FLAG\",\"REH CONVERSION DATE\",\"CAH OR HOSPITAL CCN\"";

    internal static string Enrollment(string id, string ccn, string name, string dba) =>
        $"\"{id}\",\"AL\",\"00-09\",\"PART A PROVIDER - HOSPITAL\",\"1000000001\",\"N\",\"{ccn}\",\"1000000002\",\"{name}\",\"{dba}\",,,\"CORPORATION\",,\"N\",\"1 SYNTHETIC ST\",,\"SOMEWHERE\",\"AL\",\"{new string('0', 9)}\",\"MAIN/PRIMARY HOSPITAL LOCATION\",,\"N\",\"N\",\"N\",\"Y\",\"N\",\"N\",\"N\",\"N\",\"N\",\"N\",\"N\",\"N\",\"N\",,\"N\",,";

    /// <summary>An enrollments file in the layout of November 2026, with the rows given.</summary>
    internal static byte[] Enrollments(params string[] rows) => Encoding.UTF8.GetBytes(string.Join("\r\n", [EnrollmentHeader, .. rows]) + "\r\n");

    private static SourceDefinition Definition(string dataset) => SourceDefinition.Parse(Repository.Source(dataset));

    private static string Flat(SourceRecord record) => string.Join('|', record.Fields.Values.Select(v => v.Kind == ValueKind.Present
        ? Convert.ToString(v.Value, CultureInfo.InvariantCulture)
        : ""));
}
