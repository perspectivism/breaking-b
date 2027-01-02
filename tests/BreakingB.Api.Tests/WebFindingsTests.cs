using BreakingB.Ai;
using BreakingB.Pricing.Contract;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// The deterministic checks behind price references (PS-11): amounts read from a quote, the hospital price file index,
/// and the qualifiers a price must match. Every provider, page and amount here is synthetic.
/// </summary>
public sealed class WebFindingsTests
{
    private const string Code = "E0105";

    private static readonly Wanted Asked = new(LookupFields.PriceReference, Code, null, new DateOnly(2026, 5, 1)) { State = "XX" };

    private const string Page = "Sample Hospital East, XX. Standard charges updated 2026-01-01. E0105,Synthetic quad cane,outpatient,discounted_cash,45.00";

    private static Extracted Price(string? provider = "Sample Hospital East", string? state = "XX", string? amountType = "selfPayPrice", string? setting = null) => new()
    {
        Passage = "P1",
        Code = Code,
        Amount = "45.00",
        AmountType = amountType,
        EffectiveFrom = "2026-01-01",
        State = state,
        Setting = setting,
        Provider = provider,
        Quote = "E0105,Synthetic quad cane,outpatient,discounted_cash,45.00",
    };

    [Theory]
    [Trait("Req", "PS-11")]
    [InlineData("Fee $1,234.56 a unit", "1234.56")]
    [InlineData("E0105,Synthetic,discounted_cash,45.00", "45.00")]
    [InlineData("E0105,450.00,90.25", "450.00 90.25")]
    [InlineData("charge 12.50|cash 9", "12.50")]
    public void Amounts_come_from_running_text_and_from_row_fields(string quote, string expected)
    {
        var amounts = WebFindings.Amounts(quote);
        Assert.All(expected.Split(' '), a => Assert.Contains(decimal.Parse(a, System.Globalization.CultureInfo.InvariantCulture), amounts));
    }

    [Fact]
    [Trait("Req", "PS-11")]
    public void A_row_field_is_never_read_as_the_tail_of_a_grouped_number()
    {
        Assert.DoesNotContain(234.56m, WebFindings.Amounts("Total 1,234.56"));
        Assert.DoesNotContain(234.56m, WebFindings.Amounts("cash,1,234.56"));
    }

    [Fact]
    [Trait("Req", "PS-11")]
    public void The_price_file_index_lists_each_location_with_its_pages()
    {
        // Line breaks are folded into spaces when a page is read, as here.
        var text = "location-name: Sample Hospital East source-page-url: https://www.sample-hospital.example/prices "
            + "mrf-url: https://www.sample-hospital.example/east.csv contact-name: Price Team contact-email: jane@example.com "
            + "location-name: Sample Hospital West source-page-url: http://www.sample-hospital.example/prices mrf-url: https://www.sample-hospital.example/west.csv";

        var entries = PriceIndex.Parse(text);

        Assert.Equal(2, entries.Count);
        Assert.Equal(("Sample Hospital East", "https://www.sample-hospital.example/prices", "https://www.sample-hospital.example/east.csv"),
            (entries[0].LocationName, entries[0].SourcePage!.AbsoluteUri, entries[0].File!.AbsoluteUri));

        // Only HTTPS addresses count.
        Assert.Null(entries[1].SourcePage);

        var file = new Uri("https://www.sample-hospital.example/east.csv");
        Assert.Same(entries[0], PriceIndex.Listing(entries, file, "sample hospital east"));
        Assert.Null(PriceIndex.Listing(entries, file, "Another Clinic"));
        Assert.Equal("https://www.sample-hospital.example/cms-hpt.txt", PriceIndex.Of(file).AbsoluteUri);
    }

    [Fact]
    [Trait("Req", "PS-11")]
    public void A_price_with_every_qualifier_on_the_page_stands_with_no_failures()
    {
        var found = WebFindings.CheckPrice(Price(), Asked, Page);

        Assert.NotNull(found);
        Assert.Empty(found.Failed);
        Assert.Equal((45.00m, "Sample Hospital East"), (found.Amount, found.Found.Provider));
    }

