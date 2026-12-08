using BreakingB.Ingestion.Storage;
using Dapper;
using Npgsql;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>When a release goes into use, and since when it was known.</summary>
public sealed class PublicationTests : IAsyncLifetime
{
    private const string Cy2026 = "CY 2026 File (ZIP)";

    private Bench _bench = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("ambulance");
        _bench.Cms.Links(FakeCms.AmbulancePage, (Cy2026, "/files/zip/cy-2026-file.zip"));
        _bench.Cms.File("/files/zip/cy-2026-file.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance()));
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Theory]
    [Trait("Req", "ING-20")]
    [InlineData("  verifiedOn: 2026-12-08\n", "")]
    [InlineData("mayRetrieve: true", "mayRetrieve: false")]
    [InlineData("mayStore: true", "mayStore: false")]
    [InlineData("mayUse: true", "mayUse: false")]
    public async Task Nothing_is_retrieved_without_verified_terms_that_permit_it(string from, string to)
    {
        await _bench.EditAsync("ambulance", from, to);
        await _bench.CheckAsync();
        Assert.Equal("held terms", await _bench.StatusAsync(Cy2026));
        Assert.Equal(0, _bench.Cms.FilesSent);
    }

    [Theory]
    [Trait("Req", "ING-19")]
    [InlineData(null, "2026-12-08", "2026-12-09")] // First observed on December 9.
    [InlineData("2025-11-20", "2025-11-19", "2025-11-20")]
    public async Task Release_counts_from_the_publishers_date_or_else_its_first_retrieval(string? published, string before, string from)
    {
        await _bench.SetAsync(new Admin.IngestionSettings { AutoPublish = false });
        await _bench.CheckAsync();
        _bench.Time.Advance(TimeSpan.FromDays(30));
        Assert.Equal("Done.", await _bench.ApproveAsync(Cy2026));
        await _bench.ExecuteAsync("UPDATE release.release SET publisher_date = @published::date", new { published });
        Assert.Empty(await _bench.ListAsync<string>($"SELECT name FROM release.active_releases('{before}')"));
        Assert.Equal([Cy2026], await _bench.ListAsync<string>($"SELECT name FROM release.active_releases('{from}')"));
    }

    [Fact]
    [Trait("Req", "DB-04")]
    public async Task Publication_waits_for_another_and_announces_its_bundle()
    {
        await using var listener = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        string? announced = null;
        listener.Notification += (_, e) => announced = e.Payload;
        await listener.ExecuteAsync($"LISTEN {Publisher.Channel}");

        await using var other = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        await using var publication = await other.BeginTransactionAsync(Cancel);
        await other.ExecuteAsync("SELECT pg_advisory_xact_lock(@BundleLock)", new { Publisher.BundleLock }, publication);
        var check = _bench.CheckAsync();
        while (!await listener.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT FROM pg_locks l JOIN pg_database d ON d.oid = l.database WHERE d.datname = current_database() AND locktype = 'advisory' AND NOT granted)"))
        {
            Assert.False(check.IsCompleted);
            await Task.Delay(50, Cancel);
        }

        Assert.Empty(await _bench.InUseAsync());
        await publication.CommitAsync(Cancel);
        await check;
        await listener.ExecuteAsync("SELECT 1");
        Assert.Equal(await _bench.QueryAsync<string>("SELECT max(id)::text FROM release.bundle"), announced);
    }
}
