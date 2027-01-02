using System.ComponentModel;
using System.Text.Json;
using BreakingB.Api.Hosting;
using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Identity;
using BreakingB.Ingestion.Releases;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace BreakingB.Api.Endpoints;

/// <summary>The REST API, version 1 (API-01). Each endpoint calls the same services as MCP.</summary>
public static class ApiEndpoints
{
    /// <summary>How long a load request's idempotency key is kept.</summary>
    public static readonly TimeSpan LoadKeyKept = TimeSpan.FromDays(1);

    public static void MapApi(this WebApplication app)
    {
        var v1 = app.MapGroup("/api/v1")
            .RequireAuthorization(Policies.Read)
            .AddEndpointFilter(Guard)
            .AddEndpointFilter(LevelOneAsync)
            .AddEndpointFilter(FindingsAsync)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        v1.MapPost("/codes/search", CodesAsync)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Search codes loaded for a date").WithDescription("By code, part of one, or words from the description. The search text is in the body, never the URL.");
        v1.MapPost("/modifiers/search", async (SearchBody body, SearchService search, InstanceGates gates, TimeProvider clock, HttpContext context) =>
            {
                var levelOne = await gates.ServesLevelOneAsync(Caller.From(context.User), context.RequestAborted);
                return await SearchAsync(body, clock, (q, date) => search.ModifiersAsync(q, date, levelOne));
            })
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Search modifiers loaded for a date")
            .WithDescription("CMS's Level II modifiers and, where this caller is served CPT content, the CPT modifiers Breaking B prices with.");
        v1.MapPost("/price", PriceAsync).ProducesProblem(StatusCodes.Status400BadRequest).Produces<UnpricedBody>(StatusCodes.Status422UnprocessableEntity, "application/problem+json").WithSummary("Price one line or an encounter").WithDescription(
            "Prices up to 50 lines of one patient. A single line that cannot be priced at all returns 422 with the reason and next steps; in a longer request, each line carries them.");
        v1.MapPost("/required-inputs", InputsAsync).ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("The inputs lines need, with reasons");
        v1.MapPost("/policy-evaluation", ChecksAsync).ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Run the checks without amounts or totals");
        v1.MapPost("/explanations", ExplainAsync).ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("The step-by-step math for a request")
            .WithDescription("Send the same body as to /price, with the bundleId it returned, to get the same trace. Nothing is stored between the two.");

        v1.MapPost("/codes/explain", ExplainCodeAsync)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Explain a code's description in plain language (people only)")
            .WithDescription("Labeled AI explanation, beside the description it explains and that description's source. 404 when no description is loaded for the date; 503 with reason when AI is unavailable.");
        v1.MapPost("/questions", AskAsync)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Ask about a price (people only)")
            .WithDescription(
                "Answers cite trace steps, loaded files and CMS documents; a sentence no source supports is labeled interpretation. A code the question asks for comes from code search, in codes. " +
                "When none of these answer a question about Medicare and web lookup is on, the question, with the service it is about named, is searched on the web (searchedFor), and pages of CMS and Medicare contractors are read (paid). " +
                "A questionId gets a written answer with CMS links, without AI. Refused for API clients, and for a request with upload-marked inputs: send a questionId instead. 503 with reason when AI is unavailable.");
        v1.MapPost("/lookups", LookupAsync)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Web lookup: preview, then an approved lookup of missing codes, descriptions and rates (paid)")
            .WithDescription(
                "Without approved: true, returns the preview: per line and field, whether it is eligible and exactly what would be sent. " +
                "With it, runs one batch and returns per-field outcomes and externalFindings. Upload-marked lines are refused. " +
                "API clients only where an Admin enabled paid lookups for them. 503 with reason when AI or web lookup is off.");
        v1.MapGet("/lookup-approvals/{id:guid}", LookupApprovalAsync)
            .WithMetadata(new ChannelMetadata(Channel.WebApp))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Show a lookup an agent asked for (web app only)");
        v1.MapPost("/lookup-approvals/{id:guid}", ConfirmLookupAsync)
            .WithMetadata(new ChannelMetadata(Channel.WebApp))
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Confirm and run a lookup an agent asked for (web app only, paid)");
        v1.MapGet("/glossary", ([FromQuery] string? term) => TypedResults.Ok(CatalogService.Glossary(term))).WithSummary("Terms and their sources");
        v1.MapGet("/datasets", DatasetsAsync).WithSummary("The releases being priced with, and their pricing dates");
        v1.MapGet("/data-version", (Snapshots snapshots) => TypedResults.Ok(new DataVersionResponse(
                snapshots.Current?.Bundle?.ToString(System.Globalization.CultureInfo.InvariantCulture), snapshots.Current?.Loading.Count > 0)))
            .WithSummary("Which data is being priced with, for a page or program that stays open to notice newer data (WS-10)");
        v1.MapGet("/catalog", ([FromQuery] string? dataset, [FromQuery] int? year, CatalogService catalog) => ListAsync(catalog, dataset, year))
            .WithSummary("Every release the publisher lists, and its status");
        v1.MapPost("/catalog/loads", LoadAsync).RequireAuthorization(Policies.Load).AddEndpointFilter(Limit(LimitKind.Creations))
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Ask to load releases").WithDescription("Accepts an Idempotency-Key header. An identical retry returns the same load; the key reused with other releases gets 422.");
        v1.MapGet("/catalog/loads/{id:guid}", LoadStatusAsync).WithSummary("Follow a load");
        v1.MapPost("/counties/search", SearchCounties).ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Find a county and the CBSA it lies in (WS-01)")
            .WithDescription("Up to 20, from CMS's county to CBSA crosswalk published with the ASC wage index for the date's year; in Connecticut, its planning regions. Enter the cbsa it returns as location.cbsa. The search text is in the body, never the URL.");
        v1.MapPost("/hospitals/search", SearchHospitals).ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Find a hospital the OPPS pays, by name, CCN or NPI (PS-06)")
            .WithDescription("Up to 20, from CMS's OPPS impact file for the date's year, and the hospitals it leaves out that CMS's outpatient Provider Specific File lists; one that its Hospital Enrollments does not name is found by its CCN or NPI only. Enter the ccn it returns as location.ccn. The search text is in the body, never the URL.");
        v1.MapPost("/locations/resolve", ResolveLocationAsync).ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Where a ZIP code is on a date, or why it is not found (GEO-04)");
        v1.MapGet("/sources/{id:guid}", SourceAsync).WithSummary("Where a file came from, with its checksum, field positions and whether its archived copy is served");
        v1.MapGet("/sources/{id:guid}/file", SourceFileAsync)
            .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The archived copy, streamed behind sign-in, where the file's terms permit (EXP-03)");
        v1.MapGet("/rule-coverage", ([FromQuery] string? paymentSystem) => TypedResults.Ok(CatalogService.Rules(paymentSystem)))
            .WithSummary("The rules this version applies, and how far");
        v1.MapGet("/account", AccountAsync)
            .WithSummary("Who is signed in, whether this instance still has an Admin, and whether setup is finished");
        v1.MapGet("/cpt-status", CptStatusAsync)
            .WithSummary("Whether licensed CPT content is enabled, and for which channels");
        v1.MapGet("/mcp-connection", McpConnectionAsync)
            .WithSummary("Where an AI assistant connects to the MCP server, and how a person signs in to it (MCP-06)");

        app.MapGet("/api/about", (BuildInfo build) => TypedResults.Ok(new AboutResponse(
                build.Version, build.Commit, build.Dirty, build.LocalBuild, build.Source, PricingEngine.Version, "AGPL-3.0-only")))
            .RequireAuthorization()
            .AddEndpointFilter(Guard)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("This build: version, commit and source link (LIC-07)");

        app.MapGet("/api/about/license", () => TypedResults.Text(LegalNotices.License, "text/plain; charset=utf-8"))
            .RequireAuthorization()
            .AddEndpointFilter(Guard)
            .Produces<string>(StatusCodes.Status200OK, "text/plain")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("The license text, AGPL-3.0-only (LIC-07)");

        app.MapGet("/api/about/notice", () => TypedResults.Text(LegalNotices.Notice, "text/plain; charset=utf-8"))
            .RequireAuthorization()
            .AddEndpointFilter(Guard)
            .Produces<string>(StatusCodes.Status200OK, "text/plain")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("The NOTICE file: copyright, license and warranty (LIC-07)");
    }

