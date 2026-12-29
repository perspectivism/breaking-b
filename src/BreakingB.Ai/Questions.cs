using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;

namespace BreakingB.Ai;

/// <summary>A question about one estimate, or a predefined general question (AI-01, WS-05).</summary>
public sealed record QuestionBody
{
    [Description("Up to 500 characters, about the estimate in request. Send question or questionId, not both.")]
    public string? Question { get; init; }

    [Description("A predefined general question, needing no estimate: how-fee-schedules-work, what-is-allowed-amount, how-cost-sharing-works, what-modifiers-do or why-estimates-differ.")]
    public string? QuestionId { get; init; }

    [Description("The body sent to /price. Refused if any input is upload-marked.")]
    public PriceRequestBody? Request { get; init; }

    [Description("The bundleId the result returned, so the answer explains that result.")]
    public string? BundleId { get; init; }

    [Description("The line to ask about; needed when the request is too large to send whole.")]
    public string? Line { get; init; }

    [Description("A web lookup finding to ask about, besides those the request's lines use as their supplied rate: the page Breaking B fetched for it and the details that matched become context (AI-04).")]
    public Guid? FindingId { get; init; }
}

/// <summary>An answer: each sentence a cited fact or labeled interpretation (AI-01, AI-07).</summary>
public sealed record AnswerResponse
{
    [Description("Always \"AI answer\".")]
    public required string Label { get; init; }

    public required IReadOnlyList<AnswerSentence> Answer { get; init; }

    [Description("Every ID the sentences cite, checked against what Breaking B sent; nothing else is listed.")]
    public required IReadOnlyList<CitationBody> Citations { get; init; }

    [Description("True when no CMS source supports an answer.")]
    public required bool NoSource { get; init; }

    [Description("A price with changed inputs the answer needed, from the engine, with its own breakdown.")]
    public WhatIfBody? PriceAgain { get; init; }

    public string? Model { get; init; }

    public required string PromptVersion { get; init; }
}

public sealed record AnswerSentence(
    string Text,
    [property: Description("fact (cited), interpretation, or notice (Breaking B's own words).")] string Kind,
    IReadOnlyList<string> Citations);

/// <summary>What a citation points to: a trace step, a CMS passage, or a loaded file.</summary>
public sealed record CitationBody
{
    public required string Id { get; init; }

    [Description("step, result (why a line or amount was or was not priced, a label, a check or a next step), document, source or finding: a web lookup finding, with the page Breaking B fetched for it.")]
    public required string Kind { get; init; }

    public required string Title { get; init; }

    [Description("For document: the CMS address Breaking B downloaded, with the page where known; for finding: the page Breaking B fetched. Never an address a model wrote.")]
    public string? Url { get; init; }

    public string? Section { get; init; }

    public int? FirstPage { get; init; }

    public int? LastPage { get; init; }

    public string? Line { get; init; }

    public string? PaymentSystem { get; init; }

    public int? Step { get; init; }

    [Description("For source: for GET /api/v1/sources/{id}.")]
    public Guid? SourceId { get; init; }
}

/// <summary>A changed line, priced by the engine because the question needed it (AI-01).</summary>
public sealed record WhatIfBody(string Line, WhatIfChanges Changes, PriceResponse? Result, [property: Description("Why it could not be priced.")] string? Problem);

public sealed record WhatIfChanges(string? Units, IReadOnlyList<string>? Modifiers, string? Setting, int? RentalMonth);

/// <summary>Why a question was not sent: a field to correct, or AI being unavailable.</summary>
public sealed record QuestionOutcome(AnswerResponse? Answer, IReadOnlyList<FieldError> Errors, Unavailable? Problem)
{
    /// <summary>What the checks removed from the model's reply, for the evaluation (AI-08); never shown.</summary>
    public AnswerReview? Review { get; init; }
}

/// <summary>
/// The model's reply against the checks: its sentences, how many were not shown, how many of those wrote an amount the
/// engine did not produce, and the citation IDs it gave, with how many named nothing that was sent.
/// </summary>
public sealed record AnswerReview(int Sentences, int Dropped, int UnknownAmounts, int Cited, int UnknownCitations);

