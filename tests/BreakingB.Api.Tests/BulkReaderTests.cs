using System.Globalization;
using System.Text;
using BreakingB.Bulk.Jobs;
using BreakingB.Bulk.Pricing;
using BreakingB.Bulk.Reading;
using BreakingB.Bulk.Results;
using BreakingB.Engine;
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
    public async Task An_837P_line_carries_its_code_units_charge_date_and_place_and_its_claim_where_it_can_be_priced()
    {
        var claim = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(Synthetic837.OneDrugClaim()))));
        var line = Assert.Single(claim.Lines);
        Assert.Equal("TESTCLAIM1", claim.ControlNumber);
        Assert.DoesNotContain("TESTCLAIM1", claim.ToString(), StringComparison.Ordinal);
        Assert.Equal(new ClaimPlaces(TestWorld.State, Synthetic837.BillingZip, Synthetic837.BillingZip, ServiceAtBilling: true, PickupZip: null), claim.Places);
        Assert.Equal(TestWorld.Drug, line.Fields.Code);
        Assert.Equal("3", line.Fields.Units);
        Assert.Equal("45", line.Fields.Charge);
        Assert.Equal(new DateOnly(2026, 8, 1), line.Fields.DateOfService);

        // The line gives no place of service, so the claim's applies (S12 item 24B, S13).
        Assert.Equal("11", line.Fields.PlaceOfService);

        // Which ZIP code prices the line waits until its payment system is known (JobLines.Locate).
        Assert.Null(line.Fields.Zip);
        Assert.Null(line.Places);
        Assert.Null(line.Flag);
    }

    [Fact]
    [Trait("Req", "EDI-14")]
    [Trait("Req", "BULK-05")]
    public async Task An_837P_claim_names_its_patient_and_billing_provider_in_memory_only_and_the_linker_numbers_them()
    {
        var (one, two) = (Synthetic837.Beneficiaries[0], Synthetic837.Beneficiaries[1]);
        var body = (IEnumerable<string>)
        [
            // The fixture's own member ID is not in the Medicare format, so it identifies no one.
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug),
            .. Synthetic837.Member(3, one, "19400101"), Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug),
            Synthetic837.Claim("TESTCLAIM3"), .. Synthetic837.Line(1, TestWorld.Drug),
            .. Synthetic837.Member(4, two, "19400101"), Synthetic837.Claim("TESTCLAIM4"), .. Synthetic837.Line(1, TestWorld.Drug),
            // The same identifier with another birth date.
            .. Synthetic837.Member(5, one, "19410101"), Synthetic837.Claim("TESTCLAIM5"), .. Synthetic837.Line(1, TestWorld.Drug),
        ];
        var claims = (await ReadAsync(Synthetic837.File(body))).Cast<ReadClaim>().ToList();
        Assert.Equal(new ClaimParties(null, null, Synthetic837.FakeNpi), claims[0].Parties);
        Assert.Equal(new ClaimParties(one, "19400101", Synthetic837.FakeNpi), claims[1].Parties);

        // Nothing of them shows when the object is written out.
        Assert.Equal(nameof(ClaimParties), claims[1].Parties!.ToString());
        Assert.DoesNotContain(one, claims[1].ToString(), StringComparison.Ordinal);

        var linker = new Bulk.Jobs.ClaimLinker();
        Assert.Equal<(int?, int?)>(
            [(null, 1), (1, 1), (1, 1), (2, 1), (1, 1)],
            [.. claims.Select(c => linker.Number(c.Parties))]);
        Assert.Equal([1], linker.Uncertain);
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
        Assert.Equal([TestWorld.State, TestWorld.State, "YY"], claims.Select(c => c.Places!.PatientState));
        Assert.Equal([1, 2, 3], claims.Select(c => c.Claim));
    }

    [Fact]
    [Trait("Req", "EDI-12")]
    public async Task A_line_place_of_service_overrides_the_claims_facility_code()
    {
        var body = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug, place: "22")];
        Assert.Equal("22", Assert.Single(Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Lines).Fields.PlaceOfService);
    }

    // Claims Processing Manual, chapter 12, 20.4.2 (revision 12823, effective 2024-10-08): the place of service decides
    // the facility or non-facility rate, except that outpatient therapy takes the non-facility rate anywhere.
    [Theory]
    [Trait("Req", "ADJ-01")]
    [Trait("Req", "EDI-12")]
    [InlineData("11", "", "20260801", "nonFacility")]
    [InlineData("22", "", "20260801", "facility")]
    [InlineData("02", "", "20260801", "facility")]
    [InlineData("10", "", "20260801", "nonFacility")]
    [InlineData("22", "GP", "20260801", "nonFacility")]
    [InlineData("21", "GP", "20260801", null)]
    [InlineData("51", "GO", "20260801", null)]
    [InlineData("61", "GN", "20260801", null)]
    [InlineData("31", "GP", "20260801", "nonFacility")]
    [InlineData("22", "GN", "20260801", "nonFacility")]
    [InlineData("21", "", "20260801", "facility")]
    [InlineData("18", "", "20260801", null)]
    [InlineData("22", "", "20241007", null)]
    public async Task The_place_of_service_sets_the_physician_fee_schedule_rate(string place, string modifiers, string date, string? setting)
    {
        var body = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Visit, modifiers: modifiers, date: date, place: place)];
        Assert.Equal(setting, Assert.Single(Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Lines).Fields.Setting);
    }

    // S1 Table 14: a claim for Medicare Part B says MB, and S where Medicare pays second.
    [Theory]
    [Trait("Req", "EDI-04")]
    [InlineData("P", "MB", true, null)]
    [InlineData("P", "MA", true, null)]
    [InlineData("P", "", true, null)]
    [InlineData("S", "MB", true, true)]
    [InlineData("P", "CI", false, null)]
    [InlineData("P", "16", false, null)]
    public async Task A_claim_for_another_insurer_is_skipped_and_one_Medicare_pays_second_says_so(string turn, string payer, bool read, bool? second)
    {
        // Another insurer's own segment, inside the claim, is not the claim's.
        var body = Synthetic837.OneDrugClaim().Select(s => s.StartsWith("SBR*", StringComparison.Ordinal) ? $"SBR*{turn}*18*******{payer}" : s).ToList();
        body.Insert(body.FindIndex(s => s.StartsWith("LX*", StringComparison.Ordinal)), "SBR*P*18*******CI");
        var item = Assert.Single(await ReadAsync(Synthetic837.File(body)));
        if (read)
        {
            Assert.Equal(second, Assert.Single(Assert.IsType<ReadClaim>(item).Lines).Fields.MedicareSecondary);
            return;
        }

        var skipped = Assert.IsType<SkippedClaim>(item);
        Assert.Contains("not Original Medicare", skipped.Reason, StringComparison.Ordinal);
        Assert.True(skipped.OtherInsurer);
    }

    [Fact]
    [Trait("Req", "EDI-06")]
    public async Task A_file_cut_into_lines_of_a_fixed_width_reads_as_it_was()
    {
        var file = Synthetic837.File(Synthetic837.OneDrugClaim());
        var wrapped = string.Join("\n", file.Chunk(64).Select(c => new string(c)));
        var (whole, cut) = (Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(file))), Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(wrapped))));
        Assert.Equal((whole.Lines[0].Fields.Code, whole.Lines[0].Fields.Zip, whole.Lines[0].Fields.Charge, whole.Position), (cut.Lines[0].Fields.Code, cut.Lines[0].Fields.Zip, cut.Lines[0].Fields.Charge, cut.Position));
    }

    [Fact]
    [Trait("Req", "EDI-12")]
    public void Each_payment_system_is_located_where_Medicare_prices_it_and_a_home_service_without_its_address_only_in_the_patients_state()
    {
        var places = new ClaimPlaces(TestWorld.State, TestWorld.Zip, Synthetic837.FacilityZip, ServiceAtBilling: false, Synthetic837.PickupZip);
        var atBilling = places with { ServiceZip = Synthetic837.BillingZip, ServiceAtBilling = true };
        var office = new LineFields { Code = TestWorld.Drug, PlaceOfService = "11" };
        var home = office with { PlaceOfService = "12" };
        (string?, string?) Where(LineFields fields, LineInputs? needs, ClaimPlaces at) => JobLines.Locate(fields, needs, at) is var l ? (l.Zip, l.State) : default;

        Assert.Equal((TestWorld.Zip, TestWorld.State), Where(office, Needs("dmepos"), places));
        Assert.Equal((Synthetic837.PickupZip, null), Where(office, Needs("ambulance"), places));
        Assert.Equal((null, null), Where(office, Needs("drugs", zip: false), places));

        // "service location" stands for a payment system priced where the service was performed (synthetic name).
        Assert.Equal((Synthetic837.FacilityZip, null), Where(office, Needs("service location"), places));
        Assert.Equal((Synthetic837.BillingZip, null), Where(office, Needs("service location"), atBilling));

        // In the patient's home: the service facility address the claim gives, which for 5010 is the home (S8); without
        // one, never the billing provider's office, only the patient's state, which the engine accepts only where every
        // ZIP code in it has the same amount.
        Assert.Equal((Synthetic837.FacilityZip, null), Where(home, Needs("service location"), places));
        Assert.Equal((null, TestWorld.State), Where(home, Needs("service location"), atBilling));

        // Equipment is priced where the patient lives, whatever the place of service.
        Assert.Equal((TestWorld.Zip, TestWorld.State), Where(home, Needs("dmepos"), places));

        // A line whose payment system is not known yet keeps only the patient's state.
        Assert.Equal((null, TestWorld.State), Where(office, null, places));
    }

    [Fact]
    [Trait("Req", "EDI-11")]
    [Trait("Req", "EDI-12")]
    [Trait("Req", "BULK-05")]
    public async Task From_an_837_ambulance_lines_take_the_pickup_point_equipment_the_patients_ZIP_and_drugs_none()
    {
        await using var database = NpgsqlDataSource.Create("Host=unused.invalid");
        using var snapshots = new Snapshots(database, TimeProvider.System);
        snapshots.Use(TestWorld.ForLocations);
        var lines = (IEnumerable<string>)
        [
            .. Synthetic837.Line(1, TestWorld.Ambulance, units: "1", date: "20260501"), .. Synthetic837.Line(2, TestWorld.Drug),
            .. Synthetic837.Line(3, TestWorld.Cane, units: "1", modifiers: "NU", date: "20260501"),
        ];
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Address("PW", Synthetic837.PickupZip), .. lines,
            Synthetic837.Claim("TESTCLAIM2"), .. lines,
        ];
        var claims = (await ReadAsync(Synthetic837.File(body))).Cast<ReadClaim>().ToList();
        var pricing = new PricingService(snapshots);
        var picked = await JobLines.CheckAsync(pricing, claims[0].Lines, claims[0].Places, levelOneServed: true);
        Assert.Equal((Synthetic837.PickupZip, null), (picked[0].Fields.Zip, picked[0].Flag));
        Assert.Equal((null, null), (picked[1].Fields.Zip, picked[1].Flag));
        Assert.Equal((TestWorld.Zip, TestWorld.State, null), (picked[2].Fields.Zip, picked[2].Fields.State, picked[2].Flag));

        // Without a pickup point the line waits for it: the billing provider's ZIP code never stands in.
        var unpicked = await JobLines.CheckAsync(pricing, claims[1].Lines, claims[1].Places, levelOneServed: true);
        Assert.Null(unpicked[0].Fields.Zip);
        Assert.StartsWith("Needs the ZIP code of the pickup point", unpicked[0].Flag?.Text, StringComparison.Ordinal);
    }

    // Rates end on June 30, 2026, with the code set or before it. A job with earlier rates asks for what they need, in the
    // same words as on a date with rates; another asks nothing, since no answer gives an estimate. Nor does one from before
    // every rate.
    [Theory]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "ENG-12")]
    [InlineData("2026-07-01")]
    [InlineData("2028-01-01")]
    public async Task A_line_past_the_loaded_rates_is_asked_for_what_earlier_rates_need(string codesUntil)
    {
        await using var database = NpgsqlDataSource.Create("Host=unused.invalid");
        using var snapshots = new Snapshots(database, TimeProvider.System);
        var world = TestWorld.ForLocations;
        var half = TestWorld.Span("2026-01-01", "2026-07-01");
        snapshots.Use(world with
        {
            Ambulance = world.Ambulance with { Releases = [world.Ambulance.Releases[0] with { Serves = [half] }] },
            Codes = world.Codes with { Releases = [world.Codes.Releases[0] with { Serves = [TestWorld.Span("2026-01-01", codesUntil)] }] },
            Equipment = world.Equipment with { Releases = [world.Equipment.Releases[0] with { Serves = [half] }] },
        });
        async Task<string?[]> FlagsAsync(string date, bool earlier)
        {
            var file = Synthetic837.File(
            [
                .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"),
                .. Synthetic837.Line(1, TestWorld.Ambulance, units: "1", date: date),
                .. Synthetic837.Line(2, TestWorld.Cane, units: "1", date: date),
                .. Synthetic837.Line(3, TestWorld.Bed, units: "1", modifiers: "RR", date: date),
                .. Synthetic837.Line(4, TestWorld.Bed, units: "1", modifiers: "NU:RR", date: date),
                .. Synthetic837.Line(5, TestWorld.Cane, units: "30", modifiers: "NU", date: date, unitBasis: "MJ"),
                .. Synthetic837.Line(6, TestWorld.Cane, units: "1", modifiers: "NU", date: date),
            ]);
            var claim = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(file)));
            return [.. (await JobLines.CheckAsync(new PricingService(snapshots), claim.Lines, claim.Places, levelOneServed: true, earlier: earlier)).Select(l => l.Flag?.Text)];
        }

        var onDate = await FlagsAsync("20260501", earlier: false);
        Assert.Equal([true, true, true, true, true, false], onDate.Select(f => f is not null));
        Assert.StartsWith("Needs the ZIP code of the pickup point", onDate[0], StringComparison.Ordinal);
        Assert.Contains("cannot be used together", onDate[3], StringComparison.Ordinal);
        Assert.Equal(onDate, await FlagsAsync("20260815", earlier: true));
        Assert.All((await FlagsAsync("20250615", earlier: true)).Concat(await FlagsAsync("20250615", earlier: false)), Assert.Null);

        // Where the code set covers the date, a count in minutes is known to be wrong whatever the rates.
        Assert.Equal(codesUntil == "2026-07-01" ? 0 : 1, (await FlagsAsync("20260815", earlier: false)).Count(f => f is not null && !f.Contains("cannot be used together", StringComparison.Ordinal)));
    }

    // A hospital's CCN prices its line, so it is asked for only where the line will get an estimate.
    [Fact]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "ENG-12")]
    public async Task A_hospitals_CCN_is_not_asked_for_a_line_without_rates()
    {
        await using var database = NpgsqlDataSource.Create("Host=unused.invalid");
        using var snapshots = new Snapshots(database, TimeProvider.System);
        var world = TestWorld.Snapshot;
        snapshots.Use(world with { Codes = world.Codes with { Releases = [world.Codes.Releases[0] with { Serves = [TestWorld.Span("2026-01-01", "2026-07-01")] }] } });
        async Task<string?> AskedAsync(DateOnly date, bool earlier)
        {
            var line = new ReadLine(1, new LineFields { Code = TestWorld.Visit, Modifiers = [], Units = "1", DateOfService = date, Setting = OppsSystem.Setting }, null);
            return Assert.Single(await JobLines.CheckAsync(new PricingService(snapshots), [line], null, levelOneServed: true, earlier: earlier)).Flag?.Input;
        }

        Assert.Equal("ccn", await AskedAsync(new(2026, 5, 1), earlier: false));
        Assert.Equal("ccn", await AskedAsync(new(2026, 8, 15), earlier: true));
        Assert.Null(await AskedAsync(new(2026, 8, 15), earlier: false));
        Assert.Null(await AskedAsync(new(2025, 6, 15), earlier: true));
    }

    // A line whose modifiers Medicare's price list has only beside another, or not at all, waits for review with what it has.
    // The stimulator is listed only with KF beside NU, RR or UE, the cane only with NU (synthetic amounts).
    [Fact]
    [Trait("Req", "EDI-07")]
    public async Task A_line_whose_modifiers_the_price_list_lacks_waits_for_review()
    {
        await using var database = NpgsqlDataSource.Create("Host=unused.invalid");
        using var snapshots = new Snapshots(database, TimeProvider.System);
        snapshots.Use(TestWorld.ForModifierSets);
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"),
            .. Synthetic837.Line(1, TestWorld.Paired, units: "1", modifiers: "NU", date: "20260501"),
            .. Synthetic837.Line(2, TestWorld.Grip, units: "1", modifiers: "NU:KE", date: "20260501"),
            .. Synthetic837.Line(3, TestWorld.Grip, units: "1", modifiers: "NU:KF", date: "20260501"),
        ];
        var claim = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body))));
        var lines = await JobLines.CheckAsync(new PricingService(snapshots), claim.Lines, claim.Places, levelOneServed: true);

        // The same after the last code set, in a job priced with earlier rates.
        var codes = TestWorld.ForModifierSets.Codes;
        snapshots.Use(TestWorld.ForModifierSets with { Codes = codes with { Releases = [codes.Releases[0] with { Serves = [TestWorld.Span("2026-01-01", "2026-07-01")] }] } });
        var late = await JobLines.CheckAsync(new PricingService(snapshots), [.. claim.Lines.Select(l => l with { Fields = l.Fields with { DateOfService = new DateOnly(2026, 8, 15) } })], claim.Places, levelOneServed: true, earlier: true);
        Assert.Equal(lines.Select(l => l.Flag?.Text), late.Select(l => l.Flag?.Text));
        Assert.Equal(ReasonCodes.MissingInput, lines[0].Flag?.Reason);
        Assert.Contains("KF", lines[0].Flag!.Text, StringComparison.Ordinal);
        Assert.Null(lines[1].Flag);
        Assert.Equal(ReasonCodes.OtherModifiersPublished, lines[2].Flag?.Reason);
    }

    private static LineInputs Needs(string system, bool zip = true) =>
        new(system, [system], zip ? [new InputBody("zip", "Where it is priced.", [])] : [], [], null, []) { Edits = [] };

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
    [Trait("Req", "BULK-11")]
    public void A_line_with_several_estimates_reports_the_non_facility_not_qualifying_one_in_named_columns()
    {
        // Only the setting and status matter to the choice; the rest of each estimate is left empty.
        static EstimateBody Estimate(string? setting, string? status) =>
            new() { PaymentSystem = "physicianFeeSchedule", Setting = setting, QpStatus = status, Amounts = new Dictionary<string, AmountBody>(), Facts = null!, Attention = [], References = [], Checks = [] };
        var shown = Estimate("nonFacility", "notQp");
        Assert.Same(shown, JobLines.Shown([Estimate("facility", "qp"), Estimate("facility", "notQp"), Estimate("nonFacility", "qp"), shown]));
        var only = Estimate("facility", "qp");
        Assert.Same(only, JobLines.Shown([only]));
        Assert.Null(JobLines.Shown([]));

        var system = ResultFiles.Columns.ToList().IndexOf("Payment system");
        Assert.Equal(["Setting", "Qualifying Alternative Payment Model participant"], ResultFiles.Columns.Skip(system + 1).Take(2));
    }

    [Theory]
    [Trait("Req", "BULK-11")]
    [Trait("Req", "ADJ-06")]
    [InlineData("no_cost_sharing", "The patient pays nothing.")]
    [InlineData("no_cost_sharing_unassigned", "The patient pays nothing.")]
    [InlineData("another", "")]
    public void A_line_says_when_no_deductible_or_coinsurance_applies(string reason, string expected)
    {
        var facts = new FactsBody
        {
            DateOfService = new DateOnly(2026, 8, 1),
            DateBasis = null!,
            GeographicBasis = "local",
            Defaults = [new("first", "Something else."), new(reason, "The patient pays nothing.")],
            ChargeReview = new() { Status = "notCompared", Reason = new("none", "No charge.") },
        };
        var estimate = new EstimateBody { PaymentSystem = "synthetic", Amounts = new Dictionary<string, AmountBody>(), Facts = facts, Attention = [], References = [], Checks = [] };
        var priced = new LineBodyResult { Id = "1", Input = null!, DateBasis = null!, AvailablePricingDates = [], Attention = [], Estimates = [estimate] };
        var row = ResultFiles.LineRow(new JobLineResult { Claim = 1, Line = 1, Input = new LineFields(), Status = "priced", Requested = priced }).TrimEnd().Split(',');
        Assert.Equal(ResultFiles.Columns.Count, row.Length);
        Assert.Equal(expected, row[ResultFiles.Columns.ToList().IndexOf("Cost sharing")]);
    }

    [Fact]
    [Trait("Req", "EDI-12")]
    public async Task Service_facility_and_pickup_addresses_are_read_for_the_claim_and_each_line_and_a_lines_own_take_precedence()
    {
        // NM1 77 is the service facility and PW the pickup point: before the first line the claim's (2310C, 2310E),
        // within a line the line's (2420C, 2420G) (S11). Any other address, such as the drop-off point (45), is skipped.
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"),
            .. Synthetic837.Address("77", Synthetic837.FacilityZip), .. Synthetic837.Address("PW", Synthetic837.PickupZip), .. Synthetic837.Address("45", Synthetic837.LinePickupZip),
            .. Synthetic837.Line(1, TestWorld.Drug),
            .. Synthetic837.Line(2, TestWorld.Drug), .. Synthetic837.Address("77", Synthetic837.LineFacilityZip), .. Synthetic837.Address("PW", Synthetic837.LinePickupZip),
        ];
        var claim = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body))));
        var places = new ClaimPlaces(TestWorld.State, TestWorld.Zip, Synthetic837.FacilityZip, ServiceAtBilling: false, Synthetic837.PickupZip);
        Assert.Equal(places, claim.Places);
        Assert.Null(claim.Lines[0].Places);
        Assert.Equal(new LinePlaces(Synthetic837.LineFacilityZip, Synthetic837.LinePickupZip), claim.Lines[1].Places);
        Assert.Equal(places, places.For(claim.Lines[0].Places));
        Assert.Equal(places with { ServiceZip = Synthetic837.LineFacilityZip, PickupZip = Synthetic837.LinePickupZip }, places.For(claim.Lines[1].Places));

        // A line's own service facility also stands in for the billing provider's address.
        var atBilling = places with { ServiceZip = Synthetic837.BillingZip, ServiceAtBilling = true };
        Assert.False(atBilling.For(new LinePlaces(Synthetic837.LineFacilityZip, null)).ServiceAtBilling);
        Assert.True(atBilling.For(new LinePlaces(null, Synthetic837.LinePickupZip)).ServiceAtBilling);
    }

    [Fact]
    [Trait("Req", "EDI-01")]
    public async Task A_rendering_providers_taxonomy_is_read_for_the_claim_and_each_line_and_a_lines_own_takes_precedence()
    {
        // PRV01 PE and PRV02 PXC after the rendering provider (NM1 82): before the first line the claim's (2310B), within
        // a line the line's (2420A) (S11; S13 item 24J). Another qualifier, or a code over 50 characters, is not read.
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Rendering(TestWorld.NurseTaxonomy),
            .. Synthetic837.Line(1, TestWorld.Drug),
            .. Synthetic837.Line(2, TestWorld.Drug), .. Synthetic837.Rendering(TestWorld.PhysicianTaxonomy),
            .. Synthetic837.Line(3, TestWorld.Drug), .. Synthetic837.Rendering(TestWorld.PsychologistTaxonomy, qualifier: "BI"),
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Rendering(new string('Z', 51)), .. Synthetic837.Line(1, TestWorld.Drug),
            Synthetic837.Claim("TESTCLAIM3"), .. Synthetic837.Line(1, TestWorld.Drug),
        ];
        var claims = (await ReadAsync(Synthetic837.File(body))).Cast<ReadClaim>().ToList();
        Assert.Equal(
            [TestWorld.NurseTaxonomy, TestWorld.PhysicianTaxonomy, TestWorld.NurseTaxonomy, null, null],
            claims.SelectMany(c => c.Lines).Select(l => l.Taxonomy));

        // An 837I names no rendering provider: its PRV segments are never read.
        var institutional = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1"), .. Synthetic837.Rendering(TestWorld.NurseTaxonomy), .. Synthetic837.OutpatientLine(1, TestWorld.Visit)];
        Assert.Null(Assert.Single(Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(institutional, version: Synthetic837.Institutional)))).Lines).Taxonomy);
    }

    [Fact]
    [Trait("Req", "EDI-01")]
    [Trait("Req", "ADJ-01")]
    public void A_taxonomy_gives_a_provider_type_only_when_every_crosswalk_row_agrees()
    {
        // Specialty 50 is a nurse practitioner, 11 and 01 physicians (the second written "1", as releases before 2024 do),
        // 68 a clinical psychologist and 62 a psychologist billing independently, which no estimate prices by (Claims
        // Processing Manual chapter 26, sections 10.8.2 and 10.8.3).
        var day = new DateOnly(2026, 8, 1);
        Assert.Equal(ProviderType.NursePractitioner, TaxonomyService.TypeOf(TestWorld.ForZipAreas, TestWorld.NurseTaxonomy, day));
        Assert.Equal(ProviderType.NursePractitioner, TaxonomyService.TypeOf(TestWorld.ForZipAreas, $" {TestWorld.NurseTaxonomy.ToLowerInvariant()} ", day));
        Assert.Equal(ProviderType.Physician, TaxonomyService.TypeOf(TestWorld.ForZipAreas, TestWorld.PhysicianTaxonomy, day));
        Assert.Null(TaxonomyService.TypeOf(TestWorld.ForZipAreas, TestWorld.PsychologistTaxonomy, day));
        Assert.Null(TaxonomyService.TypeOf(TestWorld.ForZipAreas, "SYN-NONE-1", day));
        Assert.Null(TaxonomyService.TypeOf(TestWorld.ForZipAreas, TestWorld.NurseTaxonomy, new DateOnly(2024, 12, 31)));

        // Without the NUCC notice confirmed, the crosswalk is not read (ADR 0047).
        Assert.Null(TaxonomyService.TypeOf(TestWorld.ForZipAreas with { TaxonomyContent = false }, TestWorld.NurseTaxonomy, day));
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
    public async Task Without_a_service_facility_address_the_billing_providers_is_where_the_service_was_performed_and_a_missing_one_is_never_the_last_ones()
    {
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug),
            "HL*3**20*1", $"NM1*85*2*SYNTHETIC SECOND CLINIC*****XX*{Synthetic837.FakeNpi}",
            "HL*4*3*22*0", "SBR*P*18*******MB", "NM1*IL*1*TESTPATIENT*BETA****MI*TEST0000002", $"N4*TESTTOWN*{TestWorld.State}*{Synthetic837.BillingZip}",
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug),
        ];
        var claims = (await ReadAsync(Synthetic837.File(body))).Cast<ReadClaim>().ToList();
        Assert.Equal((Synthetic837.BillingZip, true), (claims[0].Places!.ServiceZip, claims[0].Places!.ServiceAtBilling));
        Assert.Equal((null, true), (claims[1].Places!.ServiceZip, claims[1].Places!.ServiceAtBilling));
    }

    [Fact]
    [Trait("Req", "EDI-12")]
    public async Task A_plus_four_of_9998_means_unknown_and_any_other_is_kept()
    {
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(billingZip: Synthetic837.BillingZip + "9998", patientZip: TestWorld.Zip + "1234"), Synthetic837.Claim("TESTCLAIM1"),
            .. Synthetic837.Address("77", Synthetic837.FacilityZip + "4321"), .. Synthetic837.Line(1, TestWorld.Drug),
        ];
        var places = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Places!;
        Assert.Equal((TestWorld.Zip + "1234", Synthetic837.FacilityZip + "4321"), (places.PatientZip, places.ServiceZip));

        body = [.. Synthetic837.Parties(billingZip: Synthetic837.BillingZip + "9998"), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug)];
        Assert.Equal(Synthetic837.BillingZip, Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Places!.ServiceZip);
    }

    [Fact]
    [Trait("Req", "EDI-01")]
    [Trait("Req", "EDI-12")]
    public async Task A_date_range_is_priced_on_its_first_date_and_a_line_keeps_whether_it_counts_minutes()
    {
        // RD8 gives two dates, CCYYMMDD-CCYYMMDD (S11); Medicare takes a range's first date as the line's (S8 section 70.1).
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"),
            "LX*1", "SV1*HC:" + TestWorld.Drug + "*10*UN*3***1", "DTP*472*RD8*20260801-20260803",
            .. Synthetic837.Line(2, TestWorld.Drug, unitBasis: "MJ"),
        ];
        var lines = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Lines;
        Assert.Null(lines[0].Flag);
        Assert.Equal((new DateOnly(2026, 8, 1), "3"), (lines[0].Fields.DateOfService, lines[0].Fields.Units));
        // The days it covers, which Medicare's unit limits are for (NCCI Policy Manual, chapter I, section V).
        Assert.Equal((3, 1), (lines[0].Fields.Days, lines[1].Fields.Days));
        Assert.Equal((false, true), (lines[0].Fields.CountsMinutes, lines[1].Fields.CountsMinutes));
        Assert.Null(lines[1].Flag);
        Assert.Equal("3", lines[1].Fields.Units);
    }

    // Claims Processing Manual, chapter 15, 30.1.2: "For mileage HCPCS billed on the ASC X12 837 professional transaction
    // ... contractors shall automatically default to “0.1” units when the total mileage units are missing." Other lines
    // without units stay without them.
    [Fact]
    [Trait("Req", "EDI-12")]
    [Trait("Rule", "ambulance.mileage")]
    public async Task Ambulance_mileage_without_units_is_read_as_a_tenth_of_a_mile()
    {
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1", "41"),
            .. Synthetic837.Line(1, TestWorld.Ambulance, units: string.Empty, modifiers: "RH"),
            .. Synthetic837.Line(2, "A0425", units: string.Empty, modifiers: "RH"),
            .. Synthetic837.Line(3, "A0435", units: "12.5", modifiers: "RH"),
        ];
        var lines = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Lines;
        Assert.Equal([null, "0.1", "12.5"], lines.Select(l => l.Fields.Units));
    }

    // For Medicare the subscriber is always the patient (S1 Table 6), so a claim under a patient level (HL03 23) is another
    // insurer's, for a dependent: its payer is the one its subscriber's level names. One that names Medicare needs a
    // correction. The next subscriber's claims are its own again.
    [Theory]
    [InlineData("CI", true, "not Original Medicare")]
    [InlineData("", true, "Medicare has no dependents")]
    [InlineData("MB", false, "always the same person")]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "EDI-12")]
    public async Task A_claim_for_a_dependent_is_never_priced(string payer, bool otherInsurer, string reason)
    {
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties().Select(s => s.StartsWith("SBR*", StringComparison.Ordinal) ? $"SBR*P*18*******{payer}" : s),
            Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Drug),
            "HL*3*2*23*0", "PAT*01", "NM1*QC*1*TESTPATIENT*GAMMA", "N3*4 SYNTHETIC WAY", $"N4*TESTTOWN*{TestWorld.RuralState}*{TestWorld.RuralStateZip}",
            Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug),
            "HL*4*1*22*0", "SBR*P*18*******MB", "NM1*IL*1*TESTPATIENT*BETA****MI*TEST0000002", Synthetic837.Claim("TESTCLAIM3"), .. Synthetic837.Line(1, TestWorld.Drug),
        ];
        var items = await ReadAsync(Synthetic837.File(body));
        var skipped = Assert.IsType<SkippedClaim>(items[1]);
        Assert.Equal(otherInsurer, skipped.OtherInsurer);
        Assert.Contains(reason, skipped.Reason, StringComparison.Ordinal);
        Assert.IsType<ReadClaim>(items[2]);
    }

    [Fact]
    [Trait("Req", "EDI-12")]
    public async Task A_code_and_modifiers_in_lower_case_are_read_in_upper_case()
    {
        var body = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Cane.ToLowerInvariant(), modifiers: "nu")];
        var line = Assert.Single(Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body)))).Lines);
        Assert.Equal((TestWorld.Cane, "NU"), (line.Fields.Code, Assert.Single(line.Fields.Modifiers)));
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
        { "reversed date range", ["LX*1", "SV1*HC:" + TestWorld.Drug + "*10*UN*3***1", "DTP*472*RD8*20260803-20260801"], "malformed date" },
        { "range of one date", ["LX*1", "SV1*HC:" + TestWorld.Drug + "*10*UN*3***1", "DTP*472*RD8*20260801"], "malformed date" },
        { "facility without a ZIP code", [.. Synthetic837.Address("77", string.Empty), .. Synthetic837.Line(1, TestWorld.Drug)], "service facility address has no usable ZIP code" },
        { "pickup point without a ZIP code", [.. Synthetic837.Line(1, TestWorld.Ambulance), .. Synthetic837.Address("PW", "0000")], "pickup address has no usable ZIP code" },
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
    [Trait("Req", "EDI-02")]
    [Trait("Req", "EDI-06")]
    [Trait("Req", "EDI-12")]
    public async Task An_837I_outpatient_line_carries_its_code_modifiers_units_charge_date_and_setting_and_its_billing_provider()
    {
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1"), .. Synthetic837.Address("77", Synthetic837.FacilityZip),
            .. Synthetic837.OutpatientLine(1, TestWorld.Visit, units: "2", charge: "150.5", modifiers: "KX"),
        ];
        var claim = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body, version: Synthetic837.Institutional))));
        Assert.True(claim.Institutional);
        Assert.Equal(new ClaimParties(null, null, Synthetic837.FakeNpi), claim.Parties);

        // The claim's service facility (2310E, S9 Table 18) is where the service was performed.
        Assert.Equal(new ClaimPlaces(TestWorld.State, Synthetic837.BillingZip, Synthetic837.FacilityZip, ServiceAtBilling: false, PickupZip: null), claim.Places);
        var line = Assert.Single(claim.Lines);
        Assert.Equal(
            new LineFields { Code = TestWorld.Visit, Modifiers = Array.Empty<string>(), Units = "2", Charge = "150.5", DateOfService = new DateOnly(2026, 8, 1), Setting = "outpatientHospital" },
            line.Fields with { Modifiers = Array.Empty<string>() });
        Assert.Equal(["KX"], line.Fields.Modifiers);
        Assert.Null(line.Flag);

        // A line that counts days or gives a HIPPS rate code is read and flagged, never priced as something else.
        var flagged = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1"),
            .. Synthetic837.OutpatientLine(1, TestWorld.Visit, unitBasis: "DA"), .. Synthetic837.OutpatientLine(2, "AAA00", qualifier: "HP"),
        ];
        var lines = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(flagged, version: Synthetic837.Institutional)))).Lines;
        Assert.All(lines, l => Assert.Equal("not_implemented_in_release", l.Flag?.Reason));
        Assert.Null(lines[0].Fields.Units);
    }

    // Chapter 4, 250.2: on a critical access hospital's bill, 85x, revenue codes 096x, 097x and 098x are the clinicians'
    // services, and every other one the hospital's own, paid at cost.
    [Theory]
    [Trait("Req", "EDI-02")]
    [InlineData("0510", true)]
    [InlineData("0959", true)]
    [InlineData("0960", null)]
    [InlineData("0975", null)]
    [InlineData("0989", null)]
    [InlineData("0990", true)]
    public async Task A_critical_access_hospitals_line_is_the_clinicians_or_its_own_by_the_revenue_code(string revenue, bool? atCost)
    {
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1", "85"),
            .. Synthetic837.OutpatientLine(1, TestWorld.Visit, revenue: revenue), "LX*2", "SV2*0250**40*UN*1",
        ];
        var claim = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body, version: Synthetic837.Institutional))));
        var line = Assert.Single(claim.Lines);
        Assert.Equal(("criticalAccessHospital", atCost, null), (line.Fields.Setting, line.Fields.PaidAtCost, line.Flag));
        Assert.True(claim.Institutional);
    }

    // S17 sections 10.7.1 and 61.1: a revenue code without a HCPCS code is an uncoded line, whose cost the OPPS packages;
    // it is left out and the others keep their place in the file. A claim of uncoded lines alone has nothing to price.
    [Fact]
    [Trait("Req", "EDI-02")]
    public async Task An_837I_uncoded_revenue_line_is_left_out_and_the_claim_is_read()
    {
        var body = (IEnumerable<string>)
        [
            .. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1"),
            "LX*1", "SV2*0250**40*UN*1", .. Synthetic837.OutpatientLine(2, TestWorld.Visit),
        ];
        var claim = Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body, version: Synthetic837.Institutional))));
        Assert.Equal((2, TestWorld.Visit), Assert.Single(claim.Lines) is var line ? (line.Number, line.Fields.Code) : default);

        var uncoded = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1"), "LX*1", "SV2*0250**40*UN*1"];
        Assert.Contains("no service line with a HCPCS code", Assert.IsType<SkippedClaim>(Assert.Single(await ReadAsync(Synthetic837.File(uncoded, version: Synthetic837.Institutional)))).Reason, StringComparison.Ordinal);
    }

    public static TheoryData<string, string[], string> Unusable_institutional_claims() => new()
    {
        { "inpatient", [Synthetic837.InstitutionalClaim("TESTCLAIM1", "11"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit)], "type of bill is not 13x" },
        { "skilled nursing", [Synthetic837.InstitutionalClaim("TESTCLAIM1", "22"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit)], "type of bill is not 13x" },
        { "no type of bill", [Synthetic837.InstitutionalClaim("TESTCLAIM1", string.Empty), .. Synthetic837.OutpatientLine(1, TestWorld.Visit)], "malformed or missing type of bill" },
        { "date range", [Synthetic837.InstitutionalClaim("TESTCLAIM1"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit, date: "20260801-20260802", dates: "RD8")], "one date of service for each line" },
        { "revenue code", [Synthetic837.InstitutionalClaim("TESTCLAIM1"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit, revenue: "51")], "malformed or missing revenue code" },
        { "qualifier", [Synthetic837.InstitutionalClaim("TESTCLAIM1"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit, qualifier: "ZZ")], "neither a HCPCS code" },
        { "units with two decimals", [Synthetic837.InstitutionalClaim("TESTCLAIM1"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit, units: "1.25")], "malformed unit count" },
        { "professional service", [Synthetic837.InstitutionalClaim("TESTCLAIM1"), .. Synthetic837.Line(1, TestWorld.Visit)], "professional service (SV1)" },
        { "no service", [Synthetic837.InstitutionalClaim("TESTCLAIM1"), "LX*1", "DTP*472*D8*20260801"], "no institutional service (SV2)" },
    };

    // A claim an 837I file cannot price is skipped with its position and reason (EDI-07), and the next one read.
    [Theory]
    [MemberData(nameof(Unusable_institutional_claims))]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "EDI-07")]
    public async Task An_837I_claim_that_is_not_an_outpatient_bill_or_cannot_be_used_is_skipped(string name, string[] lines, string reason)
    {
        var body = (IEnumerable<string>)[.. Synthetic837.Parties(), .. lines, Synthetic837.InstitutionalClaim("TESTCLAIM2"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit)];
        var items = await ReadAsync(Synthetic837.File(body, version: Synthetic837.Institutional));
        Assert.Contains(reason, Assert.IsType<SkippedClaim>(items[0]).Reason, StringComparison.Ordinal);
        Assert.IsType<ReadClaim>(items[1]);
        Assert.False(string.IsNullOrEmpty(name));

        // An 837P claim with an institutional service is skipped too.
        var professional = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit)];
        Assert.Contains("institutional service (SV2)", Assert.IsType<SkippedClaim>(Assert.Single(await ReadAsync(Synthetic837.File(professional)))).Reason, StringComparison.Ordinal);
    }

    // CLM05-3, the claim frequency code: only original claims are priced, so a replacement (7) is never counted twice
    // and a void (8) or no-payment bill (0) never counted (S8 section 60.1.3, and the consistency edits for
    // institutional claims under section 80.3.2). An 837P claim must be 1 (S2 Table 18); an institutional bill may also
    // be 2, 3 or 4, one bill of a series (S8 section 50.2.3, and those edits). A skipped claim says why, and the next
    // claim is read.
    public static TheoryData<bool, string, string?> Claim_frequencies => new()
    {
        { false, "1", null },
        { false, "7", "replaces an earlier claim (claim frequency code 7)" },
        { false, "8", "cancels an earlier claim (claim frequency code 8)" },
        { false, "2", "Only original claims (code 1) are priced" },
        { false, "0", "Only original claims (code 1) are priced" },
        { false, string.Empty, "frequency code is missing" },
        { true, "1", null },
        { true, "2", null },
        { true, "3", null },
        { true, "4", null },
        { true, "7", "To price it, send it as an original claim (code 1)" },
        { true, "8", "so there is nothing to price" },
        { true, "0", "no-payment bill (claim frequency code 0)" },
        { true, "5", "one bill of a series (2, 3 or 4)" },
        { true, string.Empty, "frequency code is missing" },
    };

    [Theory]
    [MemberData(nameof(Claim_frequencies))]
    [Trait("Req", "EDI-01")]
    [Trait("Req", "EDI-02")]
    [Trait("Req", "EDI-07")]
    public async Task Only_original_claims_are_priced_and_any_other_says_why(bool institutional, string frequency, string? reason)
    {
        var body = (IEnumerable<string>)(institutional
            ?
            [
                .. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1", frequency: frequency), .. Synthetic837.OutpatientLine(1, TestWorld.Visit),
                Synthetic837.InstitutionalClaim("TESTCLAIM2"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit),
            ]
            :
            [
                .. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM1", frequency: frequency), .. Synthetic837.Line(1, TestWorld.Drug),
                Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug),
            ]);
        var items = await ReadAsync(Synthetic837.File(body, version: institutional ? Synthetic837.Institutional : Synthetic837.Implementation));

        if (reason is null)
        {
            Assert.IsType<ReadClaim>(items[0]);
        }
        else
        {
            var skipped = Assert.IsType<SkippedClaim>(items[0]);
            Assert.Contains(reason, skipped.Reason, StringComparison.Ordinal);
            Assert.StartsWith("claim 1, segment ", skipped.Position, StringComparison.Ordinal);
            Assert.Equal("TESTCLAIM1", skipped.ControlNumber);
            Assert.DoesNotContain("TESTCLAIM1", skipped.ToString(), StringComparison.Ordinal);
        }

        Assert.IsType<ReadClaim>(items[1]);
    }

    // A bill other than 13x keeps its own reason, whatever its frequency.
    [Fact]
    [Trait("Req", "EDI-02")]
    public async Task An_837I_inpatient_replacement_is_skipped_as_inpatient()
    {
        var body = (IEnumerable<string>)[.. Synthetic837.Parties(), Synthetic837.InstitutionalClaim("TESTCLAIM1", "11", "7"), .. Synthetic837.OutpatientLine(1, TestWorld.Visit)];
        var skipped = Assert.IsType<SkippedClaim>(Assert.Single(await ReadAsync(Synthetic837.File(body, version: Synthetic837.Institutional))));
        Assert.Contains("type of bill is not 13x", skipped.Reason, StringComparison.Ordinal);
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
            { "wrong segment count", good.Replace("SE*", "SE*9", StringComparison.Ordinal), "count the transaction's segments. The file may be cut short or changed: export it again." },
            { "wrong set control number", good.Replace("*0001~GE", "*0002~GE", StringComparison.Ordinal), "does not match" },
            { "wrong group count", good.Replace("GE*1*1", "GE*2*1", StringComparison.Ordinal), "functional group trailer" },
            { "wrong interchange number", good.Replace("IEA*1*000000001", "IEA*1*000000002", StringComparison.Ordinal), "interchange trailer" },
            { "headers disagree", good.Replace("ST*837*0001*005010X222A1", "ST*837*0001*005010X999A1", StringComparison.Ordinal), "different implementations" },
            { "not an 837", good.Replace("ST*837", "ST*834", StringComparison.Ordinal), "not an 837" },
            { "another implementation", Synthetic837.File(Synthetic837.OneDrugClaim(), version: "005010X223A1"), "Add the 837 file itself" },
            { "remittance", Synthetic837.File(Synthetic837.OneDrugClaim(), version: "005010X221A1"), "attach it to the job" },
            { "after the trailer", good + "ST*837*0002~", "follows the interchange trailer" },
            { "no terminator at the end", good[..^1], "cut off in the middle of segment" },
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

    // RCN-01: claim files sent one after another are one upload, so one 835 can answer them all. Each keeps its own
    // envelope and delimiters, and nothing said in one, such as where the patient lives, holds for the next.
    [Theory]
    [InlineData("")]
    [InlineData("\r\n")]
    [InlineData("\n\n\uFEFF")]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "EDI-06")]
    public async Task Claim_files_sent_one_after_another_are_read_as_one_upload(string between)
    {
        var first = Synthetic837.File([.. Synthetic837.OneDrugClaim(), Synthetic837.Claim("TESTCLAIM2"), .. Synthetic837.Line(1, TestWorld.Drug)]);
        var second = Synthetic837.File([Synthetic837.Claim("TESTCLAIM3"), .. Synthetic837.Line(1, TestWorld.Drug)], new Delimiters(Element: '|', Terminator: '\n'));
        var third = Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.Claim("TESTCLAIM4", frequency: "8"), .. Synthetic837.Line(1, TestWorld.Drug)]);
        var items = await ReadAsync(first + between + second + between + third + between);

        Assert.Equal([1, 2, 3, 4], items.Select(i => i.Claim));
        Assert.Equal(["TESTCLAIM1", "TESTCLAIM2", "TESTCLAIM3"], items.OfType<ReadClaim>().Select(c => c.ControlNumber));
        Assert.StartsWith("claim 2, segment ", items[1].Position, StringComparison.Ordinal);
        Assert.Equal("file 2, claim 1, segment 4", items[2].Position);
        Assert.StartsWith("file 3, claim 1, segment ", items[3].Position, StringComparison.Ordinal);
        Assert.NotNull(Assert.IsType<ReadClaim>(items[0]).Places!.PatientZip);
        var alone = Assert.IsType<ReadClaim>(items[2]);
        Assert.Null(alone.Places!.PatientZip);
        Assert.Null(alone.Places.ServiceZip);
        Assert.Null(alone.Parties!.Patient);
        Assert.Null(alone.Parties.Provider);
    }

    [Fact]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "EDI-07")]
    public async Task A_problem_in_a_later_claim_file_names_the_file_and_kinds_are_not_mixed()
    {
        var good = Synthetic837.File(Synthetic837.OneDrugClaim());
        async Task<string> Refused(string file) => (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(file))).Message;

        Assert.StartsWith("File 2: A transaction trailer (SE)", await Refused(good + good.Replace("SE*", "SE*9", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.StartsWith("File 2: The file is cut off", await Refused(good + good[..good.IndexOf("SE*", StringComparison.Ordinal)]), StringComparison.Ordinal);
        Assert.StartsWith("File 2: The file does not start with a whole interchange header", await Refused(good + "ISA*00"), StringComparison.Ordinal);
        Assert.StartsWith("File 2: This is an 835", await Refused(good + Synthetic835.File(1m, Synthetic835.Claim("TESTCLAIM1", 45m, 1m))), StringComparison.Ordinal);
        Assert.StartsWith("File 2: Professional (837P) and institutional (837I)", await Refused(good + Synthetic837.File(Synthetic837.OneVisitClaim(), version: Synthetic837.Institutional)), StringComparison.Ordinal);
    }

    // RCN-01: with the size of each file said, positions and refusals follow the files, not the interchanges in them, and
    // no size said wrongly keeps the files from being read.
    [Fact]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "EDI-07")]
    public async Task Files_of_several_interchanges_are_numbered_by_their_sizes()
    {
        static string One(string number, string frequency = "1") => Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.Claim(number, frequency: frequency), .. Synthetic837.Line(1, TestWorld.Drug)]);
        static async Task<List<ReadItem>> SizedAsync(string[] files, params long[] sizes)
        {
            var items = new List<ReadItem>();
            using var reader = new FilesReader(new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(files))), sizes);
            await foreach (var item in ProfessionalClaims.ReadAsync(reader, UploadLimits.Standard, Cancel))
            {
                items.Add(item);
            }

            return items;
        }

        static long[] Sizes(string[] files) => [.. files.Select(f => (long)Encoding.UTF8.GetByteCount(f))];
        static async Task<string> RefusedAsync(params string[] files) => (await Assert.ThrowsAsync<UploadRejectedException>(() => SizedAsync(files, Sizes(files)))).Message;

        string[] files = [One("TESTCLAIM1") + "\r\n" + One("TESTCLAIM2", "8"), "\uFEFF" + One("TESTCLAIM3") + One("TESTCLAIM4", "8") + "\r\n", One("TESTCLAIM5", "8")];
        var items = await SizedAsync(files, Sizes(files));
        Assert.Equal([1, 1, 2, 2, 3], items.Select(i => i.File));
        Assert.StartsWith("claim 2, segment ", items[1].Position, StringComparison.Ordinal);
        Assert.StartsWith("file 2, claim 1, segment ", items[2].Position, StringComparison.Ordinal);
        Assert.StartsWith("file 2, claim 2, segment ", items[3].Position, StringComparison.Ordinal);
        Assert.StartsWith("file 3, claim 1, segment ", items[4].Position, StringComparison.Ordinal);

        // A segment is counted from the start of its file, through every interchange in it.
        int Segment(ReadItem item) => int.Parse(item.Position.Split(' ')[^1], CultureInfo.InvariantCulture);
        Assert.Equal(Segment(items[2]) + One("TESTCLAIM3").Count(c => c == '~'), Segment(items[3]));
        Assert.Equal(Segment(items[2]), Segment(items[4]));

        var broken = One("TESTCLAIM6").Replace("SE*", "SE*9", StringComparison.Ordinal);
        Assert.StartsWith("File 2: A transaction trailer (SE)", await RefusedAsync(files[0], broken, files[2]), StringComparison.Ordinal);
        Assert.StartsWith("A transaction trailer (SE)", await RefusedAsync(files[0] + broken, files[2]), StringComparison.Ordinal);
        Assert.StartsWith("File 2: Segment 1 follows", await RefusedAsync(files[0], "TEST", files[2]), StringComparison.Ordinal);
        Assert.StartsWith("File 2: The file is cut off", await RefusedAsync(files[0], files[2][..files[2].IndexOf("SE*", StringComparison.Ordinal)]), StringComparison.Ordinal);

        // Sizes that come to more or less than what was sent: the last file takes the rest.
        Assert.Equal([1, 1, 1, 1, 1], (await SizedAsync(files, 9_000_000, 5)).Select(i => i.File));
        Assert.Equal([1, 1, 2, 2, 2], (await SizedAsync(files, Sizes(files)[0], 1)).Select(i => i.File));
    }

    // SEC-04: several claim files share the limits of one upload, and no single file is blamed for going over them.
    [Fact]
    [Trait("Req", "RCN-01")]
    [Trait("Req", "EDI-10")]
    public async Task Claim_files_sent_together_share_the_limits_of_one_upload()
    {
        var file = Synthetic837.File(Synthetic837.OneDrugClaim());
        var segments = file.Count(c => c == '~');
        async Task<string> Refused(UploadLimits limits) => (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(file + file, limits))).Message;

        Assert.Equal(2, (await ReadAsync(file + file, new UploadLimits { MostClaims = 2, MostSegments = 2 * segments })).Count);
        Assert.Equal("The files together have more than 1 claims.", await Refused(new UploadLimits { MostClaims = 1 }));
        Assert.Equal($"The files together have more than {segments + 1} segments.", await Refused(new UploadLimits { MostSegments = segments + 1 }));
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
        Assert.Null(first.Places);
        Assert.Equal("row 4", Assert.IsType<ReadClaim>(items[1]).Position);
    }

    // Nothing says that two rows with no claim number are one claim's, and one claim's lines change each other's amounts.
    [Fact]
    [Trait("Req", "BULK-01")]
    public async Task CSV_rows_with_no_claim_number_are_each_a_claim_of_their_own()
    {
        var items = await ReadCsvAsync($"claim,code,date\nA1,{TestWorld.Drug},2026-05-01\n,{TestWorld.Drug},2026-05-01\n,{TestWorld.Drug},2026-05-01\nA2,{TestWorld.Drug},2026-05-01\nA2,{TestWorld.Drug},2026-05-01\n");
        Assert.Equal(["row 2", "row 3", "row 4", "rows 5 to 6"], items.Cast<ReadClaim>().Select(c => c.Position));
        Assert.Equal(["A1", null, null, "A2"], items.Cast<ReadClaim>().Select(c => c.ControlNumber));
    }

    [Theory]
    [InlineData("\r")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [Trait("Req", "EDI-07")]
    public async Task A_CSV_file_is_read_with_any_line_ends_however_long_it_is(string end)
    {
        var most = UploadLimits.Standard.MostSegmentCharacters;
        var row = $"{TestWorld.Drug},2026-05-01{end}";
        var rows = (2 * most / row.Length) + 1;
        Assert.Equal(rows, (await ReadCsvAsync($"code,date{end}{string.Concat(Enumerable.Repeat(row, rows))}")).Count);

        // The row too long is named by its number, each line break counted once.
        var error = await Assert.ThrowsAsync<UploadRejectedException>(() => ReadCsvAsync($"code,date{end}{row}{new string('x', most + 1)}{end}"));
        Assert.Equal($"Row 3 is longer than {most:N0} characters.", error.Message);
    }

    [Fact]
    [Trait("Req", "BULK-02")]
    public async Task A_malformed_CSV_date_says_how_to_write_one()
    {
        var items = await ReadCsvAsync($"code,date\n{TestWorld.Drug},May 1\n");
        Assert.Equal("Row 2 has a malformed date of service. Write it as 2026-11-03 or 11/3/2026.", Assert.IsType<SkippedClaim>(Assert.Single(items)).Reason);
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("  \n\n")]
    [Trait("Req", "EDI-07")]
    public async Task Blank_lines_before_an_837_files_header_are_passed_over(string before) =>
        Assert.IsType<ReadClaim>(Assert.Single(await ReadAsync(before + Synthetic837.File(Synthetic837.OneDrugClaim()))));

    // A skipped 837 claim keeps its control number for matching remittances (RCN-02, ADR 0009), cut to 38 characters as a
    // priced claim's is, so the two compare equal and the stored value fits its column.
    [Fact]
    [Trait("Req", "RCN-02")]
    public async Task A_skipped_837_claim_keeps_its_control_number_cut_as_a_priced_claims_is()
    {
        var number = "TESTCLAIM-" + new string('X', 30);
        var items = await ReadAsync(Synthetic837.File(
        [
            .. Synthetic837.Parties(), Synthetic837.Claim(number, frequency: "7"), .. Synthetic837.Line(1, TestWorld.Drug),
            Synthetic837.Claim(number), .. Synthetic837.Line(1, TestWorld.Drug),
        ]));
        Assert.Equal(number[..38], Assert.IsType<SkippedClaim>(items[0]).ControlNumber);
        Assert.Equal(number[..38], Assert.IsType<ReadClaim>(items[1]).ControlNumber);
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

        // A remittance answers only an 837 job, so a skipped CSV claim keeps no identifier (ADR 0009).
        Assert.All(items.OfType<SkippedClaim>(), s => Assert.Null(s.ControlNumber));
    }

    [Theory]
    [InlineData("12.345", "", "", "charge")]
    [InlineData("\"12,50\"", "", "", "charge")]
    [InlineData("\",5\"", "", "", "charge")]
    [InlineData("\"0,500\"", "", "", "charge")]
    [InlineData("\"1,2,3\"", "", "", "charge")]
    [InlineData("", "0", "", "units")]
    [InlineData("", "\"2,5\"", "", "units")]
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

    [Theory]
    [InlineData("\"$1,234.50\"", "1234.50")]
    [InlineData("$ 12.50", "12.50")]
    [InlineData(".5", "0.5")]
    [InlineData("5.", "5")]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "DSN-09")]
    public async Task A_CSV_charge_is_read_as_the_worksheet_reads_a_paste(string charge, string read)
    {
        var items = await ReadCsvAsync($"code,date,charge\n{TestWorld.Drug},2026-05-01,{charge}\n");
        Assert.Equal(read, Assert.Single(Assert.IsType<ReadClaim>(Assert.Single(items)).Lines).Fields.Charge);
    }

    [Theory]
    [InlineData("\"2,000\"", "2000")]
    [InlineData("\"1,234.5\"", "1234.5")]
    [InlineData(".5", "0.5")]
    [InlineData("5.", "5")]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "DSN-09")]
    public async Task CSV_units_are_read_with_their_thousands_separators(string units, string read)
    {
        var items = await ReadCsvAsync($"code,date,units\n{TestWorld.Drug},2026-05-01,{units}\n");
        Assert.Equal(read, Assert.Single(Assert.IsType<ReadClaim>(Assert.Single(items)).Lines).Fields.Units);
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
    [InlineData("units,date\n1,2026-05-01\n", "Put their names in the first row")]
    [InlineData("code;date\nA;2026-05-01\n", "separated by semicolons, not commas")]
    [InlineData("units\tHCPCS code\n1\tA\n", "separated by tabs, not commas")]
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
