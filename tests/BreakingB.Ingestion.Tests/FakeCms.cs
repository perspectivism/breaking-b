using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using BreakingB.Admin;
using BreakingB.Database.Tests;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Releases;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Tests;

/// <summary>A pretend publisher: pages and files by address. Anything else is missing.</summary>
internal sealed class FakeCms : HttpMessageHandler
{
    public const string Terms = "https://www.cms.gov/about-cms/web-policies-important-links/about-website/link-to-us";
    public const string AmbulancePage = "https://www.cms.gov/medicare/payment/fee-schedules/ambulance/ambulance-fee-schedule-public-use-files";
    public const string DrugPage = "https://www.cms.gov/medicare/payment/part-b-drugs/asp-pricing-files";
    public const string LabPage = "https://www.cms.gov/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files";
    public const string ZipPage = "https://www.cms.gov/medicare/payment/fee-schedules";

    private readonly Dictionary<string, Action> _before = [];
    private readonly Dictionary<string, (HttpStatusCode Status, string Type, byte[] Body)> _answers = [];

    public FakeCms() => Page(Terms, "<p>CMS.gov is a site of HHS. &nbsp;It is a public domain web site.</p>");

    public List<string> Requests { get; } = [];

    /// <summary>The files sent whole, rather than reported as unchanged.</summary>
    public int FilesSent { get; private set; }

    public void Page(string address, string main) =>
        _answers[address] = (HttpStatusCode.OK, "text/html", System.Text.Encoding.UTF8.GetBytes($"<html><body><main>{main}</main></body></html>"));

    /// <summary>A web page as it is, on a site whose pages have no main element.</summary>
    public void Whole(string address, string html) => _answers[address] = (HttpStatusCode.OK, "text/html", System.Text.Encoding.UTF8.GetBytes(html));

    /// <summary>A landing page that lists links, newest first.</summary>
    public void Links(string address, params (string Text, string Href)[] links) =>
        Page(address, string.Concat(links.Select(l => $"<ul><li><a href=\"{l.Href}\">{l.Text}</a></li></ul>")));

    /// <param name="path">A path on www.cms.gov, or a whole address on another host.</param>
    public void File(string path, byte[] content) =>
        _answers[path.StartsWith("https:", StringComparison.Ordinal) ? path : "https://www.cms.gov" + path] = (HttpStatusCode.OK, "application/zip", content);

    /// <summary>A plain text file, as the Census Bureau serves its relationship files.</summary>
    public void Text(string address, byte[] content) => _answers[address] = (HttpStatusCode.OK, "text/plain", content);

    /// <summary>A data catalog in JSON, as data.cms.gov serves its own.</summary>
    public void Json(string address, byte[] content) => _answers[address] = (HttpStatusCode.OK, "application/json", content);

    /// <summary>A comma-separated file, as data.cms.gov serves its releases.</summary>
    public void Csv(string address, byte[] content) => _answers[address] = (HttpStatusCode.OK, "text/csv", content);

    public void Pdf(string path, byte[] content) => _answers["https://www.cms.gov" + path] = (HttpStatusCode.OK, "application/pdf", content);

    /// <summary>Runs something just before an address answers, once.</summary>
    public void Before(string address, Action action) => _before[address] = action;

    public void Fail(string address, HttpStatusCode status) => _answers[address] = (status, "text/plain", []);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var address = request.RequestUri!.AbsoluteUri;
        Requests.Add(address);
        if (_before.Remove(address, out var action))
        {
            action();
        }

        var (status, type, body) = _answers.GetValueOrDefault(address, (HttpStatusCode.NotFound, "text/html", []));
        var etag = $"\"{Convert.ToHexStringLower(SHA256.HashData(body))}\"";
        if (type is "application/pdf" or "application/zip" && status == HttpStatusCode.OK)
        {
            if (request.Headers.TryGetValues("If-None-Match", out var known) && known.Contains(etag))
            {
                status = HttpStatusCode.NotModified;
                body = [];
            }
            else
            {
                FilesSent++;
            }
        }

        var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(body), RequestMessage = request };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
        response.Headers.ETag = new EntityTagHeaderValue(etag);
        return Task.FromResult(response);
    }
}

/// <summary>Ingestion with a pretend publisher, a pretend clock and a real database.</summary>
internal sealed class Bench : IAsyncDisposable
{
    private const string Role = "test_ingest";

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("breaking-b-test-");

    private readonly string[] _datasets;
    private readonly NpgsqlDataSource _restricted;

