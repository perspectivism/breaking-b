using System.Reflection;
using BreakingB.Admin;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Jobs;
using BreakingB.Database;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Releases;
using BreakingB.Ingestion.Sources;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

// Runs one unit of the shared image by name (ARC-02).
const string Usage = """
    Usage: BreakingB.Worker <command>
      migrate                      Update the database schema
      ingest check                 Check for new data, and load it
      ingest commands              Carry out people's requests about data
      ingest reprocess <release>   Load a release again from its archived file
      ingest watch                 Check hourly and carry out requests as they come, until stopped (local stack)
      jobs run                     Price waiting bulk jobs and reconcile payments, and wait for more until stopped
      ai sign-in                   Sign in to Foundry with a device code (local instances)
      ai sign-in browser <port> <relay port>
                                   Sign in to Foundry on Microsoft's page, which comes back to http://localhost:<port>;
                                   a container publishes that port to its relay port (ai-setup.sh does)
      ai sign-out                  Remove the Foundry sign-in
      ai check                     Check each model role's deployment as the signed-in account; prints "AI: available"
      ai limits <json>             Save first-install AI usage limits, unless an Admin has saved AI settings
      ai embed                     Embed CMS passages and code descriptions for semantic search
      ai embed due                 The same, only when something changed, a run stopped or an hour passed
      ai embed rollback            Go back to the embedding index replaced last
      ai evaluate [lookups]        Run the evaluation sets against the models in use; lookups adds paid web lookups
      restore prepare              On a restored database, before anything else starts: delete jobs, turn CPT content off
      db tunnel <host> <port>      Relay 127.0.0.1:5432 to PostgreSQL, for db-connect.sh's port-forward, until stopped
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

// Telemetry for this run (OBS-01, ADR 0030): sent when the process ends, since it may end before any interval.
var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
// `jobs run` lives while jobs keep coming and `ingest watch` as long as the local stack, so each is its own service, read
// like api; every other command is short-lived.
var resource = Telemetry.Resource(
    args switch
    {
        ["jobs", "run"] => "jobs",
        ["ingest", "watch"] => "watch",
        _ => "worker",
    },
    version);
using var metrics = OpenTelemetry.Sdk.CreateMeterProviderBuilder()
    .SetResourceBuilder(resource)
    .Metrics(Environment.GetEnvironmentVariable)
    .Build();
using var traces = OpenTelemetry.Sdk.CreateTracerProviderBuilder()
    .SetResourceBuilder(resource)
    .Traces(Environment.GetEnvironmentVariable)
    .Build();

try
{

    if (args is not (["migrate"] or ["ingest", "check"] or ["ingest", "commands" or "watch"] or ["ingest", "reprocess", _] or ["jobs", "run"] or ["ai", "sign-in" or "sign-out"] or ["ai", "sign-in", "browser", _, _] or ["ai", "check"] or ["ai", "limits", _] or ["ai", "embed"] or ["ai", "embed", "due" or "rollback"] or ["ai", "evaluate"] or ["ai", "evaluate", "lookups"] or ["restore", "prepare"] or ["db", "tunnel", _, _]))
    {
        await Console.Error.WriteLineAsync(Usage);
        return 2;
    }

    if (args is ["ai", "sign-in" or "sign-out"])
    {
        return await SignInAsync(args[1] == "sign-in", null, stop.Token);
    }

    if (args is ["ai", "sign-in", "browser", var backText, var relayText])
    {
        if (Port(backText) is not { } back || Port(relayText) is not { } relay || back == relay)
        {
            await Console.Error.WriteLineAsync("The ports are two different numbers from 1 to 65535.");
            return 2;
        }

        return await SignInAsync(true, (back, relay), stop.Token);
    }

    if (args is ["db", "tunnel", var host, var portText])
    {
        // No database settings: the relay signs in to nothing (DB-09).
        if (Port(portText) is not { } port)
        {
            await Console.Error.WriteLineAsync("The port is a number from 1 to 65535.");
            return 2;
        }

        await Tunnel.RunAsync(
            new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 5432),
            host,
            port,
            at => Console.WriteLine($"Relaying {at} to {host}:{port}."),
            stop.Token);
        return 0;
    }

    var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Database");
    if (string.IsNullOrEmpty(connectionString))
    {
        await Console.Error.WriteLineAsync("ConnectionStrings__Database is not set.");
        return 2;
    }

    // Signs in as Program.cs in the API does (IAM-08, LOC-03); Database__Authentication chooses how.
    string? Setting(string key) => Environment.GetEnvironmentVariable(key.Replace(":", "__", StringComparison.Ordinal));
    var production = DatabaseSource.IsProduction(Environment.GetEnvironmentVariable);
    await using var database = DatabaseSource.Create(connectionString, Setting, production);

    if (args is ["migrate"])
    {
        // Then each unit's sign-in with its group roles, from Database__Logins__* and Database__Readers__* (DB-06).
        var logins = Logins.Read(Setting);
        await Migrator.MigrateAsync(database, TimeSpan.FromMinutes(5), stop.Token);
        await Logins.EnsureAsync(
            database,
            // One connection to the server's own database, as the connection budget counts (SCL-12).
            name => DatabaseSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { Database = name, MaxPoolSize = 1 }.ConnectionString, Setting, production),
            logins,
            stop.Token);
        Console.WriteLine($"Migrated; {logins.Count} sign-ins checked.");
        return 0;
    }

    if (args is ["jobs", "run"])
    {
        // Job lines start at zero and are exported before any job is taken: Prometheus counts an increase only from a
        // series' first sample, and this process lives across jobs (ADR 0030).
        BreakingB.Bulk.BulkMetrics.StartAtZero();
        metrics.ForceFlush(5000);
        return await RunJobsAsync(database, stop.Token);
    }

    if (args is ["ai", "check"])
    {
        return await CheckAsync(database, stop.Token);
    }

    if (args is ["ai", "limits", var limits])
    {
        return await LimitsAsync(database, limits, stop.Token);
    }

    if (args is ["ai", "embed", ..])
    {
        return await EmbedAsync(database, args is [_, _, "rollback"], args is [_, _, "due"], stop.Token);
    }

    if (args is ["ai", "evaluate", ..])
    {
        return await EvaluateAsync(database, args is [_, _, "lookups"], stop.Token);
    }

    if (args is ["restore", "prepare"])
    {
        return await PrepareRestoreAsync(database, stop.Token);
    }

    var directory = Environment.GetEnvironmentVariable("Archive__Directory");
    if (string.IsNullOrEmpty(directory))
    {
        await Console.Error.WriteLineAsync("Archive__Directory is not set.");
        return 2;
    }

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
            await ingestor.CheckLicensedAsync(stop.Token);
            await ingestor.CheckRequestedAsync(stop.Token);
            await SendNoticesAsync();
            return 0;
        case ["ingest", "watch"]:
            // The local stack has no CronJob or autoscaler (LOC-01): check what is due every hour, starting now, and
            // carry out requests about data within seconds, as KEDA would start a Job for them.
            var packs = new Downloader(client, MappingPack.Hosts, TimeProvider.System);
            var due = DateTimeOffset.MinValue;
            // The counters AI costs are estimated from start at zero, as in api: this process runs on.
            var foundry = BreakingB.Ai.Foundry.From(key => Environment.GetEnvironmentVariable(key.Replace(":", "__", StringComparison.Ordinal)));
            BreakingB.Ai.AiTelemetry.StartAtZero(foundry.Connected ? foundry.Models : null);
            metrics.ForceFlush(5000);
            var preparing = PrepareMeaningAsync(database, foundry, stop.Token);
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    if (TimeProvider.System.GetUtcNow() >= due)
                    {
                        await ingestor.RunAllAsync(packs, Assembly.GetExecutingAssembly().GetName().Version!, stop.Token);
                        await SendNoticesAsync();
                        due = TimeProvider.System.GetUtcNow().AddHours(1);
                    }

                    await using (var connection = await database.OpenConnectionAsync(stop.Token))
                    {
                        if (await Dapper.SqlMapper.ExecuteScalarAsync<long>(connection, Queues.WaitingRequests) > 0)
                        {
                            await ingestor.RemoveCptContentAsync(stop.Token);
                            await ingestor.RunCommandsAsync(stop.Token);
                            await ingestor.CheckLicensedAsync(stop.Token);
                            await ingestor.CheckRequestedAsync(stop.Token);
                            await SendNoticesAsync();
                        }
                    }

                    await Task.Delay(TimeSpan.FromSeconds(15), stop.Token);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // Stopped with the stack.
            }

            await preparing;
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
}
catch (Exception e) when (e is not OperationCanceledException || !stop.IsCancellationRequested)
{
    // The process fails and is noticed, but its log never holds a message: one may quote licensed content or an
    // upload (OBS-07, CPT-07). Types and stack frames say where it failed.
    await Console.Error.WriteLineAsync(Telemetry.Describe(e));
    return 1;
}

// Run once on a restored database, before any other unit starts (OBS-06, docs/runbooks/restore.md), with the api
// identity, whose login already does each step: deletes every job, turns CPT content off everywhere, withdraws its
// acceptance and asks for all of it to be removed, which the next ingest run carries out. An Admin accepts again.
static async Task<int> PrepareRestoreAsync(NpgsqlDataSource database, CancellationToken stop)
{
    await using var connection = await database.OpenConnectionAsync(stop);
    var jobs = await JobStore.DeleteAllAsync(connection);
    await CptActions.RemoveAllAsync(connection, "restore", DateOnly.FromDateTime(DateTime.UtcNow));
    Console.WriteLine($"Deleted {jobs} jobs; CPT content is off, its acceptance withdrawn, and its removal waits for the next ingest run.");
    return 0;
}

// Started by the autoscaler while jobs wait (BULK-04). KEDA scales the Deployment to zero once the queue stays empty;
// a process that exited instead would be restarted, and counted as a crash, until then. Stopped, it finishes the job it
// holds for up to Jobs__StopGrace (JobLoop).
static async Task<int> RunJobsAsync(NpgsqlDataSource database, CancellationToken stop)
{
    var grace = TimeSpan.TryParse(Environment.GetEnvironmentVariable("Jobs__StopGrace"), System.Globalization.CultureInfo.InvariantCulture, out var configured) && configured >= TimeSpan.Zero
        ? configured
        : JobLoop.DefaultGrace;
    using var snapshots = new Snapshots(database, TimeProvider.System);
    await snapshots.RefreshAsync(stop);
    if (snapshots.Current is null)
    {
        await Console.Error.WriteLineAsync("No pricing data is loaded yet.");
        return 1;
    }

    var runner = new JobRunner(database, new PricingService(snapshots), TimeProvider.System, new LeaseOptions());
    var reconciler = new Reconciler(database, runner, TimeProvider.System, new LeaseOptions());

    // Each job pins its own data; the newest is read again after each for jobs queued before any was loaded. Pricing
    // comes first; a payment reconciliation runs when no job waits (RCN-01).
    await JobLoop.RunAsync(
        async ct => await runner.RunOneAsync(ct) || await reconciler.RunOneAsync(ct), snapshots.RefreshAsync, grace, TimeSpan.FromSeconds(5), stop);
    return 0;
}

static int? Port(string text) =>
    int.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535 ? port : null;

// The operator's sign-in to Foundry on a local instance (ADR 0029). The address or code goes to this terminal only.
static async Task<int> SignInAsync(bool signIn, (int Back, int Relay)? browser, CancellationToken stop)
{
    if (BreakingB.Ai.Foundry.SignIn(key => Environment.GetEnvironmentVariable($"{BreakingB.Ai.Foundry.Section}__{key.Replace(":", "__", StringComparison.Ordinal)}")) is not { } local)
    {
        await Console.Error.WriteLineAsync("This instance uses no sign-in to Foundry of its own: set Foundry__Credential to DeviceCode and Foundry__SignIn__Directory.");
        return 2;
    }

    if (!signIn)
    {
        local.SignOut();
        Console.WriteLine("Signed out of Foundry.");
        return 0;
    }

    // Microsoft's page can wait for a password change or a second factor, but not for ever.
    using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
    limit.CancelAfter(TimeSpan.FromMinutes(15));
    try
    {
        string account;
        if (browser is { } ports)
        {
            // The library listens on this container's own loopback address, which a published port does not reach.
            var relay = Tunnel.RunAsync(new(System.Net.IPAddress.Any, ports.Relay), "localhost", ports.Back, _ => { }, limit.Token);
            var signingIn = local.SignInWithBrowserAsync(ports.Back, page => Console.Out.WriteLineAsync($"""

                Sign in as the account Breaking B uses (the runtime identity), not as yourself.
                Open this link in a private browser window on this computer:

                {page.AbsoluteUri}

                Waiting for you to sign in.
                """), limit.Token);
            if (await Task.WhenAny(relay, signingIn) == relay)
            {
                await relay;
            }

            account = await signingIn;
        }
        else
        {
            account = await local.SignInAsync(async (code, _) => await Console.Out.WriteLineAsync($"""

                Sign in as the account Breaking B uses (the runtime identity), not as yourself, in a private browser window.

                {code.Message}

                Waiting for you to sign in.
                """), limit.Token);
        }

        Console.WriteLine($"Signed in to Foundry as {account}.");
        return 0;
    }
    catch (Azure.Identity.AuthenticationFailedException e)
    {
        await Console.Error.WriteLineAsync($"Sign-in failed: {e.Message}");
        return 1;
    }
    catch (System.Net.Sockets.SocketException e)
    {
        await Console.Error.WriteLineAsync($"Sign-in failed: the port the browser comes back to cannot be used: {e.Message}");
        return 1;
    }
    catch (OperationCanceledException)
    {
        await Console.Error.WriteLineAsync(stop.IsCancellationRequested ? "Sign-in stopped." : "Sign-in failed: nobody signed in within 15 minutes.");
        return 1;
    }
}

// Run by an operator (AI-08, AI-12): the evaluation sets against the deployments in use, keeping only the scores. Exits 1
// when a measure is not met, so scripts can tell.
// The operator's check of a local or new connection (AI-10 step 7): one line a role, then "AI: available" or why not.
static async Task<int> CheckAsync(NpgsqlDataSource database, CancellationToken stop)
{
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
static async Task<int> LimitsAsync(NpgsqlDataSource database, string json, CancellationToken stop)
{
    var (limits, problem) = AiSettings.Limits(json);
    if (limits is null)
    {
        await Console.Error.WriteLineAsync(problem);
        return 2;
    }

    await using var connection = await database.OpenConnectionAsync(stop);
    Console.WriteLine(await Settings.SaveIfAbsentAsync(connection, AiSettings.Key, limits, "setup script")
        ? "Saved the first-install AI usage limits."
        : "An Admin's AI settings are already saved; they were kept.");
    return 0;
}

static async Task<int> EvaluateAsync(NpgsqlDataSource database, bool lookups, CancellationToken stop)
{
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
    var pages = new BreakingB.Ai.PageFetcher(fetcher, clock);
    var search = new BreakingB.Ai.SemanticSearch(database, new BreakingB.Catalog.SearchService(database), gate);
    var finder = new BreakingB.Ai.CodeFinder(database, gate, search, clock);
    var lookup = new BreakingB.Ai.WebLookup(database, gate, pages, pricing, new LocationService(snapshots, database), finder, clock);
    var web = new BreakingB.Ai.WebAnswers(database, gate, pages, clock);
    var evaluations = new BreakingB.Ai.Evaluations(
        database,
        foundry,
        new BreakingB.Ai.Questions(gate, new BreakingB.Ai.DocumentSearch(database, gate, clock), pricing, lookup, web, finder, database, clock),
        new BreakingB.Ai.CodeExplanations(database, gate, foundry, web, clock),
        new BreakingB.Ai.MappingProposals(gate),
        search,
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

// The local stack prepares search by meaning beside the checks, so a long download holds up neither (ADR 0079): within
// seconds of AI being turned on, and again whenever a run is due.
static async Task PrepareMeaningAsync(NpgsqlDataSource database, BreakingB.Ai.Foundry foundry, CancellationToken stop)
{
    try
    {
        while (true)
        {
            try
            {
                var index = new BreakingB.Ai.EmbeddingIndex(database, new BreakingB.Ai.Gate(database, foundry, TimeProvider.System), foundry, TimeProvider.System);

                // Not connected, or signed out: nothing to send with until that ends.
                if (foundry.Problem() is null && await index.DueAsync(stop))
                {
                    Say(await index.RunAsync(stop));
                }
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                // Pricing data goes on loading; the next run is due later. Never the message: it may quote content (OBS-07).
                await Console.Error.WriteLineAsync(Telemetry.Describe(e));
            }

            await Task.Delay(TimeSpan.FromSeconds(15), stop);
        }
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested)
    {
        // Stopped with the stack.
    }

    static void Say(BreakingB.Ai.EmbedReport report)
    {
        if (report.Passages + report.Descriptions > 0 || report.Problem is not null || report.Note is not null)
        {
            Console.WriteLine($"Search by meaning: embedded {report.Passages} passages and {report.Descriptions} descriptions. {report.Problem?.Message ?? report.Note}".TrimEnd());
        }
    }
}

// Run by the ingest schedule, only when due, or by hand (AI-02, DOC-01): embeds what is missing, then switches to a
// finished index.
static async Task<int> EmbedAsync(NpgsqlDataSource database, bool rollBack, bool onlyDue, CancellationToken stop)
{
    var foundry = BreakingB.Ai.Foundry.From(key => Environment.GetEnvironmentVariable(key.Replace(":", "__", StringComparison.Ordinal)));
    var index = new BreakingB.Ai.EmbeddingIndex(database, new BreakingB.Ai.Gate(database, foundry, TimeProvider.System), foundry, TimeProvider.System);
    if (onlyDue && !await index.DueAsync(stop))
    {
        Console.WriteLine("Search by meaning is up to date.");
        return 0;
    }

    if (rollBack)
    {
        var done = await index.RollBackAsync();
        Console.WriteLine(done ? "Queries use the embedding index replaced last." : "No replaced embedding index is kept.");
        return done ? 0 : 1;
    }

    var report = await index.RunAsync(stop);
    if (report.Elsewhere)
    {
        Console.WriteLine("Another run is preparing search by meaning now.");
        return 0;
    }

    if (onlyDue && report.Problem == BreakingB.Ai.Unavailable.Off)
    {
        // Only what may no longer be kept was deleted.
        Console.WriteLine(report.Problem.Message);
        return 0;
    }

    Console.WriteLine($"Embedded {report.Passages} passages and {report.Descriptions} descriptions; index {report.Index} is {report.State ?? "not started"}.");
    if ((report.Problem?.Message ?? report.Note) is { } why)
    {
        await Console.Error.WriteLineAsync(why);
        return 1;
    }

    return 0;
}
