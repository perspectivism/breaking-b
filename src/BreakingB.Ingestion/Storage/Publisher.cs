using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Releases;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>Puts releases in use and takes them out, each time with a new pricing bundle (DB-04, ING-19).</summary>
internal static class Publisher
{
    /// <summary>The PostgreSQL notification sent with every new bundle.</summary>
    public const string Channel = "pricing_bundle";

    // Any constant works, as long as every version of the application uses the same one.
    internal const long BundleLock = 0x42_42_42_55_4E; // "BBBUN"

    public static async Task PublishAsync(
        ReleaseStore store, Release release, Artifact artifact, IReadOnlyList<(StagingTable Table, MappedFile File)> files, DateSpan dates, string actor)
    {
        var connection = store.Connection;
        await using var transaction = await connection.BeginTransactionAsync();
        await LockBundlesAsync(connection, transaction);
        foreach (var (table, file) in files)
        {
            await table.PublishAsync(transaction);
            await connection.ExecuteAsync(
                """
                INSERT INTO release.source_field (artifact_id, table_name, member, field, published_name, position, length)
                VALUES (@Id, @Table, @Member, @Field, @PublishedName, @Position, @Length)
                """,
                file.Positions.Select(p => new { artifact.Id, table.Target.Table, file.Member, p.Field, p.PublishedName, p.Position, p.Length }),
                transaction);
        }

        await connection.ExecuteAsync(
            """
            UPDATE release.release SET service_dates = daterange(@From, @Until), published_at = now(),
              first_observed_at = (SELECT min(retrieved_at) FROM release.artifact WHERE sha256 = @Sha256)
            WHERE id = @Id
            """,
            new { release.Id, dates.From, dates.Until, artifact.Sha256 },
            transaction);
        await store.MoveAsync(release.Id, ReleaseStatus.Published, "published", actor, transaction);
        await AddBundleAsync(connection, transaction, $"published {release.DatasetId}: {release.Name}");
        await transaction.CommitAsync();
    }

    /// <summary>Takes a release out of use. Its rows stay; older releases serve its dates again.</summary>
    public static async Task RollBackAsync(ReleaseStore store, Release release, string actor)
    {
        await using var transaction = await store.Connection.BeginTransactionAsync();
        await LockBundlesAsync(store.Connection, transaction);
        await store.MoveAsync(release.Id, ReleaseStatus.RolledBack, "rolled back", actor, transaction);
        await AddBundleAsync(store.Connection, transaction, $"rolled back {release.DatasetId}: {release.Name}");
        await transaction.CommitAsync();
    }

    // Two datasets can publish at once; each bundle must hold the other's release.
    internal static Task<int> LockBundlesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction) =>
        connection.ExecuteAsync("SELECT pg_advisory_xact_lock(@BundleLock)", new { BundleLock }, transaction);

    internal static Task<int> AddBundleAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string cause) =>
        connection.ExecuteAsync(
            """
            WITH bundle AS (INSERT INTO release.bundle (cause) VALUES (@cause) RETURNING id),
            members AS (INSERT INTO release.bundle_release (bundle_id, release_id, serves) SELECT bundle.id, r.id, r.serves FROM bundle, release.active_releases() r)
            SELECT pg_notify(@Channel, id::text) FROM bundle
            """,
            new { cause, Channel },
            transaction);
}
