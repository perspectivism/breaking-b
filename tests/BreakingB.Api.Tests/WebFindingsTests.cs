using BreakingB.Ai;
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
