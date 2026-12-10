using System.Reflection;
using BreakingB.Admin;
using BreakingB.Bulk.Jobs;
using BreakingB.Database;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Releases;
using BreakingB.Ingestion.Sources;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Npgsql;

// Runs one unit of the shared image by name (ARC-02).
const string Usage = """
    Usage: BreakingB.Worker <command>
      migrate                      Update the database schema
      ingest check                 Check for new data, and load it
      ingest commands              Carry out people's requests about data
      ingest reprocess <release>   Load a release again from its archived file
      jobs run                     Price waiting bulk jobs until none waits
      ai sign-in                   Sign in to Foundry with a device code (local instances)
      ai sign-out                  Remove the Foundry sign-in
      ai check                     Check each model role's deployment as the signed-in account; prints "AI: available"
      ai limits <json>             Save first-install AI usage limits, unless an Admin has saved AI settings
      ai embed                     Embed CMS passages and code descriptions for semantic search
      ai embed rollback            Go back to the embedding index replaced last
      ai evaluate [lookups]        Run the evaluation sets against the models in use; lookups adds paid web lookups
    """;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
using var terminated = System.Runtime.InteropServices.PosixSignalRegistration.Create(
    System.Runtime.InteropServices.PosixSignal.SIGTERM,
    context =>
    {
        context.Cancel = true;
        stop.Cancel();
    });

if (args is not (["migrate"] or ["ingest", "check"] or ["ingest", "commands"] or ["ingest", "reprocess", _] or ["jobs", "run"] or ["ai", "sign-in" or "sign-out"] or ["ai", "check"] or ["ai", "limits", _] or ["ai", "embed"] or ["ai", "embed", "rollback"] or ["ai", "evaluate"] or ["ai", "evaluate", "lookups"]))
{
    await Console.Error.WriteLineAsync(Usage);
    return 2;
}

if (args is ["ai", "sign-in" or "sign-out"])
{
    return await SignInAsync(args[1] == "sign-in", stop.Token);
}

var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Database");
if (string.IsNullOrEmpty(connectionString))
{
    await Console.Error.WriteLineAsync("ConnectionStrings__Database is not set.");
    return 2;
}

if (args is ["migrate"])
{
    await Migrator.MigrateAsync(connectionString, TimeSpan.FromMinutes(5), stop.Token);
    return 0;
}

if (args is ["jobs", "run"])
{
    return await RunJobsAsync(connectionString, stop.Token);
}

if (args is ["ai", "check"])
{
    return await CheckAsync(connectionString, stop.Token);
}

if (args is ["ai", "limits", var limits])
{
    return await LimitsAsync(connectionString, limits, stop.Token);
}

if (args is ["ai", "embed", ..])
{
    return await EmbedAsync(connectionString, args is [_, _, "rollback"], stop.Token);
}

if (args is ["ai", "evaluate", ..])
{
    return await EvaluateAsync(connectionString, args is [_, _, "lookups"], stop.Token);
}

var directory = Environment.GetEnvironmentVariable("Archive__Directory");
if (string.IsNullOrEmpty(directory))
{
    await Console.Error.WriteLineAsync("Archive__Directory is not set.");
    return 2;
}

await using var database = NpgsqlDataSource.Create(connectionString);
using var client = Downloader.CreateClient();
var ingestor = new Ingestor(database, new Downloader(client, Definitions.Hosts, TimeProvider.System), new FileArchive(directory), TimeProvider.System);

