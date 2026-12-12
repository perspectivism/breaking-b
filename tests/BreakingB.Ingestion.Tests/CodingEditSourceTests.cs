using System.Globalization;
using System.Text;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// The National Correct Coding Initiative (NCCI) edit sources: discovery from pages laid out as CMS lays them out, and
/// synthetic files in the published layouts. Codes are HCPCS Level II or the shape of a Level I code built at run time;
/// every unit limit and date is made up.
/// </summary>
public sealed class CodingEditSourceTests
{
    internal const string MuePage = "https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-medically-unlikely-edits-mues";
    internal const string MueArchive = "https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-medically-unlikely-edit-mue-archive";
    internal const string PtpPage = "https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-procedure-procedure-ptp-edits";
    internal const string AddOnPage = "https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-add-code-edits";
    internal const string MueMember = "MCR_MUE_PractitionerServices_Eff_01-01-2027_R1.csv";
    internal const string AddOnMember = "AOC_V2027Q1-F-MCR.txt";

    private static readonly string L1 = Files.LevelOneShape;

    /// <summary>The current tables, each in a list item with its dates beside it, as on CMS's page.</summary>
    internal static string MueLinks(string practitionerPath = "/files/zip/medicare-ncci-q1-2027-practitioner-services-mue-table.zip") =>
        $"""
        <ul>
        <li><a href="/files/zip/medicare-ncci-q1-2027-practitioner-mue-quarterly-additions-deletions-revisions.zip">Practitioner Services MUE Quarterly Additions, Deletions, and Revisions_R (ZIP)</a> - Effective January 1, 2027; Posted December 5, 2026</li>
        <li><a href="/files/zip/medicare-ncci-q1-2027-dme-supplier-services-mue-table.zip">DME Supplier Services MUE Table (ZIP)</a> - Effective January 1, 2027; Posted December 1, 2026</li>
        <li><a href="/files/zip/medicare-ncci-q1-2027-facility-outpatient-hospital-services-mue-table.zip">Facility Outpatient Hospital Services MUE Table_R1 (ZIP)</a> - Effective January 1, 2027; Posted December 5, 2026</li>
        <li><a href="{practitionerPath}">Practitioner Services MUE Table_R1 (ZIP)</a> - Effective January 1, 2027; Posted December 5, 2026</li>
        </ul>
        """;

    /// <summary>The archive: each link gives only the date, and its address the setting.</summary>
    internal const string MueArchiveLinks = """
        <p><a href="/files/zip/medicare-ncci-2026-q4-dme-supplier-services-mue-table.zip">Effective Oct. 1, 2026 (ZIP)</a><br>
        <a href="/files/zip/medicare-ncci-2026-q4-facility-outpatient-hospital-services-mue-table.zip">Effective Oct. 1, 2026 (ZIP)</a><br>
        <a href="/files/zip/medicare-ncci-2026-q4-practitioner-services-mue-table.zip">Effective Oct. 1, 2026 (ZIP)</a></p>
        """;

    /// <summary>A part of the complete PTP table: its link text quotes its first and last code pairs.</summary>
    internal static string PtpLink(string setting, string file, string version, int part, string effective = "January 1, 2027") =>
        $"<p><a href=\"/license/ama?file=/files/zip/medicare-ncci-q1-2027-{setting.ToLowerInvariant()}-ptp-edits-{file}-{version}-f{part}.zip\">"
        + $"{setting} PTP Edits {version} (475,118 Records) {L1}/{L1} -- {L1}/G0471</a> - Effective {effective}; Posted December 1, 2026</p>";

    [Fact]
    [Trait("Req", "ING-11")]
    [Trait("Req", "ING-20")]
    public void A_unit_limit_table_is_named_by_its_setting_and_quarter_and_needs_a_license_though_linked_directly()
    {
        var listed = Assert.Single(Discovery.Read(Definition("ncci-mue-practitioner"), new Uri(MuePage), MueLinks()));

        Assert.Equal("Practitioner Services MUE Table 2027 Q1", listed.Name);
        Assert.Equal((2027, 1, new DateOnly(2026, 12, 5)), (listed.Year, listed.Month, listed.Published));
        Assert.Equal("https://www.cms.gov/files/zip/medicare-ncci-q1-2027-practitioner-services-mue-table.zip", listed.File?.AbsoluteUri);
        Assert.True(listed.NeedsLicense);
        Assert.Null(listed.PartOf);
    }