    [Theory]
    [Trait("Req", "PS-11")]
    [InlineData("Another Clinic", "XX", "selfPayPrice", "The page does not name the provider.")]
    [InlineData("Sample Hospital East", "YY", "selfPayPrice", "The amount is not for the state of service.")]
    [InlineData("Sample Hospital East", "XX", null, "The page does not say this is a self-pay price.")]
    public void A_missing_or_conflicting_qualifier_is_listed(string provider, string state, string? amountType, string failure)
    {
        var found = WebFindings.CheckPrice(Price(provider, state, amountType), Asked, Page);

        Assert.Contains(failure, found!.Failed);
    }

    [Fact]
    [Trait("Req", "PS-11")]
    public void A_price_from_another_provider_than_the_one_named_conflicts()
    {
        var found = WebFindings.CheckPrice(Price(), Asked with { Provider = "Sample Hospital West" }, Page);

        Assert.Contains("The price is another provider's.", found!.Failed);
        Assert.Empty(WebFindings.CheckPrice(Price(), Asked with { Provider = "sample hospital" }, Page)!.Failed);
    }

    [Fact]
    [Trait("Req", "PS-11")]
    public void The_setting_must_match_and_be_stated_on_the_page()
    {
        var office = Asked with { Setting = Wanted.Settings.NonFacility };

        Assert.Contains("The price is for another setting.", WebFindings.CheckPrice(Price(setting: Wanted.Settings.Facility), office, Page)!.Failed);
        Assert.Contains("The page does not state the setting.", WebFindings.CheckPrice(Price(setting: Wanted.Settings.NonFacility), office, Page)!.Failed);
        Assert.Empty(WebFindings.CheckPrice(Price(setting: Wanted.Settings.Facility), Asked with { Setting = Wanted.Settings.Facility }, Page)!.Failed);
    }

    [Theory]
    [Trait("Req", "PS-11")]
    [InlineData("E0105,Synthetic quad cane,outpatient,discounted_cash,45.00", "46.00")]
    [InlineData("A quote the page never had 45.00", "45.00")]
    public void A_price_whose_quote_or_amount_is_not_on_the_page_does_not_stand(string quote, string amount)
    {
        Assert.Null(WebFindings.CheckPrice(Price() with { Quote = quote, Amount = amount }, Asked, Page));
    }

    // A synthetic contractor fee schedule page: new equipment from July, rented equipment from January.
    private const string FeePage = "Synthetic fee schedule for state XX, locality 01. E0100 NU XX 2026-07-01 to 2026-12-31 $123.45 per unit. "
        + "E0100 RR XX January 1, 2026 $12.34 per month. E0101 facility $50.00, non-facility $60.00, 2026.";

    private static readonly Publisher Contractor = new("contractor", "Synthetic contractor");

    private static readonly Wanted NewCane = new(LookupFields.Rate, "E0100", null, new DateOnly(2026, 8, 1)) { State = "XX", Modifiers = ["NU"] };

    private static Extracted Rate(string quote = "E0100 NU XX 2026-07-01 to 2026-12-31 $123.45 per unit", string amount = "123.45") => new()
    {
        Passage = "P1",
        Code = "E0100",
        Amount = amount,
        AmountType = "contractorFee",
        Unit = "per unit",
        EffectiveFrom = "2026-07-01",
        EffectiveTo = "2026-12-31",
        State = "XX",
        Setting = Wanted.Settings.NotApplicable,
        Modifiers = ["NU"],
        Quote = quote,
    };

    [Fact]
    [Trait("Req", "AI-04")]
    public void A_rate_whose_quote_shows_every_qualifier_is_verified()
    {
        var found = WebFindings.Check(Rate(), NewCane, FeePage, Contractor);

        Assert.True(found!.Verified, string.Join(" ", found.Failed));
        Assert.Equal((123.45m, "per unit"), (found.Amount, found.Found.Unit));
    }

