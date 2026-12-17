using BreakingB.Admin;
using Dapper;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// CMS's taxonomy crosswalk under Breaking B's NUCC notice (EDI-01, ADR 0047): nothing is listed or downloaded until an
/// Admin confirms the notice, withdrawing it removes the rows and archived files, and confirming it again loads them again.
/// Every taxonomy code is made up.
/// </summary>
public sealed class TaxonomyLicenseTests : IAsyncLifetime
{
    private const string File = "https://data.cms.gov/sites/default/files/2026-08/a/Crosswalk_August_2026.csv";
    private const string Name = "Medicare provider taxonomy crosswalk 2026-08";
    private const string Later = "https://data.cms.gov/sites/default/files/2026-11/a/Crosswalk_November_2026.csv";
    private const string LaterName = "Medicare provider taxonomy crosswalk 2026-11";

    private Bench _bench = null!;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("provider-taxonomy");
        _bench.Cms.Json(ProviderTaxonomySourceTests.Catalog, ProviderTaxonomySourceTests.CatalogOf(
            ProviderTaxonomySourceTests.Entry("Medicare Provider and Supplier Taxonomy Crosswalk : 2026-08-01", "2026-08-24", ProviderTaxonomySourceTests.Csv("2026-08/a/Crosswalk_August_2026.csv"))));
        _bench.Cms.Csv(File, Crosswalk(400));
        _bench.Cms.Csv(Later, Crosswalk(410));
    }

    private static byte[] Crosswalk(int rows) =>
        System.Text.Encoding.UTF8.GetBytes(
            ProviderTaxonomySourceTests.Header + "\r\n" + string.Concat(Enumerable.Range(1, rows).Select(i => $"50,Nurse Practitioner,SYN-NP-{i},Synthetic\r\n")));

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "EDI-01")]
    public async Task The_crosswalk_loads_only_while_the_NUCC_notice_is_confirmed()
    {
        var cancel = TestContext.Current.CancellationToken;
        const string Rows = "SELECT count(*) FROM ref.provider_taxonomy";

        // Not confirmed: the catalog is not even read.
        await _bench.CheckAsync();
        Assert.Equal(0, await _bench.QueryAsync<long>("SELECT count(*) FROM release.release"));
        Assert.DoesNotContain(ProviderTaxonomySourceTests.Catalog, _bench.Cms.Requests);

        // Confirmed on the checklist: loaded at once.
        await ConfirmAsync();
        await _bench.Ingestor.CheckLicensedAsync(cancel);
        Assert.Equal("published", await _bench.StatusAsync(Name));
        Assert.Equal(400, await _bench.QueryAsync<long>(Rows));
        var sha = await _bench.QueryAsync<string>("SELECT a.sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id WHERE r.name = @Name", new { Name });
        Assert.Contains(_bench.Archived, f => f.EndsWith(sha, StringComparison.Ordinal));

        // Withdrawn: the rows and the archived file go.
        await _bench.ExecuteAsync(
            """
            UPDATE ops.license_acceptance SET withdrawn_at = now() WHERE license = 'nucc';
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'taxonomy');
            """);
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(cancel));
        Assert.Equal(0, await _bench.QueryAsync<long>(Rows));
        Assert.DoesNotContain(_bench.Archived, f => f.EndsWith(sha, StringComparison.Ordinal));
        Assert.Equal("Deleted 400 taxonomy rows and 1 archived files.", await _bench.QueryAsync<string>(
            "SELECT o.detail FROM release.cpt_removal_outcome o JOIN ops.cpt_removal r ON r.id = o.removal_id WHERE r.scope = 'taxonomy'"));

        // Confirmed again: downloaded and loaded again.
        await ConfirmAsync();
        await _bench.Ingestor.CheckLicensedAsync(cancel);
        Assert.Equal("published", await _bench.StatusAsync(Name, revision: 2));
        Assert.Equal(400, await _bench.QueryAsync<long>(
            "SELECT count(*) FROM ref.provider_taxonomy WHERE release_id IN (SELECT id FROM release.active_releases())"));
    }

    [Fact]
    [Trait("Req", "EDI-01")]
    public async Task A_removal_asked_for_before_the_notice_is_confirmed_again_removes_nothing()
    {
        await ConfirmAsync();
        await _bench.CheckAsync();
        await _bench.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'taxonomy')");
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(TestContext.Current.CancellationToken));
        Assert.Equal(400, await _bench.QueryAsync<long>("SELECT count(*) FROM ref.provider_taxonomy"));
        Assert.Equal("The NUCC notice was confirmed again; nothing was removed.", await _bench.QueryAsync<string>("SELECT detail FROM release.cpt_removal_outcome"));
    }

    [Fact]
    [Trait("Req", "EDI-01")]
    public async Task Confirming_the_notice_again_loads_every_crosswalk_again()
    {
        var cancel = TestContext.Current.CancellationToken;
        await ConfirmAsync();
        await _bench.CheckAsync();

        // A newer crosswalk, listed by a later check, takes over the dates on from its month.
        _bench.Cms.Json(ProviderTaxonomySourceTests.Catalog, ProviderTaxonomySourceTests.CatalogOf(
            ProviderTaxonomySourceTests.Entry("Medicare Provider and Supplier Taxonomy Crosswalk : 2026-11-01", "2026-11-20", ProviderTaxonomySourceTests.Csv("2026-11/a/Crosswalk_November_2026.csv")),
            ProviderTaxonomySourceTests.Entry("Medicare Provider and Supplier Taxonomy Crosswalk : 2026-08-01", "2026-08-24", ProviderTaxonomySourceTests.Csv("2026-08/a/Crosswalk_August_2026.csv"))));
        await _bench.CheckAsync();
        Assert.Equal([Name, LaterName], (await _bench.InUseAsync()).Order(StringComparer.Ordinal));

        await _bench.ExecuteAsync(
            """
            UPDATE ops.license_acceptance SET withdrawn_at = now() WHERE license = 'nucc';
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'taxonomy');
            """);
        Assert.True(await _bench.Ingestor.RemoveCptContentAsync(cancel));
        Assert.Equal("Deleted 810 taxonomy rows and 2 archived files.", await _bench.QueryAsync<string>(
            "SELECT o.detail FROM release.cpt_removal_outcome o JOIN ops.cpt_removal r ON r.id = o.removal_id WHERE r.scope = 'taxonomy'"));

        // The same files read again correct nothing, so the older one is not held for the newer one's dates.
        await ConfirmAsync();
        await _bench.Ingestor.CheckLicensedAsync(cancel);
        Assert.Equal("published", await _bench.StatusAsync(Name, revision: 2));
        Assert.Equal("published", await _bench.StatusAsync(LaterName, revision: 2));
        Assert.Equal(810, await _bench.QueryAsync<long>(
            "SELECT count(*) FROM ref.provider_taxonomy WHERE release_id IN (SELECT id FROM release.active_releases())"));
    }

    [Fact]
    [Trait("Req", "EDI-01")]
    public async Task A_notice_withdrawn_while_the_file_is_read_publishes_nothing()
    {
        await ConfirmAsync();
        _bench.Cms.Before(File, () =>
        {
            using var connection = _bench.Database.Source.OpenConnection();
            connection.Execute("UPDATE ops.license_acceptance SET withdrawn_at = now() WHERE license = 'nucc'");
        });
        await _bench.CheckAsync();
        Assert.Equal("held license", await _bench.StatusAsync(Name));
        Assert.Equal(0, await _bench.QueryAsync<long>("SELECT count(*) FROM ref.provider_taxonomy"));
    }

    // As the checklist does: the acceptance and a request to check the datasets it changes.
    private Task ConfirmAsync() =>
        _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('nucc', 'use', @Sha256, 'x', 'admin');
            INSERT INTO ops.cpt_removal (requested_by, scope) VALUES ('admin', 'licenses');
            """,
            new { TaxonomyNotice.Sha256 });
}
