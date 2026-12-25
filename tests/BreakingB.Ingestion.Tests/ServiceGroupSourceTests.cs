using System.Text;
using BreakingB.Admin;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// CMS's service groups, its Restructured BETOS Classification System (SRCH-01, ADR 0073), in the layout of the release of
/// September 2026. The Level II rows are ones it has; the row in the Level I shape is made up.
/// </summary>
public sealed class ServiceGroupSourceTests : IAsyncLifetime
{
    internal const string Title = "Restructured BETOS Classification System : 2025-01-02";
    internal const string Path = "2026-09/a/RBCS_Taxonomy_Final_RY26_20260731.csv";
    private const string Name = "Medicare service groups 2025-01";
    private const string Header =
        "HCPCS_Cd,RBCS_Id,RBCS_Cat,RBCS_Cat_Desc,RBCS_Cat_Subcat,RBCS_Subcat_Desc,RBCS_FamNumb,RBCS_Family_Desc,RBCS_Major_Ind,HCPCS_Cd_Add_Dt,HCPCS_Cd_End_Dt,"
        + "RBCS_Latest_Assignment,First_RBCS_Release_Year,RBCS_Analysis_Start_Dt,RBCS_Analysis_End_Dt,Alt_Assignment_Method,RBCS_Id_Ever_Reassigned";

    private const string InUse =
        "SELECT concat_ws('|', g.code, g.category, g.subcategory, g.family) FROM ref.service_group g JOIN release.active_releases() r ON r.id = g.release_id ORDER BY g.source_row";

    private Bench _bench = null!;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("service-groups");
        _bench.Cms.Json(ProviderTaxonomySourceTests.Catalog, ProviderTaxonomySourceTests.CatalogOf(
            ProviderTaxonomySourceTests.Entry(Title, "2026-09-28", ProviderTaxonomySourceTests.Csv(Path))));
        _bench.Cms.Csv("https://data.cms.gov/sites/default/files/" + Path, Taxonomy());
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    /// <summary>Rows of the release's layout, with a superseded one, and one with no family; long enough for the size check.</summary>
    internal static byte[] Taxonomy(string latest = "1") => Encoding.UTF8.GetBytes(string.Join("\r\n",
    [
        Header,
        Row("G2212", "Office/Outpatient Services", "No RBCS Family", "0"),
        Row("G2212", "Office/Outpatient Services", "Office E&M - Established", latest),
        Row("G0463", "Office/Outpatient Services", "Hospital Outpatient E&M - Facility Fee"),
        Row("G0162", "Home Services", "No RBCS Family"),
        Row(Files.LevelOneShape, "Office/Outpatient Services", "Office E&M - New"),
        .. Enumerable.Range(1, 1_000).Select(i => Row($"V{i:D4}", "Synthetic Services", "Synthetic Family", "0")),
    ]) + "\r\n");

    private static string Row(string code, string subcategory, string family, string latest = "1") =>
        $"{code},EV001N,E,E&M,EV,{subcategory},001,{family},N,1/1/2020,12/31/9999,{latest},2020,1/1/2020,12/31/9999,N,N";

