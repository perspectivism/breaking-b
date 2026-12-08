using System.Net;
using BreakingB.Admin;
using BreakingB.Catalog;
using Npgsql;
using Xunit;

namespace BreakingB.Ingestion.Tests;

[Trait("Req", "ING-23")]
public sealed class CatalogTests : IAsyncLifetime
{
    private const string Cy2025 = "CY 2025 File (ZIP)";
    private const string Cy2026 = "CY 2026 File (ZIP)";
    private static readonly DateOnly Today = new(2026, 12, 9);
    private static readonly LoadRights User = new(false, true, null);

    private Bench _bench = null!;
    private NpgsqlDataSource _api = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("ambulance");
        await _bench.ExecuteAsync("""
            DO $$ BEGIN CREATE ROLE test_api IN ROLE app_reader, ops_reader, ops_writer;
            EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL; END $$
            """);
        _api = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench.Database.ConnectionString) { Options = "-c role=test_api" });
        _bench.Cms.File("/files/zip/cy-2025-file.zip", Ambulance("$1,200.00"));
        _bench.Cms.File("/files/zip/cy-2026-file.zip", Ambulance("$1,234.50"));
        _bench.Cms.Links(FakeCms.AmbulancePage, (Cy2026, "/files/zip/cy-2026-file.zip"), (Cy2025, "/files/zip/cy-2025-file.zip"));
        await _bench.CheckAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _api.DisposeAsync();
        await _bench.DisposeAsync();
    }

    [Fact]
    public async Task Lists_what_is_loaded_and_what_could_be()
    {
        var catalog = await ReadAsync();
        Assert.Equal([(Cy2026, 2026, CatalogStatus.ReadyToPrice), (Cy2025, 2025, CatalogStatus.AvailableToLoad)], catalog.Releases.Select(r => (r.Name, r.Year, r.Status)));
        Assert.Equal([new ReadyDates("ambulance", new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1))], catalog.Ready);
        Assert.Equal([2027], catalog.NotPublishedYet("ambulance", Today));
        Assert.Equal(1, _bench.Cms.FilesSent);
    }

    [Fact]
    public async Task User_loads_a_release()
    {
        var ticket = Assert.Single(await RequestAsync(User, Cy2025));
        Assert.Equal((CatalogStatus.Loading, "discovered"), await StatusAsync(Cy2025));
        Assert.Null((await JobAsync(ticket)).Succeeded);

        await _bench.Ingestor.RunCommandsAsync(Cancel);
        Assert.True((await JobAsync(ticket)).Succeeded);
        Assert.Equal((CatalogStatus.ReadyToPrice, null), await StatusAsync(Cy2025));
        Assert.Equal([new ReadyDates("ambulance", new DateOnly(2025, 1, 1), new DateOnly(2027, 1, 1))], (await ReadAsync()).Ready);
        Assert.Equal("jane", await _bench.QueryAsync<string>("SELECT actor FROM ops.audit_entry WHERE action = 'request load'"));
    }

    [Fact]
    public async Task Two_requests_at_once_share_one_job()
    {
        var tickets = await Task.WhenAll(RequestAsync(User, Cy2025), RequestAsync(User, Cy2025));
        Assert.Single(tickets.Select(t => t[0].Job).Distinct());
        Assert.Equal([false, true], tickets.Select(t => t[0].Joined).Order());
        await _bench.Ingestor.RunCommandsAsync(Cancel);
        Assert.Equal(2, _bench.Cms.FilesSent);
        Assert.Equal(2, await _bench.QueryAsync<int>("SELECT count(*) FROM ops.audit_entry WHERE action = 'request load'"));
    }

    [Fact]
    public async Task Loaded_release_needs_no_job() => Assert.Equal((null, null), (await RequestAsync(User, Cy2026)).Select(t => (t.Job, t.Refusal)).Single());

    [Theory]
    [InlineData(false, null, LoadRefusal.NotPermitted)]
    [InlineData(true, 0, LoadRefusal.TooOld)]
    public async Task Load_beyond_the_users_permission_is_refused(bool mayLoad, int? yearsBack, LoadRefusal refusal)
    {
        Assert.Equal(refusal, Assert.Single(await RequestAsync(new LoadRights(false, mayLoad, yearsBack), Cy2025)).Refusal);
        Assert.Equal(0, await _bench.QueryAsync<int>("SELECT count(*) FROM ops.release_command"));
    }

    [Fact]
    public async Task Load_with_unverified_terms_is_refused()
    {
        await _bench.ExecuteAsync("UPDATE release.dataset SET may_retrieve = false");
        Assert.Equal(LoadRefusal.TermsUnverified, Assert.Single(await RequestAsync(User, Cy2025)).Refusal);
    }

    [Fact]
    public async Task Held_release_is_reported_to_the_requester_and_left_to_admins()
    {
        _bench.Cms.Fail("https://www.cms.gov/files/zip/cy-2025-file.zip", HttpStatusCode.NotFound);
        var ticket = Assert.Single(await RequestAsync(User, Cy2025));
        await _bench.Ingestor.RunCommandsAsync(Cancel);
        var job = await JobAsync(ticket);
        Assert.False(job.Succeeded);
        Assert.Contains("needs an Admin", job.Detail, StringComparison.Ordinal);
        Assert.Equal(CatalogStatus.NeedsAdminReview, (await StatusAsync(Cy2025)).Item1);
        Assert.Equal(LoadRefusal.NeedsAdminReview, Assert.Single(await RequestAsync(User, Cy2025)).Refusal);
    }

    [Fact]
    public async Task Year_with_one_good_release_and_one_bad_succeeds_in_part()
    {
        const string Bad = "CY 2025 File - Updated 02/01/2025 (ZIP)";
        _bench.Cms.Links(FakeCms.AmbulancePage, (Cy2026, "/files/zip/cy-2026-file.zip"), (Bad, "/files/zip/bad.zip"), (Cy2025, "/files/zip/cy-2025-file.zip"));
        await _bench.CheckAsync();
        var wanted = (await ReadAsync()).LoadYear("ambulance", 2025);
        Assert.Equal([Bad, Cy2025], wanted.Select(r => r.Name));
        var tickets = await RequestAsync(User, [.. wanted.Select(w => w.Name)]);
        await _bench.Ingestor.RunCommandsAsync(Cancel);

        Assert.Equal([false, true], (await StatusesAsync(tickets)).Select(j => j.Succeeded));
        var catalog = await ReadAsync();
        Assert.Contains(catalog.Ready, r => r.From == new DateOnly(2025, 1, 1));
        Assert.Equal([Bad], catalog.LoadYear("ambulance", 2025).Select(r => r.Name));
    }

    [Fact]
    public async Task Release_the_publisher_no_longer_lists_disappears_unless_loaded()
    {
        _bench.Cms.Links(FakeCms.AmbulancePage, ("CY 2027 File (ZIP)", "/files/zip/cy-2027-file.zip"));
        await _bench.CheckAsync();
        Assert.Equal(["CY 2027 File (ZIP)", Cy2026], (await ReadAsync()).Releases.Select(r => r.Name));
    }

    [Fact]
    [Trait("Req", "ADM-03")]
    public async Task Settings_decide_and_every_change_is_audited()
    {
        await _bench.SetAsync(new IngestionSettings { UserLoads = false });
        Assert.False(await _bench.QueryAsync<bool>("SELECT (value->>'userLoads')::boolean FROM ops.setting"));
        Assert.Equal("true", await _bench.QueryAsync<string>("SELECT old_value->>'userLoads' FROM ops.audit_entry WHERE action = 'change setting' ORDER BY id DESC LIMIT 1"));
        Assert.Null(new IngestionSettings().Problem());
        Assert.NotNull(new IngestionSettings { CheckEvery = TimeSpan.Zero }.Problem());
        Assert.NotNull(new IngestionSettings { YearsBack = -1 }.Problem());
        Assert.NotNull(new IngestionSettings { Bounds = new PublicationBounds { ExtremeRatio = 1 } }.Problem());
    }

    private static byte[] Ambulance(string urban) =>
        Files.Release(Files.AmbulanceMember, Files.Ambulance(Files.AmbulanceRow("A0428", urban), Files.AmbulanceRow("A0429")));

    private async Task<DataCatalog> ReadAsync()
    {
        await using var connection = await _api.OpenConnectionAsync(Cancel);
        return await DataCatalog.ReadAsync(connection);
    }

    private async Task<(CatalogStatus, string?)> StatusAsync(string name) =>
        (await ReadAsync()).Releases.Where(r => r.Name == name).Select(r => (r.Status, r.Stage)).Single();

    private async Task<IReadOnlyList<LoadTicket>> RequestAsync(LoadRights permission, params string[] names)
    {
        await using var connection = await _api.OpenConnectionAsync(Cancel);
        var releases = (await DataCatalog.ReadAsync(connection)).Releases;
        return await LoadRequests.AddAsync(connection, names.Select(n => releases.Single(r => r.Name == n).Id), "jane", permission, Today);
    }

    private async Task<LoadJob> JobAsync(LoadTicket ticket) => Assert.Single(await StatusesAsync([ticket]));

    private async Task<IReadOnlyList<LoadJob>> StatusesAsync(IReadOnlyList<LoadTicket> tickets)
    {
        await using var connection = await _api.OpenConnectionAsync(Cancel);
        return await LoadRequests.StatusAsync(connection, [.. tickets.Select(t => t.Job!.Value)]);
    }
}
