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
      ai embed                     Embed CMS passages and code descriptions for semantic search
      ai embed rollback            Go back to the embedding index replaced last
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

if (args is not (["migrate"] or ["ingest", "check"] or ["ingest", "commands"] or ["ingest", "reprocess", _] or ["jobs", "run"] or ["ai", "sign-in" or "sign-out"] or ["ai", "embed"] or ["ai", "embed", "rollback"]))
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

if (args is ["ai", "embed", ..])
{
    return await EmbedAsync(connectionString, args is [_, _, "rollback"], stop.Token);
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
