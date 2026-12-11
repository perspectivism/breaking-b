using BreakingB.Admin;
using BreakingB.Bulk.Data;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Releases;
using BreakingB.Ingestion.Sources;
using Dapper;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Preparing a restored database (OBS-06, docs/runbooks/restore.md): the steps <c>worker restore prepare</c> takes, in
/// its order and as the api login, then the ingest run that follows. A backup may bring back jobs their owners deleted
/// and CPT content since removed or withdrawn.
/// </summary>
public sealed class RestoreTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    [Fact]
    [Trait("Req", "OBS-06")]
    public async Task Preparing_a_restore_deletes_jobs_and_turns_off_and_removes_CPT_content()
    {
        var cancel = TestContext.Current.CancellationToken;
        var archive = Directory.CreateTempSubdirectory("breakingb-restore-");
        try
        {
            await using var connection = await api.Database.Source.OpenConnectionAsync(cancel);
            await connection.ExecuteAsync(
                """
                INSERT INTO job.job (owner, format, state, created_at, expires_at, upload_key)
                VALUES ('synthetic-owner', 'csv', 'complete', now(), now() + interval '1 day', decode(repeat('00', 32), 'hex'))
                """);
            await Settings.SaveAsync(connection, CptSettings.Key, new CptSettings { Mode = CptSettings.Download, Channels = new() { Web = true } }, "admin");
            var bundles = await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM release.bundle");

            using var client = new HttpClient();
            var ingestor = new Ingestor(api.Database.Source, new Downloader(client, Definitions.Hosts, TimeProvider.System), new FileArchive(archive.FullName), TimeProvider.System);
            // As the api's login: its roles, and no more.
            await connection.ExecuteAsync(
                """
                DO $$ BEGIN CREATE ROLE restore_api IN ROLE app_reader, ops_reader, ops_writer, jobs_writer, ledger_writer;
                EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL; END $$;
                SET ROLE restore_api
                """);
            Assert.Equal(1, await JobStore.DeleteAllAsync(connection));
            await CptActions.RemoveAllAsync(connection, "restore", DateOnly.FromDateTime(DateTime.UtcNow));
            await connection.ExecuteAsync("RESET ROLE");

            Assert.NotNull(await CptActions.PendingRemovalAsync(connection));
            Assert.True(await ingestor.RemoveCptContentAsync(cancel));

            Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM job.job"));
            Assert.Equal(new CptSettings(), (await CptState.ReadAsync(connection, DateOnly.FromDateTime(DateTime.UtcNow))).Settings);
            Assert.Null(await CptActions.PendingRemovalAsync(connection));
            Assert.Equal(bundles + 1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM release.bundle"));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.audit_entry WHERE actor = 'restore' AND action = 'remove all CPT content'"));
        }
        finally
        {
            archive.Delete(recursive: true);
        }
    }
}
