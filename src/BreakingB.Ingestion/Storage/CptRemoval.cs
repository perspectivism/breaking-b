using BreakingB.Ingestion.Releases;
using BreakingB.Ingestion.Sources;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>
/// Carries out an Admin's removal of all CPT content (CPT-06), the part ingestion owns: Level I rows in every reference
/// table, and the archived originals beside a filtered copy, kept while a license covered them, whose filtered copies and
/// checksums stay. A new pricing bundle makes every API instance reload its snapshot without them. Uploaded descriptions
/// were deleted when it was asked. Document passages that may hold Level I content, kept with their text while CPT content
/// was, lose it and their embeddings (DOC-02).
/// </summary>
internal static class CptRemoval
{
    public static async Task<bool> RunAsync(NpgsqlConnection connection, FileArchive archive, CancellationToken cancellationToken)
    {
        var pending = (await connection.QueryAsync<Guid>(
            "SELECT id FROM ops.cpt_removal r WHERE scope = 'cpt' AND NOT EXISTS (SELECT FROM release.cpt_removal_outcome o WHERE o.removal_id = r.id) ORDER BY requested_at")).ToList();
        if (pending.Count == 0)
        {
            return false;
        }

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await Publisher.LockBundlesAsync(connection, transaction);

        // Every code and modifier column, as loading drops a row with a Level I value in any of them.
        var rows = 0;
        foreach (var (table, column, _) in LoadTarget.CodeColumns)
        {
            rows += await connection.ExecuteAsync($"DELETE FROM {Stored(table)} WHERE {Quote(column)} ~ '^[0-9]'", transaction: transaction);
        }

        // AI explanations rewrite the AMA's descriptions, so they go with them.
        rows += await connection.ExecuteAsync("DELETE FROM search.code_explanation WHERE code ~ '^[0-9]'", transaction: transaction);

        await connection.ExecuteAsync(
            """
            DELETE FROM search.licensed_code_embedding WHERE code ~ '^[0-9]';
            DELETE FROM search.chunk_embedding e USING search.document_chunk c
              WHERE c.version_id = e.version_id AND c.ordinal = e.ordinal AND c.level_one <> 'absent';
            UPDATE search.document_chunk SET heading = NULL, text = NULL WHERE level_one <> 'absent' AND text IS NOT NULL;
            """,
            transaction: transaction);

        // Pricing reports the Level I rows of every release filtered from now on.
        await connection.ExecuteAsync("UPDATE release.artifact SET level_one_published = false WHERE level_one_published", transaction: transaction);

        var originals = (await connection.QueryAsync<string>(
            """
            SELECT DISTINCT sha256 FROM release.artifact
            WHERE (filtered_sha256 IS NOT NULL AND sha256 <> filtered_sha256) OR unfiltered_licensed
            """,
            transaction: transaction)).ToList();

        // Files go before the commit: if it fails, the next run finds the removal pending and deletes nothing twice.
        var deleted = originals.Count(archive.Delete);
        await Publisher.AddBundleAsync(connection, transaction, "removed CPT content");
        var detail = $"Deleted {rows} Level I rows and {deleted} archived original files.";
        await connection.ExecuteAsync(
            "INSERT INTO release.cpt_removal_outcome (removal_id, detail) SELECT unnest(@pending), @detail",
            new { pending = pending.ToArray(), detail },
            transaction);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Removes dental content once the ADA license is withdrawn (CPT-11): rows with a dental code in every reference table,
    /// the dental descriptions, and the archived filtered copies that kept them, then publishes a new pricing bundle. A
    /// published release whose copy is deleted is downloaded again at the next check while its publisher lists it. An
    /// original archived under the AMA license stays as CMS published it, and is read without its dental rows.
    /// </summary>
    public static async Task<bool> RunDentalAsync(NpgsqlConnection connection, FileArchive archive, CancellationToken cancellationToken)
    {
        var pending = (await connection.QueryAsync<Guid>(
            "SELECT id FROM ops.cpt_removal r WHERE scope = 'dental' AND NOT EXISTS (SELECT FROM release.cpt_removal_outcome o WHERE o.removal_id = r.id) ORDER BY requested_at")).ToList();
        if (pending.Count == 0)
        {
            return false;
        }

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await Publisher.LockBundlesAsync(connection, transaction);

        // A license accepted again since it was asked for keeps the content; the request is closed without removing it.
        if (await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.dental_content", transaction: transaction))
        {
            await CloseAsync(connection, pending, "The ADA license was accepted again; nothing was removed.", transaction);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }

        // Every code column, as loading drops a row with a dental code in any of them.
        var rows = await connection.ExecuteAsync("DELETE FROM ref.dental_description", transaction: transaction);
        foreach (var (table, column, _) in LoadTarget.CodeColumns.Where(c => c.Kind == ColumnKind.Code && c.Table != "dental_description"))
        {
            rows += await connection.ExecuteAsync($"DELETE FROM {Stored(table)} WHERE {Quote(column)} ~ '^D[0-9]{{4}}$'", transaction: transaction);
        }

        // AI explanations rewrite the ADA's descriptions, so they go with them.
        rows += await connection.ExecuteAsync("DELETE FROM search.code_explanation WHERE code ~ '^D[0-9]{4}$'", transaction: transaction);

        await connection.ExecuteAsync("DELETE FROM search.licensed_code_embedding WHERE code LIKE 'D%'", transaction: transaction);

        // Embeddings of CMS passages with a dental code were sent to AI under the license; the passages stay, unembedded.
        await connection.ExecuteAsync(
            $"DELETE FROM search.chunk_embedding e USING search.document_chunk c WHERE c.version_id = e.version_id AND c.ordinal = e.ordinal AND {BreakingB.Engine.CodeShape.DentalWordSql}",
            transaction: transaction);

        var copies = (await connection.QueryAsync<string>(
            "SELECT DISTINCT filtered_sha256 FROM release.artifact WHERE filtered_dental AND filtered_sha256 IS NOT NULL", transaction: transaction)).ToList();
        await connection.ExecuteAsync(
            "UPDATE release.artifact SET filtered_dental = false, dental_published = false WHERE filtered_dental OR dental_published", transaction: transaction);

        // Files go before the commit: if it fails, the next run finds the removal pending and deletes nothing twice.
        var deleted = copies.Count(archive.Delete);
        await Publisher.AddBundleAsync(connection, transaction, "removed dental content");
        await CloseAsync(connection, pending, $"Deleted {rows} dental rows and {deleted} archived copies.", transaction);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Removes a dataset's Level I rows once an Admin withdraws its own license: a contractor's terms (CPT-12) or the license
    /// CMS's license page shows for its files (ING-21). Level I codes and modifiers go from every
    /// reference table of the dataset's releases, and the archived originals beside their filtered copies, then publishes a
    /// new pricing bundle. Accepting the license again loads the files again, as for any file kept without its Level I rows.
    /// </summary>
    /// <param name="whole">The datasets used only under their own terms, with their tables: all of their rows and files go.</param>
    public static async Task<bool> RunContractorAsync(
        NpgsqlConnection connection, FileArchive archive, IReadOnlyDictionary<string, IReadOnlyList<string>> whole, CancellationToken cancellationToken)
    {
        var pending = (await connection.QueryAsync<(Guid Id, string Dataset)>(
            "SELECT id, dataset FROM ops.cpt_removal r WHERE scope = 'contractor' AND NOT EXISTS (SELECT FROM release.cpt_removal_outcome o WHERE o.removal_id = r.id) ORDER BY requested_at")).ToList();
        foreach (var group in pending.GroupBy(p => p.Dataset, StringComparer.Ordinal))
        {
            var ids = group.Select(p => p.Id).ToList();
            var dataset = group.Key;

            // A load in progress may archive a file after this removal looked for it; the next run, after the load, deletes it.
            await using var gate = whole.ContainsKey(dataset) ? await DatasetLock.TakeAsync(connection, dataset, TimeSpan.Zero, cancellationToken) : null;
            if (whole.ContainsKey(dataset) && gate is null)
            {
                continue;
            }

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await Publisher.LockBundlesAsync(connection, transaction);
            if (await connection.ExecuteScalarAsync<bool>(
                """
                SELECT EXISTS (SELECT FROM ops.license_acceptance WHERE license = @dataset AND withdrawn_at IS NULL
                  AND (ends_on IS NULL OR ends_on >= (now() AT TIME ZONE 'UTC')::date))
                """,
                new { dataset },
                transaction))
            {
                await CloseAsync(connection, ids, "The dataset's license was accepted again; nothing was removed.", transaction);
                await transaction.CommitAsync(cancellationToken);
                continue;
            }

            if (whole.TryGetValue(dataset, out var tables))
            {
                var all = 0;
                foreach (var table in tables)
                {
                    all += await connection.ExecuteAsync(
                        $"DELETE FROM {Stored(table)} WHERE {OfDataset(table)}", new { dataset }, transaction);
                }

                await connection.ExecuteAsync(
                    "UPDATE release.artifact SET level_one_published = false WHERE level_one_published AND release_id IN (SELECT id FROM release.release WHERE dataset_id = @dataset)",
                    new { dataset },
                    transaction);
                var files = (await connection.QueryAsync<string>(
                    """
                    SELECT a.sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id WHERE r.dataset_id = @dataset
                    UNION SELECT a.filtered_sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id
                    WHERE r.dataset_id = @dataset AND a.filtered_sha256 IS NOT NULL
                    """,
                    new { dataset },
                    transaction)).ToList();

                // Files go before the commit: if it fails, the next run finds the removal pending and deletes nothing twice.
                var removed = files.Count(archive.Delete);
                await Publisher.AddBundleAsync(connection, transaction, "removed a dataset whose terms were withdrawn");
                await CloseAsync(connection, ids, $"Deleted {all} rows and {removed} archived files.", transaction);
                await transaction.CommitAsync(cancellationToken);
                continue;
            }

            // Every code and modifier column, as loading drops a row with a Level I value in any of them.
            var rows = 0;
            foreach (var (table, column, _) in LoadTarget.CodeColumns)
            {
                rows += await connection.ExecuteAsync(
                    $"DELETE FROM {Stored(table)} WHERE {Quote(column)} ~ '^[0-9]' AND {OfDataset(table)}",
                    new { dataset },
                    transaction);
            }

            await connection.ExecuteAsync(
                "UPDATE release.artifact SET level_one_published = false WHERE level_one_published AND release_id IN (SELECT id FROM release.release WHERE dataset_id = @dataset)",
                new { dataset },
                transaction);

            var originals = (await connection.QueryAsync<string>(
                """
                SELECT DISTINCT a.sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id
                WHERE r.dataset_id = @dataset AND ((a.filtered_sha256 IS NOT NULL AND a.sha256 <> a.filtered_sha256) OR a.unfiltered_licensed)
                """,
                new { dataset },
                transaction)).ToList();

            // Files go before the commit: if it fails, the next run finds the removal pending and deletes nothing twice.
            var deleted = originals.Count(archive.Delete);
            await Publisher.AddBundleAsync(connection, transaction, "removed the Level I rows of a dataset whose license was withdrawn");
            await CloseAsync(connection, ids, $"Deleted {rows} Level I rows and {deleted} archived originals.", transaction);
            await transaction.CommitAsync(cancellationToken);
        }

        return pending.Count > 0;
    }

    /// <summary>
    /// Removes the taxonomy crosswalk once an Admin withdraws the NUCC notice (EDI-01, ADR 0047): its rows and every archived
    /// file of the crosswalk, then publishes a new pricing bundle. Confirming the notice again downloads
    /// the files again, as for any published release whose archived file is missing.
    /// </summary>
    public static async Task<bool> RunTaxonomyAsync(NpgsqlConnection connection, FileArchive archive, CancellationToken cancellationToken)
    {
        var pending = (await connection.QueryAsync<Guid>(
            "SELECT id FROM ops.cpt_removal r WHERE scope = 'taxonomy' AND NOT EXISTS (SELECT FROM release.cpt_removal_outcome o WHERE o.removal_id = r.id) ORDER BY requested_at")).ToList();
        if (pending.Count == 0)
        {
            return false;
        }

        // A load in progress may archive a file after this removal looked for it; the next run, after the load, deletes it.
        await using var gate = await DatasetLock.TakeAsync(connection, SourceDefinition.TaxonomyDataset, TimeSpan.Zero, cancellationToken);
        if (gate is null)
        {
            return false;
        }

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await Publisher.LockBundlesAsync(connection, transaction);
        if (await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.taxonomy_content", transaction: transaction))
        {
            await CloseAsync(connection, pending, "The NUCC notice was confirmed again; nothing was removed.", transaction);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }

        var rows = await connection.ExecuteAsync("DELETE FROM ref.provider_taxonomy", transaction: transaction);
        var files = (await connection.QueryAsync<string>(
            """
            SELECT a.sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id WHERE r.dataset_id = 'provider-taxonomy'
            UNION SELECT a.filtered_sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id
            WHERE r.dataset_id = 'provider-taxonomy' AND a.filtered_sha256 IS NOT NULL
            """,
            transaction: transaction)).ToList();

        // Files go before the commit: if it fails, the next run finds the removal pending and deletes nothing twice.
        var deleted = files.Count(archive.Delete);
        await Publisher.AddBundleAsync(connection, transaction, "removed the provider taxonomy crosswalk");
        await CloseAsync(connection, pending, $"Deleted {rows} taxonomy rows and {deleted} archived files.", transaction);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>The requests to check again the datasets newly accepted licenses change (CPT-04), oldest first.</summary>
    /// <param name="scope">licenses for those an acceptance made; check for those an Admin asked for (ADM-06).</param>
    public static async Task<List<Guid>> PendingChecksAsync(NpgsqlConnection connection, string scope = "licenses") =>
        [.. await connection.QueryAsync<Guid>(
            "SELECT id FROM ops.cpt_removal r WHERE scope = @scope AND NOT EXISTS (SELECT FROM release.cpt_removal_outcome o WHERE o.removal_id = r.id) ORDER BY requested_at", new { scope })];

    /// <summary>Closes requests to check again, once the datasets they changed were checked.</summary>
    public static async Task CloseChecksAsync(NpgsqlConnection connection, List<Guid> pending, string detail, CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await CloseAsync(connection, pending, detail, transaction);
        await transaction.CommitAsync(cancellationToken);
    }

    private static Task<int> CloseAsync(NpgsqlConnection connection, List<Guid> pending, string detail, NpgsqlTransaction transaction) =>
        connection.ExecuteAsync(
            "INSERT INTO release.cpt_removal_outcome (removal_id, detail) SELECT unnest(@pending), @detail",
            new { pending = pending.ToArray(), detail },
            transaction);

    // Where a table's rows are, and which are of @dataset.
    private static string Stored(string table) => LoadTarget.Find(table).IsListedOnce ? PairLists.Table : $"ref.{Quote(table)}";

    private static string OfDataset(string table) =>
        LoadTarget.Find(table).IsListedOnce ? PairLists.OfDataset : "release_id IN (SELECT id FROM release.release WHERE dataset_id = @dataset)";

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