    // The web app shows the no-Admin banner (IAM-06), an Admin's banner for held releases and notices (ING-07, ING-14),
    // and, until setup is finished, the wizard or a wait page (ADM-10).
    private static async Task<Ok<AccountResponse>> AccountAsync(
        HttpContext context, RoleDirectory directory, InstanceGates gates, NpgsqlDataSource database, BreakingB.Ai.Foundry foundry)
    {
        var caller = Caller.From(context.User);
        var roles = await directory.ListAsync(context.RequestAborted);
        var state = await gates.CurrentAsync(context.RequestAborted);
        var (held, notices, licenses) = (0, 0, 0);
        await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
        if (caller.IsAdmin)
        {
            (held, notices, licenses) = await BreakingB.Admin.StatusQueries.AttentionAsync(connection);
        }

        // What the web app offers (AI-01, AI-04, AI-14); a request can still find AI unavailable and says why.
        var ai = await BreakingB.Admin.Settings.ReadAsync<BreakingB.Admin.AiSettings>(connection, BreakingB.Admin.AiSettings.Key);
        return TypedResults.Ok(new AccountResponse(
            caller.Id, [.. caller.Roles.Order(StringComparer.Ordinal)], roles.HasAdmin == false, state?.SetupComplete == true, held, notices,
            new AiOffer(ai.Enabled && foundry.Connected, ai.LookupOn && foundry.Connected), licenses));
    }

