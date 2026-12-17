using System.Diagnostics;
using System.Globalization;
using System.Text;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// CMS's Medicare provider taxonomy crosswalk (EDI-01, ADR 0043): its releases as data.cms.gov's Data Catalog Vocabulary
/// (DCAT) catalog lists them, and a synthetic file in the layout of the releases of December 2024 to August 2026. Every
/// taxonomy code here is made up, in a shape no real code has (real codes are ten characters ending in X), because the
/// code set is the National Uniform Claim Committee's and none is committed.
/// </summary>
public sealed class ProviderTaxonomySourceTests
{
    internal const string Header =
        "MEDICARE SPECIALTY CODE,MEDICARE PROVIDER/SUPPLIER TYPE DESCRIPTION,PROVIDER TAXONOMY CODE,\"PROVIDER TAXONOMY DESCRIPTION:  TYPE, CLASSIFICATION, SPECIALIZATION\"";

    internal const string Catalog = "https://data.cms.gov/data.json";

    [Fact]
    [Trait("Req", "EDI-01")]
    public void The_file_keeps_each_specialty_type_and_code_as_written()
    {
        var file = Encoding.UTF8.GetBytes(string.Join("\r\n",
        [
            Header,
            "50,Nurse Practitioner,SYN-NP-1 ,Synthetic/Nurse Practitioner",
            "87[3],All Other Suppliers,SYN-OT-1,\"Synthetic/Other,\nwritten on two lines\"",
            "A0[7],Hospital-General,,Synthetic/No code",
        ]) + "\r\n");
        using var archive = new SourceArchive(new MemoryStream(file), plainName: "Medicare_Provider_and_Supplier_Taxonomy_Crosswalk_August_2026.csv");
        var mapped = new MappedFile(archive, Definition().Files[0], keepLevelOne: false, mayHoldLevelOne: false);
        Assert.Equal(
            ["50|Nurse Practitioner|SYN-NP-1", "87[3]|All Other Suppliers|SYN-OT-1", "A0[7]|Hospital-General|"],
            mapped.Read().Select(Flat));

        // A release covers the month its title names and later ones, until a later release does.
        Assert.Equal(new DateOnly(2026, 8, 1), mapped.ServiceDates(new LinkDates(2026, 8))!.Value.From);
    }

    [Fact]
    [Trait("Req", "EDI-01")]
    [Trait("Req", "ING-11")]
    public void The_catalog_lists_each_release_with_its_csv_file()
    {
        var definition = Definition();
        var releases = Discovery.ReadCatalog(definition, new Uri(Catalog), CatalogOf(
            Entry("Medicare Provider and Supplier Taxonomy Crosswalk : 2026-08-01", "2026-08-24", Csv("2026-08/a/Crosswalk_August_2026.csv"), Api()),
            Entry("Medicare Provider and Supplier Taxonomy Crosswalk : 2025-11-01", "2025-11-10", Api(), Csv("2025-12/b/Crosswalk_October_2025.csv")),
            Entry("Medicare Provider and Supplier Taxonomy Crosswalk : 2025-01-02", "2025-04-22", Api()),
            Entry("Medicare Provider and Supplier Enrollment : 2026-08-01", "2026-08-24", Csv("2026-08/c/Enrollment.csv")),
            Entry("Medicare Provider and Supplier Taxonomy Crosswalk : 2020-01-01", "2020-02-01", Csv("2020-01/d/Old.csv"))));

        // The release without a CSV file, another dataset and a year before the pattern's are not listed.
        Assert.Equal(
            [
                ("Medicare provider taxonomy crosswalk 2026-08", 2026, 8, "https://data.cms.gov/sites/default/files/2026-08/a/Crosswalk_August_2026.csv", new DateOnly(2026, 8, 24)),
                ("Medicare provider taxonomy crosswalk 2025-11", 2025, 11, "https://data.cms.gov/sites/default/files/2025-12/b/Crosswalk_October_2025.csv", new DateOnly(2025, 11, 10)),
            ],
            releases.Select(r => (r.Name, r.Year, r.Month ?? 0, r.File!.AbsoluteUri, r.Published!.Value)));
        Assert.All(releases, r => Assert.True(SourceLocations.OwnSite(definition, r.File!)));
        Assert.All(releases, r => Assert.False(r.NeedsLicense));
    }

    [Fact]
    [Trait("Req", "EDI-01")]
    [Trait("Req", "ING-11")]
    public void A_catalog_that_is_not_one_lists_nothing_or_is_refused()
    {
        var definition = Definition();
        Assert.Empty(Discovery.ReadCatalog(definition, new Uri(Catalog), "[]"u8.ToArray()));
        Assert.Empty(Discovery.ReadCatalog(definition, new Uri(Catalog), "{\"dataset\": {}}"u8.ToArray()));
        Assert.Equal(
            DownloadFailure.WrongContent,
            Assert.Throws<DownloadException>(() => Discovery.ReadCatalog(definition, new Uri(Catalog), "{\"dataset\": ["u8.ToArray())).Failure);

        // A release listed with two CSV files is not taken: which one is the release cannot be told.
        Assert.Empty(Discovery.ReadCatalog(definition, new Uri(Catalog), CatalogOf(
            Entry("Medicare Provider and Supplier Taxonomy Crosswalk : 2026-08-01", "2026-08-24", Csv("2026-08/a/One.csv"), Csv("2026-08/a/Two.csv")))));
    }

