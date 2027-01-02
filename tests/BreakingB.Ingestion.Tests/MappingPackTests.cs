using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using BreakingB.Database.Tests;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Releases;
using BreakingB.Ingestion.Sources;
using BreakingB.Ingestion.Storage;
using Dapper;
using Xunit;

namespace BreakingB.Ingestion.Tests;

[Trait("Req", "ING-15")]
public sealed class MappingPackTests
{
    private const string Manifest = "version: 3\nfromApplication: 0.1\nbeforeApplication: 1.0\n";
    private const string PackAddress = "https://github.com/perspectivism/breaking-b/releases/latest/download/mapping-pack.zip";
    private static readonly Version App = new(0, 5);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string Newer { get; } = Repository.Source("ambulance").Replace("version: 2", "version: 3", StringComparison.Ordinal);

    [Fact]
    public void Altered_pack_is_refused() => Refused("checksum", Pack(Manifest, Newer), new string('0', 64));

    [Theory]
    [InlineData("0.0.9")]
    [InlineData("1.0")]
    public void Pack_for_other_versions_is_refused(string app) => Refused("is for versions from 0.1 to below 1.0", Pack(Manifest, Newer), app: Version.Parse(app));

    [Theory]
    [InlineData("version: 3\n")]
    [InlineData("version: 3\nfromApplication: soon\nbeforeApplication: 1.0\n")]
    [InlineData("")]
    public void Pack_with_a_bad_manifest_is_refused(string manifest) => Refused(string.Empty, Pack(manifest, Newer));

    [Theory]
    [InlineData("table: rate_ambulance", "table: pg_authid")]
    [InlineData("      urban:", "      \"urban; DROP TABLE x\":")]
    [InlineData("type: code", "type: text")]
    [InlineData("type: money }", "type: text }")]
    public void Definition_that_reaches_beyond_its_table_is_refused(string from, string to) =>
        Refused(string.Empty, Pack(Manifest, Newer.Replace(from, to, StringComparison.Ordinal)));

    [Fact]
    public void Pack_that_expands_too_far_is_refused() => Refused("too large", Pack(Manifest + new string('#', 5 * 1024 * 1024), Newer));

    [Fact]
    [Trait("Req", "CI-04")]
    public void The_pack_a_release_attaches_is_accepted_by_this_version()
    {
        // The layout scripts/build/mapping-pack.sh writes: data/mapping-pack/pack.yaml and every data/sources definition.
        using var content = new MemoryStream();
        using (var zip = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntryFromFile(Path.Combine(Repository.Root, "data", "mapping-pack", "pack.yaml"), "pack.yaml");
            foreach (var file in Directory.GetFiles(Path.Combine(Repository.Root, "data", "sources"), "*.yaml"))
            {
                zip.CreateEntryFromFile(file, "sources/" + Path.GetFileName(file));
            }
        }

        var bytes = content.ToArray();
        // It is this version's own, so none of it is newer.
        Assert.Empty(MappingPack.Read(bytes, Sha(bytes), typeof(MappingPack).Assembly.GetName().Version!).Sources);
    }

    [Fact]
    public void Pack_that_is_not_an_archive_is_refused() => Refused(string.Empty, "nonsense"u8.ToArray());

    [Fact]
    [Trait("Req", "ING-07")]
    public async Task Newer_definitions_wait_for_approval()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        var pack = Read(Pack(Manifest, Newer));
        Assert.Equal(1, await DefinitionStore.SavePackAsync(connection, pack, apply: false));
        Assert.Equal(0, await DefinitionStore.SavePackAsync(connection, pack, apply: false));
        Assert.Equal(2, await VersionInUseAsync(connection));
        Assert.Equal(["Mapping pack 3 is ready to approve."], await connection.QueryAsync<string>("SELECT message FROM release.notice"));

