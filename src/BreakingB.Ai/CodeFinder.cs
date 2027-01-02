using System.Text.Json;
using System.Text.RegularExpressions;
using BreakingB.Admin;
using BreakingB.Catalog;
using BreakingB.Engine;
using Npgsql;

namespace BreakingB.Ai;

/// <summary>
/// Finds the loaded codes for a service someone named in their own words: in Find a code with AI, before any web search is
/// paid for (AI-04), and in a question about an estimate (AI-01). The
/// model only words the service as code descriptions do and picks from what was found; Breaking B's own search says which
/// codes there are, so a code never comes from the model.
/// </summary>
public sealed partial class CodeFinder(NpgsqlDataSource database, Gate gate, SemanticSearch search, TimeProvider clock)
{
    public const string PromptVersion = "code-finder-3";

    /// <summary>The most wordings searched for besides the person's own, and the most codes the model picks from.</summary>
    public const int MostNames = 4;
    public const int MostCodes = 25;

    /// <summary>The most codes shown: enough for each region or size a service has codes for.</summary>
    public const int MostPicked = 8;

    private const int LongestName = 150;

    private const string NameInstructions =
        """
        The user message holds a medical service, procedure, test, drug or item as a person typed it, often with
        abbreviations or everyday words. Write up to four searches that would find it in a list of official billing code
        descriptions: abbreviations written out, the standard name, and the technical wording such descriptions use for the
        same service, including older names for it. Two to eight words each, the best first. Keep the body part, side, type
        and size the person gave, and add none; when they named no body region and the service has codes for several, word the
        searches so that they find each region's. Never write a code. Return no searches when the words name no service or item.
        """;

    private const string QuestionInstructions =
        """
        The user message holds a question a person typed about a medical claim, and the lines of the claim, each with its
        code and what the code is for. Decide whether the question asks which billing code is for some service or item,
        in any words: "what's the code for lumbar?", "what about the left side?" and "which code if it is two levels?" do.
        If it does not, set asksForCode and onlyCode to false, service to null and searches to an empty list.
        If it does, set asksForCode to true. Set service to a short name of the service the person wants the code for, in
        plain words. Take whatever the question leaves out from the line it fits best: "what's the code for lumbar?"
        on a claim with a cervical procedure and a walker wants the same procedure, done the same way, for the lumbar spine. Write up to four searches that would
        find it in a list of official billing code descriptions, the best first: the wording that line's description uses,
        changed as the question asks, then the standard name and any older names. Two to twelve words each. Never write a
        code there. Set onlyCode to true when the question asks for nothing besides the code.
        In every case, set standalone to the question worded so that someone who has not seen the claim understands it: where
        it says "this", "it", "the procedure" or "line 1", name the service that line's code is for, in plain words and with
        the code. Keep everything else as typed, and add no other fact of the claim. Set it to null when the question already
        makes sense alone or is about no service.
        """;

