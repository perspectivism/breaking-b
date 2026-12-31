using BreakingB.Identity;
using Dapper;
using Npgsql;

namespace BreakingB.Api.Hosting;

/// <summary>The kinds of limit, each with its own window (API-03).</summary>
public enum LimitKind
{
    /// <summary>Pricing, search and reads, by the minute.</summary>
    Requests,

    /// <summary>Jobs and catalog loads, by the hour.</summary>
    Creations,
}

/// <summary>Starting values from the design values in docs/specification/non-functional-requirements.md.</summary>
public sealed class RateLimitOptions
{
    public int PersonPerMinute { get; set; } = 120;

    public int ApplicationPerMinute { get; set; } = 600;

    public int CreationsPerHour { get; set; } = 10;

    /// <summary>Requests without a sign-in from one internet address, counted by each instance (<see cref="AddressLimits"/>): room for an office that shares one.</summary>
    public int AddressPerMinute { get; set; } = 1200;
}

/// <summary>How long to wait, when a limit is reached.</summary>
public sealed record Throttle(TimeSpan RetryAfter);

/// <summary>
/// One counter per identity, kind and window, in the database every pod shares, so the limit holds
/// across replicas (SCL-11, ADR 0008). A fixed window: a caller can spend two windows' allowance
/// around a boundary.
/// </summary>
public sealed class RateLimits(NpgsqlDataSource database, RateLimitOptions options, TimeProvider clock)
{
    public const string MeterName = "BreakingB.Api";

    private static readonly System.Diagnostics.Metrics.Meter Meter = new(MeterName);

    private static readonly System.Diagnostics.Metrics.Counter<long> Limited =
        Meter.CreateCounter<long>("breakingb.rate_limited", "{request}", "Requests refused for going over a rate limit (OBS-01).");

    /// <summary>Counts the request; returns how long to wait when it is over the limit.</summary>
    /// <param name="channel">Where it came from, one of <see cref="BreakingB.Pricing.Channels"/>, for telemetry only.</param>
    public async Task<Throttle?> TakeAsync(Caller caller, LimitKind kind, string channel, CancellationToken cancellationToken)
    {
        var (window, most) = kind == LimitKind.Requests
            ? (TimeSpan.FromMinutes(1), caller.IsApplication ? options.ApplicationPerMinute : options.PersonPerMinute)
            : (TimeSpan.FromHours(1), options.CreationsPerHour);
        var now = clock.GetUtcNow();
        var start = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % window.Ticks), TimeSpan.Zero);
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var count = await connection.ExecuteScalarAsync<int>(
            """
            INSERT INTO ops.rate_window (identity, kind, window_start, requests) VALUES (@identity, @kind, @start, 1)
            ON CONFLICT (identity, kind, window_start) DO UPDATE SET requests = ops.rate_window.requests + 1
            RETURNING requests
            """,
            new { identity = caller.Id, kind = kind.ToString(), start });

        // Old windows go now and then, by whichever request comes.
        if (count == 1 && Random.Shared.Next(20) == 0)
        {
            await connection.ExecuteAsync("DELETE FROM ops.rate_window WHERE window_start < @before", new { before = start - TimeSpan.FromHours(2) });
        }

        if (count <= most)
        {
            return null;
        }

        Refused(channel);
        return new Throttle(start + window - now);
    }

    /// <summary>Counts a request refused for going over a limit.</summary>
    internal static void Refused(string channel) => Limited.Add(1, new KeyValuePair<string, object?>("channel", channel));
}