/// <summary>
/// Ask about this price (AI-01). The model gets the question, the trace of the result and CMS passages (AI-03), all as
/// marked data, and answers in a schema (AI-08). When it needs another number it names a changed line; the engine prices
/// it and the model is asked once more with that result. Breaking B then keeps only sentences it can check: citations
/// must be IDs it sent, a fact needs one, dollar amounts must be ones the engine produced, and addresses are removed.
/// </summary>
public sealed partial class Questions(Gate gate, DocumentSearch documents, PricingService pricing, WebLookup lookup, TimeProvider clock)
{
    public const string Feature = "question";
    public const string PromptVersion = "question-2";
    public const string Label = "AI answer";
    public const string NoSourceText = "I couldn't find a CMS source for this.";
    public const int LongestQuestion = 500;

    /// <summary>How much trace one question may send; a larger request names a line.</summary>
    public const int LongestTrace = 60_000;

    /// <summary>The general questions offered where free text is not (upload screens, WS-05).</summary>
    public static readonly IReadOnlyDictionary<string, string> Predefined = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["how-cost-sharing-works"] = "How do the Part B deductible and coinsurance work?",
        ["how-fee-schedules-work"] = "How do Medicare fee schedules work?",
        ["what-is-allowed-amount"] = "What is the Medicare allowed amount?",
        ["what-modifiers-do"] = "What do HCPCS modifiers do in pricing?",
        ["why-estimates-differ"] = "Why can an estimate differ from what Medicare pays?",
    };

    private const string Instructions =
        """
        You answer one question about Medicare Part B pricing for Breaking B, which calculated the estimate. Use only the
        data you are given: the trace steps of the estimate (IDs starting with S, or W for a changed line), the files they
        read (IDs starting with F), the result's records (IDs starting with R): why a line or an amount could or could not
        be priced, the labels on it, the checks run and what the person can do next, and CMS passages (IDs starting with
        P). To say why something was or was not priced, cite the R records that state it. Write short sentences in plain
        language for someone who is not a billing expert. Mark a sentence "fact" only when a step, record, file or passage
        you cite states it, and cite those IDs. Mark anything else "interpretation". Never write a web address. Never
        write a dollar amount that is not in a step or a record. Never calculate.
        Web lookup findings (IDs starting with G) are what Breaking B read from a web page it fetched, with passages of that
        page; cite one only for what its page states, and say whether Breaking B verified it.
        If the data does not support an answer, set noSource to true and leave answer empty.
        If answering needs the estimate with changed inputs, such as other units, modifiers, setting or rental month, set
        priceAgain to the line and the changes, leave answer empty, and you will be sent the new result. Otherwise set
        priceAgain to null.
        """;

    private const string AgainInstructions = "The changed line was priced: its steps have IDs starting with W. Answer now, and set priceAgain to null.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly AiSchema Schema = new("answer", BinaryData.FromString(
        """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["answer", "noSource", "priceAgain"],
          "properties": {
            "answer": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["text", "kind", "citations"],
                "properties": {
                  "text": { "type": "string" },
                  "kind": { "type": "string", "enum": ["fact", "interpretation"] },
                  "citations": { "type": "array", "items": { "type": "string" } }
                }
              }
            },
            "noSource": { "type": "boolean" },
            "priceAgain": {
              "anyOf": [
                { "type": "null" },
                {
                  "type": "object",
                  "additionalProperties": false,
                  "required": ["line", "units", "modifiers", "setting", "rentalMonth"],
                  "properties": {
                    "line": { "type": "string" },
                    "units": { "type": ["string", "null"] },
                    "modifiers": { "type": ["array", "null"], "items": { "type": "string" } },
                    "setting": { "type": ["string", "null"] },
                    "rentalMonth": { "type": ["integer", "null"] }
                  }
                }
              ]
            }
          }
        }
        """));

    /// <summary>The most web lookup findings one question sends as context.</summary>
    public const int MostFindings = 3;

    /// <param name="servesLevelOne">Whether the caller's channel serves Level I content (CPT-10); a Level I finding is left out otherwise.</param>
    public async Task<QuestionOutcome> AskAsync(QuestionBody body, LoadRights rights, string owner, bool servesLevelOne, CancellationToken cancellationToken)
    {
        var (question, errors) = Read(body);
        if (question is null)
        {
            return new QuestionOutcome(null, errors, null);
        }

        // Uploaded data never goes to AI, nor anything priced from it (BULK-08, WS-05).
        var request = body.Request is null ? null : body.Request with { BundleId = body.BundleId ?? body.Request.BundleId, Include = [] };
        if (request is not null && (request.Settings?.UploadMarked.Count > 0 || request.Lines.Any(l => l.UploadMarked.Count > 0)))
        {
            return new QuestionOutcome(null, [], Unavailable.Upload);
        }

        var levelOne = SemanticSearch.HasLevelOneShape(question) || (request is not null && LevelOneGate.Refusals(request.Lines).Count > 0);
        var data = new Data();
        if (request is not null)
        {
            var (explained, explainErrors) = await pricing.ExplainAsync(request);
            if (explained is null)
            {
                return new QuestionOutcome(null, explainErrors, null);
            }

            if (body.Line is not null && explained.Lines.All(l => l.Line != body.Line))
            {
                return new QuestionOutcome(null, [new FieldError("line", "Name a line of the request.")], null);
            }

            data.AddSteps(explained, body.Line, "S");
            if (explained.Supplied is { } supplied)
            {
                // The scenario with the user's supplied rates is a calculation of its own (ENG-13), cited as such.
                data.AddSteps(explained with { Lines = supplied }, body.Line, "S", "Using your supplied rate, ");
            }

            // Why each line and amount was or was not priced, from the same request and data, so an answer about a gap
            // is grounded in the engine's own reasons, not only in its steps (AI-01, RES-04, ADR 0045).
            data.AddResult(await pricing.PriceAsync(request, rights, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), Channels.Ai), body.Line);
            if (data.TraceLength > LongestTrace)
            {
                return new QuestionOutcome(null, [new FieldError("line", "The request is too large to ask about whole. Name the line to ask about.")], null);
            }
        }

        // A web finding's context is its record and the page Breaking B fetched for it, never the search (AI-01, AI-04).
        var findings = (request?.Lines ?? []).Where(l => body.Line is null || l.Id == body.Line)
            .Select(l => l.SuppliedRate is { Source: "web_lookup", FindingId: { } text } && Guid.TryParse(text, out var id) ? id : (Guid?)null)
            .Append(body.FindingId).OfType<Guid>().Distinct().Take(MostFindings);
        foreach (var id in findings)
        {
            if (await lookup.ContextAsync(id, owner, servesLevelOne, cancellationToken) is { } context)
            {
                data.AddFinding(context.Finding, context.Passages);
                levelOne |= WebLookup.LevelOne(context.Finding) || context.Passages.Any(WebFindings.MayHoldLevelOne);
            }
        }

        // Only the question finds passages: nothing from the request is sent to search.
        var passages = await documents.FindAsync(question, Feature, levelOne, servesLevelOne, cancellationToken);
        data.AddPassages(passages);
        levelOne |= passages.Any(p => p.LevelOne);
        var first = await gate.AskAsync(Ask(question, data, levelOne, again: null), cancellationToken);
        if (first.Problem is { } problem)
        {
            return new QuestionOutcome(null, [], problem);
        }

        var reply = Parse(first.Reply!.Text);
        var model = first.Reply.Model;
        WhatIfBody? whatIf = null;
        if (reply?.PriceAgain is { } change && request is not null)
        {
            whatIf = await PriceAgainAsync(request, change, rights);
            if (whatIf.Result is not null && (await pricing.ExplainAsync(Changed(request, change)!)).Result is { } again)
            {
                data.AddSteps(again, change.Line, "W");
            }

            var second = await gate.AskAsync(Ask(question, data, levelOne, whatIf), cancellationToken);
            if (second.Problem is { } againProblem)
            {
                return new QuestionOutcome(null, [], againProblem);
            }

            reply = Parse(second.Reply!.Text);
            model = second.Reply.Model;
        }

        var (answer, review) = Check(reply, data, whatIf, model);
        return new QuestionOutcome(answer, [], null) { Review = review };
    }

    private static (string? Question, IReadOnlyList<FieldError> Errors) Read(QuestionBody body)
    {
        if ((body.Question is null) == (body.QuestionId is null))
        {
            return (null, [new FieldError("question", "Send question or questionId.")]);
        }

        if (body.QuestionId is { } id)
        {
            return Predefined.TryGetValue(id, out var text)
                ? (text, [])
                : (null, [new FieldError("questionId", $"Use one of: {string.Join(", ", Predefined.Keys.Order(StringComparer.Ordinal))}.")]);
        }

        var question = body.Question!.Trim();
        if (question.Length is 0 or > LongestQuestion)
        {
            return (null, [new FieldError("question", $"Enter 1 to {LongestQuestion} characters.")]);
        }

        return body.Request is null ? (null, [new FieldError("request", "Send the estimate the question is about.")]) : (question, []);
    }

    private static AiRequest Ask(string question, Data data, bool levelOne, WhatIfBody? again)
    {
        var parts = new List<AiPart>
        {
            new("question", question), new("steps", data.StepsJson()), new("result", data.ResultsJson()), new("files", data.FilesJson()), new("passages", data.PassagesJson()) { Document = true },
        };
        if (data.HasFindings)
        {
            parts.Add(new AiPart("findings", data.FindingsJson()) { Document = true });
        }

        if (again is not null)
        {
            parts.Add(new AiPart("priceAgain", JsonSerializer.Serialize(new { again.Line, again.Changes, again.Problem }, Json)));
        }

        return new AiRequest(Feature, ModelRoles.Explanations, PromptVersion, again is null ? Instructions : Instructions + "\n" + AgainInstructions, parts)
        {
            LevelOne = levelOne,
            Schema = Schema,
        };
    }

    private async Task<WhatIfBody> PriceAgainAsync(PriceRequestBody request, Reply.Change change, LoadRights rights)
    {
        // Model text may hold anything, Level I content included: only a known line and values the engine
        // can take go back to the model and the page (CPT-05).
        var line = request.Lines.Any(l => l.Id == change.Line) ? change.Line : string.Empty;
        var changes = new WhatIfChanges(
            decimal.TryParse(change.Units, NumberStyles.Number, CultureInfo.InvariantCulture, out _) ? change.Units : null,
            change.Modifiers?.Where(CodeShape.IsLevelTwoModifier).ToList(),
            change.Setting is "facility" or "nonFacility" or AscSystem.Setting or CriticalAccess.Setting or OppsSystem.Setting ? change.Setting : null,
            change.RentalMonth);
        if (Changed(request, change) is not { } changed)
        {
            return new WhatIfBody(line, changes, null, "The changes asked for are not ones Breaking B can price.");
        }

        var outcome = await pricing.PriceAsync(changed with { Include = [] }, rights, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), Channels.Ai);
        return outcome.Result is { } result
            ? new WhatIfBody(line, changes, result, null)
            : new WhatIfBody(line, changes, null, outcome.Unpriced?.Detail ?? string.Join(" ", outcome.Errors.Select(e => e.Message)));
    }

    /// <summary>The request with one line changed, or null when the change names no line or is not a valid one.</summary>
    private static PriceRequestBody? Changed(PriceRequestBody request, Reply.Change change)
    {
        var index = request.Lines.ToList().FindIndex(l => l.Id == change.Line);
        if (index < 0)
        {
            return null;
        }

        var line = request.Lines[index];
        if (change.Units is { } units)
        {
            if (!decimal.TryParse(units, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) || value <= 0)
            {
                return null;
            }

            line = line with { Units = value };
        }

        // Level II modifiers only: a model never adds Level I content to a request (CPT-05).
        if (change.Modifiers is { } modifiers)
        {
            if (modifiers.Count > 4 || !modifiers.All(CodeShape.IsLevelTwoModifier))
            {
                return null;
            }

            line = line with { Modifiers = modifiers };
        }

        if (change.Setting is { } setting)
        {
            line = line with { Setting = setting };
        }

        if (change.RentalMonth is { } month)
        {
            if (month is < 1 or > 99)
            {
                return null;
            }

            line = line with { RentalMonth = month };
        }

        var lines = request.Lines.ToList();
        lines[index] = line;
        return request with { Lines = lines, BundleId = request.BundleId };
    }

    private static Reply? Parse(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<Reply>(text, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Keeps only what Breaking B can stand behind (AI-07, ai.md Safeguards).</summary>
    private static (AnswerResponse Answer, AnswerReview Review) Check(Reply? reply, Data data, WhatIfBody? whatIf, string? model)
    {
        var kept = new List<AnswerSentence>();
        int cited = 0, unknownCitations = 0, unknownAmounts = 0;
        foreach (var sentence in reply?.Answer ?? [])
        {
            var text = Address().Replace(sentence.Text ?? "", "").Trim();
            text = Spaces().Replace(text, " ");
            var given = (sentence.Citations ?? []).Distinct(StringComparer.Ordinal).ToList();
            var citations = given.Where(data.Citations.ContainsKey).ToList();
            (cited, unknownCitations) = (cited + given.Count, unknownCitations + given.Count - citations.Count);
            var kind = sentence.Kind == "fact" && citations.Count > 0 ? "fact" : sentence.Kind == "interpretation" ? "interpretation" : null;
            var amountsKnown = data.AmountsKnown(text, citations);
            unknownAmounts += amountsKnown ? 0 : 1;
            if (text.Length == 0 || kind is null || !amountsKnown)
            {
                continue;
            }

            kept.Add(new AnswerSentence(text, kind, citations));
        }

        var noSource = reply is null || reply.NoSource || kept.All(s => s.Kind != "fact");

        var sentences = reply?.Answer?.Count ?? 0;
        var review = new AnswerReview(sentences, sentences - kept.Count, unknownAmounts, cited, unknownCitations);
        if (noSource)
        {
            kept.Insert(0, new AnswerSentence(NoSourceText, "notice", []));
        }

        return (new AnswerResponse
        {
            Label = Label,
            Answer = kept,
            Citations = [.. kept.SelectMany(s => s.Citations).Distinct(StringComparer.Ordinal).Select(id => data.Citations[id])],
            NoSource = noSource,
            PriceAgain = whatIf,
            Model = model,
            PromptVersion = PromptVersion,
        }, review);
    }

    // An address a model wrote has no authority and is never shown (AI-07): links, and bare names with a path or a
    // common top-level domain.
    [GeneratedRegex(@"(?:https?://|www\.)\S+|\b[\w-]+(?:\.[\w-]+)*\.(?:gov|com|org|net|edu|io|us)\b(?:/\S*)?", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    // An amount of money in any common form: $80, 80 dollars, USD 80 or 80 USD.
    [GeneratedRegex(@"\$\s?(?<n>[0-9][0-9,]*(?:\.[0-9]+)?)|(?<![0-9.,])(?<n>[0-9][0-9,]*(?:\.[0-9]+)?)\s*(?:dollars?|usd)\b|\busd\s*(?<n>[0-9][0-9,]*(?:\.[0-9]+)?)", RegexOptions.IgnoreCase)]
    internal static partial Regex Dollars();

    // The same amount without its currency: the number a word for money leads to, such as "pays 80" or "allowed amount is
    // 412.37", unless it counts something else or is a year.
    [GeneratedRegex(
        @"\b(?:allowed|amounts?|charges?|co-?insurance|co-?payments?|costs?|deductible|fees?|owes?|paid|payments?|pays?|prices?|rates?|totals?)\s*(?:(?:a|about|amount|are|at|be|becomes|comes|for|is|just|now|of|only|out|this|to|was|will|would)\s+|[:=]\s*){0,5}(?<n>[0-9][0-9,]*(?:\.[0-9]+)?)(?![0-9,]*(?:\.?[0-9]|\s*(?:%|-?(?:claims?|codes?|days?|hours?|lines?|miles?|minutes?|modifiers?|months?|percent|services?|times|units?|visits?|years?)\b)))(?<!(?<![0-9,.])(?:19|20)[0-9]{2})",
        RegexOptions.IgnoreCase)]
    internal static partial Regex MoneyWords();

    // Any number with a fraction, other than one that names a place in a document, such as section 20.2 or 42 CFR 414.22.
    [GeneratedRegex(@"(?<![\w.,]|\b(?:CFR|chapters?|parts?|sections?|tables?|version)\s*|§\s*)(?<n>[0-9][0-9,]*\.[0-9]+)(?!\w|\.[0-9])(?<p>\s*(?:%|percent\b))?", RegexOptions.IgnoreCase)]
    private static partial Regex Fractions();

    [GeneratedRegex(@"[0-9][0-9,]*(?:\.[0-9]+)?")]
    private static partial Regex Numbers();

    /// <summary>What the model is sent, and what each ID it may cite stands for.</summary>
    internal sealed class Data
    {
        private readonly List<object> _steps = [];
        private readonly List<object> _files = [];
        private readonly List<object> _passages = [];
        private readonly Dictionary<Guid, string> _fileIds = [];
        private readonly HashSet<decimal> _amounts = [];

        // Each web finding's amount, by its citation ID.
        private readonly Dictionary<string, decimal> _findingAmounts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<decimal>> _passageNumbers = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

        public Dictionary<string, CitationBody> Citations { get; } = new(StringComparer.Ordinal);

        public int TraceLength => StepsJson().Length + FilesJson().Length + ResultsJson().Length;

        private readonly List<object> _results = [];

        public string ResultsJson() => JsonSerializer.Serialize(_results, Json);

        /// <summary>
        /// The result's records, citable as R1, R2 and so on: why a line or amount is unavailable, what needs attention
        /// and its next steps, the labels, the checks and the state of loading missing data. Its amounts are the
        /// engine's, so an answer may state them.
        /// </summary>
        public void AddResult(PricingOutcome outcome, string? only)
        {
            if (outcome.Unpriced is { } unpriced)
            {
                Add(unpriced.Line, "why it could not be priced", unpriced.Detail, new
                {
                    reason = unpriced.Reason,
                    availablePricingDates = Ranges(unpriced.AvailablePricingDates),
                    nextSteps = unpriced.NextSteps.Select(s => s.Action),
                    dataLoad = unpriced.Data?.Outcome,
                });
                return;
            }

            if (outcome.Result is not { } result)
            {
                return;
            }

            AddLines(result.Lines, result.Labels, string.Empty, only);
            if (result.Provisional is { } provisional)
            {
                AddLines(provisional.Lines, provisional.Labels, "estimate with earlier rates, ", only);
            }

            if (result.Supplied is { } supplied)
            {
                AddLines(supplied.Lines, supplied.Labels, "estimate with your supplied rate, ", only);
            }
        }

        private void AddLines(IReadOnlyList<LineBodyResult> lines, IReadOnlyList<ReasonBody> labels, string scenario, string? only)
        {
            foreach (var line in lines.Where(l => only is null || l.Id == only))
            {
                if (line.Unavailable is { } why)
                {
                    Add(line.Id, scenario + "why it could not be priced", why.Text, new { reason = why.Reason, availablePricingDates = Ranges(line.AvailablePricingDates), dataLoad = line.Data?.Outcome });
                }

                foreach (var item in line.Attention)
                {
                    Add(line.Id, scenario + "needs attention", item.Text, new { reason = item.Reason, affects = item.Affects, nextSteps = item.NextSteps.Select(s => s.Action) });
                }

                foreach (var estimate in line.Estimates)
                {
                    var system = estimate.PaymentSystem;
                    foreach (var (kind, amount) in estimate.Amounts)
                    {
                        if (amount.Value is { } value)
                        {
                            Remember(value);
                        }

                        foreach (var met in amount.Scenarios ?? [])
                        {
                            Remember(met.Value);
                        }

                        if (amount is { Status: "unavailable", Reason: { } gap })
                        {
                            Add(line.Id, scenario + $"{system}, why the {kind} amount is unavailable", gap.Text, new { paymentSystem = system, amount = kind, reason = gap.Reason });
                        }
                    }

                    foreach (var label in estimate.Facts.Defaults)
                    {
                        Add(line.Id, scenario + $"{system}, label", label.Text, new { paymentSystem = system, reason = label.Reason });
                    }

                    foreach (var item in estimate.Attention)
                    {
                        Add(line.Id, scenario + $"{system}, needs attention", item.Text, new { paymentSystem = system, reason = item.Reason, affects = item.Affects, nextSteps = item.NextSteps.Select(s => s.Action) });
                    }

                    foreach (var check in estimate.Checks)
                    {
                        Add(line.Id, scenario + $"{system}, check {check.Check}", $"{check.Check}: {check.Status}", new
                        {
                            paymentSystem = system,
                            check = check.Check,
                            status = check.Status,
                            reasons = check.Reasons.Select(r => r.Text),
                            findings = check.Findings.Select(f => f.Text),
                        });
                    }
                }
            }

            foreach (var label in labels)
            {
                Add(null, scenario + "label on the whole result", label.Text, new { reason = label.Reason });
            }
        }

        private void Add(string? line, string what, string text, object details)
        {
            var id = $"R{_results.Count + 1}";
            Citations[id] = new CitationBody { Id = id, Kind = "result", Title = line is null ? $"Result, {what}: {text}" : $"Line {line}, {what}: {text}", Line = line };
            _results.Add(new { id, line, what, text, details });
        }

        private static IEnumerable<string> Ranges(IReadOnlyList<DateRangeBody> ranges) =>
            ranges.Select(r => $"{r.From:yyyy-MM-dd} to {r.To:yyyy-MM-dd}");

        public void AddSteps(ExplanationResponse explained, string? only, string prefix, string scenario = "")
        {
            var n = _counts.GetValueOrDefault(prefix);
            foreach (var line in explained.Lines.Where(l => only is null || l.Line == only))
            {
                foreach (var estimate in line.Estimates)
                {
                    foreach (var step in estimate.Trace)
                    {
                        var id = $"{prefix}{++n}";
                        _counts[prefix] = n;
                        Citations[id] = new CitationBody
                        {
                            Id = id,
                            Kind = "step",
                            Title = $"{scenario}Step {step.Step}: {step.Formula}",
                            Line = line.Line,
                            PaymentSystem = estimate.PaymentSystem,
                            Step = step.Step,
                        };
                        foreach (var value in step.Inputs.Append(step.Result).Where(v => v.Format == "dollars"))
                        {
                            Remember(value.Value);
                        }

                        _steps.Add(new
                        {
                            id,
                            scenario = scenario.Length == 0 ? null : "with the user's supplied rate",
                            line = line.Line,
                            paymentSystem = estimate.PaymentSystem,
                            setting = estimate.Setting,
                            rule = step.Rule,
                            operation = step.Operation,
                            formula = step.Formula,
                            substituted = step.Substituted,
                            inputs = step.Inputs.Select(v => new { v.Name, v.Value, v.Format, file = File(v.Source) }),
                            facts = step.Facts.Select(f => new { f.Name, f.Value, file = File(f.Source) }),
                            result = new { step.Result.Name, step.Result.Value, step.Result.Format },
                        });
                    }
                }
            }
        }

        private readonly List<object> _findings = [];

        public bool HasFindings => _findings.Count > 0;

        /// <summary>A web lookup finding, citable as G1, G2 and so on, with its page's link from the provenance records.</summary>
        public void AddFinding(FindingBody finding, IReadOnlyList<string> passages)
        {
            var id = $"G{_findings.Count + 1}";
            Citations[id] = new CitationBody
            {
                Id = id,
                Kind = "finding",
                Title = $"{finding.Source.Publisher}, found by web lookup ({finding.Status}), retrieved {finding.Source.RetrievedAt:yyyy-MM-dd}",
                Url = finding.Source.Url.AbsoluteUri,
                Line = finding.Line,
            };
            if (finding.Amount is { } amount && Parse(amount) is { } value)
            {
                _findingAmounts[id] = value;
            }

            _findings.Add(new
            {
                id,
                finding.Kind,
                finding.Status,
                finding.Code,
                finding.Description,
                finding.Amount,
                finding.AmountType,
                finding.Unit,
                finding.EffectiveFrom,
                finding.EffectiveTo,
                finding.State,
                finding.Locality,
                finding.Setting,
                finding.Modifiers,
                finding.UnverifiedBecause,
                finding.Quote,
                publisher = finding.Source.Publisher,
                passages,
            });
        }

        public string FindingsJson() => JsonSerializer.Serialize(_findings, Json);

        public void AddPassages(IReadOnlyList<Passage> passages)
        {
            foreach (var passage in passages)
            {
                var id = $"P{_passages.Count + 1}";
                var url = passage.Url.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? $"{passage.Url}#page={passage.FirstPage}" : passage.Url;
                Citations[id] = new CitationBody
                {
                    Id = id,
                    Kind = "document",
                    Title = passage.Title,
                    Url = url,
                    Section = passage.Section ?? passage.Heading,
                    FirstPage = passage.FirstPage,
                    LastPage = passage.LastPage,
                };
                _passageNumbers[id] = In(passage.Text);
                _passages.Add(new { id, document = passage.Title, section = passage.Section, heading = passage.Heading, text = passage.Text });
            }
        }

        public string StepsJson() => JsonSerializer.Serialize(_steps, Json);

        public string FilesJson() => JsonSerializer.Serialize(_files, Json);

        public string PassagesJson() => JsonSerializer.Serialize(_passages, Json);

        /// <summary>
        /// Whether every amount of money in the text is one the engine produced, or the amount of a web finding the sentence
        /// itself cites, so a finding's amount is never told as part of a calculation (ai.md: invented prices). An amount
        /// without its currency counts too: a number after a word for money, or any with a fraction, must be one of the
        /// calculation's own, or stand in a passage the sentence cites.
        /// </summary>
        public bool AmountsKnown(string text, IReadOnlyList<string> citations)
        {
            var calculated = In(StepsJson() + ResultsJson());
            var quoted = citations.SelectMany(c => _passageNumbers.GetValueOrDefault(c) ?? []).ToHashSet();
            return Dollars().Matches(text).All(m => Parse(m.Groups["n"].Value) is { } n && Amount(n))
                && MoneyWords().Matches(text).All(m => Parse(m.Groups["n"].Value) is { } n && (Amount(n) || calculated.Contains(n)))
                && Fractions().Matches(text).All(m => Parse(m.Groups["n"].Value) is { } n
                    && (Amount(n) || calculated.Contains(n) || quoted.Contains(n) || (m.Groups["p"].Success && calculated.Contains(n / 100))));

            bool Amount(decimal n) => _amounts.Contains(n) || citations.Any(c => _findingAmounts.TryGetValue(c, out var found) && found == n);
        }

        private static HashSet<decimal> In(string text) => [.. Numbers().Matches(text).Select(m => Parse(m.Value)).OfType<decimal>()];

        private void Remember(string value)
        {
            if (Parse(value) is { } amount)
            {
                _amounts.Add(amount);
            }
        }

        private static decimal? Parse(string value) =>
            decimal.TryParse(value.Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ? amount : null;

        private string? File(SourceBody source)
        {
            if (source is not { Kind: "file", SourceId: { } sourceId })
            {
                return null;
            }

            if (!_fileIds.TryGetValue(sourceId, out var id))
            {
                id = $"F{_fileIds.Count + 1}";
                _fileIds[sourceId] = id;
                Citations[id] = new CitationBody { Id = id, Kind = "source", Title = source.File ?? source.Dataset ?? "CMS file", SourceId = sourceId };
                _files.Add(new { id, dataset = source.Dataset, release = source.Release, file = source.File });
            }

            return id;
        }
    }

    /// <summary>The model's reply, as the schema requires it.</summary>
    internal sealed record Reply(IReadOnlyList<Reply.Sentence>? Answer, bool NoSource, Reply.Change? PriceAgain)
    {
        internal sealed record Sentence(string? Text, string? Kind, IReadOnlyList<string>? Citations);

        internal sealed record Change(string Line, string? Units, IReadOnlyList<string>? Modifiers, string? Setting, int? RentalMonth);
    }
}
