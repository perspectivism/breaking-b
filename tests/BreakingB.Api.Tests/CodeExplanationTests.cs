using System.Net;
using BreakingB.Admin;
using BreakingB.Ai;
using BreakingB.Identity;
using Dapper;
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