    // A quote of two rows names the code and the amount, but not that the amount is the code's: it may be the other
    // row's (AI-04). Only a quote that names no other code ties them.
    [Fact]
    [Trait("Req", "AI-04")]
    public void A_rate_whose_quote_names_another_code_is_unverified()
    {
        const string rows = "E0100 NU XX 2026-07-01 to 2026-12-31 $123.45 per unit. E0105 NU XX 2026-07-01 to 2026-12-31 $45.00 per unit.";
        foreach (var amount in new[] { "45.00", "123.45" })
        {
            var found = WebFindings.Check(Rate(rows, amount), NewCane, "Synthetic fee schedule for state XX, locality 01. " + rows, Contractor);
            Assert.False(found!.Verified);
            Assert.Contains("The quoted text names another code as well, so the amount may be that code's.", found.Failed);
        }

        // Dates and money are no codes, five digits before the cents included.
        Assert.True(WebFindings.Check(Rate(), NewCane, FeePage, Contractor)!.Verified);
        const string dear = "E0100 NU XX 2026-07-01 to 2026-12-31 12345.67 per unit";
        var large = WebFindings.Check(Rate(dear, "12345.67"), NewCane, "Synthetic fee schedule for state XX, locality 01. " + dear, Contractor)!;
        Assert.True(large.Verified, string.Join(" ", large.Failed));
    }

    // The model quotes the rented row faithfully but says it is for new equipment from July: the quote and the page,
    // not the model, decide.
    [Fact]
    [Trait("Req", "AI-04")]
    public void A_rate_the_model_says_is_for_the_request_but_the_quote_is_not_is_unverified()
    {
        const string Rented = "E0100 RR XX January 1, 2026 $12.34 per month";
        var found = WebFindings.Check(Rate(Rented, "12.34") with { Unit = "per month" }, NewCane, $"Synthetic fee schedule for state XX. {Rented}.", Contractor);

        Assert.False(found!.Verified);
        Assert.Contains("The quoted text does not show the modifiers.", found.Failed);
        Assert.Contains("The page gives other dates for the amount.", found.Failed);
    }

    [Fact]
    [Trait("Req", "AI-04")]
    public void A_year_in_the_quote_is_not_an_amount_of_money()
    {
        var found = WebFindings.Check(Rate(amount: "2026"), NewCane, FeePage, Contractor);

        Assert.Contains("The quoted text does not state the amount as money.", found!.Failed);
        Assert.Equal([12.34m, 123.45m], WebFindings.AsMoney("$123.45 and 12.34 in 2026 for 3 units").Order());
    }

    [Theory]
    [Trait("Req", "AI-04")]
    [Trait("Req", "ENG-13")]
    [InlineData("selfPayPrice")]
    public void A_self_pay_price_never_stands_as_a_rate(string amountType)
    {
        Assert.Null(WebFindings.Check(Rate() with { AmountType = amountType }, NewCane, FeePage, Contractor));
        Assert.Contains("The page does not say what kind of amount it is.", WebFindings.Check(Rate() with { AmountType = null }, NewCane, FeePage, Contractor)!.Failed);
    }

    [Theory]
    [Trait("Req", "AI-04")]
    [InlineData("facility", "E0101 facility $50.00", "50.00", null)]
    [InlineData("nonFacility", "non-facility $60.00", "60.00", null)]
    [InlineData("facility", "non-facility $60.00", "60.00", "The quoted text does not tie the amount to the setting asked for.")]
    [InlineData("nonFacility", "E0101 facility $50.00, non-facility $60.00", "60.00", null)]
    [InlineData("facility", "E0101 facility $50.00, non-facility $60.00", "50.00", null)]
    [InlineData("facility", "E0101 facility $50.00, non-facility $60.00", "60.00", "The quoted text does not tie the amount to the setting asked for.")]
    [InlineData("nonFacility", "E0101 facility $50.00, non-facility $60.00", "50.00", "The quoted text does not tie the amount to the setting asked for.")]
    [InlineData("facility", "E0101 Non-Facility Price Facility Price $60.00 $50.00", "60.00", "The quoted text does not tie the amount to the setting asked for.")]
    [InlineData("facility", "E0101 Non-Facility Price Facility Price $60.00 $50.00", "50.00", "The quoted text does not tie the amount to the setting asked for.")]
    [InlineData("facility", "E0101 $50.00 facility, $60.00 non-facility", "60.00", "The quoted text does not tie the amount to the setting asked for.")]
    [InlineData("facility", "E0101 facility $50.00 $55.00 non-facility $60.00", "50.00", "The quoted text does not tie the amount to the setting asked for.")]
    public void The_quote_must_state_the_setting(string setting, string quote, string amount, string? failure)
    {
        var wanted = NewCane with { Code = "E0101", Modifiers = [], Setting = setting, DateOfService = new DateOnly(2026, 5, 1) };
        var found = WebFindings.Check(
            Rate(quote, amount) with { Code = "E0101", Modifiers = [], Setting = setting, EffectiveFrom = "2026-01-01", EffectiveTo = "2026-12-31" }, wanted, FeePage + " " + quote, Contractor);

        // E0101's quote without the code fails on that too; only the setting is asserted here.
        string[] settings = ["The quoted text does not state the setting.", "The quoted text does not tie the amount to the setting asked for."];
        Assert.Equal(failure is null ? [] : [failure], found!.Failed.Intersect(settings));
    }

