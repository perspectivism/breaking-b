using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>A registered webhook, its address masked: the address is the only credential (ADR 0017).</summary>
public sealed record Webhook(Guid Id, string Address, string CreatedBy, DateTimeOffset CreatedAt);

/// <summary>
/// What a webhook receives: an event about data or operation, with a link that needs sign-in. Never prices, people,
/// uploads or license text (ADR 0017).
/// </summary>
public sealed record WebhookEvent(string Type, string Kind, string? Dataset, string Text, DateTimeOffset At, Uri? Link);

/// <summary>Webhooks an Admin registers for notices (ADR 0017, ING-07, ING-14).</summary>
public static class Webhooks
{
    public const int Most = 10;

    /// <summary>What is wrong with an address, or null. The address a request connects to is checked again then.</summary>
    public static string? Problem(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || address.Length > 2000)
        {
            return "Enter an https:// address.";
        }

        if (uri.UserInfo.Length > 0 || !uri.IsDefaultPort || uri.Fragment.Length > 0)
        {
            return "Use an address on port 443, without a user name or fragment.";
        }

        // An IPv6 literal is refused whatever it is: the web app checks the same, and a host name serves every webhook service.
        if (uri.HostNameType == UriHostNameType.IPv6)
        {
            return "Use a host name or an IPv4 address.";
        }

        if (uri.IsLoopback || uri.HostNameType == UriHostNameType.Basic || !uri.Host.Contains('.', StringComparison.Ordinal)
            || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && !PublicAddress.Is(ip)))
        {
            return "Use a public address: a webhook never reaches this instance's own network.";
        }

        return null;
    }

    /// <summary>The address as shown and audited: its host, never its path or query, where services put their secret.</summary>
    public static string Mask(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? $"https://{uri.Host}/…" : "…";

    public static async Task<IReadOnlyList<Webhook>> ListAsync(NpgsqlConnection connection) =>
        [.. (await connection.QueryAsync<(Guid Id, string Address, string CreatedBy, DateTime CreatedAt)>(
                "SELECT id, address, created_by, created_at FROM ops.webhook ORDER BY created_at"))
            .Select(w => new Webhook(w.Id, Mask(w.Address), w.CreatedBy, new DateTimeOffset(DateTime.SpecifyKind(w.CreatedAt, DateTimeKind.Utc))))];

    public static async Task<Guid> AddAsync(NpgsqlConnection connection, string actor, string address, NpgsqlTransaction? outer = null)
    {
        if (Problem(address) is { } problem)
        {
            throw new AdminException(problem);
        }

        await using var work = await Work.BeginAsync(connection, outer);
        var transaction = work.Transaction;
        if (await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.webhook", transaction: transaction) >= Most)
        {
            throw new AdminException($"Register at most {Most} webhooks.");
        }

        var id = await connection.QuerySingleOrDefaultAsync<Guid?>(
            "INSERT INTO ops.webhook (address, created_by) VALUES (@address, @actor) ON CONFLICT (address) DO NOTHING RETURNING id",
            new { address, actor },
            transaction) ?? throw new AdminException("That address is registered already.");
        await Audit.AddAsync(connection, actor, "add webhook", Mask(address), transaction: transaction);
        await work.CommitAsync();
        return id;
    }

    public static async Task RemoveAsync(NpgsqlConnection connection, string actor, Guid id)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        var address = await connection.QuerySingleOrDefaultAsync<string>(
            "DELETE FROM ops.webhook WHERE id = @id RETURNING address", new { id }, transaction) ?? throw new AdminException("There is no such webhook.");
        await Audit.AddAsync(connection, actor, "remove webhook", Mask(address), transaction: transaction);
        await transaction.CommitAsync();
    }

    /// <summary>The full address, for sending only.</summary>
    public static Task<string?> AddressAsync(NpgsqlConnection connection, Guid id) =>
        connection.QuerySingleOrDefaultAsync<string>("SELECT address FROM ops.webhook WHERE id = @id", new { id });

    /// <summary>Each webhook's ID and full address, to send to; never shown.</summary>
    public static async Task<IReadOnlyList<(Guid Id, string Address)>> TargetsAsync(NpgsqlConnection connection) =>
        [.. await connection.QueryAsync<(Guid Id, string Address)>("SELECT id, address FROM ops.webhook ORDER BY created_at")];

    public static async Task<IReadOnlyList<string>> AddressesAsync(NpgsqlConnection connection) =>
        [.. await connection.QueryAsync<string>("SELECT address FROM ops.webhook ORDER BY created_at")];
}

