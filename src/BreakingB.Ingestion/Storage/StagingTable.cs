using BreakingB.Ingestion.Reading;
using Dapper;
using Npgsql;
using NpgsqlTypes;

namespace BreakingB.Ingestion.Storage;

/// <summary>
/// One table of a release being loaded, filled without indexes (DB-04). Names in the SQL come from
/// <see cref="LoadTarget"/> and the release's ID, never from a file or a mapping.
/// </summary>
internal sealed class StagingTable
{
    private readonly NpgsqlConnection _connection;
    private readonly Guid _release;

    private StagingTable(NpgsqlConnection connection, LoadTarget target, Guid release)
    {
        _connection = connection;
        _release = release;
        Target = target;
        Name = $"staging.{target.Table}_{release:N}";
    }

    public LoadTarget Target { get; }

    public string Name { get; }

    private IReadOnlyList<FieldPosition> _positions = [];

    /// <summary>The name the copied file gives the column a field was read from, for a check that reads it.</summary>
    public string? PublishedName(string field) => _positions.FirstOrDefault(p => p.Field == field)?.PublishedName;

    private string Columns =>
        $"release_id, service_dates, {string.Join(", ", Target.Columns.Select(c => c.Name))}, not_applicable, artifact_id, source_member, source_row";

    /// <summary>Creates the table, replacing what an interrupted run left.</summary>
    public static async Task<StagingTable> CreateAsync(NpgsqlConnection connection, LoadTarget target, Guid release)
    {
        var table = new StagingTable(connection, target, release);
        await connection.ExecuteAsync($"""
            DROP TABLE IF EXISTS {table.Name};
            CREATE UNLOGGED TABLE {table.Name} (LIKE ref.{target.Table} INCLUDING CONSTRAINTS INCLUDING GENERATED);
            {(target.IsListedOnce ? PairLists.ConstraintsSql(table.Name) : "")}
            """);
        return table;
    }

    /// <summary>Copies the file's records in, and returns how many.</summary>
    public async Task<long> CopyAsync(MappedFile file, Guid artifact, DateSpan dates, CancellationToken cancellationToken)
    {
        _positions = file.Positions;
        var range = new NpgsqlRange<DateOnly>(dates.From, true, dates.Until, false);
        try
        {
            await using var copy = await _connection.BeginBinaryImportAsync($"COPY {Name} ({Columns}) FROM STDIN (FORMAT BINARY)", cancellationToken);
            foreach (var record in file.Read())
            {
                await copy.StartRowAsync(cancellationToken);
                await copy.WriteAsync(_release, NpgsqlDbType.Uuid, cancellationToken);
                await copy.WriteAsync(range, NpgsqlDbType.DateRange, cancellationToken);
                foreach (var column in Target.Columns)
                {
                    switch (record.Fields.GetValueOrDefault(column.Name).Value)
                    {
                        case DateOnly date:
                            await copy.WriteAsync(date, NpgsqlDbType.Date, cancellationToken);
                            break;
                        case decimal number:
                            await copy.WriteAsync(number, NpgsqlDbType.Numeric, cancellationToken);
                            break;
                        case string text:
                            await copy.WriteAsync(text, NpgsqlDbType.Text, cancellationToken);
                            break;
                        default:
                            await copy.WriteNullAsync(cancellationToken);
                            break;
                    }
                }

                var notApplicable = Target.Columns.Select(c => c.Name).Where(c => record.Fields.TryGetValue(c, out var value) && value.Kind == ValueKind.NotApplicable).ToArray();
                await copy.WriteAsync(notApplicable, NpgsqlDbType.Array | NpgsqlDbType.Text, cancellationToken);
                await copy.WriteAsync(artifact, NpgsqlDbType.Uuid, cancellationToken);
                await copy.WriteAsync(file.Member, NpgsqlDbType.Text, cancellationToken);
                await copy.WriteAsync(record.Row, NpgsqlDbType.Integer, cancellationToken);
            }

            return (long)await copy.CompleteAsync(cancellationToken);
        }
        catch (PostgresException e) when (e.SqlState[..2] is "22" or "23")
        {
            // The message would quote the row, which could be licensed.
            throw new ContentException($"{file.Member}: a value breaks the rule {e.ConstraintName ?? e.ColumnName ?? e.SqlState}.");
        }
    }

    /// <summary>
    /// Builds the index that refuses two rows for one key. They all cover the same dates. A table without key columns holds
    /// one row a release.
    /// </summary>
    public async Task IndexAsync()
    {
        try
        {
            var keys = Target.Keys.Any() ? Target.Keys : ["release_id"];
            await _connection.ExecuteAsync(
                $"ALTER TABLE {Name} ADD UNIQUE NULLS NOT DISTINCT ({string.Join(", ", keys)}); ANALYZE {Name}",
                commandTimeout: 0);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new ContentException($"Two rows of {Target.Table} have the same key.");
        }
    }

    /// <summary>Moves the rows into the reference table, in the caller's transaction.</summary>
    public Task PublishAsync(NpgsqlTransaction transaction, Guid artifact, string member, DateSpan dates) => Target.IsListedOnce
        ? PairLists.PublishAsync(_connection, transaction, Name, _release, artifact, member, dates)
        : _connection.ExecuteAsync(
            $"INSERT INTO ref.{Target.Table} ({Columns}) SELECT {Columns} FROM {Name}; DROP TABLE {Name}", transaction: transaction, commandTimeout: 0);

    /// <summary>Without the dataset's lock the table stays: another process may be filling it by now.</summary>
    public Task DropAsync() =>
        DatasetLock.IsPossibleOn(_connection) ? _connection.ExecuteAsync($"DROP TABLE IF EXISTS {Name}") : Task.CompletedTask;
}
