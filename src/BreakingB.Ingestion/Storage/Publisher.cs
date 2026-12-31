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

    /// <param name="content">The licensed content the rows hold, checked again under the lock a removal takes.</param>
    /// <param name="critical">Critical findings that wait for an Admin's decision: their notice is written with the release, so
    /// no published release lacks it.</param>
    public static async Task PublishAsync(
        ReleaseStore store, Release release, Artifact artifact, IReadOnlyList<(StagingTable Table, MappedFile File)> files, DateSpan dates, string actor,
        LicensedContent content, IReadOnlyList<CheckResult> critical)
    {
        var connection = store.Connection;
        await using var transaction = await connection.BeginTransactionAsync();
        await LockBundlesAsync(connection, transaction);

        // A license withdrawn while the file was read has had its removal run, or it waits on this lock: nothing it
        // covered is published after it (CPT-10, CPT-11, CPT-12). The release is held as unlicensed, and every check tries it again.
        if (!await connection.ExecuteScalarAsync<bool>(
            """
            SELECT (NOT @Dental OR (SELECT enabled FROM release.dental_content))
              AND (NOT @Taxonomy OR (SELECT enabled FROM release.taxonomy_content))
              AND (NOT @LevelOne OR (EXISTS (SELECT FROM ops.setting WHERE key = 'cpt' AND value->>'mode' IN ('download', 'upload'))
                AND EXISTS (SELECT FROM ops.license_acceptance WHERE license = 'ama' AND withdrawn_at IS NULL
                  AND (ends_on IS NULL OR ends_on >= (now() AT TIME ZONE 'UTC')::date))))
              AND (@TermsLicense::text IS NULL OR EXISTS (SELECT FROM ops.license_acceptance WHERE license = @TermsLicense AND withdrawn_at IS NULL
                AND (ends_on IS NULL OR ends_on >= (now() AT TIME ZONE 'UTC')::date)))
            """,
            content,
            transaction))
        {
            throw new HoldException(ReleaseStatus.Staged, HeldReason.License, "A license was withdrawn while the file was read. The next check reads it again.");
        }

        await connection.ExecuteAsync(
            "UPDATE release.artifact SET dental_published = @Dental, level_one_published = @LevelOne, level_one_descriptions = @LevelOneDescriptions, dental_rows = coalesce(@DentalRows, dental_rows) WHERE id = @Id",
            new { content.Dental, content.LevelOne, LevelOneDescriptions = content.LevelOne && files.Any(f => f.Table.Target.Table == "level_one_description"), content.DentalRows, artifact.Id },
            transaction);
        foreach (var (table, file) in files)
        {
            await table.PublishAsync(transaction, artifact.Id, file.Member, dates);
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
        await store.ResolveEarlierFindingsAsync(release, transaction);
        if (critical.Count > 0)
        {
            await store.NoticeFindingsAsync(release, transaction);
        }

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

/// <summary>The licensed content a release's rows hold, so publishing checks the licenses still cover it.</summary>
/// <param name="LevelOne">Its Level I rows were read from the original under a license (CPT-04).</param>
/// <param name="Dental">Its dental rows were kept under the ADA license (CPT-11).</param>
/// <param name="TermsLicense">The contractor dataset whose terms licensed its Level I rows (CPT-12), if any.</param>
/// <param name="DentalRows">How many dental rows the file has, when all of them were read; otherwise null.</param>
/// <param name="Taxonomy">The dataset needs the NUCC notice confirmed (ADR 0047).</param>
public sealed record LicensedContent(bool LevelOne, bool Dental, string? TermsLicense, int? DentalRows, bool Taxonomy = false);
