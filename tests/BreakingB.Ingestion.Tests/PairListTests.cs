using System.Globalization;
using BreakingB.Database.Tests;
using BreakingB.Engine;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Storage;
using BreakingB.Pricing;
using Dapper;
using Npgsql;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// Coding edit pairs read into memory while others change them (ADR 0086). Codes are HCPCS Level II; the edits are made up.
/// </summary>
[Trait("Req", "ENG-08")]
public sealed class PairListTests : IAsyncLifetime
{
    private static readonly DateOnly October = new(2026, 10, 1);

    private TestDatabase _database = null!;
    private NpgsqlConnection _writer = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await TestDatabase.CreateMigratedAsync();
        _writer = await _database.Source.OpenConnectionAsync(Cancel);
        await _writer.ExecuteAsync(
            """
            INSERT INTO release.dataset (id, title) VALUES ('ncci-ptp-practitioner', 'Synthetic');
            INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license) VALUES ('x', '2026-12-08', 'x', true, true, true, true, false);
            """);
    }

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        await _database.DisposeAsync();
    }

    // Every quarter has dates no quarter before it had, so what the pairs share is read with the pairs.
    [Fact]
    public async Task A_quarter_published_while_the_pairs_are_read_is_in_the_next_read()
    {
        await PublishAsync(October, "G0001");
        var bundle = await BundleAsync();

        // The writer holds the pairs, so the reader waits once it has read everything before them.
        await using var publishing = await _writer.BeginTransactionAsync(Cancel);
        await _writer.ExecuteAsync("LOCK TABLE ref.edit_ptp_pair IN ACCESS EXCLUSIVE MODE", transaction: publishing);
        var read = Task.Run(() => ReadAsync(bundle), Cancel);
        await using var watcher = await _database.Source.OpenConnectionAsync(Cancel);
        while (!read.IsCompleted && !await watcher.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database())"))
        {
            await Task.Delay(20, Cancel);
        }

        Assert.False(read.IsCompleted);
        var january = October.AddMonths(3);
        await PublishAsync(january, "G0002", publishing);
        await publishing.CommitAsync(Cancel);

        var first = await read;
        Assert.NotNull(Find(first, "G0001", October));
        var next = await ReadAsync(await BundleAsync());
        Assert.Equal((true, true, false), (Find(next, "G0001", October) is not null, Find(next, "G0002", january) is not null, Find(next, "G0001", january) is not null));
    }

    // A licensed original whose filtered copy could not be made has none, and its rows go like any other's (CPT-06).
    [Fact]
    [Trait("Req", "CPT-06")]
    public async Task Removed_rows_leave_memory_when_the_file_has_no_filtered_copy()
    {
        await PublishAsync(October, "G0001");
        await _writer.ExecuteAsync("UPDATE release.artifact SET level_one_published = true, unfiltered_licensed = true");
        var bundle = await BundleAsync();
        var before = await ReadAsync(bundle);
        Assert.NotNull(Find(before, "G0001", October));

        await _writer.ExecuteAsync("DELETE FROM ref.edit_ptp_pair; UPDATE release.artifact SET level_one_published = false");
        Assert.Null(Find(await ReadAsync(bundle), "G0001", October));
        GC.KeepAlive(before);
    }

    private static PairEdit? Find(Snapshot data, string one, DateOnly day) => data.PractitionerPairs.On(day)!.Data.Find(one, "J0001", day);

    private async Task<Snapshot> ReadAsync(long bundle)
    {
        await using var reader = await _database.Source.OpenConnectionAsync(Cancel);
        return await PricingData.ReadAsync(reader, bundle);
    }

    private Task<long> BundleAsync() => _writer.QuerySingleAsync<long>(
        """
        WITH bundle AS (INSERT INTO release.bundle (cause) VALUES ('test') RETURNING id),
        members AS (INSERT INTO release.bundle_release (bundle_id, release_id, serves) SELECT bundle.id, r.id, r.service_dates::datemultirange FROM bundle, release.release r)
        SELECT id FROM bundle
        """);

    // One quarter with one pair, in effect from its first day.
    private async Task PublishAsync(DateOnly from, string one, NpgsqlTransaction? within = null)
    {
        await using var own = within is null ? await _writer.BeginTransactionAsync(Cancel) : null;
        var transaction = within ?? own!;
        var (release, artifact, until) = (Guid.CreateVersion7(), Guid.CreateVersion7(), from.AddMonths(3));
        var whole = from.ToString("'Synthetic' yyyy-MM", CultureInfo.InvariantCulture);
        await _writer.ExecuteAsync(
            """
            INSERT INTO release.release (id, dataset_id, name, part_of, year, landing_url, link, status, service_dates, published_at, first_observed_at)
              VALUES (@release, 'ncci-ptp-practitioner', @whole || ' part 1', @whole, 2026, 'https://www.cms.gov/x', 'https://www.cms.gov/' || @whole, 'published', daterange(@from, @until), now(), now());
            INSERT INTO release.artifact (id, release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
              SELECT @artifact, @release, 'x.zip', 'https://www.cms.gov/x', 'https://www.cms.gov/' || @whole, md5(@whole) || md5(@whole), 10, 'download', t.id, now() FROM release.terms t;
            """,
            new { release, artifact, whole, from, until },
            transaction);
        var staging = await StagingTable.CreateAsync(_writer, LoadTarget.Find("edit_ptp"), release);
        await _writer.ExecuteAsync(
            $"""
            INSERT INTO {staging.Name} (release_id, service_dates, column_one, column_two, effective, modifier_indicator, rationale, not_applicable, artifact_id, source_member, source_row)
            VALUES (@release, daterange(@from, @until), @one, 'J0001', @from, '1', 'Synthetic', ARRAY['deletion'], @artifact, 'x.TXT', 7)
            """,
            new { release, artifact, one, from, until },
            transaction);
        await staging.IndexAsync();
        await staging.PublishAsync(transaction, artifact, "x.TXT", new DateSpan(from, until));
        if (own is not null)
        {
            await own.CommitAsync(Cancel);
        }
    }
}