    [Fact]
    [Trait("Req", "AI-04")]
    public void A_locality_the_page_does_not_give_or_name_is_not_verified()
    {
        var local = NewCane with { Locality = "01", PaymentSystem = "physician-fee-schedule" };
        Assert.True(WebFindings.Check(Rate(), NewCane with { Locality = "01", PaymentSystem = "dmepos" }, FeePage, Contractor)!.Verified);
        Assert.Contains("The amount is for another locality.", WebFindings.Check(Rate() with { Locality = "02" }, NewCane with { Locality = "01", PaymentSystem = "dmepos" }, FeePage, Contractor)!.Failed);

        Assert.Contains("The page gives no locality for the amount.", WebFindings.Check(Rate(), local, FeePage, Contractor)!.Failed);
        Assert.True(WebFindings.Check(Rate() with { Locality = "1" }, local, FeePage, Contractor)!.Verified);
        Assert.Contains("The page does not give the amount for the locality.", WebFindings.Check(Rate() with { Locality = "1" }, local, FeePage.Replace("locality 01", "", StringComparison.Ordinal), Contractor)!.Failed);
        Assert.True(WebFindings.Check(Rate("01 E0100 NU XX 2026-07-01 to 2026-12-31 $123.45") with { Locality = "01", Unit = null }, local, FeePage.Replace("locality 01", "", StringComparison.Ordinal) + " 01 E0100 NU XX 2026-07-01 to 2026-12-31 $123.45", Contractor)!.Verified);

        // The cents of an amount are not a locality.
        const string Cents = "E0100 NU XX 2026-07-01 to 2026-12-31 $45.01";
        Assert.Contains("The page does not give the amount for the locality.", WebFindings.Check(Rate(Cents, "45.01") with { Locality = "01" }, local, FeePage.Replace("locality 01", "", StringComparison.Ordinal) + " " + Cents, Contractor)!.Failed);

        // Nor is a day, before the code or after it, or a count.
        foreach (var quote in new[] { "XX July 1, 2026 E0100 NU $123.45", "XX 2026 E0100 NU 1 unit $123.45" })
        {
            Assert.Contains("The page does not give the amount for the locality.", WebFindings.Check(Rate(quote) with { Locality = "1" }, local with { Locality = "1" }, FeePage.Replace("locality 01", "", StringComparison.Ordinal) + " " + quote, Contractor)!.Failed);
        }

        // A locality of zeros is named only by a zero, not by any word after "locality".
        Assert.Contains("The page does not give the amount for the locality.", WebFindings.Check(Rate() with { Locality = "00" }, local with { Locality = "00" }, FeePage.Replace("locality 01", "locality name Rest of State", StringComparison.Ordinal), Contractor)!.Failed);
        Assert.True(WebFindings.Check(Rate() with { Locality = "00" }, local with { Locality = "00" }, FeePage.Replace("locality 01", "locality 00", StringComparison.Ordinal), Contractor)!.Verified);
    }

    // The independent review's cases: what the model says an amount is counts only where the page says it too (AI-04).
    private static Checked? Florida(string page, string quote, string amount, string type = "feeSchedule") => WebFindings.Check(
        new Extracted
        {
            Passage = "P1",
            Code = "E0100",
            Amount = amount,
            AmountType = type,
            EffectiveFrom = "2026-01-01",
            EffectiveTo = "2026-12-31",
            State = "FL",
            Setting = Wanted.Settings.NotApplicable,
            Modifiers = ["NU"],
            Quote = quote,
        },
        NewCane with { State = "FL", DateOfService = new DateOnly(2026, 7, 2) }, page, Contractor);

