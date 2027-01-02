using System.Text;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Jobs;
using BreakingB.Bulk.Reading;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Job reliability (BULK-10): at-least-once processing with idempotent completion. Workers are played by calls to the
/// job store with a clock of their own, set ten minutes back so expired leases are expired for the database too.
/// </summary>
public sealed class JobLeaseTests(JobApiTests.Factory api) : IClassFixture<JobApiTests.Factory>
{
    private static readonly TimeSpan Length = TimeSpan.FromSeconds(60);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly DateTimeOffset _start = DateTimeOffset.UtcNow.AddMinutes(-10);

    [Fact]
    [Trait("Req", "BULK-10")]
    public async Task A_worker_that_lost_its_lease_cannot_publish_and_the_new_holder_can()
    {
        var job = await QueuedAsync();
        await using var connection = await OpenAsync();
        var first = (await TakeAsync(connection, job, _start))!;
        var second = (await TakeAsync(connection, job, _start + Length + TimeSpan.FromSeconds(1)))!;
        Assert.Equal(first.Number + 1, second.Number);

        Assert.False(await JobStore.PublishAsync(connection, first, [Result()], _start + Length + TimeSpan.FromSeconds(2), complete: true));
        Assert.True(await JobStore.PublishAsync(connection, second, [Result()], _start + Length + TimeSpan.FromSeconds(2), complete: true));
        Assert.Equal("complete", await StateAsync(connection, job));
    }

    [Fact]
    [Trait("Req", "BULK-10")]
    public async Task A_late_publish_is_refused_after_the_lease_expires_and_after_the_job_is_deleted()
    {
        var expired = await QueuedAsync();
        await using var connection = await OpenAsync();
        var lease = (await TakeAsync(connection, expired, _start))!;
        Assert.False(await JobStore.PublishAsync(connection, lease, [Result()], _start + Length, complete: false));
        Assert.False(await JobStore.RenewAsync(connection, lease, _start + Length, Length));

        var deleted = await QueuedAsync();
        var held = (await TakeAsync(connection, deleted, _start))!;
        Assert.True(await JobStore.DeleteAsync(connection, deleted, JobApiTests.Factory.Owner, _start + TimeSpan.FromSeconds(1)));
        Assert.False(await JobStore.DeleteAsync(connection, deleted, JobApiTests.Factory.Owner, _start + TimeSpan.FromSeconds(1)));
        Assert.False(await JobStore.PublishAsync(connection, held, [Result()], _start + TimeSpan.FromSeconds(1), complete: true));
        Assert.False(await JobStore.RenewAsync(connection, held, _start + TimeSpan.FromSeconds(1), Length));
        Assert.Equal(0, await CountAsync(connection, "SELECT count(*) FROM job.job_result WHERE job_id = @job", deleted));
    }

    [Fact]
    [Trait("Req", "BULK-10")]
    [Trait("Req", "BULK-04")]
    public async Task A_job_whose_final_attempt_dies_is_failed_by_the_next_worker_and_stops_counting()
    {
        var job = await QueuedAsync();
        await using var connection = await OpenAsync();
        var at = _start;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var lease = (await TakeAsync(connection, job, at))!;
            Assert.Equal(attempt, lease.Number);
            at += Length + TimeSpan.FromSeconds(1);
        }

        // The pool is at zero: the scaler still counts the job, whose last lease expired, so a worker starts.
        Assert.True(await CountAsync(connection, "SELECT count(*) FROM job.job WHERE id = @job AND state = 'running' AND lease_expires < now()", job) == 1);
        Assert.True(await WaitingAsync(connection) >= 1);

