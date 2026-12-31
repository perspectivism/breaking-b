using System.Net;
using System.Text;
using System.Text.Json;
using BreakingB.Admin;
using BreakingB.Identity;
using BreakingB.Ingestion.Sources;
using BreakingB.Ingestion.Storage;
using Dapper;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Source location search (AI-15) through the Admin API, with a synthetic search reply from <see cref="RecordedFoundry"/>
/// and synthetic CMS pages from <see cref="FakeWeb"/>. Only the ambulance definition's link patterns are real.
/// </summary>
public sealed class SourceLocationApiTests : IAsyncLifetime
{
    private const string Path = "/api/v1/admin/sources/ambulance/location-search";
    private const string Elsewhere = "https://www.example.org/ambulance-files.html";
    private const string License = "https://www.cms.gov/license/ama?file=/files/zip/cy-2028-file.zip";
    private const string Located = "https://www.cms.gov/medicare/payment/fee-schedules/ambulance/located";

    private readonly FoundryApiFactory _api = new();
    private HttpClient _admin = null!;

    public async ValueTask InitializeAsync()
    {
        await _api.InitializeAsync();
        await SaveAsync(new AiSettings { Enabled = true, WebLookup = true, WebLookupTerms = LookupTerms.Id });
        _admin = _api.As("admin-one", Roles.Admin);
        _api.Web
            .Serve(License, () => Html("<p>Synthetic license agreement.</p>"))
            .Serve(Located, () => Html("<ul><li><a href=\"/files/zip/cy-2028-file.zip\">CY 2028 File (ZIP)</a></li></ul>"))
            .Page(Elsewhere, "A synthetic copy of CMS files.");
    }

    public async ValueTask DisposeAsync()
    {
        _admin.Dispose();
        await _api.DisposeAsync();
    }

    private static HttpResponseMessage Html(string main) =>
        new(HttpStatusCode.OK) { Content = new StringContent($"<html><body><main>{main}</main></body></html>", Encoding.UTF8, "text/html") };

    private async Task SaveAsync(AiSettings settings)
    {
        await using var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await Settings.SaveAsync(connection, AiSettings.Key, settings, "test-admin");
    }

    // What ingestion records when a dataset's landing pages stop listing its releases.
    private async Task MovedAsync()
    {
        await using var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title) VALUES ('ambulance', 'Ambulance fee schedule') ON CONFLICT DO NOTHING;
            INSERT INTO release.notice (kind, dataset_id, message) VALUES ('landing_page', 'ambulance', 'Synthetic: the page lists no releases.');
            """);
    }

    // The Sources screen offers the search only where the landing pages cannot be read.
    private async Task<JsonElement> PageProblemAsync() =>
        (await (await _admin.GetAsync("/api/v1/admin/sources", Http.Cancel)).JsonAsync()).GetProperty("sources").EnumerateArray()
            .Single(s => s.GetProperty("dataset").GetString() == "ambulance").GetProperty("pageProblem");

    [Fact]
    [Trait("Req", "AI-15")]
    [Trait("Req", "ING-16")]
    public async Task It_runs_only_for_a_dataset_whose_pages_moved_and_the_preview_sends_nothing()
    {
        var unmoved = await _admin.Post(Path, new { approved = false });
        Assert.Equal(HttpStatusCode.BadRequest, unmoved.StatusCode);
        Assert.Contains("nothing to search for", await unmoved.Content.ReadAsStringAsync(Http.Cancel));
        Assert.Equal(JsonValueKind.Null, (await PageProblemAsync()).ValueKind);

        // Its pages were read, so a paid search for a new one would find nothing.
        await using (var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO release.dataset (id, title) VALUES ('ambulance', 'Ambulance fee schedule') ON CONFLICT DO NOTHING;
                INSERT INTO release.notice (kind, dataset_id, message) VALUES ('landing_page', 'ambulance', 'Synthetic ' || @said);
                """,
                new { said = DefinitionStore.CorrectionUnchecked });
            Assert.StartsWith("Synthetic could not", (await PageProblemAsync()).GetString());
            Assert.Equal(HttpStatusCode.BadRequest, (await _admin.Post(Path, new { approved = false })).StatusCode);
            await connection.ExecuteAsync("DELETE FROM release.notice WHERE dataset_id = 'ambulance'");
        }

        await MovedAsync();
        Assert.Equal("Synthetic: the page lists no releases.", (await PageProblemAsync()).GetString());
        var preview = await (await _admin.Post(Path, new { approved = false })).JsonAsync();

        var title = Definitions.BuiltIn.Single(d => d.Dataset == "ambulance").Title;
        Assert.Equal(title, preview.GetProperty("sent").GetProperty("dataset").GetString());
        Assert.Equal(["dataset", "period"], preview.GetProperty("sent").EnumerateObject().Select(p => p.Name));
        Assert.Empty(_api.Foundry.Requests);
    }

    [Fact]
    [Trait("Req", "AI-15")]
    [Trait("Req", "AI-07")]
    [Trait("Req", "ING-02")]
    public async Task Candidates_off_the_allowlist_are_never_fetched_license_pages_are_held_and_a_listing_page_is_proposed()
    {
        await MovedAsync();
        _api.Foundry.Searched([Elsewhere, License, Located]);

        var found = await (await _admin.Post(Path, new { approved = true })).JsonAsync();

        var candidates = found.GetProperty("candidates").EnumerateArray().ToList();
        Assert.Equal(["rejected", "held", "proposed"], candidates.Select(c => c.GetProperty("status").GetString()));
        Assert.Equal(JsonValueKind.Null, candidates[0].GetProperty("url").ValueKind);
        Assert.DoesNotContain(Elsewhere, found.GetRawText());
        Assert.DoesNotContain(_api.Web.Fetched, a => a.StartsWith("https://www.example.org", StringComparison.Ordinal));
        Assert.Equal(Located, candidates[2].GetProperty("url").GetString());

        // The proposal waits for an Admin, as any Foundry proposal does.
        var proposal = candidates[2].GetProperty("proposal").GetString();
        var waiting = await (await _admin.GetAsync(new Uri("/api/v1/admin/mappings", UriKind.Relative), Http.Cancel)).Content.ReadAsStringAsync(Http.Cancel);
        Assert.Contains(proposal!, waiting, StringComparison.Ordinal);
        Assert.Contains(Located, waiting, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AI-15")]
    [Trait("Req", "AI-04")]
    public async Task It_needs_web_lookup_on()
    {
        await MovedAsync();
        await SaveAsync(new AiSettings { Enabled = true });

        var response = await _admin.Post(Path, new { approved = true });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("lookup_off", await response.Content.ReadAsStringAsync(Http.Cancel));
    }
}