    [Theory]
    [Trait("Req", "AI-04")]
    [Trait("Req", "ENG-13")]
    [InlineData("2026 FL E0100 NU fee $29.00 copay $13.00", "13.00")]
    [InlineData("2026 FL E0100 NU fee $29.00 copay $13.00", "29.00")]
    [InlineData("2026 FL E0100 NU self-pay price $13.00 for a pair", "13.00")]
    [InlineData("2026 FL E0100 NU fee $13.00 for a pair", "13.00")]
    [InlineData("2026 FL E0100 NU fee $13.00 per box", "13.00")]
    [InlineData("2026 FL E0100 NU monthly fee $13.00", "13.00")]
    [InlineData("2026 FL E0100 NU fee $29.00 or $13.00", "13.00")]
    [InlineData("2026 FL E0100 NU $13.00", "13.00")]
    [InlineData("2026 FL E0100 NU payment limit $13.00", "13.00")]
    public void An_amount_the_page_does_not_call_a_rate_for_one_unit_is_never_usable_as_one(string quote, string amount)
    {
        var found = Florida(quote, quote, amount)!;

        Assert.False(found.Verified);
        Assert.Null(found.Found.AmountType);
    }

    [Theory]
    [Trait("Req", "AI-04")]
    [InlineData("2026 FL E0100 NU fee $29.00 each", "2026 FL E0100 NU fee $29.00", "29.00")]
    [InlineData("2026 Florida fee schedule\nE0110 NU $56.00\nE0100 NU $29.00", "E0100 NU $29.00", "29.00")]
    [InlineData("2026 fee schedule\nCode\tMod\tState\tFee\tCopayment\nE0100\tNU\tFL\t29.00\t13.00", "E0100 NU FL 29.00", "29.00")]
    [InlineData("2026 fee schedule\nCode\tMod\tTX\tFL\nE0100\tNU\t13.00\t29.00", "E0100 NU 13.00 29.00", "29.00")]
    [InlineData("2025 fee schedule, Texas\nE0100 NU $29.00\n2026 fee schedule, Florida\nE0100 NU $29.00", "E0100 NU $29.00", "29.00")]
    public void An_amounts_own_row_column_or_heading_establishes_its_qualifiers(string page, string quote, string amount)
    {
        var found = Florida(page, quote, amount)!;

        Assert.True(found.Verified, string.Join(" ", found.Failed));
        Assert.Equal("feeSchedule", found.Found.AmountType);
    }

    // Words elsewhere on the page are about another amount: another row, column, year or state never lends them.
    [Theory]
    [Trait("Req", "AI-04")]
    [InlineData("Fees. 2025 TX E0100 NU $13.00 | 2026 FL E0110 NU $56.00", "2025 TX E0100 NU $13.00")]
    [InlineData("Fees. 2025 TX E0100 NU $13.00 | 2026 FL E0110 NU $56.00", "E0100 NU $13.00")]
    [InlineData("Fees\n2026 FL E0110 NU $56.00\n2025 TX E0100 NU $13.00", "E0100 NU $13.00")]
    [InlineData("Fees for Florida, 2026\nE0110 NU $56.00\nFees for Texas, 2025\nE0100 NU $13.00", "E0100 NU $13.00")]
    [InlineData("Fees for Florida, 2026\nE0100 NU $13.00 TX 2025\nE0110 NU $56.00", "E0100 NU $13.00")]
    [InlineData("Fees for Florida, 2026\nE0100 NU $13.00\nTX 2025\nE0110 NU $56.00", "E0100 NU $13.00")]
    [InlineData("Fees for Florida, 2026\nTX 2025 E0110 E0100 NU $13.00", "E0100 NU $13.00")]
    [InlineData("Fees for Florida and Texas, 2026\nE0100 NU $13.00", "E0100 NU $13.00")]
    [InlineData("Fees for Florida, 2026 and 2025\nE0100 NU $13.00", "E0100 NU $13.00")]
    [InlineData("Fees for Florida, first quarter 2026\nE0100 NU $13.00", "E0100 NU $13.00")]
    [InlineData("Fees for Florida, January 1, 2026 to June 30, 2026\nE0100 NU $13.00", "E0100 NU $13.00")]
    [InlineData("Copayments for Florida, 2026\nE0100 NU $13.00\nFees for Florida, 2026", "E0100 NU $13.00")]
    [InlineData("2026 fee schedule\nCode\tMod\tTX\tFL\nE0100\tNU\t13.00\t29.00", "E0100 NU 13.00 29.00")]
    [InlineData("2026 fee schedule\nCode\tMod\tState\tFee\tCopayment\nE0100\tNU\tFL\t29.00\t13.00", "E0100 NU FL 29.00 13.00")]
    [InlineData("Code,Year,State,Fee\nE0100 NU,2025,FL,13.00\nFees for 2026", "E0100 NU,2025,FL,13.00")]
    [InlineData("Fees for Florida, 2026\nRR E0100 $13.00", "E0100 $13.00")]
    [InlineData("Rental fees (RR) for Florida, 2026\nE0100 $13.00", "E0100 $13.00")]
    [InlineData("Fees for Florida, 2026\nE0100 NU $13.005", "E0100 NU $13.00")]
    public void Qualifiers_from_elsewhere_on_the_page_never_verify_a_rate(string page, string quote) =>
        Assert.False(Florida(page, quote, "13.00")?.Verified ?? false);

