using System.Text;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

public sealed class MappedFileTests
{
    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "ING-04")]
    public void Every_record_and_field_keeps_its_place_in_the_source()
    {
        var file = Open("part-b-drugs", Files.Zip(Files.DrugMember, Files.Drugs("J0001,d,1 MG,10.500,20.000,,,,,,,,\n\nJ0002,d,1 MG,0.250,20.000\n")));
        Assert.Equal([5, 7], file.Read().Select(r => r.Row));
        Assert.Equal(Files.DrugMember, file.Member);
        Assert.Contains(new FieldPosition("payment_limit", "Payment Limit", 4, null, false), file.Positions);
        Assert.Contains(new FieldPosition("year_quarter", "Year/Quarter", 76, 5, false), Open("zip-locality", Files.Zips(Files.ZipRow())).Positions);
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("", ValueKind.Missing)]
    [InlineData("N/A", ValueKind.NotApplicable)]
    [InlineData("0.000", ValueKind.Missing)]
    [InlineData("0.001", ValueKind.Present)]
    public void Drug_limit_keeps_blank_zero_and_not_applicable_apart(string limit, ValueKind expected)
    {
        var record = Assert.Single(Open("part-b-drugs", Files.Zip(Files.DrugMember, Files.Drugs($"J0001,d,,{limit},0.000\n"))).Read());
        Assert.Equal(expected, record.Fields["payment_limit"].Kind);
        Assert.Equal(FieldValue.Of(0.000m), record.Fields["coinsurance_percent"]);
        Assert.Equal(FieldValue.Missing, record.Fields["dosage"]);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void Ambulance_amounts_are_present_zero_or_not_applicable()
    {
        var record = Open("ambulance", Files.Zip(Files.AmbulanceMember, Files.Ambulance(Files.AmbulanceRow("A0428", "$0.00")))).Read().Single();
        Assert.Equal(FieldValue.Of(0.00m), record.Fields["urban"]);
        Assert.Equal(FieldValue.NotApplicable, record.Fields["super_rural"]);
        Assert.Equal(FieldValue.Of(1234.50m), Open("ambulance", Files.Zip(Files.AmbulanceMember, Files.Ambulance())).Read().First().Fields["urban"]);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void Blank_where_the_layout_defines_none_is_refused() =>
        Assert.Contains("row 2: urban is blank", Refused("ambulance", Files.Zip(Files.AmbulanceMember, Files.Ambulance(Files.AmbulanceRow("A0428", "")))), StringComparison.Ordinal);

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("$12,34")]
    [InlineData("$1,2345.00")]
    [InlineData("$,123")]
    [InlineData("$1.234,00")]
    [InlineData("-$5.00")]
    public void Odd_amount_is_refused(string amount) =>
        Assert.Contains("urban is not a number", Refused("ambulance", Files.Zip(Files.AmbulanceMember, Files.Ambulance(Files.AmbulanceRow("A0428", amount)))), StringComparison.Ordinal);

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData(" ", "urban")]
    [InlineData("R", "rural")]
    [InlineData("B", "super_rural")]
    public void Zip_area_is_read_as_the_layout_defines_it(string indicator, string expected) =>
        Assert.Equal(FieldValue.Of(expected), Open("zip-locality", Files.Zips(Files.ZipRow(indicator))).Read().Single().Fields["area"]);

    [Fact]
    [Trait("Req", "ING-12")]
    public void Reordered_and_renamed_columns_are_read_by_name()
    {
        var columns = Files.AmbulanceHeader.Split(',').Reverse().Select(c => c == "HCPCS" ? " hcpcs " : c.Replace("17*", "17", StringComparison.Ordinal));
        var file = Open("ambulance", Files.Zip(Files.AmbulanceMember, $"{string.Join(',', columns)}\nn/a,n/a,$20.00,$30.00,$10.00,1.000,1.00,A0428,01,CONTR\n"));
        var record = file.Read().Single();
        Assert.Equal(FieldValue.Of("A0428"), record.Fields["code"]);
        Assert.Equal(FieldValue.Of(30.00m), record.Fields["urban"]);
        Assert.Equal(["rural_miles_1_to_17"], file.Positions.Where(p => p.ByAlias).Select(p => p.Field));
    }

    [Fact]
    [Trait("Req", "ING-14")]
    public void Unknown_and_missing_columns_give_a_layout_diff()
    {
        var content = Files.Ambulance(Files.AmbulanceRow("A0428") + ",new").Replace("GPCI", "Index", StringComparison.Ordinal).Replace("17*", "17*,Extra", StringComparison.Ordinal);
        var diff = Assert.Throws<LayoutException>(() => Open("ambulance", Files.Zip(Files.AmbulanceMember, content))).Diff;
        Assert.Equal(["GPCI"], diff.Missing);
        Assert.Equal(["Index", "Extra"], diff.Unexpected);
        Assert.Equal(["new"], diff.Samples["Extra"]);

        // The type the mapping expects for a missing column, and what a new column's samples look like.
        Assert.Equal("number", diff.Types["GPCI"]);
        Assert.Equal("number", diff.Types["Index"]);
        Assert.Equal("text", diff.Types["Extra"]);
    }

    [Theory]
    [Trait("Req", "ING-14")]
    [InlineData("date", "20260101", "2026-07-01", "1/2/2026")]
    [InlineData("money", "$1,240.00", "15.5")]
    [InlineData("number", "1.000", "-2", ".5")]
    [InlineData("text", "A0428", "12")]
    public void New_columns_are_typed_by_their_samples(string type, params string[] samples) =>
        Assert.Equal(type, LayoutDiff.LooksLike(samples));

    [Fact]
    [Trait("Req", "CPT-09")]
    public void Layout_diff_shows_no_values_of_a_file_that_may_hold_licensed_ones()
    {
        var header = Files.DrugHeader.Replace("Notes,,", "Notes,Extra,", StringComparison.Ordinal);
        var diff = Assert.Throws<LayoutException>(() => Open("part-b-drugs", Files.Zip(Files.DrugMember, Files.Drugs("J0001,d,,1.000,20.000,,,,,,,x,\n", header)))).Diff;
        Assert.Equal(["Extra"], diff.Unexpected);
        Assert.Empty(diff.Samples);
    }

    [Fact]
    [Trait("Req", "ING-14")]
    public void Removed_unused_column_is_a_change_too() =>
        Assert.Equal(["Blood limit"], Assert.Throws<LayoutException>(() => Open("part-b-drugs", Files.Zip(
            Files.DrugMember, Files.Drugs("J0001,d,,1.000,20.000\n", Files.DrugHeader.Replace("Blood limit,", "", StringComparison.Ordinal))))).Diff.Missing);

    [Fact]
    [Trait("Req", "ING-12")]
    public void Fixed_width_file_must_agree_with_its_published_layout()
    {
        var zip = Files.Zip(
            (Files.ZipMember, Encoding.UTF8.GetBytes(Files.ZipRow())),
            ("ZIP5lyout.txt", Encoding.UTF8.GetBytes(Files.ZipLayout.Replace("13    14", "14    15", StringComparison.Ordinal))));
        Assert.Equal(["Pricing Locality 13 14 2"], Assert.Throws<LayoutException>(() => Open("zip-locality", zip)).Diff.Missing);
    }

    [Fact]
    [Trait("Req", "CPT-09")]
    public void Licensed_rows_are_dropped_and_counted_and_never_archived()
    {
        var zip = Files.Zip(
            Files.DrugMember,
            Files.Drugs($"{Files.LevelOneShape},secret,,1.000,20.000,,,,,,secret,,\nJ0001,about {Files.LevelOneShape},,2.000,20.000\n", dates: $"secret {Files.LevelOneShape}. Effective October 1, 2026 through December 31, 2026")
                .Replace("Payment Allowance", $"secret {Files.LevelOneShape}", StringComparison.Ordinal));
        var file = Open("part-b-drugs", zip);
        var record = Assert.Single(file.Read());
        Assert.Equal(1, file.LevelOneRowsDropped);

        using var copy = new MemoryStream();
        MappedFile.WriteFiltered([file], copy);
        var text = Encoding.UTF8.GetString(copy.ToArray());
        Assert.DoesNotContain(Files.LevelOneShape, text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);

        // The copy reads the same, with the same record numbers.
        var reread = Open("part-b-drugs", Files.Zip((Files.DrugMember, copy.ToArray())));
        Assert.Equal(record.Row, Assert.Single(reread.Read()).Row);
        Assert.Equal(file.ServiceDates(new(2026)), reread.ServiceDates(new(2026)));
    }

    [Fact]
    [Trait("Req", "ING-22")]
    public void Service_dates_come_from_the_file()
    {
        Assert.Equal(
            new DateSpan(new DateOnly(2026, 11, 15), new DateOnly(2027, 1, 1)),
            Open("part-b-drugs", Files.Zip(Files.DrugMember, Files.Drugs("J0001,d,,1.000,20.000\n", dates: "Effective November 15, 2026 through December 31, 2026"))).ServiceDates(new(2026)));
        Assert.Equal(
            new DateSpan(new DateOnly(2027, 1, 1), new DateOnly(2027, 4, 1)),
            Open("zip-locality", Files.Zips(Files.ZipRow(), Files.ZipRow())).ServiceDates(new(2026)));
        Assert.Equal(
            new DateSpan(new DateOnly(2027, 1, 1), new DateOnly(2028, 1, 1)),
            Open("ambulance", Files.Zip(Files.AmbulanceMember, Files.Ambulance())).ServiceDates(new(2027)));
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void Dates_that_disagree_or_are_not_stated_are_refused()
    {
        Assert.Throws<ContentException>(() => Open("part-b-drugs", Files.Zip(Files.DrugMember, Files.Drugs("J0001,d,,1.000,20.000\n", dates: "Soon"))).ServiceDates(new(2026)));
        Assert.Throws<ContentException>(() => Open("zip-locality", Files.Zips(Files.ZipRow(), Files.ZipRow(quarter: "20264"))).ServiceDates(new(2026)));
        Assert.Throws<ContentException>(() => Open("zip-locality", Files.Zips(Files.ZipRow())).ServiceDates(new(2026, Stated: 2026)));
    }

    [Fact]
    public void Text_in_the_older_encoding_is_read()
    {
        var content = Encoding.Latin1.GetBytes(Files.Drugs("J0001,café,1 µg,1.000,20.000\n"));
        Assert.Equal(FieldValue.Of("1 µg"), Open("part-b-drugs", Files.Zip((Files.DrugMember, content))).Read().Single().Fields["dosage"]);
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("not-a-code,d,,1.000,20.000")]
    [InlineData("J0001,d,,abc,20.000")]
    [InlineData("J0001,d,,-1.000,20.000")]
    [InlineData("J0001,d,,1.000,20.000,,,,,,,,,surplus")]
    [InlineData("J0001,d,,1.000,20.000,,,,,,,unnamed")]
    [InlineData("J0001,\"d,,1.000,20.000")]
    public void Malformed_row_is_refused_without_repeating_it(string row)
    {
        var message = Refused("part-b-drugs", Files.Zip(Files.DrugMember, Files.Drugs(row + "\n")));
        Assert.DoesNotContain("abc", message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-06")]
    public void Damaged_or_wrong_archive_is_refused()
    {
        var zip = Files.Zip(Files.AmbulanceMember, Files.Ambulance());
        Refused("ambulance", zip[..(zip.Length / 2)]);
        Refused("ambulance", Files.Zip("another.csv", Files.Ambulance()));
        Refused("ambulance", Files.Zip(("a_AFS2027_PUF_ext.csv", [1]), ("b_AFS2027_PUF_ext.csv", [2])));

        // Flipped bytes in the middle of the data.
        var corrupt = (byte[])zip.Clone();
        corrupt.AsSpan(zip.Length / 3, 8).Fill(0xFF);
        Assert.True(Record.Exception(() => Open("ambulance", corrupt).Read().ToList()) is ContentException or LayoutException);
    }

    [Fact]
    [Trait("Req", "SEC-05")]
    public void Archive_that_expands_too_far_is_refused()
    {
        Assert.Contains("too many", Refused("ambulance", Files.Zip([.. Enumerable.Range(0, 201).Select(i => ($"{i}", Array.Empty<byte>()))])), StringComparison.Ordinal);
        using var archive = new SourceArchive(new MemoryStream(Files.Zip("a", new string('x', 1001))), maximumMemberBytes: 1000);
        using var member = new StreamReader(archive.Open("a"));
        Assert.Contains("too large", Assert.Throws<ContentException>(member.ReadToEnd).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SEC-05")]
    [Trait("Req", "ING-06")]
    public void A_zip_file_inside_is_read_only_when_needed_and_within_the_limits()
    {
        // Not opened while the file asked for is at the top, so a damaged one beside it does no harm.
        var damaged = Files.Zip(("a.csv", "x"u8.ToArray()), ("other.zip", [1, 2, 3]));
        using (var archive = new SourceArchive(new MemoryStream(damaged)))
        {
            Assert.Equal("a.csv", archive.Find(@"a\.csv"));
            Assert.Contains("damaged", Assert.Throws<ContentException>(() => archive.Find(@"b\.csv")).Message, StringComparison.Ordinal);
        }

        // The members inside count toward the limit on members.
        var crowded = Files.Zip(("inner.zip", Files.Zip([.. Enumerable.Range(0, 200).Select(i => ($"{i}", Array.Empty<byte>()))])));
        using (var archive = new SourceArchive(new MemoryStream(crowded)))
        {
            Assert.Contains("too many", Assert.Throws<ContentException>(() => archive.Find(@"b\.csv")).Message, StringComparison.Ordinal);
        }

        // All of them together are held to one size.
        var inner = Files.Zip("b.csv", new string('x', 600));
        var two = Files.Zip(("one.zip", inner), ("two.zip", inner));
        using (var archive = new SourceArchive(new MemoryStream(two), maximumInnerBytes: inner.Length + 1))
        {
            Assert.Contains("too large", Assert.Throws<ContentException>(() => archive.Find(@"b\.csv")).Message, StringComparison.Ordinal);
        }

        using var fits = new SourceArchive(new MemoryStream(two), maximumInnerBytes: 2 * inner.Length);
        Assert.Equal("one.zip!b.csv", fits.Find(@"b\.csv"));
    }

    private static MappedFile Open(string dataset, byte[] zip)
    {
        var definition = SourceDefinition.Parse(Repository.Source(dataset));
        return new MappedFile(
            new SourceArchive(new MemoryStream(zip)), definition.Files[0], keepLevelOne: false, definition.Terms.LevelOne != LevelOneContent.Absent);
    }

    private static string Refused(string dataset, byte[] zip) =>
        Assert.Throws<ContentException>(() => Open(dataset, zip).Read().ToList()).Message;
}
