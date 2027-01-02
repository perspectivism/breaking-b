using BreakingB.Bulk.Data;
using Npgsql;

namespace BreakingB.Api.Hosting;

/// <summary>
/// Deletes bulk jobs at the end of their retention (ADM-09) or once their owner deleted them (BULK-05), and uploads left half read by an instance that
/// stopped (BULK-01); and web findings whose source's terms do not permit storing them, once their lookup is over
/// (AI-16). Every instance runs it; the deletes are idempotent.
/// </summary>
public sealed partial class JobCleanup(NpgsqlDataSource database, TimeProvider clock, ILogger<JobCleanup> logger) : BackgroundService
{
    /// <summary>How often expired jobs are looked for (design value).</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>An upload still being read after this long is taken as stopped (design value).</summary>
    public static readonly TimeSpan LongestUpload = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (Exception e) when (e is NpgsqlException or TimeoutException)
            {
                Failed(logger, e.GetType().Name);
            }

            await _wake.WaitAsync(Every, stoppingToken);
        }
    }

    /// <summary>Looks for expired jobs now, as when one was just deleted.</summary>
    public void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // It is about to look already.
        }
    }

    public override void Dispose()
    {
        _wake.Dispose();
        base.Dispose();
    }

    /// <summary>Deletes every job due, one at a time; returns how many went.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var deleted = 0;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await BreakingB.Ai.WebLookup.DeleteLookupOnlyAsync(connection, clock.GetUtcNow());
        while (!cancellationToken.IsCancellationRequested)
        {
            var now = clock.GetUtcNow();
            if (!await JobStore.DeleteExpiredAsync(connection, now, now - LongestUpload, cancellationToken))
            {
                break;
            }

            deleted++;
        }

        return deleted;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete expired jobs and findings: {Error}.")]
    private static partial void Failed(ILogger logger, string error);
}