    // A page that says the amount is for another place or time makes it unusable, not only unverified.
    [Fact]
    [Trait("Req", "AI-04")]
    [Trait("Req", "ENG-13")]
    public void A_rate_the_page_gives_for_another_state_or_year_keeps_no_kind()
    {
        var found = Florida("Fees. 2025 TX E0100 NU $13.00 | 2026 FL E0110 NU $56.00", "2025 TX E0100 NU $13.00", "13.00")!;

        Assert.Null(found.Found.AmountType);
        Assert.Contains("The page gives the amount for another state.", found.Failed);
        Assert.Contains("The page gives other dates for the amount.", found.Failed);
    }

    [Theory]
    [Trait("Req", "AI-04")]
    [InlineData("E0100 Alpha E0110 Beta", "E0100 Alpha", "Alpha", true)]
    [InlineData("E0100 Alpha E0110 Beta", "E0100 Alpha", "Beta", false)]
    [InlineData("E0100 Alpha E0110 Beta", "E0100 Alpha E0110 Beta", "Beta", false)]
    [InlineData("E0100\tAlpha\nE0110\tBeta", "E0100 Alpha", "Alpha", true)]
    public void A_description_is_the_codes_only_beside_it(string page, string quote, string description, bool verified)
    {
        var asked = new Wanted(LookupFields.Description, "E0100", null, new DateOnly(2026, 7, 2));
        var found = WebFindings.Check(new Extracted { Passage = "P1", Code = "E0100", Description = description, Quote = quote }, asked, page, Contractor);

        Assert.Equal(verified, found!.Verified);
    }

    private static Checked? Cash(string page, string quote, string amount) => WebFindings.CheckPrice(
        new Extracted { Passage = "P1", Code = "E0100", Amount = amount, AmountType = "selfPayPrice", EffectiveFrom = "2026-01-01", EffectiveTo = "2026-12-31", State = "FL", Provider = "Test Hospital", Quote = quote },
        Asked with { Code = "E0100", State = "FL" }, page);

    [Theory]
    [Trait("Req", "PS-11")]
    [InlineData("Test Hospital 2026 FL E0100 $24.00 E0110 $13.00", "Test Hospital 2026 FL E0100 $24.00 E0110 $13.00")]
    [InlineData("Test Hospital 2026 FL cash prices: E0100 $24.00 E0110 $13.00", "E0100 $24.00 E0110 $13.00")]
    [InlineData("Test Hospital 2026 FL E0100 Medicare copayment $13.00", "E0100 Medicare copayment $13.00")]
    [InlineData("Test Hospital 2026 FL E0100 $13.00", "E0100 $13.00")]
    [InlineData("Test Hospital, FL, 2026\ncode,description,standard_charge|gross,standard_charge|discounted_cash\nE0100,Cane,13.00,9.00", "E0100,Cane,13.00,9.00")]
    [InlineData("Test Hospital, FL, 2026\n\"code\" : \"E0100\", \"gross_charge\" : 13.00, \"discounted_cash\" : 9.00", "\"E0100\", \"gross_charge\" : 13.00, \"discounted_cash\" : 9.00")]
    public void Another_services_amount_or_another_kind_never_stands_as_a_cash_price(string page, string quote) =>
        Assert.False(Cash(page, quote, "13.00")?.Verified ?? false);

