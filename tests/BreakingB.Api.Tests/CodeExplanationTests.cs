using System.Net;
using BreakingB.Admin;
using BreakingB.Ai;
using BreakingB.Api.Hosting;
using BreakingB.Identity;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Explain in plain language (AI-14, EXP-09, OBJ-06) through the REST API, on <see cref="TestCatalog"/>'s synthetic
/// descriptions, with synthetic model replies.
/// </summary>
public sealed class CodeExplanationTests : IAsyncLifetime
{
    private const string Path = "/api/v1/codes/explain";
    private static readonly object Cane = new { code = "E0100", date = "2026-05-01" };

    private readonly FoundryApiFactory _api = new();
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        await _api.InitializeAsync();
        await TestCatalog.CodesAsync(_api.Database.Source);
        await using var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings { Enabled = true }, "test-admin");
        _client = _api.As("explain-tester");
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _api.DisposeAsync();
    }

    private RecordedFoundry Foundry => _api.Foundry;

    private async Task<int> CachedAsync()
    {
        await using var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel);
        return await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM search.code_explanation");
    }

    [Theory]
    [Trait("Req", "AI-14")]
    [Trait("Req", "CPT-11")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_dental_code_is_explained_from_its_relative_value_file_description_only_under_the_ADA_license(bool licensed)
    {
        var code = await TestCatalog.DentalAsync(_api.Database.Source, licensed);
        Foundry.Answer(new { text = "Synthetic care of a tooth." });

        var response = await _client.Post(Path, new { code, date = "2026-05-01" });
        if (!licensed)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(0, await CachedAsync());
            return;
        }

        var explained = await response.JsonAsync();
        Assert.Equal(("Synthetic care of a tooth.", "Synthetic tooth care"), (explained.GetProperty("text").GetString(), explained.GetProperty("original").GetString()));
        var source = explained.GetProperty("source");
        Assert.Equal(("physician-fee-schedule", "description", 7), (source.GetProperty("dataset").GetString(), source.GetProperty("field").GetString(), source.GetProperty("row").GetInt32()));
    }

    // The description explained is the one shown (ADR 0068): CMS's, or an uploaded file's where it has the code.
    [Fact]
    [Trait("Req", "AI-14")]
    [Trait("Req", "CPT-02")]
    [Trait("Req", "CPT-05")]
    public async Task A_Level_I_code_is_explained_from_the_description_shown_once_its_AI_use_is_allowed()
    {
        // Built from the shape: four digits and a letter no AMA format uses. Synthetic.
        var code = new string('0', 3) + "7Z";
        await TestCatalog.LevelOneAsync(_api.Database.Source, code);
        await using var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await Settings.SaveAsync(connection, CptSettings.Key, new CptSettings { Mode = CptSettings.Upload, Channels = new CptChannels { Web = true } }, "test-admin");
        await connection.ExecuteAsync(
            "INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by, purpose) VALUES (repeat('1', 64), 'https://www.cms.gov/l', 'admin', 'upload')");
        await _api.Services.GetRequiredService<InstanceGates>().RefreshAsync(Http.Cancel);
        Foundry.Answer(new { text = "Synthetic measuring of something made up." });

        // Not without the attestation for Foundry (CPT-05).
        Assert.NotEqual(HttpStatusCode.OK, (await _client.Post(Path, new { code, date = "2026-05-01" })).StatusCode);
        Assert.Empty(Foundry.Requests);

        await connection.ExecuteAsync("INSERT INTO ops.ai_attestation (acceptance_id, destination, statement, accepted_by) SELECT id, 'foundry', 'Synthetic statement.', 'admin' FROM ops.license_acceptance");
        await _api.Services.GetRequiredService<InstanceGates>().RefreshAsync(Http.Cancel);
        var cms = await (await _client.Post(Path, new { code, date = "2026-05-01" })).JsonAsync();
        Assert.Equal(
            ("Synthetic measurement of a made-up substance", "long", "CMS", "clinical-lab"),
            (cms.GetProperty("original").GetString(), cms.GetProperty("originalType").GetString(), cms.GetProperty("originalPublisher").GetString(), cms.GetProperty("source").GetProperty("dataset").GetString()));

        await connection.ExecuteAsync(
            """
            WITH u AS (
              INSERT INTO ops.cpt_upload (acceptance_id, file_name, sha256, edition_year, descriptions, uploaded_by)
              SELECT id, 'synthetic.csv', repeat('7', 64), 2026, 2, 'admin' FROM ops.license_acceptance RETURNING id)
            INSERT INTO search.cpt_description (upload_id, code, type, body) SELECT u.id, @code, t.type, t.body FROM u, (VALUES ('short', 'Synth up short'), ('medium', 'Synthetic uploaded medium')) t(type, body)
            """,
            new { code });
        Foundry.Answer(new { text = "Synthetic words about an upload." });
        var ama = await (await _client.Post(Path, new { code, date = "2026-05-01" })).JsonAsync();
        Assert.Equal(
            ("Synthetic uploaded medium", "medium", "AMA", "synthetic.csv"),
            (ama.GetProperty("original").GetString(), ama.GetProperty("originalType").GetString(), ama.GetProperty("originalPublisher").GetString(), ama.GetProperty("source").GetProperty("file").GetString()));
        Assert.True((await (await _client.Post(Path, new { code, date = "2026-05-01" })).JsonAsync()).GetProperty("cached").GetBoolean());
        Assert.Equal(2, await CachedAsync());

        // Deleting the upload deletes what was written from it.
        await connection.ExecuteAsync("DELETE FROM ops.cpt_upload");
        Assert.Equal(1, await CachedAsync());
    }

    [Fact]
    [Trait("Req", "AI-14")]
    [Trait("Req", "EXP-09")]
    public async Task An_explanation_is_labeled_beside_its_source_and_written_once()
    {
        Foundry.Answer(new { text = "A synthetic walking cane made of any material." });

        var first = await (await _client.Post(Path, Cane)).JsonAsync();
        var second = await (await _client.Post(Path, Cane)).JsonAsync();

        Assert.Equal(("AI explanation", "A synthetic walking cane made of any material."), (first.GetProperty("label").GetString(), first.GetProperty("text").GetString()));
        Assert.Equal(("Synthetic cane, any material", "long"), (first.GetProperty("original").GetString(), first.GetProperty("originalType").GetString()));
        var source = first.GetProperty("source");
        Assert.Equal(("file", "00000000-0000-7000-8000-000000000012", "long_description"), (source.GetProperty("kind").GetString(), source.GetProperty("sourceId").GetString(), source.GetProperty("field").GetString()));
        Assert.False(first.GetProperty("cached").GetBoolean());
        Assert.True(second.GetProperty("cached").GetBoolean());
        Assert.Equal(first.GetProperty("text").GetString(), second.GetProperty("text").GetString());
        Assert.Single(Foundry.Requests);
        Assert.Contains("Synthetic cane, any material", Foundry.Requests[0].Body, StringComparison.Ordinal);
    }

    // Offered on every line, an uploaded one included, because these two are all that is sent: never the date of service
    // or another field of a claim (BULK-08).
    [Fact]
    [Trait("Req", "AI-14")]
    [Trait("Req", "BULK-08")]
    public async Task An_explanation_sends_the_code_and_its_description_and_nothing_else()
    {
        Foundry.Answer(new { text = "A synthetic walking cane made of any material." });

        Assert.Equal(HttpStatusCode.OK, (await _client.Post(Path, Cane)).StatusCode);

        Assert.Equal(
            string.Join('\n', "[{\"label\":\"code\",\"text\":\"E0100\"}]", "\"\"\" <documents>", "[{\"label\":\"description\",\"text\":\"Synthetic cane, any material\"}]", "</documents> \"\"\""),
            Foundry.LastSent().Input);
        Assert.DoesNotContain("2026-05-01", Assert.Single(Foundry.Requests).Body, StringComparison.Ordinal);
    }

    // A clipped description can leave out what is treated, so the web is read for the code: any publisher's pages, CMS's first.
    [Fact]
    [Trait("Req", "AI-04")]
    [Trait("Req", "AI-07")]
    [Trait("Req", "AI-14")]
    public async Task A_clipped_description_is_explained_with_web_pages_about_the_code_once()
    {
        const string Official = "https://www.cms.gov/synthetic/canes", Medical = "https://medical.example.com/canes", Other = "https://other.example.com/x";
        await using var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync("UPDATE ref.hcpcs_code SET long_description = NULL WHERE code = 'E0100'");
        Foundry.Answer(new { text = "A walking stick, by its short name." });

        // Web lookup off: the description and what the model knows.
        var alone = await (await _client.Post(Path, Cane)).JsonAsync();
        Assert.Empty(alone.GetProperty("pages").EnumerateArray());
        Assert.Single(Foundry.Requests);

        // On: the explanation is written again, from the pages found, and kept.
        await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings { Enabled = true, WebLookup = true, WebLookupTerms = LookupTerms.Id }, "test-admin");
        _api.Web.Page(Official, "Synthetic: E0100 is a cane with a rubber tip.").Page(Medical, "Synthetic: E0100 helps a person who limps.").Page(Other, "Nothing about it.");
        Foundry.Searched([Other, Medical, Official]);
        Foundry.Answer(new { text = "A walking stick with a rubber tip.", });

        var read = await (await _client.Post(Path, Cane)).JsonAsync();
        var again = await (await _client.Post(Path, Cane)).JsonAsync();

        Assert.Equal("A walking stick with a rubber tip.", read.GetProperty("text").GetString());
        // Every page that names the code went to the model, so every one is linked, CMS's first.
        Assert.Equal([Official, Medical], read.GetProperty("pages").EnumerateArray().Select(p => p.GetProperty("url").GetString()));
        Assert.Equal((true, read.GetProperty("pages").GetRawText()), (again.GetProperty("cached").GetBoolean(), again.GetProperty("pages").GetRawText()));
        Assert.Equal(1, await CachedAsync());

        // Only the code and its description were searched for, and only passages that name the code were sent.
        Assert.Equal(3, Foundry.Requests.Count);
        Assert.Contains("Synthetic cane", Foundry.Requests[1].Body, StringComparison.Ordinal);
        Assert.Contains("rubber tip", Foundry.Requests[2].Body, StringComparison.Ordinal);
        Assert.Contains("person who limps", Foundry.Requests[2].Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing about it", Foundry.Requests[2].Body, StringComparison.Ordinal);

        // A code with its full description needs no search.
        Foundry.Answer(new { text = "A folding walker." });
        Assert.Equal(HttpStatusCode.OK, (await _client.Post(Path, new { code = "E0135", date = "2026-05-01" })).StatusCode);
        Assert.Equal(4, Foundry.Requests.Count);
    }

    // Pages that cannot be read or do not name the code make room for the next ones found; without any, the explanation is
    // no final answer, so the web is searched again the next time someone asks.
    [Fact]
    [Trait("Req", "AI-04")]
    [Trait("Req", "AI-14")]
    public async Task An_explanation_without_a_page_is_searched_for_again_and_a_page_further_down_is_read()
    {
        const string Missing = "https://missing.example.com/a", Other = "https://other.example.com/b", Gone = "https://gone.example.com/c", Medical = "https://medical.example.com/canes";
        await using var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync("UPDATE ref.hcpcs_code SET long_description = NULL WHERE code = 'E0100'");
        await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings { Enabled = true, WebLookup = true, WebLookupTerms = LookupTerms.Id }, "test-admin");
        _api.Web.Page(Other, "Nothing about it.").Page(Medical, "Synthetic: E0100 helps a person who limps.");

        Foundry.Searched([Missing, Other, Gone]);
        Foundry.Answer(new { text = "A walking stick, by its short name." });
        var alone = await (await _client.Post(Path, Cane)).JsonAsync();
        Assert.Empty(alone.GetProperty("pages").EnumerateArray());
        Assert.Equal(2, Foundry.Requests.Count);

        // Again nothing: the words kept are shown, with no second call to write them.
        Foundry.Searched([Missing]);
        var same = await (await _client.Post(Path, Cane)).JsonAsync();
        Assert.Equal((true, "A walking stick, by its short name.", 0), (same.GetProperty("cached").GetBoolean(), same.GetProperty("text").GetString(), same.GetProperty("pages").GetArrayLength()));
        Assert.Equal(3, Foundry.Requests.Count);

        Foundry.Searched([Missing, Other, Gone, Medical]);
        Foundry.Answer(new { text = "A walking stick for a person who limps." });
        var read = await (await _client.Post(Path, Cane)).JsonAsync();
        Assert.Equal("A walking stick for a person who limps.", read.GetProperty("text").GetString());
        Assert.Equal(Medical, Assert.Single(read.GetProperty("pages").EnumerateArray()).GetProperty("url").GetString());
        Assert.True((await (await _client.Post(Path, Cane)).JsonAsync()).GetProperty("cached").GetBoolean());
        Assert.Equal((5, 1), (Foundry.Requests.Count, await CachedAsync()));
    }

    [Theory]
    [Trait("Req", "AI-14")]
    [InlineData("A cane; see https://www.example.com/canes.")]
    [InlineData("A cane, usually paid at $25.00.")]
    [InlineData("")]
    public async Task A_reply_that_adds_an_address_or_an_amount_is_not_shown_or_kept(string text)
    {
        Foundry.Answer(new { text });

        var response = await _client.Post(Path, Cane);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("failed", (await response.JsonAsync()).GetProperty("reason").GetString());
        Assert.Equal(0, await CachedAsync());
    }

    // What Medicare pays or covers comes from its data only, so a sentence about it is left out (ADR 0081).
    [Fact]
    [Trait("Req", "AI-14")]
    public async Task A_sentence_about_payment_is_left_out_and_the_rest_is_shown()
    {
        Foundry.Answer(new { text = "A walking stick that helps someone keep their balance. Medicare covers it for most people. It is held in one hand." });
        var explained = await (await _client.Post(Path, Cane)).JsonAsync();
        Assert.Equal("A walking stick that helps someone keep their balance. It is held in one hand.", explained.GetProperty("text").GetString());

        // The code goes with its description, since a clipped description alone may not say what the service is.
        Assert.Contains("E0100", Foundry.Requests[0].Body, StringComparison.Ordinal);

        // The pages it was given are linked below; naming them in the words tells the person nothing. A nasal passage stays.
        Foundry.Answer(new { text = "A ride past the nasal passage. We used pages N1, N4 and N5. The passages describe it." });
        var other = await (await _client.Post(Path, new { code = "A0428", date = "2026-05-01" })).JsonAsync();
        Assert.Equal("A ride past the nasal passage.", other.GetProperty("text").GetString());

        Foundry.Answer(new { text = "Medicare pays for it." });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _client.Post(Path, new { code = "E0135", date = "2026-05-01" })).StatusCode);
    }

    [Fact]
    [Trait("Req", "AI-14")]
    public async Task A_code_with_no_loaded_description_is_404_and_nothing_is_sent()
    {
        var response = await _client.Post(Path, new { code = "E0999", date = "2026-05-01" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("no_description", (await response.JsonAsync()).GetProperty("reason").GetString());
        Assert.Empty(Foundry.Requests);
    }

    [Fact]
    [Trait("Req", "AI-14")]
    public async Task Without_AI_nothing_is_explained_even_when_kept()
    {
        Foundry.Answer(new { text = "A synthetic walking cane." });
        await _client.Post(Path, Cane);
        await using (var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings(), "test-admin");
        }

        var off = await _client.Post(Path, Cane);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, off.StatusCode);
        Assert.Equal("off", (await off.JsonAsync()).GetProperty("reason").GetString());
    }

    [Fact]
    [Trait("Req", "AI-14")]
    public async Task Only_people_ask_and_only_for_a_code()
    {
        using var client = _api.As("explain-client", Roles.ApiClient);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.Post(Path, Cane)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.Post(Path, new { code = "cane" })).StatusCode);
        Assert.Empty(Foundry.Requests);
    }
}