    [Fact]
    [Trait("Req", "EDI-01")]
    [Trait("Req", "ING-02")]
    [Trait("Req", "AI-15")]
    public void The_catalog_is_on_cms_data_site_and_never_moves_to_a_web_page()
    {
        var definition = Definition();
        Assert.Equal(CatalogFormat.Dcat, definition.Catalog);
        Assert.True(Definitions.Hosts.Allows(new Uri(Catalog)));
        Assert.False(SourceLocations.OwnSite(definition, new Uri("https://www.cms.gov/files/a.csv")));
        Assert.False(SourceLocations.Check(definition, new Uri("https://data.cms.gov/provider-characteristics/crosswalk"), "<html></html>").Proposed);

        // The file holds another body's codes, so it is never offered for download.
        Assert.False(definition.Terms.MayServeFile);
    }

    [Fact]
    [Trait("Req", "ING-11")]
    public void A_catalog_lists_only_plain_files()
    {
        var zipped = Repository.Source("provider-taxonomy").Replace("format: text", "format: zip", StringComparison.Ordinal);
        Assert.Contains("dcat", Assert.Throws<InvalidDataException>(() => SourceDefinition.Parse(zipped)).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "EDI-01")]
    public void Only_the_crosswalk_needs_the_NUCC_notice_and_an_edit_cannot_drop_it()
    {
        var yaml = Repository.Source("provider-taxonomy");
        Assert.Equal(BreakingB.Admin.LicenseIds.Nucc, Definition().RequiresLicense);
        Assert.Contains("requiresLicense", Assert.Throws<InvalidDataException>(() => SourceDefinition.Parse(yaml.Replace("requiresLicense: nucc\n", "", StringComparison.Ordinal))).Message, StringComparison.Ordinal);
        Assert.Contains("requiresLicense", Assert.Throws<InvalidDataException>(() => SourceDefinition.Parse(yaml.Replace("requiresLicense: nucc", "requiresLicense: ada", StringComparison.Ordinal))).Message, StringComparison.Ordinal);
        Assert.Contains("requiresLicense", Assert.Throws<InvalidDataException>(() => SourceDefinition.Parse(Repository.Source("ambulance") + "requiresLicense: nucc\n")).Message, StringComparison.Ordinal);
    }

    // On 2026-12-17 the www. host of NUCC's site redirected to an unrelated site that loads a third-party script, while
    // nucc.org itself served NUCC's pages. Admins follow the notice's link, so no committed file may point to that host.
    [Fact]
    [Trait("Req", "EDI-01")]
    public void Links_to_NUCC_use_its_own_host()
    {
        Assert.Equal("nucc.org", new Uri(BreakingB.Admin.TaxonomyNotice.SourceUrl).Host);
        var redirected = "www." + "nucc" + ".org";
        var start = new ProcessStartInfo("git", "ls-files -z") { WorkingDirectory = Repository.Root, RedirectStandardOutput = true };
        using var git = Process.Start(start)!;
        var files = git.StandardOutput.ReadToEnd().Split('\0', StringSplitOptions.RemoveEmptyEntries);
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
        Assert.NotEmpty(files);
        Assert.DoesNotContain(files, f => File.Exists(Path.Combine(Repository.Root, f))
            && File.ReadAllText(Path.Combine(Repository.Root, f)).Contains(redirected, StringComparison.OrdinalIgnoreCase));
    }

    private static SourceDefinition Definition() => SourceDefinition.Parse(Repository.Source("provider-taxonomy"));

    internal static byte[] CatalogOf(params string[] entries) =>
        Encoding.UTF8.GetBytes($$"""{"conformsTo": {"title": "DCAT-US 3.0"}, "dataset": [{{string.Join(", ", entries)}}]}""");

    internal static string Entry(string title, string modified, params string[] distributions) =>
        $$"""{"title": "{{title}}", "modified": "{{modified}}", "distribution": [{{string.Join(", ", distributions)}}]}""";

    internal static string Csv(string path) =>
        $$"""{"title": "file", "format": "CSV", "downloadURL": "https://data.cms.gov/sites/default/files/{{path}}"}""";

    private static string Api() =>
        """{"title": "api", "format": "API", "accessURL": "https://data.cms.gov/data-api/v1/dataset/00000000-0000-0000-0000-000000000000/data"}""";

    private static string Flat(SourceRecord record) => string.Join('|', record.Fields.Values.Select(v => v.Kind == ValueKind.Present
        ? Convert.ToString(v.Value, CultureInfo.InvariantCulture)
        : ""));
}
