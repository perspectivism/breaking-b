using System.Reflection;
using BreakingB.Admin;
using BreakingB.Database;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Releases;
using BreakingB.Ingestion.Sources;
using Npgsql;

// Runs one unit of the shared image by name (ARC-02).
const string Usage = """
    Usage: BreakingB.Worker <command>
      migrate                      Update the database schema
      ingest check                 Check for new data, and load it
      ingest commands              Carry out people's requests about data
      ingest reprocess <release>   Load a release again from its archived file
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

if (args is not (["migrate"] or ["ingest", "check"] or ["ingest", "commands"] or ["ingest", "reprocess", _]))
{
    await Console.Error.WriteLineAsync(Usage);
    return 2;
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
