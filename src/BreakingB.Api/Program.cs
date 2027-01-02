using System.IO.Compression;
using BreakingB.Admin;
using BreakingB.Api.Endpoints;
using BreakingB.Api.Hosting;
using BreakingB.Catalog;
using BreakingB.Identity;
using BreakingB.Ingestion.Releases;
using BreakingB.Ingestion.Sources;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.ResponseCompression;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
var signIn = builder.Configuration["Authentication:Mode"];
DevelopmentSignIn.Guard(builder.Environment, signIn);
McpHosting.RequireResource(builder.Environment, builder.Configuration);

builder.Services.AddHealthChecks().AddCheck<SnapshotReady>("snapshot", tags: ["ready"]);
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = UnreadableBody.Describe);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver = System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.WithAddedModifier(
    o.SerializerOptions.TypeInfoResolver!, RequestNulls.Refuse));

// In every environment, so that the answer can name the field that does not fit the contract.
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);

// The web app's scripts and styles only (DSN-04): built files with no secret and nothing from the request, so the
// compression attacks that make HTTPS compression risky (CRIME, BREACH) have nothing to learn. Pages and API
// responses are never compressed.
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.MimeTypes = ["text/css", "text/javascript"];
});

// For what the build did not compress (Compressed.cs). The default level, the fastest, sends about a quarter more, which a
// phone on a slow network waits for.
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Optimal);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Optimal);
builder.Services.AddOpenApi(o => o.AddDocumentTransformer((document, _, _) =>
{
    document.Info = new()
    {
        Title = "Breaking B API",
        Version = "v1",
        Description = "Medicare Part B estimates from CMS data, each amount with its source. Clients ignore unknown fields and treat an unknown value of a known field as needing review.",
        License = new() { Name = "AGPL-3.0-only", Identifier = "AGPL-3.0-only" },
    };

    // No server address: a request's Host header never reaches the document, and clients use the address they called.
    document.Servers = [];
    return Task.CompletedTask;
}));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(_ => BreakingB.Database.DatabaseSource.Create(
    builder.Configuration.GetConnectionString("Database") ?? throw new InvalidOperationException("ConnectionStrings:Database is not set."),
    key => builder.Configuration[key],
    builder.Environment.IsProduction()));
builder.Services.AddSingleton<Snapshots>();
builder.Services.AddSingleton<PricingService>();
builder.Services.AddSingleton<CountyService>();
builder.Services.AddSingleton<HospitalService>();
builder.Services.AddSingleton<LocationService>();
builder.Services.AddSingleton<CatalogService>();
builder.Services.AddSingleton<SearchService>();
builder.Services.AddSingleton<LoadPermissions>();
builder.Services.AddSingleton<InstanceGates>();
builder.Services.AddSingleton<WebhookSender>();
builder.Services.AddSingleton<RateLimits>();
builder.Services.AddSingleton<AddressLimits>();
builder.Services.AddSingleton<ContractDocument>();
builder.Services.AddSingleton(builder.Configuration.GetSection("RateLimits").Get<RateLimitOptions>() ?? new RateLimitOptions());
builder.Services.AddSingleton<IdempotencyKeys>();
builder.Services.AddSingleton<BreakingB.Bulk.Jobs.Intake>();

// Foundry with one named credential, never a key (ADR 0012, ADR 0029); every call goes through the gate.
builder.Services.AddSingleton(_ => BreakingB.Ai.Foundry.From(builder.Configuration));
builder.Services.AddSingleton<BreakingB.Ai.Gate>();
builder.Services.AddSingleton<BreakingB.Ai.SemanticSearch>();
builder.Services.AddSingleton<BreakingB.Ai.DocumentSearch>();
builder.Services.AddSingleton<BreakingB.Ai.Questions>();
builder.Services.AddSingleton<BreakingB.Ai.CodeExplanations>();
builder.Services.AddSingleton<BreakingB.Ai.MappingProposals>();
builder.Services.AddSingleton<BreakingB.Ai.PolicyAnalyses>();