    private static async Task<Ok<CptStatusResponse>> CptStatusAsync(HttpContext context, InstanceGates gates)
    {
        var state = await gates.CurrentAsync(context.RequestAborted);
        var serving = state?.CptServing ?? new BreakingB.Admin.CptChannels();
        return TypedResults.Ok(new CptStatusResponse(state?.CptMode ?? BreakingB.Admin.CptSettings.None, serving.Names()));
    }

    // The AI assistants page gives each person the command for this instance (MCP-06).
    private static async Task<Ok<McpConnectionResponse>> McpConnectionAsync(HttpContext context, IConfiguration configuration, InstanceGates gates)
    {
        var signIn = configuration["Authentication:Mode"] == EntraSignIn.Name;
        var clientId = configuration["Mcp:ClientId"];
        var state = await gates.CurrentAsync(context.RequestAborted);
        return TypedResults.Ok(new McpConnectionResponse(
            McpHosting.Metadata(context, configuration).Resource,
            signIn,
            signIn && !string.IsNullOrWhiteSpace(clientId) ? clientId : null,
            state?.CptServing.Mcp == true));
    }

    /// <summary>The caller's load rights, as the cached settings give them.</summary>
    public static LoadRights Rights(HttpContext context) =>
        context.RequestServices.GetRequiredService<LoadPermissions>().For(Caller.From(context.User));

    private static async Task<Results<Ok<PriceResponse>, ProblemHttpResult>> PriceAsync(
        PriceRequestBody body, PricingService pricing, BreakingB.Ai.WebLookup lookup, InstanceGates gates, TimeProvider clock, HttpContext context,
        [Description("True for rates shown while a person types (WS-08): priced the same, with no web lookup offered. A line that cannot be priced is answered with 200 and its reason, not 422.")] bool preview = false)
    {
        var caller = Caller.From(context.User);
        var outcome = await pricing.PriceAsync(body, Rights(context), DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), gates.ChannelOf(caller));
        if (!preview && outcome.Errors.Count == 0 && await lookup.OffersAsync(caller.IsApplication, caller.Id, context.RequestAborted))
        {
            outcome = BreakingB.Ai.WebLookup.Offer(outcome, body);
        }

