using System.Globalization;
using System.Text;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Parquet;
using Parquet.Schema;
using Parquet.Serialization;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// CMS's hospital outpatient files (PS-OPPS): addenda A and B, the final rule's addenda J, M and R, its hospital impact
/// file and the outpatient Provider Specific File, read from synthetic files in the layouts of the 2026 releases (and
/// 2027 where it differs). Codes are HCPCS Level II or the shape of a Level I code built at run time; every amount, CCN,
/// NPI and name is made up.
/// </summary>
public sealed class OppsSourceTests
{
    internal const string CodeMember = "508-compliant-version-2026_October_Web_Addendum_B.10.14.26.txt";
    internal const string ApcMember = "2026 April Web Addendum A.03.23.26.csv";
    internal const string RankMember = "2026 NFRM Addendum J - Rank for Primary Assignment.11.20.2025.csv";
    internal const string ComplexityMember = "2026 NFRM Addendum J - Complexity Adjustments.11.20.2025.csv";
    internal const string CompositeMember = "2026 NFRM Addendum M.11.20.2025.csv";
    internal const string OffsetMember = "2026 NFRM Addendum R.11.20.2025.csv";
    internal const string ImpactMember = "2026 NFRM OPPS Hospital Impact File.12.15.25.csv";
    internal const string NextImpactMember = "FR27 OPPS Impact File 10.28.26.csv";
    internal const string RuleCodeMember = "2027 FR Addendum B.11.10.26.csv";
    internal const string RuleApcMember = "2027 FR Addendum A.11.10.26.csv";
    internal const string ProviderMember = "OPSF_LRO_2026-07-01.parquet";

    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Req", "CPT-09")]
    public void Codes_keep_their_status_indicator_apc_rate_and_copayments()
    {
        var file = Codes(
            "G0463\tSynthetic\tJ2\t5012\t1.4879\t$136.02\t.\t$27.21\t\t\t\t\t",
            "A9513\tSynthetic\tK\t9067\t\t\"$1,350.845\"\t.\t$270.17\t\t$270.17\t\t\"Copayments capped at inpatient deductible of $1,736.00.\"\t*",
            "G0121\tSynthetic\tT \t5311\t10.3933\t$950.10\t$0.00\t$0.00\t\t\t\t\t",
            "A4341 \tSynthetic\tN\t\t\t\t\t\t\t\t\t\t",
            $"{Files.LevelOneShape}\tSynthetic\tJ1\t5072\t1\t$1.00\t.\t$0.20\t\t\t\t\t");
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((CodeMember, file))));
        var mapped = new MappedFile(archive, Definition("opps").Files[0], keepLevelOne: false, mayHoldLevelOne: true);

        var rows = mapped.Read().ToList();
        Assert.Equal(1, mapped.LevelOneRowsDropped);
        Assert.Equal(
            ["G0463|J2|5012|136.02||27.21|", "A9513|K|9067|1350.845||270.17|270.17", "G0121|T|5311|950.10|0.00|0.00|", "A4341|N|||||"],
            rows.Select(Flat));
        Assert.Equal(ValueKind.NotApplicable, rows[0].Fields["copayment"].Kind);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_stray_byte_after_a_code_is_not_part_of_it_and_a_level_one_code_with_one_is_still_dropped()
    {
        // As three 2026 releases end two codes with byte 0xFF.
        var text = Encoding.Latin1.GetString(Codes("G0465ÿ,Synthetic,T,5311,1,$1.00,.,$0.20,,,,,", $"{Files.LevelOneShape}ÿ,Synthetic,J1,5072,1,$1.00,.,$0.20,,,,,"))
            .Replace('\t', ',');
        using var archive = new SourceArchive(new MemoryStream(Files.Zip(("2026 July Web Addendum B.07.13.26.csv", Encoding.Latin1.GetBytes(text)))));
        var mapped = new MappedFile(archive, Definition("opps").Files[0], keepLevelOne: false, mayHoldLevelOne: true);
        Assert.Equal(["G0465|T|5311|1.00||0.20|"], mapped.Read().Select(Flat));
        Assert.Equal(1, mapped.LevelOneRowsDropped);
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("G0463\tSynthetic\tZ9\t5012\t1\t$1.00\t.\t$0.20\t\t\t\t\t", "is not a listed value")]
    [InlineData("G0463\tSynthetic\tJ2\t5012\t1\t$1.00\tnone\t$0.20\t\t\t\t\t", "is not a number")]
    public void A_value_outside_the_addendum_is_refused(string row, string message)
    {
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((CodeMember, Codes(row)))));
        var mapped = new MappedFile(archive, Definition("opps").Files[0], keepLevelOne: false, mayHoldLevelOne: true);
        Assert.Contains(message, Assert.Throws<ContentException>(() => mapped.Read().ToList()).Message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData(true)]
    [InlineData(false)]
    public void Payment_groups_are_read_with_or_without_the_column_of_change_marks(bool marks)
    {
        var header = "APC,Group Title,SI,Relative Weight,Payment Rate,National Unadjusted Copayment,Minimum Unadjusted Copayment,IRA Coinsurance percentage,Adjusted Beneficiary Copayment,Drug and Device Pass-Through Expiration during Calendar Year,Note" + (marks ? ",* Indicates a Change" : ",,,");
        var rows = new[]
        {
            "0701,Synthetic drug,K,,\"$4,146.335\",.,$829.27,,$829.27,,,",
            "1491,New Technology  - Level 1A ($0-$10),S,,$5.00,.,$1.00,,,,,",
            "8011,Comprehensive Observation Services,J2,29.2310,\"$2,672.15\",.,$534.43,,,,,",
        };
        var file = Encoding.UTF8.GetBytes(string.Join("\r\n", [",Addendum A.- OPPS APCs for CY 2026,,,,,,,,,,", ",Synthetic note.,,,,,,,,,,", header, .. rows]) + "\r\n");
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((ApcMember, file))));
        var mapped = new MappedFile(archive, Definition("opps-apc").Files[0], keepLevelOne: false, mayHoldLevelOne: false);
        Assert.Equal(
            ["0701|Synthetic drug|K|4146.335||829.27|829.27", "1491|New Technology  - Level 1A ($0-$10)|S|5.00||1.00|", "8011|Comprehensive Observation Services|J2|2672.15||534.43|"],
            mapped.Read().Select(Flat));
    }

    [Fact]
    [Trait("Req", "PS-08")]
    [Trait("Req", "CPT-09")]
    public void The_rule_addenda_give_ranks_complexity_adjustments_composites_and_remedy_offset_hospitals()
    {
        var one = Files.LevelOneShape;
        using var archive = new SourceArchive(new MemoryStream(Files.Zip(
            (RankMember, Csv(
                ",Addendum J for CY2026 ranks to determine primary assignment of comprehensive HCPCS codes,,,,,,,,,",
                "HCPCS Code,Short Descriptor,SI,APC Assignment,APC Geometric Mean Cost of Single J1 Unit Claims,Full Claim Population Service Frequency,Single J1 Unit Claim Service Frequency,Geometric Mean Cost of Single J1 Unit Claims,Rank Used for Primary Assignment,Deleted Code,",
                "C9600,Synthetic,J1,5193,\"10,000.00\",53,51,\"10,000.00\",1, ,",
                "C9601,Synthetic,J1,5192,720.10,353,279,659.75,\"3,550\", ,",
                $"{one},Synthetic,J1,5072,1.00,1,1,1.00,2, ,")),
            (ComplexityMember, Csv(
                ",Addendum J for CY2026 complexity adjustments of combinations of comprehensive HCPCS codes,,,,,,,,",
                "Primary HCPCS Code,Primary Short Descriptor,Primary SI,Primary APC Assignment,Secondary J1 or Add-on HCPCS Code,Secondary Short Descriptor,Secondary SI,Secondary APC Assignment,Complexity Adjusted HCPCS Assignment,Complexity Adjusted APC Assignment",
                "C9600,Synthetic,J1,5193,C9601,Synthetic,J1,5192,C960A,5194",
                "C9600,Synthetic,J1,5193,C9601,Synthetic,J1,5192,C960A,5194 ",
                $"C9600,Synthetic,J1,5193,{one},Synthetic,J1,5072,C960B,5194")),
            (CompositeMember, Csv(
                ",Addendum M.- HCPCS Codes for Assignment to Composite APCs for CY 2026,,,,",
                ",Synthetic copyright line.,,,,",
                "HCPCS Code,Short Descriptor, CI, SI,Single Code APC Assignment ,Composite APC Assignment ",
                "C8901,Synthetic,,Q3,5523,8007 or 8008",
                "G0451,Synthetic,,Q3,5822,8010",
                $"{one},Synthetic,,Q3,5521,\"5041, 5045\"")),
            (OffsetMember, Csv(
                "Addendum R.  List of Providers Subject To The Reduction to Non-Drug Item and Service Payments as a Result of the 340B Payment Policy Remedy.,,,,",
                "\"Providers that began billing Medicare under the OPPS after January 1, 2018 are not included in this list and will not be subject to the proposed reduction. \",,,,",
                ",,,,",
                "Provider CCN,Provider Name,State,,",
                "990001,\"SYNTHETIC HOSPITAL, AN AFFILIATE\",XX,,")),
            (RuleCodeMember, Csv(
                ",Addendum B.- OPPS Payment by HCPCS Code for CY 2027,,,,,,,,,,,",
                "HCPCS Code,Short Descriptor,CI,SI,APC,Relative Weight,Payment Rate,National Unadjusted Copayment, Minimum Unadjusted Copayment,IRA Coinsurance Percentage,Adjusted Beneficiary Copayment,Drug and Device Pass-Through Expiration during Calendar Year,Note",
                "C9600,Synthetic,CH,O1,1509,,$750.00,.,$150.00,,,,",
                "J1100,Synthetic,,K,9001,,\"$1,350.845\",.,$270.17,,,,",
                $"{one},Synthetic,,S,5521,1,$1.00,.,$0.20,,,,")),
            (RuleApcMember, Csv(
                ",Addendum A.- OPPS APCs for CY 2027,,,,,,,,,",
                "APC,Group Title,SI,Relative Weight,Payment Rate,National Unadjusted Copayment,Minimum Unadjusted Copayment,IRA Coinsurance percentage,Adjusted Beneficiary Copayment,Drug and Device Pass-Through Expiration during Calendar Year,Note",
                "1509,Synthetic Software,O1,,$750.00,.,$150.00,,,,",
                "2030,Synthetic Device,H,,,.,.,,,12/31/2027,")))));
        // The 2027 ranks come from a workbook, read below through the pipeline.
        var files = Definition("opps-rule").Files.Where(f => !f.LicensedOnly).ToList();
        var read = files.Select(f => new MappedFile(archive, f, keepLevelOne: false, mayHoldLevelOne: true)).ToList();

        Assert.Equal(["C9600|1", "C9601|3550"], read[0].Read().Select(Flat));
        Assert.Equal(["C9600|C9601|5194"], read[1].Read().Select(Flat));
        Assert.Equal(["C8901|8007 or 8008", "G0451|8010"], read[2].Read().Select(Flat));
        Assert.Equal(["990001"], read[3].Read().Select(Flat));

        // Addenda A and B, which price January to March until CMS posts that quarter's.
        Assert.Equal(["C9600|O1|1509|750.00||150.00|", "J1100|K|9001|1350.845||270.17|"], read[4].Read().Select(Flat));
        Assert.Equal(["1509|Synthetic Software|O1|750.00||150.00|", "2030|Synthetic Device|H||||"], read[5].Read().Select(Flat));
        Assert.Equal([1, 1, 1, 0, 1, 0], read.Select(r => r.LevelOneRowsDropped));
    }

    [Fact]
    [Trait("Req", "DB-02")]
    public void A_complexity_adjustment_repeated_in_every_cell_is_read_once_and_one_that_differs_is_not()
    {
        static List<string> Read(params string[] rows)
        {
            using var archive = new SourceArchive(new MemoryStream(Files.Zip((ComplexityMember, Csv([
                "Primary HCPCS Code,Primary Short Descriptor,Primary SI,Primary APC Assignment,Secondary J1 or Add-on HCPCS Code,Secondary Short Descriptor,Secondary SI,Secondary APC Assignment,Complexity Adjusted HCPCS Assignment,Complexity Adjusted APC Assignment",
                .. rows])))));
            return [.. new MappedFile(archive, Definition("opps-rule").Files.Single(f => f.Table == "opps_complexity"), keepLevelOne: false, mayHoldLevelOne: true).Read().Select(Flat)];
        }

        const string Row = "C9600,Synthetic,J1,5193,C9601,Synthetic,J1,5192,C960A,5194";
        Assert.Equal(["C9600|C9601|5194"], Read(Row, Row));
        // Another value under the same key is left for the key check to refuse.
        Assert.Equal(["C9600|C9601|5194", "C9600|C9601|5195"], Read(Row, Row.Replace(",5194", ",5195", StringComparison.Ordinal)));
        Assert.Equal(2, Read(Row, Row.Replace("Synthetic,J1,5192", "Other,J1,5192", StringComparison.Ordinal)).Count);
    }

    // The 2027 file adds the cost-of-living factor, which the 2026 file, replaced before the factor existed, has no column for.
    [Theory]
    [Trait("Req", "PS-06")]
    [Trait("Req", "GEO-03")]
    [InlineData(ImpactMember, false)]
    [InlineData(NextImpactMember, true)]
    public void The_impact_file_gives_each_hospitals_name_area_wage_index_rural_adjustment_and_cost_of_living(string member, bool withCostOfLiving)
    {
        var living = withCostOfLiving ? "Cost of Living Adjustment," : "";
        var livingValue = withCostOfLiving ? "1.25," : "";
        var file = Impact(
            living,
            $"990001,Synthetic Medical Center,{Area},\"539,111.7\",0,{livingValue}0.9049,1,OURBAN,ESC,27.52%,0.142,\"$1.00\",\"$1.00\",\"$1.00\",296,MINOR,3,N,\"137,245\"",
            $"990002,Synthetic Rural Hospital,   99,\"1.0\",1,{livingValue}0.7393,1,RURAL,ESC,1%,0.2,$1.00,$1.00,$1.00,1,NONE,3,N,1");
        using var archive = new SourceArchive(new MemoryStream(Files.Zip(("508 Version OPPS Hospital Impact File/" + member, file), ("2026 NFRM OPPS Hospital Impact File.12.15.25.xlsx", [1]))));
        var mapped = new MappedFile(archive, Definition("opps-hospitals").Files[withCostOfLiving ? 1 : 0], keepLevelOne: false, mayHoldLevelOne: false);
        var factor = withCostOfLiving ? "1.25" : "";
        Assert.Equal([$"990001|Synthetic Medical Center|{Area}|N|0.9049|N|{factor}", $"990002|Synthetic Rural Hospital|99|Y|0.7393|N|{factor}"], mapped.Read().Select(Flat));
    }

    // The two lists CMS posts beside each year's OPPS policy files, as 2026's and 2027's are laid out: the names end in a
    // column without one, and 2026's second list ends in empty rows. Hospitals and values are synthetic.
    [Theory]
    [Trait("Req", "PS-06")]
    [Trait("Req", "ING-05")]
    [InlineData("508 Version 2026 OPPS Supplemental and Transitional Exception Wage Index/2026 OPPS Supplemental and Transitional Exception Wage index - Supplemental Wage Index.12.11.25.csv", "508 Version 2026 OPPS Supplemental and Transitional Exception Wage Index/2026 OPPS Supplemental and Transitional Exception Wage index - Transitional Exception WI.12.11.25.csv")]
    [InlineData("508-Version-Supplemental Wage Index.csv", "508-Version-Transitional Exception WI.csv")]
    public void The_yearly_wage_index_lists_give_each_hospitals_prior_and_special_wage_index(string supplemental, string exceptions)
    {
        const string prior = "Supplemental Wage Index (CY 2026 wage used in CY 2027 wage index calculation)";
        var archive = Files.Zip(
            (supplemental.Replace("Supplemental Wage Index", "README", StringComparison.Ordinal), Encoding.UTF8.GetBytes("\"Notes\"\n")),
            (supplemental, Encoding.UTF8.GetBytes($"\uFEFFProvider,Supplemental Wage Index Flag,{prior},\r\n990001,1,0.9049,\r\n990002,1,0.7393,\r\n")),
            (exceptions, Encoding.UTF8.GetBytes($"Provider,Supplemental Wage Index Flag,{prior},Special Payment Indicator,Special Wage Index,\r\n990002,1,0.7393,1,0.7713,\r\n,,,,,\r\n,,,,,\r\n")));
        using var opened = new SourceArchive(new MemoryStream(archive));
        Assert.Equal(["990001|0.9049", "990002|0.7393"], new MappedFile(opened, Definition("opps-wage-index").Files[0], keepLevelOne: false, mayHoldLevelOne: false).Read().Select(Flat));
        Assert.Equal(["990002|0.7713"], new MappedFile(opened, Definition("opps-wage-index").Files[1], keepLevelOne: false, mayHoldLevelOne: false).Read().Select(Flat));
    }

    // The drug sheet of the final rule's cost statistics: a code can have been replaced, have no claims or be gone, and a code
    // that is Level I in either year is left out without a license (CPT-09). Values are synthetic.
    [Fact]
    [Trait("Req", "PS-07")]
    [Trait("Req", "CPT-09")]
    public void The_cost_statistics_give_each_drugs_average_cost_by_its_code_of_the_payment_year()
    {
        const string member = "508 Version/2027 FR Drug Blood Brachy and Skin Subs Cost Statistics File.11.04.2026xlsx- Drug.csv";
        const string header = "2025 HCPCS,2025 Short Descriptor,2025 Days,2025 Units,2025 Total Cost,2025 Minimum Unit Cost,2025 Maximum Unit Cost,2025 Mean Unit Cost,2025 Geometric Mean Unit Cost,2025 Geometric Mean Day Cost,2025 Median Unit Cost,2025 Median Day Cost,2025 CV (%) of Unit Cost,Final CY 2027 XRef HCPCS/CPT Code(s),Final CY 2027 XRef SI,Final CY 2027 XRef APC,Final CY 2027 Payment Rate";
        var levelOne = new string('9', 5);
        var rows = string.Join('\n', header,
            "A9507,Made up,4,5,\"6,000.00\",1,2,\"1,200.50\",1,1,1,1,9.5,A9507,K,9999,\"$1,200.500\"",
            "C9507,Replaced,1,1,1,1,1,3.25,1,1,1,1,,J0666,K1,0763,$1.426",
            "J0665,No claims,,,,,,,,,,,,J0666,K1,0763,$1.426",
            "J0670,Gone,1,1,1,1,1,7,1,1,1,1,1,,D,,",
            $"{levelOne},Level I,1,1,1,1,1,8,1,1,1,1,1,{levelOne},K,1630,$8.000") + "\n";
        using var opened = new SourceArchive(new MemoryStream(Files.Zip((member, Encoding.UTF8.GetBytes(rows)), (member.Replace("- Drug", "- Blood", StringComparison.Ordinal), [1]))));
        string[] levelTwo = ["A9507|A9507|1200.50", "C9507|J0666|3.25", "J0665|J0666|", "J0670||7"];
        Assert.Equal(levelTwo, new MappedFile(opened, Definition("opps-drug-costs").Files[0], keepLevelOne: false, mayHoldLevelOne: true).Read().Select(Flat));
        Assert.Equal([.. levelTwo, $"{levelOne}|{levelOne}|8"], new MappedFile(opened, Definition("opps-drug-costs").Files[0], keepLevelOne: true, mayHoldLevelOne: true).Read().Select(Flat));
    }

    // From 2027 a file without the factor would price hospitals in Alaska and Hawaii too low, so its layout is refused.
    [Fact]
    [Trait("Req", "ING-05")]
    public void An_impact_file_from_2027_without_the_cost_of_living_factor_is_a_layout_change()
    {
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((NextImpactMember, Impact("")))));
        Assert.Throws<LayoutException>(() => new MappedFile(archive, Definition("opps-hospitals").Files[1], keepLevelOne: false, mayHoldLevelOne: false));
    }

    [Fact]
    [Trait("Req", "GEO-03")]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "PS-06")]
    public async Task The_provider_specific_file_is_read_from_parquet_with_its_dates_and_indicators()
    {
        // The second record as a children's hospital the impact file leaves out: what its wage index is worked out from.
        var county = 1013.ToString("D5", CultureInfo.InvariantCulture);
        var file = await Parquet(
            new ProviderRecord { providerCcn = "990001", nationalProviderIdentifier = "1234567890", effectiveDate = new DateTime(2025, 10, 1), providerType = "16", hospitalQualityIndicator = "1" },
            new ProviderRecord
            {
                providerCcn = "990002",
                nationalProviderIdentifier = null,
                effectiveDate = new DateTime(2024, 1, 1),
                terminationDate = new DateTime(2026, 3, 31),
                providerType = "05",
                hospitalQualityIndicator = "",
                specialPaymentIndicator = " ",
                cbsaActualGeographicLocation = Area,
                cbsaWageIndexLocation = "",
                paymentCbsa = "",
                specialWageIndex = 0.8854,
                stateCode = "01",
                countyCode = county,
                supplementalWageIndexIndicator = "1",
                supplementalWageIndex = 0.9123,
            });
        using var archive = new SourceArchive(new MemoryStream(Files.Zip(("2026Q4/PSF Parquet (July 2026)/" + ProviderMember, file), ("2026Q4/PSF Parquet (July 2026)/IPSF_INP_2026-07-01.parquet", [1]))));
        var mapped = new MappedFile(archive, Definition("opsf").Files[0], keepLevelOne: false, mayHoldLevelOne: false);
        Assert.Equal(
            ["990001|1234567890|2025-10-01||16|1|N|||||||||", $"990002||2024-01-01|2026-03-31|05||N||{Area}|||0.8854|01|{county}|1|0.9123"],
            mapped.Read().Select(Flat));

        // A release covers its link's month onward, including one posted mid-quarter.
        Assert.Equal(new DateOnly(2026, 7, 1), mapped.ServiceDates(new LinkDates(2026, 7))!.Value.From);
        Assert.Equal(new DateOnly(2026, 11, 1), mapped.ServiceDates(new LinkDates(2026, 11))!.Value.From);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public async Task A_new_column_in_the_provider_specific_file_is_a_layout_change()
    {
        var file = await Parquet(new ExtendedRecord { providerCcn = "990001", effectiveDate = new DateTime(2025, 10, 1), newField = "x" });
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((ProviderMember, file))));
        Assert.Contains("newField", Assert.Throws<LayoutException>(() => new MappedFile(archive, Definition("opsf").Files[0], keepLevelOne: false, mayHoldLevelOne: false)).Diff.Unexpected);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public async Task A_parquet_file_with_more_cells_than_the_limit_is_refused_from_its_footer()
    {
        // One column of zeros: within the 100 MB size limit, it holds more than 10,000,000 cells.
        var schema = new ParquetSchema(new DataField<int>("zero"));
        using var stream = new MemoryStream();
        await using (var writer = await ParquetWriter.CreateAsync(schema, stream, cancellationToken: TestContext.Current.CancellationToken))
        {
            using var group = writer.CreateRowGroup();
            await group.WriteAsync<int>(schema.DataFields[0], new int[10_000_001], cancellationToken: TestContext.Current.CancellationToken);
        }

        Assert.True(stream.Length < 100 * 1024 * 1024);
        stream.Position = 0;
        Assert.Contains("too large", Assert.Throws<ContentException>(() => Columnar.Read(stream, "file.parquet")).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public async Task A_parquet_file_that_expands_beyond_the_limit_is_refused_from_its_footer()
    {
        // 210 values of one MiB each, written without a dictionary: a few compressed megabytes that expand past 200 MB.
        var schema = new ParquetSchema(new DataField<string>("text"));
        var value = new string('a', 1024 * 1024);
        using var stream = new MemoryStream();
        await using (var writer = await ParquetWriter.CreateAsync(schema, stream, new ParquetOptions { DictionaryEncodingThreshold = 0 }, cancellationToken: TestContext.Current.CancellationToken))
        {
            using var group = writer.CreateRowGroup();
            await group.WriteAsync(schema.DataFields[0], Enumerable.Repeat(value, 210).ToList(), null);
        }

        Assert.True(stream.Length < 100 * 1024 * 1024);
        stream.Position = 0;
        Assert.Contains("too large", Assert.Throws<ContentException>(() => Columnar.Read(stream, "file.parquet")).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_damaged_parquet_file_is_refused_without_its_content()
    {
        using var archive = new SourceArchive(new MemoryStream(Files.Zip((ProviderMember, Encoding.UTF8.GetBytes("PAR1 not really")))));
        var error = Assert.Throws<ContentException>(() => new MappedFile(archive, Definition("opsf").Files[0], keepLevelOne: false, mayHoldLevelOne: false));
        Assert.DoesNotContain("not really", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-11")]
    public void A_quarters_addendum_is_found_through_its_own_page()
    {
        // As the addenda page and two quarter pages read on 2026-12-12.
        const string landing = """
            <main><ul>
            <li><a href="/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates/october-2026-addendum-q">October 2026</a></li>
            <li><a href="/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates/october-2026-addendum-b">October 2026 - Updated 10/15/2026</a></li>
            <li><a href="/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates/october-2026-addendum">October 2026 - Updated 10/15/2026</a></li>
            <li><a href="/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates/cy-2026-april-opps-addendum-b">April 2026</a></li>
            <li><a href="/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates/october-2025-addendum-b">October 2025</a></li>
            </ul></main>
            """;
        var page = new Uri("https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates");
        var codes = Definition("opps");
        var listed = Discovery.Read(codes, page, landing);
        Assert.Equal(
            ["October 2026 - Updated 10/15/2026|2026|10|2026-10-15", "April 2026|2026|4|"],
            listed.Select(r => $"{r.Name}|{r.Year}|{r.Month}|{r.Published:yyyy-MM-dd}"));
        Assert.Equal("October 2026 - Updated 10/15/2026|2026|10", Assert.Single(Discovery.Read(Definition("opps-apc"), page, landing)) is var a ? $"{a.Name}|{a.Year}|{a.Month}" : "");

        const string quarter = """
            <main><h2>Related Links</h2><ul><li><a href=' https://www.cms.gov/apps/ama/license.asp?file=/files/zip/October-2026-OPPS-Addendum-B.zip'>Addendum B - Updated 10/15/2026</a></li>
            <li><a href="/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates">Quarterly Addenda Updates</a></li></ul></main>
            """;
        var withFile = Discovery.ReadReleasePage(codes, listed[0], quarter);
        Assert.Equal(("https://www.cms.gov/files/zip/October-2026-OPPS-Addendum-B.zip", true), (withFile.File?.AbsoluteUri, withFile.NeedsLicense));

        const string july = """
            <main><a href="https://www.cms.gov/apps/ama/license.asp?file=/files/zip/july-2026-opps-addendum-b.zip">July 2026 OPPS Addendum B - Updated July 21, 2026</a></main>
            """;
        var listedJuly = listed[0] with { Name = "July 2026 - updated July 21, 2026", Month = 7, Published = null };
        var julyFile = Discovery.ReadReleasePage(codes, listedJuly, july);
        Assert.Equal(("https://www.cms.gov/files/zip/july-2026-opps-addendum-b.zip", new DateOnly(2026, 7, 21)), (julyFile.File?.AbsoluteUri, julyFile.Published));
    }

    [Fact]
    [Trait("Req", "ING-11")]
    public void A_years_rule_addenda_impact_file_and_provider_files_are_found_on_their_pages()
    {
        const string rule = """
            <main><ul>
            <li><a href=' https://www.cms.gov/license/ama?file=/files/zip/2027-fr-opps-addenda-updated-11-10-2026.zip'>2027 FR OPPS Addenda - Updated 11/10/2026</a></li>
            <li><a href=' /files/zip/2027-fr-opps-facility-specific-impacts.zip'>2027 FR OPPS Facility Specific Impacts</a></li>
            <li><a href=' /files/document/2027-fr-opps-addenda-table-contents.pdf'>2027 FR OPPS Addenda Table of Contents</a></li>
            <li><a href=' https://www.cms.gov/license/ama?file=/files/zip/2027-fr-opps-cost-statistics-files.zip'>2027 FR OPPS Cost Statistics Files</a></li>
            </ul></main>
            """;
        var page = new Uri("https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices/cms-1850-fc");
        var addenda = Assert.Single(Discovery.Read(Definition("opps-rule"), page, rule));
        Assert.Equal((2027, true, new DateOnly(2026, 11, 10)), (addenda.Year, addenda.NeedsLicense, addenda.Published));
        Assert.Equal("https://www.cms.gov/files/zip/2027-fr-opps-addenda-updated-11-10-2026.zip", addenda.File?.AbsoluteUri);
        var impact = Assert.Single(Discovery.Read(Definition("opps-hospitals"), page, rule));
        Assert.Equal((2027, false, "https://www.cms.gov/files/zip/2027-fr-opps-facility-specific-impacts.zip"), (impact.Year, impact.NeedsLicense, impact.File?.AbsoluteUri));

        var costs = Assert.Single(Discovery.Read(Definition("opps-drug-costs"), page, rule));
        Assert.Equal((2027, true, "https://www.cms.gov/files/zip/2027-fr-opps-cost-statistics-files.zip"), (costs.Year, costs.NeedsLicense, costs.File?.AbsoluteUri));

        const string policy = """
            <main><ul><li><a href="/files/zip/2027-fr-opps-supplemental-wage-index-transitional-wage-index-file.zip" hreflang="en">2027 FR OPPS Supplemental Wage Index and Transitional Wage Index File</a></li>
            <li><a href="/files/zip/2027-fr-asc-cpx-supplemental-file.zip" hreflang="en">2027 FR ASC CPX Supplemental File</a></li></ul></main>
            """;
        var lists = Assert.Single(Discovery.Read(Definition("opps-wage-index"), new Uri(Definition("opps-wage-index").LandingPages[1]), policy));
        Assert.Equal((2027, false, "https://www.cms.gov/files/zip/2027-fr-opps-supplemental-wage-index-transitional-wage-index-file.zip"), (lists.Year, lists.NeedsLicense, lists.File?.AbsoluteUri));

        // November 2026's came mid-quarter; January 2026's holds no outpatient file, so October 2025's covers its dates.
        const string parquet = """
            <main><ul><li><a href="/files/zip/psf-parquet-november-2026.zip">PSF Parquet (November 2026)</a></li>
            <li><a href="/files/zip/psf-parquet-july-2026.zip">PSF Parquet (July 2026)</a></li>
            <li><a href="/files/zip/psf-parquet-january-2026.zip">PSF Parquet (January 2026)</a></li>
            <li><a href="/files/zip/psf-parquet-october-2025-updated-december-2025.zip">PSF Parquet (October 2025, updated December 2025)</a></li>
            <li><a href="/files/zip/psf-sas-april-2026.zip">PSF SAS (April 2026)</a></li></ul></main>
            """;
        var providers = Discovery.Read(Definition("opsf"), new Uri("https://www.cms.gov/medicare/payment/prospective-payment-systems/provider-specific-data-public-use-parquet-format"), parquet);
        Assert.Equal([(2026, 11), (2026, 7), (2025, 10)], providers.Select(p => (p.Year, p.Month)));
    }

    [Fact]
    [Trait("Req", "ING-11")]
    public void A_file_link_pattern_needs_a_release_page()
    {
        var yaml = Repository.Source("opps").Replace("releasePage: \"quarterly-addenda-updates/[a-z0-9-]+$\"\n", "", StringComparison.Ordinal);
        Assert.DoesNotContain("releasePage", yaml, StringComparison.Ordinal);
        Assert.Contains("needs releasePage", Assert.Throws<InvalidDataException>(() => SourceDefinition.Read(yaml)).Message, StringComparison.Ordinal);
    }

    /// <summary>Addendum B as the October 2026 text copy: tab-separated, with title and note lines above the column names.</summary>
    internal static byte[] Codes(params string[] rows) => Encoding.UTF8.GetBytes(string.Join("\r\n",
    [
        "\tAddendum B.-- OPPS Payment by HCPCS Code for CY 2026\t\t\t\t\t\t\t\t\t\t\t",
        "\tSynthetic copyright line.\t\t\t\t\t\t\t\t\t\t\t",
        "\tSynthetic note.\t\t\t\t\t\t\t\t\t\t\t",
        "HCPCS Code\tShort Descriptor\tSI\tAPC\tRelative Weight\tPayment Rate\tNational Unadjusted Copayment\t Minimum Unadjusted Copayment\tIRA Coinsurance Percentage\tAdjusted Beneficiary Copayment\tDrug and Device Pass-Through Expiration during Calendar Year\tNote\t* Indicates a Change",
        .. rows,
    ]) + "\r\n");

    private static readonly string[] RankColumns =
    [
        "HCPCS Code", "Short Descriptor", "SI", "APC Assignment", "APC Geometric Mean Cost of Single J1 Unit Claims", "Full Claim Population Service Frequency",
        "Single J1 Unit Claim Service Frequency", "Geometric Mean Cost of Single J1 Unit Claims", "Rank Used for Primary Assignment", "Deleted Code",
    ];

    /// <summary>A final rule's addenda, with one code and its APC at the rate given; enough to load.</summary>
    internal static byte[] RuleAddenda(string year, string rate, bool ranksAsCsv = false) => Files.Zip(
        // Before 2027 CMS had the ranks as a CSV too, beside the workbook, and only the CSV is read.
        ranksAsCsv || string.CompareOrdinal(year, "2027") < 0
            ? ($"{year} FR Addendum J - Rank for Primary Assignment.11.10.26.csv", Csv(string.Join(",", RankColumns), "C9600,Synthetic,J1,5193,1.00,1,1,1.00,1,"))
            : ("synthetic.txt", Csv("Synthetic")),
        ($"{year} FR Addendum J.xlsx", Files.NamedWorkbook(["Rank for Primary Assignment", "Add-On Codes List"], RankColumns, ["C9600", "Synthetic", "J1", "5193", "1.00", "1", "1", "1.00", "1", ""])),
        ($"{year} FR Addendum J - Complexity Adjustments.11.10.26.csv", Csv(
            "Primary HCPCS Code,Primary Short Descriptor,Primary SI,Primary APC Assignment,Secondary J1 or Add-on HCPCS Code,Secondary Short Descriptor,Secondary SI,Secondary APC Assignment,Complexity Adjusted HCPCS Assignment,Complexity Adjusted APC Assignment",
            "C9600,Synthetic,J1,5193,C9601,Synthetic,J1,5192,C960A,5194")),
        ($"{year} FR Addendum M.10.27.26.csv", Csv("HCPCS Code,Short Descriptor, CI, SI,Single Code APC Assignment ,Composite APC Assignment ", "G0451,Synthetic,,Q3,5822,8010")),
        ($"{year} FR Addendum R.11.02.2026.csv", Csv("Provider CCN,Provider Name,State", "990001,Synthetic Hospital,XX")),
        ($"{year} FR Addendum B.11.10.26.csv", Csv(
            "HCPCS Code,Short Descriptor,CI,SI,APC,Relative Weight,Payment Rate,National Unadjusted Copayment, Minimum Unadjusted Copayment,IRA Coinsurance Percentage,Adjusted Beneficiary Copayment,Drug and Device Pass-Through Expiration during Calendar Year,Note",
            $"G0463,Synthetic,,J2,5012,1,${rate},.,$20.00,,,,")),
        ($"{year} FR Addendum A.11.10.26.csv", Csv(
            "APC,Group Title,SI,Relative Weight,Payment Rate,National Unadjusted Copayment,Minimum Unadjusted Copayment,IRA Coinsurance percentage,Adjusted Beneficiary Copayment,Drug and Device Pass-Through Expiration during Calendar Year,Note",
            $"5012,Synthetic Visit,J2,1,${rate},.,$20.00,,,,")),
        ("padding", new byte[1_000_000]));

    // A five-digit CBSA, built at run time so no file holds a string shaped like a ZIP code.
    private static readonly string Area = $"1{new string('0', 4)}";

    /// <summary>The impact file as the 2026 final rule's, with the 2027 cost of living column when given.</summary>
    internal static byte[] Impact(string living, params string[] rows) => Csv(
    [
        $"Provider Number,Provider Name,CBSA Code,Total Discounted Units,Rural Sole Community and Essential Access Hospitals,{living}Post Reclassification Wage Index,All Rural,Urban/Rural Geographic Location,Region,Disproportionate Share Patient Percentage,Outpatient Cost-to-Charge Ratio,Estimated 2025 OPPS Payment,Estimated 2026 OPPS Payment,Estimated 2026 Outlier Payment,Number of Beds,Teaching Hospitals,Ownership,CMHC,Provider Lines",
        .. rows,
    ]);

    private static byte[] Csv(params string[] lines) => Encoding.UTF8.GetBytes(string.Join("\r\n", lines) + "\r\n");

    internal static async Task<byte[]> Parquet<T>(params T[] records)
    {
        using var stream = new MemoryStream();
        await ParquetSerializer.SerializeAsync(records, stream, cancellationToken: TestContext.Current.CancellationToken);
        return stream.ToArray();
    }

    private static SourceDefinition Definition(string dataset) => SourceDefinition.Read(Repository.Source(dataset));

    private static string Flat(SourceRecord record) => string.Join('|', record.Fields.Values.Select(v => v.Kind == ValueKind.Present
        ? v.Value is DateOnly day ? day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : Convert.ToString(v.Value, CultureInfo.InvariantCulture)
        : ""));

#pragma warning disable IDE1006, SA1300, CA1707 // The published column names.
    /// <summary>The columns of the outpatient Provider Specific File as the July 2026 release has them.</summary>
    internal class ProviderRecord
    {
        public string providerCcn { get; set; } = "";

        public DateTime effectiveDate { get; set; }

        public string? nationalProviderIdentifier { get; set; }

        public DateTime? fiscalYearBeginDate { get; set; }

        public DateTime? exportDate { get; set; }

        public DateTime? terminationDate { get; set; }

        public string? waiverIndicator { get; set; } = "N";

        public string? intermediaryNumber { get; set; }

        public string? providerType { get; set; }

        public string? specialLocalityIndicator { get; set; }

        public string? changeCodeWageIndexReclassification { get; set; }

        public string? msaActualGeographicLocation { get; set; }

        public string? msaWageIndexLocation { get; set; }

        public double? costOfLivingAdjustment { get; set; }

        public string? stateCode { get; set; }

        public string? topsIndicator { get; set; }

        public string? hospitalQualityIndicator { get; set; }

        public double? operatingCostToChargeRatio { get; set; }

        public string? cbsaActualGeographicLocation { get; set; }

        public string? cbsaWageIndexLocation { get; set; }

        public double? specialWageIndex { get; set; }

        public string? specialPaymentIndicator { get; set; }

        public string? esrdChildrenQualityIndicator { get; set; }

        public double? deviceCostToChargeRatio { get; set; }

        public string? countyCode { get; set; }

        public string? paymentCbsa { get; set; }

        public string? paymentModelAdjustment { get; set; }

        public double? medicarePerformanceAdjustment { get; set; }

        public string? supplementalWageIndexIndicator { get; set; }

        public double? supplementalWageIndex { get; set; }

        public DateTime? lastUpdated { get; set; }

        public string? carrierCode { get; set; }

        public string? localityCode { get; set; }
    }

    internal sealed class ExtendedRecord : ProviderRecord
    {
        public string? newField { get; set; }
    }
#pragma warning restore IDE1006, SA1300, CA1707
}