    [Fact]
    [Trait("Req", "SRCH-01")]
    [Trait("Req", "CPT-02")]
    [Trait("Req", "CPT-06")]
    [Trait("Req", "CPT-09")]
    public async Task Groups_load_without_Level_I_rows_until_the_AMA_license_holds()
    {
        string[] free = ["G2212|E&M|Office/Outpatient Services|Office E&M - Established", "G0463|E&M|Office/Outpatient Services|Hospital Outpatient E&M - Facility Fee", "G0162|E&M|Home Services"];

        // Each code's current group only. The archived copy lists no Level I code.
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Name));
        Assert.Equal(free, await _bench.ListAsync<string>(InUse));
        Assert.All(_bench.Archived, f => Assert.DoesNotContain(Files.LevelOneShape, File.ReadAllText(f), StringComparison.Ordinal));

        // A mode that keeps CPT content is not enough: the license must hold.
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')
            ON CONFLICT (key) DO UPDATE SET value = excluded.value
            """);
        await _bench.CheckAsync();
        Assert.Equal(free, await _bench.ListAsync<string>(InUse));

        // Accepted for CMS's other files: read again, whole, and once.
        await _bench.ExecuteAsync("INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin')", new { sha = PageText.Sha256("The terms.") });
        await _bench.CheckAsync();
        Assert.Equal([.. free, $"{Files.LevelOneShape}|E&M|Office/Outpatient Services|Office E&M - New"], await _bench.ListAsync<string>(InUse));
        Assert.Equal(2, await _bench.QueryAsync<long>("SELECT count(*) FROM release.release"));
        await _bench.CheckAsync();
        Assert.Equal(2, await _bench.QueryAsync<long>("SELECT count(*) FROM release.release"));

        // Removing all CPT content takes those rows.
        await _bench.ExecuteAsync(
            """
            UPDATE ops.license_acceptance SET withdrawn_at = now();
            UPDATE ops.setting SET value = jsonb_build_object('mode', 'none') WHERE key = 'cpt';
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'cpt');
            """);
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(TestContext.Current.CancellationToken));
        Assert.Equal(free, await _bench.ListAsync<string>(InUse));
        Assert.All(_bench.Archived, f => Assert.DoesNotContain(Files.LevelOneShape, File.ReadAllText(f), StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "ING-08")]
    [Trait("Req", "ING-22")]
    public async Task The_newest_release_loads_with_this_years_files_whatever_year_it_names()
    {
        // No earlier year is asked for, and both releases name one: only the newest, which is in use today, loads.
        const string older = "2024-02/a/RBCS_Taxonomy_Final_RY24.csv";
        _bench.Cms.Json(ProviderTaxonomySourceTests.Catalog, ProviderTaxonomySourceTests.CatalogOf(
            ProviderTaxonomySourceTests.Entry(Title.Replace("2025-01-02", "2024-02-01", StringComparison.Ordinal), "2024-02-20", ProviderTaxonomySourceTests.Csv(older)),
            ProviderTaxonomySourceTests.Entry(Title, "2026-09-28", ProviderTaxonomySourceTests.Csv(Path))));
        _bench.Cms.Csv("https://data.cms.gov/sites/default/files/" + older, Taxonomy());
        await _bench.SetAsync(new IngestionSettings { YearsBack = 0 });

        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Name));
        Assert.Equal("discovered", await _bench.StatusAsync("Medicare service groups 2024-02"));
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void The_copy_without_Level_I_rows_reads_the_same()
    {
        using var original = Opened(Taxonomy());
        var file = new MappedFile(original, Definition().Files[0], keepLevelOne: false, mayHoldLevelOne: true);
        var codes = file.Read().Select(r => r.Fields["code"].Value).ToList();
        Assert.Equal(["G2212", "G0463", "G0162"], codes);
        Assert.Equal(1, file.LevelOneRowsDropped);

        var copy = new MemoryStream();
        MappedFile.WriteFiltered([file], copy);
        using var filtered = Opened(copy.ToArray());
        Assert.Equal(codes, new MappedFile(filtered, Definition().Files[0], keepLevelOne: false, mayHoldLevelOne: true).Read().Select(r => r.Fields["code"].Value));
        Assert.Equal(new DateOnly(2025, 1, 1), file.ServiceDates(new LinkDates(2025, 1))!.Value.From);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_mark_the_mapping_does_not_know_and_a_missing_mark_are_refused()
    {
        using var marked = Opened(Taxonomy(latest: "Y"));
        var error = Assert.Throws<ContentException>(() => new MappedFile(marked, Definition().Files[0], false, true).Read().Count());
        Assert.Contains("RBCS_Latest_Assignment is neither 1 nor 0", error.Message, StringComparison.Ordinal);

        using var renamed = Opened(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Taxonomy()).Replace("RBCS_Latest_Assignment", "Current", StringComparison.Ordinal)));
        Assert.Throws<LayoutException>(() => new MappedFile(renamed, Definition().Files[0], false, true));
    }

    [Fact]
    [Trait("Req", "ING-20")]
    [Trait("Req", "CPT-09")]
    public void The_definition_cannot_drop_what_its_Level_I_rows_need()
    {
        var yaml = Repository.Source("service-groups");
        Assert.False(Definition().Terms.MayServeFile);
        Assert.Contains("amaLicense", Refused(yaml.Replace("levelOne: present", "levelOne: absent", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("where", Refused(yaml.Replace("others: [\"0\"]", "others: [\"1\"]", StringComparison.Ordinal)), StringComparison.Ordinal);

        static string Refused(string yaml) => Assert.Throws<InvalidDataException>(() => SourceDefinition.Read(yaml)).Message;
    }

    private static SourceArchive Opened(byte[] file) => new(new MemoryStream(file), plainName: "RBCS_Taxonomy_Final_RY26_20260731.csv");

    private static SourceDefinition Definition() => SourceDefinition.Read(Repository.Source("service-groups"));
}
