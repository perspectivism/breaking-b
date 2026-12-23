using BreakingB.Pricing;

namespace BreakingB.Api.Hosting;

/// <summary>Swaps in each new bundle as ingestion publishes it, and refreshes the cached settings (ENG-08).</summary>
public sealed partial class SnapshotRefresh(Snapshots snapshots, LoadPermissions permissions, IConfiguration configuration, ILogger<SnapshotRefresh> logger)
    : BackgroundService
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var every = TimeSpan.FromSeconds(configuration.GetValue("Pricing:RefreshSeconds", 30));
        while (!stoppingToken.IsCancellationRequested)
        {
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

            // While files load, what can be priced changes by the minute, and someone is waiting for it (ENG-14).
            await Task.Delay(snapshots.Current is not { } data ? TimeSpan.FromSeconds(2) : data.Loading.Count > 0 && every > Soon ? Soon : every, stoppingToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Pricing with bundle {Bundle}.")]
    private static partial void Swapped(ILogger logger, long? bundle);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not refresh the pricing data: {Error}.")]
    private static partial void Failed(ILogger logger, string error);
}
