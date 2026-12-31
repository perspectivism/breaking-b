using BreakingB.Pricing;

namespace BreakingB.Api.Hosting;

/// <summary>Swaps in each new bundle as ingestion publishes it, and refreshes the cached settings (ENG-08).</summary>
public sealed partial class SnapshotRefresh(Snapshots snapshots, LoadPermissions permissions, IConfiguration configuration, ILogger<SnapshotRefresh> logger)
    : BackgroundService
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    /// <summary>How long to wait after a failure that is not the database being away: trying again at once would most likely fail again, and reading a bundle takes memory.</summary>
    private static readonly TimeSpan Later = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var every = TimeSpan.FromSeconds(configuration.GetValue("Pricing:RefreshSeconds", 30));
        while (!stoppingToken.IsCancellationRequested)
        {
            var failed = false;
            try
            {
                await permissions.RefreshAsync(stoppingToken);
                if (await snapshots.RefreshAsync(stoppingToken))
                {
                    Swapped(logger, snapshots.Current!.Bundle);
                }
            }
            catch (Exception e) when (e is Npgsql.NpgsqlException or TimeoutException)
            {
                Failed(logger, e.GetType().Name);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                // Anything else, a new bundle that does not fit in memory included, leaves the data in use as it is: an
                // exception that left this loop would stop the whole instance.
                // Its message is left out: a sign-in's or a connection's names accounts and hosts.
                Kept(logger, e.GetType().Name, e.StackTrace);
                failed = true;
            }

            // While files load, what can be priced changes by the minute, and someone is waiting for it (ENG-14).
            await Task.Delay(snapshots.Current is not { } data ? (failed ? every : TimeSpan.FromSeconds(2)) : failed && every < Later ? Later : data.Loading.Count > 0 && every > Soon ? Soon : every, stoppingToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Pricing with bundle {Bundle}.")]
    private static partial void Swapped(ILogger logger, long? bundle);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not refresh the pricing data: {Error}.")]
    private static partial void Failed(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not read the new pricing data: {Error}. The data in use stays. {Where}")]
    private static partial void Kept(ILogger logger, string error, string? where);
}
