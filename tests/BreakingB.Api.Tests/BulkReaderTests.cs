using System.Text;
using BreakingB.Bulk.Pricing;
using BreakingB.Bulk.Reading;
using BreakingB.Bulk.Results;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Npgsql;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// The CSV and 837P readers on SYNTHETIC files (EDI-05, EDI-11): what they read, what they skip with its position, and
/// what they refuse. Messages never quote a value from the file (BULK-05).
/// </summary>
public sealed class BulkReaderTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "EDI-01")]
    [Trait("Req", "EDI-12")]
    public async Task An_837P_line_carries_its_code_units_charge_date_place_and_the_billing_providers_ZIP()
    {
        var claim = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(Synthetic837.OneDrugClaim()))));
        var line = Assert.Single(claim.Lines);
        Assert.Equal("TESTCLAIM1", claim.ControlNumber);
        Assert.Equal(TestWorld.State, claim.ResidenceState);
        Assert.True(claim.Professional);
        Assert.Equal(TestWorld.Drug, line.Fields.Code);
        Assert.Equal("3", line.Fields.Units);
        Assert.Equal("45", line.Fields.Charge);
        Assert.Equal(new DateOnly(2026, 8, 1), line.Fields.DateOfService);

        // The line gives no place of service, so the claim's facility code applies (S2 Figure 3).
        Assert.Equal("11", line.Fields.PlaceOfService);
        Assert.Equal(Synthetic837.BillingZip, line.Fields.Zip);
        Assert.Null(line.Flag);
    }

    public static TheoryData<string, char, char, char, char, string> Delimiter_sets => new()
    {
        { "standard", '*', ':', '^', '~', string.Empty },
        { "CRLF after each segment", '*', ':', '^', '~', "\r\n" },
        { "LF after each segment", '*', ':', '^', '~', "\n" },
        { "pipe and greater-than", '|', '>', '^', '~', string.Empty },
        { "line feed as terminator", '*', '>', '!', '\n', string.Empty },
        { "unusual punctuation", '!', '\\', '{', '\'', "\r\n" },
    };

    [Theory]
    [MemberData(nameof(Delimiter_sets))]
    [Trait("Req", "EDI-06")]
    [Trait("Req", "EDI-11")]
    public async Task Delimiters_come_from_the_header_whatever_they_are(string name, char element, char component, char repetition, char terminator, string lineBreak)
    {
        var body = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Cane, modifiers: "NU:RR")];
        var claim = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body, new Delimiters(element, component, repetition, terminator, lineBreak)))));
        Assert.Equal(["NU", "RR"], Assert.Single(claim.Lines).Fields.Modifiers);
        Assert.False(string.IsNullOrEmpty(name));
    }

    [Fact]
    [Trait("Req", "EDI-11")]
    public async Task Segments_the_reader_does_not_model_are_skipped()
    {
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties().Take(2), "PER*IC*TEST CONTACT*TE*0000000000", .. Synthetic837.Parties().Skip(2),
            "DMG*D8*19000101*U", Synthetic837.Claim("TESTCLAIM1"), "HI*ABK:Z0000", "NTE*ADD*SYNTHETIC NOTE",
            .. Synthetic837.Line(1, TestWorld.Drug), "REF*6R*TEST0001",
        ];
        var line = Assert.Single(Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Lines);
        Assert.Equal(TestWorld.Drug, line.Fields.Code);
    }

    [Fact]
    [Trait("Req", "EDI-11")]
    [Trait("Req", "EDI-12")]
    public async Task Several_claims_and_repeated_subscriber_loops_attach_to_their_own_levels()
    {
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug), .. Synthetic837.Line(2, TestWorld.Cane, units: "1"),
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Cane, units: "1"),
            "HL*3*1*22*0", "SBR*P*18*******MB", "NM1*IL*1*TESTPATIENT*BETA****MI*TEST0000002", "N4*TESTTOWN*YY*" + Synthetic837.BillingZip,
            Synthetic837.Claim("TESTCLAIM3"), .. Synthetic837.Line(1, TestWorld.Cane, units: "1"),
        ];
        var claims = (await ReadAsync(Synthetic837.File(body))).Cast<ReadClaim>().ToList();
        Assert.Equal(["TESTCLAIM1", "TESTCLAIM2", "TESTCLAIM3"], claims.Select(c => c.ControlNumber));
        Assert.Equal([2, 1, 1], claims.Select(c => c.Lines.Count));
        Assert.Equal([TestWorld.State, TestWorld.State, "YY"], claims.Select(c => c.ResidenceState));
        Assert.Equal([1, 2, 3], claims.Select(c => c.Claim));
    }

    [Fact]
    [Trait("Req", "EDI-12")]
    public async Task A_line_place_of_service_overrides_the_claims_facility_code()
    {
        var body = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug, place: "22")];
        Assert.Equal("22", Assert.Single(Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Lines).Fields.PlaceOfService);
    }

    [Theory]
    [InlineData("11", "", true)]
    [InlineData("11", "11", true)]
    [InlineData("11", "22", false)]
    [InlineData("12", "11", false)]
    [InlineData("11", "12", false)]
    [Trait("Req", "EDI-12")]
    public async Task The_billing_providers_ZIP_applies_only_where_the_claims_and_lines_places_agree(string claimPlace, string linePlace, bool billingZip)
    {
        // Which place wins when they differ is in no source read (open items), so neither is guessed.
        var body = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1", claimPlace), .. Synthetic837.Line(1, TestWorld.Drug, place: linePlace)];
        var line = Assert.Single(Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Lines);
        Assert.Equal(billingZip ? Synthetic837.BillingZip : null, line.Fields.Zip);
    }

    [Fact]
    [Trait("Req", "EDI-11")]
    [Trait("Req", "EDI-12")]
    [Trait("Req", "BULK-05")]
    public async Task From_an_837_an_ambulance_line_waits_for_its_pickup_ZIP_and_a_drug_line_keeps_no_ZIP()
    {
        await using var database = NpgsqlDataSource.Create("Host=unused.invalid");
        using var snapshots = new Snapshots(database, TimeProvider.System);
        snapshots.Use(TestWorld.WithAmbulance);
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Ambulance, units: "1"), .. Synthetic837.Line(2, TestWorld.Drug),
        ];
        var claim = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body))));
        Assert.All(claim.Lines, l => Assert.Equal(Synthetic837.BillingZip, l.Fields.Zip));

        var lines = await JobLines.CheckAsync(new PricingService(snapshots), claim.Lines, claim.ResidenceState, levelOneServed: true, professional: true);

        // The pickup point is in no source read (S5): the line waits for it, and the billing provider's ZIP never stands in.
        Assert.Null(lines[0].Fields.Zip);
        Assert.StartsWith("Needs the ZIP code of the pickup point", lines[0].Flag?.Text, StringComparison.Ordinal);

        // A drug is not priced by location, so no ZIP code is kept for it (ADR 0009, ADR 0027).
        Assert.Null(lines[1].Fields.Zip);
        Assert.Null(lines[1].Flag);
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+SUM(1)", "'+SUM(1)")]
    [InlineData("-SUM(1)", "'-SUM(1)")]
    [InlineData("@SUM(1)", "'@SUM(1)")]
    [InlineData("\tTEST", "'\tTEST")]
    [InlineData("\rTEST", "\"'\rTEST\"")]
    [InlineData("-5.00", "-5.00")]
    [InlineData("TEST,VALUE", "\"TEST,VALUE\"")]
    [Trait("Req", "BULK-07")]
    public void A_CSV_cell_that_a_spreadsheet_would_run_is_escaped_and_a_plain_number_is_not(string value, string written) =>
        Assert.Equal(written, ResultFiles.Cell(value));

    [Fact]
    [Trait("Req", "EDI-12")]
    public async Task A_claim_with_another_address_or_a_home_service_takes_no_ZIP_from_the_file()
    {
        // An address after CLM may be where the service was performed; the sources read do not say how to tell (S7).
        var other = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), "NM1*ZZ*2*SYNTHETIC PLACE", "N3*3 SYNTHETIC WAY", "N4*TESTTOWN*XX*" + Synthetic837.BillingZip,
            .. Synthetic837.Line(1, TestWorld.Drug),
        ];
        Assert.Null(Assert.Single(Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(other)))).Lines).Fields.Zip);

        var home = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1", placeOfService: "12"), .. Synthetic837.Line(1, TestWorld.Drug)];
        Assert.Null(Assert.Single(Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(home)))).Lines).Fields.Zip);
    }

    [Fact]
    [Trait("Req", "EDI-05")]
    public void Synthetic_identifiers_cannot_belong_to_anyone()
    {
        // A provider number is valid only when the Luhn check over 80840 and its ten digits holds.
        var digits = ("80840" + Synthetic837.FakeNpi).Select(c => c - '0').Reverse().ToList();
        var sum = digits.Select((d, i) => i % 2 == 1 ? (d * 2 > 9 ? (d * 2) - 9 : d * 2) : d).Sum();
        Assert.Equal(10, Synthetic837.FakeNpi.Length);
        Assert.NotEqual(0, sum % 10);
        Assert.All(Synthetic837.Parties().Where(s => s.StartsWith("NM1*IL", StringComparison.Ordinal)), s => Assert.Contains("*MI*TEST", s, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "EDI-12")]
    public async Task A_billing_provider_without_an_address_never_takes_the_last_ones_ZIP()
    {
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug),
            "HL*3**20*1", $"NM1*85*2*SYNTHETIC SECOND CLINIC*****XX*{Synthetic837.FakeNpi}",
            "HL*4*3*22*0", "SBR*P*18*******MB", "NM1*IL*1*TESTPATIENT*BETA****MI*TEST0000002", $"N4*TESTTOWN*{TestWorld.State}*{Synthetic837.BillingZip}",
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug),
        ];
        var claims = (await ReadAsync(Synthetic837.File(body))).Cast<ReadClaim>().ToList();
        Assert.Equal(Synthetic837.BillingZip, Assert.Single(claims[0].Lines).Fields.Zip);
        Assert.Null(Assert.Single(claims[1].Lines).Fields.Zip);
    }

    [Fact]
    [Trait("Req", "EDI-12")]
    public async Task A_plus_four_of_9998_means_unknown_and_keeps_the_five_digits()
    {
        var body = (IEnumerable<string>)[.. Synthetic837.Parties(billingZip: Synthetic837.BillingZip + "9998"), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug)];
        Assert.Equal(Synthetic837.BillingZip, Assert.Single(Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Lines).Fields.Zip);
    }

    [Fact]
    [Trait("Req", "EDI-12")]
    public async Task A_date_range_and_anesthesia_minutes_are_flagged_for_review()
    {
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"),
            "LX*1", "SV1*HC:" + TestWorld.Drug + "*10*UN*3***1", "DTP*472*RD8*20260801-20260803",
            .. Synthetic837.Line(2, TestWorld.Drug, unitBasis: "MJ"),
        ];
        var lines = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Lines;
        Assert.Equal("missing_input", lines[0].Flag?.Reason);
        Assert.Null(lines[0].Fields.DateOfService);
        Assert.Equal("not_implemented_in_release", lines[1].Flag?.Reason);
        Assert.Null(lines[1].Fields.Units);
    }

    public static TheoryData<string, string[], string> Unusable_claims => new()
    {
        { "no lines", [], "no service lines" },
        { "malformed code", [.. Synthetic837.Line(1, "J07")], "malformed procedure code" },
        { "modifier gap", ["LX*1", "SV1*HC:" + TestWorld.Cane + "::RR*10*UN*1***1", "DTP*472*D8*20260801"], "missing modifier before a later one" },
        { "no date", ["LX*1", "SV1*HC:" + TestWorld.Drug + "*10*UN*3***1"], "no date of service" },
        { "bad date", [.. Synthetic837.Line(1, TestWorld.Drug, date: "20261399")], "malformed date" },
        { "zero units", [.. Synthetic837.Line(1, TestWorld.Drug, units: "0")], "malformed unit count" },
        { "negative charge", [.. Synthetic837.Line(1, TestWorld.Drug, charge: "-5")], "malformed charge" },
        { "not HCPCS", ["LX*1", "SV1*ZZ:" + TestWorld.Drug + "*10*UN*3***1", "DTP*472*D8*20260801"], "qualifier is not HC" },
        { "unknown unit basis", [.. Synthetic837.Line(1, TestWorld.Drug, unitBasis: "XX")], "counts its units" },
    };

    [Theory]
    [MemberData(nameof(Unusable_claims))]
    [Trait("Req", "BULK-02")]
    [Trait("Req", "EDI-07")]
    public async Task An_unusable_claim_is_skipped_with_its_position_and_the_next_one_read(string name, string[] lines, string reason)
    {
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. lines,
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug),
        ];
        var items = await ReadAsync(Synthetic837.File(body));
        var skipped = Assert.IsType<SkippedClaim>(items[0]);
        Assert.Contains(reason, skipped.Reason, StringComparison.Ordinal);
        Assert.StartsWith("claim 1, segment ", skipped.Position, StringComparison.Ordinal);
        Assert.IsType<ReadClaim>(items[1]);
        Assert.False(string.IsNullOrEmpty(name));
    }

    [Fact]
    [Trait("Req", "BULK-03")]
    public async Task A_claim_over_the_line_limit_is_skipped()
    {
        var body = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Enumerable.Range(1, 51).SelectMany(i => Synthetic837.Line(i, TestWorld.Drug))];
        Assert.Contains("more than 50", Assert.IsType<SkippedClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Reason, StringComparison.Ordinal);
    }

    public static TheoryData<string, string, string> Malformed_envelopes()
    {
        var good = Synthetic837.File(Synthetic837.OneDrugClaim());
        var data = new TheoryData<string, string, string>
        {
            { "empty after the header", Synthetic837.Header(new Delimiters()) + "~", "ends before" },
            { "short header", good[5..], "interchange header" },
            { "header widths", good.Replace("TESTSENDER     ", "TESTSENDER    ", StringComparison.Ordinal), "fixed sizes" },
            { "same delimiters", Synthetic837.File(Synthetic837.OneDrugClaim(), new Delimiters(Repetition: ':')), "not distinct" },
            { "wrong segment count", good.Replace("SE*", "SE*9", StringComparison.Ordinal), "count" },
            { "wrong set control number", good.Replace("*0001~GE", "*0002~GE", StringComparison.Ordinal), "does not match" },
            { "wrong group count", good.Replace("GE*1*1", "GE*2*1", StringComparison.Ordinal), "functional group trailer" },
            { "wrong interchange number", good.Replace("IEA*1*000000001", "IEA*1*000000002", StringComparison.Ordinal), "interchange trailer" },
            { "headers disagree", good.Replace("ST*837*0001*005010X222A1", "ST*837*0001*005010X999A1", StringComparison.Ordinal), "different implementations" },
            { "not an 837", good.Replace("ST*837", "ST*834", StringComparison.Ordinal), "not an 837" },
            { "institutional", Synthetic837.File(Synthetic837.OneDrugClaim(), version: "005010X223A2"), "release R3" },
            { "remittance", Synthetic837.File(Synthetic837.OneDrugClaim(), version: "005010X221A1"), "release R4" },
            { "after the trailer", good + "ST*837*0002~", "follows the interchange trailer" },
            { "no terminator at the end", good[..^1], "without a segment terminator" },
            { "segment outside a transaction", good.Replace("GS*", "NTE*ADD*X~GS*", StringComparison.Ordinal), "outside a transaction" },
        };
        var twoGroups = good.Replace("IEA*1*", "GS*HC*TESTSENDER*TESTRECEIVER*20261210*1200*2*X*005010X222A1~GE*0*2~IEA*2*", StringComparison.Ordinal);
        data.Add("two groups", twoGroups, "more than one functional group");
        return data;
    }

    [Theory]
    [MemberData(nameof(Malformed_envelopes))]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "EDI-11")]
    public async Task A_malformed_envelope_rejects_the_file_with_a_clear_message(string name, string file, string message)
    {
        var e = await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(file));
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(name));
    }

    [Fact]
    [Trait("Req", "EDI-07")]
    public async Task A_transaction_control_number_used_twice_rejects_the_file()
    {
        var one = Synthetic837.File(Synthetic837.OneDrugClaim());
        var set = one[one.IndexOf("ST*", StringComparison.Ordinal)..one.IndexOf("GE*", StringComparison.Ordinal)];
        var twice = one.Replace(set, set + set, StringComparison.Ordinal).Replace("GE*1*1", "GE*2*1", StringComparison.Ordinal);
        Assert.Contains("used twice", (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(twice))).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "EDI-10")]
    [Trait("Req", "BULK-03")]
    public async Task Limits_on_segment_length_segment_count_and_claims_reject_the_file()
    {
        var file = Synthetic837.File(Synthetic837.OneDrugClaim());
        Assert.Contains("longer than", (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(file, new UploadLimits { MostSegmentCharacters = 40 }))).Message, StringComparison.Ordinal);
        Assert.Contains("segments", (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(file, new UploadLimits { MostSegments = 10 }))).Message, StringComparison.Ordinal);

        var two = Synthetic837.File([.. Synthetic837.OneDrugClaim(), Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug)]);
        Assert.Contains("more than 1 claims", (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(two, new UploadLimits { MostClaims = 1 }))).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "EDI-10")]
    public async Task Fuzzed_files_are_read_or_refused_never_crash_the_reader()
    {
        // A seeded fuzz: each run is the same, and a failure names the seed and mutation that caused it.
        var good = Synthetic837.File([.. Synthetic837.OneDrugClaim(), Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Cane, modifiers: "NU")], new Delimiters(LineBreak: "\n"));
        var random = new Random(837);
        var alphabet = "*:^~\n\r>|!0123456789ABCHLNSTVX- ";
        for (var run = 0; run < 3000; run++)
        {
            var text = new StringBuilder(good);
            for (var edits = random.Next(1, 6); edits > 0; edits--)
            {
                var at = random.Next(text.Length);
                switch (random.Next(3))
                {
                    case 0:
                        text.Remove(at, Math.Min(random.Next(1, 20), text.Length - at));
                        break;
                    case 1:
                        text.Insert(at, alphabet[random.Next(alphabet.Length)]);
                        break;
                    default:
                        text[at] = alphabet[random.Next(alphabet.Length)];
                        break;
                }
            }

            try
            {
                await ReadAsync(text.ToString(), new UploadLimits { MostSegmentCharacters = 200, MostSegments = 500 });
            }
            catch (UploadRejectedException)
            {
            }
            catch (Exception e)
            {
                Assert.Fail($"Run {run} threw {e.GetType().Name}: {e.Message}");
            }
        }
    }

    [Fact]
    [Trait("Req", "BULK-01")]
    public async Task A_CSV_batch_groups_rows_by_claim_and_reads_worksheet_column_names()
    {
        var csv = $"""
            Claim ID,HCPCS Code,Mod 1,Modifier 2,Qty,Date of Service,ZIP Code,Billed Amount
            A1,{TestWorld.Cane},nu,RR,1,2026-05-01,{TestWorld.Zip},"$1,200.50"
            A1,{TestWorld.Drug},,,3,05/02/2026,{TestWorld.Zip}-0000,
            B2,{TestWorld.Drug},,,2,20260503,,
            """;
        var items = await ReadCsvAsync(csv);
        var first = Assert.IsType<ReadClaim>(items[0]);
        Assert.Equal("A1", first.ControlNumber);
        Assert.Equal("rows 2 to 3", first.Position);
        Assert.Equal(["NU", "RR"], first.Lines[0].Fields.Modifiers);
        Assert.Equal("1200.50", first.Lines[0].Fields.Charge);
        Assert.Equal(TestWorld.Zip + "0000", first.Lines[1].Fields.Zip);
        Assert.Equal(new DateOnly(2026, 5, 2), first.Lines[1].Fields.DateOfService);
        Assert.False(first.Professional);
        Assert.Equal("row 4", Assert.IsType<ReadClaim>(items[1]).Position);
    }

    [Fact]
    [Trait("Req", "BULK-02")]
    public async Task A_CSV_claim_with_a_bad_value_or_split_rows_is_skipped_and_the_rest_read()
    {
        var csv = $"""
            claim,code,units,date
            A1,{TestWorld.Drug},TESTVALUE,2026-05-01
            B2,{TestWorld.Drug},1,2026-05-01
            C3,{TestWorld.Drug},1,2026-05-01
            B2,{TestWorld.Drug},1,2026-05-01
            """;
        var items = await ReadCsvAsync(csv);
        Assert.StartsWith("Row 2 has malformed units. Enter more than 0 units", Assert.IsType<SkippedClaim>(items[0]).Reason, StringComparison.Ordinal);
        Assert.IsType<ReadClaim>(items[1]);
        Assert.IsType<ReadClaim>(items[2]);
        Assert.Contains("not together", Assert.IsType<SkippedClaim>(items[3]).Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(items.OfType<SkippedClaim>(), s => s.Reason.Contains("TESTVALUE", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("12.345", "", "", "charge")]
    [InlineData("", "0", "", "units")]
    [InlineData("", "1.0001", "", "units")]
    [InlineData("", "", "1234", "ZIP code")]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "DSN-09")]
    public async Task A_CSV_value_pricing_would_refuse_skips_its_claim_at_intake(string charge, string units, string zip, string field)
    {
        var csv = $"claim,code,units,date,zip,charge\nA1,{TestWorld.Drug},{units},2026-05-01,{zip},{charge}\nB2,{TestWorld.Drug},1,2026-05-01,,\n";
        var items = await ReadCsvAsync(csv);
        Assert.Contains(field, Assert.IsType<SkippedClaim>(items[0]).Reason, StringComparison.Ordinal);
        Assert.IsType<ReadClaim>(items[1]);
    }

    [Fact]
    [Trait("Req", "BULK-03")]
    [Trait("Req", "SEC-04")]
    public async Task A_CSV_row_longer_than_the_limit_refuses_the_file_however_many_fields_it_has()
    {
        var most = UploadLimits.Standard.MostSegmentCharacters;
        var wide = string.Join(',', Enumerable.Repeat("1", most));
        var error = await Assert.ThrowsAsync<UploadRejectedException>(() => ReadCsvAsync($"code,date\n{TestWorld.Drug},2026-05-01\n{wide}\n"));
        Assert.Equal($"Row 3 is longer than {most:N0} characters.", error.Message);

        // A line break inside quotes is part of the row, so a quoted value cannot hide a long row.
        var quoted = "\"" + string.Join('\n', Enumerable.Repeat("x", most)) + "\"";
        await Assert.ThrowsAsync<UploadRejectedException>(() => ReadCsvAsync($"code,date\n{quoted},2026-05-01\n"));

        // A row at the limit is read.
        var fits = TestWorld.Drug + ",2026-05-01," + new string('x', most - 17);
        Assert.IsType<ReadClaim>(Assert.Single(await ReadCsvAsync($"code,date,note\n{fits}\n")));
    }

    [Theory]
    [InlineData("units,date\n1,2026-05-01\n", "Name one column code")]
    [InlineData("code,hcpcs,date\nA,B,C\n", "same input")]
    [InlineData("code,mod1,mod2,mod3,mod4,modifier\nA,,,,,\n", "four columns")]
    [InlineData("", "empty")]
    [Trait("Req", "EDI-07")]
    public async Task A_CSV_file_without_a_usable_header_is_refused(string csv, string message) =>
        Assert.Contains(message, (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadCsvAsync(csv))).Message, StringComparison.Ordinal);

    private static async Task<List<ReadItem>> ReadAsync(string file, UploadLimits? limits = null)
    {
        var items = new List<ReadItem>();
        await foreach (var item in ProfessionalClaims.ReadAsync(new StringReader(file), limits ?? UploadLimits.Standard, Cancel))
        {
            items.Add(item);
        }

        return items;
    }

    private static async Task<List<ReadItem>> ReadCsvAsync(string csv)
    {
        var items = new List<ReadItem>();
        await foreach (var item in CsvClaims.ReadAsync(new StringReader(csv), UploadLimits.Standard, Cancel))
        {
            items.Add(item);
        }

        return items;
    }
}
