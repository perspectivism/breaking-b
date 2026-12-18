using BreakingB.Bulk.Data;
using Npgsql;

namespace BreakingB.Api.Hosting;

/// <summary>
/// Deletes bulk jobs at the end of their retention (ADM-09, BULK-05), and uploads left half read by an instance that
/// stopped (BULK-01); and web findings whose source's terms do not permit storing them, once their lookup is over
/// (AI-16). Every instance runs it; the deletes are idempotent.
/// </summary>
public sealed partial class JobCleanup(NpgsqlDataSource database, TimeProvider clock, ILogger<JobCleanup> logger) : BackgroundService
{
    /// <summary>How often expired jobs are looked for (design value).</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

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

            await Task.Delay(Every, clock, stoppingToken);
        }
    }

    /// <summary>Deletes every job due, a batch at a time; returns how many went.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var deleted = 0;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await BreakingB.Ai.WebLookup.DeleteLookupOnlyAsync(connection, clock.GetUtcNow());
        while (!cancellationToken.IsCancellationRequested)
        {
            var now = clock.GetUtcNow();
            var batch = await JobStore.DeleteExpiredAsync(connection, now, now - LongestUpload);
            deleted += batch;
            if (batch == 0)
            {
                break;
            }
        }

        return deleted;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete expired jobs and findings: {Error}.")]
    private static partial void Failed(ILogger logger, string error);
}