// Notices go to the webhooks an Admin registered (ADR 0017), linking to the web app when its address is set.
var app = Uri.TryCreate(Environment.GetEnvironmentVariable("Notifications__AppUrl"), UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps ? url : null;
using var webhooks = new WebhookSender();
switch (args)
{
    case ["ingest", "check"]:
        await ingestor.RunAllAsync(
            new Downloader(client, MappingPack.Hosts, TimeProvider.System), Assembly.GetExecutingAssembly().GetName().Version!, stop.Token);
        await SendNoticesAsync();
        return 0;
    case ["ingest", "commands"]:
        await ingestor.RemoveCptContentAsync(stop.Token);
        await ingestor.RunCommandsAsync(stop.Token);
        await SendNoticesAsync();
        return 0;
    case ["ingest", "reprocess", var id] when Guid.TryParse(id, out var release):
        await ingestor.ReprocessAsync(release, stop.Token);
        return 0;
    default:
        await Console.Error.WriteLineAsync("That is not a release.");
        return 2;
}

async Task SendNoticesAsync()
{
    foreach (var failure in await ingestor.SendNoticesAsync(webhooks, app, stop.Token))
    {
        await Console.Error.WriteLineAsync($"Webhook not delivered: {failure}");
    }
}

// Started by the autoscaler while jobs wait (BULK-04): prices them one at a time, then exits so the pool returns to zero.
static async Task<int> RunJobsAsync(string connectionString, CancellationToken stop)
{
    await using var database = NpgsqlDataSource.Create(connectionString);
    using var snapshots = new Snapshots(database, TimeProvider.System);
    await snapshots.RefreshAsync(stop);
    if (snapshots.Current is null)
    {
        await Console.Error.WriteLineAsync("No pricing data is loaded yet.");
        return 1;
    }

    var runner = new JobRunner(database, new PricingService(snapshots), TimeProvider.System, new LeaseOptions());
    while (!stop.IsCancellationRequested && await runner.RunOneAsync(stop))
    {
        // Each job pins its own data; the newest is read again for jobs queued before any was loaded.
        await snapshots.RefreshAsync(stop);
    }

    return 0;
}

// The operator's sign-in to Foundry on a local instance (ADR 0029). The code goes to this terminal only.
static async Task<int> SignInAsync(bool signIn, CancellationToken stop)
{
    if (BreakingB.Ai.Foundry.SignIn(key => Environment.GetEnvironmentVariable($"{BreakingB.Ai.Foundry.Section}__{key.Replace(":", "__", StringComparison.Ordinal)}")) is not { } local)
    {
        await Console.Error.WriteLineAsync("This instance does not sign in to Foundry with a device code: set Foundry__Credential to DeviceCode and Foundry__SignIn__Directory.");
        return 2;
    }

    if (!signIn)
    {
        local.SignOut();
        Console.WriteLine("Signed out of Foundry.");
        return 0;
    }

    try
    {
        var account = await local.SignInAsync(async (code, _) => await Console.Out.WriteLineAsync(code.Message), stop);
        Console.WriteLine($"Signed in to Foundry as {account}.");
        return 0;
    }
    catch (Azure.Identity.AuthenticationFailedException e)
    {
        await Console.Error.WriteLineAsync($"Sign-in failed: {e.Message}");
        return 1;
    }
}

// Run by an operator (AI-08, AI-12): the evaluation sets against the deployments in use, keeping only the scores. Exits 1
// when a measure is not met, so scripts can tell.
// The operator's check of a local or new connection (AI-10 step 7): one line a role, then "AI: available" or why not.
static async Task<int> CheckAsync(string connectionString, CancellationToken stop)
{
    await using var database = NpgsqlDataSource.Create(connectionString);
    var foundry = BreakingB.Ai.Foundry.From(key => Environment.GetEnvironmentVariable(key.Replace(":", "__", StringComparison.Ordinal)));
    var report = await new BreakingB.Ai.ConnectionCheck(new BreakingB.Ai.Gate(database, foundry, TimeProvider.System), foundry).RunAsync(stop);
    if (report.Problem is { } problem)
    {
        Console.WriteLine($"AI: not available: {problem.Message}");
        return 1;
    }

    Console.WriteLine(report.ObjectId is { } id ? $"Signed in as object ID {id}." : "The signed-in account's object ID could not be read.");
    if (report.IdentityProblem is { } identity)
    {
        Console.WriteLine(identity);
    }

    foreach (var role in report.Roles)
    {
        Console.WriteLine($"{role.Role} ({role.Deployment}{(role.ModelVersion is { } version ? $", {version}" : "")}): {role.Problem ?? "available"}");
    }

    Console.WriteLine(report.Available ? "AI: available" : "AI: not available");
    return report.Available ? 0 : 1;
}

// First-install usage limits from ai-setup.sh or deploy.sh (ADM-11); an Admin's saved AI settings are kept.
static async Task<int> LimitsAsync(string connectionString, string json, CancellationToken stop)
{
    var (limits, problem) = AiSettings.Limits(json);
    if (limits is null)
    {
        await Console.Error.WriteLineAsync(problem);
        return 2;
    }

    await using var database = NpgsqlDataSource.Create(connectionString);
    await using var connection = await database.OpenConnectionAsync(stop);
    Console.WriteLine(await Settings.SaveIfAbsentAsync(connection, AiSettings.Key, limits, "setup script")
        ? "Saved the first-install AI usage limits."
        : "An Admin's AI settings are already saved; they were kept.");
    return 0;
}

static async Task<int> EvaluateAsync(string connectionString, bool lookups, CancellationToken stop)
{
    await using var database = NpgsqlDataSource.Create(connectionString);
    using var snapshots = new Snapshots(database, TimeProvider.System);
    await snapshots.RefreshAsync(stop);
    if (snapshots.Current is null)
    {
        await Console.Error.WriteLineAsync("No pricing data is loaded yet.");
        return 1;
    }

    var clock = TimeProvider.System;
    var foundry = BreakingB.Ai.Foundry.From(key => Environment.GetEnvironmentVariable(key.Replace(":", "__", StringComparison.Ordinal)));
    var gate = new BreakingB.Ai.Gate(database, foundry, clock);
    var pricing = new PricingService(snapshots);
    using var fetcher = BreakingB.Ai.PageFetcher.CreateClient();
    var lookup = new BreakingB.Ai.WebLookup(database, gate, new BreakingB.Ai.PageFetcher(fetcher, clock), pricing, new LocationService(snapshots), clock);
    var evaluations = new BreakingB.Ai.Evaluations(
        database,
        foundry,
        new BreakingB.Ai.Questions(gate, new BreakingB.Ai.DocumentSearch(database, gate), pricing, lookup, clock),
        new BreakingB.Ai.CodeExplanations(database, gate, foundry, clock),
        new BreakingB.Ai.MappingProposals(gate),
        new BreakingB.Ai.SemanticSearch(database, new BreakingB.Catalog.SearchService(database), gate),
        lookup,
        clock);
    Dictionary<string, string> definitions;
    await using (var connection = await database.OpenConnectionAsync(stop))
    {
        definitions = (await BreakingB.Ingestion.Storage.DefinitionStore.ActiveAsync(connection)).ToDictionary(a => a.Definition.Dataset, a => a.Definition.Yaml, StringComparer.Ordinal);
    }

    var options = new BreakingB.Ai.EvaluationOptions { Definition = definitions.GetValueOrDefault };
    var report = await evaluations.RunAsync(lookups ? options with { Sets = [.. options.Sets, BreakingB.Ai.EvaluationSets.Lookups] } : options, stop);
    foreach (var c in report.Cases)
    {
        Console.WriteLine($"{c.Set} {c.Id}: {c.Outcome}{(c.Reason is null ? "" : $" ({c.Reason})")}");
    }

    foreach (var m in report.Metrics)
    {
        var mark = m.PassAt is { } at ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $", needs {at:P0}: {(m.Met ? "met" : "not met")}") : ", reported only";
        Console.WriteLine($"{m.Metric} ({m.Role}): {m.Passed} of {m.Total}{mark}");
    }

    return report.Met ? 0 : 1;
}

// Run by the ingest schedule after a load (AI-02, DOC-01): embeds what is missing, then switches to a finished index.
static async Task<int> EmbedAsync(string connectionString, bool rollBack, CancellationToken stop)
{
    await using var database = NpgsqlDataSource.Create(connectionString);
    var foundry = BreakingB.Ai.Foundry.From(key => Environment.GetEnvironmentVariable(key.Replace(":", "__", StringComparison.Ordinal)));
    var index = new BreakingB.Ai.EmbeddingIndex(database, new BreakingB.Ai.Gate(database, foundry, TimeProvider.System), foundry, TimeProvider.System);
    if (rollBack)
    {
        var done = await index.RollBackAsync();
        Console.WriteLine(done ? "Queries use the embedding index replaced last." : "No replaced embedding index is kept.");
        return done ? 0 : 1;
    }

    var report = await index.RunAsync(stop);
    Console.WriteLine($"Embedded {report.Passages} passages and {report.Descriptions} descriptions; index {report.Index} is {report.State ?? "not started"}.");
    if ((report.Problem?.Message ?? report.Note) is { } why)
    {
        await Console.Error.WriteLineAsync(why);
        return 1;
    }

    return 0;
}