        // That worker takes nothing more than the retry limit allows, and fails the job with a reason Admins see.
        Assert.Null(await TakeAsync(connection, job, at));
        Assert.Equal("failed", await StateAsync(connection, job));
        Assert.Contains("3 times", await connection.ScalarAsync<string>("SELECT failure FROM job.job WHERE id = @job", job), StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(connection, "SELECT count(*) FROM job.waiting w, job.job j WHERE j.id = @job AND j.state IN ('queued', 'running')", job));
    }

    [Fact]
    [Trait("Req", "BULK-10")]
    public async Task A_line_published_twice_keeps_one_result_and_a_completed_job_takes_no_more()
    {
        var job = await QueuedAsync();
        await using var connection = await OpenAsync();
        var lease = (await TakeAsync(connection, job, _start))!;
        Assert.True(await JobStore.PublishAsync(connection, lease, [Result()], _start, complete: false));
        Assert.True(await JobStore.PublishAsync(connection, lease, [Result()], _start, complete: true));
        Assert.Equal(1, await CountAsync(connection, "SELECT count(*) FROM job.job_result WHERE job_id = @job", job));

        Assert.False(await JobStore.PublishAsync(connection, lease, [Result()], _start, complete: true));
        Assert.Null(await TakeAsync(connection, job, _start + TimeSpan.FromHours(1)));
    }

    [Fact]
    [Trait("Req", "BULK-10")]
    public async Task A_retried_job_resumes_after_the_last_claim_published_and_prices_each_line_once()
    {
        var csv = new StringBuilder("claim,code,units,date,charge\n");
        for (var claim = 1; claim <= 5; claim++)
        {
            csv.Append($"TESTCLAIM{claim},{TestWorld.Drug},3,2026-08-01,45\n");
        }

        var job = await QueuedAsync(csv.ToString());
        await using var connection = await OpenAsync();

        // A first worker publishes two claims, then dies.
        var lease = (await TakeAsync(connection, job, _start))!;
        Assert.True(await JobStore.PublishAsync(connection, lease, [Result(1), Result(2)], _start, complete: false));

        // The next one picks the job up once the lease expires, and finishes it.
        var runner = new JobRunner(
            api.Services.GetRequiredService<NpgsqlDataSource>(), api.Services.GetRequiredService<BreakingB.Pricing.Contract.PricingService>(), TimeProvider.System, new LeaseOptions { ClaimsPerBatch = 2 });
        while (await runner.RunOneAsync(Cancel))
        {
        }

        Assert.Equal("complete", await StateAsync(connection, job));
        Assert.Equal(5, await CountAsync(connection, "SELECT count(*) FROM job.job_result WHERE job_id = @job", job));

        // Claims 1 and 2 kept what the first worker wrote; the rest were priced.
        Assert.Equal(2, await CountAsync(connection, "SELECT count(*) FROM job.job_result WHERE job_id = @job AND result->>'status' = 'test'", job));
    }

    private async Task<Guid> QueuedAsync(string? csv = null)
    {
        // Jobs earlier tests left waiting stop here, so each test's worker takes its own job.
        await using (var earlier = await OpenAsync())
        {
            await using var stop = new NpgsqlCommand("UPDATE job.job SET state = 'failed' WHERE state IN ('queued', 'running')", earlier);
            await stop.ExecuteNonQueryAsync(Cancel);
        }

        var intake = api.Services.GetRequiredService<Intake>();
        var file = csv ?? $"claim,code,units,date,charge\nTESTCLAIM1,{TestWorld.Drug},3,2026-08-01,45\n";
        var made = await intake.ReadAsync(
            new MemoryStream(Encoding.UTF8.GetBytes(file)), JobApiTests.Factory.Owner, new UploadOptions(PriceAll: true, Provisional: false), levelOneServed: false,
            TimeSpan.FromHours(24), heartbeat: null, record: null, UploadLimits.Standard, Cancel);
        Assert.Equal("queued", made.State);
        return made.Job;
    }

    // Takes the next job, and checks it is this one.
    private static async Task<Lease?> TakeAsync(NpgsqlConnection connection, Guid job, DateTimeOffset now)
    {
        var lease = await JobStore.TakeAsync(connection, now, Length, attempts: 3);
        Assert.True(lease is null || lease.Job == job, "Another job was taken first.");
        return lease;
    }

    private static ResultRow Result(int claim = 1) =>
        new(claim, 1, "priced", false, null, "part-b-drugs", null, "requestedDate", null, 30m, $$"""{"claim":{{claim}},"line":1,"status":"test"}""");

    private async Task<NpgsqlConnection> OpenAsync() => await api.Services.GetRequiredService<NpgsqlDataSource>().OpenConnectionAsync(Cancel);

    private static async Task<string?> StateAsync(NpgsqlConnection connection, Guid job) =>
        await connection.ScalarAsync<string>("SELECT state FROM job.job WHERE id = @job", job);

    private static async Task<long> CountAsync(NpgsqlConnection connection, string sql, Guid job) =>
        await connection.ScalarAsync<long>(sql, job);

    private static async Task<long> WaitingAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("SELECT jobs FROM job.waiting", connection);
        return (long)(await command.ExecuteScalarAsync(Cancel))!;
    }
}

internal static class Scalars
{
    public static async Task<T?> ScalarAsync<T>(this NpgsqlConnection connection, string sql, Guid job)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("job", job);
        return (T?)await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }
}
