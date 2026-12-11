namespace BreakingB.Bulk.Jobs;

/// <summary>
/// The worker's `jobs run` loop (BULK-04, SCL-02). It takes one job at a time and, while none waits, looks again every
/// few seconds until stopped. Stopped, it takes no new job but lets the one it holds finish within a grace period: the
/// scaler counts queued jobs and expired leases only, so it can scale down while a job runs, and a job cut off would be
/// taken over after its lease expires, at the cost of one of its attempts (BULK-10).
/// </summary>
public static class JobLoop
{
    /// <summary>How long a held job may go on after the stop; the chart gives the pod longer than this to end.</summary>
    public static readonly TimeSpan DefaultGrace = TimeSpan.FromMinutes(50);

    /// <summary>
    /// Runs until <paramref name="stop"/>. <paramref name="runOne"/> takes and finishes one job, returning false when none
    /// waits; its token is cancelled only <paramref name="grace"/> after the stop. <paramref name="afterJob"/> runs after
    /// each job, with the stop token.
    /// </summary>
    public static async Task RunAsync(
        Func<CancellationToken, Task<bool>> runOne,
        Func<CancellationToken, Task> afterJob,
        TimeSpan grace,
        TimeSpan idle,
        CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(runOne);
        ArgumentNullException.ThrowIfNull(afterJob);
        using var hard = new CancellationTokenSource();
        await using var stopping = stop.Register(() => hard.CancelAfter(grace));
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (await runOne(hard.Token))
                {
                    await afterJob(stop);
                }
                else
                {
                    await Task.Delay(idle, stop);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Stopped: a job cut off after the grace period is taken over when its lease expires.
        }
    }
}