/// <summary>
/// Posts webhook events to public addresses only (SEC-06): the address it connects to must be public, whatever the
/// name resolved to when the webhook was registered; no redirects, no proxy, no cookies, and a short time limit.
/// </summary>
public sealed class WebhookSender : IDisposable
{
    private readonly HttpClient _client;

    public WebhookSender()
        : this(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectCallback = ConnectPublicAsync,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseCookies = false,
            UseProxy = false,
        })
    {
    }

    /// <summary>With another handler, as tests use.</summary>
    public WebhookSender(HttpMessageHandler handler) => _client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>Whether the address answered with success. The answer's body is never read.</summary>
    public async Task<(bool Delivered, string Outcome)> SendAsync(string address, WebhookEvent body, CancellationToken cancellationToken)
    {
        if (Webhooks.Problem(address) is { } problem)
        {
            return (false, problem);
        }

        try
        {
            using var response = await _client.PostAsJsonAsync(new Uri(address), body, cancellationToken);
            var status = (int)response.StatusCode;
            return response.IsSuccessStatusCode ? (true, $"Answered {status}.") : (false, $"Answered {status}.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return (false, e is TaskCanceledException ? "No answer within 10 seconds." : "Could not connect to a public address.");
        }
    }

    public void Dispose() => _client.Dispose();

    private static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
        if (addresses.Length == 0 || !addresses.All(PublicAddress.Is))
        {
            throw new HttpRequestException("The address is not public.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

/// <summary>Whether an IP address is on the public internet: not private, shared, loopback, link-local, reserved or for documentation.</summary>
public static class PublicAddress
{
    // IANA special-purpose registries for IPv4 and IPv6, the ranges that never reach the public internet. They are
    // written as numbers, not address text, so that the personal-information guard never mistakes one for an address.
    private static readonly IPNetwork[] NotPublic =
    [
        V4(0, 0, 0, 8), V4(10, 0, 0, 8), V4(100, 64, 0, 10), V4(127, 0, 0, 8), V4(169, 254, 0, 16), V4(172, 16, 0, 12),
        V4(192, 0, 0, 24), V4(192, 0, 2, 24), V4(192, 88, 99, 24), V4(192, 168, 0, 16), V4(198, 18, 0, 15), V4(198, 51, 100, 24),
        V4(203, 0, 113, 24), V4(224, 0, 0, 4), V4(240, 0, 0, 4),
        V6([], 128), V6([0, 0, 0, 0, 0, 0, 0, 1], 128), V6([0x64, 0xff9b], 96), V6([0x64, 0xff9b, 1], 48), V6([0x100], 64),
        V6([0x2001], 23), V6([0x2001, 0xdb8], 32), V6([0x2002], 16), V6([0x3fff], 20), V6([0xfc00], 7), V6([0xfe80], 10),
        V6([0xff00], 8),
    ];

    private static IPNetwork V4(byte a, byte b, byte c, int bits) => new(new IPAddress([a, b, c, 0]), bits);

    /// <summary>An IPv6 network from its leading 16-bit groups; the rest are zero.</summary>
    private static IPNetwork V6(ushort[] groups, int bits)
    {
        var bytes = new byte[16];
        for (var i = 0; i < groups.Length; i++)
        {
            bytes[2 * i] = (byte)(groups[i] >> 8);
            bytes[(2 * i) + 1] = (byte)groups[i];
        }

        return new(new IPAddress(bytes), bits);
    }

    public static bool Is(IPAddress address)
    {
        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return !NotPublic.Any(n => n.BaseAddress.AddressFamily == ip.AddressFamily && n.Contains(ip));
    }
}