    private const string PickInstructions =
        """
        The first part holds what a person typed, the second the service or item they want the billing code for, and the
        third the codes a search found, each with an ID such as C1. Return the IDs of the codes that are for that service or
        item, the best first, at most eight. Many descriptions are clipped and abbreviated: read them with what you know of
        the code itself. Include its add-on codes. Leave out codes for another body part, another service
        or another item. When the person did not say which body region, side or size, include the codes for each one the list
        has, not only for one. When several codes have the same description, use what you know of them to take the ones for
        what was asked and leave out the rest, such as those for another size of joint. Take a code for the service in general when none is for the exact case, such as
        how the injury came about or how old the patient is. Return none only when no code is for that service.
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly AiSchema NameSchema = new("code_searches", BinaryData.FromString(
        """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["searches"],
          "properties": { "searches": { "type": "array", "items": { "type": "string" } } }
        }
        """));

    private static readonly AiSchema QuestionSchema = new("code_question", BinaryData.FromString(
        """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["asksForCode", "service", "searches", "onlyCode", "standalone"],
          "properties": {
            "asksForCode": { "type": "boolean" },
            "service": { "type": ["string", "null"] },
            "searches": { "type": "array", "items": { "type": "string" } },
            "onlyCode": { "type": "boolean" },
            "standalone": { "type": ["string", "null"] }
          }
        }
        """));

    private static readonly AiSchema PickSchema = new("code_choice", BinaryData.FromString(
        """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["ids"],
          "properties": { "ids": { "type": "array", "items": { "type": "string" } } }
        }
        """));

    /// <summary>
    /// What was found: the codes picked, best first; the closest others, when none was picked; the wordings searched for;
    /// and why the model could not be asked. For a question, whether it asks for a code, for what, and for nothing else.
    /// </summary>
    public sealed record Found(IReadOnlyList<SearchItem> Codes, IReadOnlyList<SearchItem> Closest, IReadOnlyList<string> Names, Unavailable? Problem)
    {
        public bool AsksForCode { get; init; } = true;

        public string? Service { get; init; }

        public bool OnlyCode { get; init; }

        public string? Model { get; init; }

        /// <summary>The question with the service it is about named, for a search by someone who does not see the claim; null when it needs none.</summary>
        public string? Standalone { get; init; }

        public static Found Not(Unavailable? problem) => new([], [], [], problem) { AsksForCode = false };
    }

    /// <summary>The codes for a service named in a person's own words.</summary>
    /// <param name="servesLevelOne">Whether the caller's channel serves Level I content (CPT-10).</param>
    public async Task<Found> ForWordsAsync(string phrase, DateOnly date, bool servesLevelOne, CancellationToken cancellationToken)
    {
        bool mayQuoteLevelOne;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            mayQuoteLevelOne = servesLevelOne && (await CptState.ReadAsync(connection, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))).MaySend(Destinations.Foundry);
        }

        var asked = new AiPart("service", JsonSerializer.Serialize(new { typed = phrase }, Json));
        var levelOne = WebFindings.MayHoldLevelOne(phrase);
        var named = await gate.AskAsync(Request(NameInstructions, [asked], NameSchema, levelOne), cancellationToken);
        return named.Problem is { } problem
            ? Found.Not(problem)
            : await PickAsync(asked, phrase, Names(Read<Named>(named.Reply!.Text)?.Searches), [], date, levelOne, mayQuoteLevelOne, cancellationToken);
    }

    /// <summary>
    /// The codes a question about a claim asks for, if it asks for any. This is asked on its own, before the answer, since
    /// a model that is to answer tends to answer from the claim instead of asking for a search.
    /// </summary>
    /// <param name="lines">The codes the question can be about, each with its description where it may be sent.</param>
    public async Task<Found> ForQuestionAsync(string question, IReadOnlyList<(string Code, string? Description)> lines, DateOnly date, bool mayQuoteLevelOne, CancellationToken cancellationToken)
    {
        var asked = new AiPart("question", JsonSerializer.Serialize(new { question, lines = lines.Select(l => new { l.Code, l.Description }) }, Json));
        var levelOne = WebFindings.MayHoldLevelOne(Questions.WithoutZip(question)) || lines.Any(l => CodeShape.IsLevelOne(l.Code));
        var read = await gate.AskAsync(Request(QuestionInstructions, [asked], QuestionSchema, levelOne), cancellationToken);
        if (read.Problem is { } problem)
        {
            return Found.Not(problem);
        }

        var wants = Read<Wants>(read.Reply!.Text);
        var service = Clean(wants?.Service);
        var names = Names(wants?.Searches);
        var standalone = Alone(wants?.Standalone, question, lines);
        if (wants?.AsksForCode != true || (service is null && names.Count == 0))
        {
            return Found.Not(null) with { Standalone = standalone };
        }

        // A line's own description finds the codes beside it: the same procedure for another part of the body. With several
        // lines, only that of the one the wanted service shares the most words with.
        var words = Shares(string.Join(' ', names.Prepend(service ?? "")));
        var beside = lines.Select(l => l.Description).OfType<string>().Select(d => (Text: d, Score: Shares(d).Count(words.Contains)))
            .Where(d => lines.Count == 1 || d.Score > 0).OrderByDescending(d => d.Score).Select(d => d.Text).Take(1).ToList();
        var found = await PickAsync(asked, service ?? names[0], names, beside, date, levelOne, mayQuoteLevelOne, cancellationToken);
        return found with { Service = service ?? names[0], OnlyCode = wants.OnlyCode, Standalone = standalone, Closest = [.. found.Closest.Where(i => lines.All(l => l.Code != i.Code))] };

        static HashSet<string> Shares(string text) => [.. Token().Matches(text.ToUpperInvariant()).Select(m => m.Value).Where(w => w.Length > 3)];
    }

    private async Task<Found> PickAsync(
        AiPart asked, string words, IReadOnlyList<string> names, IReadOnlyList<string> also, DateOnly date, bool levelOne, bool mayQuoteLevelOne, CancellationToken cancellationToken)
    {
        // Each wording's results, combined by rank as text and meaning are: a code several wordings find comes first.
        var results = await Task.WhenAll(names.Prepend(words).Concat(also).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(w => search.CodesAsync(w, date, mayQuoteLevelOne, cancellationToken)));
        var scores = new Dictionary<string, (double Score, SearchItem Item)>(StringComparer.Ordinal);
        foreach (var items in results.Select(r => r.Items))
        {
            for (var rank = 0; rank < items.Count; rank++)
            {
                scores[items[rank].Code] = (scores.GetValueOrDefault(items[rank].Code).Score + SemanticSearch.Score(rank), items[rank]);
            }
        }

        var found = scores.Values.OrderByDescending(s => s.Score).ThenBy(s => s.Item.Code, StringComparer.Ordinal).Take(MostCodes).Select(s => s.Item).ToList();
        if (found.Count == 0)
        {
            return new Found([], [], names, null);
        }

        var codes = new AiPart("codes", JsonSerializer.Serialize(found.Select((item, i) => new { id = $"C{i + 1}", item.Code, item.Description, item.ShortDescription }), Json));
        var picked = await gate.AskAsync(
            Request(PickInstructions, [asked, new AiPart("wanted", JsonSerializer.Serialize(new { service = words }, Json)), codes], PickSchema, levelOne || found.Any(i => CodeShape.IsLevelOne(i.Code))),
            cancellationToken);
        if (picked.Problem is { } problem)
        {
            return new Found([], [], names, problem);
        }

        // Only what was sent counts, by its ID or, as a model may write in its place, by the code.
        var sent = found.SelectMany((item, i) => new[] { (Key: $"C{i + 1}", Item: item), (Key: item.Code, Item: item) }).ToDictionary(x => x.Key, x => x.Item, StringComparer.OrdinalIgnoreCase);
        var chosen = (Read<Picked>(picked.Reply!.Text)?.Ids ?? []).Select(id => sent.GetValueOrDefault(id.Trim())).OfType<SearchItem>().DistinctBy(i => i.Code).Take(MostPicked).ToList();
        if (chosen.Count == 0)
        {
            // What the words themselves name is no guess: asked the same thing three times, a model picked the codes once
            // and none of them twice.
            chosen = [.. results[0].Items.Where(i => i.Matched is "exact" or "group").Take(MostPicked)];
        }

        return new Found(chosen, chosen.Count > 0 ? [] : [.. found.Take(WebFindings.MostCandidates)], names, null) { Model = picked.Reply.Model };
    }

    private static AiRequest Request(string instructions, IReadOnlyList<AiPart> parts, AiSchema schema, bool levelOne) =>
        new(WebLookup.Feature, ModelRoles.Explanations, PromptVersion, instructions, parts) { LevelOne = levelOne, Schema = schema };

    private static List<string> Names(IReadOnlyList<string>? searches) =>
        [.. (searches ?? []).Select(Clean).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(MostNames)];

    // Words a model wrote: short, with no code, amount or address.
    private static string? Clean(string? words) =>
        WebFindings.Clean(words ?? "") is { Length: > 0 and <= LongestName } text && !NamesCode(text) && text.AsSpan().IndexOfAny('$', '/') < 0 ? text : null;

    // The question worded anew: short, without an address or amount, and with no code that is not on the claim or in the question.
    private static string? Alone(string? words, string question, IReadOnlyList<(string Code, string? Description)> lines)
    {
        var text = string.Join(' ', (words ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length is 0 or > Questions.LongestQuestion || text.Contains('$', StringComparison.Ordinal) || text.Contains("://", StringComparison.Ordinal) || text.Equals(question, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var known = Token().Matches(question.ToUpperInvariant()).Select(m => m.Value).Concat(lines.Select(l => l.Code)).ToHashSet(StringComparer.Ordinal);
        return Token().Matches(text.ToUpperInvariant()).All(t => known.Contains(t.Value) || !(CodeShape.IsLevelOne(t.Value) || CodeShape.IsLevelTwo(t.Value))) ? text : null;
    }

    // The model may not name a code, not even as words to search for.
    private static bool NamesCode(string words) =>
        Token().Matches(words.ToUpperInvariant()).Any(t => CodeShape.IsLevelOne(t.Value) || CodeShape.IsLevelTwo(t.Value));

    private static T? Read<T>(string text)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(text, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex("[A-Z0-9]+")]
    private static partial Regex Token();

    private sealed record Wants(bool AsksForCode, string? Service, IReadOnlyList<string>? Searches, bool OnlyCode, string? Standalone = null);

    private sealed record Named(IReadOnlyList<string>? Searches);

    private sealed record Picked(IReadOnlyList<string>? Ids);
}
