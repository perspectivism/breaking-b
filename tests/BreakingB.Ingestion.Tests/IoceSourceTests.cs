using System.Globalization;
using System.Text;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// The Integrated Outpatient Code Editor's quarterly data files (open item 93): discovery from a page laid out as CMS lays
/// it out, each quarter under a heading, and synthetic files in the published layout. Codes are HCPCS Level II or the
/// shape of a Level I code built at run time; modifiers are Level II or a digit-first shape built at run time. Every
/// version and flag is made up.
/// </summary>
public sealed class IoceSourceTests
{
    internal const string Page = "https://www.cms.gov/medicare/coding-billing/outpatient-code-editor-oce/quarterly-release-files";

    private static readonly string L1 = Files.LevelOneShape;

    // A digit, then a letter other than P: a shape no Level I modifier has, but one the reader takes as Level I.
    private static readonly string DigitFirst = string.Concat("9", "Z");

    /// <summary>The license page CMS links each data file through.</summary>
    internal static string License(string version) =>
        $"https://www.cms.gov/apps/aha/license.asp?file=/files/zip/{File(version)}";

    /// <summary>Each quarter's links under its heading, as on CMS's page, with the software packages beside the data files.</summary>
    internal static string Links(params (string Heading, string Version)[] quarters) => string.Concat(quarters.Select(q => $"""
        <h2>{q.Heading}</h2><ul>
        <li><a href="/apps/aha/license.asp?file=/files/zip/{File(q.Version)}">I/OCE Quarterly Data Files {q.Version}</a></li>
        <li><a href="/apps/aha/license.asp?file=/files/zip/i-oce-mf-software-package-{Slug(q.Version)}.zip">I/OCE MF Software Package {q.Version}</a></li>
        <li><a href="/apps/aha/license.asp?file=/files/zip/i-oce-java-standalone-jar-{Slug(q.Version)}.zip">I/OCE Java Standalone Jar {q.Version}</a></li>
        </ul>
        """));

    [Fact]
    [Trait("Req", "ING-21")]
    [Trait("Req", "ENG-09")]
    public void Each_quarter_is_dated_by_its_heading_and_a_revision_replaces_it()
    {
        var listed = Discovery.Read(Definition(), new Uri(Page), Links(("October 2026", "V273.R1"), ("October 2026", "V273.R0"), ("July 2026", "V272.R0")));

        Assert.Equal(
            [
                "I/OCE Quarterly Data Files V273.R1|2026|10|2|https://www.cms.gov/files/zip/i-oce-quarterly-data-files-v273-r1.zip|True",
                "I/OCE Quarterly Data Files V273.R0|2026|10|0|https://www.cms.gov/files/zip/i-oce-quarterly-data-files-v273-r0.zip|True",
                "I/OCE Quarterly Data Files V272.R0|2026|7|0|https://www.cms.gov/files/zip/i-oce-quarterly-data-files-v272-r0.zip|True",
            ],
            listed.Select(r => $"{r.Name}|{r.Year}|{r.Month}|{r.Replaces}|{r.File}|{r.NeedsLicense}"));

        // A data file under no dated heading is not a release.
        Assert.Empty(Discovery.Read(Definition(), new Uri(Page), Links(("Archive", "V271.R0"))));
    }

