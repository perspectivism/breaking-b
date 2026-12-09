using BreakingB.Pricing;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace BreakingB.Api.Hosting;

/// <summary>Ready once the first snapshot is in memory (ENG-08).</summary>
public sealed class SnapshotReady(Snapshots snapshots) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(snapshots.Current is null && !snapshots.Empty ? HealthCheckResult.Unhealthy("Data is still loading.") : HealthCheckResult.Healthy());
}