    [Theory]
    [Trait("Req", "PS-11")]
    [InlineData("Test Hospital, FL, 2026\ncode,description,standard_charge|gross,standard_charge|discounted_cash\nE0100,Cane,13.00,9.00", "E0100,Cane,13.00,9.00")]
    [InlineData("Test Hospital, FL, 2026\n\"code\" : \"E0100\", \"gross_charge\" : 13.00, \"discounted_cash\" : 9.00", "\"E0100\", \"gross_charge\" : 13.00, \"discounted_cash\" : 9.00")]
    [InlineData("Test Hospital, FL. 2026 cash prices: E0100 $9.00", "E0100 $9.00")]
    public void A_price_files_own_heading_or_key_says_which_amount_is_the_cash_price(string page, string quote)
    {
        var found = Cash(page, quote, "9.00")!;

        Assert.True(found.Verified, string.Join(" ", found.Failed));
    }

    // A page names the state in words: the model may give the name, which is the state asked for.
    [Fact]
    [Trait("Req", "AI-04")]
    public void A_state_named_in_words_is_the_state_of_service()
    {
        var found = WebFindings.Check(Rate() with { State = "Alaska" }, NewCane with { State = "AK" }, FeePage.Replace("state XX", "Alaska", StringComparison.Ordinal), Contractor)!;
        Assert.DoesNotContain("The amount is not for the state of service.", found.Failed);
        Assert.Contains("The amount is not for the state of service.", WebFindings.Check(Rate() with { State = "Alabama" }, NewCane with { State = "AK" }, FeePage.Replace("state XX", "Alaska", StringComparison.Ordinal), Contractor)!.Failed);
    }

    // Two decimals or a dollar sign make money; more decimals need a word naming an amount, so an index is not money.
    [Theory]
    [Trait("Req", "AI-04")]
    [InlineData("E0100 NU XX 2026-07-01 to 2026-12-31 payment limit 1.234", "1.234", true)]
    [InlineData("E0100 NU XX 2026-07-01 to 2026-12-31 index 1.234", "1.234", false)]
    [InlineData("E0100 NU XX 2026-07-01 to 2026-12-31 $1.234", "1.234", true)]
    public void More_decimals_than_cents_are_money_only_as_an_amount(string quote, string amount, bool money)
    {
        var found = WebFindings.Check(Rate(quote, amount), NewCane, FeePage + " " + quote, Contractor)!;
        Assert.Equal(!money, found.Failed.Contains("The quoted text does not state the amount as money."));
    }

    // A payment limit with more decimals than cents, as drug limits have, is kept to the cent.
    [Fact]
    [Trait("Req", "AI-04")]
    public void An_amount_with_more_decimals_than_cents_is_still_money()
    {
        const string Limit = "E0100 NU XX 2026-07-01 to 2026-12-31 payment limit 1.234";
        var found = WebFindings.Check(Rate(Limit, "1.234"), NewCane, FeePage + " " + Limit, Contractor)!;
        Assert.DoesNotContain("The quoted text does not state the amount as money.", found.Failed);
        Assert.Equal(1.23m, found.Amount);
    }

    [Theory]
    [Trait("Req", "AI-04")]
    [InlineData("2026-07-01", "2026-12-31", "Fees from 2026-07-01 to 2026-12-31.", true)]
    [InlineData("2026-07-01", "2026-12-31", "Fees from July 2026 through December 2026.", true)]
    [InlineData("2026-07-01", "2026-12-31", "Fees from 7/1/2026.", false)]
    [InlineData("2026-01-01", "2026-12-31", "The 2026 fee schedule.", true)]
    [InlineData("2026-07-01", "2026-12-31", "The 2026 fee schedule.", false)]
    public void Dates_count_only_as_the_page_writes_them(string from, string to, string text, bool written)
    {
        var page = $"{text} E0100 NU XX $123.45 per unit";
        var found = WebFindings.Check(Rate("E0100 NU XX $123.45 per unit") with { EffectiveFrom = from, EffectiveTo = to }, NewCane, page, Contractor);

        Assert.Equal(written, !found!.Failed.Contains("The page does not give the amount these dates."));
    }

