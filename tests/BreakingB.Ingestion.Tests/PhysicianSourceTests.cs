using System.Text;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// The physician fee schedule and anesthesia sources, read from synthetic files in the published layouts. Codes are
/// HCPCS Level II or CMS's stand-ins for unassigned ones; every amount and index is made up.
/// </summary>
public sealed class PhysicianSourceTests
{
    internal const string Member2027 = "PPRRVU2027_Jan.txt";
    internal const string NonQpp2026 = "PPRRVU2026_Oct_nonQPP.txt";
    internal const string Qpp2026 = "PPRRVU2026_Oct_QPP.txt";

    // Synthetic: the shape of a dental code (D and four digits), built at run time so no file holds one (CPT-11).
    internal static readonly string DentalShaped = "D" + new string('0', 3) + "1";

    // The definition's files, in order.
    private const int Rates2026 = 0, Qp2026 = 1, Rates2027 = 2, Qp2027 = 3, Dental2026 = 4, Dental2027 = 5, LevelOne2026 = 6, LevelOne2027 = 7, Gpci2026 = 8, Gpci = 9, LaterGpci = 10;

    [Fact]
    [Trait("Req", "ING-04")]
    [Trait("Req", "ADJ-10")]
    public void A_2027_line_holds_the_relative_values_and_both_conversion_factors()
    {
        var zip = Rvu(Member2027, Rate2027("G0130", status: "A"), Rate2027("G0130", "TC", status: "A", work: "0.00"));
        var rates = Read(zip, Rates2027);
        Assert.Equal(["G0130||A|0.25|1.10|NA|0.40||0.02|1|XXX|0.00|0.00|0.00|4|0|9|9|9||88|30.1234|0.90|0.30|0.01", "G0130|TC|A|0.00|1.10|NA|0.40||0.02|1|XXX|0.00|0.00|0.00|4|0|9|9|9||88|30.1234|0.90|0.30|0.01"],
            rates.Select(Flat));
        Assert.Equal(["G0130||30.5678|0.80|0.20|0.03", "G0130|TC|30.5678|0.80|0.20|0.03"], Read(zip, Qp2027).Select(Flat));

        // The shares of a global surgical package, as the file writes them (synthetic values).
        var surgery = Rate2027("G0130").Remove(103, 12).Insert(103, string.Concat("090", ".10", ".80", ".10"));
        var shares = Assert.Single(Read(Rvu(Member2027, surgery), Rates2027)).Fields;
        Assert.Equal((0.10m, 0.80m, 0.10m), ((decimal)shares["pre_op"].Value!, (decimal)shares["intra_op"].Value!, (decimal)shares["post_op"].Value!));
    }

    [Fact]
    [Trait("Req", "ING-04")]
    [Trait("Req", "ADJ-10")]
    public void In_2026_the_qualifying_factor_comes_from_a_second_file()
    {
        var zip = Files.Zip(
            (NonQpp2026, Lines(Rate2026("G0130"))),
            (Qpp2026, Lines(Rate2026("G0130", conversionFactor: "30.5678"))));
        Assert.Equal("G0130||A|0.25|1.10|NA|0.40||0.02|1|XXX|0.00|0.00|0.00|4|0|9|9|9||30.1234|88|0.90|0.30|0.01", Flat(Assert.Single(Read(zip, Rates2026))));
        Assert.Equal("G0130||30.5678|0.90|0.30|0.01", Flat(Assert.Single(Read(zip, Qp2026))));

        // Each year's files are told apart by name.
        using var archive = new SourceArchive(new MemoryStream(zip));
        Assert.False(archive.Has(Definition().Files[Rates2027].Member));
        using var later = new SourceArchive(new MemoryStream(Rvu(Member2027, Rate2027("G0130"))));
        Assert.False(later.Has(Definition().Files[Rates2026].Member));
    }

