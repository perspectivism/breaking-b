using System.ComponentModel;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using BreakingB.Admin;
using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Npgsql;

namespace BreakingB.Ai;

/// <summary>A question about one estimate, or a predefined general question (AI-01, WS-05).</summary>
public sealed record QuestionBody
{
    [Description("Up to 500 characters, about the estimate in request. Send question or questionId, not both.")]
    public string? Question { get; init; }

    [Description("A predefined general question, answered in Breaking B's own words with CMS links and no AI, so it needs no estimate: how-appeals-work, how-cost-sharing-works, how-fee-schedules-work, how-long-to-file, what-is-allowed-amount, what-modifiers-do, when-to-give-an-abn or why-estimates-differ.")]
    public string? QuestionId { get; init; }

    [Description("The body sent to /price. Refused if any input is upload-marked.")]
    public PriceRequestBody? Request { get; init; }

    [Description("The bundleId the result returned, so the answer explains that result.")]
    public string? BundleId { get; init; }

    [Description("Limits the question to one line. Leave it out to ask about the whole claim: a claim too large to send whole is sent with every line's amounts, and the steps of the lines the question names first.")]
    public string? Line { get; init; }

    [Description("A web lookup finding to ask about, besides those the request's lines use as their supplied rate: the page Breaking B fetched for it and the details that matched become context (AI-04).")]
    public Guid? FindingId { get; init; }
}

/// <summary>An answer: each sentence a cited fact or labeled interpretation (AI-01, AI-07).</summary>
public sealed record AnswerResponse
{
    [Description("\"AI answer\", or \"Breaking B's answer\" for a predefined question, which no AI writes.")]
    public required string Label { get; init; }

    public required IReadOnlyList<AnswerSentence> Answer { get; init; }

    [Description("Every ID the sentences cite, checked against what Breaking B sent; nothing else is listed, and a source is listed once.")]
    public required IReadOnlyList<CitationBody> Citations { get; init; }

    [Description("True when nothing supports an answer: answer then holds only a notice that says so and where Breaking B looked.")]
    public required bool NoSource { get; init; }

    [Description("Codes that answer the question, found by Breaking B's own code search for the line's date of service, each with its loaded description. None is written by AI.")]
    public IReadOnlyList<SearchItem> Codes { get; init; } = [];

    [Description("Whether the question was also searched on the web, because nothing Breaking B holds answered it and web lookup is on (AI-04).")]
    public bool WebSearched { get; init; }

    [Description("What the web was searched for: the question, with the service it is about named by its code and description where it says only \"this\" or \"line 1\". Nothing else is sent. Null when it was not searched.")]
    public string? SearchedFor { get; init; }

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

    [Description("step, result (a line of the claim, or why a line or amount was or was not priced, a label, a check or a next step), code (one of codes), document, source or finding: a web lookup finding, with the page Breaking B fetched for it.")]
    public required string Kind { get; init; }

    public required string Title { get; init; }