// Web lookup fetches pages itself, with the SSRF protections of SEC-06 (ADR 0012).
builder.Services.AddSingleton(sp => new BreakingB.Ai.PageFetcher(BreakingB.Ai.PageFetcher.CreateClient(), sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<BreakingB.Ai.CodeFinder>();
builder.Services.AddSingleton<BreakingB.Ai.WebAnswers>();
builder.Services.AddSingleton<BreakingB.Ai.WebLookup>();
builder.Services.AddSingleton<BreakingB.Ai.SourceLocator>();
builder.Services.AddSingleton(BuildInfo.From(builder.Configuration));

// Telemetry (OBS-01, ADR 0030): JSON log lines on standard output, metrics over OTLP, traces only when an endpoint is
// set. Framework request logs carry paths and query strings, so they are off below warnings (OBS-07).
// JSON lines whose exceptions are types and stack frames only (OBS-07, CPT-07).
builder.Logging.ClearProviders()
    .AddConsole(o => o.FormatterName = SafeJsonFormatter.Name)
    .AddConsoleFormatter<SafeJsonFormatter, Microsoft.Extensions.Logging.Console.ConsoleFormatterOptions>()
    .AddFilter("Microsoft.AspNetCore", LogLevel.Warning)
    .AddFilter("ModelContextProtocol", LogLevel.Warning)
    .AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.Service("api", BuildInfo.From(builder.Configuration).Version))
    .WithMetrics(m => m.Metrics(key => builder.Configuration[key], "Microsoft.AspNetCore.Hosting"))
    .WithTracing(t => t.Traces(key => builder.Configuration[key]).AddAspNetCoreInstrumentation());
builder.Services.AddHostedService<OperationsGauges>();

// What the models in use cost, for the AI dashboard (OBS-03, ADR 0084).
builder.Services.AddSingleton(new BreakingB.Ai.ModelPrices(BreakingB.Ai.ModelPrices.CreateClient()));
builder.Services.AddHostedService<ModelPriceRefresh>();

// Alerts from the release's Prometheus, as notices and webhooks (OBS-05); none without it, as in development.
if (builder.Configuration["Prometheus:Url"] is { Length: > 0 })
{
    builder.Services.AddHostedService<AlertNotices>();
}

// The archive of original files the workers keep (ING-02); without one, no archived copy is served.
if (builder.Configuration["Archive:Directory"] is { Length: > 0 } archive)
{
    builder.Services.AddSingleton(new FileArchive(archive));
}

builder.Services.AddMcp();
if (builder.Configuration.GetValue("Pricing:Refresh", true))
{
    builder.Services.AddHostedService<SnapshotRefresh>();
}

builder.Services.AddSingleton<JobCleanup>();
if (builder.Configuration.GetValue("Jobs:Cleanup", true))
{
    builder.Services.AddHostedService(p => p.GetRequiredService<JobCleanup>());
}

// Entra in deployments (IAM-01); development sign-in for Compose and the dev container (IAM-07); otherwise nobody.
var scheme = signIn switch
{
    DevelopmentSignIn.Name => DevelopmentSignIn.Name,
    EntraSignIn.Name => EntraSignIn.Name,
    _ => NoSignIn.Name,
};
var authentication = builder.Services.AddAuthentication(scheme);
builder.Services.AddSingleton(scheme == EntraSignIn.Name ? EntraSignIn.Read(builder.Configuration) : new EntraOptions());
switch (scheme)
{
    case DevelopmentSignIn.Name:
        authentication.AddScheme<DevelopmentSignInOptions, DevelopmentSignIn>(DevelopmentSignIn.Name, o => builder.Configuration.GetSection("Authentication:Development").Bind(o));
        break;
    case EntraSignIn.Name:
        EntraSignIn.Add(authentication, builder.Configuration);
        break;
    default:
        authentication.AddScheme<AuthenticationSchemeOptions, NoSignIn>(NoSignIn.Name, null);
        break;
}

// Who holds which role, read from Entra with the pod's workload identity (ADM-07); unavailable without one.
builder.Services.AddSingleton(services => new RoleDirectory(
    new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(10) },
    scheme == EntraSignIn.Name ? EntraSignIn.WorkloadCredential() : null,
    services.GetRequiredService<EntraOptions>(),
    services.GetRequiredService<TimeProvider>()));

// Every policy also checks that the token suits the endpoint's channel (ADR 0011).
builder.Services.AddSingleton<IAuthorizationHandler, TokenRules>();
builder.Services.AddAuthorizationBuilder()
    .SetDefaultPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().AddRequirements(new TokenRule()).Build())
    .AddPolicy(Policies.Read, p => p.RequireRole(Roles.User, Roles.Admin, Roles.ApiClient).AddRequirements(new TokenRule()))
    .AddPolicy(Policies.Load, p => p.RequireRole(Roles.User, Roles.Admin, Roles.ApiClient).AddRequirements(new TokenRule()))
    .AddPolicy(Policies.Jobs, p => p.RequireRole(Roles.User, Roles.Admin, Roles.BatchClient).AddRequirements(new TokenRule()))
    .AddPolicy(Policies.Admin, p => p.RequireRole(Roles.Admin).AddRequirements(new TokenRule()));

var app = builder.Build();

// Built now, not at first use, so a sign-in setting that cannot work stops the start (LOC-03, IAM-08).
app.Services.GetRequiredService<NpgsqlDataSource>();

// Rare counters, and those AI costs are estimated from, start at zero and are exported as api starts: Prometheus counts an
// increase only from a series' first sample, so one that first appeared at 1 would hide that event (ADR 0030).
app.Lifetime.ApplicationStarted.Register(() =>
{
    var foundry = app.Services.GetRequiredService<BreakingB.Ai.Foundry>();
    BreakingB.Ai.AiTelemetry.StartAtZero(foundry.Connected ? foundry.Models : null);
    app.Services.GetService<OpenTelemetry.Metrics.MeterProvider>()?.ForceFlush(5000);
});
// A body that does not fit the contract is the caller's error (400), not the server's (API-03), so no error is logged for it.
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = e => e is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError,
    SuppressDiagnosticsCallback = c => c.Exception is BadHttpRequestException,
});
app.UseStatusCodePages();

