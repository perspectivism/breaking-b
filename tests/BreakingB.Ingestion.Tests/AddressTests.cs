using BreakingB.Ingestion.Download;
using Xunit;

namespace BreakingB.Ingestion.Tests;

public sealed class AddressTests
{
    private const string Pattern = "/license/ama?file=<path>";

    [Theory]
    [Trait("Req", "ING-02")]
    [InlineData("https://www.cms.gov/files/a.zip", true)]
    [InlineData("https://WWW.CMS.GOV/files/a.zip", true)]
    [InlineData("http://www.cms.gov/files/a.zip", false)]
    [InlineData("https://cms.gov.example.com/a.zip", false)]
    [InlineData("https://www.cms.gov@example.com/a.zip", false)]
    [InlineData("https://www.cms.gov:8443/a.zip", false)]
    [InlineData("https://192.0.2.1/a.zip", false)]
    public void Only_official_hosts_over_https(string address, bool allowed) =>
        Assert.Equal(allowed, new OfficialHosts(["www.cms.gov"]).Allows(new Uri(address)));

    [Fact]
    [Trait("Req", "ING-02")]
    public void Address_with_a_user_name_is_refused() =>
        Assert.False(new OfficialHosts(["www.cms.gov"]).Allows(new UriBuilder("https://www.cms.gov/a.zip") { UserName = "user" }.Uri));

    [Theory]
    [Trait("Req", "ING-21")]
    [InlineData("/files/zip/a-b.zip")]
    [InlineData("%2Ffiles%2Fzip%2Fa-b.zip")]
    public void License_link_gives_the_file(string path) =>
        Assert.Equal(
            "https://www.cms.gov/files/zip/a-b.zip",
            LicensePageLink.Resolve(Pattern, new Uri("https://www.cms.gov/license/ama?file=" + path))?.AbsoluteUri);

    // CMS never moved its older files, such as the anesthesia base units before 2022; their license page is the same.
    [Fact]
    [Trait("Req", "ING-21")]
    [Trait("Req", "CPT-04")]
    public void An_older_file_has_a_license_page_too()
    {
        var file = new Uri("https://www.cms.gov/medicare/medicare-fee-for-service-payment/physicianfeesched/downloads/a.zip");
        var page = LicensePageLink.For(Pattern, file);
        Assert.Equal("https://www.cms.gov/license/ama?file=/medicare/medicare-fee-for-service-payment/physicianfeesched/downloads/a.zip", page?.AbsoluteUri);
        Assert.Equal(file, LicensePageLink.Resolve(Pattern, page!));
    }

    [Theory]
    [Trait("Req", "ING-21")]
    [InlineData("https://www.cms.gov/license/ama?file=/medicare/payment/a.zip")]
    [InlineData("https://www.cms.gov/license/ama?file=/medicare/downloads/../a.zip")]
    [InlineData("https://www.cms.gov/license/ama?file=https://example.com/files/a.zip")]
    [InlineData("https://www.cms.gov/license/ama?file=https://www.cms.gov/files/a.zip")]
    [InlineData("https://www.cms.gov/license/ama?file=//example.com/files/a.zip")]
    [InlineData("https://www.cms.gov/license/ama?file=/files//example.com/a.zip")]
    [InlineData("https://www.cms.gov/license/ama?file=/other/a.zip")]
    [InlineData("https://www.cms.gov/license/ama?file=/files/../other/a.zip")]
    [InlineData("https://www.cms.gov/license/ama?file=/files/%2e%2e/other/a.zip")]
    [InlineData("https://www.cms.gov/license/ama?file=/files/%252e%252e/a.zip")]
    [InlineData("https://www.cms.gov/license/ama?file=%5C%5Cexample.com%5Cfiles%5Ca.zip")]
    [InlineData("https://www.cms.gov/license/ama?file=/files/a.zip&next=b")]
    [InlineData("https://www.cms.gov/license/other?file=/files/a.zip")]
    [InlineData("https://example.com/license/ama?file=/files/a.zip")]
    [InlineData("http://www.cms.gov/license/ama?file=/files/a.zip")]
    public void License_link_elsewhere_is_refused(string link) =>
        Assert.Null(LicensePageLink.Resolve(Pattern, new Uri(link)));
}
