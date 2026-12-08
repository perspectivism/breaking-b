using System.Data;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>Lets one process at a time change a dataset (ING-10). Ends with the connection if the process dies.</summary>
internal sealed class DatasetLock : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;
    private readonly string _name;

    private DatasetLock(NpgsqlConnection connection, string name)
    {
        _connection = connection;
        _name = name;
    }

    /// <summary>Whether a connection, and with it any lock, is still there. Dapper would quietly open a lost one again for each statement.</summary>
    public static bool IsPossibleOn(NpgsqlConnection connection) => connection.State == ConnectionState.Open;

    /// <summary>The lock, or null when another process keeps it for longer than <paramref name="patience"/>.</summary>
    public static async Task<DatasetLock?> TakeAsync(NpgsqlConnection connection, string dataset, TimeSpan patience, CancellationToken cancellationToken)
    {
        if (!IsPossibleOn(connection))
        {
            throw new InvalidOperationException("The connection to the database was lost.");
        }

        var name = $"ingest:{dataset}";
        var deadline = DateTime.UtcNow + patience;
        while (!await connection.ExecuteScalarAsync<bool>("SELECT pg_try_advisory_lock(hashtextextended(@name, 0))", new { name }))
        {
            if (DateTime.UtcNow >= deadline)
            {
                return null;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }

        return new DatasetLock(connection, name);
    }

    // A pooled connection keeps its session, so closing it is not enough.
    public async ValueTask DisposeAsync()
    {
        if (IsPossibleOn(_connection))
        {
            await _connection.ExecuteAsync("SELECT pg_advisory_unlock(hashtextextended(@_name, 0))", new { _name });
        }
    }
}
