using Npgsql;

namespace BreakingB.Admin;

/// <summary>
/// An action's transaction: the caller's, so several actions succeed or fail together (first-run setup, settings import),
/// or its own, which it commits.
/// </summary>
internal sealed class Work : IAsyncDisposable
{
    private readonly bool _owned;

    private Work(NpgsqlTransaction transaction, bool owned) => (Transaction, _owned) = (transaction, owned);

    public NpgsqlTransaction Transaction { get; }

    public static async Task<Work> BeginAsync(NpgsqlConnection connection, NpgsqlTransaction? outer) =>
        outer is null ? new Work(await connection.BeginTransactionAsync(), owned: true) : new Work(outer, owned: false);

    public Task CommitAsync() => _owned ? Transaction.CommitAsync() : Task.CompletedTask;

    public ValueTask DisposeAsync() => _owned ? Transaction.DisposeAsync() : ValueTask.CompletedTask;
}
