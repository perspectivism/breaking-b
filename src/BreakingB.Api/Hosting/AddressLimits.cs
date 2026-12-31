using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using BreakingB.Mcp;

namespace BreakingB.Api.Hosting;

/// <summary>
/// The limit on requests without a sign-in, by the internet address they come from (SEC-04): the page, its files, where an
/// MCP client signs in, and calls refused for want of a valid token. What <see cref="RateLimits"/> counts by identity is
/// not counted here. It applies behind the gateway only, which adds the address it was called from to the end of
/// X-Forwarded-For; what stands before it is the sender's own word. Counted in memory by each instance, so a flood never
/// reaches the database.
/// </summary>
public sealed class AddressLimits(RateLimitOptions options, IConfiguration configuration) : IDisposable
{
    /// <summary>The channel these are counted under in telemetry.</summary>
    public const string Channel = "no_sign_in";

    /// <summary>
    /// How many counts are kept: an address belongs to one of them. A flood from more addresses than this shares them,
    /// and takes no more memory. Which addresses share one differs in each instance and cannot be foretold.
    /// </summary>
    internal const int Counts = 65_536;

    private readonly bool _behindGateway = PublicAddress.Configured(configuration) is not null;
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, int>(address => RateLimitPartition.GetFixedWindowLimiter(
        Count(address), _ => new FixedWindowRateLimiterOptions { PermitLimit = options.AddressPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    /// <summary>Counts the request; returns how long to wait when its address is over the limit.</summary>
    public Throttle? Take(HttpContext context)
    {
        if (!_behindGateway || Address(context.Request.Headers["X-Forwarded-For"].ToString()) is not { } address)
        {
            return null;
        }

        using var lease = _limiter.AttemptAcquire(address);
        if (lease.IsAcquired)
        {
            return null;
        }

        RateLimits.Refused(Channel);
        return new Throttle(lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : TimeSpan.FromMinutes(1));
    }

    /// <summary>
    /// The address the gateway was called from, an IPv6 one as its /64, which one customer holds. Null for a private one: a
    /// cluster or company network's, where one address can stand for everyone.
    /// </summary>
    internal static string? Address(string forwarded)
    {
        if (!IPAddress.TryParse(forwarded.AsSpan(forwarded.LastIndexOf(',') + 1).Trim(), out var address))
        {
            return null;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            // Private and shared address space, RFC 1918 and RFC 6598.
            return IPAddress.IsLoopback(address) || bytes is [10, ..] or [172, >= 16 and < 32, ..] or [192, 168, ..] or [100, >= 64 and < 128, ..] ? null : address.ToString();
        }

        return IPAddress.IsLoopback(address) || address.IsIPv6UniqueLocal || address.IsIPv6LinkLocal ? null : Convert.ToHexString(bytes, 0, 8);
    }

    /// <summary>The count an address belongs to; string hashes are seeded anew in each process.</summary>
    internal static int Count(string address) => (int)((uint)string.GetHashCode(address, StringComparison.Ordinal) % Counts);

    /// <summary>Counts a request that sends no token, before anything is served.</summary>
    public static Task WithoutTokenAsync(HttpContext context, RequestDelegate next) =>
        LimitAsync(context, next, context.Request.Headers.Authorization.Count == 0);

    /// <summary>Counts a request whose token was not accepted.</summary>
    public static Task RefusedTokenAsync(HttpContext context, RequestDelegate next) =>
        LimitAsync(context, next, context.Request.Headers.Authorization.Count > 0 && context.User.Identity?.IsAuthenticated != true);

    private static async Task LimitAsync(HttpContext context, RequestDelegate next, bool counts)
    {
        if (counts && context.RequestServices.GetRequiredService<AddressLimits>().Take(context) is { } over)
        {
            await Problems.Throttled(context, over.RetryAfter).ExecuteAsync(context);
            return;
        }

        await next(context);
    }

    public void Dispose() => _limiter.Dispose();
}
