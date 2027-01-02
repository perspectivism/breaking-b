using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BreakingB.Admin;
using BreakingB.Ai;
using BreakingB.Api.Hosting;
using BreakingB.Engine;
using BreakingB.Identity;
using BreakingB.Pricing;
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
    private static readonly string[] FirstPage = ["N1"];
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
            [($"Line 1: Amount for one unit: ${amount}.", "fact"), ("The amount applies to new equipment, see", "fact"), ("Contractors may see it differently.", "interpretation")],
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
        Assert.StartsWith("Line 1: ", cited.GetProperty("title").GetString(), StringComparison.Ordinal);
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

        Assert.StartsWith($"Line 1, estimate with earlier rates: Medicare allows ${allowed}:", Assert.Single(answer.GetProperty("answer").EnumerateArray()).GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Contains("estimate with earlier rates", Responses.Last(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_question_that_needs_a_new_number_gets_it_from_the_engine()
    {
        Foundry.Answer(new { answer = Array.Empty<object>(), noSource = false, priceAgain = new { lines = FirstLine, units = "2", modifiers = (string[]?)null, setting = (string?)null, rentalMonth = (int?)null } });
        var priced = await (await _client.Post("/api/v1/price", new { lines = new[] { new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip }, units = 2 } } })).JsonAsync();
        var allowed = priced.GetProperty("lines")[0].GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString();
        Foundry.Answer(new { answer = new[] { Sentence($"Two canes would be ${allowed}.", "fact", "W1") }, noSource = false, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What if there were two?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        var again = answer.GetProperty("priceAgain");
        Assert.Equal("2", again.GetProperty("changes").GetProperty("units").GetString());
        Assert.Equal(allowed, again.GetProperty("result").GetProperty("lines")[0].GetProperty("estimates")[0].GetProperty("amounts").GetProperty("allowed").GetProperty("value").GetString());
        Assert.StartsWith($"Line 1: Medicare allows $100.00 as entered and ${allowed} with 2 units", Assert.Single(Texts(answer)), StringComparison.Ordinal);
        Assert.Contains("W1", Responses.Last(), StringComparison.Ordinal);
        Assert.Equal(2, Responses.Count());
    }

    // Found with a real model: it had the new price, and the person read that no source was found. The engine's amounts answer
    // a question about an amount; one about a rule still needs its source.
    [Theory]
    [InlineData("What would it cost with 2 units?", false)]
    [InlineData("Is a second one covered?", true)]
    [Trait("Req", "AI-01")]
    public async Task A_new_price_answers_a_question_about_an_amount_whatever_the_model_makes_of_it(string question, bool noSource)
    {
        Foundry.Answer(new { answer = Array.Empty<object>(), noSource = false, priceAgain = new { lines = FirstLine, units = "2", modifiers = (string[]?)null, setting = (string?)null, rentalMonth = (int?)null } });
        Foundry.Answer(new { asksForRule = true, ruleStatedIn = Array.Empty<string>(), answer = Array.Empty<object>(), noSource = true, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question, request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.Equal(noSource, answer.GetProperty("noSource").GetBoolean());
        var said = Assert.Single(answer.GetProperty("answer").EnumerateArray());
        if (noSource)
        {
            Assert.StartsWith(Questions.NoSourceText, said.GetProperty("text").GetString(), StringComparison.Ordinal);
            return;
        }

        Assert.Matches(@"^Line 1: Medicare allows \$[0-9.,]+ as entered and \$[0-9.,]+ with 2 units, \$[0-9.,]+ more \(100\.0%\)\.$", said.GetProperty("text").GetString());
        Assert.Equal("fact", said.GetProperty("kind").GetString());
        Assert.Single(said.GetProperty("citations").EnumerateArray());
        Assert.False(answer.GetProperty("webSearched").GetBoolean());
    }

    // Found with a real model: "2 units come to $0.00 after the edit", with nothing on which edit. The reason comes from the
    // engine, once, whether the model leaves it out, gives it, or finds no answer at all.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "ENG-10")]
    public async Task A_line_priced_again_and_denied_says_what_denies_it()
    {
        const string Why = "Line 1: Medically unlikely edit: 11 units of E0100 on one line are more than the 10 allowed. Medicare denies every unit on the line";

        var left = await AskAsync(Sentence("11 units come to $0.00 after the edit.", "fact", "W1"));
        Assert.Equal(2, left.Count);
        Assert.StartsWith("Line 1: Medicare allows $100.00 as entered and $0.00 with 11 units", left[0].Text, StringComparison.Ordinal);
        Assert.StartsWith(Why, left[1].Text, StringComparison.Ordinal);
        Assert.Contains("why Medicare denies it", Responses.Last(), StringComparison.Ordinal);

        var given = await AskAsync(Sentence("Medicare denies all 11 units: the limit is 10 on one line.", "fact", left[1].Cites));
        Assert.Equal(2, given.Count);
        Assert.StartsWith("Line 1: Medicare allows $100.00 as entered and $0.00 with 11 units", given[0].Text, StringComparison.Ordinal);
        Assert.Equal("Medicare denies all 11 units: the limit is 10 on one line.", given[1].Text);

        var none = await AskAsync();
        Assert.Equal(2, none.Count);
        Assert.Matches(@"^Line 1: Medicare allows \$[0-9.,]+ as entered and \$0\.00 with 11 units", none[0].Text);
        Assert.StartsWith(Why, none[1].Text, StringComparison.Ordinal);

        async Task<List<(string Text, string Cites)>> AskAsync(params object[] says)
        {
            Foundry.Answer(new { answer = Array.Empty<object>(), noSource = false, priceAgain = new { lines = FirstLine, units = "11", modifiers = (string[]?)null, setting = (string?)null, rentalMonth = (int?)null } });
            Foundry.Answer(new { asksForPrice = true, asksForRule = false, answer = says, noSource = false, priceAgain = (object?)null });
            var answer = await (await _client.Post(Path, new { question = "how much do 11 units of line 1 cost", request = new { lines = new[] { CaneLine } } })).JsonAsync();
            Assert.False(answer.GetProperty("noSource").GetBoolean());
            return [.. answer.GetProperty("answer").EnumerateArray().Select(s => (s.GetProperty("text").GetString()!, s.GetProperty("citations")[0].GetString()!))];
        }
    }

    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "ENG-10")]
    public async Task A_denied_lines_price_says_what_denies_it()
    {
        object denied = new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip }, units = 11 };
        Foundry.Answer(new { asksForPrice = true, asksForRule = false, answer = Array.Empty<object>(), noSource = true, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What does Medicare pay for this?", request = new { lines = new[] { denied } } })).JsonAsync();

        var said = answer.GetProperty("answer").EnumerateArray().Select(s => s.GetProperty("text").GetString()!).ToList();
        Assert.Equal(2, said.Count);
        Assert.StartsWith("Line 1: Medicare allows $0.00", said[0], StringComparison.Ordinal);
        Assert.StartsWith("Line 1: Medically unlikely edit: 11 units", said[1], StringComparison.Ordinal);
    }

    private Task<System.Text.Json.JsonElement> SaysAsync(string question, params object[] lines) => SaysAsync(_client, question, lines);

    private static async Task<System.Text.Json.JsonElement> SaysAsync(HttpClient client, string question, params object[] lines) =>
        await (await client.Post(Path, new { question, request = new { lines } })).JsonAsync();

    private static List<string> Texts(System.Text.Json.JsonElement answer) => [.. answer.GetProperty("answer").EnumerateArray().Select(s => s.GetProperty("text").GetString()!)];

    private static object Again(string line, string? units = null, string[]? modifiers = null, string? setting = null) =>
        new { answer = Array.Empty<object>(), noSource = false, priceAgain = new { lines = new[] { line }, units, modifiers, setting, rentalMonth = (int?)null } };

    private static object NoAnswer(bool price, bool rule = false, bool? change = null) =>
        new { asksForPrice = price, asksForChange = change, asksForRule = rule, ruleStatedIn = Array.Empty<string>(), answer = Array.Empty<object>(), noSource = true, aboutMedicare = true, priceAgain = (object?)null };

    private static object CaneOn(string id, object? units = null, string? modifier = "NU") =>
        new { id, code = Cane, modifiers = modifier is null ? [] : new[] { modifier }, dateOfService = "2026-05-01", location = new { zip = Zip }, units = units ?? 1 };

    // Found with a real model: it called lines denied that Medicare pays. Breaking B's own checks answer, and nothing is sent.
    [Theory]
    [InlineData("What is wrong with this claim and what should I fix on each line before I send it?")]
    [InlineData("Is this claim ready to send?")]
    [InlineData("Are there any problems with line 2?")]
    [Trait("Req", "AI-01")]
    public async Task What_is_wrong_with_a_claim_is_answered_by_the_engines_checks(string question)
    {
        var fine = await SaysAsync(question, CaneOn("1"), CaneOn("2"));
        Assert.StartsWith("Breaking B found nothing to fix", Texts(fine)[0], StringComparison.Ordinal);
        Assert.Equal("Breaking B's answer", fine.GetProperty("label").GetString());

        var denied = Texts(await SaysAsync(question, CaneOn("1"), CaneOn("2", 11)));
        Assert.StartsWith("Line 2: Medically unlikely edit: 11 units", denied[0], StringComparison.Ordinal);
        Assert.DoesNotContain(denied, s => s.Contains("nothing to fix", StringComparison.Ordinal));

        var unpriced = Texts(await SaysAsync(question, CaneOn("1"), CaneOn("2", modifier: null)));
        Assert.StartsWith("Line 2: It has no price.", unpriced[0], StringComparison.Ordinal);
        Assert.Empty(Responses);
    }

    // Found with a real model: it said that Medicare pays all the patient does not, and gave one of two amounts.
    [Theory]
    [InlineData("What does the patient owe for each line and why?")]
    [InlineData("What is the patient's share of every line?")]
    [InlineData("How much does the patient have to pay, line by line?")]
    [Trait("Req", "AI-01")]
    public async Task What_the_patient_owes_for_each_line_is_the_engines(string question)
    {
        var said = Texts(await SaysAsync(question, CaneOn("1"), CaneOn("2", 11), CaneOn("3", modifier: null)));

        Assert.Equal("Line 1: The patient pays $20.00 once the yearly deductible is met, or $100.00 with none of it paid yet.", said[0]);
        Assert.Equal("Line 2: The patient pays $0.00.", said[1]);
        Assert.StartsWith("Line 3: No price.", said[2], StringComparison.Ordinal);
        Assert.StartsWith("The whole claim, adding up lines 1 and 2: The patient pays $20.00", said[3], StringComparison.Ordinal);
        Assert.Contains(said, s => s.StartsWith("Line 2: Medically unlikely edit:", StringComparison.Ordinal));
        Assert.Contains("Line 1: The patient pays any of the yearly deductible still open, then a coinsurance of 20% of the rest of what Medicare allows.", said);
        Assert.Contains("Medicare's own payment is cut by 2% (sequestration). The patient does not owe that cut.", said);
        Assert.Empty(Responses);
    }

    // The hospital and the clinician are each paid, and a part without a price is said beside the one that has it.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "PS-04")]
    public async Task What_the_patient_owes_says_to_whom()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForPayees);
        object Visited(string id, string code, string? ccn) => new { id, code, dateOfService = "2026-05-01", location = new { zip = Zip, ccn }, setting = "outpatientHospital" };

        var said = Texts(await SaysAsync("What does the patient owe for each line?", Visited("1", Mammogram, GeneralCcn), Visited("2", Visit, null)));

        Assert.Contains(said, s => s.StartsWith("Line 1: To the facility, the patient pays $", StringComparison.Ordinal));
        Assert.Contains(said, s => s.StartsWith("Line 1: To the clinician, the patient pays $", StringComparison.Ordinal));
        Assert.Contains(said, s => s.StartsWith("Line 2: To the facility, no price.", StringComparison.Ordinal));
        Assert.Empty(Responses);
    }

    // On a claim that is not assigned the limiting charge sets what the patient owes, the cut to Medicare's payment included:
    // the answer gave a coinsurance the amount does not come from, and said the patient does not owe the cut.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "ADJ-08")]
    public async Task What_the_patient_owes_on_a_claim_that_is_not_assigned_names_the_limiting_charge()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus with { Policy = With(ForQualifyingStatus.Policy, "pfs-nonparticipating", "pfs-limiting-charge") });
        object line = new { id = "1", code = PhysicianService, dateOfService = "2026-05-01", setting = "nonFacility", qpStatus = "notQp", location = new { zip = Zip } };

        var said = Texts(await (await _client.Post(Path, new { question = "What does the patient owe for each line and why?", request = new { lines = new[] { line, CaneOn("2") }, settings = new { participation = "nonAssigned" } } })).JsonAsync());

        Assert.Contains(said, s => s.StartsWith("Line 1: Not assigned: the patient can owe up to the limiting charge of $", StringComparison.Ordinal));
        Assert.DoesNotContain(said, s => s.StartsWith("Line 1", StringComparison.Ordinal) && s.Contains("coinsurance", StringComparison.Ordinal));
        Assert.Contains("Medicare's own payment is cut by 2% (sequestration). The patient's amount includes that cut for line 1, priced as not assigned.", said);

        // A supplier's line is priced as assigned all the same, and says that this is assumed.
        Assert.Contains("Line 2: Assumes the supplier or provider accepts assignment.", said);
        Assert.Empty(Responses);
    }

    // What the estimate says of the patient's amount goes with it: a denial that is expected, and a charge that is missing.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "ADJ-05")]
    public async Task What_the_patient_owes_says_what_would_change_it()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForDenialNotices);
        object With(string id, string modifier) => new { id, code = Cane, modifiers = new[] { "NU", modifier }, dateOfService = "2026-05-01", location = new { zip = Zip }, units = 1 };
        var said = Texts(await SaysAsync("What does the patient owe for each line?", CaneOn("1"), With("2", "GA"), With("3", "GY")));

        Assert.Contains(said, s => s.StartsWith("Line 2: Modifier GA says you expect Medicare to deny this line", StringComparison.Ordinal));
        Assert.Contains("Line 3: What the patient pays is not known. The patient owes your charge for this line. Enter the charge to see it here.", said);
        Assert.DoesNotContain(said, s => s.StartsWith("Lines 1, 2 and 3: The patient pays", StringComparison.Ordinal));
    }

    // A screening that became diagnostic has no deductible, and a hospital's copayment stops at the inpatient deductible.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "ADJ-06")]
    public async Task What_the_patient_owes_gives_the_share_the_amount_comes_from()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForScreening);
        var screening = Texts(await SaysAsync("What does the patient owe for each line?", new { id = "1", code = Timed, modifiers = ScreeningBecameDiagnostic, dateOfService = "2026-05-01", setting = "nonFacility", qpStatus = "notQp", location = new { zip = Zip } }));
        Assert.Contains("Line 1: The patient pays a coinsurance of 15% of what Medicare allows.", screening);

        _api.Services.GetRequiredService<Snapshots>().Use(ForPayees with
        {
            Policy = new Policy([.. ForPayees.Policy.Parameters.Select(p => p.Name == "opps-copayment-cap" ? p with { Value = 5m } : p)]),
        });
        var visit = Texts(await SaysAsync("What does the patient owe for each line?", new { id = "1", code = Visit, dateOfService = "2026-05-01", setting = "outpatientHospital", location = new { zip = Zip, ccn = GeneralCcn } }));
        Assert.Contains(visit, s => s.StartsWith("Line 1: To the facility, the patient pays any of the yearly deductible still open, then a coinsurance of ", StringComparison.Ordinal) && s.EndsWith(", held to Medicare's limit of $5.00 for the line.", StringComparison.Ordinal));
        Assert.Contains("Line 1: To the clinician, the patient pays a coinsurance of 20% of what Medicare allows.", visit);
        Assert.Empty(Responses);
    }

    // The clinician's part is denied and the hospital's is paid: whose claim the denial is on is said.
    [Theory]
    [InlineData("What does the patient owe for each line?")]
    [InlineData("What is wrong with this claim?")]
    [Trait("Req", "AI-01")]
    [Trait("Req", "PS-04")]
    public async Task A_denial_of_one_part_says_whose_claim_it_is_on(string question)
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForPayeesWithLimit);
        var said = Texts(await SaysAsync(question, new { id = "1", code = Visit, dateOfService = "2026-05-01", location = new { zip = Zip, ccn = GeneralCcn }, setting = "outpatientHospital", units = 2 }));
        Assert.Contains(said, s => s.Contains("On the clinician's claim: Medically unlikely edit:", StringComparison.Ordinal));
    }

    // With earlier rates accepted the lines have amounts, which these answers do not read: the model answers from both.
    [Theory]
    [InlineData("What does the patient owe for each line?")]
    [InlineData("Which modifiers does each line need?")]
    [InlineData("What is wrong with this claim?")]
    [Trait("Req", "AI-01")]
    [Trait("Req", "ENG-12")]
    public async Task A_claim_with_earlier_rates_is_not_answered_as_one_without_a_price(string question)
    {
        object late = new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-12-10", location = new { zip = Zip } };
        Foundry.Answer(NoAnswer(price: true));
        await _client.Post(Path, new { question, request = new { lines = new[] { late }, referenceDates = new[] { new { lines = FirstLine, date = "2026-06-30" } } } });
        Assert.Contains("estimate with earlier rates", Assert.Single(Responses), StringComparison.Ordinal);
    }

    // A question about another case, or about Medicare in general, was answered for the claim as entered.
    [Theory]
    [InlineData("Which modifiers does line 1 need as a rental?")]
    [InlineData("What modifier does line 1 need for a telehealth visit?")]
    [InlineData("Which modifiers does each line need in 2025?")]
    [InlineData("What modifiers does Medicare require on a claim for oxygen?")]
    [InlineData("What modifiers are required for a claim to be paid by a secondary payer?")]
    [InlineData("What modifiers should not be on this claim?")]
    [InlineData("Which modifiers do I need to remove from line 2?")]
    [InlineData("What mistakes on claims cause denials?")]
    [InlineData("What issues with claims does Medicare see most?")]
    [InlineData("What problems with a claim lead to a denial?")]
    [InlineData("What is wrong with the claim total?")]
    [InlineData("Is there a mistake in the estimate for the deductible?")]
    [InlineData("What does the patient cost Medicare for each line?")]
    [InlineData("What is the patient part of the deductible on each line?")]
    [InlineData("What does the patient owe for each line at a hospital?")]
    [Trait("Req", "AI-01")]
    public async Task A_question_about_another_case_goes_to_the_model(string question)
    {
        Foundry.Answer(NoAnswer(price: false));
        Foundry.Answer(NoAnswer(price: false));
        await SaysAsync(question, CaneOn("1"), CaneOn("2"));
        Assert.NotEmpty(Responses);
    }

    [Theory]
    [InlineData("What's the patient's share of each line?")]
    [InlineData("How much does the patient owe per line?")]
    [InlineData("What does the patient owe for each line of this claim?")]
    [InlineData("What does the patient owe on each line item?")]
    [InlineData("What are the patient's costs for each line?")]
    [InlineData("Tell me what the patient owes for each line.")]
    [InlineData("What does the patient owe for each line? Explain why.")]
    [InlineData("Patient responsibility for each line?")]
    [InlineData("What modifiers are missing on this claim?")]
    [InlineData("Do any lines need a modifier?")]
    [InlineData("Which modifiers does line 1 need?")]
    [InlineData("Which modifiers do I need to put on line 2, and why?")]
    [InlineData("What is wrong with lines 1 and 2?")]
    [InlineData("Is anything wrong here?")]
    [InlineData("Are there any errors on this claim that I should fix?")]
    [Trait("Req", "AI-01")]
    public async Task The_usual_ways_to_ask_need_no_model(string question)
    {
        Assert.NotEmpty(Texts(await SaysAsync(question, CaneOn("1"), CaneOn("2"))));
        Assert.Empty(Responses);
    }

    // The answer keeps to its length, and never ends on a heading with nothing under it.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task What_is_wrong_never_ends_on_a_heading()
    {
        var said = Texts(await SaysAsync("What is wrong with this claim?", [.. Enumerable.Range(1, 13).Select(i => CaneOn($"{i}", 10 + i))]));
        var rest = said.IndexOf("The estimate shows the rest on each line.");
        Assert.Equal(13, rest);
        Assert.StartsWith("Line 13:", said[rest - 1], StringComparison.Ordinal);
    }

    // With two modifiers that set the rate together, both are named.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task Modifiers_that_count_together_are_named_together()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForModifierSets);
        var said = Texts(await SaysAsync("Which modifiers does each line need?", new { id = "1", code = Grip, modifiers = CompetitiveNew, dateOfService = "2026-05-01", location = new { zip = Zip }, units = 1 }));
        Assert.StartsWith("Line 1: Has NU and KE. KE with NU is one of the choices the rate depends on", said[0], StringComparison.Ordinal);
    }

    private static readonly string[] CompetitiveNew = ["NU", "KE"];
    private static readonly string[] FirstLine = ["1"];
    private static readonly string[] ScreeningBecameDiagnostic = ["PT"];

    private static Policy With(Policy policy, params string[] names) => new([.. policy.Parameters, .. Policy.BuiltIn.Parameters.Where(p => names.Contains(p.Name))]);

    // Found with a real model: asked to take a modifier off, it named the same one again, and every line was listed as the
    // same. The words say what changes, and only what moves is listed.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "AI-01")]
    public async Task A_modifier_the_model_puts_back_is_still_taken_off(bool asEntered)
    {
        Foundry.Answer(Again("2", modifiers: asEntered ? NewEquipment : []));
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("What would this claim pay without the modifier on line 2?", CaneOn("1"), CaneOn("2"), CaneOn("3")));

        Assert.StartsWith("Line 2, without modifier NU: no price. Enter modifier", said[0], StringComparison.Ordinal);
        Assert.Equal("The other 2 lines stay the same.", said[1]);
        Assert.StartsWith("The whole claim with the change, adding up lines 1 and 3: Medicare allows $200.00", said[2], StringComparison.Ordinal);
        Assert.Equal(3, said.Count);
    }

    // What the model changes besides what the words name stands, and of a change that moves nothing only its line is listed.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_change_that_moves_nothing_lists_only_the_lines_changed()
    {
        Foundry.Answer(Again("2", setting: "facility"));
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("What would this claim pay if line 2 were given in a facility?", CaneOn("1"), CaneOn("2"), CaneOn("3")));

        Assert.StartsWith("Line 2: Medicare allows $100.00", said[0], StringComparison.Ordinal);
        Assert.Equal("The other 2 lines stay the same.", said[1]);
        Assert.DoesNotContain(said, s => s.StartsWith("Line 1:", StringComparison.Ordinal) || s.StartsWith("Line 3:", StringComparison.Ordinal));
    }

    // Found with a real model: it explained why Medicare allows less, where it allows the whole fee schedule amount.
    [Theory]
    [InlineData("Why does Medicare allow less than the fee schedule amount on line 2?")]
    [InlineData("Why is the allowed amount lower than the fee schedule for line 2?")]
    [Trait("Req", "AI-01")]
    public async Task An_amount_taken_for_less_than_it_is_gets_what_is_so(string question)
    {
        object billed = new { id = "2", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip }, charge = "120.00" };
        var answer = await SaysAsync(question, CaneOn("1"), billed);

        Assert.Equal(["Medicare does not allow less than the fee schedule amount for line 2: it allows all of it, $100.00.", "Only the charge, $120.00, is higher."], Texts(answer));
        Assert.Equal("Breaking B's answer", answer.GetProperty("label").GetString());
        Assert.Equal(["Medicare does not allow less than the fee schedule amount for line 2: it allows all of it, $100.00."], Texts(await SaysAsync(question, CaneOn("1"), CaneOn("2"))));
        Assert.Empty(Responses);

        // Where the charge is lower, Medicare does allow less, and what Medicare pays is another amount.
        Foundry.Answer(NoAnswer(price: false));
        await SaysAsync(question, CaneOn("1"), new { id = "2", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip }, charge = "40.00" });
        Assert.NotEmpty(Responses);
        Foundry.Answer(NoAnswer(price: false));
        await SaysAsync("Why does Medicare pay less than the fee schedule amount on line 2?", CaneOn("1"), CaneOn("2"));
        Assert.Equal(2, Responses.Count());
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_line_taken_for_zero_that_is_not_gets_its_amount()
    {
        var said = Assert.Single(Texts(await SaysAsync("Why does line 2 show $0?", CaneOn("1"), CaneOn("2"))));
        Assert.StartsWith("Line 2 is not $0.00. ", said, StringComparison.Ordinal);
        Assert.Contains("$100.00", said, StringComparison.Ordinal);
        Assert.Empty(Responses);
    }

    // Found with a real model: it explained the sequestration of an amount nobody asked about.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_charge_taken_for_the_estimate_is_called_the_charge()
    {
        object billed = new { id = "2", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip }, charge = "120.00" };
        var said = Texts(await SaysAsync("Why is the estimate for line 2 only $120?", CaneOn("1"), billed));
        Assert.Equal("$120.00 is the charge entered for line 2, not its estimate.", said[0]);
        Assert.Contains("$100.00", said[1], StringComparison.Ordinal);
        Assert.Equal("Medicare allows the fee schedule amount here because it is lower than the charge.", said[^1]);
        Assert.Empty(Responses);

        // An amount that is the line's own, or neither, is left to the model, which has the steps.
        Foundry.Answer(NoAnswer(price: false)).Answer(NoAnswer(price: false));
        await SaysAsync("Why is the estimate for line 2 only $100?", CaneOn("1"), billed);
        await SaysAsync("Why is the estimate for line 2 only $7?", CaneOn("1"), billed);
        Assert.Equal(2, Responses.Count());
    }

    // The rule for DMEPOS is not the rule for what a hospital gives: a model said yes.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task The_written_order_of_DMEPOS_is_not_asked_for_another_service()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForThreePayees);
        var said = Texts(await SaysAsync("Is a written order needed for line 2?", AtHospital("1", Visit), AtHospital("2", Packaged)));
        Assert.Equal("The written order Medicare requires for DMEPOS does not apply to line 2: Medicare does not pay it as DMEPOS here.", said[0]);
        Assert.Contains("diagnostic tests", said[1], StringComparison.Ordinal);
        Assert.Empty(Responses);
    }

    // Found with a real model: it gave the price, said it could not say how often, and that stood as the answer.
    [Theory]
    [InlineData("The new-cane timing rule is not stated here, so I cannot say how often the patient can get a new one from these materials alone.")]
    [InlineData("I can't tell how often that is.")]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task An_answer_that_says_it_has_none_is_looked_for(string admits)
    {
        const string Official = "https://www.cms.gov/synthetic/replacement";
        await WebLookupAsync(true);
        _api.Web.Page(Official, "Synthetic: a cane is replaced once every five years.");
        Foundry.Answer(new
        {
            asksForPrice = true,
            asksForRule = true,
            ruleStatedIn = WrittenAnswer,
            answer = new[] { Sentence("Medicare pays for this cane by its fee schedule.", "fact", "A1"), Sentence(admits, "interpretation") },
            noSource = false,
            aboutMedicare = true,
            priceAgain = (object?)null,
        });
        Foundry.Searched([Official]);
        Foundry.Answer(new { asksForPrice = true, asksForRule = true, ruleStatedIn = FirstPage, answer = new[] { Sentence("It is replaced once every five years.", "fact", "N1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });

        var answer = await SaysAsync("What does Medicare pay for this cane, and how often can the patient get a new one?", CaneOn("1"));

        Assert.True(answer.GetProperty("webSearched").GetBoolean());
        Assert.Contains("It is replaced once every five years.", Texts(answer));
        Assert.DoesNotContain(admits, Texts(answer));
    }

    // How often DMEPOS is replaced goes with every question, so that no search is needed for it.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task The_model_is_sent_how_often_DMEPOS_is_replaced()
    {
        Foundry.Answer(NoAnswer(price: false, rule: true));
        await SaysAsync("When can the patient get a new one?", CaneOn("1"));
        Assert.Contains("at least 5 years", Foundry.LastSent().Input, StringComparison.Ordinal);
    }

    // How an item is billed is not when it is covered: the policy is looked for, and without one the answer stands.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task A_coverage_question_answered_from_billing_rules_alone_looks_for_the_policy(bool policy)
    {
        const string Official = "https://www.cms.gov/synthetic/policy", Billing = "Medicare pays for DMEPOS only with a written order.", Covered = "A cane is covered when the patient cannot walk safely without it.";
        await WebLookupAsync(true);
        _api.Web.Page(Official, "Synthetic: coverage. " + Covered);
        Foundry.Answer(new { asksForPrice = false, asksForRule = true, ruleStatedIn = WrittenAnswer, answer = new[] { Sentence(Billing, "fact", "A1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });
        Foundry.Searched([Official]);
        Foundry.Answer(policy
            ? new { asksForPrice = false, asksForRule = true, ruleStatedIn = FirstPage, answer = new[] { Sentence(Covered, "fact", "N1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null }
            : NoAnswer(price: false, rule: true));

        var answer = await SaysAsync("What are Medicare's coverage rules for this cane, and what must the records show?", CaneOn("1"));

        Assert.True(answer.GetProperty("webSearched").GetBoolean());
        Assert.Equal([policy ? Covered : Billing], Texts(answer));
    }

    // Found with a real model: it said that a notice could make the patient pay for an item packaged into the hospital's
    // payment, and did not say that the doctor cannot be paid for it.
    [Theory]
    [InlineData("Why does line 2 show $0, and can the hospital bill the patient for it?", true, true, false)]
    [InlineData("Can we charge the patient for line 2?", true, true, false)]
    [InlineData("Can the doctor bill Medicare separately for the item on line 2?", false, false, true)]
    [InlineData("Why is line 2 not paid separately?", true, true, true)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "PS-04")]
    public async Task An_item_packaged_into_the_hospitals_payment_says_who_can_bill_for_it(string question, bool because, bool patient, bool doctor)
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForThreePayees);
        var answer = await SaysAsync(question, AtHospital("1", Visit), AtHospital("2", Packaged));

        var said = Texts(answer);
        Assert.Equal(because, said.Contains("Line 2 shows $0.00 because Medicare's payment to the hospital for line 1 already includes it."));
        Assert.Equal(patient, said.Contains("The hospital cannot bill the patient for it, and an Advance Beneficiary Notice does not change that."));
        Assert.Equal(doctor, said.Exists(s => s.Contains("Medicare pays only the hospital", StringComparison.Ordinal) && s.EndsWith("The doctor can bill only for their own professional service.", StringComparison.Ordinal)));
        Assert.Equal(!because, said[0].StartsWith("No. For items given to a hospital outpatient during the visit, Medicare pays only the hospital, and Medicare's payment to the hospital for line 1 already includes line 2.", StringComparison.Ordinal));
        Assert.NotEmpty(answer.GetProperty("citations").EnumerateArray());
        Assert.Equal("Breaking B's answer", answer.GetProperty("label").GetString());
        Assert.Empty(Responses);
    }

    // Two services paid beside it, none, or a question about the line that is paid.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "PS-04")]
    public async Task What_a_packaged_item_goes_with_is_read_from_the_claim()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForThreePayees);
        const string Question = "Why does line 3 show $0?";
        Assert.Contains("Line 3 shows $0.00 because Medicare's payment to the hospital for the other services on this claim already includes it.", Texts(await SaysAsync(Question, AtHospital("1", Visit), AtHospital("2", Visit), AtHospital("3", Packaged))));
        Assert.StartsWith("Line 1 shows $0.00 because Medicare never pays the hospital for it alone", Texts(await SaysAsync("Why does this show $0?", AtHospital("1", Packaged)))[0], StringComparison.Ordinal);
        Assert.Empty(Responses);

        Foundry.Answer(NoAnswer(price: false));
        await SaysAsync("Can the doctor bill Medicare separately for the service on line 1?", AtHospital("1", Visit), AtHospital("2", Packaged));
        Assert.NotEmpty(Responses);
    }

    [Theory]
    [InlineData("Can the surgical center bill the patient for line 2?", "The surgical center cannot bill the patient for it: it must accept Medicare's payment as payment in full.")]
    [InlineData("Can the surgeon bill Medicare for line 2?", "No. Medicare's payment to the surgical center for line 1 covers line 2. The doctor can bill only for their own professional service.")]
    [Trait("Req", "AI-01")]
    [Trait("Req", "PS-04")]
    public async Task An_item_packaged_into_a_surgical_centers_payment_says_who_can_bill_for_it(string question, string expected)
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForSurgeryCenters with
        {
            Codes = ForThreePayees.Codes,
            Asc = TestWorld.SurgeryCenterRates(),
        });
        object At(string id, string code) => new { id, code, dateOfService = "2026-05-01", location = new { zip = Zip }, setting = "asc" };

        Assert.Equal(expected, Texts(await SaysAsync(question, At("1", Visit), At("2", Packaged)))[^1]);
        Assert.Empty(Responses);
    }

    // Found with a real model: it said that an order is needed before delivery's claim, and not when.
    [Theory]
    [InlineData("2026-11-02", "Does Medicare require a written order from a doctor before delivering this cane?", "No. Line 1 is not on CMS's list of items that need a written order before delivery, in effect since October 28, 2026.")]
    [InlineData("2026-11-02", "Is a prescription needed for this?", "Medicare pays for DMEPOS only with a written order (a prescription) from the treating practitioner.")]
    [InlineData("2026-11-02", "Do we need a signed order before delivery?", "No. Line 1 is not on CMS's list of items that need a written order before delivery, in effect since October 28, 2026.")]
    [InlineData("2026-11-02", "Does the doctor have to sign an order before we deliver this?", "No. Line 1 is not on CMS's list of items that need a written order before delivery, in effect since October 28, 2026.")]
    [InlineData("2026-05-01", "Does Medicare require a written order before delivery?", "Medicare pays for DMEPOS only with a written order (a prescription) from the treating practitioner.")]
    [Trait("Req", "AI-01")]
    public async Task When_a_written_order_is_due_is_answered_from_the_rule_and_cmss_list(string date, string question, string first)
    {
        _api.Services.GetRequiredService<Snapshots>().Use(TestWorld.Complete);
        var answer = await SaysAsync(question, new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = date, location = new { zip = Zip } });

        var said = Texts(answer);
        Assert.Equal(first, said[0]);
        Assert.Contains(said, s => s.Contains("before it sends the claim", StringComparison.Ordinal));
        Assert.Contains("410.38", answer.GetProperty("citations").ToString(), StringComparison.Ordinal);
        Assert.Empty(Responses);
    }

    // What the order must say, or who signs it, is another rule.
    [Theory]
    [InlineData("Who can sign the written order that is required?")]
    [InlineData("What is the order of the lines I need?")]
    [Trait("Req", "AI-01")]
    public async Task A_question_about_something_else_than_when_an_order_is_due_is_left_to_the_model(string question)
    {
        Foundry.Answer(NoAnswer(price: false));
        await SaysAsync(question, CaneOn("1"));
        Assert.NotEmpty(Responses);
    }

    // How a page was read says nothing: that sentence goes, and what stands beside it stays.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_sentence_about_how_a_source_was_read_is_left_out()
    {
        Foundry.Answer(Says(false, false, Sentence("The fee schedule amount applies to new equipment. The same page was read by Breaking B and used to verify the code. Because the question asks about it, the cited rule applies.", "fact", "P1")));
        Assert.Equal(["The fee schedule amount applies to new equipment."], Texts(await SaysAsync("Which fee schedule amount applies to new equipment?", CaneOn("1"))));
    }

    // Found with a real model: a 2012 list of codes, kept as an attachment of a policy since retired, was the source.
    [Theory]
    [InlineData("https://downloads.cms.gov/medicare-coverage-database/lcd_attachments/1_1/synthetic.pdf", true)]
    [InlineData("https://www.cms.gov/medicare-coverage-database/view/article.aspx?articleid=1", false)]
    [InlineData("https://www.cms.gov/synthetic.pdf", false)]
    [Trait("Req", "AI-04")]
    public void An_attachment_of_the_coverage_database_is_known_by_its_address(string url, bool attachment) =>
        Assert.Equal(attachment, CoverageDatabase.Attachment(new Uri(url)));

    private static object AtHospital(string id, string code) =>
        new { id, code, dateOfService = "2026-05-01", location = new { zip = Zip, ccn = GeneralCcn }, setting = "outpatientHospital" };

    // A drug's rate is the same everywhere, so it adds to the others, as on the worksheet: such a claim had no total here.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "WS-09")]
    public async Task A_drug_counts_in_the_claims_total()
    {
        var said = Texts(await SaysAsync("What does the patient owe for each line?", CaneOn("1"), new { id = "2", code = TestWorld.Drug, dateOfService = "2026-07-15", units = 1, location = new { zip = Zip } }));

        Assert.Contains(said, s => s.StartsWith("The whole claim, adding up both lines: The patient pays $", StringComparison.Ordinal));
    }

    // What would be wrong with a change is not what is wrong now: it was answered for the claim as entered.
    [Theory]
    [InlineData("Would there be a problem with this claim if I billed 11 units?")]
    [InlineData("If I bill 11 units on line 1, is there anything wrong with the claim?")]
    [Trait("Req", "AI-01")]
    public async Task What_would_be_wrong_with_a_change_is_priced_again(string question)
    {
        Foundry.Answer(Again("1", units: "11"));
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync(question, CaneOn("1")));
        Assert.DoesNotContain(said, s => s.Contains("nothing to fix", StringComparison.Ordinal));
        Assert.Contains(said, s => s.StartsWith("Line 1: Medically unlikely edit: 11 units", StringComparison.Ordinal));
    }

    // Nor is a question about an amount, a date or another claim one about what is wrong with this one.
    [Theory]
    [InlineData("Is there an error in the deductible amount shown?")]
    [InlineData("What is the issue with the date of service?")]
    [InlineData("Why was there a problem with my last claim for this code?")]
    [Trait("Req", "AI-01")]
    public async Task A_question_about_something_else_is_not_answered_as_what_is_wrong(string question)
    {
        Foundry.Answer(NoAnswer(price: false));
        await SaysAsync(question, CaneOn("1"));
        Assert.NotEmpty(Responses);
    }

    // A line that a change leaves without a price was left out, and the claim called the same.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_change_that_leaves_a_line_without_a_price_says_so()
    {
        Foundry.Answer(Again("2", modifiers: []));
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("What would the claim pay without the modifier on line 2?", CaneOn("1"), CaneOn("2")));
        Assert.Contains(said, s => s.StartsWith("Line 2, without modifier NU: no price. Enter modifier", StringComparison.Ordinal));
        Assert.Contains("why it has no price", Responses.Last(), StringComparison.Ordinal);

        // Asked of the claim, the rest of it is the answer as well: what stays, and the new total without the line.
        Assert.Equal("The other line stays the same.", said[1]);
        Assert.StartsWith("The whole claim with the change, adding up line 1: Medicare allows $100.00", said[2], StringComparison.Ordinal);
        Assert.EndsWith("Line 2 is not in it.", said[2], StringComparison.Ordinal);
        Assert.Equal(3, said.Count);
    }

    // Found with a real model: given both, it said the amount as entered was the one with the change. What the change comes
    // to is Breaking B's to say, and the model keeps only what it says without an amount.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task What_a_change_comes_to_is_never_the_models_to_say()
    {
        const string Why = "A cane that nobody says is new, rented or used has no rate.";
        Foundry.Answer(Again("2", modifiers: []));
        Foundry.Answer(Changed("Without modifier NU on line 2, Medicare still allows $100.00 and the patient pays $20.00.", Why));
        var unpriced = Texts(await SaysAsync("What would this claim pay without the modifier on line 2?", CaneOn("1"), CaneOn("2")));
        Assert.StartsWith("Line 2, without modifier NU: no price. Enter modifier", unpriced[0], StringComparison.Ordinal);
        Assert.Contains(unpriced, s => s.StartsWith("The whole claim with the change, adding up line 1: Medicare allows $100.00", StringComparison.Ordinal));
        Assert.DoesNotContain(unpriced, s => s.Contains("still allows", StringComparison.Ordinal));
        Assert.Contains(Why, unpriced);

        // The same where the line keeps a price, and where the model does not call it a question about one.
        foreach (var asksForPrice in (bool[])[true, false])
        {
            Foundry.Answer(Again("2", units: "3"));
            Foundry.Answer(Changed("With 3 units, Medicare allows $100.00 for line 2.", Why, asksForPrice));
            var priced = Texts(await SaysAsync("What would happen to line 2 with 3 units?", CaneOn("1"), CaneOn("2")));
            Assert.StartsWith("Line 2: Medicare allows $100.00 as entered and $300.00 with 3 units", priced[0], StringComparison.Ordinal);
            Assert.DoesNotContain(priced, s => s.StartsWith("With 3 units", StringComparison.Ordinal));
            Assert.Contains(Why, priced);
        }

        static object Changed(string amount, string why, bool asksForPrice = true) =>
            new { asksForPrice, asksForChange = true, asksForRule = false, ruleStatedIn = Array.Empty<string>(), answer = new[] { Sentence(amount, "fact", "R2"), Sentence(why, "interpretation", "M1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null };
    }

    // Found with a real model: it named a written answer as the rule's source, cited only the limit of one day, and said that
    // nothing says how often. A rule counts as found where the answer cites it, and is looked for otherwise.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task A_rule_the_answer_does_not_cite_is_looked_for()
    {
        const string Official = "https://www.cms.gov/synthetic/replacement";
        await WebLookupAsync(true);
        _api.Web.Page(Official, "Synthetic: a cane is replaced once every five years.");
        Foundry.Answer(new
        {
            asksForPrice = true,
            asksForRule = true,
            ruleStatedIn = WrittenAnswer,
            answer = new[] { Sentence("Medicare allows $100.00 for this cane.", "fact", "R1"), Sentence("Nothing says how often, only that it is limited to 10 units a day.", "fact", "M1") },
            noSource = false,
            aboutMedicare = true,
            priceAgain = (object?)null,
        });
        Foundry.Searched([Official]);
        Foundry.Answer(new { asksForPrice = true, asksForRule = true, ruleStatedIn = FirstPage, answer = new[] { Sentence("It is replaced once every five years.", "fact", "N1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });

        var answer = await SaysAsync("What does Medicare pay for this cane, and how often can the patient get a new one?", CaneOn("1"));

        Assert.True(answer.GetProperty("webSearched").GetBoolean());
        var said = Texts(answer);
        Assert.StartsWith("Line 1: Medicare allows $100.00", said[0], StringComparison.Ordinal);
        Assert.Contains("It is replaced once every five years.", said);
        Assert.DoesNotContain(said, s => s.StartsWith("Nothing says", StringComparison.Ordinal));
    }

    // CMS sets a drug's price to a tenth of a cent: rounded to cents, the multiplication shown did not come out.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_price_of_less_than_a_cent_is_shown_whole()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(TestWorld.WithDrugCode(TestWorld.Drug, 0.788m));
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("Explain how every line was calculated, and what the whole claim comes to.", new { id = "1", code = TestWorld.Drug, dateOfService = "2026-07-15", units = 4, location = new { zip = Zip } }));
        Assert.EndsWith("It is priced from the Part B drug prices: amount for one unit $0.788 × units 4 = $3.15.", said[0], StringComparison.Ordinal);
    }

    // Found with a real model: it said the amounts stay the same and asked for no price. The words name the change.
    [Theory]
    [InlineData("What would the claim pay without the modifier on line 2?")]
    [InlineData("What does line 2 pay without the NU modifier?")]
    [InlineData("How much would line 2 pay without modifier NU?")]
    [Trait("Req", "AI-01")]
    public async Task A_change_the_model_does_not_ask_for_is_priced_from_the_words(string question)
    {
        Foundry.Answer(NoAnswer(price: true));
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync(question, CaneOn("1"), CaneOn("2")));
        Assert.Contains(said, s => s.StartsWith("Line 2, without modifier NU: no price. Enter modifier", StringComparison.Ordinal));
        Assert.Equal(2, Responses.Count());
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task Units_the_model_does_not_price_are_read_from_the_words()
    {
        Foundry.Answer(NoAnswer(price: true));
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("What would line 2 pay with 3 units?", CaneOn("1"), CaneOn("2")));
        Assert.StartsWith("Line 2: Medicare allows $100.00 as entered and $300.00 with 3 units", said[0], StringComparison.Ordinal);
    }

    // Two lines have the modifier: the model is asked which, and without an answer no amount passes for the changed claim's.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_change_with_no_line_is_asked_for_once_more_and_never_guessed()
    {
        Foundry.Answer(NoAnswer(price: true));
        Foundry.Answer(NoAnswer(price: true));
        var said = Assert.Single(Texts(await SaysAsync("What would the claim pay without the modifier?", CaneOn("1"), CaneOn("2"))));
        Assert.StartsWith("Breaking B could not tell which line or modifier to change.", said, StringComparison.Ordinal);
        Assert.Contains("nothing you are given says what the claim comes to with it", Responses.Last(), StringComparison.Ordinal);

        // The model says itself that the question is about a change, and did not name it.
        Foundry.Answer(NoAnswer(price: true, change: true));
        Foundry.Answer(Again("1", modifiers: NewEquipment));
        Foundry.Answer(NoAnswer(price: true));
        Assert.StartsWith("Line 1, with modifier NU: Medicare allows $100.00", Texts(await SaysAsync("What would it pay as a new item instead, with a modifier?", CaneOn("1", modifier: null)))[0], StringComparison.Ordinal);
    }

    // Units the line already has are no change, and cost no second request.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task Units_as_entered_are_no_change()
    {
        Foundry.Answer(NoAnswer(price: true));
        await SaysAsync("What does Medicare pay for line 1 with 2 units?", CaneOn("1", units: 2), CaneOn("2"));
        Assert.Single(Responses);
    }

    // The same model opened with "all 12 lines use the physician fee schedule". The rest of what it says stands.
    [Theory]
    [InlineData("All 2 lines are priced from the physician fee schedule.", false)]
    [InlineData("Line 1 is paid under the clinical laboratory fee schedule.", false)]
    [InlineData("Both lines are priced from the physician fee schedule.", false)]
    [InlineData("Line 1 is paid under the DMEPOS fee schedule.", true)]
    [InlineData("Line 1 has no physician fee schedule amount.", true)]
    [InlineData("Line 1 is outside the physician fee schedule.", true)]
    [InlineData("Line 1 is a cane, and no drug price applies to it.", true)]
    [InlineData("Line 1 is a cane under the DMEPOS fee schedule; all the physician lines are paid under the physician fee schedule.", true)]
    [InlineData("Line 1 is priced from the DMEPOS fee schedule, while line 2 is under the physician fee schedule.", false)]
    [InlineData("Line 1 is paid under the DMEPOS fee schedule and line 2 under the DMEPOS fee schedule too.", true)]
    [InlineData("Line 1 is the training and line 2 is the cane, priced from the physician fee schedule.", true)]
    [InlineData("Line 1 is not paid under the physician fee schedule.", true)]
    [InlineData("The second line is priced from the physician fee schedule.", false)]
    [InlineData("Line 2 is paid under OPPS.", false)]
    [InlineData("Lines 1 and 2 are priced from the physician fee schedule.", false)]
    [InlineData("Line 1 is paid under the MPFS.", false)]
    [InlineData("Line 2 is equipment; all the physician lines are paid under the physician fee schedule.", true)]
    [Trait("Req", "AI-01")]
    public async Task A_line_is_put_under_no_fee_schedule_it_is_not_priced_from(string sentence, bool kept)
    {
        Foundry.Answer(new { asksForPrice = false, asksForRule = false, answer = new[] { Sentence(sentence + " Line 1 is a cane.", "fact", "R1", "S1") }, noSource = false, priceAgain = (object?)null });
        var said = string.Join(' ', Texts(await SaysAsync("Which fee schedule is used here?", CaneOn("1"), CaneOn("2"))));
        Assert.Equal(kept, said.Contains(sentence, StringComparison.Ordinal));
        Assert.Contains("Line 1 is a cane.", said, StringComparison.Ordinal);
    }

    // "The procedure" names nothing to a search engine.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_search_names_the_service_the_question_points_at()
    {
        const string Official = "https://www.cms.gov/synthetic/replacement";
        await WebLookupAsync(true);
        _api.Web.Page(Official, "Synthetic: a cane is replaced once every five years.");
        Foundry.Answer(NoAnswer(price: false, rule: true));
        Foundry.Searched([Official]);
        Foundry.Answer(NoAnswer(price: false, rule: true));
        await SaysAsync("How often can the procedure be billed in a year?", CaneOn("1"));
        Assert.Contains(Responses, r => r.Contains("The service is E0100: Synthetic cane", StringComparison.Ordinal) && r.Contains("web_search", StringComparison.Ordinal));
    }

    // Two units as both sides are 150 percent of one side only where Medicare's amount is for one side (bilateral indicator 1);
    // under indicator 2 it is for both.
    [Theory]
    [InlineData("1", "150 percent of the amount for one side, not 2 times it")]
    [InlineData("2", "so it pays that amount once, not 2 times")]
    [Trait("Req", "AI-01")]
    [Trait("Req", "PS-01")]
    public async Task Units_paid_as_both_sides_say_how(string indicator, string expected)
    {
        _api.Services.GetRequiredService<Snapshots>().Use(Sided(indicator));
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("What does Medicare pay for this?", new { id = "1", code = PhysicianService, units = 2, dateOfService = "2026-05-01", setting = "nonFacility", qpStatus = "notQp", location = new { zip = Zip } }));
        Assert.Contains(said, s => s.StartsWith("Line 1: Medicare pays the 2 units as both sides of the body:", StringComparison.Ordinal) && s.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("How many times can this be billed on the same date of service?")]
    [InlineData("How often can I bill this per date of service?")]
    [InlineData("What is the frequency limit per day for this code?")]
    [InlineData("What is the daily frequency limit?")]
    [Trait("Req", "AI-01")]
    public async Task How_often_on_one_day_is_answered_from_the_unit_limit(string question)
    {
        string[] limit = ["M1"];
        Foundry.Answer(new { asksForPrice = false, asksForRule = true, ruleStatedIn = limit, answer = new[] { Sentence("Medicare allows at most 10 units of it on one line.", "fact", "M1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });
        Assert.Equal("Medicare allows at most 10 units of it on one line.", Assert.Single(Texts(await SaysAsync(question, CaneOn("1")))));
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_limit_told_from_the_rule_alone_is_no_contradiction()
    {
        Foundry.Answer(new { asksForPrice = false, asksForRule = false, answer = new[] { Sentence("11 units is more than the limit of 10 units on one line.", "fact", "M1") }, noSource = false, priceAgain = (object?)null });
        Assert.Contains(Texts(await SaysAsync("Can I bill 11 units of this?", CaneOn("1"))), s => s.StartsWith("11 units is more than the limit", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task Every_line_keeps_what_is_said_of_the_whole_claim()
    {
        const string question = "Explain how much every line pays and the claim total.";
        Foundry.Answer(NoAnswer(price: true));
        await SaysAsync(question, CaneOn("1"), CaneOn("2"), CaneOn("3"));
        var claim = Regex.Match(Responses.Last(), @"(R\d+)[^R]{1,40}line[^R]{1,40}the whole claim, amounts").Groups[1].Value;

        Foundry.Answer(new
        {
            asksForPrice = true,
            asksForRule = false,
            answer = new[] { Sentence("Line 1 is the fee schedule amount for a new cane, $100.00.", "fact", "S1", "R1"), Sentence("Together the claim comes to $300.00.", "fact", claim) },
            noSource = false,
            priceAgain = (object?)null,
        });
        var said = Texts(await SaysAsync(question, CaneOn("1"), CaneOn("2"), CaneOn("3")));

        // The estimate's own sentence for each line and for the claim, whatever the model made of them; the total first, as asked.
        Assert.StartsWith("The whole claim, adding up all 3 lines: Medicare allows $300.00", said[0], StringComparison.Ordinal);
        Assert.All([1, 2, 3], n => Assert.StartsWith($"Line {n}: Medicare allows $100.00", said[n], StringComparison.Ordinal));
        Assert.DoesNotContain(said, s => s.StartsWith("Together", StringComparison.Ordinal));
    }

    // Found with a real model: its one sentence cited line 1's record and the claim's, took line 1's place, and the total was
    // told inside it. How a line is calculated is written from the engine's steps.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-03")]
    public async Task How_every_line_is_calculated_is_told_from_the_steps()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(Sided("1"));
        object service = new { id = "1", code = PhysicianService, units = 2, dateOfService = "2026-05-01", setting = "nonFacility", qpStatus = "notQp", location = new { zip = Zip } };
        object second = new { id = "2", code = PhysicianService, dateOfService = "2026-05-02", setting = "nonFacility", qpStatus = "notQp", location = new { zip = Zip } };
        Foundry.Answer(new { asksForPrice = true, asksForRule = false, answer = new[] { Sentence("Line 1 comes to $90.00 and the whole claim to $150.00.", "fact", "R1", "S1") }, noSource = false, priceAgain = (object?)null });

        const string question = "Explain how every line was calculated, and what the whole claim comes to.";
        var said = Texts(await SaysAsync(question, service, second));

        Assert.StartsWith("Line 1: Medicare allows $90.00", said[0], StringComparison.Ordinal);
        Assert.EndsWith("It is priced from the physician fee schedule: amount for one side $60.00 × bilateral share 150% = $90.00.", said[0], StringComparison.Ordinal);
        Assert.EndsWith("It is priced from the physician fee schedule.", said[1], StringComparison.Ordinal);
        Assert.StartsWith("The whole claim, adding up both lines: Medicare allows $150.00", said[2], StringComparison.Ordinal);
        Assert.Contains(said, s => s.StartsWith("Medicare's own payment is cut by 2% (sequestration).", StringComparison.Ordinal) && s.EndsWith("so the two shares add up to less than what Medicare allows.", StringComparison.Ordinal));
        Assert.Contains("Show the math, under each line, has every step.", said);
        Assert.StartsWith("Line 1: Medicare pays the 2 units as both sides of the body:", said[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(said, s => s.StartsWith("Line 1 comes to", StringComparison.Ordinal));

        _api.Services.GetRequiredService<Snapshots>().Use(TestWorld.Snapshot);
        object canes = new { id = "1", code = Cane, modifiers = NewEquipment, units = 3, charge = "250.00", dateOfService = "2026-05-01", location = new { zip = Zip } };
        Foundry.Answer(NoAnswer(price: true));
        Assert.EndsWith(
            "It is priced from the DMEPOS fee schedule: amount for one unit $100.00 × units 3 = $300.00; the lesser of fee schedule amount $300.00 and charge $250.00 = $250.00.",
            Texts(await SaysAsync(question, canes))[0], StringComparison.Ordinal);
    }

    // With the clinician's status open, the two rates share their steps and not their amounts.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_step_with_an_open_answer_names_no_amount_it_cannot_know()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        object service = new { id = "1", code = PhysicianService, units = 2, dateOfService = "2026-05-01", setting = "nonFacility", location = new { zip = Zip } };
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("Explain how every line was calculated.", service));
        Assert.EndsWith("It is priced from the physician fee schedule: amount for one unit × units 2.", said[0], StringComparison.Ordinal);
    }

    // A question about a code that is not on the claim, a limit, the price of one unit, or another line than the one asked
    // for changes nothing: the claim was priced with its words' number.
    [Theory]
    [InlineData("How much would Medicare pay for 2 units of A4253?", null)]
    [InlineData("What would Medicare pay for A4253 without the NU modifier?", null)]
    [InlineData("Why would line 1 pay only $100 when the limit is 2 units?", null)]
    [InlineData("What is the price per 1 unit?", null)]
    [InlineData("Is this amount for 1 unit or for all 3?", null)]
    [InlineData("Would Medicare pay per 15 units?", null)]
    [InlineData("What would line 2 pay with 2 units?", "1")]
    [Trait("Req", "AI-01")]
    public async Task Words_that_ask_for_no_change_of_this_claim_change_nothing(string question, string? line)
    {
        Foundry.Answer(NoAnswer(price: true, change: false));
        var answer = await (await _client.Post(Path, new { question, line, request = new { lines = new[] { CaneOn("1", units: 3) } } })).JsonAsync();
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("priceAgain").ValueKind);
        Assert.Single(Responses);
    }

    // Of two modifiers, "the modifier" is either: the model is asked, and nobody guesses that both go.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task The_modifier_of_a_line_with_two_is_asked_for()
    {
        object two = new { id = "1", code = Cane, modifiers = new[] { "NU", "GA" }, dateOfService = "2026-05-01", location = new { zip = Zip } };
        _api.Services.GetRequiredService<Snapshots>().Use(ForDenialNotices);
        Foundry.Answer(NoAnswer(price: true));
        Foundry.Answer(NoAnswer(price: true));
        Assert.StartsWith("Breaking B could not tell which line or modifier to change.", Assert.Single(Texts(await SaysAsync("What would line 1 pay without the modifier?", two))), StringComparison.Ordinal);

        Foundry.Answer(NoAnswer(price: true));
        Foundry.Answer(NoAnswer(price: true));
        var answer = await SaysAsync("WHAT WOULD LINE 1 PAY WITHOUT THE GA MODIFIER ON IT?", two);
        Assert.Equal("NU", Assert.Single(answer.GetProperty("priceAgain").GetProperty("changes").GetProperty("modifiers").EnumerateArray()).GetString());
    }

    // The change was priced: that the claim's only line has no price with it is the answer, and the amounts as entered are not.
    [Theory]
    [InlineData("Can line 1 be billed without a modifier?")]
    [InlineData("What would line 1 pay without the modifier?")]
    [Trait("Req", "AI-01")]
    public async Task A_change_that_leaves_the_only_line_without_a_price_is_the_answer(string question)
    {
        Foundry.Answer(NoAnswer(price: true));
        Foundry.Answer(NoAnswer(price: true));
        var said = Assert.Single(Texts(await SaysAsync(question, CaneOn("1", units: 3))));
        Assert.StartsWith("Line 1, without modifier NU: no price. Enter modifier NU (new)", said, StringComparison.Ordinal);
    }

    // The units of another line are no sign that none are changed, and amounts as entered never pass for the changed claim's.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_change_that_was_not_priced_says_the_amounts_are_as_entered()
    {
        Foundry.Answer(NoAnswer(price: true));
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("What would the claim pay if the first line had 1 unit?", CaneOn("1", units: 3), CaneOn("2")));
        Assert.Equal(2, Responses.Count());
        Assert.Equal("These amounts are for the claim as entered.", said[0]);

        Foundry.Answer(NoAnswer(price: true, change: true));
        Foundry.Answer(NoAnswer(price: true, change: true));
        said = Texts(await SaysAsync("What would the claim pay with two units on the first line?", CaneOn("1"), CaneOn("2")));
        Assert.Equal("These amounts are for the claim as entered.", said[0]);
    }

    // The first reply was paid for and answers: it stands where the second cannot be had.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_second_request_that_fails_loses_no_first_answer()
    {
        Foundry.Answer(new { asksForPrice = false, asksForRule = false, asksForChange = true, answer = new[] { Sentence("Line 1 is a cane.", "fact", "L1") }, noSource = false, priceAgain = (object?)null });
        Foundry.Throttled();
        Assert.Equal("Line 1 is a cane.", Assert.Single(Texts(await SaysAsync("What would this be as another item?", CaneOn("1")))));
    }

    // A rule from one contractor's page says whose it is, and a page's evidence is no rule.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task A_local_rule_says_it_is_one_contractors()
    {
        const string Local = "https://www.cms.gov/medicare-coverage-database/view/lcd.aspx?LCDId=1";
        await WebLookupAsync(true);
        _api.Web.Page(Local, """
            Synthetic menu
            Contractor Information
            Summary of Evidence
            Contractor Information
            Frequency limitation: a cane is covered once per rolling 12 months.
            Summary of Evidence
            Synthetic: a society recommends a cane often, at a frequency of twice a year.
            License Agreements
            Synthetic: a cane license, one per year.
            """);

        // Its pages are read only while both licenses that setup asks for are accepted (ADR 0088).
        Foundry.Answer(NoAnswer(price: false, rule: true));
        Foundry.Searched([Local]);
        await SaysAsync("How often is this covered?", CaneOn("1"));
        Assert.DoesNotContain("rolling 12 months", Responses.Last(), StringComparison.Ordinal);
        await using (var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await Settings.SaveAsync(connection, CptSettings.Key, new CptSettings { Mode = CptSettings.Download }, "test-admin");
            await connection.ExecuteAsync(
                """
                INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES
                  ('ama', 'download', repeat('1', 64), 'https://www.cms.gov/l', 'admin'), ('ada', 'use', @Sha256, 'x', 'admin')
                """,
                new { DentalNotice.Sha256 });
        }

        Foundry.Answer(NoAnswer(price: false, rule: true));
        Foundry.Searched([Local]);
        Foundry.Answer(new { asksForPrice = false, asksForRule = true, ruleStatedIn = FirstPage, answer = new[] { Sentence("A cane is covered once in any 12 months in a row.", "fact", "N1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });
        var said = Texts(await SaysAsync("How often is this covered?", CaneOn("1")));
        Assert.Equal("A cane is covered once in any 12 months in a row.", said[0]);
        Assert.StartsWith("This rule is one Medicare contractor's, for the states it serves.", said[1], StringComparison.Ordinal);
        Assert.Contains("rolling 12 months", Responses.Last(), StringComparison.Ordinal);
        Assert.DoesNotContain("a society recommends", Responses.Last(), StringComparison.Ordinal);
        Assert.DoesNotContain("a cane license", Responses.Last(), StringComparison.Ordinal);
    }

    // Laid out as CMS's pages are, read 2027-01-02: an article names its bill types and revenue codes twice in the menu and
    // twice below, and its rules come before, between and after them. Synthetic text.
    private static string CoveragePage(string revised = "01/01/2026", string ends = "N/A", string retired = "N/A") => string.Join('\n',
        "Contents", "Contractor Information", "Article Text", "Bill Type Codes", "Revenue Codes", "Bill Type Codes", "Revenue Codes", "Associated Documents",
        "Contractor Information", "Revision Effective Date", $"For services performed on or after {revised}", "Revision Ending Date", ends, "Retirement Date", retired,
        "Article Text", "The rule.", "Bill Type Codes", "No 1.", "Revenue Codes", "No 2.", "CPT/HCPCS Codes", "The codes.", "Bill Type Codes", "No 3.",
        "Other Coding Information", "The rest.", "Revision History Information", "No 4.", "License Agreements", "No 5.");

    [Fact]
    [Trait("Req", "AI-01")]
    public void A_billing_article_keeps_its_rules_and_loses_the_codes_of_others()
    {
        var day = new DateOnly(2026, 5, 1);
        var article = new Uri("https://www.cms.gov/medicare-coverage-database/view/article.aspx?articleId=1");
        var rules = CoverageDatabase.Rules(article, CoveragePage(), day);

        Assert.Contains("The rule.\nCPT/HCPCS Codes\nThe codes.\nOther Coding Information\nThe rest.", rules, StringComparison.Ordinal);
        Assert.DoesNotContain("No ", rules, StringComparison.Ordinal);

        // Not in force on the day, or the search page CMS shows for a policy it no longer has: nothing is read.
        Assert.Empty(CoverageDatabase.Rules(article, CoveragePage(retired: "04/16/2026"), day));
        Assert.Empty(CoverageDatabase.Rules(article, CoveragePage(ends: "04/30/2026"), day));
        Assert.Empty(CoverageDatabase.Rules(article, CoveragePage(revised: "05/02/2026"), day));
        Assert.NotEmpty(CoverageDatabase.Rules(article, CoveragePage(revised: "05/01/2026", ends: "05/01/2026"), day));
        Assert.Empty(CoverageDatabase.Rules(article, "MCD Search\nSynthetic help", day));

        // A national determination has none of these sections.
        Assert.Equal("The national rule.", CoverageDatabase.Rules(new Uri("https://www.cms.gov/medicare-coverage-database/view/ncd.aspx?ncdid=1"), "The national rule.", day));
    }

    // "Nothing to fix" would be false for a question with more in it.
    [Theory]
    [InlineData("Is this claim ready to submit to a secondary payer?")]
    [InlineData("What is wrong with this claim? The patient has a Medicare Advantage plan.")]
    [InlineData("Which lines do I need to correct the date of service on?")]
    [InlineData("What is wrong with line 1 and which modifier fixes it?")]
    [InlineData("Is there a problem with this claim, or is the deductible just not met?")]
    [Trait("Req", "AI-01")]
    public async Task What_is_wrong_with_more_in_the_question_goes_to_the_model(string question)
    {
        Foundry.Answer(NoAnswer(price: false));
        Assert.DoesNotContain(Texts(await SaysAsync(question, CaneOn("1"))), s => s.Contains("nothing to fix", StringComparison.Ordinal));
        Assert.Single(Responses);
    }

    // The reason a line has no price is said once, and what is no fault of the claim is not among what to fix.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "PS-04")]
    public async Task What_is_wrong_says_each_thing_once_and_keeps_notes_apart()
    {
        var said = Texts(await SaysAsync("What is wrong with this claim?", CaneOn("1"), CaneOn("2", modifier: null)));
        Assert.Single(said, s => s.Contains("Enter modifier", StringComparison.Ordinal));

        _api.Services.GetRequiredService<Snapshots>().Use(ForPayees);
        var hospital = Texts(await SaysAsync("What is wrong with this claim?", new { id = "1", code = Mammogram, dateOfService = "2026-05-01", zip = Zip, setting = "outpatientHospital", ccn = GeneralCcn }));
        Assert.StartsWith("Breaking B found nothing to fix", hospital[0], StringComparison.Ordinal);
        Assert.Empty(Responses);
    }

    // The same model gave line 2 the modifier that line 1 has, and stopped at the fourth line of twelve.
    [Theory]
    [InlineData("Which modifiers does each line need, and why?")]
    [InlineData("What modifiers should I put on this claim?")]
    [InlineData("Does any line need a modifier?")]
    [Trait("Req", "AI-01")]
    public async Task The_modifiers_each_line_needs_come_from_the_engines_checks(string question)
    {
        _api.Services.GetRequiredService<Snapshots>().Use(WithPair());
        object Physician(string id, string code, params string[] modifiers) => new { id, code, modifiers, dateOfService = "2026-05-01", setting = "nonFacility", qpStatus = "notQp", location = new { zip = Zip } };

        var said = Texts(await SaysAsync(question, Physician("1", PhysicianService, "XU"), Physician("2", SecondService)));

        Assert.Equal("Line 1: Has XU. XU is what lets line 2 be paid with line 1. Nothing Breaking B checks asks for another.", said[0]);
        Assert.StartsWith("Line 2: Procedure-to-procedure edit:", said[1], StringComparison.Ordinal);
        Assert.EndsWith("The modifier is on line 1.", said[1], StringComparison.Ordinal);
        Assert.Equal(3, said.Count);

        var denied = Texts(await SaysAsync(question, Physician("1", PhysicianService), Physician("2", SecondService)));
        Assert.Equal("Line 1: Nothing Breaking B checks asks for a modifier.", denied[0]);
        Assert.Contains("without a modifier that bypasses the edit", denied[1], StringComparison.Ordinal);
        Assert.Empty(Responses);
    }

    // Every line is answered, however many there are, and lines that need the same are said once.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task Every_line_is_told_which_modifiers_it_needs()
    {
        object[] lines = [.. Enumerable.Range(1, 10).Select(i => CaneOn($"{i}")), CaneOn("11", modifier: null), CaneOn("12", modifier: null)];
        var said = Texts(await SaysAsync("Which modifiers does each line need?", lines));

        Assert.StartsWith("Lines 1, 2, 3, 4, 5, 6, 7, 8, 9 and 10: Has NU.", said[0], StringComparison.Ordinal);
        Assert.StartsWith("Lines 11 and 12: No price. Enter modifier", said[1], StringComparison.Ordinal);
        Assert.Single(said[1].Split("Enter modifier")[1..]);

        // One line named is one line answered, and a question about a change is still the model's.
        Assert.StartsWith("Line 11: No price. Enter modifier", Texts(await SaysAsync("Which modifier does line 11 need?", lines))[0], StringComparison.Ordinal);
        Assert.Empty(Responses);
        Foundry.Answer(NoAnswer(price: false));
        await SaysAsync("Which modifiers would each line need if it were a rental?", lines);
        Assert.NotEmpty(Responses);
    }

    // The same model: "Line 2 is denied for 2 units", of a line with one unit that is paid.
    [Theory]
    [InlineData("Line 1 is denied because it is over the daily limit.", false)]
    [InlineData("Medicare allows $100.00. Line 1 is over its daily limit.", false)]
    [InlineData("Line 1 is not denied.", true)]
    [InlineData("If more than 10 units were billed, the line would be denied.", true)]
    [Trait("Req", "AI-07")]
    public async Task A_line_Medicare_pays_is_never_called_denied(string text, bool kept)
    {
        Foundry.Answer(new { asksForPrice = false, asksForRule = false, answer = new[] { Sentence(text, "fact", "R1"), Sentence("The cane is on the DMEPOS fee schedule.", "fact", "S1") }, noSource = false, priceAgain = (object?)null });
        var said = Texts(await SaysAsync("Is anything denied?", CaneOn("1")));
        Assert.Equal(kept, said.Contains(text));
        Assert.Contains("The cane is on the DMEPOS fee schedule.", said);
    }

    // The same model again: how often a nerve procedure is allowed was answered with the rule for a colonoscopy, and how
    // often a cane is replaced with the limit of one day.
    [Theory]
    [InlineData("P1")]
    [InlineData("M1")]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task How_often_is_answered_only_from_a_rule_about_the_service(string source)
    {
        const string Official = "https://www.cms.gov/synthetic/replacement";
        await WebLookupAsync(true);
        await using (var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync(
                """
                DELETE FROM search.document_chunk WHERE version_id = '00000000-0000-7000-8000-000000000091';
                INSERT INTO search.document_chunk (version_id, ordinal, section, first_page, last_page, level_one, text) VALUES
                  ('00000000-0000-7000-8000-000000000091', 3, 'Section 3', 6, 6, 'absent', 'How often does Medicare allow this in a year? A screening colonoscopy is allowed once every 24 months.')
                """);
        }

        _api.Web.Page(Official, "Synthetic: a cane is replaced once every five years.");
        Foundry.Answer(new { asksForPrice = false, asksForRule = true, ruleStatedIn = new[] { source }, answer = new[] { Sentence("It is allowed once every 24 months.", "fact", source) }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });
        Foundry.Searched([Official]);
        Foundry.Answer(new { asksForPrice = false, asksForRule = true, ruleStatedIn = FirstPage, answer = new[] { Sentence("It is replaced once every five years.", "fact", "N1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });

        var answer = await SaysAsync("How often does Medicare allow this in a year?", CaneOn("1"));

        Assert.Equal("It is replaced once every five years.", Assert.Single(Texts(answer)));
        Assert.True(answer.GetProperty("webSearched").GetBoolean());
    }

    // The passage says what it is about wherever the word stands: at the end of a line, or in quotes.
    [Theory]
    [InlineData("Often Medicare will replace a\ncane\nonce every five years.")]
    [InlineData("Often Medicare will replace a \u201ccane\u201d once every five years.")]
    [Trait("Req", "AI-04")]
    public async Task A_passage_about_the_service_counts_wherever_its_word_stands(string text)
    {
        await using (var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync(
                "INSERT INTO search.document_chunk (version_id, ordinal, section, first_page, last_page, level_one, text) VALUES ('00000000-0000-7000-8000-000000000091', 9, 'Part 3', 4, 4, 'absent', @text)", new { text });
        }

        Foundry.Answer(new { asksForPrice = false, asksForRule = true, ruleStatedIn = FirstPassage, answer = new[] { Sentence("It is replaced once every five years.", "fact", "P1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });
        Assert.Equal("It is replaced once every five years.", Assert.Single(Texts(await SaysAsync("How often does Medicare replace a cane?", CaneOn("1")))));
    }

    private static readonly string[] FirstPassage = ["P1"];
    private static readonly string[] WrittenAnswer = ["A1"];

    // Asked for every line, it explained two of twelve and gave no amounts.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task Every_line_asked_about_gets_its_amounts()
    {
        Foundry.Answer(new { asksForPrice = false, asksForRule = false, answer = new[] { Sentence("This asks for how the lines were calculated, but the steps shown cover only line 2.", "interpretation", "R1"), Sentence("Line 2 is the fee schedule amount for a new cane.", "fact", "S1") }, noSource = false, priceAgain = (object?)null });
        var said = Texts(await SaysAsync("Explain how every line on this claim was calculated.", CaneOn("1"), CaneOn("2"), CaneOn("3", modifier: null)));
        Assert.StartsWith("Line 1: Medicare allows $100.00", said[0], StringComparison.Ordinal);
        Assert.EndsWith("It is priced from the DMEPOS fee schedule.", said[0], StringComparison.Ordinal);
        Assert.StartsWith("Line 2: Medicare allows $100.00", said[1], StringComparison.Ordinal);
        Assert.StartsWith("Line 3: no price.", said[2], StringComparison.Ordinal);
        Assert.StartsWith("The whole claim, adding up lines 1 and 2:", said[3], StringComparison.Ordinal);
        Assert.Equal("Show the math, under each line, has every step.", said[^1]);
    }

    // A change to one line that makes a coding edit deny another says so of that other line.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "ENG-10")]
    public async Task A_line_denied_by_a_change_to_another_says_what_denies_it()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(WithPair());
        object One(string[] modifiers) => new { id = "1", code = PhysicianService, modifiers, dateOfService = "2026-05-01", setting = "nonFacility", qpStatus = "notQp", location = new { zip = Zip } };
        object two = new { id = "2", code = SecondService, dateOfService = "2026-05-01", setting = "nonFacility", qpStatus = "notQp", location = new { zip = Zip } };
        Foundry.Answer(Again("1", modifiers: []));
        Foundry.Answer(NoAnswer(price: true));

        var said = Texts(await SaysAsync("What would the claim pay without the modifier on line 1?", One(["XU"]), two));

        Assert.Contains(said, s => s.StartsWith("Line 2: Medicare allows $60.00 as entered and $0.00 with the change", StringComparison.Ordinal));
        Assert.Contains(said, s => s.StartsWith("Line 2: Procedure-to-procedure edit:", StringComparison.Ordinal));
        Assert.Contains("why Medicare denies it", Responses.Last(), StringComparison.Ordinal);
    }

    // The hospital and the clinician are each paid for the line: each amount says whose it is.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "PS-04")]
    public async Task A_line_paid_to_two_says_whose_each_amount_is()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForPayees);
        object Visited(string code, string? ccn) => new { id = "1", code, dateOfService = "2026-05-01", zip = Zip, setting = "outpatientHospital", ccn };
        Foundry.Answer(NoAnswer(price: true));
        var both = Texts(await SaysAsync("What does Medicare pay for this?", Visited(Mammogram, GeneralCcn)));
        Assert.Contains(both, s => s.StartsWith("Line 1, paid to the facility: Medicare allows $", StringComparison.Ordinal));
        Assert.Contains(both, s => s.StartsWith("Line 1, paid to the clinician: Medicare allows $", StringComparison.Ordinal));

        Foundry.Answer(NoAnswer(price: true));
        var one = Texts(await SaysAsync("What does Medicare pay for this?", Visited(Visit, null)));
        Assert.Contains(one, s => s.StartsWith("Line 1, paid to the facility: no price.", StringComparison.Ordinal));
        Assert.Contains(one, s => s.StartsWith("Line 1, paid to the clinician: Medicare allows $", StringComparison.Ordinal));
    }

    // Breaking B priced the change, so it is the answer, though there is no amount as entered or the setting is what changed.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_change_that_gives_a_line_its_first_price_or_moves_its_setting_is_answered()
    {
        await WebLookupAsync(true);
        Foundry.Answer(Again("1", modifiers: NewEquipment));
        Foundry.Answer(NoAnswer(price: true));
        var priced = await SaysAsync("What would it pay with modifier NU?", CaneOn("1", modifier: null));
        Assert.StartsWith("Line 1, with modifier NU: Medicare allows $100.00", Assert.Single(Texts(priced)), StringComparison.Ordinal);
        Assert.False(priced.GetProperty("webSearched").GetBoolean());

        _api.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        Foundry.Answer(Again("1", setting: "facility"));
        Foundry.Answer(NoAnswer(price: true));
        var moved = await SaysAsync("What would it cost in a facility?", new { id = "1", code = PhysicianService, dateOfService = "2026-05-01", setting = "nonFacility", qpStatus = "notQp", location = new { zip = Zip } });
        Assert.Matches(@"^Line 1: Medicare allows \$[0-9.]+ as entered and \$[0-9.]+ in a facility", Assert.Single(Texts(moved)));
        Assert.False(moved.GetProperty("webSearched").GetBoolean());
    }

    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task Pages_found_but_not_read_are_not_called_missing()
    {
        const string Official = "https://www.cms.gov/synthetic/coverage";
        await WebLookupAsync(true);
        _api.Web.Page(Official, "Synthetic: E0100 is covered once every five years.");
        Foundry.Answer(NoAnswer(price: false, rule: true));
        Foundry.Searched([Official]);
        Foundry.Throttled();
        var answer = await SaysAsync("How often is E0100 covered?", CaneLine);
        var said = Assert.Single(Texts(answer));
        Assert.DoesNotContain("couldn't find", said, StringComparison.Ordinal);
        Assert.EndsWith("they could not be read: AI is busy, try again shortly.", said, StringComparison.Ordinal);
        Assert.True(answer.GetProperty("noSource").GetBoolean());
    }

    [Theory]
    [InlineData("What does Medicare pay for line 2 with 1 unit?", "2")]
    [InlineData("What does Medicare pay for lines 1 and 3?", "1,3")]
    [InlineData("What does Medicare pay for lines 1 to 3?", "1,2,3")]
    [InlineData("What does Medicare pay for line 1, 2 units, and line 3?", "1,3")]
    [Trait("Req", "AI-01")]
    public async Task Only_the_lines_named_are_answered_for(string question, string lines)
    {
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync(question, CaneOn("1"), CaneOn("2"), CaneOn("3")));
        Assert.Equal(lines.Split(','), said.Where(s => s.StartsWith("Line ", StringComparison.Ordinal)).Select(s => s[5..6]));
    }

    // A reply cut off says nothing of the question, so its words do: the price is known, and nothing is searched for.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task An_unreadable_reply_to_a_price_question_gets_the_price()
    {
        await WebLookupAsync(true);
        Foundry.Answer("{\"asksForPrice\": true, \"answer\": [");
        var answer = await SaysAsync("What does Medicare pay for this?", CaneLine);
        Assert.StartsWith("Line 1: Medicare allows $100.00", Assert.Single(Texts(answer)), StringComparison.Ordinal);
        Assert.False(answer.GetProperty("webSearched").GetBoolean());
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_change_that_cannot_be_priced_says_so_before_the_price_as_entered()
    {
        Foundry.Answer(Again("1", units: "0"));
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("What would it cost with 0 units?", CaneLine));
        Assert.StartsWith("That change could not be priced:", said[0], StringComparison.Ordinal);
        Assert.Equal("These amounts are for the claim as entered.", said[1]);
        Assert.StartsWith("Line 1: Medicare allows $100.00", said[2], StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task A_rule_found_on_the_web_does_not_lose_the_price_asked_for_with_it()
    {
        const string Official = "https://www.cms.gov/synthetic/coverage";
        await WebLookupAsync(true);
        _api.Web.Page(Official, "Synthetic: E0100 is covered once every five years.");
        Foundry.Answer(NoAnswer(price: true, rule: true));
        Foundry.Searched([Official]);
        Foundry.Answer(new { asksForPrice = true, asksForRule = true, ruleStatedIn = FirstPage, answer = new[] { Sentence("It is covered once every five years.", "fact", "N1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });
        var said = Texts(await SaysAsync("What does it cost, and how often is it covered?", CaneLine));
        Assert.StartsWith("Line 1: Medicare allows $100.00", said[0], StringComparison.Ordinal);
        Assert.Equal("It is covered once every five years.", said[1]);
    }

    // A question about a line that comes to nothing gets the reason, though the model cites only its steps.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "ENG-10")]
    public async Task Why_a_line_is_zero_says_what_denies_it()
    {
        Foundry.Answer(new { asksForPrice = false, asksForRule = false, answer = new[] { Sentence("The line comes to $0.00.", "fact", "S1") }, noSource = false, priceAgain = (object?)null });
        var said = Texts(await SaysAsync("Why is this line $0?", CaneOn("1", 11)));
        Assert.StartsWith("Line 1: Medically unlikely edit: 11 units", said[1], StringComparison.Ordinal);
    }

    // Where Breaking B has the price, it is the answer: a page's amount never takes its place, and nothing is searched for.
    [Theory]
    [InlineData("What does Medicare pay for this?", 3)]
    [InlineData("What does the patient owe for line 2?", 1)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task The_estimates_price_answers_a_question_about_it_whatever_the_model_makes_of_it(string question, int sentences)
    {
        await WebLookupAsync(true);
        object second = new { id = "2", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip } };
        Foundry.Answer(new { asksForPrice = true, asksForRule = false, answer = Array.Empty<object>(), noSource = true, aboutMedicare = true, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question, request = new { lines = new[] { CaneLine, second } } })).JsonAsync();

        var said = answer.GetProperty("answer").EnumerateArray().Select(s => s.GetProperty("text").GetString()!).ToList();
        Assert.Equal(sentences, said.Count);
        Assert.StartsWith(sentences == 1 ? "Line 2: Medicare allows $" : "The whole claim, adding up both lines: Medicare allows $", said[0], StringComparison.Ordinal);
        Assert.All(answer.GetProperty("answer").EnumerateArray(), s => Assert.Equal(("fact", 1), (s.GetProperty("kind").GetString(), s.GetProperty("citations").GetArrayLength())));
        Assert.Equal((false, false), (answer.GetProperty("noSource").GetBoolean(), answer.GetProperty("webSearched").GetBoolean()));
        Assert.Single(Responses);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task A_price_and_a_rule_asked_together_get_the_estimates_price_and_a_search_for_the_rule()
    {
        await WebLookupAsync(true);
        Foundry.Answer(new { asksForPrice = true, asksForRule = true, ruleStatedIn = Array.Empty<string>(), answer = Array.Empty<object>(), noSource = true, aboutMedicare = true, priceAgain = (object?)null });
        Foundry.Searched(["https://www.example.com/nothing"]);

        var answer = await (await _client.Post(Path, new { question = "What does it cost, and how often is it covered?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        var said = answer.GetProperty("answer").EnumerateArray().Select(s => s.GetProperty("text").GetString()!).ToList();
        Assert.Equal(2, said.Count);
        Assert.StartsWith("Line 1: Medicare allows $", said[0], StringComparison.Ordinal);
        Assert.Equal("I couldn't find a CMS source for the rest of the question.", said[1]);
        Assert.True(answer.GetProperty("webSearched").GetBoolean());
    }

    // Even when the model does not say that the question is about the price.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task A_web_pages_amount_is_not_given_for_a_code_the_estimate_prices()
    {
        const string Official = "https://www.cms.gov/synthetic/prices";
        await WebLookupAsync(true);
        _api.Web.Page(Official, "Synthetic: the price of E0100 is $25, and of E0135 $99.");
        Foundry.Answer(new { asksForPrice = false, asksForRule = false, answer = Array.Empty<object>(), noSource = true, aboutMedicare = true, priceAgain = (object?)null });
        Foundry.Searched([Official]);
        Foundry.Answer(new { answer = new[] { Sentence("E0100 is $25.", "fact", "N1"), Sentence("E0135 is $99.", "fact", "N1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What is the price of canes and walkers?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.Equal("E0135 is $99.", Assert.Single(answer.GetProperty("answer").EnumerateArray()).GetProperty("text").GetString());
    }

    // Of the second and third reviews of answers: an amount of another line, or of the claim, on a line; and the line's own in
    // the wrong role, such as what Medicare allows as what it pays. Breaking B writes them all.
    [Theory]
    [InlineData("Line 2: Medicare allows $300.00.")]
    [InlineData("The second line is allowed $300.00.")]
    [InlineData("Medicare allows $300.00 for it.")]
    [InlineData("Line 2: Medicare allows $200.00.")]
    [InlineData("With the whole claim at $300.00, line 2 is $200.00 of it.")]
    [InlineData("Medicare pays $200.00 for line 2 and the patient pays $156.80.")]
    [InlineData("The patient pays $40.00 once the deductible is met.")]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-07")]
    public async Task An_amount_is_never_the_models_to_say(string text)
    {
        Foundry.Answer(new { asksForPrice = true, asksForRule = false, answer = new[] { Sentence(text, "fact", "R2") }, noSource = false, priceAgain = (object?)null });
        var said = Texts(await SaysAsync("What does Medicare pay for line 2?", CaneOn("1"), CaneOn("2", units: 2)));
        Assert.Equal("Line 2: Medicare allows $200.00: Medicare pays $156.80 and the patient pays $40.00.", said[0]);

        // A sentence that gives the claim's total as well brings the claim's own record.
        Assert.Equal(text.Contains("whole claim", StringComparison.Ordinal) ? 2 : 1, said.Count);
        Assert.DoesNotContain(text, said);
    }

    // Naming the service in words passed where its code did not, and so did any number of the page.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task A_web_pages_amount_is_money_and_not_the_price_of_a_service_named_in_words()
    {
        const string Official = "https://www.cms.gov/synthetic/prices";
        await WebLookupAsync(true);
        _api.Web.Page(Official, "Synthetic: the price of a cane E0100 is $25, and of a walker E0135 $99, on page 31 of the list.");
        Foundry.Answer(NoAnswer(price: false));
        Foundry.Searched([Official]);
        Foundry.Answer(new { answer = new[] { Sentence("A cane is $25.", "fact", "N1"), Sentence("The walker is $31.", "fact", "N1"), Sentence("The walker is $99.", "fact", "N1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });
        Assert.Equal(["The walker is $99."], Texts(await SaysAsync("What is the price of canes and walkers?", CaneOn("1"))));
    }

    // Original Medicare paying first is not the whole answer where another payer or a plan is asked about.
    [Theory]
    [InlineData("What will Medicare pay as the secondary payer?", true)]
    [InlineData("How much does Medicare pay if the patient has a Medicare Advantage plan?", true)]
    [InlineData("What does the patient owe if they have Medicaid as well?", true)]
    [InlineData("What does Medicare pay for line 1 if the patient is in hospice?", true)]
    [InlineData("How much will Medigap pay on this claim?", true)]
    [InlineData("What does Medicare pay for line 1?", false)]
    [Trait("Req", "AI-01")]
    public async Task Amounts_say_that_Medicare_pays_first_where_another_payer_is_asked_about(string question, bool says)
    {
        const string Reading = "With another payer first, Medicare pays at most what the first one leaves.";
        Foundry.Answer(new { asksForPrice = true, asksForRule = false, answer = new[] { Sentence(Reading, "interpretation") }, noSource = false, priceAgain = (object?)null });
        var said = Texts(await SaysAsync(question, CaneOn("1")));
        Assert.Equal(says, said[0].StartsWith("These amounts are what Original Medicare pays when it pays first.", StringComparison.Ordinal));
        Assert.Equal(says, said.Contains(Reading));
        Assert.Contains(said, s => s.StartsWith("Line 1: Medicare allows $100.00", StringComparison.Ordinal));
    }

    // Another year is a change, asked for once more; where it is not priced, the answer says its amounts are as entered.
    [Theory]
    [InlineData("What would this pay in 2029?")]
    [InlineData("How much will Medicare pay for this next year?")]
    [Trait("Req", "AI-01")]
    public async Task Another_year_is_a_change(string question)
    {
        Foundry.Answer(NoAnswer(price: true, change: false));
        Foundry.Answer(NoAnswer(price: true, change: false));
        var said = Texts(await SaysAsync(question, CaneOn("1")));
        Assert.Equal(2, Responses.Count());
        Assert.Contains(said, s => s.Contains("as entered", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("How much does Medicare pay for E0135?", "E0135 is not on this claim. Add it as a line to see what Medicare pays for it.")]
    [InlineData("How much does Medicare pay for line 7?", "This claim has no line 7.")]
    [Trait("Req", "AI-01")]
    public async Task What_is_not_on_the_claim_does_not_get_the_claims_amounts(string question, string says)
    {
        Foundry.Answer(NoAnswer(price: true));
        Assert.Equal([says], Texts(await SaysAsync(question, CaneOn("1"), CaneOn("2"))));
    }

    // Each of the hospital's and the clinician's sentences has its own way of pricing, and one named is the one answered for.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "PS-04")]
    public async Task What_is_said_of_one_payee_stays_with_it()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForPayees);
        object visit = new { id = "1", code = Mammogram, dateOfService = "2026-05-01", zip = Zip, setting = "outpatientHospital", ccn = GeneralCcn };
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("Explain how each line is priced.", visit));
        Assert.DoesNotContain("for the clinician", Assert.Single(said, s => s.StartsWith("Line 1, paid to the facility", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.DoesNotContain("for the facility", Assert.Single(said, s => s.StartsWith("Line 1, paid to the clinician", StringComparison.Ordinal)), StringComparison.Ordinal);

        Foundry.Answer(NoAnswer(price: true));
        Assert.DoesNotContain(Texts(await SaysAsync("What does the hospital get paid?", visit)), s => s.Contains("paid to the clinician", StringComparison.Ordinal));
    }

    // A modifier refused is not one left out.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task What_a_missing_modifier_would_say_is_not_said_of_one_refused()
    {
        Foundry.Answer(Again("1", modifiers: ["KX"]));
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("Would line 1 pay more with the KX modifier?", CaneOn("1")));
        Assert.Contains(said, s => s.StartsWith("Line 1, with modifier KX instead of NU: no price.", StringComparison.Ordinal) || s.StartsWith("That change could not be priced", StringComparison.Ordinal));
        Assert.DoesNotContain(said, s => s.Contains("which one applies", StringComparison.Ordinal));
    }

    // A question with an answer of its own, though it speaks of every line, keeps it; a total asked for comes first.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_question_about_all_the_lines_keeps_its_own_answer()
    {
        const string Direct = "Yes, all of them are on the DMEPOS fee schedule.";
        Foundry.Answer(new { asksForPrice = false, asksForRule = false, answer = new[] { Sentence(Direct, "fact", "S1") }, noSource = false, priceAgain = (object?)null });
        Assert.Equal([Direct], Texts(await SaysAsync("Are all the lines paid under the same fee schedule?", CaneOn("1"), CaneOn("2"))));

        Foundry.Answer(NoAnswer(price: true));
        Assert.StartsWith("The whole claim, adding up both lines: Medicare allows $200.00", Texts(await SaysAsync("What does Medicare pay in total for all lines?", CaneOn("1"), CaneOn("2")))[0], StringComparison.Ordinal);
    }

    // A rule from a passage is no statement about the claim, whatever its lines have.
    [Theory]
    [InlineData("A replacement cane within five years is denied.", true)]
    [InlineData("This line is denied.", false)]
    [Trait("Req", "AI-07")]
    public async Task A_rule_that_denies_is_kept_where_no_line_is_denied(string text, bool kept)
    {
        Foundry.Answer(new { asksForPrice = false, asksForRule = false, answer = new[] { Sentence(text, "fact", "P1"), Sentence("The cane is on the DMEPOS fee schedule.", "fact", "S1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });
        Assert.Equal(kept, Texts(await SaysAsync("Which fee schedule amount applies to a second one?", CaneOn("1"))).Contains(text));
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task The_claim_without_a_line_is_priced_without_it()
    {
        var said = Texts(await SaysAsync("What would the claim pay without line 2?", CaneOn("1"), CaneOn("2", units: 2), CaneOn("3")));
        Assert.Contains(said, s => s.Contains("Medicare allows $200.00", StringComparison.Ordinal));
        Assert.DoesNotContain(said, s => s.StartsWith("Line 2:", StringComparison.Ordinal));
        Assert.Empty(Responses);

        // A question about each line after a change says what the change leaves as it was.
        Foundry.Answer(Again("2", units: "3"));
        Foundry.Answer(NoAnswer(price: true));
        Assert.Contains("The other 2 lines stay the same.", Texts(await SaysAsync("What would each line pay if line 2 had 3 units?", CaneOn("1"), CaneOn("2"), CaneOn("3"))));
    }

    // The clinician's open answer changes what line 1 takes of the deductible, and so who pays for the cane, not what Medicare
    // allows for it: that is said once.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_line_an_open_answer_does_not_change_is_said_once()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("What does Medicare pay for each line?", new { id = "1", code = PhysicianService, dateOfService = "2026-05-01", setting = "nonFacility", location = new { zip = Zip } }, CaneOn("2")));
        Assert.Contains("Qualifying APM Participant", Assert.Single(said, s => s.StartsWith("Line 1:", StringComparison.Ordinal)), StringComparison.Ordinal);
        var cane = Assert.Single(said, s => s.StartsWith("Line 2:", StringComparison.Ordinal));
        Assert.Single(cane.Split("Medicare allows $100.00")[1..]);
    }

    [Theory]
    [InlineData("Call the Medicare contractor at 1-800-555-0100.", false)]
    [InlineData("Twice it is two hundred dollars.", false)]
    [InlineData("Five canes would come to 500 for the patient.", false)]
    [InlineData("ZIP 00010 is in the locality used here.", true)]
    [Trait("Req", "AI-07")]
    public async Task What_cannot_be_checked_is_dropped_and_a_ZIP_code_is_no_code(string text, bool kept)
    {
        Foundry.Answer(new { asksForPrice = false, asksForRule = false, answer = new[] { Sentence(text, "fact", "S1"), Sentence("The cane is on the DMEPOS fee schedule.", "fact", "S1") }, noSource = false, priceAgain = (object?)null });
        Assert.Equal(kept, Texts(await SaysAsync("Where does this amount come from and who can tell me more?", CaneOn("1"))).Contains(text));
    }

    // Found with a real model: "the passages you gave do not mention it", which a person never sees, passed for an answer.
    [Theory]
    [InlineData("The passages you gave do not mention this service.", false)]
    [InlineData("I cannot say more from the data provided.", false)]
    [InlineData("Nothing in what was provided shows a modifier.", false)]
    [InlineData("Their steps are missing from this view.", false)]
    [InlineData("If you provided both services, each has its own line.", true)]
    [InlineData("The records must show why the cane was given.", true)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-07")]
    public async Task A_sentence_about_what_the_model_was_sent_is_no_answer(string text, bool kept)
    {
        Foundry.Answer(new { answer = new[] { Sentence(text, "interpretation", "L1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What is assumed?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.Equal(!kept, answer.GetProperty("noSource").GetBoolean());
        Assert.Equal(kept, Assert.Single(answer.GetProperty("answer").EnumerateArray()).GetProperty("text").GetString() == text);
    }

    // Found with a real model: a date of service two months ago was called a future date.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task Todays_date_goes_with_a_question()
    {
        Foundry.Answer(new { answer = new[] { Sentence("Line 1 is a cane.", "fact", "L1") }, noSource = false, priceAgain = (object?)null });
        var before = DateTime.UtcNow;

        await _client.Post(Path, new { question = "What is line 1?", request = new { lines = new[] { CaneLine } } });

        Assert.Contains(new[] { before, DateTime.UtcNow }, d => Unescaped().Contains($"{d:yyyy-MM-dd}", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_change_the_engine_cannot_price_is_said_and_never_sent_as_Level_I()
    {
        // A Level I modifier in the shape of one, built at run time; the model proposes it.
        var levelOne = 25.ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
        Foundry.Answer(new { answer = Array.Empty<object>(), noSource = false, priceAgain = new { lines = FirstLine, units = (string?)null, modifiers = new[] { levelOne }, setting = (string?)null, rentalMonth = (int?)null } });
        Foundry.Answer(new { answer = Array.Empty<object>(), noSource = true, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What if a modifier changed?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.Equal(JsonValueKind.Null, answer.GetProperty("priceAgain").GetProperty("result").ValueKind);
        Assert.NotNull(answer.GetProperty("priceAgain").GetProperty("problem").GetString());
        Assert.False(answer.GetProperty("noSource").GetBoolean());
        Assert.StartsWith("That change could not be priced: ", Assert.Single(answer.GetProperty("answer").EnumerateArray()).GetProperty("text").GetString(), StringComparison.Ordinal);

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

        var answer = await (await _client.Post(Path, new { question = "Which fee schedule applies?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.True(answer.GetProperty("noSource").GetBoolean());
        var only = Assert.Single(answer.GetProperty("answer").EnumerateArray());
        Assert.Equal("notice", only.GetProperty("kind").GetString());
        Assert.StartsWith(Questions.NoSourceText + " I looked in this estimate and the CMS documents loaded here.", only.GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    // The general questions have written answers: no model, nothing sent, the same every time, each statement linked to
    // the CMS page that makes it.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "BULK-08")]
    public async Task A_general_question_has_a_written_answer_with_CMS_links_also_while_AI_is_off()
    {
        await using (var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings(), "test-admin");
        }

        Assert.Equal(8, Questions.Predefined.Count);
        foreach (var id in Questions.Predefined.Keys)
        {
            var response = await _client.Post(Path, new { questionId = id });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var answer = await response.JsonAsync();
            Assert.Equal("Breaking B's answer", answer.GetProperty("label").GetString());
            Assert.False(answer.GetProperty("noSource").GetBoolean());
            var listed = answer.GetProperty("citations").EnumerateArray().ToDictionary(c => c.GetProperty("id").GetString()!, c => new Uri(c.GetProperty("url").GetString()!));
            Assert.All(listed.Values, u => Assert.True(u.Scheme == "https" && u.Host is "www.cms.gov" or "www.medicare.gov", u.AbsoluteUri));
            var cited = answer.GetProperty("answer").EnumerateArray().Where(s => s.GetProperty("kind").GetString() == "fact")
                .Select(s => s.GetProperty("citations").EnumerateArray().Select(c => c.GetString()!).ToList()).ToList();
            Assert.True(cited.Count >= 2, id);
            Assert.All(cited, c => Assert.NotEmpty(c));
            Assert.Equal(listed.Keys.Order(StringComparer.Ordinal), cited.SelectMany(c => c).Distinct().Order(StringComparer.Ordinal));
        }

        Assert.Empty(Foundry.Everything);
    }

    // The question that failed with a real model: it answered from the claim instead of asking for a search. Whether a
    // question asks for a code is settled on its own, and what Breaking B's search finds is the answer.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "SRCH-01")]
    public async Task A_question_for_a_code_is_answered_from_code_search_without_the_model_that_answers()
    {
        Foundry.Wants("folding walker", onlyCode: true, "walker, folding").Picks("E0135");

        var answer = await (await _client.Post(Path, new { question = "what about for a folding walker what's the code?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        var only = Assert.Single(answer.GetProperty("answer").EnumerateArray());
        Assert.Equal(("These codes match “folding walker”:", "notice"), (only.GetProperty("text").GetString(), only.GetProperty("kind").GetString()));
        var code = Assert.Single(answer.GetProperty("codes").EnumerateArray());
        Assert.Equal(("E0135", "Synthetic walker, folding"), (code.GetProperty("code").GetString(), code.GetProperty("description").GetString()));
        Assert.False(answer.GetProperty("noSource").GetBoolean());
        Assert.Empty(Responses);

        // The line says what the question leaves out; the ZIP code is not sent.
        Assert.Contains("Synthetic cane, any material", Foundry.Finder[0], StringComparison.Ordinal);
        Assert.Contains("Synthetic walker, folding", Foundry.Finder[1], StringComparison.Ordinal);
        Assert.DoesNotContain(Zip, string.Concat(Foundry.Finder), StringComparison.Ordinal);
    }

    // The codes are shown whatever the answering model makes of them, and a code or an ID it writes is not.
    [Theory]
    [InlineData("An answer about the claim itself [R1].", "R1", true)]
    [InlineData("E0149 is the heavy one.", "C1", false)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-07")]
    public async Task Codes_found_are_listed_whatever_the_model_answers(string text, string cites, bool kept)
    {
        Foundry.Wants("folding walker", onlyCode: false, "walker, folding").Picks("E0135");
        Foundry.Answer(new { answer = new[] { Sentence(text, "fact", cites) }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What's the code for a folding walker, and is it covered?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.Equal("E0135", Assert.Single(answer.GetProperty("codes").EnumerateArray()).GetProperty("code").GetString());
        var said = answer.GetProperty("answer").EnumerateArray().Select(s => s.GetProperty("text").GetString()).ToList();
        Assert.Equal(kept ? ["These codes match “folding walker”:", "An answer about the claim itself."] : ["These codes match “folding walker”:"], said);
        Assert.Contains("Synthetic walker, folding", Assert.Single(Responses), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task The_closest_codes_are_offered_when_none_matches()
    {
        Foundry.Wants("walker with a seat", onlyCode: true, "walker");

        var answer = await (await _client.Post(Path, new { question = "Which code is a walker with a seat?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.Contains("E0135", answer.GetProperty("codes").EnumerateArray().Select(c => c.GetProperty("code").GetString()));
        Assert.DoesNotContain(Cane, answer.GetProperty("codes").EnumerateArray().Select(c => c.GetProperty("code").GetString()));
        Assert.StartsWith("No code matches “walker with a seat” exactly.", Assert.Single(answer.GetProperty("answer").EnumerateArray()).GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    // Only a question that may ask for a code is checked for one.
    [Theory]
    [InlineData("Why this payment system?", 0)]
    [InlineData("What changed since last year?", 0)]
    [InlineData("What is assumed?", 1)]
    [Trait("Req", "AI-01")]
    public async Task Why_and_last_year_are_not_checked_for_a_code(string question, int checks)
    {
        Foundry.Answer(new { answer = new[] { Sentence("Line 1 is a cane.", "fact", "L1") }, noSource = false, priceAgain = (object?)null });

        await _client.Post(Path, new { question, request = new { lines = new[] { CaneLine } } });

        Assert.Equal(checks, Foundry.Finder.Count);
    }

    // The suggested question. The claim a year earlier is priced before the model is asked, so one call answers it.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-03")]
    public async Task What_changed_since_last_year_is_asked_with_the_claim_priced_a_year_earlier()
    {
        object later = new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2027-05-01", location = new { zip = Zip } };
        object other = new { id = "2", code = Cane, modifiers = NewEquipment, dateOfService = "2027-05-01", location = new { zip = Zip } };
        Foundry.Answer(new { answer = new[] { Sentence("The step before rounds the same way.", "fact", "W1") }, noSource = false, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What changed since last year?", request = new { lines = new[] { later, other } }, line = "1" })).JsonAsync();

        var again = answer.GetProperty("priceAgain");
        Assert.Equal("2026-05-01", again.GetProperty("changes").GetProperty("dateOfService").GetString());
        var lines = again.GetProperty("result").GetProperty("lines").EnumerateArray().ToList();
        Assert.All(lines, l => Assert.Equal("2026-05-01", l.GetProperty("input").GetProperty("dateOfService").GetString()));
        Assert.Equal(2, lines.Count);
        Assert.Contains("W1", Assert.Single(Responses), StringComparison.Ordinal);
    }

    // The data parts are text in the request, so their own JSON is escaped in it.
    private string Unescaped() => Foundry.LastSent().Input.Replace("\\\"", "\"", StringComparison.Ordinal);

    // Nobody says which line a question is about: every line is sent, and the search for a code knows them all.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_question_covers_every_line_of_the_claim()
    {
        object second = new { id = "2", code = Cane, modifiers = NewEquipment, dateOfService = "2026-06-01", location = new { zip = Zip } };
        object walker = new { id = "3", code = "E0135", modifiers = NewEquipment, dateOfService = "2026-06-01", location = new { zip = Zip } };
        Foundry.Answer(new { answer = new[] { Sentence("Line 3 is a walker.", "fact", "L3") }, noSource = false, priceAgain = (object?)null });

        await _client.Post(Path, new { question = "What is assumed?", request = new { lines = new[] { CaneLine, second, walker } } });

        var sent = Unescaped();
        foreach (var line in new[] { "1", "2" })
        {
            Assert.Matches($"\"line\":\"{line}\",\"paymentSystem\":\"dmepos\",\"setting\":null,\"rule\"", sent);
        }

        Assert.DoesNotContain("amountsOnly", sent, StringComparison.Ordinal);
        Assert.Contains("E0135", Assert.Single(Foundry.Finder), StringComparison.Ordinal);
        Assert.Contains(Cane, Foundry.Finder[0], StringComparison.Ordinal);
    }

    // A claim too large to send whole is not refused: the line the question names goes with its steps, and every line with its amounts.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task Of_a_large_claim_the_line_named_goes_first_and_the_rest_with_their_amounts()
    {
        var lines = Enumerable.Range(1, 40).Select(n => new { id = $"{n}", code = Cane, modifiers = NewEquipment, dateOfService = $"2026-05-{(n % 28) + 1:00}", location = new { zip = Zip } }).ToArray();
        Foundry.Answer(new { answer = new[] { Sentence("Line 40 is a cane.", "fact", "L40") }, noSource = false, priceAgain = (object?)null });

        var response = await _client.Post(Path, new { question = "Why is line 40 priced this way?", request = new { lines } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sent = Unescaped();
        Assert.Contains("amountsOnly", sent, StringComparison.Ordinal);
        Assert.Matches("\"line\":\"40\",\"paymentSystem\":\"dmepos\",\"setting\":null,\"rule\"", sent);
        Assert.Matches("\"line\":\"39\",\"what\":\"dmepos, amounts\",\"text\":\"Medicare allows [$][0-9.]+: Medicare pays [$][0-9.]+ and the patient pays [$]", sent);
        Assert.DoesNotMatch("\"line\":\"39\",\"paymentSystem\":\"dmepos\",\"setting\":null,\"rule\"", sent);
        Assert.InRange(sent.Length, 1, 2 * Questions.LongestTrace);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-03")]
    public async Task Last_year_prices_every_line_a_year_earlier_whatever_its_date()
    {
        object first = new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2027-05-01", location = new { zip = Zip } };
        object second = new { id = "2", code = Cane, modifiers = NewEquipment, dateOfService = "2027-06-15", location = new { zip = Zip } };
        Foundry.Answer(new { answer = new[] { Sentence("The step before rounds the same way.", "fact", "W1") }, noSource = false, priceAgain = (object?)null });
        _api.Services.GetRequiredService<Snapshots>().Use(TestWorld.TwoYears);

        var answer = await (await _client.Post(Path, new { question = "How did this change since last year?", request = new { lines = new[] { first, second } } })).JsonAsync();

        var again = answer.GetProperty("priceAgain");
        Assert.Equal(["1", "2"], again.GetProperty("lines").EnumerateArray().Select(l => l.GetString()));
        Assert.Equal(["2026-05-01", "2026-06-15"], again.GetProperty("result").GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("input").GetProperty("dateOfService").GetString()));
        Assert.Contains("priced again, dmepos, amounts", Responses.Last(), StringComparison.Ordinal);
        Assert.Contains("priced again, the difference", Responses.Last(), StringComparison.Ordinal);
    }

    // The suggested question about last year is two prices and their difference, so the engine answers it and nothing is sent.
    [Theory]
    [InlineData("2027-05-01", "For the whole claim, Medicare allows $220.00, $20.00 more (10.0%) than the $200.00 of a year earlier.", "For line 1, E0100 NU, Medicare allows $110.00, $10.00 more (10.0%) than the $100.00 of a year earlier.", "What changed in Medicare's rates: ", " from $100.00 to $110.00 (lines 1 and 2).")]
    [InlineData("2026-05-01", "There is nothing to compare for lines 1 and 2. A year earlier: Medicare's rates for 2025-05-01 are not loaded")]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-03")]
    public async Task What_changed_since_last_year_is_answered_by_the_engine(string date, params string[] says)
    {
        object[] lines =
        [
            new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = date, location = new { zip = Zip } },
            new { id = "2", code = Cane, modifiers = NewEquipment, dateOfService = date, location = new { zip = Zip } },
        ];
        _api.Services.GetRequiredService<Snapshots>().Use(TestWorld.TwoYears);

        var answer = await (await _client.Post(Path, new { question = "What changed since last year?", request = new { lines } })).JsonAsync();

        Assert.Equal(GeneralLabel, answer.GetProperty("label").GetString());
        var said = string.Join(" ", answer.GetProperty("answer").EnumerateArray().Select(s => s.GetProperty("text").GetString()));
        Assert.All(says, s => Assert.Contains(s, said, StringComparison.Ordinal));
        Assert.Empty(Foundry.Everything);
    }

    // ADJ-10: 2025 has one physician rate for every clinician and 2026 has two, so its amount is compared with each.
    // Synthetic: 2 x $29.00 a year earlier, then 2 x $30.00, or 2 x $31.00 for a qualifying APM participant.
    [Theory]
    [InlineData(null, "For G0245, if the clinician is a Qualifying APM Participant (QP), Medicare allows $62.00, $4.00 more (6.9%) than the $58.00 of a year earlier.", "For G0245, if the clinician is not a Qualifying APM Participant (QP), Medicare allows $60.00, $2.00 more (3.4%) than the $58.00 of a year earlier.", "Conversion factor from 29", "Conversion factor for qualifying Alternative Payment Model participants from 29")]
    [InlineData("notQp", "For G0245, Medicare allows $60.00, $2.00 more (3.4%) than the $58.00 of a year earlier.", "Conversion factor from 29")]
    [InlineData("qp", "For G0245, Medicare allows $62.00, $4.00 more (6.9%) than the $58.00 of a year earlier.", "Conversion factor for qualifying Alternative Payment Model participants from 29")]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "AI-01")]
    [Trait("Req", "RES-03")]
    public async Task What_changed_since_a_year_with_one_rate_for_every_clinician_is_said_for_each_rate(string? qpStatus, params string[] says)
    {
        _api.Services.GetRequiredService<Snapshots>().Use(TestWorld.AcrossTheFirstQualifyingYear);
        object line = new { id = "1", code = TestWorld.PhysicianService, dateOfService = "2026-05-01", setting = "nonFacility", qpStatus, location = new { zip = Zip } };

        var answer = await (await _client.Post(Path, new { question = "What changed since last year?", request = new { lines = new[] { line } } })).JsonAsync();

        var said = string.Join(" ", answer.GetProperty("answer").EnumerateArray().Select(s => s.GetProperty("text").GetString()));
        Assert.All(says, s => Assert.Contains(s, said, StringComparison.Ordinal));
        Assert.DoesNotContain("nothing to compare", said, StringComparison.Ordinal);
    }

    // ADJ-10, WS-09: a line whose status was given counts the same for either answer to the line where it is open.
    [Theory]
    [InlineData(null, "$120.00", "$124.00")]
    [InlineData("notQp", "$120.00", "$122.00")]
    [InlineData("qp", "$122.00", "$124.00")]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "AI-01")]
    [Trait("Req", "WS-09")]
    public async Task The_claims_total_is_sent_when_only_one_lines_status_was_given(string? first, string otherwise, string qualifying)
    {
        _api.Services.GetRequiredService<Snapshots>().Use(TestWorld.ForQualifyingStatus);
        object Line(string id, string? qpStatus) => new { id, code = TestWorld.PhysicianService, dateOfService = "2026-05-01", setting = "nonFacility", qpStatus, location = new { zip = Zip } };
        Foundry.Answer(new { answer = Array.Empty<object>(), noSource = true, priceAgain = (object?)null });

        await _client.Post(Path, new { question = "What does the claim come to?", request = new { lines = new[] { Line("1", first), Line("2", null) } } });

        var whole = System.Text.RegularExpressions.Regex.Match(Unescaped(), "The whole claim, adding up both lines: [^\"]*").Value;
        Assert.Contains($"If the clinician is a Qualifying APM Participant (QP), Medicare allows {qualifying}: ", whole, StringComparison.Ordinal);
        Assert.Contains($"If the clinician is not a Qualifying APM Participant (QP), Medicare allows {otherwise}: ", whole, StringComparison.Ordinal);
    }

    private const string GeneralLabel = "Breaking B's answer";

    // What the claim comes to is added up here: a model left to it added wrong, or said there was no total.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "WS-09")]
    public async Task The_whole_claims_total_and_who_pays_it_are_sent()
    {
        object second = new { id = "2", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip } };
        object request = new { lines = new[] { CaneLine, second } };
        var priced = await (await _client.Post("/api/v1/price", request)).JsonAsync();
        decimal Each(string kind, string? deductible) => priced.GetProperty("lines").EnumerateArray().Sum(l =>
        {
            var amount = l.GetProperty("estimates")[0].GetProperty("amounts").GetProperty(kind);
            var value = deductible is null || amount.GetProperty("value").ValueKind == JsonValueKind.String ? amount.GetProperty("value")
                : amount.GetProperty("scenarios").EnumerateArray().First(s => s.GetProperty("deductible").GetString() == deductible).GetProperty("value");
            return decimal.Parse(value.GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        });
        Foundry.Answer(new { answer = new[] { Sentence($"The claim comes to {Each("allowed", null):0.00}. fact", "fact", "R1") }, noSource = false, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What does it come to?", request })).JsonAsync();

        Assert.Contains(
            $"The whole claim, adding up both lines: Medicare allows ${Each("allowed", null):0.00}: once the yearly deductible is met, Medicare pays ${Each("medicarePayment", "met"):0.00} and the patient pays ${Each("patientResponsibility", "met"):0.00}",
            Unescaped(), StringComparison.Ordinal);

        // An amount without its dollar sign is an amount as well: the claim's own record stands in the sentence's place.
        Assert.StartsWith($"The whole claim, adding up both lines: Medicare allows ${Each("allowed", null):0.00}:", Assert.Single(answer.GetProperty("answer").EnumerateArray()).GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    // The failure found with a real model: asked how often Medicare covers a service, it cited what the estimate says of the
    // code and answered no. A rule is answered only from where that rule is stated and the answer cites it.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-07")]
    public async Task What_Medicare_requires_is_answered_only_from_where_it_is_stated(bool stated, bool noSource)
    {
        string[] ruleStatedIn = stated ? ["M1", "P1"] : ["R1", "X9"];
        Foundry.Answer(new { asksForRule = true, ruleStatedIn, answer = new[] { Sentence("It is covered once a year.", "fact", stated ? "M1" : "R1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What does Medicare require before it pays for rented equipment?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.Equal(noSource, answer.GetProperty("noSource").GetBoolean());
        Assert.Equal(noSource ? "notice" : "fact", Assert.Single(answer.GetProperty("answer").EnumerateArray()).GetProperty("kind").GetString());
    }

    [Theory]
    [InlineData("Line 1")]
    [InlineData("L1")]
    [InlineData("")]
    [Trait("Req", "AI-01")]
    public async Task The_line_to_price_again_is_the_one_the_model_means(string line)
    {
        Foundry.Answer(new { answer = Array.Empty<object>(), noSource = false, priceAgain = new { lines = new[] { line }, units = "2", modifiers = (string[]?)null, setting = (string?)null, rentalMonth = (int?)null } });
        Foundry.Answer(new { answer = new[] { Sentence("It is priced again.", "fact", "W1") }, noSource = false, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What if there were two?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.Equal("1", answer.GetProperty("priceAgain").GetProperty("line").GetString());
        Assert.Equal(JsonValueKind.Object, answer.GetProperty("priceAgain").GetProperty("result").ValueKind);
    }

    // "How often is this covered?" finds nothing on the web: the service and its code are named, and nothing else is. A
    // wording with a code nobody named is not used: the question goes as typed, with the claim's service after it.
    [Theory]
    [InlineData("How often does Medicare cover a standard cane, E0100?", true)]
    [InlineData("How often does Medicare cover a walker, E0149?", false)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task The_web_is_searched_with_the_service_named(string standalone, bool used)
    {
        const string Question = "How often is this covered?";
        await WebLookupAsync(true);
        Foundry.Alone(standalone).Answer(new { answer = Array.Empty<object>(), noSource = true, aboutMedicare = true, priceAgain = (object?)null });
        Foundry.Searched(["https://www.example.com/nothing"]);

        var answer = await (await _client.Post(Path, new { question = Question, request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.Equal(used ? standalone : Question + " The service is E0100: Synthetic cane, any material", answer.GetProperty("searchedFor").GetString());
        Assert.Contains(used ? standalone : Question, Responses.Last(), StringComparison.Ordinal);
        Assert.DoesNotContain(Zip, Responses.Last(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_year_that_cannot_be_priced_is_said_with_the_engines_reason()
    {
        Foundry.Answer(new { answer = new[] { Sentence("Breaking B has no prices for last year.", "fact", "R1") }, noSource = false, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "How did this change since last year?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.Equal(JsonValueKind.Null, answer.GetProperty("priceAgain").GetProperty("result").ValueKind);
        Assert.Contains("why it could not be priced again", Assert.Single(Responses), StringComparison.Ordinal);
    }

    // Web lookup on, and nothing here answers: the question alone is searched, and only pages of CMS, Medicare.gov and
    // contractors are read, whatever else the search returns.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    [Trait("Req", "AI-07")]
    public async Task A_question_nothing_here_answers_is_searched_on_CMS_and_contractor_sites()
    {
        const string Question = "How long must a supplier keep synthetic delivery records?";
        const string Official = "https://www.cms.gov/synthetic/records", Elsewhere = "https://www.example.com/records";
        await WebLookupAsync(true);
        _api.Web.Page(Official, "Synthetic: a supplier must keep delivery records for 7 years, or pay a $25 fee.").Page(Elsewhere, "Synthetic: records are kept for 99 years.");
        Foundry.Answer(new { answer = Array.Empty<object>(), noSource = true, aboutMedicare = true, priceAgain = (object?)null });
        Foundry.Searched([Elsewhere, Official]);
        Foundry.Answer(new
        {
            answer = new[] { Sentence("A supplier keeps them for 7 years, or pays $25.", "fact", "N1"), Sentence("It would cost $99.", "fact", "N1") },
            noSource = false,
            aboutMedicare = true,
            priceAgain = (object?)null,
        });

        var answer = await (await _client.Post(Path, new { question = Question, request = new { lines = new[] { CaneLine } } })).JsonAsync();

        Assert.True(answer.GetProperty("webSearched").GetBoolean());
        Assert.False(answer.GetProperty("noSource").GetBoolean());
        Assert.Equal("A supplier keeps them for 7 years, or pays $25.", Assert.Single(answer.GetProperty("answer").EnumerateArray()).GetProperty("text").GetString());
        Assert.Equal(Official, Assert.Single(answer.GetProperty("citations").EnumerateArray()).GetProperty("url").GetString());
        Assert.Equal([Official], _api.Web.Fetched);

        // The search was sent the question, and nothing of the claim.
        var search = Responses.ElementAt(1);
        Assert.Contains(Question, search, StringComparison.Ordinal);
        Assert.DoesNotContain(Cane, search, StringComparison.Ordinal);
        Assert.Contains("keep delivery records for 7 years", Responses.Last(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, true, "I looked in this estimate, the CMS documents loaded here, and CMS and Medicare contractor websites.", 2)]
    [InlineData(true, false, "I can only answer questions about this estimate, medical codes and Medicare's rules.", 1)]
    [InlineData(false, true, "an Admin can turn it on under Administration > Settings > AI features", 1)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task An_unanswered_question_gets_one_message_that_says_where_Breaking_B_looked(bool webLookup, bool aboutMedicare, string says, int calls)
    {
        await WebLookupAsync(webLookup);
        Foundry.Answer(new
        {
            answer = new[] { Sentence("Perhaps it depends.", "interpretation") },
            noSource = true,
            aboutMedicare,
            priceAgain = (object?)null,
        });
        if (calls == 2)
        {
            Foundry.Searched(["https://www.example.com/nothing"]);
        }

        var answer = await (await _client.Post(Path, new { question = "Is there a synthetic rule?", request = new { lines = new[] { CaneLine } } })).JsonAsync();

        var only = Assert.Single(answer.GetProperty("answer").EnumerateArray());
        Assert.Equal("notice", only.GetProperty("kind").GetString());
        Assert.Contains(says, only.GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.True(answer.GetProperty("noSource").GetBoolean());
        Assert.Empty(answer.GetProperty("citations").EnumerateArray());
        Assert.Equal(calls, Responses.Count());
    }

    // An answer that cites something is an answer, whatever the model says of it, so it never follows "couldn't find". What
    // two records say in the same words is one source.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-07")]
    public async Task A_supported_answer_has_no_notice_and_lists_a_source_once()
    {
        Foundry.Answer(new { answer = new[] { Sentence("It assumes 1 unit.", "fact", "R1") }, noSource = false, priceAgain = (object?)null });
        object request = new { lines = new[] { new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip } } } };
        await _client.Post(Path, new { question = "What is assumed?", request });
        using var body = JsonDocument.Parse(Responses.Last());
        var data = string.Concat(body.RootElement.GetProperty("input")[0].GetProperty("content").EnumerateArray().Select(c => c.GetProperty("text").GetString()));
        var ids = System.Text.RegularExpressions.Regex.Matches(data, "R[0-9]+").Select(m => m.Value).Distinct().ToArray();
        Foundry.Answer(new { answer = new[] { Sentence("It assumes 1 unit.", "fact", ids) }, noSource = true, aboutMedicare = true, priceAgain = (object?)null });

        var answer = await (await _client.Post(Path, new { question = "What is assumed?", request })).JsonAsync();

        Assert.False(answer.GetProperty("noSource").GetBoolean());
        Assert.Equal("fact", Assert.Single(answer.GetProperty("answer").EnumerateArray()).GetProperty("kind").GetString());
        var titles = answer.GetProperty("citations").EnumerateArray().Select(c => c.GetProperty("title").GetString()).ToList();
        Assert.NotEmpty(titles);
        Assert.Equal(titles.Distinct(), titles);
    }

    private async Task WebLookupAsync(bool on)
    {
        await using var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings { Enabled = true, WebLookup = on, WebLookupTerms = on ? LookupTerms.Id : null }, "test-admin");
    }

    [Fact]
    [Trait("Req", "WS-05")]
    [Trait("Req", "BULK-08")]
    public async Task Upload_marked_inputs_are_never_sent_and_predefined_questions_send_nothing()
    {
        var marked = new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip }, uploadMarked = new[] { "code" } };

        var refused = await _client.Post(Path, new { question = "Which fee schedule amount applies?", request = new { lines = new[] { marked } } });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Empty(Foundry.Everything);

        var general = await _client.Post(Path, new { questionId = "how-fee-schedules-work" });

        Assert.Equal(HttpStatusCode.OK, general.StatusCode);
        Assert.Empty(Foundry.Everything);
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
        Assert.Empty(Foundry.Everything);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task Without_AI_a_question_gets_503_with_the_reason()
    {
        await using (var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings(), "test-admin");
        }

        var off = await _client.Post(Path, new { question = "Which fee schedule amount applies?", request = new { lines = new[] { CaneLine } } });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, off.StatusCode);
        Assert.Equal("off", (await off.JsonAsync()).GetProperty("reason").GetString());
        Assert.Null(off.Headers.RetryAfter);
        Assert.Empty(Foundry.Everything);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_busy_model_says_when_to_try_again()
    {
        Foundry.Throttled();

        var busy = await _client.Post(Path, new { question = "Which fee schedule amount applies?", request = new { lines = new[] { CaneLine } } });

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
        Assert.Empty(Foundry.Everything);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task API_clients_cannot_ask()
    {
        using var client = _api.As("question-client", Roles.ApiClient);

        var response = await client.Post(Path, new { questionId = "how-fee-schedules-work" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(Foundry.Everything);
    }

    private static object Says(bool price, bool rule, params object[] sentences) =>
        new { asksForPrice = price, asksForRule = rule, ruleStatedIn = Array.Empty<string>(), answer = sentences, noSource = false, aboutMedicare = true, priceAgain = (object?)null };

    // Of the third review of answers: beside the engine's own amounts, the one as entered stood as the changed claim's where
    // the sentence cited a line or a rule.
    [Theory]
    [InlineData("With 3 units, Medicare allows $100.00 for line 2.", "fact", "L2")]
    [InlineData("Line 2 stays under its limit of 10 units, so Medicare still allows $100.00.", "fact", "M1")]
    [InlineData("Line 2 would still come to $100.00 with 3 units.", "interpretation", "L2")]
    [InlineData("Line 2 still pays 100.00 with 3 units.", "interpretation", null)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-07")]
    public async Task The_amount_as_entered_never_stands_for_the_changed_claim(string text, string kind, string? cited)
    {
        Foundry.Answer(Again("2", units: "3"));
        Foundry.Answer(Says(true, false, cited is null ? Sentence(text, kind) : Sentence(text, kind, cited), Sentence("The fee is for each unit.", "interpretation", "W1")));
        var said = Texts(await SaysAsync("What would line 2 cost with 3 units?", CaneOn("1"), CaneOn("2")));
        Assert.Equal(["Line 2: Medicare allows $100.00 as entered and $300.00 with 3 units, $200.00 more (200.0%).", "The fee is for each unit."], said);
    }

    // One line was changed, and the total said as if both were.
    [Theory]
    [InlineData("What would the claim pay if both lines had 2 units?")]
    [InlineData("What would each line of the claim pay with 2 units?")]
    [InlineData("What would the claim pay if lines 1 and 2 had 2 units?")]
    [InlineData("What would the claim pay with 2 units on each of them?")]
    [Trait("Req", "AI-01")]
    public async Task A_change_to_every_line_changes_every_line(string question)
    {
        Foundry.Answer(Again("1", units: "2"));
        Foundry.Answer(NoAnswer(price: true));
        var answer = await SaysAsync(question, CaneOn("1"), CaneOn("2"));
        var said = Texts(answer);
        Assert.StartsWith("Line 1: Medicare allows $100.00 as entered and $200.00 with 2 units", said[0], StringComparison.Ordinal);
        Assert.Contains(said, s => s.StartsWith("Line 2: Medicare allows $100.00 as entered and $200.00 with 2 units", StringComparison.Ordinal));
        Assert.Contains(said, s => s.StartsWith("The whole claim with the change, adding up both lines: Medicare allows $400.00", StringComparison.Ordinal));
        Assert.DoesNotContain(said, s => s.Contains("stays the same", StringComparison.Ordinal));
        Assert.Equal(["1", "2"], answer.GetProperty("priceAgain").GetProperty("lines").EnumerateArray().Select(l => l.GetString()));
    }

    // A change the words do not settle is the model's to read, and what it left out is said.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_change_made_to_some_of_the_lines_says_to_which()
    {
        Foundry.Answer(Again("1", modifiers: ["RR"]));
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("What would each line cost if it were rented?", CaneOn("1"), CaneOn("2")));
        Assert.StartsWith("Line 1, with modifier RR instead of NU: ", said[0], StringComparison.Ordinal);
        Assert.Contains("Only line 1 was changed. Ask about each of the others in turn.", said);
    }

    // The engine has who pays with the change, and the answer gave only what Medicare allows.
    [Theory]
    [InlineData("What would the patient owe with 3 units?")]
    [InlineData("How much would Medicare pay for line 1 with 3 units?")]
    [Trait("Req", "AI-01")]
    public async Task Who_pays_with_a_change_is_said_where_it_is_asked(string question)
    {
        Foundry.Answer(Again("1", units: "3"));
        Foundry.Answer(NoAnswer(price: true));
        Assert.Equal(
            [
                "Line 1: Medicare allows $100.00 as entered and $300.00 with 3 units, $200.00 more (200.0%).",
                "Line 1, with 3 units: Medicare allows $300.00: once the yearly deductible is met, Medicare pays $235.20 and the patient pays $60.00; with none of it paid yet, Medicare pays $156.80 and the patient pays $140.00.",
            ],
            Texts(await SaysAsync(question, CaneOn("1"))));
    }

    // A line the question calls by what it is, or that the model found from another word for it, is the only one answered for.
    [Theory]
    [InlineData("How much does Medicare pay for the walker?", null)]
    [InlineData("How much does Medicare pay for the rollator?", "L2")]
    [Trait("Req", "AI-01")]
    public async Task A_price_is_of_the_line_the_question_describes(string question, string? cited)
    {
        object walker = new { id = "2", code = "E0135", modifiers = NewEquipment, dateOfService = "2026-05-01", location = new { zip = Zip } };
        Foundry.Answer(Says(true, false, cited is null ? [] : [Sentence("It is the walker on line 2.", "fact", cited)]));
        var said = Texts(await SaysAsync(question, CaneOn("1"), walker));
        Assert.StartsWith("Line 2: no price.", said[0], StringComparison.Ordinal);
        Assert.DoesNotContain(said, s => s.StartsWith("Line 1", StringComparison.Ordinal) || s.StartsWith("The whole claim", StringComparison.Ordinal));
    }

    // Any page about coverage says how often something is covered.
    [Theory]
    [InlineData("A screening of the colon is covered once every 10 years.", false)]
    [InlineData("A cane is replaced once every 5 years.", true)]
    [Trait("Req", "AI-01")]
    [Trait("Req", "AI-04")]
    public async Task A_page_about_another_service_answers_nothing(string page, bool about)
    {
        const string Official = "https://www.cms.gov/synthetic/often";
        await WebLookupAsync(true);
        _api.Web.Page(Official, page);
        Foundry.Answer(NoAnswer(price: false, rule: true));
        Foundry.Searched([Official]);
        Foundry.Answer(new { asksForRule = true, ruleStatedIn = FirstPage, answer = new[] { Sentence("It is covered once in that time.", "fact", "N1") }, noSource = false, aboutMedicare = true, priceAgain = (object?)null });

        var answer = await SaysAsync("How often can the patient get a new cane?", CaneOn("1"));

        Assert.Equal(!about, answer.GetProperty("noSource").GetBoolean());
        Assert.True(answer.GetProperty("webSearched").GetBoolean());
        Assert.Equal(about, Responses.Any(r => r.Contains(page, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("The patient pays 35% of what Medicare allows after the deductible.", false)]
    [InlineData("The patient pays 80% of what Medicare allows after the deductible.", false)]
    [InlineData("The patient pays 20% of what Medicare allows after the deductible.", true)]
    [InlineData("The patient pays 20 percent of what Medicare allows after the deductible.", true)]
    [InlineData("Medicare pays 80% of what it allows, before its own cut.", true)]
    [Trait("Req", "AI-07")]
    public async Task A_percentage_is_one_the_estimate_gives(string text, bool kept)
    {
        Foundry.Answer(Says(false, false, Sentence(text, "fact", "S1")));
        Assert.Equal(kept, Texts(await SaysAsync("What percent does the patient pay?", CaneOn("1"))).Contains(text));
    }

    // "Pay last year" is no second payer.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task What_Medicare_paid_last_year_names_no_other_insurer()
    {
        _api.Services.GetRequiredService<Snapshots>().Use(TestWorld.TwoYears);
        Foundry.Answer(NoAnswer(price: true));
        var said = Texts(await SaysAsync("How much less did Medicare pay last year?", new { id = "1", code = Cane, modifiers = NewEquipment, dateOfService = "2027-05-01", location = new { zip = Zip } }));
        Assert.StartsWith("Line 1: Medicare allows $110.00 as entered and $100.00 on 2026-05-01, $10.00 less (9.1%).", said[0], StringComparison.Ordinal);
        Assert.DoesNotContain(said, s => s.Contains("another insurer", StringComparison.Ordinal));
    }

    // A reply that cites the page that states the rule, and does not name it a second time, still has its source.
    [Theory]
    [InlineData("P1", false)]
    [InlineData("M1", true)]
    [Trait("Req", "AI-01")]
    public async Task A_rule_is_judged_by_what_the_answer_cites_where_no_source_is_named(string cited, bool noSource)
    {
        Foundry.Answer(Says(false, true, Sentence("The amount applies to new equipment.", "fact", cited)));
        Assert.Equal(noSource, (await SaysAsync("What does Medicare require for equipment?", CaneOn("1"))).GetProperty("noSource").GetBoolean());
    }

    // The engine applies the year's deductible, and the answer said no source was found.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "ADJ-05")]
    public async Task The_years_deductible_is_answered_from_the_notice_that_sets_it()
    {
        Foundry.Answer(NoAnswer(price: false));
        await SaysAsync("What is the Part B deductible this year?", CaneOn("1"));
        var sent = Unescaped();
        var record = System.Text.RegularExpressions.Regex.Match(sent, "\"id\":\"(A[0-9]+)\",\"about\":\"What is the yearly Part B deductible[?]\",\"text\":\"The Part B deductible is ([$][0-9.]+) for 2026");
        Assert.True(record.Success, sent);

        Foundry.Answer(Says(false, false, Sentence($"The yearly deductible is {record.Groups[2].Value}.", "fact", record.Groups[1].Value)));
        var answer = await SaysAsync("What is the Part B deductible this year?", CaneOn("1"));
        Assert.Equal($"The yearly deductible is {record.Groups[2].Value}.", Assert.Single(Texts(answer)));
        Assert.StartsWith("https://", Assert.Single(answer.GetProperty("citations").EnumerateArray()).GetProperty("url").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_line_asked_about_without_another_gets_its_own_answer()
    {
        var said = Texts(await SaysAsync("What would line 1 pay without line 2?", CaneOn("1"), CaneOn("2"), CaneOn("3")));
        Assert.StartsWith("Line 1, without line 2: Medicare allows $100.00", Assert.Single(said), StringComparison.Ordinal);
        Assert.Empty(Responses);
    }

    // "This year" points at no service, so the claim's code stays out of the search.
    [Fact]
    [Trait("Req", "AI-04")]
    public async Task This_year_is_no_service()
    {
        await WebLookupAsync(true);
        Foundry.Answer(NoAnswer(price: false, rule: true));
        Foundry.Searched([]);
        Assert.Equal("Which telehealth rules apply this year?", (await SaysAsync("Which telehealth rules apply this year?", CaneOn("1"))).GetProperty("searchedFor").GetString());
    }

    // A ZIP code in the question reaches the model, never web search.
    [Fact]
    [Trait("Req", "AI-04")]
    public async Task A_ZIP_code_in_a_question_stays_out_of_web_search()
    {
        await WebLookupAsync(true);
        Foundry.Answer(NoAnswer(price: false, rule: true));
        Foundry.Searched([]);
        var answer = await SaysAsync($"Which telehealth rules apply this year in ZIP code {Zip}?", CaneOn("1"));
        Assert.Equal("Which telehealth rules apply this year in ZIP code?", answer.GetProperty("searchedFor").GetString());
        Assert.DoesNotContain(Responses.Where(r => r.Contains("web_search", StringComparison.Ordinal)), r => r.Contains(Zip, StringComparison.Ordinal));
    }

    // Quotation marks were escaped for a page and again for the request: two fifths of what a question sent.
    [Fact]
    [Trait("Req", "AI-08")]
    public async Task What_is_sent_is_not_escaped_for_a_page()
    {
        Foundry.Answer(NoAnswer(price: false));
        await SaysAsync("What does the patient’s “share” mean?", CaneOn("1"));
        var input = Foundry.LastSent().Input;
        Assert.DoesNotContain("\\u0022", input, StringComparison.Ordinal);
        Assert.Contains("the patient’s “share”", input, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "CPT-05")]
    public async Task A_number_that_may_be_a_code_says_why_it_was_not_sent_and_a_ZIP_code_is_none()
    {
        // Built at run time: no Level I-shaped string is committed.
        var refused = await _client.Post(Path, new { question = $"Does {new string('9', 5)} apply here?", request = new { lines = new[] { CaneLine } } });
        Assert.StartsWith("A five-digit number can be a CPT code", (await refused.JsonAsync()).GetProperty("detail").GetString(), StringComparison.Ordinal);

        Foundry.Answer(NoAnswer(price: false));
        Assert.Equal(HttpStatusCode.OK, (await _client.Post(Path, new { question = $"Which locality is ZIP code {new string('9', 5)} in?", request = new { lines = new[] { CaneLine } } })).StatusCode);
    }

    // A place of service left open has no amount to compare with, and a bought item has no month of rental.
    [Fact]
    [Trait("Req", "AI-01")]
    public async Task A_change_that_settles_or_means_nothing_is_said_as_what_it_is()
    {
        Foundry.Answer(new { answer = Array.Empty<object>(), noSource = false, priceAgain = new { lines = FirstLine, units = (string?)null, modifiers = (string[]?)null, setting = (string?)null, rentalMonth = 4 } });
        Foundry.Answer(NoAnswer(price: true));
        var bought = Texts(await SaysAsync("What would line 1 pay in rental month 4?", CaneOn("1")));
        Assert.Equal("That change could not be priced: Line 1 is billed as bought, with modifier NU, so a rental month does not apply.", bought[0]);
        Assert.Equal("These amounts are for the claim as entered.", bought[1]);

        _api.Services.GetRequiredService<Snapshots>().Use(ForQualifyingStatus);
        Foundry.Answer(Again("1", setting: "facility"));
        Foundry.Answer(NoAnswer(price: true));
        var open = Texts(await SaysAsync("What would line 1 cost in a facility?", new { id = "1", code = PhysicianService, dateOfService = "2026-05-01", qpStatus = "notQp", location = new { zip = Zip } }, CaneOn("2")));
        Assert.StartsWith("Line 1, in a facility: Medicare allows $", Assert.Single(open), StringComparison.Ordinal);
    }

    // The steps a reason cites are written out after it, so that an answer about how or why has its numbers.
    [Fact]
    [Trait("Req", "AI-01")]
    [Trait("Req", "EXP-09")]
    public async Task Why_an_amount_is_what_it_is_shows_the_step_it_comes_from()
    {
        Foundry.Answer(Says(false, false, Sentence("Medicare pays for each unit.", "fact", "S2")));
        var said = Texts(await SaysAsync("Why is line 1 priced this way?", CaneOn("1", units: 2)));
        Assert.Equal("Medicare pays for each unit.", said[0]);
        Assert.Matches(@"^Line 1: .+ \$100\.00 × units 2 = \$200\.00\.$", said[1]);
    }

    // What the patient is told comes from pages anyone can write: a number to call is none of it.
    [Theory]
    [InlineData("It destroys a nerve. Call 800-555-0100 about it.", null)]
    [InlineData("It costs two hundred dollars.", null)]
    [InlineData("It is a cane, held in one hand.", "It is a cane, held in one hand.")]
    [Trait("Req", "AI-14")]
    public void An_explanation_gives_no_number_to_call_and_no_amount_in_words(string text, string? kept) =>
        Assert.Equal(kept, CodeExplanations.Checked(JsonSerializer.Serialize(new { text })));
}
