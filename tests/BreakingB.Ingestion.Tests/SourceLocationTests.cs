using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// What a candidate for a dataset's moved landing page turns out to be (AI-15), read as ingestion reads the dataset's
/// pages. The pages are synthetic; only the ambulance definition's link patterns are real.
/// </summary>
public sealed class SourceLocationTests
{
    private const string Located = "https://www.cms.gov/medicare/payment/fee-schedules/ambulance/located";

    private static readonly SourceDefinition Ambulance = Definitions.BuiltIn.Single(d => d.Dataset == "ambulance");

    private static string Page(params (string Text, string Href)[] links) =>
        $"<html><body><main>{string.Concat(links.Select(l => $"<ul><li><a href=\"{l.Href}\">{l.Text}</a></li></ul>"))}</main></body></html>";

    private static readonly string Listing = Page(("CY 2028 File (ZIP)", "/files/zip/cy-2028-file.zip"), ("CY 2027 File (ZIP)", "/files/zip/cy-2027-file.zip"));

    [Fact]
    [Trait("Req", "AI-15")]
    public void An_official_page_listing_the_datasets_releases_is_proposed()
    {
        var verdict = SourceLocations.Check(Ambulance, new Uri(Located), Listing);

        Assert.Equal(("proposed", "The page lists 2 releases of " + Ambulance.Title + "."), (verdict.Status, verdict.Reason));
    }

    [Theory]
    [Trait("Req", "AI-15")]
    [Trait("Req", "ING-02")]
    [InlineData("https://www.example.org/ambulance/located")]
    [InlineData("http://www.cms.gov/medicare/payment/fee-schedules/ambulance/located")]
    [InlineData("https://data.medicaid.gov/ambulance/located")]
    public void A_candidate_off_the_allowlist_is_rejected(string candidate)
    {
        Assert.False(SourceLocations.Official(new Uri(candidate)));
        Assert.Equal("rejected", SourceLocations.Check(Ambulance, new Uri(candidate), Listing).Status);
    }

    [Fact]
    [Trait("Req", "AI-15")]
    [Trait("Req", "ING-02")]
    public void A_candidate_on_another_official_site_is_rejected()
    {
        // A Medicare contractor's site is official for its own fees only (PS-09).
        var candidate = new Uri("https://medicare.fcso.com/ambulance/located");
        Assert.True(SourceLocations.Official(candidate));
        Assert.False(SourceLocations.OwnSite(Ambulance, candidate));
        Assert.Equal("rejected", SourceLocations.Check(Ambulance, candidate, Listing).Status);
    }

    [Theory]
    [Trait("Req", "AI-15")]
    [Trait("Req", "ING-20")]
    [InlineData("https://www.cms.gov/license/ama?file=/files/zip/cy-2028-file.zip")]
    [InlineData("https://www.cms.gov/medicare/payment/fee-schedules/ambulance/user-agreement")]
    public void A_candidate_that_is_a_license_or_agreement_page_is_held(string candidate)
    {
        var verdict = SourceLocations.Check(Ambulance, new Uri(candidate), Listing);

        Assert.Equal("held", verdict.Status);
        Assert.Contains("never accepted", verdict.Reason, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AI-15")]
    [Trait("Req", "ING-21")]
    public void A_page_whose_files_sit_behind_an_unknown_license_page_is_held()
    {
        var behind = Page(("CY 2028 File (ZIP)", "/apps/license.asp?file=/files/zip/cy-2028-file.zip"));

        Assert.Equal("held", SourceLocations.Check(Ambulance, new Uri(Located), behind).Status);
    }

    [Fact]
    [Trait("Req", "AI-15")]
    public void A_page_listing_nothing_of_the_dataset_or_not_a_web_page_is_rejected()
    {
        Assert.Equal("rejected", SourceLocations.Check(Ambulance, new Uri(Located), Page(("Other things", "/files/zip/other.zip"))).Status);
        Assert.Equal("rejected", SourceLocations.Check(Ambulance, new Uri(Located), null).Status);
    }
}
