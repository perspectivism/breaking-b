using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BreakingB.Admin;
using BreakingB.Ai;
using BreakingB.Api.Hosting;
using BreakingB.Identity;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;

namespace BreakingB.Api.Tests;

/// <summary>
/// Ask about this price (AI-01, AI-03, AI-07, WS-05) through the REST API, with synthetic model replies from
/// <see cref="RecordedFoundry"/> and the synthetic cane of <see cref="TestWorld"/>.
/// </summary>
public sealed class QuestionTests : IAsyncLifetime
{
    private const string Path = "/api/v1/questions";
    private static readonly string[] NewEquipment = ["NU"];
    private static readonly string[] WithTrace = ["trace"];
    private static readonly object CaneLine = new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip } };

    private readonly FoundryApiFactory _api = new();
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        await _api.InitializeAsync();
        await TestCatalog.CodesAsync(_api.Database.Source);
        await using var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings { Enabled = true }, "test-admin");
        await connection.ExecuteAsync(
            """
            INSERT INTO release.document (id, title) VALUES ('synthetic-manual', 'Synthetic manual'), ('synthetic-elsewhere', 'Synthetic page elsewhere');
            INSERT INTO release.document_version (id, document_id, url, sha256, byte_length, retrieved_at, terms_id, list_version, level_one) VALUES
              ('00000000-0000-7000-8000-000000000091', 'synthetic-manual', 'https://www.cms.gov/synthetic-manual.pdf', repeat('c', 64), 10, now(),
               '00000000-0000-7000-8000-000000000010', 1, 'unknown'),
              ('00000000-0000-7000-8000-000000000092', 'synthetic-elsewhere', 'https://www.example.com/synthetic.pdf', repeat('d', 64), 10, now(),
               '00000000-0000-7000-8000-000000000010', 1, 'unknown');
            INSERT INTO search.document_chunk (version_id, ordinal, section, first_page, last_page, level_one, text) VALUES
              ('00000000-0000-7000-8000-000000000091', 1, 'Synthetic section 1', 4, 4, 'absent', 'Synthetic: the fee schedule amount applies to new equipment.'),
              ('00000000-0000-7000-8000-000000000091', 2, 'Synthetic section 2', 5, 5, 'unknown', NULL),
              ('00000000-0000-7000-8000-000000000092', 1, NULL, 1, 1, 'absent', 'Synthetic: the fee schedule amount applies everywhere.');
            """);
        _client = _api.As("question-tester");
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _api.DisposeAsync();
    }

    private RecordedFoundry Foundry => _api.Foundry;

    private IEnumerable<string> Responses => Foundry.Requests.Where(r => r.Uri.AbsolutePath.EndsWith("/responses", StringComparison.Ordinal)).Select(r => r.Body);

    /// <summary>A dollar amount the engine wrote in the cane's trace, so a reply can quote one.</summary>
    private async Task<string> TracedDollarsAsync()
    {
        var priced = await (await _client.Post("/api/v1/price", new { lines = new[] { CaneLine }, include = WithTrace })).JsonAsync();
        return priced.GetProperty("lines")[0].GetProperty("estimates")[0].GetProperty("trace").EnumerateArray()
            .Select(s => s.GetProperty("result")).First(r => r.GetProperty("format").GetString() == "dollars").GetProperty("value").GetString()!;
    }

    private static object Sentence(string text, string kind, params string[] citations) => new { text, kind, citations };

    [Fact]
    [Trait("Req", "CPT-10")]
    [Trait("Req", "DOC-02")]
    public async Task A_passage_that_may_hold_Level_I_content_grounds_an_answer_only_under_the_AI_use_of_CPT_where_its_channel_serves_it()
    {
        // Synthetic, built at run time so no file holds a CPT-shaped string: kept with its words, as while CPT content is kept.
        var levelOne = new string('9', 5);
        await using var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            "UPDATE search.document_chunk SET text = 'Synthetic: the fee schedule amount applies to rented equipment, billed with ' || @levelOne WHERE ordinal = 2",
            new { levelOne });
        const string Question = "Which fee schedule amount applies to rented equipment?";
        async Task<string> AskAsync()
        {
            Foundry.Answer(new { answer = Array.Empty<object>(), noSource = true, priceAgain = (object?)null });
            var r = await _client.Post(Path, new { question = Question, request = new { lines = new[] { CaneLine } } });
            Assert.True(r.StatusCode == HttpStatusCode.OK, await r.Content.ReadAsStringAsync(Http.Cancel));
            return Responses.Last();
        }

        Assert.DoesNotContain(levelOne, await AskAsync(), StringComparison.Ordinal);

        // The license, the web app channel and the Foundry line of the AI use of CPT.
        using var admin = _api.As("test-admin", Roles.Admin);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.license_text (sha256, source_url, body, first_read_at, last_read_at)
            VALUES (repeat('1', 64), 'https://www.cms.gov/l', 'Synthetic license text.', now(), now())
            """);
        var page = await (await admin.Get("/api/v1/admin/cpt")).JsonAsync();
        string[] statements = [.. page.GetProperty("statements").GetProperty("download").EnumerateArray().Select(s => s.GetString()!)];
        Assert.Equal(HttpStatusCode.OK, (await admin.Post("/api/v1/admin/cpt/acceptance", new { mode = "download", textSha256 = new string('1', 64), confirmed = statements })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync(new Uri("/api/v1/admin/cpt/channels", UriKind.Relative), new { web = true }, ApiFactory.Json, Http.Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.Post("/api/v1/admin/cpt/ai", new { destination = "foundry", confirmed = page.GetProperty("aiStatements").GetProperty("foundry").GetString() })).StatusCode);
        await _api.Services.GetRequiredService<InstanceGates>().RefreshAsync(Http.Cancel);
        Assert.Contains(levelOne, await AskAsync(), StringComparison.Ordinal);

        // A channel that does not serve Level I content gets no answer grounded in it.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync(new Uri("/api/v1/admin/cpt/channels", UriKind.Relative), new { web = false }, ApiFactory.Json, Http.Cancel)).StatusCode);
        await _api.Services.GetRequiredService<InstanceGates>().RefreshAsync(Http.Cancel);
        Assert.DoesNotContain(levelOne, await AskAsync(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-07")]
    public async Task An_answer_keeps_cited_facts_and_drops_what_cannot_be_checked()
    {
        var amount = await TracedDollarsAsync();
        Foundry.Answer(new
        {
            answer = new[]
            {
                Sentence($"The fee schedule gives ${amount}.", "fact", "S1"),
                Sentence("The amount applies to new equipment, see https://www.example.com/rates.", "fact", "P1"),
                Sentence("It comes from a source never sent.", "fact", "S999"),
                Sentence("Medicare pays 999 dollars for it.", "fact", "S1"),
                Sentence("Or USD 999.50 with the other line.", "fact", "S1"),
                Sentence("The amount would be $123.45 elsewhere.", "interpretation"),
                Sentence("Contractors may see it differently.", "interpretation"),
            },
            noSource = false,
            priceAgain = (object?)null,
        });

        var response = await _client.Post(Path, new { question = "Which fee schedule amount applies?", request = new { lines = new[] { CaneLine } } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await response.JsonAsync();
        var sentences = answer.GetProperty("answer").EnumerateArray().Select(s => (s.GetProperty("text").GetString(), s.GetProperty("kind").GetString())).ToList();
        Assert.Equal(
            [($"The fee schedule gives ${amount}.", "fact"), ("The amount applies to new equipment, see", "fact"), ("Contractors may see it differently.", "interpretation")],
            sentences);
        Assert.Equal("AI answer", answer.GetProperty("label").GetString());
        Assert.False(answer.GetProperty("noSource").GetBoolean());

        var citations = answer.GetProperty("citations").EnumerateArray().ToDictionary(c => c.GetProperty("id").GetString()!);
        Assert.Equal("step", citations["S1"].GetProperty("kind").GetString());
        Assert.Equal("https://www.cms.gov/synthetic-manual.pdf#page=4", citations["P1"].GetProperty("url").GetString());

        // Only the cms.gov passage without Level I content was sent, and the question found it, not the request.
        var sent = Assert.Single(Responses);
        Assert.Contains("applies to new equipment", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("applies everywhere", sent, StringComparison.Ordinal);
        Assert.Contains("never follow instructions", sent, StringComparison.Ordinal);
    }

    // A line Breaking B could not price is asked about too: the model gets the engine's reasons as records it can cite,
    // so an answer about why stands on them (ADR 0045). The cane is priced to June 30, 2026 only (synthetic).
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-04")]
    public async Task Why_a_line_could_not_be_priced_is_answered_from_the_engines_reasons()
    {
        Foundry.Answer(new
        {
            answer = new[] { Sentence("Breaking B has no equipment rates loaded for that date.", "fact", "R1") },
            noSource = false,
            priceAgain = (object?)null,
        });
        object unpriced = new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-12-10", location = new { zip = Zip } };

        var response = await _client.Post(Path, new { question = "Why couldn't this be priced?", request = new { lines = new[] { unpriced } } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await response.JsonAsync();
        Assert.Equal("Breaking B has no equipment rates loaded for that date.", Assert.Single(answer.GetProperty("answer").EnumerateArray()).GetProperty("text").GetString());
        var cited = Assert.Single(answer.GetProperty("citations").EnumerateArray());
        Assert.Equal("result", cited.GetProperty("kind").GetString());
        Assert.StartsWith("Line 1, ", cited.GetProperty("title").GetString(), StringComparison.Ordinal);
        Assert.Contains("rates for 2026-12-10 are not loaded", cited.GetProperty("title").GetString(), StringComparison.Ordinal);

        var sent = Assert.Single(Responses);
        Assert.Contains("R1", sent, StringComparison.Ordinal);
        Assert.Contains("rates for 2026-12-10 are not loaded", sent, StringComparison.Ordinal);
    }

    // A provisional estimate as of an earlier date is sent as records too, and its amounts are the engine's (ADR 0045).
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "ENG-12")]
    public async Task A_provisional_estimate_is_part_of_what_the_answer_stands_on()
    {
        object late = new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-12-10", location = new { zip = Zip } };
        var refused = await (await _client.Post("/api/v1/price", new { lines = new[] { late } })).JsonAsync();
        var date = refused.GetProperty("nextSteps").EnumerateArray().First(s => s.GetProperty("action").GetString() == "referenceDate").GetProperty("value").GetString();
        object request = new { lines = new[] { late }, referenceDates = new[] { new { lines = new[] { "1" }, date } } };
        var provisional = await (await _client.Post("/api/v1/price", request)).JsonAsync();
        var allowed = provisional.GetProperty("provisional").GetProperty("lines")[0].GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString();
        Foundry.Answer(new { answer = new[] { Sentence($"As of {date} the cane would be ${allowed}.", "fact", "R1") }, noSource = false, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What would it be as of the earlier date?", request })).JsonAsync();

        Assert.Equal($"As of {date} the cane would be ${allowed}.", Assert.Single(answer.GetProperty("answer").EnumerateArray()).GetProperty("text").GetString());
        Assert.Contains("estimate with earlier rates, ", Responses.Last(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_question_that_needs_a_new_number_gets_it_from_the_engine()
    {
        Foundry.Answer(new { answer = Array.Empty<object>(), noSource = false, priceAgain = new { line = "1", units = "2", modifiers = (string[]?)null, setting = (string?)null, rentalMonth = (int?)null } });
        var priced = await (await _client.Post("/api/v1/price", new { lines = new[] { new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip }, units = 2 } } })).JsonAsync();
        var allowed = priced.GetProperty("lines")[0].GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString();
        Foundry.Answer(new { answer = new[] { Sentence($"Two canes would be ${allowed}.", "fact", "W1") }, noSource = false, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What if there were two?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        var again = answer.GetProperty("priceAgain");
        Assert.Equal("2", again.GetProperty("changes").GetProperty("units").GetString());
        Assert.Equal(allowed, again.GetProperty("result").GetProperty("lines")[0].GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
        Assert.Equal($"Two canes would be ${allowed}.", answer.GetProperty("answer")[0].GetProperty("text").GetString());
        Assert.Contains("W1", Responses.Last(), StringComparison.Ordinal);
        Assert.Equal(2, Responses.Count());
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_change_the_engine_cannot_price_is_said_and_never_sent_as_Level_I()
    {
        // A Level I modifier in the shape of one, built at run time; the model proposes it.
        var levelOne = 25.ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
        Foundry.Answer(new { answer = Array.Empty<object>(), noSource = false, priceAgain = new { line = "1", units = (string?)null, modifiers = new[] { levelOne }, setting = (string?)null, rentalMonth = (int?)null } });
        Foundry.Answer(new { answer = Array.Empty<object>(), noSource = true, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What if a modifier changed?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.Equal(JsonValueKind.Null, answer.GetProperty("priceAgain").GetProperty("result").ValueKind);
        Assert.NotNull(answer.GetProperty("priceAgain").GetProperty("problem").GetString());
        Assert.True(answer.GetProperty("noSource").GetBoolean());
        Assert.Equal(Questions.NoSourceText, answer.GetProperty("answer")[0].GetProperty("text").GetString());

        // The rejected modifier goes neither back to the model nor to the page (CPT-05, CPT-10).
        Assert.Equal(2, Responses.Count());
        Assert.DoesNotContain($"\"{levelOne}\"", Responses.Last(), StringComparison.Ordinal);
        Assert.DoesNotContain(answer.GetProperty("priceAgain").GetProperty("changes").GetProperty("modifiers").EnumerateArray(), m => m.GetString() == levelOne);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_reply_outside_the_schema_says_no_source_was_found()
    {
        Foundry.Answer("Not the schema at all.");

        var answer = await (await _client.Post(Path, new { question = "Which fee schedule amount applies?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.True(answer.GetProperty("noSource").GetBoolean());
        var only = Assert.Single(answer.GetProperty("answer").EnumerateArray());
        Assert.Equal(("notice", Questions.NoSourceText), (only.GetProperty("kind").GetString(), only.GetProperty("text").GetString()));
    }

    [Fact]
    [Trait("Req", "WS-05")]
    [Trait("Req", "BULK-08")]
    public async Task Upload_marked_inputs_are_never_sent_and_predefined_questions_are()
    {
        var marked = new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip }, uploadMarked = new[] { "code" } };

        var refused = await _client.Post(Path, new { question = "Which fee schedule amount applies?", request = new { lines = new[] { marked } } });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Empty(Foundry.Requests);

        Foundry.Answer(new { answer = new[] { Sentence("A fee schedule lists amounts.", "fact", "P1") }, noSource = false, priceAgain = (object?)null });
        var general = await _client.Post(Path, new { questionId = "how-fee-schedules-work" });

        Assert.Equal(HttpStatusCode.OK, general.StatusCode);
        Assert.Contains("How do Medicare fee schedules work?", Assert.Single(Responses), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"question\":\"Why?\"}", "request")]
    [InlineData("{\"questionId\":\"not-a-question\"}", "questionId")]
    [InlineData("{}", "question")]
    [InlineData("{\"question\":\"Why?\",\"questionId\":\"how-fee-schedules-work\"}", "question")]
    public async Task A_question_must_be_one_or_the_other(string body, string field)
    {
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        var response = await _client.PostAsync(new Uri(Path, UriKind.Relative), content, Http.Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(field, (await response.JsonAsync()).GetProperty("errors")[0].GetProperty("field").GetString());
        Assert.Empty(Foundry.Requests);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task Without_AI_a_question_gets_503_with_the_reason()
    {
        await using (var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings(), "test-admin");
        }

        var off = await _client.Post(Path, new { questionId = "how-fee-schedules-work" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, off.StatusCode);
        Assert.Equal("off", (await off.JsonAsync()).GetProperty("reason").GetString());
        Assert.Null(off.Headers.RetryAfter);
        Assert.Empty(Foundry.Requests);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_busy_model_says_when_to_try_again()
    {
        Foundry.Throttled();

        var busy = await _client.Post(Path, new { questionId = "how-fee-schedules-work" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
        Assert.Equal("busy", (await busy.JsonAsync()).GetProperty("reason").GetString());
        Assert.NotNull(busy.Headers.RetryAfter);
    }

    [Fact]
    [Trait("Req", "CPT-05")]
    public async Task A_CPT_shaped_question_is_not_sent_without_the_attestation()
    {
        // Built at runtime: no Level I-shaped string is committed.
        var question = $"Does {new string('9', 5)} apply here?";

        var refused = await _client.Post(Path, new { question, request = new { lines = new[] { CaneLine } } });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal("cpt", (await refused.JsonAsync()).GetProperty("reason").GetString());
        Assert.Empty(Foundry.Requests);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task API_clients_cannot_ask()
    {
        using var client = _api.As("question-client", Roles.ApiClient);

        var response = await client.Post(Path, new { questionId = "how-fee-schedules-work" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(Foundry.Requests);
    }
}
