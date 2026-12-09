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
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        v1.MapPost("/codes/search", CodesAsync)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Search codes loaded for a date").WithDescription("By code, part of one, or words from the description. The search text is in the body, never the URL.");
        v1.MapPost("/modifiers/search", (SearchBody body, SearchService search, TimeProvider clock) => SearchAsync(body, clock, search.ModifiersAsync))
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Search modifiers loaded for a date");
        v1.MapPost("/price", PriceAsync).ProducesProblem(StatusCodes.Status400BadRequest).Produces<UnpricedBody>(StatusCodes.Status422UnprocessableEntity, "application/problem+json").WithSummary("Price one line or an encounter").WithDescription(
            "Prices up to 50 lines of one patient. A single line that cannot be priced at all returns 422 with the reason and next steps; in a longer request, each line carries them.");
        v1.MapPost("/required-inputs", InputsAsync).ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("The inputs lines need, with reasons");
        v1.MapPost("/policy-evaluation", ChecksAsync).ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Run the checks without amounts or totals");
        v1.MapPost("/explanations", ExplainAsync).ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("The step-by-step math for a request")
            .WithDescription("Send the same body as to /price, with the bundleId it returned, to get the same trace. Nothing is stored between the two.");

        v1.MapGet("/glossary", ([FromQuery] string? term) => TypedResults.Ok(CatalogService.Glossary(term))).WithSummary("Terms and their sources");
        v1.MapGet("/datasets", DatasetsAsync).WithSummary("The releases being priced with, and their pricing dates");
        v1.MapGet("/catalog", ([FromQuery] string? dataset, [FromQuery] int? year, CatalogService catalog) => ListAsync(catalog, dataset, year))
            .WithSummary("Every release the publisher lists, and its status");
        v1.MapPost("/catalog/loads", LoadAsync).RequireAuthorization(Policies.Load).AddEndpointFilter(Limit(LimitKind.Creations))
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Ask to load releases").WithDescription("Accepts an Idempotency-Key header. An identical retry returns the same load; the key reused with other releases gets 422.");
        v1.MapGet("/catalog/loads/{id:guid}", LoadStatusAsync).WithSummary("Follow a load");
        v1.MapPost("/locations/resolve", ResolveLocation).ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Where a ZIP code is on a date, or why it is not found (GEO-04)");
        v1.MapGet("/sources/{id:guid}", SourceAsync).WithSummary("Where a file came from, with its checksum, field positions and whether its archived copy is served");
        v1.MapGet("/sources/{id:guid}/file", SourceFileAsync)
            .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The archived copy, streamed behind sign-in, where the file's terms permit (EXP-03)");
        v1.MapGet("/rule-coverage", ([FromQuery] string? paymentSystem) => TypedResults.Ok(CatalogService.Rules(paymentSystem)))
            .WithSummary("The rules this version applies, and how far");
        v1.MapGet("/account", (System.Security.Claims.ClaimsPrincipal user) =>
            {
                var caller = Caller.From(user);
                return TypedResults.Ok(new AccountResponse(caller.Id, [.. caller.Roles.Order(StringComparer.Ordinal)]));
            })
            .WithSummary("Who is signed in, so the web app keeps each account's worksheet draft apart");
        v1.MapGet("/cpt-status", () => TypedResults.Ok(new CptStatusResponse("none", [])))
            .WithSummary("Whether licensed CPT content is enabled, and for which channels");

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

    /// <summary>The caller's load rights, as the cached settings give them.</summary>
    public static LoadRights Rights(HttpContext context) =>
        context.RequestServices.GetRequiredService<LoadPermissions>().For(Caller.From(context.User));

    private static async Task<Results<Ok<PriceResponse>, ProblemHttpResult>> PriceAsync(
        PriceRequestBody body, PricingService pricing, TimeProvider clock, HttpContext context)
    {
        var outcome = await pricing.PriceAsync(body, Rights(context), DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        return outcome switch
        {
            { Result: { } result } => TypedResults.Ok(result),
            { Unpriced: { } unpriced } => (ProblemHttpResult)Problems.Unpriced(unpriced),
            _ => (ProblemHttpResult)Problems.Invalid(outcome.Errors),
        };
    }

    // Code search also says when the date's code set can be loaded, by the one load rule (ING-23, SRCH-02).
    private static async Task<Results<Ok<SearchResponse>, ProblemHttpResult>> CodesAsync(
        SearchBody body, SearchService search, Snapshots snapshots, TimeProvider clock, HttpContext context)
    {
        var found = await SearchAsync(body, clock, search.CodesAsync);
        if (found.Result is not Ok<SearchResponse> { Value: { } response } || snapshots.Catalog is not { } catalog)
        {
            return found;
        }

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var decision = LoadEligibility.Decide(catalog, catalog.Needed(SearchService.CodeDataset), body.Date ?? today, today, Rights(context));
        return decision.Outcome != LoadOutcome.Load ? found : TypedResults.Ok(response with
        {
            Load = [.. decision.Datasets.Where(d => d.Outcome == LoadOutcome.Load).SelectMany(d => d.Releases).Select(r => r.Id).Distinct()],
        });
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

    private static async Task<Ok<DatasetsResponse>> DatasetsAsync(CatalogService catalog, Snapshots snapshots) =>
        TypedResults.Ok(snapshots.Empty ? new DatasetsResponse(null, []) : await catalog.DatasetsAsync(snapshots.Require()));

    private static async Task<Ok<CatalogResponse>> ListAsync(CatalogService catalog, string? dataset, int? year) =>
        TypedResults.Ok(await catalog.ListAsync(dataset, year));

    private static async Task<Results<Accepted<LoadStatusBody>, Ok<LoadStatusBody>, ProblemHttpResult>> LoadAsync(
        LoadRequestBody body, CatalogService catalog, IdempotencyKeys keys, TimeProvider clock, HttpContext context,
        [FromHeader(Name = "Idempotency-Key")][System.ComponentModel.Description("1 to 255 characters. Send the same key only to retry the same request.")] string? key)
    {
        if (body.ReleaseIds.Count is 0 or > 50)
        {
            return (ProblemHttpResult)Problems.Invalid([new FieldError("releaseIds", "Name from 1 to 50 releases.")]);
        }

        var caller = Caller.From(context.User);
        if (key is { Length: > 255 } or { Length: 0 })
        {
            return (ProblemHttpResult)Problems.Invalid([new FieldError("Idempotency-Key", "Use a key of 1 to 255 characters.")]);
        }

        if (key is not null)
        {
            var fingerprint = IdempotencyKeys.Fingerprint("POST", "/api/v1/catalog/loads", JsonSerializer.SerializeToUtf8Bytes(body.ReleaseIds.Order().ToList()));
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
        }

        LoadStatusBody status;
        try
        {
            status = await catalog.RequestLoadAsync(body.ReleaseIds, caller.Id, Rights(context), DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        }
        catch
        {
            if (key is not null)
            {
                await keys.ReleaseAsync(caller.Id, key);
            }

            throw;
        }

        var location = $"/api/v1/catalog/loads/{status.Id}";
        if (key is not null)
        {
            await keys.CompleteAsync(caller.Id, key, location, CancellationToken.None);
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

    private static Results<Ok<LocationResponse>, ProblemHttpResult> ResolveLocation(ResolveLocationBody body, LocationService locations, TimeProvider clock)
    {
        var (location, errors) = locations.Resolve(body, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        return location is not null ? TypedResults.Ok(location) : (ProblemHttpResult)Problems.Invalid(errors);
    }

    // Streamed from the archive through the application, never as a pre-signed link, and never over MCP (API-04).
    private static async Task<IResult> SourceFileAsync(Guid id, CatalogService catalog, IServiceProvider services)
    {
        var found = await catalog.FileAsync(id, Archived(services));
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
    private static async ValueTask<object?> Guard(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (SnapshotUnavailableException e)
        {
            return Problems.Unavailable(context.HttpContext, e.Message);
        }
        catch (Npgsql.NpgsqlException)
        {
            return Problems.Unavailable(context.HttpContext, "The database is unavailable.");
        }
    }

    /// <summary>
    /// The per-request limit for every signed-in request to /api and /mcp (API-03), before the body is read, so a
    /// malformed request, and every MCP message, counts too. Over it, an MCP tool call goes on to be answered with
    /// a tool error that says when to retry; anything else gets 429. The database being down answers 503 (ADR 0008).
    /// </summary>
    public static async Task LimitRequestsAsync(HttpContext context, RequestDelegate next)
    {
        if (context.User.Identity?.IsAuthenticated == true
            && (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments(McpHosting.Path)))
        {
            IResult? refused;
            try
            {
                var throttle = await context.RequestServices.GetRequiredService<RateLimits>().TakeAsync(Caller.From(context.User), LimitKind.Requests, context.RequestAborted);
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

    private static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> Limit(LimitKind kind) => async (context, next) =>
    {
        var limits = context.HttpContext.RequestServices.GetRequiredService<RateLimits>();
        var throttle = await limits.TakeAsync(Caller.From(context.HttpContext.User), kind, context.HttpContext.RequestAborted);
        return throttle is null ? await next(context) : Problems.Throttled(context.HttpContext, throttle.RetryAfter);
    };
}

/// <summary>The signed-in account (WS-07).</summary>
public sealed record AccountResponse(
    [property: System.ComponentModel.Description("The account's object ID.")] string Id,
    [property: System.ComponentModel.Description("Its roles, such as User or Admin.")] IReadOnlyList<string> Roles);

public sealed record CptStatusResponse(
    [property: System.ComponentModel.Description("none, cmsFiles or upload (CPT-01 to CPT-03). Only none until an Admin can enable CPT content.")] string Mode,
    [property: System.ComponentModel.Description("The channels that may serve Level I content.")] IReadOnlyList<string> Channels);

public sealed record AboutResponse(
    string Version,
    [property: System.ComponentModel.Description("The full commit SHA, only for a build of an exported snapshot of it.")] string? Commit,
    bool Dirty,
    [property: System.ComponentModel.Description("True unless built from an exported snapshot of a commit.")] bool LocalBuild,
    [property: System.ComponentModel.Description("The corresponding source (AGPL section 13).")] Uri? Source,
    string EngineVersion,
    string License);