    [Theory]
    [Trait("Req", "ING-11")]
    [InlineData("ncci-mue-practitioner", "Practitioner Services MUE Table 2026 Q4")]
    [InlineData("ncci-mue-outpatient-hospital", "Outpatient Hospital Services MUE Table 2026 Q4")]
    [InlineData("ncci-mue-dme-supplier", "DME Supplier Services MUE Table 2026 Q4")]
    public void The_archive_names_a_table_only_by_its_date_and_its_address_by_its_setting(string dataset, string name)
    {
        var listed = Assert.Single(Discovery.Read(Definition(dataset), new Uri(MueArchive), MueArchiveLinks));
        Assert.Equal((name, 2026, 10), (listed.Name, listed.Year, listed.Month));
    }

    [Fact]
    [Trait("Req", "ING-04")]
    [Trait("Req", "CPT-09")]
    public void Unit_limits_keep_the_code_units_indicator_and_rationale_and_drop_level_one_without_a_license()
    {
        var file = MueCsv(MueRow("G0471", "2", "2 Date of Service Edit: Policy"), MueRow("J2001", "40", "3 Date of Service Edit: Clinical"), MueRow("A4206", "0", "1 Line Edit"), MueRow(L1, "1", "1 Line Edit"));
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((MueMember, file))));
        var mapped = new MappedFile(archive, Definition("ncci-mue-practitioner").Files[0], keepLevelOne: false, mayHoldLevelOne: true);

        Assert.Equal(["G0471|2|2|CMS Policy", "J2001|40|3|CMS Policy", "A4206|0|1|CMS Policy"], mapped.Read().Select(Flat));
        Assert.Equal(1, mapped.LevelOneRowsDropped);
    }

    [Fact]
    [Trait("Req", "ING-20")]
    [Trait("Req", "ING-11")]
    public void A_ptp_part_is_named_from_its_version_and_part_never_from_its_link_text()
    {
        var page = string.Concat(Enumerable.Range(1, 4).Select(p => PtpLink("Practitioner", "ccipra", "v330r0", p)))
            + PtpLink("Hospital", "ccioph", "v330r0", 1)
            + "<p><a href=\"/files/zip/medicare-ncci-q1-2027-practitioner-ptp-quarterly-additions-deletions-revisions.zip\">Practitioner Services PTP Quarterly Additions, Deletions, and Revisions (ZIP)</a> - Effective January 1, 2027 - Posted December 1, 2026</p>"
            + PtpLink("Practitioner", "ccipra", "v323r0", 1, effective: "Oct. &nbsp;1, 2026");

        var listed = Discovery.Read(Definition("ncci-ptp-practitioner"), new Uri(PtpPage), page);

        Assert.Equal(
            [
                "Practitioner PTP Edits v330r0 part 1|Practitioner PTP Edits v330r0|2027-1",
                "Practitioner PTP Edits v330r0 part 2|Practitioner PTP Edits v330r0|2027-1",
                "Practitioner PTP Edits v330r0 part 3|Practitioner PTP Edits v330r0|2027-1",
                "Practitioner PTP Edits v330r0 part 4|Practitioner PTP Edits v330r0|2027-1",
                "Practitioner PTP Edits v323r0 part 1|Practitioner PTP Edits v323r0|2026-10",
            ],
            listed.Select(r => $"{r.Name}|{r.PartOf}|{r.Year}-{r.Month}"));
        Assert.All(listed, r => Assert.True(r.NeedsLicense));
        Assert.All(listed, r => Assert.DoesNotContain(L1, r.Name, StringComparison.Ordinal));
        Assert.Equal("https://www.cms.gov/files/zip/medicare-ncci-q1-2027-practitioner-ptp-edits-ccipra-v330r0-f2.zip", listed[1].File?.AbsoluteUri);
    }

    [Fact]
    [Trait("Req", "ING-04")]
    [Trait("Req", "CPT-09")]
    public void Ptp_rows_keep_every_value_and_read_a_star_as_still_in_effect()
    {
        var file = PtpText(
            PtpRow("G0471", "J2001", "*", "20260101", "*", "1"),
            PtpRow("G0471", "J2001", "", "20200101", "20200101", "9"),
            PtpRow("J2001", "G0471", "", "20250701", "20261001", "0"),
            PtpRow("G0471", L1, "", "20250701", "*", "1"));
        using var archive = new SourceArchive(new MemoryStream(Files.Zip(("ccipra-v330r0-f1.TXT", file))));
        var mapped = new MappedFile(archive, Definition("ncci-ptp-practitioner").Files[0], keepLevelOne: false, mayHoldLevelOne: true);

        Assert.Equal(
            [
                "G0471|J2001|2026-01-01||1|Mutually exclusive procedures",
                "G0471|J2001|2020-01-01|2020-01-01|9|Mutually exclusive procedures",
                "J2001|G0471|2025-07-01|2026-10-01|0|Mutually exclusive procedures",
            ],
            mapped.Read().Select(Flat));
        Assert.Equal(1, mapped.LevelOneRowsDropped);
    }

    [Fact]
    [Trait("Req", "ING-11")]
    [Trait("Req", "ING-20")]
    public void An_add_on_release_takes_its_quarter_from_the_date_in_its_link()
    {
        const string page = """
            <ul><li><a href="/files/zip/medicare-ncci-q1-add-code-edits-120126.zip">Add-On Code Edits for Medicare effective 01012027 (ZIP)</a> - Posted December 1, 2026</li>
            <li><a href="/files/zip/add-code-edits-medicare-effective-10012026.zip">Add-On Code Edits for Medicare Effective 10012026 (ZIP)</a> - Posted September 1, 2026</li></ul>
            """;
        var listed = Discovery.Read(Definition("ncci-add-on"), new Uri(AddOnPage), page);
        Assert.Equal(["2027-1-2026-12-01", "2026-10-2026-09-01"], listed.Select(r => $"{r.Year}-{r.Month}-{r.Published:yyyy-MM-dd}"));
        Assert.All(listed, r => Assert.True(r.NeedsLicense));
    }

    [Fact]
    [Trait("Req", "ING-04")]
    [Trait("Req", "CPT-09")]
    public void Add_on_rows_read_year_and_day_dates_and_a_contractor_defined_primary_code()
    {
        var file = AddOnText(
            AddOnRow('1', "G0471", "", "J2001", "", "2026001", "", ""),
            AddOnRow('2', "G0471", "", "CCCCC", "", "2026091", "2026365", "Contractor Defined Primary Codes"),
            AddOnRow('1', "J2001", "2026182", "G0471", "2025365", "2024060", "2026182", ""),
            AddOnRow('3', L1, "", "G0471", "", "2026001", "", ""));
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((AddOnMember, file))));
        var mapped = new MappedFile(archive, Definition("ncci-add-on").Files[0], keepLevelOne: false, mayHoldLevelOne: true);

        Assert.Equal(
            [
                "1|G0471||J2001||2026-01-01||",
                "2|G0471||||2026-04-01|2026-12-31|Contractor Defined Primary Codes",
                "1|J2001|2026-07-01|G0471|2025-12-31|2024-02-29|2026-07-01|",
            ],
            mapped.Read().Select(Flat));
        Assert.Equal(1, mapped.LevelOneRowsDropped);
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("2027366")]
    [InlineData("2026000")]
    [InlineData("26001  ")]
    public void A_day_of_the_year_that_does_not_exist_is_refused(string day)
    {
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((AddOnMember, AddOnText(AddOnRow('1', "G0471", "", "J2001", "", day, "", ""))))));
        var file = new MappedFile(archive, Definition("ncci-add-on").Files[0], keepLevelOne: false, mayHoldLevelOne: true);
        Assert.Contains("is not a year and day", Assert.Throws<ContentException>(() => file.Read().ToList()).Message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "ING-15")]
    [InlineData("  partOf: 'Whole {year}'\n", "links.partOf needs links.name")]
    [InlineData("  name: 'Release {nothing}'\n", "links has no (nothing) group")]
    [InlineData("  effective: 'Effective (?<month>\\w+)'\n", "no (?<year>) group")]
    public void Link_templates_name_only_groups_their_patterns_have(string line, string message)
    {
        var yaml = Repository.Source("ncci-add-on").Replace("links:\n", "links:\n" + line, StringComparison.Ordinal);
        if (line.Contains("effective", StringComparison.Ordinal))
        {
            yaml = yaml.Replace("(?<year>202[6-9]|20[3-9]\\d)", "(202[6-9]|20[3-9]\\d)", StringComparison.Ordinal);
        }

        Assert.Contains(message, Assert.Throws<InvalidDataException>(() => SourceDefinition.Parse(yaml)).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-20")]
    public void A_license_needed_for_a_direct_link_needs_a_license_page_form()
    {
        var yaml = Repository.Source("ncci-add-on").Replace("licensePages:\n  - /license/ama?file=<path>\n", "", StringComparison.Ordinal);
        Assert.Contains("terms.licenseRequired needs a license page", Assert.Throws<InvalidDataException>(() => SourceDefinition.Parse(yaml)).Message, StringComparison.Ordinal);
    }

    /// <summary>The comma-separated copy: CMS's copyright notice in one quoted cell, then the column names, the first on two lines.</summary>
    internal static byte[] MueCsv(params string[] rows) => Encoding.UTF8.GetBytes(string.Join(
        "\r\n",
        ["\"Made-up copyright notice.\r\n\r\nSecond made-up line.\",,,", "\"HCPCS/\r\nCPT Code\",Practitioner Services MUE Values,MUE Adjudication Indicator,MUE Rationale", .. rows]) + "\r\n");

    internal static string MueRow(string code, string units, string indicator, string rationale = "CMS Policy") => $"{code},{units},{indicator},{rationale}";

    /// <summary>The tab-separated copy: a notice, a title, and column names over four rows.</summary>
    internal static byte[] PtpText(params string[] rows) => Encoding.UTF8.GetBytes(string.Join(
        "\r\n",
        [
            "Made-up copyright notice.\t\t\t\t\t\t",
            "Column1/Column2 Edits\t\t\t\t\t\t",
            "Column 1\tColumn 2\t*=in existence\tEffective\tDeletion\tModifier\tPTP Edit Rationale",
            "\t\tprior to 1996\tDate\tDate\t0=not allowed\t",
            "\t\t\t\t*=no data\t1=allowed\t",
            "\t\t\t\t\t9=not applicable\t",
            .. rows,
        ]) + "\r\n");

    internal static string PtpRow(string one, string two, string prior, string effective, string deletion, string modifier, string rationale = "Mutually exclusive procedures") =>
        $"{one}\t{two}\t{prior}\t{effective}\t{deletion}\t{modifier}\t{rationale}";

    internal static byte[] AddOnText(params string[] rows) => Encoding.ASCII.GetBytes(string.Concat(rows.Select(r => r + "\r\n")));

    /// <summary>One 97-character record of the enhanced layout.</summary>
    internal static string AddOnRow(char type, string addOn, string addOnDeletion, string primary, string primaryDeletion, string effective, string deletion, string notes) =>
        string.Create(CultureInfo.InvariantCulture, $"{type}{addOn,-5}{addOnDeletion,-7}{primary,-5}{primaryDeletion,-7}{effective,-7}{deletion,-7}{notes,-58}");

    private static SourceDefinition Definition(string dataset) => SourceDefinition.Parse(Repository.Source(dataset));

    private static string Flat(SourceRecord record) => string.Join('|', record.Fields.Values.Select(v => v.Kind == ValueKind.Present
        ? v.Value is DateOnly d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : Convert.ToString(v.Value, CultureInfo.InvariantCulture)
        : ""));
}