    [Description("For document: the address of the CMS page or file Breaking B downloaded or took a written answer from, or of the CMS or Medicare contractor page it fetched for the question, with the page where known; for finding: the page Breaking B fetched. Never an address a model wrote.")]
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
public sealed record WhatIfBody(string Line, WhatIfChanges Changes, PriceResponse? Result, [property: Description("Why it could not be priced.")] string? Problem)
{
    [Description("Every line changed, line first: several when the question changes more than one, or another date of service was priced for the claim.")]
    public IReadOnlyList<string> Lines { get; init; } = [];
}

public sealed record WhatIfChanges(
    string? Units,
    IReadOnlyList<string>? Modifiers,
    string? Setting,
    int? RentalMonth,
    [property: Description("Another date of service, such as a year earlier, for this line and every line with the same date.")] DateOnly? DateOfService = null)
{
    [Description("How many of the line's modifiers that are not Level II were kept beside modifiers; their names stay out of AI answers.")]
    public int? OtherModifiers { get; init; }
}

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
/// Ask about this price (AI-01). The model gets the question, the claim's codes with their descriptions, the trace of the
/// result and CMS passages (AI-03), all as marked data, and answers in a schema (AI-08). When it needs another number it
/// names a changed line, which the engine prices, and the model is asked once more with what came back. Whether the question
/// asks for a code is settled first, on its own: Breaking B's code search finds it (<see cref="CodeFinder"/>), and the codes
/// found are always shown. When nothing answers a question about Medicare, the
/// question, with the service it is about named, is searched on the web, where web lookup is on (AI-04). A question about
/// what Medicare requires counts as answered only from where that rule is stated (ADR 0083). Breaking B then keeps only sentences it can
/// check: citations must be IDs it sent, a fact needs one, codes must be ones it sent, and addresses are removed. The model
/// writes no amount of the estimate: Breaking B prints each from the engine's own record, and lets a sentence give only an
/// amount that the CMS or web page it cites states. The general questions have written answers.
/// </summary>
public sealed partial class Questions(
    Gate gate, DocumentSearch documents, PricingService pricing, WebLookup lookup, WebAnswers web, CodeFinder finder, NpgsqlDataSource database, TimeProvider clock)
{
    public const string Feature = "question";
    public const string PromptVersion = "question-16";
    public const string Label = "AI answer";
    public const string NoSourceText = "I couldn't find a CMS source for this.";
    public const int LongestQuestion = 500;

    /// <summary>
    /// How much trace one question sends, in characters. Of a larger claim, the lines the question is about go first, and the
    /// rest with their amounts only.
    /// </summary>
    public const int LongestTrace = 60_000;

    /// <summary>The general questions, also offered where free text is not (upload screens, WS-05), with written answers.</summary>
    public static IReadOnlyDictionary<string, string> Predefined => GeneralAnswers.Questions;

    private const string Instructions =
        """
        You answer one question about Medicare Part B pricing, coding or billing for Breaking B, which calculated the
        estimate. Use only the data you are given: the lines of the claim with their codes and what the codes are for (IDs
        starting with L), the trace steps of the estimate (IDs starting with S, or W for a claim priced again), the files
        they read (IDs starting with F), the result's records (IDs starting with R): why a line or an amount could or could
        not be priced, its amounts, the labels on it, the checks run and what the person can do next, general statements taken from CMS
        pages (IDs starting with A), CMS passages (IDs starting with P), codes Breaking B's code search found (IDs starting
        with C), passages of web pages (IDs starting with N), and what Medicare's files and rules say about each
        line's code (IDs starting with M): its unit limit, whether it is an add-on code and its primary codes, how both sides
        are billed. To say why something was or was not priced, cite the R records that state it. Where Medicare
        denies a line, never say only that it comes to nothing or that an edit applies: say what denies it and why, with the
        limit it is over if there is one, citing the R record of why Medicare denies it. Where a record says that units are paid
        as both sides, say so in its words.
        Never write a dollar amount of this claim. Breaking B writes each amount itself, from the record or step you cite: cite
        the one that has it, and say in words what it is, why it is so, or what it depends on. For a question about an amount,
        cite the record of that line's amounts, or of the whole claim's for a total.
        First fill in asksForPrice: true when the question asks what Medicare allows or pays, or what the patient owes, for
        lines of this claim or for the whole claim, as entered or with changed inputs; false for any other amount, such as the
        yearly deductible or the price of something not on the claim. Then fill in asksForChange: true when the question asks
        about this claim with something other than what was entered: another number of units, a modifier added or taken off,
        another setting, rental month or date of service; false when it asks about the claim as it is, about a code that is
        not on the claim, about a rule, or only mentions a number, such as a limit or the price of one unit. Then fill in asksForRule and ruleStatedIn. asksForRule is
        true when the question asks what Medicare covers, allows or requires, such as how often a service is covered, what has to be tried, done or written down first, for which
        diagnosis, who may do it, or whether it can be billed with or beside something else; it is false when it asks about
        this estimate, its amounts, or how it was priced. ruleStatedIn lists the IDs of the P, A, N, G or M items that state that
        very rule. Leave it empty when they only say something else about the code: that a code is an add-on code says
        nothing about how often it is covered or what must come before it. With it empty, set noSource to true and leave
        answer empty: never turn "nothing here says so" into a yes or a no.
        The question can be about any line, or all of them: work out which from its words, name the lines you mean, and
        answer for every line it fits, saying nothing of the others. Lines listed under amountsOnly have their amounts but no
        steps: when the question needs their steps, say to ask again with that line's number. Answer the question itself
        first, in at most four short sentences, in plain language for someone who is not a billing expert, and leave out what
        was not asked and what is not known. Only when the question asks about each line or every line, write one short
        sentence for each line of the claim instead, in order and leaving none out: for a line under amountsOnly, say
        under which fee schedule it is paid. Mark a sentence "fact" only when what you cite states it, and cite those IDs. Mark
        anything else "interpretation". Never write a web address. The only dollar amounts you may write are those a P, A, N or G
        item you cite states, with the dollar sign. Write a percentage only as what you cite gives it. Never calculate. Never write a code that is not in the
        data. Never write an ID in a sentence, or speak of records, steps, data, passages or this claim's fields, or of what you were
        given or not given: say what they say. When they say nothing about what was asked, only about something else, that is
        no answer: set noSource to true.
        When the question takes something for granted that the data shows is not so, such as that an amount is lower than
        another, say first what is so, and do not explain what is not. Never say how a page was found, read or checked.
        Say how often a service is covered as the source counts it: that at least 23 months must have passed after the month
        of the last one is not “every 23 months”.
        The part today is today's date: only a later date of service is in the future.
        The modifiers a line already has are in its modifiers. Say of one that it is already there, and never that the line
        needs it added. A record that two codes are paid together with a modifier is about the line it names first, whose
        modifier it is: the other line does not need it.
        Web lookup findings (IDs starting with G) are what Breaking B read from a web page it fetched, with passages of that
        page; cite one only for what its page states, and say whether Breaking B verified it.
        If the data does not support an answer, set noSource to true and leave answer empty. Set aboutMedicare to false only
        when the question is about something other than this estimate, medical codes, or Medicare's payment, coverage or
        billing rules.
        If answering needs the estimate with changed inputs, such as other units, modifiers, setting, rental month or date of
        service (as YYYY-MM-DD), set priceAgain to every line the question changes and the changes, leave answer empty, and you will be sent the new
        result. Name all the lines when the question changes both, each or all of them. Do so whenever asksForChange is true. Otherwise set priceAgain to null.
        """;

    private const string AgainInstructions = "The claim was priced again with the changes in priceAgain: its steps have IDs starting with W, and records say what each line comes to in both and the difference. Breaking B writes what each line comes to, as entered and with the change, and who pays it, above your answer. Say only why they differ, in at most two short sentences without a dollar amount, and leave answer empty when nothing is left to say. Say “with the change”, never “priced again”.";
    private const string ChangeInstructions = "The question is about this claim with a change, and nothing you are given says what the claim comes to with it: the amounts are for the claim as entered. Set priceAgain to every line it changes and the change, with an empty modifiers list to take every modifier off, and leave answer empty. Only when the question names no change of units, modifiers, setting, rental month or date of service, set priceAgain to null and answer it.";
    private const string CodesInstructions = "Breaking B's code search ran for the code the question asks for: what it found has IDs starting with C, and the person sees the list. Name the codes that answer the question, with what each is for, citing their IDs, and answer the rest of the question.";
    private const string WebInstructions = "The question was searched on the web: passages of the pages found have IDs starting with N. Answer from them, but never give a price from them for a code of the claim that has amounts in the result. Give a limit with its number, its period and what it counts, in the page's own terms, such as “2 sessions for each spinal region in any 12 months in a row”. What a society, a study or another insurer recommends is not Medicare's rule.";
    private const string NowInstructions = "Answer now, and set priceAgain to null.";

    // The parts are text inside the message's own JSON, so what HTML would need escaped is left as it is.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly AiSchema Schema = new("answer", BinaryData.FromString(
        """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["asksForPrice", "asksForChange", "asksForRule", "ruleStatedIn", "answer", "noSource", "aboutMedicare", "priceAgain"],
          "properties": {
            "asksForPrice": { "type": "boolean" },
            "asksForChange": { "type": "boolean" },
            "asksForRule": { "type": "boolean" },
            "ruleStatedIn": { "type": "array", "items": { "type": "string" } },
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
            "aboutMedicare": { "type": "boolean" },
            "priceAgain": {
              "anyOf": [
                { "type": "null" },
                {
                  "type": "object",
                  "additionalProperties": false,
                  "required": ["lines", "units", "modifiers", "setting", "rentalMonth", "dateOfService"],
                  "properties": {
                    "lines": { "type": "array", "items": { "type": "string" } },
                    "units": { "type": ["string", "null"] },
                    "modifiers": { "type": ["array", "null"], "items": { "type": "string" } },
                    "setting": { "type": ["string", "null"] },
                    "rentalMonth": { "type": ["integer", "null"] },
                    "dateOfService": { "type": ["string", "null"] }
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
    /// <param name="searchWeb">Whether the web may be searched when nothing else answers; the evaluation, whose refusals must not cost searches, says no.</param>
    public async Task<QuestionOutcome> AskAsync(QuestionBody body, LoadRights rights, string owner, bool servesLevelOne, CancellationToken cancellationToken, bool searchWeb = true)
    {
        var (question, errors) = Read(body);
        if (question is null)
        {
            return new QuestionOutcome(null, errors, null);
        }

        if (body.QuestionId is { } written)
        {
            return new QuestionOutcome(GeneralAnswers.Of(written), [], null);
        }

        // Uploaded data never goes to AI, nor anything priced from it (BULK-08, WS-05).
        var request = body.Request is null ? null : body.Request with { BundleId = body.BundleId ?? body.Request.BundleId, Include = [] };
        if (request is not null && (request.Settings?.UploadMarked.Count > 0 || request.Lines.Any(l => l.UploadMarked.Count > 0)))
        {
            return new QuestionOutcome(null, [], Unavailable.Upload);
        }

        // Any five digits could be a CPT code, other than those said to be a ZIP code.
        var ofClaim = request is not null && LevelOneGate.Refusals(request.Lines).Count > 0;
        var levelOne = ofClaim || SemanticSearch.HasLevelOneShape(WithoutZip(question));
        Unavailable OfQuestion(Unavailable problem) => problem == Unavailable.Cpt && !ofClaim && SemanticSearch.HasLevelOneShape(WithoutZip(question)) ? Unavailable.FiveDigits : problem;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var asked = request?.Lines.FirstOrDefault(l => body.Line is null || l.Id == body.Line);
        var date = asked?.DateOfService ?? today;
        var data = new Data();
        data.AddGeneral(request is null ? [] : await pricing.DeductiblesAsync(request, today));
        bool mayQuoteLevelOne, maySearchLevelOne;
        var about = new List<(string Code, string? Description)>();
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            var cpt = await CptState.ReadAsync(connection, today);
            mayQuoteLevelOne = servesLevelOne && cpt.MaySend(Destinations.Foundry);
            maySearchLevelOne = servesLevelOne && cpt.MaySend(Destinations.WebSearch);
            if (request is not null)
            {
                var keys = request.Lines.Select(l => (Code: l.Code.Trim().ToUpperInvariant(), Date: l.DateOfService ?? today)).Distinct().ToList();
                var descriptions = await SearchService.PrimaryAsync(connection, keys, mayQuoteLevelOne);
                data.AddClaim(request.Lines, descriptions, today, body.Line);
                about = [.. request.Lines.Where(l => body.Line is null || l.Id == body.Line).Select(l => (Code: l.Code.Trim().ToUpperInvariant(), Date: l.DateOfService ?? today))
                    .Distinct().Select(k => (k.Code, descriptions.GetValueOrDefault(k)?.Text))];
            }
        }

        var lastYear = LastYear().IsMatch(question);
        PricingOutcome? priced = null;
        ExplanationResponse? traced = null;
        var detailed = new HashSet<string>(StringComparer.Ordinal);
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

            traced = explained;

            // Why each line and amount was or was not priced, from the same request and data, so an answer about a gap
            // is grounded in the engine's own reasons, not only in its steps (AI-01, RES-04, ADR 0045).
            priced = await pricing.PriceAsync(request, rights, today, Channels.Ai);
            if (body.Line is null && SinceLastYear().IsMatch(question) && priced.Result is { } now)
            {
                return new QuestionOutcome(await YearlyChange.AnswerAsync(pricing, request, now, rights, today), [], null);
            }

            // What would be wrong with other units or without a modifier is not what is wrong now: the model has it priced.
            if (WhatIsWrong().IsMatch(question) && !lastYear && !Supposes().IsMatch(question) && priced.Result is { Provisional: null } reviewed)
            {
                return new QuestionOutcome(ClaimReview.Answer(reviewed, Named(request, body.Line, question)), [], null);
            }

            // Asked of every line, a model stopped early and mixed the lines up; a scenario with supplied or earlier rates is
            // left to it.
            if (priced.Result is { Provisional: null, Supplied: null } claim)
            {
                if (body.Line is null && LineAnswers.AsksPatient(question))
                {
                    return new QuestionOutcome(LineAnswers.PatientOwes(claim, explained, request.Settings?.Participation == "nonAssigned"), [], null);
                }

                if (body.Line is null && WithoutLine().Match(question) is { Success: true } without
                    && request.Lines.Where(l => l.Id != without.Groups["n"].Value).ToList() is { Count: > 0 } others && others.Count < request.Lines.Count
                    && (await pricing.PriceAsync(request with { Lines = others }, rights, today, Channels.Ai)).Result is { Provisional: null } fewer)
                {
                    return new QuestionOutcome(LineAnswers.Without(fewer, without.Groups["n"].Value, [.. Named(request, null, question).Where(l => l != without.Groups["n"].Value)]), [], null);
                }

                if (LineAnswers.AsksModifiers(question) && (await pricing.InputsAsync(request, dates: false)).Result is { } needs)
                {
                    return new QuestionOutcome(LineAnswers.NeededModifiers(claim, needs, Named(request, body.Line, question)), [], null);
                }

                if (!OfAnother(request, body.Line, question)
                    && LineRules.Answer(question, claim, Named(request, body.Line, question), Supposes().IsMatch(question) || OtherYear(request, today, question) || OtherPayer().IsMatch(question)) is { } settled)
                {
                    return new QuestionOutcome(settled, [], null);
                }
            }

            levelOne |= await RulesAsync(data, request, body.Line, mayQuoteLevelOne, cancellationToken);
            var always = Length();
            detailed = Detailed(request.Lines, body.Line, question, about, only => Length(only) - always, (lastYear ? LongestTrace / 2 : LongestTrace) - always);
            Describe(data, detailed);
            data.NoDetail(request.Lines.Select(l => l.Id).Where(id => !detailed.Contains(id)));

            int Length(params string[] lines)
            {
                var one = new Data();
                Describe(one, new HashSet<string>(lines, StringComparer.Ordinal));
                return one.TraceLength;
            }

            void Describe(Data to, IReadOnlySet<string> lines)
            {
                to.AddSteps(explained, lines, "S");
                if (explained.Supplied is { } supplied)
                {
                    // The scenario with the user's supplied rates is a calculation of its own (ENG-13), cited as such.
                    to.AddSteps(explained with { Lines = supplied }, lines, "S", "Using your supplied rate, ");
                }

                to.AddResult(priced, lines);
            }
        }

        // Whether the question asks for a code is settled before anything else, and Breaking B's own search finds it. A
        // question that starts with why, or is about last year, asks for none.
        var codes = asked is null || lastYear || Why().IsMatch(question)
            ? CodeFinder.Found.Not(null)
            : await finder.ForQuestionAsync(question, about, date, mayQuoteLevelOne, cancellationToken);
        if (codes.Problem is { } notAsked)
        {
            return new QuestionOutcome(null, [], OfQuestion(notAsked));
        }

        var found = codes.Codes.Count > 0 ? codes.Codes : codes.Closest;
        var says = new AnswerSentence(
            codes.Codes.Count > 0 ? $"These codes match “{codes.Service}”:" : $"No code matches “{codes.Service}” exactly. These are the closest:", "notice", []);
        if (codes.OnlyCode && found.Count > 0)
        {
            return new QuestionOutcome(new AnswerResponse
            {
                Label = Label,
                Answer = [says],
                Citations = [],
                NoSource = false,
                Codes = found,
                Model = codes.Model,
                PromptVersion = CodeFinder.PromptVersion,
            }, [], null);
        }

        data.AddCodes(found);
        levelOne |= found.Any(i => CodeShape.IsLevelOne(i.Code));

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

        // The question finds passages, with the service named where it says only "this": nothing else of the request does.
        // Where the model did not word it so, the service it points at is named after it.
        var whole = codes.Standalone ?? (request is not null && !Why().IsMatch(question) && Points().IsMatch(question) ? WithService(question, request, body.Line, about) : question);
        var passages = await documents.FindAsync(whole, Feature, levelOne, servesLevelOne, cancellationToken);
        data.AddPassages(passages);
        levelOne |= passages.Any(p => p.LevelOne);

        // A question about last year always needs the claim priced a year earlier, so the model is not asked whether it does.
        WhatIfBody? whatIf = null;
        if (request is not null && asked is not null && lastYear)
        {
            whatIf = await AgainAsync(new Reply.Change([asked.Id], null, null, null, null, date.AddYears(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), claim: body.Line is null);
        }

        var first = await gate.AskAsync(Ask(question, today, data, levelOne, whatIf, found.Count > 0, onWeb: false, last: false), cancellationToken);
        if (first.Problem is { } problem)
        {
            return new QuestionOutcome(null, [], OfQuestion(problem));
        }

        var reply = Parse(first.Reply!.Text);
        var model = first.Reply.Model;
        var (meant, names, asEntered) = request is null ? (null, false, false) : Meant(request, body.Line, question, data.NamedIn(question));

        // The change the words name is the one priced, whatever the model makes of it: it changed one line of several, and took
        // a modifier off by naming the same one again. What else it changes of the same lines stands beside it.
        var priceAgain = whatIf is null && request is not null && reply is not null ? With(meant, OfModel(reply)) : null;
        var (unclear, notChanged) = (false, false);
        if (priceAgain is null && whatIf is null && request is not null && reply is not null)
        {
            // A model can answer for a changed claim without having it priced, and call the amounts the same: the change is
            // read from the question's words where they leave no doubt, and otherwise the model is asked for it once more,
            // where it says itself that the question is about a change, or the words name one and not its line.
            priceAgain = meant;
            var otherYear = OtherYear(request, today, question);
            if (priceAgain is null && (names || otherYear || reply.AsksForChange == true))
            {
                var which = await gate.AskAsync(Ask(question, today, data, levelOne, null, found.Count > 0, onWeb: false, last: false, change: true), cancellationToken);
                if (which.Reply is { } better)
                {
                    reply = Parse(better.Text) ?? reply;
                    model = better.Model;
                    priceAgain = OfModel(reply);
                }
                else if (names && !asEntered)
                {
                    return new QuestionOutcome(null, [], which.Problem);
                }

                // The first reply stands where the second could not be had, and where the question asks for no change after all.
                unclear = names && !asEntered && priceAgain is null && reply.AsksForChange != false;
            }

            notChanged = priceAgain is null
                && (names || otherYear || reply.AsksForChange == true || (!asEntered && Supposes().IsMatch(question) && Changeable().IsMatch(question)));
        }

        if (unclear)
        {
            // Never the amounts as entered, as if they were the changed claim's.
            return new QuestionOutcome(new AnswerResponse
            {
                Label = GeneralAnswers.Label,
                Answer = [new AnswerSentence("Breaking B could not tell which line or modifier to change. Ask again and name it, such as “What would line 2 pay with 1 unit?” or “What would line 1 pay without modifier NU?”", "notice", [])],
                Citations = [],
                NoSource = false,
                Model = model,
                PromptVersion = PromptVersion,
            }, [], null);
        }

        if (priceAgain is not null)
        {
            whatIf = await AgainAsync(priceAgain);
            var second = await gate.AskAsync(Ask(question, today, data, levelOne, whatIf, found.Count > 0, onWeb: false, last: true), cancellationToken);
            if (second.Problem is { } againProblem)
            {
                return new QuestionOutcome(null, [], againProblem);
            }

            reply = Parse(second.Reply!.Text);
            model = second.Reply.Model;
        }

        // What a source has to be about to answer for the service asked about.
        IReadOnlyList<string> named = request is null ? [] : Named(request, body.Line, question);
        var service = Service(whole, [.. (request?.Lines ?? []).Where(l => named.Count == 0 || named.Contains(l.Id, StringComparer.Ordinal)).Select(l => l.Code.Trim().ToUpperInvariant())], about);
        var asksRule = reply?.AsksForRule == true || HowOften().IsMatch(question);
        var changed = whatIf?.Result is not null;
        // Why a payment system applies is not how an amount came about.
        var explains = !asksRule && ((Why().IsMatch(question) && !AsksSystem().IsMatch(question)) || Explains().IsMatch(question));
        var (given, review) = Check(reply, data, question);

        // Where Breaking B priced what is asked, its amounts are the answer whatever the model made of the question, and no
        // web page's take their place. A reply that cannot be read says nothing of the question, so its words do.
        // What a change comes to is among it, unless a rule alone is asked for: given both, a model said the amount as entered
        // was the new one.
        var asksPrice = (changed && (reply?.AsksForRule != true || Data.GivesAmounts(given))) || reply?.AsksForPrice == true || ((whatIf is not null || reply is null) && AsksPrice().IsMatch(question));
        var elsewhere = request is null ? null : NotOnClaim(request, question);
        var (ofWhole, ofEach) = (AsksClaim().IsMatch(question), EveryLine().IsMatch(question) || OfEveryLine().IsMatch(question));
        var some = changed && ofEach && named.Count == 0 && whatIf!.Lines.Count < request!.Lines.Count && whatIf.Changes.DateOfService is null && data.NamedIn(question).Count == 0;
        var prices = request is null || !asksPrice || (elsewhere is not null && named.Count == 0) ? []
            : changed ? data.Differences(ofWhole, ofWhole || ofEach, LineAnswers.AsksShares(question), some ? whatIf!.Lines : [])
            : data.Prices(named.Count > 0 || ofWhole || ofEach ? named : data.LinesOf(question, given), PayeeIn(question));
        if (data.NotPricedAgain is { } notPriced && (prices.Count > 0 || !asksRule))
        {
            // That a line has no price with the change is the answer; a change that is not one leaves the claim as entered.
            prices = data.NoPriceAgain || prices.Count == 0 ? [notPriced] : [notPriced, AsEntered, .. prices];
        }

        var kept = data.WithOwnAmounts(given, prices, changed || data.NoPriceAgain, explains);
        var supported = Supported(kept) && Stated(reply, kept, data, question, service);

        // How a service is billed does not say when it is covered: a coverage policy is looked for first.
        var billingOnly = supported && asksRule && AsksCoverage().IsMatch(question) && data.SaysOnlyBilling(kept);

        // A question of one part that asks for a price asks for nothing more, though the model may call it a rule as well.
        asksRule &= prices.Count == 0 || HowOften().IsMatch(question) || SecondPart().IsMatch(question);
        var priceOnly = prices.Count > 0 && !asksRule;
        var otherPayer = OtherPayer().IsMatch(question);
        if (!supported && priceOnly)
        {
            // What the model says of another payer is its reading, without an amount, and belongs beside what Medicare pays first.
            (kept, supported) = (otherPayer ? [.. prices, .. kept.Where(s => s.Kind == "interpretation" && !Dollars().IsMatch(s.Text))] : prices, true);
        }
        else if (!supported && asksPrice && !asksRule && found.Count == 0 && named.Count == 0 && elsewhere is not null)
        {
            (kept, supported) = ([new AnswerSentence(elsewhere, "notice", [])], true);
        }

        var aboutMedicare = reply?.AboutMedicare ?? true;
        string? searchedFor = null;
        Unavailable? webProblem = null;
        var (onWeb, unread) = (false, false);
        if ((!supported || billingOnly || reply?.NoSource == true) && !priceOnly && found.Count == 0 && aboutMedicare && searchWeb)
        {
            // "How often is this covered?" finds nothing: the service is named, where every code it could name may be sent to
            // web search. A dental code never is (AI-04).
            // A question that only points at such a code would find pages about anything, so it is not searched at all.
            var nameable = !about.Any(a => CodeShape.IsDental(a.Code)) && (maySearchLevelOne || !(LevelOne(whole) || about.Any(a => CodeShape.IsLevelOne(a.Code))));
            var words = HideZip(nameable ? whole : question);
            var (pages, notSearched) = await web.AvailableAsync(cancellationToken) is { } off ? ([], off)
                : !nameable && whole != question && Own(question).Count == 0 ? ([], Unavailable.NotNamed)
                : await web.FindAsync(words, LevelOne(words) || (nameable && whole != question && about.Any(a => CodeShape.IsLevelOne(a.Code))), servesLevelOne, cancellationToken);
            webProblem = notSearched;
            onWeb = notSearched is null;
            searchedFor = onWeb ? words : null;

            // Found with a test: a page on another service states a limit as well, and it was told as this one's.
            pages = [.. pages.Where(p => data.IsAbout(p, codes.Standalone ?? question, named, Points().IsMatch(question)))];
            if (pages.Count > 0)
            {
                data.AddPages(pages);
                var third = await gate.AskAsync(Ask(question, today, data, levelOne || pages.Any(p => p.LevelOne), whatIf, searched: false, onWeb: true, last: true), cancellationToken);
                (webProblem, unread) = (third.Problem, third.Problem is not null);
                var fromPages = third.Reply is { } last ? Parse(last.Text) : null;
                var (fromWeb, webReview) = Check(fromPages, data, question);
                fromWeb = data.WithOwnAmounts(fromWeb, prices, changed || data.NoPriceAgain, steps: false);
                if (Supported(fromWeb) && Stated(fromPages, fromWeb, data, question, service))
                {
                    (kept, review, model, supported) = (fromWeb, webReview, third.Reply!.Model, true);
                }
            }
        }

        if (!supported && prices.Count > 0)
        {
            // The rule asked for has no source, but the price asked for with it is known.
            kept = !asksRule ? prices
                : [.. prices, new AnswerSentence(unread ? $"Pages were found for the rest of the question, but they could not be read: {webProblem!.Message}" : "I couldn't find a CMS source for the rest of the question.", "notice", [])];
            supported = true;
        }
        else if (supported && prices.Count > 0 && !(priceOnly && ReferenceEquals(kept, prices)))
        {
            // What Breaking B priced leads, each amount with the cases and conditions it depends on, and the model's reasons
            // follow. Of a changed claim, what the model says from the same records only says it again.
            var said = prices.SelectMany(p => p.Citations).ToHashSet(StringComparer.Ordinal);
            kept = [.. prices, .. kept.Where(s => whatIf is null || !s.Citations.Any(said.Contains))];
        }
        else if (supported && data.NotPricedAgain is { } left && !kept.Any(s => s.Citations.Contains(left.Citations[0])))
        {
            kept = [left, .. kept];
        }
        else if (supported && whatIf?.Result is not null && !ReferenceEquals(kept, prices) && AsksClaim().IsMatch(question))
        {
            kept = [.. kept, .. data.ClaimAgain().Where(c => !kept.Any(s => s.Citations.Contains(c.Citations[0])))];
        }

        if (supported && notChanged && Data.GivesAmounts(kept))
        {
            kept = [AsEntered, .. kept];
        }

        if (supported && otherPayer && Data.GivesAmounts(kept))
        {
            kept = [MedicareFirst, .. kept];
        }

        if (found.Count > 0 && !kept.Any(s => s.Citations.Any(c => c.StartsWith('C'))))
        {
            // The person asked for a code, so they get the codes whatever the model made of them.
            kept = supported ? [says, .. kept] : [says];
        }
        else if (!supported)
        {
            kept = [new AnswerSentence(NotFound(aboutMedicare, onWeb, unread, webProblem), "notice", [])];
        }

        if (supported)
        {
            if (request is not null && whatIf is null && EveryLine().IsMatch(question) && AsksAmounts().IsMatch(question) && !AsksWhether().IsMatch(question))
            {
                kept = data.ForEveryLine(kept, [.. request.Lines.Select(l => l.Id)], AsksTotal().IsMatch(question),
                    Explains().IsMatch(question) && priced?.Result is { Provisional: null, Supplied: null } shown && traced is not null ? LineAnswers.How(shown, traced) : null);
            }

            kept = data.WithReasons(kept, asksPrice || Nothing().IsMatch(question));
            if (data.FromContractor(kept))
            {
                kept = [.. kept, new AnswerSentence(OneContractor, "notice", [])];
            }
        }

        var (sentences, citations) = Once(kept, data);
        return new QuestionOutcome(new AnswerResponse
        {
            Label = Label,
            Answer = sentences,
            Citations = citations,
            NoSource = !supported && found.Count == 0,
            Codes = found,
            WebSearched = onWeb,
            SearchedFor = searchedFor,
            PriceAgain = whatIf,
            Model = model,
            PromptVersion = PromptVersion,
        }, [], null)
        {
            Review = review,
        };

        // A model's change that leaves the claim as it is, is none.
        Reply.Change? OfModel(Reply of) =>
            of.PriceAgain is { } change && change with { Lines = Lines(change) } is var named && Changed(request!, named, claim: false) is { } same && same.Lines.Zip(request!.Lines).All(l => IsSame(l.First, l.Second)) ? null : of.PriceAgain;

        List<string> Lines(Reply.Change change) => [.. (change.Lines ?? []).Select(l => Named(request!, l)).Distinct(StringComparer.Ordinal)];

        Reply.Change? With(Reply.Change? words, Reply.Change? model) =>
            words is null || model is null || !Lines(model).ToHashSet(StringComparer.Ordinal).SetEquals(words.Lines) ? words ?? model
                : model with { Units = words.Units ?? model.Units, Modifiers = words.Modifiers ?? model.Modifiers };

        async Task<WhatIfBody> AgainAsync(Reply.Change change, bool claim = false)
        {
            change = change with { Lines = Lines(change) };
            foreach (var (line, words) in InWords(request!, change, claim))
            {
                // A place of service that was open has no amount as entered to compare with: the change says which applies.
                data.Change(line, words, answers: change is { Setting: not null, Units: null, Modifiers: null, RentalMonth: null, DateOfService: null }
                    && priced?.Result?.Lines.FirstOrDefault(l => l.Id == line)?.Estimates.Select(e => e.Setting).Distinct().Count() > 1);
            }

            var (again, unpriced, needsModifier) = await PriceAgainAsync(request!, change, claim, rights);
            if (again.Result is { } result && (await pricing.ExplainAsync(Changed(request!, change, claim)!)).Result is { } steps)
            {
                // A change to one line can move another's amount, or deny it.
                var moved = result.Lines.Where(l => again.Lines.Contains(l.Id, StringComparer.Ordinal)
                    || (priced?.Result?.Lines.FirstOrDefault(f => f.Id == l.Id) is { } was && !ClaimAmounts.Same(was, l))).ToList();
                data.AddSteps(steps, moved.Select(l => l.Id).Where(detailed.Contains).ToHashSet(StringComparer.Ordinal), "W");
                data.AddAmounts(moved, Data.Again);
                data.AddClaimAmounts(result.Lines, Data.Again);
                if (priced?.Result is { } first)
                {
                    data.AddDifferences(first.Lines, result.Lines);
                }
            }
            else if (again.Problem is { } why)
            {
                // Another date has no data to price it with; any other change was priced, and left the line without a price.
                data.AddNotPricedAgain(again.Line, why, unpriced && change.DateOfService is null, needsModifier);
            }

            return again;
        }

        static bool LevelOne(string text) => WithoutZip(text) is var said && (SemanticSearch.HasLevelOneShape(said) || WebFindings.MayHoldLevelOne(said));
    }

    /// <summary>
    /// What Medicare's files and rules say about the lines' codes, whatever is on the claim: the unit limit, an add-on code's
    /// primary codes, and how both sides or a needed modifier are billed (CODE-07, WS-02). True when any holds Level I content.
    /// </summary>
    private async Task<bool> RulesAsync(Data data, PriceRequestBody request, string? only, bool mayQuoteLevelOne, CancellationToken cancellationToken)
    {
        if ((await pricing.InputsAsync(request, dates: false)).Result is not { } inputs)
        {
            return false;
        }

        var lines = inputs.Lines.Where(l => only is null || l.Line == only).Take(MostRuledLines).ToList();
        var dates = request.Lines.ToDictionary(l => l.Id, l => l.DateOfService ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), StringComparer.Ordinal);
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var primaries = await SearchService.PrimaryAsync(
            connection, [.. lines.SelectMany(l => l.Edits.SelectMany(e => e.Primaries.Take(MostPrimaries)).Select(p => (p, dates[l.Line]))).Distinct()], mayQuoteLevelOne);
        var levelOne = false;
        foreach (var same in lines.GroupBy(l => request.Lines.First(r => r.Id == l.Line).Code.Trim().ToUpperInvariant()))
        {
            // What the files say about a code is said once, whatever lines have it.
            var line = same.First();
            var (code, of) = (same.Key, same.Select(l => l.Line).ToList());
            foreach (var edit in line.Edits)
            {
                var codes = edit.Primaries.Where(p => mayQuoteLevelOne || !CodeShape.IsLevelOne(p)).ToList();
                Add(edit.Text.Text, codes.Any(CodeShape.IsLevelOne), new
                {
                    table = edit.Table,
                    primaryCodes = codes.Take(MostPrimaries).Select(p => new { code = p, description = primaries.GetValueOrDefault((p, dates[line.Line]))?.Text }),
                    morePrimaryCodes = Math.Max(0, codes.Count - MostPrimaries),
                });
            }

            foreach (var need in line.Required.Concat(line.Optional).Where(n => n is { Input: "modifiers", Reason.Length: > 0, Choices.Count: > 0 }))
            {
                data.AddModifierReason(of, need.Reason);
                Add($"Modifiers to choose from, {string.Join(", ", need.Choices)}: {need.Reason}", !need.Choices.SelectMany(c => c.Split(' ')).All(CodeShape.IsLevelTwoModifier), new { });
            }

            void Add(string text, bool holds, object details)
            {
                holds |= WebFindings.MayHoldLevelOne(text);
                if (!holds || mayQuoteLevelOne)
                {
                    levelOne |= holds;
                    data.AddRule(of, code, text, details);
                }
            }
        }

        return levelOne;
    }

    /// <summary>The most lines whose codes' rules are sent, and the most primary codes named for one.</summary>
    private const int MostRuledLines = 12;
    private const int MostPrimaries = 12;

    // The line a model means: it may write "line 2", or the ID the line was sent with.
    private static string Named(PriceRequestBody request, string? line)
    {
        var text = (line ?? "").Trim();
        if (request.Lines.Any(l => l.Id == text))
        {
            return text;
        }

        var bare = LineWords().Replace(text, "");
        return request.Lines.FirstOrDefault(l => l.Id == bare)?.Id
            ?? (request.Lines.Where(l => l.Code.Trim().Equals(text, StringComparison.OrdinalIgnoreCase)).ToList() is [var coded] ? coded.Id : null)
            ?? (request.Lines is [var only] ? only.Id : text);
    }

    // What Medicare covers or requires is answered only from where it is stated: that a code is an add-on code is no answer
    // to how often it is covered, though it is true and can be cited.
    //
    // A CMS passage counts only where it is about the service asked about: found with a real model, how often a nerve
    // procedure is allowed was answered with the rule for a colonoscopy. A limit on the units of a day (M) never says how
    // often a service is covered. And the answer has to cite a rule itself: a model named one as the source, and said of it
    // that nothing says how often.
    private static bool Stated(Reply? reply, IReadOnlyList<AnswerSentence> kept, Data data, string question, IReadOnlySet<string> service)
    {
        var often = HowOften().IsMatch(question);
        if (reply?.AsksForRule != true && !often)
        {
            return true;
        }

        // An answer that says it does not have the rule is none, though it cites a page for something else.
        if (reply?.Answer?.Any(s => Admits().IsMatch(s.Text ?? "")) == true)
        {
            return false;
        }

        bool States(IEnumerable<string> ids, bool rules = true) => ids.Where(data.Citations.ContainsKey)
            .Any(id => id[0] switch { 'P' => data.IsAbout(id, service), 'M' => rules && !often, 'A' or 'G' or 'N' => true, _ => false });
        var cited = kept.SelectMany(s => s.Citations).ToList();

        // A reply that answers from a page and names no source for the rule has named it in its citation. What the files say
        // of a code is no such source: it is true of every code, whatever is asked.
        return States(cited) && (reply?.AsksForRule != true || States(reply.RuleStatedIn is { Count: > 0 } stated ? stated : reply.NoSource ? [] : cited, rules: reply.RuleStatedIn is { Count: > 0 }));
    }

    /// <summary>
    /// The words that tell a source is about the service asked about: its codes, and the words of its description and of the
    /// question that are not said of every service.
    /// </summary>
    private static HashSet<string> Service(string question, IReadOnlyCollection<string> codes, IReadOnlyList<(string Code, string? Description)> about)
    {
        var words = Words(question).Concat(about.Where(a => codes.Contains(a.Code)).SelectMany(a => Words(a.Description ?? "")))
            .Where(w => w.Length > 3 && !w.Any(char.IsDigit)).Select(w => w.TrimEnd('S')).Where(w => w.Length > 3 && !EveryService.Contains(w));
        return [.. words, .. codes, .. codes.Any(c => c[0] is 'E' or 'K') ? Equipment : []];
    }

    // The words of a question that name a service, without those said of any.
    private static HashSet<string> Own(string question) =>
        [.. Words(question).Where(w => w.Length > 3 && !w.Any(char.IsDigit)).Select(w => w.TrimEnd('S')).Where(w => w.Length > 3 && !EveryService.Contains(w) && !OfMoney.Contains(w))];

    // Said of any amount.
    private static readonly HashSet<string> OfMoney = new(StringComparer.Ordinal)
    {
        "COINSURANCE", "COPAY", "COPAYMENT", "DEDUCTIBLE", "ESTIMATE", "EXPECT", "INSURANCE", "MONEY", "OWED", "RATE", "REIMBURSE", "REIMBURSED", "REIMBURSEMENT", "SHARE", "TOTAL",
    };

    /// <summary>The words of a question that tell passages apart; all of them where none does.</summary>
    internal static string Telling(string question)
    {
        var words = Words(question);
        var own = words.Where(w => w.Length > 2 && !EveryService.Contains(w.TrimEnd('S'))).ToList();
        return string.Join(' ', own.Count > 0 ? own.AsEnumerable() : words);
    }

    // Medicare's rules for equipment are written for all of it, not for each kind.
    private static readonly string[] Equipment = ["DME", "DURABLE"];

    // Said of any service, without a final S.
    private static readonly HashSet<string> EveryService = new(StringComparer.Ordinal)
    {
        "ABOUT", "ADDITIONAL", "ADDL", "AFTER", "AGAIN", "ALLOW", "ALLOWED", "ALSO", "AMOUNT", "ANOTHER", "ANYTHING", "BEFORE", "BENEFICIARY", "BETWEEN", "BILL", "BILLED", "BOTH", "CHARGE", "CLAIM",
        "CLINICIAN", "CODE", "COST", "COVER", "COVERAGE", "COVERED", "DATE", "DIFFERENT", "DOCTOR", "DOCUMENT", "DOCUMENTATION", "DOE", "DONE", "DURING", "EACH", "EVERY", "FIRST", "FREQUENCY", "FREQUENTLY", "FROM", "GET", "GIVEN",
        "HAVE", "INCLUDE", "INCLUDED", "INCLUDING", "INTO", "ITEM", "LESS", "LIMIT", "LINE", "LONG", "MANY", "MEDICAL", "MEDICARE", "MINUTE", "MODIFIER", "MONTH", "MORE", "MUCH", "MUST", "NEED", "NEEDED", "OFTEN", "ONLY",
        "OTHER", "OVER", "PAID", "PATIENT", "PAY", "PAYMENT", "PER", "PERSON", "PLEASE", "PRICE", "PROCEDURE", "PROVIDER", "REPLACE", "REPLACED", "REPLACEMENT", "REPORT", "REPORTED", "REQUIRE", "REQUIRED", "RULE",
        "SAME", "SERVICE", "SHOULD", "SOON", "SUCH", "THAN", "THAT", "THEIR", "THEM", "THEN", "THERE", "THESE", "THEY", "THIS", "TIME", "TREATMENT", "TYPE", "UNIT", "UNTIL", "USED", "VISIT", "WEEK", "WHAT",
        "WHEN", "WHERE", "WHETHER", "WHICH", "WILL", "WITH", "WITHIN", "WITHOUT", "WOULD", "YEAR",
    };

    // The lines whose steps are sent: those the question names by number, code or words, then the rest in order, while there
    // is room. At least one, and every line of most claims.
    private static HashSet<string> Detailed(
        IReadOnlyList<LineBody> lines, string? only, string question, IReadOnlyList<(string Code, string? Description)> about, Func<string, int> length, int room)
    {
        if (only is not null)
        {
            return new(StringComparer.Ordinal) { only };
        }

        var words = Words(question);
        var described = about.DistinctBy(a => a.Code).ToDictionary(a => a.Code, a => a.Description, StringComparer.Ordinal);
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines.OrderByDescending(Named).Select(l => l.Id))
        {
            room -= length(line);
            if (room < 0 && chosen.Count > 0)
            {
                break;
            }

            chosen.Add(line);
        }

        return chosen;

        int Named(LineBody line)
        {
            var code = line.Code.Trim().ToUpperInvariant();
            return Names(question, line) ? int.MaxValue : Words(described.GetValueOrDefault(code) ?? "").Count(w => w.Length > 3 && words.Contains(w));
        }
    }

    // Whether the question names the line by its number or its code.
    private static bool Names(string question, LineBody line) => NumbersLine(question, line.Id) || Words(question).Contains(line.Code.Trim().ToUpperInvariant());

    // The lines a question names, or the one it was asked for; none where it is about any of them.
    private static IReadOnlyList<string> Named(PriceRequestBody request, string? only, string question) =>
        only is not null ? [only] : [.. request.Lines.Where(l => Names(question, l)).Select(l => l.Id)];

    /// <summary>Whether the text names a line by its number: "line 2", "lines 1, 2 and 3" or "lines 1 to 3", but not the 1 of "line 2 with 1 unit".</summary>
    private static bool NumbersLine(string text, string id)
    {
        foreach (Match m in LineNumbers().Matches(text))
        {
            var said = m.Groups["n"].Captures.Select(c => c.Value).ToList();
            if (said.Contains(id, StringComparer.OrdinalIgnoreCase)
                || (m.Groups["to"].Success && said.Count == 2 && int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                    && int.TryParse(said[0], NumberStyles.None, CultureInfo.InvariantCulture, out var from) && int.TryParse(said[1], NumberStyles.None, CultureInfo.InvariantCulture, out var to) && n >= from && n <= to))
            {
                return true;
            }
        }

        // An ID that is no number stands on its own after the word.
        return !id.All(char.IsAsciiDigit) && Regex.IsMatch(text, $@"\blines?\s+#?{Regex.Escape(id)}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    [GeneratedRegex(@"\blines?\s*#?\s*(?<n>[0-9]+)(?:(?:\s*,\s*(?:and\s+|or\s+)?|\s+(?:and|or|&)\s+|\s*&\s*|\s*(?<to>-|–|\bto\b|\bthrough\b)\s*)(?:lines?\s*)?#?(?<n>[0-9]+)(?![0-9.,]*\s*(?:%|units?\b|dollars?\b)))*", RegexOptions.IgnoreCase)]
    private static partial Regex LineNumbers();

    /// <summary>The words of a text, each also without a final S.</summary>
    internal static HashSet<string> WordsOf(string text)
    {
        var words = Words(text);
        words.UnionWith(words.Where(w => w.EndsWith('S')).Select(w => w.TrimEnd('S')).ToList());
        return words;
    }

    private static HashSet<string> Words(string text) => [.. NoWord().Split(text.ToUpperInvariant()).Where(w => w.Length > 0)];

    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")]
    private static partial Regex NoWord();

    // An answer stands on something: at least one of its sentences cites what Breaking B sent.
    private static bool Supported(IReadOnlyList<AnswerSentence> kept) => kept.Any(s => s.Citations.Count > 0);

    /// <summary>What an unanswered question says: that nothing was found, and where Breaking B looked or why it did not.</summary>
    private static string NotFound(bool aboutMedicare, bool onWeb, bool unread, Unavailable? webProblem) =>
        !aboutMedicare ? "I can only answer questions about this estimate, medical codes and Medicare's rules."
        : unread ? $"This estimate and the CMS documents loaded here do not answer this. Pages were found on CMS and Medicare contractor websites, but they could not be read: {webProblem!.Message}"
        : onWeb ? $"{NoSourceText} I looked in this estimate, the CMS documents loaded here, and CMS and Medicare contractor websites."
        : webProblem == Unavailable.LookupOff ? $"{NoSourceText} I looked in this estimate and the CMS documents loaded here. With web lookup on, CMS and Medicare contractor websites are searched too: an Admin can turn it on under Administration > Settings > AI features."
        : webProblem is { } problem ? $"{NoSourceText} I looked in this estimate and the CMS documents loaded here, and could not search the web: {problem.Message}"
        : $"{NoSourceText} I looked in this estimate and the CMS documents loaded here.";

    /// <summary>The sentences with each source cited once: two records that say the same of a line are one source to a reader.</summary>
    private static (IReadOnlyList<AnswerSentence> Sentences, IReadOnlyList<CitationBody> Citations) Once(IReadOnlyList<AnswerSentence> kept, Data data)
    {
        var first = new Dictionary<(string, string, string?, string?, int?), string>();
        var sentences = kept.Select(s => s with
        {
            Citations = [.. s.Citations.Select(id =>
            {
                var c = data.Citations[id];
                var key = (c.Kind, c.Title, c.Url, c.Section, c.FirstPage);
                return first.TryGetValue(key, out var same) ? same : first[key] = id;
            }).Distinct(StringComparer.Ordinal)],
        }).ToList();
        return (sentences, [.. first.Values.Select(id => data.Citations[id])]);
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

    /// <summary>
    /// The change a question names in words that leave no doubt: another number of units, or a modifier taken off. Names is
    /// true where it names such a change and not of which line, or which modifier; AsEntered where a line it can be about
    /// already has those units.
    /// </summary>
    /// <param name="called">The lines it calls by what their service is.</param>
    private static (Reply.Change? Change, bool Names, bool AsEntered) Meant(PriceRequestBody request, string? only, string question, List<string> called)
    {
        var units = UnitsNamed().Matches(question);
        var off = WithoutModifier().Match(question);
        if (!Supposes().IsMatch(question) || Why().IsMatch(question) || units.Count > 1 || (units.Count == 1) == off.Success
            || OtherChange().IsMatch(question) || OfAnother(request, only, question))
        {
            return (null, false, false);
        }

        var named = Named(request, only, question);
        var lines = request.Lines.Where(l => named.Count == 0 || named.Contains(l.Id, StringComparer.Ordinal)).ToList();

        // "Both lines with 2 units" and "lines 1 and 2 with 2 units" change them all: each of them by name, or every line
        // where the question names none.
        var all = lines.Count > 1 && (named.Count == 0 ? called.Count == 0 && (EachChanged().IsMatch(question) || EveryLine().IsMatch(question))
            : LineNumbers().Matches(question) is [var list] && list.Groups["n"].Captures.Count > 1);
        if (off.Success)
        {
            // What follows "the modifier" is its name only where a line has it: "without the modifier ON it" names none.
            var modifier = off.Groups["before"] is { Success: true } before ? before.Value : request.Lines.Any(l => Has(l, off.Groups["after"].Value)) ? off.Groups["after"].Value : "";
            return lines.Where(l => modifier.Length == 0 ? l.Modifiers is { Count: > 0 } : Has(l, modifier)).ToList() switch
            {
                [] => (null, false, false),
                [{ Modifiers.Count: 1 } one] => (new Reply.Change([one.Id], null, [], null, null), false, false),
                [var one] when modifier.Length > 0 => (new Reply.Change([one.Id], null, [.. one.Modifiers!.Where(m => !Is(m, modifier))], null, null), false, false),

                // All of them, where what stays on each is the same.
                [var one, .. var more] several when all && Left(one) is var left && more.TrueForAll(l => Left(l).SequenceEqual(left, StringComparer.OrdinalIgnoreCase)) =>
                    (new Reply.Change([.. several.Select(l => l.Id)], null, left, null, null), false, false),
                _ => (null, true, false),
            };

            List<string> Left(LineBody line) => [.. line.Modifiers!.Where(m => modifier.Length > 0 && !Is(m, modifier))];
        }

        var count = units[0].Groups["n"].Value;
        var number = decimal.Parse(count, NumberStyles.Number, CultureInfo.InvariantCulture);
        if (all)
        {
            return lines.TrueForAll(l => (l.Units ?? 1) == number) ? (null, false, true) : (new Reply.Change([.. lines.Select(l => l.Id)], count, null, null, null), false, false);
        }

        return lines is not [var line] ? (null, true, lines.Exists(l => (l.Units ?? 1) == number))
            : (line.Units ?? 1) == number ? (null, false, true)
            : (new Reply.Change([line.Id], count, null, null, null), false, false);

        static bool Has(LineBody line, string modifier) => (line.Modifiers ?? []).Any(m => Is(m, modifier));

        static bool Is(string one, string other) => one.Trim().Equals(other, StringComparison.OrdinalIgnoreCase);
    }

    // Whether a question names a code that is not on the claim, or a line other than the one it was asked for or those there are.
    private static bool OfAnother(PriceRequestBody request, string? only, string question)
    {
        var codes = request.Lines.Select(l => l.Code.Trim().ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        return Code().Matches(question.ToUpperInvariant()).Any(m => !codes.Contains(m.Value))
            || (LineNumbers().IsMatch(question) && !request.Lines.Any(l => (only is null || l.Id == only) && NumbersLine(question, l.Id)));
    }

    /// <summary>The most services named after a question that says only "this": of a claim with more, it points at none.</summary>
    private const int MostServices = 3;

    // The question with the service it points at named after it: of the lines it names, or of the claim's few.
    private static string WithService(string question, PriceRequestBody request, string? only, IReadOnlyList<(string Code, string? Description)> about)
    {
        var named = Named(request, only, question);
        var services = request.Lines.Where(l => named.Count == 0 || named.Contains(l.Id, StringComparer.Ordinal)).Select(l => l.Code.Trim().ToUpperInvariant()).Distinct(StringComparer.Ordinal)
            .Select(code => about.FirstOrDefault(a => a.Code == code)).Where(a => a.Description is { Length: > 0 })
            .Select(a => $"{a.Code}: {(a.Description!.Length > LongestService ? a.Description[..LongestService] : a.Description)}").ToList();
        return services.Count is 0 or > MostServices ? question : $"{question} {(services.Count == 1 ? "The service is" : "The services are")} {string.Join("; ", services)}";
    }

    private const int LongestService = 200;

    private static readonly AnswerSentence MedicareFirst = new(
        "These amounts are what Original Medicare pays when it pays first. Breaking B does not work out what changes when another insurer, Medicaid, Medigap, a Medicare Advantage plan or a hospice pays.", "notice", []);

    /// <summary>What to say of a code or a line a question names that is not on the claim; null for none.</summary>
    private static string? NotOnClaim(PriceRequestBody request, string question)
    {
        var codes = request.Lines.Select(l => l.Code.Trim().ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        if (Code().Matches(question.ToUpperInvariant()).Select(m => m.Value).FirstOrDefault(c => !codes.Contains(c)) is { } code)
        {
            return $"{code} is not on this claim. Add it as a line to see what Medicare pays for it.";
        }

        return LineNumbers().Match(question) is { Success: true } line && !request.Lines.Any(l => NumbersLine(question, l.Id))
            ? $"This claim has no line {line.Groups["n"].Captures[0].Value}." : null;
    }

    // Whose claim a question is about, where the hospital and the clinician each bill; null for both or neither.
    private static string? PayeeIn(string question) => (Hospitals().IsMatch(question), Clinicians().IsMatch(question)) switch
    {
        (true, false) => "facility",
        (false, true) => "clinician",
        _ => null,
    };

    // Whether a question about an amount names a year that no line of the claim is in.
    private static bool OtherYear(PriceRequestBody request, DateOnly today, string question)
    {
        if (!AsksPrice().IsMatch(question))
        {
            return false;
        }

        var years = request.Lines.Select(l => (l.DateOfService ?? today).Year).ToHashSet();
        var said = Years().Matches(question).Select(m => m.Groups["n"] is { Success: true } n ? int.Parse(n.Value, CultureInfo.InvariantCulture) : m.Value.StartsWith("next", StringComparison.OrdinalIgnoreCase) ? today.Year + 1 : today.Year).ToList();
        return said.Count > 0 && !said.Exists(years.Contains);
    }

    private static readonly AnswerSentence AsEntered = new("These amounts are for the claim as entered.", "notice", []);

    private const string OneContractor = "This rule is one Medicare contractor's, for the states it serves. Other contractors can have their own: check the one for the state of the service.";

    private static AiRequest Ask(string question, DateOnly today, Data data, bool levelOne, WhatIfBody? again, bool searched, bool onWeb, bool last, bool change = false)
    {
        var parts = new List<AiPart>
        {
            new("question", question), new("today", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), new("lines", data.ClaimJson()), new("steps", data.StepsJson()), new("result", data.ResultsJson()), new("rules", data.RulesJson()), new("files", data.FilesJson()), new("general", data.GeneralJson()),
            new("passages", data.PassagesJson()) { Document = true },
        };
        if (searched)
        {
            parts.Add(new AiPart("codes", data.CodesJson()));
        }

        if (onWeb)
        {
            parts.Add(new AiPart("webPages", data.PagesJson()) { Document = true });
        }

        if (data.HasFindings)
        {
            parts.Add(new AiPart("findings", data.FindingsJson()) { Document = true });
        }

        if (again is not null)
        {
            parts.Add(new AiPart("priceAgain", JsonSerializer.Serialize(new { again.Lines, again.Changes, again.Problem }, Json)));
        }

        string?[] added = [change ? ChangeInstructions : null, again is null ? null : AgainInstructions, searched ? CodesInstructions : null, onWeb ? WebInstructions : null, last ? NowInstructions : null];
        return new AiRequest(Feature, ModelRoles.Explanations, PromptVersion, string.Join('\n', added.OfType<string>().Prepend(Instructions)), parts)
        {
            LevelOne = levelOne,
            Schema = Schema,
        };
    }

    /// <param name="claim">Whether every line moves as far from its own date, not only the lines of the named one's day.</param>
    /// <returns>What came of it, whether the change was priced and left nothing with a price, and whether that is for want of a modifier.</returns>
    private async Task<(WhatIfBody Again, bool Unpriced, bool NeedsModifier)> PriceAgainAsync(PriceRequestBody request, Reply.Change change, bool claim, LoadRights rights)
    {
        // Model text may hold anything, Level I content included: only a known line and values the engine
        // can take go back to the model and the page (CPT-05).
        string[] named = [.. change.Lines.Where(c => request.Lines.Any(l => l.Id == c))];
        var line = named.FirstOrDefault() ?? string.Empty;
        var changes = new WhatIfChanges(
            decimal.TryParse(change.Units, NumberStyles.Number, CultureInfo.InvariantCulture, out _) ? change.Units : null,
            change.Modifiers?.Where(CodeShape.IsLevelTwoModifier).ToList(),
            change.Setting is "facility" or "nonFacility" or AscSystem.Setting or CriticalAccess.Setting or OppsSystem.Setting ? change.Setting : null,
            change.RentalMonth,
            Date(change.DateOfService))
        {
            OtherModifiers = change.Modifiers?.Count(m => !CodeShape.IsLevelTwoModifier(m)) is > 0 and var others ? others : null,
        };
        if (Changed(request, change, claim) is not { } changed)
        {
            return (new WhatIfBody(line, changes, null, "The changes asked for are not ones Breaking B can price.") { Lines = named }, false, false);
        }

        // A month of rental says nothing of an item billed as bought.
        if (change is { RentalMonth: not null, Units: null, Modifiers: null, Setting: null, DateOfService: null }
            && request.Lines.Where(l => named.Contains(l.Id)).Select(l => (l.Id, Bought: (l.Modifiers ?? []).FirstOrDefault(m => m is "NU" or "UE"))).ToList() is var bought && bought.TrueForAll(l => l.Bought is not null))
        {
            return (new WhatIfBody(line, changes, null, $"{ClaimAmounts.Capital(ClaimAmounts.Lines(named))} {(named.Length == 1 ? "is" : "are")} billed as bought, with modifier {string.Join(" or ", bought.Select(l => l.Bought).Distinct())}, so a rental month does not apply.") { Lines = named }, false, false);
        }

        string[] lines = [.. named, .. changed.Lines.Zip(request.Lines).Where(l => !IsSame(l.First, l.Second) && !named.Contains(l.First.Id)).Select(l => l.First.Id)];

        var outcome = await pricing.PriceAsync(changed with { Include = [] }, rights, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), Channels.Ai);
        return outcome.Result is { } result
            ? (new WhatIfBody(line, changes, result, null) { Lines = lines }, false, false)
            : (new WhatIfBody(line, changes, null, outcome.Unpriced?.Detail ?? string.Join(" ", outcome.Errors.Select(e => e.Message))) { Lines = lines }, outcome.Unpriced is not null,
                outcome.Unpriced is { Reason: ReasonCodes.MissingInput, Detail: var lacks } && lacks.Contains("modifier", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What a change makes of each line it moves, in words that follow an amount, such as "with 3 units" or "in a facility".</summary>
    private static IEnumerable<(string Line, string Words)> InWords(PriceRequestBody request, Reply.Change change, bool claim)
    {
        foreach (var (now, was) in Changed(request, change, claim) is { } changed ? changed.Lines.Zip(request.Lines) : [])
        {
            if (IsSame(now, was))
            {
                continue;
            }

            List<string?> says = [now.Units == was.Units ? null : $"with {(now.Units ?? 1).ToString("0.###", CultureInfo.InvariantCulture)} {(now.Units == 1 ? "unit" : "units")}"];
            string[] before = [.. was.Modifiers ?? []], after = [.. now.Modifiers ?? []];
            string[] added = [.. after.Except(before, StringComparer.OrdinalIgnoreCase)], gone = [.. before.Except(after, StringComparer.OrdinalIgnoreCase)];
            if (added.Concat(gone).Any(m => !CodeShape.IsLevelTwoModifier(m)))
            {
                // Their names stay out of AI answers (CPT-05).
                yield return (now.Id, "with the change");
                continue;
            }

            says.Add((added.Length, gone.Length) switch
            {
                (0, 0) => null,
                (0, _) => $"without {Modifiers(gone)}",
                (_, 0) => $"with {Modifiers(added)}",
                _ => $"with {Modifiers(added)} instead of {string.Join(" and ", gone)}",
            });
            says.Add(now.Setting == was.Setting ? null : now.Setting switch
            {
                "facility" => "in a facility",
                "nonFacility" => "in an office or at home",
                AscSystem.Setting => "at an ambulatory surgical center",
                OppsSystem.Setting => "at a hospital outpatient department",
                CriticalAccess.Setting => "at a critical access hospital",
                _ => "with the change",
            });
            says.Add(now.RentalMonth == was.RentalMonth ? null : $"in rental month {now.RentalMonth}");
            says.Add(now.DateOfService == was.DateOfService ? null : $"on {now.DateOfService:yyyy-MM-dd}");
            yield return (now.Id, string.Join(", ", says.OfType<string>()));
        }

        static string Modifiers(string[] of) => $"{(of.Length == 1 ? "modifier" : "modifiers")} {string.Join(" and ", of)}";
    }

    // One line when written out the same, whatever list its modifiers are in and whether one unit is said.
    private static bool IsSame(LineBody one, LineBody other) =>
        one with { Modifiers = other.Modifiers, Units = other.Units } == other && (one.Units ?? 1) == (other.Units ?? 1)
        && (one.Modifiers ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(other.Modifiers ?? []);

    /// <summary>The request with the lines of a change changed, or null when it names none or is not a valid one.</summary>
    private static PriceRequestBody? Changed(PriceRequestBody request, Reply.Change change, bool claim)
    {
        var of = change.Lines.Distinct(StringComparer.Ordinal).ToList();
        if (of.Count == 0 || !of.TrueForAll(c => request.Lines.Any(l => l.Id == c)))
        {
            return null;
        }

        PriceRequestBody? changed = request;
        foreach (var line in of)
        {
            changed = changed is null ? null : Changed(changed, change, request.Lines.ToList().FindIndex(l => l.Id == line), claim);
        }

        return changed;
    }

    private static PriceRequestBody? Changed(PriceRequestBody request, Reply.Change change, int index, bool claim)
    {
        var line = request.Lines[index];
        if (change.Units is { } units)
        {
            if (!decimal.TryParse(units, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) || value <= 0)
            {
                return null;
            }

            line = line with { Units = value };
        }

        // Level II modifiers, or those the line has: a model never adds Level I content to a request (CPT-05).
        if (change.Modifiers is { } modifiers)
        {
            if (modifiers.Count > 4 || !modifiers.All(m => CodeShape.IsLevelTwoModifier(m) || (line.Modifiers ?? []).Contains(m)))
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
        if (change.DateOfService is { } day)
        {
            if (Date(day) is not { } on)
            {
                return null;
            }

            // The lines of one day are priced together, so they move to the other date together.
            var was = line.DateOfService;
            lines = [.. lines.Select(l => l.DateOfService == was ? l with { DateOfService = on } : claim && l.DateOfService is { } own ? l with { DateOfService = own.AddYears(-1) } : l)];
        }

        return request with { Lines = lines, BundleId = request.BundleId };
    }

    private static DateOnly? Date(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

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
    private static (IReadOnlyList<AnswerSentence> Kept, AnswerReview Review) Check(Reply? reply, Data data, string question)
    {
        var codes = data.Codes(question);
        var kept = new List<AnswerSentence>();
        int cited = 0, unknownCitations = 0, unknownAmounts = 0;
        foreach (var sentence in reply?.Answer ?? [])
        {
            var text = Address().Replace(sentence.Text ?? "", "").Trim();
            // An ID belongs in the citations, not in the words.
            var inText = Id().Matches(text).SelectMany(m => m.Groups["id"].Captures.Select(c => c.Value)).Where(data.Citations.ContainsKey);
            var given = (sentence.Citations ?? []).Concat(inText).Distinct(StringComparer.Ordinal).ToList();
            text = Kinds().Replace(Spaces().Replace(Id().Replace(text, ""), " ").Trim(), "$1");
            var citations = given.Where(data.Citations.ContainsKey).ToList();
            (cited, unknownCitations) = (cited + given.Count, unknownCitations + given.Count - citations.Count);
            // What the model was sent, or how it was read, tells the person nothing: the rest of the text stands.
            var kind = sentence.Kind == "fact" && citations.Count > 0 ? "fact" : sentence.Kind == "interpretation" ? "interpretation" : null;
            text = string.Join(' ', Stops().Split(text).Where(s => !Given().IsMatch(s) && !Admits().IsMatch(s)));
            if (Telephone().IsMatch(text) || data.Contradicts(text, citations))
            {
                // One that calls a line denied that Medicare pays is wrong.
                continue;
            }

            text = data.WithDollars(data.WithoutWrongSchedules(text));
            var amountsKnown = data.AmountsKnown(text, citations) && !AmountInWords().IsMatch(text);
            unknownAmounts += amountsKnown ? 0 : 1;
            if (text.Length == 0 || kind is null || !amountsKnown || !Code().Matches(text).All(m => codes.Contains(m.Value)))
            {
                continue;
            }

            kept.Add(new AnswerSentence(text, kind, citations));
        }

        var sentences = reply?.Answer?.Count ?? 0;
        return (kept, new AnswerReview(sentences, sentences - kept.Count, unknownAmounts, cited, unknownCitations));
    }

    // A telephone number is the model's own: nothing it is sent is there to be called.
    [GeneratedRegex(@"(?<![\w-])(?:1[\s.-]?)?(?:\([0-9]{3}\)\s?|[0-9]{3}[\s.-])[0-9A-Z]{3}[\s.-][0-9A-Z]{4}(?![\w-])|\b1-8[0-9]{2}-[0-9A-Z-]{5,}", RegexOptions.None)]
    internal static partial Regex Telephone();

    // An amount in words, which cannot be held against the estimate's.
    [GeneratedRegex(@"\b(?:hundred|million|thousand|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety|one|two|three|four|five|six|seven|eight|nine)(?:[\s-]+\w+)?\s+dollars?\b", RegexOptions.IgnoreCase)]
    internal static partial Regex AmountInWords();

    // A HCPCS code: a letter and four digits, or four digits and a digit or letter, on its own; not a ZIP code said to be one.
    [GeneratedRegex(@"(?<!\bZIP(?:\s+code)?\s)(?<![\w.,$-])(?:[A-V][0-9]{4}|[0-9]{4}[0-9A-Z])(?![\w%]|[.,-][0-9])")]
    private static partial Regex Code();

    [GeneratedRegex(@"\b(?:last|previous|prior)\s+year\b|\byear\s+(?:ago|before|earlier)\b", RegexOptions.IgnoreCase)]
    private static partial Regex LastYear();

    /// <summary>The suggested question, which is answered from the two prices alone.</summary>
    [GeneratedRegex(@"^\W*what(?:'s|’s|\s+has)?\s+changed\s+(?:since|from)\s+last\s+year\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex SinceLastYear();

    [GeneratedRegex(@"^\W*(?:lines?\s*#?|L)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex LineWords();

    // The kind of a sentence, which a model sometimes writes after it as well.
    [GeneratedRegex(@"([.!?])\s*[(\[]?(?:fact|interpretation)[)\]]?\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex Kinds();

    // An address a model wrote has no authority and is never shown (AI-07): links, and bare names with a path or a
    // common top-level domain.
    [GeneratedRegex(@"(?:https?://|www\.)\S+|\b[\w-]+(?:\.[\w-]+)*\.(?:gov|com|org|net|edu|io|us)\b(?:/\S*)?", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@"\s*\[(?<id>[ACFGLMNPRSW][0-9]{1,3})(?:\s*[,;]\s*(?<id>[ACFGLMNPRSW][0-9]{1,3}))*\]")]
    private static partial Regex Id();

    [GeneratedRegex(@"^\W*why\b", RegexOptions.IgnoreCase)]
    private static partial Regex Why();

    [GeneratedRegex(@"\b(?:payment\s+systems?|fee\s+schedules?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AsksSystem();

    // What a question about what is wrong is about: the claim, or lines of it.
    private const string TheClaim =
        @"(?:any\s+line|here|it|lines?\s*#?\s*[0-9]+(?:\s*(?:,\s*and|,|and|or|through|to|-)\s*[0-9]+)*|these|this|(?:(?:all|any|each)\s+of\s+)?(?:each|every|my|our|the|these|this)\s+(?:(?:entire|patient['’]s|whole)\s+)?(?:bill|claim|estimate|lines?))(?:\s+(?:in|of|on)\s+(?:my|the|this)\s+claim)?";

    private const string Faults = "(?:anything|denials?|errors?|issues?|mistakes?|problems?)";
    private const string Sends = @"(?:bill|send|submit)(?:\s+(?:it|them|this|(?:my|the|this)\s+claim))?(?:\s+to\s+Medicare)?";

    /// <summary>
    /// A question about what is wrong with the claim or a line, and nothing else, which Breaking B's own checks answer. With
    /// more in it, such as another payer, a date of service or a second question, "nothing to fix" could be false.
    /// </summary>
    [GeneratedRegex(
        @"^\W*(?:(?:(?:can|could)\s+you\s+|please\s+)?(?:check|say|see|show\s+me|tell\s+me)\s+(?:if\s+)?)?(?:"
        + @"(?:what(?:['’]?s|\s+is|\s+are|\s+could\s+be)?|(?:is|are)|(?:is|are)\s+there|do\s+you\s+see|does\s+Breaking\s+B\s+see)?\s*(?:an?\s+|any\s*|the\s+|something\s+)*(?:thing\s+)?(?:" + Faults + @"\s+)?(?:wrong|errors?|issues?|mistakes?|problems?)(?:\s+there)?\s+(?:in|on|with)\s+" + TheClaim
        + @"|(?:(?:are|is)\s+(?:there\s+)?any(?:thing)?\s+|any\s+)(?:wrong|errors?|issues?|mistakes?|problems?)(?:\s+here)?"
        + @"|(?:does|do)\s+" + TheClaim + @"\s+have\s+(?:an?\s+|any\s+)?" + Faults
        + @"|" + TheClaim + @"\s+for\s+(?:an?\s+|any\s+)?" + Faults
        + @"|(?:are|is)\s+" + TheClaim + @"\s+(?:correct|ok(?:ay)?|ready(?:\s+to\s+(?:be\s+(?:billed|sent|submitted)|" + Sends + @"))?)"
        + @"|can\s+(?:I|we)\s+(?:send|submit)\s+(?:it|this|(?:my|the|this)\s+claim)"
        + @"|(?:what|which\s+lines?)\s+(?:do|must|should)\s+(?:I|we)\s+(?:need\s+to\s+|have\s+to\s+)?(?:correct|fix)"
        + @"|(?:what|which\s+lines?)\s+needs?\s+(?:to\s+be\s+(?:corrected|fixed)|fixing)"
        + @"|do\s+(?:I|we)\s+need\s+to\s+(?:correct|fix)\s+anything"
        + ")"
        // What may follow: where, what to do about it, and that it is to be sent.
        + @"(?:\s+(?:in|on|with)\s+" + TheClaim + @")?(?:\s+that\s+(?:(?:I|we)\s+(?:must|need\s+to|should)\s+(?:correct|fix)|(?:must|needs?\s+to|should)\s+be\s+(?:corrected|fixed)))?"
        + @"(?:\s*[,.?;]?\s*(?:and\s+|so\s+)?(?:how|what)\s+(?:can|do|must|should)\s+(?:I|we)\s+(?:need\s+to\s+|have\s+to\s+)?(?:change|correct|do|fix)(?:\s+(?:about\s+)?(?:it|them|this))?(?:\s+(?:in|on|with)\s+" + TheClaim + @")?)?"
        + @"(?:\s*,?\s*before\s+(?:I|we)\s+" + Sends + @")?\W*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex WhatIsWrong();

    /// <summary>A question about another claim than the one entered: one with a change, or an earlier one.</summary>
    [GeneratedRegex(@"\b(?:compared|if|instead|last(?!\s+line)|previous|prior|suppose|without|would)\b|\bwith\s+[0-9]+\s+(?:minutes?|units?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Supposes();

    // What a change can be made to: with a word that supposes something, the question may be about another claim.
    [GeneratedRegex(@"\b(?:dates?\s+of\s+service|facility|home|hospital|minutes?|modifiers?|month|office|rent\w*|units?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Changeable();

    [GeneratedRegex(@"(?<![\w.,$-])(?<n>20[0-9]{2})(?![\w%]|[.,-][0-9])|\b(?:next|this)\s+year\b", RegexOptions.IgnoreCase)]
    private static partial Regex Years();

    // "What would the claim pay without line 2?", and nothing else.
    [GeneratedRegex(@"^\W*(?:how\s+much|what)\b[^.?!;]*\b(?:allow|amount|be|come\s+to|cost|owe|pay|total)\b[^.?!;]*\bwithout\s+line\s*#?\s*(?<n>[0-9]+)\W*$|^\W*without\s+line\s*#?\s*(?<n>[0-9]+)\s*,?\s*(?:how\s+much|what)\b[^.?!;]*\b(?:allow|amount|be|come\s+to|cost|owe|pay|total)\b[^.?!;]*\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex WithoutLine();

    // Another insurer or a plan in Medicare's place or beside it, or a hospice: Original Medicare paying first is not the whole answer.
    [GeneratedRegex(@"\b(?:secondary\s+(?:claim|insur\w+|pay(?:er|ment|or)s?)|(?:pays?|paid|paying|is)\s+(?:second(?:ary)?|last(?!\s+(?:month|quarter|time|week|year)))|(?:another|other|private|commercial|supplement(?:al|ary)?)\s+(?:insurance|insurer|payer|plan)s?|Medicare\s+Advantage|(?:advantage|supplement)\s+plans?|part\s+C|HMO|PPO|Medicaid|Medi-?gap|dual(?:ly)?[\s-]+eligib\w+|QMB|TRICARE|workers['’]?\s+comp\w*|(?:employer|group\s+health)\s+(?:insurance|plan)s?|hospice)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OtherPayer();

    [GeneratedRegex(@"\b(?:facility|hospital)(?:['’]s)?\b(?!\s+outpatient)", RegexOptions.IgnoreCase)]
    private static partial Regex Hospitals();

    [GeneratedRegex(@"\b(?:clinician|doctor|physician(?!\s+fee)|practitioner|surgeon)(?:['’]s)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Clinicians();

    // A question with its own short answer, such as yes or the name of a line, though it speaks of every line.
    [GeneratedRegex(@"^\W*(?:are|can|could|did|do|does|has|have|how\s+many|is|should|was|were|which|will|would)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AsksWhether();

    [GeneratedRegex(@"\b(?:altogether|in\s+all|in\s+total|total)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AsksTotal();

    // Changes that are not read from the words alone.
    [GeneratedRegex(@"\b(?:date|facility|home|hospital|minutes?|month|office|rent\w*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OtherChange();

    // Not a limit, a comparison or what a price is for: "per 15 units", "the limit is 2 units", "more than 10 units".
    [GeneratedRegex(@"(?<!\b(?:above|limit(?:\s+(?:is|of|was))?|maximum(?:\s+of)?|over|per|than|up\s+to)\s+)(?<![\w.,$-])(?<n>[0-9]{1,5}(?:\.[0-9]{1,3})?)\s+units?\b", RegexOptions.IgnoreCase)]
    private static partial Regex UnitsNamed();

    // "Without the modifier", "without modifier RT" and "without the NU modifier".
    [GeneratedRegex(@"\bwithout\s+(?:(?:a|an|any|its|that|the|this)\s+)?(?:(?<before>(?-i:[A-Z0-9]{2}))\s+)?modifiers?\b(?:\s+(?<after>(?-i:[A-Z0-9]{2}))\b)?", RegexOptions.IgnoreCase)]
    private static partial Regex WithoutModifier();

    // A change made to each of the lines: "if both had 2 units", "2 units on each line".
    [GeneratedRegex(@"\bboth\b(?!\s+(?:cases|deductible|sides))|\b(?:all|each|every)\s+(?:one\s+)?(?:of\s+)?(?:the\s+|them\b|these\s+)?(?:(?:[0-9]+|two|three|four|five|six)\s+)?(?:\w+\s+)?(?:codes?|items?|lines?|services?)\b|\b(?:all|each)\s+of\s+them\b", RegexOptions.IgnoreCase)]
    private static partial Regex EachChanged();

    // Words that point at the service without naming it.
    [GeneratedRegex(@"\b(?:it(?!\s+(?:mean|say)s?\b)|this(?!\s+(?:amount|bill|case|claim|deductible|estimate|line|modifier|month|number|point|price|time|total|week|year)s?\b)|(?:the|that|these|those)\s+(?:code|drug|item|procedure|service|test|treatment)s?|lines?\s*#?\s*[0-9]+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Points();

    // The fee schedules a sentence can name, with the payment systems whose lines it is true of.
    private static readonly (Regex Named, string[] Systems)[] Schedules =
    [
        (PhysicianSchedule(), ["physician-fee-schedule", "anesthesia", "vaccine-administration", "opps", "asc"]),
        (LabSchedule(), ["clinical-lab", "opps"]),
        (EquipmentSchedule(), ["dmepos", "opps"]),
        (AmbulanceSchedule(), ["ambulance"]),
        (DrugSchedule(), ["part-b-drugs", "opps", "asc"]),
        (HospitalSchedule(), ["opps"]),
    ];

    // "Lines 1 and 2 are priced from", all of them under what follows.
    [GeneratedRegex(@"^\W*(?:both\s+)?lines\s+[0-9]+(?:\s*(?:,\s*and|,|and|&|through|to|-|–)\s*[0-9]+)+\s+are\s+(?:all\s+|both\s+)?(?:paid|priced)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ListOfLines();

    [GeneratedRegex(@"\b(?:OPPS|(?:hospital\s+)?outpatient\s+(?:prospective\s+payment\s+system|rates?))\b", RegexOptions.IgnoreCase)]
    private static partial Regex HospitalSchedule();

    [GeneratedRegex(@"\b(?:physician\s+fee\s+schedule|M?PFS)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PhysicianSchedule();

    [GeneratedRegex(@"\blab(?:oratory)?\s+fee\s+schedule\b", RegexOptions.IgnoreCase)]
    private static partial Regex LabSchedule();

    [GeneratedRegex(@"\b(?:DMEPOS|DME|equipment)\s+fee\s+schedule\b", RegexOptions.IgnoreCase)]
    private static partial Regex EquipmentSchedule();

    [GeneratedRegex(@"\bambulance\s+fee\s+schedule\b", RegexOptions.IgnoreCase)]
    private static partial Regex AmbulanceSchedule();

    [GeneratedRegex(@"\b(?:part\s+B\s+)?drugs?\s+(?:fee\s+schedule|prices?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DrugSchedule();

    // Only of every line of the claim: "all the physician lines" says something of some of them.
    [GeneratedRegex(@"\b(?:all|both|each|every)\s+(?:of\s+)?(?:the\s+|these\s+)?(?:(?:[0-9]+|two|three|four|five|six)\s+)?lines?\b", RegexOptions.IgnoreCase)]
    private static partial Regex OfEveryLine();

    // A question about the claim's total, not only about a line.
    [GeneratedRegex(@"\b(?:altogether|claim|estimate|everything|total)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AsksClaim();

    // Words that make a sentence about fee schedules say something else than which one a line is under.
    [GeneratedRegex(@"\b(?:but|except|if|most|neither|never|no|nor|not|other|outside|rather|some|than|unless|unlike|whereas|which|while|without)\b|n['’]t\b", RegexOptions.IgnoreCase)]
    private static partial Regex Qualified();

    /// <summary>A question about how often a service is covered, which a limit on the units of a day does not answer. "Used every day" says what the service is, not what is asked.</summary>
    [GeneratedRegex(@"\b(?:how\s+(?:frequently|many\s+times|often|soon)|(?<!\bdaily\s+)frequency)\b(?![^.?!]*\b(?<!\b(?:need(?:ed|s)?|takes?|taken|tests?|used?|wears?|worn)\s+(?:\w+\s+)?)(?:(?:a|each|every|one|per|same|single)\s+(?:calendar\s+)?(?:date|day|DOS)\b(?!\s+supply)|daily\b(?![\s-]+(?:dos\w+|supply|use|wear))))|\bhow\s+long\s+(?:before|until)\b", RegexOptions.IgnoreCase)]
    internal static partial Regex HowOften();

    /// <summary>Whether a question asks more than one thing.</summary>
    internal static bool AsksMore(string question) => SecondPart().IsMatch(question);

    // More than one thing asked: another sentence or clause.
    [GeneratedRegex(@"[.?!,;:]\s+\S|\b(?:also|and|but|or)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SecondPart();

    [GeneratedRegex(@"\b(?:each|every)\s+(?:single\s+)?line\b|\ball\s+(?:of\s+)?(?:the\s+|these\s+|my\s+)?(?:\w+\s+)?lines\b|\bline[\s-]+by[\s-]+line\b", RegexOptions.IgnoreCase)]
    private static partial Regex EveryLine();

    [GeneratedRegex(@"\b(?:calculat\w+|explain\w*|worked\s+out|work\s+out)\b|\bhow\s+(?:is|are|was|were)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Explains();

    [GeneratedRegex(@"\bhow much\b|\b(?:allow(?:ed|s)?|amounts?|calculat\w+|costs?|explain\w*|owes?|pa(?:id|y|ys)|prices?|priced|worked out|work out)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AsksAmounts();

    // A question about a line that comes to nothing.
    [GeneratedRegex(@"\$?\b0(?:\.00)?\b|\b(?:den(?:ied|ies|y)|nothing|zero)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Nothing();

    // Says outright that a line is denied or over its limit, with no "not", "if" or "would" to make it something else.
    [GeneratedRegex(@"\b(?:is|are|was|were|been|gets?|being)\s+denied\b|\bdenies\s+(?:all|both|each|every|it|lines?|them|this)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Denied();

    // Words that make a sentence one about this claim rather than about a rule.
    [GeneratedRegex(@"\b(?:claim|estimate|it|lines?|these|they|this|your?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OfTheClaim();

    [GeneratedRegex(@"\b(?:over|above|exceeds?|more than)\s+(?:the|its|their)\s+(?:[\w-]+\s+){0,3}limits?\b", RegexOptions.IgnoreCase)]
    private static partial Regex OverLimit();

    [GeneratedRegex(@"\b(?:can|could|if|may|might|neither|never|no|none|nor|not|unless|until|when|whether|without|would)\b|n['’]t\b", RegexOptions.IgnoreCase)]
    private static partial Regex NotOutright();

    [GeneratedRegex(@"(?<=[.!?;])\s+")]
    private static partial Regex Ends();

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex Stops();

    /// <summary>A question about an amount, which a new price answers.</summary>
    [GeneratedRegex(@"\bhow much\b|\b(?:amounts?|costs?|owes?|pa(?:id|y|ys)|prices?|priced)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AsksPrice();

    [GeneratedRegex(@"/clm104c(?!18)[0-9]+", RegexOptions.IgnoreCase)]
    private static partial Regex ClaimsManual();

    // An answer that says it has none.
    [GeneratedRegex(
        @"\bI\s+(?:am\s+(?:not\s+able|unable)|can(?:\s?not|['’]t)|could(?:\s+not|n['’]t)|do(?:\s+not|n['’]t))\s+(?:\w+\s+)?(?:confirm|determine|find|have|know|say|see|tell)\b"
        + @"|\b(?:is|are|was|were)(?:\s+not|n['’]t)\s+(?:\w+\s+)?(?:addressed|answered|covered|given|included|listed|provided|shown|specified|stated)\s+(?:here|in\s+(?:these|the)\s+(?:cited\s+)?(?:data|excerpts?|materials?|pages?|passages?|sources?))\b"
        + @"|\b(?:from|in)\s+these\s+(?:data|excerpts|materials|pages|passages|sources)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Admits();

    // What Medicare covers a service for, and what has to be on record.
    [GeneratedRegex(@"\bcoverage\b|\bcovered\s+(?:for|if|when)\b|\bwhen\s+(?:does|is|will)\b[^.?!]*\bcover(?:ed|s)?\b|\b(?:criteria|diagnos\w+|document(?:ation|ed)|medical(?:ly)?\s+necess\w+)\b|\brecords?\s+(?:have\s+to|must|need|should)\b|\bmust\s+(?:the\s+)?(?:\w+\s+)?(?:chart|notes?|records?)\b|\b(?:chart|notes?)\s+(?:have\s+to|must|need|should)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AsksCoverage();

    // What the model was sent, spoken of as such.
    [GeneratedRegex(
        @"\b(?:context|data|material|passages?|traces?)(?: (?:that|which))?(?: (?:you|I)(?: have|'ve|’ve| was| were)?| (?:is|are|was|were))? (?:gave|given|provided|sent|shared|shown)\b|\bI (?:was|have been) (?:given|sent)\b|\byou (?:gave|sent) me\b|\bin what was (?:given|provided|sent)\b|\b(?:missing from|in) this view\b"
        + @"|\b(?:documents?|excerpts?|information|pages?|sources?|text)(?: (?:that|which))? (?:you|I)(?: have|'ve|’ve| was| were)? (?:gave|given|provided|sent|shared|shown)\b|\b(?:steps?|traces?) (?:given|listed|provided|shown)\b[^.]*\b(?:covers?|only)\b|^This asks (?:about|for|how|what)\b|\b(?:as|because|since) (?:the|this|your) question\b|^(?:the|this|your) question (?:asks|is about)\b|\b(?:fetched|read|retrieved|searched|verified) by Breaking B\b|\bBreaking B (?:fetched|read|retrieved|searched|used|verified)\b|\bthe cited (?:page|rule|source)s?\b|\bpriced[\s-]again\s+(?:amounts?|claim|estimate|record|result)s?\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Given();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    // An amount of money in any common form: $80, 80 dollars, USD 80 or 80 USD.
    [GeneratedRegex(@"\$\s?(?<n>[0-9][0-9,]*(?:\.[0-9]+)?)|(?<![0-9.,])(?<n>[0-9][0-9,]*(?:\.[0-9]+)?)\s*(?:dollars?|usd)\b|\busd\s*(?<n>[0-9][0-9,]*(?:\.[0-9]+)?)", RegexOptions.IgnoreCase)]
    internal static partial Regex Dollars();

    [GeneratedRegex(@"(?<![\w.,])(?<n>[0-9]+(?:\.[0-9]+)?)\s*(?:%|percent\b)", RegexOptions.IgnoreCase)]
    private static partial Regex Percentages();

    // What share Medicare pays, not what anyone else does.
    [GeneratedRegex(@"\bMedicare\b(?:(?!\b(?:beneficiary|coinsurance|patient)\b)[^.;])*?(?<![\w.,])(?<n>[0-9]+(?:\.[0-9]+)?)\s*(?:%|percent\b)", RegexOptions.IgnoreCase)]
    private static partial Regex MedicareShare();

    // Where a sentence goes on to another statement, such as what another line is paid under.
    [GeneratedRegex(@",?\s+(?:and|but|while)\s+(?=lines?\s*#?[0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex AndLine();

    // A five-digit number said to be a ZIP code is no code.
    [GeneratedRegex(@"\bZIP(?:\s+codes?)?(?:\s+(?:is|of))?\s*[:#]?\s*[0-9]{5}(?:-[0-9]{4})?\b", RegexOptions.IgnoreCase)]
    private static partial Regex ZipSaid();

    /// <summary>A question without the numbers it calls a ZIP code, to tell whether it may hold a Level I code.</summary>
    internal static string WithoutZip(string question) => ZipSaid().Replace(question, " ");

    /// <summary>A question as web search gets it, which is never sent a ZIP code.</summary>
    private static string HideZip(string question) => ZipSaid().Replace(question, "ZIP code");

    // The same amount without its currency: the number a word for money leads to, such as "pays 80" or "allowed amount is
    // 412.37", unless it counts something else or is a year.
    [GeneratedRegex(
        @"\b(?:allowed|amounts?|charges?|comes?\s+to|co-?insurance|co-?payments?|costs?|deductible|fees?|owes?|paid|payments?|pays?|prices?|rates?|totals?)\s*(?:(?:a|about|amount|are|at|be|becomes|comes|for|is|just|now|of|only|out|this|to|was|will|would)\s+|[:=]\s*){0,5}(?<n>[0-9][0-9,]*(?:\.[0-9]+)?)(?![0-9,]*(?:\.?[0-9]|\s*(?:%|-?(?:claims?|codes?|days?|hours?|lines?|miles?|minutes?|modifiers?|months?|percent|services?|times|units?|visits?|years?)\b)))(?<!(?<![0-9,.])(?:19|20)[0-9]{2})",
        RegexOptions.IgnoreCase)]
    internal static partial Regex MoneyWords();

    // An amount in cents without its currency.
    [GeneratedRegex(@"(?<![\w$.,-])[0-9][0-9,]*\.[0-9]{2}(?![\w]|[.,][0-9]|\s*(?:%|percent\b|dollars?\b|usd\b))", RegexOptions.IgnoreCase)]
    private static partial Regex Bare();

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

        // The same amounts by the line they are of; those of the whole claim under no line.
        private readonly Dictionary<string, HashSet<decimal>> _amountsOf = new(StringComparer.Ordinal);
        private const string WholeClaim = "";

        // Every percentage in the records and steps of a line, which a sentence about it may give.
        private readonly Dictionary<string, HashSet<decimal>> _percentages = new(StringComparer.Ordinal);

        // Each web finding's amount, by its citation ID.
        private readonly Dictionary<string, decimal> _findingAmounts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<decimal>> _passageNumbers = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

        public Dictionary<string, CitationBody> Citations { get; } = new(StringComparer.Ordinal);

        private readonly List<object> _rules = [];

        public string RulesJson() => JsonSerializer.Serialize(_rules, Json);

        /// <summary>What Medicare's files or rules say about a code, citable as M1, M2 and so on.</summary>
        public void AddRule(IReadOnlyList<string> lines, string code, string text, object details)
        {
            var id = $"M{_rules.Count + 1}";
            Citations[id] = new CitationBody { Id = id, Kind = "result", Title = $"{ClaimAmounts.Capital(ClaimAmounts.Lines(lines))}: {text}", Line = lines[0] };
            _rules.Add(new { id, lines, code, text, details });
        }

        public int TraceLength => StepsJson().Length + FilesJson().Length + ResultsJson().Length;

        private readonly List<object> _results = [];

        public string ResultsJson() => JsonSerializer.Serialize(_results, Json);

        /// <summary>
        /// The result's records, citable as R1, R2 and so on: why a line or amount is unavailable, what needs attention
        /// and its next steps, the labels, the checks and the state of loading missing data. Its amounts are the
        /// engine's, so an answer may state them.
        /// </summary>
        public void AddResult(PricingOutcome outcome, IReadOnlySet<string> only)
        {
            if (outcome.Unpriced is { } unpriced)
            {
                var says = Add(unpriced.Line, "why it could not be priced", unpriced.Detail, new
                {
                    reason = unpriced.Reason,
                    availablePricingDates = Ranges(unpriced.AvailablePricingDates),
                    nextSteps = unpriced.NextSteps.Select(s => s.Action),
                    dataLoad = unpriced.Data?.Outcome,
                });
                if (unpriced.Line is { } alone)
                {
                    _unpriced[alone] = says with { Text = $"Line {alone}: no price. {unpriced.Detail}" };
                }

                return;
            }

            if (outcome.Result is not { } result)
            {
                return;
            }

            AddLines(result.Lines, result.Labels, string.Empty, only);
            AddClaimAmounts(result.Lines, string.Empty);
            if (result.Provisional is { } provisional)
            {
                AddLines(provisional.Lines, provisional.Labels, "estimate with earlier rates, ", only);
            }

            if (result.Supplied is { } supplied)
            {
                AddLines(supplied.Lines, supplied.Labels, "estimate with your supplied rate, ", only);
            }
        }

        private void AddLines(IReadOnlyList<LineBodyResult> lines, IReadOnlyList<ReasonBody> labels, string scenario, IReadOnlySet<string> only)
        {
            AddAmounts(lines, scenario);
            foreach (var line in lines)
            {
                if (line.Unavailable is { } why)
                {
                    Add(line.Id, "why it could not be priced", why.Text, new { reason = why.Reason, availablePricingDates = Ranges(line.AvailablePricingDates), dataLoad = line.Data?.Outcome }, scenario);
                }

                if (!only.Contains(line.Id))
                {
                    continue;
                }

                foreach (var item in line.Attention)
                {
                    Add(line.Id, "needs attention", item.Text, new { reason = item.Reason, affects = item.Affects, nextSteps = item.NextSteps.Select(s => s.Action) }, scenario);
                }

                foreach (var estimate in line.Estimates)
                {
                    var system = estimate.PaymentSystem;
                    foreach (var (kind, amount) in estimate.Amounts)
                    {
                        if (amount.Value is { } value)
                        {
                            Remember(value, line.Id);
                        }

                        foreach (var met in amount.Scenarios ?? [])
                        {
                            Remember(met.Value, line.Id);
                        }

                        if (amount is { Status: "unavailable", Reason: { } gap })
                        {
                            Add(line.Id, $"{system}, why the {kind} amount is unavailable", gap.Text, new { paymentSystem = system, amount = kind, reason = gap.Reason }, scenario);
                        }
                    }

                    // What denies the line has a record of its own, with its amounts.
                    foreach (var label in estimate.Facts.Defaults.Where(d => d != Denials.Of(estimate)))
                    {
                        Add(line.Id, $"{system}, label", label.Text, new { paymentSystem = system, reason = label.Reason }, scenario);
                    }

                    foreach (var item in estimate.Attention)
                    {
                        Add(line.Id, $"{system}, needs attention", item.Text, new { paymentSystem = system, reason = item.Reason, affects = item.Affects, nextSteps = item.NextSteps.Select(s => s.Action) }, scenario);
                    }

                    foreach (var check in estimate.Checks)
                    {
                        var says = check.Reasons.Select(r => r.Text).Concat(check.Findings.Select(f => f.Text)).ToList();
                        Add(line.Id, $"{system}, check {check.Check}", says.Count > 0 ? string.Join(" ", says) : $"check {check.Check}, {check.Status}", new
                        {
                            paymentSystem = system,
                            check = check.Check,
                            status = check.Status,
                            reasons = check.Reasons.Select(r => r.Text),
                            findings = check.Findings.Select(f => f.Text),
                        }, scenario);
                    }
                }
            }

            foreach (var label in labels)
            {
                Add(null, "label on the whole result", label.Text, new { reason = label.Reason }, scenario);
            }
        }

        /// <summary>What Medicare allows and who pays it for each line, in one record each, so that every line can be answered about.</summary>
        public void AddAmounts(IEnumerable<LineBodyResult> lines, string scenario)
        {
            foreach (var line in lines)
            {
                var amounts = new HashSet<string>(StringComparer.Ordinal);
                var parts = ClaimAmounts.OfLine(line).ToList();
                _seen.Add(line.Id);
                if (scenario.Length == 0)
                {
                    _systems[line.Id] = [.. line.Estimates.Select(e => e.PaymentSystem)];
                }

                foreach (var (system, payee, text) in parts)
                {
                    var says = AddWithAmounts(line.Id, $"{system}, amounts", text, new { paymentSystem = system, payee }, scenario, payee);
                    amounts.Add(says.Citations[0]);
                    if (scenario.Length == 0)
                    {
                        _priced.Add(line.Input.Code.Trim().ToUpperInvariant());
                        _prices.Add((line.Id, payee, says));
                    }
                    else if (scenario == Again)
                    {
                        _again.Add((line.Id, says));
                    }
                    else
                    {
                        _others.Add((line.Id, payee, says));
                    }
                }

                // A part of the line without an amount is said beside the part that has one, never left out.
                foreach (var (payee, why) in line.Estimates.Where(e => parts.Count > 0 && !parts.Exists(p => (p.System, p.Payee) == (e.PaymentSystem, e.Payee)))
                    .Select(e => (e.Payee, Why: e.Amounts.GetValueOrDefault("allowed")?.Reason?.Text)).Where(e => e.Why is not null).Distinct())
                {
                    var says = Add(line.Id, "why a part of it has no amount", $"no price. {why}", new { payee }, scenario, payee);
                    if (scenario.Length == 0)
                    {
                        _prices.Add((line.Id, payee, says));
                    }
                    else if (scenario == Again)
                    {
                        _again.Add((line.Id, says));
                    }
                }

                // A change that leaves a line without a price says so: the claim is not "the same" for the lines that have one.
                if (parts.Count == 0 && (scenario.Length == 0 || scenario == Again) && ClaimAmounts.WhyNone(line) is { Count: > 0 } lacking)
                {
                    var none = $"no price. {string.Join(" ", lacking.Select(r => r.Text).Concat(WhyModifiers(line.Id, lacking)))}";
                    var says = Add(line.Id, "why it has no price", none, new { reasons = lacking.Select(r => r.Reason) }, scenario);
                    if (scenario.Length == 0)
                    {
                        _unpriced[line.Id] = says;
                    }
                    else
                    {
                        _again.Add((line.Id, says));
                    }
                }

                foreach (var denial in line.Estimates.Select(Denials.Of).OfType<ReasonBody>().DistinctBy(d => d.Text))
                {
                    Add(line.Id, "why Medicare denies it", denial.Text, new { reason = denial.Reason }, scenario);
                    _denied.Add(line.Id);
                    _reasons.Add(new Reason(line.Id, scenario, amounts, denial.Text, $"R{_results.Count}"));
                }

                // Units paid as the two sides of the body come to less than their number says, and no other record says why.
                if (_sides.TryGetValue((line.Id, scenario), out var units) && parts.Count > 0)
                {
                    var says = _shares.TryGetValue((line.Id, scenario), out var share)
                        ? $"Medicare pays the {units} units as both sides of the body: {share} percent of the amount for one side, not {units} times it."
                        : $"Medicare pays the {units} units as both sides of the body: its amount for this code is for both, so it pays that amount once, not {units} times.";
                    Add(line.Id, "how its units are paid", says, new { }, scenario);
                    _reasons.Add(new Reason(line.Id, scenario, amounts, says, $"R{_results.Count}"));
                }
            }
        }

        // Why a line's price depends on a modifier, which the reason for having none does not say.
        private readonly Dictionary<string, string> _modifierReasons = new(StringComparer.Ordinal);

        public void AddModifierReason(IReadOnlyList<string> lines, string reason)
        {
            foreach (var line in lines)
            {
                _modifierReasons.TryAdd(line, reason);
            }
        }

        private IEnumerable<string> WhyModifiers(string line, IReadOnlyList<ReasonBody> lacking) =>
            lacking.Any(r => r.Reason == ReasonCodes.MissingInput && r.Text.Contains("modifier", StringComparison.OrdinalIgnoreCase))
            && _modifierReasons.TryGetValue(line, out var why) && !lacking.Any(r => r.Text.Contains(why, StringComparison.Ordinal)) ? [why] : [];

        // Every line whose amounts are known, and those Medicare denies, as entered or priced again.
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
        private readonly HashSet<string> _denied = new(StringComparer.Ordinal);

        // The number of units a line's steps pay as both sides, by line and scenario.
        private readonly Dictionary<(string Line, string Scenario), string> _sides = [];

        // What percent of one side's amount both sides are paid, where Medicare's amount for the code is for one side.
        private readonly Dictionary<(string Line, string Scenario), string> _shares = [];

        // Why a line's amounts are what they are, where the amounts alone would puzzle: the records of the amounts, what to
        // say, and the record that says it.
        private sealed record Reason(string Line, string Scenario, HashSet<string> Amounts, string Text, string Id);

        private readonly List<Reason> _reasons = [];

        /// <summary>
        /// The answer, and for each line whose amounts it gives, why Medicare denies it or pays its units as both sides, where
        /// the answer does not say: that a line comes to nothing is no answer without what denies it.
        /// </summary>
        /// <param name="aboutAmounts">Whether the question is about an amount, so a line's steps are cited for its amounts.</param>
        public IReadOnlyList<AnswerSentence> WithReasons(IReadOnlyList<AnswerSentence> answer, bool aboutAmounts)
        {
            var cited = answer.SelectMany(s => s.Citations).ToHashSet(StringComparer.Ordinal);
            return
            [
                .. answer,
                .. _reasons
                    .Where(d => cited.Any(c => d.Amounts.Contains(c) || (Citations[c].Line == d.Line && c[0] == (d.Scenario == Again ? 'W' : aboutAmounts && d.Scenario.Length == 0 ? 'S' : ' ')))
                        && !cited.Any(c => Citations[c].Title.Contains(d.Text, StringComparison.Ordinal)))
                    .DistinctBy(d => (d.Line, d.Text))
                    .Select(d => new AnswerSentence($"Line {d.Line}: {d.Text}", "fact", [d.Id])),
            ];
        }

        /// <summary>The text without the sentences that put a line under a fee schedule it is not priced from; the rest stands.</summary>
        public string WithoutWrongSchedules(string text)
        {
            var sentences = Stops().Split(text);
            return sentences.Any(Wrong) ? string.Join(' ', sentences.Where(s => !Wrong(s))) : text;

            // "Line 1 is paid under one and line 2 under another" is judged as the two statements it is.
            bool Wrong(string sentence) => sentence.Split(';').Any(s => AndLine().Split(s) is { Length: > 1 } parts && Array.TrueForAll(parts, p => Schedules.Any(x => x.Named.IsMatch(p))) ? parts.Any(WrongPart) : WrongPart(s));

            // Judged only where it puts one line, a list of lines or every line under one schedule: one that compares two can be right.
            bool WrongPart(string sentence)
            {
                if (Schedules.Where(s => s.Named.IsMatch(sentence)).ToList() is not [var under] || Qualified().IsMatch(sentence))
                {
                    return false;
                }

                var said = NamedIn(sentence);
                var named = _systems.Where(l => said.Contains(l.Key)).ToList();
                return (named.Count == 1 || (named.Count > 1 && ListOfLines().IsMatch(sentence)) ? named : named.Count == 0 && OfEveryLine().IsMatch(sentence) ? [.. _systems] : []).Exists(l => l.Value.Count > 0 && !l.Value.Overlaps(under.Systems));
            }
        }

        // The payment systems each line is priced under, as entered.
        private readonly Dictionary<string, HashSet<string>> _systems = new(StringComparer.Ordinal);

        /// <summary>Whether a sentence calls a line denied, or over its limit, that no estimate denies.</summary>
        public bool Contradicts(string text, IReadOnlyList<string> citations)
        {
            foreach (var sentence in Ends().Split(text))
            {
                if (!(Denied().IsMatch(sentence) || OverLimit().IsMatch(sentence)) || NotOutright().IsMatch(sentence))
                {
                    continue;
                }

                var named = _seen.Where(l => NumbersLine(sentence, l)).ToList();

                // "11 units is more than the limit of 10", or "a second cane within five years is denied", from the rule alone,
                // is true whatever the claim has.
                if (named.Count == 0 && !citations.Any(c => c[0] is 'R' or 'S' or 'W') && (!Denied().IsMatch(sentence) || (citations.Count > 0 && !OfTheClaim().IsMatch(sentence))))
                {
                    continue;
                }

                var lines = named.Count > 0 ? named : citations.Select(c => Citations[c].Line).OfType<string>().Where(_seen.Contains).Distinct(StringComparer.Ordinal).ToList();
                if (_seen.Count > 0 && !(lines.Count > 0 ? lines : [.. _seen]).Exists(_denied.Contains))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The answer to a question about every line, in their order: the estimate's own amounts of each, what the model adds of
        /// that line alone without an amount, and the estimate's own total. A model's amounts never stand for them: one took a
        /// line's place and the claim's total with it.
        /// </summary>
        /// <param name="total">Whether the question asks for the total, which then comes first.</param>
        /// <param name="how">How each line's amount comes about, to each payee, and what is true of them all, where the question asks for it.</param>
        public IReadOnlyList<AnswerSentence> ForEveryLine(
            IReadOnlyList<AnswerSentence> answer, IReadOnlyList<string> lines, bool total, (ILookup<string, (string? Payee, string Text)> Lines, IReadOnlyList<string> All)? how)
        {
            var each = answer.ToLookup(s => s.Citations.Select(c => Citations[c].Line).OfType<string>().Distinct().ToList() is [var one] && !s.Citations.Any(c => c[0] == 'R' && Citations[c].Line is null) ? one : null);
            var claim = _prices.Where(p => p.Line is null).Select(p => p.Says).ToList();
            // What the model says of the whole claim stands only where the estimate has no total.
            claim = claim.Count > 0 ? claim : [.. each[null].Where(s => s.Kind != "notice" && s.Citations.Any(c => c[0] == 'R' && Citations[c].Line is null))];
            List<AnswerSentence> all = [.. each[null].Where(s => s.Kind == "notice"), .. total ? claim : []];
            foreach (var line in lines)
            {
                List<(string? Payee, AnswerSentence Says)> own = _unpriced.TryGetValue(line, out var none) ? [(null, none)] : [.. _prices.Where(p => p.Line == line).Select(p => (p.Payee, p.Says))];
                var steps = how?.Lines[line].ToList() ?? [];

                // How it is priced is in the line's own sentence of the same payee, so that twelve lines are not twenty-four.
                all.AddRange(own.Select(o => steps.Where(s => s.Payee is null || s.Payee == o.Payee).Select(s => s.Text).ToList() is { Count: > 0 } says
                    ? o.Says with { Text = $"{o.Says.Text} {string.Join(" ", says)}" } : o.Says));
                if (steps.Count == 0 || own.Count == 0)
                {
                    all.AddRange(each[line].Where(s => own.Count == 0 || !Questions.Dollars().IsMatch(s.Text)));
                }
            }

            all.AddRange(total ? [] : claim);
            return how is null ? all : [.. all, .. how.Value.All.Append("Show the math, under each line, has every step.").Select(s => new AnswerSentence(s, "notice", []))];
        }

        /// <summary>Whether a sentence gives an amount of the estimate, as entered or priced again.</summary>
        public static bool GivesAmounts(IReadOnlyList<AnswerSentence> answer) =>
            answer.Any(s => Questions.Dollars().IsMatch(s.Text) && s.Citations.Any(c => c[0] is 'R' or 'S' or 'W'));

        private readonly Dictionary<string, AnswerSentence> _unpriced = new(StringComparer.Ordinal);
        private readonly List<(string Line, AnswerSentence Says)> _again = [];

        // The scenario of a claim priced again with the changes a question asks about.
        public const string Again = "priced again, ";

        // What was changed on each line, in words, such as "with 3 units"; and the lines whose place of service was open as
        // entered, so that the change answers it and there is nothing to compare with.
        private readonly Dictionary<string, string> _changes = new(StringComparer.Ordinal);
        private readonly HashSet<string> _answered = new(StringComparer.Ordinal);

        public void Change(string line, string inWords, bool answers)
        {
            _changes[line] = inWords;
            if (answers)
            {
                _answered.Add(line);
            }
        }

        private string With(string? line) => line is not null && _changes.TryGetValue(line, out var words) ? words : "with the change";

        /// <summary>What the whole claim comes to and who pays it, so that a total is never left to the model.</summary>
        public void AddClaimAmounts(IReadOnlyList<LineBodyResult> lines, string scenario)
        {
            foreach (var (payee, text) in ClaimAmounts.OfClaim(lines))
            {
                var says = AddWithAmounts(null, "the whole claim, amounts", scenario == Again ? text.Replace(", adding up ", " with the change, adding up ", StringComparison.Ordinal) : text, new { payee }, scenario);
                if (scenario.Length == 0)
                {
                    _prices.Add((null, payee, says));
                }
                else if (scenario == Again)
                {
                    _claimAgain.Add(says);
                }
            }
        }

        private readonly List<AnswerSentence> _claimAgain = [];

        /// <summary>What the whole claim comes to with the change.</summary>
        public IReadOnlyList<AnswerSentence> ClaimAgain() => _claimAgain;

        /// <summary>How each line's allowed amount differs once priced again.</summary>
        public void AddDifferences(IReadOnlyList<LineBodyResult> first, IReadOnlyList<LineBodyResult> again)
        {
            foreach (var (line, payee, answer, before, after) in ClaimAmounts.Differences(first, again).Where(d => !_answered.Contains(d.Line.Id)))
            {
                var differs = $"Medicare allows {ClaimAmounts.Dollars(before)} as entered and {ClaimAmounts.Dollars(after)} {With(line.Id)}, {ClaimAmounts.Change(before, after)}.";
                var says = AddWithAmounts(line.Id, "the difference", answer is null ? differs : $"if {answer}, {differs}", new { }, "", payee, kind: Again);
                _says[^1] = _says[^1] with { Scenario = Again };
                foreach (var reason in _reasons.Where(d => d.Line == line.Id && d.Scenario == Again))
                {
                    reason.Amounts.Add($"R{_results.Count}");
                }

                _differences.Add((line.Id, before != after, says));
            }
        }

        // How each line's allowed amount differs once priced again, as sentences for the person.
        private readonly List<(string Line, bool Changed, AnswerSentence Says)> _differences = [];

        /// <summary>
        /// The lines whose amount a change moves, or those changed when it moves none; for one that had no amount to compare
        /// with, what it comes to with the change.
        /// </summary>
        /// <param name="claim">Whether the question is about the claim, which then gets its new total as well.</param>
        /// <param name="others">Whether to say that the other lines stay the same.</param>
        /// <param name="shares">Whether the question asks who pays, so that each line's shares with the change follow what Medicare allows.</param>
        /// <param name="only">The lines changed, where the question speaks of every line and not all were.</param>
        public IReadOnlyList<AnswerSentence> Differences(bool claim, bool others, bool shares, IReadOnlyList<string> only)
        {
            var fresh = _again.Where(a => !_differences.Exists(d => d.Line == a.Line)).ToList();
            var moved = fresh.Count > 0 || _differences.Exists(d => d.Changed);
            // Of a claim where nothing moves, only the lines changed are said to stay the same, not each of twelve.
            bool Shown(string line) => _differences.Exists(d => d.Line == line && d.Changed) || (!moved && (_changes.Count == 0 || _changes.ContainsKey(line)));
            var still = _differences.Select(d => d.Line).Distinct(StringComparer.Ordinal).Count(l => !Shown(l) && !fresh.Exists(a => a.Line == l));
            string? rest = only.Count > 0 ? $"Only {ClaimAmounts.Lines(only)} {(only.Count == 1 ? "was" : "were")} changed. Ask about each of the others in turn."
                : !others || still == 0 ? null
                : still == 1 ? "The other line stays the same." : $"The other {still} lines stay the same.";
            return
            [
                .. _differences.Where(d => d.Changed || (!moved && Shown(d.Line))).GroupBy(d => d.Line).SelectMany(d => d.Select(x => x.Says).Concat(shares ? _again.Where(a => a.Line == d.Key).Select(a => a.Says) : [])),
                .. fresh.Select(a => a.Says),
                .. rest is null ? Array.Empty<AnswerSentence>() : [new AnswerSentence(rest, "notice", [])],
                .. claim ? _claimAgain : [],
            ];
        }

        // The codes the estimate has an amount for, and what it says of each line and of the whole claim, as sentences.
        private readonly HashSet<string> _priced = new(StringComparer.Ordinal);
        private readonly List<(string? Line, string? Payee, AnswerSentence Says)> _prices = [];

        // The same of the estimates beside it, with earlier rates or a supplied one.
        private readonly List<(string? Line, string? Payee, AnswerSentence Says)> _others = [];

        /// <summary>
        /// The estimate's own amounts: those of the lines named, or the whole claim's and then each line's, with why a line has
        /// none, and after them those of an estimate with earlier rates or a supplied one.
        /// </summary>
        /// <param name="payee">Whose claim alone, where the question says and the estimate has more than one.</param>
        public IReadOnlyList<AnswerSentence> Prices(IReadOnlyList<string> lines, string? payee) =>
            [.. _prices.Concat(_unpriced.Select(u => (Line: (string?)u.Key, Payee: (string?)null, Says: u.Value))).Concat(_others).Where(p => lines.Count == 0 || lines.Contains(p.Line, StringComparer.Ordinal)).Where(p => payee is null || p.Payee == payee || !_prices.Exists(o => o.Payee == payee)).OrderBy(p => p.Line is not null).Select(p => p.Says)];

        /// <summary>
        /// The lines a question about a price is about where it names none by number or code: those it calls by what the
        /// service is, or else those the model answered for, where the question has a word for the service that is not in its
        /// description. None where it is about the claim.
        /// </summary>
        public IReadOnlyList<string> LinesOf(string question, IReadOnlyList<AnswerSentence> answer)
        {
            if (NamedIn(question) is { Count: > 0 } called)
            {
                return called;
            }

            var lines = Own(question).Count == 0 ? [] : answer.SelectMany(s => s.Citations).Where(c => c[0] is 'L' or 'R' or 'S' or 'W').Select(c => Citations[c].Line).Distinct().ToList();
            return lines.Contains(null) ? [] : [.. lines.OfType<string>()];
        }

        // What Breaking B says of a record or a step, and the amounts in it.
        private sealed record Said(string Id, string? Line, string Scenario, bool Step, AnswerSentence Says, HashSet<decimal> Amounts);

        private readonly List<Said> _says = [];

        /// <summary>Whether a sentence is Breaking B's own.</summary>
        public bool IsOwn(AnswerSentence sentence) => _says.Exists(s => ReferenceEquals(s.Says, sentence));

        /// <summary>The most steps written out beside the model's sentences about how or why.</summary>
        private const int MostSteps = 3;

        /// <summary>
        /// The answer with every amount of the estimate in Breaking B's own words (AI-01): in place of a model's sentence that
        /// gives one stands the record or step that holds it, which says what the amount is and what it depends on. A model
        /// gave the right amount the wrong role, such as what Medicare allows as what it pays. A sentence keeps an amount only
        /// where the CMS or web page it cites states it.
        /// </summary>
        /// <param name="lead">What the answer opens with: its amounts are said already.</param>
        /// <param name="changed">Whether the claim was priced again, so that only what it comes to with the change answers.</param>
        /// <param name="steps">Whether the question asks how or why, so that the steps a sentence cites are written out after it.</param>
        public IReadOnlyList<AnswerSentence> WithOwnAmounts(IReadOnlyList<AnswerSentence> answer, IReadOnlyList<AnswerSentence> lead, bool changed, bool steps)
        {
            var all = lead.ToList();
            var shown = 0;
            foreach (var sentence in answer)
            {
                var parts = Stops().Split(sentence.Text);
                var words = parts.Where(p => AmountsIn(p).TrueForAll(n => Quoted(p, sentence.Citations, n))).ToList();
                var own = parts.Except(words, StringComparer.Ordinal).SelectMany(p => AmountsIn(p).Select(n => (Part: p, Amount: n))).ToList();
                var first = words.Count > 0 && ReferenceEquals(words[0], parts[0]);
                if (first)
                {
                    all.Add(sentence with { Text = string.Join(' ', words) });
                }

                foreach (var (part, amount) in own)
                {
                    if (!all.Exists(s => IsOwn(s) && _says.First(x => ReferenceEquals(x.Says, s)) is var one && one.Amounts.Contains(amount) && OfPart(one, part, sentence.Citations)) && Holding(part, sentence.Citations, amount) is { } says)
                    {
                        all.Add(says);
                    }
                }

                if (words.Count > 0 && !first)
                {
                    all.Add(sentence with { Text = string.Join(' ', words) });
                }

                foreach (var cited in steps && words.Count > 0 ? _says.Where(s => sentence.Citations.Contains(s.Id) && s.Amounts.Count > 0 && Answers(s)) : [])
                {
                    if (!all.Contains(cited.Says) && (!cited.Step || shown++ < MostSteps))
                    {
                        all.Add(cited.Says);
                    }
                }
            }

            return all[lead.Count..];

            bool Answers(Said s) => changed == (s.Scenario == Again);

            // The record a sentence cites comes first, then those of its lines, then a step.
            AnswerSentence? Holding(string part, IReadOnlyList<string> citations, decimal amount) =>
                _says.Where(s => s.Amounts.Contains(amount) && Answers(s) && OfPart(s, part, citations))
                    .OrderBy(s => (citations.Contains(s.Id) ? 0 : 2) + (s.Step ? citations.Contains(s.Id) ? 1 : 3 : 0)).FirstOrDefault()?.Says;

            bool OfPart(Said s, string part, IReadOnlyList<string> citations)
            {
                var named = NamedIn(part);
                return citations.Contains(s.Id) || (s.Line is null ? AsksClaim().IsMatch(part) || (named.Count == 0 && citations.Count == 0)
                    : named.Count > 0 ? named.Contains(s.Line) : citations.Count == 0 || citations.Any(c => Citations[c].Line == s.Line));
            }
        }

        // The amounts of money in a text, with a currency or after a word for money.
        private List<decimal> AmountsIn(string text) =>
            [.. Questions.Dollars().Matches(text).Select(m => Parse(m.Groups["n"].Value)).OfType<decimal>()
                .Concat(MoneyWords().Matches(text).Select(m => Parse(m.Groups["n"].Value)).OfType<decimal>().Where(_amounts.Contains)).Distinct()];

        // Whether a page or finding the sentence cites states the amount, and the sentence is not about what the estimate prices.
        private bool Quoted(string text, IReadOnlyList<string> citations, decimal amount) => citations.Any(c =>
            (_findingAmounts.TryGetValue(c, out var found) && found == amount)
            || (_statedAmounts.TryGetValue(c, out var stated) && stated.Contains(amount) && !OfPriced(text, pointing: c[0] != 'A')));

        private bool OfPriced(string text, bool pointing) =>
            Code().Matches(text).Any(m => _priced.Contains(m.Value))
            || NamedIn(text).Exists(l => _prices.Exists(p => p.Line == l)) || (pointing && _prices.Count > 0 && _unpriced.Count == 0 && Points().IsMatch(text));

        private AnswerSentence AddWithAmounts(string? line, string what, string text, object details, string scenario, string? payee = null, string? kind = null)
        {
            foreach (Match m in Questions.Dollars().Matches(text))
            {
                Remember(m.Groups["n"].Value, line);
            }

            return Add(line, what, text, details, scenario, payee, kind);
        }

        /// <summary>The text with a dollar sign before each of the engine's amounts that lacks one.</summary>
        public string WithDollars(string text) => Bare().Replace(text, m => Parse(m.Value) is { } n && _amounts.Contains(n) ? $"${m.Value}" : m.Value);

        private AnswerSentence Add(string? line, string what, string text, object details, string scenario = "", string? payee = null, string? kind = null)
        {
            var id = $"R{_results.Count + 1}";
            var where = $"{(line is null ? "All lines" : ClaimAmounts.Capital(ClaimAmounts.Named(line, payee)))}{(scenario.Length == 0 ? "" : $", {(scenario == Again ? With(line) : scenario.TrimEnd(' ', ','))}")}";
            Citations[id] = new CitationBody { Id = id, Kind = "result", Title = $"{where}: {text}", Line = line };
            _results.Add(new { id, line, what = (kind ?? scenario) + what, text, details });
            Rates(line, text);
            var says = new AnswerSentence(line is null ? ClaimAmounts.Capital(text) : Citations[id].Title, "fact", [id]);
            _says.Add(new Said(id, line, scenario, false, says, [.. Questions.Dollars().Matches(text).Select(m => Parse(m.Groups["n"].Value)).OfType<decimal>()]));
            return says;
        }

        // The percentages of each line's records and steps; those of the whole claim under no line.
        private void Rates(string? line, string text)
        {
            var of = _percentages.TryGetValue(line ?? WholeClaim, out var known) ? known : _percentages[line ?? WholeClaim] = [];
            of.UnionWith(Percentages().Matches(text).Select(m => Parse(m.Groups["n"].Value)).OfType<decimal>());
        }

        /// <summary>Why the claim could not be priced again with changed inputs, so an answer can say so.</summary>
        /// <param name="unpriced">Whether it was priced, and what came of it is that nothing has a price.</param>
        public void AddNotPricedAgain(string line, string why, bool unpriced, bool needsModifier)
        {
            Add(line.Length == 0 ? null : line, unpriced ? "why it has no price" : "why it could not be priced again", why, new { }, Again);
            NoPriceAgain = unpriced && line.Length > 0;
            NotPricedAgain = new AnswerSentence(
                NoPriceAgain ? $"Line {line}, {With(line)}: no price. {why}{(needsModifier && _modifierReasons.TryGetValue(line, out var reason) ? $" {reason}" : "")}" : $"That change could not be priced: {why}",
                "fact", [$"R{_results.Count}"]);
        }

        /// <summary>Whether the change was priced and the line has no price with it.</summary>
        public bool NoPriceAgain { get; private set; }

        /// <summary>That a change the question asks about could not be priced, and why.</summary>
        public AnswerSentence? NotPricedAgain { get; private set; }

        private readonly List<object> _claim = [];
        private readonly HashSet<string> _noDetail = new(StringComparer.Ordinal);

        /// <summary>
        /// The claim's lines, citable as L1, L2 and so on: each code with its loaded description, so a question can be about
        /// the service itself. The ZIP code stays here.
        /// </summary>
        public void AddClaim(IReadOnlyList<LineBody> lines, IReadOnlyDictionary<(string Code, DateOnly Date), DescriptionItem> descriptions, DateOnly today, string? asked)
        {
            foreach (var line in lines)
            {
                var id = $"L{_claim.Count + 1}";
                var code = line.Code.Trim().ToUpperInvariant();
                var date = line.DateOfService ?? today;
                var description = descriptions.GetValueOrDefault((code, date))?.Text;
                Citations[id] = new CitationBody { Id = id, Kind = "result", Title = description is null ? $"Line {line.Id}: {code}" : $"Line {line.Id}: {code}, {description}", Line = line.Id };
                // "Cane, includes canes of all materials" is called a cane.
                _names[line.Id] = [code, .. Words(description?.Split(',', ';', '(')[0] ?? "").Where(w => w.Length > 3 && !w.Any(char.IsDigit) && !EveryService.Contains(w.TrimEnd('S')))];
                _subjects[line.Id] = [.. _names[line.Id].Select(w => w == code ? w : w.TrimEnd('S')), .. code[0] is 'E' or 'K' ? Equipment : []];
                _claim.Add(new { id, line = line.Id, askedAbout = asked is null ? (bool?)null : line.Id == asked, code, description, line.Modifiers, line.Units, dateOfService = date, line.Setting });
            }

            foreach (var word in _names.Values.SelectMany(w => w).GroupBy(w => w).Where(w => w.Count() > 1).Select(w => w.Key).ToList())
            {
                foreach (var names in _names.Values)
                {
                    names.Remove(word);
                }
            }
        }

        /// <summary>The lines sent with their amounts but without their steps, because the claim is too large to send whole.</summary>
        public void NoDetail(IEnumerable<string> lines) => _noDetail.UnionWith(lines);

        public string ClaimJson() => JsonSerializer.Serialize(_noDetail.Count == 0 ? _claim : (object)new { lines = _claim, amountsOnly = _noDetail.Order(StringComparer.Ordinal) }, Json);

        private readonly List<object> _general = [];

        /// <summary>
        /// The written answers' sentences, citable as A1, A2 and so on, each as the CMS page that states it, and the yearly
        /// deductible of the claim's years from the notices Breaking B takes it from.
        /// </summary>
        public void AddGeneral(IReadOnlyList<(int Year, PolicyParameter Amount)> deductibles)
        {
            foreach (var (question, sentence) in GeneralAnswers.Sourced)
            {
                var id = $"A{_general.Count + 1}";
                Citations[id] = GeneralAnswers.Citation(sentence.Sources[0], id);
                _passageNumbers[id] = In(sentence.Text);
                _statedAmounts[id] = StatedIn(sentence.Text);
                _general.Add(new { id, about = question, text = sentence.Text });
            }

            foreach (var (year, yearly) in deductibles)
            {
                var id = $"A{_general.Count + 1}";
                var text = $"The Part B deductible is {ClaimAmounts.Dollars(yearly.Value)} for {year}: what a patient pays once a year, before Medicare pays its share of most services.";
                Citations[id] = new CitationBody { Id = id, Kind = "document", Title = yearly.Source.Title, Url = yearly.Source.Url.AbsoluteUri };
                _passageNumbers[id] = In(text);
                _statedAmounts[id] = StatedIn(text);
                _general.Add(new { id, about = "What is the yearly Part B deductible?", text });
            }
        }

        public string GeneralJson() => JsonSerializer.Serialize(_general, Json);

        private readonly List<object> _codes = [];

        /// <summary>The codes Breaking B's own search found, citable as C1, C2 and so on.</summary>
        public void AddCodes(IReadOnlyList<SearchItem> items)
        {
            foreach (var item in items)
            {
                var id = $"C{_codes.Count + 1}";
                Citations[id] = new CitationBody { Id = id, Kind = "code", Title = $"{item.Code}: {item.Description}" };
                _codes.Add(new { id, item.Code, item.Description, item.ShortDescription, item.MedicareGroup });
            }
        }

        public string CodesJson() => JsonSerializer.Serialize(_codes, Json);

        private readonly List<object> _pages = [];

        // The amounts of money in each CMS passage, written answer and web page passage: a sentence that cites it may state
        // them, as it publishes them.
        private readonly Dictionary<string, HashSet<decimal>> _statedAmounts = new(StringComparer.Ordinal);

        private static HashSet<decimal> StatedIn(string text) => [.. Questions.Dollars().Matches(text).Select(m => Parse(m.Groups["n"].Value)).OfType<decimal>()];

        /// <summary>Passages of pages fetched for the question, citable as N1, N2 and so on, linked to the page Breaking B fetched.</summary>
        internal void AddPages(IReadOnlyList<WebPassage> passages)
        {
            foreach (var passage in passages)
            {
                var id = $"N{_pages.Count + 1}";
                Citations[id] = new CitationBody { Id = id, Kind = "document", Title = passage.Title, Url = passage.Url.AbsoluteUri };
                _passageNumbers[id] = In(passage.Text);
                _statedAmounts[id] = StatedIn(passage.Text);
                _pages.Add(new { id, page = passage.Title, retrieved = passage.RetrievedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), text = passage.Text });
            }
        }

        /// <summary>
        /// Whether a page is about the service asked about: its title or text names the service by its code or by what it is
        /// called, or holds what the question calls it. Any page on coverage has the words of a question about how often.
        /// </summary>
        /// <param name="points">Whether the question only points at the service, so that one other word it shares tells nothing.</param>
        public bool IsAbout(WebPassage page, string question, IReadOnlyList<string> lines, bool points)
        {
            bool On(string word) => page.Words.Contains(word);
            var names = _subjects.Where(l => lines.Count == 0 || lines.Contains(l.Key)).SelectMany(l => l.Value).ToHashSet(StringComparer.Ordinal);
            var words = Own(question);
            return names.Any(On) || (words.Count == 0 ? names.Count == 0 : words.Count == 1 ? !points && words.Any(On) : words.Count(On) > 1);
        }

        // What each line's service is called, whether or not another line's is called the same.
        private readonly Dictionary<string, HashSet<string>> _subjects = new(StringComparer.Ordinal);

        public string PagesJson() => JsonSerializer.Serialize(_pages, Json);

        /// <summary>Whether an answer stands on a page that holds for one Medicare contractor's states only.</summary>
        public bool FromContractor(IReadOnlyList<AnswerSentence> answer) =>
            answer.SelectMany(s => s.Citations).Any(c => c[0] == 'N' && Uri.TryCreate(Citations[c].Url, UriKind.Absolute, out var page) && WebAnswers.OneContractors(page));

        /// <summary>Every code in the question and in what the model was sent: an answer may name no other.</summary>
        public HashSet<string> Codes(string question) =>
            [.. new[] { question.ToUpperInvariant(), ClaimJson(), StepsJson(), ResultsJson(), RulesJson(), PassagesJson(), FindingsJson(), CodesJson(), PagesJson() }
                .SelectMany(text => Code().Matches(text)).Select(m => m.Value)];

        private static IEnumerable<string> Ranges(IReadOnlyList<DateRangeBody> ranges) =>
            ranges.Select(r => $"{r.From:yyyy-MM-dd} to {r.To:yyyy-MM-dd}");

        public void AddSteps(ExplanationResponse explained, IReadOnlySet<string> only, string prefix, string scenario = "")
        {
            var n = _counts.GetValueOrDefault(prefix);
            foreach (var line in explained.Lines.Where(l => only.Contains(l.Line)))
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
                        var which = ClaimAmounts.If(line.Estimates.Select(e => e.Setting).Distinct().Count() > 1 ? estimate.Setting : null, line.Estimates.Select(e => e.QpStatus).Distinct().Count() > 1 ? estimate.QpStatus : null);
                        var says = $"Line {line.Line}{(prefix == "W" ? $", {With(line.Line)}" : scenario.Length == 0 ? "" : ", using the supplied rate")}{(which is null ? "" : $", if {which}")}"
                            + step.Case switch { "met" => ", once the yearly deductible is met", "notMet" => ", with none of the yearly deductible paid yet", _ => "" } + $": {LineAnswers.InWords(step)}.";
                        _says.Add(new Said(id, line.Line, prefix == "W" ? Again : scenario, true, new AnswerSentence(says, "fact", [id]),
                            step.Result.Format == "dollars" ? [.. step.Inputs.Append(step.Result).Where(v => v.Format == "dollars").Select(v => Parse(v.Value)).OfType<decimal>()] : []));
                        Rates(line.Line, string.Join(' ', step.Inputs.Append(step.Result).Where(v => v.Format == "percent" || (v.Format == "number" && Parse(v.Value) is > 0 and < 1)).Select(v => $"{(Parse(v.Value) * 100)?.ToString(CultureInfo.InvariantCulture)}%")));
                        if (step.Rule.EndsWith(".bilateral", StringComparison.Ordinal))
                        {
                            var of = (line.Line, prefix == "W" ? Again : scenario);
                            if (step.Inputs.FirstOrDefault(v => v.Name == "Units") is { Value: { } units })
                            {
                                _sides[of] = units;
                            }

                            if (step.Inputs.FirstOrDefault(v => v.Format == "percent") is { Value: { } share })
                            {
                                _shares[of] = (decimal.Parse(share, NumberStyles.Number, CultureInfo.InvariantCulture) * 100).ToString("0.##", CultureInfo.InvariantCulture);
                            }
                        }

                        foreach (var value in step.Inputs.Append(step.Result).Where(v => v.Format == "dollars"))
                        {
                            Remember(value.Value, line.Line);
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
                _statedAmounts[id] = StatedIn(passage.Text);
                _passageWords[id] = Words($"{passage.Section} {passage.Heading} {passage.Text}");
                _passages.Add(new { id, document = passage.Title, section = passage.Section, heading = passage.Heading, text = passage.Text });
            }
        }

        private readonly Dictionary<string, HashSet<string>> _passageWords = new(StringComparer.Ordinal);

        /// <summary>Whether a CMS passage names the service, by a code or by a word of its own; true where nothing tells services apart.</summary>
        public bool IsAbout(string id, IReadOnlySet<string> service) =>
            service.Count == 0 || (_passageWords.TryGetValue(id, out var words) && words.Any(w => service.Contains(w) || service.Contains(w.TrimEnd('S'))));

        /// <summary>
        /// Whether what the sentences cite of the rule is only how the service is billed: the Claims Processing Manual, apart
        /// from its chapter on preventive services, the general statements and what the files say of the code.
        /// </summary>
        public bool SaysOnlyBilling(IReadOnlyList<AnswerSentence> sentences) =>
            !sentences.SelectMany(s => s.Citations).Any(c => c[0] is 'G' or 'N' || (c[0] == 'P' && !(Citations[c].Url is { } url && ClaimsManual().IsMatch(url))));

        public string StepsJson() => JsonSerializer.Serialize(_steps, Json);

        public string FilesJson() => JsonSerializer.Serialize(_files, Json);

        public string PassagesJson() => JsonSerializer.Serialize(_passages, Json);

        /// <summary>
        /// Whether every amount of money in the text is one the engine produced, or the amount of a web finding the sentence
        /// itself cites, so a finding's amount is never told as part of a calculation (ai.md: invented prices). An amount
        /// without its currency counts too: a number after a word for money, or any with a fraction, must be one of the
        /// calculation's own, or stand in a passage the sentence cites. A page fetched from the web for the question may be
        /// quoted for its amounts, as a finding may, but not about a service the estimate has a price for. An amount of the
        /// estimate must be one of the line or the claim the sentence is about.
        /// </summary>
        public bool AmountsKnown(string text, IReadOnlyList<string> citations)
        {
            var calculated = In(StepsJson() + ResultsJson() + RulesJson());
            var quoted = citations.SelectMany(c => _passageNumbers.GetValueOrDefault(c) ?? []).ToHashSet();
            return Dollars().Matches(text).All(m => Parse(m.Groups["n"].Value) is { } n && Amount(n))
                && MoneyWords().Matches(text).All(m => Parse(m.Groups["n"].Value) is { } n && (Amount(n) || calculated.Contains(n)))
                && Fractions().Matches(text).All(m => Parse(m.Groups["n"].Value) is { } n
                    && (Amount(n) || calculated.Contains(n) || quoted.Contains(n) || (m.Groups["p"].Success && calculated.Contains(n / 100))))
                && Percentages().Matches(text).All(m => Parse(m.Groups["n"].Value) is { } n && Percentage(n));

            bool Amount(decimal n) => (_amounts.Contains(n) && OfItsLines(text, citations, n)) || Quoted(text, citations, n);

            // One that a record or step of its lines gives, or that the page it cites does; or what the other share leaves
            // Medicare, such as 80% where the coinsurance is 20%; or all of it, where a line has an amount of nothing.
            bool Percentage(decimal n)
            {
                var named = NamedIn(text);
                var lines = (named.Count > 0 ? named : citations.Select(c => Citations[c].Line).OfType<string>()).Append(WholeClaim).ToList();
                var known = (lines.Count > 1 ? _percentages.Where(l => lines.Contains(l.Key)) : _percentages).SelectMany(l => l.Value).ToHashSet();
                return known.Contains(n) || quoted.Contains(n) || (n == 100 && _amountsOf.Any(l => (lines.Count == 1 || lines.Contains(l.Key)) && !_denied.Contains(l.Key) && l.Value.Contains(0)))
                    || (MedicareShare().Matches(text).Any(m => Parse(m.Groups["n"].Value) == n) && (known.Contains(100 - n) || quoted.Contains(100 - n)));
            }
        }

        private static HashSet<decimal> In(string text) => [.. Numbers().Matches(text).Select(m => Parse(m.Value)).OfType<decimal>()];

        private void Remember(string value, string? line)
        {
            if (Parse(value) is { } amount)
            {
                _amounts.Add(amount);
                (_amountsOf.TryGetValue(line ?? WholeClaim, out var of) ? of : _amountsOf[line ?? WholeClaim] = []).Add(amount);
            }
        }

        // The words that name each line's service, without those another line's has too.
        private readonly Dictionary<string, HashSet<string>> _names = new(StringComparer.Ordinal);

        private static readonly string[] Ordinals = ["first", "second", "third", "fourth", "fifth", "sixth"];

        /// <summary>The lines a sentence names: by number, by place ("the second line"), by code or by what the service is called.</summary>
        public List<string> NamedIn(string sentence)
        {
            var words = Words(sentence);
            return [.. _names.Where(l => NumbersLine(sentence, l.Key) || words.Overlaps(l.Value)
                || (int.TryParse(l.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= Ordinals.Length && sentence.Contains($"{Ordinals[n - 1]} line", StringComparison.OrdinalIgnoreCase))).Select(l => l.Key)];
        }

        /// <summary>
        /// Whether an amount of the estimate is one of what the sentence is about: the lines it names, or else those it cites;
        /// the claim's own only where it speaks of the claim or cites it and names no line.
        /// </summary>
        private bool OfItsLines(string text, IReadOnlyList<string> citations, decimal amount)
        {
            var records = citations.Where(c => c[0] is 'R' or 'S' or 'W' or 'L').Select(c => Citations[c].Line).Distinct().ToList();
            var named = NamedIn(text);
            if (named.Count == 0 && (records.Count == 0 || records.Contains(null)))
            {
                return true;
            }

            var lines = named.Count > 0 ? named : records.OfType<string>().ToList();
            return lines.Exists(l => Has(l)) || (AsksClaim().IsMatch(text) && Has(WholeClaim));

            bool Has(string line) => _amountsOf.TryGetValue(line, out var of) && of.Contains(amount);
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
    internal sealed record Reply(IReadOnlyList<Reply.Sentence>? Answer, bool NoSource, Reply.Change? PriceAgain, bool? AboutMedicare = null, bool? AsksForPrice = null, bool? AsksForRule = null, IReadOnlyList<string>? RuleStatedIn = null, bool? AsksForChange = null)
    {
        internal sealed record Sentence(string? Text, string? Kind, IReadOnlyList<string>? Citations);

        internal sealed record Change(IReadOnlyList<string> Lines, string? Units, IReadOnlyList<string>? Modifiers, string? Setting, int? RentalMonth, string? DateOfService = null);
    }
}