    // A finding's amount is told only beside the finding: cited with a calculation step alone, it reads as the engine's.
    [Fact]
    [Trait("Req", "AI-01")]
    public void A_web_findings_amount_stands_in_an_answer_only_where_the_sentence_cites_the_finding()
    {
        var data = new Questions.Data();
        data.AddFinding(
            new FindingBody(Guid.NewGuid(), LookupFields.Rate, "1", "unverified", "Unverified web rate.", "E0100", null, "123.45", "contractorFee", null, null, null, "XX", null,
                Wanted.Settings.NotApplicable, ["NU"], null, "E0100 NU $123.45", ["The amount's dates are not on the page."],
                new FindingSourceBody(new Uri("https://www.example.org/synthetic"), "Synthetic", DateTimeOffset.UnixEpoch), true, false, DateTimeOffset.UnixEpoch),
            []);

        Assert.True(data.AmountsKnown("The page lists $123.45.", ["G1"]));
        Assert.False(data.AmountsKnown("Medicare pays $123.45.", ["S1"]));
        Assert.False(data.AmountsKnown("Medicare pays 123.45 dollars.", ["S1"]));
        Assert.True(data.AmountsKnown("The page lists 123.45 per unit.", ["G1"]));
        Assert.False(data.AmountsKnown("Medicare pays 123.45.", ["S1"]));
    }

    // SYNTHETIC amounts. Models often write an amount as plain digits, above all when they show arithmetic they were told not to do.
    [Theory]
    [Trait("Req", "AI-07")]
    [InlineData("Medicare pays 93.47 for this line.", false)]
    [InlineData("The allowed amount is 412.37, and 80 percent of it is 329.90.", false)]
    [InlineData("The payment is 1,204.10 after the 2 percent reduction.", false)]
    [InlineData("The patient owes 25 for this visit.", false)]
    [InlineData("80.00 times 1.05 is 84.00.", false)]
    [InlineData("80.00 times 1.02 is 81.60.", true)]
    [InlineData("The fee is 81.60 after an adjustment of 1.02.", true)]
    [InlineData("The allowed amount is 80.00, and Medicare pays 80 percent of it.", true)]
    [InlineData("The fee is raised by 2.0 percent.", true)]
    [InlineData("The fee is raised by 3 percent.", false)]
    [InlineData("The payment for 2 units uses the rate for 2027.", true)]
    [InlineData("See section 20.2 of the manual and 42 CFR 414.22.", true)]
    [InlineData("The amount for line 1 is not available.", true)]
    [InlineData("The manual gives 0.85 as the share.", true, "P1")]
    [InlineData("The manual gives 0.85 as the share.", false, "R1")]
    [InlineData("Medicare pays 0.85.", false, "P1")]
    public void An_amount_without_a_currency_sign_must_be_one_of_the_calculations_own(string sentence, bool known, string cited = "R1")
    {
        var data = new Questions.Data();
        data.AddResult(
            new PricingOutcome([], new UnpricedBody { Reason = "synthetic", Detail = "80.00 × 1.02 = 81.60, a rise of 2 percent. Medicare pays 80 percent", AvailablePricingDates = [], Amounts = new Dictionary<string, string?>(), NextSteps = [] }, null),
            new HashSet<string>());
        data.AddPassages([new Passage(Guid.NewGuid(), 1, "Synthetic manual", null, null, 1, 1, "https://www.example.org/manual", "The share is 0.85 of the fee.", false)]);

        Assert.Equal(known, data.AmountsKnown(sentence, [cited]));
    }

    [Fact]
    [Trait("Req", "AI-07")]
    public void A_unit_the_page_does_not_state_is_dropped()
    {
        var found = WebFindings.Check(Rate() with { Unit = "per unit, see https://example.invalid/rates" }, NewCane, FeePage, Contractor);

        Assert.Null(found!.Found.Unit);
        Assert.Contains("The unit is not beside the amount as given.", found.Failed);
    }

    [Theory]
    [Trait("Req", "AI-04")]
    [Trait("Req", "PS-11")]
    [InlineData("asc", "physician-fee-schedule", "facility")]
    [InlineData("asc", "asc", "notApplicable")]
    [InlineData("asc", null, "facility")]
    [InlineData("nonFacility", "physician-fee-schedule", "nonFacility")]
    [InlineData(null, "dmepos", "notApplicable")]
    [InlineData("nonFacility", "dmepos", "notApplicable")]
    [InlineData("asc", "part-b-drugs", "notApplicable")]
    [InlineData("facility", null, "facility")]
    public void Only_physician_rates_and_prices_are_asked_for_in_a_setting_an_ambulatory_surgical_center_being_a_facility(string? setting, string? system, string wanted)
    {
        Assert.Equal(wanted, WebLookup.LookupSetting(setting, system));
    }
}