    private Bench(TestDatabase database, string[] datasets)
    {
        Database = database;
        _datasets = datasets;

        // Ingestion has only the rights its unit has in production (DB-06).
        _restricted = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(database.ConnectionString) { Options = $"-c role={Role}" });
        Ingestor = NewIngestor();
    }

    public FakeCms Cms { get; } = new();

    public InstantTime Time { get; } = new();

    public TestDatabase Database { get; }

    public Ingestor Ingestor { get; }

    /// <summary>Stands in for a full disk: a file where each folder of the archive would be made. Disposing of it frees the disk.</summary>
    public IDisposable FillDisk()
    {
        var blocks = Enumerable.Range(0, 256).Select(i => Path.Combine(_directory.FullName, $"{i:x2}")).Where(p => !Directory.Exists(p)).ToList();
        blocks.ForEach(p => File.WriteAllBytes(p, []));
        return new Freed(blocks);
    }

    private sealed class Freed(List<string> blocks) : IDisposable
    {
        public void Dispose() => blocks.ForEach(File.Delete);
    }

    public IEnumerable<string> Archived => _directory.EnumerateFiles("*", SearchOption.AllDirectories).Select(f => f.FullName);

    private static CancellationToken Cancel => Xunit.TestContext.Current.CancellationToken;

    /// <param name="datasets">The datasets to check; the others are paused.</param>
    public static async Task<Bench> CreateAsync(params string[] datasets)
    {
        var bench = new Bench(await TestDatabase.CreateMigratedAsync(), datasets);
        await bench.ExecuteAsync($"""
            DO $$ BEGIN CREATE ROLE {Role} IN ROLE app_reader, ingestion_writer, ops_reader;
            EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL; END $$
            """);
        // This year only, so earlier ones are there for a test to ask for; a test of the window sets it.
        await bench.SetAsync(new IngestionSettings { YearsBack = 0 });
        return bench;
    }

    public Ingestor NewIngestor() =>
        new(_restricted, new Downloader(new HttpClient(Cms, disposeHandler: false), Sources.Definitions.Hosts, Time), new FileArchive(_directory.FullName), Time);

    /// <summary>A day later, checks again.</summary>
    public async Task CheckAsync()
    {
        Time.Advance(TimeSpan.FromDays(1));
        await Ingestor.CheckAsync(Cancel);
    }

    public async Task SetAsync(IngestionSettings settings)
    {
        await using var connection = await Database.Source.OpenConnectionAsync(Cancel);
        var datasets = Sources.Definitions.BuiltIn.ToDictionary(
            d => d.Dataset, d => (settings.Datasets.GetValueOrDefault(d.Dataset) ?? new DatasetSettings()) with { Paused = !_datasets.Contains(d.Dataset) });
        await Settings.SaveAsync(connection, IngestionSettings.Key, settings with { Datasets = datasets }, "admin");
    }

    public async Task<string?> CommandAsync(string action, string release, string? sha256 = null, int revision = 1, Func<Task>? before = null)
    {
        var id = await QueryAsync<Guid>(
            """
            INSERT INTO ops.release_command (release_id, action, requested_by, sha256, reviewed_event)
            SELECT id, @action, 'admin', @sha256, (SELECT max(e.id) FROM release.release_event e WHERE e.release_id = r.id AND @sha256 IS NOT NULL)
            FROM release.release r WHERE name = @release AND revision = @revision RETURNING id
            """,
            new { action, release, sha256, revision });
        await (before?.Invoke() ?? Task.CompletedTask);
        await Ingestor.RunCommandsAsync(Cancel);
        return await QueryAsync<string?>("SELECT detail FROM release.command_outcome WHERE command_id = @id", new { id });
    }

    /// <summary>Supplies a file for a held release as an Admin does (ING-21), and runs the queue.</summary>
    public async Task<string?> ImportAsync(string release, byte[] content, string fileName = "supplied.zip")
    {
        await using var connection = await Database.Source.OpenConnectionAsync(Cancel);
        var id = await connection.QuerySingleAsync<Guid>("SELECT id FROM release.release WHERE name = @release AND revision = 1", new { release });
        var command = await Admin.Releases.ImportAsync(
            connection,
            "admin",
            id,
            fileName,
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content)),
            new MemoryStream(content),
            (await Storage.DefinitionStore.ActiveAsync(connection)).Where(a => a.Definition.Terms.LevelOne == Sources.LevelOneContent.Absent)
                .Select(a => a.Definition.Dataset).ToHashSet(StringComparer.Ordinal),
            DateOnly.FromDateTime(DateTime.UtcNow));
        await Ingestor.RunCommandsAsync(Cancel);
        return await connection.QuerySingleOrDefaultAsync<string?>("SELECT detail FROM release.command_outcome WHERE command_id = @command", new { command });
    }

    /// <summary>Tries a waiting definition on a release as an Admin does (ING-17), runs the queue, and returns the outcome.</summary>
    public async Task<(bool Passed, string Detail)> TrialAsync(NpgsqlConnection connection, Guid definition, string release)
    {
        var id = await QueryAsync<Guid>("SELECT id FROM release.release WHERE name = @release AND revision = 1", new { release });
        var command = await Storage.DefinitionStore.TrialAsync(connection, definition, id, "admin");
        await Ingestor.RunCommandsAsync(Cancel);
        return await QueryAsync<(bool, string)>("SELECT succeeded, detail FROM release.command_outcome WHERE command_id = @command", new { command });
    }

    /// <summary>Approves the release's file as it stands.</summary>
    /// <param name="before">What happens between the approval and the run that carries it out.</param>
    public async Task<string?> ApproveAsync(string release, Func<Task>? before = null) =>
        await CommandAsync("approve", release, await QueryAsync<string>(
            "SELECT a.sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id WHERE r.name = @release", new { release }), before: before);

    /// <summary>Puts an Admin's edit of a source definition in use.</summary>
    public async Task EditAsync(string dataset, string from, string to, int? version = null)
    {
        var yaml = Repository.Source(dataset);
        var current = System.Text.RegularExpressions.Regex.Match(yaml, @"^version: (\d+)$", System.Text.RegularExpressions.RegexOptions.Multiline).Groups[1].Value;
        Xunit.Assert.Contains(from, yaml, StringComparison.Ordinal);
        await using var connection = await Database.Source.OpenConnectionAsync(Cancel);
        var edit = await Storage.DefinitionStore.SaveEditAsync(
            connection, yaml.Replace($"version: {current}\n", $"version: {version ?? (int.Parse(current, System.Globalization.CultureInfo.InvariantCulture) + 1)}\n", StringComparison.Ordinal).Replace(from, to, StringComparison.Ordinal), "admin");
        await Storage.DefinitionStore.ApproveAsync(connection, edit, "admin");
    }

    /// <summary>Makes the next publication or rollback lose its connection to the database.</summary>
    public Task LoseConnectionAsync() =>
        ExecuteAsync(
            """
            CREATE SEQUENCE public.bundles;
            CREATE FUNCTION public.lose_connection() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$ BEGIN
              IF nextval('public.bundles') = 1 THEN PERFORM pg_terminate_backend(pg_backend_pid()); END IF;
              RETURN NEW;
            END $$;
            CREATE TRIGGER lose_connection BEFORE INSERT ON release.bundle FOR EACH ROW EXECUTE FUNCTION public.lose_connection();
            """);

    /// <summary>The amounts the current bundle has for a code and date of service.</summary>
    public Task<IReadOnlyList<decimal>> PricesAsync(string table, string amount, string code, string date) =>
        ListAsync<decimal>(
            $"""
            SELECT p.{amount} FROM ref.{table} p JOIN release.bundle_release b ON b.release_id = p.release_id
            WHERE bundle_id = (SELECT max(id) FROM release.bundle) AND b.serves @> '{date}'::date AND p.code = '{code}'
            """);

    public Task<string?> StatusAsync(string release, int revision = 1) =>
        QueryAsync<string?>(
            "SELECT concat_ws(' ', status, held_reason) FROM release.release WHERE name = @release AND revision = @revision", new { release, revision });

    public async Task<T> QueryAsync<T>(string sql, object? values = null)
    {
        await using var connection = await Database.Source.OpenConnectionAsync(Cancel);
        return (await connection.QuerySingleOrDefaultAsync<T>(sql, values))!;
    }

    public async Task ExecuteAsync(string sql, object? values = null)
    {
        await using var connection = await Database.Source.OpenConnectionAsync(Cancel);
        await connection.ExecuteAsync(sql, values);
    }

    public async Task<IReadOnlyList<T>> ListAsync<T>(string sql)
    {
        await using var connection = await Database.Source.OpenConnectionAsync(Cancel);
        return [.. await connection.QueryAsync<T>(sql)];
    }

    /// <summary>The names of the releases in use.</summary>
    public Task<IReadOnlyList<string>> InUseAsync() =>
        ListAsync<string>(
            """
            SELECT r.name || CASE WHEN revision > 1 THEN ' #' || revision ELSE '' END FROM release.bundle_release b JOIN release.release r ON r.id = b.release_id
            WHERE bundle_id = (SELECT max(id) FROM release.bundle) ORDER BY r.id
            """);

    public Task<IReadOnlyList<string>> NoticesAsync() => ListAsync<string>("SELECT message FROM release.notice WHERE resolved_at IS NULL ORDER BY id");

    public async ValueTask DisposeAsync()
    {
        await _restricted.DisposeAsync();
        await Database.DisposeAsync();
        _directory.Delete(recursive: true);
    }
}