// At a public https address, browsers are told to use HTTPS only for a year, so one that has been here never asks over
// HTTP again (SEC-07). The gateway ends TLS, so the address says so, not the request; without one, as on Compose, none is sent.
var strictTransport = BreakingB.Mcp.PublicAddress.Configured(app.Configuration) is not null;
app.Use(async (context, next) =>
{
    if (strictTransport)
    {
        context.Response.Headers.StrictTransportSecurity = "max-age=31536000";
    }

    // NUL is in no code, place or name, and the database cannot take it.
    if (context.Request.QueryString.Value?.Contains("%00", StringComparison.Ordinal) == true)
    {
        await Problems.Invalid([new("request", UnreadableBody.NoValue)]).ExecuteAsync(context);
        return;
    }

    // Responses from the API carry user data, so nothing may cache them (API-03, SEC-07).
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers.ContentSecurityPolicy = WebApp.LockedDown;
    if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments(McpHosting.Path))
    {
        context.Response.Headers.CacheControl = "no-store";
    }

    // The server's own time to the response headers, which the load test judges by (SCL-10): neither the client's
    // pauses nor the network count. Only a duration, no names or details.
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        context.Response.OnStarting(() =>
        {
            var milliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            context.Response.Headers["Server-Timing"] = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"app;dur={milliseconds:0.0}");
            return Task.CompletedTask;
        });
    }

    // An MCP client learns where to sign in from the challenge (MCP-03).
    if (context.Request.Path.StartsWithSegments(McpHosting.Path))
    {
        context.Response.OnStarting(() =>
        {
            if (context.Response.StatusCode == StatusCodes.Status401Unauthorized)
            {
                context.Response.Headers.WWWAuthenticate = McpHosting.Challenge(context, context.RequestServices.GetRequiredService<IConfiguration>());
            }

            return Task.CompletedTask;
        });
    }

    await next();
});
if (scheme == DevelopmentSignIn.Name)
{
    app.UseLocalRequestsOnly();
}

// Probes ask a pod by its own address. Whoever comes through the public one learns nothing about the instance's state.
var publicHost = BreakingB.Mcp.PublicAddress.Configured(app.Configuration) is { } origin ? new Uri(origin).Host : null;
app.Use((context, next) =>
{
    if (publicHost is not null && context.Request.Path.StartsWithSegments("/health") && context.Request.Host.Host.TrimEnd('.').Equals(publicHost, StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    return next();
});
app.Use(AddressLimits.WithoutTokenAsync);
app.Use(RequestLimits.LimitBodyAsync);

// Before any file is served: a header that is no sign-in gets past no limit.
app.UseAuthentication();
app.Use(AddressLimits.RefusedTokenAsync);

// The page is served only with its policy, never as a plain file.
var webSignIn = scheme == EntraSignIn.Name ? WebSignIn.Entra(app.Services.GetRequiredService<EntraOptions>()) : WebSignIn.Development;
var page = WebApp.Page(app.Environment.WebRootFileProvider, webSignIn);
app.MapGet("/index.html", (HttpContext context) => WebApp.Serve(context, page, webSignIn)).AllowAnonymous().ExcludeFromDescription();
app.UseCompressedFiles();
app.UseResponseCompression();
app.UseStaticFiles();
app.UseAuthorization();
app.Use(ApiEndpoints.LimitRequestsAsync);
app.Use(InstanceGates.RequireSetupAsync);

// Liveness is the process alone; readiness arrives with the first snapshot.
app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new() { Predicate = c => c.Tags.Contains("ready") });
// The contract, behind the same sign-in as the API it describes (API-04, K8S-01).
app.MapGet(ContractDocument.Path, async (ContractDocument contract) => TypedResults.Bytes(await contract.ReadAsync(), "application/json;charset=utf-8"))
    .RequireAuthorization().ExcludeFromDescription();
app.MapGet("/openapi", () => TypedResults.Redirect(ContractDocument.Path)).RequireAuthorization().ExcludeFromDescription();

app.MapApi();
app.MapAdmin();
app.MapJobs();
app.MapMcp(McpHosting.Path).RequireAuthorization(Policies.Read).WithMetadata(new ChannelMetadata(Channel.Mcp));
app.MapMcpMetadata();

// Unknown API paths are errors, never the web app.
// An upload with a media type the jobs endpoint does not accept falls through routing to here (SEC-04).
app.Map("/api/{**path}", (HttpContext context) => JobEndpoints.IsUpload(context.Request) ? JobEndpoints.UnsupportedType() : Results.NotFound());
app.MapFallback((HttpContext context) => WebApp.Serve(context, page, webSignIn)).AllowAnonymous().ExcludeFromDescription();

// Reading the source definitions takes seconds on a small or busy machine, so it is done before the first request, not
// while an Admin waits for a setting to be saved or Sources to open.
_ = Definitions.BuiltIn;
app.Run();

/// <summary>Visible to the in-process test host.</summary>
public partial class Program;