    // CMS's page labels the quarters before 2023 in bold, below the heading of January 2023; other bold words are not a label.
    [Fact]
    [Trait("Req", "ING-21")]
    public void An_older_quarter_is_dated_by_its_bold_label()
    {
        var older = Links(("January 2023", "V240.R1")) + Links(("October 2022", "V233.R0")).Replace("<h2>October 2022</h2>", "<p><strong>October 2022</strong></p><p><b>Note:</b> synthetic.</p>", StringComparison.Ordinal);
        Assert.Equal(["2023|1", "2022|10"], Discovery.Read(Definition(), new Uri(Page), older).Select(r => $"{r.Year}|{r.Month}"));

        // A heading that names no quarter ends the one above it.
        Assert.Single(Discovery.Read(Definition(), new Uri(Page), Links(("January 2023", "V240.R1")) + Links(("Archive", "V233.R0"))));
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "CPT-09")]
    public void The_tables_keep_versions_flags_and_level_two_rows_and_skip_other_columns_and_internal_entries()
    {
        using var archive = new SourceArchive(new MemoryStream(Release(
            Codes(["G0186", "104", "105", "1", "0", "0", "0"], ["C9758", "102", "105", "0", "0", "0", "1", "1", "0", "1", "0", "0", "1", "0", "1", "0", "0", "1", "1", "0", "0", "1", "0"], [L1, "100", "105", "1", "0", "0", "0"]),
            Modifiers(["RT", "100", "105", "0"], ["#0", "100", "105", "0"], [DigitFirst, "100", "105", "1"]))));
        var files = Definition().Files;

        Assert.Equal(["104|2026-07-01|2026-09-30|27.2.1", "105|2026-10-01|2036-09-30|27.3.0"], Read(archive, files[0]));
        Assert.Equal(["G0186|104|105|1|0|0|0|0|0|0|0|0|0|0|0|0|0|0|0|0|0|0|0", "C9758|102|105|0|0|0|1|1|0|1|0|0|1|0|1|0|0|1|1|0|0|1|0"], Read(archive, files[1]));
        Assert.Equal(["C9776|G0186|100|105"], Read(archive, files[2]));
        Assert.Equal(["C9758|100|105|7"], Read(archive, files[3]));
        Assert.Equal(["C9758|100|105|928927"], Read(archive, files[4]));
        Assert.Equal(["RT|100|105|0"], Read(archive, files[5]));
    }

    // The page's license is the dataset's own (ING-21), so it is only for files that need a license page's license.
    [Fact]
    [Trait("Req", "ING-21")]
    public void A_license_of_the_datasets_own_is_for_files_that_need_a_license_page()
    {
        Assert.True(Definition().Terms.OwnLicense);
        var yaml = Repository.Source("ioce").Replace("  licenseRequired: true\n", "", StringComparison.Ordinal);
        Assert.Contains("terms.ownLicense is for files", Assert.Throws<InvalidDataException>(() => SourceDefinition.Read(yaml)).Message, StringComparison.Ordinal);

        // An edit cannot drop it, or the license would be taken for the AMA's.
        var dropped = Repository.Source("ioce").Replace("  ownLicense: true\n", "", StringComparison.Ordinal);
        Assert.Contains("ioce needs terms.ownLicense", Assert.Throws<InvalidDataException>(() => SourceDefinition.Read(dropped)).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A data files archive with the version table, as the October 2026 release has it, the code and modifier tables, and one
    /// made-up row each of the software add-on, comprehensive rank and device offset tables, the offset in cents.
    /// </summary>
    internal static byte[] Release(string codes, string modifiers) => Files.Zip(
        ("Report-Table/Version_Range.txt", Encoding.UTF8.GetBytes("\"VERSION\",\"DATE_STARTED\",\"DATE_ENDED\",\"VERSION_ID\"\r\n\"104\",\"20260701\",\"20260930\",\"27.2.1\"\r\n\"105\",\"20261001\",\"20360930\",\"27.3.0\"\r\n")),
        ("Report-Table/Data_HCPCS.txt", Encoding.UTF8.GetBytes(codes)),
        ("Report-Table/Data_Modifier.txt", Encoding.UTF8.GetBytes(modifiers)),
        ("Report-Table/Map_Addon_Saas.txt", Encoding.UTF8.GetBytes("\"ADDON\",\"ADDON_PRIMARY\",\"LO_VERSION\",\"HI_VERSION\"\r\n\"C9776\",\"G0186\",\"100\",\"105\"\r\n")),
        ("Report-Table/Data_CAPC.txt", Encoding.UTF8.GetBytes("\"HCPCS\",\"LO_VERSION\",\"HI_VERSION\",\"RANK\",\"COMPLEXITY_ADJUSTMENT\"\r\n\"C9758\",\"100\",\"105\",\"7\",\"0\"\r\n")),
        ("Report-Table/Offset_HCPCS.txt", Encoding.UTF8.GetBytes("\"LIST_ID\",\"HCPCS\",\"LO_VERSION\",\"HI_VERSION\",\"AMOUNT\"\r\n\"1\",\"C9758\",\"100\",\"105\",\"928927\"\r\n")),
        ("Report-Table-Difference/RTD_Data_HCPCS.txt", Encoding.UTF8.GetBytes("\"HCPCS\"\r\n")),
        ("padding", new byte[1_000_000]));

    /// <summary>The code table: code, first and last version, then the conditional, independent and inherent bilateral and terminated device flags; then, 0 unless given, CT scan, X-ray, Section 603 exclusion and override, the three cost-sharing flags and the nine that decide packaging, in the definition's order.</summary>
    internal static string Codes(params string[][] rows) =>
        "\"HCPCS\",\"LO_VERSION\",\"HI_VERSION\",\"DESCRIPTION\",\"STATUS_INDICATOR\",\"BILATERAL_CONDITIONAL\",\"BILATERAL_INDEPENDENT\",\"BILATERAL_INHERENT\",\"TERMINATED_DEVICE_PROCEDURE\",\"NON_STANDARD_CT_SCAN\",\"FILM_XRAY\",\"SECTION603_EXCLUSION\",\"OVERRIDE_SECTION603\",\"DEDUCTIBLE_NA\",\"DEDUCTIBLE_COINS_NA\",\"COINS_NA\",\"ADDON_SAAS\",\"ADVANCED_CARE_PLANNING\",\"ANNUAL_WELLNESS_VISIT\",\"CAPC_EXCLUSION\",\"CRITICAL_CARE_ANCILLARY\",\"CAPC_SRS_PLAN_AND_PREP\",\"SEPARATE_PROCEDURE\",\"STV_PACKAGED\",\"THERAPY_CONDITIONALLY_PAID\",\"NEW_COLUMN_2027\"\r\n"
        + string.Concat(rows.Select(r => $"\"{r[0]}\",\"{r[1]}\",\"{r[2]}\",\"Synthetic \"\"quoted\"\"\",\"T\",\"{r[3]}\",\"{r[4]}\",\"{r[5]}\",\"{r[6]}\",{string.Join(",", Enumerable.Range(7, 16).Select(i => $"\"{r.ElementAtOrDefault(i) ?? "0"}\""))},\"0\"\r\n"));

    /// <summary>The modifier table: modifier, first and last version, and the flag that excludes a line from discounting.</summary>
    internal static string Modifiers(params string[][] rows) =>
        "\"MODIFIER\",\"LO_VERSION\",\"HI_VERSION\",\"DESCRIPTION\",\"NON_DISCOUNT\",\"THERAPY\"\r\n"
        + string.Concat(rows.Select(r => $"\"{r[0]}\",\"{r[1]}\",\"{r[2]}\",\"Synthetic\",\"{r[3]}\",\"0\"\r\n"));

    private static string File(string version) => $"i-oce-quarterly-data-files-{Slug(version)}.zip";

    private static string Slug(string version) => version.ToLowerInvariant().Replace('.', '-');

    private static string[] Read(SourceArchive archive, FileMapping mapping) =>
        [.. new MappedFile(archive, mapping, keepLevelOne: false, mayHoldLevelOne: true).Read().Select(Flat)];

    private static SourceDefinition Definition() => SourceDefinition.Read(Repository.Source("ioce"));

    private static string Flat(SourceRecord record) => string.Join('|', record.Fields.Values.Select(v => v.Kind == ValueKind.Present
        ? v.Value is DateOnly day ? day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : Convert.ToString(v.Value, CultureInfo.InvariantCulture)
        : ""));
}