    [Theory]
    [Trait("Req", "CPT-11")]
    [InlineData(Rates2027, Dental2027)]
    [InlineData(Rates2026, Dental2026)]
    public void Dental_rows_and_their_descriptions_are_read_only_under_the_ADA_license(int rates, int dental)
    {
        var zip = rates == Rates2027
            ? Rvu(Member2027, Rate2027(DentalShaped, status: "R"), Rate2027("G0130"))
            : Files.Zip((NonQpp2026, Lines(Rate2026(DentalShaped), Rate2026("G0130"))));
        var definition = Definition();
        string Code(SourceRecord r) => (string)r.Fields["code"].Value!;

        // Without the license the dental row is counted and dropped, and the description table takes nothing.
        using (var archive = new SourceArchive(new MemoryStream(zip)))
        {
            var file = new MappedFile(archive, definition.Files[rates], keepLevelOne: false, mayHoldLevelOne: true);
            Assert.Equal(["G0130"], file.Read().Select(Code));
            Assert.Equal(1, file.DentalRows);
            Assert.Empty(new MappedFile(archive, definition.Files[dental], keepLevelOne: false, mayHoldLevelOne: true).Read());
        }

        // Under it, the rates keep the row, and the description table takes that row only.
        using var licensed = new SourceArchive(new MemoryStream(zip));
        Assert.Equal([DentalShaped, "G0130"], new MappedFile(licensed, definition.Files[rates], keepLevelOne: false, mayHoldLevelOne: true, keepDental: true).Read().Select(Code));
        Assert.Equal([$"{DentalShaped}||MADE UP"], new MappedFile(licensed, definition.Files[dental], keepLevelOne: false, mayHoldLevelOne: true, keepDental: true).Read().Select(Flat));
    }

    [Theory]
    [Trait("Req", "CPT-02")]
    [Trait("Req", "CPT-09")]
    [InlineData(Rates2027, LevelOne2027)]
    [InlineData(Rates2026, LevelOne2026)]
    public void Every_Level_I_code_is_read_with_its_description_and_only_under_a_license(int rates, int descriptions)
    {
        var zip = rates == Rates2027
            ? Rvu(Member2027, Rate2027(Files.LevelOneShape), Rate2027(Files.LevelOneShape, "TC"), Rate2027("G0130"), Rate2027(DentalShaped, status: "R"))
            : Files.Zip((NonQpp2026, Lines(Rate2026(Files.LevelOneShape), Rate2026(Files.LevelOneShape).Remove(5, 2).Insert(5, "TC"), Rate2026("G0130"), Rate2026(DentalShaped))));
        var definition = Definition();
        using var archive = new SourceArchive(new MemoryStream(zip));
        List<string> Read(int file, bool keep) => [.. new MappedFile(archive, definition.Files[file], keepLevelOne: keep, mayHoldLevelOne: true, keepDental: true).Read().Select(Flat)];

        // The Level II and dental rows are described elsewhere; every Level I row with a rate has a description.
        Assert.Equal([$"{Files.LevelOneShape}||MADE UP", $"{Files.LevelOneShape}|TC|MADE UP"], Read(descriptions, keep: true));
        Assert.Equal(
            Read(rates, keep: true).Where(r => char.IsAsciiDigit(r[0])).Select(r => string.Join('|', r.Split('|')[..2])),
            Read(descriptions, keep: true).Select(r => string.Join('|', r.Split('|')[..2])));
        Assert.Empty(Read(descriptions, keep: false));
    }

