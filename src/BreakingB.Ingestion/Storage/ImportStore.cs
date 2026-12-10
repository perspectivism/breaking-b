using System.Data;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>A CMS file an Admin supplied for a held release (ING-21), as the api stored it.</summary>
internal sealed record ImportedFile(string FileName, string Sha256);

/// <summary>Files Admins supplied, read once and then deleted (ING-21).</summary>
internal static class ImportStore
{
    /// <summary>Copies the command's file to <paramref name="destination"/>; null when it is not there.</summary>
    public static async Task<ImportedFile?> ReadAsync(NpgsqlConnection connection, Guid command, Stream destination, CancellationToken cancellationToken)
    {
        await using var select = new NpgsqlCommand("SELECT file_name, sha256, content FROM ops.release_import WHERE command_id = @command", connection);
        select.Parameters.AddWithValue("command", command);
        await using var reader = await select.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var file = new ImportedFile(reader.GetString(0), reader.GetString(1));
        await using (var content = await reader.GetStreamAsync(2, cancellationToken))
        {
            await content.CopyToAsync(destination, cancellationToken);
        }

        return file;
    }

    public static async Task DeleteAsync(NpgsqlConnection connection, Guid command)
    {
        await using var delete = new NpgsqlCommand("DELETE FROM ops.release_import WHERE command_id = @command", connection);
        delete.Parameters.AddWithValue("command", command);
        await delete.ExecuteNonQueryAsync();
    }
}
