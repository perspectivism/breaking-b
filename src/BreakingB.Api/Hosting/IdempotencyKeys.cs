using System.Security.Cryptography;
using Dapper;
using Npgsql;

namespace BreakingB.Api.Hosting;

public enum KeyState
{
    /// <summary>The first request with this key: go ahead, then record what it made.</summary>
    Proceed,

    /// <summary>The first request is still arriving or running.</summary>
    InProgress,

    /// <summary>The request was made before; return where its result is.</summary>
    Done,

    /// <summary>The key was used for a different request.</summary>
    Mismatch,
}

/// <param name="Attempt">For <see cref="KeyState.Proceed"/>: this request's hold on the key, which every later change to it names.</param>
public sealed record KeyClaim(KeyState State, string? Location = null, TimeSpan? RetryAfter = null, Guid Attempt = default);

/// <summary>
/// Idempotency keys for requests that create something (API-03), as the IETF Idempotency-Key draft
/// (draft-ietf-httpapi-idempotency-key-header-09) describes: a key belongs to the identity that sent
/// it, and the request's fingerprint, never the request, is kept with it. Each request that proceeds holds the key by
/// its own attempt id: once its reservation lapses and a retry takes the key, the first request can no longer extend,
/// release or complete it.
/// </summary>
public sealed class IdempotencyKeys(NpgsqlDataSource database, TimeProvider clock)
{
    /// <summary>How long a reservation lasts after the last byte arrived (design values).</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    public static byte[] Fingerprint(string method, string path, ReadOnlySpan<byte> body)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes($"{method} {path}\n"));
        hash.AppendData(body);
        return hash.GetHashAndReset();
    }

    public async Task<KeyClaim> ClaimAsync(string identity, string key, byte[] fingerprint, TimeSpan keep, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var attempt = Guid.CreateVersion7();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        // An expired key, or a reservation whose lease ran out, is free again.
        await connection.ExecuteAsync(
            "DELETE FROM ops.idempotency_key WHERE identity = @identity AND key = @key AND (expires_at <= @now OR lease_until <= @now)",
            new { identity, key, now },
            transaction);
        // A key held by another request is read; one released between the two statements is free, so it is claimed again.
        int claimed;
        KeyClaim? claim;
        do
        {
            claimed = await connection.ExecuteAsync(
                """
                INSERT INTO ops.idempotency_key (identity, key, fingerprint, attempt, lease_until, expires_at)
                VALUES (@identity, @key, @fingerprint, @attempt, @lease, @expires) ON CONFLICT DO NOTHING
                """,
                new { identity, key, fingerprint, attempt, lease = now + Lease, expires = now + keep },
                transaction);
            claim = claimed == 1 ? new KeyClaim(KeyState.Proceed, Attempt: attempt) : await ReadAsync();
        }
        while (claim is null);

        // Other expired keys go now and then, by whichever new key comes; there are few, so no index.
        if (claimed == 1 && Random.Shared.Next(20) == 0)
        {
            await connection.ExecuteAsync("DELETE FROM ops.idempotency_key WHERE expires_at <= @now", new { now }, transaction);
        }

        await transaction.CommitAsync(cancellationToken);
        return claim;

        async Task<KeyClaim?> ReadAsync()
        {
            var row = await connection.QuerySingleOrDefaultAsync<(byte[] Fingerprint, DateTimeOffset? LeaseUntil, string? Location)?>(
                "SELECT fingerprint, lease_until, location FROM ops.idempotency_key WHERE identity = @identity AND key = @key FOR UPDATE",
                new { identity, key },
                transaction);
            return row is not { } found ? null
                : !found.Fingerprint.AsSpan().SequenceEqual(fingerprint) ? new KeyClaim(KeyState.Mismatch)
                : found.Location is { } location ? new KeyClaim(KeyState.Done, location)
                : new KeyClaim(KeyState.InProgress, RetryAfter: TimeSpan.FromSeconds(Math.Max(1, Math.Ceiling((found.LeaseUntil!.Value - now).TotalSeconds))));
        }
    }

    /// <summary>
    /// Records where the result is; the same request with the key gets it from now on. False when the attempt no longer
    /// holds the key, as when its reservation lapsed and a retry took it.
    /// </summary>
    public async Task<bool> CompleteAsync(string identity, string key, Guid attempt, string location, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        return await CompleteAsync(connection, null, identity, key, attempt, location);
    }

    /// <summary>Records where the result is within the transaction that makes it, so the two are kept or lost together.</summary>
    public static async Task<bool> CompleteAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string identity, string key, Guid attempt, string location) =>
        await connection.ExecuteAsync(
            "UPDATE ops.idempotency_key SET location = @location, lease_until = NULL WHERE identity = @identity AND key = @key AND attempt = @attempt AND location IS NULL",
            new { identity, key, attempt, location },
            transaction) == 1;

    /// <summary>Keeps a reservation while an upload still arrives: it ends 5 minutes after the last byte (design values).</summary>
    public async Task ExtendAsync(string identity, string key, Guid attempt)
    {
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync(
            "UPDATE ops.idempotency_key SET lease_until = @lease WHERE identity = @identity AND key = @key AND attempt = @attempt AND location IS NULL",
            new { identity, key, attempt, lease = clock.GetUtcNow() + Lease });
    }

    /// <summary>Frees the key when the request failed before it made anything, so the next attempt proceeds.</summary>
    public async Task ReleaseAsync(string identity, string key, Guid attempt)
    {
        await using var connection = await database.OpenConnectionAsync();
        await connection.ExecuteAsync("DELETE FROM ops.idempotency_key WHERE identity = @identity AND key = @key AND attempt = @attempt AND location IS NULL",
            new { identity, key, attempt });
    }
}