    [Theory]
    [Trait("Req", "CPT-11")]
    [InlineData(false)]
    [InlineData(true)]
    public void The_filtered_copy_keeps_dental_rows_and_their_descriptions_only_under_the_ADA_license(bool keepDental)
    {
        using var archive = new SourceArchive(new MemoryStream(Rvu(Member2027, Rate2027(DentalShaped, status: "R"), Rate2027("G0130"), Rate2027(Files.LevelOneShape))));
        var definition = Definition();
        var files = new[] { Rates2027, Qp2027, Dental2027, LevelOne2027 }.Select(i => new MappedFile(archive, definition.Files[i], keepLevelOne: false, mayHoldLevelOne: true, keepDental)).ToList();
        using var copy = new MemoryStream();
        MappedFile.WriteFiltered(files, copy);
        var text = Encoding.UTF8.GetString(copy.ToArray());

        // No description is written but a dental code's, and that only with its row.
        Assert.Equal(keepDental, text.Contains(DentalShaped, StringComparison.Ordinal));
        Assert.Equal(keepDental ? 1 : 0, text.Split("MADE UP").Length - 1);
        Assert.Contains("G0130", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Files.LevelOneShape, text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_stand_in_for_an_unassigned_code_is_skipped_and_a_real_code_never_is()
    {
        var placeholder = "G" + new string('X', 3) + "1";
        var zip = Rvu(Member2027, Rate2027(placeholder, status: "X"), Rate2027("G0130"));
        Assert.Equal(["G0130"], Read(zip, Rates2027).Select(r => (string)r.Fields["code"].Value!));

        // A pattern wide enough to match a Level II code still keeps it.
        var wide = SourceDefinition.Parse(Repository.Source("physician-fee-schedule").Replace(@"'G[A-Z]{3}\d'", @"'G.{4}'", StringComparison.Ordinal));
        Assert.Equal(["G0130"], Read(zip, Rates2027, wide).Select(r => (string)r.Fields["code"].Value!));
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData(58, "Q")]
    [InlineData(103, "X")]
    [InlineData(116, "8")]
    [InlineData(136, "12")]
    public void An_indicator_outside_the_documented_values_is_refused(int start, string value)
    {
        var line = Rate2027("G0130").Remove(start - 1, value.Length).Insert(start - 1, value);
        var refused = Assert.Throws<ContentException>(() => Read(Rvu(Member2027, line), Rates2027));
        Assert.Contains("is not a listed value", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-04")]
    public void Practice_cost_indices_are_read_by_the_names_of_any_year_and_the_notes_are_left()
    {
        Assert.Equal(["CONTR|01|1.025|0.950|0.600", "CONTR|02|1.000|1.000|1.100"], Read(Rvu(Member2027, Rate2027("G0130")), Gpci).Select(Flat));
        var earlier = Files.Zip((NonQpp2026, Lines(Rate2026("G0130"))), ("GPCI2026.csv", Encoding.UTF8.GetBytes(GpciFile(2026, "with"))));
        Assert.Equal(2, Read(earlier, Gpci2026).Count);

        // RVU26A lists the 2026 work GPCI without and with the 1.0 floor, which H.R. 7148 extended through 2026.
        var both = GpciFile(2026, "with").Replace("2026 PW GPCI (with 1.0 Floor)", "2026 PW GPCI (without 1.0 Floor),2026 PW GPCI (with 1.0 Floor)***", StringComparison.Ordinal)
            .Replace("XX,01,SOMEWHERE,1.025", "XX,01,SOMEWHERE,0.980,1.025", StringComparison.Ordinal).Replace("XX,02,ELSEWHERE**,1.000", "XX,02,ELSEWHERE**,1.000,1.000", StringComparison.Ordinal);
        var january = Files.Zip((NonQpp2026, Lines(Rate2026("G0130"))), ("GPCI2026.csv", Encoding.UTF8.GetBytes(both)));
        Assert.Equal(["CONTR|01|1.025|0.950|0.600", "CONTR|02|1.000|1.000|1.100"], Read(january, Gpci2026).Select(Flat));

        // RVU27A as CMS updated it on December 17, 2026 lists both too, and the floor holds until April 1, 2027 (H.R. 1520,
        // section 301). A later release with one is read; with both, it waits, since the law says which one applies.
        var updated = Files.Zip((Member2027, Lines(Rate2027("G0130"))), ("GPCI2027.csv", Encoding.UTF8.GetBytes(both.Replace("2026", "2027", StringComparison.Ordinal))));
        Assert.Equal(["CONTR|01|1.025|0.950|0.600", "CONTR|02|1.000|1.000|1.100"], Read(updated, Gpci).Select(Flat));
        Assert.Throws<LayoutException>(() => Read(updated, LaterGpci));
        foreach (var floor in new[] { "with", "without" })
        {
            var april = Files.Zip((Member2027, Lines(Rate2027("G0130"))), ("GPCI2027.csv", Encoding.UTF8.GetBytes(GpciFile(2027, floor))));
            Assert.Equal(2, Read(april, LaterGpci).Count);
        }

        // The file CMS published before the law, with the unfloored index alone, is not read for those three months.
        var replaced = Files.Zip((Member2027, Lines(Rate2027("G0130"))), ("GPCI2027.csv", Encoding.UTF8.GetBytes(GpciFile(2027, "without"))));
        Assert.Throws<LayoutException>(() => Read(replaced, Gpci));
    }

    [Fact]
    [Trait("Req", "ING-04")]
    [Trait("Req", "ADJ-10")]
    public void Anesthesia_factors_are_read_from_either_year_layout()
    {
        var definition = SourceDefinition.Parse(Repository.Source("anesthesia"));
        var factors2026 = Files.Zip(
            ("Anesthesia CY 2026 locality adjusted CF with update factor 20NOV25_508.csv", Encoding.UTF8.GetBytes(Anesthesia(2026, "(with 2.5% Statutory increase)  "))),
            ("__MACOSX/._Anesthesia CY 2026 locality adjusted CF with update factor 20NOV25_508.csv", [0]),
            ("Anesthesia CY 2026 locality adjusted CF with update factor 20NOV25.xlsx", [0]));
        // The names of CMS's first CY 2027 file, for a later year; 2027 itself takes only the file updated December 16, 2026.
        var factors2028 = Files.Zip(
            ("Anesthesia CY 2028 locality adjusted CF_28OCT27_Sheet1_508.csv", Encoding.UTF8.GetBytes(Anesthesia(2028, ""))),
            ("Anesthesia CY 2028 locality adjusted CF_28OCT27_Sheet2_508.csv", Encoding.UTF8.GetBytes("Anesthesia Shares,,\n,,\nWork,PE,MP\n0.500,0.300,0.200\n")));
        // As CMS named them in the CY 2027 file updated December 16, 2026.
        var updated2027 = Files.Zip(
            ("Anesthesia CY 2027 locality adjusted CF with work floor and update 12.16.26_508 sheet 1.csv", Encoding.UTF8.GetBytes(Anesthesia(2027, ""))),
            ("Anesthesia CY 2027 locality adjusted CF with work floor and update 12.16.26_508 sheet 2.csv", Encoding.UTF8.GetBytes("Anesthesia Shares,,\n,,\nWork,PE,MP\n0.500,0.300,0.200\n")),
            ("Anesthesia CY 2027 locality adjusted CF with work floor and update factors 16DEC26 .xlsx", [0]));
        foreach (var (zip, file) in new[] { (factors2026, 0), (updated2027, 1), (factors2028, 2) })
        {
            Assert.Equal(["CONTR|01|20.10|20.30|1.000|1.000|1.000", "CONTR|02|19.76|19.95|0.990|0.980|0.970"], Read(zip, file, definition).Select(Flat));
        }

        // The shares, where the file has them as their own sheet; the 2026 file has them only in its workbook.
        Assert.Equal(["0.500|0.300|0.200"], Read(factors2028, 3, definition).Select(Flat));
        Assert.Equal(["0.500|0.300|0.200"], Read(updated2027, 3, definition).Select(Flat));
        using (var archive = new SourceArchive(new MemoryStream(factors2026)))
        {
            Assert.False(archive.Has(definition.Files[3].Member));
        }

        // Another unused column is a layout change.
        var extra = Files.Zip(("Anesthesia CY 2028 locality adjusted CF_28OCT27_508.csv", Encoding.UTF8.GetBytes(Anesthesia(2028, "").Replace("MP GPCI,", "MP GPCI,Extra,", StringComparison.Ordinal))));
        Assert.Throws<LayoutException>(() => Read(extra, 2, definition));
    }

    [Theory]
    [Trait("Req", "ING-11")]
    [InlineData("linkYear: true, until: 2027-04-01", "otherFiles: true, until: 2027-04-01", "dates.until needs dates.linkYear")]
    public void An_end_of_dates_without_the_year_it_is_in_is_refused(string from, string to, string reason)
    {
        var yaml = Repository.Source("anesthesia").Replace(from, to, StringComparison.Ordinal);
        Assert.Contains(reason, Assert.Throws<InvalidDataException>(() => SourceDefinition.Parse(yaml)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "CPT-09")]
    [Trait("Req", "ING-22")]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void Base_units_under_three_header_rows_cover_their_year_and_later_ones(bool licensed, int rows)
    {
        var definition = SourceDefinition.Parse(Repository.Source("anesthesia-base-units"));
        var zip = Files.Zip(("Section 508 compliant version of CY_2022_Anesthesia_Base_Units_110921.txt", Encoding.UTF8.GetBytes($"CODE\t2022\n\tBASE\n\tUNIT\n{Files.LevelOneShape}\t5\n")));
        using var archive = new SourceArchive(new MemoryStream(zip));
        var file = new MappedFile(archive, definition.Files[2], licensed, mayHoldLevelOne: true);
        Assert.Equal(rows, file.Read().Count());
        Assert.Equal(1, file.LevelOneRowsDropped);
        Assert.Equal(new DateSpan(new DateOnly(2022, 1, 1), MappedFile.Onward), file.ServiceDates(new(2022)));
    }

    [Theory]
    [Trait("Req", "ING-11")]
    [InlineData("absentFrom: 2027-01-01\n    format: fixed\n    dates: { linkQuarter: true }\n    records: *records\n    placeholder: *placeholder\n    fields:\n      code: { column: HCPCS Code, start: 1, length: 5, type: code }\n      modifier:", "absentFrom: 2028-01-01\n    format: fixed\n    dates: { linkQuarter: true }\n    records: *records\n    placeholder: *placeholder\n    fields:\n      code: { column: HCPCS Code, start: 1, length: 5, type: code }\n      modifier:", "one file for any date")]
    [InlineData("    member: 'GPCI\\d{4}\\.csv'\n", "    member: 'GPCI\\d{4}\\.csv'\n    placeholder: 'x'\n", "placeholder and no code")]
    [InlineData("    placeholder: &placeholder", "    ignoreLike: ['x']\n    placeholder: &placeholder", "ignoreLike are for files")]
    public void A_definition_whose_files_overlap_or_misuse_an_option_is_refused(string from, string to, string reason)
    {
        var yaml = Repository.Source("physician-fee-schedule");
        Assert.Contains(from, yaml, StringComparison.Ordinal);
        Assert.Contains(reason, Assert.Throws<InvalidDataException>(() => SourceDefinition.Parse(yaml.Replace(from, to, StringComparison.Ordinal))).Message, StringComparison.Ordinal);
    }

    /// <summary>A release with the 2027 relative value file and the practice cost indices.</summary>
    internal static byte[] Rvu(string member, params string[] lines) => Files.Zip(
        ("padding", new byte[100_000]),
        (member, Lines(lines)),
        ("GPCI2027.csv", Encoding.UTF8.GetBytes(GpciFile(2027, "with"))),
        ("RVU27A.pdf", [0]));

    internal static string GpciFile(int year, string floor) => $"""
        ADDENDUM E. CY {year} GEOGRAPHIC PRACTICE COST INDICES (GPCIs) BY STATE AND MEDICARE LOCALITY,,,,,,
        ,,,,,,
        Medicare Administrative Contractor (MAC),State,Locality Number,Locality Name,{year} PW GPCI ({floor} 1.0 Floor),{year} PE GPCI,{year} MP GPCI
        CONTR,XX,01,SOMEWHERE,1.025,0.950,0.600
        CONTR,XX,02,ELSEWHERE**,1.000,1.000,1.100
        "MAC Assignments as of January 1, {year}",,,,,,
        ,,,,,,
        **PE GPCI reflects a floor.,,,,,,
        """;

    /// <summary>A line of the 2027 relative value file.</summary>
    internal static string Rate2027(string code, string modifier = "", string status = "A", string work = "0.25") => Fixed(
        193,
        (1, 5, code), (6, 2, modifier), (8, 50, "MADE UP"), (58, 1, status), (60, 6, work), (67, 6, "1.10"), (73, 2, "NA"), (76, 6, "0.40"),
        (85, 5, "0.02"), (103, 1, "1"), (104, 3, "XXX"), (107, 3, ".00"), (110, 3, ".00"), (113, 3, ".00"), (116, 1, "4"), (117, 1, "0"),
        (118, 1, "9"), (119, 1, "9"), (120, 1, "9"), (132, 2, "09"), (136, 2, "88"), (142, 8, "30.1234"), (150, 6, "0.90"), (156, 6, "0.30"), (162, 6, "0.01"),
        (168, 8, "30.5678"), (176, 6, "0.80"), (182, 6, "0.20"), (188, 6, "0.03"));

    /// <summary>A line of a 2026 relative value file.</summary>
    internal static string Rate2026(string code, string conversionFactor = "30.1234") => Fixed(
        171,
        (1, 5, code), (8, 50, "MADE UP"), (58, 1, "A"), (60, 6, "0.25"), (67, 6, "1.10"), (73, 2, "NA"), (76, 6, "0.40"),
        (85, 5, "0.02"), (103, 1, "1"), (104, 3, "XXX"), (107, 3, ".00"), (110, 3, ".00"), (113, 3, ".00"), (116, 1, "4"), (117, 1, "0"),
        (118, 1, "9"), (119, 1, "9"), (120, 1, "9"), (133, 8, conversionFactor), (142, 2, "09"), (146, 2, "88"), (152, 6, "0.90"), (159, 6, "0.30"), (166, 6, "0.01"));

    internal static string Anesthesia(int year, string increase) => $"""
        Locality-Adjusted Anesthesia Conversion Factors as a result of the CY {year} Final Rule,,,,,,,
        "See tab 'Anesthesia Shares' for the Work, PE, and MP Shares",,,,,,,
        Updated 10/28/2026,,,,,,,
        ,,,,,,,
        Contractor,Locality,Locality Name,{year} Work GPCI,{year} PE GPCI,{year} MP GPCI,Non-Qualifying APM National Anes CF {increase}of 20.1000,Qualifying APM National Anes CF {increase}of 20.3000
        CONTR ,01 ,SOMEWHERE,1.000 ,1.000 ,1.000 ,20.10 ,20.30
        CONTR ,02 ,ELSEWHERE*,0.990 ,0.980 ,0.970 ,19.76 ,19.95
        """;

    private static byte[] Lines(params string[] lines) =>
        Encoding.Latin1.GetBytes(string.Join("\r\n", ["HDR MADE UP NOTICE", "HDR", .. lines]) + "\r\n");

    // Right-aligned in its place, as the file's numbers are; text is left-aligned.
    private static string Fixed(int length, params (int Start, int Length, string Value)[] places)
    {
        var line = new StringBuilder(new string(' ', length));
        foreach (var (start, width, value) in places)
        {
            var text = char.IsAsciiDigit(value.LastOrDefault()) && value.Contains('.', StringComparison.Ordinal) ? value.PadLeft(width) : value.PadRight(width);
            line.Remove(start - 1, width).Insert(start - 1, text);
        }

        return line.ToString();
    }

    [Theory]
    [Trait("Req", "ING-04")]
    [Trait("Req", "CPT-09")]
    [InlineData("2010anesBASEfin.csv", ",", 0)]
    [InlineData("2011anesBASEfin.txt", "\t", 0)]
    [InlineData("2013anesBASEfin.csv", ",", 1)]
    [InlineData("cms1676f_cy_2018_anesthesia_base_units.txt", "\t", 2)]
    public void Base_units_of_earlier_years_are_read_by_their_names_and_2013s_codes_get_their_zeros_back(string member, string separator, int mapping)
    {
        // Every row is Level I: built at run time, and kept only with a license. 2013's copy dropped the leading zeros.
        var code = Files.LevelOneShape;
        var written = member.StartsWith("2013", StringComparison.Ordinal) ? code.TrimStart('0').Insert(0, "1")[..4] : code;
        var expected = member.StartsWith("2013", StringComparison.Ordinal) ? written.PadLeft(5, '0') : code;
        var text = string.Join("\n", $"CODE{separator}2013", $"{separator}BASE", $"{separator}UNIT", $"{written}{separator}5") + "\n";
        var definition = SourceDefinition.Parse(Repository.Source("anesthesia-base-units"));
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((member, Encoding.UTF8.GetBytes(text)), ("x.xlsx", [1]))));
        Assert.Equal(mapping, definition.Files.FindIndex(m => archive.Has(m.Member)));
        Assert.Single(definition.Files, m => archive.Has(m.Member));

        var licensed = new MappedFile(archive, definition.Files[mapping], keepLevelOne: true, mayHoldLevelOne: true);
        Assert.Equal([$"{expected}|5"], licensed.Read().Select(Flat));
        var unlicensed = new MappedFile(archive, definition.Files[mapping], keepLevelOne: false, mayHoldLevelOne: true);
        Assert.Empty(unlicensed.Read());
        Assert.Equal(1, unlicensed.LevelOneRowsDropped);
    }

    // As CMS's pages show: the index names RVU24AR, and its own page says "rates effective March 9, 2024".
    [Fact]
    [Trait("Req", "ING-22")]
    public void A_replacing_release_is_marked_and_its_page_gives_the_day_it_takes_effect()
    {
        var definition = Definition();
        var index = new Uri("https://www.cms.gov/medicare/payment/fee-schedules/physician/pfs-relative-value-files");
        var listed = Discovery.Read(definition, index, """
            <main><ul><li><a href="pfs-relative-value-files/rvu27a">RVU27A</a></li><li><a href="pfs-relative-value-files/rvu27ar">RVU27AR</a></li><li><a href="pfs-relative-value-files/rvu27ar1">RVU27AR1</a></li></ul></main>
            """);
        Assert.Equal([("RVU27A", 1, 0), ("RVU27AR", 1, 1), ("RVU27AR1", 1, 2)], listed.Select(l => (l.Name, l.Month ?? 0, l.Replaces)));

        var replacing = Discovery.ReadReleasePage(definition, listed[1], """
            <main><p>Medicare Physician Fee Schedule rates effective February 15, 2027.</p>
            <a href="/files/zip/rvu27ar-posted-02-16-2027.zip">RVU27AR - Posted 02/16/2027</a></main>
            """);
        Assert.Equal((new DateOnly(2027, 2, 15), new DateOnly(2027, 2, 16)), (replacing.StartsOn, replacing.Published));
        Assert.Equal("https://www.cms.gov/files/zip/rvu27ar-posted-02-16-2027.zip", replacing.File?.AbsoluteUri);

        // A page that links a replacing release's file too still gives RVU27A its own, and reads no day for it.
        var original = Discovery.ReadReleasePage(definition, listed[0], """
            <main><p>Rates effective January 1, 2027, through February 14, 2027.</p>
            <a href="/files/zip/rvu27a-updated-02-16-2027.zip">RVU27A - Updated 02/16/2027</a>
            <a href="/files/zip/rvu27ar-posted-02-16-2027.zip">RVU27AR - Posted 02/16/2027</a></main>
            """);
        Assert.Equal(("https://www.cms.gov/files/zip/rvu27a-updated-02-16-2027.zip", (DateOnly?)null), (original.File?.AbsoluteUri, original.StartsOn));

        var yaml = Repository.Source("physician-fee-schedule");
        Assert.Contains("startsOn", Assert.Throws<InvalidDataException>(() => SourceDefinition.Parse(yaml.Replace("(?<date>[A-Z][a-z]+ \\d{1,2}, \\d{4})", "[A-Z][a-z]+", StringComparison.Ordinal))).Message, StringComparison.Ordinal);
    }

    private static SourceDefinition Definition() => SourceDefinition.Parse(Repository.Source("physician-fee-schedule"));

    private static List<SourceRecord> Read(byte[] zip, int file, SourceDefinition? definition = null)
    {
        definition ??= Definition();
        using var archive = new SourceArchive(new MemoryStream(zip));
        return [.. new MappedFile(archive, definition.Files[file], keepLevelOne: false, definition.Terms.LevelOne != LevelOneContent.Absent).Read()];
    }

    private static string Flat(SourceRecord record) =>
        string.Join('|', record.Fields.Values.Select(v => v.Kind == ValueKind.Present ? Convert.ToString(v.Value, System.Globalization.CultureInfo.InvariantCulture) : ""));
}
