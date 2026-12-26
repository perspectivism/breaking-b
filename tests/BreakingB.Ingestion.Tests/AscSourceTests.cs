using System.Globalization;
using System.Text;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// CMS's ambulatory surgical center (ASC) addenda and wage index (PS-ASC), read from synthetic files in the published
/// layouts as the October 2026 addenda and the 2026 and 2027 wage index archives have them. Codes are HCPCS Level II or
/// the shape of a Level I code built at run time; every amount and index is made up.
/// </summary>
public sealed class AscSourceTests
{
    internal const string SurgicalMember = "508-Version-Oct-2026-ASC-AA.csv";
    internal const string AncillaryMember = "508-Version-Oct-2026-ASC-BB.csv";
    internal const string DeviceMember = "508-Version-Oct-2026-ASC-FF.csv";

    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Req", "CPT-09")]
    public void Surgical_rows_keep_the_marks_discounting_indicator_and_rate_and_stop_at_the_notes()
    {
        var file = Surgical(
            "G0105,**,Synthetic,Y,G2,1.2345,$123.45 ",
            "G0121, *,Synthetic,N,J8,2.5,\"$1,234.56 \"",
            "C9600,,Synthetic,N,N1,,",
            $"{Files.LevelOneShape},,Synthetic,Y,A2,1,$10.00");
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((SurgicalMember, file))));
        var mapped = new MappedFile(archive, Definition("asc").Files[0], keepLevelOne: false, mayHoldLevelOne: true);

        Assert.Equal(
            ["G0105|preventive|Y|G2|123.45", "G0121|office_based_temporary|N|J8|1234.56", "C9600|none|N|N1|"],
            mapped.Read().Select(Flat));
        Assert.Equal(1, mapped.LevelOneRowsDropped);
    }

    [Fact]
    [Trait("Req", "PS-08")]
    public void Ancillary_rows_keep_the_copayment_the_inflation_reduction_act_sets()
    {
        var file = Ancillary(
            "J1100,,Synthetic,,K2,0.0123,$0.69 ,$0.10 ",
            "C1713,***,Synthetic,*,J7,,,");
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((AncillaryMember, file))));
        var mapped = new MappedFile(archive, Definition("asc").Files[1], keepLevelOne: false, mayHoldLevelOne: true);
        Assert.Equal(["J1100|none|K2|0.69|0.10", "C1713|non_opioid|J7||"], mapped.Read().Select(Flat));
    }

    // Addendum FF gives percentages and amounts with their signs in most quarters, and as plain numbers in July 2026's.
    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Req", "MOD-03")]
    public void Device_rows_keep_the_amount_of_the_device()
    {
        var file = Devices("C9600, *,Synthetic,J8,5192,45.54%,\"$17,957.00\",45.54%,\"$5,425.16 \"", "G0105,,Synthetic,A2,5311,0,850.01,0,0", "G0121,,Synthetic,N1,,,,,");
        foreach (var (dataset, member, content) in new[]
        {
            ("asc", DeviceMember, file),
            ("asc", "508 Version April 2026 ASC Addenda/April 2026 ASC Addenda - Addendum FF.04.02.26.csv", file),
            ("asc-rule", "508 Version 2027 FR ASC Addenda/2027 FR ASC Addenda- CY 2027 ASC FF.csv", FinalDevices("C9600,*,Synthetic,J8,5192,45.54%,\"$17,957.00\",45.54%,\"$5,425.16 \"", "G0105,,Synthetic,A2,5311,0,850.01,0,0", "G0121,,Synthetic,N1,,,,,")),
        })
        {
            using var archive = new SourceArchive(new MemoryStream(Files.Zip((member, content))));
            Assert.Equal(["C9600|5425.16", "G0105|0", "G0121|"], new MappedFile(archive, Definition(dataset).Files[2], keepLevelOne: false, mayHoldLevelOne: true).Read().Select(Flat));
        }
    }

    [Fact]
    [Trait("Req", "ING-04")]
    public void Addenda_before_october_2026_are_read_by_their_older_names_and_one_lower_case_indicator()
    {
        // Until October 2026 the copies were named by quarter and posting date; one row of addendum BB wrote "k5".
        var file = Ancillary("J1100,,Synthetic,,k5,0.0123,$0.69 ,");
        using var archive = new SourceArchive(new MemoryStream(Files.Zip(
            ("April 2026 ASC Addenda.04.02.26.xlsx", [1]),
            ("508 Version April 2026 ASC Addenda/April 2026 ASC Addenda - Addendum AA.04.02.26.csv", Surgical("G0105,,Synthetic,N,D5,,")),
            ("508 Version April 2026 ASC Addenda/April 2026 ASC Addenda - Addendum BB.04.02.26.csv", file))));
        Assert.Equal(["J1100|none|K5|0.69|"], new MappedFile(archive, Definition("asc").Files[1], keepLevelOne: false, mayHoldLevelOne: true).Read().Select(Flat));
        Assert.Single(new MappedFile(archive, Definition("asc").Files[0], keepLevelOne: false, mayHoldLevelOne: true).Read());
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("G0105,****,Synthetic,Y,G2,1,$1.00", "is not a listed value")]
    [InlineData("G0105,,Synthetic,Y,X9,1,$1.00", "is not a listed value")]
    [InlineData("G0105,,Synthetic,Maybe,G2,1,$1.00", "is not a listed value")]
    public void A_value_outside_the_addenda_is_refused(string row, string message)
    {
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((SurgicalMember, Surgical(row)))));
        var file = new MappedFile(archive, Definition("asc").Files[0], keepLevelOne: false, mayHoldLevelOne: true);
        Assert.Contains(message, Assert.Throws<ContentException>(() => file.Read().ToList()).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_name_on_the_column_of_marks_is_a_layout_change()
    {
        var file = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Surgical("G0105,,Synthetic,Y,G2,1,$1.00")).Replace("HCPCS Code,,", "HCPCS Code,Flag,", StringComparison.Ordinal));
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((SurgicalMember, file))));
        Assert.Contains("Marks", Assert.Throws<LayoutException>(() => new MappedFile(archive, Definition("asc").Files[0], keepLevelOne: false, mayHoldLevelOne: true)).Diff.Missing);
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("after: HCPCS Code,", "after: Short Descriptor,", "names another field's column")]
    [InlineData("after: HCPCS Code,", "after: HCPCS Code, pattern: 'x',", "after is for")]
    public void A_column_found_by_the_one_before_it_needs_that_one_named(string from, string to, string message)
    {
        var yaml = Repository.Source("asc");
        Assert.Contains(from, yaml, StringComparison.Ordinal);
        Assert.Contains(message, Assert.Throws<InvalidDataException>(() => SourceDefinition.Read(yaml.Replace(from, to, StringComparison.Ordinal))).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-11")]
    public void Quarterly_addenda_are_found_by_month_and_year_from_2026()
    {
        // As the page listed them on 2026-12-12: the newest directly, older ones through CMS's license page.
        const string html = """
            <ul>
            <li><a href="/files/zip/october-2026-asc-approved-hcpcs-code-payment-rates.zip">October 2026 ASC Approved HCPCS Code and Payment Rates</a> - Updated 10/13/2026</li>
            <li><a href="https://www.cms.gov/apps/ama/license.asp?file=/files/zip/july-2026-asc-addenda.zip">July 2026 ASC Approved HCPCS Code and Payment Rates</a></li>
            <li><a href="https://www.cms.gov/apps/ama/license.asp?file=/files/zip/october-2025-asc-approved-hcpcs-code-payment-rates.zip-0">October 2025 ASC Approved HCPCS Code and Payment Rates</a></li>
            </ul>
            """;
        var listed = Discovery.Read(Definition("asc"), new Uri("https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-payment-rates-addenda"), html);
        Assert.Equal(
            [
                "2026|10|False|https://www.cms.gov/files/zip/october-2026-asc-approved-hcpcs-code-payment-rates.zip",
                "2026|7|True|https://www.cms.gov/files/zip/july-2026-asc-addenda.zip",
            ],
            listed.Select(r => $"{r.Year}|{r.Month}|{r.NeedsLicense}|{r.File?.AbsoluteUri}"));
    }

    // As the CY 2027 final rule's page and archive had them on 2026-12-18: the columns named for the rule, with a comment
    // indicator, and characters outside ASCII in the title rows.
    [Trait("Req", "ING-11")]
    [Trait("Req", "PS-08")]
    // The names of November 2026, and those CMS posted the file again with on December 22, 2026.
    [Theory]
    [InlineData("")]
    [InlineData("- CY 2027 ASC")]
    public void A_final_rules_addenda_are_found_on_its_page_and_read(string named)
    {
        const string html = """
            <ul><li><a href=" https://www.cms.gov/license/ama?file=/files/zip/2027-fr-asc.zip">2027 FR Addendum AA,BB, DD1, DD2, EE, and FF - Updated 11/19/2026</a></li>
            <li><a href=" https://www.cms.gov/license/ama?file=/files/zip/2027-fr-addendum-o.zip">2027 FR Addendum O</a></li></ul>
            """;
        var release = Assert.Single(Discovery.Read(Definition("asc-rule"), new Uri("https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-regulations-and-notices/cms-1850-fc"), html));
        Assert.Equal((2027, true, "2027 final rule ASC addenda"), (release.Year, release.NeedsLicense, release.Name));

        using var archive = new SourceArchive(new MemoryStream(Files.Zip(
            ($"508 Version 2027 FR ASC Addenda/2027 FR ASC Addenda{named} AA.csv", FinalSurgical("G0105,**,Synthetic,Y,,G2,1.2345,$123.45 ", "C9600,,Synthetic,N,NI,N1,,")),
            ($"508 Version 2027 FR ASC Addenda/2027 FR ASC Addenda{named} BB.csv", FinalAncillary("J1100,,Synthetic,CH,,K2,0.0123,$0.69 ,$0.10 ")))));
        Assert.Equal(["G0105|preventive|Y|G2|123.45", "C9600|none|N|N1|"], new MappedFile(archive, Definition("asc-rule").Files[0], keepLevelOne: false, mayHoldLevelOne: true).Read().Select(Flat));
        Assert.Equal(["J1100|none|K2|0.69|0.10"], new MappedFile(archive, Definition("asc-rule").Files[1], keepLevelOne: false, mayHoldLevelOne: true).Read().Select(Flat));
    }

    [Fact]
    [Trait("Req", "ING-11")]
    public void A_years_wage_index_is_found_on_its_rule_page_and_read_by_cbsa()
    {
        const string html = """
            <main><ul><li><a href="/files/zip/fy-2027-pre-reclass-wage-index-use-calculating-payments-effective-services-furnished-beginning.zip-0">FY 2027 Pre-reclass Wage Index for Use in Calculating Payments Effective for Services Furnished Beginning January 1, 2027 Under the Revised ASC Payment System</a></li>
            <li><a href="/files/zip/2027-fr-asc-supplier-specific-files.zip">2027 FR ASC Supplier Specific Files</a></li></ul></main>
            """;
        var release = Assert.Single(Discovery.Read(Definition("asc-wage-index"), new Uri("https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-regulations-and-notices/cms-1850-fc"), html));
        Assert.Equal(("ASC wage index 2027", 2027), (release.Name, release.Year));

        using var archive = new SourceArchive(new MemoryStream(Files.Zip(("2026 NFRM ASC Wage Index.xlsx", [1]), ("508 Version 2026 NFRM ASC Wage Index/2026 NFRM ASC Wage Index.csv", WageIndex("26")))));
        var mapped = new MappedFile(archive, Definition("asc-wage-index").Files[0], keepLevelOne: false, mayHoldLevelOne: false);
        Assert.Equal(["01|ALABAMA|0.6", $"{Area}|Somewhere, XX|1.2"], mapped.Read().Select(Flat));
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_wage_index_in_a_zip_file_of_its_own_is_read_once_from_identical_copies()
    {
        // As the 2027 archive: a folder with ZIP files, one of which holds the same file at its root and in a folder.
        var inner = Files.Zip(("2027 FR ASC Wage Index.csv", WageIndex("27")), ("508 Version 2027 FR ASC Wage Index/2027 FR ASC Wage Index.csv", WageIndex("27")));
        var outer = Files.Zip(("FY 2027 Pre-reclass Wage Index/2027 FR ASC Wage Index.zip", inner), ("FY 2027 Pre-reclass Wage Index/Crosswalk.zip", Files.Zip("x.csv", "x")));
        using (var archive = new SourceArchive(new MemoryStream(outer)))
        {
            var mapped = new MappedFile(archive, Definition("asc-wage-index").Files[0], keepLevelOne: false, mayHoldLevelOne: false);
            Assert.Equal(2, mapped.Read().Count());
        }

        // Copies that differ are two files, and neither is chosen.
        var differing = Files.Zip(("2027 FR ASC Wage Index.csv", WageIndex("27")), ("508/2027 FR ASC Wage Index.csv", Encoding.UTF8.GetBytes("CBSA,CBSA Name,WI27\n01,ALABAMA,0.7\n")));
        using var other = new SourceArchive(new MemoryStream(Files.Zip(("a/2027 FR ASC Wage Index.zip", differing))));
        Assert.Contains("2 files named like", Assert.Throws<ContentException>(() => other.Find(Definition("asc-wage-index").Files[0].Member)).Message, StringComparison.Ordinal);
    }

    /// <summary>Addendum AA as CMS writes it: a title over two lines, a copyright line and a blank line above the column names, and notes below.</summary>
    internal static byte[] Surgical(params string[] rows) => Addendum(
        "\"Addendum AA -- ASC Covered Surgical Procedures for CY 2026\n(Including Surgical Procedures for Which Payment is Packaged)\",,,,,,",
        "HCPCS Code,,Short Descriptor,Subject to Multiple Procedure Discounting,October 2026 Payment Indicator,October 2026  Payment Weight  ,October 2026 Payment Rate",
        ",,,,,,",
        rows);

    internal static byte[] Ancillary(params string[] rows) => Addendum(
        "\"Addendum BB -- ASC Covered Ancillary Services Integral to Covered Surgical Procedures for CY 2026\",,,,,,,",
        "HCPCS Code,,Short Descriptor,Drug and Device Pass-Through Expiration during Calendar Year,October 2026 Payment Indicator,October 2026 Payment Weight  ,October 2026 Payment Rate ,October 2026 IRA-22 Adjusted Copayment1",
        ",,,,,,,",
        rows);

    // Only the asterisk note 3 of the addendum explains: anything else without a column name is a change of layout.
    [Fact]
    [Trait("Req", "ING-14")]
    public void A_device_row_with_another_value_without_a_column_name_is_refused()
    {
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((DeviceMember, Devices("C9600,7,Synthetic,J8,5192,45.54%,300.00,45.54%,5.16")))));
        var file = new MappedFile(archive, Definition("asc").Files[2], keepLevelOne: false, mayHoldLevelOne: true);
        Assert.Contains("a value has no column name", Assert.Throws<ContentException>(() => file.Read().ToList()).Message, StringComparison.Ordinal);
    }

    internal static byte[] Devices(params string[] rows) => Addendum(
        "\"Addendum FF -- ASC Device Offset Percentages for CY 2026 \n(For Covered Surgical Procedures and Surgical Procedures for Which Payment is Packaged)\",,,,,,,,",
        "HCPCS Code,,Short Descriptor,October 2026 Payment Indicator,October 2026 APC,October 2026 APC Device Offset Percentage,October 2026 OPPS Payment Rate,October 2026 Device Offset Percentage,October 2026 Device Offset Amount / Device Portion",
        ",,,,,,,,",
        rows);

    /// <summary>The same as the final rule names its columns.</summary>
    internal static byte[] FinalDevices(params string[] rows) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Devices(rows)).Replace("October 2026", "Final CY 2027", StringComparison.Ordinal));

    internal static byte[] FinalSurgical(params string[] rows) => Encoding.Latin1.GetBytes(string.Join("\r\n",
        ["Addendum AA -- Final ASC Covered Surgical Procedures for CY 2027,,,,,,,", "Synthetic copyright line.\u00a0,,,,,,,", ",,,,,,,", "HCPCS Code,,Short Descriptor,Subject to Multiple Procedure Discounting,Final CY 2027 Comment Indicator,Final CY 2027  Payment Indicator,Final CY 2027  Payment Weight  ,Final CY 2027 Payment Rate ", .. rows, ",,,,,,,", "NOTE 1:  Synthetic note.,,,,,,,"]) + "\r\n");

    internal static byte[] FinalAncillary(params string[] rows) => Encoding.Latin1.GetBytes(string.Join("\r\n",
        ["Addendum BB -- Final ASC Covered Ancillary Services for CY 2027,,,,,,,,", "Synthetic copyright line.\u00a0,,,,,,,,", ",,,,,,,,", "HCPCS Code,,Short Descriptor,CY 2027 Comment Indicator,Drug and Device Pass-Through Expiration during Calendar Year,Final CY 2027 Payment Indicator,Final CY 2027 Payment Weight  ,Final CY 2027 Payment Rate ,Final CY 2027 IRA-22 Adjusted Copayment 1", .. rows, ",,,,,,,,", "NOTE 1:  Synthetic note.,,,,,,,,"]) + "\r\n");

    private static byte[] Addendum(string title, string header, string blank, string[] rows) => Encoding.UTF8.GetBytes(
        "﻿" + string.Join("\r\n", [title, "Synthetic copyright line.,,,,,,", blank, header, .. rows, blank, "\"NOTE 1: Synthetic note.\",,,,,,", blank]) + "\r\n");

    // A five-digit CBSA, built at run time so no file holds a string shaped like a ZIP code.
    private static readonly string Area = $"1{new string('0', 4)}";

    internal static byte[] WageIndex(string year) => Encoding.UTF8.GetBytes($"CBSA,CBSA Name,WI{year}\r\n01,ALABAMA,0.6\r\n{Area},\"Somewhere, XX\",1.2\r\n");

    private static SourceDefinition Definition(string dataset) => SourceDefinition.Read(Repository.Source(dataset));

    private static string Flat(SourceRecord record) => string.Join('|', record.Fields.Values.Select(v => v.Kind == ValueKind.Present
        ? Convert.ToString(v.Value, CultureInfo.InvariantCulture)
        : ""));
}