        return outcome switch
        {
            { Result: { } result } => TypedResults.Ok(result),
            { Preview: { } unpriced } when preview => TypedResults.Ok(unpriced),
            { Unpriced: { } unpriced } => (ProblemHttpResult)Problems.Unpriced(unpriced),
            _ => (ProblemHttpResult)Problems.Invalid(outcome.Errors),
        };
    }

    // Code search also says when the date's code set can be loaded, by the one load rule (ING-23, SRCH-02), and which
    // uploaded CPT codes Medicare does not price (CPT-03).
    private static async Task<Results<Ok<SearchResponse>, ProblemHttpResult>> CodesAsync(
        SearchBody body, BreakingB.Ai.SemanticSearch search, PricingService pricing, Snapshots snapshots, InstanceGates gates, TimeProvider clock, HttpContext context)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (body.Step is not (null or SearchSteps.First or SearchSteps.All))
        {
            return (ProblemHttpResult)Problems.Invalid([new FieldError("step", "Enter first or all, or leave it out.")]);
        }

        var levelOne = await gates.ServesLevelOneAsync(Caller.From(context.User), context.RequestAborted);
        var found = await SearchAsync(body, clock, async (q, date) => pricing.MarkNotPriced(
            body.Step is { } step && body.ByCode != true
                ? await search.StepAsync(q, date, levelOne, step == SearchSteps.All, context.RequestAborted)
                : await search.CodesAsync(q, date, levelOne, context.RequestAborted, body.ByCode == true),
            date));
        if (found.Result is not Ok<SearchResponse> { Value: { } response } || snapshots.Catalog is not { } catalog)
        {
            return found;
        }

        // While the code set itself is loading, there is nothing to ask for.
        return !response.StillLoading && LoadEligibility.CodeSetToLoad(catalog, body.Date ?? today, today, Rights(context)) is { } load ? TypedResults.Ok(response with { Load = load }) : found;
    }

    private static async Task<Results<Ok<SearchResponse>, ProblemHttpResult>> SearchAsync(
        SearchBody body, TimeProvider clock, Func<string, DateOnly, Task<SearchResponse>> search) =>
        body.Q.Trim().Length is 0 or > SearchService.LongestQuery
            ? (ProblemHttpResult)Problems.Invalid([new FieldError("q", $"Enter 1 to {SearchService.LongestQuery} characters.")])
            : TypedResults.Ok(await search(body.Q, body.Date ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)));

    private static async Task<Results<Ok<RequiredInputsResponse>, ProblemHttpResult>> InputsAsync(PriceRequestBody body, PricingService pricing)
    {
        var (result, errors) = await pricing.InputsAsync(body);
        return result is null ? (ProblemHttpResult)Problems.Invalid(errors) : TypedResults.Ok(result);
    }

    private static async Task<Results<Ok<PolicyEvaluationResponse>, ProblemHttpResult>> ChecksAsync(PriceRequestBody body, PricingService pricing)
    {
        var (result, errors) = await pricing.ChecksAsync(body);
        return result is null ? (ProblemHttpResult)Problems.Invalid(errors) : TypedResults.Ok(result);
    }

    private static async Task<Results<Ok<ExplanationResponse>, ProblemHttpResult>> ExplainAsync(PriceRequestBody body, PricingService pricing)
    {
        var (result, errors) = await pricing.ExplainAsync(body);
        return result is null ? (ProblemHttpResult)Problems.Invalid(errors) : TypedResults.Ok(result);
    }

    // Explain in plain language (AI-14): people only, and a Level I code only where this caller is served it (CPT-10).
    private static async Task<Results<Ok<BreakingB.Ai.ExplainCodeResponse>, ProblemHttpResult, ForbidHttpResult>> ExplainCodeAsync(
        BreakingB.Ai.ExplainCodeBody body, BreakingB.Ai.CodeExplanations explanations, InstanceGates gates, TimeProvider clock, HttpContext context)
    {
        var caller = Caller.From(context.User);
        if (caller.IsApplication)
        {
            return TypedResults.Forbid();
        }

        var code = body.Code.Trim().ToUpperInvariant();
        if (!CodeShape.IsLevelTwo(code) && !CodeShape.IsLevelOne(code))
        {
            return (ProblemHttpResult)Problems.Invalid([new FieldError("code", "Enter a HCPCS code: five characters.")]);
        }

        if (CodeShape.IsLevelOne(code) && !await gates.ServesLevelOneAsync(caller, context.RequestAborted))
        {
            return (ProblemHttpResult)Problems.Invalid([new FieldError("code", "CPT content is not enabled for this channel.")]);
        }

        var outcome = await explanations.ExplainAsync(code, body.Date ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), context.RequestAborted);
        return outcome switch
        {
            { Explanation: { } explanation } => TypedResults.Ok(explanation),
            { NoDescription: true } => (ProblemHttpResult)Problems.NoDescription(),
            { Problem: { } problem } => (ProblemHttpResult)Problems.AiUnavailable(context, problem.Reason, problem.Message,
                problem == BreakingB.Ai.Unavailable.Busy || problem == BreakingB.Ai.Unavailable.Failed),
            _ => throw new InvalidOperationException("An explanation outcome is one of the three."),
        };
    }

    // Ask about this price (AI-01): people only, and Level I lines only where this caller is served them (CPT-10).
    private static async Task<Results<Ok<BreakingB.Ai.AnswerResponse>, ProblemHttpResult, ForbidHttpResult>> AskAsync(
        BreakingB.Ai.QuestionBody body, BreakingB.Ai.Questions questions, InstanceGates gates, HttpContext context)
    {
        var caller = Caller.From(context.User);
        if (caller.IsApplication)
        {
            return TypedResults.Forbid();
        }

        var serves = await gates.ServesLevelOneAsync(caller, context.RequestAborted);
        if (body.Request is { } request && LevelOneGate.Refusals(request.Lines) is { Count: > 0 } refused && !serves)
        {
            return (ProblemHttpResult)Problems.Invalid(refused);
        }

        var outcome = await questions.AskAsync(body, Rights(context), caller.Id, serves, context.RequestAborted);
        return outcome switch
        {
            { Answer: { } answer } => TypedResults.Ok(answer),
            { Problem: { } problem } when problem == BreakingB.Ai.Unavailable.Upload =>
                (ProblemHttpResult)Problems.Invalid([new FieldError("request", problem.Message + " Send a questionId instead.")]),
            { Problem: { } problem } => (ProblemHttpResult)Problems.AiUnavailable(context, problem.Reason, problem.Message,
                problem == BreakingB.Ai.Unavailable.Busy || problem == BreakingB.Ai.Unavailable.Failed),
            _ => (ProblemHttpResult)Problems.Invalid(outcome.Errors),
        };
    }

    // Web lookup (AI-04): a person, or an API client an Admin enabled for paid lookups (IAM-02); never upload data.
    private static async Task<Results<Ok<BreakingB.Ai.LookupResponse>, ProblemHttpResult, ForbidHttpResult>> LookupAsync(
        BreakingB.Ai.LookupBody body, BreakingB.Ai.WebLookup lookup, InstanceGates gates, NpgsqlDataSource database, HttpContext context)
    {
        var caller = Caller.From(context.User);
        if (caller.IsApplication)
        {
            await using var connection = await database.OpenConnectionAsync(context.RequestAborted);
            if (!(await BreakingB.Admin.Settings.ReadAsync<BreakingB.Admin.AiSettings>(connection, BreakingB.Admin.AiSettings.Key)).LookupApplications.Contains(caller.Id, StringComparer.OrdinalIgnoreCase))
            {
                return TypedResults.Forbid();
            }
        }

        if (await lookup.AvailableAsync(context.RequestAborted) is { } off)
        {
            return (ProblemHttpResult)Problems.AiUnavailable(context, off.Reason, off.Message, false);
        }

        // Level I lines and findings only where this caller is served them (CPT-10).
        var levelOne = await gates.ServesLevelOneAsync(caller, context.RequestAborted);
        if (!levelOne && body.Request is { } request && LevelOneGate.Refusals(request.Lines) is { Count: > 0 } refused)
        {
            return (ProblemHttpResult)Problems.Invalid([.. refused.Select(e => e with { Field = "request." + e.Field })]);
        }

        var plan = await lookup.PlanAsync(body, Rights(context), context.RequestAborted);
        if (plan.Errors.Count > 0)
        {
            return (ProblemHttpResult)Problems.Invalid(plan.Errors);
        }

        if (!body.Approved)
        {
            return TypedResults.Ok(await lookup.PreviewAsync(plan, context.RequestAborted));
        }

        var outcome = await lookup.RunAsync(plan, caller.Id, levelOne, context.RequestAborted);
        return TypedResults.Ok(levelOne ? outcome : BreakingB.Ai.WebLookup.WithoutLevelOne(outcome));
    }

    // An agent's lookup, as its person sees it in the web app: Level I findings only where the web app serves them (CPT-10).
    private static async Task<Results<Ok<BreakingB.Ai.LookupApprovalBody>, NotFound>> LookupApprovalAsync(
        Guid id, BreakingB.Ai.WebLookup lookup, InstanceGates gates, HttpContext context)
    {
        var caller = Caller.From(context.User);
        if (await lookup.ApprovalAsync(id, caller.Id, context.RequestAborted) is not { } approval)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(approval.Outcome is { } outcome && !await gates.ServesLevelOneAsync(caller, context.RequestAborted)
            ? approval with { Outcome = BreakingB.Ai.WebLookup.WithoutLevelOne(outcome) }
            : approval);
    }

    private static async Task<Results<Ok<BreakingB.Ai.LookupResponse>, NotFound, ProblemHttpResult>> ConfirmLookupAsync(
        Guid id, BreakingB.Ai.WebLookup lookup, InstanceGates gates, HttpContext context)
    {
        var caller = Caller.From(context.User);
        var owner = caller.Id;
        if (await lookup.ApprovalAsync(id, owner, context.RequestAborted) is null)
        {
            return TypedResults.NotFound();
        }

        if (await lookup.AvailableAsync(context.RequestAborted) is { } off)
        {
            return (ProblemHttpResult)Problems.AiUnavailable(context, off.Reason, off.Message, false);
        }

        var levelOne = await gates.ServesLevelOneAsync(caller, context.RequestAborted);
        var (outcome, problem) = await lookup.ConfirmAsync(id, owner, levelOne, context.RequestAborted);
        return outcome is not null ? TypedResults.Ok(levelOne ? outcome : BreakingB.Ai.WebLookup.WithoutLevelOne(outcome))
            : TypedResults.Problem(title: "Not waiting for confirmation", detail: problem, statusCode: StatusCodes.Status409Conflict, type: "/problems/lookup-not-pending");
    }

    private static async Task<Ok<DatasetsResponse>> DatasetsAsync(CatalogService catalog, Snapshots snapshots) =>
        TypedResults.Ok(snapshots.Empty ? new DatasetsResponse(null, []) : await catalog.DatasetsAsync(snapshots.Require()));

    private static async Task<Ok<CatalogResponse>> ListAsync(CatalogService catalog, string? dataset, int? year) =>
        TypedResults.Ok(await catalog.ListAsync(dataset, year));

    private static async Task<Results<Accepted<LoadStatusBody>, Ok<LoadStatusBody>, ProblemHttpResult>> LoadAsync(
        LoadRequestBody body, CatalogService catalog, IdempotencyKeys keys, TimeProvider clock, HttpContext context,
        [FromHeader(Name = "Idempotency-Key")][System.ComponentModel.Description("1 to 255 characters. Send the same key only to retry the same request.")] string? key)
    {
        if (CatalogService.CheckLoad(body.ReleaseIds, body.Year) is { } malformed)
        {
            return (ProblemHttpResult)Problems.Invalid([new FieldError(malformed.Field, malformed.Message)]);
        }

        var caller = Caller.From(context.User);
        if (key is { Length: > 255 } or { Length: 0 })
        {
            return (ProblemHttpResult)Problems.Invalid([new FieldError("Idempotency-Key", "Use a key of 1 to 255 characters.")]);
        }

        var attempt = Guid.Empty;
        if (key is not null)
        {
            var fingerprint = IdempotencyKeys.Fingerprint("POST", "/api/v1/catalog/loads", body.Year is { } year ? JsonSerializer.SerializeToUtf8Bytes(new { year }) : JsonSerializer.SerializeToUtf8Bytes(body.ReleaseIds.Order().ToList()));
            var claim = await keys.ClaimAsync(caller.Id, key, fingerprint, LoadKeyKept, context.RequestAborted);
            switch (claim.State)
            {
                case KeyState.InProgress:
                    return (ProblemHttpResult)Problems.WithRetry(context, claim.RetryAfter!.Value, StatusCodes.Status409Conflict, "/problems/request-in-progress", "Request in progress", "The first request with this key has not finished.");
                case KeyState.Mismatch:
                    return (ProblemHttpResult)TypedResults.Problem(title: "Key reused", detail: "This idempotency key was used for a different request.", statusCode: StatusCodes.Status422UnprocessableEntity, type: "/problems/key-reused");
                case KeyState.Done:
                    var id = Guid.Parse(claim.Location!.Split('/')[^1]);
                    context.Response.Headers.Location = claim.Location;
                    return TypedResults.Ok(await catalog.LoadStatusAsync(id, caller.Id, caller.IsAdmin));
            }

            attempt = claim.Attempt;
        }

        // A year is read from the catalog only after the key is claimed: a retry of a year already loaded or
        // loading replays the first answer.
        LoadStatusBody status;
        try
        {
            var (releases, problem) = await catalog.ReleasesOfAsync(body.ReleaseIds, body.Year);
            if (problem is { } invalid)
            {
                if (key is not null)
                {
                    await keys.ReleaseAsync(caller.Id, key, attempt);
                }

                return (ProblemHttpResult)Problems.Invalid([new FieldError(invalid.Field, invalid.Message)]);
            }

            status = await catalog.RequestLoadAsync(releases!, caller.Id, Rights(context), DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        }
        catch
        {
            if (key is not null)
            {
                await keys.ReleaseAsync(caller.Id, key, attempt);
            }

            throw;
        }

        var location = $"/api/v1/catalog/loads/{status.Id}";

        // A retry after a lost record joins the loads this request asked for, so no work is done twice (ING-23). One
        // that took the key after this request's reservation lapsed keeps it: its load request is the one the key returns.
        if (key is not null && !await keys.CompleteAsync(caller.Id, key, attempt, location, CancellationToken.None))
        {
            return (ProblemHttpResult)Problems.WithRetry(
                context, TimeSpan.FromSeconds(1), StatusCodes.Status409Conflict, "/problems/request-in-progress", "Request in progress",
                "Another request with this key took over while this one ran. Send it again to get that request's load.");
        }

        context.Response.Headers.RetryAfter = "5";
        return TypedResults.Accepted(location, status);
    }

    private static async Task<Results<Ok<LoadStatusBody>, NotFound>> LoadStatusAsync(Guid id, CatalogService catalog, HttpContext context)
    {
        var caller = Caller.From(context.User);
        var status = await catalog.LoadStatusAsync(id, caller.Id, caller.IsAdmin);
        if (status is null)
        {
            return TypedResults.NotFound();
        }

        if (status.Status == "loading")
        {
            context.Response.Headers.RetryAfter = "5";
        }

        return TypedResults.Ok(status);
    }

    private static async Task<Results<Ok<SourceResponse>, NotFound>> SourceAsync(Guid id, CatalogService catalog, IServiceProvider services) =>
        await catalog.SourceAsync(id, Archived(services)) is { } source ? TypedResults.Ok(source) : TypedResults.NotFound();

    private static Results<Ok<CountySearchResponse>, ProblemHttpResult> SearchCounties(CountySearchBody body, CountyService counties, TimeProvider clock)
    {
        // A JSON null reaches Q despite its annotation, so it is refused like an empty search.
        var q = (string?)body.Q ?? string.Empty;
        return q.Trim().Length is 0 or > CountyService.LongestQuery
            ? (ProblemHttpResult)Problems.Invalid([new FieldError("q", $"Enter 1 to {CountyService.LongestQuery} characters.")])
            : TypedResults.Ok(counties.Search(q, body.Date ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)));
    }

    private static Results<Ok<HospitalSearchResponse>, ProblemHttpResult> SearchHospitals(HospitalSearchBody body, HospitalService hospitals, TimeProvider clock)
    {
        // A JSON null reaches Q despite its annotation, so it is refused like an empty search.
        var q = (string?)body.Q ?? string.Empty;
        return q.Trim().Length is 0 or > HospitalService.LongestQuery
            ? (ProblemHttpResult)Problems.Invalid([new FieldError("q", $"Enter 1 to {HospitalService.LongestQuery} characters.")])
            : TypedResults.Ok(hospitals.Search(q, body.Date ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)));
    }

    private static async Task<Results<Ok<LocationResponse>, ProblemHttpResult>> ResolveLocationAsync(
        ResolveLocationBody body, LocationService locations, TimeProvider clock, CancellationToken cancellationToken)
    {
        var (location, errors) = await locations.ResolveAsync(body, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), cancellationToken);
        return location is not null ? TypedResults.Ok(location) : (ProblemHttpResult)Problems.Invalid(errors);
    }

    // Streamed from the archive through the application, never as a pre-signed link, and never over MCP (API-04).
    private static async Task<IResult> SourceFileAsync(Guid id, CatalogService catalog, InstanceGates gates, HttpContext context)
    {
        var services = context.RequestServices;
        var levelOne = await gates.CurrentAsync(context.RequestAborted) is { CptServing.ArchivedFiles: true };
        var found = await catalog.FileAsync(id, Archived(services), levelOne);
        return found switch
        {
            null => TypedResults.NotFound(),
            ({ } file, _) => TypedResults.Stream(services.GetRequiredService<FileArchive>().Open(file.Key), "application/octet-stream", file.FileName),
            (null, var copy) => Problems.NotServed(copy),
        };
    }

    // The archive is a directory the workers fill; without one, no copy is served.
    private static Func<string, bool> Archived(IServiceProvider services) =>
        services.GetService<FileArchive>() is { } archive ? archive.Has : _ => false;

    // Data still loading, or the database unavailable, is 503 with a time to retry, never a wrong answer.
    internal static async ValueTask<object?> Guard(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (SnapshotUnavailableException e)
        {
            return e.Starting ? Problems.Starting(context.HttpContext, e.Message) : Problems.Unavailable(context.HttpContext, e.Message);
        }
        catch (Npgsql.NpgsqlException e) when (Passing(e))
        {
            return Problems.Unavailable(context.HttpContext, WhyUnavailable(e));
        }
    }

    /// <summary>What to tell the caller: an answer that took too long is not a database that is down.</summary>
    internal static string WhyUnavailable(Npgsql.NpgsqlException e) =>
        e.InnerException is TimeoutException ? "The database took too long to answer." : "The database is unavailable.";

    /// <summary>
    /// Whether the same request can work later: no connection, no answer in time, or a server that is stopping, starting or
    /// out of room (PostgreSQL's error classes 08, 53 and 57P). Any other error is a fault to look at, so it is logged.
    /// </summary>
    internal static bool Passing(Npgsql.NpgsqlException e) =>
        e is not Npgsql.PostgresException { SqlState: var state } || e.IsTransient
            || state.StartsWith("08", StringComparison.Ordinal) || state.StartsWith("53", StringComparison.Ordinal) || state.StartsWith("57P", StringComparison.Ordinal);

    /// <summary>
    /// Reads each <c>web_lookup</c> supplied rate's amount and qualifiers from the caller's finding records before the
    /// request is priced (ENG-13), so no amount for a web finding is ever taken from a request.
    /// </summary>
    private static async ValueTask<object?> FindingsAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        for (var i = 0; i < context.Arguments.Count; i++)
        {
            var lookup = context.HttpContext.RequestServices.GetRequiredService<BreakingB.Ai.WebLookup>();
            var owner = Caller.From(context.HttpContext.User).Id;
            if (context.Arguments[i] is PriceRequestBody body && HasFindings(body))
            {
                context.Arguments[i] = await lookup.ResolveAsync(body, owner, context.HttpContext.RequestAborted);
            }
            else if (context.Arguments[i] is BreakingB.Ai.QuestionBody { Request: { } request } question && HasFindings(request))
            {
                context.Arguments[i] = question with { Request = await lookup.ResolveAsync(request, owner, context.HttpContext.RequestAborted) };
            }
        }

        return await next(context);
    }

    private static bool HasFindings(PriceRequestBody body) => body.Lines.Any(l => l.SuppliedRate?.Source == "web_lookup");

    /// <summary>
    /// Level I content only where the caller's channel serves it (CPT-10): lines are refused, and search and the codes'
    /// own edits leave it out.
    /// </summary>
    private static async ValueTask<object?> LevelOneAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var lines = context.Arguments.OfType<PriceRequestBody>().FirstOrDefault()?.Lines;
        var search = context.Arguments.OfType<SearchBody>().Any();
        if ((lines is null && !search)
            || await context.HttpContext.RequestServices.GetRequiredService<InstanceGates>()
                .ServesLevelOneAsync(Caller.From(context.HttpContext.User), context.HttpContext.RequestAborted))
        {
            return await next(context);
        }

        if (lines is not null && LevelOneGate.Refusals(lines) is { Count: > 0 } refused)
        {
            return Problems.Invalid(refused);
        }

        var result = await next(context);
        return result switch
        {
            Results<Ok<SearchResponse>, ProblemHttpResult> { Result: Ok<SearchResponse> { Value: { } found } } => TypedResults.Ok(LevelOneGate.Without(found)),
            Results<Ok<RequiredInputsResponse>, ProblemHttpResult> { Result: Ok<RequiredInputsResponse> { Value: { } inputs } } => TypedResults.Ok(LevelOneGate.Without(inputs)),
            _ => result,
        };
    }

    /// <summary>
    /// The per-request limit for every signed-in request to /api, /mcp and /openapi (API-03), before the body is read, so a
    /// malformed request, and every MCP message, counts too. Over it, an MCP tool call goes on to be answered with
    /// a tool error that says when to retry; anything else gets 429. The database being down answers 503 (ADR 0008).
    /// </summary>
    public static async Task LimitRequestsAsync(HttpContext context, RequestDelegate next)
    {
        if (context.User.Identity?.IsAuthenticated == true
            && (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/openapi") || context.Request.Path.StartsWithSegments(McpHosting.Path)))
        {
            IResult? refused;
            try
            {
                var caller = Caller.From(context.User);
                var channel = context.Request.Path.StartsWithSegments(McpHosting.Path)
                    ? Channels.Mcp
                    : context.RequestServices.GetRequiredService<InstanceGates>().ChannelOf(caller);
                var throttle = await context.RequestServices.GetRequiredService<RateLimits>().TakeAsync(caller, LimitKind.Requests, channel, context.RequestAborted);
                if (throttle is not null && context.Request.Path.StartsWithSegments(McpHosting.Path) && await McpHosting.IsToolCallAsync(context.Request))
                {
                    context.Items[McpHosting.Throttled] = throttle;
                    throttle = null;
                }

                refused = throttle is null ? null : Problems.Throttled(context, throttle.RetryAfter);
            }
            catch (Npgsql.NpgsqlException)
            {
                refused = Problems.Unavailable(context, "The database is unavailable.");
            }

            if (refused is not null)
            {
                await refused.ExecuteAsync(context);
                return;
            }
        }

        await next(context);
    }

    internal static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> Limit(LimitKind kind) => async (context, next) =>
    {
        var limits = context.HttpContext.RequestServices.GetRequiredService<RateLimits>();
        var caller = Caller.From(context.HttpContext.User);
        var channel = context.HttpContext.RequestServices.GetRequiredService<InstanceGates>().ChannelOf(caller);
        var throttle = await limits.TakeAsync(caller, kind, channel, context.HttpContext.RequestAborted);
        return throttle is null ? await next(context) : Problems.Throttled(context.HttpContext, throttle.RetryAfter);
    };
}

/// <summary>The signed-in account (WS-07).</summary>
public sealed record AccountResponse(
    [property: System.ComponentModel.Description("The account's object ID.")] string Id,
    [property: System.ComponentModel.Description("Its roles, such as User or Admin.")] IReadOnlyList<string> Roles,
    [property: System.ComponentModel.Description("True when Entra shows no one holding the Admin role (IAM-06); false when someone does or it cannot be read.")] bool NoAdmin,
    [property: System.ComponentModel.Description("Whether an Admin has finished first-run setup (ADM-10).")] bool SetupComplete,
    [property: System.ComponentModel.Description("For an Admin, how many held releases need them (ING-14), without those checked again by themselves; 0 for anyone else.")] int HeldReleases = 0,
    [property: System.ComponentModel.Description("For an Admin, how many notices about anything but a held release are open (ING-07); 0 for anyone else.")] int OpenNotices = 0,
    [property: System.ComponentModel.Description("Which AI features the web app offers.")] AiOffer? Ai = null,
    [property: System.ComponentModel.Description("For an Admin, how many licenses could not be read during setup and can be accepted now (ADM-10); 0 for anyone else.")] int LicensesToAccept = 0);

public sealed record DataVersionResponse(
    [property: System.ComponentModel.Description("The bundle being priced with, higher with each file that comes into use; null before the first.")] string? BundleId,
    [property: System.ComponentModel.Description("Whether files are still being loaded for the first time (ENG-14).")] bool StillLoading);

/// <summary>Which AI features the web app offers; a request can still find AI unavailable and says why.</summary>
public sealed record AiOffer(
    [property: System.ComponentModel.Description("AI is on and a Foundry resource is connected: asking about a price and plain-language explanations (AI-01, AI-14).")] bool Enabled,
    [property: System.ComponentModel.Description("Web lookup and price references are on under the current terms (AI-04, PS-11).")] bool WebLookup);

public sealed record CptStatusResponse(
    [property: System.ComponentModel.Description("none, download or upload (CPT-01 to CPT-03): none unless an Admin accepted the license for the mode chosen, and it still holds.")] string Mode,
    [property: System.ComponentModel.Description("The channels serving Level I content: web, rest, exports, archivedFiles, mcp.")] IReadOnlyList<string> Channels);

public sealed record McpConnectionResponse(
    [property: System.ComponentModel.Description("The MCP server's address.")] string Address,
    [property: System.ComponentModel.Description("Whether a person signs in with Microsoft Entra; false on an instance with development sign-in.")] bool SignIn,
    [property: System.ComponentModel.Description("The client ID a person's assistant signs in with; null when none is needed, or when this instance has none, so that only programs can connect.")] string? ClientId,
    [property: System.ComponentModel.Description("Whether CPT codes work over MCP: an Admin has turned on the MCP channel and its AI use (CPT-10).")] bool CptCodes);

public sealed record AboutResponse(
    string Version,
    [property: System.ComponentModel.Description("The full commit SHA, only for a build of an exported snapshot of it.")] string? Commit,
    [property: System.ComponentModel.Description("True unless built from an exported snapshot of a commit: a local build may hold changes no commit has.")] bool Dirty,
    [property: System.ComponentModel.Description("True unless built from an exported snapshot of a commit.")] bool LocalBuild,
    [property: System.ComponentModel.Description("The corresponding source (AGPL section 13).")] Uri? Source,
    string EngineVersion,
    string License);
