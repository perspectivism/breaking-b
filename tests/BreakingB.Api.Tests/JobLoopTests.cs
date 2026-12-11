using BreakingB.Bulk.Jobs;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>The worker's `jobs run` loop when Kubernetes stops it (SCL-02, BULK-10, open item 42).</summary>
[Trait("Req", "SCL-02")]
[Trait("Req", "BULK-10")]
public sealed class JobLoopTests
{
    private static readonly TimeSpan Idle = TimeSpan.FromMilliseconds(10);

    [Fact]
    public async Task A_stop_lets_the_held_job_finish_and_takes_no_other()
    {
        using var stop = new CancellationTokenSource();
        var held = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var taken = 0;
        CancellationToken jobToken = default;
        var loop = JobLoop.RunAsync(
            token =>
            {
                taken++;
                jobToken = token;
                return held.Task;
            },
            _ => Task.CompletedTask,
            TimeSpan.FromMinutes(5),
            Idle,
            stop.Token);

        await stop.CancelAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(jobToken.IsCancellationRequested);
        Assert.False(loop.IsCompleted);

        held.SetResult(true);
        await loop.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(1, taken);
    }

    [Fact]
    public async Task A_job_still_held_after_the_grace_period_is_cut_off()
    {
        using var stop = new CancellationTokenSource();
        var loop = JobLoop.RunAsync(
            async token =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return true;
            },
            _ => Task.CompletedTask,
            TimeSpan.FromMilliseconds(50),
            Idle,
            stop.Token);

        await stop.CancelAsync();
        await loop.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task While_no_job_waits_it_looks_again_until_stopped()
    {
        using var stop = new CancellationTokenSource();
        var looks = 0;
        var loop = JobLoop.RunAsync(
            _ =>
            {
                if (++looks == 3)
                {
                    stop.Cancel();
                }

                return Task.FromResult(false);
            },
            _ => Task.CompletedTask,
            TimeSpan.FromMinutes(5),
            Idle,
            stop.Token);

        await loop.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(3, looks);
    }
}