        await DefinitionStore.ApproveAsync(connection, await connection.QuerySingleAsync<Guid>("SELECT id FROM ops.definition_version"), "admin");
        Assert.Equal(3, await VersionInUseAsync(connection));
    }

    [Fact]
    [Trait("Req", "ING-07")]
    public async Task Admin_can_let_packs_apply_themselves()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        // The pack may have been waiting already.
        await DefinitionStore.SavePackAsync(connection, Read(Pack(Manifest, Newer)), apply: false);
        await DefinitionStore.SavePackAsync(connection, Read(Pack(Manifest, Newer)), apply: true);
        Assert.Equal(3, await VersionInUseAsync(connection));
    }

    [Fact]
    public async Task Definitions_no_newer_than_those_in_use_are_ignored()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        Assert.Equal(0, await DefinitionStore.SavePackAsync(connection, Read(Pack(Manifest, Repository.Source("ambulance"))), apply: true));
    }

    // The newest pack published is the last release's, so an application built since has newer definitions, for tables that
    // pack does not know: it is left alone without a word, and a warning an earlier version gave of it goes away.
    [Fact]
    public async Task A_pack_older_than_the_application_is_no_problem()
    {
        await using var database = await TestDatabase.CreateMigratedAsync();
        await using var connection = await database.Source.OpenConnectionAsync(Cancel);
        await connection.ExecuteAsync(
            "INSERT INTO release.notice (kind, message) VALUES ('mapping_pack', 'The newest mapping pack cannot be used: ioce_code.ct_scan is not mapped.'), ('mapping_pack', 'Mapping pack 3 is ready to approve.')");
        var older = Repository.Source("ioce").Replace("version: 3", "version: 1", StringComparison.Ordinal);
        older = older.Replace("      ct_scan:", "      column_since_removed:", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => SourceDefinition.Read(older));
        var site = new Site();
        Publish(site, Files.Zip(("pack.yaml", Encoding.UTF8.GetBytes(Manifest)), ("sources/ioce.yaml", Encoding.UTF8.GetBytes(older)), ("sources/ambulance.yaml", Encoding.UTF8.GetBytes(Newer))));

        await CheckAsync(database, site);
        Assert.Equal(["Mapping pack 3 is ready to approve."], await OpenAsync(connection));
        Assert.Equal(["ambulance"], await connection.QueryAsync<string>("SELECT dataset_id FROM ops.definition_version"));

        // One that is newer and wrong still says so, once, and until it reads.
        Publish(site, Pack(Manifest, Newer.Replace("type: money }", "type: text }", StringComparison.Ordinal)));
        await CheckAsync(database, site);
        await CheckAsync(database, site);
        Assert.StartsWith("Breaking B could not use an update to how it reads Medicare's files", Assert.Single(await OpenAsync(connection)), StringComparison.Ordinal);
        site.Files.Clear();
        await CheckAsync(database, site);
        Assert.Empty(await OpenAsync(connection));
    }

    private static async Task CheckAsync(TestDatabase database, Site site)
    {
        var time = new InstantTime();
        await new Ingestor(database.Source, new Downloader(new HttpClient(site, disposeHandler: false), Definitions.Hosts, time), new FileArchive(Path.GetTempPath()), time)
            .CheckMappingPackAsync(new Downloader(new HttpClient(site, disposeHandler: false), MappingPack.Hosts, time), App, Cancel);
    }

    private static Task<IEnumerable<string>> OpenAsync(Npgsql.NpgsqlConnection connection) =>
        connection.QueryAsync<string>("SELECT message FROM release.notice WHERE resolved_at IS NULL ORDER BY id");

    private static void Publish(Site site, byte[] pack)
    {
        site.Files[PackAddress] = pack;
        site.Files[PackAddress + ".sha256"] = Encoding.ASCII.GetBytes($"{Sha(pack)}  mapping-pack.zip\n");
    }

    [Fact]
    public async Task Newest_pack_is_fetched_and_a_missing_one_is_no_error()
    {
        var site = new Site();
        Assert.Null(await FetchAsync(site));
        var pack = Pack(Manifest, Newer);
        Publish(site, pack);
        Assert.Equal(3, (await FetchAsync(site))!.Version);
    }

    private static Task<MappingPack?> FetchAsync(Site site) =>
        MappingPack.FetchAsync(new Downloader(new HttpClient(site), MappingPack.Hosts, new InstantTime()), App, Cancel);

    private static async Task<int> VersionInUseAsync(Npgsql.NpgsqlConnection connection) =>
        (await DefinitionStore.ActiveAsync(connection)).Single(a => a.Definition.Dataset == "ambulance").Definition.Version;

    private static byte[] Pack(string manifest, string definition) =>
        Files.Zip(("pack.yaml", Encoding.UTF8.GetBytes(manifest)), ("sources/ambulance.yaml", Encoding.UTF8.GetBytes(definition)));

    private static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static MappingPack Read(byte[] content) => MappingPack.Read(content, Sha(content), App);

    private static void Refused(string because, byte[] content, string? sha256 = null, Version? app = null) =>
        Assert.Contains(
            because, Assert.Throws<InvalidDataException>(() => MappingPack.Read(content, sha256 ?? Sha(content), app ?? App)).Message, StringComparison.Ordinal);

    private sealed class Site : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Files.TryGetValue(request.RequestUri!.AbsoluteUri, out var content)
                ? new HttpResponseMessage { Content = new ByteArrayContent(content), RequestMessage = request }
                : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) { RequestMessage = request });
    }
}
