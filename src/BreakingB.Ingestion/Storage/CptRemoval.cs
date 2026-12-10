using BreakingB.Ingestion.Releases;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>
/// Carries out an Admin's removal of all CPT content (CPT-06), the part ingestion owns: Level I rows in every reference
/// table, and the archived originals of files a license covered, whose filtered copies and checksums stay. A new pricing
/// bundle makes every API instance reload its snapshot without them. Uploaded descriptions were deleted when it was asked.
/// Document chunks need nothing: one that may hold Level I content is stored without its text.
/// </summary>
internal static class CptRemoval
{
    public static async Task<bool> RunAsync(NpgsqlConnection connection, FileArchive archive, CancellationToken cancellationToken)
    {
        var pending = (await connection.QueryAsync<Guid>(
            "SELECT id FROM ops.cpt_removal r WHERE NOT EXISTS (SELECT FROM release.cpt_removal_outcome o WHERE o.removal_id = r.id) ORDER BY requested_at")).ToList();
        if (pending.Count == 0)
        {
            return false;
        }

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await Publisher.LockBundlesAsync(connection, transaction);

        // Every code and modifier column, so a table added later is covered without a change here.
        var columns = await connection.QueryAsync<(string Table, string Column)>(
            """
            SELECT table_name, column_name FROM information_schema.columns
            WHERE table_schema = 'ref' AND (column_name = 'code' OR column_name LIKE 'modifier%') AND data_type = 'text'
            ORDER BY table_name, column_name
            """,
            transaction: transaction);
        var rows = 0;
        foreach (var (table, column) in columns)
        {
            rows += await connection.ExecuteAsync($"DELETE FROM ref.{Quote(table)} WHERE {Quote(column)} ~ '^[0-9]'", transaction: transaction);
        }

        var originals = (await connection.QueryAsync<string>(
            """
            SELECT DISTINCT a.sha256 FROM release.artifact a JOIN release.release r ON r.id = a.release_id
            WHERE r.needs_license AND a.sha256 IS DISTINCT FROM a.filtered_sha256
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

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
